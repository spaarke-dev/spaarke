using System.Text.Json;
using FluentAssertions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Email;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Workers.Office.Messages;
using Xunit;
using S = Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeFinalization.UploadFinalizationSameNameAttachmentsTests;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeFinalization;

/// <summary>
/// #4857: an attachment that is saved is also finished. Its details are in its one create; a profile or index job the queue refused is
/// queued by a retry, which before counted the attachment as saved and left it out; and a ticked attachment the stored email does not
/// hold ends the job Failed with its name instead of Completed.
/// </summary>
public class UploadFinalizationAttachmentsUnfinishedTests
{
    private const int Completed = 2;
    private const int Failed = 3;
    private const string Other = "Acme settlement.pdf";
    private const string Gone = "Lost appendix.pdf";

    [Fact(DisplayName = "#4857: an attachment's document is complete in its one create; no update follows")]
    public async Task TheCreate_HoldsEveryDetail()
    {
        var world = TwoAttachments();

        (await world.Worker.ProcessAsync(world.Message(world.Payload(selection: null)), CancellationToken.None)).IsSuccess.Should().BeTrue();

        world.Documents.Verify(
            d => d.UpdateDocumentAsync(It.IsAny<string>(), It.IsAny<UpdateDocumentRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        world.Created.Should().HaveCount(2).And.OnlyContain(c => c.SourceType == 659490004);
        world.Created[1].AttachmentDetails.Should().Be(new EmailAttachmentDetails
        {
            FileName = Other,
            FileSize = S.Second.Length,
            MimeType = "application/pdf",
            FileType = "pdf",
            DocumentType = 100000007,
            RelationshipType = 100000000,
            ParentFileName = "Status.eml",
            ParentGraphItemId = "item-eml",
            ParentMessageId = "<CAF0-145@mail.example.com>",
        });
    }

    [Theory(DisplayName = "#4857: an attachment's job that could not be queued is queued by the retry; nothing is saved twice")]
    [InlineData("profile", false)]
    [InlineData("index", false)]
    [InlineData("index throws", false)]
    [InlineData("profile", true)]
    [InlineData("index", true)]
    public async Task NotQueuedOnce_IsQueuedByTheRetry(string refused, bool attachmentsOnly)
    {
        var world = TwoAttachments();
        Refuse(world, refused, times: 1);
        var message = world.Message(world.Payload(attachmentsOnly ? [S.SameName, Other] : null, attachmentsOnly));

        var first = await world.Worker.ProcessAsync(message, CancellationToken.None);

        first.IsSuccess.Should().BeFalse();
        first.Retryable.Should().BeTrue();
        first.ErrorMessage.Should().NotContain(S.SameName, "a dead letter and the log carry no file name");
        world.JobUpdates.Should().NotContain(u => u.Status == Completed);
        ProfileJobs(world).Should().HaveCount(2, "one refused job stops no other");
        IndexJobs(world).Should().HaveCount(2);

        (await world.Worker.ProcessAsync(message with { Attempt = 2 }, CancellationToken.None)).IsSuccess.Should().BeTrue();

        world.JobUpdates[^1].Status.Should().Be(Completed);
        world.Created.Should().HaveCount(2);
        foreach (var child in world.Children())
        {
            // An add queues again only for the refused one; a first save for every saved attachment.
            var times = attachmentsOnly && child.FileName != S.SameName ? 1 : 2;
            ProfileJobs(world).Where(j => j.SubjectId == child.Id).Should().HaveCount(times)
                .And.OnlyContain(j => j.IdempotencyKey == ProfileJobs(world).First(p => p.SubjectId == child.Id).IdempotencyKey);
            IndexJobs(world).Where(r => r.DocumentId == child.Id).Should().HaveCount(times)
                .And.OnlyContain(r => r.DriveId == child.GraphDriveId && r.ItemId == child.GraphItemId && r.VersionDiscriminator == null);
        }
    }

    [Theory(DisplayName = "#4857: jobs that can never be queued end the save as Failed, naming the attachments as saved; sent again, it queues them")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NeverQueued_EndsFailed_AndCanBeSentAgain(bool attachmentsOnly)
    {
        var world = TwoAttachments();
        Refuse(world, "profile", times: int.MaxValue);
        var message = world.Message(world.Payload(attachmentsOnly ? [S.SameName, Other] : null, attachmentsOnly));
        (await world.Worker.ProcessAsync(message, CancellationToken.None)).Retryable.Should().BeTrue();

        var last = await world.Worker.ProcessAsync(message with { Attempt = message.MaxAttempts }, CancellationToken.None);

        last.IsSuccess.Should().BeFalse();
        last.Retryable.Should().BeFalse();
        last.ErrorMessage.Should().NotContain(Other);
        world.JobUpdates[^1].Status.Should().Be(Failed);
        world.JobUpdates[^1].ErrorMessage.Should().StartWith("Saved, but not").And.Contain(Other).And.Contain(S.SameName);

        Refuse(world, "profile", times: 0);
        (await world.Worker.ProcessAsync(message with { Attempt = message.MaxAttempts }, CancellationToken.None)).IsSuccess.Should().BeTrue();
        world.JobUpdates[^1].Status.Should().Be(Completed);
        world.Created.Should().HaveCount(2);
    }

    [Fact(DisplayName = "#4857: an index job skipped for a reason of its own is not a failure")]
    public async Task AnIndexJobThatDoesNotApply_IsNotRetried()
    {
        var world = TwoAttachments();
        world.Indexing.Setup(i => i.EnqueueAppOnlyIfApplicableAsync(It.IsAny<PostUploadIndexingRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(PostUploadIndexingResult.Skipped("NonIndexableContentType"));

        (await world.Worker.ProcessAsync(world.Message(world.Payload(selection: null)), CancellationToken.None)).IsSuccess.Should().BeTrue();
    }

    [Theory(DisplayName = "#4857: the retry of an add only queues jobs: what it did not create is reported, not created from the old message")]
    [InlineData(2, 1)]
    [InlineData(1, 2)] // its retry could not be sent, so the broker delivered the first message again
    [InlineData(1, 1)] // the same, dead-lettered in the end and sent again: it looks like a new message
    public async Task TheRetryOfAnAdd_CreatesNothing(int attempt, int delivery)
    {
        var world = TwoAttachments();
        Refuse(world, "profile", times: 1);
        world.Spe.Setup(s => s.UploadSmallAsync(It.IsAny<string>(), It.Is<string>(p => p.EndsWith(Other)), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Test: SPE could not store it."));
        var message = world.Message(world.Payload([S.SameName, Other], attachmentsOnly: true));
        (await world.Worker.ProcessAsync(message, CancellationToken.None)).Retryable.Should().BeTrue();
        world.Spe.Setup(s => s.UploadSmallAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string path, Stream content, CancellationToken _) => (Sprk.Bff.Api.Models.FileHandleDto?)world.Drive.Put(path, content));

        (await world.Worker.ProcessAsync(message with { Attempt = attempt, DeliveryCount = delivery }, CancellationToken.None))
            .IsSuccess.Should().BeTrue();

        world.Created.Should().ContainSingle();
        world.JobUpdates[^1].Stage.Should().Be("AttachmentsIncomplete");
        world.JobUpdates[^1].ErrorMessage.Should().Be($"Not added: {Other}");
    }

    [Fact(DisplayName = "#4857: the retry of an add needs neither the .eml nor the saved files, so neither can make it report a saved one")]
    public async Task TheRetryOfAnAdd_DoesNotReadTheEmail()
    {
        var world = TwoAttachments();
        Refuse(world, "profile", times: 1);
        var picks = new[] { S.First, S.Second }.Zip(new[] { S.SameName, Other })
            .Select(p => new SelectedAttachmentPayload { FileName = p.Second, ContentSha256 = EmlMimeParts.Sha256Hex(p.First) }).ToList();
        var message = world.Message(world.Payload([S.SameName, Other], attachmentsOnly: true, selectedAttachments: picks));
        (await world.Worker.ProcessAsync(message, CancellationToken.None)).Retryable.Should().BeTrue();
        world.Spe.Setup(s => s.DownloadFileAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Test: SPE read failed."));

        (await world.Worker.ProcessAsync(message with { Attempt = 2 }, CancellationToken.None)).IsSuccess.Should().BeTrue();

        world.JobUpdates[^1].Status.Should().Be(Completed);
    }

    [Fact(DisplayName = "#4857: an add whose earlier attempt never reached the create step still creates its attachments")]
    public async Task TheRetryOfAnAddThatDidNothing_Creates()
    {
        var world = TwoAttachments();

        var outcome = await world.Worker.ProcessAsync(
            world.Message(world.Payload([S.SameName, Other], attachmentsOnly: true)) with { Attempt = 2 }, CancellationToken.None);

        outcome.IsSuccess.Should().BeTrue();
        world.Created.Should().HaveCount(2);
        world.JobUpdates[^1].Status.Should().Be(Completed);
    }

    [Fact(DisplayName = "#4857: an add delivered again queues the jobs of its own saved attachments, not of the email's older ones")]
    public async Task AnAddDeliveredAgain_LeavesOlderAttachmentsAlone()
    {
        var world = TwoAttachments();
        world.SeedOldRuleChild(S.SameName, S.First);
        world.SeedOldRuleChild(Other, S.Second);

        (await world.Worker.ProcessAsync(
            world.Message(world.Payload([Other], attachmentsOnly: true)) with { DeliveryCount = 2 }, CancellationToken.None)).IsSuccess.Should().BeTrue();

        var own = world.Children().Single(c => c.FileName == Other).Id;
        ProfileJobs(world).Select(j => j.SubjectId).Should().Equal(own);
        IndexJobs(world).Select(r => r.DocumentId).Should().Equal(own);
    }

    [Fact(DisplayName = "#4857: a renamed attachment is indexed under its file name, which has the type")]
    public async Task ARenamedAttachment_IsIndexedUnderItsFileName()
    {
        var world = TwoAttachments();
        Refuse(world, "profile", times: 1);
        var message = world.Message(world.Payload(selection: null));
        await world.Worker.ProcessAsync(message, CancellationToken.None);
        world.Children()[0].Name = "Quarterly report";

        await world.Worker.ProcessAsync(message with { Attempt = 2 }, CancellationToken.None);

        IndexJobs(world).Should().OnlyContain(r => r.FileName == S.SameName || r.FileName == Other);
    }

    [Theory(DisplayName = "#4857: when a retry cannot read the saved attachments, it is not taken for done")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARetryThatCannotReadTheAttachments_IsRetried(bool attachmentsOnly)
    {
        var world = TwoAttachments();
        Refuse(world, "profile", times: 1);
        var message = world.Message(world.Payload(attachmentsOnly ? [S.SameName, Other] : null, attachmentsOnly));
        await world.Worker.ProcessAsync(message, CancellationToken.None);
        world.Documents.Setup(d => d.GetDocumentsByParentAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("Test: Dataverse did not answer."));
        world.Documents.Setup(d => d.GetDocumentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("Test: Dataverse did not answer."));

        (await world.Worker.ProcessAsync(message with { Attempt = 2 }, CancellationToken.None)).Retryable.Should().BeTrue();
        (await world.Worker.ProcessAsync(message with { Attempt = 3 }, CancellationToken.None)).IsSuccess.Should().BeFalse();

        world.JobUpdates.Should().NotContain(u => u.Status == Completed);
        world.JobUpdates[^1].Status.Should().Be(Failed);
    }

    // ── A ticked attachment the stored .eml does not hold ──────────────────────────────────────────────────────────

    [Theory(DisplayName = "#4857: a ticked attachment that came without its content ends the job Failed with its name, at once; the rest is saved")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATickedAttachmentWithoutContent_EndsFailed_WithoutARetry(bool byPick)
    {
        var world = new S.World(S.Attachment("a1", S.SameName, S.First), S.Attachment("a2", Gone, []));
        var names = new List<string> { S.SameName, Gone };
        var message = world.Message(WithAi(world.Payload(
            names, selectedAttachments: byPick ? names.Select(n => new SelectedAttachmentPayload { FileName = n }).ToList() : null)));

        var outcome = await world.Worker.ProcessAsync(message, CancellationToken.None);

        outcome.IsSuccess.Should().BeTrue("nothing is left to do, so the message is not dead-lettered");
        world.JobUpdates[^1].Status.Should().Be(Failed);
        world.JobUpdates[^1].ErrorMessage.Should().Be($"Not added: {Gone}");
        world.Children().Select(c => c.FileName).Should().Equal(S.SameName);
        ProfileJobs(world).Should().Contain(j => j.SubjectId == S.EmlDocumentId.ToString(), "the email's own work is done");

        var updates = world.JobUpdates.Count;
        (await world.Worker.ProcessAsync(message, CancellationToken.None)).IsSuccess.Should().BeTrue();
        world.JobUpdates.Should().HaveCount(updates, "the message is done");
    }

    [Fact(DisplayName = "#4857: an email stored with no attachment at all still names the ticked one")]
    public async Task TheOnlyAttachmentWithoutContent_EndsFailed()
    {
        var world = new S.World(S.Attachment("a2", Gone, []));

        await world.Worker.ProcessAsync(world.Message(world.Payload([Gone])), CancellationToken.None);

        world.JobUpdates[^1].Status.Should().Be(Failed);
        world.JobUpdates[^1].ErrorMessage.Should().Contain(Gone);
    }

    [Theory(DisplayName = "#4857: of two ticked attachments of one name, the one without content is reported; the other is saved")]
    [InlineData("a2", "a1", "a2")]
    [InlineData("unknown", "a1", "unknown")]
    [InlineData("a2", "a2")]
    public async Task OneOfTwoOfOneNameWithoutContent_IsReported(string lost, params string[] ticked)
    {
        var world = new S.World(S.Attachment("a1", S.SameName, S.First), S.Attachment("a2", S.SameName, []));
        var email = EmailAttachmentAddPlanner.WithSelectionResolved(world.EmailMetadata with
        {
            SelectedAttachments = ticked.Select(id => new SelectedAttachmentReference { AttachmentId = id, FileName = S.SameName }).ToList(),
        });
        email.SelectedWithoutContent.Should().Equal([S.SameName], $"{lost} selects nothing");
        var payload = JsonSerializer.SerializeToNode(
            world.Payload(null, selectedAttachments: EmailAttachmentAddPlanner.ResolveRequestPicks(email)))!.AsObject();
        payload["EmailMetadata"]!["SelectedWithoutContent"] = JsonSerializer.SerializeToNode(email.SelectedWithoutContent);

        (await world.Worker.ProcessAsync(world.Message(JsonSerializer.SerializeToElement(payload)), CancellationToken.None))
            .IsSuccess.Should().BeTrue();

        world.Created.Should().HaveCount(ticked.Contains("a1") ? 1 : 0, "never another file of the same name");
        world.JobUpdates[^1].Status.Should().Be(Failed);
        world.JobUpdates[^1].ErrorMessage.Should().Be($"Not added: {S.SameName}");
    }

    [Fact(DisplayName = "#4857: a ticked attachment of a repeated name whose bytes the stored email does not have is reported")]
    public async Task APickNoPartHas_IsReported()
    {
        var world = new S.World(S.Attachment("a1", S.SameName, S.First), S.Attachment("a2", S.SameName, S.Second));
        var picks = new List<SelectedAttachmentPayload>
        {
            new() { FileName = S.SameName, ContentSha256 = EmlMimeParts.Sha256Hex(S.First) },
            new() { FileName = S.SameName, ContentSha256 = EmlMimeParts.Sha256Hex([1, 2, 3]) },
        };

        await world.Worker.ProcessAsync(world.Message(world.Payload(null, selectedAttachments: picks)), CancellationToken.None);

        world.Created.Should().ContainSingle();
        world.JobUpdates[^1].ErrorMessage.Should().Be($"Not added: {S.SameName}");
    }

    [Theory(DisplayName = "#4857: a name ticked more often than the email holds it is not in it; one it holds is")]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void PickedMoreOftenThanHeld(int times, bool lost)
    {
        var part = new EmailAttachmentInfo { AttachmentId = Guid.NewGuid(), FileName = S.SameName, MimeType = "application/pdf" };

        EmailAttachmentAddPlanner.NamesNotIn([part], Enumerable.Repeat(S.SameName, times)).Should().HaveCount(lost ? 1 : 0);
    }

    [Fact(DisplayName = "#4857: with another attachment that can still be saved, the job is retried and then names only the lost one")]
    public async Task TogetherWithAFailedOne_IsRetriedForThatOne()
    {
        var world = new S.World(S.Attachment("a1", S.SameName, S.First), S.Attachment("a2", Gone, []));
        var fail = true;
        world.Spe.Setup(s => s.UploadSmallAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string path, Stream content, CancellationToken _) =>
                fail ? throw new IOException("Test: SPE could not store it.") : (Sprk.Bff.Api.Models.FileHandleDto?)world.Drive.Put(path, content));
        var message = world.Message(world.Payload([S.SameName, Gone]));

        (await world.Worker.ProcessAsync(message, CancellationToken.None)).Retryable.Should().BeTrue();
        fail = false;
        (await world.Worker.ProcessAsync(message with { Attempt = 2 }, CancellationToken.None)).IsSuccess.Should().BeTrue();

        world.Created.Should().ContainSingle();
        world.JobUpdates[^1].ErrorMessage.Should().Be($"Not added: {Gone}");
    }

    [Fact(DisplayName = "#4857: when the email's own job is refused too, the message is retried before it ends")]
    public async Task WithTheEmailsOwnJobRefused_IsRetried()
    {
        var world = new S.World(S.Attachment("a1", S.SameName, S.First), S.Attachment("a2", Gone, []));
        var left = 1;
        world.Submissions.Setup(j => j.SubmitJobAsync(It.Is<JobContract>(c => c.SubjectId == S.EmlDocumentId.ToString()), It.IsAny<CancellationToken>()))
            .Returns(() => left-- > 0 ? Task.FromException(new TimeoutException("Test: the queue did not answer.")) : Task.CompletedTask);
        var message = world.Message(WithAi(world.Payload([S.SameName, Gone])));

        (await world.Worker.ProcessAsync(message, CancellationToken.None)).Retryable.Should().BeTrue();
        (await world.Worker.ProcessAsync(message with { Attempt = 2 }, CancellationToken.None)).IsSuccess.Should().BeTrue();

        world.JobUpdates[^1].Status.Should().Be(Failed);
        world.JobUpdates[^1].ErrorMessage.Should().Contain(Gone);
        ProfileJobs(world).Count(j => j.SubjectId == S.EmlDocumentId.ToString()).Should().Be(2);
    }

    [Fact(DisplayName = "#4857: a ticked file the email holds but a save never makes a document of is no failure, as before")]
    public async Task AFilteredAttachment_IsNotReportedAsLost()
    {
        const string calendar = "invite.ics";
        var world = new S.World(S.Attachment("a1", S.SameName, S.First), S.Attachment("a2", calendar, S.Second, "text/calendar"));

        (await world.Worker.ProcessAsync(world.Message(world.Payload([S.SameName, calendar])), CancellationToken.None)).IsSuccess.Should().BeTrue();

        world.JobUpdates[^1].Status.Should().Be(Completed);
        world.Created.Should().ContainSingle("the filter drops the calendar file");
    }

    private static S.World TwoAttachments() =>
        new(S.Attachment("a1", S.SameName, S.First), S.Attachment("a2", Other, S.Second));

    private static JsonElement WithAi(JsonElement payload)
    {
        var node = JsonSerializer.SerializeToNode(payload)!.AsObject();
        node["TriggerAiProcessing"] = true;
        return JsonSerializer.SerializeToElement(node);
    }

    /// <summary>The queue refuses an attachment's job the next <paramref name="times"/> times, and takes it after that.</summary>
    private static void Refuse(S.World world, string job, int times)
    {
        var left = times;
        if (job == "profile")
        {
            world.Submissions.Setup(j => j.SubmitJobAsync(It.Is<JobContract>(c => c.SubjectId != S.EmlDocumentId.ToString()), It.IsAny<CancellationToken>()))
                .Returns(() => left-- > 0 ? Task.FromException(new TimeoutException("Test: the queue did not answer.")) : Task.CompletedTask);
        }
        else
        {
            world.Indexing.Setup(i => i.EnqueueAppOnlyIfApplicableAsync(It.IsAny<PostUploadIndexingRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => left-- <= 0 ? PostUploadIndexingResult.Submitted(Guid.NewGuid())
                    : job == "index" ? PostUploadIndexingResult.Failed("TimeoutException")
                    : throw new TimeoutException("Test: the queue did not answer."));
        }
    }

    private static List<JobContract> ProfileJobs(S.World world) =>
        world.Submissions.Invocations.Select(i => i.Arguments[0]).OfType<JobContract>().ToList();

    private static List<PostUploadIndexingRequest> IndexJobs(S.World world) =>
        world.Indexing.Invocations.Select(i => i.Arguments[0]).OfType<PostUploadIndexingRequest>().ToList();
}
