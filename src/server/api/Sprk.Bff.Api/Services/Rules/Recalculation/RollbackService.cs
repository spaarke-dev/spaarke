using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Store;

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
/// and creates no duplicate; a ClaimOnly item (D10) is left alone for the same reason. A renewal period's Task has neither (task 405n, slice 2g): the executor
/// finds the Task itself, whatever version its stamp is put back to.</para>
/// <para><b>Renewal dates (task 405n).</b> An item of a renewal period's Task is restored only with a pass through the renewal guard for each try and each
/// column (<see cref="RenewalTaskWrites"/>), and only when, in this order: the change set was made for a release (a corrected date is changed back by
/// correcting it again); the release in force is the one the earlier date came from; the facts of now, under the release the apply ran under, are the ones the
/// apply was compared with; the period has no outcome (its row is read last, under the lease); and the Task still holds the value and the run id of the apply.
/// Otherwise it is left as it is and shown with its code, and no held change is raised for it. All but the comparison of the facts hold also while the renewal
/// switch is off. Items of other rules are not concerned.</para>
/// <para><b>Tasks a person left out (task 408b-2).</b> When every item is decided, the date the set gave such a Task is put back in the choice of its Action to what it was before
/// the set (<see cref="RunRecorder.RestoreTaskChoiceDatesAsync"/>), only while the choice still names the set's run. The date of an earlier set is put back under the rollback's own
/// run id, as a Task's is, so rolling that earlier set back afterwards ends the same for both (<see cref="RecalculationCodes.RollbackSuperseded"/>). A row changed in between is read again, as for the items, and
/// is then <see cref="RecalculationCodes.StillChanging"/>; a fault has the rollback tried again (<see cref="RecalculationWriteResult.RetryCode"/>). Every such date is in
/// <see cref="RecalculationWriteResult.LeftOutDates"/> with its outcome.</para>
/// <para><b>Preview (<see cref="PreviewAsync"/>).</b> The same method runs with nothing written, so the two answers come from the same checks. The rollback
/// decides again, under the lease: an item whose answer has changed since is left and shown.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="UpdateFieldHandler.WriteFieldAsync"/> (reused as-is),
/// the undo of a completion (<c>UndoService</c>, which decides what to cancel, not what to restore). (2) Extension: undo cancels rows and
/// restores no field, so it cannot hold rollback's per-field expected value. (3) Cost of doing nothing: an approved recalculation could not be
/// undone (FR-24). No DI registration here (413a-4).</para>
/// </remarks>
internal sealed class RollbackService
{
    private readonly IGenericEntityService _dataverse;
    private readonly UpdateFieldHandler _fields;
    private readonly RenewalRightGuard _renewals;
    private readonly RuleStore _releases;
    private readonly AnsweringPair _pair;
    private readonly RunRecorder _runs;
    private readonly ILogger<RollbackService> _logger;

    public RollbackService(
        IGenericEntityService dataverse, UpdateFieldHandler fields, RenewalRightGuard renewals, RuleStore releases,
        CorrectedCompletionActions corrected, RunRecorder runs, ILogger<RollbackService> logger)
    {
        _pair = new AnsweringPair(dataverse, corrected);
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _fields = fields ?? throw new ArgumentNullException(nameof(fields));
        _renewals = renewals ?? throw new ArgumentNullException(nameof(renewals));
        _releases = releases ?? throw new ArgumentNullException(nameof(releases));
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Rolls <paramref name="changeSet"/> back under the run <paramref name="rollbackRunId"/> (see the class remarks).</summary>
    /// <param name="changeSet">The stored change set.</param>
    /// <param name="rollbackRunId">The rollback's own run.</param>
    /// <param name="caller">The background run the facts of a renewal date are read as (task 405n), from the job that rolls the set back.</param>
    /// <param name="correlationId">The correlation id of the run.</param>
    /// <param name="ct">The caller's cancellation.</param>
    internal Task<RecalculationWriteResult> RollbackAsync(
        RecalculationChangeSet changeSet, Guid rollbackRunId, FactCaller caller, string? correlationId, CancellationToken ct) =>
        RestoreAsync(changeSet, rollbackRunId, caller, correlationId, lookOnly: false, ct);

    /// <summary>
    /// What a rollback of <paramref name="changeSet"/> would do now (task 405n): every item it would restore
    /// (<see cref="RecalculationItemState.WouldBeWritten"/>) and every item it would not, each with its reason. Writes nothing, takes no lease and raises no held
    /// change. An item that cannot be decided now is <see cref="RecalculationItemState.Unavailable"/>.
    /// </summary>
    /// <param name="changeSet">The stored change set.</param>
    /// <param name="caller">The background run the facts of a renewal date are read as, from the job that asks.</param>
    /// <param name="ct">The caller's cancellation.</param>
    internal Task<RecalculationWriteResult> PreviewAsync(RecalculationChangeSet changeSet, FactCaller caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(changeSet);
        return RestoreAsync(changeSet, changeSet.RunId, caller, correlationId: null, lookOnly: true, ct); // no rollback has run, so only the apply's own run counts
    }

    /// <summary>The rollback, or with <paramref name="lookOnly"/> its preview: one method, so the two cannot differ in what they decide.</summary>
    private async Task<RecalculationWriteResult> RestoreAsync(
        RecalculationChangeSet changeSet, Guid rollbackRunId, FactCaller caller, string? correlationId, bool lookOnly, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(changeSet);
        ArgumentNullException.ThrowIfNull(caller);
        if (rollbackRunId == Guid.Empty)
            return RecalculationWriteResult.Refused(EngineEventWriter.RouteUnknownCode);
        if (changeSet.Problem() is not null)
            return RecalculationWriteResult.Refused(RecalculationCodes.CalculateAgain);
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
            if (secureActions.Waits(task.First()))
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

            // Task 405ad: as apply, when one of the two Actions is not verified now.
            if (secureActions.RefusalOf(task.First()) is { } notVerified)
            {
                outcomes.AddRange(RecalculationService.OfAnActionNotVerified(task, notVerified));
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

            await using var renewal = RenewalTaskWrites.Begin(
                _renewals, _pair, changeSet, route, task.First(), right.RightId, caller, correlationId, new RenewalRollback(_releases, lookOnly), _logger);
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
                    derivation, correlationId, expectedRunId: changeSet.RunId, right.RightId, renewal, lookOnly, ct).ConfigureAwait(false);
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

        var result = new RecalculationWriteResult(null, outcomes, []) { OpenHeldChangeIds = open, Omitted = changeSet.Omitted, NotCalculated = changeSet.NotCalculated };
        if (result.RetryCode is null)
            result = result with { LeftOutDates = await RestoreLeftOutAsync(changeSet, rollbackRunId, lookOnly, ct).ConfigureAwait(false) };
        _logger.LogInformation(
            "[RULES-RECALC] rollback {RunId} of run {ChangeSetRun}{Look}: {Written} restored, {Held} held, {Waiting} held secure, {Empty} empty before-value, {Superseded} superseded or not applied, {Other} not written, {OpenHeld} held changes of the run still open.",
            rollbackRunId, changeSet.RunId, lookOnly ? " (preview)" : string.Empty,
            result.Count(RecalculationItemState.Written) + result.Count(RecalculationItemState.WouldBeWritten), result.Count(RecalculationItemState.Held),
            result.Count(RecalculationItemState.HeldSecureWaiting), result.Count(RecalculationItemState.EmptyBefore),
            result.Items.Count(i => i.Code is RecalculationCodes.RollbackSuperseded or RecalculationCodes.RollbackNotApplied),
            result.Count(RecalculationItemState.NotFound) + result.Count(RecalculationItemState.Refused) + result.Count(RecalculationItemState.Conflict)
                + result.Count(RecalculationItemState.Unavailable) + result.Count(RecalculationItemState.HeldChangeClosed),
            result.OpenHeldChangeIds.Count);
        return result;
    }

    /// <summary>Task 408b-2: puts the dates the set gave left-out Tasks back, or says what a rollback would do (see the class remarks).</summary>
    private async Task<IReadOnlyList<LeftOutDateOutcome>> RestoreLeftOutAsync(RecalculationChangeSet changeSet, Guid rollbackRunId, bool lookOnly, CancellationToken ct)
    {
        var outcomes = new List<LeftOutDateOutcome>();
        foreach (var action in changeSet.LeftOutByPerson.Where(l => l.After != l.Before).GroupBy(l => (l.Key.SourceActionId, l.RightId)))
        {
            var left = action.ToList();
            var asked = left.Select(l => new TaskChoiceRestore(
                l.RightId, l.Key.RuleKey, l.Key.MemberKey, LocalDate.FromDateOnly(l.Before), l.BeforeIsSeenDate, l.BeforeRunId)).ToList();
            var answer = new TaskChoiceRestoreAnswer(TaskChoiceRefreshOutcome.Conflict, []);
            for (var attempt = 1; answer.Outcome == TaskChoiceRefreshOutcome.Conflict && attempt <= RecalculationService.MaxWriteAttempts; attempt++)
            {
                answer = await _runs.RestoreTaskChoiceDatesAsync(action.Key.SourceActionId, action.Key.RightId, changeSet.RunId, rollbackRunId, asked, lookOnly, ct).ConfigureAwait(false);
            }

            for (var i = 0; i < left.Count; i++)
            {
                var outcome = OutcomeOf(left[i], answer.Outcome, answer.States.Count == 0 ? null : answer.States[i], lookOnly);
                outcomes.Add(outcome);
                if (outcome.Code is { } code)
                {
                    _logger.LogWarning("[RULES-RECALC] rollback {RunId} of run {ChangeSetRun}: Action {ActionId}: the date of a Task that is not created was not put back ({Code}).",
                        rollbackRunId, changeSet.RunId, action.Key.SourceActionId, code);
                }
            }
        }

        return outcomes;
    }

    private static LeftOutDateOutcome OutcomeOf(LeftOutTaskDate task, TaskChoiceRefreshOutcome written, TaskChoiceDateState? state, bool lookOnly) => state switch
    {
        null when written == TaskChoiceRefreshOutcome.Unavailable => new(task, RecalculationItemState.Unavailable, RecalculationCodes.TaskChoiceUnavailable),
        null or TaskChoiceDateState.NoTask => new(task, RecalculationItemState.NotFound, RecalculationCodes.TaskChoiceNotFound),
        TaskChoiceDateState.OfAnotherRun => new(task, RecalculationItemState.Refused, RecalculationCodes.RollbackSuperseded),
        // A preview of a set that is rolled back already: nothing would be put back, and the item of a Task that is there says the same. (In a rollback it is its own repeat.)
        TaskChoiceDateState.AsBefore when lookOnly => new(task, RecalculationItemState.Refused, RecalculationCodes.RollbackSuperseded),
        TaskChoiceDateState.BeforeNotKnown => new(task, RecalculationItemState.Refused, RecalculationCodes.RollbackBeforeNotKnown),
        TaskChoiceDateState.OfTheRun when written == TaskChoiceRefreshOutcome.Conflict => new(task, RecalculationItemState.Conflict, RecalculationCodes.StillChanging),
        TaskChoiceDateState.OfTheRun when written == TaskChoiceRefreshOutcome.Unavailable =>
            new(task, RecalculationItemState.Unavailable, RecalculationCodes.TaskChoiceUnavailable),
        _ => new(task, lookOnly ? RecalculationItemState.WouldBeWritten : RecalculationItemState.Written),
    };

    /// <summary>A held change the change set's run raised: its row, the Task, column and proposed value from its key, and whether it is open.</summary>
    private sealed record HeldByTheRun(Guid Id, Guid TaskId, string Column, string Proposed, bool Open);

    /// <summary>
    /// The held changes the change set's run <paramref name="runId"/> raised under <paramref name="sourceActionId"/>, parsed from their keys
    /// (<see cref="HeldFieldChange.TryParseKey"/>). Only verified rows (task 405h; <paramref name="app"/> is this application's identity). App-only; ids and keys only.
    /// Open is the status's own meaning (<see cref="EventStatusCode.IsOpenWork"/>), never the row being active; a row without a status is listed as open.
    /// A held change an EARLIER run raised and this run's apply found already open (<c>AlreadyRaised</c>) carries that run's id and is not
    /// found here (a known limit: the item is then reported superseded). A renewal Task's held change does not have this limit: the later apply gives it its own
    /// id (<see cref="EngineEventWriter.ReplaceHeldChangesAsync"/>, task 405n).
    /// </summary>
    private async Task<IReadOnlyList<HeldByTheRun>> HeldChangesOfRunAsync(Guid sourceActionId, Guid runId, Guid app, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table)
        {
            ColumnSet = new ColumnSet(EngineRowSeal.With(EventStateColumns.StatusCode)),
            TopCount = RecalculationChangeSet.MaxItems,
        };
        // uac-r2 pass 2 K2: the creator filter is in the query, before TopCount, so rows a person made cannot crowd the app's out of the page;
        // the same check is asked again of each row below.
        query.Criteria.AddCondition(RunRecorder.CreatedByColumn, ConditionOperator.Equal, app);
        query.Criteria.AddCondition(RunRecorder.CreatedOnBehalfByColumn, ConditionOperator.Null);
        query.Criteria.AddCondition(RecordCreatorPersonColumn.LogicalName, ConditionOperator.Null);
        query.Criteria.AddCondition(EngineEventColumns.SourceAction, ConditionOperator.Equal, sourceActionId);
        query.Criteria.AddCondition(EngineEventColumns.RunId, ConditionOperator.Equal, runId.ToString("D"));
        query.Criteria.AddCondition(CreateTaskHandler.TypeCodeColumn, ConditionOperator.Equal, HeldFieldChange.TypeCode);
        var rows = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
        var held = new List<HeldByTheRun>();
        foreach (var row in rows)
        {
            // The event of a refused row only after the K3 answer, as compute gives it.
            var verdict = EngineRowSeal.Verify(row, app);
            if (verdict.IsSealReason && (await _fields.HeldSecureAsync(row.Id, ct).ConfigureAwait(false)).Reason is null)
                EngineRowSeal.LogRefused(_logger, row.Id, verdict.Reason, "rollback");
            if (verdict.Verified is { } own && HeldFieldChange.TryParseKey(own.IntentKey) is { } key)
                held.Add(new HeldByTheRun(row.Id, key.TargetId, key.Column, key.ProposedValue,
                    row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode) is not { } status || EventStatusCode.IsOpenWork(status.Value)));
        }

        return held;
    }
}
