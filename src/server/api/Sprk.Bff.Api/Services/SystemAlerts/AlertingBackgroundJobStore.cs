using System.Collections.Concurrent;
using Spaarke.Scheduling;

namespace Sprk.Bff.Api.Services.SystemAlerts;

/// <summary>
/// The job store of the scheduler with one addition (admin-monitoring-list-r1 FR-08 to FR-10): after a completed run is recorded, a failed
/// one raises <c>jobs:failed:{jobId}</c> and a successful one resolves it. The scheduler records the runs of every job here, so a job needs
/// no code for this, also one that is added later.
/// </summary>
/// <remarks>
/// <para><b>The run comes first.</b> The inner store is called before anything else, and its result and its exceptions are passed on
/// unchanged. When it throws, the run is not recorded and no alert is written.</para>
/// <para><b>Waiting for the alert.</b> <see cref="ScheduledJobHost"/> records the completion after it has released the job, on a task it
/// tracks. So the next run of the job does not wait for the alert, and a host that stops gives the alert the time it gives a running job
/// (<see cref="ScheduledJobHostOptions.ShutdownDrainTimeout"/>), no more. <see cref="SystemAlertService"/> limits the time of each call and
/// never throws.</para>
/// <para><b>The order.</b> For the same reason two runs of one job can complete close together. Their alert work is done one after the
/// other, and the work of a run is left out when that of a later run is done already, so the row ends with the outcome of the later run.
/// This holds on one server. Between servers the next run corrects the row.</para>
/// <para><b>The memory.</b> The completion names the run only, so the job is remembered from the start of the run. A run that never
/// completes would stay, so at most <see cref="MaxRunsRemembered"/> are kept and the oldest goes first.</para>
/// </remarks>
public sealed class AlertingBackgroundJobStore : IBackgroundJobStore
{
    /// <summary>Far more than the runs that can be in progress on one server at the same time.</summary>
    internal const int MaxRunsRemembered = 1000;

    private readonly IBackgroundJobStore _inner;
    private readonly SystemAlertService _alerts;
    private readonly ILogger<AlertingBackgroundJobStore> _logger;
    private readonly ConcurrentDictionary<Guid, StartedRun> _started = new();
    private readonly ConcurrentDictionary<string, JobAlerts> _jobs = new(StringComparer.Ordinal);
    private long _starts;

    public AlertingBackgroundJobStore(IBackgroundJobStore inner, SystemAlertService alerts, ILogger<AlertingBackgroundJobStore> logger)
    {
        _inner = inner;
        _alerts = alerts;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<Guid> RecordRunStartAsync(
        string jobId, JobRunTrigger trigger, string correlationId, DateTimeOffset? scheduledFireUtc, CancellationToken cancellationToken)
    {
        var runId = await _inner.RecordRunStartAsync(jobId, trigger, correlationId, scheduledFireUtc, cancellationToken).ConfigureAwait(false);

        _started[runId] = new StartedRun(jobId, correlationId, Interlocked.Increment(ref _starts));
        while (_started.Count > MaxRunsRemembered)
        {
            _started.TryRemove(_started.MinBy(run => run.Value.Order).Key, out _);
        }

        return runId;
    }

    /// <inheritdoc />
    public async Task RecordRunCompleteAsync(Guid runId, JobRunResult result, CancellationToken cancellationToken)
    {
        var known = _started.TryRemove(runId, out var run);

        await _inner.RecordRunCompleteAsync(runId, result, cancellationToken).ConfigureAwait(false);

        // The job did not run here, or was stopped: neither says whether it works.
        if (result.Skipped || result.Cancelled)
        {
            return;
        }

        if (!known)
        {
            _logger.LogWarning("Run {RunId} completed without a known start: no system alert raised or resolved", runId);
            return;
        }

        // One entry per job, so this does not grow.
        var alerts = _jobs.GetOrAdd(run!.JobId, static _ => new JobAlerts());
        await alerts.Turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (run.Order > alerts.LatestDone)
            {
                alerts.LatestDone = run.Order;
                await UpdateAlertAsync(run, runId, result.Success, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            alerts.Turn.Release();
        }
    }

    private async Task UpdateAlertAsync(StartedRun run, Guid runId, bool succeeded, CancellationToken ct)
    {
        AlertSubject? job;
        try
        {
            var definitions = await _inner.LoadJobsAsync(ct).ConfigureAwait(false);
            job = AlertSubject.Job(definitions.FirstOrDefault(definition => string.Equals(definition.JobId, run.JobId, StringComparison.Ordinal)));
        }
        catch (Exception ex)
        {
            // The run is recorded already: a fault here must not look like one of the recording.
            _logger.LogWarning(
                "Run {RunId} of job {JobId}: no system alert raised or resolved, the job definitions could not be read, fault {FaultType}",
                runId, run.JobId, ex.GetType().Name);
            return;
        }

        if (succeeded)
        {
            await _alerts.ResolveAsync(SystemAlertCode.JobsFailed, job, ct).ConfigureAwait(false);
        }
        else
        {
            await _alerts.RaiseAsync(
                SystemAlertCode.JobsFailed, job, reason: SystemAlertReason.RunFailed, correlationId: run.CorrelationId, ct: ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<BackgroundJobDefinition>> LoadJobsAsync(CancellationToken cancellationToken) =>
        _inner.LoadJobsAsync(cancellationToken);

    /// <inheritdoc />
    public Task<bool> HasRunForScheduledTimeAsync(string jobId, DateTimeOffset scheduledFireUtc, CancellationToken cancellationToken) =>
        _inner.HasRunForScheduledTimeAsync(jobId, scheduledFireUtc, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<BackgroundJobRunRecord>> GetRecentRunsAsync(string jobId, int limit, CancellationToken cancellationToken) =>
        _inner.GetRecentRunsAsync(jobId, limit, cancellationToken);

    /// <inheritdoc />
    public Task<bool> SetEnabledAsync(string jobId, bool enabled, CancellationToken cancellationToken) =>
        _inner.SetEnabledAsync(jobId, enabled, cancellationToken);

    private sealed record StartedRun(string JobId, string CorrelationId, long Order);

    /// <summary>The alert work of one job. <see cref="LatestDone"/> is read and written only by the holder of <see cref="Turn"/>.</summary>
    private sealed class JobAlerts
    {
        public SemaphoreSlim Turn { get; } = new(1, 1);

        public long LatestDone { get; set; }
    }
}
