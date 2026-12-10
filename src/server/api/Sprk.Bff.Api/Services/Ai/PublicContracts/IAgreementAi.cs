namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

/// <summary>
/// Public facade for app-only agreement AI: classify a document and write an NDA edit plan, from a background job,
/// outside any chat session (spaarke-intake-pipeline-r1 task 004, FR-02). The intake orchestrator's NDA harness is the
/// consumer; nothing else in CRUD code may reach <c>IActionResolver</c> / <c>IActionRunner</c> for these Actions (ADR-013).
/// </summary>
/// <remarks>
/// <para>
/// Same shape as <see cref="IInvoiceAi"/>: each method resolves its Action through its <see cref="ConsumerTypes"/> key,
/// runs it with the request as the <c>## Input</c> operand and parses the structured output. The Console's
/// <c>agreement-review</c> Action is not involved and its closed output contract is untouched: the edit plan comes from
/// the separate <see cref="ConsumerTypes.AgreementEditPlan"/> Action.
/// </para>
/// <para>
/// Both methods fail closed with <see cref="AgreementAiException"/>; the AI kill switch surfaces as
/// <see cref="Sprk.Bff.Api.Configuration.FeatureDisabledException"/> (<see cref="NullAgreementAi"/>, ADR-032 P3). They are
/// separate calls on purpose: the orchestrator records the classification on the run and a resumed run never repeats it.
/// </para>
/// </remarks>
public interface IAgreementAi
{
    /// <summary>
    /// Runs <see cref="ConsumerTypes.AgreementClassify"/> over the document. The live <c>sprk_agreementtype</c> registry is
    /// injected into the prompt as the closed set of keys, and a candidate outside it is refused.
    /// </summary>
    /// <exception cref="AgreementAiException">Binding missing, completion failed, or the output does not meet its contract.</exception>
    Task<AgreementClassifyResult> ClassifyAsync(
        AgreementClassifyRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The active <c>sprk_agreementtype</c> registry rows: the same rows <see cref="ClassifyAsync"/> injects as its closed key set
    /// (spaarke-intake-pipeline-r1 task 021c-4). A caller reads a type's label and per-type threshold here, and can tell when the
    /// classifier's key set changed. No Action runs.
    /// </summary>
    /// <exception cref="AgreementAiException">The registry could not be read (<see cref="AgreementAiException.CompletionFailed"/>).</exception>
    Task<IReadOnlyList<AgreementTypeInfo>> GetAgreementTypesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs <see cref="ConsumerTypes.AgreementEditPlan"/> over the NDA and returns a complete edit plan. The model writes only
    /// topic-keyed edits; this method fills <c>author</c>, <c>date</c>, <c>review_basis</c>, <c>provenance</c>, the bookmarks and
    /// the summary numbering, then validates the whole plan against <c>edit-plan.schema.json</c> and the pinned standard's topic
    /// ids. The caller decides, from <see cref="ClassifyAsync"/>, whether the document is an NDA at all.
    /// </summary>
    /// <exception cref="AgreementAiException">
    /// Binding missing, completion failed, the output does not meet its contract, or the plan is refused
    /// (<see cref="AgreementAiException.PlanInvalid"/>). No partial plan is ever returned.
    /// </exception>
    Task<AgreementEditPlan> BuildEditPlanAsync(
        AgreementEditPlanRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs <see cref="ConsumerTypes.AgreementEditReplan"/> ONCE over the edits that were refused (by the BFF anchor pre-check in
    /// <see cref="BuildEditPlanAsync"/>, or by the redline engine) and returns at most one replacement per refused edit, on the same topic and
    /// in the same plan edit shape. The model sees the closed <c>para_key</c> list, the kept edits and the refused edit with its reason code;
    /// every replacement then goes through the SAME exact-match pre-check as a first-pass edit (against the clause as the kept edits leave it) and
    /// is appended to the kept plan only if it fits. A replacement that does not fit is reported as still refused with its code. The facade
    /// never asks twice and never repairs: the caller decides what a still-refused edit becomes (spaarke-intake-pipeline-r1 task 015b, FR-09f).
    /// With nothing to rewrite no Action runs.
    /// </summary>
    /// <exception cref="ArgumentException">The segmentation or the kept plan is malformed, or two refused edits share an index (a caller bug).</exception>
    /// <exception cref="AgreementAiException">
    /// Binding missing, completion failed, the output does not meet its contract, or the merged plan is refused
    /// (<see cref="AgreementAiException.PlanInvalid"/>). No partial result is ever returned.
    /// </exception>
    Task<AgreementReplanResult> ReplanRefusedEditsAsync(
        AgreementReplanRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs <see cref="ConsumerTypes.AgreementPositionPlan"/> over the agreement and returns a complete edit plan measured against the signed-in
    /// caller's compiled positions for one side, plus one outcome per position (specialist-legal-agents-contracts-r2 task 010, FR-02, FR-03, FR-07).
    /// The sibling of <see cref="BuildEditPlanAsync"/>: the same segmentation, anchoring, exact-match pre-check, plan completion and schema
    /// validation, but the topics come from <see cref="AgreementPositionPlanRequest.Positions"/> instead of the pinned NDA standard, the Action is
    /// its own row (<c>agreement-position-plan</c>), and the model tier is the profile's, passed on the run. <see cref="BuildEditPlanAsync"/> and its
    /// Action are untouched by this method. The plan's refused edits carry no content: <see cref="ReplanRefusedEditsAsync"/> rewrites against the
    /// pinned NDA standard and must never rewrite a positions refusal (a positions replan is its own method, task 020).
    /// </summary>
    /// <exception cref="ArgumentException">The segmentation is malformed, a required value is blank, the side, contract type, profile version, a topic id or a position's text is not well formed, or two positions share a topic (caller bugs).</exception>
    /// <exception cref="AgreementAiException">
    /// <see cref="AgreementAiException.InputIncomplete"/> before any Action runs (no positions, or a position held for another side); otherwise binding
    /// missing, completion failed, the output does not meet its contract (including an outcome list that does not cover every position exactly), or the
    /// plan is refused. No partial result is ever returned.
    /// </exception>
    Task<AgreementPositionPlan> BuildPositionPlanAsync(
        AgreementPositionPlanRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs <see cref="ConsumerTypes.AgreementEditReplan"/> ONCE over the edits of a POSITIONS plan that were refused, against the same positions the plan was
    /// built for (specialist-legal-agents-contracts-r2 task 020, decisions row 40). The positions sibling of <see cref="ReplanRefusedEditsAsync"/>: the same
    /// Action, kept-plan replay, exact-match pre-check, one replacement per refused edit and no second ask, but the topics, their wording and the model tier
    /// (the profile's, passed on the run, FR-03) come from the request instead of the pinned NDA standard. An edit that kept no content, or names a topic that
    /// is not one of the request's positions, is not sent and comes back in <see cref="AgreementReplanResult.StillRefused"/>, which here never carries content.
    /// With nothing to rewrite no Action runs.
    /// </summary>
    /// <exception cref="ArgumentException">The segmentation or the kept plan is malformed, two refused edits share an index, or a value is not well formed (caller bugs, as in <see cref="BuildPositionPlanAsync"/>).</exception>
    /// <exception cref="AgreementAiException">
    /// <see cref="AgreementAiException.InputIncomplete"/> before any Action runs; otherwise binding missing, completion failed, the output does not meet its contract, or the merged plan is refused.
    /// </exception>
    Task<AgreementReplanResult> ReplanRefusedPositionEditsAsync(
        AgreementPositionReplanRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs <see cref="ConsumerTypes.AgreementRedlineSummary"/> ONCE over the substantive changes of a counterparty's markup (tracked changes in a .docx, read
    /// deterministically by the contract engine) against the signed-in caller's compiled positions for one side, and returns one item per change
    /// (specialist-legal-agents-contracts-r2 task 021, FR-18, FR-03): the change's clause (copied from the request, never written by the model), the position topic
    /// it falls under (or none), a closed <see cref="AgreementRedlineRatings"/> rating and one short plain line. The model tier is the profile's, passed on the run.
    /// The answer is checked strictly before it is returned: every change answered exactly once, every topic one of the request's positions or null, every rating one
    /// of the closed set, a topic present exactly when the rating names a position, every summary one clean line within its bound. With no change no Action runs and the
    /// summary is empty. Format-only changes are the caller's to set apart; they never reach this method.
    /// </summary>
    /// <exception cref="ArgumentException">A required value is blank, the side, contract type, profile version, a topic id or a position's text is not well formed, two positions share a topic, a change is malformed or over its bounds, two changes share an id, or there are more changes than <see cref="AgreementRedlineLimits.MaxSubstantiveChanges"/> (caller bugs).</exception>
    /// <exception cref="AgreementAiException">
    /// <see cref="AgreementAiException.InputIncomplete"/> before any Action runs (no positions, or a position held for another side); otherwise binding missing, completion
    /// failed, or the output does not meet its contract (<see cref="AgreementAiException.OutputInvalid"/>). No partial summary is ever returned.
    /// </exception>
    Task<AgreementRedlineSummary> SummarizeRedlineAsync(
        AgreementRedlineSummaryRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs <see cref="ConsumerTypes.AgreementKeyTerms"/> ONCE over one agreement's text and the caller's columns, and returns one cell per column in the request's order
    /// (specialist-legal-agents-contracts-r2 task 022, FR-19, FR-03): a state (<see cref="AgreementKeyTermStates"/>), the normalised value, the quote and clause that support it, a
    /// rating for a column that has a topic, and the result of the facade's own quote check. The model tier is the caller's, passed on the run. Before any Action is resolved the
    /// request is refused when a column names a personal-data category (<see cref="AgreementKeyTermCategories"/>: the caller's statement, never inferred from the label) or when
    /// anything is malformed or over a bound (<see cref="AgreementKeyTermsLimits"/>); nothing is cut to fit. The answer is checked strictly (every column once, closed states and
    /// ratings, a rating on topic columns only, a value exactly when the state asks for one, every member bounded), then each quote is checked against the agreement text: a
    /// <c>found</c> or <c>unclear</c> cell whose quote is not in the text becomes <c>needs-review</c> with its value cleared, never dropped. KNOWN LIMIT: the clause is written
    /// by the model and kept only when its label occurs in the text, because there is no segmentation to give a closed clause list.
    /// </summary>
    /// <exception cref="ArgumentException">A column is in a personal-data category (the message names its id), a column or the request is malformed, a column id, label or topic is repeated, or the text, a column or the column count is over its bound (caller bugs and policy refusals; nothing ran).</exception>
    /// <exception cref="AgreementAiException">
    /// Binding missing, completion failed, or the output does not meet its contract (<see cref="AgreementAiException.OutputInvalid"/>). No partial result is ever returned.
    /// </exception>
    Task<AgreementKeyTermsResult> ExtractKeyTermsAsync(
        AgreementKeyTermsRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs <see cref="ConsumerTypes.AgreementObligations"/> ONCE over one agreement's text and returns the obligations and deadlines it states as PROPOSALS
    /// (specialist-legal-agents-contracts-r2 task 023 part A, FR-20, FR-03): a closed <see cref="AgreementObligationKinds"/> kind, a subject, who owes it, a calendar due date
    /// only when the agreement states one (a relative rule goes in the due rule, never computed), the quote and clause that support it, a reason and a closed confidence.
    /// The model tier is the caller's, passed on the run. The request is refused before any Action is resolved when the text is empty, malformed or over its bound, or the
    /// party hint is blank, not one plain line or over its bound (<see cref="AgreementObligationsLimits"/>); nothing is cut to fit. The answer is checked strictly (closed
    /// members, kinds and confidences, every member bounded, a real calendar date, a date or a rule on every time-bound kind, at most
    /// <see cref="AgreementObligationsLimits.MaxProposalsPerRunFor"/> proposals), then each quote is checked against the agreement text: a proposal whose quote is not in the
    /// text is DROPPED and only counted (<see cref="AgreementObligationsResult.DroppedCount"/>). The facade stores nothing and creates nothing: a proposal becomes an event only
    /// through the caller's own confirmed path. The facade does not segment: a text with more obligations than one call takes is split by the caller, one call per segment.
    /// </summary>
    /// <exception cref="ArgumentException">The text is empty, not well formed or over its bound, the party hint is malformed or over its bound, or the tier is undefined (caller bugs; nothing ran).</exception>
    /// <exception cref="AgreementAiException">
    /// Binding missing, completion failed, or the output does not meet its contract (<see cref="AgreementAiException.OutputInvalid"/>). No partial result is ever returned.
    /// </exception>
    Task<AgreementObligationsResult> ExtractObligationsAsync(
        AgreementObligationsRequest request,
        CancellationToken cancellationToken = default);
}
