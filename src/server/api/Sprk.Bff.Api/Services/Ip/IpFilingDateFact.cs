namespace Sprk.Bff.Api.Services.Ip;

/// <summary>A right's filing date as the fact document gives it, and its <c>dates.filingBasis</c>: null when there is none.</summary>
internal readonly record struct IpFilingDate(DateOnly? Date, string? Basis);

/// <summary>
/// The one judgement of a right's filing date (contract 1.11.0, §1.12 "Filing date of a right that came through the PCT"). On the two PCT routes the
/// date is the international filing date: it is given when it does not contradict the recorded PCT application or the entry day, and is null otherwise.
/// Every filing date in the fact document comes from here (<see cref="IpFactReadModel"/>). Pure: no stored value changes.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md §11).</b> (1) Existing: the read model gave the stored column. (2) Extension: the read model calls this; it is its own
/// class because four places of the document need the same answer. (3) Cost of doing nothing: a rule counts from a date that is not the filing date.
/// </remarks>
internal static class IpFilingDateFact
{
    /// <summary>The filing type of a PCT application.</summary>
    internal const string PctApplicationCode = "WO-PAT-PCT";

    /// <summary>The date equals the filing date of the recorded PCT application, compared at this read.</summary>
    internal const string BasisPctRecorded = "PCT_RECORDED";

    /// <summary>A person or an import stated the date, and no PCT application with a filing date is recorded. The application's read only.</summary>
    internal const string BasisEntered = "ENTERED";

    /// <summary>Whether a route is one of the two a right enters from a PCT application.</summary>
    internal static bool IsPctPhaseRoute(string? route) => route is "PCT_NATIONAL_PHASE" or "REGIONAL_PCT_PHASE";

    /// <summary>Judges <paramref name="right"/>'s filing date.</summary>
    /// <param name="right">The right.</param>
    /// <param name="type">Its filing type; null when it has none, or its row was not found.</param>
    /// <param name="parent">Its procedural parent; null when it names none, when this reader may not read it, or when it was not loaded.</param>
    /// <param name="parentType">The parent's filing type; null when it has none, or its row was not found.</param>
    /// <param name="asApplication">Whether the application reads. False for a person.</param>
    internal static IpFilingDate Judge(IpFactRight right, IpFactFilingType? type, IpFactRight? parent, IpFactFilingType? parentType, bool asApplication)
    {
        ArgumentNullException.ThrowIfNull(right);
        if (!IsPctPhaseRoute(IpFactCodes.Route(type?.Route)) || right.FilingDate is not { } filed)
            return new(right.FilingDate, null);

        if (parentType?.Code == PctApplicationCode && parent?.FilingDate is { } international)
            return filed == international ? new(filed, BasisPctRecorded) : default;

        // "Not loaded" is not "none recorded". The two are kept apart for the application only: a person's answer never shows a parent they can't read.
        var notLoaded = right.ParentId is not null && (parent is null || (parent.FilingTypeId is not null && parentType is null));
        if (asApplication && notLoaded)
            return default;

        if (right.NationalPhaseEntryDate is { } entered && filed >= entered)
            return default;
        return new(filed, asApplication ? BasisEntered : null);
    }
}
