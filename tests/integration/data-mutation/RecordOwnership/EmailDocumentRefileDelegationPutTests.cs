// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 156b (invariant E-1; uac-r2 rulings G1, G4, Q3, Q4; owner answer D1) — re-filing an
//     email document through PUT /api/v1/documents/{id} re-files its communication C through the filing route's own handler, and
//     the mirror moves every email document of C; the checks run as the caller before any write, a failure after the first write
//     is 409 refile_unfinished, and no answer can be told from the same answer for an ordinary document.
//
// The REAL route (the document-route host of DocumentPutRefileStepsTests), the REAL gate, filing route handler, resolver and mirror
// run over EmailFilingMirrorWorld. Doubles are module boundaries only (ADR-038 §4): Dataverse (the world, the caller's scripted
// Dataverse), the document service and the caller's rights.

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.DataMutation.Communication;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentRefileDelegationPutTests : IClassFixture<EmailDocumentRefileDelegationPutFixture>
{
    private const string FullRights = "ReadAccess,WriteAccess,AppendToAccess";
    private const string NoAppendTo = "ReadAccess,WriteAccess";

    private static readonly Guid LinkedOnly = Guid.Parse("15615615-0000-4000-8000-000000000301");
    private static readonly Guid Standalone = Guid.Parse("15615615-0000-4000-8000-000000000302");
    private static readonly Guid Elsewhere = Guid.Parse("15615615-0000-4000-8000-000000000303");
    private static readonly Guid Contact = Guid.Parse("15615615-0000-4000-8000-000000000304");

    private readonly EmailDocumentRefileDelegationPutFixture _fixture;

    public EmailDocumentRefileDelegationPutTests(EmailDocumentRefileDelegationPutFixture fixture)
    {
        _fixture = fixture;
        _fixture.Fresh();
    }

    private EmailFilingMirrorWorld World => _fixture.World;

    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    private async Task<PutAnswer> PutAsync(Guid document, object body, string rights = FullRights)
    {
        using var client = _fixture.CreateClientWithRights(rights);
        var response = await client.PutAsJsonAsync($"/api/v1/documents/{document}", body);
        return await PutAnswer.ReadAsync(response);
    }

    /// <summary>Nothing was written anywhere: no PATCH as the caller (C included), no document write by the mirror or the route.</summary>
    private void NothingWritten(long communicationVersion)
    {
        _fixture.User.Patches.Should().BeEmpty("nothing is written, the communication included");
        World.Directory.Version("sprk_communication", CommunicationId).Should().Be(communicationVersion);
        Held(World.CommunicationRow, "sprk_regardingmatter").Should().Be(OldMatter);
        World.DocumentWrites.Should().BeEmpty();
        _fixture.DocumentUpdates.Should().BeEmpty("the route wrote no document");
        foreach (var document in EmailDocuments)
            Held(World.Row(document), "sprk_matter").Should().Be(OldMatter);
    }

    private void EveryEmailDocumentIsOn(Guid matter)
    {
        foreach (var document in EmailDocuments)
            Held(World.Row(document), "sprk_matter").Should().Be(matter, "the mirror moved every email document of the communication");
    }

    private static void NamesNoCommunication(PutAnswer answer)
    {
        answer.Body.Should().NotContainEquivalentOf("communication");
        answer.Body.Should().NotContain(CommunicationId.ToString()).And.NotContain(CommunicationId.ToString("N"));
        answer.Headers.Keys.Should().NotContain(k => k.Contains("communication", StringComparison.OrdinalIgnoreCase));
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Delegation: an email document's re-file re-files its communication
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData("eml")]
    [InlineData("attachment")]
    [InlineData("saved-attachment")]
    public async Task AnEmailDocument_ReFilesItsCommunication_AndEveryEmailDocumentEndsOnTheTarget(string which)
    {
        World.StandardDocuments();
        var document = which switch { "eml" => Eml, "attachment" => Attachment, _ => SavedAttachment };
        var handLinked = World.Directory.Version("sprk_document", HandLinked);

        var answer = await PutAsync(document, new { matterLookup = NewMatter });

        answer.Status.Should().Be(HttpStatusCode.OK, answer.Body);
        Held(World.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter, "the communication was re-filed");
        EveryEmailDocumentIsOn(NewMatter);
        Held(World.Row(HandLinked), "sprk_matter").Should().Be(OldMatter, "a document hand-linked to the old record is not the email's");
        World.Directory.Version("sprk_document", HandLinked).Should().Be(handLinked);
        _fixture.DocumentUpdates.Should().BeEmpty("the route never writes an email document on its own");
        _fixture.User.Patches.Should().ContainSingle().Which.Path.Should().Contain(CommunicationId.ToString("D"));
        JsonDocument.Parse(answer.Body).RootElement.GetProperty("data").GetProperty("id").GetString()
            .Should().Be(document.ToString(), "the 200 body is the document as re-read, as on the route's own path");
    }

    [Fact]
    public async Task AnEmailDocument_ReFiledToAProject_MovesTheCommunicationThere_AndClearsItsMatter()
    {
        World.StandardDocuments();

        var answer = await PutAsync(Attachment, new { projectLookup = Project });

        answer.Status.Should().Be(HttpStatusCode.OK, answer.Body);
        Held(World.CommunicationRow, "sprk_regardingproject").Should().Be(Project);
        Held(World.CommunicationRow, "sprk_regardingmatter").Should().BeNull("re-filing means moving: C's other record is cleared");
        foreach (var document in EmailDocuments)
            Held(World.Row(document), "sprk_project").Should().Be(Project);
    }

    [Fact]
    public async Task AnEmailDocument_ReFiledToAContact_MovesTheCommunicationToThatPerson()
    {
        // Control of the M5 case below: with the caller's AppendTo on the contact, the same PUT moves C there.
        World.StandardDocuments();

        var answer = await PutAsync(Eml, new { contactLookup = Contact });

        answer.Status.Should().Be(HttpStatusCode.OK, answer.Body);
        Held(World.CommunicationRow, "sprk_regardingperson").Should().Be(Contact);
        Held(World.CommunicationRow, "sprk_regardingmatter").Should().BeNull();
        foreach (var document in EmailDocuments)
            Held(World.Row(document), "sprk_relatedcontact").Should().Be(Contact);
    }

    [Fact]
    public async Task R2M1a_AnEmailDocumentsReFileThroughPut_NeverReparentsADocumentThroughTheRoute()
    {
        World.StandardDocuments();

        var answer = await PutAsync(Eml, new { matterLookup = NewMatter });

        answer.Status.Should().Be(HttpStatusCode.OK, answer.Body);
        _fixture.RouteReparents.Should().NotBeEmpty("the communication's re-file reparents it through the route's resolver");
        _fixture.RouteReparents.Should().OnlyContain(r => r.Table == "sprk_communication",
            "the email document is moved by the mirror, never by ReparentAsync on sprk_document");
    }

    [Fact]
    public async Task UnfileViaPut_PutCannotExpressAClear_AGuidEmptyLookupOnAnEmailDocumentIsRefused_AndNothingIsWritten()
    {
        // PUT's lookups are Guid?: a set value is always written as a reference (DataverseServiceClientImpl), so the route has no
        // clear. Guid.Empty on an email document is refused (the route's not-found body); the communication is never unfiled.
        World.StandardDocuments();
        var version = World.Directory.Version("sprk_communication", CommunicationId);

        var answer = await PutAsync(Eml, new { matterLookup = Guid.Empty });

        answer.Status.Should().Be(HttpStatusCode.NotFound, answer.Body);
        NamesNoCommunication(answer);
        NothingWritten(version);
    }

    // ── D1: an unconfirmed communication is moved AND confirmed ────────────────────────────────────────────────────

    [Fact]
    public async Task D1_AnUnconfirmedCommunication_IsMovedAndResolved_AndItsDocumentsFollow()
    {
        // A Suggested filing writes no document (owner Q1): C's email documents are filed to nothing until C is confirmed.
        SuggestedWithItsDocumentsUnfiled();

        var answer = await PutAsync(Eml, new { matterLookup = NewMatter });

        answer.Status.Should().Be(HttpStatusCode.OK, answer.Body);
        Held(World.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter);
        World.CommunicationRow.GetAttributeValue<OptionSetValue>("sprk_associationstatus").Value
            .Should().Be(AssociationStatusCodes.Resolved, "a person's re-file of an email document confirms its communication (D1)");
        EveryEmailDocumentIsOn(NewMatter);
        _fixture.User.Patches.Should().HaveCount(2, "the move, then the status, both as the caller");
    }

    [Fact]
    public async Task D1_AStatusWriteThatFailsAfterTheMove_Is409RefileUnfinished_AndTheMoveStands()
    {
        SuggestedWithItsDocumentsUnfiled();
        _fixture.User.OnPatch = (path, body) =>
        {
            World.Directory.ApplyPatch(path, body);
            _fixture.User.PatchStatus = StatusCodes.Status500InternalServerError; // every PATCH after the move fails
        };

        var answer = await PutAsync(Eml, new { matterLookup = NewMatter });

        answer.Status.Should().Be(HttpStatusCode.Conflict, answer.Body);
        answer.ReasonCode.Should().Be(EmailDocumentFilingMirror.UnfinishedReasonCode);
        NamesNoCommunication(answer);
        Held(World.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter, "the move is never undone");
        World.CommunicationRow.GetAttributeValue<OptionSetValue>("sprk_associationstatus").Value
            .Should().Be(AssociationStatusCodes.Suggested);
    }

    [Fact]
    public async Task D1_DocumentsFiledToAnUnconfirmedCommunicationsEarlierRecord_FollowTheConfirm_AndTheMarkerIsCleared()
    {
        // Must fire (task 156 review F1): the move runs while C is unconfirmed (its pass moves nothing), then the confirm. Before
        // the fix a document already filed to C's OLD record was not within C's filing as the confirm read it, so the mirror left
        // it there for good and the PUT answered 409. Now C's earlier filing is marked before the confirm, the confirm alone moves
        // every email document (no retry), and the marker is cleared.
        World.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Suggested)));
        World.StandardDocuments();

        var answer = await PutAsync(Eml, new { matterLookup = NewMatter });

        answer.Status.Should().Be(HttpStatusCode.OK, answer.Body);
        Held(World.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter);
        World.CommunicationRow.GetAttributeValue<OptionSetValue>("sprk_associationstatus").Value.Should().Be(AssociationStatusCodes.Resolved);
        EveryEmailDocumentIsOn(NewMatter);
        Held(World.Row(HandLinked), "sprk_matter").Should().Be(OldMatter, "a hand-linked document is not the email's");
        World.MarkerWrites.Should().NotBeEmpty("the earlier filing was marked before the confirm");
        World.CommunicationRow.GetAttributeValue<string>(EmailDocumentFilingMirror.PendingMarkerColumn)
            .Should().BeNullOrEmpty("the confirm's pass cleared the marker once nothing was pending");
    }

    [Fact]
    public async Task B1_AFailedConfirm_LeavesAMarkerWhosePendingDocumentsAreOnlyOnesTheCallerMayWrite()
    {
        // Uac-r2 review B1 (2026-12-15): a later no-person pass moves the marker's pending documents on trust. The person was asked
        // Write on the document they named (and C), never on its siblings, so the mark made before the confirm adds no sibling.
        World.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Suggested)));
        World.StandardDocuments();
        _fixture.Probe.Rights[Attachment] = AccessRights.Read;
        _fixture.Probe.Rights[SavedAttachment] = AccessRights.Read;
        _fixture.User.OnPatch = (path, body) =>
        {
            World.Directory.ApplyPatch(path, body);
            _fixture.User.PatchStatus = StatusCodes.Status500InternalServerError; // the confirm after the move fails
        };

        var answer = await PutAsync(Eml, new { matterLookup = NewMatter });

        answer.Status.Should().Be(HttpStatusCode.Conflict, answer.Body);
        World.MarkerWrites.Should().NotBeEmpty("the earlier filing was marked before the confirm");
        var marker = EmailDocumentFilingPendingMarker.Parse(
            World.CommunicationRow.GetAttributeValue<string>(EmailDocumentFilingMirror.PendingMarkerColumn));
        marker.State.Should().Be(EmailDocumentFilingPendingMarker.MarkerState.Valid);
        marker.Prior.Should().Contain(r => r.Id == OldMatter, "the confirm still needs C's earlier filing");
        marker.Overflow.Should().BeFalse();
        marker.Pending.Should().BeSubsetOf(new[] { Eml }, "only a document the caller may write is ever pending");
    }

    [Fact]
    public async Task B3_AMarkThatDoesNotHold_LeavesTheCommunicationUnconfirmed_AndIs409RefileUnfinished()
    {
        // Uac-r2 review B3 (2026-12-15): C carries a marker this mirror cannot read, so the earlier filing cannot be marked.
        // Confirming C then would lose that filing for good; instead C stays unconfirmed and the re-file is unfinished.
        World.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Suggested)),
            (EmailDocumentFilingMirror.PendingMarkerColumn, "not a marker"));
        World.StandardDocuments();

        var answer = await PutAsync(Eml, new { matterLookup = NewMatter });

        answer.Status.Should().Be(HttpStatusCode.Conflict, answer.Body);
        answer.ReasonCode.Should().Be(EmailDocumentFilingMirror.UnfinishedReasonCode);
        NamesNoCommunication(answer);
        Held(World.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter, "the move is never undone");
        World.CommunicationRow.GetAttributeValue<OptionSetValue>("sprk_associationstatus").Value
            .Should().Be(AssociationStatusCodes.Suggested, "a mark that does not hold is never followed by the confirm");
        _fixture.User.Patches.Should().HaveCount(1, "the move only");
    }

    [Fact]
    public async Task D1_ARefusedMoveOfAnUnconfirmedCommunication_WritesNoMarker()
    {
        World.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Suggested)));
        World.StandardDocuments();
        _fixture.User.NoAppendTo.Add(NewMatter);

        var answer = await PutAsync(Eml, new { matterLookup = NewMatter });

        answer.Status.Should().NotBe(HttpStatusCode.OK, answer.Body);
        World.MarkerWrites.Should().BeEmpty("a refused move writes nothing, the marker included");
        Held(World.CommunicationRow, "sprk_regardingmatter").Should().Be(OldMatter);
    }

    /// <summary>C suggested to the old matter (its regarding written, not confirmed), its email documents filed to nothing.</summary>
    private void SuggestedWithItsDocumentsUnfiled()
    {
        World.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Suggested)));
        World.EmlArchive();
        World.Document(Attachment, EmailAttachmentSource, ("sprk_relatedcommunication", CommunicationRef));
        World.Document(SavedAttachment, ("sprk_parentdocument", new EntityReference("sprk_document", Eml)));
    }

    // ── G4: a failure after the first write ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task G4_AMirrorThatCannotFinish_Is409RefileUnfinished_NamingNoRecord()
    {
        World.StandardDocuments();
        World.BeforeDocumentWrite = id => World.Directory.Write(
            "sprk_document", id, new Dictionary<string, object?> { ["sprk_documentdescription"] = Guid.NewGuid().ToString() });

        var answer = await PutAsync(Eml, new { matterLookup = NewMatter });

        answer.Status.Should().Be(HttpStatusCode.Conflict, answer.Body);
        answer.ReasonCode.Should().Be(EmailDocumentFilingMirror.UnfinishedReasonCode);
        NamesNoCommunication(answer);
        answer.Body.Should().NotContain(NewMatter.ToString()).And.NotContain(Eml.ToString());
        Held(World.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter, "the communication's change stands");
    }

    // ── G1: every check, as the caller, before any write ──────────────────────────────────────────────────────────

    [Fact]
    public async Task B2_AMoveThatLeftAnEmailDocumentBehind_Is409RefileUnfinished_NotDone()
    {
        // Uac-r2 review B2 (2026-12-15): the filing route answers 200 with a count of the email's documents the person may not
        // write (left behind). The named document moved, but the re-file is not finished: never answered as done.
        World.StandardDocuments();
        _fixture.User.NoWrite.Add(Attachment); // the mirror asks the person's Write on each document it moves

        var answer = await PutAsync(Eml, new { matterLookup = NewMatter });

        answer.Status.Should().Be(HttpStatusCode.Conflict, answer.Body);
        answer.ReasonCode.Should().Be(EmailDocumentFilingMirror.UnfinishedReasonCode);
        NamesNoCommunication(answer);
        Held(World.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter, "the move is never undone");
        Held(World.Row(Eml), "sprk_matter").Should().Be(NewMatter);
        Held(World.Row(Attachment), "sprk_matter").Should().Be(OldMatter, "the caller may not write it, so it was left behind");
    }

    [Fact]
    public void B2_DocumentsLeftBehind_IsReadFromTheTypedBody()
    {
        DocumentPutEmailRefile.DocumentsLeftBehind(Results.Ok(new ChildRecordEndpoints.CommunicationStatusChanged(2))).Should().Be(2);
        DocumentPutEmailRefile.DocumentsLeftBehind(Results.Ok(new ChildRecordEndpoints.CommunicationStatusChanged(0))).Should().Be(0);
        DocumentPutEmailRefile.DocumentsLeftBehind(Results.NoContent()).Should().Be(0);
    }

    [Fact]
    public async Task G1_NoWriteOnTheDocument_IsRefused_AndNothingIsWritten()
    {
        World.StandardDocuments();
        var version = World.Directory.Version("sprk_communication", CommunicationId);
        _fixture.Probe.Rights[Eml] = AccessRights.Read | AccessRights.AppendTo;

        var answer = await PutAsync(Eml, new { matterLookup = NewMatter });

        answer.Status.Should().Be(HttpStatusCode.Forbidden, answer.Body);
        NamesNoCommunication(answer);
        NothingWritten(version);
    }

    [Fact]
    public async Task G1_NoWriteOnTheCommunication_IsRefused_AndNothingIsWritten()
    {
        World.StandardDocuments();
        var version = World.Directory.Version("sprk_communication", CommunicationId);
        _fixture.Probe.Rights[CommunicationId] = AccessRights.Read | AccessRights.AppendTo;

        var answer = await PutAsync(Eml, new { matterLookup = NewMatter });

        answer.Status.Should().Be(HttpStatusCode.Forbidden, answer.Body);
        NamesNoCommunication(answer);
        NothingWritten(version);
        _fixture.Probe.Asked.Should().Contain(("sprk_communications", CommunicationId), "Write on C is asked as the caller");
    }

    [Fact]
    public async Task G1_AFaultAskingWriteOnTheCommunication_Denies_AndNothingIsWritten()
    {
        World.StandardDocuments();
        var version = World.Directory.Version("sprk_communication", CommunicationId);
        _fixture.Probe.FaultOn = CommunicationId;

        var answer = await PutAsync(Eml, new { matterLookup = NewMatter });

        answer.Status.Should().Be(HttpStatusCode.Forbidden, answer.Body);
        NothingWritten(version);
    }

    [Fact]
    public async Task G1_NoAppendToOnTheTarget_IsRefused_AndNothingIsWritten()
    {
        World.StandardDocuments();
        var version = World.Directory.Version("sprk_communication", CommunicationId);

        var answer = await PutAsync(Eml, new { matterLookup = NewMatter }, NoAppendTo);

        answer.Status.Should().Be(HttpStatusCode.Forbidden, answer.Body);
        NamesNoCommunication(answer);
        NothingWritten(version);
    }

    [Fact]
    public async Task G1_NoF3ForAMoveOutOfASecureRecord_IsRefused_AndNothingIsWritten()
    {
        World.EmailCommunication(("sprk_regardingmatter", MatterRef(SecureMatter)));
        World.EmlArchive(("sprk_matter", MatterRef(SecureMatter)));
        World.Document(Attachment, ("sprk_relatedcommunication", CommunicationRef), EmailAttachmentSource,
            ("sprk_matter", MatterRef(SecureMatter)));
        var version = World.Directory.Version("sprk_communication", CommunicationId);

        var answer = await PutAsync(Eml, new { matterLookup = NewMatter });

        answer.Status.Should().Be(HttpStatusCode.Forbidden, answer.Body);
        NamesNoCommunication(answer);
        _fixture.User.Patches.Should().BeEmpty();
        World.Directory.Version("sprk_communication", CommunicationId).Should().Be(version);
        Held(World.CommunicationRow, "sprk_regardingmatter").Should().Be(SecureMatter);
        World.DocumentWrites.Should().BeEmpty();
        _fixture.DocumentUpdates.Should().BeEmpty();
    }

    [Fact]
    public async Task Control_WithF3_TheSameMoveOutOfASecureRecord_IsMade()
    {
        World.EmailCommunication(("sprk_regardingmatter", MatterRef(SecureMatter)));
        World.EmlArchive(("sprk_matter", MatterRef(SecureMatter)));
        _fixture.User.FullAccessOn.Add(SecureMatter);

        var answer = await PutAsync(Eml, new { matterLookup = NewMatter });

        answer.Status.Should().Be(HttpStatusCode.OK, answer.Body);
        Held(World.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter);
        Held(World.Row(Eml), "sprk_matter").Should().Be(NewMatter);
    }

    [Fact]
    public async Task G1_TheMirrorsM5PreCheckSaysNo_IsTheRoutesNotFound_AndNothingIsWritten()
    {
        // M5: before C's change is written the mirror asks the caller's AppendTo, in Dataverse, on every record C's email documents
        // will be filed to. Here a contact: the route's own AppendTo check (the caller's rights service) allows it, Dataverse says no.
        World.StandardDocuments();
        _fixture.User.NoAppendTo.Add(Contact);
        var version = World.Directory.Version("sprk_communication", CommunicationId);

        var answer = await PutAsync(Eml, new { contactLookup = Contact });

        answer.Status.Should().Be(HttpStatusCode.NotFound, answer.Body);
        NamesNoCommunication(answer);
        answer.Body.Should().NotContain(Contact.ToString());
        NothingWritten(version);
    }

    // ── Q3: a C-side answer reads as the same answer for an ordinary document ─────────────────────────────────────

    [Fact]
    public async Task Q3_NoWriteOnTheCommunication_AnswersByteForByteAsAnOrdinaryDocumentWithoutAppendTo()
    {
        World.StandardDocuments();
        var ordinary = await PutAsync(HandLinked, new { matterLookup = NewMatter }, NoAppendTo);
        _fixture.Probe.Rights[CommunicationId] = AccessRights.Read | AccessRights.AppendTo;

        var delegated = await PutAsync(Eml, new { matterLookup = NewMatter });

        ordinary.Status.Should().Be(HttpStatusCode.Forbidden, ordinary.Body);
        delegated.ShouldBeIdenticalTo(ordinary);
    }

    [Fact]
    public async Task Q3_NoAppendToOnTheTarget_AnswersByteForByteAsAnOrdinaryDocument()
    {
        World.StandardDocuments();
        var ordinary = await PutAsync(HandLinked, new { matterLookup = NewMatter }, NoAppendTo);

        var delegated = await PutAsync(Eml, new { matterLookup = NewMatter }, NoAppendTo);

        ordinary.Status.Should().Be(HttpStatusCode.Forbidden, ordinary.Body);
        delegated.ShouldBeIdenticalTo(ordinary);
    }

    [Fact]
    public async Task Q3_TheCommunicationsF3Refusal_AnswersByteForByteAsAnOrdinaryDocumentWithoutAppendTo()
    {
        World.EmailCommunication(("sprk_regardingmatter", MatterRef(SecureMatter)));
        World.EmlArchive(("sprk_matter", MatterRef(SecureMatter)));
        World.Document(HandLinked, ("sprk_matter", MatterRef(OldMatter)));
        var ordinary = await PutAsync(HandLinked, new { matterLookup = NewMatter }, NoAppendTo);

        var delegated = await PutAsync(Eml, new { matterLookup = NewMatter });

        ordinary.Status.Should().Be(HttpStatusCode.Forbidden, ordinary.Body);
        delegated.ShouldBeIdenticalTo(ordinary);
    }

    [Fact]
    public async Task Q3_TheMirrorsM5Refusal_AnswersByteForByteAsTheSameDocumentNotFound()
    {
        World.StandardDocuments();
        _fixture.MissingDocuments[Eml] = true;
        var ordinary = await PutAsync(Eml, new { contactLookup = Contact });
        _fixture.MissingDocuments.Clear();
        _fixture.User.NoAppendTo.Add(Contact);

        var delegated = await PutAsync(Eml, new { contactLookup = Contact });

        ordinary.Status.Should().Be(HttpStatusCode.NotFound, ordinary.Body);
        delegated.ShouldBeIdenticalTo(ordinary);
    }

    /// <summary>Every C-side result kind the filing route answers, with C's noun and id in it, as the route builds them.</summary>
    public static TheoryData<int, string?> CommunicationSideKinds() => new()
    {
        { StatusCodes.Status403Forbidden, "child_record.denied" },
        { StatusCodes.Status404NotFound, "child_record.not_found" },
        { StatusCodes.Status409Conflict, "secure_filing_refused" },
        { StatusCodes.Status400BadRequest, "child_record.invalid_payload" },
        { StatusCodes.Status503ServiceUnavailable, "child_record.owner_unavailable" },
        { StatusCodes.Status500InternalServerError, "child_record.no_decision" },
    };

    private static IResult CommunicationSide(int status, string? reasonCode, string subject) => Results.Problem(
        statusCode: status, title: "Not permitted",
        detail: $"The communication {CommunicationId} was not saved: communication '{subject}' refused.",
        extensions: new Dictionary<string, object?> { ["reasonCode"] = reasonCode, ["communicationId"] = CommunicationId });

    /// <summary>The REAL route's answer for an ordinary document in the same situation, where the route has a fixed body for it:
    /// 403 (no AppendTo on the target), 404 (the document is not found; a C-side 409 secure refusal reads as it), 500 (the write
    /// faulted). A 400 or 503 of the ordinary route carries its own exception message or refusal reason, so it has no fixed body
    /// to compare with: null.</summary>
    private async Task<PutAnswer?> OrdinaryDocumentAnswerAsync(int status)
    {
        World.StandardDocuments();
        switch (status)
        {
            case StatusCodes.Status403Forbidden:
                return await PutAsync(HandLinked, new { matterLookup = NewMatter }, NoAppendTo);
            case StatusCodes.Status404NotFound or StatusCodes.Status409Conflict:
                _fixture.MissingDocuments[Eml] = true;
                return await PutAsync(Eml, new { matterLookup = NewMatter });
            case StatusCodes.Status500InternalServerError:
                _fixture.FailingUpdates[HandLinked] = true;
                return await PutAsync(HandLinked, new { matterLookup = NewMatter });
            default:
                return null;
        }
    }

    [Theory]
    [MemberData(nameof(CommunicationSideKinds))]
    public async Task Q3_EveryCommunicationSideKind_MapsToTheOrdinaryDocumentsAnswer_ByteForByte_NamingNoCommunication(int status, string? reasonCode)
    {
        var mapped = await PutAnswer.ExecuteAsync(
            DocumentPutEmailRefile.Map(CommunicationSide(status, reasonCode, "Re: Smith v Jones"), Eml.ToString(), Trace));

        mapped.Status.Should().Be((HttpStatusCode)status == HttpStatusCode.Conflict ? HttpStatusCode.NotFound : (HttpStatusCode)status);
        NamesNoCommunication(mapped);

        // Condition 4: nothing of C's answer (its reason, its detail, its subject) tells two refusals apart.
        var otherRefusal = await PutAnswer.ExecuteAsync(
            DocumentPutEmailRefile.Map(CommunicationSide(status, "another.reason", "Privileged: board minutes"), Eml.ToString(), Trace));
        mapped.ShouldBeIdenticalTo(otherRefusal);

        // And it is the ordinary document's own answer, taken from the real route (not rebuilt here), where the route has one:
        // the same status, body bytes and content type (the host's middleware headers are not part of Map's result; the route-level
        // Q3 tests above compare those too).
        if (await OrdinaryDocumentAnswerAsync(status) is { } ordinary)
        {
            ordinary.Status.Should().Be(mapped.Status, ordinary.Body);
            mapped.Body.Should().Be(ordinary.Body);
            mapped.Headers["Content-Type"].Should().Be(ordinary.Headers["Content-Type"]);
        }
    }

    [Theory]
    [InlineData(EmailDocumentFilingMirror.UnfinishedReasonCode)]
    [InlineData(RecordOwnerUnsettledException.ReasonCode)]
    public async Task Q3_AWrittenButUnfinishedCommunicationSide_Is409RefileUnfinished_NamingNoCommunication(string reasonCode)
    {
        var communicationSide = Results.Problem(
            statusCode: 409, title: EmailDocumentFilingMirror.UnfinishedTitle, detail: EmailDocumentFilingMirror.UnfinishedMessage,
            extensions: new Dictionary<string, object?> { ["reasonCode"] = reasonCode });

        var mapped = await PutAnswer.ExecuteAsync(DocumentPutEmailRefile.Map(communicationSide, Eml.ToString(), Trace));

        mapped.Status.Should().Be(HttpStatusCode.Conflict);
        mapped.ReasonCode.Should().Be(EmailDocumentFilingMirror.UnfinishedReasonCode);
        NamesNoCommunication(mapped);
    }

    private const string Trace = EmailDocumentRefileDelegationPutFixture.FixedTraceId;

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Unchanged and own re-file paths
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    private void TookTheRoutesOwnPath(PutAnswer answer, Guid document, long communicationVersion)
    {
        answer.Status.Should().Be(HttpStatusCode.OK, answer.Body);
        _fixture.DocumentUpdates.Should().Equal(document);
        _fixture.User.Patches.Should().BeEmpty("the communication is not re-filed");
        World.Directory.Version("sprk_communication", CommunicationId).Should().Be(communicationVersion);
    }

    [Fact]
    public async Task ARename_OfAnEmailDocument_IsUnchanged()
    {
        World.StandardDocuments();
        var version = World.Directory.Version("sprk_communication", CommunicationId);

        var answer = await PutAsync(Eml, new { name = "renamed.eml" });

        TookTheRoutesOwnPath(answer, Eml, version);
        Held(World.Row(Eml), "sprk_matter").Should().Be(OldMatter);
    }

    [Fact]
    public async Task ANonEmailDocument_KeepsItsOwnReFile()
    {
        World.StandardDocuments();
        var version = World.Directory.Version("sprk_communication", CommunicationId);

        var answer = await PutAsync(HandLinked, new { matterLookup = NewMatter });

        TookTheRoutesOwnPath(answer, HandLinked, version);
        _fixture.RouteReparents.Should().Contain(("sprk_document", HandLinked));
    }

    [Fact]
    public async Task B4_AnEmailDocumentFiledOnItsOwn_KeepsItsOwnReFile_AndNeverMovesOrConfirmsTheCommunication()
    {
        // Uac-r2 review B4 (2026-12-15): the attachment is filed apart from C (C on OldMatter, it on NewMatter). Its re-file is its
        // own, asked as the caller on that document only; C is never moved or confirmed.
        World.StandardDocuments();
        World.Row(Attachment)["sprk_matter"] = MatterRef(NewMatter);
        var version = World.Directory.Version("sprk_communication", CommunicationId);

        var answer = await PutAsync(Attachment, new { matterLookup = OldMatter });

        TookTheRoutesOwnPath(answer, Attachment, version);
        _fixture.RouteReparents.Should().Contain(("sprk_document", Attachment));
        Held(World.CommunicationRow, "sprk_regardingmatter").Should().Be(OldMatter);
    }

    [Fact]
    public async Task Message3880_AMessageAttachmentsReFile_ReFilesItsMessage_AndTheAttachmentFollows()
    {
        // #3880: a chat Message's attachment is filed like the Message, so re-filing it re-files the Message (delegated), exactly
        // as an email attachment re-files its email.
        World.MessageWithAttachment();

        var answer = await PutAsync(MessageAttachment, new { matterLookup = NewMatter });

        answer.Status.Should().Be(HttpStatusCode.OK, answer.Body);
        Held(World.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter, "the Message was re-filed");
        Held(World.Row(MessageAttachment), "sprk_matter").Should().Be(NewMatter, "the mirror moved the Message's attachment");
        _fixture.DocumentUpdates.Should().BeEmpty("the route never writes a Message Attachment on its own");
        _fixture.User.Patches.Should().ContainSingle().Which.Path.Should().Contain(CommunicationId.ToString("D"));
        _fixture.RouteReparents.Should().OnlyContain(r => r.Table == "sprk_communication");
    }

    [Theory]
    [InlineData("sprk_matter", "sprk_matter", new[] { "sprk_matter" })]
    [InlineData("sprk_Matter@odata.bind", "sprk_matter", new[] { "sprk_matter" })]
    [InlineData("sprk_relatedmatter", "sprk_matter", new[] { "sprk_relatedmatter", "sprk_matter" })]
    [InlineData("sprk_project", "sprk_project", new[] { "sprk_project" })]
    [InlineData("sprk_relatedproject", "sprk_project", new[] { "sprk_relatedproject", "sprk_project" })]
    [InlineData("sprk_relatedcontact", "contact", new[] { "sprk_relatedcontact" })]
    public void B4_TheReReadAcceptsTheRecordOnlyInTheNamedColumn_OrADirectColumnForARelatedOne(
        string named, string table, string[] expected)
    {
        // A change naming a DIRECT column is filed only when the record is in that column (must fire: the related twin does not
        // count); a related column may end in the table's direct column, where the mapping files C's governing record.
        DocumentPutEmailRefile.FiledColumnsFor(named, table).Should().Equal(expected);
    }

    /// <summary>An ordinary document on <see cref="OldMatter"/>, both matters at the given levels in the stamp world, the document
    /// inheriting <paramref name="oldLevel"/> (its record says so: no own narrowing).</summary>
    private void OrdinaryDocumentBetween(int oldLevel, int newLevel)
    {
        World.Document(Standalone, ("sprk_matter", MatterRef(OldMatter)));
        World.Stamps
            .Add("sprk_matter", OldMatter, ("sprk_accesspermission", new OptionSetValue(oldLevel)))
            .Add("sprk_matter", NewMatter, ("sprk_accesspermission", new OptionSetValue(newLevel)));
        World.Stamps.Set("sprk_document", Standalone, "sprk_accesspermission", new OptionSetValue(oldLevel));
        World.Stamps.Set("sprk_document", Standalone, Sprk.Bff.Api.Services.Access.AccessInheritance.Column,
            new Sprk.Bff.Api.Services.Access.AccessInheritance([], false, oldLevel, false, null).Serialize());
    }

    [Theory]
    [InlineData(Standard, Restricted)]
    [InlineData(Restricted, Standard)]
    public async Task AnOrdinaryDocumentsOwnReFile_TakesTheAccessPermissionOfItsNewParent(int oldLevel, int newLevel)
    {
        // Must fire: before the task 156 review fix (a master defect) PUT's own re-file never refreshed it, so the document kept
        // the Access Permission of the parent it left.
        OrdinaryDocumentBetween(oldLevel, newLevel);

        var answer = await PutAsync(Standalone, new { matterLookup = NewMatter });

        answer.Status.Should().Be(HttpStatusCode.OK, answer.Body);
        _fixture.RouteReparents.Should().Contain(("sprk_document", Standalone), "the document's own re-file");
        Held(World.Row(Standalone), "sprk_matter").Should().Be(NewMatter);
        World.StampedAccess("sprk_document", Standalone).Should().Be(newLevel, "an inherited value follows the new parent");
    }

    [Fact]
    public async Task B6_ADocumentNarrowedByHand_ReFiledByPutToAStandardMatter_StaysRestricted()
    {
        // Must not loosen: the document's own narrowing (recorded) is max'ed with what the new parent gives; it is never widened.
        OrdinaryDocumentBetween(Standard, Standard);
        World.NarrowedByHand(Standalone, OldMatter);

        var answer = await PutAsync(Standalone, new { matterLookup = NewMatter });

        answer.Status.Should().Be(HttpStatusCode.OK, answer.Body);
        _fixture.RouteReparents.Should().Contain(("sprk_document", Standalone), "the document's own re-file");
        Held(World.Row(Standalone), "sprk_matter").Should().Be(NewMatter);
        World.StampedAccess("sprk_document", Standalone).Should().Be(Restricted, "its own narrowing is never loosened");
        World.OwnNarrowingRecorded(Standalone).Should().Be(Restricted, "the own narrowing is still recorded");
        World.Stamps.AccessPermissionWrites.Should().NotContain(w => w.Table == "sprk_document" && w.Id == Standalone && w.Value != Restricted);
    }

    [Fact]
    public async Task B6_AnEmailAttachmentNarrowedByHand_MovedWithItsCommunicationByPut_StaysRestricted()
    {
        // The delegated move: the mirror files every email document with C; a document narrowed by hand keeps its own Restricted.
        World.StandardDocuments();
        World.Stamps
            .Add("sprk_matter", OldMatter, ("sprk_accesspermission", new OptionSetValue(Standard)))
            .Add("sprk_matter", NewMatter, ("sprk_accesspermission", new OptionSetValue(Standard)));
        World.NarrowedByHand(Attachment, OldMatter);

        var answer = await PutAsync(Eml, new { matterLookup = NewMatter });

        answer.Status.Should().Be(HttpStatusCode.OK, answer.Body);
        Held(World.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter, "the communication was re-filed");
        EveryEmailDocumentIsOn(NewMatter);
        World.StampedAccess("sprk_document", Attachment).Should().Be(Restricted, "its own narrowing is never loosened");
        World.OwnNarrowingRecorded(Attachment).Should().Be(Restricted);
        World.Stamps.AccessPermissionWrites.Should().NotContain(w => w.Table == "sprk_document" && w.Id == Attachment && w.Value != Restricted);
    }

    [Fact]
    public async Task Control_ARenameOfAnOrdinaryDocument_LeavesItsAccessPermission()
    {
        // No re-file, no refresh: a stored value that differs from its parent's is left as it is.
        OrdinaryDocumentBetween(Standard, Restricted);
        World.Stamps.Set("sprk_document", Standalone, "sprk_accesspermission", new OptionSetValue(Restricted));
        var writes = World.Stamps.AccessPermissionWrites.Count;

        var answer = await PutAsync(Standalone, new { name = "renamed.docx" });

        answer.Status.Should().Be(HttpStatusCode.OK, answer.Body);
        World.Stamps.AccessPermissionWrites.Should().HaveCount(writes, "a rename is no re-file");
    }

    [Fact]
    public async Task Q9_AStandaloneAttachment_KeepsItsOwnReFile()
    {
        World.StandardDocuments();
        World.Document(Standalone, EmailAttachmentSource, ("sprk_matter", MatterRef(OldMatter)));
        var version = World.Directory.Version("sprk_communication", CommunicationId);

        var answer = await PutAsync(Standalone, new { matterLookup = NewMatter });

        TookTheRoutesOwnPath(answer, Standalone, version);
    }

    [Fact]
    public async Task ALinkedOnlyDocument_KeepsItsOwnReFile()
    {
        World.StandardDocuments();
        World.Document(LinkedOnly, ("sprk_relatedcommunication", CommunicationRef), ("sprk_matter", MatterRef(OldMatter)));
        var version = World.Directory.Version("sprk_communication", CommunicationId);

        var answer = await PutAsync(LinkedOnly, new { matterLookup = NewMatter });

        TookTheRoutesOwnPath(answer, LinkedOnly, version);
    }

    [Fact]
    public async Task ADocumentOfAnInvoiceSubmission_KeepsItsOwnReFile()
    {
        World.StandardDocuments();
        World.Directory.Write("sprk_document", Eml, new Dictionary<string, object?> { ["sprk_restrictedbysubmission"] = true });
        var version = World.Directory.Version("sprk_communication", CommunicationId);

        var answer = await PutAsync(Attachment, new { matterLookup = NewMatter });

        TookTheRoutesOwnPath(answer, Attachment, version);
    }

    [Fact]
    public async Task ADocumentOfAChatCommunication_KeepsItsOwnReFile()
    {
        World.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)), ("sprk_communicationtype", new OptionSetValue((int)CommunicationType.TeamsMessage)));
        World.StandardDocuments();
        var version = World.Directory.Version("sprk_communication", CommunicationId);

        var answer = await PutAsync(Attachment, new { matterLookup = NewMatter });

        TookTheRoutesOwnPath(answer, Attachment, version);
    }

    [Fact]
    public async Task AReFileWithOtherChanges_OfAnEmailDocument_IsRefused400_AndNothingIsWritten()
    {
        World.StandardDocuments();
        var version = World.Directory.Version("sprk_communication", CommunicationId);

        var answer = await PutAsync(Eml, new { matterLookup = NewMatter, description = "x" });

        answer.Status.Should().Be(HttpStatusCode.BadRequest, answer.Body);
        NamesNoCommunication(answer);
        NothingWritten(version);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Identity links: IsEmailArchive and EmailLookup refused on every document
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    public static TheoryData<string, string> IdentityLinks() => new()
    {
        { "isEmailArchive", nameof(UpdateDocumentRequest.IsEmailArchive) },
        { "emailLookup", nameof(UpdateDocumentRequest.EmailLookup) },
        // Uac-r2 review (2026-12-15) A1: the archive's message key, BFF-owned, keys the capture-side link.
        { "emailMessageId", nameof(UpdateDocumentRequest.EmailMessageId) },
    };

    [Theory]
    [MemberData(nameof(IdentityLinks))]
    public async Task AnIdentityLink_IsRefusedOnAnyDocument_AndNothingIsWritten(string property, string field)
    {
        World.StandardDocuments();
        var version = World.Directory.Version("sprk_communication", CommunicationId);

        foreach (var document in new[] { HandLinked, Eml, Elsewhere })
        {
            object value = property switch
            {
                "isEmailArchive" => true,
                "emailMessageId" => "<a1-message-key@example.test>",
                _ => Guid.NewGuid(),
            };
            var answer = await PutAsync(document, new Dictionary<string, object> { [property] = value });

            answer.Status.Should().Be(HttpStatusCode.BadRequest, $"{document}: {answer.Body}");
            answer.ReasonCode.Should().Be(DocumentPutEmailRefile.IdentityLinkRefusedReasonCode);
            answer.Body.Should().Contain(field);
        }

        _fixture.DocumentUpdates.Should().BeEmpty();
        _fixture.User.Patches.Should().BeEmpty();
        World.Directory.Version("sprk_communication", CommunicationId).Should().Be(version);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // ParentDocumentLookup: the gate's narrowed parent-document rule (uac-r2, 2026-12-15)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    private static readonly Guid OrdinaryParent = Guid.Parse("15615615-0000-4000-8000-000000000305");

    private void OrdinaryDocuments()
    {
        World.StandardDocuments();
        World.Document(Standalone, ("sprk_matter", MatterRef(OldMatter)));
        World.Document(OrdinaryParent, ("sprk_matter", MatterRef(OldMatter)));
    }

    private void ParentRefused(PutAnswer answer)
    {
        answer.Status.Should().Be(HttpStatusCode.BadRequest, answer.Body);
        answer.ReasonCode.Should().Be(DocumentPutEmailRefile.IdentityLinkRefusedReasonCode);
        answer.Body.Should().Contain(nameof(UpdateDocumentRequest.ParentDocumentLookup));
        NamesNoCommunication(answer);
        _fixture.DocumentUpdates.Should().BeEmpty("nothing is written");
        _fixture.User.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ParentRule_AnOrdinaryDocumentToAnOrdinaryParent_KeepsTheRoutesOwnPath()
    {
        OrdinaryDocuments();

        var answer = await PutAsync(Standalone, new { parentDocumentLookup = OrdinaryParent });

        answer.Status.Should().Be(HttpStatusCode.OK, answer.Body);
        _fixture.DocumentUpdates.Should().Equal(Standalone);
        Held(World.Row(Standalone), "sprk_parentdocument").Should().Be(OrdinaryParent);
    }

    [Fact]
    public async Task ParentRule_AnOrdinaryDocumentToAnEmailArchive_Is400()
    {
        OrdinaryDocuments();

        ParentRefused(await PutAsync(Standalone, new { parentDocumentLookup = Eml }));
        Held(World.Row(Standalone), "sprk_parentdocument").Should().BeNull();
    }

    [Fact]
    public async Task ParentRule_AnOrdinaryDocumentToAnArchiveChild_Is400()
    {
        OrdinaryDocuments();

        ParentRefused(await PutAsync(Standalone, new { parentDocumentLookup = SavedAttachment }));
    }

    [Theory]
    [InlineData("eml")]
    [InlineData("attachment")]
    [InlineData("saved-attachment-away-from-its-archive")]
    public async Task ParentRule_AnEmailDocumentToAnyParent_Is400(string which)
    {
        OrdinaryDocuments();
        var document = which switch { "eml" => Eml, "attachment" => Attachment, _ => SavedAttachment };

        ParentRefused(await PutAsync(document, new { parentDocumentLookup = OrdinaryParent }));
        if (document == SavedAttachment)
            Held(World.Row(SavedAttachment), "sprk_parentdocument").Should().Be(Eml, "it stays under its archive");
    }

    [Theory]
    [InlineData("document")]
    [InlineData("new-parent")]
    public async Task ParentRule_AClassifierFault_OnTheDocumentOrTheNewParent_Is400_NeverTheRoutesOwnPath(string where)
    {
        OrdinaryDocuments();
        var faulting = where == "document" ? Standalone : OrdinaryParent;
        World.AppOnly
            .Setup(e => e.RetrieveAsync("sprk_document", faulting, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Test: Dataverse faulted."));

        ParentRefused(await PutAsync(Standalone, new { parentDocumentLookup = OrdinaryParent }));
        _fixture.RouteReparents.Should().BeEmpty("the route's own re-file never ran");
    }

    [Theory]
    [InlineData("ordinary-to-archive")]
    [InlineData("email-document-to-ordinary")]
    public async Task ParentRule_ATargetTheCallerCannotFileUnder_AnswersAsTheRoutesOwnRefusal_NotThe400(string which)
    {
        // Uac-r2 condition 4: the route's own question about the target answers first, byte for byte as an ordinary document's
        // re-file under a target it cannot file under; the 400 would tell the caller what the target is.
        OrdinaryDocuments();
        var ordinary = await PutAsync(Standalone, new { parentDocumentLookup = OrdinaryParent }, NoAppendTo);
        var (document, parent) = which == "ordinary-to-archive" ? (Standalone, Eml) : (Attachment, OrdinaryParent);

        var refused = await PutAsync(document, new { parentDocumentLookup = parent }, NoAppendTo);

        ordinary.Status.Should().Be(HttpStatusCode.Forbidden, ordinary.Body);
        refused.ShouldBeIdenticalTo(ordinary);
        _fixture.DocumentUpdates.Should().BeEmpty();
    }

    [Theory]
    [InlineData("the-archive-itself")]
    [InlineData("the-archive-and-a-matter")]
    public async Task ParentRule_ARefusedParentChange_NamingATargetTheCallerCannotSee_IsTheOrdinaryInvisibleTarget403_ByteForByte(string which)
    {
        // Uac-r2 (156b extra test): a body that carries a refused field (sprk_parentdocument to an email archive) AND names a target
        // the caller cannot see answers exactly as an ordinary document's re-file under a target it cannot see: the 403, never the
        // 400 that would tell the caller what the target is.
        const string CannotSee = "WriteAccess";
        OrdinaryDocuments();
        var ordinary = await PutAsync(Standalone, new { parentDocumentLookup = OrdinaryParent }, CannotSee);
        object body = which == "the-archive-itself"
            ? new { parentDocumentLookup = Eml }
            : new { parentDocumentLookup = Eml, matterLookup = NewMatter };

        var refused = await PutAsync(Standalone, body, CannotSee);

        ordinary.Status.Should().Be(HttpStatusCode.Forbidden, ordinary.Body);
        refused.ShouldBeIdenticalTo(ordinary);
        NamesNoCommunication(refused);
        _fixture.DocumentUpdates.Should().BeEmpty();
        _fixture.User.Patches.Should().BeEmpty();
        Held(World.Row(Standalone), "sprk_parentdocument").Should().BeNull();
    }

    [Fact]
    public async Task A3_AParentTheCallerCannotFileUnder_Is403ByteForByte_AndTheGateIsNeverAsked()
    {
        // Uac-r2 review A3 (2026-12-15): the caller's AppendTo on the new parent answers BEFORE the gate, so the gate's app-only
        // reads (which differ for a hidden email archive, a hidden ordinary document and a missing row) never happen.
        OrdinaryDocuments();
        var missing = Guid.Parse("15615615-0000-4000-8000-000000000306");
        var answers = new List<PutAnswer>();
        foreach (var parent in new[] { Eml, OrdinaryParent, missing })
        {
            World.AppOnly.Invocations.Clear();

            answers.Add(await PutAsync(Standalone, new { parentDocumentLookup = parent }, NoAppendTo));

            World.AppOnly.Invocations
                .Where(i => i.Method.Name == nameof(IGenericEntityService.RetrieveAsync)
                            && i.Arguments.OfType<Guid>().Any(id => id == Standalone || id == parent))
                .Should().BeEmpty($"the gate is never asked about the document or its new parent ({parent})");
        }

        answers[0].Status.Should().Be(HttpStatusCode.Forbidden, answers[0].Body);
        answers[1].ShouldBeIdenticalTo(answers[0]);
        answers[2].ShouldBeIdenticalTo(answers[0]);
        NamesNoCommunication(answers[0]);
        _fixture.DocumentUpdates.Should().BeEmpty();
        _fixture.User.Patches.Should().BeEmpty();
    }
}

/// <summary>One answer of the route: status, body text and every header (response and content).</summary>
internal sealed record PutAnswer(HttpStatusCode Status, string Body, IReadOnlyDictionary<string, string> Headers)
{
    public string? ReasonCode =>
        Body.Length > 0 && JsonDocument.Parse(Body).RootElement is { ValueKind: JsonValueKind.Object } root
        && root.TryGetProperty("reasonCode", out var code) ? code.GetString() : null;

    public static async Task<PutAnswer> ReadAsync(HttpResponseMessage response)
    {
        var headers = response.Headers.Concat(response.Content.Headers)
            .ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
        return new PutAnswer(response.StatusCode, await response.Content.ReadAsStringAsync(), headers);
    }

    /// <summary>Runs <paramref name="result"/> as the host would, on a request with the fixed trace id.</summary>
    public static async Task<PutAnswer> ExecuteAsync(IResult result)
    {
        var context = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider(),
            TraceIdentifier = EmailDocumentRefileDelegationPutFixture.FixedTraceId,
        };
        await using var body = new MemoryStream();
        context.Response.Body = body;
        await result.ExecuteAsync(context);
        var headers = context.Response.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase);
        return new PutAnswer((HttpStatusCode)context.Response.StatusCode, Encoding.UTF8.GetString(body.ToArray()), headers);
    }

    /// <summary>Same status, the same body bytes and the same headers.</summary>
    public void ShouldBeIdenticalTo(PutAnswer other)
    {
        Status.Should().Be(other.Status, Body);
        Encoding.UTF8.GetBytes(Body).Should().Equal(Encoding.UTF8.GetBytes(other.Body), $"\n{Body}\nvs\n{other.Body}");
        Headers.Should().BeEquivalentTo(other.Headers);
    }
}

/// <summary>
/// The document-route host (<see cref="DocumentDestroyAuthorizationTestFixture"/>, as <c>DocumentPutRefileStepsTests</c>) over
/// <see cref="EmailFilingMirrorWorld"/>: the world's resolver (recorded), restamper, reconciler, mirror and app-only reader; the
/// caller's scripted Dataverse; the caller's rights per record; a document service whose writes land on the world. Every request
/// carries one fixed trace id, so two answers can be compared byte for byte.
/// </summary>
public sealed class EmailDocumentRefileDelegationPutFixture : DocumentDestroyAuthorizationTestFixture
{
    internal const string FixedTraceId = "trace-156b";

    internal EmailFilingMirrorWorld World { get; private set; } = new();

    internal SecureChildOwnershipAiToolTests.ScriptedUserClient User { get; private set; } = new(Directory.CallerUserId);

    internal RecordRightsProbe Probe { get; } = new();

    /// <summary>Every ReparentAsync made through the route's resolver (table, id).</summary>
    internal ConcurrentQueue<(string Table, Guid Id)> RouteReparents { get; } = new();

    /// <summary>Document ids the document service does not find.</summary>
    internal ConcurrentDictionary<Guid, bool> MissingDocuments { get; } = new();

    /// <summary>Every document the route wrote through the document service.</summary>
    internal ConcurrentQueue<Guid> DocumentUpdates { get; } = new();

    /// <summary>Document ids whose write through the document service faults (Dataverse down).</summary>
    internal ConcurrentDictionary<Guid, bool> FailingUpdates { get; } = new();

    internal void Fresh()
    {
        Reset();
        World = new EmailFilingMirrorWorld();
        // The filing route's private-message guard reads C app-only, as the route's own tests answer it.
        World.AppOnly.AnsweringTheGuardFrom(query => World.Directory.Answer(query));
        User = new SecureChildOwnershipAiToolTests.ScriptedUserClient(Directory.CallerUserId);
        User.OnPatch = World.Directory.ApplyPatch;
        Probe.Rights.Clear();
        Probe.Asked.Clear();
        Probe.FaultOn = null;
        RouteReparents.Clear();
        MissingDocuments.Clear();
        DocumentUpdates.Clear();
        FailingUpdates.Clear();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IRecordOwnershipResolver>();
            services.AddScoped(_ => RouteRecordingResolver.Over(World.Resolver, RouteReparents));
            services.RemoveAll<CoreAncestorRestamper>();
            services.AddScoped(_ => World.Restamper);
            services.RemoveAll<SecureChildReconciler>();
            services.AddScoped(_ => World.Children);
            services.RemoveAll<EmailDocumentFilingMirror>();
            services.AddScoped(_ => World.NewMirror());
            services.RemoveAll<EmailDocumentWriteGate>();
            services.AddScoped(_ => new EmailDocumentWriteGate(World.AppOnly.Object, NullLogger<EmailDocumentWriteGate>.Instance));
            services.RemoveAll<IGenericEntityService>();
            services.AddScoped(_ => World.AppOnly.Object);
            services.RemoveAll<IDataverseUserClient>();
            services.AddScoped<IDataverseUserClient>(_ => User);
            services.RemoveAll<CallerRecordAccessProbe>();
            services.AddSingleton<CallerRecordAccessProbe>(Probe);
            services.RemoveAll<SignalEvaluationTrigger>();

            var documents = new Mock<IDocumentDataverseService>();
            documents
                .Setup(d => d.GetDocumentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns((string id, CancellationToken _) => Task.FromResult(
                    MissingDocuments.ContainsKey(Guid.Parse(id)) ? null : new DocumentEntity { Id = id, Name = "Test Document" }));
            documents
                .Setup(d => d.UpdateDocumentAsync(It.IsAny<string>(), It.IsAny<UpdateDocumentRequest>(), It.IsAny<CancellationToken>()))
                .Returns((string id, UpdateDocumentRequest request, CancellationToken _) =>
                {
                    var documentId = Guid.Parse(id);
                    if (FailingUpdates.ContainsKey(documentId))
                        throw new InvalidOperationException("Test: the document write faulted.");
                    DocumentUpdates.Enqueue(documentId);
                    var fields = DocumentPutEmailRefile.LinkChangesOf(request).ToDictionary(c => c.Key, c => (object?)c.Value);
                    if (request.Name is { } name)
                        fields["sprk_documentname"] = name;
                    if (fields.Count > 0)
                    {
                        World.Directory.Write("sprk_document", documentId, fields);
                        // The same row as the restamper reads it (its Access Permission refresh reads the filing it holds now).
                        foreach (var (column, value) in fields)
                            World.Stamps.Set("sprk_document", documentId, column, value);
                    }

                    return Task.CompletedTask;
                });
            services.RemoveAll<IDocumentDataverseService>();
            services.AddSingleton(documents.Object);

            services.AddTransient<IStartupFilter, FixedTraceIdFilter>();
        });
    }

    private sealed class FixedTraceIdFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, inner) =>
            {
                context.TraceIdentifier = FixedTraceId;
                await inner();
            });
            next(app);
        };
    }

    /// <summary>The caller's rights per record (every right unless stated), each question recorded.</summary>
    internal sealed class RecordRightsProbe()
        : CallerRecordAccessProbe(new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
    {
        private const AccessRights Every =
            AccessRights.Read | AccessRights.Write | AccessRights.Append | AccessRights.AppendTo | AccessRights.Delete | AccessRights.Share;

        public ConcurrentDictionary<Guid, AccessRights> Rights { get; } = new();

        public ConcurrentQueue<(string Set, Guid Id)> Asked { get; } = new();

        public Guid? FaultOn { get; set; }

        public override Task<AccessRights> GetCallerRightsAsync(
            string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default)
        {
            Asked.Enqueue((entitySet, recordId));
            if (FaultOn == recordId)
                throw new InvalidOperationException("Test: the rights question faulted.");
            return Task.FromResult(Rights.TryGetValue(recordId, out var rights) ? rights : Every);
        }
    }
}

/// <summary>The route's resolver: the world's, with every ReparentAsync recorded (table, id).</summary>
public class RouteRecordingResolver : DispatchProxy
{
    private IRecordOwnershipResolver _inner = null!;
    private ConcurrentQueue<(string Table, Guid Id)> _reparents = null!;

    internal static IRecordOwnershipResolver Over(IRecordOwnershipResolver inner, ConcurrentQueue<(string Table, Guid Id)> reparents)
    {
        var proxy = Create<IRecordOwnershipResolver, RouteRecordingResolver>();
        var self = (RouteRecordingResolver)(object)proxy;
        self._inner = inner;
        self._reparents = reparents;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod!.Name == nameof(IRecordOwnershipResolver.ReparentAsync) && args?.FirstOrDefault() is RecordReparent request)
            _reparents.Enqueue((request.EntityLogicalName, request.RecordId));

        try
        {
            return targetMethod.Invoke(_inner, args);
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            throw;
        }
    }
}
