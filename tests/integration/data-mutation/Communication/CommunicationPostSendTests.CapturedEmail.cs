using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Engine.Rungs;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using JobStatus = Sprk.Bff.Api.Services.Jobs.JobStatus;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// spaarkeai-word-add-in-r1 task 165: an email saved from Outlook is answered without waiting for its enrichment (about 10 s of AI). The
/// REAL <see cref="EmailUploadCaptureService"/> queues it, and the REAL <see cref="CommunicationPostSendJobHandler"/> runs it once, with
/// the inputs the save used to pass, over the row the save wrote.
/// </summary>
public partial class CommunicationPostSendTests
{
    private const string CapturedHtml = "<html><body><p>Please <b>file</b> this.</p><p>Thanks,&nbsp;Jane</p></body></html>";

    private sealed record Saved(EmailUploadCaptureService Capture, ListLogger<EmailUploadCaptureService> Log);

    /// <summary>The real capture over the harness's stateful Dataverse, queue and idempotency cache.</summary>
    private static Saved CaptureOver(Harness h, Func<CancellationToken, Task>? submit = null, bool alreadyCaptured = false)
    {
        var dv = new Mock<IDataverseService>();
        dv.Setup(d => d.CreateCommunicationRaceProofAsync(It.IsAny<Entity>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns(async (Entity e, string? _, CancellationToken ct) => (await h.Entities.Object.CreateAsync(e, ct), alreadyCaptured));

        var associations = new IncomingAssociationResolver(
            new IAssociationRung[] { new ExplicitReferenceRung(dv.Object), new ThreadContinuityRung(dv.Object), new ParticipantCorrelationRung(dv.Object) },
            dv.Object, dv.Object, AssociationTestSupport.Mapper(), CoreAncestorResolverFixtures.Inert(), new RecordOwnershipResolverDouble(),
            NullLogger<IncomingAssociationResolver>.Instance);

        // What the BFF's scope serves the handler, for the fallback that runs the job's work in the save.
        var scope = new ServiceCollection()
            .AddLogging()
            .AddSingleton(h.Sut)
            .AddSingleton(h.Entities.Object)
            .AddSingleton(h.Enrichment.Object)
            .AddSingleton(h.Cache)
            .AddSingleton(new NotificationService(h.Entities.Object, NullLogger<NotificationService>.Instance))
            .AddSingleton<CallerRecordAccessProbe>(h.Probe)
            .AddSingleton<ILogger<CommunicationPostSendJobHandler>>(h.HandlerLog)
            .BuildServiceProvider();

        var log = new ListLogger<EmailUploadCaptureService>();
        return new Saved(
            new EmailUploadCaptureService(
                dv.Object, associations, BuildJobQueue(h.Jobs, submit), scope.GetRequiredService<IServiceScopeFactory>(),
                new RecordOwnershipResolverDouble(), log),
            log);
    }

    private static SaveRequest SavedEmail(string? body = CapturedHtml, bool isHtml = true) => new()
    {
        ContentType = SaveContentType.Email,
        Email = new EmailMetadata
        {
            Subject = "Re: Acme acquisition",
            SenderEmail = "jane@external.com",
            InternetMessageId = "<task165@external.com>",
            Body = body,
            IsBodyHtml = isHtml,
        },
    };

    private static List<(CommunicationDirection Direction, NormalizedMessage Message, Guid? ArchiveId, CancellationToken Token)> Enrichments(Harness h) =>
        h.Enrichment.Invocations
            .Where(i => i.Method.Name == nameof(ICommunicationEnrichmentService.EnrichAsync))
            .Select(i => ((CommunicationDirection)i.Arguments[1], (NormalizedMessage)i.Arguments[2], (Guid?)i.Arguments[3],
                (CancellationToken)i.Arguments[^1]))
            .ToList();

    [Fact]
    public async Task SavedEmail_TheSaveRunsNoEnrichment_AndQueuesOneJob_WithIdsAndFlagsOnly()
    {
        var h = Build();

        var id = await CaptureOver(h).Capture.CaptureAsync(SavedEmail(), "user-1", CancellationToken.None);

        h.EnrichCalls.Should().Be(0, "the save answers without waiting for the AI steps");
        var job = h.PostSendJobs.Should().ContainSingle().Subject;
        job.IdempotencyKey.Should().Be(CommunicationPostSendJobHandler.KeyFor(id!.Value));
        job.Payload!.RootElement.GetProperty("CommunicationId").GetGuid().Should().Be(id.Value);
        job.Payload.RootElement.GetRawText().Should().NotContainAny("Acme", "Please", "jane@external.com", "task165@");
    }

    [Fact]
    public async Task SavedEmail_ReconciledToAnExistingCommunication_QueuesNothing_AndEnrichesNothing()
    {
        var h = Build();

        var id = await CaptureOver(h, alreadyCaptured: true).Capture.CaptureAsync(SavedEmail(), "user-1", CancellationToken.None);

        id.Should().NotBeNull();
        h.Jobs.Should().BeEmpty("the canonical communication was enriched when it was first captured");
        h.EnrichCalls.Should().Be(0);
    }

    [Theory]
    [InlineData(CapturedHtml, true)]
    [InlineData("Please file this.\r\nThanks, Jane", false)]
    public async Task SavedEmail_TheJobEnrichesOnce_AsIncoming_WithTheTextTheSaveBuilt_AndDoesNothingElse(string body, bool isHtml)
    {
        var h = Build();
        await CaptureOver(h).Capture.CaptureAsync(SavedEmail(body, isHtml), "user-1", CancellationToken.None);
        var handler = h.Handler();

        var outcome = await handler.ProcessAsync(h.PostSendJobs.Single(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        var run = Enrichments(h).Should().ContainSingle().Subject;
        run.Direction.Should().Be(CommunicationDirection.Incoming);
        run.ArchiveId.Should().BeNull("the Office finalization job indexes the .eml");
        run.Message.Subject.Should().Be("Re: Acme acquisition");
        run.Message.From.Should().Be("jane@external.com");
        run.Message.BodyText.Should().Be(isHtml ? GraphMessageNormalizer.HtmlToPlainText(body) : body);
        run.Message.BodyText.Should().Contain("file").And.NotContain("<b>");

        h.ThreadCalls.Should().BeEmpty("the save threads the email itself");
        h.UploadPaths.Should().BeEmpty();
        h.ParticipantRows.Should().BeEmpty();
        handler.Arrived.Should().Be(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the cache lost its markers: the review row is the durable evidence
    public async Task SavedEmail_ARedeliveredJob_EnrichesNothingAgain(bool cacheLost)
    {
        var h = Build();
        await CaptureOver(h).Capture.CaptureAsync(SavedEmail(), "user-1", CancellationToken.None);
        var job = h.PostSendJobs.Single();
        await h.Handler().ProcessAsync(job, CancellationToken.None);
        if (cacheLost) h.Idempotency.Forget();

        var again = await h.Handler().ProcessAsync(job, CancellationToken.None);

        again.Status.Should().Be(JobStatus.Completed);
        h.EnrichCalls.Should().Be(1, "a second run could create a second task, proposal or notification");
    }

    [Theory]
    [InlineData("throws")]
    [InlineData("hangs")]
    public async Task SavedEmail_TheQueueFails_TheSaveSucceeds_AndItsEnrichmentRunsOnce_AndALateJobIsANoOp(string queue)
    {
        var h = Build();
        var saved = CaptureOver(h, queue == "throws"
            ? _ => throw new InvalidOperationException("Service Bus is down")
            : ct => Task.Delay(Timeout.Infinite, ct));

        var id = await saved.Capture.CaptureAsync(SavedEmail(), "user-1", CancellationToken.None);

        id.Should().NotBeNull();
        h.PostSendJobs.Should().BeEmpty();
        Enrichments(h).Should().ContainSingle().Which.Direction.Should().Be(CommunicationDirection.Incoming);
        saved.Log.At(LogLevel.Warning).Should().ContainSingle(l => l.Contains(id!.Value.ToString()) && l.Contains("could not be queued"));

        var late = CommunicationPostSendJobHandler.CreateJob(
            new CommunicationPostSendPayload(id!.Value, null, Archive: false, Enrich: true, CreateThreadPrivate: false, CapturedIncoming: true), "late");
        (await h.Handler().ProcessAsync(late, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);
        h.EnrichCalls.Should().Be(1);
    }

    [Fact]
    public async Task SavedEmail_TheQueueFails_AndTheWorkCannotRunEither_TheSaveSucceeds_AndAnErrorNamesTheEmail()
    {
        var h = Build();
        h.RowReadFault = new TimeoutException("Dataverse did not answer");

        var id = await CaptureOver(h, _ => throw new InvalidOperationException("Service Bus is down"))
            .Capture.CaptureAsync(SavedEmail(), "user-1", CancellationToken.None);

        id.Should().NotBeNull();
        h.HandlerLog.At(LogLevel.Error).Should().ContainSingle().Which.Should().Contain(id!.Value.ToString());
    }

    [Fact]
    public async Task SavedEmail_AFaultBeforeEnrichmentStarts_RetriesTheJob_WhichThenEnrichesOnce()
    {
        var h = Build();
        await CaptureOver(h).Capture.CaptureAsync(SavedEmail(), "user-1", CancellationToken.None);
        var job = h.PostSendJobs.Single();
        h.ReviewQueryFault = new TimeoutException("Dataverse did not answer");

        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Failed, "nothing ran, so a retry is safe");
        h.EnrichCalls.Should().Be(0);

        h.ReviewQueryFault = null;
        (await h.Handler().ProcessAsync(job, CancellationToken.None)).Status.Should().Be(JobStatus.Completed);
        h.EnrichCalls.Should().Be(1);
    }

    [Fact]
    public async Task SavedEmail_AFaultInsideEnrichment_IsNotRetried_SoNoStepRunsTwice()
    {
        var h = Build();
        await CaptureOver(h).Capture.CaptureAsync(SavedEmail(), "user-1", CancellationToken.None);
        h.Enrichment.Setup(e => e.EnrichAsync(It.IsAny<Guid>(), It.IsAny<CommunicationDirection>(), It.IsAny<NormalizedMessage>(), It.IsAny<Guid?>(),
                It.IsAny<Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("a step failed part way"));

        (await h.Handler().ProcessAsync(h.PostSendJobs.Single(), CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        h.EnrichCalls.Should().Be(1);
        h.HandlerLog.At(LogLevel.Warning).Should().ContainSingle();
    }

    [Fact]
    public async Task SavedEmail_TheHostStopsWhileEnriching_TheStepsAreNotCancelled()
    {
        var h = Build();
        await CaptureOver(h).Capture.CaptureAsync(SavedEmail(), "user-1", CancellationToken.None);
        using var host = new CancellationTokenSource();

        await h.Handler().ProcessAsync(h.PostSendJobs.Single(), host.Token);

        Enrichments(h).Should().ContainSingle().Which.Token.CanBeCanceled.Should().BeFalse(
            "enrichment's steps swallow a cancellation, so a stopped run would be marked done with steps missing");
    }
}
