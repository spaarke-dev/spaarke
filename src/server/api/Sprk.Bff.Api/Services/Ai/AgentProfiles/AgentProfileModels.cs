using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Ai.AgentProfiles;

// =============================================================================
// Agent profile layers and the compiled profile (specialist-legal-agents-contracts-r2
// task 003 · FR-15, FR-04, FR-16, FR-03). Pure value types: storage is task 011/030,
// the gate floor reaches RiskTierResolver in task 013, tool narrowing in task 011.
//
// Authority comes from the layer a value sits in, never from a value inside it: a
// position's Source and Locked are re-stamped by AgentProfileCompiler, so a lower
// layer cannot claim firm authority by writing "firm" or locked=true.
// =============================================================================

/// <summary>
/// The four profile layers, in compile order (firm → role → person → matter). The firm layer
/// is required; the others are optional. Each lower layer can only tighten what is above it.
/// Serialised lowercase (<c>firm</c>, <c>role</c>, <c>person</c>, <c>matter</c>), the agent-positions
/// schema's <c>layer</c> enum and the <see cref="AgentPosition.Source"/> names.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProfileLayerKind>))]
public enum ProfileLayerKind
{
    /// <summary>The firm's layer: the authority every other layer is checked against. Required.</summary>
    [JsonStringEnumMemberName("firm")]
    Firm,

    /// <summary>A role's layer (for example "commercial associate").</summary>
    [JsonStringEnumMemberName("role")]
    Role,

    /// <summary>The attorney's own layer.</summary>
    [JsonStringEnumMemberName("person")]
    Person,

    /// <summary>A matter's layer.</summary>
    [JsonStringEnumMemberName("matter")]
    Matter,
}

/// <summary>
/// One position: an override on a catalogue topic for one side, in plain text. The same five fields
/// as the agent-positions JSON schema (task 001), with the same camelCase names.
/// </summary>
public sealed record AgentPosition
{
    /// <summary>Catalogue topic id, for example <c>nda.term</c> (<c>^[a-z]+\.[a-z0-9-]+$</c>).</summary>
    [JsonPropertyName("topicId")]
    public required string TopicId { get; init; }

    /// <summary>
    /// The side the position is taken for: one of the schema's ten sides (<c>mutual</c>, <c>disclosing</c>,
    /// <c>receiving</c>, <c>customer</c>, <c>supplier</c>, <c>provider</c>, <c>licensor</c>, <c>licensee</c>,
    /// <c>controller</c>, <c>processor</c>).
    /// </summary>
    /// <remarks>The C# name is <c>Side</c> because <c>OnBehalfOf</c> is reserved for the run's on-behalf-of person (consolidation 063a's OnBehalfOfProducerGuardTests); the JSON name stays <c>onBehalfOf</c>.</remarks>
    [JsonPropertyName("onBehalfOf")]
    public required string Side { get; init; }

    /// <summary>The position, plain text, one thing: one line, no leading or trailing space, no control characters, at most 1500 characters.</summary>
    [JsonPropertyName("text")]
    public required string Text { get; init; }

    /// <summary>A locked position cannot be overridden by a lower layer. Meaningful on the firm layer only.</summary>
    [JsonPropertyName("locked")]
    public bool Locked { get; init; }

    /// <summary>
    /// The layer name the position comes from (<c>firm</c>, <c>role</c>, <c>person</c>, <c>matter</c>).
    /// In a compiled profile it is the layer the position was taken from, stamped by the compiler.
    /// </summary>
    [JsonPropertyName("source")]
    public required string Source { get; init; }
}

/// <summary>
/// One layer's input to the compiler. A null authority member means "this layer says nothing about it"
/// and the value from above stands. The firm layer must state every authority member.
/// <para>
/// Its JSON form is a layer body of <c>src/accelerators/core/schemas/agent-positions.schema.json</c>
/// (<c>layer</c>, <c>gateFloor</c>, <c>allowedTools</c>, <c>allowedModelTiers</c>, <c>defaultModelTier</c>,
/// <c>positions</c>): enums as their C# names, the layer lowercase, unstated authority members omitted.
/// The schema's optional <c>profileVersion</c> is storage metadata and is not part of the compiler input.
/// Change the schema and this record together.
/// </para>
/// </summary>
public sealed record ProfileLayer
{
    /// <summary>Which layer this is.</summary>
    [JsonPropertyName("layer")]
    public required ProfileLayerKind Kind { get; init; }

    /// <summary>The minimum gate tier for this caller. Lower layers may only raise it.</summary>
    [JsonPropertyName("gateFloor")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(EnumNameJsonConverter<GateRiskTier>))]
    public GateRiskTier? GateFloor { get; init; }

    /// <summary>The MCP tool names the caller may see. Lower layers may only narrow it.</summary>
    [JsonPropertyName("allowedTools")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? AllowedTools { get; init; }

    /// <summary>The model tiers a run may use. Lower layers may only narrow it.</summary>
    [JsonPropertyName("allowedModelTiers")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(EnumNameListJsonConverter<AiModelTier>))]
    public IReadOnlyList<AiModelTier>? AllowedModelTiers { get; init; }

    /// <summary>The model tier a run uses. Must be inside the allowed tiers in force.</summary>
    [JsonPropertyName("defaultModelTier")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(EnumNameJsonConverter<AiModelTier>))]
    public AiModelTier? DefaultModelTier { get; init; }

    /// <summary>This layer's positions, in authoring order. A topic id and side may appear once.</summary>
    [JsonPropertyName("positions")]
    public IReadOnlyList<AgentPosition> Positions { get; init; } = [];
}

/// <summary>
/// A lower layer replaced an unlocked firm position (non-blocking: the ratchet allows it). Listed so the profile
/// page can show where the firm's default no longer applies. Ids only; never the position text.
/// </summary>
/// <param name="TopicId">The topic id of the replaced position.</param>
/// <param name="Side">The side of the replaced position.</param>
/// <param name="Layer">The layer whose position replaced it.</param>
/// <param name="ReplacedLayer">The layer whose position was in force before (the firm, or a layer between).</param>
public sealed record PositionOverride(string TopicId, [property: JsonPropertyName("onBehalfOf")] string Side, ProfileLayerKind Layer, ProfileLayerKind ReplacedLayer);

/// <summary>
/// The compiled profile: what is in force for one caller after the ratchet. Every member is set;
/// there is no default anywhere (FR-03: a missing tier refuses).
/// </summary>
public sealed record CompiledAgentProfile
{
    /// <summary>
    /// The positions in force: the firm's in its order (overrides replace in place), then positions
    /// added by lower layers in layer and authoring order. <see cref="AgentPosition.Source"/> names the
    /// layer each came from; only firm positions can be <see cref="AgentPosition.Locked"/>.
    /// </summary>
    public required IReadOnlyList<AgentPosition> Positions { get; init; }

    /// <summary>The gate floor in force: the highest floor any layer set. Data for <c>RiskTierResolver</c> (task 013).</summary>
    public required GateRiskTier GateFloor { get; init; }

    /// <summary>The tool names in force, ordinal-sorted. Never wider than the firm's list (task 011 pre-filter).</summary>
    public required IReadOnlyList<string> AllowedTools { get; init; }

    /// <summary>The model tiers in force, ascending. Never wider than the firm's list.</summary>
    public required IReadOnlyList<AiModelTier> AllowedModelTiers { get; init; }

    /// <summary>The model tier every run passes (FR-03). Always one of <see cref="AllowedModelTiers"/>.</summary>
    public required AiModelTier DefaultModelTier { get; init; }

    /// <summary>The layers that were compiled, in compile order (always starts with <see cref="ProfileLayerKind.Firm"/>).</summary>
    public required IReadOnlyList<ProfileLayerKind> Layers { get; init; }

    /// <summary>
    /// Every replacement of an unlocked firm position by a lower layer, in compile order. Informational, not a
    /// violation: the ratchet allows it. Derived from the layers, so it is not part of <see cref="VersionHash"/>'s input.
    /// </summary>
    public IReadOnlyList<PositionOverride> Overrides { get; init; } = [];

    /// <summary>
    /// <c>sha256:</c> plus 64 lowercase hex digits over the canonical JSON of the input layers and the
    /// compiler version. Same layers in, same hash out; any change to an input changes it.
    /// </summary>
    public required string VersionHash { get; init; }
}

/// <summary>What a lower layer tried that the ratchet refused (or, for the lock and source kinds, ignored).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RatchetViolationKind>))]
public enum RatchetViolationKind
{
    /// <summary>The layer set a gate floor below the floor in force. The higher floor stays.</summary>
    GateFloorLowered,

    /// <summary>The layer listed tools outside the set in force. They are not added; the rest of the list still narrows.</summary>
    ToolsWidened,

    /// <summary>The layer listed model tiers outside the set in force. They are not added; the rest of the list still narrows.</summary>
    ModelTiersWidened,

    /// <summary>
    /// The layer's default model tier is outside the allowed tiers, or its narrowing would leave the default in
    /// force outside them with no replacement. The layer's model-tier change is not applied; the values in force stay.
    /// </summary>
    DefaultModelTierOutsideAllowed,

    /// <summary>The layer tried to override a locked firm position (also when it states that key twice). The firm position stays.</summary>
    LockedPositionOverride,

    /// <summary>A position below the firm layer was marked locked. The lock is ignored; the position applies unlocked.</summary>
    LockOutsideFirmLayer,

    /// <summary>A position's Source names a different layer from the one it sits in. It is treated as its real layer.</summary>
    SourceMismatch,

    /// <summary>
    /// A position is null or malformed (topic id, side, text, or a string that is not well-formed UTF-16). It is
    /// ignored; the value from above stays.
    /// </summary>
    InvalidPosition,

    /// <summary>The layer states the same topic and side more than once. All of them are ignored; the value from above stays.</summary>
    DuplicatePosition,

    /// <summary>
    /// The layer carries an undefined gate tier (ignored), a blank or malformed tool name (ignored, the rest of the
    /// list still narrows) or an undefined model tier (the layer's whole model-tier change is not applied).
    /// </summary>
    InvalidValue,
}

/// <summary>
/// One ratchet violation. <see cref="Subject"/> names what was refused (a topic and side, a tool, a tier)
/// using ids only; <see cref="Detail"/> never carries position text.
/// </summary>
public sealed record RatchetViolation(RatchetViolationKind Kind, ProfileLayerKind Layer, string Subject, string Detail);

/// <summary>Why no profile was compiled. Every code is a refusal; none falls back to a default profile.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AgentProfileRefusalCode>))]
public enum AgentProfileRefusalCode
{
    /// <summary>No firm layer was supplied.</summary>
    NoFirmLayer,

    /// <summary>The firm layer does not state every authority member (gate floor, tools, model tiers, default tier).</summary>
    FirmLayerIncomplete,

    /// <summary>The firm layer states something invalid (an undefined tier, a default outside its tiers, a bad or repeated position).</summary>
    FirmLayerInvalid,

    /// <summary>The same layer kind was supplied twice.</summary>
    DuplicateLayer,

    /// <summary>A layer is null or of an undefined kind.</summary>
    UnknownLayer,

    /// <summary>
    /// The compiled profile states more than <see cref="AgentProfileCompiler.MaxPositionsPerType"/> positions for one agreement type (the topic id
    /// prefix: <c>msa</c> for <c>msa.term</c>), counted over every side. A review returns one outcome per position of a type, so this bounds the size of
    /// every review result (specialist-legal-agents-contracts-r2 task 020; the MCP size rows measure it).
    /// </summary>
    TooManyPositions,
}

/// <summary>A refusal: the code and an id-only explanation.</summary>
public sealed record AgentProfileRefusal(AgentProfileRefusalCode Code, string Detail);

/// <summary>
/// The compiler's answer: either a <see cref="Profile"/> (with any <see cref="Violations"/> the ratchet refused)
/// or a <see cref="Refusal"/>, never both.
/// </summary>
public sealed record AgentProfileCompileResult
{
    /// <summary>The compiled profile; null when refused.</summary>
    public CompiledAgentProfile? Profile { get; init; }

    /// <summary>The refusal; null when compiled.</summary>
    public AgentProfileRefusal? Refusal { get; init; }

    /// <summary>What the ratchet refused or ignored, in compile order. Empty on a refusal.</summary>
    public IReadOnlyList<RatchetViolation> Violations { get; init; } = [];

    /// <summary>True when a profile was compiled.</summary>
    [MemberNotNullWhen(true, nameof(Profile))]
    public bool IsCompiled => Profile is not null;
}

/// <summary>
/// Reads and writes an enum as its exact C# member name (the agent-positions schema enums). Numbers, other casing
/// and comma lists are refused on read, so a body that would fail the schema does not deserialise either.
/// </summary>
internal sealed class EnumNameJsonConverter<TEnum> : JsonConverter<TEnum>
    where TEnum : struct, Enum
{
    public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        ReadName(ref reader);

    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());

    internal static TEnum ReadName(ref Utf8JsonReader reader)
    {
        var name = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
        if (name is null || !Enum.GetNames<TEnum>().Contains(name, StringComparer.Ordinal))
        {
            throw new JsonException($"Expected one of the {typeof(TEnum).Name} names.");
        }

        return Enum.Parse<TEnum>(name, ignoreCase: false);
    }
}

/// <summary>A list of enums written and read as their exact C# member names (see <see cref="EnumNameJsonConverter{TEnum}"/>).</summary>
internal sealed class EnumNameListJsonConverter<TEnum> : JsonConverter<IReadOnlyList<TEnum>>
    where TEnum : struct, Enum
{
    public override IReadOnlyList<TEnum> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            throw new JsonException($"Expected an array of {typeof(TEnum).Name} names.");
        }

        var items = new List<TEnum>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            items.Add(EnumNameJsonConverter<TEnum>.ReadName(ref reader));
        }

        return items;
    }

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<TEnum> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var item in value)
        {
            writer.WriteStringValue(item.ToString());
        }

        writer.WriteEndArray();
    }
}
