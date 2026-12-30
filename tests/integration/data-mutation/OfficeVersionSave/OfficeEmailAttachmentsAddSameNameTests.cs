using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Graph;
using Moq;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Tests.Api.Office;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

/// <summary>
/// spaarkeai-word-add-in-r1 task 145, end to end through <c>POST /api/office/save</c> (review S2, S3, S4, S5, S7): the add of one of
/// two same-name attachments to a saved email, by name and content hash, and the email save's selection by Office attachment id.
/// </summary>
/// <remarks>
/// The real route and <c>OfficeService</c> over <see cref="OfficeVersionSaveWorld"/> (module-boundary doubles only, ADR-038 §4).
/// The first save's <c>.eml</c> is the bytes it uploaded; a saved child is a document row whose SPE item holds the file's bytes,
/// so the planner's byte comparison reads what is stored.
/// </remarks>
[Trait("status", "task-145-word-add-in-r1")]
public class OfficeEmailAttachmentsAddSameNameTests
    : SharedHostTest<OfficeVersionSaveOptionalSwapsHost>, IClassFixture<OfficeVersionSaveOptionalSwapsHost>
{
    // bff-test-host-sharing-r1 task 011: one host for the class; each test takes a fresh world (Fixture.UseNewWorld()), and the
    // fixture empties the distributed cache between tests, so the IdempotencyFilter replays nothing an earlier test cached. The one
    // test that reads the mailbox through its own Graph sets Fixture.EnricherGraph.
    public OfficeEmailAttachmentsAddSameNameTests(OfficeVersionSaveOptionalSwapsHost fixture)
        : base(fixture)
    {
    }

    private const string RfcId = "<CAF0-145-route@mail.example.com>";
    private const string SameName = "report.pdf";
    private const string Brief = "Brief.pdf";
    private const string Memo = "Memo.pdf";
    private static readonly byte[] First = Enumerable.Range(0, 20_000).Select(i => (byte)((i * 7 + 1) % 251)).ToArray();
    private static readonly byte[] Second = Enumerable.Range(0, 20_000).Select(i => (byte)((i * 7 + 2) % 251)).ToArray();

    private static readonly SaveEntityReference Matter = new()
    {
        EntityType = "matter",
        EntityId = Guid.Parse("14514514-0145-4145-8145-0000000000e1"),
    };

    // ── S4: the add's same-name behaviour through the route ─────────────────────────────────────────────────────────

    [Fact]
    public async Task Add_OfTheSavedCopy_AddsNothing_AndQueuesNothing()
    {
        var (world, client, emlId) = await SavedWithChildHolding(First, Second, First);

        var response = await client.SendAsync(Add(emlId, Hash(First), "add-saved-copy"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Body(response)).GetProperty("duplicate").GetBoolean().Should().BeTrue();
        world.FinalizationPayloads.Should().ContainSingle("the first save's only");
    }

    [Fact]
    public async Task Add_OfTheOtherCopy_QueuesExactlyItsOwnPick()
    {
        var (world, client, emlId) = await SavedWithChildHolding(First, Second, First);

        var response = await client.SendAsync(Add(emlId, Hash(Second), "add-other-copy"));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await Names(response, "attachmentsAdded")).Should().Equal(SameName);
        var pick = Picks(world.FinalizationPayloads.Last()).Should().ContainSingle().Subject;
        pick.Should().Be((SameName, Hash(Second)), "the worker is told which of the two files to create");
    }

    [Fact]
    public async Task Add_OfAHashNoStoredPartHas_IsReportedNotStored_AndQueuesNothing()
    {
        var (world, client, emlId) = await SavedWithChildHolding(First, Second, First);

        var response = await client.SendAsync(Add(emlId, new string('0', 64), "add-unknown-hash"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Names(response, "attachmentsNotStored")).Should().Equal(SameName);
        world.FinalizationPayloads.Should().ContainSingle("nothing is guessed");
    }

    // ── #4857: a ticked attachment the request cannot identify ────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Add_WithATickTheRequestCannotIdentify_NamesItOnTheAnswer(bool alsoOneToAdd)
    {
        var (world, client, emlId) = await SavedWithChildHolding(First, Second, First);

        var response = await client.SendAsync(Add(emlId, Hash(alsoOneToAdd ? Second : First), $"add-unidentified-{alsoOneToAdd}", unidentified: Memo));

        response.StatusCode.Should().Be(alsoOneToAdd ? HttpStatusCode.Accepted : HttpStatusCode.OK);
        (await Names(response, "attachmentsNotStored")).Should().Equal(Memo);
        world.FinalizationPayloads.Should().HaveCount(alsoOneToAdd ? 2 : 1);
    }

    [Fact]
    public async Task Add_WithATickTheRequestCannotIdentify_AndOneTheEmailLacks_NamesBoth()
    {
        var (_, client, emlId) = await SavedWithChildHolding(First, Second, First);

        var response = await client.SendAsync(Add(emlId, new string('0', 64), "add-unidentified-and-lacking", unidentified: Memo));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Names(response, "attachmentsNotStored")).Should().Equal(SameName, Memo);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReSave_WithATickOfARepeatedNameWithoutContent_NamesItOnTheAnswer(bool alsoOneToAdd)
    {
        var (world, client, _) = await SavedWithChildHolding(First, Second, First);
        var save = EmailSave(new[] { Pdf("a1", SameName, alsoOneToAdd ? Second : First), Pdf("a2", SameName, []) }, "a1");
        save = save with
        {
            Email = save.Email! with
            {
                SelectedAttachments =
                [
                    new SelectedAttachmentReference { AttachmentId = "a1", FileName = SameName },
                    new SelectedAttachmentReference { AttachmentId = "a2", FileName = SameName },
                ],
            },
        };

        var response = await client.SendAsync(Post(save, $"resave-without-content-{alsoOneToAdd}"));

        response.StatusCode.Should().Be(alsoOneToAdd ? HttpStatusCode.Accepted : HttpStatusCode.OK);
        (await Names(response, "attachmentsNotStored")).Should().Equal(SameName);
        world.FinalizationPayloads.Should().HaveCount(alsoOneToAdd ? 2 : 1);
    }

    // ── S2: identical bytes ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Add_OfTwoIdenticalFiles_OneSaved_QueuesTheSecond()
    {
        var (world, client, emlId) = await SavedWithChildHolding(First, First, First);

        var response = await client.SendAsync(Add(emlId, Hash(First), "add-identical"));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, "one of two identical files is saved: the other can be added");
        Picks(world.FinalizationPayloads.Last()).Should().Equal((SameName, Hash(First)));
    }

    // ── S3: a saved child that cannot be read ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Add_WhenTheSavedChildCannotBeRead_IsARetryableRefusal_AndQueuesNothing()
    {
        var world = Fixture.UseNewWorld();
        var client = Fixture.CreateClient();
        var emlId = await FirstSave(client, world, Pdf("a1", SameName, First), Pdf("a2", SameName, Second));
        world.SpeItems.Remove(SeedChildHolding(world, emlId, SameName, First)); // its SPE item is gone: its content cannot be read
        var jobsBefore = world.Jobs.Count;

        var response = await client.SendAsync(Add(emlId, Hash(Second), "add-unreadable-child"));

        response.StatusCode.Should().Be(HttpStatusCode.BadGateway, "whether it is saved is not known: never a second copy");
        (await Body(response)).GetProperty("retryable").GetBoolean().Should().BeTrue();
        world.FinalizationPayloads.Should().ContainSingle();
        world.Jobs.Should().HaveCount(jobsBefore);
    }

    // ── S5: a re-save of once-named attachments reads no byte ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ReSave_ById_WhoseOnceNamedAttachmentsAreAllSaved_DownloadsNoSpeBytes()
    {
        var world = Fixture.UseNewWorld();
        var client = Fixture.CreateClient();
        var save = EmailSave(new[] { Pdf("att-brief", Brief, First), Pdf("att-memo", Memo, Second) }, "att-brief");
        (await client.SendAsync(Post(save, "first-save"))).StatusCode.Should().Be(HttpStatusCode.Accepted);
        world.SeedAttachmentChild(EmlId(world), Brief);
        var downloadsBefore = world.DownloadCalls;

        var response = await client.SendAsync(Post(save, "resave"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Body(response)).GetProperty("duplicate").GetBoolean().Should().BeTrue();
        world.DownloadCalls.Should().Be(downloadsBefore, "a name present once is decided by name, as before: no .eml, no child bytes");
    }

    // ── S7: the selection by id survives the Graph read that replaces the attachments ─────────────────────────────────

    [Fact]
    public async Task EmailSave_WithAnEmptyBody_SelectsByOfficeId_BeforeGraphReplacesTheAttachments()
    {
        var world = Fixture.UseNewWorld();
        var graph = new MailboxGraph();
        Fixture.EnricherGraph.Set(graph.Factory);
        var client = Fixture.CreateClient();
        var save = EmailSave(new[] { Pdf("office-brief", Brief, First), Pdf("office-memo", Memo, Second) }, "office-memo");
        save = save with { Email = save.Email! with { Body = string.Empty, ExchangeItemId = MailboxGraph.ItemId } };

        (await client.SendAsync(Post(save, "empty-body"))).StatusCode.Should().Be(HttpStatusCode.Accepted);

        graph.Reads.Should().BeGreaterThan(0, "the empty body is read from the mailbox, with its own attachment list and ids");
        Picks(world.FinalizationPayloads.Single()).Should().Equal(new[] { (Memo, (string?)null) },
            "the ticked attachment is still selected: its id was resolved from the request before Graph replaced the list");
    }

    // ── Helpers ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A saved email holding two "report.pdf" (<paramref name="a1"/>, <paramref name="a2"/>), with one child of that name whose SPE
    /// item holds <paramref name="child"/>.
    /// </summary>
    private async Task<(OfficeVersionSaveWorld World, HttpClient Client, Guid EmlId)> SavedWithChildHolding(
        byte[] a1, byte[] a2, byte[] child)
    {
        var world = Fixture.UseNewWorld();
        var client = Fixture.CreateClient();
        var emlId = await FirstSave(client, world, Pdf("a1", SameName, a1), Pdf("a2", SameName, a2));
        SeedChildHolding(world, emlId, SameName, child);
        return (world, client, emlId);
    }

    private static async Task<Guid> FirstSave(HttpClient client, OfficeVersionSaveWorld world, params AttachmentReference[] attachments)
    {
        (await client.SendAsync(Post(EmailSave(attachments, selectedId: null), "first-save"))).StatusCode.Should().Be(HttpStatusCode.Accepted);
        return EmlId(world);
    }

    private static Guid EmlId(OfficeVersionSaveWorld world) => world.Documents.Values.Should()
        .ContainSingle(d => d.FileName != null && d.FileName.EndsWith(".eml", StringComparison.OrdinalIgnoreCase)).Subject.Id;

    private static string SeedChildHolding(OfficeVersionSaveWorld world, Guid emlId, string name, byte[] bytes)
    {
        var itemId = $"item-child-{Guid.NewGuid():N}";
        var item = new OfficeVersionSaveWorld.SpeItem { DriveId = "drive-child", Id = itemId, Name = $"{emlId:N}_{name}" };
        item.Versions.Add(bytes);
        world.SpeItems[itemId] = item;
        var id = Guid.NewGuid();
        world.Documents[id] = new OfficeVersionSaveWorld.DocumentRow
        {
            Id = id,
            FileName = name,
            DocumentName = name,
            ParentDocumentId = emlId,
            DriveId = "drive-child",
            ItemId = itemId,
        };
        return itemId;
    }

    private static SaveRequest EmailSave(AttachmentReference[] attachments, string? selectedId) => new()
    {
        ContentType = SaveContentType.Email,
        TargetEntity = Matter,
        Email = new EmailMetadata
        {
            Subject = "RE: Status",
            SenderEmail = "counsel@test.com",
            SentDate = new DateTimeOffset(2026, 11, 28, 9, 30, 0, TimeSpan.Zero),
            InternetMessageId = RfcId,
            Body = "<p>Attached.</p>",
            IsBodyHtml = true,
            IsNameSystemDerived = true,
            Attachments = attachments.ToList(),
            SelectedAttachmentFileNames = selectedId is null ? new List<string>() : attachments.Where(a => a.AttachmentId == selectedId).Select(a => a.FileName).ToList(),
            SelectedAttachments = selectedId is null
                ? new List<SelectedAttachmentReference>()
                : attachments.Where(a => a.AttachmentId == selectedId)
                    .Select(a => new SelectedAttachmentReference { AttachmentId = a.AttachmentId, FileName = a.FileName }).ToList(),
        },
    };

    /// <summary>The pane's add: the email, naming the saved <c>.eml</c> and one ticked "report.pdf" by its content hash.</summary>
    private static HttpRequestMessage Add(Guid savedDocumentId, string contentSha256, string headerKey, string? unidentified = null)
    {
        var json = JsonSerializer.SerializeToNode(EmailSave(new[] { Pdf("a1", SameName, First), Pdf("a2", SameName, Second) }, selectedId: null))!.AsObject();
        var email = json["Email"]!.AsObject();
        email["savedDocumentId"] = savedDocumentId.ToString("D");
        email["SelectedAttachmentFileNames"] = new JsonArray(SameName);
        email["SelectedAttachments"] = new JsonArray(new JsonObject { ["fileName"] = SameName, ["contentSha256"] = contentSha256 });
        if (unidentified is not null)
        {
            email["SelectedAttachments"]!.AsArray().Add(new JsonObject { ["attachmentId"] = "not-in-this-request", ["fileName"] = unidentified });
        }

        var message = new HttpRequestMessage(HttpMethod.Post, "/api/office/save")
        {
            Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        message.Headers.Add("X-Idempotency-Key", headerKey);
        return message;
    }

    private static AttachmentReference Pdf(string id, string name, byte[] bytes) => new()
    {
        AttachmentId = id,
        FileName = name,
        ContentType = "application/pdf",
        Size = bytes.Length,
        ContentBase64 = Convert.ToBase64String(bytes),
    };

    private static string Hash(byte[] bytes) => EmlMimeParts.Sha256Hex(bytes);

    private static HttpRequestMessage Post(SaveRequest body, string headerKey)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, "/api/office/save") { Content = JsonContent.Create(body) };
        message.Headers.Add("X-Idempotency-Key", headerKey);
        return message;
    }

    private static async Task<JsonElement> Body(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private static async Task<List<string>> Names(HttpResponseMessage response, string property)
    {
        var body = await Body(response);
        body.TryGetProperty(property, out var names).Should().BeTrue($"the answer names {property}");
        return names.EnumerateArray().Select(e => e.GetString()!).ToList();
    }

    private static JsonElement Property(JsonElement element, string name) =>
        element.EnumerateObject().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>The queued job's <c>SelectedAttachments</c>: each pick's name and hash.</summary>
    private static List<(string Name, string? Hash)> Picks(JsonElement payload)
    {
        var picks = Property(Property(payload, "EmailMetadata"), "SelectedAttachments");
        return picks.ValueKind != JsonValueKind.Array
            ? new List<(string, string?)>()
            : picks.EnumerateArray()
                .Select(p => (Property(p, "FileName").GetString()!, Property(p, "ContentSha256") is { ValueKind: JsonValueKind.String } h ? h.GetString() : null))
                .ToList();
    }

    /// <summary>The caller's mailbox: the message's body and its OWN attachment list, with Graph's ids (not the pane's).</summary>
    private sealed class MailboxGraph : HttpMessageHandler
    {
        public const string ItemId = "AAMkAGI2TG93-145=";

        public MailboxGraph()
        {
            var client = new GraphServiceClient(new HttpClient(this) { BaseAddress = new Uri("https://graph.microsoft.com/v1.0/") });
            var factory = new Mock<IGraphClientFactory>();
            factory.Setup(g => g.ForUserAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>())).ReturnsAsync(client);
            Factory = factory.Object;
        }

        public IGraphClientFactory Factory { get; }

        public int Reads { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Reads++;
            var json = $$"""
            { "id": "{{ItemId}}", "subject": "RE: Status", "internetMessageId": "{{RfcId}}", "sentDateTime": "2026-11-28T09:30:00Z",
              "from": { "emailAddress": { "address": "counsel@test.com", "name": "Counsel" } },
              "body": { "contentType": "html", "content": "<p>From the mailbox</p>" }, "hasAttachments": true,
              "attachments": [
                { "@odata.type": "#microsoft.graph.fileAttachment", "id": "graph-1", "name": "{{Brief}}", "size": {{First.Length}},
                  "contentType": "application/pdf", "isInline": false, "contentBytes": "{{Convert.ToBase64String(First)}}" },
                { "@odata.type": "#microsoft.graph.fileAttachment", "id": "graph-2", "name": "{{Memo}}", "size": {{Second.Length}},
                  "contentType": "application/pdf", "isInline": false, "contentBytes": "{{Convert.ToBase64String(Second)}}" } ] }
            """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        }
    }
}
