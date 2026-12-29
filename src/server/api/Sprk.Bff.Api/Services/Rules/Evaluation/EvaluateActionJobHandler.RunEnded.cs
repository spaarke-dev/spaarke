using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.SystemAlerts;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// The end of a run that is not tried again (admin-monitoring-list-r1 task 024, FR-24): one line in the log with the exact code, and one alert in the
/// list of system alerts. For <c>rules.evaluate</c> only; <c>rules.recalculate</c> and <c>rules.reminder</c> have handlers of their own.
/// </summary>
public sealed partial class EvaluateActionJobHandler
{
    /// <summary>The Action no longer exists. The job ends; there is nothing for an administrator to do, so it raises no alert.</summary>
    internal const string ActionNotFoundCode = "rules.action.not_found";

    /// <summary>The time the alert may take in all: the queue message stays locked until the handler returns.</summary>
    internal static readonly TimeSpan AlertTimeLimit = TimeSpan.FromSeconds(20);

    /// <inheritdoc />
    public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
    {
        var outcome = await ProcessDeliveryAsync(job, ct).ConfigureAwait(false);
        if (outcome.Status == JobStatus.Poisoned || (outcome.Status == JobStatus.Failed && job.IsFinalDelivery))
        {
            // Every outcome of this handler carries its code as the error message. The code goes to the log as it is; an alert shows it only
            // when it is on the closed list, so nothing else can reach a row.
            var code = outcome.ErrorMessage;
            _logger.LogError(RulesEvaluationEvents.RunFailed,
                "[RULES-EVAL] run {RunId} (job {JobId}) failed ({Code}); no retry will be made.", RunIdOf(job), job.JobId, code);
            if (code != ActionNotFoundCode)
                await RaiseRunFailedAsync(code, ct).ConfigureAwait(false);
        }

        return outcome;
    }

    /// <summary>The run a job is about. Null for a payload that names none: one that cannot be read, or whose pass key belongs to another caller.</summary>
    private static Guid? RunIdOf(JobContract job) =>
        TryReadPayload(job, out var payload, out var passKey, out _) && !IsReservedPassKey(passKey)
            ? RunRecorder.RunIdFor(payload.ActionEventId, payload.RightId, passKey)
            : null;

    /// <summary>
    /// Raises the alert: a listed code (<see cref="SystemAlertReason"/>) has a row of its own, every other code shares one row. The row holds no id, name
    /// or message. Never throws, also not for a cancellation: the outcome of the run is decided already.
    /// </summary>
    private async Task RaiseRunFailedAsync(string? code, CancellationToken ct)
    {
        try
        {
            using var limit = new CancellationTokenSource(AlertTimeLimit, _time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, ct);
            var alerts = _services.GetRequiredService<SystemAlertService>();
            var listed = AlertSubject.Reason(code);
            await alerts.RaiseAsync(
                listed is null ? SystemAlertCode.RulesRunStoppedOther : SystemAlertCode.RulesRunFailed,
                listed, reason: SystemAlertReason.Find(code), ct: stop.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[RULES-EVAL] the system alert of a failed run was not raised ({ExceptionType}).", ex.GetType().Name);
        }
    }
}
