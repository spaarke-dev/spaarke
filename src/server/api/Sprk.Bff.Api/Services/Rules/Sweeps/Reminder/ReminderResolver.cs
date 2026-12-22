using System.Globalization;
using NodaTime;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.Reminder;

/// <summary>What a stored <c>sprk_docketreminder</c> row says (docs/data-model/sprk_docketreminder.md).</summary>
internal enum ReminderRowKind
{
    /// <summary>A delivery-log row (<c>sprk_kind</c> empty).</summary>
    Log,

    Override,
    Snooze,
    Suppress,

    /// <summary>A kind this version does not know: ignored and counted, never read as another kind.</summary>
    Unknown,
}

/// <summary>One stored row, ids, codes and dates only.</summary>
internal sealed record ReminderRow(
    Guid Id, Guid TaskId, ReminderRowKind Kind, string Offset, DateOnly DueDate, string RecipientKey, string? RecipientRole,
    DateTimeOffset? SnoozeUntil, DateTimeOffset? DeliveredOn, DateTimeOffset ModifiedOn);

/// <summary>The rule's own reminders for one Task: the set its member names, and whether that member is Mandatory.</summary>
internal sealed record RuleReminders(string? SetCode, bool Mandatory, IReadOnlyList<ParametersReminder> Reminders);

/// <summary>One reminder of a Task after rule, profile and Task override are applied.</summary>
/// <param name="Mandatory">The reminder is part of a Mandatory rule's minimum: no setting, row or snooze past the due date removes it.</param>
internal sealed record ResolvedReminder(ParametersPeriod Before, ParametersDelivery Delivery, string RecipientRole, bool Mandatory)
{
    public string Offset => Before.Text;
}

/// <summary>A reminder to send now to everyone it names, except <paramref name="SnoozedBy"/>.</summary>
internal sealed record DueReminder(string Offset, IReadOnlyList<ResolvedReminder> Reminders, IReadOnlySet<Guid> SnoozedBy);

/// <summary>A snoozed reminder that is due again, for the one person who snoozed it.</summary>
internal sealed record DueSnooze(string Offset, IReadOnlyList<ResolvedReminder> Reminders, Guid Person, DateTimeOffset Until, Guid RowId);

/// <summary>What to send now for one Task, and what was left out, by code.</summary>
internal sealed record ReminderPlan(IReadOnlyList<DueReminder> Due, IReadOnlyList<DueSnooze> Snoozes, IReadOnlyDictionary<string, int> Counts)
{
    public static ReminderPlan Empty(string code) => new([], [], new Dictionary<string, int>(StringComparer.Ordinal) { [code] = 1 });
}

/// <summary>
/// spaarke-rules-engine-r1 task 412 (FR-22): the pure part of the reminder sweep. Reminders are computed from a Task's due date, never stored.
/// </summary>
/// <remarks>
/// Order: the rule's set, then the tenant's settings (the profile layer), then the Task's own rows. The Mandatory minimum is checked HERE, not
/// trusted to the settings check of task 418: a suppressed set, a Suppress row, an Override's other recipient and a snooze past the due date
/// never remove a Mandatory rule's reminder.
/// </remarks>
internal static class ReminderResolver
{
    /// <summary>
    /// A snooze must end at least this long before the office's due date does. A later one could pass the end of the day before a sweep and its
    /// delivery reach it, and the person would never be told; it is ignored and the reminder keeps its own time.
    /// </summary>
    internal static readonly TimeSpan SnoozeMargin = TimeSpan.FromHours(2);

    /// <summary>The recipient key of an Override or Suppress row (it applies to the whole Task).</summary>
    internal const string TaskKey = "task";

    /// <summary>The recipient key of a delivery-log row (the reminder is settled for every recipient).</summary>
    internal const string AllKey = "all";

    /// <summary>The recipient of a reminder a Task override adds with no role, when the rule has no reminder to take one from.</summary>
    internal const string FallbackRole = "assignedParalegal1";

    internal const string SetSuppressedCode = "reminder.set_suppressed";
    internal const string RowSuppressedCode = "reminder.row_suppressed";
    internal const string MandatoryKeptCode = "reminder.mandatory_kept";
    internal const string DigestCode = "reminder.digest";
    internal const string SupersededCode = "reminder.superseded";
    internal const string EmailInAppCode = "reminder.email_sent_in_app";
    internal const string SnoozeTooLateCode = "reminder.snooze_too_late";
    internal const string RowIgnoredCode = "reminder.row_ignored";

    /// <summary>
    /// The reminders the release names for a Task's stamped rule, version and member. Null: the rule, the member or the set is not in the
    /// release, so nothing can be computed (the caller counts it, never silently).
    /// </summary>
    internal static RuleReminders? RuleOf(ReleaseBundleContent content, string? ruleKey, string? ruleVersion, string? memberKey)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!int.TryParse(ruleVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var version))
            return null;
        var rule = content.Rules.Select(r => r.Document)
            .FirstOrDefault(d => string.Equals(d.RuleKey, ruleKey, StringComparison.Ordinal) && d.Version == version);
        if (rule is null)
            return null;

        (string? Set, ContentTaskClass Class) named;
        if (rule.Watch is { } watch)
            named = (watch.Reminders, watch.Class);
        else if (rule.Cycle is { } cycle)
            named = (cycle.Reminders, cycle.Class);
        else if (rule.Members?.FirstOrDefault(m => string.Equals(m.Key, memberKey, StringComparison.Ordinal)) is { } member)
            named = (member.Reminders, member.Class);
        else
            return null;

        var mandatory = named.Class == ContentTaskClass.Mandatory;
        if (string.IsNullOrEmpty(named.Set))
            return new RuleReminders(null, mandatory, []);
        var set = content.Parameters.Select(p => p.FindReminderSet(named.Set)).FirstOrDefault(s => s is not null);
        return set is null ? null : new RuleReminders(named.Set, mandatory, set.Reminders);
    }

    /// <summary>The Task's reminders after the settings and the Task's own rows, digest ones included.</summary>
    internal static IReadOnlyList<ResolvedReminder> Resolve(
        RuleReminders rule, ReminderSettings settings, IReadOnlyList<ReminderRow> rows, IDictionary<string, int> counts)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(rows);

        var own = rule.Reminders.Select(r => new ResolvedReminder(r.Before, r.Delivery, r.RecipientRole, rule.Mandatory)).ToList();
        if (rule.SetCode is { } code && settings.SuppressedSets.Contains(code))
        {
            Count(counts, rule.Mandatory ? MandatoryKeptCode : SetSuppressedCode);
            if (!rule.Mandatory)
                own.Clear();
        }

        // Override and Suppress belong to the Task's set, not to one due date: matched on the offset alone, the latest modified row wins.
        foreach (var group in rows.Where(r => r.Kind is ReminderRowKind.Override or ReminderRowKind.Suppress)
                     .GroupBy(r => r.Offset, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var row = group.OrderByDescending(r => r.ModifiedOn).ThenBy(r => r.Id).First();
            if (row.RecipientKey != TaskKey || !ParametersPeriod.TryParse(row.Offset, out var before))
            {
                Count(counts, RowIgnoredCode);
                continue;
            }

            var same = own.Where(r => r.Before == before).ToList();
            if (row.Kind == ReminderRowKind.Suppress)
            {
                if (same.Count == 0)
                    continue;
                Count(counts, rule.Mandatory ? MandatoryKeptCode : RowSuppressedCode);
                if (!rule.Mandatory)
                    own.RemoveAll(r => r.Before == before);
                continue;
            }

            var template = same.FirstOrDefault() ?? own.FirstOrDefault();
            var role = string.IsNullOrWhiteSpace(row.RecipientRole) ? template?.RecipientRole ?? FallbackRole : row.RecipientRole;
            if (same.Any(r => string.Equals(r.RecipientRole, role, StringComparison.Ordinal)))
                continue;
            if (!rule.Mandatory)
                own.RemoveAll(r => r.Before == before);
            own.Add(new ResolvedReminder(before, same.FirstOrDefault()?.Delivery ?? settings.DefaultDelivery, role, Mandatory: false));
        }

        return own;
    }

    /// <summary>
    /// What to send now. A reminder is due from its computed date (due date minus the offset, in the office's local date) up to and including
    /// the due date. When several dates have passed unsent (a new Task, a sweep that was off), only the nearest to the due date is sent per
    /// recipient role. A digest reminder is never sent: the Daily Briefing's due-soon list shows the open Task (owner ruling 2026-12-22).
    /// </summary>
    internal static ReminderPlan Plan(
        RuleReminders rule, ReminderSettings settings, IReadOnlyList<ReminderRow> rows, DateOnly dueDate, DateOnly localToday,
        DateTimeOffset now, DateTimeZone office)
    {
        ArgumentNullException.ThrowIfNull(office);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        if (localToday > dueDate)
            return new ReminderPlan([], [], counts);
        foreach (var _ in rows.Where(r => r.Kind == ReminderRowKind.Unknown))
            Count(counts, RowIgnoredCode);

        var resolved = Resolve(rule, settings, rows, counts);
        var current = rows.Where(r => r.DueDate == dueDate).ToList();
        var logged = current.Where(r => r.Kind == ReminderRowKind.Log && r.RecipientKey == AllKey && r.DeliveredOn is not null)
            .Select(r => r.Offset).ToHashSet(StringComparer.Ordinal);

        // The digest reminders leave before the nearest is chosen, so a passed digest date never hides an unsent notice.
        var passed = new List<(ResolvedReminder Reminder, DateOnly Fires)>();
        foreach (var reminder in resolved)
        {
            var fires = FireDate(dueDate, reminder.Before);
            if (fires > localToday)
                continue;
            if (reminder.Delivery == ParametersDelivery.Digest && settings.DigestLowUrgency)
                Count(counts, DigestCode);
            else
                passed.Add((reminder, fires));
        }

        var nearest = new List<ResolvedReminder>();
        foreach (var role in passed.GroupBy(p => p.Reminder.RecipientRole, StringComparer.Ordinal))
        {
            var last = role.Max(p => p.Fires);
            nearest.AddRange(role.Where(p => p.Fires == last).Take(1).Select(p => p.Reminder));
            foreach (var older in role.Where(p => p.Fires != last && !logged.Contains(p.Reminder.Offset)))
                Count(counts, SupersededCode);
        }

        var snoozes = new List<(ReminderRow Row, Guid Person, DateTimeOffset Until, IReadOnlyList<ResolvedReminder> Reminders)>();
        foreach (var row in current.Where(r => r.Kind == ReminderRowKind.Snooze))
        {
            if (!Guid.TryParseExact(row.RecipientKey, "D", out var person) || person == Guid.Empty || row.SnoozeUntil is not { } until)
            {
                Count(counts, RowIgnoredCode);
                continue;
            }

            var named = resolved.Where(r => string.Equals(r.Offset, row.Offset, StringComparison.Ordinal)).ToList();
            if (named.Count == 0)
                continue;
            if (until > EndOf(dueDate, office) - SnoozeMargin)
            {
                // It would never be sent, which for a Mandatory rule is a suppression: the reminder keeps its own time, for every rule class.
                Count(counts, SnoozeTooLateCode);
                continue;
            }

            snoozes.Add((row, person, until, named));
        }

        var due = nearest.Where(r => !logged.Contains(r.Offset))
            .GroupBy(r => r.Offset, StringComparer.Ordinal)
            .Select(g => new DueReminder(g.Key, g.ToList(),
                snoozes.Where(s => string.Equals(s.Row.Offset, g.Key, StringComparison.Ordinal)).Select(s => s.Person).ToHashSet()))
            .ToList();
        // R1 sends no email from a rule (D-DK-08): an email reminder is delivered in the app, and counted so it is never a silent change.
        foreach (var _ in due.SelectMany(d => d.Reminders).Where(r => r.Delivery == ParametersDelivery.Email))
            Count(counts, EmailInAppCode);
        var again = snoozes.Where(s => s.Until <= now && (s.Row.DeliveredOn is not { } sent || sent < s.Until))
            .Select(s => new DueSnooze(s.Row.Offset, s.Reminders, s.Person, s.Until, s.Row.Id)).ToList();
        return new ReminderPlan(due, again, counts);
    }

    /// <summary>The due date minus the offset, with the engine's own date arithmetic (month parts clamp to the month's end).</summary>
    internal static DateOnly FireDate(DateOnly dueDate, ParametersPeriod before) =>
        DateOperators.Minus(LocalDate.FromDateOnly(dueDate), DatePeriod.Parse(before.Text)).ToDateOnly();

    /// <summary>The instant <paramref name="date"/> ends in the office.</summary>
    internal static DateTimeOffset EndOf(DateOnly date, DateTimeZone office) =>
        office.AtStartOfDay(LocalDate.FromDateOnly(date).PlusDays(1)).ToDateTimeOffset();

    internal static void Count(IDictionary<string, int> counts, string code) => counts[code] = (counts.TryGetValue(code, out var n) ? n : 0) + 1;
}
