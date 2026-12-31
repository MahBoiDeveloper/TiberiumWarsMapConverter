using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using TwMapConverter;

internal static class BinTests
{
    private static void Check(bool success, string message)
    {
        if (!success)
            throw new Exception(message);
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}");
    }

    private static void Put(byte[] bytes, int offset, params int[] values)
    {
        foreach (int value in values)
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), value);
            offset += 4;
        }
    }

    // One object, one objective and a trailing opaque asset. The import follows the name.
    private static BinFiles Fixture()
    {
        const int id = 321, objectSize = 616, objectiveSize = 48;
        var bin = new byte[4 + objectSize + objectiveSize + 4];
        Put(bin, 0, id);
        Put(bin, 4 + 388, 596);
        Put(bin, 4 + 596, 6, 604);
        "Sensor"u8.CopyTo(bin.AsSpan(4 + 604));
        Put(bin, 4 + 612, 42);
        int start = 4 + objectSize;
        Put(bin, start, 0, 1, 12, 3, 40, 3, 44);
        "Key\0Obj\0tail"u8.CopyTo(bin.AsSpan(start + 40));
        var relo = new byte[32];
        Put(relo, 0, id, 388, 600, -1, 8, 16, 24, -1);
        var imp = new byte[12];
        Put(imp, 0, id, 612, -1);

        const string first = "GameObject:AlienSporePod\0";
        const string second = "MissionObjectiveList:Test\0";
        byte[] names = Encoding.ASCII.GetBytes(first + second + "Unknown:Test\0");
        byte[] sources = "test.xml\0"u8.ToArray();
        const int recordsEnd = 48 + 3 * 44;
        var manifest = new byte[recordsEnd + names.Length + sources.Length];
        Put(manifest, 0, 0x50100, id, 0, 3, 900, 1024, 16, 8, 0, 0, names.Length, sources.Length);
        Put(manifest, 48 + 24, 0, 0, objectSize, 12, 8);
        Put(manifest, 48 + 44 + 24, first.Length, 0, objectiveSize, 16, 0);
        Put(manifest, 48 + 88 + 24, first.Length + second.Length, 0, 4, 0, 0);
        names.CopyTo(manifest, recordsEnd);
        sources.CopyTo(manifest, recordsEnd + names.Length);
        return new(bin, manifest, relo, imp);
    }

    private static void Equal(BinFiles expected, BinFiles actual)
    {
        Check(expected.Bin.AsSpan().SequenceEqual(actual.Bin), "BIN data");
        Check(expected.Manifest.AsSpan().SequenceEqual(actual.Manifest), "Manifest");
        Check(expected.Relo.AsSpan().SequenceEqual(actual.Relo), "Relocations");
        Check(expected.Imp.AsSpan().SequenceEqual(actual.Imp), "Imports");
    }

    public static void SelfTest()
    {
        var files = Fixture();
        var doc = BinCodec.Export(files, 1251);
        Equal(files, BinCodec.Import(doc));
        var gameObject = doc.Assets[0].Fields!;
        var objective = doc.Assets[1].Fields!;
        Check(gameObject["displayName"] == "Sensor" && objective["objectives[0].script"] == "Key",
            "Missing localization fields");
        gameObject["displayName"] = "NAME:Сенсор";
        objective["objectives[0].script"] = "MSNSTR:PR:Briefing";
        objective["objectives[0].description"] = "Detail";
        var edited = BinCodec.Import(doc);
        var again = BinCodec.Export(edited, 1251);
        Check(again.Assets[0].Fields!["displayName"] == "NAME:Сенсор" &&
              again.Assets[1].Fields!["objectives[0].script"] == "MSNSTR:PR:Briefing" &&
              again.Assets[1].Fields!["objectives[0].description"] == "Detail", "Edited BIN text");
        Check(BinaryPrimitives.ReadInt32LittleEndian(edited.Imp.AsSpan(4)) == 616, "Moved import");
        again.Assets[0].Fields!["displayName"] = "Sensor";
        again.Assets[1].Fields!["objectives[0].script"] = "Key";
        again.Assets[1].Fields!["objectives[0].description"] = "Obj";
        Equal(files, BinCodec.Import(again));

        Reject<InvalidDataException>(() => BinCodec.Export(files with { Bin = files.Bin[..^1] }));
        Reject<InvalidDataException>(() => BinCodec.Export(files with { Relo = new byte[32] }));
        var broken = files.Bin.ToArray();
        Put(broken, 4 + 600, 65536);
        Reject<InvalidDataException>(() => BinCodec.Export(files with { Bin = broken }));
        gameObject["unknown"] = "text";
        Reject<InvalidDataException>(() => BinCodec.Import(doc));
        TestCli(files);
    }

    private static void TestCli(BinFiles files)
    {
        var dir = Directory.CreateTempSubdirectory("TwMapConverter-");
        try
        {
            string root = dir.FullName;
            string PathIn(string name) => Path.Combine(root, name);
            void Run(params string[] args) => TwMapConverter.Program.Run(args);
            void Write(string name, byte[] contents) => File.WriteAllBytes(PathIn(name), contents);
            // A minimal CkMp containing one opaque chunk.
            Write("map.map", [.. "CkMp"u8, 1,0,0,0, 1,65, 1,0,0,0, 1,0,0,0, 1,0, 0,0,0,0]);
            Write("map.bin", files.Bin);
            Write("map.manifest", files.Manifest);
            Write("map.relo", files.Relo);
            Write("map.imp", files.Imp);
            Run(root);
            Check(File.Exists(PathIn("map.map.json")) && File.Exists(PathIn("map.bin.json")), "Default export");
            Reject<IOException>(() => Run(root));
            Run("-in", root, "--map", "-out", PathIn("only map"));
            Run("--bin", root, PathIn("only bin"));
            Check(Path.GetFileName(Directory.GetFiles(PathIn("only map")).Single()) == "map.map.json", "MAP filter");
            Check(Path.GetFileName(Directory.GetFiles(PathIn("only bin")).Single()) == "map.bin.json", "BIN filter");
            Run(root, PathIn("both"), "--bin", "--map");
            Check(Directory.GetFiles(PathIn("both")).Length == 2, "Combined filters");

            // All paths in both directions must be directories, even with -in and -out.
            Reject<ArgumentException>(() => Run());
            foreach (string file in new[] { "map.map", "map.bin", "map.map.json", "map.bin.json" })
            {
                Reject<ArgumentException>(() => Run(PathIn(file)));
                Reject<ArgumentException>(() => Run("--from-json", "-in", PathIn(file)));
                Reject<ArgumentException>(() => Run(root, "-out", PathIn(file), "--force"));
            }
            Reject<ArgumentException>(() => Run(root, PathIn("new.map.json")));
            Reject<ArgumentException>(() => Run(root, PathIn("new.bin"), "--from-json"));
            Reject<ArgumentException>(() => Run(root, "--from-json", "--to-json"));
            Reject<ArgumentException>(() => Run(root, "--from-json", "--code-page", "1251"));
            Reject<IOException>(() => Run(PathIn("only map"), "--from-json", "--bin"));
            Reject<IOException>(() => Run(PathIn("only bin"), "--to-json"));

            // JSON alone is sufficient. Ignore unrelated files and preserve the original names.
            string both = PathIn("both");
            string rebuilt = PathIn("rebuilt");
            File.WriteAllText(Path.Combine(both, "settings.json"), "{}");
            Run(both, rebuilt);
            Check(Directory.GetFiles(rebuilt).Length == 5, "Automatic import");
            Equal(files, Load(Path.Combine(rebuilt, "map.bin")));
            Check(File.ReadAllBytes(Path.Combine(rebuilt, "map.map")).SequenceEqual(
                File.ReadAllBytes(PathIn("map.map"))), "MAP import");
            Run("--validate", rebuilt);
            Run("-in", root, "--from-json", "--map", "-out", PathIn("map copy"));
            Run(root, PathIn("bin copy"), "--bin", "--from-json");
            Check(Directory.GetFiles(PathIn("map copy")).Length == 1, "MAP import filter");
            Check(Directory.GetFiles(PathIn("bin copy")).Length == 4, "BIN import filter");
            Equal(files, Load(Path.Combine(PathIn("bin copy"), "map.bin")));
            Run(PathIn("only map"));
            Check(File.Exists(Path.Combine(PathIn("only map"), "map.map")), "In-place import");
            Run(root, PathIn("mixed"));
            Check(Directory.GetFiles(PathIn("mixed")).Length == 2, "Mixed folders default to export");
            Reject<IOException>(() => Run(root, "--from-json"));

            File.Delete(PathIn("map.imp"));
            Reject<FileNotFoundException>(() => Run(root, PathIn("missing"), "--bin"));
            Write("map.imp", [0]);
            Reject<InvalidDataException>(() => Run(root, PathIn("invalid")));
            Check(Directory.GetFiles(PathIn("invalid")).Length == 0, "Partial output after failure");
            Run(root, PathIn("only map"), "--map", "--force");
            Run(root, "--from-json", "--force");
            Equal(files, Load(PathIn("map.bin")));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    private static BinFiles Load(string path)
    {
        byte[] Read(string extension) => File.ReadAllBytes(Path.ChangeExtension(path, extension));
        return new(File.ReadAllBytes(path), Read(".manifest"), Read(".relo"), Read(".imp"));
    }

    private static void TestEdits(BinDocument document)
    {
        const string prefix = "TEST:";
        foreach (var asset in document.Assets)
            if (asset.Fields != null)
                foreach (string key in asset.Fields.Keys.ToArray())
                    asset.Fields[key] = prefix + asset.Fields[key];

        var changed = BinCodec.Export(BinCodec.Import(document));
        for (int i = 0; i < document.Assets.Count; i++)
        {
            var fields = changed.Assets[i].Fields;
            var expected = document.Assets[i].Fields;
            Check(fields?.Count == expected?.Count, "Field count after editing");
            if (fields == null)
                continue;
            foreach (string key in fields.Keys.ToArray())
            {
                Check(fields[key] == expected![key], $"Changed field {key}");
                fields[key] = fields[key][prefix.Length..];
            }
        }
        Equal(document.Source, BinCodec.Import(changed));
    }

    public static void TestDirectory(string root)
    {
        int count = 0;
        foreach (var path in Directory.EnumerateFiles(root, "map.bin", SearchOption.AllDirectories))
        {
            try
            {
                var files = Load(path);
                var json = JsonSerializer.SerializeToUtf8Bytes(BinCodec.Export(files), MapDocument.JsonOptions);
                var document = JsonSerializer.Deserialize<BinDocument>(json, MapDocument.JsonOptions)!;
                Equal(files, BinCodec.Import(document));
                TestEdits(document);
                count++;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"{path}: {error}");
                Environment.ExitCode = 1;
            }
        }
        Console.WriteLine($"Byte match: {count} BIN bundles.");
    }
}
