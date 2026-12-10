namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

// =====================================================================================================================
// specialist-legal-agents-contracts-r2 task 020 (spec FR-02, FR-03, FR-06, FR-07, FR-09, FR-15; ADR-013, ADR-039, ADR-043).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: IPlaybookRunAi / IAnalysisStartAi (the caller-bound start-then-status seams the MCP tools use), IAgentProfileToolAccess (the
//     profile seam, tool names only) and IAgreementAi (app-only and caller-less: it takes text and positions, never a document or a user).
//   Extension: none of them can start a review. The review needs, in one place and in one order, the caller's profile, the practice map,
//     the side check, the caller's Read on the document, the review identity, the staged source and the one engine dispatch: all
//     Services/Ai and Services/Intake types that nothing under Api/Mcp may name (ADR-013). This is one narrow seam over them, in the
//     place ADR-013 names, with two members (start and read). It adds no second dispatcher, resolver or run store.
//   Cost of doing nothing: the contract review tools cannot start a review or read its outcomes without naming AI-internal types (the
//     MCP ledger guard fails the build), and nothing would own the order that makes a refused profile, a wrong side or an unreadable document
//     stop before any dispatch or model call (FR-09, NFR-01).
// =====================================================================================================================

/// <summary>
/// The closed codes a general contract review start refuses or fails with (FR-09). The profile refusals are
/// <see cref="AgentProfileResolutionCodes"/> (<c>CALLER_UNRESOLVED</c>, <c>NO_PROFILE</c>, <c>PROFILE_INVALID</c>, <c>PROFILE_UNAVAILABLE</c>);
/// these are the review's own. Identifiers only: no code names a document, a position or a person.
/// </summary>
public static class ContractReviewCodes
{
    /// <summary>The caller's profile has no position for this practice written for the side asked: nothing is dispatched and no model is called (FR-02).</summary>
    public const string SideMismatch = "SIDE_MISMATCH";

    /// <summary>
    /// The caller's profile holds no position at all for this practice, on any side: there is nothing to review against, so nothing is
    /// dispatched and no model is called. Distinct from <see cref="SideMismatch"/> (positions exist, only for other sides).
    /// </summary>
    public const string NoPositionsForType = "NO_POSITIONS_FOR_TYPE";

    /// <summary>The practice is not one the practice map knows (<c>nda</c>, <c>msa</c>, <c>svc</c>, <c>lic</c>, <c>dpa</c>).</summary>
    public const string PracticeUnknown = "PRACTICE_UNKNOWN";

    /// <summary>An argument is not well formed (an empty document id, a side that is not one of the ten sides).</summary>
    public const string InvalidInput = "INVALID_INPUT";

    /// <summary>The caller cannot read the document, or it does not exist: one answer for both, so the code is no oracle for existence.</summary>
    public const string DocumentNotReadable = "DOCUMENT_NOT_READABLE";

    /// <summary>The document has no usable Word (.docx) file: the review reads the submitted draft's own file.</summary>
    public const string DocumentUnsupported = "DOCUMENT_UNSUPPORTED";

    /// <summary>The document's file could not be looked up right now (a store or storage fault): nothing was written, try again later. Retryable, unlike <see cref="DocumentUnsupported"/>.</summary>
    public const string DocumentLookupFailed = "DOCUMENT_LOOKUP_FAILED";

    /// <summary>The caller's access to the document could not be checked right now (no verified caller, or the check failed): fail closed.</summary>
    public const string AccessCheckFailed = "ACCESS_CHECK_FAILED";

    /// <summary>The run row could not be written, so no review was issued (<see cref="PlaybookRuns.ReviewIdentityCodes.RunRecordUnavailable"/>).</summary>
    public const string RunRecordUnavailable = "RUN_RECORD_UNAVAILABLE";

    /// <summary>The engine request could not be staged or sent; the run was ended failed.</summary>
    public const string DispatchFailed = "DISPATCH_FAILED";

    /// <summary>
    /// The contract agents' engine switch (<c>ContractAgents:EngineOperations:Enabled</c>, ADR-032) is off: nothing was written. The same value as
    /// <c>ContractEngineCodes.Disabled</c> (a test pins the two together).
    /// </summary>
    public const string Disabled = "contract.engine_disabled";
}

/// <summary>How a review start ended.</summary>
public enum ContractReviewStartOutcome
{
    /// <summary>The run is issued and its one <c>review-segment</c> dispatch is on its way; the review completes in the background.</summary>
    Started,

    /// <summary>The caller or the request is refused (<see cref="ContractReviewStartResult.Code"/>); nothing was dispatched and no model was called.</summary>
    Refused,

    /// <summary>The review could not start for a reason on the system's side (<see cref="ContractReviewStartResult.Code"/>): retry later.</summary>
    Unavailable,
}

/// <summary>The result of <see cref="IContractReviewAi.StartAsCallerAsync"/>.</summary>
public sealed record ContractReviewStartResult
{
    public required ContractReviewStartOutcome Outcome { get; init; }

    /// <summary>A <see cref="ContractReviewCodes"/> or <see cref="AgentProfileResolutionCodes"/> value when <see cref="Outcome"/> is not Started; null when it is.</summary>
    public string? Code { get; init; }

    /// <summary>The run's id, the one the status read takes.</summary>
    public Guid? RunId { get; init; }

    /// <summary>The server-issued review id (FR-06).</summary>
    public string? ReviewId { get; init; }

    /// <summary>The canonical route code, for example <c>SPK-C-7F2K</c> (FR-13).</summary>
    public string? RouteCode { get; init; }

    /// <summary>The route code as a reply shows it, for example <c>⟨SPK·C·7F2K⟩</c>.</summary>
    public string? RouteCodeDisplay { get; init; }

    /// <summary>The agreement type the review is for (a <c>sprk_agreementtype</c> key).</summary>
    public string? ContractType { get; init; }

    /// <summary>The side the review is for.</summary>
    public string? Side { get; init; }

    /// <summary>Where the caller follows the document in the Spaarke Console; null when this host builds no links.</summary>
    public string? ConsoleLink { get; init; }

    public static ContractReviewStartResult Refused(string code) => new() { Outcome = ContractReviewStartOutcome.Refused, Code = code };

    public static ContractReviewStartResult Unavailable(string code) => new() { Outcome = ContractReviewStartOutcome.Unavailable, Code = code };
}

/// <summary>Where a general contract review is.</summary>
public enum ContractReviewState
{
    /// <summary>Accepted, not yet running.</summary>
    Pending,

    /// <summary>Dispatched and not finished.</summary>
    Running,

    /// <summary>Finished: <see cref="ContractReviewView.Outcomes"/> has one outcome per position in force.</summary>
    Completed,

    /// <summary>Ended without a result (<see cref="ContractReviewView.FailureCode"/>), including a run that timed out.</summary>
    Failed,

    /// <summary>Cancelled before it finished.</summary>
    Cancelled,
}

/// <summary>One position's outcome: its topic and one of <see cref="AgreementPositionOutcomeCodes"/>. No position text.</summary>
public sealed record ContractReviewPositionOutcome(string TopicId, string Outcome);

/// <summary>Which function a contract review run is: the positions review of task 020, or the redline summary of task 021.</summary>
public enum ContractReviewFunction
{
    /// <summary>A general contract review: <see cref="ContractReviewView.Outcomes"/> carries the result.</summary>
    PositionsReview,

    /// <summary>A redline summary of a counterparty's markup: <see cref="ContractReviewView.Redline"/> carries the result.</summary>
    RedlineSummary,

    /// <summary>A key-term table (task 022 part B): <see cref="ContractReviewView.KeyTerms"/> carries the result.</summary>
    KeyTerms,
}

/// <summary>One column of a stored key-term table: its id, heading and type (<see cref="AgreementKeyTermTypes"/>).</summary>
public sealed record ContractKeyTermColumn(string ColumnId, string Label, string Type);

/// <summary>One cell of a stored key-term table: the agreement (document) it belongs to and the cell the facade returned for it.</summary>
public sealed record ContractKeyTermCell(Guid DocumentId, AgreementKeyTermCell Cell);

/// <summary>
/// The result of a Completed key-term run (specialist-legal-agents-contracts-r2 task 022 part B): the run's columns in order and, for each agreement, one cell per column
/// (agreement by agreement, each agreement's cells in column order). The cells' values, quotes and notes are model-written and bounded
/// (<see cref="AgreementKeyTermsLimits"/>); a quote the facade did not verify says so in <see cref="AgreementKeyTermCell.QuoteCheck"/> and is untrusted text.
/// </summary>
public sealed record ContractKeyTermsView
{
    public IReadOnlyList<ContractKeyTermColumn> Columns { get; init; } = [];

    public IReadOnlyList<ContractKeyTermCell> Cells { get; init; } = [];

    /// <summary>The Action that wrote the cells (<see cref="AgreementKeyTermsAction.Version"/>); null when it was not recorded.</summary>
    public string? ActionVersion { get; init; }
}

/// <summary>One summarised change of a redline summary: the change's id and clause, the position topic (null when none covers it), a rating code and one short line.</summary>
public sealed record ContractRedlineItem(string ChangeId, string? Clause, string? Topic, string Rating, string Summary);

/// <summary>A format-only change of a redline summary: its id and clause. It is reported apart, never summarised, and carries no text.</summary>
public sealed record ContractRedlineFormatOnlyChange(string ChangeId, string? Clause);

/// <summary>
/// The result of a Completed redline summary (specialist-legal-agents-contracts-r2 task 021, FR-18): one item per substantive change in document order, the count of
/// format-only changes and the first of them. Model-written lines are bounded (<see cref="AgreementRedlineLimits"/>); no clause text, position text or document text.
/// </summary>
public sealed record ContractRedlineView
{
    public IReadOnlyList<ContractRedlineItem> Items { get; init; } = [];

    /// <summary>How many format-only changes the markup carried (all of them, even past <see cref="FormatOnly"/>'s bound).</summary>
    public int FormatOnlyCount { get; init; }

    /// <summary>The first format-only changes, up to <see cref="AgreementRedlineLimits.MaxFormatOnlyListed"/>.</summary>
    public IReadOnlyList<ContractRedlineFormatOnlyChange> FormatOnly { get; init; } = [];

    /// <summary>
    /// The markup reader's warning codes (<see cref="AgreementRedlineWarnings"/>: the closed set, distinct, in its order); empty when it raised none. A warning says a part of the
    /// markup was not read as a change (hidden text, a revision outside the body, ...), so the summary may be less complete than it looks. Codes only, never a message.
    /// </summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>A general contract review or a redline summary as its starter reads it back (<see cref="IContractReviewAi.ReadAsCallerAsync"/>). Identifiers and codes only, plus a redline summary's bounded lines (ADR-015).</summary>
public sealed record ContractReviewView
{
    public required Guid RunId { get; init; }

    public required string ReviewId { get; init; }

    public required string RouteCode { get; init; }

    public required string RouteCodeDisplay { get; init; }

    public required string ContractType { get; init; }

    public required string Side { get; init; }

    public required ContractReviewState State { get; init; }

    /// <summary>The closed failure code of a Failed review (an existing run failure code: <c>timed_out</c>, <c>unavailable</c>, ...); null otherwise.</summary>
    public string? FailureCode { get; init; }

    /// <summary>One outcome per position in force, in the order of the profile; empty unless a positions review is Completed (always empty for a redline summary).</summary>
    public IReadOnlyList<ContractReviewPositionOutcome> Outcomes { get; init; } = [];

    /// <summary>Which function the run is. Defaults to the positions review, so a view built before task 021 reads unchanged.</summary>
    public ContractReviewFunction Function { get; init; } = ContractReviewFunction.PositionsReview;

    /// <summary>The redline summary of a Completed redline run; null for every other state and for a positions review.</summary>
    public ContractRedlineView? Redline { get; init; }

    /// <summary>The key-term table of a Completed key-term run; null for every other state and function.</summary>
    public ContractKeyTermsView? KeyTerms { get; init; }
}

/// <summary>
/// General contract review for the signed-in caller (spec FR-02): start one review of a document against the caller's own compiled positions, and
/// read it back. The profile comes from the caller's own token (FR-09), never from an argument, a header or an agent id.
/// </summary>
/// <remarks>
/// Read-only for the document: nothing is written to it, and no side effect needs the confirmation gate (the gate floor is wired into the first
/// task that has one). The review runs in the background: <see cref="StartAsCallerAsync"/> issues the run, dispatches the one engine operation
/// and returns; the completion builds the position plan inline and ends the run.
/// </remarks>
public interface IContractReviewAi
{
    /// <summary>
    /// Starts a review of <paramref name="documentId"/> for <paramref name="practice"/> (<c>nda</c>, <c>msa</c>, <c>svc</c>, <c>lic</c>, <c>dpa</c>) on
    /// <paramref name="side"/>, as the caller of <paramref name="http"/>. In this order, each step before any dispatch or model call: the engine
    /// switch; the caller; the practice map; the caller's compiled profile (<see cref="AgentProfileResolutionCodes"/>); the side the positions are
    /// written for (<see cref="ContractReviewCodes.SideMismatch"/>); the caller's Read on the document (<see cref="IRetrievalAccessTrim"/>). Then the
    /// run is issued and the engine operation dispatched. Never throws for a refusal or a data problem; only the caller's own cancellation propagates.
    /// </summary>
    Task<ContractReviewStartResult> StartAsCallerAsync(HttpContext http, string practice, string side, Guid documentId, CancellationToken cancellationToken);

    /// <summary>
    /// Task 021 (FR-18): starts a redline summary of <paramref name="documentId"/>, a counterparty's tracked-changes .docx, against the caller's own positions for
    /// <paramref name="practice"/> on <paramref name="side"/>. The SAME checks in the same order with the same closed codes as <see cref="StartAsCallerAsync"/>; the run it
    /// issues dispatches the engine's <c>markup</c> operation, and its completion sends the one follow-up job that summarises the changes. Read back with
    /// <see cref="ReadAsCallerAsync"/>. Never throws for a refusal or a data problem; only the caller's own cancellation propagates.
    /// </summary>
    Task<ContractReviewStartResult> StartRedlineAsCallerAsync(HttpContext http, string practice, string side, Guid documentId, CancellationToken cancellationToken);

    /// <summary>
    /// The review <paramref name="runId"/> as the caller of <paramref name="http"/> started it, or <see langword="null"/> when there is no such
    /// review or it is another caller's (one answer, no existence oracle). Only the starter reads it (the owner check is in the run store's query).
    /// </summary>
    Task<ContractReviewView?> ReadAsCallerAsync(HttpContext http, Guid runId, CancellationToken cancellationToken);
}
