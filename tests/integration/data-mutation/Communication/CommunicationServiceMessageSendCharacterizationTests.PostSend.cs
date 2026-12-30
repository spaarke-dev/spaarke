using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Communication;

/// <summary>
/// #4504: a Message sent through <c>POST /api/communications/send</c> answers once it is stored, in its conversation and readable. Its
/// enrichment, the Direct grant of the rows enrichment wrote, and communication-arrived run in the queued
/// <see cref="CommunicationPostSendJobHandler"/>, or in the request when the job cannot be queued. A send that does not ask for it
/// (<see cref="SendCommunicationRequest.DeferPostSend"/>) is the order pinned in the other part of this class.
/// </summary>
public partial class CommunicationServiceMessageSendCharacterizationTests
{
    private readonly List<JobContract> _jobs = new();
    private readonly List<ThreadAssignment> _grants = new();
    private readonly List<(NormalizedMessage Message, CommunicationDirection Direction)> _jobEnrichments = new();
    private readonly LockRedis _lockRedis = new();
    private IIdempotencyService? _cacheOverLockRedis;
    private IIdempotencyService _cache => _cacheOverLockRedis ??= _lockRedis.NewInstance();

    private CommunicationService DeferringService(Func<CancellationToken, Task>? submit = null)
    {
        _directAccess
            .Setup(d => d.GrantMessageAccessAsync(It.IsAny<Guid>(), It.IsAny<ThreadAssignment>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, ThreadAssignment, CancellationToken>((_, assignment, _) =>
            {
                _events.Add("grant");
                _grants.Add(assignment);
                assignment.JoinReaders?.Decide(_joinReaders);
            })
            .Returns(Task.CompletedTask);
        _enrichment
            .Setup(e => e.EnrichAsync(
                It.IsAny<Guid>(), It.IsAny<CommunicationDirection>(), It.IsAny<NormalizedMessage>(), It.IsAny<Guid?>(),
                It.IsAny<Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache?>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, CommunicationDirection direction, NormalizedMessage message, Guid? _,
                Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache? _, CancellationToken _) =>
            {
                _events.Add("enrich");
                _jobEnrichments.Add((message, direction));
            })
            .Returns(Task.CompletedTask);
        _entities
            .Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_emailreviewlog"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());

        var step = new DirectMessageOwnerStep(
            _directAccess.Object, _entities.Object, DirectMessageOwnerTeamDouble.Unconfigured(), _stepLog, recordShares: _shares.Object);
        return Service(
            RealResolver(), identities: Directory(), ownerStep: step, arrived: ArrivedProducer(),
            scopeFactory: new ServiceCollection().AddSingleton(_cache).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            jobs: CommunicationPostSendTests.BuildJobQueue(_jobs, submit));
    }

    private Task<JobOutcome> RunJobAsync(CommunicationService service, JobContract job, CancellationToken host = default)
    {
        static T Unused<T>() => (T)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(T));
        // The payload crosses the queue as JSON, so what the job reads is what survives that.
        return new CommunicationPostSendJobHandler(
            service, _entities.Object, _enrichment.Object, _cache, Unused<NotificationService>(), Unused<CallerRecordAccessProbe>(),
            Unused<IncomingAssociationResolver>(), NullLogger<CommunicationPostSendJobHandler>.Instance, ArrivedProducer())
            .ProcessAsync(job, host);
    }

    /// <summary>The stored row, as the job reads it back.</summary>
    private void TheRowIsAsCreated()
    {
        var row = new Entity("sprk_communication", MessageId);
        foreach (var attribute in _created.Single(e => e.LogicalName == "sprk_communication").Attributes)
            row[attribute.Key] = attribute.Value;
        _messageRow = row;
    }

    [Fact]
    public async Task DeferredMessage_AnswersBeforeItsEnrichmentAndNotification_WhichTheJobRunsOnce()
    {
        _threadShares = new() { UserShare(Other), UserShare(AppUser) }; // three people: no pair, so the join decides the readers
        _joinReaders = [Sender, Other];
        var service = DeferringService();

        var response = await service.SendAsync(
            MessageTo(OtherAddress) with { ThreadId = DirectThread, Subject = null!, DeferPostSend = true }, Caller(), CancellationToken.None);

        response.CommunicationId.Should().Be(MessageId);
        response.Status.Should().Be(CommunicationStatus.Send);
        _events.Should().Equal("prepare", "send", "create:sprk_communication", "file:thread", "grant", "ownDirect",
            "grant"); // the Direct team does not own it here, so its own grant is repeated before the answer
        var job = _jobs.Should().ContainSingle().Which;
        job.JobType.Should().Be(CommunicationPostSendJobHandler.JobTypeName);

        TheRowIsAsCreated();
        _events.Clear();
        _joinReaders = [AppUser]; // the thread's people changed since: the join's decision stands
        (await RunJobAsync(service, job)).Status.Should().Be(JobStatus.Completed);

        _events.Should().Equal("enrich", "grant", "arrived");
        var grant = _grants[^1];
        grant.Should().Be(ThreadAssignment.Direct(DirectThread));
        grant.JoinReaders!.Decided.Should().BeTrue();
        grant.JoinReaders.Users.Should().Equal(Sender, Other);
        grant.ReadersSettled.Should().BeTrue("the job adds no reader");
        _grants.SkipLast(1).Should().OnlyContain(g => !g.ReadersSettled, "the request's grants decide them");
        var (message, direction) = _jobEnrichments.Should().ContainSingle().Which;
        direction.Should().Be(CommunicationDirection.Outgoing);
        message.Subject.Should().BeNull("the send's own envelope had no subject; the row holds a placeholder");
        message.BodyText.Should().Be("hello");
        message.From.Should().Be(SenderAddress);
        message.To.Should().Equal(OtherAddress);

        _events.Clear();
        (await RunJobAsync(service, job)).Status.Should().Be(JobStatus.Completed);
        _events.Should().BeEmpty("a redelivered job does nothing again");
    }

    [Fact]
    public async Task DeferredMessage_WhoseJobsLockCannotBeAskedFor_IsRetried_AndRunsOnceOnTheFinalDelivery()
    {
        // #4300: Redis stays away for all five deliveries.
        var service = DeferringService();
        await service.SendAsync(MessageTo(OtherAddress) with { ThreadId = DirectThread, DeferPostSend = true }, Caller(), CancellationToken.None);
        TheRowIsAsCreated();
        var job = _jobs.Should().ContainSingle().Which;
        _events.Clear();
        _lockRedis.Down = true;

        for (var delivery = 1; delivery < JobContract.MaxDeliveryCount; delivery++)
        {
            job.DeliveryCount = delivery;
            (await RunJobAsync(service, job)).Status.Should().Be(JobStatus.Failed);
        }

        _events.Should().BeEmpty("no step ran");

        job.DeliveryCount = JobContract.MaxDeliveryCount;
        (await RunJobAsync(service, job)).Status.Should().Be(JobStatus.Completed);
        _events.Should().Equal("enrich", "grant", "arrived");
    }

    [Fact]
    public async Task DeferredMessage_WhoseHostStopsDuringTheEnrichment_IsStillGrantedAndAnnounced()
    {
        var service = DeferringService();
        await service.SendAsync(MessageTo(OtherAddress) with { ThreadId = DirectThread, DeferPostSend = true }, Caller(), CancellationToken.None);
        TheRowIsAsCreated();
        _events.Clear();
        using var host = new CancellationTokenSource();
        var tokens = new List<CancellationToken>();
        WhenEnriched(token =>
        {
            host.Cancel();
            tokens.Add(token);
        });

        await RunJobAsync(service, _jobs.Single(), host.Token);

        _events.Should().Equal("enrich", "grant", "arrived");
        tokens.Should().ContainSingle().Which.CanBeCanceled.Should().BeFalse("the steps swallow a cancellation, so they would be skipped and marked done");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeferredMessage_DeletedByItsSenderAfterTheSend_IsNotAnnounced(bool beforeTheJob)
    {
        var service = DeferringService();
        await service.SendAsync(MessageTo(OtherAddress) with { ThreadId = DirectThread, DeferPostSend = true }, Caller(), CancellationToken.None);
        TheRowIsAsCreated();
        _events.Clear();
        void Delete() => _messageRow["statecode"] = new OptionSetValue(1);
        if (beforeTheJob) Delete();
        else WhenEnriched(_ => Delete());

        (await RunJobAsync(service, _jobs.Single())).Status.Should().Be(JobStatus.Completed);

        _events.Should().Equal(beforeTheJob ? [] : new[] { "enrich", "grant" });
        _arrivedReads.Should().BeEmpty();
    }

    /// <summary>A reply whose readers could not be read is undone (503): nothing is queued for a message that is gone.</summary>
    [Fact]
    public async Task DeferredMessage_ThatIsUndone_QueuesNothing()
    {
        _threadShares = new() { UserShare(Other), UserShare(AppUser) };
        _joinReaders = null;
        var service = DeferringService();

        var act = () => service.SendAsync(
            MessageTo(OtherAddress) with { ThreadId = DirectThread, DeferPostSend = true }, Caller(), CancellationToken.None);

        (await act.Should().ThrowAsync<Sprk.Bff.Api.Infrastructure.Exceptions.SdapProblemException>())
            .Which.Code.Should().Be(CommunicationService.MessageNotSavedCode);
        _jobs.Should().BeEmpty();
        _events.Should().NotContain("enrich").And.NotContain("arrived");
    }

    private void WhenEnriched(Action<CancellationToken> then) =>
        _enrichment
            .Setup(e => e.EnrichAsync(
                It.IsAny<Guid>(), It.IsAny<CommunicationDirection>(), It.IsAny<NormalizedMessage>(), It.IsAny<Guid?>(),
                It.IsAny<Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache?>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, CommunicationDirection _, NormalizedMessage _, Guid? _,
                Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache? _, CancellationToken token) =>
            {
                _events.Add("enrich");
                then(token);
            })
            .Returns(Task.CompletedTask);

    [Fact]
    public async Task DeferredMessage_ToItsPair_CarriesThePair_NotAReaderList()
    {
        PairThreadAsStored();
        var service = DeferringService();
        _directAccess
            .Setup(d => d.GrantMessageAccessAsync(It.IsAny<Guid>(), It.IsAny<ThreadAssignment>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, ThreadAssignment, CancellationToken>((_, assignment, _) => assignment.JoinReaders?.Decide(null, pair: true))
            .Returns(Task.CompletedTask);

        await service.SendAsync(MessageTo(OtherAddress) with { DeferPostSend = true }, Caller(), CancellationToken.None);

        var sent = System.Text.Json.JsonSerializer.Deserialize<CommunicationPostSendPayload>(_jobs.Single().Payload!)!.Message!;
        sent.Should().BeEquivalentTo(new CommunicationPostSendMessage(Announce: true, DirectThread, Readers: null, Pair: true));
    }

    [Fact]
    public async Task DeferredMessage_OnlyItsSenderCanRead_IsEnrichedByTheJob_AndNotifiesNobody()
    {
        var service = DeferringService();

        await service.SendAsync(MessageTo(OtherAddress, ThirdAddress) with { DeferPostSend = true }, Caller(), CancellationToken.None);
        TheRowIsAsCreated();
        _events.Clear();
        (await RunJobAsync(service, _jobs.Single())).Status.Should().Be(JobStatus.Completed);

        _events.Should().Equal("enrich", "grant");
        _arrivedReads.Should().BeEmpty();
    }

    [Fact]
    public async Task DeferredMessage_FiledUnderARecord_IsNotGrantedAgainByTheJob()
    {
        _messageRow = MessageRow(regardingMatter: Matter);
        var service = DeferringService();

        await service.SendAsync(MessageFiledUnderMatter() with { DeferPostSend = true }, Caller(), CancellationToken.None);
        _events.Clear();
        (await RunJobAsync(service, _jobs.Single())).Status.Should().Be(JobStatus.Completed);

        _events.Should().Equal("enrich", "arrived");
    }

    [Theory]
    [InlineData("throws")]
    [InlineData("hangs")]
    public async Task DeferredMessage_WhoseJobCannotBeQueued_RunsItsWorkInTheRequest_AndALateJobDoesNothing(string queue)
    {
        var service = DeferringService(queue == "throws"
            ? _ => throw new InvalidOperationException("Service Bus is down")
            : ct => Task.Delay(Timeout.Infinite, ct));

        var response = await service.SendAsync(
            MessageTo(OtherAddress) with { ThreadId = DirectThread, DeferPostSend = true }, Caller(), CancellationToken.None);

        response.CommunicationId.Should().Be(MessageId);
        _jobs.Should().BeEmpty();
        _events.Should().EndWith(new[] { "ownDirect", "grant", "enrich", "grant", "arrived" });

        TheRowIsAsCreated();
        _events.Clear();
        var late = CommunicationPostSendJobHandler.CreateJob(
            new CommunicationPostSendPayload(MessageId, null, Archive: false, Enrich: true, CreateThreadPrivate: false,
                Message: new CommunicationPostSendMessage(Announce: true, DirectThread)), "late");
        (await RunJobAsync(service, late)).Status.Should().Be(JobStatus.Completed);
        _events.Should().BeEmpty();
    }

    // ── #4678: a post from the external site or the Front Door ─────────────────────────────────────────────────────────

    private Task<ThreadPostResult> PostUnderMatterAsync(CommunicationService service)
    {
        _messageRow = MessageRow(regardingMatter: Matter);
        return service.PostToRecordThreadAsync(
            "sprk_matter", Matter, "hello",
            new CallerPrincipal
            {
                Plane = CallerPrincipalPlane.Workforce,
                ContactId = Guid.NewGuid(),
                SystemUserId = Sender,
                Email = SenderAddress,
                ProjectAccess = Array.Empty<CallerProjectAccess>(),
            },
            CancellationToken.None);
    }

    [Fact]
    public async Task AThreadPost_AnswersBeforeItsAnnouncement_WhichTheJobRunsOnceAndAlone()
    {
        var service = DeferringService();

        var posted = await PostUnderMatterAsync(service);

        posted.CommunicationId.Should().Be(MessageId);
        _arrivedReads.Should().BeEmpty("the author does not wait while everyone in the conversation is notified");
        var job = _jobs.Should().ContainSingle().Which;

        TheRowIsAsCreated();
        _events.Clear();
        (await RunJobAsync(service, job)).Status.Should().Be(JobStatus.Completed);
        _events.Should().Equal("arrived");
        _arrivedReads.Should().Equal(MessageId);

        (await RunJobAsync(service, job)).Status.Should().Be(JobStatus.Completed);
        _arrivedReads.Should().ContainSingle("a redelivered job does not announce it again");
    }

    [Theory]
    [InlineData("throws")]
    [InlineData("hangs")]
    public async Task AThreadPost_WhoseJobCannotBeQueued_IsAnnouncedInTheRequest_AndALateJobDoesNothing(string queue)
    {
        var service = DeferringService(queue == "throws"
            ? _ => throw new InvalidOperationException("Service Bus is down")
            : ct => Task.Delay(Timeout.Infinite, ct));

        (await PostUnderMatterAsync(service)).CommunicationId.Should().Be(MessageId);

        _arrivedReads.Should().Equal(MessageId);
        _events.Should().NotContain("enrich");

        TheRowIsAsCreated();
        var late = CommunicationPostSendJobHandler.CreateJob(
            new CommunicationPostSendPayload(MessageId, null, Archive: false, Enrich: false, CreateThreadPrivate: false,
                Message: new CommunicationPostSendMessage(Announce: true)), "late");
        (await RunJobAsync(service, late)).Status.Should().Be(JobStatus.Completed);
        _arrivedReads.Should().ContainSingle();
    }
}
