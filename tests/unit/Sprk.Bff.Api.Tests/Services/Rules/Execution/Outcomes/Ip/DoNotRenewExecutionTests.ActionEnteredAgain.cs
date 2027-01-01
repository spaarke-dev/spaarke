using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Deletion;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Closures;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Deletion;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.AccessControl;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// Task 405an (owner 2026-12-27; uac-r2: the marks of deleted Actions stop only automatic repeats, never an Action a person enters again on purpose). A person deletes an
/// Action with everything under it and enters it again: a new id, the same right, type code and date. The real evaluation job, recorder, executor and claims, the real
/// delete read and marks, the real close, enqueuer and intakes, over one set of rows.
/// </summary>
public sealed partial class DoNotRenewExecutionTests
{
    private static readonly Guid EnteredAgain = Guid.Parse("405c0000-0000-4000-8000-000000000002");
    private static readonly Guid SecureTeam = Guid.Parse("405c0000-0000-4000-8000-0000000000bb");
    private static readonly string[] CodesOfADelete = ["deleted_by_person", "source_action_deleted", "mistake_after_delete"];

    [Fact(DisplayName = "405an (owner 2026-12-27) must-not-fire: an Action entered again with a new id, same right, type code and date as a deleted one, whose marks and completed run are stored, is evaluated and its Tasks are created")]
    public async Task AnActionEnteredAgain_IsEvaluated_AndItsTasksAreCreated()
    {
        var docket = await ReEntryDocket.CreateAsync(this);
        await docket.EvaluateTheFirstAsync();
        var firstRun = docket.Path.RunId;
        string[] made = [.. EveryMember().Order(StringComparer.Ordinal)];
        made.Should().Contain(["period:1", DueMember], "the premise");
        var madeAs = Choice(_world.Row(DueMember), EventStateColumns.StatusCode);
        var read = await docket.DeleteTheFirstWithAllUnderItAsync();
        read.Later.Should().BeEmpty();
        (await docket.ActionMarkAsync(EvaluationRig.ActionId)).Should().Be(ActionDeletedState.Found);
        (await docket.PeriodMarkAsync(1)).Should().Be(ActionDeletedState.Found);
        _world.Rows.Should().BeEmpty("the premise: nothing is left under the deleted Action");

        await docket.EnterAgainAndEvaluateAsync();

        docket.Path.RunId.Should().NotBe(firstRun);
        docket.Path.State.Status.Should().Be(RulesRunStatus.Completed);
        docket.Path.State.Execution!.State.Should().Be(nameof(PlanExecutionState.Executed));
        docket.Path.Rig.StoredState(firstRun).Status.Should().Be(RulesRunStatus.Completed, "the run of the deleted Action is left as it is");
        EveryMember().Order(StringComparer.Ordinal).Should().Equal(made);
        _world.Rows.Values.Should().OnlyContain(r => SourceOf(r) == EnteredAgain);
        Choice(_world.Row(DueMember), EventStateColumns.StatusCode).Should().Be(madeAs);
    }

    [Theory(DisplayName = "405an (owner 2026-12-27) must-not-fire: a renewal period raised under an Action entered again gets its claim beside the old period and outcome marks; its end records its Action and the next period follows; nothing answers with a code of the delete")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APeriodUnderAnActionEnteredAgain_IsRecorded_AndTheNextFollows(bool mistake)
    {
        var docket = await ReEntryDocket.CreateAsync(this);
        await docket.EvaluateTheFirstAsync();

        // Before the delete the period's outcome was recorded once. The switch was off then, so IP's row of the period is still open.
        docket.Options.Enabled = false;
        await docket.CloseAsync(DueMember);
        docket.Options.Enabled = true;
        _world.RenewalOf(1).Contains(IpRenewalDecisionRules.OutcomeColumn).Should().BeFalse("the premise");

        var read = await docket.DeleteTheFirstWithAllUnderItAsync();
        var oldOutcome = read.Later.Should().ContainSingle("the completion Action goes too").Which.Outcome!;
        (await docket.ActionMarkAsync(EvaluationRig.ActionId)).Should().Be(ActionDeletedState.Found);
        (await docket.OutcomeMarkAsync(oldOutcome)).Should().Be(ActionDeletedState.Found);
        (await docket.OutcomeMarkAsync(oldOutcome with { RunId = null })).Should().Be(ActionDeletedState.Found);
        (await docket.PeriodMarkAsync(1)).Should().Be(ActionDeletedState.Found);
        _world.Rows.Should().BeEmpty("the premise");

        await docket.EnterAgainAndEvaluateAsync();
        EveryMember().Should().Contain(["period:1", DueMember]);

        if (mistake)
            await docket.EndByAStatedMistakeAsync();
        else
            await docket.CloseAndRaiseAsync();

        var completion = _world.Rows.Values.Single(r => r.GetAttributeValue<string>(EngineEventColumns.IntentKey) == CompletionActionKey.For(Right, FeePaid, 1));
        SourceOf(completion).Should().Be(EnteredAgain);
        await docket.EvaluateTheCompletionAsync(completion);

        EveryMember().Should().Contain(["period:2", SecondDueMember]);
        SourceOf(_world.Row(SecondDueMember)).Should().Be(completion.Id);
        docket.Answers.Should().NotBeEmpty().And.OnlyContain(answer => !CodesOfADelete.Any(code => answer.Contains(code, StringComparison.Ordinal)));
        docket.Answers.Should().Equal(mistake
            ? ["evaluate: Completed", "state the mistake: Taken", "record the true outcome: Taken", "evaluate: Completed"]
            : ["evaluate: Completed", "close: Enqueued", "raise period 1: AlreadyRecorded", "evaluate: Completed"]);
    }

    [Fact(DisplayName = "405an (owner 2026-12-27) must-not-fire: when IP already holds the period as paid, the Action entered again gets the claim and no due Task, and IP's raise of the period records its Action beside the old marks; the next period follows")]
    public async Task APeriodIpHoldsAsPaid_IsRecordedByItsRaise_UnderAnActionEnteredAgain()
    {
        var docket = await ReEntryDocket.CreateAsync(this);
        await docket.EvaluateTheFirstAsync();
        await docket.CloseAsync(DueMember);
        var read = await docket.DeleteTheFirstWithAllUnderItAsync();
        var oldOutcome = read.Later.Should().ContainSingle().Which.Outcome!;
        (await docket.OutcomeMarkAsync(oldOutcome with { RunId = null })).Should().Be(ActionDeletedState.Found);
        (await docket.PeriodMarkAsync(1)).Should().Be(ActionDeletedState.Found);

        await docket.EnterAgainAndEvaluateAsync();
        EveryMember().Should().Contain("period:1").And.NotContain(DueMember, "IP's record of the period decides that, not a mark");
        docket.Path.State.Execution!.Intents!.Should().ContainSingle(i => i.State == nameof(IntentState.NotChosen)).Which.Code.Should().Be(ExecutorCodes.PeriodSettled);

        await docket.RaiseAsync();
        var completion = _world.Rows.Values.Single(r => r.GetAttributeValue<string>(EngineEventColumns.IntentKey) == CompletionActionKey.For(Right, FeePaid, 1));
        SourceOf(completion).Should().Be(EnteredAgain);
        await docket.EvaluateTheCompletionAsync(completion);

        SourceOf(_world.Row(SecondDueMember)).Should().Be(completion.Id);
        docket.Answers.Should().Equal("evaluate: Completed", "raise period 1: Enqueued", "evaluate: Completed");
    }

    [Theory(DisplayName = "Row 135: when the facts hold the period as paid too, as IP's rows give them, the Action entered again plans the next open period by itself, and IP's raise of the paid period adds no second Task")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnActionEnteredAgain_WhosePeriodIsPaid_PlansTheNextOneOnce(bool raisedToo)
    {
        var docket = await ReEntryDocket.CreateAsync(this);
        await docket.EvaluateTheFirstAsync();
        await docket.CloseAsync(DueMember);
        await docket.DeleteTheFirstWithAllUnderItAsync();
        docket.Path.ChangeFacts = (_, facts) => PaidUpTo(1, facts);

        await docket.EnterAgainAndEvaluateAsync();

        EveryMember().Should().Contain(["period:2", SecondDueMember]).And.NotContain(DueMember).And.NotContain("period:1");
        SourceOf(_world.Row(SecondDueMember)).Should().Be(EnteredAgain);
        if (!raisedToo)
            return;

        var before = EveryMember().Order(StringComparer.Ordinal).ToArray();
        await docket.RaiseAsync();
        docket.Answers.Should().Equal(["evaluate: Completed", "raise period 1: " + IpRenewalCompletionCodes.DeletedByPerson], "a final answer: IP does not send it again");
        EveryMember().Order(StringComparer.Ordinal).Should().Equal(before);
        EveryMember().Count(member => member == SecondDueMember).Should().Be(1);
        SourceOf(_world.Row(SecondDueMember)).Should().Be(EnteredAgain);
    }

    [Theory(DisplayName = "Row 135: an Action entered by hand on a right whose first periods were settled before plans the first period after them, and only that one; evaluating it again adds no second Task or claim")]
    [InlineData(IpFactCodes.OutcomePaid)]
    [InlineData(IpRenewalDecisionRules.OutcomeNotPayable)]
    public async Task AnActionOnARightWithSettledPeriods_PlansTheNextOneOnly(long second)
    {
        await StoredBeforeAsync(1, IpFactCodes.OutcomePaid);
        await StoredBeforeAsync(2, second);
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true, source: new IpFacts(_world).Resolver);

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);

        path.State.Status.Should().Be(RulesRunStatus.Completed);
        EveryMember().Should().BeEquivalentTo(["notice-before", "period:3", ThirdDueMember, OtherMember, "notice-after"], "the period's claim and Task, among the other rule's parts");
        _world.Renewals.Should().Be(3);
        var made = _world.Rows.Keys.ToList();

        await EvaluateAgainAsync(path);

        path.State.Status.Should().Be(RulesRunStatus.Completed);
        _world.Rows.Keys.Should().BeEquivalentTo(made);
        _world.Renewals.Should().Be(3);
    }

    [Theory(DisplayName = "Row 135: an Action entered by hand on a right whose latest recorded period is abandoned or not paid plans nothing")]
    [InlineData(IpFactCodes.OutcomeAbandoned, RulesRunStatus.Completed, "Abandoned")]
    [InlineData(IpFactCodes.OutcomeNotPaid, RulesRunStatus.CompletedWithDiagnostics, "MissingFact")] // IP's fact reader does not give a history that holds Not paid
    public async Task AnActionOnARightWhoseLatestRecordedPeriodWasNotPaid_PlansNothing(long second, RulesRunStatus status, string kind)
    {
        await StoredBeforeAsync(1, IpFactCodes.OutcomePaid);
        await StoredBeforeAsync(2, second);
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true, source: new IpFacts(_world).Resolver);

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);
        await EvaluateAgainAsync(path);

        path.State.Status.Should().Be(status);
        path.State.Diagnostics.Should().ContainSingle().Which.Kind.Should().Be(kind);
        path.Executed.Should().BeNull("the plan holds no intent");
        _world.Rows.Should().BeEmpty();
        _world.Renewals.Should().Be(2);
    }

    [Theory(DisplayName = "Row 135: a period whose own row is cancelled gets no claim and no Task and no later period is planned; the run shows it for a person, in both positions of the renewal switch")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnActionOnARightWhosePeriodIsCancelled_ShowsIt(bool switchedOn)
    {
        await StoredBeforeAsync(1, IpFactCodes.OutcomeCancelled);
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true, switchedOn: switchedOn, source: new IpFacts(_world).Resolver);

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);
        await EvaluateAgainAsync(path);

        path.State.Status.Should().Be(RulesRunStatus.CompletedWithDiagnostics);
        path.State.Diagnostics.Should().ContainSingle(d => d.Severity == RunDiagnosticSeverity.Review)
            .Which.Should().BeEquivalentTo(new RunDiagnostic(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review));
        EveryMember().Should().BeEquivalentTo(["notice-before", OtherMember, "notice-after"], "nothing of the period is claimed or created");
        _world.Renewals.Should().Be(1, "no period is raised after it");
    }

    /// <summary>After period 1's grace end (it is due 2026-12-13): the planner plans period 2.</summary>
    private static readonly DateTimeOffset PastTheFirstPeriod = new(2027, 7, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>After period 2's grace end (it is due 2030-12-13): the planner plans period 3.</summary>
    private static readonly DateTimeOffset PastTheSecondPeriod = new(2031, 7, 1, 12, 0, 0, TimeSpan.Zero);

    [Theory(DisplayName = "Row 135: once a cancelled period is past its grace end, the next one is not written: no claim, no IP row, no Task, and each run shows one review item, in both positions of the renewal switch")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThePeriodAfterACancelledOne_IsHeldBack(bool switchedOn)
    {
        await StoredBeforeAsync(1, IpFactCodes.OutcomeCancelled);
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true, switchedOn: switchedOn, source: new IpFacts(_world).Resolver);
        path.Rig.Time.SetUtcNow(PastTheFirstPeriod);

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);
        HeldByCancelled(path, "period:2", 1);
        await EvaluateAgainAsync(path);

        HeldByCancelled(path, "period:2", 1);
        EveryMember().Should().BeEquivalentTo(["notice-before", OtherMember, "notice-after"], "nothing of the period is claimed or created");
        _world.Renewals.Should().Be(1, "no IP row of the next period");
    }

    [Theory(DisplayName = "Row 135: the next period that is already open beside a cancelled one gets no claim and no Task, in both positions of the renewal switch")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnOpenPeriodAfterACancelledOne_IsHeldBack(bool switchedOn)
    {
        await StoredBeforeAsync(1, IpFactCodes.OutcomeCancelled);
        await StoredBeforeAsync(2, outcome: null);
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true, switchedOn: switchedOn, source: new IpFacts(_world).Resolver);

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);

        HeldByCancelled(path, "period:2", 1);
        EveryMember().Should().BeEquivalentTo(["notice-before", OtherMember, "notice-after"]);
        _world.Renewals.Should().Be(2);
    }

    [Theory(DisplayName = "Row 135: on a reinstated right with nothing recorded above its limit, a cancelled period above the limit holds the next one back; one at or below the limit holds nothing back")]
    [InlineData(1, true, true)]
    [InlineData(1, false, true)]
    [InlineData(2, true, false)]
    [InlineData(2, false, false)]
    public async Task ACancelledPeriodOfAReinstatedRight_HoldsBackAboveTheLimitOnly(int limit, bool switchedOn, bool heldBack)
    {
        await StoredBeforeAsync(2, IpFactCodes.OutcomeCancelled);
        var facts = new IpFacts(_world) { LapsedPeriod = limit };
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true, switchedOn: switchedOn, source: facts.Resolver);
        path.Rig.Time.SetUtcNow(PastTheSecondPeriod);

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);

        if (heldBack)
        {
            HeldByCancelled(path, "period:3", 2);
            EveryMember().Should().BeEquivalentTo(["notice-before", OtherMember, "notice-after"]);
            _world.Renewals.Should().Be(1);
        }
        else
        {
            path.State.Status.Should().Be(RulesRunStatus.Completed);
            EveryMember().Should().Contain(ThirdDueMember);
            _world.Renewals.Should().Be(switchedOn ? 2 : 1, "with the switch off no period is raised");
        }
    }

    [Theory(DisplayName = "Row 135: once the cancelled row is corrected (paid, not payable, or cleared), the next evaluation plans normally")]
    [InlineData(IpFactCodes.OutcomePaid, "period:2")]
    [InlineData(IpRenewalDecisionRules.OutcomeNotPayable, "period:2")]
    [InlineData(null, "period:1")]
    public async Task ACorrectedCancelledRow_HoldsNothingBack(long? corrected, string planned)
    {
        await StoredBeforeAsync(1, IpFactCodes.OutcomeCancelled);
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true, source: new IpFacts(_world).Resolver);
        path.Rig.Time.SetUtcNow(PastTheFirstPeriod);
        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);
        EveryMember().Should().NotContain(["period:1", "period:2"], "the test's premise");

        var row = _world.RenewalOf(1);
        row[IpRenewalDecisionRules.OutcomeColumn] = corrected is { } outcome ? new OptionSetValue((int)outcome) : null;
        if (corrected == IpFactCodes.OutcomePaid)
            row[IpRenewalDecisionRules.PaidOnColumn] = new DateTime(2027, 1, 5);
        await EvaluateAgainAsync(path);

        path.State.Diagnostics.Should().NotContain(d => d.Severity == RunDiagnosticSeverity.Review);
        EveryMember().Should().Contain(planned);
    }

    [Fact(DisplayName = "Row 135: a cancelled row above the planned period changes nothing")]
    public async Task ACancelledRowAboveThePlannedPeriod_ChangesNothing()
    {
        await StoredBeforeAsync(2, IpFactCodes.OutcomeCancelled);
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true, source: new IpFacts(_world).Resolver);

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);

        path.State.Status.Should().Be(RulesRunStatus.Completed);
        EveryMember().Should().Contain(["period:1", DueMember]);
    }

    [Theory(DisplayName = "Row 135: a cancelled period before a paid or not payable one holds nothing back: the period after it is planned")]
    [InlineData(IpFactCodes.OutcomePaid)]
    [InlineData(IpRenewalDecisionRules.OutcomeNotPayable)]
    public async Task ACancelledPeriodBeforeAPaidOne_IsPassed(long later)
    {
        await StoredBeforeAsync(1, IpFactCodes.OutcomeCancelled);
        await StoredBeforeAsync(2, later);
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true, source: new IpFacts(_world).Resolver);

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);

        path.State.Status.Should().Be(RulesRunStatus.Completed);
        EveryMember().Should().BeEquivalentTo(["notice-before", "period:3", ThirdDueMember, OtherMember, "notice-after"]);
        _world.Renewals.Should().Be(3);
    }

    [Theory(DisplayName = "Row 135: a cancelled row over periods 1 to 3 holds period 3 back although period 2 is paid; one over 1 to 2 does not")]
    [InlineData(3, true)]
    [InlineData(2, false)]
    public async Task ACancelledRowOverSeveralPeriods_HoldsBackThroughItsLast(int covered, bool heldBack)
    {
        await StoredBeforeAsync(1, IpFactCodes.OutcomeCancelled);
        _world.RenewalOf(1)[IpRenewalPeriodWriter.PeriodsCoveredColumn] = covered;
        await StoredBeforeAsync(2, IpFactCodes.OutcomePaid);
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true, source: new IpFacts(_world).Resolver);

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);

        if (heldBack)
            HeldByCancelled(path, "period:3", 1);
        EveryMember().Contains("period:3").Should().Be(!heldBack);
        _world.Renewals.Should().Be(heldBack ? 2 : 3);
    }

    /// <summary>The same Action in a run of its own.</summary>
    private static async Task EvaluateAgainAsync(JobPath path)
    {
        var again = EvaluateActionJobHandler.CreateJob(new EvaluateActionPayload(EvaluationRig.ActionId, Right, PassKey: "again"), "corr-row135");
        (await path.DeliverAsync(1, again)).Outcome.Status.Should().Be(JobStatus.Completed);
        path.Rig.Rows.Runs.Should().HaveCount(2, "the test's premise: a second run");
    }

    /// <summary>A period's row as IP holds it before any evaluation: the application's own, with its outcome.</summary>
    private Task StoredBeforeAsync(int period, long? outcome)
    {
        var row = new Entity(IpRenewalPeriodWriter.Table, IpRenewalRowId.RowIdOf(Right, designItemId: null, period))
        {
            [IpRenewalPeriodWriter.RightColumn] = new EntityReference(IpRenewalPeriodWriter.RightTable, Right),
            [IpRenewalPeriodWriter.PeriodColumn] = period,
            [IpRenewalDecisionRules.OutcomeColumn] = outcome is { } value ? new OptionSetValue((int)value) : null,
        };
        if (outcome == IpFactCodes.OutcomePaid)
            row[IpRenewalDecisionRules.PaidOnColumn] = new DateTime(2024, 1, period);
        if (outcome == IpFactCodes.OutcomeAbandoned)
        {
            row[IpRenewalDecisionRules.DecisionColumn] = new OptionSetValue((int)IpRenewalDecisionRules.DecisionAbandon);
            row[IpRenewalDecisionRules.DecisionActorColumn] = new OptionSetValue((int)IpRenewalDecisionRules.ActorUser);
        }

        return _world.Entities.Object.ExecuteTransactionAsync([new Microsoft.Xrm.Sdk.Messages.CreateRequest { Target = row }], CancellationToken.None);
    }

    /// <summary>The run's one review item: <paramref name="period"/> is held back by the cancelled row of period <paramref name="cancelled"/>.</summary>
    private static void HeldByCancelled(JobPath path, string period, int cancelled)
    {
        path.State.Status.Should().Be(RulesRunStatus.CompletedWithDiagnostics);
        var review = path.State.Diagnostics.Should().ContainSingle(d => d.Severity == RunDiagnosticSeverity.Review).Subject;
        (review.Kind, review.MemberKey, review.Code).Should().Be((RunDiagnostics.RenewalPeriodReviewKind, period, ExecutorCodes.NeighbourOutcomeUnknown));
        review.RowIds.Should().Equal(IpRenewalRowId.RowIdOf(Right, designItemId: null, cancelled));
    }

    /// <summary>The member keys of every row the world holds (an Action has none).</summary>
    private IEnumerable<string> EveryMember() => _world.Rows.Values.Select(MemberOf).OfType<string>();

    private static Guid? SourceOf(Entity row) => row.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction)?.Id;

    /// <summary>
    /// One set of rows for the evaluation, the close, the intakes and the delete: every <c>sprk_event</c> row is the same object in the world (claims and creates), the
    /// evaluation rig (Actions, runs and marks) and the closure rig; a mark is read by all of them.
    /// </summary>
    private sealed class ReEntryDocket
    {
        private readonly World _world;
        private readonly ClosureTestRig _close;
        private readonly IOptions<IpRenewalsOptions> _options;
        private readonly Spaarke.Rules.Bundles.ReleaseBundleContent _content;

        private ReEntryDocket(World world, JobPath path, ClosureTestRig close, IOptions<IpRenewalsOptions> options, Spaarke.Rules.Bundles.ReleaseBundleContent content)
        {
            _world = world;
            Path = path;
            _close = close;
            _options = options;
            _content = content;
        }

        public JobPath Path { get; }

        public IpRenewalsOptions Options => _options.Value;

        /// <summary>What the evaluation of the entered Action and every step after it answered.</summary>
        public List<string> Answers { get; } = [];

        private RunRowsFake Events => Path.Rig.Rows;

        public static async Task<ReEntryDocket> CreateAsync(DoNotRenewExecutionTests test)
        {
            var world = test._world;
            var path = await JobPath.CreateAsync(test, doNotRenew: false, realInputs: true);
            var events = path.Rig.Rows;
            events.Identity = App;
            world.Entities.Setup(e => e.RetrieveAsync(EngineEventColumns.Table, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns((string table, Guid id, string[] columns, CancellationToken ct) => events.Service.RetrieveAsync(table, id, columns, ct));

            // What the delete's read asks beyond reads by id.
            events.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "businessunit" || q.EntityName == "team"), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression q, CancellationToken _) => new EntityCollection([new Entity(q.EntityName, SecureTeam)]));
            events.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == RunRecorder.RunEntity && !RunRowsFake.IsTaskChoiceRead(q)), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression q, CancellationToken _) =>
                    new EntityCollection(events.Rows.Values.Where(r => r.LogicalName == RunRecorder.RunEntity && DeletionDocket.Matches(r, q.Criteria)).ToList()));
            events.Mock.Setup(e => e.RetrieveMultipleAsync(
                    It.Is<QueryExpression>(q => q.EntityName == EngineEventColumns.Table && q.Criteria.Conditions.Any(c => c.AttributeName == EngineEventColumns.SourceAction)),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression q, CancellationToken _) => new EntityCollection(events.Rows.Values
                    .Where(r => r.LogicalName == EngineEventColumns.Table && SourceOf(r) is { } source && q.Criteria.Conditions.Single().Values.Contains(source)).ToList()));

            var options = Microsoft.Extensions.Options.Options.Create(new IpRenewalsOptions { Enabled = true });
            var close = CloseRig(world, path, options);

            // The close and the intakes find an Action's evaluation run where the evaluation stored it: a person's Action's right is read from it.
            close.Dataverse.Setup(d => d.RetrieveMultipleAsync(
                    It.Is<QueryExpression>(q => q.EntityName == RunRecorder.RunEntity && q.Criteria.Conditions.Any(c => c.AttributeName == RunRecorder.PayloadColumn)),
                    It.IsAny<CancellationToken>()))
                .Returns((QueryExpression q, CancellationToken ct) => events.Service.RetrieveMultipleAsync(q, ct));

            // The completion Actions that were kept when their source Action was deleted, asked for when a period has no claim.
            close.Dataverse.Setup(d => d.RetrieveMultipleAsync(
                    It.Is<QueryExpression>(q => q.EntityName == EngineEventColumns.Table
                        && q.Criteria.Conditions.Any(c => c.AttributeName == EngineEventColumns.SourceAction && c.Operator == ConditionOperator.Null)),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression q, CancellationToken _) =>
                    new EntityCollection(events.Rows.Values.Where(r => r.LogicalName == EngineEventColumns.Table
                        && r.GetAttributeValue<EntityReference>(EngineEventColumns.EngineRight)?.Id == Right && SourceOf(r) is null && MemberOf(r) is null).ToList()));
            var content = (await path.Rig.Store.Store.LoadCurrentAsync(
                EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, CancellationToken.None)).Index!.Content;
            return new ReEntryDocket(world, path, close, options, content);
        }

        public async Task EvaluateTheFirstAsync()
        {
            (await Path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);
            Share();
            Path.Rig.Time.SetUtcNow(new DateTimeOffset(2027, 1, 20, 12, 0, 0, TimeSpan.Zero));
        }

        /// <summary>A new Action on the same right, with the deleted one's type code and date, and its evaluation.</summary>
        public async Task EnterAgainAndEvaluateAsync()
        {
            Events.AddAction(EnteredAgain, "US.PAT.GRANTED", new DateTime(Grant.Year, Grant.Month, Grant.Day));
            Events.LinkRight(EnteredAgain, Right);
            _close.Rows[EnteredAgain] = Events.Rows[EnteredAgain];
            await EvaluateAsync(EvaluateActionJobHandler.CreateJob(new EvaluateActionPayload(EnteredAgain, Right), "corr-405an"));
        }

        public async Task EvaluateTheCompletionAsync(Entity completion)
        {
            var job = _close.Submitted.Should().ContainSingle().Subject;
            RenewalReleaseTestData.PayloadOf(job).ActionEventId.Should().Be(completion.Id);
            Path.ChangeFacts = (_, facts) => PaidUpTo(1, facts);
            await EvaluateAsync(job);
        }

        /// <summary>The first Action with its later Actions, their rows and their marks, as the delete's own transaction does it. Nothing submitted before it is kept.</summary>
        public async Task<ActionDeletionRead> DeleteTheFirstWithAllUnderItAsync()
        {
            var deletion = new ActionDeletion(Events.Service, new ConfigurationBuilder().Build(), Path.Rig.Time, NullLogger<ActionDeletion>.Instance);
            var read = await deletion.ReadAsync(EvaluationRig.ActionId, CancellationToken.None);
            read.State.Should().Be(ActionDeletionReadState.Read, read.Code);
            var prepared = await deletion.PrepareAsync(read, ActionDeletionChoice.AllActions, Person, CancellationToken.None);

            foreach (var mark in prepared.Parts!.SelectMany(p => p.Requests).Select(r => r.Target))
            {
                mark["createdby"] = mark["modifiedby"] = new EntityReference("systemuser", App);
                mark.RowVersion = "1";
                Events.Rows.TryAdd(mark.Id, mark).Should().BeTrue();
                _close.ConfirmRuns.Add(mark.Id, mark);
            }

            foreach (var node in read.Later.Append(read.Chosen!))
            {
                foreach (var id in node.Rows.Select(r => r.Id).Append(node.Id))
                {
                    Events.Rows.TryRemove(id, out _);
                    _close.Rows.TryRemove(id, out _);
                    _world.Rows.Remove(id);
                }
            }

            _close.Submitted.Clear();
            Answers.Clear();
            return read;
        }

        public async Task<ActionDeletedState> ActionMarkAsync(Guid action) =>
            (await RunRecorder.ReadDeletedActionsAsync(Events.Service, [action], CancellationToken.None))[action].State;

        /// <summary>Asked of the store the close and the intakes read.</summary>
        public async Task<ActionDeletedState> OutcomeMarkAsync(ActionDeletionOutcome outcome) =>
            (await RunRecorder.ReadDeletedOutcomeAsync(_close.Dataverse.Object, outcome, CancellationToken.None)).State;

        public async Task<ActionDeletedState> PeriodMarkAsync(int period) =>
            (await RunRecorder.ReadDeletedPeriodAsync(_close.Dataverse.Object, Right, period, CancellationToken.None)).State;

        public async Task CloseAsync(string member)
        {
            var closed = await _close.Service(release: ClosureRelease.From(_content), creator: _world).CloseAsync(
                _world.Row(member).Id, new TaskCloseRequest(nameof(ContentCompletionOutcome.Completed), Right, new DateOnly(2027, 1, 20)), _close.Caller(), bulk: false,
                "corr-405an", CancellationToken.None);
            Answers.Add($"close: {closed.Refusal?.ErrorCode ?? closed.Value!.Completion}");
            Share();
        }

        /// <summary>A person closes the period's due Task, and IP raises the period it then holds as paid.</summary>
        public async Task CloseAndRaiseAsync()
        {
            await CloseAsync(DueMember);
            await RaiseAsync();
        }

        /// <summary>IP raises period 1 as paid.</summary>
        public async Task RaiseAsync()
        {
            var raised = await Intake(MistakeRecords.None()).RaiseAsync(
                new IpRenewalCompletion("1.6.0", IpRenewalRowId.RowIdOf(Right, null, 1), Right, null, 1, IpRenewalOutcomeKind.Completed, "PAID", new LocalDate(2027, 1, 20),
                    "USER", null, Instant.FromUtc(2027, 1, 20, 12, 0)), "corr-405an", CancellationToken.None);
            Answers.Add($"raise period 1: {raised.Code ?? raised.State.ToString()}");
            Share();
        }

        /// <summary>The period ends by another channel, a person states that it was closed by mistake and then records that it was paid.</summary>
        public async Task EndByAStatedMistakeAsync()
        {
            _close.Dataverse.Setup(d => d.RetrieveAsync("sprk_ipright", Right, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(new Entity("sprk_ipright", Right));
            var renewal = _world.RenewalOf(1);
            renewal[IpRenewalDecisionRules.OutcomeColumn] = new OptionSetValue((int)IpFactCodes.OutcomePaidOtherChannel);
            renewal[IpRenewalDecisionRules.DecidedOnColumn] = new DateTime(2027, 1, 18, 14, 30, 0, DateTimeKind.Utc);
            var records = new MistakeRecords(() => [renewal]);
            var notices = Notices();
            var correction = new IpRenewalCorrectionIntake(_close.Dataverse.Object, records.Statements(), notices, Actions(), Intake(records.Statements()), _options,
                Path.Rig.Time, NullLogger<IpRenewalCorrectionIntake>.Instance);

            var statement = records.State(renewal, createdOn: "2027-01-19");
            var raise = new IpClosedByMistakeRaise("1.9.0", statement.RenewalId, Right, null, 1, statement.RecordId, StatementId: null, OutcomeCode: null,
                new DateOnly(2027, 1, 31), new DateOnly(2027, 7, 31), new DateTimeOffset(2027, 1, 19, 9, 0, 0, TimeSpan.Zero));
            var stated = await correction.RaiseAsync(raise, "corr-405an", CancellationToken.None);
            Answers.Add($"state the mistake: {stated.Code ?? stated.State.ToString()}");

            var answer = records.Settle(renewal, statement, IpRenewalDecisionKey.OutcomePaid, at: "2027-01-20T10:00:00Z");
            var settled = await correction.RaiseAsync(
                raise with { DecisionRecordId = answer, StatementId = statement.RecordId, OutcomeCode = IpRenewalDecisionKey.OutcomePaid }, "corr-405an", CancellationToken.None);
            Answers.Add($"record the true outcome: {settled.Code ?? settled.State.ToString()}");
            Share();
        }

        /// <summary>The real notice over the same rows, able to make the statement's Task.</summary>
        private RightNotice Notices()
        {
            var access = new MissWorld().Access();
            var scopes = new ServiceCollection().AddScoped<NotificationRecipientAccess>(_ => access).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
            return new RightNotice(_close.Dataverse.Object, _world, _close.Writer(), new ReleaseRulesReader(null!, null!, NullLogger<ReleaseRulesReader>.Instance),
                AssignedAccessTestDoubles.Representation(new AssignedAccessTestDoubles.FakeAssignedAccessStore(), Mock.Of<IContactIdentityStore>()), scopes,
                NullLogger<RightNotice>.Instance)
            {
                Kinds = RightNoticeKinds.Declared,
                ReleaseSource = _ => Task.FromResult(RightNoticeSamples.InForce.Value),
            };
        }

        private CompletionActionEnqueuer Actions() => new(_close.Dataverse.Object, _world, _close.Jobs.Object,
            new ReleaseRulesReader(null!, null!, NullLogger<ReleaseRulesReader>.Instance), TrustedRightTestSupport.Over(_close.Dataverse.Object),
            _close.Runs(), NullLogger<CompletionActionEnqueuer>.Instance)
        {
            ReleaseSource = (_, _) => Task.FromResult(new ReleaseContentRead(ReleaseContentState.Found, _content)),
        };

        private IpRenewalCompletionIntake Intake(RenewalMistakeStatements statements) => new(
            _close.Dataverse.Object, _close.Writer(), Actions(), statements, RightNoticeSamples.EndsOnly(_close.Dataverse.Object, _close.Writer()), _options,
            NullLogger<IpRenewalCompletionIntake>.Instance);

        private async Task EvaluateAsync(JobContract job)
        {
            var outcome = (await Path.DeliverAsync(1, job)).Outcome;
            Answers.Add($"evaluate: {outcome.ErrorMessage ?? outcome.Status.ToString()}");
            Share();
        }

        /// <summary>What one step wrote is what the next one reads.</summary>
        private void Share()
        {
            foreach (var row in _world.Rows.Values.Where(r => !Events.Rows.ContainsKey(r.Id)).ToList())
            {
                AsRead(row, Path.Rig.Time.GetUtcNow().UtcDateTime);
                Events.Rows[row.Id] = _close.Rows[row.Id] = row;
                Events.Versions[row.Id] = 1;
            }

            if (Events.Rows.TryGetValue(EvaluationRig.ActionId, out var first))
                _close.Rows[EvaluationRig.ActionId] = first;
        }
    }
}
