using Sprk.Bff.Api.Api.Filters;

namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r2 task 030 (spec FR-05, FR-13, FR-14; owner decision D-030-run-model; ADR-052 amendment 2026-11-26).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: IPlaybookOrchestrationService (Services/Ai, which an MCP tool may not name: ADR-013 and the MCP ledger guard),
//     the REST run routes (PlaybookRunEndpoints, which run inside their own request and never detach), HandoffUrlBuilder
//     (Services/Ai/Handoff, likewise unreachable from Api/Mcp). No public contract starts or reads a playbook run.
//   Extension: no existing facade covers playbook runs; the REST routes stream inside the request, which a stateless MCP host cannot
//     keep open for a run of minutes. This contract is the one seam over the existing engine entry, task 007's authorization and
//     task 005's record, plus the run-link member the long-running tools share (task 020 verifier F2).
//   Cost of doing nothing: spaarke_run_playbook / spaarke_get_playbook_run cannot reach the engine at all (FR-05 fails), and
//     consoleLink has no builder (HOW-TO-ADD-AN-MCP-TOOL item 8).
// =====================================================================================================================

/// <summary>The bounds of a detached caller run (ADR-052 amendment 2026-11-26, condition 5).</summary>
public static class PlaybookRunLimits
{
    /// <summary>
    /// The longest a detached run may take: 50 minutes. The cap bounds the run; it does NOT keep the caller's token valid. The token the
    /// run carries may have only minutes left when the run starts. The run's delegated access rests on the OBO tokens obtained at the
    /// start (the pre-warm): MSAL's OBO cache, keyed by the caller's assertion, and the Graph Redis cache, whose TTL follows the Graph
    /// token's own expiry. A later exchange that misses those caches fails closed (<see cref="PlaybookRunReasonCodes.AuthExpired"/>),
    /// for example after <c>OrderedCredentialClientProvider</c> switches to another confidential client (its cache starts empty), or when
    /// a node reaches a Dataverse host other than the pre-warmed one (<c>EnvironmentUrl</c> differing from <c>ServiceUrl</c>).
    /// </summary>
    public static readonly TimeSpan MaxRunDuration = TimeSpan.FromMinutes(50);

    /// <summary>
    /// The most detached runs one caller (by Entra object id) may have running at once in this process; a start beyond it is refused
    /// (<see cref="PlaybookRunReasonCodes.RunLimit"/>). It bounds what one user, or one stolen token, can keep running for up to
    /// <see cref="MaxRunDuration"/>. Per instance: the run table is this process's, so the bound is per BFF instance, not per tenant.
    /// </summary>
    public const int MaxConcurrentRunsPerCaller = 3;

    /// <summary>How long the start waits for the engine to accept the run (its first event names the run id) before giving up.</summary>
    public static readonly TimeSpan AcceptBudget = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Slack added to <see cref="MaxRunDuration"/> to make <see cref="StaleRunningAfter"/> (a run lost to a restart or a scale-in never writes
    /// its final state).
    /// </summary>
    public static readonly TimeSpan InterruptedMargin = TimeSpan.FromMinutes(10);

    /// <summary>
    /// #3178: how long a stored run may say Running with no update (its row's modifiedon, its start, or its last node row) before a read
    /// reports it Failed, timed out (<see cref="PlaybookRunReasonCodes.TimedOut"/>). 60 minutes: the longest a detached run can legitimately
    /// run (<see cref="MaxRunDuration"/>, 50 minutes: the cap ends every run and writes its final state) plus <see cref="InterruptedMargin"/>.
    /// A read-time rule, so no background worker looks for such runs (ADR-052).
    /// </summary>
    public static readonly TimeSpan StaleRunningAfter = MaxRunDuration + InterruptedMargin;

    /// <summary>
    /// The most documents one Copilot run takes (<c>spaarke_run_playbook</c>'s cap, constraint 3), and the most of a run's documents the
    /// results read queries and lists (task 037 review F-D: a REST run has no cap, and an uncapped list would break the result's 64 KiB
    /// bound and the OData <c>$filter</c> URL length).
    /// </summary>
    public const int MaxDocuments = 20;
}

/// <summary>The stable reason codes a detached caller run reports (ADR-019: codes, never exception text).</summary>
public static class PlaybookRunReasonCodes
{
    /// <summary>The caller's delegated access could not be obtained at the start. Nothing ran.</summary>
    public const string AuthUnavailable = "playbook.run-auth-unavailable";

    /// <summary>The run's delegated access failed mid-run (an expired assertion, a consent or Conditional Access challenge).</summary>
    public const string AuthExpired = "playbook.run-auth-expired";

    /// <summary>The run reached <see cref="PlaybookRunLimits.MaxRunDuration"/>.</summary>
    public const string TimeLimit = "playbook.run-time-limit";

    /// <summary>The app shut down while the run was in flight.</summary>
    public const string HostStopping = "playbook.run-host-stopping";

    /// <summary>The engine did not accept the run within <see cref="PlaybookRunLimits.AcceptBudget"/>; it was stopped.</summary>
    public const string NotAccepted = "playbook.run-not-accepted";

    /// <summary>Playbook runs are not available on this host.</summary>
    public const string Unavailable = "playbook.run-unavailable";

    /// <summary>The caller already has <see cref="PlaybookRunLimits.MaxConcurrentRunsPerCaller"/> runs running. Nothing ran.</summary>
    public const string RunLimit = "playbook.run-limit";

    /// <summary>The run failed (the engine's own terminal code, <see cref="PlaybookStreamEvent.RunFailedErrorCode"/>).</summary>
    public const string Failed = PlaybookStreamEvent.RunFailedErrorCode;

    /// <summary>
    /// #3178: a stored run still Running with no update past <see cref="PlaybookRunLimits.StaleRunningAfter"/>: it was lost to a restart, a
    /// scale-in or a failed final write. Read time only; the row is not rewritten. Category transient.
    /// </summary>
    public const string TimedOut = "playbook.run-timed-out";

    /// <summary>
    /// Task 032c: a Binding run (<see cref="IPlaybookRunAi.StartBindingRunAsCallerAsync"/>) produced its output, but saving it onto its record
    /// failed (the work-product write was refused or faulted). The run is Completed with this code; its results read
    /// <see cref="PlaybookRunResultsState.Unsaved"/>.
    /// </summary>
    public const string SaveFailed = "playbook.run-save-failed";

    /// <summary>
    /// FR-04 (#3658): the run's starter cancelled it (<see cref="IPlaybookRunAi.CancelAsCallerAsync"/>, or the REST cancel route). It
    /// stopped between steps: the step in flight finished and its result was dropped. Phase <see cref="PlaybookRunPhase.Cancelled"/>, no
    /// failure category (a stop the starter asked for is not a failure).
    /// </summary>
    public const string Cancelled = "playbook.run-cancelled";
}

/// <summary>Where a playbook run is.</summary>
public enum PlaybookRunPhase
{
    /// <summary>Accepted and not finished (a durable record still Pending or Running reads as this).</summary>
    Running,

    /// <summary>Finished with a result.</summary>
    Completed,

    /// <summary>Finished without a result.</summary>
    Failed,

    /// <summary>Stopped before it finished (the app shut down, or the run was cancelled).</summary>
    Cancelled,
}

/// <summary>
/// A playbook run as its starter may see it: state and counts only, never node output or document content (ADR-015).
/// </summary>
/// <param name="RunId">The run id the engine assigned.</param>
/// <param name="PlaybookId">The JPS playbook that ran.</param>
/// <param name="Phase">Where the run is.</param>
/// <param name="Progress">Percent of nodes finished, 0 to 100, when known.</param>
/// <param name="CompletedNodes">Nodes that finished with an output.</param>
/// <param name="FailedNodes">Nodes that failed.</param>
/// <param name="SkippedNodes">Nodes that were skipped.</param>
/// <param name="ReasonCode">Why a run that did not complete ended, when known (a stable code, never exception text).</param>
/// <param name="StartedAt">When the run started.</param>
/// <param name="CompletedAt">When it finished.</param>
/// <param name="FromDurableRecord">True when this was read from the durable run record, not from this process's memory.</param>
/// <param name="FailureCategory">Why a failed run failed, one word of <see cref="PlaybookFailureCategories"/>; <c>null</c> unless the run failed (#3615).</param>
public sealed record PlaybookRunView(
    Guid RunId,
    Guid PlaybookId,
    PlaybookRunPhase Phase,
    int? Progress,
    int CompletedNodes,
    int FailedNodes,
    int SkippedNodes,
    string? ReasonCode,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    bool FromDurableRecord,
    string? FailureCategory = null);

/// <summary>How a start ended.</summary>
public enum PlaybookRunStartOutcome
{
    /// <summary>The engine accepted the run; <see cref="PlaybookRunStartResult.Run"/> says where it is.</summary>
    Started,

    /// <summary>Task 007's run authorization refused; <see cref="PlaybookRunStartResult.Authorization"/> carries the REST reasonCode. Nothing ran.</summary>
    Refused,

    /// <summary>The caller's delegated Graph or Dataverse access could not be obtained while the request was authenticated. Nothing ran.</summary>
    AuthUnavailable,

    /// <summary>The engine did not accept the run within <see cref="PlaybookRunLimits.AcceptBudget"/>; it was cancelled.</summary>
    NotAccepted,

    /// <summary>Playbook runs are not available on this host (the AI features are off, or the run ended before the engine accepted it).</summary>
    Unavailable,

    /// <summary>The caller already has <see cref="PlaybookRunLimits.MaxConcurrentRunsPerCaller"/> runs running in this process. Nothing ran.</summary>
    RunLimit,

    /// <summary>
    /// Task 037a (D-037-engine): the analysis that holds the run's results could not be created for the caller on the run's first document;
    /// <see cref="PlaybookRunStartResult.Analysis"/> carries the create's outcome, status and <c>reasonCode</c>. Nothing ran.
    /// </summary>
    AnalysisRefused,

    /// <summary>
    /// Task 032c: <see cref="IPlaybookRunAi.StartBindingRunAsCallerAsync"/> found a run of the same Binding on the same record, started by
    /// the same caller, still running in this process (or a start of it in flight that then started); <see cref="PlaybookRunStartResult.Run"/>
    /// is that run, and nothing new was started. Per caller and per BFF instance, like the run cap.
    /// </summary>
    AlreadyRunning,
}

/// <summary>The answer to a start.</summary>
/// <param name="Outcome">How the start ended.</param>
/// <param name="Authorization">Task 007's decision (null when the start never reached it).</param>
/// <param name="Run">The run, when <see cref="PlaybookRunStartOutcome.Started"/>.</param>
/// <param name="Analysis">
/// Task 037a: the analysis created for the run's results (when <see cref="PlaybookRunStartOutcome.Started"/>), or the refused create (when
/// <see cref="PlaybookRunStartOutcome.AnalysisRefused"/>); <c>null</c> when the start never reached the create.
/// </param>
public sealed record PlaybookRunStartResult(
    PlaybookRunStartOutcome Outcome, PlaybookRunAuthorization? Authorization, PlaybookRunView? Run, AnalysisStartResult? Analysis = null);

/// <summary>The answer to a cancel (FR-04): whether a stop was recorded, and the run as its starter read it at the time.</summary>
/// <param name="Cancelled">
/// <c>true</c> when the run was running and the stop is recorded; the run ends <see cref="PlaybookRunPhase.Cancelled"/> at its next step
/// boundary. <c>false</c> when the run had already finished (completed, failed or cancelled): nothing changed.
/// </param>
/// <param name="Run">The run as <see cref="IPlaybookRunAi.ReadAsCallerAsync"/> answered it before the cancel.</param>
public sealed record PlaybookRunCancelResult(bool Cancelled, PlaybookRunView Run);

/// <summary>Whether a run's results can be shown (task 037b; 037-decisions §5).</summary>
public enum PlaybookRunResultsState
{
    /// <summary>The run is still running: no content is read or returned yet.</summary>
    Pending,

    /// <summary>The run has finished and its analysis's working document holds text: <see cref="PlaybookRunResults.WorkingDocument"/>.</summary>
    Available,

    /// <summary>
    /// The run has finished and there is nothing to show: it has no linked analysis (a run started before task 037a, or a run started
    /// outside the Copilot start), or its analysis's working document is empty (a playbook that wrote to a record and not to the analysis,
    /// or a run that failed before its output was saved).
    /// </summary>
    None,

    /// <summary>
    /// Task 037 review F-A: the run COMPLETED, but its analysis has no working document and was never finalized: the save of its output
    /// failed (for example a Dataverse write that was throttled or refused). The output is lost; the caller can open the analysis or run
    /// the playbook again.
    /// </summary>
    Unsaved,
}

/// <summary>One of a run's source documents the caller can read (its own row read as the caller), with its "open in Spaarke" link.</summary>
/// <param name="DocumentId">The <c>sprk_document</c> id.</param>
/// <param name="Name">The document's name as the caller reads it (<c>sprk_documentname</c>); empty when it has none.</param>
/// <param name="ConsoleLink">Where the caller may open the document in the Spaarke Console (<see cref="IPlaybookRunAi.RunConsoleLink"/>).</param>
public sealed record PlaybookRunSourceDocument(Guid DocumentId, string Name, string? ConsoleLink);

/// <summary>
/// A finished (or still running) run's results as its starter may read them (task 037b). Every value that is not an identifier was read
/// AS THE CALLER (<c>IDataverseUserClient</c>, OBO): the analysis's working document, the playbook's name and the documents' names.
/// </summary>
/// <param name="Run">The run, as <see cref="IPlaybookRunAi.ReadAsCallerAsync"/> answers it.</param>
/// <param name="State">Whether there is anything to show.</param>
/// <param name="AnalysisId">The analysis the run saved its results to (the run record's regarding), when it has one.</param>
/// <param name="PlaybookName">The JPS playbook's name, when the caller can read it.</param>
/// <param name="WorkingDocument">
/// The analysis's <c>sprk_workingdocument</c>, unbounded and unformatted: only when <see cref="State"/> is
/// <see cref="PlaybookRunResultsState.Available"/>. The host bounds it (NFR-02) and never logs it (ADR-015).
/// </param>
/// <param name="Documents">The run's source documents the caller can read, in the run's order (the analysis's own document first).</param>
/// <param name="ConsoleLink">
/// Where the caller opens the results in Spaarke: the analysis in the Console (<c>HandoffUrlBuilder.BuildAnalysisWorkspaceUrl</c>) when the
/// run has one, else <see cref="IPlaybookRunAi.RunConsoleLink"/> for its first readable document; <c>null</c> when this host builds no links.
/// </param>
/// <param name="MoreDocuments">
/// Task 037 review F-D: how many of the run's documents were neither read nor listed, past the first
/// <see cref="PlaybookRunLimits.MaxDocuments"/> (a REST run has no cap); 0 otherwise.
/// </param>
public sealed record PlaybookRunResults(
    PlaybookRunView Run,
    PlaybookRunResultsState State,
    Guid? AnalysisId,
    string? PlaybookName,
    string? WorkingDocument,
    IReadOnlyList<PlaybookRunSourceDocument> Documents,
    string? ConsoleLink,
    int MoreDocuments = 0);

/// <summary>
/// The one seam through which a host other than the REST run routes starts and reads a JPS playbook run (spaarkeai-mcp-bff-api-r2
/// task 030): today the MCP tools <c>spaarke_run_playbook</c> and <c>spaarke_get_playbook_run</c>. Its cancel
/// (<see cref="CancelAsCallerAsync"/>, task 013) also backs the REST route <c>POST /api/ai/playbooks/runs/{runId}/cancel</c>.
/// </summary>
/// <remarks>
/// <para><b>Start.</b> Authorizes with task 007's <see cref="PlaybookAuthorizationFilter.AuthorizePlaybookRunAsync"/> inside the caller's
/// request, then runs the playbook through the engine's own person-run entry as a detached caller run (ADR-052 amendment 2026-11-26): the
/// run continues after the request has answered, acting as the caller, capped at <see cref="PlaybookRunLimits.MaxRunDuration"/>. It returns
/// once the engine has accepted the run, never waiting for it to finish. Task 037a (D-037-engine): after the authorization and the pre-warm,
/// and before the run starts, it creates the caller's analysis on the run's first document (<see cref="IAnalysisStartAi"/>, the route's
/// create); the run saves its output there and its record is regarding it. A refused create starts nothing
/// (<see cref="PlaybookRunStartOutcome.AnalysisRefused"/>). A start that creates the analysis but does not end
/// <see cref="PlaybookRunStartOutcome.Started"/> deletes that analysis as the caller, in the same request (D-037-cleanup, task 037d).</para>
/// <para><b>Read.</b> A run this process is running, else the engine's own status read (in memory, then task 005's durable record), for
/// the caller who started it only. Another caller's run and an unknown id both read as <c>null</c>.</para>
/// </remarks>
public interface IPlaybookRunAi
{
    /// <summary>Authorizes and starts a run for the caller of <paramref name="http"/> (see the interface remarks).</summary>
    /// <param name="http">The caller's own request context (its principal and bearer token are what the run acts with).</param>
    /// <param name="playbookId">The JPS playbook.</param>
    /// <param name="documentIds">The documents; this exact instance is authorized and handed to the run.</param>
    /// <param name="arguments">
    /// Task 061 (FR-24a, #3659): the run's arguments (<c>null</c> or <see cref="RunArguments.None"/> for none). Their
    /// <see cref="RunArguments.StringMap"/> instance is what task 007's policy decides on and what the engine substitutes; they are checked
    /// against the playbook's declared arguments (its Start node's <c>arguments</c>) after the playbook-use check and before any record is
    /// read, so a mismatch is <see cref="PlaybookRunStartOutcome.Refused"/> with <see cref="PlaybookRunAuthorizationOutcome.ArgumentsInvalid"/>
    /// and nothing (no analysis, no run, no run record) is created. Values are never logged (ADR-015).
    /// </param>
    /// <param name="userContext">
    /// What the caller asked the run to focus on, already trimmed and capped by the caller of this method (task 038); <c>null</c> when
    /// there is none. Handed to the engine as <c>PlaybookRunRequest.UserContext</c>, which reaches the AI prompt as a fenced "User focus"
    /// block (<c>PromptContextHelper.BuildUserFocusBlock</c>, #3268): it may narrow emphasis, and the model is instructed not to change the action's
    /// instructions, the output format or the grounding rules. It is user query text: it travels in the detached run's request
    /// object in memory only, and this contract never logs or stores it (ADR-015, ADR-052).
    /// </param>
    /// <param name="cancellationToken">The caller's token (the start, not the run).</param>
    Task<PlaybookRunStartResult> StartAsCallerAsync(
        HttpContext http,
        Guid playbookId,
        Guid[] documentIds,
        RunArguments? arguments,
        string? userContext,
        CancellationToken cancellationToken);

    /// <summary>
    /// Task 032c (ADR-052 amendment row 1b): authorizes and starts a detached caller run of a Binding's composite capability (a coded
    /// workflow, the ADR-039 2026-11-25 shape) on ONE record, for the caller of <paramref name="http"/>. Today: the matter-summary Binding,
    /// started by <c>spaarke_get_matter_summary</c>.
    /// </summary>
    /// <remarks>
    /// <para><b>Authorized first, inside the request.</b> The Binding (<paramref name="bindingConsumerType"/> +
    /// <paramref name="bindingConsumerCode"/>) must resolve, enabled, to a coded Action with a registered workflow and the work-product
    /// disposition (its output is saved onto the record); otherwise <see cref="PlaybookRunStartOutcome.Refused"/> with
    /// <see cref="PlaybookRunAuthorization.PlaybookUnavailable"/>. The caller must hold Read AND Write on the record, as Dataverse reports
    /// it for the caller (<c>CallerRecordAccessProbe.GetCallerRightsAsync</c>); otherwise Refused with
    /// <see cref="PlaybookRunAuthorization.RecordAccessDenied"/>. A caller whose Dataverse user cannot be resolved is Refused with
    /// <see cref="PlaybookRunAuthorization.RunUserUnresolved"/>. The same pre-warm, per-caller cap, 50-minute cap, run table and logging as
    /// <see cref="StartAsCallerAsync"/>; AI off is <see cref="PlaybookRunStartOutcome.Unavailable"/>.</para>
    /// <para><b>The run.</b> It runs the Binding's coded Action through the coded-workflow registry with the record as the server-set host
    /// record, then routes the output through the output router into an in-memory run session whose host is the record, so the
    /// work-product persister saves the envelope onto the record AS THE CALLER. It is recorded on the run record as a coded run (the Binding
    /// and its Action) regarding the record.</para>
    /// <para><b>In-flight dedupe.</b> A second start for the same caller, Binding and record while a run of it is running in this process,
    /// or while a start of it is still in flight, answers <see cref="PlaybookRunStartOutcome.AlreadyRunning"/> with that run: two
    /// concurrent starts give one run. The key is per caller (Entra object id) and per BFF instance, like the run cap: another caller gets
    /// its own run, and a start on another instance is not seen.</para>
    /// </remarks>
    /// <param name="http">The caller's own request context (its principal and bearer token are what the run acts with).</param>
    /// <param name="bindingConsumerType">The Binding's consumer type (<c>sprk_consumertype</c>).</param>
    /// <param name="bindingConsumerCode">The Binding's consumer code (<c>sprk_consumercode</c>).</param>
    /// <param name="hostEntity">The record's table logical name (for example <c>sprk_matter</c>).</param>
    /// <param name="recordId">The record the run acts on and saves to.</param>
    /// <param name="arguments">
    /// Task 061 (FR-24a): the run's arguments (<c>null</c> for none), checked against the Binding's Action <c>sprk_inputschema</c> after the
    /// Binding resolves and before the record's rights are asked; a mismatch is <see cref="PlaybookRunStartOutcome.Refused"/> with
    /// <see cref="PlaybookRunAuthorizationOutcome.ArgumentsInvalid"/>. The coded workflow receives them as its <c>ArgumentsJson</c>.
    /// </param>
    /// <param name="cancellationToken">The caller's token (the start, not the run).</param>
    Task<PlaybookRunStartResult> StartBindingRunAsCallerAsync(
        HttpContext http,
        string bindingConsumerType,
        string bindingConsumerCode,
        string hostEntity,
        Guid recordId,
        RunArguments? arguments,
        CancellationToken cancellationToken);

    /// <summary>
    /// The run <paramref name="runId"/> as the caller may read it, or <c>null</c> when it is unknown or the caller may not read it. Task 032c: a
    /// coded Binding run no longer in this process's table is read from its durable run record. FR-15 (spaarke-ai-platform-consolidation-r1
    /// task 031): the run-row read rule of <c>PlaybookRunRecordStore</c> for a STATUS read — the starter (unchanged), the person the run acts on
    /// behalf of (<c>sprk_onbehalfofuser</c>, task 062), an administrator, and,
    /// for a run no person started, a caller who can open the document or record it worked on. The view is state, counts, timings, reason
    /// code and failure category only. The results (<see cref="ReadResultsAsCallerAsync"/>) stay the starter's, the on-behalf-of person's and
    /// administrators'.
    /// </summary>
    Task<PlaybookRunView?> ReadAsCallerAsync(HttpContext http, Guid runId, CancellationToken cancellationToken);

    /// <summary>
    /// spaarke-ai-platform-consolidation-r1 task 013 (FR-04, #3658): cancels the caller's run <paramref name="runId"/>, from any BFF instance.
    /// <c>null</c> (the one uniform not-found) when the run is unknown or another caller's: the starter only (this process's run table, else
    /// the durable run record), even for a caller FR-15 lets read the run (the on-behalf-of person, an administrator, a document reader).
    /// </summary>
    /// <remarks>
    /// <para><b>Shared, not per instance.</b> A running run gets a stop recorded in the shared cache (ADR-009, keyed by the caller's tenant
    /// and the run id, expiring after <see cref="PlaybookRunLimits.StaleRunningAfter"/>). The instance running it reads that between steps,
    /// wherever the cancel came from: the engine before each batch of nodes and before it reports a run completed; a Binding run after its
    /// coded workflow and before it saves. The step in flight finishes and its result is dropped; no further step starts; the run ends
    /// <see cref="PlaybookRunPhase.Cancelled"/> with <see cref="PlaybookRunReasonCodes.Cancelled"/>, its run record says Cancelled, and
    /// it no longer counts towards the caller's <see cref="PlaybookRunLimits.MaxConcurrentRunsPerCaller"/>.</para>
    /// <para><b>Already finished.</b> A completed, failed or cancelled run answers <see cref="PlaybookRunCancelResult.Cancelled"/> =
    /// <c>false</c> and nothing is written. A fault (the run's read or the cache write) throws: the host answers "could not cancel".</para>
    /// <para><b>Known limit.</b> A run that finishes in the moment after the read answers Running ends as it ended; the recorded stop then
    /// expires unread.</para>
    /// </remarks>
    Task<PlaybookRunCancelResult?> CancelAsCallerAsync(HttpContext http, Guid runId, CancellationToken cancellationToken);

    /// <summary>
    /// Task 037b (D-037-results): the results of the run <paramref name="runId"/>, read as the caller; <c>null</c> (the one uniform
    /// not-found) when the run is unknown or the caller is neither its starter, the person it acts on behalf of (<c>sprk_onbehalfofuser</c>,
    /// task 062) nor an administrator (FR-15, task 031: a document or record
    /// reader of a run no person started gets its status from <see cref="ReadAsCallerAsync"/>, never its results), when the run's analysis fails the
    /// analysis-read rule (its document or other anchor is unreadable, or the external narrowing hides it), when the caller's own read of
    /// the analysis row is refused, or, for a run with no analysis, when the caller cannot read the run's first document.
    /// </summary>
    /// <remarks>
    /// <para>The analysis id comes only from the run record's regarding columns (<c>sprk_regardingentitytype = sprk_analysis</c>), which the
    /// server wrote at the Copilot start (task 037a); no caller argument names it. A fault that is not a refusal throws: the host answers
    /// "could not read", never the not-found.</para>
    /// <para>Task 032c, a Binding run (<see cref="StartBindingRunAsCallerAsync"/>): its subject is its record (the run table, else the run
    /// record's Binding and regarding columns). The record's work-product value is read AS THE CALLER
    /// (<see cref="IInsightsAi.ReadRecordTopicAsCallerAsync"/>, the Binding's topic); a record the caller cannot read is the uniform
    /// not-found. The results are <see cref="PlaybookRunResultsState.Available"/> when the value's <c>generatedAt</c> is at or after the
    /// run's start, and <see cref="PlaybookRunResultsState.Unsaved"/> when the run completed and the value is older (its save failed).
    /// <see cref="PlaybookRunResults.WorkingDocument"/> is then the value's TL;DR and summary as Markdown.</para>
    /// </remarks>
    Task<PlaybookRunResults?> ReadResultsAsCallerAsync(HttpContext http, Guid runId, CancellationToken cancellationToken);

    /// <summary>
    /// The run-link member (task 020 verifier F2): where the caller may open the run's subject in the Spaarke Console, built by
    /// <c>HandoffUrlBuilder</c>; <c>null</c> when this host builds no links. An "open in Spaarke" link, not a hand-off.
    /// </summary>
    string? RunConsoleLink(HttpContext http, Guid? documentId);
}
