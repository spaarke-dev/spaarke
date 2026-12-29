using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

/// <summary>The stable codes of an undo (ADR-015). Each fits <c>sprk_errorcode</c> (50 characters).</summary>
internal static class UndoCodes
{
    /// <summary>The completion Action is not an engine row: undo applies only to what the engine created.</summary>
    internal const string NotEngineAction = "rules.undo.not_engine_action";

    /// <summary>A row the completion created was changed since it was created: the whole undo is refused, never forced.</summary>
    internal const string Touched = "rules.undo.touched";

    /// <summary>The completion Action's evaluation has not completed: what it will create is not known yet, so nothing can be decided.</summary>
    internal const string EvaluationPending = "rules.undo.evaluation_pending";

    /// <summary>
    /// The completion's run row was not written by this application alone, is not that completion's run, or was marked tampered (uac-r2
    /// access review F1): its status is not evidence that the evaluation completed, so nothing may be cancelled.
    /// </summary>
    internal const string RunTampered = "rules.undo.run_tampered";

    /// <summary>
    /// The completion Action is not verified and its source link is empty (task 405h; uac-r2, 2026-12-23): Dataverse empties it when the Action it came from
    /// is deleted. Read from the row alone, so it only chooses the words of the refusal.
    /// </summary>
    internal const string SourceActionDeleted = "rules.undo.source_action_deleted";

    /// <summary>What a person is told for <see cref="SourceActionDeleted"/>. True also for a link that was removed while that Action is still there.</summary>
    internal const string SourceActionDeletedDetail =
        "The earlier Action this one came from was deleted, or its link was removed, so this can't be undone here. " +
        "You can still open the Tasks it created and change them, or close those that can be closed, one by one.";

    /// <summary>What a person is told when the completion Action is not verified (<see cref="Core.ExecutorCodes.SealRefused"/>, task 405h).</summary>
    internal const string NotVerifiedDetail =
        "This can't be undone here: the rules engine cannot use the Action, because its record is not verified. Ask the rules administrator.";

    /// <summary>Every code, for the length test.</summary>
    internal static readonly IReadOnlyList<string> All = [NotEngineAction, Touched, EvaluationPending, RunTampered, SourceActionDeleted];
}

/// <summary>How an undo was decided.</summary>
internal enum UndoState
{
    /// <summary>Everything the completion created is engine-created and untouched: it may be cancelled (<see cref="UndoDecision.Rows"/>).</summary>
    Ready,

    /// <summary>Refused (<see cref="UndoDecision.Code"/>): nothing may be cancelled; <see cref="UndoDecision.Touched"/> names the rows a person changed.</summary>
    Refused,

    /// <summary>The completion's evaluation has not completed (review F1): undo cannot be decided yet; ask again once it has.</summary>
    Pending,
}

/// <summary>
/// The undo decision: the rows to cancel, or why not and which rows were touched. Ids only (ADR-015). <paramref name="Detail"/> is a fixed text for the
/// person, when the code has one.
/// </summary>
internal sealed record UndoDecision(UndoState State, IReadOnlyList<Guid> Rows, IReadOnlyList<Guid> Touched, string? Code = null, string? Detail = null);

/// <summary>
/// Undo of a completion (spaarke-rules-engine-r1 task 403; design 6.2 "Undo reopens"; FR-17): decides what a completion Action created that
/// may be cancelled. Only engine-created rows that nobody has touched since; when ANY row the completion created was touched, the whole undo
/// is refused and the touched rows are reported, never forced (the brief's escalation trigger). It writes nothing.
/// </summary>
/// <remarks>
/// <para><b>What a completion created.</b> The rows whose provenance stamp <c>sprk_sourceaction</c> is the completion Action (set by
/// <see cref="EngineEventCreator"/> on every engine row: the rows its evaluation created, such as the next renewal's Task). An untouched
/// claim-only row (<see cref="ClaimOnlyRow"/>, a recalculation's new-version claim) is left out: undo neither lists nor cancels it (task 413
/// D9), since releasing it would let the next evaluate create a duplicate. A <see cref="TaskMissedAction"/> child (<c>SYS.TASK.MISSED</c>, the
/// record that a deadline passed) is left out the same way, touched or not: it is a record of what happened, not something the completion
/// planned, so undoing a completion must neither list nor cancel it (#4365).</para>
/// <para><b>Untouched (fail closed).</b> A row is untouched only when it is engine-stamped (<see cref="EngineEventColumns.IsEngineStamped"/>), still
/// open (<c>statecode</c> Active), last modified by the identity that created it (<c>modifiedby</c> = <c>createdby</c>: a person's edit through a
/// form, Xrm, the due-date route or a confirmed proposal records the person), and carries no reschedule or reassign by-product (the app-only
/// person routes stamp <c>sprk_rescheduledby</c> / <c>sprk_reassignedby</c>), and is still filed under the Action that created it
/// (<c>sprk_regardingevent</c> = <c>sprk_sourceaction</c>: a re-file is a person's change even when an app-only restamp afterwards resets
/// <c>modifiedby</c>). Anything else, or a column that could not be read, is touched. Known limit: an app-only write after a person's edit
/// of another column hides that edit from <c>modifiedby</c> (the External SPA PATCH of a name or description, a later engine restamp); it is
/// seen only once task 404's per-field provenance (<c>sprk_fieldprovenance</c>) exists (hand-off to 404).</para>
/// <para><b>Not before the evaluation has completed (review F1).</b> Until the completion Action's <c>rules.evaluate</c> run is Completed,
/// what it will create is unknown, so the answer is <see cref="UndoState.Pending"/>, never an empty Ready. The run's status is believed only
/// from a row the application alone created and modified that is this completion's run (<see cref="RunRecorder.IsTrustedRunOf"/>); any other
/// row, or one the job marked tampered, is <see cref="UndoState.Refused"/> <see cref="UndoCodes.RunTampered"/> (uac-r2 access review F1).</para>
/// <para><b>The cancel write is not here.</b> Cancelling writes the status triple, whose one owner is <c>EventStateColumns</c> since issue
/// #3933 (PR #4009). The cancel waits on owner question Q-404-2 (the undo's run route, an all-or-nothing write, an SDK form of the owner;
/// <c>notes/owner-questions.md</c>); this decision is what that write asks first. The IP renewal
/// rows a completion raises through W3 (task 405) are the IP module's to undo.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the communication apply's undo
/// (<c>CommunicationCreateTaskApplyService</c>), which cancels its own Task with no touched check and no engine stamps. (2) Extension: that
/// undo is keyed on a communication's apply record, not on an Action's provenance, and must stay as it is. (3) Cost of doing nothing: an undone
/// completion leaves the next renewal it planned, or cancels a Task a person has since worked on.</para>
/// </remarks>
internal sealed class UndoService
{
    internal const string StateColumn = "statecode";
    internal const string CreatedByColumn = "createdby";
    internal const string ModifiedByColumn = "modifiedby";
    internal const string RescheduledByColumn = "sprk_rescheduledby";
    internal const string ReassignedByColumn = "sprk_reassignedby";

    /// <summary>The upper bound of rows one completion may have created (a block of tiers and its work items); more is refused as touched.</summary>
    internal const int MaxRows = 500;

    private readonly IGenericEntityService _dataverse;
    private readonly RunRecorder _runs;
    private readonly ILogger<UndoService> _logger;

    public UndoService(IGenericEntityService dataverse, RunRecorder runs, ILogger<UndoService> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>What undoing completion Action <paramref name="completionActionId"/> of right <paramref name="rightId"/> may cancel, or why nothing.</summary>
    internal async Task<UndoDecision> DecideAsync(Guid completionActionId, Guid rightId, CancellationToken ct)
    {
        if (completionActionId == Guid.Empty || rightId == Guid.Empty)
            throw new ArgumentException("The completion Action and its right are required.");

        var action = await ReadAsync(EngineEventColumns.Table + "id", completionActionId, 1, ct).ConfigureAwait(false);
        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (action.Count == 0)
            return new UndoDecision(UndoState.Refused, [], [], UndoCodes.NotEngineAction);
        var verdict = EngineRowSeal.VerifyAndLog(action[0], app, _logger, "undo");
        if (verdict.Reason == EngineRowSeal.SealMismatch && action[0].GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction) is null)
            return new UndoDecision(UndoState.Refused, [], [], UndoCodes.SourceActionDeleted, UndoCodes.SourceActionDeletedDetail);
        if (verdict.Verified is null)
        {
            return verdict.IsSealReason
                ? new UndoDecision(UndoState.Refused, [], [], Core.ExecutorCodes.SealRefused, UndoCodes.NotVerifiedDetail)
                : new UndoDecision(UndoState.Refused, [], [], UndoCodes.NotEngineAction);
        }

        // The completion's evaluation (the run CompletionActionEnqueuer enqueued: default pass) must be complete first. Its status is
        // believed only from a row this application alone wrote and that is this completion's run (uac-r2 access review F1).
        StoredRun? run;
        try
        {
            run = await _runs.ReadAsync(RunRecorder.RunIdFor(completionActionId, rightId, EvaluateActionJobHandler.DefaultPassKey), ct).ConfigureAwait(false);
        }
        catch (RulesRunRefusedException)
        {
            // A person's row of another job type at the run's id.
            run = new StoredRun(RulesRunStatus.Failed, null, null, RunIntegrity.Unverified);
        }

        if (run is null)
            return new UndoDecision(UndoState.Pending, [], [], UndoCodes.EvaluationPending);
        if (!RunRecorder.IsTrustedRunOf(run, completionActionId, rightId, EvaluateActionJobHandler.DefaultPassKey))
        {
            _logger.LogWarning("[RULES-UNDO] Undo of completion Action {ActionId} refused: its evaluation run row is not trusted ({Integrity}).",
                completionActionId, run.Integrity);
            return new UndoDecision(UndoState.Refused, [], [], UndoCodes.RunTampered);
        }

        if (!RunRecorder.IsComplete(run.Status))
            return new UndoDecision(UndoState.Pending, [], [], UndoCodes.EvaluationPending);

        // D9 (task 413): an untouched claim-only row is left out, so undo never releases a recalculation's claim (the next evaluate would
        // create a duplicate). A touched one stays in and is refused below as touched (fail closed). Task 405h: so does a row that is not verified, whatever
        // it says it is.
        var rows = await ReadAsync(EngineEventColumns.SourceAction, completionActionId, MaxRows + 1, ct).ConfigureAwait(false);
        var created = rows.Where(r => r.Id != completionActionId && !IsUntouchedClaimOnlyRow(r, app) && !IsTaskMissedRecord(r, app) && !IsRightNotice(r, app)).ToList();
        foreach (var row in created)
            EngineRowSeal.VerifyAndLog(row, app, _logger, "undo, a row the completion created");
        var touched = created.Count > MaxRows ? created.Select(r => r.Id).ToList() : created.Where(r => !IsUntouched(r, app)).Select(r => r.Id).ToList();
        if (touched.Count > 0)
        {
            _logger.LogWarning("[RULES-UNDO] Undo of completion Action {ActionId} refused: {Count} row(s) it created were changed since.",
                completionActionId, touched.Count);
            return new UndoDecision(UndoState.Refused, [], touched, UndoCodes.Touched);
        }

        return new UndoDecision(UndoState.Ready, created.Select(r => r.Id).ToList(), []);
    }

    /// <summary>Whether a stored row is engine-created, verified (task 405h) and untouched since (see the class remarks). Fail closed.</summary>
    internal static bool IsUntouched(Entity row, Guid app)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (EngineRowSeal.Verify(row, app).Verified is not { } verified)
            return false;

        var createdBy = row.GetAttributeValue<EntityReference>(CreatedByColumn)?.Id;
        var modifiedBy = row.GetAttributeValue<EntityReference>(ModifiedByColumn)?.Id;
        var filedUnder = row.GetAttributeValue<EntityReference>(EngineEventCreator.RegardingEventColumn)?.Id;
        return verified.SourceActionId is { } action && action != Guid.Empty && filedUnder == action
               && row.GetAttributeValue<OptionSetValue>(StateColumn)?.Value == 0
               && createdBy is { } creator && creator != Guid.Empty && modifiedBy == creator
               && row.GetAttributeValue<EntityReference>(RescheduledByColumn) is null
               && row.GetAttributeValue<EntityReference>(ReassignedByColumn) is null;
    }

    /// <summary>D9: a claim-only row (<see cref="ClaimOnlyRow"/>) nobody has touched, which undo neither lists nor cancels.</summary>
    internal static bool IsUntouchedClaimOnlyRow(Entity row, Guid app) =>
        EngineRowSeal.Verify(row, app).Verified is { } verified && ClaimOnlyRow.Is(verified) && IsUntouched(row, app);

    /// <summary>
    /// #4365: a "Task date passed" Action (<see cref="TaskMissedAction.TypeCode"/>, ordinal): a record of a missed deadline, never cancelled by an undo.
    /// Only a verified row's type code says so (task 405h).
    /// </summary>
    internal static bool IsTaskMissedRecord(Entity row, Guid app) =>
        EngineRowSeal.Verify(row, app).Verified is { } verified && string.Equals(verified.TypeCode, TaskMissedAction.TypeCode, StringComparison.Ordinal);

    /// <summary>
    /// Task 405d: a notice on a right (<see cref="RightNoticeKinds.IsNotice(VerifiedEngineRow)"/>), touched or not: its own caller made it and ends it, so an undo
    /// neither lists it nor is refused because of it. Only a verified row says so.
    /// </summary>
    internal static bool IsRightNotice(Entity row, Guid app) =>
        EngineRowSeal.Verify(row, app).Verified is { } verified && RightNoticeKinds.IsNotice(verified);

    private async Task<IReadOnlyList<Entity>> ReadAsync(string column, Guid value, int top, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table)
        {
            ColumnSet = new ColumnSet(EngineRowSeal.With(
            [
                StateColumn, CreatedByColumn, ModifiedByColumn, RescheduledByColumn, ReassignedByColumn, EngineEventCreator.RegardingEventColumn,
                .. ClaimOnlyRow.ReadColumns,
            ])),
            TopCount = top,
        };
        query.Criteria.AddCondition(column, ConditionOperator.Equal, value);
        return (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.ToList();
    }
}
