using NodaTime;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.Findings;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// spaarke-rules-engine-r1 task 405l: checks one page of rights. It reads what is remembered and what is there (<see cref="RenewalCheckReader"/>), compares the two for every slot
/// (<see cref="RenewalComparison"/>) and records what it found (<see cref="RenewalCheckStore"/>). It starts nothing and writes only <c>sprk_renewalcheck</c>. When the tick
/// brings <see cref="RenewalFindingTasks"/>, it hands it what was recorded of each right; when it brings <see cref="RenewalStartActions"/>, what each slot would start is recorded and in the
/// answer, for <see cref="RenewalCheckStarter"/>, which has one right decided again (<see cref="DecideAgainAsync"/>) before it starts anything.
/// </summary>
/// <remarks>
/// <para><b>Which slots.</b> The slots that are expected today; the slots the check has a row for and that are not expected any more, asked as "nothing is due", so that what was
/// remembered of them is said until it is settled and is then gone; the slots that are not expected, have no row and have a held item, asked the same way, so that the item is said
/// on the first check; and the right as a whole, with no slot, when none is expected, when a Task is in none of these slots, or
/// when there is a row for it. Each Task is compared once.</para>
/// <para><b>The standing decision.</b> What today's instruction decides of a period is compared with what the period's row holds and, once the runs are read, with the last plan that was
/// applied. Asked are the expected period and, where a slot expects nothing, the newest one that stands abandoned under an instruction (<see cref="RenewalCheckRight.OfAbandoned"/>).</para>
/// <para><b>The runs</b> are read once, for a right with any result but agreement or "nothing due", for one with a Task that is not verified and for one with an Action whose run
/// failed; the comparison is then asked again with them, and only its second answer is recorded.</para>
/// <para><b>Beside the comparison</b> stand the right's ended periods, the office zones of its open ones and its failed runs (<see cref="RenewalOwnCodes"/>), each said only where the
/// comparison does not say it. Nothing of them decides anything.</para>
/// <para><b>One right at a time.</b> A right that cannot be read, compared or recorded gets "could not check" with its code and the page goes on. Only the caller's own
/// cancellation, and a call that is wrong in itself, is thrown.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the reader, the comparison and the store, all used here; none of them calls another. (2) Extension:
/// the reader writes nothing and the store decides nothing, which their own tests hold. (3) Cost of doing nothing: the comparison has no caller and nothing is recorded.</para>
/// <para>Logs hold ids, counts and codes only (ADR-015). Registered in <c>RulesModule.RenewalCheck.cs</c>.</para>
/// </remarks>
internal sealed class RenewalCheckService
{
    private static readonly IReadOnlyDictionary<int, RenewalAttempt> NoAttempts = new Dictionary<int, RenewalAttempt>();

    private readonly RenewalCheckStore _store;
    private readonly RenewalCheckReader _reader;
    private readonly TimeProvider _clock;
    private readonly ILogger<RenewalCheckService> _logger;

    public RenewalCheckService(RenewalCheckStore store, RenewalCheckReader reader, TimeProvider clock, ILogger<RenewalCheckService> logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Checks <paramref name="rightIds"/>, at most <see cref="RenewalCheckReader.MaxRights"/>, and records the results. Every right has one entry in the answer.</summary>
    /// <param name="rightIds">The rights of the page. A right that is named twice is checked once.</param>
    /// <param name="tick">What the tick is run with.</param>
    /// <param name="ct">The caller's cancellation. What was recorded before it stays.</param>
    /// <exception cref="InvalidOperationException">The identity of the application is not confirmed: nothing is read.</exception>
    internal async Task<RenewalPageResult> CheckPageAsync(IReadOnlyCollection<Guid> rightIds, RenewalCheckTick tick, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rightIds);
        ArgumentNullException.ThrowIfNull(tick);
        _ = tick.Identity.Confirmed();
        var ids = rightIds.Distinct().ToList();
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ids.Count, RenewalCheckReader.MaxRights, nameof(rightIds));

        var page = new Page(LocalDate.FromDateTime(_clock.GetUtcNow().UtcDateTime));
        var remembered = await RememberedAsync(ids, tick, ct).ConfigureAwait(false);
        foreach (var rows in remembered.Values.OfType<RenewalCheckRows>().Distinct())
            page.NotUsed.AddRange(rows.NotUsed);

        // A right whose memory was not read is not read either: nothing could be recorded about it.
        var readable = ids.Where(id => remembered[id] is not null).ToList();
        var reads = (await _reader.ReadRightsAsync(readable, tick.Release, tick.Seal, tick.Caller, ct).ConfigureAwait(false)).ToDictionary(r => r.RightId);
        foreach (var id in ids)
        {
            page.Add(remembered[id] is { } stored
                ? await CheckAsync(reads[id], stored, tick, page, ct).ConfigureAwait(false)
                : new RenewalRightResult(id) { Code = RenewalServiceReasons.MemoryUnavailable });
        }

        return page.Result();
    }

    /// <summary>What is remembered of each right; null when it could not be read. Of a page where one right has too many rows the others are read all the same.</summary>
    private async Task<Dictionary<Guid, RenewalCheckRows?>> RememberedAsync(IReadOnlyList<Guid> ids, RenewalCheckTick tick, CancellationToken ct)
    {
        try
        {
            var rows = await _store.ReadAsync(ids, tick.Identity, ct).ConfigureAwait(false);
            return ids.ToDictionary(id => id, _ => (RenewalCheckRows?)rows);
        }
        catch (InvalidOperationException ex) when (ex.Message == RenewalCheckStore.TooManyRowsCode && ids.Count > 1)
        {
            var half = ids.Count / 2;
            var first = await RememberedAsync([.. ids.Take(half)], tick, ct).ConfigureAwait(false);
            return first.Concat(await RememberedAsync([.. ids.Skip(half)], tick, ct).ConfigureAwait(false)).ToDictionary();
        }
        catch (Exception ex) when (!IsCancelled(ex, ct))
        {
            _logger.LogWarning(RenewalCheckEvents.NotRead, "[RENEWAL-CHECK] What is remembered of {Count} rights, from {RightId} on, could not be read ({Code}, {ExceptionType}).",
                ids.Count, ids[0], RenewalServiceReasons.MemoryUnavailable, ex.GetType().Name);
            return ids.ToDictionary(id => id, _ => (RenewalCheckRows?)null);
        }
    }

    private async Task<RenewalRightResult> CheckAsync(RenewalRightRead read, RenewalCheckRows stored, RenewalCheckTick tick, Page page, CancellationToken ct)
    {
        if (read.WithoutFamily is { } withoutFamily)
            return await WithoutFamilyAsync(withoutFamily, stored, tick, page, ct).ConfigureAwait(false);
        if (read.Right is not { } right)
            return await NotCheckedAsync(read.RightId, read.Code!, stored, tick, ct).ConfigureAwait(false);

        try
        {
            var compared = await CompareAsync(right, stored, tick, ct).ConfigureAwait(false);
            if (compared.Code is { } notRead)
                return await NotCheckedAsync(right.RightId, notRead, stored, tick, ct).ConfigureAwait(false);
            var (check, records, runs) = (compared.Check, compared.Records, compared.Runs);

            var write = await _store.RecordAsync(records, stored, tick.Identity, ct).ConfigureAwait(false);
            if (write.IsKept)
            {
                var recorded = page.Count(right, check, records, write);
                if (tick.FindingTasks is { } tasks)
                {
                    // After the record: a fault of this step is counted there, and changes neither the record nor the answer about the right.
                    var notChecked = records.Any(IsNotCompared);
                    page.Count(await tasks.KeepAsync(
                        new RenewalFindingWork(
                            right.RightId,
                            () => RenewalFindingLines.Of(
                                right, runs, check.Tasks, write.Findings, stored.FindingLines(right.RightId), page.Today, tick.MissingSealAlertOpen, notChecked),
                            stored, page.Today)
                        {
                            NotChecked = notChecked,
                        },
                        tick, ct).ConfigureAwait(false));
                }

                return tick.StartActions is null ? recorded
                    : recorded with { Slots = [.. recorded.Slots.Select(s => s with { Start = records.Single(r => r.Key.Slot == s.Slot).Start })] };
            }

            _logger.LogWarning(RenewalCheckEvents.NotRecorded, "[RENEWAL-CHECK] What was found about right {RightId} was not recorded ({Outcome}).", right.RightId, write.Outcome);
        }
        catch (Exception ex) when (!IsCancelled(ex, ct))
        {
            _logger.LogWarning(RenewalCheckEvents.NotRecorded, "[RENEWAL-CHECK] What was found about right {RightId} was not recorded ({ExceptionType}).", right.RightId, ex.GetType().Name);
        }

        return await NotCheckedAsync(right.RightId, RenewalServiceReasons.NotRecorded, stored: null, tick, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Records that a right could not be checked because the row of its family is not found, with the finding about it while a period of the right is not settled
    /// (<see cref="RenewalRightWithoutFamily.Unsettled"/>), and gives that finding its line. Every other line stays, because nothing was compared.
    /// </summary>
    private async Task<RenewalRightResult> WithoutFamilyAsync(RenewalRightWithoutFamily read, RenewalCheckRows stored, RenewalCheckTick tick, Page page, CancellationToken ct)
    {
        var right = read.Right;
        var runs = await _reader.ReadRunsAsync(right, tick.Release, tick.Seal, ct).ConfigureAwait(false);
        if (runs.Code is { } notRead)
            return await NotCheckedAsync(right.RightId, notRead, stored, tick, ct).ConfigureAwait(false);

        var unsettled = read.Unsettled(stored, runs);
        var result = await NotCheckedAsync(right.RightId, RenewalReadCodes.FamilyNotFound, stored, tick, ct, unsettled).ConfigureAwait(false);
        if (tick.FindingTasks is { } tasks && result.CodeIsKept && unsettled.Count > 0)
        {
            page.Count(await tasks.KeepAsync(
                new RenewalFindingWork(
                    right.RightId,
                    () => RenewalFindingLines.Of(
                        right, runs, right.Tasks, result.Findings, stored.FindingLines(right.RightId), page.Today, tick.MissingSealAlertOpen, notChecked: true),
                    stored, page.Today)
                {
                    NotChecked = true,
                },
                tick, ct).ConfigureAwait(false));
        }

        return result;
    }

    /// <summary>What the comparison of one right gave. With a code, nothing is set but the code: what was read was not whole.</summary>
    private sealed record Compared(string? Code, RightCheck Check, IReadOnlyList<RenewalCheckRecord> Records, RenewalCheckRuns? Runs);

    /// <summary>Compares what was read of one right and, when the tick asks for it, decides what each slot would start: a read of that which faults is the code of a decision. Writes nothing.</summary>
    private async Task<Compared> CompareAsync(RenewalCheckRight right, RenewalCheckRows stored, RenewalCheckTick tick, CancellationToken ct)
    {
        var check = new RightCheck(right, stored, tick.Release, tick.PassStartedOn, _clock.GetUtcNow(), decides: tick.StartActions is not null);
        var records = check.Compare(runs: null);
        RenewalCheckRuns? runs = null;
        if (right.HasUnverifiedTask || right is { IsJudged: true, Closed: false, ActionsWithFailedRun.Count: > 0 } || records.Any(Differs) || check.AsksTheRuns(records))
        {
            runs = await _reader.ReadRunsAsync(right, tick.Release, tick.Seal, ct).ConfigureAwait(false);
            if (runs.Code is { } code)
                return new Compared(code, check, [], null);
            records = check.Compare(runs);
        }

        var completions = await _reader.ReadCompletionsAsync(right, runs, check.Questions(records), tick.Seal, ct).ConfigureAwait(false);
        if (completions.Code is { } notRead)
            return new Compared(notRead, check, [], null);
        records = check.With(records, completions, runs);

        if (tick.StartActions is { } starts)
        {
            var decisions = await starts.DecideAsync(right, records, runs, completions, stored, tick.Release, tick.Seal, _clock.GetUtcNow(), ct).ConfigureAwait(false);
            records = [.. records.Select(r => r with { Start = decisions[r.Key.Slot ?? string.Empty] })];
            records = [records[0] with { Own = [.. WithReasons(records[0].Own, records)] }, .. records.Skip(1)];
            records = [.. records.Select(r => r with { Own = [.. r.Own, .. OfTheStart(r, records, right.HeldItems)] })];
            records = [records[0] with { Own = [.. records[0].Own, .. check.DecisionsNotTold(records)] }, .. records.Skip(1)];
        }

        return new Compared(null, check, records, runs);
    }

    /// <summary>
    /// What a person is to know of the decision about one slot (<see cref="RenewalOwnCodes.StartNeedsPerson"/>), said of the period it is about (<see cref="RenewalCheckRecord.AskedPeriod"/>), or the
    /// one of an item that is not needed. Not what a finding says already: a code of the comparison, one a run ended with, or that the period has no record, unless this is said instead of it
    /// (<see cref="IsInsteadOfNoRecord"/>).
    /// </summary>
    internal static IEnumerable<RenewalOwnFinding> OfTheStart(RenewalCheckRecord record, IReadOnlyList<RenewalCheckRecord> ofTheRight, IReadOnlyList<RenewalHeldItem> items)
    {
        var start = record.Start!;
        var asked = record.AskedPeriod;
        bool IsNotApplied(RenewalCheckResult result) => result.Code == RenewalCheckCodes.RunNotApplied && result.Period == asked;
        if ((!record.IsWithoutRecord || IsInsteadOfNoRecord(start))
            && (start.IsShown ? !record.Outcome.Results.Any(IsNotApplied) : start is { NeedsPerson: true, Code: { } code and not RenewalItemCodes.NotNeeded } && !IsSaid(code)))
            yield return new RenewalOwnFinding(RenewalOwnCodes.StartNeedsPerson) { Period = asked, Reason = start.Code };

        if (start.Code == RenewalItemCodes.NotNeeded || start.Beside == RenewalItemCodes.NotNeeded)
        {
            foreach (var period in items.Where(i => i.Slot == record.Key.Slot && i.Period != asked).Select(i => i.Period).Distinct().Order())
                yield return new RenewalOwnFinding(RenewalOwnCodes.StartNeedsPerson) { Period = period, Reason = RenewalItemCodes.NotNeeded };
        }

        bool IsSaid(string code) =>
            record.Outcome.Results.Any(r => r.Code == code || (r.Reason == code && IsNotApplied(r)))
            || ofTheRight.SelectMany(r => r.Own).Any(f => f.Period == asked
                ? f.Code == code || (f.Code == RenewalOwnCodes.RenewalRunFailed && f.Reason == code)
                : f is { Code: RenewalOwnCodes.RenewalRunFailed, Period: null } && f.Reason == code);
    }

    /// <summary>
    /// The findings with why an abandoned period has no record, as the decision about the period says it. Of a period whose attempts are used, or of which it can't be told what keeps the record from being made,
    /// <see cref="OfTheStart"/> says that in its place: a period has one finding.
    /// </summary>
    private static IEnumerable<RenewalOwnFinding> WithReasons(IReadOnlyList<RenewalOwnFinding> found, IReadOnlyList<RenewalCheckRecord> records)
    {
        foreach (var finding in found)
        {
            var start = finding.Code == RenewalOwnCodes.AbandonedWithoutRecord ? records.FirstOrDefault(r => r.IsWithoutRecord && r.AskedPeriod == finding.Period)?.Start : null;
            if (start is null || !IsInsteadOfNoRecord(start))
                yield return start is { Kind: RenewalStartKind.Show } ? finding with { Reason = start.Code } : finding;
        }
    }

    private static bool IsInsteadOfNoRecord(RenewalStartDecision start) =>
        start is { Kind: RenewalStartKind.Show, Code: RenewalStartCodes.AttemptsUsed or RenewalStartCodes.OpenWorkNotTold };

    /// <summary>
    /// Reads everything of one right again, the check's own rows first, and decides again what each of its slots would start (task 405o), by the same code as the walk. Nothing is recorded.
    /// A right that has no facts any more starts nothing: there is no Action for it.
    /// </summary>
    /// <param name="rightId">The right.</param>
    /// <param name="tick">What the tick is run with; it decides what to start.</param>
    /// <param name="ct">The caller's cancellation, which is thrown. Every other fault is an answer with a code.</param>
    internal async Task<RenewalDecidedAgain> DecideAgainAsync(Guid rightId, RenewalCheckTick tick, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tick);
        var stored = new RenewalCheckRows([]);
        try
        {
            stored = await _store.ReadAsync([rightId], tick.Identity, ct).ConfigureAwait(false);
            var read = (await _reader.ReadRightsAsync([rightId], tick.Release, tick.Seal, tick.Caller, ct).ConfigureAwait(false)).Single();
            if (read.WithoutFamily is { } withoutFamily)
            {
                var runs = await _reader.ReadRunsAsync(withoutFamily.Right, tick.Release, tick.Seal, ct).ConfigureAwait(false);
                return new RenewalDecidedAgain(runs.Code, runs.Code is null ? WaitingForTheFamily(rightId, stored, tick.PassStartedOn, runs, _clock.GetUtcNow()) : [], stored);
            }

            if (read.Right is not { } right)
            {
                if (read.Code != RenewalReadCodes.FactsNotFound)
                    return new RenewalDecidedAgain(read.Code, [], stored);
                var nothing = new RenewalComparisonOutcome([], RenewalMemory.None);
                return new RenewalDecidedAgain(null, [.. stored.SlotsOf(rightId).Select(slot => new RenewalCheckRecord(new RenewalCheckKey(rightId, slot), nothing)
                {
                    PassStartedOn = tick.PassStartedOn,
                    Start = new RenewalStartDecision(RenewalStartKind.Show, RenewalStartCodes.NoUsableAction),
                })], stored);
            }

            var compared = await CompareAsync(right, stored, tick, ct).ConfigureAwait(false);
            return new RenewalDecidedAgain(compared.Code, compared.Records, stored);
        }
        catch (Exception ex) when (!IsCancelled(ex, ct))
        {
            _logger.LogWarning(RenewalCheckEvents.NotRead, "[RENEWAL-CHECK] What right {RightId} would start could not be decided again ({ExceptionType}).", rightId, ex.GetType().Name);
            return new RenewalDecidedAgain(RenewalStartCodes.ReadUnavailable, [], stored);
        }
    }

    /// <summary>
    /// The decisions of a right whose family's row is not found, for its slots that have one: each waits for the family, and a slot whose started run has not ended stays as it is.
    /// </summary>
    private static IReadOnlyList<RenewalCheckRecord> WaitingForTheFamily(Guid rightId, RenewalCheckRows stored, DateTimeOffset passStartedOn, RenewalCheckRuns runs, DateTimeOffset now)
    {
        var slots = stored.SlotsOf(rightId).Select(slot => stored.Slot(new RenewalCheckKey(rightId, slot))).OfType<RenewalSlotRow>().Where(s => s.Start is not null).ToList();
        var decisions = RenewalStartRules.OfRight(
            [.. slots.Select(s => (new RenewalStartSlot { Slot = s.Key.Slot, Period = s.ExpectedPeriod, DueDate = s.DueDate, LastStart = s.LastStart },
                new RenewalStartDecision(RenewalStartKind.Wait, RenewalStartCodes.FamilyUnknown)))], runs.Known, now);
        return
        [
            .. slots.Select(s => new RenewalCheckRecord(s.Key, new RenewalComparisonOutcome([], RenewalMemory.None))
            {
                PassStartedOn = passStartedOn,
                DueDate = s.DueDate,
                Start = decisions[s.Key.Slot ?? string.Empty],
            }),
        ];
    }

    /// <summary>
    /// A part of the right was not compared: a period that was not checked, a history that cannot be relied on, or a plan that could not be made. That nothing was found there
    /// does not say that nothing is left.
    /// </summary>
    private static bool IsNotCompared(RenewalCheckRecord record) =>
        record.NotChecked is not null || record.Outcome.Results.Any(r => r.Code is RenewalCheckCodes.HistoryUnreadable or RenewalCheckCodes.CouldNotPlan);

    /// <summary>A result that the runs may change, or a finding of the check itself. With a history that cannot be relied on nothing is compared, so no run changes that.</summary>
    private static bool Differs(RenewalCheckRecord record) =>
        record.Own.Count > 0 || record.Outcome.Results.Any(r => r.Next != RenewalCheckNext.None && r.Code != RenewalCheckCodes.HistoryUnreadable);

    /// <summary>Puts the code on the right's row. When that fails too, the code is in the answer and in the log only.</summary>
    /// <param name="stored">What is remembered of the right; null: it is read again, because a write of it did not go through.</param>
    /// <param name="unsettled">For a right whose family is not known, as <see cref="RenewalCheckStore.RecordNotCheckedAsync"/> takes it.</param>
    private async Task<RenewalRightResult> NotCheckedAsync(
        Guid rightId, string code, RenewalCheckRows? stored, RenewalCheckTick tick, CancellationToken ct, IReadOnlyList<LocalDate?>? unsettled = null)
    {
        var result = new RenewalRightResult(rightId) { Code = code };
        try
        {
            stored ??= await _store.ReadAsync([rightId], tick.Identity, ct).ConfigureAwait(false);
            var write = await _store.RecordNotCheckedAsync(rightId, code, tick.PassStartedOn, stored, tick.Identity, ct, unsettled).ConfigureAwait(false);
            if (write.IsKept)
                return result with { Findings = write.Findings, Replaced = write.Replaced, CodeIsKept = true };
            _logger.LogWarning(RenewalCheckEvents.NotRecorded, "[RENEWAL-CHECK] That right {RightId} could not be checked ({Code}) was not recorded ({Outcome}).", rightId, code, write.Outcome);
        }
        catch (Exception ex) when (!IsCancelled(ex, ct))
        {
            _logger.LogWarning(RenewalCheckEvents.NotRecorded, "[RENEWAL-CHECK] That right {RightId} could not be checked ({Code}) was not recorded ({ExceptionType}).",
                rightId, code, ex.GetType().Name);
        }

        return result;
    }

    private static bool IsCancelled(Exception fault, CancellationToken ct) => fault is OperationCanceledException && ct.IsCancellationRequested;

    // ── One right ──

    /// <summary>The comparisons of one right: what is asked for each slot, and what is recorded of the answers.</summary>
    private sealed class RightCheck(RenewalCheckRight right, RenewalCheckRows stored, CompiledRuleIndex release, DateTimeOffset passStartedOn, DateTimeOffset now, bool decides)
    {
        private readonly IReadOnlyList<ExpectedRenewalResult> _today = [.. right.Slots.Select(s => s.Plan.Expected)];

        /// <summary>The periods that stand abandoned under an instruction and of which it can't be told whether they have open work.</summary>
        private readonly HashSet<int> _workNotTold = [];

        private readonly HashSet<RenewalLeftOut> _leftOut = [];

        /// <summary>The periods with a Task that no slot or no trusted run places.</summary>
        private IReadOnlySet<int> _notPlaced = new HashSet<int>();

        /// <summary>The periods with something that nobody could settle any more, and that is neither a finding nor a line of the Task.</summary>
        internal IReadOnlyList<RenewalLeftOut> LeftOut => [.. _leftOut.OrderBy(l => l.Period).ThenBy(l => l.Why)];

        /// <summary>The Tasks that were compared, each placed at this right.</summary>
        internal IReadOnlyList<RenewalCheckTask> Tasks { get; private set; } = [];

        /// <summary>The Tasks that are not verified and that no trusted run places at this right.</summary>
        internal IReadOnlyList<RenewalUnplacedTask> Unplaced { get; private set; } = [];

        /// <summary>What the inputs of a slot are against the stored ones.</summary>
        internal RenewalStoredInputs InputsOf(RenewalCheckRecord record) =>
            right.Slots.FirstOrDefault(s => s.Plan.Expected.Slot == record.Key.Slot)?.InputsAgainst(stored.Slot(record.Key)?.Fingerprint) ?? RenewalStoredInputs.NotComputed;

        /// <summary>One record for each slot that is asked, the planned ones first. Without <paramref name="runs"/> the Tasks are placed by what they say, which is never recorded.</summary>
        internal IReadOnlyList<RenewalCheckRecord> Compare(RenewalCheckRuns? runs)
        {
            var all = right.TasksWith(runs);
            (Tasks, Unplaced) = runs is null ? (all, []) : Placed(all, runs);
            var notPlaced = all.Where(t => t.Row.AppCreated && (t.Row.Slot == RenewalCheckTask.NoSlot || Unplaced.Any(u => u.TaskId == t.Row.Id && u.RightId is null)))
                .Select(t => t.Row.Period).ToHashSet();

            _notPlaced = notPlaced;
            _workNotTold.Clear();
            _leftOut.Clear();
            RenewalOwnFinding[] withoutRecord = [.. AbandonedWithoutRecord(notPlaced)];
            var records = Asked().Select(a => RecordOf(a.Slot, a.Tasks, runs, notPlaced)).ToList();
            records[0] = records[0] with { Own = [.. records[0].Own, .. withoutRecord] };
            return records;
        }

        /// <summary>
        /// The runs may say more of a slot whose row agrees: something was started for it or is waited for, or its inputs are not known to be the ones it was decided about last, so that the last plan that was applied
        /// may hold another decision than today's. A tick that decides nothing stores no inputs, so it does not ask for a slot that has none.
        /// </summary>
        internal bool AsksTheRuns(IReadOnlyList<RenewalCheckRecord> records) => right is { IsJudged: true, Closed: false } && records.Any(r =>
            stored.Slot(r.Key)?.Start is not null || (r.Period is { } period && InstructionOf(RowAt(period)?.Decision) is not null && IsAsked(InputsOf(r))));

        private bool IsAsked(RenewalStoredInputs inputs) => inputs != RenewalStoredInputs.Equal && (decides || inputs != RenewalStoredInputs.NoneStored);

        /// <summary>A Task that is not verified is this right's only when a trusted run of the right names it; the Tasks the runs added are named by one.</summary>
        private (IReadOnlyList<RenewalCheckTask> Tasks, IReadOnlyList<RenewalUnplacedTask> Unplaced) Placed(IReadOnlyList<RenewalCheckTask> all, RenewalCheckRuns runs)
        {
            var named = runs.Tasks.Select(t => t.Row.Id).ToHashSet();
            bool IsHere(RenewalCheckTask task) => !task.IsUnverified || named.Contains(task.Row.Id) || RightOf(task) == right.RightId;
            Guid? RightOf(RenewalCheckTask task) => runs.RightOfUnverified.TryGetValue(task.Row.Id, out var of) ? of : null;
            return ([.. all.Where(IsHere)], [.. all.Where(t => !IsHere(t)).Select(t => new RenewalUnplacedTask(t.Row.Id, CodeOf(t.Row.Seal), RightOf(t)))]);
        }

        private static string CodeOf(RenewalTaskSeal? seal) => seal switch
        {
            RenewalTaskSeal.Mismatch => RenewalCheckCodes.TaskChangedOutside,
            RenewalTaskSeal.MadeBeforeSeal => RenewalCheckCodes.TaskMadeBeforeSeal,
            _ => RenewalCheckCodes.TaskHasNoSeal,
        };

        /// <summary>The slots to ask, each with its Tasks: today's, the ones the check has a row for, those a held item is of, and the right as a whole.</summary>
        private IEnumerable<(RenewalCheckSlot Slot, IReadOnlyList<RenewalCheckTask> Tasks)> Asked()
        {
            var today = right.Slots.Where(s => s.Plan.Expected.Slot is not null)
                .OrderBy(s => s.Plan.Expected.DueDate ?? LocalDate.MaxIsoValue).ThenBy(s => s.Plan.Expected.Slot, StringComparer.Ordinal).ToList();
            var kept = stored.SlotsOf(right.RightId);
            var before = kept.OfType<string>().Where(name => today.All(s => s.Plan.Expected.Slot != name)).ToList();
            // After them, the slots that are known from a held item only: an item is then said on the first check, before its slot has a row.
            before.AddRange(right.HeldItems.Select(h => h.Slot).Distinct(StringComparer.Ordinal)
                .Where(name => today.All(s => s.Plan.Expected.Slot != name) && !before.Contains(name)).Order(StringComparer.Ordinal).ToList());
            var claimed = today.Select(s => s.Plan.Expected.Slot!).Concat(before).ToHashSet(StringComparer.Ordinal);
            var rest = Tasks.Where(t => !claimed.Contains(t.Row.Slot)).ToList();

            foreach (var slot in today)
                yield return (slot, OfSlot(slot.Plan.Expected.Slot!));
            foreach (var name in before)
                yield return (NotExpected(name), OfSlot(name));
            if (right.Slots.FirstOrDefault(s => s.Plan.Expected.Slot is null) is { } whole)
                yield return (whole, rest);
            else if (rest.Count > 0 || kept.Contains(null))
                yield return (NotExpected(null), rest);

            IReadOnlyList<RenewalCheckTask> OfSlot(string name) => [.. Tasks.Where(t => t.Row.Slot == name)];
        }

        /// <summary>A slot the rules expect nothing of: today's answer about the right as a whole, else "nothing is due".</summary>
        private RenewalCheckSlot NotExpected(string? name) => new(
            new RenewalSlotPlan(
                new ExpectedRenewalResult
                {
                    Slot = name,
                    Status = right.OfTheWhole?.Status ?? ExpectedRenewalStatus.NothingDue,
                    Code = right.OfTheWhole?.Code ?? RenewalServiceReasons.SlotNotExpected,
                    MissingFacts = right.OfTheWhole?.MissingFacts ?? [],
                },
                Fingerprint: null),
            NoAttempts);

        private RenewalCheckRecord RecordOf(RenewalCheckSlot slot, IReadOnlyList<RenewalCheckTask> tasks, RenewalCheckRuns? runs, HashSet<int> notPlaced)
        {
            var expected = slot.Plan.Expected;
            var key = new RenewalCheckKey(right.RightId, expected.Slot);
            var kept = stored.Slot(key);
            var memory = stored.Memory(key);

            // A period has one row in IP whatever slot expects it: one that another slot expects today is compared there and was not passed.
            if (memory.ExpectedPeriod is { } before && expected.Status == ExpectedRenewalStatus.NothingDue && _today.Any(e => e.Status == ExpectedRenewalStatus.Planned && e.Period == before))
                memory = memory with { ExpectedPeriod = null };

            var abandoned = expected.Status == ExpectedRenewalStatus.NothingDue && !right.Closed ? right.OfAbandoned.FirstOrDefault(p => p.Expected.Slot == expected.Slot) : null;
            var asked = (abandoned ?? slot.Plan).Expected;
            var (differs, forAPerson) = StandingOf(asked, runs);
            var outcome = RenewalComparison.Compare(right.InputFor(slot, memory, runs, tasks) with { StandingDiffersAt = differs ? asked.Period : null }, now);

            // That an abandonment differs from today's instruction says nothing of a Task, so one that is not placed does not withhold it.
            var held = outcome.Results.Where(r => r.Period is { } period && notPlaced.Contains(period) && SaysAbsent(r) && !(abandoned is not null && r.Code == RenewalCheckCodes.StandingDiffers)).ToList();
            var planned = !right.Closed && expected.Status == ExpectedRenewalStatus.Planned;
            return new RenewalCheckRecord(key, outcome with { Results = [.. outcome.Results.Except(held)] })
            {
                PassStartedOn = passStartedOn,
                Period = planned ? expected.Period : null,
                DueDate = planned ? expected.DueDate : outcome.Remember.ExpectedPeriod is not null ? kept?.DueDate : null,
                DueDates = right.Rows.Where(r => r is { Trusted: true, DueDate: not null }).ToDictionary(r => r.Period, r => r.DueDate!.Value),
                Fingerprint = decides && planned && slot.Plan.Fingerprint is { } inputs ? new RenewalStoredFingerprint(inputs, RenewalInputsFingerprint.PlannerNumber) : null,
                LastTaskId = LastSeen(expected, tasks) ?? kept?.LastTaskId,
                RowSlots = tasks.Where(t => t.Row.Slot != RenewalCheckTask.NoSlot).ToDictionary(t => t.Row.Id, t => t.Row.Slot),
                NotChecked = held.Count > 0 ? RenewalServiceReasons.TaskNotPlaced : null,
                OfTheRight = OfTheRight(),
                Abandoned = abandoned,
                ForAPerson = forAPerson,
                Own = [.. Own(expected, tasks, planned, outcome)],
            };
        }

        /// <summary>
        /// Whether today's instruction decides otherwise of the asked period than its row holds, or than the last plan that was applied to it, and why a person decides then. Nothing is asked of
        /// a period that a person decided, and a kept decision is not compared while the right's family, which an instruction may come from, is not known.
        /// </summary>
        private (bool Differs, string? ForAPerson) StandingOf(ExpectedRenewalResult asked, RenewalCheckRuns? runs)
        {
            if (right.Closed || !right.IsJudged || asked is not { Slot: { } slot, Period: { } period, InstructionDecides: { } today } || RowAt(period) is not { Decision: { } decision } row)
                return (false, null);
            if (decision == IpRenewalRowDecision.NotTold)
                return (false, RenewalStartCodes.StandingNotTold);
            if (InstructionOf(decision) is not { } holds)
                return (false, null);
            if (row.IsKept)
                return (false, holds == today || right.FamilyIsUnknown ? null : row.Kept == IpRenewalKept.PaymentStepMissing ? RenewalStartCodes.StandingNotTold : RenewalStartCodes.StandingKept);
            return (holds != today || (runs?.DecisionOf(slot, period) is { } applied && applied != today), null);
        }

        private IpRenewalPeriodRow? RowAt(int period) => right.OwnRows.FirstOrDefault(r => r.Period == period);

#pragma warning disable CS8524 // Unnamed enum values only, which IpRenewalRowReader never gives. A new member does not build (CS8509) until it is named here.
        /// <summary>What the instruction decides when a row holds <paramref name="decision"/>, as <see cref="ExpectedRenewalResult.InstructionDecides"/> says it; null for one that is no instruction's.</summary>
        private static string? InstructionOf(IpRenewalRowDecision? decision) => decision is not { } held ? null : held switch
        {
            IpRenewalRowDecision.None => RenewalStandingDecision.None,
            IpRenewalRowDecision.Pay => RenewalStandingDecision.PayAuto,
            IpRenewalRowDecision.Abandon => RenewalStandingDecision.DoNotRenew,
            IpRenewalRowDecision.ByPerson or IpRenewalRowDecision.NotTold => null,
        };
#pragma warning restore CS8524

        /// <summary>
        /// The periods with a decision of which it can't be told whose it is and that no slot's decision is about, as what a person is to know (<see cref="RenewalStartCodes.StandingNotTold"/>).
        /// Not one that a later period stands after. With them the payments that IP keeps before a period that ended without a completion, as one that was not paid: the series ended there, so today's plan says no decision for them.
        /// </summary>
        internal IEnumerable<RenewalOwnFinding> DecisionsNotTold(IReadOnlyList<RenewalCheckRecord> records) => right.Closed || !right.IsJudged ? [] : right.OwnRows
            .Where(r => ((r.Decision == IpRenewalRowDecision.NotTold && !right.StandsAfter(r.Period)) || IsKeptBeforeTheEnd(r)) && !right.IsInAnEndedBlock(r.Period) && records.All(of => of.AskedPeriod != r.Period))
            .Select(r => new RenewalOwnFinding(RenewalOwnCodes.StartNeedsPerson) { Period = r.Period, Reason = RenewalStartCodes.StandingNotTold, RowIds = [r.Id], OfTheRight = true });

        private bool IsKeptBeforeTheEnd(IpRenewalPeriodRow row) => row is { IsKept: true, Decision: IpRenewalRowDecision.Pay }
            && right.OwnRows.Any(r => r.Period > row.Period && RenewalCheckRight.EndOf(r) == RenewalPeriodEnd.WithoutCompletion);

        /// <summary>The result says that something is not there, or would start the period.</summary>
        private static bool SaysAbsent(RenewalCheckResult result) =>
            result.Code == RenewalCheckCodes.Deleted || (result.Next & (RenewalCheckNext.Start | RenewalCheckNext.ByRefusalCode)) != 0;

        /// <summary>The expected period's Task: the due one before the others, an open one before a closed one.</summary>
        private static Guid? LastSeen(ExpectedRenewalResult expected, IReadOnlyList<RenewalCheckTask> tasks) => tasks.Select(t => t.Row)
            .Where(t => t.Counts && t.Period == expected.Period)
            .OrderBy(t => t.Member == RenewalMembers.Due ? 0 : 1).ThenBy(t => t.State == RenewalTaskState.Open ? 0 : 1).ThenBy(t => t.Id).FirstOrDefault()?.Id;

        /// <summary>
        /// The codes that every slot's comparison gives for the same reason. "Could not plan" is one of them when today's answer is about the whole right, and when an outcome is not
        /// known: nothing of the right is compared then.
        /// </summary>
        private HashSet<string> OfTheRight()
        {
            var codes = new HashSet<string>(StringComparer.Ordinal) { RenewalCheckCodes.TwoOpenPeriods, RenewalCheckCodes.HistoryUnreadable };
            if (right.OfTheWhole is not null || right.Rows.Any(r => r is { Trusted: true, Outcome: null }))
                codes.Add(RenewalCheckCodes.CouldNotPlan);
            return codes;
        }

        /// <summary>What the comparison is not told: Tasks with no source Action, and what the plan has for review. Nothing beside a history that cannot be relied on.</summary>
        private static IEnumerable<RenewalOwnFinding> Own(ExpectedRenewalResult expected, IReadOnlyList<RenewalCheckTask> tasks, bool planned, RenewalComparisonOutcome outcome)
        {
            if (outcome.Results.Any(r => r.Code == RenewalCheckCodes.HistoryUnreadable))
                yield break;
            foreach (var task in tasks.Where(t => t.SourceActionEmpty && t.Row is { AppCreated: true, State: RenewalTaskState.Open }).Select(t => t.Row))
            {
                yield return new RenewalOwnFinding(RenewalOwnCodes.SourceActionEmpty) { Period = task.Period, Member = task.Member, RowId = task.Id, RowIds = [task.Id] };
            }

            if (planned && expected.Review.Any(d => d.Kind == PlanDiagnosticKind.ContentDefect))
                yield return new RenewalOwnFinding(RenewalOwnCodes.PlanForReview) { Period = expected.Period, Reason = ExpectedRenewalCodes.ContentDefect };
        }

        /// <summary>
        /// The periods IP has as abandoned and of which the engine has no open Task and no closed record, which is a do-not-pay Task or one that was closed with an answer. Not a
        /// period the right's reinstatements leave behind, which is counted only (<see cref="LeftOut"/>), one with a Task that is not placed, or one of a right whose renewals the engine does not manage. Said of closed
        /// rights too: a right is often closed once its renewal is abandoned. <see cref="With"/> leaves out a period the engine never raised and one that a person abandoned with a Decision Record. Of a period that an instruction abandoned an item
        /// that waits for a person is open work too, and one whose open work can't be told is kept apart (<see cref="_workNotTold"/>).
        /// </summary>
        private IEnumerable<RenewalOwnFinding> AbandonedWithoutRecord(HashSet<int> notPlaced)
        {
            if (!right.IsJudged)
                yield break;
            foreach (var left in right.PeriodRows.Where(r => r.Trusted && r.RuleKey is not null && IsLeftBehind(r.Id, r.Period, r.PeriodsCovered)))
            {
                if (left is { Decision: IpRenewalRowDecision.Pay, IsKept: true } || (left.Outcome is { } ended && IsAbandoned(ended) && !notPlaced.Contains(left.Period) && IsWithoutRecord(left.Period)))
                    _leftOut.Add(new RenewalLeftOut(left.Period, IpRenewalKept.LeftBehind));
            }

            foreach (var row in right.Rows.Where(r => r is { Trusted: true, Outcome: { } outcome } && IsAbandoned(outcome) && !IsLeftBehind(r.Id, r.Period, r.PeriodsCovered)).OrderBy(r => r.Period))
            {
                var byInstruction = row.Outcome is { } held && RenewalCheckRight.EndOf(held) == RenewalPeriodEnd.AbandonedByInstruction;
                if (byInstruction && IsNotTold(row.Period))
                    _workNotTold.Add(row.Period);
                if (notPlaced.Contains(row.Period) || (byInstruction && (_workNotTold.Contains(row.Period) || right.HeldItems.Any(h => h.Period == row.Period))))
                    continue;
                if (IsWithoutRecord(row.Period))
                {
                    yield return new RenewalOwnFinding(RenewalOwnCodes.AbandonedWithoutRecord) { Period = row.Period, RowIds = [row.Id], OfTheRight = true };
                }
            }

            bool IsWithoutRecord(int period) => !Tasks.Any(t => t.Row.AppCreated && t.Row.Period == period
                && (t.Row.State == RenewalTaskState.Open || t.Row.Member == RenewalMembers.DoNotPay || t.Row.Outcome is not (null or ContentCompletionOutcome.Missed)));

            // No verified Task answers for the period, and one of it is not placed, was changed, has a status that is not known, or is open without a seal.
            bool IsNotTold(int period)
            {
                var own = Tasks.Where(t => t.Row.AppCreated && t.Row.Period == period).ToList();
                return !own.Exists(t => t.Row.Counts && !t.StatusIsUnknown
                        && (t.Row.State == RenewalTaskState.Open || t.Row.Member == RenewalMembers.DoNotPay || t.Row.Outcome is not (null or ContentCompletionOutcome.Missed)))
                    && (notPlaced.Contains(period) || own.Exists(t => t.StatusIsUnknown || t.Row.Seal == RenewalTaskSeal.Mismatch || (!t.Row.Counts && t.Row.State == RenewalTaskState.Open)));
            }
        }

        /// <summary>The right's reinstatement, as it was read and verified, leaves the period behind.</summary>
        private bool IsLeftBehind(Guid id, int period, int? covered) =>
            IpRenewalHistory.IsSkipped(new IpRenewalDecisionRow { Id = id, PeriodNumber = period, PeriodsCovered = covered }, right.SkippedThroughPeriod);

        // ── Ended periods, office zones and failed runs ──

        /// <summary>What the records and the zones would say of periods that only a read settles (<see cref="RenewalCheckReader.ReadCompletionsAsync"/>).</summary>
        internal RenewalPeriodQuestions Questions(IReadOnlyList<RenewalCheckRecord> records) => new(
            [.. records.SelectMany(r => r.Own).Where(f => f.Code == RenewalOwnCodes.AbandonedWithoutRecord).Select(f => f.Period).OfType<int>().Concat(_workNotTold)],
            [.. WithoutAZone().Where(r => RunningRuleOf(r) is null)]);

        /// <summary>
        /// The records with what is found beside the comparison, on the first of them: each is about the right as a whole. <paramref name="runs"/> is null when nothing asked for them, and
        /// then the right has no Action with a failed run.
        /// </summary>
        internal IReadOnlyList<RenewalCheckRecord> With(IReadOnlyList<RenewalCheckRecord> records, RenewalCheckCompletions completions, RenewalCheckRuns? runs)
        {
            if (!right.IsJudged)
                return [.. records.Select(r => r with { Abandoned = null })];
            var compared = records.SelectMany(r => r.Outcome.Results).ToList();
            RenewalOwnFinding[] added = [.. OfEndedPeriods(completions, compared), .. OfOfficeZones(completions), .. OfFailedRuns(runs, compared), .. OfTheFamily()];

            // A period the engine never raised is no finding, whatever its outcome, nor one that a person abandoned with a Decision Record.
            var own = records[0].Own.Where(f => f.Code != RenewalOwnCodes.AbandonedWithoutRecord || f.Period is not { } period
                || !(completions.NeverRaised.Contains(period) || completions.WithPersonsRecord.Contains(period))).ToList();

            // Nobody can settle a period that a later one took over: no finding and no start. One that a reinstatement left behind is asked nowhere.
            var takenOver = right.OwnRows.Where(r => r.Kept == IpRenewalKept.LaterPeriod && IsTakenOver(r.Period, records)).Select(r => r.Period).ToHashSet();
            foreach (var period in own.Where(f => f.Code == RenewalOwnCodes.AbandonedWithoutRecord).Select(f => f.Period)
                         .Concat(records.Where(r => r.ForAPerson == RenewalStartCodes.StandingKept).Select(r => r.AskedPeriod)).OfType<int>().Where(takenOver.Contains))
                _leftOut.Add(new RenewalLeftOut(period, IpRenewalKept.LaterPeriod));
            own.RemoveAll(f => f.Code == RenewalOwnCodes.AbandonedWithoutRecord && f.Period is { } period && takenOver.Contains(period));
            RenewalCheckRecord first = records[0] with { Own = [.. own, .. added.Select(f => f with { OfTheRight = true })] };
            var withoutRecord = first.Own.Where(f => f.Code == RenewalOwnCodes.AbandonedWithoutRecord).Select(f => f.Period).ToHashSet();
            return [.. records.Skip(1).Prepend(first).Select(AboutTheAbandoned)];

            // The decision is about the abandoned period when something is to be started or said of it, else about the expected one.
            RenewalCheckRecord AboutTheAbandoned(RenewalCheckRecord record)
            {
                if (record.Abandoned?.Expected.Period is not { } period)
                    return record.Period is { } expected && takenOver.Contains(expected) && record.ForAPerson == RenewalStartCodes.StandingKept ? record with { ForAPerson = null, IsTakenOver = true } : record;
                var kept = takenOver.Contains(period) && record.ForAPerson == RenewalStartCodes.StandingKept ? null : record.ForAPerson;

                // Nothing is started for a period whose decision is final or that IP keeps: what it lacks is said, and a person decides.
                var isWithoutRecord = withoutRecord.Contains(period) && (kept is not null || RowAt(period) is { Decision: not null, IsKept: false });
                var differs = record.Outcome.Results.Any(r => r.Code == RenewalCheckCodes.StandingDiffers);
                var forAPerson = kept ?? (!differs && _workNotTold.Contains(period) && !completions.NeverRaised.Contains(period) ? RenewalStartCodes.OpenWorkNotTold : null);
                return isWithoutRecord || forAPerson is not null || differs
                    ? record with { IsWithoutRecord = isWithoutRecord, ForAPerson = forAPerson }
                    : record with { Abandoned = null };
            }
        }

        /// <summary>
        /// What came after <paramref name="period"/> is known: this pass compared everything of the right, with each Task of the period and of those after it placed, and a later period has a row
        /// that the pass judges itself as an ended one (<see cref="RenewalCheckRight.EndedPeriods"/>). One that is open, or was cancelled, lapsed or not paid, says nothing, nor does a paid or not payable one of a
        /// closed right: no pass judges what such a period lacks.
        /// </summary>
        private bool IsTakenOver(int period, IReadOnlyList<RenewalCheckRecord> records) => !records.Any(IsNotCompared) && _notPlaced.All(p => p < period)
            && right.EndedPeriods.Any(r => r.Period != period && IpFactCodes.LastPeriodCovered(r.Period, r.PeriodsCovered) > period);

        /// <summary>That the right's family is not known, while the rules expect a period of the right. It has the due date of the first record, which is the earliest one.</summary>
        private IEnumerable<RenewalOwnFinding> OfTheFamily()
        {
            if (right is { FamilyIsUnknown: true, Closed: false } && _today.Any(e => e is { Status: ExpectedRenewalStatus.Planned, Period: not null }))
                yield return new RenewalOwnFinding(RenewalOwnCodes.RightFamilyUnknown);
        }

        private IEnumerable<RenewalOwnFinding> OfEndedPeriods(RenewalCheckCompletions completions, IReadOnlyList<RenewalCheckResult> compared)
        {
            var rows = right.OwnRows.ToDictionary(r => r.Period, r => r.Id);
            foreach (var (period, reason) in completions.WithoutClaim)
                yield return new RenewalOwnFinding(RenewalOwnCodes.NoPeriodClaim) { Period = period, Reason = reason, RowIds = [rows[period]] };
            foreach (var (period, reason) in completions.WithoutAction)
                yield return new RenewalOwnFinding(RenewalOwnCodes.NoCompletionAction) { Period = period, Reason = reason, RowIds = [rows[period]], WithoutDueDate = true };

            // A Task closed through the engine or natively beside an open row has a code of the comparison.
            foreach (var actions in completions.BesideAnOpenRow.GroupBy(a => a.Action.Period)
                         .Where(g => !compared.Any(r => r.Period == g.Key && r.Code is RenewalCheckCodes.NeedsConfirming or RenewalCheckCodes.CompletedNatively)))
            {
                yield return new RenewalOwnFinding(RenewalOwnCodes.PeriodNotRecorded)
                {
                    Period = actions.Key,
                    Reason = actions.Any(a => a.Reason is null) ? null : actions.First().Reason,
                    RowIds = [rows[actions.Key], .. actions.Select(a => a.Action.Id)],
                };
            }

            foreach (var action in completions.WithoutRun)
                yield return new RenewalOwnFinding(RenewalOwnCodes.CompletionActionWithoutRun) { Period = action.Period, RowId = action.Id, RowIds = [action.Id], WithoutDueDate = true };
        }

        /// <summary>
        /// The open and abandoned periods of an active right without the office zone their date is counted in, or with one that is none. A rule that names no calendar gives no zone, and a row
        /// that names no rule was not raised by one. Of a rule that is not in the running release, the release of the period's claim says it.
        /// </summary>
        private IEnumerable<RenewalOwnFinding> OfOfficeZones(RenewalCheckCompletions completions)
        {
            foreach (var row in DatedPeriods().Where(r => r.OfficeZoneInvalid))
                yield return new RenewalOwnFinding(RenewalOwnCodes.PeriodOfficeZoneInvalid) { Period = row.Period, RowIds = [row.Id] };
            foreach (var row in WithoutAZone())
            {
                if (RunningRuleOf(row) is { } rule ? RenewalInputsReader.NamesACalendar(rule) : completions.NeedsZone.Contains(row.Period))
                    yield return new RenewalOwnFinding(RenewalOwnCodes.PeriodWithoutOfficeZone) { Period = row.Period, RowIds = [row.Id] };
            }
        }

        /// <summary>The periods of an active right whose date still counts: open or abandoned, and not inside an ended block.</summary>
        private IEnumerable<IpRenewalPeriodRow> DatedPeriods() => right.OwnRows.Where(r => !right.Closed
            && RenewalCheckRight.EndOf(r) is RenewalPeriodEnd.None or RenewalPeriodEnd.Abandoned or RenewalPeriodEnd.AbandonedByInstruction
            && !right.IsInAnEndedBlock(r.Period));

        /// <summary>Of <see cref="DatedPeriods"/>, those that name their rule and hold no office zone.</summary>
        private IEnumerable<IpRenewalPeriodRow> WithoutAZone() => DatedPeriods().Where(r => !r.OfficeZoneInvalid && !r.HasOfficeZone && r.RuleKey is not null);

        private CompiledRule? RunningRuleOf(IpRenewalPeriodRow row) => release.Content.Rules.FirstOrDefault(r => RenewalCheckReader.IsRuleOf(r, row));

        /// <summary>
        /// The periods whose last run failed, and the Actions whose last run failed with no period planned. A period is settled by a later run that applied it and by its own outcome, never by
        /// the outcome of the period whose completion Action started the run. An Action is settled by a later run of its own that ended well, and once a period after its own stands.
        /// </summary>
        private IEnumerable<RenewalOwnFinding> OfFailedRuns(RenewalCheckRuns? runs, IReadOnlyList<RenewalCheckResult> compared)
        {
            if (runs is null || right.Closed)
                yield break;
            var notApplied = compared.Where(r => r.Code == RenewalCheckCodes.RunNotApplied).ToList();
            var applied = new HashSet<(string Slot, int Period)>();
            var answered = new HashSet<Guid>();
            var said = new HashSet<int>();
            foreach (var run in runs.Known.Reverse())
            {
                var isFailed = run.FailedWith is not null && right.ActionsWithFailedRun.Contains(run.ActionId);
                foreach (var ((slot, period), isApplied) in run.Periods)
                {
                    if (isApplied)
                        applied.Add((slot, period));
                    else if (isFailed && !applied.Contains((slot, period)) && !IsSettled(period) && notApplied.All(r => r.Period != period) && said.Add(period))
                        yield return new RenewalOwnFinding(RenewalOwnCodes.RenewalRunFailed) { Period = period, Reason = run.FailedWith, RowIds = [run.ActionId] };
                }

                if ((!run.Applied && !isFailed) || !answered.Add(run.ActionId) || !isFailed || run.Periods.Count > 0)
                    continue; // Not finished; or a later run of the Action has said it; or it ended well; or its periods have said it.
                var completion = right.Completions.FirstOrDefault(a => a.Id == run.ActionId);
                if ((!run.HasPlan || completion is not null) && !right.StandsAfter(completion?.Period ?? 0) && notApplied.All(r => r.Reason != run.FailedWith))
                    yield return new RenewalOwnFinding(RenewalOwnCodes.RenewalRunFailed) { RowId = run.ActionId, Reason = run.FailedWith, RowIds = [run.ActionId], WithoutDueDate = true };
            }
        }

        /// <summary>IP has an outcome of the period, at its own row or at the row of a block that covers it, or the right's reinstatement leaves it behind.</summary>
        private bool IsSettled(int period) =>
            IpRenewalHistory.IsSkipped(new IpRenewalDecisionRow { Id = Guid.Empty, PeriodNumber = period }, right.SkippedThroughPeriod) || right.IsEnded(period);

#pragma warning disable CS8524 // Unnamed enum values only, which IpRenewalRowReader.OutcomeOf never gives. A new member does not build (CS8509) until it is named here (task 405ah).
        private static bool IsAbandoned(RenewalPeriodOutcome outcome) => outcome switch
        {
            RenewalPeriodOutcome.Abandoned or RenewalPeriodOutcome.StandingAbandoned => true,
            RenewalPeriodOutcome.NoOutcome or RenewalPeriodOutcome.OnHold or RenewalPeriodOutcome.Paid or RenewalPeriodOutcome.PaidOtherChannel
                or RenewalPeriodOutcome.PaidOtherChannelAtCreation or RenewalPeriodOutcome.NotPayable or RenewalPeriodOutcome.Lapsed or RenewalPeriodOutcome.Cancelled
                or RenewalPeriodOutcome.NotPaid => false,
        };
#pragma warning restore CS8524
    }

    // ── The page ──

    /// <summary>What the page gave so far.</summary>
    private sealed class Page(LocalDate today)
    {
        private readonly List<RenewalRightResult> _rights = [];
        private readonly List<RenewalUnplacedTask> _unplaced = [];
        private readonly Dictionary<string, int> _noRule = new(StringComparer.Ordinal);
        private RenewalPassCounts _counts = new();
        private LocalDate? _sealDue;
        private int _designItemRows;

        internal List<RenewalRowNotUsed> NotUsed { get; } = [];

        internal void Add(RenewalRightResult result)
        {
            _rights.Add(result);
            _counts = _counts with
            {
                CouldNotCheck = _counts.CouldNotCheck + (result.Code is not null || result.Slots.Any(s => s.State == RenewalOwnCodes.CouldNotCheck) ? 1 : 0),
                RowsReplaced = _counts.RowsReplaced + result.Replaced.Count,
                ToShow = _counts.ToShow + result.Findings.Count,
            };
        }

        /// <summary>Counts what was recorded of one right, once it is recorded.</summary>
        internal LocalDate Today => today;

        internal void Count(RenewalPassCounts more) => _counts = _counts.Plus(more);

        internal RenewalRightResult Count(RenewalCheckRight right, RightCheck check, IReadOnlyList<RenewalCheckRecord> records, RenewalWriteResult write)
        {
            var findings = write.Findings.Select(f => f.Row).ToList();
            int Of(string code) => findings.Count(f => f.Code == code);
            var noSeal = findings.Where(f => f.Code is RenewalCheckCodes.TaskMadeBeforeSeal or RenewalCheckCodes.TaskHasNoSeal).ToList();
            var noRule = !right.Closed && !right.HistoryUnreadable && ExpectedRenewal.NoRuleApplies(right.Slots.Select(s => s.Plan.Expected))
                && !(right.FilingTypeCode is { } type && ExpectedRenewal.FilingTypesWithoutRenewalFee.ContainsKey(type));
            if (noRule)
            {
                var office = RenewalCheckColumns.OfficeOrMark(right.OfficeCode);
                _noRule[office] = _noRule.GetValueOrDefault(office) + 1;
            }

            _counts = _counts with
            {
                Planned = _counts.Planned + records.Count(r => r.Period is not null && r.Outcome.Results.All(IsPlanned)),
                Equal = _counts.Equal + records.Count(r => r.State.Code == RenewalCheckCodes.Equal),
                ToStart = _counts.ToStart + records.Count(IsToStart),
                CouldNotPlan = _counts.CouldNotPlan + Of(RenewalCheckCodes.CouldNotPlan),
                NoRule = _counts.NoRule + (noRule ? 1 : 0),
                CompletedNatively = _counts.CompletedNatively + check.Tasks.Count(t => t.Row is { Counts: true, State: RenewalTaskState.CompletedNatively }),
                SealMismatch = _counts.SealMismatch + Of(RenewalCheckCodes.TaskChangedOutside),
                MadeBeforeSeal = _counts.MadeBeforeSeal + Of(RenewalCheckCodes.TaskMadeBeforeSeal),
                HasNoSeal = _counts.HasNoSeal + Of(RenewalCheckCodes.TaskHasNoSeal),
                MissingSealDueSoon = _counts.MissingSealDueSoon + noSeal.Where(f => f.IsDueSoon(today)).Select(f => (f.Key.Slot, f.Period)).Distinct().Count(),
            };
            _sealDue = noSeal.Select(f => f.DueDate).Append(_sealDue).Min();
            _designItemRows += right.DesignItemRowsNotCompared;
            _unplaced.AddRange(check.Unplaced);
            return new RenewalRightResult(right.RightId)
            {
                Slots = [.. records.Select(r => new RenewalSlotResult(r.Key.Slot, r.State.Code, r.State.Reason, r.Period, check.InputsOf(r), IsToStart(r)))],
                Findings = write.Findings,
                Replaced = write.Replaced,
                LeftOut = check.LeftOut,
            };
        }

        private static bool IsPlanned(RenewalCheckResult result) => result.Code is not (RenewalCheckCodes.CouldNotPlan or RenewalCheckCodes.HistoryUnreadable);

        private static bool IsToStart(RenewalCheckRecord record) => record.Outcome.Results.Any(r => r.Next.HasFlag(RenewalCheckNext.Start));

        internal RenewalPageResult Result() => new()
        {
            Rights = _rights,
            Counts = _counts with { RowsIgnored = NotUsed.Count },
            NoRuleByOffice = _noRule,
            MissingSealEarliestDue = _sealDue,
            DesignItemRowsNotCompared = _designItemRows,
            RowsNotUsed = NotUsed,
            UnplacedTasks = _unplaced,
        };
    }
}
