namespace Sprk.Bff.Api.Services.Rules.Interactive;

/// <summary>
/// Body of <c>POST /api/rules/actions/{actionId}/preview</c> (spaarke-rules-engine-r1 task 408, FR-16): the right the Action is about and, when
/// the user is working inside a family, the family. Ids and one date only (ADR-015).
/// </summary>
/// <param name="RightId">The right the Action is about (its facts are read as the caller).</param>
/// <param name="FamilyId">The family the Action names, when it names one (a right outside it is not found, never widened).</param>
/// <param name="AsOfDate">The as-of date, <c>yyyy-MM-dd</c>. Null: today (UTC). A commit sends the date its preview answered, so the same plan is evaluated.</param>
public sealed record InteractivePreviewRequest(Guid RightId, Guid? FamilyId = null, string? AsOfDate = null);

/// <summary>
/// Body of <c>POST /api/rules/actions/{actionId}/commit</c>: what the preview was asked, and the plan hash it answered. The commit evaluates
/// again, and only executes the plan that hashes to <paramref name="PlanHash"/>; any other plan is a stale preview (409).
/// </summary>
/// <param name="RightId">As in the preview.</param>
/// <param name="PlanHash">The <see cref="InteractivePreviewResponse.PlanHash"/> the user saw (<c>sha256:</c> and 64 hex digits).</param>
/// <param name="FamilyId">As in the preview.</param>
/// <param name="AsOfDate">The <see cref="InteractivePreviewResponse.AsOfDate"/> the preview answered.</param>
public sealed record InteractiveCommitRequest(Guid RightId, string? PlanHash, Guid? FamilyId = null, string? AsOfDate = null);

/// <summary>One intent of the previewed plan, with the explanation a person reads before confirming (design 6.7, task 112).</summary>
/// <param name="IntentId">The intent id (the executor's claim key).</param>
/// <param name="Kind">The intent kind name.</param>
/// <param name="Gate">The gate the rule declares (settings and the executor can only tighten it).</param>
/// <param name="RuleKey">The rule that produced it.</param>
/// <param name="RuleVersion">The rule version.</param>
/// <param name="TypeCode">The Task or Action type code, for a CreateTask intent.</param>
/// <param name="MemberKey">The family member key, when the intent has one.</param>
/// <param name="Explanation">What it will do and why: the intent, its gate and the derivation, with the assurance tier of its rule.</param>
/// <param name="DueDate">The date the planned Task (or renewal period) is due, <c>yyyy-MM-dd</c>; null when the intent has none (task 604: the read-only
/// MCP tools carry the plan's dates in canonical ISO form, so an answer's dates can be checked against them, task 605).</param>
/// <param name="FinalDueDate">The planned Task's final (last possible) due date, <c>yyyy-MM-dd</c>, when the rule gives one.</param>
/// <param name="Alternative">Task 405c: the side of a renewal period the client does not renew (<c>DoNotPayRecord</c> or <c>OpenTasks</c>); both sides are
/// shown, and one execution creates one at most. Null for every other intent.</param>
public sealed record InteractiveIntentView(
    string IntentId, string Kind, string Gate, string RuleKey, int RuleVersion, string? TypeCode, string? MemberKey, string Explanation,
    string? DueDate = null, string? FinalDueDate = null, string? Alternative = null);

/// <summary>
/// A reason the plan decided nothing, or less: kind, rule, member and the names of missing facts. A plan diagnostic never carries a message (it can
/// carry content). The ONE exception is the constant preview notice (<see cref="InteractiveCodes.CallerScopedFacts"/>): its <paramref name="Code"/>
/// and <paramref name="Message"/> are fixed text that names no record, so it carries no content.
/// </summary>
public sealed record InteractiveDiagnosticView(
    string Kind, string? RuleKey, string? MemberKey, IReadOnlyList<string> MissingFacts, string? Code = null, string? Message = null)
{
    /// <summary>
    /// The notice every preview carries, first, whatever the caller can see (uac-r2 pre-master route pass): the facts were read as the caller, and
    /// the docket is set by the background run. It is a constant: one that appeared only when a link or a fact was hidden would itself say that
    /// hidden rights exist.
    /// </summary>
    public static InteractiveDiagnosticView CallerScopedFacts { get; } = new(
        InteractiveCodes.CallerScopedFactsKind, null, null, [], InteractiveCodes.CallerScopedFacts, InteractiveCodes.CallerScopedFactsMessage);
}

/// <summary>The previewed plan: its hash (the commit key), the as-of date it was evaluated for, and each intent explained. Nothing was written.</summary>
public sealed record InteractivePreviewResponse(
    string PlanHash,
    string AsOfDate,
    string? ReleaseId,
    string EngineVersion,
    IReadOnlyList<InteractiveIntentView> Intents,
    IReadOnlyList<InteractiveDiagnosticView> Diagnostics);

/// <summary>What the executor did with one intent of a committed plan (ids, names and codes only).</summary>
/// <param name="IntentId">The intent id.</param>
/// <param name="Kind">The intent kind name.</param>
/// <param name="Gate">The effective gate.</param>
/// <param name="State">Where the intent ended (<c>Applied</c>, <c>AlreadyApplied</c>, <c>AwaitingConfirmation</c>, <c>Drafted</c>, <c>ReviewItem</c>, <c>HeldNoHandler</c>, <c>Refused</c>, <c>NotChosen</c>: the other side of its renewal period applies).</param>
/// <param name="Code">The stable code of a held, refused or not chosen intent.</param>
/// <param name="EventId">The <c>sprk_event</c> row that holds the intent (the created Task, or the held item).</param>
public sealed record InteractiveCommittedIntent(string IntentId, string Kind, string Gate, string State, string? Code, Guid? EventId);

/// <summary>The committed plan: its hash and what became of each intent. Committing the same plan again answers the same rows and writes nothing new.</summary>
public sealed record InteractiveCommitResponse(string PlanHash, IReadOnlyList<InteractiveCommittedIntent> Intents);

/// <summary>Stable error codes of the interactive endpoints (ADR-019). Each is a code, never text built from rule, fact or document content (ADR-015).</summary>
public static class InteractiveCodes
{
    /// <summary>The request body is missing or malformed (400).</summary>
    public const string InvalidRequest = "rules.interactive.invalid_request";

    /// <summary>The Action has no type code or no base date, so nothing can be evaluated (422).</summary>
    public const string ActionIncomplete = "rules.interactive.action_incomplete";

    /// <summary>The preview the user saw is no longer the plan the engine would apply: preview again (409).</summary>
    public const string StalePreview = "rules.interactive.stale_preview";

    /// <summary>A rule of the plan has no assurance tier, so it cannot be explained, and an unexplained plan is never shown or applied (422).</summary>
    public const string ExplanationUnavailable = "rules.interactive.explanation_unavailable";

    /// <summary>The evaluator faulted (500).</summary>
    public const string EngineFault = "rules.interactive.engine_fault";

    /// <summary>No release is applied or it is not loadable yet (503).</summary>
    public const string ReleaseUnavailable = "rules.interactive.release_unavailable";

    /// <summary>The fact source answered in a contract version this build cannot read (503).</summary>
    public const string FactsContractVersion = "rules.interactive.facts_contract_version";

    /// <summary>The right's family cannot be read now: try again (503). Only for a caller who may read the right and its family; anyone else gets the uniform "not found".</summary>
    public const string FamilyUnreadable = "rules.interactive.family_unreadable";

    /// <summary>The engine's services cannot be built in this environment (the fact source is not configured) (503).</summary>
    public const string NotConfigured = "rules.interactive.not_configured";

    /// <summary>The executor did not finish: nothing is lost, commit again (503).</summary>
    public const string CommitIncomplete = "rules.interactive.commit_incomplete";

    /// <summary>
    /// The Action's interactive run record cannot take this commit (409): it already recorded another plan (or another as-of date), another
    /// commit is writing it, or the row is not this application's own. Nothing was executed (NFR-07: every row is traceable to its run's plan).
    /// </summary>
    public const string RunConflict = "rules.interactive.run_conflict";

    /// <summary>
    /// Commit is not available (503, review F1 option 2): the server cannot yet derive the right an Action is about, so it cannot confirm the right
    /// a commit names is the Action's own. Nothing is read, executed, recorded or written. Preview is unaffected.
    /// </summary>
    public const string CommitUnavailable = "rules.interactive.commit_unavailable";

    /// <summary>The run record cannot be written now (no owner resolved for the Action's run) (503). Nothing was executed.</summary>
    public const string RunUnavailable = "rules.interactive.run_unavailable";

    /// <summary>The plan does not fit the run record, so it is not executed (422; the background path refuses it the same way).</summary>
    public const string PlanTooLarge = "rules.interactive.plan_too_large";

    /// <summary>
    /// The plan was evaluated over the development-only synthetic portfolio (<c>FactSource.Synthetic</c>), so a commit never applies it (422; uac-r2
    /// pre-master ruling 2026-12-13). Nothing is recorded, executed or written. Preview is unaffected.
    /// </summary>
    public const string SyntheticFacts = "rules.interactive.synthetic_facts";

    /// <summary>
    /// The plan has a renewal part, which only a background run applies (422; task 405n). The whole commit is refused, its other parts included: nothing
    /// is recorded, executed or written. Preview is unaffected.
    /// </summary>
    public const string RenewalNotCommitted = "rules.interactive.renewal_not_committed";

    /// <summary>
    /// The code of the constant notice on EVERY preview (never conditional: a notice shown only when something is hidden would reveal that hidden
    /// rights exist). Never on a background run's diagnostics.
    /// </summary>
    public const string CallerScopedFacts = "rules.preview.caller_scoped_facts";

    /// <summary>The kind of the constant preview notice.</summary>
    public const string CallerScopedFactsKind = "CallerScopedFacts";

    /// <summary>The constant text of the preview notice.</summary>
    public const string CallerScopedFactsMessage = "Computed from the rights you can see; the docket is set by the background run.";
}
