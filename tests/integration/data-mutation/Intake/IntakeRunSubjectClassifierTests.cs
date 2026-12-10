using FluentAssertions;
using Microsoft.Xrm.Sdk;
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

    // ── Owner decision 2026-12-10: an untyped request ("Let Spaarke classify": no sprk_requesttype) ─────────────────────────────────

    private static readonly Guid SecondDocumentId = Guid.Parse("01300000-0000-4000-8000-0000000000d7");

    /// <summary>The <c>sprk_requesttype</c> on the request row; null when empty.</summary>
    private static int? RequestTypeOnTheRequest(IntakeRunTestBed bed) =>
        bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId).GetAttributeValue<OptionSetValue>(IntakeRunStore.RequestType)?.Value;

    /// <summary>Every request-row write that carried <c>sprk_requesttype</c>.</summary>
    private static List<WriteRecord> RequestTypeWrites(IntakeRunTestBed bed) =>
        bed.Dataverse.Writes.Where(w => w.Entity == IntakeRunStore.RequestEntity && w.Fields.ContainsKey(IntakeRunStore.RequestType)).ToList();

    /// <summary>The Console door's untyped run: the one document is the fixed subject, nothing asserted (IntakeRequestSubmitService).</summary>
    private static async Task<(IntakeRunTestBed Bed, Guid RunId)> UntypedConsoleRunAsync()
    {
        var bed = new IntakeRunTestBed(requestType: null);
        var runId = await bed.CreateRunAsync();
        bed.FixSubjects(runId, IntakeRunTestBed.DocumentId);
        return (bed, runId);
    }

    [Fact]
    public async Task ProcessAsync_AnUntypedRequestWhoseDocumentIsAConfidentNda_IsInferredNda_RoutedToTheNdaHarness_AndTheRequestTypeWritten()
    {
        var (bed, runId) = await UntypedConsoleRunAsync();

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        bed.ClassifyCalls.Should().Be(1, "an untyped request's document goes to the agreement classifier");
        var state = bed.Run(runId).State;
        state.InferredRequestType.Should().Be("nda");
        state.Classifications![IntakeRunTestBed.DocumentId].Should().Be(new IntakeClassification(true, "nda", 0.93));
        state.Route.Should().Be(new IntakeRouteDecision("nda", AgreementSubDomains.Nda, "nda", TriageCode: null));
        state.AssertedSubjectIds.Should().BeNull("the one subject is the inferred type's document");
        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
        bed.Harness.StepCalls.Should().NotBeEmpty();
        RequestTypeOnTheRequest(bed).Should().Be(FrontDoorIntake.NdaRequestType, "the inferred type is written onto the request");
        RequestTypeWrites(bed).Should().ContainSingle();
    }

    [Fact]
    public async Task ProcessAsync_AnUntypedRequestWithTwoSubjectsOfDifferentTypes_TakesSubjectZerosType_AndRecordsTheOtherAsAsserted()
    {
        var bed = new IntakeRunTestBed(requestType: null);
        bed.SeedDocument(SecondDocumentId);
        bed.ClassifyAs(IntakeRunTestBed.DocumentId, "nda", 0.93);
        bed.ClassifyAs(SecondDocumentId, "msa", 0.97);
        var runId = await bed.CreateRunAsync(content: [IntakeRunTestBed.DocumentId, SecondDocumentId]);
        bed.FixSubjects(runId, IntakeRunTestBed.DocumentId, SecondDocumentId);

        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        var state = bed.Run(runId).State;
        state.InferredRequestType.Should().Be("nda");
        state.SubjectDocumentIds.Should().Equal(IntakeRunTestBed.DocumentId, SecondDocumentId);
        state.AssertedSubjectIds.Should().Equal([SecondDocumentId], "a subject not of the inferred type is recorded as asserted, as for a typed request");
        state.Route!.HarnessKey.Should().Be("nda");
        bed.ClassifyCalls.Should().Be(2);
    }

    [Theory]
    [InlineData("not-an-agreement", IntakeRunCodes.TriageNotAgreement)]
    [InlineData("low-confidence", IntakeRunCodes.TriageLowConfidence)]
    [InlineData("unreadable", IntakeRunCodes.TriageUnreadable)]
    [InlineData("agreement-no-type-maps-to", IntakeRunCodes.TriageNoHarness)]
    public async Task ProcessAsync_AnUntypedRequestWhoseTypeCannotBeInferred_IsTriagedWithItsReasonCode_AndNoTypeWritten(
        string answer, string expectedCode)
    {
        var (bed, runId) = await UntypedConsoleRunAsync();
        switch (answer)
        {
            case "not-an-agreement":
                bed.ClassifyAs(IntakeRunTestBed.DocumentId, "nda", 0.93, isAgreement: false);
                break;
            case "low-confidence":
                bed.ClassifyAs(IntakeRunTestBed.DocumentId, "nda", 0.5);
                break;
            case "unreadable":
                bed.TextReader.Setup(r => r.ReadTextAsync(IntakeRunTestBed.DocumentId, It.IsAny<CancellationToken>())).ReturnsAsync(string.Empty);
                break;
            default:
                bed.ClassifyAs(IntakeRunTestBed.DocumentId, "msa", 0.97); // a confident agreement of a sub-domain no request type maps to
                break;
        }

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        var state = bed.Run(runId).State;
        state.InferredRequestType.Should().BeNull();
        state.Route!.TriageCode.Should().Be(expectedCode, "no_harness only for a confident agreement of a type with no harness");
        state.Route.RequestType.Should().BeNull();
        state.Route.HarnessKey.Should().BeNull();
        state.AssertedSubjectIds.Should().BeNull("an untyped request asserted no type");
        bed.RequestStage().Should().Be(IntakeRequestStages.NeedsTriage);
        bed.Harness.StepCalls.Should().BeEmpty();
        RequestTypeOnTheRequest(bed).Should().BeNull("no type was inferred, so the request type stays empty");
        RequestTypeWrites(bed).Should().BeEmpty();
    }

    [Theory]
    [InlineData("Classify")]
    [InlineData("Route")]
    public async Task ProcessAsync_AnUntypedRunThatCrashedAfterAStageWasStored_IsNotClassifiedAgain_AndRoutesFromTheStoredInferredType(string crashAfter)
    {
        var (bed, runId) = await UntypedConsoleRunAsync();
        var stage = Enum.Parse<IntakeRunStage>(crashAfter);
        bed.Dataverse.CrashAfter(s => s.IsCompleted(stage));
        var jobId = Guid.NewGuid();

        var crashed = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId, jobId, deliveryCount: 1), CancellationToken.None);
        bed.Run(runId).State.InferredRequestType.Should().Be("nda", "the inferred type is stored in the write that completes Classify");

        // Were the run to classify again it would now read "not an agreement": a stored classification is never computed again.
        bed.ClassifyAs(IntakeRunTestBed.DocumentId, "nda", 0.93, isAgreement: false);
        var resumed = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId, jobId, deliveryCount: 2), CancellationToken.None);

        crashed.Status.Should().Be(JobStatus.Failed, "the crash is retried");
        resumed.Status.Should().Be(JobStatus.Completed);
        bed.ClassifyCalls.Should().Be(1, "the resumed run reads the stored classification and inferred type");
        bed.Run(runId).State.Route!.HarnessKey.Should().Be("nda");
        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
        RequestTypeOnTheRequest(bed).Should().Be(FrontDoorIntake.NdaRequestType, "a delivery that crashed before the request write retries it");
        RequestTypeWrites(bed).Should().ContainSingle();
    }

    [Fact]
    public async Task ProcessAsync_ATypedNdaRequest_KeepsTheRequestersType_AndStoresNoInferredType()
    {
        var bed = new IntakeRunTestBed(); // NDA review chosen
        var runId = await bed.CreateRunAsync();
        bed.FixSubjects(runId, IntakeRunTestBed.DocumentId);

        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        var state = bed.Run(runId).State;
        state.InferredRequestType.Should().BeNull();
        state.Route!.HarnessKey.Should().Be("nda");
        RequestTypeOnTheRequest(bed).Should().Be(FrontDoorIntake.NdaRequestType);
        RequestTypeWrites(bed).Should().BeEmpty("the requester's type is never written over");
    }

    [Fact]
    public async Task WriteInferredRequestTypeAsync_ARequestThatAlreadyHasAType_IsNeverOverwritten()
    {
        var bed = new IntakeRunTestBed(requestType: 100000001); // invention submission, chosen by the requester
        var runId = await bed.CreateRunAsync();
        await bed.Store.WriteRequestStageAsync(IntakeRunTestBed.RequestId, runId, IntakeRequestStages.InReview, makeCurrentRun: true, IntakeStatusCycles.Receive, CancellationToken.None);

        var written = await bed.Store.WriteInferredRequestTypeAsync(IntakeRunTestBed.RequestId, runId, FrontDoorIntake.NdaRequestType, CancellationToken.None);

        written.Should().BeFalse();
        RequestTypeOnTheRequest(bed).Should().Be(100000001);
        RequestTypeWrites(bed).Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessAsync_AnUnknownRequestTypeOption_IsNotUntyped_AndIsNeverSentToTheAgreementClassifier()
    {
        var bed = new IntakeRunTestBed(requestType: 100000099); // an option the pipeline has no token for
        var runId = await bed.CreateRunAsync();
        bed.FixSubjects(runId, IntakeRunTestBed.DocumentId);

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        bed.ClassifyCalls.Should().Be(0);
        bed.AgreementAi.Verify(a => a.ClassifyAsync(It.IsAny<AgreementClassifyRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        var state = bed.Run(runId).State;
        state.InferredRequestType.Should().BeNull();
        state.Route!.TriageCode.Should().Be(IntakeRunCodes.TriageNoHarness, "today's answer for a type with no classifier");
        RequestTypeOnTheRequest(bed).Should().Be(100000099);
        RequestTypeWrites(bed).Should().BeEmpty();
    }
}
