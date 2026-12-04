using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;

namespace Sprk.Bff.Api.Services.Signals;

/// <summary>
/// The answer of <c>POST</c> and <c>GET /api/v1/signals/worklist/refresh</c>: where the on-demand check for new work items stands.
/// </summary>
/// <param name="State"><c>idle</c> (nothing asked for, or the last ask is past its window), <c>running</c> (a full re-evaluation is in
/// progress: poll), <c>completed</c> or <c>failed</c> (the run that answered the last ask finished).</param>
/// <param name="Started">POST only: this call started the run. False when a run was already in progress or the cooldown holds.</param>
/// <param name="RunId">The run this call started, when it started one.</param>
/// <param name="RequestedOn">When the last on-demand check was asked for.</param>
/// <param name="LastEvaluatedOn">When a full re-evaluation (nightly or on demand) last succeeded; null when none is recorded.</param>
/// <param name="NextRefreshAvailableOn">The earliest time a new check would start a run; null when one would start now.</param>
public sealed record WorklistRefreshStatus(
    string State,
    bool Started,
    Guid? RunId,
    DateTimeOffset? RequestedOn,
    DateTimeOffset? LastEvaluatedOn,
    DateTimeOffset? NextRefreshAvailableOn);

/// <summary>
/// The on-demand "check for new work items" (Console Worklist refresh): the cooldown and the run state over the distributed cache.
/// </summary>
/// <remarks>
/// <para><b>What runs.</b> Not a second evaluator: the route starts the ONE nightly job (<see cref="SignalReevaluationJob"/>) through
/// <c>ScheduledJobHost.TriggerNowAsync</c>, the admin trigger's path. The run takes the job's lease (ADR-036 A1 rule 1), so it never
/// overlaps the 02:30 UTC tick or an admin run, and it writes as the evaluator identity, never as the caller (D-13).</para>
/// <para><b>Why the distributed cache.</b> The run history store is in memory per instance, so a poll that lands on another instance
/// would not find the run. The job already keeps its last success in this cache (<see cref="SignalReevaluationJob.LastSuccessCacheKey"/>);
/// it now also keeps its last finished run (<see cref="LastRunCacheKey"/>), and the route keeps the last ask (<see cref="RequestCacheKey"/>).
/// One BFF serves one Dataverse environment, so these keys are per tenant.</para>
/// <para><b>Cooldown: <see cref="Cooldown"/> (5 minutes).</b> A run re-evaluates every enabled policy for the whole tenant as the
/// evaluator identity, the identity the event triggers and the nightly pass also use; one full run every 5 minutes at most keeps an
/// eager Console (every user clicking) to 12 runs an hour, well inside Dataverse service protection for one identity, while a user who
/// just changed something sees it within minutes. The single-subject event triggers (task 032) already close most items within seconds;
/// this check is for new items the nightly pass would otherwise raise tomorrow. A run that finished (success or failure) or an ask in
/// the last 5 minutes holds it.</para>
/// </remarks>
internal static class WorklistRefresh
{
    /// <summary>The job the check starts.</summary>
    internal const string JobId = SignalReevaluationJob.JobIdConstant;

    /// <summary>The last on-demand ask (<see cref="RefreshRequest"/>, JSON).</summary>
    internal const string RequestCacheKey = "sprk:ontology:evaluator:refresh-request";

    /// <summary>The last finished full run, any trigger (<see cref="LastRun"/>, JSON). Written by <see cref="SignalReevaluationJob"/>.</summary>
    internal const string LastRunCacheKey = "sprk:ontology:evaluator:last-run";

    /// <summary>The refusal reason when the job will not run on this host (slot guard or disabled).</summary>
    internal const string UnavailableReasonCode = "ontology.signal.refresh_unavailable";

    /// <summary>The refusal reason when the run state cannot be read or written.</summary>
    internal const string StateUnavailableReasonCode = "ontology.signal.refresh_state_unavailable";

    internal static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(5);

    /// <summary>An ask with no finished run after it is "running" for this long, then idle again (a lost run must not block forever).</summary>
    internal static readonly TimeSpan RunningWindow = TimeSpan.FromMinutes(30);

    /// <summary>
    /// An ask that joined a run already in progress (its lease was held) is answered by a run that finished up to this long before it:
    /// the run that held the lease may have written its finish just before the ask was recorded.
    /// </summary>
    internal static readonly TimeSpan JoinGrace = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The lock one POST holds while it re-reads the state, starts (or joins) the run and stores its ask, so two clicks that read the
    /// same state cannot both start a run (an atomic set-if-absent over <c>IScheduledJobLease</c>, Redis across instances). Not the job's
    /// own lease: that one is held for the whole run and only keeps runs from overlapping.
    /// </summary>
    internal const string AdmissionLockId = "signal-reevaluation:worklist-refresh-admission";

    /// <summary>How long the admission lock lives if its holder never releases it (a crash between acquire and release).</summary>
    internal static readonly TimeSpan AdmissionLockDuration = TimeSpan.FromSeconds(30);

    /// <summary>How long the last ask is kept. Losing it only shows the state as idle.</summary>
    private static readonly TimeSpan RequestLifetime = TimeSpan.FromDays(1);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal const string Idle = "idle";
    internal const string Running = "running";
    internal const string Completed = "completed";
    internal const string Failed = "failed";

    /// <summary>One ask. <paramref name="CompletesAfter"/>: a run that finished at or after it answers the ask.</summary>
    internal sealed record RefreshRequest(DateTimeOffset RequestedOn, DateTimeOffset CompletesAfter, Guid? RunId);

    /// <summary>One finished full run attempt. <paramref name="Retrying"/>: this attempt failed but the host will retry the run, so it is
    /// not the run's final outcome (the retry's finish overwrites it).</summary>
    internal sealed record LastRun(DateTimeOffset FinishedOn, bool Success, bool Retrying = false);

    /// <summary>What the cache holds.</summary>
    internal sealed record Snapshot(RefreshRequest? Request, LastRun? LastRun, DateTimeOffset? LastSuccess);

    /// <summary>Reads the three keys. A store fault throws (the caller refuses: without the state the cooldown cannot hold).</summary>
    internal static async Task<Snapshot> ReadAsync(IDistributedCache cache, CancellationToken ct)
    {
        var request = Deserialize<RefreshRequest>(await cache.GetStringAsync(RequestCacheKey, ct).ConfigureAwait(false));
        var lastRun = Deserialize<LastRun>(await cache.GetStringAsync(LastRunCacheKey, ct).ConfigureAwait(false));
        var rawSuccess = await cache.GetStringAsync(SignalReevaluationJob.LastSuccessCacheKey, ct).ConfigureAwait(false);
        DateTimeOffset? lastSuccess = DateTimeOffset.TryParse(rawSuccess, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;
        return new Snapshot(request, lastRun, lastSuccess);
    }

    /// <summary>Where the check stands at <paramref name="now"/>.</summary>
    internal static WorklistRefreshStatus Describe(Snapshot snapshot, DateTimeOffset now, bool started = false, Guid? runId = null)
    {
        var request = snapshot.Request;
        string state;
        if (request is null)
        {
            state = Idle;
        }
        else if (snapshot.LastRun is { } run && run.FinishedOn >= request.CompletesAfter)
        {
            // A failed attempt the host will retry is not the outcome: the run is still going (the retry's finish overwrites it). A retry
            // that never lands (host restart) ends with the ask's window, like any lost run.
            state = run.Retrying
                ? (now - request.RequestedOn < RunningWindow ? Running : Idle)
                : run.Success ? Completed : Failed;
        }
        else
        {
            state = now - request.RequestedOn < RunningWindow ? Running : Idle;
        }

        // The cooldown runs from the later of the last ask and the last finished run (a failed run counts: it still cost a full pass).
        DateTimeOffset? last = Max(request?.RequestedOn, snapshot.LastRun?.FinishedOn);
        DateTimeOffset? next = last is { } l && l + Cooldown > now ? l + Cooldown : null;

        return new WorklistRefreshStatus(
            State: state,
            Started: started,
            RunId: runId ?? (state == Running ? request?.RunId : null),
            RequestedOn: request?.RequestedOn,
            LastEvaluatedOn: snapshot.LastSuccess,
            NextRefreshAvailableOn: next);
    }

    /// <summary>Stores the ask. A store fault throws.</summary>
    internal static Task WriteRequestAsync(IDistributedCache cache, RefreshRequest request, CancellationToken ct) =>
        cache.SetStringAsync(
            RequestCacheKey,
            JsonSerializer.Serialize(request, Json),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = RequestLifetime },
            ct);

    /// <summary>Stores a finished full run (the job's call). A store fault throws.</summary>
    internal static Task WriteLastRunAsync(IDistributedCache cache, LastRun run, CancellationToken ct) =>
        cache.SetStringAsync(LastRunCacheKey, JsonSerializer.Serialize(run, Json), ct);

    private static T? Deserialize<T>(string? raw) where T : class
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(raw, Json);
        }
        catch (JsonException)
        {
            // An unreadable entry is no entry: the state reads idle and the next ask overwrites it.
            return null;
        }
    }

    private static DateTimeOffset? Max(DateTimeOffset? a, DateTimeOffset? b) =>
        a is null ? b : b is null ? a : (a > b ? a : b);
}
