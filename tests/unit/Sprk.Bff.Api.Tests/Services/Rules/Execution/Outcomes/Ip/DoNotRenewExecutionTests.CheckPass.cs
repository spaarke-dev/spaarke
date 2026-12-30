using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405ap, slice S3 (S3-9, S3-11): the check pass that gives an abandoned period its missing do-not-pay record, the whole way. IP's fact source, W3, W5, the
/// planner over the release in force, the recorded inputs and the executor are the real ones; only the start of the pass (task 405o) is not there yet, and
/// <see cref="JobPath.CheckAsync"/> takes its steps.
/// </summary>
public sealed partial class DoNotRenewExecutionTests
{
    [Theory(DisplayName = "405ap must-fire, the whole way: a period is abandoned while an open Task of it exists: no record; the Task is closed, or the item with the plan's own key is deleted: the next check pass makes the record, closed on the day of the decision; a second one makes nothing")]
    [InlineData("another rule version", (int)EventStatusCode.Completed)]
    [InlineData("another rule version", (int)EventStatusCode.Cancelled)]
    [InlineData("another Action", (int)EventStatusCode.Completed)]
    [InlineData("a held item", 0)]
    public async Task ACheckPass_MakesTheMissingRecordOnce(string made, int closedAs)
    {
        var (path, facts) = await PassPathAsync(held: made == "a held item");
        var work = _world.Row(DueMember);
        if (made != "a held item")
            Rekey(work, anotherAction: made == "another Action");
        Instruct(facts, DoNotRenew);

        var (_, first) = await path.CheckAsync(LaterRun);

        first!.State.Should().Be(PlanExecutionState.Executed);
        Outcome().Should().Be((int)IpFactCodes.OutcomeAbandoned, "the test's premise");
        Members().Should().Equal(DueMember);
        var decided = _world.Renewal[IpRenewalDecisionRules.DecidedOnColumn];

        if (made == "a held item")
            _world.Rows.Remove(work.Id);
        else
            work[EventStateColumns.StatusCode] = new OptionSetValue(closedAs);
        _clock.Advance(TimeSpan.FromDays(5));
        var (plan, second) = await path.CheckAsync(ThirdRun);

        plan!.Intents.Should().Contain(i => i.MemberKey == RecordMember, "the planner runs its walk again for the abandoned period");
        second!.State.Should().Be(PlanExecutionState.Executed);
        _world.Rows.Values.Count(r => MemberOf(r) == RecordMember).Should().Be(1);
        EngineTaskRow.IsOpenWork(_world.Record()).Should().BeFalse();
        CloseOf(_world.Record()).ClosedOn.Should().Be("2026-07-01");
        _world.Renewal[IpRenewalDecisionRules.DecidedOnColumn].Should().Be(decided, "the period was decided once");

        await NothingMoreAsync(async () => (await path.CheckAsync(Guid.NewGuid())).Result!);
        await NothingMoreAsync(async () => (await path.CheckAsync(ThirdRun)).Result!);
    }

    [Theory(DisplayName = "405ap must-not-fire, the whole way: a check pass of a period that a person decided, or that is settled, makes no record and no Task, and leaves the renewal row as it is; beside a person's Pay the open Task stays")]
    [InlineData("a person's Pay")]
    [InlineData("a person's Abandon")]
    [InlineData("paid")]
    [InlineData("not payable")]
    public async Task ACheckPass_OfAnotherEnd_MakesNothing(string kind)
    {
        var (path, facts) = await PassPathAsync();
        var pays = kind == "a person's Pay";
        if (pays)
        {
            Store(outcome: null, IpRenewalDecisionRules.DecisionPay, IpRenewalDecisionRules.ActorUser);
        }
        else
        {
            _world.Rows.Remove(_world.Row(DueMember).Id);
            Finish(kind);
        }

        Instruct(facts, DoNotRenew);

        await NothingMoreAsync(async () => (await path.CheckAsync(LaterRun)).Result!);

        Members().Should().Equal(pays ? [DueMember] : []);
    }

    [Fact(DisplayName = "405ap must-not-fire, the whole way: the period's open work cannot be read: neither side, and the pass is tried again; the retry makes the record")]
    public async Task ACheckPass_WhoseOpenWorkCannotBeRead_IsTriedAgain()
    {
        var path = await AbandonedWithoutRecordAsync();

        var (_, failed) = await path.CheckAsync(ThirdRun, beforeExecution: () => _world.AfterEngineRowsRead = () => throw new TimeoutException("dataverse"));

        failed!.State.Should().Be(PlanExecutionState.Failed);
        Members().Should().BeEmpty();
        (await path.CheckAsync(ThirdRun)).Result!.State.Should().Be(PlanExecutionState.Executed);
        Members().Should().Equal(RecordMember);
    }

    [Fact(DisplayName = "405ap must-not-fire, the whole way: the instruction no longer applies when the pass runs: the abandonment is taken back, the ordinary Task is made once, and no record")]
    public async Task ACheckPass_AfterTheInstructionEnded_MakesTheOrdinaryTasks()
    {
        var path = await AbandonedWithoutRecordAsync(out var facts);
        SetLevel(DoNotRenew, 3);
        facts().Follow(_world);

        (await path.CheckAsync(ThirdRun)).Result!.State.Should().Be(PlanExecutionState.Executed);

        Outcome().Should().BeNull();
        Members().Should().Equal(DueMember);
        EngineTaskRow.IsOpenWork(_world.Row(DueMember)).Should().BeTrue();
        await NothingMoreAsync(async () => (await path.CheckAsync(ThirdRun)).Result!);
    }

    /// <summary>IP takes an abandonment back only when the walk through the instructions ends at a level; another code leaves the stored decision as it is. The test pins what the pass does then.</summary>
    [Theory(DisplayName = "405ap, the whole way: the instruction has another code when the pass runs, or is removed at every level, or the scope is Monitor only, and IP keeps the abandonment: no Task and no record, the decision stays, and the pass shows the period for a person with a code of its own")]
    [InlineData("PARENT", PayAuto)]
    [InlineData("PARENT", Ask)]
    [InlineData("FAMILY", PayAuto)]
    [InlineData("RIGHT", PayAuto)]
    [InlineData("RIGHT", Ask)]
    [InlineData("no level", 0)]
    [InlineData("scope", (int)IpFactCodes.RenewalScopeMonitorOnly)]
    public async Task ACheckPass_WhenIpKeepsTheAbandonment_ShowsThePeriod(string level, int instruction)
    {
        var path = await AbandonedWithoutRecordAsync(out var facts);
        if (level == "RIGHT")
            _world.SetInstruction(instruction);
        else if (level == "no level")
            _world.RemoveInstructions();
        else if (level == "scope")
            _world.SetScope(instruction);
        else
        {
            _level = level;
            _world.SetParentInstruction(Ask, null);
            SetLevel(instruction, null);
        }

        facts().Follow(_world);

        PlanExecutionResult? result = null;
        await NothingMoreAsync(async () => result = (await path.CheckAsync(ThirdRun)).Result!);

        (Outcome(), Members().Count()).Should().Be(((int?)IpFactCodes.OutcomeAbandoned, 0));
        result!.Intents!.Select(i => (i.State, i.Code)).Should().Equal(
            (nameof(IntentState.AlreadyApplied), null), (nameof(IntentState.NotChosen), ExecutorCodes.PeriodStandingAbandoned));
        var shown = result.Reviews.Should().ContainSingle().Subject;
        (shown.Kind, shown.Severity, shown.Code).Should().Be((RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, ExecutorCodes.PeriodAbandonmentKept));
        shown.MemberKey.Should().Be(DueMember[..DueMember.IndexOf('/')]);
    }

    [Theory(DisplayName = "405ap, the whole way: the record is missing and the period's Action was deleted, or is about another right now: the pass writes nothing and gives a code for every part of the period")]
    [InlineData(true, PlanExecutionState.Executed, ExecutorCodes.RenewalSuperseded)]
    [InlineData(false, PlanExecutionState.Failed, EvaluateActionJobHandler.RightMismatchCode)]
    public async Task ACheckPass_WithoutItsAction_WritesNothing(bool deleted, PlanExecutionState state, string code)
    {
        var path = await AbandonedWithoutRecordAsync();
        var (rows, renewal) = (_world.Rows.Keys.ToList(), _world.Renewal.Attributes.ToList());

        var (_, result) = await path.CheckAsync(ThirdRun, beforeExecution: () =>
        {
            if (deleted)
                path.Rig.Rows.Rows.Remove(EvaluationRig.ActionId, out _);
            else
                path.Rig.Rows.Rows[EvaluationRig.ActionId][EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", Guid.NewGuid());
        });

        _world.Rows.Keys.Should().BeEquivalentTo(rows);
        _world.Renewal.Attributes.Should().BeEquivalentTo(renewal);
        result!.State.Should().Be(state);
        result.Intents!.Select(i => i.Code).Should().OnlyContain(c => c == code);
    }

    // ── What the pass is planned from ──

    [Fact(DisplayName = "405ap: the facts of a check pass: a period that stands abandoned under an instruction is open in them and everything else is as read; for every other period whose rows agree with the facts, open, settled or decided by a person, they are the facts as read")]
    public async Task ThePassesFacts_LeaveOnlyTheStandingAbandonmentOut()
    {
        var path = await AbandonedWithoutRecordAsync();
        var facts = await path.FactsNowAsync();

        var ofThePass = (await path.CheckPassFactsAsync(facts))!;

        ofThePass.Should().NotBeSameAs(facts.Facts);
        Differences(facts.Facts, ofThePass).Should().Contain("asset.renewal.lastRecordedPeriod").And.OnlyContain(f => f.StartsWith("asset.renewal.", StringComparison.Ordinal));
        Value(ofThePass, "asset.renewal.openPeriodNumber").Integer.Should().Be(1);
        Value(ofThePass, "asset.renewal.lastRecordedPeriod").Integer.Should().BeNull();
        (await path.CheckPassFactsAsync(facts, period: 2)).Should().BeSameAs(facts.Facts, "it has no row");

        foreach (var kind in new[] { "a person's Abandon", "paid", "not payable", "cancelled" })
        {
            Finish(kind);
            await AsReadAsync(kind);
        }

        Store(outcome: null, null, null);
        await AsReadAsync("the period is open");
        Store(outcome: null, IpRenewalDecisionRules.DecisionPay, IpRenewalDecisionRules.ActorUser);
        await AsReadAsync("a person's Pay");

        async Task AsReadAsync(string kind)
        {
            var now = await path.FactsNowAsync();
            (await path.CheckPassFactsAsync(now)).Should().BeSameAs(now.Facts, kind);
        }

        static FactValue Value(FactSnapshot of, string name) => of.TryGet(name, out var value) ? value : throw new InvalidOperationException(name);
        static IEnumerable<string> Differences(FactSnapshot a, FactSnapshot b) =>
            a.Names.Union(b.Names).Where(n => a.TryGet(n, out var one) != b.TryGet(n, out var other) || !Equals(one, other));
    }

    [Fact(DisplayName = "405ap must-not-fire: the facts of a check pass of a right that has no renewal row are the facts as read")]
    public async Task ThePassesFacts_WithoutARow_AreAsRead()
    {
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true, source: new IpFacts(_world).Resolver);
        var facts = await path.FactsNowAsync();
        _world.Renewals.Should().Be(0, "the test's premise");

        (await path.CheckPassFactsAsync(facts)).Should().BeSameAs(facts.Facts);
    }

    [Fact(DisplayName = "405ap: of every outcome a period can have, only the abandonment of a standing instruction is planned again by a check pass")]
    public void OnlyTheStandingAbandonment_IsPlannedAgain() =>
        Enum.GetValues<RenewalPeriodOutcome>().Where(RenewalInputsReader.IsStandingAbandoned).Should().Equal(RenewalPeriodOutcome.StandingAbandoned);

    [Theory(DisplayName = "405ap must-fire: when the right's rows and the facts do not agree, or a row's outcome is not known, there are no facts for the pass: nothing is planned")]
    [InlineData("the facts are older than the abandonment")]
    [InlineData("the facts are older than the period's opening again")]
    [InlineData("the facts are older than the payment")]
    [InlineData("an outcome of its own that is not known")]
    [InlineData("an unknown outcome beside it")]
    public async Task ThePassesFacts_ThatCannotBeTold(string kind)
    {
        var path = await AbandonedWithoutRecordAsync();
        var facts = await path.FactsNowAsync();
        (await path.CheckPassFactsAsync(facts)).Should().NotBeNull("the control");
        switch (kind)
        {
            case "the facts are older than the abandonment":
                var row = (Outcome(), Decision(), Choice(_world.Renewal, IpRenewalDecisionRules.DecisionActorColumn));
                Store(outcome: null, null, null);
                facts = await path.FactsNowAsync();
                Store(row.Item1, row.Item2, row.Item3);
                break;
            case "the facts are older than the period's opening again":
                Store(outcome: null, null, null);
                break;
            case "the facts are older than the payment":
                Finish("paid");
                break;
            case "an outcome of its own that is not known":
                Store(outcome: 1, null, null);
                break;
            case "an unknown outcome beside it":
                _world.AddRenewal(period: 2, outcome: 1);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }

        (await path.CheckPassFactsAsync(facts)).Should().BeNull();
    }

    // ── Helpers ──

    /// <summary>The job's first delivery with nobody's instruction: the period is raised and its due Task made, or held for a person.</summary>
    private async Task<(JobPath Path, IpFacts Facts)> PassPathAsync(bool held = false, (byte[] Bundle, byte[] Manifest)? release = null)
    {
        _world.Clock = _clock;
        var facts = new IpFacts(_world);
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true, source: facts.Resolver, release: release);
        path.Keeps = i => i is RaiseRenewalIntent or CreateTaskIntent { MemberKey: DueMember };
        if (held)
            path.Request = r => r with { Plan = Gated(r.Plan, ContentGate.Confirm) };
        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);
        Members().Should().Equal(DueMember);
        return (path, facts);
    }

    /// <summary>The right's own instruction from now on, in IP's rows and its facts.</summary>
    private void Instruct(IpFacts facts, int instruction)
    {
        _world.SetInstruction(instruction);
        facts.Follow(_world);
    }

    private Task<JobPath> AbandonedWithoutRecordAsync() => AbandonedWithoutRecordAsync(out _);

    /// <summary>The period is abandoned under its parent's instruction while an older rule version's Task was open, and that Task is gone since.</summary>
    private Task<JobPath> AbandonedWithoutRecordAsync(out Func<IpFacts> facts)
    {
        IpFacts? made = null;
        facts = () => made!;
        return RunAsync();

        async Task<JobPath> RunAsync()
        {
            (var path, made) = await PassPathAsync();
            var work = _world.Row(DueMember);
            Rekey(work, anotherAction: false);
            SetLevel(DoNotRenew, null);
            made.Follow(_world);
            (await path.CheckAsync(LaterRun)).Result!.State.Should().Be(PlanExecutionState.Executed);
            (Outcome(), Members().Single()).Should().Be(((int?)IpFactCodes.OutcomeAbandoned, DueMember), "the test's premise");
            _world.Rows.Remove(work.Id);
            return path;
        }
    }

    /// <summary>The Task is the same period's of another Action, or of another version of the rule.</summary>
    private void Rekey(Entity task, bool anotherAction)
    {
        var action = anotherAction ? Guid.NewGuid() : task.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction).Id;
        var version = int.Parse(task.GetAttributeValue<string>(EngineEventColumns.RuleVersion), System.Globalization.CultureInfo.InvariantCulture) + (anotherAction ? 0 : 1);
        task[EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, action);
        task[EngineEventColumns.RuleVersion] = version.ToString(System.Globalization.CultureInfo.InvariantCulture);
        task[EngineEventColumns.IntentKey] = IntentId.Compute(action.ToString("D"), new PlanRuleReference { RuleKey = RuleKey, Version = version, ContentHash = task.GetAttributeValue<string>(EngineEventColumns.ContentHash) }, IntentKind.CreateTask, MemberOf(task)!);
        task.Sealed();
        if (anotherAction)
        {
            _world.Entities.Setup(e => e.RetrieveAsync(EngineEventColumns.Table, action, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new Entity(EngineEventColumns.Table, action)
                {
                    ["createdby"] = new EntityReference("systemuser", Guid.NewGuid()),
                    [EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", Right),
                });
        }
    }
}
