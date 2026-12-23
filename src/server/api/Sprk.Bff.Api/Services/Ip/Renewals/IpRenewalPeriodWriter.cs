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

    /// <summary>Retryable: nothing was written (the lease is held, or a read or write faulted), or (W3, code
    /// <see cref="IpRenewalPeriodRules.StandingPendingCode"/>) the period was written but its standing decision was not yet. Logged at Warning;
    /// the engine retries, and the re-send finishes what is left.</summary>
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

    /// <summary>The period is finished another way (a person's own Abandon, paid, not payable, cancelled, lapsed): no Task is created for it.</summary>
    Settled,
}

/// <summary>
/// The outcome, the period's row id, a stable code (ids and codes only, ADR-015) and how the period stands. <paramref name="PeriodStanding"/> is
/// required: every construction states it, never a default. W5's standing entry computes it under the right's lease
/// (<see cref="IpRenewalDecisionRules.PeriodStandingOf"/>) and W3 passes it through; W5's other entries and every other answer of either writer
/// state <see cref="IpRenewalPeriodStanding.Open"/>.
/// </summary>
internal sealed record IpRenewalWriteResult(IpRenewalWriteOutcome Outcome, Guid RenewalId, string Code, IpRenewalPeriodStanding PeriodStanding);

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
/// <para><b>Office zone (task 064h).</b> <c>sprk_officetimezone</c> is an engine-only column: the zone the rules engine resolved from trusted release
/// data, written on create and on an update of an OPEN row (a null zone clears it). An open row that matches in everything but the zone is
/// Updated, not AlreadyWritten, so a row written before the column existed is filled in on the engine's next send; a closed row is history and
/// is never rewritten for a zone (<see cref="IpRenewalPeriodRules.OfficeZoneMatches"/>). W5 reads it (<c>IpRenewalDecisionRow.OfficeZoneId</c>).</para>
/// <para><b>Provider scope (task 064h).</b> Under the lease, after the right is reloaded, a resolved provider scope of Off (the right's own, else its
/// family's, else Engine-managed: <see cref="IpFactCodes.ResolveRenewalScope"/>, read through W5's <see cref="IpRenewalDecisionWriter.StandingFactsAsync"/>)
/// is refused, final, <see cref="IpRenewalPeriodRules.ScopeOffCode"/>: nothing is written, on every path. Engine-managed and Monitor only write.</para>
/// <para><b>Closed right (task 064h).</b> A right whose lifecycle is Closed (<c>sprk_lifecycle</c>, <see cref="IpStatusRules.ClosedLifecycle"/>) takes no
/// period: refused, final, <see cref="IpRenewalPeriodRules.RightClosedCode"/>, on every path (a new period, an update, a re-send) and again on the
/// right read after a colliding create. The judgement is on the lifecycle only; an inactive right is still <see cref="IpRenewalPeriodRules.RightUnavailableCode"/>.</para>
/// <para><b>Race.</b> A per-right lease (<see cref="IScheduledJobLease"/> as a keyed mutex, the task 143 / AssignedAccessCreateGrantJobHandler
/// pattern) serializes W3 per right; a held lease is <see cref="IpRenewalWriteOutcome.Unavailable"/> (<see cref="IpRenewalPeriodRules.BusyCode"/>).
/// The row id is deterministic (<see cref="IpRenewalRowId.RowIdOf"/>) and created with Create, never upserted: a create that collides is
/// re-read and judged again (a row the application did not write is refused, <see cref="IpRenewalPeriodRules.IdForeignCode"/>, never adopted).</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <c>RecordCreationService</c> (no caller-chosen id: its create is an upsert
/// by id), <c>IpCreatingActionWriter</c> (the shape copied here, for a <c>sprk_event</c>), the engine's <c>EngineEventCreator</c> (Tasks only).
/// (2) Extension: none writes a renewal period with a deterministic id under the one-open-period invariant. (3) Cost of doing nothing: the
/// engine's <c>RaiseRenewalIntent</c> has no writer, so no renewal period row and no next renewal date ever exist (FR-21).</para>
/// </remarks>
internal sealed class IpRenewalPeriodWriter
{
    // A literal: the create censuses read the table from the source text.
    internal const string Table = "sprk_iprenewal";
    internal const string IdColumn = "sprk_iprenewalid";
    internal const string NameColumn = "sprk_name";
    internal const string RightColumn = "sprk_rightid";
    internal const string DesignItemColumn = "sprk_designitemid";
    internal const string PeriodColumn = "sprk_periodnumber";
    internal const string PeriodsCoveredColumn = "sprk_periodscovered";
    internal const string BasisDateColumn = "sprk_basisdate";
    internal const string BasisKindColumn = "sprk_basiskind";
    internal const string DueDateColumn = "sprk_duedate";
    internal const string GraceEndColumn = "sprk_graceperiodend";
    internal const string InstructionDeadlineColumn = "sprk_instructiondeadline";
    internal const string OriginalDueDateColumn = "sprk_originalduedate";
    internal const string RuleRefColumn = "sprk_engineruleref";
    internal const string RuleVersionColumn = "sprk_engineruleversion";
    internal const string OfficeZoneColumn = "sprk_officetimezone";
    internal const string OutcomeColumn = "sprk_outcome";
    internal const string FamilyStampColumn = IpFamilyInvariant.StampColumn;
    internal const string CreatedByColumn = "createdby";
    internal const string CreatedOnBehalfByColumn = "createdonbehalfby";
    internal const string ModifiedByColumn = "modifiedby";
    internal const string ModifiedOnBehalfByColumn = "modifiedonbehalfby";
    internal const string VersionColumn = "versionnumber";

    internal const string RightTable = IpFamilyInvariant.RightTable;
    internal const string RightIdColumn = "sprk_iprightid";
    internal const string RightFamilyColumn = IpFamilyInvariant.FamilyColumn;
    internal const string RightStateColumn = "statecode";
    internal const string NextRenewalDateColumn = "sprk_nextrenewaldate";

    /// <summary>The engine-only columns: written on create and overwritten on an update. Nothing else is ever updated.</summary>
    internal static readonly IReadOnlyList<string> EngineColumns =
    [
        RightColumn, DesignItemColumn, PeriodColumn, PeriodsCoveredColumn, BasisDateColumn, BasisKindColumn, DueDateColumn, GraceEndColumn,
        InstructionDeadlineColumn, RuleRefColumn, RuleVersionColumn, OfficeZoneColumn,
    ];

    /// <summary>The columns written on create only, besides <see cref="EngineColumns"/> and the resolver's owner.</summary>
    internal static readonly IReadOnlyList<string> CreateOnlyColumns = [NameColumn, FamilyStampColumn, OriginalDueDateColumn, OutcomeColumn];

    /// <summary>With the office zone (task 064h), the engine's period values no generic write may set or map (the registry's entry, task 064,
    /// uac-r2): the due date, grace end and periods covered, and the period's identity (the right, design item and period number).</summary>
    internal static readonly IReadOnlyList<string> WriterOnlyPeriodColumns =
        [DueDateColumn, GraceEndColumn, PeriodsCoveredColumn, RightColumn, DesignItemColumn, PeriodColumn];

    /// <summary>How long the per-right lease lives (one write is a few reads and one transaction).</summary>
    internal static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(2);

    private static readonly string[] RowColumns =
    [
        CreatedByColumn, CreatedOnBehalfByColumn, ModifiedByColumn, ModifiedOnBehalfByColumn, RightColumn, DesignItemColumn, PeriodColumn,
        PeriodsCoveredColumn, OutcomeColumn, BasisDateColumn, BasisKindColumn, DueDateColumn, GraceEndColumn, InstructionDeadlineColumn,
        RuleRefColumn, RuleVersionColumn, OfficeZoneColumn, VersionColumn,
        // Task 064g: read only, for after_abandon on the prior period's CURRENT decision; W3 never writes it.
        IpRenewalDecisionRules.DecisionColumn,
    ];

    private readonly IGenericEntityService _entities;
    private readonly IRecordOwnershipResolver _ownership;
    private readonly IScheduledJobLease _lease;
    private readonly IpRenewalDecisionWriter _decisions;
    private readonly ILogger<IpRenewalPeriodWriter> _logger;

    /// <param name="decisions">W5, for the post-commit standing hand-off (<see cref="HandOffStandingAsync"/>).</param>
    public IpRenewalPeriodWriter(
        IGenericEntityService entities, IRecordOwnershipResolver ownership, IScheduledJobLease lease, IpRenewalDecisionWriter decisions,
        ILogger<IpRenewalPeriodWriter> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _lease = lease ?? throw new ArgumentNullException(nameof(lease));
        _decisions = decisions ?? throw new ArgumentNullException(nameof(decisions));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The per-right lease key.</summary>
    internal static string LeaseIdOf(Guid rightId) => $"ip-renewal-write:{rightId:D}";

    /// <summary>
    /// Writes the engine's <paramref name="period"/> (W3), then, after the commit and outside W3's lease, hands the period to W5's standing
    /// path (<see cref="HandOffStandingAsync"/>). Never throws for a Dataverse fault: a fault is <see cref="IpRenewalWriteOutcome.Unavailable"/>.
    /// Cancellation is rethrown.
    /// </summary>
    internal async Task<IpRenewalWriteResult> WriteAsync(IpRenewalPeriod period, CancellationToken ct)
    {
        var result = await WritePeriodAsync(period, ct).ConfigureAwait(false);
        return result.Outcome is IpRenewalWriteOutcome.Written or IpRenewalWriteOutcome.Updated or IpRenewalWriteOutcome.AlreadyWritten
            ? await HandOffStandingAsync(period, result, ct).ConfigureAwait(false)
            : result;
    }

    /// <summary>
    /// Task 064a (uac-r2 ruling on the 064a stop point, condition 2): THE standing hand-off, after W3's own commit, for the period just
    /// written or re-sent. It names the renewal id and nothing else (condition 3). W3's result stands, except when the standing path is
    /// Unavailable: then W3 answers Unavailable <see cref="IpRenewalPeriodRules.StandingPendingCode"/>, so the engine re-sends the period, this
    /// method runs again on the AlreadyWritten re-send, and W5 finds its keyed record and finishes the row (the resume trigger; a process crash
    /// in between is the same: the engine never got a result and re-sends). A standing refusal is final and stays W5's (logged there).
    /// The one thing taken from W5's answer otherwise is <see cref="IpRenewalWriteResult.PeriodStanding"/> (task 064).
    /// </summary>
    private async Task<IpRenewalWriteResult> HandOffStandingAsync(IpRenewalPeriod period, IpRenewalWriteResult result, CancellationToken ct)
    {
        var standing = await _decisions.RecordStandingDecisionAsync(IpRenewalDecisionInput.ForStanding(result.RenewalId), ct).ConfigureAwait(false);
        return standing.Outcome == IpRenewalWriteOutcome.Unavailable
            ? Unavailable(period, result.RenewalId, IpRenewalPeriodRules.StandingPendingCode, null)
            : result with { PeriodStanding = standing.PeriodStanding };
    }

    private async Task<IpRenewalWriteResult> WritePeriodAsync(IpRenewalPeriod period, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(period);
        var id = IpRenewalRowId.RowIdOf(period.RightId, period.DesignItemId, period.PeriodNumber);

        if (IpRenewalPeriodRules.ShapeProblem(period) is { } shape)
            return Refused(period, id, shape);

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
            return await WriteUnderLeaseAsync(period, id, ct).ConfigureAwait(false);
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

    private async Task<IpRenewalWriteResult> WriteUnderLeaseAsync(IpRenewalPeriod period, Guid id, CancellationToken ct)
    {
        var me = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);

        // No confused deputy: the right is reloaded by id, as the application.
        var loaded = await ActiveRightFamilyAsync(period.RightId, ct).ConfigureAwait(false);
        if (RightProblem(loaded) is { } rightProblem)
            return Refused(period, id, rightProblem);
        var right = loaded!;

        // Task 064h: provider scope Off (the right's own, else its family's) writes nothing: final. Read as the application, from W5's one read.
        var scopes = await _decisions.StandingFactsAsync(period.RightId, ct).ConfigureAwait(false);
        if (IpRenewalPeriodRules.ScopeProblem(scopes.RightScope, scopes.FamilyScope) is { } scopeProblem)
            return Refused(period, id, scopeProblem);

        // Two passes at most: a create that collides (a concurrent writer outside the lease, or a person) is judged again on the row it met.
        for (var attempt = 1; ; attempt++)
        {
            var atId = await RowAtAsync(id, ct).ConfigureAwait(false);
            var rows = atId is null ? await RowsOfRightAsync(period.RightId, ct).ConfigureAwait(false) : [];
            var decision = IpRenewalPeriodRules.Decide(period, me, atId, rows);

            switch (decision.Kind)
            {
                case IpRenewalDecisionKind.Refuse:
                    return Refused(period, id, decision.Code);
                case IpRenewalDecisionKind.AlreadyWritten:
                    if (decision.ClosedReplanned)
                    {
                        _logger.LogWarning("[IP-RENEWAL] closed period re-planned | RightId: {RightId} | RenewalId: {RenewalId} | RunId: {RunId} | Code: {Code}",
                            period.RightId, id, period.RunId, IpRenewalPeriodRules.ClosedPeriodReplannedCode);
                    }

                    // uac-r2 pass 1 F3: the row needs nothing, but a user's edit of the right's next renewal date is restored by a re-send,
                    // as a single right update.
                    if (IpRenewalPeriodRules.RightDateToRestore(period, atId, right.NextRenewalDate))
                    {
                        await _entities.ExecuteTransactionAsync([.. RightUpdate(period)], ct).ConfigureAwait(false);
                        _logger.LogWarning("[IP-RENEWAL] engine values restored | RightId: {RightId} | RenewalId: {RenewalId} | Code: {Code}",
                            period.RightId, id, IpRenewalPeriodRules.EngineValueRestoredCode);
                        return Done(IpRenewalWriteOutcome.Updated, period, id, IpRenewalPeriodRules.UpdatedCode);
                    }

                    return Done(IpRenewalWriteOutcome.AlreadyWritten, period, id, decision.Code);
                case IpRenewalDecisionKind.Update:
                    // Task 064a (uac-r2 U6): the update is conditional on the version read, so a row W5 decided in between is never
                    // overwritten: a mismatch is retryable (Unavailable ip_renewal.changed), and the re-send reads and judges it again. No
                    // version read means no condition can be set: nothing is written blind.
                    if (atId?.RowVersion is not { Length: > 0 } version)
                        return Unavailable(period, id, IpRenewalPeriodRules.UnavailableCode, null);
                    try
                    {
                        await _entities.ExecuteTransactionAsync(
                            [
                                new UpdateRequest { Target = UpdateTarget(period, id, version), ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches },
                                .. RightUpdate(period),
                            ], ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (DataverseConcurrencyFault.IsVersionMismatch(ex))
                    {
                        return Unavailable(period, id, IpRenewalPeriodRules.ChangedCode, ex);
                    }

                    if (decision.Restored)
                    {
                        _logger.LogWarning("[IP-RENEWAL] engine values restored | RightId: {RightId} | RenewalId: {RenewalId} | Code: {Code}",
                            period.RightId, id, IpRenewalPeriodRules.EngineValueRestoredCode);
                    }

                    return Done(IpRenewalWriteOutcome.Updated, period, id, decision.Code);
            }

            try
            {
                if (!await CreateAsync(period, id, right.FamilyId, ct).ConfigureAwait(false))
                    return Refused(period, id, IpRenewalPeriodRules.OwnerUnresolvedCode);
                return Done(IpRenewalWriteOutcome.Written, period, id, decision.Code);
            }
            catch (Exception ex) when (attempt == 1 && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
            {
                // A create never overwrites: an id that is taken fails the whole transaction (the right is not touched). With no row at the
                // id the fault was something else, and the delivery is retryable.
                if (await RowAtAsync(id, ct).ConfigureAwait(false) is null)
                    throw;

                // The row it met came with its writer's own right update: the right is read again before the row is judged.
                var fresh = await ActiveRightFamilyAsync(period.RightId, ct).ConfigureAwait(false);
                if (RightProblem(fresh) is { } freshProblem)
                    return Refused(period, id, freshProblem);
                right = fresh!;
            }
        }
    }

    /// <summary>
    /// Creates the row and sets the right's next renewal date in one transaction. The row: every engine-only column, its name, the family stamp,
    /// the original due date, the outcome for a period paid by another channel, and the owner the resolver answers. False, with nothing written,
    /// when the resolver gives no owner. Built and handed to the create in this one member, so the create census sees it.
    /// </summary>
    private async Task<bool> CreateAsync(IpRenewalPeriod period, Guid id, Guid? familyId, CancellationToken ct)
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
            return false;
        owner.ApplyTo(row);

        await _entities.ExecuteTransactionAsync([new CreateRequest { Target = row }, .. RightUpdate(period)], ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>The update of an open row: the engine-only columns only, never the owner, basis facts or any user column; conditional on
    /// <paramref name="version"/>, the row version read (task 064a).</summary>
    private static Entity UpdateTarget(IpRenewalPeriod period, Guid id, string version)
    {
        var row = new Entity(Table, id) { RowVersion = version };
        SetEngineColumns(row, period);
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
        // Task 064h: the office zone the engine resolved (null clears it: the release has no calendar for the office).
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

    private async Task<IpRenewalRow?> RowAtAsync(Guid id, CancellationToken ct)
    {
        var query = new QueryExpression(Table) { ColumnSet = new ColumnSet(RowColumns), TopCount = 1 };
        query.Criteria.AddCondition(IdColumn, ConditionOperator.Equal, id);
        var row = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault();
        return row is null ? null : RowOf(row);
    }

    private async Task<IReadOnlyList<IpRenewalRow>> RowsOfRightAsync(Guid rightId, CancellationToken ct)
    {
        var query = new QueryExpression(Table) { ColumnSet = new ColumnSet(RowColumns) };
        query.Criteria.AddCondition(RightColumn, ConditionOperator.Equal, rightId);
        var rows = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return rows?.Entities.Select(RowOf).ToList() ?? [];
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
