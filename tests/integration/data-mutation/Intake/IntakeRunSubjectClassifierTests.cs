using FluentAssertions;
using Moq;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// The run's Classify stage through <see cref="IntakeSubjectClassifier"/> (spaarke-intake-pipeline-r1 task 021c-4): the request type's own
/// threshold from the agreement type registry, a request type with no classifier never sent to the agreement classifier, and one cached
/// verdict shared with the subject picker's classify route. The REAL handler, store and classifier over <see cref="IntakeRunTestBed"/>.
/// </summary>
/// <remarks>Maintain-class (ADR-038, <c>tests/integration/data-mutation/**</c>).</remarks>
public sealed class IntakeRunSubjectClassifierTests
{
    private static IReadOnlyList<AgreementTypeInfo> Registry(double? ndaThreshold) =>
    [
        new AgreementTypeInfo("nda", "Non-Disclosure Agreement", ndaThreshold, "cue", false),
        new AgreementTypeInfo("msa", "Master Services Agreement", null, "cue", false),
    ];

    [Fact]
    public async Task ProcessAsync_AnNdaBelowItsRegistryRowThreshold_ButAboveTheGlobalOne_IsTriagedLowConfidence()
    {
        // 0.87 clears the global 0.85 but not the NDA row's own 0.9.
        var bed = new IntakeRunTestBed(confidence: 0.87);
        bed.AgreementAi.Setup(a => a.GetAgreementTypesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Registry(ndaThreshold: 0.9));
        var runId = await bed.CreateRunAsync();

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        bed.Run(runId).State.Route!.TriageCode.Should().Be(IntakeRunCodes.TriageLowConfidence);
        bed.RequestStage().Should().Be(IntakeRequestStages.NeedsTriage);
        bed.Harness.StepCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessAsync_AnNdaAtItsRegistryRowThreshold_BelowTheGlobalOne_RoutesToTheHarness()
    {
        var bed = new IntakeRunTestBed(confidence: 0.82);
        bed.AgreementAi.Setup(a => a.GetAgreementTypesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Registry(ndaThreshold: 0.8));
        var runId = await bed.CreateRunAsync();

        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        bed.Run(runId).State.Route!.HarnessKey.Should().Be("nda");
        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
    }

    [Fact]
    public async Task ProcessAsync_ATickedDocumentOfARequestTypeWithNoClassifier_IsNeverSentToTheAgreementClassifier()
    {
        var bed = new IntakeRunTestBed(requestType: 100000002); // Policy Question: no classifier (owner Q4)
        var runId = await bed.CreateRunAsync();
        bed.FixSubjects(runId, IntakeRunTestBed.DocumentId);

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        bed.ClassifyCalls.Should().Be(0);
        bed.TextReads.Should().Be(0, "the document text is not read for a type with no classifier");
        bed.AgreementAi.Verify(a => a.ClassifyAsync(It.IsAny<AgreementClassifyRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        var state = bed.Run(runId).State;
        state.Classifications.Should().ContainKey(IntakeRunTestBed.DocumentId).WhoseValue.Should().BeNull();
        state.Route!.TriageCode.Should().Be(IntakeRunCodes.TriageNoHarness);
    }

    [Fact]
    public async Task ProcessAsync_ADocumentThePickerAlreadyClassified_IsNotClassifiedAgain()
    {
        var bed = new IntakeRunTestBed();
        bed.AgreementAi.Setup(a => a.GetAgreementTypesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Registry(ndaThreshold: null));
        bed.TextReader.Setup(r => r.ReadVersionTagAsync(IntakeRunTestBed.DocumentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("\"{021C4000-0000-4000-8000-0000000000E1},1\"");

        // The classify route's call (one classifier, one cache), then the run.
        var picked = await bed.CreateClassifier().ClassifyAsync("nda", IntakeRunTestBed.DocumentId, IntakeRunTestBed.DocumentId, CancellationToken.None);
        var runId = await bed.CreateRunAsync();
        bed.FixSubjects(runId, IntakeRunTestBed.DocumentId);
        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        picked.MatchesRequestType.Should().BeTrue();
        bed.ClassifyCalls.Should().Be(1, "the run reads the picker's cached verdict");
        bed.Run(runId).State.Classifications![IntakeRunTestBed.DocumentId].Should().Be(new IntakeClassification(true, "nda", 0.93));
        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
    }
}
