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
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;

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

    /// <summary>Every code, for the length test.</summary>
    internal static readonly IReadOnlyList<string> All =
        [TaskNotFound, NotEngineTask, NoSourceAction, RecordsNothing, NoTaskType, StampMismatch, EngineRightUntrusted, RightMismatch];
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

    /// <summary><c>sha256:</c> and 64 lowercase hex digits over the canonical JSON of the scheme, the right, the code and the period.</summary>
    internal static string For(Guid rightId, string actionTypeCode, int period)
    {
        if (rightId == Guid.Empty)
            throw new ArgumentException("The right is required.", nameof(rightId));
        ArgumentException.ThrowIfNullOrWhiteSpace(actionTypeCode);
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("actionTypeCode", actionTypeCode);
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

/// <summary>A Task outcome as recorded, given to <see cref="CompletionActionEnqueuer"/>. Ids, a code and a date only (ADR-015).</summary>
/// <param name="RightId">The right the caller says the Task is about: a cross-check only (task 411c R3, uac-r2 ruling C). The key's right and the
/// evaluation's right are the completed Task's own <c>sprk_engineright</c>; a caller's right that is not it records nothing.</param>
/// <param name="TaskEventId">The completed Task's <c>sprk_event</c> row. Its type code, block, member and stamps are read from the row.</param>
/// <param name="Outcome">The catalog outcome recorded.</param>
/// <param name="CompletionDate">The completion date (the completion Action's base date).</param>
/// <param name="Cause">How the Task was closed: only a person's close records a completion Action.</param>
/// <param name="Period">The period the Task is for (a renewal's period number), when it is periodic: the key's period.</param>
internal sealed record RecordedTaskOutcome(
    Guid RightId, Guid TaskEventId, ContentCompletionOutcome Outcome, LocalDate CompletionDate, CompletionCause Cause, int? Period = null);

/// <summary>How a completion record ended.</summary>
internal enum CompletionRecordState
{
    /// <summary>The completion Action was recorded by this recorder and its evaluation enqueued.</summary>
    Enqueued,

    /// <summary>Another recorder already holds the key (an earlier Task close, or the IP raise): nothing new recorded, nothing enqueued.</summary>
    AlreadyRecorded,

    /// <summary>The outcome records no completion Action.</summary>
    NothingToRecord,

    /// <summary>Refused for good (<see cref="CompletionRecordResult.Code"/>).</summary>
    Refused,

    /// <summary>A check of the one server create faulted: nothing written; the caller retries.</summary>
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
/// <para><b>Rows and identity.</b> The Action is filed under the completed Task's source Action (uac-r2 condition C4: the one parent an engine
/// row is filed under) and carries the completed Task's rule stamps (the rule whose Task recorded it). App-only, background (PersonLessWriters:
/// no person is recorded; the person who closed the Task is the closing route's to record, task 409).</para>
/// <para><b>Not here.</b> The Task close itself (status triple through <c>EventStateColumns</c>; waits on owner question Q-404-1); the IP raise path and the renewal-state-first
/// ordering (wave 3b K1: record the W5 renewal state for period N BEFORE enqueueing, task 405); the facts a confirm close collects and the
/// Action's regarding member, which the evaluation job does not read yet (hand-off to 409 and 401).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>CompletionActions.Decide</c> (pure decision),
/// <see cref="IEngineEventCreator"/> (the engine create and claim), <see cref="EvaluateActionJobHandler.CreateJob"/> and
/// <see cref="JobSubmissionService"/> (the job). (2) Extension: this composes them; none records an Action from a Task outcome. A new commit
/// service was not built (U-01). (3) Cost of doing nothing: a completed renewal never plans the next period (FR-07).</para>
/// </remarks>
internal sealed class CompletionActionEnqueuer
{
    private readonly IGenericEntityService _dataverse;
    private readonly IEngineEventCreator _creator;
    private readonly JobSubmissionService _jobs;
    private readonly ILogger<CompletionActionEnqueuer> _logger;

    public CompletionActionEnqueuer(
        IGenericEntityService dataverse, IEngineEventCreator creator, JobSubmissionService jobs, ILogger<CompletionActionEnqueuer> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _creator = creator ?? throw new ArgumentNullException(nameof(creator));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Records the completion Action <paramref name="outcome"/> declares under <paramref name="catalog"/>, and enqueues its evaluation.</summary>
    internal async Task<CompletionRecordResult> RecordAsync(RecordedTaskOutcome outcome, CatalogSet catalog, string correlationId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        if (outcome.RightId == Guid.Empty || outcome.TaskEventId == Guid.Empty)
            throw new ArgumentException("The right and the Task are required.", nameof(outcome));

        var task = await ReadTaskAsync(outcome.TaskEventId, ct).ConfigureAwait(false);
        if (task is null)
            return new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.TaskNotFound);
        if (!EngineEventColumns.IsEngineStamped(task))
            return new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.NotEngineTask);

        // Review F1: the type code is not writer-only, so a person can clear it; a blank code is a refusal, never an exception from Decide.
        if (Text(task, CreateTaskHandler.TypeCodeColumn) is not { } taskTypeCode)
            return new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.NoTaskType);

        var blockId = Text(task, EngineEventColumns.BlockId);
        var memberKey = Text(task, EngineEventColumns.MemberKey);
        var hasMember = blockId is not null && memberKey is not null;
        var decision = CompletionActions.Decide(new TaskCompletion
        {
            TaskId = outcome.TaskEventId.ToString("D", CultureInfo.InvariantCulture),
            TaskTypeCode = taskTypeCode,
            Outcome = outcome.Outcome,
            CompletionDate = outcome.CompletionDate,
            Cause = outcome.Cause,
            BlockId = hasMember ? blockId : null,
            MemberKey = hasMember ? memberKey : null,
        }, catalog);
        if (decision.Action is not { } action)
            return new CompletionRecordResult(CompletionRecordState.NothingToRecord, CompletionCodes.RecordsNothing);

        // uac-r2 409a pass 2 K2: the engine's writer-only source Action only, never the person-editable regarding lookup (the close agrees).
        var sourceAction = task.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction)?.Id;
        if (sourceAction is not { } parent || parent == Guid.Empty)
            return new CompletionRecordResult(CompletionRecordState.Refused, CompletionCodes.NoSourceAction);

        // uac-r2 409a K3: the stamps are writer-only on BFF paths only, so the link to the Action is re-derived from what a person cannot set
        // natively (the Task's creator and its intent key) before anything is filed under that Action.
        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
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

        var key = outcome.Period is { } period ? CompletionActionKey.For(rightId, action.TypeCode, period) : action.ActionId;
        var route = new EngineRunRoute(EngineRunKind.Evaluation, CompletionActionKey.RunIdFor(key, outcome.TaskEventId.ToString("D")));
        var stamp = new EngineEventStamp(
            Text(task, EngineEventColumns.RuleKey)!, Text(task, EngineEventColumns.RuleVersion)!, Text(task, EngineEventColumns.ReleaseId)!,
            Text(task, EngineEventColumns.ContentHash)!);
        var create = new EngineEventCreate(parent, rightId, key, stamp, EngineConfirmationState.AutoCreated, EngineConfidenceBand.Green)
        {
            Columns = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [CreateTaskHandler.NameColumn] = action.TypeCode.Length > CreateTaskHandler.NameMaxLength ? action.TypeCode[..CreateTaskHandler.NameMaxLength] : action.TypeCode,
                [CreateTaskHandler.TypeCodeColumn] = action.TypeCode,
                [EngineEventColumns.BaseDate] = CreateTaskHandler.DateText(action.BaseDate),
            },
        };

        var created = await _creator.CreateAsync(route, create, correlationId, ct).ConfigureAwait(false);
        Guid actionEventId;
        switch (created.Outcome)
        {
            case EngineEventCreateOutcome.Created when created.EventId is { } id:
                actionEventId = id;
                break;
            case EngineEventCreateOutcome.ClaimHeld:
                var holder = await _creator.FindClaimAsync(key, ct).ConfigureAwait(false);
                var ours = holder?.RunId is { } run && string.Equals(run, route.RunId.ToString("D"), StringComparison.OrdinalIgnoreCase);
                if (!ours || holder!.EventId == Guid.Empty)
                {
                    _logger.LogInformation("[RULES-COMPLETION] Task {TaskId}: its completion Action is already recorded ({ActionId}); nothing new.",
                        outcome.TaskEventId, holder?.EventId ?? created.EventId);
                    return new CompletionRecordResult(CompletionRecordState.AlreadyRecorded, null, holder?.EventId ?? created.EventId);
                }

                actionEventId = holder.EventId;
                break;
            case EngineEventCreateOutcome.Refused:
                return new CompletionRecordResult(CompletionRecordState.Refused, created.Code);
            default:
                return new CompletionRecordResult(CompletionRecordState.Unavailable, created.Code);
        }

        await _jobs.SubmitJobAsync(EvaluateActionJobHandler.CreateJob(new EvaluateActionPayload(actionEventId, rightId), correlationId), ct)
            .ConfigureAwait(false);
        _logger.LogInformation("[RULES-COMPLETION] Task {TaskId}: completion Action {ActionId} recorded; its evaluation is enqueued for right {RightId}.",
            outcome.TaskEventId, actionEventId, rightId);
        return new CompletionRecordResult(CompletionRecordState.Enqueued, null, actionEventId);
    }

    private async Task<Entity?> ReadTaskAsync(Guid taskId, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table)
        {
            ColumnSet = new ColumnSet([.. EngineTaskOrigin.TaskColumns, EngineEventColumns.BlockId, CreateTaskHandler.TypeCodeColumn, EngineEventColumns.EngineRight]),
            TopCount = 1,
        };
        query.Criteria.AddCondition($"{EngineEventColumns.Table}id", ConditionOperator.Equal, taskId);
        return (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
    }

    private static string? Text(Entity row, string column) =>
        row.GetAttributeValue<string>(column) is { } value && !string.IsNullOrWhiteSpace(value) ? value : null;
}
