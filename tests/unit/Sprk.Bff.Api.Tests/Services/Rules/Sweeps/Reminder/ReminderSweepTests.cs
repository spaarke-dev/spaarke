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
using Sprk.Bff.Api.Tests.TestInfrastructure;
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

    [Fact(DisplayName = "412: a recipient who may not read the Task is not told; with nobody told, nothing is logged and the sweep tries again two hours later")]
    public async Task NobodyMayReadTheTask_IsTriedAgainLater()
    {
        _world.AddTask(Due);
        _world.Base.AccessOf[MissWorld.UserP] = NotificationRecipientDecision.Refused;

        await _world.TickAsync(Noon(4));
        var second = await _world.SweepAsync(Noon(4).AddMinutes(15));

        _world.Told.Should().BeEmpty();
        Logs.Should().Be(0);
        second.Queued.Should().Be(0);
        second.Counts.Should().Contain(ReminderSweepService.HeldCode, 1);

        _world.Base.AccessOf[MissWorld.UserP] = NotificationRecipientDecision.Allowed;
        await _world.TickAsync(Noon(4).AddHours(2));
        _world.Told.Should().Equal(MissWorld.UserP);
    }

    [Theory(DisplayName = "412: a lasting fault is held after the job's last attempt, not queued on every run, and never held past the due date")]
    [InlineData(4, false)]
    [InlineData(11, true)]
    public async Task ALastingFault_IsHeldAfterTheLastAttempt(int day, bool lastHours)
    {
        // 21:45: a two-hour hold would end at 23:45, just after the day's last sweep has looked.
        var at = lastHours ? Noon(day).AddHours(9).AddMinutes(45) : Noon(day);
        var task = _world.AddTask(Due);
        if (!lastHours)
            _world.AddRow(task, ReminderStore.KindSnooze, "P7D", MissWorld.UserA.ToString("D"), Due, until: Noon(3));
        _world.SetReminders(("P7D", InApp, "assignedParalegal1"), ("P7D", InApp, "assignedAttorney1"));
        _world.AssignAttorney();
        _world.Base.AccessOf[MissWorld.UserP] = NotificationRecipientDecision.Unverified;
        _world.Base.AccessOf[MissWorld.UserA] = NotificationRecipientDecision.Unverified;
        await _world.SweepAsync(at);
        var jobs = _world.Base.Submitted.ToList();
        jobs.Should().HaveCount(lastHours ? 1 : 2);

        foreach (var job in jobs)
            (await _world.RunAsync(job, at)).Status.Should().Be(JobStatus.Failed);
        (await _world.SweepAsync(at.AddMinutes(15))).Queued.Should().Be(jobs.Count, "the job's own retries are not over");

        foreach (var job in jobs)
        {
            job.DeliveryCount = JobContract.MaxDeliveryCount;
            (await _world.RunAsync(job, at)).Status.Should().Be(JobStatus.Failed);
        }

        (await _world.SweepAsync(at.AddMinutes(30))).Queued.Should().Be(lastHours ? 1 : 0);
        if (!lastHours)
            (await _world.SweepAsync(at.AddHours(2))).Queued.Should().Be(2);
    }

    [Fact(DisplayName = "412: a paralegal named on the due date, after a run that reached nobody, is still told that day")]
    public async Task SomeoneAssignedLate_IsStillTold()
    {
        _world.AddTask(Due);
        _world.Base.Paralegal = null;
        await _world.TickAsync(Noon(11).AddHours(-3));
        _world.Told.Should().BeEmpty();

        _world.Base.Paralegal = MissWorld.ParalegalContact;
        await _world.TickAsync(Noon(11).AddHours(-1));
        _world.Told.Should().Equal(MissWorld.UserP);
    }

    [Fact(DisplayName = "412 acceptance 4: a dispatch horizon shorter than the longest reminder does not silence it")]
    public async Task AShortHorizon_NeverSilencesAReminder()
    {
        _world.SettingsBody = ReminderWorld.Body().Replace("P90D", "P3D");
        _world.AddTask(Due, ReminderWorld.MandatoryMember);

        await _world.TickAsync(Noon(4));

        _world.Told.Should().Equal(MissWorld.UserP);
    }

    [Fact(DisplayName = "412: Tasks beyond one run's pages are read by the next run, then from the start again")]
    public async Task ALargeSet_IsReadAcrossRuns()
    {
        _world.Limits.PageSize = 2;
        _world.Limits.MaxPagesPerRun = 1;
        for (var i = 0; i < 3; i++)
            _world.AddTask(Due);

        var first = await _world.SweepAsync(Noon(4));
        var second = await _world.SweepAsync(Noon(4));

        (first.Read, first.Queued, second.Read, second.Queued).Should().Be((2, 2, 1, 1));
        _world.Base.Submitted.Select(j => j.SubjectId).Should().OnlyHaveUniqueItems();
        (await _world.SweepAsync(Noon(4))).Read.Should().Be(2);
    }

    [Theory(DisplayName = "412: a Task that closes or moves while the delivery is running stops the remaining notices")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATaskThatChangesDuringTheDelivery_StopsTheRest(bool closes)
    {
        _world.SetReminders(("P7D", InApp, "assignedParalegal1"), ("P7D", InApp, "assignedAttorney1"));
        _world.AssignAttorney();
        var task = _world.AddTask(Due);
        await _world.SweepAsync(Noon(4));
        _world.Base.OnAccess = user =>
        {
            var changed = new Entity(task.LogicalName, task.Id);
            foreach (var (column, value) in task.Attributes)
                changed[column] = value;
            if (closes)
                changed[EventStateColumns.StateCode] = new OptionSetValue(1);
            else
                changed[EventStateColumns.DueDate] = Due.AddDays(3).ToDateTime(TimeOnly.MinValue);
            _world.Base.Rows[task.Id] = changed;
        };

        await _world.RunAsync(_world.Base.Submitted.Single(), Noon(4));

        _world.Told.Should().Equal(MissWorld.UserA);
    }

    [Fact(DisplayName = "412: a snooze delivery stopped because the Task moved is not recorded as delivered: it is sent when the date moves back")]
    public async Task ASnoozeStoppedByAChange_IsNotSettled()
    {
        var task = _world.AddTask(Due);
        _world.AddRow(task, ReminderStore.KindSnooze, "P7D", MissWorld.UserP.ToString("D"), Due, until: Noon(5));
        await _world.SweepAsync(Noon(5));
        var job = _world.Base.Submitted.Single(j => j.IdempotencyKey.Contains(MissWorld.UserP.ToString("D"), StringComparison.Ordinal));
        _world.OnRowRead = () =>
        {
            // The job's own plan has been made; the Task moves before the check for the person.
            _world.Base.Rows[task.Id] = Moved(task, Due.AddDays(3));
        };

        await _world.RunAsync(job, Noon(5));
        _world.Told.Should().BeEmpty();

        _world.OnRowRead = null;
        _world.Base.Rows[task.Id] = Moved(task, Due);
        await _world.TickAsync(Noon(5).AddMinutes(15));
        _world.Told.Should().Equal(MissWorld.UserP);
    }

    private static Entity Moved(Entity task, DateOnly due)
    {
        var changed = new Entity(task.LogicalName, task.Id);
        foreach (var (column, value) in task.Attributes)
            changed[column] = value;
        changed[EventStateColumns.DueDate] = due.ToDateTime(TimeOnly.MinValue);
        return changed;
    }

    [Theory(DisplayName = "412 (uac-r2): a fault in any lookup of a delivery is retried, on the last attempt too, and never recorded as delivered")]
    [InlineData("settings", false)]
    [InlineData("settings", true)]
    [InlineData("identity", false)]
    [InlineData("identity", true)]
    [InlineData("task", false)]
    [InlineData("task", true)]
    [InlineData("rows", false)]
    [InlineData("rows", true)]
    [InlineData("origin", false)]
    [InlineData("origin", true)]
    [InlineData("source action", false)]
    [InlineData("source action", true)]
    [InlineData("contact", false)]
    [InlineData("contact", true)]
    [InlineData("binding column", false)]
    [InlineData("binding column", true)]
    [InlineData("group", false)]
    [InlineData("group", true)]
    [InlineData("fallback contact", false)]
    [InlineData("fallback contact", true)]
    [InlineData("second task read", false)]
    [InlineData("second task read", true)]
    [InlineData("external", false)]
    [InlineData("external", true)]
    [InlineData("access", false)]
    [InlineData("access", true)]
    [InlineData("outbox", false)]
    [InlineData("outbox", true)]
    [InlineData("log", false)]
    [InlineData("log", true)]
    public async Task AFaultInAnyLookup_IsRetried(string lookup, bool snoozed)
    {
        if (lookup == "group")
        {
            _world.SetReminders(("P7D", InApp, "DOCKETING_TEAM"));
            _world.SettingsBody = _world.SettingsBody.TrimEnd()[..^1]
                + ""","noticeGroups":{"groups":[{"role":"DOCKETING_TEAM","teamId":"41200000-0000-4000-8000-0000000000d1"}]}}""";
        }
        else if (lookup == "fallback contact")
        {
            _world.SetReminders(("P7D", InApp, "assignedAttorney1"));
        }

        var task = _world.AddTask(Due);
        if (snoozed)
            _world.AddRow(task, ReminderStore.KindSnooze, "P7D", MissWorld.UserP.ToString("D"), Due, until: Noon(5));
        await _world.SweepAsync(Noon(5));
        var job = _world.Base.Submitted.Single(j => j.IdempotencyKey.Contains(MissWorld.UserP.ToString("D"), StringComparison.Ordinal) == snoozed);
        var body = _world.SettingsBody;
        var fail = _world.FailLookup(lookup);

        foreach (var attempt in new[] { 1, JobContract.MaxDeliveryCount })
        {
            job.DeliveryCount = attempt;
            (await _world.RunAsync(job, Noon(5))).Status.Should().Be(JobStatus.Failed, $"attempt {attempt}");
            Logs.Should().Be(0);
            _world.Rows.Should().NotContain(r => r.Contains(ReminderStore.DeliveredOnColumn));
        }

        fail.Hits.Should().BePositive("the fault was reached");
        fail.On = false;
        _world.SettingsBody = body;
        job.DeliveryCount = 1;
        (await _world.RunAsync(job, Noon(5))).Status.Should().Be(JobStatus.Completed);
        _world.Told.Should().Equal(MissWorld.UserP);
        _world.Rows.Should().ContainSingle(r => r.Contains(ReminderStore.DeliveredOnColumn));
    }

    [Theory(DisplayName = "412 (uac-r2): a month reminder clamped to a month end is sent on its day, never a day early and never twice")]
    [InlineData("P1M", "2027-02-28", "2027-03-29")]
    [InlineData("P1M", "2027-02-28", "2027-03-30")]
    [InlineData("P1M", "2027-02-28", "2027-03-31")]
    [InlineData("P1M", "2028-02-29", "2028-03-29")]
    [InlineData("P1M", "2028-02-29", "2028-03-30")]
    [InlineData("P1M", "2028-02-29", "2028-03-31")]
    [InlineData("P1M", "2027-04-30", "2027-05-31")]
    [InlineData("P1Y", "2027-02-28", "2028-02-29")]
    public async Task AMonthEndReminder_IsSentOnItsDayOnce(string before, string fires, string dueDate)
    {
        // UTC+14: for its first 14 hours the office's day is still yesterday in UTC, where the read range used to end too soon.
        _world.SettingsBody = ReminderWorld.Body().Replace("P90D", "P3D");
        _world.SetReminders((before, InApp, "assignedParalegal1"));
        var task = _world.AddTask(DateOnly.Parse(dueDate, System.Globalization.CultureInfo.InvariantCulture));
        task[EngineEventColumns.OfficeTimeZone] = "Pacific/Kiritimati";
        task.Sealed();
        var midnight = new DateTimeOffset(DateOnly.Parse(fires, System.Globalization.CultureInfo.InvariantCulture).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(14));

        await _world.TickAsync(midnight.AddMinutes(-5));
        _world.Told.Should().BeEmpty("the day has not begun in the office");

        await _world.TickAsync(midnight.AddMinutes(5));
        _world.Told.Should().Equal(MissWorld.UserP);

        await _world.TickAsync(midnight.AddMinutes(20));
        await _world.TickAsync(midnight.AddDays(1));
        _world.Told.Should().Equal(MissWorld.UserP);
        Logs.Should().Be(1);
    }

    [Fact(DisplayName = "412: a delivery job left over when the sweep is switched off reads neither the Task nor the reminder table")]
    public async Task ALeftOverJob_WhenOff_ReadsNothing()
    {
        _world.AddTask(Due);
        await _world.SweepAsync(Noon(4));
        var reads = _world.RowReads;
        _world.Enabled = false;

        (await _world.RunAsync(_world.Base.Submitted.Single(), Noon(4))).Status.Should().Be(JobStatus.Completed);

        _world.RowReads.Should().Be(reads);
        _world.Told.Should().BeEmpty();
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

    [Theory(DisplayName = "412: a release that cannot be read now, or is broken, is a retry, never 'nothing due'; a member missing from it is counted")]
    [InlineData((int)ReleaseContentState.Pending)]
    [InlineData((int)ReleaseContentState.Broken)]
    public async Task AnUnreadableRelease_IsRetried(int state)
    {
        _world.AddTask(Due);
        await _world.SweepAsync(Noon(4));
        var readable = _world.Release;
        _world.Release = new ReleaseContentRead((ReleaseContentState)state);
        var unreadable = await _world.SweepAsync(Noon(4));
        unreadable.Failed.Should().Be(2, "the look-ahead and the Task are both reported");
        unreadable.Counts.Should().NotContainKey(ReminderPlanner.RuleUnresolvedCode);
        (await _world.RunAsync(_world.Base.Submitted.Single(), Noon(4))).Status.Should().Be(JobStatus.Failed);
        _world.Release = readable;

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
        run.Failed.Should().Be(enabled ? 1 : 0, "settings that cannot be read are a failed run, a switch that is off is not");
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
