using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.Services.Rules.Recalculation;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>
/// Task 408b-2: the Tasks people left out when recording earlier Actions of a right, as an evaluation gets them (<see cref="EngineLeftOutTaskReader"/>), and the two hosts that
/// list them beside the open blocks: the evaluate job and recalculation's evaluation.
/// </summary>
public class EngineLeftOutTaskReaderTests
{
    private const string WithLater = "US-PAT-OA-NONFINAL";
    private const string Later = "US.PAT.IDS.FILED";
    private static readonly Guid Right = RulesFactTestSupport.RightIdOf("patent-us-continuation");
    private static readonly Guid OtherRight = Guid.Parse("b2000000-0000-4000-8000-00000000408c");
    private static readonly Guid Evaluated = Guid.Parse("a0000000-0000-4000-8000-00000000408c");
    private static readonly Guid Earlier = Guid.Parse("a1000000-0000-4000-8000-00000000408c");
    private static readonly LocalDate Due = new(2027, 3, 1);
    private static readonly DateTime BaseDate = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly IReadOnlyList<CompiledRule> Rules = Compile();

    private readonly RunRowsFake _rows = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 9, 9, 0, 0, TimeSpan.Zero));

    // ── the reader ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "A left-out Task of an earlier Action of the right is given with its block, its key and its due date, and nothing else; the block has its Action's base date")]
    public async Task ReadsTheLeftOutTasks()
    {
        await RecordAsync(Earlier, Right, Entry(Earlier, "ssp", reason: "agreed"), Entry(Earlier, "bar", Due.PlusMonths(3)));

        var result = await ReadAsync();

        result.Outcome.Should().Be(EngineOpenBlocksOutcome.Ok);
        result.RefusalCode.Should().BeNull();
        var block = result.Blocks.Should().ContainSingle().Subject;
        (block.BlockId, block.RuleKey, block.RuleVersion, block.BaseDate).Should().Be((EngineOpenBlockReaderTests.BlockOf(Earlier, WithLater), WithLater, 1, new LocalDate(2026, 12, 1)));
        block.Members.Select(m => (m.MemberKey, m.DueDate)).Should().Equal(("bar", Due.PlusMonths(3)), ("ssp", Due));
    }

    [Fact(DisplayName = "No choice of the right: an answer with no block, and no other row is read")]
    public async Task NoChoice_IsAnEmptyAnswer()
    {
        var result = await ReadAsync();

        (result.Outcome, result.Blocks.Count).Should().Be((EngineOpenBlocksOutcome.Ok, 0));
        _rows.OpenBlockReads.Should().Be(0);
    }

    public static TheoryData<string> NotUsed() => new(Cases().Keys);

    /// <summary>What stands beside a choice that counts and is not used itself: how it is made, by case.</summary>
    private static Dictionary<string, Func<EngineLeftOutTaskReaderTests, Task>> Cases() => new(StringComparer.Ordinal)
    {
        ["the evaluated Action's own choice"] = async t =>
        {
            var block = EngineOpenBlockReaderTests.BlockOf(Other, WithLater); // of another Action: not left out as the evaluated Action's own block is
            await t.RecordAsync(Evaluated, Right, Entry(Evaluated), Entry(Evaluated) with { BlockId = block, MemberKey = BlockKeys.Remedy(block, "report") });
        },
        ["a Task another Action would have added to the evaluated Action's block"] = async t =>
        {
            var block = EngineOpenBlockReaderTests.BlockOf(Evaluated, WithLater);
            await t.RecordAsync(Other, Right, Entry(Other) with { BlockId = block, MemberKey = BlockKeys.Remedy(block, "report") });
        },
        ["an entry for another right"] = t => t.RecordAsync(Other, Right, Entry(Other) with { RightId = OtherRight.ToString("D") }),
        ["the choice of an Action of another right"] = t => t.RecordAsync(Other, OtherRight, Entry(Other) with { RightId = OtherRight.ToString("D") }),
        ["an entry that is marked as not counted"] = async t =>
        {
            await t.RecordAsync(Other, Right, Entry(Other));
            t.Change(Other, task => task with { NotCounted = true });
        },
        ["a choice stored when the earlier run began"] = async t =>
        {
            t._time.Advance(TimeSpan.FromHours(1));
            await t.RecordAsync(Other, Right, Entry(Other));
        },
        ["a rule with no later member"] = t => t.RecordAsync(Other, Right, Entry(Other, ruleKey: Rules.First(r => !LeftOutTasks.HasLaterTasks(r.Document)).Document.RuleKey)),
        ["a rule version the release does not have"] = t => t.RecordAsync(Other, Right, Entry(Other, version: 9)),
        ["the choice of an Action that is gone"] = async t =>
        {
            await t.RecordAsync(Other, Right, Entry(Other));
            t._rows.Rows.TryRemove(Other, out _);
        },
        ["a choice a person changed"] = async t =>
        {
            await t.RecordAsync(Other, Right, Entry(Other));
            t._rows.PersonWrite(RunId(Other), new() { [RunRecorder.ProgressColumn] = 100 });
        },
    };

    private static readonly Guid Other = Guid.Parse("a2000000-0000-4000-8000-00000000408c");

    [Theory(DisplayName = "Not used, beside a choice that is")]
    [MemberData(nameof(NotUsed))]
    public async Task IsNotUsed(string what)
    {
        await RecordAsync(Earlier, Right, Entry(Earlier));
        await Cases()[what](this);

        var result = await ReadAsync(createdBefore: Instant.FromUtc(2026, 12, 9, 10, 0));

        result.Outcome.Should().Be(EngineOpenBlocksOutcome.Ok);
        result.Blocks.Select(b => b.BlockId).Should().Equal(EngineOpenBlockReaderTests.BlockOf(Earlier, WithLater));
    }

    [Fact(DisplayName = "As of an earlier run a choice stored one second before it counts; without a limit one stored later counts too")]
    public async Task AsOfLimit()
    {
        await RecordAsync(Earlier, Right, Entry(Earlier)); // 09:00:00

        (await ReadAsync(createdBefore: Instant.FromUtc(2026, 12, 9, 9, 0, 0))).Blocks.Should().BeEmpty();
        (await ReadAsync(createdBefore: Instant.FromUtc(2026, 12, 9, 9, 0, 1))).Blocks.Should().ContainSingle();
        (await ReadAsync()).Blocks.Should().ContainSingle();
    }

    [Fact(DisplayName = "An entry counts by the right it names, whichever of the asked rights its Action is about")]
    public async Task ByTheRightOfTheEntry()
    {
        await RecordAsync(Earlier, OtherRight, Entry(Earlier));

        (await ReadAsync(rights: [Right])).Blocks.Should().BeEmpty("the Actions of the other right are not asked for");
        (await ReadAsync(rights: [Right, OtherRight])).Blocks.Should().ContainSingle();
        (await ReadAsync(rights: [OtherRight])).Blocks.Should().BeEmpty("the Task would be on a right that is not asked for");
    }

    [Fact(DisplayName = "A newer date a later run gave the Task is the one that counts; of two Actions that left out the same later Task the last one's")]
    public async Task TheLastDateCounts()
    {
        await RecordAsync(Earlier, Right, Entry(Earlier));
        Change(Earlier, task => task with { NewerDueDate = "2027-05-05", NewerDueDateRunId = Guid.NewGuid() });
        var block = EngineOpenBlockReaderTests.BlockOf(Earlier, WithLater);
        var remedy = Entry(Other) with { BlockId = block, MemberKey = BlockKeys.Remedy(block, "report") };
        await RecordAsync(Other, Right, remedy);
        _time.Advance(TimeSpan.FromMinutes(1));
        var third = Guid.Parse("a0100000-0000-4000-8000-00000000408c"); // its id sorts first
        await RecordAsync(third, Right, remedy with { SeenDueDate = Due.PlusDays(40) });

        var found = (await ReadAsync()).Blocks.Should().ContainSingle().Subject;

        found.Members.Select(m => (m.MemberKey, m.DueDate)).Should().BeEquivalentTo(new[] { ("bar", (LocalDate?)new LocalDate(2027, 5, 5)), (remedy.MemberKey, Due.PlusDays(40)) });
        found.BaseDate.Should().Be(new LocalDate(2026, 12, 1));
    }

    [Theory(DisplayName = "A read that faults is refused whole with the open blocks' code, never 'nothing left out': the search, the Actions' read, a row that is no document")]
    [InlineData("search")]
    [InlineData("actions")]
    [InlineData("unreadable")]
    public async Task Fault_IsRefused(string which)
    {
        await RecordAsync(Earlier, Right, Entry(Earlier));
        if (which == "unreadable")
            _rows.ForeignWrite(RunId(Earlier), new() { [RunRecorder.ResultColumn] = "{ not json" });
        else
            Fault(_rows, q => which == "search" ? RunRowsFake.IsTaskChoiceRead(q) : q.EntityName == EngineEventColumns.Table);

        var result = await ReadAsync();

        (result.Outcome, result.RefusalCode, result.Blocks.Count).Should().Be((EngineOpenBlocksOutcome.Unavailable, EngineOpenBlockCodes.Unavailable, 0));
    }

    [Fact(DisplayName = "Too many choices are refused with the open blocks' code; the caller's own cancellation is thrown")]
    public async Task TooMany_And_Cancellation()
    {
        TooMany(_rows);
        var result = await ReadAsync();
        (result.Outcome, result.RefusalCode, result.Blocks.Count).Should().Be((EngineOpenBlocksOutcome.TooLarge, EngineOpenBlockCodes.TooLarge, 0));

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        _rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ThrowsAsync(new OperationCanceledException());
        await FluentActions.Awaiting(() => Reader(_rows, _time).ReadAsync([Right], Evaluated, null, Rules, cancelled.Token)).Should().ThrowAsync<OperationCanceledException>();
    }

    // ── the evaluate job ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Job: the left-out Tasks reach the evaluation, with their rule: the later Task of a block that is not open is named in the plan, and only then")]
    public async Task Job_ListsTheLeftOutTasks()
    {
        var plans = new List<OutcomePlan>();
        foreach (var leftOut in new[] { true, false })
        {
            var (rig, payload) = await JobRigAsync(leftOut);
            (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Completed);
            plans.Add(EvaluateActionJobHandler.StoredPlanOf(rig.StoredState(EvaluationRig.RunId(payload)))!);
        }

        LeftOutMembers(plans[0]).Should().Equal("report");
        LeftOutMembers(plans[1]).Should().BeEmpty("the control: nothing was left out");
    }

    [Fact(DisplayName = "Job (must-fire): a fault of the read fails the attempt with its code, evaluates and executes nothing, and is retried; the final delivery fails the run")]
    public async Task Job_AFault_IsRetried()
    {
        var (rig, payload) = await JobRigAsync(leftOut: true);
        Fault(rig.Rows, RunRowsFake.IsTaskChoiceRead);
        var runId = EvaluationRig.RunId(payload);

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Failed);
        var state = rig.StoredState(runId);
        (state.ErrorCode, state.Status, state.PlanStored).Should().Be((EngineOpenBlockCodes.Unavailable, RulesRunStatus.InProgress, false));
        rig.Executor.Requests.Should().BeEmpty();

        (await rig.RunAsync(payload, deliveryCount: JobContract.MaxDeliveryCount)).Status.Should().Be(JobStatus.Failed);
        rig.StoredState(runId).Status.Should().Be(RulesRunStatus.Failed);
    }

    [Fact(DisplayName = "Job (must-fire): too many choices fail the run at once with its code, with nothing evaluated")]
    public async Task Job_TooMany_FailsTheRun()
    {
        var (rig, payload) = await JobRigAsync(leftOut: true);
        TooMany(rig.Rows);

        await rig.RunAsync(payload);

        var state = rig.StoredState(EvaluationRig.RunId(payload));
        (state.ErrorCode, state.Status, state.PlanStored).Should().Be((EngineOpenBlockCodes.TooLarge, RulesRunStatus.Failed, false));
        rig.Executor.Requests.Should().BeEmpty();
    }

    // ── recalculation ───────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Recalculation: a choice stored before the Action's trusted run reaches the evaluation, one stored after it does not")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Recalculation_ListsTheLeftOutTasksOfItsRun(bool beforeTheRun)
    {
        var rig = await RecalculationRigAsync(beforeTheRun);

        var result = await rig.EvaluateAsync();

        result.Code.Should().BeNull();
        LeftOutMembers(result.Plan!).Should().Equal(beforeTheRun ? ["report"] : []);
    }

    [Fact(DisplayName = "Recalculation (must-fire): a fault is a passing code, too many choices a final one; the Action is not evaluated")]
    public async Task Recalculation_AFault_IsNotEvaluated()
    {
        var rig = await RecalculationRigAsync(beforeTheRun: true);
        Fault(rig.Rows, RunRowsFake.IsTaskChoiceRead);
        var faulted = await rig.EvaluateAsync();
        TooMany(rig.Rows);
        var tooMany = await rig.EvaluateAsync();

        (faulted.Plan, faulted.Code).Should().Be((null, ActionEvaluationCodes.OpenBlocksUnavailable));
        (tooMany.Plan, tooMany.Code).Should().Be((null, ActionEvaluationCodes.OpenBlocksTooLarge));
    }

    // ── support ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private static List<string?> LeftOutMembers(OutcomePlan plan) =>
        plan.Diagnostics.Where(d => d.Kind == PlanDiagnosticKind.LeftOutByPerson).Select(d => d.MemberKey).ToList();

    /// <summary>The rule gets a member that a later Action adds to its open blocks: today no rule of the committed release has one.</summary>
    internal static (byte[] Bundle, byte[] Manifest) ReleaseWithALaterMember() => RulesReleaseFiles.WithRule(WithLater, AddLaterMember);

    private static void AddLaterMember(JsonObject rule) => rule["members"]!.AsArray().Add(JsonNode.Parse("""
        {
          "key": "report", "taskType": "PAT.IDS.FILE", "class": "Optional", "closureGroup": "RESPONSE", "closeMode": "quick", "gate": "Auto",
          "activation": { "on": "action", "actionTypeCode": "US.PAT.IDS.FILED" },
          "formula": [ { "op": "anchor", "kind": "actionBaseDate" }, { "op": "plus", "period": "P14D" }, { "op": "roll", "mode": "none" } ]
        }
        """));

    private static IReadOnlyList<CompiledRule> Compile() =>
        JsonNode.Parse(ReleaseWithALaterMember().Bundle)!["artifacts"]!.AsArray()
            .Where(artifact => artifact!["kind"]!.GetValue<string>() == "rule")
            .Select(artifact => CompiledRule.Compile(RuleJson.Parse(artifact!["content"]!.ToJsonString())))
            .ToList();

    private static async Task<(EvaluationRig Rig, EvaluateActionPayload Payload)> JobRigAsync(bool leftOut)
    {
        var rig = await EvaluationRig.CreateAsync(release: ReleaseWithALaterMember());
        rig.Rows.AddAction(EvaluationRig.ActionId, Later, BaseDate);
        if (leftOut)
            await RecordAsync(rig.Rows, rig.Time, Earlier, Right, Entry(Earlier));
        return (rig, new EvaluateActionPayload(EvaluationRig.ActionId, Right));
    }

    private static async Task<ActionPlanEvaluatorTests.Rig> RecalculationRigAsync(bool beforeTheRun)
    {
        var rig = await ActionPlanEvaluatorTests.Rig.CreateAsync(link: Right, ReleaseWithALaterMember());
        rig.Rows.Rows[EvaluationRig.ActionId]["sprk_eventtypecode"] = Later;
        if (beforeTheRun)
            await RecordAsync(rig.Rows, rig.Eval.Time, Earlier, Right, Entry(Earlier));
        rig.Eval.Time.Advance(TimeSpan.FromMinutes(5));
        (await rig.Eval.RunAsync(new EvaluateActionPayload(EvaluationRig.ActionId, Right))).Status.Should().Be(JobStatus.Completed);
        rig.Eval.Time.Advance(TimeSpan.FromMinutes(5));
        if (!beforeTheRun)
            await RecordAsync(rig.Rows, rig.Eval.Time, Earlier, Right, Entry(Earlier));
        return rig;
    }

    private static TaskChoiceEntry Entry(Guid action, string member = "bar", LocalDate? due = null, string ruleKey = WithLater, int version = 1, string? reason = null) =>
        TaskChoiceRowTests.Entry(action, Right, member, due ?? Due, ruleKey, version, reason);

    private static Guid RunId(Guid action) => RunRecorder.RunIdFor(action, Right, RunRecorder.TaskChoicePassKey);

    private Task RecordAsync(Guid action, Guid right, params TaskChoiceEntry[] entries) => RecordAsync(_rows, _time, action, right, entries);

    /// <summary>A person's Action about <paramref name="right"/>, and the choice made with it.</summary>
    private static async Task RecordAsync(RunRowsFake rows, TimeProvider time, Guid action, Guid right, params TaskChoiceEntry[] entries)
    {
        rows.AddAction(action, "US.PAT.OA.NONFINAL.MAILED", BaseDate);
        rows.LinkRight(action, right);
        (await Recorder(rows, time).RecordTaskChoiceAsync(action, right, "US.PAT.OA.NONFINAL.MAILED", RunRowsFake.Person, entries, RecordOwnerResolution.Owned(EvaluationRig.TeamId), CancellationToken.None))
            .Should().Be(TaskChoiceWriteOutcome.Stored);
    }

    /// <summary>What a later run of this application writes into every entry.</summary>
    private void Change(Guid action, Func<RunLeftOutTask, RunLeftOutTask> change)
    {
        var state = RulesRunState.TryParse(_rows.Rows[RunId(action)].GetAttributeValue<string>(RunRecorder.ResultColumn))!;
        state.TaskChoice = state.TaskChoice! with { Tasks = state.TaskChoice.Tasks.Select(change).ToList() };
        _rows.ForeignWrite(RunId(action), new() { [RunRecorder.ResultColumn] = state.Serialize() });
    }

    private Task<EngineLeftOutTasksResult> ReadAsync(Instant? createdBefore = null, params Guid[] rights) =>
        Reader(_rows, _time).ReadAsync(rights.Length == 0 ? [Right] : rights, Evaluated, createdBefore, Rules, CancellationToken.None);

    private static EngineLeftOutTaskReader Reader(RunRowsFake rows, TimeProvider time) => new(
        Recorder(rows, time), new EngineOpenBlockReader(rows.Service, NullLogger<EngineOpenBlockReader>.Instance), rows.Service, NullLogger<EngineLeftOutTaskReader>.Instance);

    private static RunRecorder Recorder(RunRowsFake rows, TimeProvider time) =>
        new(rows.Service, Mock.Of<IRecordOwnershipResolver>(), time, NullLogger<RunRecorder>.Instance);

    private static void Fault(RunRowsFake rows, Func<QueryExpression, bool> which) =>
        rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => which(q)), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("throttled"));

    private static void TooMany(RunRowsFake rows) =>
        rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => RunRowsFake.IsTaskChoiceRead(q)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection(Enumerable.Range(0, RunRecorder.MaxTaskChoices + 1).Select(_ => new Entity(RunRecorder.RunEntity, Guid.NewGuid())).ToList()));
}
