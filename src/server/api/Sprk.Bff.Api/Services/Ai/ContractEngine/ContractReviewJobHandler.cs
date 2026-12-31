using System.Diagnostics;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Ai.ContractEngine;

/// <summary>
/// The terminal step of a general contract review (specialist-legal-agents-contracts-r2 task 020; ADR-004, ADR-052): an
/// <see cref="IJobHandler"/> of <see cref="ContractReviewJob.JobType"/> that runs <see cref="ContractReviewContinuation"/> (reload the profile
/// the run started with by its hash, build the position plan through the agreement AI facade, record one outcome per position, end the run).
/// <see cref="ContractEngineCompletionHandler"/> sends exactly one such job per run after it has recorded the end of the <c>review-segment</c>
/// dispatch, so the model call never runs on intake's engine-completion processor (intake-r1's condition of 2026-12-09).
/// </summary>
/// <remarks>
/// <para><b>Two continuations, one job (task 021).</b> A redline summary run's <c>markup</c> dispatch is the second of the closed pair of operations this job
/// continues (<see cref="ContractReviewJob.ContinuationOperations"/>): the handler runs <see cref="ContractRedlineContinuation"/> for it (read <c>markup.json</c>, set the
/// format-only changes apart, summarise the substantive ones through the facade, record the <c>change:</c> rows, end the run) and <see cref="ContractReviewContinuation"/> for
/// <c>review-segment</c>. Everything below holds for both.</para>
/// <para><b>This handler never sends, submits or builds a job.</b> It is the end of a fixed two-step review (segment, then plan), not a runner:
/// it reaches no <see cref="Sprk.Bff.Api.Services.Jobs.JobSubmissionService"/>, no <see cref="JobContract"/> constructor, no dispatcher and no Service
/// Bus sender, and neither does anything it reaches (<c>ContractReviewJobNeverSendsGuardTests</c>, with its must-fire controls). It only reads a
/// payload (<see cref="ContractReviewJob.ParsePayload"/>), reads and writes run records and calls the facade.</para>
/// <para><b>Conditional on the run reading Running.</b> A delivery for a run that is Completed, Failed, Cancelled or stale (as a read reports it)
/// changes nothing and completes the message; the continuation then touches and ends the run only through the store's conditional writes, so a
/// cancel is never overwritten (K2). A duplicate delivery that races a running one can ask the model twice (cost only): the outcome rows have derived
/// ids, so the first outcome per topic stays.</para>
/// <para><b>Kill switch.</b> <c>ContractAgents:EngineOperations:Enabled</c> is read per delivery. Off, no model call is made: the run is ended
/// failed with the existing code <see cref="ContractEngineCodes.Disabled"/> maps to, and the message is completed (no retry loop).</para>
/// <para><b>Retry and dead-lettering</b> follow the <see cref="IJobHandler"/> conventions of this folder: a payload that is not a
/// <c>review-segment</c> or <c>markup</c> dispatch, or a run that is not a contract review run, is poisoned and changes nothing; a store or staging fault returns a
/// failed outcome (the processor retries with back-off and dead-letters on the final delivery), and on the FINAL delivery the run is first ended
/// failed (<see cref="ContractEngineCodes.ReviewJobFailed"/>) so it never waits out the stale rule behind a dead-lettered message. Anything the review
/// itself can fail on (the model, a plan refused twice, a missing output, a changed profile) ends the run failed with a closed code inside the continuation
/// and completes the message, because a new delivery is not expected to change it.</para>
/// <para><b>Dependencies are unconditional and cheap</b> (options, the scope's provider, a clock, a logger); the run records, the profile resolver, the
/// facade and the staging are resolved lazily, because they are registered only where the AI services are. ADR-015: ids and closed codes only in logs.</para>
/// </remarks>
public sealed class ContractReviewJobHandler : IJobHandler
{
    private readonly IOptionsMonitor<ContractEngineOptions> _options;
    private readonly IServiceProvider _services;
    private readonly TimeProvider _time;
    private readonly ILogger<ContractReviewJobHandler> _logger;

    public ContractReviewJobHandler(
        IOptionsMonitor<ContractEngineOptions> options,
        IServiceProvider services,
        TimeProvider time,
        ILogger<ContractReviewJobHandler> logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string JobType => ContractReviewJob.JobType;

    public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var stopwatch = Stopwatch.StartNew();
        JobOutcome Done() => JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        JobOutcome Poison(string code) => JobOutcome.Poisoned(job.JobId, JobType, code, job.Attempt, stopwatch.Elapsed);
        JobOutcome Retry(string reason) => JobOutcome.Failure(job.JobId, JobType, reason, job.Attempt, stopwatch.Elapsed);

        if (ContractReviewJob.ParsePayload(job.Payload) is not { } dispatch)
        {
            _logger.LogError("Contract review job {JobId}: the payload is not a review-segment or markup dispatch ({Code}); it is dropped", job.JobId, ContractEngineCodes.InvalidPayload);
            return Poison(ContractEngineCodes.InvalidPayload);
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
                _logger.LogInformation("Contract run {RunId}: the review job changes nothing (disabled)", dispatch.RunId);
                return Done();
            }

            _logger.LogError("Contract run {RunId}: the run records are not available on this stamp ({Code})", dispatch.RunId, ContractEngineCodes.RunStoreUnavailable);
            return Retry(ContractEngineCodes.RunStoreUnavailable);
        }

        try
        {
            // The message is untrusted (it only names a run): the run must be a contract review run, and only a Running one is continued.
            var header = await store.GetReviewRunHeaderAsync(dispatch.RunId, _time.GetUtcNow(), ct).ConfigureAwait(false);
            if (header is null)
            {
                _logger.LogError("Contract review job {JobId}: the run is not a contract review run ({Code}); it is dropped", job.JobId, ContractEngineCodes.NotAReviewRun);
                return Poison(ContractEngineCodes.NotAReviewRun);
            }

            if (header.State != PlaybookRunState.Running)
            {
                _logger.LogInformation("Contract run {RunId}: the review job changes nothing (the run is {State})", dispatch.RunId, header.State);
                return Done();
            }

            if (!enabled)
            {
                // The outputs are not acted on and no model call is made; the run must not wait for a result nothing will produce.
                var ended = await store.FailRunIfRunningAsync(
                    dispatch.RunId, ContractEngineCodes.RunFailureCode(ContractEngineCodes.Disabled), _time.GetUtcNow(), ct).ConfigureAwait(false);
                _logger.LogInformation("Contract run {RunId}: the review job changes nothing but the run's end (disabled:{Ended})", dispatch.RunId, ended);
                return Done();
            }

            // The dispatch's operation picks the continuation: a redline summary's markup, or a general review's review-segment (the payload reader admits no other).
            var result = string.Equals(dispatch.Operation, ContractEngineOperations.Markup, StringComparison.Ordinal)
                ? await new ContractRedlineContinuation(_services, _time, _logger).RunAsync(store, dispatch, ct).ConfigureAwait(false)
                : await new ContractReviewContinuation(_services, _time, _logger).RunAsync(store, dispatch, ct).ConfigureAwait(false);
            _logger.LogInformation("Contract run {RunId}: the review job ended {Result}", dispatch.RunId, result);
            return Done();
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            // A store or staging fault: the delivery is retried, and the retry finds the run as it was (idempotent). The exception message is never logged.
            _logger.LogError(
                "Contract run {RunId}: the review could not be continued ({ExceptionType}); the delivery {Action}",
                dispatch.RunId, ex.GetType().Name, job.IsFinalDelivery ? "is the last one" : "is retried");
            if (job.IsFinalDelivery)
            {
                await TryEndRunFailedAsync(store, dispatch.RunId).ConfigureAwait(false);
            }

            return Retry("the review could not be completed");
        }
    }

    /// <summary>The last chance: the processor dead-letters this delivery's message, so the run is ended failed now (only while it is Running). Best effort.</summary>
    private async Task TryEndRunFailedAsync(PlaybookRunRecordStore store, Guid runId)
    {
        try
        {
            // Not the caller's token: the host may be shutting down, and the run must not be left waiting behind a dead-lettered message.
            await store.FailRunIfRunningAsync(
                runId, ContractEngineCodes.RunFailureCode(ContractEngineCodes.ReviewJobFailed), _time.GetUtcNow(), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError("Contract run {RunId}: the run could not be ended after the last delivery ({ExceptionType})", runId, ex.GetType().Name);
        }
    }
}
