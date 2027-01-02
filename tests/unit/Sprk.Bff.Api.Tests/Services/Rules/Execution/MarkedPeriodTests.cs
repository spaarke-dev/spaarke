using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Recalculation;
using Sprk.Bff.Api.Tests.Services.Rules.Closures;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using Rig = Sprk.Bff.Api.Tests.Services.Rules.Closures.ClosureTestRig;
using W = Sprk.Bff.Api.Tests.Services.Rules.Recalculation.RecalculationWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 405ah (D1, D2, D6, D7, D9): a renewal period that was planned after a closing of its right has a mark in its keys. Its claim, its Tasks and
/// its completion Action are its own, nothing left from before stands in their way, and a Task from before that is still open is the period's one Task. The plans here
/// carry the mark; no plan of the product does yet.
/// </summary>
public sealed class MarkedPeriodTests
{
    private const string Mark = "4051ee00aaaa4000800000000000c105";
    private const string SecondMark = "4051ee00aaaa4000800000000000c106";
    private const string FeePaid = "US.PAT.MAINT.FEE.PAID";

    private static readonly Guid Run = Guid.Parse("4051ee00-0000-4000-8000-0000000000a1");
    private static readonly Guid Later = Guid.Parse("4051ee00-0000-4000-8000-0000000000a2");
    private static readonly string[] Parts = ["instruction", "due", "grace"];

    private readonly RenewalWorld _world = new();

    private static string Key(string? part = null, string? mark = Mark, int period = RenewalWorld.Period) => CycleMemberKeys.Of(period, part, mark);

    private static string[] TasksOf(string? mark) => [.. Parts.Select(p => Key(p, mark))];

    private void Finish(Entity row, int status = EventStatusCode.Cancelled) =>
        _world.Write(row, EventStateColumns.StatusCode, new OptionSetValue(status), RenewalWorld.Person);

    // ── The keys of a period planned after a closing (D-3) ──

    [Fact(DisplayName = "405ah: a claim and finished Tasks from before the closing do not stop the new period: it has a claim, a row and Tasks of its own")]
    public async Task AClaimFromBefore_DoesNotStopTheNewPeriod()
    {
        await _world.RunAsync(_world.Make(), Run);
        foreach (var part in Parts)
            Finish(_world.TaskRow(Key(part, mark: null)));

        var result = await _world.RunAsync(_world.Make(mark: Mark), Later);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Should().HaveCount(4).And.OnlyContain(i => i.State == nameof(IntentState.Applied) && i.Code == null && i.LookalikeEventId == null);
        _world.Members.Should().Equal([.. TasksOf(null), .. TasksOf(Mark)]);
        _world.Events.Values.Select(r => r.GetAttributeValue<string>(EngineEventColumns.MemberKey)).Should().Contain([Key(mark: null), Key()], "each has its own claim");
    }

    [Theory(DisplayName = "405ah: a Task from before the closing that is still open is the period's Task, in every open status, and gets no second one beside it; the other way round as well")]
    [InlineData(null, Mark, EventStatusCode.Draft)]
    [InlineData(null, Mark, EventStatusCode.Open)]
    [InlineData(null, Mark, EventStatusCode.OnHold)]
    [InlineData(null, Mark, EventStatusCode.Reassigned)]
    [InlineData(Mark, SecondMark, EventStatusCode.Open)]
    [InlineData(Mark, null, EventStatusCode.Open)]
    public async Task AnOpenTaskFromBefore_NoSecondTask(string? before, string? after, int status)
    {
        await _world.RunAsync(_world.Make(mark: before), Run);
        var due = _world.TaskRow(Key("due", before));
        _world.Write(due, EventStateColumns.StatusCode, new OptionSetValue(status), RenewalWorld.Person);
        Finish(_world.TaskRow(Key("instruction", before)));
        Finish(_world.TaskRow(Key("grace", before)), EventStatusCode.Completed);

        var result = await _world.RunAsync(_world.Make(mark: after), Later);

        result.Intents!.Select(i => (i.State, i.Code)).Should().Equal(
            (nameof(IntentState.Applied), null), (nameof(IntentState.Applied), null),
            (nameof(IntentState.AlreadyApplied), ExecutorCodes.PeriodTaskExists), (nameof(IntentState.Applied), null));
        result.Intents![2].EventId.Should().Be(due.Id);
        _world.Members.Should().Equal([.. TasksOf(before), Key("instruction", after), Key("grace", after)]);

        // Once it is closed, the next evaluation makes the new period's own.
        Finish(due);
        (await _world.RunAsync(_world.Make(version: 4, mark: after), Guid.NewGuid())).State.Should().Be(PlanExecutionState.Executed);
        _world.Members.Should().Contain(Key("due", after)).And.HaveCount(6);
    }

    [Theory(DisplayName = "405ah: an open Task from before the closing that is not verified is shown to a person, and gives no second one; one that is finished stands in nobody's way")]
    [InlineData("its release", true)]
    [InlineData("its member", true)]
    [InlineData("its release", false)]
    [InlineData("its member", false)]
    public async Task ATaskFromBeforeThatIsNotVerified(string changed, bool open)
    {
        await _world.RunAsync(_world.Make().Only(Key("due", mark: null)), Run);
        var row = _world.TaskRow(Key("due", mark: null));
        _world.Write(row, changed == "its member" ? EngineEventColumns.MemberKey : EngineEventColumns.ReleaseId, "another", RenewalWorld.Person);
        if (!open)
            Finish(row);

        var result = await _world.RunAsync(_world.Make(mark: Mark).Only(Key("due")), Later);

        result.Intents!.Single().Should().Match<IntentOutcome>(i => open
            ? i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.PeriodTaskUnproven && i.LookalikeEventId == row.Id
            : i.State == nameof(IntentState.Applied) && i.Code == null && i.LookalikeEventId == null);
    }

    [Fact(DisplayName = "405ah must-not-fire: an open Task of another part or another period is not this Task, with a mark or without")]
    public async Task AnotherPartOrPeriod_IsNotTheTask()
    {
        await _world.RunAsync(_world.Make().Only(Key("grace", mark: null)), Run);
        await _world.RunAsync(_world.Make(period: 5).Only(Key("due", null, 5)), Run);

        var result = await _world.RunAsync(_world.Make(mark: Mark).Only(Key("due")), Later);

        result.Intents!.Single().Should().Match<IntentOutcome>(i => i.State == nameof(IntentState.Applied) && i.Code == null);
    }

    [Fact(DisplayName = "405ah: a second closing gives a third key: a claim and Tasks of their own once the ones before are finished, and nothing twice under one mark")]
    public async Task ASecondClosing_GivesAThirdKey()
    {
        foreach (var mark in new[] { null, Mark, SecondMark })
        {
            await _world.RunAsync(_world.Make(mark: mark), Guid.NewGuid());
            var again = await _world.RunAsync(_world.Make(version: 4, mark: mark), Guid.NewGuid());
            again.Intents!.Skip(1).Should().OnlyContain(i => i.Code == ExecutorCodes.PeriodTaskExists);
            foreach (var part in Parts)
                Finish(_world.TaskRow(Key(part, mark)));
        }

        _world.Members.Should().Equal([.. TasksOf(null), .. TasksOf(Mark), .. TasksOf(SecondMark)]);
    }

    // ── The key of the completion Action (D3, D7) ──

    [Fact(DisplayName = "405ah: the period of a completion Action with a mark is found by the ids of the right's closings, and one without is found as before")]
    public void ThePeriodOfAMarkedAction_IsFound()
    {
        var right = Guid.Parse("22222222-2222-4222-8222-222222222222");
        var (none, first, second) = (CompletionActionKey.For(right, FeePaid, 4), CompletionActionKey.For(right, FeePaid, 4, Mark), CompletionActionKey.For(right, FeePaid, 4, SecondMark));

        none.Should().Be("sha256:82c80cbaacd1507ab422f8b7acecc9afaa27c447d3bef80551969579de127c6e");
        first.Should().Be("sha256:da592668d8702cd98cb04b051b33de91cdc02a6838c7fd2086b506b4307fc1ad");
        second.Should().NotBe(first);

        foreach (var key in new[] { none, first, second })
            CompletionRegarding.IsPeriodKey(key, right, FeePaid, [Mark, SecondMark]).Should().BeTrue();
        CompletionRegarding.IsPeriodKey(none, right, FeePaid).Should().BeTrue();
        CompletionRegarding.IsPeriodKey(first, right, FeePaid).Should().BeFalse("nobody named the closing");
        CompletionRegarding.IsPeriodKey(second, right, FeePaid, [Mark]).Should().BeFalse("it is of another closing");
        CompletionRegarding.IsPeriodKey(first, right, "US.PAT.OTHER", [Mark]).Should().BeFalse();
        FluentActions.Invoking(() => CompletionActionKey.For(right, FeePaid, 4, Mark.ToUpperInvariant())).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => CompletionActionKey.For(right, FeePaid, 4, "")).Should().Throw<ArgumentException>("an empty mark is not 'no mark'");
    }

    // ── Every place that reads the key ──

    public static TheoryData<string> Users() => new(UserCases.Keys);

    private static readonly Dictionary<string, Func<Task>> UserCases = new()
    {
        ["ClosureService.Confirm: a held item of the period needs the version the person looked at"] = async () =>
        {
            var rig = new Rig();
            rig.Rows[Rig.HeldItem] = Rig.HeldRow(Rig.HeldItem, Key("due", Mark, 3));

            var result = await rig.Service().ConfirmAsync(Rig.HeldItem, Rig.ConfirmRequest(), rig.Caller(), CancellationToken.None);

            result.Refusal!.ErrorCode.Should().Be(RenewalItemCodes.VersionRequired);
            rig.Writes.Should().BeEmpty();
        },
        ["ClosureService.Renewal: Abandoned on the period's Task needs a decision"] = async () =>
        {
            var rig = MarkedClosure();

            (await rig.CloseAsync(RenewalClosureTestRig.DueTask, nameof(ContentCompletionOutcome.Abandoned))).Refusal!.ErrorCode.Should().Be(ClosureCodes.RenewalDecisionRequired);
        },
        ["ClosureService.Renewal and EngineRenewalTaskConfirmation: a close as Completed is recorded at IP, which asks whether the Task was closed for the period"] = async () =>
        {
            var rig = MarkedClosure();

            (await rig.CloseAsync(RenewalClosureTestRig.DueTask)).Refusal.Should().BeNull();

            rig.PaidAtIp.Should().BeTrue();
            (await rig.Confirmation().VerifyAsync(RenewalClosureTestRig.DueTask, Rig.Right, 3, CancellationToken.None)).Should().Be(IpRenewalTaskConfirmationAnswer.Known);
            (await rig.Confirmation().VerifyAsync(RenewalClosureTestRig.DueTask, Rig.Right, 4, CancellationToken.None)).Should().Be(IpRenewalTaskConfirmationAnswer.NotKnown);
        },
        ["EngineRenewalCloseInProgress: a started close of the period's Task is in progress"] = async () =>
        {
            var rig = MarkedClosure();
            rig.Rig.Rows[RenewalClosureTestRig.DueTask][CreateTaskHandler.NameColumn] = "Renewal fee";
            rig.Rig.ChangeBeforeWrite = RenewalClosureTestRig.DueTask;
            (await rig.CloseAsync(RenewalClosureTestRig.DueTask)).Refusal!.ErrorCode.Should().Be(ClosureCodes.RowChanged, "the test's premise");

            var answer = await new EngineRenewalCloseInProgress(rig.Rig.Dataverse.Object, rig.Rig.Runs(), NullLogger<EngineRenewalCloseInProgress>.Instance)
                .ReadAsync(RenewalClosureTestRig.Renewal, Rig.Right, 3, CancellationToken.None);

            answer.Should().BeOfType<IpRenewalCloseInProgressAnswer.InProgress>().Which.TaskId.Should().Be(RenewalClosureTestRig.DueTask);
        },
        ["PlanExecutor: a check pass for a period the reinstatement leaves behind is refused"] = async () =>
        {
            var world = new RenewalWorld();
            var plan = world.Make(mark: Mark);
            world.Reinstate(RenewalWorld.Period);

            var result = await world.Executor().ExecuteAsync(
                world.RequestOf(plan, Run) with { CheckPeriod = new RenewalCheckPeriod(Key(), [RenewalWorld.RuleKey]) }, CancellationToken.None);

            result.Intents!.Should().HaveCount(4).And.OnlyContain(i => i.State == nameof(IntentState.Refused) && i.Code == ExecutorCodes.PeriodSettled);
            world.Log.Should().NotContain("w3 write");
        },
        ["PlanExecutor: the period's Tasks pass the renewal guards: with other facts than the plan's nothing of it is written"] = async () =>
        {
            var world = new RenewalWorld();
            var plan = world.Make(mark: Mark).Only(TasksOf(Mark)); // without the raise, whose refusal would answer for its Tasks
            world.Grant = RenewalWorld.NewGrant;

            (await world.RunAsync(plan, Run)).Intents!.Should().HaveCount(3).And.OnlyContain(i => i.State == nameof(IntentState.NotChosen) && i.Code == ExecutorCodes.RenewalSuperseded);
            world.Members.Should().BeEmpty();
        },
        ["PlanExecutor: the Task the period already has is looked up before a create"] = async () =>
        {
            var world = new RenewalWorld();
            await world.RunAsync(world.Make(mark: Mark), Run);

            (await world.RunAsync(world.Make(version: 4, mark: Mark), Later)).Intents!.Skip(1).Should().HaveCount(3).And.OnlyContain(i => i.Code == ExecutorCodes.PeriodTaskExists);
            world.Members.Should().Equal(TasksOf(Mark));
        },
        ["RenewalPeriodTaskGuard: a held item of the period is found, and its claim is not one"] = async () =>
        {
            var world = new RenewalWorld();
            var plan = world.Make(mark: Mark);
            plan = plan with { Plan = plan.Plan with { Intents = plan.Plan.Intents.Select(i => i with { Gate = ContentGate.Confirm }).ToList() } };
            await world.RunAsync(plan, world.Store(plan, "first"));

            var held = await new RenewalPeriodTaskGuard(world.Entities.Object, NullLogger<RenewalPeriodTaskGuard>.Instance)
                .FindHeldAsync(world.RequestOf(plan, Run), new RenewalCheckPeriod(Key(), [RenewalWorld.RuleKey]), CancellationToken.None);

            held.Select(h => h.Own.MemberKey).Should().BeEquivalentTo(TasksOf(Mark));
            world.Events.Values.Should().Contain(r => r.GetAttributeValue<string>(EngineEventColumns.MemberKey) == Key(), "the test's premise: the claim is held too");
        },
        ["RenewalTaskCloseGuard: the period's due Task is completed on the closure route alone, and its instruction Task is not one"] = async () =>
        {
            var (due, instruction) = (Guid.NewGuid(), Guid.NewGuid());
            var stamps = new RenewalStampReads { MemberKeys = { [due] = Key("due"), [instruction] = Key("instruction") } };
            var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
            stamps.On(entities);

            (await RenewalTaskCloseGuard.RefuseCompletionAsync(entities.Object, stamps.Renewals, stamps.Releases, due, NullLogger.Instance, CancellationToken.None))!
                .RefusalCode.Should().Be(RenewalTaskCloseGuard.UseClosureRouteCode);
            (await RenewalTaskCloseGuard.RefuseCompletionAsync(entities.Object, stamps.Renewals, stamps.Releases, instruction, NullLogger.Instance, CancellationToken.None)).Should().BeNull();
        },
        ["ChangeSetItem: an unchanged date of the period's Task is a renewal Task's, and a claim-only item is refused"] = () =>
        {
            var key = new ChangeSetMatchKey(W.Action, W.RuleKey, Key("due"));
            var day = new DateOnly(2026, 6, 1);

            ChangeSetItem.Unchanged(Guid.NewGuid(), EventStateColumns.DueDate, day, key, "2", W.Hash2, "engine-2", "USPTO 2027.2", W.Right).Problem().Should().BeNull();
            ChangeSetItem.ClaimOnly(Guid.NewGuid(), key, IntentId.Compute(W.Action.ToString("D"), W.RuleKey, 2, IntentKind.CreateTask, key.MemberKey), "2", W.Hash2, null, null, W.Right)
                .IsGuardedPeriodTask().Should().BeTrue();
            return Task.CompletedTask;
        },
        ["RecalculationService, RenewalTaskWrites and AcceptHeldChange: the set names what the date was made from, a changed fact stops its write, and a held date needs the version"] = async () =>
        {
            var member = Key("due");
            var (due, newDue) = (new LocalDate(2026, 6, 1), new LocalDate(2026, 6, 15));
            var world = new W { SwitchedOn = true };
            world.AddPeriod(4);
            (await world.EvaluateAsync(W.Plan(W.Release1, W.TaskIntent(member, 1, due)), Run, W.Release1)).State.Should().Be(PlanExecutionState.Executed);
            world.PersonEdits(world.TaskOf(member).Id, EventStateColumns.DueDate, new DateOnly(2026, 6, 20));

            var set = await world.ComputeAsync(Later, W.Plan(W.Release2, W.TaskIntent(member, 2, newDue)), W.Release2);
            set.Items.Should().ContainSingle(i => i.Kind == ChangeSetItemKind.Changed).Which.Key.MemberKey.Should().Be(member);
            set.Renewals.Should().ContainSingle().Which.Inputs.Periods.Should().ContainSingle(p => p.Period == 4);
            (await world.ChangeSets.SaveAsync(set)).Outcome.Should().Be(ChangeSetSaveOutcome.Stored);
            world.Steps.Clear();
            var applied = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
            world.Steps.Should().Contain("facts", "the apply compares what the date was made from, as for every renewal Task");
            var held = applied.Items.Single(i => i.State == RecalculationItemState.Held).HeldChangeId!.Value;

            var accepted = await world.Accept().AcceptAsync(held, world.TaskOf(member).Id, W.Person, null, CancellationToken.None);

            (accepted.Outcome, accepted.Code).Should().Be((FieldWriteOutcome.Refused, RenewalItemCodes.VersionRequired));
        },
        ["NotifyHandler: a notice about the period's Task has an id of its own"] = () =>
        {
            string Id(string? mark) => IntentId.Compute(RenewalWorld.ActionId.ToString("D"), RenewalWorld.RuleKey, 3, IntentKind.CreateTask, Key("due", mark));

            new[] { null, Mark, SecondMark }.Select(m => NotifyHandler.OutboxRowIdFor(Id(m), RenewalWorld.Person)).Should().OnlyHaveUniqueItems();
            return Task.CompletedTask;
        },
    };

    /// <summary>
    /// One case for each place that reads a period's key, with a key that has a mark. The event writer's is a row of <c>EngineEventWriterActionCloseTests</c>, the intake's is
    /// <c>IpRenewalCompletionIntakeTests.APeriodWithAMark_IsClosedAndRecorded</c>, and the recalculation's members are rows of <c>RecalculationRenewalGuardTests</c>.
    /// </summary>
    [Theory(DisplayName = "405ah: each reader of a period's key takes one with a mark for the same period")]
    [MemberData(nameof(Users))]
    public Task TheUsersTable(string user) => UserCases[user]();

    private static RenewalClosureTestRig MarkedClosure()
    {
        var rig = new RenewalClosureTestRig();
        rig.UsePeriod(3, Mark);
        return rig;
    }
}
