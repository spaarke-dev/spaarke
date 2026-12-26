using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Notify;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;

/// <summary>
/// spaarke-rules-engine-r1 task 403: the CreateTask handler through the real executor (task 402) and the engine creator's real body
/// (<see cref="EngineEventCreator.BodyOf"/>). The claim store is an in-memory <c>sprk_event_intentkey</c> alternate key; the one server
/// create's own path is <c>RecordCreationServicePipelineSeamTests.EngineCreate</c>.
/// </summary>
public sealed class CreateTaskHandlerTests
{
    private static readonly Guid Action = Guid.Parse("40300000-0000-4000-8000-000000000001");
    private static readonly Guid Run = Guid.Parse("40300000-0000-4000-8000-0000000000a1");
    private static readonly PlanRuleReference Rule = new() { RuleKey = "US-PAT-OA-NONFINAL", Version = 7, ContentHash = "sha256:" + new string('a', 64) };
    private static readonly string Block = BlockKeys.BlockId(Action.ToString("D"), Rule.RuleKey, Rule.Version);

    private readonly BodyStore _store = new();

    [Fact]
    public async Task ANonFinalRejectionPlan_CreatesItsBlock_WithEveryStamp_AndTheSameBlockId()
    {
        var plan = Plan(
            Member("t3", "response", due: new LocalDate(2027, 3, 1)),
            Member("t4", "response", due: new LocalDate(2027, 4, 1)),
            Member("t5", "response", due: new LocalDate(2027, 5, 1)),
            Member("t6", "response", due: new LocalDate(2027, 6, 1), bar: new LocalDate(2027, 6, 1)),
            Member("report", "report", typeCode: "PAT.REPORT.CLIENT"));

        var result = await Executor().ExecuteAsync(Request(plan), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Select(i => i.State).Should().OnlyContain(s => s == "Applied");
        _store.Bodies.Should().HaveCount(5, "one row per member (design 6.2)");
        foreach (var (key, body) in _store.Bodies)
        {
            body[EngineEventColumns.BlockId].Should().Be(Block, "every member carries the one block id of the 010 decision (BlockKeys.BlockId)");
            body[EngineEventColumns.RuleKey].Should().Be(Rule.RuleKey);
            body[EngineEventColumns.RuleVersion].Should().Be("7");
            body[EngineEventColumns.ReleaseId].Should().Be("2027.Q1-full-draft");
            body[EngineEventColumns.ContentHash].Should().Be(Rule.ContentHash);
            body[EngineEventColumns.RunId].Should().Be(Run.ToString("D"));
            body[EngineEventColumns.EngineVersion].Should().Be("engine-1");
            body[EngineEventColumns.Source].Should().Be(EngineEventColumns.EngineSourceValue);
            body[EngineEventColumns.IntentKey].Should().Be(key);
            body[EngineEventCreator.SourceActionBind].Should().Be($"/sprk_events({Action:D})", "sprk_sourceaction names the Action whose evaluation made the row");
            body[EngineEventCreator.RegardingEventBind].Should().Be($"/sprk_events({Action:D})");
            body.Keys.Should().NotContain(CreateTaskHandler.NeverWrittenAtCreate, "the status triple is an update through its one owner (#3933), never a create value");
        }

        var tiers = _store.Bodies.Values.Where(b => Equals(b[EngineEventColumns.ClosureGroup], "response")).ToList();
        tiers.Should().HaveCount(4);
        tiers.Select(b => b[EngineEventColumns.MemberKey]).Should().BeEquivalentTo(["t3", "t4", "t5", "t6"]);
        tiers.Should().OnlyContain(b => Equals(b[CreateTaskHandler.TypeCodeColumn], "PAT.RESP.OA"));
        tiers.Single(b => Equals(b[EngineEventColumns.MemberKey], "t6"))[EngineEventColumns.FinalDueDate].Should().Be("2027-06-01",
            "the statutory bar is the engine's to set at create (Path A)");
        tiers.Select(b => b[EventStateColumns.DueDate]).Should().BeEquivalentTo(["2027-03-01", "2027-04-01", "2027-05-01", "2027-06-01"],
            "task 404: each tier's working due date is written at create (#3933 gave sprk_duedate one owner)");
        _store.Bodies.Values.Single(b => Equals(b[EngineEventColumns.MemberKey], "report")).Should().NotContainKey(EventStateColumns.DueDate,
            "a member whose intent has no due date names none");
        _store.Bodies.Values.Single(b => Equals(b[EngineEventColumns.MemberKey], "report"))[EngineEventColumns.ClosureGroup].Should().Be("report");
    }

    [Fact]
    public async Task ARepeatedDeliveryOfTheRun_CreatesNothingTwice_AndReappliesNothing()
    {
        var plan = Plan(Member("t3", "response"), Member("t4", "response"));

        var first = await Executor().ExecuteAsync(Request(plan), CancellationToken.None);
        var again = await Executor().ExecuteAsync(Request(plan), CancellationToken.None);

        first.State.Should().Be(PlanExecutionState.Executed);
        again.State.Should().Be(PlanExecutionState.Executed);
        _store.Creates.Should().Be(2, "the claim is the row: idempotent on the intent id (task 402 D4)");
        again.Intents!.Select(i => i.State).Should().OnlyContain(s => s == "Applied", "the resumed delivery calls the idempotent handler, which writes nothing");
    }

    [Fact]
    public void ATaskWithADueDateAndABar_CarriesBoth_InTheOwnersDateOnlyShape()
    {
        // The DEV run's US TM office-action "response" member: working due date 2026-08-04 under the statutory bar 2026-11-04.
        var columns = new CreateTaskHandler().ClaimColumns(Context(Member("response", "response", due: new LocalDate(2026, 8, 4), bar: new LocalDate(2026, 11, 4))));

        columns[EventStateColumns.DueDate].Should().Be("2026-08-04", "sprk_duedate is the intent's working (rolled) due date, Date Only");
        columns[EngineEventColumns.FinalDueDate].Should().Be("2026-11-04");
        columns.Keys.Should().NotContain([EventStateColumns.RescheduledDate, EventStateColumns.RescheduledByBind],
            "a create is not a reschedule: no reschedule stamps");
    }

    [Fact]
    public void ATaskWithADueDateAndNoBar_CarriesOnlyTheDueDate()
    {
        var columns = new CreateTaskHandler().ClaimColumns(Context(Member("extended", "response", due: new LocalDate(2026, 11, 4))));

        columns[EventStateColumns.DueDate].Should().Be("2026-11-04");
        columns.Should().NotContainKey(EngineEventColumns.FinalDueDate);
    }

    [Fact]
    public void ASystemAction_NeverCarriesADueDate()
    {
        var intent = Member("lapse", "response", due: new LocalDate(2027, 7, 1)) with { EventKind = PlanEventKind.SystemAction, TypeCode = "SYS.LAPSED", BaseDate = new LocalDate(2027, 7, 1) };

        new CreateTaskHandler().ClaimColumns(Context(intent)).Should().NotContainKey(EventStateColumns.DueDate);
    }

    [Fact]
    public async Task AResumedDelivery_WritesNoNewDueDate_EvenWhenThePlanNowSaysAnother()
    {
        var first = Plan(Member("t3", "response", due: new LocalDate(2027, 3, 1)));
        var resumed = Plan(Member("t3", "response", due: new LocalDate(2027, 3, 15))); // same intent id: the claim key ignores the date

        await Executor().ExecuteAsync(Request(first), CancellationToken.None);
        var again = await Executor().ExecuteAsync(Request(resumed), CancellationToken.None);

        again.State.Should().Be(PlanExecutionState.Executed);
        _store.Creates.Should().Be(1);
        _store.Bodies.Single().Value[EventStateColumns.DueDate].Should().Be("2027-03-01",
            "a claimed intent is never re-applied with a different payload (task 402 D4, wave 3b K2): the first delivery's row stands");
    }

    [Fact]
    public async Task AHeldGate_NamesNoDueDate()
    {
        var plan = Plan(Member("t3", "response", due: new LocalDate(2027, 3, 1)) with { Gate = ContentGate.Confirm });

        var result = await Executor().ExecuteAsync(Request(plan), CancellationToken.None);

        result.Intents!.Single().State.Should().Be("AwaitingConfirmation");
        _store.Bodies.Single().Value.Should().NotContainKey(EventStateColumns.DueDate, "a confirmation item is never the handler's Task (ADR-041)");
    }

    [Fact]
    public void ASystemAction_CarriesItsBaseDate_AndNoBar()
    {
        var intent = Member("lapse", "response") with { EventKind = PlanEventKind.SystemAction, TypeCode = "SYS.LAPSED", BaseDate = new LocalDate(2027, 7, 1), FinalDueDate = new LocalDate(2027, 7, 1) };

        var columns = new CreateTaskHandler().ClaimColumns(Context(intent));

        columns[EngineEventColumns.BaseDate].Should().Be("2027-07-01");
        columns.Should().NotContainKey(EngineEventColumns.FinalDueDate);
        columns[CreateTaskHandler.TypeCodeColumn].Should().Be("SYS.LAPSED");
    }

    [Fact]
    public void ClaimColumns_NeverNameAColumnTheCreatorOwns_OrTheDueDateAndStatus()
    {
        var columns = new CreateTaskHandler().ClaimColumns(Context(Member("t6", "response", due: new LocalDate(2027, 6, 1), bar: new LocalDate(2027, 6, 1))));

        var body = () => EngineEventCreator.BodyOf(new EngineRunRoute(EngineRunKind.Evaluation, Run),
            new EngineEventCreate(Action, Guid.NewGuid(), "sha256:" + new string('b', 64), new EngineEventStamp(Rule.RuleKey, "7", "r", Rule.ContentHash),
                EngineConfirmationState.AutoCreated, EngineConfidenceBand.Green)
            { Columns = columns });
        body.Should().NotThrow("the creator refuses a handler that names a stamp, the origin, the owner or a filing lookup");
        columns.Keys.Should().NotContain(CreateTaskHandler.NeverWrittenAtCreate);
    }

    [Fact]
    public void AnIntentOfAnotherKind_IsAnArgumentError()
    {
        var notify = new NotifyIntent
        {
            IntentId = IntentId.Compute(Action.ToString("D"), Rule, IntentKind.Notify, "n"),
            MemberKey = "n",
            Gate = ContentGate.Auto,
            Trace = Trace(),
            Template = "t",
            RecipientRole = "owner",
            Channel = default,
        };

        var act = () => new CreateTaskHandler().ClaimColumns(Context(notify));

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void TheRulesModule_RegistersTheCreateTaskHandler_AndNoCloseTaskHandlerUntilQ404_1()
    {
        // Task 404 (D-404-1): the UpdateField handler is not in the registry, so resolving it builds no engine route and needs no stand-ins.
        // Task 407a: the registry builds the Notify handler too; its host dependencies are stand-ins here.
        using var provider = new ServiceCollection().AddLogging().AddRulesModule().AddNotifyHandlerStandIns().BuildServiceProvider();
        using var scope = provider.CreateScope();

        var registry = scope.ServiceProvider.GetRequiredService<OutcomeHandlerRegistry>();

        registry.Resolve(IntentKind.CreateTask).Status.Should().Be(OutcomeHandlerStatus.Available);
        registry.Resolve(IntentKind.CreateTask).Handler.Should().BeOfType<CreateTaskHandler>();
        registry.Resolve(IntentKind.CloseTask).Status.Should().Be(OutcomeHandlerStatus.NotAvailable,
            "the close waits on owner question Q-404-1 (which Tasks it closes, the statuscode per outcome, the claim row): the executor holds CloseTask intents, writing nothing");
    }

    private PlanExecutor Executor() =>
        RenewalGuards.Executor(new OutcomeHandlerRegistry([new CreateTaskHandler()]), _store);

    private static PlanExecutionRequest Request(OutcomePlan plan) =>
        new(Run, Action, Guid.Parse("40300000-0000-4000-8000-000000000002"), null, "2027.Q1-full-draft", "settings-1", "corr-403", plan);

    private static OutcomeContext Context(PlanIntent intent) =>
        new(Request(Plan(intent)), intent, ContentGate.Auto, new EngineRunRoute(EngineRunKind.Evaluation, Run));

    private static DerivationTrace Trace() => new()
    {
        Rule = Rule,
        EffectiveDate = new LocalDate(2026, 12, 1),
        Steps = [],
        Facts = [],
        Authorities = [],
    };

    private static CreateTaskIntent Member(string member, string group, LocalDate? due = null, LocalDate? bar = null, string typeCode = "PAT.RESP.OA") => new()
    {
        IntentId = IntentId.Compute(Action.ToString("D"), Rule, IntentKind.CreateTask, member),
        MemberKey = member,
        Gate = ContentGate.Auto,
        Trace = Trace(),
        EventKind = PlanEventKind.Task,
        TypeCode = typeCode,
        BlockId = Block,
        ClosureGroup = group,
        DueDate = due,
        FinalDueDate = bar,
    };

    private static OutcomePlan Plan(params PlanIntent[] intents) => new()
    {
        SchemaVersion = OutcomePlan.SupportedSchemaVersion,
        Source = new PlanSource { ActionId = Action.ToString("D"), ActionTypeCode = "US.PAT.OA.NONFINAL.MAILED" },
        AsOf = new LocalDate(2026, 12, 1),
        Release = "2027.Q1-full-draft",
        EngineVersion = "engine-1",
        CalendarVersions = ["USPTO 2027.1"],
        Intents = intents,
        Diagnostics = [],
    };

    /// <summary>The intent-key alternate key in memory, keeping the body the real creator would send.</summary>
    private sealed class BodyStore : IEngineEventCreator
    {
        private int _creates;

        public ConcurrentDictionary<string, Dictionary<string, object?>> Bodies { get; } = new();

        private ConcurrentDictionary<string, (Guid Id, Guid Run)> Rows { get; } = new();

        public int Creates => _creates;

        public Task<EngineEventCreateResult> CreateAsync(EngineRunRoute route, EngineEventCreate create, string? correlationId, CancellationToken ct)
        {
            var body = EngineEventCreator.BodyOf(route, create);
            var id = Guid.NewGuid();
            if (!Rows.TryAdd(create.IntentKey, (id, route.RunId)))
                return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, Rows[create.IntentKey].Id));
            Interlocked.Increment(ref _creates);
            Bodies[create.IntentKey] = body;
            return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.Created, id));
        }

        public Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct) =>
            Task.FromResult(Rows.TryGetValue(intentKey, out var row) ? new EngineClaimHolder(row.Id, row.Run.ToString("D"), null) { Verified = true, Resumable = true } : null);

        public Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct) =>
            Task.FromResult(Rows.TryRemove(intentKey, out _) && Bodies.TryRemove(intentKey, out _));
    }
}
