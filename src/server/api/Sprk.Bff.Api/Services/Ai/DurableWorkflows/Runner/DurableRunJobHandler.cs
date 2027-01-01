using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;

/// <summary>The job of a workflow run: ids and keys only.</summary>
public sealed record DurableRunJobPayload(Guid RunId, string HarnessKey);

/// <summary>
/// ADR-004 job handler for <see cref="JobTypeName"/> (spaarke-ai-platform-consolidation-r1 task 063h, FR-25; design
/// <c>notes/task-063-design.md</c> §2): drives one run of an <see cref="IDurableWorkflow"/> over documents through its steps, with the run's
/// row as the state machine. Modelled on <c>IntakeRunJobHandler</c>, on the same runner core (<see cref="DurableRunDelivery"/>,
/// <see cref="DurableRunHeartbeat"/>, <see cref="DurableRunStore"/>).
/// </summary>
/// <remarks>
/// <para><b>Which rows.</b> A row of this job's harness key, of job type 7, that names no service request, whose workflow is registered and whose
/// state is readable. Any other row is refused without a write.</para>
/// <para><b>Before each step</b> the run is read again. In this order: a stored state it cannot go on from holds it; an asked-for cancel ends
/// it; a wait that has not ended ends the delivery; a switched-off workflow holds it; arguments that are not this run's hold it; then
/// <see cref="DurableRunAccessCheck"/>. Refused ends the run Failed. Not told, and arguments that cannot be read, are tried again, and the
/// final delivery holds the run.</para>
/// <para><b>A step's result</b> is stored after another access check, asked right before it is stored: refused or not told, it is dropped. A
/// stored step never runs again. A run whose last result came from outside is checked once more before it completes.</para>
/// <para><b>Waiting.</b> A step that waits is marked before it starts; the wait is stored with the end of the delivery. Whoever records the
/// result (<see cref="DurableRunRowStore{TState}.RecordExternalStepResultAsync"/>) sends the job again. This handler sends nothing.</para>
/// <para><b>Ends and holds.</b> A terminal status is the last write of a run, in the write that releases its claim; the run record follows it. A
/// held run keeps its status and is not ended; delivered again, it goes on from its stored state.</para>
/// <para><b>Logging (ADR-015).</b> Run id, step name, outcome, code and error type only.</para>
/// <para>§11: <i>Existing</i> - <c>IntakeRunJobHandler</c> runs a request's fixed stages. <i>Extension</i> - a workflow's steps are its own, and
/// a run over documents has no request, door or approval. <i>Cost of doing nothing</i> - an <see cref="IDurableWorkflow"/> on the BFF runner has
/// nothing that runs it.</para>
/// </remarks>
public sealed class DurableRunJobHandler : IJobHandler
{
    public const string JobTypeName = "DurableRun";

    /// <summary>The longest id of what a step waits on.</summary>
    internal const int MaxExternalIdLength = 200;

    /// <summary>The longest hold code: what the run row's error code column holds.</summary>
    internal const int MaxCodeLength = 50;

    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    private readonly DurableRunStore _store;
    private readonly DurableWorkflowRegistry _registry;
    private readonly DurableRunAccessCheck _access;
    private readonly IOptionsMonitor<DurableRunnerOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<DurableRunJobHandler> _logger;
    private readonly PlaybookRunRecordStore? _records;
    private readonly DurableRunRecorder? _recorder;

    /// <param name="records">The run records, or null where they are not registered: then a workflow that takes arguments cannot read them.</param>
    /// <param name="recorder">The run record's writer, or null where it is not registered: then no end is recorded.</param>
    public DurableRunJobHandler(
        DurableRunStore store,
        DurableWorkflowRegistry registry,
        DurableRunAccessCheck access,
        IOptionsMonitor<DurableRunnerOptions> options,
        TimeProvider time,
        ILogger<DurableRunJobHandler> logger,
        PlaybookRunRecordStore? records = null,
        DurableRunRecorder? recorder = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _access = access ?? throw new ArgumentNullException(nameof(access));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _records = records;
        _recorder = recorder;
    }

    public string JobType => JobTypeName;

    /// <summary>The job that starts or continues run <paramref name="runId"/>. The run, not the message, is what is idempotent.</summary>
    public static JobContract CreateJob(Guid runId, string harnessKey, string correlationId) => new()
    {
        JobType = JobTypeName,
        SubjectId = runId.ToString("D"),
        CorrelationId = correlationId,
        IdempotencyKey = $"durable-run-{runId:N}",
        Payload = JsonSerializer.SerializeToDocument(new DurableRunJobPayload(runId, harnessKey), PayloadJson),
    };

    public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var payload = ParsePayload(job.Payload);
        using var scope = _logger.BeginScope(new Dictionary<string, object?>
        {
            ["CorrelationId"] = job.CorrelationId,
            ["JobId"] = job.JobId,
            ["RunId"] = payload?.RunId,
        });

        if (payload is null)
        {
            _logger.LogError("Durable run job {JobId}: the payload is missing or has no runId/harnessKey", job.JobId);
            return JobOutcome.Poisoned(job.JobId, JobType, "Invalid job payload: runId and harnessKey are required", job.Attempt, stopwatch.Elapsed);
        }

        if (_registry.Find(payload.HarnessKey) is not { } workflow)
        {
            _logger.LogError("Durable run job {JobId}: run {RunId} names a workflow that is not registered", job.JobId, payload.RunId);
            return JobOutcome.Poisoned(job.JobId, JobType, "the run's workflow is not registered", job.Attempt, stopwatch.Elapsed);
        }

        var d = new Delivery(job, payload.RunId, workflow, DurableRunClaims.OwnerFor(job.JobId), stopwatch);
        return await DurableRunDelivery.ProcessAsync(
            new DurableRunDeliverySteps<DurableRunRow<DurableRunState>, DurableRunState>
            {
                Read = token => _store.ReadRunAsync(d.RunId, token),
                RefuseRow = run =>
                {
                    if (IsRunOf(run, payload.HarnessKey))
                    {
                        return null;
                    }

                    _logger.LogError("Durable run job {JobId}: row {RunId} is not a run of the job's workflow", job.JobId, d.RunId);
                    return JobOutcome.Poisoned(job.JobId, JobType, "the row is not a run of the job's workflow", job.Attempt, stopwatch.Elapsed);
                },
                IsTerminal = run => DurableRunClaims.IsTerminalStatus(run.Status),
                HasRowVersion = run => run.RowVersion is not null,
                IsClaimedByAnother = run => _store.IsClaimedByAnother(run, d.Owner),
                TryClaim = async (run, token) => (await _store.TryClaimAsync(run, d.Owner, token).ConfigureAwait(false)).State,
                Run = (_, token) => RunStepsAsync(d, token),
                Release = () => _store.ReleaseClaimAsync(d.RunId, d.Owner, CancellationToken.None),
                IsClaimLost = ex => ex is ClaimLostException,
                FaultCode = ex =>
                {
                    var code = ex is TryAgainException again ? again.Code : DurableRunCodes.ProcessingFailed;
                    _logger.LogError("Durable run {RunId}: the delivery failed ({ExceptionType}, {ReasonCode})", d.RunId, ex.GetType().Name, code);
                    return code;
                },
                Hold = async (code, token) =>
                    await HoldAsync(d, (await _store.ReadRunAsync(d.RunId, token).ConfigureAwait(false))?.CurrentStage ?? FirstStep(d), code, token)
                        .ConfigureAwait(false),
                Gone = () =>
                {
                    _logger.LogInformation("Durable run {RunId} no longer exists; nothing to do", d.RunId);
                    return Done(d);
                },
                AlreadyTerminal = run =>
                {
                    _logger.LogInformation("Durable run {RunId} is already terminal ({Status}); nothing to do", d.RunId, run.Status);
                    return Done(d);
                },
                Busy = reason =>
                {
                    _logger.LogWarning("Durable run job {JobId}: run {RunId} was not claimed ({Reason}); retried later", job.JobId, d.RunId, reason);
                    return job.IsFinalDelivery
                        ? JobOutcome.Poisoned(job.JobId, JobType, "another delivery is processing this run", job.Attempt, stopwatch.Elapsed)
                        : JobOutcome.Failure(job.JobId, JobType, "another delivery is processing this run", job.Attempt, stopwatch.Elapsed);
                },
                TryAgain = code => JobOutcome.Failure(job.JobId, JobType, code, job.Attempt, stopwatch.Elapsed),
                HoldNotWritten = writeFault =>
                {
                    _logger.LogError("Durable run {RunId}: the hold could not be recorded ({ExceptionType})", d.RunId, writeFault.GetType().Name);
                    return JobOutcome.Poisoned(job.JobId, JobType, DurableRunCodes.ProcessingFailed, job.Attempt, stopwatch.Elapsed);
                },
                ClaimedOnReread = () =>
                    _logger.LogInformation("Durable run {RunId}: written since it was read, with no live claim; claimed on the re-read", d.RunId),
                ReleaseFailed = ex =>
                    _logger.LogWarning("Durable run {RunId}: the claim could not be released ({ExceptionType}); it expires on its own", d.RunId, ex.GetType().Name),
            },
            job.IsFinalDelivery,
            ct).ConfigureAwait(false);
    }

    /// <summary>The row is a run of <paramref name="harnessKey"/> that this handler may write.</summary>
    private static bool IsRunOf(DurableRunRow<DurableRunState> run, string harnessKey) =>
        run.JobType == DurableRunStore.DurableRunJobType
        && run.Parent(DurableRunStore.RequestColumn) is null
        && run.HarnessKey == harnessKey
        && !run.State.IsUnreadable;

    private async Task<JobOutcome> RunStepsAsync(Delivery d, CancellationToken ct)
    {
        var definition = d.Workflow.Definition;
        RunArguments? arguments = null;
        string? argumentsHash = null;
        var lastResultChecked = false;
        while (true)
        {
            var run = await ReadAgainAsync(d, ct).ConfigureAwait(false);
            var state = run.State;
            var step = definition.Steps.FirstOrDefault(s => !state.IsCompleted(s.Name));
            var stage = step?.Name ?? definition.Steps[^1].Name;
            if (!state.IsSound)
            {
                return await HoldAsync(d, stage, DurableRunCodes.StateNotSound, ct).ConfigureAwait(false);
            }

            if (state.CancelRequestedOn is not null)
            {
                return await CancelAsync(d, stage, ct).ConfigureAwait(false);
            }

            if (step is null)
            {
                return lastResultChecked || await IsAllowedAsync(d, state, ct).ConfigureAwait(false)
                    ? await CompleteAsync(d, stage, ct).ConfigureAwait(false)
                    : await FailAsync(d, stage, DurableRunCodes.AccessRefused, ct).ConfigureAwait(false);
            }

            if (state.Awaiting is { Dispatched: true } awaiting && awaiting.Step == step.Name)
            {
                _logger.LogInformation("Durable run {RunId}: waiting for step {Step}", d.RunId, step.Name);
                await WriteAsync(d, stage, null, ct, release: true).ConfigureAwait(false);
                return Done(d);
            }

            if (!_options.CurrentValue.IsEnabled(definition.Key))
            {
                return await HoldAsync(d, stage, DurableRunCodes.WorkflowDisabled, ct).ConfigureAwait(false);
            }

            if (arguments is null)
            {
                (arguments, argumentsHash, var mismatch) = await ReadArgumentsAsync(d, state, ct).ConfigureAwait(false);
                if (arguments is null)
                {
                    return await HoldAsync(d, stage, mismatch!, ct).ConfigureAwait(false);
                }
            }

            if (!await IsAllowedAsync(d, state, ct).ConfigureAwait(false))
            {
                return await FailAsync(d, stage, DurableRunCodes.AccessRefused, ct).ConfigureAwait(false);
            }

            // The step is shown before it runs; one that waits is marked before it starts anything.
            var now = _time.GetUtcNow();
            state = await WriteAsync(d, stage, s =>
            {
                s.BindArguments(argumentsHash);
                if (step.Kind != DurableStepKind.Inline && !s.IsCompleted(step.Name))
                {
                    s.BeginExternalStep(step.Name, now);
                }
            }, ct, StartFields(run, now)).ConfigureAwait(false);
            if (state.CancelRequestedOn is not null || state.IsCompleted(step.Name))
            {
                continue; // written meanwhile: decided again on the stored state
            }

            var context = new DurableStepContext
            {
                RunId = d.RunId,
                Arguments = arguments,
                CompletedSteps = state.Results,
                Identity = new RunIdentity(state.StartedBy, null),
                CorrelationId = d.Job.CorrelationId,
                Attempt = state.AttemptOf(step.Name),
                IsFinalDelivery = d.Job.IsFinalDelivery,
            };
            var outcome = await WhileHeartbeatingAsync(d, token => d.Workflow.RunStepAsync(step, context, token), ct).ConfigureAwait(false);
            switch (outcome.Kind)
            {
                case DurableStepOutcomeKind.Completed:
                    if (outcome.Result is { } result && !DurableRunResultPointer.Accepts(d.RunId, step.Name, result, state.DocumentIds))
                    {
                        return await HoldAsync(d, stage, DurableRunCodes.ResultNotAccepted, ct).ConfigureAwait(false);
                    }

                    if (!await IsAllowedAsync(d, state, ct).ConfigureAwait(false))
                    {
                        return await FailAsync(d, stage, DurableRunCodes.AccessRefused, ct).ConfigureAwait(false);
                    }

                    // A cancel asked for while the step ran drops its result; the next read ends the run.
                    await WriteAsync(d, stage, s =>
                    {
                        if (s.CancelRequestedOn is null)
                        {
                            s.RecordResult(step.Name, outcome.Result);
                        }
                    }, ct).ConfigureAwait(false);
                    lastResultChecked = true;
                    break;

                case DurableStepOutcomeKind.Waiting when IsWaitOf(step, outcome) && IsExternalId(outcome.ExternalId, state):
                    await WriteAsync(
                        d, stage, s => s.MarkWaiting(step.Name, _time.GetUtcNow()), ct,
                        new Dictionary<string, object> { [DurableRunStore.RunEngineExecution] = outcome.ExternalId! }, release: true).ConfigureAwait(false);
                    _logger.LogInformation("Durable run {RunId}: step {Step} started; the run waits for its result", d.RunId, step.Name);
                    return Done(d);

                case DurableStepOutcomeKind.Held when IsCode(outcome.HoldCode, state):
                    return await HoldAsync(d, stage, outcome.HoldCode!, ct).ConfigureAwait(false);

                default:
                    return await HoldAsync(d, stage, DurableRunCodes.StepContract, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>A wait has the kind the step declares.</summary>
    private static bool IsWaitOf(DurableStepDefinition step, DurableStepOutcome outcome) => (step.Kind, outcome.WaitKind) is
        (DurableStepKind.ExternalJob, DurableWaitKind.ExternalJob) or (DurableStepKind.PersonDecision, DurableWaitKind.PersonDecision);

    /// <summary>A workflow's own hold code is a token the row can hold, without the id of one of the run's documents.</summary>
    private static bool IsCode(string? code, DurableRunState state) =>
        code is { Length: <= MaxCodeLength } && RunArgumentNames.IsWellFormed(code) && !state.MentionsDocument(code);

    /// <summary>What a wait's end is matched by is an id: short, without spaces, and not one of the run's documents.</summary>
    private static bool IsExternalId(string? externalId, DurableRunState state) =>
        externalId is { Length: > 0 and <= MaxExternalIdLength } && externalId.All(c => c is > ' ' and < (char)127) && !state.MentionsDocument(externalId);

    /// <summary>The run as it is stored now, still held by this delivery.</summary>
    private async Task<DurableRunRow<DurableRunState>> ReadAgainAsync(Delivery d, CancellationToken ct)
    {
        var run = await _store.ReadRunAsync(d.RunId, ct).ConfigureAwait(false);
        return run is not null && ((IDurableRunState)run.State).Claim?.Owner == d.Owner ? run : throw new ClaimLostException();
    }

    /// <summary>True when allowed, false when refused.</summary>
    /// <exception cref="TryAgainException">It could not be told.</exception>
    private async Task<bool> IsAllowedAsync(Delivery d, DurableRunState state, CancellationToken ct) =>
        await _access.CheckAsync(d.RunId, state.StartedBy, state.DocumentIds, ct).ConfigureAwait(false) switch
        {
            DurableRunAccess.Allowed => true,
            DurableRunAccess.Refused => false,
            _ => throw new TryAgainException(DurableRunCodes.AccessNotChecked),
        };

    /// <summary>
    /// The run's arguments from its run record, with their hash; or the code that holds the run, when the record is not this run's or its
    /// arguments are not the ones the run first ran with. A workflow that declares none needs no record.
    /// </summary>
    /// <exception cref="TryAgainException">There is no record, or its arguments cannot be read in full.</exception>
    private async Task<(RunArguments? Arguments, string? Hash, string? HoldCode)> ReadArgumentsAsync(
        Delivery d, DurableRunState state, CancellationToken ct)
    {
        var schema = d.Workflow.Definition.Arguments;
        if (schema.Arguments.Count == 0)
        {
            return state.ArgumentsHash is null ? (RunArguments.None, null, null) : (null, null, DurableRunCodes.ArgumentsChanged);
        }

        var record = _records is null ? null : await _records.ReadDurableRunStartAsync(d.RunId, ct).ConfigureAwait(false);
        if (record is null)
        {
            throw new TryAgainException(DurableRunCodes.ArgumentsNotReadable);
        }

        if (record.RunId != d.RunId || record.Kind != (int)PlaybookRunKind.Coded || record.StartedBy != state.StartedBy
            || record.TriggerSource != PlaybookRunRecordStore.ToTriggerSourceOption(PlaybookRunTriggerSource.Person))
        {
            return (null, null, DurableRunCodes.RecordMismatch);
        }

        if (RunInputContext.ReadInFull(record.InputContextJson) is not { } input)
        {
            throw new TryAgainException(DurableRunCodes.ArgumentsNotReadable);
        }

        if (!input.DocumentIds.SequenceEqual(state.DocumentIds))
        {
            return (null, null, DurableRunCodes.RecordMismatch);
        }

        if (DurableRunArguments.From(input, schema) is not { } arguments)
        {
            throw new TryAgainException(DurableRunCodes.ArgumentsNotReadable);
        }

        var hash = DurableRunArguments.HashOf(arguments);
        return state.ArgumentsHash is { } first && first != hash ? (null, null, DurableRunCodes.ArgumentsChanged) : (arguments, hash, null);
    }

    /// <summary>The first step's own columns: the run is in progress, since now.</summary>
    private static Dictionary<string, object>? StartFields(DurableRunRow<DurableRunState> run, DateTimeOffset now) =>
        run.Status == (int)ProcessingJobStatus.InProgress
            ? null
            : new Dictionary<string, object>
            {
                [DurableRunStore.RunStatus] = new OptionSetValue((int)ProcessingJobStatus.InProgress),
                [DurableRunStore.RunStarted] = now.UtcDateTime,
            };

    private async Task<JobOutcome> CompleteAsync(Delivery d, string stage, CancellationToken ct)
    {
        await EndAsync(d, stage, ProcessingJobStatus.Completed, PlaybookRunState.Completed, null, ct).ConfigureAwait(false);
        return Done(d);
    }

    private async Task<JobOutcome> CancelAsync(Delivery d, string stage, CancellationToken ct)
    {
        await EndAsync(d, stage, ProcessingJobStatus.Cancelled, PlaybookRunState.Cancelled, null, ct).ConfigureAwait(false);
        return Done(d);
    }

    private async Task<JobOutcome> FailAsync(Delivery d, string stage, string code, CancellationToken ct)
    {
        await EndAsync(d, stage, ProcessingJobStatus.Failed, PlaybookRunState.Failed, code, ct).ConfigureAwait(false);
        return JobOutcome.Poisoned(d.Job.JobId, JobType, code, d.Job.Attempt, d.Stopwatch.Elapsed);
    }

    /// <summary>The terminal write: the run's last, in the write that releases the claim. Its record follows.</summary>
    private async Task EndAsync(Delivery d, string stage, ProcessingJobStatus status, PlaybookRunState end, string? code, CancellationToken ct)
    {
        var endedAt = _time.GetUtcNow();
        var written = await WriteAsync(d, stage, s => s.EndWait(), ct, new Dictionary<string, object>
        {
            [DurableRunStore.RunStatus] = new OptionSetValue((int)status),
            [DurableRunStore.RunCompleted] = endedAt.UtcDateTime,
            [DurableRunStore.RunErrorCode] = code ?? (object)DBNull.Value,
            [DurableRunStore.RunErrorMessage] = code is null ? DBNull.Value : AttentionText(d.RunId, stage, code),
        }, release: true).ConfigureAwait(false);
        _logger.LogInformation("Durable run {RunId} ended {Status} at {Step} ({ReasonCode})", d.RunId, status, stage, code ?? "-");
        if (_recorder is not null)
        {
            await _recorder.RecordEndAsync(new DurableRunEnd
            {
                RunId = d.RunId,
                TriggerSource = PlaybookRunTriggerSource.Person,
                State = end,
                CompletedAt = endedAt,
                ErrorCode = code,
                StartedAt = endedAt, // used only for a record that does not exist, and none is made here
                Regarding = new PlaybookRunRegarding(RunOnBehalfOfResolver.DocumentEntity, written.DocumentIds[0]),
                SubjectDocumentIds = written.DocumentIds,
                OnlyWhenRecorded = true,
            }).ConfigureAwait(false);
        }
    }

    /// <summary>Holds the run for an administrator, in the write that releases the claim. The status stays as it is; the job is dead-lettered.</summary>
    private async Task<JobOutcome> HoldAsync(Delivery d, string stage, string code, CancellationToken ct)
    {
        await WriteAsync(d, stage, s => s.Hold(new DurableRunHold(stage, code, _time.GetUtcNow())), ct, new Dictionary<string, object>
        {
            [DurableRunStore.RunErrorCode] = code,
            [DurableRunStore.RunErrorMessage] = AttentionText(d.RunId, stage, code),
        }, release: true).ConfigureAwait(false);
        _logger.LogWarning("Durable run {RunId} held at {Step} ({ReasonCode})", d.RunId, stage, code);
        return JobOutcome.Poisoned(d.Job.JobId, JobType, code, d.Job.Attempt, d.Stopwatch.Elapsed);
    }

    /// <summary>The run's id, its step and the code; nothing else.</summary>
    private static string AttentionText(Guid runId, string stage, string code) => $"Workflow run {runId:D} stopped at {stage} ({code}).";

    /// <summary>One fenced write with the step shown.</summary>
    /// <exception cref="ClaimLostException">Another delivery holds the run now; nothing was written.</exception>
    private async Task<DurableRunState> WriteAsync(
        Delivery d, string stage, Action<DurableRunState>? mutate, CancellationToken ct, Dictionary<string, object>? fields = null, bool release = false)
    {
        fields ??= [];
        fields[DurableRunStore.RunCurrentStage] = stage;
        return (await _store.WriteFencedAsync(d.RunId, d.Owner, mutate, fields, release, ct).ConfigureAwait(false)).State ?? throw new ClaimLostException();
    }

    private Task<T> WhileHeartbeatingAsync<T>(Delivery d, Func<CancellationToken, Task<T>> work, CancellationToken ct) =>
        new DurableRunHeartbeat(_time).WhileHeartbeatingAsync(
            DurableRunClaims.MaxHeartbeat,
            stop => _store.RefreshClaimAsync(d.RunId, d.Owner, stop),
            work,
            new DurableRunHeartbeatCallbacks(
                ClaimLost: () => new ClaimLostException(),
                IsClaimLost: ex => ex is ClaimLostException,
                OnTakenOver: () => _logger.LogWarning("Durable run {RunId}: the claim was taken over during a step; the step is cancelled", d.RunId),
                OnBeatFailed: ex =>
                    _logger.LogWarning("Durable run {RunId}: a claim heartbeat failed ({ExceptionType}); retried at the next beat", d.RunId, ex.GetType().Name)),
            ct);

    private static string FirstStep(Delivery d) => d.Workflow.Definition.Steps[0].Name;

    private JobOutcome Done(Delivery d) => JobOutcome.Success(d.Job.JobId, JobType, d.Stopwatch.Elapsed);

    private static DurableRunJobPayload? ParsePayload(JsonDocument? payload)
    {
        try
        {
            return payload?.Deserialize<DurableRunJobPayload>(PayloadJson) is { } parsed && parsed.RunId != Guid.Empty && !string.IsNullOrWhiteSpace(parsed.HarnessKey)
                ? parsed
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record Delivery(JobContract Job, Guid RunId, IDurableWorkflow Workflow, string Owner, Stopwatch Stopwatch);

    /// <summary>Another delivery holds the run now: this one writes nothing more.</summary>
    private sealed class ClaimLostException() : Exception("Another delivery holds the run.");

    /// <summary>The delivery cannot go on now; <see cref="Code"/> is the hold's code when this is the final one.</summary>
    private sealed class TryAgainException(string code) : Exception("The run cannot go on now.")
    {
        public string Code { get; } = code;
    }
}
