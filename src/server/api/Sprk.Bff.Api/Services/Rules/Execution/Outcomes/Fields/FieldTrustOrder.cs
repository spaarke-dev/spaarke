using Microsoft.Extensions.Options;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;

/// <summary>A firm administrator's setting for one field (U-05 / D-DK-12, owner 2026-12-10).</summary>
public enum FieldWriteMode
{
    /// <summary>The default: the trust order (Human &gt; Feed &gt; Engine &gt; System default); a lower source holds.</summary>
    TrustOrder = 0,

    /// <summary>The engine never writes the field: every engine write is held.</summary>
    Never = 1,

    /// <summary>No held change between NON-human sources. A person's value is still never overwritten (design 14.1: cannot be turned off).</summary>
    Auto = 2,
}

/// <summary>
/// Options of the engine's field writes (section <c>Rules:FieldWrites</c>): the administrator's mode per field, keyed by the allow-list key
/// (<see cref="AllowedField.Key"/>). A field not named runs at <see cref="FieldWriteMode.TrustOrder"/>.
/// </summary>
/// <remarks>
/// R1 home of the setting. Its later home is the Dataverse-held docketing settings (DocketingSettings rule type, DK-SETTINGS, task 418:
/// <c>fieldWriteControl</c> in <c>content/docketing/settings/default-settings.json</c>). No startup validation: an empty section is the
/// default, and a value that does not bind faults the write (retried), never a silent default.
/// </remarks>
public sealed class FieldWriteOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Rules:FieldWrites";

    /// <summary>The mode per field (ordinal keys). Empty: every field at the trust order.</summary>
    public Dictionary<string, FieldWriteMode> Modes { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// The trust order (spaarke-rules-engine-r1 task 404; FR-17; U-05 / D-DK-12 option A, owner 2026-12-10): whether a writer may replace a
/// field's stored value. Pure. Decided in this order, the first that applies wins:
/// <list type="number">
/// <item>A person (an accepted held change) writes: Write. Their choice is recorded as an override.</item>
/// <item>Mode <see cref="FieldWriteMode.Never"/>: Hold (<see cref="NeverCode"/>), even over an empty value.</item>
/// <item>The field is empty: Write (the engine may fill an empty value without asking).</item>
/// <item>Provenance unknown (no entry, unreadable): Hold (<see cref="FailClosedManualValueGuard.ProvenanceUnknownCode"/>, fail closed).</item>
/// <item>The stored value is a person's (a Human entry, or a stale entry: changed outside the engine route): Hold (<see cref="ManualValueCode"/>).
/// No mode lifts this.</item>
/// <item>A source not on the field's ladder (a feed value on the statutory bar): Hold (<see cref="NotOnLadderCode"/>).</item>
/// <item>The writer wrote the stored value itself (the engine over its own earlier value): Write.</item>
/// <item>Mode <see cref="FieldWriteMode.Auto"/>: Write (no held change between non-human sources).</item>
/// <item>The writer ranks above the stored source: Write; otherwise Hold (<see cref="HigherSourceCode"/>).</item>
/// </list>
/// </summary>
internal static class FieldTrustOrder
{
    internal const string ManualValueCode = "engine_write.manual_value";
    internal const string NeverCode = "engine_write.admin_never";
    internal const string HigherSourceCode = "engine_write.higher_source";
    internal const string NotOnLadderCode = "engine_write.source_not_on_ladder";

    /// <summary>The decision for one field (see the class summary).</summary>
    internal static EngineFieldDecision Decide(AllowedField field, FieldValueSource writer, StoredProvenance stored, FieldWriteMode mode)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(stored);

        if (writer == FieldValueSource.Human)
            return EngineFieldDecision.Write;
        if (mode == FieldWriteMode.Never || !Enum.IsDefined(mode))
            return EngineFieldDecision.Hold(NeverCode);
        if (stored.Kind == StoredProvenanceKind.Empty)
            return EngineFieldDecision.Write;
        if (stored.EffectiveSource is not { } source)
            return EngineFieldDecision.Hold(FailClosedManualValueGuard.ProvenanceUnknownCode);
        if (source == FieldValueSource.Human)
            return EngineFieldDecision.Hold(ManualValueCode);
        if (!field.Ladder.Contains(source) || !field.Ladder.Contains(writer))
            return EngineFieldDecision.Hold(NotOnLadderCode);
        if (source == writer || mode == FieldWriteMode.Auto || writer > source)
            return EngineFieldDecision.Write;
        return EngineFieldDecision.Hold(HigherSourceCode);
    }
}

/// <summary>
/// Task 404's manual-value guard (task 305's hook, <see cref="IEngineManualValueGuard"/>): the trust order over the field's provenance
/// (<c>sprk_fieldprovenance</c>) and the administrator's mode. Replaces <see cref="FailClosedManualValueGuard"/> in DI
/// (<c>RulesModule.FieldOutcomes.cs</c>). The writer is the engine, or a person on the acceptance route
/// (<see cref="EngineRunKind.HeldChangeAccept"/>). A field not on the allow-list is held (fail closed): the writer only asks for its own
/// allow-listed members.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="FailClosedManualValueGuard"/>, which holds every stored value
/// because it has no provenance. (2) Extension: it is the seam's placeholder by design (task 305); this is the implementation the seam was made
/// for, and the placeholder stays as the guard of a build without this area. (3) Cost of doing nothing: the engine can never change its own
/// earlier value (every recalculation is held) and the owner's trust order and modes (U-05) are not applied.
/// </remarks>
internal sealed class TrustOrderManualValueGuard : IEngineManualValueGuard
{
    private readonly IOptionsMonitor<FieldWriteOptions> _options;

    public TrustOrderManualValueGuard(IOptionsMonitor<FieldWriteOptions> options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <inheritdoc />
    public Task<EngineFieldDecision> DecideAsync(EngineFieldWrite write, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(write);
        // The engine's write lookup (task 413a-1): the rule-nameable fields and the engine-only working due date.
        if (FieldAllowList.FindForWrite(write.Column) is not { Target: FieldTarget.EngineEvent } field)
            return Task.FromResult(EngineFieldDecision.Hold(FailClosedManualValueGuard.ProvenanceUnknownCode));

        // An unchanged value is no change: nothing is overwritten (the writer keeps its provenance as it is).
        if (Equals(write.CurrentValue, write.ProposedValue))
            return Task.FromResult(EngineFieldDecision.Write);

        var writer = write.Route.Kind == EngineRunKind.HeldChangeAccept ? FieldValueSource.Human : FieldValueSource.Engine;
        var stored = FieldProvenance.Of(write.StoredRow, write.Column, write.CurrentValue);
        return Task.FromResult(FieldTrustOrder.Decide(field, writer, stored, ModeOf(field.Key)));
    }

    /// <summary>The administrator's mode for a field (the trust order when none is set).</summary>
    internal FieldWriteMode ModeOf(string key) =>
        _options.CurrentValue.Modes.TryGetValue(key, out var mode) ? mode : FieldWriteMode.TrustOrder;
}
