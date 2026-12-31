using System.Globalization;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

/// <summary>How a renewal period ended at IP (IP fact contract section 2.4, <c>outcomeKind</c>).</summary>
internal enum IpRenewalOutcomeKind
{
    /// <summary>The period was paid.</summary>
    Completed,

    /// <summary>The client's or the standing decision is not to pay: the period is left to lapse.</summary>
    LapseInstructed,

    /// <summary>The right lapsed for this period and is Closed.</summary>
    Lapsed,

    /// <summary>A person closed the period as Not payable: no fee is due for it, and the next period is planned.</summary>
    NotPayable,
}

/// <summary>
/// IP's completion raise of one renewal period (IP fact contract section 2.4). A claim only: <see cref="IpRenewalCompletionIntake"/> decides everything
/// from IP's own row of the period and the engine's own rows. <paramref name="OutcomeCode"/>, <paramref name="BaseDate"/>, <paramref name="ActorKind"/>,
/// <paramref name="DecisionRecordId"/> and <paramref name="OccurredAt"/> decide nothing; the record is a part of the key of a person's close.
/// </summary>
internal sealed record IpRenewalCompletion(
    string ContractVersion, Guid RenewalId, Guid RightId, Guid? DesignItemId, int PeriodNumber, IpRenewalOutcomeKind OutcomeKind, string OutcomeCode,
    LocalDate BaseDate, string ActorKind, Guid? DecisionRecordId, Instant OccurredAt)
{
    /// <summary>
    /// The raise's own key, the same on every delivery: <c>{renewalId}:{outcomeKind}</c>, and for a person's close (task 405ad: Completed or Not payable with its
    /// Decision Record) IP's own <see cref="IpPeriodClosedRaise.RaiseKey"/>, <c>{renewalId}:{kind}:{decisionRecordId}</c>. For the true outcome of a period closed by
    /// mistake (<see cref="SettlesMistake"/>) it is that raise's own key.
    /// </summary>
    internal string RaiseKey => (OutcomeKind, DecisionRecordId) switch
    {
        (_, { } record) when SettlesMistake => IpClosedByMistakeRaise.KeyOf(RenewalId, IpClosedByMistakeRaise.SettledKind, record),
        (IpRenewalOutcomeKind.Completed, { } record) => IpClosedByMistakeRaise.KeyOf(RenewalId, IpPeriodClosedRaise.CompletedKind, record),
        (IpRenewalOutcomeKind.NotPayable, { } record) => IpClosedByMistakeRaise.KeyOf(RenewalId, IpPeriodClosedRaise.NotPayableKind, record),
        _ => RenewalId.ToString("D", CultureInfo.InvariantCulture) + ":" + OutcomeKind,
    };

    /// <summary>
    /// Task 405ad (rule 12): the true outcome of a period that was closed by mistake, recorded by <see cref="IpRenewalCorrectionIntake"/> after it ended the
    /// correction Task. <see cref="DecisionRecordId"/> is the Decision Record of that outcome.
    /// </summary>
    internal bool SettlesMistake { get; init; }

    /// <summary>Task 405an: when that true outcome was decided (<see cref="RenewalPeriodCompletion.SettledAt"/>). Never <see cref="OccurredAt"/>, which only the raise says.</summary>
    internal Instant? SettledAt { get; init; }
}

/// <summary>How a completion raise ended (<see cref="IpRenewalCompletionIntake.RaiseAsync"/>).</summary>
internal enum IpRenewalCompletionState
{
    /// <summary>The period's completion Action is recorded by this raise and its evaluation enqueued.</summary>
    Enqueued,

    /// <summary>The period already had its completion Action (a Task close, or another raise): nothing new recorded; its open Tasks are closed.</summary>
    AlreadyRecorded,

    /// <summary>Refused for good (<see cref="IpRenewalCompletionResult.Code"/>): a retry gives the same answer.</summary>
    Refused,

    /// <summary>The switch is off, or something could not be read or written now (<see cref="IpRenewalCompletionResult.Code"/>): raise it again later.</summary>
    Unavailable,
}

/// <summary>The result of a raise: its state, a stable code (ADR-015), the completion Action and how many Tasks this call closed. Never a fact value.</summary>
internal sealed record IpRenewalCompletionResult(IpRenewalCompletionState State, string? Code = null, Guid? ActionEventId = null, int TasksClosed = 0)
{
    internal static IpRenewalCompletionResult Refused(string code, int closed = 0) => new(IpRenewalCompletionState.Refused, code, null, closed);

    internal static IpRenewalCompletionResult Unavailable(string code, int closed = 0) => new(IpRenewalCompletionState.Unavailable, code, null, closed);
}

/// <summary>The stable codes of <see cref="IpRenewalCompletionIntake"/> (ADR-015). Each fits <c>sprk_errorcode</c> (50 characters).</summary>
internal static class IpRenewalCompletionCodes
{
    /// <summary>The renewals switch is off (<see cref="IpRenewalsOptions"/>): nothing read, nothing written.</summary>
    internal const string SwitchedOff = "rules.ip_completion.switched_off";

    /// <summary>An empty id, a period out of range, an outcome kind that is not defined, or Not payable without its Decision Record.</summary>
    internal const string InvalidRequest = "rules.ip_completion.invalid_request";

    /// <summary>A contract version this intake does not read.</summary>
    internal const string ContractUnsupported = "rules.ip_completion.contract_unsupported";

    /// <summary>The raise names a design item; the engine plans one series per right.</summary>
    internal const string DesignItemUnsupported = "rules.ip_completion.design_item_unsupported";

    /// <summary>The renewal id is not IP's id of (right, period).</summary>
    internal const string RenewalMismatch = "rules.ip_completion.renewal_mismatch";

    /// <summary>IP has no renewal row of the period.</summary>
    internal const string RenewalMissing = "rules.ip_completion.renewal_missing";

    /// <summary>IP's row of the period is not one this application created for this right and period, or its outcome is a value this version does not know.</summary>
    internal const string RenewalUntrusted = "rules.ip_completion.renewal_untrusted";

    /// <summary>IP's row of the period could not be read: raise it again.</summary>
    internal const string RenewalUnavailable = "rules.ip_completion.renewal_unavailable";

    /// <summary>The right's lifecycle could not be read: raise it again.</summary>
    internal const string RightUnavailable = "rules.ip_completion.right_unavailable";

    /// <summary>A lapse was raised and IP's row holds an outcome that is neither paid nor abandoned.</summary>
    internal const string PeriodNotAbandoned = "rules.ip_completion.period_not_abandoned";

    /// <summary>IP's row of the period has no outcome yet, or is on hold: the raise came before the record. IP raises only after its own write,
    /// so a retry changes nothing, and this refusal is logged as an error, with the right and the period.</summary>
    internal const string PeriodNotRecorded = "rules.ip_completion.period_not_recorded";

    /// <summary>Completed was raised and IP's row holds another outcome.</summary>
    internal const string PeriodNotPaid = "rules.ip_completion.period_not_paid";

    /// <summary>A lapse was raised and IP's row is paid.</summary>
    internal const string PeriodPaid = "rules.ip_completion.period_paid";

    /// <summary>Not payable was raised and IP's row holds another outcome.</summary>
    internal const string PeriodOtherOutcome = "rules.ip_completion.period_other_outcome";

    /// <summary>Whatever was raised, IP's row holds "Not paid" (task 405ah): there is nothing to do. No completion Action is recorded and no Task is closed; a
    /// retry gives the same answer.</summary>
    internal const string PeriodEndedNotPaid = "rules.ip_completion.period_ended_not_paid";

    /// <summary>Completed or Not payable was raised for a period the engine never raised: no engine row names the period, and IP's row holds no rule key. The one
    /// refusal IP takes as final (<c>IpPeriodCloseRaise.PeriodNeverRaisedCode</c>), so it is answered only when both are certain. The next period then comes
    /// from the facts.</summary>
    internal const string PeriodNeverRaised = "rules.ip_completion.period_never_raised";

    /// <summary>The period was recorded by a person, and somebody stated since that this was a mistake (task 405ad, rule 14a): nothing is closed and nothing is
    /// recorded. Not final: the raise of the true outcome records the Action.</summary>
    internal const string MistakeStated = "rules.ip_completion.mistake_stated";

    /// <summary>Whether the period is stated as closed by mistake could not be read: raise it again.</summary>
    internal const string MistakeUnavailable = "rules.ip_completion.mistake_unavailable";

    /// <summary>Lapsed was raised and the right is not Closed.</summary>
    internal const string RightNotClosed = "rules.ip_completion.right_not_closed";

    /// <summary>IP's row is Paid and holds no paid date.</summary>
    internal const string PaidDateMissing = "rules.ip_completion.paid_date_missing";

    /// <summary>IP's row is Paid by another channel or Not payable, and holds no due date.</summary>
    internal const string DueDateMissing = "rules.ip_completion.due_date_missing";

    /// <summary>IP's row is Abandoned and holds no decision date.</summary>
    internal const string DecisionDateMissing = "rules.ip_completion.decision_date_missing";

    /// <summary>Logged as a warning, never answered: IP's row is Abandoned and holds no office zone (its renewal rule names no calendar), so the lapse is
    /// recorded on the UTC date of the decision.</summary>
    internal const string OfficeZoneMissing = "rules.ip_completion.office_zone_missing";

    /// <summary>Logged as an error, never answered: as <see cref="OfficeZoneMissing"/>, but the row holds a zone id that is not valid. Only the engine
    /// writes that column.</summary>
    internal const string OfficeZoneInvalid = "rules.ip_completion.office_zone_invalid";

    /// <summary>No verified engine row raised this period for this right, so there is no Action to file under. A person may delete the period's claim row, or
    /// the Action it was raised under, and IP's record of the period stays: this refusal is logged as an error, with the right and the period, so that
    /// a person can find it.</summary>
    internal const string NoPeriodClaim = "rules.ip_completion.no_period_claim";

    /// <summary>
    /// The period has no claim, and a mark says that a person deleted the Action it was raised under (task 405an). The same raise gives the same answer until the period is
    /// raised again. Logged as an error, with the right and the period: no completion Action is recorded, so a person has to see to the next period. IP must not take it as
    /// final before the entry for people is written with it (tasks 405m and 405aj).
    /// </summary>
    internal const string DeletedByPerson = "rules.ip_completion.deleted_by_person";

    /// <summary>
    /// The true outcome of a period closed by mistake was raised, and a person deleted the Action the period was raised under (task 405an; uac-r2 2026-12-27). Nothing is recorded,
    /// also when the period's completion Action was kept, and the same raise gives the same answer. Logged as an error. IP must not take it as final before the entry for
    /// people is written with it (the right, the period and the statement).
    /// </summary>
    internal const string MistakeAfterDelete = "rules.ip_completion.mistake_after_delete";

    /// <summary>The period has no claim, and whether a person deleted its Action could not be read, or the mark cannot be trusted: raise it again.</summary>
    internal const string DeletedUnreadable = "rules.ip_completion.deleted_unreadable";

    /// <summary>The period's claim row names this right, and the Action it was raised under is about another one.</summary>
    internal const string ClaimRightMismatch = "rules.ip_completion.claim_right_mismatch";

    /// <summary>The right of the Action the period was raised under cannot be confirmed now: raise it again.</summary>
    internal const string ClaimRightUnconfirmed = "rules.ip_completion.claim_right_unconfirmed";

    /// <summary>The right has more renewal rows than one read takes.</summary>
    internal const string TooManyRows = "rules.ip_completion.too_many_rows";

    /// <summary>A Task changed while it was being closed: raise it again.</summary>
    internal const string TaskChanged = "rules.ip_completion.task_changed";

    /// <summary>A read, a write or the submit faulted, or whether a deleted source Action exists cannot be read: raise it again.</summary>
    internal const string Unavailable = "rules.ip_completion.unavailable";

    /// <summary>Counted, left as it is: a period's open row that is not one this application created for the engine.</summary>
    internal const string RowUntrusted = "rules.ip_completion.row_untrusted";

    /// <summary>Counted, left as it is: a period's open Task whose intent key does not bind its Action and member key.</summary>
    internal const string RowUnbound = "rules.ip_completion.row_unbound";

    /// <summary>Counted, left as it is: a period's Task still held for a person's confirmation.</summary>
    internal const string RowPending = "rules.ip_completion.row_pending";

    /// <summary>Logged as a warning, never answered (uac-r2, 2026-12-25): a Task of the period is verified, and its own Action names a right but is not verified
    /// itself. The Task closes with the period; this code says that it did, so that a person can check the Action.</summary>
    internal const string SourceNotVerified = "rules.ip_completion.source_not_verified";

    /// <summary>The codes that are only logged, beside a raise that is recorded: no result and no count ever carries one.</summary>
    internal static readonly IReadOnlyList<string> LogOnly = [OfficeZoneMissing, OfficeZoneInvalid, SourceNotVerified];

    /// <summary>Every code of a result or of a row left as it is, for the length test.</summary>
    internal static readonly IReadOnlyList<string> All =
    [
        SwitchedOff, InvalidRequest, ContractUnsupported, DesignItemUnsupported, RenewalMismatch, RenewalMissing, RenewalUntrusted, RenewalUnavailable,
        PeriodNotRecorded, PeriodNotPaid, PeriodPaid, PeriodNotAbandoned, PeriodOtherOutcome, PeriodEndedNotPaid, PeriodNeverRaised, PaidDateMissing, DueDateMissing, DecisionDateMissing,
        RightNotClosed, RightUnavailable, NoPeriodClaim, ClaimRightMismatch, ClaimRightUnconfirmed, TooManyRows, TaskChanged, Unavailable, RowUntrusted, RowUnbound, RowPending,
        MistakeStated, MistakeUnavailable, DeletedByPerson, DeletedUnreadable, MistakeAfterDelete,
    ];
}

/// <summary>
/// The engine's entry for IP's completion raise (spaarke-rules-engine-r1 task 405b part 2; IP fact contract section 2.4; FR-07, FR-18): a renewal period
/// IP recorded as paid, not payable, instructed to lapse or lapsed gets its one completion Action, and its open engine Tasks close with cause Action.
/// </summary>
/// <remarks>
/// <para><b>The payload is a claim.</b> Every check comes before the first write, and each refusal has its own code: the switch, the shape, IP's own id of
/// (right, period), IP's own row of that period (<see cref="IpRenewalRowReader"/>: its outcome is paid for Completed, Not payable for
/// NotPayable and Abandoned for a lapse; the right is Closed for Lapsed), and the period's own claim row.
/// That row (the RaiseRenewal intent's, <c>period:{n}</c>) must be an engine row this application created for nobody, about this right, whose intent key is
/// the RaiseRenewal intent id of its Action, rule and member key; the latest of several is taken. The right its Action is about must be this right too
/// (<see cref="CompletionActionEnqueuer.ConfirmedRightOfAsync"/>), as for a Task close; for a completion Action whose own source Action was deleted,
/// <see cref="SourceDeletedAction"/> is asked for that comparison only (task 405h). The Action type comes from the release that row is
/// stamped with. The base date is the one IP's row holds for its outcome (<see cref="BaseDateOf"/>), so a late raise never moves it; without it the raise is
/// refused.</para>
/// <para><b>What it closes (ruling R4).</b> The period's open Tasks (instruction, due, grace) of this right, or for Lapsed every open period Task of the
/// right: Completed for Completed, Not applicable for NotPayable, Abandoned for a lapse. A row that is not trusted, not bound by its intent key or held for
/// confirmation is left as it is and counted under a code. So is, for Completed and NotPayable, a Task whose own Action is about another right now or about none
/// (<see cref="StaysOpenAsync"/>). Each write is conditional on the version read here, by the application as the system actor, never a delete.</para>
/// <para><b>A period a person closed</b> (task 405ad, rules 4 to 7). Completed records the paid Action. NotPayable records the Not payable Action of the Task type
/// (<see cref="CompletionActionEnqueuer.ResolveNotPayableActionAsync"/>), never the paid one; no other raise and no close of a Task reads it. A period without a
/// claim is <see cref="IpRenewalCompletionCodes.PeriodNeverRaised"/> only when no engine row of the right names it, verified or not, and IP's row holds no rule
/// key; every doubt is <see cref="IpRenewalCompletionCodes.NoPeriodClaim"/>, which IP does not take as final.</para>
/// <para><b>A period stated as closed by mistake</b> (task 405ad, rule 14a). Before a person's close is acted on, <see cref="RenewalMistakeStatements"/> is asked.
/// Stated: nothing is closed and nothing is recorded (<see cref="IpRenewalCompletionCodes.MistakeStated"/>, not final). The true outcome of such a period comes
/// from <see cref="IpRenewalCorrectionIntake"/> (<see cref="IpRenewalCompletion.SettlesMistake"/>) and is asked the same, for a period stated once more since. At
/// a lapse the right's open correction Tasks end as Not applicable with its other renewal Tasks (rule 17); the statements stay.</para>
/// <para><b>The Action it was raised under was deleted by a person</b> (task 405an; uac-r2 2026-12-27). When the period's own completion Action was kept, the period is recorded: the
/// raise closes what it closes and answers <see cref="IpRenewalCompletionState.AlreadyRecorded"/> with it (<see cref="KeptAsync"/>). Without one it is
/// <see cref="IpRenewalCompletionCodes.DeletedByPerson"/>. A true outcome is refused in both cases (<see cref="IpRenewalCompletionCodes.MistakeAfterDelete"/>): it is never recorded
/// from the kept Action.</para>
/// <para><b>Once.</b> The Tasks close first, then the Action is recorded under the period's key and its evaluation enqueued. A raise repeated after a stop
/// anywhere between the two finds the Tasks closed and goes on; a raise after a Task close, or the reverse, finds the key held. A Task that changed while it
/// was being closed answers <see cref="IpRenewalCompletionState.Unavailable"/> before anything is recorded.</para>
/// <para><b>Callers.</b> IP's gateway, after IP's own access check, and <see cref="IpRenewalCorrectionIntake"/> for a true outcome; the outcome is the one IP recorded (ArchTest
/// <c>IpRenewalCompletionIntakeCallerGuardTests</c>). Of IP's data it reads that one row and, for Lapsed, the right's lifecycle. Only codes leave, never a
/// stored value. Logs carry ids, codes and counts.</para>
/// <para><b>Placement (CLAUDE.md section 10).</b> In the BFF, beside W3's handler and the enqueuer it uses, called in-process by IP: no endpoint, no package,
/// no background work of its own (ADR-052); the evaluation is the existing <c>rules.evaluate</c> job.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="CompletionActionEnqueuer"/> records a completion Action, and
/// <c>IpActionEntry</c> takes IP's creating Action. (2) Extension: the first is given verified values and the second evaluates an Action that exists; neither
/// checks an outcome against IP's row and the period's claim, or closes the period's Tasks. (3) Cost of doing nothing: a period paid or abandoned at IP
/// plans no next period and its Tasks stay open until they pass their dates (FR-07, FR-18).</para>
/// </remarks>
internal class IpRenewalCompletionIntake
{
    /// <summary>What a person is told for <see cref="IpRenewalCompletionCodes.MistakeAfterDelete"/>.</summary>
    internal const string MistakeAfterDeleteDetail =
        "Nothing was recorded for this renewal period. The Action it was raised under was deleted by a person, so its true outcome cannot start any next steps, "
        + "and sending it again does not change this. Check the right, and create the Tasks that are still needed, also those of the next period, by hand.";

    /// <summary>The most period rows of one right a raise reads: far above 200 periods of a claim and three Tasks.</summary>
    internal const int MaxRows = 2_000;

    internal const int PageSize = 500;

    /// <summary>The contract major version read here (section 1: a minor version only adds).</summary>
    private const string ContractMajor = "1.";

    private const string EventIdColumn = "sprk_eventid";
    private const string CreatedOnColumn = "createdon";
    private const string VersionColumn = "versionnumber";

    private static readonly string[] Columns = EngineRowSeal.With(
        EngineEventColumns.ConfirmationState, EventStateColumns.StatusCode, EventStateColumns.StateCode, CreatedOnColumn, VersionColumn);

    /// <summary>What <see cref="SourceDeletedAction"/> reads of the claim's Action.</summary>
    private static readonly string[] ActionColumns = EngineRowSeal.With(EngineEventColumns.FieldProvenance);

    private readonly IGenericEntityService _dataverse;
    private readonly EngineEventWriter _writer;
    private readonly CompletionActionEnqueuer _actions;
    private readonly RenewalMistakeStatements _mistakes;
    private readonly RightNotice _notices;
    private readonly IOptions<IpRenewalsOptions> _options;
    private readonly ILogger<IpRenewalCompletionIntake> _logger;

    public IpRenewalCompletionIntake(
        IGenericEntityService dataverse, EngineEventWriter writer, CompletionActionEnqueuer actions, RenewalMistakeStatements mistakes, RightNotice notices,
        IOptions<IpRenewalsOptions> options, ILogger<IpRenewalCompletionIntake> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _actions = actions ?? throw new ArgumentNullException(nameof(actions));
        _mistakes = mistakes ?? throw new ArgumentNullException(nameof(mistakes));
        _notices = notices ?? throw new ArgumentNullException(nameof(notices));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Records the completion of the period <paramref name="raise"/> names and closes its Tasks (see the class remarks). Safe to repeat. Never throws,
    /// except for the caller's own cancellation: a fault is <see cref="IpRenewalCompletionState.Unavailable"/>.
    /// </summary>
    internal virtual async Task<IpRenewalCompletionResult> RaiseAsync(IpRenewalCompletion raise, string correlationId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(raise);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);

        if (!_options.Value.Enabled)
            return Ended(raise, IpRenewalCompletionResult.Unavailable(IpRenewalCompletionCodes.SwitchedOff));
        if (Problem(raise) is { } invalid)
            return Ended(raise, IpRenewalCompletionResult.Refused(invalid));

        var closed = 0;
        try
        {
            var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            var renewal = await IpRenewalRowReader.ReadAsync(_dataverse, raise.RightId, raise.PeriodNumber, app, ct).ConfigureAwait(false);
            if (RenewalProblem(raise, renewal) is { } notShown)
                return Ended(raise, notShown);
            if (await MistakeProblemAsync(raise, ct).ConfigureAwait(false) is { } stated)
                return Ended(raise, stated);
            var (storedDate, dateProblem) = BaseDateOf(renewal);
            if (storedDate is not { } baseDate)
                return Ended(raise, IpRenewalCompletionResult.Refused(dateProblem!));
            if (raise.OutcomeKind == IpRenewalOutcomeKind.Lapsed && await RightProblemAsync(raise.RightId, ct).ConfigureAwait(false) is { } notClosed)
                return Ended(raise, notClosed);

            if (await ReadPeriodRowsAsync(_dataverse, raise.RightId, Columns, ct).ConfigureAwait(false) is not { } rows)
                return Ended(raise, IpRenewalCompletionResult.Refused(IpRenewalCompletionCodes.TooManyRows));
            IReadOnlyList<KeptCompletion> kept = [];
            if (ClaimOf(rows, raise.RightId, raise.PeriodNumber, app, _logger) is not { } claim)
            {
                var (deleted, found) = await DeletedProblemAsync(_dataverse, rows, raise.RightId, raise.PeriodNumber, raise.SettlesMistake, _logger, ct).ConfigureAwait(false);
                if (deleted is not null)
                    return Ended(raise, deleted);
                if (found.Count == 0)
                {
                    return Ended(raise, IpRenewalCompletionResult.Refused(
                        raise.OutcomeKind is IpRenewalOutcomeKind.Completed or IpRenewalOutcomeKind.NotPayable && WasNeverRaised(rows, raise.PeriodNumber, renewal.HasRuleKey)
                            ? IpRenewalCompletionCodes.PeriodNeverRaised : IpRenewalCompletionCodes.NoPeriodClaim));
                }

                // The claim went with its Action; the kept Action says of the period what the claim said: under which Action and by which rule it was raised.
                (kept, claim) = (found, found[0].Claim);
            }

            // uac-r2 (2026-12-23): the claim's own right and its Action's must agree, as for a Task close; a read that faults is the catch below. Not asked for a kept Action:
            // its own proof names the right, and the Action the period was raised under is gone.
            var actionRight = kept.Count > 0 ? raise.RightId : await _actions.ConfirmedRightOfAsync(claim.SourceAction, app, ct, refusalIsTheCallers: true).ConfigureAwait(false);
            if (actionRight is null)
            {
                if (await SourceDeletedProblemAsync(claim.SourceAction, raise.RightId, app, ct).ConfigureAwait(false) is { } unconfirmed)
                    return Ended(raise, unconfirmed);
            }
            else if (actionRight != raise.RightId)
            {
                return Ended(raise, IpRenewalCompletionResult.Refused(IpRenewalCompletionCodes.ClaimRightMismatch));
            }

            var outcome = raise.OutcomeKind switch
            {
                IpRenewalOutcomeKind.Completed => ContentCompletionOutcome.Completed,
                IpRenewalOutcomeKind.NotPayable => ContentCompletionOutcome.NotApplicable,
                _ => ContentCompletionOutcome.Abandoned,
            };
            var action = raise.OutcomeKind == IpRenewalOutcomeKind.NotPayable
                ? await _actions.ResolveNotPayableActionAsync(claim.Stamp.ReleaseId, claim.Stamp.RuleKey, claim.Version, ct).ConfigureAwait(false)
                : await _actions.ResolvePeriodActionAsync(claim.Stamp.ReleaseId, claim.Stamp.RuleKey, claim.Version, outcome, ct).ConfigureAwait(false);
            if (action.TypeCode is not { } typeCode)
                return Ended(raise, action.Retry ? IpRenewalCompletionResult.Unavailable(action.Code!) : IpRenewalCompletionResult.Refused(action.Code!));

            // A kept Action of another outcome does not record this one.
            var recordedBefore = kept.FirstOrDefault(k => string.Equals(k.TypeCode, typeCode, StringComparison.Ordinal))?.Id;
            if (kept.Count > 0 && recordedBefore is null)
                return Ended(raise, IpRenewalCompletionResult.Refused(IpRenewalCompletionCodes.DeletedByPerson));

            var left = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var tasks = new List<OpenTask>();
            foreach (var task in TasksToClose(rows, raise, app, left))
            {
                if (await StaysOpenAsync(task, claim, raise, ct).ConfigureAwait(false))
                    Count(left, ClosureCodes.RightLinkMismatch);
                else
                    tasks.Add(task);
            }

            // Every read that decides what is closed is done. The Tasks first: a stop from here on is finished by the same raise, which finds them closed and records the Action.
            var route = new EngineRunRoute(EngineRunKind.ActionClose,
                CompletionActionKey.RunIdFor(CompletionActionKey.For(raise.RightId, typeCode, raise.PeriodNumber), raise.RaiseKey));
            foreach (var task in tasks)
            {
                var write = await _writer.CloseByActionAsync(
                    route, new EngineEventActionClose(task.Id, task.Stamp, task.SourceAction, outcome, baseDate.ToDateOnly(), task.Version), ct).ConfigureAwait(false);
                switch (write.Outcome)
                {
                    case EngineEventWriteOutcome.Written:
                        closed++;
                        break;
                    case EngineEventWriteOutcome.Conflict:
                        return Ended(raise, IpRenewalCompletionResult.Unavailable(IpRenewalCompletionCodes.TaskChanged, closed));
                    case EngineEventWriteOutcome.NotFound:
                        break; // deleted since the read: nothing is left open
                    default:
                        Count(left, write.ReasonCode ?? IpRenewalCompletionCodes.RowUntrusted);
                        break;
                }
            }

            if (raise.OutcomeKind == IpRenewalOutcomeKind.Lapsed)
            {
                var (ended, stopped) = await EndCorrectionTasksAsync(raise, route.RunId, baseDate.ToDateOnly(), left, ct).ConfigureAwait(false);
                closed += ended;
                if (stopped is not null)
                    return Ended(raise, IpRenewalCompletionResult.Unavailable(stopped, closed));
            }

            if (left.Count > 0)
            {
                _logger.LogWarning("[RULES-IP-COMPLETION] raise {RaiseKey}: right={RightId}: open rows left as they are: {Left}.",
                    raise.RaiseKey, raise.RightId, string.Join(", ", left.Select(l => l.Key + "=" + l.Value.ToString(CultureInfo.InvariantCulture))));
            }

            if (recordedBefore is not null)
                return Ended(raise, new IpRenewalCompletionResult(IpRenewalCompletionState.AlreadyRecorded, null, recordedBefore, closed));

            var recorded = await _actions.RecordPeriodAsync(
                    new RenewalPeriodCompletion(claim.SourceAction, raise.RightId, raise.PeriodNumber, typeCode, baseDate, claim.Stamp, raise.RaiseKey)
                    { SettlesMistake = raise.SettlesMistake, SettledAt = raise.SettledAt }, correlationId, ct)
                .ConfigureAwait(false);
            if (recorded.State is CompletionRecordState.Enqueued or CompletionRecordState.AlreadyRecorded)
                LogZoneGap(raise, renewal, recorded.ActionEventId);
            return Ended(raise, recorded.State switch
            {
                CompletionRecordState.Enqueued => new IpRenewalCompletionResult(IpRenewalCompletionState.Enqueued, null, recorded.ActionEventId, closed),
                CompletionRecordState.AlreadyRecorded => new IpRenewalCompletionResult(IpRenewalCompletionState.AlreadyRecorded, null, recorded.ActionEventId, closed),
                CompletionRecordState.Refused => IpRenewalCompletionResult.Refused(recorded.Code ?? IpRenewalCompletionCodes.Unavailable, closed),
                _ => IpRenewalCompletionResult.Unavailable(recorded.Code ?? IpRenewalCompletionCodes.Unavailable, closed),
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The type, never the message (ADR-015).
            _logger.LogWarning("[RULES-IP-COMPLETION] raise {RaiseKey}: right={RightId}: a read, a write or the submit faulted ({ExceptionType}).",
                raise.RaiseKey, raise.RightId, ex.GetType().Name);
            return Ended(raise, IpRenewalCompletionResult.Unavailable(IpRenewalCompletionCodes.Unavailable, closed));
        }
    }

    /// <summary>What is wrong with the payload alone, or null. The renewal id must be IP's own id of (right, period).</summary>
    private static string? Problem(IpRenewalCompletion raise) =>
        raise.RenewalId == Guid.Empty || raise.RightId == Guid.Empty || raise.PeriodNumber is < 1 or > IpRenewalRowId.MaxPeriod
        || !Enum.IsDefined(raise.OutcomeKind) || raise.DecisionRecordId == Guid.Empty
        || raise is { OutcomeKind: IpRenewalOutcomeKind.NotPayable, DecisionRecordId: null } ? IpRenewalCompletionCodes.InvalidRequest
        : raise.ContractVersion is null || !raise.ContractVersion.StartsWith(ContractMajor, StringComparison.Ordinal) ? IpRenewalCompletionCodes.ContractUnsupported
        : raise.DesignItemId is not null ? IpRenewalCompletionCodes.DesignItemUnsupported
        : raise.RenewalId != IpRenewalRowId.RowIdOf(raise.RightId, designItemId: null, raise.PeriodNumber) ? IpRenewalCompletionCodes.RenewalMismatch
        : null;

    /// <summary>
    /// Why IP's own row of the period does not bear the raise out, or null. Completed: Paid, or Paid by another channel. NotPayable: Not payable. Either
    /// lapse: Abandoned, the one outcome IP records for a period that is not to be paid. No outcome yet, or On hold: the raise came before the record. Not paid
    /// bears out no raise: that end is not this entry's.
    /// </summary>
    private IpRenewalCompletionResult? RenewalProblem(IpRenewalCompletion raise, IpRenewalRowRead row)
    {
        switch (row.State)
        {
            case IpRenewalRowState.Found:
                break;
            case IpRenewalRowState.Missing:
                return IpRenewalCompletionResult.Refused(IpRenewalCompletionCodes.RenewalMissing);
            case IpRenewalRowState.Untrusted:
                return IpRenewalCompletionResult.Refused(IpRenewalCompletionCodes.RenewalUntrusted);
            default:
                _logger.LogWarning("[RULES-IP-COMPLETION] right={RightId}: IP's renewal row could not be read ({ExceptionType}).", raise.RightId, row.FaultType);
                return IpRenewalCompletionResult.Unavailable(IpRenewalCompletionCodes.RenewalUnavailable);
        }

        return OutcomeProblem(raise.OutcomeKind, row.Outcome) is { } code ? IpRenewalCompletionResult.Refused(code) : null;
    }

    /// <summary>
    /// Task 405ad (rule 14a, part 4): how a person's close or a true outcome ends when the period is stated as closed by mistake, or null. It is asked of a row with
    /// a final outcome only (<see cref="OutcomeProblem"/> refused every other). A lapse is not asked about: nobody states a mistake of an outcome the lapse needs.
    /// </summary>
    private async Task<IpRenewalCompletionResult?> MistakeProblemAsync(IpRenewalCompletion raise, CancellationToken ct)
    {
        if (raise.OutcomeKind is not (IpRenewalOutcomeKind.Completed or IpRenewalOutcomeKind.NotPayable) && !raise.SettlesMistake)
            return null;
        return await _mistakes.OfPeriodAsync(raise.RightId, raise.PeriodNumber, ct).ConfigureAwait(false) switch
        {
            RenewalMistake.NotStated => null,
            RenewalMistake.Stated => IpRenewalCompletionResult.Refused(IpRenewalCompletionCodes.MistakeStated),
            _ => IpRenewalCompletionResult.Unavailable(IpRenewalCompletionCodes.MistakeUnavailable),
        };
    }

    /// <summary>
    /// Task 405ad (rule 17): ends the right's open correction Tasks as Not applicable, whatever period they are about. How many ended, and the code of what stops
    /// the raise: a read that failed or a Task that changed. One that is not verified or cannot be ended is counted and left as it is.
    /// </summary>
    private async Task<(int Ended, string? Stopped)> EndCorrectionTasksAsync(
        IpRenewalCompletion raise, Guid runId, DateOnly on, SortedDictionary<string, int> left, CancellationToken ct)
    {
        var tasks = await _notices.TasksOfAsync(raise.RightId, RightNoticeKinds.ClosedByMistake, subject: null, ct).ConfigureAwait(false);
        if (tasks.IsFault)
            return (0, IpRenewalCompletionCodes.Unavailable);
        if (tasks.Code is not null)
            Count(left, IpRenewalCompletionCodes.RowUntrusted);

        var ended = 0;
        foreach (var task in tasks.Tasks.Where(t => t.IsOpen))
        {
            if (task.RowVersion is not { } version)
            {
                Count(left, IpRenewalCompletionCodes.RowUnbound);
                continue;
            }

            var write = await _notices.EndAsync(
                new RightNoticeEnd(task.TaskId, version, raise.RightId, RightNoticeKinds.ClosedByMistake, ContentCompletionOutcome.NotApplicable,
                    IpRenewalCorrectionCodes.RightLapsed, on, runId), ct).ConfigureAwait(false);
            switch (write.Outcome)
            {
                case EngineEventWriteOutcome.Written:
                    ended++;
                    break;
                case EngineEventWriteOutcome.Conflict:
                    return (ended, IpRenewalCompletionCodes.TaskChanged);
                case EngineEventWriteOutcome.NotFound:
                    break;
                default:
                    Count(left, write.ReasonCode ?? IpRenewalCompletionCodes.RowUntrusted);
                    break;
            }
        }

        return (ended, null);
    }

    /// <summary>The code of a trusted row whose outcome does not bear out a raise of <paramref name="kind"/>; null when it does.</summary>
    internal static string? OutcomeProblem(IpRenewalOutcomeKind kind, long? outcome)
    {
        var paid = IpFactCodes.IsPaidOutcome(outcome);
        return IpFactCodes.IsOpenOutcome(outcome) ? IpRenewalCompletionCodes.PeriodNotRecorded
            : outcome == IpFactCodes.OutcomeNotPaid ? IpRenewalCompletionCodes.PeriodEndedNotPaid
            : kind == IpRenewalOutcomeKind.Completed ? (paid ? null : IpRenewalCompletionCodes.PeriodNotPaid)
            : kind == IpRenewalOutcomeKind.NotPayable
                ? (outcome == IpRenewalDecisionRules.OutcomeNotPayable ? null : IpRenewalCompletionCodes.PeriodOtherOutcome)
            : paid ? IpRenewalCompletionCodes.PeriodPaid
            : outcome == IpFactCodes.OutcomeAbandoned ? null
            : IpRenewalCompletionCodes.PeriodNotAbandoned;
    }

    /// <summary>
    /// The completion Action's date, from IP's row alone, or the code of what the row does not hold (uac-r2, 2026-12-22). Paid: the paid date. Paid by another
    /// channel: the due date, which <see cref="RaiseRenewalHandler"/> records too. Not payable: the due date. Abandoned: the calendar date of the
    /// decision at the office, in the zone the engine resolved for the period and its Tasks (<see cref="RaiseRenewalHandler.OfficeZoneOf"/>, stored by W3). A
    /// period whose rule names no calendar has no zone for good: then it is the UTC date of the decision (<see cref="LogZoneGap"/>). Never the current date.
    /// Every other outcome gives no date and its code: <see cref="OutcomeProblem"/> has refused it before.
    /// </summary>
    internal static (LocalDate? Date, string? Problem) BaseDateOf(IpRenewalRowRead row) => row.Outcome switch
    {
        IpFactCodes.OutcomePaid => row.PaidOn is { } paidOn ? (LocalDate.FromDateOnly(paidOn), null) : (null, IpRenewalCompletionCodes.PaidDateMissing),
        IpFactCodes.OutcomePaidOtherChannel or IpRenewalDecisionRules.OutcomeNotPayable =>
            row.DueDate is { } dueDate ? (LocalDate.FromDateOnly(dueDate), null) : (null, IpRenewalCompletionCodes.DueDateMissing),
        IpFactCodes.OutcomeAbandoned => row.DecidedOn is not { } decidedOn ? (null, IpRenewalCompletionCodes.DecisionDateMissing)
            : (decidedOn.InZone(row.OfficeZone ?? DateTimeZone.Utc).Date, null),
        IpFactCodes.OutcomeNotPaid => (null, IpRenewalCompletionCodes.PeriodEndedNotPaid),
        IpRenewalDecisionRules.OutcomeCancelled => (null, IpRenewalCompletionCodes.PeriodOtherOutcome),
        null or IpFactCodes.OutcomeOnHold => (null, IpRenewalCompletionCodes.PeriodNotRecorded),
        _ => (null, IpRenewalCompletionCodes.RenewalUntrusted), // a value this version does not know: never a date
    };

    /// <summary>Logs, once per recorded raise and with ids only, that a lapse has its UTC date because the row holds no office zone (a warning) or one that is
    /// not valid (an error).</summary>
    private void LogZoneGap(IpRenewalCompletion raise, IpRenewalRowRead row, Guid? actionEventId)
    {
        if (row.Outcome != IpFactCodes.OutcomeAbandoned || row.OfficeZone is not null)
            return;

        _logger.Log(row.OfficeZoneInvalid ? LogLevel.Error : LogLevel.Warning,
            "[RULES-IP-COMPLETION] raise {RaiseKey}: {Code}: a lapse is dated in UTC: right={RightId} action={ActionEventId}.",
            raise.RaiseKey, row.OfficeZoneInvalid ? IpRenewalCompletionCodes.OfficeZoneInvalid : IpRenewalCompletionCodes.OfficeZoneMissing,
            raise.RightId, actionEventId);
    }

    /// <summary>Lapsed only: why the right does not count as Closed, or null. The evaluate job's own read of its one lifecycle column, app-only.</summary>
    private async Task<IpRenewalCompletionResult?> RightProblemAsync(Guid rightId, CancellationToken ct)
    {
        var (state, faultType) = await EvaluateActionJobHandler.SubjectStateOfAsync(_dataverse, rightId, ct).ConfigureAwait(false);
        switch (state)
        {
            case EvaluateActionJobHandler.SubjectState.Closed:
                return null;
            case EvaluateActionJobHandler.SubjectState.Evaluate:
                return IpRenewalCompletionResult.Refused(IpRenewalCompletionCodes.RightNotClosed);
            default:
                _logger.LogWarning("[RULES-IP-COMPLETION] right={RightId}: its lifecycle could not be read ({ExceptionType}).", rightId, faultType);
                return IpRenewalCompletionResult.Unavailable(IpRenewalCompletionCodes.RightUnavailable);
        }
    }

    /// <summary>The right's rows whose member key names a renewal period (claims and Tasks), app-only, or null when there are more than <see cref="MaxRows"/>.</summary>
    internal static async Task<List<Entity>?> ReadPeriodRowsAsync(IGenericEntityService dataverse, Guid rightId, string[] columns, CancellationToken ct)
    {
        var rows = new List<Entity>();
        string? cookie = null;
        for (var page = 1; ; page++)
        {
            var query = new QueryExpression(EngineEventColumns.Table)
            {
                ColumnSet = new ColumnSet(columns),
                PageInfo = new PagingInfo { PageNumber = page, Count = PageSize, PagingCookie = cookie },
            };
            query.Criteria.AddCondition(EngineEventColumns.EngineRight, ConditionOperator.Equal, rightId);
            query.Criteria.AddCondition(EngineEventColumns.MemberKey, ConditionOperator.Like, RenewalTaskMember.AnyPeriodPattern);
            query.AddOrder(EventIdColumn, OrderType.Ascending);

            var result = await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            rows.AddRange(result.Entities);
            if (rows.Count > MaxRows)
                return null;
            if (!result.MoreRecords)
                return rows;
            if (result.Entities.Count == 0)
                throw new InvalidOperationException("The period rows read announced a further page and returned an empty one.");
            cookie = result.PagingCookie;
        }
    }

    /// <summary>
    /// Task 405h (uac-r2, 2026-12-23): null when the claim's Action, whose right was not confirmed, is a renewal period's completion Action whose source Action
    /// was deleted and is about <paramref name="rightId"/>, the claim's own right. Otherwise how the raise ends. The Action is left as it is.
    /// </summary>
    private async Task<IpRenewalCompletionResult?> SourceDeletedProblemAsync(Guid actionId, Guid rightId, Guid app, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(ActionColumns), TopCount = 1 };
        query.Criteria.AddCondition(EventIdColumn, ConditionOperator.Equal, actionId);
        var action = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
        if (action is null)
            return IpRenewalCompletionResult.Unavailable(IpRenewalCompletionCodes.ClaimRightUnconfirmed);
        if (!SourceDeletedAction.IsAbout(action, rightId))
        {
            Verified(action, app);
            return IpRenewalCompletionResult.Unavailable(IpRenewalCompletionCodes.ClaimRightUnconfirmed);
        }

        var answer = await SourceDeletedAction.AskOfPeriodActionAsync(_dataverse, action, ct).ConfigureAwait(false);
        if (answer.Action is null && answer.Reason != SourceDeletedAction.Unreadable)
            Verified(action, app);
        if (answer.Reason == SourceDeletedAction.Unreadable)
        {
            _logger.LogWarning("[RULES-IP-COMPLETION] right={RightId}: whether the source Action of Action {ActionEventId} exists could not be read ({ExceptionType}).",
                rightId, actionId, answer.FaultType);
            return IpRenewalCompletionResult.Unavailable(IpRenewalCompletionCodes.Unavailable);
        }

        return answer.Action?.RightId is not { } right ? IpRenewalCompletionResult.Unavailable(IpRenewalCompletionCodes.ClaimRightUnconfirmed)
            : right == rightId ? null
            : IpRenewalCompletionResult.Refused(IpRenewalCompletionCodes.ClaimRightMismatch);
    }

    /// <summary>The latest verified claim row of the raised period (see the class remarks), or null.</summary>
    internal static PeriodClaim? ClaimOf(IEnumerable<Entity> rows, Guid rightId, int period, Guid app, ILogger logger)
    {
        foreach (var row in rows
                     .Where(r => RenewalTaskMember.ClaimPeriodOf(r.GetAttributeValue<string>(EngineEventColumns.MemberKey)) == period)
                     .OrderByDescending(r => r.GetAttributeValue<DateTime?>(CreatedOnColumn) ?? DateTime.MinValue)
                     .ThenBy(r => r.Id))
        {
            if (EngineRowSeal.VerifyAndLog(row, app, logger, "renewal completion").Verified is { } own && ClaimIn(own, rightId) is { } claim)
                return claim;
        }

        return null;
    }

    /// <summary>What a verified claim row says of the right's period; null when it names another right or no Action, or its key is not that Action's raise.</summary>
    internal static PeriodClaim? ClaimIn(VerifiedEngineRow claim, Guid rightId)
    {
        ArgumentNullException.ThrowIfNull(claim);
        return claim.RightId == rightId && claim.SourceActionId is { } action && action != Guid.Empty
            && EngineTaskRow.CreatingVersionOf(claim, action, IntentKind.RaiseRenewal) is { } version
                ? new PeriodClaim(action, claim.Stamp, version)
                : null;
    }

    /// <summary>
    /// Task 405an, for a period without a verified claim: how the raise ends when a person deleted the Action the period was raised under, or when that cannot be told; or the
    /// period's completion Actions that were kept, with which the raise goes on. Neither when no mark says so. Not asked while a claim row of the period is there, verified or not: the
    /// period was raised again, or may have been, and an old mark says nothing about that.
    /// </summary>
    internal static async Task<(IpRenewalCompletionResult? Ends, IReadOnlyList<KeptCompletion> Kept)> DeletedProblemAsync(
        IGenericEntityService dataverse, IEnumerable<Entity> rows, Guid rightId, int period, bool settlesMistake, ILogger logger, CancellationToken ct)
    {
        if (rows.Any(r => RenewalTaskMember.ClaimPeriodOf(r.GetAttributeValue<string>(EngineEventColumns.MemberKey)) == period))
            return (null, []);

        var answer = await RunRecorder.ReadDeletedPeriodAsync(dataverse, rightId, period, ct).ConfigureAwait(false);
        if (answer.State == ActionDeletedState.NotFound)
            return (null, []);
        if (answer.State != ActionDeletedState.Found)
            return (IpRenewalCompletionResult.Unavailable(IpRenewalCompletionCodes.DeletedUnreadable), []);
        if (settlesMistake)
            return (IpRenewalCompletionResult.Refused(IpRenewalCompletionCodes.MistakeAfterDelete), []);

        var (kept, unclear) = await KeptAsync(dataverse, rightId, period, logger, ct).ConfigureAwait(false);
        return (unclear ?? (kept.Count == 0 ? IpRenewalCompletionResult.Refused(IpRenewalCompletionCodes.DeletedByPerson) : null), kept);
    }

    /// <summary>
    /// The completion Actions of <paramref name="period"/> that were kept when the Action it was raised under was deleted, the latest first: Actions of the engine without a source
    /// Action, about the right, whose key is that right's, their own type's and this period's, each by the proof of <see cref="SourceDeletedAction"/>. Or why that cannot be told now.
    /// </summary>
    internal static async Task<(IReadOnlyList<KeptCompletion> Kept, IpRenewalCompletionResult? Unclear)> KeptAsync(
        IGenericEntityService dataverse, Guid rightId, int period, ILogger logger, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet([.. ActionColumns, CreatedOnColumn]), TopCount = MaxRows + 1 };
        query.Criteria.AddCondition(EngineEventColumns.EngineRight, ConditionOperator.Equal, rightId);
        query.Criteria.AddCondition(EngineEventColumns.SourceAction, ConditionOperator.Null);
        query.Criteria.AddCondition(EngineEventColumns.MemberKey, ConditionOperator.Null);
        query.Criteria.AddCondition(EngineEventRegardingLock.TypeCodeColumn, ConditionOperator.NotEqual, DocketCandidate.TypeCode); // task 500b: about the right too, and no Action
        var found = await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        if (found.MoreRecords || found.Entities.Count > MaxRows)
            return ([], IpRenewalCompletionResult.Refused(IpRenewalCompletionCodes.TooManyRows));

        var kept = new List<KeptCompletion>();
        foreach (var row in found.Entities.OrderByDescending(r => r.GetAttributeValue<DateTime?>(CreatedOnColumn) ?? DateTime.MinValue).ThenBy(r => r.Id))
        {
            if (row.GetAttributeValue<string>(EngineEventRegardingLock.TypeCodeColumn) is not { } type || string.IsNullOrWhiteSpace(type)
                || !string.Equals(row.GetAttributeValue<string>(EngineEventColumns.IntentKey), CompletionActionKey.For(rightId, type, period), StringComparison.Ordinal))
                continue;

            var answer = await SourceDeletedAction.AskOfPeriodActionAsync(dataverse, row, ct).ConfigureAwait(false);
            if (answer.Reason == SourceDeletedAction.Unreadable)
            {
                logger.LogWarning("[RULES-IP-COMPLETION] right={RightId}: whether the source Action of Action {ActionEventId} exists could not be read ({ExceptionType}).",
                    rightId, row.Id, answer.FaultType);
                return ([], IpRenewalCompletionResult.Unavailable(IpRenewalCompletionCodes.Unavailable));
            }

            if (answer.Action is { RightId: { } own, SourceActionId: { } source, TypeCode: { } proven, Stamp: { } stamp } && own == rightId
                && int.TryParse(stamp.RuleVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var version))
                kept.Add(new KeptCompletion(row.Id, proven, new PeriodClaim(source, stamp, version)));
        }

        return (kept, null);
    }

    /// <summary>
    /// Task 405ad (rule 6), for a period without a verified claim: whether the engine certainly never raised it. No row of the right names it in
    /// any part, whatever the row's state or creator, and IP's row holds no rule key. A Task or a held item of the period, or a claim that is not verified, says
    /// that it was raised or may have been. Which raise asks is the caller's to know: the intake asks for a person's close, the daily check (task 405l) for every outcome.
    /// </summary>
    internal static bool WasNeverRaised(IEnumerable<Entity> rows, int period, bool hasRuleKey) =>
        !hasRuleKey && !rows.Any(r => RenewalTaskMember.AnyPeriodOf(r.GetAttributeValue<string>(EngineEventColumns.MemberKey)) == period);

    /// <summary>
    /// Task 405ad, by 405ag's rule 10: whether a person's close leaves <paramref name="task"/> open because its own Action is about another right now, or about
    /// none (<see cref="SourceActionNow"/>, the one answer of a run, a close and a confirmation). The claim's own Action was asked above, and an Action that is gone
    /// says nothing. A read that faults is thrown, before the first write.
    /// </summary>
    private async Task<bool> StaysOpenAsync(OpenTask task, PeriodClaim claim, IpRenewalCompletion raise, CancellationToken ct)
    {
        if (raise.OutcomeKind is not (IpRenewalOutcomeKind.Completed or IpRenewalOutcomeKind.NotPayable) || task.SourceAction == claim.SourceAction
            || await EvaluateActionJobHandler.ReadActionAsync(_dataverse, task.SourceAction, ct).ConfigureAwait(false) is not { } action)
        {
            return false;
        }

        var own = await EvaluateActionJobHandler.ActionRightOfAsync(_dataverse, action.Row, ct).ConfigureAwait(false);
        if (own.SealReason is { } reason)
            EngineRowSeal.LogRefused(_logger, task.SourceAction, reason, "Action of a period Task");
        var about = SourceActionNow.Of(action.Row, own, raise.RightId);
        if (about == SourceActionRight.NotVerified)
        {
            _logger.LogWarning("[RULES-IP-COMPLETION] raise {RaiseKey}: right={RightId}: Task {TaskId} closes with its period; its Action {ActionId} is not verified ({Code}).",
                raise.RaiseKey, raise.RightId, task.Id, task.SourceAction, IpRenewalCompletionCodes.SourceNotVerified);
        }

        return about is SourceActionRight.AnotherRight or SourceActionRight.NoRight;
    }

    /// <summary>The open Tasks the raise closes, each trusted, of this right and bound to its period; the open rows left out are counted by code.</summary>
    private List<OpenTask> TasksToClose(IEnumerable<Entity> rows, IpRenewalCompletion raise, Guid app, SortedDictionary<string, int> left)
    {
        var tasks = new List<OpenTask>();
        foreach (var row in rows)
        {
            if (RenewalTaskMember.TaskPeriodOf(row.GetAttributeValue<string>(EngineEventColumns.MemberKey)) is not { } period
                || period != raise.PeriodNumber && raise.OutcomeKind != IpRenewalOutcomeKind.Lapsed
                || !IsOpenStatus(row))
            {
                continue;
            }

            if (Verified(row, app) is not { } task || task.RightId != raise.RightId)
                Count(left, IpRenewalCompletionCodes.RowUntrusted);
            else if (!EngineTaskRow.IsOpenWork(row))
                Count(left, IpRenewalCompletionCodes.RowPending);
            else if (task.SourceActionId is not { } action
                     || !EngineTaskOrigin.IsCreateTaskRowOf(task, action) || !EngineEventWriter.TryRowVersion(row, out var version))
                Count(left, IpRenewalCompletionCodes.RowUnbound);
            else
                tasks.Add(new OpenTask(row.Id, action, task.Stamp, version));
        }

        return tasks;
    }

    private static bool IsOpenStatus(Entity row) =>
        row.GetAttributeValue<OptionSetValue>(EventStateColumns.StateCode)?.Value == EventStatusCode.StateActive
        && row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode) is { } status && EventStatusCode.IsOpenWork(status.Value);

    /// <summary>The verified row (task 405h), or null; a missing or different seal is logged.</summary>
    private VerifiedEngineRow? Verified(Entity row, Guid app) => EngineRowSeal.VerifyAndLog(row, app, _logger, "renewal completion").Verified;

    private static void Count(SortedDictionary<string, int> left, string code) => left[code] = left.GetValueOrDefault(code) + 1;

    /// <summary>
    /// The refusals logged as errors: IP holds the period's outcome, and the same raise is not accepted as the rows are now, so a person has to look (the
    /// log names the right and the period). A period the engine never raised, or one that ended as not paid, is an ordinary answer. Every other refusal, and every retry,
    /// is a warning.
    /// </summary>
    private static readonly string[] EndForGood =
    [
        IpRenewalCompletionCodes.PeriodNotRecorded, IpRenewalCompletionCodes.NoPeriodClaim, IpRenewalCompletionCodes.RenewalMissing, IpRenewalCompletionCodes.RenewalUntrusted,
        IpRenewalCompletionCodes.PaidDateMissing, IpRenewalCompletionCodes.DueDateMissing, IpRenewalCompletionCodes.DecisionDateMissing,
        IpRenewalCompletionCodes.ClaimRightMismatch, IpRenewalCompletionCodes.DeletedByPerson, IpRenewalCompletionCodes.MistakeAfterDelete, CompletionCodes.DeletedByPerson,
        RenewalPeriodCodes.ActionUnresolved,
    ];

    private IpRenewalCompletionResult Ended(IpRenewalCompletion raise, IpRenewalCompletionResult result)
    {
        var level = result.State is not (IpRenewalCompletionState.Refused or IpRenewalCompletionState.Unavailable)
                    || result.Code is IpRenewalCompletionCodes.PeriodNeverRaised or IpRenewalCompletionCodes.PeriodEndedNotPaid ? LogLevel.Information
            : EndForGood.Contains(result.Code) ? LogLevel.Error
            : LogLevel.Warning;
        _logger.Log(level,
            "[RULES-IP-COMPLETION] raise {RaiseKey}: {State} ({Code}): right={RightId} period={Period} action={ActionEventId}, {TasksClosed} Task(s) closed.",
            raise.RaiseKey, result.State, result.Code, raise.RightId, raise.PeriodNumber, result.ActionEventId, result.TasksClosed);
        return result;
    }

    /// <summary>The period's verified claim row: the Action it was raised under, its stamps and the rule version its intent key binds.</summary>
    internal sealed record PeriodClaim(Guid SourceAction, EngineEventStamp Stamp, int Version);

    /// <summary>A completion Action of the raised period that was kept (<see cref="KeptAsync"/>): its proven type, and what it says of the period's claim.</summary>
    internal sealed record KeptCompletion(Guid Id, string TypeCode, PeriodClaim Claim);

    private sealed record OpenTask(Guid Id, Guid SourceAction, EngineEventStamp Stamp, long Version);
}
