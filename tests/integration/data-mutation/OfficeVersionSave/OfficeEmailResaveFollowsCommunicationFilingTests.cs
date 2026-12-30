// spaarkeai-word-add-in-r1 task 155h (#3879, PR #3987; a review finding on the PR): a key-matched email re-save (task 138) that
// adds attachments under an .eml filed like its Resolved communication C (task 155b-2) runs the first save's 155 decision over the
// .eml row's own C, so placement and the container follow C's filing, not the pick. Closed test set:
// projects/spaarkeai-word-add-in-r1/notes/155-briefs/brief155h-resave-follows-filing.md "Tests", plus the edge cases it names.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Office;

/// <summary>
/// Task 155h over the shared host (<see cref="EmailFilingSaveHost"/>: the REAL route, filters, <c>OfficeService</c>, planner,
/// create-time helper, container resolver and persistence): a first email save (A ticked), then a key-matched re-save of the same
/// email to the same pick ticking A and B. B is added under the <c>.eml</c> only where the add is placed and stored like the
/// <c>.eml</c>; the add's message is run by the REAL worker (<see cref="CarriedFilingWorker"/>).
/// </summary>
[Trait("status", "task-155h-word-add-in-r1")]
public sealed class OfficeEmailResaveFollowsCommunicationFilingTests
    : SharedHostTest<OfficeVersionSaveEmailFilingHost>, IClassFixture<OfficeVersionSaveEmailFilingHost>
{
    public OfficeEmailResaveFollowsCommunicationFilingTests(OfficeVersionSaveEmailFilingHost fixture)
        : base(fixture)
    {
    }

    private const string A = "Settlement terms.pdf";
    private const string B = "Exhibit A.pdf";
    private static readonly SaveEntityReference MatterY = new() { EntityType = "matter", EntityId = EmailFilingSaveHost.Y };

    // ── 1. The bug: C Resolved to X, first save with pick Y, key-matched re-save with pick Y adds B ──────────────────────

    [Fact]
    public async Task ResolvedToX_ReSaveWithPickY_AddsUnderTheEml_TheChildCarriesXsFiling_AndEmailFiledToNamesX()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        var (emlId, eml) = await FirstSaveAsync(host);
        eml.Association!.RecordId.Should().Be(EmailFilingSaveHost.X, "precondition: the .eml is filed like C, not to the pick");

        var response = await host.SendAsync(ReSave());

        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, text);
        var body = JsonNode.Parse(text)!;
        body["duplicate"]!.GetValue<bool>().Should().BeFalse("B was not saved: this is an add, never the plain duplicate");
        body["attachmentsAdded"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal(B);
        var filedTo = body["emailFiledTo"];
        filedTo.Should().NotBeNull("the add names the record the email is filed to, as the first save does");
        filedTo!["id"]!.GetValue<Guid>().Should().Be(EmailFilingSaveHost.X);
        filedTo["name"]!.GetValue<string>().Should().Be(EmailFilingSaveHost.XName);

        var payload = AddPayload(host);
        Property(payload, "OwningTeamId").GetGuid().Should().Be(EmailFilingSaveHost.XTeam, "the .eml's owner (155e F3)");
        var child = await RunWorkerAsync(host, payload);
        child.Association!.Field.LogicalName.Should().Be("sprk_project");
        child.Association.RecordId.Should().Be(EmailFilingSaveHost.X, "the .eml's filing (X), never the pick");
        child.RelatedFiling.Should().ContainSingle().Which.Should().Be(
            new DocumentAssociationBind(EmailDocumentFilingMap.RelatedFieldFor("sprk_event")!, EmailFilingSaveHost.XEvent));
        child.OwningTeamId.Should().Be(EmailFilingSaveHost.XTeam);
        child.AccessInheritanceRecord.Should().NotBeNullOrEmpty().And.Be(eml.AccessInheritanceRecord);
        child.ParentDocumentLookup.Should().Be(emlId);
        host.CommunicationWrites.Should().BeEmpty("C is never moved");
    }

    // ── 2. No rights: the caller lacks Append To on X ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ResolvedToX_TheCallerLacksAppendToOnX_TheReSaveIsRefusedWithTheFilters403_NothingQueued()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        await FirstSaveAsync(host);
        host.World.EmailFiling.SetCallerRights(EmailFilingSaveHost.X, DataverseAccessRightsMapper.FromAccessRightsString("ReadAccess"));

        var refused = await host.SendAsync(ReSave());

        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden, await refused.Content.ReadAsStringAsync());
        var body = JsonNode.Parse(await refused.Content.ReadAsStringAsync())!;
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_009");
        body["reasonCode"]!.GetValue<string>().Should().Be("insufficient_rights", "M5, the same refusal a first save gets");
        body["entityType"]!.GetValue<string>().Should().Be("matter", "the PICK's type, never X's");
        // uac-r2 K3: the refusal reveals nothing of X: not its id anywhere, and no record the email is filed to.
        body.ToJsonString().Should().NotContain(EmailFilingSaveHost.X.ToString());
        body["emailFiledTo"].Should().BeNull("a refusal names no record the email is filed to");
        ShouldHaveQueuedNothingMore(host);
    }

    // ── 3. C re-filed: the .eml's filing is no longer C's ────────────────────────────────────────────────────────────

    [Fact]
    public async Task CReFiledSinceTheFirstSave_TheEmlIsNotFiledExactlyAsC_TheDuplicateAnswer_NothingQueued()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        await FirstSaveAsync(host);
        // C now holds X alone (the event was taken off it); the mirror has not caught up, so the .eml still holds X and the event.
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Resolved, primary: new EntityReference("sprk_project", EmailFilingSaveHost.X));

        var response = await host.SendAsync(ReSave());

        await ShouldBeTheDuplicateAsync(response);
        ShouldHaveQueuedNothingMore(host);
    }

    // ── 3b (uac-r2 K3). The reverse of 3: the .eml lost a link C's decision still names ──────────────────────────────

    [Fact]
    public async Task TheEmlsEventColumnIsEmptyWhereCsDecisionNamesTheEvent_TheDuplicateAnswer_NothingQueued()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        var (emlId, _) = await FirstSaveAsync(host);
        var eventColumn = EmailDocumentFilingMap.RelatedFieldFor("sprk_event")!.LogicalName;
        host.World.Documents[emlId].OtherFilingLinks.Remove(eventColumn).Should().BeTrue("precondition: the .eml was filed to the event");

        var response = await host.SendAsync(ReSave());

        await ShouldBeTheDuplicateAsync(response);
        ShouldHaveQueuedNothingMore(host);
    }

    // ── 3c (uac-r2 K3). The .eml re-filed on its own to Z, which C does not name; C still Resolved to X ────────────────

    [Fact]
    public async Task TheEmlReFiledOnItsOwnToZ_CStillResolvedToX_TheDuplicateAnswer_NoJobNoChildNoWrite()
    {
        var z = Guid.Parse("155b8000-0000-4000-8000-0000000000a6");
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        var (emlId, _) = await FirstSaveAsync(host);
        var emlRow = host.World.Documents[emlId];
        emlRow.OtherFilingLinks.Clear();
        emlRow.MatterId = z;
        var documentUpdates = host.World.DocumentUpdates.Count;
        var genericUpdates = host.World.GenericUpdates.Count;

        var response = await host.SendAsync(ReSave());

        await ShouldBeTheDuplicateAsync(response);
        ShouldHaveQueuedNothingMore(host);
        host.World.DocumentUpdates.Should().HaveCount(documentUpdates, "no document is written");
        host.World.GenericUpdates.Should().HaveCount(genericUpdates, "no row is written");
        host.CommunicationWrites.Should().BeEmpty("C is never moved");
        emlRow.MatterId.Should().Be(z, "the .eml's own filing is left as it is");
    }

    // ── 4. Container moved: the governing record's container is not the .eml's drive ────────────────────────────────

    [Fact]
    public async Task XsContainerMovedSinceTheFirstSave_TheDuplicateAnswer_NothingQueued()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        await FirstSaveAsync(host);
        host.World.SecureRecords[("sprk_project", EmailFilingSaveHost.X)] = "b!x-container-moved-155h";

        var response = await host.SendAsync(ReSave());

        await ShouldBeTheDuplicateAsync(response);
        ShouldHaveQueuedNothingMore(host);
    }

    // ── 5. C2: a secure plan owner with a governing container that is not a secure record's own ─────────────────────

    [Fact]
    public async Task C2_ResolvedToAMatterThatIsNotSecure_TheOwnerIsNowSecure_TheReSaveIsRefusedOffice014NotRetryable_NothingQueued()
    {
        var matter = Guid.Parse("155b8000-0000-4000-8000-0000000000a5");
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Resolved, primary: new EntityReference("sprk_matter", matter));
        host.World.RecordNames[("sprk_matter", matter)] = "Matter M (155h)";
        host.DocumentOwnership.AnswerFor = _ => RecordOwnerResolution.Owned(Guid.Parse("155b8000-0000-4000-8000-0000000000f4"));
        var (_, eml) = await FirstSaveAsync(host);
        eml.Association!.RecordId.Should().Be(matter, "precondition: the .eml is filed like C");
        host.DocumentOwnership.AnswerFor = _ =>
            RecordOwnerResolution.Owned(Guid.Parse("155b8000-0000-4000-8000-0000000000f5")) with { IsSecureOwner = true };

        var refused = await host.SendAsync(ReSave());

        var body = await host.RefusalAsync(refused);
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_014");
        body["retryable"]!.GetValue<bool>().Should().BeFalse();
        body.ToJsonString().Should().NotContain(matter.ToString()).And.NotContain("Matter M");
        ShouldHaveQueuedNothingMore(host);
    }

    // ── 6. D3 regression: C not Resolved, the .eml on the pick ───────────────────────────────────────────────────────

    [Fact]
    public async Task D3_CSuggested_TheEmlOnThePickY_TheReSaveAddsAsToday_WithNoEmailFiledTo()
    {
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Suggested, primary: new EntityReference("sprk_matter", Guid.NewGuid()));
        var (emlId, eml) = await FirstSaveAsync(host);
        eml.Association!.RecordId.Should().Be(EmailFilingSaveHost.Y, "precondition: owner D3 kept the pick");

        var response = await host.SendAsync(ReSave());

        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, text);
        var body = JsonNode.Parse(text)!;
        body["attachmentsAdded"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal(B);
        body["emailFiledTo"].Should().BeNull("the .eml is on the pick");
        var child = await RunWorkerAsync(host, AddPayload(host));
        child.Association!.RecordId.Should().Be(EmailFilingSaveHost.Y);
        child.ParentDocumentLookup.Should().Be(emlId);
    }

    // ── 7. No C on the .eml row: today's behaviour, never the request's Message-ID ──────────────────────────────────

    [Fact]
    public async Task TheEmlRowHasNoCommunication_TheReSaveAddsByThePick_EvenThoughTheRequestsMessageIdFindsAResolvedC()
    {
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Suggested, primary: new EntityReference("sprk_matter", Guid.NewGuid()));
        var (emlId, _) = await FirstSaveAsync(host);
        host.World.Documents[emlId].RelatedCommunicationId = null;
        // The capture of the re-save reconciles to C, now Resolved to X: had the add decided over it, the .eml on Y would not be
        // placed and nothing would be added.
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Resolved, primary: new EntityReference("sprk_project", EmailFilingSaveHost.X));

        var response = await host.SendAsync(ReSave());

        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, text);
        var body = JsonNode.Parse(text)!;
        body["attachmentsAdded"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal(B);
        body["emailFiledTo"].Should().BeNull();
        (await RunWorkerAsync(host, AddPayload(host))).Association!.RecordId.Should().Be(EmailFilingSaveHost.Y, "the pick, as today");
    }

    // ── 8 (uac-r2 K2). The request's Message-ID reconciles to C2, not the .eml row's own C ──────────────────────────────

    [Fact]
    public async Task TheRequestsMessageIdReconcilesToC2_TheAddsChildLinksToTheEmlRowsOwnC_NotC2()
    {
        var ownC = Guid.Parse("155b8000-0000-4000-8000-0000000000c7");
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        var (emlId, _) = await FirstSaveAsync(host);
        // The .eml row's own C, Resolved to X as the .eml is filed. The re-save's capture still reconciles the request's Message-ID to
        // the host's C (C2), a different communication.
        host.World.EmailFiling.SeedCommunication(
            ownC,
            AssociationStatusCodes.Resolved,
            primary: new EntityReference("sprk_project", EmailFilingSaveHost.X),
            alsoFiledTo: [new EntityReference("sprk_event", EmailFilingSaveHost.XEvent)]);
        host.World.Documents[emlId].RelatedCommunicationId = ownC;
        host.CommunicationId.Should().NotBe(ownC, "precondition: C2 is not the .eml row's C");

        var response = await host.SendAsync(ReSave());

        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, text);
        JsonNode.Parse(text)!["attachmentsAdded"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal(B);
        var child = await RunWorkerAsync(host, AddPayload(host));
        child.RelatedCommunicationId.Should().Be(ownC, "the C the add was decided over, never the request's C2");
        child.Association!.RecordId.Should().Be(EmailFilingSaveHost.X);
        child.ParentDocumentLookup.Should().Be(emlId);
    }

    // ── Edge: the .eml row's C cannot be read ───────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheReadOfTheEmlsCommunicationFaults_TheDuplicateAnswer_NothingQueued()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        var (emlId, _) = await FirstSaveAsync(host);
        host.World.FaultingRecordReads.Add(("sprk_document", emlId));

        var response = await host.SendAsync(ReSave());

        await ShouldBeTheDuplicateAsync(response);
        ShouldHaveQueuedNothingMore(host);
    }

    // ── Edge: C's filing cannot be decided (an undecided Access Permission) ─────────────────────────────────────────

    [Fact]
    public async Task XsFilingCannotBeDecided_TheReSaveIsRefusedOffice014NotRetryable_NothingQueued()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        await FirstSaveAsync(host);
        host.World.EmailFiling.FaultParentRead("sprk_project", EmailFilingSaveHost.X);

        var refused = await host.SendAsync(ReSave());

        var body = await host.RefusalAsync(refused);
        body["errorCode"]!.GetValue<string>().Should().Be("OFFICE_014");
        body["retryable"]!.GetValue<bool>().Should().BeFalse();
        body.ToJsonString().Should().NotContain(EmailFilingSaveHost.X.ToString());
        ShouldHaveQueuedNothingMore(host);
    }

    // ── Helpers ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The first save of the email to the pick Y (A ticked, B not), and the .eml it created; its child A is seeded.</summary>
    private static async Task<(Guid EmlId, CreateDocumentRequest Eml)> FirstSaveAsync(EmailFilingSaveHost host)
    {
        var response = await host.SendAsync(Save(new List<string> { A }, "first-save-155h"));
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var eml = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        var emlId = host.World.Documents.Values
            .Should().ContainSingle(d => d.FileName != null && d.FileName.EndsWith(".eml", StringComparison.OrdinalIgnoreCase)).Subject.Id;
        host.World.Documents[emlId].EmailMessageId = EmailFilingSaveHost.RfcId;
        host.World.SeedAttachmentChild(emlId, A);
        return (emlId, eml);
    }

    /// <summary>Task 138: the same email re-saved to the same pick (the same server key), ticking B as well.</summary>
    private static HttpRequestMessage ReSave() => Save(new List<string> { A, B }, "resave-155h");

    /// <summary>An email save to the pick Y with A and B attached and <paramref name="selection"/> ticked; the server keys it.</summary>
    private static HttpRequestMessage Save(List<string> selection, string headerKey)
    {
        var request = EmailFilingSaveHost.EmailSave(EmailFilingSaveHost.Y) with { TargetEntity = MatterY };
        request = request with
        {
            Email = request.Email! with
            {
                Attachments = new List<AttachmentReference> { Pdf(A), Pdf(B) },
                SelectedAttachmentFileNames = selection,
            },
        };
        var message = new HttpRequestMessage(HttpMethod.Post, "/api/office/save") { Content = JsonContent.Create(request) };
        message.Headers.Add("X-Idempotency-Key", headerKey);
        return message;
    }

    private static async Task ShouldBeTheDuplicateAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(text);
        var body = JsonNode.Parse(text)!;
        body["duplicate"]!.GetValue<bool>().Should().BeTrue("nothing is added: the answer is the duplicate one, as today");
        body["attachmentsAdded"].Should().BeNull();
    }

    /// <summary>Only the first save's job and message: the re-save queued no add.</summary>
    private static void ShouldHaveQueuedNothingMore(EmailFilingSaveHost host)
    {
        host.World.FinalizationPayloads.Should().ContainSingle("only the first save's message; no add was queued");
        host.World.Jobs.Should().ContainSingle("the re-save wrote no job row");
        host.World.DocumentCreates.Should().Be(1, "only the first save's .eml");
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
        var node = JsonNode.Parse(payload.GetRawText())!.AsObject();
        node["TriggerAiProcessing"] = false;
        // The worker's .eml converter double makes its own parts, so the add's content picks (hashes of the STORED parts) are
        // left out and the names select, as for a name that occurs once (task 145).
        node["EmailMetadata"]!.AsObject().Remove("SelectedAttachments");
        var worker = new CarriedFilingWorker(
            id => host.World.EmailFiling.CommunicationRow(id), CarriedFilingWorker.ContainersForThePickOf(payload));
        (await worker.Worker.ProcessAsync(CarriedFilingWorker.Message(JsonSerializer.SerializeToElement(node)), CancellationToken.None))
            .IsSuccess.Should().BeTrue();
        return worker.Created.Should().ContainSingle("the add creates the one attachment it names").Subject.Request;
    }

    private static AttachmentReference Pdf(string name) => new()
    {
        AttachmentId = $"att-{name}",
        FileName = name,
        ContentType = "application/pdf",
        Size = 20_000,
        ContentBase64 = Convert.ToBase64String(new byte[20_000]),
    };

    private static JsonElement Property(JsonElement element, string name) =>
        element.EnumerateObject().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Value;
}
