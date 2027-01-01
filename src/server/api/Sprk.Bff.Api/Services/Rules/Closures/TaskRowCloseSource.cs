using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Services.Rules.Closures;

/// <summary>Where the lap over the closed Tasks stands between runs.</summary>
/// <param name="After">The last Task a run looked at; the next run goes on after it. Null: from the first.</param>
/// <param name="StartedAt">When the present lap began.</param>
/// <param name="CompletedAt">When a lap was last completed. Null: never.</param>
internal sealed record CloseLap(Guid? After, DateTimeOffset StartedAt, DateTimeOffset? CompletedAt);

/// <summary>
/// The closes whose completion Action is not evaluated yet, found from the closed Tasks themselves (spaarke-rules-engine-r1 task 405as). The second source of <see cref="TaskCloseFinisher"/>, beside
/// <see cref="ListedCloseSource"/>, whose work is the closes that have a record.
/// </summary>
/// <remarks>
/// <para><b>What it finds.</b> A Task a person closed since the recorded start (<see cref="ClosedTaskQuery.StartVariable"/>), whose type declares an Action for the outcome, and for which there is no such
/// Action with an evaluation run. Without a valid start a run throws.</para>
/// <para><b>Each run</b>, until the finisher's number of closes is met: the closes that were tried before; the Tasks modified in the last <see cref="Recent"/>; then the lap over all of them, which goes on
/// where the last run stopped. Each of the two reads at most <see cref="MaxPages"/> pages. A lap that takes longer than <see cref="LapLimit"/> is an error in the log.</para>
/// <para><b>The lap's place</b> is in the distributed cache. Without it the lap begins again at the first Task. When the recorded start is older than <see cref="LapLimit"/>, that is an error in the log
/// and the run ends as failed: a place that is lost again and again would keep the lap from its end, and nothing else would say so. In an environment whose job is switched on later than that after its
/// start was recorded, the very first run has no place yet and gives that line once.</para>
/// <para><b>What is finished.</b> Only a close that a person's repeat would finish too: the Task is verified, every mark of the close agrees with the others, the release in force at the close and the one in
/// force now declare the same Action, and this application wrote the Task last. Right before the finisher records anything, the person who closed the Task must hold Read and Write on its source Action.
/// Everything else is left alone, counted, or put on the administrators' list with a code; the codes are <see cref="CloseFinishCodes"/>.</para>
/// <para><b>What is never listed.</b> A close whose completion Action a person deleted, under the key of any release in force since the start: it is left alone. A Task whose source Action is gone: it is
/// counted. A close that was written less than the finisher's pause ago, unless its own row is there: the next run looks at it, and a row of another close stays as it is until then.</para>
/// <para><b>A row of another close.</b> A Task has one row with tries. When the Task has another close now and nothing is done for that one, the row ends and leaves the list.</para>
/// <para><b>Faults.</b> A page, a batch and the start are read whole or the run throws. Something that only one close needs (a release, its record, its source Action, the write of its row) holds up that
/// close: it is found again, the others are worked on, and the run ends as failed (<see cref="UnfinishedCloses.PartNotRead"/>).</para>
/// <para><b>Logs (ADR-015).</b> Ids, counts and codes.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="ListedCloseSource"/>. (2) Extension: it reads records of closes, and a close without one is not in them; the finisher
/// takes several sources for this. (3) Cost of doing nothing: when the process ends between an ordinary close and its submit, the next deadlines are not made until somebody closes the Task again.</para>
/// </remarks>
internal sealed class TaskRowCloseSource : ITaskCloseSource
{
    /// <summary>The most pages of one pass in one run.</summary>
    internal const int MaxPages = 20;

    /// <summary>The Tasks modified within this time are looked at in every run.</summary>
    internal static readonly TimeSpan Recent = TimeSpan.FromHours(24);

    /// <summary>The longest a lap may take before it is an error.</summary>
    internal static readonly TimeSpan LapLimit = TimeSpan.FromDays(7);

    /// <summary>How long a submitted evaluation may take to have a run before the close is tried again.</summary>
    internal static readonly TimeSpan SubmitLimit = TimeSpan.FromHours(1);

    /// <summary>Around a change of the release, both releases are asked.</summary>
    internal static readonly TimeSpan ReleaseChange = TimeSpan.FromHours(1);

    /// <summary>How far the clocks of this application and of Dataverse may differ.</summary>
    internal static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(1);

    internal const string LapResource = "rules-close-finish-lap";
    private const string EventSet = "sprk_events";
    private const string LapKey = "closed-tasks";
    private const int LapVersion = 1;

    private readonly IGenericEntityService _dataverse;
    private readonly RunRecorder _runs;
    private readonly CompletionActionEnqueuer _completions;
    private readonly RuleStore _releases;
    private readonly ReleaseRulesReader _contents;
    private readonly CallerRecordAccessProbe _rights;
    private readonly ITenantCache _cache;
    private readonly IConfiguration _configuration;
    private readonly TimeProvider _time;
    private readonly ILogger<TaskRowCloseSource> _logger;

    /// <summary>The closes this run handed on, by their id, each with its row as it was last read or written.</summary>
    private readonly Dictionary<Guid, Handed> _handed = [];

    /// <summary>The release the closes of this run were judged under.</summary>
    private string? _judgedUnder;

    public TaskRowCloseSource(
        IGenericEntityService dataverse, RunRecorder runs, CompletionActionEnqueuer completions, RuleStore releases, ReleaseRulesReader contents, CallerRecordAccessProbe rights, ITenantCache cache,
        IConfiguration configuration, TimeProvider time, ILogger<TaskRowCloseSource> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
        _completions = completions ?? throw new ArgumentNullException(nameof(completions));
        _releases = releases ?? throw new ArgumentNullException(nameof(releases));
        _contents = contents ?? throw new ArgumentNullException(nameof(contents));
        _rights = rights ?? throw new ArgumentNullException(nameof(rights));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Test seam: the releases in force since a moment (production: <see cref="RuleStore.ReadReleasesInForceSinceAsync"/>).</summary>
    internal Func<DateTimeOffset, CancellationToken, Task<IReadOnlyList<ReleaseRow>>>? ReleasesSource { get; init; }

    /// <summary>Test seam: a release's verified content by its id (production: <see cref="ReleaseRulesReader.ReadReleaseContentAsync"/>).</summary>
    internal Func<string, CancellationToken, Task<ReleaseContentRead>>? ContentSource { get; init; }

    /// <inheritdoc />
    public string Name => "task-row-close";

    /// <inheritdoc />
    public async Task<UnfinishedCloses> ReadAsync(DateTimeOffset before, int most, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(most);
        _handed.Clear();
        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (app == Guid.Empty)
            throw new InvalidOperationException("The application's own identity is not known.");
        var (startedOn, problem) = await EngineSealStart.JudgeAsync(_dataverse, ClosedTaskQuery.StartVariable, ClosedTaskQuery.StartValueRowId, ct).ConfigureAwait(false);
        if (startedOn is not { } start)
            throw new InvalidOperationException($"No valid start of finishing closes is recorded in this environment ({problem}).");

        var look = new Look(app, start, before, most, await ReleasesAsync(start, ct).ConfigureAwait(false));
        _judgedUnder = look.Releases.Current?.ReleaseId;
        await TriedBeforeAsync(look, ct).ConfigureAwait(false);
        await RecentAsync(look, ct).ConfigureAwait(false);
        await LapAsync(look, ct).ConfigureAwait(false);

        var counts = look.Counts;
        _logger.LogInformation("[RULES-CLOSE] closed Tasks: {Seen} looked at, {Found} to finish, {Listed} newly for an administrator, {HeldUp} held up, {BeforeStart} closed before the start, " +
            "{NoOutcome} without an outcome, {NoOutcomeWithAction} without an outcome whose type declares an Action, {ActionGone} whose source Action is gone.",
            look.Seen.Count, look.Found.Count, counts.Listed, counts.HeldUp, counts.BeforeStart, counts.NoOutcome, counts.NoOutcomeWithAction, counts.ActionGone);
        return new UnfinishedCloses(look.Found, look.LeftOut) { PartNotRead = counts.HeldUp > 0 || look.PartNotRead };
    }

    /// <inheritdoc />
    /// <remarks>
    /// When another release applies now than the close was judged under, no try is made or counted: the next run judges the close again. Otherwise the try is counted first. Then the Task is read again:
    /// when it still has this close, this application must have written it last. Then the person who closed it is asked about: whoever does not hold Read and Write on the source Action now is not
    /// recorded for. No answer is a fault, never a yes.
    /// </remarks>
    public async Task<bool> ClaimTryAsync(UnfinishedClose close, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(close);
        var applied = (await ReadReleasesAsync(_time.GetUtcNow(), ct).ConfigureAwait(false)).OrderBy(release => release.AppliedOn).LastOrDefault(release => release.IsPublished); // as ReleasesInForce.Current
        if (applied?.ReleaseId != _judgedUnder)
        {
            _logger.LogInformation("[RULES-CLOSE] Task {TaskId}: another release applies now than its close was judged under; the next run judges it again.", close.Close.TaskId);
            return false;
        }

        if (!_handed.TryGetValue(close.Id, out var handed)
            || !await WriteAsync(close.Id, handed.Finish with { Tries = close.Tries + 1, Ended = null, Listed = false }, ct).ConfigureAwait(false))
        {
            return false;
        }

        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var task = (await EventsAsync(ClosedTaskQuery.Marks([close.Close.TaskId]), ct).ConfigureAwait(false)).SingleOrDefault();
        if (task is not null && TaskCloseRecord.Of(task) == close.Close && !WasLastWrittenBy(task, app))
            return await EndAsync(CloseFinishCodes.ChangedSince).ConfigureAwait(false);

        var held = await _rights.GetPrincipalRightsAppOnlyOrUnknownAsync(close.Close.ClosedBy, EventSet, close.SourceActionId, ct).ConfigureAwait(false)
                   ?? throw new InvalidOperationException("What the person who closed the Task may do with its source Action is not known.");
        return held.HasFlag(AccessRights.Read) && held.HasFlag(AccessRights.Write) || await EndAsync(CloseFinishCodes.CloserMayNot).ConfigureAwait(false);

        async Task<bool> EndAsync(string code)
        {
            if (await StopAsync(close, code, listed: true, ct).ConfigureAwait(false))
                LogListed(close.Close.TaskId, close.RightId, code);
            return false;
        }
    }

    /// <inheritdoc />
    /// <remarks>After a submit the close keeps waiting, until a later run sees the evaluation's run. When nothing was submitted, the run has to be there already.</remarks>
    public async Task FinishedAsync(UnfinishedClose close, Guid actionId, bool submitted, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(close);
        if (submitted)
        {
            if (_handed.TryGetValue(close.Id, out var handed))
                await WriteAsync(close.Id, handed.Finish with { SubmittedAt = RulesRunState.FormatInstant(Instant.FromDateTimeOffset(_time.GetUtcNow())) }, ct).ConfigureAwait(false);
            return;
        }

        var evaluated = (await _runs.EvaluatedActionsAsync([(actionId, close.RightId)], ct).ConfigureAwait(false)).Count > 0;
        var (code, listed) = !evaluated ? (CloseFinishCodes.NotEvaluated, true) : EndOf(close.Close.CloseId);
        if (await StopAsync(close, code, listed, ct).ConfigureAwait(false) && listed)
            LogListed(close.Close.TaskId, close.RightId, code);
    }

    /// <inheritdoc />
    public async Task<bool> StopAsync(UnfinishedClose close, string code, bool listed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(close);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return _handed.TryGetValue(close.Id, out var handed) && await WriteAsync(close.Id, handed.Finish with { Ended = code, Listed = listed }, ct).ConfigureAwait(false);
    }

    /// <summary>How the row of a close ends whose Action has its run. A close that names a record that is gone was finished without what that record held, so somebody looks at it.</summary>
    private static (string Code, bool Listed) EndOf(Guid? closeId) => closeId is null ? (CloseFinishCodes.Finished, false) : (CloseFinishCodes.CloseRecordGone, true);

    /// <summary>Writes the row of a close that was handed on, over the row that was read, or as a new one. False: somebody else has it.</summary>
    private async Task<bool> WriteAsync(Guid id, RunCloseFinish next, CancellationToken ct)
    {
        var handed = _handed[id];
        var written = await StoreAsync(handed.Row, next, handed.RightId, ct).ConfigureAwait(false);
        if (written is null)
            return false;
        _handed[id] = handed with { Finish = written.Finish, Row = written };
        return true;
    }

    private Task<StoredCloseFinish?> StoreAsync(StoredCloseFinish? row, RunCloseFinish next, Guid rightId, CancellationToken ct) =>
        row is null ? _runs.OpenCloseFinishAsync(next, rightId, _configuration, ct) : _runs.WriteCloseFinishAsync(row, next, rightId, ct);

    // ── The three reads of a run ──

    /// <summary>The closes that were tried before and wait, and the ones on the list: is the Action evaluated now, or the Task not closed any more?</summary>
    private async Task TriedBeforeAsync(Look look, CancellationToken ct)
    {
        var waiting = await _runs.CloseFinishesWaitingAsync(ct).ConfigureAwait(false);
        var listed = await _runs.CloseFinishCasesAsync(ct).ConfigureAwait(false);
        look.LeftOut |= waiting.LeftOut || listed.LeftOut;
        foreach (var some in waiting.Rows.Concat(listed.Rows).DistinctBy(row => row.Finish.TaskId).Chunk(ClosedTaskQuery.PageSize))
        {
            var tasks = (await EventsAsync(ClosedTaskQuery.ByIds([.. some.Select(row => row.Finish.TaskId)]), ct).ConfigureAwait(false)).ToDictionary(task => task.Id);
            var closed = new List<Entity>();
            foreach (var row in some)
            {
                if (!tasks.TryGetValue(row.Finish.TaskId, out var task))
                    await AloneAsync(look, row.Finish.TaskId, () => EndRowAsync(row, CloseFinishCodes.TaskGone, listed: false, ct), ct).ConfigureAwait(false);
                else if (!IsClosed(task))
                    await AloneAsync(look, row.Finish.TaskId, () => EndRowAsync(row, CloseFinishCodes.TaskOpen, listed: false, ct), ct).ConfigureAwait(false);
                else
                    closed.Add(task);
            }

            await WorkAsync(look, closed, some.ToDictionary(row => row.Finish.TaskId), ct).ConfigureAwait(false);
        }
    }

    /// <summary>Ends a row that was read, for the close it is about.</summary>
    private async Task EndRowAsync(StoredCloseFinish row, string code, bool listed, CancellationToken ct)
    {
        if (await _runs.WriteCloseFinishAsync(row, row.Finish with { Ended = code, Listed = listed }, row.RightId, ct).ConfigureAwait(false) is not null && listed)
            LogListed(row.Finish.TaskId, row.RightId, code);
    }

    /// <summary>What is done for one close: a fault holds up that close alone, and it is counted.</summary>
    private async Task AloneAsync(Look look, Guid taskId, Func<Task> work, CancellationToken ct)
    {
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            look.Counts.HeldUp++;
            _logger.LogWarning("[RULES-CLOSE] Task {TaskId}: whether its close is to be finished could not be told now, or its row not be written ({ExceptionType}); it is looked at again.",
                taskId, ex.GetType().Name);
        }
    }

    private async Task RecentAsync(Look look, CancellationToken ct)
    {
        var from = look.Before - Recent;
        Guid? after = null;
        for (var page = 0; look.HasRoom; page++)
        {
            if (page == MaxPages)
            {
                look.LeftOut = true;
                _logger.LogError("[RULES-CLOSE] more Tasks were closed in {Hours} hours than one run reads ({MaxPages} pages); the lap looks at the rest.", Recent.TotalHours, MaxPages);
                return;
            }

            var (last, whole) = await PageAsync(look, from > look.Start ? from : look.Start, after, ct).ConfigureAwait(false);
            if (whole)
                return;
            after = last;
        }
    }

    /// <summary>The lap. Its place is kept after the pages were judged, so a run that faults looks at them again.</summary>
    private async Task LapAsync(Look look, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        CloseLap? kept;
        try
        {
            kept = await _cache.GetAsync<CloseLap>(EvaluateActionJobHandler.TenantKey, LapResource, LapKey, LapVersion, ct: ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError("[RULES-CLOSE] the place of the lap over the closed Tasks could not be read ({ExceptionType}); this run makes no part of it.", ex.GetType().Name);
            look.PartNotRead = true;
            return;
        }

        var lap = IsLap(kept, now) ? kept! : new CloseLap(null, now, null);
        if (lap != kept && now - look.Start > LapLimit)
        {
            _logger.LogError("[RULES-CLOSE] the place of the lap was not found; it begins again, over the Tasks closed since {Start}.", look.Start);
            look.PartNotRead = true;
        }

        for (var page = 0; page < MaxPages && look.HasRoom; page++)
        {
            var (last, whole) = await PageAsync(look, look.Start, lap.After, ct).ConfigureAwait(false);
            lap = whole ? new CloseLap(null, now, now) : lap with { After = last };
            if (whole)
                break;
        }

        look.LeftOut |= lap.After is not null || !look.HasRoom;
        var since = lap.CompletedAt ?? lap.StartedAt;
        _logger.LogInformation("[RULES-CLOSE] the lap over the closed Tasks was last completed at {CompletedAt}; the present one began at {StartedAt}.", lap.CompletedAt, lap.StartedAt);
        if (now - since > LapLimit)
            _logger.LogError("[RULES-CLOSE] no lap over the closed Tasks was completed for more than {Days} days.", LapLimit.TotalDays);
        try
        {
            await _cache.SetAsync(EvaluateActionJobHandler.TenantKey, LapResource, LapKey, LapVersion, lap, ct: ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError("[RULES-CLOSE] the place of the lap over the closed Tasks could not be kept ({ExceptionType}).", ex.GetType().Name);
            look.PartNotRead = true;
        }
    }

    /// <summary>Whether <paramref name="kept"/> is a place this source has kept: its times are there, and not after <paramref name="now"/> by more than the clocks may differ.</summary>
    private static bool IsLap(CloseLap? kept, DateTimeOffset now) =>
        kept is not null && kept.StartedAt != default && kept.StartedAt <= now + Tolerance && (kept.CompletedAt ?? kept.StartedAt) <= now + Tolerance;

    /// <summary>One page: the last Task that was judged, and whether nothing follows it.</summary>
    private async Task<(Guid? Last, bool Whole)> PageAsync(Look look, DateTimeOffset from, Guid? after, CancellationToken ct)
    {
        if (from >= look.Before)
            return (after, true);
        var rows = await EventsAsync(ClosedTaskQuery.Page(from, look.Before, after, look.App), ct).ConfigureAwait(false);
        var judged = await WorkAsync(look, rows, own: null, ct).ConfigureAwait(false);
        return judged == rows.Count ? (rows.Count == 0 ? after : rows[^1].Id, rows.Count < ClosedTaskQuery.PageSize) : (judged == 0 ? after : rows[judged - 1].Id, false);
    }

    // ── One batch of closed Tasks ──

    /// <summary>
    /// Judges <paramref name="tasks"/> in their order until the run's number is met; how many were judged. First, for all of them, whether an Action for the outcome is there with its run, by the keys of
    /// every release in force since the start: those need nothing more. Of the others the marks are read, and whether a person deleted the Action, for some of them at once.
    /// </summary>
    private async Task<int> WorkAsync(Look look, IReadOnlyList<Entity> tasks, IReadOnlyDictionary<Guid, StoredCloseFinish>? own, CancellationToken ct)
    {
        var fresh = tasks.Where(task => !look.Seen.Contains(task.Id)).ToList();
        if (fresh.Count == 0)
            return tasks.Count;

        var (done, recorded) = await EvaluatedAsync(look, fresh, ct).ConfigureAwait(false);
        var unusable = new HashSet<Guid>();
        if (own is null)
        {
            var page = await _runs.CloseFinishesOfAsync([.. fresh.Select(task => task.Id)], ct).ConfigureAwait(false);
            (own, unusable) = (page.Rows.ToDictionary(row => row.Finish.TaskId), [.. page.Unusable]);
            look.LeftOut |= page.LeftOut;
        }

        var open = fresh.Where(task => !unusable.Contains(task.Id) && (!done.Contains(task.Id) || AsksForTheClose(own.GetValueOrDefault(task.Id)))).Select(task => task.Id).ToList();
        var marks = new Dictionary<Guid, Marked>();
        var deleted = new Dictionary<Guid, ActionDeletedState>();
        var at = 0;
        foreach (var task in tasks)
        {
            if (!look.HasRoom)
                return at;
            at++;
            if (!look.Seen.Add(task.Id) || unusable.Contains(task.Id))
                continue;
            var row = own.GetValueOrDefault(task.Id);
            var evaluated = done.Contains(task.Id);
            if (evaluated && !AsksForTheClose(row))
            {
                if (row is { Finish.Listed: true })
                    await AloneAsync(look, task.Id, () => EndRowAsync(row, CloseFinishCodes.Finished, listed: false, ct), ct).ConfigureAwait(false);
                continue;
            }

            if (!marks.ContainsKey(task.Id))
            {
                var read = (await EventsAsync(ClosedTaskQuery.Marks([.. open.SkipWhile(id => id != task.Id).Take(ClosedTaskQuery.MarksPerRead)]), ct).ConfigureAwait(false))
                    .Select(found => MarksOf(found, look.App)).ToList();
                foreach (var found in read)
                    marks[found.Task.Id] = found;
                foreach (var (id, state) in await DeletedAsync(look, read.Where(found => !done.Contains(found.Task.Id)), recorded, ct).ConfigureAwait(false))
                    deleted[id] = state;
            }

            if (!marks.TryGetValue(task.Id, out var now)) // it was deleted since the page was read
                continue;
            await AloneAsync(look, task.Id, () => evaluated ? EndEvaluatedAsync(look, now, row!, ct) : TakeAsync(look, now, row, deleted.GetValueOrDefault(task.Id, ActionDeletedState.NotFound), ct), ct)
                .ConfigureAwait(false);
        }

        return tasks.Count;
    }

    /// <summary>Whether what becomes of <paramref name="row"/>, once the Task's Action is evaluated, depends on the close the Task has now.</summary>
    private static bool AsksForTheClose(StoredCloseFinish? row) => row is not null && (row.IsWaiting || row.Finish is { Listed: true, Ended: CloseFinishCodes.CloseRecordGone });

    /// <summary>The Task's Action has its run. Whether the close names a record is the Task's own word; the row of another close ends, once the pause is over.</summary>
    private async Task EndEvaluatedAsync(Look look, Marked task, StoredCloseFinish row, CancellationToken ct)
    {
        var same = row.Finish.IsSameCloseAs(task.Finish);
        if (same ? !row.IsWaiting : IsResting(look, task))
            return;
        var (code, listed) = EndOf(same ? task.Close?.CloseId : null);
        await EndRowAsync(row, code, listed, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The Tasks of <paramref name="tasks"/> that have their completion Action, verified and with its evaluation run, under a key of any release in force since the start; and the keys an Action holds.
    /// </summary>
    private async Task<(HashSet<Guid> Done, IReadOnlyCollection<string> Recorded)> EvaluatedAsync(Look look, List<Entity> tasks, CancellationToken ct)
    {
        var taskOf = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var task in tasks)
        {
            if (OutcomeOf(task) is not { } outcome)
                continue;
            foreach (var key in KeysOf(look, task.Id, task.GetAttributeValue<string>(EngineEventRegardingLock.TypeCodeColumn), outcome))
                taskOf[key] = task.Id;
        }

        var recorded = await _completions.RecordedAsync(taskOf.Keys, ct).ConfigureAwait(false);
        var actions = recorded.Where(r => r.Value is { Verified: true, RightId: not null }).ToDictionary(r => r.Value.EventId, r => (Task: taskOf[r.Key], Right: r.Value.RightId!.Value));
        var evaluated = await _runs.EvaluatedActionsAsync([.. actions.Select(a => (a.Key, a.Value.Right))], ct).ConfigureAwait(false);
        return ([.. evaluated.Select(action => actions[action].Task)], new HashSet<string>(recorded.Keys, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>The keys a completion Action of the Task could have: one for every Action a release in force since the start declares.</summary>
    private static IEnumerable<string> KeysOf(Look look, Guid taskId, string? typeCode, ContentCompletionOutcome outcome) =>
        look.Releases.All.Select(release => release.ActionOf(typeCode, outcome)).OfType<string>().Distinct()
            .Select(code => CompletionActions.ActionId(taskId.ToString("D", CultureInfo.InvariantCulture), outcome, code));

    /// <summary>
    /// For the verified Tasks of <paramref name="tasks"/> with an outcome: whether a person deleted the completion Action, under any key it could have had and that no Action holds now
    /// (<paramref name="recorded"/>). One read for all of them; a fault is thrown. Not asked for a close that is only counted.
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, ActionDeletedState>> DeletedAsync(Look look, IEnumerable<Marked> tasks, IReadOnlyCollection<string> recorded, CancellationToken ct)
    {
        var taskOf = new Dictionary<ActionDeletionOutcome, Guid>();
        foreach (var task in tasks)
        {
            if (task.Own is not { SourceActionId: { } source } own || OutcomeOf(task.Task) is not { } outcome || IsPlainlyBeforeTheStart(look, task))
                continue;
            foreach (var key in KeysOf(look, task.Task.Id, own.TypeCode, outcome).Where(key => !recorded.Contains(key)))
                taskOf[new ActionDeletionOutcome(key, source, RunId: null)] = task.Task.Id;
        }

        var answers = await RunRecorder.ReadDeletedOutcomesAsync(_dataverse, taskOf.Keys, ct).ConfigureAwait(false);
        return answers.GroupBy(answer => taskOf[answer.Key], answer => answer.Value.State).ToDictionary(states => states.Key, states =>
            states.Contains(ActionDeletedState.Found) ? ActionDeletedState.Found : states.Contains(ActionDeletedState.CannotTell) ? ActionDeletedState.CannotTell : ActionDeletedState.NotFound);
    }

    /// <summary>Judges one close and does what follows from it.</summary>
    private async Task TakeAsync(Look look, Marked task, StoredCloseFinish? row, ActionDeletedState deleted, CancellationToken ct)
    {
        var verdict = await JudgeAsync(look, task, row, deleted, ct).ConfigureAwait(false);
        switch (verdict.Kind)
        {
            case VerdictKind.Finish:
                var id = RunRecorder.CloseFinishIdFor(task.Task.Id);
                var finish = verdict.Finish!;
                _handed[id] = new Handed(finish, verdict.RightId!.Value, row);
                look.Found.Add(new UnfinishedClose(id, task.Close!, verdict.SourceActionId, verdict.RightId.Value, finish.Tries));
                break;
            case VerdictKind.List when verdict.RightId is { } right:
                if (await StoreAsync(row, verdict.Finish! with { Ended = verdict.Code, Listed = true }, right, ct).ConfigureAwait(false) is not null)
                {
                    look.Counts.Listed++;
                    LogListed(task.Task.Id, right, verdict.Code!);
                }

                break;
            case VerdictKind.List:
                _logger.LogError("[RULES-CLOSE] Task {TaskId}: its close is not finished ({Code}), and the Task names no one right a person could be asked for.", task.Task.Id, verdict.Code);
                break;
            case VerdictKind.Leave when row is not null:
                // The row of this close ends when it waits and the code says why, and on the list when a person deleted the Action; the row of another close ends in any case.
                if (row.Finish.IsSameCloseAs(task.Finish)
                        ? row.IsWaiting && verdict.Code is not null || row.Finish.Listed && verdict.Code == CompletionCodes.DeletedByPerson
                        : row.IsWaiting || row.Finish.Listed)
                    await EndRowAsync(row, verdict.Code ?? CloseFinishCodes.OtherClose, listed: false, ct).ConfigureAwait(false);
                break;
        }
    }

    /// <summary>What is to be done with the close <paramref name="marked"/> has now. The order matters: what needs nothing is left before anything is listed.</summary>
    private async Task<Verdict> JudgeAsync(Look look, Marked marked, StoredCloseFinish? row, ActionDeletedState deleted, CancellationToken ct)
    {
        var (task, own, typeCode, entry, closedAt, close, finish) = marked;
        if (!IsClosed(task))
            return Verdict.Leave(CloseFinishCodes.TaskOpen);
        if (!marked.IsOrdinary)
            return Verdict.Leave(CloseFinishCodes.NotOrdinary);

        // Whether this very close was decided already, or is not due yet.
        var same = row is not null && row.Finish.IsSameCloseAs(finish);
        if (!same && IsResting(look, marked))
            return Verdict.Rest;
        if (marked.LostItsAction)
        {
            look.Counts.ActionGone++;
            return Verdict.Leave(CloseFinishCodes.NotVerified);
        }

        if (same)
        {
            if (deleted == ActionDeletedState.Found && row!.Finish.Listed)
                return Verdict.Leave(CompletionCodes.DeletedByPerson);
            if (!row!.IsWaiting || EngineSealStart.Utc(row.ModifiedOn) >= look.Before || IsBeingEvaluated(row.Finish))
                return Verdict.Leave();
            finish = row.Finish;
        }

        if (IsPlainlyBeforeTheStart(look, marked))
        {
            look.Counts.BeforeStart++;
            return Verdict.Leave();
        }

        var stored = task.GetAttributeValue<string>(EngineEventColumns.FieldProvenance);
        if (task.GetAttributeValue<OptionSetValue>(EngineEventColumns.CompletionOutcome) is null && entry is null && (string.IsNullOrWhiteSpace(stored) || FieldProvenance.Read(stored) is not null))
        {
            // No person's close wrote this row: it was completed in another way.
            look.Counts.NoOutcome++;
            if (look.Releases.All.Any(release => release.DeclaresAny(typeCode, task)))
                look.Counts.NoOutcomeWithAction++;
            return Verdict.Leave();
        }

        switch (deleted)
        {
            case ActionDeletedState.Found:
                return Verdict.Leave(CompletionCodes.DeletedByPerson);
            case ActionDeletedState.CannotTell:
                throw new InvalidOperationException("Whether a person deleted the completion Action cannot be told.");
        }

        // The releases a completion Action of this close could have been recorded under.
        var since = look.Releases.InForceSince(closedAt is { } moment && moment > look.Start ? moment : look.Start);
        if (since.Any(release => release.Catalog is null))
            throw new InvalidOperationException("A release this close needs cannot be read.");
        if (!since.Any(release => OutcomeOf(task) is { } recorded ? release.ActionOf(typeCode, recorded) is not null : release.DeclaresAny(typeCode, task)))
            return Verdict.Leave(CloseFinishCodes.NothingToRecord);

        // A Task that is not verified proves no right: the one it names decides only who may see the code, and only when both its columns name the same.
        var rightId = own?.RightId ?? ShownRightOf(task);
        if (own is not { SourceActionId: { } sourceAction, RightId: { } sealedRight } || !EngineEventColumns.IsEngineStamped(task)
            || await EngineTaskOrigin.RefusalAsync(_dataverse, task, sourceAction, look.App, ct).ConfigureAwait(false) is not null)
        {
            return List(CloseFinishCodes.NotVerified);
        }

        if (entry is { Source: nameof(FieldValueSource.Engine) } && string.Equals(entry.ClosedBy, look.App.ToString("D"), StringComparison.OrdinalIgnoreCase))
            return Verdict.Leave(CloseFinishCodes.NothingToRecord); // the engine's own close records nothing
        if (close is null)
            return List(CloseFinishCodes.CloserUnknown);
        if (closedAt is not { } at || !MarksAgree(task, close, entry!, at))
            return List(CloseFinishCodes.MarksApart);
        if (at < look.Start)
        {
            look.Counts.BeforeStart++;
            return Verdict.Leave();
        }

        // A close that names a record is this source's only when Dataverse says that there is no such record.
        if (close.CloseId is { } closeId && (await _runs.ReadCloseChoiceAsync(closeId, ct).ConfigureAwait(false)).Outcome != TaskChoiceReadOutcome.None)
            return Verdict.Leave();

        var then = look.Releases.InForceAround(at).Select(release => release.ActionOf(typeCode, close.Outcome)).Distinct().ToList();
        if (then.All(code => code is null))
            return Verdict.Leave(CloseFinishCodes.NothingToRecord);
        if (look.Releases.Current is not { Catalog: not null } current)
            throw new InvalidOperationException("No release is in force now.");
        if (then is not [{ } declared] || current.ActionOf(typeCode, close.Outcome) != declared)
            return List(CloseFinishCodes.ReleaseChanged);
        if (!WasLastWrittenBy(task, look.App))
            return List(CloseFinishCodes.ChangedSince);
        return new Verdict(VerdictKind.Finish, null, finish, sealedRight, sourceAction);

        Verdict List(string code) => new(VerdictKind.List, code, finish, rightId, Guid.Empty);
    }

    /// <summary>A closed Task as its marks were read, each read once: what the row is, and which close it has now.</summary>
    private static Marked MarksOf(Entity task, Guid app)
    {
        var own = EngineRowSeal.Verify(task, app).Verified;
        var (blockId, memberKey) = own is not null ? (own.BlockId, own.MemberKey) : (task.GetAttributeValue<string>(EngineEventColumns.BlockId), task.GetAttributeValue<string>(EngineEventColumns.MemberKey));
        var entry = FieldProvenance.Read(task.GetAttributeValue<string>(EngineEventColumns.FieldProvenance))?.GetValueOrDefault(EngineEventColumns.CompletionOutcome);
        var close = TaskCloseRecord.Of(task);
        var lost = own is null && EngineTaskOrigin.LostItsAction(task, app);
        return new Marked(task, own, task.GetAttributeValue<string>(EngineEventRegardingLock.TypeCodeColumn), entry, MomentOf(entry), close,
            new RunCloseFinish { TaskId = task.Id, Close = RunCloseFinish.ValueOf(task.Id, close, entry?.At) })
        {
            LostItsAction = lost,

            // What is not verified says what it is only when it is left alone for it: a Task that lost its Action.
            IsOrdinary = !(own is not null ? RightNoticeKinds.IsNotice(own) : lost && RightNoticeKinds.IsNoticeMember(memberKey))
                         && !((own is not null || lost) && ClosureService.RenewalPeriodOf(blockId, memberKey) is not null),
        };
    }

    /// <summary>Whether the Task was written less than the finisher's pause ago: its close may still be finished by the request that made it.</summary>
    private static bool IsResting(Look look, Marked task) =>
        task.Task.GetAttributeValue<DateTime?>(RunRecorder.ModifiedOnColumn) is not { } modified || EngineSealStart.Utc(modified) >= look.Before;

    /// <summary>Whether the verified row alone says that its close is from before the start: this application wrote it last, and its marks agree.</summary>
    private static bool IsPlainlyBeforeTheStart(Look look, Marked task) =>
        task is { Own: { SourceActionId: not null, RightId: not null }, Close: { } close, Entry: { } entry, ClosedAt: { } at } && at < look.Start
        && WasLastWrittenBy(task.Task, look.App) && MarksAgree(task.Task, close, entry, at);

    private bool IsBeingEvaluated(RunCloseFinish finish) =>
        finish.SubmittedAt is { } text && NodaTime.Text.InstantPattern.ExtendedIso.Parse(text).GetValueOrThrow().ToDateTimeOffset() > _time.GetUtcNow() - SubmitLimit;

    /// <summary>
    /// Whether the marks of the close belong together: the outcome is the one the provenance was written for, by a person; the Task's run is the entry's, and the one this close has; the day is the
    /// entry's, and one the close route takes for a Task made then; and the moment of the entry lies in the row's life and not more than a day before the day.
    /// </summary>
    private static bool MarksAgree(Entity task, TaskCloseRecord close, FieldProvenanceEntry entry, DateTimeOffset at)
    {
        var choice = CompletionOutcomeChoice.Of(close.Outcome);
        return FieldProvenance.Of(task, EngineEventColumns.CompletionOutcome, choice) is { Kind: StoredProvenanceKind.Known, Source: FieldValueSource.Human }
               && Guid.TryParseExact(entry.Run, "D", out var run) && run == (close.CloseId ?? ClosureRunId.For(task.Id, choice)) && TaskCloseRecord.IsRun(task, run)
               && string.Equals(entry.ClosedOn, close.ClosedOn.ToString(EngineEventWriter.ClosedOnFormat, CultureInfo.InvariantCulture), StringComparison.Ordinal)
               && task.GetAttributeValue<DateTime?>(EngineRowSeal.CreatedOnColumn) is { } created && at >= EngineSealStart.Utc(created) - Tolerance
               && task.GetAttributeValue<DateTime?>(RunRecorder.ModifiedOnColumn) is { } modified && at <= EngineSealStart.Utc(modified) + Tolerance
               && close.ClosedOn >= ClosureService.EarliestCompletionOf(created) && close.ClosedOn <= DateOnly.FromDateTime(at.UtcDateTime).AddDays(1);
    }

    private static DateTimeOffset? MomentOf(FieldProvenanceEntry? entry) =>
        DateTimeOffset.TryParseExact(entry?.At, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at.ToUniversalTime() : null;

    /// <summary>The right a Task that is not verified names, when the engine's column and the one people see agree on it.</summary>
    private static Guid? ShownRightOf(Entity task) =>
        task.GetAttributeValue<EntityReference>(EngineEventColumns.EngineRight)?.Id is { } engine && engine != Guid.Empty
        && task.GetAttributeValue<EntityReference>(EngineEventRegardingLock.RightColumn)?.Id == engine ? engine : null;

    private static bool WasLastWrittenBy(Entity task, Guid app) =>
        app != Guid.Empty && task.GetAttributeValue<EntityReference>(RunRecorder.ModifiedByColumn)?.Id == app && task.GetAttributeValue<EntityReference>(RunRecorder.ModifiedOnBehalfByColumn) is null;

    private static bool IsClosed(Entity task) => task.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)?.Value is EventStatusCode.Completed or EventStatusCode.Closed;

    private static ContentCompletionOutcome? OutcomeOf(Entity task) =>
        task.GetAttributeValue<OptionSetValue>(EngineEventColumns.CompletionOutcome)?.Value is { } choice && ClosedTaskQuery.Outcomes.Where(o => CompletionOutcomeChoice.Of(o) == choice).ToList() is [var outcome]
            ? outcome : null;

    private void LogListed(Guid taskId, Guid rightId, string code) =>
        _logger.LogError("[RULES-CLOSE] Task {TaskId} of right {RightId}: its close is for an administrator to look at ({Code}).", taskId, rightId, code);

    /// <summary>The events of a query by id or by page; no answer, and more rows than it can have, are thrown.</summary>
    private async Task<IReadOnlyList<Entity>> EventsAsync(QueryExpression query, CancellationToken ct)
    {
        var rows = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities ?? throw new InvalidOperationException("The read of closed Tasks answered no result.");
        var most = query.TopCount!.Value - (query.Orders.Count == 0 ? 1 : 0);
        return rows.Count <= most ? rows : throw new InvalidOperationException("The read of closed Tasks answered more rows than it asked for.");
    }

    // ── The releases ──

    private async Task<ReleasesInForce> ReleasesAsync(DateTimeOffset start, CancellationToken ct)
    {
        var all = new List<ReleaseInForce>();
        foreach (var row in await ReadReleasesAsync(start - ReleaseChange, ct).ConfigureAwait(false))
            all.Add(new ReleaseInForce(row.ReleaseId, EngineSealStart.Utc(row.AppliedOn!.Value), row.IsPublished, await CatalogOfAsync(row, ct).ConfigureAwait(false)));
        return new ReleasesInForce(all);
    }

    private Task<IReadOnlyList<ReleaseRow>> ReadReleasesAsync(DateTimeOffset since, CancellationToken ct) => (ReleasesSource ?? _releases.ReadReleasesInForceSinceAsync)(since, ct);

    private async Task<CatalogSet?> CatalogOfAsync(ReleaseRow row, CancellationToken ct)
    {
        ReleaseContentState? state = null;
        try
        {
            if (!string.IsNullOrEmpty(row.ReleaseId) && row.ContentHash is not null)
            {
                var read = await (ContentSource ?? _contents.ReadReleaseContentAsync)(row.ReleaseId, ct).ConfigureAwait(false);
                if (read is { State: ReleaseContentState.Found, Content: { } content })
                    return content.Catalog;
                state = read.State;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError("[RULES-CLOSE] release {ReleaseId} could not be read ({ExceptionType}); the closes that need it wait.", row.ReleaseId, ex.GetType().Name);
            return null;
        }

        _logger.LogError("[RULES-CLOSE] release {ReleaseId} cannot be used ({State}); the closes that need it wait.", row.ReleaseId, state);
        return null;
    }

    /// <summary>One release: when it was applied, whether it still counts, and its catalog; null when that cannot be read.</summary>
    private sealed record ReleaseInForce(string? ReleaseId, DateTimeOffset AppliedOn, bool IsPublished, CatalogSet? Catalog)
    {
        /// <summary>The Action a person's close with <paramref name="outcome"/> records for the type; null when it records none.</summary>
        internal string? ActionOf(string? typeCode, ContentCompletionOutcome outcome) =>
            string.IsNullOrWhiteSpace(typeCode) ? null : Catalog?.FindTaskType(typeCode)?.FindOutcome(outcome)?.CompletionActionCode;

        /// <summary>Whether the type records an Action for any outcome that leaves a Task in the status <paramref name="task"/> has.</summary>
        internal bool DeclaresAny(string? typeCode, Entity task) =>
            task.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)?.Value is { } status
            && ClosedTaskQuery.Outcomes.Any(o => TaskCloseRecord.StatusOf(o) == status && ActionOf(typeCode, o) is not null);
    }

    /// <summary>The releases in force since the start, oldest first. One that was withdrawn may have been in force until any moment, so the one before it is asked too.</summary>
    private sealed class ReleasesInForce(IReadOnlyList<ReleaseInForce> all)
    {
        internal IReadOnlyList<ReleaseInForce> All { get; } = [.. all.OrderBy(release => release.AppliedOn)];

        /// <summary>The one that applies now.</summary>
        internal ReleaseInForce? Current => All.LastOrDefault(release => release.IsPublished);

        /// <summary>Those in force at any moment since <see cref="ReleaseChange"/> before <paramref name="at"/>.</summary>
        internal IReadOnlyList<ReleaseInForce> InForceSince(DateTimeOffset at) => Between(at - ReleaseChange, DateTimeOffset.MaxValue);

        /// <summary>Those in force at any moment within <see cref="ReleaseChange"/> of <paramref name="at"/>.</summary>
        internal IReadOnlyList<ReleaseInForce> InForceAround(DateTimeOffset at) => Between(at - ReleaseChange, at + ReleaseChange);

        private List<ReleaseInForce> Between(DateTimeOffset from, DateTimeOffset to)
        {
            var found = new List<ReleaseInForce>();
            foreach (var release in All.Where(release => release.AppliedOn <= to).Reverse())
            {
                found.Add(release);
                if (release.AppliedOn <= from && release.IsPublished)
                    break;
            }

            return found;
        }
    }

    // ── One run ──

    private enum VerdictKind
    {
        /// <summary>Nothing now, and nothing of its row is changed: the pause is not over.</summary>
        Rest = 0,

        /// <summary>Nothing for this close.</summary>
        Leave,
        List,
        Finish,
    }

    /// <summary>What is to be done with one close. <paramref name="Code"/> with <see cref="VerdictKind.Leave"/>: a row that ends, ends with it.</summary>
    private sealed record Verdict(VerdictKind Kind, string? Code, RunCloseFinish? Finish, Guid? RightId, Guid SourceActionId)
    {
        internal static Verdict Rest { get; } = new(VerdictKind.Rest, null, null, null, Guid.Empty);

        internal static Verdict Leave(string? code = null) => new(VerdictKind.Leave, code, null, null, Guid.Empty);
    }

    /// <summary>A closed Task and what its marks say (<see cref="MarksOf"/>). <paramref name="Finish"/>: the close it has now, without a try.</summary>
    private sealed record Marked(Entity Task, VerifiedEngineRow? Own, string? TypeCode, FieldProvenanceEntry? Entry, DateTimeOffset? ClosedAt, TaskCloseRecord? Close, RunCloseFinish Finish)
    {
        /// <summary>No notice and no lone Task of a renewal period, which have ways of their own.</summary>
        internal bool IsOrdinary { get; init; }

        /// <summary>Its source Action was deleted (<see cref="EngineTaskOrigin.LostItsAction"/>), so neither it nor its completion Action can be verified.</summary>
        internal bool LostItsAction { get; init; }
    }

    private sealed record Handed(RunCloseFinish Finish, Guid RightId, StoredCloseFinish? Row);

    private sealed class Counts
    {
        internal int Listed { get; set; }

        internal int HeldUp { get; set; }

        internal int BeforeStart { get; set; }

        internal int NoOutcome { get; set; }

        internal int NoOutcomeWithAction { get; set; }

        internal int ActionGone { get; set; }
    }

    private sealed class Look(Guid app, DateTimeOffset start, DateTimeOffset before, int most, ReleasesInForce releases)
    {
        internal Guid App { get; } = app;

        internal DateTimeOffset Start { get; } = start;

        internal DateTimeOffset Before { get; } = before;

        internal ReleasesInForce Releases { get; } = releases;

        internal HashSet<Guid> Seen { get; } = [];

        internal List<UnfinishedClose> Found { get; } = [];

        internal Counts Counts { get; } = new();

        internal bool LeftOut { get; set; }

        /// <summary>A part of the work that is no single close could not be read.</summary>
        internal bool PartNotRead { get; set; }

        /// <summary>New entries on the list take part in the number of a run: both are writes.</summary>
        internal bool HasRoom => Found.Count + Counts.Listed < most;
    }
}
