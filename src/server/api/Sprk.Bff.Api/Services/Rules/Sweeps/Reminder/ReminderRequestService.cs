using System.Globalization;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Execution;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.Reminder;

/// <summary>The body of a snooze. <paramref name="Until"/>: an ISO 8601 time WITH its offset (or Z); one without is refused, never guessed.</summary>
public sealed record ReminderSnoozeRequest(string? Until);

/// <summary>The body of an override. <paramref name="RecipientRole"/>: a role code; empty means the rule's own recipient.</summary>
public sealed record ReminderOverrideRequest(string? RecipientRole);

/// <summary>What was recorded. Ids, codes and dates only.</summary>
public sealed record ReminderRequestResponse(
    Guid TaskId, string Offset, string DueDate, string Kind, DateTimeOffset? SnoozedUntil = null, string? RecipientRole = null);

/// <summary>Why a request was refused, for the route to answer.</summary>
internal sealed record ReminderRequestRefusal(int Status, string ErrorCode, string Detail);

internal static class ReminderRequestCodes
{
    internal const string InvalidRequest = "rules.reminder.invalid_request";
    internal const string Off = "rules.reminder.off";
    internal const string Unavailable = "rules.reminder.unavailable";
    internal const string Changed = "rules.reminder.changed";
    internal const string NoReminders = "rules.reminder.task_has_no_reminders";
    internal const string NotAReminder = "rules.reminder.not_a_reminder";
    internal const string SnoozePast = "rules.reminder.snooze_in_the_past";
    internal const string SnoozeTooEarly = "rules.reminder.snooze_before_reminder";
    internal const string SnoozeTooLate = "rules.reminder.snooze_too_late";
    internal const string Mandatory = "rules.reminder.mandatory";
    internal const string RoleUnknown = "rules.reminder.role_unknown";
    internal const string OffsetTooFar = "rules.reminder.offset_too_far";
    internal const string RoleIsAssignees = "rules.reminder.role_is_assignees";
    internal const string DigestOnly = "rules.reminder.digest_only";
    internal const string Superseded = "rules.reminder.superseded";
    internal const string AlreadyDelivered = "rules.reminder.already_delivered";
}

/// <summary>
/// spaarke-rules-engine-r1 #4473 (FR-22): what a person may ask of one Task's reminders. It checks the request against the same basis the sweep
/// computes from (<see cref="ReminderPlanner"/>), and refuses whatever the sweep would ignore, so an accepted request is never silently without
/// effect. The route has already asked the caller's own access to the Task.
/// </summary>
/// <remarks>
/// CLAUDE.md section 11. (1) Existing: <see cref="ReminderStore"/> writes the rows, <see cref="ReminderPlanner"/> computes the reminders; both are
/// used here. (2) Extension: the refusals belong to a person's request, not to the sweep, which must not depend on them. (3) Cost of doing
/// nothing: nobody can snooze, suppress or override a reminder.
/// </remarks>
internal sealed class ReminderRequestService
{
    private readonly IGenericEntityService _dataverse;
    private readonly ReminderSettingsSource _settings;
    private readonly ReminderPlanner _planner;
    private readonly ReminderStore _store;
    private readonly IOptions<ReminderSweepOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<ReminderRequestService> _logger;

    public ReminderRequestService(
        IGenericEntityService dataverse, ReminderSettingsSource settings, ReminderPlanner planner, ReminderStore store,
        IOptions<ReminderSweepOptions> options, TimeProvider time, ILogger<ReminderRequestService> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _planner = planner ?? throw new ArgumentNullException(nameof(planner));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Defers one reminder for <paramref name="person"/> only. Everyone else gets it at its own time.</summary>
    internal Task<(ReminderRequestResponse? Value, ReminderRequestRefusal? Refusal)> SnoozeAsync(
        Guid taskId, string offset, ReminderSnoozeRequest? body, Guid person, CancellationToken ct)
    {
        if (!TryReadTime(body?.Until, out var until))
            return Refused(StatusCodes.Status400BadRequest, ReminderRequestCodes.InvalidRequest, "until must be an ISO 8601 time with its offset, for example 2027-03-01T09:00:00-05:00.");

        return RunAsync(taskId, offset, person, (basis, _, settings, now) =>
        {
            var named = Resolved(basis, settings, basis.Rows, offset);
            if (named.Count == 0)
                return new Decision(Refusal: NotAReminder());
            if (named.All(r => IsDigest(r, settings)))
                return DigestOnly();
            if (until <= now)
                return Refuse(ReminderRequestCodes.SnoozePast, "The snooze must end in the future.");

            // Earlier than the reminder itself is not a snooze, and would move a Mandatory rule's reminder.
            var fires = ReminderResolver.FireDate(basis.DueDate, ParametersPeriod.Parse(offset));
            if (until < basis.Office.AtStartOfDay(NodaTime.LocalDate.FromDateOnly(fires)).ToDateTimeOffset())
                return Refuse(ReminderRequestCodes.SnoozeTooEarly, "The snooze must end on or after the day the reminder is due.");
            if (until > ReminderResolver.LatestSnooze(basis.DueDate, basis.Office))
                return Refuse(ReminderRequestCodes.SnoozeTooLate, "The snooze must end at least two hours before the due date ends.");
            return new Decision(new ReminderRequestRow(
                taskId, offset, basis.DueDate, person.ToString("D"), ReminderStore.KindSnooze, until, null, person));
        }, ct);
    }

    /// <summary>Stops one reminder of the Task for everyone. A Mandatory rule's own reminder is refused.</summary>
    internal Task<(ReminderRequestResponse? Value, ReminderRequestRefusal? Refusal)> SuppressAsync(
        Guid taskId, string offset, Guid person, CancellationToken ct) =>
        RunAsync(taskId, offset, person, (basis, before, _, _) =>
        {
            var own = basis.Rule.Reminders.Any(r => r.Before == before);
            if (own && basis.Rule.Mandatory)
                return Refuse(ReminderRequestCodes.Mandatory, "A mandatory rule's reminder cannot be suppressed.");
            if (!own && !basis.Rows.Any(r => r.Kind is ReminderRowKind.Override or ReminderRowKind.Suppress && r.Offset == offset))
                return new Decision(Refusal: NotAReminder());
            return new Decision(new ReminderRequestRow(
                taskId, offset, basis.DueDate, ReminderResolver.TaskKey, ReminderStore.KindSuppress, null, null, person));
        }, ct);

    /// <summary>Adds a reminder to the Task, or names another recipient for one. With no role it also takes back an earlier suppression.</summary>
    internal async Task<(ReminderRequestResponse? Value, ReminderRequestRefusal? Refusal)> OverrideAsync(
        Guid taskId, string offset, ReminderOverrideRequest? body, Guid person, CancellationToken ct)
    {
        var role = string.IsNullOrWhiteSpace(body?.RecipientRole) ? null : body.RecipientRole;
        IReadOnlyList<ParametersPeriod>? inUse = null;
        return await RunAsync(taskId, offset, person, (basis, before, settings, now) =>
        {
            if (role is not null && !settings.CanNotify(role))
                return Refuse(ReminderRequestCodes.RoleUnknown, "recipientRole is not a role this environment can notify.");

            // uac-r2 ruling 2026-12-22: a role that fills the Task's slots means whoever is assigned now, so naming it would tell nobody new.
            if (role is not null && basis.SlotRoles?.Contains(role) == true)
                return Refuse(ReminderRequestCodes.RoleIsAssignees, "On an assigned task this role means the people assigned to it, who are already told. Name another role.");

            // Taking back a suppression (and asking for that again) always stands, whatever the release or the reach is now: it also holds for the next due date.
            var standing = basis.Rows.Where(r => r.Offset == offset && (r.Kind is ReminderRowKind.Override or ReminderRowKind.Suppress))
                .OrderByDescending(r => r.ModifiedOn).ThenBy(r => r.Id).FirstOrDefault();
            var restores = role is null && standing is not null && (standing.Kind == ReminderRowKind.Suppress || string.IsNullOrWhiteSpace(standing.RecipientRole));
            if (restores)
                return new Decision(Row());
            if (inUse is null)
                return new Decision(Refusal: Unavailable());
            if (!Reaches(basis.DueDate, before, [settings.Horizon, .. inUse]))
                return Refuse(ReminderRequestCodes.OffsetTooFar, "The reminder is further ahead of the due date than reminders are sent.");
            if (basis.Rows.Any(r => r.Kind == ReminderRowKind.Log && r.RecipientKey == ReminderResolver.AllKey && r.Offset == offset
                                    && r.DueDate == basis.DueDate && r.DeliveredOn is not null))
            {
                return new Decision(Refusal: new ReminderRequestRefusal(StatusCodes.Status409Conflict, ReminderRequestCodes.AlreadyDelivered,
                    "This reminder has already been sent for the current due date."));
            }

            // What the sweep would do with this row: the same resolver, the row added.
            IReadOnlyList<ReminderRow> with = [.. basis.Rows, new ReminderRow(Guid.Empty, taskId, ReminderRowKind.Override, offset,
                basis.DueDate, ReminderResolver.TaskKey, role, null, null, DateTimeOffset.MaxValue)];
            bool IsAsked(ResolvedReminder r) => r.Offset == offset && (role is null || r.RecipientRole == role);
            if (Resolved(basis, settings, with, offset).Where(IsAsked).All(r => IsDigest(r, settings)))
                return DigestOnly();
            if (ReminderResolver.FireDate(basis.DueDate, before) <= basis.Today
                && !ReminderResolver.Plan(basis.Rule, settings, with, basis.DueDate, basis.Today, now, basis.Office, basis.SlotRoles)
                    .Due.SelectMany(d => d.Reminders).Any(IsAsked))
            {
                return Refuse(ReminderRequestCodes.Superseded, "A reminder closer to the due date has already taken this one's place.");
            }

            return new Decision(Row());

            ReminderRequestRow Row() => new(taskId, offset, basis.DueDate, ReminderResolver.TaskKey, ReminderStore.KindOverride, null, role, person);
        }, ct, async token => inUse = await _planner.OffsetsInUseAsync(token).ConfigureAwait(false)).ConfigureAwait(false);
    }

    private static List<ResolvedReminder> Resolved(TaskReminderBasis basis, ReminderSettings settings, IReadOnlyList<ReminderRow> rows, string offset) =>
        ReminderResolver.Resolve(basis.Rule, settings, rows, new Dictionary<string, int>(StringComparer.Ordinal)).Where(r => r.Offset == offset).ToList();

    /// <summary>A digest reminder is never sent (owner ruling 2026-12-22), so there is nothing to defer or to address to someone.</summary>
    private static bool IsDigest(ResolvedReminder reminder, ReminderSettings settings) =>
        reminder.Delivery == ParametersDelivery.Digest && settings.DigestLowUrgency;

    private static Decision DigestOnly() =>
        Refuse(ReminderRequestCodes.DigestOnly, "This reminder is not sent: the Daily Briefing shows the task instead.");

    /// <summary>
    /// Whether the sweep reads far enough ahead for this offset: no earlier than the longest of <paramref name="horizons"/>. An offset no
    /// calendar date can hold does not.
    /// </summary>
    private static bool Reaches(DateOnly due, ParametersPeriod before, IReadOnlyList<ParametersPeriod> horizons)
    {
        try
        {
            return ReminderResolver.FireDate(due, before) >= horizons.Min(h => ReminderResolver.FireDate(due, h));
        }
        catch (Exception ex) when (ex is OverflowException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private async Task<(ReminderRequestResponse? Value, ReminderRequestRefusal? Refusal)> RunAsync(
        Guid taskId, string offset, Guid person, Func<TaskReminderBasis, ParametersPeriod, ReminderSettings, DateTimeOffset, Decision> decide,
        CancellationToken ct, Func<CancellationToken, Task>? prepare = null)
    {
        if (person == Guid.Empty)
            throw new ArgumentException("The caller's systemuser is required.", nameof(person));
        if (!ParametersPeriod.TryParse(offset, out var before))
            return (null, new ReminderRequestRefusal(StatusCodes.Status400BadRequest, ReminderRequestCodes.InvalidRequest, "The reminder must be a period such as P7D or P1M."));
        if (!_options.Value.Enabled)
            return (null, Off());

        try
        {
            var state = ReminderSwitch.Of(await _settings.ReadAsync(ct).ConfigureAwait(false));
            if (state.Settings is not { } settings)
                return (null, state.ReasonCode == ReminderSwitch.SettingsUnavailableCode ? Unavailable() : Off());

            var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            var now = _time.GetUtcNow();
            var task = (await _dataverse.RetrieveMultipleAsync(ReminderQuery.One(taskId, app), ct).ConfigureAwait(false)).Entities.FirstOrDefault();
            if (task is null)
                return (null, NoReminders());
            var (basis, without) = await _planner.BasisAsync(task, settings, app, now, ct).ConfigureAwait(false);
            if (basis is null)
                return (null, without!.Plan is null ? Unavailable() : NoReminders());
            if (prepare is not null)
                await prepare(ct).ConfigureAwait(false);

            var decision = decide(basis, before, settings, now);
            if (decision.Row is not { } row)
                return (null, decision.Refusal!);

            var outcome = await _store.SetAsync(row, app, ct).ConfigureAwait(false);
            _logger.LogInformation("[RULES-REMINDER] Task {TaskId}, reminder {Offset}: request kind {Kind} by {PersonId}: {Outcome}.",
                taskId, offset, row.Kind, person, outcome);
            return outcome switch
            {
                ReminderWriteOutcome.Written => (new ReminderRequestResponse(
                    taskId, offset, ReminderDeliveryJobHandler.DateText(row.DueDate), KindText(row.Kind), row.SnoozeUntil, row.RecipientRole), null),
                ReminderWriteOutcome.Contended => (null, new ReminderRequestRefusal(StatusCodes.Status409Conflict, ReminderRequestCodes.Changed,
                    "The reminder was changed by someone else at the same time. Try again.")),
                _ => (null, Unavailable()),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The type only: a message can name a column value.
            _logger.LogWarning("[RULES-REMINDER] Task {TaskId}, reminder {Offset}: the request could not be carried out ({ExceptionType}).",
                taskId, offset, ex.GetType().Name);
            return (null, Unavailable());
        }
    }

    /// <summary>A time with its offset, cut to the second (what Dataverse keeps, and what the delivery job's key is made from).</summary>
    private static bool TryReadTime(string? text, out DateTimeOffset time)
    {
        time = default;
        if (!DateTimeOffset.TryParseExact(text, TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var read))
            return false;
        var utc = read.ToUniversalTime();
        time = utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerSecond));
        return true;
    }

    /// <summary>ISO 8601 only: a general parse reads 03/04 as a date, and takes a time alone as today.</summary>
    private static readonly string[] TimeFormats =
    [
        .. from time in new[] { "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF" }
           from offset in new[] { "zzz", "'Z'" }
           select time + offset,
    ];

    private static string KindText(int kind) => kind switch
    {
        ReminderStore.KindSnooze => "snooze",
        ReminderStore.KindSuppress => "suppress",
        _ => "override",
    };

    private static Decision Refuse(string code, string detail) => new(Refusal: new ReminderRequestRefusal(StatusCodes.Status422UnprocessableEntity, code, detail));

    private static Task<(ReminderRequestResponse?, ReminderRequestRefusal?)> Refused(int status, string code, string detail) =>
        Task.FromResult<(ReminderRequestResponse?, ReminderRequestRefusal?)>((null, new ReminderRequestRefusal(status, code, detail)));

    private static ReminderRequestRefusal NotAReminder() => new(
        StatusCodes.Status422UnprocessableEntity, ReminderRequestCodes.NotAReminder, "The task has no such reminder.");

    private static ReminderRequestRefusal NoReminders() => new(
        StatusCodes.Status422UnprocessableEntity, ReminderRequestCodes.NoReminders, "The task has no reminders to change: it is not an open rules engine task with a due date from today on.");

    private static ReminderRequestRefusal Off() => new(
        StatusCodes.Status503ServiceUnavailable, ReminderRequestCodes.Off, "Reminders are switched off in this environment.");

    private static ReminderRequestRefusal Unavailable() => new(
        StatusCodes.Status503ServiceUnavailable, ReminderRequestCodes.Unavailable, "The reminder cannot be changed now. Try again.");

    private sealed record Decision(ReminderRequestRow? Row = null, ReminderRequestRefusal? Refusal = null);
}
