using System.Globalization;
using Microsoft.Extensions.Options;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.Findings;
using Sprk.Bff.Api.Services.SystemAlerts;
using Column = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckColumns;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;

/// <summary>What one tick of the check did. Ids, codes, dates and counts only (ADR-015).</summary>
/// <param name="Code">How the tick ended: one of <see cref="RenewalTickCodes"/>.</param>
internal sealed record RenewalCheckRun(string Code)
{
    /// <summary>The tick did what it had to, and nothing is waiting to be asked again.</summary>
    public bool Success => ToAskAgain == 0 && Started?.Fault is null && RenewalTickCodes.Good.Contains(Code);

    /// <summary>The type of the fault that ended the tick.</summary>
    public string? Fault { get; init; }

    /// <summary>The state of the pass as it is stored; null when it was not read or there is none.</summary>
    public RenewalPassState? State { get; init; }

    /// <summary>The rights and the open Tasks this tick asked.</summary>
    public int RightsAsked { get; init; }

    public int TasksAsked { get; init; }

    /// <summary>The rights that could not be checked and that the next tick asks again.</summary>
    public int ToAskAgain { get; init; }

    /// <summary>What was decided for the slots of the rights asked, by kind (task 405o); null when the tick decides nothing.</summary>
    public IReadOnlyDictionary<RenewalStartKind, int>? Starts { get; init; }

    /// <summary>What was started (task 405o); null when the tick did not get to it, or starts nothing.</summary>
    public RenewalStartCounts? Started { get; init; }

    /// <summary>Whether the start of sealing was read; null when the tick did not get to it.</summary>
    public bool? SealStartRead { get; init; }

    /// <summary>The recorded start of sealing; null when none that is valid is recorded.</summary>
    public DateTimeOffset? SealStart { get; init; }

    /// <summary>It is not the one the check saw last.</summary>
    public bool SealStartChanged { get; init; }
}

/// <summary>The stable codes of how a tick ended.</summary>
internal static class RenewalTickCodes
{
    /// <summary>The mode is Off: nothing was read.</summary>
    internal const string Off = "renewal_check.off";

    /// <summary>Another application identity wrote the engine's rows: the check stops until that is settled.</summary>
    internal const string IdentityChanged = "renewal_check.identity_changed";

    internal const string IdentityUnknown = "renewal_check.identity_unknown";

    /// <summary>Today's pass is done, or today's start has not come yet.</summary>
    internal const string NothingDue = "renewal_check.nothing_due";

    /// <summary>No release is in force, or it cannot be loaded now.</summary>
    internal const string NoRelease = "renewal_check.no_release";

    /// <summary>The state of the pass was changed by another writer; this tick wrote nothing over it.</summary>
    internal const string StateConflict = "renewal_check.state_conflict";

    /// <summary>A read or a write faulted.</summary>
    internal const string Faulted = "renewal_check.faulted";

    /// <summary>The pass goes on with the next tick.</summary>
    internal const string InProgress = "renewal_check.in_progress";

    /// <summary>This tick completed the pass.</summary>
    internal const string Completed = "renewal_check.completed";

    internal static readonly IReadOnlySet<string> Good = new HashSet<string>(StringComparer.Ordinal) { Off, NothingDue, InProgress, Completed };
}

/// <summary>
/// spaarke-rules-engine-r1 task 405l: one tick of the daily renewal check. It opens the day's pass or goes on with the open one, walks over the rights
/// (<see cref="RenewalCheckService"/>) and then over all open engine Tasks, and keeps the state of the pass after every page. It writes only
/// <c>sprk_renewalcheck</c>; in mode Raise, with <c>Rules:IpRenewals:Enabled</c>, it also has the Tasks that show the findings kept (<see cref="RenewalFindingTasks"/>) and the missing
/// evaluations started (<see cref="RenewalCheckStarter"/>), and raises the system alerts about a complete pass.
/// </summary>
/// <remarks>
/// <para><b>When.</b> The first tick at or after the daily start (UTC) opens a pass, unless one that started since then is there. An open pass is always gone on with, also past the
/// next daily start: every right is then checked in every pass, and the next pass opens on the tick after this one ends. When a finding was first seen is kept on the finding,
/// so it does not depend on either.</para>
/// <para><b>One release for a pass.</b> When another release is in force than the one the open pass began with, the pass starts again from the beginning, with its own start; the
/// run-state row names the release it uses.</para>
/// <para><b>A right that could not be checked</b> is asked again by the next tick, once in a pass: then it was checked, or it is a finding, and no finding is asked again before the
/// next pass. The walk goes on meanwhile. The rights to ask again are the ones whose own row says so for this pass (<see cref="RenewalCheckStore.ReadNotCheckedAsync"/>), so no
/// instance has to remember them. The walk over the rights is done when every page was read and none is left to ask again.</para>
/// <para><b>The walk over the Tasks</b> begins then. It takes a Task that a finding of a right names already as that right's; every other one that is not verified gets one row
/// with its id and no right. What it did not see as not verified is cleared at its end.</para>
/// <para><b>The starts</b> (task 405o) are made by every tick once the walk over the rights is done, before the walk over the Tasks goes on, and also by the ticks between two passes. In an open pass
/// they have half of what is left of the tick's time, and the walk over the Tasks the rest; between two passes they have all of it. They change nothing of the pass.</para>
/// <para><b>The start of sealing</b> is asked once in each tick. While it cannot be read the second walk waits, at most <see cref="SealStartPatience"/>; it then goes on, names no
/// Task without a seal, and the pass says that not every seal was checked.</para>
/// <para><b>System alerts</b> (task 405m). Raised after the state of a complete pass is kept, with the pass's own id (<see cref="PassIdOf"/>) and no other. They change neither the pass
/// nor the result of the tick. What a "look" alert stands for, and every count, is in the log line with the same id (<see cref="RenewalCheckEvents.PassAlerts"/>).</para>
/// <para><b>The close records</b> (task 405o) that hold a start are read once at the end of the pass, before it is kept (<see cref="RunRecorder.LookAtCloseChoicesAsync"/>): one that cannot be used is
/// a case of the "look" alert, whether or not its right has anything to start, and each is named in the log (<see cref="RenewalCheckEvents.CloseRecords"/>). When they cannot be read the tick ends and
/// the next one ends the pass; a pass that does not end has its own alert (<see cref="RenewalCheckLateness"/>).</para>
/// <para><b>A right that could not be checked for long</b> is a case of the "look" alert too: since <see cref="NotCheckedIsShownAfter"/>, counted from the first pass that could not check it to one
/// complete check of it, or at once when what the check remembers of it cannot be read or written. However many they are, it is one alert, and the log has their number and the first
/// <see cref="RightsNamed"/> of them (<see cref="RenewalCheckEvents.RightsNotChecked"/>), also in a mode that raises no alert. A right whose family is not known has a finding of its own and is not counted,
/// and the days without the family do not count for another reason either. When the number of rights that are in no row can't be read, that is a case as well.</para>
/// <para><b>What is left out</b> of the check or of the findings, one period at a time, is in the log with its right (<see cref="RenewalCheckEvents.LeftOut"/>).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="RenewalCheckService"/> checks one page; <c>MissSweepService</c> is the same shape for another
/// sweep. (2) Extension: the page service has no state between pages, which its own tests hold, and a job type decides nothing (ADR-036). (3) Cost of doing nothing: no pass opens,
/// goes on or ends, and nothing calls the page service.</para>
/// </remarks>
internal sealed class RenewalCheckSweep
{
    /// <summary>A tick begins no new page after this long. The one it is at ends normally.</summary>
    internal static readonly TimeSpan TickBudget = TimeSpan.FromMinutes(10);

    /// <summary>How long the walk over the Tasks waits, from the end of the walk over the rights, for a start of sealing that cannot be read.</summary>
    internal static readonly TimeSpan SealStartPatience = TimeSpan.FromHours(1);

    internal const int RightsPerPage = 50;

    /// <summary>How long a right may be without a complete check before an administrator looks at it, in days of the passes.</summary>
    internal static readonly TimeSpan NotCheckedIsShownAfter = TimeSpan.FromDays(3);

    internal const int TasksPerPage = 200;

    /// <summary>The most close records that one line of the log names.</summary>
    internal const int RecordsPerLine = 50;

    /// <summary>The most rights that could not be checked that the log names for a pass.</summary>
    internal const int RightsNamed = 50;

    private readonly IGenericEntityService _dataverse;
    private readonly RenewalCheckIdentity _identity;
    private readonly RenewalCheckStore _store;
    private readonly RenewalCheckReader _reader;
    private readonly RenewalCheckService _service;
    private readonly RenewalFindingTasks _findingTasks;
    private readonly RenewalStartActions _startActions;
    private readonly RenewalCheckStarter _starter;
    private readonly RunRecorder _runs;
    private readonly OfficeReleaseLoad _load;
    private readonly SystemAlertService _alerts;
    private readonly RenewalCheckOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<RenewalCheckSweep> _logger;

    public RenewalCheckSweep(
        IGenericEntityService dataverse, RenewalCheckIdentity identity, RenewalCheckStore store, RenewalCheckReader reader, RenewalCheckService service,
        RenewalFindingTasks findingTasks, RenewalStartActions startActions, RenewalCheckStarter starter, RunRecorder runs, OfficeReleaseLoad load, SystemAlertService alerts,
        IOptions<RenewalCheckOptions> options, TimeProvider clock, ILogger<RenewalCheckSweep> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _identity = identity ?? throw new ArgumentNullException(nameof(identity));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _findingTasks = findingTasks ?? throw new ArgumentNullException(nameof(findingTasks));
        _startActions = startActions ?? throw new ArgumentNullException(nameof(startActions));
        _starter = starter ?? throw new ArgumentNullException(nameof(starter));
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _alerts = alerts ?? throw new ArgumentNullException(nameof(alerts));
        _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>One tick. A fault ends it with <see cref="RenewalTickCodes.Faulted"/>; only the caller's own cancellation is thrown.</summary>
    /// <param name="caller">The background run to read the facts as, made by the job.</param>
    /// <param name="correlationId">The run's correlation id, for the log.</param>
    /// <param name="ct">The caller's cancellation. What was recorded before it stays.</param>
    internal async Task<RenewalCheckRun> RunAsync(FactCaller caller, string correlationId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var mode = RenewalCheckOptions.ModeOf(_options.Mode) ?? RenewalCheckMode.Off;
        if (mode == RenewalCheckMode.Off)
            return new RenewalCheckRun(RenewalTickCodes.Off);

        var started = _clock.GetUtcNow();
        var identity = await _identity.AskAsync(ct).ConfigureAwait(false);
        if (identity.State != RenewalIdentityState.NotChanged)
            return new RenewalCheckRun(identity.State == RenewalIdentityState.Changed ? RenewalTickCodes.IdentityChanged : RenewalTickCodes.IdentityUnknown);

        var tick = new Tick(this, identity, caller, mode, started, correlationId, ct);
        RenewalCheckRun run;
        try
        {
            run = tick.Result(await tick.WorkAsync().ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(RenewalCheckEvents.TickEnded, "[RENEWAL-CHECK] The tick ended before its work was done ({ExceptionType}); the next one goes on: correlation {CorrelationId}.",
                ex.GetType().Name, correlationId);
            run = tick.Result(RenewalTickCodes.Faulted) with { Fault = ex.GetType().Name };
        }
        finally
        {
            tick.SayLeftOut();
        }

        _logger.LogInformation(
            "[RENEWAL-CHECK] Tick {Code}: {Rights} rights and {Tasks} Tasks asked, {ToAskAgain} rights to ask again, slots by decision: {Starts}, evaluations started: {Started}, " +
            "pass started {PassStartedOn}, ended {PassEndedOn}: correlation {CorrelationId}.",
            run.Code, run.RightsAsked, run.TasksAsked, run.ToAskAgain, TextOf(run.Starts), TextOf(run.Started), run.State?.PassStartedOn, run.State?.PassEndedOn, correlationId);
        return run;
    }

    /// <summary>The id of a pass, for its alerts and its log line: made from its start, which no other pass has.</summary>
    internal static string PassIdOf(DateTimeOffset passStartedOn) => $"renewal-check-{Column.InstantCode(passStartedOn)}";

    /// <summary>The counts by kind of decision, in one order; "not decided" when the tick decides nothing.</summary>
    private static string TextOf(IReadOnlyDictionary<RenewalStartKind, int>? starts) =>
        starts is null ? "not decided" : string.Join(", ", Enum.GetValues<RenewalStartKind>().Select(k => $"{k}={starts.GetValueOrDefault(k)}"));

    private static string TextOf(RenewalStartCounts? made) => made is null
        ? "not asked"
        : $"Evaluate={made.Evaluate}, Resend={made.Resend}, CheckPass={made.CheckPass}, Waiting={made.Waiting}, Running={made.Running}, ChangedSince={made.ChangedSince}, "
          + $"NotReadable={made.NotReadable}, NotKept={made.NotKept}, Faulted={made.Faulted}";

    /// <summary>One tick's work. <see cref="_state"/> is what the pass has so far; <see cref="_stored"/> is what is kept of it.</summary>
    private sealed class Tick(RenewalCheckSweep sweep, RenewalIdentityAnswer identity, FactCaller caller, RenewalCheckMode mode, DateTimeOffset started, string correlationId, CancellationToken ct)
    {
        private readonly RenewalCheckStore _store = sweep._store;
        private RenewalPassStateRead _stored = new(null, new RenewalCheckRows([]));
        private RenewalPassState _state = null!;
        private RenewalTaskSealCheck? _seal;
        private RenewalCheckTick? _tick;
        private bool _sealStartChanged;
        private readonly HashSet<(RenewalCheckKey Right, int? Period)> _dueSoon = [];
        private readonly Dictionary<RenewalStartKind, int> _starts = [];
        private RenewalStartCounts? _started;
        private CloseChoiceLook? _closeRecords;
        private IReadOnlyList<RenewalNotChecked> _notChecked = [];
        private int _rightsAsked;
        private int _tasksAsked;
        private int _toAskAgain;

        /// <summary>By right, what this tick left out of it: each entry with its period, where it has one, and why.</summary>
        private readonly SortedDictionary<Guid, IReadOnlyList<(string Code, int? Period)>> _leftOut = [];

        /// <summary>What a page is run with: the same for all of them, but for the alert, which may open during the pass.</summary>
        private RenewalCheckTick Page => _tick! with { MissingSealAlertOpen = _state.MissingSealAlertRaised };

        private DateTimeOffset Now => sweep._clock.GetUtcNow();

        private bool HasTime => TimeLeft > TimeSpan.Zero;

        private TimeSpan TimeLeft => TickBudget - (Now - started);

        internal RenewalCheckRun Result(string code) => new(code)
        {
            State = _stored.State,
            RightsAsked = _rightsAsked,
            TasksAsked = _tasksAsked,
            ToAskAgain = _toAskAgain,
            Starts = _tick?.StartActions is null ? null : _starts,
            Started = _started,
            SealStartRead = _seal?.StartIsKnown,
            SealStart = _seal?.StartedOn,
            SealStartChanged = _sealStartChanged,
        };

        internal async Task<string> WorkAsync()
        {
            _stored = await _store.ReadRunStateAsync(identity, ct).ConfigureAwait(false);
            if (!IsOpen(_stored.State) && !IsDue(_stored.State))
            {
                if (_stored.State is { Rights.DoneOn: not null } ended)
                    await StartAsync(TimeLeft, async () => await LoadAsync().ConfigureAwait(false) is { } inForce ? TickOf(inForce, ended.PassStartedOn) : null).ConfigureAwait(false);
                return RenewalTickCodes.NothingDue;
            }

            if (await LoadAsync().ConfigureAwait(false) is not { } release)
                return RenewalTickCodes.NoRelease;

            await TakeUpAsync(release.Key.ReleaseId).ConfigureAwait(false);
            _tick = TickOf(release, _state.PassStartedOn);
            if (!await SaveAsync().ConfigureAwait(false))
                return RenewalTickCodes.StateConflict;

            if (_state.Rights.DoneOn is null && !await WalkRightsAsync().ConfigureAwait(false))
                return RenewalTickCodes.StateConflict;
            if (_state.Rights.DoneOn is not null)
                await StartAsync(TimeLeft / 2, () => Task.FromResult<RenewalCheckTick?>(Page)).ConfigureAwait(false);
            if (_state.Rights.DoneOn is not { } rightsDone || !HasTime || (!_seal!.StartIsKnown && Now - rightsDone < SealStartPatience))
                return RenewalTickCodes.InProgress;
            return await WalkTasksAsync().ConfigureAwait(false);
        }

        private bool Raises => mode == RenewalCheckMode.Raise && sweep._findingTasks.IsOn;

        /// <summary>The release in force, with the start of sealing asked; null when there is none or it cannot be loaded now.</summary>
        private async Task<CompiledRuleIndex?> LoadAsync()
        {
            if (await sweep._load(ct).ConfigureAwait(false) is not { State: RuleStoreLoadState.Loaded, Index: { } release })
                return null;
            _seal = await RenewalTaskSealCheck.ForTickAsync(sweep._dataverse, identity, sweep._logger, ct).ConfigureAwait(false);
            return release;
        }

        private RenewalCheckTick TickOf(CompiledRuleIndex release, DateTimeOffset passStartedOn) => new(release, identity, _seal!, caller, passStartedOn)
        {
            FindingTasks = Raises ? sweep._findingTasks : null,
            StartActions = Raises ? sweep._startActions : null,
        };

        /// <summary>The starts that are due. They are made in no other mode than Raise, and never while the switch of the renewals is off.</summary>
        private async Task StartAsync(TimeSpan time, Func<Task<RenewalCheckTick?>> tickOf)
        {
            if (Raises)
                _started = await sweep._starter.RunAsync(tickOf, identity, sweep._options.MaxStartsPerTick, time, correlationId, ct).ConfigureAwait(false);
        }

        // ── The pass ──

        private static bool IsOpen(RenewalPassState? state) => state is { PassEndedOn: null };

        /// <summary>Today's start has come, and no pass started since then.</summary>
        private bool IsDue(RenewalPassState? state)
        {
            var start = RenewalCheckOptions.DailyStartOf(sweep._options.DailyStartUtc) ?? throw new InvalidOperationException("The daily start of the renewal check is not a time of day.");
            var today = new DateTimeOffset(DateOnly.FromDateTime(started.UtcDateTime).ToDateTime(start), TimeSpan.Zero);
            return started >= today && !(state?.PassStartedOn >= today);
        }

        /// <summary>The open pass when it began with this release, else a new one, which keeps the first try of a pass that did not end.</summary>
        private async Task TakeUpAsync(string releaseId)
        {
            var before = _stored.State;
            if (IsOpen(before) && before!.ReleaseId != releaseId)
                await SayRowsNotOwnAsync(before).ConfigureAwait(false);

            _state = IsOpen(before) && before!.ReleaseId == releaseId ? before : new RenewalPassState
            {
                PassStartedOn = Column.ToSecond(started),
                FirstTryOn = IsOpen(before) ? before!.FirstTryOn ?? before.PassStartedOn : Column.ToSecond(started),
                ReleaseId = releaseId,
                SealChecked = true,
                MissingSealAlertRaised = before?.MissingSealAlertRaised ?? false,
                SealStart = before?.SealStart,
                RightsNotKept = before?.OtherReason is null ? 0 : null,
                OtherReason = before?.OtherReason,
            };

            // A row of the state that is not this application's own is replaced by the write that follows.
            var notOwn = _stored.Rows.ById.Values.Where(r => !r.Used).ToList();
            var replaced = notOwn.Count(r => r.Integrity is RunIntegrity.ForeignCreated or RunIntegrity.ForeignModified && (r.Id == Column.RunStateId || r.Key is not null));
            var sealStart = _seal!.StartedOn is { } start ? Column.ToSecond(start) : _state.SealStart;
            _sealStartChanged = _state.SealStart is not null && _state.SealStart != sealStart;
            if (_sealStartChanged)
            {
                sweep._logger.LogWarning(RenewalCheckEvents.SealStartChanged, "[RENEWAL-CHECK] The recorded start of sealing is {SealStart}; the check saw {SeenLast} last.",
                    Column.InstantCode(sealStart), Column.InstantCode(_state.SealStart));
            }

            _state = _state with { Mode = mode, SealStart = sealStart, Counts = _state.Counts with { RowsIgnored = _state.Counts.RowsIgnored + notOwn.Count, RowsReplaced = _state.Counts.RowsReplaced + replaced } };
        }

        private bool IsOverTheThreshold(RenewalPassCounts counts) => counts.MissingSeals > sweep._options.MissingSealAlertThreshold;

        /// <summary>Keeps the state, with the alert about missing seals as it stands by now. False: another writer changed it, or it cannot be told who did; the tick ends.</summary>
        private async Task<bool> SaveAsync()
        {
            var wasOpen = _stored.State?.MissingSealAlertRaised ?? false;
            _state = _state with { MissingSealAlertRaised = IsOverTheThreshold(_state.Counts) || (_state.MissingSealAlertRaised && !_state.IsComplete) };
            var write = await _store.WriteRunStateAsync(_state, _stored, identity, ct).ConfigureAwait(false);
            if (write.IsKept && _state.MissingSealAlertRaised && !wasOpen)
            {
                sweep._logger.LogWarning(RenewalCheckEvents.MissingSeals,
                    "[RENEWAL-CHECK] More than {Threshold} engine Tasks have no seal: {MadeBeforeSeal} made before the seal, {HasNoSeal} without one, {DueSoon} periods due soon, {NoPeriod} with no known period, pass complete: {Complete}.",
                    sweep._options.MissingSealAlertThreshold, _state.Counts.MadeBeforeSeal, _state.Counts.HasNoSeal, _state.Counts.MissingSealDueSoon, _state.Counts.MissingSealNoPeriod, _state.IsComplete);
            }

            if (write.IsKept)
            {
                if (_state.PassEndedOn is not null)
                    await AlertAsync().ConfigureAwait(false); // From what was just written: the read that follows can fail, and no later tick would say it.
                _stored = await _store.ReadRunStateAsync(identity, ct).ConfigureAwait(false);
                if (_stored.State is { } now && now.PassStartedOn == _state.PassStartedOn && now.Rights.Position == _state.Rights.Position && now.Tasks.Position == _state.Tasks.Position
                    && now.Counts == _state.Counts && now.RightsNotKept == _state.RightsNotKept)
                {
                    return true;
                }
            }

            sweep._logger.LogWarning(RenewalCheckEvents.TickEnded, "[RENEWAL-CHECK] The state of the pass was changed by another writer ({Outcome}); the next tick reads it again.", write.Outcome);
            return false;
        }

        /// <summary>One log entry for a pass, when any row of the check's table was not this application's own.</summary>
        private async Task SayRowsNotOwnAsync(RenewalPassState pass)
        {
            if (pass.Counts is { RowsIgnored: 0, RowsReplaced: 0 })
                return;
            var rows = await _store.ReadRowsNotOwnAsync(pass.PassStartedOn, identity, ct).ConfigureAwait(false);
            sweep._logger.LogWarning(RenewalCheckEvents.RowsNotOwn,
                "[RENEWAL-CHECK] In the pass of {PassStartedOn} {Ignored} rows were not this application's own and were not used, and {Replaced} were replaced. Replaced: {ReplacedRows}. Still not its own: {RowsLeft}.",
                Column.InstantCode(pass.PassStartedOn), pass.Counts.RowsIgnored, pass.Counts.RowsReplaced, string.Join(", ", rows.Replaced), string.Join(", ", rows.Left));
        }

        // ── The rights ──

        /// <summary>The rights to ask again, then the pages after the position. False: the state could not be kept.</summary>
        private async Task<bool> WalkRightsAsync()
        {
            var next = await sweep._reader.ReadPageAsync(_state.Rights.Position, RightsPerPage, ct).ConfigureAwait(false);

            // A right of the next page is asked there: it was recorded by a tick that did not get to keep its position, so it is not counted yet.
            var failedOnce = (await _store.ReadNotCheckedAsync(_state.PassStartedOn, identity, ct).ConfigureAwait(false)).Where(r => r.FindingSince is null).Select(r => r.RightId);
            var asked = new HashSet<Guid>();
            foreach (var again in failedOnce.Except(next).Chunk(RightsPerPage))
            {
                if (!HasTime)
                    break;
                asked.UnionWith(again);
                if (!await AskAgainAsync(again).ConfigureAwait(false))
                    return false;
            }

            var notKept = new List<Guid>();
            while (next.Count > 0 && HasTime)
            {
                var page = await sweep._service.CheckPageAsync(next, Page, ct).ConfigureAwait(false);
                _rightsAsked += next.Count;
                var ofNoRow = NotKeptOf(page);
                notKept.AddRange(ofNoRow);
                Take(page, page.Counts);
                _state = _state with { Rights = new RenewalWalk(next[^1], null), RightsNotKept = _state.RightsNotKept + ofNoRow.Count };
                if (!await SaveAsync().ConfigureAwait(false))
                    return false;
                next = await sweep._reader.ReadPageAsync(_state.Rights.Position, RightsPerPage, ct).ConfigureAwait(false);
            }

            // That these could not be checked is in no row, so no later tick could find them.
            foreach (var again in notKept.ToList().Chunk(RightsPerPage))
            {
                if (HasTime && !await AskAgainAsync(again, notKept).ConfigureAwait(false))
                    return false;
            }

            if (notKept.Count > 0)
            {
                sweep._logger.LogError(RenewalCheckEvents.RightsNotChecked, "[RENEWAL-CHECK] The pass {PassId} could not read or write what it remembers of {Count} rights, the first of them: {Rights}.",
                    PassIdOf(_state.PassStartedOn), notKept.Count, string.Join(", ", notKept.Take(RightsNamed).Select(id => id.ToString("D"))));
            }

            // A right that this tick asked again and that still has no finding could not be recorded. It is counted, and the walk does not wait for it.
            var notChecked = await _store.ReadNotCheckedAsync(_state.PassStartedOn, identity, ct).ConfigureAwait(false);
            _toAskAgain = notChecked.Count(r => r.FindingSince is null && !asked.Contains(r.RightId));
            _state = _state with
            {
                OldestUncheckedRight = notChecked.Count == 0 ? null : notChecked.OrderBy(r => r.FindingSince ?? DateTimeOffset.MaxValue).ThenBy(r => r.RightId).First().RightId,
                Rights = _state.Rights with { DoneOn = next.Count == 0 && _toAskAgain == 0 ? Now : null },
            };
            return await SaveAsync().ConfigureAwait(false);
        }

        /// <summary>The rights of a page that could not be checked and of which that is not kept.</summary>
        private static List<Guid> NotKeptOf(RenewalPageResult page) => [.. page.Rights.Where(r => r.Code is not null && !r.CodeIsKept).Select(r => r.RightId)];

        /// <summary>Asks rights that are counted as "could not check" again: each is taken from that count and counted by what it gives now.</summary>
        /// <param name="rights">The rights.</param>
        /// <param name="notKept">The rights that are in no row, when these are of them: one of which something is kept now is taken out.</param>
        private async Task<bool> AskAgainAsync(IReadOnlyList<Guid> rights, List<Guid>? notKept = null)
        {
            var page = await sweep._service.CheckPageAsync(rights, Page, ct).ConfigureAwait(false);
            _rightsAsked += rights.Count;
            var before = _state.Counts with { CouldNotCheck = Math.Max(0, _state.Counts.CouldNotCheck - rights.Count) };
            var left = NotKeptOf(page);
            var kept = notKept?.RemoveAll(id => rights.Contains(id) && !left.Contains(id)) ?? 0;
            _state = _state with { Counts = before, RightsNotKept = _state.RightsNotKept - kept };

            // The rows that were not used were counted when the right was asked first, unless what is remembered of it could not be read then.
            Take(page, page.Counts with { RowsIgnored = 0 });
            return await SaveAsync().ConfigureAwait(false);
        }

        private void Take(RenewalPageResult page, RenewalPassCounts counts)
        {
            foreach (var right in page.Rights)
                _leftOut[right.RightId] = LeftOutOf(right); // A right that is asked again is said as it was found last.
            foreach (var decided in page.Rights.SelectMany(r => r.Slots).Select(s => s.Start).OfType<RenewalStartDecision>())
                _starts[decided.Kind] = _starts.GetValueOrDefault(decided.Kind) + 1;
            var offices = new Dictionary<string, int>(_state.NoRuleByOffice, StringComparer.Ordinal);
            foreach (var (office, count) in page.NoRuleByOffice)
                offices[office] = offices.GetValueOrDefault(office) + count;
            _state = _state with { Counts = _state.Counts.Plus(counts), NoRuleByOffice = offices, MissingSealEarliestDue = Earliest(_state.MissingSealEarliestDue, page.MissingSealEarliestDue) };
        }

        private static IReadOnlyList<(string Code, int? Period)> LeftOutOf(RenewalRightResult right) =>
        [
            .. right.Slots.Where(s => s.State == RenewalOwnCodes.CouldNotCheck && s.Reason is { } reason && RenewalServiceReasons.OfOnePeriod.Contains(reason)).Select(s => (s.Reason!, s.Period)),
            .. right.LeftOut.Select(l => (l.Why == IpRenewalKept.LaterPeriod ? "later_period" : "left_behind", (int?)l.Period)),
        ];

        /// <summary>
        /// Says what this tick left out, however it ended: the number of periods for each reason, and each right with them, in as many lines as it takes. A pass of several ticks has the lines of each, all with
        /// the id of the pass.
        /// </summary>
        internal void SayLeftOut()
        {
            var all = _leftOut.SelectMany(r => r.Value.Select(l => (Right: r.Key, l.Code, l.Period))).ToList();
            var counts = string.Join(", ", all.GroupBy(l => l.Code, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key}={g.Count()}"));
            foreach (var part in all.Chunk(RightsNamed))
            {
                sweep._logger.LogInformation(RenewalCheckEvents.LeftOut, "[RENEWAL-CHECK] A tick of the pass {PassId} left out {Count} periods ({Counts}): {Rights}.",
                    PassIdOf(_state.PassStartedOn), all.Count, counts, string.Join(", ", part.Select(l => $"{l.Right:D} ({l.Code}, period {l.Period?.ToString(CultureInfo.InvariantCulture) ?? "not known"})")));
            }
        }

        private static LocalDate? Earliest(LocalDate? a, LocalDate? b) => new[] { a, b }.Min();

        // ── The open engine Tasks ──

        private async Task<string> WalkTasksAsync()
        {
            var notChecked = (await _store.ReadNotCheckedAsync(_state.PassStartedOn, identity, ct).ConfigureAwait(false)).Select(r => r.RightId).ToHashSet();
            while (HasTime)
            {
                var page = await sweep._reader.ReadOpenTasksAsync(_state.Tasks.Position, TasksPerPage, identity, _seal!, ct).ConfigureAwait(false);
                if (page.Count == 0)
                    return await EndAsync().ConfigureAwait(false);

                _tasksAsked += page.Count;
                await TakeAsync([.. page.Where(t => t.Seal is not (null or RenewalSealState.Verified))], notChecked).ConfigureAwait(false);
                _state = _state with { Tasks = new RenewalWalk(page[^1].TaskId, null) };
                if (!await SaveAsync().ConfigureAwait(false))
                    return RenewalTickCodes.StateConflict;
            }

            return RenewalTickCodes.InProgress;
        }

        /// <summary>Records and counts the Tasks of a page that are not verified. <paramref name="notChecked"/>: the rights whose own findings this pass did not count.</summary>
        private async Task TakeAsync(IReadOnlyList<RenewalOpenTask> tasks, IReadOnlySet<Guid> notChecked)
        {
            if (tasks.Count == 0)
                return;
            var rows = await _store.ReadOfTasksAsync([.. tasks.Select(t => t.TaskId)], identity, ct).ConfigureAwait(false);
            var ofRights = rows.SealFindings();
            var today = LocalDate.FromDateTime(Now.UtcDateTime);
            var counts = new RenewalPassCounts { RowsIgnored = rows.ById.Values.Count(r => !r.Used && r.Kind == RenewalCheckRowKind.TaskFinding) };
            var seen = new List<RenewalTaskSeen>();
            foreach (var task in tasks)
            {
                var code = CodeOf(task.Seal);
                var finding = ofRights[task.TaskId].FirstOrDefault();
                if (code is null)
                    _state = _state with { SealChecked = false };
                if (finding is null)
                    seen.Add(new RenewalTaskSeen(task.TaskId, code));
                if (code is null || (finding is not null && !notChecked.Contains(finding.Key.RightId)))
                    continue;

                var missing = RenewalMissingSeal.Is(code);
                counts = counts.Plus(new RenewalPassCounts
                {
                    SealMismatch = missing ? 0 : 1,
                    MadeBeforeSeal = code == RenewalCheckCodes.TaskMadeBeforeSeal ? 1 : 0,
                    HasNoSeal = code == RenewalCheckCodes.TaskHasNoSeal ? 1 : 0,
                    MissingSealNoPeriod = missing && finding is null ? 1 : 0,
                    MissingSealDueSoon = missing && finding?.IsDueSoon(today) == true && _dueSoon.Add((finding.Key, finding.Period)) ? 1 : 0,
                    ToShow = finding is null ? 1 : 0,
                });
                if (missing)
                    _state = _state with { MissingSealEarliestDue = Earliest(_state.MissingSealEarliestDue, finding?.DueDate) };
            }

            var replaced = await KeepAsync(seen, rows, (some, read) => _store.RecordTasksAsync(some, _state.PassStartedOn, read, identity, ct), s => s.TaskId).ConfigureAwait(false);
            _state = _state with { Counts = _state.Counts.Plus(counts with { RowsReplaced = replaced }) };
        }

        private static string? CodeOf(RenewalSealState? seal) => seal switch
        {
            RenewalSealState.Mismatch => RenewalCheckCodes.TaskChangedOutside,
            RenewalSealState.MadeBeforeSeal => RenewalCheckCodes.TaskMadeBeforeSeal,
            RenewalSealState.HasNoSeal => RenewalCheckCodes.TaskHasNoSeal,
            _ => null,
        };

        /// <summary>Clears what this walk did not see and ends the pass.</summary>
        private async Task<string> EndAsync()
        {
            // First, so that a fault leaves all that follows to the next tick.
            _closeRecords = _tick!.FindingTasks is not null ? await sweep._runs.LookAtCloseChoicesAsync(ct).ConfigureAwait(false) : null;
            _notChecked = [.. (await _store.ReadNotCheckedAsync(_state.PassStartedOn, identity, ct).ConfigureAwait(false)).Where(IsNotCheckedForLong).OrderBy(r => r.Since).ThenBy(r => r.RightId)];
            var gone = await _store.ReadTasksNotSeenAsync(_state.PassStartedOn, identity, ct).ConfigureAwait(false);
            var replaced = 0;
            foreach (var some in gone.ById.Values.OrderBy(r => r.Id).Chunk(TasksPerPage))
                replaced += await KeepAsync(some, gone, (rows, read) => _store.ClearTasksAsync(rows, read, identity, ct), r => Column.IdIn(r.Row, Column.TaskId)!.Value).ConfigureAwait(false);

            var now = Now;
            _state = _state with
            {
                Tasks = _state.Tasks with { DoneOn = now },
                PassEndedOn = now,
                FirstTryOn = null,
                Counts = _state.Counts with { RowsIgnored = _state.Counts.RowsIgnored + gone.NotUsed.Count, RowsReplaced = _state.Counts.RowsReplaced + replaced },
            };
            if (!await SaveAsync().ConfigureAwait(false))
                return RenewalTickCodes.StateConflict;
            await SayRowsNotOwnAsync(_state).ConfigureAwait(false);
            return RenewalTickCodes.Completed;
        }

        /// <summary>
        /// The pass could not check the right, as the one before it and so on since <see cref="NotCheckedIsShownAfter"/>, or at all because what it found about the right could not be
        /// recorded: the code says so, or the right was asked twice and the second answer is in no finding. One of which not even that is kept is in <see cref="RenewalPassState.RightsNotKept"/>.
        /// </summary>
        private bool IsNotCheckedForLong(RenewalNotChecked right) => right.Reason != RenewalReadCodes.FamilyNotFound
            && (right.Reason == RenewalServiceReasons.NotRecorded || right.FindingSince is null
                || (right.Since is { } since && _state.PassStartedOn.UtcDateTime.Date - since.UtcDateTime.Date >= NotCheckedIsShownAfter));

        /// <summary>
        /// The system alerts about the pass, which is complete and kept. Only when it raises findings; the rights it could not check are in the log in every mode. A call to the alerts never throws.
        /// <para>"Look" is raised once, whatever and however much there is to look at, and never closed here: a person does that. A finding Task that no owner was given for is a case of it
        /// (<see cref="RenewalCheckEvents.FindingTaskNotDone"/> names the right and the code of the answer); the next pass asks for an owner again. "Unassigned" has the number of open finding Tasks
        /// that nobody is assigned to. It is closed at none, but only by a pass that checked every right and whose counts of finding Tasks not done, not its own and without an owner are 0, as such a Task may be one of them.</para>
        /// </summary>
        private async Task AlertAsync()
        {
            var pass = PassIdOf(_state.PassStartedOn);
            var notChecked = _notChecked.Count + (_state.RightsNotKept ?? 0);
            SayNotChecked(notChecked, pass);
            if (_tick!.FindingTasks is null)
                return;

            var counts = _state.Counts;
            var seals = IsOverTheThreshold(counts);
            var closes = _closeRecords ?? throw new InvalidOperationException("The close records were not looked at before the end of the pass.");
            var look = seals || counts.RowsReplaced > 0 || closes.IsNeeded || counts.FindingTasksWithoutOwner > 0 || notChecked > 0 || _state.RightsNotKept is null;
            if (look || counts.FindingTasksUnassigned > 0)
            {
                sweep._logger.LogWarning(RenewalCheckEvents.PassAlerts,
                    "[RENEWAL-CHECK] The complete pass {PassId} needs a look: {Look}. Tasks with no seal over the threshold: {SealCase} ({MadeBeforeSeal} made before the seal, {HasNoSeal} without one). "
                    + "Rows replaced: {ReplacedCase} ({RowsReplaced}). "
                    + "Close records not used: {CloseCase} ({NotTrusted} not trusted, {NotRead} not readable, more than are read: {More}). "
                    + "Finding Tasks not made, without an owner: {OwnerCase} ({WithoutOwner}). Rights not checked: {RightCase} ({NotChecked}). Finding Tasks assigned to nobody: {Unassigned} (in this pass {None} had nobody to name, {Refused} were refused, {NotAnswered} had no answer).",
                    pass, look, seals, counts.MadeBeforeSeal, counts.HasNoSeal, counts.RowsReplaced > 0, counts.RowsReplaced,
                    closes.IsNeeded, closes.NotTrusted.Count, closes.NotRead.Count, closes.More, counts.FindingTasksWithoutOwner > 0, counts.FindingTasksWithoutOwner, notChecked > 0 || _state.RightsNotKept is null, notChecked,
                    counts.FindingTasksUnassigned,
                    counts.FindingAssigneesNone, counts.FindingAssigneesRefused, counts.FindingAssigneesNotAnswered);
            }

            SayCloseRecords(closes, pass);
            if (look)
                await sweep._alerts.RaiseAsync(SystemAlertCode.RulesRenewalCheckLook, correlationId: pass, ct: ct).ConfigureAwait(false);
            if (counts.FindingTasksUnassigned > 0)
                await sweep._alerts.RaiseAsync(SystemAlertCode.RulesRenewalFindingsUnassigned, affected: counts.FindingTasksUnassigned, correlationId: pass, ct: ct).ConfigureAwait(false);
            else if (counts is { CouldNotCheck: 0, FindingTasksNotDone: 0, FindingTasksNotOwn: 0, FindingTasksWithoutOwner: 0 })
                await sweep._alerts.ResolveAsync(SystemAlertCode.RulesRenewalFindingsUnassigned, ct: ct).ConfigureAwait(false);
        }

        /// <summary>Says how many rights were not checked for long and names the first of them, each with why. Those that are in no row are in the number only; the tick that asked them named them.</summary>
        private void SayNotChecked(int count, string pass)
        {
            if (count == 0 && _state.RightsNotKept is not null)
                return;
            sweep._logger.LogError(RenewalCheckEvents.RightsNotChecked,
                "[RENEWAL-CHECK] The complete pass {PassId} could not check {Count} rights, for {Days} days or because it could not read or write what it remembers of them ({NotKept} are in no row). The first of them: {Rights}.",
                pass, count, NotCheckedIsShownAfter.Days, (object?)_state.RightsNotKept ?? "an unknown number",
                string.Join(", ", _notChecked.Take(RightsNamed).Select(r => $"{r.RightId:D} ({(r.FindingSince is null ? RenewalServiceReasons.NotRecorded : r.Reason)})")));
        }

        /// <summary>Names each close record that cannot be used, with the right it names, in as many lines as it takes: the one place where an administrator finds which they are.</summary>
        private void SayCloseRecords(CloseChoiceLook closes, string pass)
        {
            IReadOnlyList<string> records = [.. closes.NotTrusted.Select(r => $"{r.RecordId:D} (right {r.RightId:D})"), .. closes.NotRead.Select(id => $"{id:D} (right not readable)")];
            var parts = records.Chunk(RecordsPerLine).ToList();
            for (var i = 0; i < parts.Count; i++)
            {
                sweep._logger.LogError(RenewalCheckEvents.CloseRecords, "[RENEWAL-CHECK] The complete pass {PassId} cannot use {Count} close records, part {Part} of {Parts}: {Records}.",
                    pass, records.Count, i + 1, parts.Count, string.Join(", ", parts[i]));
            }

            if (closes.More)
                sweep._logger.LogError(RenewalCheckEvents.CloseRecords, "[RENEWAL-CHECK] The complete pass {PassId} found more close records than the {Read} that one pass reads.", pass, closes.Read);
        }

        /// <summary>
        /// One write for all of <paramref name="items"/>; when that is not kept, one for each, with its rows read again. One that is still not kept is logged and the walk goes on: the
        /// next pass asks again. Gives how many rows were replaced.
        /// </summary>
        private async Task<int> KeepAsync<T>(IReadOnlyCollection<T> items, RenewalCheckRows rows, Func<IReadOnlyCollection<T>, RenewalCheckRows, Task<RenewalWriteResult>> write, Func<T, Guid> taskOf)
        {
            var all = await write(items, rows).ConfigureAwait(false);
            if (all.IsKept)
                return all.Replaced.Count;

            var replaced = 0;
            foreach (var item in items)
            {
                var one = await write([item], await _store.ReadOfTasksAsync([taskOf(item)], identity, ct).ConfigureAwait(false)).ConfigureAwait(false);
                replaced += one.Replaced.Count;
                if (!one.IsKept)
                    sweep._logger.LogWarning(RenewalCheckEvents.NotRecorded, "[RENEWAL-CHECK] What was found about Task {TaskId} was not recorded ({Outcome}).", taskOf(item), one.Outcome);
            }

            return replaced;
        }
    }
}
