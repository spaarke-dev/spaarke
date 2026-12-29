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

    /// <summary>
    /// <c>rules:run-failed</c>: a rules run ended without success and is not tried again (FR-24). One row per reason code on the list
    /// (<see cref="SystemAlertReason"/>). A person closes it. No link, because no view shows failed rules runs only.
    /// </summary>
    public static readonly SystemAlertCode RulesRunFailed = Define(
        SystemAlertArea.Rules,
        kind: "run-failed",
        SystemAlertSeverity.Warning,
        AlertSubjectKind.Reason,
        title: "Rules runs failed",
        whatToDo: "Search the server log for the reason code of this alert, at the times shown, to find the runs and the cause. "
            + "Correct the cause and close the alert; it does not close by itself.");

    /// <summary><c>rules:run-stopped-other</c>: as <see cref="RulesRunFailed"/>, one row for every reason code that is not on the list.</summary>
    public static readonly SystemAlertCode RulesRunStoppedOther = Define(
        SystemAlertArea.Rules,
        kind: "run-stopped-other",
        SystemAlertSeverity.Warning,
        AlertSubjectKind.None,
        title: "Rules runs stopped",
        whatToDo: "Rules runs stopped and need a look. The server log has the reason, at the times shown. "
            + "Close the alert when this is done; it does not close by itself.");

    // The codes of fired Azure alerts (FR-26): no subject and no link. AzureAlertReader says which alert rule has which code.

    public static readonly SystemAlertCode AzureAiFailureRate = Azure(
        "ai-failure-rate", SystemAlertSeverity.Critical, "AI requests are failing often", "Check the AI service and the application log.");

    public static readonly SystemAlertCode AzureCircuitBreakerOpen = Azure(
        "circuit-breaker-open", SystemAlertSeverity.Critical, "A connected service is being skipped after errors",
        "Find the failing service in the application log.");

    public static readonly SystemAlertCode AzureSearchSlow = Azure(
        "search-slow", SystemAlertSeverity.Warning, "Document search is slow", "Check the load on the search service.");

    public static readonly SystemAlertCode AzureToolFailures = Azure(
        "tool-failures", SystemAlertSeverity.Warning, "AI tool runs have changed sharply", "Check the application log for failed tool runs.");

    public static readonly SystemAlertCode AzureCacheMissSpike = Azure(
        "cache-miss-spike", SystemAlertSeverity.Warning, "The cache is missing more than usual", "Check for a recent release or cache restart.");

    public static readonly SystemAlertCode AzureTokenUsageHigh = Azure(
        "token-usage-high", SystemAlertSeverity.Warning, "AI token use is unusually high", "Check recent AI activity and cost.");

    public static readonly SystemAlertCode AzureOntologyWriterFailures = Azure(
        "ontology-writer-failures", SystemAlertSeverity.Critical, "Signals or decision records could not be written",
        "Check the application log for the writer's reason.");

    public static readonly SystemAlertCode AzureOntologyEvaluatorStalled = Azure(
        "ontology-evaluator-stalled", SystemAlertSeverity.Critical, "No successful signal check in 24 hours",
        "Check the signal re-evaluation job.");

    public static readonly SystemAlertCode AzureRedisHitRateLow = Azure(
        "redis-hit-rate-low", SystemAlertSeverity.Warning, "The cache hit rate is low", "Check cache key versions and lifetimes.");

    public static readonly SystemAlertCode AzureRedisSlow = Azure(
        "redis-slow", SystemAlertSeverity.Warning, "Cache calls are slow", "Check the cache size and network.");

    public static readonly SystemAlertCode AzureRedisMemoryHigh = Azure(
        "redis-memory-high", SystemAlertSeverity.Warning, "The cache is running out of memory", "Consider the next cache size.");

    public static readonly SystemAlertCode AzureNotificationTotalFailure = Azure(
        "notification-total-failure", SystemAlertSeverity.Critical, "A notification failed for every user",
        "Check the application log for the failing playbook.");

    public static readonly SystemAlertCode AzureNotificationAllSkipped = Azure(
        "notification-all-skipped", SystemAlertSeverity.Warning, "A notification was skipped for every user",
        "Check the role and the query the playbook needs.");

    /// <summary><c>azure:other</c>: a fired alert of a rule that has no code of its own. The rule's name is in the log only.</summary>
    public static readonly SystemAlertCode AzureOther = Azure(
        "other", SystemAlertSeverity.Warning, "Azure reported an alert", "See which rule fired.",
        closing: "The alert closes by itself when Azure reports it resolved. Azure never does so for some rules: then set this alert to "
            + "Acknowledged, and close it when Azure no longer lists it.");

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

    private static SystemAlertCode Azure(string kind, SystemAlertSeverity severity, string title, string firstStep,
        string closing = "The alert closes by itself when Azure reports it resolved.") => Define(
        SystemAlertArea.Azure,
        kind,
        severity,
        AlertSubjectKind.None,
        title,
        firstStep + " Open Azure Monitor alerts for this environment for details. " + closing);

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

    // The reason codes of a failed rules run (FR-24) that are shown under their own name. Only listed codes are; every other code shares
    // rules:run-stopped-other. A new line needs a yes of spaarke-rules-engine-r1 and of uac-r2 first.
    // These are the codes the engine itself uses.

    static SystemAlertReason()
    {
        string[] rulesRunCodes =
        [
            // The release and the settings a run needs
            "rules.release.none",
            "rules.release.pending",
            "rules.release.unavailable",
            "rules.release.unknown_marker",
            "rules.settings.unavailable",

            // What a run reads
            "rules.action.incomplete",
            "rules.evaluate.base_date_unavailable",
            "rules.evaluate.candidate_unavailable",
            "rules.evaluate.completed_task_unavailable",
            "rules.evaluate.missed_task_unavailable",
            "rules.event_type.read_failed",
            "rules.facts.contract_version",
            "rules.facts.family_unreadable",
            "rules.facts.fault",
            "rules.facts.not_configured",
            "rules.open_blocks.too_large",
            "rules.open_blocks.unavailable",
            "rules.subject.unavailable",

            // The run itself
            "rules.engine.fault",
            "rules.run.fault",
            "rules.run.plan_too_large",

            // Carrying out the plan
            "rules.exec.alternative_missing",
            "rules.exec.claim_fault",
            "rules.exec.compensation_fault",
            "rules.exec.failed",
            "rules.exec.fault",
            "rules.exec.handler_fault",
            "rules.exec.period_tasks_unread",
            "rules.exec.renewal_inputs_unavailable",
            "rules.exec.renewal_lease_unavailable",
            "rules.exec.unknown_kind",
        ];

        foreach (var code in rulesRunCodes)
        {
            Define(code);
        }
    }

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
