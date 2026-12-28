using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Rules.Sweeps.Reminder;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Reminder;

/// <summary>
/// spaarke-rules-engine-r1 #4473: what a person asks of a Task's reminders, over the same store, planner, sweep and delivery job as
/// <see cref="ReminderSweepTests"/>, so "accepted" is proven by what is then sent. The route's own access checks: ReminderRequestAuthTests.
/// </summary>
public sealed class ReminderRequestTests
{
    private const ParametersDelivery InApp = ParametersDelivery.InApp;
    private static readonly DateOnly Due = new(2027, 3, 11);
    private static readonly Guid Editor = Guid.Parse("44730000-0000-4000-8000-0000000000e1");
    private readonly ReminderWorld _world = new();

    /// <summary>Noon in New York (UTC-5) on that day of March 2027.</summary>
    private static DateTimeOffset Noon(int march) => new(2027, 3, march, 17, 0, 0, TimeSpan.Zero);

    private Task<(ReminderRequestResponse? Value, ReminderRequestRefusal? Refusal)> SnoozeAsync(
        Entity task, string? until, DateTimeOffset now, Guid? person = null, string offset = "P7D") =>
        _world.AskAsync(now, s => s.SnoozeAsync(task.Id, offset, new ReminderSnoozeRequest(until), person ?? MissWorld.UserP, CancellationToken.None));

    private Task<(ReminderRequestResponse? Value, ReminderRequestRefusal? Refusal)> SnoozeAsync(Entity task, DateTimeOffset until, DateTimeOffset now, Guid? person = null) =>
        SnoozeAsync(task, until.ToString("O"), now, person);

    private Task<(ReminderRequestResponse? Value, ReminderRequestRefusal? Refusal)> SuppressAsync(Entity task, DateTimeOffset now, string offset = "P7D") =>
        _world.AskAsync(now, s => s.SuppressAsync(task.Id, offset, Editor, CancellationToken.None));

    private Task<(ReminderRequestResponse? Value, ReminderRequestRefusal? Refusal)> OverrideAsync(
        Entity task, string offset, string? role, DateTimeOffset now) =>
        _world.AskAsync(now, s => s.OverrideAsync(task.Id, offset, new ReminderOverrideRequest(role), Editor, CancellationToken.None));

    private Entity Row(string key) => _world.Rows.Single(r => r.GetAttributeValue<string>(ReminderStore.RecipientKeyColumn) == key);

    // ── Snooze ──

    [Fact(DisplayName = "4473: a snooze is the caller's own row, owned and attributed, and moves only their reminder")]
    public async Task ASnooze_MovesOnlyTheCallersReminder()
    {
        _world.AssignAttorney();
        _world.SetReminders(("P7D", InApp, "assignedParalegal1"), ("P7D", InApp, "assignedAttorney1"));
        var task = _world.AddTask(Due);

        var answer = await SnoozeAsync(task, "2027-03-06T12:00:00.9-05:00", Noon(3));

        answer.Refusal.Should().BeNull();
        answer.Value.Should().Be(new ReminderRequestResponse(task.Id, "P7D", "2027-03-11", "snooze", Noon(6)));
        var row = _world.Rows.Should().ContainSingle().Subject;
        row.GetAttributeValue<string>(ReminderStore.RecipientKeyColumn).Should().Be(MissWorld.UserP.ToString("D"));
        row.GetAttributeValue<EntityReference>("sprk_createdbyperson").Id.Should().Be(MissWorld.UserP);
        row.GetAttributeValue<EntityReference>("ownerid").Should().NotBeNull();
        row.GetAttributeValue<DateTime>(ReminderStore.SnoozeUntilColumn).Should().Be(Noon(6).UtcDateTime, "Dataverse keeps whole seconds");

        await _world.TickAsync(Noon(4));
        _world.Told.Should().Equal(MissWorld.UserA);
        await _world.TickAsync(Noon(6).AddMinutes(5));
        _world.Told.Should().Equal(MissWorld.UserA, MissWorld.UserP);
    }

    [Theory(DisplayName = "4473: a snooze time that could not be honoured is refused, new or changed, and nothing is written")]
    [InlineData("2027-03-05T16:59:59Z", ReminderRequestCodes.SnoozePast)]
    [InlineData("2027-03-05T17:00:00Z", ReminderRequestCodes.SnoozePast)]
    [InlineData("2027-03-12T03:00:01Z", ReminderRequestCodes.SnoozeTooLate)]
    [InlineData("2027-04-01T17:00:00Z", ReminderRequestCodes.SnoozeTooLate)]
    [InlineData("2027-03-08T12:00:00", ReminderRequestCodes.InvalidRequest)]
    [InlineData("tomorrow", ReminderRequestCodes.InvalidRequest)]
    [InlineData("03/08/2027 09:00 -05:00", ReminderRequestCodes.InvalidRequest)]
    [InlineData("09:00Z", ReminderRequestCodes.InvalidRequest)]
    [InlineData(null, ReminderRequestCodes.InvalidRequest)]
    public async Task ASnoozeTime_IsChecked(string? until, string code)
    {
        var task = _world.AddTask(Due);
        (await SnoozeAsync(task, until, Noon(5))).Refusal!.ErrorCode.Should().Be(code);
        _world.Rows.Should().BeEmpty();

        await SnoozeAsync(task, Noon(8), Noon(5));
        (await SnoozeAsync(task, until, Noon(5))).Refusal!.ErrorCode.Should().Be(code);
        _world.Rows.Single().GetAttributeValue<DateTime>(ReminderStore.SnoozeUntilColumn).Should().Be(Noon(8).UtcDateTime);
    }

    [Fact(DisplayName = "4473: the latest time the route accepts is one the sweep honours")]
    public async Task TheLatestSnooze_IsSent()
    {
        var task = _world.AddTask(Due);
        var latest = new DateTimeOffset(2027, 3, 11, 22, 0, 0, TimeSpan.FromHours(-5));

        (await SnoozeAsync(task, latest, Noon(5))).Refusal.Should().BeNull();
        await _world.TickAsync(Noon(5));
        _world.Told.Should().BeEmpty();
        await _world.TickAsync(latest);
        _world.Told.Should().Equal(MissWorld.UserP);
    }

    [Fact(DisplayName = "4473: a snooze to a time before the reminder's own day is refused; that day is accepted")]
    public async Task ASnoozeBeforeTheReminder_IsRefused()
    {
        var task = _world.AddTask(Due, ReminderWorld.MandatoryMember);
        (await SnoozeAsync(task, "2027-03-03T23:59:59-05:00", Noon(1))).Refusal!.ErrorCode.Should().Be(ReminderRequestCodes.SnoozeTooEarly);
        (await SnoozeAsync(task, "2027-03-04T00:00:00-05:00", Noon(1))).Refusal.Should().BeNull();
    }

    [Fact(DisplayName = "4473: a snooze that was ended or delivered is set again on the same row: active, with no delivery left on it")]
    public async Task AnEndedSnooze_IsReactivated()
    {
        var task = _world.AddTask(Due);
        await SnoozeAsync(task, Noon(5), Noon(4));
        await _world.TickAsync(Noon(5).AddMinutes(1));
        var row = _world.Rows.Should().ContainSingle().Subject;
        row.Contains(ReminderStore.DeliveredOnColumn).Should().BeTrue();
        row["statecode"] = new OptionSetValue(1);
        row["statuscode"] = new OptionSetValue(2);

        (await SnoozeAsync(task, Noon(7), Noon(6))).Refusal.Should().BeNull();

        _world.Rows.Should().ContainSingle().Which.Should().BeSameAs(row);
        row.GetAttributeValue<OptionSetValue>("statecode").Value.Should().Be(0);
        row.GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(1);
        foreach (var column in new[] { ReminderStore.DeliveredOnColumn, ReminderStore.DeliveryJobIdColumn, ReminderStore.ChannelColumn })
            row.Contains(column).Should().BeFalse(column);
        await _world.TickAsync(Noon(7).AddMinutes(1));
        _world.Told.Should().Equal(MissWorld.UserP, MissWorld.UserP);
    }

    [Theory(DisplayName = "4473 (uac-r2): snoozed again while the delivery settles the old snooze: the new snooze stays due and is sent")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASnoozeDuringSettling_IsNotOverwritten(bool delivered)
    {
        var task = _world.AddTask(Due);
        await SnoozeAsync(task, Noon(5), Noon(4));
        if (!delivered)
            _world.Base.AccessOf[MissWorld.UserP] = Sprk.Bff.Api.Services.Ai.Nodes.NotificationRecipientDecision.Refused;
        _world.BeforeRowUpdate = () =>
        {
            _world.BeforeRowUpdate = null;
            SnoozeAsync(task, Noon(7), Noon(5).AddMinutes(1)).GetAwaiter().GetResult().Refusal.Should().BeNull();
        };

        await _world.TickAsync(Noon(5).AddMinutes(1));

        _world.BeforeRowUpdate.Should().BeNull("the delivery tried to settle the snooze");
        var row = Row(MissWorld.UserP.ToString("D"));
        row.GetAttributeValue<DateTime>(ReminderStore.SnoozeUntilColumn).Should().Be(Noon(7).UtcDateTime);
        row.GetAttributeValue<OptionSetValue>("statecode").Value.Should().Be(0);
        row.Contains(ReminderStore.DeliveredOnColumn).Should().BeFalse();

        _world.Base.AccessOf.Remove(MissWorld.UserP);
        var before = _world.Told.Count;
        await _world.TickAsync(Noon(7).AddMinutes(1));
        _world.Told.Skip(before).Should().Equal(MissWorld.UserP);
    }

    [Fact(DisplayName = "4473: two requests for one row: the second reads again and wins; one that never settles is a 409 and writes nothing")]
    public async Task ARequestThatRaces_IsTriedAgain()
    {
        var task = _world.AddTask(Due);
        await SnoozeAsync(task, Noon(6), Noon(4));
        var row = _world.Rows.Single();
        var writes = 0;
        _world.BeforeRowUpdate = () =>
        {
            if (++writes == 1)
                _world.Touch(row);
        };
        (await SnoozeAsync(task, Noon(7), Noon(4))).Refusal.Should().BeNull();
        writes.Should().Be(2);
        row.GetAttributeValue<DateTime>(ReminderStore.SnoozeUntilColumn).Should().Be(Noon(7).UtcDateTime);

        _world.BeforeRowUpdate = () => _world.Touch(row);
        var refused = (await SnoozeAsync(task, Noon(8), Noon(4))).Refusal!;
        refused.Status.Should().Be(409);
        refused.ErrorCode.Should().Be(ReminderRequestCodes.Changed);
        row.GetAttributeValue<DateTime>(ReminderStore.SnoozeUntilColumn).Should().Be(Noon(7).UtcDateTime);
    }

    [Fact(DisplayName = "4473: a key held by a row another writer made is never changed or trusted: 409")]
    public async Task AForeignRow_IsNotTouched()
    {
        var task = _world.AddTask(Due);
        var foreign = _world.AddRow(task, ReminderStore.KindSnooze, "P7D", MissWorld.UserP.ToString("D"), Due, Noon(6), creator: Guid.NewGuid());

        (await SnoozeAsync(task, Noon(7), Noon(4))).Refusal!.Status.Should().Be(409);
        foreign.GetAttributeValue<DateTime>(ReminderStore.SnoozeUntilColumn).Should().Be(Noon(6).UtcDateTime);
        _world.KeyClashes.Should().BePositive();
    }

    // ── Suppress and override ──

    [Fact(DisplayName = "4473: a suppressed reminder is not sent, also after the due date moves; an override with no role takes it back")]
    public async Task ASuppression_HoldsUntilItIsTakenBack()
    {
        var task = _world.AddTask(Due);
        (await SuppressAsync(task, Noon(3))).Value!.Kind.Should().Be("suppress");
        (await SuppressAsync(task, Noon(3))).Refusal.Should().BeNull("asking twice is the same request");
        _world.Rows.Should().ContainSingle();
        Row(ReminderResolver.TaskKey).GetAttributeValue<EntityReference>("sprk_createdbyperson").Id.Should().Be(Editor);

        await _world.TickAsync(Noon(4));
        _world.Base.Rows[task.Id][EventStateColumns.DueDate] = Due.AddDays(1).ToDateTime(TimeOnly.MinValue);
        await _world.TickAsync(Noon(5));
        _world.Told.Should().BeEmpty();

        (await OverrideAsync(task, "P7D", null, Noon(5))).Refusal.Should().BeNull();
        await _world.TickAsync(Noon(5).AddMinutes(15));
        _world.Told.Should().Equal(MissWorld.UserP);
    }

    [Fact(DisplayName = "4473: a Mandatory rule's own reminder cannot be suppressed; one a person added to it can")]
    public async Task AMandatoryReminder_CannotBeSuppressed()
    {
        var task = _world.AddTask(Due, ReminderWorld.MandatoryMember);
        var refused = (await SuppressAsync(task, Noon(3))).Refusal!;
        refused.Status.Should().Be(422);
        refused.ErrorCode.Should().Be(ReminderRequestCodes.Mandatory);
        _world.Rows.Should().BeEmpty();

        (await OverrideAsync(task, "P8D", null, Noon(2))).Refusal.Should().BeNull();
        (await SuppressAsync(task, Noon(2), "P8D")).Refusal.Should().BeNull();
        await _world.TickAsync(Noon(3));
        _world.Told.Should().BeEmpty();
        await _world.TickAsync(Noon(4));
        _world.Told.Should().Equal(MissWorld.UserP);
    }

    [Fact(DisplayName = "4473: an override adds a reminder for a role, and only for a role this environment can notify")]
    public async Task AnOverride_AddsAReminder()
    {
        _world.SetGroup((MissWorld.UserB, false));
        var task = _world.AddTask(Due);
        foreach (var unknown in new[] { "NOBODY", "assignedToExternal", ReminderResolver.AssigneesRole, MissWorld.UserB.ToString("D") })
            (await OverrideAsync(task, "P8D", unknown, Noon(2))).Refusal!.ErrorCode.Should().Be(ReminderRequestCodes.RoleUnknown, unknown);
        _world.Rows.Should().BeEmpty();

        (await OverrideAsync(task, "P8D", "DOCKETING_TEAM", Noon(2))).Value!.RecipientRole.Should().Be("DOCKETING_TEAM");
        await _world.TickAsync(Noon(3));
        _world.Told.Should().Equal(MissWorld.UserB);
    }

    [Theory(DisplayName = "4473: an override the sweep does not read far enough ahead for is refused; the setting or the release reaches it")]
    [InlineData("P90D", true)]
    [InlineData("P6M", true)]
    [InlineData("P7M", false)]
    [InlineData("P1Y", false)]
    [InlineData("P99999Y", false)]
    public async Task AnOverrideTooFarAhead_IsRefused(string offset, bool accepted)
    {
        _world.SetReminders(("P7D", InApp, "assignedParalegal1"), ("P6M", InApp, "assignedParalegal1"));
        var answer = await OverrideAsync(_world.AddTask(new DateOnly(2027, 12, 1)), offset, "assignedAttorney1", Noon(2));
        (answer.Refusal is null).Should().Be(accepted, answer.Refusal?.ErrorCode);
        if (!accepted)
            answer.Refusal!.ErrorCode.Should().BeOneOf(ReminderRequestCodes.OffsetTooFar, ReminderRequestCodes.InvalidRequest);
    }

    [Fact(DisplayName = "4473: an override of a reminder already sent for this due date is a 409, because nobody more would be told")]
    public async Task AnOverrideAfterDelivery_IsRefused()
    {
        var task = _world.AddTask(Due);
        await _world.TickAsync(Noon(4));
        var refused = (await OverrideAsync(task, "P7D", "assignedAttorney1", Noon(5))).Refusal!;
        refused.Status.Should().Be(409);
        refused.ErrorCode.Should().Be(ReminderRequestCodes.AlreadyDelivered);
        _world.Rows.Should().ContainSingle("only the delivery log");
    }

    [Fact(DisplayName = "4473: on an assigned Task, a role that fills its slots is refused (it means the people assigned); another role is told")]
    public async Task AnOverrideToASlotRole_IsRefused()
    {
        _world.AssignAttorney();
        _world.SetGroup((MissWorld.UserB, false));
        var task = _world.AddTask(Due);
        _world.Base.Assign(task, MissWorld.ContactA);

        var refused = (await OverrideAsync(task, "P7D", "assignedAttorney1", Noon(3))).Refusal!;
        refused.Status.Should().Be(422);
        refused.ErrorCode.Should().Be(ReminderRequestCodes.RoleIsAssignees);
        _world.Rows.Should().BeEmpty();
        (await OverrideAsync(task, "P7D", "DOCKETING_TEAM", Noon(3))).Refusal.Should().BeNull();
        await _world.TickAsync(Noon(4));
        _world.Told.Should().Contain(MissWorld.UserB);
    }

    [Fact(DisplayName = "4473: an override whose day has passed is refused when a nearer reminder took its place, and sent when none did")]
    public async Task ASupersededOverride_IsRefused()
    {
        _world.SetGroup((MissWorld.UserB, false));
        var task = _world.AddTask(Due);
        await _world.TickAsync(Noon(4));
        (await OverrideAsync(task, "P14D", null, Noon(5))).Refusal!.ErrorCode.Should().Be(ReminderRequestCodes.Superseded);
        _world.Rows.Should().ContainSingle("only the delivery log");

        (await OverrideAsync(task, "P14D", "DOCKETING_TEAM", Noon(5))).Refusal.Should().BeNull();
        await _world.TickAsync(Noon(5));
        _world.Told.Should().Equal(MissWorld.UserP, MissWorld.UserB);
    }

    [Fact(DisplayName = "4473: a digest reminder is never sent, so it cannot be snoozed or given a recipient; its suppression can be taken back")]
    public async Task ADigestReminder_IsRefused()
    {
        _world.SetGroup((MissWorld.UserB, false));
        _world.SetReminders(("P7D", ParametersDelivery.Digest, "assignedParalegal1"));
        var task = _world.AddTask(Due);
        (await SnoozeAsync(task, Noon(6), Noon(4))).Refusal!.ErrorCode.Should().Be(ReminderRequestCodes.DigestOnly);
        (await OverrideAsync(task, "P7D", "DOCKETING_TEAM", Noon(3))).Refusal!.ErrorCode.Should().Be(ReminderRequestCodes.DigestOnly);
        _world.Rows.Should().BeEmpty();

        (await SuppressAsync(task, Noon(3))).Refusal.Should().BeNull();
        (await OverrideAsync(task, "P7D", null, Noon(3))).Refusal.Should().BeNull();
    }

    [Fact(DisplayName = "4473: a suppression made after the delivery can be taken back, twice if asked, and the next due date is reminded")]
    public async Task ASuppressionAfterDelivery_CanBeTakenBack()
    {
        var task = _world.AddTask(Due);
        await _world.TickAsync(Noon(4));
        (await SuppressAsync(task, Noon(5))).Refusal.Should().BeNull();
        (await OverrideAsync(task, "P7D", null, Noon(5))).Refusal.Should().BeNull();
        (await OverrideAsync(task, "P7D", null, Noon(5))).Refusal.Should().BeNull();

        _world.Base.Rows[task.Id][EventStateColumns.DueDate] = Due.AddDays(10).ToDateTime(TimeOnly.MinValue);
        await _world.TickAsync(Noon(14));
        _world.Told.Should().Equal(MissWorld.UserP, MissWorld.UserP);
    }

    [Fact(DisplayName = "4473: a recipient named while the reminder is being delivered is told too: the delivery is retried, not logged without them")]
    public async Task AnOverrideDuringTheDelivery_IsHonoured()
    {
        _world.SetGroup((MissWorld.UserB, false));
        var task = _world.AddTask(Due);
        await _world.SweepAsync(Noon(4));
        var job = _world.Base.Submitted.Single();
        var asked = false;
        _world.OnRowRead = () =>
        {
            // After the delivery's own first plan, before its check of the person.
            if (asked || _world.RowReads < 3)
                return;
            asked = true;
            OverrideAsync(task, "P7D", "DOCKETING_TEAM", Noon(4)).GetAwaiter().GetResult().Refusal.Should().BeNull();
        };

        (await _world.RunAsync(job, Noon(4))).Status.Should().NotBe(Sprk.Bff.Api.Services.Jobs.JobStatus.Completed);
        asked.Should().BeTrue();
        _world.Rows.Should().NotContain(r => r.GetAttributeValue<string>(ReminderStore.RecipientKeyColumn) == ReminderResolver.AllKey);
        await _world.RunAsync(job, Noon(4));
        _world.Told.Should().Equal(MissWorld.UserB);
    }

    [Fact(DisplayName = "4473: a snooze the sweep ended (the person lost access) can be set again, and is then sent")]
    public async Task ASnoozeTheSweepEnded_CanBeSetAgain()
    {
        var task = _world.AddTask(Due);
        await SnoozeAsync(task, Noon(5), Noon(4));
        _world.Base.AccessOf[MissWorld.UserP] = Sprk.Bff.Api.Services.Ai.Nodes.NotificationRecipientDecision.Refused;
        await _world.TickAsync(Noon(5).AddMinutes(1));
        Row(MissWorld.UserP.ToString("D")).GetAttributeValue<OptionSetValue>("statecode").Value.Should().Be(1);

        _world.Base.AccessOf.Remove(MissWorld.UserP);
        (await SnoozeAsync(task, Noon(7), Noon(6))).Refusal.Should().BeNull();
        await _world.TickAsync(Noon(7).AddMinutes(1));
        _world.Told.Should().Contain(MissWorld.UserP);
    }

    [Theory(DisplayName = "4473 (uac-r2): a suppression can be taken back beyond the sweep's reach, and when the applied release cannot be read")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASuppressionOutOfReach_CanBeTakenBack(bool releaseUnreadable)
    {
        _world.SetReminders(("P6M", InApp, "assignedParalegal1"));
        var task = _world.AddTask(new DateOnly(2027, 12, 1));
        (await SuppressAsync(task, Noon(2), "P6M")).Refusal.Should().BeNull();
        _world.CurrentRelease = new ReleaseContentRead(releaseUnreadable ? ReleaseContentState.Pending : ReleaseContentState.NotFound, null);

        (await OverrideAsync(task, "P6M", null, Noon(2))).Refusal.Should().BeNull();
        (await OverrideAsync(task, "P5M", null, Noon(2))).Refusal!.ErrorCode.Should().Be(
            releaseUnreadable ? ReminderRequestCodes.Unavailable : ReminderRequestCodes.OffsetTooFar, "a new reminder is still checked");
    }

    [Fact(DisplayName = "4473 (uac-r2): an override with no role clears the role named before: only the rule's own recipient is told")]
    public async Task AnOverrideWithNoRole_ClearsTheNamedRole()
    {
        _world.SetGroup((MissWorld.UserB, false));
        var task = _world.AddTask(Due);
        (await OverrideAsync(task, "P7D", "DOCKETING_TEAM", Noon(3))).Refusal.Should().BeNull();
        (await OverrideAsync(task, "P7D", null, Noon(3))).Refusal.Should().BeNull();
        await _world.TickAsync(Noon(4));
        _world.Told.Should().Equal(MissWorld.UserP);
    }

    [Fact(DisplayName = "4473 (uac-r2): a reminder sent for an earlier due date does not refuse an override for the new one")]
    public async Task AnOverrideAfterTheDueDateMoved_IsAccepted()
    {
        _world.SetGroup((MissWorld.UserB, false));
        var task = _world.AddTask(Due);
        await _world.TickAsync(Noon(4));
        _world.Base.Rows[task.Id][EventStateColumns.DueDate] = Due.AddDays(10).ToDateTime(TimeOnly.MinValue);

        (await OverrideAsync(task, "P7D", "DOCKETING_TEAM", Noon(5))).Refusal.Should().BeNull();
        await _world.TickAsync(Noon(14));
        _world.Told.Should().Equal(MissWorld.UserP, MissWorld.UserB);
    }

    // ── What is refused for every request ──

    [Theory(DisplayName = "4473: a period the Task has no reminder for, or that is not a period, is refused")]
    [InlineData("P3D", ReminderRequestCodes.NotAReminder)]
    [InlineData("P1W", ReminderRequestCodes.InvalidRequest)]
    [InlineData("p7d", ReminderRequestCodes.InvalidRequest)]
    public async Task AnUnknownReminder_IsRefused(string offset, string code)
    {
        var task = _world.AddTask(Due);
        (await SnoozeAsync(task, Noon(6).ToString("O"), Noon(4), offset: offset)).Refusal!.ErrorCode.Should().Be(code);
        (await SuppressAsync(task, Noon(4), offset)).Refusal!.ErrorCode.Should().Be(code);
        _world.Rows.Should().BeEmpty();
    }

    [Theory(DisplayName = "4473: a Task with nothing to remind is a 422, for all three requests")]
    [InlineData("closed")]
    [InlineData("not the engine's")]
    [InlineData("past due")]
    [InlineData("no due date")]
    public async Task ATaskWithoutReminders_IsRefused(string why)
    {
        var task = _world.AddTask(why == "past due" ? new DateOnly(2027, 3, 1) : Due, creator: why == "not the engine's" ? Guid.NewGuid() : null);
        if (why == "closed")
            _world.Base.Rows[task.Id][EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed);
        if (why == "no due date")
            _world.Base.Rows[task.Id].Attributes.Remove(EventStateColumns.DueDate);

        foreach (var answer in new[] { await SnoozeAsync(task, Noon(6), Noon(4)), await SuppressAsync(task, Noon(4)), await OverrideAsync(task, "P7D", null, Noon(4)) })
        {
            answer.Refusal!.Status.Should().Be(422);
            answer.Refusal.ErrorCode.Should().Be(ReminderRequestCodes.NoReminders);
        }

        _world.Rows.Should().BeEmpty();
    }

    [Theory(DisplayName = "4473: switched off, unreadable or without its table: 503, and nothing is written")]
    [InlineData("flag", ReminderRequestCodes.Off)]
    [InlineData("kill switch", ReminderRequestCodes.Off)]
    [InlineData("settings", ReminderRequestCodes.Unavailable)]
    [InlineData("table", ReminderRequestCodes.Unavailable)]
    [InlineData("release", ReminderRequestCodes.Unavailable)]
    [InlineData("identity", ReminderRequestCodes.Unavailable)]
    [InlineData("owner", ReminderRequestCodes.Unavailable)]
    [InlineData("write", ReminderRequestCodes.Unavailable)]
    public async Task AFaultOrASwitch_Is503(string what, string code)
    {
        var task = _world.AddTask(Due);
        switch (what)
        {
            case "flag": _world.Enabled = false; break;
            case "kill switch": _world.SettingsBody = ReminderWorld.Body(sweep: false); break;
            case "table": _world.TableMissing = true; break;
            case "release": _world.Release = new ReleaseContentRead(ReleaseContentState.Pending, null); break;
            case "owner": _world.Owner = RecordOwnerResolution.Refused("no_owner", "Simulated"); break;
            case "write": _world.FailLookup("log"); break;
            default: _world.FailLookup(what); break;
        }

        foreach (var answer in new[] { await SnoozeAsync(task, Noon(6), Noon(4)), await SuppressAsync(task, Noon(4)), await OverrideAsync(task, "P7D", null, Noon(4)) })
        {
            answer.Refusal!.Status.Should().Be(503);
            answer.Refusal.ErrorCode.Should().Be(code);
        }

        _world.Rows.Should().BeEmpty();
        if (what == "flag")
            _world.RowReads.Should().Be(0, "a switched-off environment reads nothing");
    }
}
