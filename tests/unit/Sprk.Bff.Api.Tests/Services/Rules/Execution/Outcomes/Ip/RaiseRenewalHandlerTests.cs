using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405a: the RaiseRenewal outcome handler writes each renewal period a plan raises through IP's own W3 writer.
/// The executor is the real <see cref="PlanExecutor"/> (claims in memory) and W3 is the real <see cref="IpRenewalPeriodWriter"/> with its real
/// W5 standing hand-off, over a scripted application Dataverse that holds the rows as state and applies a transaction all or nothing; the
/// per-right lease is the process-local one. Only the Dataverse service, the claim store and the owner resolver are doubles.
/// The Q-IP-4043 Closed skip (a Closed right never reaches the executor, so never W3) is proved through the job in
/// <c>Services/Rules/Evaluation/EvaluateActionJobHandlerSubjectStateTests.cs</c>.
/// </summary>
public sealed class RaiseRenewalHandlerTests
{
    private static readonly Guid Action = Guid.Parse("405a0000-0000-4000-8000-000000000001");
    private static readonly Guid Run = Guid.Parse("405a0000-0000-4000-8000-0000000000a1");
    private static readonly Guid Right = Guid.Parse("405a0000-0000-4000-8000-0000000000b1");
    private static readonly Guid Family = Guid.Parse("405a0000-0000-4000-8000-0000000000f1");
    private static readonly Guid Me = Guid.Parse("405a0000-0000-4000-8000-0000000000ee");
    private static readonly Guid RecordWriter = Guid.Parse("405a0000-0000-4000-8000-0000000000ab");
    private const string Release = "2027.Q1-full-draft";

    private static readonly IReadOnlyDictionary<string, string> Zones = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["USPTO"] = "America/New_York",
        ["EPO"] = "Europe/Berlin",
        ["EPO-MUNICH"] = "Europe/Berlin",
    };

    private readonly W3Dataverse _dataverse = new();

    // =====================================================================================
    // Must fire: an executed plan writes exactly one period through W3, with FromIntent's values
    // =====================================================================================

    [Fact(DisplayName = "405a must-fire: a RaiseRenewal intent in an executed plan writes exactly one W3 period row, with the values FromIntent builds, and the right's next renewal date")]
    public async Task AnExecutedPlan_WritesOnePeriod_ThroughW3()
    {
        var intent = Intent(4, through: 5);

        var result = await Executor().ExecuteAsync(Request(Plan(intent)), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Should().ContainSingle().Which.State.Should().Be(nameof(IntentState.Applied));

        // One W3 transaction: the row's create and the right's next renewal date, together.
        _dataverse.Transactions.Should().ContainSingle().Which.Should().HaveCount(2);
        var row = _dataverse.Renewals.Should().ContainSingle().Subject.Value;
        row.Id.Should().Be(IpRenewalPeriodRules.RowIdOf(Right, null, 4), "the row id is W3's, per (right, design item, period)");
        row.GetAttributeValue<EntityReference>("sprk_rightid").Id.Should().Be(Right, "the job-verified right of the run");
        row.GetAttributeValue<int>("sprk_periodnumber").Should().Be(4);
        row.GetAttributeValue<int>("sprk_periodscovered").Should().Be(2, "Q-109-4: ThroughPeriodNumber reaches W3 as the periods covered (5 - 4 + 1)");
        row.GetAttributeValue<DateTime>("sprk_basisdate").Should().Be(new DateTime(2022, 6, 1));
        row.GetAttributeValue<OptionSetValue>("sprk_basiskind").Value.Should().Be(100000001, "GRANT");
        row.GetAttributeValue<DateTime>("sprk_duedate").Should().Be(new DateTime(2026, 6, 1));
        row.GetAttributeValue<DateTime>("sprk_originalduedate").Should().Be(new DateTime(2026, 6, 1));
        row.GetAttributeValue<DateTime>("sprk_graceperiodend").Should().Be(new DateTime(2026, 12, 1));
        row.GetAttributeValue<DateTime>("sprk_instructiondeadline").Should().Be(new DateTime(2026, 4, 1));
        row.GetAttributeValue<string>("sprk_engineruleref").Should().Be("EP-PAT-ANNUITY");
        row.GetAttributeValue<string>("sprk_engineruleversion").Should().Be("3");
        row.GetAttributeValue<string>("sprk_name").Should().Be("Year 4-5", "the period kind (ANNUITY) names the row");
        row.Contains("sprk_outcome").Should().BeFalse("an ordinary period is written open");
        _dataverse.Rights[Right].GetAttributeValue<DateTime>("sprk_nextrenewaldate").Should().Be(new DateTime(2026, 6, 1));

        // The claim row is the executor's own sprk_event, named for the period; it is not a Task.
        var claim = _claims.Rows.Should().ContainSingle().Subject.Value.Create;
        claim.IntentKey.Should().Be(intent.IntentId);
        claim.IsTask.Should().BeFalse();
        claim.Columns[PlanExecutor.NameColumn].Should().Be("Renewal: period 4-5 (EP-PAT-ANNUITY)");

        // 405a review K3: the run id FromIntent was given is the request's (W3 logs the period's RunId; it writes and logs no release id).
        _dataverse.Log.ValuesOf("RunId").Should().NotBeEmpty().And.OnlyContain(v => Equals(v, Run));
        _dataverse.Log.ValuesOf("RightId").Should().OnlyContain(v => Equals(v, Right));
    }

    [Fact(DisplayName = "405a must-fire: a period paid by another channel is written recorded at once, and the right's next renewal date is left alone")]
    public async Task APeriodPaidByAnotherChannel_ReachesW3()
    {
        await Executor().ExecuteAsync(Request(Plan(Intent(2, paidOtherChannel: true))), CancellationToken.None);

        _dataverse.Renewals.Should().ContainSingle().Which.Value.GetAttributeValue<OptionSetValue>("sprk_outcome").Value
            .Should().Be(100000001, "W3 records it Paid by another channel");
        _dataverse.Rights[Right].GetAttributeValue<DateTime>("sprk_nextrenewaldate").Should().Be(new DateTime(2025, 6, 1), "unchanged");
    }

    // =====================================================================================
    // Idempotent
    // =====================================================================================

    [Fact(DisplayName = "405a: a second delivery of the same run calls the handler again and writes nothing new (idempotent on the intent id and W3's key)")]
    public async Task ASecondDelivery_WritesNothingNew()
    {
        var request = Request(Plan(Intent(4)));
        await Executor().ExecuteAsync(request, CancellationToken.None);
        var applied = _dataverse.Transactions.Count;

        var again = await Executor().ExecuteAsync(request, CancellationToken.None);

        again.Intents!.Single().State.Should().Be(nameof(IntentState.Applied), "the claim is this run's: the handler ran again and W3 answered AlreadyWritten");
        _dataverse.Transactions.Should().HaveCount(applied, "no second transaction");
        _dataverse.Renewals.Should().ContainSingle();
        _claims.Rows.Should().ContainSingle();
    }

    [Fact(DisplayName = "405a: a direct second apply of the same intent is Done and writes nothing")]
    public async Task ASecondApply_IsDone_AndWritesNothing()
    {
        var context = Context(Intent(4));
        (await Handler().ApplyAsync(context, OutcomeApplyMode.Apply, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);

        (await Handler().ApplyAsync(context, OutcomeApplyMode.Apply, CancellationToken.None)).Should().Be(OutcomeApplyResult.Done);

        _dataverse.Transactions.Should().ContainSingle();
    }

    // =====================================================================================
    // W3's answers, through the real writer
    // =====================================================================================

    [Fact(DisplayName = "405a must-fire: a W3 final refusal is Refused with IP's own code; the plan goes on and nothing is written")]
    public async Task AFinalW3Refusal_IsRefused_WithIpsCode()
    {
        // W3 refuses a per-design period until the design item key resolves to an id (IpRenewalPeriod.DesignItemId).
        var refused = Intent(4, designItem: "D-1");
        var next = Intent(5) with { IntentId = "next-intent", MemberKey = "period:5b" };

        var result = await Executor().ExecuteAsync(Request(Plan(refused, next)), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed);
        var outcome = result.Intents![0];
        outcome.State.Should().Be(nameof(IntentState.Refused));
        outcome.Code.Should().Be(IpRenewalPeriodRules.DesignItemUnsupportedCode);
        _claims.Rows.Should().NotContainKey(refused.IntentId, "a refused intent's claim is released (compensated)");
        result.Intents[1].State.Should().Be(nameof(IntentState.Applied), "a refusal is recorded and the plan goes on");
    }

    [Fact(DisplayName = "405a must-fire: a right W3 finds inactive is refused with IP's code; nothing is written")]
    public async Task AnInactiveRight_IsRefusedByW3()
    {
        _dataverse.Rights[Right][IpRenewalPeriodWriter.RightStateColumn] = new OptionSetValue(1);

        var result = await Executor().ExecuteAsync(Request(Plan(Intent(4))), CancellationToken.None);

        result.Intents!.Single().Should().Match<IntentOutcome>(o => o.State == nameof(IntentState.Refused) && o.Code == IpRenewalPeriodRules.RightUnavailableCode);
        _dataverse.Transactions.Should().BeEmpty();
    }

    [Fact(DisplayName = "405a must-fire: W3 Unavailable (the right's lease is held) is a fault: the run fails and is retried, the claim is released, nothing is written")]
    public async Task W3Unavailable_FailsTheRun_ForRetry()
    {
        var grant = await _dataverse.Lease.TryAcquireAsync(IpRenewalPeriodWriter.LeaseIdOf(Right), null, TimeSpan.FromMinutes(5), CancellationToken.None);
        grant.Status.Should().Be(ScheduledJobLeaseStatus.Granted);
        var intent = Intent(4);

        var result = await Executor().ExecuteAsync(Request(Plan(intent)), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Failed, "the job retries the run");
        result.Intents!.Single().Should().Match<IntentOutcome>(o => o.State == nameof(IntentState.Failed) && o.Code == ExecutorCodes.HandlerFault);
        _claims.Rows.Should().NotContainKey(intent.IntentId, "the retry claims it again");
        _dataverse.Transactions.Should().BeEmpty();

        await Assert.ThrowsAsync<RaiseRenewalUnavailableException>(() => Handler().ApplyAsync(Context(intent), OutcomeApplyMode.Apply, CancellationToken.None));
    }

    // =====================================================================================
    // The mapping: every IpRenewalWriteOutcome member, explicitly
    // =====================================================================================

    [Theory(DisplayName = "405a: every IpRenewalWriteOutcome member maps explicitly (Written, Updated, AlreadyWritten Done; Refused with IP's code; NotDecided refused unexpected)")]
    [InlineData(nameof(IpRenewalWriteOutcome.Written), true, null)]
    [InlineData(nameof(IpRenewalWriteOutcome.Updated), true, null)]
    [InlineData(nameof(IpRenewalWriteOutcome.AlreadyWritten), true, null)]
    [InlineData(nameof(IpRenewalWriteOutcome.Refused), false, "ip_renewal.after_abandon")]
    [InlineData(nameof(IpRenewalWriteOutcome.NotDecided), false, RaiseRenewalHandler.Codes.UnexpectedOutcome)]
    public void EachOutcome_MapsExplicitly(string outcome, bool applied, string? code)
    {
        var answer = RaiseRenewalHandler.ResultOf(new IpRenewalWriteResult(Enum.Parse<IpRenewalWriteOutcome>(outcome), Guid.NewGuid(), "ip_renewal.after_abandon"));

        answer.Should().Be(new OutcomeApplyResult(applied, code));
    }

    [Fact(DisplayName = "405a: W3 Unavailable throws with IP's code, so the executor retries the run")]
    public void Unavailable_Throws_WithIpsCode()
    {
        var thrown = Assert.Throws<RaiseRenewalUnavailableException>(() =>
            RaiseRenewalHandler.ResultOf(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, Guid.NewGuid(), IpRenewalPeriodRules.BusyCode)));

        thrown.Code.Should().Be(IpRenewalPeriodRules.BusyCode);
    }

    [Fact(DisplayName = "405a: the mapping covers every member of the enum (a member IP adds is a test failure here, and CS8509 in the build)")]
    public void TheMapping_CoversEveryMember()
    {
        var mapped = new[]
        {
            IpRenewalWriteOutcome.Written, IpRenewalWriteOutcome.Updated, IpRenewalWriteOutcome.AlreadyWritten, IpRenewalWriteOutcome.Refused,
            IpRenewalWriteOutcome.Unavailable, IpRenewalWriteOutcome.NotDecided,
        };
        Enum.GetValues<IpRenewalWriteOutcome>().Should().BeEquivalentTo(mapped);

        foreach (var outcome in Enum.GetValues<IpRenewalWriteOutcome>())
        {
            var act = () => RaiseRenewalHandler.ResultOf(new IpRenewalWriteResult(outcome, Guid.Empty, "ip_renewal.x"));
            if (outcome == IpRenewalWriteOutcome.Unavailable)
                act.Should().Throw<RaiseRenewalUnavailableException>();
            else
                act.Should().NotThrow(outcome.ToString());
        }
    }

    [Fact(DisplayName = "405a: the engine's own codes fit sprk_errorcode (50)")]
    public void TheCodes_FitTheColumn() =>
        RaiseRenewalHandler.Codes.All.Should().OnlyContain(c => c.Length <= 50);

    // =====================================================================================
    // Must not fire: gates, compensation, another kind
    // =====================================================================================

    [Theory(DisplayName = "405a must-not-fire: a held gate (Draft, Confirm, Manual) never calls W3: the intent is held for a person")]
    [InlineData(ContentGate.Draft, nameof(IntentState.AwaitingConfirmation))]
    [InlineData(ContentGate.Confirm, nameof(IntentState.AwaitingConfirmation))]
    [InlineData(ContentGate.Manual, nameof(IntentState.ReviewItem))]
    public async Task AHeldGate_NeverCallsW3(ContentGate gate, string state)
    {
        var result = await Executor().ExecuteAsync(Request(Plan(Intent(4) with { Gate = gate })), CancellationToken.None);

        result.Intents!.Single().State.Should().Be(state);
        _dataverse.Transactions.Should().BeEmpty();
        _dataverse.Queries.Should().Be(0, "W3 was never reached");
    }

    [Fact(DisplayName = "405a: CompensateAsync does nothing to the W3 row (IP owns undoing its rows)")]
    public async Task Compensate_LeavesTheW3RowAlone()
    {
        var context = Context(Intent(4));
        await Handler().ApplyAsync(context, OutcomeApplyMode.Apply, CancellationToken.None);
        var before = _dataverse.Transactions.Count;

        await Handler().CompensateAsync(context, CancellationToken.None);

        _dataverse.Transactions.Should().HaveCount(before);
        _dataverse.Renewals.Should().ContainSingle();
    }

    [Fact(DisplayName = "405a: the handler is the RaiseRenewal kind, has no draft form, and refuses another kind's intent")]
    public void TheHandler_IsRaiseRenewalOnly()
    {
        var handler = Handler();
        handler.Kind.Should().Be(IntentKind.RaiseRenewal);
        handler.CanDraft.Should().BeFalse();

        var notify = new NotifyIntent
        {
            IntentId = "notify",
            MemberKey = "n",
            Gate = ContentGate.Auto,
            Trace = Trace([]),
            Template = "t",
            RecipientRole = "r",
            Channel = RuleNotifyChannel.InApp,
        };
        var act = () => handler.ClaimColumns(new OutcomeContext(Request(Plan(notify)), notify, ContentGate.Auto, new EngineRunRoute(EngineRunKind.Evaluation, Run)));
        act.Should().Throw<InvalidOperationException>();
    }

    // =====================================================================================
    // Office zone: the release calendar the period's dates rolled on (not passed to FromIntent until IP 064h)
    // =====================================================================================

    [Fact(DisplayName = "405a zone: the period's zone is the zone of the release calendar its due date rolled on, the same as its /due Task's")]
    public void TheZone_IsTheRolledCalendars_AsForTheDueTask()
    {
        var request = Request(PlanOn(["EPO 2027.1", "USPTO 2027.1"]), Zones);
        var renewal = Intent(4, rolls: ["USPTO"]);

        RaiseRenewalHandler.OfficeZoneOf(request, renewal).Should().Be(new OfficeZoneDecision("America/New_York", null));
        RaiseRenewalHandler.OfficeZoneOf(request, renewal).Should().Be(PlanExecutor.OfficeZoneOf(request, DueTaskOf(renewal)),
            "the CycleSchedule evaluator gives the renewal and its /due Task one trace");
        RaiseRenewalHandler.OfficeZoneOf(request, Intent(4, rolls: ["EPO", "EPO-MUNICH"])).ZoneId.Should().Be("Europe/Berlin", "two calendars of one zone");
    }

    [Fact(DisplayName = "405a zone: a due date no roll moved takes the plan's one zone")]
    public void AnUnrolledDueDate_TakesThePlansOneZone() =>
        RaiseRenewalHandler.OfficeZoneOf(Request(PlanOn(["USPTO 2027.1"]), Zones), Intent(4)).ZoneId.Should().Be("America/New_York");

    [Fact(DisplayName = "405a zone must-fire: no calendar, an unknown calendar, two zones or no calendars for the release give no zone and a code, never UTC")]
    public void NoTrustedCalendar_GivesNoZone()
    {
        RaiseRenewalHandler.OfficeZoneOf(Request(PlanOn(["USPTO 2027.1"]), zones: null), Intent(4, rolls: ["USPTO"]))
            .Should().Be(new OfficeZoneDecision(null, PlanExecutor.OfficeZoneCalendarsUnavailableCode));
        RaiseRenewalHandler.OfficeZoneOf(Request(PlanOn([]), Zones), Intent(4))
            .Should().Be(new OfficeZoneDecision(null, PlanExecutor.OfficeZoneNoCalendarCode));
        RaiseRenewalHandler.OfficeZoneOf(Request(PlanOn(["USPTO 2027.1"]), Zones), Intent(4, rolls: ["JPO"]))
            .Should().Be(new OfficeZoneDecision(null, PlanExecutor.OfficeZoneCalendarUnknownCode));
        RaiseRenewalHandler.OfficeZoneOf(Request(PlanOn(["EPO 2027.1", "USPTO 2027.1"]), Zones), Intent(4))
            .Should().Be(new OfficeZoneDecision(null, PlanExecutor.OfficeZoneAmbiguousCode));
        RaiseRenewalHandler.OfficeZoneOf(Request(PlanOn(["USPTO 2027.1"]), new Dictionary<string, string> { ["USPTO"] = "Mars/Olympus" }), Intent(4))
            .Should().Be(new OfficeZoneDecision(null, EngineEventColumns.OfficeZoneUnknownCode));
    }

    [Fact(DisplayName = "405a zone: the zone is not passed to W3 yet (FromIntent has no zone parameter until IP 064h): the row carries none")]
    public async Task TheZone_IsNotWrittenYet()
    {
        await Executor().ExecuteAsync(Request(PlanOn(["USPTO 2027.1"], Intent(4, rolls: ["USPTO"])), Zones), CancellationToken.None);

        var created = (Entity)((CreateRequest)_dataverse.Transactions.Single()[0]).Target;
        created.Attributes.Keys.Should().NotContain(k => k.Contains("zone", StringComparison.OrdinalIgnoreCase));
        typeof(IpRenewalPeriod).GetMethod("FromIntent", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
            .GetParameters().Should().HaveCount(4, "when IP 064h adds officeZoneId, pass OfficeZoneOf(...).ZoneId and update this test");
    }

    // =====================================================================================
    // Helpers
    // =====================================================================================

    private readonly ClaimStore _claims = new();

    private RaiseRenewalHandler Handler() => new(_dataverse.Writer(), NullLogger<RaiseRenewalHandler>.Instance);

    private PlanExecutor Executor() =>
        new(new OutcomeHandlerRegistry([Handler(), new CreateTaskHandler()]), _claims, GateSettings.None, NullLogger<PlanExecutor>.Instance);

    private static OutcomeContext Context(RaiseRenewalIntent intent) =>
        new(Request(Plan(intent)), intent, ContentGate.Auto, new EngineRunRoute(EngineRunKind.Evaluation, Run));

    private static PlanExecutionRequest Request(OutcomePlan plan, IReadOnlyDictionary<string, string>? zones = null) =>
        new(Run, Action, Right, Family, Release, "settings-1", "corr-405a", plan, OfficeZones: zones);

    private static PlanRuleReference Rule() => new() { RuleKey = "EP-PAT-ANNUITY", Version = 3, ContentHash = "sha256:" + new string('0', 64) };

    private static DerivationTrace Trace(IReadOnlyList<string> rolls) => new()
    {
        Rule = Rule(),
        EffectiveDate = new LocalDate(2026, 1, 1),
        Steps =
        [
            new TraceStep { Operator = "anchor", Value = new LocalDate(2026, 6, 1) },
            .. rolls.Select(calendar => new TraceStep
            {
                Operator = "roll",
                Value = new LocalDate(2026, 6, 1),
                Roll = new PlanRollReason { Mode = RuleRollMode.Forward, CalendarId = calendar, CalendarVersion = "2027.1", SkippedDays = [] },
            }),
        ],
        Facts = [],
        Authorities = [],
    };

    /// <summary>A period as the CycleSchedule evaluator raises it: by default year 4 of an annuity, basis grant date 2022-06-01, due 2026-06-01.</summary>
    private static RaiseRenewalIntent Intent(int period, int? through = null, string? designItem = null, bool? paidOtherChannel = null, IReadOnlyList<string>? rolls = null) => new()
    {
        IntentId = IntentId.Compute(Action.ToString("D"), Rule(), IntentKind.RaiseRenewal, $"period:{period}"),
        MemberKey = $"period:{period}",
        Gate = ContentGate.Auto,
        Trace = Trace(rolls ?? []),
        PeriodNumber = period,
        ThroughPeriodNumber = through,
        PeriodKind = ParametersCyclePeriodKind.Annuity,
        DesignItem = designItem,
        BasisDate = new LocalDate(2022, 6, 1),
        BasisDateKind = "GRANT",
        DueDate = new LocalDate(2026, 6, 1),
        GraceEnd = new LocalDate(2026, 12, 1),
        InstructionDeadline = new LocalDate(2026, 4, 1),
        NextRenewalDate = new LocalDate(2026, 6, 1),
        PaidOtherChannel = paidOtherChannel,
    };

    /// <summary>The period's /due Task as the CycleSchedule evaluator builds it: the same trace as the renewal intent.</summary>
    private static CreateTaskIntent DueTaskOf(RaiseRenewalIntent renewal) => new()
    {
        IntentId = renewal.IntentId + "/due",
        MemberKey = renewal.MemberKey + "/due",
        Gate = renewal.Gate,
        Trace = renewal.Trace,
        EventKind = PlanEventKind.Task,
        TypeCode = "PAT.ANNUITY.DUE",
        DueDate = renewal.DueDate,
    };

    private static OutcomePlan Plan(params PlanIntent[] intents) => PlanOn(["USPTO 2027.1"], intents);

    private static OutcomePlan PlanOn(IReadOnlyList<string> calendars, params PlanIntent[] intents) => new()
    {
        SchemaVersion = OutcomePlan.SupportedSchemaVersion,
        Source = new PlanSource { ActionId = Action.ToString("D"), ActionTypeCode = "ASSET.GRANT.RECORDED" },
        AsOf = new LocalDate(2026, 1, 1),
        Release = Release,
        EngineVersion = "engine-1",
        CalendarVersions = calendars,
        Intents = intents,
        Diagnostics = [],
    };

    /// <summary>
    /// The application's Dataverse as W3 and W5 see it: the right, its renewal rows and its family, as state. Every query is by id; a transaction
    /// is all or nothing; a create of an id that exists fails (a create never overwrites). Answers only what W3 and W5 ask (anything else throws).
    /// </summary>
    private sealed class W3Dataverse
    {
        private int _queries;

        public W3Dataverse()
        {
            Rights[Right] = new Entity(IpRenewalPeriodWriter.RightTable, Right)
            {
                [IpRenewalPeriodWriter.RightStateColumn] = new OptionSetValue(0),
                [IpRenewalPeriodWriter.RightFamilyColumn] = new EntityReference("sprk_ipfamily", Family),
                [IpRenewalPeriodWriter.NextRenewalDateColumn] = new DateTime(2025, 6, 1),
            };
            Entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Me);
            Entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression q, CancellationToken _) =>
                {
                    Interlocked.Increment(ref _queries);
                    return Query(q);
                });
            Entities.Setup(e => e.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
                .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) =>
                {
                    Apply(requests);
                    Transactions.Add(requests);
                    return Task.CompletedTask;
                });
        }

        public Mock<IGenericEntityService> Entities { get; } = new(MockBehavior.Strict);

        public ProcessLocalScheduledJobLease Lease { get; } = new();

        public Dictionary<Guid, Entity> Rights { get; } = [];

        public Dictionary<Guid, Entity> Renewals { get; } = [];

        public List<IReadOnlyList<OrganizationRequest>> Transactions { get; } = [];

        public int Queries => Volatile.Read(ref _queries);

        /// <summary>W3's own log, with each entry's structured values (405a review K3: the period's RunId as W3 received it).</summary>
        public StateLog<IpRenewalPeriodWriter> Log { get; } = new();

        /// <summary>W3 with its W5 standing hand-off, as IP's factory builds them (the test assembly is outside the construction pin's scan).</summary>
        public IpRenewalPeriodWriter Writer() => new(
            Entities.Object, new RecordOwnershipResolverDouble(), Lease,
            new IpRenewalDecisionWriter(Entities.Object, Lease, new NoEngineRenewalTaskConfirmation(), _ => Task.FromResult(RecordWriter),
                (_, _) => Task.CompletedTask, TimeProvider.System, NullLogger<IpRenewalDecisionWriter>.Instance),
            Log);

        private EntityCollection Query(QueryExpression q)
        {
            var condition = q.Criteria.Conditions.Single();
            var value = (Guid)condition.Values.Single();
            IEnumerable<Entity> rows = q.EntityName switch
            {
                IpRenewalPeriodWriter.RightTable when condition.AttributeName == IpRenewalPeriodWriter.RightIdColumn =>
                    Rights.TryGetValue(value, out var r) ? [r] : [],
                IpRenewalPeriodWriter.Table when condition.AttributeName == IpRenewalPeriodWriter.IdColumn =>
                    Renewals.TryGetValue(value, out var r) ? [r] : [],
                IpRenewalPeriodWriter.Table when condition.AttributeName == IpRenewalPeriodWriter.RightColumn =>
                    Renewals.Values.Where(r => r.GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.RightColumn)?.Id == value),
                "sprk_ipfamily" => [],
                _ => throw new InvalidOperationException($"Unexpected query {q.EntityName}.{condition.AttributeName}"),
            };
            return new EntityCollection(rows.Select(Copy).ToList());
        }

        private void Apply(IReadOnlyList<OrganizationRequest> requests)
        {
            var renewals = Renewals.ToDictionary(kv => kv.Key, kv => Copy(kv.Value));
            var rights = Rights.ToDictionary(kv => kv.Key, kv => Copy(kv.Value));
            foreach (var request in requests)
            {
                switch (request)
                {
                    case CreateRequest { Target: var row } when row.LogicalName == IpRenewalPeriodWriter.Table:
                        if (renewals.ContainsKey(row.Id))
                            throw new InvalidOperationException("Duplicate key: a record with that id already exists.");
                        var created = Copy(row);
                        created["createdby"] = new EntityReference("systemuser", Me);
                        created["modifiedby"] = new EntityReference("systemuser", Me);
                        created.RowVersion = "1";
                        renewals[row.Id] = created;
                        break;
                    case UpdateRequest { Target: var row }:
                        var table = row.LogicalName == IpRenewalPeriodWriter.Table ? renewals : rights;
                        var stored = table[row.Id];
                        foreach (var (k, v) in row.Attributes)
                            stored[k] = v;
                        stored["modifiedby"] = new EntityReference("systemuser", Me);
                        break;
                    default:
                        throw new InvalidOperationException($"Unexpected request {request.GetType().Name}.");
                }
            }

            Renewals.Clear();
            foreach (var kv in renewals)
                Renewals[kv.Key] = kv.Value;
            Rights.Clear();
            foreach (var kv in rights)
                Rights[kv.Key] = kv.Value;
        }

        private static Entity Copy(Entity source)
        {
            var copy = new Entity(source.LogicalName, source.Id) { RowVersion = source.RowVersion };
            foreach (var (k, v) in source.Attributes)
                copy[k] = v;
            return copy;
        }
    }

    /// <summary>Captures each entry's structured values (the message template's named holes), never the formatted text.</summary>
    private sealed class StateLog<T> : Microsoft.Extensions.Logging.ILogger<T>
    {
        private readonly ConcurrentQueue<IReadOnlyList<KeyValuePair<string, object?>>> _entries = new();

        public IEnumerable<object?> ValuesOf(string name) =>
            _entries.SelectMany(e => e).Where(kv => kv.Key == name).Select(kv => kv.Value);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (state is IReadOnlyList<KeyValuePair<string, object?>> values)
                _entries.Enqueue(values.ToList());
        }
    }

    /// <summary>The <c>sprk_event_intentkey</c> alternate key, in memory; the real claim body is built, so a column the creator refuses throws here.</summary>
    private sealed class ClaimStore : IEngineEventCreator
    {
        public ConcurrentDictionary<string, (Guid Id, Guid Run, EngineEventCreate Create)> Rows { get; } = new();

        public Task<EngineEventCreateResult> CreateAsync(EngineRunRoute route, EngineEventCreate create, string? correlationId, CancellationToken ct)
        {
            _ = EngineEventCreator.BodyOf(route, create);
            var id = Guid.NewGuid();
            return Task.FromResult(Rows.TryAdd(create.IntentKey, (id, route.RunId, create))
                ? new EngineEventCreateResult(EngineEventCreateOutcome.Created, id)
                : new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, Rows[create.IntentKey].Id));
        }

        public Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct) =>
            Task.FromResult(Rows.TryGetValue(intentKey, out var row) ? new EngineClaimHolder(row.Id, row.Run.ToString("D"), null) : null);

        public Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct) =>
            Task.FromResult(Rows.TryGetValue(intentKey, out var row) && row.Id == eventId && Rows.TryRemove(intentKey, out _));
    }
}
