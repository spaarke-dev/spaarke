using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Ai.ContractEngine;

/// <summary>How <see cref="ContractReviewContinuation.RunAsync"/> ended.</summary>
internal enum ContractReviewContinuationResult
{
    /// <summary>The run is not the function this continuation serves (it names no type and side, or it is the other function's run): nothing was done, nothing is owed to it.</summary>
    NotAReview,

    /// <summary>The run is no longer Running (cancelled, ended by another delivery, or stale), or its dispatch row did not end Completed: nothing was written.</summary>
    NoLongerRunning,

    /// <summary>The outcomes are recorded and the run ended Completed by this call.</summary>
    Completed,

    /// <summary>The run was ended Failed with one of the review codes of <see cref="ContractEngineCodes"/>.</summary>
    Failed,
}

/// <summary>
/// What a general contract review does after its <c>review-segment</c> dispatch completed (specialist-legal-agents-contracts-r2 task 020; FR-02,
/// FR-03, FR-07, FR-15): read <c>clauses.json</c>, rebuild the compiled positions the run started with, build the position plan through
/// <see cref="IAgreementAi.BuildPositionPlanAsync"/>, record one outcome per position and end the run Completed. It runs in the review's one
/// follow-up job (<see cref="ContractReviewJobHandler"/>), never on the engine-completion processor, and it never sends, submits or builds a job and
/// never dispatches another engine operation (one dispatch per run; the markup function of task 021 is a separate run, continued by its sibling
/// <see cref="ContractRedlineContinuation"/> in the same job).
/// </summary>
/// <remarks>
/// <para><b>The profile of the start, not the caller's current one.</b> The run row records the compiled profile's version hash at start
/// (<c>sprk_profilehash</c>) and the starter. The completion compiles the starter's own layers again (<see cref="AgentProfileResolver.ResolveForSystemUserAsync"/>,
/// read from the store, never the cache) and uses them only if their hash equals the recorded one; any difference, or a profile that cannot be
/// resolved, ends the run Failed (<see cref="ContractEngineCodes.ReviewProfileChanged"/>, <see cref="ContractEngineCodes.ReviewProfileUnavailable"/>).
/// A review is therefore never built on positions other than the ones the starter's start was checked against, and the model tier is the one that
/// compiled profile states (FR-03).</para>
/// <para><b>Idempotent and never backwards.</b> Every write is conditional on the run still being Running (<see cref="PlaybookRunRecordStore.TouchRunIfRunningAsync"/>,
/// <see cref="PlaybookRunRecordStore.CompleteRunIfRunningAsync"/>, <see cref="PlaybookRunRecordStore.FailRunIfRunningAsync"/>), so a repeated
/// completion does nothing once the run has ended and a cancel that lands between the dispatch and this step is never overwritten (K2). Outcome rows
/// have derived ids and a topic that already has one is skipped. A store fault propagates, so the delivery is retried; a refused model answer is
/// asked for once more, and any other model or contract failure ends the run (the dispatch row is already closed).</para>
/// <para>ADR-015: logs carry the run id, closed codes and exception types only; the clauses, positions and plan never leave this method except to
/// the facade and the stored outcome codes.</para>
/// </remarks>
internal sealed class ContractReviewContinuation
{
    internal const string ClausesFile = "clauses.json";

    /// <summary>
    /// How long <see cref="ServiceBusJobProcessor"/> renews a message's lock (its <c>MaxAutoLockRenewalDuration</c>). A delivery that lasts longer is delivered again while the first
    /// still runs, and pays for the model twice.
    /// </summary>
    internal static readonly TimeSpan JobLockRenewal = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The most time the plan's model call may take, a second ask after a refused answer and the client library's own retries included
    /// (one attempt may take five minutes, and it makes up to four). Past this the call is cancelled and the run ends failed with <see cref="ContractEngineCodes.Timeout"/> (it can be started again), leaving a minute of the lock for the reads before and the rows after.
    /// </summary>
    internal static readonly TimeSpan PlanTimeout = JobLockRenewal - TimeSpan.FromMinutes(1);

    private readonly IServiceProvider _services;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    public ContractReviewContinuation(IServiceProvider services, TimeProvider time, ILogger logger)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<ContractReviewContinuationResult> RunAsync(PlaybookRunRecordStore store, IntakeEngineDispatchId dispatch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(store);
        var runId = dispatch.RunId;
        var context = await store.ReadReviewRunContextAsync(runId, _time.GetUtcNow(), ct).ConfigureAwait(false);
        if (context is null || string.IsNullOrEmpty(context.ReviewType) || string.IsNullOrEmpty(context.ReviewSide)
            || !string.Equals(context.ContinuesFrom, ContractEngineOperations.ReviewSegment, StringComparison.Ordinal)
            || !string.Equals(dispatch.Operation, ContractEngineOperations.ReviewSegment, StringComparison.Ordinal))
        {
            // Not a general review (no type and side), or a run of the other function (a redline run is continued only by a markup dispatch, and this by a review-segment one).
            return ContractReviewContinuationResult.NotAReview;
        }

        if (context.State != PlaybookRunState.Running)
        {
            _logger.LogInformation("Contract review {RunId}: not continued, the run is {State}", runId, context.State);
            return ContractReviewContinuationResult.NoLongerRunning;
        }

        // Only a dispatch that ended Completed is used (a timeout or an engine failure already ended the run).
        var row = await store.GetEngineRowStateAsync(runId, dispatch.Operation, dispatch.DispatchAttempt, ct).ConfigureAwait(false);
        if (row is not { Outcome: PlaybookNodeRunOutcome.Completed })
        {
            return ContractReviewContinuationResult.NoLongerRunning;
        }

        // The touch (decisions row 70) and the K2 check in one conditional write: a cancelled or ended run is not continued.
        if (!await store.TouchRunIfRunningAsync(runId, _time.GetUtcNow(), ct).ConfigureAwait(false))
        {
            _logger.LogInformation("Contract review {RunId}: not continued, the run is no longer running", runId);
            return ContractReviewContinuationResult.NoLongerRunning;
        }

        var profiles = _services.GetService<AgentProfileResolver>();
        var ai = _services.GetService<IAgreementAi>();
        var staging = _services.GetService<IntakeEngineStaging>();
        if (profiles is null || ai is null || staging is null)
        {
            return await EndFailedAsync(store, runId, ContractEngineCodes.ReviewNotConfigured, ct).ConfigureAwait(false);
        }

        if (!AgreementPracticeMap.TryGetPractice(context.ReviewType, out var practice))
        {
            return await EndFailedAsync(store, runId, ContractEngineCodes.ReviewNoPositions, ct).ConfigureAwait(false);
        }

        if (context.StartedBy is not { } startedBy || string.IsNullOrEmpty(context.ProfileHash))
        {
            return await EndFailedAsync(store, runId, ContractEngineCodes.ReviewProfileUnavailable, ct).ConfigureAwait(false);
        }

        var clauses = await staging.ReadOutputAsync(dispatch, ClausesFile, ct).ConfigureAwait(false);
        if (clauses is null || clauses.IsEmpty)
        {
            return await EndFailedAsync(store, runId, ContractEngineCodes.ReviewOutputMissing, ct).ConfigureAwait(false);
        }

        // The profile the run started with: the same layers, compiled again, accepted only when they hash to what the run recorded.
        var resolution = await profiles.ResolveForSystemUserAsync(startedBy, ct).ConfigureAwait(false);
        if (!resolution.IsResolved)
        {
            _logger.LogWarning("Contract review {RunId}: the starter's profile was refused ({RefusalCode})", runId, resolution.RefusalCode);
            return await EndFailedAsync(store, runId, ContractEngineCodes.ReviewProfileUnavailable, ct).ConfigureAwait(false);
        }

        var profile = resolution.Profile;
        if (!string.Equals(profile.VersionHash, context.ProfileHash, StringComparison.Ordinal))
        {
            return await EndFailedAsync(store, runId, ContractEngineCodes.ReviewProfileChanged, ct).ConfigureAwait(false);
        }

        var positions = profile.Positions
            .Where(p => string.Equals(p.Side, context.ReviewSide, StringComparison.Ordinal)
                        && string.Equals(AgreementPracticeMap.PracticeOfTopic(p.TopicId), practice, StringComparison.Ordinal))
            .ToList();
        if (positions.Count == 0)
        {
            return await EndFailedAsync(store, runId, ContractEngineCodes.ReviewNoPositions, ct).ConfigureAwait(false);
        }

        var request = new AgreementPositionPlanRequest
        {
            SegmentationJson = clauses.ToString(),
            ContractType = context.ReviewType,
            PartySide = context.ReviewSide,
            Positions = positions,
            ModelTier = profile.DefaultModelTier,
            ProfileVersion = profile.VersionHash,
            SubjectId = runId,
        };
        AgreementPositionPlan? plan = null;
        using var deadline = new CancellationTokenSource(PlanTimeout, _time);
        using var call = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);

        // The model's answer can contradict itself (dev run of 2026-12-30): it is asked for ONCE more, within the same deadline and only while the run is still running.
        for (var ask = 1; plan is null; ask++)
        {
            // Outside the try: a store fault here propagates, so the delivery is retried.
            if (ask > 1 && !await store.TouchRunIfRunningAsync(runId, _time.GetUtcNow(), ct).ConfigureAwait(false))
            {
                _logger.LogInformation("Contract review {RunId}: not asked again, the run is no longer running", runId);
                return ContractReviewContinuationResult.NoLongerRunning;
            }

            try
            {
                plan = await ai.BuildPositionPlanAsync(request, call.Token).ConfigureAwait(false);
            }
            catch (AgreementAiException ex) when (ask == 1 && IsRefusedAnswer(ex) && !call.IsCancellationRequested)
            {
                _logger.LogWarning("Contract review {RunId}: the position plan was refused ({Reason}); asking once more", runId, ex.ReasonCode);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                // Any exception: a client may answer a cancelled token with an aborted connection. It is the deadline, never a model failure.
                _logger.LogWarning("Contract review {RunId}: the position plan did not finish within {Timeout} ({ExceptionType}); nothing is stored", runId, PlanTimeout, ex.GetType().Name);
                return await EndFailedAsync(store, runId, ContractEngineCodes.Timeout, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // The host is stopping: the library answers a cancel during its second attempt with another exception, which the facade reports as a failed call. The next delivery continues.
                ct.ThrowIfCancellationRequested();
                var code = CodeOf(ex);
                _logger.LogWarning("Contract review {RunId}: the position plan failed ({Code}, {ExceptionType})", runId, code, ex.GetType().Name);
                return await EndFailedAsync(store, runId, code, ct).ConfigureAwait(false);
            }
        }

        // The facade refuses an outcome list that does not cover every position exactly; checked again so a stored review is never partial.
        var outcomes = plan.PositionOutcomes.Select(o => new StoredPositionOutcome(o.TopicId, o.Outcome)).ToList();
        if (outcomes.Count != positions.Count)
        {
            return await EndFailedAsync(store, runId, ContractEngineCodes.ReviewPlanInvalid, ct).ConfigureAwait(false);
        }

        // A topic id too long for its row name can never be stored: end the run now, since a retry of the delivery would fail the same way (poison).
        if (outcomes.Any(o => !PositionOutcomeRowName.TryParse(SafeRowName(o), out _, out _)))
        {
            return await EndFailedAsync(store, runId, ContractEngineCodes.ReviewPlanInvalid, ct).ConfigureAwait(false);
        }

        // Conditional on the run still reading Running (a cancel that landed during the model call): no row is written for a run that is not.
        if (!await store.RecordPositionOutcomesAsync(runId, outcomes, _time.GetUtcNow(), ct).ConfigureAwait(false))
        {
            _logger.LogInformation("Contract review {RunId}: the run is no longer running; no outcome was recorded", runId);
            return ContractReviewContinuationResult.NoLongerRunning;
        }

        if (!await store.CompleteRunIfRunningAsync(runId, _time.GetUtcNow(), ct).ConfigureAwait(false))
        {
            _logger.LogInformation("Contract review {RunId}: the run ended before its outcomes could complete it; it is left as it is", runId);
            return ContractReviewContinuationResult.NoLongerRunning;
        }

        _logger.LogInformation("Contract review {RunId}: completed with {OutcomeCount} position outcomes", runId, outcomes.Count);
        return ContractReviewContinuationResult.Completed;
    }

    /// <summary>The row name an outcome would be stored under, or null when no valid name exists for it (a bad topic id or outcome code).</summary>
    private static string? SafeRowName(StoredPositionOutcome outcome)
    {
        try
        {
            return PositionOutcomeRowName.Build(outcome.TopicId, outcome.Outcome);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The model answered and its answer was refused, so another answer may be good. A failed call is not one: the client library has already retried it.</summary>
    private static bool IsRefusedAnswer(AgreementAiException ex) => ex.ReasonCode is AgreementAiException.OutputInvalid or AgreementAiException.PlanInvalid;

    /// <summary>The closed review code of a facade failure: the model call or its binding, the AI kill switch, or a refused output.</summary>
    internal static string CodeOf(Exception ex) => ex switch
    {
        AgreementAiException { ReasonCode: AgreementAiException.CompletionFailed } => ContractEngineCodes.ReviewPlanFailed,
        AgreementAiException { ReasonCode: AgreementAiException.BindingMissing } => ContractEngineCodes.ReviewNotConfigured,
        FeatureDisabledException => ContractEngineCodes.ReviewNotConfigured,
        _ => ContractEngineCodes.ReviewPlanInvalid,
    };

    /// <summary>Ends the run Failed with the existing failure code <paramref name="reviewCode"/> maps to (only while it is Running).</summary>
    private async Task<ContractReviewContinuationResult> EndFailedAsync(PlaybookRunRecordStore store, Guid runId, string reviewCode, CancellationToken ct)
    {
        await store.FailRunIfRunningAsync(runId, ContractEngineCodes.RunFailureCode(reviewCode), _time.GetUtcNow(), ct).ConfigureAwait(false);
        _logger.LogWarning("Contract review {RunId}: ended failed ({Code})", runId, reviewCode);
        return ContractReviewContinuationResult.Failed;
    }
}
