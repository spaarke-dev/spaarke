using System.Text.Json;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Workers.Office.Messages;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Office;

/// <summary>
/// spaarkeai-word-add-in-r1 task 145 (contract): the save request's additive <c>email.selectedAttachments</c> (JSON
/// <c>attachmentId</c>, <c>fileName</c>, <c>contentSha256</c>) as the pane sends it, and what the save queues for the worker:
/// each Office attachment id turned into the attachment's name and the SHA-256 of the bytes the request carries for it. The id
/// is never queued (valid only within the request). Absent, the queued message is exactly today's.
/// </summary>
/// <remarks>The wire JSON is read with the web defaults the route binds with; <see cref="OfficeJobQueue"/> is the real one,
/// over a Service Bus client double that keeps the message it is given (as <c>OfficeTestWebAppFactory</c> doubles it).</remarks>
[Trait("status", "task-145-word-add-in-r1")]
public class OfficeSaveSelectedAttachmentsContractTests
{
    private static readonly byte[] First = Enumerable.Range(0, 4_000).Select(i => (byte)(i % 251)).ToArray();
    private static readonly byte[] Second = Enumerable.Range(0, 4_000).Select(i => (byte)((i + 3) % 251)).ToArray();

    [Fact]
    public async Task SelectedAttachments_ById_AreQueuedByNameAndContentHash_WithoutTheOfficeId()
    {
        var email = WireEmail($$"""
            "selectedAttachmentFileNames": ["report.pdf"],
            "selectedAttachments": [ { "attachmentId": "AAMk-2", "fileName": "report.pdf" } ]
            """);

        var (payload, raw) = await QueueAsync(email);

        payload.SelectedAttachmentFileNames.Should().Equal("report.pdf");
        var pick = payload.SelectedAttachments.Should().ContainSingle().Subject;
        pick.FileName.Should().Be("report.pdf");
        pick.ContentSha256.Should().Be(EmlMimeParts.Sha256Hex(Second), "the second attachment's own bytes, as the .eml carries them");
        raw.Should().NotContain("AAMk-2", "an Office attachment id is valid only within the request and is never queued");
    }

    [Fact]
    public async Task SelectedAttachments_ForAnAdd_AreQueuedAsSent()
    {
        var hash = EmlMimeParts.Sha256Hex(First);
        var email = WireEmail($$"""
            "selectedAttachmentFileNames": ["report.pdf"],
            "selectedAttachments": [ { "fileName": "report.pdf", "contentSha256": "{{hash.ToUpperInvariant()}}" } ]
            """);

        var (payload, _) = await QueueAsync(email);

        payload.SelectedAttachments.Should().ContainSingle().Which.ContentSha256.Should().Be(hash);
    }

    [Fact]
    public async Task SelectedAttachments_WithAnUnknownId_QueueAnEmptySelection_NeverAnotherFile()
    {
        var email = WireEmail("""
            "selectedAttachmentFileNames": ["report.pdf"],
            "selectedAttachments": [ { "attachmentId": "not-in-this-request", "fileName": "report.pdf" } ]
            """);

        var (payload, _) = await QueueAsync(email);

        payload.SelectedAttachments.Should().NotBeNull().And.BeEmpty("the worker then selects none");
    }

    [Fact]
    public async Task ATickedAttachmentTheRequestCannotIdentify_IsQueuedByName_AsNotSaved()
    {
        // #4857: otherwise the save would end Completed without it, also when it is the email's only attachment.
        var email = EmailAttachmentAddPlanner.WithSelectionResolved(new EmailMetadata
        {
            Subject = "Status",
            SenderEmail = "sender@example.com",
            SelectedAttachments = [new SelectedAttachmentReference { AttachmentId = "gone", FileName = "report.pdf" }],
        });

        var (payload, _) = await QueueAsync(email);

        payload.HasAttachments.Should().BeTrue();
        payload.SelectedAttachments.Should().BeEmpty();
        payload.SelectedWithoutContent.Should().Equal("report.pdf");
    }

    [Fact]
    public async Task WithoutSelectedAttachments_TheQueuedMessageIsTodays()
    {
        var email = WireEmail("""
            "selectedAttachmentFileNames": ["report.pdf"]
            """);

        var (payload, raw) = await QueueAsync(email);

        payload.SelectedAttachments.Should().BeNull();
        raw.Should().NotContain("SelectedAttachments\"", "an older pane's save queues exactly the message it did before");
        payload.SelectedAttachmentFileNames.Should().Equal("report.pdf");
    }

    // ── Helpers ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The email part of a save request as the pane sends it (camelCase), with two different "report.pdf".</summary>
    private static EmailMetadata WireEmail(string selection)
    {
        var json = $$"""
            {
              "subject": "Status",
              "senderEmail": "counsel@test.com",
              "attachments": [
                { "attachmentId": "AAMk-1", "fileName": "report.pdf", "contentType": "application/pdf", "contentBase64": "{{Convert.ToBase64String(First)}}" },
                { "attachmentId": "AAMk-2", "fileName": "report.pdf", "contentType": "application/pdf", "contentBase64": "{{Convert.ToBase64String(Second)}}" }
              ],
              {{selection}}
            }
            """;
        return JsonSerializer.Deserialize<EmailMetadata>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    private static async Task<(EmailArtifactPayload Payload, string Raw)> QueueAsync(EmailMetadata email)
    {
        ServiceBusMessage? sent = null;
        var sender = new Mock<ServiceBusSender>();
        sender.Setup(s => s.SendMessageAsync(It.IsAny<ServiceBusMessage>(), It.IsAny<CancellationToken>()))
            .Callback<ServiceBusMessage, CancellationToken>((m, _) => sent = m)
            .Returns(Task.CompletedTask);
        var client = new Mock<ServiceBusClient>();
        client.Setup(c => c.CreateSender(It.IsAny<string>())).Returns(sender.Object);
        var queue = new OfficeJobQueue(client.Object, Options.Create(new ServiceBusOptions()), NullLogger<OfficeJobQueue>.Instance);

        await queue.QueueUploadFinalizationAsync(
            Guid.NewGuid(), "corr-145", "user-145",
            new SaveRequest { ContentType = SaveContentType.Email, Email = email },
            "b!drive", "item-eml", "Status.eml", 1_000, Guid.NewGuid(), isVersionSave: false, owningTeamId: null, CancellationToken.None);

        var raw = sent!.Body.ToString();
        var message = JsonSerializer.Deserialize<OfficeJobMessage>(raw)!;
        var payload = message.Payload.Deserialize<UploadFinalizationPayload>()!;
        return (payload.EmailMetadata!, raw);
    }
}
