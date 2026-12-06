namespace Spaarke.Scheduling;

/// <summary>
/// Per-run inputs supplied to <see cref="IScheduledJob.ExecuteAsync"/> by the
/// <c>ScheduledJobHost</c>. Carries the run identifier, distributed-trace correlation id,
/// trigger source, and arbitrary parameter bag (sourced from <c>sprk_backgroundjob.sprk_configjson</c>
/// or admin-trigger request body).
/// </summary>
/// <remarks>Per spec.md FR-2.1 (R3 Background-Job Infrastructure). NFR-08 requires
/// <see cref="CorrelationId"/> to flow through to downstream logs and events. <see cref="Attempt"/> is set by the
/// host for each retry of the same run (1 = the first call), so a job's heartbeat can carry it (ADR-036 A1 rule 5).
/// <see cref="MaxAttempts"/> is the host's attempt limit for this run, so a job can tell an attempt the host will retry
/// (<c>Attempt &lt; MaxAttempts</c>) from the final one without depending on the host's options (A1 rule 7).</remarks>
public record JobRunContext(
    Guid RunId,
    string CorrelationId,
    JobRunTrigger Trigger,
    IDictionary<string, object> Parameters,
    int Attempt = 1,
    int MaxAttempts = 1);
