using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Services.Rules.Closures;

/// <summary>
/// A person's quick close of an engine Task (spaarke-rules-engine-r1 task 409a; FR-19, FR-23; design 6.2, 8.7, 8.8): the outcome and the status
/// triple are written in one conditional write together with the <c>firstCompletes</c> siblings the close closes by block, and then the
/// completion Action the Task type declares is recorded and enqueued once (task 403's keyed claim).
/// </summary>
/// <remarks>
/// <para><b>Order (decisions of 2026-12-11, <c>notes/task-409-closure-endpoints.md</c>).</b> The route filters (internal caller, Write on the
/// Task as the caller) have already answered. Then: (1) the request shape (400); (2) the Task read app-only (uniform 404 when gone); (3) the
/// right check over the SAME seam as the interactive commit (<see cref="ActionRightSource"/>, asked for the Task's source Action): with the
/// production source, <see cref="ClosureCodes.Unavailable"/> (503) BEFORE any write; a right that is not the Action's is the uniform 404;
/// (4) the release (catalog outcome valid for the Task type, 400; the member's close mode and class, design 8.7); (5) an already-closed Task:
/// the same outcome again is a 200 that re-runs the enqueue, another outcome is 409; (6) the siblings, each checked as the caller (403
/// <see cref="ClosureCodes.SiblingNotWritable"/>, no sibling named); (7) ONE all-or-nothing write (<see cref="EngineEventWriter.CloseAsync"/>);
/// (8) <see cref="CompletionActionEnqueuer.RecordAsync"/>: a failure there keeps the close and answers 503
/// <see cref="ClosureCodes.CompletionNotEnqueued"/>.</para>
/// <para><b>Identity.</b> The caller's rights are asked as the caller (the route filter, and <see cref="ClosureCaller.CanWrite"/> per sibling).
/// The rows are written app-only through the engine route, as the person (<see cref="EngineEventUpdate.ClosedBy"/>, in the outcome's
/// provenance). Logs carry ids and codes only (ADR-015).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the generic complete core (<c>EventsCapability</c>: status only,
/// no outcome, no siblings, no completion Action), <see cref="ClosureGroupDecision"/> and <see cref="CompletionActionEnqueuer"/> (decisions and
/// the enqueue, never a close). (2) Extension: the complete core cannot write the engine's writer-only outcome or run the engine's claim; this
/// composes the three existing pieces and adds only the order and the answers. (3) Cost of doing nothing: closing a Task cannot drive the next
/// steps (FR-19) and a completed <c>firstCompletes</c> member leaves false misses open (FR-05).</para>
/// </remarks>
internal sealed class ClosureService
{
    private readonly IGenericEntityService _dataverse;
    private readonly EngineEventWriter _writer;
    private readonly CompletionActionEnqueuer _completions;
    private readonly IServiceProvider _services;
    private readonly ILogger<ClosureService> _logger;

    public ClosureService(
        IGenericEntityService dataverse, EngineEventWriter writer, CompletionActionEnqueuer completions, IServiceProvider services, ILogger<ClosureService> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _completions = completions ?? throw new ArgumentNullException(nameof(completions));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Decision B2: the interactive commit's right source, shared (one implementation for commit and close, task 408b part B). Production
    /// never sets it, so <see cref="InteractiveRulesService.NoActionRightSource"/> answers Unavailable and every close is
    /// <see cref="ClosureCodes.Unavailable"/>; tests set it to reach the full path.
    /// </summary>
    internal ActionRightSource RightSource { get; init; } = InteractiveRulesService.NoActionRightSource;

    /// <summary>The applied release as a close reads it. Production: the rule store's current release; tests set a small one.</summary>
    internal Func<CancellationToken, Task<ClosureRelease?>>? ReleaseSource { get; init; }

    /// <summary>Quick-closes <paramref name="taskId"/> as <paramref name="caller"/> (see the class remarks for the order).</summary>
    internal async Task<ClosureResult> CloseAsync(
        Guid taskId, TaskCloseRequest? request, ClosureCaller caller, bool bulk, string correlationId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);

        // (1) Shape. Nothing about a record is told here: the route filter has answered for the Task already.
        if (taskId == Guid.Empty || request is null || request.RightId is not { } rightId || rightId == Guid.Empty || string.IsNullOrWhiteSpace(request.Outcome))
            return ClosureResult.Refused(StatusCodes.Status400BadRequest, ClosureCodes.InvalidRequest, "The request needs an outcome and the rightId of the Task.");
        if (!TryParseOutcome(request.Outcome, out var outcome))
            return ClosureResult.Refused(StatusCodes.Status400BadRequest, ClosureCodes.InvalidOutcome, "The outcome is not a completion outcome.");
        if (request.CompletedDate is { } given && given > caller.Today)
            return ClosureResult.Refused(StatusCodes.Status400BadRequest, ClosureCodes.FutureCompletion, "A completion date cannot be in the future.");
        var completedOn = request.CompletedDate ?? caller.Today;
        var choice = CompletionOutcomeChoice.Of(outcome);

        // (2) The Task, app-only.
        var task = await ReadTaskAsync(taskId, ct).ConfigureAwait(false);
        if (task is null)
            return ClosureResult.Refused(ClosureRefusal.NotFound);
        if (!EngineEventColumns.IsEngineStamped(task))
            return ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.NotEngineTask, "Only a Task the rules engine created can be closed here.");

        var sourceAction = task.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction)?.Id
                           ?? task.GetAttributeValue<EntityReference>(EngineEventCreator.RegardingEventColumn)?.Id;
        if (sourceAction is not { } action || action == Guid.Empty)
            return ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.NoSourceAction, "The Task names no source Action.");

        // (3) The right (decision B2): the same seam as the interactive commit, asked for the Task's source Action, BEFORE any write.
        switch (await RightSource(action, rightId, ct).ConfigureAwait(false))
        {
            case ActionRightCheck.Matches:
                break;
            case ActionRightCheck.Mismatch:
                _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: the close names a right that is not its Action's; nothing written.", taskId);
                return ClosureResult.Refused(ClosureRefusal.NotFound);
            default:
                _logger.LogInformation("[RULES-CLOSE] Task {TaskId}: the Action's right cannot be confirmed on the server; nothing written.", taskId);
                return ClosureResult.Refused(StatusCodes.Status503ServiceUnavailable, ClosureCodes.Unavailable,
                    "Closing a Task here is not available yet: the Task's right cannot be confirmed.");
        }

        // (4) The release: the outcome must be one the catalog declares for the Task type; the member's close mode and class (design 8.7).
        var release = await LoadReleaseAsync(ct).ConfigureAwait(false);
        if (release is null)
            return ClosureResult.Refused(StatusCodes.Status503ServiceUnavailable, ClosureCodes.ReleaseUnavailable, "No rules release is applied now. Try again.");

        if (Text(task, CreateTaskHandler.TypeCodeColumn) is not { } typeCode)
            return ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.NoTaskType, "The Task has no Task type.");
        switch (ClosureGroupDecision.OutcomeRefusal(release.Catalog, typeCode, outcome))
        {
            case null:
                break;
            case CloseCodes.OutcomeNotInCatalog:
                return ClosureResult.Refused(StatusCodes.Status400BadRequest, CloseCodes.OutcomeNotInCatalog, "The outcome is not one this Task type can be closed with.");
            case var refusal:
                return ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, refusal, "The Task type is not in the applied release's catalog.");
        }

        var blockId = Text(task, EngineEventColumns.BlockId);
        var memberKey = Text(task, EngineEventColumns.MemberKey);
        var group = Text(task, EngineEventColumns.ClosureGroup);
        ClosureMemberRule? member = null;
        if (blockId is not null && memberKey is not null)
        {
            if (!int.TryParse(Text(task, EngineEventColumns.RuleVersion), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var version)
                || release.FindMember(Text(task, EngineEventColumns.RuleKey)!, version, memberKey) is not { } found)
            {
                return ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.MemberUnknown,
                    "The Task's rule member is not in the applied release, so how it closes is not known.");
            }

            member = found;
            if (member.CloseMode == ContentCloseMode.Decision)
            {
                // Design 8.7: a decision member is never quick-closed; in bulk it is refused with the reason.
                return ClosureResult.Refused(StatusCodes.Status400BadRequest, ClosureCodes.DecisionMember,
                    bulk ? "A decision task cannot be closed in bulk; open it in the decision flow." : "A decision task cannot be quick-closed; open it in the decision flow.");
            }

            if (member.Class == ContentTaskClass.Mandatory && outcome != ContentCompletionOutcome.Completed)
            {
                // Design 8.7: closing a Mandatory member any way other than Completed needs confirm at least (task 409b).
                return ClosureResult.Refused(StatusCodes.Status400BadRequest, ClosureCodes.NeedsConfirm,
                    "A mandatory task can be quick-closed only as Completed; other outcomes need a confirmation.");
            }
        }

        // (5) Already closed: the same close again re-runs the enqueue (decision 2); another outcome is a conflict.
        var stored = task.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)?.Value;
        if (stored is not { } status || !EventStatusCode.IsOpenWork(status))
        {
            if (task.GetAttributeValue<OptionSetValue>(EngineEventColumns.CompletionOutcome)?.Value == choice
                && stored == EngineEventWriter.ClosureStatusFor(choice))
            {
                return await RecordCompletionAsync(taskId, rightId, outcome, completedOn, release.Catalog, choice, 0, 0, repeated: true, correlationId, ct).ConfigureAwait(false);
            }

            return ClosureResult.Refused(StatusCodes.Status409Conflict, ClosureCodes.AlreadyClosed, "The Task is already closed with another outcome.");
        }

        // (6) The firstCompletes siblings (task 403's decision), each a row the caller must be able to write (decision 3).
        var siblings = new List<Entity>();
        var awaitingConfirmation = 0;
        if (member is not null && group is not null)
        {
            var members = await ReadBlockAsync(blockId!, group, ct).ConfigureAwait(false);
            var ids = ClosureGroupDecision.SiblingsClosedBy(member.Policy, outcome,
                new StoredBlockMember(taskId, blockId!, group, Open: true),
                members.Select(m => new StoredBlockMember(m.Id, Text(m, EngineEventColumns.BlockId)!, Text(m, EngineEventColumns.ClosureGroup), IsOpen(m))));
            if (ids.Count > 0 && member.CloseGate != ContentGate.Auto)
            {
                // ADR-041: the group's automatic closes are gated; the siblings stay open for a person to confirm (task 409b).
                awaitingConfirmation = ids.Count;
            }
            else
            {
                siblings.AddRange(ids.Select(id => members.First(m => m.Id == id)));
            }
        }

        foreach (var sibling in siblings)
        {
            bool writable;
            try
            {
                writable = await caller.CanWrite(sibling.Id, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: a sibling's access check failed ({ExceptionType}); nothing written.", taskId, ex.GetType().Name);
                writable = false;
            }

            if (!writable)
            {
                return ClosureResult.Refused(StatusCodes.Status403Forbidden, ClosureCodes.SiblingNotWritable,
                    "Closing this Task also closes other tasks of its group, and you cannot change all of them.");
            }
        }

        // (7) One all-or-nothing write of the Task and its siblings, under the close's run id (decision 4).
        var route = new EngineRunRoute(EngineRunKind.Closure, ClosureRunId.For(taskId, choice));
        var closes = new List<EngineEventUpdate> { Close(task, choice, outcome == ContentCompletionOutcome.Completed ? completedOn : null, caller.SystemUserId) };
        closes.AddRange(siblings.Select(s => Close(s, CompletionOutcomeChoice.ClosedByBlock, null, caller.SystemUserId)));
        var written = await _writer.CloseAsync(route, closes, ct).ConfigureAwait(false);
        switch (written.Outcome)
        {
            case EngineEventWriteOutcome.Written:
                break;
            case EngineEventWriteOutcome.NotFound:
                return ClosureResult.Refused(ClosureRefusal.NotFound);
            case EngineEventWriteOutcome.Conflict:
                return ClosureResult.Refused(StatusCodes.Status409Conflict, ClosureCodes.RowChanged, "The Task or a task of its group changed while it was closed. Try again.");
            case EngineEventWriteOutcome.Refused when written.ReasonCode == EngineEventWriter.NotOpenCode:
                return ClosureResult.Refused(StatusCodes.Status409Conflict, ClosureCodes.AlreadyClosed, "The Task or a task of its group was closed meanwhile. Try again.");
            default:
                _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: the close was refused ({ReasonCode}); nothing written.", taskId, written.ReasonCode);
                return ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.WriteRefused, "The Task cannot be closed.", written.ReasonCode);
        }

        // (8) The completion Action (claim-idempotent); a failure keeps the close (decision 2).
        return await RecordCompletionAsync(taskId, rightId, outcome, completedOn, release.Catalog, choice, siblings.Count, awaitingConfirmation, repeated: false, correlationId, ct)
            .ConfigureAwait(false);
    }

    private async Task<ClosureResult> RecordCompletionAsync(
        Guid taskId, Guid rightId, ContentCompletionOutcome outcome, DateOnly completedOn, CatalogSet catalog, int choice, int siblingsClosed,
        int awaitingConfirmation, bool repeated, string correlationId, CancellationToken ct)
    {
        CompletionRecordResult recorded;
        try
        {
            recorded = await _completions.RecordAsync(
                new RecordedTaskOutcome(rightId, taskId, outcome, LocalDate.FromDateOnly(completedOn), CompletionCause.Person), catalog, correlationId, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError("[RULES-CLOSE] Task {TaskId}: closed, but its completion Action was not enqueued ({ExceptionType}).", taskId, ex.GetType().Name);
            return NotEnqueued(null);
        }

        if (recorded.State is CompletionRecordState.Refused or CompletionRecordState.Unavailable)
        {
            _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: closed, but its completion Action was not enqueued ({ReasonCode}).", taskId, recorded.Code);
            return NotEnqueued(recorded.Code);
        }

        _logger.LogInformation("[RULES-CLOSE] Task {TaskId} closed ({Outcome}); {Siblings} sibling(s) closed by block; completion {Completion}.",
            taskId, outcome, siblingsClosed, recorded.State);
        return ClosureResult.Ok(new TaskCloseResponse(
            taskId, outcome.ToString(), EventStatusCode.GetDisplayName(EngineEventWriter.ClosureStatusFor(choice)), siblingsClosed, awaitingConfirmation,
            recorded.State.ToString(), recorded.ActionEventId, repeated));

        static ClosureResult NotEnqueued(string? reason) => ClosureResult.Refused(StatusCodes.Status503ServiceUnavailable, ClosureCodes.CompletionNotEnqueued,
            "The Task was closed, but its next steps were not started. Close it again with the same outcome to retry.", reason);
    }

    /// <summary>A close of one row: its outcome, the outcome's status (and date only with Completed) and the person, stamped by the row's own rule key.</summary>
    private static EngineEventUpdate Close(Entity row, int choice, DateOnly? completedOn, Guid person) =>
        new(row.Id, new EngineEventStamp(Text(row, EngineEventColumns.RuleKey)!, Text(row, EngineEventColumns.RuleVersion)!,
            Text(row, EngineEventColumns.ReleaseId)!, Text(row, EngineEventColumns.ContentHash)!))
        {
            CompletionOutcome = choice,
            StatusCode = EngineEventWriter.ClosureStatusFor(choice),
            CompletedDate = EngineEventWriter.ClosureStatusFor(choice) == EventStatusCode.Completed ? completedOn : null,
            ClosedBy = person,
        };

    private async Task<ClosureRelease?> LoadReleaseAsync(CancellationToken ct)
    {
        if (ReleaseSource is { } source)
            return await source(ct).ConfigureAwait(false);

        var load = await _services.GetRequiredService<RuleStore>()
            .LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, ct).ConfigureAwait(false);
        return load.State == RuleStoreLoadState.Loaded && load.Index is { } index ? ClosureRelease.From(index.Content) : null;
    }

    private static readonly string[] TaskColumns =
    [
        EngineEventColumns.Source, EngineEventColumns.RuleKey, EngineEventColumns.RuleVersion, EngineEventColumns.ReleaseId, EngineEventColumns.ContentHash,
        EngineEventColumns.BlockId, EngineEventColumns.MemberKey, EngineEventColumns.ClosureGroup, EngineEventColumns.SourceAction,
        EngineEventColumns.CompletionOutcome, EngineEventCreator.RegardingEventColumn, CreateTaskHandler.TypeCodeColumn, EventStateColumns.StatusCode,
    ];

    private async Task<Entity?> ReadTaskAsync(Guid taskId, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(TaskColumns), TopCount = 1 };
        query.Criteria.AddCondition($"{EngineEventColumns.Table}id", ConditionOperator.Equal, taskId);
        return (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
    }

    /// <summary>The engine rows of one block and closure group (the sibling candidates), app-only.</summary>
    private async Task<IReadOnlyList<Entity>> ReadBlockAsync(string blockId, string group, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(TaskColumns) };
        query.Criteria.AddCondition(EngineEventColumns.BlockId, ConditionOperator.Equal, blockId);
        query.Criteria.AddCondition(EngineEventColumns.ClosureGroup, ConditionOperator.Equal, group);
        return (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities
            .Where(EngineEventColumns.IsEngineStamped)
            .ToList();
    }

    private static bool IsOpen(Entity row) =>
        row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)?.Value is { } status && EventStatusCode.IsOpenWork(status);

    /// <summary>The outcome by its exact catalog name (never a number, never another case).</summary>
    internal static bool TryParseOutcome(string? text, out ContentCompletionOutcome outcome)
    {
        foreach (var value in Enum.GetValues<ContentCompletionOutcome>())
        {
            if (string.Equals(value.ToString(), text, StringComparison.Ordinal))
            {
                outcome = value;
                return true;
            }
        }

        outcome = default;
        return false;
    }

    private static string? Text(Entity row, string column) =>
        row.GetAttributeValue<string>(column) is { } value && !string.IsNullOrWhiteSpace(value) ? value : null;
}
