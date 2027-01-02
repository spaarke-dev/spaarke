using Microsoft.Extensions.Options;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;

namespace Sprk.Bff.Api.Services.SystemAlerts;

/// <summary>
/// Every 15 minutes, looks for problems that no run or request reports by itself (admin-monitoring-list-r1 FR-21): for each queue on
/// <see cref="DeadLetterQueueService.AllowedQueueNames"/>, raises <c>queues:failed</c> with the number of failed messages, or resolves it
/// when there are none. The communication queue has <c>communications:held</c> instead, with the number of held e-mails (FR-22),
/// and one <c>communications:held-email</c> row for each of them, the list in the app (FR-27).
/// It also asks whether the daily renewal check is late, <c>rules:renewal-check-not-finished</c> (FR-24).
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

    /// <summary>The most rows of held e-mails one run opens or changes. The next run goes on.</summary>
    internal const int MaxHeldEmailRowsPerRun = 100;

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
        "Raises a system alert for each queue with failed messages or held e-mails, for a daily renewal check that is late, and for fired Azure alerts where set, and closes it "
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

        // A source of its own, after the alert that rings: when the rows of the list cannot be read, that alert is still right.
        if (queues.CommunicationQueueName is not null)
        {
            checks = checks.Append(("held-email-list", ct => CheckHeldEmailListAsync(queues, ct)));
        }

        // The answer is asked for inside the check, so that a fault of it is a fault of this source only.
        checks = checks.Append(("renewal-check", ct => CheckRenewalCheckAsync(services, ct)));

        return string.IsNullOrWhiteSpace(azureResourceGroupId)
            ? checks
            : checks.Append(("azure-alerts", ct => CheckAzureAlertsAsync(
                services.GetRequiredService<AzureAlertReader>(), azureResourceGroupId, ct)));
    }

    /// <summary>
    /// The daily renewal check. Late raises, not late resolves, and while that is not known yet the row stays as it is. While it does not raise findings, nothing else would close its row about unassigned
    /// ones, so that is done here. The row that a person closes (<see cref="SystemAlertCode.RulesRenewalCheckLook"/>) is never touched.
    /// </summary>
    private async Task CheckRenewalCheckAsync(IServiceProvider services, CancellationToken ct)
    {
        var check = await services.GetRequiredService<RenewalCheckLateness>().AskAsync(ct).ConfigureAwait(false); // throws when it is not known

        if (check.IsLate is { } late)
        {
            await (late
                ? _alerts.RaiseAsync(SystemAlertCode.RulesRenewalCheckNotFinished, ct: ct)
                : _alerts.ResolveAsync(SystemAlertCode.RulesRenewalCheckNotFinished, ct: ct)).ConfigureAwait(false);
        }

        if (!check.RaisesFindings)
        {
            await _alerts.ResolveAsync(SystemAlertCode.RulesRenewalFindingsUnassigned, ct: ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// One row per alert code, however many alerts or resources. A code with a fired alert is raised with the number fired, a code whose
    /// alerts are all resolved is closed, and a code Azure returns no alert of is left as it is.
    /// </summary>
    private async Task CheckAzureAlertsAsync(AzureAlertReader azure, string resourceGroupId, CancellationToken ct)
    {
        var alerts = await azure.ReadAsync(resourceGroupId, ct).ConfigureAwait(false); // throws unless the whole answer was read

        // Without the right to read them Azure can also answer with an empty list, which no alert row would show.
        _logger.LogInformation(
            "System alert sweep: Azure returned {Returned} alerts, {Fired} of them fired", alerts.Count, alerts.Count(alert => alert.Fired));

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

    /// <summary>
    /// Makes the rows of the list equal to the queue: opens a row for an e-mail without an open one, writes a row that says something else than
    /// the queue, and closes a row whose e-mail is no longer held. A row that is right is not written.
    /// </summary>
    /// <remarks>
    /// Rows are matched by row id only, so a column that has changed never decides which row it is. They are read before the queue: an e-mail that had an open row
    /// and is not in the queue afterwards is really gone, while a row that another server opens in between is not among those read here.
    /// </remarks>
    private async Task CheckHeldEmailListAsync(DeadLetterQueueService queues, CancellationToken ct)
    {
        var rows = await _alerts.ReadOpenHeldEmailRowsAsync(ct).ConfigureAwait(false);
        var (emails, wholeQueue) = await queues.ReadHeldEmailsAsync(ct).ConfigureAwait(false);

        var held = new HashSet<Guid>();
        var written = 0;
        foreach (var email in emails)
        {
            var message = HeldEmail.From(email.First, _time.GetUtcNow());
            var reason = SystemAlertReason.HeldEmail(message.ReasonCode);
            var subject = AlertSubject.HeldEmail(email.MailboxMessageId, message.SequenceNumber, reason);
            var correlationId = $"message:{message.SequenceNumber}" + (message.CommunicationId is { } id ? $"|communication:{id:D}" : "");
            var rowId = SystemAlertProblem.For(SystemAlertCode.CommunicationsHeldEmail, subject)!.RowId;
            held.Add(rowId);

            var isRight = rows.TryGetValue(rowId, out var row)
                && row.Subject is not null
                && (row.ReasonCode, row.CorrelationId, row.Affected) == (reason.Code, correlationId, email.Count);
            if (!isRight && written < MaxHeldEmailRowsPerRun)
            {
                ct.ThrowIfCancellationRequested();
                written++;
                await _alerts.RaiseAsync(
                    SystemAlertCode.CommunicationsHeldEmail, subject, email.Count, reason, correlationId, firstSeen: message.EnqueuedOn, ct: ct)
                    .ConfigureAwait(false);
            }
        }

        if (!wholeQueue)
        {
            return;
        }

        foreach (var (rowId, row) in rows)
        {
            if (row.Subject is not null && !held.Contains(rowId))
            {
                ct.ThrowIfCancellationRequested();
                await _alerts.ResolveAsync(SystemAlertCode.CommunicationsHeldEmail, row.Subject, ct).ConfigureAwait(false);
            }
        }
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
