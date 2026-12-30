// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/OfficeVersionSave/**`
//   - Justification: spaarkeai-word-add-in-r1 task 161 (ISS-048, #3988; uac-r2 194b R4-2, uac-r2's ruling 2026-12-11 option P) — on
//     the regular container path (the pick, D3; a Word document save; a standalone attachment kept on the pick; a save with no
//     record) a document whose owner is a Secure Record owner while the pick's container is not secure stays filed to the pick and
//     is STORED in the secure container of the communication its owner was derived from, or is refused before any write. SPE
//     permissions are additive-only, so a secure-owned document in a shared container cannot be undone. Closed test set:
//     projects/spaarkeai-word-add-in-r1/notes/161-notes.md.

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.Api.Office;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

/// <summary>
/// Task 161 over the shared host (<see cref="EmailFilingSaveHost"/>: the REAL route, <c>OfficeService</c>, container resolver and
/// persistence). The document owner is the host's ownership double; the containers are resolved from the world's records: the
/// pick Y is a matter that is not secure (the configured default container), <see cref="EmailFilingSaveHost.X"/> a secure project
/// with its own container.
/// </summary>
[Trait("status", "task-161-word-add-in-r1")]
public sealed class OfficeSavePickPathSecureOwnerContainerTests
    : SharedHostTest<OfficeVersionSaveEmailFilingHost>, IClassFixture<OfficeVersionSaveEmailFilingHost>
{
    public OfficeSavePickPathSecureOwnerContainerTests(OfficeVersionSaveEmailFilingHost fixture)
        : base(fixture)
    {
    }

    /// <summary>A matter that is not secure, which C may be suggested to.</summary>
    private static readonly Guid OrdinaryMatterZ = Guid.Parse("16100000-0000-4000-8000-0000000000a1");

    /// <summary>A SECURE project with no container of its own.</summary>
    private static readonly Guid SecureProjectWithoutContainer = Guid.Parse("16100000-0000-4000-8000-0000000000a3");

    /// <summary>A SECURE project picked in the pane, with its own container.</summary>
    private static readonly Guid SecurePick = Guid.Parse("16100000-0000-4000-8000-0000000000a2");

    private static readonly Guid SecureTeam = Guid.Parse("16100000-0000-4000-8000-0000000000f5");
    private const string SecurePickContainer = "b!secure-pick-161";
    private const string PickName = "Matter Y (161)";

    private static RecordOwnerResolution SecureOwner() => RecordOwnerResolution.Owned(SecureTeam) with { IsSecureOwner = true };

    // ── P: a secure owner whose pick container is not secure is stored in C's secure container, filed to the pick ────────

    [Fact]
    public async Task EmailOnThePick_CSuggestedToASecureProject_TheOwnerIsSecure_IsStoredInCsSecureContainer_FiledToThePick()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var response = await host.SaveAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        ShouldBeStoredInCsSecureContainer(host);
    }

    [Fact]
    public async Task StandaloneAttachmentOnThePick_CSuggestedToASecureProject_TheOwnerIsSecure_IsStoredInCsSecureContainer_FiledToThePick()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var response = await host.SendAsync(Post(OfficeAttachmentSaveFollowsEmailFilingTests.AttachmentSave()));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        ShouldBeStoredInCsSecureContainer(host);
    }

    // ── Must fire: no secure container from C refuses before any write ────────────────────────────────────────────────────

    [Fact]
    public async Task EmailOnThePick_CResolvesToNoContainer_TheOwnerIsSecure_IsRefusedOffice014_NothingWritten()
    {
        // (a) C is suggested to a matter that is not secure: C's container decision is not secure (no container at all here).
        using var host = PickPathEmail(OrdinaryMatterZ, "sprk_matter");
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var refused = await host.SaveAsync();

        await ShouldBeRefusedOffice014Async(host, refused);
    }

    [Fact]
    public async Task EmailOnThePick_ANewCapture_TheOwnerIsSecure_CHasNoSecureContainer_IsRefusedOffice014_NothingWritten()
    {
        using var host = new EmailFilingSaveHost(Fixture);
        host.World.RecordNames[("sprk_matter", EmailFilingSaveHost.Y)] = PickName;
        host.KnownNonSecurableTables.Add("sprk_communication");
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var refused = await host.SaveAsync();

        await ShouldBeRefusedOffice014Async(host, refused);
    }

    [Fact]
    public async Task EmailOnThePick_CsResolutionFaults_TheOwnerIsSecure_IsRefusedTransient_NothingWritten()
    {
        // (c) The read of C's secure root faults: the save's existing transient answer.
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        host.World.FaultingRecordReads.Add(("sprk_project", EmailFilingSaveHost.X));
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var refused = await host.SaveAsync();

        // The resolver's existing transient refusal for an unreadable root, not a pass and not OFFICE_014.
        var body = await host.RefusalAsync(refused);
        body["errorCode"]!.GetValue<string>().Should().Be("container_ancestor_unresolved");
        body["retryable"]!.GetValue<bool>().Should().BeTrue("a fault is transient: a retry may succeed");
        body.ToJsonString().Should().NotContain(EmailFilingSaveHost.X.ToString());
        body.ToJsonString().Should().NotContain(EmailFilingSaveHost.XContainer);
        ShouldHaveWrittenNothing(host);
    }

    [Fact]
    public async Task EmailOnThePick_CsSecureRootHasNoContainer_TheOwnerIsSecure_IsRefusedSecureRecordContainerMissing_NothingWritten()
    {
        using var host = PickPathEmail(SecureProjectWithoutContainer, "sprk_project");
        host.World.SecureRecords[("sprk_project", SecureProjectWithoutContainer)] = "";
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var refused = await host.SaveAsync();

        var body = await host.RefusalAsync(refused);
        body["errorCode"]!.GetValue<string>().Should().Be("secure_record_container_missing");
        body["retryable"]!.GetValue<bool>().Should().BeFalse();
        body.ToJsonString().Should().NotContain(SecureProjectWithoutContainer.ToString(), "C's secure root is never named");
        ShouldHaveWrittenNothing(host);
    }

    [Fact]
    public async Task WordDocumentSave_NoCommunication_TheOwnerIsSecure_ThePicksContainerIsNot_IsRefusedOffice014_NothingWritten()
    {
        using var host = new EmailFilingSaveHost(Fixture);
        host.World.RecordNames[("sprk_matter", EmailFilingSaveHost.Y)] = PickName;
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var refused = await host.SendAsync(Post(DocumentSave(target: EmailFilingSaveHost.Y)));

        await ShouldBeRefusedOffice014Async(host, refused);
    }

    [Fact]
    public async Task NoRecordSave_NoCommunication_TheOwnerIsSecure_TheCallersFallbackContainerIsNot_IsRefusedOffice014_NothingWritten()
    {
        using var host = new EmailFilingSaveHost(Fixture);
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var refused = await host.SendAsync(Post(DocumentSave(target: null)));

        await ShouldBeRefusedOffice014Async(host, refused);
    }

    // ── Fail closed on the pick's own container (the resolver throws before the check; unchanged by 161) ────────────────

    [Fact]
    public async Task ThePicksRecordReadFaults_TheOwnerIsSecure_IsRefused_NothingWritten()
    {
        using var host = new EmailFilingSaveHost(Fixture);
        host.World.FaultingRecordReads.Add(("sprk_matter", EmailFilingSaveHost.Y));
        host.World.SecureRecords[("sprk_matter", SecurePick)] = SecurePickContainer; // sprk_matter is securable: its row is read
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var refused = await host.SendAsync(Post(DocumentSave(target: EmailFilingSaveHost.Y)));

        // The save's existing answer to a fault: a transient server fault, retryable, never a pass.
        var body = await host.RefusalAsync(refused);
        refused.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_INTERNAL");
        body["retryable"]!.GetValue<bool>().Should().BeTrue();
        body.ToJsonString().Should().NotContain(EmailFilingSaveHost.Y.ToString());
        ShouldHaveWrittenNothing(host);
    }

    [Fact]
    public async Task ThePickIsSecureWithNoContainerOfItsOwn_TheOwnerIsSecure_IsRefused_NothingWritten()
    {
        using var host = new EmailFilingSaveHost(Fixture);
        host.World.SecureRecords[("sprk_matter", EmailFilingSaveHost.Y)] = ""; // the resolver's FailClosed
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var refused = await host.SendAsync(Post(DocumentSave(target: EmailFilingSaveHost.Y)));

        // The resolver's own refusal (unchanged by task 161): it names the PICKED record, which the caller chose.
        var body = await host.RefusalAsync(refused);
        body["errorCode"]!.GetValue<string>().Should().Be("secure_record_container_missing");
        body["retryable"]!.GetValue<bool>().Should().BeFalse();
        ShouldHaveWrittenNothing(host);
    }

    // ── Must not fire ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ASecureOwner_WithTheSecurePicksOwnContainer_IsSavedInThatContainer()
    {
        using var host = new EmailFilingSaveHost(Fixture);
        host.World.SecureRecords[("sprk_matter", SecurePick)] = SecurePickContainer;
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        var response = await host.SaveAsync(pick: SecurePick);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var created = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.ContainerId.Should().Be(SecurePickContainer, "the secure record's own container");
        created.OwningTeamId.Should().Be(SecureTeam);
    }

    [Fact]
    public async Task ANonSecureOwner_OnThePick_IsSavedInThePicksContainer_EvenWhenCIsUnderASecureRecord()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");

        var response = await host.SaveAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var created = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.ContainerId.Should().Be(EmailFilingSaveHost.DefaultContainer, "only a secure owner moves the storage");
        created.OwningTeamId.Should().Be(RecordOwnershipResolverDouble.DefaultTeamId);
        created.Association!.RecordId.Should().Be(EmailFilingSaveHost.Y, "owner D3: the pick is kept");
    }

    [Fact]
    public async Task ANonSecureOwner_WordDocumentSave_IsSavedInThePicksContainer()
    {
        using var host = new EmailFilingSaveHost(Fixture);

        var response = await host.SendAsync(Post(DocumentSave(target: EmailFilingSaveHost.Y)));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        host.World.CreatedDocumentRequests.Should().ContainSingle().Which.ContainerId.Should().Be(EmailFilingSaveHost.DefaultContainer);
    }

    [Fact]
    public async Task ANonSecureOwner_NoRecordSave_IsSavedInTheCallersFallbackContainer()
    {
        using var host = new EmailFilingSaveHost(Fixture);

        var response = await host.SendAsync(Post(DocumentSave(target: null)));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var created = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.ContainerId.Should().Be(EmailFilingSaveHost.DefaultContainer);
        created.Association.Should().BeNull("no record was picked");
    }

    // ── F-A: an attachments add to an .eml P stored in C's secure container ─────────────────────────────────────────────

    [Fact]
    public async Task FA_KeyMatchedReSave_OfAnEmlStoredByPInCsSecureContainer_AddsTheNewAttachments_IntoThatContainer()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();
        var emlId = await FirstSaveAsync(host);

        var response = await host.SendAsync(EmailSave(new List<string> { A, B }, "resave-161-fa"));

        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, text);
        var body = JsonNode.Parse(text)!;
        body["duplicate"]!.GetValue<bool>().Should().BeFalse("B was not saved: this is an add, never the duplicate answer");
        body["attachmentsAdded"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal(B);
        var payload = AddPayload(host);
        OfficeVersionSaveWorld.PayloadValue(payload, "ContainerId").Should().Be(EmailFilingSaveHost.XContainer, "the .eml's own drive");
        Property(payload, "OwningTeamId").GetGuid().Should().Be(SecureTeam);

        var child = await RunWorkerAsync(host, payload);
        child.ContainerId.Should().Be(EmailFilingSaveHost.XContainer, "the child lands in C's secure container, with its .eml")
            .And.NotBe(EmailFilingSaveHost.DefaultContainer);
        child.OwningTeamId.Should().Be(SecureTeam);
        child.ParentDocumentLookup.Should().Be(emlId);
    }

    [Fact]
    public async Task FA_NamedAdd_ToAnEmlStoredByPInCsSecureContainer_Proceeds_IntoThatContainer()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();
        var emlId = await FirstSaveAsync(host);

        var response = await host.SendAsync(NamedAdd(emlId, "add-161-fa"));

        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, text);
        JsonNode.Parse(text)!["attachmentsAdded"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal(B);
        var payload = AddPayload(host);
        OfficeVersionSaveWorld.PayloadValue(payload, "ContainerId").Should().Be(EmailFilingSaveHost.XContainer);
        Property(payload, "OwningTeamId").GetGuid().Should().Be(SecureTeam);
    }

    // F-A fail closed: the C lookup on the add path faults, or gives no or another container: today's mismatch answer.

    [Fact]
    public async Task FA_KeyMatchedReSave_TheReadOfCsSecureRootFaults_TheDuplicateAnswer_NothingWritten()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();
        await FirstSaveAsync(host);
        host.World.FaultingRecordReads.Add(("sprk_project", EmailFilingSaveHost.X));

        var response = await host.SendAsync(EmailSave(new List<string> { A, B }, "resave-161-fa-fault"));

        await ShouldBeTheDuplicateAsync(response);
        ShouldHaveWrittenNothingMore(host);
    }

    [Fact]
    public async Task FA_KeyMatchedReSave_CsSecureRootHasNoContainer_TheDuplicateAnswer_NothingWritten()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();
        await FirstSaveAsync(host);
        host.World.SecureRecords[("sprk_project", EmailFilingSaveHost.X)] = "";

        var response = await host.SendAsync(EmailSave(new List<string> { A, B }, "resave-161-fa-nocontainer"));

        await ShouldBeTheDuplicateAsync(response);
        ShouldHaveWrittenNothingMore(host);
    }

    [Fact]
    public async Task FA_NamedAdd_CNowResolvesToNoSecureContainer_IsRefusedAsToday_NothingWritten()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();
        var emlId = await FirstSaveAsync(host);
        // C is now suggested to a matter that is not secure: C gives no secure container.
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Suggested, primary: new EntityReference("sprk_matter", OrdinaryMatterZ));

        var refused = await host.SendAsync(NamedAdd(emlId, "add-161-fa-nosecure"));

        await ShouldBeTheNamedAddsContainerRefusalAsync(host, refused);
    }

    [Fact]
    public async Task FA_NamedAdd_CsSecureContainerIsNotTheEmlsDrive_IsRefusedAsToday_NothingWritten()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();
        var emlId = await FirstSaveAsync(host);
        host.World.SecureRecords[("sprk_project", EmailFilingSaveHost.X)] = "b!x-container-moved-161";

        var refused = await host.SendAsync(NamedAdd(emlId, "add-161-fa-moved"));

        await ShouldBeTheNamedAddsContainerRefusalAsync(host, refused);
    }

    // F-A must not fire: the compare is not loosened for an owner that is not secure.

    [Fact]
    public async Task FA_AnEmlInCsSecureContainer_TheAddsOwnerIsNoLongerSecure_KeyMatchedIsTheDuplicate_NamedIsRefused_NothingWritten()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();
        var emlId = await FirstSaveAsync(host);
        host.DocumentOwnership.AnswerFor = _ => RecordOwnerResolution.Owned(SecureTeam);

        var keyMatched = await host.SendAsync(EmailSave(new List<string> { A, B }, "resave-161-fa-notsecure"));
        await ShouldBeTheDuplicateAsync(keyMatched);

        var named = await host.SendAsync(NamedAdd(emlId, "add-161-fa-notsecure"));
        await ShouldBeTheNamedAddsContainerRefusalAsync(host, named);
    }

    [Fact]
    public async Task FA_ANonSecureEmlOnThePick_KeyMatchedAndNamedAdds_AddAsToday_InThePicksContainer()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        var emlId = await FirstSaveAsync(host);
        host.World.CreatedDocumentRequests.Should().ContainSingle().Which.ContainerId.Should().Be(EmailFilingSaveHost.DefaultContainer);

        var keyMatched = await host.SendAsync(EmailSave(new List<string> { A, B }, "resave-161-fa-ordinary"));

        keyMatched.StatusCode.Should().Be(HttpStatusCode.Accepted, await keyMatched.Content.ReadAsStringAsync());
        OfficeVersionSaveWorld.PayloadValue(AddPayload(host), "ContainerId").Should().Be(EmailFilingSaveHost.DefaultContainer);

        var named = await host.SendAsync(NamedAdd(emlId, "add-161-fa-ordinary"));

        named.StatusCode.Should().Be(HttpStatusCode.Accepted, await named.Content.ReadAsStringAsync());
        host.World.FinalizationPayloads.Should().HaveCount(3, "the first save's, the key-matched add's, the named add's");
        OfficeVersionSaveWorld.PayloadValue(host.World.FinalizationPayloads.Last(), "ContainerId")
            .Should().Be(EmailFilingSaveHost.DefaultContainer);
    }

    // F-A review gaps: the .eml row's own C decides, never the C the request's Message-ID reconciles to (C′); and the copied team.

    [Fact]
    public async Task FA_TheEmlRowsOwnCIsUsed_NotTheRequestsC_TheAddsAreAccepted_IntoTheRowsCsSecureContainer()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();
        var emlId = await FirstSaveAsync(host);
        var requestsC = host.CommunicationId;
        // The .eml row's own C is under X (the .eml's drive); the request's Message-ID still reconciles to C′, now under W.
        host.World.EmailFiling.SeedCommunication(
            RowsOwnC, AssociationStatusCodes.Suggested, primary: new EntityReference("sprk_project", EmailFilingSaveHost.X));
        host.World.Documents[emlId].RelatedCommunicationId = RowsOwnC;
        SuggestToSecureProjectW(host, requestsC);
        var asked = host.DocumentOwnership.Requests.Count;

        var keyMatched = await host.SendAsync(EmailSave(new List<string> { A, B }, "resave-161-fa-rowc"));

        var text = await keyMatched.Content.ReadAsStringAsync();
        keyMatched.StatusCode.Should().Be(HttpStatusCode.Accepted, text);
        JsonNode.Parse(text)!["attachmentsAdded"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal(B);
        OfficeVersionSaveWorld.PayloadValue(AddPayload(host), "ContainerId").Should().Be(EmailFilingSaveHost.XContainer);

        var named = await host.SendAsync(NamedAdd(emlId, "add-161-fa-rowc"));

        named.StatusCode.Should().Be(HttpStatusCode.Accepted, await named.Content.ReadAsStringAsync());
        OfficeVersionSaveWorld.PayloadValue(host.World.FinalizationPayloads.Last(), "ContainerId")
            .Should().Be(EmailFilingSaveHost.XContainer);

        var addQuestions = host.DocumentOwnership.Requests.Skip(asked).ToList();
        addQuestions.Should().Contain(context => EmailFilingSaveHost.Mentions(context, RowsOwnC), "the owner is asked over the row's C");
        addQuestions.Should().NotContain(context => EmailFilingSaveHost.Mentions(context, requestsC), "never over the request's C′");
    }

    [Fact]
    public async Task FA_TheEmlsDriveIsTheRequestsCsContainer_NotTheRowsCs_KeyMatchedIsTheDuplicate_NamedIsRefused_NothingWritten()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();
        var emlId = await FirstSaveAsync(host);
        // The request's C′ stays under X (the .eml's drive); the .eml row's own C is under W, whose container is not the drive.
        host.World.EmailFiling.SeedCommunication(
            RowsOwnC, AssociationStatusCodes.Suggested, primary: new EntityReference("sprk_project", SecureProjectW));
        host.World.SecureRecords[("sprk_project", SecureProjectW)] = WContainer;
        host.World.Documents[emlId].RelatedCommunicationId = RowsOwnC;

        var keyMatched = await host.SendAsync(EmailSave(new List<string> { A, B }, "resave-161-fa-mirror"));
        await ShouldBeTheDuplicateAsync(keyMatched);

        var named = await host.SendAsync(NamedAdd(emlId, "add-161-fa-mirror"));
        await ShouldBeTheNamedAddsContainerRefusalAsync(host, named);
    }

    [Fact]
    public async Task FA_TheEmlsCopiedTeamIsNotTheSecureOwnersTeam_KeyMatchedIsTheDuplicate_NamedIsRefused_NothingWritten()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();
        var emlId = await FirstSaveAsync(host);
        host.World.Documents[emlId].OwningTeamId = OtherTeam;

        var keyMatched = await host.SendAsync(EmailSave(new List<string> { A, B }, "resave-161-fa-team"));
        await ShouldBeTheDuplicateAsync(keyMatched);

        var named = await host.SendAsync(NamedAdd(emlId, "add-161-fa-team"));
        await ShouldBeTheNamedAddsContainerRefusalAsync(host, named);
    }

    // ── A (uac-r2): secure-owned children are never added to an .eml kept in a shared container (an .eml saved before P) ──

    [Fact]
    public async Task A_KeyMatchedReSave_SecureChildren_TheEmlInASharedDrive_IsTheDuplicate_NothingWritten()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        var emlId = await PreOptionPEmlAsync(host);

        var response = await host.SendAsync(EmailSave(new List<string> { A, B }, "resave-161-a-shared"));

        await ShouldBeTheDuplicateAsync(response);
        ShouldHaveWrittenNothingMore(host);
    }

    [Fact]
    public async Task A_NamedAdd_SecureChildren_TheEmlInASharedDrive_IsRefusedOffice009_NothingWritten()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        var emlId = await PreOptionPEmlAsync(host);

        var refused = await host.SendAsync(NamedAdd(emlId, "add-161-a-shared"));

        await ShouldBeTheNamedAddsContainerRefusalAsync(host, refused);
    }

    [Fact]
    public async Task A_Rule2_TheCopiedTeamIsTheSecureTeam_TheResolvedOwnerIsNot_TheEmlInASharedDrive_TheAddsAreRefused_NothingWritten()
    {
        // A pre-161 .eml whose C stopped being secure: the add's owner is not secure, but the .eml's own (copied) team is the
        // Secure team, read from this environment's Secure Record unit.
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        var emlId = await FirstSaveAsync(host);
        host.World.Documents[emlId].OwningTeamId = SecureTeam;
        host.World.HasSecureRecordBusinessUnit = true;
        host.World.SecureRecordOwnerTeamId = SecureTeam;

        var keyMatched = await host.SendAsync(EmailSave(new List<string> { A, B }, "resave-161-a-rule2"));
        await ShouldBeTheDuplicateAsync(keyMatched);

        var named = await host.SendAsync(NamedAdd(emlId, "add-161-a-rule2"));
        await ShouldBeTheNamedAddsContainerRefusalAsync(host, named);
    }

    [Fact]
    public async Task A_Rule2_TheCopiedTeamIsAnotherTeam_NotTheSecureTeam_TheAddsAreAsToday()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        var emlId = await FirstSaveAsync(host);
        host.World.Documents[emlId].OwningTeamId = OtherTeam;
        host.World.HasSecureRecordBusinessUnit = true;
        host.World.SecureRecordOwnerTeamId = SecureTeam;

        var keyMatched = await host.SendAsync(EmailSave(new List<string> { A, B }, "resave-161-a-other"));

        keyMatched.StatusCode.Should().Be(HttpStatusCode.Accepted, await keyMatched.Content.ReadAsStringAsync());
        var payload = AddPayload(host);
        OfficeVersionSaveWorld.PayloadValue(payload, "ContainerId").Should().Be(EmailFilingSaveHost.DefaultContainer);
        Property(payload, "OwningTeamId").GetGuid().Should().Be(OtherTeam, "the .eml's own team, as today (155e F3)");
    }

    [Fact]
    public async Task A_Rule2_TheCopiedTeamIsNotTheResolvedOwners_AndTheSecureTeamCannotBeTold_TheAddsAreRefused_NothingWritten()
    {
        // The .eml's own team differs from the add's (non-secure) owner, so the Secure team is read: the Secure unit holds no
        // Secure team, which the lookup refuses (cannot be told): fail closed.
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        var emlId = await FirstSaveAsync(host);
        host.World.Documents[emlId].OwningTeamId = OtherTeam;
        host.World.HasSecureRecordBusinessUnit = true;

        var keyMatched = await host.SendAsync(EmailSave(new List<string> { A, B }, "resave-161-a-untold"));
        await ShouldBeTheDuplicateAsync(keyMatched);

        var named = await host.SendAsync(NamedAdd(emlId, "add-161-a-untold"));
        await ShouldBeTheNamedAddsContainerRefusalAsync(host, named);
    }

    // ── Task 171: adds to an .eml Spaarke itself stored in the shared email archive ─────────────────────────────────────

    [Fact]
    public async Task T171_NamedAdd_ToAnArchivedEml_FiledWithItsEmailToThePick_Proceeds_TheChildIsStoredInTheArchive()
    {
        // The sent-from-Spaarke shape: C is Resolved to the matter, its .eml is in the archive, not the matter's container.
        using var host = PickPathEmail(EmailFilingSaveHost.Y, "sprk_matter", AssociationStatusCodes.Resolved);
        using var archive = new ConfiguredArchive(Fixture);
        var emlId = await ArchivedEmlAsync(host);

        var response = await host.SendAsync(NamedAdd(emlId, "add-171"));

        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, text);
        JsonNode.Parse(text)!["attachmentsAdded"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal(B);
        var payload = AddPayload(host);
        OfficeVersionSaveWorld.PayloadValue(payload, "ContainerId").Should().Be(Archive);
        var child = await RunWorkerAsync(host, payload);
        child.ContainerId.Should().Be(Archive, "the child is kept with its .eml");
        child.ParentDocumentLookup.Should().Be(emlId);
        child.RelatedCommunicationId.Should().Be(host.CommunicationId, "so the archive is a container it may be opened from (strict rule)");
    }

    [Theory]
    [InlineData("secure")]
    [InlineData("fault")]
    public async Task T171_BetweenTheSaveAndTheStore_CsRecordBecameSecure_OrCannotBeRead_TheWorkerStoresNothing(string change)
    {
        using var host = PickPathEmail(EmailFilingSaveHost.Y, "sprk_matter", AssociationStatusCodes.Resolved);
        using var archive = new ConfiguredArchive(Fixture);
        var emlId = await ArchivedEmlAsync(host);
        var accepted = await host.SendAsync(NamedAdd(emlId, $"add-171-between-{change}"));
        accepted.StatusCode.Should().Be(HttpStatusCode.Accepted, await accepted.Content.ReadAsStringAsync());
        host.World.SecureRecords[("sprk_matter", EmailFilingSaveHost.Y)] = SecurePickContainer;
        if (change == "fault")
            host.World.FaultingRecordReads.Add(("sprk_matter", EmailFilingSaveHost.Y));

        var worker = await RanWorkerAsync(host, AddPayload(host));
        worker.Created.Should().BeEmpty();
        worker.Uploads.Should().BeEmpty("no file reaches the shared archive");
        worker.JobUpdates.Last().Should().Contain("\"Status\":3", "the add is reported as failed").And.Contain(B, "naming what was not added");
    }

    [Theory]
    [InlineData("unchanged", true)]
    [InlineData("secure", false)]
    [InlineData("fault", false)]
    public async Task T172_AnOrdinaryAdd_WhereTheRecordsContainerIsAlsoTheArchive_IsCheckedAgainRightBeforeTheStore(
        string change, bool stored)
    {
        // The dev environment's shape: the business unit's container is also the archive.
        using var host = PickPathEmail(EmailFilingSaveHost.Y, "sprk_matter", AssociationStatusCodes.Resolved);
        using var archive = new ConfiguredArchive(Fixture, EmailFilingSaveHost.DefaultContainer);
        await ShouldBeCheckedAgainAsync(host, change, stored);
    }

    [Theory]
    [InlineData(true, "unchanged", true)]
    [InlineData(true, "secure", false)]
    [InlineData(true, "fault", false)]
    [InlineData(false, "unchanged", true)] // no container stamped anywhere: the save's default one
    [InlineData(false, "secure", false)]
    [InlineData(false, "fault", false)]
    public async Task T172_AnOrdinaryAdd_OnARecordWithNoContainerOfItsOwn_IsCheckedAgainRightBeforeTheStore(
        bool archiveConfigured, string change, bool stored)
    {
        using var host = PickPathEmail(EmailFilingSaveHost.Y, "sprk_matter", AssociationStatusCodes.Resolved);
        using var archive = new ConfiguredArchive(Fixture, archiveConfigured ? Archive : null);
        await ShouldBeCheckedAgainAsync(host, change, stored);
    }

    [Theory]
    [InlineData("unchanged", true)]
    [InlineData("secure", false)]
    [InlineData("fault", false)]
    public async Task T172_AnEmailFiledToAServiceRequest_ItsCommunicationCannotBeVerified_TheRequestItselfDecides(
        string change, bool stored)
    {
        using var host = PickPathEmail(ServiceRequest, "sprk_servicerequest", AssociationStatusCodes.Resolved);
        host.KnownNonSecurableTables.Add("sprk_servicerequest");
        using var archive = new ConfiguredArchive(Fixture);
        await FirstSaveAsync(host);
        var accepted = await host.SendAsync(EmailSave(new List<string> { A, B }, $"add-172-request-{change}"));
        accepted.StatusCode.Should().Be(HttpStatusCode.Accepted, await accepted.Content.ReadAsStringAsync());
        await ShouldBeStoredOnlyWhenAsync(host, change, ("sprk_servicerequest", ServiceRequest), stored);
    }

    [Theory]
    [InlineData("a request", false, true)]
    [InlineData("a request", true, false)]
    [InlineData("a request, and the email document names no record", false, true)]
    [InlineData("a request, and the email document names no record", true, false)]
    [InlineData("a request and an organization", false, true)]
    [InlineData("a request and a project", true, false)]
    [InlineData("a request, while its regarding pair names another record", false, false)]
    public async Task T172_TheCommunicationIsRefiledBeforeTheStore_AndCannotBeVerified_EachRecordItNamesDecides(
        string refiledTo, bool secure, bool stored)
    {
        using var host = PickPathEmail(OrdinaryMatterZ, "sprk_matter");
        host.KnownNonSecurableTables.Add("sprk_servicerequest");
        using var archive = new ConfiguredArchive(Fixture);
        var emlId = await FirstSaveAsync(host);
        var accepted = await host.SendAsync(NamedAdd(emlId, "add-172-refiled"));
        accepted.StatusCode.Should().Be(HttpStatusCode.Accepted, await accepted.Content.ReadAsStringAsync());
        var request = new EntityReference("sprk_servicerequest", ServiceRequest);
        switch (refiledTo)
        {
            case "a request and an organization":
                RefileCommunication(host, new EntityReference("sprk_organization", Organization), request);
                break;
            case "a request and a project":
                RefileCommunication(host, request, new EntityReference("sprk_project", SecureProjectW));
                host.World.SecureRecords[("sprk_project", SecureProjectW)] = WContainer;
                break;
            case "a request, while its regarding pair names another record":
                // The second request takes the one typed link; the pair keeps the first.
                RefileCommunication(host, new EntityReference("sprk_servicerequest", OtherRequest), request);
                break;
            default:
                RefileCommunication(host, request);
                if (refiledTo != "a request")
                    host.World.Documents[emlId].MatterId = null;
                if (secure)
                    host.World.SecureRecords[("sprk_servicerequest", ServiceRequest)] = WContainer;
                break;
        }

        await ShouldBeStoredOnlyWhenAsync(host, "unchanged", ("sprk_matter", EmailFilingSaveHost.Y), stored);
    }

    [Theory]
    [InlineData("unchanged", true)]
    [InlineData("secure", false)]
    [InlineData("fault", false)]
    public async Task T172_TheEmailIsRefiledElsewhere_ThePickedRecordTheChildIsFiledTo_IsStillAsked(string change, bool stored)
    {
        using var host = PickPathEmail(OrdinaryMatterZ, "sprk_matter");
        using var archive = new ConfiguredArchive(Fixture);
        var emlId = await FirstSaveAsync(host);
        var accepted = await host.SendAsync(NamedAdd(emlId, $"add-172-pick-{change}"));
        accepted.StatusCode.Should().Be(HttpStatusCode.Accepted, await accepted.Content.ReadAsStringAsync());
        var organization = new EntityReference("sprk_organization", Organization);
        host.World.Documents[emlId].MatterId = null; // neither the .eml nor its communication names the pick any more
        RefileCommunication(host, organization);

        await ShouldBeStoredOnlyWhenAsync(host, change, ("sprk_matter", EmailFilingSaveHost.Y), stored);
    }

    [Fact]
    public async Task T172_AnAddBesideAnArchivedEml_WhoseCommunicationCannotBeVerified_IsNotStored()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.Y, "sprk_matter", AssociationStatusCodes.Resolved);
        host.KnownNonSecurableTables.Add("sprk_servicerequest");
        using var archive = new ConfiguredArchive(Fixture);
        var emlId = await ArchivedEmlAsync(host);
        var accepted = await host.SendAsync(NamedAdd(emlId, "add-172-archived-refiled"));
        accepted.StatusCode.Should().Be(HttpStatusCode.Accepted, await accepted.Content.ReadAsStringAsync());
        AddPayload(host).GetRawText().Should().Contain("BesideArchivedEml", "the add is beside an archived email");
        var request = new EntityReference("sprk_servicerequest", ServiceRequest);
        host.World.Documents[emlId].OtherFilingLinks["sprk_relatedservicerequest"] = request;
        RefileCommunication(host, request);

        var worker = await RanWorkerAsync(host, AddPayload(host));

        worker.Created.Should().BeEmpty();
        worker.Uploads.Should().BeEmpty();
    }

    // ── #4868: a first save's attachments ask the same question on the first try ─────────────────────────────────────────

    [Theory]
    [InlineData("unchanged", true)]
    [InlineData("secure", false)]
    [InlineData("fault", false)]
    public async Task T4868_AFirstSave_IsCheckedRightBeforeTheStore_LikeAnAdd(string change, bool stored)
    {
        using var host = PickPathEmail(OrdinaryMatterZ, "sprk_matter");
        using var archive = new ConfiguredArchive(Fixture);
        var payload = await FirstSavePayloadAsync(host);
        if (change == "secure")
            host.World.SecureRecords[("sprk_matter", EmailFilingSaveHost.Y)] = SecurePickContainer;
        if (change == "fault")
            host.World.FaultingRecordReads.Add(("sprk_matter", EmailFilingSaveHost.Y));

        await FirstSaveShouldStoreAsync(host, payload, stored ? EmailFilingSaveHost.DefaultContainer : null);
    }

    [Fact]
    public async Task T4868_AFirstSave_FiledLikeItsResolvedCommunication_WithASecurePick_StoresInTheCommunicationsContainer()
    {
        // The children are filed to X, never to the pick, so the pick's own container does not decide.
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project", AssociationStatusCodes.Resolved);
        host.World.SecureRecords[("sprk_matter", EmailFilingSaveHost.Y)] = SecurePickContainer;
        var payload = await FirstSavePayloadAsync(host);

        await FirstSaveShouldStoreAsync(host, payload, EmailFilingSaveHost.XContainer);
    }

    [Theory]
    [InlineData("unchanged", true)]
    [InlineData("secure", false)]
    [InlineData("fault", false)]
    public async Task T4868_AFirstSave_WhoseEmailIsFiledToAServiceRequest_TheRequestDecides(string change, bool stored)
    {
        using var host = PickPathEmail(ServiceRequest, "sprk_servicerequest", AssociationStatusCodes.Resolved);
        host.KnownNonSecurableTables.Add("sprk_servicerequest");
        using var archive = new ConfiguredArchive(Fixture);
        var payload = await FirstSavePayloadAsync(host);
        if (change == "secure")
            host.World.SecureRecords[("sprk_servicerequest", ServiceRequest)] = SecurePickContainer;
        if (change == "fault")
            host.World.FaultingRecordReads.Add(("sprk_servicerequest", ServiceRequest));

        await FirstSaveShouldStoreAsync(host, payload, stored ? EmailFilingSaveHost.DefaultContainer : null);
    }

    [Fact]
    public async Task T4868_AFirstSave_WhoseEmailIsFiledToAnOrganizationOnly_StillStores()
    {
        using var host = PickPathEmail(Organization, "sprk_organization", AssociationStatusCodes.Resolved);
        host.KnownNonSecurableTables.Add("sprk_organization");
        using var archive = new ConfiguredArchive(Fixture);
        var payload = await FirstSavePayloadAsync(host);

        await FirstSaveShouldStoreAsync(host, payload, EmailFilingSaveHost.DefaultContainer);
    }

    [Fact]
    public async Task T4868_AFirstSave_ToNoRecord_StillStores()
    {
        using var host = PickPathEmail(OrdinaryMatterZ, "sprk_matter");
        using var archive = new ConfiguredArchive(Fixture);
        var payload = await FirstSavePayloadAsync(host, toNoRecord: true);

        await FirstSaveShouldStoreAsync(
            host, payload, OfficeVersionSaveWorld.PayloadValue(payload, "ContainerId")!.ToString()!);
    }

    [Fact]
    public async Task T4868_AFirstSave_ToASecureRecord_StoresInItsOwnContainer()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.Y, "sprk_matter");
        host.World.SecureRecords[("sprk_matter", EmailFilingSaveHost.Y)] = SecurePickContainer;
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();
        var payload = await FirstSavePayloadAsync(host);

        await FirstSaveShouldStoreAsync(host, payload, SecurePickContainer);
    }

    [Fact]
    public async Task T4868_AFirstSave_WithASecureOwner_PlacedInTheCommunicationsContainer_StoresThere()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();
        var payload = await FirstSavePayloadAsync(host);

        await FirstSaveShouldStoreAsync(host, payload, EmailFilingSaveHost.XContainer);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task T4868_AFirstSave_WhoseEmailIsRefiledBeforeTheStore_TheRecordItsAttachmentsAreFiledToIsStillAsked(
        bool secure, bool stored)
    {
        using var host = PickPathEmail(OrdinaryMatterZ, "sprk_matter", AssociationStatusCodes.Resolved);
        host.KnownNonSecurableTables.Add("sprk_servicerequest");
        using var archive = new ConfiguredArchive(Fixture);
        var payload = await FirstSavePayloadAsync(host);
        // Neither the .eml nor its communication names Z any more, which the queued message still files the attachments to.
        var request = new EntityReference("sprk_servicerequest", ServiceRequest);
        var eml = host.World.Documents[Property(payload, "DocumentId").GetGuid()];
        eml.MatterId.Should().Be(OrdinaryMatterZ, "the .eml was filed to Z");
        eml.MatterId = null;
        eml.RelatedMatterId = null;
        eml.OtherFilingLinks["sprk_relatedservicerequest"] = request;
        RefileCommunication(host, request);
        if (secure)
            host.World.SecureRecords[("sprk_matter", OrdinaryMatterZ)] = SecurePickContainer;

        await FirstSaveShouldStoreAsync(host, payload, stored ? EmailFilingSaveHost.DefaultContainer : null);
    }

    [Fact]
    public async Task T4868_KnownLimit_AFirstSave_WhoseCommunicationsFilingCannotBeVerified_IsNotStored_LikeAnAdd()
    {
        using var host = PickPathEmail(ServiceRequest, "sprk_servicerequest", AssociationStatusCodes.Resolved);
        host.KnownNonSecurableTables.Add("sprk_servicerequest");
        using var archive = new ConfiguredArchive(Fixture);
        var payload = await FirstSavePayloadAsync(host);
        // The pair names a request that no typed link holds.
        RefileCommunication(
            host, new EntityReference("sprk_servicerequest", OtherRequest), new EntityReference("sprk_servicerequest", ServiceRequest));

        await FirstSaveShouldStoreAsync(host, payload, container: null);
    }

    /// <summary>The message a first save with A and B queued.</summary>
    private static async Task<JsonElement> FirstSavePayloadAsync(EmailFilingSaveHost host, bool toNoRecord = false)
    {
        var request = EmailWithAttachments(new List<string> { A, B });
        var response = await host.SendAsync(Post(toNoRecord ? request with { TargetEntity = null } : request));
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return host.World.FinalizationPayloads.Should().ContainSingle().Subject;
    }

    /// <summary>The first try stores A and B in <paramref name="container"/>, or (null) stores nothing and is retried.</summary>
    private static async Task FirstSaveShouldStoreAsync(EmailFilingSaveHost host, JsonElement payload, string? container)
    {
        var (worker, outcome) = await ProcessedAsync(host, payload);

        outcome.IsSuccess.Should().Be(container is not null, outcome.ErrorMessage);
        if (container is null)
        {
            outcome.Retryable.Should().BeTrue();
            worker.Uploads.Should().BeEmpty("no file reaches a shared container");
            worker.Created.Should().BeEmpty();
            return;
        }

        worker.Created.Select(c => c.Request.Name).Should().BeEquivalentTo(A, B);
        worker.Created.Should().OnlyContain(c => c.Request.ContainerId == container);
    }

    /// <summary>The communication, filed (Resolved) to other records after the add was accepted.</summary>
    private static void RefileCommunication(EmailFilingSaveHost host, EntityReference primary, params EntityReference[] also) =>
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Resolved, primary: primary, alsoFiledTo: also);

    private static readonly Guid OtherRequest = Guid.Parse("17200000-0000-4000-8000-0000000000a2");
    private static readonly Guid Organization = Guid.Parse("17200000-0000-4000-8000-0000000000e1");

    [Fact]
    public async Task T172_TheEmlIsLinkedOnlyThroughItsCommunication_WhoseRecordBecomesSecure_NothingIsStored()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.Y, "sprk_matter", AssociationStatusCodes.Resolved);
        using var archive = new ConfiguredArchive(Fixture);
        var emlId = await FirstSaveAsync(host);
        var accepted = await host.SendAsync(NamedAdd(emlId, "add-172-through-c"));
        accepted.StatusCode.Should().Be(HttpStatusCode.Accepted, await accepted.Content.ReadAsStringAsync());
        host.World.Documents[emlId].MatterId = null; // its only link left is its communication
        await ShouldBeStoredOnlyWhenAsync(host, "secure", ("sprk_matter", EmailFilingSaveHost.Y), stored: false);
    }

    [Fact]
    public async Task T172_TheRecordAndTheCommunicationsRecordAreSecureInTwoContainers_TheSharedDriveIsRefused()
    {
        using var host = PickPathEmail(OrdinaryMatterZ, "sprk_matter");
        using var archive = new ConfiguredArchive(Fixture);
        var emlId = await FirstSaveAsync(host);
        var accepted = await host.SendAsync(NamedAdd(emlId, "add-172-two-secure"));
        accepted.StatusCode.Should().Be(HttpStatusCode.Accepted, await accepted.Content.ReadAsStringAsync());
        SuggestToSecureProjectW(host, host.CommunicationId);
        await ShouldBeStoredOnlyWhenAsync(host, "secure", ("sprk_matter", EmailFilingSaveHost.Y), stored: false);
    }

    [Fact]
    public async Task T172_ASecurePick_ItsCommunicationUnderAnotherSecureRecord_IsStoredInThePicksOwnContainer()
    {
        using var host = PickPathEmail(OrdinaryMatterZ, "sprk_matter");
        using var archive = new ConfiguredArchive(Fixture);
        var emlId = await ArchivedEmlAsync(host, SecurePickContainer);
        host.World.SecureRecords[("sprk_matter", EmailFilingSaveHost.Y)] = SecurePickContainer;
        SuggestToSecureProjectW(host, host.CommunicationId);
        var accepted = await host.SendAsync(NamedAdd(emlId, "add-172-secure-pick"));
        accepted.StatusCode.Should().Be(HttpStatusCode.Accepted, await accepted.Content.ReadAsStringAsync());

        (await RunWorkerAsync(host, AddPayload(host))).ContainerId.Should().Be(SecurePickContainer);
    }

    /// <summary>An ordinary add the save accepted, its record changed as <paramref name="change"/> says, then the worker's run.</summary>
    private static async Task ShouldBeCheckedAgainAsync(EmailFilingSaveHost host, string change, bool stored)
    {
        var emlId = await FirstSaveAsync(host);
        var accepted = await host.SendAsync(NamedAdd(emlId, $"add-172-{change}"));
        accepted.StatusCode.Should().Be(HttpStatusCode.Accepted, await accepted.Content.ReadAsStringAsync());
        await ShouldBeStoredOnlyWhenAsync(host, change, ("sprk_matter", EmailFilingSaveHost.Y), stored);
    }

    /// <summary>Changes <paramref name="record"/> between the accepted save and the store, then runs the worker.</summary>
    private static async Task ShouldBeStoredOnlyWhenAsync(
        EmailFilingSaveHost host, string change, (string Entity, Guid Id) record, bool stored)
    {
        AddPayload(host).GetRawText().Should().NotContain("BesideArchivedEml", "it is an ordinary add");
        if (change == "secure")
            host.World.SecureRecords[record] = SecurePickContainer;
        if (change == "fault")
            host.World.FaultingRecordReads.Add(record);

        if (stored)
        {
            (await RunWorkerAsync(host, AddPayload(host))).ContainerId.Should().Be(EmailFilingSaveHost.DefaultContainer);
            return;
        }

        var worker = await RanWorkerAsync(host, AddPayload(host));
        worker.Created.Should().BeEmpty();
        worker.Uploads.Should().BeEmpty("no file reaches a shared container");
        worker.JobUpdates.Last().Should().Contain("\"Status\":3", "the add is reported as failed").And.Contain(B, "naming what was not added");
    }

    private static readonly Guid ServiceRequest = Guid.Parse("17200000-0000-4000-8000-0000000000a1");

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // filed like its Resolved C: the Filed path's own derivation (task 155h)
    public async Task T171_KeyMatchedReSave_OfAnArchivedEml_AddsTheNewAttachments_IntoTheArchive(bool resolved)
    {
        using var host = resolved
            ? PickPathEmail(EmailFilingSaveHost.Y, "sprk_matter", AssociationStatusCodes.Resolved)
            : PickPathEmail(OrdinaryMatterZ, "sprk_matter");
        using var archive = new ConfiguredArchive(Fixture);
        await ArchivedEmlAsync(host);

        var response = await host.SendAsync(EmailSave(new List<string> { A, B }, "resave-171"));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        OfficeVersionSaveWorld.PayloadValue(AddPayload(host), "ContainerId").Should().Be(Archive);
        AddPayload(host).GetRawText().Should().Contain("\"BesideArchivedEml\":true", "the worker asks the archive decision again");
    }

    [Fact]
    public async Task T171_KeyMatchedReSave_FiledLikeItsC_TheEmlIsInNeitherContainer_IsTheDuplicate_NothingWritten()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.Y, "sprk_matter", AssociationStatusCodes.Resolved);
        using var archive = new ConfiguredArchive(Fixture);
        await ArchivedEmlAsync(host, "b!somewhere-else-171");

        await ShouldBeTheDuplicateAsync(await host.SendAsync(EmailSave(new List<string> { A, B }, "resave-171-elsewhere")));
        ShouldHaveWrittenNothingMore(host);
    }

    [Fact]
    public async Task T171_CIsUnderASecureRecord_TheEmlInTheArchive_IsRefused_NothingWritten()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        using var archive = new ConfiguredArchive(Fixture);
        var emlId = await ArchivedEmlAsync(host);

        await ShouldBeTheNamedAddsContainerRefusalAsync(host, await host.SendAsync(NamedAdd(emlId, "add-171-secure-c")));
    }

    [Fact]
    public async Task T171_TheReadOfCsRootFaults_TheEmlInTheArchive_IsRefused_NothingWritten()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        using var archive = new ConfiguredArchive(Fixture);
        var emlId = await ArchivedEmlAsync(host);
        host.World.FaultingRecordReads.Add(("sprk_project", EmailFilingSaveHost.X));

        await ShouldBeTheNamedAddsContainerRefusalAsync(host, await host.SendAsync(NamedAdd(emlId, "add-171-fault")));
    }

    [Fact]
    public async Task T171_TheChildrensOwnerIsSecure_TheEmlInTheArchive_IsRefused_NothingWritten()
    {
        using var host = PickPathEmail(OrdinaryMatterZ, "sprk_matter");
        using var archive = new ConfiguredArchive(Fixture);
        var emlId = await ArchivedEmlAsync(host);
        host.World.Documents[emlId].OwningTeamId = SecureTeam; // the children take their .eml's own team (155e F3)
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();

        await ShouldBeTheNamedAddsContainerRefusalAsync(host, await host.SendAsync(NamedAdd(emlId, "add-171-secure-owner")));
    }

    [Fact]
    public async Task T171_ThePickIsNowSecure_TheEmlInTheArchive_IsRefused_NothingWritten()
    {
        using var host = PickPathEmail(OrdinaryMatterZ, "sprk_matter");
        using var archive = new ConfiguredArchive(Fixture);
        var emlId = await ArchivedEmlAsync(host);
        host.World.SecureRecords[("sprk_matter", EmailFilingSaveHost.Y)] = SecurePickContainer;

        await ShouldBeTheNamedAddsContainerRefusalAsync(host, await host.SendAsync(NamedAdd(emlId, "add-171-secure-pick")));
    }

    [Fact]
    public async Task T171_TheEmlIsInNeitherThePicksContainerNorTheArchive_IsRefused_NothingWritten()
    {
        using var host = PickPathEmail(OrdinaryMatterZ, "sprk_matter");
        using var archive = new ConfiguredArchive(Fixture);
        var emlId = await ArchivedEmlAsync(host, "b!somewhere-else-171");

        await ShouldBeTheNamedAddsContainerRefusalAsync(host, await host.SendAsync(NamedAdd(emlId, "add-171-elsewhere")));
    }

    // ── B (uac-r2): the caller's Read on C before P uses C's secure container ───────────────────────────────────────────

    [Fact]
    public async Task B_TheCallerMayNotReadC_TheOwnerIsSecure_IsRefusedOffice014NotRetryable_NothingWritten()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();
        host.World.EmailFiling.SetCallerRights(host.CommunicationId, AccessRights.Write | AccessRights.AppendTo);

        var refused = await host.SaveAsync();

        await ShouldBeRefusedOffice014Async(host, refused);
    }

    [Fact]
    public async Task B_TheCallerMayReadC_TheOwnerIsSecure_IsStoredInCsSecureContainer()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();
        host.World.EmailFiling.SetCallerRights(host.CommunicationId, AccessRights.Read);

        var response = await host.SaveAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        ShouldBeStoredInCsSecureContainer(host);
    }

    [Fact]
    public async Task B_TheCallersRightsOnCCannotBeRead_TheOwnerIsSecure_IsRefusedRetryable_NothingWritten()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();
        host.World.EmailFiling.SetCallerRights(host.CommunicationId, null); // no answer: an OBO or transport fault

        var refused = await host.SaveAsync();

        var body = await host.RefusalAsync(refused);
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_014");
        body["retryable"]!.GetValue<bool>().Should().BeTrue("M5's undecided refusal: a retry may succeed");
        body.ToJsonString().Should().NotContain(host.CommunicationId.ToString()).And.NotContain(EmailFilingSaveHost.X.ToString());
        ShouldHaveWrittenNothing(host);
    }

    [Fact]
    public async Task B_ANonSecureOwner_WithoutReadOnC_IsSavedOnThePickAsToday()
    {
        using var host = PickPathEmail(EmailFilingSaveHost.X, "sprk_project");
        host.World.EmailFiling.SetCallerRights(host.CommunicationId, AccessRights.None);

        var response = await host.SaveAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        host.World.CreatedDocumentRequests.Should().ContainSingle().Which.ContainerId.Should().Be(EmailFilingSaveHost.DefaultContainer);
    }

    // ── Helpers ────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The state before option P: an .eml stored in the pick's shared container, owned by the Secure team, whose add now
    /// resolves the same secure owner (rule 1).</summary>
    private static async Task<Guid> PreOptionPEmlAsync(EmailFilingSaveHost host)
    {
        var emlId = await FirstSaveAsync(host);
        host.World.CreatedDocumentRequests.Should().ContainSingle().Which.ContainerId.Should().Be(EmailFilingSaveHost.DefaultContainer);
        host.World.Documents[emlId].OwningTeamId = SecureTeam;
        host.DocumentOwnership.AnswerFor = _ => SecureOwner();
        return emlId;
    }

    private const string Archive = "b!email-archive-171";

    /// <summary>This test's <c>Communication:ArchiveContainerId</c>, on the class's shared host; put back afterwards.</summary>
    private sealed class ConfiguredArchive : IDisposable
    {
        private readonly CommunicationOptions _options;
        private readonly string? _before;

        internal ConfiguredArchive(OfficeVersionSaveEmailFilingHost host, string? container = Archive)
        {
            _options = host.Services.GetRequiredService<IOptions<CommunicationOptions>>().Value;
            _before = _options.ArchiveContainerId;
            _options.ArchiveContainerId = container;
        }

        public void Dispose() => _options.ArchiveContainerId = _before;
    }

    /// <summary>The first save's .eml, its file and row then in <paramref name="drive"/> (Spaarke's archiving stores it there).</summary>
    private static async Task<Guid> ArchivedEmlAsync(EmailFilingSaveHost host, string drive = Archive)
    {
        var emlId = await FirstSaveAsync(host);
        var row = host.World.Documents[emlId];
        var stored = host.World.SpeItems[row.ItemId!];
        var moved = new OfficeVersionSaveWorld.SpeItem { DriveId = drive, Id = stored.Id, Name = stored.Name };
        moved.Versions.AddRange(stored.Versions);
        host.World.SpeItems[stored.Id] = moved;
        row.DriveId = drive;
        return emlId;
    }

    /// <summary>The .eml row's own communication, set apart from the C the request's Message-ID reconciles to.</summary>
    private static readonly Guid RowsOwnC = Guid.Parse("16100000-0000-4000-8000-0000000000c7");

    /// <summary>Another SECURE project, with a container that is not X's.</summary>
    private static readonly Guid SecureProjectW = Guid.Parse("16100000-0000-4000-8000-0000000000a4");
    private const string WContainer = "b!w-container-161";

    /// <summary>A team that is not the secure owner's.</summary>
    private static readonly Guid OtherTeam = Guid.Parse("16100000-0000-4000-8000-0000000000f6");

    private static void SuggestToSecureProjectW(EmailFilingSaveHost host, Guid communication)
    {
        host.World.EmailFiling.SeedCommunication(
            communication, AssociationStatusCodes.Suggested, primary: new EntityReference("sprk_project", SecureProjectW));
        host.World.SecureRecords[("sprk_project", SecureProjectW)] = WContainer;
    }

    private const string A = "Settlement terms.pdf";
    private const string B = "Exhibit A.pdf";
    private static readonly SaveEntityReference MatterY = new() { EntityType = "matter", EntityId = EmailFilingSaveHost.Y };

    /// <summary>The first email save to the pick Y (A ticked, B not) and the .eml it created; its child A is seeded.</summary>
    private static async Task<Guid> FirstSaveAsync(EmailFilingSaveHost host)
    {
        var response = await host.SendAsync(EmailSave(new List<string> { A }, "first-save-161-fa"));
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var emlId = host.World.Documents.Values
            .Should().ContainSingle(d => d.FileName != null && d.FileName.EndsWith(".eml", StringComparison.OrdinalIgnoreCase)).Subject.Id;
        host.World.Documents[emlId].EmailMessageId = EmailFilingSaveHost.RfcId;
        host.World.SeedAttachmentChild(emlId, A);
        return emlId;
    }

    /// <summary>An email save to the pick Y with A and B attached and <paramref name="selection"/> ticked; the server keys it, so a
    /// re-save is task 138's key-matched add.</summary>
    private static HttpRequestMessage EmailSave(List<string> selection, string headerKey)
    {
        var request = EmailWithAttachments(selection);
        var message = new HttpRequestMessage(HttpMethod.Post, "/api/office/save") { Content = JsonContent.Create(request) };
        message.Headers.Add("X-Idempotency-Key", headerKey);
        return message;
    }

    /// <summary>Task 141's add that names its saved email, asking for B.</summary>
    private static HttpRequestMessage NamedAdd(Guid emlId, string key)
    {
        var json = JsonSerializer.SerializeToNode(EmailWithAttachments(new List<string> { B }))!.AsObject();
        json["Email"]!.AsObject()["savedDocumentId"] = emlId.ToString("D");
        var message = new HttpRequestMessage(HttpMethod.Post, "/api/office/save")
        {
            Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        message.Headers.Add("X-Idempotency-Key", key);
        return message;
    }

    private static SaveRequest EmailWithAttachments(List<string> selection)
    {
        var request = EmailFilingSaveHost.EmailSave(EmailFilingSaveHost.Y) with { TargetEntity = MatterY };
        return request with
        {
            Email = request.Email! with
            {
                Attachments = new List<AttachmentReference> { Pdf(A), Pdf(B) },
                SelectedAttachmentFileNames = selection,
            },
        };
    }

    private static AttachmentReference Pdf(string name) => new()
    {
        AttachmentId = $"att-{name}",
        FileName = name,
        ContentType = "application/pdf",
        Size = 20_000,
        ContentBase64 = Convert.ToBase64String(new byte[20_000]),
    };

    private static async Task ShouldBeTheDuplicateAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(text);
        var body = JsonNode.Parse(text)!;
        body["duplicate"]!.GetValue<bool>().Should().BeTrue("nothing is added: the mismatch's duplicate answer, as before");
        body["attachmentsAdded"].Should().BeNull();
    }

    /// <summary>Task 141's container refusal (OFFICE_009, 403), as for any .eml kept elsewhere than the pick's container.</summary>
    private static async Task ShouldBeTheNamedAddsContainerRefusalAsync(EmailFilingSaveHost host, HttpResponseMessage refused)
    {
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden, await refused.Content.ReadAsStringAsync());
        var body = await host.RefusalAsync(refused);
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_009");
        body["detail"]!.GetValue<string>().Should().StartWith("This record's documents are now kept somewhere else");
        body.ToJsonString().Should().NotContain(EmailFilingSaveHost.X.ToString()).And.NotContain(EmailFilingSaveHost.XContainer);
        ShouldHaveWrittenNothingMore(host);
    }

    /// <summary>Only the first save's job, message and document: the add queued and created nothing.</summary>
    private static void ShouldHaveWrittenNothingMore(EmailFilingSaveHost host)
    {
        host.World.FinalizationPayloads.Should().ContainSingle("only the first save's message; no add was queued");
        host.World.Jobs.Should().ContainSingle("the add wrote no job row");
        host.World.DocumentCreates.Should().Be(1, "only the first save's .eml");
        host.World.UploadSmallCalls.Should().Be(1, "only the first save's .eml upload");
        host.CommunicationWrites.Should().BeEmpty("C is never moved");
    }

    /// <summary>The add's finalization message (the second the host queued).</summary>
    private static JsonElement AddPayload(EmailFilingSaveHost host)
    {
        host.World.FinalizationPayloads.Should().HaveCount(2, "the first save's message, then the add's");
        return host.World.FinalizationPayloads.Last();
    }

    /// <summary>The add's message run by the REAL worker; the one child it creates for <see cref="B"/>.</summary>
    private static async Task<CreateDocumentRequest> RunWorkerAsync(EmailFilingSaveHost host, JsonElement payload)
    {
        return (await RanWorkerAsync(host, payload)).Created.Should().ContainSingle("the add creates the one attachment it names").Subject.Request;
    }

    /// <summary>The REAL worker after it ran the add's message, over the host's own container resolver.</summary>
    private static async Task<CarriedFilingWorker> RanWorkerAsync(EmailFilingSaveHost host, JsonElement payload)
    {
        var (worker, outcome) = await ProcessedAsync(host, payload);
        outcome.IsSuccess.Should().BeTrue();
        return worker;
    }

    private static async Task<(CarriedFilingWorker Worker, Sprk.Bff.Api.Workers.Office.JobOutcome Outcome)> ProcessedAsync(EmailFilingSaveHost host, JsonElement payload)
    {
        var node = JsonNode.Parse(payload.GetRawText())!.AsObject();
        node["TriggerAiProcessing"] = false;
        // The worker's .eml converter double makes its own parts, so the add's content picks are left out and the names select.
        node["EmailMetadata"]!.AsObject().Remove("SelectedAttachments");
        using var scope = host.Services.CreateScope();
        var worker = new CarriedFilingWorker(
            id => host.World.EmailFiling.CommunicationRow(id), scope.ServiceProvider.GetRequiredService<RecordContainerResolver>());
        return (worker, await worker.Worker.ProcessAsync(
            CarriedFilingWorker.Message(JsonSerializer.SerializeToElement(node)), CancellationToken.None));
    }

    private static JsonElement Property(JsonElement element, string name) =>
        element.EnumerateObject().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>An Outlook email save on the pick path (D3): C exists and is Suggested to <paramref name="suggestedTo"/>, so the
    /// .eml stays on the pick Y (a matter that is not secure, with no business-unit container: the configured default).</summary>
    private EmailFilingSaveHost PickPathEmail(Guid suggestedTo, string table, int status = AssociationStatusCodes.Suggested)
    {
        var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, status, primary: new EntityReference(table, suggestedTo));
        host.World.RecordNames[("sprk_matter", EmailFilingSaveHost.Y)] = PickName;
        host.KnownNonSecurableTables.Add("sprk_communication"); // a real table, as production classifies it
        return host;
    }

    /// <summary>A Word pane save creating a document: plain bytes the stamper passes through, to <paramref name="target"/> or to no
    /// record (the ribbon quick-save).</summary>
    private static SaveRequest DocumentSave(Guid? target) => new()
    {
        ContentType = SaveContentType.Document,
        TargetEntity = target is { } id ? new SaveEntityReference { EntityType = "matter", EntityId = id } : null,
        Document = new DocumentMetadata
        {
            FileName = "Notes.txt",
            ContentBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes($"Notes for 161 {Guid.NewGuid()}")),
        },
    };

    private static HttpRequestMessage Post(SaveRequest request) =>
        new(HttpMethod.Post, "/api/office/save") { Content = JsonContent.Create(request) };

    /// <summary>P: the document is filed to the pick, owned by the secure team, and stored in C's secure container (X's), never
    /// the pick's; the worker's children take the same container.</summary>
    private static void ShouldBeStoredInCsSecureContainer(EmailFilingSaveHost host)
    {
        var created = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.ContainerId.Should().Be(EmailFilingSaveHost.XContainer, "C's secure container")
            .And.NotBe(EmailFilingSaveHost.DefaultContainer, "never the pick's");
        created.OwningTeamId.Should().Be(SecureTeam);
        created.Association!.RecordId.Should().Be(EmailFilingSaveHost.Y, "filed to the pick (D3)");
        created.RelatedCommunicationId.Should().Be(host.CommunicationId);
        OfficeVersionSaveWorld.PayloadValue(host.World.FinalizationPayloads.Should().ContainSingle().Subject, "ContainerId")
            .Should().Be(EmailFilingSaveHost.XContainer, "the job's payload carries the same container");
        host.CommunicationWrites.Should().BeEmpty("C is never moved");
    }

    private static async Task ShouldBeRefusedOffice014Async(EmailFilingSaveHost host, HttpResponseMessage refused)
    {
        var body = await host.RefusalAsync(refused);
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_014");
        body["retryable"]!.GetValue<bool>().Should().BeFalse("the destination cannot be made secure; a retry does not change it");
        body.ToJsonString().Should()
            .NotContain(EmailFilingSaveHost.Y.ToString()).And.NotContain(OrdinaryMatterZ.ToString())
            .And.NotContain(PickName).And.NotContain(SecureTeam.ToString()).And.NotContain(host.CommunicationId.ToString());
        ShouldHaveWrittenNothing(host);
    }

    /// <summary>No job row, no SPE upload, no document, no finalization message (Service Bus), no communication write.</summary>
    private static void ShouldHaveWrittenNothing(EmailFilingSaveHost host)
    {
        host.ShouldHaveWrittenNothing();
        host.World.CreatedDocumentRequests.Should().BeEmpty("no document create was even attempted");
        host.World.FinalizationMessageKeys.Should().BeEmpty("no finalization job is enqueued");
        host.World.DocumentUpdates.Should().BeEmpty();
    }
}
