using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TwMapConverter;

internal sealed record MapDocument(
    string Format, int Version, int CodePage, List<Chunk> Chunks, byte[] SourceMap)
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowOutOfOrderMetadataProperties = true,
        AllowDuplicateProperties = false,
        MaxDepth = 192
    };
}

// At the top level, absent data means copy this chunk from sourceMap.
// Unknown nested chunks carry their bytes so scripts can be reordered.
internal sealed record Chunk(string Type, ushort Version, Payload? Data = null);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Container), "container")]
[JsonDerivedType(typeof(Group), "group")]
[JsonDerivedType(typeof(Script), "script")]
[JsonDerivedType(typeof(Instruction), "instruction")]
[JsonDerivedType(typeof(World), "world")]
[JsonDerivedType(typeof(Sides), "sides")]
[JsonDerivedType(typeof(Teams), "teams")]
[JsonDerivedType(typeof(Raw), "raw")]
internal abstract record Payload;

internal sealed record Container(List<Chunk> Children) : Payload;
internal sealed record Group(string Name, bool Active, bool Subroutine, List<Chunk> Children) : Payload;
internal sealed record Script(
    string Name, string Comment, string ConditionComment, string ActionComment,
    bool Active, bool OneShot, bool Easy, bool Normal, bool Hard, bool Subroutine,
    int EvaluationInterval, byte[] ExtraFlags, string Target, string TargetFilter,
    List<Chunk> Children) : Payload;
internal sealed record Instruction(
    int Opcode, string Operation, List<Parameter> Parameters, int Flags, int? ConditionFlags = null) : Payload;
internal sealed record Raw(byte[] Bytes) : Payload;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(ValueParameter), "value")]
[JsonDerivedType(typeof(TextParameter), "text")]
[JsonDerivedType(typeof(Position), "position")]
internal abstract record Parameter;
internal sealed record ValueParameter(int ParameterType, int IntValue, float RealValue, string StringValue) : Parameter;
internal sealed record TextParameter(string TextKey, int IntValue, float RealValue) : Parameter;
internal sealed record Position(float X, float Y, float Z) : Parameter;

internal sealed record Property(string Name, byte Type, JsonElement Value);
internal sealed record World(List<Property> Properties) : Payload;
internal sealed record Sides(byte Flags, List<Player> Players) : Payload;
internal sealed record Player(List<Property> Properties, byte[] BuildList);
internal sealed record Teams(List<List<Property>> Items) : Payload;
