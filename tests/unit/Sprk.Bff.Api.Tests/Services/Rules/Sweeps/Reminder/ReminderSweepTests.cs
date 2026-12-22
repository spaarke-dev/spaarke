using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Rules.Sweeps.Reminder;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Reminder;

/// <summary>
/// spaarke-rules-engine-r1 task 412 (FR-22): the sweep, the delivery job and the notices, over one in-memory store. The recipient of the test
/// set is Assigned Paralegal 1 of the source Action's matter (<see cref="MissWorld.UserP"/>). Synthetic data.
/// </summary>
public sealed class ReminderSweepTests
{
    private const ParametersDelivery InApp = ParametersDelivery.InApp;
    private static readonly DateOnly Due = new(2027, 3, 11);
    private readonly ReminderWorld _world = new();

    /// <summary>Noon in New York (UTC-5) on that day of March 2027.</summary>
    private static DateTimeOffset Noon(int march) => new(2027, 3, march, 17, 0, 0, TimeSpan.Zero);

    private int Logs => _world.Rows.Count(r => r.GetAttributeValue<string>(ReminderStore.RecipientKeyColumn) == ReminderResolver.AllKey);

    [Fact(DisplayName = "412 acceptance 1: due in 10 days with a 7-day reminder: one delivery, on day 3, about the Task, logged once")]
    public async Task ASevenDayReminder_IsDeliveredOnceOnDayThree()
    {
        var task = _world.AddTask(Due);
        for (var day = 1; day <= 11; day++)
        {
            await _world.TickAsync(Noon(day));
            await _world.TickAsync(Noon(day).AddMinutes(15));
            _world.Told.Should().HaveCount(day < 4 ? 0 : 1, "day {0}", day);
        }

        _world.Told.Should().Equal(MissWorld.UserP);
        _world.Base.Submitted.Should().ContainSingle("a logged reminder is not queued again");
        Logs.Should().Be(1);
        _world.Base.AccessAsked.Should().Equal((MissWorld.UserP, "sprk_event", task.Id));
        using var envelope = JsonDocument.Parse(_world.Base.Outbox[0].GetAttributeValue<string>("sprk_envelope"));
        envelope.RootElement.GetProperty("outcomeKind").GetString().Should().Be("reminder");
        envelope.RootElement.GetProperty("regardingRecordId").GetString().Should().Be(task.Id.ToString("D"));
    }

    [Fact(DisplayName = "412 acceptance 2: the due date moves after the job is queued: the old job sends nothing; the new date gets its own reminder")]
    public async Task AMovedDueDate_StopsTheQueuedReminder()
    {
        var task = _world.AddTask(Due);
        await _world.SweepAsync(Noon(4));
        var stale = _world.Base.Submitted.Single();
        _world.Base.Rows[task.Id][EventStateColumns.DueDate] = Due.AddDays(5).ToDateTime(TimeOnly.MinValue);

        (await _world.RunAsync(stale, Noon(4))).Status.Should().Be(JobStatus.Completed);
        _world.Told.Should().BeEmpty();

        await _world.TickAsync(Noon(8));
        _world.Told.Should().BeEmpty();
        await _world.TickAsync(Noon(9));
        _world.Told.Should().Equal(MissWorld.UserP);
    }

    [Theory(DisplayName = "412: a Task closed, suppressed or switched off after the job is queued sends nothing")]
    [InlineData("closed")]
    [InlineData("suppressed")]
    [InlineData("killSwitch")]
    [InlineData("flag")]
    public async Task AChangeAfterQueueing_IsHonoured(string change)
    {
        var task = _world.AddTask(Due);
        await _world.SweepAsync(Noon(4));
        switch (change)
        {
            case "closed":
                _world.Base.Rows[task.Id][EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Closed);
                _world.Base.Rows[task.Id][EventStateColumns.StateCode] = new OptionSetValue(EventStatusCode.GetStateCode(EventStatusCode.Closed));
                break;
            case "suppressed":
                _world.AddRow(task, ReminderStore.KindSuppress, "P7D", ReminderResolver.TaskKey, Due);
                break;
            case "killSwitch":
                _world.SettingsBody = ReminderWorld.Body(sweep: false);
                break;
            default:
                _world.Enabled = false;
                break;
        }

        (await _world.RunAsync(_world.Base.Submitted.Single(), Noon(4))).Status.Should().Be(JobStatus.Completed);

        _world.Told.Should().BeEmpty();
        Logs.Should().Be(0);
    }

    [Fact(DisplayName = "412 acceptance 3 (owner 2026-12-22): a snooze holds back only that person, who is told at the snoozed time, once")]
    public async Task ASnooze_IsPerPerson()
    {
        _world.SetReminders(("P7D", InApp, "assignedParalegal1"), ("P7D", InApp, "assignedAttorney1"));
        _world.AssignAttorney();
        var task = _world.AddTask(Due);
        _world.AddRow(task, ReminderStore.KindSnooze, "P7D", MissWorld.UserP.ToString("D"), Due, until: Noon(6));

        await _world.TickAsync(Noon(4));
        _world.Told.Should().Equal([MissWorld.UserA], "the other recipient is not held back");
        await _world.TickAsync(Noon(5));
        _world.Told.Should().HaveCount(1);
        await _world.TickAsync(Noon(6));
        await _world.TickAsync(Noon(6).AddMinutes(15));

        _world.Told.Should().Equal(MissWorld.UserA, MissWorld.UserP);
    }

    [Fact(DisplayName = "412: a snooze row of someone who is not a recipient tells only the recipients")]
    public async Task ASnooze_OfAPersonWhoIsNotARecipient_SendsThemNothing()
    {
        var task = _world.AddTask(Due);
        _world.AddRow(task, ReminderStore.KindSnooze, "P7D", MissWorld.UserB.ToString("D"), Due, until: Noon(5));

        await _world.TickAsync(Noon(5));

        _world.Told.Should().Equal(MissWorld.UserP);
    }

    [Theory(DisplayName = "412 acceptance 4: a suppressed set is silent, but a Mandatory rule's minimum reminder is still sent")]
    [InlineData(ReminderWorld.RecommendedMember, 0)]
    [InlineData(ReminderWorld.MandatoryMember, 1)]
    public async Task ASuppressedSet_NeverSilencesMandatory(string member, int told)
    {
        _world.SettingsBody = ReminderWorld.Body(suppressed: "\"STD\"");
        _world.AddTask(Due, member);

        await _world.TickAsync(Noon(4));

        _world.Told.Should().HaveCount(told);
    }

    [Fact(DisplayName = "412 acceptance 5: a digest reminder queues nothing and sends no notice (the Daily Briefing lists the open Task)")]
    public async Task ADigestReminder_SendsNoNotice()
    {
        _world.SetReminders(("P7D", ParametersDelivery.Digest, "assignedParalegal1"));
        _world.AddTask(Due);

        var run = await _world.SweepAsync(Noon(4));

        run.Queued.Should().Be(0);
        run.Counts.Should().Contain(ReminderResolver.DigestCode, 1);
    }

    [Fact(DisplayName = "412 acceptance 6: a second sweep before the first job ran, and a job run again after its log write failed, deliver one notice")]
    public async Task ADuplicateRun_DeliversOnce()
    {
        _world.AddTask(Due);
        await _world.SweepAsync(Noon(4));
        await _world.SweepAsync(Noon(4).AddMinutes(15));
        var jobs = _world.Base.Submitted;
        jobs.Should().HaveCount(2);
        jobs[1].IdempotencyKey.Should().Be(jobs[0].IdempotencyKey);

        // The first log write fails (no owner), so only the outbox row id can stop the second notice.
        _world.Owner = RecordOwnerResolution.Refused("owner.test", "no owner now");
        (await _world.RunAsync(jobs[0], Noon(4))).Status.Should().Be(JobStatus.Failed);
        _world.Owner = RecordOwnerResolution.Owned(Guid.NewGuid());
        await _world.RunAsync(jobs[0], Noon(4));
        await _world.RunAsync(jobs[1], Noon(4));

        _world.Told.Should().Equal(MissWorld.UserP);
        Logs.Should().Be(1);
    }

    [Fact(DisplayName = "412: one recipient's fault is retried and does not stop the others; the retry tells nobody twice")]
    public async Task ARecipientFault_IsRetried()
    {
        _world.SetReminders(("P7D", InApp, "assignedParalegal1"), ("P7D", InApp, "assignedAttorney1"));
        _world.AssignAttorney();
        _world.AddTask(Due);
        _world.Base.ExternalReadFaults.Add(MissWorld.UserA);

        (await _world.TickAsync(Noon(4))).Single().Status.Should().Be(JobStatus.Failed);
        _world.Told.Should().Equal(MissWorld.UserP);
        Logs.Should().Be(0, "the reminder is not settled yet");

        _world.Base.ExternalReadFaults.Clear();
        (await _world.TickAsync(Noon(4).AddMinutes(15))).Single().Status.Should().Be(JobStatus.Completed);
        _world.Told.Should().Equal(MissWorld.UserP, MissWorld.UserA);
        Logs.Should().Be(1);
    }

    [Fact(DisplayName = "412: a recipient who may not read the Task is not told; with nobody told, nothing is logged and the sweep waits a day")]
    public async Task NobodyMayReadTheTask_IsLeftForADay()
    {
        _world.AddTask(Due);
        _world.Base.AccessOf[MissWorld.UserP] = NotificationRecipientDecision.Refused;

        await _world.TickAsync(Noon(4));
        var second = await _world.SweepAsync(Noon(4).AddMinutes(15));

        _world.Told.Should().BeEmpty();
        Logs.Should().Be(0);
        second.Queued.Should().Be(0);
        second.Counts.Should().Contain(ReminderSweepService.HeldCode, 1);
    }

    [Fact(DisplayName = "412: a reminder that was sent but could not be logged is not queued again on every run")]
    public async Task SentButNotLogged_IsHeldForADay()
    {
        _world.AddTask(Due);
        _world.Owner = RecordOwnerResolution.Refused("owner.test", "no owner now");

        (await _world.TickAsync(Noon(4))).Single().Status.Should().Be(JobStatus.Failed);
        var next = await _world.SweepAsync(Noon(4).AddMinutes(15));

        _world.Told.Should().Equal(MissWorld.UserP);
        next.Queued.Should().Be(0);
    }

    [Fact(DisplayName = "412: more reminder rows than one read returns are read in halves, so no Suppress row is lost")]
    public async Task ManyRows_AreAllRead()
    {
        var first = _world.AddTask(Due);
        var second = _world.AddTask(Due);
        foreach (var task in new[] { first, second })
        {
            for (var i = 0; i < ReminderStore.MaxRows / 2; i++)
                _world.AddRow(task, ReminderStore.KindSnooze, "P7D", Guid.NewGuid().ToString("D"), Due.AddDays(-30), until: Noon(1));
            _world.AddRow(task, ReminderStore.KindSuppress, "P7D", ReminderResolver.TaskKey, Due);
        }

        var run = await _world.SweepAsync(Noon(4));

        run.Read.Should().Be(2);
        run.Queued.Should().Be(0, "both Suppress rows are the last of their Task's rows, so a short read would miss one");
    }

    [Theory(DisplayName = "412 (uac-r2 condition 5): a Task that turns Secure between queueing and sending: no access, no notice; an unknown answer is retried")]
    [InlineData(NotificationRecipientDecision.Refused, JobStatus.Completed)]
    [InlineData(NotificationRecipientDecision.Unverified, JobStatus.Failed)]
    public async Task ATaskThatTurnsSecureAfterQueueing_TellsNobody(NotificationRecipientDecision access, JobStatus status)
    {
        _world.AddTask(Due);
        await _world.SweepAsync(Noon(4));
        _world.Base.AccessOf[MissWorld.UserP] = access;

        (await _world.RunAsync(_world.Base.Submitted.Single(), Noon(4))).Status.Should().Be(status);

        _world.Told.Should().BeEmpty();
        Logs.Should().Be(0);
    }

    [Theory(DisplayName = "412 (uac-r2): the Task-wide delivery and a due snooze are independent, in either order: each person is told once")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheTwoDeliveries_InEitherOrder_TellEachPersonOnce(bool snoozeFirst)
    {
        _world.SetReminders(("P7D", InApp, "assignedParalegal1"), ("P7D", InApp, "assignedAttorney1"));
        _world.AssignAttorney();
        var task = _world.AddTask(Due);
        _world.AddRow(task, ReminderStore.KindSnooze, "P7D", MissWorld.UserP.ToString("D"), Due, until: Noon(4));
        await _world.SweepAsync(Noon(5));
        var jobs = _world.Base.Submitted.ToList();
        jobs.Should().HaveCount(2);

        foreach (var job in snoozeFirst ? Enumerable.Reverse(jobs) : jobs)
            (await _world.RunAsync(job, Noon(5))).Status.Should().Be(JobStatus.Completed);
        await _world.TickAsync(Noon(5).AddMinutes(15));

        _world.Told.Should().BeEquivalentTo([MissWorld.UserA, MissWorld.UserP]);
    }

    [Fact(DisplayName = "412 (uac-r2): a snooze that arrives while the delivery is running holds that person back and nobody else")]
    public async Task ASnoozeDuringTheDelivery_IsHonoured()
    {
        _world.SetReminders(("P7D", InApp, "assignedParalegal1"), ("P7D", InApp, "assignedAttorney1"));
        _world.AssignAttorney();
        var task = _world.AddTask(Due);
        await _world.SweepAsync(Noon(4));

        // UserA is told first (recipients go in id order); the paralegal's snooze lands while UserA's access is being checked.
        _world.Base.OnAccess = user =>
        {
            if (user == MissWorld.UserA)
                _world.AddRow(task, ReminderStore.KindSnooze, "P7D", MissWorld.UserP.ToString("D"), Due, until: Noon(6));
        };
        await _world.RunAsync(_world.Base.Submitted.Single(), Noon(4));
        _world.Told.Should().Equal(MissWorld.UserA);

        _world.Base.OnAccess = null;
        await _world.TickAsync(Noon(6));
        _world.Told.Should().Equal(MissWorld.UserA, MissWorld.UserP);
    }

    [Fact(DisplayName = "412: a role that names nobody falls back to Assigned Paralegal 1")]
    public async Task AnEmptyRole_FallsBackToTheParalegal()
    {
        _world.SetReminders(("P7D", InApp, "assignedAttorney1"));
        _world.AddTask(Due);

        await _world.TickAsync(Noon(4));

        _world.Told.Should().Equal(MissWorld.UserP);
    }

    [Fact(DisplayName = "412 (K3): a reminder row the application did not write is ignored; so is a Task another user created")]
    public async Task RowsOfOthers_AreIgnored()
    {
        var task = _world.AddTask(Due);
        _world.AddRow(task, ReminderStore.KindSuppress, "P7D", ReminderResolver.TaskKey, Due, creator: MissWorld.Person);
        _world.AddTask(Due, creator: MissWorld.Person);

        var run = await _world.SweepAsync(Noon(4));

        run.Read.Should().Be(1);
        run.Queued.Should().Be(1);
    }

    [Fact(DisplayName = "412: a release that cannot be read now is a retry, never 'nothing due'; a member missing from it is counted")]
    public async Task AnUnreadableRelease_IsRetried()
    {
        _world.AddTask(Due);
        _world.Release = new ReleaseContentRead(ReleaseContentState.Pending);
        (await _world.SweepAsync(Noon(4))).Failed.Should().Be(1);

        _world.SetReminders(("P7D", InApp, "assignedParalegal1"));
        _world.AddTask(Due, "no-such-member");
        var run = await _world.SweepAsync(Noon(4));
        run.Counts.Should().Contain(ReminderPlanner.RuleUnresolvedCode, 1);
        run.Queued.Should().Be(1);
    }

    [Fact(DisplayName = "412: the office's own midnight decides, not UTC's")]
    public async Task TheOfficeDateDecides()
    {
        _world.AddTask(Due);

        (await _world.SweepAsync(new DateTimeOffset(2027, 3, 4, 4, 55, 0, TimeSpan.Zero))).Queued.Should().Be(0, "it is still 3 March in New York");
        (await _world.SweepAsync(new DateTimeOffset(2027, 3, 4, 5, 5, 0, TimeSpan.Zero))).Queued.Should().Be(1);
    }

    [Theory(DisplayName = "412: off by flag or by unreadable settings: nothing is read or queued")]
    [InlineData(false, ReminderSwitch.DeploymentOffCode)]
    [InlineData(true, ReminderSwitch.SettingsUnavailableCode)]
    public async Task Off_ReadsNothing(bool enabled, string code)
    {
        _world.AddTask(Due);
        _world.Enabled = enabled;
        _world.SettingsBody = "{}";

        var run = await _world.SweepAsync(Noon(4));

        run.Ran.Should().BeFalse();
        run.SwitchCode.Should().Be(code);
        _world.Base.Queries.Should().BeEmpty();
        _world.RowReads.Should().Be(0, "the table does not exist before task 700");
    }

    [Theory(DisplayName = "412: an unreadable payload is poisoned, never retried")]
    [InlineData("""{"taskId":"00000000-0000-0000-0000-000000000000","offset":"P7D","dueDate":"2027-03-11"}""")]
    [InlineData("""{"taskId":"41200000-0000-4000-8000-000000000001","offset":"7 days","dueDate":"2027-03-11"}""")]
    [InlineData("""{"taskId":"41200000-0000-4000-8000-000000000001","offset":"P7D","dueDate":"11/03/2027"}""")]
    [InlineData("""{"taskId":"41200000-0000-4000-8000-000000000001","offset":"P7D","dueDate":"2027-03-11","person":"41200000-0000-4000-8000-00000000000a"}""")]
    [InlineData("[]")]
    public async Task ABadPayload_IsPoisoned(string payload)
    {
        var job = new JobContract { JobId = Guid.NewGuid(), JobType = ReminderDeliveryJobHandler.JobTypeName, Payload = JsonDocument.Parse(payload) };

        (await _world.RunAsync(job, Noon(4))).Status.Should().Be(JobStatus.Poisoned);
    }
}
