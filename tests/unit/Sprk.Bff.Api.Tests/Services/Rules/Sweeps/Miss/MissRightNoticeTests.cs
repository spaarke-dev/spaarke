using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events.RightNoticeSamples;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;

/// <summary>
/// spaarke-rules-engine-r1 task 405d: a notice on a right whose date passes. Its people are told once for that date; the Task is not marked, not closed and
/// has no Action recorded. That they were told is a run row of its own.
/// </summary>
public sealed class MissRightNoticeTests
{
    private static readonly DateTimeOffset Now = MissSweepServiceTests.NewYorkFiveAfterMidnight;
    private static readonly DateOnly Yesterday = new(2027, 3, 1);

    private readonly MissWorld _world = new();

    private Entity Notice(RightNoticeKind? kind = null)
    {
        var task = _world.AddNotice(Yesterday, kind);
        _world.Assign(task, MissWorld.ContactA);
        return task;
    }

    private Task<MissSweepRun> SweepAsync(int daysLater = 0) => _world.Sweep(Now.AddDays(daysLater)).RunAsync("corr-405d", CancellationToken.None);

    /// <summary>The cache is gone, as after a restart of it: only what is stored in Dataverse is still known.</summary>
    private void LoseTheCache() => _world.Cursor = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));

    private void TheTaskIsUntouched(Entity task)
    {
        _world.Status(task.Id).Should().Be(EventStatusCode.Open);
        _world.Writes.Should().BeEmpty();
        _world.MissedActions.Should().BeEmpty();
        _world.Submitted.Should().BeEmpty();
    }

    [Theory(DisplayName = "405d must-fire: the people of a notice past its date are told once, however often the sweep runs and whatever the cache holds; the Task stays open, is not marked, and no Action is recorded")]
    [InlineData("a listed kind")]
    [InlineData("a kind that is not listed")]
    public async Task APassedDate_IsToldOnce(string kind)
    {
        var task = Notice(kind == "a listed kind" ? Open : Unlisted);

        var first = await SweepAsync();
        LoseTheCache();
        var asked = _world.AccessAsked.Count;
        var second = await SweepAsync(1);
        await SweepAsync(2);

        first.Should().BeEquivalentTo(new { Ran = true, Read = 1, Marked = 0, Failed = 0 }, o => o.ExcludingMissingMembers());
        first.Counts[MissSweepService.RightNoticeToldCode].Should().Be(1);
        second.Counts.Should().Equal(new Dictionary<string, int> { [MissSweepService.RightNoticeToldCode] = 1 });
        _world.Outbox.Should().ContainSingle().Which.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(MissWorld.UserA);
        _world.AccessAsked.Should().HaveCount(asked, "once told, nobody is asked about again");
        TheTaskIsUntouched(task);

        var mark = RulesRunState.TryParse(_world.Runs.Runs.Should().ContainSingle().Subject.GetAttributeValue<string>(RunRecorder.ResultColumn))!;
        (mark.RunId, mark.ActionEventId, mark.RightId, mark.Status).Should().Be((MissRunId.NoticeToldOf(task.Id, Yesterday), task.Id, Guid.Empty, RulesRunStatus.Completed));
        mark.Diagnostics.Should().BeNullOrEmpty("it is no review item");
    }

    [Fact(DisplayName = "405d must-not-fire: a rule's Task beside it is marked and told as before")]
    public async Task ARulesTask_IsMarkedAsBefore()
    {
        var notice = Notice();
        var task = _world.AddTask(Yesterday);

        var run = await SweepAsync();

        run.Marked.Should().Be(1);
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
        _world.Status(notice.Id).Should().Be(EventStatusCode.Open);
    }

    [Fact(DisplayName = "405d: another date that a person gives the Task is told once too, when it passes")]
    public async Task AnotherDate_IsToldOnce()
    {
        var task = Notice();
        await SweepAsync();
        task[EventStateColumns.DueDate] = new DateTime(2027, 3, 4);

        await SweepAsync(1);
        _world.Outbox.Should().ContainSingle("the new date has not passed");
        await SweepAsync(4);
        await SweepAsync(5);

        _world.Outbox.Should().HaveCount(2);
        TheTaskIsUntouched(task);
    }

    [Fact(DisplayName = "405d must-fire: while nobody can be told there is no mark; the people are told as soon as one can read the Task")]
    public async Task NobodyTold_IsAskedAgain()
    {
        var task = Notice();
        _world.AccessOf[MissWorld.UserA] = NotificationRecipientDecision.Refused;

        (await SweepAsync()).Counts[MissSweepService.RightNoticeNobodyToldCode].Should().Be(1);
        var asked = _world.AccessAsked.Count;
        (await SweepAsync()).Counts[MissSweepService.RightNoticeNobodyToldCode].Should().Be(1);
        _world.AccessAsked.Should().HaveCount(asked, "remembered for a while, not asked at every sweep");
        _world.Runs.Runs.Should().BeEmpty();

        LoseTheCache();
        _world.AccessOf.Remove(MissWorld.UserA);
        (await SweepAsync(1)).Counts[MissSweepService.RightNoticeToldCode].Should().Be(1);
        _world.Outbox.Should().ContainSingle();
        TheTaskIsUntouched(task);
    }

    [Fact(DisplayName = "405d must-fire: a mark that could not be written is a retry; the next sweep finds the notice delivered, sends no second one and keeps the mark")]
    public async Task AMarkThatFailed_IsWrittenLater()
    {
        var task = Notice();
        _world.BeforeRunOwner = () => throw new TimeoutException("down");

        var first = await SweepAsync();
        first.Failed.Should().Be(1);
        first.Counts[MissSweepService.RightNoticeRetryCode].Should().Be(1);
        LoseTheCache();
        (await SweepAsync(1)).Counts[MissSweepService.RightNoticeToldCode].Should().Be(1);

        _world.Outbox.Should().ContainSingle();
        _world.Runs.Runs.Should().ContainSingle();
        TheTaskIsUntouched(task);
    }

    [Fact(DisplayName = "405d must-fire: a delivery that faults is a retry: no mark, and the Task is not touched")]
    public async Task ADeliveryThatFaults_IsARetry()
    {
        var task = Notice();
        _world.OutboxFaults.Add(MissWorld.UserA);

        (await SweepAsync()).Counts[MissSweepService.RightNoticeRetryCode].Should().Be(1);

        _world.Runs.Runs.Should().BeEmpty();
        TheTaskIsUntouched(task);
    }
}
