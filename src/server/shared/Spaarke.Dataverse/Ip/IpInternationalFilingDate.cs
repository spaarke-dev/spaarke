using System.Collections.Frozen;
using System.Globalization;

namespace Spaarke.Dataverse.Ip;

/// <summary>Where a right's filing date comes from, by its filing type's route.</summary>
public enum IpFilingDateOrigin
{
    /// <summary>The right itself: every route but the four below.</summary>
    Own = 0,

    /// <summary>The PCT application: the national and the regional phase.</summary>
    PctApplication,

    /// <summary>The European patent: the validation and the unitary patent.</summary>
    EuropeanPatent,
}

/// <summary>What a write knows of the procedural parent of a right whose filing date comes from its parent.</summary>
public enum IpPctParentState
{
    /// <summary>The right names no parent.</summary>
    None,

    /// <summary>The parent, its filing type or its filing date could not be read. Never "none recorded".</summary>
    Unreadable,

    /// <summary>The parent was read.</summary>
    Read,
}

/// <summary>The parent as the filing date rule reads it: its filing type's code and its filing date.</summary>
public sealed record IpPctParent
{
    private IpPctParent(IpPctParentState state, string? filingTypeCode = null, DateOnly? filingDate = null)
    {
        State = state;
        FilingTypeCode = filingTypeCode;
        FilingDate = filingDate;
    }

    /// <summary>The right names no parent.</summary>
    public static IpPctParent None { get; } = new(IpPctParentState.None);

    /// <summary>The parent could not be read.</summary>
    public static IpPctParent Unreadable { get; } = new(IpPctParentState.Unreadable);

    /// <summary>A parent that was read.</summary>
    public static IpPctParent Of(string? filingTypeCode, DateOnly? filingDate) => new(IpPctParentState.Read, filingTypeCode, filingDate);

    /// <summary>What is known of the parent.</summary>
    public IpPctParentState State { get; }

    /// <summary>The parent's filing type's code.</summary>
    public string? FilingTypeCode { get; }

    /// <summary>The parent's filing date.</summary>
    public DateOnly? FilingDate { get; }

    /// <summary>The recorded filing date a right takes from this parent: the parent's own when the parent is what <paramref name="origin"/> names; otherwise
    /// <c>null</c>.</summary>
    public DateOnly? RecordedDate(IpFilingDateOrigin origin) => IpInternationalFilingDate.IsOrigin(origin, FilingTypeCode) ? FilingDate : null;
}

/// <summary>What the filing date rule came to.</summary>
public enum IpFilingDateDecisionKind
{
    /// <summary>The filing date stays as the row gives it.</summary>
    Admit,

    /// <summary>The filing date becomes <see cref="IpFilingDateDecision.Date"/>.</summary>
    Set,

    /// <summary>The write is refused with <see cref="IpFilingDateDecision.Code"/>.</summary>
    Refuse,

    /// <summary>The parent could not be read: the writer's own rule applies.</summary>
    ParentUnreadable,
}

/// <summary>The decision: the date to set, or the refusal's code (<see cref="IpRefusalCodes"/>).</summary>
public sealed record IpFilingDateDecision(IpFilingDateDecisionKind Kind, DateOnly? Date = null, string? Code = null)
{
    /// <summary>Admitted as given.</summary>
    public static IpFilingDateDecision Admit { get; } = new(IpFilingDateDecisionKind.Admit);

    /// <summary>The parent could not be read.</summary>
    public static IpFilingDateDecision ParentUnreadable { get; } = new(IpFilingDateDecisionKind.ParentUnreadable);

    /// <summary>The date to set.</summary>
    public static IpFilingDateDecision Set(DateOnly date) => new(IpFilingDateDecisionKind.Set, Date: date);

    /// <summary>The refusal.</summary>
    public static IpFilingDateDecision Refuse(string code) => new(IpFilingDateDecisionKind.Refuse, Code: code);
}

/// <summary>
/// spaarke-ip-module-r1: the filing date of a right on one of the two phase routes (national, regional) is the filing date of its PCT
/// application (its procedural parent, <see cref="PctApplicationCode"/>); that of a validation or a unitary patent is the filing date of its European
/// patent (its procedural parent, <see cref="EuropeanPatentCodes"/>). The ONE decision (<see cref="Decide"/>) every writer of
/// <c>sprk_filingdate</c> asks: the BFF's create, base-date change and key-field change (<c>IpInternationalFilingDateRule</c>), and the import
/// (<see cref="IpInternationalFilingDateDerivation"/>, <see cref="IpInternationalFilingDateCheck"/>). Pure: it reads nothing.
/// </summary>
/// <remarks>
/// <para><b>The recorded date</b> is the parent's own filing date. A write that gives none gets it; the same date is admitted; another
/// date, or a clear, is refused. It is never compared with the entry date.</para>
/// <para><b>None recorded.</b> A date is a person's or an import's. On a phase route it must be before the entry date; a validation and a unitary patent
/// have no entry date to compare with. No date is admitted without one.</para>
/// <para><b>A parent of another type</b> records no date for the right. Whether the right may have it is for the classification to say
/// (<see cref="IpClassification"/>).</para>
/// <para><b>Not read is not "none recorded"</b> (<see cref="IpPctParentState.Unreadable"/>): each writer has its own answer.</para>
/// <para><b>Limit.</b> The parent is read before the right is written, and the two are not one transaction. A PCT application whose date
/// changes in between is found by the comparison that follows a changed PCT date, not here.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <see cref="IpBaseDateMap"/> says which date a right needs, and
/// <c>IpFilingDateFact</c> judges a stored date for the fact document. (2) Extension: neither decides what a write sets, and the import cannot call
/// a BFF type. (3) Cost of doing nothing: a right entered from the PCT keeps no filing date, or one that is not the international one.</para>
/// </remarks>
public static class IpInternationalFilingDate
{
    /// <summary>The filing type code of a PCT application.</summary>
    public const string PctApplicationCode = "WO-PAT-PCT";

    /// <summary>Filing type route: national phase of a PCT application.</summary>
    public const long NationalPhaseRoute = 659490002;

    /// <summary>Filing type route: regional phase of a PCT application.</summary>
    public const long RegionalPhaseRoute = 659490004;

    /// <summary>Filing type route: unitary effect of a European patent.</summary>
    public const long UnitaryRoute = 659490005;

    /// <summary>Filing type route: national part of a European patent (validation).</summary>
    public const long ValidationRoute = 659490006;

    /// <summary>Every route a filing type can have: the option set <c>sprk_ipfilingtype_ref.sprk_route</c>.</summary>
    public static IReadOnlySet<long> Routes { get; } = new long[]
    {
        659490000, 659490001, NationalPhaseRoute, 659490003, RegionalPhaseRoute, UnitaryRoute, ValidationRoute,
        659490007, 659490008, 659490009, 659490010, 659490011,
    }.ToFrozenSet();

    /// <summary>The filing type codes of a European patent: filed at the office, entered from the PCT, or divided out of another one.</summary>
    public static IReadOnlySet<string> EuropeanPatentCodes { get; } = new[] { "EP-PAT-APP", "EP-PAT-EPCT", "EP-PAT-DIV" }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Whether a filing type's route enters a phase of a PCT application.</summary>
    public static bool IsPhaseRoute(long? route) => OriginOf(route) == IpFilingDateOrigin.PctApplication;

    /// <summary>Where the filing date of a right on <paramref name="route"/> comes from. A write asks <see cref="KnownOriginOf"/>.</summary>
    public static IpFilingDateOrigin OriginOf(long? route) => route switch
    {
        NationalPhaseRoute or RegionalPhaseRoute => IpFilingDateOrigin.PctApplication,
        UnitaryRoute or ValidationRoute => IpFilingDateOrigin.EuropeanPatent,
        _ => IpFilingDateOrigin.Own,
    };

    /// <summary>Where the filing date of a right with a filing type on <paramref name="route"/> comes from, for a write; <c>null</c> when the type names no
    /// route or one that is not in <see cref="Routes"/>: it is not known, which is never "from the right itself".</summary>
    public static IpFilingDateOrigin? KnownOriginOf(long? route) => route is { } value && Routes.Contains(value) ? OriginOf(value) : null;

    /// <summary>Whether a parent with the filing type <paramref name="filingTypeCode"/> is what <paramref name="origin"/> names.</summary>
    public static bool IsOrigin(IpFilingDateOrigin origin, string? filingTypeCode) => origin switch
    {
        IpFilingDateOrigin.PctApplication => string.Equals(filingTypeCode, PctApplicationCode, StringComparison.Ordinal),
        IpFilingDateOrigin.EuropeanPatent => filingTypeCode is not null && EuropeanPatentCodes.Contains(filingTypeCode),
        _ => false,
    };

    /// <summary>Whether other rights can take their filing date from a right with the filing type <paramref name="filingTypeCode"/>.</summary>
    public static bool GivesItsDate(string? filingTypeCode) =>
        IsOrigin(IpFilingDateOrigin.PctApplication, filingTypeCode) || IsOrigin(IpFilingDateOrigin.EuropeanPatent, filingTypeCode);

    /// <summary>
    /// The decision on a right as it will be written.
    /// </summary>
    /// <param name="origin">Where its filing date comes from, by its filing type's route (<see cref="OriginOf"/>).</param>
    /// <param name="parent">Its procedural parent as it will be.</param>
    /// <param name="namesFilingDate">Whether the request names the filing date. A create that gives an empty one does not; an update that clears it does.</param>
    /// <param name="filingDate">Its filing date as it will be.</param>
    /// <param name="entryDate">Its national phase entry date as it will be. It counts on a phase route only.</param>
    public static IpFilingDateDecision Decide(
        IpFilingDateOrigin origin, IpPctParent parent, bool namesFilingDate, DateOnly? filingDate, DateOnly? entryDate)
    {
        ArgumentNullException.ThrowIfNull(parent);
        if (origin == IpFilingDateOrigin.Own)
            return IpFilingDateDecision.Admit;
        if (parent.State == IpPctParentState.Unreadable)
            return IpFilingDateDecision.ParentUnreadable;

        if (parent.RecordedDate(origin) is { } recorded)
        {
            if (filingDate == recorded)
                return IpFilingDateDecision.Admit;
            if (!namesFilingDate)
                return IpFilingDateDecision.Set(recorded);
            return IpFilingDateDecision.Refuse(
                origin == IpFilingDateOrigin.EuropeanPatent ? IpRefusalCodes.FilingDateNotEuropean : IpRefusalCodes.FilingDateNotPct);
        }

        return origin == IpFilingDateOrigin.PctApplication ? AgainstEntry(filingDate, entryDate) : IpFilingDateDecision.Admit;
    }

    /// <summary>A filing date that is not the recorded one, against the entry date: it must be before it. Either one empty is admitted.</summary>
    public static IpFilingDateDecision AgainstEntry(DateOnly? filingDate, DateOnly? entryDate)
    {
        if (filingDate is not { } filed || entryDate is not { } entered || filed < entered)
            return IpFilingDateDecision.Admit;
        return IpFilingDateDecision.Refuse(filed == entered ? IpRefusalCodes.FilingDateIsEntryDate : IpRefusalCodes.FilingDateAfterEntry);
    }

    /// <summary>The words of a refusal <see cref="Decide"/> gives. They name dates, never a value of one.</summary>
    public static string Detail(string code) => code switch
    {
        IpRefusalCodes.FilingDateNotPct => "The filing date must be the filing date of the PCT application.",
        IpRefusalCodes.FilingDateNotEuropean => "The filing date must be the filing date of the European patent.",
        IpRefusalCodes.FilingDateIsEntryDate =>
            "The filing date is the same day as the national-phase entry date. Give the filing date of the PCT application.",
        IpRefusalCodes.FilingDateAfterEntry =>
            "The filing date is after the national-phase entry date. Give the filing date of the PCT application.",
        _ => throw new ArgumentOutOfRangeException(nameof(code), code, "Not a refusal of this rule."),
    };

    /// <summary>
    /// A date column's value as a row or a reader holds it: a <see cref="DateTime"/> (its own year, month and day, never converted), a
    /// <see cref="DateOnly"/>, or text as the Web API answers it (<c>yyyy-MM-dd</c>, a time after it ignored). Null and blank text are "no date".
    /// </summary>
    /// <returns><c>false</c> for any other value: what it holds is not known, which is never "no date".</returns>
    public static bool TryReadDate(object? value, out DateOnly? date)
    {
        date = null;
        switch (value)
        {
            case null:
                return true;
            case DateOnly day:
                date = day;
                return true;
            case DateTime moment:
                date = DateOnly.FromDateTime(moment);
                return true;
            case string text:
                var trimmed = text.Trim();
                if (trimmed.Length == 0)
                    return true;
                if (trimmed.Length > 10 && trimmed[10] == 'T')
                    trimmed = trimmed[..10];
                if (!DateOnly.TryParseExact(trimmed, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                    return false;
                date = parsed;
                return true;
            default:
                return false;
        }
    }
}
