using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Telemetry;

namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>
/// The answer of <see cref="IpRenewalDecisionWriter.ReadPeriodStandingAsync"/>: exactly one of the three is set. Neither code is ever an open period.
/// </summary>
internal sealed record IpRenewalStandingAnswer
{
    private IpRenewalStandingAnswer()
    {
    }

    /// <summary>How the period stands, by the judgement of W5's standing entry.</summary>
    public IpRenewalPeriodStanding? Standing { get; private init; }

    /// <summary>When the standing decision not to renew was made, from the decision's own keyed record, in UTC at the stored second. Set exactly with
    /// <see cref="IpRenewalPeriodStanding.StandingAbandoned"/> (<see cref="IpRenewalDecisionRules.StandingDecidedOn"/>). It is never logged.</summary>
    public DateTime? DecidedOn { get; private init; }

    /// <summary>The row or the right takes no judgement (<c>ip_renewal.not_found</c>, <c>ip_renewal.history_unreadable</c>,
    /// <c>ip_renewal.reinstatement_not_trusted</c>, <c>ip_renewal.lapse_date_missing</c>); the same question answers the same.</summary>
    public string? RefusedCode { get; private init; }

    /// <summary>It cannot be said now (busy, changed, lease lost, a fault): the question can be asked again.</summary>
    public string? UnavailableCode { get; private init; }

    /// <exception cref="ArgumentException"><paramref name="decidedOn"/> is not what goes with <paramref name="standing"/>.</exception>
    internal static IpRenewalStandingAnswer Of(IpRenewalPeriodStanding standing, DateTime? decidedOn = null) =>
        new() { Standing = standing, DecidedOn = IpRenewalDecisionRules.StandingDecidedOn(standing, decidedOn) };

    internal static IpRenewalStandingAnswer Refused(string code) => new() { RefusedCode = code };

    internal static IpRenewalStandingAnswer Unavailable(string code) => new() { UnavailableCode = code };
}

/// <summary>
/// spaarke-ip-module-r1 task 064a (contract §3.6, W5 <c>RecordIpRenewalDecision</c>): THE writer of a renewal period's decision and outcome
/// columns (<see cref="IpRenewalDecisionRules.W5Columns"/>).
/// </summary>
/// <remarks>
/// <para><b>Entry points</b> (uac-r2 U1), each with its own payload factory, and each pinned by <c>IpRenewalDecisionWriterCallerGuardTests</c>:</para>
/// <list type="bullet">
/// <item><see cref="RecordClosureDecisionAsync"/>: a user's PAY, ABANDON or HOLD, from rules task 410's engine decision route, after the
/// engine's keyed Decision Record exists. Pin EMPTY until 410 adds its route under uac-r2 review.</item>
/// <item><see cref="RecordOutcomeAsync"/>: the due-date Task closed Completed, from the engine's close path, verified through
/// <see cref="IIpRenewalTaskConfirmation"/>. Pin EMPTY until the engine's close path and its confirmation seam exist.</item>
/// <item><see cref="RecordStandingDecisionAsync"/>: a standing instruction (PAY_AUTO, DO_NOT_RENEW), from W3's post-commit hand-off only
/// (<c>IpRenewalPeriodWriter.HandOffStandingAsync</c>). See "The standing path" below.</item>
/// <item><see cref="RecordPersonCloseAsync"/>: a person closes an open period as paid by another channel or not payable, from
/// <see cref="IpRenewalByHand"/> only, which has checked the person's access. See "Closed by hand" below.</item>
/// <item><see cref="RecordCorrectedOutcomeAsync"/>: the true outcome of a period stated as closed by mistake, from
/// <see cref="IpRenewalByHand"/> only.</item>
/// <item><see cref="RecordOutcomeOfUntrustedStatementAsync"/>: the same, by an IP administrator, when the statement's own record is not trusted.</item>
/// <item><see cref="ReadPeriodStandingAsync"/>: how a period stands now, for the rules engine's confirmation of a held item (rules-engine task 405n, uac-r2
/// 2026-12-24). It writes nothing. It judges by the standing entry's own steps, in their order, under the right's lease.</item>
/// </list>
/// <para><b>The standing path</b> (uac-r2 ruling on the 064a stop point: option (b), with conditions 1-4). Under the right's lease: (a) the
/// trusted row; (b) the decision DERIVED from the right's stored data read as the application (<see cref="IpRenewalDecisionRules.StandingDecisionOf"/>:
/// scope, then the instruction right, parent, family, from its from-period; a pay only from that level's service start date). While the right's family is not known
/// the path ends here, for every row, Unavailable <c>ip_renewal.family_unknown</c>; (c) the row judged (<see cref="IpRenewalDecisionRules.DecideStanding"/>)
/// BEFORE any record, so a period that needs nothing gets no record; (d) the keyed record written FIRST, as the Decision Record writer, at
/// <see cref="IpRenewalDecisionKey.StandingRecordIdOf"/> (<c>DecisionRecordWriter.WriteIpRenewalDecisionAsync</c>, idempotent); (e) the record
/// READ BACK at the recomputed id and checked exactly as any record (<see cref="IpRenewalDecisionRules.StandingRecordProblem"/>); the write's own
/// answer is never trusted; (f) the row update, version-conditional, as the application. A version mismatch is re-read and judged once more.</para>
/// <para><b>Resume</b> (condition 2). A crash or fault after (d) leaves the record and an undecided row. W3's hand-off answers the engine
/// Unavailable <c>ip_renewal.standing_pending</c> whenever this path is Unavailable, so the engine re-sends the period, W3 runs again (AlreadyWritten)
/// and its hand-off re-runs this path, which finds the record at the keyed id (no second record) and finishes the row.</para>
/// <para><b>Withdrawal</b> (fact contract 1.13.0). When the data gives no decision because the look-up ends for the period
/// (<see cref="IpRenewalStandingDerivation.EndedBy"/>), a decision that an earlier instruction made is taken back, by the same steps (c) to (f) with a record
/// of its own kind (<see cref="IpRenewalDecisionKey.WithdrawalRecordIdOf"/>): the row is open and undecided again. It runs here only, so only when the engine
/// hands the period over; a changed from-period alone does nothing. It sends no raise, moves no stage and deletes nothing. What it leaves
/// (<see cref="IpRenewalDecisionRules.DecideWithdrawal"/>): a Pay that somebody has acted on stays and the period stays open; an Abandon that can no longer be
/// opened again stays and the period is Settled, for this entry and for <see cref="ReadPeriodStandingAsync"/> alike
/// (<see cref="JudgedPeriodStandingAsync"/>). A withdrawal record whose row write did not follow is accepted: nobody derives the period's state from a
/// record alone.</para>
/// <para><b>Period standing</b> (task 064, agreed with rules-engine-r1). The standing entry answers
/// <see cref="IpRenewalWriteResult.PeriodStanding"/> from the row it judged, or the row it wrote, and the right's status
/// (<see cref="IpRenewalDecisionRules.PeriodStandingOf"/>). On an AlreadyWritten do-not-renew, where the record's id cannot be recomputed from the
/// row, one query must find exactly one intact record (<see cref="StandingAbandonDecidedOnAsync"/>); a fault there is Unavailable, as any
/// fault. <see cref="IpRenewalWriteResult.DecidedOn"/> comes from the record read for the answer, by either way. The other two entries, and every refusal before the
/// row is trusted, answer Open.</para>
/// <para><b>Refused after the record</b> (condition 3): a coded, counted Warning
/// (<see cref="IpRenewalDecisionRules.StandingRecordUnappliedCode"/>, <c>ip.renewal.standing_record_unapplied</c>) naming the record id and the
/// renewal id. The record is ignored by every consumer (064f needs the row's outcome and the record together); the row stays the truth.</para>
/// <para><b>ONE caller check, on the engine route (rules-engine reply 2026-12-19, uac-r2 U2).</b> W5 takes no principal and writes as the
/// application. The acting user's Write on the renewal, and the record's confirmed-by being that user, are checked ONCE, by rules task 410's
/// route, as the caller. W5 does not check them a second time: it reads the decider from the verified Decision Record's
/// <c>sprk_confirmedby</c>, never from the payload. The four entries for a person's change by hand take the question whether that person holds Write on the
/// row (for a change of the decision on the right as well), and ask it under the lease before each write.</para>
/// <para><b>Checks, in order</b> (task-064-notes.md §2): (1) the per-right lease (W3's, <see cref="IpRenewalPeriodWriter.LeaseIdOf"/>; held:
/// Unavailable <c>ip_renewal.busy</c>); (2) the row, read app-only and judged by the history's own per-row check
/// (<see cref="IpRenewalHistory.KindOf"/>): it must count, name the leased right, and that right be active. A row that would make a history
/// unreadable is Refused <c>ip_renewal.history_unreadable</c>; a sound row that names another right than the one leased (it changed between the
/// two reads) is Unavailable <c>ip_renewal.changed</c>, and the retry takes that right's lease; no row, a person's row or an inactive right is
/// Refused <c>ip_renewal.not_found</c>. The right's other rows are not read: a decision on a sound row stands whatever they are; (3) closure: the Decision Record at the id RECOMPUTED by
/// <see cref="IpRenewalDecisionKey"/>; outcome: the engine's confirmation of the Task; (4)-(6) <see cref="IpRenewalDecisionRules.Decide"/>;
/// (7) one transaction, the row update conditional on the version read in (2) (a mismatch is Unavailable <c>ip_renewal.changed</c>).</para>
/// <para><b>Will lapse (owner 2026-12-19).</b> An ABANDON also moves the right to the "Will lapse" stage in the same transaction and records
/// the stage it left. No "Will lapse" stage is seeded yet, and no column holds the stage before, so the move is the seam
/// <see cref="WillLapseStageMove"/>, which adds nothing until task 064f seeds the stage (TODO 064f).</para>
/// <para><b>Changeable decisions (owner D-21a; task 064g-1).</b> A person's decision changes between Pay, Hold and Abandon in any direction
/// until the outcome is Paid or the right has lapsed (<see cref="IpRenewalDecisionRules.IsDecisionClosed"/>); a move away from Abandon also
/// closes once the lapse date has passed. Each change has its own record at a strictly later decided-on
/// (<see cref="IpRenewalDecisionKey.NextDecidedOn"/>), which the closure entry requires the record to carry. No stage moves in 064g-1: the
/// Will-lapse move and its restore land together in 064g-2 (with 064f), so neither exists without the other. The caller's Write on the RIGHT
/// for a move away from Abandon is checked once, by rules task 410's route; W5 keeps no principal.</para>
/// <para><b>A payment under way</b> (<see cref="IpRenewalDecisionRules.IsPaymentUnderWay"/>). A Hold and an Abandon of the closure entry are Refused
/// <c>ip_renewal.payment_under_way</c>; a Pay names the person and leaves the pipeline as it is. A period that is not open any more is <c>decision_closed</c>
/// first. An empty pipeline counts as under way and is logged (<see cref="IpRenewalDecisionRules.PaymentStepMissingCode"/>).</para>
/// <para><b>A payment on a lapsed period</b> (rules-engine task 405d): the outcome entry, and only it, takes a Paid outcome on an open row whose pipeline is
/// Lapsed when the right's latest reinstatement is trusted, the period is at or below its skip limit (<see cref="IpReinstatementReader"/>, W3's own reader)
/// and the right is not closed as lapsed now. All of it is read under the lease. A reinstatement that is not trusted is Refused
/// <c>ip_renewal.reinstatement_not_trusted</c>, one that could not be read Unavailable <c>ip_renewal.reinstatement_unavailable</c>. The right's next renewal
/// date and its other periods stay as they are.</para>
/// <para><b>Closed by hand</b> (<see cref="JudgeByHandAsync"/>). The caller writes the Decision Record first and names it, with the row's version as the
/// person saw it. All of this is read and judged under the right's lease, in this order: (1) the row, as for every entry; (2) the record, by
/// <see cref="IpPeriodCloseRecords.CheckAsync"/>, and that its facts are this call's (<see cref="IpRenewalDecisionRules.IsThisCallsRecord"/>) and a close is
/// of this very row, not of an earlier one with the same id (<see cref="IpRenewalDecisionRules.IsOfThisRow"/>; final); (3) for a true outcome the right's
/// statements (<see cref="IpClosedByMistakeReader"/>; one that cannot be read is Unavailable, never "no statement"); an answer to a statement
/// of an earlier row is final as well, and two trusted answers that differ are a conflict; (4) the repeat check
/// (<see cref="IpRenewalDecisionRules.HoldsRecord"/>), which needs the record's own person, and for a true outcome Abandoned the row's reason; (5) a closed right takes neither; (6) the version seen; another
/// one is <c>changed</c>, and nothing is written; (7) the statement in force, and the rules. An Abandoned is refused while the series has a later period: W3
/// creates one under the same lease, so the two cannot pass each other. A Paid with a date in the future is refused
/// (<see cref="IpOfficeLocalDate.LatestToday"/>). Two people at the same moment therefore give one write, and the other gets
/// <c>changed</c> or a conflict. A version mismatch at the write is judged once more, from (1): the client can send an update again that had landed, and then the row
/// holds this record (4). A change by anybody else ends at (6).</para>
/// <para><b>A statement whose own record is not trusted</b> (<see cref="RecordOutcomeOfUntrustedStatementAsync"/>). The ordinary entry never takes it. The
/// administrator's entry takes nothing else, and uses nothing that record says: its id must be the one computed from the row as read under the lease
/// (<see cref="IpRenewalDecisionRules.UntrustedStatementProblem"/>). The record is looked for under the row's own right, and stays as it is. The outcome's own record
/// says that the statement was not trusted, and why. Everything else is judged as above.</para>
/// <para><b>A changed decision</b> (<see cref="RecordDecisionChangeAsync"/>). A person decides PAY, HOLD or ABANDON without a Task. The record does not exist yet:
/// this writer has it written, through the delegate that it was given, under the right's lease. In this order: (1) the row, as for every entry; (2) on the
/// second pass whether the row holds the change already (<see cref="IpRenewalDecisionRules.HoldsRecord"/>, and its reason); (3) a closed right, another version
/// than the one seen, a design item, no due date; (4) the right's statements, its reinstatement and its later periods
/// (<see cref="ChangeGroundOfRowAsync"/>), for every decision; (5)
/// <see cref="IpRenewalDecisionRules.DecideChange"/>; (6) the lease and the person's rights; (7) the Decision Record, read back and checked; (8) the person's
/// rights and the lease once more; (9) the row, conditional on its version. A no at (6) leaves nothing; a no at (8) leaves the record without its change. The
/// record of the first pass serves the second one. Its decided-on is the row's, also when an earlier request wrote it.</para>
/// <para><b>While a statement is in force</b> only its true outcome writes the row's decided-on: a period closed by hand refuses the other
/// entries.</para>
/// <para><b>No completion raise</b> (rules-engine R1): the closure and outcome entries raise no <c>IpRenewalCompletion</c>; the engine records
/// the completion from its own close.</para>
/// <para><b>Logs</b> carry ids and codes only; the reason is stored, never logged (ADR-015).</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: W3 (<see cref="IpRenewalPeriodWriter"/>: the engine-only columns, never
/// the decision); the generic update paths (refuse these columns, <c>IpRenewalRules</c>); <c>IpStageChange</c> (the right, not the renewal).
/// (2) Extension: W3 is pinned to the engine's period output and holds the one-open-period invariant; folding decisions in would give one
/// pinned seam two callers with different trust. (3) Cost of doing nothing: no path records a renewal decision or the due-date outcome, so
/// the engine plans from rows that never close (contract §3.6).</para>
/// <para><b>The three entries for a period closed by hand</b> (CLAUDE.md §11). (1) Existing: the closure, outcome and standing entries. (2) Extension: each is
/// pinned to another source of truth (the engine's record, a Task, the right's data); the lease, the row check and the write are shared. (3) Cost of doing
/// nothing: a second writer of the outcome columns.</para>
/// <para><b>The entry for a changed decision</b> (CLAUDE.md §11). (1) Existing: the closure entry, and the three above. (2) Extension: the closure entry needs the
/// engine's record of a closed Task, and the three write an outcome; the rules of a person's decision, the lease, the row check and the write are shared. (3) Cost
/// of doing nothing: a user cannot change the decision on a renewal period until it is paid or the right has lapsed.</para>
/// </remarks>
internal sealed partial class IpRenewalDecisionWriter
{
    internal const string RecordTable = "sprk_decisionrecord";
    internal const string RecordIdColumn = "sprk_decisionrecordid";
    internal const string RecordActionCodeColumn = "sprk_actioncode";
    internal const string RecordConfirmedByColumn = "sprk_confirmedby";
    internal const string RecordDecidedOnColumn = "sprk_decidedon";
    internal const string RecordFactSnapshotColumn = "sprk_factsnapshot";

    /// <summary>The record's lookup to an IP right: the shared regarding map's (<c>TodoRegardingBuilder.RegardingLookupsByHostTable</c>; a
    /// test pins that they agree).</summary>
    internal const string RecordRightColumn = "sprk_regardingipright";

    // The standing instruction's columns W5 reads (on sprk_ipright and sprk_ipfamily), as the application; never written here.
    internal const string InstructionColumn = "sprk_renewalinstruction";
    internal const string FromPeriodColumn = "sprk_renewalinstructionfromperiod";
    internal const string ScopeColumn = "sprk_renewalscope";
    private const string ServiceStartColumn = "sprk_renewalservicestartdate";

    /// <summary>The standing-instruction columns that are writer-only and mapping-protected on the family and the right: the three W5 reads
    /// (uac-r2 review 1, F4), and the service start date and who set the instruction and when (task 064, uac-r2). A protection list, not what
    /// W5 reads.</summary>
    internal static readonly string[] InstructionColumns =
    [
        InstructionColumn, FromPeriodColumn, ScopeColumn, "sprk_renewalservicestartdate", "sprk_renewalinstructionsetby",
        "sprk_renewalinstructionseton",
    ];
    internal const string CreatedOnColumn = "createdon";
    internal const string ParentColumn = "sprk_parentrightid";
    internal const string FamilyIdColumn = "sprk_ipfamilyid";

    /// <summary>The columns W5 judges a row by: the shared ones of the history (<see cref="IpRenewalHistorySource.Columns"/>), and its own.</summary>
    internal static readonly string[] RowColumns =
    [
        .. IpRenewalHistorySource.Columns, IpRenewalDecisionRules.DecisionColumn, IpRenewalDecisionRules.DecisionActorColumn,
        IpRenewalDecisionRules.DecidedByColumn, IpRenewalDecisionRules.DecidedOnColumn, IpRenewalDecisionRules.PaidOnColumn,
        IpRenewalPeriodWriter.DueDateColumn, IpRenewalPeriodWriter.GraceEndColumn, IpRenewalPeriodWriter.VersionColumn,
        IpRenewalDecisionRules.PipelineColumn,
        // Task 064h: read only (the office-local lapse date, W5); W3 writes it.
        IpRenewalPeriodWriter.OfficeZoneColumn,
    ];

    /// <summary>The columns a person's close, a statement "closed by mistake" and its true outcome are made from and judged by: <see cref="RowColumns"/>, and when
    /// the row was created, which Dataverse sets, and the reason of its decision.</summary>
    internal static readonly string[] PersonCloseRowColumns = [.. RowColumns, CreatedOnColumn, IpRenewalDecisionRules.DecisionReasonColumn];

    /// <summary>The closed reason of a lapsed right (<c>sprk_ipclosedreason_ref.sprk_code</c>, seeded "Lapsed (fee not paid)").</summary>
    internal const string LapsedClosedReasonCode = IpRenewalCodes.LapsedClosedReasonCode;

    private const string ClosedReasonCodeColumn = "sprk_code";
    private const string ClosedReasonIdColumn = "sprk_ipclosedreason_refid";

    /// <summary>The most records the re-send's record query reads; a full page is not judged (Open).</summary>
    internal const int StandingRecordPageSize = 20;

    private static readonly string[] RecordColumns =
    [
        .. ApplicationDecisionRecord.Columns, RecordRightColumn, RecordActionCodeColumn, RecordConfirmedByColumn, RecordDecidedOnColumn,
        RecordFactSnapshotColumn,
    ];

    private readonly IGenericEntityService _entities;
    private readonly IScheduledJobLease _lease;
    private readonly IIpRenewalTaskConfirmation _confirmation;
    private readonly Func<CancellationToken, Task<Guid>> _recordWriterIdentity;
    private readonly Func<IpRenewalDecisionRecordRequest, CancellationToken, Task> _writeStandingRecord;
    private readonly Func<IpDecisionChangeFacts, string?, ApplicationRecordIdentities, CancellationToken, Task<DecisionRecordWriteResult>> _writeDecisionChange;
    private readonly TimeProvider _time;
    private readonly IpReinstatementReader _reinstatements;
    private readonly IpClosedByMistakeReader _mistakes;
    private readonly ILogger<IpRenewalDecisionWriter> _logger;
    private readonly IReadOnlySet<Guid> _bffApplicationIds;

    /// <param name="recordWriterIdentity">The <c>systemuserid</c> of the Decision Record writer's own identity (the ontology writer,
    /// <c>DecisionRecordWriter.WriterUserIdAsync</c>): a record counts only when that identity created it.</param>
    /// <param name="writeStandingRecord">Writes a standing decision's keyed record as the Decision Record writer
    /// (<c>DecisionRecordWriter.WriteIpRenewalDecisionAsync</c>; IL-pinned to the factory in <c>IpModule</c>). Its answer is not trusted: W5 reads
    /// the record back and checks it.</param>
    /// <param name="writeDecisionChange">Writes the record of a changed decision as the Decision Record writer
    /// (<c>DecisionRecordWriter.WriteIpPeriodDecisionChangeAsync</c>; IL-pinned to the same factory). Its answer is not trusted either.</param>
    /// <param name="time">W5's clock: the decided-on time of a standing decision.</param>
    /// <param name="reinstatements">Reads the right's lasting reinstatement, for the outcome entry on a row whose pipeline is Lapsed and for a person's close;
    /// the identities a record of a period closed by hand is checked with.</param>
    /// <param name="mistakes">Reads the statements "closed by mistake", for the true outcome.</param>
    /// <param name="bffApplicationIds">The BFF's application ids from the server's configuration, for the record check's last change
    /// (<see cref="ApplicationDecisionRecord.CheckAsync"/>). Not given: a record another identity than the record writer changed last is not used
    /// (Unavailable).</param>
    public IpRenewalDecisionWriter(
        IGenericEntityService entities,
        IScheduledJobLease lease,
        IIpRenewalTaskConfirmation confirmation,
        Func<CancellationToken, Task<Guid>> recordWriterIdentity,
        Func<IpRenewalDecisionRecordRequest, CancellationToken, Task> writeStandingRecord,
        Func<IpDecisionChangeFacts, string?, ApplicationRecordIdentities, CancellationToken, Task<DecisionRecordWriteResult>> writeDecisionChange,
        TimeProvider time,
        IpReinstatementReader reinstatements,
        IpClosedByMistakeReader mistakes,
        ILogger<IpRenewalDecisionWriter> logger,
        IReadOnlySet<Guid>? bffApplicationIds = null)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _lease = lease ?? throw new ArgumentNullException(nameof(lease));
        _confirmation = confirmation ?? throw new ArgumentNullException(nameof(confirmation));
        _recordWriterIdentity = recordWriterIdentity ?? throw new ArgumentNullException(nameof(recordWriterIdentity));
        _writeStandingRecord = writeStandingRecord ?? throw new ArgumentNullException(nameof(writeStandingRecord));
        _writeDecisionChange = writeDecisionChange ?? throw new ArgumentNullException(nameof(writeDecisionChange));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _reinstatements = reinstatements ?? throw new ArgumentNullException(nameof(reinstatements));
        _mistakes = mistakes ?? throw new ArgumentNullException(nameof(mistakes));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _bffApplicationIds = bffApplicationIds ?? new HashSet<Guid>();
    }

    /// <summary>
    /// W5's closure entry: a user's decision, recorded by the engine in its keyed Decision Record. Never throws for a Dataverse fault
    /// (Unavailable); cancellation is rethrown.
    /// </summary>
    internal Task<IpRenewalWriteResult> RecordClosureDecisionAsync(IpRenewalDecisionInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input.Entry == IpRenewalDecisionEntry.Closure
            ? WriteAsync(input, mayWrite: null, ct)
            : Task.FromResult(Refused(input, IpRenewalDecisionRules.PayloadInvalidCode));
    }

    /// <summary>
    /// W5's outcome entry: the due-date Task closed Completed, confirmed by the engine. Never throws for a Dataverse fault (Unavailable);
    /// cancellation is rethrown.
    /// </summary>
    internal Task<IpRenewalWriteResult> RecordOutcomeAsync(IpRenewalDecisionInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input.Entry == IpRenewalDecisionEntry.Outcome
            ? WriteAsync(input, mayWrite: null, ct)
            : Task.FromResult(Refused(input, IpRenewalDecisionRules.PayloadInvalidCode));
    }

    /// <summary>
    /// W5's standing entry: apply the right's standing instruction to the renewal row, if its stored data decides one. Called only by W3's
    /// post-commit hand-off. Never throws for a Dataverse fault (Unavailable); cancellation is rethrown.
    /// </summary>
    internal Task<IpRenewalWriteResult> RecordStandingDecisionAsync(IpRenewalDecisionInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input.Entry == IpRenewalDecisionEntry.Standing
            ? WriteAsync(input, mayWrite: null, ct)
            : Task.FromResult(Refused(input, IpRenewalDecisionRules.PayloadInvalidCode));
    }

    /// <summary>
    /// W5's entry for a person's close of an open period, recorded in its Decision Record. Never throws for a Dataverse fault (Unavailable); cancellation is
    /// rethrown.
    /// </summary>
    /// <param name="mayWrite">Whether the person holds Write on the row now, asked before each write; no is <see cref="IpRenewalDecisionRules.WriteNotHeldCode"/>.</param>
    internal Task<IpRenewalWriteResult> RecordPersonCloseAsync(IpRenewalDecisionInput input, Func<CancellationToken, Task<bool>> mayWrite, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(mayWrite);
        return input.Entry == IpRenewalDecisionEntry.PersonClose
            ? WriteAsync(input, mayWrite, ct)
            : Task.FromResult(Refused(input, IpRenewalDecisionRules.PayloadInvalidCode));
    }

    /// <summary>
    /// W5's entry for the true outcome of a period stated as closed by mistake, recorded in its Decision Record. Never throws for a Dataverse fault
    /// (Unavailable); cancellation is rethrown.
    /// </summary>
    /// <param name="mayWrite">Whether the person holds Write on the row now, asked before each write; no is <see cref="IpRenewalDecisionRules.WriteNotHeldCode"/>.</param>
    internal Task<IpRenewalWriteResult> RecordCorrectedOutcomeAsync(IpRenewalDecisionInput input, Func<CancellationToken, Task<bool>> mayWrite, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(mayWrite);
        return input.Entry == IpRenewalDecisionEntry.Correction
            ? WriteAsync(input, mayWrite, ct)
            : Task.FromResult(Refused(input, IpRenewalDecisionRules.PayloadInvalidCode));
    }

    /// <summary>
    /// W5's entry for the same, by an IP administrator, when the statement's own Decision Record is not trusted
    /// (<see cref="IpRenewalDecisionRules.UntrustedStatementProblem"/>). Never throws for a Dataverse fault (Unavailable); cancellation is rethrown.
    /// </summary>
    /// <param name="mayWrite">Whether the person holds Write on the row now, asked before each write; no is <see cref="IpRenewalDecisionRules.WriteNotHeldCode"/>.</param>
    internal Task<IpRenewalWriteResult> RecordOutcomeOfUntrustedStatementAsync(IpRenewalDecisionInput input, Func<CancellationToken, Task<bool>> mayWrite, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(mayWrite);
        return input.Entry == IpRenewalDecisionEntry.UntrustedCorrection
            ? WriteAsync(input, mayWrite, ct)
            : Task.FromResult(Refused(input, IpRenewalDecisionRules.PayloadInvalidCode));
    }

    /// <summary>
    /// W5's entry for a person's change of the decision on a period. It writes the change's Decision Record itself, before the row. Never throws for a Dataverse
    /// fault (Unavailable); cancellation is rethrown.
    /// </summary>
    /// <param name="mayChange">Whether the person holds Write on the right and on the row now, asked before the record and again before the row; no is
    /// <see cref="IpRenewalDecisionRules.WriteNotHeldCode"/>.</param>
    internal Task<IpRenewalWriteResult> RecordDecisionChangeAsync(IpRenewalDecisionInput input, Func<CancellationToken, Task<bool>> mayChange, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(mayChange);
        return input.Entry == IpRenewalDecisionEntry.DecisionChange
            ? WriteAsync(input, mayChange, ct)
            : Task.FromResult(Refused(input, IpRenewalDecisionRules.PayloadInvalidCode));
    }

    /// <summary>
    /// How the period stands now: what the standing entry would answer as <see cref="IpRenewalWriteResult.PeriodStanding"/>, without writing (rules-engine task
    /// 405n, uac-r2 2026-12-24). The answer holds for the moment of the read and is not stored. Never throws for a Dataverse fault (unavailable); cancellation is
    /// rethrown.
    /// </summary>
    /// <remarks>
    /// The caller names the row, the right and the period it asks about, so the right's lease is taken before any read (one try; held: busy), and a row that names
    /// another right or period is <c>changed</c>, never an answer. The lease is renewed once before the answer and given back in every case. Nothing is written,
    /// no counter is sent, and the log has ids and codes only. Settled is said also while the period is stated as closed by mistake (remarks of
    /// <see cref="IpRenewalDecisionRules.IsSettled"/>).
    /// </remarks>
    internal async Task<IpRenewalStandingAnswer> ReadPeriodStandingAsync(Guid renewalId, Guid rightId, int period, CancellationToken ct)
    {
        var answer = await UnderLeaseAsync(rightId, async token =>
        {
            var me = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            var read = await JudgedRowAsync(renewalId, rightId, me, RowColumns, ct).ConfigureAwait(false);
            if (read.Problem is { } problem)
                return problem == IpRenewalDecisionRules.ChangedCode ? IpRenewalStandingAnswer.Unavailable(problem) : IpRenewalStandingAnswer.Refused(problem);
            if (read.Period != period)
                return IpRenewalStandingAnswer.Unavailable(IpRenewalDecisionRules.ChangedCode);

            var facts = await StandingFactsAsync(rightId, ct).ConfigureAwait(false);
            var derived = IpRenewalDecisionRules.StandingDecisionOf(facts, period, read.Row!.DueDate);
            var standing = await JudgedPeriodStandingAsync(read.Row, period, me, read.Right!, derived, rightId, ct).ConfigureAwait(false);
            return await LeaseStillHeldAsync(rightId, token, ct).ConfigureAwait(false)
                ? standing
                : IpRenewalStandingAnswer.Unavailable(IpRenewalDecisionRules.LeaseLostCode);
        }, (code, _) => IpRenewalStandingAnswer.Unavailable(code), ct).ConfigureAwait(false);

        _logger.LogInformation("[IP-RENEWAL-DECISION] standing read | RightId: {RightId} | RenewalId: {RenewalId} | Standing: {Standing} | Code: {Code}",
            rightId, renewalId, answer.Standing, answer.RefusedCode ?? answer.UnavailableCode);
        return answer;
    }

    private async Task<IpRenewalWriteResult> WriteAsync(IpRenewalDecisionInput input, Func<CancellationToken, Task<bool>>? mayWrite, CancellationToken ct)
    {
        // The row names its right; the lease is the right's. The row is read again, and judged, under the lease.
        IpRenewalDecisionRow? first;
        string? noRight = null;
        try
        {
            first = await RowAsync(input.RenewalId, RowColumns, ct).ConfigureAwait(false);
            if (first is { RightId: null })
                noRight = await RowProblemAsync(first, await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Unavailable(input, IpRenewalDecisionRules.UnavailableCode, ex);
        }

        if (first?.RightId is not { } rightId)
            return Refused(input, noRight ?? IpRenewalDecisionRules.NotFoundCode); // no right, so no lease to judge it under

        return await UnderLeaseAsync(
            rightId, token => WriteUnderLeaseAsync(input, mayWrite, rightId, token, ct), (code, ex) => Unavailable(input, code, ex), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// <paramref name="work"/> under the right's lease: one try to take it, and given back in every case. Held by another: busy. A fault of the lease store or of
    /// the work is unavailable; the caller's cancellation is rethrown.
    /// </summary>
    private async Task<T> UnderLeaseAsync<T>(Guid rightId, Func<string, Task<T>> work, Func<string, Exception?, T> unavailable, CancellationToken ct)
    {
        var leaseId = IpRenewalPeriodWriter.LeaseIdOf(rightId);
        ScheduledJobLeaseGrant grant;
        try
        {
            grant = await _lease.TryAcquireAsync(leaseId, occurrenceUtc: null, IpRenewalPeriodWriter.LeaseDuration, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return unavailable(IpRenewalDecisionRules.UnavailableCode, ex);
        }

        if (grant.Status != ScheduledJobLeaseStatus.Granted || grant.Token is not { } token)
            return unavailable(IpRenewalDecisionRules.BusyCode, null);

        try
        {
            return await work(token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return unavailable(IpRenewalDecisionRules.UnavailableCode, ex);
        }
        finally
        {
            try
            {
                await _lease.ReleaseAsync(leaseId, token, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("[IP-RENEWAL-DECISION] lease not released | RightId: {RightId} | Exception: {ExceptionType}", rightId, ex.GetType().Name);
            }
        }
    }

    /// <summary>
    /// Check (2), read under the lease: the row counts as history, it names the leased right, and the right is active. A problem is a code and nothing else:
    /// <c>changed</c> (a sound row of another right than the leased one), or a final one. The row says whether its right has lapsed for decisions.
    /// </summary>
    private async Task<(IpRenewalDecisionRow? Row, int Period, IpRenewalRightStatus? Right, string? Problem)> JudgedRowAsync(
        Guid renewalId, Guid rightId, Guid me, string[] columns, CancellationToken ct)
    {
        var read = await RowAsync(renewalId, columns, ct).ConfigureAwait(false);
        if (read is not null && await RowProblemAsync(read, me, ct).ConfigureAwait(false) is { } rowProblem)
            return (null, 0, null, rowProblem);
        // It changed between the reads. The retry judges it under that right's lease.
        if (read is not null && read.RightId != rightId)
            return (null, 0, null, IpRenewalDecisionRules.ChangedCode);
        if (read is null || IpRenewalHistory.CountedPeriod(read, me) is not { } period
            || await RightStatusAsync(rightId, ct).ConfigureAwait(false) is not { Active: true } right)
        {
            return (null, 0, null, IpRenewalDecisionRules.NotFoundCode);
        }

        // Task 064g (D-21a): a lapsed right closes the decision, on either signal (the row's pipeline, or the right's closed reason).
        return (read with { RightLapsed = right.LapsedForDecisions }, period, right, null);
    }

    private async Task<IpRenewalWriteResult> WriteUnderLeaseAsync(
        IpRenewalDecisionInput input, Func<CancellationToken, Task<bool>>? mayWrite, Guid rightId, string leaseToken, CancellationToken ct)
    {
        var me = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var columns = IsByHand(input.Entry) ? PersonCloseRowColumns : RowColumns;
        Guid? standingRecord = null;
        DateTime? standingRecordOn = null;
        Guid? attemptedRecord = null;
        // The change of the decision as its record states it, once the record was written. It serves the second pass too.
        IpDecisionChangeFacts? recordedChange = null;

        try
        {
            // At most StandingMaxAttempts passes (task 064g: capped), the later ones only after a version mismatch: for the standing path
            // (condition 3: changed after a retry), and for a person's entries, where our own write can have moved the version. Every pass reads
            // the row, the right, the record and the statements again.
            for (var attempt = 1; ; attempt++)
            {
                // (2) The row, re-read under the lease.
                var judged = await JudgedRowAsync(input.RenewalId, rightId, me, columns, ct).ConfigureAwait(false);
                if (judged.Problem is { } rowProblem)
                {
                    return Unapplied(standingRecord, rowProblem == IpRenewalDecisionRules.ChangedCode
                        ? Unavailable(input, rowProblem, null)
                        : Refused(input, rowProblem));
                }

                var (row, period, right) = (judged.Row!, judged.Period, judged.Right!);

                // (3) The proof: the engine's keyed record (closure), the engine's confirmation of the closed Task (outcome), or the standing
                // decision derived from the right's data and IP's own keyed record, read back (standing).
                IpRenewalDecisionVerdict verdict;
                IpRenewalStandingDerivation? derived = null;
                if (input.Entry == IpRenewalDecisionEntry.Standing)
                {
                    var facts = await StandingFactsAsync(rightId, ct).ConfigureAwait(false);
                    derived = IpRenewalDecisionRules.StandingDecisionOf(facts, period, row.DueDate);

                    // ONE instant for the record and the row (uac-r2 check of 5785d7d1fd, K), as Dataverse stores it, strictly after the row's
                    // (task 064g: each change gets its own stamp, so its own key).
                    var instant = IpRenewalDecisionKey.NextDecidedOn(_time.GetUtcNow().UtcDateTime, row.DecidedOn);
                    if (derived.Decision is { } standing)
                    {
                        verdict = IpRenewalDecisionRules.DecideStanding(row, standing, new DateTimeOffset(instant));

                        // A level this decision rests on was not found: it is neither recorded nor confirmed. A person's decision and a closed period
                        // do not rest on it.
                        if (derived.LevelUnread
                            && (verdict.Kind == IpRenewalDecisionVerdictKind.Write || IpRenewalDecisionRules.HoldsOpenStandingDecision(row)))
                        {
                            return Unapplied(standingRecord, Unavailable(input, IpRenewalDecisionRules.UnavailableCode, null));
                        }
                    }
                    else
                    {
                        if (derived.Code == IpRenewalPeriodRules.FamilyUnknownCode)
                        {
                            _logger.LogWarning("[IP-RENEWAL-DECISION] the right's family is not known | RightId: {RightId} | Code: {Code}", rightId, derived.Code);
                        }
                        else if (IpFactCodes.InstructionEnd(facts.InstructionLevels, period) is { } end)
                        {
                            _logger.LogWarning("[IP-RENEWAL-DECISION] renewal instruction | RightId: {RightId} | Code: {Code} | Source: {Source}",
                                rightId, IpFactCodes.InstructionEndedCode, IpRenewalDecisionRules.LevelKindOf(end));
                        }
                        else if (IpFactCodes.InstructionFor(facts.InstructionLevels, period) is { Code: IpFactCodes.InstructionUnknownCode } unknown)
                        {
                            _logger.LogWarning("[IP-RENEWAL-DECISION] renewal instruction | RightId: {RightId} | Code: {Code} | Source: {Source}",
                                rightId, unknown.Code, unknown.Source);
                        }

                        var stands = await JudgedPeriodStandingAsync(row, period, me, right, derived, rightId, ct).ConfigureAwait(false);
                        if (stands.UnavailableCode is { } unavailable)
                            return Unapplied(standingRecord, Unavailable(input, unavailable, null));
                        if (stands.RefusedCode is { } refused)
                            return Unapplied(standingRecord, Refused(input, refused)) with { LeavesEndedAbandon = true };

                        IpRenewalDecisionVerdict? withdrawal = IpRenewalDecisionRules.HoldsEndedStandingDecision(row, derived)
                            ? IpRenewalDecisionRules.DecideWithdrawal(
                                row, abandonStays: stands.Standing == IpRenewalPeriodStanding.Settled, new DateTimeOffset(instant))
                            : null;
                        if (withdrawal is not { Kind: IpRenewalDecisionVerdictKind.Write })
                        {
                            if (withdrawal is not null)
                            {
                                _logger.LogInformation("[IP-RENEWAL-DECISION] {Code} | RightId: {RightId} | RenewalId: {RenewalId}",
                                    withdrawal.Code, rightId, input.RenewalId);
                            }

                            var undecided = derived.Code is IpRenewalDecisionRules.ScopeOffCode or IpRenewalDecisionRules.ScopeUnknownCode
                                ? Refused(input, derived.Code)
                                : Done(IpRenewalWriteOutcome.NotDecided, input, rightId, derived.Code);
                            return Unapplied(standingRecord, undecided).WithStanding(stands.Standing!.Value, stands.DecidedOn);
                        }

                        verdict = withdrawal;
                    }

                    if (verdict.Kind == IpRenewalDecisionVerdictKind.Write)
                    {
                        // A refusal from here on leaves the row as it is: abandoned, when this would take an Abandon back.
                        var takesAbandonBack = derived.Decision is null && row.Decision == IpRenewalDecisionRules.DecisionAbandon;

                        // The record's key names the transition from the row as read (uac-r2 review 2, F1): a resume reads the same row and
                        // finds the same record; a later transition gets its own.
                        var recordId = derived.Decision is { } decided
                            ? IpRenewalDecisionKey.StandingRecordIdOf(input.RenewalId, row.Decision, row.DecidedOn, decided)
                            : IpRenewalDecisionKey.WithdrawalRecordIdOf(input.RenewalId, row.Decision, row.DecidedOn);
                        if (standingRecord is { } written && written != recordId)
                            return Unapplied(standingRecord, Unavailable(input, IpRenewalDecisionRules.ChangedCode, null));

                        // (d) The keyed record FIRST, as the Decision Record writer (condition 1). Idempotent: a resume finds it.
                        if (standingRecord is null)
                        {
                            if (derived.Decision is not null && row.DueDate is null)
                                return Refused(input, IpRenewalDecisionRules.NotFoundCode);
                            if (!await LeaseStillHeldAsync(rightId, leaseToken, ct).ConfigureAwait(false))
                                return Unavailable(input, IpRenewalDecisionRules.LeaseLostCode, null);

                            attemptedRecord = recordId;
                            Exception? fault = null;
                            try
                            {
                                await _writeStandingRecord(
                                    derived.Decision is not null
                                        ? new IpRenewalDecisionRecordRequest(
                                            input.RenewalId, rightId, period, derived.Decision, derived.Source, row.DueDate, row.GraceEnd, new DateTimeOffset(instant))
                                        {
                                            PriorDecision = row.Decision,
                                            PriorDecidedOn = row.DecidedOn,
                                        }
                                        : IpRenewalDecisionRecordRequest.Withdrawal(
                                            input.RenewalId, rightId, period, derived.EndedBy!, row.Decision, row.DecidedOn, new DateTimeOffset(instant)),
                                    ct).ConfigureAwait(false);
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                            {
                                // Not trusted either way: a create that timed out may have landed. The read-back below decides.
                                fault = ex;
                            }

                            // (e) Read back at the RECOMPUTED id and checked exactly as any record; the write's answer is never trusted. A
                            // fault here leaves a record that may exist: the catch below counts it (uac-r2 review 2, K).
                            var record = await RecordAsync(recordId, ct).ConfigureAwait(false);
                            var recordProblem = derived.Decision is not null
                                ? IpRenewalDecisionRules.StandingRecordProblem(input.RenewalId, row.Decision, row.DecidedOn, derived.Decision, record, rightId)
                                : IpRenewalDecisionRules.WithdrawalRecordProblem(input.RenewalId, row.Decision, row.DecidedOn, record, rightId);
                            if (recordProblem is { } problem)
                            {
                                return record is null && fault is not null
                                    ? Unavailable(input, IpRenewalDecisionRules.UnavailableCode, fault)
                                    : Refused(input, problem) with { LeavesEndedAbandon = takesAbandonBack };
                            }

                            // The row's decided-on is the record's (on a resume, the existing record's): 064f pairs them on it. It must be strictly
                            // after the row's (task 064g); the record was keyed on this row, so a resume of it always is.
                            if (record!.DecidedOn is not { } recordOn || !IpRenewalDecisionRules.IsAfterRow(recordOn, row))
                            {
                                return Unapplied(recordId, Refused(input, IpRenewalDecisionRules.DecisionRecordInvalidCode)) with
                                {
                                    LeavesEndedAbandon = takesAbandonBack,
                                };
                            }

                            standingRecord = recordId;
                            standingRecordOn = recordOn;
                        }

                        verdict = verdict with
                        {
                            Columns = new Dictionary<string, object?>(verdict.Columns, StringComparer.Ordinal)
                            {
                                [IpRenewalDecisionRules.DecidedOnColumn] = standingRecordOn,
                            },
                        };
                    }
                }
                else if (input.Entry == IpRenewalDecisionEntry.DecisionChange)
                {
                    var change = await JudgeChangeAsync(input, row, period, right, rightId, me, recordedChange, ct).ConfigureAwait(false);
                    if (change.Verdict is not { } judgedChange)
                        return change.Result!;
                    verdict = judgedChange;
                }
                else if (IsByHand(input.Entry))
                {
                    var byHand = await JudgeByHandAsync(input, row, period, right, rightId, me, ct).ConfigureAwait(false);
                    if (byHand.Verdict is not { } judgedByHand)
                        return byHand.Result!;
                    verdict = judgedByHand;
                }
                else
                {
                    Guid? decider = null;
                    DateTime? recordOn = null;
                    int? skippedThrough = null;
                    if (input.Entry == IpRenewalDecisionEntry.Closure)
                    {
                        // A retried closure that already landed (uac-r2 review 2, F4): AlreadyWritten before the recomputed-id check, whose key
                        // names the transition the row has since made. The record at the payload's id must still be this decision's.
                        var payloadRecord = input.DecisionRecordId is { } payloadId ? await RecordAsync(payloadId, ct).ConfigureAwait(false) : null;
                        if (IpRenewalDecisionRules.IsClosureRepeat(input, row, payloadRecord, rightId))
                            return Done(IpRenewalWriteOutcome.AlreadyWritten, input, rightId, IpRenewalDecisionRules.AlreadyWrittenCode);

                        var record = input.Decision is { } decision
                            ? await RecordAsync(IpRenewalDecisionKey.EngineRecordIdOf(input.RenewalId, row.Decision, row.DecidedOn, decision), ct)
                                .ConfigureAwait(false)
                            : null;
                        if (IpRenewalDecisionRules.RecordProblem(input, row, record, rightId) is { } problem)
                        {
                            // A genuine record keyed on the row before it moved (a race, F4): changed. For a person's decision 410 maps it to
                            // the final decision_stale (never re-keyed automatically: an earlier instruction must not override a newer one).
                            return IpRenewalDecisionRules.IsEarlierTransitionsRecord(input, row, payloadRecord, rightId)
                                ? Unavailable(input, IpRenewalDecisionRules.ChangedCode, null)
                                : Refused(input, problem);
                        }
                        decider = record!.ConfirmedBy;
                        recordOn = record.DecidedOn;
                    }
                    else
                    {
                        var answer = await _confirmation.VerifyAsync(input.TaskEventId!.Value, rightId, period, ct).ConfigureAwait(false);
                        if (answer != IpRenewalTaskConfirmationAnswer.Known)
                            return Refused(input, IpRenewalDecisionRules.TaskUnconfirmedCode);

                        // Rules-engine task 405d: a payment on a lapsed period is judged with the right's skip limit, by W3's rules for the read.
                        if (IpRenewalDecisionRules.AsksSkipLimit(row))
                        {
                            var reinstatement = await ReinstatementAsync(rightId, ct).ConfigureAwait(false);
                            if (reinstatement is IpLastingReinstatement.Unavailable)
                                return Unavailable(input, IpRenewalPeriodRules.ReinstatementUnavailableCode, null);
                            if (reinstatement is IpLastingReinstatement.NotTrusted)
                                return Refused(input, IpRenewalPeriodRules.ReinstatementNotTrustedCode);
                            skippedThrough = reinstatement.SkippedThroughPeriod;
                        }
                    }

                    // (4)-(6) The pure rules.
                    verdict = IpRenewalDecisionRules.Decide(input, row, decider, _time.GetUtcNow().UtcDateTime, skippedThrough);

                    // Task 064g (uac-r2 review 2 of 064g-1, F4; the standing path's rule): the record and the row share one instant, the
                    // record's. It must be strictly after the row's stored decided-on, else the record was made from another row state (the row
                    // moved after the engine read it): retryable, the engine re-reads. Equality with NextDecidedOn of the payload's time is NOT
                    // required: a resume with a later OccurredAt finds the record keyed on this row, still at its first stamp, and must land.
                    if (input.Entry == IpRenewalDecisionEntry.Closure && verdict.Kind == IpRenewalDecisionVerdictKind.Write)
                    {
                        if (!IpRenewalDecisionRules.IsAfterRow(recordOn, row))
                            return Unavailable(input, IpRenewalDecisionRules.ChangedCode, null);
                        verdict = verdict with
                        {
                            Columns = new Dictionary<string, object?>(verdict.Columns, StringComparer.Ordinal)
                            {
                                [IpRenewalDecisionRules.DecidedOnColumn] = recordOn,
                            },
                        };
                    }
                }

                if (verdict.PaymentStepMissing)
                {
                    _logger.LogWarning("[IP-RENEWAL-DECISION] {Code} | RightId: {RightId} | RenewalId: {RenewalId}",
                        IpRenewalDecisionRules.PaymentStepMissingCode, rightId, input.RenewalId);
                }

                // Standing entry, nothing to write: how the period stands on the row as judged. Read before any result is logged.
                var (periodStanding, standingDecidedOn) = derived is not null && verdict.Kind != IpRenewalDecisionVerdictKind.Write
                    ? await StandingOfAsync(row, me, right, derived.Decision, rightId, ct).ConfigureAwait(false)
                    : (IpRenewalPeriodStanding.Open, null);

                switch (verdict.Kind)
                {
                    // A standing instruction meeting a period that is already closed (paid by another channel, say) has nothing to decide; only
                    // after its record is written is a closed row a refusal (condition 3).
                    case IpRenewalDecisionVerdictKind.Refuse when input.Entry == IpRenewalDecisionEntry.Standing && standingRecord is null
                                                                  && verdict.Code == IpRenewalDecisionRules.DecisionClosedCode:
                        return Done(IpRenewalWriteOutcome.NotDecided, input, rightId, verdict.Code).WithStanding(periodStanding, standingDecidedOn);
                    case IpRenewalDecisionVerdictKind.Refuse:
                        return Unapplied(standingRecord, Refused(input, verdict.Code)).WithStanding(periodStanding, standingDecidedOn);
                    case IpRenewalDecisionVerdictKind.AlreadyWritten:
                        return Unapplied(standingRecord, Done(IpRenewalWriteOutcome.AlreadyWritten, input, rightId, verdict.Code))
                            .WithStanding(periodStanding, standingDecidedOn);
                    case IpRenewalDecisionVerdictKind.NothingToDecide:
                        if (verdict.Code == IpRenewalDecisionRules.StandingSkipUserDecidedCode)
                        {
                            // Task 064g: a person's current decision is never re-decided by a standing instruction. Coded and counted.
                            _logger.LogInformation("[IP-RENEWAL-DECISION] {Code} | RightId: {RightId} | RenewalId: {RenewalId}",
                                verdict.Code, rightId, input.RenewalId);
                            OntologyWriterTelemetry.RecordIpRenewalStandingSkip(verdict.Code);
                        }

                        return Unapplied(standingRecord, Done(IpRenewalWriteOutcome.NotDecided, input, rightId, verdict.Code))
                            .WithStanding(periodStanding, standingDecidedOn);
                }

                // A changed decision: its record first, and only for a person who may change the period now. The record's decided-on is the row's.
                if (input.Entry == IpRenewalDecisionEntry.DecisionChange)
                {
                    if (IpRenewalDecisionRules.ChangeFactsOf(row, rightId, period, input.Decision!, input.Person!.Value, input.Reason) is not { } facts)
                        return Refused(input, IpRenewalDecisionRules.DecisionRecordInvalidCode);
                    if (recordedChange is null)
                    {
                        if (!await LeaseStillHeldAsync(rightId, leaseToken, ct).ConfigureAwait(false))
                            return Unavailable(input, IpRenewalDecisionRules.LeaseLostCode, null);
                        if (!await mayWrite!(ct).ConfigureAwait(false))
                            return Refused(input, IpRenewalDecisionRules.WriteNotHeldCode);
                        (recordedChange, var notRecorded) = await RecordChangeAsync(input, facts, row, rightId, ct).ConfigureAwait(false);
                        if (recordedChange is null)
                            return notRecorded!;
                    }
                    else if (recordedChange.RecordId != facts.RecordId)
                    {
                        return Unavailable(input, IpRenewalDecisionRules.ChangedCode, null);
                    }

                    verdict = verdict with
                    {
                        Columns = new Dictionary<string, object?>(verdict.Columns, StringComparer.Ordinal)
                        {
                            [IpRenewalDecisionRules.DecidedOnColumn] = recordedChange.DecidedOnToWrite,
                        },
                    };
                }

                // (7) One transaction, conditional on the version read in (2). Without a version no condition can be set: nothing is written
                // blind. The lease is renewed first (uac-r2 review 2, K): one that expired or was taken is lease_lost, and nothing is written.
                if (row.RowVersion is not { Length: > 0 } version)
                    return Unapplied(standingRecord, Unavailable(input, IpRenewalDecisionRules.UnavailableCode, null));
                if (mayWrite is not null && !await mayWrite(ct).ConfigureAwait(false))
                    return Refused(input, IpRenewalDecisionRules.WriteNotHeldCode);
                if (!await LeaseStillHeldAsync(rightId, leaseToken, ct).ConfigureAwait(false))
                    return Unapplied(standingRecord, Unavailable(input, IpRenewalDecisionRules.LeaseLostCode, null));

                var target = new Entity(IpRenewalPeriodWriter.Table, input.RenewalId) { RowVersion = version };
                foreach (var (column, value) in verdict.Columns)
                    target[column] = value;

                try
                {
                    await _entities.ExecuteTransactionAsync(
                        [
                            new UpdateRequest { Target = target, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches },
                            .. verdict.WillLapse ? WillLapseStageMove(rightId) : [],
                        ], ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (DataverseConcurrencyFault.IsVersionMismatch(ex))
                {
                    if ((input.Entry == IpRenewalDecisionEntry.Standing || IsByHand(input.Entry)) && attempt < IpRenewalDecisionRules.StandingMaxAttempts)
                        continue;
                    return Unapplied(standingRecord, Unavailable(input, IpRenewalDecisionRules.ChangedCode, ex));
                }

                if (verdict.LapseDateNoZone)
                {
                    // Task 064g-1 (uac-r2): no office zone, so the lapse date did not close the decision. Counted once the write has landed
                    // (uac-r2 review 2, K: a refused or retried attempt is not counted). Visible: ids and code only.
                    _logger.LogInformation("[IP-RENEWAL-DECISION] {Code} | RightId: {RightId} | RenewalId: {RenewalId}",
                        IpRenewalDecisionRules.LapseDateNoZoneCode, rightId, input.RenewalId);
                    OntologyWriterTelemetry.RecordIpRenewalLapseDateNoZone(IpRenewalDecisionRules.LapseDateNoZoneCode);
                }

                // The state written, not the state read. The standing entry's record was read back and checked above.
                var writtenStanding = input.Entry == IpRenewalDecisionEntry.Standing
                    ? IpRenewalDecisionRules.PeriodStandingOf(
                        IpRenewalDecisionRules.AfterWrite(row, verdict.Columns), me, right, derived!.Decision, recordIntact: true)
                    : IpRenewalPeriodStanding.Open;
                return Done(IpRenewalWriteOutcome.Written, input, rightId, verdict.Code)
                    .WithStanding(writtenStanding, writtenStanding == IpRenewalPeriodStanding.StandingAbandoned ? standingRecordOn : null);
            }
        }
        catch (Exception ex) when (attemptedRecord is { } attempted && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            // Any fault after the record write was attempted: the record may exist with no row (uac-r2 review 2, K): counted.
            return Unapplied(standingRecord ?? attempted, Unavailable(input, IpRenewalDecisionRules.UnavailableCode, ex));
        }
    }

    /// <summary>Whether an entry is one of a person's own, by hand.</summary>
    private static bool IsByHand(IpRenewalDecisionEntry entry) =>
        entry is IpRenewalDecisionEntry.PersonClose or IpRenewalDecisionEntry.Correction or IpRenewalDecisionEntry.UntrustedCorrection
            or IpRenewalDecisionEntry.DecisionChange;

    /// <summary>
    /// Everything a change of the decision is judged by after the row itself, under the lease, in the order of the remarks: the verdict, or the result when there
    /// is none to give. A fault propagates (Unavailable).
    /// </summary>
    private async Task<(IpRenewalDecisionVerdict? Verdict, IpRenewalWriteResult? Result)> JudgeChangeAsync(
        IpRenewalDecisionInput input, IpRenewalDecisionRow row, int period, IpRenewalRightStatus right, Guid rightId, Guid me, IpDecisionChangeFacts? recorded,
        CancellationToken ct)
    {
        // The second pass: the version can have moved by this call's own write.
        if (recorded is not null && IpRenewalDecisionRules.HoldsRecord(row, recorded, recorded.ChangedBy) && IpRenewalDecisionRules.HoldsReason(row, input.Reason))
            return (IpRenewalDecisionVerdict.Already(), null);
        if (right.Closed)
            return (IpRenewalDecisionVerdict.Refuse(IpRenewalDecisionRules.NotFoundCode), null);
        if (!string.Equals(input.SeenVersion, row.RowVersion, StringComparison.Ordinal))
            return (null, Unavailable(input, IpRenewalDecisionRules.ChangedCode, null));
        if (row.DesignItemId is not null || row.DueDate is null)
            return (IpRenewalDecisionVerdict.Refuse(IpRenewalDecisionRules.NotFoundCode), null);

        var ground = await ChangeGroundOfRowAsync(row, period, rightId, me, ct).ConfigureAwait(false);
        if (ground.Problem is { } problem)
        {
            return problem is IpRenewalDecisionRules.StatementsUnreadableCode or IpRenewalPeriodRules.ReinstatementUnavailableCode
                ? (null, Unavailable(input, problem, null))
                : (IpRenewalDecisionVerdict.Refuse(problem), null);
        }

        return (ground.VerdictOf(input.Decision!, input.Person!.Value, input.Reason), null);
    }

    /// <summary>
    /// Has the Decision Record of <paramref name="facts"/> written, and reads it back: it must be trusted, be this call's, and be later than the row. The facts come
    /// back as the record states them, with the decided-on for the row, which an earlier request can have set. Or the result when the record cannot be used. A
    /// fault of the read propagates (Unavailable).
    /// </summary>
    private async Task<(IpDecisionChangeFacts? Recorded, IpRenewalWriteResult? Result)> RecordChangeAsync(
        IpRenewalDecisionInput input, IpDecisionChangeFacts facts, IpRenewalDecisionRow row, Guid rightId, CancellationToken ct)
    {
        Exception? fault = null;
        try
        {
            await _writeDecisionChange(facts, input.Reason, _reinstatements.NewIdentities(), ct).ConfigureAwait(false);
        }
        catch (DecisionRecordRefusedException refused) when (refused.IsOtherContent)
        {
            return (null, Refused(input, IpRenewalDecisionRules.DecisionRecordInvalidCode));
        }
        catch (DecisionRecordRefusedException refused) when (refused.Reason == DecisionRecordRefusalReason.SubjectUnfileable)
        {
            // Refused before the create, by what the right names: no record was written, and none is there.
            return (null, Refused(input, IpRenewalDecisionRules.FamilyMissingCode));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A create that timed out may have landed: the read below decides.
            fault = ex;
        }

        var stored = (await _entities.RetrieveMultipleAsync(IpPeriodCloseRecords.QueryOfRecord(facts.RecordId), ct).ConfigureAwait(false)
                      ?? throw new InvalidOperationException("The Decision Record was not answered.")).Entities.FirstOrDefault();
        if (stored is null)
        {
            return (null, fault is null
                ? Refused(input, IpRenewalDecisionRules.DecisionRecordInvalidCode)
                : Unavailable(input, IpRenewalDecisionRules.UnavailableCode, fault));
        }

        switch (await IpPeriodCloseRecords.CheckAsync(stored, rightId, _reinstatements.NewIdentities(), ct).ConfigureAwait(false))
        {
            case IpPeriodRecordTrust.Trusted(IpDecisionChangeFacts recorded, _) when recorded.RecordId == facts.RecordId
                && IpRenewalDecisionRules.IsThisCallsRecord(input, recorded) && IpRenewalDecisionRules.IsAfterRow(recorded.DecidedOnToWrite, row):
                return (recorded, null);
            case IpPeriodRecordTrust.Unavailable unavailable:
                if (unavailable.LogCode is { } logCode)
                    _logger.LogError("[IP-RENEWAL-DECISION] record not checked | RecordId: {RecordId} | Code: {Code}", facts.RecordId, logCode);
                return (null, Unavailable(input, IpRenewalDecisionRules.UnavailableCode, null));
            case var other:
                _logger.LogWarning("[IP-RENEWAL-DECISION] record not used | RecordId: {RecordId} | RenewalId: {RenewalId} | Because: {Because}",
                    facts.RecordId, input.RenewalId, (other as IpPeriodRecordTrust.NotTrusted)?.Code ?? IpRenewalDecisionRules.DecisionRecordInvalidCode);
                return (null, Refused(input, IpRenewalDecisionRules.DecisionRecordInvalidCode));
        }
    }

    /// <summary>
    /// Everything a person's close and a true outcome are judged by after the row itself, under the lease, in the order of the remarks: the verdict, or the
    /// result when there is none to give. A fault propagates (Unavailable).
    /// </summary>
    private async Task<(IpRenewalDecisionVerdict? Verdict, IpRenewalWriteResult? Result)> JudgeByHandAsync(
        IpRenewalDecisionInput input, IpRenewalDecisionRow row, int period, IpRenewalRightStatus right, Guid rightId, Guid me, CancellationToken ct)
    {
        (IpRenewalDecisionVerdict?, IpRenewalWriteResult?) No(string code) => (IpRenewalDecisionVerdict.Refuse(code), null);
        (IpRenewalDecisionVerdict?, IpRenewalWriteResult?) Retry(string code) => (null, Unavailable(input, code, null));

        var recordId = input.DecisionRecordId!.Value;
        var stored = (await _entities.RetrieveMultipleAsync(IpPeriodCloseRecords.QueryOfRecord(recordId), ct).ConfigureAwait(false)
                      ?? throw new InvalidOperationException("The Decision Record was not answered.")).Entities.FirstOrDefault();
        if (stored is null)
            return No(IpRenewalDecisionRules.DecisionRecordInvalidCode);
        switch (await IpPeriodCloseRecords.CheckAsync(stored, rightId, _reinstatements.NewIdentities(), ct).ConfigureAwait(false))
        {
            case IpPeriodRecordTrust.Trusted(var facts, var person) when IpRenewalDecisionRules.IsThisCallsRecord(input, facts):
                return await JudgeRecordedAsync(facts, person).ConfigureAwait(false);
            case IpPeriodRecordTrust.Unavailable unavailable:
                if (unavailable.LogCode is { } logCode)
                    _logger.LogError("[IP-RENEWAL-DECISION] record not checked | RecordId: {RecordId} | Code: {Code}", recordId, logCode);
                return Retry(IpRenewalDecisionRules.UnavailableCode);
            case var other:
                _logger.LogWarning("[IP-RENEWAL-DECISION] record not used | RecordId: {RecordId} | RenewalId: {RenewalId} | Because: {Because}",
                    recordId, input.RenewalId, (other as IpPeriodRecordTrust.NotTrusted)?.Code ?? IpRenewalDecisionRules.DecisionRecordInvalidCode);
                return No(IpRenewalDecisionRules.DecisionRecordInvalidCode);
        }

        async Task<(IpRenewalDecisionVerdict?, IpRenewalWriteResult?)> JudgeRecordedAsync(IpPeriodRecordFacts facts, Guid person)
        {
            // Before the repeat check: what an earlier row was written with is never "already written" on this one.
            if (facts is IpPeriodCloseFacts close && !IpRenewalDecisionRules.IsOfThisRow(close.RowCreatedOn, row))
                return No(IpRenewalDecisionRules.RecordOfEarlierRowCode);
            var statements = facts is IpTrueOutcomeFacts ? await _mistakes.ReadAsync([rightId], ct).ConfigureAwait(false) : null;
            if (statements?.OfEarlierRows.Contains(input.StatementId!.Value) == true)
                return No(IpRenewalDecisionRules.RecordOfEarlierRowCode);
            if (statements?.Clashes.Any(c => c.StatementId == input.StatementId) == true)
                return No(IpRenewalDecisionRules.StatementAnswersDifferCode);
            if (IpRenewalDecisionRules.HoldsRecord(row, facts, person))
            {
                // One person's two answers Abandoned of the same second: the row holds one reason, and the other answer must not hear that it was written.
                return facts is IpTrueOutcomeFacts { TrueOutcome: IpRenewalDecisionKey.OutcomeAbandoned } && !IpRenewalDecisionRules.HoldsReason(row, input.Reason)
                    ? No(IpRenewalDecisionRules.StatementAnswersDifferCode)
                    : (IpRenewalDecisionVerdict.Already(), null);
            }

            // A closed right can still have an active row: neither entry changes its periods.
            if (right.Closed)
                return No(IpRenewalDecisionRules.NotFoundCode);
            if (!string.Equals(input.SeenVersion, row.RowVersion, StringComparison.Ordinal))
                return Retry(IpRenewalDecisionRules.ChangedCode);

            int? skippedThrough = null;
            if (statements is not null)
            {
                var statementProblem = input.Entry == IpRenewalDecisionEntry.UntrustedCorrection
                    ? IpRenewalDecisionRules.UntrustedStatementProblem(statements, (IpTrueOutcomeFacts)facts, row, period)
                    : IpRenewalDecisionRules.StatementProblem(statements, input.StatementId, row);
                if (statementProblem is not null)
                    return statementProblem == IpRenewalDecisionRules.ChangedCode ? Retry(statementProblem) : No(statementProblem);
                if (input.Outcome == IpRenewalDecisionKey.OutcomeAbandoned)
                {
                    (var later, skippedThrough) = await LaterPeriodProblemAsync(row, period, rightId, me, ct).ConfigureAwait(false);
                    if (later is not null)
                        return later == IpRenewalPeriodRules.ReinstatementUnavailableCode ? Retry(later) : No(later);
                }
            }
            else
            {
                var reinstatement = await ReinstatementAsync(rightId, ct).ConfigureAwait(false);
                if (reinstatement is IpLastingReinstatement.Unavailable)
                    return Retry(IpRenewalPeriodRules.ReinstatementUnavailableCode);
                if (reinstatement is IpLastingReinstatement.NotTrusted)
                    return No(IpRenewalPeriodRules.ReinstatementNotTrustedCode);
                skippedThrough = reinstatement.SkippedThroughPeriod;
            }

            var verdict = IpRenewalDecisionRules.Decide(input, row, person, _time.GetUtcNow().UtcDateTime, skippedThrough, facts);
            return verdict is { Kind: IpRenewalDecisionVerdictKind.Refuse, Code: IpRenewalDecisionRules.ChangedCode } ? Retry(verdict.Code) : (verdict, null);
        }
    }

    /// <summary>Why the row cannot become Abandoned: its series has a later period, or the right's rows cannot be judged. Null when neither holds; the skip limit
    /// of the right's reinstatements comes with it. Read under the lease that every create of a period takes.</summary>
    private async Task<(string? Problem, int? SkippedThroughPeriod)> LaterPeriodProblemAsync(IpRenewalDecisionRow row, int period, Guid rightId, Guid me, CancellationToken ct) =>
        await LaterPeriodProblemAsync(row, period, rightId, me, await ReinstatementAsync(rightId, ct).ConfigureAwait(false), ct).ConfigureAwait(false);

    private async Task<(string? Problem, int? SkippedThroughPeriod)> LaterPeriodProblemAsync(
        IpRenewalDecisionRow row, int period, Guid rightId, Guid me, IpLastingReinstatement reinstatement, CancellationToken ct)
    {
        if (reinstatement is IpLastingReinstatement.Unavailable)
            return (IpRenewalPeriodRules.ReinstatementUnavailableCode, null);
        var rows = (await IpRenewalHistorySource.ReadRowsAsync(_entities, [rightId], RowColumns, ct).ConfigureAwait(false)).Select(RowOf).ToList();
        var creators = await IpRenewalHistorySource.CreatorKindsAsync(_entities, rows, me, _logger, ct).ConfigureAwait(false);
        switch (IpRenewalHistory.Judge(rows, rightId, me, creators, reinstatement.SkippedThroughPeriod))
        {
            case IpRenewalJudgedHistory<IpRenewalDecisionRow>.Readable history:
                return (IpRenewalDecisionRules.HasLaterPeriod(history.Series(row.DesignItemId), row.Id, period) ? IpRenewalDecisionRules.LaterPeriodExistsCode : null,
                    reinstatement.SkippedThroughPeriod);
            case var unreadable:
                IpRenewalHistorySource.LogUnreadable(_logger, rightId, (IpRenewalJudgedHistory<IpRenewalDecisionRow>.Unreadable)unreadable);
                return (IpRenewalPeriodRules.HistoryUnreadableCode, null);
        }
    }

    /// <summary>The right's lasting reinstatement, read under the lease; one that is not used is logged.</summary>
    private async Task<IpLastingReinstatement> ReinstatementAsync(Guid rightId, CancellationToken ct)
    {
        var reinstatement = (await _reinstatements.ReadAsync([rightId], _reinstatements.NewIdentities(), IpReinstatementReader.EveryRecord, ct).ConfigureAwait(false))[rightId];
        IpReinstatementReader.LogNotUsed(_logger, rightId, reinstatement);
        return reinstatement;
    }

    /// <summary>
    /// The period's standing on the row as judged, when nothing is written: THE one judgement of the standing entry and of
    /// <see cref="ReadPeriodStandingAsync"/>. While the right's family is not known it is unavailable, whatever the row holds. A standing Abandon whose look-up ends is Settled when it stays (<see cref="IpRenewalDecisionRules.AbandonStays"/>);
    /// one that does not stay is Open, and the standing entry takes it back. When that cannot be told, because the row has no date or the series cannot be
    /// judged, the answer is a refusal, never Settled and never Open; what cannot be read now is unavailable. Every other row is classified as it stands.
    /// </summary>
    private async Task<IpRenewalStandingAnswer> JudgedPeriodStandingAsync(
        IpRenewalDecisionRow row, int period, Guid me, IpRenewalRightStatus right, IpRenewalStandingDerivation derived, Guid rightId, CancellationToken ct)
    {
        if (derived.Code == IpRenewalPeriodRules.FamilyUnknownCode)
            return IpRenewalStandingAnswer.Unavailable(derived.Code);
        var ended = IpRenewalDecisionRules.HoldsEndedStandingDecision(row, derived);
        if (derived.LevelUnread && IpRenewalDecisionRules.HoldsOpenStandingDecision(row))
            return IpRenewalStandingAnswer.Unavailable(IpRenewalDecisionRules.UnavailableCode);
        if (!ended || row.Decision != IpRenewalDecisionRules.DecisionAbandon)
        {
            var (standing, decidedOn) = await StandingOfAsync(row, me, right, derived.Decision, rightId, ct).ConfigureAwait(false);
            return IpRenewalStandingAnswer.Of(standing, decidedOn);
        }

        if (IpRenewalDecisionRules.LapseDateMissing(row))
            return IpRenewalStandingAnswer.Refused(IpRenewalDecisionRules.LapseDateMissingCode);
        var reinstatement = await ReinstatementAsync(rightId, ct).ConfigureAwait(false);
        if (reinstatement is IpLastingReinstatement.NotTrusted)
            return IpRenewalStandingAnswer.Refused(IpRenewalPeriodRules.ReinstatementNotTrustedCode);
        var (problem, skippedThrough) = await LaterPeriodProblemAsync(row, period, rightId, me, reinstatement, ct).ConfigureAwait(false);
        return problem switch
        {
            null or IpRenewalDecisionRules.LaterPeriodExistsCode => IpRenewalStandingAnswer.Of(
                IpRenewalDecisionRules.AbandonStays(row, _time.GetUtcNow().UtcDateTime, hasLaterPeriod: problem is not null, skippedThrough)
                    ? IpRenewalPeriodStanding.Settled
                    : IpRenewalPeriodStanding.Open),
            IpRenewalPeriodRules.ReinstatementUnavailableCode => IpRenewalStandingAnswer.Unavailable(problem),
            _ => IpRenewalStandingAnswer.Refused(problem),
        };
    }

    /// <summary>
    /// The classification of the row as judged (<see cref="IpRenewalDecisionRules.PeriodStandingOf"/>). The record is read only where it can change the answer (a
    /// standing do-not-renew the row already holds), and then gives the moment of the decision too.
    /// </summary>
    private async Task<(IpRenewalPeriodStanding Standing, DateTime? DecidedOn)> StandingOfAsync(
        IpRenewalDecisionRow row, Guid me, IpRenewalRightStatus right, string? standingDecision, Guid rightId, CancellationToken ct)
    {
        var ifIntact = IpRenewalDecisionRules.PeriodStandingOf(row, me, right, standingDecision, recordIntact: true);
        if (ifIntact != IpRenewalPeriodStanding.StandingAbandoned)
            return (ifIntact, null);
        return await StandingAbandonDecidedOnAsync(row, rightId, ct).ConfigureAwait(false) is { } decidedOn
            ? (ifIntact, decidedOn)
            : (IpRenewalPeriodStanding.Open, null);
    }

    /// <summary>
    /// The decided-on of the ONE intact standing do-not-renew record that pairs with the row's current decision. The record table has no renewal column
    /// (the renewal is in the fact snapshot), so the query is by the right, the action code, the decided-on and the record writer as creator,
    /// and each row is matched to the renewal in code (<see cref="IpRenewalDecisionRules.IsStandingAbandonRecordOf"/>) and then checked: who wrote a row
    /// that is not about this decision is never asked, so such a row cannot make the answer unavailable. None, several, or a full page is null. A fault
    /// propagates (Unavailable).
    /// </summary>
    private async Task<DateTime?> StandingAbandonDecidedOnAsync(IpRenewalDecisionRow row, Guid rightId, CancellationToken ct)
    {
        if (row.DecidedOn is not { } decidedOn)
            return null;

        var writer = await _recordWriterIdentity(ct).ConfigureAwait(false);
        var query = new QueryExpression(RecordTable) { ColumnSet = new ColumnSet(RecordColumns), TopCount = StandingRecordPageSize };
        query.Criteria.AddCondition(RecordRightColumn, ConditionOperator.Equal, rightId);
        query.Criteria.AddCondition(RecordActionCodeColumn, ConditionOperator.Equal,
            IpRenewalDecisionKey.StandingActionCodeOf(IpRenewalDecisionKey.DoNotRenew));
        query.Criteria.AddCondition(RecordDecidedOnColumn, ConditionOperator.Equal, IpRenewalDecisionKey.ToStoredSecond(decidedOn));
        // Narrows the search only, so other rows do not fill the page: who wrote a record is decided by the shared check on each row.
        query.Criteria.AddCondition(IpRenewalPeriodWriter.CreatedByColumn, ConditionOperator.Equal, writer);
        var found = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities;
        if (found is null || found.Count >= StandingRecordPageSize)
            return null;

        var matching = new List<IpRenewalDecisionRecordFacts>();
        foreach (var record in found)
        {
            if (IpRenewalDecisionRules.IsStandingAbandonRecordOf(row, RecordFactsOf(record, writtenByTheApplication: true), rightId)
                && await RecordFactsOfAsync(record, ct).ConfigureAwait(false) is var facts
                && IpRenewalDecisionRules.IsStandingAbandonRecordOf(row, facts, rightId))
                matching.Add(facts);
        }

        return matching is [var only] ? only.DecidedOn : null;
    }

    /// <summary>Renews the right's lease before a write (uac-r2 review 2 of 064a, K): false when this holder no longer has it. A store
    /// fault propagates (Unavailable, as any fault).</summary>
    private Task<bool> LeaseStillHeldAsync(Guid rightId, string token, CancellationToken ct) =>
        _lease.RenewAsync(IpRenewalPeriodWriter.LeaseIdOf(rightId), token, IpRenewalPeriodWriter.LeaseDuration, ct);

    /// <summary>
    /// Condition 3: when the standing path wrote (or found) its record and the row was not written, a coded, counted Warning naming the record
    /// and the renewal; the result is returned unchanged. Nothing when no record was written in this call.
    /// </summary>
    private IpRenewalWriteResult Unapplied(Guid? standingRecord, IpRenewalWriteResult result)
    {
        if (standingRecord is not { } recordId)
            return result;
        _logger.LogWarning("[IP-RENEWAL-DECISION] {Code} | RecordId: {RecordId} | RenewalId: {RenewalId} | Outcome: {Outcome} | Because: {Because}",
            IpRenewalDecisionRules.StandingRecordUnappliedCode, recordId, result.RenewalId, result.Outcome, result.Code);
        OntologyWriterTelemetry.RecordIpRenewalStandingUnapplied(result.Code);
        return result;
    }

    /// <summary>The right's, its procedural parent's and its family's standing-instruction data, read as the application (condition 3). Internal
    /// since task 064h: W3 reads from it whether the family is known, and the two scope values (<see cref="IpRenewalPeriodRules.ScopeProblem"/>), so both are read
    /// in one place. A right that is not there has no facts: its family is not called unknown.</summary>
    internal async Task<IpRenewalStandingFacts> StandingFactsAsync(Guid rightId, CancellationToken ct)
    {
        var right = await OneAsync(IpRenewalPeriodWriter.RightTable, IpRenewalPeriodWriter.RightIdColumn, rightId,
            [InstructionColumn, FromPeriodColumn, ServiceStartColumn, ScopeColumn, ParentColumn, IpRenewalPeriodWriter.RightFamilyColumn], ct).ConfigureAwait(false);
        var parent = right?.GetAttributeValue<EntityReference>(ParentColumn)?.Id is { } parentId
            ? await OneAsync(IpRenewalPeriodWriter.RightTable, IpRenewalPeriodWriter.RightIdColumn, parentId,
                [InstructionColumn, FromPeriodColumn, ServiceStartColumn], ct)
                .ConfigureAwait(false)
            : null;
        var family = right?.GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.RightFamilyColumn)?.Id is { } familyId
            ? await OneAsync(IpFamilyInvariant.FamilyTable, FamilyIdColumn, familyId,
                [InstructionColumn, FromPeriodColumn, ServiceStartColumn, ScopeColumn], ct)
                .ConfigureAwait(false)
            : null;

        return new IpRenewalStandingFacts(
            right?.GetAttributeValue<OptionSetValue>(InstructionColumn)?.Value, right?.GetAttributeValue<int?>(FromPeriodColumn),
            right?.GetAttributeValue<OptionSetValue>(ScopeColumn)?.Value,
            parent?.GetAttributeValue<OptionSetValue>(InstructionColumn)?.Value, parent?.GetAttributeValue<int?>(FromPeriodColumn),
            family?.GetAttributeValue<OptionSetValue>(InstructionColumn)?.Value, family?.GetAttributeValue<int?>(FromPeriodColumn),
            family?.GetAttributeValue<OptionSetValue>(ScopeColumn)?.Value)
        {
            RightServiceStart = ServiceStart(right),
            ParentServiceStart = ServiceStart(parent),
            FamilyServiceStart = ServiceStart(family),
            ParentUnread = parent is null && right?.GetAttributeValue<EntityReference>(ParentColumn) is not null,
            FamilyUnread = right is not null && family is null,
            ParentId = right?.GetAttributeValue<EntityReference>(ParentColumn)?.Id,
            FamilyId = right?.GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.RightFamilyColumn)?.Id,
        };

        static DateOnly? ServiceStart(Entity? level) =>
            level?.GetAttributeValue<DateTime?>(ServiceStartColumn) is { } start ? DateOnly.FromDateTime(start) : null;
    }

    private async Task<Entity?> OneAsync(string table, string idColumn, Guid id, string[] columns, CancellationToken ct)
    {
        var query = new QueryExpression(table) { ColumnSet = new ColumnSet(columns), TopCount = 1 };
        query.Criteria.AddCondition(idColumn, ConditionOperator.Equal, id);
        return (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault();
    }

    /// <summary>
    /// SEAM (owner 2026-12-19; TODO task 064f): the requests that move the right to its IP type's "Will lapse" stage, as the application under
    /// <c>IpStageChange</c>'s rules, and record the stage it left (<c>sprk_iprenewal.sprk_stagebeforelapse</c>, a column 064f adds), in the same
    /// transaction as the abandon. No "Will lapse" stage is seeded and no stage-before column exists yet, so it adds nothing: the abandon is
    /// recorded on the renewal and the right keeps its stage. 064f seeds the stage (task 017's mechanism) and fills this in.
    /// </summary>
    internal static IReadOnlyList<OrganizationRequest> WillLapseStageMove(Guid rightId) => [];

    /// <summary>Why the row takes no decision, as a final code, by the history's per-row check (<see cref="IpRenewalHistory.KindOf"/>): a row that
    /// would make a history unreadable, or a person's. Null for a row that counts. A creator that cannot be read throws.</summary>
    private async Task<string?> RowProblemAsync(IpRenewalDecisionRow row, Guid me, CancellationToken ct)
    {
        var creators = await IpRenewalHistorySource.CreatorKindsAsync(_entities, [row], me, _logger, ct).ConfigureAwait(false);
        var kind = IpRenewalHistory.KindOf(row, me, creators);
        return kind == IpRenewalRowKind.Counts ? null
            : IpRenewalHistory.IsUnreadable(kind) ? IpRenewalPeriodRules.HistoryUnreadableCode
            : IpRenewalDecisionRules.NotFoundCode;
    }

    private async Task<IpRenewalDecisionRow?> RowAsync(Guid id, string[] columns, CancellationToken ct) =>
        await IpRenewalHistorySource.ReadRowAsync(_entities, id, columns, ct).ConfigureAwait(false) is { } row ? RowOf(row) : null;

    /// <summary>The stored row W5 judges, from a read of <see cref="RowColumns"/> or <see cref="PersonCloseRowColumns"/>.</summary>
    internal static IpRenewalDecisionRow RowOf(Entity e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return new IpRenewalDecisionRow
        {
            Id = e.Id,
            CreatedBy = e.GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.CreatedByColumn)?.Id,
            CreatedOnBehalfBy = e.GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.CreatedOnBehalfByColumn)?.Id,
            RightId = e.GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.RightColumn)?.Id,
            DesignItemId = e.GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.DesignItemColumn)?.Id,
            PeriodNumber = e.GetAttributeValue<int?>(IpRenewalPeriodWriter.PeriodColumn),
            PeriodsCovered = e.GetAttributeValue<int?>(IpRenewalPeriodWriter.PeriodsCoveredColumn),
            Outcome = e.GetAttributeValue<OptionSetValue>(IpRenewalDecisionRules.OutcomeColumn)?.Value,
            Decision = e.GetAttributeValue<OptionSetValue>(IpRenewalDecisionRules.DecisionColumn)?.Value,
            DecisionActor = e.GetAttributeValue<OptionSetValue>(IpRenewalDecisionRules.DecisionActorColumn)?.Value,
            DecidedBy = e.GetAttributeValue<EntityReference>(IpRenewalDecisionRules.DecidedByColumn)?.Id,
            DecidedOn = e.GetAttributeValue<DateTime?>(IpRenewalDecisionRules.DecidedOnColumn),
            PaidOn = e.GetAttributeValue<DateTime?>(IpRenewalDecisionRules.PaidOnColumn) is { } paid ? DateOnly.FromDateTime(paid) : null,
            DueDate = e.GetAttributeValue<DateTime?>(IpRenewalPeriodWriter.DueDateColumn) is { } due ? DateOnly.FromDateTime(due) : null,
            GraceEnd = e.GetAttributeValue<DateTime?>(IpRenewalPeriodWriter.GraceEndColumn) is { } grace ? DateOnly.FromDateTime(grace) : null,
            RowVersion = e.RowVersion,
            CreatedOn = e.GetAttributeValue<DateTime?>(CreatedOnColumn),
            DecisionReason = e.GetAttributeValue<string>(IpRenewalDecisionRules.DecisionReasonColumn),
            Pipeline = e.GetAttributeValue<OptionSetValue>(IpRenewalDecisionRules.PipelineColumn)?.Value,
            // Task 064h: the office zone W3 stored from the engine's trusted release data (null when the release had no calendar for the
            // office, or the row predates the column): then the lapse date never closes a decision, coded and counted.
            OfficeZoneId = e.GetAttributeValue<string>(IpRenewalPeriodWriter.OfficeZoneColumn),
        };
    }

    /// <summary>The right's status as the application reads it: active (statecode 0), its lifecycle, and for a Closed right its closed
    /// reason's code (null when the reason is missing or cannot be read; <see cref="IpRenewalRightStatus"/> says what each judgement makes of
    /// that). Null when there is no such right.</summary>
    private async Task<IpRenewalRightStatus?> RightStatusAsync(Guid rightId, CancellationToken ct)
    {
        var e = await OneAsync(IpRenewalPeriodWriter.RightTable, IpRenewalPeriodWriter.RightIdColumn, rightId,
            [IpRenewalPeriodWriter.RightStateColumn, IpStatusRules.LifecycleColumn, IpStatusRules.ClosedReasonColumn], ct).ConfigureAwait(false);
        if (e is null)
            return null;
        var active = e.GetAttributeValue<OptionSetValue>(IpRenewalPeriodWriter.RightStateColumn)?.Value == 0;
        var lifecycle = e.GetAttributeValue<OptionSetValue>(IpStatusRules.LifecycleColumn)?.Value;
        if (lifecycle != IpStatusRules.ClosedLifecycle)
            return new IpRenewalRightStatus(active, lifecycle, null);

        var reason = e.GetAttributeValue<EntityReference>(IpStatusRules.ClosedReasonColumn)?.Id is { } reasonId
            ? await OneAsync(IpStatusRules.ClosedReasonTable, ClosedReasonIdColumn, reasonId, [ClosedReasonCodeColumn], ct).ConfigureAwait(false)
            : null;
        return new IpRenewalRightStatus(active, lifecycle, reason?.GetAttributeValue<string>(ClosedReasonCodeColumn));
    }

    private async Task<IpRenewalDecisionRecordFacts?> RecordAsync(Guid recordId, CancellationToken ct)
    {
        var query = new QueryExpression(RecordTable) { ColumnSet = new ColumnSet(RecordColumns), TopCount = 1 };
        query.Criteria.AddCondition(RecordIdColumn, ConditionOperator.Equal, recordId);
        var e = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault();
        return e is null ? null : await RecordFactsOfAsync(e, ct).ConfigureAwait(false);
    }

    /// <summary>The record's facts, with the shared check's answer on who wrote it. When that cannot be decided now it throws, and the entry answers
    /// Unavailable: the record is neither used nor refused for good.</summary>
    private async Task<IpRenewalDecisionRecordFacts> RecordFactsOfAsync(Entity e, CancellationToken ct)
    {
        var written = await ApplicationDecisionRecord.CheckAsync(e, _entities, _recordWriterIdentity, _bffApplicationIds, ct).ConfigureAwait(false);
        if (written == ApplicationDecisionRecordAnswer.NoBffIdentity)
        {
            _logger.LogError("[IP-RENEWAL-DECISION] record not checked | RecordId: {RecordId} | Code: {Code}", e.Id, ApplicationDecisionRecord.NoBffIdentityCode);
            throw new InvalidOperationException("Who wrote the Decision Record cannot be checked now.");
        }

        if (written == ApplicationDecisionRecordAnswer.Unavailable)
            throw new InvalidOperationException("Who wrote the Decision Record cannot be checked now.");

        return RecordFactsOf(e, written == ApplicationDecisionRecordAnswer.Trusted);
    }

    /// <summary>The record's facts as read, with <paramref name="writtenByTheApplication"/> as the caller states it. Pure.</summary>
    private static IpRenewalDecisionRecordFacts RecordFactsOf(Entity e, bool writtenByTheApplication)
    {
        var (prior, priorOn) = IpRenewalDecisionRules.TransitionFactsOf(e.GetAttributeValue<string>(RecordFactSnapshotColumn));
        return new IpRenewalDecisionRecordFacts(
            e.Id,
            writtenByTheApplication,
            e.GetAttributeValue<EntityReference>(RecordRightColumn)?.Id,
            e.GetAttributeValue<string>(RecordActionCodeColumn),
            e.GetAttributeValue<EntityReference>(RecordConfirmedByColumn)?.Id)
        {
            DecidedOn = e.GetAttributeValue<DateTime?>(RecordDecidedOnColumn) is { } on ? IpRenewalDecisionKey.ToStoredSecond(on) : null,
            PriorDecisionFact = prior,
            PriorDecidedOnFact = priorOn,
        };
    }

    private IpRenewalWriteResult Done(IpRenewalWriteOutcome outcome, IpRenewalDecisionInput input, Guid rightId, string code)
    {
        _logger.LogInformation("[IP-RENEWAL-DECISION] {Outcome} | Entry: {Entry} | RightId: {RightId} | RenewalId: {RenewalId} | Code: {Code}",
            outcome, input.Entry, rightId, input.RenewalId, code);
        return new IpRenewalWriteResult(outcome, input.RenewalId, code, IpRenewalPeriodStanding.Open);
    }

    private IpRenewalWriteResult Refused(IpRenewalDecisionInput input, string code)
    {
        _logger.LogWarning("[IP-RENEWAL-DECISION] refused | Entry: {Entry} | RenewalId: {RenewalId} | Code: {Code}", input.Entry, input.RenewalId, code);
        return new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, input.RenewalId, code, IpRenewalPeriodStanding.Open);
    }

    private IpRenewalWriteResult Unavailable(IpRenewalDecisionInput input, string code, Exception? ex)
    {
        _logger.LogWarning("[IP-RENEWAL-DECISION] unavailable | Entry: {Entry} | RenewalId: {RenewalId} | Code: {Code} | Exception: {ExceptionType}",
            input.Entry, input.RenewalId, code, ex?.GetType().Name);
        return new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, input.RenewalId, code, IpRenewalPeriodStanding.Open);
    }
}
