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
    public string? RowVersion { get; init; }
}

/// <summary>The Decision Record W5's closure entry checks, read as the application by its recomputed id.</summary>
internal sealed record IpRenewalDecisionRecordFacts(
    Guid Id, Guid? CreatedBy, Guid? CreatedOnBehalfBy, Guid? RegardingRight, string? ActionCode, Guid? ConfirmedBy);

/// <summary>What W5 does.</summary>
internal enum IpRenewalDecisionVerdictKind
{
    /// <summary>Update the row with <see cref="IpRenewalDecisionVerdict.Columns"/>.</summary>
    Write,

    /// <summary>The row already holds this decision (or outcome): nothing is written.</summary>
    AlreadyWritten,

    /// <summary>Final: nothing is written.</summary>
    Refuse,
}

/// <summary>The verdict, its code, the W5 columns to write, and whether the right moves to Will lapse with it.</summary>
internal sealed record IpRenewalDecisionVerdict(
    IpRenewalDecisionVerdictKind Kind, string Code, IReadOnlyDictionary<string, object?> Columns, bool WillLapse = false)
{
    internal static IpRenewalDecisionVerdict Refuse(string code) => new(IpRenewalDecisionVerdictKind.Refuse, code, Empty);

    internal static IpRenewalDecisionVerdict Already() =>
        new(IpRenewalDecisionVerdictKind.AlreadyWritten, IpRenewalDecisionRules.AlreadyWrittenCode, Empty);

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

    // sprk_decisionactor: User, Standing instruction.
    internal const long ActorUser = 100000000;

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

    /// <summary>Final: the engine does not confirm the due-date Task the outcome entry names.</summary>
    internal const string TaskUnconfirmedCode = "ip_renewal.task_unconfirmed";

    /// <summary>Final: a payload built for one entry point was sent to another, or a reason longer than the row takes.</summary>
    internal const string PayloadInvalidCode = IpRenewalPeriodRules.PayloadInvalidCode;

    /// <summary>Retryable: the row changed after it was read (its version-conditional update met another version).</summary>
    internal const string ChangedCode = IpRenewalPeriodRules.ChangedCode;

    /// <summary>Retryable: another write of the right's renewals holds the lease.</summary>
    internal const string BusyCode = IpRenewalPeriodRules.BusyCode;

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
    /// equals the id RECOMPUTED from the renewal and the decision (<see cref="IpRenewalDecisionKey.EngineRecordIdOf"/>: binds the renewal row,
    /// so its period, and the decision), the record at that id exists, was created by the Decision Record writer's identity
    /// (<paramref name="recordWriter"/>) on no one's behalf, regards the renewal's right, carries the decision's action code, and names its
    /// decider.
    /// </summary>
    internal static string? RecordProblem(IpRenewalDecisionInput input, IpRenewalDecisionRecordFacts? record, Guid rightId, Guid recordWriter)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Entry != IpRenewalDecisionEntry.Closure || input.Decision is not { } decision)
            return PayloadInvalidCode;

        var expected = IpRenewalDecisionKey.EngineRecordIdOf(input.RenewalId, decision);
        if (input.DecisionRecordId != expected || record is null || record.Id != expected)
            return DecisionRecordInvalidCode;
        if (recordWriter == Guid.Empty || record.CreatedBy != recordWriter || record.CreatedOnBehalfBy is not null)
            return DecisionRecordInvalidCode;
        if (record.RegardingRight != rightId)
            return DecisionRecordInvalidCode;
        if (!string.Equals(record.ActionCode, IpRenewalDecisionKey.EngineActionCodeOf(decision), StringComparison.Ordinal))
            return DecisionRecordInvalidCode;
        if (record.ConfirmedBy is not { } by || by == Guid.Empty)
            return DecisionRecordInvalidCode;
        return null;
    }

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
        var decidedOn = input.OccurredAt.UtcDateTime;

        // A repeat (the engine resuming after an Unavailable) finds its own decision: nothing is written.
        if (row.Decision == option && row.DecisionActor == ActorUser && row.DecidedBy == by && row.DecidedOn == decidedOn)
            return IpRenewalDecisionVerdict.Already();
        if (!IpFactCodes.IsOpenOutcome(row.Outcome))
            return IpRenewalDecisionVerdict.Refuse(DecisionClosedCode);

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
