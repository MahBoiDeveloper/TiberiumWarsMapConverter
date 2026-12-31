using System.Text;
using System.Text.Json;
using TwMapConverter;

static void Check(bool success, string message)
{
    if (!success)
        throw new Exception(message);
}

static void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}");
}

static MapDocument ThroughJson(MapDocument document)
{
    var json = JsonSerializer.SerializeToUtf8Bytes(document, MapDocument.JsonOptions);
    return JsonSerializer.Deserialize<MapDocument>(json, MapDocument.JsonOptions)!;
}

static void TestRebuild(MapDocument document)
{
    // Keep only the name table, headers and opaque payloads in the template.
    // Each decoded section must now be reconstructed entirely from the JSON fields.
    var raw = document.SourceMap.AsSpan().StartsWith("EAR\0"u8)
        ? RefPack.Decompress(document.SourceMap)
        : document.SourceMap;
    var template = raw.ToArray();
    var reader = new MapReader(template, MapEncoding.Get(document.CodePage));
    reader.Take(4);
    int names = reader.Count();
    for (int i = 0; i < names; i++)
        reader.Take(reader.Byte() + sizeof(int));

    foreach (var chunk in document.Chunks)
    {
        reader.Take(sizeof(int) + sizeof(ushort));
        int size = reader.Int32();
        int start = template.Length - reader.Remaining.Length;
        reader.Take(size);
        if (chunk.Data != null)
            template.AsSpan(start, size).Clear();
    }
    reader.RequireEnd("CkMp");
    var rebuilt = MapCodec.Import(document with { SourceMap = template });
    Check(rebuilt.AsSpan().SequenceEqual(raw), "Decoded blocks differ after rebuilding from JSON");
}

static void TestCompression()
{
    var random = new Random(17);
    foreach (int length in new[] { 0, 1, 2, 3, 4, 111, 112, 113, 1028, 131080, 1 << 24 })
    {
        var input = new byte[length];
        if (length < 1 << 24)
            random.NextBytes(input);
        if (length > 4096)
            input.AsSpan(100, 1028).CopyTo(input.AsSpan(3500));
        var compressed = RefPack.Compress(input);
        Check(RefPack.Decompress(compressed).AsSpan().SequenceEqual(input), "RefPack round trip");
        Reject<InvalidDataException>(() => RefPack.Decompress(compressed[..^1]));
    }
    var broken = RefPack.Compress([1, 2, 3]);
    broken[13] = 0; // Copy before the start of the output.
    Reject<InvalidDataException>(() => RefPack.Decompress(broken));
}

static void TestUnknownAndInvalid()
{
    // A standalone uncompressed CkMp with an unknown nested chunk and an opaque root chunk.
    using var stream = new MemoryStream();
    using var w = new BinaryWriter(stream, Encoding.ASCII, true);
    w.Write("CkMp"u8);
    w.Write(2);
    w.Write("Future");
    w.Write(2);
    w.Write("PlayerScriptsList");
    w.Write(1);
    w.Write(1);
    w.Write((ushort)1);
    w.Write(13);
    w.Write(2);
    w.Write((ushort)77);
    w.Write(3);
    w.Write("abc"u8);
    w.Write(2);
    w.Write((ushort)2);
    w.Write(1);
    w.Write((byte)42);
    var file = stream.ToArray();
    var document = ThroughJson(MapCodec.Export(file));
    Check(MapCodec.Import(document).SequenceEqual(file), "Unknown chunks");
    TestRebuild(document);
    var raw = (Raw)((Container)document.Chunks[0].Data!).Children[0].Data!;
    raw.Bytes[1] = 21;
    file[^13] = 21;
    Check(MapCodec.Import(document).SequenceEqual(file), "Unknown nested chunk edit");
    Reject<InvalidDataException>(() => MapCodec.Export(file[..^1]));
    Reject<InvalidDataException>(() => MapCodec.Import(document with { Version = 123 }));
    document.Chunks[0] = document.Chunks[0] with { Data = null };
    Reject<InvalidDataException>(() => MapCodec.Import(document));
}

static void TestCyrillic(byte[] file)
{
    Reject<EncoderFallbackException>(() => MapEncoding.Get(1252).GetBytes("кириллица"));
    var document = MapCodec.Export(file, 1251);
    var world = document.Chunks.Select(c => c.Data).OfType<World>().Single();
    var sides = document.Chunks.Select(c => c.Data).OfType<Sides>().Single();
    var mapName = world.Properties.FindIndex(p => p.Name == "mapName");
    var playerName = sides.Players[0].Properties.FindIndex(p => p.Name == "playerDisplayName");
    const string title = "Высадка в Сараево";
    const string display = "Игрок «Альфа»";
    world.Properties[mapName] = world.Properties[mapName] with { Value = JsonSerializer.SerializeToElement(title) };
    var props = sides.Players[0].Properties;
    props[playerName] = props[playerName] with { Value = JsonSerializer.SerializeToElement(display) };
    var result = MapCodec.Import(ThroughJson(document));
    var chunks = MapCodec.Export(result, 1251).Chunks.Select(c => c.Data).ToList();
    Check(chunks.OfType<World>().Single().Properties[mapName].Value.GetString() == title, "CP1251 title");
    Check(chunks.OfType<Sides>().Single().Players[0].Properties[playerName].Value.GetString() == display, "UTF-16 player");
    world.Properties[mapName] = world.Properties[mapName] with { Value = JsonSerializer.SerializeToElement(new string('x', 65536)) };
    Reject<InvalidDataException>(() => MapCodec.Import(document));
}

TestCompression();
TestUnknownAndInvalid();
BinTests.SelfTest();

if (args is ["--self-test"])
{
    Console.WriteLine("Self-tests passed.");
    return;
}

var root = args.Length == 0 ? "2.0" : args.Single();
int maps = 0, matched = 0;
long bytes = 0;
foreach (var path in Directory.EnumerateFiles(root, "*.map", SearchOption.AllDirectories).Order())
{
    maps++;
    try
    {
        var file = File.ReadAllBytes(path);
        var document = ThroughJson(MapCodec.Export(file));
        var rebuilt = MapCodec.Import(document);
        int prefix = file.AsSpan().CommonPrefixLength(rebuilt);
        if (prefix != file.Length || prefix != rebuilt.Length)
            throw new Exception($"First difference at offset 0x{prefix:X}. Lengths {file.Length} and {rebuilt.Length}.");

        TestRebuild(document);
        if (maps == 1)
            TestCyrillic(file);
        matched++;
        bytes += file.Length;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine($"{path}: {error}");
        Environment.ExitCode = 1;
    }
}
Check(maps > 0, "No maps found");
Console.WriteLine($"Byte match: {matched}/{maps} maps, {bytes} bytes.");
BinTests.TestDirectory(root);
