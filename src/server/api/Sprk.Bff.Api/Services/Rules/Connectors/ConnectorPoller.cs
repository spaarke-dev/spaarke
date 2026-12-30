using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Connectors;

/// <summary>
/// spaarke-rules-engine-r1 task 502 (FR-30; design 9.3): one run of an office connector over its watched rights: one request at a time, a
/// cursor per right, the 429 rule, and every new event through <see cref="CandidateIntake.SubmitAsync"/> (the only way a signal enters).
/// Task 503 (TSDR) reuses it with its own fetch and mapping.
/// </summary>
/// <remarks>
/// <para><b>Cursor.</b> An event's key is recorded only when the intake took it (created, merged or unchanged). A right the store could not
/// take keeps its cursor as it was. The cursor and the source reference belong to the right and the number asked about
/// (<see cref="WatchedAsset.FeedKey"/>), so a corrected number starts its own window. An unmapped or refused event is not recorded, so it is
/// offered again; a later content release that maps the code picks it up.</para>
/// <para><b>An event that joins a decided candidate</b> (<see cref="DecidedForEarlierNumber"/>) is recorded only once somebody was told
/// (<see cref="CandidateNotifier.TellEventJoinedAsync"/>), or, where nobody can be, a docketing administrator's list says so. Until then it is offered again with
/// every poll. The intake then answers "unchanged", because the event has joined already, so an unchanged one is looked at too: it is told when it joined on the
/// day of the decision or later (<see cref="JoinedSinceTheDecision"/>). The right's other events and its cursor go on.</para>
/// <para><b>One right does not stop the rest.</b> A right that cannot be read, mapped or stored is counted and the run goes on;
/// <see cref="ConnectorLimits.MaxConsecutiveFailures"/> of them in a row end it. A right with nothing to submit neither adds to nor clears
/// the "not stored" count, and while the store has refused and never taken anything, no right's first window is fixed.</para>
/// <para><b>Progress.</b> The resume point (the last right tried) is saved after every right, so a run that is cancelled or lost goes on
/// where it got to. A run also ends at <see cref="ConnectorLimits.MaxRunTime"/>, ahead of the scheduler's own limit.</para>
/// <para><b>Unmapped codes.</b> Each office code the signal map does not place is kept in one list per connector
/// (<see cref="ConnectorCursorStore.ReadUnmappedAsync"/>), each event counted once, until the code maps.</para>
/// <para><b>429.</b> One retry per run, after the wait the office names (never less than <see cref="ConnectorLimits.MinRetryDelay"/>); a second 429, or a
/// wait longer than <see cref="ConnectorLimits.MaxInlineRetryWait"/>, ends the run and the next run waits it out, at most
/// <see cref="MaxStoredWait"/>.</para>
/// <para><b>An answer is written only when the row's Access Permission can be told.</b> The question is asked after the office answered and before anything of the
/// answer is kept, logged or counted, unless the answer brings nothing new. When it cannot be told, the right is counted as waiting
/// (<see cref="ConnectorPollSummary.Waiting"/>), its cursor stays as it was and the next run asks the office again. The same holds for an answer the store could
/// not take: its codes are not listed as unmapped and its items are not counted.</para>
/// <para><b>Rights whose answer could not be written</b> are kept in one list per connector with the day it first happened
/// (<see cref="ConnectorCursorStore.ReadUnwrittenAsync"/>). An entry goes when an answer was written or the right is no longer watched under that number. The first
/// window of a right on the list starts where it would have started on that day, so an event does not get too old while it waits; the entry stays until that window
/// is written.</para>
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
    internal const string TimeLimitCode = "connector.time_limit";
    internal const string AllNoRecordCode = "connector.all_no_record";

    /// <summary>A run of at least this many requests, every one answered "no record", did not succeed: the office's API may have changed.</summary>
    internal const int AllNoRecordMinimum = 5;

    /// <summary>The most codes a connector's unmapped list holds.</summary>
    internal const int MaxUnmappedListed = 200;

    /// <summary>The longest wait kept for the next run, whatever the office asks for.</summary>
    internal static readonly TimeSpan MaxStoredWait = TimeSpan.FromHours(24);

    /// <summary>A wait longer than this is logged as a warning.</summary>
    private static readonly TimeSpan LongWait = TimeSpan.FromHours(1);

    private static readonly TimeSpan CancelledSaveTimeout = TimeSpan.FromSeconds(5);

    private readonly ConnectorCursorStore _cursors;
    private readonly CandidateIntake _intake;
    private readonly CandidateNotifier _notifier;
    private readonly TimeProvider _time;
    private readonly ILogger<ConnectorPoller> _logger;

    public ConnectorPoller(ConnectorCursorStore cursors, CandidateIntake intake, CandidateNotifier notifier, TimeProvider time, ILogger<ConnectorPoller> logger)
    {
        _notifier = notifier ?? throw new ArgumentNullException(nameof(notifier));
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
    /// <param name="permissionCanBeTold">Whether the Access Permission of a new candidate of the right can be told now.</param>
    /// <param name="map">The office's mapping of an event to a candidate signal; null when the signal map cannot place it.</param>
    /// <param name="limits">The run's limits.</param>
    /// <param name="ct">Cancellation.</param>
    internal async Task<ConnectorPollSummary> RunAsync(
        string connectorId,
        IReadOnlyList<WatchedAsset> assets,
        Func<CancellationToken, Task<string?>> prepare,
        Func<WatchedAsset, CancellationToken, Task<ConnectorFetch>> fetch,
        Func<WatchedAsset, CancellationToken, Task<bool>> permissionCanBeTold,
        Func<WatchedAsset, OfficeEvent, CandidateSource, CandidateSignal?> map,
        ConnectorLimits limits,
        CancellationToken ct)
    {
        var summary = new ConnectorPollSummary { Watched = assets.Count };
        var started = _time.GetTimestamp();
        List<ConnectorUnwritten> unwritten;
        ConnectorRunState state;
        try
        {
            unwritten = await ReadUnwrittenOfWatchedAsync(connectorId, assets, ct).ConfigureAwait(false);
            if (assets.Count == 0)
                return summary;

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

        var run = new Progress(connectorId, limits, started, summary, unwritten) { ResumeAfter = state.ResumeAfter };
        try
        {
            await PollAsync(run, ordered, fetch, permissionCanBeTold, map, ct).ConfigureAwait(false);
            await WriteFirstWindowsAsync(run, ct).ConfigureAwait(false);
            await SaveRunStateAsync(run, summary.StopCode is null ? null : run.ResumeAfter, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await SaveAfterCancellationAsync(run).ConfigureAwait(false);
            throw;
        }

        Judge(summary);
        return summary;
    }

    /// <summary>What one run carries from right to right.</summary>
    private sealed class Progress(string connectorId, ConnectorLimits limits, long started, ConnectorPollSummary summary, List<ConnectorUnwritten> unwritten)
    {
        public string ConnectorId { get; } = connectorId;

        public ConnectorLimits Limits { get; } = limits;

        public long Started { get; } = started;

        public ConnectorPollSummary Summary { get; } = summary;

        /// <summary>The rights whose answer could not be written, as stored.</summary>
        public List<ConnectorUnwritten> Unwritten { get; } = unwritten;

        /// <summary>The last right tried.</summary>
        public Guid? ResumeAfter { get; set; }

        public DateTimeOffset? NotBefore { get; set; }

        public bool Retried { get; set; }

        /// <summary>Rights in a row that could not be read or mapped.</summary>
        public int Failures { get; set; }

        /// <summary>Rights that could not be stored since the store last took an event.</summary>
        public int Unstored { get; set; }

        public bool StoreTook { get; set; }

        /// <summary>First windows of rights with nothing taken, held until it is known that the store is not simply absent.</summary>
        public List<(WatchedAsset Asset, ConnectorCursor Cursor)> FirstWindows { get; } = [];

        /// <summary>The codes met unplaced in this run, with the kind of right: they stay on the list.</summary>
        public HashSet<(string Code, string Scope)> Unplaced { get; } = [];

        public bool UnmappedListFull { get; set; }

        public bool UnwrittenListFull { get; set; }
    }

    private enum Taken
    {
        Done,
        NotStored,
        CursorFault,
    }

    private async Task PollAsync(
        Progress run,
        IReadOnlyList<WatchedAsset> ordered,
        Func<WatchedAsset, CancellationToken, Task<ConnectorFetch>> fetch,
        Func<WatchedAsset, CancellationToken, Task<bool>> permissionCanBeTold,
        Func<WatchedAsset, OfficeEvent, CandidateSource, CandidateSignal?> map,
        CancellationToken ct)
    {
        var (connectorId, limits, summary) = (run.ConnectorId, run.Limits, run.Summary);
        foreach (var asset in ordered)
        {
            ct.ThrowIfCancellationRequested();
            if (summary.Requests >= limits.MaxRequestsPerRun)
            {
                summary.StopCode = RequestLimitCode;
                return;
            }

            if (_time.GetElapsedTime(run.Started) >= limits.MaxRunTime)
            {
                summary.StopCode = TimeLimitCode;
                return;
            }

            ConnectorCursor? stored;
            try
            {
                stored = await _cursors.ReadAsync(connectorId, asset, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                CursorFault(summary, ex);
                return;
            }

            ConnectorFetch answer;
            try
            {
                summary.Requests++;
                answer = await fetch(asset, ct).ConfigureAwait(false);

                if (answer.State == ConnectorFetchState.RateLimited)
                {
                    var wait = RetryWait(answer, limits);
                    if (!run.Retried && summary.Requests < limits.MaxRequestsPerRun && wait <= limits.MaxInlineRetryWait
                        && _time.GetElapsedTime(run.Started) + wait < limits.MaxRunTime)
                    {
                        run.Retried = true;
                        run.NotBefore = _time.GetUtcNow() + wait; // kept if the run is cancelled during the wait
                        _logger.LogInformation("[RULES-CONNECTOR] {Connector}: rate limited; one retry after {Seconds} s.", connectorId, (int)wait.TotalSeconds);
                        await Task.Delay(wait, _time, ct).ConfigureAwait(false);
                        run.NotBefore = null;
                        summary.Requests++;
                        answer = await fetch(asset, ct).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // The type only: a message can quote the number.
                _logger.LogWarning("[RULES-CONNECTOR] {Connector}: right {RightId} not read ({ExceptionType}).", connectorId, asset.RightId, ex.GetType().Name);
                if (!await FailedAsync(run, asset.RightId, ct).ConfigureAwait(false))
                    return;
                continue;
            }

            if (answer.State == ConnectorFetchState.RateLimited)
            {
                if (answer.RetryAfter is { } asked && asked > LongWait)
                    _logger.LogWarning("[RULES-CONNECTOR] {Connector}: the office asked for a wait of {Minutes} min.", connectorId, (long)asked.TotalMinutes);
                summary.StopCode = RateLimitedCode;
                run.NotBefore = _time.GetUtcNow() + RetryWait(answer, limits);
                return;
            }

            if (answer.State == ConnectorFetchState.KeyRefused)
            {
                summary.StopCode = answer.Code;
                return;
            }

            if (answer.State == ConnectorFetchState.NoRecord)
            {
                summary.NoRecord++;
                run.Failures = 0;
                if (!await TriedAsync(run, asset.RightId, ct).ConfigureAwait(false))
                    return;
                continue;
            }

            if (answer.State != ConnectorFetchState.Ok)
            {
                _logger.LogWarning("[RULES-CONNECTOR] {Connector}: right {RightId} not read ({Code}).", connectorId, asset.RightId, answer.Code);
                if (!await FailedAsync(run, asset.RightId, ct).ConfigureAwait(false))
                    return;
                continue;
            }

            if (BringsSomething(stored, answer))
            {
                bool canBeTold;
                try
                {
                    canBeTold = await permissionCanBeTold(asset, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    _logger.LogWarning("[RULES-CONNECTOR] {Connector}: right {RightId}: its filing could not be read ({ExceptionType}).",
                        connectorId, asset.RightId, ex.GetType().Name);
                    if (!await NotWrittenAsync(run, asset, ct).ConfigureAwait(false)
                        || !await FailedAsync(run, asset.RightId, ct).ConfigureAwait(false))
                        return;
                    continue;
                }

                if (!canBeTold)
                {
                    summary.Waiting++;
                    run.Failures = 0;
                    if (!await NotWrittenAsync(run, asset, ct).ConfigureAwait(false)
                        || !await TriedAsync(run, asset.RightId, ct).ConfigureAwait(false))
                        return;
                    continue;
                }
            }

            Taken taken;
            try
            {
                taken = await TakeAsync(run, asset, stored, answer.Events, map, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning("[RULES-CONNECTOR] {Connector}: right {RightId} not mapped ({ExceptionType}).", connectorId, asset.RightId, ex.GetType().Name);
                if (!await NotWrittenAsync(run, asset, ct).ConfigureAwait(false)
                    || !await FailedAsync(run, asset.RightId, ct).ConfigureAwait(false))
                    return;
                continue;
            }

            if (taken == Taken.CursorFault)
                return;

            run.Failures = 0;
            if (taken == Taken.NotStored)
            {
                summary.NotStored++;
                if (!await NotWrittenAsync(run, asset, ct).ConfigureAwait(false))
                    return;
                if (++run.Unstored >= limits.MaxConsecutiveFailures)
                {
                    run.ResumeAfter = asset.RightId;
                    summary.StopCode = StoreUnavailableCode;
                    return;
                }
            }
            else
            {
                summary.Polled++;
                if (answer.Malformed > 0)
                {
                    summary.Malformed += answer.Malformed;
                    _logger.LogWarning("[RULES-CONNECTOR] {Connector}: right {RightId}: {Count} item(s) skipped, a required field is missing or unreadable.",
                        connectorId, asset.RightId, answer.Malformed);
                }

                // A first window that is held is not written yet: the right leaves the list with it (WriteFirstWindowsAsync).
                if (!run.FirstWindows.Exists(w => w.Asset.RightId == asset.RightId) && !await WrittenAsync(run, asset.RightId, ct).ConfigureAwait(false))
                    return;
            }

            if (!await TriedAsync(run, asset.RightId, ct).ConfigureAwait(false))
                return;
        }
    }

    /// <summary>
    /// Whether the answer holds anything to keep or count: an item that cannot be read, an event of the window the intake has not taken, or, while the right has no
    /// cursor, any event. An empty answer for a right with no cursor holds nothing; its first window is written without a question.
    /// </summary>
    private static bool BringsSomething(ConnectorCursor? stored, ConnectorFetch answer) =>
        answer.Malformed > 0
        || (stored is null
            ? answer.Events.Count > 0
            : answer.Events.Any(e => e.Date >= stored.Since && !stored.Seen.Contains(e.Key, StringComparer.Ordinal)));

    /// <summary>The start of the right's window: its cursor's, else the lookback from today, or from the day its answer first could not be written.</summary>
    private DateOnly WindowStart(Progress run, WatchedAsset asset, ConnectorCursor? stored) =>
        stored?.Since
        ?? (run.Unwritten.Find(e => e.RightId == asset.RightId)?.Since ?? Today).AddDays(-run.Limits.InitialLookbackDays);

    private DateOnly Today => DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);

    /// <summary>The connector's list of answers that could not be written, without the rights no longer watched under that number. A cache fault is thrown.</summary>
    private async Task<List<ConnectorUnwritten>> ReadUnwrittenOfWatchedAsync(string connectorId, IReadOnlyList<WatchedAsset> assets, CancellationToken ct)
    {
        var stored = await _cursors.ReadUnwrittenAsync(connectorId, ct).ConfigureAwait(false);
        var watched = assets.Select(a => (a.RightId, a.NumberHash)).ToHashSet();
        var kept = stored.Where(e => watched.Contains((e.RightId, e.NumberHash))).ToList();
        if (kept.Count != stored.Count)
            await _cursors.WriteUnwrittenAsync(connectorId, kept, ct).ConfigureAwait(false);
        return kept;
    }

    /// <summary>Lists a right whose answer could not be written, from the first day on. False ends the run.</summary>
    private async Task<bool> NotWrittenAsync(Progress run, WatchedAsset asset, CancellationToken ct)
    {
        if (run.Unwritten.Exists(e => e.RightId == asset.RightId))
            return true;
        if (run.Unwritten.Count >= ConnectorCursorStore.MaxUnwrittenListed)
        {
            if (!run.UnwrittenListFull)
                _logger.LogWarning("[RULES-CONNECTOR] {Connector}: the list of answers that could not be written is full ({Limit}); further rights are not listed.",
                    run.ConnectorId, ConnectorCursorStore.MaxUnwrittenListed);
            run.UnwrittenListFull = true;
            return true;
        }

        run.Unwritten.Add(new ConnectorUnwritten(asset.RightId, asset.NumberHash, Today));
        return await SaveUnwrittenAsync(run, ct).ConfigureAwait(false);
    }

    /// <summary>Takes a right whose answer was written off the list. False ends the run.</summary>
    private async Task<bool> WrittenAsync(Progress run, Guid rightId, CancellationToken ct) =>
        run.Unwritten.RemoveAll(e => e.RightId == rightId) == 0 || await SaveUnwrittenAsync(run, ct).ConfigureAwait(false);

    private async Task<bool> SaveUnwrittenAsync(Progress run, CancellationToken ct)
    {
        try
        {
            await _cursors.WriteUnwrittenAsync(run.ConnectorId, run.Unwritten, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            CursorFault(run.Summary, ex);
            return false;
        }
    }

    /// <summary>Counts a right that could not be read or mapped. False ends the run.</summary>
    private async Task<bool> FailedAsync(Progress run, Guid rightId, CancellationToken ct)
    {
        run.Summary.Failed++;
        if (++run.Failures >= run.Limits.MaxConsecutiveFailures)
        {
            run.ResumeAfter = rightId;
            run.Summary.StopCode = TooManyFailuresCode;
            return false;
        }

        return await TriedAsync(run, rightId, ct).ConfigureAwait(false);
    }

    /// <summary>Saves the resume point past a right. False ends the run.</summary>
    private Task<bool> TriedAsync(Progress run, Guid rightId, CancellationToken ct)
    {
        run.ResumeAfter = rightId;
        return SaveRunStateAsync(run, rightId, ct);
    }

    private async Task<bool> SaveRunStateAsync(Progress run, Guid? resumeAfter, CancellationToken ct)
    {
        try
        {
            await _cursors.WriteRunStateAsync(run.ConnectorId, new ConnectorRunState(resumeAfter, run.NotBefore), ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            CursorFault(run.Summary, ex);
            return false;
        }
    }

    /// <summary>The run's own token is cancelled, so the progress is saved under a short one of its own.</summary>
    private async Task SaveAfterCancellationAsync(Progress run)
    {
        using var bounded = new CancellationTokenSource(CancelledSaveTimeout);
        try
        {
            await SaveRunStateAsync(run, run.ResumeAfter, bounded.Token).ConfigureAwait(false);
            await WriteFirstWindowsAsync(run, bounded.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("[RULES-CONNECTOR] {Connector}: progress not saved in time after a cancellation.", run.ConnectorId);
        }
    }

    private async Task WriteFirstWindowsAsync(Progress run, CancellationToken ct)
    {
        // A store that took nothing and refused something may not be there at all: no window is fixed against it.
        if (run.Summary.NotStored > 0 && !run.StoreTook)
            return;

        try
        {
            var wasListed = false;
            foreach (var (asset, cursor) in run.FirstWindows)
            {
                await _cursors.WriteAsync(run.ConnectorId, asset, cursor, ct).ConfigureAwait(false);
                wasListed |= run.Unwritten.RemoveAll(e => e.RightId == asset.RightId) > 0;
            }

            if (wasListed)
                await _cursors.WriteUnwrittenAsync(run.ConnectorId, run.Unwritten, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            CursorFault(run.Summary, ex);
        }
    }

    /// <summary>A run that went as far as it meant to can still not have succeeded.</summary>
    private static void Judge(ConnectorPollSummary summary)
    {
        if (summary.StopCode is not (null or RequestLimitCode or TimeLimitCode))
            return;
        if (summary.NotStored > 0)
            summary.StopCode = StoreUnavailableCode;
        else if (summary.Requests >= AllNoRecordMinimum && summary.NoRecord == summary.Requests)
            summary.StopCode = AllNoRecordCode;
    }

    /// <summary>The wait after a 429: what the office asked for, never less than the connector's least wait nor more than the longest kept.</summary>
    private static TimeSpan RetryWait(ConnectorFetch answer, ConnectorLimits limits)
    {
        var wait = answer.RetryAfter is { } asked && asked > limits.MinRetryDelay ? asked : limits.MinRetryDelay;
        return wait > MaxStoredWait ? MaxStoredWait : wait;
    }

    /// <summary>Submits a right's new events and moves its cursor. Unless it is done, the cursor is as it was.</summary>
    private async Task<Taken> TakeAsync(
        Progress run,
        WatchedAsset asset,
        ConnectorCursor? stored,
        IReadOnlyList<OfficeEvent> events,
        Func<WatchedAsset, OfficeEvent, CandidateSource, CandidateSignal?> map,
        CancellationToken ct)
    {
        var (connectorId, summary) = (run.ConnectorId, run.Summary);
        var today = Today;
        var since = WindowStart(run, asset, stored);
        var seen = new HashSet<string>(stored?.Seen ?? [], StringComparer.Ordinal);
        var took = false;
        var unplaced = new List<(string Code, string Key)>();
        var placed = new HashSet<string>(StringComparer.Ordinal);

        foreach (var officeEvent in events.Where(e => e.Date >= since).OrderBy(e => e.Date).ThenBy(e => e.Code, StringComparer.Ordinal))
        {
            var key = officeEvent.Key;
            if (seen.Contains(key))
                continue;

            var source = new CandidateSource(CandidateChannel.OfficeFeed, $"{connectorId}:{asset.FeedKey}:{key}", today);
            if (map(asset, officeEvent, source) is not { } signal)
            {
                unplaced.Add((officeEvent.Code, key));
                continue;
            }

            placed.Add(officeEvent.Code);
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
                    return Taken.NotStored; // the whole answer is offered again, so nothing more of it is kept or counted
            }

            run.StoreTook = true;
            run.Unstored = 0;
            if (DecidedForEarlierNumber(connectorId, asset, signal, result.Candidate)
                && !await ReportJoinedAsync(connectorId, summary, source, result, ct).ConfigureAwait(false))
            {
                continue; // it stays unseen: the next poll tells
            }

            seen.Add(key);
            took = true;
        }

        summary.Events += events.Count;
        summary.BeforeWindow += events.Count(e => e.Date < since);
        foreach (var (code, _) in unplaced)
            summary.AddUnmapped(code);

        try
        {
            await RecordUnmappedAsync(run, asset, unplaced, placed, today, ct).ConfigureAwait(false);
            if (stored is not null && !took)
                return Taken.Done;

            var cursor = new ConnectorCursor(asset.NumberHash, since, [.. seen.Order(StringComparer.Ordinal)]);
            if (!took && !run.StoreTook)
                run.FirstWindows.Add((asset, cursor));
            else
                await _cursors.WriteAsync(connectorId, asset, cursor, ct).ConfigureAwait(false);
            return Taken.Done;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            CursorFault(summary, ex);
            return Taken.CursorFault;
        }
    }

    /// <summary>Counts and logs an event that joined a decided candidate, and tells people. False when that is not settled, so that the event has to be offered again.</summary>
    private async Task<bool> ReportJoinedAsync(string connectorId, ConnectorPollSummary summary, CandidateSource source, IntakeResult result, CancellationToken ct)
    {
        var candidate = result.Candidate!;
        var joinedNow = result.State != IntakeState.Unchanged;
        if (joinedNow)
        {
            summary.DecidedForEarlierNumber++;
            _logger.LogWarning(
                "[RULES-CONNECTOR] {Connector}: right {RightId}: an event of the corrected number joined candidate {CandidateId}, decided for the earlier number; a person has to look.",
                connectorId, candidate.RightId, candidate.Id);
        }
        else if (!JoinedSinceTheDecision(candidate, source))
        {
            return true;
        }

        // One that waits again after a correction is in the review queue: there is nothing decided to tell of.
        if (!candidate.IsTerminal || await _notifier.TellEventJoinedAsync(candidate, source.SignalRef, ct).ConfigureAwait(false))
            return true;

        summary.DecidedForEarlierNumber += joinedNow ? 0 : 1;
        summary.NobodyTold++;
        _logger.LogWarning("[RULES-CONNECTOR] {Connector}: right {RightId}: nobody was told yet of an event that joined candidate {CandidateId}; the next poll tries again.",
            connectorId, candidate.RightId, candidate.Id);
        return false;
    }

    /// <summary>
    /// Whether <paramref name="source"/>, which <paramref name="decided"/> cites, joined on the day of the decision or later: a person who decided on a later day had it
    /// before them. Only the day is kept of a source, so on the day itself it counts as later: one notice too many rather than one too few.
    /// </summary>
    private static bool JoinedSinceTheDecision(DocketCandidate decided, CandidateSource source) =>
        decided.DispositionedAt is { } at
        && decided.Sources.Any(s => s.Channel == source.Channel && string.Equals(s.SignalRef, source.SignalRef, StringComparison.Ordinal)
            && s.ReceivedOn >= DateOnly.FromDateTime(at.UtcDateTime));

    /// <summary>
    /// Whether <paramref name="holder"/> was dismissed, or changed to another key, by a person who had this feed's event of an earlier number
    /// of the right before them. A confirmed one is not meant: its Action has the same right, code and date.
    /// </summary>
    private static bool DecidedForEarlierNumber(string connectorId, WatchedAsset asset, CandidateSignal signal, DocketCandidate? holder)
    {
        if (holder is null || (holder.State != CandidateState.Dismissed
            && holder.Key == new CandidateKey(signal.RightId, signal.Resolution.ActionTypeCode, signal.OfficeDate)))
        {
            return false;
        }

        var right = $"{connectorId}:{asset.RightId:N}.";
        var number = $"{connectorId}:{asset.FeedKey}:";
        return holder.Sources.Any(s => s.Channel == CandidateChannel.OfficeFeed
            && s.SignalRef.StartsWith(right, StringComparison.Ordinal)
            && !s.SignalRef.StartsWith(number, StringComparison.Ordinal));
    }

    /// <summary>
    /// Keeps the connector's unmapped list: a code is added with the events not yet counted for this right, and leaves the list once it maps
    /// for every kind of right it was unplaced for. The list is written before the right's counted keys, so a loss between counts again.
    /// </summary>
    private async Task RecordUnmappedAsync(
        Progress run,
        WatchedAsset asset,
        IReadOnlyList<(string Code, string Key)> unplaced,
        IReadOnlySet<string> placed,
        DateOnly today,
        CancellationToken ct)
    {
        if (unplaced.Count == 0 && placed.Count == 0)
            return;

        // The kind of right, as the signal map scopes its entries: two codes and no id.
        var scope = FormattableString.Invariant($"{asset.IpType}|{asset.FilingTypeCode}");
        foreach (var (code, _) in unplaced)
            run.Unplaced.Add((code, scope));

        var list = (await _cursors.ReadUnmappedAsync(run.ConnectorId, ct).ConfigureAwait(false))
            .ToDictionary(c => c.Code, StringComparer.Ordinal);
        var changed = false;

        foreach (var code in placed)
        {
            if (run.Unplaced.Contains((code, scope)) || !list.TryGetValue(code, out var entry) || !entry.Scopes.Contains(scope))
                continue;

            var left = entry.Scopes.Where(s => s != scope).ToList();
            if (left.Count == 0)
                list.Remove(code);
            else
                list[code] = entry with { Scopes = left };
            changed = true;
        }

        var counted = new HashSet<string>(StringComparer.Ordinal);
        var countedGrew = false;
        if (unplaced.Count > 0)
        {
            counted.UnionWith(await _cursors.ReadCountedAsync(run.ConnectorId, asset, ct).ConfigureAwait(false));
            foreach (var group in unplaced.GroupBy(u => u.Code, StringComparer.Ordinal))
            {
                var keys = group.Select(u => u.Key).Distinct(StringComparer.Ordinal).ToList();
                if (list.TryGetValue(group.Key, out var entry))
                {
                    var next = entry with
                    {
                        Count = entry.Count + keys.Count(k => !counted.Contains(k)),
                        LastSeen = today,
                        Scopes = entry.Scopes.Contains(scope) ? entry.Scopes : [.. entry.Scopes, scope],
                    };
                    changed |= next != entry;
                    list[group.Key] = next;
                }
                else if (list.Count < MaxUnmappedListed)
                {
                    list[group.Key] = new UnmappedCode(group.Key, keys.Count, today, today, [scope]);
                    changed = true;
                    _logger.LogWarning("[RULES-CONNECTOR] {Connector}: a code the signal map does not place is new to the unmapped list: {Code}.",
                        run.ConnectorId, group.Key);
                }
                else
                {
                    if (!run.UnmappedListFull)
                        _logger.LogWarning("[RULES-CONNECTOR] {Connector}: the unmapped list is full; further codes are not kept.", run.ConnectorId);
                    run.UnmappedListFull = true;
                    continue;
                }

                foreach (var key in keys)
                    countedGrew |= counted.Add(key);
            }
        }

        if (changed)
            await _cursors.WriteUnmappedAsync(run.ConnectorId, [.. list.Values.OrderBy(c => c.Code, StringComparer.Ordinal)], ct).ConfigureAwait(false);
        if (countedGrew)
            await _cursors.WriteCountedAsync(run.ConnectorId, asset, [.. counted.Order(StringComparer.Ordinal)], ct).ConfigureAwait(false);
    }

    private ConnectorPollSummary CursorFault(ConnectorPollSummary summary, Exception ex)
    {
        _logger.LogWarning("[RULES-CONNECTOR] the cursor store faulted ({ExceptionType}).", ex.GetType().Name);
        summary.StopCode = CursorUnavailableCode;
        return summary;
    }
}
