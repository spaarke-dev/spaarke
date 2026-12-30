// GitHub #4825: an inbound email whose processing stopped, sent again from the dead-letter after its markers expired, ended as done.
//
// The markers of a run live 14 days. A later resend found the email's row and no marker, took it for an ordinary duplicate and completed
// the job, so the email stayed incomplete and its message left the dead-letter. A job that is sent again keeps the day it was made; an
// ordinary late duplicate is a new job. Driven through the real job handler and processor over InboundMailWorld.

using FluentAssertions;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Services.Communication;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Communication.InboundMailWorld;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue4825_ResendAfterTheMarkersExpiredTests
{
    private static readonly TimeSpan Expired = InboundRun.MarkerRetention + TimeSpan.FromDays(1);

    [Fact]
    public async Task Resend_AfterTheMarkersExpired_GoesBackToTheDeadLetterAtOnce_AndIsTold()
    {
        var (world, madeAt) = await UnfinishedEmailAsync();
        world.Restart(Expired);
        var (files, told) = (world.Documents.Count, world.Notices(Reader).Count);

        var outcome = await world.DeliverAsync(createdAt: madeAt);

        outcome.Status.Should().Be(JobStatus.Poisoned, "no retry can tell what the email lacks");
        outcome.DeadLetterReason.Should().BeNull("a message with the left-the-mailbox reason is not counted as held");
        outcome.ErrorMessage.Should().Contain(world.Communication.Id.ToString("D"));
        world.Documents.Should().HaveCount(files, "what an unknown run did is not repeated");
        world.Has(InboundRun.Finished).Should().BeFalse();
        var notice = world.Notices(Reader).Should().HaveCount(told + 1).And.Subject.Last();
        notice.GetAttributeValue<string>("title").Should().Be("Inbound email may be incomplete");
        notice.GetAttributeValue<string>("body").Should().Contain("too late").And.Contain(world.Communication.Id.ToString("D"));
    }

    [Fact]
    public async Task Resend_ASecondTimeAfterTheMarkersExpired_StillDoesNotEndAsDone()
    {
        var (world, madeAt) = await UnfinishedEmailAsync();
        world.Restart(Expired);
        await world.DeliverAsync(createdAt: madeAt);
        world.Restart();

        (await world.DeliverAsync(createdAt: madeAt)).Status.Should().Be(JobStatus.Poisoned);
    }

    [Fact]
    public async Task Resend_WhileTheMarkersLive_IsFinished()
    {
        var (world, madeAt) = await UnfinishedEmailAsync();
        world.Restart(InboundRun.MarkerRetention - TimeSpan.FromDays(1));

        (await world.DeliverAsync(createdAt: madeAt)).Status.Should().Be(JobStatus.Completed);

        world.Documents.Should().HaveCount(4);
        world.Has(InboundRun.Finished).Should().BeTrue();
    }

    [Fact]
    public async Task ANewJob_ForAnEmailWhoseMarkersExpired_IsAnOrdinaryDuplicate()
    {
        var world = new InboundMailWorld();
        await world.DeliverAsync();
        world.Restart(Expired);
        var effects = world.Effects.Count;

        (await world.DeliverAsync(jobId: Guid.NewGuid())).Status.Should().Be(JobStatus.Completed);

        world.Effects.Should().HaveCount(effects);
        world.Notices(Reader).Should().BeEmpty();
    }

    [Fact]
    public async Task AnOldJob_ForAnEmailWithoutARow_IsProcessedWhole()
    {
        var world = new InboundMailWorld();

        (await world.DeliverAsync(createdAt: world.Clock.Now - Expired)).Status.Should().Be(JobStatus.Completed);

        world.Documents.Should().HaveCount(4);
    }

    /// <summary>An email that is filed without one of its files, its job dead-lettered; storage works again.</summary>
    private static async Task<(InboundMailWorld World, DateTimeOffset MadeAt)> UnfinishedEmailAsync()
    {
        var world = new InboundMailWorld
        {
            Fault = operation => operation.StartsWith("upload", StringComparison.Ordinal) && operation.EndsWith("brief.docx", StringComparison.Ordinal)
                ? new TimeoutException("storage unavailable")
                : null,
        };
        var madeAt = world.Clock.Now;
        for (var delivery = 1; delivery <= JobContract.MaxDeliveryCount; delivery++)
        {
            await world.DeliverAsync(delivery, createdAt: madeAt);
        }

        world.Has(InboundRun.Started).Should().BeTrue();
        world.Fault = null;
        return (world, madeAt);
    }
}
