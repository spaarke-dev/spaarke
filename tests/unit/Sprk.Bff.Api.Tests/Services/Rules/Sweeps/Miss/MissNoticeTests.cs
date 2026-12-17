using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;
using Sprk.Bff.Api.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;

/// <summary>
/// spaarke-rules-engine-r1 task 411d (uac-r2 ruling, path b): the miss notice. Each of the missed Task's slot assignees is told through THE
/// rules notice delivery (the Notify outcome's gates, in its order); the notice names only the Task; one row per (Task, due date, recipient).
/// Must-fire and must-not-fire for: a person-made row, an external recipient, a failed check, no assignee, a duplicate re-run, a moved due
/// date, the kill switch.
/// </summary>
public sealed class MissNoticeTests
{
    private static readonly DateTimeOffset Now = MissSweepServiceTests.NewYorkFiveAfterMidnight;
    private static readonly DateOnly Due = new(2027, 3, 1);

    private readonly MissWorld _world = new();

    [Fact(DisplayName = "411d (must not fire): each distinct slot assignee gets one notice naming only the Task, kind task-missed, checked on the Task")]
    public async Task EachAssignee_IsToldOnce_AboutTheTaskOnly()
    {
        var task = _world.AddTask(Due);
        _world.Assign(task, MissWorld.ContactA, MissWorld.ContactB, MissWorld.ContactA);

        var run = await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);

        run.Marked.Should().Be(1);
        run.Counts.Should().BeEmpty();
        _world.Outbox.Select(o => o.GetAttributeValue<EntityReference>("ownerid").Id).Should().BeEquivalentTo([MissWorld.UserA, MissWorld.UserB]);
        _world.Outbox.Select(o => o.Id).Should().BeEquivalentTo([RowOf(task.Id, Due, MissWorld.UserA), RowOf(task.Id, Due, MissWorld.UserB)]);
        _world.AccessAsked.Should().BeEquivalentTo([(MissWorld.UserA, "sprk_event", task.Id), (MissWorld.UserB, "sprk_event", task.Id)]);
        _world.Pings.Should().HaveCount(2);

        using var json = JsonDocument.Parse(_world.Outbox[0].GetAttributeValue<string>("sprk_envelope"));
        json.RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            ["kind", "regardingRecordId", "regardingRecordType", "ruleKey", "outcomeKind"], "the envelope names the Task only");
        json.RootElement.GetProperty("regardingRecordType").GetString().Should().Be("sprk_event");
        json.RootElement.GetProperty("regardingRecordId").GetString().Should().Be(task.Id.ToString("D"));
        json.RootElement.GetProperty("ruleKey").GetString().Should().Be(EventOutcomeTestData.RuleKey);
        json.RootElement.GetProperty("outcomeKind").GetString().Should().Be("task-missed");
        RulesNoticeEnvelope.TaskMissedOutcomeKind.Should().Be("task-missed");
    }

    [Fact(DisplayName = "411d: the gates run in the Notify outcome's order per recipient: lookup, external, access, outbox, ping; the notice precedes the mark")]
    public async Task TheGates_RunInTheNotifyOrder()
    {
        var task = _world.AddTask(Due);
        _world.Assign(task, MissWorld.ContactA);

        await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);

        _world.Journal.Should().Equal("lookup", "external", "access", "outbox", "ping", "mark");
    }

    [Theory(DisplayName = "411d (must fire): a stamped row a person made, or made for or on behalf of a person, is neither marked nor noticed")]
    [InlineData("created-by-a-person")]
    [InlineData("for-a-person")]
    [InlineData("on-behalf")]
    public async Task APersonMadeRow_IsNotNoticed(string @case)
    {
        var task = @case switch
        {
            "created-by-a-person" => _world.AddTask(Due, creator: MissWorld.Person),
            "for-a-person" => _world.AddTask(Due, forPerson: true),
            _ => _world.AddTask(Due, onBehalf: true),
        };
        _world.Assign(task, MissWorld.ContactA);

        var run = await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);

        run.Counts.Should().BeEmpty("the query leaves the row out (pass 1 F1); the decision would skip it too");
        _world.Journal.Should().BeEmpty("no lookup, no access check, no outbox row, no mark");
        _world.Outbox.Should().BeEmpty();
    }

    [Fact(DisplayName = "411d (must fire): an external recipient is skipped and counted; the other assignee is told and the Task is marked")]
    public async Task AnExternalRecipient_IsSkipped()
    {
        var task = _world.AddTask(Due);
        _world.Assign(task, MissWorld.ContactA, MissWorld.ContactB);
        _world.ExternalUsers.Add(MissWorld.UserA);

        var run = await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);

        run.Counts.Should().Equal(new Dictionary<string, int> { [NotifyHandler.Codes.RecipientExternal] = 1 });
        _world.Outbox.Select(o => o.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal(MissWorld.UserB);
        _world.AccessAsked.Select(a => a.User).Should().Equal([MissWorld.UserB], "the external skip comes before the access check");
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
    }

    [Fact(DisplayName = "411d (must fire): an access check answered Refused drops that recipient, counted; the Task is still marked")]
    public async Task ARefusedCheck_DropsTheRecipient()
    {
        var task = _world.AddTask(Due);
        _world.Assign(task, MissWorld.ContactA, MissWorld.ContactB);
        _world.AccessOf[MissWorld.UserA] = NotificationRecipientDecision.Refused;

        var run = await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);

        run.Counts.Should().Equal(new Dictionary<string, int> { [NotifyHandler.Codes.AccessRefused] = 1 });
        _world.Outbox.Select(o => o.GetAttributeValue<EntityReference>("ownerid").Id).Should().Equal(MissWorld.UserB);
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
    }

    [Fact(DisplayName = "411d (must fire): a check that could not be made leaves the Task unmarked for the next run, which tells and marks it once")]
    public async Task AnUnverifiedCheck_IsRetriedByTheNextRun()
    {
        var task = _world.AddTask(Due);
        _world.Assign(task, MissWorld.ContactA);
        _world.AccessOf[MissWorld.UserA] = NotificationRecipientDecision.Unverified;

        var first = await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);

        first.Counts.Should().Equal(new Dictionary<string, int> { [MissSweepService.NoticeRetryCode] = 1 });
        first.Failed.Should().Be(1);
        _world.Outbox.Should().BeEmpty();
        _world.Status(task.Id).Should().Be(EventStatusCode.Open, "a notice not settled leaves the Task for the next run");

        _world.AccessOf[MissWorld.UserA] = NotificationRecipientDecision.Allowed;
        var second = await _world.Sweep(Now.AddMinutes(15)).RunAsync("corr-2", CancellationToken.None);

        second.Marked.Should().Be(1);
        _world.Outbox.Should().ContainSingle();
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
    }

    [Fact(DisplayName = "411d, E-3: on the final delivery (two office-local days after the first attempt) a check that could not be made is a counted drop, and the Task is marked")]
    public async Task OnTheFinalDelivery_AnUnverifiedCheck_IsDropped()
    {
        var task = _world.AddTask(Due);
        _world.Assign(task, MissWorld.ContactA);
        _world.AccessOf[MissWorld.UserA] = NotificationRecipientDecision.Unverified;

        _world.FirstAttemptOn(task.Id, Due, new DateOnly(2027, 3, 2));

        var run = await _world.Sweep(Now.AddDays(2)).RunAsync("corr-1", CancellationToken.None);

        run.Counts.Should().Equal(new Dictionary<string, int> { [NotifyHandler.Codes.AccessUnverified] = 1 });
        _world.Outbox.Should().BeEmpty();
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
    }

    [Theory(DisplayName = "411d (must fire): no eligible assignee and no paralegal to fall back to is a coded, counted drop; the Task is still marked")]
    [InlineData("no-slots")]
    [InlineData("no-user")]
    [InlineData("non-contact")]
    public async Task NoEligibleAssignee_IsACountedDrop(string @case)
    {
        var task = _world.AddTask(Due);
        switch (@case)
        {
            case "no-user": _world.Assign(task, MissWorld.ContactWithNoUser); break;
            case "non-contact": task["sprk_assignedto"] = new EntityReference("account", MissWorld.ContactA); break;
        }

        var run = await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);

        var expected = new Dictionary<string, int>
        {
            [MissNotifier.NoAssigneeCode] = 1,
            [MissNotifier.FallbackCode] = 1,
            [MissNotifier.FallbackUnresolvedCode] = 1,
        };
        if (@case == "no-user")
            expected[MissNotifier.AssigneeUnresolvedCode] = 1;
        run.Counts.Should().Equal(expected);
        _world.Outbox.Should().BeEmpty();
        _world.AccessAsked.Should().BeEmpty();
        _world.Status(task.Id).Should().Be(EventStatusCode.Closed);
    }

    [Fact(DisplayName = "411d (must fire): a re-run after a mark that did not land never notifies twice")]
    public async Task ADuplicateReRun_NeverNotifiesTwice()
    {
        var task = _world.AddTask(Due);
        _world.Assign(task, MissWorld.ContactA);
        _world.ChangeBeforeWrite = task.Id;

        var first = await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);
        first.Counts.Should().ContainKey(MissSweepService.WriteConflictCode);
        _world.Outbox.Should().ContainSingle();

        var second = await _world.Sweep(Now.AddMinutes(15)).RunAsync("corr-2", CancellationToken.None);

        second.Marked.Should().Be(1);
        _world.Outbox.Should().ContainSingle("the deterministic row id of (Task, due date, recipient) is found delivered");
        _world.Pings.Should().ContainSingle();
        _world.AccessAsked.Should().ContainSingle("an already-delivered recipient is not re-judged");
    }

    [Fact(DisplayName = "411d (must not fire): a Task whose due date moved and is missed again is a new notice")]
    public async Task AMovedDueDate_IsANewNotice()
    {
        var task = _world.AddTask(Due);
        _world.Assign(task, MissWorld.ContactA);
        await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);

        // Reopened with a later due date, then missed again.
        var later = Due.AddDays(7);
        _world.Rows[task.Id][EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Open);
        _world.Rows[task.Id][EngineEventColumns.CompletionOutcome] = null;
        _world.Rows[task.Id][EventStateColumns.DueDate] = later.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        (await _world.Sweep(Now.AddDays(8)).RunAsync("corr-2", CancellationToken.None)).Marked.Should().Be(1);

        _world.Outbox.Select(o => o.Id).Should().Equal(RowOf(task.Id, Due, MissWorld.UserA), RowOf(task.Id, later, MissWorld.UserA));
    }

    [Theory(DisplayName = "411d (must fire): the deployment flag or a tenant kill switch off stops the notice as well as the mark")]
    [InlineData("flag")]
    [InlineData("missSweep")]
    [InlineData("engine")]
    public async Task ASwitchOff_StopsTheNotice(string which)
    {
        var task = _world.AddTask(Due);
        _world.Assign(task, MissWorld.ContactA);
        if (which == "flag")
            _world.Enabled = false;
        else
            _world.Settings = MissWorld.SettingsWith(which == "engine"
                ? """{"killSwitches":{"engine":false,"missSweep":true}}"""
                : """{"killSwitches":{"engine":true,"missSweep":false}}""");

        var run = await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);

        run.Ran.Should().BeFalse();
        _world.Journal.Should().BeEmpty();
        _world.Outbox.Should().BeEmpty();
    }

    [Fact(DisplayName = "411d: a watch item is neither marked nor noticed")]
    public async Task AWatchItem_IsNotNoticed()
    {
        var task = _world.AddTask(Due, member: "watch");
        _world.Assign(task, MissWorld.ContactA);

        await _world.Sweep(Now).RunAsync("corr-1", CancellationToken.None);

        _world.Journal.Should().BeEmpty();
    }

    private static Guid RowOf(Guid task, DateOnly due, Guid user) => NotifyHandler.OutboxRowIdFor(MissNotifier.IntentKeyOf(task, due), user);
}
