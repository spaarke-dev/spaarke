using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Ip.Renewals;

/// <summary>What one W3 write came to.</summary>
internal enum IpRenewalWriteOutcome
{
    /// <summary>The period's row was created, and the right's next renewal date set, in one transaction.</summary>
    Written,

    /// <summary>The open period's engine-only columns (and the right's next renewal date) were overwritten with the engine's values.</summary>
    Updated,

    /// <summary>The row already holds the engine's values: nothing was written.</summary>
    AlreadyWritten,

    /// <summary>Final: nothing was written, and the caller never retries it. Logged at Warning.</summary>
    Refused,

    /// <summary>Retryable: the lease is held, the right's family is not known, the row is not in the state read before it, or a read or write faulted; or (W3, code
    /// <see cref="IpRenewalPeriodRules.StandingPendingCode"/>) the period was written but its standing decision was not yet. It never promises
    /// that nothing was written: a write whose answer was lost may be stored. Logged at Warning; the engine retries, and the re-send judges the
    /// row as it stands and finishes what is left.</summary>
    Unavailable,

    /// <summary>W5's standing path only: the right's stored data decides nothing for the period (no standing instruction, ASK, paid by another
    /// channel, below the from-period, Monitor only), or a user's decision stands. Nothing was written; not an error.</summary>
    NotDecided,
}

/// <summary>
/// Whether the renewal period stands abandoned now, under the client's do-not-renew instruction, read at this write
/// (<c>projects/spaarke-rules-engine-r1/notes/renewal-period-standing.md</c>, uac-r2 2026-12-22). The rules engine decides the period's Tasks from it.
/// </summary>
internal enum IpRenewalPeriodStanding
{
    /// <summary>Not confirmed abandoned, and the answer whenever in doubt: the period keeps its ordinary open Tasks.</summary>
    Open,

    /// <summary>Confirmed: the period stands Abandoned now under W5's own intact standing record.</summary>
    StandingAbandoned,

    /// <summary>The period is finished another way (a person's own Abandon, paid, not payable, cancelled, lapsed), or it stands abandoned under an earlier
    /// standing instruction whose look-up now ends and can no longer be opened again: no Task is created for it.</summary>
    Settled,
}

/// <summary>
/// The outcome, the period's row id, a stable code (ids and codes only, ADR-015) and how the period stands. <paramref name="PeriodStanding"/> is
/// required: every construction states it, never a default. W5's standing entry computes it under the right's lease
/// (<see cref="IpRenewalDecisionRules.PeriodStandingOf"/>) and W3 passes it through; W3 itself states <see cref="IpRenewalPeriodStanding.Settled"/>
/// for a re-sent period that lapsed before a reinstatement and is still open; W5's other entries and every other answer of either writer state
/// <see cref="IpRenewalPeriodStanding.Open"/>.
/// <para><paramref name="DecidedOn"/>: when the standing decision not to renew was made, from the decision's own keyed record, in UTC at the stored second. It is set
/// exactly with <see cref="IpRenewalPeriodStanding.StandingAbandoned"/>; no result can be built otherwise (<see cref="IpRenewalDecisionRules.StandingDecidedOn"/>),
/// and the two change only together (<see cref="WithStanding"/>). It is never logged.</para>
/// </summary>
internal sealed record IpRenewalWriteResult(
    IpRenewalWriteOutcome Outcome, Guid RenewalId, string Code, IpRenewalPeriodStanding PeriodStanding, DateTime? DecidedOn = null)
{
    // Both without a setter, so that no "with" can part them.
    public IpRenewalPeriodStanding PeriodStanding { get; } = PeriodStanding;

    public DateTime? DecidedOn { get; } = IpRenewalDecisionRules.StandingDecidedOn(PeriodStanding, DecidedOn);

    /// <summary>This result with how the period stands, and the moment that belongs to it.</summary>
    internal IpRenewalWriteResult WithStanding(IpRenewalPeriodStanding standing, DateTime? decidedOn) =>
        new(Outcome, RenewalId, Code, standing, decidedOn) { LeavesEndedAbandon = LeavesEndedAbandon };

    /// <summary>
    /// Set on a refusal of W5's standing entry only: the row stays abandoned under an earlier standing instruction whose look-up now ends (fact contract
    /// 1.13.0), and it could be neither taken back nor called settled. W3 then gives the refusal as its own answer, whatever it wrote or found itself: "Open"
    /// beside such a row would be wrong. W3's own answers never carry it.
    /// </summary>
    public bool LeavesEndedAbandon { get; init; }
}

/// <summary>
/// The state of one renewal period's row when a caller read it: the computed row id, with the row's version or "no row". W3 writes only while
/// the row is still in it (<see cref="IpRenewalPeriodWriter.WriteAsync"/>). A caller reads it just before each write and never keeps it.
/// </summary>
/// <remarks>
/// A class, not a record (no copy constructor), with one private constructor: <see cref="ReadAsync"/> is the only way to have one
/// (<c>IpRenewalPeriodWriterCallerGuardTests</c>). The version is never exposed, only compared (<see cref="IsStill"/>).
/// </remarks>
internal sealed class IpRenewalExpectedRow
{
    /// <summary>The row's version; null: there was no row.</summary>
    private readonly string? _version;

    private IpRenewalExpectedRow(Guid rowId, string? version)
    {
        RowId = rowId;
        _version = version;
    }

    /// <summary>The id of the period's row (<see cref="IpRenewalRowId.RowIdOf"/>), whether or not the row exists.</summary>
    public Guid RowId { get; }

    /// <summary>One read, as the application, of the row at the period's id. Throws when the read fails, and for a row that comes back without a
    /// version, which could not be compared.</summary>
    internal static async Task<IpRenewalExpectedRow> ReadAsync(
        IGenericEntityService entities, Guid rightId, Guid? designItemId, int periodNumber, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        var id = IpRenewalRowId.RowIdOf(rightId, designItemId, periodNumber);
        var query = new QueryExpression(IpRenewalPeriodWriter.Table) { ColumnSet = new ColumnSet(IpRenewalPeriodWriter.VersionColumn), TopCount = 1 };
        query.Criteria.AddCondition(IpRenewalPeriodWriter.IdColumn, ConditionOperator.Equal, id);

        var row = (await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
        if (row is null)
            return new IpRenewalExpectedRow(id, null);
        return row.RowVersion is { Length: > 0 } version
            ? new IpRenewalExpectedRow(id, version)
            : throw new InvalidOperationException("The renewal period's row was read without a version.");
    }

    /// <summary>Whether <paramref name="row"/>, read at <see cref="RowId"/> now, is in this state: still no row, or the same version.</summary>
    internal bool IsStill(IpRenewalRow? row) =>
        row is null ? _version is null : _version is not null && string.Equals(_version, row.RowVersion, StringComparison.Ordinal);
}

/// <summary>W3's answer to "would this period's row be created now" (<see cref="IpRenewalPeriodWriter.WouldCreateAsync"/>): one of the three
/// nested answers, and a code exactly where there is one.</summary>
internal abstract record IpRenewalWouldCreate
{
    private IpRenewalWouldCreate()
    {
    }

    /// <summary>W3's checks answer Create at the time of the read. The write still decides.</summary>
    internal sealed record Yes : IpRenewalWouldCreate;

    /// <summary>W3 would refuse the period, or its row is there already; <paramref name="Code"/> is W3's own.</summary>
    internal sealed record No(string Code) : IpRenewalWouldCreate;

    /// <summary>The checks could not be read: neither a yes nor a no.</summary>
    internal sealed record Unavailable(string Code) : IpRenewalWouldCreate;
}

/// <summary>
/// spaarke-ip-module-r1 task 063 (slice 063a; contract §3.3, W3 <c>WriteIpRenewalPeriod</c>): THE writer of the rules engine's renewal period
/// output. It writes only the <c>sprk_iprenewal</c> row and <c>sprk_ipright.sprk_nextrenewaldate</c>, together, in one Dataverse transaction
/// (ADR-002, contract WP-4). The renewal's Tasks are the engine's own CreateTask intents (owner decision 2026-12-17); W3 writes none.
/// </summary>
/// <remarks>
/// <para><b>Seam.</b> Concrete and scoped, no interface, sealed. Its callers are pinned by <c>IpRenewalPeriodWriterCallerGuardTests</c>: the list
/// lands empty, and rules task 405's executor method adds itself under uac-r2 review. <c>InteractiveRulesService.CommitAsync</c> is never listed
/// (uac-r2 condition e: the in-request path stays unreachable while <c>InteractiveRulesService.RightSource</c> is unset).</para>
/// <para><b>App-only, no user identity.</b> <see cref="WriteAsync"/> takes no principal; it writes as the BFF's identity, so
/// <c>createdonbehalfby</c> stays null, no requester is named and <c>sprk_createdbyperson</c> stays null (census: a person-less writer,
/// "scheduled renewal periods: nobody asked"). It reloads the right by id as the application and refuses an unknown, inactive or non-IP right
/// with one generic code.</para>
/// <para><b>Owner.</b> <see cref="IRecordOwnershipResolver"/> over <see cref="RecordOwnershipContext.ForChild"/> of the new row (the right and
/// the family stamp), resolved at write time and never carried, so a Secure family's renewal is the Secure owners'. An answer that is not
/// Owned is refused (<see cref="IpRenewalPeriodRules.OwnerUnresolvedCode"/>). An update never touches the owner.</para>
/// <para><b>Columns.</b> Create writes <see cref="EngineColumns"/>, plus the name, the family stamp, the original due date and, for a period
/// paid by another channel, the outcome (the only W5 column W3 writes, at create only). Update writes <see cref="EngineColumns"/> only. Never
/// written: the basis facts (<c>sprk_entitysizeapplied</c>, <c>sprk_claimscount</c>, <c>sprk_classordesigncount</c>), decision, payer,
/// money, pipeline, agent confirmation, invoice and landing columns.</para>
/// <para><b>Family stamp.</b> The row is created with the stamp of the right as judged. After the commit, outside the lease and before the standing
/// hand-off, <see cref="RestampAfterCreateAsync"/> runs the restamper's after-write step for the new row (the step every BFF create path runs), so a
/// right re-filed during the create leaves the row on its current family. It writes the stamp column only, and never changes the result.</para>
/// <para><b>Office zone (task 064h).</b> <c>sprk_officetimezone</c> is an engine-only column: the zone the rules engine resolved from trusted release
/// data, written on create and on an update of an OPEN row, as <see cref="IpRenewalPeriodRules.OfficeZoneAfter"/> judges it: none sent keeps the
/// stored one; an undecided row takes another; a decided row takes one only where it has no confirmed zone. An open row that matches in
/// everything but the zone is Updated with that column alone; a closed row is history and is never rewritten for a zone. W5 reads it
/// (<c>IpRenewalDecisionRow.OfficeZoneId</c>).</para>
/// <para><b>Family not known.</b> Asked before the scope, whatever the right itself holds: a right that names no family, or one whose row is not found, is
/// <see cref="IpRenewalWriteOutcome.Unavailable"/> (<see cref="IpRenewalPeriodRules.FamilyUnknownCode"/>). Nothing is written, on every path: no new period, no
/// change of one that is there, no next renewal date, and no standing hand-off.</para>
/// <para><b>Provider scope (task 064h).</b> Under the lease, after the right is reloaded, a resolved provider scope of Off (the right's own, else its
/// family's, else Engine-managed: <see cref="IpFactCodes.ResolveRenewalScope"/>, read through W5's <see cref="IpRenewalDecisionWriter.StandingFactsAsync"/>)
/// is refused, final, <see cref="IpRenewalPeriodRules.ScopeOffCode"/>, and a value this code does not know is, with
/// <see cref="IpRenewalPeriodRules.ScopeUnknownCode"/>: nothing is written, on every path. Engine-managed and Monitor only write.</para>
/// <para><b>Closed right (task 064h).</b> A right whose lifecycle is Closed (<c>sprk_lifecycle</c>, <see cref="IpStatusRules.ClosedLifecycle"/>) takes no
/// period: refused, final, <see cref="IpRenewalPeriodRules.RightClosedCode"/>, on every path (a new period, an update, a re-send). The
/// judgement is on the lifecycle only; an inactive right is still <see cref="IpRenewalPeriodRules.RightUnavailableCode"/>.</para>
/// <para><b>Expected state.</b> <see cref="WriteAsync"/> takes the <see cref="IpRenewalExpectedRow"/> its caller read just before
/// (<see cref="ReadRowStateAsync"/>), and compares it with the row it reads itself under the lease, before the row is judged. A row that appeared,
/// went or moved in between is <see cref="IpRenewalWriteOutcome.Unavailable"/> (<see cref="IpRenewalPeriodRules.ChangedCode"/>), whatever the
/// judgement would have been. The caller's next delivery reads a fresh state.</para>
/// <para><b>One set of checks.</b> <see cref="JudgeAsync"/> holds every check, for the write and for <see cref="WouldCreateAsync"/>.</para>
/// <para><b>Renewal history.</b> Every judgement reads the right's rows, the one at the period's id included, in one query
/// (<see cref="IpRenewalHistorySource.ReadRowsAsync"/>) and judges them (<see cref="IpRenewalHistory.Judge{T}"/>). An unreadable history is refused,
/// final, <see cref="IpRenewalPeriodRules.HistoryUnreadableCode"/>, on every path, and nothing is written: no row, no correction of one, no next
/// renewal date.</para>
/// <para><b>Reinstatement.</b> The same judgement takes the skip limit of the right's reinstatements (<see cref="IpReinstatementReader"/>, read
/// under the same lease): the open row of a period that lapsed does not stand in the way of the next one. One that could not be read is
/// <see cref="IpRenewalWriteOutcome.Unavailable"/> (<see cref="IpRenewalPeriodRules.ReinstatementUnavailableCode"/>); one that is not trusted is refused,
/// final, <see cref="IpRenewalPeriodRules.ReinstatementNotTrustedCode"/>, on every path. Nothing is written for either.</para>
/// <para><b>Race.</b> A per-right lease (<see cref="IScheduledJobLease"/> as a keyed mutex, the task 143 / AssignedAccessCreateGrantJobHandler
/// pattern) serializes W3 per right; a held lease is <see cref="IpRenewalWriteOutcome.Unavailable"/> (<see cref="IpRenewalPeriodRules.BusyCode"/>).
/// It is renewed just before each transaction; one no longer held is <see cref="IpRenewalPeriodRules.LeaseLostCode"/>, and nothing is sent.
/// <b>Known limit:</b> between that renewal and the commit, an update is covered by the row version and a create of the same period by the row id;
/// two creates of different periods are not. A transaction that hangs for longer than <see cref="LeaseDuration"/> can leave a right with two open
/// periods. That such a right is shown to a person is a condition of the renewal switch.
/// The row id is deterministic (<see cref="IpRenewalRowId.RowIdOf"/>) and created with Create, never upserted. One attempt per call: a
/// create that collides is <see cref="IpRenewalPeriodRules.ChangedCode"/>, and the next delivery judges the row it met (a row the application did
/// not write is then refused, <see cref="IpRenewalPeriodRules.IdForeignCode"/>, never adopted).</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <c>RecordCreationService</c> (no caller-chosen id: its create is an upsert
/// by id), <c>IpCreatingActionWriter</c> (the shape copied here, for a <c>sprk_event</c>), the engine's <c>EngineEventCreator</c> (Tasks only).
/// (2) Extension: none writes a renewal period with a deterministic id under the one-open-period invariant. (3) Cost of doing nothing: the
/// engine's <c>RaiseRenewalIntent</c> has no writer, so no renewal period row and no next renewal date ever exist (FR-21).</para>
/// </remarks>
internal sealed class IpRenewalPeriodWriter
{
    // A literal: the create censuses read the table from the source text.
    internal const string Table = "sprk_iprenewal";
    internal const string IdColumn = IpRenewalRowColumns.IdColumn;
    internal const string NameColumn = "sprk_name";
    internal const string RightColumn = IpRenewalRowColumns.RightColumn;
    internal const string DesignItemColumn = IpRenewalRowColumns.DesignItemColumn;
    internal const string PeriodColumn = IpRenewalRowColumns.PeriodColumn;
    internal const string PeriodsCoveredColumn = IpRenewalRowColumns.PeriodsCoveredColumn;
    internal const string BasisDateColumn = "sprk_basisdate";
    internal const string BasisKindColumn = "sprk_basiskind";
    internal const string DueDateColumn = "sprk_duedate";
    internal const string GraceEndColumn = "sprk_graceperiodend";
    internal const string InstructionDeadlineColumn = "sprk_instructiondeadline";
    internal const string OriginalDueDateColumn = "sprk_originalduedate";
    internal const string RuleRefColumn = "sprk_engineruleref";
    internal const string RuleVersionColumn = "sprk_engineruleversion";
    internal const string OfficeZoneColumn = "sprk_officetimezone";
    internal const string OutcomeColumn = IpRenewalRowColumns.OutcomeColumn;
    internal const string FamilyStampColumn = IpFamilyInvariant.StampColumn;
    internal const string CreatedByColumn = IpRenewalRowColumns.CreatedByColumn;
    internal const string CreatedOnBehalfByColumn = IpRenewalRowColumns.CreatedOnBehalfByColumn;
    internal const string ModifiedByColumn = "modifiedby";
    internal const string ModifiedOnBehalfByColumn = "modifiedonbehalfby";
    internal const string VersionColumn = "versionnumber";

    internal const string RightTable = IpFamilyInvariant.RightTable;
    internal const string RightIdColumn = "sprk_iprightid";
    internal const string RightFamilyColumn = IpFamilyInvariant.FamilyColumn;
    internal const string RightStateColumn = "statecode";
    internal const string NextRenewalDateColumn = IpFactRows.NextRenewalDateColumn;

    /// <summary>The engine-only columns: written on create and overwritten on an update. Nothing else of the row is ever updated, except the name
    /// as <see cref="CreateOnlyColumns"/> says.</summary>
    internal static readonly IReadOnlyList<string> EngineColumns =
    [
        RightColumn, DesignItemColumn, PeriodColumn, PeriodsCoveredColumn, BasisDateColumn, BasisKindColumn, DueDateColumn, GraceEndColumn,
        InstructionDeadlineColumn, RuleRefColumn, RuleVersionColumn, OfficeZoneColumn,
    ];

    /// <summary>The columns written on create only, besides <see cref="EngineColumns"/> and the resolver's owner, with one exception: an update
    /// of an open row that changes the period number or the periods covered also writes <see cref="NameColumn"/>, in the same conditional write,
    /// when the stored name is exactly the one W3 gives for the row's old values (<see cref="IpRenewalPeriodRules.NameFollowing"/>). A name a
    /// person changed stays.</summary>
    internal static readonly IReadOnlyList<string> CreateOnlyColumns = [NameColumn, FamilyStampColumn, OriginalDueDateColumn, OutcomeColumn];

    /// <summary>With the office zone (task 064h), the engine's period values no generic write may set or map (the registry's entry, task 064,
    /// uac-r2): the due date, grace end and periods covered, and the period's identity (the right, design item and period number).</summary>
    internal static readonly IReadOnlyList<string> WriterOnlyPeriodColumns =
        [DueDateColumn, GraceEndColumn, PeriodsCoveredColumn, RightColumn, DesignItemColumn, PeriodColumn];

    /// <summary>How long the per-right lease lives (one write is a few reads and one transaction).</summary>
    internal static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(2);

    /// <summary>The columns W3 judges a row by: the shared ones of the history (<see cref="IpRenewalHistorySource.Columns"/>), and its own.</summary>
    internal static readonly string[] RowColumns =
    [
        .. IpRenewalHistorySource.Columns, ModifiedByColumn, ModifiedOnBehalfByColumn, BasisDateColumn, BasisKindColumn, DueDateColumn, GraceEndColumn, InstructionDeadlineColumn,
        RuleRefColumn, RuleVersionColumn, OfficeZoneColumn, VersionColumn,
        // Task 064g: read only, for after_abandon on the prior period's CURRENT decision; W3 never writes it.
        IpRenewalDecisionRules.DecisionColumn,
        // Read with the row version, so an update knows whether the stored name is still W3's own.
        NameColumn,
    ];

    private readonly IGenericEntityService _entities;
    private readonly IRecordOwnershipResolver _ownership;
    private readonly IScheduledJobLease _lease;
    private readonly IpRenewalDecisionWriter _decisions;
    private readonly IpReinstatementReader _reinstatements;
    private readonly CoreAncestorRestamper _restamper;
    private readonly ILogger<IpRenewalPeriodWriter> _logger;

    /// <param name="decisions">W5, for the post-commit standing hand-off (<see cref="HandOffStandingAsync"/>).</param>
    /// <param name="reinstatements">The right's lasting reinstatement, the same reader as the fact document's.</param>
    /// <param name="restamper">The one core-ancestor restamper, for the step after a create (<see cref="RestampAfterCreateAsync"/>).</param>
    public IpRenewalPeriodWriter(
        IGenericEntityService entities, IRecordOwnershipResolver ownership, IScheduledJobLease lease, IpRenewalDecisionWriter decisions,
        IpReinstatementReader reinstatements, CoreAncestorRestamper restamper, ILogger<IpRenewalPeriodWriter> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _lease = lease ?? throw new ArgumentNullException(nameof(lease));
        _decisions = decisions ?? throw new ArgumentNullException(nameof(decisions));
        _reinstatements = reinstatements ?? throw new ArgumentNullException(nameof(reinstatements));
        _restamper = restamper ?? throw new ArgumentNullException(nameof(restamper));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The per-right lease key.</summary>
    internal static string LeaseIdOf(Guid rightId) => $"ip-renewal-write:{rightId:D}";

    /// <summary>
    /// The state of the period's row now, for the <see cref="WriteAsync"/> that follows it. One read, as the application; no lease. Throws when the
    /// read fails: the caller then has no state to write with.
    /// </summary>
    internal Task<IpRenewalExpectedRow> ReadRowStateAsync(Guid rightId, Guid? designItemId, int periodNumber, CancellationToken ct) =>
        IpRenewalExpectedRow.ReadAsync(_entities, rightId, designItemId, periodNumber, ct);

    /// <summary>
    /// Whether <see cref="WriteAsync"/> would create the row of <paramref name="period"/> now, by the write's own checks
    /// (<see cref="JudgeAsync"/>). Read only: no lease, no write, no standing hand-off. A yes holds at the time of the read, and promises no owner:
    /// the owner is resolved only at the write, which refuses a period without one (<see cref="IpRenewalPeriodRules.OwnerUnresolvedCode"/>). A row
    /// that is there already is a no, with its decision's code. Never throws for a Dataverse fault: that is
    /// <see cref="IpRenewalWouldCreate.Unavailable"/>. Cancellation is rethrown.
    /// </summary>
    internal async Task<IpRenewalWouldCreate> WouldCreateAsync(IpRenewalPeriod period, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(period);
        var id = IpRenewalRowId.RowIdOf(period.RightId, period.DesignItemId, period.PeriodNumber);
        try
        {
            var judged = await JudgeAsync(period, id, expected: null, ct).ConfigureAwait(false);
            if (judged.Decision is not { } decision)
                return new IpRenewalWouldCreate.Unavailable(judged.Code);
            return decision.Kind == IpRenewalDecisionKind.Create ? new IpRenewalWouldCreate.Yes() : new IpRenewalWouldCreate.No(decision.Code);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[IP-RENEWAL] would-create not read | RightId: {RightId} | RenewalId: {RenewalId} | RunId: {RunId} | Code: {Code} | Exception: {ExceptionType}",
                period.RightId, id, period.RunId, IpRenewalPeriodRules.UnavailableCode, ex.GetType().Name);
            return new IpRenewalWouldCreate.Unavailable(IpRenewalPeriodRules.UnavailableCode);
        }
    }

    /// <summary>
    /// Writes the engine's <paramref name="period"/> (W3) if its row is still in the <paramref name="expected"/> state, then, after the commit and outside W3's lease, hands the period to W5's standing
    /// path (<see cref="HandOffStandingAsync"/>). Never throws for a Dataverse fault: a fault is <see cref="IpRenewalWriteOutcome.Unavailable"/>.
    /// Cancellation is rethrown.
    /// </summary>
    /// <param name="expected">The state <see cref="ReadRowStateAsync"/> gave for this period's row, read for this delivery.</param>
    internal async Task<IpRenewalWriteResult> WriteAsync(IpRenewalPeriod period, IpRenewalExpectedRow expected, CancellationToken ct)
    {
        var (result, owesUpdate) = await WritePeriodAsync(period, expected, ct).ConfigureAwait(false);

        // The row was created now: committed, and the lease released. Before the hand-off, so that W5 reads the row as the step leaves it.
        if (result.Outcome == IpRenewalWriteOutcome.Written)
            await RestampAfterCreateAsync(result.RenewalId).ConfigureAwait(false);

        // A period W3 itself answers as settled (it lapsed before a reinstatement) is not handed off: no standing instruction is applied to it.
        // A refusal is, only for an abandoned row that the hand-off may open again (PeriodWrite.OwesUpdateOnceOpen).
        return (result.Outcome is IpRenewalWriteOutcome.Written or IpRenewalWriteOutcome.Updated or IpRenewalWriteOutcome.AlreadyWritten
                && result.PeriodStanding != IpRenewalPeriodStanding.Settled)
               || owesUpdate
            ? await HandOffStandingAsync(period, result, owesUpdate, ct).ConfigureAwait(false)
            : result;
    }

    /// <summary>
    /// After a committed create: the after-write step of <see cref="CoreAncestorRestamper"/>, for the columns the create filed the row by. The right
    /// may have moved to another family between W3's read of it and the commit, when the row was not there to be re-stamped. It takes no token and never
    /// throws: the row is created, so W3's result stands and nothing is created again. An unfinished step is the reconciliation job's.
    /// A create whose answer was lost runs no step here: the re-send finds the row (AlreadyWritten), and the stamp reconciliation job settles its stamp.
    /// </summary>
    private async Task RestampAfterCreateAsync(Guid renewalId)
    {
        try
        {
            var restamp = await _restamper.AfterWriteAsync(Table, renewalId, [RightColumn, FamilyStampColumn], CancellationToken.None).ConfigureAwait(false);
            if (!restamp.Complete)
            {
                _logger.LogWarning("[IP-RENEWAL] created {RenewalId}, but its core-ancestor stamp did not finish (failures={Failures}); the " +
                    "reconciliation job repairs it, unless the table is held back there", renewalId, restamp.Failures.Count);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError("[IP-RENEWAL] created {RenewalId}, but its core-ancestor stamp faulted ({ExceptionType}); the reconciliation " +
                "job repairs it, unless the table is held back there", renewalId, ex.GetType().Name);
        }
    }

    /// <summary>
    /// What <see cref="WritePeriodAsync"/> came to. <paramref name="OwesUpdateOnceOpen"/>: the row is abandoned and keeps other engine values than those sent,
    /// and the right's instruction look-up ends for the period (fact contract 1.13.0), so the standing hand-off may take the abandonment back. The row then
    /// owes an update. It is false for every other row, whose result is final as it stands.
    /// </summary>
    private readonly record struct PeriodWrite(IpRenewalWriteResult Result, bool OwesUpdateOnceOpen)
    {
        public static implicit operator PeriodWrite(IpRenewalWriteResult result) => new(result, OwesUpdateOnceOpen: false);
    }

    /// <summary>
    /// Task 064a (uac-r2 ruling on the 064a stop point, condition 2): THE standing hand-off, after W3's own commit, for the period just
    /// written or re-sent (never for a lapsed period that a reinstatement left open). It names the renewal id and nothing else (condition 3). W3's
    /// result stands, except when the standing path is Unavailable: then W3 answers Unavailable
    /// <see cref="IpRenewalPeriodRules.StandingPendingCode"/>, so the engine re-sends the period, this
    /// method runs again on the AlreadyWritten re-send, and W5 finds its keyed record and finishes the row (the resume trigger; a process crash
    /// in between is the same: the engine never got a result and re-sends). A standing refusal is final and stays W5's (logged there).
    /// What is taken from W5's answer otherwise is <see cref="IpRenewalWriteResult.PeriodStanding"/> (task 064), with its
    /// <see cref="IpRenewalWriteResult.DecidedOn"/>.
    /// <para>With <paramref name="owesUpdate"/> (<see cref="PeriodWrite"/>), and W5 having opened the row again
    /// (<see cref="IpRenewalDecisionRules.StandingWithdrawnCode"/>), the row still holds the earlier values: the answer is <c>standing_pending</c> as well, and
    /// the next delivery updates the open row on the ordinary path. That delivery finds no decision to take back, so it is asked for once. When W5 did not
    /// open the row, W3's refusal stands; where W5 refused too, its code says more and is the one given.</para>
    /// <para>A refusal of W5 that leaves the row abandoned although the look-up ends (<see cref="IpRenewalWriteResult.LeavesEndedAbandon"/>) is W3's answer
    /// in every case, also after a write or a re-send: something changed between the two leases.</para>
    /// </summary>
    private async Task<IpRenewalWriteResult> HandOffStandingAsync(IpRenewalPeriod period, IpRenewalWriteResult result, bool owesUpdate, CancellationToken ct)
    {
        var standing = await _decisions.RecordStandingDecisionAsync(IpRenewalDecisionInput.ForStanding(result.RenewalId), ct).ConfigureAwait(false);
        if (standing.Outcome == IpRenewalWriteOutcome.Unavailable
            || (owesUpdate && standing is { Outcome: IpRenewalWriteOutcome.Written, Code: IpRenewalDecisionRules.StandingWithdrawnCode }))
        {
            return Unavailable(period, result.RenewalId, IpRenewalPeriodRules.StandingPendingCode, null);
        }

        if (standing.LeavesEndedAbandon)
            return Refused(period, result.RenewalId, standing.Code);
        if (result.Outcome != IpRenewalWriteOutcome.Refused)
            return result.WithStanding(standing.PeriodStanding, standing.DecidedOn);
        return standing.Outcome == IpRenewalWriteOutcome.Refused ? result with { Code = standing.Code } : result;
    }

    private async Task<PeriodWrite> WritePeriodAsync(IpRenewalPeriod period, IpRenewalExpectedRow expected, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(period);
        ArgumentNullException.ThrowIfNull(expected);
        var id = IpRenewalRowId.RowIdOf(period.RightId, period.DesignItemId, period.PeriodNumber);

        // Both before the lease and before any read. The shape rule is JudgeAsync's first check too; it reads nothing.
        if (IpRenewalPeriodRules.ShapeProblem(period) is { } shape)
            return Refused(period, id, shape);
        if (expected.RowId != id)
            return Refused(period, id, IpRenewalPeriodRules.RowStateMismatchCode);

        var leaseId = LeaseIdOf(period.RightId);
        ScheduledJobLeaseGrant grant;
        try
        {
            grant = await _lease.TryAcquireAsync(leaseId, occurrenceUtc: null, LeaseDuration, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Unavailable(period, id, IpRenewalPeriodRules.UnavailableCode, ex);
        }

        if (grant.Status != ScheduledJobLeaseStatus.Granted || grant.Token is not { } token)
            return Unavailable(period, id, IpRenewalPeriodRules.BusyCode, null);

        try
        {
            return await WriteUnderLeaseAsync(period, id, expected, token, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Unavailable(period, id, IpRenewalPeriodRules.UnavailableCode, ex);
        }
        finally
        {
            try
            {
                await _lease.ReleaseAsync(leaseId, token, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // The lease expires on its own (LeaseDuration).
                _logger.LogWarning("[IP-RENEWAL] lease not released | RightId: {RightId} | Exception: {ExceptionType}", period.RightId, ex.GetType().Name);
            }
        }
    }

    private async Task<PeriodWrite> WriteUnderLeaseAsync(IpRenewalPeriod period, Guid id, IpRenewalExpectedRow expected, string leaseToken, CancellationToken ct)
    {
        // Every check, in the order it is judged. Nothing below reads the row again to decide: a row that moved is the next delivery's to judge.
        var judged = await JudgeAsync(period, id, expected, ct).ConfigureAwait(false);
        if (judged.Decision is not { } decision)
            return Unavailable(period, id, judged.Code, null);

        switch (decision.Kind)
        {
            case IpRenewalDecisionKind.Refuse:
                return new PeriodWrite(Refused(period, id, decision.Code), judged.OwesUpdateOnceOpen);
            case IpRenewalDecisionKind.AlreadyWritten:
                if (decision.ClosedReplanned)
                {
                    _logger.LogWarning("[IP-RENEWAL] closed period re-planned | RightId: {RightId} | RenewalId: {RenewalId} | RunId: {RunId} | Code: {Code}",
                        period.RightId, id, period.RunId, IpRenewalPeriodRules.ClosedPeriodReplannedCode);
                }

                // uac-r2 pass 1 F3: the row needs nothing, but a user's edit of the right's next renewal date is restored by a re-send,
                // as a single right update.
                if (IpRenewalPeriodRules.RightDateToRestore(period, judged.AtId, judged.Right!.NextRenewalDate, judged.SkippedThroughPeriod))
                {
                    if (!await LeaseStillHeldAsync(period.RightId, leaseToken, ct).ConfigureAwait(false))
                        return Unavailable(period, id, IpRenewalPeriodRules.LeaseLostCode, null);
                    await _entities.ExecuteTransactionAsync([.. RightUpdate(period)], ct).ConfigureAwait(false);
                    _logger.LogWarning("[IP-RENEWAL] engine values restored | RightId: {RightId} | RenewalId: {RenewalId} | Code: {Code}",
                        period.RightId, id, IpRenewalPeriodRules.EngineValueRestoredCode);
                    return Done(IpRenewalWriteOutcome.Updated, period, id, IpRenewalPeriodRules.UpdatedCode);
                }

                var resent = Done(IpRenewalWriteOutcome.AlreadyWritten, period, id, decision.Code);
                return new PeriodWrite(
                    decision.SkippedOpen ? resent.WithStanding(IpRenewalPeriodStanding.Settled, decidedOn: null) : resent, judged.OwesUpdateOnceOpen);
            case IpRenewalDecisionKind.Update:
                // Task 064a (uac-r2 U6): the update is conditional on the version read, so a row W5 decided in between is never
                // overwritten: a mismatch is retryable (Unavailable ip_renewal.changed), and the re-send reads and judges it again. No
                // version read means no condition can be set: nothing is written blind.
                if (judged.AtId?.RowVersion is not { Length: > 0 } version)
                    return Unavailable(period, id, IpRenewalPeriodRules.UnavailableCode, null);
                var zone = IpRenewalPeriodRules.OfficeZoneAfter(judged.AtId, period);
                var name = IpRenewalPeriodRules.NameFollowing(judged.AtId, period);
                if (!await LeaseStillHeldAsync(period.RightId, leaseToken, ct).ConfigureAwait(false))
                    return Unavailable(period, id, IpRenewalPeriodRules.LeaseLostCode, null);
                try
                {
                    await _entities.ExecuteTransactionAsync(
                        [
                            new UpdateRequest { Target = UpdateTarget(period, id, version, zone, decision.ZoneOnly, name), ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches },
                            .. RightUpdate(period),
                        ], ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (DataverseConcurrencyFault.IsVersionMismatch(ex))
                {
                    return Unavailable(period, id, IpRenewalPeriodRules.ChangedCode, ex);
                }

                if (!string.Equals(zone, judged.AtId.OfficeZoneId, StringComparison.Ordinal))
                {
                    // Both ids: checked IANA ids, never the stored text when it is not one.
                    _logger.LogInformation("[IP-RENEWAL] office zone set | RightId: {RightId} | RenewalId: {RenewalId} | RunId: {RunId} | From: {From} | To: {To}",
                        period.RightId, id, period.RunId, IpRenewalPeriodRules.OfficeZoneOf(judged.AtId.OfficeZoneId) ?? "none", zone);
                }

                // A zone-only update sends the right's next renewal date too, so a user's edit of that date is restored by it as well.
                if (decision.Restored
                    || (decision.ZoneOnly && IpRenewalPeriodRules.RightDateToRestore(
                            period, judged.AtId, judged.Right!.NextRenewalDate, judged.SkippedThroughPeriod)))
                {
                    _logger.LogWarning("[IP-RENEWAL] engine values restored | RightId: {RightId} | RenewalId: {RenewalId} | Code: {Code}",
                        period.RightId, id, IpRenewalPeriodRules.EngineValueRestoredCode);
                }

                return Done(IpRenewalWriteOutcome.Updated, period, id, decision.Code);
        }

        try
        {
            return await CreateAsync(period, id, judged.Right!.FamilyId, leaseToken, ct).ConfigureAwait(false) switch
            {
                null => Done(IpRenewalWriteOutcome.Written, period, id, decision.Code),
                IpRenewalPeriodRules.LeaseLostCode => Unavailable(period, id, IpRenewalPeriodRules.LeaseLostCode, null),
                var refusal => Refused(period, id, refusal),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A create never overwrites: an id that is taken fails the whole transaction. A row at the id now is that row, or this create's own
            // when it landed and its answer was lost; W3 can't tell which, and the next delivery judges it. With no row at the id the fault was
            // something else. Both are retryable; neither is tried again here.
            if (!await RowExistsAsync(id, ct).ConfigureAwait(false))
                throw;
            return Unavailable(period, id, IpRenewalPeriodRules.ChangedCode, ex);
        }
    }

    /// <summary>
    /// What the checks came to. <paramref name="Decision"/> is null only when they could not be judged: <paramref name="Code"/> is then the
    /// retryable code. <paramref name="Right"/> is set whenever the decision is not a refusal; <paramref name="SkippedThroughPeriod"/> is then the
    /// skip limit the decision was judged with. <paramref name="OwesUpdateOnceOpen"/>: <see cref="PeriodWrite"/>.
    /// </summary>
    private sealed record Judgement(
        IpRenewalDecision? Decision, string Code, IpRenewalRow? AtId = null, RightFacts? Right = null, int? SkippedThroughPeriod = null,
        bool OwesUpdateOnceOpen = false)
    {
        public static Judgement Refuse(string code) => new(new IpRenewalDecision(IpRenewalDecisionKind.Refuse, code), code);

        public static Judgement Unavailable(string code) => new(null, code);
    }

    /// <summary>
    /// THE checks of W3, in order, for the write and for <see cref="WouldCreateAsync"/> alike: shape, right, its family, scope, (for the write) the state the
    /// caller read, the right's reinstatement, its renewal history, and the rest of <see cref="IpRenewalPeriodRules.Decide"/>. Reads only. A fault is thrown.
    /// </summary>
    /// <remarks>The state comes before the history: a row that moved after the caller read it is retryable, and the retry judges the row as it
    /// stands. The other order would make a final refusal of a row the caller has not seen.</remarks>
    /// <param name="expected">The state the caller read; null only from <see cref="WouldCreateAsync"/>, which compares with none.</param>
    private async Task<Judgement> JudgeAsync(IpRenewalPeriod period, Guid id, IpRenewalExpectedRow? expected, CancellationToken ct)
    {
        if (IpRenewalPeriodRules.ShapeProblem(period) is { } shape)
            return Judgement.Refuse(shape);

        var me = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);

        // No confused deputy: the right is reloaded by id, as the application.
        var right = await ActiveRightFamilyAsync(period.RightId, ct).ConfigureAwait(false);
        if (RightProblem(right) is { } rightProblem)
            return Judgement.Refuse(rightProblem);

        // Read as the application, from W5's one read. Before the scope: while the family is not known, a scope of the right's own is not judged either.
        var scopes = await _decisions.StandingFactsAsync(period.RightId, ct).ConfigureAwait(false);
        if (scopes.FamilyUnread)
            return Judgement.Unavailable(IpRenewalPeriodRules.FamilyUnknownCode);

        // Task 064h: provider scope Off or unknown (the right's own, else its family's) writes nothing: final.
        if (IpRenewalPeriodRules.ScopeProblem(scopes.RightScope, scopes.FamilyScope) is { } scopeProblem)
            return Judgement.Refuse(scopeProblem);

        // One read, so the row at the id and the right's other rows are one version of the history.
        var rows = (await IpRenewalHistorySource.ReadRowsAsync(_entities, [period.RightId], RowColumns, ct).ConfigureAwait(false)).Select(RowOf).ToList();
        var atId = rows.FirstOrDefault(r => r.Id == id);

        // A row with no version cannot be compared or updated conditionally.
        if (atId is { RowVersion: not { Length: > 0 } })
            return Judgement.Unavailable(IpRenewalPeriodRules.UnavailableCode);

        // Before the decision, whatever it would be: the caller decided from the state it read, so any other state is the caller's to read again.
        if (expected is not null && !expected.IsStill(atId))
            return Judgement.Unavailable(IpRenewalPeriodRules.ChangedCode);

        var creators = await IpRenewalHistorySource.CreatorKindsAsync(_entities, rows, me, _logger, ct).ConfigureAwait(false);

        // The skip limit of the right's reinstatements: not read now is retryable, not trusted is final.
        var reinstatement = (await _reinstatements.ReadAsync([period.RightId], _reinstatements.NewIdentities(), IpReinstatementReader.EveryRecord, ct).ConfigureAwait(false))[period.RightId];
        IpReinstatementReader.LogNotUsed(_logger, period.RightId, reinstatement);
        if (reinstatement is IpLastingReinstatement.Unavailable)
            return Judgement.Unavailable(IpRenewalPeriodRules.ReinstatementUnavailableCode);
        if (reinstatement is IpLastingReinstatement.NotTrusted)
            return Judgement.Refuse(IpRenewalPeriodRules.ReinstatementNotTrustedCode);

        var history = IpRenewalHistory.Judge(rows, period.RightId, me, creators, reinstatement.SkippedThroughPeriod);
        if (history is IpRenewalJudgedHistory<IpRenewalRow>.Unreadable unreadable)
            IpRenewalHistorySource.LogUnreadable(_logger, period.RightId, unreadable);
        IpRenewalHistorySource.LogPersonRowsWithApplication(_logger, period.RightId, history);

        var decision = IpRenewalPeriodRules.Decide(period, me, atId, history);
        return new Judgement(decision, decision.Code, atId, right, reinstatement.SkippedThroughPeriod,
            OwesUpdateOnceOpen: decision.UpdatedOnceOpen && IpFactCodes.InstructionEnd(scopes.InstructionLevels, period.PeriodNumber) is not null);
    }

    /// <summary>
    /// Creates the row and sets the right's next renewal date in one transaction. The row: every engine-only column, its name, the family stamp,
    /// the original due date, the outcome for a period paid by another channel, and the owner the resolver answers. Null when written; else, with nothing
    /// written, <see cref="IpRenewalPeriodRules.OwnerUnresolvedCode"/> or <see cref="IpRenewalPeriodRules.LeaseLostCode"/>. Built and handed to the create in this one member, so the create census sees it.
    /// </summary>
    private async Task<string?> CreateAsync(IpRenewalPeriod period, Guid id, Guid? familyId, string leaseToken, CancellationToken ct)
    {
        var row = new Entity(Table, id);
        SetEngineColumns(row, period);
        row[NameColumn] = IpRenewalPeriodRules.NameOf(period);
        row[OriginalDueDateColumn] = DateValue(period.DueDate);
        if (familyId is { } family)
            row[FamilyStampColumn] = new EntityReference(IpFamilyInvariant.FamilyTable, family);

        // Contract 1.2.0: a period before the renewal service start is recorded at once. Its completion raise is task 064's.
        if (period.PaidOtherChannel)
            row[OutcomeColumn] = new OptionSetValue((int)IpFactCodes.OutcomePaidOtherChannel);

        // The right's team, or the Secure team when the family is walled; resolved now, never carried. No requester: nobody asked.
        var owner = await _ownership.ResolveOwnerAsync(RecordOwnershipContext.ForChild(row), ct).ConfigureAwait(false);
        if (!owner.IsOwned)
            return IpRenewalPeriodRules.OwnerUnresolvedCode;
        owner.ApplyTo(row);

        // Last, after every read: the create rests on the right's other periods, which only the lease holds still.
        if (!await LeaseStillHeldAsync(period.RightId, leaseToken, ct).ConfigureAwait(false))
            return IpRenewalPeriodRules.LeaseLostCode;
        await _entities.ExecuteTransactionAsync([new CreateRequest { Target = row }, .. RightUpdate(period)], ct).ConfigureAwait(false);
        return null;
    }

    /// <summary>Renews the right's lease just before a transaction, as W5 does; false when it expired or was taken.</summary>
    private Task<bool> LeaseStillHeldAsync(Guid rightId, string token, CancellationToken ct) =>
        _lease.RenewAsync(LeaseIdOf(rightId), token, LeaseDuration, ct);

    /// <summary>The update of an open row: the engine-only columns (the office zone alone for <paramref name="zoneOnly"/>) and, when
    /// <paramref name="name"/> is given, the name that follows them (<see cref="IpRenewalPeriodRules.NameFollowing"/>); never the owner, basis
    /// facts or any other column; conditional on <paramref name="version"/>, the row version read (task 064a).</summary>
    private static Entity UpdateTarget(IpRenewalPeriod period, Guid id, string version, string? zone, bool zoneOnly, string? name)
    {
        var row = new Entity(Table, id) { RowVersion = version };
        if (!zoneOnly)
        {
            SetEngineColumns(row, period);
            if (name is not null)
                row[NameColumn] = name;
        }

        row[OfficeZoneColumn] = zone;
        return row;
    }

    private static void SetEngineColumns(Entity row, IpRenewalPeriod period)
    {
        row[RightColumn] = new EntityReference(RightTable, period.RightId);
        row[DesignItemColumn] = null;
        row[PeriodColumn] = period.PeriodNumber;
        row[PeriodsCoveredColumn] = period.PeriodsCovered;
        row[BasisDateColumn] = DateValue(period.BasisDate);
        row[BasisKindColumn] = IpRenewalPeriodRules.BasisKindOf(period.BasisDateKind) is { } kind ? new OptionSetValue((int)kind) : null;
        row[DueDateColumn] = DateValue(period.DueDate);
        row[GraceEndColumn] = period.GraceEnd is { } grace ? DateValue(grace) : null;
        row[InstructionDeadlineColumn] = period.InstructionDeadline is { } deadline ? DateValue(deadline) : null;
        row[RuleRefColumn] = period.RuleKey;
        row[RuleVersionColumn] = IpRenewalPeriodRules.RuleVersionText(period.RuleVersion);
        // Task 064h: the office zone the engine resolved; null when it has none. An update then sets what OfficeZoneAfter answers.
        row[OfficeZoneColumn] = period.OfficeZoneId;
    }

    /// <summary>
    /// The right's next renewal date, in the same transaction; nothing when the engine gives none, and nothing for a period paid by another
    /// channel (uac-r2 pass 1: its due date is in the past, before the renewal service start; task 064's completion raise moves the series on).
    /// </summary>
    private static IEnumerable<OrganizationRequest> RightUpdate(IpRenewalPeriod period)
    {
        if (period.PaidOtherChannel || period.NextRenewalDate is not { } next)
            yield break;
        yield return new UpdateRequest
        {
            Target = new Entity(RightTable, period.RightId) { [NextRenewalDateColumn] = DateValue(next) },
        };
    }

    private static DateTime DateValue(DateOnly date) => date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);

    private sealed record RightFacts(Guid? FamilyId, DateOnly? NextRenewalDate, bool Closed);

    /// <summary>Task 064h: why the right takes no period, as a final code. No such active right, or not an IP right, is
    /// <see cref="IpRenewalPeriodRules.RightUnavailableCode"/>; a right whose lifecycle is Closed is <see cref="IpRenewalPeriodRules.RightClosedCode"/>.
    /// Null when it takes one. Judged on every path, on the row as read now.</summary>
    private static string? RightProblem(RightFacts? right) =>
        right is null ? IpRenewalPeriodRules.RightUnavailableCode : right.Closed ? IpRenewalPeriodRules.RightClosedCode : null;

    private async Task<RightFacts?> ActiveRightFamilyAsync(Guid rightId, CancellationToken ct)
    {
        var query = new QueryExpression(RightTable)
        {
            ColumnSet = new ColumnSet(RightStateColumn, RightFamilyColumn, NextRenewalDateColumn, IpStatusRules.LifecycleColumn),
            TopCount = 1,
        };
        query.Criteria.AddCondition(RightIdColumn, ConditionOperator.Equal, rightId);
        var row = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault();
        if (row is null || row.GetAttributeValue<OptionSetValue>(RightStateColumn)?.Value != 0)
            return null;
        return new RightFacts(
            row.GetAttributeValue<EntityReference>(RightFamilyColumn)?.Id,
            DateOf(row, NextRenewalDateColumn),
            row.GetAttributeValue<OptionSetValue>(IpStatusRules.LifecycleColumn)?.Value == IpStatusRules.ClosedLifecycle);
    }

    /// <summary>Whether a row is at <paramref name="id"/> now. It says nothing about the history.</summary>
    private async Task<bool> RowExistsAsync(Guid id, CancellationToken ct)
    {
        var query = new QueryExpression(Table) { ColumnSet = new ColumnSet(VersionColumn), TopCount = 1 };
        query.Criteria.AddCondition(IdColumn, ConditionOperator.Equal, id);
        return (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.Count > 0;
    }

    private static IpRenewalRow RowOf(Entity e) => new()
    {
        Id = e.Id,
        CreatedBy = e.GetAttributeValue<EntityReference>(CreatedByColumn)?.Id,
        CreatedOnBehalfBy = e.GetAttributeValue<EntityReference>(CreatedOnBehalfByColumn)?.Id,
        ModifiedBy = e.GetAttributeValue<EntityReference>(ModifiedByColumn)?.Id,
        ModifiedOnBehalfBy = e.GetAttributeValue<EntityReference>(ModifiedOnBehalfByColumn)?.Id,
        RightId = e.GetAttributeValue<EntityReference>(RightColumn)?.Id,
        DesignItemId = e.GetAttributeValue<EntityReference>(DesignItemColumn)?.Id,
        PeriodNumber = e.GetAttributeValue<int?>(PeriodColumn),
        PeriodsCovered = e.GetAttributeValue<int?>(PeriodsCoveredColumn),
        Name = e.GetAttributeValue<string>(NameColumn),
        Outcome = e.GetAttributeValue<OptionSetValue>(OutcomeColumn)?.Value,
        Decision = e.GetAttributeValue<OptionSetValue>(IpRenewalDecisionRules.DecisionColumn)?.Value,
        BasisDate = DateOf(e, BasisDateColumn),
        BasisKind = e.GetAttributeValue<OptionSetValue>(BasisKindColumn)?.Value,
        DueDate = DateOf(e, DueDateColumn),
        GraceEnd = DateOf(e, GraceEndColumn),
        InstructionDeadline = DateOf(e, InstructionDeadlineColumn),
        EngineRuleRef = e.GetAttributeValue<string>(RuleRefColumn),
        EngineRuleVersion = e.GetAttributeValue<string>(RuleVersionColumn),
        OfficeZoneId = e.GetAttributeValue<string>(OfficeZoneColumn),
        RowVersion = e.RowVersion,
    };

    private static DateOnly? DateOf(Entity e, string column) =>
        e.GetAttributeValue<DateTime?>(column) is { } value ? DateOnly.FromDateTime(value) : null;

    private IpRenewalWriteResult Done(IpRenewalWriteOutcome outcome, IpRenewalPeriod period, Guid id, string code)
    {
        _logger.LogInformation("[IP-RENEWAL] {Outcome} | RightId: {RightId} | RenewalId: {RenewalId} | RunId: {RunId} | Code: {Code}",
            outcome, period.RightId, id, period.RunId, code);
        return new IpRenewalWriteResult(outcome, id, code, IpRenewalPeriodStanding.Open);
    }

    private IpRenewalWriteResult Refused(IpRenewalPeriod period, Guid id, string code)
    {
        _logger.LogWarning("[IP-RENEWAL] refused | RightId: {RightId} | RenewalId: {RenewalId} | RunId: {RunId} | Code: {Code}",
            period.RightId, id, period.RunId, code);
        return new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, id, code, IpRenewalPeriodStanding.Open);
    }

    private IpRenewalWriteResult Unavailable(IpRenewalPeriod period, Guid id, string code, Exception? ex)
    {
        _logger.LogWarning("[IP-RENEWAL] unavailable | RightId: {RightId} | RenewalId: {RenewalId} | RunId: {RunId} | Code: {Code} | Exception: {ExceptionType}",
            period.RightId, id, period.RunId, code, ex?.GetType().Name);
        return new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, id, code, IpRenewalPeriodStanding.Open);
    }
}
