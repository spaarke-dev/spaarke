using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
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
/// Task as the caller) have already answered. Then: (1) the request shape (400); (2) the Task read app-only (uniform 404 when gone), then
/// the caller's Read and Write on the Task's source Action, as the caller (task 409c: 403
/// <see cref="ClosureCodes.SourceActionNotWritable"/>, the same for an absent Action, #4436), then the origin check below; (3) the
/// right (<see cref="ClosureRight"/>, task 408b B1), BEFORE any write: the Task's own stamped right that cannot be trusted is
/// <see cref="ClosureCodes.RightUnavailable"/> (503), an Action without the same right 422 <see cref="ClosureCodes.RightLinkMismatch"/>, and only then a request
/// that names another right the uniform 404; the write in (7) asks the row's right again;
/// (4) the release (catalog outcome valid for the Task type, 400; the member's close mode and class, design 8.7); (5) an already-closed Task:
/// the same outcome again is a 200 that re-runs the enqueue, another outcome is 409; (6) the siblings, each checked as the caller (403
/// <see cref="ClosureCodes.SiblingNotWritable"/>, no sibling named); (7) ONE all-or-nothing write (<see cref="EngineEventWriter.CloseAsync"/>);
/// (8) <see cref="CompletionActionEnqueuer.RecordAsync"/>: a failure there keeps the close and answers 503
/// <see cref="ClosureCodes.CompletionNotEnqueued"/>, or 422 <see cref="ClosureCodes.CompletionRefused"/> when a retry cannot help.</para>
/// <para><b>Renewals (task 405b).</b> Closing a renewal period's due or grace Task as Completed also tells IP the period is paid, between (7) and (8),
/// behind the default-off renewals switch (<c>ClosureService.Renewal.cs</c>). Its completion Action is keyed on the period, switch on or off.</para>
/// <para><b>Stamps a person can forge natively (uac-r2 409a K3).</b> The engine stamp columns are writer-only on BFF paths only, not
/// field-secured. So before (3), and after the caller's check, the Task's link to its source Action is re-derived from what a person cannot set (<see cref="EngineTaskOrigin"/>:
/// the Task's creator and its intent key; 422 <see cref="ClosureCodes.StampMismatch"/>), and in (6) a sibling is closed only when the stored block
/// plan of the Task's run names it (a run that is not trusted: 422 <see cref="ClosureCodes.BlockPlanUntrusted"/>; no plan: the Task alone,
/// <see cref="ClosureCodes.BlockPlanUnavailable"/>; a row the plan does not name: left open, <see cref="ClosureCodes.SiblingNotInPlan"/>; a
/// member the plan names that the block does not hold now: reported, <see cref="ClosureCodes.SiblingNotFound"/>; one that is not trusted to be about the Task's right: left open, <see cref="ClosureCodes.SiblingRightMismatch"/>).</para>
/// <para><b>A deleted source Action (task 405b).</b> The check in (2) needs that Action, so a Task whose Action was deleted is refused before anything is
/// written, with its own answer: 422 <see cref="ClosureCodes.SourceActionDeleted"/>. It is given to a caller who may write the Task (the route
/// filters), from the Task's own row, or, for an Action deleted after the caller's check in (2) passed, from the origin check.</para>
/// <para><b>Identity.</b> The caller's rights are asked as the caller (the route filter, and <see cref="ClosureCaller.CanWrite"/> for the source
/// Action (task 409c) and per sibling).
/// The rows are written app-only through the engine route, as the person (<see cref="EngineEventUpdate.ClosedBy"/>, in the outcome's
/// provenance). Logs carry ids and codes only (ADR-015).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the generic complete core (<c>EventsCapability</c>: status only,
/// no outcome, no siblings, no completion Action), <see cref="ClosureGroupDecision"/> and <see cref="CompletionActionEnqueuer"/> (decisions and
/// the enqueue, never a close). (2) Extension: the complete core cannot write the engine's writer-only outcome or run the engine's claim; this
/// composes the three existing pieces and adds only the order and the answers. (3) Cost of doing nothing: closing a Task cannot drive the next
/// steps (FR-19) and a completed <c>firstCompletes</c> member leaves false misses open (FR-05).</para>
/// </remarks>
internal sealed partial class ClosureService
{
    private readonly IGenericEntityService _dataverse;
    private readonly EngineEventWriter _writer;
    private readonly CompletionActionEnqueuer _completions;
    private readonly RunRecorder _runs;
    private readonly IServiceProvider _services;
    private readonly ILogger<ClosureService> _logger;

    public ClosureService(
        IGenericEntityService dataverse, EngineEventWriter writer, CompletionActionEnqueuer completions, RunRecorder runs, IServiceProvider services,
        ILogger<ClosureService> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _completions = completions ?? throw new ArgumentNullException(nameof(completions));
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Task 408b B1: which right the row, its source Action and the request name. Production sets <see cref="ClosureRight.Over"/>, in
    /// <c>RulesModule.AddClosures</c> only (<c>RightSourceWiringGuardTests</c>). Without one, every close and confirm
    /// is <see cref="ClosureCodes.Unavailable"/>.
    /// </summary>
    internal ClosureRightSource RightSource { get; init; } = ClosureRight.None;

    /// <summary>The applied release as a close reads it. Production: the rule store's current release; tests set a small one.</summary>
    internal Func<CancellationToken, Task<ClosureRelease?>>? ReleaseSource { get; init; }

    /// <summary>The earliest completion date a close accepts (uac-r2 409a F2: a date the Dataverse date column and the calendar both hold).</summary>
    internal static readonly DateOnly EarliestCompletion = new(1900, 1, 1);

    /// <summary>
    /// The earliest completion date of a Task that was created at <paramref name="createdOn"/>. That time is UTC and the caller's local date of creation is at most one day before its UTC date, so the
    /// bound is the UTC date less one day (never refuses a true local date; refuses anything earlier).
    /// </summary>
    internal static DateOnly EarliestCompletionOf(DateTime createdOn) => DateOnly.FromDateTime(createdOn).AddDays(-1);

    /// <summary>
    /// Task 405b (uac-r2 item 7): how long a close's write and the steps after it (IP's outcome, the completion Action) may take, on a token of their own. They
    /// do not stop when the request is cancelled; a step this limit stops is answered as not done, and the same close again resumes there.
    /// </summary>
    internal static readonly TimeSpan DefaultAfterWriteLimit = TimeSpan.FromSeconds(60);

    /// <summary><see cref="DefaultAfterWriteLimit"/>; a test sets a short one.</summary>
    internal TimeSpan AfterWriteLimit { get; init; } = DefaultAfterWriteLimit;

    /// <summary>The most sibling candidates one close reads (uac-r2 409a F1): far above any block the engine creates; a larger set is refused.</summary>
    internal const int MaxBlockCandidates = 50;

    /// <summary>
    /// Quick-closes <paramref name="taskId"/> as <paramref name="caller"/> (see the class remarks for the order). A fault anywhere in the close
    /// (a read, the release, the right seam) answers 503 <see cref="ClosureCodes.Unavailable"/> rather than the global 500 (uac-r2 409a
    /// F2), and a fault of the write 503 <see cref="ClosureCodes.CloseUnconfirmed"/>; a request cancelled before the write stays cancelled. After it, the
    /// close is finished whatever the request does (<see cref="AfterWriteLimit"/>), and a fault there keeps the close (decision 2).
    /// </summary>
    internal async Task<ClosureResult> CloseAsync(
        Guid taskId, TaskCloseRequest? request, ClosureCaller caller, bool bulk, string correlationId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);

        try
        {
            return await CloseCoreAsync(taskId, request, caller, bulk, correlationId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError("[RULES-CLOSE] Task {TaskId}: the close faulted ({ExceptionType}); answered unavailable.", taskId, ex.GetType().Name);
            return ClosureResult.Refused(StatusCodes.Status503ServiceUnavailable, ClosureCodes.Unavailable, "The Task could not be closed now. Try again.");
        }
    }

    private async Task<ClosureResult> CloseCoreAsync(
        Guid taskId, TaskCloseRequest? request, ClosureCaller caller, bool bulk, string correlationId, CancellationToken ct)
    {
        // (1) Shape. Nothing about a record is told here: the route filter has answered for the Task already.
        if (ShapeOf(taskId, request?.Outcome, request?.RightId, request?.CompletedDate, caller, out var asked) is { } malformed)
            return malformed;
        var (rightId, outcome, choice, completedOn, _) = asked;

        // Task 408b-2: while no close takes a list, the answer is the same whatever is named, and nothing is read.
        var leaveOut = TaskChoiceDoor.Asks(request!.LeaveOut) ? request.LeaveOut : null;
        if (leaveOut is not null && !bulk && !ChoiceDoor.ClosingTakesAList)
            return LeaveOutNotAvailable();

        // (2) to (6) Everything that is read and asked before the write.
        var judged = await JudgeAsync(taskId, asked, caller, bulk, leaveOut is not null, ct).ConfigureAwait(false);
        if (judged.Refusal is { } refused)
            return refused;
        var (task, own, action, app) = (judged.Task!, judged.Own!, judged.Action, judged.App);
        if (judged.Notice is { } noticeKind)
            return await CloseNoticeAsync(noticeKind, own, action, rightId, outcome, completedOn, request.CompletedDate, caller, ct).ConfigureAwait(false);

        var release = judged.Release!;
        var renewalPeriod = judged.RenewalPeriod;

        // Task 405b: the completion Action is keyed on the renewal period for Completed and Abandoned only: the two outcomes IP can also raise for a period, so whichever side records first holds
        // the one key.
        var actionPeriod = outcome is ContentCompletionOutcome.Completed or ContentCompletionOutcome.Abandoned ? renewalPeriod : null;

        // (5) Already closed: the same close again re-runs the enqueue (decision 2); another outcome is a conflict.
        if (judged.State == TaskCloseState.ClosedWithTheOutcome)
        {
            // Task 408b-2: what was left out was decided at the close. The answer depends on nothing else: neither on whether that close left anything out, nor on who closed the Task.
            if (leaveOut is not null)
                return ClosureResult.Refused(StatusCodes.Status409Conflict, ClosureCodes.LeaveOutAlreadyClosed, AlreadyClosedTakesNoListText);

            // uac-r2 409a pass 2 F1: the repeat records the completion under the date the close STORED, never the retry's: a retry naming another
            // date is a conflict, a retry naming none uses the stored one. A stored close whose date cannot be read refuses (no guessed date).
            // Task 405b: a renewal's repeat first finishes its closure record and IP's outcome, on the record's own date (a person can edit the Task's).
            var closedOn = StoredCloseDate(task, task.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)!.Value);
            var resumed = await ResumeRenewalAsync(own, action, app, rightId, renewalPeriod, outcome, closedOn, request.CompletedDate, caller, ct).ConfigureAwait(false);
            if (resumed.Refusal is { } resumeRefused)
                return resumeRefused;

            ct.ThrowIfCancellationRequested();
            using var resuming = new CancellationTokenSource(AfterWriteLimit);
            var resumedRenewal = await FinishRenewalAsync(resumed.Close, action, app, resuming.Token).ConfigureAwait(false);
            if (resumedRenewal.Refusal is { } resumeStopped)
                return resumeStopped;

            return await RecordCompletionAsync(taskId, action, rightId, outcome, resumedRenewal.Close?.PaidOn ?? closedOn!.Value, release.Catalog, choice,
                    new SiblingCounts(0, 0, 0, null), repeated: true, correlationId, period: actionPeriod,
                    renewalAlreadyPaid: resumedRenewal.Close?.AlreadyPaid == true, renewalRecordNeedsCorrection: resumed.RowProblem is not null, resuming.Token)
                .ConfigureAwait(false);
        }

        if (judged.State == TaskCloseState.ClosedOtherwise)
            return ClosureResult.Refused(StatusCodes.Status409Conflict, ClosureCodes.AlreadyClosed, "The Task is already closed with another outcome.");

        var siblings = judged.Siblings;

        // Task 405b: IP's renewal row and the closure record, before the write.
        var renewal = await BeginRenewalAsync(own, action, app, rightId, renewalPeriod, outcome, completedOn, caller, ct).ConfigureAwait(false);
        if (renewal.Refusal is { } renewalRefused)
            return renewalRefused;

        // Task 408b-2: a close with a list has a record and an id of its own, opened before the write. Never for a renewal Task, which was refused above.
        StoredCloseChoice? openChoice = null;
        if (leaveOut is not null)
        {
            var begun = await BeginLeaveOutAsync(own, action, rightId, outcome, completedOn, leaveOut, release.Catalog, caller, ct).ConfigureAwait(false);
            if (begun.Refusal is { } leaveOutRefused)
                return leaveOutRefused;
            openChoice = begun.Opened;
        }

        // (7) One all-or-nothing write of the Task and its siblings, under the close's run id (decision 4), and with it the Task's closure record (task
        // 405b, uac-r2 item 2). From here on the request's own token is not used: a browser that goes away must not leave a written close unfinished.
        ct.ThrowIfCancellationRequested();
        using var closing = new CancellationTokenSource(AfterWriteLimit);
        var openRecord = renewal.Close?.OpenRecord;
        var route = new EngineRunRoute(EngineRunKind.Closure, openChoice?.Choice.CloseId ?? ClosureRunId.For(taskId, choice));
        var closes = new List<EngineEventUpdate> { Close(own, action, rightId, choice, completedOn, caller.SystemUserId) with { CloseId = openChoice?.Choice.CloseId } };
        closes.AddRange(siblings.Select(s => Close(s, action, rightId, CompletionOutcomeChoice.ClosedByBlock, completedOn, caller.SystemUserId)));
        EngineEventWriteResult written;
        try
        {
            var record = openChoice is not null ? _runs.CloseChoiceCompletion(openChoice)
                : openRecord is not null ? _runs.ClosureCompletion(openRecord, renewal.Close!.Closure) : null;
            written = await _writer.CloseAsync(route, closes, record, closing.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // uac-r2 (2026-12-23): the write may have gone through, so this answer never says that the Task was not closed.
            _logger.LogError("[RULES-CLOSE] Task {TaskId}: the close's write ended without an answer ({ExceptionType}, {Code}); the same close again finds out.",
                taskId, ex.GetType().Name, ClosureCodes.CloseUnconfirmed);
            return ClosureResult.Refused(StatusCodes.Status503ServiceUnavailable, ClosureCodes.CloseUnconfirmed,
                "We couldn't confirm that the task was closed. Try again; it won't be closed twice.");
        }

        switch (written.Outcome)
        {
            case EngineEventWriteOutcome.Written:
                break;
            case EngineEventWriteOutcome.NotFound when siblings.Count > 0:
                // uac-r2 409a K4: a row of the group went away between the read and the write (the caller holds Write on the Task, so this is
                // a change under the close, not an existence question): nothing was written; try again.
                return ClosureResult.Refused(StatusCodes.Status409Conflict, ClosureCodes.RowChanged, "The Task or a task of its group changed while it was closed. Try again.");
            case EngineEventWriteOutcome.NotFound:
                return ClosureResult.Refused(ClosureRefusal.NotFound);
            case EngineEventWriteOutcome.Conflict:
            case EngineEventWriteOutcome.Refused when written.ReasonCode == EngineEventWriter.MatchKeyChangedCode:
                return ClosureResult.Refused(StatusCodes.Status409Conflict, ClosureCodes.RowChanged, "The Task or a task of its group changed while it was closed. Try again.");
            case EngineEventWriteOutcome.Refused when written.ReasonCode == EngineEventWriter.NotOpenCode:
                return ClosureResult.Refused(StatusCodes.Status409Conflict, ClosureCodes.AlreadyClosed, "The Task or a task of its group was closed meanwhile. Try again.");
            default:
                _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: the close was refused ({ReasonCode}); nothing written.", taskId, written.ReasonCode);
                return ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.WriteRefused,
                    written.ReasonCode == ExecutorCodes.SealRefused ? CloseNotVerifiedText : "The Task cannot be closed.", written.ReasonCode);
        }

        if (openRecord is not null && openRecord.Closure != renewal.Close!.Closure)
        {
            _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: the open closure record of {PreviousCloser} was replaced by the close of {Closer}.",
                taskId, openRecord.Closure.ClosedBy, renewal.Close.Closure.ClosedBy);
        }

        if (renewal.RowProblem is { } rowProblem)
        {
            _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: closed as {Outcome}; IP's renewal row of its period needs correcting ({Code}) and the period is still open.",
                taskId, outcome, rowProblem);
        }

        // Task 405b: IP's outcome recorded, before the completion Action. The record was completed by the write above.
        var finished = await FinishRenewalAsync(renewal.Close is { } closed ? closed with { OpenRecord = null } : null, action, app, closing.Token).ConfigureAwait(false);
        if (finished.Refusal is { } renewalStopped)
            return renewalStopped;

        // (8) The completion Action (claim-idempotent); a failure keeps the close (decision 2).
        return await RecordCompletionAsync(taskId, action, rightId, outcome, completedOn, release.Catalog, choice,
                judged.Counts, repeated: false, correlationId, period: actionPeriod,
                renewalAlreadyPaid: finished.Close?.AlreadyPaid == true, renewalRecordNeedsCorrection: renewal.RowProblem is not null, closing.Token)
            .ConfigureAwait(false);
    }

    /// <summary>What a close asks for, once its shape is checked.</summary>
    private readonly record struct CloseAsk(Guid RightId, ContentCompletionOutcome Outcome, int Choice, DateOnly CompletedOn, DateOnly? Given);

    /// <summary>Step (1): the refusal of a request that no Task could be closed with, or null and what it asks for. Reads nothing.</summary>
    private static ClosureResult? ShapeOf(Guid taskId, string? outcomeName, Guid? right, DateOnly? completedDate, ClosureCaller caller, out CloseAsk asked)
    {
        asked = default;
        if (taskId == Guid.Empty || right is not { } rightId || rightId == Guid.Empty || string.IsNullOrWhiteSpace(outcomeName))
            return ClosureResult.Refused(StatusCodes.Status400BadRequest, ClosureCodes.InvalidRequest, "The request needs an outcome and the rightId of the Task.");
        if (!TryParseOutcome(outcomeName, out var outcome))
            return ClosureResult.Refused(StatusCodes.Status400BadRequest, ClosureCodes.InvalidOutcome, "The outcome is not a completion outcome.");
        if (completedDate is { } given && given > caller.Today)
            return ClosureResult.Refused(StatusCodes.Status400BadRequest, ClosureCodes.FutureCompletion, "A completion date cannot be in the future.");
        if (completedDate is { } early && early < EarliestCompletion)
            return ClosureResult.Refused(StatusCodes.Status400BadRequest, ClosureCodes.CompletionBeforeTask, "A completion date cannot be before the Task was created.");
        asked = new CloseAsk(rightId, outcome, CompletionOutcomeChoice.Of(outcome), completedDate ?? caller.Today, completedDate);
        return null;
    }

    /// <summary>Whether a Task that passed the checks is open.</summary>
    private enum TaskCloseState
    {
        Open = 0,

        /// <summary>It is closed, with the outcome the request names.</summary>
        ClosedWithTheOutcome,

        /// <summary>It is closed in another way.</summary>
        ClosedOtherwise,
    }

    /// <summary>What <see cref="JudgeAsync"/> found. With a <see cref="Refusal"/> nothing else is set.</summary>
    private sealed record JudgedClose(ClosureResult? Refusal)
    {
        public Entity? Task { get; init; }

        public VerifiedEngineRow? Own { get; init; }

        public Guid Action { get; init; }

        public Guid App { get; init; }

        /// <summary>Set for a notice on a right: nothing after it was looked at.</summary>
        public RightNoticeKind? Notice { get; init; }

        public ClosureRelease? Release { get; init; }

        public int? RenewalPeriod { get; init; }

        public TaskCloseState State { get; init; }

        /// <summary>The Tasks of its group that close with it, of an open Task.</summary>
        public IReadOnlyList<VerifiedEngineRow> Siblings { get; init; } = [];

        public SiblingCounts Counts { get; init; } = new(0, 0, 0, null);

        public static implicit operator JudgedClose(ClosureResult refusal) => new(refusal);
    }

    /// <summary>
    /// Steps (2) to (6): every read and every question of a close before its first write, for a close and for its preview (task 408b-2) alike. Writes nothing.
    /// <paramref name="withList"/>: Tasks are left out, or the person asks what could be: that needs Write on the right too, and no notice and no renewal Task takes it.
    /// </summary>
    private async Task<JudgedClose> JudgeAsync(Guid taskId, CloseAsk asked, ClosureCaller caller, bool bulk, bool withList, CancellationToken ct)
    {
        var (rightId, outcome, choice, _, completedDate) = asked;

        // (2) The Task, app-only.
        var task = await ReadTaskAsync(taskId, ct).ConfigureAwait(false);
        if (task is null)
            return ClosureResult.Refused(ClosureRefusal.NotFound);
        if (!EngineEventColumns.IsEngineStamped(task))
            return ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.NotEngineTask, "Only a Task the rules engine created can be closed here.");

        // uac-r2 409a F2: not before the Task existed.
        if (completedDate is { } dated && task.GetAttributeValue<DateTime?>(CreatedOnColumn) is { } createdOn && dated < EarliestCompletionOf(createdOn))
        {
            return ClosureResult.Refused(StatusCodes.Status400BadRequest, ClosureCodes.CompletionBeforeTask, "A completion date cannot be before the Task was created.");
        }

        // uac-r2 409a pass 2 K2: the engine's writer-only source Action, never the person-editable regarding lookup.
        var sourceAction = task.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction)?.Id;
        if (sourceAction is not { } action || action == Guid.Empty)
        {
            // Task 405b: the row alone answers here, so nothing is told about any other row.
            return EngineTaskOrigin.LostItsAction(task, await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false))
                ? SourceActionDeleted(taskId)
                : ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.NoSourceAction, "The Task names no source Action.");
        }

        // Task 409c (uac-r2 route pass K1, the first RightSourceWiringGuardTests precondition): the caller must hold Read and Write on the
        // source Action, asked AS THE CALLER with the route filter's own decision, before anything can record the completion Action (step 8, and
        // the repeat in step 5), and BEFORE the origin check (#4436): that check answers whether the Action exists, so an absent Action, one the
        // caller cannot read or write and a check fault are one constant answer that names no row.
        if (!await CallerMayChangeActionAsync(caller, taskId, action, ct).ConfigureAwait(false))
        {
            _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: the caller may not change its source Action {ActionId}; nothing written.", taskId, action);
            return ClosureResult.Refused(StatusCodes.Status403Forbidden, ClosureCodes.SourceActionNotWritable,
                "Closing this Task records its completion against the Action it was raised by, and you cannot change that Action.");
        }

        if (withList && bulk)
            return LeaveOutNotAccepted(BulkTakesNoList);

        // uac-r2 409a K3: the stamps are writer-only on BFF paths only (not field-secured), so before anything acts on the source Action the link
        // is re-derived from what a person cannot set natively: the Task created by this application and its intent key a CreateTask intent of that Action,
        // which must exist (EngineTaskOrigin; a person-recorded Action is a valid source).
        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (await EngineTaskOrigin.RefusalAsync(_dataverse, task, action, app, ct).ConfigureAwait(false) is { } stampRefusal)
        {
            // Task 405b: the Task is the engine's own and the caller's check has just found the Action, so it was deleted since. A read that faults throws.
            if (stampRefusal == EngineTaskOrigin.Reasons.ActionMissing)
                return SourceActionDeleted(taskId);

            // Task 405h: the Task is not verified, so nothing is closed, its group included.
            if (EngineTaskOrigin.Reasons.IsSeal(stampRefusal))
                return ClosureResult.Refused(SealRefusal(taskId, stampRefusal, "close", CloseNotVerifiedText));

            _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: its link to its source Action is not the engine's ({Reason}); nothing written.", taskId, stampRefusal);
            return ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.StampMismatch,
                "The Task's rules marking does not match the Action it names, so it cannot be closed here.");
        }

        // Task 405h: what the engine stamped is read from the verified row from here on.
        var own = EngineRowSeal.Verify(task, app).Verified!;

        // (3) The right (task 408b B1): the Task's own, its Action's and the request's must be one, BEFORE any write.
        switch (await RightSource(task, action, rightId, app, ct).ConfigureAwait(false))
        {
            case ClosureRightCheck.Matches:
                break;
            case (ClosureRightCheck.LinkMismatch or ClosureRightCheck.ActionMoved or ClosureRightCheck.ActionMovedMoveBackOnly or ClosureRightCheck.ActionWithoutRight) and var apart:
                _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: its right and its source Action {ActionId}'s are not the same ({Code}, {Check}); nothing written.",
                    taskId, action, ActionEvaluationCodes.RightLinkMismatch, apart);
                return ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.RightLinkMismatch, RightApartText(apart, own)
                    ?? "The Task and the Action it was raised by do not agree on what they are about, so the Task cannot be closed here.");
            case ClosureRightCheck.SourceActionUnproven:
                _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: its source Action {ActionId} names no source Action and is not verified ({Code}); nothing written.",
                    taskId, action, ClosureCodes.SourceActionUnproven);
                return ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.SourceActionUnproven,
                    "The Action this Task was raised by no longer names the Action it came from and could not be verified, so the Task cannot be closed here. Ask an administrator to check that Action.");
            case ClosureRightCheck.RequestMismatch:
                _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: the close names a right that is not the Task's; nothing written.", taskId);
                return ClosureResult.Refused(ClosureRefusal.NotFound);
            case ClosureRightCheck.NoTrustedRight:
                _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: it has no trusted right of its own; nothing written.", taskId);
                return ClosureResult.Refused(StatusCodes.Status503ServiceUnavailable, ClosureCodes.RightUnavailable,
                    "The Task cannot be closed here: it does not carry a right the server can trust.");
            default:
                _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: its right cannot be confirmed on the server; nothing written.", taskId);
                return ClosureResult.Refused(StatusCodes.Status503ServiceUnavailable, ClosureCodes.Unavailable,
                    "The Task cannot be closed here: its right cannot be confirmed.");
        }

        // Task 408b-2: a list changes what the right's Action brings, so the person needs Write on the right too.
        if (withList && !await CallerMayChangeRightAsync(caller, taskId, rightId, ct).ConfigureAwait(false))
        {
            _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: the caller may not change its right; a list needs that; nothing written.", taskId);
            return ClosureResult.Refused(StatusCodes.Status403Forbidden, ClosureCodes.RightNotWritable,
                "Leaving out Tasks needs the permission to change the right this Task is about, and you cannot change it. Nothing was stored.");
        }

        // Task 405d: a notice on a right, of exactly the kinds that are listed: its kind says how it is closed, never a release.
        if (withList && NoticeKinds.KindOf(own) is not null)
            return LeaveOutNotAccepted(BulkTakesNoList);
        if (NoticeKinds.KindOf(own) is { } noticeKind)
            return new JudgedClose(null) { Task = task, Own = own, Action = action, App = app, Notice = noticeKind };

        // (4) The release: the outcome must be one the catalog declares for the Task type; the member's close mode and class (design 8.7).
        var release = await LoadReleaseAsync(ct).ConfigureAwait(false);
        if (release is null)
            return ClosureResult.Refused(StatusCodes.Status503ServiceUnavailable, ClosureCodes.ReleaseUnavailable, "No rules release is applied now. Try again.");

        if (own.TypeCode is not { } typeCode)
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

        var blockId = own.BlockId;
        var memberKey = own.MemberKey;
        var group = own.ClosureGroup;
        ClosureMemberRule? member = null;
        if (blockId is not null && memberKey is null)
        {
            // uac-r2 409a K2: a block id without a member key is not a row the engine wrote, and how it closes is not known.
            return ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.BlockMismatch,
                "The Task's block marking is incomplete, so how it closes is not known.");
        }

        if (blockId is null && memberKey is not null)
        {
            // uac-r2 ruling on lone members (409a): the engine writes a member key on every Task and a block id only on block members (a
            // CycleSchedule renewal Task has none). Such a Task closes alone only when the RELEASE says its member key is not a block member of
            // its rule; the rule key and member key are the ones its intent key binds (EngineTaskOrigin, above), never the row's block column.
            // Otherwise it stays K2's block_mismatch, so a real member whose block id was blanked natively does not escape its block's rules.
            var loneRule = own.RuleKey;
            if (!int.TryParse(own.RuleVersion, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var loneVersion)
                || loneVersion < 1
                || release.BlockMembership(loneRule, loneVersion, memberKey) != ReleaseMembership.NotBlockMember)
            {
                _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: a member key without a block id, and the release does not say it is not a block member; nothing written.", taskId);
                return ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.BlockMismatch,
                    "The Task's block marking is incomplete, so how it closes is not known.");
            }

            // uac-r2 ruling on lone members' close mode: the CycleSchedule's close mode and class for this member key, at the Task's OWN rule
            // version (the one its intent key binds; held versions may disagree). No answer is the block path's member_unknown (fail closed);
            // a decision Task and a mandatory Task's non-Completed outcome are refused with the block members' own codes (design 8.7).
            if (EngineTaskOrigin.OwnVersionOf(own, action) is not { } ownVersion
                || release.FindLoneMember(loneRule, ownVersion, memberKey) is not { } lone)
            {
                return ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.MemberUnknown,
                    "The Task's rule member is not in the applied release, so how it closes is not known.");
            }

            // Task 405b (R2.4): before the close mode and class, so every renewal due or grace Task answers one code.
            if (await AbandonedRefusalAsync(taskId, rightId, memberKey, outcome, app, ct).ConfigureAwait(false) is { } abandonedRefused)
                return abandonedRefused;

            // Owner decision 2026-12-12: confirm-mode members may be quick-closed until there is a confirm dialog in production;
            // then quick close of a confirm member is refused 400 confirm_member, mirroring decision_member (design 8.7, "the rule sets the minimum").
            if (lone.CloseMode == ContentCloseMode.Decision)
            {
                return ClosureResult.Refused(StatusCodes.Status400BadRequest, ClosureCodes.DecisionMember,
                    bulk ? "A decision task cannot be closed in bulk; open it in the decision flow." : "A decision task cannot be quick-closed; open it in the decision flow.");
            }

            if (lone.Class == ContentTaskClass.Mandatory && outcome != ContentCompletionOutcome.Completed)
            {
                return ClosureResult.Refused(StatusCodes.Status400BadRequest, ClosureCodes.NeedsConfirm,
                    "A mandatory task can be quick-closed only as Completed; other outcomes need a confirmation.");
            }
        }

        if (blockId is not null && memberKey is not null)
        {
            var ruleKey = own.RuleKey;
            if (!int.TryParse(own.RuleVersion, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var version)
                || version < 1 || release.FindMember(ruleKey, version, memberKey) is not { } found)
            {
                return ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.MemberUnknown,
                    "The Task's rule member is not in the applied release, so how it closes is not known.");
            }

            // uac-r2 409a F1: the block id is the engine's own key for (source Action, rule, version); a row whose block id is not that key was
            // not written by the engine for this block, so it neither closes as a member nor names siblings.
            if (!string.Equals(blockId, BlockKeys.BlockId(action.ToString("D"), ruleKey, version), StringComparison.Ordinal))
            {
                _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: its block id is not its source Action's block for its rule; nothing written.", taskId);
                return ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.BlockMismatch,
                    "The Task's block marking does not match its Action and rule, so how it closes is not known.");
            }

            member = found;
            // Owner decision 2026-12-12: confirm-mode members may be quick-closed until there is a confirm dialog in production;
            // then quick close of a confirm member is refused 400 confirm_member, mirroring decision_member (design 8.7, "the rule sets the minimum").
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

        // Task 405b: the renewal period this Task is for, if any. The member key is the one the intent key binds (above).
        var renewalPeriod = RenewalPeriodOf(blockId, memberKey);

        // Task 408b-2: whatever the outcome.
        if (withList && renewalPeriod is not null)
            return LeaveOutNotAccepted("The closing of a renewal task does not take leaveOut.");

        // (5) Already closed: the caller answers it.
        var judged = new JudgedClose(null) { Task = task, Own = own, Action = action, App = app, Release = release, RenewalPeriod = renewalPeriod };
        var stored = task.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)?.Value;
        if (stored is not { } status || !EventStatusCode.IsOpenWork(status))
        {
            var same = task.GetAttributeValue<OptionSetValue>(EngineEventColumns.CompletionOutcome)?.Value == choice && stored == EngineEventWriter.ClosureStatusFor(choice);
            return judged with { State = same ? TaskCloseState.ClosedWithTheOutcome : TaskCloseState.ClosedOtherwise };
        }

        // Task 405b (uac-r2 ruling, 2026-12-22): the date becomes IP's paid date, so the person names it; today is never filled in for them.
        if (renewalPeriod is not null && outcome == ContentCompletionOutcome.Completed && completedDate is null && RenewalWritesOn)
        {
            return ClosureResult.Refused(StatusCodes.Status400BadRequest, ClosureCodes.CompletedDateRequired,
                "A renewal task is closed as Completed with the date its fee was paid. Give the completion date.");
        }

        // (6) The firstCompletes siblings (task 403's decision), each a row the caller must be able to write (decision 3).
        var siblings = new List<VerifiedEngineRow>();
        var awaitingConfirmation = 0;
        var notClosed = 0;
        string? notClosedCode = null;
        if (member is not null && group is not null)
        {
            // uac-r2 409a F1: the candidates are bounded by columns a person cannot set (the creator) and the Task's own source Action.
            if (task.GetAttributeValue<EntityReference>(CreatedByColumn)?.Id is not { } creator || creator == Guid.Empty)
            {
                return ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.BlockMismatch,
                    "The Task's creator is not known, so its group cannot be closed.");
            }

            var members = await ReadBlockAsync(blockId!, group, action, creator, ct).ConfigureAwait(false);
            if (members is null)
            {
                _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: its block holds more than {Max} candidates; nothing written.", taskId, MaxBlockCandidates);
                return ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.BlockMismatch,
                    "The Task's group is larger than a rules block can be, so it cannot be closed here.");
            }

            var ids = ClosureGroupDecision.SiblingsClosedBy(member.Policy, outcome,
                new StoredBlockMember(taskId, blockId!, group, Open: true),
                members.Select(m => new StoredBlockMember(m.Id, Text(m, EngineEventColumns.BlockId)!, Text(m, EngineEventColumns.ClosureGroup), IsOpen(m))));
            if (member.CloseGate != ContentGate.Auto)
            {
                // ADR-041: the group's automatic closes are gated; the siblings stay open for a person to confirm (task 409b).
                awaitingConfirmation = ids.Count;
            }
            else if (ClosureGroupDecision.ClosesSiblings(member.Policy, outcome, group))
            {
                // uac-r2 409a K3: a sibling is closed only when the engine's stored block plan for the Task's run names it (its block id, member
                // key, group and intent key). The block marking a person can set natively never decides it.
                var plan = await ReadBlockPlanAsync(task, action, rightId, ct).ConfigureAwait(false);
                if (plan.State == BlockPlanState.Untrusted && ids.Count > 0)
                {
                    _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: the run holding its block's plan is not trusted; nothing written.", taskId);
                    return ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.BlockPlanUntrusted,
                        "The rules run that planned the Task's group cannot be trusted, so the Task cannot be closed here.");
                }

                if (plan.State != BlockPlanState.Verified || !plan.Names(own, action))
                {
                    // Fail closed, never a guess: the Task alone is closed and its siblings are reported as left open.
                    if (ids.Count > 0)
                    {
                        _logger.LogInformation("[RULES-CLOSE] Task {TaskId}: its block's plan is not available; {Count} sibling(s) left open.", taskId, ids.Count);
                        (notClosed, notClosedCode) = (ids.Count, ClosureCodes.BlockPlanUnavailable);
                    }
                }
                else
                {
                    var unverified = 0;
                    var unplanned = 0;
                    foreach (var row in ids.Select(id => members.First(m => m.Id == id)))
                    {
                        // Task 405h: a sibling that is not verified is left out of the write; the rest of the group closes.
                        var verdict = EngineRowSeal.VerifyAndLog(row, app, _logger, "group close");
                        if (verdict.IsSealReason)
                        {
                            unverified++;
                        }
                        else if (verdict.Verified is { } named && !plan.Names(named, action))
                        {
                            unplanned++;
                        }
                        else if (verdict.Verified is { } sibling && sibling.RightId == rightId)
                        {
                            siblings.Add(sibling);
                        }
                        else
                        {
                            // Task 408b B1: only when its own right is the Task's (the writer asks it again in the read its write is bound to).
                            _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: its sibling {SiblingId} is not trusted to be about the same right ({Code}); left open.",
                                taskId, row.Id, ActionEvaluationCodes.RightLinkMismatch);
                            notClosed++;
                        }
                    }

                    // Task 405h: the block's rows are found by their own columns, so what the trusted plan names is counted too.
                    var notFound = plan.CountNotAmong(members, own, action);
                    if (notFound > 0)
                    {
                        // Task 408b-2: a Task that a person left out when recording the Action was never created, so it is not one that stayed open.
                        plan = await WithoutLeftOutAsync(plan, action, rightId, ct).ConfigureAwait(false);
                        notFound = plan.CountNotAmong(members, own, action);
                    }

                    if (notFound > 0)
                    {
                        _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: its block's plan names {Count} member(s) that its block does not hold ({Code}); reported as not closed.",
                            taskId, notFound, ClosureCodes.SiblingNotFound);
                    }

                    // One code for several reasons: the first of these that applies.
                    notClosedCode = unverified > 0 ? ExecutorCodes.SealRefused
                        : notFound > 0 ? ClosureCodes.SiblingNotFound
                        : unplanned > 0 ? ClosureCodes.SiblingNotInPlan
                        : notClosed > 0 ? ClosureCodes.SiblingRightMismatch
                        : null;
                    notClosed += unverified + notFound + unplanned;
                    if (notClosed > 0)
                        _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: {Count} row(s) marked as its siblings left open ({Code}).", taskId, notClosed, notClosedCode);
                }
            }
        }

        foreach (var sibling in siblings)
        {
            if (!await CallerMayWriteAsync(caller, taskId, sibling.EventId, ct).ConfigureAwait(false))
            {
                return ClosureResult.Refused(StatusCodes.Status403Forbidden, ClosureCodes.SiblingNotWritable,
                    "Closing this Task also closes other tasks of its group, and you cannot change all of them.");
            }
        }

        return judged with { Siblings = siblings, Counts = new SiblingCounts(siblings.Count, awaitingConfirmation, notClosed, notClosedCode) };
    }

    private const string CloseNotVerifiedText = "The Task's rules marking could not be verified, so it cannot be closed here. Ask an administrator to check the Task.";

    /// <summary>
    /// Task 405h: the one refusal of a row whose seal is missing or different, by a close and by a confirmation: 422
    /// <see cref="ClosureCodes.StampMismatch"/> with the reason <see cref="ExecutorCodes.SealRefused"/>. Nothing is written.
    /// </summary>
    private ClosureRefusal SealRefusal(Guid rowId, string reason, string path, string detail)
    {
        EngineRowSeal.LogRefused(_logger, rowId, reason, path);
        return new ClosureRefusal(StatusCodes.Status422UnprocessableEntity, ClosureCodes.StampMismatch, detail, ExecutorCodes.SealRefused);
    }

    /// <summary>Task 405b: the refusal of a Task whose source Action was deleted, whatever rule made the Task. Nothing is written.</summary>
    private ClosureResult SourceActionDeleted(Guid taskId)
    {
        _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: its source Action was deleted ({Code}); nothing written.", taskId, ClosureCodes.SourceActionDeleted);
        return ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.SourceActionDeleted,
            "This task no longer names the Action it came from (deleted or removed). It can't be closed any more; someone who may delete records can delete it.");
    }

    /// <summary>
    /// Task 409c: whether the caller may change (Read and Write) the source Action <paramref name="action"/> of <paramref name="taskId"/>. The close
    /// and the confirm ask it. A refusal is remembered for the request (<see cref="ClosureCaller.RefusedActions"/>), so a bulk close of many Tasks
    /// under one refused Action asks once; an allow is never remembered, so each write has its own check.
    /// </summary>
    private async Task<bool> CallerMayChangeActionAsync(ClosureCaller caller, Guid taskId, Guid action, CancellationToken ct)
    {
        if (caller.RefusedActions.Contains(action))
            return false;
        if (await CallerMayWriteAsync(caller, taskId, action, ct).ConfigureAwait(false))
            return true;

        caller.RefusedActions.Add(action);
        return false;
    }

    /// <summary>Task 408b-2: the caller's Write (with Read) on the right, asked as the caller. No check, a fault and a no are all false.</summary>
    private async Task<bool> CallerMayChangeRightAsync(ClosureCaller caller, Guid taskId, Guid rightId, CancellationToken ct)
    {
        try
        {
            return caller.CanWriteRight is { } ask && await ask(rightId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: the caller's access check on its right failed ({ExceptionType}); refused.", taskId, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// Task 405ag: the words of a close or a confirmation whose row and source Action are not about the same right: those of a run's review entry for the same case, from the
    /// same source. Null for an Action that cannot be verified, which is not said to have moved. The caller may read the Action: that was asked before.
    /// </summary>
    private static string? RightApartText(ClosureRightCheck apart, VerifiedEngineRow own)
    {
        var item = own.TypeCode is null;
        return apart switch
        {
            ClosureRightCheck.ActionMoved => ExecutorCodes.ActionMovedShown(item, ipAction: false, mayReadAction: true).Text,
            ClosureRightCheck.ActionMovedMoveBackOnly => ExecutorCodes.ActionMovedShown(item, ipAction: null, mayReadAction: true).Text,
            ClosureRightCheck.ActionWithoutRight => ExecutorCodes.ActionWithoutRightShown(item, mayReadAction: true).Text,
            _ => null,
        };
    }

    /// <summary>
    /// Task 409c: the caller's Write (with Read) on <paramref name="rowId"/>, through <see cref="ClosureCaller.CanWrite"/>. A check that faults
    /// answers false (fail closed); a cancelled request stays cancelled.
    /// </summary>
    private async Task<bool> CallerMayWriteAsync(ClosureCaller caller, Guid taskId, Guid rowId, CancellationToken ct)
    {
        try
        {
            return await caller.CanWrite(rowId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: the caller's access check on row {RowId} failed ({ExceptionType}); refused.", taskId, rowId, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>What a close did to the Task's siblings: closed, left for a confirmation, and left open with why (uac-r2 409a K3).</summary>
    private sealed record SiblingCounts(int Closed, int AwaitingConfirmation, int NotClosed, string? NotClosedCode);

    /// <param name="afterWrite">Never the request's token (<see cref="AfterWriteLimit"/>): when it ends, the completion Action was not enqueued.</param>
    private async Task<ClosureResult> RecordCompletionAsync(
        Guid taskId, Guid checkedAction, Guid rightId, ContentCompletionOutcome outcome, DateOnly completedOn, CatalogSet catalog, int choice,
        SiblingCounts siblings, bool repeated, string correlationId, int? period, bool renewalAlreadyPaid, bool renewalRecordNeedsCorrection, CancellationToken afterWrite)
    {
        CompletionRecordResult recorded;
        try
        {
            recorded = await _completions.RecordAsync(
                new RecordedTaskOutcome(rightId, taskId, outcome, LocalDate.FromDateOnly(completedOn), CompletionCause.Person, Period: period)
                { ExpectedSourceAction = checkedAction }, catalog, correlationId, afterWrite)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError("[RULES-CLOSE] Task {TaskId}: closed, but its completion Action was not enqueued ({ExceptionType}).", taskId, ex.GetType().Name);
            return NotEnqueued(null);
        }

        if (recorded.State is CompletionRecordState.Refused or CompletionRecordState.Unavailable)
        {
            _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: closed, but its completion Action was not enqueued ({ReasonCode}).", taskId, recorded.Code);
            // The enqueuer says which refusals are final (ClaimAndEnqueueAsync), and this takes its answer. One differs here: a claim holder that is not
            // verified is a row an administrator can correct while the Task stays closed, so it keeps the retry answer.
            return recorded is { State: CompletionRecordState.Refused, Code: not (null or ExecutorCodes.ClaimHolderUnverified) }
                ? ClosureResult.Refused(StatusCodes.Status422UnprocessableEntity, ClosureCodes.CompletionRefused,
                    recorded.Code == CompletionCodes.DeletedByPerson ? CompletionCodes.DeletedByPersonDetail
                        : "The Task was closed, but its next steps cannot be started from it.", recorded.Code)
                : NotEnqueued(recorded.Code == CompletionCodes.ChoiceUnavailable ? null : recorded.Code); // Task 408b-2: nobody is told that something was left out
        }

        _logger.LogInformation("[RULES-CLOSE] Task {TaskId} closed ({Outcome}); {Siblings} sibling(s) closed by block; completion {Completion}.",
            taskId, outcome, siblings.Closed, recorded.State);
        return ClosureResult.Ok(new TaskCloseResponse(
            taskId, outcome.ToString(), EventStatusCode.GetDisplayName(EngineEventWriter.ClosureStatusFor(choice)), siblings.Closed, siblings.AwaitingConfirmation,
            recorded.State.ToString(), recorded.ActionEventId, repeated, siblings.NotClosed, siblings.NotClosedCode, renewalAlreadyPaid,
            renewalRecordNeedsCorrection));

        static ClosureResult NotEnqueued(string? reason) => ClosureResult.Refused(StatusCodes.Status503ServiceUnavailable, ClosureCodes.CompletionNotEnqueued,
            "The Task was closed, but its next steps were not started. Close it again with the same outcome to retry.", reason);
    }

    /// <summary>
    /// A close of one row: its outcome, the outcome's status (and the completed date only with Completed), the person and the close's date, stamped
    /// by the row's own rule key, and refused when the row no longer names <paramref name="action"/>, the source Action the caller was checked on, or is
    /// no longer about <paramref name="right"/>, the right step (3) confirmed.
    /// </summary>
    private static EngineEventUpdate Close(VerifiedEngineRow row, Guid action, Guid right, int choice, DateOnly closedOn, Guid person) =>
        new(row.EventId, row.Stamp)
        {
            CompletionOutcome = choice,
            StatusCode = EngineEventWriter.ClosureStatusFor(choice),
            CompletedDate = EngineEventWriter.ClosureStatusFor(choice) == EventStatusCode.Completed ? closedOn : null,
            ClosedBy = person,
            ExpectedSourceActionId = action,
            ExpectedRightId = right,
            ClosedOn = closedOn,
        };

    /// <summary>
    /// uac-r2 409a pass 2 F1: the date a closed Task was closed on. Completed: <c>sprk_completeddate</c> (the status owner's column); every other
    /// outcome: the close's own provenance entry (<see cref="Execution.Outcomes.Fields.FieldProvenanceEntry.ClosedOn"/>). Null when it cannot be read.
    /// </summary>
    internal static DateOnly? StoredCloseDate(Entity task, int storedStatus)
    {
        if (storedStatus == EventStatusCode.Completed)
            return task.GetAttributeValue<DateTime?>(EventStateColumns.CompletedDate) is { } completed ? DateOnly.FromDateTime(completed) : null;

        return Execution.Outcomes.Fields.FieldProvenance.Read(task.GetAttributeValue<string>(EngineEventColumns.FieldProvenance))
                   ?.GetValueOrDefault(EngineEventColumns.CompletionOutcome)?.ClosedOn is { } text
               && DateOnly.TryParseExact(text, EngineEventWriter.ClosedOnFormat, System.Globalization.CultureInfo.InvariantCulture,
                   System.Globalization.DateTimeStyles.None, out var closedOn)
            ? closedOn
            : null;
    }

    /// <summary>
    /// Why a repeat cannot go on with <paramref name="closedOn"/>, the date the close is stored with: it cannot be read, or the repeat asks for another.
    /// Null when it can.
    /// </summary>
    private ClosureResult? CloseDateRefusal(Guid taskId, DateOnly? closedOn, DateOnly? asked)
    {
        if (closedOn is not { } stored)
        {
            _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: a repeat close found no stored close date; nothing recorded.", taskId);
            return ClosureResult.Refused(StatusCodes.Status409Conflict, ClosureCodes.CompletedDateMismatch,
                "The Task's close date cannot be read, so its next steps cannot be retried here.");
        }

        return asked is { } date && date != stored
            ? ClosureResult.Refused(StatusCodes.Status409Conflict, ClosureCodes.CompletedDateMismatch,
                "This Task is already closed, with another completion date. This attempt changed nothing.")
            : null;
    }

    private async Task<ClosureRelease?> LoadReleaseAsync(CancellationToken ct)
    {
        if (ReleaseSource is { } source)
            return await source(ct).ConfigureAwait(false);

        var load = await _services.GetRequiredService<RuleStore>()
            .LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, ct).ConfigureAwait(false);
        return load.State == RuleStoreLoadState.Loaded && load.Index is { } index ? ClosureRelease.From(index.Content) : null;
    }

    /// <summary>The row's creator: the engine's app identity for every row it wrote; a person cannot set it (uac-r2 409a F1).</summary>
    internal const string CreatedByColumn = "createdby";

    /// <summary>When the row was created (UTC): a completion date cannot be before it (uac-r2 409a F2).</summary>
    internal const string CreatedOnColumn = "createdon";

    private static readonly string[] TaskColumns = EngineRowSeal.With(
        EngineEventColumns.RunId, EngineEventColumns.CompletionOutcome, EventStateColumns.StatusCode,
        CreatedOnColumn, EventStateColumns.CompletedDate, EngineEventColumns.FieldProvenance,
        EngineEventCreator.RegardingEventColumn); // task 405b: read by EngineTaskOrigin.LostItsAction only, never as the source Action

    /// <summary>How far a block's stored plan can be believed (uac-r2 409a K3).</summary>
    private enum BlockPlanState
    {
        /// <summary>The plan is the trusted run's own and holds what it holds.</summary>
        Verified,

        /// <summary>No plan to read (the Task names no run, the run is gone, or its plan did not fit the run row): only the Task is closed.</summary>
        Unavailable,

        /// <summary>The run row or its plan is not this application's work for this Action and right: the close is refused.</summary>
        Untrusted,
    }

    /// <summary>The block members a trusted run's stored plan names (CreateTask Task intents of the Task's block).</summary>
    private sealed record BlockPlan(BlockPlanState State, IReadOnlyList<CreateTaskIntent> Members)
    {
        /// <summary>The whole plan the members are from; null when there is none.</summary>
        public OutcomePlan? Plan { get; private init; }

        /// <summary>The plan of a trusted run, with the block members among <paramref name="intents"/>.</summary>
        public static BlockPlan Of(OutcomePlan plan, IReadOnlyList<PlanIntent> intents) =>
            new(BlockPlanState.Verified, intents.OfType<CreateTaskIntent>().Where(i => i.EventKind == PlanEventKind.Task && i.BlockId is not null).ToList()) { Plan = plan };

        public static BlockPlan Unavailable { get; } = new(BlockPlanState.Unavailable, []);

        public static BlockPlan Untrusted { get; } = new(BlockPlanState.Untrusted, []);

        /// <summary>
        /// True when the plan names <paramref name="row"/>: an intent of its block id, member key and closure group whose CreateTask intent id
        /// (from <paramref name="action"/> and the PLAN's rule) is the row's intent key. A row whose block id, member key or rule key a person set
        /// natively keeps the intent key it was created with, so it never matches.
        /// </summary>
        public bool Names(VerifiedEngineRow row, Guid action) =>
            State == BlockPlanState.Verified && row.BlockId is not null && row.MemberKey is not null
            && Members.Any(i => string.Equals(i.BlockId, row.BlockId, StringComparison.Ordinal)
                                && string.Equals(i.MemberKey, row.MemberKey, StringComparison.Ordinal)
                                && string.Equals(i.ClosureGroup, row.ClosureGroup, StringComparison.Ordinal)
                                && EngineTaskOrigin.IsCreateTaskIntentOf(row.IntentKey, action, i.Rule.RuleKey, i.Rule.Version, i.MemberKey));

        /// <summary>
        /// Task 405h: how many other members of <paramref name="target"/>'s block and group the plan names that are not among <paramref name="found"/>, the
        /// rows the block's read returned. A row is a member's when its intent key or its member key is, so one that is there but not verified is not
        /// counted here as well. It only adds to what is reported as not closed.
        /// </summary>
        public int CountNotAmong(IReadOnlyList<Entity> found, VerifiedEngineRow target, Guid action) =>
            Members.Where(i => string.Equals(i.BlockId, target.BlockId, StringComparison.Ordinal)
                               && string.Equals(i.ClosureGroup, target.ClosureGroup, StringComparison.Ordinal)
                               && !string.Equals(i.MemberKey, target.MemberKey, StringComparison.Ordinal))
                .Count(i => !found.Any(r =>
                    string.Equals(Text(r, EngineEventColumns.MemberKey), i.MemberKey, StringComparison.Ordinal)
                    || EngineTaskOrigin.IsCreateTaskIntentOf(Text(r, EngineEventColumns.IntentKey), action, i.Rule.RuleKey, i.Rule.Version, i.MemberKey)));
    }

    /// <summary>
    /// uac-r2 409a K3: the stored plan of the run that wrote <paramref name="task"/> (its <c>sprk_runid</c>; <c>sprk_processingjob.sprk_result</c>).
    /// Believed only as <see cref="RunRecorder.ReadPlanAsync"/> says. A run that is gone, or whose plan did not fit
    /// (<see cref="RulesRunState.PlanStored"/> false), is <see cref="BlockPlanState.Unavailable"/>; anything else is
    /// <see cref="BlockPlanState.Untrusted"/>. A read fault is thrown (the close answers 503).
    /// </summary>
    private async Task<BlockPlan> ReadBlockPlanAsync(Entity task, Guid action, Guid rightId, CancellationToken ct)
    {
        var (state, plan, _) = await ReadStoredPlanAsync(task, action, rightId, ct).ConfigureAwait(false);
        return plan is null
            ? (state == BlockPlanState.Untrusted ? BlockPlan.Untrusted : BlockPlan.Unavailable)
            : BlockPlan.Of(plan, plan.Intents);
    }

    /// <summary>
    /// Task 408b-2: <paramref name="block"/> without the Tasks a person left out when recording <paramref name="action"/> (<see cref="TaskChoices.Apply"/>). Unchanged when
    /// there is no choice, and when it is not trusted or cannot be read: those Tasks are then reported as not closed.
    /// </summary>
    private async Task<BlockPlan> WithoutLeftOutAsync(BlockPlan block, Guid action, Guid rightId, CancellationToken ct) =>
        block.Plan is { } plan && (await _runs.ReadTaskChoiceAsync(action, rightId, ct).ConfigureAwait(false)).Found is { } found
            ? BlockPlan.Of(plan, TaskChoices.Apply(plan, found.ToChoice(), rightId.ToString("D", System.Globalization.CultureInfo.InvariantCulture), firstRun: false).Intents)
            : block;

    /// <summary>
    /// The stored plan of the run that wrote <paramref name="task"/> (see <see cref="ReadBlockPlanAsync"/> for what is believed), whole: the plan
    /// when the state is <see cref="BlockPlanState.Verified"/>, otherwise null with why. Shared by the block close and the confirm route (task 409b),
    /// so the two believe the same run. With a verified plan comes the run's own state, read from the same trusted row: the settings version it recorded (<see cref="RulesRunState.SettingsVersion"/>;
    /// task 421 K3: the confirm applies that version's assignee overrides, never the ones in force now), the fact
    /// source (<see cref="RulesRunState.FactSource"/>; uac-r2 pre-master ruling: the confirm refuses a Synthetic run) and what its renewal plan was made from
    /// (<see cref="RulesRunState.RenewalInputs"/>; task 405n). <paramref name="renewalItem"/>: the same row, verified, when it is a held item of a renewal period
    /// (<see cref="RunRecorder.ReadPlanOfItemAsync"/>).
    /// </summary>
    private async Task<(BlockPlanState State, OutcomePlan? Plan, RulesRunState? Run)> ReadStoredPlanAsync(
        Entity task, Guid action, Guid rightId, CancellationToken ct, VerifiedEngineRow? renewalItem = null)
    {
        var (trusted, plan, run) = renewalItem is null
            ? await _runs.ReadPlanAsync(Text(task, EngineEventColumns.RunId), action, rightId, ct).ConfigureAwait(false)
            : await _runs.ReadPlanOfItemAsync(renewalItem, rightId, checkedAction: action, ct).ConfigureAwait(false);
        return (!trusted ? BlockPlanState.Untrusted : plan is null ? BlockPlanState.Unavailable : BlockPlanState.Verified, plan, run);
    }

    private async Task<Entity?> ReadTaskAsync(Guid taskId, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(TaskColumns), TopCount = 1 };
        query.Criteria.AddCondition($"{EngineEventColumns.Table}id", ConditionOperator.Equal, taskId);
        return (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
    }

    /// <summary>
    /// The engine rows of one block and closure group (the sibling candidates), app-only, bounded (uac-r2 409a F1) to rows with the target's own
    /// creator and source Action and to at most <see cref="MaxBlockCandidates"/> rows. Null when the bound is exceeded (refused, never truncated:
    /// a truncated set would close some siblings and leave others).
    /// </summary>
    private async Task<IReadOnlyList<Entity>?> ReadBlockAsync(string blockId, string group, Guid sourceAction, Guid creator, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(TaskColumns), TopCount = MaxBlockCandidates + 1 };
        query.Criteria.AddCondition(EngineEventColumns.BlockId, ConditionOperator.Equal, blockId);
        query.Criteria.AddCondition(EngineEventColumns.ClosureGroup, ConditionOperator.Equal, group);
        query.Criteria.AddCondition(EngineEventColumns.SourceAction, ConditionOperator.Equal, sourceAction);
        query.Criteria.AddCondition(CreatedByColumn, ConditionOperator.Equal, creator);
        var rows = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
        if (rows.Count > MaxBlockCandidates)
            return null;

        // The query's bounds, held again on what came back (a store that ignored a condition must not widen the set).
        return rows
            .Where(r => r.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction)?.Id == sourceAction
                        && r.GetAttributeValue<EntityReference>(CreatedByColumn)?.Id == creator
                        && string.Equals(Text(r, EngineEventColumns.BlockId), blockId, StringComparison.Ordinal))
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
