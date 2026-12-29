using Microsoft.Extensions.Options;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.SystemAlerts;

/// <summary>
/// Every 15 minutes, looks for problems that no run or request reports by itself (admin-monitoring-list-r1 FR-21): for each queue on
/// <see cref="DeadLetterQueueService.AllowedQueueNames"/>, raises <c>queues:failed</c> with the number of failed messages, or resolves it
/// when there are none. The communication queue has <c>communications:held</c> instead, with the number of held e-mails (FR-22).
/// Where <c>SystemAlerts:AzureResourceGroupId</c> is set, it also shows the fired Azure alerts of that resource group (FR-26).
/// </summary>
/// <remarks>
/// <para><b>Checks.</b> A run is a list of checks, one per source (<see cref="Checks"/>). Each reads its source and raises or resolves its
/// own row. A check that cannot read throws: its row is left as it is, the other checks still run, and the run is not successful, so the
/// job's own <c>jobs:failed</c> alert shows it.</para>
/// <para><b>Alerts off</b> (<c>SystemAlerts:Enabled</c> false): nothing is read, because nothing could be written. The run is successful and
/// still logs its heartbeat.</para>
/// <para><b>ADR-036 A1.</b> Registered through <c>AddScheduledJob</c> in <c>SystemAlertsModule</c>; one heartbeat per attempt; safe to run
/// twice, because a repeat counts on the same row. It depends on nothing from the scheduler's store, host or registry.</para>
/// </remarks>
public sealed class SystemAlertSweepJob : IScheduledJob
{
    public const string JobIdConstant = "system-alert-sweep";

    /// <summary>Every 15 minutes.</summary>
    internal const string DefaultCronSchedule = "*/15 * * * *";

    /// <summary>The per-attempt heartbeat.</summary>
    public static readonly EventId Heartbeat = new(9397, "SystemAlertSweepHeartbeat");

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly SystemAlertService _alerts;
    private readonly IOptionsMonitor<SystemAlertOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<SystemAlertSweepJob> _logger;

    public SystemAlertSweepJob(
        IServiceScopeFactory scopeFactory,
        SystemAlertService alerts,
        IOptionsMonitor<SystemAlertOptions> options,
        TimeProvider time,
        ILogger<SystemAlertSweepJob> logger)
    {
        _scopeFactory = scopeFactory;
        _alerts = alerts;
        _options = options;
        _time = time;
        _logger = logger;
    }

    public string JobId => JobIdConstant;

    public string DisplayName => "System Alert Sweep";

    public string Description =>
        "Raises a system alert for each queue with failed messages or held e-mails, and for fired Azure alerts where set, and closes it "
        + "when the cause is gone.";

    public async Task<JobRunResult> ExecuteAsync(JobRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var started = _time.GetTimestamp();
        var options = _options.CurrentValue;
        var enabled = options.Enabled;
        var (read, unread) = (0, 0);
        try
        {
            if (enabled)
            {
                using var scope = _scopeFactory.CreateScope();
                foreach (var (source, check) in Checks(scope.ServiceProvider, options.AzureResourceGroupId))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        await check(cancellationToken).ConfigureAwait(false);
                        read++;
                    }
                    catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                    {
                        unread++;
                        _logger.LogWarning(ex, "System alert sweep: {Source} could not be read; its alert is left as it is", source);
                    }
                }
            }
        }
        finally
        {
            _logger.LogInformation(
                Heartbeat,
                "System alert sweep attempt {Attempt}: run={RunId} enabled={Enabled} read={Read} unread={Unread} correlationId={CorrelationId}",
                context.Attempt, context.RunId, enabled, read, unread, context.CorrelationId);
        }

        return new JobRunResult(
            unread == 0,
            unread == 0 ? null : $"{unread} of {read + unread} sources could not be read.",
            read,
            _time.GetElapsedTime(started));
    }

    /// <summary>The checks of one run: the source's name for the log, and the check. A new source is one more entry.</summary>
    private IEnumerable<(string Source, Func<CancellationToken, Task> Check)> Checks(IServiceProvider services, string? azureResourceGroupId)
    {
        var queues = services.GetRequiredService<DeadLetterQueueService>();
        var checks = queues.AllowedQueueNames.Select(
            queue => (queue, (Func<CancellationToken, Task>)(ct => queue == queues.CommunicationQueueName
                ? CheckHeldEmailsAsync(queues, ct)
                : CheckQueueAsync(queues, queue, ct))));

        return string.IsNullOrWhiteSpace(azureResourceGroupId)
            ? checks
            : checks.Append(("azure-alerts", ct => CheckAzureAlertsAsync(
                services.GetRequiredService<AzureAlertReader>(), azureResourceGroupId, ct)));
    }

    /// <summary>
    /// One row per alert code, however many alerts or resources. A code with a fired alert is raised with the number fired, a code whose
    /// alerts are all resolved is closed, and a code Azure returns no alert of is left as it is.
    /// </summary>
    private async Task CheckAzureAlertsAsync(AzureAlertReader azure, string resourceGroupId, CancellationToken ct)
    {
        var alerts = await azure.ReadAsync(resourceGroupId, ct).ConfigureAwait(false); // throws unless the whole answer was read

        foreach (var kind in alerts.GroupBy(alert => alert.Code))
        {
            var fired = kind.Where(alert => alert.Fired).ToList();
            if (fired.Count == 0)
            {
                await _alerts.ResolveAsync(kind.Key, ct: ct).ConfigureAwait(false);
                continue;
            }

            // The row says only that Azure reported an alert; which rule it was is in the log.
            if (kind.Key == SystemAlertCode.AzureOther)
            {
                foreach (var rule in fired.Select(alert => alert.RuleName).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    _logger.LogInformation("System alert sweep: fired Azure alert of a rule without an alert code: {RuleName}", rule);
                }
            }

            await _alerts.RaiseAsync(
                kind.Key, affected: fired.Count, correlationId: fired.MaxBy(alert => alert.StartedAt)!.AlertId, ct: ct).ConfigureAwait(false);
        }
    }

    private async Task CheckHeldEmailsAsync(DeadLetterQueueService queues, CancellationToken ct)
    {
        var held = await queues.CountHeldEmailsAsync(ct).ConfigureAwait(false); // throws when "none" is not certain

        await (held == 0
            ? _alerts.ResolveAsync(SystemAlertCode.CommunicationsHeld, ct: ct)
            : _alerts.RaiseAsync(SystemAlertCode.CommunicationsHeld, affected: held, ct: ct)).ConfigureAwait(false);
    }

    private async Task CheckQueueAsync(DeadLetterQueueService queues, string queue, CancellationToken ct)
    {
        var failed = (int)(await queues.GetSummaryAsync(ct, queue).ConfigureAwait(false)).MessageCount; // at most 100
        var subject = AlertSubject.Queue(queue, queues.AllowedQueueNames);

        // No correlation id: there is no run or log entry of the failure to lead to, and a repeat then changes the counter and time only.
        await (failed == 0
            ? _alerts.ResolveAsync(SystemAlertCode.QueuesFailed, subject, ct)
            : _alerts.RaiseAsync(SystemAlertCode.QueuesFailed, subject, affected: failed, ct: ct)).ConfigureAwait(false);
    }
}
