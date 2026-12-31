using System.Buffers.Binary;

namespace TwMapConverter;

internal static class RefPack
{
    private const int MaxSize = 256 * 1024 * 1024;
    private const int Window = 1 << 17;
    private const int MaxMatch = 1028;

    internal static byte[] Decompress(ReadOnlySpan<byte> file)
    {
        if (file.Length < 13 || !file.StartsWith("EAR\0"u8) ||
            file[8] is not (0x10 or 0x90) || file[9] != 0xFB)
            throw new InvalidDataException("Неверный или неизвестный заголовок EAR/RefPack.");

        // EAR stores the size in little endian. RefPack repeats it in big endian.
        int pos = file[8] == 0x10 ? 13 : 14;
        if (file.Length < pos)
            throw new InvalidDataException("Обрыв заголовка RefPack.");
        int size = BinaryPrimitives.ReadInt32LittleEndian(file[4..]);
        int innerSize = pos == 13
            ? (file[10] << 16) | (file[11] << 8) | file[12]
            : BinaryPrimitives.ReadInt32BigEndian(file[10..]);
        if (size != innerSize || size < 0 || size > MaxSize)
            throw new InvalidDataException("Некорректный размер EAR/RefPack или превышен лимит 256 МиБ.");

        var result = new byte[size];
        int written = 0;
        while (pos < file.Length)
        {
            int op = file[pos++];
            int extra = op < 0x80 ? 1 : op < 0xC0 ? 2 : op < 0xE0 ? 3 : 0;
            if (extra > file.Length - pos)
                throw new InvalidDataException("Обрыв команды RefPack.");

            int literals = op & 3;
            int length = 0;
            int distance = 0;
            if (op < 0x80)
            {
                length = ((op >> 2) & 7) + 3;
                distance = (((op & 0x60) << 3) | file[pos]) + 1;
            }
            else if (op < 0xC0)
            {
                literals = file[pos] >> 6;
                length = (op & 0x3F) + 4;
                distance = (((file[pos] & 0x3F) << 8) | file[pos + 1]) + 1;
            }
            else if (op < 0xE0)
            {
                length = (((op & 0x0C) << 6) | file[pos + 2]) + 5;
                distance = (((op & 0x10) << 12) | (file[pos] << 8) | file[pos + 1]) + 1;
            }
            else if (op < 0xFC)
            {
                literals = (op - 0xDF) * 4;
            }
            pos += extra;
            if (literals > file.Length - pos || literals + length > size - written ||
                distance > written + literals)
                throw new InvalidDataException($"Команда RefPack выходит за границы данных на позиции {pos}.");

            file.Slice(pos, literals).CopyTo(result.AsSpan(written));
            pos += literals;
            written += literals;
            // Copies can overlap, e.g. a distance of 1 repeats the preceding byte.
            for (int i = 0; i < length; i++, written++)
                result[written] = result[written - distance];

            if (op >= 0xFC)
            {
                if (written != size || pos != file.Length)
                    throw new InvalidDataException("Конец потока RefPack не совпадает с размером данных.");
                return result;
            }
        }
        throw new InvalidDataException("Отсутствует маркер конца RefPack.");
    }

    internal static byte[] Compress(ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxSize)
            throw new InvalidDataException("Размер данных RefPack превышает 256 МиБ.");

        using var output = new MemoryStream();
        output.Write("EAR\0"u8);
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, data.Length);
        output.Write(size);
        bool wide = data.Length >= 1 << 24;
        output.WriteByte(wide ? (byte)0x90 : (byte)0x10);
        output.WriteByte(0xFB);
        BinaryPrimitives.WriteInt32BigEndian(size, data.Length);
        output.Write(wide ? size : size[1..]);

        // Index triples in the sliding window, including those inside matches.
        var heads = new int[1 << 16];
        Array.Fill(heads, -1);
        var previous = new int[Window];
        int pending = 0;
        for (int pos = 0; pos <= data.Length - 3; pos++)
        {
            int key = ((data[pos] * 251 + data[pos + 1]) * 251 + data[pos + 2]) & 0xFFFF;
            int candidate = heads[key];
            previous[pos % Window] = candidate;
            heads[key] = pos;
            if (pos < pending)
                continue;

            int best = 0;
            int distance = 0;
            var lookahead = data.Slice(pos, Math.Min(MaxMatch, data.Length - pos));
            // Limit the search cost even for highly repetitive input.
            for (int tries = 0; tries < 32 && candidate >= 0 && pos - candidate < Window; tries++)
            {
                int gap = pos - candidate;
                int length = lookahead.CommonPrefixLength(data[candidate..]);
                int minimum = gap <= 1024 ? 3 : gap <= 16384 ? 4 : 5;
                if (length > best && length >= minimum)
                {
                    best = length;
                    distance = gap;
                    if (best == lookahead.Length)
                        break;
                }
                candidate = previous[candidate % Window];
            }
            if (best == 0)
                continue;

            int tail = WriteLiterals(output, data[pending..pos]);
            WriteMatch(output, tail, distance, best);
            output.Write(data[(pos - tail)..pos]);
            pending = pos + best;
        }

        int remaining = WriteLiterals(output, data[pending..]);
        output.WriteByte((byte)(0xFC | remaining));
        output.Write(data[^remaining..]);
        return output.ToArray();
    }

    // Literal blocks use multiples of four. The next command carries the remainder.
    private static int WriteLiterals(Stream output, ReadOnlySpan<byte> bytes)
    {
        while (bytes.Length >= 4)
        {
            int groups = Math.Min(28, bytes.Length / 4);
            output.WriteByte((byte)(0xDF + groups));
            output.Write(bytes[..(4 * groups)]);
            bytes = bytes[(4 * groups)..];
        }
        return bytes.Length;
    }

    private static void WriteMatch(Stream output, int tail, int distance, int length)
    {
        int offset = distance - 1;
        if (distance <= 1024 && length <= 10)
        {
            output.WriteByte((byte)(((offset >> 8) << 5) | ((length - 3) << 2) | tail));
            output.WriteByte((byte)offset);
        }
        else if (distance <= 16384 && length <= 67)
        {
            output.WriteByte((byte)(0x80 | (length - 4)));
            output.WriteByte((byte)((tail << 6) | (offset >> 8)));
            output.WriteByte((byte)offset);
        }
        else
        {
            output.WriteByte((byte)(0xC0 | ((offset >> 16) << 4) | (((length - 5) >> 8) << 2) | tail));
            output.WriteByte((byte)(offset >> 8));
            output.WriteByte((byte)offset);
            output.WriteByte((byte)(length - 5));
        }
    }
}
