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
}

/// <summary>
/// The stored data a standing instruction is derived from, read as the application under the lease (uac-r2 condition 3): the right's
/// instruction, from-period and scope, its procedural parent's instruction and from-period, and its family's instruction, from-period and scope.
/// </summary>
internal sealed record IpRenewalStandingFacts(
    long? RightInstruction, int? RightFromPeriod, long? RightScope,
    long? ParentInstruction, int? ParentFromPeriod,
    long? FamilyInstruction, int? FamilyFromPeriod, long? FamilyScope);

/// <summary>What the stored data decides for one period: a standing decision (PAY_AUTO or DO_NOT_RENEW) and where it came from, or none and why.</summary>
internal sealed record IpRenewalStandingDerivation(string? Decision, string? Source, string Code);

/// <summary>The Decision Record W5's closure entry checks, read as the application by its recomputed id.</summary>
internal sealed record IpRenewalDecisionRecordFacts(
    Guid Id, Guid? CreatedBy, Guid? CreatedOnBehalfBy, Guid? RegardingRight, string? ActionCode, Guid? ConfirmedBy)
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
    internal static IpRenewalDecisionVerdict Refuse(string code) => new(IpRenewalDecisionVerdictKind.Refuse, code, Empty);

    internal static IpRenewalDecisionVerdict Already() =>
        new(IpRenewalDecisionVerdictKind.AlreadyWritten, IpRenewalDecisionRules.AlreadyWrittenCode, Empty);

    internal static IpRenewalDecisionVerdict NothingToDecide() =>
        new(IpRenewalDecisionVerdictKind.NothingToDecide, IpRenewalDecisionRules.NoStandingDecisionCode, Empty);

    private static readonly IReadOnlyDictionary<string, object?> Empty = new Dictionary<string, object?>();
}

/// <summary>
/// spaarke-ip-module-r1 task 064a (contract §3.6, W5): the pure rules of the renewal decision writer. No I/O. The checks, in order: the
/// trusted row (<see cref="TrustedPeriod"/>), the Decision Record (closure, <see cref="RecordProblem"/>), then <see cref="Decide"/>: the
/// reason, AlreadyWritten, the closed row, the columns.
/// </summary>
/// <remarks>
/// <para><b>The W5-only columns</b> are named here and in <see cref="IpRenewalDecisionWriter"/> only (<c>IpRenewalW5ColumnGuardTests</c>;
/// W3 names <c>sprk_outcome</c> at create, <c>IpRenewalRules</c> classifies them, the fact source reads them).</para>
/// <para><b>Columns written</b> (task-064-notes.md §2; option values by label order, Set-IpRenewalSchema.ps1):</para>
/// <list type="bullet">
/// <item>PAY: decision Pay, actor User, decided by and on, the reason (or cleared), On hold cleared (any other outcome untouched), pipeline
/// Instructed to pay.</item>
/// <item>ABANDON: decision Abandon, actor User, decided by and on, the reason (required), outcome Abandoned, pipeline Abandoned; the right moves
/// to Will lapse (owner 2026-12-19; a seam until 064f seeds the stage).</item>
/// <item>HOLD: decision Hold, actor User, decided by and on, the reason (or cleared), outcome On hold; pipeline untouched.</item>
/// <item>The due-date outcome: outcome Paid, pipeline Paid, awaiting receipt, paid on; the decision columns untouched.</item>
/// </list>
/// <para><b>Owner O8.</b> A Pay leaves the period open, so an Abandon may follow as a new decision with its own record; an Abandon makes the
/// outcome Abandoned, which is not open, so nothing follows it (<see cref="DecisionClosedCode"/>).</para>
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

    // sprk_pipeline: Unprocessed, Reminder sent, Instructed to pay, Instructed to abandon, Paid awaiting receipt, Receipt received, Closed,
    // Abandoned, Lapsed.
    internal const long PipelineInstructedToPay = 100000002;
    internal const long PipelinePaidAwaitingReceipt = 100000004;
    internal const long PipelineAbandoned = 100000007;

    internal const string WrittenCode = "ip_renewal.decision_written";
    internal const string AlreadyWrittenCode = "ip_renewal.decision_already_written";

    /// <summary>Final, one generic code: no row, a row a person created, a row at no W3 id of its right, or a right that is not active.</summary>
    internal const string NotFoundCode = "ip_renewal.not_found";

    /// <summary>Final: an ABANDON with no reason.</summary>
    internal const string ReasonRequiredCode = "ip_renewal.reason_required";

    /// <summary>Final: the period's outcome is not open (a terminal outcome, Not payable or Cancelled).</summary>
    internal const string DecisionClosedCode = "ip_renewal.decision_closed";

    /// <summary>Final: the Decision Record is not this decision's (another id, missing, not app-created, another right, another code, no decider).</summary>
    internal const string DecisionRecordInvalidCode = "ip_renewal.decision_record_invalid";

    /// <summary>
    /// Final (task 064a, uac-r2 condition 4): a decision may only move a period FORWARD: Hold, then Pay, then Abandon. A repeat with other
    /// content, or a step back (Pay then Hold, Hold then Hold again later), is refused, because the record key is one per (renewal, decision):
    /// a second Pay after a Hold would reuse the first Pay's record, whose decider and time no longer describe it.
    /// </summary>
    internal const string DecisionOrderCode = "ip_renewal.decision_order";

    /// <summary>Not an error (standing path): the stored data decides nothing for this period (no standing instruction, ASK, paid by another
    /// channel (owner O2), below the instruction's from-period, Monitor only (owner O5)), or a user's decision stands. Nothing is written.</summary>
    internal const string NoStandingDecisionCode = "ip_renewal.no_standing_decision";

    /// <summary>Final (standing path): the right's resolved renewal scope is Off, so nothing is decided for it.</summary>
    internal const string ScopeOffCode = "ip_renewal.scope_off";

    /// <summary>
    /// The coded, counted Warning (uac-r2 condition 3) when the standing path wrote its Decision Record and the row was then refused or could not
    /// be written: the record stays (append-only) and is ignored, because every consumer (064f's sweep) requires the row and the record together;
    /// the row's stored outcome stays the only source of truth. A retryable cause is finished by the next trigger (W3's re-send).
    /// </summary>
    internal const string StandingRecordUnappliedCode = "ip_renewal.standing_record_unapplied";

    /// <summary>Final: the engine does not confirm the due-date Task the outcome entry names.</summary>
    internal const string TaskUnconfirmedCode = "ip_renewal.task_unconfirmed";

    /// <summary>Final: a payload built for one entry point was sent to another, or a reason longer than the row takes.</summary>
    internal const string PayloadInvalidCode = IpRenewalPeriodRules.PayloadInvalidCode;

    /// <summary>Retryable: the row changed after it was read (its version-conditional update met another version).</summary>
    internal const string ChangedCode = IpRenewalPeriodRules.ChangedCode;

    /// <summary>Retryable: another write of the right's renewals holds the lease.</summary>
    internal const string BusyCode = IpRenewalPeriodRules.BusyCode;

    /// <summary>Retryable (uac-r2 review 2 of 064a, K): the right's lease was no longer held when W5 renewed it before a write (it expired or
    /// was taken). Nothing further was written; every write is version-conditional regardless.</summary>
    internal const string LeaseLostCode = "ip_renewal.lease_lost";

    /// <summary>Retryable: a read or write faulted.</summary>
    internal const string UnavailableCode = IpRenewalPeriodRules.UnavailableCode;

    /// <summary>
    /// The period of a trusted row (uac-r2 condition 2): created by the application (<see cref="IpRenewalHistory.CreatedByApplication"/>) and
    /// sitting at a W3 id of its right (<see cref="IpRenewalPeriodRules.PeriodsById"/>), so a person-created row, or a W3 row re-pointed to
    /// another right, is never decided and never raises a completion. Null when the row is not trusted.
    /// </summary>
    internal static int? TrustedPeriod(IpRenewalDecisionRow row, Guid me)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.RightId is not { } right || !IpRenewalHistory.CreatedByApplication(row, me))
            return null;
        return IpRenewalPeriodRules.PeriodsById(right, row.DesignItemId).TryGetValue(row.Id, out var period) ? period : null;
    }

    /// <summary>
    /// The closure entry's Decision Record check (rules-engine R1, uac-r2 U2), or null when the record is this decision's: the payload's id
    /// equals the id RECOMPUTED from the renewal, the row's prior decision and decided-on as W5 read them, and the decision
    /// (<see cref="IpRenewalDecisionKey.EngineRecordIdOf"/>: binds the renewal row, so its period, the transition and the decision), the record at that id exists, was created by the Decision Record writer's identity
    /// (<paramref name="recordWriter"/>) on no one's behalf, regards the renewal's right, carries the decision's action code, and names its
    /// decider.
    /// </summary>
    internal static string? RecordProblem(
        IpRenewalDecisionInput input, IpRenewalDecisionRow row, IpRenewalDecisionRecordFacts? record, Guid rightId, Guid recordWriter)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(row);
        if (input.Entry != IpRenewalDecisionEntry.Closure || input.Decision is not { } decision)
            return PayloadInvalidCode;

        var expected = IpRenewalDecisionKey.EngineRecordIdOf(input.RenewalId, row.Decision, row.DecidedOn, decision);
        if (input.DecisionRecordId != expected)
            return DecisionRecordInvalidCode;
        return RecordFactsProblem(record, expected, IpRenewalDecisionKey.EngineActionCodeOf(decision), personDecides: true, rightId, recordWriter);
    }

    /// <summary>
    /// The standing path's Decision Record check (uac-r2 ruling on the 064a stop point, condition 1): THE SAME checks as the closure entry's,
    /// with no shortcut. The record's id is RECOMPUTED (<see cref="IpRenewalDecisionKey.StandingRecordIdOf"/> of the renewal, the prior decision
    /// and decided-on the record was keyed on, and the decision the data derives, never a value carried from the write), and the record at it must exist, be created by the Decision Record writer's
    /// identity on no one's behalf, regard the renewal's right and carry <see cref="IpRenewalDecisionKey.StandingActionCodeOf"/>. The one
    /// difference is the decider: a standing instruction has NO person (U3: nobody asked), so the record must name none, and a record that
    /// names a person is not a standing record.
    /// </summary>
    internal static string? StandingRecordProblem(
        Guid renewalId, long? priorDecision, DateTime? priorDecidedOn, string decision, IpRenewalDecisionRecordFacts? record, Guid rightId,
        Guid recordWriter) =>
        RecordFactsProblem(
            record, IpRenewalDecisionKey.StandingRecordIdOf(renewalId, priorDecision, priorDecidedOn, decision),
            IpRenewalDecisionKey.StandingActionCodeOf(decision),
            personDecides: false, rightId, recordWriter);

    private static string? RecordFactsProblem(
        IpRenewalDecisionRecordFacts? record, Guid expectedId, string expectedCode, bool personDecides, Guid rightId, Guid recordWriter)
    {
        if (record is null || record.Id != expectedId)
            return DecisionRecordInvalidCode;
        if (recordWriter == Guid.Empty || record.CreatedBy != recordWriter || record.CreatedOnBehalfBy is not null)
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
    /// What the right's stored data decides for <paramref name="period"/> (task-064-notes.md §1; owner O1, O2, O5; uac-r2 condition 3): the scope
    /// first (<see cref="IpFactCodes.ResolveRenewalScope"/>: Off refuses, Monitor only decides nothing), then the instruction resolved right,
    /// procedural parent, family (the first level that holds one, as the fact document resolves it), applied from its from-period on. Only
    /// PAY_AUTO and DO_NOT_RENEW decide; ASK and PAID_OTHER_CHANNEL (owner O2) decide nothing. Below the from-period nothing is decided
    /// (the engine planner's reading; rules-engine R7's "next level up" is task 064c's).
    /// </summary>
    internal static IpRenewalStandingDerivation StandingDecisionOf(IpRenewalStandingFacts facts, int period)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var scope = IpFactCodes.ResolveRenewalScope(facts.RightScope, facts.FamilyScope);
        if (scope == IpFactCodes.RenewalScopeOff)
            return new(null, null, ScopeOffCode);
        if (scope == IpFactCodes.RenewalScopeMonitorOnly)
            return new(null, null, NoStandingDecisionCode);

        var (value, fromPeriod, source) =
            facts.RightInstruction is not null ? (facts.RightInstruction, facts.RightFromPeriod, "RIGHT")
            : facts.ParentInstruction is not null ? (facts.ParentInstruction, facts.ParentFromPeriod, "PARENT")
            : facts.FamilyInstruction is not null ? (facts.FamilyInstruction, facts.FamilyFromPeriod, "FAMILY")
            : ((long?)null, (int?)null, "DEFAULT");

        var decision = IpFactCodes.RenewalInstruction(value) switch
        {
            "PAY_AUTO" => IpRenewalDecisionKey.PayAuto,
            "DO_NOT_RENEW" => IpRenewalDecisionKey.DoNotRenew,
            _ => null,
        };
        if (decision is null || (fromPeriod is { } from && period < from))
            return new(null, null, NoStandingDecisionCode);
        return new(decision, source, WrittenCode);
    }

    /// <summary>
    /// The standing path's verdict for <paramref name="decision"/> (PAY_AUTO or DO_NOT_RENEW) on the trusted <paramref name="row"/>, decided at
    /// <paramref name="now"/>. A standing instruction never overrides a user's decision (that row is left as it is: nothing to decide); it
    /// writes an undecided open row, or moves its own Pay forward to an Abandon when the instruction changed. Columns: decision, actor Standing
    /// instruction, no decider, decided on, no reason; PAY_AUTO: pipeline Instructed to pay, the outcome untouched (owner O1: paid only on
    /// evidence); DO_NOT_RENEW: outcome Abandoned, pipeline Abandoned, the right to Will lapse (the 064f seam).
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
        if (!IpFactCodes.IsOpenOutcome(row.Outcome))
            return IpRenewalDecisionVerdict.Refuse(DecisionClosedCode);
        if (row.DecisionActor == ActorUser && Rank(row.Decision) > 0)
            return IpRenewalDecisionVerdict.NothingToDecide();
        if (Rank(option) <= Rank(row.Decision))
            return IpRenewalDecisionVerdict.Refuse(DecisionOrderCode);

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
    /// A retried closure that already landed (uac-r2 review 2, F4): the row holds this decision, by a user, decided on the payload's time as
    /// Dataverse stores it. Judged BEFORE the record check, because the record's key names the transition the row has since made (the prior
    /// is now this decision, so the id cannot be recomputed from the row). The record at the payload's id must still be an engine record of this
    /// renewal's decision (<see cref="IsThisRenewalsEngineRecord"/>: its facts rebuild the payload's id for THIS renewal), naming the person the
    /// row names; otherwise the normal check answers.
    /// </summary>
    internal static bool IsClosureRepeat(
        IpRenewalDecisionInput input, IpRenewalDecisionRow row, IpRenewalDecisionRecordFacts? record, Guid rightId, Guid recordWriter)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(row);
        return input.Entry == IpRenewalDecisionEntry.Closure
               && input.Decision is { } decision
               && IpRenewalDecisionKey.UserDecisions.Contains(decision, StringComparer.Ordinal)
               && row.Decision == OptionOf(decision)
               && row.DecisionActor == ActorUser
               && StoredOn(row.DecidedOn) == IpRenewalDecisionKey.ToStoredSecond(input.OccurredAt.UtcDateTime)
               && IsThisRenewalsEngineRecord(input, record, rightId, recordWriter)
               && record!.ConfirmedBy == row.DecidedBy;
    }

    /// <summary>
    /// Whether <paramref name="record"/> is an engine record of THIS renewal's <paramref name="input"/> decision at the payload's id: its facts
    /// checks pass (by the record writer, regarding the right, this decision's code, naming a decider) and the id its own transition facts
    /// rebuild for THIS renewal (<see cref="IpRenewalDecisionKey.EngineRecordIdOfFacts"/>) is the payload's id. Another renewal's record, or a
    /// record whose facts do not name its id, is not (uac-r2 check of 5785d7d1fd: a probe got AlreadyWritten from another renewal's record).
    /// </summary>
    internal static bool IsThisRenewalsEngineRecord(IpRenewalDecisionInput input, IpRenewalDecisionRecordFacts? record, Guid rightId, Guid recordWriter)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input.Entry == IpRenewalDecisionEntry.Closure
               && input.Decision is { } decision
               && IpRenewalDecisionKey.UserDecisions.Contains(decision, StringComparer.Ordinal)
               && input.DecisionRecordId is { } recordId
               && RecordFactsProblem(record, recordId, IpRenewalDecisionKey.EngineActionCodeOf(decision), personDecides: true, rightId, recordWriter) is null
               && IpRenewalDecisionKey.EngineRecordIdOfFacts(input.RenewalId, record!.PriorDecisionFact, record.PriorDecidedOnFact, decision) == recordId;
    }

    /// <summary>
    /// A closure race (uac-r2 check of 5785d7d1fd, F4): the payload's record is a genuine engine record of this renewal's decision, keyed on the
    /// row as the engine read it, but the row has moved since, so its id is not the one W5 recomputes. Retryable (<see cref="ChangedCode"/>): the
    /// engine re-reads the row and re-keys. A record that fails the facts check stays <see cref="DecisionRecordInvalidCode"/>.
    /// </summary>
    internal static bool IsEarlierTransitionsRecord(
        IpRenewalDecisionInput input, IpRenewalDecisionRow row, IpRenewalDecisionRecordFacts? payloadRecord, Guid rightId, Guid recordWriter)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(row);
        return input.Decision is { } decision
               && IsThisRenewalsEngineRecord(input, payloadRecord, rightId, recordWriter)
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

    /// <summary>Where a decision stands in the one forward order (condition 4): undecided, Hold, Pay, Abandon.</summary>
    private static int Rank(long? decision) => decision switch
    {
        DecisionHold => 1,
        DecisionPay => 2,
        DecisionAbandon => 3,
        _ => 0,
    };

    /// <summary>
    /// The verdict for <paramref name="input"/> on the trusted <paramref name="row"/>. For the closure entry, <paramref name="decider"/> is the
    /// verified record's confirmed-by (never a payload value); the outcome entry takes none.
    /// </summary>
    internal static IpRenewalDecisionVerdict Decide(IpRenewalDecisionInput input, IpRenewalDecisionRow row, Guid? decider)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(row);

        return input.Entry switch
        {
            IpRenewalDecisionEntry.Closure => DecideClosure(input, row, decider),
            IpRenewalDecisionEntry.Outcome => DecideOutcome(input, row),
            _ => IpRenewalDecisionVerdict.Refuse(PayloadInvalidCode),
        };
    }

    private static IpRenewalDecisionVerdict DecideClosure(IpRenewalDecisionInput input, IpRenewalDecisionRow row, Guid? decider)
    {
        if (input.Decision is not { } decision || decider is not { } by || by == Guid.Empty)
            return IpRenewalDecisionVerdict.Refuse(PayloadInvalidCode);
        if (input.Reason is { Length: > IpRenewalDecisionInput.ReasonMaxLength })
            return IpRenewalDecisionVerdict.Refuse(PayloadInvalidCode);
        if (decision == IpRenewalDecisionKey.Abandon && input.Reason is null)
            return IpRenewalDecisionVerdict.Refuse(ReasonRequiredCode);

        var option = decision switch
        {
            IpRenewalDecisionKey.Pay => DecisionPay,
            IpRenewalDecisionKey.Abandon => DecisionAbandon,
            _ => DecisionHold,
        };
        // Dataverse keeps a date-time to the second (uac-r2 review 2, F4): the value compared and the value written are the stored one.
        var decidedOn = IpRenewalDecisionKey.ToStoredSecond(input.OccurredAt.UtcDateTime);

        // A repeat (the engine resuming after an Unavailable) finds its own decision: nothing is written.
        if (row.Decision == option && row.DecisionActor == ActorUser && row.DecidedBy == by && StoredOn(row.DecidedOn) == decidedOn)
            return IpRenewalDecisionVerdict.Already();
        if (!IpFactCodes.IsOpenOutcome(row.Outcome))
            return IpRenewalDecisionVerdict.Refuse(DecisionClosedCode);
        // Condition 4: only forward (Hold, Pay, Abandon), so no decision's one keyed record is ever used for a second occurrence.
        if (Rank(option) <= Rank(row.Decision))
            return IpRenewalDecisionVerdict.Refuse(DecisionOrderCode);

        var columns = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [DecisionColumn] = new OptionSetValue((int)option),
            [DecisionActorColumn] = new OptionSetValue((int)ActorUser),
            [DecidedByColumn] = new EntityReference("systemuser", by),
            [DecidedOnColumn] = decidedOn,
            [DecisionReasonColumn] = input.Reason,
        };
        switch (decision)
        {
            case IpRenewalDecisionKey.Pay:
                if (row.Outcome == IpFactCodes.OutcomeOnHold)
                    columns[OutcomeColumn] = null;
                columns[PipelineColumn] = new OptionSetValue((int)PipelineInstructedToPay);
                break;
            case IpRenewalDecisionKey.Abandon:
                columns[OutcomeColumn] = new OptionSetValue((int)IpFactCodes.OutcomeAbandoned);
                columns[PipelineColumn] = new OptionSetValue((int)PipelineAbandoned);
                break;
            default:
                columns[OutcomeColumn] = new OptionSetValue((int)IpFactCodes.OutcomeOnHold);
                break;
        }

        return new IpRenewalDecisionVerdict(IpRenewalDecisionVerdictKind.Write, WrittenCode, columns,
            WillLapse: decision == IpRenewalDecisionKey.Abandon);
    }

    private static IpRenewalDecisionVerdict DecideOutcome(IpRenewalDecisionInput input, IpRenewalDecisionRow row)
    {
        if (input.PaidOn is not { } paidOn || input.TaskEventId is null)
            return IpRenewalDecisionVerdict.Refuse(PayloadInvalidCode);
        if (row.Outcome == IpFactCodes.OutcomePaid && row.PaidOn == paidOn)
            return IpRenewalDecisionVerdict.Already();
        if (!IpFactCodes.IsOpenOutcome(row.Outcome))
            return IpRenewalDecisionVerdict.Refuse(DecisionClosedCode);

        return new IpRenewalDecisionVerdict(IpRenewalDecisionVerdictKind.Write, WrittenCode, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [OutcomeColumn] = new OptionSetValue((int)IpFactCodes.OutcomePaid),
            [PipelineColumn] = new OptionSetValue((int)PipelinePaidAwaitingReceipt),
            [PaidOnColumn] = paidOn.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
        });
    }
}
