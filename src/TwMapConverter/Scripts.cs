namespace TwMapConverter;

internal sealed partial class MapCodec
{
    // Parameter numbers are specific to C&C 3, not Generals.
    private const int PositionType = 16;
    private const int TextType = 25;

    private Script ReadScript(ref MapReader reader, int depth) => new(
        reader.Text(), reader.Text(), reader.Text(), reader.Text(),
        reader.Boolean(), reader.Boolean(), reader.Boolean(),
        reader.Boolean(), reader.Boolean(), reader.Boolean(),
        reader.Int32(), reader.Take(7).ToArray(), reader.Text(), reader.Text(),
        ReadChildren(ref reader, depth));

    private void WriteScript(MapWriter writer, Script script, int depth)
    {
        writer.Text(script.Name);
        writer.Text(script.Comment);
        writer.Text(script.ConditionComment);
        writer.Text(script.ActionComment);
        writer.Write(script.Active);
        writer.Write(script.OneShot);
        writer.Write(script.Easy);
        writer.Write(script.Normal);
        writer.Write(script.Hard);
        writer.Write(script.Subroutine);
        writer.Write(script.EvaluationInterval);
        if (script.ExtraFlags.Length != 7)
            throw new InvalidDataException($"В extraFlags скрипта «{script.Name}» должно быть 7 байт.");
        writer.Write(script.ExtraFlags);
        writer.Text(script.Target);
        writer.Text(script.TargetFilter);
        WriteChildren(writer, script.Children, depth);
    }

    private Instruction ReadInstruction(ref MapReader reader, string type)
    {
        int opcode = reader.Int32();
        int key = reader.Int32();
        if ((byte)key != 3)
            throw new InvalidDataException($"Неверный тип имени операции {type}.");
        string operation = Name(key >>> 8);
        int count = reader.Count();
        var parameters = new List<Parameter>();
        for (int i = 0; i < count; i++)
        {
            int parameterType = reader.Int32();
            if (parameterType == PositionType)
            {
                parameters.Add(new Position(reader.Single(), reader.Single(), reader.Single()));
                continue;
            }

            int integer = reader.Int32();
            float real = reader.Single();
            string value = reader.Text();
            parameters.Add(parameterType == TextType
                ? new TextParameter(value, integer, real)
                : new ValueParameter(parameterType, integer, real, value));
        }
        return new Instruction(opcode, operation, parameters, reader.Int32(),
            type == "Condition" ? reader.Int32() : null);
    }

    private void WriteInstruction(MapWriter writer, string type, Instruction instruction)
    {
        if ((type == "Condition") != instruction.ConditionFlags.HasValue)
            throw new InvalidDataException("Поле conditionFlags обязательно только для Condition.");

        writer.Write(instruction.Opcode);
        writer.Write(PackedKey(instruction.Operation, 3));
        writer.Write(instruction.Parameters.Count);
        foreach (var parameter in Checked(instruction.Parameters))
        {
            switch (parameter)
            {
                case Position point:
                    writer.Write(PositionType);
                    writer.Write(point.X);
                    writer.Write(point.Y);
                    writer.Write(point.Z);
                    break;
                case TextParameter text:
                    writer.Write(TextType);
                    writer.Write(text.IntValue);
                    writer.Write(text.RealValue);
                    writer.Text(text.TextKey);
                    break;
                case ValueParameter value when value.ParameterType is not (PositionType or TextType):
                    writer.Write(value.ParameterType);
                    writer.Write(value.IntValue);
                    writer.Write(value.RealValue);
                    writer.Text(value.StringValue);
                    break;
                default:
                    throw new InvalidDataException("Для типов 16 и 25 нужны параметры position и text.");
            }
        }
        writer.Write(instruction.Flags);
        if (instruction.ConditionFlags is int flags)
            writer.Write(flags);
    }
}
