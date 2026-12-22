using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;

namespace Sprk.Bff.Api.Services.Rules.Recalculation;

/// <summary>
/// Rollback of an applied recalculation change set (spaarke-rules-engine-r1 task 413a-3; FR-24; design 13.4;
/// <c>notes/task-413-design-escalation.md</c>, 413a decision 3, D8): restores each Changed item's before-value and the Task's earlier stamp,
/// only where the field still holds the after-value.
/// </summary>
/// <remarks>
/// <para><b>Expected-current.</b> Each item is written through <see cref="UpdateFieldHandler.WriteFieldAsync"/> expecting the after-value: a
/// field changed since the apply is HELD (<c>engine_write.changed_since</c>), never overwritten, through the same hold path (the K3 secure
/// check, then a held change filed under the Task's own source Action). A field that still holds its before-value (the apply held it) is a
/// repeat and is written unchanged.</para>
/// <para><b>Write-time re-checks (uac-r2 pass 1 on 413a-3).</b> Before a Task's first write the K3 check is asked again: a Task that became
/// secure or Restricted is written nothing, all its items <see cref="RecalculationItemState.HeldSecureWaiting"/> (F1-2). The writer then
/// refuses, in the read its conditional update is bound to, a Task that is no longer open work (F1-1), one that no longer carries the item's
/// source Action and member key (F1-2), and one last written by any run but the change set's or this rollback's
/// (<see cref="RecalculationCodes.RollbackSuperseded"/>, F1-3: a later run took the row, or the set was never applied to it). Such an item is
/// <see cref="RecalculationCodes.RollbackNotApplied"/> instead when the apply HELD that column: a held change the change set's run raised for
/// this Task and column, proposing the item's after-value, is under the Task's source Action (that held change's id is on the item). Either way
/// nothing is written; only the code differs.</para>
/// <para><b>Open held changes (uac-r2 ruling on F1-4).</b> A rollback does not close the held changes its run's apply raised: accepting one
/// later would write the rolled-back value. The result lists every one still open (<see cref="RecalculationWriteResult.OpenHeldChangeIds"/>, the
/// same ids apply returned in <see cref="RecalculationItemOutcome.HeldChangeId"/>), read back because apply's outcomes are not stored. Only rows
/// the app created count (K3: the stamp columns are not field-secured). The accept path does NOT refuse them yet: refusing a run of a
/// rolled-back change set is a precondition for mapping the held-change accept route, and is not built (uac-r2 pre-master ruling, 2026-12-13;
/// pinned in <c>AcceptHeldChangeUnreachableGuardTests.Preconditions</c>, which keeps the route unmapped until it is).</para>
/// <para><b>Empty before-value.</b> The writer cannot clear a date, so such an item is not rolled back: it is reported per item as
/// <see cref="RecalculationCodes.RollbackEmptyBefore"/> and counted, never cleared and never skipped silently.</para>
/// <para><b>Stamp.</b> The Task's earlier stamp (<see cref="ChangeSetItem.BeforeStamp"/>) is written back with the before-value (FR-14), under
/// the rollback's own run id. <b>Claims.</b> The new-version claim-only rows apply wrote are kept (D7), so a re-evaluation stays AlreadyApplied
/// and creates no duplicate; a ClaimOnly item (D10) is left alone for the same reason.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="UpdateFieldHandler.WriteFieldAsync"/> (reused as-is),
/// the undo of a completion (<c>UndoService</c>, which decides what to cancel, not what to restore). (2) Extension: undo cancels rows and
/// restores no field, so it cannot hold rollback's per-field expected value. (3) Cost of doing nothing: an approved recalculation could not be
/// undone (FR-24). No DI registration here (413a-4).</para>
/// </remarks>
internal sealed class RollbackService
{
    private readonly IGenericEntityService _dataverse;
    private readonly UpdateFieldHandler _fields;
    private readonly ILogger<RollbackService> _logger;

    public RollbackService(IGenericEntityService dataverse, UpdateFieldHandler fields, ILogger<RollbackService> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _fields = fields ?? throw new ArgumentNullException(nameof(fields));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Rolls <paramref name="changeSet"/> back under the run <paramref name="rollbackRunId"/> (see the class remarks).</summary>
    internal async Task<RecalculationWriteResult> RollbackAsync(
        RecalculationChangeSet changeSet, Guid rollbackRunId, string? correlationId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(changeSet);
        if (rollbackRunId == Guid.Empty)
            return RecalculationWriteResult.Refused(EngineEventWriter.RouteUnknownCode);
        if (changeSet.Problem() is not null)
            return RecalculationWriteResult.Refused(ChangeSetStoreCodes.Invalid);
        if (changeSet.IsTooLarge)
            return RecalculationWriteResult.Refused(ChangeSetStoreCodes.TooLarge);

        var route = new EngineRunRoute(EngineRunKind.Recalculation, rollbackRunId);
        var derivation = $"Rollback of recalculation run {changeSet.RunId:D}";
        var outcomes = new List<RecalculationItemOutcome>();
        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var heldByTheRun = new Dictionary<Guid, IReadOnlyList<HeldByTheRun>>();
        foreach (var actionId in changeSet.Items.Where(i => i.Kind == ChangeSetItemKind.Changed).Select(i => i.Key.SourceActionId).Distinct())
            heldByTheRun[actionId] = await HeldChangesOfRunAsync(actionId, changeSet.RunId, app, ct).ConfigureAwait(false);

        var secureActions = await RecalculationService.SecureSourceActionsAsync(_fields, changeSet.Items.Where(i => i.Kind == ChangeSetItemKind.Changed), ct)
            .ConfigureAwait(false);
        foreach (var task in changeSet.Items.Where(i => i.Kind == ChangeSetItemKind.Changed).GroupBy(i => i.TaskId!.Value))
        {
            // uac-r2 pass 2 K1: an Action that became secure since the apply: its Tasks are written nothing.
            if (secureActions.Contains(task.First().Key.SourceActionId))
            {
                outcomes.AddRange(RecalculationService.Waiting(task));
                continue;
            }

            // uac-r2 pass 1 F1-2: a Task that became secure or Restricted since compute is written nothing: every item of it waits for 413c.
            if (await RecalculationService.HeldSecureNowAsync(_fields, task, ct).ConfigureAwait(false) is { } waiting)
            {
                outcomes.AddRange(waiting);
                continue;
            }

            // Task 411c R3 (uac-r2 ruling C): as apply, the Task's own engine right stamps any held change; none trusted, nothing written.
            // Task 411c S2 (uac-r2 F2 of ruling C): and it must be the right of the Action's trusted run the change set carried, as in apply.
            var right = await RecalculationService.TaskEngineRightAsync(_dataverse, route, task.Key, task.First().ActionRightId, app, _logger, ct)
                .ConfigureAwait(false);
            if (right.Unwritten is not null)
            {
                outcomes.AddRange(RecalculationService.Unwritten(task, right));
                continue;
            }

            var secureNow = false;
            foreach (var item in task)
            {
                // uac-r2 pass 2 K1: once the Task is found secure mid-way (a conflict retry or the hold path), nothing more is written to it.
                if (secureNow)
                {
                    outcomes.Add(new RecalculationItemOutcome(task.Key, item.Column!, RecalculationItemState.HeldSecureWaiting, UpdateFieldHandler.HeldSecureWaitingCode));
                    continue;
                }

                if (item.Before is not { } before)
                {
                    _logger.LogInformation("[RULES-RECALC] rollback {RunId}: Task {TaskId} is not rolled back: its before-value was empty ({Code}).",
                        rollbackRunId, item.TaskId, RecalculationCodes.RollbackEmptyBefore);
                    outcomes.Add(new RecalculationItemOutcome(item.TaskId!.Value, item.Column!, RecalculationItemState.EmptyBefore,
                        RecalculationCodes.RollbackEmptyBefore));
                    continue;
                }

                // F1-1 / F1-2 in the writer's read; F1-3: only a row this change set's run last wrote (or this rollback, a repeat) is restored.
                var outcome = await RecalculationService.WriteAsync(_fields, route, item, value: before, expected: item.After, item.EarlierStamp(),
                    derivation, correlationId, expectedRunId: changeSet.RunId, right.RightId, ct).ConfigureAwait(false);
                if (outcome.Code == EngineEventWriter.RunSupersededCode)
                {
                    // The run never wrote this column when its apply held it: "not applied", not "superseded" (coordinator 2026-12-11).
                    var proposed = FieldProvenance.Canonical(item.After!.Value);
                    var heldHere = heldByTheRun[item.Key.SourceActionId]
                        .FirstOrDefault(h => h.TaskId == task.Key && h.Column == item.Column && h.Proposed == proposed);
                    outcome = heldHere is null
                        ? outcome with { Code = RecalculationCodes.RollbackSuperseded }
                        : outcome with { Code = RecalculationCodes.RollbackNotApplied, HeldChangeId = heldHere.Id };
                }

                secureNow = outcome.State == RecalculationItemState.HeldSecureWaiting;
                outcomes.Add(outcome);
            }
        }

        // uac-r2 pass 2 F4: an open held change whose Task is now secure, Restricted or undecidable is not listed or counted (its id would tell a
        // reader the secure Task exists); it waits with the Task for 413c.
        var open = new List<Guid>();
        foreach (var held in heldByTheRun.Values.SelectMany(h => h).Where(h => h.Open).DistinctBy(h => h.Id))
        {
            if ((await _fields.HeldSecureAsync(held.TaskId, ct).ConfigureAwait(false)).Reason is null)
                open.Add(held.Id);
        }

        var result = new RecalculationWriteResult(null, outcomes, []) { OpenHeldChangeIds = open };
        _logger.LogInformation(
            "[RULES-RECALC] rollback {RunId} of run {ChangeSetRun}: {Written} restored, {Held} held, {Waiting} held secure, {Empty} empty before-value, {Superseded} superseded or not applied, {Other} not written, {OpenHeld} held changes of the run still open.",
            rollbackRunId, changeSet.RunId, result.Count(RecalculationItemState.Written), result.Count(RecalculationItemState.Held),
            result.Count(RecalculationItemState.HeldSecureWaiting), result.Count(RecalculationItemState.EmptyBefore),
            result.Items.Count(i => i.Code is RecalculationCodes.RollbackSuperseded or RecalculationCodes.RollbackNotApplied),
            result.Count(RecalculationItemState.NotFound) + result.Count(RecalculationItemState.Refused) + result.Count(RecalculationItemState.Conflict),
            result.OpenHeldChangeIds.Count);
        return result;
    }

    /// <summary>A held change the change set's run raised: its row, the Task, column and proposed value from its key, and whether it is open.</summary>
    private sealed record HeldByTheRun(Guid Id, Guid TaskId, string Column, string Proposed, bool Open);

    /// <summary>
    /// The held changes the change set's run <paramref name="runId"/> raised under <paramref name="sourceActionId"/>, parsed from their keys
    /// (<see cref="HeldFieldChange.TryParseKey"/>). Only rows the app itself created (<paramref name="app"/>; K3). App-only; ids and keys only.
    /// A held change an EARLIER run raised and this run's apply found already open (<c>AlreadyRaised</c>) carries that run's id and is not
    /// found here (a known limit: the item is then reported superseded).
    /// </summary>
    private async Task<IReadOnlyList<HeldByTheRun>> HeldChangesOfRunAsync(Guid sourceActionId, Guid runId, Guid app, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table)
        {
            ColumnSet = new ColumnSet([EngineEventColumns.IntentKey, EventStateColumns.StateCode, .. EngineTaskRow.CreatorColumns]),
            TopCount = RecalculationChangeSet.MaxItems,
        };
        // uac-r2 pass 2 K2: the creator filter is in the query, before TopCount, so rows a person made cannot crowd the app's out of the page;
        // the same check is asked again of each row below.
        query.Criteria.AddCondition(Evaluation.RunRecorder.CreatedByColumn, ConditionOperator.Equal, app);
        query.Criteria.AddCondition(Evaluation.RunRecorder.CreatedOnBehalfByColumn, ConditionOperator.Null);
        query.Criteria.AddCondition(RecordCreatorPersonColumn.LogicalName, ConditionOperator.Null);
        query.Criteria.AddCondition(EngineEventColumns.SourceAction, ConditionOperator.Equal, sourceActionId);
        query.Criteria.AddCondition(EngineEventColumns.RunId, ConditionOperator.Equal, runId.ToString("D"));
        query.Criteria.AddCondition(CreateTaskHandler.TypeCodeColumn, ConditionOperator.Equal, HeldFieldChange.TypeCode);
        var rows = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
        var held = new List<HeldByTheRun>();
        foreach (var row in rows.Where(r => EngineTaskRow.IsAppCreated(r, app)))
        {
            if (HeldFieldChange.TryParseKey(row.GetAttributeValue<string>(EngineEventColumns.IntentKey)) is { } key)
                held.Add(new HeldByTheRun(row.Id, key.TargetId, key.Column, key.ProposedValue,
                    row.GetAttributeValue<OptionSetValue>(EventStateColumns.StateCode) is null or { Value: EventStatusCode.StateActive }));
        }

        return held;
    }
}
