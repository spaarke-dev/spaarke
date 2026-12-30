using Cronos;
using Microsoft.Xrm.Sdk;

namespace Sprk.Bff.Api.Services.SystemAlerts;

/// <summary>The status of a row. The values are the choices of <c>sprk_alertstatus</c>.</summary>
public enum SystemAlertStatus
{
    Open = 100000000,
    Acknowledged = 100000001,
    Closed = 100000002,
}

/// <summary>The columns of <c>sprk_systemalert</c> (<c>docs/data-model/sprk_systemalert.md</c>).</summary>
public static class SystemAlertColumns
{
    public const string Title = "sprk_name";
    public const string Key = "sprk_key";
    public const string Area = "sprk_area";
    public const string Severity = "sprk_severity";
    public const string Status = "sprk_alertstatus";
    public const string FirstSeen = "sprk_firstseen";
    public const string LastSeen = "sprk_lastseen";
    public const string TimesSeen = "sprk_timesseen";
    public const string Affected = "sprk_affected";
    public const string ReasonCode = "sprk_reasoncode";
    public const string CorrelationId = "sprk_correlationid";
    public const string WhatToDo = "sprk_whattodo";
    public const string Link = "sprk_link";
    public const string HandledBy = "sprk_handledby";
    public const string Note = "sprk_note";
}

/// <summary>What the rules need to know of the row as read. A row without a status counts as Closed.</summary>
public sealed record SystemAlertRow(SystemAlertStatus? Status, int TimesSeen);

/// <summary>What to write.</summary>
/// <param name="IsCreate">True: create the row with <see cref="SystemAlertProblem.RowId"/>. False: update the row that was read.</param>
/// <param name="Columns">
/// The columns to write, and no others, as <c>IGenericEntityService.UpdateIfRowVersionMatchesAsync</c> takes them: a column to clear holds
/// <see cref="DBNull.Value"/>. No value is ever null, which that method would skip. A create has nothing to clear, so it holds no
/// <see cref="DBNull"/>.
/// </param>
/// <param name="BellDue">True when the bell of this opening is due with this write.</param>
public sealed record SystemAlertChange(bool IsCreate, Dictionary<string, object> Columns, bool BellDue);

/// <summary>
/// The rules of a row's life (admin-monitoring-list-r1 FR-03, FR-04, FR-11; the state table in <c>spec.md</c>): from the row as read and one
/// raise or resolve to the change to write. Pure: it reads no clock and no Dataverse, so after a version conflict the service reads the row
/// again and asks again.
/// </summary>
public static class SystemAlertState
{
    /// <summary>The length of <c>sprk_correlationid</c>.</summary>
    private const int MaxCorrelationIdLength = 100;

    /// <summary>How many next occurrences of a job's schedule are compared.</summary>
    private const int ComparedOccurrences = 8;

    /// <summary>Occurrences are counted from this instant and not from now, so the same schedule always gives the same threshold.</summary>
    private static readonly DateTime ScheduleReference = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// The problem occurred. No row, or a Closed one, starts a new opening; an Open or Acknowledged row counts one more and keeps its
    /// status, so an administrator's Acknowledged is never turned back to Open.
    /// </summary>
    /// <param name="affected">A total, or null when the alert has no number.</param>
    /// <param name="correlationId">A technical id. Anything that does not look like one is not written (NFR-01).</param>
    /// <param name="firstSeen">When the problem began, for a source that knows it. Null for <paramref name="now"/>.</param>
    /// <param name="environmentUrl">The address of the app, which the code's link needs. Without a valid one the row has no link.</param>
    public static SystemAlertChange Raise(
        SystemAlertProblem problem,
        SystemAlertRow? row,
        DateTimeOffset now,
        int? affected = null,
        SystemAlertReason? reason = null,
        string? correlationId = null,
        DateTimeOffset? firstSeen = null,
        string? environmentUrl = null)
    {
        var columns = new Dictionary<string, object>();
        var status = SystemAlertStatus.Open;
        var timesSeen = 1;

        if (row is { Status: SystemAlertStatus.Open or SystemAlertStatus.Acknowledged })
        {
            status = row.Status.Value;
            timesSeen = row.TimesSeen + 1;
        }
        else
        {
            // The fixed texts are written on every opening, so a text changed in a later release reaches a row that exists already.
            columns[SystemAlertColumns.Title] = problem.Title;
            columns[SystemAlertColumns.Key] = problem.Key;
            columns[SystemAlertColumns.Area] = new OptionSetValue((int)problem.Code.Area);
            columns[SystemAlertColumns.Severity] = new OptionSetValue((int)problem.Code.Severity);
            columns[SystemAlertColumns.WhatToDo] = problem.Code.WhatToDo;
            columns[SystemAlertColumns.Link] = OrClear(SystemAlertLinks.Absolute(environmentUrl, problem.Code.Link));
            columns[SystemAlertColumns.Status] = new OptionSetValue((int)status);
            columns[SystemAlertColumns.FirstSeen] = (firstSeen ?? now).UtcDateTime;
            columns[SystemAlertColumns.HandledBy] = DBNull.Value;
            columns[SystemAlertColumns.Note] = DBNull.Value;
        }

        // A held e-mail can be sent again and held again while its row is open: then why and since when it is held change. The key is written
        // too, because the row closes only while its key and id belong together.
        if (problem.Code.SubjectKind == AlertSubjectKind.HeldEmail)
        {
            columns[SystemAlertColumns.Title] = problem.Title;
            columns[SystemAlertColumns.Key] = problem.Key;
            columns[SystemAlertColumns.FirstSeen] = (firstSeen ?? now).UtcDateTime;
        }

        // These describe the latest occurrence, so one without a number, reason or id clears what the last one left.
        columns[SystemAlertColumns.TimesSeen] = timesSeen;
        columns[SystemAlertColumns.LastSeen] = now.UtcDateTime;
        columns[SystemAlertColumns.Affected] = OrClear(affected);
        columns[SystemAlertColumns.ReasonCode] = OrClear(reason?.Code);
        columns[SystemAlertColumns.CorrelationId] = OrClear(TechnicalIdOrNull(correlationId));

        if (row is null)
        {
            foreach (var (column, _) in columns.Where(pair => pair.Value is DBNull).ToList())
            {
                columns.Remove(column);
            }
        }

        var bellDue = status == SystemAlertStatus.Open && timesSeen == BellThreshold(problem.Code.Severity, problem.Subject);
        return new SystemAlertChange(IsCreate: row is null, columns, bellDue);
    }

    /// <summary>The cause is gone: an Open or Acknowledged row is closed. Null (write nothing) without a row, or for a Closed one.</summary>
    public static SystemAlertChange? Resolve(SystemAlertRow? row) =>
        row is { Status: SystemAlertStatus.Open or SystemAlertStatus.Acknowledged }
            ? new SystemAlertChange(
                IsCreate: false,
                new Dictionary<string, object> { [SystemAlertColumns.Status] = new OptionSetValue((int)SystemAlertStatus.Closed) },
                BellDue: false)
            : null;

    /// <summary>
    /// The occurrence of an opening at which the bell rings (FR-11), or null for never. Information never rings. A job that runs more often
    /// than once a day rings at the second failure; everything else rings at the first.
    /// </summary>
    public static int? BellThreshold(SystemAlertSeverity severity, AlertSubject? subject) =>
        severity == SystemAlertSeverity.Information ? null
        : subject is { Kind: AlertSubjectKind.Job } && RunsMoreOftenThanDaily(subject.CronSchedule) ? 2
        : 1;

    /// <summary>
    /// True when two of the schedule's next <see cref="ComparedOccurrences"/> occurrences are less than 24 hours apart. A schedule with fewer
    /// than two next occurrences, or one that cannot be read, counts as daily or less often, so its first failure rings.
    /// </summary>
    private static bool RunsMoreOftenThanDaily(string? schedule)
    {
        // Parsed as the scheduler does (ScheduledJobHost.ParseCron, internal there): six fields have seconds, and times are UTC.
        var fields = (schedule ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var format = fields.Length == 6 ? CronFormat.IncludeSeconds : CronFormat.Standard;
        if (!CronExpression.TryParse(string.Join(' ', fields), format, out var cron))
        {
            return false;
        }

        var previous = cron.GetNextOccurrence(ScheduleReference, TimeZoneInfo.Utc);
        for (var i = 1; i < ComparedOccurrences && previous is { } from; i++)
        {
            var next = cron.GetNextOccurrence(from, TimeZoneInfo.Utc);
            if (next - from < TimeSpan.FromHours(24))
            {
                return true;
            }

            previous = next;
        }

        return false;
    }

    private static object OrClear(object? value) => value ?? DBNull.Value;

    /// <summary>The id when it has the shape of one (letters, digits and <c>- _ . : |</c>, no spaces) and fits the column; else null.</summary>
    internal static string? TechnicalIdOrNull(string? value) =>
        value?.Trim() is { Length: > 0 and <= MaxCorrelationIdLength } id
        && id.All(character => char.IsAsciiLetterOrDigit(character) || "-_.:|".Contains(character))
            ? id
            : null;
}
