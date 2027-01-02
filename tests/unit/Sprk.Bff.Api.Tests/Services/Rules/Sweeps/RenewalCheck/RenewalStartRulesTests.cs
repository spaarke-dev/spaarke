using FluentAssertions;
using NodaTime;
using Spaarke.Rules.Evaluation.Cycles;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Xunit;
using Kind = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalStartKind;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>Task 405o: what the renewal check would start for one slot, what waits and what a person is shown.</summary>
public class RenewalStartRulesTests
{
    private const string Slot = "PAT-ANNUITY";
    private const string Type = "ASSET.FILING.RECORDED";
    private const int Period = 4;
    private const int Planner = RenewalInputsFingerprint.PlannerNumber;

    private static readonly Guid Action = Guid.Parse("405a0000-0000-4000-8000-000000000001");
    private static readonly Guid Right = Guid.Parse("405a0000-0000-4000-8000-000000000002");
    private static readonly Guid AnotherAction = Guid.Parse("405a0000-0000-4000-8000-000000000003");
    private static readonly LocalDate Base = new(2020, 5, 4);
    private static readonly string Today = new('a', 32);
    private static readonly string Before = new('b', 32);
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 2, 0, 0, TimeSpan.Zero);

    private static RenewalStartSlot Found(string code = RenewalCheckCodes.Start, string? reason = null, int period = Period, string? fingerprint = "today") => new()
    {
        Slot = Slot,
        Period = period,
        DueDate = new LocalDate(2027, 5, 4).PlusYears(period),
        Fingerprint = fingerprint == "today" ? Today : fingerprint,
        Results = [new RenewalCheckResult(code) { Period = period, Reason = reason }],
    };

    private static string Pass(int attempt, string? fingerprint = null, int planner = Planner, int period = Period) => RenewalCheckPassKey.Of(planner, period, fingerprint ?? Today, attempt)!.ToString();

    /// <summary>A run that ended; <paramref name="recorded"/> is the fingerprint its plan was made from.</summary>
    private static RenewalKnownRun Run(
        RulesRunStatus status = RulesRunStatus.Completed, string? code = null, string? recorded = null, string pass = "evaluate", Guid? action = null, int planner = Planner, string type = Type,
        string date = "2020-05-04", Guid? right = null, int hoursAgo = 48, int format = RenewalInputsFingerprint.TextFormat, bool lostPlan = false, bool plansNothing = false,
        RunExecution? execution = null, int period = Period, string? notRaised = null, string? refused = null, RenewalNoRecord? noRecord = null)
    {
        var state = new RulesRunState
        {
            RunId = Guid.NewGuid(),
            ActionEventId = action ?? Action,
            RightId = Right,
            PassKey = pass,
            Status = status,
            ErrorCode = status == RulesRunStatus.Failed ? code : null,
            PlanStored = lostPlan,
            RenewalInputs = recorded is null ? null : new RenewalInputs(format, planner, type, date, right ?? Right, null, [new RenewalPeriodInput("R", Slot, period, recorded)]),
            Execution = execution,
        };
        var ended = status is RulesRunStatus.Completed or RulesRunStatus.CompletedWithDiagnostics;
        var isNotCurrent = execution?.Code == EvaluateActionJobHandler.CheckPassNotCurrentCode;
        var speaks = recorded is not null || (ended && !plansNothing && !isNotCurrent);
        var periods = new Dictionary<(string, int), bool>();
        var refusals = new Dictionary<(string, int), RenewalRunPeriod>();
        if (speaks)
        {
            periods[(Slot, period)] = ended && code is null;
            refusals[(Slot, period)] = new RenewalRunPeriod(status == RulesRunStatus.InProgress ? null : code, [])
            {
                NotRaised = notRaised,
                NoRecord = noRecord,
                Refused = refused ?? (status == RulesRunStatus.InProgress || (ended && Waits.Contains(code)) ? null : code),
            };
        }

        var written = Now.AddHours(-hoursAgo);
        return new RenewalKnownRun(state.ActionEventId, "2026-12-01T09:00:00Z", written, status == RulesRunStatus.Failed ? code ?? "Failed" : null, ended && !isNotCurrent, speaks || plansNothing, periods)
        {
            State = state,
            Evidence = new RenewalRunEvidence(state.RunId, "2026-12-01T09:00:00Z", status == RulesRunStatus.InProgress, written, speaks ? null : code, refusals),
        };
    }

    /// <summary>The codes a part that waits for a person is stored with; without one it is its state.</summary>
    private static readonly string?[] Waits =
    [
        nameof(IntentState.AwaitingConfirmation), nameof(IntentState.Drafted), nameof(IntentState.ReviewItem), ExecutorCodes.HeldItemUpdated, ExecutorCodes.PeriodTaskLookalike,
    ];

    private static RenewalKnownRun Failed(string code, string? recorded, string pass = "evaluate") => Run(RulesRunStatus.Failed, code, recorded, pass);

    private static RenewalKnownRun NotCurrent(int attempt) => Run(RulesRunStatus.CompletedWithDiagnostics, pass: Pass(attempt),
        execution: new RunExecution(EvaluateActionJobHandler.NothingToExecute, EvaluateActionJobHandler.CheckPassNotCurrentCode));

    private static RenewalStartReads Reads(params RenewalKnownRun[] runs) => new()
    {
        RightId = Right,
        Action = new RenewalUsableAction(Action, Type, Base),
        Runs = runs,
        OfAction = new RenewalActionRuns(runs.Count(r => r.ActionId == Action), HasUntrusted: false),
    };

    private static RenewalAttemptRun[] Attempts(params bool[] appliedNothing) => [.. appliedNothing.Select((nothing, i) => new RenewalAttemptRun(i + 1, IsTrusted: true, nothing))];

    /// <summary>The count that is kept for today's inputs since the run <paramref name="since"/>, the last one that was applied with other inputs; null: there was none.</summary>
    private static RenewalKeptCount Kept(int times, RenewalKnownRun? since = null) => new(RenewalStartDecision.MarkOf(since?.State!.RunId), times);

    private static RenewalStartDecision Decide(RenewalStartReads reads, RenewalStartSlot? slot = null) => RenewalStartRules.Decide(slot ?? Found(), reads, Now);

    private static void IsCheckPass(RenewalStartDecision decision, int attempt, bool isShown = false, int resent = 0) =>
        decision.Should().Be(new RenewalStartDecision(Kind.CheckPass) { ActionId = Action, PassKey = Pass(attempt), IsShown = isShown, Resent = resent, Mark = decision.Mark });

    private static void Is(RenewalStartDecision decision, Kind kind, string? code) => decision.Should().Be(new RenewalStartDecision(kind, code));

    // ── Nothing ran yet ──

    [Theory(DisplayName = "405o: a period that lacks something, with a usable Action and no run of it, gets the Action's own evaluation; once a run is there it does not")]
    [InlineData(RenewalCheckCodes.Start)]
    [InlineData(RenewalCheckCodes.TaskMissing)]
    public void NoRun(string found)
    {
        Decide(Reads(), Found(found)).Should().Be(new RenewalStartDecision(Kind.Evaluate) { ActionId = Action, PassKey = "evaluate" });
        IsCheckPass(Decide(Reads(Run(plansNothing: true)), Found(found)), 1);
    }

    [Theory(DisplayName = "405o: a period where nothing is missing starts nothing, and needs no read")]
    [InlineData(RenewalCheckCodes.Equal)]
    [InlineData(RenewalCheckCodes.OtherDueDate)]
    [InlineData(RenewalCheckCodes.NeedsConfirming)]
    public void NothingMissing(string found) => RenewalStartRules.WithoutReads(Found(found)).Should().Be(RenewalStartDecision.None);

    // ── A failed run ──

    [Fact(DisplayName = "405o: a failed run is sent again only when today's inputs, the planner and its Action are those of its plan")]
    public void FailedRun_OfTheSamePlan()
    {
        Decide(Reads(Failed(IpRenewalPeriodRules.ChangedCode, Today))).Should().Be(new RenewalStartDecision(Kind.Resend) { ActionId = Action, PassKey = "evaluate", Resent = 1 });

        foreach (var other in new[]
                 {
                     Run(RulesRunStatus.Failed, IpRenewalPeriodRules.ChangedCode, Before),
                     Run(RulesRunStatus.Failed, IpRenewalPeriodRules.ChangedCode, Today, planner: Planner - 1),
                     Run(RulesRunStatus.Failed, IpRenewalPeriodRules.ChangedCode, Today, format: RenewalInputsFingerprint.TextFormat - 1),
                     Run(RulesRunStatus.Failed, IpRenewalPeriodRules.ChangedCode, Today, type: "ASSET.GRANT.RECORDED"),
                     Run(RulesRunStatus.Failed, IpRenewalPeriodRules.ChangedCode, Today, date: "2020-05-05"),
                     Run(RulesRunStatus.Failed, IpRenewalPeriodRules.ChangedCode, Today, right: AnotherAction),
                     Run(RulesRunStatus.Failed, IpRenewalPeriodRules.ChangedCode, Today, pass: "again"),
                     Run(RulesRunStatus.Failed, IpRenewalPeriodRules.ChangedCode),
                 })
            IsCheckPass(Decide(Reads(other)), 1);
    }

    [Fact(DisplayName = "405o: a failed run of another Action is never sent again; the usable Action gets its own start")]
    public void FailedRun_OfAnotherAction()
    {
        var other = Run(RulesRunStatus.Failed, IpRenewalPeriodRules.ChangedCode, Today, action: AnotherAction);
        Decide(Reads(other)).Kind.Should().Be(Kind.Evaluate);
        IsCheckPass(Decide(Reads(Run(plansNothing: true), other)), 1);
    }

    /// <summary>A run of another Action that ended, or stands, before it planned any period.</summary>
    private static RenewalKnownRun OfAnother(string? code, RulesRunStatus status = RulesRunStatus.Failed, int hoursAgo = 48) => Run(status, code, action: AnotherAction, hoursAgo: hoursAgo);

    [Fact(DisplayName = "405o: a run of another Action that planned no period says nothing of this one: neither its final failure nor its passing one stands for the usable Action's own run")]
    public void ARunOfAnotherAction_WithoutAPeriod()
    {
        Decide(Reads(OfAnother(IpRenewalPeriodRules.IdForeignCode))).Should().Be(new RenewalStartDecision(Kind.Evaluate) { ActionId = Action, PassKey = "evaluate" });
        IsCheckPass(Decide(Reads(OfAnother(IpRenewalPeriodRules.IdForeignCode), Run(plansNothing: true))), 1);

        var later = OfAnother(EvaluateActionJobHandler.RunFaultCode);
        Is(Decide(Reads(Run(code: IpRenewalPeriodRules.IdForeignCode, recorded: Today), later)), Kind.Show, IpRenewalPeriodRules.IdForeignCode);
        Decide(Reads(Run(code: ExecutorCodes.HeldItemUpdated, recorded: Today), later), Found() with { HeldPeriods = [Period] }).Should().Be(RenewalStartDecision.None);
        Is(Decide(Reads(Run(recorded: Today), later)), Kind.Show, RenewalStartCodes.RunCompleted);

        // It is the last word when it names the period, and so is the usable Action's own run whatever it planned.
        Is(Decide(Reads(Run(recorded: Before), Run(RulesRunStatus.Failed, IpRenewalPeriodRules.IdForeignCode, Today, action: AnotherAction))), Kind.Show, IpRenewalPeriodRules.IdForeignCode);
        Is(Decide(Reads(Run(recorded: Before), Failed(IpRenewalPeriodRules.IdForeignCode, null))), Kind.Show, IpRenewalPeriodRules.IdForeignCode);
    }

    [Fact(DisplayName = "405o: while a run of any Action of the right works and has no plan yet, the period waits; one that stopped is not waited for")]
    public void ARunOfAnotherAction_ThatWorks()
    {
        Is(Decide(Reads(OfAnother(null, RulesRunStatus.InProgress, hoursAgo: 1))), Kind.Wait, RenewalStartCodes.RunInProgress);
        Decide(Reads(OfAnother(null, RulesRunStatus.InProgress, hoursAgo: 2))).Kind.Should().Be(Kind.Evaluate);
    }

    [Fact(DisplayName = "405o: a failed check pass with today's inputs is sent again under its own key")]
    public void FailedRun_OfACheckPass() =>
        Decide(Reads(Failed(IpRenewalPeriodRules.BusyCode, Today, Pass(1))) with { Attempts = Attempts(false) })
            .Should().Be(new RenewalStartDecision(Kind.Resend) { ActionId = Action, PassKey = Pass(1), Resent = 1 });

    [Theory(DisplayName = "405o: sending a run again counts as an attempt: three for one set of inputs, shown from the first repeat, once a day")]
    [InlineData(0, 48, Kind.Resend, null, false)]
    [InlineData(1, 48, Kind.Resend, null, false)]
    [InlineData(2, 48, Kind.Resend, null, true)]
    [InlineData(3, 48, Kind.Show, RenewalStartCodes.AttemptsUsed, false)]
    [InlineData(1, 1, Kind.Wait, RenewalStartCodes.TriedToday, false)]
    [InlineData(0, 1, Kind.Resend, null, false)]
    internal void ResendsAreCounted(int resent, int hoursAgo, RenewalStartKind kind, string? code, bool isShown)
    {
        var decision = Decide(Reads(Run(RulesRunStatus.Failed, IpRenewalPeriodRules.BusyCode, Today, hoursAgo: hoursAgo)) with { Resent = Kept(resent) });
        (decision.Kind, decision.Code, decision.IsShown).Should().Be((kind, code, isShown));
    }

    // ── The right's family ──

    /// <summary>The codes of a run that ended because the right's family was not known.</summary>
    public static TheoryData<string> FamilyCodes => new(IpRenewalPeriodRules.FamilyUnknownCode, EvaluateActionJobHandler.FamilyUnreadableCode);

    [Theory(DisplayName = "405o: a renewal decision needs the right's family: while it is not known a period that lacks something waits, and nothing is read for it")]
    [InlineData(RenewalCheckCodes.Start)]
    [InlineData(RenewalCheckCodes.TaskMissing)]
    public void AFamilyThatIsNotKnown(string found)
    {
        var slot = Found(found) with { FamilyIsUnknown = true };

        Is(RenewalStartRules.WithoutReads(slot)!, Kind.Wait, RenewalStartCodes.FamilyUnknown);
        Is(Decide(Reads(), slot), Kind.Wait, RenewalStartCodes.FamilyUnknown);
        Is(Decide(Reads(Failed(IpRenewalPeriodRules.FamilyUnknownCode, Today)) with { Resent = Kept(9) }, slot), Kind.Wait, RenewalStartCodes.FamilyUnknown);
        RenewalStartRules.WithoutReads(Found(RenewalCheckCodes.Equal) with { FamilyIsUnknown = true }).Should().Be(RenewalStartDecision.None);
    }

    [Theory(DisplayName = "405o: a run that ended for the right's family is taken up again under its own key once the family is known, however often it was refused, and that is not counted")]
    [MemberData(nameof(FamilyCodes))]
    public void ARunThatEndedForTheFamily(string code)
    {
        foreach (var resent in new[] { 0, 3, 50 })
        {
            Decide(Reads(Failed(code, Today)) with { Resent = Kept(resent) })
                .Should().Be(new RenewalStartDecision(Kind.Resend) { ActionId = Action, PassKey = "evaluate", IsNotCounted = true, Resent = resent });
        }

        // A check pass too, also number nine, and also when it planned nothing: it is evaluated from the beginning.
        foreach (var recorded in new[] { Today, null })
        {
            Decide(Reads(Failed(code, recorded, Pass(9))) with { Attempts = [new RenewalAttemptRun(9, IsTrusted: true, IsNotReal: true)], Resent = Kept(50) })
                .Should().Be(new RenewalStartDecision(Kind.Resend) { ActionId = Action, PassKey = Pass(9), IsNotCounted = true, Resent = 50 });
        }
    }

    [Theory(DisplayName = "405o: a run that ended for the right's family and is not of today's inputs is followed by a check pass, however many of them were refused for it")]
    [MemberData(nameof(FamilyCodes))]
    public void AnEarlierRunThatEndedForTheFamily(string code)
    {
        IsCheckPass(Decide(Reads(Failed(code, null))), 1);
        IsCheckPass(Decide(Reads(Failed(code, Before, Pass(4, Before)))), 1);
        IsCheckPass(Decide(Reads(Failed(code, Before)) with { Attempts = Attempts(true, true, true, true) }), 5);
    }

    [Theory(DisplayName = "405o: for one right a run that ended for the family today is the only one of the day, also for its other periods; on the next day one is started")]
    [InlineData(1, RenewalStartCodes.TriedToday, RenewalStartCodes.TriedToday)]
    [InlineData(48, null, RenewalStartCodes.EarlierPeriodFirst)]
    public void OnceADayForOneRight(int hoursAgo, string? first, string second)
    {
        var start = new RenewalStartDecision(Kind.CheckPass) { ActionId = Action, PassKey = Pass(1) };
        (RenewalStartSlot, RenewalStartDecision)[] slots = [(Found(), start), (Found(period: Period + 1) with { Slot = "another" }, start)];

        var decided = RenewalStartRules.OfRight(slots, [Run(RulesRunStatus.Failed, IpRenewalPeriodRules.FamilyUnknownCode, Today, Pass(1), hoursAgo: hoursAgo)], Now);

        (decided[Slot].Code, decided["another"].Code).Should().Be((first, second));
        RenewalStartRules.OfRight(slots, [Run(RulesRunStatus.Failed, IpRenewalPeriodRules.BusyCode, Today, Pass(1), hoursAgo: 1)], Now)[Slot].Should().Be(start, "the test's premise");
    }

    /// <summary>A period with its row, which has other dates or covers others than today's plan, and with a Task that is not made.</summary>
    private static RenewalStartSlot WithItsRow(string code) =>
        Found(RenewalCheckCodes.TaskMissing) with { Results = [new RenewalCheckResult(code) { Period = Period, Member = RenewalMembers.Row }, new RenewalCheckResult(RenewalCheckCodes.TaskMissing) { Period = Period }] };

    public static TheoryData<string, string> RowsAndFamilyCodes => new()
    {
        { RenewalCheckCodes.OtherDueDate, IpRenewalPeriodRules.FamilyUnknownCode },
        { RenewalCheckCodes.OtherDueDate, EvaluateActionJobHandler.FamilyUnreadableCode },
        { RenewalCheckCodes.OtherPeriodsCovered, IpRenewalPeriodRules.FamilyUnknownCode },
        { RenewalCheckCodes.OtherPeriodsCovered, EvaluateActionJobHandler.FamilyUnreadableCode },
    };

    [Theory(DisplayName = "405o: a check pass that ended for the right's family is taken up again also beside an open row with another due date or other covered periods, once a day")]
    [MemberData(nameof(RowsAndFamilyCodes))]
    public void APassThatEndedForTheFamily_BesideARowThatDiffers(string row, string code)
    {
        var slot = WithItsRow(row);
        foreach (var recorded in new[] { Today, null })
        {
            var reads = Reads(Failed(code, recorded, Pass(2))) with { Attempts = Attempts(true, true) };
            var again = new RenewalStartDecision(Kind.Resend) { ActionId = Action, PassKey = Pass(2), IsNotCounted = true };
            Decide(reads, slot).Should().Be(again);
            Decide(reads with { Attempts = Attempts(false, true) }, slot).Should().Be(again, "an earlier real attempt changes nothing of it");
            Is(Decide(Reads(Run(RulesRunStatus.Failed, code, recorded, Pass(2), hoursAgo: 1)) with { Attempts = Attempts(true, true) }, slot), Kind.Wait, RenewalStartCodes.TriedToday);
        }
    }

    [Theory(DisplayName = "405o: beside an open row with another due date or other covered periods a check pass with today's inputs that ended in any other way is shown")]
    [MemberData(nameof(RowsAndFamilyCodes))]
    public void APassThatEndedOtherwise_BesideARowThatDiffers(string row, string code)
    {
        var slot = WithItsRow(row);
        RenewalKnownRun[] others =
        [
            Failed(IpRenewalPeriodRules.BusyCode, Today, Pass(2)), Failed(EvaluateActionJobHandler.RunFaultCode, null, Pass(2)), Run(code: IpRenewalPeriodRules.BusyCode, recorded: Today, pass: Pass(2)),
            Run(recorded: Today, pass: Pass(2)),
        ];
        foreach (var other in others)
        {
            Is(Decide(Reads(other) with { Attempts = Attempts(true, false) }, slot), Kind.Show, row);
            Is(Decide(Reads(Failed(code, Today, Pass(1)), other) with { Attempts = Attempts(true, false) }, slot), Kind.Show, row);
        }
    }

    // ── The refusal codes ──

    public static TheoryData<string> Codes => new(RenewalAttemptRules.ByCode.Keys.Append("a.code.nobody.knows"));

    [Theory(DisplayName = "405o: every refusal code decides through the one table, for a run that ended well and for one that failed; a code the table does not name is shown")]
    [MemberData(nameof(Codes))]
    public void EveryRefusalCode(string code)
    {
        foreach (var status in new[] { RulesRunStatus.Completed, RulesRunStatus.Failed })
        {
            var changed = Decide(Reads(Run(status, code, Before)), Found(RenewalCheckCodes.RunNotApplied, code));
            var same = Decide(Reads(Run(status, code, Today)), Found(RenewalCheckCodes.RunNotApplied, code));
            var repeated = Decide(Reads(Run(status, code, Today, Pass(1))) with { Attempts = Attempts(false) }, Found(RenewalCheckCodes.RunNotApplied, code));
            switch (RenewalAttemptRules.NextOf(code))
            {
                case RenewalNextAttempt.OnceADay:
                    changed.Kind.Should().Be(Kind.CheckPass);
                    same.Kind.Should().Be(status == RulesRunStatus.Failed ? Kind.Resend : Kind.CheckPass);
                    repeated.Kind.Should().Be(status == RulesRunStatus.Failed ? Kind.Resend : Kind.CheckPass);
                    break;
                case RenewalNextAttempt.WhenTheRightIsOpen or RenewalNextAttempt.WhenTheScopeChanges:
                    changed.Kind.Should().Be(Kind.CheckPass);
                    same.Starts.Should().BeTrue();
                    Is(repeated, Kind.Wait, code);
                    break;
                case RenewalNextAttempt.WhenTheInputsChange:
                    changed.Kind.Should().Be(Kind.CheckPass);
                    Is(same, Kind.Wait, code);
                    Is(repeated, Kind.Wait, code);
                    break;
                default:
                    foreach (var decision in new[] { changed, same, repeated })
                        Is(decision, Kind.Show, code);
                    break;
            }
        }
    }

    [Fact(DisplayName = "405o: a refusal that waits for other inputs waits as well when its run recorded none")]
    public void RefusalWithoutInputs() => Is(Decide(Reads(Run(code: IpRenewalPeriodRules.PeriodNotOpenCode))), Kind.Wait, IpRenewalPeriodRules.PeriodNotOpenCode);

    [Theory(DisplayName = "405o: a period held while the switch was off gets one check pass now that it is on, and is shown when that is held too; a period that was not reached is for a person")]
    [InlineData(ExecutorCodes.HandlerNotAvailable, true)]
    [InlineData(RaiseRenewalHandler.Codes.SwitchedOff, true)]
    [InlineData(nameof(IntentState.NotReached), false)]
    public void HeldWhileTheSwitchWasOff(string code, bool starts)
    {
        var first = Decide(Reads(Run(code: code, recorded: Today)));
        if (starts)
            IsCheckPass(first, 1);
        else
            Is(first, Kind.Show, code);
        Is(Decide(Reads(Run(code: code, recorded: Today, pass: Pass(1))) with { Attempts = Attempts(false) }), Kind.Show, code);
    }

    // ── A raise that was left alone ──

    /// <summary>Every code the executor gives a raise that ends not chosen, with what follows for a period without a row.</summary>
    public static TheoryData<string, string> NotRaisedCodes
    {
        get
        {
            var codes = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [ExecutorCodes.RenewalSuperseded] = "one pass",
                [ExecutorCodes.RenewalPlannerTooOld] = "one pass",
                [ExecutorCodes.RenewalInputsNotComparable] = "one pass",
                [ExecutorCodes.RenewalInputsUnavailable] = "once a day",
                [ExecutorCodes.RenewalFactNotCounted] = "shown",
                [ExecutorCodes.NeighbourOutcomeUnknown] = "shown",
                [ExecutorCodes.PeriodOutcomeUnknown] = "shown",
                [ExecutorCodes.ClaimOfAnotherRight] = "shown",
            };
            var data = new TheoryData<string, string>();
            foreach (var code in Enum.GetValues<RenewalInputsAnswer>().Where(a => a != RenewalInputsAnswer.Equal).Select(PlanExecutor.CodeOf).Concat(codes.Keys).Distinct(StringComparer.Ordinal))
                data.Add(code, codes.GetValueOrDefault(code, "not decided"));
            return data;
        }
    }

    [Theory(DisplayName = "405o: every code of a raise that was left alone is decided: another plan gets one check pass for today's inputs and is then shown, an unknown outcome or fact is shown")]
    [MemberData(nameof(NotRaisedCodes))]
    public void ARaiseLeftAlone(string code, string then)
    {
        foreach (var recorded in new[] { Before, Today, null })
        {
            var first = Decide(Reads(Run(recorded: recorded, notRaised: code)));
            if (then == "shown")
                Is(first, Kind.Show, code);
            else
                IsCheckPass(first, 1);
        }

        var second = Decide(Reads(Run(recorded: Today, notRaised: code, pass: Pass(1))) with { Attempts = Attempts(false) });
        if (then == "once a day")
            IsCheckPass(second, 2);
        else
            Is(second, Kind.Show, code);
        then.Should().BeOneOf("one pass", "once a day", "shown");
    }

    // ── Held items ──

    private static RenewalStartSlot Held(string found = RenewalCheckCodes.RunNotApplied) => Found(found) with { HeldPeriods = [Period] };

    public static TheoryData<string> HeldCodes => new(Waits.OfType<string>());

    [Theory(DisplayName = "405o: a pending item is judged by the newest inputs recorded for its period: today's leave it, others, another planner's or none get one check pass, and then it is shown")]
    [MemberData(nameof(HeldCodes))]
    public void PendingItem(string stored)
    {
        Decide(Reads(Run(code: stored, recorded: Today)), Held()).Should().Be(RenewalStartDecision.None);
        foreach (var other in new[]
                 {
                     Run(code: stored, recorded: Before), Run(code: stored, recorded: Today, planner: Planner - 1),
                     Run(code: stored, recorded: Today, format: RenewalInputsFingerprint.TextFormat - 1), Run(code: stored),
                 })
        {
            IsCheckPass(Decide(Reads(other), Held()), 1);
            Is(Decide(Reads(other) with { Attempts = Attempts(false) }, Held()), Kind.Show, ExecutorCodes.HeldItemNotUpdated);
        }
    }

    [Fact(DisplayName = "405o: a pending item answers after a run that ended with nothing refused, also one that found it current; a newer one with other inputs gets it one check pass")]
    public void PendingItem_AndLaterRuns()
    {
        var item = Run(code: ExecutorCodes.HeldItemUpdated, recorded: Today);
        Decide(Reads(item, Run(recorded: Today, pass: Pass(1))) with { Attempts = Attempts(false) }, Held()).Should().Be(RenewalStartDecision.None);
        Decide(Reads(item, Failed(IpRenewalPeriodRules.IdForeignCode, null) with { ActionId = AnotherAction }), Held()).Should().Be(RenewalStartDecision.None);
        Decide(Reads(item) with { Action = new RenewalUsableAction(null, Code: RenewalStartCodes.NoUsableAction) }, Held()).Should().Be(RenewalStartDecision.None);
        IsCheckPass(Decide(Reads(item, Run(recorded: Before, action: AnotherAction)), Held()), 1);
        Is(Decide(Reads(item, Run(RulesRunStatus.InProgress, hoursAgo: 1)), Held()), Kind.Wait, RenewalStartCodes.RunInProgress);
    }

    private static readonly RenewalUsableAction NoAction = new(null, Code: RenewalStartCodes.NoUsableAction);

    [Theory(DisplayName = "405o: after a run that failed or stopped beside a pending item its code decides, though it had today's inputs: a passing one is tried again within its limits, a final one is shown")]
    [InlineData(RulesRunStatus.Failed, IpRenewalPeriodRules.BusyCode, true)]
    [InlineData(RulesRunStatus.InProgress, null, true)]
    [InlineData(RulesRunStatus.Failed, IpRenewalPeriodRules.IdForeignCode, false)]
    [InlineData(RulesRunStatus.Failed, ExecutorCodes.HeldItemNotUpdated, false)]
    internal void PendingItem_AfterAFailedPass(RulesRunStatus status, string? code, bool isTriedAgain)
    {
        var item = Run(code: ExecutorCodes.HeldItemUpdated, recorded: Before);
        RenewalStartReads After(params bool[] attempts) => Reads(item, Run(status, code, Today, Pass(1))) with { Attempts = Attempts(attempts) };

        if (isTriedAgain)
        {
            Decide(After(false), Held()).Should().Be(new RenewalStartDecision(Kind.Resend) { ActionId = Action, PassKey = Pass(1), Resent = 1, Mark = RenewalStartDecision.MarkOf(item.State!.RunId) });
            Is(Decide(After(false, false, false), Held()), Kind.Show, RenewalStartCodes.AttemptsUsed);
        }
        else
        {
            Is(Decide(After(false), Held()), Kind.Show, code);
        }

        Is(Decide(After(false) with { Action = NoAction }, Held()), Kind.Show, RenewalStartCodes.NoUsableAction);
    }

    [Theory(DisplayName = "405o: a part of the period that was refused beside a pending item follows its own code, whether the item or the refusal came first in the run")]
    [InlineData(ExecutorCodes.HeldItemUpdated)]
    [InlineData(null)]
    public void PendingItem_AndARefusedTask(string? waits)
    {
        RenewalKnownRun Ended(string refused, string pass = "evaluate") => Run(code: waits ?? refused, recorded: Today, refused: refused, pass: pass);

        IsCheckPass(Decide(Reads(Ended(ExecutorCodes.PeriodTasksUnread)), Held()), 1);
        IsCheckPass(Decide(Reads(Ended(ExecutorCodes.PeriodTasksUnread, Pass(1))) with { Attempts = Attempts(false) }, Held()), 2);
        Is(Decide(Reads(Ended(ExecutorCodes.SealRefused)), Held()), Kind.Show, ExecutorCodes.SealRefused);
        Is(Decide(Reads(Ended(IpRenewalPeriodRules.PeriodNotOpenCode)), Held()), Kind.Wait, IpRenewalPeriodRules.PeriodNotOpenCode);
        Is(Decide(Reads(Ended(ExecutorCodes.PeriodTasksUnread)) with { Action = NoAction }, Held()), Kind.Show, RenewalStartCodes.NoUsableAction);
        IsCheckPass(Decide(Reads(Run(recorded: Today, notRaised: ExecutorCodes.RenewalSuperseded)), Held()), 1);
    }

    [Theory(DisplayName = "405o: a run that ended with an item that waits no more is shown")]
    [MemberData(nameof(HeldCodes))]
    public void NoPendingItem(string stored)
    {
        foreach (var recorded in new[] { Today, Before, null })
            Is(Decide(Reads(Run(code: stored, recorded: recorded)), Found(RenewalCheckCodes.RunNotApplied)), Kind.Show, stored);
    }

    [Fact(DisplayName = "405o: an item held for a period that is not expected is shown as not needed, beside a start of the expected one; nobody says so when today's plan could not be made")]
    public void ItemNotNeeded()
    {
        var quiet = Found(RenewalCheckCodes.Equal);
        Is(RenewalStartRules.WithoutReads(quiet with { HeldPeriods = [Period - 1] })!, Kind.Show, RenewalItemCodes.NotNeeded);
        Is(RenewalStartRules.WithoutReads(new RenewalStartSlot { Slot = Slot, Period = null, HeldPeriods = [Period] })!, Kind.Show, RenewalItemCodes.NotNeeded);

        RenewalStartRules.WithoutReads(quiet with { HeldPeriods = [Period] }).Should().Be(RenewalStartDecision.None);
        RenewalStartRules.WithoutReads(new RenewalStartSlot { Slot = Slot, Period = null, IsPlanned = false, HeldPeriods = [Period] }).Should().Be(RenewalStartDecision.None);

        var started = Decide(Reads(), Found() with { HeldPeriods = [Period - 1, Period] });
        (started.Kind, started.Beside).Should().Be((Kind.Evaluate, RenewalItemCodes.NotNeeded));
    }

    // ── A run in progress ──

    [Fact(DisplayName = "405o: a run in progress is waited for while it may still work, 90 minutes from its last write; after that it is taken as failed")]
    public void RunInProgress()
    {
        Is(RenewalStartRules.WithoutReads(Found(RenewalCheckCodes.LookAgain))!, Kind.Wait, RenewalStartCodes.RunInProgress);
        Is(Decide(Reads(Run(RulesRunStatus.InProgress, hoursAgo: 1))), Kind.Wait, RenewalStartCodes.RunInProgress);
        Is(Decide(Reads(Run(RulesRunStatus.InProgress, recorded: Today, period: Period + 1, hoursAgo: 1))), Kind.Wait, RenewalStartCodes.RunInProgress);
        Is(Decide(Reads(Run(RulesRunStatus.InProgress) with { LastWrittenAt = null })), Kind.Wait, RenewalStartCodes.RunInProgress);
        Is(Decide(Reads(Run(RulesRunStatus.InProgress, recorded: Today, action: AnotherAction, hoursAgo: 1))), Kind.Wait, RenewalStartCodes.RunInProgress);
        Decide(Reads(Run(RulesRunStatus.InProgress, recorded: Today, action: AnotherAction, period: Period + 1, hoursAgo: 1))).Kind.Should().Be(Kind.Evaluate);

        Decide(Reads(Run(RulesRunStatus.InProgress, recorded: Today, hoursAgo: 2))).Kind.Should().Be(Kind.Resend);
        IsCheckPass(Decide(Reads(Run(RulesRunStatus.InProgress, recorded: Before, hoursAgo: 2))), 1);
        Is(Decide(Reads(Run(RulesRunStatus.InProgress, recorded: Today)) with { Resent = Kept(3) }), Kind.Show, RenewalStartCodes.AttemptsUsed);
    }

    // ── Never started ──

    [Theory(DisplayName = "405o: what was made and is gone, and a row or Task that cannot be trusted, is shown and never started, whatever else the period lacks")]
    [InlineData(RenewalCheckCodes.Deleted)]
    [InlineData(RenewalCheckCodes.RowIdTaken)]
    [InlineData(RenewalCheckCodes.LookAlikeTask)]
    [InlineData(RenewalCheckCodes.TaskChangedOutside)]
    [InlineData(RenewalCheckCodes.TaskMadeBeforeSeal)]
    [InlineData(RenewalCheckCodes.TaskHasNoSeal)]
    public void NeverStarted(string code)
    {
        var one = new RenewalCheckResult(code) { Period = Period };
        Is(RenewalStartRules.WithoutReads(Found() with { Results = [one] })!, Kind.Show, code);
        Is(RenewalStartRules.WithoutReads(Found() with { Results = [.. Found(RenewalCheckCodes.TaskMissing).Results, one] })!, Kind.Show, code);
        RenewalStartRules.WithoutReads(Found() with { Results = [.. Found().Results, one with { Period = Period - 1 }] }).Should().BeNull("it is another period's");
    }

    [Theory(DisplayName = "405o: what a person has to decide of the period, or of the whole right, stops its start; what is said of an earlier period does not")]
    [InlineData(RenewalCheckCodes.CouldNotPlan, null, true)]
    [InlineData(RenewalCheckCodes.HistoryUnreadable, null, true)]
    [InlineData(RenewalCheckCodes.TwoOpenPeriods, 1, true)]
    [InlineData(RenewalCheckCodes.NeedsConfirming, Period, true)]
    [InlineData(RenewalCheckCodes.DuplicateTask, Period, true)]
    [InlineData(RenewalCheckCodes.PeriodPassedOver, 1, false)]
    [InlineData(RenewalCheckCodes.PeriodMoved, 1, false)]
    [InlineData(RenewalCheckCodes.OpenTasksLeft, 1, false)]
    public void APersonDecidesFirst(string code, int? period, bool stops)
    {
        var decision = RenewalStartRules.WithoutReads(Found() with { Results = [.. Found().Results, new RenewalCheckResult(code) { Period = period }] });
        if (stops)
            Is(decision!, Kind.Show, code);
        else
            decision.Should().BeNull();
    }

    [Theory(DisplayName = "405o: an open row with another due date or other covered periods does not stop the period after a run that was not applied and had other inputs: one check pass, then it is shown")]
    [InlineData(RenewalCheckCodes.OtherDueDate)]
    [InlineData(RenewalCheckCodes.OtherPeriodsCovered)]
    public void TheRowDiffers(string code)
    {
        var slot = Found(RenewalCheckCodes.RunNotApplied);
        slot = slot with { Results = [new RenewalCheckResult(code) { Period = Period, Member = RenewalMembers.Row }, .. slot.Results] };
        foreach (var other in new[]
                 {
                     Failed(IpRenewalPeriodRules.BusyCode, Before), Run(code: IpRenewalPeriodRules.BusyCode, recorded: Before), Run(recorded: Before, notRaised: ExecutorCodes.RenewalSuperseded),
                     Run(RulesRunStatus.InProgress, recorded: Before, hoursAgo: 2),
                 })
        {
            IsCheckPass(Decide(Reads(other), slot), 1);
            Is(Decide(Reads(other) with { Attempts = Attempts(false) }, slot), Kind.Show, code);
        }

        // Inputs that are today's, or that nobody recorded, and a run that ended well: a person looks at the row.
        foreach (var run in new[]
                 {
                     Failed(IpRenewalPeriodRules.BusyCode, Today), Failed(IpRenewalPeriodRules.BusyCode, null), Run(code: IpRenewalPeriodRules.BusyCode), Run(recorded: Before),
                 })
            Is(Decide(Reads(run), slot), Kind.Show, code);
        Is(Decide(Reads(), slot), Kind.Show, code);

        Is(Decide(Reads(Failed(IpRenewalPeriodRules.IdForeignCode, Before)), slot), Kind.Show, IpRenewalPeriodRules.IdForeignCode);
        Is(Decide(Reads(Run(RulesRunStatus.InProgress, hoursAgo: 1)), slot), Kind.Wait, RenewalStartCodes.RunInProgress);
        Is(RenewalStartRules.WithoutReads(slot with { Results = [.. slot.Results, new RenewalCheckResult(RenewalCheckCodes.TwoOpenPeriods) { Period = 1 }] })!, Kind.Show, RenewalCheckCodes.TwoOpenPeriods);
    }

    [Fact(DisplayName = "405o: a Task that was never made is filled in by one check pass when the run that ended well had other inputs than today's; with today's, or with none recorded, it is shown")]
    public void ATaskNeverMade()
    {
        var slot = Found(RenewalCheckCodes.TaskMissing);
        foreach (var other in new[] { Run(recorded: Before), Run(recorded: Today, planner: Planner - 1), Run(recorded: Before, pass: Pass(1, Before)) })
        {
            IsCheckPass(Decide(Reads(other), slot), 1);
            Is(Decide(Reads(other) with { Attempts = Attempts(false) }, slot), Kind.Show, RenewalStartCodes.RunCompleted);
        }

        foreach (var run in new[] { Run(recorded: Today), Run(), Run(recorded: Today, format: RenewalInputsFingerprint.TextFormat - 1) })
            Is(Decide(Reads(run), slot), Kind.Show, RenewalStartCodes.RunCompleted);

        // The check pass that filled it in is the last word.
        Is(Decide(Reads(Run(recorded: Before), Run(recorded: Today, pass: Pass(1))) with { Attempts = Attempts(false) }, slot), Kind.Show, RenewalStartCodes.RunCompleted);
    }

    [Fact(DisplayName = "405o: a period that holds another decision than today's instruction makes is started once after a run that ended well with other inputs; after that pass it is shown, and with today's inputs it is never started")]
    public void AnotherDecision()
    {
        var slot = Found(RenewalCheckCodes.StandingDiffers);
        IsCheckPass(Decide(Reads(Run(recorded: Before)), slot), 1);
        IsCheckPass(Decide(Reads(Run(recorded: Before)), slot with { IsAbandoned = true }), 1);
        IsCheckPass(Decide(Reads(Run(recorded: Before)), slot with { IsAbandoned = true, Results = [.. slot.Results, new RenewalCheckResult(RenewalCheckCodes.OpenTasksLeft) { Period = Period }] }), 1);

        Is(Decide(Reads(Run(recorded: Before)) with { Attempts = Attempts(false) }, slot), Kind.Show, RenewalStartCodes.RunCompleted);
        Is(Decide(Reads(Run(recorded: Today)), slot), Kind.Show, RenewalStartCodes.RunCompleted);
        Is(Decide(Reads(Run()), slot), Kind.Show, RenewalStartCodes.RunCompleted);
        Is(Decide(Reads(Run(recorded: Before), Run(recorded: Today, pass: Pass(1))) with { Attempts = Attempts(false) }, slot), Kind.Show, RenewalStartCodes.RunCompleted);

        // What stops another start of a period with something missing stops this one.
        Is(Decide(Reads(Failed(IpRenewalPeriodRules.IdForeignCode, Before)), slot), Kind.Show, IpRenewalPeriodRules.IdForeignCode);
        Is(Decide(Reads(Run(recorded: Before)), slot with { Results = [.. slot.Results, new RenewalCheckResult(RenewalCheckCodes.Deleted) { Period = Period }] }), Kind.Show, RenewalCheckCodes.Deleted);
        Is(Decide(Reads(Run(recorded: Before)), slot with { Results = [.. slot.Results, new RenewalCheckResult(RenewalCheckCodes.OpenTasksLeft) { Period = Period }] }), Kind.Show, RenewalCheckCodes.OpenTasksLeft);
        Is(RenewalStartRules.WithoutReads(slot with { FamilyIsUnknown = true })!, Kind.Wait, RenewalStartCodes.FamilyUnknown);
    }

    [Fact(DisplayName = "405o: the inputs changed, a run was applied with the others, and they are today's again: one new check pass with the next number, whatever the earlier ones came to; after it the period is shown")]
    public void TheInputsCameBack()
    {
        var slot = Found(RenewalCheckCodes.StandingDiffers);
        RenewalKnownRun own = Run(recorded: Today, pass: Pass(1)), between = Run(recorded: Before, pass: Pass(1, Before)), again = Run(recorded: Today, pass: Pass(2));

        IsCheckPass(Decide(Reads(own, between) with { Attempts = Attempts(false) }, slot), 2);
        Is(Decide(Reads(own, between, again) with { Attempts = Attempts(false, false) }, slot), Kind.Show, RenewalStartCodes.RunCompleted);
        IsCheckPass(Decide(Reads(own, between, again, Run(recorded: Before, pass: Pass(2, Before))) with { Attempts = Attempts(false, false) }, slot), 3);

        // Three attempts made before the inputs changed count no more, nor does how often a start was repeated then.
        RenewalKnownRun[] Tried(int attempts) => [.. Enumerable.Range(1, attempts).Select(n => Run(recorded: Today, pass: Pass(n))), between];
        var last = Tried(3)[2];
        IsCheckPass(Decide(Reads([.. Tried(2), last, between]) with { Attempts = Attempts(false, false, false), Resent = Kept(3) }, slot with { LastStart = new RenewalLastStart(last.State!.RunId, Now.AddDays(-3)) }), 4);
        Is(Decide(Reads(Tried(9)) with { Attempts = Attempts([.. Enumerable.Repeat(false, 9)]) }, slot), Kind.Show, RenewalStartCodes.AttemptsUsed);
    }

    [Fact(DisplayName = "405o: nothing is started or shown for a period that a later one took over, whatever differs in it")]
    public void ATakenOverPeriod()
    {
        Decide(Reads(), Found()).Starts.Should().BeTrue("the test's premise");

        Decide(Reads(), Found() with { IsTakenOver = true }).Should().Be(RenewalStartDecision.None);
    }

    [Fact(DisplayName = "405o: a run with other inputs that was not applied to the period does not make the attempts for today's inputs count anew")]
    public void OtherInputsThatWereNotApplied()
    {
        var busy = Run(code: IpRenewalPeriodRules.BusyCode, recorded: Today, pass: Pass(1));
        foreach (var other in new[]
                 {
                     Failed(IpRenewalPeriodRules.BusyCode, Before), Run(recorded: Before, pass: Pass(1, Before), notRaised: ExecutorCodes.RenewalSuperseded),
                     Run(code: IpRenewalPeriodRules.BusyCode, recorded: Before, pass: Pass(1, Before)), Run(recorded: Before, period: Period - 1),
                     Run(recorded: Before) with { Applied = false },
                 })
        {
            Is(Decide(Reads(other, busy) with { Attempts = Attempts(false, false, false) }), Kind.Show, RenewalStartCodes.AttemptsUsed);
            Is(Decide(Reads(busy, other, Run(code: IpRenewalPeriodRules.BusyCode, recorded: Today, pass: Pass(3))) with { Attempts = Attempts(false, false, false) }), Kind.Show, RenewalStartCodes.AttemptsUsed);
        }

        IsCheckPass(Decide(Reads(busy, Run(recorded: Before, pass: Pass(1, Before)), Run(code: IpRenewalPeriodRules.BusyCode, recorded: Today, pass: Pass(2))) with { Attempts = Attempts(false, false) }), 3);
    }

    [Fact(DisplayName = "405o: an abandoned period without its record is started once after any run that ended well, whatever its inputs were, and always as a check pass")]
    public void AnAbandonedPeriodWithoutItsRecord()
    {
        var slot = Found() with { Results = [], IsAbandoned = true, IsWithoutRecord = true };
        IsCheckPass(Decide(Reads(), slot), 1);
        foreach (var run in new[] { Run(recorded: Today), Run(recorded: Before), Run() })
        {
            IsCheckPass(Decide(Reads(run), slot), 1);
            Is(Decide(Reads(run) with { Attempts = Attempts(false) }, slot), Kind.Show, RenewalStartCodes.RunCompleted);
        }

        IsCheckPass(Decide(Reads(Run(recorded: Before), Run(recorded: Before, pass: Pass(1, Before))), slot), 1);
        Is(Decide(Reads(Run(recorded: Today)), Found() with { Results = [], IsAbandoned = true }), Kind.None, null);
    }

    private static readonly RenewalNoRecord Settled = new(ExecutorCodes.PeriodOpenSideKept);

    [Theory(DisplayName = "405o: a run made no record of an abandoned period because of a row: while the row stands, or can't be told of, nothing is started, whatever the inputs are, and a person is shown why")]
    [InlineData(ExecutorCodes.HeldItemKeepsKey, false, ExecutorCodes.HeldItemKeepsKey)]
    [InlineData(ExecutorCodes.PeriodTaskUnproven, true, ExecutorCodes.PeriodTaskUnproven)]
    [InlineData(null, true, RenewalStartCodes.OpenWorkNotTold)]
    public void AnAbandonedPeriodWhoseReasonStands(string? stands, bool isNotTold, string shown)
    {
        var slot = Found() with { Results = [], IsAbandoned = true, IsWithoutRecord = true };
        foreach (var recorded in new[] { Today, Before, null })
        {
            var run = Run(recorded: recorded, noRecord: new RenewalNoRecord(ExecutorCodes.PeriodOpenSideKept, stands, isNotTold));
            Is(Decide(Reads(run), slot), Kind.Show, shown);
            Is(Decide(Reads(run) with { Attempts = Attempts(false, false, false) }, slot), Kind.Show, shown);
        }
    }

    public static TheoryData<bool, string, string, string> EveryCombination() => new()
    {
        // Today's decision is another one: the changed instruction gets its one pass, whatever kept the record from being made.
        { true, "stands", "same", RenewalStartCodes.RunCompleted }, { true, "stands", "changed", "pass 1" }, { true, "stands", "returned", "pass 2" },
        { true, "not told", "same", RenewalStartCodes.RunCompleted }, { true, "not told", "changed", "pass 1" }, { true, "not told", "returned", "pass 2" },
        { true, "settled", "same", RenewalStartCodes.RunCompleted }, { true, "settled", "changed", "pass 1" }, { true, "settled", "returned", "pass 2" },
        { true, "none", "same", RenewalStartCodes.RunCompleted }, { true, "none", "changed", "pass 1" }, { true, "none", "returned", "pass 2" },

        // It is the one the row holds: the reason comes first.
        { false, "stands", "same", ExecutorCodes.HeldItemKeepsKey }, { false, "stands", "changed", ExecutorCodes.HeldItemKeepsKey }, { false, "stands", "returned", ExecutorCodes.HeldItemKeepsKey },
        { false, "not told", "same", RenewalStartCodes.OpenWorkNotTold }, { false, "not told", "changed", RenewalStartCodes.OpenWorkNotTold }, { false, "not told", "returned", RenewalStartCodes.OpenWorkNotTold },
        { false, "settled", "same", "pass 2" }, { false, "settled", "changed", "pass 1" }, { false, "settled", "returned", "pass 2" },
        { false, "none", "same", RenewalStartCodes.RunCompleted }, { false, "none", "changed", "pass 1" }, { false, "none", "returned", "pass 2" },
    };

    [Theory(DisplayName = "405o: an abandoned period without its record, by whether today's instruction decides otherwise, by what is so of the reason that no record was made, and by what became of the inputs since the last run")]
    [MemberData(nameof(EveryCombination))]
    public void AnAbandonedPeriodByCombination(bool differs, string reason, string inputs, string expected)
    {
        var why = reason switch
        {
            "stands" => new RenewalNoRecord(ExecutorCodes.PeriodOpenSideKept, ExecutorCodes.HeldItemKeepsKey),
            "not told" => new RenewalNoRecord(ExecutorCodes.PeriodOpenSideKept, IsNotTold: true),
            "settled" => Settled,
            _ => null,
        };
        var (today, other) = (Run(recorded: Today, pass: Pass(1), noRecord: why), Run(recorded: Before, pass: Pass(1, Before), noRecord: why));
        RenewalKnownRun[] runs = inputs switch { "same" => [today], "changed" => [other], _ => [today, other] };
        var slot = Found() with
        {
            Results = differs ? [new RenewalCheckResult(RenewalCheckCodes.StandingDiffers) { Period = Period }] : [],
            IsAbandoned = true,
            IsWithoutRecord = true,
        };

        var decision = Decide(Reads(runs) with { Attempts = Attempts(inputs == "changed" ? [] : [false]) }, slot);

        if (expected.StartsWith("pass ", StringComparison.Ordinal))
            IsCheckPass(decision, int.Parse(expected[5..], System.Globalization.CultureInfo.InvariantCulture));
        else
            Is(decision, Kind.Show, expected);
    }

    [Theory(DisplayName = "405o: a Task that cannot be trusted keeps an abandonment from being taken back no more than its open Tasks do; it stops every other start of the period")]
    [InlineData(RenewalCheckCodes.LookAlikeTask)]
    [InlineData(RenewalCheckCodes.TaskChangedOutside)]
    [InlineData(RenewalCheckCodes.TaskMadeBeforeSeal)]
    [InlineData(RenewalCheckCodes.TaskHasNoSeal)]
    public void AnAbandonmentBesideATaskThatIsNotTrusted(string code)
    {
        var found = new RenewalCheckResult(code) { Period = Period };
        var slot = Found(RenewalCheckCodes.StandingDiffers) with { IsAbandoned = true };
        slot = slot with { Results = [.. slot.Results, found] };

        IsCheckPass(Decide(Reads(Run(recorded: Before)), slot), 1);

        Is(Decide(Reads(Run(recorded: Before)), slot with { IsAbandoned = false }), Kind.Show, code);
        Is(Decide(Reads(Run(recorded: Before)), slot with { Results = [slot.Results[0], found with { Period = null }] }), Kind.Show, code);
        Is(Decide(Reads(Run(recorded: Before)), slot with { Results = [found], IsWithoutRecord = true }), Kind.Show, code);
        Is(Decide(Reads(Run(recorded: Before)), slot with { Results = [.. slot.Results, found with { Code = RenewalCheckCodes.Deleted }] }), Kind.Show, RenewalCheckCodes.Deleted);
    }

    [Theory(DisplayName = "405o: how often a start was made once more, as it is kept with the start: one more for the same run, as it was for another attempt, and from the beginning once a run with other inputs was applied")]
    [InlineData("the same run", 1, 2)]
    [InlineData("the same pass, which left no run", 1, 2)]
    [InlineData("the next pass", 1, 1)]
    [InlineData("the first pass after the change", 2, 0)]
    [InlineData("the first pass after the change, and another run since", 2, 0)]
    [InlineData("the same pass number after the change, which left no run before it", 2, 0)]
    [InlineData("the same pass, which left no run after the change", 1, 2)]
    [InlineData("for the right's family", 1, 1)]
    public void HowOftenAStartWasMadeOnceMore(string what, int before, int kept)
    {
        static Guid RunOf(string pass) => RunRecorder.RunIdFor(Action, Right, pass);
        var slot = Found(RenewalCheckCodes.StandingDiffers) with { IsAbandoned = true };
        var other = Run(recorded: Before, pass: Pass(1, Before), hoursAgo: 48);
        var earlier = Run(recorded: Before);
        var (own, attempts, last) = what switch
        {
            "the same run" => ([Failed(IpRenewalPeriodRules.BusyCode, Today, Pass(1))], Attempts(false), (Pass(1), 30)),
            "the same pass, which left no run" => ([earlier], Attempts(), (Pass(1), 30)),
            "the next pass" => ([Run(code: IpRenewalPeriodRules.BusyCode, recorded: Today, pass: Pass(1))], Attempts(false), (Pass(1), 30)),
            "the first pass after the change" => ([Failed(IpRenewalPeriodRules.BusyCode, Today, Pass(1)), other], Attempts(false), (Pass(1, Before), 50)),
            "the first pass after the change, and another run since" =>
                ([Failed(IpRenewalPeriodRules.BusyCode, Today, Pass(1)), other, Failed(IpRenewalPeriodRules.BusyCode, Before, Pass(2, Before))], Attempts(false), (Pass(2, Before), 40)),
            "the same pass number after the change, which left no run before it" => ([other], Attempts(), (Pass(1), 60)),
            "the same pass, which left no run after the change" => ([other], Attempts(), (Pass(1), 30)),
            _ => ((RenewalKnownRun[])[Failed(IpRenewalPeriodRules.FamilyUnknownCode, Today, Pass(1))], new[] { new RenewalAttemptRun(1, IsTrusted: true, IsNotReal: true) }, (Pass(1), 30)),
        };

        var since = what switch { "the same pass, which left no run" => earlier, "the same pass, which left no run after the change" => other, _ => null };
        var decision = Decide(Reads(own) with { Attempts = attempts, Resent = Kept(before, since) }, slot with { LastStart = new RenewalLastStart(RunOf(last.Item1), Now.AddHours(-last.Item2)) });

        decision.Starts.Should().BeTrue($"it is {decision}");
        decision.Resent.Should().Be(kept);
        decision.Mark.Should().Be(RenewalStartDecision.MarkOf(own.Contains(other) ? other.State!.RunId : own.Contains(earlier) ? earlier.State!.RunId : null));
    }

    [Fact(DisplayName = "405o: a kept count is for its inputs, its Action and the run it is counted from; a text of another form counts nothing, and the longest one fits in the column")]
    public void WhatAKeptCountIsFor()
    {
        static string? InputsOf(Guid action, string fingerprint) => new RenewalCheckRecord(new RenewalCheckKey(Right, Slot), new RenewalComparisonOutcome([], RenewalMemory.None))
        {
            PassStartedOn = Now,
            Period = 999,
            Fingerprint = new RenewalStoredFingerprint(fingerprint, 99),
        }.StartInputsOf(action);
        var mark = RenewalStartDecision.MarkOf(Guid.NewGuid());
        var text = RenewalSlotRow.AttemptsOfText(InputsOf(Action, Today), mark);
        RenewalKeptCount? Of(string? stored, string? inputs) => new RenewalSlotRow(Guid.NewGuid(), new RenewalCheckKey(Right, Slot)) { Attempts = 2, AttemptsOf = stored }.CountFor(inputs);

        text.Should().HaveLength(88);
        text.Length.Should().BeLessThanOrEqualTo(RenewalCheckColumns.All[RenewalCheckColumns.AttemptsOf].Length);

        Of(text, InputsOf(Action, Today)).Should().Be(new RenewalKeptCount(mark, 2));
        Of(text, InputsOf(AnotherAction, Today)).Should().BeNull();
        Of(text, InputsOf(Action, Before)).Should().BeNull();
        foreach (var other in new[] { null, InputsOf(Action, Today), "x", ":", text + ":" })
            Of(other, InputsOf(Action, Today)).Should().BeNull(other);
    }

    [Fact(DisplayName = "405o: a check pass that leaves no run is an attempt: of three attempts for today's inputs none is a fourth, however they ended")]
    public void APassThatLeavesNoRunIsAnAttempt()
    {
        var slot = Found(RenewalCheckCodes.StandingDiffers) with { IsAbandoned = true };
        RenewalLastStart Lost(int attempt) => new(RunRecorder.RunIdFor(Action, Right, Pass(attempt)), Now.AddDays(-1));
        var busy = Run(code: IpRenewalPeriodRules.BusyCode, recorded: Today, pass: Pass(1));

        var before = Run(recorded: Before);

        IsCheckPass(Decide(Reads(before) with { Resent = Kept(1, before) }, slot with { LastStart = Lost(1) }), 1, isShown: true, resent: 2);
        Is(Decide(Reads(before) with { Resent = Kept(2, before) }, slot with { LastStart = Lost(1) }), Kind.Show, RenewalStartCodes.AttemptsUsed);

        // The last start was for other inputs and left no run: the count of today's is kept, with the pass it began with.
        var ofOthers = new RenewalLastStart(RunRecorder.RunIdFor(Action, Right, Pass(2, Before)), Now.AddDays(-1));
        IsCheckPass(Decide(Reads(before) with { Resent = Kept(1, before) }, slot with { LastStart = ofOthers }), 1, isShown: true, resent: 2);
        Is(Decide(Reads(before) with { Resent = Kept(2, before) }, slot with { LastStart = ofOthers }), Kind.Show, RenewalStartCodes.AttemptsUsed);

        // So it is when the one for other inputs has a run that ended because they were not the right's any more.
        var othersRun = Run(RulesRunStatus.CompletedWithDiagnostics, pass: Pass(2, Before), execution: new RunExecution(EvaluateActionJobHandler.NothingToExecute, EvaluateActionJobHandler.CheckPassNotCurrentCode));
        ofOthers = ofOthers with { RunId = othersRun.State!.RunId };
        IsCheckPass(Decide(Reads(before, othersRun) with { Resent = Kept(1, before) }, slot with { LastStart = ofOthers }), 1, isShown: true, resent: 2);
        Is(Decide(Reads(before, othersRun) with { Resent = Kept(2, before) }, slot with { LastStart = ofOthers }), Kind.Show, RenewalStartCodes.AttemptsUsed);

        IsCheckPass(Decide(Reads(busy) with { Attempts = Attempts(false) }, slot with { LastStart = Lost(2) }), 2, isShown: true, resent: 1);
        Is(Decide(Reads(busy) with { Attempts = Attempts(false), Resent = Kept(1) }, slot with { LastStart = Lost(2) }), Kind.Show, RenewalStartCodes.AttemptsUsed);
    }

    [Fact(DisplayName = "405o: an abandoned period whose row is settled: the next pass is started on a later day than the last attempt, and on the same day after an evaluation or for other inputs")]
    public void AnAbandonedPeriodWhoseReasonWasSettledToday()
    {
        var slot = Found() with { Results = [], IsAbandoned = true, IsWithoutRecord = true };
        Is(Decide(Reads(Run(recorded: Today, pass: Pass(1), noRecord: Settled, hoursAgo: 1)) with { Attempts = Attempts(false) }, slot), Kind.Wait, RenewalStartCodes.TriedToday);
        IsCheckPass(Decide(Reads(Run(recorded: Today, pass: Pass(1), noRecord: Settled, hoursAgo: 24)) with { Attempts = Attempts(false) }, slot), 2);
        IsCheckPass(Decide(Reads(Run(recorded: Today, noRecord: Settled, hoursAgo: 1)), slot), 1);
        IsCheckPass(Decide(Reads(Run(recorded: Before, pass: Pass(1, Before), noRecord: Settled, hoursAgo: 1)), slot), 1);
    }

    [Fact(DisplayName = "405o: a run made no record of an abandoned period because of its open work: once that work is closed one check pass is started, on the same inputs too, up to three attempts")]
    public void AnAbandonedPeriodWhoseOpenWorkIsClosed()
    {
        var slot = Found() with { Results = [], IsAbandoned = true, IsWithoutRecord = true };
        var pass = Run(recorded: Today, pass: Pass(1), noRecord: Settled);
        IsCheckPass(Decide(Reads(pass) with { Attempts = Attempts(false) }, slot), 2);
        IsCheckPass(Decide(Reads(pass) with { Attempts = Attempts(false, false) }, slot), 3);

        Is(Decide(Reads(pass) with { Attempts = Attempts(false, false, false) }, slot), Kind.Show, RenewalStartCodes.AttemptsUsed);
        Is(Decide(Reads(pass, Run(recorded: Today, pass: Pass(2))) with { Attempts = Attempts(false, false) }, slot), Kind.Show, RenewalStartCodes.RunCompleted);
        Is(Decide(Reads(pass) with { Attempts = Attempts(false) }, slot with { IsWithoutRecord = false }), Kind.None, null);
        Is(Decide(Reads(pass) with { Attempts = Attempts(false) }, Found(RenewalCheckCodes.StandingDiffers)), Kind.Show, RenewalStartCodes.RunCompleted);
    }

    [Theory(DisplayName = "405o: a decision that is not the check's to change is shown and never started, whatever the period lacks and whatever ran")]
    [InlineData(RenewalStartCodes.StandingKept)]
    [InlineData(RenewalStartCodes.StandingNotTold)]
    [InlineData(RenewalStartCodes.OpenWorkNotTold)]
    public void ForAPerson(string code)
    {
        foreach (var found in new[] { RenewalCheckCodes.TaskMissing, RenewalCheckCodes.Start, RenewalCheckCodes.StandingDiffers, RenewalCheckCodes.RunNotApplied })
        {
            var slot = Found(found) with { ForAPerson = code };
            Is(RenewalStartRules.WithoutReads(slot)!, Kind.Show, code);
            Is(RenewalStartRules.WithoutReads(slot with { IsAbandoned = true, IsWithoutRecord = true })!, Kind.Show, code);
        }

        Is(Decide(Reads(), Found() with { ForAPerson = code, NotChecked = "a.code" }), Kind.Wait, "a.code");
    }

    [Fact(DisplayName = "405o: a check pass that left the period for a person to look at gives its own code when the period still lacks something")]
    public void WhatThePassSaid()
    {
        var pass = Run(recorded: Today, pass: Pass(1)) with { Review = ExecutorCodes.PeriodAbandonmentKept };
        foreach (var found in new[] { RenewalCheckCodes.StandingDiffers, RenewalCheckCodes.TaskMissing })
        {
            Is(Decide(Reads(Run(recorded: Before), pass) with { Attempts = Attempts(false) }, Found(found)), Kind.Show, ExecutorCodes.PeriodAbandonmentKept);
            Is(Decide(Reads(Run(recorded: Before) with { Review = ExecutorCodes.PeriodAbandonmentKept }) with { Attempts = Attempts(false) }, Found(found)), Kind.Show, ExecutorCodes.PeriodAbandonmentKept);
        }

        Is(Decide(Reads(pass), Found() with { Results = [] }), Kind.None, null);
    }

    [Fact(DisplayName = "405o: a period with a Task that was made and is gone is never started: not when the inputs are others now, and not when they changed and came back")]
    public void DeletedStaysDeleted()
    {
        var gone = Found(RenewalCheckCodes.TaskMissing);
        gone = gone with { Results = [.. gone.Results, new RenewalCheckResult(RenewalCheckCodes.Deleted) { Period = Period, Member = RenewalMembers.Due }] };
        foreach (var runs in new[]
                 {
                     new[] { Run(recorded: Before) }, [Run(recorded: Today)], [Run(recorded: Today), Run(recorded: Before, pass: Pass(1, Before))],
                     [Run(recorded: Today), Failed(IpRenewalPeriodRules.BusyCode, Before)],
                 })
            Is(Decide(Reads(runs), gone), Kind.Show, RenewalCheckCodes.Deleted);
    }

    [Fact(DisplayName = "405o: a run or a check pass that ended well for the period is never followed by another, also when the inputs changed and came back")]
    public void CompletedAndGone()
    {
        foreach (var recorded in new[] { Today, Before })
            Is(Decide(Reads(Run(recorded: recorded))), Kind.Show, RenewalStartCodes.RunCompleted);
        Is(Decide(Reads(Run(recorded: Today, pass: Pass(1))) with { Attempts = Attempts(false) }), Kind.Show, RenewalStartCodes.RunCompleted);
        Is(Decide(Reads(Run(plansNothing: true, pass: Pass(1))) with { Attempts = Attempts(false) }), Kind.Show, RenewalStartCodes.RunCompleted);

        IsCheckPass(Decide(Reads(Run(recorded: Today, period: Period - 1))), 1);
    }

    [Fact(DisplayName = "405o: an Action with a run row that is not to be trusted, or an attempt that is not, is shown; so is one whose run lost its plan")]
    public void UntrustedRuns()
    {
        var retried = Failed(IpRenewalPeriodRules.BusyCode, Before);
        Is(Decide(Reads(retried) with { OfAction = new RenewalActionRuns(2, HasUntrusted: true) }), Kind.Show, RunRecorder.TamperedCode);
        Is(Decide(Reads() with { OfAction = new RenewalActionRuns(1, HasUntrusted: true) }), Kind.Show, RunRecorder.TamperedCode);
        Is(Decide(Reads(retried) with { Attempts = [new RenewalAttemptRun(1, IsTrusted: false, IsNotReal: false)] }), Kind.Show, RunRecorder.TamperedCode);
        Is(Decide(Reads(Run(plansNothing: true, lostPlan: true))), Kind.Show, EvaluateActionJobHandler.PlanLostCode);
        IsCheckPass(Decide(Reads(retried)), 1);
    }

    [Fact(DisplayName = "405o: an Action whose runs are as many as can be read gets no further one")]
    public void TooManyRuns()
    {
        var reads = Reads(Failed(IpRenewalPeriodRules.BusyCode, Before));
        Is(Decide(reads with { OfAction = new RenewalActionRuns(RunRecorder.MaxRunsOfAction, false) }), Kind.Show, RenewalStartCodes.TooManyRuns);
        IsCheckPass(Decide(reads with { OfAction = new RenewalActionRuns(RunRecorder.MaxRunsOfAction - 1, false) }), 1);
    }

    // ── The attempts ──

    [Fact(DisplayName = "405o: three real attempts, or number nine, is the last; the period is then shown")]
    public void AttemptsUsed()
    {
        var busy = Run(code: IpRenewalPeriodRules.BusyCode, recorded: Today, pass: Pass(1));
        IsCheckPass(Decide(Reads(busy) with { Attempts = Attempts(false) }), 2);
        IsCheckPass(Decide(Reads(busy) with { Attempts = Attempts(false, false) }), 3, isShown: true);
        Is(Decide(Reads(busy) with { Attempts = Attempts(false, false, false) }), Kind.Show, RenewalStartCodes.AttemptsUsed);

        IsCheckPass(Decide(Reads(busy) with { Attempts = [new RenewalAttemptRun(8, true, true)] }), 9);
        Is(Decide(Reads(busy) with { Attempts = [new RenewalAttemptRun(9, true, true)] }), Kind.Show, RenewalStartCodes.AttemptsUsed);
    }

    [Fact(DisplayName = "405o: one attempt a day")]
    public void OnceADay()
    {
        var reads = Reads(Run(code: IpRenewalPeriodRules.BusyCode, recorded: Today, pass: Pass(1), hoursAgo: 1)) with { Attempts = Attempts(false) };
        Is(Decide(reads), Kind.Wait, RenewalStartCodes.TriedToday);
        IsCheckPass(RenewalStartRules.Decide(Found(), reads, Now.AddDays(1)), 2);
    }

    [Fact(DisplayName = "405o: inputs A, B, A: a pass that applied nothing leaves its inputs unused, and the next one has the next number")]
    public void AppliedNothing_InputsComeBack() =>
        IsCheckPass(Decide(Reads(Run(code: IpRenewalPeriodRules.BusyCode, recorded: Today), NotCurrent(1)) with { Attempts = Attempts(true) }), 2);

    [Fact(DisplayName = "405o: a passing refusal after three passes that applied nothing is the first real attempt of three")]
    public void AppliedNothing_IsNoRealAttempt()
    {
        var runs = new[] { NotCurrent(1), NotCurrent(2), NotCurrent(3), Run(code: IpRenewalPeriodRules.BusyCode, recorded: Today, pass: Pass(4)) };
        IsCheckPass(Decide(Reads(runs) with { Attempts = Attempts(true, true, true, false) }), 5);
        Is(Decide(Reads(runs) with { Attempts = Attempts(true, false, false, false) }), Kind.Show, RenewalStartCodes.AttemptsUsed);
    }

    // ── What is not known ──

    [Fact(DisplayName = "405o: inputs that could not be computed, a period that was not checked and an Action that could not be read wait with their code")]
    public void NotKnown()
    {
        Is(RenewalStartRules.WithoutReads(Found(fingerprint: null))!, Kind.Wait, ExecutorCodes.RenewalInputsUnavailable);
        Is(RenewalStartRules.WithoutReads(Found() with { NotChecked = RenewalServiceReasons.TaskNotPlaced })!, Kind.Wait, RenewalServiceReasons.TaskNotPlaced);
        Is(Decide(Reads() with { Action = new RenewalUsableAction(null, Code: RenewalStartCodes.ReadUnavailable, IsFault: true) }), Kind.Wait, RenewalStartCodes.ReadUnavailable);
        Is(Decide(Reads() with { Action = new RenewalUsableAction(null, Code: RenewalStartCodes.NoUsableAction) }), Kind.Show, RenewalStartCodes.NoUsableAction);
    }

    [Fact(DisplayName = "405o: a period that was planned again, and one no pass key can name, are shown")]
    public void NoKey()
    {
        Is(RenewalStartRules.WithoutReads(Found() with { PlannedAgain = true })!, Kind.Show, RenewalStartCodes.PlannedAgain);
        Is(Decide(Reads(Run(plansNothing: true)), Found(period: 1000)), Kind.Show, RenewalStartCodes.NoPassKey);
    }

    // ── One right ──

    private static readonly RenewalStartDecision ACheckPass = new(Kind.CheckPass) { ActionId = Action, PassKey = Pass(1) };

    [Fact(DisplayName = "405o: of several missing periods of a right only the one due first starts; the others wait, and not for one that is shown")]
    public void TwoMissingPeriods()
    {
        var early = Found() with { Slot = "Z", DueDate = new LocalDate(2027, 1, 1) };
        var late = Found() with { Slot = "A", DueDate = new LocalDate(2027, 2, 1) };
        IReadOnlyDictionary<string, RenewalStartDecision> Of(RenewalStartDecision first) => RenewalStartRules.OfRight([(late, ACheckPass), (early, first)], [], Now);

        var both = Of(ACheckPass);
        both["Z"].Should().Be(ACheckPass);
        Is(both["A"], Kind.Wait, RenewalStartCodes.EarlierPeriodFirst);
        Of(new(Kind.Show, "x"))["A"].Should().Be(ACheckPass);
        Of(RenewalStartDecision.None)["A"].Should().Be(ACheckPass);
    }

    [Theory(DisplayName = "405o: a later period waits behind an earlier one that waits for something that passes by itself, and not behind one that waits for the right, the scope or other inputs")]
    [InlineData(RenewalStartCodes.RunInProgress, true)]
    [InlineData(RenewalStartCodes.PassInProgress, true)]
    [InlineData(RenewalStartCodes.TriedToday, true)]
    [InlineData(RenewalStartCodes.ReadUnavailable, true)]
    [InlineData(RenewalStartCodes.EarlierPeriodFirst, true)]
    [InlineData(RenewalStartCodes.TaskChoiceWaiting, true)]
    [InlineData(ExecutorCodes.RenewalInputsUnavailable, true)]
    [InlineData(IpRenewalPeriodRules.RightClosedCode, false)]
    [InlineData(EvaluateActionJobHandler.SubjectInactiveCode, false)]
    [InlineData(IpRenewalPeriodRules.ScopeOffCode, false)]
    [InlineData(IpRenewalPeriodRules.PeriodNotOpenCode, false)]
    public void AnEarlierPeriodWaits(string code, bool holdsBack)
    {
        var early = Found() with { Slot = "Z", DueDate = new LocalDate(2027, 1, 1) };
        var late = Found() with { Slot = "A", DueDate = new LocalDate(2027, 2, 1) };

        var answer = RenewalStartRules.OfRight([(late, ACheckPass), (early, new(Kind.Wait, code))], [], Now)["A"];

        answer.Should().Be(holdsBack ? new RenewalStartDecision(Kind.Wait, RenewalStartCodes.EarlierPeriodFirst) : ACheckPass);
    }

    // ── What the check started ──

    private static readonly Guid OwnRun = RunRecorder.RunIdFor(Action, Right, "evaluate");

    [Theory(DisplayName = "405o: a start that left no run is made again on a later day, shown to a person from then on, until it was made three times more")]
    [InlineData(1, 0, Kind.Wait, RenewalStartCodes.TriedToday, false)]
    [InlineData(25, 0, Kind.Evaluate, null, true)]
    [InlineData(25, 2, Kind.Evaluate, null, true)]
    [InlineData(25, 3, Kind.Show, RenewalStartCodes.AttemptsUsed, false)]
    internal void AStartThatLeftNoRun(int hoursAgo, int more, RenewalStartKind kind, string? code, bool isShown)
    {
        var decision = Decide(Reads() with { Resent = Kept(more) }, Found() with { LastStart = new RenewalLastStart(OwnRun, Now.AddHours(-hoursAgo)) });

        (decision.Kind, decision.Code, decision.IsShown).Should().Be((kind, code, isShown));
    }

    [Theory(DisplayName = "405o: a failed run that was sent again and failed again is sent again on a later day, three times at most, and shown to a person once the repeat failed as well")]
    [InlineData(0, Kind.Resend, null, false)]
    [InlineData(1, Kind.Resend, null, false)]
    [InlineData(2, Kind.Resend, null, true)]
    [InlineData(3, Kind.Show, RenewalStartCodes.AttemptsUsed, false)]
    internal void AFailedRunSentAgain(int more, RenewalStartKind kind, string? code, bool isShown)
    {
        var decision = Decide(Reads(Failed(EvaluateActionJobHandler.RunFaultCode, Today)) with { Resent = Kept(more) });

        (decision.Kind, decision.Code, decision.IsShown).Should().Be((kind, code, isShown));
    }

    [Theory(DisplayName = "405o: what the check started is out until its run was written and has ended, or for 90 minutes when there is none; a run in progress is out while it is written, or its last write is not known")]
    [InlineData(89, null, null, true)]
    [InlineData(90, null, null, false)]
    [InlineData(30, false, 20, false)]
    [InlineData(30, false, 31, true)]
    [InlineData(90, false, 91, false)]
    [InlineData(500, true, 89, true)]
    [InlineData(500, true, 90, false)]
    [InlineData(500, true, null, true)]
    public void WhatWasStartedIsOut(int startedMinutesAgo, bool? inProgress, int? writtenMinutesAgo, bool isOut) => RenewalStartRules.IsOut(
        new RenewalLastStart(OwnRun, Now.AddMinutes(-startedMinutesAgo)),
        inProgress is { } works ? (works, writtenMinutesAgo is { } ago ? Now.AddMinutes(-ago) : null) : null, Now).Should().Be(isOut);

    [Fact(DisplayName = "405o: while anything the check started is out no other slot of the right starts, and the slot it is of is not decided anew, unless a person is to look at it")]
    public void OneStartOfARightAtATime()
    {
        var ended = Run(hoursAgo: 0);
        var last = new RenewalLastStart(ended.State!.RunId, Now.AddMinutes(-10));
        var of = Found() with { Slot = "Z", LastStart = last };
        var other = Found() with { Slot = "A" };
        IReadOnlyDictionary<string, RenewalStartDecision> Of(RenewalStartDecision own, params RenewalKnownRun[] runs) => RenewalStartRules.OfRight([(of, own), (other, ACheckPass)], runs, Now);

        Is(Of(ACheckPass)["Z"], Kind.Started, null);
        Is(Of(ACheckPass)["A"], Kind.Wait, RenewalStartCodes.RunInProgress);
        Is(Of(new(Kind.Wait, RenewalStartCodes.RunInProgress))["Z"], Kind.Started, null);
        Is(Of(new(Kind.Show, RenewalCheckCodes.Deleted))["Z"], Kind.Show, RenewalCheckCodes.Deleted);

        Of(new(Kind.Show, RenewalStartCodes.RunCompleted), ended)["A"].Should().Be(ACheckPass);
    }

    [Theory(DisplayName = "405o: a run in progress whose last write is not known is waited for, and after three days shown to a person, whether it is a pass or an evaluation")]
    [InlineData(71, false, Kind.Wait)]
    [InlineData(72, false, Kind.Show)]
    [InlineData(71, true, Kind.Wait)]
    [InlineData(72, true, Kind.Show)]
    internal void TheLastWriteIsNotKnown(int hoursAgo, bool isPass, RenewalStartKind expected)
    {
        var run = Run(RulesRunStatus.InProgress, pass: isPass ? Pass(1) : "evaluate") with
        {
            LastWrittenAt = null,
            StartedAt = Now.AddHours(-hoursAgo).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture),
        };

        var answer = RenewalStartRules.OfRight([(Found(), new(Kind.Wait, isPass ? RenewalStartCodes.PassInProgress : RenewalStartCodes.RunInProgress))], [run], Now)[Slot];

        Is(answer, expected, expected == Kind.Show ? RenewalStartCodes.RunLastWriteUnknown : isPass ? RenewalStartCodes.PassInProgress : RenewalStartCodes.RunInProgress);
        Is(RenewalStartRules.OfRight([(Found(), new(Kind.Wait, RenewalStartCodes.TriedToday))], [run], Now)[Slot], Kind.Wait, RenewalStartCodes.TriedToday);
    }

    [Fact(DisplayName = "405o: while a check pass of the right has not ended every other start waits, whichever slot it is of; one that ended or stopped, or another run, holds nothing back")]
    public void APassInProgress()
    {
        RenewalStartDecision With(RenewalKnownRun run) => RenewalStartRules.OfRight([(Found(), ACheckPass)], [run], Now)[Slot];

        Is(With(Run(RulesRunStatus.InProgress, pass: Pass(1, period: 9), action: AnotherAction, hoursAgo: 1)), Kind.Wait, RenewalStartCodes.PassInProgress);
        With(Run(RulesRunStatus.InProgress, pass: Pass(1, period: 9), hoursAgo: 2)).Should().Be(ACheckPass);
        With(Run(pass: Pass(1, period: 9), hoursAgo: 1)).Should().Be(ACheckPass);
        With(Run(RulesRunStatus.InProgress, hoursAgo: 1)).Should().Be(ACheckPass);
    }
}
