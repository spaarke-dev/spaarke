using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Tests.Api.Office;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

/// <summary>
/// spaarkeai-word-add-in-r1 task 145 (review F2), end to end through <c>POST /api/office/save</c>: an add whose hashed pick matches
/// only a part the attachment filter drops. The planner reports it not stored by the SAME rule the worker uses
/// (<see cref="EmailAttachmentAddPlanner.EmailAttachmentSelection.UnmatchedPicks"/>: a pick selects among the saveable parts only), so the
/// route does not answer as if it will be stored while the job ends <c>AttachmentsIncomplete</c>.
/// </summary>
/// <remarks>The real route and <c>OfficeService</c> over <see cref="OfficeVersionSaveWorld"/> (module-boundary doubles only, ADR-038 §4).</remarks>
[Trait("status", "task-145-word-add-in-r1")]
public class OfficeEmailAttachmentsAddFilteredPickTests
    : SharedHostTest<OfficeVersionSaveSharedHost>, IClassFixture<OfficeVersionSaveSharedHost>
{
    // bff-test-host-sharing-r1 task 011: one host for the class; each test takes a fresh world (Fixture.UseNewWorld()), and the
    // fixture empties the distributed cache between tests, so the IdempotencyFilter replays nothing an earlier test cached.
    public OfficeEmailAttachmentsAddFilteredPickTests(OfficeVersionSaveSharedHost fixture)
        : base(fixture)
    {
    }

    private const string RfcId = "<CAF0-145-filtered@mail.example.com>";
    private const string SameName = "report.pdf";
    private const string Memo = "Memo.pdf";
    private static readonly byte[] First = Enumerable.Range(0, 20_000).Select(i => (byte)((i * 7 + 1) % 251)).ToArray();
    private static readonly byte[] Second = Enumerable.Range(0, 20_000).Select(i => (byte)((i * 7 + 2) % 251)).ToArray();
    private static readonly byte[] MemoBytes = Enumerable.Range(0, 20_000).Select(i => (byte)((i * 7 + 3) % 251)).ToArray();

    // Under the filter's small-image threshold (MinImageSizeKB, 5 KB): the part is "report.pdf" by name but a tiny image, so dropped.
    private static readonly byte[] Filtered = Enumerable.Range(0, 100).Select(i => (byte)((i * 7 + 4) % 251)).ToArray();

    private static readonly SaveEntityReference Matter = new()
    {
        EntityType = "matter",
        EntityId = Guid.Parse("14514514-0145-4145-8145-0000000000e2"),
    };

    [Fact]
    public async Task Add_OfAHashOnlyAFilteredSameNamePartHas_IsReportedNotStored_AndQueuesOnlyTheOtherPick()
    {
        var world = Fixture.UseNewWorld();
        var client = Fixture.CreateClient();
        var attachments = new[]
        {
            Part("a1", SameName, First, "application/pdf"),
            Part("a2", SameName, Second, "application/pdf"),
            Part("a3", SameName, Filtered, "image/png"),
            Part("m1", Memo, MemoBytes, "application/pdf"),
        };
        (await client.SendAsync(Post(EmailSave(attachments), "first-save-filtered"))).StatusCode.Should().Be(HttpStatusCode.Accepted);
        var emlId = world.Documents.Values.Should()
            .ContainSingle(d => d.FileName != null && d.FileName.EndsWith(".eml", StringComparison.OrdinalIgnoreCase)).Subject.Id;

        var response = await client.SendAsync(Add(
            emlId,
            "add-filtered-pick",
            attachments,
            (Memo, (string?)null),
            (SameName, EmlMimeParts.Sha256Hex(Filtered))));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, "the other pick is still added");
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Names(body, "attachmentsAdded").Should().Equal(Memo);
        Names(body, "attachmentsNotStored").Should().Equal(
            new[] { SameName },
            "the only part with that hash is one the filter drops: it is never created, so it is not stored (the worker's rule)");
        Picks(world.FinalizationPayloads.Last()).Should().Equal(
            new[] { (Memo, (string?)EmlMimeParts.Sha256Hex(MemoBytes)) },
            "the planner queues the stored part it found (name and hash); nothing is queued for the filtered part's pick");
    }

    private static SaveRequest EmailSave(AttachmentReference[] attachments) => new()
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
            SelectedAttachmentFileNames = new List<string>(),
            SelectedAttachments = new List<SelectedAttachmentReference>(),
        },
    };

    private static HttpRequestMessage Add(
        Guid savedDocumentId, string headerKey, AttachmentReference[] attachments, params (string Name, string? Hash)[] picks)
    {
        var json = JsonSerializer.SerializeToNode(EmailSave(attachments))!.AsObject();
        var email = json["Email"]!.AsObject();
        email["savedDocumentId"] = savedDocumentId.ToString("D");
        email["SelectedAttachmentFileNames"] = new JsonArray(picks.Select(p => (JsonNode?)JsonValue.Create(p.Name)).ToArray());
        email["SelectedAttachments"] = new JsonArray(picks
            .Select(p => (JsonNode?)new JsonObject { ["fileName"] = p.Name, ["contentSha256"] = p.Hash })
            .ToArray());
        var message = new HttpRequestMessage(HttpMethod.Post, "/api/office/save")
        {
            Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        message.Headers.Add("X-Idempotency-Key", headerKey);
        return message;
    }

    private static AttachmentReference Part(string id, string name, byte[] bytes, string contentType) => new()
    {
        AttachmentId = id,
        FileName = name,
        ContentType = contentType,
        Size = bytes.Length,
        ContentBase64 = Convert.ToBase64String(bytes),
    };

    private static HttpRequestMessage Post(SaveRequest body, string headerKey)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, "/api/office/save") { Content = JsonContent.Create(body) };
        message.Headers.Add("X-Idempotency-Key", headerKey);
        return message;
    }

    private static List<string> Names(JsonElement body, string property)
    {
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
}
