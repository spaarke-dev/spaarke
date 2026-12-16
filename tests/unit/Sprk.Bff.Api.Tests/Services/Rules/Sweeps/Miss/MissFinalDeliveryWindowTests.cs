using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.Services.Rules.Admin;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;

/// <summary>
/// spaarke-rules-engine-r1 task 411c-4, E-3 (owner decision 2026-12-16, option b: "two days from first attempt"): the miss sweep's final
/// delivery is counted from the miss's FIRST attempt, kept per <see cref="MissRunId"/> in the sweep's distributed cache, for the notice and the
/// TaskMissed record alike. A first attempt lost, evicted or unreadable is a retry, never an earlier drop; the hard cap
/// (<see cref="MissSweepService.FinalDeliveryCapDays"/> from the due date) bounds it. Must-fire and must-not-fire; synthetic ids only.
/// </summary>
public sealed class MissFinalDeliveryWindowTests
{
    // The due date, and the runs: 00:05 in New York (UTC-5) on 2027-03-02 + n.
    private static readonly DateOnly Due = new(2027, 3, 1);
    private static readonly DateTimeOffset Day1 = MissSweepServiceTests.NewYorkFiveAfterMidnight;

    private readonly MissWorld _world = new();

    private static DateTimeOffset OnDay(int dueplus) => Day1.AddDays(dueplus - 1);

    private static DateOnly Date(int dueplus) => Due.AddDays(dueplus);

    /// <summary>A Task whose notice (<paramref name="path"/> "notice") or TaskMissed record ("task-missed") faults until <see cref="Heal"/>.</summary>
    private Microsoft.Xrm.Sdk.Entity FaultingTask(string path)
    {
        var task = _world.AddTask(Due, ruleKey: MissWorld.DeadlineRule, version: 1, member: "ssp");
        _world.Assign(task, MissWorld.ContactA);
        if (path == "notice")
            _world.AccessOf[MissWorld.UserA] = NotificationRecipientDecision.Unverified;
        else
            _world.ReleaseRead = _ => new ReleaseContentRead(ReleaseContentState.Pending);
        return task;
    }

    private void Heal()
    {
        _world.AccessOf.Clear();
        _world.ReleaseRead = _ => new ReleaseContentRead(ReleaseContentState.Found, MissWorld.Release.Value);
    }

    private static string RetryCodeOf(string path) => path == "notice" ? MissSweepService.NoticeRetryCode : MissSweepService.TaskMissedRetryCode;

    private static string DropCodeOf(string path) => path == "notice" ? NotifyHandler.Codes.AccessUnverified : MissSweepService.TaskMissedDroppedCode;

    private Task<MissSweepRun> RunAsync(DateTimeOffset at) => _world.Sweep(at).RunAsync("corr-411c4", CancellationToken.None);

    // ── The window counts from the first attempt ──

    [Theory(DisplayName = "E-3 (must fire): a Task first seen 3 days overdue with one fault is retried on the next run, not dropped")]
    [InlineData("notice")]
    [InlineData("task-missed")]
    public async Task FirstSeenThreeDaysOverdue_OneFault_IsRetried(string path)
    {
        var task = FaultingTask(path);

        var first = await RunAsync(OnDay(3));

        first.Counts.Should().Contain(RetryCodeOf(path), 1).And.NotContainKey(DropCodeOf(path));
        _world.Status(task.Id).Should().Be(EventStatusCode.Open, "the first attempt is never the final delivery below the cap");
        _world.FirstAttemptOf(task.Id, Due).Should().Be("2027-03-04", "the retry records the first attempt's office-local date");

        Heal();
        var next = await RunAsync(OnDay(3).AddMinutes(15));

        next.Marked.Should().Be(1);
        next.Counts.Should().NotContainKey(DropCodeOf(path));
        if (path == "notice")
            _world.Outbox.Should().ContainSingle("the notice is delivered on the retry");
        else
            _world.MissedActions.Should().ContainSingle("the TaskMissed Action is recorded on the retry");
    }

    [Theory(DisplayName = "E-3 (must fire): a miss still faulting is dropped two office-local days after its first attempt, not before")]
    [InlineData("notice")]
    [InlineData("task-missed")]
    public async Task AStillFaultingMiss_IsDropped_TwoDaysAfterItsFirstAttempt(string path)
    {
        var task = FaultingTask(path);

        (await RunAsync(OnDay(3))).Counts.Should().Contain(RetryCodeOf(path), 1);
        var dayAfter = await RunAsync(OnDay(4));
        dayAfter.Counts.Should().Contain(RetryCodeOf(path), 1, "one day after the first attempt is inside the window");
        _world.Status(task.Id).Should().Be(EventStatusCode.Open);
        _world.FirstAttemptOf(task.Id, Due).Should().Be("2027-03-04", "a later retry never moves the first attempt");

        var final = await RunAsync(OnDay(5));

        final.Counts.Should().Contain(DropCodeOf(path), 1).And.NotContainKey(RetryCodeOf(path));
        final.Marked.Should().Be(1, "the existing final-delivery drop: counted, and the Task is marked");
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
    }

    [Fact(DisplayName = "E-3 (must not fire): a miss recorded on its first attempt writes no first-attempt entry")]
    public async Task ASuccessfulFirstAttempt_RecordsNothing()
    {
        var task = _world.AddTask(Due, ruleKey: MissWorld.DeadlineRule, version: 1, member: "ssp");

        (await RunAsync(Day1)).Marked.Should().Be(1);

        _world.FirstAttemptOf(task.Id, Due).Should().BeNull();
    }

    // ── A lost entry, and the cap ──

    [Theory(DisplayName = "E-3 (must fire): a lost first-attempt entry is read as a first attempt (a retry, re-recorded), never an earlier drop")]
    [InlineData("notice")]
    [InlineData("task-missed")]
    public async Task ALostEntry_IsAFirstAttempt(string path)
    {
        var task = FaultingTask(path);
        (await RunAsync(OnDay(3))).Counts.Should().Contain(RetryCodeOf(path), 1);

        _world.Cursor.Remove(MissSweepService.FirstAttemptKeyOf(MissRunId.For(task.Id, Due)));
        var run = await RunAsync(OnDay(5));

        run.Counts.Should().Contain(RetryCodeOf(path), 1).And.NotContainKey(DropCodeOf(path));
        _world.Status(task.Id).Should().Be(EventStatusCode.Open);
        _world.FirstAttemptOf(task.Id, Due).Should().Be("2027-03-06", "counted again from this attempt");
    }

    [Theory(DisplayName = "E-3 (must fire): the hard cap drops a faulting miss 14 office-local days after its due date, with no first attempt on record")]
    [InlineData("notice")]
    [InlineData("task-missed")]
    public async Task TheHardCap_StillDrops(string path)
    {
        var task = FaultingTask(path);

        var run = await RunAsync(OnDay(MissSweepService.FinalDeliveryCapDays));

        run.Counts.Should().Contain(DropCodeOf(path), 1);
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
        _world.FirstAttemptOf(task.Id, Due).Should().BeNull("past the cap nothing is read or recorded");
    }

    [Fact(DisplayName = "E-3 (must not fire): the day before the cap, a miss with no first attempt on record is retried")]
    public async Task TheDayBeforeTheCap_IsRetried()
    {
        var task = FaultingTask("notice");

        var run = await RunAsync(OnDay(MissSweepService.FinalDeliveryCapDays - 1));

        run.Counts.Should().Contain(MissSweepService.NoticeRetryCode, 1);
        _world.Status(task.Id).Should().Be(EventStatusCode.Open);
    }

    [Fact(DisplayName = "E-3 (must fire): the cap holds even when the first attempt on record is recent")]
    public async Task TheCap_OverridesARecentFirstAttempt()
    {
        var task = FaultingTask("notice");
        _world.FirstAttemptOn(task.Id, Due, Date(MissSweepService.FinalDeliveryCapDays - 1));

        var run = await RunAsync(OnDay(MissSweepService.FinalDeliveryCapDays));

        run.Counts.Should().Contain(NotifyHandler.Codes.AccessUnverified, 1);
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
    }

    // ── The cache faulting, or holding something stray ──

    [Fact(DisplayName = "E-3 (must fire): an unreadable cache is no first attempt: a retry, nothing recorded (never moves a kept one); the cap still drops")]
    public async Task AnUnreadableCache_IsARetry_AndTheCapStillDrops()
    {
        var logger = new CapturingLogger<MissSweepService>();
        _world.SweepLogger = logger;
        var cache = new Mock<IDistributedCache>();
        cache.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns(Task.FromException<byte[]?>(new TimeoutException("Simulated cache fault")));
        _world.Cursor = cache.Object;
        var task = FaultingTask("notice");

        var run = await RunAsync(OnDay(5));

        run.Counts.Should().Contain(MissSweepService.NoticeRetryCode, 1);
        _world.Status(task.Id).Should().Be(EventStatusCode.Open);
        cache.Verify(c => c.SetAsync(It.Is<string>(k => k.StartsWith(MissSweepService.FirstAttemptKeyPrefix, StringComparison.Ordinal)),
            It.IsAny<byte[]>(), It.IsAny<DistributedCacheEntryOptions>(), It.IsAny<CancellationToken>()), Times.Never());
        logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("first attempt could not be read")
            && e.Message.Contains(task.Id.ToString()) && e.Message.Contains(nameof(TimeoutException)));

        (await RunAsync(OnDay(MissSweepService.FinalDeliveryCapDays))).Counts.Should().Contain(NotifyHandler.Codes.AccessUnverified, 1);
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
    }

    [Fact(DisplayName = "E-3 (must fire): a first attempt that cannot be recorded is logged; the next run counts from itself")]
    public async Task AnUnwritableFirstAttempt_IsLogged_AndTheNextRunRetries()
    {
        var logger = new CapturingLogger<MissSweepService>();
        _world.SweepLogger = logger;
        var cache = new Mock<IDistributedCache>();
        cache.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((byte[]?)null);
        cache.Setup(c => c.SetAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<DistributedCacheEntryOptions>(), It.IsAny<CancellationToken>()))
            .Returns(Task.FromException(new TimeoutException("Simulated cache fault")));
        _world.Cursor = cache.Object;
        var task = FaultingTask("notice");

        (await RunAsync(OnDay(3))).Counts.Should().Contain(MissSweepService.NoticeRetryCode, 1);
        logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("first attempt could not be recorded")
            && e.Message.Contains(task.Id.ToString()) && e.Message.Contains(nameof(TimeoutException)));

        (await RunAsync(OnDay(5))).Counts.Should().Contain(MissSweepService.NoticeRetryCode, 1, "no first attempt on record: never final below the cap");
        _world.Status(task.Id).Should().Be(EventStatusCode.Open);
    }

    [Theory(DisplayName = "E-3 (must not fire): a malformed entry is no first attempt (a retry), replaced by this attempt")]
    [InlineData("not-a-date")]
    [InlineData("")]
    public async Task AMalformedEntry_IsAFirstAttempt(string stored)
    {
        var task = FaultingTask("notice");
        _world.Cursor.SetString(MissSweepService.FirstAttemptKeyOf(MissRunId.For(task.Id, Due)), stored);

        (await RunAsync(OnDay(5))).Counts.Should().Contain(MissSweepService.NoticeRetryCode, 1);

        _world.FirstAttemptOf(task.Id, Due).Should().Be("2027-03-06");
    }

    [Fact(DisplayName = "E-3 (must not fire): a stored first attempt before the miss could be decided never drops earlier than two days after the due date's next day")]
    public async Task AStrayEarlyEntry_NeverDropsEarly()
    {
        var task = FaultingTask("notice");
        _world.FirstAttemptOn(task.Id, Due, Due.AddDays(-10));

        (await RunAsync(OnDay(2))).Counts.Should().Contain(MissSweepService.NoticeRetryCode, 1, "the first attempt is never earlier than the day after the due date");
        (await RunAsync(OnDay(3))).Counts.Should().Contain(NotifyHandler.Codes.AccessUnverified, 1);
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
    }

    [Fact(DisplayName = "E-3: the first attempt is kept under the miss's run id only (ids only), absolute (never slid), for the window plus a margin")]
    public async Task TheEntry_IsKeyedByTheRunId_AndExpiresAfterTheWindow()
    {
        var sets = new List<(string Key, string Value, DistributedCacheEntryOptions Options)>();
        var cache = new Mock<IDistributedCache>();
        cache.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((byte[]?)null);
        cache.Setup(c => c.SetAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<DistributedCacheEntryOptions>(), It.IsAny<CancellationToken>()))
            .Callback<string, byte[], DistributedCacheEntryOptions, CancellationToken>((k, v, o, _) => sets.Add((k, System.Text.Encoding.UTF8.GetString(v), o)))
            .Returns(Task.CompletedTask);
        _world.Cursor = cache.Object;
        var task = FaultingTask("notice");

        await RunAsync(OnDay(3));

        var set = sets.Should().ContainSingle(s => s.Key.StartsWith(MissSweepService.FirstAttemptKeyPrefix, StringComparison.Ordinal)).Subject;
        set.Key.Should().Be("rules:miss-sweep:first-attempt:" + MissRunId.For(task.Id, Due).ToString("D"));
        set.Value.Should().Be("2027-03-04");
        set.Options.SlidingExpiration.Should().BeNull();
        set.Options.AbsoluteExpirationRelativeToNow.Should().BeGreaterThanOrEqualTo(TimeSpan.FromDays(MissSweepService.NoticeRetryDays + 1),
            "the window ends at most two days after the attempt; the entry outlives it");
        set.Options.AbsoluteExpirationRelativeToNow.Should().BeLessThan(TimeSpan.FromDays(MissSweepService.FinalDeliveryCapDays));
    }

    // ── The rule itself ──

    [Theory(DisplayName = "E-3: IsFinalDelivery: from the first attempt plus two days, capped from the due date; no first attempt is never final below the cap")]
    [InlineData(1, null, false)]
    [InlineData(2, null, false)] // the old rule's final day: not final any more without a first attempt
    [InlineData(13, null, false)]
    [InlineData(14, null, true)] // the cap
    [InlineData(30, null, true)]
    [InlineData(2, 1, false)]
    [InlineData(3, 1, true)]
    [InlineData(4, 3, false)]
    [InlineData(5, 3, true)]
    [InlineData(3, -5, true)] // a stray early date is taken as the day after the due date
    [InlineData(2, -5, false)]
    [InlineData(14, 13, true)] // the cap overrides a recent first attempt
    [InlineData(13, 12, false)]
    public void IsFinalDelivery_Table(int today, int? first, bool final) =>
        MissSweepService.IsFinalDelivery(Date(today), Due, first is { } f ? Date(f) : null).Should().Be(final);
}
