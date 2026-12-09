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
/// <c>review-segment</c>, <c>markup</c>, <c>library-grid</c>) for a contract review run (specialist-legal-agents-contracts-r2 task 014 part B;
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
/// (task 020) runs <see cref="ContractReviewContinuation"/> inline: the position plan, the recorded outcomes and the run's end. It dispatches
/// nothing (one dispatch per run). The markup and library-grid operations still only record their end; their functions (task 021 onwards)
/// add what happens next. A failure to end the run after the row was closed is logged and retried, and if it never succeeds the run reads
/// timed out by the read-time stale rule (#3178).</para>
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

    /// <summary>The operations this handler claims: exactly the contract agents' three.</summary>
    public static readonly IReadOnlyList<string> ClaimedOperations =
        [ContractEngineOperations.ReviewSegment, ContractEngineOperations.Markup, ContractEngineOperations.LibraryGrid];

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

        // Task 020: a completed review-segment of a general contract review is continued inline (the position plan, the outcomes, the run's end).
        // A duplicate or late delivery (AlreadyTerminal) of a COMPLETED dispatch continues too: the continuation is idempotent and a no-op once
        // the run has ended, and it is what finishes a review whose first delivery faulted after the row was closed.
        var continuesReview = succeeded && dispatch.Operation == ContractEngineOperations.ReviewSegment;
        switch (result)
        {
            case EngineNodeRunCompletion.Completed:
                _logger.LogInformation(
                    "Contract run {RunId}: {Operation} attempt {DispatchAttempt} ended {Outcome}", dispatch.RunId, dispatch.Operation, dispatch.DispatchAttempt, completion.Outcome);
                return continuesReview ? await ContinueReviewAsync().ConfigureAwait(false) : Done();

            case EngineNodeRunCompletion.NotFound:
                _logger.LogError(
                    "Contract run {RunId}: no dispatch of {Operation} attempt {DispatchAttempt} was recorded ({Code}); the completion is dropped",
                    dispatch.RunId, dispatch.Operation, dispatch.DispatchAttempt, ContractEngineCodes.NoDispatchRecorded);
                return Poison(ContractEngineCodes.NoDispatchRecorded);

            case EngineNodeRunCompletion.AlreadyTerminal when continuesReview:
                return await ContinueReviewAsync().ConfigureAwait(false);

            default: // AlreadyTerminal (duplicate, late, lost race) and ParentNotRunning: nothing is used
                return NoChange(result.ToString(), Done);
        }

        async Task<JobOutcome> ContinueReviewAsync()
        {
            try
            {
                var continued = await new ContractReviewContinuation(_services, _time, _logger).RunAsync(store, dispatch, ct).ConfigureAwait(false);
                _logger.LogInformation(
                    "Contract run {RunId}: review continuation of {Operation} attempt {DispatchAttempt} ended {Result}",
                    dispatch.RunId, dispatch.Operation, dispatch.DispatchAttempt, continued);
                return Done();
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
            {
                // A store or staging fault: the delivery is retried, and the retry finds the row ended and continues again (idempotent).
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
}
