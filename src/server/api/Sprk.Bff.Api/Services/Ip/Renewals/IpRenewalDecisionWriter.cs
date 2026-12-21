using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Workspace;

namespace Sprk.Bff.Api.Services.Ip.Renewals;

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
/// <item>The standing-instruction entry (W3's post-commit hand-off) is NOT built in 064a: see task-064a-notes.md (the stop point).</item>
/// </list>
/// <para><b>ONE caller check, on the engine route (rules-engine reply 2026-12-19, uac-r2 U2).</b> W5 takes no principal and writes as the
/// application. The acting user's Write on the renewal, and the record's confirmed-by being that user, are checked ONCE, by rules task 410's
/// route, as the caller. W5 does not check them a second time: it reads the decider from the verified Decision Record's
/// <c>sprk_confirmedby</c>, never from the payload.</para>
/// <para><b>Checks, in order</b> (task-064-notes.md §2): (1) the per-right lease (W3's, <see cref="IpRenewalPeriodWriter.LeaseIdOf"/>; held:
/// Unavailable <c>ip_renewal.busy</c>); (2) the trusted row, read app-only: created by the application at a W3 id of its right, the right
/// active (else Refused <c>ip_renewal.not_found</c>, one generic code); (3) closure: the Decision Record at the id RECOMPUTED by
/// <see cref="IpRenewalDecisionKey"/>; outcome: the engine's confirmation of the Task; (4)-(6) <see cref="IpRenewalDecisionRules.Decide"/>;
/// (7) one transaction, the row update conditional on the version read in (2) (a mismatch is Unavailable <c>ip_renewal.changed</c>).</para>
/// <para><b>Will lapse (owner 2026-12-19).</b> An ABANDON also moves the right to the "Will lapse" stage in the same transaction and records
/// the stage it left. No "Will lapse" stage is seeded yet, and no column holds the stage before, so the move is the seam
/// <see cref="WillLapseStageMove"/>, which adds nothing until task 064f seeds the stage (TODO 064f).</para>
/// <para><b>No completion raise</b> (rules-engine R1): the closure and outcome entries raise no <c>IpRenewalCompletion</c>; the engine records
/// the completion from its own close.</para>
/// <para><b>Logs</b> carry ids and codes only; the reason is stored, never logged (ADR-015).</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: W3 (<see cref="IpRenewalPeriodWriter"/>: the engine-only columns, never
/// the decision); the generic update paths (refuse these columns, <c>IpRenewalRules</c>); <c>IpStageChange</c> (the right, not the renewal).
/// (2) Extension: W3 is pinned to the engine's period output and holds the one-open-period invariant; folding decisions in would give one
/// pinned seam two callers with different trust. (3) Cost of doing nothing: no path records a renewal decision or the due-date outcome, so
/// the engine plans from rows that never close (contract §3.6).</para>
/// </remarks>
internal sealed class IpRenewalDecisionWriter
{
    internal const string RecordTable = "sprk_decisionrecord";
    internal const string RecordIdColumn = "sprk_decisionrecordid";
    internal const string RecordActionCodeColumn = "sprk_actioncode";
    internal const string RecordConfirmedByColumn = "sprk_confirmedby";

    /// <summary>The record's lookup to an IP right: the shared regarding map's (never a second spelling).</summary>
    internal static readonly string RecordRightColumn =
        TodoRegardingBuilder.RegardingLookupsByHostTable[RecordTable][IpRenewalPeriodWriter.RightTable];

    private static readonly string[] RowColumns =
    [
        IpRenewalPeriodWriter.CreatedByColumn, IpRenewalPeriodWriter.CreatedOnBehalfByColumn, IpRenewalPeriodWriter.RightColumn,
        IpRenewalPeriodWriter.DesignItemColumn, IpRenewalPeriodWriter.PeriodColumn, IpRenewalPeriodWriter.PeriodsCoveredColumn,
        IpRenewalDecisionRules.OutcomeColumn, IpRenewalDecisionRules.DecisionColumn, IpRenewalDecisionRules.DecisionActorColumn,
        IpRenewalDecisionRules.DecidedByColumn, IpRenewalDecisionRules.DecidedOnColumn, IpRenewalDecisionRules.PaidOnColumn,
        IpRenewalPeriodWriter.VersionColumn,
    ];

    private readonly IGenericEntityService _entities;
    private readonly IScheduledJobLease _lease;
    private readonly IIpRenewalTaskConfirmation _confirmation;
    private readonly Func<CancellationToken, Task<Guid>> _recordWriterIdentity;
    private readonly ILogger<IpRenewalDecisionWriter> _logger;

    /// <param name="recordWriterIdentity">The <c>systemuserid</c> of the Decision Record writer's own identity (the ontology writer,
    /// <c>DecisionRecordWriter.WriterUserIdAsync</c>): a record counts only when that identity created it.</param>
    public IpRenewalDecisionWriter(
        IGenericEntityService entities,
        IScheduledJobLease lease,
        IIpRenewalTaskConfirmation confirmation,
        Func<CancellationToken, Task<Guid>> recordWriterIdentity,
        ILogger<IpRenewalDecisionWriter> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _lease = lease ?? throw new ArgumentNullException(nameof(lease));
        _confirmation = confirmation ?? throw new ArgumentNullException(nameof(confirmation));
        _recordWriterIdentity = recordWriterIdentity ?? throw new ArgumentNullException(nameof(recordWriterIdentity));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// W5's closure entry: a user's decision, recorded by the engine in its keyed Decision Record. Never throws for a Dataverse fault
    /// (Unavailable); cancellation is rethrown.
    /// </summary>
    internal Task<IpRenewalWriteResult> RecordClosureDecisionAsync(IpRenewalDecisionInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input.Entry == IpRenewalDecisionEntry.Closure
            ? WriteAsync(input, ct)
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
            ? WriteAsync(input, ct)
            : Task.FromResult(Refused(input, IpRenewalDecisionRules.PayloadInvalidCode));
    }

    private async Task<IpRenewalWriteResult> WriteAsync(IpRenewalDecisionInput input, CancellationToken ct)
    {
        // The row names its right; the lease is the right's. The row is read again, and judged, under the lease.
        IpRenewalDecisionRow? first;
        try
        {
            first = await RowAsync(input.RenewalId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Unavailable(input, IpRenewalDecisionRules.UnavailableCode, ex);
        }

        if (first?.RightId is not { } rightId)
            return Refused(input, IpRenewalDecisionRules.NotFoundCode);

        var leaseId = IpRenewalPeriodWriter.LeaseIdOf(rightId);
        ScheduledJobLeaseGrant grant;
        try
        {
            grant = await _lease.TryAcquireAsync(leaseId, occurrenceUtc: null, IpRenewalPeriodWriter.LeaseDuration, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Unavailable(input, IpRenewalDecisionRules.UnavailableCode, ex);
        }

        if (grant.Status != ScheduledJobLeaseStatus.Granted || grant.Token is not { } token)
            return Unavailable(input, IpRenewalDecisionRules.BusyCode, null);

        try
        {
            return await WriteUnderLeaseAsync(input, rightId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Unavailable(input, IpRenewalDecisionRules.UnavailableCode, ex);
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

    private async Task<IpRenewalWriteResult> WriteUnderLeaseAsync(IpRenewalDecisionInput input, Guid rightId, CancellationToken ct)
    {
        var me = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);

        // (2) The trusted row, re-read under the lease: the application's, at a W3 id of the right it names, and the right active.
        var row = await RowAsync(input.RenewalId, ct).ConfigureAwait(false);
        if (row is null || row.RightId != rightId || IpRenewalDecisionRules.TrustedPeriod(row, me) is not { } period
            || !await RightActiveAsync(rightId, ct).ConfigureAwait(false))
        {
            return Refused(input, IpRenewalDecisionRules.NotFoundCode);
        }

        // (3) The proof: the engine's keyed record (closure), or the engine's confirmation of the closed Task (outcome).
        Guid? decider = null;
        if (input.Entry == IpRenewalDecisionEntry.Closure)
        {
            var writer = await _recordWriterIdentity(ct).ConfigureAwait(false);
            var record = input.Decision is { } decision
                ? await RecordAsync(IpRenewalDecisionKey.EngineRecordIdOf(input.RenewalId, decision), ct).ConfigureAwait(false)
                : null;
            if (IpRenewalDecisionRules.RecordProblem(input, record, rightId, writer) is { } problem)
                return Refused(input, problem);
            decider = record!.ConfirmedBy;
        }
        else
        {
            var answer = await _confirmation.VerifyAsync(input.TaskEventId!.Value, rightId, period, ct).ConfigureAwait(false);
            if (answer != IpRenewalTaskConfirmationAnswer.Known)
                return Refused(input, IpRenewalDecisionRules.TaskUnconfirmedCode);
        }

        // (4)-(6) The pure rules.
        var verdict = IpRenewalDecisionRules.Decide(input, row, decider);
        switch (verdict.Kind)
        {
            case IpRenewalDecisionVerdictKind.Refuse:
                return Refused(input, verdict.Code);
            case IpRenewalDecisionVerdictKind.AlreadyWritten:
                return Done(IpRenewalWriteOutcome.AlreadyWritten, input, rightId, verdict.Code);
        }

        // (7) One transaction, conditional on the version read in (2). Without a version no condition can be set: nothing is written blind.
        if (row.RowVersion is not { Length: > 0 } version)
            return Unavailable(input, IpRenewalDecisionRules.UnavailableCode, null);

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
            return Unavailable(input, IpRenewalDecisionRules.ChangedCode, ex);
        }

        return Done(IpRenewalWriteOutcome.Written, input, rightId, verdict.Code);
    }

    /// <summary>
    /// SEAM (owner 2026-12-19; TODO task 064f): the requests that move the right to its IP type's "Will lapse" stage, as the application under
    /// <c>IpStageChange</c>'s rules, and record the stage it left (<c>sprk_iprenewal.sprk_stagebeforelapse</c>, a column 064f adds), in the same
    /// transaction as the abandon. No "Will lapse" stage is seeded and no stage-before column exists yet, so it adds nothing: the abandon is
    /// recorded on the renewal and the right keeps its stage. 064f seeds the stage (task 017's mechanism) and fills this in.
    /// </summary>
    internal static IReadOnlyList<OrganizationRequest> WillLapseStageMove(Guid rightId) => [];

    private async Task<IpRenewalDecisionRow?> RowAsync(Guid id, CancellationToken ct)
    {
        var query = new QueryExpression(IpRenewalPeriodWriter.Table) { ColumnSet = new ColumnSet(RowColumns), TopCount = 1 };
        query.Criteria.AddCondition(IpRenewalPeriodWriter.IdColumn, ConditionOperator.Equal, id);
        var e = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault();
        if (e is null)
            return null;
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
            RowVersion = e.RowVersion,
        };
    }

    private async Task<bool> RightActiveAsync(Guid rightId, CancellationToken ct)
    {
        var query = new QueryExpression(IpRenewalPeriodWriter.RightTable) { ColumnSet = new ColumnSet(IpRenewalPeriodWriter.RightStateColumn), TopCount = 1 };
        query.Criteria.AddCondition(IpRenewalPeriodWriter.RightIdColumn, ConditionOperator.Equal, rightId);
        var e = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault();
        return e?.GetAttributeValue<OptionSetValue>(IpRenewalPeriodWriter.RightStateColumn)?.Value == 0;
    }

    private async Task<IpRenewalDecisionRecordFacts?> RecordAsync(Guid recordId, CancellationToken ct)
    {
        var query = new QueryExpression(RecordTable)
        {
            ColumnSet = new ColumnSet(
                IpRenewalPeriodWriter.CreatedByColumn, IpRenewalPeriodWriter.CreatedOnBehalfByColumn, RecordRightColumn, RecordActionCodeColumn,
                RecordConfirmedByColumn),
            TopCount = 1,
        };
        query.Criteria.AddCondition(RecordIdColumn, ConditionOperator.Equal, recordId);
        var e = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault();
        return e is null
            ? null
            : new IpRenewalDecisionRecordFacts(
                e.Id,
                e.GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.CreatedByColumn)?.Id,
                e.GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.CreatedOnBehalfByColumn)?.Id,
                e.GetAttributeValue<EntityReference>(RecordRightColumn)?.Id,
                e.GetAttributeValue<string>(RecordActionCodeColumn),
                e.GetAttributeValue<EntityReference>(RecordConfirmedByColumn)?.Id);
    }

    private IpRenewalWriteResult Done(IpRenewalWriteOutcome outcome, IpRenewalDecisionInput input, Guid rightId, string code)
    {
        _logger.LogInformation("[IP-RENEWAL-DECISION] {Outcome} | Entry: {Entry} | RightId: {RightId} | RenewalId: {RenewalId} | Code: {Code}",
            outcome, input.Entry, rightId, input.RenewalId, code);
        return new IpRenewalWriteResult(outcome, input.RenewalId, code);
    }

    private IpRenewalWriteResult Refused(IpRenewalDecisionInput input, string code)
    {
        _logger.LogWarning("[IP-RENEWAL-DECISION] refused | Entry: {Entry} | RenewalId: {RenewalId} | Code: {Code}", input.Entry, input.RenewalId, code);
        return new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, input.RenewalId, code);
    }

    private IpRenewalWriteResult Unavailable(IpRenewalDecisionInput input, string code, Exception? ex)
    {
        _logger.LogWarning("[IP-RENEWAL-DECISION] unavailable | Entry: {Entry} | RenewalId: {RenewalId} | Code: {Code} | Exception: {ExceptionType}",
            input.Entry, input.RenewalId, code, ex?.GetType().Name);
        return new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, input.RenewalId, code);
    }
}
