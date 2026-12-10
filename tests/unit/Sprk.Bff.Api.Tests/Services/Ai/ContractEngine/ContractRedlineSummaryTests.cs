using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.ContractEngine;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Domain.Ai.AgentProfiles;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;

/// <summary>
/// The redline summary end to end over in-memory boundaries (specialist-legal-agents-contracts-r2 task 021, FR-18; <see cref="ContractReviewRig"/>): the start (the SAME checks
/// in the same order with the same closed codes as a general review, then ONE <c>markup</c> dispatch), the completion (one follow-up job, a marker, nothing sent twice), and the
/// job (the golden markup read from staging, format-only changes apart, the substantive ones summarised through the doubled facade, rows recorded, the run ended). The facade's
/// own checks are in <c>AgreementAiRedlineSummarySeamTests</c>; the golden documents are the reader's own output (<see cref="RedlineFixtures"/>).
/// The last test is the behavioural twin of <c>ContractReviewJobNeverSendsGuardTests</c> for the MARKUP path (consolidation-r1's binding condition).
/// </summary>
public sealed class ContractRedlineSummaryTests
{
    private const string RunTable = ContractRunDataverse.RunTable;
    private const string NodeTable = ContractRunDataverse.NodeRunTable;
    private static readonly string MarkerName = EngineNodeRunName.Build(ContractReviewJob.MarkerOperation, ContractReviewJob.MarkerAttempt);

    private static async Task<(ContractReviewRig Rig, Guid RunId)> StartedAsync(
        string fixture = RedlineFixtures.Msa, string practice = "msa", string side = "customer", bool facade = true)
    {
        var rig = new ContractReviewRig();
        if (facade)
        {
            rig.FacadeSummarisesEveryChange();
        }

        var (start, runId) = await rig.StartRedlineAsync(practice, side);
        start.Outcome.Should().Be(ContractReviewStartOutcome.Started, start.Code);
        rig.StageMarkup(runId, RedlineFixtures.Json(fixture));
        return (rig, runId);
    }

    private static Task<JobOutcome> CompleteAsync(ContractReviewRig rig, Guid runId, string outcome = "completed") =>
        rig.CompleteAsync(runId, outcome, operation: ContractEngineOperations.Markup);

    private static Task<JobOutcome> CompleteAndRunAsync(ContractReviewRig rig, Guid runId, string outcome = "completed") =>
        rig.CompleteAndRunAsync(runId, outcome, operation: ContractEngineOperations.Markup);

    // ---------------------------------------------------------------------------------------------------------------------------
    // The start: the same checks, then one markup dispatch
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("nda", "mutual", "nda")]
    [InlineData("msa", "customer", "msa")]
    [InlineData("svc", "provider", "services")]
    [InlineData("lic", "licensor", "licensing")]
    [InlineData("dpa", "controller", "dpa")]
    public async Task Start_PerPractice_IssuesTheRun_RecordingTheMarkupOperation_AndDispatchesExactlyOneMarkup_WithNoModelCall(string practice, string side, string type)
    {
        var rig = new ContractReviewRig();
        var clock = Stopwatch.StartNew();

        var (start, runId) = await rig.StartRedlineAsync(practice, side);

        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30), "NFR-04: the start answers within the MCP budget, the summary runs in the background");
        start.Outcome.Should().Be(ContractReviewStartOutcome.Started, start.Code);
        start.ContractType.Should().Be(type);
        start.Side.Should().Be(side);
        start.ReviewId.Should().Be("spk-rv-" + runId.ToString("N"));
        start.RouteCode.Should().MatchRegex(@"^SPK-C-[A-Z0-9]{4}$");
        var run = rig.Dataverse.Row(RunTable, runId)!;
        run.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(1, "Running until the follow-up job ends it");
        run.GetAttributeValue<string>("sprk_inputcontextjson").Should().Contain($"\"reviewType\":\"{type}\"").And.Contain($"\"reviewSide\":\"{side}\"").And.Contain("\"reviewOperation\":\"markup\"");
        rig.Dispatches.Should().Be(1, "one dispatch per run");
        rig.Engine.Bed.Requests.Single().Job.IdempotencyKey.Should().EndWith(":markup:1");
        rig.Dataverse.NodeRows(runId).Should().ContainSingle().Which.GetAttributeValue<string>("sprk_name").Should().Be("engine:markup@1");
        rig.Ai.VerifyNoOtherCalls();
        rig.ReviewJobs.Should().BeEmpty("the follow-up job is sent by the completion, never by the start");
    }

    /// <summary>One row per refusal of the start: the arrangement, the practice and side asked for, the outcome and the closed code. The redline start must equal the review start's.</summary>
    public static IEnumerable<object[]> Refusals() =>
    [
        ["engine-switch-off", "msa", "customer", ContractReviewStartOutcome.Unavailable, ContractReviewCodes.Disabled],
        ["no-profile", "msa", "customer", ContractReviewStartOutcome.Refused, AgentProfileResolutionCodes.NoProfile],
        ["unknown-caller", "msa", "customer", ContractReviewStartOutcome.Refused, AgentProfileResolutionCodes.CallerUnresolved],
        ["unknown-practice", "employment", "customer", ContractReviewStartOutcome.Refused, ContractReviewCodes.PracticeUnknown],
        ["side-mismatch", "msa", "licensor", ContractReviewStartOutcome.Refused, ContractReviewCodes.SideMismatch],
        ["no-positions-for-type", "dpa", "controller", ContractReviewStartOutcome.Refused, ContractReviewCodes.NoPositionsForType],
        ["document-not-readable", "msa", "customer", ContractReviewStartOutcome.Refused, ContractReviewCodes.DocumentNotReadable],
        ["access-check-cannot-run", "msa", "customer", ContractReviewStartOutcome.Unavailable, ContractReviewCodes.AccessCheckFailed],
        ["not-docx", "msa", "customer", ContractReviewStartOutcome.Refused, ContractReviewCodes.DocumentUnsupported],
        ["lookup-fault", "msa", "customer", ContractReviewStartOutcome.Unavailable, ContractReviewCodes.DocumentLookupFailed],
    ];

    private static ContractReviewRig Arranged(string arrangement)
    {
        var rig = arrangement switch
        {
            "engine-switch-off" => new ContractReviewRig(enabled: false),
            "no-profile" => new ContractReviewRig(addProfile: false),
            "no-positions-for-type" => OnlyMsaProfile(),
            _ => new ContractReviewRig(),
        };
        switch (arrangement)
        {
            case "document-not-readable":
                rig.MakeReadable(false);
                break;
            case "access-check-cannot-run":
                rig.MakeTrimWithhold(RetrievalTrimOutcome.CheckFailed);
                break;
            case "not-docx":
                rig.Content.Setup(c => c.LocateSourceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((Guid id, CancellationToken _) => new IntakeSourceFile(id, "drive-1", "item-1", "Synthetic MSA.pdf"));
                break;
            case "lookup-fault":
                rig.Content.Setup(c => c.LocateSourceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("storage unavailable (test)"));
                break;
        }

        return rig;
    }

    private static ContractReviewRig OnlyMsaProfile()
    {
        var rig = new ContractReviewRig(addProfile: false);
        rig.Profiles.AddFirm(body: new ProfileLayer
        {
            Kind = ProfileLayerKind.Firm,
            GateFloor = GateRiskTier.Tier2a,
            AllowedTools = ["spaarke_summarize_redline"],
            AllowedModelTiers = [AiModelTier.Standard],
            DefaultModelTier = AiModelTier.Standard,
            Positions = [new AgentPosition { TopicId = "msa.term", OnBehalfOf = "customer", Text = "Three years.", Source = "firm" }],
        });
        return rig;
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task Start_EachRefusal_IsTheReviewsOwn_WithTheSameClosedCode_AndWritesDispatchesAndAsksNothing(
        string arrangement, string practice, string side, ContractReviewStartOutcome outcome, string code)
    {
        var redlineRig = Arranged(arrangement);
        var reviewRig = Arranged(arrangement);
        Guid? oid = arrangement == "unknown-caller" ? AgentProfileTestData.UnknownOid : null;

        var redline = await redlineRig.Service.StartRedlineAsCallerAsync(ContractReviewRig.CallerContext(oid), practice, side, ContractReviewRig.DocumentId, CancellationToken.None);
        var review = await reviewRig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(oid), practice, side, ContractReviewRig.DocumentId, CancellationToken.None);

        redline.Outcome.Should().Be(outcome, arrangement);
        redline.Code.Should().Be(code, arrangement);
        redline.Outcome.Should().Be(review.Outcome, "the redline start runs the same checks in the same order as the review start");
        redline.Code.Should().Be(review.Code);
        redline.RunId.Should().BeNull();
        redlineRig.Dataverse.Rows(RunTable).Should().BeEmpty("no run row for a start that was refused");
        redlineRig.Dataverse.Created.Should().BeEmpty();
        redlineRig.Dataverse.Queries.Should().BeEmpty("the run store was never read either");
        redlineRig.Dispatches.Should().Be(0);
        redlineRig.Engine.Bed.Timeouts.Should().BeEmpty();
        redlineRig.Engine.Bed.Blobs.Names.Should().BeEmpty("nothing was staged");
        redlineRig.Ai.VerifyNoOtherCalls();
        redlineRig.ReviewJobs.Should().BeEmpty();
    }

    [Theory]
    [InlineData("not-a-side")]
    [InlineData("MSA")]
    public async Task Start_ASideThatIsNotOneOfTheTen_OrAWrongCasePractice_IsRefused_WritingNothing(string value)
    {
        var rig = new ContractReviewRig();

        var badSide = await rig.Service.StartRedlineAsCallerAsync(ContractReviewRig.CallerContext(), "msa", value, ContractReviewRig.DocumentId, CancellationToken.None);
        var badPractice = await rig.Service.StartRedlineAsCallerAsync(ContractReviewRig.CallerContext(), value, "customer", ContractReviewRig.DocumentId, CancellationToken.None);
        var noDocument = await rig.Service.StartRedlineAsCallerAsync(ContractReviewRig.CallerContext(), "msa", "customer", Guid.Empty, CancellationToken.None);

        badSide.Outcome.Should().Be(ContractReviewStartOutcome.Refused);
        badPractice.Outcome.Should().Be(ContractReviewStartOutcome.Refused);
        noDocument.Code.Should().Be(ContractReviewCodes.InvalidInput);
        rig.Dataverse.Created.Should().BeEmpty();
        rig.Dispatches.Should().Be(0);
        rig.Ai.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Start_WhenTheDispatchRowCannotBeWritten_EndsTheIssuedRunFailed_NotLeftRunning()
    {
        var rig = new ContractReviewRig();
        rig.Dataverse.FailCreateWhen = e => e.LogicalName == NodeTable;

        var start = await rig.Service.StartRedlineAsCallerAsync(ContractReviewRig.CallerContext(), "msa", "customer", ContractReviewRig.DocumentId, CancellationToken.None);

        start.Outcome.Should().Be(ContractReviewStartOutcome.Unavailable);
        start.Code.Should().Be(ContractReviewCodes.DispatchFailed);
        rig.Dataverse.Rows(RunTable).Single().GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3);
        rig.Dispatches.Should().Be(0);
    }

    [Fact]
    public async Task Start_OfARedline_AndOfAReview_AreIndependentRuns_EachWithItsOwnFunction()
    {
        var rig = new ContractReviewRig();

        var (_, redlineRun) = await rig.StartRedlineAsync();
        var (_, reviewRun) = await rig.StartAsync();

        redlineRun.Should().NotBe(reviewRun);
        (await rig.ReadAsync(redlineRun))!.Function.Should().Be(ContractReviewFunction.RedlineSummary);
        (await rig.ReadAsync(reviewRun))!.Function.Should().Be(ContractReviewFunction.PositionsReview);
        rig.Dataverse.NodeRows(redlineRun).Single().GetAttributeValue<string>("sprk_name").Should().Be("engine:markup@1");
        rig.Dataverse.NodeRows(reviewRun).Single().GetAttributeValue<string>("sprk_name").Should().Be("engine:review-segment@1");
    }

    [Fact]
    public async Task Read_OfARunWhoseRecordedOperationIsNeitherReviewNorMarkup_IsNull_MustFire()
    {
        // The run's own record says which function it is. A run that recorded some other operation (a library grid, or one a later task adds) is not a run this reads:
        // the same record, with the operation the redline start wrote, reads as a redline (the must-not-fire twin).
        var rig = new ContractReviewRig();
        var (_, runId) = await rig.StartRedlineAsync();
        (await rig.ReadAsync(runId)).Should().NotBeNull();

        var row = rig.Dataverse.Row(ContractRunDataverse.RunTable, runId)!;
        var context = row.GetAttributeValue<string>("sprk_inputcontextjson");
        context.Should().Contain("\"reviewOperation\":\"markup\"", "the start records the operation in the run's own input context");
        row["sprk_inputcontextjson"] = context.Replace("\"reviewOperation\":\"markup\"", "\"reviewOperation\":\"library-grid\"", StringComparison.Ordinal);
        rig.Dataverse.Seed(row, version: 2);

        (await rig.ReadAsync(runId)).Should().BeNull();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The completion: the same follow-up job, the marker, nothing sent twice
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Completion_OfAMarkupDispatch_SendsExactlyOneFollowUpJob_OfTheOneContractReviewType_AndSummarisesNothingYet()
    {
        var (rig, runId) = await StartedAsync();

        var outcome = await CompleteAsync(rig, runId);

        outcome.Status.Should().Be(JobStatus.Completed);
        var job = rig.ReviewJobs.Should().ContainSingle().Subject;
        job.JobType.Should().Be("ContractReview").And.Be(ContractReviewJob.JobType, "the SAME job type as the review: there is no second type");
        job.IdempotencyKey.Should().Be($"contract-review-{runId:D}");
        var dispatch = ContractReviewJob.ParsePayload(job.Payload);
        dispatch.Should().NotBeNull();
        dispatch!.Value.Operation.Should().Be(ContractEngineOperations.Markup);
        dispatch.Value.RunId.Should().Be(runId);
        dispatch.Value.DispatchAttempt.Should().Be(1);
        rig.MarkerRows.Should().Be(1, "the marker is written once the job was sent");
        rig.StatusOf(runId).Should().Be(1, "the completion does not end the run: the job does");
        rig.Ai.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Completion_TheJobCarriesIdsOnly_NeverContent()
    {
        var (rig, runId) = await StartedAsync();

        await CompleteAsync(rig, runId);

        var job = rig.ReviewJobs.Single();
        var wire = job.Payload!.RootElement.GetRawText() + job.SubjectId + job.CorrelationId + job.IdempotencyKey;
        wire.Should().NotContain("six (6) months").And.NotContain("Supplier may terminate").And.NotContain("msa.");
    }

    [Fact]
    public async Task Completion_RedeliveredAfterTheMarker_SendsNothingMore_OneJobPerRun()
    {
        var (rig, runId) = await StartedAsync();
        await CompleteAsync(rig, runId);

        await CompleteAsync(rig, runId);
        await CompleteAsync(rig, runId);

        rig.ReviewJobs.Should().ContainSingle();
        rig.MarkerRows.Should().Be(1);
    }

    [Fact]
    public async Task Completion_WithTheEndRecordedButNoMarker_SendsAgainWithTheSameKey_AndThenTheMarker()
    {
        var (rig, runId) = await StartedAsync();
        rig.Dataverse.FailCreateWhen = e => e.LogicalName == NodeTable && e.GetAttributeValue<string>("sprk_name") == MarkerName;

        (await CompleteAsync(rig, runId)).Status.Should().Be(JobStatus.Failed);
        rig.Dataverse.FailCreateWhen = null;
        (await CompleteAsync(rig, runId)).Status.Should().Be(JobStatus.Completed);

        rig.ReviewJobs.Should().HaveCount(2, "no marker: the job is sent again, never lost");
        rig.ReviewJobs.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle("the same key, so the queue drops the duplicate");
        rig.MarkerRows.Should().Be(1);
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("contract_error")]
    [InlineData("input_invalid")]
    public async Task Completion_OfANonCompletedEngineOutcome_SendsNothing_AndEndsTheRunFailed(string engineOutcome)
    {
        var (rig, runId) = await StartedAsync();

        await CompleteAsync(rig, runId, engineOutcome);

        rig.ReviewJobs.Should().BeEmpty();
        rig.StatusOf(runId).Should().Be(3);
    }

    [Fact]
    public async Task Completion_ForACancelledRun_SendsNothing_AndWritesNoMarker()
    {
        var (rig, runId) = await StartedAsync();
        rig.Dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(4) });

        (await CompleteAsync(rig, runId)).Status.Should().Be(JobStatus.Completed);

        rig.ReviewJobs.Should().BeEmpty();
        rig.MarkerRows.Should().Be(0);
        rig.StatusOf(runId).Should().Be(4);
    }

    [Fact]
    public async Task Completion_WithTheKillSwitchOff_SendsNothing_AndEndsTheRunUnavailable()
    {
        var (rig, runId) = await StartedAsync();
        rig.Engine.Options.Enabled = false;

        (await CompleteAsync(rig, runId)).Status.Should().Be(JobStatus.Completed);

        rig.ReviewJobs.Should().BeEmpty();
        rig.MarkerRows.Should().Be(0);
        rig.StatusOf(runId).Should().Be(3);
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(PlaybookRunReasonCodes.Unavailable);
    }

    [Fact]
    public async Task Completion_OfAMarkupDispatchOfAGeneralReviewRun_SendsNothing_TheRunsOwnRecordSaysWhichFunctionItIs()
    {
        var rig = new ContractReviewRig();
        var (_, reviewRun) = await rig.StartAsync();
        rig.Dataverse.SeedEngineRow(reviewRun, EngineNodeRunName.Build(ContractEngineOperations.Markup, 1), status: 1, sequence: 2);

        (await CompleteAsync(rig, reviewRun)).Status.Should().Be(JobStatus.Completed);

        rig.ReviewJobs.Should().BeEmpty("a markup dispatch continues only a run that recorded the markup operation");
        rig.MarkerRows.Should().Be(0);
    }

    [Fact]
    public async Task Completion_OfAReviewSegmentDispatchOfARedlineRun_SendsNothing()
    {
        var (rig, runId) = await StartedAsync();
        rig.Dataverse.SeedEngineRow(runId, EngineNodeRunName.Build(ContractEngineOperations.ReviewSegment, 1), status: 1, sequence: 2);

        (await rig.CompleteAsync(runId, "completed", operation: ContractEngineOperations.ReviewSegment)).Status.Should().Be(JobStatus.Completed);

        rig.ReviewJobs.Should().BeEmpty("a review-segment dispatch continues only a run that did not record the markup operation");
        rig.MarkerRows.Should().Be(0);
    }

    [Theory]
    [InlineData(ContractEngineOperations.LibraryGrid)]
    [InlineData(ContractEngineOperations.ExportPlaybook)]
    public async Task Completion_OfALibraryGridOrExportPlaybookDispatch_StillOnlyRecordsItsEnd(string operation)
    {
        var (rig, runId) = await StartedAsync();
        rig.Dataverse.SeedEngineRow(runId, EngineNodeRunName.Build(operation, 1), status: 1, sequence: 2);

        await rig.CompleteAsync(runId, "completed", operation: operation);

        rig.ReviewJobs.Should().BeEmpty();
        rig.MarkerRows.Should().Be(0);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The job: each substantive change summarised, format-only apart
    // ---------------------------------------------------------------------------------------------------------------------------

    public static IEnumerable<object[]> Fixtures() => RedlineFixtures.Required.Select(r => new object[] { r.Practice, r.Side, r.Fixture, r.Substantive });

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task Job_SummarisesEveryChangeOfEachGoldenFixture_WithItsClause_AndTheTopicTheFacadeGave_AndEndsTheRunCompleted(
        string practice, string side, string fixture, int substantive)
    {
        var (rig, runId) = await StartedAsync(fixture, practice, side);
        var expected = RedlineFixtures.Read(fixture).Substantive;
        var positions = await rig.PositionsInForceAsync(practice, side);

        var outcome = await CompleteAndRunAsync(rig, runId);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.StatusOf(runId).Should().Be(2, "Completed");
        var view = (await rig.ReadAsync(runId))!;
        view.State.Should().Be(ContractReviewState.Completed);
        view.Function.Should().Be(ContractReviewFunction.RedlineSummary);
        view.Outcomes.Should().BeEmpty("a redline run has no position outcomes");
        view.Redline!.Items.Should().HaveCount(substantive);
        view.Redline.Items.Select(i => i.ChangeId).Should().Equal(expected.Select(c => c.ChangeId));
        view.Redline.Items.Select(i => i.Clause).Should().Equal(expected.Select(c => c.Clause));
        view.Redline.Items[0].Topic.Should().Be(positions[0].TopicId, "the facade (doubled) put the first change under the first position");
        view.Redline.Items[0].Rating.Should().Be(AgreementRedlineRatings.Deviates);
        view.Redline.Items.Skip(1).Should().OnlyContain(i => i.Topic == null && i.Rating == AgreementRedlineRatings.NoPosition);
        view.Redline.FormatOnlyCount.Should().Be(0);
        view.Redline.FormatOnly.Should().BeEmpty();

        var request = rig.RedlineRequests.Should().ContainSingle().Subject;
        request.ContractType.Should().Be(view.ContractType);
        request.PartySide.Should().Be(side);
        request.Changes.Select(c => c.ChangeId).Should().Equal(expected.Select(c => c.ChangeId));
        request.Positions.Select(p => p.TopicId).Should().Equal(positions.Select(p => p.TopicId), "the caller's positions in force for the type and side, and no other");
        request.Positions.Should().OnlyContain(p => p.OnBehalfOf == side);
        request.ProfileVersion.Should().StartWith("sha256:");
        request.SubjectId.Should().Be(runId);
    }

    [Fact]
    public async Task Job_SetsFormatOnlyChangesApart_NeverSendsThemToTheFacade_AndReportsThemSeparately()
    {
        var (rig, runId) = await StartedAsync(RedlineFixtures.MsaWithFormatOnly);

        await CompleteAndRunAsync(rig, runId);

        var request = rig.RedlineRequests.Should().ContainSingle().Subject;
        request.Changes.Select(c => c.ChangeId).Should().Equal("c1", "c3", "c4", "c5");
        request.Changes.Select(c => c.Kind).Should().NotContain("format");
        var view = (await rig.ReadAsync(runId))!;
        view.State.Should().Be(ContractReviewState.Completed);
        view.Redline!.Items.Select(i => i.ChangeId).Should().Equal("c1", "c3", "c4", "c5");
        view.Redline.FormatOnlyCount.Should().Be(1);
        view.Redline.FormatOnly.Should().Equal(new ContractRedlineFormatOnlyChange("c2", "7"));
    }

    [Fact]
    public async Task Job_ADocumentWithOnlyFormatChanges_IsSummarisedAsEmpty_AndCompleted()
    {
        var (rig, runId) = await StartedAsync();
        rig.StageMarkup(runId, RedlineFixtures.Synthesized(substantive: 0, formatOnly: 3).ToString());

        await CompleteAndRunAsync(rig, runId);

        rig.StatusOf(runId).Should().Be(2);
        var view = (await rig.ReadAsync(runId))!;
        view.Redline!.Items.Should().BeEmpty();
        view.Redline.FormatOnlyCount.Should().Be(3);
    }

    [Fact]
    public async Task Job_Redelivered_IsIdempotent_NoSecondModelCall_NoSecondRowSet()
    {
        var (rig, runId) = await StartedAsync();
        await CompleteAsync(rig, runId);
        var job = rig.ReviewJobs.Single();
        await rig.RunJobAsync(job);
        var rows = rig.Dataverse.NodeRows(runId).Select(r => r.GetAttributeValue<string>("sprk_name")).OrderBy(n => n, StringComparer.Ordinal).ToList();

        var again = await rig.RunJobAsync(job);

        again.Status.Should().Be(JobStatus.Completed);
        rig.RedlineRequests.Should().ContainSingle("the second delivery finds the run Completed and does nothing");
        rig.Dataverse.NodeRows(runId).Select(r => r.GetAttributeValue<string>("sprk_name")).OrderBy(n => n, StringComparer.Ordinal).Should().Equal(rows);
        rig.StatusOf(runId).Should().Be(2);
    }

    [Fact]
    public async Task Job_RecordsOneRowPerChangeAndTheClosingRow_OnExistingColumnsOnly_AndTheDocumentsTextIsNeverStoredOrLogged()
    {
        var (rig, runId) = await StartedAsync();
        // A general review in the same store gives the columns an existing path writes: the redline rows must use no other.
        rig.FacadeAnswersEveryPosition();
        var (_, reviewRun) = await rig.StartAsync();
        rig.StageClauses(reviewRun);
        await rig.CompleteAndRunAsync(reviewRun);
        var knownColumns = rig.Dataverse.NodeRows(reviewRun).SelectMany(r => r.Attributes.Keys).ToHashSet(StringComparer.Ordinal);

        await CompleteAndRunAsync(rig, runId);

        var rows = rig.Dataverse.NodeRows(runId);
        var names = rows.Select(r => r.GetAttributeValue<string>("sprk_name")).ToList();
        names.Should().Contain("change:c1@deviates").And.Contain("change:c2@no_position").And.Contain("change:end@4");
        // sprk_outputjson is the one column a redline row adds to the review rows' set: it is declared on sprk_playbooknoderun in SpaarkeMaster (Entity.xml), not new.
        rows.SelectMany(r => r.Attributes.Keys).Distinct().Should().BeSubsetOf(knownColumns.Append(PlaybookRunRecordStore.OutputJsonColumn), "no new Dataverse column");
        var stored = string.Join('|', rows.Select(r => r.GetAttributeValue<string>("sprk_outputjson")));
        stored.Should().NotContain("six (6) months", "ADR-015: the document's own text is never stored");
        rig.Engine.Bed.Run.Logs.AllText().Should().NotContain("six (6) months").And.NotContain("Changes the position");
    }

    [Fact]
    public async Task Job_WhenAnEarlierClosingRowCountsAnotherSet_FailsTheRunClosed_NeverCompletesWithAnUnreadableSummary()
    {
        // consolidation-r1 review of 74a6f419d1: a closing row left with another count means the summary never reads back, so the run must not
        // be completed on it.
        var (rig, runId) = await StartedAsync();
        rig.Dataverse.Seed(new Entity("sprk_playbooknoderun", Guid.NewGuid())
        {
            ["sprk_name"] = RedlineChangeRowName.BuildEnd(1),
            ["sprk_playbookrunid"] = new EntityReference(RunTable, runId),
            ["sprk_status"] = new OptionSetValue(3),
            ["sprk_sequence"] = 99,
            ["sprk_outputjson"] = "{\"formatOnlyCount\":0,\"formatOnly\":[]}",
            ["createdon"] = rig.Engine.Bed.Run.Time.GetUtcNow().UtcDateTime.AddSeconds(-1),
        });

        var outcome = await CompleteAndRunAsync(rig, runId);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.StatusOf(runId).Should().Be(3, "the run fails rather than completing with a summary that never reads back");
        (await rig.ReadAsync(runId))!.FailureCode.Should().NotBeNull();
        rig.Engine.Bed.Run.Logs.AllText().Should().Contain(ContractEngineCodes.RedlineSummaryInvalid);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Strict validation, the change cap, a bad staged document: the run fails with a closed code and stores nothing partial
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Job_WhenTheFacadeRefusesTheAnswer_EndsTheRunFailed_InternalError_NotRetried_AndStoresNothing()
    {
        var (rig, runId) = await StartedAsync(facade: false);
        rig.Ai.Setup(a => a.SummarizeRedlineAsync(It.IsAny<AgreementRedlineSummaryRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AgreementAiException(AgreementAiException.OutputInvalid, ConsumerTypes.AgreementRedlineSummary, "refused (test)"));

        var outcome = await CompleteAndRunAsync(rig, runId);

        outcome.Status.Should().Be(JobStatus.Completed, "a refused summary would be refused again: the run ends, the delivery is not retried");
        rig.StatusOf(runId).Should().Be(3);
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(NodeErrorCodes.InternalError);
        NoChangeRows(rig, runId);
        rig.Ai.Verify(a => a.SummarizeRedlineAsync(It.IsAny<AgreementRedlineSummaryRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Job_WhenTheFacadeAnswersFewerItemsThanChanges_FailsTheRun_NeverStoresAPartialSummary()
    {
        var (rig, runId) = await StartedAsync(facade: false);
        rig.Ai.Setup(a => a.SummarizeRedlineAsync(It.IsAny<AgreementRedlineSummaryRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AgreementRedlineSummaryRequest r, CancellationToken _) => new AgreementRedlineSummary
            {
                Items = r.Changes.Take(2).Select(c => new AgreementRedlineItem(c.ChangeId, c.Clause, null, AgreementRedlineRatings.NoPosition, "Line.")).ToList(),
            });

        await CompleteAndRunAsync(rig, runId);

        rig.StatusOf(runId).Should().Be(3);
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(NodeErrorCodes.InternalError);
        NoChangeRows(rig, runId);
    }

    [Fact]
    public async Task Job_WhenTheFacadeAnswersAnItemTwice_OrAnInventedId_FailsTheRun_NeverStoresAPartialSummary()
    {
        var (rig, runId) = await StartedAsync(facade: false);
        rig.Ai.Setup(a => a.SummarizeRedlineAsync(It.IsAny<AgreementRedlineSummaryRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AgreementRedlineSummaryRequest r, CancellationToken _) => new AgreementRedlineSummary
            {
                Items = r.Changes.Select((c, i) => new AgreementRedlineItem(i == 1 ? r.Changes[0].ChangeId : c.ChangeId, c.Clause, null, AgreementRedlineRatings.NoPosition, "Line.")).ToList(),
            });

        await CompleteAndRunAsync(rig, runId);

        rig.StatusOf(runId).Should().Be(3);
        NoChangeRows(rig, runId);
    }

    [Fact]
    public async Task Job_WhenTheFacadeGivesAValueTheStoreCannotHold_EndsTheRunFailed_NotRetriedForever()
    {
        var (rig, runId) = await StartedAsync(facade: false);
        rig.FacadeSummarisesEveryChange((c, _) => new AgreementRedlineItem(c.ChangeId, c.Clause, "msa." + new string('a', 150), AgreementRedlineRatings.Deviates, "Line."));

        var outcome = await CompleteAndRunAsync(rig, runId);

        outcome.Status.Should().Be(JobStatus.Completed, "a retry would hit the same bound");
        rig.StatusOf(runId).Should().Be(3);
        NoChangeRows(rig, runId);
    }

    [Fact]
    public async Task Job_WhenTheModelCallFails_EndsTheRunDependencyUnavailable()
    {
        var (rig, runId) = await StartedAsync(facade: false);
        rig.Ai.Setup(a => a.SummarizeRedlineAsync(It.IsAny<AgreementRedlineSummaryRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AgreementAiException(AgreementAiException.CompletionFailed, ConsumerTypes.AgreementRedlineSummary, "model call failed (test)"));

        await CompleteAndRunAsync(rig, runId);

        rig.StatusOf(runId).Should().Be(3);
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(ToolErrorCodes.DependencyUnavailable);
        NoChangeRows(rig, runId);
    }

    [Fact]
    public async Task Job_WhenTheAiSwitchIsOff_EndsTheRunUnavailable()
    {
        var (rig, runId) = await StartedAsync(facade: false);
        rig.Ai.Setup(a => a.SummarizeRedlineAsync(It.IsAny<AgreementRedlineSummaryRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FeatureDisabledException("ai.agreement.disabled", "agreement AI is disabled (test)"));

        await CompleteAndRunAsync(rig, runId);

        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(PlaybookRunReasonCodes.Unavailable);
    }

    [Fact]
    public async Task Job_WithMoreSubstantiveChangesThanTheCap_RefusesTheWholeRun_TooManyChanges_AndNeverCallsTheFacade()
    {
        var (rig, runId) = await StartedAsync();
        rig.StageMarkup(runId, RedlineFixtures.Synthesized(AgreementRedlineLimits.MaxSubstantiveChanges + 1, 0).ToString());

        var outcome = await CompleteAndRunAsync(rig, runId);

        outcome.Status.Should().Be(JobStatus.Completed, "more changes will not become fewer: the delivery is not retried");
        rig.StatusOf(runId).Should().Be(3);
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(AgreementRedlineLimits.TooManyChangesFailureCode, "its own closed code, so the status says what to do instead of start it again (review K1)");
        rig.Ai.Verify(a => a.SummarizeRedlineAsync(It.IsAny<AgreementRedlineSummaryRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        NoChangeRows(rig, runId);
    }

    [Fact]
    public async Task Job_WithExactlyTheCap_IsSummarised_MustNotFire()
    {
        var (rig, runId) = await StartedAsync();
        rig.StageMarkup(runId, RedlineFixtures.Synthesized(AgreementRedlineLimits.MaxSubstantiveChanges, 0).ToString());

        await CompleteAndRunAsync(rig, runId);

        rig.StatusOf(runId).Should().Be(2);
        (await rig.ReadAsync(runId))!.Redline!.Items.Should().HaveCount(AgreementRedlineLimits.MaxSubstantiveChanges);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Batches (adversarial review F4): one call of the Action takes SummaryBatchSize changes, a few batches at a time, all within one deadline;
    // nothing is stored until every batch is valid
    // ---------------------------------------------------------------------------------------------------------------------------

    private static int Batch => AgreementRedlineLimits.SummaryBatchSize;

    private static int Concurrency => ContractRedlineContinuation.SummaryConcurrency;

    private static int CallsFor(int changes) => (int)Math.Ceiling(changes / (double)Batch);

    private static List<string> Ids(int count) => Enumerable.Range(1, count).Select(i => "c" + i).ToList();

    /// <summary>The 1-based number of the batch a request is: the synthesized changes are c1, c2, ... in document order, so batch k starts at c((k-1)*Batch+1).</summary>
    private static int BatchNumber(AgreementRedlineSummaryRequest request) =>
        ((int.Parse(request.Changes[0].ChangeId[1..], CultureInfo.InvariantCulture) - 1) / Batch) + 1;

    /// <summary>The requests in document order (the rig records them in the order the calls ARRIVED, which batches in flight together do not keep).</summary>
    private static List<AgreementRedlineSummaryRequest> InDocumentOrder(ContractReviewRig rig) => rig.RedlineRequests.OrderBy(BatchNumber).ToList();

    /// <summary>A well-formed answer: every change of the request under no position.</summary>
    private static AgreementRedlineSummary AnswerOf(AgreementRedlineSummaryRequest request) => new()
    {
        Items = request.Changes.Select(c => new AgreementRedlineItem(c.ChangeId, c.Clause, null, AgreementRedlineRatings.NoPosition, "Line.")).ToList(),
    };

    /// <summary>Sets the doubled facade to <paramref name="handler"/> (called concurrently) and returns the requests it was given, in arrival order.</summary>
    private static ConcurrentQueue<AgreementRedlineSummaryRequest> Facade(
        ContractReviewRig rig, Func<AgreementRedlineSummaryRequest, CancellationToken, Task<AgreementRedlineSummary>> handler)
    {
        var seen = new ConcurrentQueue<AgreementRedlineSummaryRequest>();
        rig.Ai.Setup(a => a.SummarizeRedlineAsync(It.IsAny<AgreementRedlineSummaryRequest>(), It.IsAny<CancellationToken>()))
            .Returns((AgreementRedlineSummaryRequest r, CancellationToken ct) =>
            {
                seen.Enqueue(r);
                return handler(r, ct);
            });
        return seen;
    }

    /// <summary>
    /// Holds each facade call until <c>parties</c> calls are in flight at once, then lets them all go (the call that completes the set runs <c>whenFull</c> first, while every other is held).
    /// So a test PROVES that many run together, and can act while they are. After a safety period it lets go anyway, so a continuation that never runs them together fails the test's
    /// assertions instead of hanging it. Also counts the calls in flight (the highest count seen) and the calls that were cancelled.
    /// </summary>
    private sealed class InFlight
    {
        private readonly TaskCompletionSource _full = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrived;
        private int _current;
        private int _max;
        private int _cancelled;

        public int Max => Volatile.Read(ref _max);

        public int Cancelled => Volatile.Read(ref _cancelled);

        public async Task ArriveAsync(int parties, Action? whenFull, CancellationToken ct)
        {
            var now = Interlocked.Increment(ref _current);
            int seen;
            while (now > (seen = Volatile.Read(ref _max)) && Interlocked.CompareExchange(ref _max, now, seen) != seen)
            {
            }

            if (Interlocked.Increment(ref _arrived) == parties)
            {
                try
                {
                    whenFull?.Invoke();
                }
                finally
                {
                    _full.TrySetResult();
                }

                return;
            }

            try
            {
                await _full.Task.WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                _full.TrySetResult();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // A call cancelled while it is still resuming from the barrier was cancelled in flight too: count it, or the count races the
                // scheduler (a flake seen under load on 2026-12-10, when the failing batch was the last to arrive).
                NoteCancelled();
                throw;
            }
        }

        public void Leave() => Interlocked.Decrement(ref _current);

        public void NoteCancelled() => Interlocked.Increment(ref _cancelled);
    }

    [Fact]
    public void TheConcurrencyAndTheDeadline_AreTheNamedConstants_AndTheDeadlineIsBelowTheJobLock()
    {
        Concurrency.Should().Be(4);
        ContractRedlineContinuation.SummaryTimeout.Should().Be(TimeSpan.FromMinutes(4));
        ContractRedlineContinuation.SummaryTimeout.Should().BeLessThan(new ServiceBusOptions().MaxAutoLockRenewalDuration, "a plan that outlasts the lock renewal is delivered again and repeated");
    }

    [Fact]
    public async Task Job_WithTheCap_CallsTheFacadeCeilingOfCapOverBatchSizeTimes_AndStoresOneCombinedSummaryInDocumentOrder()
    {
        var (rig, runId) = await StartedAsync();
        rig.StageMarkup(runId, RedlineFixtures.Synthesized(AgreementRedlineLimits.MaxSubstantiveChanges, 0).ToString());

        await CompleteAndRunAsync(rig, runId);

        var calls = CallsFor(AgreementRedlineLimits.MaxSubstantiveChanges);
        calls.Should().BeGreaterThan(Concurrency, "the point of batching, and more batches than run at once");
        var requests = InDocumentOrder(rig);
        requests.Should().HaveCount(calls);
        requests.Should().OnlyContain(r => r.Changes.Count > 0 && r.Changes.Count <= Batch, "no request is over one batch");
        requests.SelectMany(r => r.Changes).Select(c => c.ChangeId).Should().Equal(Ids(AgreementRedlineLimits.MaxSubstantiveChanges), "every change exactly once, in document order");
        requests.Select(r => string.Join(',', r.Positions.Select(p => p.TopicId))).Distinct().Should().ContainSingle("every batch is asked against the same positions");
        requests.Select(r => r.ProfileVersion).Distinct().Should().ContainSingle();
        rig.StatusOf(runId).Should().Be(2);
        var view = (await rig.ReadAsync(runId))!;
        view.Redline!.Items.Select(i => i.ChangeId).Should().Equal(Ids(AgreementRedlineLimits.MaxSubstantiveChanges));
        rig.Dataverse.NodeRows(runId).Select(r => r.GetAttributeValue<string>("sprk_name")).Count(n => n.StartsWith("change:c", StringComparison.Ordinal))
            .Should().Be(AgreementRedlineLimits.MaxSubstantiveChanges);
        EndRow(rig, runId)["batches"]!.GetValue<int>().Should().Be(calls);
    }

    [Fact]
    public async Task Job_WithAPartialLastBatch_AsksBatchSizeThenTheRest()
    {
        var count = (2 * Batch) + 2;
        var (rig, runId) = await StartedAsync();
        rig.StageMarkup(runId, RedlineFixtures.Synthesized(count, 0).ToString());

        await CompleteAndRunAsync(rig, runId);

        InDocumentOrder(rig).Select(r => r.Changes.Count).Should().Equal(Batch, Batch, 2);
        (await rig.ReadAsync(runId))!.Redline!.Items.Should().HaveCount(count);
    }

    [Fact]
    public async Task Job_WithExactlyOneBatch_IsOneCall_AndWithNoSubstantiveChange_IsNone()
    {
        var (rig, runId) = await StartedAsync();
        rig.StageMarkup(runId, RedlineFixtures.Synthesized(Batch, 0).ToString());
        await CompleteAndRunAsync(rig, runId);
        rig.RedlineRequests.Should().ContainSingle().Which.Changes.Should().HaveCount(Batch);
        EndRow(rig, runId)["batches"]!.GetValue<int>().Should().Be(1);

        var (empty, emptyRun) = await StartedAsync();
        empty.StageMarkup(emptyRun, RedlineFixtures.Synthesized(0, 2).ToString());
        await CompleteAndRunAsync(empty, emptyRun);
        empty.RedlineRequests.Should().BeEmpty("no change for the model: no call");
        empty.StatusOf(emptyRun).Should().Be(2);
        EndRow(empty, emptyRun).ContainsKey("batches").Should().BeFalse("no call was made");
    }

    // ---- bounded concurrency ----

    [Fact]
    public async Task Job_RunsTheBatchesFourAtATime_NeverMore()
    {
        var (rig, runId) = await StartedAsync(facade: false);
        rig.StageMarkup(runId, RedlineFixtures.Synthesized(AgreementRedlineLimits.MaxSubstantiveChanges, 0).ToString());
        var inFlight = new InFlight();
        var seen = Facade(rig, async (r, ct) =>
        {
            await inFlight.ArriveAsync(Concurrency, null, ct);
            try
            {
                await Task.Delay(40, ct); // long enough that a fifth call, if one were allowed, would overlap the four
            }
            finally
            {
                inFlight.Leave();
            }

            return AnswerOf(r);
        });

        await CompleteAndRunAsync(rig, runId);

        seen.Should().HaveCount(CallsFor(AgreementRedlineLimits.MaxSubstantiveChanges));
        inFlight.Max.Should().Be(Concurrency, "four were in flight together (each call was held until four were) and never a fifth");
        rig.StatusOf(runId).Should().Be(2);
        (await rig.ReadAsync(runId))!.Redline!.Items.Should().HaveCount(AgreementRedlineLimits.MaxSubstantiveChanges);
    }

    [Fact]
    public async Task Job_WhenTheBatchesFinishOutOfOrder_StoresTheAnswersInDocumentOrder()
    {
        var (rig, runId) = await StartedAsync(facade: false);
        rig.StageMarkup(runId, RedlineFixtures.Synthesized(AgreementRedlineLimits.MaxSubstantiveChanges, 0).ToString());
        var finished = new ConcurrentQueue<int>();
        var threeHaveAnswered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Facade(rig, async (r, ct) =>
        {
            var number = BatchNumber(r);
            if (number == 1)
            {
                // The first batch answers last of those in flight: it waits until three others have answered.
                await threeHaveAnswered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            }

            var answer = AnswerOf(r);
            finished.Enqueue(number);
            if (finished.Count >= Concurrency - 1)
            {
                threeHaveAnswered.TrySetResult();
            }

            return answer;
        });

        await CompleteAndRunAsync(rig, runId);

        finished.ToList().IndexOf(1).Should().BeGreaterThanOrEqualTo(Concurrency - 1, "the first batch finished after at least three others, so completion order is not document order");
        rig.StatusOf(runId).Should().Be(2);
        (await rig.ReadAsync(runId))!.Redline!.Items.Select(i => i.ChangeId).Should().Equal(Ids(AgreementRedlineLimits.MaxSubstantiveChanges), "combined in document order");
        rig.Dataverse.NodeRows(runId)
            .Where(r => r.GetAttributeValue<string>("sprk_name").StartsWith("change:c", StringComparison.Ordinal))
            .OrderBy(r => r.GetAttributeValue<int>("sprk_sequence"))
            .Select(r => r.GetAttributeValue<string>("sprk_name").Split('@')[0].Replace("change:", string.Empty, StringComparison.Ordinal))
            .Should().Equal(Ids(AgreementRedlineLimits.MaxSubstantiveChanges), "the rows are written in document order too");
    }

    // ---- a failing batch ----

    [Theory]
    [InlineData("drops-an-item")]
    [InlineData("answers-one-twice")]
    [InlineData("answers-another-batchs-change")]
    [InlineData("refused")]
    [InlineData("model-call-fails")]
    public async Task Job_WhenOneBatchFails_CancelsTheOthersInFlight_StartsNoMore_StoresNothing_AndEndsTheRunWithThatBatchsClosedCode(string fault)
    {
        var (rig, runId) = await StartedAsync(facade: false);
        rig.StageMarkup(runId, RedlineFixtures.Synthesized(Batch * 8, 0).ToString());
        var inFlight = new InFlight();
        var seen = Facade(rig, async (r, ct) =>
        {
            await inFlight.ArriveAsync(Concurrency, null, ct); // the first four are all in flight before any of them goes on
            if (BatchNumber(r) != 2)
            {
                try
                {
                    await Task.Delay(System.Threading.Timeout.Infinite, ct); // the others wait to be stopped
                }
                catch (OperationCanceledException)
                {
                    inFlight.NoteCancelled();
                    throw;
                }

                return AnswerOf(r);
            }

            var answer = AnswerOf(r);
            var items = answer.Items.ToList();
            switch (fault)
            {
                case "drops-an-item":
                    items.RemoveAt(items.Count - 1);
                    return new AgreementRedlineSummary { Items = items };
                case "answers-one-twice":
                    items[^1] = items[0];
                    return new AgreementRedlineSummary { Items = items };
                case "answers-another-batchs-change":
                    items[^1] = items[^1] with { ChangeId = "c1" };
                    return new AgreementRedlineSummary { Items = items };
                case "refused":
                    throw new AgreementAiException(AgreementAiException.OutputInvalid, ConsumerTypes.AgreementRedlineSummary, "refused (test)");
                default:
                    throw new AgreementAiException(AgreementAiException.CompletionFailed, ConsumerTypes.AgreementRedlineSummary, "model call failed (test)");
            }
        });

        var outcome = await CompleteAndRunAsync(rig, runId);

        outcome.Status.Should().Be(JobStatus.Completed, "a failed batch would fail again: the run ends, the delivery is not retried");
        seen.Should().HaveCount(Concurrency, "only the first four were asked: the failure stopped every batch not yet started");
        inFlight.Cancelled.Should().Be(Concurrency - 1, "the three still in flight were cancelled, not left to finish");
        rig.StatusOf(runId).Should().Be(3);
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(fault == "model-call-fails" ? ToolErrorCodes.DependencyUnavailable : NodeErrorCodes.InternalError);
        NoChangeRows(rig, runId);
        (await rig.ReadAsync(runId))!.Redline.Should().BeNull();
    }

    [Fact]
    public async Task Job_WhenTheLastBatchFails_NoEarlierBatchIsStored()
    {
        var (rig, runId) = await StartedAsync(facade: false);
        rig.StageMarkup(runId, RedlineFixtures.Synthesized(AgreementRedlineLimits.MaxSubstantiveChanges, 0).ToString());
        var last = CallsFor(AgreementRedlineLimits.MaxSubstantiveChanges);
        var seen = Facade(rig, (r, _) => BatchNumber(r) == last
            ? throw new AgreementAiException(AgreementAiException.CompletionFailed, ConsumerTypes.AgreementRedlineSummary, "model call failed (test)")
            : Task.FromResult(AnswerOf(r)));

        await CompleteAndRunAsync(rig, runId);

        seen.Should().Contain(r => BatchNumber(r) == last);
        rig.StatusOf(runId).Should().Be(3);
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(ToolErrorCodes.DependencyUnavailable);
        NoChangeRows(rig, runId);
    }

    [Fact]
    public async Task Job_WhoseRunIsCancelledWhileTheFirstBatchesAreInFlight_MakesNoFurtherCall_WritesNoRow_AndLeavesTheCancel()
    {
        var (rig, runId) = await StartedAsync(facade: false);
        rig.StageMarkup(runId, RedlineFixtures.Synthesized(AgreementRedlineLimits.MaxSubstantiveChanges, 0).ToString());
        var inFlight = new InFlight();
        var seen = Facade(rig, async (r, ct) =>
        {
            // Once all four are in flight, the run is cancelled behind the back; every batch started after that finds it so.
            await inFlight.ArriveAsync(
                Concurrency,
                () => rig.Dataverse.ChangeBehindTheBack(RunTable, r.SubjectId!.Value, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(4) }),
                ct);
            return AnswerOf(r);
        });

        var outcome = await CompleteAndRunAsync(rig, runId);

        outcome.Status.Should().Be(JobStatus.Completed);
        seen.Should().HaveCount(Concurrency, "the cancel is seen before the fifth batch is asked, and no later one is");
        rig.StatusOf(runId).Should().Be(4);
        NoChangeRows(rig, runId);
    }

    // ---- the deadline ----

    [Fact]
    public async Task Job_WhoseModelCallsOutlastTheDeadline_CancelsThem_EndsTheRunTimedOut_AndStoresNothing()
    {
        var (rig, runId) = await StartedAsync(facade: false);
        rig.StageMarkup(runId, RedlineFixtures.Synthesized(AgreementRedlineLimits.MaxSubstantiveChanges, 0).ToString());
        var inFlight = new InFlight();
        var allIn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = Facade(rig, async (r, ct) =>
        {
            await inFlight.ArriveAsync(Concurrency, () => allIn.TrySetResult(), ct);
            try
            {
                await Task.Delay(System.Threading.Timeout.Infinite, ct); // a model that never answers
            }
            catch (OperationCanceledException)
            {
                inFlight.NoteCancelled();
                throw;
            }

            return AnswerOf(r);
        });
        await CompleteAsync(rig, runId);
        var job = rig.RunJobAsync(rig.ReviewJobs.Single());
        await allIn.Task.WaitAsync(TimeSpan.FromSeconds(10));

        rig.Engine.Bed.Run.Time.Advance(ContractRedlineContinuation.SummaryTimeout - TimeSpan.FromSeconds(1));
        await Task.Delay(50);
        job.IsCompleted.Should().BeFalse("a second before the deadline the calls are still waited for");
        rig.Engine.Bed.Run.Time.Advance(TimeSpan.FromSeconds(1));
        var outcome = await job.WaitAsync(TimeSpan.FromSeconds(10));

        outcome.Status.Should().Be(JobStatus.Completed, "a timed-out plan ends the run; the delivery is not repeated");
        seen.Should().HaveCount(Concurrency, "no call was started after the deadline");
        inFlight.Cancelled.Should().Be(Concurrency, "the calls in flight were cancelled");
        rig.StatusOf(runId).Should().Be(3);
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(PlaybookRunReasonCodes.TimedOut);
        NoChangeRows(rig, runId);
    }

    [Fact]
    public async Task Job_WhoseClientAnswersTheDeadlineWithANonCancellationException_StillEndsTheRunTimedOut_NotFailed()
    {
        // Re-check F4: a client may answer a cancelled token with an aborted-connection exception rather than an OperationCanceledException.
        // That is still the deadline, never a model failure.
        var (rig, runId) = await StartedAsync(facade: false);
        rig.StageMarkup(runId, RedlineFixtures.Synthesized(AgreementRedlineLimits.MaxSubstantiveChanges, 0).ToString());
        var inFlight = new InFlight();
        var allIn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Facade(rig, async (r, ct) =>
        {
            await inFlight.ArriveAsync(Concurrency, () => allIn.TrySetResult(), ct);
            try
            {
                await Task.Delay(System.Threading.Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                throw new System.Net.Http.HttpRequestException("the connection was aborted (test)");
            }

            return AnswerOf(r);
        });
        await CompleteAsync(rig, runId);
        var job = rig.RunJobAsync(rig.ReviewJobs.Single());
        await allIn.Task.WaitAsync(TimeSpan.FromSeconds(10));

        rig.Engine.Bed.Run.Time.Advance(ContractRedlineContinuation.SummaryTimeout);
        var outcome = await job.WaitAsync(TimeSpan.FromSeconds(10));

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.StatusOf(runId).Should().Be(3);
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(PlaybookRunReasonCodes.TimedOut, "the deadline, not a model failure");
        NoChangeRows(rig, runId);
    }

    [Fact]
    public async Task Job_WhoseModelCallsFinishJustBeforeTheDeadline_IsNotTimedOut_MustNotFire()
    {
        var (rig, runId) = await StartedAsync(facade: false);
        rig.StageMarkup(runId, RedlineFixtures.Synthesized(AgreementRedlineLimits.MaxSubstantiveChanges, 0).ToString());
        var inFlight = new InFlight();
        var allIn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Facade(rig, async (r, ct) =>
        {
            await inFlight.ArriveAsync(Concurrency, () => allIn.TrySetResult(), ct);
            await release.Task.WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            return AnswerOf(r);
        });
        await CompleteAsync(rig, runId);
        var job = rig.RunJobAsync(rig.ReviewJobs.Single());
        await allIn.Task.WaitAsync(TimeSpan.FromSeconds(10));

        rig.Engine.Bed.Run.Time.Advance(ContractRedlineContinuation.SummaryTimeout - TimeSpan.FromSeconds(1));
        release.SetResult();
        var outcome = await job.WaitAsync(TimeSpan.FromSeconds(30));

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.StatusOf(runId).Should().Be(2);
        (await rig.ReadAsync(runId))!.Redline!.Items.Should().HaveCount(AgreementRedlineLimits.MaxSubstantiveChanges);
    }

    // ---- idempotency and the store ----

    [Fact]
    public async Task Job_WithSeveralBatches_Redelivered_IsIdempotent_NoFurtherModelCall_NoSecondRowSet()
    {
        var (rig, runId) = await StartedAsync();
        rig.StageMarkup(runId, RedlineFixtures.Synthesized((2 * Batch) + 1, 0).ToString());
        await CompleteAsync(rig, runId);
        var job = rig.ReviewJobs.Single();
        await rig.RunJobAsync(job);
        var callsAfterFirst = rig.RedlineRequests.Count;
        var rows = rig.Dataverse.NodeRows(runId).Select(r => r.GetAttributeValue<string>("sprk_name")).OrderBy(n => n, StringComparer.Ordinal).ToList();

        var again = await rig.RunJobAsync(job);

        callsAfterFirst.Should().Be(3);
        again.Status.Should().Be(JobStatus.Completed);
        rig.RedlineRequests.Should().HaveCount(callsAfterFirst, "the second delivery finds the run Completed and asks nothing");
        rig.Dataverse.NodeRows(runId).Select(r => r.GetAttributeValue<string>("sprk_name")).OrderBy(n => n, StringComparer.Ordinal).Should().Equal(rows);
    }

    [Fact]
    public async Task Job_AStoreFaultAfterAllBatches_WritesNothingFirst_AndTheRetryFinishesTheWholeSummary()
    {
        var (rig, runId) = await StartedAsync();
        rig.StageMarkup(runId, RedlineFixtures.Synthesized((2 * Batch) + 1, 0).ToString());
        await CompleteAsync(rig, runId);
        var job = rig.ReviewJobs.Single();
        var changeRows = 0;
        rig.Dataverse.FailCreateWhen = e => e.LogicalName == NodeTable && e.GetAttributeValue<string>("sprk_name").StartsWith("change:", StringComparison.Ordinal) && ++changeRows == 2;

        (await rig.RunJobAsync(job)).Status.Should().Be(JobStatus.Failed);

        (await rig.ReadAsync(runId))!.Redline.Should().BeNull("a half-written set is not readable");
        rig.Dataverse.FailCreateWhen = null;

        (await rig.RunJobAsync(job)).Status.Should().Be(JobStatus.Completed);

        (await rig.ReadAsync(runId))!.Redline!.Items.Select(i => i.ChangeId).Should().Equal(Ids((2 * Batch) + 1));
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Reader warnings are carried as codes (adversarial review F2); the Action version and the batch count are recorded (K5)
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(ReaderWarningCodes))]
    public async Task Job_CarriesTheReadersWarningCode_OntoTheClosingRow_AndTheView(string code)
    {
        var (rig, runId) = await StartedAsync();
        rig.StageMarkup(runId, RedlineFixtures.WarningJson(code));

        await CompleteAndRunAsync(rig, runId);

        rig.StatusOf(runId).Should().Be(2);
        (await rig.ReadAsync(runId))!.Redline!.Warnings.Should().Equal(code);
        EndRow(rig, runId)["warnings"]!.AsArray().Select(w => w!.GetValue<string>()).Should().Equal(code);
        var stored = string.Join('|', rig.Dataverse.NodeRows(runId).Select(r => r.GetAttributeValue<string>("sprk_outputjson")));
        stored.Should().NotContain("never read", "the reader's message is never stored");
    }

    public static IEnumerable<object[]> ReaderWarningCodes() => RedlineFixtures.ReaderWarningCodeRows();

    [Fact]
    public async Task Job_ForACleanDocument_RecordsNoWarnings_TheActionVersion_AndTheBatchCount()
    {
        var (rig, runId) = await StartedAsync();

        await CompleteAndRunAsync(rig, runId);

        (await rig.ReadAsync(runId))!.Redline!.Warnings.Should().BeEmpty();
        var end = EndRow(rig, runId);
        end["warnings"]!.AsArray().Should().BeEmpty();
        end["actionVersion"]!.GetValue<string>().Should().Be(AgreementRedlineSummaryAction.Version).And.Be("AGREEMENT-REDLINE-SUMMARY@v1");
        end["batches"]!.GetValue<int>().Should().Be(1);
    }

    [Fact]
    public void TheTooManyChangesRun_KeepsItsOwnClosedCode_NotTheGenericInvalidContent_AndEngineInputInvalidStillMapsToIt()
    {
        ContractEngineCodes.RunFailureCode(ContractEngineCodes.RedlineTooManyChanges).Should().Be(AgreementRedlineLimits.TooManyChangesFailureCode).And.NotBe(ToolErrorCodes.InvalidContent);
        ContractEngineCodes.RunFailureCode(IntakeEngineOutcomes.InputInvalid).Should().Be(ToolErrorCodes.InvalidContent);
        AgreementRedlineLimits.TooManyChangesFailureCode.Should().Be("contract.redline_too_many_changes");
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("not-json")]
    [InlineData("wrong-schema")]
    public async Task Job_WhenTheStagedMarkupIsMissingOrNotAMarkupDocument_EndsTheRunFailed_AndCallsNothing(string fault)
    {
        var rig = new ContractReviewRig();
        rig.FacadeSummarisesEveryChange();
        var (_, runId) = await rig.StartRedlineAsync();
        if (fault != "missing")
        {
            rig.StageMarkup(runId, fault == "not-json" ? "{ nope" : "{\"schema_version\":\"9.9.9\",\"changes\":[]}");
        }

        var outcome = await CompleteAndRunAsync(rig, runId);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.StatusOf(runId).Should().Be(3);
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(NodeErrorCodes.InternalError);
        rig.Ai.Verify(a => a.SummarizeRedlineAsync(It.IsAny<AgreementRedlineSummaryRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        NoChangeRows(rig, runId);
    }

    [Fact]
    public async Task Job_WhenTheProfileChangedSinceTheStart_EndsTheRunFailed_AndCallsNothing()
    {
        var (rig, runId) = await StartedAsync();
        await CompleteAsync(rig, runId);
        rig.Profiles.Data.Remove(rig.Firm!.Value.ProfileId);

        await rig.RunJobAsync(rig.ReviewJobs.Single());

        rig.StatusOf(runId).Should().Be(3);
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(PlaybookRunReasonCodes.Unavailable);
        rig.Ai.Verify(a => a.SummarizeRedlineAsync(It.IsAny<AgreementRedlineSummaryRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The run is not Running: cancelled, ended, stale, switched off, store fault
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Job_ForACancelledRun_DoesNothing_CompletesTheMessage_AndWritesNoRow()
    {
        var (rig, runId) = await StartedAsync();
        await CompleteAsync(rig, runId);
        var job = rig.ReviewJobs.Single();
        rig.Dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(4) });
        var writes = rig.Dataverse.ConditionalUpdates.Count;
        var creates = rig.Dataverse.Created.Count;

        var outcome = await rig.RunJobAsync(job);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.StatusOf(runId).Should().Be(4, "a cancel is never overwritten (K2)");
        rig.Ai.VerifyNoOtherCalls();
        rig.Dataverse.ConditionalUpdates.Count.Should().Be(writes);
        rig.Dataverse.Created.Count.Should().Be(creates);
        var view = (await rig.ReadAsync(runId))!;
        view.State.Should().Be(ContractReviewState.Cancelled);
        view.Redline.Should().BeNull();
    }

    [Fact]
    public async Task Job_WhoseRunIsCancelledDuringTheModelCall_WritesNoRows_AndLeavesTheCancel()
    {
        var (rig, runId) = await StartedAsync(facade: false);
        rig.Ai.Setup(a => a.SummarizeRedlineAsync(It.IsAny<AgreementRedlineSummaryRequest>(), It.IsAny<CancellationToken>()))
            .Returns((AgreementRedlineSummaryRequest r, CancellationToken _) =>
            {
                rig.Dataverse.ChangeBehindTheBack(RunTable, r.SubjectId!.Value, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(4) });
                return Task.FromResult(new AgreementRedlineSummary
                {
                    Items = r.Changes.Select(c => new AgreementRedlineItem(c.ChangeId, c.Clause, null, AgreementRedlineRatings.NoPosition, "Line.")).ToList(),
                });
            });
        await CompleteAsync(rig, runId);

        var outcome = await rig.RunJobAsync(rig.ReviewJobs.Single());

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.StatusOf(runId).Should().Be(4);
        NoChangeRows(rig, runId);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Job_ForAnEndedRun_DoesNothing(int endedState)
    {
        var (rig, runId) = await StartedAsync();
        await CompleteAsync(rig, runId);
        rig.Dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(endedState) });

        (await rig.RunJobAsync(rig.ReviewJobs.Single())).Status.Should().Be(JobStatus.Completed);

        rig.StatusOf(runId).Should().Be(endedState);
        rig.Ai.VerifyNoOtherCalls();
        NoChangeRows(rig, runId);
    }

    [Fact]
    public async Task Job_ForAStaleRun_DoesNothing()
    {
        var (rig, runId) = await StartedAsync();
        await CompleteAsync(rig, runId);
        var now = rig.Engine.Bed.Run.Time.GetUtcNow().UtcDateTime;
        rig.Dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["modifiedon"] = now.AddMinutes(-90), ["sprk_startedon"] = now.AddMinutes(-90) });

        (await rig.RunJobAsync(rig.ReviewJobs.Single())).Status.Should().Be(JobStatus.Completed);

        rig.Ai.VerifyNoOtherCalls();
        NoChangeRows(rig, runId);
    }

    [Fact]
    public async Task Job_KillSwitchOff_MakesNoModelCall_AndEndsTheRunFailedClosed()
    {
        var (rig, runId) = await StartedAsync();
        await CompleteAsync(rig, runId);
        var job = rig.ReviewJobs.Single();
        rig.Engine.Options.Enabled = false;

        var outcome = await rig.RunJobAsync(job);

        outcome.Status.Should().Be(JobStatus.Completed, "no retry loop");
        rig.StatusOf(runId).Should().Be(3);
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(PlaybookRunReasonCodes.Unavailable);
        rig.Ai.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Job_AStoreFault_IsRetried_AndTheRetryFinishesTheSummary()
    {
        var (rig, runId) = await StartedAsync();
        await CompleteAsync(rig, runId);
        var job = rig.ReviewJobs.Single();
        FailTheFirstRunWrite(rig);

        var first = await rig.RunJobAsync(job);

        first.Status.Should().Be(JobStatus.Failed);
        rig.StatusOf(runId).Should().Be(1, "still Running: a retry can cure it");
        rig.Engine.Bed.Run.Logs.AllText().Should().NotContain("Dataverse unavailable", "an exception message is never logged");

        var second = await rig.RunJobAsync(job);

        second.Status.Should().Be(JobStatus.Completed);
        rig.StatusOf(runId).Should().Be(2);
        (await rig.ReadAsync(runId))!.Redline!.Items.Should().HaveCount(4);
    }

    [Fact]
    public async Task Job_ARowWriteFaultHalfWay_IsRetried_NoPartialSummaryShowsInBetween_AndTheRetryFinishes()
    {
        var (rig, runId) = await StartedAsync();
        await CompleteAsync(rig, runId);
        var job = rig.ReviewJobs.Single();
        var changeRows = 0;
        rig.Dataverse.FailCreateWhen = e => e.LogicalName == NodeTable && e.GetAttributeValue<string>("sprk_name").StartsWith("change:", StringComparison.Ordinal) && ++changeRows == 3;

        (await rig.RunJobAsync(job)).Status.Should().Be(JobStatus.Failed);

        rig.StatusOf(runId).Should().Be(1);
        (await rig.ReadAsync(runId))!.Redline.Should().BeNull("a run that has not completed shows no summary");
        rig.Dataverse.FailCreateWhen = null;

        (await rig.RunJobAsync(job)).Status.Should().Be(JobStatus.Completed);

        rig.StatusOf(runId).Should().Be(2);
        (await rig.ReadAsync(runId))!.Redline!.Items.Select(i => i.ChangeId).Should().Equal("c1", "c2", "c3", "c4");
        rig.Dataverse.NodeRows(runId).Select(r => r.GetAttributeValue<string>("sprk_name")).Where(n => n.StartsWith("change:", StringComparison.Ordinal)).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Job_AStoreFault_OnTheFinalDelivery_EndsTheRunFailed_WithAClosedCode_BeforeTheMessageIsDeadLettered()
    {
        var (rig, runId) = await StartedAsync();
        await CompleteAsync(rig, runId);
        var job = rig.ReviewJobs.Single();
        job.DeliveryCount = JobContract.MaxDeliveryCount;
        FailTheFirstRunWrite(rig);

        var outcome = await rig.RunJobAsync(job);

        outcome.Status.Should().Be(JobStatus.Failed, "the processor dead-letters a failed final delivery");
        rig.StatusOf(runId).Should().Be(3);
        (await rig.ReadAsync(runId))!.FailureCode.Should().Be(ToolErrorCodes.DependencyUnavailable);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The read: Completed only, the starter only; a review's read is unchanged
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Read_OfARunningRedline_HasTheFunction_ButNoRedlineSection()
    {
        var (rig, runId) = await StartedAsync();

        var view = (await rig.ReadAsync(runId))!;

        view.State.Should().Be(ContractReviewState.Running);
        view.Function.Should().Be(ContractReviewFunction.RedlineSummary);
        view.Redline.Should().BeNull();
        view.Outcomes.Should().BeEmpty();
    }

    [Fact]
    public async Task Read_OfACompletedRedline_ByAnotherCaller_IsTheSameAnswerAsAnUnknownId_NoOracle()
    {
        var (rig, runId) = await StartedAsync();
        await CompleteAndRunAsync(rig, runId);

        (await rig.ReadAsync(runId, AgentProfileTestData.CallerBOid)).Should().BeNull();
        (await rig.ReadAsync(Guid.NewGuid())).Should().BeNull();
        (await rig.ReadAsync(runId))!.Redline.Should().NotBeNull();
    }

    [Fact]
    public async Task Read_OfACompletedGeneralReview_IsUnchanged_ItsFunctionIsThePositionsReview_AndItHasNoRedline()
    {
        var rig = new ContractReviewRig();
        rig.FacadeAnswersEveryPosition();
        var (_, runId) = await rig.StartAsync("msa", "customer");
        rig.StageClauses(runId);
        await rig.CompleteAndRunAsync(runId);

        var view = (await rig.ReadAsync(runId))!;

        view.State.Should().Be(ContractReviewState.Completed);
        view.Function.Should().Be(ContractReviewFunction.PositionsReview);
        view.Redline.Should().BeNull();
        view.Outcomes.Should().NotBeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The handler never sends, on the MARKUP path (the behavioural twin of ContractReviewJobNeverSendsGuardTests; consolidation-r1's binding condition)
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Job_OnTheMarkupPath_NeverSendsSubmitsOrSchedulesAnything_OnAnyPath()
    {
        // Every redline path: a good run; a strict-validation refusal; the change cap; a cancelled run; a store fault; the kill switch; a redelivery; a poisoned payload.
        var rig = new ContractReviewRig();
        Guid strictRun = Guid.Empty;
        rig.Ai.Setup(a => a.SummarizeRedlineAsync(It.IsAny<AgreementRedlineSummaryRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AgreementRedlineSummaryRequest r, CancellationToken _) => new AgreementRedlineSummary
            {
                Items = r.Changes
                    .Where(_ => r.SubjectId != strictRun)
                    .Select(c => new AgreementRedlineItem(c.ChangeId, c.Clause, null, AgreementRedlineRatings.NoPosition, "Line."))
                    .ToList(),
            });
        async Task<Guid> RedlineAsync(string practice, string side, string fixture = RedlineFixtures.Msa)
        {
            var (start, runId) = await rig.StartRedlineAsync(practice, side, Guid.NewGuid());
            start.Outcome.Should().Be(ContractReviewStartOutcome.Started, start.Code);
            rig.StageMarkup(runId, RedlineFixtures.Json(fixture));
            await CompleteAsync(rig, runId);
            return runId;
        }

        var goodRun = await RedlineAsync("msa", "customer");
        strictRun = await RedlineAsync("svc", "provider", RedlineFixtures.Services);
        var capRun = await RedlineAsync("dpa", "controller", RedlineFixtures.Dpa);
        rig.StageMarkup(capRun, RedlineFixtures.Synthesized(AgreementRedlineLimits.MaxSubstantiveChanges + 1, 0).ToString());
        var cancelledRun = await RedlineAsync("lic", "licensee", RedlineFixtures.Licence);
        rig.Dataverse.ChangeBehindTheBack(RunTable, cancelledRun, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(4) });
        var faultRun = await RedlineAsync("nda", "mutual", RedlineFixtures.Nda);
        var switchRun = await RedlineAsync("msa", "customer");
        var jobs = rig.ReviewJobs.ToList();
        jobs.Should().HaveCount(6, "one job per run: the cancel lands after its completion sent the job, so the job meets a cancelled run");
        var byRun = jobs.ToDictionary(j => Guid.Parse(j.SubjectId!));
        var sentBefore = rig.Jobs.Invocations.Count;
        var queued = rig.Engine.Bed.Requests.Count + rig.Engine.Bed.Timeouts.Count + rig.Engine.Bed.Continuations.Count;

        // A store fault first (the hook fires once, on the first conditional run write), then every other path.
        FailTheFirstRunWrite(rig);
        (await rig.RunJobAsync(byRun[faultRun])).Status.Should().Be(JobStatus.Failed);
        foreach (var run in new[] { goodRun, strictRun, capRun, faultRun })
        {
            (await rig.RunJobAsync(byRun[run])).Status.Should().Be(JobStatus.Completed);
        }

        (await rig.RunJobAsync(byRun[goodRun])).Status.Should().Be(JobStatus.Completed); // redelivered
        rig.Engine.Options.Enabled = false;
        (await rig.RunJobAsync(byRun[switchRun])).Status.Should().Be(JobStatus.Completed);
        (await rig.RunJobAsync(new JobContract { JobType = ContractReviewJob.JobType })).Status.Should().Be(JobStatus.Poisoned);

        rig.StatusOf(goodRun).Should().Be(2);
        rig.StatusOf(strictRun).Should().Be(3);
        rig.StatusOf(capRun).Should().Be(3);
        rig.StatusOf(cancelledRun).Should().Be(4);
        rig.StatusOf(faultRun).Should().Be(2);
        rig.StatusOf(switchRun).Should().Be(3);
        rig.Jobs.Invocations.Count.Should().Be(sentBefore, "the handler made no call to the submission service on any path");
        (rig.Engine.Bed.Requests.Count + rig.Engine.Bed.Timeouts.Count + rig.Engine.Bed.Continuations.Count).Should().Be(queued);
        rig.Jobs.Verify(j => j.SubmitToNamedQueueAsync(It.IsAny<JobContract>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        rig.Jobs.Verify(j => j.ScheduleJobAsync(It.IsAny<JobContract>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()), Times.Never);
        rig.Jobs.Verify(j => j.SubmitCommunicationJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------------------------------------

    /// <summary>The closing row's JSON (<c>sprk_outputjson</c> of <c>change:end@N</c>).</summary>
    private static System.Text.Json.Nodes.JsonObject EndRow(ContractReviewRig rig, Guid runId) =>
        System.Text.Json.Nodes.JsonNode.Parse(
            rig.Dataverse.NodeRows(runId).Single(r => r.GetAttributeValue<string>("sprk_name").StartsWith("change:end@", StringComparison.Ordinal)).GetAttributeValue<string>("sprk_outputjson"))!.AsObject();

    private static void NoChangeRows(ContractReviewRig rig, Guid runId) =>
        rig.Dataverse.NodeRows(runId).Select(r => r.GetAttributeValue<string>("sprk_name")).Should()
            .NotContain(n => n.StartsWith("change:", StringComparison.Ordinal), "no partial summary is ever stored");

    /// <summary>The first conditional run write (the continuation's touch) throws, once: a store fault that a retry cures.</summary>
    private static void FailTheFirstRunWrite(ContractReviewRig rig)
    {
        var thrown = false;
        rig.Dataverse.BeforeConditionalUpdate = (entity, _) =>
        {
            if (entity == RunTable && !thrown)
            {
                thrown = true;
                throw new InvalidOperationException("Dataverse unavailable (test).");
            }
        };
    }
}
