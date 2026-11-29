using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Api.Signals;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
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
        var rig = TriageRig();
        rig.Executors["complete-triage"].Result = DecisionActionOutcome.Done("complete-triage", [new DecisionRecordRef("sprk_servicerequest", IntakeRequest)])
            with
        { Warning = IntakeApprovalExecutorBase.IntakeTriageTriggerNotQueuedWarning };

        var result = await rig.CommitAsync(TriageReview());

        result.Status.Should().Be(DecisionCommitStatus.Recorded);
        result.Warnings.Should().Contain(IntakeApprovalExecutorBase.IntakeTriageTriggerNotQueuedWarning);
        rig.Status(Primary).Should().Be(SignalWriter.SignalStatusAcknowledged);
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
