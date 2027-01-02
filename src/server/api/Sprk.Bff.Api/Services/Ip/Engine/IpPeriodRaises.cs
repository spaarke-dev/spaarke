using System.Globalization;
using Sprk.Bff.Api.Services.Ip.Renewals;

namespace Sprk.Bff.Api.Services.Ip.Engine;

/// <summary>
/// What the rules engine takes, decided when the gateway is compiled: never a setting and never a read. Each is set on its own, in the change that makes
/// <see cref="RulesEngineIpGateway"/> take the raise (<c>IpEngineCapabilityGuardTests</c>).
/// </summary>
/// <param name="TakesClosedByMistake">The engine takes a period closed by a person, the statement that it was closed by mistake, and its true outcome.</param>
/// <param name="TakesNotPayable">The engine takes a period closed as Not payable.</param>
/// <param name="TakesReinstatement">The engine takes a right that was reinstated (rules-engine task 405d, all of it). The two reinstatement routes ask this first
/// (<c>IpStageChange.Reinstatement.cs</c>). A gateway that does not name it says no.</param>
/// <param name="TakesDecisionChange">A user may change the decision on a renewal period until it is paid or the right has lapsed. Nothing is raised for it. A gateway
/// that does not name it says no.</param>
internal readonly record struct IpRulesEngineCapabilities(
    bool TakesClosedByMistake, bool TakesNotPayable, bool TakesReinstatement = false, bool TakesDecisionChange = false);

/// <summary>
/// A renewal period a person closed, for the raise <c>COMPLETED</c> (Paid by another channel) or <c>NOT_PAYABLE</c> (contract
/// <c>notes/ip-fact-contract-v1.md</c> section 2.4). A claim: the engine reads the row and the Decision Record itself.
/// </summary>
/// <param name="OutcomeCode">The row's outcome: one of <see cref="IpRenewalDecisionKey.PersonCloseOutcomes"/>.</param>
/// <param name="BaseDate">The period's due date.</param>
/// <param name="DecisionRecordId">The Decision Record of the close. It is in the key, so two closes of one period are two raises.</param>
internal sealed record IpPeriodClosedRaise(
    string ContractVersion, Guid RenewalId, Guid RightId, Guid? DesignItemId, int PeriodNumber, string OutcomeCode, DateOnly BaseDate, Guid DecisionRecordId,
    DateTimeOffset OccurredAt)
{
    internal const string CompletedKind = "COMPLETED";
    internal const string NotPayableKind = "NOT_PAYABLE";

    /// <summary>A person's close has a user as its actor.</summary>
    internal const string ActorKind = "USER";

    internal string Kind => OutcomeCode == IpRenewalDecisionKey.OutcomeNotPayable ? NotPayableKind : CompletedKind;

    /// <summary>The same on every delivery of this close: <c>{renewal}:{kind}:{record}</c>.</summary>
    internal string RaiseKey => IpClosedByMistakeRaise.KeyOf(RenewalId, Kind, DecisionRecordId);
}

/// <summary>
/// The statement that a period was closed by mistake (<c>CLOSED_BY_MISTAKE</c>), or its true outcome (<c>CLOSED_BY_MISTAKE_SETTLED</c>), which also names the
/// statement it ends. Codes, ids and dates only.
/// </summary>
/// <param name="DecisionRecordId">The Decision Record of the statement, or of the true outcome.</param>
/// <param name="StatementId">The statement a true outcome ends; null for the statement itself.</param>
/// <param name="OutcomeCode">The true outcome recorded; null for the statement itself.</param>
internal sealed record IpClosedByMistakeRaise(
    string ContractVersion, Guid RenewalId, Guid RightId, Guid? DesignItemId, int PeriodNumber, Guid DecisionRecordId, Guid? StatementId, string? OutcomeCode,
    DateOnly DueDate, DateOnly LastPayableDate, DateTimeOffset OccurredAt)
{
    internal const string StatedKind = "CLOSED_BY_MISTAKE";
    internal const string SettledKind = "CLOSED_BY_MISTAKE_SETTLED";

    internal string Kind => StatementId is null ? StatedKind : SettledKind;

    /// <summary>The same on every delivery of this statement or answer: <c>{renewal}:{kind}:{record}</c>.</summary>
    internal string RaiseKey => KeyOf(RenewalId, Kind, DecisionRecordId);

    internal static string KeyOf(Guid renewalId, string kind, Guid recordId) =>
        string.Create(CultureInfo.InvariantCulture, $"{renewalId:D}:{kind}:{recordId:D}");
}
