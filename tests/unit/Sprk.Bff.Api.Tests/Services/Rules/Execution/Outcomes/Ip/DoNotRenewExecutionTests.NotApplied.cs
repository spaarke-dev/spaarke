using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405ap (uac-r2): a period whose standing instruction is a parent's or a family's from a later period has no standing decision, and its open
/// Tasks say so. The plans are the evaluator's own, of the committed release's US maintenance fee with a grace and an instruction Task.
/// </summary>
public sealed partial class DoNotRenewExecutionTests
{
    private const int PayAuto = 659490000;

    private const string NotApplied =
        "An instruction from a related record was not applied to this period, because the years may be counted differently there. If nobody has decided yet, please decide for this period.";

    /// <summary>The committed release, its fee with a grace and an instruction Task too (<see cref="WithInstructionAndGrace"/>).</summary>
    private static ReleaseBundleContent WithThreeTasks()
    {
        var load = ReleaseBundleReader.Read(WithInstructionAndGrace().Bundle);
        load.Problems.Should().BeEmpty();
        return load.Content!;
    }

    private static (string Name, FactValue Value)[] Instruction(string code, string source, long? from, string scope = "ENGINE_MANAGED") =>
    [
        ("asset.renewalInstruction.code", FactValue.OfText(code)),
        ("asset.renewalInstruction.source", FactValue.OfText(source)),
        ("asset.renewalInstruction.fromPeriod", from is { } period ? FactValue.OfInteger(period) : FactValue.Null),
        ("asset.renewalInstruction.serviceStartDate", FactValue.Null),
        ("asset.renewalScope.code", FactValue.OfText(scope)),
    ];

    private List<string> PeriodTasks() => _world.Rows.Values.Select(r => MemberOf(r)!).Where(m => m.StartsWith("period:1/", StringComparison.Ordinal)).ToList();

    private string DescriptionOf(string member) =>
        _world.Rows.Values.Single(r => MemberOf(r) == member).GetAttributeValue<string>(PlanExecutor.DescriptionColumn);

    [Theory(DisplayName = "405ap must-fire: each new open Task of a period whose instruction is a parent's or a family's from a later period says it in one sentence, below the rule's warning, and names no level, record or value; the period has no 'do not pay' record")]
    [InlineData("DO_NOT_RENEW", "PARENT", 2L)]
    [InlineData("PAY_AUTO", "FAMILY", 9L)]
    [InlineData("PAID_OTHER_CHANNEL", "PARENT", 9L)]
    public async Task AnInstructionThatWasNotApplied_IsSaidOnEachOpenTask(string code, string source, long from)
    {
        _world.SetInstruction(Ask);
        var plan = Plan(WithThreeTasks(), instead: Instruction(code, source, from));

        var result = await ExecuteAsync(plan, Run);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Should().OnlyContain(i => i.State == nameof(IntentState.Applied));
        PeriodTasks().Should().BeEquivalentTo(InstructionMember, DueMember, GraceMember);
        foreach (var member in PeriodTasks())
            DescriptionOf(member).Should().Be(AssuranceText.For(plan.Intents.Single(i => i.MemberKey == member).Rule.Assurance!.Value) + Environment.NewLine + NotApplied);
        _world.Rows.Values.Single(r => MemberOf(r) == "period:1").GetAttributeValue<string>(PlanExecutor.DescriptionColumn).Should().NotContain(NotApplied, "only a Task says it");
    }

    [Theory(DisplayName = "405ap must-not-fire: no Task says it when a level covers the period, when there is no instruction, when the level cannot be used for another reason, or when the right is only monitored")]
    [InlineData("PAY_AUTO", "RIGHT", null)]
    [InlineData("ASK", "PARENT", 1L)]
    [InlineData("ASK", "FAMILY", null)]
    [InlineData("ASK", "DEFAULT", null)]
    [InlineData("PAY_AUTO", "PARENT", 0L)]
    [InlineData("PAY_AUTO", "OTHER", 5L)]
    [InlineData("PAY_AUTO", "PARENT", 5L, "MONITOR_ONLY")]
    public async Task AnyOtherInstruction_IsNotSaid(string code, string source, long? from, string scope = "ENGINE_MANAGED")
    {
        _world.SetInstruction(source == "RIGHT" ? PayAuto : Ask);
        var plan = Plan(WithThreeTasks(), instead: Instruction(code, source, from, scope));

        await ExecuteAsync(plan, Run);

        PeriodTasks().Should().Contain(DueMember, "the test's premise: an open Task");
        foreach (var member in PeriodTasks())
            DescriptionOf(member).Should().Be(AssuranceText.For(plan.Intents.Single(i => i.MemberKey == member).Rule.Assurance!.Value));
    }

    [Theory(DisplayName = "405ap must-fire: the Tasks that are there already say it when a later plan's walk ends at a parent's or a family's level, and no longer when a later one's does not; under Monitor only they never do; a 'do not pay' record never does")]
    [InlineData("ASK", "DEFAULT", null)]
    [InlineData("ASK", "PARENT", 1L)]
    [InlineData("PAY_AUTO", "PARENT", 0L)]
    [InlineData("PAY_AUTO", "PARENT", 5L, "MONITOR_ONLY")]
    public async Task TasksThatAreThereAlready_GetItAndLoseIt(string code, string source, long? from, string scope = "ENGINE_MANAGED")
    {
        _world.SetInstruction(Ask);
        var plan = Plan(WithThreeTasks(), instead: Instruction(code, source, from, scope));
        await ExecuteAsync(plan, Run);
        await ExecuteAsync(plan, LaterRun, plannedNow: true);
        var before = PeriodTasks().ToDictionary(m => m, DescriptionOf);
        before.Should().ContainKey(DueMember, "the test's premise");
        before.Values.Should().NotContainNulls().And.NotContain(t => t.Contains(NotApplied, StringComparison.Ordinal));

        (await ExecuteAsync(Plan(WithThreeTasks(), instead: Instruction("DO_NOT_RENEW", "FAMILY", 3)), ThirdRun, plannedNow: true)).State.Should().Be(PlanExecutionState.Executed);

        foreach (var (member, text) in before)
            DescriptionOf(member).Should().Be(NotApplied + Environment.NewLine + text);

        (await ExecuteAsync(plan, Guid.NewGuid(), plannedNow: true)).State.Should().Be(PlanExecutionState.Executed);

        foreach (var (member, text) in before)
            DescriptionOf(member).Should().Be(text);
    }

    [Fact(DisplayName = "405ap must-not-fire: in one plan, the Tasks of another period, of another rule's same period, and a record that is planned closed do not say it")]
    public void OtherTasksOfThePlan_DoNotSayIt()
    {
        var content = WithThreeTasks();
        var ended = Plan(content, instead: Instruction("DO_NOT_RENEW", "PARENT", 5));
        var second = Plan(content, lastRecordedPeriod: 1, instead: [.. Instruction("ASK", "DEFAULT", null), ("asset.renewal.lastPaidPeriod", FactValue.OfInteger(1))]);
        second.Intents.Should().Contain(i => i.MemberKey == SecondDueMember, "the test's premise: the next period");
        var due = ended.Intents.OfType<CreateTaskIntent>().Single(i => i.MemberKey == DueMember);
        var otherRule = due.Rule with { RuleKey = "OTHER-RULE" };
        var other = due with { IntentId = IntentId.Compute(Action.ToString("D"), otherRule, IntentKind.CreateTask, DueMember), Trace = due.Trace with { Rule = otherRule } };
        var closed = due with { ClosedOutcome = ContentCompletionOutcome.Abandoned };
        var plan = ended with { Intents = [.. ended.Intents, .. second.Intents, other] };

        string? Said(PlanIntent intent) => Claim(plan, intent, new Dictionary<string, object?>()).Columns[PlanExecutor.DescriptionColumn] as string;
        var warning = AssuranceText.For(due.Rule.Assurance!.Value);

        Said(due).Should().Be(warning + Environment.NewLine + NotApplied);
        second.Intents.OfType<CreateTaskIntent>().Select(Said).Should().NotBeEmpty().And.AllBe(warning);
        Said(other).Should().Be(warning);
        Said(closed).Should().StartWith(warning + Environment.NewLine).And.NotContain(NotApplied);
    }

    [Theory(DisplayName = "405ap: a long text of the handler is cut, never the sentence above it, with the rule's warning or without one")]
    [InlineData(true)]
    [InlineData(false)]
    public void ALongText_IsCutBelowTheSentence(bool draft)
    {
        var plan = Plan(WithThreeTasks(), instead: Instruction("DO_NOT_RENEW", "FAMILY", 5));
        var due = plan.Intents.OfType<CreateTaskIntent>().Single(i => i.MemberKey == DueMember);
        if (!draft)
            due = due with { Trace = due.Trace with { Rule = due.Rule with { Assurance = null } } };
        var first = (due.Rule.Assurance is { } tier ? AssuranceText.For(tier) + Environment.NewLine : "") + NotApplied + Environment.NewLine;

        var text = (string)Claim(plan, due, new Dictionary<string, object?> { [PlanExecutor.DescriptionColumn] = new string('x', PlanExecutor.DescriptionMaxLength) })
            .Columns[PlanExecutor.DescriptionColumn]!;

        text.Should().HaveLength(PlanExecutor.DescriptionMaxLength).And.Be(first + new string('x', PlanExecutor.DescriptionMaxLength - first.Length));
    }

    [Theory(DisplayName = "405ap: a level that cannot be used is logged once for a run's period with a code and the ids of the right and the period's row, and never what the level holds; no other end of the walk is")]
    [InlineData("OTHER", 5L, true)]
    [InlineData("PARENT", 0L, true)]
    [InlineData("PARENT", 5L, false)]
    [InlineData("RIGHT", 1L, false)]
    public async Task ALevelThatCannotBeUsed_IsLoggedOnce(string source, long from, bool logged)
    {
        _world.SetInstruction(Ask);
        var log = new Recalculation.CapturedLog();

        await ExecuteAsync(Plan(WithThreeTasks(), instead: Instruction("PAY_AUTO", source, from)), Run, log: log.For<PlanExecutor>());

        var lines = log.Text.Split('\n').Where(l => l.Contains("rules.exec.instruction_level_unusable", StringComparison.Ordinal)).ToList();
        lines.Should().HaveCount(logged ? 1 : 0);
        if (logged)
        {
            lines[0].Should().Contain(Run.ToString("D")).And.Contain(Right.ToString("D")).And.Contain(IpRenewalRowId.RowIdOf(Right, null, 1).ToString("D")).And.Contain("period 1");
            lines[0].Should().NotContain(source).And.NotContain("PAY_AUTO");
        }
    }

    private static EngineEventCreate Claim(OutcomePlan plan, PlanIntent intent, IReadOnlyDictionary<string, object?> columns, DateTime? decidedOn = null) => PlanExecutor.ClaimOf(
        new PlanExecutionRequest(Run, Action, Right, Family, plan.Release!, "settings-1", "corr-405ap", plan), intent, ContentGate.Auto, OutcomeApplyMode.Apply, columns, GateSettings.None,
        intent is CreateTaskIntent { ClosedOutcome: not null } ? decidedOn ?? BeforeTheLapse.UtcDateTime : null);
}
