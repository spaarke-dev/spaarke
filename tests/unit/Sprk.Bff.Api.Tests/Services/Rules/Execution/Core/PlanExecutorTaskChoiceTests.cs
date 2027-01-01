using System.Globalization;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Recalculation;
using Xunit;
using W = Sprk.Bff.Api.Tests.Services.Rules.Recalculation.RecalculationWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;

/// <summary>
/// spaarke-rules-engine-r1 task 408b-2: the executor and the Tasks a person left out when recording the Action. The choice is a real row, read and marked by the real recorder over an
/// in-memory table; the claims are an in-memory alternate key. The way from the job to the Tasks is <c>RecordCreationServicePipelineSeamTests.CandidateTaskChoiceExecution</c>.
/// </summary>
public sealed class PlanExecutorTaskChoiceTests
{
    private static readonly Guid FirstRun = RunRecorder.RunIdFor(W.Action, W.Right, EvaluateActionJobHandler.DefaultPassKey);
    private static readonly Guid LaterRun = RunRecorder.RunIdFor(W.Action, W.Right, "docket-build:1");
    private static readonly Guid ChoiceRow = RunRecorder.RunIdFor(W.Action, W.Right, RunRecorder.TaskChoicePassKey);
    private static readonly Guid Person = Guid.Parse("408b4000-0000-4000-8000-0000000000e1");
    private static readonly Guid Team = Guid.Parse("408b4000-0000-4000-8000-0000000000d1");
    private static readonly LocalDate Due = new(2027, 3, 1);
    private static readonly LocalDate NewDue = new(2027, 3, 15);

    private readonly RunRowsFake _rows = new();
    private readonly CapturedLog _log = new();
    private readonly Claims _claims = new();
    private readonly Counting _runs;

    public PlanExecutorTaskChoiceTests() => _runs = new Counting(_rows, _log);

    // ── What is left out ──

    [Theory(DisplayName = "408b-2 must-fire: a left-out Task has no claim, whatever its gate, and is finished; the others are created")]
    [InlineData(ContentGate.Auto)]
    [InlineData(ContentGate.Draft)]
    [InlineData(ContentGate.Confirm)]
    [InlineData(ContentGate.Manual)]
    public async Task ALeftOutTask_IsNotCreated(ContentGate gate)
    {
        await LeaveOutAsync("m2");

        var result = await ExecuteAsync(Plan(Task("m1", gate: gate), Task("m2", gate: gate), Task("m3", gate: gate)));

        (result.State, result.Code, result.Reviews).Should().Be((PlanExecutionState.Executed, null, null));
        _claims.Members.Should().Equal("m1", "m3");
        result.Intents![1].Should().Be(new IntentOutcome(Task("m2").IntentId, nameof(IntentKind.CreateTask), gate.ToString(), nameof(IntentState.NotChosen), ExecutorCodes.TaskLeftOut));
        result.Intents.Where((_, i) => i != 1).Should().OnlyContain(o => o.Code == null && o.EventId != null);
        _runs.Reads.Should().Be(1);
        _log.Text.Should().NotContain("m2");
    }

    [Fact(DisplayName = "408b-2 must-fire: the choice is read before the first create of anything, once for the plan")]
    public async Task TheChoice_IsReadFirst()
    {
        await LeaveOutAsync("m2");
        int? readsAtTheFirstCreate = null;
        _claims.BeforeCreate = _ => readsAtTheFirstCreate ??= _runs.Reads;

        await ExecuteAsync(Plan(Other(IntentKind.Notify, "n"), Task("m1"), Task("m2"), Task("m3")));

        (readsAtTheFirstCreate, _runs.Reads).Should().Be((1, 1));
        _claims.Members.Should().Equal("n", "m1", "m3");
    }

    [Fact(DisplayName = "408b-2: an Action without a choice is executed as before; the one read is all there is")]
    public async Task NoChoice_IsAsBefore()
    {
        var result = await ExecuteAsync(Plan(Task("m1"), Task("m2")));

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Select(i => i.State).Should().Equal(nameof(IntentState.Applied), nameof(IntentState.Applied));
        (_runs.Reads, _runs.Marks).Should().Be((1, 0));
    }

    [Fact(DisplayName = "408b-2: a plan without a Task that can be left out asks for no choice")]
    public async Task APlanWithoutSuchATask_ReadsNothing()
    {
        _runs.Answer = new TaskChoiceAnswer(TaskChoiceReadOutcome.Unavailable);

        var result = await ExecuteAsync(Plan(Other(IntentKind.Notify, "n"), Other(IntentKind.UpdateField, "f"), Task("no date", due: null),
            Task("system") with { EventKind = PlanEventKind.SystemAction }, Raise(), Task("period:1/due")));

        result.State.Should().Be(PlanExecutionState.Executed);
        _runs.Reads.Should().Be(0);
    }

    [Fact(DisplayName = "408b-2: a check pass of a renewal period asks for no choice: every Task that could be left out is outside it")]
    public async Task ACheckPass_ReadsNothing()
    {
        _runs.Answer = new TaskChoiceAnswer(TaskChoiceReadOutcome.Unavailable);

        var result = await ExecuteAsync(Plan(Raise(), Task("period:1/due"), Task("m1")), LaterRun, check: new RenewalCheckPeriod("period:1", [W.RuleKey]));

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents![2].Code.Should().Be(ExecutorCodes.NotInThisPass);
        _runs.Reads.Should().Be(0);
    }

    // ── Everything else ──

    [Theory(DisplayName = "408b-2 must-fire: a choice that names everything takes out the one Task that can be left out; field changes, notices, raises, both sides of a period, closed records and Tasks without a date run as without it")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EverythingElse_RunsAsWithoutAChoice(bool abandoned)
    {
        var plan = Plan(Other(IntentKind.UpdateField, "f"), Other(IntentKind.Notify, "n"), Other(IntentKind.CloseTask, "c"), Raise(),
            Task("period:1/do-not-pay") with { ClosedOutcome = ContentCompletionOutcome.Abandoned, Alternative = PlanAlternative.DoNotPayRecord },
            Task("period:1/due") with { Alternative = PlanAlternative.OpenTasks }, Task("period:1/grace") with { Alternative = PlanAlternative.OpenTasks },
            Task("no date", due: null), Task("system") with { EventKind = PlanEventKind.SystemAction }, Task("m1"));
        Handler[] Handlers() => [.. new[] { IntentKind.UpdateField, IntentKind.Notify, IntentKind.CloseTask, IntentKind.CreateTask }.Select(k => new Handler(k)), new(IntentKind.RaiseRenewal)
        {
            Answer = abandoned ? OutcomeApplyResult.Done with { PeriodStanding = IpRenewalPeriodStanding.StandingAbandoned, DecidedOn = new DateTime(2026, 5, 3, 0, 0, 0, DateTimeKind.Utc) } : OutcomeApplyResult.Done,
        }];
        var others = new Claims();
        var without = await ExecuteAsync(plan, claims: others, handlers: Handlers());
        others.Members.Should().Contain(abandoned ? "period:1/do-not-pay" : "period:1/due").And.Contain("m1");

        _runs.Answer = new TaskChoiceAnswer(TaskChoiceReadOutcome.Choice, new StoredTaskChoice(W.Action, W.Right, "US.PAT.OA.NONFINAL.MAILED", new RunTaskChoice
        {
            ChosenBy = Person,
            ChosenAt = "2026-12-09T12:00:00Z",
            Tasks = [.. plan.Intents.Select(i => new RunLeftOutTask { RuleKey = W.RuleKey, RuleVersion = 1, BlockId = "block-1", MemberKey = i.MemberKey, RightId = W.Right, SeenDueDate = "2027-03-01" })],
        }));
        var result = await ExecuteAsync(plan, handlers: Handlers());

        result.State.Should().Be(without.State);
        result.Reviews.Should().BeEquivalentTo(without.Reviews);
        result.Intents!.Select(Shape).SkipLast(1).Should().Equal(without.Intents!.Select(Shape).SkipLast(1));
        Shape(result.Intents![^1]).Should().Be((Task("m1").IntentId, nameof(IntentState.NotChosen), ExecutorCodes.TaskLeftOut));
        _claims.Members.Should().Equal(others.Members.Where(m => m != "m1"));

        static (string, string, string?) Shape(IntentOutcome o) => (o.IntentId, o.State, o.Code);
    }

    // ── Not known, not trusted ──

    [Theory(DisplayName = "408b-2 must-fire: a choice that cannot be read creates nothing at all, on the last delivery too; read again, the plan is executed with it")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnreadableChoice_CreatesNothing(bool final)
    {
        await LeaveOutAsync("m2");
        _runs.Answer = new TaskChoiceAnswer(TaskChoiceReadOutcome.Unavailable);
        var plan = Plan(Other(IntentKind.Notify, "n"), Task("m1"), Task("m2"));

        var result = await ExecuteAsync(plan, final: final);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.TaskChoiceUnavailable));
        result.Intents!.Select(i => (i.State, i.Code)).Should().Equal(
            (nameof(IntentState.NotReached), null), (nameof(IntentState.Failed), ExecutorCodes.TaskChoiceUnavailable), (nameof(IntentState.NotReached), null));
        _claims.Members.Should().BeEmpty();

        _runs.Answer = null;
        (await ExecuteAsync(plan)).State.Should().Be(PlanExecutionState.Executed);
        _claims.Members.Should().Equal("n", "m1");
    }

    [Fact(DisplayName = "408b-2 must-fire: a choice that somebody else changed leaves out nothing: every Task is created, and a person is shown the Action with a code, and nothing of the choice")]
    public async Task AnUntrustedChoice_CreatesEveryTask_AndIsShown()
    {
        await LeaveOutAsync("m2");
        _rows.PersonWrite(ChoiceRow, new() { ["sprk_name"] = "x" });

        var result = await ExecuteAsync(Plan(Task("m1"), Task("m2")));

        result.State.Should().Be(PlanExecutionState.Executed);
        _claims.Members.Should().Equal("m1", "m2");
        result.Reviews.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new RunDiagnostic(RunDiagnostics.TaskChoiceNotTrustedKind, RunDiagnosticSeverity.Review, Code: ExecutorCodes.TaskChoiceNotTrusted, RowIds: [W.Action]));
        _log.Text.Should().NotContain("m2").And.NotContain(Person.ToString());
    }

    [Fact(DisplayName = "408b-2: a left-out Task that the plan does not have changes nothing: every Task is created, and nobody is shown anything")]
    public async Task ATaskThePlanDoesNotHave_ChangesNothing()
    {
        await LeaveOutAsync("m9");

        var result = await ExecuteAsync(Plan(Task("m1"), Task("m2")));

        (result.State, result.Code, result.Reviews).Should().Be((PlanExecutionState.Executed, null, null));
        _claims.Members.Should().Equal("m1", "m2");
        _runs.Marks.Should().Be(0);
    }

    [Fact(DisplayName = "408b-2: the review item of an untrusted choice is this delivery's: an earlier delivery's never stays")]
    public void TheReviewItem_IsOfThisDelivery()
    {
        var item = RunDiagnostics.TaskChoiceNotTrusted(W.Action);

        var first = RunDiagnostics.WithExecution([], [], null, [item], out _);
        first.Should().Equal(item);
        RunDiagnostics.StatusOf(first).Should().Be(RulesRunStatus.CompletedWithDiagnostics);
        RunDiagnostics.WithExecution(first, [], null, [item], out _).Should().Equal(item);
        RunDiagnostics.WithExecution(first, [], null, null, out _).Should().BeEmpty();
    }

    // ── Another date ──

    [Fact(DisplayName = "408b-2 must-fire: on the first run a Task with another date than the person saw is created like any other; that is stored before anything is created, once")]
    public async Task AnotherDate_OnTheFirstRun_CreatesTheTask()
    {
        await LeaveOutAsync("m2", "m3");
        bool? markedAtTheFirstCreate = null;
        _claims.BeforeCreate = _ => markedAtTheFirstCreate ??= Entry("m2").NotCounted;
        var plan = Plan(Task("m1"), Task("m2", NewDue), Task("m3"));

        var result = await ExecuteAsync(plan);

        result.State.Should().Be(PlanExecutionState.Executed);
        markedAtTheFirstCreate.Should().BeTrue();
        _claims.Members.Should().Equal("m1", "m2");
        result.Intents!.Select(i => i.Code).Should().Equal(null, null, ExecutorCodes.TaskLeftOut);
        result.Reviews.Should().BeNull();
        (Entry("m2").NotCounted, Entry("m3").NotCounted, Entry("m2").SeenDueDate).Should().Be((true, false, "2027-03-01"));

        var stored = _rows.Rows[ChoiceRow].GetAttributeValue<string>(RunRecorder.ResultColumn);
        (await ExecuteAsync(plan)).Intents!.Select(i => i.State).Should().Equal(nameof(IntentState.Applied), nameof(IntentState.Applied), nameof(IntentState.NotChosen));
        _claims.Members.Should().Equal("m1", "m2");
        _rows.Rows[ChoiceRow].GetAttributeValue<string>(RunRecorder.ResultColumn).Should().Be(stored);
        _runs.Marks.Should().Be(1);
    }

    [Theory(DisplayName = "408b-2 must-fire: when that cannot be stored, nothing is created and the run is retried; the retry reads the choice again")]
    [InlineData("the write faults")]
    [InlineData("somebody else writes in between")]
    [InlineData("the choice is gone")]
    public async Task AMarkThatIsNotStored_CreatesNothing(string how)
    {
        await LeaveOutAsync("m2");
        switch (how)
        {
            case "the write faults": _runs.MarkAnswer = TaskChoiceRefreshOutcome.Unavailable; break;
            case "the choice is gone": _runs.MarkAnswer = TaskChoiceRefreshOutcome.NoChoice; break;
            default: _rows.BeforeConditionalUpdate = () => _rows.ForeignWrite(ChoiceRow, []); break;
        }

        var plan = Plan(Task("m1"), Task("m2", NewDue));

        var result = await ExecuteAsync(plan, final: how == "the write faults");

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, ExecutorCodes.TaskChoiceUnavailable));
        _claims.Members.Should().BeEmpty();
        Entry("m2").NotCounted.Should().BeFalse();

        _runs.MarkAnswer = null;
        (await ExecuteAsync(plan)).State.Should().Be(PlanExecutionState.Executed);
        _claims.Members.Should().Equal("m1", "m2");
        Entry("m2").NotCounted.Should().BeTrue();
    }

    [Fact(DisplayName = "408b-2 must-fire: on a later run another date does not bring the Task back, and nothing is marked")]
    public async Task AnotherDate_OnALaterRun_LeavesTheTaskOut()
    {
        await LeaveOutAsync("m2");

        var result = await ExecuteAsync(Plan(Task("m1"), Task("m2", NewDue)), LaterRun);

        _claims.Members.Should().Equal("m1");
        result.Intents![1].Code.Should().Be(ExecutorCodes.TaskLeftOut);
        (_runs.Marks, Entry("m2").NotCounted).Should().Be((0, false));
    }

    [Fact(DisplayName = "408b-2: a recalculation after the first run does not ask for the left-out Task again")]
    public async Task ARecalculation_LeavesItOut()
    {
        var world = new W { Runs = _rows };
        _rows.Identity = W.App;
        await LeaveOutAsync("m2");
        var run = Request(Plan(Task("m1"), Task("m2")), FirstRun);
        (await RenewalGuards.Executor(new OutcomeHandlerRegistry([new Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events.CreateTaskHandler()]), world.Creator, runs: _runs)
            .ExecuteAsync(run, CancellationToken.None)).State.Should().Be(PlanExecutionState.Executed);
        world.Members().Should().Equal("m1");

        var set = await world.ComputeAsync(Guid.Parse("408b4000-0000-4000-8000-0000000f0001"), Plan(Task("m1", NewDue), Task("m2", NewDue)), W.Release1);

        set.Items.Should().ContainSingle().Which.Key.MemberKey.Should().Be("m1");
        set.LeftOutByPerson.Should().ContainSingle().Which.Key.MemberKey.Should().Be("m2");
    }

    // ── Helpers ──

    private async Task LeaveOutAsync(params string[] members) =>
        (await _runs.RecordTaskChoiceAsync(W.Action, W.Right, "US.PAT.OA.NONFINAL.MAILED", Person,
            [.. members.Select(m => TaskChoiceRowTests.Entry(W.Action, W.Right, m, Due, W.RuleKey, reason: "handled elsewhere"))], RecordOwnerResolution.Owned(Team), CancellationToken.None))
        .Should().Be(TaskChoiceWriteOutcome.Stored);

    private RunLeftOutTask Entry(string member) =>
        RulesRunState.TryParse(_rows.Rows[ChoiceRow].GetAttributeValue<string>(RunRecorder.ResultColumn))!.TaskChoice!.Tasks.Single(t => t.MemberKey == member);

    private Task<PlanExecutionResult> ExecuteAsync(
        OutcomePlan plan, Guid? run = null, bool final = false, RenewalCheckPeriod? check = null, Claims? claims = null, IReadOnlyList<Handler>? handlers = null) =>
        RenewalGuards.Executor(new OutcomeHandlerRegistry([.. handlers ?? [new(IntentKind.CreateTask), new(IntentKind.Notify), new(IntentKind.UpdateField), new(IntentKind.RaiseRenewal)]]),
                claims ?? _claims, logger: _log.For<PlanExecutor>(), runs: _runs)
            .ExecuteAsync(Request(plan, run ?? FirstRun, final, check), CancellationToken.None);

    private static PlanExecutionRequest Request(OutcomePlan plan, Guid run, bool final = false, RenewalCheckPeriod? check = null) =>
        new(run, W.Action, W.Right, null, W.Release1, "settings-1", "corr-408b", plan, FinalDelivery: final, OfficeZones: RenewalGuards.Zones,
            RenewalInputs: RenewalInputsDouble.InputsOf(plan, W.Right), Caller: FactCaller.ForBackgroundRun(), CheckPeriod: check);

    private static OutcomePlan Plan(params PlanIntent[] intents) => W.Plan(W.Release1, intents);

    private static CreateTaskIntent Task(string member, ContentGate gate = ContentGate.Auto) => Task(member, Due, gate);

    private static CreateTaskIntent Task(string member, LocalDate? due, ContentGate gate = ContentGate.Auto) => W.TaskIntent(member, 1, due) with { Gate = gate };

    private static string IdOf(IntentKind kind, string member) => IntentId.Compute(W.Action.ToString("D", CultureInfo.InvariantCulture), W.Rule(1), kind, member);

    private static PlanIntent Other(IntentKind kind, string member) => kind switch
    {
        IntentKind.Notify => new NotifyIntent { IntentId = IdOf(kind, member), MemberKey = member, Gate = ContentGate.Auto, Trace = Task("m1").Trace, Template = "t", RecipientRole = "owner", Channel = default },
        IntentKind.UpdateField => new UpdateFieldIntent
        {
            IntentId = IdOf(kind, member),
            MemberKey = member,
            Gate = ContentGate.Auto,
            Trace = Task("m1").Trace,
            Field = "asset.dates.expiry",
            ValueKind = RuleValueKind.Date,
            DateValue = Due,
        },
        IntentKind.CloseTask => new CloseTaskIntent
        {
            IntentId = IdOf(kind, member),
            MemberKey = member,
            Gate = ContentGate.Auto,
            Trace = Task("m1").Trace,
            Disposition = CloseDisposition.Supersede,
            TaskTypes = ["PAT.RESP.OA"],
        },
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static RaiseRenewalIntent Raise() => new()
    {
        IntentId = IdOf(IntentKind.RaiseRenewal, "period:1"),
        MemberKey = "period:1",
        Gate = ContentGate.Auto,
        Trace = Task("m1").Trace,
        PeriodNumber = 1,
        PeriodKind = ParametersCyclePeriodKind.Maintenance,
        BasisDate = new LocalDate(2023, 6, 13),
        BasisDateKind = "GRANT",
        DueDate = new LocalDate(2026, 12, 14),
    };

    /// <summary>The real recorder, counted, with an answer of its own when a test gives one.</summary>
    private sealed class Counting(RunRowsFake rows, CapturedLog log)
        : RunRecorder(rows.Service, Moq.Mock.Of<IRecordOwnershipResolver>(Moq.MockBehavior.Strict), TimeProvider.System, log.For<RunRecorder>())
    {
        public int Reads { get; private set; }

        public int Marks { get; private set; }

        public TaskChoiceAnswer? Answer { get; set; }

        public TaskChoiceRefreshOutcome? MarkAnswer { get; set; }

        internal override Task<TaskChoiceAnswer> ReadTaskChoiceAsync(Guid actionId, Guid rightId, CancellationToken ct)
        {
            Reads++;
            return Answer is { } answer ? System.Threading.Tasks.Task.FromResult(answer) : base.ReadTaskChoiceAsync(actionId, rightId, ct);
        }

        internal override Task<TaskChoiceRefreshOutcome> MarkTaskChoiceNotCountedAsync(
            Guid actionId, Guid rightId, IReadOnlyList<(Guid RightId, string RuleKey, string MemberKey)> tasks, CancellationToken ct)
        {
            Marks++;
            return MarkAnswer is { } answer ? System.Threading.Tasks.Task.FromResult(answer) : base.MarkTaskChoiceNotCountedAsync(actionId, rightId, tasks, ct);
        }
    }

    private sealed class Handler(IntentKind kind) : IOutcomeHandler
    {
        public IntentKind Kind => kind;

        public bool CanDraft => false;

        public OutcomeApplyResult Answer { get; init; } = OutcomeApplyResult.Done;

        public IReadOnlyDictionary<string, object?> ClaimColumns(OutcomeContext context) => new Dictionary<string, object?> { ["sprk_eventname"] = "Respond" };

        public Task<OutcomeApplyResult> ApplyAsync(OutcomeContext context, OutcomeApplyMode mode, CancellationToken ct) => System.Threading.Tasks.Task.FromResult(Answer);

        public Task CompensateAsync(OutcomeContext context, CancellationToken ct) => System.Threading.Tasks.Task.CompletedTask;
    }

    /// <summary>The intent key, in memory: one row per key; the member keys in create order.</summary>
    private sealed class Claims : IEngineEventCreator
    {
        private readonly Dictionary<string, (Guid Id, Guid Run)> _held = [];

        public List<string> Members { get; } = [];

        public Action<EngineEventCreate>? BeforeCreate { get; set; }

        public Task<EngineEventCreateResult> CreateAsync(EngineRunRoute route, EngineEventCreate create, string? correlationId, CancellationToken ct)
        {
            BeforeCreate?.Invoke(create);
            if (_held.TryGetValue(create.IntentKey, out var held))
                return System.Threading.Tasks.Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, held.Id));
            var id = Guid.NewGuid();
            _held[create.IntentKey] = (id, route.RunId);
            Members.Add(create.MemberKey!);
            return System.Threading.Tasks.Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.Created, id));
        }

        public Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct) => System.Threading.Tasks.Task.FromResult(
            _held.TryGetValue(intentKey, out var row) ? new EngineClaimHolder(row.Id, row.Run.ToString("D"), null) { Verified = true, Resumable = true } : null);

        public Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct) => System.Threading.Tasks.Task.FromResult(_held.Remove(intentKey));
    }
}
