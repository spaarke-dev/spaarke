using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Moq;
using Sprk.Bff.Api.Infrastructure.Auth;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Platform;

/// <summary>
/// <see cref="ServiceBusSenderCache"/>: one sender (AMQP link, ~300 ms to open on dev) per queue or topic for every send site on one
/// <see cref="ServiceBusClient"/>. The rules locked here: created once under concurrency, a closed sender is replaced, a failed create is
/// not cached, the cache owns and disposes the senders, and one cache never serves another client's senders.
/// </summary>
[Trait("status", "new")]
public class ServiceBusSenderCacheTests
{
    [Fact]
    public async Task Get_ConcurrentCallersForOneName_CreateExactlyOneSender()
    {
        const int callers = 16;
        var created = 0;
        var gate = new ManualResetEventSlim(false);
        var sender = new Mock<ServiceBusSender>().Object;
        var client = new Mock<ServiceBusClient>();
        client.Setup(c => c.CreateSender("jobs")).Returns(() =>
        {
            Interlocked.Increment(ref created);
            gate.Wait(TimeSpan.FromSeconds(30)); // hold the first creator so the other callers pile up behind it
            return sender;
        });
        await using var cache = new ServiceBusSenderCache(client.Object);

        using var allStarted = new CountdownEvent(callers);
        var tasks = Enumerable.Range(0, callers).Select(_ => Task.Run(() =>
        {
            allStarted.Signal();
            return cache.Get("jobs");
        })).ToArray();
        allStarted.Wait(TimeSpan.FromSeconds(30));
        gate.Set();
        var senders = await Task.WhenAll(tasks);

        created.Should().Be(1, "the sender is created exactly once however many callers race for it");
        senders.Should().OnlyContain(s => ReferenceEquals(s, sender));
    }

    [Fact]
    public async Task Get_SameNameTwice_ReturnsTheSameSender_AndDifferentNamesGetTheirOwn()
    {
        var jobs = new Mock<ServiceBusSender>().Object;
        var comms = new Mock<ServiceBusSender>().Object;
        var client = new Mock<ServiceBusClient>();
        client.Setup(c => c.CreateSender("jobs")).Returns(jobs);
        client.Setup(c => c.CreateSender("comms")).Returns(comms);
        await using var cache = new ServiceBusSenderCache(client.Object);

        cache.Get("jobs").Should().BeSameAs(jobs);
        cache.Get("jobs").Should().BeSameAs(jobs);
        cache.Get("comms").Should().BeSameAs(comms);

        client.Verify(c => c.CreateSender("jobs"), Times.Once);
        client.Verify(c => c.CreateSender("comms"), Times.Once);
    }

    [Fact]
    public async Task Get_WhenTheCachedSenderIsClosed_ReplacesItWithANewOne()
    {
        var closed = false;
        var first = new Mock<ServiceBusSender>();
        first.SetupGet(s => s.IsClosed).Returns(() => closed);
        var second = new Mock<ServiceBusSender>();
        var client = new Mock<ServiceBusClient>();
        client.SetupSequence(c => c.CreateSender("jobs")).Returns(first.Object).Returns(second.Object);
        await using var cache = new ServiceBusSenderCache(client.Object);

        cache.Get("jobs").Should().BeSameAs(first.Object);
        closed = true; // the link faulted / the sender was closed

        cache.Get("jobs").Should().BeSameAs(second.Object, "a closed sender is never handed out again");
        cache.Get("jobs").Should().BeSameAs(second.Object, "the replacement is cached like any other");
        client.Verify(c => c.CreateSender("jobs"), Times.Exactly(2));
    }

    [Fact]
    public async Task Get_WhenCreatingTheSenderThrows_DoesNotCacheTheFailure()
    {
        var sender = new Mock<ServiceBusSender>().Object;
        var client = new Mock<ServiceBusClient>();
        client.SetupSequence(c => c.CreateSender("jobs"))
            .Throws(new InvalidOperationException("client unavailable"))
            .Returns(sender);
        await using var cache = new ServiceBusSenderCache(client.Object);

        var first = () => cache.Get("jobs");
        first.Should().Throw<InvalidOperationException>().WithMessage("client unavailable");

        cache.Get("jobs").Should().BeSameAs(sender, "the next call retries instead of replaying the cached exception");
    }

    [Fact]
    public async Task DisposeAsync_ClosesEverySenderItCreated_AndGetThenThrows()
    {
        var jobs = new Mock<ServiceBusSender>();
        var comms = new Mock<ServiceBusSender>();
        var client = new Mock<ServiceBusClient>();
        client.Setup(c => c.CreateSender("jobs")).Returns(jobs.Object);
        client.Setup(c => c.CreateSender("comms")).Returns(comms.Object);
        var cache = new ServiceBusSenderCache(client.Object);
        cache.Get("jobs");
        cache.Get("comms");

        await cache.DisposeAsync();
        await cache.DisposeAsync(); // idempotent

        jobs.Verify(s => s.DisposeAsync(), Times.Once);
        comms.Verify(s => s.DisposeAsync(), Times.Once);
        var afterDispose = () => cache.Get("jobs");
        afterDispose.Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public async Task DisposeAsync_WhenOneSenderFailsToClose_StillClosesTheRest()
    {
        var bad = new Mock<ServiceBusSender>();
        bad.Setup(s => s.DisposeAsync()).Throws(new InvalidOperationException("close failed"));
        var good = new Mock<ServiceBusSender>();
        var client = new Mock<ServiceBusClient>();
        client.Setup(c => c.CreateSender("bad")).Returns(bad.Object);
        client.Setup(c => c.CreateSender("good")).Returns(good.Object);
        var cache = new ServiceBusSenderCache(client.Object);
        cache.Get("bad");
        cache.Get("good");

        var dispose = async () => await cache.DisposeAsync();

        await dispose.Should().NotThrowAsync();
        good.Verify(s => s.DisposeAsync(), Times.Once);
    }

    [Fact]
    public async Task Get_TwoCachesOverTwoClients_NeverShareASender()
    {
        var senderA = new Mock<ServiceBusSender>().Object;
        var senderB = new Mock<ServiceBusSender>().Object;
        var clientA = new Mock<ServiceBusClient>();
        clientA.Setup(c => c.CreateSender("jobs")).Returns(senderA);
        var clientB = new Mock<ServiceBusClient>();
        clientB.Setup(c => c.CreateSender("jobs")).Returns(senderB);
        await using var cacheA = new ServiceBusSenderCache(clientA.Object);
        await using var cacheB = new ServiceBusSenderCache(clientB.Object);

        cacheA.Get("jobs").Should().BeSameAs(senderA);
        cacheB.Get("jobs").Should().BeSameAs(senderB);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Get_WithoutAnEntityName_Throws(string? name)
    {
        await using var cache = new ServiceBusSenderCache(new Mock<ServiceBusClient>().Object);

        var get = () => cache.Get(name!);

        get.Should().Throw<ArgumentException>();
    }
}
