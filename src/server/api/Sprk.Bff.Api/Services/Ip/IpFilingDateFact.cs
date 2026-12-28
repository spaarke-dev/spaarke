using Spaarke.Dataverse.Ip;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>A right's filing date as the fact document gives it, and its <c>dates.filingBasis</c>: null when there is none.</summary>
internal readonly record struct IpFilingDate(DateOnly? Date, string? Basis);

/// <summary>
/// The one judgement of a right's filing date (contract 1.12.0, §1.12 "Filing date of a right that came through the PCT" and "Filing date of a validation and
/// of a unitary patent"). On the two PCT routes the date is the international filing date: it is given when it does not contradict the recorded PCT application or
/// the entry day, and is null otherwise. That of a validation or a unitary patent is the European patent's: given when it does not contradict the recorded one.
/// Every filing date in the fact document comes from here (<see cref="IpFactReadModel"/>). Pure: no stored value changes.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md §11).</b> (1) Existing: the read model gave the stored column. (2) Extension: the read model calls this; it is its own
/// class because four places of the document need the same answer. (3) Cost of doing nothing: a rule counts from a date that is not the filing date.
/// </remarks>
internal static class IpFilingDateFact
{
    /// <summary>The date equals the filing date of the recorded PCT application, compared at this read.</summary>
    internal const string BasisPctRecorded = "PCT_RECORDED";

    /// <summary>The date equals the filing date of the recorded European patent, compared at this read.</summary>
    internal const string BasisParentRecorded = "PARENT_RECORDED";

    /// <summary>A person or an import stated the date, and no parent it comes from, with a filing date, is recorded. The application's read only.</summary>
    internal const string BasisEntered = "ENTERED";

    /// <summary>Judges <paramref name="right"/>'s filing date.</summary>
    /// <param name="right">The right.</param>
    /// <param name="type">Its filing type; null when it has none, or its row was not found.</param>
    /// <param name="parent">Its procedural parent; null when it names none, when this reader may not read it, or when it was not loaded.</param>
    /// <param name="parentType">The parent's filing type; null when it has none, or its row was not found.</param>
    /// <param name="asApplication">Whether the application reads. False for a person.</param>
    internal static IpFilingDate Judge(IpFactRight right, IpFactFilingType? type, IpFactRight? parent, IpFactFilingType? parentType, bool asApplication)
    {
        ArgumentNullException.ThrowIfNull(right);
        var origin = IpInternationalFilingDate.OriginOf(type?.Route);
        if (origin == IpFilingDateOrigin.Own || right.FilingDate is not { } filed)
            return new(right.FilingDate, null);

        // The two records, each as it is stored: whether the European patent's own date holds is judged in its own entry.
        if (IpInternationalFilingDate.IsOrigin(origin, parentType?.Code) && parent?.FilingDate is { } recorded)
            return filed == recorded ? new(filed, origin == IpFilingDateOrigin.EuropeanPatent ? BasisParentRecorded : BasisPctRecorded) : default;

        // "Not loaded" is not "none recorded". The two are kept apart for the application only: a person's answer never shows a parent they can't read.
        var notLoaded = right.ParentId is not null && (parent is null || (parent.FilingTypeId is not null && parentType is null));
        if (asApplication && notLoaded)
            return default;

        if (origin == IpFilingDateOrigin.PctApplication && right.NationalPhaseEntryDate is { } entered && filed >= entered)
            return default;
        return new(filed, asApplication ? BasisEntered : null);
    }
}
