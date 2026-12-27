using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;
using Sprk.Bff.Api.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.Services.Rules.Admin;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;

/// <summary>
/// spaarke-rules-engine-r1 task 405ac (uac-r2, 2026-12-24): the people assigned to an overdue engine Task that is not verified are told, once each, with
/// one fixed text, when they can read the Task. When none of them can be told, the Task's one review item says so. A fault is never an answer.
/// Must-fire and must-not-fire.
/// </summary>
public sealed class MissUnverifiedNoticeTests
{
    private const string Shown = "miss.task_unproven";
    private const string NobodyTold = "miss.task_unproven.nobody_told";
    private const string NoticeRetry = "miss.task_unproven.notice_retry";

    private static readonly DateTimeOffset Now = MissSweepServiceTests.NewYorkFiveAfterMidnight;
    private static readonly DateOnly Yesterday = new(2027, 3, 1);

    private readonly MissWorld _world = new();
    private readonly CapturingLogger<MissSweepService> _log = new();
    private DateTimeOffset _clock = Now;

    public MissUnverifiedNoticeTests()
    {
        _world.SweepLogger = _log;
        _world.Cursor = NewCache();
    }

    /// <summary>A cache whose entries expire on the sweeps' own time.</summary>
    private MemoryDistributedCache NewCache() => new(Options.Create(new MemoryDistributedCacheOptions { Clock = new ClockOf(() => _clock) }));

    /// <summary>An engine Task whose stored rule version is not the one it was sealed with, assigned to <paramref name="contacts"/>.</summary>
    private Entity Unverified(params Guid[] contacts)
    {
        var task = _world.AddTask(Yesterday, ruleKey: MissWorld.DeadlineRule, version: 1, member: "ssp");
        _world.Assign(task, contacts);
        task[EngineEventColumns.RuleVersion] = "9";
        return task;
    }

    private Task<MissSweepRun> SweepAsync(TimeSpan later = default)
    {
        _clock = Now + later;
        return _world.Sweep(_clock).RunAsync("corr-1", CancellationToken.None);
    }

    private static readonly TimeSpan NextSweep = TimeSpan.FromMinutes(15);

    private static Guid NoticeRow(Entity task, Guid user) => NotifyHandler.OutboxRowIdFor(MissNotifier.UnverifiedKeyOf(task.Id), user);

    /// <summary>The code of the Task's one review item.</summary>
    private string? ItemCode()
    {
        var state = RulesRunState.TryParse(_world.Runs.Runs.Should().ContainSingle().Subject.GetAttributeValue<string>(RunRecorder.ResultColumn))!;
        state.Status.Should().Be(RulesRunStatus.Failed);
        return state.Diagnostics.Should().ContainSingle().Subject.Code;
    }

    private int ItemWrites => _world.Runs.Calls.Count(c => !c.StartsWith("retrieve", StringComparison.Ordinal));

    // ── The notice ──

    [Fact(DisplayName = "405ac must-fire: each assignee who can read the Task is told once; the notice holds the Task's id and names no date, right, rule or reason; nothing else happens to the Task")]
    public async Task EachAssignee_IsTold_AndTheNoticeHoldsTheTasksIdOnly()
    {
        var task = Unverified(MissWorld.ContactA, MissWorld.ContactB, MissWorld.ContactA);
        _world.Paralegal = MissWorld.ParalegalContact;

        var run = await SweepAsync();

        run.Counts.Should().Equal(new Dictionary<string, int> { [Shown] = 1 });
        (run.Marked, run.Failed).Should().Be((0, 0));
        _world.Outbox.Select(o => (o.Id, o.GetAttributeValue<EntityReference>("ownerid").Id)).Should().Equal(
            (NoticeRow(task, MissWorld.UserA), MissWorld.UserA), (NoticeRow(task, MissWorld.UserB), MissWorld.UserB));
        _world.Pings.Select(p => p.User).Should().Equal(MissWorld.UserA, MissWorld.UserB);
        _world.AccessAsked.Should().Equal((MissWorld.UserA, "sprk_event", task.Id), (MissWorld.UserB, "sprk_event", task.Id));
        foreach (var row in _world.Outbox)
        {
            row.Attributes.Keys.Should().BeEquivalentTo(["ownerid", "sprk_kind", "sprk_envelope", "sprk_regardingrecordid", "sprk_regardingrecordtype"]);
            row.GetAttributeValue<string>("sprk_envelope").Should().Be(
                $"{{\"kind\":\"rules-notice\",\"regardingRecordId\":\"{task.Id:D}\",\"regardingRecordType\":\"sprk_event\",\"ruleKey\":\"\",\"outcomeKind\":\"task-unverified\"}}");
        }

        _world.Writes.Should().BeEmpty();
        _world.MissedActions.Should().BeEmpty();
        _world.Submitted.Should().BeEmpty();
        _world.RoleReads.Should().BeEmpty("no person but the assignees is looked for");
        ItemCode().Should().Be(Shown);
    }

    [Fact(DisplayName = "405ac: the words of the notice and of the two item codes, word for word; none says missed, and the item says that it stays")]
    public void TheWords()
    {
        RulesNoticeEnvelope.TaskUnverifiedOutcomeKind.Should().Be("task-unverified");
        RulesNoticeEnvelope.TaskUnverifiedText.Should().Be(
            "This Task appears to be overdue, but its record could not be verified. Please check it with your docketing team.");

        (MissDecision.TaskUnprovenCode, MissDecision.TaskUnprovenNobodyToldCode).Should().Be((Shown, NobodyTold));
        MissDecision.TaskUnprovenDetail.Should().Be(
            "This Task appears to be overdue, but its record could not be verified, so it was not marked Date passed. Open the Task and check it. " +
            "This item stays when the Task is verified later; the Task is then handled as any other.");
        MissDecision.TaskUnprovenNobodyToldDetail.Should().Be(
            "Nobody assigned to this Task could be told about it: it has no assignee, or no assignee who can be notified and can open it. Assign a person who can. " +
            MissDecision.TaskUnprovenDetail);
        foreach (var words in new[] { RulesNoticeEnvelope.TaskUnverifiedText, MissDecision.TaskUnprovenDetail, MissDecision.TaskUnprovenNobodyToldDetail })
            words.Should().NotContainEquivalentOf("missed");
    }

    // ── Once ──

    [Fact(DisplayName = "405ac: a later sweep reads the page and the item, and asks and sends nothing")]
    public async Task ALaterSweep_AsksNobodyAgain()
    {
        var task = Unverified(MissWorld.ContactA, MissWorld.ContactB);
        await SweepAsync();
        _world.Journal.Clear();
        _world.Queries.Clear();
        _world.Runs.Calls.Clear();
        var rowReads = 0;
        _world.OnRowRead = _ => rowReads++;
        _world.Links.FailLinkRead = true; // any read of a contact would now be a fault

        var run = await SweepAsync(NextSweep);

        run.Counts.Should().Equal(new Dictionary<string, int> { [Shown] = 1 });
        _world.Journal.Should().BeEmpty();
        (_world.Queries.Count, rowReads).Should().Be((1, 0));
        _world.Runs.Calls.Should().Equal("retrieve sprk_processingjob");
        _world.Status(task.Id).Should().Be(EventStatusCode.Open);
    }

    [Theory(DisplayName = "405ac must-not-fire: nobody is told twice: with another due date, another right or reason, after what is remembered expired, or with the cache lost")]
    [InlineData("the due date")]
    [InlineData("the right")]
    [InlineData("no seal")]
    [InlineData("nothing")]
    public async Task ToldOnce_WhateverChanges(string changed)
    {
        var task = Unverified(MissWorld.ContactA);
        await SweepAsync();
        switch (changed)
        {
            case "the due date":
                task[EventStateColumns.DueDate] = new DateTime(2027, 2, 20);
                break;
            case "the right":
                task[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, Guid.Parse("41100000-0000-4000-8000-0000000f0bad"));
                break;
            case "no seal":
                task[EngineEventColumns.EngineSeal] = null;
                break;
        }

        (await SweepAsync(NextSweep)).Failed.Should().Be(0);
        (await SweepAsync(TimeSpan.FromDays(3))).Failed.Should().Be(0);
        _world.Cursor = NewCache();
        (await SweepAsync(TimeSpan.FromDays(3) + NextSweep)).Failed.Should().Be(0);

        _world.Outbox.Should().ContainSingle();
        _world.Pings.Should().ContainSingle();
        _world.AccessAsked.Should().ContainSingle();
    }

    [Fact(DisplayName = "405ac must-not-fire: two sweeps at the same moment, both past the look-up, tell the person once")]
    public async Task ParallelSweeps_TellOnce()
    {
        Unverified(MissWorld.ContactA);
        _world.BeforeAccess = async () => (await SweepAsync()).Failed.Should().Be(0);

        var run = await SweepAsync();

        run.Failed.Should().Be(0);
        _world.Journal.Count(j => j == "outbox").Should().Be(2, "the test's premise: both tried");
        _world.Outbox.Should().ContainSingle();
        _world.Pings.Should().ContainSingle();
        ItemCode().Should().Be(Shown);
    }

    [Fact(DisplayName = "405ac must-fire: a person assigned later is told; the one told before is not told again")]
    public async Task APersonAssignedLater_IsTold()
    {
        var task = Unverified(MissWorld.ContactA);
        await SweepAsync();
        var writes = ItemWrites;
        _world.Assign(task, MissWorld.ContactA, MissWorld.ContactB);

        await SweepAsync(NextSweep);

        _world.Outbox.Select(o => o.Id).Should().Equal(NoticeRow(task, MissWorld.UserA), NoticeRow(task, MissWorld.UserB));
        ItemWrites.Should().Be(writes, "the answer did not change");
    }

    // ── Nobody can be told ──

    [Theory(DisplayName = "405ac must-fire: with no assignee, or none who can be told, nothing is sent and the one item says so; a later sweep writes nothing and asks nobody")]
    [InlineData("no assignee", null)]
    [InlineData("the slot holds no contact", null)]
    [InlineData("no user", MissNotifier.AssigneeUnresolvedCode)]
    [InlineData("external", NotifyHandler.Codes.RecipientExternal)]
    [InlineData("cannot read the Task", NotifyHandler.Codes.AccessRefused)]
    public async Task NobodyWhoCanBeTold_TheItemSaysSo(string @case, string? code)
    {
        var task = @case is "no assignee" or "the slot holds no contact" ? Unverified()
            : @case == "no user" ? Unverified(MissWorld.ContactWithNoUser)
            : Unverified(MissWorld.ContactA);
        switch (@case)
        {
            case "the slot holds no contact": task["sprk_assignedto"] = new EntityReference("account", MissWorld.ContactA); break;
            case "external": _world.ExternalUsers.Add(MissWorld.UserA); break;
            case "cannot read the Task": _world.AccessOf[MissWorld.UserA] = NotificationRecipientDecision.Refused; break;
        }

        var run = await SweepAsync();

        var expected = new Dictionary<string, int> { [Shown] = 1, [NobodyTold] = 1 };
        if (code is not null)
            expected[code] = 1;
        run.Counts.Should().Equal(expected);
        run.Failed.Should().Be(0);
        _world.Outbox.Should().BeEmpty();
        ItemCode().Should().Be(NobodyTold);
        _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Which.Message.Should().Contain(NobodyTold).And.Contain(task.Id.ToString());

        var writes = ItemWrites;
        _world.Journal.Clear();
        (await SweepAsync(NextSweep)).Counts.Should().Equal(new Dictionary<string, int> { [Shown] = 1, [NobodyTold] = 1 });
        ItemWrites.Should().Be(writes);
        _world.Journal.Should().BeEmpty();
    }

    [Fact(DisplayName = "405ac must-not-fire: one assignee who can be told is enough: the item does not say that nobody was")]
    public async Task OneOfTwoTold_IsNotNobody()
    {
        var task = Unverified(MissWorld.ContactA, MissWorld.ContactB);
        _world.AccessOf[MissWorld.UserA] = NotificationRecipientDecision.Refused;

        var run = await SweepAsync();

        run.Counts.Should().Equal(new Dictionary<string, int> { [NotifyHandler.Codes.AccessRefused] = 1, [Shown] = 1 });
        _world.Outbox.Select(o => o.Id).Should().Equal(NoticeRow(task, MissWorld.UserB));
        ItemCode().Should().Be(Shown);
    }

    [Fact(DisplayName = "405ac must-fire: the one item follows the answer: nobody, then a person assigned and told, then only one who cannot be told; one write each time and none between")]
    public async Task TheItem_FollowsTheAnswer()
    {
        var task = Unverified();
        await SweepAsync();
        ItemCode().Should().Be(NobodyTold);
        var writes = ItemWrites;

        _world.Assign(task, MissWorld.ContactA);
        await SweepAsync(NextSweep);
        await SweepAsync(2 * NextSweep);

        _world.Outbox.Should().ContainSingle();
        ItemCode().Should().Be(Shown);
        ItemWrites.Should().Be(writes + 1);

        _world.Assign(task, MissWorld.ContactWithNoUser);
        await SweepAsync(3 * NextSweep);
        await SweepAsync(4 * NextSweep);

        ItemCode().Should().Be(NobodyTold);
        ItemWrites.Should().Be(writes + 2);
    }

    [Fact(DisplayName = "405ac must-fire: an assignee who is given access is asked again after an hour, not at every sweep, and told")]
    public async Task AnAssigneeGivenAccessLater_IsTold()
    {
        Unverified(MissWorld.ContactA);
        _world.AccessOf[MissWorld.UserA] = NotificationRecipientDecision.Refused;
        await SweepAsync();
        _world.AccessOf[MissWorld.UserA] = NotificationRecipientDecision.Allowed;

        await SweepAsync(TimeSpan.FromMinutes(45));
        _world.AccessAsked.Should().ContainSingle();

        await SweepAsync(TimeSpan.FromMinutes(61));
        _world.Outbox.Should().ContainSingle();
        ItemCode().Should().Be(Shown);
    }

    // ── A fault is no answer ──

    [Theory(DisplayName = "405ac must-fire: a read or write that fails tells nobody, is counted for a retry and never recorded as nobody; the next sweep tells the person")]
    [InlineData("the assignee")]
    [InlineData("the Task")]
    [InlineData("external or not")]
    [InlineData("the access")]
    [InlineData("the outbox")]
    public async Task AFault_IsRetried_AndNeverNobody(string what)
    {
        var task = Unverified(MissWorld.ContactA);
        SetFault(what, true);

        var first = await SweepAsync();

        first.Counts.Should().Equal(new Dictionary<string, int> { [NoticeRetry] = 1, [Shown] = 1 });
        first.Failed.Should().Be(1);
        _world.Outbox.Should().BeEmpty();
        ItemCode().Should().Be(Shown);
        var writes = ItemWrites;

        SetFault(what, false);
        var second = await SweepAsync(NextSweep);

        second.Failed.Should().Be(0);
        _world.Outbox.Select(o => o.Id).Should().Equal(NoticeRow(task, MissWorld.UserA));
        ItemWrites.Should().Be(writes);
    }

    private void SetFault(string what, bool on)
    {
        switch (what)
        {
            case "the assignee":
                _world.Links.FailLinkRead = on;
                break;
            case "the Task":
                _world.OnRowRead = on ? _ => throw new TimeoutException("Simulated Task read fault") : null;
                break;
            case "external or not" when on:
                _world.ExternalReadFaults.Add(MissWorld.UserA);
                break;
            case "external or not":
                _world.ExternalReadFaults.Clear();
                break;
            case "the access":
                _world.AccessOf[MissWorld.UserA] = on ? NotificationRecipientDecision.Unverified : NotificationRecipientDecision.Allowed;
                break;
            case "the outbox" when on:
                _world.OutboxFaults.Add(MissWorld.UserA);
                break;
            default:
                _world.OutboxFaults.Clear();
                break;
        }
    }

    [Fact(DisplayName = "405ac must-not-fire: a refusal beside a fault is not nobody; an item that says nobody keeps saying so while the new assignee cannot be asked")]
    public async Task AFaultBesideAnAnswer_SettlesNothing()
    {
        var task = Unverified(MissWorld.ContactWithNoUser, MissWorld.ContactA);
        SetFault("the access", true);

        await SweepAsync();
        ItemCode().Should().Be(Shown);

        _world.Assign(task, MissWorld.ContactWithNoUser, MissWorld.ContactWithNoUser);
        await SweepAsync(NextSweep);
        ItemCode().Should().Be(NobodyTold);
        var writes = ItemWrites;

        _world.Assign(task, MissWorld.ContactA);
        (await SweepAsync(2 * NextSweep)).Failed.Should().Be(1);
        ItemCode().Should().Be(NobodyTold);
        ItemWrites.Should().Be(writes);
    }

    [Fact(DisplayName = "405ac must-fire: one assignee's fault holds back neither the other assignee nor another Task")]
    public async Task OneFault_HoldsNoOtherBack()
    {
        var task = Unverified(MissWorld.ContactA, MissWorld.ContactB);
        var other = Unverified(MissWorld.ContactB);
        var good = _world.AddTask(Yesterday, ruleKey: MissWorld.DeadlineRule, version: 1, member: "bar");
        _world.OutboxFaults.Add(MissWorld.UserA);

        var run = await SweepAsync();

        (run.Marked, run.Failed).Should().Be((1, 1));
        run.Counts.Should().Contain(NoticeRetry, 1).And.Contain(Shown, 2).And.NotContainKey(MissSweepService.RowFaultCode);
        _world.Outbox.Select(o => o.Id).Should().Contain([NoticeRow(task, MissWorld.UserB), NoticeRow(other, MissWorld.UserB)]);
        _world.Status(good.Id).Should().Be(EventStatusCode.Closed);
        _world.Runs.Runs.Should().HaveCount(2);
    }

    [Fact(DisplayName = "405ac must-fire: an item that could not be written holds no notice back; the next sweep writes what the answer was and asks nobody")]
    public async Task AFailedItem_HoldsNoNoticeBack()
    {
        Unverified(MissWorld.ContactA);
        var nobody = Unverified();
        var faults = 2;
        _world.BeforeRunOwner = Fault;
        Task Fault()
        {
            if (--faults > 0)
                _world.BeforeRunOwner = Fault;
            throw new TimeoutException("Simulated ownership read fault");
        }

        var first = await SweepAsync();

        first.Counts.Should().Equal(new Dictionary<string, int> { [MissSweepService.UnprovenRetryCode] = 2 });
        _world.Outbox.Should().ContainSingle();
        _world.Journal.Clear();

        (await SweepAsync(NextSweep)).Failed.Should().Be(0);

        _world.Journal.Should().BeEmpty();
        _world.Runs.Rows[MissRunId.ReviewItemOf(nobody.Id)].GetAttributeValue<string>(RunRecorder.ResultColumn).Should().Contain(NobodyTold);
    }

    [Fact(DisplayName = "405ac: with a cache that cannot be read or written the person is still told once and the item is written once")]
    public async Task AFaultingCache_TellsOnce()
    {
        Unverified(MissWorld.ContactA);
        var cache = new Mock<IDistributedCache>();
        cache.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("Simulated cache fault"));
        cache.Setup(c => c.SetAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<DistributedCacheEntryOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("Simulated cache fault"));
        _world.Cursor = cache.Object;

        (await SweepAsync()).Failed.Should().Be(0);
        var writes = ItemWrites;
        (await SweepAsync(NextSweep)).Failed.Should().Be(0);

        _world.Outbox.Should().ContainSingle();
        _world.Pings.Should().ContainSingle();
        ItemWrites.Should().Be(writes);
        ItemCode().Should().Be(Shown);
    }

    // ── Read again just before sending ──

    [Theory(DisplayName = "405ac must-not-fire: a Task that changed between the sweep's read and the sending gives no notice, and nobody is recorded as not told")]
    [InlineData("closed")]
    [InlineData("held for a confirmation")]
    [InlineData("due later")]
    [InlineData("verified")]
    [InlineData("this person is no longer assigned")]
    public async Task ATaskThatChanged_GivesNoNotice(string change)
    {
        var task = Unverified(MissWorld.ContactA);
        _world.OnRowRead = _ =>
        {
            switch (change)
            {
                case "closed":
                    task[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Closed);
                    task[EventStateColumns.StateCode] = new OptionSetValue(EventStatusCode.GetStateCode(EventStatusCode.Closed));
                    break;
                case "held for a confirmation":
                    task[EngineEventColumns.ConfirmationState] = new OptionSetValue((int)EngineConfirmationState.Pending);
                    break;
                case "due later":
                    task[EventStateColumns.DueDate] = new DateTime(2027, 6, 1);
                    break;
                case "verified":
                    task[EngineEventColumns.RuleVersion] = "1";
                    break;
                default:
                    _world.Assign(task, MissWorld.ContactB);
                    break;
            }
        };

        var run = await SweepAsync();

        run.Counts.Should().Equal(new Dictionary<string, int> { [Shown] = 1 });
        run.Failed.Should().Be(0);
        _world.Journal.Should().BeEmpty();
        _world.Outbox.Should().BeEmpty();
        ItemCode().Should().Be(Shown);
    }

    // ── Verified later ──

    [Fact(DisplayName = "405ac must-fire: a Task that is verified later has the ordinary notice, its Task date passed Action and its mark in full, beside the notice sent before")]
    public async Task ATaskVerifiedLater_HasTheOrdinaryPathInFull()
    {
        var task = Unverified(MissWorld.ContactA);
        await SweepAsync();
        task[EngineEventColumns.RuleVersion] = "1";

        var run = await SweepAsync(NextSweep);

        run.Marked.Should().Be(1);
        run.Counts.Should().BeEmpty();
        _world.Outbox.Select(o => o.Id).Should().Equal(
            NoticeRow(task, MissWorld.UserA), NotifyHandler.OutboxRowIdFor(MissNotifier.IntentKeyOf(task.Id, Yesterday), MissWorld.UserA));
        _world.Outbox[1].GetAttributeValue<string>("sprk_envelope").Should().Contain("\"task-missed\"").And.Contain(MissWorld.DeadlineRule);
        _world.MissedActions.Should().ContainSingle();
        _world.Submitted.Should().ContainSingle();
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
        ItemCode().Should().Be(Shown, "the item stays");
    }

    // ── The switches ──

    [Theory(DisplayName = "405ac must-not-fire: with a switch of the sweep off nothing is read or sent")]
    [InlineData("flag")]
    [InlineData("missSweep")]
    [InlineData("engine")]
    public async Task ASwitchOff_StopsIt(string which)
    {
        Unverified(MissWorld.ContactA);
        if (which == "flag")
            _world.Enabled = false;
        else
            _world.Settings = MissWorld.SettingsWith(which == "engine"
                ? """{"killSwitches":{"engine":false,"missSweep":true}}"""
                : """{"killSwitches":{"engine":true,"missSweep":false}}""");

        (await SweepAsync()).Ran.Should().BeFalse();

        _world.Queries.Should().BeEmpty();
        _world.Journal.Should().BeEmpty();
        _world.Outbox.Should().BeEmpty();
        _world.Runs.Calls.Should().BeEmpty();
    }

    private sealed class ClockOf(Func<DateTimeOffset> now) : Microsoft.Extensions.Internal.ISystemClock
    {
        public DateTimeOffset UtcNow => now();
    }
}
