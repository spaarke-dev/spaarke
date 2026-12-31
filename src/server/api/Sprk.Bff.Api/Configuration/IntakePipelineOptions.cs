namespace Sprk.Bff.Api.Configuration;

/// <summary>
/// Kill switches of the intake pipeline (spaarke-intake-pipeline-r1 NFR-08, ADR-032), bound from the
/// <c>IntakePipeline</c> section and read through <c>IOptionsMonitor</c> on every use, so an App Service setting change
/// takes effect without a redeploy (<c>IntakePipeline__Harnesses__nda=false</c>).
/// </summary>
/// <remarks>
/// <para><b>Absent means enabled.</b> A door or harness is off only when its entry says <c>false</c>; the switches exist
/// to stop one thing quickly, not to opt each new harness in. The exceptions ship off and are turned on per stamp
/// (<see cref="DoorsOffUnlessEnabled"/>, task 021a review finding 3).</para>
/// <para><b>Harness off</b>: <c>IntakeRunJobHandler</c> holds the run with admin-attention text before it calls the
/// harness (never Failed, never Completed); re-enabling and re-driving resumes it from its stored state.
/// <b>Door off</b>: enforced by each door (Front Door 021, Console 022, email 040, Copilot 044) with
/// <see cref="IsDoorEnabled"/> before it creates a request; the orchestrator does not re-check it, because a run that was
/// already accepted finishes.</para>
/// <para>§11: <i>Existing</i> - <c>EbillingOptions.Enabled</c> is one flag for one pipeline; the per-door and per-harness
/// split is the NFR-08 requirement. <i>Extension</i> - no existing options class covers intake. <i>Cost of doing
/// nothing</i> - a misbehaving harness or door could only be stopped by a redeploy (NFR-08 fails).</para>
/// </remarks>
public sealed class IntakePipelineOptions
{
    public const string SectionName = "IntakePipeline";

    /// <summary>
    /// Per-door switches, keyed by the door name (<c>FrontDoor</c>, <c>Console</c>, <c>Email</c>, <c>Copilot</c>, <c>JobBSuggest</c>),
    /// matched case-insensitively. Absent → enabled, except the doors in <see cref="DoorsOffUnlessEnabled"/>.
    /// </summary>
    public Dictionary<string, bool> Doors { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Per-harness switches, keyed by the harness key (<c>nda</c>), matched case-insensitively. Absent → enabled.</summary>
    public Dictionary<string, bool> Harnesses { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// How often, in seconds, a delivery refreshes its run claim while it waits on a long step (the AI call, a harness step,
    /// the persist, the door return), so a redelivery of the same message takes the run over only after the holder fell silent
    /// (task 013 review F1). Bounded by <c>IntakeRunStore.ClaimHeartbeat</c> to 5 s through a third of the same-job takeover
    /// age (60 s, so at most 20 s): a refresh can miss twice before a takeover is allowed. Absent or not positive: 20.
    /// </summary>
    public int ClaimHeartbeatSeconds { get; set; } = 20;

    /// <summary>
    /// Task 016 (FR-10, spec Assumptions): below this classification confidence a request goes to manual triage instead of a harness.
    /// App setting <c>IntakePipeline__TriageConfidenceThreshold</c>. Read through <see cref="EffectiveTriageConfidenceThreshold"/>, which
    /// bounds it to <see cref="MinTriageConfidenceThreshold"/>..<see cref="MaxTriageConfidenceThreshold"/>: a number outside that range
    /// (or <c>NaN</c>) is a setting mistake and falls back to <see cref="DefaultTriageConfidenceThreshold"/>, so a typo in the number can
    /// never route a barely-classified document to a harness. A value that is not a number at all does NOT fall back: the
    /// <c>Configure&lt;IntakePipelineOptions&gt;</c> binding throws when <c>IOptionsMonitor.CurrentValue</c> is read, so every intake run
    /// and approval that reads the options fails until the setting is corrected (this class has no validation path, so the mistake is
    /// not caught at start).
    /// </summary>
    public double TriageConfidenceThreshold { get; set; } = DefaultTriageConfidenceThreshold;

    /// <summary>0.85: the <c>agreement-classify</c> confirm threshold (spec Assumptions).</summary>
    public const double DefaultTriageConfidenceThreshold = 0.85;

    /// <summary>The lowest threshold accepted: below it, a coin-flip classification would reach a harness.</summary>
    public const double MinTriageConfidenceThreshold = 0.5;

    /// <summary>The highest threshold accepted: 1.0 sends every request that is not a certain classification to triage.</summary>
    public const double MaxTriageConfidenceThreshold = 1.0;

    /// <summary>The threshold in force: <see cref="TriageConfidenceThreshold"/> when within the bounds, else the default.</summary>
    public double EffectiveTriageConfidenceThreshold() =>
        TriageConfidenceThreshold is >= MinTriageConfidenceThreshold and <= MaxTriageConfidenceThreshold
            ? TriageConfidenceThreshold
            : DefaultTriageConfidenceThreshold;

    /// <summary>
    /// Task 021c-1 (design §3, owner Q2 2026-12-02): the most subject documents one run reviews. Each subject adds about 1.5 KB to the run
    /// state (<c>sprk_stagestatus</c>, 20 000 characters; the stored form is compacted so that three subjects also fit the older
    /// 10 000-character column). A run whose classifier-selected subjects exceed it goes to manual triage
    /// (<c>intake.triage.too_many_subjects</c>). App setting <c>IntakePipeline__MaxSubjectsPerRun</c>; read through
    /// <see cref="EffectiveMaxSubjectsPerRun"/>.
    /// </summary>
    public int MaxSubjectsPerRun { get; set; } = DefaultMaxSubjectsPerRun;

    /// <summary>3 (owner Q2).</summary>
    public const int DefaultMaxSubjectsPerRun = 3;

    /// <summary>The cap in force: <see cref="MaxSubjectsPerRun"/> when it is at least 1, else <see cref="DefaultMaxSubjectsPerRun"/>.</summary>
    public int EffectiveMaxSubjectsPerRun() => MaxSubjectsPerRun >= 1 ? MaxSubjectsPerRun : DefaultMaxSubjectsPerRun;

    /// <summary>The engine job's plumbing (task 014): its request queue, the staging container and the hard timeout.</summary>
    public IntakeEngineOptions Engine { get; set; } = new();

    /// <summary>The email door (task 040, FR-17, NFR-04). Section <c>IntakePipeline:Email</c>.</summary>
    public IntakeEmailDoorOptions Email { get; set; } = new();

    /// <summary>The status emails (task 020, FR-12): their kill switch and the links they carry. Section <c>IntakePipeline:StatusEmails</c>.</summary>
    public IntakeStatusEmailOptions StatusEmails { get; set; } = new();

    /// <summary>
    /// The doors that are OFF when <see cref="Doors"/> has no entry for them (task 021a review finding 3, main-session decision
    /// 2026-12-02): the Front Door writes the task 010 request columns, which exist only on stamps that have them, so it ships off and a
    /// stamp turns it on explicitly (<c>IntakePipeline__Doors__FrontDoor=true</c>). Task 022 (owner-approved note 022-console-door.md, decision 11): the Console door ships off the same way (<c>IntakePipeline__Doors__Console=true</c>), because it writes the same request columns. Task 040: the email door ships off the same way (<c>IntakePipeline__Doors__Email=true</c>), because it reads the two intake columns of the mailbox and turns mail from any sender into requests. Task 041: the "Submit as request" suggestion ships off the same way (<c>IntakePipeline__Doors__JobBSuggest=true</c>), because it reads an intake column of the mailbox and writes a proposal for people to act on. It is a switch for new suggestions only: it creates no request, and an open suggestion can still be dismissed while it is off. Task 044: the Copilot door ships off the same way (<c>IntakePipeline__Doors__Copilot=true</c>), because it writes the request columns. Every other door keeps "absent means enabled".
    /// </summary>
    public static readonly IReadOnlySet<string> DoorsOffUnlessEnabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "FrontDoor", "Console", "Email", "JobBSuggest", "Copilot" };

    /// <summary>
    /// The door's switch in <see cref="Doors"/>; with no entry, true, except for a door in <see cref="DoorsOffUnlessEnabled"/>.
    /// </summary>
    public bool IsDoorEnabled(string door) => IsEnabled(Doors, door, absent: !DoorsOffUnlessEnabled.Contains(door));

    /// <summary>True unless <see cref="Harnesses"/> sets <paramref name="harnessKey"/> to false.</summary>
    public bool IsHarnessEnabled(string harnessKey) => IsEnabled(Harnesses, harnessKey, absent: true);

    // Configuration binding can replace the dictionaries with ordinal (case-sensitive) ones, so match by hand.
    private static bool IsEnabled(Dictionary<string, bool> switches, string key, bool absent)
    {
        foreach (var (name, enabled) in switches)
        {
            if (string.Equals(name, key, StringComparison.OrdinalIgnoreCase))
            {
                return enabled;
            }
        }

        return absent;
    }
}

/// <summary>
/// The email door's settings (spaarke-intake-pipeline-r1 task 040, NFR-04), bound from <c>IntakePipeline:Email</c> and read through
/// <c>IOptionsMonitor</c> on every use. The door's switch is <see cref="IntakePipelineOptions.Doors"/> (<c>Email</c>).
/// </summary>
public sealed class IntakeEmailDoorOptions
{
    /// <summary>
    /// The most runs one sender's mail starts per UTC day, over every intake mailbox of the stamp. App setting
    /// <c>IntakePipeline__Email__PerSenderDailyCap</c>; read through <see cref="EffectivePerSenderDailyCap"/>.
    /// </summary>
    public int PerSenderDailyCap { get; set; } = DefaultPerSenderDailyCap;

    /// <summary>20 (spec Assumptions).</summary>
    public const int DefaultPerSenderDailyCap = 20;

    /// <summary>The cap in force: the setting when it is at least 1, else the default. The door's switch, not a zero, turns it off.</summary>
    public int EffectivePerSenderDailyCap() => PerSenderDailyCap >= 1 ? PerSenderDailyCap : DefaultPerSenderDailyCap;
}

/// <summary>
/// The requester status emails (spaarke-intake-pipeline-r1 task 020, FR-12), bound from <c>IntakePipeline:StatusEmails</c> and read
/// through <c>IOptionsMonitor</c> on every use.
/// </summary>
/// <remarks>
/// <para><b>Off until the owner enables it</b> (ADR-032): unlike the door and harness switches, an absent <see cref="Enabled"/> is
/// <b>false</b>, because a first status email must never reach a real requester before the owner has said so. Off, every stage change
/// still updates the request's stage; only the email is skipped.</para>
/// <para>§11: <i>Existing</i> - <see cref="IntakePipelineOptions.Doors"/> (default on, a door switch). <i>Extension</i> - it cannot say
/// "default off" for one capability without changing every door. <i>Cost of doing nothing</i> - an enabled-by-default email would send
/// to real addresses on the first deploy.</para>
/// </remarks>
public sealed class IntakeStatusEmailOptions
{
    /// <summary>True to send status emails. App setting <c>IntakePipeline__StatusEmails__Enabled</c>. Absent: false.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The link of a Front Door request, an absolute https URL with a <c>{requestId}</c> placeholder (replaced by the request's id).
    /// Absent or not an absolute https URL: the email carries no link.
    /// </summary>
    public string? FrontDoorRequestUrlTemplate { get; set; }

    /// <summary>The link of a request for every other channel (the Console), same shape as <see cref="FrontDoorRequestUrlTemplate"/>.</summary>
    public string? ConsoleRequestUrlTemplate { get; set; }
}

/// <summary>
/// How the BFF reaches the intake engine job (spaarke-intake-pipeline-r1 task 014, FR-01, FR-07, NFR-03, NFR-05), bound from
/// <c>IntakePipeline:Engine</c>. The completion queue is <c>ServiceBus:IntakeEngineCompletionQueueName</c>: the engine sends there
/// and the BFF consumes it, so it is a Service Bus setting, not an intake one.
/// </summary>
/// <remarks>
/// <para><b>Not configured is a state, not a DI failure.</b> An empty <see cref="StagingBlobEndpoint"/> means the stamp has no
/// engine (<c>deployIntakeEngine=false</c>): a dispatch holds the run with an admin-attention code and sends nothing.</para>
/// <para>§11: <i>Existing</i> - <c>FinanceFileStoreOptions</c> (a blob endpoint for one store) and <c>ServiceBusOptions</c> (queue
/// names). <i>Extension</i> - neither names the engine's staging container, its request queue or its timeout, and they belong with
/// the intake kill switches. <i>Cost of doing nothing</i> - the dispatcher would hard-code names that differ per stamp.</para>
/// </remarks>
public sealed class IntakeEngineOptions
{
    /// <summary>The queue the engine job consumes requests from (task 002). App setting <c>IntakePipeline__Engine__RequestQueueName</c>.</summary>
    public string RequestQueueName { get; set; } = "intake-engine-requests";

    /// <summary>
    /// The stamp's blob endpoint holding the staging container, e.g. <c>https://{account}.blob.core.windows.net</c>: a bare https
    /// endpoint, never a connection string, key or SAS (managed identity only, ADR-028). Empty: no engine on this stamp.
    /// </summary>
    public string StagingBlobEndpoint { get; set; } = string.Empty;

    /// <summary>The private staging container (task 002; a 7-day lifecycle rule deletes its blobs).</summary>
    public string StagingContainer { get; set; } = "intake-staging";

    /// <summary>
    /// The hard timeout in minutes: how long a dispatched step may wait for its completion before the run is held for an
    /// administrator ("engine timeout", NFR-05). Never below <see cref="MinimumTimeout"/> (two engine executions plus the first
    /// back-off: a shorter timeout holds runs the job is still working on). Not positive: <see cref="DefaultTimeoutMinutes"/>.
    /// </summary>
    public int TimeoutMinutes { get; set; } = DefaultTimeoutMinutes;

    /// <summary>
    /// 30: a normal pass takes about two minutes; this leaves room for one engine-job timeout (10 minutes), the first back-off
    /// (1 minute) and a second full run (the <see cref="MinimumTimeout"/> of 21 minutes) with nine minutes to spare.
    /// </summary>
    public const int DefaultTimeoutMinutes = 30;

    /// <summary>
    /// The engine job's hard stop per execution: <c>replicaTimeoutSeconds</c> (600) in <c>infrastructure/bicep/modules/intake-engine-job.bicep</c>
    /// (spec NFR-05, 10 minutes). Keep it equal to that value: a change there is a change here.
    /// </summary>
    public static readonly TimeSpan EngineReplicaTimeout = TimeSpan.FromSeconds(600);

    /// <summary>
    /// The floor of <see cref="TimeoutMinutes"/>: the longest a dispatch can legitimately take before its completion arrives, which is
    /// one execution that hangs to the replica timeout (<see cref="EngineReplicaTimeout"/>), the first Service Bus back-off
    /// (<c>JobContract.RetryDelay(1)</c>, 1 minute: the job's <c>replicaRetryLimit</c> is 0 and redelivery is the retry), and a
    /// second full execution, i.e. 2 x 10 + 1 = 21 minutes. Any shorter timeout holds a run whose engine is still working or about
    /// to be redelivered. (It is not the whole redelivery window: the engine job's redeliveries are its own, and an engine that
    /// fails every delivery ends in its dead-letter queue, which the timeout then reports.)
    /// </summary>
    public static TimeSpan MinimumTimeout => (2 * EngineReplicaTimeout) + Sprk.Bff.Api.Services.Jobs.JobContract.RetryDelay(1);

    /// <summary>The timeout in force: configured, bounded below by <see cref="MinimumTimeout"/>.</summary>
    public TimeSpan EffectiveTimeout()
    {
        var configured = TimeSpan.FromMinutes(TimeoutMinutes > 0 ? TimeoutMinutes : DefaultTimeoutMinutes);
        return configured < MinimumTimeout ? MinimumTimeout : configured;
    }

    /// <summary>True when a staging endpoint is set (an engine exists on this stamp).</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(StagingBlobEndpoint);
}
