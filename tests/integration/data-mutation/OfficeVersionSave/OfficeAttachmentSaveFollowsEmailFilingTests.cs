// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/OfficeVersionSave/**`
//   - Justification: spaarkeai-word-add-in-r1 task 155g (owner 2026-12-09, "Yes, follow email") — an Outlook attachment saved on
//     its own follows its parent email's communication C exactly as the email's .eml does (task 155b-2): created as an Email
//     Attachment (sprk_sourcetype in the CREATE), filed like a Resolved C (M5, C2, F2 and the refusal mapping reused), and on the
//     pick (D3) otherwise. Closed test set: projects/spaarkeai-word-add-in-r1/notes/155-briefs/brief155g-standalone-attachment.md
//     "Tests", plus the coordinator's scope change (classification at create).

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

/// <summary>
/// Task 155g: an attachment saved on its own (the pane's "save the attachments without the email", task 143) over the shared host
/// (<see cref="EmailFilingSaveHost"/>: the REAL route, <c>OfficeService</c>, create-time helper, container resolver and
/// persistence). The request carries its parent email, as the pane sends it, so the parent is captured from the request (no Graph
/// read) and reconciles to the host's C on demand.
/// </summary>
[Trait("status", "task-155g-word-add-in-r1")]
public sealed class OfficeAttachmentSaveFollowsEmailFilingTests
    : SharedHostTest<OfficeVersionSaveEmailFilingHost>, IClassFixture<OfficeVersionSaveEmailFilingHost>
{
    public OfficeAttachmentSaveFollowsEmailFilingTests(OfficeVersionSaveEmailFilingHost fixture)
        : base(fixture)
    {
    }

    private const int EmailAttachment = 659490004;

    // ── 1. Resolved C, the caller holds Read and Append To on every record ───────────────────────────────────────────

    [Fact]
    public async Task ResolvedToX_PickY_TheAttachmentCarriesX_DirectAndRelated_XsOwner_ItsSourceTypeInTheCreate_AndEmailFiledToNamesX()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);

        var response = await SaveAttachmentAsync(host);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var created = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.Association!.Field.LogicalName.Should().Be("sprk_project", "X's primary goes to its direct column");
        created.Association.RecordId.Should().Be(EmailFilingSaveHost.X, "C's filing, never the pick");
        created.RelatedFiling.Should().ContainSingle().Which.Should().Be(
            new DocumentAssociationBind(EmailDocumentFilingMap.RelatedFieldFor("sprk_event")!, EmailFilingSaveHost.XEvent));
        created.RelatedCommunicationId.Should().Be(host.CommunicationId);
        created.OwningTeamId.Should().Be(EmailFilingSaveHost.XTeam, "the plan's owner, not the pick's");
        created.ContainerId.Should().Be(EmailFilingSaveHost.XContainer, "the container of X");
        created.AccessPermission.Should().Be(EmailFilingSaveHost.Standard, "the plan's Access Permission");
        created.SourceType.Should().Be(EmailAttachment, "an Email Attachment in the CREATE itself (scope change, uac-r2)");
        created.IsEmailArchive.Should().BeNull("a standalone attachment is no archive");
        host.World.DocumentUpdates.Should().NotContain(u => u.Update.SourceType != null || u.Update.IsEmailArchive != null,
            "one writer: the follow-up update carries no classification");
        host.CommunicationWrites.Should().BeEmpty("C is never moved");

        var filedTo = (await host.BodyAsync(response))["emailFiledTo"];
        filedTo.Should().NotBeNull("X is not the pick");
        filedTo!["id"]!.GetValue<Guid>().Should().Be(EmailFilingSaveHost.X);
        filedTo["name"]!.GetValue<string>().Should().Be(EmailFilingSaveHost.XName);

        Decision(host).Should().NotBeNull("the decision is carried to the worker, as an email save's is");
    }

    // ── 2. Resolved C, the caller lacks Append To on one record ───────────────────────────────────────────────────────

    [Fact]
    public async Task TheCallerLacksAppendToOnOneRecordOfX_IsRefused_WithTheFilters403_NothingWritten()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        host.World.EmailFiling.SetCallerRights(EmailFilingSaveHost.XEvent, DataverseAccessRightsMapper.FromAccessRightsString("ReadAccess"));

        var refused = await SaveAttachmentAsync(host);

        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var body = JsonNode.Parse(await refused.Content.ReadAsStringAsync())!;
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_009");
        body["reasonCode"]!.GetValue<string>().Should().Be("insufficient_rights");
        body["entityType"]!.GetValue<string>().Should().Be("matter", "the PICK's type, never X's");
        host.ShouldHaveWrittenNothing();
    }

    // ── 3. Resolved C, a secure owner with a container that is not ResolvedSecure (C2) ────────────────────────────────

    [Fact]
    public async Task C2_ResolvedToAMatterThatIsNotSecure_TheOwnerIsSecure_IsRefusedOffice014NotRetryable_NothingWritten()
    {
        var matter = Guid.Parse("155a0000-0000-4000-8000-0000000000a6");
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Resolved, primary: new EntityReference("sprk_matter", matter));
        host.World.RecordNames[("sprk_matter", matter)] = "Matter M (155g)";
        host.DocumentOwnership.AnswerFor = _ =>
            RecordOwnerResolution.Owned(Guid.Parse("155a0000-0000-4000-8000-0000000000f5")) with { IsSecureOwner = true };

        var refused = await SaveAttachmentAsync(host);

        var body = await host.RefusalAsync(refused);
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_014");
        body["retryable"]!.GetValue<bool>().Should().BeFalse();
        body.ToJsonString().Should().NotContain(matter.ToString()).And.NotContain("Matter M");
        host.ShouldHaveWrittenNothing();
    }

    // ── 4. C not Resolved (Suggested): D3 ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task D3_AnExistingCSuggestedToZ_TheAttachmentStaysOnThePick_WithItsSourceType()
    {
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Suggested, primary: new EntityReference("sprk_matter", Guid.NewGuid()));

        var response = await SaveAttachmentAsync(host);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var created = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.Association!.RecordId.Should().Be(EmailFilingSaveHost.Y, "owner D3: the user's pick is kept");
        created.RelatedFiling.Should().BeNull();
        created.RelatedCommunicationId.Should().Be(host.CommunicationId);
        created.AccessPermission.Should().Be(EmailFilingSaveHost.Standard, "the Access Permission over the pick and C (M6)");
        created.SourceType.Should().Be(EmailAttachment);
        (await host.BodyAsync(response))["emailFiledTo"].Should().BeNull();
    }

    // ── 5. A new capture (not reconciled): stays on the pick ──────────────────────────────────────────────────────────

    [Fact]
    public async Task ANewCapture_TheAttachmentStaysOnThePick_WithThePicksOwnerAndContainer_AndItsSourceType()
    {
        using var host = new EmailFilingSaveHost(Fixture);

        var response = await SaveAttachmentAsync(host);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        host.CommunicationId.Should().NotBeEmpty("the parent's capture created C");
        var created = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.Association!.RecordId.Should().Be(EmailFilingSaveHost.Y, "the pick");
        created.RelatedFiling.Should().BeNull();
        created.RelatedCommunicationId.Should().Be(host.CommunicationId);
        created.OwningTeamId.Should().Be(RecordOwnershipResolverDouble.DefaultTeamId, "the pick's owner");
        created.ContainerId.Should().Be(EmailFilingSaveHost.DefaultContainer, "the pick's container");
        created.SourceType.Should().Be(EmailAttachment);
        (await host.BodyAsync(response))["emailFiledTo"].Should().BeNull();
    }

    // ── 6. No communication (the Restricted path) ─────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task NoCommunication_TheAttachmentIsCreatedRestricted_WithItsSourceType_AndNoFilingDecision()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        // The request carries an email that is NOT the attachment's parent: nothing is captured, and no communication is found.
        var request = AttachmentSave() with
        {
            Email = EmailFilingSaveHost.EmailSave(EmailFilingSaveHost.Y).Email! with
            {
                InternetMessageId = "<another-email-155g@mail.example.com>",
            },
        };

        var response = await host.SendAsync(Post(request));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var created = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.RelatedCommunicationId.Should().BeNull();
        created.AccessPermission.Should().Be(EmailFilingSaveHost.Restricted);
        created.Association!.RecordId.Should().Be(EmailFilingSaveHost.Y);
        created.SourceType.Should().Be(EmailAttachment, "written for every Attachment save; the classifier also needs the C link");
        Decision(host).Should().BeNull("no communication, no filing decision");
    }

    // ── (c) An undecided filing for a Resolved C: the refusal mapping ─────────────────────────────────────────────────

    [Fact]
    public async Task AnUndecidedAccessPermissionForXsFiling_IsRefused_NotRetryableOffice014_NothingWritten()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        host.World.EmailFiling.FaultParentRead("sprk_project", EmailFilingSaveHost.X);

        var refused = await SaveAttachmentAsync(host);

        var body = await host.RefusalAsync(refused);
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_014");
        body["retryable"]!.GetValue<bool>().Should().BeFalse();
        body.ToJsonString().Should().NotContain(EmailFilingSaveHost.X.ToString());
        host.ShouldHaveWrittenNothing();
    }

    // ── 8. The worker's fallback create for an Attachment payload with a carried Filed decision ───────────────────────

    [Fact]
    public async Task TheWorkersFallbackCreate_ForAnAttachmentPayloadFiledLikeC_TakesXsFiling_SkipsThePick_AndWritesTheSourceTypeInTheCreate()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        var response = await SaveAttachmentAsync(host);
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var saved = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        var worker = new CarriedFilingWorker(id => host.World.EmailFiling.CommunicationRow(id));

        var queued = host.World.FinalizationPayloads.Should().ContainSingle().Subject;
        var node = JsonNode.Parse(queued.GetRawText())!.AsObject();
        node["TriggerAiProcessing"] = false;
        node.Remove("DocumentId"); // the worker creates the document itself
        (await worker.Worker.ProcessAsync(CarriedFilingWorker.Message(JsonSerializer.SerializeToElement(node)), CancellationToken.None))
            .IsSuccess.Should().BeTrue();

        var (document, _) = worker.Created.Should().ContainSingle("the worker creates the attachment's document itself").Subject;
        document.Association!.Field.LogicalName.Should().Be("sprk_project");
        document.Association.RecordId.Should().Be(EmailFilingSaveHost.X, "the carried filing; the pick is skipped");
        document.RelatedFiling.Should().ContainSingle().Which.RecordId.Should().Be(EmailFilingSaveHost.XEvent);
        document.RelatedCommunicationId.Should().Be(host.CommunicationId);
        document.OwningTeamId.Should().Be(EmailFilingSaveHost.XTeam);
        document.AccessInheritanceRecord.Should().Be(saved.AccessInheritanceRecord);
        document.SourceType.Should().Be(EmailAttachment, "in the worker's create, as in the save's");
        document.IsEmailArchive.Should().BeNull();
        worker.CommunicationReads.Should().ContainSingle("the after-create look at C ran").Which.Should().Be(host.CommunicationId);
    }

    // ── (b) The created attachment follows a later re-file of C (the 158 mirror) ──────────────────────────────────────

    [Fact]
    public async Task TheCreatedAttachment_FollowsALaterReFileOfC_ThroughTheMirrorsListingAndTheClassifier()
    {
        // The save's own create request, staged as CreateDocumentAsync stages its classification, is seeded into the mirror's
        // world as a document linked to that world's C on its prior record; C is then re-filed by a person.
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        (await SaveAttachmentAsync(host)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        var created = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        var staged = new Entity("sprk_document");
        DataverseServiceClientImpl.StageDocumentEmailClassification(staged, created);

        var standalone = Guid.Parse("155a0000-0000-4000-8000-0000000000d1");
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        world.Document(standalone, staged.Attributes.Select(a => (a.Key, a.Value))
            .Append(("sprk_relatedcommunication", (object)new EntityReference("sprk_communication", EmailFilingMirrorWorld.CommunicationId)))
            .Append(("sprk_matter", EmailFilingMirrorWorld.MatterRef(EmailFilingMirrorWorld.OldMatter)))
            .ToArray());

        var answer = await world.RefileAsync(EmailFilingMirrorWorld.MoveTo(
            EmailFilingMirrorWorld.NewMatter, world.Caller(AccessRights.Read | AccessRights.AppendTo)));

        answer.IsRefused.Should().BeFalse();
        answer.EmailDocumentsHandLinked.Should().BeEmpty("the source type written at create makes it an email document of C");
        EmailFilingMirrorWorld.Held(world.Row(standalone), "sprk_matter").Should().Be(EmailFilingMirrorWorld.NewMatter, "it follows C");
    }

    // ── 9. The classifier ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheClassifier_ADocumentShapedLikeTheNewAttachment_IsAnEmailAttachment()
    {
        var communication = Guid.NewGuid();
        var document = new Entity("sprk_document", Guid.NewGuid())
        {
            ["sprk_relatedcommunication"] = new EntityReference("sprk_communication", communication),
            ["sprk_sourcetype"] = new OptionSetValue(EmailAttachment),
        };

        EmailDocumentClassifier.Classify([document], communication)[document.Id].Should().Be(EmailDocumentClass.EmailAttachment);
    }

    // ── Helpers ────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>One ticked attachment as the pane sends it: its bytes, its parent's RFC id, and the open email (the parent).</summary>
    internal static SaveRequest AttachmentSave() => new()
    {
        ContentType = SaveContentType.Attachment,
        TargetEntity = new SaveEntityReference { EntityType = "matter", EntityId = EmailFilingSaveHost.Y },
        Attachment = new AttachmentMetadata
        {
            AttachmentId = $"att-{Guid.NewGuid():N}",
            FileName = "Settlement terms.pdf",
            ContentBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes($"%PDF-1.7 {Guid.NewGuid()}")),
            ParentEmailId = EmailFilingSaveHost.RfcId,
        },
        Email = EmailFilingSaveHost.EmailSave(EmailFilingSaveHost.Y).Email,
    };

    private static HttpRequestMessage Post(SaveRequest request) =>
        new(HttpMethod.Post, "/api/office/save") { Content = JsonContent.Create(request) };

    private static Task<HttpResponseMessage> SaveAttachmentAsync(EmailFilingSaveHost host) => host.SendAsync(Post(AttachmentSave()));

    /// <summary>The filing decision the save queued for the worker, or null when none was carried.</summary>
    private static JsonElement? Decision(EmailFilingSaveHost host)
    {
        var payload = host.World.FinalizationPayloads.Should().ContainSingle().Subject;
        foreach (var property in payload.EnumerateObject())
        {
            if (string.Equals(property.Name, "EmailFilingDecision", StringComparison.OrdinalIgnoreCase))
                return property.Value.ValueKind == JsonValueKind.Null ? null : property.Value;
        }

        return null;
    }
}
