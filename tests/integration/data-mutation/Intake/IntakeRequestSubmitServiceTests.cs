using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Intake;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.Intake.IntakeSubmitTestWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// spaarke-intake-pipeline-r1 task 022 (FR-14, decisions 2 to 7 and 13 of <c>notes/022-console-door.md</c>): the Console door's submit
/// service over an in-memory Dataverse. The REAL <see cref="IntakeRequestSubmitService"/>, <see cref="IntakeRunStarter"/>,
/// <see cref="IntakeRunStore"/> and <see cref="RecordContainerResolver"/> run; only the boundaries are doubles (Dataverse, the ownership
/// resolver, SPE, the document service, the index queue, the job queue). The route's gates are
/// <c>IntakeSubmitEndpointsContractTests</c>'s.
/// </summary>
/// <remarks>Maintain-class (ADR-038, <c>tests/integration/data-mutation/**</c>): each test pins a write-order or idempotency rule of the door.</remarks>
public sealed class IntakeRequestSubmitServiceTests
{
    private static Guid RequestId => IntakeRequestSubmitService.RequestIdFor(Caller, Key);
    private static Guid DocumentId => IntakeRequestSubmitService.DocumentIdFor(RequestId, SourceKey);
    private static Guid RunId => IntakeRunStore.RunIdFor(RequestId, IntakeSubmitEndpoints.ConsolePass.PassKey);

    [Fact]
    public async Task Submit_FirstTime_CreatesTheRequest_Uploads_FilesTheDocument_OpensAndStartsTheRun_InThatOrder()
    {
        var world = new IntakeSubmitTestWorld();

        var result = await world.Submit();

        result.Should().Be(new IntakeSubmitResult(IntakeSubmitOutcome.Accepted, RequestId, DocumentId, RunId, Created: true));

        // The order: the request create is the first write; the container is decided and the upload happens after it and before any
        // document row; the request is opened and the run created only after the document is complete.
        world.Writes[0].Entity.Should().Be(IntakeRunStore.RequestEntity);
        world.Writes[0].Id.Should().Be(RequestId, "the request's primary key is the deterministic id, so the create is the atomic claim");
        world.Steps.Select(s => s.Step).Should().Equal("upload", "create-document", "update-document");
        world.Steps.Should().OnlyContain(s => s.WritesBefore >= 1, "nothing is uploaded or filed before the request exists");
        var openIndex = world.Writes.ToList().FindIndex(w => w.Entity == IntakeRunStore.RequestEntity && w.Fields.ContainsKey(IntakeRunStore.RequestIntakeStage));
        var runIndex = world.Writes.ToList().FindIndex(w => w.Entity == IntakeRunStore.RunEntity && w.Id == RunId);
        openIndex.Should().BeGreaterThan(0);
        runIndex.Should().BeGreaterThan(openIndex, "the run is created after the request is opened");
        world.Steps.Last().WritesBefore.Should().BeLessThanOrEqualTo(openIndex, "the document is complete before the request is opened");
    }

    [Fact]
    public async Task Submit_FirstTime_WritesTheRequestTheConsoleWay()
    {
        var world = new IntakeSubmitTestWorld();

        await world.Submit();

        var row = world.Bed.Dataverse.Get(IntakeRunStore.RequestEntity, RequestId);
        row.GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("team", TeamId), "the request is owned by the acting user's team");
        row.GetAttributeValue<string>("sprk_name").Should().Be("Acme NDA", "the name is the file's, without its extension");
        row.GetAttributeValue<OptionSetValue>(IntakeRunStore.RequestType)!.Value.Should().Be(FrontDoorIntake.NdaRequestType);
        var request = (await world.Bed.Store.ReadRequestAsync(RequestId, CancellationToken.None))!;
        request.Channel.Should().Be(IntakeChannels.Console);
        request.IntakeStage.Should().Be(IntakeRequestStages.Submitted);
        request.CurrentRunId.Should().Be(RunId);
        row.GetAttributeValue<bool?>(IntakeStatusNotifier.RequestSendEmailUpdates).Should().Be(IntakeChannels.DefaultSendEmailUpdates(IntakeChannels.Console));
        row.GetAttributeValue<bool?>(IntakeStatusNotifier.RequestSendEmailUpdates).Should().BeFalse("an internal person watches the request in the Console");

        var acting = world.OwnerQuestions.First();
        acting.CallerObjectId.Should().Be(Guid.Parse(Oid));
        acting.WhenUnfiled.Should().Be(UnfiledOwnership.ActingUserTeam);
    }

    [Fact]
    public async Task Submit_FirstTime_UploadsTheBytesAtAFlatPathOfItsOwn_AndFilesTheDocumentOnTheRequest()
    {
        var world = new IntakeSubmitTestWorld();

        await world.Submit();

        var upload = world.Uploads.Should().ContainSingle().Subject;
        upload.Container.Should().Be(ContainerId, "the container is the request's decided one, never the client's");
        upload.Conflict.Should().Be(ConflictBehavior.Replace, "a retry replaces its own copy");
        upload.Path.Should().Contain(RequestId.ToString("N")).And.NotContain("/").And.NotContain("\\", "the path is flat and carries the request id");
        System.Text.Encoding.UTF8.GetString(upload.Bytes).Should().Be(SecretText);

        var document = world.DocumentCreates.Should().ContainSingle().Subject;
        document.Id.Should().Be(DocumentId);
        document.RelatedServiceRequestId.Should().Be(RequestId);
        document.ContainerId.Should().Be(ContainerId);
        document.OwningTeamId.Should().Be(TeamId);
        document.CreatedByPersonId.Should().Be(SystemUserId, "the person who asked is recorded on the document");
        document.FilePointer!.ItemId.Should().Be("item-1");
        world.OwnerQuestions.Last().TargetEntityLogicalName.Should().Be(IntakeRunStore.RequestEntity, "the document's owner is the request's");
        world.OwnerQuestions.Last().TargetRecordId.Should().Be(RequestId);
    }

    [Fact]
    public async Task Submit_FirstTime_StartsOneRunWithTheDocumentAsTheAssertedSubject_AndRecordsWhoAsked()
    {
        var world = new IntakeSubmitTestWorld();

        await world.Submit();

        var run = world.Bed.Run(RunId);
        run.State.SubjectDocumentIds.Should().Equal(DocumentId);
        run.State.ContentDocumentIds.Should().Equal(DocumentId);
        run.State.AssertedSubjectIds.Should().Equal([DocumentId], "a person who chose NDA review asserts the one document is an NDA");
        run.State.Markers.Should().Contain(IntakeSubmitEndpoints.ConsolePass.EnqueuedMarker, IntakeSubmitEndpoints.ConsolePass.EnqueueKey(RequestId));
        world.Bed.Dataverse.Get(IntakeRunStore.RunEntity, RunId).GetAttributeValue<EntityReference>(IntakeRunStore.RunInitiatedBy)
            .Should().Be(new EntityReference("systemuser", SystemUserId));
        world.RunJobsSent.Should().Be(1);
    }

    [Fact]
    public async Task Submit_WithNoRequestType_AssertsNothing_SoTheRunClassifies()
    {
        var world = new IntakeSubmitTestWorld();

        var result = await world.Submit(type: null);

        result.Outcome.Should().Be(IntakeSubmitOutcome.Accepted);
        world.Bed.Run(RunId).State.AssertedSubjectIds.Should().BeNull();
        world.Bed.Dataverse.Get(IntakeRunStore.RequestEntity, RequestId).Contains(IntakeRunStore.RequestType).Should().BeFalse("no type is written when none was asked");
    }

    [Fact]
    public async Task Submit_FirstTime_QueuesIndexAndProfileOnceForTheNewDocument()
    {
        var world = new IntakeSubmitTestWorld();

        await world.Submit();

        world.Indexing.Verify(
            i => i.IndexBffUploadedDocumentAsync(It.Is<UploadedDocumentIndexRequest>(r => r.Source == "ConsoleUpload" && r.DocumentId != null && r.ItemId.Length > 0), It.IsAny<CancellationToken>()),
            Times.Once, "the document is indexed best-effort after the upload through the ADR-013 facade (decision 13)");
        world.Bed.Enqueued.Count(j => j.JobType != IntakeRunJobHandler.JobTypeName).Should().Be(1, "and profiled once");
    }

    [Fact]
    public async Task Submit_TheSameKeyAndFileAgain_ReturnsTheSameIds_AndCreatesAndSendsNothingMore()
    {
        var world = new IntakeSubmitTestWorld();
        await world.Submit();
        var writes = world.Writes.Count;
        var queued = world.Bed.Enqueued.Count;

        var again = await world.Submit();

        again.Should().Be(new IntakeSubmitResult(IntakeSubmitOutcome.Accepted, RequestId, DocumentId, RunId, Created: false));
        world.Writes.Should().HaveCount(writes, "a repeat writes nothing");
        world.Uploads.Should().ContainSingle("a repeat uploads nothing");
        world.DocumentCreates.Should().ContainSingle();
        world.Bed.Enqueued.Should().HaveCount(queued, "and enqueues nothing");
        world.RunJobsSent.Should().Be(1);
    }

    [Fact]
    public async Task Submit_TheSameKeyForAnotherFile_IsKeyReused_AndChangesNothing()
    {
        var world = new IntakeSubmitTestWorld();
        await world.Submit();
        var writes = world.Writes.Count;

        var other = await world.Submit(sourceKey: "7a1c0000-0000-4000-8000-0000000000f2");

        other.Outcome.Should().Be(IntakeSubmitOutcome.KeyReused);
        world.Writes.Should().HaveCount(writes);
        world.Uploads.Should().ContainSingle();
        world.RunJobsSent.Should().Be(1);
    }

    [Fact]
    public async Task Submit_TheSameKeyForAnotherRequestType_IsKeyReused_AndChangesNothing()
    {
        var world = new IntakeSubmitTestWorld();
        await world.Submit();
        var writes = world.Writes.Count;

        var other = await world.Submit(type: null);

        other.Outcome.Should().Be(IntakeSubmitOutcome.KeyReused);
        world.Writes.Should().HaveCount(writes);
        world.Uploads.Should().ContainSingle();
    }

    [Fact]
    public async Task Submit_AnUntypedRepeatAfterItsRunWroteTheInferredType_IsStillARepeat_NotAReusedKey()
    {
        var world = new IntakeSubmitTestWorld();
        await world.Submit(type: null);

        // What the run does for an untyped request (owner decision 2026-12-10): stores the inferred type, then writes it onto the request.
        var run = world.Bed.Dataverse.Get(IntakeRunStore.RunEntity, RunId);
        var state = IntakeRunState.Parse(run.GetAttributeValue<string>(IntakeRunStore.RunState));
        state.InferredRequestType = "nda";
        run[IntakeRunStore.RunState] = state.Serialize();
        world.Bed.Dataverse.Seed(run);
        var request = world.Bed.Dataverse.Get(IntakeRunStore.RequestEntity, RequestId);
        request[IntakeRunStore.RequestType] = new OptionSetValue(FrontDoorIntake.NdaRequestType);
        world.Bed.Dataverse.Seed(request);
        var writes = world.Writes.Count;

        var again = await world.Submit(type: null);

        again.Should().Be(new IntakeSubmitResult(IntakeSubmitOutcome.Accepted, RequestId, DocumentId, RunId, Created: false));
        world.Writes.Should().HaveCount(writes, "a repeat writes nothing");
        world.RunJobsSent.Should().Be(1);
    }

    [Fact]
    public async Task Submit_ATypedNdaSubmitWithTheKeyOfAnUntypedSubmitWhoseRunInferredNda_IsKeyReused_AndChangesNothing()
    {
        var world = new IntakeSubmitTestWorld();
        await world.Submit(type: null);

        // The untyped run inferred nda and wrote it onto the request (owner decision 2026-12-10).
        var run = world.Bed.Dataverse.Get(IntakeRunStore.RunEntity, RunId);
        var state = IntakeRunState.Parse(run.GetAttributeValue<string>(IntakeRunStore.RunState));
        state.InferredRequestType = "nda";
        run[IntakeRunStore.RunState] = state.Serialize();
        world.Bed.Dataverse.Seed(run);
        var request = world.Bed.Dataverse.Get(IntakeRunStore.RequestEntity, RequestId);
        request[IntakeRunStore.RequestType] = new OptionSetValue(FrontDoorIntake.NdaRequestType);
        world.Bed.Dataverse.Seed(request);
        var writes = world.Writes.Count;

        var typed = await world.Submit(type: FrontDoorIntake.NdaRequestType);

        typed.Outcome.Should().Be(IntakeSubmitOutcome.KeyReused, "the key was used for an untyped submission; the type on the request is the run's, not the requester's");
        world.Writes.Should().HaveCount(writes);
        world.RunJobsSent.Should().Be(1);
    }

    [Fact]
    public async Task Submit_AnNdaReviewOfAFileThatIsNotADocx_IsNotReviewable_AndCreatesNothing()
    {
        var world = new IntakeSubmitTestWorld();

        var result = await world.Submit(type: FrontDoorIntake.NdaRequestType, fileName: "Acme NDA.pdf");

        result.Outcome.Should().Be(IntakeSubmitOutcome.NotReviewable);
        world.Writes.Should().BeEmpty("nothing is created for a file the chosen type's harness cannot review");
        world.Uploads.Should().BeEmpty();
        world.OwnerQuestions.Should().BeEmpty();
        world.RunJobsSent.Should().Be(0);
    }

    [Fact]
    public async Task Submit_AnUntypedSubmitOfAFileThatIsNotADocx_IsAccepted()
    {
        var world = new IntakeSubmitTestWorld();

        var result = await world.Submit(type: null, fileName: "Acme NDA.pdf");

        result.Outcome.Should().Be(IntakeSubmitOutcome.Accepted, "an untyped request asks for no review: its run triages a file no harness can review");
        world.RunJobsSent.Should().Be(1);
    }

    [Fact]
    public async Task Submit_TwoPeopleWithTheSameKey_AreTwoRequests()
    {
        var world = new IntakeSubmitTestWorld();
        var first = await world.Submit();

        var second = await world.Service().SubmitAsync(
            new IntakeSubmission(IntakeSubmitEndpoints.ConsolePass, IntakeChannels.Console,
                new IntakeSubmitCaller("7a1c0000-0000-4000-8000-000000000002", TenantOid), Key, SourceKey, null,
                new IntakeSubmitFile(FileName, [1, 2, 3], null), new IntakeFileOrigin.OwnUpload()),
            null, CancellationToken.None);

        second.Outcome.Should().Be(IntakeSubmitOutcome.Accepted);
        second.RequestId.Should().NotBe(first.RequestId, "the request id is named by the caller as well as the key");
    }

    [Theory]
    [InlineData("secure")]
    [InlineData("no-container")]
    [InlineData("fail-closed")]
    public async Task Submit_AContainerThatIsNotUsable_IsRefusedBeforeTheUpload_AndCreatesNoDocumentAndNoRun(string kind)
    {
        var world = new IntakeSubmitTestWorld(containerOfBusinessUnit: kind == "no-container" ? null : ContainerId);
        if (kind is "secure" or "fail-closed")
        {
            world.Registry.Setup(r => r.ClassifyEntityAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(EntitySecurability.Securable);
            world.Registry.Setup(r => r.GetSecurableContainerOwnersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(TestEntityCatalog.EverySecurableTableOwnsAContainer);
            world.Bed.Dataverse.PlatformDefaults[IntakeRunStore.RequestEntity] = row =>
            {
                row["owningbusinessunit"] = new EntityReference("businessunit", BusinessUnitId);
                row["sprk_issecure"] = true;
                if (kind == "secure")
                {
                    row["sprk_containerid"] = "b!the-requests-own-container";
                }
            };
        }

        var result = await world.Submit();

        result.Outcome.Should().Be(IntakeSubmitOutcome.ContainerRefused);
        world.Uploads.Should().BeEmpty("the container is decided before a byte is written");
        world.DocumentCreates.Should().BeEmpty();
        world.Writes.Should().OnlyContain(w => w.Entity == IntakeRunStore.RequestEntity && w.Id == RequestId, "only the draft request exists; no document, no run");
        world.Bed.Dataverse.Get(IntakeRunStore.RequestEntity, RequestId).Contains(IntakeRunStore.RequestIntakeStage).Should().BeFalse("it never entered the pipeline");
        world.Bed.Enqueued.Should().BeEmpty();
    }

    [Fact]
    public async Task Submit_NoOwnerForTheActingUser_CreatesNothing()
    {
        var world = new IntakeSubmitTestWorld { Owner = RecordOwnerResolution.Refused(RecordOwnerRefusal.ActingUserUnresolved, "no systemuser") };

        var result = await world.Submit();

        result.Outcome.Should().Be(IntakeSubmitOutcome.OwnerUnresolved);
        result.RefusalCode.Should().Be(RecordOwnerRefusal.ActingUserUnresolved);
        world.Writes.Should().BeEmpty("a refused owner creates no request, no document and no run");
        world.Uploads.Should().BeEmpty();
        world.Bed.Enqueued.Should().BeEmpty();
    }

    [Fact]
    public async Task Submit_AnOwnedAnswerWithNoTeam_IsRefused_AndCreatesNothing()
    {
        var world = new IntakeSubmitTestWorld { Owner = new RecordOwnerResolution(RecordOwnerOutcome.Owned, null, null, null) };

        var result = await world.Submit();

        result.Outcome.Should().Be(IntakeSubmitOutcome.OwnerUnresolved);
        world.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Submit_AFaultedUpload_IsUnavailable_AndTheSameKeyResumesAndCompletes()
    {
        var world = new IntakeSubmitTestWorld { UploadFault = _ => new InvalidOperationException("SYNTHETIC-SPE-FAULT-TEXT") };

        var first = await world.Submit();

        first.Outcome.Should().Be(IntakeSubmitOutcome.Unavailable);
        world.DocumentCreates.Should().BeEmpty("no document row without its bytes");
        world.Bed.Enqueued.Should().BeEmpty();
        world.Bed.Logs.Entries.Select(e => e.Message).Should().NotContain(m => m.Contains("SYNTHETIC-SPE-FAULT-TEXT"), "the fault's text is never logged (ADR-015)");

        world.UploadFault = null;
        var retry = await world.Submit();

        retry.Should().Be(new IntakeSubmitResult(IntakeSubmitOutcome.Accepted, RequestId, DocumentId, RunId, Created: false));
        world.Writes.Count(w => w.Entity == IntakeRunStore.RequestEntity && w.Id == RequestId && w.Fields.ContainsKey("sprk_name")).Should().Be(1, "the request was created once");
        world.DocumentCreates.Should().ContainSingle();
        world.RunJobsSent.Should().Be(1);
    }

    [Fact]
    public async Task Submit_ADocumentCreateThatFaultsBecauseAConcurrentTwinCreatedItFirst_ContinuesAsTheTwin()
    {
        var world = new IntakeSubmitTestWorld
        {
            DocumentCreateFault = new InvalidOperationException("SYNTHETIC-DUPLICATE-KEY"),
            DocumentCreateFaultLeavesRow = true,
        };

        var result = await world.Submit();

        result.Outcome.Should().Be(IntakeSubmitOutcome.Accepted, "the twin's document is on this request, so the click completes instead of answering 503");
        result.DocumentId.Should().Be(DocumentId);
        world.RunJobsSent.Should().Be(1);
        world.Bed.Logs.Entries.Select(e => e.Message).Should().NotContain(m => m.Contains("SYNTHETIC-DUPLICATE-KEY"), "the fault's text is never logged (ADR-015)");
    }

    [Fact]
    public async Task Submit_ADocumentCreateThatFaultsWithNoDocumentThere_IsStillUnavailable()
    {
        var world = new IntakeSubmitTestWorld
        {
            DocumentCreateFault = new InvalidOperationException("SYNTHETIC-DATAVERSE-FAULT"),
            DocumentCreateFaultLeavesRow = false,
        };

        var result = await world.Submit();

        result.Outcome.Should().Be(IntakeSubmitOutcome.Unavailable);
        world.RunJobsSent.Should().Be(0, "no run starts before the document exists");
    }

    [Fact]
    public async Task Submit_ADocumentCreatedButNotMarkedAsHavingItsFile_IsCompletedByTheRetry_WithoutASecondUpload()
    {
        var world = new IntakeSubmitTestWorld();
        world.Documents.Setup(d => d.UpdateDocumentAsync(It.IsAny<string>(), It.IsAny<UpdateDocumentRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SYNTHETIC-DATAVERSE-FAULT"));

        var first = await world.Submit();

        first.Outcome.Should().Be(IntakeSubmitOutcome.Unavailable);
        world.DocumentCreates.Should().ContainSingle();
        world.Bed.Enqueued.Should().BeEmpty("the run starts only after the document is complete");

        world.Documents.Setup(d => d.UpdateDocumentAsync(It.IsAny<string>(), It.IsAny<UpdateDocumentRequest>(), It.IsAny<CancellationToken>()))
            .Callback((string id, UpdateDocumentRequest _, CancellationToken _) =>
            {
                var row = world.Bed.Dataverse.Get(IntakeRunStore.DocumentEntity, Guid.Parse(id));
                row["sprk_hasfile"] = true;
                world.Bed.Dataverse.Seed(row);
            })
            .Returns(Task.CompletedTask);
        var retry = await world.Submit();

        retry.Outcome.Should().Be(IntakeSubmitOutcome.Accepted);
        world.Uploads.Should().ContainSingle("the document row is there, so the file is not uploaded again");
        world.DocumentCreates.Should().ContainSingle();
        world.RunJobsSent.Should().Be(1);
    }

    [Fact]
    public async Task Submit_NoSecretReachesTheLogs()
    {
        var world = new IntakeSubmitTestWorld();

        await world.Submit();

        var logged = string.Join("\n", world.Bed.Logs.Entries.Select(e => e.Message));
        logged.Should().NotContain(SecretText).And.NotContain("Acme NDA", "a file's name and bytes are never logged (ADR-015)");
    }

    [Fact]
    public async Task Submit_AnOwnUpload_IsNamedAfterItsFile_AndTheConsolesCreateNamesNoChannel()
    {
        var world = new IntakeSubmitTestWorld();

        await world.Submit();

        var create = world.Writes.First(w => w.Entity == IntakeRunStore.RequestEntity && w.Id == RequestId);
        create.Fields["sprk_name"].Should().Be("Acme NDA");
        create.Fields.Should().NotContainKey(IntakeRunStore.RequestChannel, "the Console's channel is written when the request is opened");
        world.DocumentCreates.Should().ContainSingle().Which.AccessPermission.Should().BeNull();
    }

    [Fact]
    public void ASubmission_SaysWhereItsFileComesFrom_AndACopyBringsItsQuestion()
    {
        var withoutOrigin = () => new IntakeSubmission(IntakeSubmitEndpoints.ConsolePass, IntakeChannels.Console, Caller, Key, SourceKey, null,
            new IntakeSubmitFile(FileName, [1], null), null!);
        var withoutQuestion = () => new IntakeFileOrigin.StoredDocument(Guid.NewGuid(), null!);
        var withoutDocument = () => new IntakeFileOrigin.StoredDocument(Guid.Empty, _ => Task.FromResult<IntakeFilingAnswer>(new IntakeFilingAnswer.NotTold()));

        withoutOrigin.Should().Throw<ArgumentNullException>();
        withoutQuestion.Should().Throw<ArgumentNullException>();
        withoutDocument.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(100000002, 1)]
    [InlineData(100000002, 2)]
    [InlineData(7, 2)]
    public async Task Submit_ACopyWhoseQuestionAnswersRestrictedOrAnUnknownLevel_IsNotCopied(int level, int atQuestion)
    {
        // The filing question never answers yes with such a level; the submit does not rely on that.
        var world = new IntakeSubmitTestWorld();
        var asked = 0;

        var result = await world.Service().SubmitAsync(
            new IntakeSubmission(IntakeDocumentSubmit.Pass, IntakeChannels.Copilot, Caller, Key, SourceKey, null, new IntakeSubmitFile(FileName, [1], null),
                new IntakeFileOrigin.StoredDocument(Guid.NewGuid(), _ => Task.FromResult<IntakeFilingAnswer>(
                    new IntakeFilingAnswer.Yes(++asked == atQuestion ? level : Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Standard)))),
            null, CancellationToken.None);

        result.Outcome.Should().Be(IntakeSubmitOutcome.SourceRefused);
        asked.Should().Be(atQuestion);
        world.Uploads.Should().BeEmpty();
        world.RunJobsSent.Should().Be(0);
    }

    [Fact]
    public void Ids_AreDeterministic_AndTellCallersKeysAndFilesApart()
    {
        IntakeRequestSubmitService.RequestIdFor(Caller, Key).Should().Be(IntakeRequestSubmitService.RequestIdFor(Caller, Key));
        IntakeRequestSubmitService.RequestIdFor(Caller, Key).Should().NotBe(IntakeRequestSubmitService.RequestIdFor(Caller, "key-0002"));
        IntakeRequestSubmitService.RequestIdFor(Caller, Key).Should().NotBe(IntakeRequestSubmitService.RequestIdFor(new IntakeSubmitCaller("7a1c0000-0000-4000-8000-000000000002", TenantOid), Key));
        IntakeRequestSubmitService.RequestIdFor(Caller, Key).Should().Be(
            IntakeRequestSubmitService.RequestIdFor(new IntakeSubmitCaller(Oid.ToUpperInvariant(), TenantOid.ToUpperInvariant()), Key), "object ids compare without case");
        IntakeRequestSubmitService.DocumentIdFor(RequestId, SourceKey).Should().NotBe(IntakeRequestSubmitService.DocumentIdFor(RequestId, "another"));
    }
}
