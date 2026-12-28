using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;

namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

// Request / result DTOs and the typed failure of IAgreementAi (spaarke-intake-pipeline-r1 task 004, FR-02).
// SDAP-domain types only: nothing here names an OpenAI, Microsoft.Extensions.AI or other AI-internal type
// (ADR-013 facade boundary).

/// <summary>
/// The agreement sub-domain keys a caller may test a classification against. The set itself is the live
/// <c>sprk_agreementtype</c> registry; this holds only the keys that code branches on.
/// </summary>
public static class AgreementSubDomains
{
    /// <summary>The registry key of the NDA row (<c>infra/dataverse/sprk_agreementtype-rows.json</c>).</summary>
    public const string Nda = "nda";
}

/// <summary>Input of <see cref="IAgreementAi.ClassifyAsync"/>.</summary>
public sealed record AgreementClassifyRequest
{
    /// <summary>The whole text of the document to classify.</summary>
    public required string DocumentText { get; init; }

    /// <summary>The tenant the run is billed and logged to; carried on the run context, never in the operand.</summary>
    public string? TenantId { get; init; }

    /// <summary>An identifier for log correlation (the request, run or document id). Never content.</summary>
    public Guid? SubjectId { get; init; }
}

/// <summary>One plausible agreement sub-domain and the model's calibrated confidence (0 to 1) in it.</summary>
public sealed record AgreementCandidate(string SubDomainKey, double Confidence);

/// <summary>
/// One active row of the live <c>sprk_agreementtype</c> registry, as <see cref="IAgreementAi.GetAgreementTypesAsync"/> returns it
/// (spaarke-intake-pipeline-r1 task 021c-4): the key the classifier emits, its display label, its per-type confirm threshold and the
/// prompt data the classifier is given for it. Reference data only; no document content.
/// </summary>
/// <param name="Key"><c>sprk_key</c>: the sub-domain key a classification names (for example <c>nda</c>).</param>
/// <param name="Label"><c>sprk_name</c>: the display label, or null on a bare row.</param>
/// <param name="ConfidenceThreshold"><c>sprk_confidencethreshold</c>: the per-type override of the caller's global threshold, or null.</param>
/// <param name="ClassificationCue"><c>sprk_classificationcue</c>: the recognition guidance the classifier prompt carries for the type, or null.</param>
/// <param name="IsFallback"><c>sprk_isfallback</c>: the one fallback type.</param>
public sealed record AgreementTypeInfo(string Key, string? Label, double? ConfidenceThreshold, string? ClassificationCue, bool IsFallback);

/// <summary>
/// The classifier's verdict: whether the document is an agreement at all, which registered sub-domain(s) it is,
/// and whether it is a composite of several. A non-agreement has no candidates.
/// </summary>
public sealed record AgreementClassifyResult
{
    public required bool IsAgreement { get; init; }

    /// <summary>Candidates by descending confidence. Every key is a key of the live <c>sprk_agreementtype</c> registry.</summary>
    public required IReadOnlyList<AgreementCandidate> Candidates { get; init; }

    public required bool Composite { get; init; }

    /// <summary>The model's one-paragraph explanation. For display to a reviewer; never logged.</summary>
    public string? Reasoning { get; init; }

    /// <summary>The most confident candidate, or null when there is none.</summary>
    public AgreementCandidate? Top => Candidates.Count == 0 ? null : Candidates.MaxBy(c => c.Confidence);

    /// <summary>
    /// True when the document is an agreement whose most confident candidate is <paramref name="subDomainKey"/>
    /// at or above <paramref name="minConfidence"/>. The caller owns the threshold (FR-10 triage), so a
    /// document that is not an NDA, or is one only weakly, is simply false here.
    /// </summary>
    public bool IsSubDomain(string subDomainKey, double minConfidence)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subDomainKey);
        var top = Top;
        return IsAgreement
            && top is not null
            && string.Equals(top.SubDomainKey, subDomainKey, StringComparison.OrdinalIgnoreCase)
            && top.Confidence >= minConfidence;
    }
}

/// <summary>Input of <see cref="IAgreementAi.BuildEditPlanAsync"/>.</summary>
public sealed record AgreementEditPlanRequest
{
    /// <summary>
    /// The deterministic segmentation of the draft: the accelerator's <c>segment_clauses.py</c> JSON (<c>sections</c> with
    /// <c>index</c>, <c>number</c>, <c>heading</c>, <c>para_key</c> and <c>text</c>, plus <c>has_tracked_changes</c>,
    /// <c>has_comments</c> and <c>has_hidden_text</c>), as the intake engine job's <c>segment</c> operation produces it. Never free
    /// extracted text: the model may anchor an edit only on a <c>para_key</c> in this list.
    /// </summary>
    public required string SegmentationJson { get; init; }

    public string? TenantId { get; init; }

    /// <summary>An identifier for log correlation (the request, run or document id). Never content.</summary>
    public Guid? SubjectId { get; init; }

    /// <summary>The submitted file's name, recorded on the plan's <c>agreement</c> block when given.</summary>
    public string? FileName { get; init; }

    /// <summary>The tracked-change and comment author. Default <see cref="DefaultAuthor"/>.</summary>
    public string? Author { get; init; }

    /// <summary>The author's initials. Default <see cref="DefaultInitials"/>.</summary>
    public string? Initials { get; init; }

    /// <summary>
    /// The plan's date, stamped on every tracked change. Default: now (UTC). A caller that resumes a run passes
    /// the original instant so a re-planned run produces the same stamp.
    /// </summary>
    public DateTimeOffset? ReviewedAt { get; init; }

    public const string DefaultAuthor = "Spaarke Reviewer";

    public const string DefaultInitials = "SR";
}

/// <summary>
/// An edit plan: valid against the accelerator's <c>edit-plan.schema.json</c>, every topic id from the pinned NDA standard, and every
/// edit anchored on a <c>para_key</c> of the supplied segmentation with quotes that occur exactly once. Ready to hand to the redline
/// engines unchanged. Edits the anchor pre-check refused are NOT in <see cref="PlanJson"/>: they are listed in
/// <see cref="RefusedEdits"/> so the caller can ask for one rewrite. The engine remains the final authority on fit.
/// </summary>
public sealed record AgreementEditPlan
{
    /// <summary>The plan, as compact JSON.</summary>
    public required string PlanJson { get; init; }

    /// <summary>The standard the plan was written against, for example "Spaarke NDA – Mutual" (NFR-09).</summary>
    public required string StandardName { get; init; }

    /// <summary>The pinned version of that standard, for example "1.3" (NFR-09).</summary>
    public required string StandardVersion { get; init; }

    /// <summary>The distinct topic ids the plan edits, in order of first appearance.</summary>
    public required IReadOnlyList<string> TopicIds { get; init; }

    /// <summary>How many edits the plan holds (refused edits are not counted). Zero is valid for an NDA that already meets the standard.</summary>
    public required int EditCount { get; init; }

    /// <summary>
    /// Edits refused one by one (by the exact-match anchor pre-check, or as malformed), in the model's order. Never repaired, never sent
    /// to the engine; one refused edit never costs the others.
    /// </summary>
    public required IReadOnlyList<AgreementRefusedEdit> RefusedEdits { get; init; }

    /// <summary>
    /// Findings the model could not place on an editable section (no <c>para_key</c>): reported for an attorney, never anchored
    /// anywhere. Their comment is model output for display; it is never logged.
    /// </summary>
    public required IReadOnlyList<AgreementUnplaceableFinding> UnplaceableFindings { get; init; }
}

/// <summary>
/// An edit the BFF refused: its 0-based index in the model's <c>edits</c> array, why (<see cref="AgreementRefusalCodes"/>), and its
/// pinned topic id (empty when the edit named no topic of the pinned standard: model text is never carried here).
/// </summary>
/// <remarks>
/// <see cref="Content"/> is the refused edit itself, kept so the caller can hand it back to
/// <see cref="IAgreementAi.ReplanRefusedEditsAsync"/> for ONE rewrite (spaarke-intake-pipeline-r1 task 015b). It is document text:
/// it is never part of equality, never serialized (<see cref="JsonIgnoreAttribute"/>) and prints as a placeholder, so logging the record,
/// formatting it into a message or comparing it in a test failure cannot reveal it (ADR-015). The caller that needs it reads
/// <see cref="Content"/> explicitly and writes it only to the staged plan blob.
/// </remarks>
public sealed record AgreementRefusedEdit(int Index, string Code, string TopicId)
{
    /// <summary>The refused edit, or null when none could be kept (a topic outside the pinned standard, or an engine refusal the caller did not supply it for).</summary>
    [JsonIgnore]
    public AgreementEditContent? Content { get; init; }

    /// <summary>Index, code and topic only: the content never takes part in equality (see the remarks).</summary>
    public bool Equals(AgreementRefusedEdit? other) =>
        other is not null && Index == other.Index && string.Equals(Code, other.Code, StringComparison.Ordinal)
        && string.Equals(TopicId, other.TopicId, StringComparison.Ordinal);

    public override int GetHashCode() => HashCode.Combine(Index, Code, TopicId);
}

/// <summary>
/// A refused edit's text, in the Action's edit shape (<c>topic</c>, <c>para</c>, <c>find</c>, <c>old</c>, <c>replace</c>, <c>after</c>,
/// <c>insert</c>, <c>comment</c>, <c>summaryRow</c>). Document text: <see cref="ToString"/> withholds it, and it is never logged or put in
/// an exception message (ADR-015). It may be written to the staged plan blob and nowhere a log or the run state would pick it up.
/// </summary>
public sealed class AgreementEditContent
{
    private static readonly string[] Members = ["topic", "para", "find", "old", "replace", "after", "insert", "comment"];

    /// <summary>The edit's <c>para</c> key as the model wrote it (empty when it wrote none). Needed to anchor a by-hand comment.</summary>
    public string Para { get; }

    /// <summary>The edit as a JSON object in the Action's edit shape.</summary>
    public string EditJson { get; }

    public AgreementEditContent(string para, string editJson)
    {
        Para = para ?? throw new ArgumentNullException(nameof(para));
        EditJson = editJson ?? throw new ArgumentNullException(nameof(editJson));
    }

    /// <summary>
    /// Converts one edit of a plan (the engine's shape: <c>summary</c> with <c>n</c> and <c>bookmark</c>) into the Action's edit shape, for an
    /// edit the redline engine refused. Members the plan edit does not have become null.
    /// </summary>
    /// <exception cref="ArgumentException">The element is not a plan edit object with string <c>para</c> and <c>topic</c> members.</exception>
    public static AgreementEditContent FromPlanEdit(JsonElement planEdit)
    {
        if (planEdit.ValueKind != JsonValueKind.Object
            || !planEdit.TryGetProperty("para", out var para) || para.ValueKind != JsonValueKind.String
            || !planEdit.TryGetProperty("topic", out var topic) || topic.ValueKind != JsonValueKind.String)
        {
            throw new ArgumentException("The element is not a plan edit with para and topic members.", nameof(planEdit));
        }

        var model = new JsonObject();
        foreach (var name in Members)
        {
            model[name] = planEdit.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }

        JsonNode? row = null;
        if (planEdit.TryGetProperty("summary", out var summary) && summary.ValueKind == JsonValueKind.Object)
        {
            var summaryRow = new JsonObject();
            foreach (var name in new[] { "section", "issue", "revision", "priority" })
            {
                summaryRow[name] = summary.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            }

            row = summaryRow;
        }

        model["summaryRow"] = row;
        return new AgreementEditContent(para.GetString()!, model.ToJsonString(ContentJson));
    }

    private static readonly JsonSerializerOptions ContentJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Withheld on purpose (see the class remarks).</summary>
    public override string ToString() => "[refused edit content withheld]";
}

/// <summary>
/// Input of <see cref="IAgreementAi.BuildPositionPlanAsync"/> (specialist-legal-agents-contracts-r2 task 010, FR-02, FR-03): a review of an
/// agreement for one side against the signed-in caller's compiled positions, instead of the pinned NDA standard. The members a positions review
/// cannot run without are <c>required</c>, so the compiler enforces them; the facade refuses at run time only what a type cannot say (no positions,
/// or a position held for another side: <see cref="AgreementAiException.InputIncomplete"/>).
/// </summary>
public sealed record AgreementPositionPlanRequest
{
    /// <summary>The deterministic segmentation of the draft, exactly as <see cref="AgreementEditPlanRequest.SegmentationJson"/>.</summary>
    public required string SegmentationJson { get; init; }

    /// <summary>The <c>sprk_agreementtype</c> key of the agreement (for example <c>msa</c>). Shown to the model and on the plan's provenance line.</summary>
    public required string ContractType { get; init; }

    /// <summary>
    /// The side the review is for: one of the ten position sides (<c>mutual</c>, <c>disclosing</c>, <c>receiving</c>, <c>customer</c>,
    /// <c>supplier</c>, <c>provider</c>, <c>licensor</c>, <c>licensee</c>, <c>controller</c>, <c>processor</c>). Every position must be held for it.
    /// </summary>
    public required string PartySide { get; init; }

    /// <summary>
    /// The caller's compiled positions in force for <see cref="PartySide"/>, one per topic, in compile order (task 003). The plan may edit only
    /// these topics, and <see cref="AgreementPositionPlan.PositionOutcomes"/> has exactly one outcome per position (FR-07).
    /// </summary>
    public required IReadOnlyList<AgentPosition> Positions { get; init; }

    /// <summary>The compiled profile's model tier. Passed on the run every time, never defaulted from the Action row (FR-03).</summary>
    public required AiModelTier ModelTier { get; init; }

    /// <summary>The compiled profile's version hash (<c>sha256:</c> + 64 hex). Stamped on the plan's review basis and provenance line (FR-15).</summary>
    public required string ProfileVersion { get; init; }

    public string? TenantId { get; init; }

    /// <summary>An identifier for log correlation (the request, run or document id). Never content.</summary>
    public Guid? SubjectId { get; init; }

    /// <summary>The submitted file's name, recorded on the plan's <c>agreement</c> block when given.</summary>
    public string? FileName { get; init; }

    /// <summary>The tracked-change and comment author. Default <see cref="AgreementEditPlanRequest.DefaultAuthor"/>.</summary>
    public string? Author { get; init; }

    /// <summary>The author's initials. Default <see cref="AgreementEditPlanRequest.DefaultInitials"/>.</summary>
    public string? Initials { get; init; }

    /// <summary>The plan's date, stamped on every tracked change. Default: now (UTC).</summary>
    public DateTimeOffset? ReviewedAt { get; init; }

    /// <summary>The <see cref="AgreementEditPlan.StandardName"/> of a positions plan (its version is the profile version).</summary>
    public const string StandardName = "Attorney profile";
}

/// <summary>
/// Result of <see cref="IAgreementAi.BuildPositionPlanAsync"/>: the edit plan (same contract as intake's, with <see cref="AgreementEditPlan.StandardName"/>
/// <see cref="AgreementPositionPlanRequest.StandardName"/> and <see cref="AgreementEditPlan.StandardVersion"/> the profile version) and one outcome per
/// position in force, in the order of the request's positions.
/// </summary>
public sealed record AgreementPositionPlan
{
    public required AgreementEditPlan Plan { get; init; }

    /// <summary>Exactly one outcome per position of the request, in its order (FR-07). Never partial: an incomplete set is refused.</summary>
    public required IReadOnlyList<AgreementPositionOutcome> PositionOutcomes { get; init; }

    /// <summary>
    /// The plan's refused edits that kept their content, for <see cref="IAgreementAi.ReplanRefusedPositionEditsAsync"/> only (task 020): the same
    /// edits as <see cref="AgreementEditPlan.RefusedEdits"/> (whose <see cref="AgreementRefusedEdit.Content"/> stays null, so the NDA rewrite cannot be
    /// fed one), on a type only the positions rewrite takes. Document text: not serialized, not in equality, printed as a placeholder (ADR-015).
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<AgreementPositionRefusedEdit> RefusedForReplan { get; init; } = [];
}

/// <summary>
/// A refused edit of a positions plan together with the edit itself, for ONE rewrite against the same positions
/// (<see cref="IAgreementAi.ReplanRefusedPositionEditsAsync"/>). Its own type, not <see cref="AgreementRefusedEdit"/>, so a positions refusal can never be
/// handed to <see cref="IAgreementAi.ReplanRefusedEditsAsync"/>, which rewrites against the pinned NDA standard and would replace the attorney's position
/// on an <c>nda.*</c> topic with the Spaarke baseline. For an edit the redline engine refused, build <paramref name="Content"/> with
/// <see cref="AgreementEditContent.FromPlanEdit"/>.
/// </summary>
public sealed record AgreementPositionRefusedEdit(int Index, string Code, string TopicId, [property: JsonIgnore] AgreementEditContent Content);

/// <summary>
/// Input of <see cref="IAgreementAi.ReplanRefusedPositionEditsAsync"/> (specialist-legal-agents-contracts-r2 task 020, decisions row 40): ONE rewrite of the
/// edits of a positions plan that were refused, against the SAME positions the plan was built for, on the profile's model tier (FR-03).
/// </summary>
public sealed record AgreementPositionReplanRequest
{
    /// <summary>The segmentation the positions plan was built from.</summary>
    public required string SegmentationJson { get; init; }

    /// <summary>The plan without the refused edits (<see cref="AgreementEditPlan.PlanJson"/> with every engine-refused edit removed), replayed through the anchor pre-check.</summary>
    public required string KeptPlanJson { get; init; }

    /// <summary>The same contract type, side, positions, model tier and profile version the plan was built with (the rewrite may touch no other topic).</summary>
    public required string ContractType { get; init; }

    public required string PartySide { get; init; }

    public required IReadOnlyList<AgentPosition> Positions { get; init; }

    public required AiModelTier ModelTier { get; init; }

    public required string ProfileVersion { get; init; }

    /// <summary>The edits to rewrite, from <see cref="AgreementPositionPlan.RefusedForReplan"/> (or built from an engine refusal). <see cref="AgreementPositionRefusedEdit.Index"/> must be unique.</summary>
    public required IReadOnlyList<AgreementPositionRefusedEdit> RefusedEdits { get; init; }

    public string? TenantId { get; init; }

    /// <summary>An identifier for log correlation (the request, run or document id). Never content.</summary>
    public Guid? SubjectId { get; init; }
}

/// <summary>The outcome of one position in force: its topic, the side it is held for, and one of <see cref="AgreementPositionOutcomeCodes"/>.</summary>
public sealed record AgreementPositionOutcome(string TopicId, [property: JsonPropertyName("onBehalfOf")] string Side, string Outcome);

/// <summary>
/// The closed set of per-position outcomes (FR-07). The three <c>deviates_*</c> codes are derived by the facade from the plan itself; the model only
/// says, for a position the plan does not touch, whether the draft meets it as written or meets it because the clause is absent.
/// </summary>
public static class AgreementPositionOutcomeCodes
{
    /// <summary>The draft meets the position as written.</summary>
    public const string Meets = "meets";

    /// <summary>The draft has no clause on the topic and the position needs none ("meets: clause absent").</summary>
    public const string MeetsClauseAbsent = "meets_clause_absent";

    /// <summary>The plan carries at least one kept edit on the topic.</summary>
    public const string DeviatesEdited = "deviates_edited";

    /// <summary>The model wrote edits on the topic, but every one was refused by the anchor pre-check (or as malformed).</summary>
    public const string DeviatesRefused = "deviates_refused";

    /// <summary>The topic's finding is on a section that cannot be edited (no <c>para_key</c>): reported, not anchored.</summary>
    public const string DeviatesUnplaceable = "deviates_unplaceable";
}

/// <summary>Input of <see cref="IAgreementAi.ReplanRefusedEditsAsync"/>.</summary>
public sealed record AgreementReplanRequest
{
    /// <summary>The same segmentation <see cref="AgreementEditPlanRequest.SegmentationJson"/> carried: the closed <c>para_key</c> list and the engine's anchor texts.</summary>
    public required string SegmentationJson { get; init; }

    /// <summary>
    /// The plan as it stands without the refused edits: <see cref="AgreementEditPlan.PlanJson"/> with every edit the engine refused removed (an
    /// edit the pre-check refused is not in it already). It is replayed through the anchor pre-check so a rewrite is checked against the clause
    /// as the kept edits leave it, and the accepted rewrites are appended to it.
    /// </summary>
    public required string KeptPlanJson { get; init; }

    /// <summary>
    /// The edits to rewrite, from <see cref="AgreementEditPlan.RefusedEdits"/> (and, for an engine refusal, built by the caller with
    /// <see cref="AgreementEditContent.FromPlanEdit"/>). <see cref="AgreementRefusedEdit.Index"/> must be unique. One without a
    /// <see cref="AgreementRefusedEdit.Content"/> or with no pinned topic is not sent to the model and comes back in
    /// <see cref="AgreementReplanResult.StillRefused"/> as it was.
    /// </summary>
    public required IReadOnlyList<AgreementRefusedEdit> RefusedEdits { get; init; }

    public string? TenantId { get; init; }

    /// <summary>An identifier for log correlation (the request, run or document id). Never content.</summary>
    public Guid? SubjectId { get; init; }
}

/// <summary>A refused edit that got an accepted rewrite: the refused edit's index and its topic. The rewrite itself is in <see cref="AgreementReplanResult.PlanJson"/>.</summary>
public sealed record AgreementEditReplacement(int RefusedIndex, string TopicId);

/// <summary>
/// Result of one <see cref="IAgreementAi.ReplanRefusedEditsAsync"/> call: the plan with the accepted rewrites appended to the kept edits, which
/// refused edits got one, and which did not. The facade never asks again.
/// </summary>
public sealed record AgreementReplanResult
{
    /// <summary>The kept plan plus the accepted rewrites (appended in refused-index order), schema-valid and ready for the engine; the kept plan unchanged when there is none.</summary>
    public required string PlanJson { get; init; }

    /// <summary>The number of edits in <see cref="PlanJson"/>.</summary>
    public required int EditCount { get; init; }

    /// <summary>The refused edits that got a rewrite which passed the exact-match pre-check, by refused index.</summary>
    public required IReadOnlyList<AgreementEditReplacement> Replacements { get; init; }

    /// <summary>
    /// The refused edits with no accepted rewrite: the model wrote none, or its rewrite failed the pre-check (then <see cref="AgreementRefusedEdit.Code"/>
    /// is the pre-check's code for the rewrite), or the edit was not sent. <see cref="AgreementRefusedEdit.Content"/> stays the ORIGINAL edit.
    /// </summary>
    public required IReadOnlyList<AgreementRefusedEdit> StillRefused { get; init; }
}

/// <summary>A finding on a section that cannot be edited (its <c>para_key</c> is null), with the model's comment for an attorney.</summary>
public sealed record AgreementUnplaceableFinding(string TopicId, int SectionIndex, string Comment);

/// <summary>
/// The closed set of reasons the BFF refuses one edit of a plan. The codes are the ones the intake harness switches on to ask for a
/// rewrite; none of them is ever followed by a fuzzy or approximate retry. Every code but <see cref="EditInvalid"/> is the redline
/// engine's own code for the same refusal (<c>ooxml_redline.py</c> <c>EDIT_REFUSAL_CODES</c>), produced by the same rule on the same text.
/// </summary>
public static class AgreementRefusalCodes
{
    /// <summary><c>para</c> is not one of the supplied <c>para_key</c> values.</summary>
    public const string ParaNotFound = "para_not_found";

    /// <summary><c>find</c> or <c>after</c> does not occur in the clause's visible text (a paraphrase, a misquote, or words an earlier edit of the plan changed).</summary>
    public const string NotFound = "not_found";

    /// <summary><c>find</c> or <c>after</c> occurs more than once in the clause's visible text.</summary>
    public const string NotUnique = "not_unique";

    /// <summary>The quote is visible but not once in the clause's own runs: it touches an earlier reviewer's revision, a hyperlink or a content control.</summary>
    public const string InExistingMarkup = "in_existing_markup";

    /// <summary>The quote starts or ends inside a word.</summary>
    public const string WordBoundary = "word_boundary";

    /// <summary><c>old</c> does not occur exactly once inside <c>find</c>.</summary>
    public const string OldNotInFind = "old_not_in_find";

    /// <summary>The changed span would cross a tracked change an earlier edit of the plan made.</summary>
    public const string CrossesMarkup = "crosses_markup";

    /// <summary><c>find "*"</c> on a clause with no text after its number and heading.</summary>
    public const string NothingAfterHeading = "nothing_after_heading";

    /// <summary>
    /// BFF only, never an engine code: the edit itself is malformed (for example both <c>find</c> and <c>after</c>, an insertion with no
    /// text, a comment-only edit with no comment, a blank quote, a summary row with an empty cell, or a topic outside the pinned standard).
    /// The engine would reject the whole plan for it, so it is refused here on its own and the rest of the plan is kept.
    /// </summary>
    public const string EditInvalid = "edit_invalid";
}

/// <summary>
/// Raised by <see cref="IAgreementAi"/> when a capability cannot return a trustworthy result. Carries a reason code,
/// the failing consumer type and a message with no document, clause or plan content (ADR-015). The AI kill switch
/// is a different failure: it surfaces as <see cref="Sprk.Bff.Api.Configuration.FeatureDisabledException"/>.
/// </summary>
public sealed class AgreementAiException : Exception
{
    /// <summary>No Binding row (or no Action behind it) could be resolved for the consumer type.</summary>
    public const string BindingMissing = "ai.agreement.binding_missing";

    /// <summary>The Action could not run to a result: resolving it, reading the type registry, or the model call failed.</summary>
    public const string CompletionFailed = "ai.agreement.completion_failed";

    /// <summary>The Action's JSON does not meet its own output contract, or classifies against a key outside the registry.</summary>
    public const string OutputInvalid = "ai.agreement.output_invalid";

    /// <summary>
    /// The edit plan as a whole is refused: an <c>unplaceable</c> finding names a topic the pinned standard does not have, or the
    /// assembled plan does not validate against <c>edit-plan.schema.json</c> (unreachable when every edit passed its own checks). A
    /// fault in ONE edit never raises this: that edit is refused (<see cref="AgreementEditPlan.RefusedEdits"/>) and the rest are kept.
    /// </summary>
    public const string PlanInvalid = "ai.agreement.plan_invalid";

    /// <summary>
    /// A positions review (<see cref="IAgreementAi.BuildPositionPlanAsync"/>) cannot run on the request as given: it carries no positions, or a
    /// position held for a side other than the review's. Raised before any Action is resolved or run; never defaulted (FR-03, NFR-01).
    /// </summary>
    public const string InputIncomplete = "ai.agreement.input_incomplete";

    public AgreementAiException(string reasonCode, string consumerType, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ReasonCode = reasonCode ?? throw new ArgumentNullException(nameof(reasonCode));
        ConsumerType = consumerType ?? throw new ArgumentNullException(nameof(consumerType));
    }

    /// <summary>One of <see cref="BindingMissing"/>, <see cref="CompletionFailed"/>, <see cref="OutputInvalid"/>, <see cref="PlanInvalid"/>, <see cref="InputIncomplete"/>.</summary>
    public string ReasonCode { get; }

    /// <summary>The <see cref="ConsumerTypes"/> key of the capability that failed.</summary>
    public string ConsumerType { get; }
}
