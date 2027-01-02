using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Deletion;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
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
    private readonly MistakeRecords _mistakes;

    public RaiseRenewalHandlerTests() => _mistakes = new MistakeRecords(() => _dataverse.Renewals.Values);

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
        row.Id.Should().Be(IpRenewalRowId.RowIdOf(Right, null, 4), "the row id is W3's, per (right, design item, period)");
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
        // Task 405c: with W3's own answer about the period's standing, on the write and on the AlreadyWritten re-send.
        var done = OutcomeApplyResult.Done with { PeriodStanding = IpRenewalPeriodStanding.Open };
        (await RaiseAsync(context)).Should().Be(done);

        (await RaiseAsync(context)).Should().Be(done);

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

        await Assert.ThrowsAsync<RaiseRenewalUnavailableException>(() => RaiseAsync(Context(intent)));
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
        var answer = RaiseRenewalHandler.ResultOf(new IpRenewalWriteResult(Enum.Parse<IpRenewalWriteOutcome>(outcome), Guid.NewGuid(), "ip_renewal.after_abandon", IpRenewalPeriodStanding.Settled), finalDelivery: false);

        // Task 405c: an applied answer carries W3's standing; a refusal carries none.
        answer.Should().Be(new OutcomeApplyResult(applied, code) { PeriodStanding = applied ? IpRenewalPeriodStanding.Settled : null });
    }

    [Fact(DisplayName = "405c must-fire: every standing W3 answers reaches the executor unchanged; 405ap: and so does the moment of a standing decision, for a row that was written, updated or already written")]
    public void EveryStanding_PassesThrough()
    {
        foreach (var standing in Enum.GetValues<IpRenewalPeriodStanding>())
        {
            DateTime? decidedOn = standing == IpRenewalPeriodStanding.StandingAbandoned ? new DateTime(2026, 5, 3, 8, 0, 0, DateTimeKind.Utc) : null;
            foreach (var outcome in new[] { IpRenewalWriteOutcome.Written, IpRenewalWriteOutcome.Updated, IpRenewalWriteOutcome.AlreadyWritten })
            {
                RaiseRenewalHandler.ResultOf(new IpRenewalWriteResult(outcome, Guid.NewGuid(), "ip_renewal.x", standing, decidedOn), finalDelivery: false)
                    .Should().Be(OutcomeApplyResult.Done with { PeriodStanding = standing, DecidedOn = decidedOn });
            }
        }
    }

    [Fact(DisplayName = "405a: W3 Unavailable throws with IP's code, so the executor retries the run")]
    public void Unavailable_Throws_WithIpsCode()
    {
        var thrown = Assert.Throws<RaiseRenewalUnavailableException>(() =>
            RaiseRenewalHandler.ResultOf(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, Guid.NewGuid(), IpRenewalPeriodRules.BusyCode, IpRenewalPeriodStanding.Open), finalDelivery: false));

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
            var act = () => RaiseRenewalHandler.ResultOf(new IpRenewalWriteResult(outcome, Guid.Empty, "ip_renewal.x", IpRenewalPeriodStanding.Open), finalDelivery: false);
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
        _dataverse.W3Calls.Should().Be(0, "W3 was never reached");
    }

    [Fact(DisplayName = "405a: CompensateAsync does nothing to the W3 row (IP owns undoing its rows)")]
    public async Task Compensate_LeavesTheW3RowAlone()
    {
        var context = Context(Intent(4));
        await RaiseAsync(context);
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
    // Office zone: the release calendar the period's dates rolled on, passed to FromIntent (IP 064h)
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
        RaiseRenewalHandler.OfficeZoneOf(Request(PlanOn(["USPTO 2027.1"]), calendarsRead: false), Intent(4, rolls: ["USPTO"]))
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

    [Fact(DisplayName = "405a zone must-fire (IP 064h): the zone W3 stores on the period is the zone the executor stamps on the period's /due Task, from the release calendar its dates rolled on")]
    public async Task TheZoneReachingW3_IsTheDueTasksZone()
    {
        // Two release calendars of two zones: only the roll on the period's own trace names one, so a fallback could not pass this.
        var period = Intent(4, rolls: ["USPTO"]);
        var due = DueTaskOf(period);

        var result = await Executor().ExecuteAsync(Request(PlanOn(["EPO 2027.1", "USPTO 2027.1"], period, due), Zones), CancellationToken.None);

        result.Intents!.Should().OnlyContain(o => o.State == nameof(IntentState.Applied));
        var row = _dataverse.Renewals.Should().ContainSingle().Subject.Value;
        row.GetAttributeValue<string>(IpRenewalPeriodWriter.OfficeZoneColumn).Should().Be("America/New_York");
        _claims.Rows[due.IntentId].Create.Stamp.OfficeTimeZone.Should().Be(row.GetAttributeValue<string>(IpRenewalPeriodWriter.OfficeZoneColumn),
            "the period and its /due Task get one zone, from one resolver");
    }

    [Theory(DisplayName = "405a zone must-not-fire (IP 064h): a release zone that fails EngineEventColumns.ZoneIdProblem, a calendar the release does not have, or a plan with no calendar reaches W3 as null; the period is still written and its /due Task has no zone either")]
    [InlineData("Mars/Olympus", EngineEventColumns.OfficeZoneUnknownCode)]
    [InlineData(null, PlanExecutor.OfficeZoneCalendarUnknownCode)]
    [InlineData(null, PlanExecutor.OfficeZoneNoCalendarCode)]
    public async Task ABadOrMissingZone_ReachesW3AsNull_AndThePeriodIsWritten(string? releaseZone, string code)
    {
        var zones = releaseZone is null ? new Dictionary<string, string>(StringComparer.Ordinal) : new(StringComparer.Ordinal) { ["USPTO"] = releaseZone };
        var none = code == PlanExecutor.OfficeZoneNoCalendarCode;
        var period = none ? Intent(4) : Intent(4, rolls: ["USPTO"]);
        var due = DueTaskOf(period);
        var request = Request(PlanOn(none ? [] : ["USPTO 2027.1"], period, due), zones);
        RaiseRenewalHandler.OfficeZoneOf(request, period).Code.Should().Be(code, "the test's premise");

        var result = await Executor().ExecuteAsync(request, CancellationToken.None);

        result.Intents!.Should().OnlyContain(o => o.State == nameof(IntentState.Applied), "no zone is not a refusal");
        var row = _dataverse.Renewals.Should().ContainSingle().Subject.Value;
        row.Contains(IpRenewalPeriodWriter.OfficeZoneColumn).Should().BeTrue("W3 writes the column, as null");
        row.GetAttributeValue<string>(IpRenewalPeriodWriter.OfficeZoneColumn).Should().BeNull();
        _claims.Rows[due.IntentId].Create.Stamp.OfficeTimeZone.Should().BeNull();

        // IP's own check agrees if a bad zone ever reached FromIntent directly (the same EngineEventColumns.ZoneIdProblem).
        IpRenewalPeriod.FromIntent(period, Right, Release, Run, officeZoneId: releaseZone).OfficeZoneId.Should().BeNull();
    }

    [Fact(DisplayName = "405n zone must-fire: the calendars of the plan's release cannot be read: W3 is not called and a stored zone stays; the run is retried, and the retry that reads them writes the period once")]
    public async Task CalendarsThatCannotBeRead_AreRetried_AndAStoredZoneStays()
    {
        var period = Intent(4, rolls: ["USPTO"]);
        var due = DueTaskOf(period);
        var plan = PlanOn(["USPTO 2027.1"], period, due);
        await Executor().ExecuteAsync(Request(PlanOn(["USPTO 2027.1"], period), Zones), CancellationToken.None);
        var stored = _dataverse.Renewals.Should().ContainSingle().Subject.Value;
        var transactions = _dataverse.W3Calls;

        var first = await Executor().ExecuteAsync(Request(plan, calendarsRead: false), CancellationToken.None);

        first.State.Should().Be(PlanExecutionState.Failed);
        first.Intents![1].State.Should().Be(nameof(IntentState.NotReached), "the period's Tasks wait with it");
        _dataverse.W3Calls.Should().Be(transactions);
        stored.GetAttributeValue<string>(IpRenewalPeriodWriter.OfficeZoneColumn).Should().Be("America/New_York");
        (await Assert.ThrowsAsync<RaiseRenewalUnavailableException>(() => RenewalGuards.RaiseAsync(
                Handler(), Context(period) with { Request = Request(plan, calendarsRead: false) }, _dataverse.Entities.Object)))
            .Code.Should().Be(PlanExecutor.OfficeZoneCalendarsUnavailableCode);

        var retry = await Executor().ExecuteAsync(Request(plan, Zones), CancellationToken.None);

        retry.State.Should().Be(PlanExecutionState.Executed);
        _dataverse.Renewals.Should().ContainSingle();
        _claims.Rows[due.IntentId].Create.Stamp.OfficeTimeZone.Should().Be("America/New_York");
    }

    [Fact(DisplayName = "405n zone must-fire: on the FINAL delivery calendars that cannot be read leave the period and its Tasks owed: W3 is not called, the rest of the plan runs, and the run ends Failed with office_zone.calendars_unavailable")]
    public async Task CalendarsThatCannotBeRead_OnTheFinalDelivery_AreStillOwed()
    {
        var period = Intent(4, rolls: ["USPTO"]);
        var due = DueTaskOf(period);
        var other = TaskOf(period, "due", OtherRule);

        var result = await Executor().ExecuteAsync(Request(PlanOn(["USPTO 2027.1"], period, due, other), calendarsRead: false, finalDelivery: true), CancellationToken.None);

        (result.State, result.Code).Should().Be((PlanExecutionState.Failed, PlanExecutor.OfficeZoneCalendarsUnavailableCode));
        result.Intents!.Select(i => (i.State, i.Code)).Should().Equal(
            (nameof(IntentState.Failed), PlanExecutor.OfficeZoneCalendarsUnavailableCode),
            (nameof(IntentState.NotReached), PlanExecutor.OfficeZoneCalendarsUnavailableCode),
            (nameof(IntentState.Applied), null));
        _dataverse.W3Calls.Should().Be(0);
        _dataverse.Renewals.Should().BeEmpty();
    }

    // =====================================================================================
    // uac-r2 pass 2 F1/F2/F3: a refused period takes its Tasks; the final delivery records IP's code; standing_pending resumes
    // =====================================================================================

    [Theory(DisplayName = "405a F1 must-fire: a period IP refuses for good takes its /instruction, /due and /grace Tasks with it (same code, never claimed); another period's and another rule's intents still run")]
    [InlineData("ip_renewal.after_abandon")]
    [InlineData(IpRenewalPeriodRules.ScopeOffCode)]
    [InlineData(IpRenewalPeriodRules.ScopeUnknownCode)]
    [InlineData(IpRenewalPeriodRules.RightClosedCode)]
    public async Task ARefusedPeriod_RefusesItsOwnTasks_Only(string code)
    {
        var refused = Intent(4);
        var other = Intent(5);
        var intents = new PlanIntent[]
        {
            refused, TaskOf(refused, "instruction"), TaskOf(refused, "due"), TaskOf(refused, "grace"),
            other, TaskOf(other, "due"),
            TaskOf(refused, "due", OtherRule),
        };

        var result = await Executor(new RefusingRenewal(refused.IntentId, code)).ExecuteAsync(Request(Plan(intents)), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed, "a refusal is recorded and the plan goes on");
        var byId = result.Intents!.ToDictionary(o => o.IntentId);
        foreach (var refusedOne in intents.Take(4))
        {
            byId[refusedOne.IntentId].State.Should().Be(nameof(IntentState.Refused), refusedOne.MemberKey);
            byId[refusedOne.IntentId].Code.Should().Be(code);
        }

        foreach (var task in intents.Skip(1).Take(3))
            _claims.Rows.Should().NotContainKey(task.IntentId, "a refused period's Task is never created");
        foreach (var running in intents.Skip(4))
            byId[running.IntentId].State.Should().Be(nameof(IntentState.Applied), running.MemberKey + " (" + running.Rule.RuleKey + ")");
    }

    [Fact(DisplayName = "405a F1 must-fire (real W3): a W3 final refusal takes the period's Tasks with IP's code")]
    public async Task ARealW3Refusal_RefusesThePeriodsTasks()
    {
        var refused = Intent(4, designItem: "D-1");
        var due = TaskOf(refused, "due");

        var result = await Executor().ExecuteAsync(Request(Plan(refused, due)), CancellationToken.None);

        result.Intents!.Should().OnlyContain(o => o.State == nameof(IntentState.Refused) && o.Code == IpRenewalPeriodRules.DesignItemUnsupportedCode);
        _claims.Rows.Should().BeEmpty();
    }

    [Fact(DisplayName = "405a F1 must-fire (real W3, IP 064h): a right whose lifecycle is Closed is refused by W3 for good with ip_renewal.right_closed; the period's Tasks go with it, another rule's intent runs, nothing is written")]
    public async Task AClosedRight_IsRefusedByTheRealW3_AndTakesThePeriodsTasks()
    {
        _dataverse.Rights[Right][IpStatusRules.LifecycleColumn] = new OptionSetValue((int)IpStatusRules.ClosedLifecycle);
        var period = Intent(4);
        var intents = new PlanIntent[] { period, TaskOf(period, "instruction"), TaskOf(period, "due"), TaskOf(period, "grace"), TaskOf(period, "due", OtherRule) };

        var result = await Executor().ExecuteAsync(Request(Plan(intents)), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed, "a final refusal is recorded and the plan goes on");
        result.Intents!.Take(4).Should().OnlyContain(o => o.State == nameof(IntentState.Refused) && o.Code == IpRenewalPeriodRules.RightClosedCode);
        result.Intents![4].State.Should().Be(nameof(IntentState.Applied));
        _claims.Rows.Should().ContainSingle().Which.Key.Should().Be(intents[4].IntentId);
        _dataverse.Transactions.Should().BeEmpty();
        IpRenewalPeriodRules.RightClosedCode.Should().Be("ip_renewal.right_closed");
        RaiseRenewalHandler.ResultOf(new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, Guid.Empty, IpRenewalPeriodRules.RightClosedCode, IpRenewalPeriodStanding.Open), finalDelivery: false)
            .Should().Be(OutcomeApplyResult.Refused(IpRenewalPeriodRules.RightClosedCode), "final, never retried");
    }

    [Fact(DisplayName = "405a F1 must-fire (real W3, IP 064h): provider scope Off is refused by W3 with IP's own scope_off code; the period's Tasks go with it")]
    public async Task ScopeOff_IsRefusedByTheRealW3_AndTakesThePeriodsTasks()
    {
        _dataverse.Rights[Right][IpRenewalDecisionWriter.ScopeColumn] = new OptionSetValue((int)IpFactCodes.RenewalScopeOff);
        var period = Intent(4);

        var result = await Executor().ExecuteAsync(Request(Plan(period, TaskOf(period, "due"))), CancellationToken.None);

        result.Intents!.Should().HaveCount(2).And.OnlyContain(o => o.State == nameof(IntentState.Refused) && o.Code == IpRenewalPeriodRules.ScopeOffCode);
        IpRenewalPeriodRules.ScopeOffCode.Should().Be("ip_renewal.scope_off");
        _claims.Rows.Should().BeEmpty();
        _dataverse.Transactions.Should().BeEmpty();
    }

    [Fact(DisplayName = "405a F1 control (mutant M6): the cascade matches the period's own '/' members only: refusing period 1 never takes period 10's Task")]
    public async Task ARefusedPeriod_NeverTakesAPeriodWhoseKeyMerelyStartsWithIts()
    {
        var refused = Intent(1);
        var tenth = Intent(10);
        var tenthDue = TaskOf(tenth, "due");

        var result = await Executor(new RefusingRenewal(refused.IntentId, IpRenewalPeriodRules.RightClosedCode))
            .ExecuteAsync(Request(Plan(refused, tenth, tenthDue)), CancellationToken.None);

        var byId = result.Intents!.ToDictionary(o => o.IntentId);
        byId[refused.IntentId].State.Should().Be(nameof(IntentState.Refused));
        byId[tenthDue.IntentId].State.Should().Be(nameof(IntentState.Applied), "'period:10/due' does not start with 'period:1/'");
    }

    [Fact(DisplayName = "405a F1 must-not-fire: a period W3 writes keeps its Tasks")]
    public async Task AWrittenPeriod_KeepsItsTasks()
    {
        var period = Intent(4);

        var result = await Executor().ExecuteAsync(Request(Plan(period, TaskOf(period, "due"))), CancellationToken.None);

        result.Intents!.Should().OnlyContain(o => o.State == nameof(IntentState.Applied));
        _claims.Rows.Should().HaveCount(2);
    }

    [Fact(DisplayName = "405c must-fire (uac-r2 2026-12-22): on the FINAL delivery a persistent W3 Unavailable leaves the period and its Tasks owed, the rest of the plan runs, and the execution then fails with IP's code")]
    public async Task APersistentUnavailable_OnTheFinalDelivery_RunsTheRest_ThenFailsWithIpsCode()
    {
        var grant = await _dataverse.Lease.TryAcquireAsync(IpRenewalPeriodWriter.LeaseIdOf(Right), null, TimeSpan.FromMinutes(5), CancellationToken.None);
        grant.Status.Should().Be(ScheduledJobLeaseStatus.Granted);
        var period = Intent(4);
        var due = TaskOf(period, "due");
        var otherRule = TaskOf(period, "due", OtherRule);

        var result = await Executor().ExecuteAsync(Request(Plan(period, due, otherRule), finalDelivery: true), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Failed, "the period is still owed, so the run is never complete");
        result.Code.Should().Be(IpRenewalPeriodRules.BusyCode);
        result.Intents![0].Should().Match<IntentOutcome>(o => o.State == nameof(IntentState.Failed) && o.Code == IpRenewalPeriodRules.BusyCode && o.EventId == null);
        result.Intents[1].Should().Match<IntentOutcome>(o => o.State == nameof(IntentState.NotReached) && o.Code == IpRenewalPeriodRules.BusyCode);
        result.Intents[2].State.Should().Be(nameof(IntentState.Applied));
        _claims.Rows.Should().ContainSingle().Which.Key.Should().Be(otherRule.IntentId);
        _dataverse.Transactions.Should().BeEmpty();

        RaiseRenewalHandler.ResultOf(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, Guid.Empty, IpRenewalPeriodRules.BusyCode, IpRenewalPeriodStanding.Open), finalDelivery: true)
            .Should().Be(OutcomeApplyResult.StillOwed(IpRenewalPeriodRules.BusyCode)).And.NotBe(OutcomeApplyResult.Refused(IpRenewalPeriodRules.BusyCode));
    }

    [Fact(DisplayName = "405c must-not-fire: a real refusal on the final delivery is a refusal as before, and the execution completes")]
    public async Task ARealRefusal_OnTheFinalDelivery_StillCompletes()
    {
        _dataverse.Rights[Right][IpRenewalDecisionWriter.ScopeColumn] = new OptionSetValue((int)IpFactCodes.RenewalScopeOff);
        var period = Intent(4);

        var result = await Executor().ExecuteAsync(Request(Plan(period, TaskOf(period, "due"), TaskOf(period, "other", OtherRule)), finalDelivery: true), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Code.Should().BeNull();
        result.Intents!.Select(o => (o.State, o.Code)).Should().Equal(
            (nameof(IntentState.Refused), IpRenewalPeriodRules.ScopeOffCode), (nameof(IntentState.Refused), IpRenewalPeriodRules.ScopeOffCode), (nameof(IntentState.Applied), null));
    }

    [Fact(DisplayName = "405c: a claim this run already held stays when the period is still owed on the final delivery; the rest runs and the execution fails with IP's code")]
    public async Task AStillOwedPeriod_WhoseClaimStays_StillFailsWithIpsCode()
    {
        (await _dataverse.Lease.TryAcquireAsync(IpRenewalPeriodWriter.LeaseIdOf(Right), null, TimeSpan.FromMinutes(5), CancellationToken.None))
            .Status.Should().Be(ScheduledJobLeaseStatus.Granted);
        var period = Intent(4);
        var otherRule = TaskOf(period, "due", OtherRule);
        var held = Guid.NewGuid();
        _claims.Rows[period.IntentId] = (held, Run, null!);

        var result = await Executor().ExecuteAsync(Request(Plan(period, TaskOf(period, "due"), otherRule), finalDelivery: true), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Failed);
        result.Code.Should().Be(IpRenewalPeriodRules.BusyCode);
        result.Intents!.Select(o => o.State).Should().Equal(nameof(IntentState.Failed), nameof(IntentState.NotReached), nameof(IntentState.Applied));
        result.Intents![0].EventId.Should().Be(held);
        _claims.Rows.Keys.Should().BeEquivalentTo([period.IntentId, otherRule.IntentId], "a claim an earlier delivery took is never released");
    }

    [Fact(DisplayName = "405c: every code W3 answers with fits the run's error code column (50): a still-owed period writes it there")]
    public void EveryW3Code_FitsTheRunsErrorCode()
    {
        var codes = typeof(IpRenewalPeriodRules).GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)
            .Where(f => f.IsLiteral && f.Name.EndsWith("Code", StringComparison.Ordinal)).Select(f => (string)f.GetRawConstantValue()!).ToList();

        codes.Should().Contain([IpRenewalPeriodRules.UnavailableCode, IpRenewalPeriodRules.StandingPendingCode, IpRenewalPeriodRules.BusyCode])
            .And.OnlyContain(c => c.Length <= 50);
    }

    [Fact(DisplayName = "405a F3 (IP 064 notes): W5 standing_pending once: delivery 1 fails with the claim released and the row present; delivery 2 applies, finishes the standing record, and writes no second row or claim")]
    public async Task StandingPending_IsRetried_AndTheReSendFinishesIt()
    {
        _dataverse.Rights[Right][IpRenewalDecisionWriter.InstructionColumn] = new OptionSetValue(659490002); // do not renew
        var failOnce = true;
        _dataverse.BeforeApply = requests =>
        {
            if (failOnce && requests.Any(r => r is UpdateRequest { Target: { LogicalName: IpRenewalPeriodWriter.Table } t } && t.Contains(IpRenewalDecisionRules.DecisionColumn)))
            {
                failOnce = false;
                throw new TimeoutException("the process went away after the standing record");
            }
        };
        var period = Intent(4);
        var request = Request(Plan(period));

        var first = await Executor().ExecuteAsync(request, CancellationToken.None);

        first.State.Should().Be(PlanExecutionState.Failed, "W3 answered Unavailable standing_pending: the run is retried");
        first.Intents!.Single().Should().Match<IntentOutcome>(o => o.State == nameof(IntentState.Failed) && o.Code == ExecutorCodes.HandlerFault);
        _claims.Rows.Should().BeEmpty("the claim is released for the retry");
        _dataverse.Renewals.Should().ContainSingle("W3's own row committed before the hand-off");
        _dataverse.Renewals.Single().Value.Contains(IpRenewalDecisionRules.DecisionColumn).Should().BeFalse();

        var second = await Executor().ExecuteAsync(request, CancellationToken.None);

        second.State.Should().Be(PlanExecutionState.Executed);
        second.Intents!.Single().State.Should().Be(nameof(IntentState.Applied));
        _dataverse.Renewals.Should().ContainSingle("no second row");
        _dataverse.Renewals.Single().Value.Contains(IpRenewalDecisionRules.DecisionColumn).Should().BeTrue("the re-send's hand-off finished the standing decision");
        _dataverse.Standing.Creates.Should().Be(1, "the resume found the standing record at its keyed id");
        _claims.Rows.Should().ContainSingle("one claim");
    }

    // =====================================================================================
    // The period's row state: read just before every delivery's write (W3 writes only while the row is still in it)
    // =====================================================================================

    /// <summary>Another writer commits to the period's row inside every W3 call: after the handler's state read, before W3 reads the row.</summary>
    private void TheRowMovesInsideEveryW3Call(Guid rowId)
    {
        var version = 10;
        _dataverse.BeforeRead = q =>
        {
            if (q.EntityName == IpRenewalPeriodWriter.RightTable)
                _dataverse.Renewals[rowId] = new Entity(IpRenewalPeriodWriter.Table, rowId) { RowVersion = (++version).ToString(System.Globalization.CultureInfo.InvariantCulture) };
        };
    }

    [Fact(DisplayName = "Row state must-fire: a row that changed on an earlier delivery is retried, and the retry reads the state again and applies")]
    public async Task AChangedRow_OnAnEarlierDelivery_IsRetried()
    {
        var intent = Intent(4);
        TheRowMovesInsideEveryW3Call(IpRenewalRowId.RowIdOf(Right, null, 4));

        var first = await Executor().ExecuteAsync(Request(Plan(intent)), CancellationToken.None);

        first.State.Should().Be(PlanExecutionState.Failed, "the job retries the run");
        first.Intents!.Single().Should().Match<IntentOutcome>(o => o.State == nameof(IntentState.Failed) && o.Code == ExecutorCodes.HandlerFault);
        _claims.Rows.Should().BeEmpty("the retry claims it again");
        (await Assert.ThrowsAsync<RaiseRenewalUnavailableException>(() => RaiseAsync(Context(intent))))
            .Code.Should().Be(IpRenewalPeriodRules.ChangedCode);
        _dataverse.Transactions.Should().BeEmpty();

        _dataverse.BeforeRead = null;
        _dataverse.Renewals.Clear();
        var second = await Executor().ExecuteAsync(Request(Plan(intent)), CancellationToken.None);

        second.State.Should().Be(PlanExecutionState.Executed);
        _dataverse.Renewals.Should().ContainSingle();
    }

    [Fact(DisplayName = "Row state must-fire: a row that changed on the FINAL delivery leaves the period and its Tasks owed, the rest of the plan runs, and the run ends Failed with ip_renewal.changed")]
    public async Task AChangedRow_OnTheFinalDelivery_FailsTheRunWithItsCode()
    {
        TheRowMovesInsideEveryW3Call(IpRenewalRowId.RowIdOf(Right, null, 4));

        await AssertOwedOnTheFinalDelivery("ip_renewal.changed");
    }

    [Fact(DisplayName = "Row state: a create that commits but loses its answer on the FINAL delivery fails the run with ip_renewal.changed and its Tasks wait; the same run taken up again finds the period written and adds only its Tasks")]
    public async Task ACommittedCreate_WhoseAnswerIsLost_OnTheFinalDelivery_IsFinishedByTheNextRun()
    {
        _dataverse.AfterCommit = () => throw new TimeoutException("the answer was lost");
        var period = Intent(4);
        var request = Request(Plan(period, TaskOf(period, "due"), TaskOf(period, "other", OtherRule)), finalDelivery: true);

        var last = await Executor().ExecuteAsync(request, CancellationToken.None);

        last.State.Should().Be(PlanExecutionState.Failed);
        last.Code.Should().Be("ip_renewal.changed");
        last.Intents!.Select(o => (o.State, o.Code)).Should().Equal(
            (nameof(IntentState.Failed), "ip_renewal.changed"), (nameof(IntentState.NotReached), "ip_renewal.changed"), (nameof(IntentState.Applied), null));
        var row = _dataverse.Renewals.Should().ContainSingle("the create committed").Subject;
        row.Key.Should().Be(IpRenewalRowId.RowIdOf(Right, null, 4));
        _dataverse.Rights[Right].GetAttributeValue<DateTime>("sprk_nextrenewaldate").Should().NotBe(new DateTime(2025, 6, 1), "the right's date is in the same transaction");

        _dataverse.AfterCommit = null;
        var again = await Executor().ExecuteAsync(request, CancellationToken.None);

        again.State.Should().Be(PlanExecutionState.Executed);
        again.Code.Should().BeNull();
        again.Intents!.Should().OnlyContain(o => o.State == nameof(IntentState.Applied) || o.State == nameof(IntentState.AlreadyApplied));
        _dataverse.Renewals.Should().ContainSingle("no second row");
        _dataverse.Transactions.Should().ContainSingle("the period is AlreadyWritten");
    }

    private async Task AssertOwedOnTheFinalDelivery(string code)
    {
        var period = Intent(4);

        var result = await Executor().ExecuteAsync(
            Request(Plan(period, TaskOf(period, "due"), TaskOf(period, "other", OtherRule)), finalDelivery: true), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Failed);
        result.Code.Should().Be(code);
        result.Intents!.Select(o => (o.State, o.Code)).Should().Equal(
            (nameof(IntentState.Failed), code), (nameof(IntentState.NotReached), code), (nameof(IntentState.Applied), null));
        _dataverse.Transactions.Should().BeEmpty();
    }

    /// <summary>A read that times out can surface as a cancellation nobody asked for: a failure like any other.</summary>
    private static Exception StateReadFault(bool asCancellation) =>
        asCancellation ? new TaskCanceledException("dataverse") : new TimeoutException("dataverse");

    [Theory(DisplayName = "Row state must-fire: a state read that fails is retried before the final delivery, with W3 never called")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFailedStateRead_OnAnEarlierDelivery_IsRetried(bool asCancellation)
    {
        var intent = Intent(4);
        _dataverse.BeforeRead = _ => throw StateReadFault(asCancellation);

        var result = await Executor().ExecuteAsync(Request(Plan(intent)), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Failed);
        result.Intents!.Single().Should().Match<IntentOutcome>(o => o.State == nameof(IntentState.Failed) && o.Code == ExecutorCodes.RenewalInputsUnavailable);
        _claims.Rows.Should().BeEmpty();
        _dataverse.Queries.Should().Be(1, "the state read only");
    }

    [Theory(DisplayName = "Row state must-fire: a state read that fails on the FINAL delivery is still owed like any W3 Unavailable: the rest of the plan runs, and the run ends Failed with the guard's code")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFailedStateRead_OnTheFinalDelivery_RunsTheRest_ThenFails(bool asCancellation)
    {
        _dataverse.BeforeRead = _ => throw StateReadFault(asCancellation);

        await AssertOwedOnTheFinalDelivery(ExecutorCodes.RenewalInputsUnavailable);
        _dataverse.Queries.Should().Be(1, "the state read only");
    }

    [Fact(DisplayName = "Row state must-not-fire: a cancelled state read is rethrown, on the final delivery too")]
    public async Task ACancelledStateRead_IsRethrown()
    {
        using var source = new CancellationTokenSource();
        _dataverse.BeforeRead = _ =>
        {
            source.Cancel();
            source.Token.ThrowIfCancellationRequested();
        };
        var context = Context(Intent(4));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RaiseAsync(
            context with { Request = context.Request with { FinalDelivery = true } }, ct: source.Token));
    }

    [Fact(DisplayName = "Row state must-fire: every delivery reads the state itself, before W3's own reads, so a row that moved between two deliveries is not a change")]
    public async Task EveryDelivery_ReadsTheStateBeforeItsWrite()
    {
        var reads = new List<bool>(); // whether each read is the state read: the row's version and nothing else
        _dataverse.BeforeRead = q => reads.Add(q.EntityName == IpRenewalPeriodWriter.Table && q.ColumnSet.Columns.SequenceEqual([IpRenewalPeriodWriter.VersionColumn]));
        var handler = Handler();
        var context = Context(Intent(4));

        foreach (var version in new[] { "7", "8", "9" })
        {
            reads.Clear();

            (await RenewalGuards.RaiseAsync(handler, context, _dataverse.Entities.Object)).Applied.Should().BeTrue();

            reads[0].Should().BeTrue("the state is read first");
            reads.Count(r => r).Should().Be(1, "once per delivery");
            _dataverse.Renewals.Single().Value.RowVersion = version; // another writer, after this delivery
        }

        _dataverse.Transactions.Should().ContainSingle("the later deliveries are AlreadyWritten");
    }

    // =====================================================================================
    // uac-r2 pass 1: claim holders are verified like run rows
    // =====================================================================================

    [Fact(DisplayName = "405a must-fire: a claim holder that is not verified like a run row is refused with its code, logged and counted, never applied or counted as applied; its period's Tasks go with it")]
    public async Task AnUnverifiedClaimHolder_IsRefused()
    {
        var period = Intent(4);
        var due = TaskOf(period, "due");
        _claims.Rows[period.IntentId] = (Guid.NewGuid(), Run, null!);
        _claims.Unverified.Add(period.IntentId);

        var result = await Executor().ExecuteAsync(Request(Plan(period, due)), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents![0].Should().Match<IntentOutcome>(o => o.State == nameof(IntentState.Refused) && o.Code == ExecutorCodes.ClaimHolderUnverified);
        result.Intents[1].Should().Match<IntentOutcome>(o => o.State == nameof(IntentState.Refused) && o.Code == ExecutorCodes.ClaimHolderUnverified);
        _dataverse.W3Calls.Should().Be(0, "the handler, and so W3, was never called");
        _executorLog.Events.Should().ContainSingle(e => e.Id == RulesExecutionEvents.ClaimHolderUnverified.Id);
        ExecutorCodes.ClaimHolderUnverified.Length.Should().BeLessThanOrEqualTo(50);
    }

    [Fact(DisplayName = "405a must-not-fire: a genuine engine holder of this run is applied again as before")]
    public async Task AGenuineClaimHolder_OfThisRun_IsAppliedAgain()
    {
        var period = Intent(4);
        _claims.Rows[period.IntentId] = (Guid.NewGuid(), Run, null!);

        var result = await Executor().ExecuteAsync(Request(Plan(period)), CancellationToken.None);

        result.Intents!.Single().State.Should().Be(nameof(IntentState.Applied));
        _dataverse.Renewals.Should().ContainSingle();
        _executorLog.Events.Should().NotContain(e => e.Id == RulesExecutionEvents.ClaimHolderUnverified.Id);
    }

    [Fact(DisplayName = "405a ruling on modifiedby (must not fire): this run's /due Task, whose due date a person moved, is AlreadyApplied: verified, never refused, never applied again")]
    public async Task APersonMovedDueDate_IsAlreadyApplied_NeverRefusedOrResumed()
    {
        var period = Intent(4);
        var due = TaskOf(period, "due");
        var taskId = Guid.NewGuid();
        _claims.Rows[due.IntentId] = (taskId, Run, null!);
        _claims.Changed.Add(due.IntentId);

        var result = await Executor().ExecuteAsync(Request(Plan(period, due)), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents![0].State.Should().Be(nameof(IntentState.Applied), "the period itself is unaffected");
        result.Intents[1].Should().Match<IntentOutcome>(o => o.State == nameof(IntentState.AlreadyApplied) && o.Code == null);
        _claims.Rows[due.IntentId].Id.Should().Be(taskId, "the person's Task is left as it is");
        _executorLog.Events.Should().NotContain(e => e.Id == RulesExecutionEvents.ClaimHolderUnverified.Id);
    }

    // =====================================================================================
    // Task 405b: the switch (Rules:IpRenewals:Enabled)
    // =====================================================================================

    [Theory(DisplayName = "405b switch must-fire: OFF, a RaiseRenewal intent ends exactly as with no handler (HeldNoHandler, no claim, no W3 call) and its period's Tasks are created: OFF is not a refusal")]
    [InlineData(false, null)]
    [InlineData(true, null)] // paid by another channel: W3 would record it, so OFF must stop that too
    [InlineData(false, "D-1")] // a period W3 would refuse for good: OFF never asks, so the period's Tasks stay
    public async Task SwitchedOff_IsExactlyAsWithNoHandler(bool paidOtherChannel, string? designItem)
    {
        var period = Intent(4, designItem: designItem, paidOtherChannel: paidOtherChannel ? true : null);
        var request = Request(Plan(period, TaskOf(period, "instruction"), TaskOf(period, "due"), TaskOf(period, "grace"), TaskOf(period, "due", OtherRule)));
        var before405a = new ClaimStore();
        var expected = await RenewalGuards.Executor(new OutcomeHandlerRegistry([new CreateTaskHandler()]), before405a)
            .ExecuteAsync(request, CancellationToken.None);

        var result = await Executor(Handler(enabled: false)).ExecuteAsync(request, CancellationToken.None);

        result.Should().BeEquivalentTo(expected, o => o.WithStrictOrdering()
            .Excluding((FluentAssertions.Equivalency.IMemberInfo m) => m.Name == nameof(IntentOutcome.EventId))); // the claim store's random row id
        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents![0].Should().Match<IntentOutcome>(o => o.State == nameof(IntentState.HeldNoHandler) && o.Code == ExecutorCodes.HandlerNotAvailable);
        result.Intents.Skip(1).Should().HaveCount(4).And.OnlyContain(o => o.State == nameof(IntentState.Applied));
        _claims.Rows.Keys.Should().BeEquivalentTo(before405a.Rows.Keys).And.NotContain(period.IntentId);
        _dataverse.W3Calls.Should().Be(0, "W3 is never called");
        _dataverse.Transactions.Should().BeEmpty();
    }

    [Fact(DisplayName = "405b switch must-fire: OFF, the raise called past the registry refuses for good with its own code and never calls W3")]
    public async Task SwitchedOff_TheRaiseItselfRefuses()
    {
        var result = await RaiseAsync(Context(Intent(4)), enabled: false);

        result.Should().Be(OutcomeApplyResult.Refused("rules.exec.ip_renewals_off"));
        _dataverse.W3Calls.Should().Be(0, "W3 is never called");
        _dataverse.Transactions.Should().BeEmpty();
    }

    [Fact(DisplayName = "405b switch control: the same plan with the switch ON reaches W3")]
    public async Task SwitchedOn_TheSamePlanReachesW3()
    {
        var period = Intent(4);

        var result = await Executor(Handler(enabled: true)).ExecuteAsync(Request(Plan(period, TaskOf(period, "due"))), CancellationToken.None);

        result.Intents!.Should().OnlyContain(o => o.State == nameof(IntentState.Applied));
        _dataverse.Renewals.Should().ContainSingle();
    }

    // =====================================================================================
    // Task 405b part 2 (ruling R3.3): a period paid by another channel records its own completion Action
    // =====================================================================================

    [Fact(DisplayName = "405b part 2 must-fire: a period W3 records as paid by another channel records its Completed Action once, with no IP raise: the period's key, the run's Action, the due date, one evaluation")]
    public async Task PaidByAnotherChannel_RecordsThePeriodsCompletedAction()
    {
        var result = await Executor().ExecuteAsync(Request(Plan(Intent(2, paidOtherChannel: true))), CancellationToken.None);

        result.Intents!.Single().State.Should().Be(nameof(IntentState.Applied));
        var (key, create) = Completions().Should().ContainSingle().Subject;
        key.Should().Be(CompletionActionKey.For(Right, RenewalReleaseTestData.PaidAction, 2), "the key a Task close or an IP raise of the period computes");
        create.SourceActionId.Should().Be(Action, "filed under the run's own Action");
        create.KeepsSourceActionId.Should().BeTrue("task 405h: a completion Action");
        create.EngineRightId.Should().Be(Right);
        create.Columns[CreateTaskHandler.TypeCodeColumn].Should().Be(RenewalReleaseTestData.PaidAction);
        create.Columns[EngineEventColumns.BaseDate].Should().Be("2026-06-01", "the period's own due date");
        create.Stamp.Should().Be(new EngineEventStamp("EP-PAT-ANNUITY", "3", Release, Rule().ContentHash));
        var payload = RenewalReleaseTestData.PayloadOf(_submitted.Should().ContainSingle().Subject);
        payload.ActionEventId.Should().Be(_claims.Rows[key].Id);
        payload.RightId.Should().Be(Right);
    }

    [Theory(DisplayName = "405b part 2: a period paid by another channel gets one Action with one date, its due date, from the handler's own record and from IP's raise, whichever comes first")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PaidByAnotherChannel_TheHandlerAndARaise_GiveTheSameDate(bool handlerFirst)
    {
        var intent = Intent(2, paidOtherChannel: true) with { DueDate = new LocalDate(2026, 6, 3) };
        var world = IntakeWorld(intent);
        world.ReleaseRead = _ => handlerFirst ? RenewalReleaseTestData.Holding("EP-PAT-ANNUITY", 3) : new ReleaseContentRead(ReleaseContentState.Pending);
        var handler = new RaiseRenewalHandler(_dataverse.Entities.Object, _dataverse.Writer(), world.Actions(), _mistakes.Statements(), SwitchedOn, NullLogger<RaiseRenewalHandler>.Instance);
        async Task<IpRenewalCompletionState> RaiseAsync() => (await RaiseCompletedAsync(world, world.Actions())).State;
        Task<OutcomeApplyResult> ApplyAsync() => this.RaiseAsync(Context(intent), handler: handler);

        if (handlerFirst)
        {
            (await ApplyAsync()).Should().Be(RecordedAsPaid);
            (await RaiseAsync()).Should().Be(IpRenewalCompletionState.AlreadyRecorded);
        }
        else
        {
            // The handler wrote the row and could not record yet; IP's raise comes before its retry.
            await FluentActions.Awaiting(ApplyAsync).Should().ThrowAsync<RaiseRenewalUnavailableException>();
            world.ReleaseRead = _ => RenewalReleaseTestData.Holding("EP-PAT-ANNUITY", 3);
            (await RaiseAsync()).Should().Be(IpRenewalCompletionState.Enqueued);
            (await ApplyAsync()).Should().Be(RecordedAsPaid);
        }

        world.Rows[world.Creator.Created.Should().ContainSingle().Subject].GetAttributeValue<DateTime?>(EngineEventColumns.BaseDate).Should().Be(new DateTime(2026, 6, 3));
        world.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "405an must-fire: a person deleted the completion Action of a period paid by another channel: planned again it stands as IP has it, its Action is not recorded again and nothing is evaluated")]
    public async Task PaidByAnotherChannel_ItsActionDeletedByAPerson_IsNotRecordedAgain()
    {
        var intent = Intent(2, paidOtherChannel: true);
        var world = IntakeWorld(intent);
        world.AppIdentity = Me;
        world.ReleaseRead = _ => RenewalReleaseTestData.Holding("EP-PAT-ANNUITY", 3);
        var handler = new RaiseRenewalHandler(_dataverse.Entities.Object, _dataverse.Writer(), world.Actions(), _mistakes.Statements(), SwitchedOn, NullLogger<RaiseRenewalHandler>.Instance);
        Task<OutcomeApplyResult> ApplyAsync() => this.RaiseAsync(Context(intent), handler: handler);
        (await ApplyAsync()).Should().Be(RecordedAsPaid);
        await world.DeleteActionAsync(world.Creator.Created.Should().ContainSingle().Subject);
        world.Submitted.Clear();

        (await ApplyAsync()).Should().Be(RecordedAsPaid);

        world.Creator.Created.Should().ContainSingle("the one that was deleted");
        world.Submitted.Should().BeEmpty();
    }

    [Theory(DisplayName = "405b part 2 must-not-fire: a period that is not paid by another channel, one W3 refuses, and any period with the switch off record no completion Action")]
    [InlineData(null, null, true)]
    [InlineData(false, null, true)]
    [InlineData(true, "D-1", true)] // W3 refuses a design item
    [InlineData(true, null, false)] // the switch
    public async Task NotPaidByAnotherChannel_RecordsNothing(bool? paidOtherChannel, string? designItem, bool enabled)
    {
        var intent = Intent(2, designItem: designItem, paidOtherChannel: paidOtherChannel);

        await Executor(Handler(enabled)).ExecuteAsync(Request(Plan(intent)), CancellationToken.None);
        await RaiseAsync(Context(intent), enabled);

        Completions().Should().BeEmpty();
        _submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "405b part 2: a queue that is down after W3 wrote the period fails the run; the retry finds the period written, resumes the same Action and enqueues its evaluation")]
    public async Task PaidByAnotherChannel_QueueDown_IsFinishedByTheRetry()
    {
        var context = Context(Intent(2, paidOtherChannel: true));
        _failSubmit = true;
        await Assert.ThrowsAsync<TimeoutException>(() => RaiseAsync(context));
        var written = _dataverse.Transactions.Count;
        var recorded = Completions().Should().ContainSingle().Subject;

        _failSubmit = false;
        var retry = await RaiseAsync(context);

        retry.Should().Be(RecordedAsPaid);
        _dataverse.Transactions.Should().HaveCount(written, "W3 answered AlreadyWritten");
        Completions().Should().ContainSingle().Which.Key.Should().Be(recorded.Key);
        RenewalReleaseTestData.PayloadOf(_submitted.Should().ContainSingle().Subject).ActionEventId.Should().Be(_claims.Rows[recorded.Key].Id);
    }

    [Theory(DisplayName = "405b part 2: a release that cannot be read now fails the run for a retry, and is still owed on the final delivery; a release that names no completion Action is refused at once")]
    [InlineData(true, false, RenewalPeriodCodes.ReleaseUnavailable)]
    [InlineData(true, true, RenewalPeriodCodes.ReleaseUnavailable)]
    [InlineData(false, false, RenewalPeriodCodes.ActionUnresolved)]
    public async Task PaidByAnotherChannel_NoReleaseAnswer(bool pending, bool final, string code)
    {
        _release = () => pending ? new ReleaseContentRead(ReleaseContentState.Pending) : RenewalReleaseTestData.Holding("ANOTHER-RULE", 3);
        var intent = Intent(2, paidOtherChannel: true);
        var context = new OutcomeContext(Request(Plan(intent), finalDelivery: final), intent, ContentGate.Auto, new EngineRunRoute(EngineRunKind.Evaluation, Run));

        if (pending && !final)
        {
            (await Assert.ThrowsAsync<RaiseRenewalUnavailableException>(() => RaiseAsync(context)))
                .Code.Should().Be(code);
        }
        else
        {
            (await RaiseAsync(context))
                .Should().Be(pending ? OutcomeApplyResult.StillOwed(code) : OutcomeApplyResult.Refused(code));
        }

        Completions().Should().BeEmpty();
        _submitted.Should().BeEmpty();
    }

    [Theory(DisplayName = "405b part 2 must-fire (uac-r2, 2026-12-23): a completion claim that is held and whose holder is gone when it is read fails the run for a retry, which records the Action once; on the final delivery it is still owed under claim_fault, never done")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PaidByAnotherChannel_AClaimHolderThatIsGone(bool final)
    {
        var intent = Intent(2, paidOtherChannel: true);
        var context = new OutcomeContext(Request(Plan(intent), finalDelivery: final), intent, ContentGate.Auto, new EngineRunRoute(EngineRunKind.Evaluation, Run));
        Task<OutcomeApplyResult> ApplyAsync() => RaiseAsync(context);
        _claims.HeldByAGoneRow = true;

        if (final)
            (await ApplyAsync()).Should().Be(OutcomeApplyResult.StillOwed(ExecutorCodes.ClaimFault));
        else
            (await Assert.ThrowsAsync<RaiseRenewalUnavailableException>(ApplyAsync)).Code.Should().Be(ExecutorCodes.ClaimFault);
        _submitted.Should().BeEmpty();

        _claims.HeldByAGoneRow = false;
        (await ApplyAsync()).Should().Be(RecordedAsPaid);
        Completions().Should().ContainSingle();
        _submitted.Should().ContainSingle();
    }

    // ── Task 405ad, rule 14a: a period paid by another channel that is stated as closed by mistake ──

    [Theory(DisplayName = "405ad rule 14a must-fire: a period that was paid by another channel and is stated as closed by mistake records nothing, W3's answer stands and its code is logged; once the statement is answered, one Action is recorded; without a statement it is recorded at once")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PaidElsewhereAndStated_NoAction_ThenSettled_OneAction(bool trusted)
    {
        var intent = Intent(2, paidOtherChannel: true);
        var log = new StateLog<RaiseRenewalHandler>();
        var handler = new RaiseRenewalHandler(_dataverse.Entities.Object, _dataverse.Writer(), Actions(), _mistakes.Statements(), SwitchedOn, log);
        IpMistakeStatementFacts? statement = null;
        _dataverse.AfterCommit = () =>
        {
            _dataverse.AfterCommit = null;
            statement = _mistakes.State(_dataverse.Renewals.Single().Value);
            if (!trusted)
                _mistakes.Untrust(statement.RecordId);
        };

        (await RaiseAsync(Context(intent), handler: handler)).Code.Should().BeNull();

        Completions().Should().BeEmpty();
        _submitted.Should().BeEmpty();
        log.ValuesOf("Code").Should().Contain("rules.renewal.mistake_stated");

        var other = new RaiseRenewalHandlerTests();
        await other.RaiseAsync(Context(intent));
        other.Completions().Should().ContainSingle("the partner without a statement");
        if (!trusted)
            return; // an answer to a record that is not trusted is a person's to look at

        var row = _dataverse.Renewals.Single().Value;
        _mistakes.Settle(row, statement!, IpRenewalDecisionKey.OutcomePaidOtherChannel);
        await RaiseAsync(Context(intent), handler: handler);
        await RaiseAsync(Context(intent), handler: handler);
        Completions().Should().ContainSingle().Which.Key.Should().Be(CompletionActionKey.For(Right, RenewalReleaseTestData.PaidAction, 2));
        _submitted.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle();
    }

    [Theory(DisplayName = "405ad rule 14a must-fire: statements that cannot be read are never none: the delivery is retried, on the final one it is still owed, and nothing is recorded; the next one records it")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PaidElsewhere_StatementsUnreadable_IsRetried(bool final)
    {
        var intent = Intent(2, paidOtherChannel: true);
        var context = new OutcomeContext(Request(Plan(intent), finalDelivery: final), intent, ContentGate.Auto, new EngineRunRoute(EngineRunKind.Evaluation, Run));
        _mistakes.Fail = true;

        if (final)
            (await RaiseAsync(context)).Should().Be(OutcomeApplyResult.StillOwed("rules.renewal.mistake_unavailable"));
        else
            (await Assert.ThrowsAsync<RaiseRenewalUnavailableException>(() => RaiseAsync(context))).Code.Should().Be("rules.renewal.mistake_unavailable");
        Completions().Should().BeEmpty();

        _mistakes.Fail = false;
        (await RaiseAsync(context)).Should().Be(RecordedAsPaid);
    }

    [Fact(DisplayName = "405ad rule 14a must-not-fire: an open period, and a statement about an earlier row of the period, do not stop the handler; the open one is not asked about")]
    public async Task NotStated_IsRecordedAsBefore()
    {
        await RaiseAsync(Context(Intent(2)));
        _mistakes.Asked.Should().Be(0);

        var other = new RaiseRenewalHandlerTests();
        other._dataverse.AfterCommit = () => other._mistakes.State(other._dataverse.Renewals.Single().Value, ofEarlierRow: true);
        (await other.RaiseAsync(Context(Intent(2, paidOtherChannel: true)))).Should().Be(RecordedAsPaid);
        other._mistakes.Asked.Should().BeGreaterThan(0);
    }

    // ── uac-r2 (2026-12-23): what IP's own row of the period says decides (ruling R3.3 as amended) ──

    [Theory(DisplayName = "405b part 2 must-fire (uac-r2, 2026-12-23): a period written open and planned again as paid by another channel keeps W3's answer and stays open at IP, so nothing is recorded for it; its own payment later records its one completion, and the evaluation that plans the next period")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APeriodWrittenOpen_PlannedAgainAsPaidElsewhere_IsCompletedByItsPayment(bool updated)
    {
        var open = Intent(2);
        await Executor().ExecuteAsync(Request(Plan(open)), CancellationToken.None);

        var replanned = await PlanAgainAsPaidElsewhereAsync(open, updated, Right, Actions());

        Completions().Should().BeEmpty();
        _submitted.Should().BeEmpty();
        _claims.Rows.Keys.Should().BeEquivalentTo([open.IntentId, replanned.IntentId]);

        // The period is paid: IP records it and raises its completion.
        var row = _dataverse.Renewals.Single().Value;
        row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaid);
        row["sprk_paidon"] = new DateTime(2026, 5, 20);
        var world = IntakeWorld(open);
        var raised = await RaiseCompletedAsync(world, Actions(world));

        raised.State.Should().Be(IpRenewalCompletionState.Enqueued);
        var (key, create) = Completions().Should().ContainSingle().Subject;
        key.Should().Be(CompletionActionKey.For(Right, RenewalReleaseTestData.PaidAction, 2));
        create.Columns[EngineEventColumns.BaseDate].Should().Be("2026-05-20", "the date it was paid on");
        var payload = RenewalReleaseTestData.PayloadOf(_submitted.Should().ContainSingle().Subject);
        (payload.ActionEventId, payload.RightId).Should().Be((_claims.Rows[key].Id, Right), "the evaluation of the completion plans the next period");
    }

    [Theory(DisplayName = "405b part 2 must-fire (uac-r2, 2026-12-23): a period written open and planned again as paid by another channel is still completed by a person's close of its Task: the date is the person's, and exactly one evaluation is submitted")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APeriodWrittenOpen_PlannedAgainAsPaidElsewhere_IsCompletedByAPersonsClose(bool updated)
    {
        // One set of rows, one completion store and one queue for the plan and the close: the rig's right, its period and its enqueuer's stores.
        var close = new Closures.RenewalClosureTestRig();
        var right = Closures.ClosureTestRig.Right;
        _dataverse.Rights[right] = new Entity(IpRenewalPeriodWriter.RightTable, right)
        {
            [IpRenewalPeriodWriter.RightStateColumn] = new OptionSetValue(0),
            [IpRenewalPeriodWriter.RightFamilyColumn] = new EntityReference("sprk_ipfamily", Family),
        };
        var actions = new CompletionActionEnqueuer(close.Rig.Dataverse.Object, close.Rig.Claims, close.Rig.Jobs.Object,
            new ReleaseRulesReader(null!, null!, NullLogger<ReleaseRulesReader>.Instance), Evaluation.TrustedRightTestSupport.Over(close.Rig.Dataverse.Object),
            new Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder(close.Rig.Dataverse.Object, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder>.Instance), NullLogger<CompletionActionEnqueuer>.Instance)
        { ReleaseSource = (_, _) => Task.FromResult(_release()) };
        var open = Intent(Closures.RenewalClosureTestRig.Period);
        await Executor().ExecuteAsync(Request(Plan(open), right: right), CancellationToken.None);

        await PlanAgainAsPaidElsewhereAsync(open, updated, right, actions);

        close.Rig.Claims.Rows.Should().BeEmpty();
        close.Rig.Submitted.Should().BeEmpty();
        var row = _dataverse.Renewals.Should().ContainSingle().Subject.Value;
        row["createdby"] = new EntityReference("systemuser", Closures.ClosureTestRig.Engine); // the rig's name for this application
        close.RenewalRow = row;

        var closed = await close.CloseAsync(Closures.RenewalClosureTestRig.DueTask, on: new DateOnly(2027, 1, 15));

        closed.Value!.Completion.Should().Be(nameof(CompletionRecordState.Enqueued));
        closed.Value.RenewalAlreadyPaid.Should().BeFalse("the period was open until this close");
        (close.PaidAtIp, close.PaidOnAtIp).Should().Be((true, new DateTime(2027, 1, 15)));
        close.Rig.Claims.Rows.Should().ContainSingle();
        close.Rig.Submitted.Should().ContainSingle("the next period is planned once");
    }

    /// <summary>
    /// The service start date is set after the period's due date: another evaluation plans <paramref name="open"/> as paid by another channel. With
    /// <paramref name="updated"/> its due date moved too, so W3 updates the row; otherwise W3 finds it already written. Either way W3's answer stands.
    /// </summary>
    private async Task<RaiseRenewalIntent> PlanAgainAsPaidElsewhereAsync(RaiseRenewalIntent open, bool updated, Guid right, CompletionActionEnqueuer actions)
    {
        var intent = open with { PaidOtherChannel = true, IntentId = "sha256:" + new string('b', 64) };
        if (updated)
            intent = intent with { DueDate = new LocalDate(2026, 6, 3) };
        var transactions = _dataverse.Transactions.Count;
        var log = new StateLog<RaiseRenewalHandler>();
        var handler = new RaiseRenewalHandler(_dataverse.Entities.Object, _dataverse.Writer(), actions, _mistakes.Statements(), SwitchedOn, log);

        var result = await Executor(handler).ExecuteAsync(Request(Plan(intent), right: right) with { RunId = Guid.NewGuid() }, CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Single().Should().Match<IntentOutcome>(o => o.State == nameof(IntentState.Applied) && o.Code == null);
        log.ValuesOf("Outcome").Should().Equal(updated ? IpRenewalWriteOutcome.Updated : IpRenewalWriteOutcome.AlreadyWritten);
        log.ValuesOf("Code").Should().Contain("rules.renewal.not_paid_elsewhere");
        _dataverse.Transactions.Should().HaveCount(transactions + (updated ? 1 : 0));
        var row = _dataverse.Renewals.Should().ContainSingle().Subject.Value;
        row.GetAttributeValue<DateTime>("sprk_duedate").Should().Be(new DateTime(2026, 6, updated ? 3 : 1));
        row.Contains("sprk_outcome").Should().BeFalse("the period stays open");
        return intent;
    }

    [Theory(DisplayName = "405b part 2 must-fire (uac-r2, 2026-12-23): the plan says paid by another channel and IP's row does not, is not there or is not this application's own: W3's answer stands on every delivery, the reason is logged under its own code, nothing is recorded and the row is left as it is")]
    [InlineData("open", "rules.renewal.not_paid_elsewhere")]
    [InlineData("on hold", "rules.renewal.not_paid_elsewhere")]
    [InlineData("paid", "rules.renewal.not_paid_elsewhere")]
    [InlineData("abandoned", "rules.renewal.not_paid_elsewhere")]
    [InlineData("not paid", null)] // 405ah: the same once IP's list of known values has it, which the read of the row follows
    [InlineData("a value this code does not know", "rules.renewal.row_untrusted")]
    [InlineData("missing", "rules.renewal.row_missing")]
    [InlineData("a person's", "rules.renewal.row_untrusted")]
    [InlineData("another right's", "rules.renewal.row_untrusted")]
    public async Task PaidByAnotherChannel_OnlyWhenIpsRowSaysSo(string stored, string? code)
    {
        code ??= IpFactCodes.IsKnownOutcome(IpFactCodes.OutcomeNotPaid) ? "rules.renewal.not_paid_elsewhere" : "rules.renewal.row_untrusted";
        var rows = Reading(row =>
        {
            switch (stored)
            {
                case "open": row.Attributes.Remove("sprk_outcome"); break;
                case "on hold": row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomeOnHold); break;
                case "paid": row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaid); break;
                case "abandoned": row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomeAbandoned); break;
                case "not paid": row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomeNotPaid); break;
                case "missing": return null;
                case "a person's": row["createdby"] = new EntityReference("systemuser", Guid.NewGuid()); break;
                case "another right's": row["sprk_rightid"] = new EntityReference("sprk_ipright", Guid.NewGuid()); break;
                default: row["sprk_outcome"] = new OptionSetValue(100000009); break;
            }

            return row;
        });
        var intent = Intent(2, paidOtherChannel: true);

        foreach (var final in new[] { false, true })
        {
            var log = new StateLog<RaiseRenewalHandler>();
            var result = await Executor(new RaiseRenewalHandler(rows, _dataverse.Writer(), Actions(), _mistakes.Statements(), SwitchedOn, log))
                .ExecuteAsync(Request(Plan(intent), finalDelivery: final), CancellationToken.None);

            result.State.Should().Be(PlanExecutionState.Executed);
            result.Intents!.Single().Should().Match<IntentOutcome>(o => o.State == nameof(IntentState.Applied) && o.Code == null);
            log.ValuesOf("Code").Should().Contain(code);
        }

        RaiseRenewalHandler.Codes.All.Should().Contain(code);
        Completions().Should().BeEmpty();
        _submitted.Should().BeEmpty();
        _dataverse.Transactions.Should().ContainSingle("W3's own create; the second delivery finds it written and the handler writes nothing at IP");
    }

    [Theory(DisplayName = "405b part 2 must-fire (uac-r2, 2026-12-23): IP's row that cannot be read after W3 wrote it fails the run for a retry, which records the completion once; on the final delivery it is still owed")]
    [InlineData("the read faults", false)]
    [InlineData("the read faults", true)]
    [InlineData("the application's own id faults", false)]
    [InlineData("the application's own id is empty", false)]
    public async Task PaidByAnotherChannel_AnUnreadableRow_IsRetried(string fault, bool final)
    {
        var rows = new Mock<IGenericEntityService>(MockBehavior.Strict);
        rows.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).Returns(fault switch
        {
            "the application's own id faults" => Task.FromException<Guid>(new TimeoutException("secret-405")),
            "the application's own id is empty" => Task.FromResult(Guid.Empty),
            _ => Task.FromResult(Me),
        });
        rows.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("secret-405"));
        var intent = Intent(2, paidOtherChannel: true);
        var context = new OutcomeContext(Request(Plan(intent), finalDelivery: final), intent, ContentGate.Auto, new EngineRunRoute(EngineRunKind.Evaluation, Run));
        Task<OutcomeApplyResult> ApplyAsync(IGenericEntityService? from) => RaiseAsync(context, handler: Handler(rows: from));

        if (final)
            (await ApplyAsync(rows.Object)).Should().Be(OutcomeApplyResult.StillOwed("rules.renewal.row_unavailable"));
        else
            (await Assert.ThrowsAsync<RaiseRenewalUnavailableException>(() => ApplyAsync(rows.Object))).Code.Should().Be("rules.renewal.row_unavailable");
        Completions().Should().BeEmpty();
        _submitted.Should().BeEmpty();

        (await ApplyAsync(from: null)).Should().Be(RecordedAsPaid, "W3 answers AlreadyWritten and the row says paid by another channel");
        Completions().Should().ContainSingle();
        _submitted.Should().ContainSingle();
        _dataverse.Transactions.Should().ContainSingle();
    }

    [Theory(DisplayName = "405b part 2 must-fire (uac-r2, 2026-12-23): a completion Action whose create was refused (a record number collision, an owner that is not resolved) is retried, and the retry records it once")]
    [InlineData("record_number_unavailable")]
    [InlineData("owner_unresolved")]
    public async Task PaidByAnotherChannel_ARefusedCreate_IsRetried(string code)
    {
        var context = Context(Intent(2, paidOtherChannel: true));
        _claims.RefuseCompletionsWith = code;
        (await Assert.ThrowsAsync<RaiseRenewalUnavailableException>(() => RaiseAsync(context))).Code.Should().Be(code);
        _submitted.Should().BeEmpty();

        _claims.RefuseCompletionsWith = null;
        (await RaiseAsync(context)).Should().Be(RecordedAsPaid);

        Completions().Should().ContainSingle();
        _submitted.Should().ContainSingle();
    }

    [Theory(DisplayName = "405b part 2 must-fire (uac-r2, 2026-12-23): what cannot be recorded on the final delivery fails the run with its code after the rest of the plan ran; the claim this delivery took is released, and the run's re-drive records the completion once")]
    [InlineData("record_number_unavailable", false)]
    [InlineData("record_number_unavailable", true)] // the claim is an earlier delivery's of this run: it stays, and the re-drive resumes it
    [InlineData(RenewalPeriodCodes.ReleaseUnavailable, false)]
    [InlineData("rules.renewal.row_unavailable", false)]
    [InlineData(ExecutorCodes.HandlerFault, false)] // the queue: the Action is recorded, its evaluation is not asked for yet
    public async Task PaidByAnotherChannel_StillOwedOnTheFinalDelivery_IsFinishedByTheReDrive(string code, bool resumed)
    {
        var owed = Intent(2, paidOtherChannel: true);
        var otherRule = TaskOf(owed, "other", OtherRule);
        var request = Request(Plan(owed, otherRule), finalDelivery: true);
        if (resumed)
            _claims.Rows[owed.IntentId] = (Guid.NewGuid(), Run, null!);
        IGenericEntityService? rows = null;
        switch (code)
        {
            case RenewalPeriodCodes.ReleaseUnavailable: _release = () => new ReleaseContentRead(ReleaseContentState.Pending); break;
            case "rules.renewal.row_unavailable": rows = Reading(_ => throw new TimeoutException("the row read timed out")); break;
            case ExecutorCodes.HandlerFault: _failSubmit = true; break;
            default: _claims.RefuseCompletionsWith = code; break;
        }

        var last = await Executor(Handler(rows: rows)).ExecuteAsync(request, CancellationToken.None);

        (last.State, last.Code).Should().Be((PlanExecutionState.Failed, code), "a failed run is one a re-drive runs again");
        last.Intents![0].Should().Match<IntentOutcome>(o => o.State == nameof(IntentState.Failed) && o.Code == code);
        last.Intents[1].State.Should().Be(nameof(IntentState.Applied), "the rest of the plan ran");
        _claims.Rows.ContainsKey(owed.IntentId).Should().Be(resumed);
        Completions().Should().HaveCount(code == ExecutorCodes.HandlerFault ? 1 : 0);
        _submitted.Should().BeEmpty();

        _failSubmit = false;
        _release = () => RenewalReleaseTestData.Holding("EP-PAT-ANNUITY", 3);
        _claims.RefuseCompletionsWith = null;
        var again = await Executor().ExecuteAsync(request, CancellationToken.None);

        again.State.Should().Be(PlanExecutionState.Executed);
        again.Intents!.Should().OnlyContain(o => o.State == nameof(IntentState.Applied));
        Completions().Should().ContainSingle();
        _submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "405b part 2 must-not-fire: a completion claim held by a row that is not verified is a final refusal on the final delivery too: the run is executed, nothing is owed")]
    public async Task PaidByAnotherChannel_AnUnverifiedHolder_IsRefusedForGood()
    {
        _claims.Unverified.Add(CompletionActionKey.For(Right, RenewalReleaseTestData.PaidAction, 2));
        _claims.Rows[CompletionActionKey.For(Right, RenewalReleaseTestData.PaidAction, 2)] = (Guid.NewGuid(), Run, null!);

        var result = await Executor().ExecuteAsync(Request(Plan(Intent(2, paidOtherChannel: true)), finalDelivery: true), CancellationToken.None);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Single().Should().Match<IntentOutcome>(o => o.State == nameof(IntentState.Refused) && o.Code == ExecutorCodes.ClaimHolderUnverified);
        _submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "405b part 2 with 405c must-fire: a completion Action that cannot be recorded on the FINAL delivery is still owed: the rest of the plan runs, the run ends Failed with its code, and the run taken up again records it once")]
    public async Task PaidByAnotherChannel_OnTheFinalDelivery_FailsTheRun_AndTheNextRunFinishesIt()
    {
        var answer = _release;
        _release = () => new ReleaseContentRead(ReleaseContentState.Pending);
        var period = Intent(2, paidOtherChannel: true);
        var request = Request(Plan(period, TaskOf(period, "other", OtherRule)), finalDelivery: true);

        var last = await Executor().ExecuteAsync(request, CancellationToken.None);

        (last.State, last.Code).Should().Be((PlanExecutionState.Failed, RenewalPeriodCodes.ReleaseUnavailable));
        last.Intents!.Select(o => (o.State, o.Code)).Should().Equal(
            (nameof(IntentState.Failed), RenewalPeriodCodes.ReleaseUnavailable), (nameof(IntentState.Applied), null));
        Completions().Should().BeEmpty();
        _dataverse.Renewals.Should().ContainSingle("W3 wrote the period");

        _release = answer;
        var again = await Executor().ExecuteAsync(request, CancellationToken.None);

        again.State.Should().Be(PlanExecutionState.Executed);
        Completions().Should().ContainSingle();
        _submitted.Should().ContainSingle();
        _dataverse.Renewals.Should().ContainSingle();
    }

    [Fact(DisplayName = "405b part 2 (FR-17): a chain of periods paid by another channel ends: one evaluation per period, none for a period already recorded, and none above IP's last period (200)")]
    public async Task PaidByAnotherChannel_TheChainIsBounded()
    {
        for (var period = 1; period <= IpRenewalRowId.MaxPeriod + 5; period++)
            await RaiseAsync(Context(Intent(period, paidOtherChannel: true)));

        Completions().Should().HaveCount(200);
        _submitted.Should().HaveCount(200, "one evaluation per period, and period 201 is never written");
        _submitted.Select(j => j.IdempotencyKey).Should().OnlyHaveUniqueItems();

        // Another run that raises a period again (a completion Action's own evaluation, or a recalculation) records and enqueues nothing new.
        var again = Intent(7, paidOtherChannel: true) with { IntentId = "sha256:" + new string('b', 64) };
        await RaiseAsync(Context(again));
        Completions().Should().HaveCount(200);
        _submitted.Should().HaveCount(200);
    }

    // =====================================================================================
    // Helpers
    // =====================================================================================

    private readonly ClaimStore _claims = new();

    /// <summary>The answer for a period recorded as paid by another channel: applied, and IP says the period is finished, so the executor creates no Task for it (task 405c).</summary>
    private static readonly OutcomeApplyResult RecordedAsPaid = OutcomeApplyResult.Done with { PeriodStanding = IpRenewalPeriodStanding.Settled };

    /// <summary>The handler, with the engine's renewal writes switched on unless the test says otherwise (task 405b; production defaults to OFF).</summary>
    /// <param name="rows">Where the handler itself reads IP's row (null: what W3 wrote).</param>
    private RaiseRenewalHandler Handler(bool enabled = true, IGenericEntityService? rows = null) =>
        new(rows ?? _dataverse.Entities.Object, _dataverse.Writer(), Actions(), _mistakes.Statements(), Microsoft.Extensions.Options.Options.Create(new IpRenewalsOptions { Enabled = enabled }),
            NullLogger<RaiseRenewalHandler>.Instance);

    private static readonly Microsoft.Extensions.Options.IOptions<IpRenewalsOptions> SwitchedOn =
        Microsoft.Extensions.Options.Options.Create(new IpRenewalsOptions { Enabled = true });

    /// <summary>The stored renewal row as <paramref name="change"/> gives it back (null: no row), read as the application; the stored row is not changed.</summary>
    private IGenericEntityService Reading(Func<Entity, Entity?> change)
    {
        var rows = new Mock<IGenericEntityService>(MockBehavior.Strict);
        rows.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Me);
        rows.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns(async (QueryExpression query, CancellationToken ct) =>
            {
                var stored = (await _dataverse.Entities.Object.RetrieveMultipleAsync(query, ct)).Entities.Single();
                return new EntityCollection(change(stored) is { } row ? [row] : []);
            });
        return rows.Object;
    }

    /// <summary>The engine's rows as IP's completion intake reads them: the claim of <paramref name="intent"/>, its Action, whose right is confirmed, and what W3 wrote.</summary>
    private Sweeps.Miss.MissWorld IntakeWorld(RaiseRenewalIntent intent)
    {
        var world = new Sweeps.Miss.MissWorld { TrustedRight = (_, _) => Task.FromResult(new ActionTrustedRight(Right, Family, null, "ASSET.GRANT.RECORDED", null)) };
        world.Dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == IpRenewalPeriodWriter.Table), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken ct) => _dataverse.Entities.Object.RetrieveMultipleAsync(query, ct));
        world.Dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Me);
        world.Rows[Action] = new Entity(EngineEventColumns.Table, Action);
        var claim = EventOutcomeTestData.EngineRow(Guid.NewGuid(),
            (EngineEventColumns.RuleKey, Rule().RuleKey), (EngineEventColumns.RuleVersion, "3"), (EngineEventColumns.ReleaseId, Release),
            (EngineEventColumns.MemberKey, intent.MemberKey), (EngineEventColumns.IntentKey, intent.IntentId),
            (EngineEventColumns.SourceAction, new EntityReference(EngineEventColumns.Table, Action)),
            (EngineEventColumns.EngineRight, new EntityReference(EngineEventColumns.EngineRightTable, Right)),
            ("createdby", new EntityReference("systemuser", Me)), ("createdon", new DateTime(2026, 5, 1)), ("versionnumber", 1L));
        world.Rows[claim.Id] = claim;
        return world;
    }

    /// <summary>IP's completion raise of period 2, over <paramref name="world"/>.</summary>
    private static Task<IpRenewalCompletionResult> RaiseCompletedAsync(Sweeps.Miss.MissWorld world, CompletionActionEnqueuer actions) =>
        new IpRenewalCompletionIntake(world.Dataverse.Object, world.Writer(), actions, MistakeRecords.None(), RightNoticeSamples.Notice(world), SwitchedOn, NullLogger<IpRenewalCompletionIntake>.Instance).RaiseAsync(
            new IpRenewalCompletion("1.6.0", IpRenewalRowId.RowIdOf(Right, null, 2), Right, null, 2, IpRenewalOutcomeKind.Completed, "PAID_OTHER_CHANNEL",
                new LocalDate(2026, 9, 9), "ENGINE", null, Instant.FromUtc(2026, 9, 9, 0, 0)), "corr", CancellationToken.None);

    private readonly List<JobContract> _submitted = [];

    private bool _failSubmit;

    /// <summary>What the release read answers (task 405b part 2: the completion Action of a period paid by another channel comes from it).</summary>
    private Func<ReleaseContentRead> _release = () => RenewalReleaseTestData.Holding("EP-PAT-ANNUITY", 3);

    private CompletionActionEnqueuer Actions(Sweeps.Miss.MissWorld? world = null)
    {
        var rows = world?.Dataverse.Object ?? new Mock<IGenericEntityService>(MockBehavior.Strict).WithNoMarks().Object;
        return new CompletionActionEnqueuer(rows, _claims, RenewalReleaseTestData.Jobs(_submitted, () => _failSubmit),
            new ReleaseRulesReader(null!, null!, NullLogger<ReleaseRulesReader>.Instance), Evaluation.TrustedRightTestSupport.Over(rows),
            new Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder(rows, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder>.Instance), NullLogger<CompletionActionEnqueuer>.Instance)
        {
            TrustedRightSource = world?.TrustedRight,
            ReleaseSource = (id, _) => id == Release ? Task.FromResult(_release()) : throw new InvalidOperationException("the run's own release only"),
        };
    }

    /// <summary>The completion Actions recorded (the claims that carry a type code; a RaiseRenewal claim carries none).</summary>
    private List<(string Key, EngineEventCreate Create)> Completions() => _claims.Rows
        .Where(r => r.Value.Create?.Columns.ContainsKey(CreateTaskHandler.TypeCodeColumn) == true && r.Key.StartsWith("sha256:", StringComparison.Ordinal) && !r.Value.Create.IsTask)
        .Select(r => (r.Key, r.Value.Create)).ToList();

    private readonly StateLog<PlanExecutor> _executorLog = new();

    private PlanExecutor Executor(IOutcomeHandler? renewal = null) =>
        RenewalGuards.Executor(new OutcomeHandlerRegistry([renewal ?? Handler(), new CreateTaskHandler()]), _claims, GateSettings.None, _executorLog, _dataverse.Entities.Object);

    /// <summary>Raises the period past the executor: one pass through the renewal guard, then the handler with its proof (task 405n).</summary>
    private Task<OutcomeApplyResult> RaiseAsync(OutcomeContext context, bool enabled = true, RaiseRenewalHandler? handler = null, CancellationToken ct = default) =>
        RenewalGuards.RaiseAsync(handler ?? Handler(enabled), context, _dataverse.Entities.Object, ct);

    private static OutcomeContext Context(RaiseRenewalIntent intent) =>
        new(Request(Plan(intent)), intent, ContentGate.Auto, new EngineRunRoute(EngineRunKind.Evaluation, Run));

    private static PlanExecutionRequest Request(OutcomePlan plan, IReadOnlyDictionary<string, string>? zones = null, bool finalDelivery = false, bool calendarsRead = true, Guid? right = null) =>
        new(Run, Action, right ?? Right, Family, Release, "settings-1", "corr-405a", plan, FinalDelivery: finalDelivery, OfficeZones: calendarsRead ? zones ?? Zones : null,
            RenewalInputs: RenewalInputsDouble.InputsOf(plan, right ?? Right), Caller: Sprk.Bff.Api.Services.Rules.Facts.FactCaller.ForBackgroundRun());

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

    /// <summary>A Task of the period as the CycleSchedule evaluator names it (<c>{period}/{suffix}</c>), of the period's rule or of <paramref name="rule"/>.</summary>
    private static CreateTaskIntent TaskOf(RaiseRenewalIntent renewal, string suffix, PlanRuleReference? rule = null)
    {
        var trace = rule is null ? renewal.Trace : renewal.Trace with { Rule = rule };
        var member = renewal.MemberKey + "/" + suffix;
        return new CreateTaskIntent
        {
            IntentId = IntentId.Compute(Action.ToString("D"), trace.Rule, IntentKind.CreateTask, member),
            MemberKey = member,
            Gate = ContentGate.Auto,
            Trace = trace,
            EventKind = PlanEventKind.Task,
            TypeCode = "PAT.ANNUITY." + suffix.ToUpperInvariant(),
            DueDate = renewal.DueDate,
        };
    }

    private static readonly PlanRuleReference OtherRule = new() { RuleKey = "EP-PAT-OTHER", Version = 1, ContentHash = "sha256:" + new string('1', 64) };

    /// <summary>A RaiseRenewal handler stand-in that refuses one intent with a code and applies every other (the executor's cascade under test).</summary>
    private sealed class RefusingRenewal(string refusedIntentId, string code) : IOutcomeHandler
    {
        public IntentKind Kind => IntentKind.RaiseRenewal;

        public bool CanDraft => false;

        public IReadOnlyDictionary<string, object?> ClaimColumns(OutcomeContext context) =>
            new Dictionary<string, object?>(StringComparer.Ordinal) { [PlanExecutor.NameColumn] = "Renewal" };

        public Task<OutcomeApplyResult> ApplyAsync(OutcomeContext context, OutcomeApplyMode mode, CancellationToken ct) =>
            Task.FromResult(context.Intent.IntentId == refusedIntentId ? OutcomeApplyResult.Refused(code) : OutcomeApplyResult.Done);

        public Task CompensateAsync(OutcomeContext context, CancellationToken ct) => Task.CompletedTask;
    }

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

        /// <summary>W3 calls: each reads the right. The guard's own reads (the period's state, the right's renewal rows) are not one.</summary>
        public int W3Calls { get; private set; }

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
                    if (q.EntityName == IpRenewalPeriodWriter.RightTable)
                        W3Calls++;
                    BeforeRead?.Invoke(q);
                    return Shared.Ip.QueriedColumns.Of(q, Query(q));
                });
            Entities.Setup(e => e.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
                .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) =>
                {
                    BeforeApply?.Invoke(requests);
                    Apply(requests);
                    Transactions.Add(requests);
                    AfterCommit?.Invoke();
                    return Task.CompletedTask;
                });
            Standing = new Integration.DataMutation.Ip.IpRenewalDecisionWriterTests.StandingRecords(Records, RecordWriter);
        }

        /// <summary>Runs after a transaction has committed: a throw is a commit whose answer is lost.</summary>
        public Action? AfterCommit { get; set; }

        /// <summary>W5's keyed standing records (IP's own stand-in for the Decision Record writer).</summary>
        public Dictionary<Guid, Entity> Records { get; } = [];

        public Integration.DataMutation.Ip.IpRenewalDecisionWriterTests.StandingRecords Standing { get; }

        /// <summary>Runs inside a transaction before it applies (a fault).</summary>
        public Action<IReadOnlyList<OrganizationRequest>>? BeforeApply { get; set; }

        /// <summary>Runs before each query answers (another writer, or a fault).</summary>
        public Action<QueryExpression>? BeforeRead { get; set; }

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
                Standing.WriteAsync, Shared.Ip.IpPeriodCloseSamples.NoDecisionChange, TimeProvider.System, Shared.Ip.IpReinstatementSamples.NoneReader(), Shared.Ip.IpPeriodCloseSamples.NoStatements(), NullLogger<IpRenewalDecisionWriter>.Instance),
            Shared.Ip.IpReinstatementSamples.NoneReader(), new Integration.DataMutation.CoreAncestorStamping.StampWorld().Restamper, Log);

        private EntityCollection Query(QueryExpression q)
        {
            // The right's renewal rows: by the right they name, or by their id.
            if (q.EntityName == IpRenewalPeriodWriter.Table && q.Criteria.Filters.Count > 0)
                return new EntityCollection(Renewals.Values.Where(r => Shared.Ip.InMemoryEntityWorld.Matches(r, q.Criteria)).Select(Copy).ToList());

            var condition = q.Criteria.Conditions.Single();
            var value = (Guid)condition.Values.Single();
            IEnumerable<Entity> rows = q.EntityName switch
            {
                IpRenewalPeriodWriter.RightTable when condition.AttributeName == IpRenewalPeriodWriter.RightIdColumn =>
                    Rights.TryGetValue(value, out var r) ? [r] : [],
                IpRenewalPeriodWriter.Table when condition.AttributeName == IpRenewalPeriodWriter.IdColumn =>
                    Renewals.TryGetValue(value, out var r) ? [r] : [],
                "sprk_ipfamily" => [new Entity("sprk_ipfamily", Family)],
                IpRenewalDecisionWriter.RecordTable => Records.TryGetValue(value, out var d) ? [d] : [],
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
        private readonly ConcurrentQueue<(Microsoft.Extensions.Logging.EventId Event, IReadOnlyList<KeyValuePair<string, object?>> Values)> _entries = new();

        public IEnumerable<object?> ValuesOf(string name) =>
            _entries.SelectMany(e => e.Values).Where(kv => kv.Key == name).Select(kv => kv.Value);

        public IEnumerable<Microsoft.Extensions.Logging.EventId> Events => _entries.Select(e => e.Event);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (state is IReadOnlyList<KeyValuePair<string, object?>> values)
                _entries.Enqueue((eventId, values.ToList()));
        }
    }

    /// <summary>The <c>sprk_event_intentkey</c> alternate key, in memory; the real claim body is built, so a column the creator refuses throws here.</summary>
    private sealed class ClaimStore : IEngineEventCreator
    {
        public ConcurrentDictionary<string, (Guid Id, Guid Run, EngineEventCreate Create)> Rows { get; } = new();

        /// <summary>Intent keys whose holder is not verified like a run row (FindClaimAsync's verdict: a person created it).</summary>
        public HashSet<string> Unverified { get; } = new(StringComparer.Ordinal);

        /// <summary>Intent keys whose verified holder a person has changed since (not resumable).</summary>
        public HashSet<string> Changed { get; } = new(StringComparer.Ordinal);

        /// <summary>While set, a create answers that the claim is held and stores nothing, so no holder is found (a row deleted since).</summary>
        public bool HeldByAGoneRow { get; set; }

        /// <summary>While set, the create of a completion Action is refused with this code and stores nothing; every other create goes on.</summary>
        public string? RefuseCompletionsWith { get; set; }

        public Task<EngineEventCreateResult> CreateAsync(EngineRunRoute route, EngineEventCreate create, string? correlationId, CancellationToken ct)
        {
            _ = EngineEventCreator.BodyOf(route, create);
            if (HeldByAGoneRow)
                return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, Guid.NewGuid()));
            if (RefuseCompletionsWith is { } code && create is { IsTask: false } && create.Columns.ContainsKey(CreateTaskHandler.TypeCodeColumn))
                return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.Refused, null, code));
            var id = Guid.NewGuid();
            return Task.FromResult(Rows.TryAdd(create.IntentKey, (id, route.RunId, create))
                ? new EngineEventCreateResult(EngineEventCreateOutcome.Created, id)
                : new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, Rows[create.IntentKey].Id));
        }

        public Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct) =>
            Task.FromResult(Rows.TryGetValue(intentKey, out var row) ? new EngineClaimHolder(row.Id, row.Run.ToString("D"), null) { Verified = !Unverified.Contains(intentKey), Resumable = !Unverified.Contains(intentKey) && !Changed.Contains(intentKey) } : null);

        public Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct) =>
            Task.FromResult(Rows.TryGetValue(intentKey, out var row) && row.Id == eventId && Rows.TryRemove(intentKey, out _));
    }
}
