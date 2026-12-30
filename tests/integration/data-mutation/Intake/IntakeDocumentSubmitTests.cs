// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/Intake/**`
//   - Justification: spaarke-intake-pipeline-r1 task 044. A stored document becomes a request, a copy and a run. The real door, filing question,
//     submit service, run starter, run store and container resolver over an in-memory Dataverse.

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Core.Auth;
using Moq;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Intake;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Tests.Services.Communication;
using Xunit;
using World = Sprk.Bff.Api.Tests.Services.Communication.SubmitAsRequestWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>Task 044 (FR-21): the submit of a stored document from Copilot (<see cref="IntakeDocumentSubmit"/>).</summary>
public sealed class IntakeDocumentSubmitTests
{
    private const string Name = "PRIVATE-stored.docx";
    private const string NameAsRequest = "PRIVATE-stored";
    private const string Event = "sprk_event";
    private const int Nda = FrontDoorIntake.NdaRequestType;

    private static readonly Guid Document = Guid.Parse("04400000-0000-4000-8000-0000000000d1");
    private static readonly Guid Other = Guid.Parse("04400000-0000-4000-8000-0000000000d2");
    private static readonly Guid Card = Guid.Parse("04400000-0000-4000-8000-0000000000c1");

    private static World NewWorld(bool on = true)
    {
        var world = new World();
        if (on)
            world.Intake.Bed.Options.CurrentValue.Doors[IntakeDocumentSubmit.DoorName] = true;
        world.SeedDocument(Document, Name);
        world.SeedDocument(Other, "PRIVATE-other.docx");
        return world;
    }

    private static Guid RequestOf(World.Person person, Guid document, Guid card) =>
        IntakeRequestSubmitService.RequestIdFor(World.CallerOf(person), $"copilot|{card.ToString("D").ToLowerInvariant()}|{document:D}");

    private static string? NameOf(World world) => world.Requests.Should().ContainSingle().Subject.GetAttributeValue<string>("sprk_name");

    private static void NothingIsWritten(World world)
    {
        world.Requests.Should().BeEmpty();
        NothingIsCopied(world);
    }

    private static void NothingIsCopied(World world)
    {
        world.Intake.Uploads.Should().BeEmpty();
        world.Intake.DocumentCreates.Should().BeEmpty();
        world.Runs.Should().BeEmpty();
        world.Intake.RunJobsSent.Should().Be(0);
    }

    private static Guid SeedMatter(World world, int? level)
    {
        var matter = new Entity(World.Matter, Guid.NewGuid()) { ["sprk_issecure"] = false };
        if (level is { } value)
            matter[InheritedAccessPermission.Column] = new OptionSetValue(value);
        world.Dataverse.Seed(matter);
        return matter.Id;
    }

    private static void SetLevel(World world, Guid document, int level) =>
        world.Set(IntakeRunStore.DocumentEntity, document, InheritedAccessPermission.Column, new OptionSetValue(level));

    // ── What a submit makes ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Submit_AnOrdinaryDocument_MakesOneCopilotRequest_OneCopy_AndOneRun_OfThePerson_AndLeavesTheOriginalAsItIs()
    {
        var world = NewWorld();
        var before = world.Dataverse.Get(IntakeRunStore.DocumentEntity, Document).Attributes.ToDictionary(a => a.Key, a => a.Value);

        var result = await world.SubmitDocumentAsync(Document, Card);

        var request = world.Requests.Should().ContainSingle().Subject;
        var run = world.Runs.Should().ContainSingle().Subject;
        result.Should().Be(new IntakeDocumentSubmitResult(IntakeDocumentSubmitOutcome.Submitted, request.Id, run.Id, Created: true));
        request.Id.Should().Be(RequestOf(World.Alex, Document, Card));
        request.GetAttributeValue<OptionSetValue>(IntakeRunStore.RequestChannel).Value.Should().Be(IntakeChannels.Copilot);
        request.GetAttributeValue<OptionSetValue>(IntakeRunStore.RequestType).Value.Should().Be(Nda);
        request.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(World.Alex.TeamId);
        request.GetAttributeValue<string>("sprk_name").Should().Be(NameAsRequest);
        request.Contains("sprk_requestedby").Should().BeFalse();
        request.GetAttributeValue<bool>(IntakeStatusNotifier.RequestSendEmailUpdates).Should().BeFalse("status emails stay off for Copilot");

        var upload = world.Intake.Uploads.Should().ContainSingle().Subject;
        upload.Bytes.Should().Equal(System.Text.Encoding.UTF8.GetBytes("BYTES-OF-" + World.ItemOf(Document)));
        var copy = world.Intake.DocumentCreates.Should().ContainSingle().Subject;
        copy.Id.Should().NotBe(Document);
        copy.RelatedServiceRequestId.Should().Be(request.Id);
        copy.AccessPermission.Should().BeNull("an ordinary source writes no level");
        world.Intake.RunJobsSent.Should().Be(1);

        world.Dataverse.Get(IntakeRunStore.DocumentEntity, Document).Attributes.ToDictionary(a => a.Key, a => a.Value)
            .Should().BeEquivalentTo(before);
        world.Dataverse.Writes.Should().NotContain(w => w.Entity == IntakeRunStore.DocumentEntity && w.Id == Document);
    }

    [Fact]
    public async Task Submit_TheChannelIsInTheRequestsCreate()
    {
        var world = NewWorld();

        await world.SubmitDocumentAsync(Document, Card);

        var create = world.Dataverse.Writes.First(w => w.Entity == IntakeRunStore.RequestEntity);
        create.Fields.Should().ContainKey("sprk_name").And.ContainKey(IntakeRunStore.RequestChannel);
    }

    [Fact]
    public async Task Submit_NothingOfTheFileOrItsRecordsIsInTheLogs()
    {
        var world = NewWorld();
        world.FileUnder(IntakeRunStore.DocumentEntity, Other, World.RestrictedMatter);

        await world.SubmitDocumentAsync(Document, Card);
        await world.SubmitDocumentAsync(Other, Card);
        world.Download = _ => throw new InvalidOperationException("PRIVATE-FAULT-TEXT");
        await world.SubmitDocumentAsync(Document, Guid.NewGuid());

        world.Intake.Bed.Logs.AllText().Should().Contain("Copilot submit").And.NotContain("PRIVATE").And.NotContain("BYTES-OF");
    }

    // ── Who may submit ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Submit_WithTheDoorOff_IsDisabled_AndTheConsolesSwitchDoesNotTurnItOn()
    {
        var world = NewWorld(on: false);
        world.Intake.Bed.Options.CurrentValue.IsDoorEnabled(IntakeSubmitEndpoints.DoorName).Should().BeTrue();

        (await world.SubmitDocumentAsync(Document, Card)).Should().Be(new IntakeDocumentSubmitResult(IntakeDocumentSubmitOutcome.Disabled));

        NothingIsWritten(world);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a token that is not the person's")]
    public async Task Submit_WithoutThePersonsOwnToken_IsForbidden(string token)
    {
        var world = NewWorld();

        (await world.SubmitDocumentAsync(Document, Card, token: token)).Outcome.Should().Be(IntakeDocumentSubmitOutcome.Forbidden);

        NothingIsWritten(world);
    }

    [Fact]
    public async Task Submit_SignedOut_IsForbidden()
    {
        var world = NewWorld();

        (await world.SubmitDocumentAsync(Document, Card, person: new World.Person("", Guid.Empty, Guid.Empty))).Outcome.Should().Be(IntakeDocumentSubmitOutcome.Forbidden);

        NothingIsWritten(world);
    }

    [Theory]
    [InlineData(SubmitAsRequestAccept.CreateRequestPrivilege, CallerPrivilegeAnswer.NotHeld, IntakeDocumentSubmitOutcome.Forbidden)]
    [InlineData(SubmitAsRequestAccept.CreateDocumentPrivilege, CallerPrivilegeAnswer.NotHeld, IntakeDocumentSubmitOutcome.Forbidden)]
    [InlineData(SubmitAsRequestAccept.CreateRequestPrivilege, CallerPrivilegeAnswer.Faulted, IntakeDocumentSubmitOutcome.Unavailable)]
    [InlineData(SubmitAsRequestAccept.CreateDocumentPrivilege, CallerPrivilegeAnswer.Faulted, IntakeDocumentSubmitOutcome.Unavailable)]
    public async Task Submit_NeedsBothCreateRights(string privilege, CallerPrivilegeAnswer answer, IntakeDocumentSubmitOutcome expected)
    {
        var world = NewWorld();
        world.Privileges[privilege] = answer;

        (await world.SubmitDocumentAsync(Document, Card)).Outcome.Should().Be(expected);

        NothingIsWritten(world);
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("hidden")]
    [InlineData("unknown")]
    public async Task Submit_ADocumentThatThePersonMayNotRead_IsTheSameNotFound(string why)
    {
        var world = NewWorld();
        var document = why == "unknown" ? Guid.NewGuid() : Document;
        world.DocumentRead = _ => why == "hidden"
            ? new AuthorizationResult { IsAllowed = false, ReasonCode = InternalPlaneDocumentNarrowing.HiddenReasonCode, RuleName = "test" }
            : World.Denied;

        (await world.SubmitDocumentAsync(document, Card)).Should().Be(new IntakeDocumentSubmitResult(IntakeDocumentSubmitOutcome.NotFound));
        (await world.MayReadDocumentAsync(document)).Should().Be(IntakeDocumentRead.NotFound);

        NothingIsWritten(world);
    }

    [Theory]
    [InlineData("incomplete")]
    [InlineData("system failure")]
    [InlineData("fault")]
    [InlineData("external, and not narrowed")]
    public async Task Submit_AReadThatCannotBeTold_IsUnavailable_AndSoIsTheReadStepAlone(string why)
    {
        var world = NewWorld();
        world.IsExternal = why.StartsWith("external", StringComparison.Ordinal);
        world.DocumentRead = _ => why switch
        {
            "incomplete" => new AuthorizationResult { IsAllowed = false, ReasonCode = "test.deny", RuleName = "test", AnswerIncomplete = true },
            "system failure" => new AuthorizationResult { IsAllowed = false, ReasonCode = AuthorizationResult.SystemFailureReasonCode, RuleName = "test" },
            "fault" => throw new TimeoutException("down"),
            _ => World.Allowed,
        };

        (await world.SubmitDocumentAsync(Document, Card)).Outcome.Should().Be(IntakeDocumentSubmitOutcome.Unavailable);
        (await world.MayReadDocumentAsync(Document)).Should().Be(IntakeDocumentRead.Unavailable);

        NothingIsWritten(world);
    }

    [Fact]
    public async Task MayRead_AReadableDocument_IsAllowed_AndWritesNothing()
    {
        var world = NewWorld();

        (await world.MayReadDocumentAsync(Document)).Should().Be(IntakeDocumentRead.Allowed);

        world.Dataverse.Writes.Should().BeEmpty();
    }

    // ── The document question ───────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Files the document so that the question answers no, or cannot be told.</summary>
    private static void File(World world, string how)
    {
        switch (how)
        {
            case "is Restricted itself":
                SetLevel(world, Document, InheritedAccessPermission.Restricted);
                break;
            case "under a Restricted matter":
                world.FileUnder(IntakeRunStore.DocumentEntity, Document, World.RestrictedMatter);
                break;
            case "under a secure matter":
                world.FileUnder(IntakeRunStore.DocumentEntity, Document, World.SecureMatter);
                break;
            case "under an event of a secure matter":
                UnderAnEventOf(world, World.SecureMatter);
                break;
            case "under an event of a Restricted matter":
                UnderAnEventOf(world, World.RestrictedMatter);
                break;
            case "under an email that may belong to a secure matter":
                UnderTheEmail(world);
                world.Set(World.Communication, World.Email, "sprk_associationprovenance",
                    IntakeMailboxStepTests.Trail(candidates: ("sprk_regardingmatter", World.Matter, World.SecureMatter)));
                break;
            case "with a type and no record in its event's pair":
                UnderAnEventOf(world, SeedMatter(world, null));
                world.Set(Event, EventId, "sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", Guid.NewGuid()));
                break;
            case "under a matter that cannot be read":
                var matter = SeedMatter(world, null);
                world.FileUnder(IntakeRunStore.DocumentEntity, Document, matter);
                world.Unreadable(World.Matter, matter);
                break;
            case "under an email whose filing is not written":
                UnderTheEmail(world);
                world.Set(World.Communication, World.Email, "sprk_associationprovenance", null);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(how), how, null);
        }
    }

    private static readonly Guid EventId = Guid.Parse("04400000-0000-4000-8000-0000000000e5");

    private static void UnderAnEventOf(World world, Guid matter)
    {
        world.Dataverse.Seed(new Entity(Event, EventId) { ["sprk_regardingmatter"] = new EntityReference(World.Matter, matter) });
        world.Set(IntakeRunStore.DocumentEntity, Document, "sprk_relatedevent", new EntityReference(Event, EventId));
    }

    private static void UnderTheEmail(World world) =>
        world.Set(IntakeRunStore.DocumentEntity, Document, CrossPathLink.LinkedCommunicationAttribute, new EntityReference(World.Communication, World.Email));

    public static TheoryData<string, IntakeDocumentSubmitOutcome> Filings() => new()
    {
        { "is Restricted itself", IntakeDocumentSubmitOutcome.DocumentRefused },
        { "under a Restricted matter", IntakeDocumentSubmitOutcome.DocumentRefused },
        { "under a secure matter", IntakeDocumentSubmitOutcome.DocumentRefused },
        { "under an event of a secure matter", IntakeDocumentSubmitOutcome.DocumentRefused },
        { "under an event of a Restricted matter", IntakeDocumentSubmitOutcome.DocumentRefused },
        { "under an email that may belong to a secure matter", IntakeDocumentSubmitOutcome.DocumentRefused },
        { "with a type and no record in its event's pair", IntakeDocumentSubmitOutcome.DocumentRefused },
        { "under a matter that cannot be read", IntakeDocumentSubmitOutcome.Unavailable },
        { "under an email whose filing is not written", IntakeDocumentSubmitOutcome.Unavailable },
    };

    [Theory]
    [MemberData(nameof(Filings))]
    public async Task Submit_ADocumentFiledSo_MakesNothing(string how, IntakeDocumentSubmitOutcome expected)
    {
        var world = NewWorld();
        File(world, how);

        (await world.SubmitDocumentAsync(Document, Card)).Should().Be(new IntakeDocumentSubmitResult(expected));

        NothingIsWritten(world);
    }

    [Theory]
    [MemberData(nameof(Filings))]
    public async Task Submit_ADocumentRefiledSoAfterTheFirstQuestion_IsNotCopied(string how, IntakeDocumentSubmitOutcome expected)
    {
        var world = NewWorld();
        world.BeforeTheRequestIsCreated = () =>
        {
            File(world, how);
            return Task.CompletedTask;
        };

        (await world.SubmitDocumentAsync(Document, Card)).Should().Be(new IntakeDocumentSubmitResult(expected));

        NothingIsCopied(world);
        var name = NameOf(world);
        if (expected == IntakeDocumentSubmitOutcome.DocumentRefused)
            name.Should().NotContain(NameAsRequest);
    }

    [Theory]
    [InlineData("under an ordinary event")]
    [InlineData("under an ordinary email")]
    public async Task Submit_ADocumentUnderOrdinaryRecords_IsSubmitted(string how)
    {
        var world = NewWorld();
        if (how == "under an ordinary email")
            UnderTheEmail(world);
        else
            UnderAnEventOf(world, SeedMatter(world, null));

        (await world.SubmitDocumentAsync(Document, Card)).Outcome.Should().Be(IntakeDocumentSubmitOutcome.Submitted);
    }

    // ── The copy's level and the request's name ─────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("the document", Nda, "NDA Assessment request 20")]
    [InlineData("its matter", Nda, "NDA Assessment request 20")]
    [InlineData("its event's matter", Nda, "NDA Assessment request 20")]
    [InlineData("its email", Nda, "NDA Assessment request 20")]
    [InlineData("the document", null, "Submitted request 20")]
    public async Task Submit_ACopyTakesOverTheAccessPermissionOfItsSource_AndTheRequestHasANeutralNameFromItsCreateOn(string limited, int? type, string name)
    {
        var world = NewWorld();
        switch (limited)
        {
            case "the document":
                SetLevel(world, Document, InheritedAccessPermission.Limited);
                break;
            case "its matter":
                world.FileUnder(IntakeRunStore.DocumentEntity, Document, SeedMatter(world, InheritedAccessPermission.Limited));
                break;
            case "its event's matter":
                UnderAnEventOf(world, SeedMatter(world, InheritedAccessPermission.Limited));
                break;
            default:
                UnderTheEmail(world);
                world.Set(World.Communication, World.Email, InheritedAccessPermission.Column, new OptionSetValue(InheritedAccessPermission.Limited));
                break;
        }

        (await world.SubmitDocumentAsync(Document, Card, type)).Outcome.Should().Be(IntakeDocumentSubmitOutcome.Submitted);

        var copy = world.Intake.DocumentCreates.Should().ContainSingle().Subject;
        copy.AccessPermission.Should().Be(InheritedAccessPermission.Limited);
        copy.AccessInheritanceRecord.Should().NotBeNullOrEmpty();
        NameOf(world).Should().StartWith(name);
        world.Dataverse.Writes.Where(w => w.Entity == IntakeRunStore.RequestEntity && w.Fields.ContainsKey("sprk_name"))
            .Should().OnlyContain(w => ((string)w.Fields["sprk_name"]!).StartsWith(name, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Submit_ALevelTightenedBeforeTheCopy_IsTheCopysLevel_AndTheNeutralNameIsWrittenBeforeTheCopy()
    {
        var world = NewWorld();
        world.BeforeTheRequestIsCreated = () =>
        {
            SetLevel(world, Document, InheritedAccessPermission.Limited);
            return Task.CompletedTask;
        };
        string? nameAtTheCopy = null;
        world.Intake.UploadFault = _ =>
        {
            nameAtTheCopy = NameOf(world);
            return null;
        };

        (await world.SubmitDocumentAsync(Document, Card)).Outcome.Should().Be(IntakeDocumentSubmitOutcome.Submitted);

        world.Intake.DocumentCreates.Should().ContainSingle().Which.AccessPermission.Should().Be(InheritedAccessPermission.Limited);
        nameAtTheCopy.Should().StartWith("NDA Assessment request 20");
        NameOf(world).Should().Be(nameAtTheCopy);
    }

    // ── Once per card ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Submit_TheSameCardTwice_IsOneRequestAndOneRun()
    {
        var world = NewWorld();
        var first = await world.SubmitDocumentAsync(Document, Card);

        var second = await world.SubmitDocumentAsync(Document, Card);

        second.Should().Be(first with { Created = false });
        world.Requests.Should().ContainSingle();
        world.Runs.Should().ContainSingle();
        world.Intake.DocumentCreates.Should().ContainSingle();
        world.Intake.RunJobsSent.Should().Be(1);
    }

    [Fact]
    public async Task Submit_TheSameCardOnceItsRunExists_GivesTheSameRequest_WhateverTheDocumentIsNow()
    {
        var world = NewWorld();
        var first = await world.SubmitDocumentAsync(Document, Card);
        SetLevel(world, Document, InheritedAccessPermission.Restricted);

        (await world.SubmitDocumentAsync(Document, Card)).Should().Be(first with { Created = false });
        (await world.SubmitDocumentAsync(Document, Guid.NewGuid())).Outcome.Should().Be(IntakeDocumentSubmitOutcome.DocumentRefused, "another card is asked");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Submit_TheSameCardWithAnotherType_IsAReusedKey(bool hasRun)
    {
        var world = NewWorld();
        if (!hasRun)
            world.Intake.UploadFault = _ => new TimeoutException("down");
        await world.SubmitDocumentAsync(Document, Card, Nda);
        world.Intake.UploadFault = null;
        var writes = world.Dataverse.Writes.Count;

        (await world.SubmitDocumentAsync(Document, Card, type: null)).Should().Be(new IntakeDocumentSubmitResult(IntakeDocumentSubmitOutcome.KeyReused));

        world.Dataverse.Writes.Count.Should().Be(writes);
    }

    [Fact]
    public async Task Submit_TheSameCardWithAnotherDocument_IsAnotherRequest_AndEverythingIsAskedOfThatDocument()
    {
        var world = NewWorld();
        var first = await world.SubmitDocumentAsync(Document, Card);
        SetLevel(world, Other, InheritedAccessPermission.Restricted);

        (await world.SubmitDocumentAsync(Other, Card)).Outcome.Should().Be(IntakeDocumentSubmitOutcome.DocumentRefused);
        world.Requests.Should().ContainSingle();

        SetLevel(world, Other, InheritedAccessPermission.Standard);
        var second = await world.SubmitDocumentAsync(Other, Card);
        second.Outcome.Should().Be(IntakeDocumentSubmitOutcome.Submitted);
        second.RequestId.Should().Be(RequestOf(World.Alex, Other, Card)).And.NotBe(first.RequestId!.Value);
    }

    [Fact]
    public async Task Submit_TheSameCardByAnotherPerson_IsTheirOwnRequest_AndTheirOwnReadIsAsked()
    {
        var world = NewWorld();
        var first = await world.SubmitDocumentAsync(Document, Card);
        world.DocumentRead = _ => World.Denied;
        (await world.SubmitDocumentAsync(Document, Card, person: World.Robin)).Outcome.Should().Be(IntakeDocumentSubmitOutcome.NotFound);

        world.DocumentRead = null;
        var second = await world.SubmitDocumentAsync(Document, Card, person: World.Robin);

        second.Outcome.Should().Be(IntakeDocumentSubmitOutcome.Submitted);
        second.RequestId.Should().Be(RequestOf(World.Robin, Document, Card)).And.NotBe(first.RequestId!.Value);
    }

    [Fact]
    public async Task Submit_AnEmptyCardKey_IsAnError()
    {
        var world = NewWorld();

        await world.Invoking(w => w.SubmitDocumentAsync(Document, Guid.Empty)).Should().ThrowAsync<ArgumentException>();

        NothingIsWritten(world);
    }

    // ── A submit that stopped before its run ────────────────────────────────────────────────────────────────────────────

    /// <summary>The submit stops while the file is copied: the request exists, its run does not.</summary>
    private static async Task<Guid> LeaveARequestWithoutARunAsync(World world)
    {
        world.Intake.UploadFault = _ => new TimeoutException("down");
        (await world.SubmitDocumentAsync(Document, Card)).Should().Be(new IntakeDocumentSubmitResult(IntakeDocumentSubmitOutcome.Unavailable));
        world.Intake.UploadFault = null;
        world.Intake.Uploads.Clear();
        world.Runs.Should().BeEmpty();
        return world.Requests.Should().ContainSingle().Subject.Id;
    }

    [Fact]
    public async Task Submit_AfterAStop_TheSameCardFinishesTheRequest_AndUntilThenTheAdministratorSeesIt()
    {
        var world = NewWorld();
        var request = await LeaveARequestWithoutARunAsync(world);
        world.Set(IntakeRunStore.RequestEntity, request, "statecode", new OptionSetValue(0)); // Dataverse fills it at the create
        (await world.Intake.Bed.Store.ListAcceptedWithoutRunAsync(50, CancellationToken.None))
            .Should().ContainSingle(r => r.RequestId == request).Which.CommunicationId.Should().BeNull();

        var again = await world.SubmitDocumentAsync(Document, Card);

        again.Outcome.Should().Be(IntakeDocumentSubmitOutcome.Submitted);
        again.RequestId.Should().Be(request);
        world.Requests.Should().ContainSingle();
        world.Runs.Should().ContainSingle();
        (await world.Intake.Bed.Store.ListAcceptedWithoutRunAsync(50, CancellationToken.None)).Should().NotContain(r => r.RequestId == request);
    }

    [Theory]
    [InlineData("the right to create", IntakeDocumentSubmitOutcome.Forbidden)]
    [InlineData("the read", IntakeDocumentSubmitOutcome.NotFound)]
    [InlineData("the document", IntakeDocumentSubmitOutcome.DocumentRefused)]
    [InlineData("the file", IntakeDocumentSubmitOutcome.FileRefused)]
    public async Task Submit_AfterAStop_EverythingIsAskedAgain(string changed, IntakeDocumentSubmitOutcome expected)
    {
        var world = NewWorld();
        await LeaveARequestWithoutARunAsync(world);
        switch (changed)
        {
            case "the right to create":
                world.Privileges[SubmitAsRequestAccept.CreateDocumentPrivilege] = CallerPrivilegeAnswer.NotHeld;
                break;
            case "the read":
                world.DocumentRead = _ => World.Denied;
                break;
            case "the document":
                SetLevel(world, Document, InheritedAccessPermission.Restricted);
                break;
            default:
                world.Set(IntakeRunStore.DocumentEntity, Document, "statecode", new OptionSetValue(1));
                break;
        }

        (await world.SubmitDocumentAsync(Document, Card)).Should().Be(new IntakeDocumentSubmitResult(expected));

        NothingIsCopied(world);
    }

    [Theory]
    [InlineData("nothing")]
    [InlineData("the content")]
    [InlineData("the level")]
    public async Task Submit_AfterAStopThatLeftACopy_ThatCardIsOver_AndANewCardCopiesTheDocumentAsItIsNow(string changed)
    {
        var world = NewWorld();
        world.Intake.DocumentUpdateFault = new TimeoutException("down");
        (await world.SubmitDocumentAsync(Document, Card)).Outcome.Should().Be(IntakeDocumentSubmitOutcome.Unavailable);
        world.Intake.DocumentUpdateFault = null;
        world.Intake.DocumentCreates.Should().ContainSingle();
        world.Intake.Uploads.Clear();
        var corrected = System.Text.Encoding.UTF8.GetBytes("CORRECTED-CONTENT");
        if (changed == "the content")
        {
            world.SizeOf = _ => corrected.Length;
            world.Download = _ => new MemoryStream(corrected);
        }
        else if (changed == "the level")
        {
            SetLevel(world, Document, InheritedAccessPermission.Limited);
        }

        var again = await world.SubmitDocumentAsync(Document, Card);

        again.Should().Be(new IntakeDocumentSubmitResult(IntakeDocumentSubmitOutcome.KeyReused));
        world.Intake.Uploads.Should().BeEmpty();
        world.Runs.Should().BeEmpty();

        var anew = await world.SubmitDocumentAsync(Document, Guid.NewGuid());

        anew.Outcome.Should().Be(IntakeDocumentSubmitOutcome.Submitted);
        world.Runs.Should().ContainSingle();
        var upload = world.Intake.Uploads.Should().ContainSingle().Subject;
        if (changed == "the content")
            upload.Bytes.Should().Equal(corrected);
        world.Intake.DocumentCreates.Should().HaveCount(2);
        world.Intake.DocumentCreates[1].AccessPermission.Should().Be(changed == "the level" ? InheritedAccessPermission.Limited : null);
    }

    [Theory]
    [InlineData("deactivated")]
    [InlineData("closed")]
    public async Task Submit_AfterAStop_ARequestThatHasEnded_GetsNoCopyAndNoRun(string how)
    {
        var world = NewWorld();
        var request = await LeaveARequestWithoutARunAsync(world);
        if (how == "deactivated")
            world.Set(IntakeRunStore.RequestEntity, request, "statecode", new OptionSetValue(1));
        else
            world.Set(IntakeRunStore.RequestEntity, request, IntakeRunStore.RequestIntakeStage, new OptionSetValue(IntakeRequestStages.Closed));

        (await world.SubmitDocumentAsync(Document, Card)).Outcome.Should().Be(IntakeDocumentSubmitOutcome.KeyReused);

        NothingIsCopied(world);
    }

    [Theory]
    [InlineData(InheritedAccessPermission.Restricted)]
    [InlineData(InheritedAccessPermission.Limited)]
    public async Task Submit_AfterAStop_ADocumentThatIsNoLongerStandard_LeavesTheRequestANeutralName(int level)
    {
        var world = NewWorld();
        await LeaveARequestWithoutARunAsync(world);
        NameOf(world).Should().Contain(NameAsRequest);
        SetLevel(world, Document, level);
        // Also when nothing after the question goes on.
        world.Set(IntakeRunStore.DocumentEntity, Document, "statecode", new OptionSetValue(1));

        (await world.SubmitDocumentAsync(Document, Card)).Outcome.Should().NotBe(IntakeDocumentSubmitOutcome.Submitted);

        NameOf(world).Should().StartWith("NDA Assessment request 20");
        NothingIsCopied(world);
    }

    [Fact]
    public async Task Submit_WhenACopyAppearsDuringItsOwnCreate_ItIsNotTakenOver_AndTheNextPressAsksAgain()
    {
        var world = NewWorld();
        world.Intake.DocumentCreateFault = new InvalidOperationException("duplicate key");
        world.Intake.DocumentCreateFaultLeavesRow = true;

        (await world.SubmitDocumentAsync(Document, Card)).Outcome.Should().Be(IntakeDocumentSubmitOutcome.Unavailable);

        world.Runs.Should().BeEmpty();
        world.Intake.StoredFiles.Should().ContainSingle("the document that is there names this file");
    }

    [Fact]
    public async Task Submit_TwoPressesAtTheSameMoment_TheFirstCopyKeepsItsFileAndLevel_AndTheOtherLeavesNoFile()
    {
        var world = NewWorld();
        IntakeDocumentSubmitResult? first = null;
        var later = System.Text.Encoding.UTF8.GetBytes("LATER-CONTENT");
        SetLevel(world, Document, InheritedAccessPermission.Limited);
        world.SizeOf = _ => later.Length;
        world.Download = _ => new MemoryStream(later);
        world.Intake.DuringTheUpload = async () =>
        {
            // The press that is first with its document: it was asked and read the file while the document was still Standard.
            SetLevel(world, Document, InheritedAccessPermission.Standard);
            world.Download = null;
            world.SizeOf = item => ("BYTES-OF-" + item).Length;
            first = await world.SubmitDocumentAsync(Document, Card);
        };

        var second = await world.SubmitDocumentAsync(Document, Card);

        first!.Outcome.Should().Be(IntakeDocumentSubmitOutcome.Submitted);
        second.Outcome.Should().Be(IntakeDocumentSubmitOutcome.Unavailable);
        var kept = world.Intake.StoredFiles.Should().ContainSingle().Subject;
        kept.Value.Bytes.Should().NotEqual(later);
        var copy = world.Intake.Bed.Dataverse.All(IntakeRunStore.DocumentEntity)
            .Single(d => d.GetAttributeValue<EntityReference>(IntakeRunStore.DocumentRequest)?.Id == first.RequestId);
        copy.GetAttributeValue<string>(IntakeRunStore.DocumentItemId).Should().Be(kept.Key);
        copy.Contains(InheritedAccessPermission.Column).Should().BeFalse("it was made on the first answer");
        world.Runs.Should().ContainSingle();
        (await world.SubmitDocumentAsync(Document, Card)).Should().Be(first with { Created = false });
    }

    [Fact]
    public async Task Submit_ADocumentWithAVeryLongName_IsStoredUnderAShorterOne_AndKeepsItsOwnName()
    {
        var world = NewWorld();
        var longName = new string('n', 240) + ".docx";
        world.SeedDocument(Document, longName);

        (await world.SubmitDocumentAsync(Document, Card)).Outcome.Should().Be(IntakeDocumentSubmitOutcome.Submitted);

        var stored = world.Intake.Uploads.Should().ContainSingle().Subject.Path;
        stored.Should().EndWith("n.docx").And.Match("intake-*_*_n*").And.HaveLength("intake-".Length + 32 + 1 + 32 + 1 + 120);
        world.Intake.DocumentCreates.Should().ContainSingle().Which.Name.Should().Be(longName);
    }

    [Theory]
    [InlineData("short.docx", 10)]
    [InlineData("exact", 120)]
    [InlineData("no extension", 120)]
    [InlineData("two places", 119)]
    public void ShortFileName_KeepsTheExtension_AndNeverCutsACharacterInTwo(string name, int length)
    {
        var given = name switch
        {
            "exact" => new string('a', 115) + ".docx",
            "no extension" => new string('a', 200),
            "two places" => new string('a', 114) + "\U0001F4C4" + new string('b', 50) + ".docx",
            _ => name,
        };

        var shortened = IntakeRequestSubmitService.ShortFileName(given);

        shortened.Should().HaveLength(length);
        Path.GetExtension(shortened).Should().Be(Path.GetExtension(given));
        shortened.EnumerateRunes().Should().NotContain(System.Text.Rune.ReplacementChar);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Submit_WhenTheDocumentIsNotCreated_ItsFileIsRemoved_OnlyWhenTheDocumentIsKnownToBeAbsent(bool known)
    {
        var world = NewWorld();
        world.Intake.DocumentCreateFault = new TimeoutException("down");
        if (!known)
            world.Intake.DuringTheUpload = () =>
            {
                world.Dataverse.Mock.Setup(d => d.RetrieveAsync(
                        IntakeRunStore.DocumentEntity, It.Is<Guid>(id => id != Document && id != Other), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new TimeoutException("down"));
                return Task.CompletedTask;
            };

        (await world.SubmitDocumentAsync(Document, Card)).Outcome.Should().Be(IntakeDocumentSubmitOutcome.Unavailable);

        world.Intake.Uploads.Should().ContainSingle();
        world.Intake.StoredFiles.Should().HaveCount(known ? 0 : 1);
    }

    [Fact]
    public async Task Submit_AfterAStop_AnotherDocumentWithTheSameCard_IsAskedItself_AndLeavesTheFirstRequestAlone()
    {
        var world = NewWorld();
        var first = await LeaveARequestWithoutARunAsync(world);
        SetLevel(world, Other, InheritedAccessPermission.Restricted);
        (await world.SubmitDocumentAsync(Other, Card)).Outcome.Should().Be(IntakeDocumentSubmitOutcome.DocumentRefused);
        NothingIsCopied(world);

        SetLevel(world, Other, InheritedAccessPermission.Standard);
        var second = await world.SubmitDocumentAsync(Other, Card);

        second.RequestId.Should().NotBe(first);
        world.Intake.DocumentCreates.Should().ContainSingle().Which.RelatedServiceRequestId.Should().Be(second.RequestId);
    }

    // ── The file ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("not active", IntakeDocumentSubmitOutcome.FileRefused)]
    [InlineData("no name", IntakeDocumentSubmitOutcome.FileRefused)]
    [InlineData("in a container that is not ours", IntakeDocumentSubmitOutcome.FileRefused)]
    [InlineData("its place cannot be told", IntakeDocumentSubmitOutcome.Unavailable)]
    [InlineData("gone", IntakeDocumentSubmitOutcome.FileRefused)]
    [InlineData("gone before the download", IntakeDocumentSubmitOutcome.FileRefused)]
    [InlineData("empty", IntakeDocumentSubmitOutcome.FileRefused)]
    [InlineData("the download fails", IntakeDocumentSubmitOutcome.Unavailable)]
    [InlineData("a type the review cannot take", IntakeDocumentSubmitOutcome.NotReviewable)]
    public async Task Submit_AFileThatCannotBeUsed_MakesNoRequest(string file, IntakeDocumentSubmitOutcome expected)
    {
        var world = NewWorld();
        void Change(string column, object? value) => world.Set(IntakeRunStore.DocumentEntity, Document, column, value);
        switch (file)
        {
            case "not active":
                Change("statecode", new OptionSetValue(1));
                break;
            case "no name":
                Change("sprk_filename", null);
                Change("sprk_documentname", " ");
                break;
            case "in a container that is not ours":
                world.Pointers = new() { RootClaims = _ => false };
                break;
            case "its place cannot be told":
                world.Pointers = new() { RootClaims = _ => throw new TimeoutException("down") };
                break;
            case "gone":
                world.SizeOf = _ => null;
                break;
            case "gone before the download":
                world.Download = _ => null;
                break;
            case "empty":
                world.Download = _ => new MemoryStream();
                break;
            case "the download fails":
                world.Download = _ => throw new TimeoutException("down");
                break;
            default:
                Change("sprk_filename", "PRIVATE-stored.pdf");
                break;
        }

        (await world.SubmitDocumentAsync(Document, Card)).Should().Be(new IntakeDocumentSubmitResult(expected));

        NothingIsWritten(world);
    }

    [Fact]
    public async Task Submit_WithNoType_AnyFileTypeIsTaken()
    {
        var world = NewWorld();
        world.Set(IntakeRunStore.DocumentEntity, Document, "sprk_filename", "PRIVATE-stored.pdf");

        (await world.SubmitDocumentAsync(Document, Card, type: null)).Outcome.Should().Be(IntakeDocumentSubmitOutcome.Submitted);

        world.Requests.Should().ContainSingle().Which.Contains(IntakeRunStore.RequestType).Should().BeFalse();
    }

    [Fact]
    public async Task Submit_AnotherRequestType_IsNotSupported()
    {
        var world = NewWorld();

        (await world.SubmitDocumentAsync(Document, Card, type: 100000002)).Outcome.Should().Be(IntakeDocumentSubmitOutcome.RequestTypeUnsupported);

        NothingIsWritten(world);
    }

    [Fact]
    public async Task Submit_AFileWhoseStoredSizeIsOverTheLimit_IsNeverDownloaded()
    {
        var world = NewWorld();
        var downloads = 0;
        world.SizeOf = _ => IntakeDocumentSubmit.MaxFileBytes + 1;
        world.Download = _ =>
        {
            downloads++;
            return new MemoryStream([1]);
        };

        (await world.SubmitDocumentAsync(Document, Card)).Outcome.Should().Be(IntakeDocumentSubmitOutcome.FileTooLarge);

        downloads.Should().Be(0);
        NothingIsWritten(world);

        world.SizeOf = _ => IntakeDocumentSubmit.MaxFileBytes;
        (await world.SubmitDocumentAsync(Document, Card)).Outcome.Should().Be(IntakeDocumentSubmitOutcome.Submitted, "the limit itself is allowed");
    }

    [Fact]
    public async Task Submit_AFileThatIsLargerThanItsStoredSizeSays_IsReadNoFurtherThanTheLimit()
    {
        var world = NewWorld();
        var file = new EndlessFile();
        world.SizeOf = _ => 10;
        world.Download = _ => file;

        (await world.SubmitDocumentAsync(Document, Card)).Outcome.Should().Be(IntakeDocumentSubmitOutcome.FileTooLarge);

        file.BytesRead.Should().BeLessThan(IntakeDocumentSubmit.MaxFileBytes + (1024 * 1024));
        NothingIsWritten(world);
    }

    /// <summary>Gives bytes up to four times the limit, and counts them.</summary>
    private sealed class EndlessFile : MemoryStream
    {
        public long BytesRead { get; private set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = BytesRead >= 4 * IntakeDocumentSubmit.MaxFileBytes ? 0 : buffer.Length;
            BytesRead += read;
            return ValueTask.FromResult(read);
        }

        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
        {
            BytesRead = 4 * IntakeDocumentSubmit.MaxFileBytes;
            destination.Write(new byte[1024]);
            return Task.CompletedTask;
        }
    }

    // ── The person's team ───────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(RecordOwnerRefusal.ActingUserUnresolved, IntakeDocumentSubmitOutcome.Forbidden)]
    [InlineData(RecordOwnerRefusal.NoOwnerSource, IntakeDocumentSubmitOutcome.OwnerUnresolved)]
    public async Task Submit_WithNoOwningTeam_IsRefused(string code, IntakeDocumentSubmitOutcome expected)
    {
        var world = NewWorld();
        world.RequestOwner = RecordOwnerResolution.Refused(code, "test");

        (await world.SubmitDocumentAsync(Document, Card)).Outcome.Should().Be(expected);

        NothingIsWritten(world);
    }

    [Fact]
    public async Task Submit_WithNoStorage_CopiesNothing()
    {
        var world = NewWorld();
        world.Set("businessunit", IntakeSubmitTestWorld.BusinessUnitId, "sprk_containerid", null);

        (await world.SubmitDocumentAsync(Document, Card)).Outcome.Should().Be(IntakeDocumentSubmitOutcome.ContainerRefused);

        NothingIsCopied(world);
    }
}
