using System.Globalization;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Evaluation.Cycles;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckStarterTests;
using static Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalStartFindingTests;
using Kind = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalStartKind;
using Rights = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckReaderWorld;
using Start = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalStartCodes;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>How often the check starts an evaluation for one period: two named cases, and days in a random order that are checked against what was seen to happen.</summary>
public sealed partial class RenewalStandingStartTests
{
    private const string AnotherLevel = "of another level";

    [Fact(DisplayName = "405o: the usable Action never ran, another Action of the right has an applied run with other inputs, and no start leaves a run: four starts, one a day, then a person is shown that the attempts are used")]
    public async Task StartsThatLeaveNoRun_BesideARunOfAnotherAction()
    {
        var period = await Period.CreateAsync("pay", DoNotRenew, ranWith: null);
        period.AnotherActionRan(new string('b', 32), "NONE");

        for (var day = 0; day < 8; day++)
        {
            await DayAsync(period.World, day);
            period.Started().Should().HaveCount(Math.Min(day + 1, 4), $"it is day {day}");
        }

        (await FoundAsync(period.World)).Should().Equal((1, Start.AttemptsUsed));
        var kept = (await period.World.World.RowsAsync()).Slot(RenewalCheckServiceWorld.Key(period.World.Stored.Slot))!;
        kept.Attempts.Should().Be(3);
        kept.AttemptsOf.Should().EndWith($":{RenewalStartDecision.MarkOf(period.LastRun)}", "the count is the one since the run with other inputs");
    }

    [Fact(DisplayName = "405o: no start leaves a run: three passes for the first inputs, one for the second, and none when the first ones come back; once a start for the second was made once more, the first have three again")]
    public async Task InputsThatComeBack_AndNoStartLeavesARun()
    {
        var period = await Period.CreateAsync("pay", DoNotRenew);
        var first = period.Pass(1);
        var day = 0;
        async Task DaysAsync(string instruction, int days, params string[] started)
        {
            await period.InstructAsync(instruction);
            var before = period.Started().Count;
            for (var of = 0; of < days; of++)
                await DayAsync(period.World, day++);
            period.Started().Skip(before).Should().Equal(started);
        }

        await DaysAsync(DoNotRenew, 5, first, first, first);
        await period.InstructAsync(AnotherLevel);
        var second = period.Pass(1);
        await DaysAsync(AnotherLevel, 1, second);
        await DaysAsync(DoNotRenew, 4);
        (await FoundAsync(period.World)).Should().Equal((1, Start.AttemptsUsed));

        // One count is kept for a slot: it is the second inputs' from their first repeat on.
        await DaysAsync(AnotherLevel, 1, second);
        await DaysAsync(DoNotRenew, 5, first, first, first);
        (await FoundAsync(period.World)).Should().Equal((1, Start.AttemptsUsed));
    }

    // ── Days in a random order ──

    private const int Stories = 120;

    [Fact(DisplayName = "405o: whatever order the instruction, the runs, the open work and the payment come in: at most three starts for the same inputs and cause, one a day, never the key of a run but to send it again, none for what is not the check's to change, and no day on which something differs and nobody is told")]
    public async Task DaysInAnyOrder()
    {
        var stories = new Story[Stories];
        await Parallel.ForAsync(0, Stories, async (seed, _) => stories[seed] = await Story.PlayAsync(seed));

        var broken = stories.Where(s => s.Broken is not null).OrderBy(s => s.Days).ThenBy(s => s.Seed).ToList();
        broken.Select(b => b.Seed).Should().BeEmpty(broken.Count == 0 ? "" : $"{broken.Count} of {Stories} sequences break a rule ({string.Join(", ", broken.GroupBy(b => b.Broken![..1]).OrderBy(g => g.Key).Select(g => $"rule {g.Key}: {g.Count()}"))}). The shortest:\n{broken[0]}\n");

        // What the sequences are made for did happen in them.
        var seen = stories.SelectMany(s => s.Seen).GroupBy(s => s).ToDictionary(g => g.Key, g => g.Count());
        foreach (var what in new[] { Story.ThreeLost, Story.Returned, Story.ReturnedAfterOthers, Story.Kept, Story.Used, Story.KeptAway, Story.RowClosed, Story.OtherAction })
            seen.GetValueOrDefault(what).Should().BeGreaterThan(3, what);
    }

    /// <summary>
    /// One sequence of days for period 1 of right A. What happens is drawn from the seed; the real check runs once on most days, and sometimes once more on the same day. What may be started is worked out here from
    /// the list of what happened, and from nothing the check keeps.
    /// </summary>
    /// <remarks>
    /// <para>Rule 1, at most three starts for the same inputs: counted since the last run that was applied with other inputs, and since the last start for other inputs that was made once more, because one count
    /// is kept for a slot. A start that left no run, was the first one of a count and was followed by a start for other inputs is not counted: nothing tells of it. Whatever is counted, without a change of
    /// the instruction and without an applied run there are never more than three. The Action's own first evaluation is one more in both.</para>
    /// <para>Rule 4, the keys: one whose start left no run may be used again, because it asks the same question and has the same run. One that a run has is used only to send that run again, which failed and
    /// is not older than the last run that was applied with other inputs.</para>
    /// </remarks>
    private sealed class Story
    {
        internal const string ThreeLost = "three starts without a run", Returned = "inputs came back", ReturnedAfterOthers = "inputs came back after others were applied", Kept = "the count was kept while others were tried", Used = "the attempts are used",
            KeptAway = "a decision that is not the check's", RowClosed = "the open work was closed", OtherAction = "another Action's run was applied";

        private readonly Random _random;
        private readonly List<string> _log = [];
        private readonly List<(string Inputs, string Key, int Day)> _starts = [];

        /// <summary>Of each start, whether it was one made once more: of a run, or of the key that was started before it.</summary>
        private readonly List<bool> _isAgain = [];

        /// <summary>Of each start, whether it sent a run again.</summary>
        private readonly List<bool> _isOfARun = [];

        /// <summary>Of each start, whether a run came of it.</summary>
        private readonly List<bool> _hasRun = [];

        /// <summary>The place in <see cref="_starts"/> of each run that ended busy, by its key.</summary>
        private readonly Dictionary<string, int> _busyRuns = [];

        private readonly HashSet<string> _runs = [];

        /// <summary>The place in <see cref="_starts"/> since which neither the instruction changed nor a run was applied.</summary>
        private int _unchangedSince;

        /// <summary>The place in <see cref="_starts"/> at which a run was applied, with its inputs.</summary>
        private readonly List<(int At, string Inputs)> _applied = [];

        /// <summary>The fingerprint of each instruction's inputs.</summary>
        private readonly Dictionary<string, string> _inputsOf = [];

        private readonly double _lost, _busy;
        private Period _period = null!;
        private string[] _instructions = null!;
        private string _today = null!, _holds = null!;
        private string? _kept;
        private bool _hasRecord, _isOpen = true;

        private Story(int seed)
        {
            (Seed, _random) = (seed, new Random(seed));
            (_lost, _busy) = (seed % 4) switch { 0 => (0.9, 0.05), 1 => (0.5, 0.3), 2 => (0.1, 0.7), _ => (0.3, 0.3) };
        }

        private string Inputs => _inputsOf[_today];

        internal int Seed { get; }

        internal int Days { get; private set; }

        internal string? Broken { get; private set; }

        internal List<string> Seen { get; } = [];

        public override string ToString() => $"seed {Seed}, rule {Broken}\n  {string.Join("\n  ", _log)}";

        internal static async Task<Story> PlayAsync(int seed)
        {
            var story = new Story(seed);
            await story.BeginAsync();
            var days = story._random.Next(15, 26);
            for (var day = 0; day < days && story.Broken is null; day++)
                await story.DayAsync(day);
            return story;
        }

        private bool Chance(double of) => _random.NextDouble() < of;

        private async Task BeginAsync()
        {
            _instructions = [DoNotRenew, PayAuto, Ask, AnotherLevel];
            _random.Shuffle(_instructions);
            _instructions = _instructions[..3];
            _holds = new[] { "none", "pay", "abandon" }[_random.Next(3)];
            var ran = Chance(0.6) ? "other inputs" : null;
            _period = await Period.CreateAsync(_holds, _instructions[0], ran);
            foreach (var instruction in _instructions)
                _inputsOf[instruction] = await _period.InputsOfAsync(instruction, _holds);
            _today = _instructions[0];
            await _period.InstructAsync(_today);
            if (_holds == "abandon" && Chance(0.6))
                Open(false);
            _log.Add($"the row holds {_holds}, the instruction is {_today}, {(ran is null ? "no run" : "one run with other inputs")}, {(_isOpen ? "open Tasks" : "no open Task")}");
        }

        private void Open(bool isOpen)
        {
            _period.DueTaskIsOpen(isOpen);
            _isOpen = isOpen;
        }

        private static string Decides(string instruction) => instruction switch { PayAuto => "pay", DoNotRenew or AnotherLevel => "abandon", _ => "none" };

        private static string PlanOf(string holds) => holds switch { "pay" => PayAuto, "abandon" => DoNotRenew, _ => "NONE" };

        // ── What happens ──

        private async Task DayAsync(int day)
        {
            Days = day + 1;
            _log.Add($"day {day}:");
            await HappensAsync();
            if (Chance(0.12))
            {
                Say("the check does not run");
                return;
            }

            var started = _period.Started().Count;
            await RenewalCheckStarterTests.DayAsync(_period.World, day);
            await LookAsync(started, day);

            // Later on the same day: the instruction goes to and fro, and a tick looks at what was started again.
            for (var more = 0; more < 2 && Broken is null && Chance(0.25); more++)
            {
                if (Chance(0.7))
                    await InstructAsync();
                _period.World.Clock.Advance(TimeSpan.FromHours(3));
                started = _period.Started().Count;
                await _period.World.TickAsync();
                await LookAsync(started, day, isWalk: false);
            }
        }

        private void Say(string what) => _log[^1] += " " + what + ";";

        private async Task HappensAsync()
        {
            if (_kept is not null && Chance(0.35))
            {
                _period.Holds(_holds);
                Say("the decision is the check's again");
                _kept = null;
            }

            if (Chance(0.35))
                await InstructAsync();
            if (_holds == "abandon" && !_hasRecord && Chance(0.25))
            {
                Open(!_isOpen);
                Say(_isOpen ? "the open work is opened" : "the open work is closed");
                if (!_isOpen)
                    Seen.Add(RowClosed);
            }

            if (Chance(0.07))
            {
                var of = _instructions[_random.Next(3)];
                _period.AnotherActionRan(_inputsOf[of], PlanOf(Decides(of)));
                _applied.Add((_starts.Count, _inputsOf[of]));
                _unchangedSince = _starts.Count;
                Say($"another Action's run is applied with {of}");
                Seen.Add(OtherAction);
                if (_kept is null && Chance(0.5))
                {
                    _period.Holds(_holds = Decides(of));
                    Say($"the row holds {_holds}");
                }
            }

            if (_kept is null && Chance(0.06))
            {
                _kept = (_holds, _random.Next(3)) switch
                {
                    ("pay", 0) => "a payment is under way",
                    ("abandon", 0) => "the last day to pay has passed",
                    (not "none", 1) => "the decision is not known",
                    _ => "the payment step is not known",
                };
                _period.KeepAway(_kept);
                Say(_kept);
                Seen.Add(KeptAway);
            }
        }

        private async Task InstructAsync()
        {
            var to = _instructions[_random.Next(3)];
            if (to == _today)
                return;
            await _period.InstructAsync(to);
            (_today, _unchangedSince) = (to, _starts.Count);
            Say($"the instruction is {to}");
        }

        /// <summary>What becomes of the evaluation that was started.</summary>
        private void Ends(string key)
        {
            var what = _random.NextDouble();
            if (what < _lost)
            {
                Say("no run comes of it");
                return;
            }

            if (what < _lost + _busy)
            {
                _period.Ends(key, Inputs, IpRenewalPeriodRules.BusyCode, null, isKeptAway: false);
                _runs.Add(key);
                _busyRuns[key] = _starts.Count;
                Say("its run ends busy");
                return;
            }

            _runs.Add(key);
            _busyRuns.Remove(key);

            // The run is applied: the row holds what the instruction decides, and the record is made unless a row keeps its place.
            _holds = Decides(_today);
            var isRecorded = false;
            if (_holds == "abandon" && !_hasRecord)
            {
                isRecorded = Chance(0.5);
                Open(!isRecorded);
            }
            else if (_holds != "abandon")
            {
                Open(true);
            }

            _period.Ends(key, Inputs, null, PlanOf(_holds), isKeptAway: _holds == "abandon" && !isRecorded && !_hasRecord);
            if (isRecorded)
                _period.AddRecord();
            _hasRecord |= isRecorded;
            _period.Holds(_holds);
            _applied.Add((_starts.Count, Inputs));
            _unchangedSince = _starts.Count;
            Say($"its run is applied{(isRecorded ? " and makes the record" : "")}");
        }

        // ── The rules ──

        private async Task LookAsync(int before, int day, bool isWalk = true)
        {
            // The Action's own evaluation has no pass key of its own in its job.
            var started = _period.Started().Skip(before).Select(k => k ?? EvaluateActionJobHandler.DefaultPassKey).ToList();
            foreach (var key in started)
            {
                Say($"STARTED {Short(key)}");
                Judge(key, day);
                _starts.Add((Inputs, key, day));
                Ends(key);
                _hasRun.Add(_runs.Contains(key));
            }

            if (Broken is not null || started.Count > 0 || !isWalk || !(Differs() || LacksTheRecord()))
                return;

            // 3: nothing was started, so somebody is told or the check waits.
            var kept = await KeptAsync(_period.World);
            var found = await _period.World.World.FindingsAsync();
            if (kept.Code == Start.AttemptsUsed)
                Seen.Add(Used);
            Say($"told: {string.Join(", ", found.Select(f => f.Code))} {kept.Code}");
            if (!found.Any(f => f.Period is null or 1) && kept.Kind is not (Kind.Wait or Kind.Started))
                Broken = "3: something differs, and there is neither a start, nor a finding, nor a wait";
        }

        private void Judge(string key, int day)
        {
            const string own = EvaluateActionJobHandler.DefaultPassKey;
            if (RenewalCheckPassKey.TryParse(key) is { } pass && pass.Fingerprint != Inputs)
                throw new InvalidOperationException("The start is not for today's inputs.");

            // Since a run was applied with other inputs than today's, and since a start for other inputs was made once more.
            var mark = _applied.Where(a => a.Inputs != Inputs).Select(a => a.At).DefaultIfEmpty(0).Max();
            var since = Math.Max(mark, Enumerable.Range(0, _starts.Count).Where(at => _starts[at].Inputs != Inputs && _isAgain[at]).Select(at => at + 1).DefaultIfEmpty(0).Max());
            var isCounting = false;
            var counted = 0;
            for (var at = since; at < _starts.Count; at++)
            {
                if (_starts[at].Inputs != Inputs)
                    continue;
                isCounting |= _isAgain[at] && (at > since || _isOfARun[at]); // the first one of a count is no repeat in it
                if (isCounting || _hasRun[at] || at == _starts.Count - 1 || _starts[at + 1].Inputs == Inputs)
                    counted++;
            }

            var unchanged = _starts.Skip(_unchangedSince).ToList();
            var isFirstOfOwn = key == own || _starts.Skip(since).Any(s => s.Key == own);

            if (counted == 2 && !_hasRun[^1] && _starts[^1].Key == key)
                Seen.Add(ThreeLost);
            if (_starts.Count > 0 && _starts[^1].Inputs != Inputs && counted > 0)
                Seen.Add(Kept);
            if (_starts.Count > 0 && _starts[^1].Inputs != Inputs && _starts.Skip(mark).Any(s => s.Inputs == Inputs))
                Seen.Add(Returned);
            if (mark > 0 && _starts.Take(mark).Any(s => s.Inputs == Inputs) && !_starts.Skip(mark).Any(s => s.Inputs == Inputs))
                Seen.Add(ReturnedAfterOthers);

            var most = isFirstOfOwn ? 4 : 3;
            Broken = _kept is not null ? $"5: something is started while {_kept}"
                : counted + 1 > most ? $"1: it is start {counted + 1} for the same inputs and cause"
                : unchanged.Count + 1 > most ? $"1: it is start {unchanged.Count + 1} since the last change"
                : _starts.Exists(s => s.Inputs == Inputs && s.Day == day) ? "2: it is the second start of the day for the same inputs"
                : _runs.Contains(key) && !(_busyRuns.TryGetValue(key, out var ended) && ended >= mark) ? "4: a run that is done has the key"
                : null;
            _isOfARun.Add(_runs.Contains(key));
            _isAgain.Add(_isOfARun[^1] || (_starts.Count > 0 && _starts[^1].Key == key));
        }

        private bool Differs() => Decides(_today) != _holds;

        private bool LacksTheRecord() => _holds == "abandon" && !_hasRecord && !_isOpen;

        private string Short(string key) => RenewalCheckPassKey.TryParse(key) is { } pass ? $"pass {pass.Attempt} for {_today}" : key;
    }

    private sealed partial class Period
    {
        private readonly Dictionary<string, string> _evaluatedAt = [];
        private int _evaluations;

        /// <summary>The fingerprint the inputs have with an instruction, which becomes today's.</summary>
        public async Task<string> InputsOfAsync(string instruction, string holds)
        {
            Holds("none"); // An open period is the expected one.
            await InstructAsync(instruction);
            Holds(holds);
            return _today;
        }

        /// <summary>An Action of the right that can't be run any more has a run that was applied to the period.</summary>
        public void AnotherActionRan(string inputs, string standing)
        {
            var other = World.Stored.AddCompletion(1, Rights.GrantCode, change: r =>
            {
                r[EngineEventColumns.IntentKey] = Rights.KeyOf(Guid.NewGuid(), "none");
                r[EngineEventColumns.BaseDate] = Granted;
                r[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Cancelled);
            }).Id;
            AddEnded(other, EvaluateActionJobHandler.DefaultPassKey, inputs, null, standing, isKeptAway: false);
        }

        /// <summary>The evaluation with <paramref name="key"/> ended: with an error, or applied. One that is taken up again keeps the time of its evaluation.</summary>
        public void Ends(string key, string inputs, string? error, string? standing, bool isKeptAway) => AddEnded(_action, key, inputs, error, standing, isKeptAway);

        public void Holds(string what)
        {
            Row.Attributes.Remove(IpRenewalPeriodWriter.GraceEndColumn);
            switch (what)
            {
                case "pay": Hold(null, Pay, Standing, ToPay); break;
                case "abandon": Hold(IpFactCodes.OutcomeAbandoned, Abandon, Standing, null); break;
                default: Hold(null, null, null, null); break;
            }
        }

        /// <summary>The decision of the row is not the check's to change.</summary>
        public void KeepAway(string why)
        {
            switch (why)
            {
                case "the decision is not known": Row[IpRenewalDecisionRules.DecisionColumn] = new OptionSetValue((int)Unknown); break;
                case "the payment step is not known": Row[IpRenewalDecisionRules.PipelineColumn] = new OptionSetValue((int)Unknown); break;
                default: Keep(); break;
            }
        }

        /// <summary>The due Task is the open work of the period; its other Tasks are closed when it is.</summary>
        public void DueTaskIsOpen(bool isOpen)
        {
            CloseTheTasks();
            if (isOpen)
                RenewalCheckServiceWorld.Close(Tasks.Due, null, EventStatusCode.Open);
        }

        public void AddRecord() =>
            World.Stored.AddTask("period:1/" + RenewalMembers.DoNotPay, run: LastRun, change: r => RenewalCheckServiceWorld.Close(r, null, EventStatusCode.Closed));

        private void AddEnded(Guid action, string key, string inputs, string? error, string? standing, bool isKeptAway)
        {
            var name = $"{action:N}{key}";
            if (!_evaluatedAt.TryGetValue(name, out var at))
                at = _evaluatedAt[name] = new DateTime(2026, 12, 20, 9, 0, 0).AddMinutes(_evaluations++).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            LastRun = World.Stored.AddRun(
                action: action, pass: key, status: error is null ? RulesRunStatus.Completed : RulesRunStatus.Failed, error: error,
                inputs: Inputs(inputs, RenewalInputsFingerprint.PlannerNumber), standing: standing, evaluatedAt: at, modifiedOn: World.Clock.GetUtcNow().UtcDateTime.AddMinutes(1),
                diagnostic: isKeptAway
                    ? new RunDiagnostic(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, Rights.FeeRule, "period:1", Code: ExecutorCodes.PeriodOpenSideKept, RowIds: [Tasks.Due.Id])
                    : null,
                intents: error is not null
                    ? [("row", "Failed", error, null)]
                    : [("row", "AlreadyApplied", null, null), .. Tasks.ByMember.Select(t => (t.Key, "AlreadyApplied", (string?)null, (Guid?)t.Value.Id)),
                        .. isKeptAway ? [(RenewalMembers.DoNotPay, "NotChosen", (string?)ExecutorCodes.PeriodOpenSideKept, (Guid?)null)] : ((string, string, string?, Guid?)[])[]]);
        }
    }
}
