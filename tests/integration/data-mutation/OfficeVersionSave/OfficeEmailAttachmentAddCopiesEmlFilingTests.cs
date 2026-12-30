// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/OfficeVersionSave/**`
//   - Justification: spaarkeai-word-add-in-r1 task 155e (#3879), finding F3 (the approved alternative): an attachments add (tasks 138
//     and 141) copies the existing .eml row's filing onto the new children — its direct and related filing lookups, its owner team,
//     and its Access Permission with its record — carried to the worker in the job payload; an .eml with no filing adds as today.

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

/// <summary>
/// Task 155e (F3): an email's first save over the shared host (<see cref="EmailFilingSaveHost"/>: the REAL route, filters,
/// <c>OfficeService</c>, planner and persistence), then an attachments add under the <c>.eml</c> it created, then the add's message run
/// by the REAL worker (<see cref="CarriedFilingWorker"/>). Between the two saves the document owner answers a different team, so a
/// child that carries the <c>.eml</c>'s owner is told apart from one that was given a newly resolved owner.
/// </summary>
[Trait("status", "task-155e-word-add-in-r1")]
public sealed class OfficeEmailAttachmentAddCopiesEmlFilingTests
    : SharedHostTest<OfficeVersionSaveEmailFilingHost>, IClassFixture<OfficeVersionSaveEmailFilingHost>
{
    public OfficeEmailAttachmentAddCopiesEmlFilingTests(OfficeVersionSaveEmailFilingHost fixture)
        : base(fixture)
    {
    }

    private const string A = "Settlement terms.pdf";
    private const string B = "Exhibit A.pdf";
    private static readonly Guid YTeam = Guid.Parse("155e0300-0000-4000-8000-0000000000f1");
    private static readonly Guid LaterTeam = Guid.Parse("155e0300-0000-4000-8000-0000000000f9");

    private static readonly SaveEntityReference ProjectX = new() { EntityType = "project", EntityId = EmailFilingSaveHost.X };
    private static readonly SaveEntityReference MatterY = new() { EntityType = "matter", EntityId = EmailFilingSaveHost.Y };

    // ── A Filed first save, then an add ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task FiledFirstSave_ThenAnAddNamingTheEml_TheChildCarriesTheEmlsDirectAndRelatedLookups_Owner_AndAccess_UnderTheEml()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        var (emlId, eml) = await FirstSaveAsync(host, MatterY);
        eml.Association!.RecordId.Should().Be(EmailFilingSaveHost.X, "precondition: the .eml is filed like C");
        host.DocumentOwnership.AnswerFor = _ => RecordOwnerResolution.Owned(LaterTeam);

        var response = await host.SendAsync(NamedAdd(emlId, B, ProjectX, "add-155e-f3-filed"));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var payload = AddPayload(host);
        Property(payload, "OwningTeamId").GetGuid().Should().Be(EmailFilingSaveHost.XTeam, "the .eml's owner, never a new answer");

        var child = await RunWorkerAsync(host, payload);
        child.Association.Should().NotBeNull();
        child.Association!.Field.LogicalName.Should().Be("sprk_project", "the .eml's direct lookup");
        child.Association.RecordId.Should().Be(EmailFilingSaveHost.X);
        child.RelatedFiling.Should().ContainSingle().Which.Should().Be(
            new DocumentAssociationBind(EmailDocumentFilingMap.RelatedFieldFor("sprk_event")!, EmailFilingSaveHost.XEvent),
            "the .eml's related lookup");
        child.OwningTeamId.Should().Be(EmailFilingSaveHost.XTeam, "the .eml's owner team");
        child.AccessPermission.Should().Be(EmailFilingSaveHost.Standard, "the .eml's Access Permission");
        child.AccessInheritanceRecord.Should().NotBeNullOrEmpty().And.Be(eml.AccessInheritanceRecord, "with its record");
        child.RelatedCommunicationId.Should().Be(host.CommunicationId, "sprk_relatedcommunication as today");
        child.ParentDocumentLookup.Should().Be(emlId, "under the .eml");
    }

    [Fact]
    public async Task AnEmlWithAnAccessPermissionButNoRecord_TheAddCopiesItsLookupsAndOwner_ButNeitherAccessField()
    {
        using var host = EmailFilingSaveHost.ResolvedToX(Fixture);
        var (emlId, _) = await FirstSaveAsync(host, MatterY);
        host.World.Documents[emlId].AccessInheritanceRecord = null; // the value without its record (the stager rule)
        host.DocumentOwnership.AnswerFor = _ => RecordOwnerResolution.Owned(LaterTeam);

        var response = await host.SendAsync(NamedAdd(emlId, B, ProjectX, "add-155e-f3-no-record"));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var child = await RunWorkerAsync(host, AddPayload(host));
        child.Association!.RecordId.Should().Be(EmailFilingSaveHost.X);
        child.RelatedFiling.Should().ContainSingle("the .eml's lookups are still copied").Which.RecordId.Should().Be(EmailFilingSaveHost.XEvent);
        child.OwningTeamId.Should().Be(EmailFilingSaveHost.XTeam, "and its owner");
        child.AccessPermission.Should().BeNull("a value is never copied without its record");
        child.AccessInheritanceRecord.Should().BeNull();
    }

    // ── A D3 .eml on the pick ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task D3EmlOnY_ThenAnAdd_TheChildGetsYsFiling_AndTheEmlsAccess_AndOwner()
    {
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Suggested, primary: new EntityReference("sprk_matter", Guid.NewGuid()));
        host.DocumentOwnership.AnswerFor = context =>
            EmailFilingSaveHost.Mentions(context, EmailFilingSaveHost.Y) ? RecordOwnerResolution.Owned(YTeam) : null;
        var (emlId, eml) = await FirstSaveAsync(host, MatterY);
        eml.Association!.RecordId.Should().Be(EmailFilingSaveHost.Y, "precondition: owner D3 kept the pick");
        eml.AccessPermission.Should().Be(EmailFilingSaveHost.Standard, "precondition: the decided Access Permission");
        host.DocumentOwnership.AnswerFor = _ => RecordOwnerResolution.Owned(LaterTeam);

        var response = await host.SendAsync(NamedAdd(emlId, B, MatterY, "add-155e-f3-d3"));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var child = await RunWorkerAsync(host, AddPayload(host));
        child.Association!.Field.LogicalName.Should().Be("sprk_matter");
        child.Association.RecordId.Should().Be(EmailFilingSaveHost.Y, "Y's filing, as the .eml's");
        child.RelatedFiling.Should().BeNull();
        child.OwningTeamId.Should().Be(YTeam, "the .eml's owner team");
        child.AccessPermission.Should().Be(EmailFilingSaveHost.Standard, "the .eml's Access Permission");
        child.AccessInheritanceRecord.Should().NotBeNullOrEmpty().And.Be(eml.AccessInheritanceRecord);
        child.RelatedCommunicationId.Should().Be(host.CommunicationId);
        child.ParentDocumentLookup.Should().Be(emlId);
    }

    [Fact]
    public async Task D3EmlOnY_ThenAKeyMatchedReSaveTickingOneMore_TheChildGetsYsFiling_AndTheEmlsAccess_AndOwner()
    {
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        host.World.EmailFiling.SeedCommunication(
            host.CommunicationId, AssociationStatusCodes.Suggested, primary: new EntityReference("sprk_matter", Guid.NewGuid()));
        host.DocumentOwnership.AnswerFor = context =>
            EmailFilingSaveHost.Mentions(context, EmailFilingSaveHost.Y) ? RecordOwnerResolution.Owned(YTeam) : null;
        var (emlId, eml) = await FirstSaveAsync(host, MatterY);
        host.DocumentOwnership.AnswerFor = _ => RecordOwnerResolution.Owned(LaterTeam);

        // Task 138: the same email re-saved to the same record (the same key), ticking one more attachment.
        var response = await host.SendAsync(Save(new List<string> { A, B }, MatterY, "resave-155e-f3-d3"));

        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, text);
        text.Should().Contain("attachmentsAdded", "the re-save adds B under the .eml");
        var payload = AddPayload(host);
        Property(payload, "OwningTeamId").GetGuid().Should().Be(YTeam, "the .eml's owner, never a new answer");

        var child = await RunWorkerAsync(host, payload);
        child.Association!.Field.LogicalName.Should().Be("sprk_matter");
        child.Association.RecordId.Should().Be(EmailFilingSaveHost.Y);
        child.RelatedFiling.Should().BeNull();
        child.OwningTeamId.Should().Be(YTeam);
        child.AccessPermission.Should().Be(EmailFilingSaveHost.Standard);
        child.AccessInheritanceRecord.Should().NotBeNullOrEmpty().And.Be(eml.AccessInheritanceRecord);
        child.ParentDocumentLookup.Should().Be(emlId);
    }

    // ── An .eml with no filing: unchanged ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnEmlWithNoFiling_ThenAnAdd_IsUnchanged_NoDecisionCarried_TheNewOwner_NoAccessWritten()
    {
        using var host = new EmailFilingSaveHost(Fixture, existing: true);
        var (emlId, eml) = await FirstSaveAsync(host, target: null);
        eml.Association.Should().BeNull("precondition: the .eml is filed to no record");
        eml.RelatedFiling.Should().BeNull();
        host.DocumentOwnership.AnswerFor = _ => RecordOwnerResolution.Owned(LaterTeam);

        var response = await host.SendAsync(NamedAdd(emlId, B, target: null, "add-155e-f3-unfiled"));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var payload = AddPayload(host);
        Property(payload, "EmailFilingDecision").ValueKind.Should().BeOneOf(
            new[] { JsonValueKind.Undefined, JsonValueKind.Null }, "nothing to copy: no decision is carried");
        Property(payload, "OwningTeamId").GetGuid().Should().Be(LaterTeam, "the owner the add resolves, as today");

        var child = await RunWorkerAsync(host, payload);
        child.Association.Should().BeNull("as today");
        child.RelatedFiling.Should().BeNull();
        child.OwningTeamId.Should().Be(LaterTeam);
        child.AccessPermission.Should().BeNull("as today: linked, and no Access Permission written");
        child.AccessInheritanceRecord.Should().BeNull();
        child.RelatedCommunicationId.Should().Be(host.CommunicationId);
        child.ParentDocumentLookup.Should().Be(emlId);
    }

    // ── Helpers ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The first save of the email (A ticked, B not), and the .eml it created; its child A is seeded.</summary>
    private static async Task<(Guid EmlId, CreateDocumentRequest Eml)> FirstSaveAsync(EmailFilingSaveHost host, SaveEntityReference? target)
    {
        var response = await host.SendAsync(Save(new List<string> { A }, target, "first-save-155e-f3"));
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var eml = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        var emlId = host.World.Documents.Values
            .Should().ContainSingle(d => d.FileName != null && d.FileName.EndsWith(".eml", StringComparison.OrdinalIgnoreCase)).Subject.Id;
        // The row's own message id matches the request's, as the email save's update writes it.
        host.World.Documents[emlId].EmailMessageId = EmailFilingSaveHost.RfcId;
        host.World.SeedAttachmentChild(emlId, A);
        return (emlId, eml);
    }

    /// <summary>An email save with A and B attached and <paramref name="selection"/> ticked; the server keys it (no body key).</summary>
    private static HttpRequestMessage Save(List<string> selection, SaveEntityReference? target, string headerKey)
    {
        var request = EmailFilingSaveHost.EmailSave(EmailFilingSaveHost.Y) with { TargetEntity = target };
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

    private static HttpRequestMessage NamedAdd(Guid emlId, string name, SaveEntityReference? target, string key)
    {
        var request = EmailFilingSaveHost.EmailSave(EmailFilingSaveHost.Y) with { TargetEntity = target };
        request = request with
        {
            Email = request.Email! with
            {
                Attachments = new List<AttachmentReference> { Pdf(A), Pdf(B) },
                SelectedAttachmentFileNames = new List<string> { name },
            },
        };
        var json = JsonSerializer.SerializeToNode(request)!.AsObject();
        json["Email"]!.AsObject()["savedDocumentId"] = emlId.ToString("D");
        var message = new HttpRequestMessage(HttpMethod.Post, "/api/office/save")
        {
            Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        message.Headers.Add("X-Idempotency-Key", key);
        return message;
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
        // left out and the names select, as for a name that occurs once (task 145). Nothing else is changed.
        node["EmailMetadata"]!.AsObject().Remove("SelectedAttachments");
        var worker = new CarriedFilingWorker(
            id => host.World.EmailFiling.CommunicationRow(id), CarriedFilingWorker.ContainersForThePickOf(payload));
        (await worker.Worker.ProcessAsync(CarriedFilingWorker.Message(JsonSerializer.SerializeToElement(node)), CancellationToken.None))
            .IsSuccess.Should().BeTrue();
        worker.CommunicationReads.Should().BeEmpty("an add runs no after-create step");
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
