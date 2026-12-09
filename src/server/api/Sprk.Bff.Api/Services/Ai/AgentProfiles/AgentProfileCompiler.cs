using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.Ai.Chat.Gate;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Ai.AgentProfiles;

/// <summary>
/// Compiles the profile layers (firm → role → person → matter) into one <see cref="CompiledAgentProfile"/>
/// under an escalate-only ratchet (spec FR-15, FR-04, FR-16, FR-03). Pure and deterministic: no clock,
/// network, Dataverse or configuration; same layers in, same profile and version hash out.
///
/// <para><b>The ratchet</b>, applied to each lower layer in order against what is in force above it:</para>
/// <list type="bullet">
///   <item><b>Gate floor</b> only rises, on <see cref="RiskTierResolver"/>'s severity order (the gate's own scale;
///   no parallel one). A lower floor is a violation and the higher floor stays.</item>
///   <item><b>Allowed tools</b> and <b>allowed model tiers</b> only narrow: the result is the intersection. A listed
///   tool or tier outside the set in force is a violation and is not added.</item>
///   <item><b>Default model tier</b> must be inside the allowed tiers in force. A layer whose default, or whose
///   narrowing, would leave the default outside them has its model-tier change refused as a whole: the compiler
///   never picks a tier itself (FR-03).</item>
///   <item><b>Positions</b>, keyed by topic id and side: a <i>locked</i> firm position cannot be overridden; an unlocked
///   one is replaced in place (and listed in <see cref="CompiledAgentProfile.Overrides"/>); a lower layer may add
///   positions for keys not yet in force. Only the firm layer can lock, and a position's authority comes from the
///   layer it sits in, not from its own Source field.</item>
/// </list>
///
/// <para>
/// Input validity matches <c>src/accelerators/core/schemas/agent-positions.schema.json</c>: topic id pattern, the ten
/// sides, the one-line text rule and its 1500-character limit, and well-formed UTF-16 in every string.
/// </para>
///
/// <para>
/// A refused change never throws and never fails the compile: it is returned in
/// <see cref="AgentProfileCompileResult.Violations"/> and the higher-layer value stays. What does refuse the whole
/// compile is a missing, incomplete or invalid <i>firm</i> layer — there is never a default profile — and a compiled
/// set of more than <see cref="MaxPositionsPerType"/> positions for one agreement type
/// (<see cref="AgentProfileRefusalCode.TooManyPositions"/>: refused, never truncated). No input, however malformed,
/// makes <see cref="Compile"/> throw.
/// </para>
///
/// <para>
/// <b>Component Justification (CLAUDE.md §11)</b>: (1) <i>Existing</i> — <c>PromptSchemaOverrideMerger</c> merges
/// overrides freely; <see cref="RiskTierResolver"/> resolves one catalogue row's tier; neither compiles layers.
/// (2) <i>Extension</i> — the merger's contract is "a lower layer wins", the opposite of a ratchet, and the resolver
/// takes the compiled floor as data (task 013) rather than owning layer logic, so the gate stays one gate.
/// (3) <i>Cost of doing nothing</i> — no lower layer can be checked against the firm, so FR-15's "a lower layer cannot
/// loosen a firm position" and FR-04's escalate-only floor cannot hold.
/// </para>
/// </summary>
/// <remarks>
/// Registered as a concrete singleton in <c>AiModule</c> (ADR-010); stateless, so it is thread-safe.
/// </remarks>
public sealed partial class AgentProfileCompiler
{
    /// <summary>
    /// Part of every version hash. Change it whenever the compile rules or the canonical form change, so a stored
    /// version never names a profile the current compiler would build differently.
    /// </summary>
    internal const string CompilerVersion = "agent-profile-compiler/2";

    /// <summary>The schema's <c>text</c> maxLength, in Unicode code points (JSON Schema counts characters, not UTF-16 units).</summary>
    internal const int MaxTextLength = 1500;

    /// <summary>
    /// The most positions a compiled profile may state for one agreement type, counted over every side (the type is the topic id prefix, so
    /// <c>msa.term</c> and <c>msa.liability</c> are both <c>msa</c>): more refuses the compile (<see cref="AgentProfileRefusalCode.TooManyPositions"/>).
    /// A general contract review returns one outcome per position of one type and side, so this is the ceiling of a review's size; the MCP
    /// size rows (<c>McpSizeMeasurement</c>) measure a review at exactly this many positions. The agent-positions schema has no such cap.
    /// </summary>
    internal const int MaxPositionsPerType = 200;

    /// <summary>
    /// The sides a position may be held for: the agent-positions schema's <c>onBehalfOf</c> enum (playbook_parse
    /// SIDES plus the contract catalogues' party sides). A test pins this set to the schema file.
    /// </summary>
    internal static readonly FrozenSet<string> Sides = FrozenSet.ToFrozenSet(
        [
            "mutual", "disclosing", "receiving",
            "customer", "supplier", "provider",
            "licensor", "licensee", "controller", "processor",
        ],
        StringComparer.Ordinal);

    /// <summary>Compile order; also the order layers appear in the canonical form.</summary>
    private static readonly ProfileLayerKind[] LayerOrder =
        [ProfileLayerKind.Firm, ProfileLayerKind.Role, ProfileLayerKind.Person, ProfileLayerKind.Matter];

    /// <summary>The catalogue topic id shape (the same pattern as <c>PinnedNdaStandard</c>); <c>\z</c> so a trailing newline fails.</summary>
    [GeneratedRegex(@"^[a-z]+\.[a-z0-9-]+\z", RegexOptions.CultureInvariant)]
    internal static partial Regex TopicIdPattern();

    /// <summary>
    /// The schema's <c>text</c> pattern: one line, no control characters, no leading or trailing whitespace. The first
    /// and last characters also exclude control characters, which a bare <c>\S</c> would let through; <c>\z</c> so a
    /// trailing newline fails (.NET's <c>$</c> matches before one).
    /// </summary>
    [GeneratedRegex(@"^[^\s\u0000-\u001f](?:[^\u0000-\u001f]*[^\s\u0000-\u001f])?\z", RegexOptions.CultureInvariant)]
    internal static partial Regex TextPattern();

    /// <summary>The layer name used in <see cref="AgentPosition.Source"/>.</summary>
    public static string LayerName(ProfileLayerKind kind) => kind switch
    {
        ProfileLayerKind.Firm => "firm",
        ProfileLayerKind.Role => "role",
        ProfileLayerKind.Person => "person",
        ProfileLayerKind.Matter => "matter",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Undefined profile layer kind."),
    };

    /// <summary>
    /// Compiles the layers. Input order does not matter; each kind may appear once and the firm layer is required.
    /// A null list is treated as no layers (a refusal, never an exception).
    /// </summary>
    public AgentProfileCompileResult Compile(IReadOnlyList<ProfileLayer>? layers)
    {
        // ---- Structure: known kinds, each once, firm present. -------------------------------------------------
        var byKind = new Dictionary<ProfileLayerKind, ProfileLayer>();
        foreach (var layer in layers ?? [])
        {
            if (layer is null || !Enum.IsDefined(layer.Kind))
            {
                return Refuse(AgentProfileRefusalCode.UnknownLayer, "A layer is null or of an undefined kind.");
            }

            if (!byKind.TryAdd(layer.Kind, layer))
            {
                return Refuse(AgentProfileRefusalCode.DuplicateLayer, $"The {LayerName(layer.Kind)} layer is supplied more than once.");
            }
        }

        if (!byKind.TryGetValue(ProfileLayerKind.Firm, out var firm))
        {
            return Refuse(AgentProfileRefusalCode.NoFirmLayer, "No firm layer; a profile is never compiled without one.");
        }

        var ordered = LayerOrder.Where(byKind.ContainsKey).Select(k => byKind[k]).ToList();

        // ---- The firm layer sets every authority value; it is checked, never repaired. ----------------------------
        var firmRefusal = CheckFirmLayer(firm);
        if (firmRefusal is not null)
        {
            return new AgentProfileCompileResult { Refusal = firmRefusal };
        }

        var state = new CompileState(
            firm.GateFloor!.Value,
            new SortedSet<string>(firm.AllowedTools!, StringComparer.Ordinal),
            new SortedSet<AiModelTier>(firm.AllowedModelTiers!),
            firm.DefaultModelTier!.Value);

        var violations = new List<RatchetViolation>();
        var overrides = new List<PositionOverride>();
        ApplyPositions(state, firm, violations, overrides);

        // ---- Lower layers: each can only tighten what is in force above it. --------------------------------------
        foreach (var layer in ordered.Skip(1))
        {
            ApplyGateFloor(state, layer, violations);
            ApplyTools(state, layer, violations);
            ApplyModelTiers(state, layer, violations);
            ApplyPositions(state, layer, violations, overrides);
        }

        // ---- The compiled set is bounded per agreement type: a refusal, never a truncation (a dropped position is a silent gap). ----
        var overfull = state.Positions.Keys
            .GroupBy(key => TypeOf(key.TopicId), StringComparer.Ordinal)
            .Where(group => group.Count() > MaxPositionsPerType)
            .Select(group => group.Key)
            .Order(StringComparer.Ordinal)
            .FirstOrDefault();
        if (overfull is not null)
        {
            return Refuse(
                AgentProfileRefusalCode.TooManyPositions,
                $"The compiled profile states more than {MaxPositionsPerType} positions for the type '{overfull}'.");
        }

        var profile = new CompiledAgentProfile
        {
            Positions = state.PositionOrder.Select(key => state.Positions[key]).ToList(),
            GateFloor = state.GateFloor,
            AllowedTools = state.Tools.ToList(),
            AllowedModelTiers = state.ModelTiers.ToList(),
            DefaultModelTier = state.DefaultModelTier,
            Layers = ordered.Select(l => l.Kind).ToList(),
            Overrides = overrides,
            VersionHash = ComputeVersionHash(ordered),
        };

        return new AgentProfileCompileResult { Profile = profile, Violations = violations };
    }

    // =============================================================================================================
    // Firm layer
    // =============================================================================================================

    private static AgentProfileRefusal? CheckFirmLayer(ProfileLayer firm)
    {
        var missing = new List<string>();
        if (firm.GateFloor is null) missing.Add("gateFloor");
        if (firm.AllowedTools is null) missing.Add("allowedTools");
        if (firm.AllowedModelTiers is null) missing.Add("allowedModelTiers");
        if (firm.DefaultModelTier is null) missing.Add("defaultModelTier");
        if (missing.Count > 0)
        {
            return new AgentProfileRefusal(
                AgentProfileRefusalCode.FirmLayerIncomplete,
                $"The firm layer does not state: {string.Join(", ", missing)}.");
        }

        if (!Enum.IsDefined(firm.GateFloor!.Value))
        {
            return FirmInvalid("its gate floor is not a defined tier");
        }

        if (firm.AllowedTools!.Any(t => !IsValidToolName(t)))
        {
            return FirmInvalid("a tool name is blank or not well-formed UTF-16");
        }

        if (firm.AllowedModelTiers!.Any(t => !Enum.IsDefined(t)))
        {
            return FirmInvalid("a model tier is not a defined tier");
        }

        if (!Enum.IsDefined(firm.DefaultModelTier!.Value))
        {
            return FirmInvalid("its default model tier is not a defined tier");
        }

        if (!firm.AllowedModelTiers!.Contains(firm.DefaultModelTier!.Value))
        {
            return FirmInvalid("its default model tier is not one of its allowed model tiers");
        }

        var seen = new HashSet<(string, string)>();
        foreach (var position in firm.Positions ?? [])
        {
            var problem = PositionProblem(position);
            if (problem is not null)
            {
                return FirmInvalid($"a position is invalid ({problem})");
            }

            if (!seen.Add(Key(position!)))
            {
                return FirmInvalid($"it states {Subject(position!)} more than once");
            }
        }

        return null;

        static AgentProfileRefusal FirmInvalid(string why) =>
            new(AgentProfileRefusalCode.FirmLayerInvalid, $"The firm layer is invalid: {why}.");
    }

    // =============================================================================================================
    // Ratchet rules
    // =============================================================================================================

    private static void ApplyGateFloor(CompileState state, ProfileLayer layer, List<RatchetViolation> violations)
    {
        if (layer.GateFloor is not { } floor)
        {
            return;
        }

        if (!Enum.IsDefined(floor))
        {
            violations.Add(new(RatchetViolationKind.InvalidValue, layer.Kind, "gateFloor",
                $"Gate floor {floor} is not a defined tier; {state.GateFloor} stays."));
            return;
        }

        if (RiskTierResolver.Severity(floor) < RiskTierResolver.Severity(state.GateFloor))
        {
            violations.Add(new(RatchetViolationKind.GateFloorLowered, layer.Kind, "gateFloor",
                $"Gate floor {floor} is below {state.GateFloor} in force; {state.GateFloor} stays."));
            return;
        }

        state.GateFloor = floor;
    }

    private static void ApplyTools(CompileState state, ProfileLayer layer, List<RatchetViolation> violations)
    {
        if (layer.AllowedTools is not { } listed)
        {
            return;
        }

        if (listed.Any(t => !IsValidToolName(t)))
        {
            violations.Add(new(RatchetViolationKind.InvalidValue, layer.Kind, "allowedTools",
                "A blank or malformed tool name is ignored."));
        }

        var named = new SortedSet<string>(listed.Where(IsValidToolName).Select(t => t!), StringComparer.Ordinal);
        var widened = named.Where(t => !state.Tools.Contains(t)).ToList();
        if (widened.Count > 0)
        {
            violations.Add(new(RatchetViolationKind.ToolsWidened, layer.Kind, string.Join(", ", widened),
                "Tools outside the set in force are not added."));
        }

        state.Tools.IntersectWith(named);
    }

    private static void ApplyModelTiers(CompileState state, ProfileLayer layer, List<RatchetViolation> violations)
    {
        if (layer.AllowedModelTiers is null && layer.DefaultModelTier is null)
        {
            return;
        }

        // An undefined tier makes the layer's model-tier statement meaningless: refuse it as a whole, as InvalidValue
        // (not as a widening or a default outside the set, which would misdescribe it).
        if (layer.DefaultModelTier is { } statedDefault && !Enum.IsDefined(statedDefault))
        {
            violations.Add(new(RatchetViolationKind.InvalidValue, layer.Kind, "defaultModelTier",
                $"Default model tier {statedDefault} is not a defined tier; the layer's model-tier change is not applied."));
            return;
        }

        if (layer.AllowedModelTiers is { } stated && stated.Any(t => !Enum.IsDefined(t)))
        {
            violations.Add(new(RatchetViolationKind.InvalidValue, layer.Kind, "allowedModelTiers",
                "A model tier is not a defined tier; the layer's model-tier change is not applied."));
            return;
        }

        var candidate = new SortedSet<AiModelTier>(state.ModelTiers);
        if (layer.AllowedModelTiers is { } listed)
        {
            var widened = listed.Distinct().Where(t => !state.ModelTiers.Contains(t)).OrderBy(t => t).ToList();
            if (widened.Count > 0)
            {
                violations.Add(new(RatchetViolationKind.ModelTiersWidened, layer.Kind, string.Join(", ", widened),
                    "Model tiers outside the set in force are not added."));
            }

            candidate.IntersectWith(listed);
        }

        var candidateDefault = layer.DefaultModelTier ?? state.DefaultModelTier;
        if (!candidate.Contains(candidateDefault))
        {
            var why = layer.DefaultModelTier is { } layerDefault
                ? $"Default model tier {layerDefault} is outside the allowed tiers"
                : $"The narrowed tiers leave the default {state.DefaultModelTier} outside them and the layer states no default inside them";
            violations.Add(new(RatchetViolationKind.DefaultModelTierOutsideAllowed, layer.Kind, "defaultModelTier",
                $"{why}; the layer's model-tier change is not applied."));
            return;
        }

        state.ModelTiers.IntersectWith(candidate);
        state.DefaultModelTier = candidateDefault;
    }

    private static void ApplyPositions(
        CompileState state, ProfileLayer layer, List<RatchetViolation> violations, List<PositionOverride> overrides)
    {
        var isFirm = layer.Kind == ProfileLayerKind.Firm;
        var layerName = LayerName(layer.Kind);
        var positions = (layer.Positions ?? []).ToList();

        // A key stated twice in one layer is ambiguous: none of them applies (the firm layer was refused for this already).
        var duplicated = positions
            .Where(p => PositionProblem(p) is null)
            .GroupBy(p => Key(p!))
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet();
        foreach (var key in duplicated)
        {
            violations.Add(new(RatchetViolationKind.DuplicatePosition, layer.Kind, Subject(key),
                "The layer states this topic and side more than once; none of them applies."));

            // Ambiguity does not hide the attempt: stating a locked key at all is an override attempt.
            if (state.Positions.TryGetValue(key, out var lockedInForce) && lockedInForce.Locked)
            {
                violations.Add(new(RatchetViolationKind.LockedPositionOverride, layer.Kind, Subject(key),
                    $"The {lockedInForce.Source} position is locked; it stays."));
            }
        }

        foreach (var position in positions)
        {
            var problem = PositionProblem(position);
            if (problem is not null)
            {
                violations.Add(new(RatchetViolationKind.InvalidPosition, layer.Kind,
                    position is null ? "position" : SafeSubject(position), $"Ignored: {problem}."));
                continue;
            }

            var key = Key(position!);
            if (duplicated.Contains(key))
            {
                continue;
            }

            if (!string.Equals(position!.Source, layerName, StringComparison.Ordinal))
            {
                violations.Add(new(RatchetViolationKind.SourceMismatch, layer.Kind, Subject(key),
                    $"Source names another layer; the position is treated as {layerName}."));
            }

            var locked = position.Locked;
            if (locked && !isFirm)
            {
                violations.Add(new(RatchetViolationKind.LockOutsideFirmLayer, layer.Kind, Subject(key),
                    "Only the firm layer can lock a position; it applies unlocked."));
                locked = false;
            }

            if (state.Positions.TryGetValue(key, out var inForce))
            {
                if (inForce.Locked)
                {
                    violations.Add(new(RatchetViolationKind.LockedPositionOverride, layer.Kind, Subject(key),
                        $"The {inForce.Source} position is locked; it stays."));
                    continue;
                }

                if (state.FirmKeys.Contains(key))
                {
                    // Allowed (the firm did not lock it), but visible: the firm's default no longer applies here.
                    overrides.Add(new PositionOverride(key.TopicId, key.OnBehalfOf, layer.Kind, state.PositionLayers[key]));
                }
            }
            else
            {
                state.PositionOrder.Add(key);
                if (isFirm)
                {
                    state.FirmKeys.Add(key);
                }
            }

            state.Positions[key] = position with { Locked = locked, Source = layerName };
            state.PositionLayers[key] = layer.Kind;
        }
    }

    // =============================================================================================================
    // Input validity (parity with agent-positions.schema.json)
    // =============================================================================================================

    /// <summary>Why a position is null or malformed, or null when it is well formed. Never quotes the position text.</summary>
    private static string? PositionProblem(AgentPosition? position)
    {
        if (position is null)
        {
            return "the position is null";
        }

        if (position.TopicId is null || !IsWellFormedUtf16(position.TopicId) || !TopicIdPattern().IsMatch(position.TopicId))
        {
            return "the topic id is not a catalogue id (^[a-z]+\\.[a-z0-9-]+$)";
        }

        if (position.OnBehalfOf is null || !IsWellFormedUtf16(position.OnBehalfOf) || !Sides.Contains(position.OnBehalfOf))
        {
            return "onBehalfOf is not one of the schema's sides";
        }

        if (position.Text is null || !IsWellFormedUtf16(position.Text))
        {
            return "the text is missing or not well-formed UTF-16";
        }

        if (!TextPattern().IsMatch(position.Text))
        {
            return "the text is not one plain line (empty, a line break, a control character, or leading or trailing space)";
        }

        if (CodePointCount(position.Text) > MaxTextLength)
        {
            return $"the text is longer than {MaxTextLength} characters";
        }

        return null;
    }

    private static bool IsValidToolName(string? tool) => !string.IsNullOrWhiteSpace(tool) && IsWellFormedUtf16(tool);

    /// <summary>False when the string holds a lone (unpaired) surrogate, which no UTF-8 store or JSON text can carry.</summary>
    internal static bool IsWellFormedUtf16(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]))
                {
                    return false;
                }

                i++;
            }
            else if (char.IsLowSurrogate(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Unicode code points in well-formed UTF-16 (a surrogate pair counts once, as JSON Schema's maxLength does).</summary>
    private static int CodePointCount(string value)
    {
        var count = value.Length;
        for (var i = 0; i < value.Length - 1; i++)
        {
            if (char.IsHighSurrogate(value[i]) && char.IsLowSurrogate(value[i + 1]))
            {
                count--;
                i++;
            }
        }

        return count;
    }

    /// <summary>The agreement type of a well-formed topic id: the part before the dot (the catalogue practice prefix, <c>msa</c> for <c>msa.term</c>).</summary>
    private static string TypeOf(string topicId) => topicId[..topicId.IndexOf('.', StringComparison.Ordinal)];

    private static (string TopicId, string OnBehalfOf) Key(AgentPosition position) => (position.TopicId, position.OnBehalfOf);

    private static string Subject((string TopicId, string OnBehalfOf) key) => $"{key.TopicId} for {key.OnBehalfOf}";

    private static string Subject(AgentPosition position) => Subject(Key(position));

    /// <summary>A subject for a malformed position: its topic id only when that id is well formed (no echo of bad input).</summary>
    private static string SafeSubject(AgentPosition position) =>
        position.TopicId is not null && TopicIdPattern().IsMatch(position.TopicId) ? position.TopicId : "position";

    // =============================================================================================================
    // Version hash
    // =============================================================================================================

    /// <summary>
    /// SHA-256 over the canonical JSON of the inputs: the compiler version, the gate tier severity table the floor
    /// ratchet compares on (<see cref="RiskTierResolver.Severity"/>), then the layers in compile order, each with its
    /// authority members (null kept distinct from empty; tool and tier lists de-duplicated and sorted, since they are
    /// sets) and its positions in authoring order (order is kept, because it is the compiled order). A string that is
    /// not well-formed UTF-16 is written as an object of its UTF-16 code units, never as a JSON string, so it cannot
    /// collide with the replacement-character string a JSON writer would make of it.
    /// </summary>
    internal static string ComputeVersionHash(IReadOnlyList<ProfileLayer> orderedLayers) =>
        ComputeVersionHash(orderedLayers, RiskTierResolver.Severity);

    /// <summary>Test seam: the same canonical form with a given severity table.</summary>
    internal static string ComputeVersionHash(IReadOnlyList<ProfileLayer> orderedLayers, Func<GateRiskTier, int> severity)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            json.WriteStartObject();
            json.WriteString("compiler", CompilerVersion);

            json.WriteStartObject("tierSeverity");
            foreach (var tier in Enum.GetValues<GateRiskTier>())
            {
                json.WriteNumber(tier.ToString(), severity(tier));
            }

            json.WriteEndObject();

            json.WriteStartArray("layers");
            foreach (var layer in orderedLayers)
            {
                json.WriteStartObject();
                json.WriteString("kind", LayerName(layer.Kind));

                if (layer.GateFloor is { } floor) json.WriteString("gateFloor", floor.ToString());
                else json.WriteNull("gateFloor");

                if (layer.AllowedTools is { } tools)
                {
                    json.WriteStartArray("allowedTools");
                    foreach (var tool in tools.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
                    {
                        WriteCanonicalString(json, tool);
                    }

                    json.WriteEndArray();
                }
                else
                {
                    json.WriteNull("allowedTools");
                }

                if (layer.AllowedModelTiers is { } tiers)
                {
                    json.WriteStartArray("allowedModelTiers");
                    foreach (var tier in tiers.Distinct().Order())
                    {
                        json.WriteStringValue(tier.ToString());
                    }

                    json.WriteEndArray();
                }
                else
                {
                    json.WriteNull("allowedModelTiers");
                }

                if (layer.DefaultModelTier is { } defaultTier) json.WriteString("defaultModelTier", defaultTier.ToString());
                else json.WriteNull("defaultModelTier");

                json.WriteStartArray("positions");
                foreach (var position in layer.Positions ?? [])
                {
                    if (position is null)
                    {
                        json.WriteNullValue();
                        continue;
                    }

                    json.WriteStartObject();
                    json.WritePropertyName("topicId");
                    WriteCanonicalString(json, position.TopicId);
                    json.WritePropertyName("onBehalfOf");
                    WriteCanonicalString(json, position.OnBehalfOf);
                    json.WritePropertyName("text");
                    WriteCanonicalString(json, position.Text);
                    json.WriteBoolean("locked", position.Locked);
                    json.WritePropertyName("source");
                    WriteCanonicalString(json, position.Source);
                    json.WriteEndObject();
                }

                json.WriteEndArray();
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return "sha256:" + Convert.ToHexStringLower(SHA256.HashData(buffer.ToArray()));
    }

    /// <summary>
    /// A string value in the canonical form, injectively: null as JSON null, well-formed UTF-16 as a JSON string, and
    /// anything else as <c>{"utf16":"&lt;hex code units&gt;"}</c>.
    /// </summary>
    private static void WriteCanonicalString(Utf8JsonWriter json, string? value)
    {
        if (value is null)
        {
            json.WriteNullValue();
            return;
        }

        if (IsWellFormedUtf16(value))
        {
            json.WriteStringValue(value);
            return;
        }

        json.WriteStartObject();
        json.WriteString("utf16", string.Concat(value.Select(c => ((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture))));
        json.WriteEndObject();
    }

    // =============================================================================================================

    private static AgentProfileCompileResult Refuse(AgentProfileRefusalCode code, string detail) =>
        new() { Refusal = new AgentProfileRefusal(code, detail) };

    /// <summary>What is in force while the layers are applied.</summary>
    private sealed class CompileState(
        GateRiskTier gateFloor,
        SortedSet<string> tools,
        SortedSet<AiModelTier> modelTiers,
        AiModelTier defaultModelTier)
    {
        public GateRiskTier GateFloor { get; set; } = gateFloor;

        public SortedSet<string> Tools { get; } = tools;

        public SortedSet<AiModelTier> ModelTiers { get; } = modelTiers;

        public AiModelTier DefaultModelTier { get; set; } = defaultModelTier;

        public Dictionary<(string TopicId, string OnBehalfOf), AgentPosition> Positions { get; } = new();

        public List<(string TopicId, string OnBehalfOf)> PositionOrder { get; } = new();

        /// <summary>The layer each position in force came from.</summary>
        public Dictionary<(string TopicId, string OnBehalfOf), ProfileLayerKind> PositionLayers { get; } = new();

        /// <summary>The keys the firm layer stated (whose replacement is recorded as an override).</summary>
        public HashSet<(string TopicId, string OnBehalfOf)> FirmKeys { get; } = new();
    }
}
