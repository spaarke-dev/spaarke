using FluentAssertions;
using NodaTime;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;
using Sprk.Bff.Api.Services.Rules.Sweeps.Reminder;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Reminder;

/// <summary>spaarke-rules-engine-r1 task 412 (FR-22): which reminders of a Task are due now. Pure; synthetic data.</summary>
public sealed class ReminderResolverTests
{
    private const string Attorney = "assignedAttorney1";
    private const string Paralegal = "assignedParalegal1";
    private static readonly DateOnly Due = new(2027, 3, 11);
    private static readonly DateTimeZone NewYork = DateTimeZoneProviders.Tzdb["America/New_York"];
    private static readonly Guid Task1 = Guid.Parse("41200000-0000-4000-8000-000000000001");
    private static readonly Guid Ann = Guid.Parse("41200000-0000-4000-8000-00000000000a");
    private static readonly Guid Bob = Guid.Parse("41200000-0000-4000-8000-00000000000b");

    private static ParametersReminder R(string before, ParametersDelivery delivery = ParametersDelivery.InApp, string role = Attorney) =>
        new(ParametersPeriod.Parse(before), delivery, role);

    private static RuleReminders Rule(bool mandatory, params ParametersReminder[] reminders) => new("STD", mandatory, reminders);

    private static ReminderSettings Settings(bool digest = true, params string[] suppressed) => new(
        ParametersPeriod.Parse("P90D"), digest, ParametersDelivery.InApp, suppressed.ToHashSet(StringComparer.Ordinal), NoticeGroupSettings.None);

    /// <summary>Noon in New York on <paramref name="day"/>.</summary>
    private static DateTimeOffset Noon(DateOnly day) =>
        LocalDate.FromDateOnly(day).At(new LocalTime(12, 0)).InZoneStrictly(NewYork).ToDateTimeOffset();

    private static ReminderPlan On(DateOnly today, RuleReminders rule, ReminderSettings? settings = null, DateOnly? due = null, params ReminderRow[] rows) =>
        ReminderResolver.Plan(rule, settings ?? Settings(), rows, due ?? Due, today, Noon(today), NewYork);

    private static ReminderRow Row(
        ReminderRowKind kind, string offset, string key, DateOnly? due = null, string? role = null, DateTimeOffset? until = null,
        DateTimeOffset? delivered = null, int modified = 1) =>
        new(Guid.NewGuid(), Task1, kind, offset, due ?? Due, key, role, until, delivered, DateTimeOffset.UnixEpoch.AddDays(modified));

    private static ReminderRow Log(string offset, DateOnly? due = null) =>
        Row(ReminderRowKind.Log, offset, ReminderResolver.AllKey, due, delivered: Noon(new DateOnly(2027, 3, 4)));

    [Fact(DisplayName = "4473: an override with no role on a set the tenant suppressed brings back the rule's own recipients, not Paralegal 1")]
    public void AnOverrideWithNoRole_OnASuppressedSet_UsesTheRulesRecipients()
    {
        var before = ParametersPeriod.Parse("P7D");
        var rule = Rule(false, new ParametersReminder(before, ParametersDelivery.InApp, "DOCKETING_TEAM"), new ParametersReminder(before, ParametersDelivery.InApp, "assignedAttorney1"));
        var plan = On(Due.AddDays(-7), rule, Settings(suppressed: "STD"), rows: Row(ReminderRowKind.Override, "P7D", ReminderResolver.TaskKey));
        plan.Due.Should().ContainSingle().Which.Reminders.Select(r => r.RecipientRole).Should().BeEquivalentTo("DOCKETING_TEAM", "assignedAttorney1");
    }

    [Fact(DisplayName = "412 acceptance 1: due in 10 days with a 7-day reminder: nothing before day 3, one on day 3, none again once logged")]
    public void ASevenDayReminder_IsDueOnDayThree()
    {
        var rule = Rule(false, R("P7D"));

        On(new DateOnly(2027, 3, 1), rule).Due.Should().BeEmpty();
        On(new DateOnly(2027, 3, 3), rule).Due.Should().BeEmpty();
        On(new DateOnly(2027, 3, 4), rule).Due.Should().ContainSingle().Which.Offset.Should().Be("P7D");
        On(new DateOnly(2027, 3, 4), rule, rows: Log("P7D")).Due.Should().BeEmpty();
        On(new DateOnly(2027, 3, 5), rule, rows: Log("P7D")).Due.Should().BeEmpty();
    }

    [Fact(DisplayName = "412 acceptance 2: the due date moves 5 days: the old reminder is not sent, a fresh one is, even after the old was delivered")]
    public void AMovedDueDate_GetsAFreshReminder()
    {
        var rule = Rule(false, R("P7D"));
        var moved = Due.AddDays(5);

        On(new DateOnly(2027, 3, 4), rule, due: moved).Due.Should().BeEmpty("the reminder of the old date is not computed any more");
        On(new DateOnly(2027, 3, 9), rule, due: moved, rows: Log("P7D")).Due.Should().ContainSingle("a log row for the old date does not match");
    }

    [Fact(DisplayName = "412 acceptance 3: a snoozed reminder is due for that person at snooze-until, once")]
    public void ASnooze_IsDueAtItsTime_ForThatPerson()
    {
        var rule = Rule(false, R("P7D"));
        var until = Noon(new DateOnly(2027, 3, 6));
        var snooze = Row(ReminderRowKind.Snooze, "P7D", Ann.ToString("D"), until: until, delivered: null);

        On(new DateOnly(2027, 3, 5), rule, rows: snooze).Snoozes.Should().BeEmpty();
        On(new DateOnly(2027, 3, 6), rule, rows: snooze).Snoozes.Should().ContainSingle().Which.Person.Should().Be(Ann);
        On(new DateOnly(2027, 3, 7), rule, rows: snooze with { DeliveredOn = until.AddMinutes(5) }).Snoozes.Should().BeEmpty();
        On(new DateOnly(2027, 3, 7), rule, rows: snooze with { DeliveredOn = until.AddDays(-2) }).Snoozes.Should().ContainSingle("it was set again after a delivery");
    }

    [Fact(DisplayName = "412 (owner 2026-12-22): a snooze is per person: the reminder still goes to everyone else, at its own time")]
    public void ASnooze_HoldsBackOnlyThatPerson()
    {
        var snooze = Row(ReminderRowKind.Snooze, "P7D", Ann.ToString("D"), until: Noon(new DateOnly(2027, 3, 8)));

        var due = On(new DateOnly(2027, 3, 4), Rule(false, R("P7D")), rows: snooze).Due.Should().ContainSingle().Subject;

        due.SnoozedBy.Should().BeEquivalentTo([Ann]).And.NotContain(Bob);
    }

    [Fact(DisplayName = "412: a snooze for the old due date does not carry to the new one")]
    public void ASnooze_ForAnOldDueDate_DoesNotMatch()
    {
        var old = Row(ReminderRowKind.Snooze, "P7D", Ann.ToString("D"), due: Due.AddDays(-5), until: Noon(new DateOnly(2027, 3, 4)));

        var plan = On(new DateOnly(2027, 3, 4), Rule(false, R("P7D")), rows: old);

        plan.Snoozes.Should().BeEmpty();
        plan.Due.Should().ContainSingle().Which.SnoozedBy.Should().BeEmpty();
    }

    [Theory(DisplayName = "412 acceptance 4: a setting or a Suppress row silences a rule's reminder, but never a Mandatory rule's")]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void Suppression_NeverReachesAMandatoryRule(bool mandatory, bool bySetting)
    {
        var settings = bySetting ? Settings(true, "STD") : Settings();
        ReminderRow[] rows = bySetting ? [] : [Row(ReminderRowKind.Suppress, "P7D", ReminderResolver.TaskKey, due: Due.AddDays(-30))];

        var plan = On(new DateOnly(2027, 3, 4), Rule(mandatory, R("P7D")), settings, rows: rows);

        plan.Due.Should().HaveCount(mandatory ? 1 : 0);
        plan.Counts.Should().ContainKey(mandatory ? ReminderResolver.MandatoryKeptCode
            : bySetting ? ReminderResolver.SetSuppressedCode : ReminderResolver.RowSuppressedCode);
    }

    [Theory(DisplayName = "412: a snooze that ends less than two hours before the due date does could never be sent: it is ignored and counted, for every rule class")]
    [InlineData(true, 10, true)]
    [InlineData(true, 11, false)]
    [InlineData(false, 11, false)]
    [InlineData(false, 36, false)]
    public void ASnoozeTooLateToSend_IsIgnored(bool mandatory, int hoursAfterNoonOnTheDueDate, bool honoured)
    {
        var snooze = Row(ReminderRowKind.Snooze, "P7D", Ann.ToString("D"), until: Noon(Due).AddHours(hoursAfterNoonOnTheDueDate));

        var plan = On(new DateOnly(2027, 3, 4), Rule(mandatory, R("P7D")), rows: snooze);

        plan.Due.Should().ContainSingle().Which.SnoozedBy.Should().HaveCount(honoured ? 1 : 0);
        plan.Counts.ContainsKey(ReminderResolver.SnoozeTooLateCode).Should().Be(!honoured);
    }

    [Theory(DisplayName = "412: every due date whose reminder has started is inside the range the sweep reads, at month ends too")]
    [InlineData("P1M")]
    [InlineData("P6M")]
    [InlineData("P1Y")]
    [InlineData("P90D")]
    public void TheRange_HoldsEveryStartedReminder(string offset)
    {
        var before = ParametersPeriod.Parse(offset);
        for (var day = new DateOnly(2027, 1, 1); day.Year < 2029; day = day.AddDays(1))
        {
            // The latest local date anywhere is at most one day ahead of UTC's.
            var (_, to) = ReminderQuery.Range(new DateTimeOffset(day.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero), [before]);
            for (var due = to.AddDays(1); due <= to.AddDays(5); due = due.AddDays(1))
                ReminderResolver.FireDate(due, before).Should().BeAfter(day.AddDays(1), $"{due} is not read on {day}");
        }
    }

    [Theory(DisplayName = "412: the due date ends at the office's own midnight, on a clock-change day too")]
    [InlineData("America/New_York", "2027-03-14", "2027-03-15T04:00:00Z")]
    [InlineData("Pacific/Kiritimati", "2027-03-11", "2027-03-11T10:00:00Z")]
    [InlineData("America/New_York", "2027-11-07", "2027-11-08T05:00:00Z")]
    public void TheDueDate_EndsAtTheOfficesMidnight(string zone, string date, string end) =>
        ReminderResolver.EndOf(DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture), DateTimeZoneProviders.Tzdb[zone])
            .Should().Be(DateTimeOffset.Parse(end, System.Globalization.CultureInfo.InvariantCulture));

    [Fact(DisplayName = "412 acceptance 5: a digest reminder sends no notice, and does not hide an earlier unsent one")]
    public void ADigestReminder_SendsNothing_AndHidesNothing()
    {
        var rule = Rule(false, R("P14D"), R("P7D", ParametersDelivery.Digest));

        var plan = On(new DateOnly(2027, 3, 5), rule);

        plan.Due.Should().ContainSingle().Which.Offset.Should().Be("P14D");
        plan.Counts.Should().Contain(ReminderResolver.DigestCode, 1);
        On(new DateOnly(2027, 3, 5), rule, Settings(digest: false)).Due.Should().ContainSingle("the setting is off, so it is sent").Which.Offset.Should().Be("P7D");
    }

    [Fact(DisplayName = "412: several passed dates send only the nearest per recipient role, not a burst")]
    public void SeveralPassedDates_SendTheNearestPerRole()
    {
        var rule = Rule(false, R("P30D"), R("P14D"), R("P7D"), R("P1D"), R("P14D", role: Paralegal));

        var plan = On(new DateOnly(2027, 3, 5), rule);

        plan.Due.Select(d => (d.Offset, d.Reminders.Single().RecipientRole)).Should().BeEquivalentTo([("P7D", Attorney), ("P14D", Paralegal)]);
        plan.Counts.Should().Contain(ReminderResolver.SupersededCode, 2);
        On(new DateOnly(2027, 3, 5), Rule(false, R("P14D"), R("P7D")), rows: Log("P7D")).Due.Should().BeEmpty("a sent nearer one settles the older");
    }

    [Fact(DisplayName = "412 (uac-r2 ruling): the roles that filled a Task's slots are its map's, and the default ones when the map leaves Assigned To out")]
    public void TheSlotRoles_FollowTheMapAndTheDefault()
    {
        ReminderResolver.SlotRolesOf(null).Should().BeEquivalentTo("assignedToInternal", Attorney);
        ReminderResolver.SlotRolesOf(new TaskAssigneeCodes("assignedAttorney2", null, Paralegal)).Should().BeEquivalentTo("assignedAttorney2", Paralegal);
        ReminderResolver.SlotRolesOf(new TaskAssigneeCodes(null, Paralegal, null)).Should().BeEquivalentTo(Paralegal, "assignedToInternal", Attorney);
    }

    [Fact(DisplayName = "412 (uac-r2 ruling): for an assigned Task, slot roles become the current assignees, once; other roles stay; an added reminder without a role goes to the assignees")]
    public void AnAssignedTask_IsRemindedThroughItsSlots()
    {
        var slots = ReminderResolver.SlotRolesOf(new TaskAssigneeCodes(Attorney, Paralegal, null));
        string[] Told(RuleReminders rule, params ReminderRow[] rows) =>
            [.. ReminderResolver.Plan(rule, Settings(), rows, Due, Due, Noon(Due), NewYork, slots).Due.SelectMany(d => d.Reminders).Select(r => r.RecipientRole)];

        Told(Rule(false, R("P7D"), R("P7D", role: Paralegal))).Should().Equal(ReminderResolver.AssigneesRole);
        Told(Rule(false, R("P7D", role: "DOCKETING_TEAM"))).Should().BeEquivalentTo("DOCKETING_TEAM", ReminderResolver.AssigneesRole);
        Told(Rule(false), Row(ReminderRowKind.Override, "P7D", ReminderResolver.TaskKey)).Should().Equal(ReminderResolver.AssigneesRole);
    }

    [Fact(DisplayName = "412: an Override adds a reminder or changes its recipient; for a Mandatory rule the rule's own recipient stays")]
    public void AnOverride_AddsOrChanges_ButKeepsTheMandatoryRecipient()
    {
        var added = Row(ReminderRowKind.Override, "P2D", ReminderResolver.TaskKey, due: Due.AddDays(-9));
        var changed = Row(ReminderRowKind.Override, "P7D", ReminderResolver.TaskKey, role: Paralegal);
        string[] RolesAt(DateOnly day, bool mandatory, ReminderRow row) =>
            [.. On(day, Rule(mandatory, R("P7D")), rows: row).Due.SelectMany(d => d.Reminders).Select(r => r.RecipientRole)];

        On(new DateOnly(2027, 3, 9), Rule(false, R("P7D")), rows: added).Due.Should().ContainSingle("it carries to any due date").Which.Offset.Should().Be("P2D");
        RolesAt(new DateOnly(2027, 3, 4), false, changed).Should().Equal(Paralegal);
        RolesAt(new DateOnly(2027, 3, 4), true, changed).Should().BeEquivalentTo([Attorney, Paralegal]);
    }

    [Fact(DisplayName = "412: of an Override and a Suppress at one offset, the latest modified wins")]
    public void TheLatestTaskRowWins()
    {
        var suppress = Row(ReminderRowKind.Suppress, "P7D", ReminderResolver.TaskKey, modified: 1);
        var restore = Row(ReminderRowKind.Override, "P7D", ReminderResolver.TaskKey, due: Due.AddDays(-5), modified: 2);

        On(new DateOnly(2027, 3, 4), Rule(false, R("P7D")), rows: [suppress, restore]).Due.Should().ContainSingle();
        On(new DateOnly(2027, 3, 4), Rule(false, R("P7D")), rows: [suppress with { ModifiedOn = restore.ModifiedOn.AddDays(1) }, restore]).Due.Should().BeEmpty();
    }

    [Fact(DisplayName = "412: a reminder is still due on the due date and never after it")]
    public void NothingIsDueAfterTheDueDate()
    {
        On(Due, Rule(false, R("P7D"))).Due.Should().ContainSingle();
        On(Due.AddDays(1), Rule(true, R("P7D"))).Due.Should().BeEmpty();
    }

    [Fact(DisplayName = "412 (D-DK-08): an email reminder is delivered in the app in R1, and counted")]
    public void AnEmailReminder_IsSentInTheApp_AndCounted()
    {
        var plan = On(new DateOnly(2027, 3, 4), Rule(false, R("P7D", ParametersDelivery.Email)));

        plan.Due.Should().ContainSingle();
        plan.Counts.Should().Contain(ReminderResolver.EmailInAppCode, 1);
    }

    [Fact(DisplayName = "412: a month offset clamps to the month's end, as the engine's own dates do")]
    public void AMonthOffset_ClampsToMonthEnd() =>
        ReminderResolver.FireDate(new DateOnly(2027, 3, 31), ParametersPeriod.Parse("P1M")).Should().Be(new DateOnly(2027, 2, 28));

    [Fact(DisplayName = "412: a row that does not read (unknown kind, bad person key) is ignored and counted, never applied")]
    public void UnreadableRows_AreIgnored()
    {
        var plan = On(new DateOnly(2027, 3, 4), Rule(false, R("P7D")), rows:
        [
            Row(ReminderRowKind.Unknown, "P7D", ReminderResolver.TaskKey), Row(ReminderRowKind.Snooze, "P7D", "all", until: Noon(Due)),
            Row(ReminderRowKind.Suppress, "P7D", ReminderResolver.AllKey),
        ]);

        plan.Due.Should().ContainSingle().Which.SnoozedBy.Should().BeEmpty();
        plan.Counts.Should().Contain(ReminderResolver.RowIgnoredCode, 3);
    }

    public static TheoryData<string> BadSettings() => new()
    {
        "", "{", "[]", """{"killSwitches":{"engine":true,"reminderSweep":true}}""",
        """{"killSwitches":{"engine":true,"reminderSweep":true},"reminders":{"dispatchHorizon":"90","digestLowUrgency":true,"defaultDelivery":"inApp","suppressedReminderSets":[]}}""",
        """{"killSwitches":{"engine":true,"reminderSweep":true},"reminders":{"dispatchHorizon":"P90D","digestLowUrgency":true,"defaultDelivery":"inApp","suppressedReminderSets":[7]}}""",
    };

    [Theory(DisplayName = "412: settings that do not read send nothing (fail closed)")]
    [MemberData(nameof(BadSettings))]
    public void UnreadableSettings_FailClosed(string body) =>
        ReminderSwitch.OfBody(body).Should().Be(new ReminderSwitchState(null, ReminderSwitch.SettingsUnavailableCode));

    [Theory(DisplayName = "412: either tenant kill switch stops reminders")]
    [InlineData(false, true, ReminderSwitch.EngineOffCode)]
    [InlineData(true, false, ReminderSwitch.ReminderSweepOffCode)]
    public void AKillSwitch_StopsReminders(bool engine, bool sweep, string code) =>
        ReminderSwitch.OfBody($$"""{"killSwitches":{"engine":{{(engine ? "true" : "false")}},"reminderSweep":{{(sweep ? "true" : "false")}} } }""")
            .Should().Be(new ReminderSwitchState(null, code));
}
