using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake.Engine;

namespace Sprk.Bff.Api.Services.Ai.ContractEngine;

/// <summary>
/// What a redline summary does after its <c>markup</c> dispatch completed (specialist-legal-agents-contracts-r2 task 021; FR-18, FR-03, FR-15): read
/// <c>markup.json</c>, set the format-only changes apart (deterministically, never sent to the model: <see cref="ContractRedlineMarkup"/>), refuse a document with more
/// substantive changes than a summary takes, rebuild the compiled positions the run started with, summarise the substantive changes through
/// <see cref="IAgreementAi.SummarizeRedlineAsync"/>, record one <c>change:</c> row per change and the closing row, and end the run Completed. It is the redline branch of the
/// review's ONE follow-up job (<see cref="ContractReviewJobHandler"/>), the sibling of <see cref="ContractReviewContinuation"/>: it runs in that job, never on the engine-completion
/// processor, and it never sends, submits or builds a job and never dispatches another engine operation (one dispatch per run).
/// </summary>
/// <remarks>
/// <para><b>The same guarantees as the review continuation</b>: the profile of the START (its hash must equal the one the run recorded; a changed or unresolvable profile ends
/// the run failed), every write conditional on the run still being Running (a cancel is never overwritten, K2), derived row ids (a repeated delivery creates one row per change
/// and the first answer stays), a store or staging fault propagates so the delivery is retried, and a model or contract failure ends the run with a closed code (a retry would
/// not change it).</para>
/// <para><b>Nothing partial is ever stored</b>: the facade refuses an answer that does not cover every change exactly once, and this step checks the count again; the rows are
/// written change by change and the closing row last, and a summary reads back only once its closing row is there (<see cref="PlaybookRunRecordStore.RecordRedlineSummaryAsync"/>).</para>
/// <para><b>Batches.</b> A document's substantive changes (at most <see cref="AgreementRedlineLimits.MaxSubstantiveChanges"/>) go to the facade in batches of
/// <see cref="AgreementRedlineLimits.SummaryBatchSize"/>, because one call of the Action cannot answer more than its output ceiling holds. At most <see cref="SummaryConcurrency"/>
/// batches are in flight at once, all within ONE deadline of <see cref="SummaryTimeout"/> (below the job's message-lock renewal, so a slow model ends the run with a closed
/// timed-out code instead of letting the lock lapse and the delivery repeat the whole plan). Each batch is checked on its own (each of its changes answered exactly once); the
/// first failure, refusal or timeout cancels the rest; the answers are combined in document order whatever order the batches finished in and stored ONCE, only after every batch
/// is valid, so a batch that fails or is refused ends the run with no row written, and a repeated delivery of a finished run is still a no-op. The run is checked (one conditional
/// touch at a time) before each call, so a cancel stops the calls not yet made. The stored closing row records the reader's warning codes, the Action version and the number of
/// batches.</para>
/// <para>ADR-015: logs carry the run id, closed codes, counts and exception types only; the document's changes and the summaries never leave this method except to the facade and the stored rows.</para>
/// </remarks>
internal sealed class ContractRedlineContinuation
{
    internal const string MarkupFile = "markup.json";

    /// <summary>
    /// The most batches in flight at once. Each carries the caller's full position set as input, so more at once would multiply the input cost of one plan and the load on the model
    /// deployment for no gain; a plan of 80 changes is 12 batches, so 3 waves.
    /// </summary>
    internal const int SummaryConcurrency = 4;

    /// <summary>
    /// The most time ALL the model calls of one plan may take. The job's message lock is renewed for five minutes (<c>ServiceBusOptions.MaxAutoLockRenewalDuration</c>); a plan that
    /// outlasted it would lose the lock, the message would be delivered again and the whole plan repeated. Past this the calls are cancelled and the run ends failed with
    /// <see cref="ContractEngineCodes.Timeout"/> (it can be started again), leaving a minute for the rows and the end.
    /// </summary>
    internal static readonly TimeSpan SummaryTimeout = TimeSpan.FromMinutes(4);

    private readonly IServiceProvider _services;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    public ContractRedlineContinuation(IServiceProvider services, TimeProvider time, ILogger logger)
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

        // Only a redline run (it recorded the markup operation) is continued by a markup dispatch: a general review's dispatch never reaches here.
        if (context is null || string.IsNullOrEmpty(context.ReviewType) || string.IsNullOrEmpty(context.ReviewSide)
            || !string.Equals(context.ContinuesFrom, ContractEngineOperations.Markup, StringComparison.Ordinal)
            || !string.Equals(dispatch.Operation, ContractEngineOperations.Markup, StringComparison.Ordinal))
        {
            return ContractReviewContinuationResult.NotAReview;
        }

        if (context.State != PlaybookRunState.Running)
        {
            _logger.LogInformation("Redline run {RunId}: not continued, the run is {State}", runId, context.State);
            return ContractReviewContinuationResult.NoLongerRunning;
        }

        // Only a dispatch that ended Completed is used (a timeout or an engine failure already ended the run).
        var row = await store.GetEngineRowStateAsync(runId, dispatch.Operation, dispatch.DispatchAttempt, ct).ConfigureAwait(false);
        if (row is not { Outcome: PlaybookNodeRunOutcome.Completed })
        {
            return ContractReviewContinuationResult.NoLongerRunning;
        }

        // The touch and the K2 check in one conditional write: a cancelled or ended run is not continued.
        if (!await store.TouchRunIfRunningAsync(runId, _time.GetUtcNow(), ct).ConfigureAwait(false))
        {
            _logger.LogInformation("Redline run {RunId}: not continued, the run is no longer running", runId);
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

        // The engine's output, read and separated deterministically before any model is called or any profile is compiled.
        var markup = await staging.ReadOutputAsync(dispatch, MarkupFile, ct).ConfigureAwait(false);
        if (markup is null || markup.IsEmpty)
        {
            return await EndFailedAsync(store, runId, ContractEngineCodes.RedlineOutputMissing, ct).ConfigureAwait(false);
        }

        var read = ContractRedlineMarkup.Read(markup);
        switch (read.Status)
        {
            case ContractRedlineMarkupStatus.Invalid:
                return await EndFailedAsync(store, runId, ContractEngineCodes.RedlineOutputInvalid, ct).ConfigureAwait(false);

            case ContractRedlineMarkupStatus.TooManyChanges:
                _logger.LogWarning("Redline run {RunId}: more than {Max} substantive changes; nothing is summarised", runId, AgreementRedlineLimits.MaxSubstantiveChanges);
                return await EndFailedAsync(store, runId, ContractEngineCodes.RedlineTooManyChanges, ct).ConfigureAwait(false);
        }

        // The profile the run started with: the same layers, compiled again, accepted only when they hash to what the run recorded.
        var resolution = await profiles.ResolveForSystemUserAsync(startedBy, ct).ConfigureAwait(false);
        if (!resolution.IsResolved)
        {
            _logger.LogWarning("Redline run {RunId}: the starter's profile was refused ({RefusalCode})", runId, resolution.RefusalCode);
            return await EndFailedAsync(store, runId, ContractEngineCodes.ReviewProfileUnavailable, ct).ConfigureAwait(false);
        }

        var profile = resolution.Profile;
        if (!string.Equals(profile.VersionHash, context.ProfileHash, StringComparison.Ordinal))
        {
            return await EndFailedAsync(store, runId, ContractEngineCodes.ReviewProfileChanged, ct).ConfigureAwait(false);
        }

        var positions = profile.Positions
            .Where(p => string.Equals(p.OnBehalfOf, context.ReviewSide, StringComparison.Ordinal)
                        && string.Equals(AgreementPracticeMap.PracticeOfTopic(p.TopicId), practice, StringComparison.Ordinal))
            .ToList();
        if (positions.Count == 0)
        {
            return await EndFailedAsync(store, runId, ContractEngineCodes.ReviewNoPositions, ct).ConfigureAwait(false);
        }

        // The changes go to the facade in batches of SummaryBatchSize, a few at a time, within one deadline: one call of the Action cannot answer more than its output ceiling holds
        // (task 021 review F4). Each batch is asked with the same positions and checked on its own; nothing is stored until ALL of them are valid, so a failed, refused or timed-out
        // batch leaves no row and never a partial set.
        var batches = read.Substantive.Chunk(AgreementRedlineLimits.SummaryBatchSize).Select(b => (IReadOnlyList<AgreementRedlineChange>)b).ToArray();
        var summarised = await SummariseBatchesAsync(store, ai, runId, context.ReviewType, context.ReviewSide, profile, positions, batches, ct).ConfigureAwait(false);
        if (summarised.NoLongerRunning)
        {
            // Cancelled or ended while the batches were being asked: the calls not yet made were not made, and nothing was written.
            _logger.LogInformation("Redline run {RunId}: the run is no longer running; no summary was recorded", runId);
            return ContractReviewContinuationResult.NoLongerRunning;
        }

        if (summarised.FailureCode is { } failureCode)
        {
            return await EndFailedAsync(store, runId, failureCode, ct).ConfigureAwait(false);
        }

        var items = summarised.Items!;
        var stored = new StoredRedlineSummary(
            items.Select(i => new StoredRedlineItem(i.ChangeId, i.Clause, i.Topic, i.Rating, i.Summary)).ToList(),
            read.FormatOnlyCount,
            read.FormatOnly.Select(f => new StoredFormatOnlyChange(f.ChangeId, f.Clause)).ToList())
        {
            Warnings = read.Warnings,
            ActionVersion = AgreementRedlineSummaryAction.Version,
            Batches = batches.Length,
        };

        // A value the store cannot hold can never be stored: end the run now, since a retry of the delivery would fail the same way (poison).
        try
        {
            RedlineChangeRowName.SerializeEnd(stored);
            foreach (var item in stored.Items)
            {
                RedlineChangeRowName.Build(item.ChangeId, item.Rating);
                RedlineChangeRowName.SerializeChange(item);
            }
        }
        catch (ArgumentException)
        {
            return await EndFailedAsync(store, runId, ContractEngineCodes.RedlineSummaryInvalid, ct).ConfigureAwait(false);
        }

        // Conditional on the run still reading Running (a cancel that landed during the model call): no row is written for a run that is not.
        if (!await store.RecordRedlineSummaryAsync(runId, stored, _time.GetUtcNow(), ct).ConfigureAwait(false))
        {
            _logger.LogInformation("Redline run {RunId}: the run is no longer running; no summary was recorded", runId);
            return ContractReviewContinuationResult.NoLongerRunning;
        }

        // Only a committed summary completes the run (consolidation-r1 review of 74a6f419d1): a closing row an earlier delivery left with another
        // count would otherwise leave a Completed run whose summary never reads back. That is not repairable by a retry, so the run fails closed.
        if (!await store.IsRedlineSummaryCommittedAsync(runId, ct).ConfigureAwait(false))
        {
            _logger.LogWarning("Redline run {RunId}: the stored summary does not read back whole ({Code})", runId, ContractEngineCodes.RedlineSummaryInvalid);
            return await EndFailedAsync(store, runId, ContractEngineCodes.RedlineSummaryInvalid, ct).ConfigureAwait(false);
        }

        if (!await store.CompleteRunIfRunningAsync(runId, _time.GetUtcNow(), ct).ConfigureAwait(false))
        {
            _logger.LogInformation("Redline run {RunId}: the run ended before its summary could complete it; it is left as it is", runId);
            return ContractReviewContinuationResult.NoLongerRunning;
        }

        _logger.LogInformation(
            "Redline run {RunId}: completed with {ChangeCount} summarised changes in {BatchCount} calls, {FormatOnlyCount} format-only changes and {WarningCount} reader warning codes",
            runId, stored.Items.Count, stored.Batches, stored.FormatOnlyCount, stored.Warnings.Count);
        return ContractReviewContinuationResult.Completed;
    }

    /// <summary>What the batches came to: every answer in document order, or the one reason they did not (a closed failure code, or the run no longer running).</summary>
    private sealed record BatchOutcome(IReadOnlyList<AgreementRedlineItem>? Items, string? FailureCode, bool NoLongerRunning);

    /// <summary>The reason the batches were stopped: set once, by the first batch (or the deadline) to give one.</summary>
    private sealed record BatchStop(string? FailureCode, bool NoLongerRunning);

    /// <summary>
    /// Asks the facade for every batch, at most <see cref="SummaryConcurrency"/> at a time, all within <see cref="SummaryTimeout"/> (a timer on this class's clock). The first batch that
    /// fails, is refused or finds the run no longer running stops the rest (their calls are cancelled, the ones not started are not made); an elapsed deadline stops them too and reads
    /// <see cref="ContractEngineCodes.Timeout"/>. The answers come back in batch order, whatever order the calls finished in. A store fault propagates (the delivery is retried), and so
    /// does the job's own cancellation.
    /// </summary>
    private async Task<BatchOutcome> SummariseBatchesAsync(
        PlaybookRunRecordStore store,
        IAgreementAi ai,
        Guid runId,
        string contractType,
        string side,
        CompiledAgentProfile profile,
        IReadOnlyList<AgentPosition> positions,
        IReadOnlyList<AgreementRedlineChange>[] batches,
        CancellationToken ct)
    {
        var answers = new IReadOnlyList<AgreementRedlineItem>?[batches.Length];
        BatchStop? stopped = null;
        using var deadline = new CancellationTokenSource(SummaryTimeout, _time);
        using var plan = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        using var touchGate = new SemaphoreSlim(1, 1);

        void Stop(BatchStop why)
        {
            if (Interlocked.CompareExchange(ref stopped, why, null) is null)
            {
                plan.Cancel();
            }
        }

        async ValueTask AskAsync((IReadOnlyList<AgreementRedlineChange> Batch, int Index) item, CancellationToken token)
        {
            // The run is still Running? One touch at a time: it is a conditional write on the run's row version, and two at once would only fight for it.
            bool running;
            try
            {
                await touchGate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    running = await store.TouchRunIfRunningAsync(runId, _time.GetUtcNow(), token).ConfigureAwait(false);
                }
                finally
                {
                    touchGate.Release();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Stopped while waiting for the touch: only a real store fault leaves this method as an exception (so the delivery is retried), never the stop itself.
                return;
            }

            if (!running)
            {
                Stop(new BatchStop(null, true));
                return;
            }

            AgreementRedlineSummary summary;
            try
            {
                summary = await ai.SummarizeRedlineAsync(
                    new AgreementRedlineSummaryRequest
                    {
                        ContractType = contractType,
                        PartySide = side,
                        Positions = positions,
                        Changes = item.Batch,
                        ModelTier = profile.DefaultModelTier,
                        ProfileVersion = profile.VersionHash,
                        SubjectId = runId,
                    },
                    token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Stopped by another batch's failure, by the deadline or by the job itself: the reason is read after the loop.
                return;
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                // A client that answers a cancelled token with another exception (an aborted connection) is still a cancellation: the reason
                // (the job's own cancellation, the deadline, or another batch's stop) is read after the loop, never reported as a model failure.
                return;
            }
            catch (Exception ex)
            {
                var code = CodeOf(ex);
                _logger.LogWarning(
                    "Redline run {RunId}: the summary failed in batch {Batch} of {BatchCount} ({Code}, {ExceptionType})", runId, item.Index + 1, batches.Length, code, ex.GetType().Name);
                Stop(new BatchStop(code, false));
                return;
            }

            // The facade refuses a summary that does not answer every change exactly once; checked again, per batch, so a stored summary is never partial.
            if (!Answers(item.Batch, summary))
            {
                _logger.LogWarning("Redline run {RunId}: batch {Batch} of {BatchCount} did not answer each of its changes exactly once", runId, item.Index + 1, batches.Length);
                Stop(new BatchStop(ContractEngineCodes.RedlineSummaryInvalid, false));
                return;
            }

            answers[item.Index] = summary.Items;
        }

        try
        {
            await Parallel.ForEachAsync(
                batches.Select((batch, index) => (Batch: batch, Index: index)),
                new ParallelOptions { MaxDegreeOfParallelism = SummaryConcurrency, CancellationToken = plan.Token },
                AskAsync).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (plan.IsCancellationRequested)
        {
            // Decided below: a stop recorded by a batch, the deadline, or the job's own cancellation.
        }

        if (Volatile.Read(ref stopped) is { } why)
        {
            return new BatchOutcome(null, why.FailureCode, why.NoLongerRunning);
        }

        if (answers.All(a => a is not null))
        {
            return new BatchOutcome(answers.SelectMany(a => a!).ToList(), null, false);
        }

        // Not all answered and no batch gave a reason: the job itself is stopping (the delivery is retried), or the deadline passed.
        ct.ThrowIfCancellationRequested();
        if (deadline.IsCancellationRequested)
        {
            _logger.LogWarning("Redline run {RunId}: the summary did not finish within {Timeout}; nothing is stored", runId, SummaryTimeout);
            return new BatchOutcome(null, ContractEngineCodes.Timeout, false);
        }

        return new BatchOutcome(null, ContractEngineCodes.RedlineSummaryInvalid, false);
    }

    /// <summary>True when <paramref name="summary"/> answers each of <paramref name="asked"/> exactly once and nothing else (the same check the facade makes, so a stored summary is never partial).</summary>
    private static bool Answers(IReadOnlyList<AgreementRedlineChange> asked, AgreementRedlineSummary? summary)
    {
        if (summary?.Items is not { } items)
        {
            return false;
        }

        var answered = items.Select(i => i.ChangeId).ToHashSet(StringComparer.Ordinal);
        return items.Count == asked.Count && answered.Count == asked.Count && asked.All(c => answered.Contains(c.ChangeId));
    }

    /// <summary>The closed redline code of a facade failure: the model call or its binding, the AI kill switch, or a refused request or output.</summary>
    internal static string CodeOf(Exception ex) => ex switch
    {
        AgreementAiException { ReasonCode: AgreementAiException.CompletionFailed } => ContractEngineCodes.RedlineSummaryFailed,
        AgreementAiException { ReasonCode: AgreementAiException.BindingMissing } => ContractEngineCodes.ReviewNotConfigured,
        FeatureDisabledException => ContractEngineCodes.ReviewNotConfigured,
        _ => ContractEngineCodes.RedlineSummaryInvalid,
    };

    /// <summary>Ends the run Failed with the existing failure code <paramref name="code"/> maps to (only while it is Running).</summary>
    private async Task<ContractReviewContinuationResult> EndFailedAsync(PlaybookRunRecordStore store, Guid runId, string code, CancellationToken ct)
    {
        await store.FailRunIfRunningAsync(runId, ContractEngineCodes.RunFailureCode(code), _time.GetUtcNow(), ct).ConfigureAwait(false);
        _logger.LogWarning("Redline run {RunId}: ended failed ({Code})", runId, code);
        return ContractReviewContinuationResult.Failed;
    }
}
