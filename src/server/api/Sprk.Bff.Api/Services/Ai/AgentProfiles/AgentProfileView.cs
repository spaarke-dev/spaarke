using Sprk.Bff.Api.Services.Ai.Chat.Gate;

namespace Sprk.Bff.Api.Services.Ai.AgentProfiles;

// =============================================================================
// The profile page's read model (specialist-legal-agents-contracts-r2 task 030 · FR-26).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: AgentProfileResolver returns the compiled profile and the layer versions behind it (task 011), and AgentProfileWriter lists the
//     caller's editable layers and their versions. Neither shows a layer next to the firm's.
//   Extension: this adds only the presentation of "this layer against the firm layer" (what it adds, overrides, or leaves alone), computed from the
//     layer bodies the resolver already parsed. It is not a second ratchet: it never decides what is in force; the compiled profile is the
//     compiler's, returned as is.
//   Cost of doing nothing: the page cannot show where a lower layer departs from the firm (FR-26 "diff against the firm layer").
// =============================================================================

/// <summary>How one position of a layer stands against the firm layer.</summary>
/// <param name="TopicId">The catalogue topic id.</param>
/// <param name="Side">The side.</param>
/// <param name="Change">
/// <c>added</c> (the firm states nothing for this topic and side), <c>overrides-firm</c> (replaces an unlocked firm position),
/// <c>blocked-by-lock</c> (the firm position is locked, so this one is ignored at compile) or <c>same-as-firm</c>.
/// </param>
public sealed record FirmDiffPosition(string TopicId, [property: System.Text.Json.Serialization.JsonPropertyName("onBehalfOf")] string Side, string Change);

/// <summary>A list setting (tools or model tiers) against the firm's: what the layer narrows away and what it names that the firm does not allow.</summary>
/// <param name="RemovedFromFirm">In the firm's list, not in the layer's (the layer narrows them away). Empty when the layer states no list.</param>
/// <param name="NotInFirmIgnored">In the layer's list, not in the firm's (ignored: a lower layer cannot add).</param>
public sealed record FirmDiffSet(IReadOnlyList<string> RemovedFromFirm, IReadOnlyList<string> NotInFirmIgnored);

/// <summary>One lower layer against the firm layer.</summary>
/// <param name="Positions">Each of the layer's positions against the firm's, in the layer's order.</param>
/// <param name="FirmGateFloor">The firm's gate floor (tier name).</param>
/// <param name="LayerGateFloor">The layer's gate floor, or null when it states none.</param>
/// <param name="GateFloorEffect"><c>not-stated</c>, <c>same</c>, <c>raises</c> or <c>below-firm-ignored</c>.</param>
/// <param name="Tools">The tool list against the firm's.</param>
/// <param name="ModelTiers">The model-tier list against the firm's (tier names).</param>
/// <param name="FirmDefaultModelTier">The firm's default model tier.</param>
/// <param name="LayerDefaultModelTier">The layer's default model tier, or null when it states none.</param>
public sealed record FirmDiff(
    IReadOnlyList<FirmDiffPosition> Positions,
    string FirmGateFloor,
    string? LayerGateFloor,
    string GateFloorEffect,
    FirmDiffSet Tools,
    FirmDiffSet ModelTiers,
    string FirmDefaultModelTier,
    string? LayerDefaultModelTier);

/// <summary>One layer in force: where it comes from, its body, and (below the firm) its diff against the firm layer.</summary>
/// <param name="Layer">The layer.</param>
/// <param name="ProfileId">The <c>sprk_agentprofile</c> row.</param>
/// <param name="VersionId">The version in force.</param>
/// <param name="VersionNumber">Its number within the profile.</param>
/// <param name="Editable">True for the person layer and the matter layer; the firm and role layers are read-only here.</param>
/// <param name="Body">The layer body (agent-positions schema).</param>
/// <param name="DiffFromFirm">Null for the firm layer.</param>
public sealed record AgentProfileLayerView(
    ProfileLayerKind Layer, Guid ProfileId, Guid VersionId, int VersionNumber, bool Editable, ProfileLayer Body, FirmDiff? DiffFromFirm);

/// <summary>The compiled profile as the page shows it. Tier names, so the JSON does not depend on the host's enum options.</summary>
public sealed record CompiledProfileView(
    IReadOnlyList<AgentPosition> Positions,
    string GateFloor,
    IReadOnlyList<string> AllowedTools,
    IReadOnlyList<string> AllowedModelTiers,
    string DefaultModelTier,
    IReadOnlyList<ProfileLayerKind> Layers,
    IReadOnlyList<PositionOverride> Overrides,
    string VersionHash)
{
    /// <summary>The compiled profile, field for field.</summary>
    public static CompiledProfileView From(CompiledAgentProfile profile) => new(
        profile.Positions,
        profile.GateFloor.ToString(),
        profile.AllowedTools,
        profile.AllowedModelTiers.Select(t => t.ToString()).ToList(),
        profile.DefaultModelTier.ToString(),
        profile.Layers,
        profile.Overrides,
        profile.VersionHash);
}

/// <summary>
/// What the profile page shows for one caller: the compiled profile, each layer in force with its diff against the firm layer, and the layers the
/// caller can edit with their versions (for rollback).
/// </summary>
public sealed record AgentProfileView(
    CompiledProfileView Compiled,
    IReadOnlyList<AgentProfileLayerView> Layers,
    IReadOnlyList<AgentProfileEditableLayer> Editable)
{
    /// <summary>
    /// Builds the view from a resolved profile (its parsed layers and versions) and the caller's editable layers. <paramref name="matterWritable"/> is
    /// true only when the caller holds Write on the matter; the default is read-only, so a missing answer never offers an edit.
    /// </summary>
    public static AgentProfileView Build(
        AgentProfileResolution resolved, IReadOnlyList<AgentProfileEditableLayer> editable, bool matterWritable = false)
    {
        if (!resolved.IsResolved)
        {
            throw new ArgumentException("A refused resolution has no view.", nameof(resolved));
        }

        var firm = resolved.Layers.FirstOrDefault(l => l.Kind == ProfileLayerKind.Firm)
            ?? throw new ArgumentException("A resolved profile always has a firm layer.", nameof(resolved));

        var layers = new List<AgentProfileLayerView>(resolved.Layers.Count);
        for (var i = 0; i < resolved.Layers.Count; i++)
        {
            var body = resolved.Layers[i];
            var version = resolved.Versions[i];
            layers.Add(new AgentProfileLayerView(
                version.Layer,
                version.ProfileId,
                version.VersionId,
                version.VersionNumber,
                Editable: version.Layer == ProfileLayerKind.Person || (version.Layer == ProfileLayerKind.Matter && matterWritable),
                body,
                version.Layer == ProfileLayerKind.Firm ? null : Diff(firm, body)));
        }

        // The matter layer is editable only when the route proved the caller's Write on the matter (K9); with no proof it is read-only.
        var shown = editable.Select(e => e.Layer == ProfileLayerKind.Matter ? e with { Editable = matterWritable } : e).ToList();
        return new AgentProfileView(CompiledProfileView.From(resolved.Profile), layers, shown);
    }

    /// <summary>One layer against the firm layer. Reads what each layer states; decides nothing.</summary>
    internal static FirmDiff Diff(ProfileLayer firm, ProfileLayer layer)
    {
        var firmPositions = (firm.Positions ?? []).Where(p => p is not null).ToDictionary(p => (p.TopicId, p.Side), p => p);
        var positions = new List<FirmDiffPosition>();
        foreach (var position in layer.Positions ?? [])
        {
            if (position is null)
            {
                continue;
            }

            var change = !firmPositions.TryGetValue((position.TopicId, position.Side), out var inFirm) ? "added"
                : inFirm.Locked ? "blocked-by-lock"
                : string.Equals(inFirm.Text, position.Text, StringComparison.Ordinal) ? "same-as-firm"
                : "overrides-firm";
            positions.Add(new FirmDiffPosition(position.TopicId, position.Side, change));
        }

        var effect = layer.GateFloor is not { } layerFloor || firm.GateFloor is not { } firmFloor ? "not-stated"
            : RiskTierResolver.Severity(layerFloor) > RiskTierResolver.Severity(firmFloor) ? "raises"
            : RiskTierResolver.Severity(layerFloor) == RiskTierResolver.Severity(firmFloor) ? "same"
            : "below-firm-ignored";

        return new FirmDiff(
            positions,
            firm.GateFloor?.ToString() ?? string.Empty,
            layer.GateFloor?.ToString(),
            effect,
            SetDiff(firm.AllowedTools, layer.AllowedTools),
            SetDiff(firm.AllowedModelTiers?.Select(t => t.ToString()).ToList(), layer.AllowedModelTiers?.Select(t => t.ToString()).ToList()),
            firm.DefaultModelTier?.ToString() ?? string.Empty,
            layer.DefaultModelTier?.ToString());
    }

    private static FirmDiffSet SetDiff(IReadOnlyList<string>? firm, IReadOnlyList<string>? layer)
    {
        if (layer is null)
        {
            return new FirmDiffSet([], []);
        }

        var firmSet = new HashSet<string>(firm ?? [], StringComparer.Ordinal);
        var layerSet = new HashSet<string>(layer.Where(t => t is not null), StringComparer.Ordinal);
        return new FirmDiffSet(
            firmSet.Where(t => !layerSet.Contains(t)).Order(StringComparer.Ordinal).ToList(),
            layerSet.Where(t => !firmSet.Contains(t)).Order(StringComparer.Ordinal).ToList());
    }
}
