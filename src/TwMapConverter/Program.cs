using System.Text;
using System.Text.Json;

namespace TwMapConverter;

internal static class Program
{
    private const string Usage = """
        TwMapConverter — конвертер карт Command & Conquer 3: Tiberium Wars
          TwMapConverter.exe export <папка-карты> [файл.json]
          TwMapConverter.exe import <папка-карты> <файл.json>

        export  Сохранить карты и ресурсы из папки в один JSON.
                По умолчанию создаётся <имя-папки>.json в текущем каталоге.
                Существующий JSON не перезаписывается.
        import  Восстановить файлы из указанного JSON в папку карты.
                Одноимённые файлы карты и ресурсов будут заменены.

        Относительные пути отсчитываются от текущего каталога.
        Для выгрузки .bin нужны одноимённые .manifest, .relo и .imp в той же папке.
        """;

    private const string MissionFormat = "CNC3.TiberiumWars.Mission";
    private sealed record MissionDocument(string Format, int Version,
        Dictionary<string, MapDocument> Maps, Dictionary<string, BinDocument> Bins);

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
        if (args is not ["export" or "import", ..])
            throw new ArgumentException("Первым аргументом укажите export или import. См. --help.");
        if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]) || args[1].StartsWith('-'))
            throw new ArgumentException("Укажите папку карты. См. --help.");
        if (args.Length > 3)
            throw new ArgumentException($"Лишний аргумент «{args[3]}». См. --help.");
        if (args is ["import", _])
            throw new ArgumentException("Для import укажите файл .json после папки карты.");

        string folder = args[1];
        bool import = args[0] == "import";
        if (File.Exists(folder) || (!import && !Directory.Exists(folder)))
            throw new ArgumentException($"Папка карты «{folder}» не найдена или указан файл.");
        string json = args.Length == 3 ? args[2] : DefaultJsonPath(folder);
        if (json.StartsWith('-') || !HasExtension(json, ".json") || Directory.Exists(json))
            throw new ArgumentException("Укажите путь к файлу с расширением .json.");
        if (import && !File.Exists(json))
            throw new FileNotFoundException($"Файл «{json}» не найден.");

        using var outputs = new OutputFiles(overwrite: import);
        if (import)
            Import(folder, json, outputs);
        else
            outputs.Stage(json, stream => JsonSerializer.Serialize(stream, Export(folder), MapDocument.JsonOptions));
        outputs.Commit();
    }

    private static string DefaultJsonPath(string folder)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)));
        return Path.Combine(".", name.Length == 0 ? "map.json" : name + ".json");
    }

    private static bool HasExtension(string file, string extension) =>
        Path.GetExtension(file).Equals(extension, StringComparison.OrdinalIgnoreCase);

    private static MissionDocument Export(string folder)
    {
        var files = Directory.GetFiles(folder).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var maps = new Dictionary<string, MapDocument>(StringComparer.OrdinalIgnoreCase);
        var bins = new Dictionary<string, BinDocument>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in files.Where(p => HasExtension(p, ".map")))
            maps.Add(Path.GetFileName(path), MapCodec.Export(File.ReadAllBytes(path)));

        // Some missions include a backup _map.bin without a matching manifest.
        static bool HasManifest(string path) => File.Exists(Path.ChangeExtension(path, ".manifest"));
        var bundles = files.Where(p => HasExtension(p, ".bin")).ToArray();
        bool hasBundle = bundles.Any(HasManifest);
        foreach (string path in bundles)
        {
            if (hasBundle && !HasManifest(path))
                Console.Error.WriteLine($"Пропущен {path} без одноимённого .manifest.");
            else
                bins.Add(Path.GetFileName(path), BinCodec.Export(ReadBundle(path)));
        }
        if (maps.Count == 0 && bins.Count == 0)
            throw new IOException($"В папке «{folder}» нет файлов *.map или *.bin.");
        return new(MissionFormat, 1, maps, bins);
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

    private static void Import(string folder, string json, OutputFiles outputs)
    {
        using var stream = File.OpenRead(json);
        var mission = JsonSerializer.Deserialize<MissionDocument>(stream, MapDocument.JsonOptions)
            ?? throw new InvalidDataException($"Пустой документ «{json}».");
        if (mission.Format != MissionFormat || mission.Version != 1)
            throw new InvalidDataException("Неизвестный формат или версия JSON миссии.");
        if (mission.Maps.Count == 0 && mission.Bins.Count == 0)
            throw new InvalidDataException("В JSON нет карт или ресурсов.");

        // Keys come from editable JSON. Only plain file names may target the mission folder.
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string OutputPath(string name, string extension)
        {
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.AsSpan().ContainsAny('/', '\\', ':')
                || !HasExtension(name, extension) || !names.Add(name))
                throw new InvalidDataException($"Недопустимое или повторяющееся имя файла «{name}».");
            return Path.Combine(folder, name);
        }

        foreach (var (name, map) in mission.Maps)
        {
            if (map == null)
                throw new InvalidDataException($"Пустая карта «{name}».");
            outputs.Stage(OutputPath(name, ".map"), s => s.Write(MapCodec.Import(map)));
        }
        foreach (var (name, bin) in mission.Bins)
        {
            if (bin == null)
                throw new InvalidDataException($"Пустой набор ресурсов «{name}».");
            string output = OutputPath(name, ".bin");
            var files = BinCodec.Import(bin);
            outputs.Stage(output, s => s.Write(files.Bin));
            outputs.Stage(Path.ChangeExtension(output, ".manifest"), s => s.Write(files.Manifest));
            outputs.Stage(Path.ChangeExtension(output, ".relo"), s => s.Write(files.Relo));
            outputs.Stage(Path.ChangeExtension(output, ".imp"), s => s.Write(files.Imp));
        }
    }

    // Finish all conversions before replacing any outputs, including the four related BIN files.
    private sealed class OutputFiles(bool overwrite) : IDisposable
    {
        private readonly List<(string Temp, string Path)> pending = [];

        public void Stage(string path, Action<Stream> write)
        {
            if (!overwrite && File.Exists(path))
                throw new IOException($"Файл «{path}» уже существует. Выберите другое имя JSON.");
            if (Directory.Exists(path))
                throw new IOException($"Путь «{path}» указывает на каталог.");
            string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
            Directory.CreateDirectory(directory);
            // An export inside the mission folder must never discover its own temporary file as a MAP or BIN.
            string temp = Path.Combine(directory, Path.GetRandomFileName() + ".tmp");
            using var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write);
            pending.Add((temp, path));
            write(stream);
        }

        public void Commit()
        {
            foreach (var (temp, path) in pending)
            {
                File.Move(temp, path, overwrite);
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
