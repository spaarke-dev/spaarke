namespace Sprk.Bff.Api.Services.SystemAlerts;

/// <summary>The part of the system an alert is about. The values are the choices of <c>sprk_area</c>; the lower-case name starts the key.</summary>
public enum SystemAlertArea
{
    Jobs = 100000000,
    Queues = 100000001,
    Rules = 100000002,
    Communications = 100000003,
    Documents = 100000004,
    Azure = 100000005,
}

/// <summary>How serious an alert is. The values are the choices of <c>sprk_severity</c>.</summary>
public enum SystemAlertSeverity
{
    Critical = 100000000,
    Warning = 100000001,
    Information = 100000002,
}

/// <summary>What an alert code needs as its subject (<see cref="AlertSubject"/>): exactly this kind, or none.</summary>
public enum AlertSubjectKind
{
    None,
    Job,
    Queue,
    Reason,
}

/// <summary>
/// The closed list of alert codes (admin-monitoring-list-r1 FR-06). A code fixes everything a row says: area, kind, severity, title,
/// "what to do" and link. A producer picks a code from this list and cannot pass text of its own (NFR-01).
/// </summary>
/// <remarks>
/// To add a code, add one <see cref="Define"/> line: that also puts it on <see cref="All"/>, which the test over the whole list reads.
/// Only a code whose subject is a job or a queue may have a place in its title (<see cref="NamePlace"/>).
/// </remarks>
public sealed class SystemAlertCode
{
    /// <summary>The one open place a title can have. It takes the display name of a registered job or a configured queue.</summary>
    public const string NamePlace = "{name}";

    // Before the codes: static fields are initialized in this order, and Define adds to this list.
    private static readonly List<SystemAlertCode> Defined = [];

    /// <summary><c>jobs:failed</c>: a run of a scheduled job failed, after its retries. No link, because jobs have no screen.</summary>
    public static readonly SystemAlertCode JobsFailed = Define(
        SystemAlertArea.Jobs,
        kind: "failed",
        SystemAlertSeverity.Warning,
        AlertSubjectKind.Job,
        title: "Scheduled job keeps failing: " + NamePlace,
        whatToDo: "Search the application log for the correlation id of this alert to find the cause, and correct it. "
            + "The alert closes by itself after the next successful run of the job.");

    /// <summary><c>queues:failed</c>: a queue holds failed messages. No link, because queues have no screen.</summary>
    public static readonly SystemAlertCode QueuesFailed = Define(
        SystemAlertArea.Queues,
        kind: "failed",
        SystemAlertSeverity.Warning,
        AlertSubjectKind.Queue,
        title: "Messages failed in queue: " + NamePlace,
        whatToDo: "Correct the cause and send the failed messages of this queue again; the alert closes by itself when none is left. "
            + "The number affected is counted up to 100, so 100 means 100 or more.");

    /// <summary>
    /// <c>communications:held</c>: inbound e-mails are held in the dead-letter queue of the communication queue. No subject, because there
    /// is one such queue, and no link, because queues have no screen.
    /// </summary>
    public static readonly SystemAlertCode CommunicationsHeld = Define(
        SystemAlertArea.Communications,
        kind: "held",
        SystemAlertSeverity.Critical,
        AlertSubjectKind.None,
        title: "Inbound e-mail is held",
        whatToDo: "Find the messages in the dead-letter queue of the communication queue (Azure portal, Service Bus Explorer) and the cause in "
            + "the application log. Correct the cause and send each message again there, or file the e-mail by hand; then remove the original "
            + "message. The alert closes by itself when none is left. The number affected is counted up to 100, so 100 means 100 or more.");

    private SystemAlertCode(
        SystemAlertArea area, string kind, SystemAlertSeverity severity, AlertSubjectKind subjectKind, string title, string whatToDo, string? link)
    {
        Name = $"{area.ToString().ToLowerInvariant()}:{kind}";
        Area = area;
        Severity = severity;
        SubjectKind = subjectKind;
        Title = title;
        WhatToDo = whatToDo;
        Link = link;
    }

    /// <summary>Every alert code.</summary>
    public static IReadOnlyList<SystemAlertCode> All => Defined;

    /// <summary>The code itself, <c>area:kind</c> in lower case, for example <c>jobs:failed</c>. Safe to log.</summary>
    public string Name { get; }

    public SystemAlertArea Area { get; }

    public SystemAlertSeverity Severity { get; }

    public AlertSubjectKind SubjectKind { get; }

    /// <summary>The fixed title, with <see cref="NamePlace"/> when the subject is a job or a queue. The filled title is <see cref="SystemAlertProblem.Title"/>.</summary>
    public string Title { get; }

    /// <summary>One or two fixed sentences for the administrator.</summary>
    public string WhatToDo { get; }

    /// <summary>A path from <see cref="SystemAlertLinks.All"/>, or null for no link.</summary>
    public string? Link { get; }

    public override string ToString() => Name;

    private static SystemAlertCode Define(
        SystemAlertArea area,
        string kind,
        SystemAlertSeverity severity,
        AlertSubjectKind subjectKind,
        string title,
        string whatToDo,
        string? link = null)
    {
        var code = new SystemAlertCode(area, kind, severity, subjectKind, title, whatToDo, link);
        Defined.Add(code);
        return code;
    }
}

/// <summary>
/// The closed list of reason codes (FR-06): the short code in <c>sprk_reasoncode</c> that says why, and the subject of an alert that has
/// one row per reason. A producer whose code is not on the list passes none; it never passes text.
/// </summary>
public sealed class SystemAlertReason
{
    // Before the reasons, for the same reason as in SystemAlertCode.
    private static readonly List<SystemAlertReason> Defined = [];

    /// <summary>A run ended without success.</summary>
    public static readonly SystemAlertReason RunFailed = Define("run-failed");

    private SystemAlertReason(string code) => Code = code;

    /// <summary>Every reason code.</summary>
    public static IReadOnlyList<SystemAlertReason> All => Defined;

    /// <summary>The code, in lower case. Safe to log.</summary>
    public string Code { get; }

    /// <summary>The reason with this code (upper and lower case are the same), or null when the code is not on the list.</summary>
    public static SystemAlertReason? Find(string? code) =>
        Defined.FirstOrDefault(reason => string.Equals(reason.Code, code?.Trim(), StringComparison.OrdinalIgnoreCase));

    public override string ToString() => Code;

    private static SystemAlertReason Define(string code)
    {
        var reason = new SystemAlertReason(code);
        Defined.Add(reason);
        return reason;
    }
}

/// <summary>
/// The fixed list of paths inside the app that an alert can link to (FR-06): a list, a view or a run, never one business record, so a path
/// here holds no record id. Empty until a code has a screen to open.
/// </summary>
public static class SystemAlertLinks
{
    /// <summary>Every allowed path.</summary>
    public static IReadOnlyList<string> All { get; } = [];
}
