namespace Spaarke.Rules.Data;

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
