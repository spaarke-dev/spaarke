using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Sweeps.Reminder;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Reminder;

/// <summary>
/// spaarke-rules-engine-r1 task 412 (uac-r2 review 2026-12-22): who a reminder reaches when a Task is reassigned, a person snoozes or loses
/// access, a lookup faults or two jobs overlap. Synthetic data.
/// </summary>
public sealed class ReminderRecipientTests
{
    private const ParametersDelivery InApp = ParametersDelivery.InApp;
    private const string Attorney = "assignedAttorney1";
    private const string Paralegal = "assignedParalegal1";
    private static readonly DateOnly Due = new(2027, 3, 11);
    private readonly ReminderWorld _world = new();

    /// <summary>Noon in New York (UTC-5) on that day of March 2027.</summary>
    private static DateTimeOffset Noon(int march) => new(2027, 3, march, 17, 0, 0, TimeSpan.Zero);

    private List<Entity> Logs => _world.Rows.Where(r => r.GetAttributeValue<string>(ReminderStore.RecipientKeyColumn) == ReminderResolver.AllKey).ToList();

    private Entity Snooze(Entity task, Guid person, DateTimeOffset until) =>
        _world.AddRow(task, ReminderStore.KindSnooze, "P7D", person.ToString("D"), Due, until: until);

    // ── The Task's current assignees ──

    [Fact(DisplayName = "412 (uac-r2 ruling): a Task assigned to A and reassigned to B reminds B, not A, also when the reminder was already queued")]
    public async Task AReassignedTask_RemindsItsCurrentAssignee()
    {
        _world.SetReminders(("P7D", InApp, Attorney));
        _world.AssignAttorney(); // the source Action's record still names A
        var task = _world.AddTask(Due);
        _world.Base.Assign(task, MissWorld.ContactA);
        await _world.SweepAsync(Noon(4));
        _world.Base.Assign(task, MissWorld.ContactB);

        (await _world.RunAsync(_world.Base.Submitted.Single(), Noon(4))).Status.Should().Be(JobStatus.Completed);

        _world.Told.Should().Equal(MissWorld.UserB);
    }

    [Fact(DisplayName = "412 (uac-r2 ruling): with nobody assigned, the role of the source Action's record is reminded")]
    public async Task AnUnassignedTask_RemindsTheRole()
    {
        _world.SetReminders(("P7D", InApp, Attorney));
        _world.AssignAttorney();
        _world.AddTask(Due);

        await _world.TickAsync(Noon(4));

        _world.Told.Should().Equal(MissWorld.UserA);
    }

    [Fact(DisplayName = "412 (uac-r2 ruling): a role the rule names in addition is told beside the assignees, and each assignee is told")]
    public async Task ARoleNamedInAddition_IsStillTold()
    {
        _world.SetReminders(("P7D", InApp, Attorney), ("P7D", InApp, Paralegal));
        var task = _world.AddTask(Due);
        _world.Base.Assign(task, MissWorld.ContactA, MissWorld.ContactB);

        await _world.TickAsync(Noon(4));

        _world.Told.Should().BeEquivalentTo([MissWorld.UserA, MissWorld.UserB, MissWorld.UserP]);
    }

    [Fact(DisplayName = "412: a Task reassigned while its delivery runs is not sent to the old assignee; the retry tells the new one")]
    public async Task AReassignmentDuringTheDelivery_IsRetried()
    {
        var task = _world.AddTask(Due);
        _world.Base.Assign(task, MissWorld.ContactA);
        _world.SetReminders(("P7D", InApp, Attorney));
        await _world.SweepAsync(Noon(4));
        var job = _world.Base.Submitted.Single();
        _world.OnRowRead = () => _world.Base.Assign(task, MissWorld.ContactB);

        (await _world.RunAsync(job, Noon(4))).Status.Should().Be(JobStatus.Failed);
        _world.Told.Should().BeEmpty();
        Logs.Should().BeEmpty();

        (await _world.RunAsync(job, Noon(4))).Status.Should().Be(JobStatus.Completed);
        _world.Told.Should().Equal(MissWorld.UserB);
    }

    [Fact(DisplayName = "412: an assignee who may not read the Task is not told; the reminder falls back to Assigned Paralegal 1")]
    public async Task AnAssigneeWithoutAccess_FallsBack()
    {
        _world.SetReminders(("P7D", InApp, Attorney));
        var task = _world.AddTask(Due);
        _world.Base.Assign(task, MissWorld.ContactB);
        _world.Base.AccessOf[MissWorld.UserB] = NotificationRecipientDecision.Refused;

        await _world.TickAsync(Noon(4));

        _world.Told.Should().Equal(MissWorld.UserP);
    }

    [Theory(DisplayName = "412: two reminders whose dates have both passed on one day give one notice, assigned or not")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoOffsetsOnOneDay_GiveOneNotice(bool assigned)
    {
        _world.SetReminders(("P14D", InApp, Attorney), ("P7D", InApp, Attorney));
        _world.AssignAttorney();
        var task = _world.AddTask(Due);
        if (assigned)
            _world.Base.Assign(task, MissWorld.ContactA);

        await _world.TickAsync(Noon(5));
        await _world.TickAsync(Noon(5).AddMinutes(15));

        _world.Told.Should().Equal(MissWorld.UserA);
        Logs.Should().ContainSingle();
    }

    // ── Snoozes ──

    [Fact(DisplayName = "412 (uac-r2): a snoozing person who loses access does not silence the reminder: the snooze ends and the reminder falls back")]
    public async Task ASnoozeWhosePersonLosesAccess_DoesNotSilenceTheReminder()
    {
        _world.SetReminders(("P7D", InApp, Attorney));
        _world.AssignAttorney();
        var task = _world.AddTask(Due);
        var snooze = Snooze(task, MissWorld.UserA, Noon(5));
        await _world.TickAsync(Noon(4));
        _world.Base.AccessOf[MissWorld.UserA] = NotificationRecipientDecision.Refused;

        await _world.TickAsync(Noon(5));
        _world.Told.Should().BeEmpty();
        snooze.GetAttributeValue<OptionSetValue>("statecode").Value.Should().Be(1);
        snooze.GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(2);
        snooze.Contains(ReminderStore.DeliveredOnColumn).Should().BeFalse("nothing was delivered");

        await _world.TickAsync(Noon(5).AddHours(2).AddMinutes(15));
        _world.Told.Should().Equal(MissWorld.UserP);
        Logs.Should().ContainSingle();
    }

    [Fact(DisplayName = "412: while the only recipient has snoozed, the fallback person is not told")]
    public async Task TheOnlyRecipientSnoozed_TellsNobodyElse()
    {
        _world.SetReminders(("P7D", InApp, Attorney));
        _world.AssignAttorney();
        Snooze(_world.AddTask(Due), MissWorld.UserA, Noon(6));

        await _world.TickAsync(Noon(4));
        await _world.TickAsync(Noon(5));
        _world.Told.Should().BeEmpty();

        await _world.TickAsync(Noon(6));
        _world.Told.Should().Equal(MissWorld.UserA);
    }

    [Fact(DisplayName = "412: a reminder snoozed a second time on the same day is delivered again")]
    public async Task ASecondSnoozeOnTheSameDay_IsDelivered()
    {
        var snooze = Snooze(_world.AddTask(Due), MissWorld.UserP, Noon(5));
        await _world.TickAsync(Noon(5));
        _world.Told.Should().HaveCount(1);

        snooze[ReminderStore.SnoozeUntilColumn] = Noon(5).AddHours(3).UtcDateTime;
        await _world.TickAsync(Noon(5).AddHours(1));
        _world.Told.Should().HaveCount(1);
        await _world.TickAsync(Noon(5).AddHours(3));

        _world.Told.Should().Equal(MissWorld.UserP, MissWorld.UserP);
    }

    // ── Faults, the Task's link, groups ──

    [Theory(DisplayName = "412: one recipient who cannot be read does not stop the other, and is told by the retry")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OneRecipientsFault_IsRetried(bool assigned)
    {
        _world.SetReminders(("P7D", InApp, Attorney), ("P7D", InApp, Paralegal));
        _world.AssignAttorney();
        var task = _world.AddTask(Due);
        if (assigned)
            _world.Base.Assign(task, MissWorld.ContactA);
        await _world.SweepAsync(Noon(4));
        var job = _world.Base.Submitted.Single();
        _world.FailContactRead = MissWorld.ContactA;

        (await _world.RunAsync(job, Noon(4))).Status.Should().Be(JobStatus.Failed);
        _world.Told.Should().Equal(MissWorld.UserP);
        Logs.Should().BeEmpty();

        _world.FailContactRead = null;
        (await _world.RunAsync(job, Noon(4))).Status.Should().Be(JobStatus.Completed);
        _world.Told.Should().Equal(MissWorld.UserP, MissWorld.UserA);
        Logs.Should().ContainSingle();
    }

    [Theory(DisplayName = "412: a Task whose intent key is not its source Action's reminds nobody, its assignee and the fallback included")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnIntentKeyOfAnotherAction_RemindsNobody(bool assigned)
    {
        var task = _world.AddTask(Due);
        if (assigned)
            _world.Base.Assign(task, MissWorld.ContactA);
        task[EngineEventColumns.IntentKey] = "not-the-key-of-this-action";

        await _world.TickAsync(Noon(4));

        _world.Told.Should().BeEmpty();
        Logs.Should().BeEmpty();
    }

    [Fact(DisplayName = "412: of a notice group, the enabled member is told and the disabled one is not")]
    public async Task AGroup_TellsItsEnabledMembers()
    {
        _world.SetReminders(("P7D", InApp, "DOCKETING_TEAM"));
        _world.SetGroup((MissWorld.UserA, false), (MissWorld.UserB, true));
        _world.AddTask(Due);

        await _world.TickAsync(Noon(4));

        _world.Told.Should().Equal(MissWorld.UserA);
    }

    // ── The log row ──

    [Fact(DisplayName = "412: the delivery-log row carries the Task, offset, due date and recipient key, the job, the channel and the owner team")]
    public async Task TheLogRow_IsComplete()
    {
        var task = _world.AddTask(Due);

        await _world.TickAsync(Noon(4));

        var row = Logs.Should().ContainSingle().Subject;
        row.GetAttributeValue<EntityReference>(ReminderStore.EventColumn).Should().Be(new EntityReference("sprk_event", task.Id));
        row.GetAttributeValue<string>(ReminderStore.OffsetColumn).Should().Be("P7D");
        row.GetAttributeValue<DateTime>(ReminderStore.DueDateColumn).Should().Be(Due.ToDateTime(TimeOnly.MinValue));
        row.GetAttributeValue<string>(ReminderStore.DeliveryJobIdColumn).Should().Be(_world.Base.Submitted.Single().JobId.ToString("D"));
        row.GetAttributeValue<OptionSetValue>(ReminderStore.ChannelColumn).Value.Should().Be(ReminderStore.ChannelInApp);
        row.GetAttributeValue<DateTime>(ReminderStore.DeliveredOnColumn).Should().Be(Noon(4).UtcDateTime);
        row.GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("team", _world.Owner.OwningTeamId!.Value));
        row.Contains(ReminderStore.KindColumn).Should().BeFalse("an empty kind is a delivery-log row");
    }

    [Fact(DisplayName = "412 (uac-r2): two jobs of one reminder that overlap tell the person once and both complete; the second log row meets the unique key")]
    public async Task TwoOverlappingJobs_LogOnce()
    {
        _world.AddTask(Due);
        await _world.SweepAsync(Noon(4));
        await _world.SweepAsync(Noon(4));
        var jobs = _world.Base.Submitted.ToList();
        jobs.Should().HaveCount(2);
        Task<JobOutcome>? second = null;
        _world.Base.OnAccess = _ =>
        {
            _world.Base.OnAccess = null;
            second = _world.RunAsync(jobs[1], Noon(4)); // the whole second job runs while the first is still sending
        };

        (await _world.RunAsync(jobs[0], Noon(4))).Status.Should().Be(JobStatus.Completed);
        (await second!).Status.Should().Be(JobStatus.Completed);

        _world.KeyClashes.Should().Be(1);
        _world.Told.Should().Equal(MissWorld.UserP);
        Logs.Should().ContainSingle();
    }

    [Fact(DisplayName = "412 (uac-r2): without the reminder table the sweep and a queued job fail with that code, and nobody is told")]
    public async Task AMissingTable_IsNamed()
    {
        _world.AddTask(Due);
        await _world.SweepAsync(Noon(4));
        _world.TableMissing = true;

        var run = await _world.SweepAsync(Noon(4));
        run.Failed.Should().Be(1);
        run.Ran.Should().BeFalse();
        run.SwitchCode.Should().Be("reminder.table_missing");
        var job = await _world.RunAsync(_world.Base.Submitted.Single(), Noon(4));
        job.Status.Should().Be(JobStatus.Failed);
        job.ErrorMessage.Should().Be("reminder.table_missing");
        _world.Told.Should().BeEmpty();
    }

    [Theory(DisplayName = "412: across a clock change the reminder is due from the office's own midnight, seven calendar days before")]
    [InlineData("2027-03-18", "2027-03-11T05:00:00Z")] // the change (14 March) is between the reminder and the due date
    [InlineData("2027-03-21", "2027-03-14T05:00:00Z")] // the reminder is on the day of the change
    [InlineData("2027-03-22", "2027-03-15T04:00:00Z")] // both are after it
    public async Task AClockChange_DoesNotMoveTheReminder(string due, string from)
    {
        _world.AddTask(DateOnly.Parse(due, System.Globalization.CultureInfo.InvariantCulture));
        var start = DateTimeOffset.Parse(from, System.Globalization.CultureInfo.InvariantCulture);

        (await _world.SweepAsync(start.AddMinutes(-1))).Queued.Should().Be(0);
        (await _world.SweepAsync(start)).Queued.Should().Be(1);
    }
}
