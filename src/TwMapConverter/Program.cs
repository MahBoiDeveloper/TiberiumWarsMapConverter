using System.Text;
using System.Text.Json;

namespace TwMapConverter;

internal static class Program
{
    private const string Usage = """
        TwMapConverter — конвертер карт Command & Conquer 3: Tiberium Wars
          TwMapConverter <папка> [папка-выход] [--to-json | --from-json] [--map] [--bin] [--force]
          TwMapConverter <папка> --validate [--map] [--bin]

        Вход и выход — каталоги. Без папки-выхода файлы создаются во входном каталоге.
        --to-json    Выгрузить .map и .bin в *.map.json и *.bin.json (по умолчанию).
        --from-json  Собрать файлы из *.map.json и *.bin.json. Если в папке есть только
                     эти JSON без .map и .bin, направление определяется автоматически.
        --map        Только карты. --bin  Только ресурсы. Без фильтров выбираются оба типа.
        Для выгрузки .bin нужны одноимённые .manifest, .relo и .imp в той же папке.
        -in и -out   Входная и выходная папки вместо позиционных аргументов.
        --code-page  Кодировка узких строк при экспорте (1252, 1251 или 65001).
        --force      Разрешить замену существующих выходных файлов.
        """;

    private enum Mode { Export, Import, Validate }

    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length == 0 || args is ["--help" or "-h" or "/?"])
        {
            Console.WriteLine(Usage);
            return args.Length == 0 ? 2 : 0;
        }

        try
        {
            Run(args);
            return 0;
        }
        catch (EncoderFallbackException error)
        {
            Console.Error.WriteLine($"Символ нельзя сохранить в выбранной кодировке. {error.Message}");
            return 1;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or FormatException or InvalidOperationException or JsonException or OverflowException)
        {
            Console.Error.WriteLine($"Ошибка. {error.Message}");
            return 1;
        }
    }

    internal static void Run(string[] args)
    {
        string? input = null, output = null;
        int? codePage = null;
        bool force = false, map = false, bin = false;
        Mode? mode = null;
        for (int i = 0; i < args.Length; i++)
        {
            string Next() => ++i < args.Length ? args[i] : throw new ArgumentException("Нет значения параметра.");
            switch (args[i])
            {
                case "-in" when input == null: input = Next(); break;
                case "-out" when output == null: output = Next(); break;
                case "--code-page" when codePage == null: codePage = int.Parse(Next()); break;
                case "--force": force = true; break;
                case "--map": map = true; break;
                case "--bin": bin = true; break;
                case "--to-json" when mode == null: mode = Mode.Export; break;
                case "--from-json" when mode == null: mode = Mode.Import; break;
                case "--validate" when mode == null: mode = Mode.Validate; break;
                case var path when !path.StartsWith('-') && input == null: input = path; break;
                case var path when !path.StartsWith('-') && output == null: output = path; break;
                default: throw new ArgumentException($"Лишний аргумент «{args[i]}». См. --help.");
            }
        }

        if (input == null || !Directory.Exists(input))
            throw new ArgumentException("Укажите существующую входную папку. Отдельные файлы не принимаются.");
        if (mode == Mode.Validate && (output != null || force))
            throw new ArgumentException("Проверка не требует выходной папки или --force.");
        output ??= input;
        if (File.Exists(output) || (!Directory.Exists(output) &&
            Path.GetExtension(output).ToLowerInvariant() is ".map" or ".bin" or ".json" or ".manifest" or ".imp" or ".relo"))
            throw new ArgumentException("Укажите выходную папку вместо имени файла.");

        var files = Directory.GetFiles(input).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        // Keep export as the default in a mixed folder, including after an in-place export.
        mode ??= !files.Any(p => IsMap(p) || IsBin(p)) && files.Any(p => IsMap(p, true) || IsBin(p, true))
            ? Mode.Import : Mode.Export;
        if (mode == Mode.Import && codePage != null)
            throw new ArgumentException("При сборке кодировка берётся из поля codePage.");

        using var outputs = new OutputFiles(force);
        foreach (string file in SelectFiles(files, mode == Mode.Import, map, bin))
        {
            switch (mode)
            {
                case Mode.Export:
                    Export(file, Path.Combine(output, Path.GetFileName(file) + ".json"), codePage ?? 1252, outputs);
                    break;
                case Mode.Import:
                    Import(file, Path.Combine(output, Path.GetFileNameWithoutExtension(file)), outputs);
                    break;
                case Mode.Validate:
                    Validate(file, codePage ?? 1252);
                    break;
            }
        }
        outputs.Commit();
    }

    private static bool IsMap(string file, bool json = false) =>
        file.EndsWith(json ? ".map.json" : ".map", StringComparison.OrdinalIgnoreCase);

    private static bool IsBin(string file, bool json = false) =>
        file.EndsWith(json ? ".bin.json" : ".bin", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> SelectFiles(string[] files, bool json, bool map, bool bin)
    {
        var maps = files.Where(p => IsMap(p, json)).ToArray();
        var bins = files.Where(p => IsBin(p, json)).ToArray();
        string suffix = json ? ".json" : "";
        if (map && maps.Length == 0)
            throw new IOException($"Во входной папке нет файлов *.map{suffix}.");
        if (bin && bins.Length == 0)
            throw new IOException($"Во входной папке нет файлов *.bin{suffix}.");
        if (maps.Length + bins.Length == 0)
            throw new IOException($"Во входной папке нет файлов *.map{suffix} или *.bin{suffix}.");

        if (map || !bin)
            foreach (var file in maps)
                yield return file;
        if (bin || !map)
        {
            // Some missions include a backup _map.bin without a matching manifest.
            static bool HasManifest(string path) => File.Exists(Path.ChangeExtension(path, ".manifest"));
            bool hasBundle = !json && bins.Any(HasManifest);
            foreach (var file in bins)
            {
                if (hasBundle && !HasManifest(file))
                    Console.Error.WriteLine($"Пропущен {file} без одноимённого .manifest.");
                else
                    yield return file;
            }
        }
    }

    private static BinFiles ReadBundle(string input)
    {
        string Companion(string extension)
        {
            string path = Path.ChangeExtension(input, extension);
            if (!File.Exists(path))
                throw new FileNotFoundException($"Для «{input}» отсутствует файл «{path}».");
            return path;
        }

        string manifest = Companion(".manifest"), relo = Companion(".relo"), imp = Companion(".imp");
        return new(File.ReadAllBytes(input), File.ReadAllBytes(manifest), File.ReadAllBytes(relo), File.ReadAllBytes(imp));
    }

    private static void Validate(string input, int codePage)
    {
        if (IsMap(input))
        {
            var bytes = File.ReadAllBytes(input);
            if (!MapCodec.Import(MapCodec.Export(bytes, codePage)).AsSpan().SequenceEqual(bytes))
                throw new InvalidDataException($"После повторной сборки карта «{input}» отличается от оригинала.");
        }
        else
            BinCodec.Export(ReadBundle(input), codePage);
        Console.WriteLine($"Проверено {input}");
    }

    private static void Export(string input, string output, int codePage, OutputFiles outputs)
    {
        outputs.Stage(output, stream =>
        {
            if (IsMap(input))
            {
                var document = MapCodec.Export(File.ReadAllBytes(input), codePage);
                JsonSerializer.Serialize(stream, document, MapDocument.JsonOptions);
            }
            else
                JsonSerializer.Serialize(stream, BinCodec.Export(ReadBundle(input), codePage), MapDocument.JsonOptions);
        });
    }

    private static void Import(string input, string output, OutputFiles outputs)
    {
        using var stream = File.OpenRead(input);
        if (IsBin(input, true))
        {
            var document = JsonSerializer.Deserialize<BinDocument>(stream, MapDocument.JsonOptions)
                ?? throw new InvalidDataException($"Пустой документ «{input}».");
            var files = BinCodec.Import(document);
            outputs.Stage(output, s => s.Write(files.Bin));
            outputs.Stage(Path.ChangeExtension(output, ".manifest"), s => s.Write(files.Manifest));
            outputs.Stage(Path.ChangeExtension(output, ".relo"), s => s.Write(files.Relo));
            outputs.Stage(Path.ChangeExtension(output, ".imp"), s => s.Write(files.Imp));
        }
        else
        {
            var document = JsonSerializer.Deserialize<MapDocument>(stream, MapDocument.JsonOptions)
                ?? throw new InvalidDataException($"Пустой документ «{input}».");
            outputs.Stage(output, s => s.Write(MapCodec.Import(document)));
        }
    }

    // Finish all conversions before replacing any outputs, including the four related BIN files.
    private sealed class OutputFiles(bool force) : IDisposable
    {
        private readonly List<(string Temp, string Path)> pending = [];

        public void Stage(string path, Action<Stream> write)
        {
            if (File.Exists(path) && !force)
                throw new IOException($"Файл «{path}» уже существует. Выберите другой путь или укажите --force.");
            if (Directory.Exists(path))
                throw new IOException($"Путь «{path}» указывает на каталог.");
            string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
            Directory.CreateDirectory(directory);
            string temp = Path.Combine(directory, Path.GetRandomFileName());
            using var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write);
            pending.Add((temp, path));
            write(stream);
        }

        public void Commit()
        {
            foreach (var (temp, path) in pending)
            {
                File.Move(temp, path, overwrite: force);
                Console.WriteLine($"Сохранено {path}");
            }
        }

        public void Dispose()
        {
            foreach (var (temp, _) in pending)
                File.Delete(temp);
        }
    }
}
