using Spaarke.Dataverse.Ip;

namespace Spaarke.Rules.Data;

/// <summary>The columns of a renewal row (<see cref="IpRenewalRowIdCheck.Table"/>) that its right's history is judged by.</summary>
internal static class IpRenewalRowColumns
{
    internal const string IdColumn = IpRenewalRowIdCheck.IdColumn;
    internal const string RightColumn = IpRenewalRowIdCheck.RightColumn;
    internal const string DesignItemColumn = IpRenewalRowIdCheck.DesignItemColumn;
    internal const string PeriodColumn = IpRenewalRowIdCheck.PeriodColumn;
    internal const string PeriodsCoveredColumn = "sprk_periodscovered";
    internal const string OutcomeColumn = "sprk_outcome";
    internal const string CreatedByColumn = "createdby";
    internal const string CreatedOnBehalfByColumn = "createdonbehalfby";
}

/// <summary>The codes this library logs or compares with, for a renewal history, a reinstatement and a lapsed right.</summary>
internal static class IpRenewalCodes
{
    /// <summary>The right's renewal history cannot be read, because a row of it is not one the judge can place (<see cref="IpRenewalHistory"/>).</summary>
    internal const string HistoryUnreadableCode = "ip_renewal.history_unreadable";

    /// <summary>The right's reinstatement records could not be read or checked now.</summary>
    internal const string ReinstatementUnavailableCode = "ip_renewal.reinstatement_unavailable";

    /// <summary>The closed reason of a lapsed right (<c>sprk_ipclosedreason_ref.sprk_code</c>, seeded "Lapsed (fee not paid)").</summary>
    internal const string LapsedClosedReasonCode = "LAPSED";
}

/// <summary>The computed row ids of a right's periods.</summary>
internal static class IpRenewalPeriodIds
{
    /// <summary>The period each computed row id of the right encodes (periods 1 to <see cref="IpRenewalRowId.MaxPeriod"/>).</summary>
    internal static IReadOnlyDictionary<Guid, int> PeriodsById(Guid rightId, Guid? designItemId) =>
        Enumerable.Range(1, IpRenewalRowId.MaxPeriod).ToDictionary(p => IpRenewalRowId.RowIdOf(rightId, designItemId, p), p => p);
}
