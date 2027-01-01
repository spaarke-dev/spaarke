using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405o: the evaluation job runs a check pass, for one renewal period and one fingerprint. The real job, run record, evaluator over the committed release,
/// inputs, executor, W3 and W5; the pass's key is made from what the daily check finds for the right.
/// </summary>
public sealed partial class DoNotRenewExecutionTests
{
    private const string NotCurrent = EvaluateActionJobHandler.CheckPassNotCurrentCode;

    [Fact(DisplayName = "405o must-fire: a check pass whose key is the right's now raises its period and makes its Task, and nothing of another rule; the next attempt makes nothing more")]
    public async Task ACurrentPass_AppliesOnlyItsPeriod()
    {
        var (path, _) = await JobPassPathAsync();
        var (period, fingerprint) = await path.DailyCheckAsync();
        period.Should().Be(1, "the test's premise");

        var state = await CompletesAsync(path, KeyOf(fingerprint));

        _world.Renewals.Should().Be(1);
        Members().Should().Equal(DueMember);
        (OtherTasks(), path.Notices.Rows.Count).Should().Be((0, 0), "they are not of the pass's period");
        state.Execution!.State.Should().Be(nameof(PlanExecutionState.Executed));
        state.Execution.Intents!.Where(i => i.Code == ExecutorCodes.NotInThisPass).Should().HaveCount(3).And.OnlyContain(i => i.State == nameof(IntentState.NotChosen));
        state.RenewalInputs!.Periods.Should().ContainSingle().Which.Fingerprint.Should().Be(fingerprint, "the key and the run speak of the same inputs");
        var asked = path.Requested!.CheckPeriod!;
        asked.Period.Should().Be("period:1");
        var release = await path.ReleaseAsync();
        asked.RuleKeys.Should().BeEquivalentTo(release.Content.Rules.Where(r => r.Document.Slot == JobPath.SlotOf(release)).Select(r => r.Document.RuleKey).Distinct());

        var rows = _world.Rows.Keys.ToList();
        await CompletesAsync(path, KeyOf(fingerprint, attempt: 2));

        (_world.Renewals, _world.Rows.Keys.ToList()).Should().BeEquivalentTo((1, rows));
    }

    [Fact(DisplayName = "405o must-fire (uac-r2): the facts are A, B and A again: a pass made under A that finds B applies nothing and says so with its own code; under A again the next attempt makes the period's Tasks once, and a further one nothing")]
    public async Task FactsThatChangeAndComeBack()
    {
        var (path, facts) = await JobPassPathAsync();
        var (_, a) = await path.DailyCheckAsync();
        Instruct(facts, PayAuto);
        (await path.DailyCheckAsync()).Fingerprint.Should().NotBe(a, "the test's premise");

        var first = KeyOf(a);
        ShouldHaveAppliedNothing(await CompletesAsync(path, first), path);

        Instruct(facts, Ask);
        ShouldHaveAppliedNothing(await CompletesAsync(path, first), path); // the pass is over: a repeat of it changes nothing

        await CompletesAsync(path, KeyOf(a, attempt: 2));
        (_world.Renewals, Members().Single()).Should().Be((1, DueMember));

        var rows = _world.Rows.Keys.ToList();
        await CompletesAsync(path, KeyOf(a, attempt: 3));
        _world.Rows.Keys.Should().BeEquivalentTo(rows);
    }

    [Theory(DisplayName = "405o must-fire: a pass of another planner, period or fingerprint is not current, on its last delivery too: nothing is planned or applied")]
    [InlineData(1, 0, false)]
    [InlineData(-1, 0, false)]
    [InlineData(0, 1, false)]
    [InlineData(0, 0, true)]
    public async Task APassOfAnotherPlannerPeriodOrFingerprint(int planner, int period, bool otherFingerprint)
    {
        var (path, _) = await JobPassPathAsync();
        var (_, fingerprint) = await path.DailyCheckAsync();
        if (otherFingerprint)
            fingerprint = new string(fingerprint.Reverse().ToArray());

        var key = RenewalCheckPassKey.Of(RenewalInputsFingerprint.PlannerNumber + planner, 1 + period, fingerprint, 1)!;

        ShouldHaveAppliedNothing(await CompletesAsync(path, key, delivery: JobContract.MaxDeliveryCount), path);
    }

    [Fact(DisplayName = "405o must-fire: a pass whose fingerprint cannot be computed now is tried again and never said to be not current; it stays so on the last delivery, and a re-drive applies its period")]
    public async Task AFingerprintThatCannotBeComputed_IsRetried()
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true);
        path.JobReadsTheRenewalRows();
        var key = KeyOf((await path.DailyCheckAsync()).Fingerprint);
        path.ChangeFacts = (_, now) => now["asset.unavailableFacts"] = FactValue.OfCodes(["renewal.reinstatement"]);

        await IsRetriedAsync(path, key, ExecutorCodes.RenewalInputsUnavailable);

        path.ChangeFacts = null;
        await CompletesAsync(path, key);
        Members().Should().Equal(DueMember);
    }

    [Fact(DisplayName = "405o must-fire: a pass whose facts cannot be told, because a row of the right has an outcome that is not known, is tried again and never said to be not current")]
    public async Task FactsThatCannotBeTold_AreRetried()
    {
        var (path, _) = await JobPassPathAsync();
        await CompletesAsync(path, KeyOf((await path.DailyCheckAsync()).Fingerprint));
        var key = KeyOf((await path.DailyCheckAsync()).Fingerprint, attempt: 2);
        _world.AddRenewal(period: 2, outcome: 1);

        await IsRetriedAsync(path, key, ExecutorCodes.RenewalInputsUnavailable);
    }

    [Theory(DisplayName = "405o: rows that cannot be read are a fault of the delivery, never a pass that is not current")]
    [InlineData(1)]
    [InlineData(2)]
    public async Task RowsThatCannotBeRead_AreRetried(int failing)
    {
        var (path, _) = await JobPassPathAsync();
        var key = KeyOf((await path.DailyCheckAsync()).Fingerprint);
        var reads = 0;
        _world.BeforeRenewalRowsRead = () =>
        {
            if (++reads == failing)
                throw new TimeoutException("dataverse");
        };

        var (outcome, _) = await path.DeliverAsync(1, JobOf(key));

        outcome.Status.Should().Be(JobStatus.Failed);
        path.State.Execution.Should().BeNull();
        path.Requested.Should().BeNull();
        await CompletesAsync(path, key, delivery: 2);
        Members().Should().Equal(DueMember);
    }

    [Fact(DisplayName = "405o must-fire: a pass that had begun is taken up again with its stored plan and for its period only")]
    public async Task ABegunPass_KeepsItsPeriod()
    {
        var (path, _) = await JobPassPathAsync();
        var key = KeyOf((await path.DailyCheckAsync()).Fingerprint);
        _world.WritesFault = true;
        (await path.DeliverAsync(1, JobOf(key))).Outcome.Status.Should().Be(JobStatus.Failed);
        var asked = path.Requested!.CheckPeriod!;
        var hash = path.State.PlanHash;
        path.State.CheckPass.Should().BeEquivalentTo(new RunCheckPass(JobPath.SlotOf(await path.ReleaseAsync()), [.. asked.RuleKeys]));
        _world.WritesFault = false;

        var state = await CompletesAsync(path, key, delivery: 2);

        path.Requested!.CheckPeriod!.Period.Should().Be(asked.Period);
        path.Requested.CheckPeriod.RuleKeys.Should().BeEquivalentTo(asked.RuleKeys);
        state.PlanHash.Should().Be(hash);
        (_world.Renewals, Members().Single(), OtherTasks(), path.Notices.Rows.Count).Should().Be((1, DueMember, 0, 0));
    }

    [Fact(DisplayName = "405o must-not-fire: a pass that had begun, and whose facts have changed since, is compared before each write as any other run: superseded, and never the code of a pass that applied nothing")]
    public async Task ABegunPass_WhoseFactsChanged_IsSuperseded()
    {
        var (path, facts) = await JobPassPathAsync();
        var key = KeyOf((await path.DailyCheckAsync()).Fingerprint);
        _world.WritesFault = true;
        (await path.DeliverAsync(1, JobOf(key))).Outcome.Status.Should().Be(JobStatus.Failed);
        _world.WritesFault = false;
        Instruct(facts, PayAuto);

        var state = await CompletesAsync(path, key, delivery: 2);

        state.Execution!.State.Should().Be(nameof(PlanExecutionState.Executed));
        state.Execution.Code.Should().NotBe(NotCurrent);
        state.Execution.Intents!.Where(i => i.Code != ExecutorCodes.NotInThisPass).Should().NotBeEmpty().And.OnlyContain(i => i.Code == ExecutorCodes.RenewalSuperseded);
        Members().Should().BeEmpty();
        OtherTasks().Should().Be(0);
    }

    [Fact(DisplayName = "405o must-fire: a begun pass whose release cannot be read any more is still for its period only")]
    public async Task ABegunPass_WithoutItsRelease_KeepsItsPeriod()
    {
        var (path, _) = await JobPassPathAsync();
        var key = KeyOf((await path.DailyCheckAsync()).Fingerprint);
        _world.WritesFault = true;
        (await path.DeliverAsync(1, JobOf(key))).Outcome.Status.Should().Be(JobStatus.Failed);
        var asked = path.Requested!.CheckPeriod!;
        _world.WritesFault = false;
        path.Rig.Store.RuleSets.Rows.Clear();

        await path.DeliverAsync(2, JobOf(key));

        path.Requested!.CheckPeriod!.Should().BeEquivalentTo(asked);
        (OtherTasks(), path.Notices.Rows.Count).Should().Be((0, 0));
    }

    [Fact(DisplayName = "405o must-fire: a begun run of a check pass that does not hold what it is for applies nothing, never its whole plan")]
    public async Task ABegunPassThatHoldsNoSlot_AppliesNothing()
    {
        var (path, _) = await JobPassPathAsync();
        var key = KeyOf((await path.DailyCheckAsync()).Fingerprint);
        _world.WritesFault = true;
        (await path.DeliverAsync(1, JobOf(key))).Outcome.Status.Should().Be(JobStatus.Failed);
        _world.WritesFault = false;
        var stored = path.State;
        stored.CheckPass = null;
        path.Rig.Rows.Runs.Single()[RunRecorder.ResultColumn] = stored.Serialize();

        var state = await CompletesAsync(path, key, delivery: 2);

        path.Requested!.CheckPeriod!.Should().BeEquivalentTo(new RenewalCheckPeriod("period:1", []));
        state.Execution!.Intents.Should().NotBeEmpty().And.OnlyContain(i => i.Code == ExecutorCodes.NotInThisPass);
        (_world.Renewals, _world.Rows.Count, path.Notices.Rows.Count).Should().Be((0, 0, 0));
    }

    [Theory(DisplayName = "405o must-fire: a begun pass whose plan holds nothing for its period, and whose held items could not be read, shows the period's open item on the next delivery, as a pass without the fault does; also when its release cannot be read any more")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABegunPassWithAnEmptyPlan_ShowsTheHeldItem(bool withoutItsRelease)
    {
        var (path, facts) = await PassPathAsync(held: true);
        path.JobReadsTheRenewalRows();
        var item = _world.Row(DueMember).Id;
        _world.ScopeOff();
        facts.Follow(_world);
        var fingerprint = await path.FingerprintAsync(1);
        var shown = (await CompletesAsync(path, KeyOf(fingerprint))).Diagnostics;
        shown.Should().Contain(d => d.RowIds != null && d.RowIds.Contains(item), "the test's premise: the pass shows the item");
        path.Requested!.Plan.Intents.Should().BeEmpty("the test's premise");
        RunCheckPass? started = null;
        path.Request = r =>
        {
            started = path.State.CheckPass;
            _world.AfterEngineRowsRead = () => throw new TimeoutException("dataverse");
            return r;
        };
        var key = KeyOf(fingerprint, attempt: 2);

        (await path.DeliverAsync(1, JobOf(key))).Outcome.Status.Should().Be(JobStatus.Failed);

        path.State.ErrorCode.Should().Be(ExecutorCodes.PeriodTasksUnread);
        path.State.RenewalInputs.Should().BeNull("the plan has no renewal part");
        var asked = path.Requested.CheckPeriod!;
        path.Request = r => r;
        if (withoutItsRelease)
            path.Rig.Store.RuleSets.Rows.Clear();

        (await CompletesAsync(path, key, delivery: 2)).Diagnostics.Should().BeEquivalentTo(shown);
        path.Requested.CheckPeriod.Should().BeEquivalentTo(asked);
        started!.RuleKeys.Should().BeEquivalentTo(asked.RuleKeys, "the run holds them before anything is written");
    }

    [Theory(DisplayName = "405o must-fire: two slots plan the same period number: a pass applies only the one its key is for, also when it is taken up again")]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task TwoSlotsOfOnePeriodNumber(bool second, bool begun)
    {
        var (path, _) = await JobPassPathAsync(release: WithASecondSlot());
        var (ruleKey, slot) = second ? (SecondSlotRule, SecondSlotRule) : (RuleKey, JobPath.SlotOf(await path.ReleaseAsync()));
        var fingerprint = (await path.DailyCheckAsync(slot)).Fingerprint;
        if (begun)
        {
            _world.WritesFault = true;
            (await path.DeliverAsync(1, JobOf(KeyOf(fingerprint)))).Outcome.Status.Should().Be(JobStatus.Failed);
            _world.WritesFault = false;
        }

        await path.DeliverAsync(begun ? 2 : 1, JobOf(KeyOf(fingerprint)));

        path.Requested!.Plan.Intents.Where(i => i.MemberKey == DueMember).Select(i => i.Rule.RuleKey).Should().BeEquivalentTo([RuleKey, SecondSlotRule], "the test's premise: both plan the period");
        path.Requested.CheckPeriod!.CoversRule(ruleKey).Should().BeTrue();
        path.Requested.CheckPeriod.CoversRule(second ? RuleKey : SecondSlotRule).Should().BeFalse();
        path.State.Execution!.Intents!.Where(i => i.Code != ExecutorCodes.NotInThisPass).Select(i => i.IntentId).Should()
            .BeEquivalentTo(path.Requested.Plan.Intents.Where(i => i.Rule.RuleKey == ruleKey).Select(i => i.IntentId));
        _world.Rows.Values.Where(r => MemberOf(r) == DueMember).Select(r => r.GetAttributeValue<string>(EngineEventColumns.RuleKey)).Should().Equal(ruleKey);
        path.State.CheckPass!.Slot.Should().Be(slot);
    }

    [Theory(DisplayName = "405o must-fire: the period's own row changes after the pass was found current and before its inputs are recorded: nothing is written, the delivery is tried again, and then the pass is not current")]
    [InlineData("on hold")]
    [InlineData("a person's abandonment")]
    public async Task APeriodThatChangesWhileThePassIsPlanned_IsNotApplied(string change)
    {
        JobPath path;
        if (change == "on hold")
        {
            (path, _) = await JobPassPathAsync();
            await CompletesAsync(path, KeyOf((await path.DailyCheckAsync()).Fingerprint));
        }
        else
        {
            path = await AbandonedWithoutRecordAsync();
            path.JobReadsTheRenewalRows();
            path.Keeps = _ => true;
        }

        var key = KeyOf(await path.FingerprintAsync(1), attempt: 2);
        var rows = _world.Rows.Keys.ToList();
        path.Clear();
        BeforeTheInputsAreRecorded(() =>
        {
            if (change == "on hold")
                Store(IpFactCodes.OutcomeOnHold, null, null);
            else
                Finish("a person's Abandon");
        });

        (await path.DeliverAsync(1, JobOf(key))).Outcome.Status.Should().Be(JobStatus.Failed);

        path.State.RenewalInputs!.Periods.Should().Contain(p => p.Fingerprint != null && p.Fingerprint != key.Fingerprint, "the test's premise: the inputs are recorded, and are others");
        (path.State.ErrorCode, path.State.Execution).Should().Be((ExecutorCodes.RenewalInputsUnavailable, null));
        path.Requested.Should().BeNull();
        _world.Rows.Keys.Should().BeEquivalentTo(rows);

        var state = await CompletesAsync(path, key, delivery: 2);

        state.Execution.Should().Be(new RunExecution(EvaluateActionJobHandler.NothingToExecute, NotCurrent));
        path.Requested.Should().BeNull();
        _world.Rows.Keys.Should().BeEquivalentTo(rows);
    }

    [Fact(DisplayName = "405o must-fire: the inputs of a pass that cannot be recorded are a retry while the renewal switch is off too: nothing is executed without them")]
    public async Task InputsThatCannotBeRecorded_WhileTheSwitchIsOff_AreRetried()
    {
        var (path, _) = await JobPassPathAsync(switchedOn: false);
        var key = KeyOf((await path.DailyCheckAsync()).Fingerprint);
        BeforeTheInputsAreRecorded(() => throw new TimeoutException("dataverse"));

        (await path.DeliverAsync(1, JobOf(key))).Outcome.Status.Should().Be(JobStatus.Failed);

        path.State.PlanHash.Should().NotBeNull("the test's premise: the plan was made");
        (path.State.ErrorCode, path.State.RenewalInputs, path.State.Execution).Should().Be((ExecutorCodes.RenewalInputsUnavailable, null, null));
        path.Requested.Should().BeNull();
        (await CompletesAsync(path, key, delivery: 2)).RenewalInputs.Should().NotBeNull();
    }

    [Fact(DisplayName = "405o must-fire: facts and rows that are not of one moment are a retry before they are compared: the comparison alone would call the pass not current")]
    public async Task FactsAndRowsOfTwoMoments_AreRetried()
    {
        var (path, _) = await JobPassPathAsync();
        await CompletesAsync(path, KeyOf((await path.DailyCheckAsync()).Fingerprint));
        var key = KeyOf(await path.FingerprintAsync(1), attempt: 2);
        path.Clear();
        AtRowsRead(2, () => Finish("paid"));

        (await path.DeliverAsync(1, JobOf(key))).Outcome.Status.Should().Be(JobStatus.Failed);

        (path.State.ErrorCode, path.State.Execution, path.State.PlanHash).Should().Be((ExecutorCodes.RenewalInputsUnavailable, null, null));
        (await CompletesAsync(path, key, delivery: 2)).Execution!.Code.Should().Be(NotCurrent, "the test's premise: with facts and rows of one moment it is not current");
        path.Requested.Should().BeNull();
    }

    [Theory(DisplayName = "405o must-not-fire: a pass on a closed right writes nothing and is told by that, never as a pass that is not current")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APassOnAClosedRight(bool begun)
    {
        var (path, _) = await JobPassPathAsync();
        var key = KeyOf((await path.DailyCheckAsync()).Fingerprint);
        if (begun)
        {
            _world.WritesFault = true;
            (await path.DeliverAsync(1, JobOf(key))).Outcome.Status.Should().Be(JobStatus.Failed);
            _world.WritesFault = false;
        }

        var before = begun ? path.State.Execution : null;
        path.Clear();
        path.Rig.Rows.Rows[Right] = new Entity(IpRenewalPeriodWriter.RightTable, Right) { [IpStatusRules.LifecycleColumn] = new OptionSetValue((int)IpStatusRules.ClosedLifecycle) };

        var state = await CompletesAsync(path, key, delivery: begun ? 2 : 1);

        state.Diagnostics.Should().ContainSingle(d => d.Kind == RunDiagnostics.SubjectInactiveKind);
        state.Execution.Should().BeEquivalentTo(before ?? new RunExecution(EvaluateActionJobHandler.SkippedExecution, EvaluateActionJobHandler.SubjectInactiveCode), "what an earlier delivery did is kept");
        path.Requested.Should().BeNull();
        (_world.Renewals, _world.Rows.Count).Should().Be((0, 0));
    }

    [Fact(DisplayName = "405o must-fire: a begun pass that failed on its last delivery and is sent again is for its period only, and finishes it")]
    public async Task ABegunPassThatFailed_KeepsItsPeriod()
    {
        var (path, _) = await JobPassPathAsync();
        var key = KeyOf((await path.DailyCheckAsync()).Fingerprint);
        _world.WritesFault = true;
        for (var delivery = 1; delivery <= JobContract.MaxDeliveryCount; delivery++)
            (await path.DeliverAsync(delivery, JobOf(key))).Outcome.Status.Should().Be(JobStatus.Failed);
        path.State.Status.Should().Be(RulesRunStatus.Failed, "the test's premise");
        var asked = path.Requested!.CheckPeriod!;
        _world.WritesFault = false;

        await CompletesAsync(path, key);

        path.Requested.CheckPeriod.Should().BeEquivalentTo(asked);
        (_world.Renewals, Members().Single(), OtherTasks(), path.Notices.Rows.Count).Should().Be((1, DueMember, 0, 0));
    }

    [Fact(DisplayName = "405o must-fire: an Action's own evaluation that failed on its last delivery is taken up again when the check sends it once more: one renewal row and one set of Tasks, and a second message of it makes nothing more")]
    public async Task AFailedEvaluationThatIsSentAgain_FinishesItsPlan()
    {
        var (path, _) = await JobPassPathAsync();
        JobContract Message() => EvaluateActionJobHandler.CreateJob(new EvaluateActionPayload(EvaluationRig.ActionId, Right), "corr-405o");
        _world.WritesFault = true;
        for (var delivery = 1; delivery <= JobContract.MaxDeliveryCount; delivery++)
            (await path.DeliverAsync(delivery, Message())).Outcome.Status.Should().Be(JobStatus.Failed);
        (path.State.Status, _world.Renewals).Should().Be((RulesRunStatus.Failed, 0), "the test's premise");
        _world.WritesFault = false;

        (await path.DeliverAsync(1, Message())).Outcome.Status.Should().Be(JobStatus.Completed);

        path.State.Execution!.State.Should().Be(nameof(PlanExecutionState.Executed));
        (_world.Renewals, Members().Single(), OtherTasks(), path.Notices.Rows.Count).Should().Be((1, DueMember, 1, 2), "the same as from an evaluation that did not fail");
        var rows = _world.Rows.Keys.ToList();

        (await path.DeliverAsync(1, Message())).Outcome.Status.Should().Be(JobStatus.Completed);

        (_world.Renewals, path.Notices.Rows.Count).Should().Be((1, 2));
        _world.Rows.Keys.Should().BeEquivalentTo(rows);
    }

    [Fact(DisplayName = "405o must-fire: a period that stands abandoned and has neither a Task nor its do-not-pay record gets the record from a pass of the job, once")]
    public async Task AnAbandonedPeriod_GetsItsRecord()
    {
        var path = await AbandonedWithoutRecordAsync();
        path.JobReadsTheRenewalRows();
        path.Keeps = _ => true;
        var fingerprint = await path.FingerprintAsync(1);

        await CompletesAsync(path, KeyOf(fingerprint));

        Members().Should().Equal(RecordMember);
        OtherTasks().Should().Be(0);
        var record = _world.Record().Id;
        await CompletesAsync(path, KeyOf(fingerprint, attempt: 2));
        _world.Record().Id.Should().Be(record);
    }

    [Fact(DisplayName = "405o: a pass whose plan holds nothing goes to the executor all the same, because the executor shows what is there of its period; an ordinary evaluation with such a plan has nothing to execute")]
    public async Task APassWithAnEmptyPlan_ReachesTheExecutor()
    {
        var (path, facts) = await PassPathAsync();
        path.JobReadsTheRenewalRows();
        _world.ScopeOff();
        facts.Follow(_world);
        var fingerprint = await path.FingerprintAsync(1);

        var state = await CompletesAsync(path, KeyOf(fingerprint));

        (path.Requested!.Plan.Intents.Count, path.Requested.CheckPeriod!.Period).Should().Be((0, "period:1"));
        state.Execution!.State.Should().Be(nameof(PlanExecutionState.Executed));

        var before = path.Requested;
        (await path.DeliverAsync(1, EvaluateActionJobHandler.CreateJob(new EvaluateActionPayload(EvaluationRig.ActionId, Right, PassKey: "ordinary"), "corr"))).Outcome.Status
            .Should().Be(JobStatus.Completed);
        path.State.Execution.Should().Be(new RunExecution(EvaluateActionJobHandler.NothingToExecute));
        path.Requested.Should().BeSameAs(before);
    }

    [Fact(DisplayName = "405o must-not-fire: an ordinary evaluation asks for no check period and applies its whole plan")]
    public async Task AnOrdinaryEvaluation_IsForItsWholePlan()
    {
        var (path, _) = await JobPassPathAsync();

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);

        path.Requested!.CheckPeriod.Should().BeNull();
        path.State.PassKey.Should().Be(EvaluateActionJobHandler.DefaultPassKey);
        (Members().Single(), OtherTasks(), path.Notices.Rows.Count).Should().Be((DueMember, 1, 2));
    }

    // ── Helpers ──

    private const string SecondSlotRule = RuleKey + "-REISSUE";

    /// <summary>The release with a second slot that plans the same periods of the right, from the same grant date.</summary>
    private static (byte[] Bundle, byte[] Manifest) WithASecondSlot() => RulesReleaseFiles.WithRules([SecondSlotRule], rule =>
    {
        rule["match"]!["tests"]![0]!["values"] = new System.Text.Json.Nodes.JsonArray("US-PAT-UTIL");
        rule["cycle"]!["base"]!["fact"] = "asset.dates.grant";
        rule["cycle"]!.AsObject().Remove("inheritPaidTermsFromParent");
    });

    /// <summary>The one time <paramref name="happens"/>: before the given read of the right's renewal rows from now on. In a delivery: 1 is the facts' own, 2 the pass's facts, 3 the comparison
    /// with the key, 4 the inputs that are recorded.</summary>
    private void AtRowsRead(int which, Action happens)
    {
        var reads = 0;
        _world.BeforeRenewalRowsRead = () =>
        {
            if (++reads == which)
                happens();
        };
    }

    private void BeforeTheInputsAreRecorded(Action happens) => AtRowsRead(4, happens);

    private async Task<(JobPath Path, IpFacts Facts)> JobPassPathAsync((byte[] Bundle, byte[] Manifest)? release = null, bool switchedOn = true)
    {
        _world.Clock = _clock;
        var facts = new IpFacts(_world);
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true, switchedOn: switchedOn, release: release, source: facts.Resolver);
        path.JobReadsTheRenewalRows();
        return (path, facts);
    }

    private static RenewalCheckPassKey KeyOf(string fingerprint, int attempt = 1) =>
        RenewalCheckPassKey.Of(RenewalInputsFingerprint.PlannerNumber, 1, fingerprint, attempt)!;

    private static JobContract JobOf(RenewalCheckPassKey key) => EvaluateActionJobHandler.CreateCheckPassJob(EvaluationRig.ActionId, Right, null, key, "corr-405o");

    private static async Task<RulesRunState> CompletesAsync(JobPath path, RenewalCheckPassKey key, int delivery = 1)
    {
        var (outcome, _) = await path.DeliverAsync(delivery, JobOf(key));
        outcome.Status.Should().Be(JobStatus.Completed);
        path.State.PassKey.Should().Be(key.ToString());
        return path.State;
    }

    private void ShouldHaveAppliedNothing(RulesRunState state, JobPath path)
    {
        state.Status.Should().Be(RulesRunStatus.CompletedWithDiagnostics);
        state.Execution.Should().Be(new RunExecution(EvaluateActionJobHandler.NothingToExecute, NotCurrent));
        (state.PlanStored, state.PlanHash, state.ErrorCode).Should().Be((false, null, null));
        path.Requested.Should().BeNull("nothing reached the executor");
        (_world.Renewals, _world.Rows.Count, path.Notices.Rows.Count).Should().Be((0, 0, 0));
    }

    private async Task IsRetriedAsync(JobPath path, RenewalCheckPassKey key, string code)
    {
        var (rows, renewals) = (_world.Rows.Keys.ToList(), _world.Renewals);
        path.Clear();
        for (var delivery = 1; delivery <= JobContract.MaxDeliveryCount; delivery++)
        {
            var (outcome, final) = await path.DeliverAsync(delivery, JobOf(key));
            (outcome.Status, final).Should().Be((JobStatus.Failed, delivery == JobContract.MaxDeliveryCount));
            (path.State.ErrorCode, path.State.Status).Should().Be((code, final ? RulesRunStatus.Failed : RulesRunStatus.InProgress));
            path.State.Execution.Should().BeNull();
        }

        path.Requested.Should().BeNull();
        (_world.Rows.Keys.ToList(), _world.Renewals).Should().BeEquivalentTo((rows, renewals));
    }
}
