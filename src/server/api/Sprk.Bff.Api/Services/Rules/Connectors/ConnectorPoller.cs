using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Connectors;

/// <summary>
/// spaarke-rules-engine-r1 task 502 (FR-30; design 9.3): one run of an office connector over its watched rights: one request at a time, a
/// cursor per right, the 429 rule, and every new event through <see cref="CandidateIntake.SubmitAsync"/> (the only way a signal enters).
/// Task 503 (TSDR) reuses it with its own fetch and mapping.
/// </summary>
/// <remarks>
/// <para><b>Cursor.</b> An event's key is recorded only when the intake took it (created, merged or unchanged). An unavailable store ends the
/// run and leaves the right's cursor as it was. An unmapped or refused event is not recorded, so it is offered again; a later content release
/// that maps the code picks it up.</para>
/// <para><b>429.</b> One retry per run, after the wait the office names (never less than <see cref="ConnectorLimits.MinRetryDelay"/>); a second 429, or a
/// wait longer than <see cref="ConnectorLimits.MaxInlineRetryWait"/>, ends the run and the next run waits it out.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the sweeps page Dataverse rows and write through the engine
/// writer; <c>OfficeNoticeProcessor</c> handles one email. (2) Extension: neither polls an outside feed with a cursor and a back-off.
/// (3) Cost of doing nothing: 502 and 503 each write this loop, and their cursor and 429 rules drift.</para>
/// </remarks>
internal sealed class ConnectorPoller
{
    internal const string RequestLimitCode = "connector.request_limit";
    internal const string WaitingCode = "connector.waiting";
    internal const string RateLimitedCode = "connector.rate_limited";
    internal const string StoreUnavailableCode = "connector.store_unavailable";
    internal const string CursorUnavailableCode = "connector.cursor_unavailable";
    internal const string TooManyFailuresCode = "connector.too_many_failures";

    private readonly ConnectorCursorStore _cursors;
    private readonly CandidateIntake _intake;
    private readonly TimeProvider _time;
    private readonly ILogger<ConnectorPoller> _logger;

    public ConnectorPoller(ConnectorCursorStore cursors, CandidateIntake intake, TimeProvider time, ILogger<ConnectorPoller> logger)
    {
        _cursors = cursors ?? throw new ArgumentNullException(nameof(cursors));
        _intake = intake ?? throw new ArgumentNullException(nameof(intake));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Runs one poll.</summary>
    /// <param name="connectorId">The connector's stable id (cursor keys and source references carry it).</param>
    /// <param name="assets">The watched rights.</param>
    /// <param name="prepare">Run once, just before the first request (fetching the key, for example): a stop code, or null to go on.</param>
    /// <param name="fetch">One request for one right. It must serialise itself per key.</param>
    /// <param name="map">The office's mapping of an event to a candidate signal; null when the signal map cannot place it.</param>
    /// <param name="limits">The run's limits.</param>
    /// <param name="ct">Cancellation.</param>
    internal async Task<ConnectorPollSummary> RunAsync(
        string connectorId,
        IReadOnlyList<WatchedAsset> assets,
        Func<CancellationToken, Task<string?>> prepare,
        Func<WatchedAsset, CancellationToken, Task<ConnectorFetch>> fetch,
        Func<WatchedAsset, OfficeEvent, CandidateSource, CandidateSignal?> map,
        ConnectorLimits limits,
        CancellationToken ct)
    {
        var summary = new ConnectorPollSummary { Watched = assets.Count };
        if (assets.Count == 0)
            return summary;

        ConnectorRunState state;
        try
        {
            state = await _cursors.ReadRunStateAsync(connectorId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return CursorFault(summary, ex);
        }

        if (state.NotBefore is { } notBefore && _time.GetUtcNow() < notBefore)
        {
            summary.StopCode = WaitingCode;
            return summary;
        }

        if (await prepare(ct).ConfigureAwait(false) is { } stop)
        {
            summary.StopCode = stop;
            return summary;
        }

        var ordered = assets.OrderBy(a => a.RightId).ToList();
        if (state.ResumeAfter is { } after)
        {
            var start = ordered.FindIndex(a => a.RightId.CompareTo(after) > 0);
            if (start > 0)
                ordered = [.. ordered.Skip(start), .. ordered.Take(start)];
        }

        var lastDone = state.ResumeAfter;
        DateTimeOffset? waitUntil = null;
        var retried = false;
        var consecutiveFailures = 0;

        foreach (var asset in ordered)
        {
            ct.ThrowIfCancellationRequested();
            if (summary.Requests >= limits.MaxRequestsPerRun)
            {
                summary.StopCode = RequestLimitCode;
                break;
            }

            ConnectorCursor? stored;
            try
            {
                stored = await _cursors.ReadAsync(connectorId, asset.RightId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                CursorFault(summary, ex);
                break;
            }

            var answer = await fetch(asset, ct).ConfigureAwait(false);
            summary.Requests++;

            if (answer.State == ConnectorFetchState.RateLimited)
            {
                var wait = RetryWait(answer, limits);
                if (!retried && summary.Requests < limits.MaxRequestsPerRun && wait <= limits.MaxInlineRetryWait)
                {
                    retried = true;
                    _logger.LogInformation("[RULES-CONNECTOR] {Connector}: rate limited; one retry after {Seconds} s.", connectorId, (int)wait.TotalSeconds);
                    await Task.Delay(wait, _time, ct).ConfigureAwait(false);
                    answer = await fetch(asset, ct).ConfigureAwait(false);
                    summary.Requests++;
                }

                if (answer.State == ConnectorFetchState.RateLimited)
                {
                    summary.StopCode = RateLimitedCode;
                    waitUntil = _time.GetUtcNow() + RetryWait(answer, limits);
                    break;
                }
            }

            if (answer.State == ConnectorFetchState.KeyRefused)
            {
                summary.StopCode = answer.Code;
                break;
            }

            if (answer.State == ConnectorFetchState.NoRecord)
            {
                summary.NoRecord++;
                consecutiveFailures = 0;
                lastDone = asset.RightId;
                continue;
            }

            if (answer.State != ConnectorFetchState.Ok)
            {
                summary.Failed++;
                _logger.LogWarning("[RULES-CONNECTOR] {Connector}: right {RightId} not read ({Code}).", connectorId, asset.RightId, answer.Code);
                lastDone = asset.RightId;
                if (++consecutiveFailures >= limits.MaxConsecutiveFailures)
                {
                    summary.StopCode = TooManyFailuresCode;
                    break;
                }

                continue;
            }

            consecutiveFailures = 0;
            if (answer.Malformed > 0)
            {
                summary.Malformed += answer.Malformed;
                _logger.LogWarning("[RULES-CONNECTOR] {Connector}: right {RightId}: {Count} item(s) skipped, a required field is missing or unreadable.",
                    connectorId, asset.RightId, answer.Malformed);
            }

            if (!await TakeAsync(connectorId, asset, stored, answer.Events, map, limits, summary, ct).ConfigureAwait(false))
                break;

            summary.Polled++;
            lastDone = asset.RightId;
        }

        try
        {
            await _cursors.WriteRunStateAsync(
                connectorId, new ConnectorRunState(summary.StopCode is null ? null : lastDone, waitUntil), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            CursorFault(summary, ex);
        }

        return summary;
    }

    /// <summary>The wait after a 429: what the office asked for, never less than the connector's least wait.</summary>
    private static TimeSpan RetryWait(ConnectorFetch answer, ConnectorLimits limits) =>
        answer.RetryAfter is { } asked && asked > limits.MinRetryDelay ? asked : limits.MinRetryDelay;

    /// <summary>Submits a right's new events and moves its cursor. False ends the run; the cursor is then as it was.</summary>
    private async Task<bool> TakeAsync(
        string connectorId,
        WatchedAsset asset,
        ConnectorCursor? stored,
        IReadOnlyList<OfficeEvent> events,
        Func<WatchedAsset, OfficeEvent, CandidateSource, CandidateSignal?> map,
        ConnectorLimits limits,
        ConnectorPollSummary summary,
        CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);
        var since = stored?.Since ?? today.AddDays(-limits.InitialLookbackDays);
        var seen = new HashSet<string>(stored?.Seen ?? [], StringComparer.Ordinal);
        var changed = stored is null;

        foreach (var officeEvent in events.OrderBy(e => e.Date).ThenBy(e => e.Code, StringComparer.Ordinal))
        {
            summary.Events++;
            if (officeEvent.Date < since)
            {
                summary.BeforeWindow++;
                continue;
            }

            var key = FormattableString.Invariant($"{officeEvent.Code}|{officeEvent.Date:yyyyMMdd}");
            if (seen.Contains(key))
                continue;

            var source = new CandidateSource(CandidateChannel.OfficeFeed, $"{connectorId}:{asset.RightId:N}:{key}", today);
            if (map(asset, officeEvent, source) is not { } signal)
            {
                summary.AddUnmapped(officeEvent.Code);
                continue;
            }

            var result = await _intake.SubmitAsync(signal, ct).ConfigureAwait(false);
            switch (result.State)
            {
                case IntakeState.Created:
                    summary.Created++;
                    break;
                case IntakeState.Merged:
                    summary.Merged++;
                    break;
                case IntakeState.Unchanged:
                    summary.Unchanged++;
                    break;
                case IntakeState.Refused:
                    summary.Refused++;
                    _logger.LogWarning("[RULES-CONNECTOR] {Connector}: right {RightId}: an event was refused ({Code}).", connectorId, asset.RightId, result.Code);
                    continue;
                default:
                    summary.StopCode = StoreUnavailableCode;
                    return false;
            }

            seen.Add(key);
            changed = true;
        }

        if (!changed)
            return true;

        try
        {
            await _cursors.WriteAsync(connectorId, asset.RightId, new ConnectorCursor(since, [.. seen.Order(StringComparer.Ordinal)]), ct)
                .ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            CursorFault(summary, ex);
            return false;
        }
    }

    private ConnectorPollSummary CursorFault(ConnectorPollSummary summary, Exception ex)
    {
        _logger.LogWarning("[RULES-CONNECTOR] the cursor store faulted ({ExceptionType}).", ex.GetType().Name);
        summary.StopCode = CursorUnavailableCode;
        return summary;
    }
}
