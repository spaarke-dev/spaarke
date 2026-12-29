// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/Communication/**`
//   - Justification: spaarke-intake-pipeline-r1 task 041 (FR-18) — a person accepts or dismisses the "Submit as request" suggestion of an
//     email: what is written, and that nothing is written after each refusal (SubmitAsRequestWorld: real services over in-memory boundaries).

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Core.Auth;
using Sprk.Bff.Api.Api.Intake;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;
using World = Sprk.Bff.Api.Tests.Services.Communication.SubmitAsRequestWorld;

namespace Sprk.Bff.Api.Tests.Services.Communication;

public sealed class SubmitAsRequestProposalTests
{
    private const int Applied = 100000005;
    private const int Dismissed = 100000004;

    internal static async Task<SdapProblemException> RefusalOf<T>(Func<Task<T>> act) =>
        (await act.Should().ThrowAsync<SdapProblemException>()).Which;

    // ── Accept ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Accept_MakesOneConsoleRequestAndOneRunOfThePerson_AndRecordsIt()
    {
        var world = new World();

        var result = await world.AcceptAsync();

        result.TargetRecordId.Should().Be(World.RequestId);
        result.FieldsUpdated.Should().BeEmpty();
        var request = world.Requests.Should().ContainSingle().Subject;
        request.Id.Should().Be(World.RequestId, "the email door gives the same email the same request");
        request.GetAttributeValue<OptionSetValue>(IntakeRunStore.RequestChannel).Value.Should().Be(IntakeChannels.Console);
        request.GetAttributeValue<OptionSetValue>(IntakeRunStore.RequestIntakeStage).Value.Should().Be(IntakeRequestStages.Submitted);
        request.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(World.Alex.TeamId);
        request.GetAttributeValue<EntityReference>("sprk_regardingcommunication").Id.Should().Be(World.Email);
        request.Contains("sprk_requestedby").Should().BeFalse("the person answers the sender themselves");
        request.Contains(IntakeRunStore.RequestType).Should().BeFalse();
        var create = world.Dataverse.Writes.First(w => w.Entity == IntakeRunStore.RequestEntity);
        ((OptionSetValue)create.Fields[IntakeRunStore.RequestChannel]!).Value.Should().Be(IntakeChannels.Console, "the create itself carries the channel");

        var run = world.Runs.Should().ContainSingle().Subject;
        run.Id.Should().Be(World.RunId);
        run.GetAttributeValue<EntityReference>(IntakeRunStore.RunInitiatedBy).Id.Should().Be(World.Alex.SystemUserId);
        run.GetAttributeValue<string>(IntakeRunStore.RunCorrelation).Should().Be(World.Email.ToString("D"));
        request.GetAttributeValue<EntityReference>(IntakeRunStore.RequestCurrentRun).Id.Should().Be(run.Id);
        world.Intake.RunJobsSent.Should().Be(1);
        world.Intake.Uploads.Select(u => System.Text.Encoding.UTF8.GetString(u.Bytes)).Should().BeEquivalentTo(
            "BYTES-OF-" + World.ItemOf(World.FirstDocument), "BYTES-OF-" + World.ItemOf(World.SecondDocument));

        var decision = world.Decisions.Should().ContainSingle().Subject;
        decision.Id.Should().Be(result.AuditLogId);
        decision.Id.Should().Be(SubmitAsRequestAccept.AuditRowIdFor(World.Email));
        World.ActionOf(decision).Should().Be(Applied);
        decision.GetAttributeValue<string>("sprk_actor").Should().Be(World.Alex.SystemUserId.ToString());
        decision.GetAttributeValue<string>("sprk_targetrecordid").Should().Be(request.Id.ToString());
        decision.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(World.Alex.TeamId);
        world.ActionSeam.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(InheritedAccessPermission.Standard, InheritedAccessPermission.Standard, null)]
    [InlineData(null, InheritedAccessPermission.Limited, InheritedAccessPermission.Limited)]
    [InlineData(InheritedAccessPermission.Limited, null, InheritedAccessPermission.Limited)]
    public async Task ACopy_StartsWithTheStricterLevelOfItsDocumentAndItsEmail(int? emailLevel, int? documentLevel, int? copyLevel)
    {
        var world = new World();
        SetLevel(world, World.Communication, World.Email, emailLevel);
        SetLevel(world, IntakeRunStore.DocumentEntity, World.FirstDocument, documentLevel);

        await world.AcceptAsync();

        var copies = world.Intake.DocumentCreates.ToDictionary(c => c.Name);
        copies.Should().HaveCount(2);
        IsAt(copies[World.FirstName], copyLevel);
        IsAt(copies[World.SecondName], emailLevel == InheritedAccessPermission.Limited ? emailLevel : null);

        static void IsAt(Spaarke.Dataverse.CreateDocumentRequest copy, int? level)
        {
            copy.AccessPermission.Should().Be(level);
            copy.AccessInheritanceRecord.Should().Be(
                level is { } own ? Sprk.Bff.Api.Services.Access.AccessInheritance.OwnNarrowing(own).Serialize() : null, "the level goes with its record");
        }
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData(InheritedAccessPermission.Limited, null, true)]
    [InlineData(null, InheritedAccessPermission.Limited, true)] // only the second of the two files
    public async Task ARequestWithALimitedCopy_IsNotNamedAfterAFile(int? emailLevel, int? secondDocumentLevel, bool neutral)
    {
        var world = new World();
        SetLevel(world, World.Communication, World.Email, emailLevel);
        SetLevel(world, IntakeRunStore.DocumentEntity, World.SecondDocument, secondDocumentLevel);

        await world.AcceptAsync();

        var request = world.Requests.Should().ContainSingle().Subject;
        request.GetAttributeValue<string>("sprk_name").Should().Be(neutral
            ? $"Email request {request.GetAttributeValue<DateTime>("createdon"):yyyy-MM-dd}"
            : Path.GetFileNameWithoutExtension(World.FirstName));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACopy_WhoseLevelCannotBeTold_IsNotMade(bool ofTheEmail)
    {
        var world = new World();
        var (table, id) = ofTheEmail ? (World.Communication, World.Email) : (IntakeRunStore.DocumentEntity, World.FirstDocument);
        world.Dataverse.Mock.Setup(d => d.RetrieveAsync(
                table, id, It.Is<string[]>(columns => columns.SequenceEqual(new[] { InheritedAccessPermission.Column })), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("down"));

        (await RefusalOf(() => world.AcceptAsync())).StatusCode.Should().Be(503);

        world.Intake.Uploads.Should().BeEmpty();
        world.Intake.DocumentCreates.Should().BeEmpty();
        world.Runs.Should().BeEmpty();
    }

    private static void SetLevel(World world, string table, Guid id, int? level) =>
        world.Set(table, id, InheritedAccessPermission.Column, level is { } value ? new OptionSetValue(value) : null);

    [Fact]
    public async Task AnEmailWithoutAttachments_IsSubmittedWithNoFile()
    {
        var world = new World();
        RemoveTheAttachments(world);
        world.Set(World.Communication, World.Email, "sprk_hasattachments", false);

        await world.AcceptAsync();

        world.Runs.Should().ContainSingle();
        world.Intake.Uploads.Should().BeEmpty();
        world.Decisions.Should().ContainSingle();
    }

    private static void RemoveTheAttachments(World world)
    {
        foreach (var row in world.Dataverse.All(World.Attachment))
            world.Set(World.Attachment, row.Id, World.Communication, null);
    }

    public enum Refusal
    {
        AValueInTheBody, TheDoorIsOff, NoToken, NoRightToCreateARequest, NoRightToCreateADocument, ARightNotTold,
        OneFileUnreadable, AReadNotTold, AReadFault,
        ASecureEmail, ARestrictedEmail, AFilingNotComplete, AFilingNotWritten, AnIntakeMailboxReceivedIt, TheMailboxesNotTold,
        ADocumentRestrictedItself, ADocumentUnderASecureMatter, ADocumentUnderARestrictedMatter, ADocumentsFilingNotTold,
        ADocumentOfASecureEmail, ADocumentOfARestrictedRequest, ACopyOfASecureDocument, ADocumentOfAnActivity, ADocumentWhoseRegardingIsNotTold,
        ARegardingTypeWithoutARecord,
        AlreadyDismissed, DismissedWhileTheFilesAreRead, TooManyFiles, AnAttachmentWithoutADocument, AttachmentsNotStored, AnInactiveDocument,
        AFileInAnotherPlace, AFilesPlaceNotTold, AFileThatIsGone, AFileNotRead, TheAttachmentsNotTold,
        NoStorage, TheStorageNotTold, APersonWhoMayNotStore, NoOwnerForTheRequest, NoOwnerForTheDecision, TheRequestNotTold,
    }

    [Theory]
    [InlineData(Refusal.AValueInTheBody, 422, SubmitAsRequestAccept.OverrideRefusedCode)]
    [InlineData(Refusal.TheDoorIsOff, 503, IntakeSubmitEndpoints.DisabledCode)]
    [InlineData(Refusal.NoToken, 403, IntakeSubmitEndpoints.ForbiddenCode)]
    [InlineData(Refusal.NoRightToCreateARequest, 403, IntakeSubmitEndpoints.ForbiddenCode)]
    [InlineData(Refusal.NoRightToCreateADocument, 403, IntakeSubmitEndpoints.ForbiddenCode)]
    [InlineData(Refusal.ARightNotTold, 503, IntakeSubmitEndpoints.UnavailableCode)]
    [InlineData(Refusal.OneFileUnreadable, 403, IntakeSubmitEndpoints.ForbiddenCode)]
    [InlineData(Refusal.AReadNotTold, 503, IntakeSubmitEndpoints.UnavailableCode)]
    [InlineData(Refusal.AReadFault, 503, IntakeSubmitEndpoints.UnavailableCode)]
    [InlineData(Refusal.ASecureEmail, 409, SubmitAsRequestAccept.EmailRefusedCode)]
    [InlineData(Refusal.ARestrictedEmail, 409, SubmitAsRequestAccept.EmailRefusedCode)]
    [InlineData(Refusal.AFilingNotComplete, 409, SubmitAsRequestAccept.EmailRefusedCode)]
    [InlineData(Refusal.AFilingNotWritten, 503, IntakeSubmitEndpoints.UnavailableCode)]
    [InlineData(Refusal.AnIntakeMailboxReceivedIt, 409, SubmitAsRequestAccept.EmailRefusedCode)]
    [InlineData(Refusal.TheMailboxesNotTold, 503, IntakeSubmitEndpoints.UnavailableCode)]
    [InlineData(Refusal.ADocumentRestrictedItself, 409, SubmitAsRequestAccept.EmailRefusedCode)]
    [InlineData(Refusal.ADocumentUnderASecureMatter, 409, SubmitAsRequestAccept.EmailRefusedCode)]
    [InlineData(Refusal.ADocumentUnderARestrictedMatter, 409, SubmitAsRequestAccept.EmailRefusedCode)]
    [InlineData(Refusal.ADocumentsFilingNotTold, 503, IntakeSubmitEndpoints.UnavailableCode)]
    [InlineData(Refusal.ADocumentOfASecureEmail, 409, SubmitAsRequestAccept.EmailRefusedCode)]
    [InlineData(Refusal.ADocumentOfARestrictedRequest, 409, SubmitAsRequestAccept.EmailRefusedCode)]
    [InlineData(Refusal.ACopyOfASecureDocument, 409, SubmitAsRequestAccept.EmailRefusedCode)]
    [InlineData(Refusal.ADocumentOfAnActivity, 503, IntakeSubmitEndpoints.UnavailableCode)]
    [InlineData(Refusal.ADocumentWhoseRegardingIsNotTold, 503, IntakeSubmitEndpoints.UnavailableCode)]
    [InlineData(Refusal.ARegardingTypeWithoutARecord, 409, SubmitAsRequestAccept.EmailRefusedCode)]
    [InlineData(Refusal.AlreadyDismissed, 409, "PROPOSAL_ALREADY_RESOLVED")]
    [InlineData(Refusal.DismissedWhileTheFilesAreRead, 409, "PROPOSAL_ALREADY_RESOLVED")]
    [InlineData(Refusal.TooManyFiles, 409, SubmitAsRequestAccept.FilesRefusedCode)]
    [InlineData(Refusal.AnAttachmentWithoutADocument, 409, SubmitAsRequestAccept.FilesRefusedCode)]
    [InlineData(Refusal.AttachmentsNotStored, 409, SubmitAsRequestAccept.FilesRefusedCode)]
    [InlineData(Refusal.AnInactiveDocument, 409, SubmitAsRequestAccept.FilesRefusedCode)]
    [InlineData(Refusal.AFileInAnotherPlace, 409, SubmitAsRequestAccept.FilesRefusedCode)]
    [InlineData(Refusal.AFilesPlaceNotTold, 503, IntakeSubmitEndpoints.UnavailableCode)]
    [InlineData(Refusal.AFileThatIsGone, 409, SubmitAsRequestAccept.FilesRefusedCode)]
    [InlineData(Refusal.AFileNotRead, 503, IntakeSubmitEndpoints.UnavailableCode)]
    [InlineData(Refusal.TheAttachmentsNotTold, 503, IntakeSubmitEndpoints.UnavailableCode)]
    [InlineData(Refusal.NoStorage, 422, IntakeSubmitEndpoints.ContainerRefusedCode)]
    [InlineData(Refusal.TheStorageNotTold, 503, IntakeSubmitEndpoints.UnavailableCode)]
    [InlineData(Refusal.APersonWhoMayNotStore, 422, IntakeSubmitEndpoints.ContainerRefusedCode)]
    [InlineData(Refusal.NoOwnerForTheRequest, 403, IntakeSubmitEndpoints.ForbiddenCode)]
    [InlineData(Refusal.NoOwnerForTheDecision, 409, RecordOwnerRefusal.ParentUndetermined)]
    [InlineData(Refusal.TheRequestNotTold, 503, IntakeSubmitEndpoints.UnavailableCode)]
    public async Task ARefusedAccept_CreatesNothing_AndNamesNothing(Refusal refusal, int status, string code)
    {
        var world = new World();
        await ArrangeAsync(world, refusal);
        var decisions = refusal == Refusal.DismissedWhileTheFilesAreRead ? 1 : world.Decisions.Count;

        var answer = await RefusalOf(() => world.AcceptAsync(value: refusal == Refusal.AValueInTheBody ? "2026-09-20" : null));

        answer.StatusCode.Should().Be(status);
        answer.Code.Should().Be(code);
        world.Requests.Should().BeEmpty();
        world.Runs.Should().BeEmpty();
        world.Intake.Uploads.Should().BeEmpty();
        world.Intake.DocumentCreates.Should().BeEmpty();
        world.Intake.RunJobsSent.Should().Be(0);
        world.Decisions.Should().HaveCount(decisions, "a refusal records no decision");
        world.ActionSeam.VerifyNoOtherCalls();
        var said = $"{answer.Title} {answer.Detail}";
        ShouldNameNothingOfTheEmail(said);
        ShouldNameNothingOfTheEmail(world.Intake.Bed.Logs.AllText());
        foreach (var id in new[] { World.FirstDocument, World.SecondDocument, World.SecureMatter, World.RestrictedMatter })
            said.Should().NotContain(id.ToString("D")).And.NotContain(id.ToString("N"));
    }

    private static async Task ArrangeAsync(World world, Refusal refusal)
    {
        const string email = World.Communication;
        const string document = IntakeRunStore.DocumentEntity;
        switch (refusal)
        {
            case Refusal.TheDoorIsOff:
                world.Intake.Bed.Options.CurrentValue.Doors.Clear();
                break;
            case Refusal.NoToken:
                world.HasToken = false;
                break;
            case Refusal.NoRightToCreateARequest:
                world.Privileges["prvCreatesprk_ServiceRequest"] = CallerPrivilegeAnswer.NotHeld;
                break;
            case Refusal.NoRightToCreateADocument:
                world.Privileges["prvCreatesprk_Document"] = CallerPrivilegeAnswer.NotHeld;
                break;
            case Refusal.ARightNotTold:
                world.Privileges["prvCreatesprk_Document"] = CallerPrivilegeAnswer.Faulted;
                break;
            case Refusal.OneFileUnreadable:
                world.DocumentRead = id => id == World.SecondDocument ? World.Denied : World.Allowed;
                break;
            case Refusal.AReadNotTold:
                world.DocumentRead = _ => new AuthorizationResult { IsAllowed = false, ReasonCode = AuthorizationResult.SystemFailureReasonCode, RuleName = "test" };
                break;
            case Refusal.AReadFault:
                world.DocumentRead = _ => throw new TimeoutException(World.FirstName);
                break;
            case Refusal.ASecureEmail:
                world.FileUnder(email, World.Email, World.SecureMatter);
                break;
            case Refusal.ARestrictedEmail:
                world.FileUnder(email, World.Email, World.RestrictedMatter);
                break;
            case Refusal.AFilingNotComplete:
                world.Set(email, World.Email, "sprk_associationprovenance", IntakeMailboxStepTests.Trail(incomplete: true));
                break;
            case Refusal.AFilingNotWritten:
                world.Set(email, World.Email, "sprk_associationprovenance", null);
                break;
            case Refusal.AnIntakeMailboxReceivedIt:
                world.Set(IntakeMailboxStep.MailboxEntity, World.Account, IntakeMailboxStep.IsIntakeMailbox, true);
                break;
            case Refusal.TheMailboxesNotTold:
                world.Unlisted(IntakeMailboxStep.MailboxEntity);
                break;
            case Refusal.ADocumentRestrictedItself:
                world.Set(document, World.SecondDocument, "sprk_accesspermission", new OptionSetValue(InheritedAccessPermission.Restricted));
                break;
            case Refusal.ADocumentUnderASecureMatter:
                world.FileUnder(document, World.SecondDocument, World.SecureMatter);
                break;
            case Refusal.ADocumentUnderARestrictedMatter:
                world.FileUnder(document, World.SecondDocument, World.RestrictedMatter);
                break;
            case Refusal.ADocumentsFilingNotTold:
                world.FileUnder(document, World.SecondDocument, World.SecureMatter);
                world.Unreadable(World.Matter, World.SecureMatter);
                break;
            case Refusal.ADocumentOfASecureEmail:
                var other = SeedAnotherEmail(world);
                world.FileUnder(email, other, World.SecureMatter);
                world.Set(document, World.SecondDocument, CrossPathLink.LinkedCommunicationAttribute, new EntityReference(email, other));
                break;
            case Refusal.ADocumentOfARestrictedRequest:
                world.Set(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId, "sprk_accesspermission", new OptionSetValue(InheritedAccessPermission.Restricted));
                world.Set(document, World.SecondDocument, "sprk_relatedservicerequest", new EntityReference(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId));
                break;
            case Refusal.ACopyOfASecureDocument:
                var canonical = Guid.NewGuid();
                world.Dataverse.Seed(new Entity(document, canonical));
                world.FileUnder(document, canonical, World.SecureMatter);
                world.Set(document, World.SecondDocument, "sprk_canonicaldocument", new EntityReference(document, canonical));
                break;
            case Refusal.ADocumentOfAnActivity:
                world.Set(document, World.SecondDocument, "sprk_email", new EntityReference("email", Guid.NewGuid()));
                break;
            case Refusal.ADocumentWhoseRegardingIsNotTold:
                world.Set(document, World.SecondDocument, "sprk_regardingrecordid", Guid.NewGuid().ToString("D"));
                break;
            case Refusal.AlreadyDismissed:
                await world.DismissAsync(World.Robin);
                break;
            case Refusal.DismissedWhileTheFilesAreRead:
                world.DuringTheRead = () => world.DismissAsync(World.Robin);
                break;
            case Refusal.TooManyFiles:
                for (var more = 0; more < IntakeMailboxStep.MaxFiles - 1; more++)
                    world.SeedAttachment(Guid.NewGuid(), $"more-{more}.pdf");
                break;
            case Refusal.AnAttachmentWithoutADocument:
                world.Set(World.Attachment, world.Dataverse.All(World.Attachment)[0].Id, document, null);
                break;
            case Refusal.ARegardingTypeWithoutARecord:
                world.Set(email, World.Email, "sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", Guid.NewGuid()));
                break;
            case Refusal.AttachmentsNotStored:
                RemoveTheAttachments(world);
                break;
            case Refusal.AnInactiveDocument:
                world.Set(document, World.SecondDocument, "statecode", new OptionSetValue(1));
                break;
            case Refusal.AFileInAnotherPlace:
                world.Set(document, World.SecondDocument, "sprk_graphdriveid", "b!another-drive");
                break;
            case Refusal.AFilesPlaceNotTold:
                world.Pointers.ItemReadFault = new TimeoutException("down");
                break;
            case Refusal.AFileThatIsGone:
                world.Download = _ => null;
                break;
            case Refusal.AFileNotRead:
                world.Download = _ => throw new TimeoutException(World.FirstName);
                break;
            case Refusal.TheAttachmentsNotTold:
                world.Unlisted(World.Attachment);
                break;
            case Refusal.NoStorage:
                world.Set("businessunit", IntakeSubmitTestWorld.BusinessUnitId, "sprk_containerid", null);
                break;
            case Refusal.TheStorageNotTold:
                world.Unreadable("businessunit", IntakeSubmitTestWorld.BusinessUnitId);
                break;
            case Refusal.APersonWhoMayNotStore:
                world.Set("systemuser", World.Alex.SystemUserId, "sprk_isexternal", true);
                break;
            case Refusal.NoOwnerForTheRequest:
                world.RequestOwner = new RecordOwnerResolution(RecordOwnerOutcome.Refused, null, RecordOwnerRefusal.ActingUserUnresolved, "test");
                break;
            case Refusal.NoOwnerForTheDecision:
                world.DecisionOwner = new RecordOwnerResolution(RecordOwnerOutcome.Refused, null, RecordOwnerRefusal.ParentUndetermined, "test");
                break;
            case Refusal.TheRequestNotTold:
                world.Unreadable(IntakeRunStore.RequestEntity, World.RequestId);
                break;
        }
    }

    /// <summary>Another stored email, filed on nothing.</summary>
    private static Guid SeedAnotherEmail(World world)
    {
        var row = new Entity(World.Communication, Guid.NewGuid());
        foreach (var column in new[] { "sprk_direction", "sprk_associationprovenance" })
            row[column] = world.Dataverse.Get(World.Communication, World.Email)[column];
        world.Dataverse.Seed(row);
        return row.Id;
    }

    /// <summary>What an email's document names in practice: its own email and archive, an ordinary matter, and the same file of another ordinary email.</summary>
    [Fact]
    public async Task DocumentsThatNameOnlyOrdinaryRecords_AreAccepted()
    {
        var world = new World();
        var matter = Guid.NewGuid();
        var canonical = Guid.NewGuid();
        world.Dataverse.Seed(new Entity(World.Matter, matter) { ["sprk_issecure"] = false });
        world.Dataverse.Seed(new Entity(IntakeRunStore.DocumentEntity, canonical)
        {
            [CrossPathLink.LinkedCommunicationAttribute] = new EntityReference(World.Communication, SeedAnotherEmail(world)),
        });
        world.FileUnder(IntakeRunStore.DocumentEntity, World.FirstDocument, matter);
        world.Set(IntakeRunStore.DocumentEntity, World.FirstDocument, "sprk_regardingrecordid", matter.ToString("D"));
        world.Set(IntakeRunStore.DocumentEntity, World.SecondDocument, "sprk_canonicaldocument", new EntityReference(IntakeRunStore.DocumentEntity, canonical));

        await world.AcceptAsync();

        world.Runs.Should().ContainSingle();
        world.Intake.DocumentCreates.Should().HaveCount(2);
    }

    private static void ShouldNameNothingOfTheEmail(string text) => text.Should()
        .NotContain("PRIVATE").And.NotContain(World.Sender).And.NotContain(World.OfficeMailbox).And.NotContain("BYTES-OF");

    [Fact]
    public async Task ACallerWhoIsNoKnownUser_IsRefused()
    {
        var world = new World();

        var answer = await RefusalOf(() => world.Proposals(isKnown: false).ApplyAsync(World.Suggestion, null, null, CancellationToken.None));

        answer.StatusCode.Should().Be(403);
        world.Requests.Should().BeEmpty();
        world.Decisions.Should().BeEmpty();
    }

    [Fact]
    public async Task NothingOfTheEmail_IsInTheLogsOrInTheDecision()
    {
        var world = new World();

        await world.AcceptAsync();

        ShouldNameNothingOfTheEmail(world.Intake.Bed.Logs.AllText());
        var decision = world.Decisions.Single();
        ShouldNameNothingOfTheEmail(string.Join("|", decision.Attributes.Select(a => $"{a.Key}={a.Value}")));
        decision.GetAttributeValue<string>("sprk_name").Should().Be(SubmitAsRequestAccept.AuditRowName);
    }

    // ── One request per email ────────────────────────────────────────────────────────────────────────────────────

    private static void SeedDoorRequest(World world) =>
        world.Dataverse.Seed(new Entity(IntakeRunStore.RequestEntity, World.RequestId)
        {
            ["sprk_regardingcommunication"] = new EntityReference(World.Communication, World.Email),
        });

    private static async Task ShouldChangeNothingAsync<T>(World world, Func<Task<T>> act)
    {
        var writes = world.Dataverse.Writes.Count;
        var uploads = world.Intake.Uploads.Count;

        var answer = await RefusalOf(act);

        answer.StatusCode.Should().Be(409);
        answer.Code.Should().Be(SubmitAsRequestAccept.AlreadySubmittedCode);
        world.Dataverse.Writes.Should().HaveCount(writes);
        world.Intake.Uploads.Should().HaveCount(uploads);
    }

    [Fact]
    public async Task ARequestOfTheEmailDoor_StaysAsItIs()
    {
        var world = new World();
        SeedDoorRequest(world);

        await ShouldChangeNothingAsync(world, () => world.AcceptAsync());
    }

    [Fact]
    public async Task ARequestOfTheEmailDoor_ThatAppearsJustBeforeTheCreate_IsNotTakenOver()
    {
        var world = new World();
        world.BeforeTheRequestIsCreated = () =>
        {
            SeedDoorRequest(world);
            return Task.CompletedTask;
        };

        var answer = await RefusalOf(() => world.AcceptAsync());

        answer.Code.Should().Be(SubmitAsRequestAccept.AlreadySubmittedCode);
        world.Requests.Should().ContainSingle().Which.Contains(IntakeRunStore.RequestChannel).Should().BeFalse();
        world.Runs.Should().BeEmpty();
        world.Intake.Uploads.Should().BeEmpty();
        world.Decisions.Should().BeEmpty();
    }

    /// <summary>The other way round: the email door's submit meets the request of a person, and the job retries.</summary>
    [Fact]
    public async Task AnAcceptedRequest_IsNotTakenOverByTheEmailDoor()
    {
        var world = new World();
        await world.LeaveARequestWithoutARunAsync();
        var writes = world.Dataverse.Writes.Count;

        var result = await world.Intake.Service().SubmitMailAsync(
            new IntakeMailSubmission(
                IntakeMailboxStep.PassFor(World.Email), new IntakeMailDoor.Email(World.Account, RequesterContactId: null), World.Email,
                RequestType: null, ReplyToRequestId: null, Files: [], (_, _) => Task.FromResult(true)),
            CancellationToken.None);

        result.Outcome.Should().Be(IntakeSubmitOutcome.Unavailable);
        world.Dataverse.Writes.Should().HaveCount(writes);
        world.Runs.Should().BeEmpty();
    }

    [Fact]
    public async Task ASecondPerson_IsToldItIsSubmitted_AndTheFirstPersonGetsTheSameAnswerAgain()
    {
        var world = new World();
        var first = await world.AcceptAsync(World.Alex);

        await ShouldChangeNothingAsync(world, () => world.AcceptAsync(World.Robin));

        var writes = world.Dataverse.Writes.Count;
        (await world.AcceptAsync(World.Alex)).Should().BeEquivalentTo(first);
        world.Dataverse.Writes.Should().HaveCount(writes);
    }

    /// <summary>Robin's whole accept lands inside Alex's: before Alex's create (which then meets a duplicate key), or while Alex's files are copied.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoPeopleAtOnce_MakeOneRequestAndOneRun_AndTheDecisionNamesTheOneWhoMadeTheRun(bool beforeTheCreate)
    {
        var world = new World();
        if (beforeTheCreate)
        {
            world.BeforeTheRequestIsCreated = () => world.AcceptAsync(World.Robin);
        }
        else
        {
            var isStarted = false;
            world.Intake.UploadFault = _ =>
            {
                if (!isStarted)
                {
                    isStarted = true;
                    world.AcceptAsync(World.Robin).GetAwaiter().GetResult();
                }

                return null;
            };
        }

        var answer = await RefusalOf(() => world.AcceptAsync(World.Alex));

        answer.Code.Should().Be(SubmitAsRequestAccept.AlreadySubmittedCode);
        world.Requests.Should().ContainSingle().Which.GetAttributeValue<EntityReference>("ownerid").Id
            .Should().Be((beforeTheCreate ? World.Robin : World.Alex).TeamId, "whoever created it");
        world.Runs.Should().ContainSingle().Which.GetAttributeValue<EntityReference>(IntakeRunStore.RunInitiatedBy).Id.Should().Be(World.Robin.SystemUserId);
        world.Decisions.Should().ContainSingle().Which.GetAttributeValue<string>("sprk_actor").Should().Be(World.Robin.SystemUserId.ToString());
        world.Intake.RunJobsSent.Should().Be(1);
        world.Intake.DocumentCreates.Select(d => d.Id).Distinct().Should().HaveCount(2, "both copy each file to the same document");
    }

    [Fact]
    public async Task ARequestLeftWithoutItsRun_IsFinishedByAnotherPerson_WhoPassesEveryQuestion()
    {
        var world = new World();
        await world.LeaveARequestWithoutARunAsync();

        world.DocumentRead = _ => World.Denied;
        (await RefusalOf(() => world.AcceptAsync(World.Robin))).StatusCode.Should().Be(403);
        world.DocumentRead = null;
        world.Privileges[SubmitAsRequestAccept.CreateRequestPrivilege] = CallerPrivilegeAnswer.NotHeld;
        (await RefusalOf(() => world.AcceptAsync(World.Robin))).StatusCode.Should().Be(403);
        world.Privileges.Clear();
        world.FileUnder(IntakeRunStore.DocumentEntity, World.SecondDocument, World.SecureMatter);
        (await RefusalOf(() => world.AcceptAsync(World.Robin))).Code.Should().Be(SubmitAsRequestAccept.EmailRefusedCode);
        world.Set(IntakeRunStore.DocumentEntity, World.SecondDocument, "sprk_matter", null);
        world.Runs.Should().BeEmpty();
        world.Decisions.Should().BeEmpty();

        await world.AcceptAsync(World.Robin);

        world.Requests.Should().ContainSingle().Which.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(World.Alex.TeamId, "the owner stays as created");
        world.Runs.Should().ContainSingle().Which.GetAttributeValue<EntityReference>(IntakeRunStore.RunInitiatedBy).Id.Should().Be(World.Robin.SystemUserId);
        world.Decisions.Should().ContainSingle().Which.GetAttributeValue<string>("sprk_actor").Should().Be(World.Robin.SystemUserId.ToString());
    }

    [Fact]
    public async Task ARunThatWasNotSent_IsSentByItsPersonsNextAttempt()
    {
        var world = new World();
        await world.LeaveARunThatWasNotSentAsync();
        await ShouldChangeNothingAsync(world, () => world.AcceptAsync(World.Robin));

        await world.AcceptAsync(World.Alex);

        world.Intake.RunJobsSent.Should().Be(1);
        world.Runs.Should().ContainSingle();
        world.Decisions.Should().ContainSingle().Which.GetAttributeValue<string>("sprk_actor").Should().Be(World.Alex.SystemUserId.ToString());
    }

    [Fact]
    public async Task ARunThatWasNotSent_AndMayNotBeAnyMore_IsHeldForAnAdministrator()
    {
        var world = new World();
        await world.LeaveARunThatWasNotSentAsync();
        world.FileUnder(IntakeRunStore.DocumentEntity, World.SecondDocument, World.SecureMatter);

        (await RefusalOf(() => world.AcceptAsync())).Code.Should().Be(SubmitAsRequestAccept.EmailRefusedCode);

        world.Intake.Bed.Run(World.RunId).State.Held.Should().NotBeNull().And.BeOfType<IntakeRunHold>().Which.Code.Should().Be(IntakeRunCodes.EmailNotTaken);
        world.Intake.RunJobsSent.Should().Be(0);
        world.Decisions.Should().BeEmpty();
    }

    /// <summary>Held or not, a run that never did anything keeps nobody from dismissing the suggestion once its request has ended.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARunThatWasNotSent_OfARequestThatHasEnded_IsNoSuccess_AndTheSuggestionCanBeDismissed(bool isHeld)
    {
        var world = new World();
        await world.LeaveARunThatWasNotSentAsync();
        if (isHeld)
            (await world.Intake.Service().HoldRefusedRunAsync(World.RequestId, IntakeMailboxStep.PassFor(World.Email))).Should().BeTrue();
        await ShouldChangeNothingAsync(world, () => world.DismissAsync(World.Robin));

        world.EndTheRequest();

        foreach (var person in new[] { World.Alex, World.Robin })
            (await RefusalOf(() => world.AcceptAsync(person))).Code.Should().Be(SubmitAsRequestAccept.RequestEndedCode);
        world.Decisions.Should().BeEmpty();
        await world.DismissAsync(World.Robin);
        World.ActionOf(world.Decisions.Should().ContainSingle().Subject).Should().Be(Dismissed);
        world.Intake.RunJobsSent.Should().Be(0);
    }

    [Fact]
    public async Task ASentRun_OfARequestThatHasEnded_StillCountsAsSubmitted()
    {
        var world = new World { DecisionFault = new TimeoutException("down") };
        await RefusalOf(() => world.AcceptAsync());
        world.DecisionFault = null;
        world.EndTheRequest();

        await ShouldChangeNothingAsync(world, () => world.DismissAsync(World.Robin));
        await world.AcceptAsync(World.Alex);

        World.ActionOf(world.Decisions.Should().ContainSingle().Subject).Should().Be(Applied);
    }

    /// <summary>No job comes back for an accepted email: a fault after the run's create must not leave the run unsent.</summary>
    [Fact]
    public async Task AFaultWhileTheRunBecomesTheCurrentOne_DoesNotLeaveItUnsent()
    {
        var world = new World();
        world.Dataverse.Mock.Setup(d => d.UpdateIfRowVersionMatchesAsync(
                IntakeRunStore.RequestEntity, World.RequestId, It.IsAny<string>(),
                It.Is<Dictionary<string, object>>(f => f.ContainsKey(IntakeRunStore.RequestCurrentRun)), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("down"));

        await world.AcceptAsync();

        world.Intake.RunJobsSent.Should().Be(1);
        world.Decisions.Should().ContainSingle();
    }

    [Fact]
    public async Task AnAcceptThatStopsWithAPartOfTheFiles_NamesItsRequestInTheLog()
    {
        var world = new World();
        world.Intake.UploadFault = _ =>
        {
            foreach (var document in new[] { World.FirstDocument, World.SecondDocument })
                world.FileUnder(IntakeRunStore.DocumentEntity, document, World.SecureMatter);
            return null;
        };

        await RefusalOf(() => world.AcceptAsync());

        world.Intake.Bed.Logs.AllText().Should().Contain($"not submitted for request {World.RequestId}");
    }

    [Theory]
    [InlineData(false, 409, SubmitAsRequestAccept.EmailRefusedCode)]
    [InlineData(true, 503, IntakeSubmitEndpoints.UnavailableCode)]
    public async Task ADocumentRefiledWhileTheFilesAreCopied_IsNotCopied(bool notTold, int status, string code)
    {
        var world = new World();
        world.Intake.UploadFault = _ =>
        {
            foreach (var document in new[] { World.FirstDocument, World.SecondDocument })
                world.FileUnder(IntakeRunStore.DocumentEntity, document, World.SecureMatter);
            if (notTold)
                world.Unreadable(World.Matter, World.SecureMatter);
            return null;
        };

        var answer = await RefusalOf(() => world.AcceptAsync());

        answer.StatusCode.Should().Be(status);
        answer.Code.Should().Be(code);
        world.Intake.Uploads.Should().ContainSingle();
        world.Runs.Should().BeEmpty();
        world.Decisions.Should().BeEmpty();
    }

    public enum Refiled
    {
        Nothing,
        ADocument,
        ADocumentRestrictedItself,
        TheEmail,
        ADocumentNotTold,
    }

    /// <summary>An administrator's re-drive of the run asks this first (IntakeRunsAdminEndpoints: a false is 409).</summary>
    [Theory]
    [InlineData(Refiled.Nothing, true)]
    [InlineData(Refiled.ADocument, false)]
    [InlineData(Refiled.ADocumentRestrictedItself, false)]
    [InlineData(Refiled.TheEmail, false)]
    [InlineData(Refiled.ADocumentNotTold, false)]
    public async Task TheRunOfAnAcceptedEmail_MayBeReDriven_OnlyWhileTheEmailAndItsDocumentsAreOrdinary(Refiled refiled, bool mayRun)
    {
        var world = new World();
        await world.AcceptAsync();
        var correlation = world.Runs.Single().GetAttributeValue<string>(IntakeRunStore.RunCorrelation);
        IntakeMailboxStep.EmailOfRun(World.RequestId, World.RunId, correlation).Should().Be(World.Email, "the re-drive knows it as an email's run");
        switch (refiled)
        {
            case Refiled.ADocument:
                world.FileUnder(IntakeRunStore.DocumentEntity, World.SecondDocument, World.SecureMatter);
                break;
            case Refiled.ADocumentRestrictedItself:
                world.Set(IntakeRunStore.DocumentEntity, World.SecondDocument, "sprk_accesspermission", new OptionSetValue(InheritedAccessPermission.Restricted));
                break;
            case Refiled.TheEmail:
                world.FileUnder(World.Communication, World.Email, World.SecureMatter);
                break;
            case Refiled.ADocumentNotTold:
                world.FileUnder(IntakeRunStore.DocumentEntity, World.SecondDocument, World.RestrictedMatter);
                world.Unreadable(World.Matter, World.RestrictedMatter);
                break;
        }

        (await world.Step().MayStillRunAsync(World.Email, World.RequestId, CancellationToken.None)).Should().Be(mayRun);
    }

    [Fact]
    public async Task ADecisionThatIsNotRecorded_IsSaidSo_AndTheSamePersonsNextAttemptRecordsIt()
    {
        var world = new World { DecisionFault = new TimeoutException("down") };

        var answer = await RefusalOf(() => world.AcceptAsync());

        answer.StatusCode.Should().Be(500);
        answer.Code.Should().Be(SubmitAsRequestAccept.AuditFailedCode);
        world.Runs.Should().ContainSingle();
        world.Decisions.Should().BeEmpty("the suggestion stays open");

        world.DecisionFault = null;
        var uploads = world.Intake.Uploads.Count;
        (await world.AcceptAsync()).TargetRecordId.Should().Be(World.RequestId);

        world.Decisions.Should().ContainSingle();
        world.Requests.Should().ContainSingle();
        world.Runs.Should().ContainSingle();
        world.Intake.Uploads.Should().HaveCount(uploads);
        world.Intake.RunJobsSent.Should().Be(1);
    }

    // ── The record of a run that another person finds under way ──────────────────────────────────────────────────

    /// <summary>Alex's run is sent and the record of the decision is not written: the suggestion still looks open.</summary>
    private static async Task<World> AStartedRunWithoutItsRecordAsync()
    {
        var world = new World { DecisionFault = new TimeoutException("down") };
        (await RefusalOf(() => world.AcceptAsync(World.Alex))).Code.Should().Be(SubmitAsRequestAccept.AuditFailedCode);
        world.DecisionFault = null;
        world.Decisions.Should().BeEmpty();
        return world;
    }

    [Fact]
    public async Task ASecondPersonsAttempt_RecordsTheDecisionOfThePersonWhoStartedTheRun_AndIsAnsweredAsBefore()
    {
        var world = await AStartedRunWithoutItsRecordAsync();
        var uploads = world.Intake.Uploads.Count;

        var answer = await RefusalOf(() => world.AcceptAsync(World.Robin));

        answer.StatusCode.Should().Be(409);
        answer.Code.Should().Be(SubmitAsRequestAccept.AlreadySubmittedCode);
        var decision = world.Decisions.Should().ContainSingle().Subject;
        decision.Id.Should().Be(SubmitAsRequestAccept.AuditRowIdFor(World.Email));
        World.ActionOf(decision).Should().Be(Applied);
        decision.GetAttributeValue<string>("sprk_actor").Should().Be(World.Alex.SystemUserId.ToString());
        decision.GetAttributeValue<string>("sprk_targetrecordid").Should().Be(World.RequestId.ToString());
        world.Intake.Uploads.Should().HaveCount(uploads);
        world.Intake.RunJobsSent.Should().Be(1);

        // Recorded now: nobody is offered it again, and nothing more is written.
        await ShouldChangeNothingAsync(world, () => world.DismissAsync(World.Robin));
        var asked = world.Intake.OwnerQuestions.Count;
        await ShouldChangeNothingAsync(world, () => world.AcceptAsync(World.Robin));
        world.Intake.OwnerQuestions.Should().HaveCount(asked, "the record is there: nothing more is asked for it");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASecondPersonsAttempt_WhoseRecordCannotBeWritten_IsStillToldItIsSubmitted_AndTheFailureIsLogged(bool ownerRefused)
    {
        var world = await AStartedRunWithoutItsRecordAsync();
        if (ownerRefused)
            world.DecisionOwner = RecordOwnerResolution.Refused("owner-refused-for-the-test", "no owner");
        else
            world.DecisionFault = new TimeoutException("down");

        var answer = await RefusalOf(() => world.AcceptAsync(World.Robin));

        answer.StatusCode.Should().Be(409);
        answer.Code.Should().Be(SubmitAsRequestAccept.AlreadySubmittedCode);
        world.Decisions.Should().BeEmpty();
        world.Intake.Bed.Logs.AllText().Should().Contain($"the decision for request {World.RequestId} was not recorded");
    }

    public enum Initiator
    {
        NotStored,
        NoUserRow,
        AnApplicationUser,
    }

    [Theory]
    [InlineData(Initiator.NotStored)]
    [InlineData(Initiator.NoUserRow)]
    [InlineData(Initiator.AnApplicationUser)]
    public async Task ASecondPersonsAttempt_RecordsNothing_WhenTheRunNamesNoPerson(Initiator initiator)
    {
        var world = await AStartedRunWithoutItsRecordAsync();
        if (initiator == Initiator.AnApplicationUser)
            world.Set("systemuser", World.Alex.SystemUserId, "applicationid", Guid.NewGuid());
        else
            world.Set(IntakeRunStore.RunEntity, World.RunId, IntakeRunStore.RunInitiatedBy,
                initiator == Initiator.NoUserRow ? new EntityReference("systemuser", Guid.NewGuid()) : null);

        await ShouldChangeNothingAsync(world, () => world.AcceptAsync(World.Robin));

        world.Decisions.Should().BeEmpty();
    }

    /// <summary>The first person's retry lands while the second person's attempt is about to write the same record.</summary>
    [Fact]
    public async Task BothPeopleRecordingAtOnce_LeaveOneRecord_AndNeitherGetsAFault()
    {
        var world = await AStartedRunWithoutItsRecordAsync();
        world.BeforeTheDecisionIsWritten = () => world.AcceptAsync(World.Alex);
        var loggedBefore = world.Intake.Bed.Logs.AllText().Length;

        (await RefusalOf(() => world.AcceptAsync(World.Robin))).Code.Should().Be(SubmitAsRequestAccept.AlreadySubmittedCode);

        world.Decisions.Should().ContainSingle().Which.GetAttributeValue<string>("sprk_actor").Should().Be(World.Alex.SystemUserId.ToString());
        world.Intake.Bed.Logs.AllText()[loggedBefore..].Should().NotContain("was not written").And.NotContain("was not recorded");
    }

    [Fact]
    public async Task AnAccept_NeedsItsPerson_AndIsNeverAReply()
    {
        ((Action)(() => _ = new IntakeMailDoor.Accept(IntakeSubmitTestWorld.Caller, Guid.Empty))).Should().Throw<ArgumentException>();

        var world = new World();
        var reply = new IntakeMailSubmission(
            IntakeMailboxStep.PassFor(World.Email), new IntakeMailDoor.Accept(IntakeSubmitTestWorld.Caller, Guid.NewGuid()),
            World.Email, null, Guid.NewGuid(), [], (_, _) => Task.FromResult(true));
        var submit = () => world.Intake.Service().SubmitMailAsync(reply, CancellationToken.None);
        await submit.Should().ThrowAsync<ArgumentException>();
        world.Dataverse.Writes.Should().BeEmpty();
    }

    // ── Dismiss ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Dismiss_WithoutARequest_IsRecordedAsBefore()
    {
        var world = new World();

        await world.DismissAsync();

        World.ActionOf(world.Decisions.Should().ContainSingle().Subject).Should().Be(Dismissed);
    }

    [Theory]
    [InlineData(true)] // accepted, but the decision was not recorded: the suggestion still looks open
    [InlineData(false)] // by the email door
    public async Task Dismiss_OfAnEmailThatHasARequest_IsRefused(bool accepted)
    {
        var world = new World();
        if (accepted)
        {
            world.DecisionFault = new TimeoutException("down");
            await RefusalOf(() => world.AcceptAsync());
            world.DecisionFault = null;
        }
        else
        {
            SeedDoorRequest(world);
        }

        await ShouldChangeNothingAsync(world, () => world.DismissAsync(World.Robin));

        world.Decisions.Should().BeEmpty();
    }

    [Fact]
    public async Task Dismiss_WhenTheRequestCannotBeAsked_IsUnavailable_AndRecordsNothing()
    {
        var world = new World();
        world.Unreadable(IntakeRunStore.RequestEntity, World.RequestId);

        (await RefusalOf(() => world.DismissAsync())).StatusCode.Should().Be(503);

        world.Decisions.Should().BeEmpty();
    }

    [Fact]
    public async Task ARequestWinsOverADismissal_ThatLandedBetweenTheLastQuestionAndTheCreate()
    {
        var world = new World();
        world.BeforeTheRequestIsCreated = () => world.DismissAsync(World.Robin);
        await world.LeaveARequestWithoutARunAsync();
        World.ActionOf(world.Decisions.Should().ContainSingle().Subject).Should().Be(Dismissed);

        await ShouldChangeNothingAsync(world, () => world.DismissAsync(World.Robin));
        await world.AcceptAsync(World.Alex);

        world.Decisions.Select(World.ActionOf).Should().BeEquivalentTo([Dismissed, Applied]);
        world.Runs.Should().ContainSingle();
        await ShouldChangeNothingAsync(world, () => world.AcceptAsync(World.Robin));
    }

    [Fact]
    public async Task APersonWhoDismissesWhileAnotherAccepts_IsToldThatARequestExists()
    {
        var world = new World();
        world.BeforeTheDecisionIsWritten = () => world.AcceptAsync(World.Alex);

        (await RefusalOf(() => world.DismissAsync(World.Robin))).Code.Should().Be(SubmitAsRequestAccept.AlreadySubmittedCode);

        world.Runs.Should().ContainSingle();
    }

    [Fact]
    public async Task ARequestLeftWithoutItsRun_CanBeEnded_AndThenItsSuggestionDismissed()
    {
        var world = new World();
        await world.LeaveARequestWithoutARunAsync();
        (await RefusalOf(() => world.DismissAsync())).Code.Should().Be(SubmitAsRequestAccept.AlreadySubmittedCode);

        world.EndTheRequest();

        (await RefusalOf(() => world.AcceptAsync())).Code.Should().Be(SubmitAsRequestAccept.RequestEndedCode);
        await world.DismissAsync();
        World.ActionOf(world.Decisions.Should().ContainSingle().Subject).Should().Be(Dismissed);
        world.Runs.Should().BeEmpty();
    }
}
