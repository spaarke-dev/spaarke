using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using NodaTime.Text;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// The payload of one <see cref="EvaluateActionJobHandler"/> job: ids, and two short tokens. Nothing else travels in the queue (ADR-004,
/// ADR-015, the project's job-payload rule): the Action's type and date are read from its <c>sprk_event</c> row, the facts from the fact
/// resolver, the rules from the applied release.
/// </summary>
/// <param name="ActionEventId">The source Action's <c>sprk_event</c> row.</param>
/// <param name="RightId">The right the Action is about.</param>
/// <param name="FamilyId">The family the Action names, when it names one (a right outside it is not found, never widened).</param>
/// <param name="PassKey">What distinguishes this evaluation of the Action from another of the same Action (a recalculation id, a docket-build id); 1 to 48 of letters, digits and <c>_ . : -</c>. Null: <see cref="EvaluateActionJobHandler.DefaultPassKey"/>.</param>
/// <param name="AsOfDate">The run's as-of date, <c>yyyy-MM-dd</c> (a docket build evaluates as of its cutover). Null: the UTC date the first delivery ran.</param>
public sealed record EvaluateActionPayload(Guid ActionEventId, Guid RightId, Guid? FamilyId = null, string? PassKey = null, string? AsOfDate = null);

/// <summary>Event ids of <see cref="EvaluateActionJobHandler"/> and <see cref="RunRecorder"/> (the rules evaluation range is 50500-50519).</summary>
public static class RulesEvaluationEvents
{
    /// <summary>Information: a run finished (its status, release and plan hash).</summary>
    public static readonly EventId RunFinished = new(50500, nameof(RunFinished));

    /// <summary>Information: the run was already complete; nothing was done.</summary>
    public static readonly EventId RunAlreadyDone = new(50501, nameof(RunAlreadyDone));

    /// <summary>Warning: a delivery did not finish and will be retried (the code says why).</summary>
    public static readonly EventId RunRetry = new(50502, nameof(RunRetry));

    /// <summary>Error: the run failed and no retry will be made (the code says why).</summary>
    public static readonly EventId RunFailed = new(50503, nameof(RunFailed));

    /// <summary>Error: the payload is unreadable or the Action no longer exists; no run was written.</summary>
    public static readonly EventId RunSkipped = new(50504, nameof(RunSkipped));

    /// <summary>Warning: no owner could be resolved for the run, so it was not created.</summary>
    public static readonly EventId RunOwnerRefused = new(50505, nameof(RunOwnerRefused));

    /// <summary>Information: a retried run evaluated to a different plan than an earlier delivery stored.</summary>
    public static readonly EventId PlanChangedOnRetry = new(50506, nameof(PlanChangedOnRetry));
}

/// <summary>
/// <c>rules.evaluate</c> (spaarke-rules-engine-r1 task 401, FR-17): the ADR-004 <see cref="IJobHandler"/> that evaluates one Action of
/// one right with the applied release and records the run. Facts (task 400), the compiled index (task 210), the evaluation
/// (<see cref="Evaluator"/>, the one entry point), the run record (<see cref="RunRecorder"/>), then the plan goes to
/// <see cref="IPlanExecutor"/> (the null executor until task 402).
/// </summary>
/// <remarks>
/// <para><b>Once per run.</b> The run's id is deterministic (<see cref="RunRecorder.RunIdFor"/>), so a retry, a duplicate delivery and a
/// re-drive find the same row and never make a second. A Completed run is left as it is (no second evaluation, no second hand-off); a row
/// left InProgress or Failed is taken up again with the as-of date and instant its first delivery stored, so the retry evaluates what the
/// first delivery would have. The effects of the plan are the executor's to make once (task 402's atomic claims); this job never relies
/// on the run record for that.</para>
/// <para><b>Outcomes.</b> Success: a run finished as Completed or CompletedWithDiagnostics (missing facts, a conflict, a content defect, a
/// right whose facts cannot be read: all are diagnostics, stored, never an exception), or an already complete run. Failure (redelivered
/// 1/2/4/8 minutes, five deliveries, <see cref="JobContract.MaxDeliveryCount"/>, then dead-lettered): no release applied or readable yet,
/// an owner not resolved, a fault of Dataverse or the facts source, an executor that failed. Poisoned: an unreadable payload, an Action
/// that does not exist or has no type or date, an evaluator fault (a retry cannot change it), a fact source of an unsupported contract
/// version, or a fact resolver that cannot be built here. Nothing escapes except cancellation. Faults are logged by exception type and
/// stable code, never the message (it can carry content).</para>
/// <para><b>Identity.</b> Background: the facts are read as <see cref="FactCaller.ForBackgroundRun"/> (the BFF managed identity; a
/// walled right is readable and its result goes only into this run's own row, owned over the Action) and the rows are written app-only
/// (uac-r2 engine identity conditions). No person is recorded. The Action's declared facts (<c>action.receivedDate</c>, a family's member
/// list) and the right's open blocks are not supplied yet: a rule that reads one reports it missing (never defaulted), and the remedy
/// and close rules wait for task 403's open-block reader.</para>
/// <para><b>Dependencies are resolved when a job runs, not when the handler is built.</b> <c>ServiceBusJobProcessor</c> builds every
/// registered <see cref="IJobHandler"/> for every message of every job type. A handler that took the store, the file service and the
/// fact selector in its constructor would add them to every job's scope, and the selector refuses to be built outside Development and
/// Testing while the IP fact source (IP task 061) is not wired (<c>FactResolverSelector</c>): that would dead-letter every job of the BFF,
/// not only this one. So the constructor takes only the service provider, the clock and the logger.</para>
/// <para>Placement (ADR-004, ADR-052): a queue consumer on the main queue, no workload of its own. §11: no existing handler evaluates
/// an Action; without it Actions are never evaluated (FR-17).</para>
/// </remarks>
public sealed partial class EvaluateActionJobHandler : IJobHandler
{
    /// <summary>The job type.</summary>
    public const string JobTypeName = "rules.evaluate";

    /// <summary>The pass key of a payload that names none.</summary>
    public const string DefaultPassKey = "evaluate";

    /// <summary>The tenant key of the compiled index: one BFF serves one Dataverse environment, so one key names its one index.</summary>
    public const string TenantKey = "environment";

    /// <summary>
    /// The settings version a run records until task 418's settings service supplies one. A run records <c>none</c> and the index is built
    /// under it; when 418 lands it replaces this in <see cref="SettingsVersionOf"/>.
    /// </summary>
    public const string UnversionedSettings = "none";

    private const int PassKeyMaxLength = 48;

    private static readonly JsonSerializerOptions PayloadOptions = new(JsonSerializerDefaults.Web);
    private static readonly string[] ActionColumns = ["sprk_eventtypecode", "sprk_basedate"];

    private readonly IServiceProvider _services;
    private readonly TimeProvider _time;
    private readonly ILogger<EvaluateActionJobHandler> _logger;

    /// <summary>Creates the handler (see the remarks: only the cheap, always-buildable dependencies).</summary>
    public EvaluateActionJobHandler(IServiceProvider services, TimeProvider time, ILogger<EvaluateActionJobHandler> logger)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public string JobType => JobTypeName;

    /// <summary>The job for <paramref name="payload"/>: keyed on the run, carrying the producer's correlation id, five attempts.</summary>
    public static JobContract CreateJob(EvaluateActionPayload payload, string correlationId)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var runId = RunRecorder.RunIdFor(payload.ActionEventId, payload.RightId, payload.PassKey ?? DefaultPassKey);
        return new JobContract
        {
            JobId = Guid.NewGuid(),
            JobType = JobTypeName,
            SubjectId = payload.ActionEventId.ToString("D", CultureInfo.InvariantCulture),
            CorrelationId = correlationId,
            IdempotencyKey = RunRecorder.KeyFor(runId),
            Attempt = 1,
            MaxAttempts = JobContract.MaxDeliveryCount,
            CreatedAt = DateTimeOffset.UtcNow,
            Payload = JsonSerializer.SerializeToDocument(payload, PayloadOptions),
        };
    }

    /// <inheritdoc />
    public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var stopwatch = Stopwatch.StartNew();

        if (!TryReadPayload(job, out var payload, out var passKey, out var asOfDate))
        {
            _logger.LogError(RulesEvaluationEvents.RunSkipped,
                "[RULES-EVAL] job {JobId} has an unreadable payload; it is poisoned (a retry cannot fix it).", job.JobId);
            return JobOutcome.Poisoned(job.JobId, JobType, "rules.payload.invalid", job.Attempt, stopwatch.Elapsed);
        }

        var runId = RunRecorder.RunIdFor(payload.ActionEventId, payload.RightId, passKey);
        try
        {
            return await RunAsync(job, payload, passKey, asOfDate, runId, stopwatch, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Nothing else escapes. The type is logged, never the message (it can name a column value or a fact).
            _logger.LogWarning(RulesEvaluationEvents.RunRetry,
                "[RULES-EVAL] run {RunId} (job {JobId}) faulted ({ExceptionType}); the delivery will be retried.", runId, job.JobId, ex.GetType().Name);
            return JobOutcome.Failure(job.JobId, JobType, "rules.run.fault", job.Attempt, stopwatch.Elapsed);
        }
    }

    private async Task<JobOutcome> RunAsync(
        JobContract job, EvaluateActionPayload payload, string passKey, LocalDate? asOfDate, Guid runId, Stopwatch stopwatch, CancellationToken ct)
    {
        var recorder = _services.GetRequiredService<RunRecorder>();
        var entities = _services.GetRequiredService<IGenericEntityService>();

        // 1. The Action (type code and base date). One that is gone cannot be evaluated and no retry brings it back.
        var action = await ReadActionAsync(entities, payload.ActionEventId, ct).ConfigureAwait(false);
        if (action is null)
        {
            _logger.LogError(RulesEvaluationEvents.RunSkipped,
                "[RULES-EVAL] job {JobId}: Action {ActionEventId} does not exist; no run was written.", job.JobId, payload.ActionEventId);
            return JobOutcome.Poisoned(job.JobId, JobType, "rules.action.not_found", job.Attempt, stopwatch.Elapsed);
        }

        // 2. The run: found, or created and owned over the Action. The as-of and the instant are fixed by the first delivery.
        var instant = Instant.FromDateTimeOffset(_time.GetUtcNow());
        var seed = new RulesRunState
        {
            RunId = runId,
            ActionEventId = payload.ActionEventId,
            RightId = payload.RightId,
            FamilyId = payload.FamilyId,
            PassKey = passKey,
            ActionTypeCode = action.TypeCode,
            AsOf = RulesRunState.FormatDate(asOfDate ?? instant.InUtc().Date),
            EvaluatedAt = RulesRunState.FormatInstant(instant),
        };

        var correlationId = string.IsNullOrWhiteSpace(job.CorrelationId) ? job.JobId.ToString("N", CultureInfo.InvariantCulture) : job.CorrelationId;
        RunStart start;
        try
        {
            start = await recorder.StartAsync(seed, correlationId, ct).ConfigureAwait(false);
        }
        catch (RulesRunOwnerRefusedException refused)
        {
            // No row exists to write the failure on: the run id is the discoverable state.
            _logger.LogWarning(RulesEvaluationEvents.RunRetry,
                "[RULES-EVAL] run {RunId} (job {JobId}) has no owner ({ReasonCode}); the delivery will be retried.", runId, job.JobId, refused.RefusalCode);
            return JobOutcome.Failure(job.JobId, JobType, "rules.run.owner_refused", job.Attempt, stopwatch.Elapsed);
        }

        if (start.PriorStatus is RulesRunStatus.Completed or RulesRunStatus.CompletedWithDiagnostics)
        {
            _logger.LogInformation(RulesEvaluationEvents.RunAlreadyDone,
                "[RULES-EVAL] job {JobId}: run {RunId} was already complete ({Status}); nothing was done.", job.JobId, runId, start.PriorStatus);
            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }

        var state = start.State;
        var earlierPlanHash = state.PlanHash;
        state.ResetForAttempt();
        state.ActionTypeCode = action.TypeCode;
        if (string.IsNullOrWhiteSpace(action.TypeCode) || action.BaseDate is not { } baseDate)
        {
            return await FailAsync(job, recorder, state, "rules.action.incomplete", retryable: false, stopwatch, ct).ConfigureAwait(false);
        }

        var asOf = LocalDatePattern.Iso.Parse(state.AsOf!).Value;
        var evaluatedAt = InstantPattern.ExtendedIso.Parse(state.EvaluatedAt!).Value;

        // 3. The facts. Resolved when the job runs (see the remarks); a resolver that cannot be built here is a configuration fault.
        IFactResolver resolver;
        try
        {
            resolver = _services.GetRequiredService<IFactResolver>();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(RulesEvaluationEvents.RunFailed,
                "[RULES-EVAL] run {RunId}: the fact resolver cannot be built here ({ExceptionType}).", runId, ex.GetType().Name);
            return await FailAsync(job, recorder, state, "rules.facts.not_configured", retryable: false, stopwatch, ct).ConfigureAwait(false);
        }

        FactResolution facts;
        try
        {
            facts = await resolver.ResolveAsync(new FactRequest
            {
                RightId = payload.RightId,
                AsOf = evaluatedAt,
                Caller = FactCaller.ForBackgroundRun(),
                FamilyId = payload.FamilyId,
                ActionId = payload.ActionEventId.ToString("D", CultureInfo.InvariantCulture),
            }, ct).ConfigureAwait(false);
        }
        catch (FactContractVersionException)
        {
            return await FailAsync(job, recorder, state, "rules.facts.contract_version", retryable: false, stopwatch, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(RulesEvaluationEvents.RunRetry,
                "[RULES-EVAL] run {RunId}: the facts read faulted ({ExceptionType}).", runId, ex.GetType().Name);
            return await FailAsync(job, recorder, state, "rules.facts.fault", retryable: true, stopwatch, ct).ConfigureAwait(false);
        }

        if (facts.Snapshot is null)
        {
            // Not found and not readable are one answer (no existence signal): the run says its facts were unavailable and decides nothing.
            state.Diagnostics = [RunDiagnostics.FactsUnavailable()];
            state.Status = RulesRunStatus.CompletedWithDiagnostics;
            await recorder.FinishAsync(state, ct).ConfigureAwait(false);
            _logger.LogInformation(RulesEvaluationEvents.RunFinished,
                "[RULES-EVAL] run {RunId} finished {Status}: the facts of right {RightId} were unavailable.", runId, state.Status, payload.RightId);
            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }

        var snapshot = facts.Snapshot;
        state.FactSource = snapshot.Source.ToString();
        state.FactContractVersion = snapshot.ContractVersion;
        state.UnknownFacts = snapshot.UnknownFacts.ToList() is { Count: > 0 } unknown ? unknown : null;

        // 4. The compiled index of the applied release.
        var settingsVersion = SettingsVersionOf();
        state.SettingsVersion = settingsVersion;
        var store = _services.GetRequiredService<RuleStore>();
        var load = await store.LoadCurrentAsync(TenantKey, settingsVersion, ct).ConfigureAwait(false);
        if (load.State != RuleStoreLoadState.Loaded || load.Index is not { } index)
        {
            var code = load.State switch
            {
                RuleStoreLoadState.NoRelease => "rules.release.none",
                RuleStoreLoadState.Pending => "rules.release.pending",
                _ => "rules.release.unavailable",
            };
            return await FailAsync(job, recorder, state, code, retryable: true, stopwatch, ct).ConfigureAwait(false);
        }

        var content = index.Content;
        state.ReleaseId = content.ReleaseId;
        state.ReleaseContentHash = index.Key.ContentHash;
        state.EngineVersion = EngineVersion;

        // 5. Evaluate. Every rule of the release goes in: the evaluator selects versions and applies scope itself, and the rules of
        //    blocks and derivations are not all reachable by trigger (the index's lookup is not the evaluator's input).
        OutcomePlan plan;
        try
        {
            plan = Evaluator.Evaluate(new EvaluationContext
            {
                Action = new EvaluationAction { ActionId = payload.ActionEventId.ToString("D", CultureInfo.InvariantCulture), TypeCode = action.TypeCode!, BaseDate = baseDate },
                Facts = snapshot.Facts,
                Rules = content.Rules,
                Calendars = content.Calendars,
                Parameters = content.Parameters,

                // Without the catalog Evaluate skips the milestone overlay (a renewal filed in the same evaluation would plan from the old expiry).
                Catalog = content.Catalog,
                Settings = new EvaluationSettings { EngineVersion = EngineVersion, Release = content.ReleaseId },
                AsOf = asOf,
                CalendarKnownAt = evaluatedAt,
                OpenBlocks = [],
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // An evaluator that throws is an engine or content defect: the same inputs throw again, so no retry.
            _logger.LogError(RulesEvaluationEvents.RunFailed,
                "[RULES-EVAL] run {RunId}: the evaluator faulted ({ExceptionType}).", runId, ex.GetType().Name);
            return await FailAsync(job, recorder, state, "rules.engine.fault", retryable: false, stopwatch, ct).ConfigureAwait(false);
        }

        var canonical = PlanJson.Canonical(plan);
        var hash = PlanJson.Hash(plan);
        if (earlierPlanHash is { } earlier && !string.Equals(earlier, hash, StringComparison.Ordinal))
        {
            _logger.LogInformation(RulesEvaluationEvents.PlanChangedOnRetry,
                "[RULES-EVAL] run {RunId}: this delivery's plan differs from the one an earlier delivery stored ({Earlier} then {Current}).", runId, earlier, hash);
        }

        var diagnostics = RunDiagnostics.From(plan);
        state.PlanHash = hash;
        state.PlanStored = true;
        using (var planDocument = JsonDocument.Parse(canonical))
        {
            state.Plan = planDocument.RootElement.Clone();
        }

        state.DiagnosticsTruncated = diagnostics.Count > RulesRunState.MaxDiagnostics;
        state.Diagnostics = diagnostics.Count > RulesRunState.MaxDiagnostics ? diagnostics.Take(RulesRunState.MaxDiagnostics).ToList() : diagnostics;
        var status = RunDiagnostics.StatusOf(diagnostics);

        // 6. Hand the plan on. A plan with no intent has nothing to execute.
        if (plan.Intents.Count == 0)
        {
            state.Execution = new RunExecution(NothingToExecute);
        }
        else
        {
            var executor = _services.GetRequiredService<IPlanExecutor>();
            PlanExecutionResult result;
            try
            {
                result = await executor.ExecuteAsync(new PlanExecutionRequest(
                    runId, payload.ActionEventId, payload.RightId, payload.FamilyId, content.ReleaseId, settingsVersion, correlationId, plan), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(RulesEvaluationEvents.RunRetry,
                    "[RULES-EVAL] run {RunId}: the executor faulted ({ExceptionType}).", runId, ex.GetType().Name);
                result = new PlanExecutionResult(PlanExecutionState.Failed, "rules.exec.fault");
            }

            state.Execution = new RunExecution(result.State.ToString(), result.Code);
            if (result.State == PlanExecutionState.Failed)
            {
                return await FailAsync(job, recorder, state, result.Code ?? "rules.exec.failed", retryable: true, stopwatch, ct).ConfigureAwait(false);
            }
        }

        state.Status = status;
        state.ErrorCode = null;
        await recorder.FinishAsync(state, ct).ConfigureAwait(false);
        _logger.LogInformation(RulesEvaluationEvents.RunFinished,
            "[RULES-EVAL] run {RunId} finished {Status} (release {ReleaseId}, plan {PlanHash}).", runId, state.Status, content.ReleaseId, hash);
        return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
    }

    /// <summary>
    /// Ends a delivery that did not finish. A retryable failure that is not the final delivery leaves the run InProgress with the code and
    /// the state so far (the next delivery takes it up); a final delivery, or a failure no retry can fix, writes the run Failed. Never throws
    /// for a failed write: the outcome still says what happened.
    /// </summary>
    private async Task<JobOutcome> FailAsync(
        JobContract job, RunRecorder recorder, RulesRunState state, string code, bool retryable, Stopwatch stopwatch, CancellationToken ct)
    {
        var terminal = !retryable || job.IsFinalDelivery;
        try
        {
            if (terminal)
            {
                state.Status = RulesRunStatus.Failed;
                state.ErrorCode = code;
                await recorder.FinishAsync(state, ct).ConfigureAwait(false);
            }
            else
            {
                await recorder.NoteAttemptFailureAsync(state, code, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(RulesEvaluationEvents.RunRetry,
                "[RULES-EVAL] run {RunId}: the failure ({Code}) could not be written ({ExceptionType}).", state.RunId, code, ex.GetType().Name);
            return JobOutcome.Failure(job.JobId, JobType, code, job.Attempt, stopwatch.Elapsed);
        }

        if (terminal)
        {
            _logger.LogError(RulesEvaluationEvents.RunFailed, "[RULES-EVAL] run {RunId} failed ({Code}); no retry will be made.", state.RunId, code);
        }
        else
        {
            _logger.LogWarning(RulesEvaluationEvents.RunRetry, "[RULES-EVAL] run {RunId} did not finish ({Code}); the delivery will be retried.", state.RunId, code);
        }

        return retryable
            ? JobOutcome.Failure(job.JobId, JobType, code, job.Attempt, stopwatch.Elapsed)
            : JobOutcome.Poisoned(job.JobId, JobType, code, job.Attempt, stopwatch.Elapsed);
    }

    /// <summary>The settings version a run evaluates under (<see cref="UnversionedSettings"/> until task 418's settings service supplies one).</summary>
    private static string SettingsVersionOf() => UnversionedSettings;

    /// <summary>The <c>Spaarke.Rules</c> assembly's informational version without its build metadata: the engine version a plan is stamped with.</summary>
    private static string EngineVersion { get; } = EngineVersionOf(typeof(Evaluator).Assembly);

    private static string EngineVersionOf(Assembly assembly)
    {
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString() ?? "0.0.0";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus < 0 ? version : version[..plus];
    }

    /// <summary>The run's execution state when its plan has no intent.</summary>
    internal const string NothingToExecute = "NothingToExecute";

    private sealed record ActionRow(string? TypeCode, LocalDate? BaseDate);

    private static async Task<ActionRow?> ReadActionAsync(IGenericEntityService entities, Guid actionEventId, CancellationToken ct)
    {
        Entity row;
        try
        {
            row = await entities.RetrieveAsync(RunRecorder.ActionEntity, actionEventId, ActionColumns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return null;
        }

        // A date-only column: its calendar date as stored, never converted through a time zone.
        var date = row.GetAttributeValue<DateTime?>("sprk_basedate");
        return new ActionRow(
            row.GetAttributeValue<string>("sprk_eventtypecode")?.Trim(),
            date is { } d ? new LocalDate(d.Year, d.Month, d.Day) : null);
    }

    [GeneratedRegex("^[A-Za-z0-9_.:-]{1,48}$")]
    private static partial Regex PassKeyPattern();

    private static bool TryReadPayload(JobContract job, out EvaluateActionPayload payload, out string passKey, out LocalDate? asOfDate)
    {
        payload = null!;
        passKey = DefaultPassKey;
        asOfDate = null;
        if (job.Payload is null)
        {
            return false;
        }

        try
        {
            var read = JsonSerializer.Deserialize<EvaluateActionPayload>(job.Payload.RootElement, PayloadOptions);
            if (read is null || read.ActionEventId == Guid.Empty || read.RightId == Guid.Empty || read.FamilyId == Guid.Empty)
            {
                return false;
            }

            if (read.PassKey is { } key)
            {
                if (key.Length > PassKeyMaxLength || !PassKeyPattern().IsMatch(key))
                {
                    return false;
                }

                passKey = key;
            }

            if (read.AsOfDate is { } text)
            {
                var parsed = LocalDatePattern.Iso.Parse(text);
                if (!parsed.Success || text.Length != 10)
                {
                    return false;
                }

                asOfDate = parsed.Value;
            }

            payload = read;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
