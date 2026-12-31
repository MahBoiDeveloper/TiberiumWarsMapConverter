using System.Text;
using System.Text.Json;

namespace TwMapConverter;

internal static class Program
{
    private const string Usage = """
        TwMapConverter — конвертер карт Command & Conquer 3: Tiberium Wars
          TwMapConverter mission.map [mission.json] [--code-page 1251] [--force]
          TwMapConverter mission.json [new.map] [--force]

        Можно также указать -in <вход> -out <выход>. По умолчанию меняется расширение.
        --code-page  Кодировка узких строк при экспорте (1252, 1251 или 65001).
        --force      Разрешить замену существующих выходных файлов.
        """;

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

    private static void Run(string[] args)
    {
        string? input = null, output = null;
        int? codePage = null;
        bool force = false;
        for (int i = 0; i < args.Length; i++)
        {
            string Next() => ++i < args.Length ? args[i] : throw new ArgumentException("Нет значения параметра.");
            switch (args[i])
            {
                case "-in" when input == null: input = Next(); break;
                case "-out" when output == null: output = Next(); break;
                case "--code-page" when codePage == null: codePage = int.Parse(Next()); break;
                case "--force": force = true; break;
                case var path when !path.StartsWith('-') && input == null: input = path; break;
                case var path when !path.StartsWith('-') && output == null: output = path; break;
                default: throw new ArgumentException($"Лишний аргумент «{args[i]}». См. --help.");
            }
        }

        if (input == null || (!HasExtension(input, ".map") && !HasExtension(input, ".json")))
            throw new ArgumentException("Укажите входной файл .map или .json.");
        bool export = HasExtension(input, ".map");
        string extension = export ? ".json" : ".map";
        output ??= Path.ChangeExtension(input, extension);
        if (!HasExtension(output, extension))
            throw new ArgumentException($"Ожидался выходной файл {extension}.");

        if (File.Exists(output) && !force)
            throw new IOException($"Файл «{output}» уже существует. Выберите другой путь или укажите --force.");
        if (Directory.Exists(output))
            throw new IOException($"Путь «{output}» указывает на каталог.");

        if (export)
        {
            var document = MapCodec.Export(File.ReadAllBytes(input), codePage ?? 1252);
            Save(output, JsonSerializer.SerializeToUtf8Bytes(document, MapDocument.JsonOptions), force);
        }
        else
        {
            if (codePage != null)
                throw new ArgumentException("При сборке кодировка берётся из поля codePage.");
            var document = JsonSerializer.Deserialize<MapDocument>(
                File.ReadAllText(input, new UTF8Encoding(false, true)), MapDocument.JsonOptions)
                ?? throw new InvalidDataException("Пустой документ.");
            Save(output, MapCodec.Import(document), force);
        }
    }

    private static bool HasExtension(string path, string extension) =>
        Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase);

    private static void Save(string path, byte[] bytes, bool force)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, Path.GetRandomFileName());
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, path, overwrite: force);
            Console.WriteLine($"Сохранено {path}");
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
