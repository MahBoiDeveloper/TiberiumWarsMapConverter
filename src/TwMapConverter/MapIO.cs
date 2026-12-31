using System.Buffers.Binary;
using System.Text;

namespace TwMapConverter;

internal static class MapEncoding
{
    internal static readonly Encoding Utf16 = new UnicodeEncoding(false, false, true);

    internal static Encoding Get(int codePage)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if (codePage is not (1251 or 1252 or 65001))
            throw new InvalidDataException("Допустимые кодовые страницы — 1251, 1252 и 65001.");
        return Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }
}

// Each child reader sees only the declared payload of its own chunk.
internal ref struct MapReader(ReadOnlySpan<byte> data, Encoding encoding)
{
    internal ReadOnlySpan<byte> Remaining = data;

    internal ReadOnlySpan<byte> Take(int length)
    {
        if ((uint)length > (uint)Remaining.Length)
            throw new InvalidDataException($"Ожидалось {length} байт, доступно {Remaining.Length}.");
        var bytes = Remaining[..length];
        Remaining = Remaining[length..];
        return bytes;
    }

    internal byte Byte() => Take(1)[0];
    internal ushort UInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
    internal int Int32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
    internal float Single() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));
    internal string Text() => encoding.GetString(Take(UInt16()));
    internal string WideText() => MapEncoding.Utf16.GetString(Take(2 * UInt16()));

    internal bool Boolean() => Byte() switch
    {
        0 => false,
        1 => true,
        _ => throw new InvalidDataException("Неверное логическое значение.")
    };

    internal int Count()
    {
        int count = Int32();
        if ((uint)count > (uint)Remaining.Length)
            throw new InvalidDataException($"Недопустимое количество элементов {count}.");
        return count;
    }

    internal void RequireEnd(string type)
    {
        if (!Remaining.IsEmpty)
            throw new InvalidDataException($"В конце {type} осталось {Remaining.Length} непрочитанных байт.");
    }
}

internal sealed class MapWriter(MemoryStream stream, Encoding encoding) : BinaryWriter(stream, Encoding.UTF8, true)
{
    internal void Text(string value)
    {
        var bytes = encoding.GetBytes(value);
        Write(Length16(bytes.Length));
        Write(bytes);
    }

    internal void WideText(string value)
    {
        Write(Length16(value.Length));
        Write(MapEncoding.Utf16.GetBytes(value));
    }

    internal static ushort Length16(int length) => length <= ushort.MaxValue
        ? (ushort)length
        : throw new InvalidDataException($"Длина {length} превышает предел 65535.");

    // Reserve the size field, then patch it after all descendants have been written.
    internal long BeginChunk(int id, ushort version)
    {
        Write(id);
        Write(version);
        Write(0);
        return BaseStream.Position;
    }

    internal void EndChunk(long start)
    {
        long end = BaseStream.Position;
        BaseStream.Position = start - sizeof(int);
        Write(checked((int)(end - start)));
        BaseStream.Position = end;
    }
}
