using Sprk.Bff.Api.Services.Signals.Actions;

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
    HeldEmail,
}

/// <summary>
/// The closed list of alert codes (admin-monitoring-list-r1 FR-06). A code fixes everything a row says: area, kind, severity, title,
/// "what to do" and link. A producer picks a code from this list and cannot pass text of its own (NFR-01).
/// </summary>
/// <remarks>
/// To add a code, add one <see cref="Define"/> line: that also puts it on <see cref="All"/>, which the test over the whole list reads.
/// Only a code whose subject is a job, a queue or a held e-mail may have a place in its title (<see cref="NamePlace"/>).
/// </remarks>
public sealed class SystemAlertCode
{
    /// <summary>The one open place a title can have. It takes the display name of a registered job or a configured queue, or the fixed text of a held e-mail's reason.</summary>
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
    /// is one such queue. The link opens the list of the <see cref="CommunicationsHeldEmail"/> rows.
    /// </summary>
    public static readonly SystemAlertCode CommunicationsHeld = Define(
        SystemAlertArea.Communications,
        kind: "held",
        SystemAlertSeverity.Critical,
        AlertSubjectKind.None,
        title: "Inbound e-mail is held",
        whatToDo: "Open the link for the list of held e-mails; the admin command GET /api/admin/communications/held lists them too. Each has a "
            + "reason code. Correct the cause and send the e-mail again, or file it by hand and remove it, with the admin commands. The "
            + "monitoring guide explains the commands and the codes. The alert closes by itself when none is left. The number affected is counted "
            + "up to 100, so 100 means 100 or more.",
        link: SystemAlertLinks.HeldEmails);

    /// <summary>
    /// <c>communications:held-email</c>: one held e-mail, for the list in the app (FR-27). A copy of the queue for reading: nothing decides
    /// about an e-mail from it. Information, so it never rings and no mail is sent; <see cref="CommunicationsHeld"/> does that for all of them.
    /// </summary>
    public static readonly SystemAlertCode CommunicationsHeldEmail = Define(
        SystemAlertArea.Communications,
        kind: "held-email",
        SystemAlertSeverity.Information,
        AlertSubjectKind.HeldEmail,
        title: "Inbound e-mail held: " + NamePlace,
        whatToDo: "The monitoring guide says what to do for each reason code. The correlation id holds the message number for the admin commands "
            + "\"send again\" and \"remove\" and, when the e-mail is filed, the id of its communication. This row closes by itself when the e-mail "
            + "is no longer held. Closing it by hand does not settle the e-mail: the row opens again.");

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

    // The daily renewal check (FR-24; spaarke-rules-engine-r1 task 405m). No subject and no link.

    /// <summary><c>rules:renewal-check-not-finished</c>: the daily renewal check is late. Raised and resolved by the sweep, since a check that does not run cannot report itself.</summary>
    public static readonly SystemAlertCode RulesRenewalCheckNotFinished = Define(
        SystemAlertArea.Rules,
        kind: "renewal-check-not-finished",
        SystemAlertSeverity.Critical,
        AlertSubjectKind.None,
        title: "The daily renewal check has not finished",
        whatToDo: "No complete check of all renewals ended in the last 26 hours. Make sure the check is switched on, and search the application log "
            + "for its last run. The alert closes by itself after the next complete check.");

    /// <summary>
    /// <c>rules:renewal-check-look</c>: a complete pass of the check found something for an administrator. One general code; the log line with
    /// its correlation id has the rest. It never has a number, and a person closes it.
    /// </summary>
    public static readonly SystemAlertCode RulesRenewalCheckLook = Define(
        SystemAlertArea.Rules,
        kind: "renewal-check-look",
        SystemAlertSeverity.Warning,
        AlertSubjectKind.None,
        title: "The daily renewal check needs a look",
        whatToDo: "Search the application log for the correlation id of this alert to see what the check found, and correct the cause. "
            + "Close the alert when this is done; it does not close by itself.");

    /// <summary><c>rules:renewal-findings-unassigned</c>: open Tasks of the renewal check that are assigned to nobody. One total, closed by a complete pass with none.</summary>
    public static readonly SystemAlertCode RulesRenewalFindingsUnassigned = Define(
        SystemAlertArea.Rules,
        kind: "renewal-findings-unassigned",
        SystemAlertSeverity.Warning,
        AlertSubjectKind.None,
        title: "Renewal findings have nobody assigned",
        whatToDo: "Some renewal findings are assigned to nobody, so they are in nobody's Daily Briefing. In the list of events, open the view "
            + "\"All Tasks Open\", add the column Assigned To, and find the tasks \"Check the renewals of this IP right\" with nobody in it. "
            + "Assign them to someone who can open the right. The alert closes by itself when a complete check finds none.");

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

    /// <summary>The fixed title, with <see cref="NamePlace"/> when the subject is a job, a queue or a held e-mail. The filled title is <see cref="SystemAlertProblem.Title"/>.</summary>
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

    // The reasons of a held e-mail (FR-27): the codes of Services.Communication.HeldEmail, each with the text its row shows. A list of its
    // own, so none of them can become the subject of a rules alert. A text names the kind of fault only: never a record, a person or an access.
    private static readonly Dictionary<string, SystemAlertReason> HeldEmails = new[]
    {
        new SystemAlertReason("RecordOwnerUnresolved", "its filing could not be decided"),
        new SystemAlertReason("StorageIncomplete", "not all files are stored"),
        new SystemAlertReason("LookupFailed", "a read failed"),
        new SystemAlertReason("NotStarted", "the run could not start"),
        new SystemAlertReason("NotCreated", "it could not be filed"),
        new SystemAlertReason("MessageGone", "it is no longer in the mailbox"),
        new SystemAlertReason("StateUnknown", "the state of its run could not be read"),
        new SystemAlertReason("TooOldToResume", "it is too old to continue"),
        new SystemAlertReason("LockNotAcquired", "another run was working on it"),
        new SystemAlertReason("IntakeIncomplete", "its request is not complete"),
        new SystemAlertReason("IntakeRefused", "its request must be completed by hand"),
        new SystemAlertReason("Other", "a step after filing failed"),
        new SystemAlertReason("InvalidPayload", "the message does not name an e-mail"),
        new SystemAlertReason("InvalidFormat", "the message could not be read"),
        new SystemAlertReason("WrongQueue", "the message is not about an e-mail"),
        new SystemAlertReason("Poisoned", "its run failed"),
        new SystemAlertReason("MaxRetriesExceeded", "its run failed on every try"),
        new SystemAlertReason("MaxDeliveryCountExceeded", "its run failed on every try"),
        new SystemAlertReason("ProcessingError", "an unexpected error"),
        new SystemAlertReason("TTLExpiredException", "the message waited too long"),
        new SystemAlertReason("Unknown", "reason not known"),
    }.ToDictionary(reason => reason.Code, StringComparer.Ordinal);

    private SystemAlertReason(string code, string? text = null)
    {
        Code = code;
        Text = text;
    }

    /// <summary>Every reason code, those of a held e-mail not included.</summary>
    public static IReadOnlyList<SystemAlertReason> All => Defined;

    /// <summary>The code, in lower case; for a held e-mail as the admin command shows it. Safe to log.</summary>
    public string Code { get; }

    /// <summary>The fixed text for the title. Only a reason of <see cref="HeldEmail"/> has one.</summary>
    public string? Text { get; }

    /// <summary>The reason of a held e-mail with this code of <c>Services.Communication.HeldEmail</c>; <c>Unknown</c> for any other code.</summary>
    public static SystemAlertReason HeldEmail(string code) => HeldEmails.GetValueOrDefault(code) ?? HeldEmails["Unknown"];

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
/// here holds no record id.
/// </summary>
public static class SystemAlertLinks
{
    /// <summary>
    /// The id of the view "Held e-mails". <c>scripts/Deploy-SystemAlertUi.ps1</c> creates the view with this id, so it is the same in every
    /// environment; its tests compare the two.
    /// </summary>
    public const string HeldEmailsViewId = "b522f53f-5161-2702-f13b-fa9c39f9314c";

    /// <summary>The view "Held e-mails": the open rows of <c>communications:held-email</c>.</summary>
    public const string HeldEmails =
        "/main.aspx?appname=sprk_MatterManagement&pagetype=entitylist&etn=sprk_systemalert&viewid=%7B" + HeldEmailsViewId + "%7D&viewtype=1039";

    /// <summary>Every allowed path.</summary>
    public static IReadOnlyList<string> All { get; } = [HeldEmails];

    /// <summary>
    /// The path as a full address, which the app shows as a link: it does not open a path alone. Null without a path, and when
    /// <paramref name="environmentUrl"/> (<c>Dataverse:EnvironmentUrl</c>) is not an https address.
    /// </summary>
    public static string? Absolute(string? environmentUrl, string? path) =>
        path is not null && InquiryRecordFacts.AppRoot(environmentUrl) is { } root ? root + path : null;
}
