using System.Text;

namespace TwMapConverter;

internal sealed partial class MapCodec
{
    private const string Format = "CNC3.TiberiumWars.Map";
    private const int MaxDepth = 48;
    private readonly Encoding encoding;
    private readonly byte[] raw;
    private readonly int headerLength;
    private readonly Dictionary<int, string> names = [];
    private readonly Dictionary<string, int> ids = new(StringComparer.Ordinal);

    private MapCodec(byte[] file, int codePage)
    {
        encoding = MapEncoding.Get(codePage);
        raw = file.AsSpan().StartsWith("EAR\0"u8) ? RefPack.Decompress(file) : file;
        var reader = new MapReader(raw, encoding);
        if (!reader.Take(4).SequenceEqual("CkMp"u8))
            throw new InvalidDataException("Ожидалась карта EAR или CkMp.");

        int count = reader.Count();
        for (int i = 0; i < count; i++)
        {
            string name = encoding.GetString(reader.Take(reader.Byte()));
            int id = reader.Int32();
            if (!names.TryAdd(id, name) || !ids.TryAdd(name, id))
                throw new InvalidDataException($"Повтор имени или номера в таблице CkMp ({name}, {id}).");
        }
        headerLength = raw.Length - reader.Remaining.Length;
    }

    internal static MapDocument Export(byte[] file, int codePage = 1252)
    {
        var codec = new MapCodec(file, codePage);
        var chunks = codec.ReadChunks(codec.raw.AsSpan(codec.headerLength), 0);
        if (chunks.Count == 0)
            throw new InvalidDataException("Пустая карта CkMp.");
        return new MapDocument(Format, 1, codePage, chunks, file);
    }

    internal static byte[] Import(MapDocument document)
    {
        if (document.Format != Format || document.Version != 1)
            throw new InvalidDataException("Неизвестный формат или версия JSON.");
        var codec = new MapCodec(document.SourceMap, document.CodePage);
        return codec.Rebuild(document);
    }

    private byte[] Rebuild(MapDocument document)
    {
        var source = new MapReader(raw.AsSpan(headerLength), encoding);
        using var buffer = new MemoryStream(raw.Length);
        using var writer = new MapWriter(buffer, encoding);
        writer.Write(raw.AsSpan(0, headerLength));
        foreach (var chunk in Checked(document.Chunks))
        {
            string type = Name(source.Int32());
            ushort version = source.UInt16();
            var payload = source.Take(source.Int32());
            if (type != chunk.Type || version != chunk.Version)
                throw new InvalidDataException($"Нарушена структура карты. Ожидался блок {type} v{version}.");
            if (Layout(type, version, 0) is null && chunk.Data is null)
            {
                writer.Write(Id(type));
                writer.Write(version);
                writer.Write(payload.Length);
                writer.Write(payload);
            }
            else
                WriteChunk(writer, chunk, 0);
        }
        source.RequireEnd("sourceMap");
        if (document.Chunks.Count == 0)
            throw new InvalidDataException("Пустая карта CkMp.");

        var result = buffer.GetBuffer().AsSpan(0, checked((int)buffer.Length));
        // Two RefPack encoders need not choose the same sequence of matches.
        if (result.SequenceEqual(raw))
            return document.SourceMap;
        return document.SourceMap.AsSpan().StartsWith("EAR\0"u8)
            ? RefPack.Compress(result)
            : result.ToArray();
    }

    private string Name(int id) => names.TryGetValue(id, out string? name)
        ? name : throw new InvalidDataException($"Неизвестный номер имени {id}.");

    private int Id(string name) => ids.TryGetValue(name, out int id)
        ? id : throw new InvalidDataException($"В таблице имён карты нет «{name}».");

    private static Type? Layout(string type, ushort version, int depth) => (type, version) switch
    {
        ("WorldInfo", 1) when depth == 0 => typeof(World),
        ("SidesList", 6) when depth == 0 => typeof(Sides),
        ("Teams", 1) when depth == 0 => typeof(Teams),
        ("PlayerScriptsList", 1) when depth == 0 => typeof(Container),
        _ when depth == 0 => null,
        ("ScriptList" or "OrCondition", 1) => typeof(Container),
        ("ScriptGroup", 3) => typeof(Group),
        ("Script", 4) => typeof(Script),
        ("Condition", 6) or ("ScriptAction" or "ScriptActionFalse", 3) => typeof(Instruction),
        _ => typeof(Raw)
    };

    private List<Chunk> ReadChunks(ReadOnlySpan<byte> bytes, int depth)
    {
        if (depth > MaxDepth)
            throw new InvalidDataException("Слишком большая вложенность блоков.");
        var reader = new MapReader(bytes, encoding);
        var chunks = new List<Chunk>();
        while (!reader.Remaining.IsEmpty)
        {
            string type = Name(reader.Int32());
            ushort version = reader.UInt16();
            var block = new MapReader(reader.Take(reader.Int32()), encoding);
            var layout = Layout(type, version, depth);
            Payload? data = null;
            if (layout == typeof(World))
                data = new World(ReadProperties(ref block));
            else if (layout == typeof(Sides))
                data = ReadSides(ref block);
            else if (layout == typeof(Teams))
                data = ReadTeams(ref block);
            else if (layout == typeof(Container))
                data = new Container(ReadChildren(ref block, depth));
            else if (layout == typeof(Group))
                data = new Group(block.Text(), block.Boolean(), block.Boolean(), ReadChildren(ref block, depth));
            else if (layout == typeof(Script))
                data = ReadScript(ref block, depth);
            else if (layout == typeof(Instruction))
                data = ReadInstruction(ref block, type);
            else if (layout == typeof(Raw))
                data = new Raw(block.Take(block.Remaining.Length).ToArray());

            if (layout != null)
                block.RequireEnd(type);
            chunks.Add(new Chunk(type, version, data));
        }
        return chunks;
    }

    private List<Chunk> ReadChildren(ref MapReader block, int depth) =>
        ReadChunks(block.Take(block.Remaining.Length), depth + 1);

    private void WriteChunk(MapWriter writer, Chunk chunk, int depth)
    {
        if (depth > MaxDepth || chunk.Data is null ||
            chunk.Data.GetType() != Layout(chunk.Type, chunk.Version, depth))
            throw new InvalidDataException($"Недопустимые данные {chunk.Type} v{chunk.Version}.");

        long start = writer.BeginChunk(Id(chunk.Type), chunk.Version);
        switch (chunk.Data)
        {
            case World world:
                WriteProperties(writer, world.Properties);
                break;
            case Sides sides:
                WriteSides(writer, sides);
                break;
            case Teams teams:
                writer.Write(teams.Items.Count);
                foreach (var properties in Checked(teams.Items))
                    WriteProperties(writer, properties);
                break;
            case Container container:
                WriteChildren(writer, container.Children, depth);
                break;
            case Group group:
                writer.Text(group.Name);
                writer.Write(group.Active);
                writer.Write(group.Subroutine);
                WriteChildren(writer, group.Children, depth);
                break;
            case Script script:
                WriteScript(writer, script, depth);
                break;
            case Instruction instruction:
                WriteInstruction(writer, chunk.Type, instruction);
                break;
            case Raw rawChunk:
                writer.Write(rawChunk.Bytes);
                break;
        }
        writer.EndChunk(start);
    }

    private void WriteChildren(MapWriter writer, List<Chunk> children, int depth)
    {
        foreach (var child in Checked(children))
            WriteChunk(writer, child, depth + 1);
    }

    // Nullable annotations on generic collection elements are not enforced by System.Text.Json.
    private static IEnumerable<T> Checked<T>(List<T> items) where T : class
    {
        foreach (var item in items)
            yield return item ?? throw new InvalidDataException("Элемент массива не может быть null.");
    }
}
