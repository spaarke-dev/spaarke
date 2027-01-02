using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

/// <summary>The stable codes of a completion record (ADR-015). Each fits <c>sprk_errorcode</c> (50 characters).</summary>
internal static class CompletionCodes
{
    /// <summary>The completed Task does not exist, or the engine identity cannot read it.</summary>
    internal const string TaskNotFound = "rules.completion.task_not_found";

    /// <summary>The completed Task is not an engine Task (<see cref="EngineEventColumns.IsEngineStamped"/>): it has no stamp to carry.</summary>
    internal const string NotEngineTask = "rules.completion.not_engine_task";

    /// <summary>The completed Task names no source Action to file the completion Action under.</summary>
    internal const string NoSourceAction = "rules.completion.no_source_action";

    /// <summary>The outcome records no completion Action (<c>CompletionActions.Decide</c> said why; the reason is not stored).</summary>
    internal const string RecordsNothing = "rules.completion.records_nothing";

    /// <summary>The completed Task has no type code (the column is not writer-only, so a person can clear it).</summary>
    internal const string NoTaskType = "rules.completion.no_task_type";

    /// <summary>
    /// uac-r2 409a K3: the Task's link to its source Action is not the engine's (<see cref="EngineTaskOrigin"/>: the Task was not created by this
    /// application, its intent key is not a CreateTask intent of that Action, or the Action does not exist).
    /// </summary>
    internal const string StampMismatch = "rules.completion.stamp_mismatch";

    /// <summary>
    /// Task 411c R3 (uac-r2 ruling C): the completed Task has no trusted engine right (<see cref="EngineEventColumns.ReadEngineRight"/>: no
    /// <c>sprk_engineright</c>, or not an engine row this application created for nobody). Nothing recorded; never another lookup in its place.
    /// </summary>
    internal const string EngineRightUntrusted = "rules.completion.engine_right_untrusted";

    /// <summary>Task 411c R3 (uac-r2 ruling C): the caller's right is not the completed Task's own engine right. Nothing recorded.</summary>
    internal const string RightMismatch = "rules.completion.right_mismatch";

    /// <summary>
    /// Task 405an: no Action holds the key, and a mark says that a person deleted the one that recorded this outcome under the same source Action. It is not recorded again: the same
    /// close or raise gives the same answer. Never final for IP before the entry for people is written with it (as <c>IpRenewalCompletionCodes.DeletedByPerson</c>).
    /// </summary>
    internal const string DeletedByPerson = "rules.completion.deleted_by_person";

    /// <summary>
    /// What a person who closes the Task again is told for <see cref="DeletedByPerson"/>. Kept beside the code, as <c>SourceDeletedAction.SourceLinkEmptyDetail</c> is.
    /// </summary>
    internal const string DeletedByPersonDetail =
        "The Task is closed. The Action that recorded its outcome was deleted by a person, so it is not recorded again and nothing further is planned from it. "
        + "Closing the Task again does not change this. Create the Tasks that are still needed by hand.";

    /// <summary>Task 405an: no Action holds the key, and whether a person deleted it could not be read, or the mark cannot be trusted. Nothing recorded; the caller retries.</summary>
    internal const string DeletedUnreadable = "rules.completion.deleted_unreadable";

    /// <summary>Task 408b-2: the Task does not have the close any more that is to be finished (<see cref="RecordedTaskOutcome.ExpectedClose"/>). Nothing recorded.</summary>
    internal const string OtherClose = "rules.completion.other_close";

    /// <summary>
    /// Task 408b-2: what the person left out at the close could not be read, or is not kept as the Action's own choice yet, so its evaluation is not submitted; the caller retries.
    /// </summary>
    internal const string ChoiceUnavailable = "rules.completion.choice_unavailable";

    /// <summary>Task 408b-2: the Task names a close with a list and Dataverse has no record of it. No answer has this code, only the log: every Task of the Action is created.</summary>
    internal const string CloseRecordGone = "rules.completion.close_record_gone";

    /// <summary>Every code: the length test, and the close's refusals that closing again does not help (task 409c).</summary>
    internal static readonly IReadOnlyList<string> All =
        [TaskNotFound, NotEngineTask, NoSourceAction, RecordsNothing, NoTaskType, StampMismatch, EngineRightUntrusted, RightMismatch, DeletedByPerson, DeletedUnreadable, OtherClose, ChoiceUnavailable, CloseRecordGone];
}

/// <summary>
/// The key of a completion Action's claim (IP fact contract 1.2.0 section 2.4; decision U-16): one completion Action per (right, completion
/// Action type code, period). The Task-close path and the IP module's <c>IpRenewalCompletion</c> raise (task 405) compute the same key, so
/// whichever records first holds it and the other records nothing new.
/// </summary>
internal static class CompletionActionKey
{
    /// <summary>The hashing scheme, part of the hashed text.</summary>
    internal const string Scheme = "spaarke.rules.completion-claim/1";

    /// <summary>
    /// <c>sha256:</c> and 64 lowercase hex digits over the canonical JSON of the scheme, the right, the code and the period, and of the period's mark when it has
    /// one (task 405ah, D3). Without a mark the text has no line for it, so the key is the one such rows were always stored under.
    /// </summary>
    internal static string For(Guid rightId, string actionTypeCode, int period, string? mark = null)
    {
        if (rightId == Guid.Empty)
            throw new ArgumentException("The right is required.", nameof(rightId));
        ArgumentException.ThrowIfNullOrWhiteSpace(actionTypeCode);
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        if (mark is not null && !CycleMemberKeys.IsMark(mark))
            throw new ArgumentException("The mark of the period is not one.", nameof(mark));

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("actionTypeCode", actionTypeCode);
            if (mark is not null)
                writer.WriteString("mark", mark);
            writer.WriteNumber("period", period);
            writer.WriteString("right", rightId.ToString("D", CultureInfo.InvariantCulture));
            writer.WriteString("scheme", Scheme);
            writer.WriteEndObject();
        }

        return ContentHash.OfCanonicalBytes(CanonicalJson.Canonicalize(buffer.WrittenMemory));
    }

    /// <summary>
    /// The run id under which one recorder (<paramref name="recorder"/>: a completed Task's id, or the IP raise's own id) holds
    /// <paramref name="key"/>: deterministic, so a repeated delivery of the SAME recorder resumes its own claim, and a different recorder of
    /// the same key is told the claim is someone else's.
    /// </summary>
    internal static Guid RunIdFor(string key, string recorder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(recorder);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(Scheme + "|run|" + key + "|" + recorder));
        return new Guid(hash.AsSpan(0, 16));
    }
}

/// <summary>
/// Task 411c-2: the stable codes of a TaskMissed record (<see cref="CompletionActionEnqueuer.RecordMissAsync"/>; ADR-015). Each fits
/// <c>sprk_errorcode</c> (50 characters).
/// </summary>
internal static class TaskMissedCodes
{
    /// <summary>The missed Task does not exist, or the engine identity cannot read it.</summary>
    internal const string TaskNotFound = "rules.task_missed.task_not_found";

    /// <summary>
    /// uac-r2 R3: the missed Task has no trusted engine right (<see cref="EngineEventColumns.ReadEngineRight"/>: not engine-stamped, not created by
    /// this application for nobody (K3), or no <c>sprk_engineright</c>). Nothing recorded; never <c>sprk_regardingipright</c> in its place.
    /// </summary>
    internal const string EngineRightUntrusted = "rules.task_missed.engine_right_untrusted";

    /// <summary>The Task is no longer open work, or its due date is no longer the one the miss was decided on (a person's edit since the read).</summary>
    internal const string NoLongerMissed = "rules.task_missed.no_longer_missed";

    /// <summary>The missed Task names no source Action to file the TaskMissed Action under.</summary>
    internal const string NoSourceAction = "rules.task_missed.no_source_action";

    /// <summary>The Task's link to its source Action is not the engine's (<see cref="EngineTaskOrigin"/>), so its creating version is unknown.</summary>
    internal const string StampMismatch = "rules.task_missed.stamp_mismatch";

    /// <summary>
    /// Owner decision W1 (2026-12-15): the Task's rule, read from the release by its stamped rule key and creating version, is a Watch. A watch
    /// item emits nothing until owner question Q-404-1 is answered. Not a fault.
    /// </summary>
    internal const string WatchHeld = "rules.task_missed.watch_held";

    /// <summary>
    /// The Task's rule could not be found in its stamped release (the release is not stored, is broken, or lacks the version): the TaskMissed
    /// Action is recorded anyway (fail toward alerting; only the release can hold one back) and this is logged at Warning.
    /// </summary>
    internal const string RuleUnresolved = "rules.task_missed.rule_unresolved";

    /// <summary>
    /// The rule is not in its stamped release at the Task's creating version, and the Task was re-stamped since (a recalculation moves the
    /// release and the version together): expected, recorded anyway, logged at Information (not a missing rule).
    /// </summary>
    internal const string RuleRestamped = "rules.task_missed.rule_restamped";

    /// <summary>The stamped release is not readable now (a file scan pending, or a read fault): nothing recorded; the caller retries.</summary>
    internal const string ReleaseUnavailable = "rules.task_missed.release_unavailable";

    /// <summary>
    /// The key of this miss is held by a row that is not this miss's own TaskMissed Action (not engine-stamped and app-created for nobody, another
    /// right, another parent, another type or another run). The holder is never read as recorded and never evaluated (Warning, counted); this
    /// miss's own Action is found by its run beside the key, or recorded beside it (<c>SquattedKeyOf</c>; E-1, uac-r2 pass 1 on 411c-2).
    /// </summary>
    internal const string ClaimUntrusted = "rules.task_missed.claim_untrusted";

    /// <summary>
    /// uac-r2 pass 2 on 411c-2: this miss's own TaskMissed Action exists (an engine row this application created for nobody, of this run, source
    /// Action and type) but about another right: the Task's <c>sprk_engineright</c> changed since it was recorded. Nothing new is recorded (one
    /// Action per miss; never a second one beside it), and nothing is evaluated: Warning, ids only.
    /// </summary>
    internal const string RightChanged = "rules.task_missed.right_changed";

    /// <summary>The one server create refused the TaskMissed Action and named no code of its own (it normally does: that code is returned).</summary>
    internal const string CreateRefused = "rules.task_missed.create_refused";

    /// <summary>
    /// Task 411c-3 (the K-1 residual, uac-r2 pass 1 on 411c-2): the missed Task's source Action has a CONFIRMED trusted right (an engine Action's
    /// own <c>sprk_engineright</c> under K3, or a person's Action's intact evaluate run agreeing with its link,
    /// <see cref="ActionPlanEvaluator.TrustedRightAsync"/>) that is not the Task's <c>sprk_engineright</c>: the Task's stamp was re-pointed. Nothing
    /// recorded (Warning, ids only). A source Action with no trusted right (a re-filed link, no run) never refuses (uac-r2 ruling 3).
    /// </summary>
    internal const string SourceRightMismatch = "rules.task_missed.source_right_mismatch";

    /// <summary>Task 411c-3: the source Action's trusted right could not be read now (a fault): nothing recorded; the caller retries.</summary>
    internal const string SourceRightUnavailable = "rules.task_missed.source_right_unavailable";

    /// <summary>Every code, for the length test.</summary>
    internal static readonly IReadOnlyList<string> All =
    [
        TaskNotFound, EngineRightUntrusted, NoLongerMissed, NoSourceAction, StampMismatch, WatchHeld, RuleUnresolved, RuleRestamped,
        ReleaseUnavailable, ClaimUntrusted, RightChanged, CreateRefused, SourceRightMismatch, SourceRightUnavailable,
    ];
}

/// <summary>
/// Task 411c-3 (H-1): why the evaluation of a TaskMissed Action was refused: its missed Task could not be named from trusted data (ADR-015;
/// each fits <c>sprk_errorcode</c>, 50). Only <see cref="Unavailable"/> is retried; the rest fail the run.
/// </summary>
internal static class TaskMissedRegardingCodes
{
    /// <summary>The TaskMissed Action is not an engine row this application created for nobody (K3) about the run's right, or it lacks its intent key, source Action or base date.</summary>
    internal const string ActionUntrusted = "rules.evaluate.missed_action_untrusted";

    /// <summary>No engine row of the Action's source Action, created by this application for nobody, is the Task its intent key names (deleted, or never the engine's).</summary>
    internal const string TaskNotFound = "rules.evaluate.missed_task_not_found";

    /// <summary>The missed Task is not engine-stamped, or has no <c>sprk_engineright</c> (K3).</summary>
    internal const string TaskUntrusted = "rules.evaluate.missed_task_untrusted";

    /// <summary>The missed Task's <c>sprk_engineright</c> is not the TaskMissed Action's.</summary>
    internal const string OtherRight = "rules.evaluate.missed_task_other_right";

    /// <summary>
    /// The Task named is not this miss: its due date is not the Action's base date, that date has not passed in its office (the sweep's own rule:
    /// due before the office-local date, at the run's instant), or it is neither open work nor closed as missed (an edited Action, or a Task
    /// finished since).
    /// </summary>
    internal const string NotMissed = "rules.evaluate.missed_task_not_missed";

    /// <summary>The missed Task has no trusted office time zone (<see cref="EngineEventColumns.ReadOfficeTimeZone"/>), so whether its date has passed is unknown.</summary>
    internal const string NoOfficeZone = "rules.evaluate.missed_task_no_zone";

    /// <summary>Not a refusal, logged at Information: the missed Task carries no block id (a cycle's Task, or the id cleared since), so nothing is regarded.</summary>
    internal const string NoBlock = "rules.evaluate.missed_task_no_block";

    /// <summary>
    /// The missed Task carries a block id, but the open-block reader did not keep it as a member (its intent key binds no creating version, its
    /// block id is not the one that version computes, or a remedy with no anchor): the reader's checks, asked once (<see cref="Rules.Evaluation.EngineOpenBlockReader"/>).
    /// </summary>
    internal const string Identity = "rules.evaluate.missed_task_identity";

    /// <summary>More than <see cref="TaskMissedRegarding.MaxCandidates"/> engine rows are filed under the source Action: none is named (fails closed).</summary>
    internal const string TooMany = "rules.evaluate.missed_task_too_many";

    /// <summary>The read faulted: retried.</summary>
    internal const string Unavailable = "rules.evaluate.missed_task_unavailable";

    /// <summary>
    /// The Task named is a watch item (member key <see cref="EngineEventWriter.WatchMemberKey"/>, as the open-block read verified it): under W1 a
    /// watch is never missed (the sweep gives <c>miss.watch_pending</c>; <see cref="CompletionActionEnqueuer.RecordMissAsync"/> holds a Watch
    /// rule's item), so an edited TaskMissed Action must not lapse one through evaluation (uac-r2 pass 2 on 411c-3).
    /// </summary>
    internal const string WatchHeld = "rules.evaluate.missed_task_watch_held";

    /// <summary>Every code, for the length test.</summary>
    internal static readonly IReadOnlyList<string> All =
        [ActionUntrusted, TaskNotFound, TaskUntrusted, OtherRight, NotMissed, NoOfficeZone, NoBlock, Identity, WatchHeld, TooMany, Unavailable];
}

/// <summary>
/// What <see cref="TaskMissedRegarding.ResolveAsync"/> read: the missed Task's id and whether it carries a block id, or the code that refuses the
/// evaluation. The block and member it is about are the open-block reader's classification of that Task (one owner of the identity checks).
/// </summary>
internal sealed record TaskMissedRegardingRead(Guid? TaskEventId, bool InBlock, string? Code)
{
    /// <summary>A refusal; never a Task.</summary>
    internal static TaskMissedRegardingRead Refused(string code) => new(null, false, code);

    /// <summary>
    /// The regarding for the planner, from the reader's classification of the missed Task (<paramref name="member"/>, null when the reader left it
    /// out), or the refusal code. A Task in no block (a cycle's Task) gives no regarding and no refusal. A watch item is refused
    /// (<see cref="TaskMissedRegardingCodes.WatchHeld"/>): the reader's member key is safe to ask, since the intent key binds it.
    /// Remove this refusal together with the recorder's W1 hold (<c>TaskMissedClass.Watch</c> in <see cref="CompletionActionEnqueuer.RecordMissAsync"/>)
    /// when Q-404-1 lands.
    /// </summary>
    internal (ActionRegarding? Regarding, string? Code) RegardingOf(EngineRegardedMember? member) =>
        !InBlock ? (null, null)
        : member is not { } m ? (null, TaskMissedRegardingCodes.Identity)
        : string.Equals(m.MemberKey, EngineEventWriter.WatchMemberKey, StringComparison.Ordinal) ? (null, TaskMissedRegardingCodes.WatchHeld)
        : (new ActionRegarding { BlockId = m.BlockId, MemberKey = m.MemberKey, Outcome = ContentCompletionOutcome.Missed }, null);
}

/// <summary>
/// Task 411c-3 (H-1): which Task a TaskMissed Action (<see cref="TaskMissedAction"/>) is about, so the evaluation can fire <c>on: missed</c>
/// remedies and the watch lapse (<see cref="EvaluationAction.Regarding"/>, the shape the planner reads: <c>DeadlineFamilyEvaluator.Remedies</c>,
/// <c>WatchEvaluator.Resolve</c>). From TRUSTED engine data only; nothing is planned from anything else.
/// </summary>
/// <remarks>
/// <para><b>The link.</b> The TaskMissed Action carries no member key or block id (411c-2). Its intent key is the identity stamp the creator set
/// once: <see cref="TaskMissedAction.KeyFor"/>(missed Task, due date), or that key, <c>~</c> and a random suffix beside a squatted key
/// (<see cref="CompletionActionEnqueuer.SquattedKeyOf"/>); its base date is the due date and its <c>sprk_sourceaction</c> is the missed Task's
/// source Action. So the missed Task is the engine row filed under that source Action, created by this application for nobody, whose key under
/// the base date IS that intent key (a hash over the Task's own id). No new column, and no create path changes.</para>
/// <para><b>Checks.</b> (1) The Action: K3 (<see cref="EngineEventColumns.ReadEngineRight"/>) and its right is the run's. (2) The Task: re-read
/// app-only (the candidates are filtered on the server to this application's own rows, so forged rows cannot crowd the page; more than
/// <see cref="MaxCandidates"/> refuses), K3 again in memory, on the same right. (3) It really was missed on that date (adversarial pass F1: the
/// Action's key, base date and source are not field-secured, E-1, so an edit could otherwise name any live Task of the right): its due date is the
/// Action's base date, that date has passed in the Task's office at the run's instant (the sweep's own rule, <c>MissDecision</c>: due before the
/// office-local date; no trusted zone refuses; uac-r2 pass 1 F1: a UTC date would open a Task due today in an office behind UTC), and it is open
/// work or closed with the Missed outcome the sweep's mark writes. The lookup also filters the due date on the server. (4) Its
/// block and member: the caller asks the open-block reader, which K3-checks the row, reads its creating version from its intent key and recomputes
/// its block id (<see cref="Rules.Evaluation.EngineOpenBlockReader"/>, the one owner of those checks); a Task the reader leaves out is refused
/// <see cref="TaskMissedRegardingCodes.Identity"/>. A Task with no block id gives no regarding and no refusal. Any failure refuses the evaluation
/// with a code (<see cref="TaskMissedRegardingCodes"/>); a read fault is retried.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="TaskMissedAction"/> (the key), the open-block reader
/// (the identity checks), <see cref="EngineTaskRow"/> (K3, open work). (2) Extension: it inverts the key beside it; the reader reads a right's
/// blocks, not one Task by its Action's key. (3) Cost of doing nothing: every TaskMissed Action evaluates with no regarding, so no
/// <c>on: missed</c> remedy or watch lapse ever fires (H-1).</para>
/// </remarks>
internal static class TaskMissedRegarding
{
    /// <summary>The most engine rows filed under one source Action that the lookup reads (a block's Tasks and claim rows: tens).</summary>
    internal const int MaxCandidates = 500;

    private static readonly string[] TaskColumns = EngineRowSeal.With(
        EventStateColumns.DueDate, EventStateColumns.StateCode, EventStateColumns.StatusCode, EngineEventColumns.ConfirmationState, EngineEventColumns.CompletionOutcome);

    /// <summary>
    /// The Task <paramref name="action"/> (a TaskMissed Action read with its intent key, source Action, base date and the K3 columns) is about, for
    /// <paramref name="rightId"/>, the run's verified right, at <paramref name="evaluatedAt"/>, the run's instant. Reads app-only; writes nothing;
    /// logs ids and codes only. A fault is <see cref="TaskMissedRegardingCodes.Unavailable"/> (Warning); the caller's cancellation propagates.
    /// </summary>
    internal static async Task<TaskMissedRegardingRead> ResolveAsync(
        IGenericEntityService dataverse, Entity action, Guid rightId, Instant evaluatedAt, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(logger);
        try
        {
            var app = await dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            if (EngineRowSeal.VerifyAndLog(action, app, logger, "TaskMissed Action").Verified is not { } own || own.RightId != rightId
                || KeyOf(own.IntentKey) is not { } key
                || own.SourceActionId is not { } source || source == Guid.Empty
                || own.BaseDate is not { } due)
            {
                return TaskMissedRegardingRead.Refused(TaskMissedRegardingCodes.ActionUntrusted);
            }

            var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(TaskColumns), TopCount = MaxCandidates + 1 };
            query.Criteria.AddCondition(EngineEventColumns.SourceAction, ConditionOperator.Equal, source);
            query.Criteria.AddCondition(EngineEventColumns.Source, ConditionOperator.Equal, EngineEventColumns.EngineSourceValue);
            query.Criteria.AddCondition(RunRecorder.CreatedByColumn, ConditionOperator.Equal, app);
            query.Criteria.AddCondition(RunRecorder.CreatedOnBehalfByColumn, ConditionOperator.Null);
            query.Criteria.AddCondition(RecordCreatorPersonColumn.LogicalName, ConditionOperator.Null);
            query.Criteria.AddCondition(EngineEventColumns.MemberKey, ConditionOperator.NotNull);
            query.Criteria.AddCondition(EventStateColumns.DueDate, ConditionOperator.On, due.ToDateTime(TimeOnly.MinValue));
            query.AddOrder($"{EngineEventColumns.Table}id", OrderType.Ascending);
            var rows = (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities
                       ?? throw new InvalidOperationException("The missed Task read answered no result.");
            if (rows.Count > MaxCandidates)
                return TaskMissedRegardingRead.Refused(TaskMissedRegardingCodes.TooMany);

            var task = rows.FirstOrDefault(r => r.Id != action.Id && r.Id != Guid.Empty
                                                && string.Equals(TaskMissedAction.KeyFor(r.Id, due), key, StringComparison.Ordinal));
            if (task is null)
                return TaskMissedRegardingRead.Refused(TaskMissedRegardingCodes.TaskNotFound);

            // What came back is verified (task 405h; the query's bound held in memory), then the same right as the Action.
            if (EngineRowSeal.VerifyAndLog(task, app, logger, "missed Task").Verified is not { RightId: { } taskRight } missed)
                return TaskMissedRegardingRead.Refused(TaskMissedRegardingCodes.TaskUntrusted);
            if (taskRight != rightId)
                return TaskMissedRegardingRead.Refused(TaskMissedRegardingCodes.OtherRight);

            // It really is this miss: due on the Action's base date, that date has passed in the Task's office (the sweep's rule), and not
            // finished otherwise since.
            if (EngineEventColumns.ReadOfficeTimeZone(task, app).Zone is not { } zone)
                return TaskMissedRegardingRead.Refused(TaskMissedRegardingCodes.NoOfficeZone);
            if (task.GetAttributeValue<DateTime?>(EventStateColumns.DueDate) is not { } taskDue || DateOnly.FromDateTime(taskDue) != due
                || LocalDate.FromDateOnly(due) >= evaluatedAt.InZone(zone).Date || !(EngineTaskRow.IsOpenWork(task) || IsClosedAsMissed(task)))
            {
                return TaskMissedRegardingRead.Refused(TaskMissedRegardingCodes.NotMissed);
            }

            var inBlock = !string.IsNullOrWhiteSpace(missed.BlockId);
            if (!inBlock)
            {
                logger.LogInformation("[RULES-MISSED] TaskMissed Action {ActionId}: its missed Task {TaskId} carries no block id ({Code}); nothing regarded.",
                    action.Id, task.Id, TaskMissedRegardingCodes.NoBlock);
            }

            return new TaskMissedRegardingRead(task.Id, inBlock, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("[RULES-MISSED] TaskMissed Action {ActionId}: its missed Task could not be read ({ExceptionType}, {Code}); retried.",
                action.Id, ex.GetType().Name, TaskMissedRegardingCodes.Unavailable);
            return TaskMissedRegardingRead.Refused(TaskMissedRegardingCodes.Unavailable);
        }
    }

    /// <summary>Closed with the Missed outcome: what the sweep's mark writes (<c>EngineEventWriter.MarkMissedAsync</c>).</summary>
    private static bool IsClosedAsMissed(Entity task) =>
        task.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)?.Value == EventStatusCode.Closed
        && task.GetAttributeValue<OptionSetValue>(EngineEventColumns.CompletionOutcome)?.Value == CompletionOutcomeChoice.Of(ContentCompletionOutcome.Missed);

    /// <summary>The (Task, due date) key an intent key holds: the key itself, or the key beside a squatted one (key, <c>~</c>, 32 hex digits).</summary>
    private static string? KeyOf(string? intentKey)
    {
        if (string.IsNullOrEmpty(intentKey))
            return null;
        var separator = intentKey.IndexOf(CompletionActionEnqueuer.SquattedKeySeparator);
        if (separator < 0)
            return intentKey;
        var suffix = intentKey.AsSpan(separator + 1);
        return separator > 0 && suffix.Length == 32 && Guid.TryParseExact(suffix, "N", out _) ? intentKey[..separator] : null;
    }
}

/// <summary>
/// H-4: why a completion Action's completed Task could not be named from trusted data (ADR-015; each fits <c>sprk_errorcode</c>, 50).
/// <see cref="ActionUntrusted"/> fails the run; <see cref="Unavailable"/> is retried; the Task-side codes (<see cref="TaskSide"/>) leave the
/// Action evaluated with no regarding, as before H-4 (uac-r2 pass 1 F2: a refusal there would drop every other rule its code triggers).
/// </summary>
internal static class CompletionRegardingCodes
{
    /// <summary>
    /// The completion Action is not an engine row this application created for nobody (K3) about the run's right, or it lacks its intent key or base
    /// date, or, unless its key is a renewal period's (<see cref="CompletionRegarding.IsPeriodKey"/>), its source Action.
    /// </summary>
    internal const string ActionUntrusted = "rules.evaluate.completion_action_untrusted";

    /// <summary>No engine row of the Action's source Action, created by this application for nobody and closed with an outcome, is the Task its intent key names.</summary>
    internal const string TaskNotFound = "rules.evaluate.completed_task_not_found";

    /// <summary>The completed Task is not engine-stamped, or has no <c>sprk_engineright</c> (K3).</summary>
    internal const string TaskUntrusted = "rules.evaluate.completed_task_untrusted";

    /// <summary>The completed Task's <c>sprk_engineright</c> is not the completion Action's (the Task was re-pointed since).</summary>
    internal const string OtherRight = "rules.evaluate.completed_task_other_right";

    /// <summary>
    /// The Task named is not this completion: it is not closed with the outcome the intent key binds (its status and <c>sprk_completionoutcome</c>,
    /// as the closure writes them), or its close date is not the Action's base date (re-opened, closed otherwise, or an edited Action).
    /// </summary>
    internal const string NotCompleted = "rules.evaluate.completed_task_not_completed";

    /// <summary>Not a refusal, logged at Information: the completed Task carries no block id (a cycle's Task), so nothing is regarded, as <c>CompletionActions.Decide</c>.</summary>
    internal const string NoBlock = "rules.evaluate.completed_task_no_block";

    /// <summary>
    /// The completed Task carries a block id, but the open-block reader did not keep it as a member (its intent key binds no creating version, its
    /// block id is not the one that version computes, or a remedy with no anchor): the reader's checks, asked once.
    /// </summary>
    internal const string Identity = "rules.evaluate.completed_task_identity";

    /// <summary>More than <see cref="CompletionRegarding.MaxCandidates"/> closed engine rows are filed under the source Action: none is named (fails closed).</summary>
    internal const string TooMany = "rules.evaluate.completed_task_too_many";

    /// <summary>The read faulted: retried.</summary>
    internal const string Unavailable = "rules.evaluate.completed_task_unavailable";

    /// <summary>Every code, for the length test.</summary>
    internal static readonly IReadOnlyList<string> All =
        [ActionUntrusted, TaskNotFound, TaskUntrusted, OtherRight, NotCompleted, NoBlock, Identity, TooMany, Unavailable];

    /// <summary>
    /// uac-r2 pass 1 F2: the final codes about the completed Task (not the Action): the Action is evaluated with no regarding (a counted
    /// Warning, <c>RulesEvaluationEvents.CompletionRegardingDropped</c>), so only its <c>on: outcome</c> remedies are lost.
    /// </summary>
    internal static readonly IReadOnlySet<string> TaskSide =
        new HashSet<string>(StringComparer.Ordinal) { TaskNotFound, TaskUntrusted, OtherRight, NotCompleted, Identity, TooMany };
}

/// <summary>
/// What <see cref="CompletionRegarding.ResolveAsync"/> read: the completed Task's id, whether it carries a block id and the outcome the Action's
/// intent key binds, or the code that refuses the evaluation. The block and member are the open-block reader's classification of that Task.
/// </summary>
internal sealed record CompletionRegardingRead(Guid? TaskEventId, bool InBlock, ContentCompletionOutcome? Outcome, string? Code)
{
    /// <summary>A refusal; never a Task.</summary>
    internal static CompletionRegardingRead Refused(string code) => new(null, false, null, code);

    /// <summary>
    /// The regarding for the planner, the one <c>CompletionActions.Decide</c> builds (block, member, the recorded outcome), from the reader's
    /// classification of the completed Task (<paramref name="member"/>, null when the reader left it out), or the refusal code. A Task in no block
    /// gives no regarding and no refusal (Decide gives none either).
    /// </summary>
    internal (ActionRegarding? Regarding, string? Code) RegardingOf(EngineRegardedMember? member) =>
        !InBlock || Outcome is not { } outcome ? (null, null)
        : member is not { } m ? (null, CompletionRegardingCodes.Identity)
        : (new ActionRegarding { BlockId = m.BlockId, MemberKey = m.MemberKey, Outcome = outcome }, null);
}

/// <summary>
/// H-4: which Task a completion Action (<see cref="CompletionActionEnqueuer.RecordAsync"/>) is about, and with which outcome, so its evaluation
/// carries the regarding <c>CompletionActions.Decide</c> builds (<see cref="EvaluationAction.Regarding"/>) and the release's <c>on: outcome</c>
/// remedies fire (<c>DeadlineFamilyEvaluator.Remedies</c>). From TRUSTED engine data only, as <see cref="TaskMissedRegarding"/> (H-1).
/// </summary>
/// <remarks>
/// <para><b>The link.</b> The completion Action carries no member key or block id. Its intent key is the identity stamp the creator set once:
/// <c>CompletionActions.ActionId</c>(completed Task, outcome, Action type code) (a renewal's is keyed on its period instead, and nothing is regarded: <see cref="IsPeriodKey"/>); its <c>sprk_sourceaction</c> is the
/// completed Task's source Action (where the Task is looked for, and used for nothing else) and its base date the completion date. So the completed Task is the engine row filed under that source Action,
/// created by this application for nobody, for which that hash over its own id, an outcome and the Action's type code IS the intent key. The
/// outcome is the one the hash binds, never a column a person writes.</para>
/// <para><b>Checks.</b> (1) The Action: K3 (<see cref="EngineEventColumns.ReadEngineRight"/>) and its right is the run's. (2) The Task: re-read
/// app-only (the candidates are filtered on the server to this application's own closed rows, so forged rows cannot crowd the page; more than
/// <see cref="MaxCandidates"/> refuses), K3 again in memory, on the same right. (3) It really is this completion: closed with that outcome (the
/// status and <c>sprk_completionoutcome</c> the closure writes) on the Action's base date (<c>ClosureService.StoredCloseDate</c>, the date the
/// closure records the Action with). (4) Its block and member: the caller asks the open-block reader (the one owner of those checks); a Task the
/// reader leaves out is <see cref="CompletionRegardingCodes.Identity"/>. A Task with no block id gives no regarding and no code. Any failure is
/// a code (<see cref="CompletionRegardingCodes"/>): an untrusted Action fails the run, a read fault is retried, and a Task-side code leaves the
/// Action evaluated with no regarding (uac-r2 pass 1 F2).</para>
/// <para><b>Which Actions.</b> The caller asks only for an Action the job trusts as the engine's (K3) whose type code is a completion Action code
/// of the run's release catalog (<see cref="IsCompletionCode"/>). Today the only engine Actions enqueued for evaluation are completion and
/// TaskMissed Actions (<c>EvaluateActionProducerGuardTests</c>).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="TaskMissedRegarding"/> (the same shape for a TaskMissed
/// Action), <c>CompletionActions.ActionId</c> (the key it inverts), the open-block reader (the identity checks), <c>ClosureService.StoredCloseDate</c>
/// (the close date). (2) Extension: TaskMissed's key binds a due date and its checks are the sweep's "missed"; this key binds an outcome and its
/// checks are the closure's, so it sits beside it and shares the reader and the record shape. (3) Cost of doing nothing: every completion Action
/// evaluates with no regarding, so no <c>on: outcome</c> remedy ever fires (H-4).</para>
/// </remarks>
internal static class CompletionRegarding
{
    /// <summary>The most closed engine rows filed under one source Action that the lookup reads (a block's closed Tasks: tens).</summary>
    internal const int MaxCandidates = 500;

    /// <summary>The outcomes a completion Action records (<c>CompletionActions.Decide</c> records none for Missed or NotApplicable).</summary>
    private static readonly ContentCompletionOutcome[] RecordedOutcomes =
        [.. Enum.GetValues<ContentCompletionOutcome>().Where(o => o is not (ContentCompletionOutcome.Missed or ContentCompletionOutcome.NotApplicable))];

    private static readonly string[] TaskColumns = EngineRowSeal.With(
        EventStateColumns.StatusCode, EngineEventColumns.CompletionOutcome, EventStateColumns.CompletedDate, EngineEventColumns.FieldProvenance);

    /// <summary>
    /// Whether <paramref name="typeCode"/> is a completion Action code of <paramref name="catalog"/>: some Task type records it, by an outcome or as
    /// its notPayableAction (task 405ad).
    /// </summary>
    internal static bool IsCompletionCode(CatalogSet catalog, string? typeCode)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return !string.IsNullOrWhiteSpace(typeCode)
               && catalog.TaskTypes.Any(t => t.RecordedActionCodes.Contains(typeCode, StringComparer.Ordinal));
    }

    /// <summary>
    /// Whether <paramref name="key"/> is <see cref="CompletionActionKey.For"/> of this right and type for a period IP can hold (1 to
    /// <see cref="Spaarke.Dataverse.Ip.IpRenewalRowId.MaxPeriod"/>): without a mark, or with one of <paramref name="marks"/>, the ids of the closings in this right's
    /// chain (task 405ah, D7).
    /// </summary>
    internal static bool IsPeriodKey(string key, Guid rightId, string typeCode, IReadOnlyCollection<string>? marks = null) =>
        new string?[] { null }.Concat(marks ?? []).Any(mark => Enumerable.Range(1, Spaarke.Dataverse.Ip.IpRenewalRowId.MaxPeriod)
            .Any(period => string.Equals(CompletionActionKey.For(rightId, typeCode, period, mark), key, StringComparison.Ordinal)));

    /// <summary>
    /// The Task <paramref name="action"/> (a completion Action of type <paramref name="typeCode"/>, read with its intent key, source Action, base
    /// date and the K3 columns) is about, and its outcome, for <paramref name="rightId"/>, the run's verified right. Reads app-only; writes nothing;
    /// logs ids and codes only. A fault is <see cref="CompletionRegardingCodes.Unavailable"/> (Warning); the caller's cancellation propagates.
    /// </summary>
    internal static async Task<CompletionRegardingRead> ResolveAsync(
        IGenericEntityService dataverse, Entity action, string typeCode, Guid rightId, ILogger logger, CancellationToken ct, SourceDeletedAction? sourceDeleted = null)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(action);
        ArgumentException.ThrowIfNullOrWhiteSpace(typeCode);
        ArgumentNullException.ThrowIfNull(logger);

        // Task 405h: the run's own answer for an Action whose source Action was deleted. The same checks of right, key and date; it is a renewal period's
        // Action or nothing, so no Task is looked for.
        if (sourceDeleted is not null)
        {
            if (sourceDeleted.EventId == action.Id && sourceDeleted.RightId == rightId && sourceDeleted.BaseDate is not null
                && sourceDeleted.IntentKey is { Length: > 0 } period && IsPeriodKey(period, rightId, typeCode))
            {
                return new CompletionRegardingRead(null, InBlock: false, null, null);
            }

            return CompletionRegardingRead.Refused(CompletionRegardingCodes.ActionUntrusted);
        }

        try
        {
            var app = await dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            if (EngineRowSeal.VerifyAndLog(action, app, logger, "completion Action").Verified is not { } own || own.RightId != rightId
                || own.IntentKey is not { Length: > 0 } key
                || own.BaseDate is not { } baseDate)
            {
                return CompletionRegardingRead.Refused(CompletionRegardingCodes.ActionUntrusted);
            }

            // Task 405b: an Action keyed on a renewal period names no Task by its key, and a cycle's Task is in no block: nothing is regarded. Asked
            // before the source Action is required (uac-r2, 2026-12-23): the source Action only says where to look for the Task, so the next period is
            // planned from the verified row's right, key (which binds right, type code and period) and date.
            if (IsPeriodKey(key, rightId, typeCode))
            {
                logger.LogInformation("[RULES-COMPLETION] Completion Action {ActionId}: keyed on a renewal period ({Code}); nothing regarded.",
                    action.Id, CompletionRegardingCodes.NoBlock);
                return new CompletionRegardingRead(null, InBlock: false, null, null);
            }

            if (own.SourceActionId is not { } source || source == Guid.Empty)
                return CompletionRegardingRead.Refused(CompletionRegardingCodes.ActionUntrusted);

            var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(TaskColumns), TopCount = MaxCandidates + 1 };
            query.Criteria.AddCondition(EngineEventColumns.SourceAction, ConditionOperator.Equal, source);
            query.Criteria.AddCondition(EngineEventColumns.Source, ConditionOperator.Equal, EngineEventColumns.EngineSourceValue);
            query.Criteria.AddCondition(RunRecorder.CreatedByColumn, ConditionOperator.Equal, app);
            query.Criteria.AddCondition(RunRecorder.CreatedOnBehalfByColumn, ConditionOperator.Null);
            query.Criteria.AddCondition(RecordCreatorPersonColumn.LogicalName, ConditionOperator.Null);
            query.Criteria.AddCondition(EngineEventColumns.CompletionOutcome, ConditionOperator.NotNull);
            query.AddOrder($"{EngineEventColumns.Table}id", OrderType.Ascending);
            var rows = (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities
                       ?? throw new InvalidOperationException("The completed Task read answered no result.");
            if (rows.Count > MaxCandidates)
                return CompletionRegardingRead.Refused(CompletionRegardingCodes.TooMany);

            Entity? task = null;
            var outcome = default(ContentCompletionOutcome);
            foreach (var row in rows)
            {
                if (row.Id == action.Id || row.Id == Guid.Empty)
                    continue;
                var id = row.Id.ToString("D", CultureInfo.InvariantCulture);
                foreach (var candidate in RecordedOutcomes)
                {
                    if (string.Equals(CompletionActions.ActionId(id, candidate, typeCode), key, StringComparison.Ordinal))
                    {
                        (task, outcome) = (row, candidate);
                        break;
                    }
                }

                if (task is not null)
                    break;
            }

            if (task is null)
                return CompletionRegardingRead.Refused(CompletionRegardingCodes.TaskNotFound);

            // What came back is verified (task 405h; the query's bound held in memory), then the same right as the Action.
            if (EngineRowSeal.VerifyAndLog(task, app, logger, "completed Task").Verified is not { RightId: { } taskRight } completed)
                return CompletionRegardingRead.Refused(CompletionRegardingCodes.TaskUntrusted);
            if (taskRight != rightId)
                return CompletionRegardingRead.Refused(CompletionRegardingCodes.OtherRight);

            // It really is this completion: closed with the outcome the key binds (status and outcome as the closure writes them), on the date the
            // closure recorded the Action with.
            var choice = CompletionOutcomeChoice.Of(outcome);
            var status = task.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)?.Value;
            if (status != EngineEventWriter.ClosureStatusFor(choice)
                || task.GetAttributeValue<OptionSetValue>(EngineEventColumns.CompletionOutcome)?.Value != choice
                || Closures.ClosureService.StoredCloseDate(task, status.Value) != baseDate)
            {
                return CompletionRegardingRead.Refused(CompletionRegardingCodes.NotCompleted);
            }

            var inBlock = !string.IsNullOrWhiteSpace(completed.BlockId);
            if (!inBlock)
            {
                logger.LogInformation("[RULES-COMPLETION] Completion Action {ActionId}: its completed Task {TaskId} carries no block id ({Code}); nothing regarded.",
                    action.Id, task.Id, CompletionRegardingCodes.NoBlock);
            }

            return new CompletionRegardingRead(task.Id, inBlock, outcome, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("[RULES-COMPLETION] Completion Action {ActionId}: its completed Task could not be read ({ExceptionType}, {Code}); retried.",
                action.Id, ex.GetType().Name, CompletionRegardingCodes.Unavailable);
            return CompletionRegardingRead.Refused(CompletionRegardingCodes.Unavailable);
        }
    }
}

/// <summary>
/// Task 411c-2: the system Action a passed deadline records (design 8.3, FR-21: <c>TaskMissed</c>; catalog <c>GENERIC.json</c>), and the key of its
/// claim: one per (Task, due date), so a re-run of the same miss holds the same claim and a due date that moved and passed again is a new one.
/// </summary>
internal static class TaskMissedAction
{
    /// <summary>The Action type code (an identifier, never shown: the catalog labels it "Task date passed").</summary>
    internal const string TypeCode = "SYS.TASK.MISSED";

    /// <summary>The row's name, the catalog label of <see cref="TypeCode"/> (owner 2026-12-14: nothing a user sees says "missed").</summary>
    internal const string Name = "Task date passed";

    /// <summary>The hashing scheme, part of the hashed text.</summary>
    internal const string Scheme = "spaarke.rules.task-missed/1";

    /// <summary><c>sha256:</c> and 64 lowercase hex digits over the canonical JSON of the scheme, the Task and the due date.</summary>
    internal static string KeyFor(Guid taskId, DateOnly dueDate)
    {
        if (taskId == Guid.Empty)
            throw new ArgumentException("The Task is required.", nameof(taskId));

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("dueDate", dueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            writer.WriteString("scheme", Scheme);
            writer.WriteString("task", taskId.ToString("D", CultureInfo.InvariantCulture));
            writer.WriteEndObject();
        }

        return ContentHash.OfCanonicalBytes(CanonicalJson.Canonicalize(buffer.WrittenMemory));
    }

    /// <summary>
    /// Whether the rule that created a Task is a Watch, from TRUSTED engine data only (uac-r2 R3): <paramref name="read"/> is the Task's stamped
    /// release, <paramref name="ruleKey"/> its stamped rule key and <paramref name="creatingVersion"/> the version its intent key binds
    /// (<see cref="EngineTaskOrigin.OwnVersionOf"/>; recalculation re-stamps the version, never the intent key). Never a person-writable column.
    /// </summary>
    internal static TaskMissedClass ClassOf(ReleaseContentRead read, string ruleKey, int creatingVersion)
    {
        ArgumentNullException.ThrowIfNull(read);
        switch (read.State)
        {
            case ReleaseContentState.Found when read.Content is { } content:
                var rule = content.Rules.FirstOrDefault(r =>
                    string.Equals(r.Document.RuleKey, ruleKey, StringComparison.Ordinal) && r.Document.Version == creatingVersion);
                return rule is null ? TaskMissedClass.Unresolved
                    : rule.Document.RuleType == RuleType.Watch ? TaskMissedClass.Watch
                    : TaskMissedClass.Deadline;
            case ReleaseContentState.Pending:
                return TaskMissedClass.Unavailable;
            default:
                return TaskMissedClass.Unresolved;
        }
    }
}

/// <summary>What the release says a missed Task is (<see cref="TaskMissedAction.ClassOf"/>).</summary>
internal enum TaskMissedClass
{
    /// <summary>A rule that is not a Watch (a deadline family member, a cycle's Task): it records a TaskMissed Action.</summary>
    Deadline,

    /// <summary>A Watch rule's item: nothing is recorded (owner decision W1, until Q-404-1).</summary>
    Watch,

    /// <summary>The rule is not in the stamped release, or the release cannot stand behind an answer: recorded anyway (toward alerting).</summary>
    Unresolved,

    /// <summary>The release cannot be read now: retry.</summary>
    Unavailable,
}

/// <summary>
/// Task 411c-2: one miss the sweep decided, given to <see cref="CompletionActionEnqueuer.RecordMissAsync"/>. Ids and a date only (ADR-015).
/// </summary>
/// <param name="TaskEventId">The missed Task. Everything else (its right, stamps, source Action, rule) is read from the row, K3-checked.</param>
/// <param name="DueDate">The due date the miss was decided on; a row whose due date moved since is not recorded.</param>
/// <param name="RunId">The miss's run (<c>MissRunId.For</c>(Task, due date)): the TaskMissed Action's run, so a re-run of the same miss resumes its claim.</param>
internal sealed record MissedTask(Guid TaskEventId, DateOnly DueDate, Guid RunId);

/// <summary>A Task outcome as recorded, given to <see cref="CompletionActionEnqueuer"/>. Ids, a code and a date only (ADR-015).</summary>
/// <param name="RightId">The right the caller says the Task is about: a cross-check only (task 411c R3, uac-r2 ruling C). The key's right and the
/// evaluation's right are the completed Task's own <c>sprk_engineright</c>; a caller's right that is not it records nothing.</param>
/// <param name="TaskEventId">The completed Task's <c>sprk_event</c> row. Its type code, block, member and stamps are read from the row.</param>
/// <param name="Outcome">The catalog outcome recorded.</param>
/// <param name="CompletionDate">The completion date (the completion Action's base date).</param>
/// <param name="Cause">How the Task was closed: only a person's close records a completion Action.</param>
/// <param name="Period">The period the Task is for (a renewal's period number), when it is periodic: the key's period.</param>
internal sealed record RecordedTaskOutcome(
    Guid RightId, Guid TaskEventId, ContentCompletionOutcome Outcome, LocalDate CompletionDate, CompletionCause Cause, int? Period = null)
{
    /// <summary>
    /// Task 409c (adversarial review F1): the source Action a person's close checked the caller against. When set, a Task whose source link no
    /// longer names it at the time of recording (re-pointed natively between the check and the record) records nothing
    /// (<see cref="CompletionCodes.StampMismatch"/>). Null for the app-only callers, which check no caller.
    /// </summary>
    public required Guid? ExpectedSourceAction { get; init; }

    /// <summary>
    /// Task 408b-2: the close that is finished. When set, a Task that has another close, or none, in the read its Action is recorded from records nothing (<see cref="CompletionCodes.OtherClose"/>).
    /// Null for a close that was written just now and for a person's repeat, which compares the date itself.
    /// </summary>
    public TaskCloseRecord? ExpectedClose { get; init; }
}

/// <summary>Whether the completion Action of a close can still be recorded (<see cref="CompletionActionEnqueuer.LookAheadAsync"/>). <see cref="Unavailable"/> is the default on purpose.</summary>
internal enum CompletionStanding
{
    /// <summary>It could not be read. The same question may be asked again.</summary>
    Unavailable = 0,

    /// <summary>The close records no Action.</summary>
    NothingToRecord,

    /// <summary>The engine's own Action has the key.</summary>
    Recorded,

    /// <summary>A row has the key that is not verified as the engine's. Nothing can be recorded under it, and it is no Action of the close either.</summary>
    HeldUnverified,

    /// <summary>No row has it, and a person deleted the Action that had it.</summary>
    DeletedByPerson,

    /// <summary>No row has it and none was deleted: a close would record it.</summary>
    Free,
}

/// <summary>What a close of a Task would record.</summary>
/// <param name="Standing">Whether it can still be recorded.</param>
/// <param name="Action">The Action, with an id no row has: the one a plan is made with before the Action exists. Null when the close records none.</param>
/// <param name="RecordedId">The Action that is there, only for <see cref="CompletionStanding.Recorded"/>.</param>
internal sealed record CompletionLookAhead(CompletionStanding Standing, EvaluationAction? Action, Guid? RecordedId = null);

/// <summary>
/// Task 405b part 2: a renewal period's recorded outcome, given to <see cref="CompletionActionEnqueuer.RecordPeriodAsync"/>. Ids, a code and a date only
/// (ADR-015).
/// </summary>
/// <param name="SourceActionId">The Action the completion Action is filed under: the one whose run raised the period.</param>
/// <param name="RightId">The period's right, verified by the caller.</param>
/// <param name="Period">The period, which the key carries.</param>
/// <param name="ActionTypeCode">The completion Action type code (<see cref="CompletionActionEnqueuer.ResolvePeriodActionAsync"/>).</param>
/// <param name="BaseDate">The completion Action's base date.</param>
/// <param name="Stamp">The provenance of the rule that raised the period.</param>
/// <param name="Recorder">Who records it, the same text on every delivery, so a repeat resumes its own claim.</param>
internal sealed record RenewalPeriodCompletion(
    Guid SourceActionId, Guid RightId, int Period, string ActionTypeCode, LocalDate BaseDate, EngineEventStamp Stamp, string Recorder)
{
    /// <summary>
    /// Task 405ad: the outcome settles a statement that the period was closed by mistake. The Action of that type may be recorded already, by the close or by an
    /// earlier outcome; its evaluation is submitted all the same (<see cref="CompletionActionEnqueuer.RecordPeriodAsync"/>).
    /// </summary>
    internal bool SettlesMistake { get; init; }

    /// <summary>
    /// Task 405an: with <see cref="SettlesMistake"/>, when the true outcome was decided: the proven time of its Decision Record, to the second. Null when it cannot be read.
    /// </summary>
    internal Instant? SettledAt { get; init; }
}

/// <summary>The completion Action type of a renewal period's outcome, or why there is none (<see cref="RenewalPeriodCodes"/>).</summary>
internal sealed record RenewalPeriodAction(string? TypeCode, string? Code, bool Retry);

/// <summary>The stable codes of <see cref="CompletionActionEnqueuer.ResolvePeriodActionAsync"/> (ADR-015). Each fits <c>sprk_errorcode</c> (50 characters).</summary>
internal static class RenewalPeriodCodes
{
    /// <summary>The rule's release cannot be read now: retry.</summary>
    internal const string ReleaseUnavailable = "rules.renewal_period.release_unavailable";

    /// <summary>The release does not name the rule, its due Task type, or a completion Action for the outcome. Nothing recorded.</summary>
    internal const string ActionUnresolved = "rules.renewal_period.action_unresolved";

    /// <summary>Every code, for the length test.</summary>
    internal static readonly IReadOnlyList<string> All = [ReleaseUnavailable, ActionUnresolved];
}

/// <summary>How a completion record ended.</summary>
internal enum CompletionRecordState
{
    /// <summary>The completion Action was recorded by this recorder and its evaluation enqueued.</summary>
    Enqueued,

    /// <summary>Another recorder already holds the key (an earlier Task close, or the IP raise): nothing new recorded, nothing enqueued.</summary>
    AlreadyRecorded,

    /// <summary>The outcome records no completion Action.</summary>
    NothingToRecord,

    /// <summary>
    /// Refused for good (<see cref="CompletionRecordResult.Code"/>): a record's own refusal (<see cref="CompletionCodes"/>,
    /// <see cref="TaskMissedCodes"/>) or a claim holder that is not verified.
    /// </summary>
    Refused,

    /// <summary>
    /// The one server create refused the completion Action (a record number collision, an owner an administrator can set), a check of it faulted, or the
    /// claim was held and its holder is gone: nothing recorded; the caller retries.
    /// </summary>
    Unavailable,
}

/// <summary>The result: state, code and the completion Action's row (recorded or holding the key).</summary>
internal sealed record CompletionRecordResult(CompletionRecordState State, string? Code = null, Guid? ActionEventId = null);

/// <summary>
/// Completion Actions (spaarke-rules-engine-r1 task 403; design 8.8; FR-07, FR-18; decision U-16): a recorded Task outcome becomes the
/// completion Action its Task type declares (<c>CompletionActions.Decide</c>), recorded once as an engine <c>sprk_event</c> Action row under the
/// keyed claim (<see cref="CompletionActionKey"/>), and <c>rules.evaluate</c> is enqueued for it once.
/// </summary>
/// <remarks>
/// <para><b>Once.</b> The Action row's intent key IS the key (right, Action type code, period), or, for a Task with no period, the
/// completion Action id <c>Decide</c> computes from the Task, the outcome and the code. The create is the atomic claim (alternate key
/// <c>sprk_event_intentkey</c>). A second record of the same key by ANOTHER recorder (the IP module's <c>IpRenewalCompletion</c> raise after
/// the Task close, or the reverse) finds the claim held and records nothing. A repeated delivery of the SAME recorder resumes its own claim
/// and enqueues again; the evaluation job is once per run (its run id and idempotency key are deterministic over the Action and the right),
/// so the Action is evaluated once. Known limits (review K1): a recorder that dies between its create and its submit and is never retried
/// leaves its Action unevaluated (another recorder of the key enqueues nothing: "records nothing new"); and the Action row's
/// <c>sprk_runid</c> is the recorder's synthetic id (<see cref="CompletionActionKey.RunIdFor"/>), with no <c>sprk_processingjob</c> run behind it.</para>
/// <para><b>Deleted by a person</b> (task 405an; uac-r2 2026-12-27). The claim, then the mark, then the create: when no row holds the key, the mark of a deleted outcome is asked
/// (<see cref="DeletedOutcomeAsync"/>) and nothing is recorded again. Never the other way round: an outcome recorded again has a claim, whatever an older mark says. The mark holds the
/// source Action, so a Task or a period under a new Action records its own. What a true outcome passes: <see cref="RecordPeriodAsync"/>.</para>
/// <para><b>Rows and identity.</b> The Action is filed under the completed Task's source Action (uac-r2 condition C4: the one parent an engine
/// row is filed under) and carries the completed Task's rule stamps (the rule whose Task recorded it). App-only, background (PersonLessWriters:
/// no person is recorded; the person who closed the Task is the closing route's to record, task 409).</para>
/// <para><b>What a person left out</b> (task 408b-2). When the Task names a close with a list, <see cref="RecordAsync"/> reads the record of that close before the claim and writes the Action's choice row
/// directly before the submit, whoever asks and however often; only then the evaluation is submitted, and only after that the record says so. A record that cannot be read now, or a row that is not
/// kept, submits nothing. No other method of this class does any of it: a period and a miss have no list.</para>
/// <para><b>Renewal periods (task 405b).</b> <see cref="RecordPeriodAsync"/> records a period's completion Action when no Task close did, under the same
/// key and through the same claim and enqueue. IP's own state of the period is recorded first (the W5 outcome before a close's record; IP's row before
/// the intake's).</para>
/// <para><b>Not here.</b> The Task close itself (status triple through <c>EventStateColumns</c>; waits on owner question Q-404-1); the facts a confirm close collects and the
/// Action's regarding member, which the evaluation job does not read yet (hand-off to 409 and 401).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>CompletionActions.Decide</c> (pure decision),
/// <see cref="IEngineEventCreator"/> (the engine create and claim), <see cref="EvaluateActionJobHandler.CreateJob"/> and
/// <see cref="JobSubmissionService"/> (the job). (2) Extension: this composes them; none records an Action from a Task outcome. A new commit
/// service was not built (U-01). (3) Cost of doing nothing: a completed renewal never plans the next period (FR-07).</para>
/// <para><b>TaskMissed (task 411c-2; design 8.3, FR-21).</b> <see cref="RecordMissAsync"/> records the system Action a passed deadline
/// declares (<see cref="TaskMissedAction"/>) through the same claim and the same enqueue, so the engine has one path from a Task's outcome to an
/// evaluated engine Action (no second create site, no second evaluate producer). Its only caller is the miss sweep (ArchTest
/// <c>EvaluateActionProducerGuardTests</c>). Deadlines only (owner decision W1): a Watch rule's item records nothing until Q-404-1. The right is
/// the missed Task's own <c>sprk_engineright</c> after K3, never another lookup.</para>
/// </remarks>
internal sealed class CompletionActionEnqueuer
{
    private readonly IGenericEntityService _dataverse;
    private readonly IEngineEventCreator _creator;
    private readonly JobSubmissionService _jobs;
    private readonly ReleaseRulesReader _releases;
    private readonly ActionPlanEvaluator _rights;
    private readonly RunRecorder _runs;
    private readonly ILogger<CompletionActionEnqueuer> _logger;

    public CompletionActionEnqueuer(
        IGenericEntityService dataverse, IEngineEventCreator creator, JobSubmissionService jobs, ReleaseRulesReader releases,
        ActionPlanEvaluator rights, RunRecorder runs, ILogger<CompletionActionEnqueuer> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _creator = creator ?? throw new ArgumentNullException(nameof(creator));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _releases = releases ?? throw new ArgumentNullException(nameof(releases));
        _rights = rights ?? throw new ArgumentNullException(nameof(rights));
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Test seam: a release's verified content by its id (production: <see cref="ReleaseRulesReader.ReadReleaseContentAsync"/>).</summary>
    internal Func<string, CancellationToken, Task<ReleaseContentRead>>? ReleaseSource { get; init; }

    /// <summary>
    /// Test seam (task 411c-3): a person's Action's trusted right (production: <see cref="ActionPlanEvaluator.TrustedRightAsync"/>, its intact
    /// evaluate run agreeing with its link). An engine Action's is never asked here: it is its own <c>sprk_engineright</c> under K3.
    /// </summary>
    internal Func<Guid, CancellationToken, Task<ActionTrustedRight>>? TrustedRightSource { get; init; }

    /// <summary>Records the completion Action <paramref name="outcome"/> declares under <paramref name="catalog"/>, and enqueues its evaluation.</summary>
    internal async Task<CompletionRecordResult> RecordAsync(RecordedTaskOutcome outcome, CatalogSet catalog, string correlationId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        if (outcome.RightId == Guid.Empty || outcome.TaskEventId == Guid.Empty)
            throw new ArgumentException("The right and the Task are required.", nameof(outcome));

        var task = await ReadRowAsync(outcome.TaskEventId, TaskCloseRecord.Columns, ct).ConfigureAwait(false);
        if (task is null)
            return new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.TaskNotFound);
        if (!EngineEventColumns.IsEngineStamped(task))
            return new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.NotEngineTask);

        // Task 408b-2: what is finished is that close, not one the Task has instead.
        var close = TaskCloseRecord.Of(task);
        if (outcome.ExpectedClose is { } finished && finished != close)
        {
            _logger.LogWarning("[RULES-COMPLETION] Task {TaskId}: it does not have the close any more that is finished ({Code}); nothing recorded.", outcome.TaskEventId, CompletionCodes.OtherClose);
            return new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.OtherClose);
        }

        // Task 409c (review F1): the Action the close checked the caller against must still be the one this records under. Asked of the row as it is,
        // so a changed one keeps this code; it only refuses.
        if (outcome.ExpectedSourceAction is { } expected && !EngineEventColumns.StillNames(task, expected, right: null))
        {
            _logger.LogWarning("[RULES-COMPLETION] Task {TaskId}: its source Action changed after the caller was checked ({Code}); nothing recorded.",
                outcome.TaskEventId, CompletionCodes.StampMismatch);
            return new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.StampMismatch);
        }

        // Task 405h: the Task's stamps go onto the completion Action, so they are read from the verified row only.
        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var verdict = EngineRowSeal.VerifyAndLog(task, app, _logger, "completion");
        if (verdict.Verified is not { } own)
        {
            _logger.LogWarning("[RULES-COMPLETION] Task {TaskId}: its rules marking is not the engine's ({Reason}); nothing recorded.", outcome.TaskEventId, verdict.Reason);
            return new CompletionRecordResult(CompletionRecordState.Refused, verdict.IsSealReason ? ExecutorCodes.SealRefused : CompletionCodes.StampMismatch);
        }

        // Review F1: a blank code is a refusal, never an exception from Decide.
        if (own.TypeCode is null)
            return new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.NoTaskType);

        if (ActionOf(own, outcome.Outcome, outcome.CompletionDate, outcome.Cause, catalog) is not { } action)
            return new CompletionRecordResult(CompletionRecordState.NothingToRecord, CompletionCodes.RecordsNothing);

        // uac-r2 409a pass 2 K2: the engine's writer-only source Action only, never the person-editable regarding lookup (the close agrees).
        if (own.SourceActionId is not { } parent || parent == Guid.Empty)
            return new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.NoSourceAction);

        // uac-r2 409a K3: the stamps are writer-only on BFF paths only, so the link to the Action is re-derived from what a person cannot set
        // natively (the Task's creator and its intent key) before anything is filed under that Action.
        if (await EngineTaskOrigin.RefusalAsync(_dataverse, task, parent, app, ct).ConfigureAwait(false) is { } refusal)
        {
            _logger.LogWarning("[RULES-COMPLETION] Task {TaskId}: its link to its source Action is not the engine's ({Reason}); nothing recorded.",
                outcome.TaskEventId, refusal);
            return new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.StampMismatch);
        }

        // Task 411c R3 (uac-r2 ruling C): the completion Action is about the completed Task's own engine right, K3-checked, never another lookup;
        // the caller's right is a cross-check only, and one that disagrees records nothing.
        var read = EngineEventColumns.ReadEngineRight(task, app);
        if (read.RightId is not { } rightId)
        {
            _logger.LogWarning("[RULES-COMPLETION] Task {TaskId}: no trusted engine right ({Code}: {Reason}); nothing recorded.",
                outcome.TaskEventId, CompletionCodes.EngineRightUntrusted, read.ReasonCode);
            return new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.EngineRightUntrusted);
        }

        if (rightId != outcome.RightId)
        {
            _logger.LogWarning("[RULES-COMPLETION] Task {TaskId}: the caller's right {CallerRightId} is not the Task's engine right {RightId} ({Code}); nothing recorded.",
                outcome.TaskEventId, outcome.RightId, rightId, CompletionCodes.RightMismatch);
            return new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.RightMismatch);
        }

        // Task 408b-2: what the person left out at this close, before the claim. Not known now: no Action, so that none is evaluated without it.
        CloseWithList? left = null;
        Guid? gone = null;
        var submittedBefore = false;
        if (close?.CloseId is { } closeId)
        {
            var stored = await _runs.ReadCloseChoiceAsync(closeId, ct).ConfigureAwait(false);
            if (stored.Outcome == TaskChoiceReadOutcome.Unavailable)
                return new CompletionRecordResult(CompletionRecordState.Unavailable, CompletionCodes.ChoiceUnavailable);
            // A record of another Task is no record of this one, and is left as it is. One that says "submitted" has its row already.
            if (stored.Found is { } found && found.Choice.TaskId == outcome.TaskEventId)
            {
                submittedBefore = found.Choice.Started;
                left = submittedBefore ? null : new CloseWithList(found, NotUsed(found, close, parent, rightId, action));
            }
            else if (stored.Outcome == TaskChoiceReadOutcome.None)
                gone = closeId;
            else
                _logger.LogError("[RULES-COMPLETION] Task {TaskId}: the record of its close {CloseId} is not used ({Outcome}); every Task of its Action is created.",
                    outcome.TaskEventId, closeId, stored.Outcome);
        }

        var key = outcome.Period is { } period ? CompletionActionKey.For(rightId, action.TypeCode, period) : action.ActionId;
        var recorded = await ClaimAndEnqueueAsync(
                key, RecorderOf(outcome.TaskEventId), parent, rightId, action.TypeCode, action.BaseDate, own.Stamp, "Task " + outcome.TaskEventId.ToString("D"),
                correlationId, ct, left: left, dropsChoice: left is null && !submittedBefore)
            .ConfigureAwait(false);
        if (gone is { } id && recorded.ActionEventId is { } actionId)
            _logger.LogError("[RULES-COMPLETION] {Code}: Task {TaskId}, close {CloseId}, Action {ActionId}.", CompletionCodes.CloseRecordGone, outcome.TaskEventId, id, actionId);
        return recorded;
    }

    private static string RecorderOf(Guid taskId) => taskId.ToString("D");

    /// <summary>The Action the verified Task <paramref name="own"/> records when it is closed so; null when it records none.</summary>
    private static EvaluationAction? ActionOf(VerifiedEngineRow own, ContentCompletionOutcome outcome, LocalDate closedOn, CompletionCause cause, CatalogSet catalog)
    {
        if (own.TypeCode is not { } taskTypeCode)
            return null;
        var hasMember = own.BlockId is not null && own.MemberKey is not null;
        return ActionOf(own.EventId, taskTypeCode, hasMember ? (own.BlockId!, own.MemberKey!) : null, outcome, closedOn, cause, catalog);
    }

    private static EvaluationAction? ActionOf(
        Guid taskId, string taskTypeCode, (string BlockId, string MemberKey)? member, ContentCompletionOutcome outcome, LocalDate closedOn, CompletionCause cause, CatalogSet catalog) =>
        CompletionActions.Decide(new TaskCompletion
        {
            TaskId = taskId.ToString("D", CultureInfo.InvariantCulture),
            TaskTypeCode = taskTypeCode,
            Outcome = outcome,
            CompletionDate = closedOn,
            Cause = cause,
            BlockId = member?.BlockId,
            MemberKey = member?.MemberKey,
        }, catalog).Action;

    /// <summary>
    /// #4428: whether a person's close of Task <paramref name="taskId"/> with <paramref name="outcome"/> records an Action, by the decision <see cref="RecordAsync"/> itself asks. For a path that
    /// closes nothing (<see cref="RenewalTaskCloseGuard"/>). The day and the block are no part of the answer, so none is given.
    /// </summary>
    internal static bool RecordsAnAction(Guid taskId, string taskTypeCode, ContentCompletionOutcome outcome, CatalogSet catalog) =>
        ActionOf(taskId, taskTypeCode, member: null, outcome, LocalDate.MinIsoValue, CompletionCause.Person, catalog) is not null;

    /// <summary>
    /// Task 408b-2: what a person's close of <paramref name="own"/> would record, and whether that is possible, without writing anything. The key and the question about a deleted Action are those of
    /// <see cref="RecordAsync"/>. For a Task without a renewal period. Never throws but for the caller's own cancellation.
    /// </summary>
    internal async Task<CompletionLookAhead> LookAheadAsync(VerifiedEngineRow own, ContentCompletionOutcome outcome, LocalDate closedOn, CatalogSet catalog, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(own);
        ArgumentNullException.ThrowIfNull(catalog);
        if (ActionOf(own, outcome, closedOn, CompletionCause.Person, catalog) is not { } action || own.SourceActionId is not { } parent)
            return new CompletionLookAhead(CompletionStanding.NothingToRecord, null);

        // The id a plan is made with: derived as the run of the Action's own create, so the same close always has the same one.
        var planned = new EvaluationAction
        {
            ActionId = CompletionActionKey.RunIdFor(action.ActionId, RecorderOf(own.EventId)).ToString("D", CultureInfo.InvariantCulture),
            TypeCode = action.TypeCode,
            BaseDate = action.BaseDate,
            Facts = action.Facts,
            Regarding = action.Regarding,
        };
        try
        {
            if (await _creator.FindClaimAsync(action.ActionId, ct).ConfigureAwait(false) is { } holder)
                return holder.Verified ? new CompletionLookAhead(CompletionStanding.Recorded, planned, holder.EventId) : new CompletionLookAhead(CompletionStanding.HeldUnverified, planned);
            var deleted = await DeletedOutcomeAsync(new ActionDeletionOutcome(action.ActionId, parent, RunId: null), "Task " + own.EventId.ToString("D"), ct).ConfigureAwait(false);
            return new CompletionLookAhead(
                deleted is null ? CompletionStanding.Free : deleted.Code == CompletionCodes.DeletedByPerson ? CompletionStanding.DeletedByPerson : CompletionStanding.Unavailable, planned);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-COMPLETION] Task {TaskId}: whether its completion Action is recorded could not be read ({ExceptionType}).", own.EventId, ex.GetType().Name);
            return new CompletionLookAhead(CompletionStanding.Unavailable, planned);
        }
    }

    /// <summary>
    /// Task 405as: the holder of each of <paramref name="intentKeys"/> that has one, as <see cref="IEngineEventCreator.FindClaimAsync"/> answers it for one key. A fault, and an answer that is not
    /// whole, are thrown.
    /// </summary>
    internal async Task<IReadOnlyDictionary<string, EngineClaimHolder>> RecordedAsync(IReadOnlyCollection<string> intentKeys, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(intentKeys);
        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (app == Guid.Empty)
            throw new InvalidOperationException("The application's own identity is not known.");

        var holders = new Dictionary<string, EngineClaimHolder>(StringComparer.OrdinalIgnoreCase);
        foreach (var keys in intentKeys.Distinct(StringComparer.OrdinalIgnoreCase).Chunk(KeysPerRead))
        {
            var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(RecordedColumns), TopCount = keys.Length + 1 };
            query.Criteria.AddCondition(EngineEventColumns.IntentKey, ConditionOperator.In, [.. keys]);
            var rows = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities
                       ?? throw new InvalidOperationException("The read of completion Actions answered no result.");
            foreach (var row in rows)
            {
                // A key has one row at most, so more rows than keys, or another key, is no answer to this question.
                if (Text(row, EngineEventColumns.IntentKey) is not { } key || !keys.Contains(key, StringComparer.OrdinalIgnoreCase) || !holders.TryAdd(key, EngineEventCreator.HolderOf(row, app)))
                    throw new InvalidOperationException("The read of completion Actions answered other rows than it asked for.");
            }
        }

        return holders;
    }

    /// <summary>The most keys <see cref="RecordedAsync"/> asks for at once.</summary>
    private const int KeysPerRead = 250;

    private static readonly string[] RecordedColumns = EngineRowSeal.With(EngineEventColumns.RunId, EngineEventColumns.ConfirmationState, RunRecorder.ModifiedByColumn, RunRecorder.ModifiedOnBehalfByColumn);

    /// <summary>The record of a close with a list, and why it is not used (a <see cref="TaskChoiceNotUsed"/>); null: it is.</summary>
    private sealed record CloseWithList(StoredCloseChoice Record, string? NotUsed);

    /// <summary>
    /// Why the choice of <paramref name="record"/> does not count for the close the Task has, or null: it does. One that was ended because the Task was open or had another close never counts again,
    /// also when the Task has that close again; one that was ended for another reason does.
    /// </summary>
    private static string? NotUsed(StoredCloseChoice record, TaskCloseRecord close, Guid sourceAction, Guid rightId, EvaluationAction action) =>
        !IsOf(record, close, sourceAction, rightId, action) ? TaskChoiceNotUsed.NotTrusted
        : record.Choice.Ended is CloseFinishCodes.TaskOpen or CloseFinishCodes.OtherClose or TaskChoiceNotUsed.ClosedAgain ? TaskChoiceNotUsed.ClosedAgain
        : null;

    /// <summary>Whether <paramref name="record"/> is of the very close the Task has, and of the Action that is recorded for it.</summary>
    private static bool IsOf(StoredCloseChoice record, TaskCloseRecord close, Guid sourceAction, Guid rightId, EvaluationAction action) =>
        record.IsClosed && CloseOf(record) == close && record.Choice.SourceActionId == sourceAction && record.RightId == rightId
        && string.Equals(record.ActionTypeCode, action.TypeCode, StringComparison.Ordinal) && action.BaseDate == LocalDate.FromDateOnly(close.ClosedOn);

    /// <summary>The close <paramref name="record"/> is of.</summary>
    internal static TaskCloseRecord CloseOf(StoredCloseChoice record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new TaskCloseRecord(record.Choice.TaskId, Enum.Parse<ContentCompletionOutcome>(record.Choice.Outcome),
            DateOnly.ParseExact(record.Choice.ClosedOn, "yyyy-MM-dd", CultureInfo.InvariantCulture), record.Choice.ClosedBy, record.Choice.CloseId);
    }

    /// <summary>
    /// Directly before the submit: the Action's own choice row, from the record of the close. <paramref name="left"/> as it is then, or null when the row is not known to be kept: then nothing is
    /// submitted.
    /// </summary>
    private async Task<CloseWithList?> KeepChoiceAsync(CloseWithList left, Guid actionId, CancellationToken ct)
    {
        if (left.NotUsed is not null)
            return await NotCountedAsync(left, actionId, ct).ConfigureAwait(false);
        var kept = await _runs.RecordTaskChoiceOfCloseAsync(left.Record, actionId, ct).ConfigureAwait(false);
        switch (kept)
        {
            case TaskChoiceWriteOutcome.Stored or TaskChoiceWriteOutcome.AlreadyStored:
                return left;
            case TaskChoiceWriteOutcome.ExistsWithOtherContent:
                return left with { NotUsed = TaskChoiceNotUsed.OtherChoice };
            case TaskChoiceWriteOutcome.NotTrusted:
                return left with { NotUsed = TaskChoiceNotUsed.NotTrusted };
            default:
                _logger.LogWarning("[RULES-COMPLETION] close {CloseId}: the choice of Action {ActionId} is not kept ({Outcome}); it is not evaluated yet.", left.Record.Choice.CloseId, actionId, kept);
                return null;
        }
    }

    /// <summary>
    /// The close's choice does not count, but the Action may have one already: it is dropped (<see cref="RunRecorder.DropTaskChoiceAsync"/>). When the Action has a run already, its Tasks are as
    /// they are, and a person has to look. Null when that is not known or not stored: then nothing is submitted.
    /// </summary>
    private async Task<CloseWithList?> NotCountedAsync(CloseWithList left, Guid actionId, CancellationToken ct)
    {
        switch (await _runs.DropTaskChoiceAsync(actionId, left.Record.RightId, ct).ConfigureAwait(false))
        {
            case TaskChoiceDropOutcome.Dropped:
                return left;
            case TaskChoiceDropOutcome.HasRun:
                return left with { NotUsed = TaskChoiceNotUsed.AlreadyRecorded };
            default:
                _logger.LogWarning("[RULES-COMPLETION] close {CloseId}: the choice of Action {ActionId} is not marked; it is not evaluated yet.", left.Record.Choice.CloseId, actionId);
                return null;
        }
    }

    /// <summary>
    /// After the submit: the record says so, and is on the administrators' list when its choice was not used. When this write does not happen the record still waits, and the same steps are made
    /// again: the row is there then, and the evaluation has the same run id.
    /// </summary>
    private async Task MarkAsync(CloseWithList left, Guid actionId, bool started, string? ended, CancellationToken ct)
    {
        if (ended is not null)
            _logger.LogError("[RULES-COMPLETION] close {CloseId}: what was left out at it is not used as it was ({Reason}); a person has to check the Tasks of Action {ActionId}.",
                left.Record.Choice.CloseId, ended, actionId);
        try
        {
            if (await _runs.WriteCloseChoiceAsync(left.Record, choice => choice with { Started = started, Ended = ended, Listed = ended is not null }, ct).ConfigureAwait(false) is null)
                _logger.LogInformation("[RULES-COMPLETION] close {CloseId}: its record was changed in between; it is looked at again.", left.Record.Choice.CloseId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[RULES-COMPLETION] close {CloseId}: its record could not be written ({ExceptionType}); it is looked at again.", left.Record.Choice.CloseId, ex.GetType().Name);
        }
    }

    /// <summary>
    /// The completion Action is there and is not resumed: somebody changed it since. The record is finished when the Action has its choice row and its run; otherwise a person has to look, because
    /// nothing is submitted here. A read that fails leaves the record as it is.
    /// </summary>
    private async Task SettleRecordedAsync(CloseWithList left, Guid actionId, Guid rightId, CancellationToken ct)
    {
        bool evaluated;
        try
        {
            var row = (await _runs.ReadTaskChoiceAsync(actionId, rightId, ct).ConfigureAwait(false)).Outcome;
            if (row == TaskChoiceReadOutcome.Unavailable)
                return;
            evaluated = row == TaskChoiceReadOutcome.Choice
                        && await _runs.ReadAsync(RunRecorder.RunIdFor(actionId, rightId, EvaluateActionJobHandler.DefaultPassKey), ct).ConfigureAwait(false) is { IsIntact: true };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-COMPLETION] close {CloseId}: the run of Action {ActionId} could not be read ({ExceptionType}).", left.Record.Choice.CloseId, actionId, ex.GetType().Name);
            return;
        }

        await MarkAsync(left, actionId, started: evaluated, ended: evaluated ? null : TaskChoiceNotUsed.AlreadyRecorded, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Task 405b part 2: records the completion Action of a renewal period whose outcome was recorded outside a Task close (IP's completion raise, or a
    /// period written to IP as paid through another channel), and enqueues its evaluation. The key is the one a Task close of the same period computes
    /// (<see cref="CompletionActionKey.For"/>), so a period has one completion Action whichever comes first.
    /// </summary>
    /// <remarks>
    /// The caller has verified the right, the period and the source Action: the completion intake from the period's own claim row, the RaiseRenewal
    /// handler from its run. Those two are its only callers, and each reads the renewals switch itself (ArchTest <c>EvaluateActionProducerGuardTests</c>).
    /// <para>With <see cref="RenewalPeriodCompletion.SettlesMistake"/>, a verified holder of another recorder answers <see cref="CompletionRecordState.AlreadyRecorded"/>
    /// only after its evaluation was submitted. The run id is the Action's and the right's, so an evaluation that is complete does not run again. A submit that fails is
    /// thrown, as after a create, and the caller raises again.</para>
    /// <para>It also passes the mark of an Action that was deleted before the true outcome was decided (<see cref="RenewalPeriodCompletion.SettledAt"/>; task 405an; uac-r2
    /// 2026-12-27): that is the outcome it corrects. It does not pass the mark of an Action it recorded itself, nor that of an Action deleted later, which held this outcome whoever
    /// recorded it. Both times are whole seconds, so equal ones do not say which came first: then it is recorded, because an Action that comes back is seen and an outcome that is
    /// not recorded is not. A time that is needed and cannot be read is <see cref="CompletionRecordState.Unavailable"/>.</para>
    /// <para>Known limit (accepted by uac-r2 2026-12-27): a mark is written once, so it keeps the first deletion's time. When the same type is deleted a second time, and others
    /// recorded it both times, a true outcome decided between the two is recorded again.</para>
    /// </remarks>
    internal async Task<CompletionRecordResult> RecordPeriodAsync(RenewalPeriodCompletion completion, string correlationId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(completion);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        if (completion.SourceActionId == Guid.Empty)
            throw new ArgumentException("The source Action is required.", nameof(completion));

        var key = CompletionActionKey.For(completion.RightId, completion.ActionTypeCode, completion.Period);
        return await ClaimAndEnqueueAsync(
                key, completion.Recorder, completion.SourceActionId, completion.RightId, completion.ActionTypeCode, completion.BaseDate, completion.Stamp,
                "Right " + completion.RightId.ToString("D"), correlationId, ct, submitsHeld: completion.SettlesMistake, settledAt: completion.SettledAt)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Task 405b part 2: the completion Action type a renewal period records for <paramref name="outcome"/>, from the release alone: the rule (key and
    /// version) in <paramref name="releaseId"/>, its cycle's due Task type, and the Action that type declares for the outcome. A release that cannot be
    /// read now is <see cref="RenewalPeriodCodes.ReleaseUnavailable"/> with <see cref="RenewalPeriodAction.Retry"/>; anything the release does not name is
    /// <see cref="RenewalPeriodCodes.ActionUnresolved"/>. Only the caller's own cancellation is thrown.
    /// </summary>
    internal Task<RenewalPeriodAction> ResolvePeriodActionAsync(
        string releaseId, string ruleKey, int ruleVersion, ContentCompletionOutcome outcome, CancellationToken ct) =>
        ResolveDueTaskActionAsync(releaseId, ruleKey, ruleVersion, type => type.FindOutcome(outcome)?.CompletionActionCode, ct);

    /// <summary>
    /// Task 405ad (rules 4 and 19): the Action a renewal period records when it is closed as Not payable: the due Task type's own member
    /// (<see cref="CatalogTaskType.NotPayableActionCode"/>), which is no outcome's Action. Read and answered as <see cref="ResolvePeriodActionAsync"/>, which gives
    /// none for Not applicable, so a close of a Task as Not applicable records no Action. Its one caller is the completion intake, for that raise alone.
    /// </summary>
    internal Task<RenewalPeriodAction> ResolveNotPayableActionAsync(string releaseId, string ruleKey, int ruleVersion, CancellationToken ct) =>
        ResolveDueTaskActionAsync(releaseId, ruleKey, ruleVersion, type => type.NotPayableActionCode, ct);

    /// <summary>The Action <paramref name="actionOf"/> takes from the due Task type of the rule's cycle, in the release that holds the rule.</summary>
    private async Task<RenewalPeriodAction> ResolveDueTaskActionAsync(
        string releaseId, string ruleKey, int ruleVersion, Func<CatalogTaskType, string?> actionOf, CancellationToken ct)
    {
        ReleaseContentRead read;
        try
        {
            read = await (ReleaseSource ?? _releases.ReadReleaseContentAsync)(releaseId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-COMPLETION] Release {ReleaseId}: could not be read ({Code}, {ExceptionType}); the caller retries.",
                releaseId, RenewalPeriodCodes.ReleaseUnavailable, ex.GetType().Name);
            return new RenewalPeriodAction(null, RenewalPeriodCodes.ReleaseUnavailable, Retry: true);
        }

        if (read.State == ReleaseContentState.Pending)
            return new RenewalPeriodAction(null, RenewalPeriodCodes.ReleaseUnavailable, Retry: true);

        var taskType = read is { State: ReleaseContentState.Found, Content: { } content }
            ? content.Catalog.FindTaskType(content.Rules
                .FirstOrDefault(r => string.Equals(r.Document.RuleKey, ruleKey, StringComparison.Ordinal) && r.Document.Version == ruleVersion)
                ?.Document.Cycle?.DueTaskType)
            : null;
        return taskType is not null && actionOf(taskType) is { } code && !string.IsNullOrWhiteSpace(code)
            ? new RenewalPeriodAction(code, null, Retry: false)
            : new RenewalPeriodAction(null, RenewalPeriodCodes.ActionUnresolved, Retry: false);
    }

    /// <summary>
    /// The one claim-and-enqueue of a completion Action (task 403; shared by task 405b's period record): creates the Action under
    /// <paramref name="key"/>, resumes only <paramref name="recorder"/>'s own verified and unchanged claim, and submits its evaluation. The one place that
    /// says which refusals are final: only a claim holder that is not verified. A create the server refused is
    /// <see cref="CompletionRecordState.Unavailable"/> with the create's code, because it can succeed on a retry (uac-r2, 2026-12-23).
    /// Every completion Action also keeps its source Action's id in its provenance, in this create only (task 405h); an Action that is already recorded is left
    /// as it is. <paramref name="submitsHeld"/> (task 405ad): a true outcome, decided at <paramref name="settledAt"/>: the evaluation of a verified holder that is another recorder's is
    /// submitted too, and the mark of an Action deleted before that time is passed. <paramref name="left"/> (task 408b-2): the Tasks left out at the close, for <see cref="RecordAsync"/> alone. <paramref name="dropsChoice"/>: nothing that counts was left out at the close, so an Action that is
    /// resumed loses the choice an earlier close gave it.
    /// </summary>
    private async Task<CompletionRecordResult> ClaimAndEnqueueAsync(
        string key, string recorder, Guid parent, Guid rightId, string typeCode, LocalDate baseDate, EngineEventStamp stamp, string subject,
        string correlationId, CancellationToken ct, bool submitsHeld = false, Instant? settledAt = null, CloseWithList? left = null, bool dropsChoice = false)
    {
        var route = new EngineRunRoute(EngineRunKind.Evaluation, CompletionActionKey.RunIdFor(key, recorder));
        var create = new EngineEventCreate(parent, rightId, key, stamp, EngineConfirmationState.AutoCreated, EngineConfidenceBand.Green)
        {
            KeepsSourceActionId = true,
            Columns = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [CreateTaskHandler.NameColumn] = typeCode.Length > CreateTaskHandler.NameMaxLength ? typeCode[..CreateTaskHandler.NameMaxLength] : typeCode,
                [CreateTaskHandler.TypeCodeColumn] = typeCode,
                [EngineEventColumns.BaseDate] = CreateTaskHandler.DateText(baseDate),
            },
        };

        var claimed = await _creator.FindClaimAsync(key, ct).ConfigureAwait(false);
        if (claimed is null)
        {
            var anybodys = new ActionDeletionOutcome(key, parent, RunId: null);
            var deleted = submitsHeld
                ? await DeletedOutcomeAsync(anybodys with { RunId = route.RunId }, subject, ct).ConfigureAwait(false)
                  ?? await DeletedOutcomeAsync(anybodys, subject, ct, onlyAfter: true, settledAt).ConfigureAwait(false)
                : await DeletedOutcomeAsync(anybodys, subject, ct).ConfigureAwait(false);
            if (deleted is not null)
                return deleted;
        }

        // A key that was found held is never created under: its Action may go between the two reads, and the retry then finds the mark.
        var created = claimed is null
            ? await _creator.CreateAsync(route, create, correlationId, ct).ConfigureAwait(false)
            : new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, claimed.EventId);
        Guid actionEventId;
        var state = CompletionRecordState.Enqueued;
        switch (created.Outcome)
        {
            case EngineEventCreateOutcome.Created when created.EventId is { } id:
                actionEventId = id;
                break;
            case EngineEventCreateOutcome.ClaimHeld:
                // uac-r2 (2026-12-23): only a holder that is there says the Action is recorded. One that is gone when it is read is a claim fault.
                if (await _creator.FindClaimAsync(key, ct).ConfigureAwait(false) is not { } holder)
                {
                    _logger.LogWarning("[RULES-COMPLETION] {Subject}: its completion claim was held and its holder is gone ({Code}); nothing recorded; the caller retries.",
                        subject, ExecutorCodes.ClaimFault);
                    return new CompletionRecordResult(CompletionRecordState.Unavailable, ExecutorCodes.ClaimFault);
                }

                if (!holder.Verified)
                {
                    // Task 405a (uac-r2): claim holders are verified like run rows. One that is not is refused; its id is never reused.
                    _logger.LogWarning(RulesExecutionEvents.ClaimHolderUnverified,
                        "[RULES-COMPLETION] {Subject}: its completion claim is held by row {HolderId}, which is not verified ({Code}); nothing recorded.",
                        subject, holder.EventId, ExecutorCodes.ClaimHolderUnverified);
                    return new CompletionRecordResult(CompletionRecordState.Refused, ExecutorCodes.ClaimHolderUnverified);
                }

                // Task 405a (ruling on modifiedby): this run's holder, changed by a person since, is already recorded: never resumed or reused.
                var ours = holder.RunId is { } run && string.Equals(run, route.RunId.ToString("D"), StringComparison.OrdinalIgnoreCase)
                           && holder.Resumable;
                if (!ours || holder.EventId == Guid.Empty)
                {
                    _logger.LogInformation("[RULES-COMPLETION] {Subject}: its completion Action is already recorded ({ActionId}); nothing new.",
                        subject, holder.EventId);
                    if (left is not null)
                        await SettleRecordedAsync(left, holder.EventId, rightId, ct).ConfigureAwait(false);
                    if (!submitsHeld)
                        return new CompletionRecordResult(CompletionRecordState.AlreadyRecorded, null, holder.EventId);
                    state = CompletionRecordState.AlreadyRecorded;
                }

                actionEventId = holder.EventId;
                if (dropsChoice)
                {
                    switch (await _runs.DropTaskChoiceAsync(actionEventId, rightId, ct).ConfigureAwait(false))
                    {
                        case TaskChoiceDropOutcome.Unavailable:
                            return new CompletionRecordResult(CompletionRecordState.Unavailable, CompletionCodes.ChoiceUnavailable, actionEventId);
                        case TaskChoiceDropOutcome.HasRun:
                            _logger.LogWarning("[RULES-COMPLETION] {Subject}: its Action {ActionId} was evaluated with the choice of an earlier close, which stands.", subject, actionEventId);
                            break;
                    }
                }

                break;
            default:
                // A refused create too: a record number collision or an owner an administrator can set does not make the completion final.
                return new CompletionRecordResult(CompletionRecordState.Unavailable, created.Code);
        }

        var kept = left is null ? null : await KeepChoiceAsync(left, actionEventId, ct).ConfigureAwait(false);
        if (left is not null && kept is null)
            return new CompletionRecordResult(CompletionRecordState.Unavailable, CompletionCodes.ChoiceUnavailable, actionEventId);

        await _jobs.SubmitJobAsync(EvaluateActionJobHandler.CreateJob(new EvaluateActionPayload(actionEventId, rightId), correlationId), ct)
            .ConfigureAwait(false);
        if (kept is not null)
            await MarkAsync(kept, actionEventId, started: true, ended: kept.NotUsed, ct).ConfigureAwait(false);
        _logger.LogInformation("[RULES-COMPLETION] {Subject}: completion Action {ActionId} recorded; its evaluation is enqueued for right {RightId}.",
            subject, actionEventId, rightId);
        return new CompletionRecordResult(state, null, actionEventId);
    }

    /// <summary>
    /// Task 405an: how a record ends when no Action holds its key and a person deleted the one that did, or when that cannot be told; null when no mark says so. Asked only after the
    /// claim was found absent. An outcome without a run asks whether anybody's was deleted, one with it whether this recorder's own was. With <paramref name="onlyAfter"/> only a
    /// deletion later than <paramref name="decidedAt"/> counts (<see cref="RecordPeriodAsync"/>); a mark that is there and no time to compare it with cannot be told.
    /// </summary>
    private async Task<CompletionRecordResult?> DeletedOutcomeAsync(
        ActionDeletionOutcome outcome, string subject, CancellationToken ct, bool onlyAfter = false, Instant? decidedAt = null)
    {
        var answer = await RunRecorder.ReadDeletedOutcomeAsync(_dataverse, outcome, ct).ConfigureAwait(false);
        if (onlyAfter && answer is { State: ActionDeletedState.Found, Mark: { } mark })
        {
            if (decidedAt is null)
                answer = new ActionDeletedAnswer(ActionDeletedState.CannotTell, Reason: "no_decided_time");
            else if (mark.DeletedAt <= decidedAt)
                return null;
        }

        switch (answer.State)
        {
            case ActionDeletedState.NotFound:
                return null;
            case ActionDeletedState.Found:
                _logger.LogWarning("[RULES-COMPLETION] {Subject}: a person deleted its Action {ActionId} ({Code}); not recorded again.",
                    subject, answer.Mark!.ActionId, CompletionCodes.DeletedByPerson);
                return new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.DeletedByPerson);
            default:
                _logger.LogWarning("[RULES-COMPLETION] {Subject}: whether a person deleted its Action cannot be told ({Code}, {Reason}); nothing recorded; the caller retries.",
                    subject, CompletionCodes.DeletedUnreadable, answer.Reason);
                return new CompletionRecordResult(CompletionRecordState.Unavailable, CompletionCodes.DeletedUnreadable);
        }
    }

    /// <summary>
    /// Task 411c-2: records the TaskMissed Action of <paramref name="miss"/> once, keyed (Task, due date), filed under the Task's source Action
    /// and about the Task's own engine right, and enqueues its evaluation. Deadlines only (W1).
    /// </summary>
    /// <remarks>
    /// <para><b>Order.</b> (1) The Task is re-read app-only. (2) K3 and the right: <see cref="EngineEventColumns.ReadEngineRight"/> (engine-stamped
    /// AND created by this application for nobody, then its own <c>sprk_engineright</c>); no right is a refusal with a coded log, NEVER a fallback
    /// to <c>sprk_regardingipright</c>. (3) Still the same miss: open work, and the due date it was decided on. (4) The link to the source Action
    /// (<see cref="EngineTaskOrigin.RefusalAsync"/>), which also gives the creating version. (5) The class, from the release
    /// (<see cref="TaskMissedAction.ClassOf"/>): a Watch records nothing; a rule the release cannot name is recorded anyway (toward alerting).
    /// (6) The claim; a held claim is resumed only when the holder is this miss's own Action, re-read and K3-checked; a holder that is gone when it is
    /// read is a claim fault, retried. Before a create, and only when no row holds the key, the mark of a deleted Action is asked (task 405an): the Task stays open when its mark as missed
    /// does not land, and a person can open it again, so the same miss can come back after its Action was deleted. (7) The evaluation.</para>
    /// <para><b>Once.</b> The run id is the miss's (<see cref="MissedTask.RunId"/>, deterministic over (Task, due date)), so a re-run resumes its own
    /// claim and enqueues again under one run id and idempotency key (the job evaluates it once). A holder that is anything else is never read as
    /// recorded and never evaluated (<see cref="TaskMissedCodes.ClaimUntrusted"/>, Warning, returned with the result): a forged row does not pass
    /// for the Action, and it does not suppress it either: this miss's own Action is found by its run beside the key, or recorded beside it once
    /// (<see cref="SquattedKeyOf"/>; the sweep's lease means one runner).</para>
    /// <para><b>Logs.</b> Task, Action and right ids and codes only (ADR-015).</para>
    /// </remarks>
    /// <param name="sourceRights">
    /// K-10 (uac-r2 on 411c-3; task 411c-4): keeps each source Action's CONFIRMED right (or "none") once read, for the caller's ONE sweep run
    /// (the sweep makes one per run; nothing is kept across runs, a right can change between them); a fault is never kept. Null: every miss reads.
    /// </param>
    internal async Task<CompletionRecordResult> RecordMissAsync(
        MissedTask miss, string correlationId, Dictionary<Guid, Guid?>? sourceRights, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(miss);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        if (miss.TaskEventId == Guid.Empty || miss.RunId == Guid.Empty)
            throw new ArgumentException("The Task and the miss's run are required.", nameof(miss));

        var task = await ReadRowAsync(miss.TaskEventId, MissTaskColumns, ct).ConfigureAwait(false);
        if (task is null)
            return MissRefused(miss, TaskMissedCodes.TaskNotFound, null);

        // uac-r2 R3: K3 first (IsEngineStamped AND IsAppCreated), then the Task's own right. No stamp, or a row that fails K3: refused, no fallback.
        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var sealVerdict = EngineRowSeal.VerifyAndLog(task, app, _logger, "miss");
        if (sealVerdict.IsSealReason)
            return MissRefused(miss, ExecutorCodes.SealRefused, sealVerdict.Reason);
        if (sealVerdict.Verified is not { RightId: { } rightId } missed || rightId == Guid.Empty)
            return MissRefused(miss, TaskMissedCodes.EngineRightUntrusted, EngineEventColumns.ReadEngineRight(task, app).ReasonCode);

        if (!EngineTaskRow.IsOpenWork(task)
            || task.GetAttributeValue<DateTime?>(EventStateColumns.DueDate) is not { } due || DateOnly.FromDateTime(due) != miss.DueDate)
        {
            return MissRefused(miss, TaskMissedCodes.NoLongerMissed, null, warn: false);
        }

        // uac-r2 409a pass 2 K2: the engine's writer-only source Action only, never the person-editable regarding lookup.
        if (missed.SourceActionId is not { } parent || parent == Guid.Empty)
            return MissRefused(miss, TaskMissedCodes.NoSourceAction, null);
        var refusal = await EngineTaskOrigin.RefusalAsync(_dataverse, task, parent, app, ct).ConfigureAwait(false);
        if (refusal is not null || EngineTaskOrigin.OwnVersionOf(missed, parent) is not { } creatingVersion)
            return MissRefused(miss, TaskMissedCodes.StampMismatch, refusal ?? EngineTaskOrigin.Reasons.TaskIntent);

        // Owner decision W1: deadlines only. The class comes from the release (stamped rule key, creating version), never from a column a person writes.
        var stamp = missed.Stamp;
        // A stamp the creator would reject (a malformed hash, an over-long value) is a deterministic refusal, never a retried fault.
        if (stamp.Problem() is not null)
            return MissRefused(miss, TaskMissedCodes.StampMismatch, "engine_stamp.invalid");

        // Task 411c-3 (the K-1 residual): the Task's engine right is not field-secured (task 700 section 8), so it is held against its source
        // Action's CONFIRMED trusted right; only a confirmed different right refuses (uac-r2 ruling 3: no trusted right never suppresses).
        Guid? sourceRight;
        try
        {
            if (sourceRights is null || !sourceRights.TryGetValue(parent, out sourceRight))
            {
                sourceRight = await ConfirmedRightOfAsync(parent, app, ct).ConfigureAwait(false);
                sourceRights?.Add(parent, sourceRight); // an answer (a right or none) only: a fault throws past this line
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-MISSED] Task {TaskId}: its source Action's right could not be read ({Code}, {ExceptionType}); the caller retries.",
                miss.TaskEventId, TaskMissedCodes.SourceRightUnavailable, ex.GetType().Name);
            return new CompletionRecordResult(CompletionRecordState.Unavailable, TaskMissedCodes.SourceRightUnavailable);
        }

        if (sourceRight is { } confirmed && confirmed != rightId)
        {
            _logger.LogWarning("[RULES-MISSED] Task {TaskId}: its source Action {ActionId} is about right {SourceRightId}, not the Task's engine right {RightId} ({Code}); nothing recorded.",
                miss.TaskEventId, parent, confirmed, rightId, TaskMissedCodes.SourceRightMismatch);
            return new CompletionRecordResult(CompletionRecordState.Refused, TaskMissedCodes.SourceRightMismatch);
        }

        switch (await ClassOfAsync(miss, stamp, creatingVersion, ct).ConfigureAwait(false))
        {
            case TaskMissedClass.Watch:
                _logger.LogInformation("[RULES-MISSED] Task {TaskId}: a watch item ({Code}); nothing recorded until Q-404-1.",
                    miss.TaskEventId, TaskMissedCodes.WatchHeld);
                return new CompletionRecordResult(CompletionRecordState.NothingToRecord, TaskMissedCodes.WatchHeld);
            case TaskMissedClass.Unavailable:
                return new CompletionRecordResult(CompletionRecordState.Unavailable, TaskMissedCodes.ReleaseUnavailable);
            case TaskMissedClass.Unresolved when !string.Equals(
                stamp.RuleVersion, creatingVersion.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal):
                // Re-stamped since its create (release and version move together): the creating version is not in the new release. Expected.
                _logger.LogInformation("[RULES-MISSED] Task {TaskId}: re-stamped since its create ({Code}); the TaskMissed Action is recorded.",
                    miss.TaskEventId, TaskMissedCodes.RuleRestamped);
                break;
            case TaskMissedClass.Unresolved:
                _logger.LogWarning("[RULES-MISSED] Task {TaskId}: its rule is not in its stamped release ({Code}); the TaskMissed Action is recorded anyway.",
                    miss.TaskEventId, TaskMissedCodes.RuleUnresolved);
                break;
        }

        var key = TaskMissedAction.KeyFor(miss.TaskEventId, miss.DueDate);
        var route = new EngineRunRoute(EngineRunKind.Miss, miss.RunId);
        EngineEventCreate CreateUnder(string intentKey) =>
            new(parent, rightId, intentKey, stamp, EngineConfirmationState.AutoCreated, EngineConfidenceBand.Green)
            {
                KeepsSourceActionId = true, // task 405af: as a completion Action's, in this one create and never later
                Columns = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    [CreateTaskHandler.NameColumn] = TaskMissedAction.Name,
                    [CreateTaskHandler.TypeCodeColumn] = TaskMissedAction.TypeCode,
                    [EngineEventColumns.BaseDate] = CreateTaskHandler.DateText(LocalDate.FromDateOnly(miss.DueDate)),
                },
            };

        var outcome = new ActionDeletionOutcome(key, parent, RunId: null);
        var subject = "Task " + miss.TaskEventId.ToString("D");
        var claimed = await _creator.FindClaimAsync(key, ct).ConfigureAwait(false);
        if (claimed is null && await DeletedOutcomeAsync(outcome, subject, ct).ConfigureAwait(false) is { } deleted)
            return deleted;

        var created = claimed is null
            ? await _creator.CreateAsync(route, CreateUnder(key), correlationId, ct).ConfigureAwait(false)
            : new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, claimed.EventId);
        Guid actionEventId;
        string? code = null;
        switch (created.Outcome)
        {
            case EngineEventCreateOutcome.Created when created.EventId is { } id:
                actionEventId = id;
                break;
            case EngineEventCreateOutcome.ClaimHeld:
                // uac-r2 (2026-12-23): a holder that is gone when it is read, here or in the verdict's own read, is a claim fault.
                if (await _creator.FindClaimAsync(key, ct).ConfigureAwait(false) is not { } holder)
                    return MissHolderGone(miss);

                // Task 405a: a holder that is not verified is a squatter, handled as E-1 handles one (coded, counted, recorded beside), never
                // trusted. Refusing would let a person's row at the key suppress the miss, which E-1 forbids.
                var verdict = !holder.Verified
                    ? HolderVerdict.Untrusted
                    : await HolderVerdictOfAsync(holder, route, parent, rightId, app, ct).ConfigureAwait(false);
                if (verdict == HolderVerdict.Gone)
                    return MissHolderGone(miss);

                if (verdict is HolderVerdict.Own or HolderVerdict.RightChanged && !holder.Resumable)
                {
                    // Task 405a (ruling on modifiedby): this miss's own Action (by identity), changed by a person since: already recorded. Never
                    // reused, and its right is not read as input. A re-keyed row of another kind fails the identity check above: never this.
                    _logger.LogInformation("[RULES-MISSED] Task {TaskId}: its TaskMissed Action {ActionId} was changed since it was recorded; nothing new.",
                        miss.TaskEventId, holder.EventId);
                    return new CompletionRecordResult(CompletionRecordState.AlreadyRecorded, null, holder.EventId);
                }
                if (verdict == HolderVerdict.Own)
                {
                    actionEventId = holder.EventId;
                    break;
                }

                if (verdict == HolderVerdict.RightChanged)
                    return RightChangedResult(miss, holder.EventId);

                // uac-r2 pass 1 on 411c-2 (E-1, a Path A exception until task 700 section 8 field-secures the key): the key is held by a row that
                // is not this miss's Action. Coded and counted, never trusted, and never a reason to record nothing: this miss's own Action is
                // found by its run, or recorded beside the squatted key. The sweep's lease makes one runner; a run that loses its lease stops
                // cooperatively, so a short window remains in which two runs could each record one (known limit, notes).
                _logger.LogWarning("[RULES-MISSED] Task {TaskId}: its claim is held by row {HolderId}, which is not its TaskMissed Action ({Code}); recorded beside it.",
                    miss.TaskEventId, holder.EventId, TaskMissedCodes.ClaimUntrusted);
                code = TaskMissedCodes.ClaimUntrusted;
                var beside = await OwnMissActionBesideAsync(key, route, parent, app, ct).ConfigureAwait(false);
                if (beside is { } own)
                {
                    if (own.RightId != rightId)
                        return RightChangedResult(miss, own.EventId);

                    actionEventId = own.EventId;
                    break;
                }

                // Task 405an: the one recorded beside may have been deleted; its mark names the key it was recorded for (AskedKeyOf).
                if (await DeletedOutcomeAsync(outcome, subject, ct).ConfigureAwait(false) is { } besideDeleted)
                    return besideDeleted;

                var retried = await _creator.CreateAsync(route, CreateUnder(SquattedKeyOf(key)), correlationId, ct).ConfigureAwait(false);
                if (retried is { Outcome: EngineEventCreateOutcome.Created, EventId: { } besideId })
                {
                    actionEventId = besideId;
                    break;
                }

                return retried.Outcome is EngineEventCreateOutcome.Refused or EngineEventCreateOutcome.ClaimHeld
                    ? new CompletionRecordResult(CompletionRecordState.Refused, retried.Code ?? TaskMissedCodes.ClaimUntrusted, holder.EventId)
                    : new CompletionRecordResult(CompletionRecordState.Unavailable, retried.Code ?? TaskMissedCodes.ClaimUntrusted);
            case EngineEventCreateOutcome.Refused:
                return MissRefused(miss, created.Code ?? TaskMissedCodes.CreateRefused, null);
            default:
                return new CompletionRecordResult(CompletionRecordState.Unavailable, created.Code);
        }

        await _jobs.SubmitJobAsync(EvaluateActionJobHandler.CreateJob(new EvaluateActionPayload(actionEventId, rightId), correlationId), ct)
            .ConfigureAwait(false);
        _logger.LogInformation("[RULES-MISSED] Task {TaskId}: TaskMissed Action {ActionId} recorded; its evaluation is enqueued for right {RightId}.",
            miss.TaskEventId, actionEventId, rightId);
        return new CompletionRecordResult(CompletionRecordState.Enqueued, code, actionEventId);
    }

    /// <summary>The separator of a key recorded beside a squatted one (<see cref="SquattedKeyOf"/>).</summary>
    internal const char SquattedKeySeparator = '~';

    /// <summary>A fresh key beside a squatted <paramref name="key"/>: the key, <see cref="SquattedKeySeparator"/>, a random suffix (104 characters).</summary>
    internal static string SquattedKeyOf(string key) => $"{key}{SquattedKeySeparator}{Guid.NewGuid():N}";

    /// <summary>The key a recorder asks for, of an Action's stored key: the same, or the part before the suffix when it was recorded beside a squatted one.</summary>
    internal static string AskedKeyOf(string storedKey)
    {
        ArgumentNullException.ThrowIfNull(storedKey);
        var suffix = storedKey.IndexOf(SquattedKeySeparator, StringComparison.Ordinal);
        return suffix < 0 ? storedKey : storedKey[..suffix];
    }

    /// <summary>
    /// This miss's own TaskMissed Action recorded beside a squatted key by an earlier run (<see cref="SquattedKeyOf"/>): a row of this run and
    /// source Action, of the TaskMissed type, whose key is the squatted key plus a suffix, and which is an engine row this application created
    /// for nobody (K3), WHATEVER its right (the caller refuses a different one: <see cref="TaskMissedCodes.RightChanged"/>). The creator is
    /// filtered on the server (<c>createdby</c> cannot be written by a person), so forged rows cannot fill the page ahead of it; the oldest
    /// wins; K3 is checked again in memory.
    /// </summary>
    private async Task<(Guid EventId, Guid RightId)?> OwnMissActionBesideAsync(string key, EngineRunRoute route, Guid parent, Guid app, CancellationToken ct)
    {
        var prefix = key + SquattedKeySeparator;
        var query = new QueryExpression(EngineEventColumns.Table)
        {
            ColumnSet = new ColumnSet(EngineRowSeal.With(EngineEventColumns.RunId, CreatedOnColumn)),
            TopCount = 50,
        };
        query.Criteria.AddCondition(EngineEventColumns.RunId, ConditionOperator.Equal, route.RunId.ToString("D"));
        query.Criteria.AddCondition(EngineEventColumns.SourceAction, ConditionOperator.Equal, parent);
        query.Criteria.AddCondition(CreateTaskHandler.TypeCodeColumn, ConditionOperator.Equal, TaskMissedAction.TypeCode);
        query.Criteria.AddCondition(EngineEventColumns.Source, ConditionOperator.Equal, EngineEventColumns.EngineSourceValue);
        query.Criteria.AddCondition(RunRecorder.CreatedByColumn, ConditionOperator.Equal, app);
        query.Criteria.AddCondition(RunRecorder.CreatedOnBehalfByColumn, ConditionOperator.Null);
        query.Criteria.AddCondition(RecordCreatorPersonColumn.LogicalName, ConditionOperator.Null);
        query.Criteria.AddCondition(EngineEventColumns.IntentKey, ConditionOperator.Like, prefix + "%"); // the key is sha256:hex: no LIKE wildcard in it
        query.AddOrder(CreatedOnColumn, OrderType.Ascending);
        query.AddOrder($"{EngineEventColumns.Table}id", OrderType.Ascending);

        var rows = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
        foreach (var row in rows)
        {
            if (EngineRowSeal.VerifyAndLog(row, app, _logger, "TaskMissed Action").Verified is { RightId: { } right } own
                && own.IntentKey?.StartsWith(prefix, StringComparison.Ordinal) == true)
            {
                return (row.Id, right);
            }
        }

        return null;
    }

    private const string CreatedOnColumn = "createdon";

    /// <summary>The columns the miss path reads of the Task: the origin check's, the right's (K3), and the open-work and due-date state.</summary>
    internal static readonly string[] MissTaskColumns = EngineRowSeal.With(
        EventStateColumns.StatusCode, EventStateColumns.StateCode, EngineEventColumns.ConfirmationState, EventStateColumns.DueDate);

    /// <summary>The columns a claim holder is re-read with: K3 and its right, its parent, its type and its run.</summary>
    private static readonly string[] HolderColumns = EngineRowSeal.With(EngineEventColumns.RunId);

    /// <summary>What a held claim's holder is to this miss (<see cref="HolderVerdictOfAsync"/>).</summary>
    private enum HolderVerdict
    {
        /// <summary>This miss's own TaskMissed Action, about this right: resumed.</summary>
        Own,

        /// <summary>This miss's own TaskMissed Action, about another right (the Task's right changed since): refused, nothing new recorded.</summary>
        RightChanged,

        /// <summary>Anything else (not K3, another run, parent or type): never trusted.</summary>
        Untrusted,

        /// <summary>No row answers the holder's id any more: a claim fault, retried.</summary>
        Gone,
    }

    /// <summary>
    /// Whether <paramref name="holder"/> is this miss's own TaskMissed Action: this run's claim, and, re-read, an engine row this application
    /// created for nobody (K3) filed under the same source Action, of the TaskMissed type; then whether it is about the same right. A run id
    /// alone is not enough (the stamps and the run id are not field-secured, uac-r2 K-1).
    /// </summary>
    private async Task<HolderVerdict> HolderVerdictOfAsync(EngineClaimHolder holder, EngineRunRoute route, Guid parent, Guid rightId, Guid app, CancellationToken ct)
    {
        if (holder.EventId == Guid.Empty || holder.RunId is not { } run || !string.Equals(run, route.RunId.ToString("D"), StringComparison.OrdinalIgnoreCase))
            return HolderVerdict.Untrusted;

        var row = await ReadRowAsync(holder.EventId, HolderColumns, ct).ConfigureAwait(false);
        if (row is null)
            return HolderVerdict.Gone;

        if (EngineRowSeal.VerifyAndLog(row, app, _logger, "TaskMissed Action").Verified is not { RightId: { } right } own
            || own.SourceActionId != parent
            || !string.Equals(own.TypeCode, TaskMissedAction.TypeCode, StringComparison.Ordinal)
            || !string.Equals(Text(row, EngineEventColumns.RunId), run, StringComparison.OrdinalIgnoreCase))
        {
            return HolderVerdict.Untrusted;
        }

        return right == rightId ? HolderVerdict.Own : HolderVerdict.RightChanged;
    }

    private CompletionRecordResult MissHolderGone(MissedTask miss)
    {
        _logger.LogWarning("[RULES-MISSED] Task {TaskId}: its claim was held and its holder is gone ({Code}); nothing recorded; the caller retries.",
            miss.TaskEventId, ExecutorCodes.ClaimFault);
        return new CompletionRecordResult(CompletionRecordState.Unavailable, ExecutorCodes.ClaimFault);
    }

    private CompletionRecordResult RightChangedResult(MissedTask miss, Guid actionEventId)
    {
        _logger.LogWarning("[RULES-MISSED] Task {TaskId}: its TaskMissed Action {ActionId} is about another right ({Code}); nothing new recorded or evaluated.",
            miss.TaskEventId, actionEventId, TaskMissedCodes.RightChanged);
        return new CompletionRecordResult(CompletionRecordState.Refused, TaskMissedCodes.RightChanged, actionEventId);
    }

    /// <summary>The columns a source Action is read with for its confirmed right: what <see cref="EvaluateActionJobHandler.ClaimsEngine"/> and K3 read.</summary>
    private static readonly string[] SourceActionColumns = EngineRowSeal.ReadColumns;

    /// <summary>
    /// Task 411c-3: the CONFIRMED trusted right of <paramref name="actionId"/>, or null when it has none. The conventions of the evaluate job
    /// (condition 5) and the open-block reader: an Action that claims to be the engine's (<see cref="EvaluateActionJobHandler.ClaimsEngine"/>) is
    /// trusted only through K3 (<see cref="EngineEventColumns.ReadEngineRight"/>), and one that fails K3 confirms nothing; a person's Action only
    /// through <see cref="ActionPlanEvaluator.TrustedRightAsync"/> (its intact evaluate run, which its current link must agree with), never its
    /// link alone, so a re-filed link confirms nothing. Reads app-only; a fault is thrown (the caller retries). Task 405b part 2: IP's completion intake
    /// asks it for the Action of a period's claim.
    /// </summary>
    /// <param name="actionId">The Action.</param>
    /// <param name="app">This application's identity.</param>
    /// <param name="ct">The caller's cancellation.</param>
    /// <param name="refusalIsTheCallers">True when the caller asks a further question of an Action that is not verified, and logs the refusal itself (task 405h).</param>
    internal async Task<Guid?> ConfirmedRightOfAsync(Guid actionId, Guid app, CancellationToken ct, bool refusalIsTheCallers = false)
    {
        var action = await ReadRowAsync(actionId, SourceActionColumns, ct).ConfigureAwait(false);
        if (action is null)
            return null;
        if (EvaluateActionJobHandler.ClaimsEngine(action))
        {
            var own = EngineEventColumns.ReadEngineRight(action, app);
            if (own.SealReason is { } reason && !refusalIsTheCallers)
                EngineRowSeal.LogRefused(_logger, actionId, reason, "source Action of a missed Task");
            return own.RightId;
        }

        var trusted = await (TrustedRightSource ?? _rights.TrustedRightAsync)(actionId, ct).ConfigureAwait(false);
        return trusted.RightId;
    }

    /// <summary>The class of the missed Task's rule from its stamped release; a read fault is <see cref="TaskMissedClass.Unavailable"/> (retry).</summary>
    private async Task<TaskMissedClass> ClassOfAsync(MissedTask miss, EngineEventStamp stamp, int creatingVersion, CancellationToken ct)
    {
        try
        {
            var read = await (ReleaseSource ?? _releases.ReadReleaseContentAsync)(stamp.ReleaseId, ct).ConfigureAwait(false);
            return TaskMissedAction.ClassOf(read, stamp.RuleKey, creatingVersion);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-MISSED] Task {TaskId}: its release could not be read ({Code}, {ExceptionType}); the caller retries.",
                miss.TaskEventId, TaskMissedCodes.ReleaseUnavailable, ex.GetType().Name);
            return TaskMissedClass.Unavailable;
        }
    }

    private CompletionRecordResult MissRefused(MissedTask miss, string code, string? reason, bool warn = true)
    {
        _logger.Log(warn ? LogLevel.Warning : LogLevel.Information, "[RULES-MISSED] Task {TaskId}: no TaskMissed Action recorded ({Code}, {Reason}).",
            miss.TaskEventId, code, reason ?? "-");
        return new CompletionRecordResult(CompletionRecordState.Refused, code);
    }

    private Task<Entity?> ReadTaskAsync(Guid taskId, CancellationToken ct) =>
        ReadRowAsync(taskId, EngineRowSeal.ReadColumns, ct);

    private async Task<Entity?> ReadRowAsync(Guid id, string[] columns, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table)
        {
            ColumnSet = new ColumnSet(columns),
            TopCount = 1,
        };
        query.Criteria.AddCondition($"{EngineEventColumns.Table}id", ConditionOperator.Equal, id);
        return (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
    }

    private static string? Text(Entity row, string column) =>
        row.GetAttributeValue<string>(column) is { } value && !string.IsNullOrWhiteSpace(value) ? value : null;
}
