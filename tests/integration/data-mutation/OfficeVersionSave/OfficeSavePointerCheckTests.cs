using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Sprk.Bff.Api.Api.Office.Errors;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Tests.Api.Office;
using Sprk.Bff.Api.Tests.Shared.Office;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

/// <summary>
/// spaarkeai-word-add-in-r1 task 145: every app-only read <c>POST /api/office/save</c> makes through a <c>sprk_document</c> row's
/// stored-file pointer verifies that pointer first (round 72 rule, <c>RecordContainerResolver.IsDocumentPointerContainerAllowedAsync</c>),
/// and a pointer that is not verified is never read: the saved child compared by content in an add, the saved <c>.eml</c> an add
/// reads its attachments from, the version-save idempotency compare and the name-collision compare.
/// </summary>
/// <remarks>
/// The real route, <c>OfficeService</c>, planner and pointer check over <see cref="OfficeVersionSaveWorld"/> (module-boundary
/// doubles only, ADR-038 §4). A pointer is not verified when the world reports its item uploaded by someone other than the row's
/// creator (<see cref="OfficeVersionSaveWorld.UnverifiedPointerItems"/>); every other pointer verifies.
/// </remarks>
[Trait("status", "task-145-word-add-in-r1")]
public class OfficeSavePointerCheckTests
    : SharedHostTest<OfficeVersionSaveSharedHost>, IClassFixture<OfficeVersionSaveSharedHost>
{
    // bff-test-host-sharing-r1 task 014: one host for the class; each test takes a fresh world (Fixture.UseNewWorld()), and the
    // fixture empties the caches and the ownership double between tests, so a test reads nothing an earlier one wrote.
    public OfficeSavePointerCheckTests(OfficeVersionSaveSharedHost fixture)
        : base(fixture)
    {
    }

    private const string RfcId = "<CAF0-145-pointer@mail.example.com>";
    private const string SameName = "report.pdf";
    private const string DocumentDrive = "b!doc-drive";
    private const string SaveContainer = "b!test-office-save-drive";
    private const string TypedName = "2026-09-14_Re Filing.eml";
    private static readonly byte[] First = Enumerable.Range(0, 20_000).Select(i => (byte)((i * 7 + 1) % 251)).ToArray();
    private static readonly byte[] Second = Enumerable.Range(0, 20_000).Select(i => (byte)((i * 7 + 2) % 251)).ToArray();

    private static readonly SaveEntityReference Matter = new()
    {
        EntityType = "matter",
        EntityId = Guid.Parse("14514514-0145-4145-8145-0000000000e2"),
    };

    // ── An add's saved same-name child ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Add_WhenTheSavedChildsPointerIsNotVerified_IsARetryableRefusal_AndReadsNoChildFile()
    {
        var world = Fixture.UseNewWorld();
        var client = Fixture.CreateClient();
        var emlId = await FirstSave(client, world);
        var childItem = SeedChildHolding(world, emlId, First);
        world.UnverifiedPointerItems.Add(childItem);
        var jobsBefore = world.Jobs.Count;

        var response = await client.SendAsync(Add(emlId, Hash(Second), "add-unverified-child"));

        response.StatusCode.Should().Be(HttpStatusCode.BadGateway, "whether the child saves this file is not known: never a second copy");
        (await Body(response)).GetProperty("retryable").GetBoolean().Should().BeTrue();
        world.FinalizationPayloads.Should().ContainSingle("the first save's only: nothing is queued");
        world.Jobs.Should().HaveCount(jobsBefore);
        world.DownloadedItemIds.Should().NotContain(childItem, "a pointer that is not verified is never read app-only");
    }

    [Fact]
    public async Task Add_WhenTheSavedChildsPointerIsVerified_QueuesTheOtherFile()
    {
        // Must-not-fire control: a verified pointer is read and compared, as before.
        var world = Fixture.UseNewWorld();
        var client = Fixture.CreateClient();
        var emlId = await FirstSave(client, world);
        var childItem = SeedChildHolding(world, emlId, First);

        var response = await client.SendAsync(Add(emlId, Hash(Second), "add-verified-child"));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        world.DownloadedItemIds.Should().Contain(childItem);
    }

    // ── An add's saved .eml ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Add_WhenTheSavedEmlsPointerIsNotVerified_IsRefusedAsNotASavedEmail_AndReadsNoEml()
    {
        var world = Fixture.UseNewWorld();
        var client = Fixture.CreateClient();
        var emlId = await FirstSave(client, world);
        var emlItem = world.Documents[emlId].ItemId!;
        world.UnverifiedPointerItems.Add(emlItem);
        var readsBefore = world.DownloadedItemIds.Count(id => id == emlItem);

        var response = await client.SendAsync(Add(emlId, Hash(Second), "add-unverified-eml"));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "answered as a document with no usable saved email");
        (await Body(response)).GetProperty("errorCode").GetString().Should().Be(OfficeErrorCodes.AccessDenied);
        world.FinalizationPayloads.Should().ContainSingle("nothing is queued under it");
        world.DownloadedItemIds.Count(id => id == emlItem).Should().Be(readsBefore, "the .eml is never read app-only");
    }

    // ── The version-save idempotency compare ───────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task VersionSaveRetry_WhenTheTargetsPointerIsNotVerified_IsNotAnsweredAsADuplicate_AndReadsNoFile()
    {
        var world = Fixture.UseNewWorld();
        var (documentId, itemId) = world.SeedDocument(DocumentDrive, "Brief.docx", MinimalDocx.Create("initial"));
        var client = Fixture.CreateClient();
        var save = OfficeVersionSaveWorld.VersionSave(documentId, MinimalDocx.Create("draft B")) with { TargetEntity = Matter };
        (await client.SendAsync(Post(save, headerKey: null))).StatusCode.Should().Be(HttpStatusCode.Accepted);
        world.UnverifiedPointerItems.Add(itemId);
        var readsBefore = world.DownloadedItemIds.Count;
        var versionsBefore = world.SpeItems[itemId].Versions.Count;

        var retry = await client.SendAsync(Post(save, headerKey: null));

        retry.StatusCode.Should().Be(HttpStatusCode.Conflict, "not provably the same operation, so the save's own target check decides");
        (await Body(retry)).GetProperty("errorCode").GetString().Should().Be("OFFICE_017");
        world.DownloadedItemIds.Skip(readsBefore).Should().NotContain(itemId, "a pointer that is not verified is never read app-only");
        world.SpeItems[itemId].Versions.Should().HaveCount(versionsBefore, "nothing is written");
    }

    // ── The name-collision compare ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ImmutableNameCollision_WhenTheOwningDocumentsPointerIsNotVerified_IsRefused_AndReadsNoFile()
    {
        var world = Fixture.UseNewWorld();
        var request = TypedNameEmailSave("<same-capture-145@test.com>", "The same reply.");
        var emlBytes = EmlBytesOf(request);
        var (_, ownerItem) = world.SeedDocument(SaveContainer, TypedName, emlBytes);
        world.UnverifiedPointerItems.Add(ownerItem);

        var response = await Fixture.CreateClient().PostAsJsonAsync("/api/office/save", request);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict, "an unknown content is never 'identical'");
        (await Body(response)).GetProperty("errorCode").GetString().Should().Be(OfficeErrorCodes.NameCollision);
        world.DownloadedItemIds.Should().NotContain(ownerItem, "a pointer that is not verified is never read app-only");
        world.SpeItems[ownerItem].Versions.Should().ContainSingle("nothing was written to the existing file");
        world.DocumentCreates.Should().Be(0);
    }

    // ── Helpers ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The first save of an email holding two different "report.pdf"; returns its <c>.eml</c> document.</summary>
    private static async Task<Guid> FirstSave(HttpClient client, OfficeVersionSaveWorld world)
    {
        var save = EmailSave();
        (await client.SendAsync(Post(save, "first-save"))).StatusCode.Should().Be(HttpStatusCode.Accepted);
        return world.Documents.Values.Should()
            .ContainSingle(d => d.FileName != null && d.FileName.EndsWith(".eml", StringComparison.OrdinalIgnoreCase)).Subject.Id;
    }

    /// <summary>A saved child "report.pdf" of the <c>.eml</c> whose item holds <paramref name="bytes"/>; returns the item id.</summary>
    private static string SeedChildHolding(OfficeVersionSaveWorld world, Guid emlId, byte[] bytes)
    {
        var itemId = $"item-child-{Guid.NewGuid():N}";
        var item = new OfficeVersionSaveWorld.SpeItem { DriveId = "drive-child", Id = itemId, Name = $"{emlId:N}_{SameName}" };
        item.Versions.Add(bytes);
        world.SpeItems[itemId] = item;
        var id = Guid.NewGuid();
        world.Documents[id] = new OfficeVersionSaveWorld.DocumentRow
        {
            Id = id,
            FileName = SameName,
            DocumentName = SameName,
            ParentDocumentId = emlId,
            DriveId = "drive-child",
            ItemId = itemId,
        };
        return itemId;
    }

    private static SaveRequest EmailSave() => new()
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
            Attachments = new List<AttachmentReference> { Pdf("a1", First), Pdf("a2", Second) },
            SelectedAttachmentFileNames = new List<string>(),
            SelectedAttachments = new List<SelectedAttachmentReference>(),
        },
    };

    /// <summary>The pane's add: the email, naming the saved <c>.eml</c> and one ticked "report.pdf" by its content hash.</summary>
    private static HttpRequestMessage Add(Guid savedDocumentId, string contentSha256, string headerKey)
    {
        var json = JsonSerializer.SerializeToNode(EmailSave())!.AsObject();
        var email = json["Email"]!.AsObject();
        email["savedDocumentId"] = savedDocumentId.ToString("D");
        email["SelectedAttachmentFileNames"] = new JsonArray(SameName);
        email["SelectedAttachments"] = new JsonArray(new JsonObject { ["fileName"] = SameName, ["contentSha256"] = contentSha256 });
        var message = new HttpRequestMessage(HttpMethod.Post, "/api/office/save")
        {
            Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        message.Headers.Add("X-Idempotency-Key", headerKey);
        return message;
    }

    /// <summary>An Outlook save whose Document Name the user typed, so two saves ask for one stored name.</summary>
    private static SaveRequest TypedNameEmailSave(string messageId, string body) => new()
    {
        ContentType = SaveContentType.Email,
        TargetEntity = new SaveEntityReference { EntityType = "matter", EntityId = Guid.NewGuid() },
        Email = new EmailMetadata
        {
            Subject = "Re: Filing",
            SenderEmail = "counsel@test.com",
            SentDate = new DateTimeOffset(2026, 9, 14, 9, 30, 0, TimeSpan.Zero),
            InternetMessageId = messageId,
            Body = body,
            IsNameSystemDerived = false,
        },
    };

    private static byte[] EmlBytesOf(SaveRequest request)
    {
        using var eml = OfficeEmailEnricher.BuildEmlFromMetadata(request.Email!);
        using var copy = new MemoryStream();
        eml.CopyTo(copy);
        return copy.ToArray();
    }

    private static AttachmentReference Pdf(string id, byte[] bytes) => new()
    {
        AttachmentId = id,
        FileName = SameName,
        ContentType = "application/pdf",
        Size = bytes.Length,
        ContentBase64 = Convert.ToBase64String(bytes),
    };

    private static string Hash(byte[] bytes) => EmlMimeParts.Sha256Hex(bytes);

    private static HttpRequestMessage Post(SaveRequest body, string? headerKey)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, "/api/office/save") { Content = JsonContent.Create(body) };
        if (headerKey is not null)
            message.Headers.Add("X-Idempotency-Key", headerKey);
        return message;
    }

    private static async Task<JsonElement> Body(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
}
