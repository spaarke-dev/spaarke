using System.Net;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.FieldMappings;

/// <summary>
/// DI-045 (#2098) — the push's time budget, through the real handler. A push writes one child at a time; once the budget is
/// spent it starts no further child and returns the ids it never started (<c>notAttemptedChildIds</c>), which the client sends
/// again. The clock is the host's registered <see cref="TimeProvider"/>; a test moves it from inside the child write.
/// </summary>
public partial class FieldMappingPushFamilyContractTests
{
    private static readonly object OrdinaryPush = new { sourceEntity = "sprk_matter", sourceRecordId = MatterId, targetEntity = "sprk_event" };

    /// <summary>A clock whose first reading (the handler's entry) is zero and every later one is <c>elapsed</c> on: the budget is
    /// spent by the time the child loop first asks, whatever the reads before it cost.</summary>
    private sealed class ElapsedAfterEntryClock(TimeSpan elapsed) : TimeProvider
    {
        private int _readings;

        public override long TimestampFrequency => 1_000_000;

        public override long GetTimestamp() =>
            Interlocked.Increment(ref _readings) == 1 ? 0 : (long)(elapsed.TotalSeconds * TimestampFrequency);
    }

    /// <summary>The host's child write, as the happy-path arrangement records it, and then the clock moves on by <paramref name="by"/>
    /// while <paramref name="advancing"/> says so.</summary>
    private static void MoveClockAfterEveryWrite(World world, FakeTimeProvider clock, TimeSpan by, Func<bool> advancing) =>
        world.Host.FieldMappings
            .Setup(f => f.UpdateExistingRecordFieldsAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Callback((string table, Guid id, Dictionary<string, object?> payload, Guid? caller, CancellationToken _) =>
            {
                world.Host.Writes.Add((id, new Dictionary<string, object?>(payload)));
                world.Host.UpdateOnlyWrites.Add((table, id, caller));
                if (advancing())
                    clock.Advance(by);
            })
            .Returns(Task.CompletedTask);

    private static Guid[] NotAttemptedOf(JsonNode json) =>
        json["notAttemptedChildIds"] is JsonArray ids ? [.. ids.Select(id => Guid.Parse(id!.GetValue<string>()))] : [];

    [Fact]
    public async Task Apply_WhenTheBudgetIsSpentAfterTheFirstChild_WritesThatOne_AndReturnsTheRestUntouched()
    {
        var clock = new FakeTimeProvider();
        await using var world = await World.StartAsync(writable: [ChildA, ChildB, ChildC], configure: s => s.AddSingleton<TimeProvider>(clock));
        MoveClockAfterEveryWrite(world, clock, TimeSpan.FromSeconds(200), () => true);

        var response = await world.PostAsync(OrdinaryPush);

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var json = JsonNode.Parse(body)!;
        NotAttemptedOf(json).Should().Equal([ChildB, ChildC], "the children the push never started come back, in order");
        json["totalRecords"]!.GetValue<int>().Should().Be(1, "the counts are over the children attempted");
        json["updatedCount"]!.GetValue<int>().Should().Be(1);
        json["failedCount"]!.GetValue<int>().Should().Be(0, "a child never started is not a failure");
        json["success"]!.GetValue<bool>().Should().BeTrue();
        json["errors"]!.AsArray().Should().BeEmpty();
        world.Host.Writes.Should().ContainSingle().Which.Id.Should().Be(ChildA);
    }

    [Fact]
    public async Task Apply_WhenTheBudgetIsNeverSpent_AttemptsEveryChild_AndReportsNoneLeft()
    {
        var clock = new FakeTimeProvider();
        await using var world = await World.StartAsync(writable: [ChildA, ChildB, ChildC], configure: s => s.AddSingleton<TimeProvider>(clock));
        MoveClockAfterEveryWrite(world, clock, TimeSpan.FromSeconds(10), () => true); // 30 s in all: under the 150 s default

        var response = await world.PostAsync(OrdinaryPush);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        json["notAttemptedChildIds"].Should().BeNull("every child was attempted");
        json["totalRecords"]!.GetValue<int>().Should().Be(3);
        json["updatedCount"]!.GetValue<int>().Should().Be(3);
        world.Host.Writes.Select(w => w.Id).Should().Equal([ChildA, ChildB, ChildC]);
    }

    [Fact]
    public async Task Apply_WhenTheBudgetIsAlreadySpentBeforeTheFirstChild_StillAttemptsExactlyOne()
    {
        await using var world = await World.StartAsync(
            writable: [ChildA, ChildB, ChildC], configure: s => s.AddSingleton<TimeProvider>(new ElapsedAfterEntryClock(TimeSpan.FromSeconds(500))));

        var response = await world.PostAsync(OrdinaryPush);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        NotAttemptedOf(json).Should().Equal([ChildB, ChildC], "every request makes progress: the first child is always attempted");
        json["updatedCount"]!.GetValue<int>().Should().Be(1);
        world.Host.Writes.Should().ContainSingle().Which.Id.Should().Be(ChildA);
    }

    [Fact]
    public async Task Apply_SendingTheNotAttemptedIdsAgain_ProcessesExactlyThose()
    {
        var clock = new FakeTimeProvider();
        var advancing = true;
        await using var world = await World.StartAsync(writable: [ChildA, ChildB, ChildC], configure: s => s.AddSingleton<TimeProvider>(clock));
        MoveClockAfterEveryWrite(world, clock, TimeSpan.FromSeconds(200), () => advancing);

        var first = JsonNode.Parse(await (await world.PostAsync(OrdinaryPush)).Content.ReadAsStringAsync())!;
        var left = NotAttemptedOf(first);
        left.Should().Equal([ChildB, ChildC]);

        advancing = false;
        var second = await world.PostAsync(new { sourceEntity = "sprk_matter", sourceRecordId = MatterId, targetEntity = "sprk_event", childIds = left });

        var body = await second.Content.ReadAsStringAsync();
        second.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var json = JsonNode.Parse(body)!;
        json["updatedCount"]!.GetValue<int>().Should().Be(2);
        json["totalRecords"]!.GetValue<int>().Should().Be(2);
        json["notAttemptedChildIds"].Should().BeNull();
        world.Host.Writes.Select(w => w.Id).Should().Equal([ChildA, ChildB, ChildC], "each child was written once, over the two requests");
    }

    [Fact]
    public async Task Apply_InFamilyMode_StopsAtTheBudget_AndReturnsTheRemainder()
    {
        var clock = new FakeTimeProvider();
        await using var world = await World.StartAsync(writable: [ChildA, ChildB, ChildC], configure: s => s.AddSingleton<TimeProvider>(clock));
        MoveClockAfterEveryWrite(world, clock, TimeSpan.FromSeconds(200), () => true);

        var response = await world.PostAsync(new
        {
            sourceEntity = "sprk_matter",
            sourceRecordId = MatterId,
            targetEntity = "sprk_event",
            childIds = new[] { ChildA, ChildB, ChildC },
        });

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var json = JsonNode.Parse(body)!;
        NotAttemptedOf(json).Should().Equal([ChildB, ChildC], "a family-mode push returns the remainder to be sent again as childIds");
        json["totalRecords"]!.GetValue<int>().Should().Be(1);
        json["updatedCount"]!.GetValue<int>().Should().Be(1);
        world.Host.Writes.Should().ContainSingle().Which.Id.Should().Be(ChildA);
    }

    [Fact]
    public async Task Apply_WithARefusedId_AndABudgetStop_CountsRefusalsWithTheAttempted_AndNeverListsTheRefusedAsNotAttempted()
    {
        var clock = new FakeTimeProvider();
        await using var world = await World.StartAsync(writable: [ChildA, ChildB, ChildC], configure: s => s.AddSingleton<TimeProvider>(clock));
        MoveClockAfterEveryWrite(world, clock, TimeSpan.FromSeconds(200), () => true);

        var response = await world.PostAsync(new
        {
            sourceEntity = "sprk_matter",
            sourceRecordId = MatterId,
            targetEntity = "sprk_event",
            childIds = new[] { ChildA, Stranger, ChildB, ChildC },
        });

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var json = JsonNode.Parse(body)!;
        var notAttempted = NotAttemptedOf(json);
        notAttempted.Should().Equal([ChildB, ChildC]);
        notAttempted.Should().NotContain(Stranger, "a refused id is a failure of its own, not a child left to continue");
        json["totalRecords"]!.GetValue<int>().Should().Be(2, "one attempted child plus one refusal");
        json["updatedCount"]!.GetValue<int>().Should().Be(1);
        json["failedCount"]!.GetValue<int>().Should().Be(1);
        json["errors"]!.AsArray().Should().ContainSingle().Which!["recordId"]!.GetValue<string>().Should().Be(Stranger.ToString("D"));
        world.Host.Writes.Should().ContainSingle().Which.Id.Should().Be(ChildA);
    }

    [Fact]
    public async Task Preview_IgnoresTheBudget_AndListsEveryChild()
    {
        await using var world = await World.StartAsync(
            writable: [ChildA, ChildB, ChildC], configure: s => s.AddSingleton<TimeProvider>(new ElapsedAfterEntryClock(TimeSpan.FromSeconds(500))));
        foreach (var id in new[] { ChildA, ChildB, ChildC })
            world.Dataverse.Current[id] = "OLD";

        var response = await world.PostAsync(new { sourceEntity = "sprk_matter", sourceRecordId = MatterId, targetEntity = "sprk_event", preview = true });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        json["changes"]!.AsArray().Should().HaveCount(3, "a preview writes nothing, so the write budget does not apply to it");
        json["notAttemptedChildIds"].Should().BeNull();
        world.Host.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Apply_TheConfiguredBudgetDecidesWhereThePushStops()
    {
        var clock = new FakeTimeProvider();
        var settings = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FieldMappingPush:ChildWriteBudgetSeconds"] = "10" })
            .Build();
        await using var world = await World.StartAsync(
            writable: [ChildA, ChildB, ChildC],
            configure: s =>
            {
                s.AddSingleton<TimeProvider>(clock);
                s.AddSingleton<IConfiguration>(settings);
            });
        // 6 s a child: 6 s is under 10 s (B starts), 12 s is over it (C does not). Under the 150 s default all three would be written.
        MoveClockAfterEveryWrite(world, clock, TimeSpan.FromSeconds(6), () => true);

        var response = await world.PostAsync(OrdinaryPush);

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        NotAttemptedOf(JsonNode.Parse(body)!).Should().Equal([ChildC]);
        world.Host.Writes.Select(w => w.Id).Should().Equal([ChildA, ChildB]);
    }
}
