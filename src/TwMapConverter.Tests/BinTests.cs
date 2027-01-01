using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
        string previous = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = dir.FullName;
            const string folder = "Тестовая карта", json = "Тестовая карта.json";
            const string custom = "exports/edited mission.json", rebuilt = "rebuilt";
            string PathIn(string name) => Path.Combine(folder, name);
            void Run(params string[] args) => TwMapConverter.Program.Run(args);
            void Write(string name, byte[] contents) => File.WriteAllBytes(PathIn(name), contents);
            Directory.CreateDirectory(folder);

            Reject<ArgumentException>(() => Run());
            Reject<ArgumentException>(() => Run(folder));
            Reject<ArgumentException>(() => Run("-in", folder, "-out", rebuilt));
            Reject<ArgumentException>(() => Run(folder, "--from-json"));
            Reject<ArgumentException>(() => Run("export"));
            Reject<ArgumentException>(() => Run("import", folder));
            Reject<ArgumentException>(() => Run("export", folder, "--map"));
            Reject<ArgumentException>(() => Run("export", folder, "file.bin"));
            Reject<ArgumentException>(() => Run("import", folder, "file.map"));
            Reject<ArgumentException>(() => Run("export", folder, json, "extra"));
            Reject<ArgumentException>(() => Run("import", folder, json, "extra"));
            Reject<FileNotFoundException>(() => Run("import", folder, json));
            Reject<IOException>(() => Run("export", folder));
            Check(!File.Exists(json), "Empty export created a file");

            // A minimal CkMp containing one opaque chunk.
            byte[] map = [.. "CkMp"u8, 1,0,0,0, 1,65, 1,0,0,0, 1,0,0,0, 1,0, 0,0,0,0];
            Write("mission.map", map);
            Reject<ArgumentException>(() => Run("export", PathIn("mission.map")));
            Run("export", folder + Path.DirectorySeparatorChar);
            Check(File.Exists(json), "Default JSON name");
            Reject<IOException>(() => Run("export", folder));
            Reject<ArgumentException>(() => Run("import", PathIn("mission.map"), json));
            Run("import", "map only", json);
            Check(File.ReadAllBytes("map only/mission.map").SequenceEqual(map), "MAP-only import");

            File.Delete(PathIn("mission.map"));
            Write("map.bin", files.Bin);
            Write("map.manifest", files.Manifest);
            Write("map.relo", files.Relo);
            Reject<FileNotFoundException>(() => Run("export", folder, custom));
            Write("map.imp", [0]);
            Reject<InvalidDataException>(() => Run("export", folder, custom));
            Check(Directory.GetFiles("exports").Length == 0, "Partial output after failed export");
            Write("map.imp", files.Imp);
            Run("export", folder, "resources.json");
            Run("import", "bin only", "resources.json");
            Equal(files, Load("bin only/map.bin"));

            Write("mission.map", map);
            Write("second.MAP", map);
            Write("_map.bin", [0]);
            File.WriteAllText(PathIn("settings.json"), "{}");
            Run("export", folder, custom);
            Check(Directory.GetFiles("exports").Length == 1 && File.Exists(custom),
                "Expected one custom JSON file");
            Run("import", rebuilt, custom);
            Check(Directory.GetFiles(rebuilt).Length == 6, "Unexpected files after import");
            Check(File.ReadAllBytes("rebuilt/mission.map").SequenceEqual(map) &&
                  File.ReadAllBytes("rebuilt/second.MAP").SequenceEqual(map), "Original MAP names and bytes");
            Equal(files, Load("rebuilt/map.bin"));

            // Only the explicitly named JSON should be used, even inside a mixed folder.
            Run("export", folder, PathIn("original.json"));
            Reject<ArgumentException>(() => Run(folder));
            Reject<ArgumentException>(() => Run("import", folder));
            Reject<JsonException>(() => Run("import", folder, PathIn("settings.json")));

            // A bad BIN entry must not replace the maps already staged for import.
            var mission = JsonNode.Parse(File.ReadAllText(custom))!;
            var bins = mission["bins"]!.AsObject();
            var bin = bins["map.bin"]!;
            bins.Remove("map.bin");
            Write("mission.map", [42]);
            foreach (string invalid in new[] { "../escape.bin", @"..\escape.bin", "settings.json" })
            {
                bins[invalid] = bin;
                File.WriteAllText("invalid.json", mission.ToJsonString());
                Reject<InvalidDataException>(() => Run("import", folder, "invalid.json"));
                bins.Remove(invalid);
            }
            Check(File.ReadAllBytes(PathIn("mission.map")) is [42],
                "Failed import replaced an existing map");

            bins["map.bin"] = bin;
            bins["MAP.BIN"] = bin.DeepClone();
            File.WriteAllText("invalid.json", mission.ToJsonString());
            Reject<InvalidDataException>(() => Run("import", folder, "invalid.json"));
            bins.Remove("MAP.BIN");

            bin["assets"]![0]!["fields"]!["displayName"] = "New name";
            File.WriteAllText(custom, mission.ToJsonString());
            Run("import", folder, custom);
            Check(File.ReadAllBytes(PathIn("mission.map")).SequenceEqual(map), "In-place MAP import");
            Check(BinCodec.Export(Load(PathIn("map.bin"))).Assets[0].Fields!["displayName"] == "New name",
                "Edited BIN field");
            Check(File.ReadAllText(PathIn("settings.json")) == "{}" && File.ReadAllBytes(PathIn("_map.bin")) is [0],
                "Import changed unrelated files");
            Run("import", folder, PathIn("original.json"));
            Equal(files, Load(PathIn("map.bin")));
        }
        finally
        {
            Environment.CurrentDirectory = previous;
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
