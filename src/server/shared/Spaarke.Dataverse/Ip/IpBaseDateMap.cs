using System.Collections.Frozen;

namespace Spaarke.Dataverse.Ip;

/// <summary>What <see cref="IpBaseDateMap.Resolve"/> found for a creating Action code.</summary>
public enum IpBaseDateMapKind
{
    /// <summary>A null, empty or whitespace code: a missing value, never the exemption (fail closed).</summary>
    NoCode,

    /// <summary>The code <see cref="IpBaseDateMap.NoActionSentinel"/>: the filing type creates no Action, so no base date is needed.</summary>
    Exempt,

    /// <summary>A known code: <see cref="IpBaseDateMapping.Column"/> is the base date the right needs.</summary>
    Column,

    /// <summary>A code the map does not list: such a right could never be docketed (fail closed, even with a date).</summary>
    Unknown,
}

/// <summary>The result of <see cref="IpBaseDateMap.Resolve"/>: <see cref="Column"/> is set only for <see cref="IpBaseDateMapKind.Column"/>.</summary>
public sealed record IpBaseDateMapping(IpBaseDateMapKind Kind, string? Column = null);

/// <summary>
/// spaarke-ip-module-r1 (DEF-40, data-onboarding D-ON-25): THE one map from a filing type's creating Action code
/// (<c>sprk_ipfilingtype_ref.sprk_creatingactioncode</c>) to the right's base-date column. A right in an active stage needs THE base date its
/// filing type's creating Action runs from; the code <see cref="NoActionSentinel"/> is the one exemption. Read, never copied, by the BFF's
/// base-date rule (<c>IpBaseDateRule</c>), its creating-Action raiser (<c>IpCreatingActionRaiser.BaseDateColumnOf</c>) and the registry's
/// <see cref="IpBaseDateRequiredCheck"/>, so the three cannot disagree. Read-only: the map is frozen.
/// </summary>
/// <remarks>
/// <para><b>Fail closed.</b> The code is trimmed and compared ordinally (<c>asset.filing.recorded</c> is not <see cref="FilingCode"/>). A code the
/// map does not list is <see cref="IpBaseDateMapKind.Unknown"/> and a null, empty or whitespace one is <see cref="IpBaseDateMapKind.NoCode"/>;
/// neither is ever exempt.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <c>IpCreatingActionRaiser.BaseDateColumnOf</c>, a BFF-internal switch.
/// (2) Extension: the registry (onboarding's bulk import) cannot reference the BFF, so the map moves here and the BFF's three readers forward to
/// it (one copy). (3) Cost of doing nothing: the import would hold a second copy of the map, which drifts when a creating Action code is added,
/// and imports would then accept or refuse rows the BFF decides the other way.</para>
/// <para>ADR-010: a static class; no DI registration.</para>
/// </remarks>
public static class IpBaseDateMap
{
    /// <summary>The filing type's creating Action code column.</summary>
    public const string CreatingActionCodeColumn = "sprk_creatingactioncode";

    /// <summary>The right's filing date column.</summary>
    public const string FilingDateColumn = "sprk_filingdate";

    /// <summary>The right's national (or regional) phase entry date column.</summary>
    public const string NationalPhaseEntryDateColumn = "sprk_nationalphaseentrydate";

    /// <summary>The creating Action code whose base date is the filing date.</summary>
    public const string FilingCode = "ASSET.FILING.RECORDED";

    /// <summary>The creating Action code whose base date is the national (or regional) phase entry date.</summary>
    public const string NationalPhaseEntryCode = "ASSET.NATIONAL_PHASE_ENTRY.RECORDED";

    /// <summary>The code that says, on purpose, "this filing type creates no Action" (EP-PAT-UP): no base date. Not a null or empty code.</summary>
    public const string NoActionSentinel = "NONE";

    /// <summary>
    /// The map: each creating Action code to its base-date column; <see cref="NoActionSentinel"/> to <c>null</c> (exempt). Keys are compared
    /// ordinally. Read it with <see cref="Resolve"/> to also get the trim and the fail-closed answers.
    /// </summary>
    public static IReadOnlyDictionary<string, string?> ColumnByActionCode { get; } = new Dictionary<string, string?>(StringComparer.Ordinal)
    {
        [FilingCode] = FilingDateColumn,
        [NationalPhaseEntryCode] = NationalPhaseEntryDateColumn,
        [NoActionSentinel] = null,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The right's base-date columns (the distinct columns of <see cref="ColumnByActionCode"/>), in map order.</summary>
    public static IReadOnlyList<string> BaseDateColumns { get; } = [FilingDateColumn, NationalPhaseEntryDateColumn];

    /// <summary>The map's answer for <paramref name="actionCode"/> (trimmed, ordinal): no code, exempt, a column, or unknown.</summary>
    public static IpBaseDateMapping Resolve(string? actionCode)
    {
        if (string.IsNullOrWhiteSpace(actionCode))
            return new IpBaseDateMapping(IpBaseDateMapKind.NoCode);

        if (!ColumnByActionCode.TryGetValue(actionCode.Trim(), out var column))
            return new IpBaseDateMapping(IpBaseDateMapKind.Unknown);

        return column is null
            ? new IpBaseDateMapping(IpBaseDateMapKind.Exempt)
            : new IpBaseDateMapping(IpBaseDateMapKind.Column, column);
    }
}
