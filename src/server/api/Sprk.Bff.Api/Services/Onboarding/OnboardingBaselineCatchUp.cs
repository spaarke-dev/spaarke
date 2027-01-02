using System.Diagnostics;
using System.Text.Json;
using Cronos;
using Spaarke.Dataverse.Onboarding;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Onboarding;

/// <summary>A skipped nightly run that is to be made up for, or the run that was started for it. Ids and times (UTC) only.</summary>
/// <param name="RunId">The baseline run whose call held the lease.</param>
/// <param name="BatchId">Its batch.</param>
/// <param name="SkippedOn">The start time that was skipped.</param>
/// <param name="Since">Since when this is tried: to start the run, or to read its result.</param>
/// <param name="StartedRunId">The run that was started; null while none is.</param>
public sealed record OnboardingBaselineCatchUpPayload(Guid RunId, Guid BatchId, DateTime SkippedOn, DateTime Since, Guid? StartedRunId);

/// <summary>
/// The nightly Signal evaluation beside a baseline pass (spaarke-data-onboarding-r1 task 045): when it starts next, whether a call of the pass
/// made one be skipped, and the run that makes up for it.
/// </summary>
/// <remarks>
/// <para><b>Skipped.</b> A start time of the job's schedule that lies within a call that held the lease. Schedule and switch are read from the
/// job's definition. In doubt a run is started: an extra one does no harm.</para>
/// <para><b>Making up.</b> <see cref="ScheduledJobHost.TriggerNowAsync"/>, as the admin route does. While the lease is taken a delayed message tries
/// again, and another reads the result of the run; each gives up after <see cref="Limit"/> with an error in the log. The history of runs is of
/// this process: a run that is not in it any more is logged as unknown.</para>
/// <para>§11: <i>Existing</i> - <see cref="ScheduledJobHost"/> skips a start whose lease is taken and does not repeat it. <i>Extension</i> - only the
/// holder of the lease knows that it was a pass; a job may not depend on the host (ADR-036). <i>Cost of doing nothing</i> - a pass over
/// midnight leaves the Signals of every record a day late.</para>
/// </remarks>
public sealed class OnboardingBaselineCatchUp : IJobHandler
{
    /// <summary>The job type of the delayed messages.</summary>
    public const string JobTypeName = "OnboardingBaselineCatchUp";

    /// <summary>How long a start, or a result, is tried for.</summary>
    internal static readonly TimeSpan Limit = TimeSpan.FromHours(12);

    /// <summary>The time between two tries.</summary>
    internal static readonly TimeSpan Delay = TimeSpan.FromMinutes(5);

    /// <summary>The scheduler asks for the lease a moment after the start time, so a call that began just after it counts too.</summary>
    internal static readonly TimeSpan StartSlack = TimeSpan.FromMinutes(1);

    /// <summary>How many runs of the history are read.</summary>
    private const int RunsRead = 50;

    private readonly IBackgroundJobStore _jobs;
    private readonly ScheduledJobHost _host;
    private readonly JobSubmissionService _queue;
    private readonly TimeProvider _time;
    private readonly ILogger<OnboardingBaselineCatchUp> _logger;

    public OnboardingBaselineCatchUp(
        IBackgroundJobStore jobs, ScheduledJobHost host, JobSubmissionService queue, TimeProvider time, ILogger<OnboardingBaselineCatchUp> logger)
    {
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public string JobType => JobTypeName;

    /// <summary>When the nightly run starts next, by its definition; null when it is switched off, or has no schedule that can be read.</summary>
    public async Task<DateTime?> NextStartAsync(CancellationToken ct) =>
        await DefinitionAsync(ct).ConfigureAwait(false) is { Enabled: true } nightly
            ? ScheduleOf(nightly)?.GetNextOccurrence(Now, TimeZoneInfo.Utc)
            : null;

    /// <summary>Starts a run when a start of the nightly was skipped for a call that has held the lease since <paramref name="heldSince"/>.</summary>
    /// <param name="caughtUpTo">The last skipped start that is made up for already.</param>
    /// <returns>The last skipped start that is made up for now.</returns>
    public async Task<DateTime?> LookAsync(Guid runId, Guid batchId, DateTime heldSince, DateTime? caughtUpTo, CancellationToken ct)
    {
        var nightly = await DefinitionAsync(ct).ConfigureAwait(false);
        var now = Now;
        var skipped = nightly is null ? [] : ScheduleOf(nightly)
            ?.GetOccurrences(heldSince.ToUniversalTime() - StartSlack, now, TimeZoneInfo.Utc, fromInclusive: true, toInclusive: true)
            .Where(start => caughtUpTo is null || start > caughtUpTo).ToList() ?? [];
        if (skipped.Count == 0)
        {
            return caughtUpTo;
        }

        await StartAsync(new OnboardingBaselineCatchUpPayload(runId, batchId, skipped[^1], now, StartedRunId: null), ct).ConfigureAwait(false);
        return skipped[^1];
    }

    /// <inheritdoc />
    public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var stopwatch = Stopwatch.StartNew();
        OnboardingBaselineCatchUpPayload? payload = null;
        try
        {
            payload = job.Payload?.Deserialize<OnboardingBaselineCatchUpPayload>();
        }
        catch (JsonException)
        {
            // Answered below, as a missing payload is.
        }

        if (payload is null || payload.RunId == Guid.Empty)
        {
            _logger.LogError("Catch-up job {JobId} has an unreadable payload; it is poisoned.", job.JobId);
            return JobOutcome.Poisoned(job.JobId, JobType, "Invalid catch-up payload", job.Attempt, stopwatch.Elapsed);
        }

        try
        {
            await (payload.StartedRunId is { } started ? ReadResultAsync(payload, started, ct) : StartAsync(payload, ct)).ConfigureAwait(false);
            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Baseline run {RunId} of batch {BatchId}: the nightly run skipped at {SkippedOn:O} could not be handled ({ExceptionType}, last delivery: {IsLast}).",
                payload.RunId, payload.BatchId, payload.SkippedOn, ex.GetType().Name, job.IsFinalDelivery);
            return JobOutcome.Failure(job.JobId, JobType, ex.GetType().Name, job.Attempt, stopwatch.Elapsed);
        }
    }

    private async Task StartAsync(OnboardingBaselineCatchUpPayload payload, CancellationToken ct)
    {
        if (await DefinitionAsync(ct).ConfigureAwait(false) is not { Enabled: true })
        {
            _logger.LogInformation("Baseline run {RunId} of batch {BatchId}: the nightly run is switched off; the start at {SkippedOn:O} is not made up for.",
                payload.RunId, payload.BatchId, payload.SkippedOn);
            return;
        }

        try
        {
            var started = await _host.TriggerNowAsync(SignalReevaluationJob.JobIdConstant, parameters: null, ct).ConfigureAwait(false);
            _logger.LogInformation(
                "Baseline run {RunId} of batch {BatchId}: the nightly run was skipped at {SkippedOn:O} while the pass held its lease; run {StartedRunId} makes up for it.",
                payload.RunId, payload.BatchId, payload.SkippedOn, started.RunId);
            await LaterAsync(payload with { StartedRunId = started.RunId, Since = Now }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ScheduledJobBusyException or ScheduledJobLeaseUnavailableException)
        {
            if (Now - payload.Since >= Limit)
            {
                _logger.LogError(ex,
                    "Baseline run {RunId} of batch {BatchId}: the nightly run skipped at {SkippedOn:O} could not be started in {Hours} hours; it is given up.",
                    payload.RunId, payload.BatchId, payload.SkippedOn, Limit.TotalHours);
                return;
            }

            await LaterAsync(payload, ct).ConfigureAwait(false);
        }
    }

    private async Task ReadResultAsync(OnboardingBaselineCatchUpPayload payload, Guid startedRunId, CancellationToken ct)
    {
        var runs = await _jobs.GetRecentRunsAsync(SignalReevaluationJob.JobIdConstant, RunsRead, ct).ConfigureAwait(false);
        switch (runs.FirstOrDefault(run => run.RunId == startedRunId)?.Status)
        {
            case "Succeeded":
                _logger.LogInformation("Baseline run {RunId} of batch {BatchId}: run {StartedRunId} made up for the nightly run.",
                    payload.RunId, payload.BatchId, startedRunId);
                break;
            case "InProgress" when Now - payload.Since < Limit:
                await LaterAsync(payload, ct).ConfigureAwait(false);
                break;
            case null:
                _logger.LogWarning("Baseline run {RunId} of batch {BatchId}: the result of run {StartedRunId}, which makes up for the nightly run, is not known any more.",
                    payload.RunId, payload.BatchId, startedRunId);
                break;
            case var status:
                _logger.LogError("Baseline run {RunId} of batch {BatchId}: run {StartedRunId}, which makes up for the nightly run, ended as {Status}.",
                    payload.RunId, payload.BatchId, startedRunId, status);
                break;
        }
    }

    private Task LaterAsync(OnboardingBaselineCatchUpPayload payload, CancellationToken ct) => _queue.ScheduleJobAsync(
        new JobContract
        {
            JobType = JobTypeName,
            SubjectId = payload.BatchId.ToString("D"),
            CorrelationId = payload.RunId.ToString("D"),
            IdempotencyKey = $"onboarding-baseline-catch-up-{payload.RunId:N}-{payload.SkippedOn:yyyyMMddHHmmss}",
            Payload = JsonSerializer.SerializeToDocument(payload),
        },
        _time.GetUtcNow() + Delay, ct);

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    private async Task<BackgroundJobDefinition?> DefinitionAsync(CancellationToken ct) =>
        (await _jobs.LoadJobsAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(job => string.Equals(job.JobId, SignalReevaluationJob.JobIdConstant, StringComparison.Ordinal));

    /// <summary>Read as the scheduler does (<c>ScheduledJobHost.ParseCron</c>, internal there): six fields have seconds, and times are UTC.</summary>
    private CronExpression? ScheduleOf(BackgroundJobDefinition job)
    {
        var fields = job.CronSchedule.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (CronExpression.TryParse(string.Join(' ', fields), fields.Length == 6 ? CronFormat.IncludeSeconds : CronFormat.Standard, out var schedule))
        {
            return schedule;
        }

        _logger.LogWarning("The schedule of {JobId} cannot be read, so the baseline pass does not know when it starts.", job.JobId);
        return null;
    }
}
