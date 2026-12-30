using System.Text.Json;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Moq;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Workers.Office.Messages;
using Xunit;
using S = Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeFinalization.UploadFinalizationSameNameAttachmentsTests;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeFinalization;

/// <summary>
/// #4916: a save whose profile or index job could not be queued is retried until both are, and is not taken for done before that.
/// Before, the retry found the processed mark and skipped them, and a refused index job was not noticed at all.
/// </summary>
public class UploadFinalizationAiJobsNotQueuedTests
{
    private const int Completed = 2;
    private const int Failed = 3;
    private const string Other = "Acme settlement.pdf";

    [Theory(DisplayName = "#4916: a profile or index job that could not be queued is queued by the retry; nothing is saved twice")]
    [InlineData("profile")]
    [InlineData("index")]
    public async Task NotQueuedOnce_IsQueuedByTheRetry(string refused)
    {
        var (world, message) = Save();
        Refuse(world, refused, times: 1);

        var first = await world.Worker.ProcessAsync(message, CancellationToken.None);

        first.IsSuccess.Should().BeFalse();
        first.Retryable.Should().BeTrue();
        world.JobUpdates.Should().NotContain(u => u.Status == Completed);

        var second = await world.Worker.ProcessAsync(message with { Attempt = 2 }, CancellationToken.None);

        second.IsSuccess.Should().BeTrue(second.ErrorMessage);
        world.JobUpdates[^1].Status.Should().Be(Completed);
        ProfileJobs(world).Should().HaveCount(2).And.OnlyContain(j => j.IdempotencyKey == ProfileJobs(world)[0].IdempotencyKey);
        IndexJobs(world).Should().Be(refused == "index" ? 2 : 1);
        world.Created.Should().HaveCount(2, "the attachments are saved once");
        Artifacts(world).Should().Be(1);

        // Done: the same message again does nothing.
        (await world.Worker.ProcessAsync(message with { Attempt = 2 }, CancellationToken.None)).IsSuccess.Should().BeTrue();
        ProfileJobs(world).Should().HaveCount(2);
    }

    [Theory(DisplayName = "#4916: jobs that can never be queued end the save as Failed, saying the document is saved; sent again, it queues them")]
    [InlineData("profile", "AI profile")]
    [InlineData("index", "search indexing")]
    public async Task NeverQueued_EndsFailed_AndCanBeSentAgain(string refused, string named)
    {
        var (world, message) = Save();
        Refuse(world, refused, times: int.MaxValue);
        for (var attempt = 1; attempt < message.MaxAttempts; attempt++)
        {
            (await world.Worker.ProcessAsync(message with { Attempt = attempt }, CancellationToken.None)).Retryable.Should().BeTrue();
        }

        var last = await world.Worker.ProcessAsync(message with { Attempt = message.MaxAttempts }, CancellationToken.None);

        last.IsSuccess.Should().BeFalse();
        last.Retryable.Should().BeFalse("the message is then dead-lettered");
        world.JobUpdates[^1].Status.Should().Be(Failed);
        world.JobUpdates[^1].ErrorMessage.Should().Contain("The document is saved").And.Contain(named);

        Refuse(world, refused, times: 0);
        (await world.Worker.ProcessAsync(message with { Attempt = message.MaxAttempts }, CancellationToken.None)).IsSuccess.Should().BeTrue();
        world.JobUpdates[^1].Status.Should().Be(Completed);
        world.Created.Should().HaveCount(2);
        Artifacts(world).Should().Be(1);
    }

    [Fact(DisplayName = "#4916: when the attachments were not saved either, the job still ends Failed with their names")]
    public async Task AttachmentsNotSavedEither_KeepsTheirNames()
    {
        var (world, message) = Save();
        world.Spe.Setup(s => s.UploadSmallAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Test: SPE could not store it."));
        Refuse(world, "profile", times: int.MaxValue);

        var last = await world.Worker.ProcessAsync(message with { Attempt = message.MaxAttempts }, CancellationToken.None);

        last.IsSuccess.Should().BeFalse();
        world.JobUpdates[^1].Status.Should().Be(Failed);
        world.JobUpdates[^1].ErrorMessage.Should().Contain(Other).And.Contain(S.SameName);
    }

    [Fact(DisplayName = "#4916: an index job skipped for a reason of its own is not a failure")]
    public async Task AnIndexJobThatDoesNotApply_IsNotRetried()
    {
        var (world, message) = Save();
        world.Indexing.Setup(i => i.EnqueueAppOnlyIfApplicableAsync(It.IsAny<PostUploadIndexingRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(PostUploadIndexingResult.Skipped("FeatureFlagDisabled"));

        (await world.Worker.ProcessAsync(message, CancellationToken.None)).IsSuccess.Should().BeTrue();

        world.JobUpdates[^1].Status.Should().Be(Completed);
    }

    [Theory(DisplayName = "#4916: when the retry cannot be sent either, the message goes back to the queue instead of the dead letters")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheRetryItself_CannotBeSent_TheBrokerDeliversAgain(bool retrySent)
    {
        var (world, message) = Save();
        Refuse(world, "profile", times: 1);
        var sender = new Mock<ServiceBusSender>();
        sender.Setup(s => s.SendMessageAsync(It.IsAny<ServiceBusMessage>(), It.IsAny<CancellationToken>()))
            .Returns(() => retrySent ? Task.CompletedTask : Task.FromException(new ServiceBusException("Test: down.", ServiceBusFailureReason.ServiceBusy)));
        world.ServiceBus.Setup(c => c.CreateSender(It.IsAny<string>())).Returns(sender.Object);

        // The wait before a retry is 5 seconds times 2 to the power of the attempt: a few milliseconds here.
        var first = await DeliverAsync(world, message with { Attempt = -9 }, deliveryCount: 1);

        first.Should().Equal(retrySent ? "CompleteMessageAsync" : "AbandonMessageAsync");
        world.JobUpdates.Should().NotContain(u => u.Status == Failed);
        if (!retrySent)
        {
            (await DeliverAsync(world, message with { Attempt = -9 }, deliveryCount: 2)).Should().Equal("CompleteMessageAsync");
            ProfileJobs(world).Should().HaveCount(2);
            world.JobUpdates[^1].Status.Should().Be(Completed);
            world.Created.Should().HaveCount(2);
            Artifacts(world).Should().Be(1);
        }
    }

    [Fact(DisplayName = "#4916: when neither the jobs nor the retry can ever be sent, the job ends Failed before the broker gives up")]
    public async Task TheRetryItself_CanNeverBeSent_EndsFailed()
    {
        var (world, message) = Save();
        Refuse(world, "profile", times: int.MaxValue);
        var sender = new Mock<ServiceBusSender>();
        sender.Setup(s => s.SendMessageAsync(It.IsAny<ServiceBusMessage>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ServiceBusException("Test: down.", ServiceBusFailureReason.ServiceBusy));
        world.ServiceBus.Setup(c => c.CreateSender(It.IsAny<string>())).Returns(sender.Object);

        for (var delivery = 1; delivery < 8; delivery++)
        {
            (await DeliverAsync(world, message with { Attempt = -9 }, delivery)).Should().Equal("AbandonMessageAsync");
        }

        world.JobUpdates.Should().NotContain(u => u.Status == Failed);
        (await DeliverAsync(world, message with { Attempt = -9 }, deliveryCount: 8)).Should().Equal("DeadLetterMessageAsync");
        world.JobUpdates[^1].Status.Should().Be(Failed);
        world.JobUpdates[^1].ErrorMessage.Should().Contain("The document is saved");
    }

    /// <summary>What the worker did with one delivery of <paramref name="message"/>.</summary>
    private static async Task<List<string>> DeliverAsync(S.World world, OfficeJobMessage message, int deliveryCount)
    {
        var receiver = new Mock<ServiceBusReceiver>();
        var received = ServiceBusModelFactory.ServiceBusReceivedMessage(
            BinaryData.FromString(JsonSerializer.Serialize(message, new JsonSerializerOptions(JsonSerializerDefaults.Web))),
            messageId: "test", deliveryCount: deliveryCount);
        await world.Worker.ProcessMessageAsync(new ProcessMessageEventArgs(received, receiver.Object, CancellationToken.None));
        return receiver.Invocations.Select(i => i.Method.Name).Where(n => n.EndsWith("MessageAsync", StringComparison.Ordinal)).ToList();
    }

    private static (S.World World, OfficeJobMessage Message) Save()
    {
        var world = new S.World(S.Attachment("a1", S.SameName, S.First), S.Attachment("a2", Other, S.Second));
        var payload = JsonSerializer.SerializeToNode(world.Payload(selection: null))!.AsObject();
        payload["TriggerAiProcessing"] = true;
        payload["AiOptions"] = JsonSerializer.SerializeToNode(new { ProfileSummary = true, RagIndex = true });
        return (world, world.Message(JsonSerializer.SerializeToElement(payload)));
    }

    /// <summary>The queue refuses the email's own job the next <paramref name="times"/> times, and takes it after that.</summary>
    private static void Refuse(S.World world, string job, int times)
    {
        var left = times;
        if (job == "profile")
        {
            world.Submissions.Setup(j => j.SubmitJobAsync(It.Is<JobContract>(c => c.SubjectId == S.EmlDocumentId.ToString()), It.IsAny<CancellationToken>()))
                .Returns(() => left-- > 0 ? Task.FromException(new TimeoutException("Test: the queue did not answer.")) : Task.CompletedTask);
        }
        else
        {
            world.Indexing.Setup(i => i.EnqueueAppOnlyIfApplicableAsync(OfTheEmail(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => left-- > 0 ? PostUploadIndexingResult.Failed("TimeoutException") : PostUploadIndexingResult.Submitted(Guid.NewGuid()));
        }
    }

    private static PostUploadIndexingRequest OfTheEmail() =>
        It.Is<PostUploadIndexingRequest>(r => r.DocumentId == S.EmlDocumentId.ToString());

    private static List<JobContract> ProfileJobs(S.World world) => world.Submissions.Invocations
        .Select(i => i.Arguments[0]).OfType<JobContract>().Where(c => c.SubjectId == S.EmlDocumentId.ToString()).ToList();

    private static int IndexJobs(S.World world) => world.Indexing.Invocations
        .Count(i => i.Arguments[0] is PostUploadIndexingRequest r && r.DocumentId == S.EmlDocumentId.ToString());

    private static int Artifacts(S.World world) => world.Jobs.Invocations.Count(i => i.Method.Name == "CreateEmailArtifactAsync");
}
