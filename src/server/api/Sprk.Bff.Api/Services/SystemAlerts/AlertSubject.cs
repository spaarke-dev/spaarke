using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Intake;

namespace Sprk.Bff.Api.Services.SystemAlerts;

/// <summary>
/// What an alert is about (admin-monitoring-list-r1 FR-06): a scheduled job, a configured queue or a reason code, and never a business
/// record. The factory methods are the only way to make one. Each returns null for a value that is not on its list; the caller then writes
/// no row and logs the alert code only.
/// </summary>
public sealed class AlertSubject
{
    /// <summary>The longest id: with the longest area and a kind it still fits <c>sprk_key</c> (200).</summary>
    private const int MaxIdLength = 150;

    private AlertSubject(AlertSubjectKind kind, string id, string? displayName, string? cronSchedule = null)
    {
        Kind = kind;
        Id = id;
        DisplayName = displayName;
        CronSchedule = cronSchedule;
    }

    public AlertSubjectKind Kind { get; }

    /// <summary>The last part of the key, in lower case.</summary>
    public string Id { get; }

    /// <summary>The name for the title: the job's display name or the queue's name. Null for a reason, whose title has no open place.</summary>
    public string? DisplayName { get; }

    /// <summary>The job's schedule, which decides when its bell rings. Null for a queue and a reason.</summary>
    public string? CronSchedule { get; }

    /// <summary>A scheduled job, from the definition the scheduler keeps. Null when there is none, or when it has no id or display name.</summary>
    public static AlertSubject? Job(BackgroundJobDefinition? definition) =>
        definition is not null && !string.IsNullOrWhiteSpace(definition.DisplayName) && ToId(definition.JobId) is { } id
            ? new(AlertSubjectKind.Job, id, definition.DisplayName.Trim(), definition.CronSchedule)
            : null;

    /// <summary>
    /// A queue on <paramref name="allowedNames"/> (upper and lower case are the same, as in <c>DeadLetterQueueService</c>). The name shown
    /// is the one on the list, not the one passed.
    /// </summary>
    public static AlertSubject? Queue(string? name, IEnumerable<string> allowedNames)
    {
        var allowed = allowedNames.FirstOrDefault(candidate => string.Equals(candidate, name?.Trim(), StringComparison.OrdinalIgnoreCase));
        return ToId(allowed) is { } id ? new(AlertSubjectKind.Queue, id, allowed) : null;
    }

    /// <summary>A reason code on the closed list (<see cref="SystemAlertReason.All"/>).</summary>
    public static AlertSubject? Reason(string? reasonCode) =>
        SystemAlertReason.Find(reasonCode) is { } reason ? new(AlertSubjectKind.Reason, reason.Code, displayName: null) : null;

    private static string? ToId(string? value)
    {
        var id = value?.Trim().ToLowerInvariant();
        return id is { Length: > 0 and <= MaxIdLength } ? id : null;
    }
}

/// <summary>
/// One problem, and so one row: an alert code with the subject that code asks for. It holds what the two give together: the key, the row id
/// calculated from it (FR-02) and the filled title.
/// </summary>
public sealed class SystemAlertProblem
{
    /// <summary>The length of <c>sprk_name</c>.</summary>
    private const int MaxTitleLength = 200;

    private SystemAlertProblem(SystemAlertCode code, AlertSubject? subject)
    {
        Code = code;
        Subject = subject;
        Key = subject is null ? code.Name : $"{code.Name}:{subject.Id}";
        RowId = IntakeRunStore.NameGuid($"system-alert|{Key}");

        var title = code.Title.Replace(SystemAlertCode.NamePlace, subject?.DisplayName, StringComparison.Ordinal);
        Title = title.Length <= MaxTitleLength ? title : title[..MaxTitleLength];
    }

    public SystemAlertCode Code { get; }

    public AlertSubject? Subject { get; }

    /// <summary><c>area:kind:subject</c>, or <c>area:kind</c> without a subject, in lower case. Safe to log.</summary>
    public string Key { get; }

    /// <summary>The row's id. The same key gives the same id on every server.</summary>
    public Guid RowId { get; }

    /// <summary>The code's title with the display name in its place.</summary>
    public string Title { get; }

    /// <summary>
    /// The problem, or null when <paramref name="subject"/> is not of the kind <paramref name="code"/> asks for. A subject that was refused
    /// arrives here as null, so it never becomes a row without a subject.
    /// </summary>
    public static SystemAlertProblem? For(SystemAlertCode code, AlertSubject? subject) =>
        (subject?.Kind ?? AlertSubjectKind.None) == code.SubjectKind ? new(code, subject) : null;
}
