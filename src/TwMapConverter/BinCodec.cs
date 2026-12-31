using System.Buffers.Binary;
using System.Text;

namespace TwMapConverter;

internal sealed record BinFiles(byte[] Bin, byte[] Manifest, byte[] Relo, byte[] Imp);
internal sealed record BinDocument(string Format, int Version, int CodePage, List<BinAsset> Assets, BinFiles Source);
internal sealed record BinAsset(string Name, string Source, int Offset, int Size, Dictionary<string, string>? Fields = null);

// CNC3 v5 streams. The three data files share the manifest's four-byte stream ID.
// Asset offsets in the streams are cumulative. Pointers inside an asset are relative to its start.
internal sealed class BinCodec
{
    internal const string Format = "CNC3.TiberiumWars.Bin";
    private const int HeaderSize = 48, EntrySize = 44;
    private readonly BinFiles files;
    private readonly Encoding encoding;
    private readonly List<Entry> entries = [];

    private sealed record Entry(int Record, BinAsset Asset, Range Relocations, Range Imports);

    private BinCodec(BinFiles files, int codePage)
    {
        this.files = files;
        encoding = MapEncoding.Get(codePage);
        var manifest = files.Manifest;
        var reader = new MapReader(manifest, encoding);
        var header = reader.Take(HeaderSize);
        if (Int(header, 0) != 0x50100)
            throw new InvalidDataException("Ожидался файл .manifest версии 5 для Tiberium Wars.");
        foreach (byte[] stream in new[] { files.Bin, files.Relo, files.Imp })
            if (!stream.AsSpan().StartsWith(header.Slice(4, 4)))
                throw new InvalidDataException("Идентификаторы .bin, .manifest, .relo и .imp не совпадают.");

        int count = Int(header, 12);
        reader.Take(checked(count * EntrySize));
        reader.Take(Int(header, 32)); // Asset references
        reader.Take(Int(header, 36)); // Referenced manifests
        var names = reader.Take(Int(header, 40));
        var sources = reader.Take(Int(header, 44));
        reader.RequireEnd(".manifest");

        int bin = 4, relo = 4, imp = 4;
        for (int i = 0; i < count; i++)
        {
            int record = HeaderSize + i * EntrySize;
            string name = Name(names, Int(manifest, record + 24));
            string source = Name(sources, Int(manifest, record + 28));
            int start = bin;
            Advance(ref bin, Int(manifest, record + 32), files.Bin.Length);
            var relocations = Advance(ref relo, Int(manifest, record + 36), files.Relo.Length);
            var imports = Advance(ref imp, Int(manifest, record + 40), files.Imp.Length);
            entries.Add(new(record, new(name, source, start, bin - start), relocations, imports));
        }
        if (bin != files.Bin.Length || relo != files.Relo.Length || imp != files.Imp.Length)
            throw new InvalidDataException("Размеры файлов не совпадают с таблицей .manifest.");
    }

    private static Range Advance(ref int offset, int size, int limit)
    {
        if ((uint)size > (uint)(limit - offset) || size % 4 != 0)
            throw new InvalidDataException("Неверный размер ресурса в .manifest.");
        int start = offset;
        offset += size;
        return start..offset;
    }

    private string Name(ReadOnlySpan<byte> table, int offset)
    {
        int length = (uint)offset < (uint)table.Length ? table[offset..].IndexOf((byte)0) : -1;
        if (length < 0)
            throw new InvalidDataException("Повреждена таблица имён .manifest.");
        return encoding.GetString(table.Slice(offset, length));
    }

    private static int Int(ReadOnlySpan<byte> data, int offset)
    {
        if (offset < 0 || offset > data.Length - 4)
            throw new InvalidDataException("Смещение выходит за границы ресурса.");
        return BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);
    }

    private static void Put(Span<byte> data, int offset, int value) =>
        BinaryPrimitives.WriteInt32LittleEndian(data[offset..], value);

    internal static BinDocument Export(BinFiles files, int codePage = 1252)
    {
        var codec = new BinCodec(files, codePage);
        var assets = new List<BinAsset>(codec.entries.Count);
        foreach (var entry in codec.entries)
        {
            var fields = codec.Fields(entry);
            var values = fields?.ToDictionary(f => f.Key, f => f.Value.Text);
            assets.Add(entry.Asset with { Fields = values });
        }
        return new(Format, 1, codePage, assets, files);
    }

    private sealed record Field(int Pointer, int Start, int Length, string Text);

    // In a counted string the byte length immediately precedes the relocated pointer.
    // The string itself is NUL terminated and padded to a multiple of four bytes.
    private Dictionary<string, Field>? Fields(Entry entry)
    {
        var asset = entry.Asset;
        if (asset.Size == 0)
            return null;
        string type = asset.Name.Split(':', 2)[0];
        if (type is not ("GameObject" or "MissionObjectiveList" or "SpecialPowerTemplate"))
            return null;

        var data = files.Bin.AsMemory(asset.Offset, asset.Size);
        var pointers = Offsets(files.Relo.AsSpan(entry.Relocations), asset.Size).ToHashSet();
        Dictionary<string, Field> fields = [];
        void Read(string key, int slot)
        {
            if (!pointers.Contains(slot))
                return;
            int start = Int(data.Span, slot);
            int size = Int(data.Span, slot - 4);
            if (start < 0 || start % 4 != 0 || size < 0 || start >= asset.Size - size ||
                data.Span[start + size] != 0 || data.Span.Slice(start, size).Contains((byte)0))
                throw new InvalidDataException($"Некорректная строка {asset.Name}, {key}.");
            fields.Add(key, new(slot, start, size, encoding.GetString(data.Span.Slice(start, size))));
        }

        switch (type)
        {
            case "GameObject":
                Read("description", 68);
                Read("typeDescription", 76);
                if (pointers.Contains(388))
                    Read("displayName", checked(Int(data.Span, 388) + 4));
                break;
            case "SpecialPowerTemplate":
                Read("displayName", 8);
                Read("description", 16);
                break;
            case "MissionObjectiveList":
                int count = Int(data.Span, 4);
                int start = Int(data.Span, 8);
                if (count < 0 || start < 0 || start > asset.Size || count > (asset.Size - start) / 28)
                    throw new InvalidDataException($"Неверная таблица целей {asset.Name}.");
                for (int i = 0; i < count; i++)
                {
                    Read($"objectives[{i}].script", start + i * 28 + 4);
                    Read($"objectives[{i}].description", start + i * 28 + 12);
                }
                break;
        }
        return fields.Count == 0 ? null : fields;
    }

    private static List<int> Offsets(ReadOnlySpan<byte> table, int size)
    {
        List<int> result = [];
        if (table.IsEmpty)
            return result;
        if (Int(table, table.Length - 4) != -1)
            throw new InvalidDataException("Повреждена таблица смещений .relo или .imp.");
        for (int i = 0; i < table.Length - 4; i += 4)
        {
            int position = Int(table, i);
            if (position < 0 || position % 4 != 0 || position > size - 4)
                throw new InvalidDataException("Неверное смещение в .relo или .imp.");
            result.Add(position);
        }
        return result;
    }

    internal static BinFiles Import(BinDocument document)
    {
        if (document.Format != Format || document.Version != 1)
            throw new InvalidDataException("Неизвестный формат или версия JSON ресурсов.");
        return new BinCodec(document.Source, document.CodePage).Rebuild(document.Assets);
    }

    private BinFiles Rebuild(List<BinAsset> assets)
    {
        if (assets.Count != entries.Count)
            throw new InvalidDataException("Число ресурсов не совпадает с .manifest.");

        using var output = new MemoryStream();
        var manifest = files.Manifest.ToArray();
        var relo = files.Relo.ToArray();
        var imp = files.Imp.ToArray();
        int copied = 0;
        for (int i = 0; i < assets.Count; i++)
        {
            var entry = entries[i];
            var asset = assets[i] ?? throw new InvalidDataException("Пустая запись ресурса.");
            var fields = Fields(entry);
            if (asset with { Fields = null } != entry.Asset || asset.Fields?.Count != fields?.Count)
                throw new InvalidDataException($"Нарушена структура ресурса {entry.Asset.Name}.");
            if (fields == null)
                continue;

            List<Edit> edits = [];
            foreach (var (key, field) in fields)
            {
                if (!asset.Fields!.TryGetValue(key, out string? text) || text == null || text.Contains('\0'))
                    throw new InvalidDataException($"Некорректное поле {asset.Name}, {key}.");
                if (text != field.Text)
                    edits.Add(new(field, encoding.GetBytes(text)));
            }
            if (edits.Count == 0)
                continue;

            output.Write(files.Bin.AsSpan(copied, asset.Offset - copied));
            var changed = Rewrite(files.Bin.AsSpan(asset.Offset, asset.Size), edits,
                relo.AsSpan(entry.Relocations), imp.AsSpan(entry.Imports));
            output.Write(changed);
            copied = asset.Offset + asset.Size;
            Put(manifest, entry.Record + 32, changed.Length);
            Put(manifest, 20, Math.Max(Int(manifest, 20), changed.Length));
        }
        if (copied == 0)
            return files;
        output.Write(files.Bin.AsSpan(copied));
        int delta = checked((int)output.Length - files.Bin.Length);
        Put(manifest, 16, checked(Int(manifest, 16) + delta));
        return new(output.ToArray(), manifest, relo, imp);
    }

    private sealed record Edit(Field Field, byte[] Bytes)
    {
        public int End => Field.Start + (Field.Length / 4 + 1) * 4;
        public int Delta => (Bytes.Length / 4 - Field.Length / 4) * 4;
    }

    private static byte[] Rewrite(ReadOnlySpan<byte> original, List<Edit> edits, Span<byte> relo, Span<byte> imp)
    {
        edits.Sort((a, b) => a.Field.Start.CompareTo(b.Field.Start));
        int size = original.Length;
        var result = new byte[checked(size + edits.Sum(e => e.Delta))];
        int from = 0, to = 0;
        foreach (var edit in edits)
        {
            if (edit.Field.Start < from || edit.End > size)
                throw new InvalidDataException("Перекрывающиеся строки ресурса.");
            int count = edit.Field.Start - from;
            original.Slice(from, count).CopyTo(result.AsSpan(to));
            edit.Bytes.CopyTo(result.AsSpan(to + count));
            to += count + (edit.Bytes.Length / 4 + 1) * 4;
            from = edit.End;
        }
        original[from..].CopyTo(result.AsSpan(to));

        int Shift(int offset)
        {
            if ((uint)offset > (uint)size)
                throw new InvalidDataException("Неверный указатель ресурса.");
            int shifted = offset;
            foreach (var edit in edits)
            {
                if (offset <= edit.Field.Start)
                    break;
                if (offset < edit.End)
                    throw new InvalidDataException("Указатель ведёт внутрь изменённой строки.");
                shifted += edit.Delta;
            }
            return shifted;
        }

        // Each .relo slot holds a local pointer. Each .imp slot holds an external ID.
        int index = 0;
        foreach (int slot in Offsets(relo, size))
        {
            int updated = Shift(slot);
            Put(relo, index, updated);
            Put(result, updated, Shift(Int(original, slot)));
            index += 4;
        }
        index = 0;
        foreach (int slot in Offsets(imp, size))
        {
            Put(imp, index, Shift(slot));
            index += 4;
        }
        foreach (var edit in edits)
            Put(result, Shift(edit.Field.Pointer - 4), edit.Bytes.Length);
        return result;
    }
}
