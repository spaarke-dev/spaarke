using System.Globalization;
using Microsoft.Xrm.Sdk;

namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>The stored values of a <c>sprk_iprenewal</c> row that W5 judges, read as the application.</summary>
internal sealed record IpRenewalDecisionRow : IIpRenewalHistoryRow
{
    public required Guid Id { get; init; }
    public Guid? CreatedBy { get; init; }
    public Guid? CreatedOnBehalfBy { get; init; }
    public Guid? RightId { get; init; }
    public Guid? DesignItemId { get; init; }
    public int? PeriodNumber { get; init; }
    public int? PeriodsCovered { get; init; }
    public long? Outcome { get; init; }
    public long? Decision { get; init; }
    public long? DecisionActor { get; init; }
    public Guid? DecidedBy { get; init; }
    public DateTime? DecidedOn { get; init; }
    public DateOnly? PaidOn { get; init; }
    public DateOnly? DueDate { get; init; }
    public DateOnly? GraceEnd { get; init; }
    public string? RowVersion { get; init; }

    /// <summary><c>createdon</c>, which Dataverse sets. Read for a person's close, a statement "closed by mistake" and its true outcome
    /// (<see cref="IpRenewalDecisionWriter.PersonCloseRowColumns"/>), and for a reinstatement's lapsed period; null in every other read.</summary>
    public DateTime? CreatedOn { get; init; }

    /// <summary>The stored decision reason. Read with <see cref="IpRenewalDecisionWriter.PersonCloseRowColumns"/> only, to tell two true outcomes Abandoned of one second apart; never logged.</summary>
    public string? DecisionReason { get; init; }

    /// <summary>The stored <c>sprk_pipeline</c> option value (task 064g: Lapsed closes the period's decision).</summary>
    public long? Pipeline { get; init; }

    /// <summary>Task 064g (D-21a): the row's right is Closed with closed reason LAPSED, read as the application with the right (or its closed
    /// reason could not be read on a Closed right that names one: fail closed). A lapse is undone only by reinstatement.</summary>
    public bool RightLapsed { get; init; }

    /// <summary>The office's IANA time zone id (task 064g-1): the zone the period's office-local GraceEnd and DueDate are judged in
    /// (<see cref="IpOfficeLocalDate"/>). No column holds it yet: rules task 405 adds the zone to <c>RaiseRenewalIntent</c> and the row, from
    /// trusted app-only data. Until then the reader supplies null, and the lapse date never closes a decision (counted).</summary>
    public string? OfficeZoneId { get; init; }
}

/// <summary>The right as W5 reads it, as the application: active, its lifecycle, and, for a Closed right, its closed reason's code (null: no
/// reason, or it cannot be read).</summary>
internal sealed record IpRenewalRightStatus(bool Active, long? Lifecycle, string? ClosedReasonCode)
{
    /// <summary>The right's lifecycle is Closed.</summary>
    public bool Closed => Lifecycle == IpStatusRules.ClosedLifecycle;

    /// <summary>For DECISIONS (task 064g, D-21a): the right has lapsed. Fail closed: a Closed right whose closed reason is missing or cannot be
    /// read counts as lapsed.</summary>
    public bool LapsedForDecisions => Closed && (ClosedReasonCode is null || LapsedReason);

    /// <summary>For the PERIOD'S STANDING (task 064): the lapse was positively read (Closed, and the reason's code is LAPSED).</summary>
    public bool LapseRead => Closed && LapsedReason;

    /// <summary>A Closed right whose closed reason could not be read: neither a lapse nor its absence is known.</summary>
    public bool LapseUnreadable => Closed && ClosedReasonCode is null;

    private bool LapsedReason => string.Equals(ClosedReasonCode, IpRenewalDecisionWriter.LapsedClosedReasonCode, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The stored data a standing instruction is derived from, read as the application under the lease (uac-r2 condition 3): the right's
/// instruction, from-period and scope, its procedural parent's instruction and from-period, and its family's instruction, from-period and scope;
/// and each level's service start date.
/// </summary>
internal sealed record IpRenewalStandingFacts(
    long? RightInstruction, int? RightFromPeriod, long? RightScope,
    long? ParentInstruction, int? ParentFromPeriod,
    long? FamilyInstruction, int? FamilyFromPeriod, long? FamilyScope)
{
    // Each level's own service start date (fact contract 1.6.0, §1.12): it belongs to the level that covers the period.
    public DateOnly? RightServiceStart { get; init; }
    public DateOnly? ParentServiceStart { get; init; }
    public DateOnly? FamilyServiceStart { get; init; }

    /// <summary>The right names a parent whose row was not found: whether that level holds an instruction is not known.</summary>
    public bool ParentUnread { get; init; }

    /// <summary>The right was read and its family is not known: it names none, or the row it names was not found. W3 and W5 both ask this before anything else
    /// here, and answer <see cref="IpRenewalPeriodRules.FamilyUnknownCode"/>.</summary>
    public bool FamilyUnread { get; init; }

    /// <summary>The parent and the family that the right names, whether or not their rows were found; null when it names none.</summary>
    public Guid? ParentId { get; init; }
    public Guid? FamilyId { get; init; }

    /// <summary>The three levels in resolution order, for <see cref="IpFactCodes.InstructionFor"/> (task 064c-1): the ONE resolver.</summary>
    internal IReadOnlyList<IpInstructionLevel> InstructionLevels =>
    [
        new(IpFactCodes.InstructionSourceRight, RightInstruction, RightFromPeriod, RightServiceStart),
        new(IpFactCodes.InstructionSourceParent, ParentInstruction, ParentFromPeriod, ParentServiceStart),
        new(IpFactCodes.InstructionSourceFamily, FamilyInstruction, FamilyFromPeriod, FamilyServiceStart),
    ];
}

/// <summary>What the stored data decides for one period: a standing decision (PAY_AUTO or DO_NOT_RENEW) and where it came from, or none and why.</summary>
internal sealed record IpRenewalStandingDerivation(string? Decision, string? Source, string Code)
{
    /// <summary>The kind of level (<see cref="IpRenewalDecisionKey.LevelKinds"/>) at which the look-up ends for the period (fact contract 1.13.0), when that
    /// is why there is no decision. Null for every other reason: the scope, Monitor only, ASK, a service that starts later.</summary>
    public string? EndedBy { get; init; }

    /// <summary>The parent was not found and this answer rests on it: always when the look-up ends, and for a decision when the family behind the parent decides.
    /// Nothing is decided and no earlier decision is taken back on such data. A family that is not known gives no answer at all
    /// (<see cref="IpRenewalPeriodRules.FamilyUnknownCode"/>).</summary>
    public bool LevelUnread { get; init; }
}

/// <summary>The Decision Record W5's closure entry checks, read as the application by its recomputed id.</summary>
/// <param name="WrittenByTheApplication">The shared check trusts it (<c>ApplicationDecisionRecord</c>): the Decision Record writer created it on no
/// one's behalf, and only the application changed it.</param>
internal sealed record IpRenewalDecisionRecordFacts(
    Guid Id, bool WrittenByTheApplication, Guid? RegardingRight, string? ActionCode, Guid? ConfirmedBy)
{
    /// <summary>The record's <c>sprk_decidedon</c> as stored (UTC, to the second). The standing path writes it to the row too, so 064f pairs
    /// a record with its row on equal decided-on (uac-r2 check of 5785d7d1fd, K: one instant).</summary>
    public DateTime? DecidedOn { get; init; }

    /// <summary>The <c>priorDecision</c> fact (<see cref="IpRenewalDecisionKey.PriorText"/>): the transition the record was keyed on.</summary>
    public string? PriorDecisionFact { get; init; }

    /// <summary>The <c>priorDecidedOn</c> fact (<c>yyyy-MM-ddTHH:mm:ssZ</c>, or null).</summary>
    public string? PriorDecidedOnFact { get; init; }
}

/// <summary>What W5 does.</summary>
internal enum IpRenewalDecisionVerdictKind
{
    /// <summary>Update the row with <see cref="IpRenewalDecisionVerdict.Columns"/>.</summary>
    Write,

    /// <summary>The row already holds this decision (or outcome): nothing is written.</summary>
    AlreadyWritten,

    /// <summary>Final: nothing is written.</summary>
    Refuse,

    /// <summary>Standing path only: the data decides nothing for the period, or a user's decision stands. Nothing is written; not an error.</summary>
    NothingToDecide,
}

/// <summary>The verdict, its code, the W5 columns to write, and whether the right moves to Will lapse with it.</summary>
internal sealed record IpRenewalDecisionVerdict(
    IpRenewalDecisionVerdictKind Kind, string Code, IReadOnlyDictionary<string, object?> Columns, bool WillLapse = false)
{
    /// <summary>Task 064g-1: a move away from Abandon was judged against its lapse date with no usable office zone, so the lapse date did not
    /// close it (<see cref="IpRenewalDecisionRules.LapseDateNoZoneCode"/>; the writer logs and counts it).</summary>
    public bool LapseDateNoZone { get; init; }

    /// <summary>The period has a payment under way and its pipeline is empty (<see cref="IpRenewalDecisionRules.PaymentStepMissingCode"/>; the writer logs it).</summary>
    public bool PaymentStepMissing { get; init; }

    internal static IpRenewalDecisionVerdict Refuse(string code) => new(IpRenewalDecisionVerdictKind.Refuse, code, Empty);

    internal static IpRenewalDecisionVerdict Already() =>
        new(IpRenewalDecisionVerdictKind.AlreadyWritten, IpRenewalDecisionRules.AlreadyWrittenCode, Empty);

    internal static IpRenewalDecisionVerdict NothingToDecide() =>
        new(IpRenewalDecisionVerdictKind.NothingToDecide, IpRenewalDecisionRules.NoStandingDecisionCode, Empty);

    private static readonly IReadOnlyDictionary<string, object?> Empty = new Dictionary<string, object?>();
}

/// <summary>
/// spaarke-ip-module-r1 task 064a (contract §3.6, W5): the pure rules of the renewal decision writer. No I/O. The checks, in order: the
/// trusted row (<see cref="IpRenewalHistory.KindOf"/>), the Decision Record (closure, <see cref="RecordProblem"/>), then <see cref="Decide"/>: the
/// reason, AlreadyWritten, the closed row, the columns.
/// </summary>
/// <remarks>
/// <para><b>The W5-only columns</b> are named here and in <see cref="IpRenewalDecisionWriter"/> only (<c>IpRenewalW5ColumnGuardTests</c>;
/// W3 names <c>sprk_outcome</c> at create, <c>IpRenewalRules</c> classifies them, the fact source reads them).</para>
/// <para><b>Columns written</b> (task-064-notes.md §2; option values by label order, Set-IpRenewalSchema.ps1):</para>
/// <list type="bullet">
/// <item>PAY: decision Pay, actor User, decided by and on, the reason (or cleared), On hold cleared (any other outcome untouched), pipeline
/// Instructed to pay; while a payment is under way (<see cref="IsPaymentUnderWay"/>) the pipeline is untouched. Then neither ABANDON nor HOLD is written.</item>
/// <item>ABANDON: decision Abandon, actor User, decided by and on, the reason (required), outcome Abandoned, pipeline Abandoned; the right moves
/// to Will lapse (owner 2026-12-19; a seam until 064f seeds the stage).</item>
/// <item>HOLD: decision Hold, actor User, decided by and on, the reason (or cleared), outcome On hold; pipeline untouched.</item>
/// <item>The due-date outcome: outcome Paid, pipeline Paid, awaiting receipt, paid on; the decision columns untouched.</item>
/// <item>The withdrawal of a standing decision: decision, actor, decided by, reason and pipeline cleared, and the outcome when it is Abandoned; decided on is
/// the withdrawal's own, because the next decision's record is keyed on it.</item>
/// <item>A person's change of the decision (<see cref="DecideChange"/>): the columns of PAY, ABANDON or HOLD above.</item>
/// <item>A person's close: the outcome (Paid by another channel or Not payable), decided by and on; pipeline cleared; decision, actor and reason
/// untouched.</item>
/// <item>The true outcome of a period closed by mistake: the outcome, decided by and on, always, also for the outcome the row already has; paid on for Paid,
/// cleared for every other. Pipeline Paid, awaiting receipt for Paid, Abandoned for Abandoned, else cleared. Abandoned also writes decision Abandon, actor
/// User and the reason, as ABANDON does; the others leave the three untouched.</item>
/// </list>
/// <para><b>Decided by and on</b> belong to the last write of the row, which can be a close or a true outcome: who decided Pay or Hold is read from that
/// decision's own record.</para>
/// <para><b>Owner D-21a (2026-12-21; task 064g, replaces 064a's forward-only order and O8's "Abandon is final").</b> A user may change a
/// period's decision between Pay, Hold and Abandon in any direction until the outcome is Paid or the right has lapsed
/// (<see cref="DecisionClosedCode"/>); a move away from Abandon is also closed once the period's lapse date (its grace end, else its due date)
/// has passed. Leaving Abandon clears the outcome, so the period is open again. Each change is a new Decision Record (the key names the
/// transition) at a strictly later decided-on (<see cref="IpRenewalDecisionKey.NextDecidedOn"/>). The same decision again is a no-op.</para>
/// </remarks>
internal static class IpRenewalDecisionRules
{
    internal const string DecisionColumn = "sprk_decision";
    internal const string DecisionActorColumn = "sprk_decisionactor";
    internal const string DecidedByColumn = "sprk_decidedbyid";
    internal const string DecidedOnColumn = "sprk_decidedon";
    internal const string DecisionReasonColumn = "sprk_decisionreason";
    internal const string OutcomeColumn = "sprk_outcome";
    internal const string PipelineColumn = "sprk_pipeline";
    internal const string PaidOnColumn = "sprk_paidon";

    /// <summary>The eight columns only W5 writes (W3 writes <see cref="OutcomeColumn"/> at create only).</summary>
    internal static readonly IReadOnlyList<string> W5Columns =
    [
        DecisionColumn, DecisionActorColumn, DecidedByColumn, DecidedOnColumn, DecisionReasonColumn, OutcomeColumn, PipelineColumn, PaidOnColumn,
    ];

    // sprk_decision: Undecided, Pay, Abandon, Hold.
    internal const long DecisionPay = 100000001;
    internal const long DecisionAbandon = 100000002;
    internal const long DecisionHold = 100000003;

    internal const long DecisionUndecided = 100000000;

    // sprk_decisionactor: User, Standing instruction.
    internal const long ActorUser = 100000000;
    internal const long ActorStanding = 100000001;

    // sprk_outcome: Not payable, Cancelled (dead periods, neither open nor recorded).
    internal const long OutcomeNotPayable = IpFactCodes.OutcomeNotPayable;
    internal const long OutcomeCancelled = IpFactCodes.OutcomeCancelled;

    // sprk_pipeline: Unprocessed, Reminder sent, Instructed to pay, Instructed to abandon, Paid awaiting receipt, Receipt received, Closed,
    // Abandoned, Lapsed.
    internal const long PipelineUnprocessed = 100000000;
    internal const long PipelineReminderSent = 100000001;
    internal const long PipelineInstructedToPay = 100000002;
    internal const long PipelineInstructedToAbandon = 100000003;
    internal const long PipelinePaidAwaitingReceipt = 100000004;
    internal const long PipelineReceiptReceived = 100000005;
    internal const long PipelineClosed = 100000006;
    internal const long PipelineAbandoned = 100000007;
    internal const long PipelineLapsed = 100000008;

    internal const string WrittenCode = "ip_renewal.decision_written";
    internal const string AlreadyWrittenCode = "ip_renewal.decision_already_written";

    /// <summary>Final, one generic code: no row, a row a person created, or a right that is not active. A row that cannot be read as history is
    /// <see cref="IpRenewalPeriodRules.HistoryUnreadableCode"/>.</summary>
    internal const string NotFoundCode = "ip_renewal.not_found";

    /// <summary>Final: an ABANDON with no reason.</summary>
    internal const string ReasonRequiredCode = "ip_renewal.reason_required";

    /// <summary>Final (task 064g, D-21a): the period's decision can no longer change: the outcome is Paid (or paid by another channel), Not
    /// payable or Cancelled; the row's pipeline is Lapsed or its right is Closed with reason LAPSED; or, for a move away from Abandon, the
    /// period's lapse date has passed.</summary>
    internal const string DecisionClosedCode = "ip_renewal.decision_closed";

    /// <summary>Final: the Decision Record is not this decision's (another id, missing, not app-created, another right, another code, no decider).</summary>
    internal const string DecisionRecordInvalidCode = "ip_renewal.decision_record_invalid";

    /// <summary>Not an error (standing path): the stored data decides nothing for this period (no standing instruction, ASK, paid by another
    /// channel (owner O2), below the instruction's from-period, due before the service start, Monitor only (owner O5)), or a user's decision stands.
    /// Nothing is written.</summary>
    internal const string NoStandingDecisionCode = "ip_renewal.no_standing_decision";

    /// <summary>The standing entry's Written answer when it took an earlier standing decision back. The period is open and undecided.</summary>
    internal const string StandingWithdrawnCode = "ip_renewal.standing_withdrawn";

    /// <summary>Not an error (standing path): the look-up ends, or becomes "do not renew", for a period that holds a standing Pay whose payment is under way. The decision stays and
    /// the period stays open.</summary>
    internal const string StandingPayKeptCode = "ip_renewal.standing_pay_kept";

    /// <summary>Not an error (standing path): the look-up ends for a period that holds a standing Abandon, and it can no longer be opened again: its lapse date
    /// has passed, or the series went on. The decision stays and the period is settled.</summary>
    internal const string StandingAbandonKeptCode = "ip_renewal.standing_abandon_kept";

    /// <summary>Final until the row has a date: the look-up ends for a period that holds a standing Abandon, and the row has neither a grace end nor a due date.
    /// Whether the lapse date has passed cannot be told, so the period is neither opened again nor called settled.</summary>
    internal const string LapseDateMissingCode = "ip_renewal.lapse_date_missing";

    /// <summary>
    /// Not an error (standing path; task 064g, uac-r2 ruling on 064g's shape): the period's current decision is a person's, so a standing
    /// instruction never re-decides it, in either direction. Nothing is written, no record; the skip is logged and counted
    /// (<c>ip.renewal.standing_skip</c>, dimension <c>code</c>).
    /// </summary>
    internal const string StandingSkipUserDecidedCode = "ip_renewal.standing_skip_user_decided";

    /// <summary>The standing path's attempts under one trigger (task 064g, uac-r2: standing retries are capped): a version mismatch is re-read
    /// and judged again at most this many times in all; then Unavailable <see cref="ChangedCode"/>, and W3's hand-off answers
    /// <see cref="IpRenewalPeriodRules.StandingPendingCode"/>. A person's entries for a period closed by hand have the same limit.</summary>
    internal const int StandingMaxAttempts = 2;

    /// <summary>
    /// Not an error (task 064g-1, uac-r2 final ruling): a move away from Abandon was judged against the period's lapse date with no usable office
    /// zone (none stored, or not a valid IANA id), so the lapse date never closes it (the fail-safe side: a user can still pay; Paid and Lapsed
    /// still close). Logged with ids and counted (<c>ip.renewal.lapse_date_no_zone</c>) so it is visible.
    /// </summary>
    internal const string LapseDateNoZoneCode = "ip_renewal.lapse_date_no_zone";

    /// <summary>Final (standing path): the right's resolved renewal scope is Off, so nothing is decided for it.</summary>
    internal const string ScopeOffCode = "ip_renewal.scope_off";

    /// <summary>Final (contract 1.8.0; W3 and the standing path): the level that decides the right's renewal scope holds an option value this
    /// code does not know, so nothing is written or decided. Not Off, which a person chose: a person has to be told.</summary>
    internal const string ScopeUnknownCode = "ip_renewal.scope_unknown";

    /// <summary>
    /// The coded, counted Warning (uac-r2 condition 3) when the standing path wrote its Decision Record and the row was then refused or could not
    /// be written: the record stays (append-only) and is ignored, because every consumer (064f's sweep) requires the row and the record together;
    /// the row's stored outcome stays the only source of truth. A retryable cause is finished by the next trigger (W3's re-send).
    /// </summary>
    internal const string StandingRecordUnappliedCode = "ip_renewal.standing_record_unapplied";

    /// <summary>Final (a person's close and a correction): the close, or the statement that the true outcome answers, is of an earlier row, deleted since, that had
    /// the same id (<see cref="IsOfThisRow"/>). A close of the row that is there now, or a statement about it, is another record.</summary>
    internal const string RecordOfEarlierRowCode = "ip_renewal.record_of_earlier_row";

    /// <summary>Final (correction): the statement the true outcome answers is not in force for this row: there is none, it is about another row, or it was
    /// answered already.</summary>
    internal const string StatementNotInForceCode = "ip_renewal.statement_not_in_force";

    /// <summary>Final (correction): the statement's Decision Record is not trusted, so nothing is written on the strength of it.</summary>
    internal const string StatementNotTrustedCode = "ip_renewal.statement_not_trusted";

    /// <summary>Final (an administrator's true outcome): the statement's Decision Record is trusted, so its true outcome goes the ordinary way.</summary>
    internal const string StatementTrustedCode = "ip_renewal.statement_trusted";

    /// <summary>Final (correction): the date the fee was paid is in the future (<see cref="IpOfficeLocalDate.LatestToday"/>).</summary>
    internal const string PaidDateInFutureCode = "ip_renewal.paid_date_in_future";

    /// <summary>Final (correction): two trusted answers to the statement state the time the row holds and do not agree
    /// (<see cref="IpMistakeAnswerClash"/>). Neither is "already written": a person has to settle which one is right.</summary>
    internal const string StatementAnswersDifferCode = "ip_renewal.statement_answers_differ";

    /// <summary>Final (correction): the period cannot become Abandoned while the right has a later period of the same series.</summary>
    internal const string LaterPeriodExistsCode = "ip_renewal.later_period_exists";

    /// <summary>Final (a person's entries): the person does not hold Write on the renewal row now, or for a change of the decision on the right. The row was not
    /// written.</summary>
    internal const string WriteNotHeldCode = "ip_renewal.write_not_held";

    /// <summary>Final (change of the decision): the period already has this decision, made by a person.</summary>
    internal const string DecisionSameCode = "ip_renewal.decision_same";

    /// <summary>Final (change of the decision): the period is stated as closed by mistake.</summary>
    internal const string MistakeStatedCode = "ip_renewal.mistake_stated";

    /// <summary>Retryable (change of the decision): whether the period is stated as closed by mistake could not be read.</summary>
    internal const string StatementsUnreadableCode = "ip_renewal.statements_unreadable";

    /// <summary>Final (change of the decision): the period is abandoned, and its last day to pay has passed.</summary>
    internal const string LapseDatePassedCode = "ip_renewal.lapse_date_passed";

    /// <summary>Final (a person's close, before its record, and a change of the decision): the dates of the row do not fit together
    /// (<see cref="DatesFit"/>).</summary>
    internal const string DatesDoNotFitCode = "ip_renewal.dates_do_not_fit";

    /// <summary>Final (change of the decision): the row holds a decision that this code does not know.</summary>
    internal const string DecisionUnknownCode = "ip_renewal.decision_unknown";

    /// <summary>Final (change of the decision): the right is not under exactly one family, so the change cannot be recorded. Not
    /// <see cref="IpRenewalPeriodRules.FamilyUnknownCode"/>, which a retry can answer.</summary>
    internal const string FamilyMissingCode = "ip_renewal.family_missing";

    /// <summary>Final: a payment of the period is under way (<see cref="IsPaymentUnderWay"/>), so neither a Hold nor an Abandon is stored.</summary>
    internal const string PaymentUnderWayCode = "ip_renewal.payment_under_way";

    /// <summary>Not an error, for the log: the period has a payment under way and its pipeline is empty.</summary>
    internal const string PaymentStepMissingCode = "ip_renewal.payment_step_missing";

    /// <summary>Final: the engine does not confirm the due-date Task the outcome entry names.</summary>
    internal const string TaskUnconfirmedCode = "ip_renewal.task_unconfirmed";

    /// <summary>Final: a payload built for one entry point was sent to another, or a reason longer than the row takes.</summary>
    internal const string PayloadInvalidCode = IpRenewalPeriodRules.PayloadInvalidCode;

    /// <summary>Retryable: the row changed after it was read (its version-conditional update met another version, or it names another right than
    /// the one whose lease this call holds).</summary>
    internal const string ChangedCode = IpRenewalPeriodRules.ChangedCode;

    /// <summary>Retryable: another write of the right's renewals holds the lease.</summary>
    internal const string BusyCode = IpRenewalPeriodRules.BusyCode;

    /// <summary>Retryable (uac-r2 review 2 of 064a, K): the right's lease was no longer held when W5 renewed it before a write (it expired or
    /// was taken). Nothing further was written; every write is version-conditional regardless.</summary>
    internal const string LeaseLostCode = "ip_renewal.lease_lost";

    /// <summary>Retryable: a read or write faulted.</summary>
    internal const string UnavailableCode = IpRenewalPeriodRules.UnavailableCode;

    /// <summary>
    /// Every stored column <see cref="IsSettled"/> reads, as <c>table.column</c> (uac-r2 switch-on condition 2: each must be field-secured
    /// before the engine is switched on). Pinned by <c>IpRenewalSettledColumnsFieldSecurityGuardTests</c> to the columns the method reads and to
    /// the required list <c>scripts/common/IpRenewalExpectedSecuredColumns.psd1</c>.
    /// </summary>
    internal static readonly IReadOnlyList<string> SettledColumns =
    [
        "sprk_iprenewal.sprk_outcome", "sprk_iprenewal.sprk_decision", "sprk_iprenewal.sprk_decisionactor", "sprk_iprenewal.sprk_pipeline",
        "sprk_ipright.sprk_lifecycle", "sprk_ipright.sprk_closedreasonid", "sprk_ipclosedreason_ref.sprk_code",
    ];

    /// <summary>
    /// The other stored columns of the period and its right that <see cref="PeriodStandingOf"/>'s gates concern (the row's trust, the right's
    /// state). None produces Settled: each can only keep the answer Open. Periods covered is loaded with the row but not read by the
    /// classification. Pinned with <see cref="SettledColumns"/> by the same guard. The right, design
    /// item, period number and periods covered are to be field-secured as well (uac-r2; in the required list).
    /// </summary>
    internal static readonly IReadOnlyList<string> OpenOnlyColumns =
    [
        "sprk_iprenewal.createdby", "sprk_iprenewal.createdonbehalfby", "sprk_iprenewal.sprk_rightid", "sprk_iprenewal.sprk_designitemid",
        "sprk_iprenewal.sprk_periodnumber", "sprk_iprenewal.sprk_periodscovered", "sprk_ipright.statecode",
    ];

    /// <summary>
    /// The stored columns of the period and its series that decide whether a standing Abandon whose look-up ends is Settled
    /// (<see cref="HoldsEndedStandingDecision"/>, <see cref="LapseDateMissing"/>, <see cref="AbandonStays"/>, and the judgement of the series,
    /// <see cref="IpRenewalHistory.Judge"/>), and those of its right behind <see cref="IpRenewalDecisionRow.RightLapsed"/>. Each has to be field-secured before
    /// the engine is switched on, as <see cref="SettledColumns"/>; Dataverse itself sets the two creators. Pinned by the same guard to what the judgement
    /// reads and to the required list.
    /// </summary>
    internal static readonly IReadOnlyList<string> KeptAbandonColumns =
    [
        "sprk_iprenewal.sprk_decision", "sprk_iprenewal.sprk_decisionactor", "sprk_iprenewal.sprk_decidedon", "sprk_iprenewal.sprk_outcome",
        "sprk_iprenewal.sprk_pipeline", "sprk_iprenewal.sprk_duedate", "sprk_iprenewal.sprk_graceperiodend", "sprk_iprenewal.sprk_officetimezone",
        "sprk_iprenewal.sprk_periodnumber", "sprk_iprenewal.sprk_periodscovered", "sprk_iprenewal.sprk_designitemid", "sprk_iprenewal.sprk_rightid",
        "sprk_iprenewal.createdby", "sprk_iprenewal.createdonbehalfby",
        "sprk_ipright.sprk_lifecycle", "sprk_ipright.sprk_closedreasonid", "sprk_ipclosedreason_ref.sprk_code",
    ];

    /// <summary>
    /// The stored columns a standing decision is derived from, and with them the level that ends the look-up (<see cref="StandingDecisionOf"/>,
    /// <see cref="IpRenewalStandingDerivation.EndedBy"/>): each level's instruction, from-period and service start date, the two scopes, and the right's two
    /// look-ups that say which rows the levels are. Pinned by the same guard to what the derivation reads and, but for the two look-ups, to the required list.
    /// </summary>
    internal static readonly IReadOnlyList<string> StandingDerivationColumns =
    [
        "sprk_ipright.sprk_renewalinstruction", "sprk_ipright.sprk_renewalinstructionfromperiod", "sprk_ipright.sprk_renewalservicestartdate",
        "sprk_ipright.sprk_renewalscope", "sprk_ipright.sprk_parentrightid", "sprk_ipright.sprk_familyid",
        "sprk_ipfamily.sprk_renewalinstruction", "sprk_ipfamily.sprk_renewalinstructionfromperiod", "sprk_ipfamily.sprk_renewalservicestartdate",
        "sprk_ipfamily.sprk_renewalscope",
    ];

    /// <summary>The kind of <paramref name="level"/>, one of <see cref="IpRenewalDecisionKey.LevelKinds"/>.</summary>
    internal static string LevelKindOf(IpInstructionLevel level)
    {
        ArgumentNullException.ThrowIfNull(level);
        return level.Source is { } source && IpRenewalDecisionKey.LevelKinds.Contains(source, StringComparer.Ordinal) ? source : IpRenewalDecisionKey.OtherLevelKind;
    }

    /// <summary>
    /// Whether the period is finished another way than a standing instruction (agreed with rules-engine-r1): paid, paid by another channel, not
    /// payable, cancelled or not paid; a person's own Abandon (actor User); or a lapse positively read (the row's pipeline Lapsed, or the right Closed
    /// with a closed reason read as LAPSED). A standing instruction's Abandon is never Settled merely because it is abandoned. Every column it
    /// reads is in <see cref="SettledColumns"/>.
    /// </summary>
    /// <remarks>It answers for the row alone. While a statement says that the period was closed by mistake (<see cref="IpClosedByMistakeReader"/>), the row
    /// still holds the mistake and this still says settled: the period is not open again, and only the true outcome is written to it. A new use has to judge
    /// what that means for it, and whether it asks the statements. Enforced by: <c>IpRenewalDecisionWriterCallerGuardTests</c>, the list of judged uses.
    /// </remarks>
    internal static bool IsSettled(IpRenewalDecisionRow row, IpRenewalRightStatus right)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(right);
        return IpFactCodes.IsPaidOutcome(row.Outcome)
               || row.Outcome is OutcomeNotPayable or OutcomeCancelled or IpFactCodes.OutcomeNotPaid
               || (row.Decision == DecisionAbandon && row.DecisionActor == ActorUser)
               || row.Pipeline == PipelineLapsed
               || right.LapseRead;
    }

    /// <summary>
    /// THE classification of a period (<see cref="IpRenewalPeriodStanding"/>), in this order: no row, a row that does not count (<see cref="IpRenewalHistory.CountedPeriod"/>)
    /// or a right that is not active is Open; then Settled (<see cref="IsSettled"/>), before scope and instruction; then an unreadable closed
    /// reason is Open; then StandingAbandoned when the data's standing decision is DO_NOT_RENEW, the row holds it (Abandon, actor Standing
    /// instruction, outcome Abandoned) and W5's own record is intact; everything else is Open.
    /// </summary>
    /// <param name="row">The row as judged, or as this call wrote it (<see cref="AfterWrite"/>).</param>
    /// <param name="me">The application's <c>systemuserid</c>.</param>
    /// <param name="right">The row's right.</param>
    /// <param name="derivedDecision">What the right's data decides for the period (<see cref="StandingDecisionOf"/>; null: nothing).</param>
    /// <param name="recordIntact">W5's own record of the row's standing decision is intact.</param>
    internal static IpRenewalPeriodStanding PeriodStandingOf(
        IpRenewalDecisionRow? row, Guid me, IpRenewalRightStatus? right, string? derivedDecision, bool recordIntact)
    {
        if (row is null || right is not { Active: true } || IpRenewalHistory.CountedPeriod(row, me) is null)
            return IpRenewalPeriodStanding.Open;
        if (IsSettled(row, right))
            return IpRenewalPeriodStanding.Settled;

        return !right.LapseUnreadable
               && derivedDecision == IpRenewalDecisionKey.DoNotRenew
               && row.Decision == DecisionAbandon
               && row.DecisionActor == ActorStanding
               && row.Outcome == IpFactCodes.OutcomeAbandoned
               && recordIntact
            ? IpRenewalPeriodStanding.StandingAbandoned
            : IpRenewalPeriodStanding.Open;
    }

    /// <summary>
    /// <paramref name="decidedOn"/>, when it is what goes with <paramref name="standing"/>: for <see cref="IpRenewalPeriodStanding.StandingAbandoned"/> the moment
    /// of the decision, in UTC at the stored second (<see cref="IpRenewalDecisionKey.ToStoredSecond"/>); for every other standing none.
    /// </summary>
    /// <exception cref="ArgumentException">Anything else.</exception>
    internal static DateTime? StandingDecidedOn(IpRenewalPeriodStanding standing, DateTime? decidedOn)
    {
        var fits = standing == IpRenewalPeriodStanding.StandingAbandoned
            ? decidedOn is { Kind: DateTimeKind.Utc } on && on == IpRenewalDecisionKey.ToStoredSecond(on)
            : decidedOn is null;
        return fits
            ? decidedOn
            : throw new ArgumentException("A standing abandoned period, and no other, has the moment of its decision, in UTC at the stored second.", nameof(decidedOn));
    }

    /// <summary>
    /// Whether <paramref name="record"/> is an intact standing DO_NOT_RENEW record of <paramref name="row"/>'s current decision, for a re-send,
    /// where the id cannot be recomputed from the row (the sweep design's pairing rule): the same decided-on; the record's id is the one its own
    /// transition facts rebuild for THIS renewal; and it passes the same checks as any standing record (<see cref="StandingRecordProblem"/>).
    /// </summary>
    internal static bool IsStandingAbandonRecordOf(
        IpRenewalDecisionRow row, IpRenewalDecisionRecordFacts record, Guid rightId)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(record);
        return row.DecidedOn is { } on
               && record.DecidedOn == IpRenewalDecisionKey.ToStoredSecond(on)
               && IpRenewalDecisionKey.StandingRecordIdOfFacts(
                   row.Id, record.PriorDecisionFact, record.PriorDecidedOnFact, IpRenewalDecisionKey.DoNotRenew) is { } expected
               && RecordFactsProblem(
                   record, expected, IpRenewalDecisionKey.StandingActionCodeOf(IpRenewalDecisionKey.DoNotRenew),
                   personDecides: false, rightId) is null;
    }

    /// <summary>The row as a written verdict leaves it, in the columns the classification reads: a column the verdict does not name is as read.</summary>
    internal static IpRenewalDecisionRow AfterWrite(IpRenewalDecisionRow row, IReadOnlyDictionary<string, object?> columns)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(columns);
        long? Written(string column, long? read) => columns.TryGetValue(column, out var value) ? (value as OptionSetValue)?.Value : read;
        return row with
        {
            Outcome = Written(OutcomeColumn, row.Outcome),
            Decision = Written(DecisionColumn, row.Decision),
            DecisionActor = Written(DecisionActorColumn, row.DecisionActor),
            Pipeline = Written(PipelineColumn, row.Pipeline),
            DecidedOn = columns.TryGetValue(DecidedOnColumn, out var on) ? on as DateTime? : row.DecidedOn,
        };
    }

    /// <summary>
    /// The closure entry's Decision Record check (rules-engine R1, uac-r2 U2), or null when the record is this decision's: the payload's id
    /// equals the id RECOMPUTED from the renewal, the row's prior decision and decided-on as W5 read them, and the decision
    /// (<see cref="IpRenewalDecisionKey.EngineRecordIdOf"/>: binds the renewal row, so its period, the transition and the decision), the record at that id exists, was written by the
    /// application (<see cref="IpRenewalDecisionRecordFacts.WrittenByTheApplication"/>), regards the renewal's right, carries the decision's action
    /// code, and names its decider.
    /// </summary>
    internal static string? RecordProblem(
        IpRenewalDecisionInput input, IpRenewalDecisionRow row, IpRenewalDecisionRecordFacts? record, Guid rightId)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(row);
        if (input.Entry != IpRenewalDecisionEntry.Closure || input.Decision is not { } decision)
            return PayloadInvalidCode;

        var expected = IpRenewalDecisionKey.EngineRecordIdOf(input.RenewalId, row.Decision, row.DecidedOn, decision);
        if (input.DecisionRecordId != expected)
            return DecisionRecordInvalidCode;
        return RecordFactsProblem(record, expected, IpRenewalDecisionKey.EngineActionCodeOf(decision), personDecides: true, rightId);
    }

    /// <summary>
    /// The standing path's Decision Record check (uac-r2 ruling on the 064a stop point, condition 1): THE SAME checks as the closure entry's,
    /// with no shortcut. The record's id is RECOMPUTED (<see cref="IpRenewalDecisionKey.StandingRecordIdOf"/> of the renewal, the prior decision
    /// and decided-on the record was keyed on, and the decision the data derives, never a value carried from the write), and the record at it must exist, be written by the
    /// application, regard the renewal's right and carry <see cref="IpRenewalDecisionKey.StandingActionCodeOf"/>. The one
    /// difference is the decider: a standing instruction has NO person (U3: nobody asked), so the record must name none, and a record that
    /// names a person is not a standing record.
    /// </summary>
    internal static string? StandingRecordProblem(
        Guid renewalId, long? priorDecision, DateTime? priorDecidedOn, string decision, IpRenewalDecisionRecordFacts? record, Guid rightId) =>
        RecordFactsProblem(
            record, IpRenewalDecisionKey.StandingRecordIdOf(renewalId, priorDecision, priorDecidedOn, decision),
            IpRenewalDecisionKey.StandingActionCodeOf(decision),
            personDecides: false, rightId);

    /// <summary>
    /// The check of a withdrawal's Decision Record: the standing record's, with the id and the action code of a withdrawal
    /// (<see cref="IpRenewalDecisionKey.WithdrawalRecordIdOf"/>). It shares its decided-on with the row, but neither its id nor its code with any decision's
    /// record, so neither passes for the other.
    /// </summary>
    internal static string? WithdrawalRecordProblem(
        Guid renewalId, long? priorDecision, DateTime? priorDecidedOn, IpRenewalDecisionRecordFacts? record, Guid rightId) =>
        RecordFactsProblem(
            record, IpRenewalDecisionKey.WithdrawalRecordIdOf(renewalId, priorDecision, priorDecidedOn), IpRenewalDecisionKey.WithdrawalActionCode(),
            personDecides: false, rightId);

    private static string? RecordFactsProblem(
        IpRenewalDecisionRecordFacts? record, Guid expectedId, string expectedCode, bool personDecides, Guid rightId)
    {
        if (record is null || record.Id != expectedId)
            return DecisionRecordInvalidCode;
        if (!record.WrittenByTheApplication)
            return DecisionRecordInvalidCode;
        if (record.RegardingRight != rightId)
            return DecisionRecordInvalidCode;
        if (!string.Equals(record.ActionCode, expectedCode, StringComparison.Ordinal))
            return DecisionRecordInvalidCode;
        var named = record.ConfirmedBy is { } by && by != Guid.Empty;
        if (named != personDecides)
            return DecisionRecordInvalidCode;
        return null;
    }

    /// <summary>
    /// The code a right's resolved provider scope refuses with (<see cref="IpFactCodes.ResolveRenewalScope"/>): <see cref="ScopeOffCode"/>,
    /// <see cref="ScopeUnknownCode"/>, or null for Engine-managed and Monitor only. W3 and the standing path ask it.
    /// </summary>
    internal static string? ScopeProblem(long? rightScope, long? familyScope) =>
        IpFactCodes.ResolveRenewalScope(rightScope, familyScope) switch
        {
            IpFactCodes.RenewalScopeEngineManaged or IpFactCodes.RenewalScopeMonitorOnly => null,
            IpFactCodes.RenewalScopeOff => ScopeOffCode,
            _ => ScopeUnknownCode,
        };

    /// <summary>
    /// What the right's stored data decides for <paramref name="period"/> (task-064-notes.md §1; owner O1, O2, O5; uac-r2 condition 3). While the right's family is
    /// not known it decides nothing (<see cref="IpRenewalPeriodRules.FamilyUnknownCode"/>, retryable). Else the scope
    /// first (<see cref="IpFactCodes.ResolveRenewalScope"/>: Off and an unknown value refuse, each with its own code; Monitor only decides nothing), then the instruction resolved right,
    /// procedural parent, family, by <see cref="IpFactCodes.InstructionFor"/> (task 064c-1: the one resolver the fact document uses): the first
    /// level whose instruction applies to the period. Before a level's from-period the period is the next level up's (contract 1.6.0, §1.12),
    /// and ASK when no level above holds an instruction, or when a level reached ends the look-up (contract 1.13.0). Only PAY_AUTO and DO_NOT_RENEW decide; ASK, PAID_OTHER_CHANNEL (owner O2)
    /// and an option value this code does not know (<see cref="IpFactCodes.InstructionUnknownCode"/>) decide nothing.
    /// PAY_AUTO decides only a period due on or after the covering level's service start date (<see cref="IpFactCodes.IsBeforeServiceStart"/>):
    /// before it, or with no <paramref name="dueDate"/> on the row, a person decides.
    /// </summary>
    internal static IpRenewalStandingDerivation StandingDecisionOf(IpRenewalStandingFacts facts, int period, DateOnly? dueDate)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.FamilyUnread)
            return new(null, null, IpRenewalPeriodRules.FamilyUnknownCode);
        if (ScopeProblem(facts.RightScope, facts.FamilyScope) is { } scopeProblem)
            return new(null, null, scopeProblem);
        if (IpFactCodes.ResolveRenewalScope(facts.RightScope, facts.FamilyScope) == IpFactCodes.RenewalScopeMonitorOnly)
            return new(null, null, NoStandingDecisionCode);

        var resolved = IpFactCodes.InstructionFor(facts.InstructionLevels, period);
        var decision = resolved.Code switch
        {
            "PAY_AUTO" => IpRenewalDecisionKey.PayAuto,
            "DO_NOT_RENEW" => IpRenewalDecisionKey.DoNotRenew,
            _ => null,
        };
        if (decision is null || (decision == IpRenewalDecisionKey.PayAuto && IpFactCodes.IsBeforeServiceStart(resolved, dueDate)))
        {
            return IpFactCodes.InstructionEnd(facts.InstructionLevels, period) is { } end
                ? new(null, null, NoStandingDecisionCode) { EndedBy = LevelKindOf(end), LevelUnread = facts.ParentUnread }
                : new(null, null, NoStandingDecisionCode);
        }

        return new(decision, resolved.Source, WrittenCode)
        {
            LevelUnread = facts.ParentUnread && resolved.Source == IpFactCodes.InstructionSourceFamily,
        };
    }

    /// <summary>
    /// Whether the trusted <paramref name="row"/> holds an earlier standing decision, still open to change, for a period whose look-up now ends
    /// (<see cref="IpRenewalStandingDerivation.EndedBy"/>). A person's decision, one with no actor and a closed period (<see cref="IsDecisionClosed"/>) do not
    /// count, so nothing changes for them.
    /// </summary>
    internal static bool HoldsEndedStandingDecision(IpRenewalDecisionRow row, IpRenewalStandingDerivation derived)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(derived);
        return derived.EndedBy is not null && HoldsOpenStandingDecision(row);
    }

    /// <summary>Whether the trusted <paramref name="row"/> holds a decision that a standing instruction made and that is still open to change.</summary>
    internal static bool HoldsOpenStandingDecision(IpRenewalDecisionRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.DecisionActor == ActorStanding
               && row.Decision is DecisionPay or DecisionAbandon
               && row.DecidedOn is not null
               && !IsDecisionClosed(row);
    }

    /// <summary>Whether <paramref name="row"/> has no date to tell its lapse date by. <see cref="LapseDatePassed"/> calls such a date passed, which is the safe
    /// answer for a person's change of a decision, and not one to call a period settled by.</summary>
    internal static bool LapseDateMissing(IpRenewalDecisionRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.GraceEnd is null && row.DueDate is null;
    }

    /// <summary>
    /// Whether a standing Abandon whose look-up ends stays, for a row that has a date (<see cref="LapseDateMissing"/>) and a series that could be judged: its
    /// lapse date has passed, the series has a later period, which a second open one must not stand beside, or a reinstatement left the period behind.
    /// </summary>
    internal static bool AbandonStays(IpRenewalDecisionRow row, DateTime nowUtc, bool hasLaterPeriod, int? skippedThroughPeriod) =>
        hasLaterPeriod || LapseDatePassed(row, nowUtc) || IpRenewalHistory.IsSkipped(row, skippedThroughPeriod);

    /// <summary>
    /// Whether a payment of the period is under way, by the row as read (its decision, outcome and pipeline): the decision is Pay and its pipeline is no longer
    /// Instructed to pay, or its outcome is no longer open. THE one predicate, for W5, for a preview and for a caller that asks before it closes a Task; W5's own
    /// judgement of the current row decides. An empty pipeline counts. A closed outcome counts as well, so a caller asks first whether the period is open, or asks
    /// <see cref="PaymentStepOf"/>. Pure.
    /// </summary>
    internal static bool IsPaymentUnderWay(IpRenewalDecisionRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Decision == DecisionPay && (row.Pipeline != PipelineInstructedToPay || !IpFactCodes.IsOpenOutcome(row.Outcome));
    }

    /// <summary>The step of the payment under way (<see cref="IsPaymentUnderWay"/>) of a period that is still open, as a record's facts name it
    /// (<see cref="IpRenewalDecisionKey.PaymentStepText"/>); null when there is none, and for a period that is not open.</summary>
    internal static string? PaymentStepOf(IpRenewalDecisionRow row) =>
        IsPaymentUnderWay(row) && IpFactCodes.IsOpenOutcome(row.Outcome) && !IsDecisionClosed(row) ? IpRenewalDecisionKey.PaymentStepText(row.Pipeline) : null;

    /// <summary>
    /// The verdict for a row that <see cref="HoldsEndedStandingDecision"/>, withdrawn at <paramref name="now"/> (<see cref="IpRenewalDecisionKey.NextDecidedOn"/>):
    /// a Pay is withdrawn unless its payment is under way (<see cref="IsPaymentUnderWay"/>); an Abandon unless it
    /// <paramref name="abandonStays"/> (<see cref="AbandonStays"/>). What stays is not written. Every cleared column is named, so
    /// <see cref="AfterWrite"/> sees the row as it will be.
    /// </summary>
    internal static IpRenewalDecisionVerdict DecideWithdrawal(IpRenewalDecisionRow row, bool abandonStays, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(row);
        var isAbandon = row.Decision == DecisionAbandon;
        if (isAbandon ? abandonStays : IsPaymentUnderWay(row))
        {
            return new IpRenewalDecisionVerdict(
                IpRenewalDecisionVerdictKind.NothingToDecide, isAbandon ? StandingAbandonKeptCode : StandingPayKeptCode, new Dictionary<string, object?>());
        }

        var columns = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [DecisionColumn] = null,
            [DecisionActorColumn] = null,
            [DecidedByColumn] = null,
            // Not cleared: without it, a later standing decision would get the id of the first one's record.
            [DecidedOnColumn] = IpRenewalDecisionKey.ToStoredSecond(now.UtcDateTime),
            [DecisionReasonColumn] = null,
            [PipelineColumn] = null,
        };
        if (row.Outcome == IpFactCodes.OutcomeAbandoned)
            columns[OutcomeColumn] = null;

        return new IpRenewalDecisionVerdict(IpRenewalDecisionVerdictKind.Write, StandingWithdrawnCode, columns)
        {
            LapseDateNoZone = isAbandon && !IpOfficeLocalDate.HasZone(row.OfficeZoneId),
        };
    }

    /// <summary>
    /// The standing path's verdict for <paramref name="decision"/> (PAY_AUTO or DO_NOT_RENEW) on the trusted <paramref name="row"/>, decided at
    /// <paramref name="now"/> (the caller's <see cref="IpRenewalDecisionKey.NextDecidedOn"/>, strictly after the row's). A standing instruction
    /// never re-decides a period whose current decision a person made, in either direction (task 064g: <see cref="StandingSkipUserDecidedCode"/>,
    /// nothing to decide); a closed period (<see cref="IsDecisionClosed"/>) or an abandoned one is <see cref="DecisionClosedCode"/> (the standing
    /// path never leaves Abandon: only a person does, through rules task 410's route, which checks Write on the right). It writes an undecided
    /// open row, or moves its own Pay to an Abandon when the instruction changed, unless the payment is under way (<see cref="IsPaymentUnderWay"/>:
    /// <see cref="StandingPayKeptCode"/>, nothing to decide). Columns: decision, actor Standing instruction, no decider,
    /// decided on, no reason; PAY_AUTO: pipeline Instructed to pay, the outcome untouched (owner O1: paid only on evidence); DO_NOT_RENEW: outcome
    /// Abandoned, pipeline Abandoned, the right to Will lapse (the seam; task 064g-2 with 064f).
    /// </summary>
    internal static IpRenewalDecisionVerdict DecideStanding(IpRenewalDecisionRow row, string decision, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(row);
        var option = decision switch
        {
            IpRenewalDecisionKey.PayAuto => DecisionPay,
            IpRenewalDecisionKey.DoNotRenew => DecisionAbandon,
            _ => throw new ArgumentOutOfRangeException(nameof(decision), decision, "Not a standing decision."),
        };

        if (row.Decision == option && row.DecisionActor == ActorStanding)
            return IpRenewalDecisionVerdict.Already();
        // Any decided row not set by a standing instruction (uac-r2 review 1 of 064g-1, K1): a person's, or one whose actor was blanked
        // natively. Fail closed: a standing instruction never re-decides it.
        if (IsDecided(row.Decision) && row.DecisionActor != ActorStanding)
            return new IpRenewalDecisionVerdict(IpRenewalDecisionVerdictKind.NothingToDecide, StandingSkipUserDecidedCode, new Dictionary<string, object?>());
        if (IsDecisionClosed(row) || !IpFactCodes.IsOpenOutcome(row.Outcome))
            return IpRenewalDecisionVerdict.Refuse(DecisionClosedCode);
        // Its own Pay, and the payment is under way: it stays, as when the instruction ends (DecideWithdrawal).
        if (IsPaymentUnderWay(row))
            return new IpRenewalDecisionVerdict(IpRenewalDecisionVerdictKind.NothingToDecide, StandingPayKeptCode, new Dictionary<string, object?>());

        var columns = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [DecisionColumn] = new OptionSetValue((int)option),
            [DecisionActorColumn] = new OptionSetValue((int)ActorStanding),
            [DecidedByColumn] = null,
            [DecidedOnColumn] = IpRenewalDecisionKey.ToStoredSecond(now.UtcDateTime),
            [DecisionReasonColumn] = null,
        };
        if (option == DecisionPay)
        {
            columns[PipelineColumn] = new OptionSetValue((int)PipelineInstructedToPay);
        }
        else
        {
            columns[OutcomeColumn] = new OptionSetValue((int)IpFactCodes.OutcomeAbandoned);
            columns[PipelineColumn] = new OptionSetValue((int)PipelineAbandoned);
        }

        return new IpRenewalDecisionVerdict(IpRenewalDecisionVerdictKind.Write, WrittenCode, columns, WillLapse: option == DecisionAbandon);
    }

    /// <summary>
    /// A retried closure that already landed (uac-r2 review 2, F4): the row holds this decision, by a user, decided on the record's decided-on
    /// (task 064g: the one instant the record and the row share, which may be a second after the payload's time). Judged BEFORE the record check, because the record's key names the transition the row has since made (the prior
    /// is now this decision, so the id cannot be recomputed from the row). The record at the payload's id must still be an engine record of this
    /// renewal's decision (<see cref="IsThisRenewalsEngineRecord"/>: its facts rebuild the payload's id for THIS renewal), naming the person the
    /// row names; otherwise the normal check answers.
    /// </summary>
    internal static bool IsClosureRepeat(
        IpRenewalDecisionInput input, IpRenewalDecisionRow row, IpRenewalDecisionRecordFacts? record, Guid rightId)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(row);
        return input.Entry == IpRenewalDecisionEntry.Closure
               && input.Decision is { } decision
               && IpRenewalDecisionKey.UserDecisions.Contains(decision, StringComparer.Ordinal)
               && row.Decision == OptionOf(decision)
               && row.DecisionActor == ActorUser
               && IsThisRenewalsEngineRecord(input, record, rightId)
               && record!.DecidedOn is { } recordOn
               && StoredOn(row.DecidedOn) == recordOn
               && record.ConfirmedBy == row.DecidedBy;
    }

    /// <summary>
    /// Whether <paramref name="record"/> is an engine record of THIS renewal's <paramref name="input"/> decision at the payload's id: its facts
    /// checks pass (by the record writer, regarding the right, this decision's code, naming a decider) and the id its own transition facts
    /// rebuild for THIS renewal (<see cref="IpRenewalDecisionKey.EngineRecordIdOfFacts"/>) is the payload's id. Another renewal's record, or a
    /// record whose facts do not name its id, is not (uac-r2 check of 5785d7d1fd: a probe got AlreadyWritten from another renewal's record).
    /// </summary>
    internal static bool IsThisRenewalsEngineRecord(IpRenewalDecisionInput input, IpRenewalDecisionRecordFacts? record, Guid rightId)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input.Entry == IpRenewalDecisionEntry.Closure
               && input.Decision is { } decision
               && IpRenewalDecisionKey.UserDecisions.Contains(decision, StringComparer.Ordinal)
               && input.DecisionRecordId is { } recordId
               && RecordFactsProblem(record, recordId, IpRenewalDecisionKey.EngineActionCodeOf(decision), personDecides: true, rightId) is null
               && IpRenewalDecisionKey.EngineRecordIdOfFacts(input.RenewalId, record!.PriorDecisionFact, record.PriorDecidedOnFact, decision) == recordId;
    }

    /// <summary>
    /// A closure race (uac-r2 check of 5785d7d1fd, F4): the payload's record is a genuine engine record of this renewal's decision, keyed on the
    /// row as the engine read it, but the row has moved since, so its id is not the one W5 recomputes. Answered <see cref="ChangedCode"/>. For a
    /// person's decision, rules task 410 maps it to the final <c>ip_renewal.decision_stale</c>: the person re-reads and decides again. Only the
    /// standing path and a re-send of the same payload retry; a person's decision is never re-keyed automatically, which could let an earlier
    /// instruction override a newer decision. A record that fails the facts check stays <see cref="DecisionRecordInvalidCode"/>.
    /// </summary>
    internal static bool IsEarlierTransitionsRecord(
        IpRenewalDecisionInput input, IpRenewalDecisionRow row, IpRenewalDecisionRecordFacts? payloadRecord, Guid rightId)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(row);
        return input.Decision is { } decision
               && IsThisRenewalsEngineRecord(input, payloadRecord, rightId)
               && input.DecisionRecordId != IpRenewalDecisionKey.EngineRecordIdOf(input.RenewalId, row.Decision, row.DecidedOn, decision);
    }

    /// <summary>The transition facts (<c>priorDecision</c>, <c>priorDecidedOn</c>) of a record's <c>sprk_factsnapshot</c>
    /// (<c>{ "facts": { ... } }</c>); nulls when absent or unreadable.</summary>
    internal static (string? Prior, string? PriorOn) TransitionFactsOf(string? snapshot)
    {
        if (string.IsNullOrEmpty(snapshot))
            return (null, null);
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(snapshot);
            if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object
                || !document.RootElement.TryGetProperty("facts", out var facts) || facts.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                return (null, null);
            }

            static string? Text(System.Text.Json.JsonElement facts, string name) =>
                facts.TryGetProperty(name, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : null;
            return (Text(facts, "priorDecision"), Text(facts, "priorDecidedOn"));
        }
        catch (System.Text.Json.JsonException)
        {
            return (null, null);
        }
    }

    private static DateTime? StoredOn(DateTime? value) => value is { } v ? IpRenewalDecisionKey.ToStoredSecond(v) : null;

    private static long OptionOf(string decision) => decision switch
    {
        IpRenewalDecisionKey.Pay => DecisionPay,
        IpRenewalDecisionKey.Abandon => DecisionAbandon,
        _ => DecisionHold,
    };

    /// <summary>Whether <paramref name="decision"/> is one W5 writes (Pay, Abandon, Hold): a decided period.</summary>
    private static bool IsDecided(long? decision) => decision is DecisionPay or DecisionAbandon or DecisionHold;

    /// <summary>
    /// Task 064g (owner D-21a; uac-r2 ruling on 064g's shape): whether the period's decision is final for every entry. The outcome is Paid or
    /// paid by another channel, or dead (Not payable, Cancelled: not open and not Abandoned); or the right has lapsed, on EITHER signal (fail
    /// closed): the row's pipeline Lapsed, or the right Closed with closed reason LAPSED (<see cref="IpRenewalDecisionRow.RightLapsed"/>).
    /// The one exception is the outcome entry's payment on a period a reinstatement covers (<see cref="AsksSkipLimit"/>).
    /// </summary>
    internal static bool IsDecisionClosed(IpRenewalDecisionRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return IpFactCodes.IsPaidOutcome(row.Outcome)
               || (!IpFactCodes.IsOpenOutcome(row.Outcome) && row.Outcome != IpFactCodes.OutcomeAbandoned)
               || row.Pipeline == PipelineLapsed
               || row.RightLapsed;
    }

    /// <summary>Whether the row's current decision is an Abandon (its decision, or its outcome Abandoned).</summary>
    internal static bool IsAbandoned(IpRenewalDecisionRow row) => row.Decision == DecisionAbandon || row.Outcome == IpFactCodes.OutcomeAbandoned;

    /// <summary>
    /// Task 064g (uac-r2: <c>decision_closed</c> for a move away from Abandon once the grace end has passed): whether the period's lapse date has
    /// passed at <paramref name="nowUtc"/>. The lapse date is the grace end, else the due date (the sweep's rule, ip-will-lapse-sweep-design.md
    /// §3); a row with neither is treated as passed (fail closed). Both are office-local calendar dates (rules-engine), so the date has passed
    /// once its whole day has ended in the office's zone; with no usable zone it never has (<see cref="IpOfficeLocalDate.HasPassed"/>, the one
    /// helper the sweep reuses).
    /// </summary>
    internal static bool LapseDatePassed(IpRenewalDecisionRow row, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(row);
        return (row.GraceEnd ?? row.DueDate) is not { } lapse || IpOfficeLocalDate.HasPassed(lapse, nowUtc, row.OfficeZoneId);
    }

    /// <summary>
    /// The instant rules task 410 stamps a closure decision's record with (task 064g, uac-r2 strictly increasing stamp):
    /// <see cref="IpRenewalDecisionKey.NextDecidedOn"/> of the payload's time and the row's decided-on. The verdict's columns carry it; the
    /// writer then replaces it with the verified record's own decided-on, which need only be strictly after the row's (<see cref="IsAfterRow"/>;
    /// uac-r2 review 2 of 064g-1, F4: a resume with a later payload time recomputes another value, and equality was refused as changed).
    /// </summary>
    internal static DateTime ClosureInstant(IpRenewalDecisionInput input, IpRenewalDecisionRow row)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(row);
        return IpRenewalDecisionKey.NextDecidedOn(input.OccurredAt.UtcDateTime, row.DecidedOn);
    }

    /// <summary>
    /// Whether a record's <paramref name="recordOn"/> may become the row's decided-on (task 064g; the closure and standing paths' one rule): it
    /// exists and is strictly after the row's stored decided-on (to the second, as Dataverse keeps it). The record id is already keyed on the
    /// row's prior state, so equality with a recomputed instant adds nothing to uniqueness.
    /// </summary>
    internal static bool IsAfterRow(DateTime? recordOn, IpRenewalDecisionRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return recordOn is { } on && (StoredOn(row.DecidedOn) is not { } rowOn || on > rowOn);
    }

    /// <summary>Whether <paramref name="facts"/>, of a trusted record, are those of <paramref name="input"/>: a person's close or a true outcome of this
    /// renewal, with this outcome and, for a true outcome, this statement and this reason; or a change of its decision to this one, by this person, with this
    /// reason or none. A record that says the statement was not trusted is for the
    /// administrator's entry alone, and that entry takes no other.</summary>
    internal static bool IsThisCallsRecord(IpRenewalDecisionInput input, IpPeriodRecordFacts facts)
    {
        ArgumentNullException.ThrowIfNull(input);
        return facts.RenewalId == input.RenewalId && facts switch
        {
            IpPeriodCloseFacts close => input.Entry == IpRenewalDecisionEntry.PersonClose && close.Outcome == input.Outcome,
            IpTrueOutcomeFacts answer => input.Entry == (answer.StatementNotTrustedCode is null ? IpRenewalDecisionEntry.Correction : IpRenewalDecisionEntry.UntrustedCorrection)
                                         && answer.TrueOutcome == input.Outcome
                                         && answer.StatementId == input.StatementId
                                         && input.Reason is { } reason && answer.ReasonHash == IpPeriodCloseRecords.HashOf(reason),
            IpDecisionChangeFacts change => input.Entry == IpRenewalDecisionEntry.DecisionChange
                                            && change.ChangedDecision == input.Decision
                                            && change.ChangedBy == input.Person
                                            && change.ReasonHash == (input.Reason is { } why ? IpPeriodCloseRecords.HashOf(why) : null),
            _ => false,
        };
    }

    /// <summary>Whether a record that names <paramref name="rowCreatedOn"/>, a person's close or a statement "closed by mistake", is of this very row: the row was
    /// created then. The id does not tell, because a row created again for the same period has the same one. A record that names no time is of no row.</summary>
    internal static bool IsOfThisRow(DateTime? rowCreatedOn, IpRenewalDecisionRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return rowCreatedOn is { } created && StoredOn(row.CreatedOn) == created;
    }

    /// <summary>Whether the row holds <paramref name="reason"/>, the one the call's record states. Line ends don't count: a multi-line column may store them
    /// another way.</summary>
    internal static bool HoldsReason(IpRenewalDecisionRow row, string? reason)
    {
        ArgumentNullException.ThrowIfNull(row);
        return Plain(row.DecisionReason) == Plain(reason);

        static string? Plain(string? text) => text?.ReplaceLineEndings("\n").Trim();
    }

    /// <summary>
    /// Whether the row was written with the record of <paramref name="facts"/>: its outcome, its person and its decided-on, and the date paid for a true
    /// outcome; for a change of the decision its decision and the actor User, whatever the outcome. The person is part of it, so another person's record of the
    /// same moment and outcome is never "already written".
    /// </summary>
    internal static bool HoldsRecord(IpRenewalDecisionRow row, IpPeriodRecordFacts facts, Guid person)
    {
        ArgumentNullException.ThrowIfNull(row);
        return facts.DecidedOnToWrite is { } on && StoredOn(row.DecidedOn) == on && row.DecidedBy == person && facts switch
        {
            IpPeriodCloseFacts close => row.Outcome == OutcomeOptionOf(close.Outcome),
            IpTrueOutcomeFacts answer => row.Outcome == OutcomeOptionOf(answer.TrueOutcome) && row.PaidOn == answer.PaidOn,
            IpDecisionChangeFacts change => row.Decision == OptionOf(change.ChangedDecision) && row.DecisionActor == ActorUser,
            _ => false,
        };
    }

    /// <summary>
    /// Why a true outcome cannot answer <paramref name="statementId"/> about <paramref name="row"/>; null when that statement is trusted and in force for this
    /// row as it was read here, whose version the write is conditional on.
    /// </summary>
    internal static string? StatementProblem(IpMistakeStatements statements, Guid? statementId, IpRenewalDecisionRow row)
    {
        ArgumentNullException.ThrowIfNull(statements);
        ArgumentNullException.ThrowIfNull(row);
        return statements.InForce.FirstOrDefault(s => s.StatementId == statementId) switch
        {
            null => StatementNotInForceCode,
            { Trusted: false } => StatementNotTrustedCode,
            var stated when stated.RenewalId == row.Id
                            && IpClosedByMistakeRules.HoldsMistake(row, stated.RowCreatedOn, stated.MistakenOutcome, stated.MistakenDecidedOn) => null,
            _ => StatementNotInForceCode,
        };
    }

    /// <summary>
    /// Why an administrator's true outcome cannot answer a statement that is not trusted; null when it can. Nothing that statement's record says is used: its id
    /// must be the one computed from <paramref name="row"/> as it was read here, which a person can have closed. It is still not trusted, for the same reason as
    /// when the answer was recorded.
    /// </summary>
    internal static string? UntrustedStatementProblem(IpMistakeStatements statements, IpTrueOutcomeFacts answer, IpRenewalDecisionRow row, int period)
    {
        ArgumentNullException.ThrowIfNull(statements);
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(row);
        if (statements.InForce.FirstOrDefault(s => s.StatementId == answer.StatementId) is not { } stated)
            return StatementNotInForceCode;
        if (stated.Trusted)
            return StatementTrustedCode;
        if (StatementIdOf(row, answer.RightId, period) != answer.StatementId)
            return StatementNotTrustedCode;
        return stated.NotTrustedCode == answer.StatementNotTrustedCode ? null : ChangedCode;
    }

    /// <summary>The Decision Record id of a statement "closed by mistake" about <paramref name="row"/> as it is now, computed from the row alone; null when the row
    /// holds no outcome that a person can close with, or was read without its <c>createdon</c>.</summary>
    internal static Guid? StatementIdOf(IpRenewalDecisionRow row, Guid rightId, int period)
    {
        ArgumentNullException.ThrowIfNull(row);
        var outcome = IpRenewalDecisionKey.OutcomeText(row.Outcome);
        return row.CreatedOn is { } created && IpRenewalDecisionKey.PersonCloseOutcomes.Contains(outcome)
            ? new IpMistakeStatementFacts(row.Id, rightId, row.DesignItemId, period, IpRenewalDecisionKey.ToStoredSecond(created), outcome, row.DecidedOn).RecordId
            : null;
    }

    /// <summary>Whether a series has a period after <paramref name="period"/>: another row that covers a higher one, a block through its last period. Its
    /// outcome does not matter.</summary>
    internal static bool HasLaterPeriod(IReadOnlyList<(int Period, IpRenewalDecisionRow Row)> series, Guid renewalId, int period) =>
        series.Any(r => r.Row.Id != renewalId && IpFactCodes.LastPeriodCovered(r.Period, r.Row.PeriodsCovered) > period);

    private static long OutcomeOptionOf(string outcome) => outcome switch
    {
        IpRenewalDecisionKey.OutcomePaid => IpFactCodes.OutcomePaid,
        IpRenewalDecisionKey.OutcomePaidOtherChannel => IpFactCodes.OutcomePaidOtherChannel,
        IpRenewalDecisionKey.OutcomeNotPayable => OutcomeNotPayable,
        IpRenewalDecisionKey.OutcomeAbandoned => IpFactCodes.OutcomeAbandoned,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Not an outcome a person records."),
    };

    /// <summary>
    /// The verdict for <paramref name="input"/> on the trusted <paramref name="row"/>. For the closure entry, <paramref name="decider"/> is the
    /// verified record's confirmed-by (never a payload value), as for a person's close and a true outcome; the outcome entry takes none.
    /// <paramref name="nowUtc"/> is W5's clock (the
    /// lapse-date close, task 064g, judged office-local). <paramref name="skippedThroughPeriod"/> is the skip limit of the right's reinstatements, for the
    /// outcome entry (<see cref="AsksSkipLimit"/>), a person's close and a true outcome Abandoned. <paramref name="record"/> is the trusted record's facts, for a person's close and a
    /// true outcome.
    /// </summary>
    internal static IpRenewalDecisionVerdict Decide(
        IpRenewalDecisionInput input, IpRenewalDecisionRow row, Guid? decider, DateTime nowUtc, int? skippedThroughPeriod = null,
        IpPeriodRecordFacts? record = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(row);

        return input.Entry switch
        {
            IpRenewalDecisionEntry.Closure => DecideClosure(input, row, decider, nowUtc),
            IpRenewalDecisionEntry.Outcome => DecideOutcome(input, row, skippedThroughPeriod),
            IpRenewalDecisionEntry.PersonClose when record is IpPeriodCloseFacts close && decider is { } by =>
                DecidePersonClose(close, row, by, skippedThroughPeriod),
            IpRenewalDecisionEntry.Correction or IpRenewalDecisionEntry.UntrustedCorrection when record is IpTrueOutcomeFacts answer && decider is { } by =>
                DecideCorrection(input, answer, row, by, nowUtc, skippedThroughPeriod),
            _ => IpRenewalDecisionVerdict.Refuse(PayloadInvalidCode),
        };
    }

    private static IpRenewalDecisionVerdict DecideClosure(IpRenewalDecisionInput input, IpRenewalDecisionRow row, Guid? decider, DateTime nowUtc)
    {
        if (input.Decision is not { } decision || decider is not { } by || by == Guid.Empty)
            return IpRenewalDecisionVerdict.Refuse(PayloadInvalidCode);
        if (input.Reason is { Length: > IpRenewalDecisionInput.ReasonMaxLength })
            return IpRenewalDecisionVerdict.Refuse(PayloadInvalidCode);
        if (decision == IpRenewalDecisionKey.Abandon && input.Reason is null)
            return IpRenewalDecisionVerdict.Refuse(ReasonRequiredCode);

        // D-21a: final once Paid or Lapsed, before any outcome write (a Paid row is never reopened by leaving Abandon).
        if (IsDecisionClosed(row))
            return IpRenewalDecisionVerdict.Refuse(DecisionClosedCode);
        // The same decision again BY THE SAME PERSON: a no-op, nothing written, no change of decider or time (rules-engine: AlreadyRecorded).
        // Another person's same decision is its own change (uac-r2 review 1 of 064g-1, F1): its own record (keyed on the row's prior decided-on,
        // so unique), and the row names them. Never "already written" to a person whose decision the row does not hold.
        if (row.Decision == OptionOf(decision) && row.DecisionActor == ActorUser && row.DecidedBy == by)
            return IpRenewalDecisionVerdict.Already();
        // Task 064g: the one instant, strictly after the row's (to the second, as Dataverse stores it; uac-r2 review 2, F4).
        return DecisionOfAPerson(row, decision, by, ClosureInstant(input, row), input.Reason, nowUtc);
    }

    /// <summary>
    /// A person's <paramref name="decision"/> on a period whose decision is not closed (<see cref="IsDecisionClosed"/>): THE rules that the closure entry and a
    /// change of the decision share, and the columns both write.
    /// </summary>
    private static IpRenewalDecisionVerdict DecisionOfAPerson(
        IpRenewalDecisionRow row, string decision, Guid by, DateTime decidedOn, string? reason, DateTime nowUtc)
    {
        var option = OptionOf(decision);
        // A payment under way: a Hold and an Abandon are refused, and a Pay leaves the pipeline as it is.
        var paymentStep = PaymentStepOf(row);
        var stepMissing = paymentStep == IpRenewalDecisionKey.PaymentStepNotStated;
        if (paymentStep is not null && option != DecisionPay)
            return IpRenewalDecisionVerdict.Refuse(PaymentUnderWayCode) with { PaymentStepMissing = stepMissing };
        // A move away from Abandon: only before the period's lapse date (uac-r2). Rules task 410's route checks Write on the right (one check).
        var leavesAbandon = option != DecisionAbandon && IsAbandoned(row);
        var noZone = leavesAbandon && (row.GraceEnd ?? row.DueDate) is not null && !IpOfficeLocalDate.HasZone(row.OfficeZoneId);
        if (leavesAbandon && LapseDatePassed(row, nowUtc))
            return IpRenewalDecisionVerdict.Refuse(DecisionClosedCode) with { LapseDateNoZone = noZone };

        var columns = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [DecisionColumn] = new OptionSetValue((int)option),
            [DecisionActorColumn] = new OptionSetValue((int)ActorUser),
            [DecidedByColumn] = new EntityReference("systemuser", by),
            [DecidedOnColumn] = decidedOn,
            [DecisionReasonColumn] = reason,
        };
        switch (decision)
        {
            case IpRenewalDecisionKey.Pay:
                // On hold, or Abandoned when leaving Abandon (D-21a): cleared, so the period is open again.
                if (row.Outcome is IpFactCodes.OutcomeOnHold or IpFactCodes.OutcomeAbandoned)
                    columns[OutcomeColumn] = null;
                if (paymentStep is null)
                    columns[PipelineColumn] = new OptionSetValue((int)PipelineInstructedToPay);
                break;
            case IpRenewalDecisionKey.Abandon:
                columns[OutcomeColumn] = new OptionSetValue((int)IpFactCodes.OutcomeAbandoned);
                columns[PipelineColumn] = new OptionSetValue((int)PipelineAbandoned);
                break;
            default:
                columns[OutcomeColumn] = new OptionSetValue((int)IpFactCodes.OutcomeOnHold);
                // Leaving Pay or Abandon (D-21a: clears "Instructed to pay"): the pipeline an undecided open period has, which is none. W3
                // creates its row without sprk_pipeline and the column has no default (Set-IpRenewalSchema.ps1). From undecided or Hold the
                // pipeline is untouched, as in 064a.
                if (leavesAbandon || row.Decision == DecisionPay)
                    columns[PipelineColumn] = null;
                break;
        }

        return new IpRenewalDecisionVerdict(IpRenewalDecisionVerdictKind.Write, WrittenCode, columns, WillLapse: decision == IpRenewalDecisionKey.Abandon)
        {
            LapseDateNoZone = noZone,
            PaymentStepMissing = stepMissing,
        };
    }

    /// <summary>
    /// A person's change of the decision on the trusted <paramref name="row"/>, whose dates, statements and series were judged by the caller. The checks, in this
    /// order: the period's decision is closed, or a reinstatement left it behind (<see cref="IpRenewalHistory.IsSkipped"/>); a move away from Abandon after the
    /// lapse date; a later period; the same decision, made by whichever person; a payment under way; a row that no record can name
    /// (<see cref="RecordingProblem"/>); the reason, for Abandon and for leaving it. A standing instruction's decision can be taken over with the same one.
    /// </summary>
    internal static IpRenewalDecisionVerdict DecideChange(
        IpRenewalDecisionRow row, string decision, Guid by, DateTime decidedOn, string? reason, DateTime nowUtc, int? skippedThroughPeriod, bool hasLaterPeriod)
    {
        ArgumentNullException.ThrowIfNull(row);
        var leavesAbandon = decision != IpRenewalDecisionKey.Abandon && IsAbandoned(row);
        if (IsClosedForAChange(row, skippedThroughPeriod))
            return IpRenewalDecisionVerdict.Refuse(DecisionClosedCode);
        if (leavesAbandon && LapseDatePassed(row, nowUtc))
            return IpRenewalDecisionVerdict.Refuse(LapseDatePassedCode);
        if (hasLaterPeriod)
            return IpRenewalDecisionVerdict.Refuse(LaterPeriodExistsCode);
        if (row.Decision == OptionOf(decision) && row.DecisionActor == ActorUser)
            return IpRenewalDecisionVerdict.Refuse(DecisionSameCode);
        var verdict = DecisionOfAPerson(row, decision, by, decidedOn, reason, nowUtc);
        return verdict.Kind != IpRenewalDecisionVerdictKind.Write ? verdict
            : RecordingProblem(row) is { } problem ? IpRenewalDecisionVerdict.Refuse(problem)
            : reason is null && (leavesAbandon || decision == IpRenewalDecisionKey.Abandon) ? IpRenewalDecisionVerdict.Refuse(ReasonRequiredCode)
            : verdict;
    }

    /// <summary>Why <see cref="DecideChange"/> refuses every decision on <paramref name="row"/>; null when that depends on the decision.</summary>
    internal static string? ChangeProblemOfThePeriod(IpRenewalDecisionRow row, int? skippedThroughPeriod, bool hasLaterPeriod) =>
        IsClosedForAChange(row, skippedThroughPeriod) ? DecisionClosedCode
        : hasLaterPeriod ? LaterPeriodExistsCode
        : RecordingProblem(row);

    private static bool IsClosedForAChange(IpRenewalDecisionRow row, int? skippedThroughPeriod) =>
        IsDecisionClosed(row) || IpRenewalHistory.IsSkipped(row, skippedThroughPeriod);

    /// <summary>Why no record can name what the row holds (<see cref="IpDecisionChangeFacts.IsComplete"/>): its dates, when it was created, and an earlier decision;
    /// null when one can.</summary>
    private static string? RecordingProblem(IpRenewalDecisionRow row) =>
        !DatesFit(row) ? DatesDoNotFitCode
        : !(row.Decision is null or DecisionUndecided || IsDecided(row.Decision)) ? DecisionUnknownCode
        : row.CreatedOn is not null && row.DueDate is not null ? null
        : DecisionRecordInvalidCode;

    /// <summary>Whether the last day the fee can be paid is not before the due date. A row without one of the two dates has none that do not fit.</summary>
    internal static bool DatesFit(IpRenewalDecisionRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return !(row.GraceEnd < row.DueDate);
    }

    /// <summary>Who made the row's decision, as a record's facts name it; null without a decision or an actor.</summary>
    internal static string? ActorTextOf(IpRenewalDecisionRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return !IsDecided(row.Decision) ? null : row.DecisionActor switch
        {
            ActorUser => IpRenewalDecisionKey.ActorPerson,
            ActorStanding => IpRenewalDecisionKey.ActorInstruction,
            _ => null,
        };
    }

    /// <summary>
    /// Who made the decision that <paramref name="row"/> holds, as the facts of a close and of a change name it: the actor, and the person's id for a person's decision. What the row
    /// does not say of its decision is <see cref="IpRenewalDecisionKey.NotStated"/>. An instruction's decision has no person; without a decision both are null.
    /// </summary>
    internal static (string? Actor, string? By) DecidedBefore(IpRenewalDecisionRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (IpRenewalDecisionKey.PriorText(row.Decision) == IpRenewalDecisionKey.PriorText(null))
            return (null, null);
        var actor = ActorTextOf(row) ?? IpRenewalDecisionKey.NotStated;
        return actor == IpRenewalDecisionKey.ActorInstruction
            ? (actor, null)
            : (actor, row.DecidedBy is { } by && by != Guid.Empty ? by.ToString("D", CultureInfo.InvariantCulture) : IpRenewalDecisionKey.NotStated);
    }

    /// <summary>The facts of the Decision Record for <paramref name="decision"/> by <paramref name="person"/> on the row as read, which
    /// <see cref="DecideChange"/> takes; null when they would not be complete.</summary>
    internal static IpDecisionChangeFacts? ChangeFactsOf(
        IpRenewalDecisionRow row, Guid rightId, int period, string decision, Guid person, string? reason)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row is not { CreatedOn: { } created, DueDate: { } due, RowVersion: { Length: > 0 } version })
            return null;
        var (priorActor, priorDecidedBy) = DecidedBefore(row);
        var facts = new IpDecisionChangeFacts(
            row.Id, rightId, row.DesignItemId, period, IpRenewalDecisionKey.ToStoredSecond(created), version, IpRenewalDecisionKey.OutcomeText(row.Outcome),
            IpRenewalDecisionKey.PriorText(row.Decision), StoredOn(row.DecidedOn), priorActor, priorDecidedBy, due, row.GraceEnd ?? due, decision, person,
            reason is null ? null : IpPeriodCloseRecords.HashOf(reason));
        return facts.IsComplete() ? facts : null;
    }

    /// <summary>Whether a statement "closed by mistake" in force is about <paramref name="row"/>: by the renewal it names, or by the id computed from the row,
    /// which one whose facts cannot be read still has.</summary>
    internal static bool IsStatedAsMistake(IpMistakeStatements statements, IpRenewalDecisionRow row, Guid rightId, int period)
    {
        ArgumentNullException.ThrowIfNull(statements);
        ArgumentNullException.ThrowIfNull(row);
        var computed = StatementIdOf(row, rightId, period);
        return statements.InForce.Any(s => s.RenewalId == row.Id || s.StatementId == computed);
    }

    /// <summary>
    /// Whether the outcome entry needs the right's skip limit to judge <paramref name="row"/> (rules-engine task 405d): its pipeline is Lapsed, its outcome
    /// is open and its right is not closed as lapsed now. In every other case the answer is the same with any limit, so it is not read.
    /// </summary>
    internal static bool AsksSkipLimit(IpRenewalDecisionRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Pipeline == PipelineLapsed && IpFactCodes.IsOpenOutcome(row.Outcome) && !row.RightLapsed;
    }

    /// <summary>
    /// The outcome entry: a payment of the period. A period of a lapsed pipeline takes one only when it is closed history of a reinstated right
    /// (<see cref="IpRenewalHistory.IsSkipped"/>): the office can have been paid for a period the reinstatement covers. Its decision stays closed, for the
    /// closure and the standing entry alike (<see cref="IsDecisionClosed"/>).
    /// </summary>
    private static IpRenewalDecisionVerdict DecideOutcome(IpRenewalDecisionInput input, IpRenewalDecisionRow row, int? skippedThroughPeriod)
    {
        if (input.PaidOn is not { } paidOn || input.TaskEventId is null)
            return IpRenewalDecisionVerdict.Refuse(PayloadInvalidCode);
        if (row.Outcome == IpFactCodes.OutcomePaid && row.PaidOn == paidOn)
            return IpRenewalDecisionVerdict.Already();
        var takesPayment = AsksSkipLimit(row)
            ? IpRenewalHistory.IsSkipped(row, skippedThroughPeriod)
            : !IsDecisionClosed(row) && IpFactCodes.IsOpenOutcome(row.Outcome);
        if (!takesPayment)
            return IpRenewalDecisionVerdict.Refuse(DecisionClosedCode);

        return new IpRenewalDecisionVerdict(IpRenewalDecisionVerdictKind.Write, WrittenCode, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [OutcomeColumn] = new OptionSetValue((int)IpFactCodes.OutcomePaid),
            [PipelineColumn] = new OptionSetValue((int)PipelinePaidAwaitingReceipt),
            [PaidOnColumn] = paidOn.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
        });
    }

    /// <summary>Whether a person can close the period: no outcome or on hold, no Abandon as its current decision, no lapse, and not left behind by a
    /// reinstatement (<see cref="IpRenewalHistory.IsSkipped"/>).</summary>
    internal static bool TakesPersonClose(IpRenewalDecisionRow row, int? skippedThroughPeriod)
    {
        ArgumentNullException.ThrowIfNull(row);
        return !IsAbandoned(row) && !IsDecisionClosed(row) && !IpRenewalHistory.IsSkipped(row, skippedThroughPeriod);
    }

    /// <summary>
    /// A person's close. Only a period that <see cref="TakesPersonClose"/> takes one. The record must be of the row as it stands, else the row moved after the record was made:
    /// <see cref="ChangedCode"/>.
    /// </summary>
    private static IpRenewalDecisionVerdict DecidePersonClose(IpPeriodCloseFacts close, IpRenewalDecisionRow row, Guid by, int? skippedThroughPeriod)
    {
        if (!TakesPersonClose(row, skippedThroughPeriod))
            return IpRenewalDecisionVerdict.Refuse(DecisionClosedCode);
        if (close.PriorOutcome != IpRenewalDecisionKey.OutcomeText(row.Outcome) || close.PriorDecision != IpRenewalDecisionKey.PriorText(row.Decision)
            || StoredOn(close.PriorDecidedOn) != StoredOn(row.DecidedOn) || close.DueDate != row.DueDate
            || close.LastPayableDate != (row.GraceEnd ?? row.DueDate) || close.PriorPaymentStep != PaymentStepOf(row) || !IsAfterRow(close.DecidedOnToWrite, row)
            // A close recorded without who decided before says nothing of it.
            || (close.PriorActor is not null && (close.PriorActor, close.PriorDecidedBy) != DecidedBefore(row)))
        {
            return IpRenewalDecisionVerdict.Refuse(ChangedCode);
        }

        return new IpRenewalDecisionVerdict(IpRenewalDecisionVerdictKind.Write, WrittenCode, ByHandColumns(close.Outcome, by, close.DecidedOnToWrite))
        {
            PaymentStepMissing = close.PriorPaymentStep == IpRenewalDecisionKey.PaymentStepNotStated,
        };
    }

    /// <summary>
    /// The true outcome of a period stated as closed by mistake, the statement's own checks done (<see cref="StatementProblem"/>,
    /// <see cref="UntrustedStatementProblem"/>). It is written whatever the
    /// row's outcome is, the same one included: the later decided-on is what ends the statement (<see cref="IpClosedByMistakeRules"/>). Abandoned moves the right
    /// to "Will lapse", but not for a period that a reinstatement left behind (<see cref="IpRenewalHistory.IsSkipped"/>): the right was reinstated after it.
    /// </summary>
    private static IpRenewalDecisionVerdict DecideCorrection(
        IpRenewalDecisionInput input, IpTrueOutcomeFacts answer, IpRenewalDecisionRow row, Guid by, DateTime nowUtc, int? skippedThroughPeriod)
    {
        if (input.Reason is { Length: > IpRenewalDecisionInput.ReasonMaxLength })
            return IpRenewalDecisionVerdict.Refuse(PayloadInvalidCode);
        if (answer.PaidOn > IpOfficeLocalDate.LatestToday(new DateTimeOffset(nowUtc, TimeSpan.Zero)))
            return IpRenewalDecisionVerdict.Refuse(PaidDateInFutureCode);
        if (!IsAfterRow(answer.DecidedOnToWrite, row))
            return IpRenewalDecisionVerdict.Refuse(ChangedCode);

        var columns = ByHandColumns(answer.TrueOutcome, by, answer.DecidedOnToWrite);
        columns[PaidOnColumn] = answer.PaidOn?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        var abandoned = answer.TrueOutcome == IpRenewalDecisionKey.OutcomeAbandoned;
        if (answer.TrueOutcome == IpRenewalDecisionKey.OutcomePaid)
            columns[PipelineColumn] = new OptionSetValue((int)PipelinePaidAwaitingReceipt);
        if (abandoned)
        {
            columns[DecisionColumn] = new OptionSetValue((int)DecisionAbandon);
            columns[DecisionActorColumn] = new OptionSetValue((int)ActorUser);
            columns[DecisionReasonColumn] = input.Reason;
            columns[PipelineColumn] = new OptionSetValue((int)PipelineAbandoned);
        }

        return new IpRenewalDecisionVerdict(
            IpRenewalDecisionVerdictKind.Write, WrittenCode, columns, WillLapse: abandoned && !IpRenewalHistory.IsSkipped(row, skippedThroughPeriod));
    }

    /// <summary>What a person's close and a true outcome both write.</summary>
    private static Dictionary<string, object?> ByHandColumns(string outcome, Guid by, DateTime? decidedOn) => new(StringComparer.Ordinal)
    {
        [OutcomeColumn] = new OptionSetValue((int)OutcomeOptionOf(outcome)),
        [DecidedByColumn] = new EntityReference("systemuser", by),
        [DecidedOnColumn] = decidedOn,
        [PipelineColumn] = null,
    };
}
