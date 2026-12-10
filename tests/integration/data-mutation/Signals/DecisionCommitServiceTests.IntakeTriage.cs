using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Api.Signals;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;

/// <summary>
/// spaarke-intake-pipeline-r1 task 016 (owner decision 2026-11-28, ontology-r1 guidance): an intake triage item, one whose plan offers
/// <c>complete-triage</c>, is committed through the same route as an intake approval and under the same ONE rule
/// (<see cref="DecisionActionCatalog.IsIntakeDecisionPlan"/>): never dismissed, never in Also resolve either way. complete-triage does
/// NOT resolve its Signal (<c>ResolvesSignal = false</c>): the commit records the review as a non-resolving one, so the Signal stays
/// Acknowledged and linked to its Decision Record until the re-evaluation closes it ConditionCleared
/// (<c>SignalReevaluationJobTests.IntakeTriage</c>). A preflight refusal (not claimed, not the claimer, not in Needs triage) is refused
/// before anything is written.
/// </summary>
public sealed partial class DecisionCommitServiceTests
{
    private static readonly Guid TriageVersion = Guid.Parse("c0430000-0000-4000-8000-000000000e11");
    private const string TriagePlan = "{\"actions\":[\"complete-triage\"],\"nextSteps\":[]}";

    private static Rig TriageRig(bool primaryIsTriage = true)
    {
        var rig = IntakeRig(primaryIsIntake: false);
        rig.Entities.Setup(e => e.RetrieveAsync("sprk_policyversion", TriageVersion, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_policyversion", TriageVersion) { ["sprk_decisionplan"] = TriagePlan });
        if (primaryIsTriage)
            rig.AddSignal(Primary, DecisionLane.Decide, Matter, TriageVersion, subjectEntity: "sprk_servicerequest", subjectId: IntakeRequest);
        return rig;
    }

    private static DecisionReview TriageReview(IReadOnlyList<Guid>? also = null) =>
        new()
        {
            ReviewId = Guid.NewGuid(),
            Confirmed = true,
            AlsoResolve = also,
            Actions = [Take("complete-triage")],
            Because = "Triaged the request",
        };

    [Fact]
    public async Task Task016_CompletingTriage_RunsTheExecutor_RecordsAJudgement_AndLeavesTheItemAcknowledgedAndLinked_NotActed()
    {
        var rig = TriageRig();

        var result = await rig.CommitAsync(TriageReview());

        result.Status.Should().Be(DecisionCommitStatus.Recorded, result.ReasonCode);
        rig.Log.Should().Contain("preflight:complete-triage").And.Contain("execute:complete-triage");
        rig.Records.Should().ContainSingle();
        rig.Record.GetAttributeValue<OptionSetValue>("sprk_recordclass").Value.Should().Be((int)RecordedDecisionClass.Judgement);
        rig.Status(Primary).Should().Be(SignalWriter.SignalStatusAcknowledged,
            "complete-triage resolves no Signal: the re-evaluation closes it ConditionCleared once the request left Needs triage");
        rig.Resolution(Primary).Should().BeNull("never Acted, so a later Needs triage raises a new item");
        rig.LinkedRecord(Primary).Should().Be(RecordId);
        result.Signals.Single().State.Should().Be("InquirySent", "the commit's non-resolving outcome (no new resolution kind)");
    }

    [Fact]
    public async Task Task016_AReEvaluationThatWasNotQueued_IsReportedAsAWarning_AndTheReviewStillRecords()
    {
        var route = await TriageRoute.CreateAsync();
        route.QueueAnswer = false;

        var result = await route.Rig.CommitAsync(TriageReview());

        result.Status.Should().Be(DecisionCommitStatus.Recorded, result.ReasonCode);
        result.Warnings.Should().Contain(DecisionCommitFollowUps.IntakeTriageNotQueuedWarning);
        route.Rig.Status(Primary).Should().Be(SignalWriter.SignalStatusAcknowledged, "the nightly pass closes it instead");
    }

    // ── Review findings 1 and 2: the REAL complete-triage executor over the intake test bed, through the commit route ─────────

    [Fact]
    public async Task Task016_TheRealExecutor_TheReEvaluationIsQueuedAfterTheSignalIsLinked_SoItClosesConditionCleared_WithNoClosedDuringReview()
    {
        var route = await TriageRoute.CreateAsync();

        var result = await route.Rig.CommitAsync(TriageReview());

        result.Status.Should().Be(DecisionCommitStatus.Recorded, result.ReasonCode);
        result.Warnings.Should().NotContain("closed_during_review", "the re-evaluation ran after step 6 linked the item, not before");
        route.Triggers.Should().ContainSingle().Which.Should().Be(
            (SignalTriggerKind.IntakeNeedsTriage, IntakeRunTestBed.RequestId, IntakeRunTestBed.RequestId, (Guid?)RecordId));
        route.Rig.Records.Should().ContainSingle();
        route.Rig.LinkedRecord(Primary).Should().Be(RecordId);
        route.Rig.Status(Primary).Should().Be(Resolved);
        route.Rig.Resolution(Primary).Should().Be(SignalWriter.ResolutionConditionCleared);
        route.Bed.Run.RequestStage().Should().Be(Sprk.Bff.Api.Services.Intake.IntakeRequestStages.InReview);
    }

    [Fact]
    public async Task Task016_TheRealExecutor_AStageWriteThatLandsAndThenTimesOut_IsRecorded_Linked_AndTriggeredOnce()
    {
        var route = await TriageRoute.CreateAsync();
        var faulted = 0;
        route.Bed.Run.Dataverse.TransactionFaultAfterCommit = () => Interlocked.Exchange(ref faulted, 1) == 0 ? new TimeoutException("no answer") : null;
        var review = TriageReview();

        var result = await route.Rig.CommitAsync(review);

        faulted.Should().Be(1, "the stage write committed and then timed out");
        result.Status.Should().Be(DecisionCommitStatus.Recorded, result.ReasonCode);
        route.Rig.Records.Should().ContainSingle();
        route.Rig.LinkedRecord(Primary).Should().Be(RecordId);
        route.Triggers.Should().ContainSingle();

        // The same review again (a client retry after the timeout reached it): the stored outcome, nothing written or sent again.
        var writes = route.Bed.Run.Dataverse.Writes.Count;
        var again = await route.Rig.CommitAsync(review);

        again.Status.Should().Be(DecisionCommitStatus.Recorded, again.ReasonCode);
        route.Rig.Records.Should().ContainSingle();
        route.Bed.WritesSince(writes).Should().BeEmpty();
        route.Triggers.Should().ContainSingle();
    }

    [Fact]
    public async Task Task016_TheRealExecutor_ARecordThatFailsAfterTheStageWriteLanded_StillQueuesTheReEvaluation_FromTheFailurePath()
    {
        var route = await TriageRoute.CreateAsync();
        route.Rig.FailRecordWith = new TimeoutException("no answer");

        var result = await route.Rig.CommitAsync(TriageReview());

        result.Status.Should().Be(DecisionCommitStatus.Failed);
        route.Rig.Records.Should().BeEmpty();
        route.Bed.Run.RequestStage().Should().Be(Sprk.Bff.Api.Services.Intake.IntakeRequestStages.InReview, "the stage write landed");
        route.Triggers.Should().ContainSingle().Which.Kind.Should().Be(SignalTriggerKind.IntakeNeedsTriage,
            "the triage is done, so its item is cleared now rather than at the nightly pass");
        route.Rig.Status(Primary).Should().Be(Resolved);
        route.Rig.Resolution(Primary).Should().Be(SignalWriter.ResolutionConditionCleared);
    }

    /// <summary>
    /// The commit rig over the REAL <see cref="CompleteTriageExecutor"/> and the intake test bed (a request the real orchestrator left in
    /// Needs triage, claimed by Alice), with the REAL <see cref="DecisionCommitFollowUps"/> over a scripted trigger. The trigger stands in
    /// for the re-evaluation: when it is sent for a request that has left Needs triage, it closes the item ConditionCleared, as
    /// <c>SignalReevaluationJob</c> does; it records whether the item was already linked to the record when it ran.
    /// </summary>
    private sealed class TriageRoute
    {
        public required Rig Rig { get; init; }

        public required Sprk.Bff.Api.Tests.Integration.DataMutation.Intake.IntakeApprovalTestBed Bed { get; init; }

        public List<(SignalTriggerKind Kind, Guid Subject, Guid Source, Guid? LinkedWhenSent)> Triggers { get; } = new();

        public bool QueueAnswer { get; set; } = true;

        public static async Task<TriageRoute> CreateAsync()
        {
            var bed = await new Sprk.Bff.Api.Tests.Integration.DataMutation.Intake.IntakeApprovalTestBed().NeedsTriageAsync();
            var alice = Sprk.Bff.Api.Tests.Integration.DataMutation.Intake.IntakeApprovalTestBed.Alice;
            bed.SetClaimer(alice.ContactId);
            bed.Run.Triggers.Clear();
            // The commit route's caller carries "caller-token"; the bed answers it as Alice.
            bed.Probe.Setup(p => p.GetCallerSystemUserIdAsync("caller-token", It.IsAny<CancellationToken>())).ReturnsAsync(alice.UserId);

            var rig = TriageRig(primaryIsTriage: false);
            rig.AddSignal(Primary, DecisionLane.Decide, Matter, TriageVersion, subjectEntity: "sprk_servicerequest", subjectId: IntakeRunTestBed.RequestId);
            rig.RealExecutors = [new CompleteTriageExecutor(bed.Service())];
            var route = new TriageRoute { Rig = rig, Bed = bed };

            var jobs = new Mock<JobSubmissionService>(MockBehavior.Loose, Options.Create(new ServiceBusOptions { QueueName = "test" }),
                NullLogger<JobSubmissionService>.Instance, new Mock<ServiceBusClient>().Object);
            var trigger = new Mock<SignalEvaluationTrigger>(jobs.Object, NullLogger<SignalEvaluationTrigger>.Instance) { CallBase = false };
            trigger.Setup(t => t.EnqueueAsync(It.IsAny<SignalTriggerKind>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Guid>(),
                    It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .Returns((SignalTriggerKind kind, string _, Guid subject, Guid source, string? _, CancellationToken _) =>
                {
                    route.Triggers.Add((kind, subject, source, rig.LinkedRecord(Primary)));
                    if (route.QueueAnswer && kind == SignalTriggerKind.IntakeNeedsTriage && subject == IntakeRunTestBed.RequestId
                        && bed.Run.RequestStage() != Sprk.Bff.Api.Services.Intake.IntakeRequestStages.NeedsTriage)
                        CloseByTheSystem(rig, TimeSpan.FromSeconds(1));
                    return Task.FromResult(route.QueueAnswer);
                });
            var suppression = new SignalSuppressionService(rig.Entities.Object, rig.WriterClient(), rig.Clock, new ConfigurationBuilder().Build(),
                new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), NullLogger<SignalSuppressionService>.Instance);
            var followUps = new DecisionCommitFollowUps(trigger.Object, suppression, rig.Entities.Object, NullLogger<DecisionCommitFollowUps>.Instance);
            rig.FollowUps.Setup(f => f.AfterRecordedAsync(It.IsAny<Guid?>(), It.IsAny<IReadOnlyList<DecisionCommitStep>>(),
                    It.IsAny<IReadOnlyList<DecisionCommitService.SignalRow>>(), It.IsAny<CancellationToken>()))
                .Returns((Guid? matter, IReadOnlyList<DecisionCommitStep> executed, IReadOnlyList<DecisionCommitService.SignalRow> dismissed, CancellationToken ct) =>
                    followUps.AfterRecordedAsync(matter, executed, dismissed, ct));
            rig.FollowUps.Setup(f => f.AfterFailedCommitAsync(It.IsAny<Guid?>(), It.IsAny<IReadOnlyList<DecisionCommitStep>>(), It.IsAny<CancellationToken>()))
                .Returns((Guid? matter, IReadOnlyList<DecisionCommitStep> executed, CancellationToken ct) => followUps.AfterFailedCommitAsync(matter, executed, ct));
            return route;
        }
    }

    [Fact]
    public async Task Task016_ATriageItem_IsNeverDismissed_RefusedBeforeAnyWrite()
    {
        var rig = TriageRig();
        var dismissal = new DecisionReview
        {
            ReviewId = Guid.NewGuid(),
            Confirmed = true,
            Actions = [Skip("complete-triage")],
            Dismissal = new DecisionReviewDismissal { Code = "not-material" },
        };

        var result = await rig.CommitAsync(dismissal);

        result.Status.Should().Be(DecisionCommitStatus.Refused);
        result.ReasonCode.Should().Be(DecisionCommitReasons.DismissalNotAllowed);
        AssertNothingRanOrWasWritten(rig, "a triage item is completed, never dismissed");
    }

    [Fact]
    public async Task Task016_ATriageItem_ResolvesNoOtherItem()
    {
        var rig = TriageRig();
        rig.AddSignal(Second, DecisionLane.Decide, Matter, PathB);

        var result = await rig.CommitAsync(TriageReview(also: [Second]));

        result.Status.Should().Be(DecisionCommitStatus.Refused);
        result.ReasonCode.Should().Be(DecisionCommitReasons.AlsoResolveNotAllowed);
        AssertNothingRanOrWasWritten(rig, "a triage item is decided on its own");
        rig.Status(Second).Should().Be(Open);
    }

    [Fact]
    public async Task Task016_NoOtherDecision_ResolvesATriageItem()
    {
        var rig = TriageRig(primaryIsTriage: false);
        rig.AddSignal(Second, DecisionLane.Decide, Matter, TriageVersion, subjectEntity: "sprk_servicerequest", subjectId: IntakeRequest);

        var result = await rig.CommitAsync(PathBReview(also: [Second]));

        result.Status.Should().Be(DecisionCommitStatus.Refused);
        result.ReasonCode.Should().Be(DecisionCommitReasons.AlsoResolveNotAllowed);
        AssertNothingRanOrWasWritten(rig, "a triage item in Also resolve refuses the whole review");
        rig.Status(Second).Should().Be(Open);
    }

    [Theory]
    [InlineData(DecisionActionReasons.InvalidState, DecisionCommitStatus.Refused)] // not claimed, not in Needs triage, already completed
    [InlineData(DecisionActionReasons.NotAuthorized, DecisionCommitStatus.Forbidden)] // not the claimer, not in the owning team
    public async Task Task016_APreflightRefusal_IsRefusedBeforeAnyWrite(string reason, DecisionCommitStatus status)
    {
        var rig = TriageRig();
        rig.Executors["complete-triage"].Refusal = DecisionActionOutcome.Refused("complete-triage", reason, "refused");

        var result = await rig.CommitAsync(TriageReview());

        result.Status.Should().Be(status);
        rig.Log.Should().NotContain("execute:complete-triage");
        rig.Writes.Should().BeEmpty();
        rig.Records.Should().BeEmpty();
        rig.Status(Primary).Should().Be(Open);
        if (status == DecisionCommitStatus.Forbidden)
        {
            var problem = DecisionResultMapper.ToHttp(result, Http()).Should().BeOfType<Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult>().Subject;
            problem.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        }
    }
}
