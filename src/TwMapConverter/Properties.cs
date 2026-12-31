using System.Text.Json;

namespace TwMapConverter;

internal sealed partial class MapCodec
{
    // Property and operation keys share a one-byte tag and a 24-bit table index.
    private int PackedKey(string name, byte tag)
    {
        int id = Id(name);
        if ((uint)id > 0xFFFFFF)
            throw new InvalidDataException($"Номер имени «{name}» не помещается в 24 бита.");
        return (id << 8) | tag;
    }

    private List<Property> ReadProperties(ref MapReader reader)
    {
        ushort count = reader.UInt16();
        var properties = new List<Property>();
        for (int i = 0; i < count; i++)
        {
            int key = reader.Int32();
            string name = Name(key >>> 8);
            byte type = (byte)key;
            object value = type switch
            {
                0 => reader.Boolean(),
                1 => reader.Int32(),
                2 => reader.Single(),
                3 or 5 => reader.Text(),
                4 => reader.WideText(),
                _ => throw new InvalidDataException($"Неизвестный тип {type} у свойства «{name}».")
            };
            properties.Add(new Property(name, type, JsonSerializer.SerializeToElement(value)));
        }
        return properties;
    }

    private void WriteProperties(MapWriter writer, List<Property> properties)
    {
        writer.Write(MapWriter.Length16(properties.Count));
        foreach (var property in Checked(properties))
        {
            writer.Write(PackedKey(property.Name, property.Type));
            var value = property.Value;
            switch (property.Type)
            {
                case 0:
                    writer.Write(value.GetBoolean());
                    break;
                case 1:
                    writer.Write(value.GetInt32());
                    break;
                case 2 when float.IsFinite(value.GetSingle()):
                    writer.Write(value.GetSingle());
                    break;
                case 3 or 5 when value.ValueKind == JsonValueKind.String:
                    writer.Text(value.GetString()!);
                    break;
                case 4 when value.ValueKind == JsonValueKind.String:
                    writer.WideText(value.GetString()!);
                    break;
                default:
                    throw new InvalidDataException($"Неверное значение свойства «{property.Name}».");
            }
        }
    }

    private Teams ReadTeams(ref MapReader reader)
    {
        var items = new List<List<Property>>();
        int count = reader.Count();
        for (int i = 0; i < count; i++)
            items.Add(ReadProperties(ref reader));
        return new Teams(items);
    }

    private Sides ReadSides(ref MapReader reader)
    {
        byte flags = reader.Byte();
        int count = reader.Count();
        var players = new List<Player>();
        for (int i = 0; i < count; i++)
        {
            var properties = ReadProperties(ref reader);
            var start = reader.Remaining;
            SkipBuildList(ref reader);
            players.Add(new Player(properties, start[..(start.Length - reader.Remaining.Length)].ToArray()));
        }
        return new Sides(flags, players);
    }

    private void WriteSides(MapWriter writer, Sides sides)
    {
        writer.Write(sides.Flags);
        writer.Write(sides.Players.Count);
        foreach (var player in Checked(sides.Players))
        {
            WriteProperties(writer, player.Properties);
            var buildList = new MapReader(player.BuildList, encoding);
            SkipBuildList(ref buildList);
            buildList.RequireEnd("buildList");
            writer.Write(player.BuildList);
        }
    }

    // SidesList v6 interleaves player properties and variable-length build orders.
    private static void SkipBuildList(ref MapReader reader)
    {
        int count = reader.Count();
        for (int i = 0; i < count; i++)
        {
            reader.Take(reader.UInt16());
            reader.Take(reader.UInt16());
            reader.Take(22);
            reader.Take(reader.UInt16());
            reader.Take(7);
        }
    }
}
