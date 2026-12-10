using System.Diagnostics;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Ai.ContractEngine;

/// <summary>
/// Handles the engine completions of the contract agents' operations (<see cref="ContractEngineOperations"/>:
/// <c>review-segment</c>, <c>markup</c>, <c>library-grid</c>, <c>export-playbook</c>) for a contract review run (specialist-legal-agents-contracts-r2 task 014 part B;
/// ADR-004 A2, ADR-052). Claimed through <see cref="EngineCompletionClaims.ClaimEngineCompletions{THandler}"/>; run by
/// <see cref="IntakeEngineCompletionProcessor"/> only, never as an <see cref="IJobHandler"/>.
/// </summary>
/// <remarks>
/// <para><b>Reads the envelope only</b> (<see cref="IntakeEngineCompletion"/>: operation, run id, attempt, outcome); the output prefix is derived
/// from them, never taken from the message. A completion is UNTRUSTED (the engine container parses untrusted documents), so before anything
/// changes it must (a) name a contract operation, and (c) name a contract review run (the run row carries a review ref): an intake
/// <c>sprk_processingjob</c> id finds no such row and is poisoned, changing nothing.</para>
/// <para><b>Order.</b> (a) the operation; (c) the run is a review run; (b) the kill switch (<see cref="ContractEngineOptions"/>, ADR-032): off,
/// the outputs are not acted on, the dispatch row is closed Failed and the run ended failed, and the message is completed (no retry loop);
/// (d) the dispatch row is ended once, conditionally (<see cref="PlaybookRunRecordStore.CompleteEngineNodeRunAsync"/>): <c>completed</c>
/// stores Completed; any other outcome stores Failed with the outcome as its code and ends the run failed. Check (c) comes before the switch
/// check (b), so a message for a foreign run id can never end a run, switch on or off.</para>
/// <para><b>Result mapping.</b> Completed: success. AlreadyTerminal (a duplicate or late completion, or a lost race): success, nothing
/// written. NotFound: poisoned, because the dispatch row is written BEFORE the request is sent, so this stamp never recorded the dispatch.
/// ParentNotRunning: success, nothing used (the row was marked Failed).</para>
/// <para><b>Continuation.</b> This handler records the dispatch's end, and for a completed <c>review-segment</c> of a general contract review
/// (task 020) or a completed <c>markup</c> of a redline summary (task 021) it sends exactly ONE follow-up job (<see cref="ContractReviewJob.JobType"/>, idempotency key
/// <see cref="ContractReviewJob.IdempotencyKey"/>) through <see cref="ContractReviewJobSender"/>, then records a marker row
/// (<see cref="ContractReviewJob.MarkerOperation"/>) AFTER the send. The position plan, the recorded outcomes and the run's end run in that job's
/// own handler (<see cref="ContractReviewJobHandler"/>), never here: this handler runs on intake's engine-completion processor, whose two concurrent
/// calls and 5-minute lock a model call must not occupy (intake-r1, 2026-12-09). A redelivery that finds the end recorded but no marker sends
/// again (the same key); one that finds the marker sends nothing; a run that is not Running (cancelled, ended, stale) gets no job. The kill
/// switch off sends nothing: the dispatch row is closed Failed and the run ended failed before any of this (check (b)). A <c>markup</c> dispatch continues
/// only a run that recorded the markup operation (a redline summary run), and a <c>review-segment</c> dispatch only a run that did not: the run's own record
/// (<see cref="ReviewRunContext.ContinuesFrom"/>), never the message, says which function it is. The library-grid and export-playbook operations still only record their end; their
/// functions (later tasks) add what happens next. A failure to end the run after the row was
/// closed is logged and retried, and if it never succeeds the run reads timed out by the read-time stale rule (#3178).</para>
/// <para><b>Dependencies are unconditional and cheap</b> (the processor resolves a handler per completion of its operations; K8): options,
/// the scope's provider and a clock. The run records are resolved lazily, because they are registered only where the AI services are.</para>
/// <para>ADR-015: ids and closed codes only in logs and in the stored row.</para>
/// </remarks>
public sealed class ContractEngineCompletionHandler : IEngineCompletionHandler
{
    private readonly IOptionsMonitor<ContractEngineOptions> _options;
    private readonly IServiceProvider _services;
    private readonly TimeProvider _time;
    private readonly ILogger<ContractEngineCompletionHandler> _logger;

    public ContractEngineCompletionHandler(
        IOptionsMonitor<ContractEngineOptions> options,
        IServiceProvider services,
        TimeProvider time,
        ILogger<ContractEngineCompletionHandler> logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The operations this handler claims: exactly the contract agents' four.</summary>
    public static readonly IReadOnlyList<string> ClaimedOperations =
        [ContractEngineOperations.ReviewSegment, ContractEngineOperations.Markup, ContractEngineOperations.LibraryGrid, ContractEngineOperations.ExportPlaybook];

    /// <inheritdoc />
    public async Task<JobOutcome> HandleAsync(JobContract job, IntakeEngineCompletion completion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(completion);
        var stopwatch = Stopwatch.StartNew();
        var dispatch = completion.Dispatch;
        var jobType = IntakeEngineJobTypes.Completed;
        JobOutcome Done() => JobOutcome.Success(job.JobId, jobType, stopwatch.Elapsed);
        JobOutcome Poison(string code) => JobOutcome.Poisoned(job.JobId, jobType, code, job.Attempt, stopwatch.Elapsed);

        // (a) A contract operation only. Another kind of completion is refused before any run is read.
        if (!ContractEngineOperations.IsKnown(dispatch.Operation))
        {
            _logger.LogError("Engine completion {JobId}: the operation is not a contract operation ({Code}); it is dropped", job.JobId, ContractEngineCodes.NotAContractOperation);
            return Poison(ContractEngineCodes.NotAContractOperation);
        }

        using var scope = _logger.BeginScope(new Dictionary<string, object?>
        {
            ["JobId"] = job.JobId,
            ["RunId"] = dispatch.RunId,
            ["Operation"] = dispatch.Operation,
            ["DispatchAttempt"] = dispatch.DispatchAttempt,
        });

        var enabled = _options.CurrentValue.Enabled;
        var store = _services.GetService<PlaybookRunRecordStore>();
        if (store is null)
        {
            if (!enabled)
            {
                return NoChange("disabled", Done);
            }

            _logger.LogError("Contract run {RunId}: the run records are not available on this stamp ({Code})", dispatch.RunId, ContractEngineCodes.RunStoreUnavailable);
            return JobOutcome.Failure(job.JobId, jobType, ContractEngineCodes.RunStoreUnavailable, job.Attempt, stopwatch.Elapsed);
        }

        // (c) The run must be a contract review run: the operation in the message is untrusted, and a run id of another kind finds no row.
        var header = await store.GetReviewRunHeaderAsync(dispatch.RunId, _time.GetUtcNow(), ct).ConfigureAwait(false);
        if (header is null)
        {
            _logger.LogError(
                "Engine completion {JobId}: {Operation} attempt {DispatchAttempt} names no contract review run ({Code}); it is dropped",
                job.JobId, dispatch.Operation, dispatch.DispatchAttempt, ContractEngineCodes.NotAReviewRun);
            return Poison(ContractEngineCodes.NotAReviewRun);
        }

        // (b) The kill switch: the outputs are not acted on. The run must not wait for a result nothing will use.
        if (!enabled)
        {
            try
            {
                var closed = await ContractEngineDispatchEnd.EndAsync(
                    store, dispatch.RunId, dispatch.Operation, dispatch.DispatchAttempt, PlaybookNodeRunOutcome.Failed, ContractEngineCodes.Disabled, _time.GetUtcNow(), ct)
                    .ConfigureAwait(false);

                // The run is ended whatever the row's end says: an earlier delivery may have closed the row Completed and then failed to send the
                // follow-up job, and with the switch off no job will ever be sent, so a run left Running would wait for nothing (conditional on Running).
                await store.FailRunIfRunningAsync(
                    dispatch.RunId, ContractEngineCodes.RunFailureCode(ContractEngineCodes.Disabled), _time.GetUtcNow(), ct).ConfigureAwait(false);
                return NoChange($"disabled:{closed}", Done);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
            {
                return RetryRunNotEnded(ex);
            }
        }

        // (d) End the dispatch row once; whenever it ended Failed (this call, or an earlier delivery or the timeout), the run is ended too.
        var succeeded = completion.Outcome == IntakeEngineOutcomes.Completed;
        EngineNodeRunCompletion result;
        try
        {
            result = await ContractEngineDispatchEnd.EndAsync(
                store,
                dispatch.RunId,
                dispatch.Operation,
                dispatch.DispatchAttempt,
                succeeded ? PlaybookNodeRunOutcome.Completed : PlaybookNodeRunOutcome.Failed,
                succeeded ? null : completion.Outcome,
                _time.GetUtcNow(),
                ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            return RetryRunNotEnded(ex);
        }

        // Task 020: a completed review-segment of a general contract review sends its one follow-up job (the position plan, the outcomes and the
        // run's end run in that job, not here); task 021: so does a completed markup of a redline summary (the summary, its rows and the run's end).
        // A duplicate or late delivery (AlreadyTerminal) of a COMPLETED dispatch continues too: the send is guarded by the marker written after it, so
        // it is what finishes a review whose first delivery faulted after the row was closed.
        var continuesReview = succeeded && ContractReviewJob.IsContinuationOperation(dispatch.Operation);
        switch (result)
        {
            case EngineNodeRunCompletion.Completed:
                _logger.LogInformation(
                    "Contract run {RunId}: {Operation} attempt {DispatchAttempt} ended {Outcome}", dispatch.RunId, dispatch.Operation, dispatch.DispatchAttempt, completion.Outcome);
                return continuesReview ? await ContinueReviewAsync(endedHere: true).ConfigureAwait(false) : Done();

            case EngineNodeRunCompletion.NotFound:
                _logger.LogError(
                    "Contract run {RunId}: no dispatch of {Operation} attempt {DispatchAttempt} was recorded ({Code}); the completion is dropped",
                    dispatch.RunId, dispatch.Operation, dispatch.DispatchAttempt, ContractEngineCodes.NoDispatchRecorded);
                return Poison(ContractEngineCodes.NoDispatchRecorded);

            case EngineNodeRunCompletion.AlreadyTerminal when continuesReview:
                return await ContinueReviewAsync(endedHere: false).ConfigureAwait(false);

            default: // AlreadyTerminal (duplicate, late, lost race) and ParentNotRunning: nothing is used
                return NoChange(result.ToString(), Done);
        }

        // Sends the review's ONE follow-up job and records the marker after it. Never runs the plan: that is ContractReviewJobHandler's.
        async Task<JobOutcome> ContinueReviewAsync(bool endedHere)
        {
            try
            {
                // Only a general contract review or a redline summary (a run that names a type and a side) has a follow-up job, and only for the dispatch of its
                // own function (the run's record says which); any other review-segment or markup run stays task 014's.
                var context = await store.ReadReviewRunContextAsync(dispatch.RunId, _time.GetUtcNow(), ct).ConfigureAwait(false);
                if (context is null || string.IsNullOrEmpty(context.ReviewType) || string.IsNullOrEmpty(context.ReviewSide)
                    || !string.Equals(context.ContinuesFrom, dispatch.Operation, StringComparison.Ordinal))
                {
                    return NoChange("not a general review or redline run", Done);
                }

                // A cancelled, ended or stale run gets no job (the job would only find that out and do nothing).
                if (context.State != PlaybookRunState.Running)
                {
                    return NoChange($"the run is {context.State}", Done);
                }

                // A duplicate or late delivery: only a dispatch that ended Completed is continued (a timeout or an engine failure already ended the run).
                if (!endedHere
                    && await store.GetEngineRowStateAsync(dispatch.RunId, dispatch.Operation, dispatch.DispatchAttempt, ct).ConfigureAwait(false)
                        is not { Outcome: PlaybookNodeRunOutcome.Completed })
                {
                    return NoChange("the dispatch did not end completed", Done);
                }

                // The marker: the job was already sent for this run, whichever delivery sent it. One job per run.
                if (await store.GetEngineRowStateAsync(dispatch.RunId, ContractReviewJob.MarkerOperation, ContractReviewJob.MarkerAttempt, ct).ConfigureAwait(false) is not null)
                {
                    return NoChange("the follow-up job was already sent", Done);
                }

                var sender = _services.GetService<ContractReviewJobSender>();
                if (sender is null)
                {
                    // The review cannot be continued on this stamp: end the run now (closed code) instead of leaving it to wait out the stale rule.
                    _logger.LogError("Contract run {RunId}: no review follow-up can be sent on this stamp ({Code})", dispatch.RunId, ContractEngineCodes.ReviewNotConfigured);
                    await store.FailRunIfRunningAsync(
                        dispatch.RunId, ContractEngineCodes.RunFailureCode(ContractEngineCodes.ReviewNotConfigured), _time.GetUtcNow(), ct).ConfigureAwait(false);
                    return Done();
                }

                await sender.SendAsync(dispatch, IntakeEngineJson.IsEngineSafeCorrelationId(job.CorrelationId) ? job.CorrelationId : null, ct).ConfigureAwait(false);
                await RecordFollowUpMarkerAsync(store, dispatch.RunId, ct).ConfigureAwait(false);
                _logger.LogInformation(
                    "Contract run {RunId}: the review follow-up job was sent after {Operation} attempt {DispatchAttempt}", dispatch.RunId, dispatch.Operation, dispatch.DispatchAttempt);
                return Done();
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
            {
                // A store or queue fault: the delivery is retried, and the retry finds the end recorded and either the marker (nothing more) or no marker (the send again).
                _logger.LogError(
                    "Contract run {RunId}: the review could not be continued ({ExceptionType}); the delivery is retried",
                    dispatch.RunId, ex.GetType().Name);
                return JobOutcome.Failure(job.JobId, jobType, "the review could not be completed", job.Attempt, stopwatch.Elapsed);
            }
        }

        // The dispatch row or the run could not be written: the delivery is retried, and the retry finds the row's stored outcome and finishes the run.
        JobOutcome RetryRunNotEnded(Exception ex)
        {
            _logger.LogError(
                "Contract run {RunId}: {Operation} attempt {DispatchAttempt} could not be recorded or the run could not be ended ({ExceptionType}); the delivery is retried",
                dispatch.RunId, dispatch.Operation, dispatch.DispatchAttempt, ex.GetType().Name);
            return JobOutcome.Failure(job.JobId, jobType, "the run could not be ended", job.Attempt, stopwatch.Elapsed);
        }

        JobOutcome NoChange(string reason, Func<JobOutcome> done)
        {
            _logger.LogInformation(
                "Contract run {RunId}: engine completion of {Operation} attempt {DispatchAttempt} changes nothing ({Reason})",
                dispatch.RunId, dispatch.Operation, dispatch.DispatchAttempt, reason);
            return done();
        }
    }

    /// <summary>
    /// Records that the review's follow-up job was sent: one <c>sprk_playbooknoderun</c> row named like an engine row
    /// (<c>engine:review-continued@1</c>, <see cref="ContractReviewJob.MarkerOperation"/>), through the store's existing engine-row create path
    /// (<see cref="PlaybookRunRecordStore.CreateEngineDispatchRowAsync"/>: an id derived from the run and the name, so two deliveries that both send
    /// create one marker). Written AFTER the send, so a crash between them sends again (the same idempotency key) and never loses the job. It has no
    /// node, so the one exclusion rule hides it from every stored-run read; no new column holds it. It is then ended Completed, best effort: only its
    /// presence is read.
    /// </summary>
    private async Task RecordFollowUpMarkerAsync(PlaybookRunRecordStore store, Guid runId, CancellationToken ct)
    {
        await store.CreateEngineDispatchRowAsync(runId, ContractReviewJob.MarkerOperation, ContractReviewJob.MarkerAttempt, _time.GetUtcNow(), ct).ConfigureAwait(false);
        try
        {
            await store.CompleteEngineNodeRunAsync(
                runId, ContractReviewJob.MarkerOperation, ContractReviewJob.MarkerAttempt, PlaybookNodeRunOutcome.Completed, null, _time.GetUtcNow(), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogWarning("Contract run {RunId}: the follow-up marker was written but not closed ({ExceptionType})", runId, ex.GetType().Name);
        }
    }
}
