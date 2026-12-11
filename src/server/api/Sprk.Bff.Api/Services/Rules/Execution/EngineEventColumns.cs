using Microsoft.Xrm.Sdk;

namespace Sprk.Bff.Api.Services.Rules.Execution;

/// <summary>
/// The engine's columns on <c>sprk_event</c> (spaarke-rules-engine-r1 task 300 schema, task 305 invariants; FR-14): the one place the BFF
/// names them. <see cref="WriterOnly"/> is registered as <c>RecordTableRule.WriterOnlyColumns</c> of <c>sprk_event</c>, so every generic
/// writer (the Update Record node, a playbook's output mapping, the action seam, the chat tools, the field-mapping push, the browser child
/// routes, the record-creation service) refuses a payload naming one; only <see cref="EngineEventWriter"/> writes them.
/// </summary>
/// <remarks>
/// <para><b>Decided here (task 300's open item).</b> <c>sprk_completionoutcome</c>, <c>sprk_intakechannel</c> and <c>sprk_confidenceband</c>
/// are writer-only too: a completion outcome is written by the engine's close (403) and closure routes (409), and the two intake columns by
/// the intake gate (500), all through <see cref="EngineEventWriter"/>. No person route writes them, so no route is lost.</para>
/// <para><b>Engine origin.</b> <c>sprk_source</c> = <see cref="EngineSourceValue"/> is set only by the engine route. The column itself is
/// fixed after create on every BFF update path (<c>RecordTableRule.FixedAfterCreateColumns</c>) and mapping-protected; a reader of
/// "is this an engine Task" asks <see cref="IsEngineStamped"/>, which also needs the writer-only stamps, so an origin of 5 alone
/// grants nothing.</para>
/// </remarks>
internal static class EngineEventColumns
{
    /// <summary>The table.</summary>
    internal const string Table = "sprk_event";

    /// <summary>The event's origin choice (0 User, 1 System, 2 Workflow, 3 External, 4 Migration (onboarding), 5 Engine).</summary>
    internal const string Source = "sprk_source";

    /// <summary><c>sprk_source</c> Engine (task 300; never 4, which is onboarding's Migration).</summary>
    internal const int EngineSourceValue = 5;

    /// <summary>The statutory bar (Date Only). Path A (ontology D-27 / D-63, spec ADR Tensions row 3): the engine writes it only through
    /// <c>EngineEventWriter</c>; the user due-date route never names it. A generic person writer can still set it as a manual value (owner question Q-305-2).</summary>
    internal const string FinalDueDate = "sprk_finalduedate";

    /// <summary>The base date (Date Only): a system Action's own date at create (task 403), and an allow-listed <c>UpdateField</c> column of the engine route (task 404; anchor-date recalculation, task 413).</summary>
    internal const string BaseDate = "sprk_basedate";

    // ── Provenance stamps ──
    internal const string RuleKey = "sprk_rulekey";
    internal const string RuleVersion = "sprk_ruleversion";
    internal const string ReleaseId = "sprk_releaseid";
    internal const string ContentHash = "sprk_contenthash";
    internal const string EngineVersion = "sprk_engineversion";
    internal const string CalendarVersion = "sprk_calendarversion";
    internal const string SourceAction = "sprk_sourceaction";
    internal const string RunId = "sprk_runid";
    internal const string FieldProvenance = "sprk_fieldprovenance";

    // ── Block ──
    internal const string BlockId = "sprk_blockid";
    internal const string MemberKey = "sprk_memberkey";
    internal const string ClosureGroup = "sprk_closuregroup";
    internal const string FamilyStatus = "sprk_familystatus";

    // ── Outcome, claim and intake ──
    internal const string CompletionOutcome = "sprk_completionoutcome";
    internal const string IntentKey = "sprk_intentkey";
    internal const string IntakeChannel = "sprk_intakechannel";
    internal const string ConfidenceBand = "sprk_confidenceband";
    internal const string CandidateId = "sprk_candidateid";
    internal const string SourceDocument = "sprk_sourcedocument";
    internal const string ConfirmationState = "sprk_confirmationstate";

    /// <summary>
    /// The docket candidate as JSON (task 500b-1; Memo, 100,000 = <c>CandidatePayload.MaxLength</c>; not field-secured): ids and grounding
    /// spans only. Writer-only like the other intake columns (task 305): only the intake gate's store writes it.
    /// </summary>
    internal const string CandidatePayload = "sprk_candidatepayload";

    /// <summary>Text lengths of the stamp columns (task 300 script): a longer value would be refused by Dataverse after the read.</summary>
    internal const int RuleKeyMaxLength = 200;
    internal const int VersionMaxLength = 50;
    internal const int ReleaseIdMaxLength = 100;
    internal const int ContentHashMaxLength = 100;

    /// <summary>
    /// Every column only the engine route writes (task 300's list plus the three decided above, plus task 500b-1's candidate payload).
    /// Lower case, as <c>SecureRootInheritance.NormalizeColumn</c> compares them.
    /// </summary>
    internal static readonly IReadOnlyList<string> WriterOnly =
    [
        RuleKey, RuleVersion, ReleaseId, ContentHash, EngineVersion, CalendarVersion, SourceAction, RunId, FieldProvenance,
        BlockId, MemberKey, ClosureGroup, FamilyStatus,
        IntentKey, CandidateId, SourceDocument, ConfirmationState,
        CompletionOutcome, IntakeChannel, ConfidenceBand, CandidatePayload,
    ];

    /// <summary>The stamps every engine write must carry (FR-14: "an engine write without rule key, rule version, release and content hash fails").</summary>
    internal static readonly IReadOnlyList<string> RequiredStamps = [RuleKey, RuleVersion, ReleaseId, ContentHash];

    /// <summary>
    /// The identity stamps: set by the engine at create and never changed afterwards, not even by the engine (the intent key holds the
    /// executor's atomic claim as an alternate key; the rule key, block id and member key say which rule and family member the row is).
    /// </summary>
    internal static readonly IReadOnlyList<string> IdentityStamps = [RuleKey, IntentKey, BlockId, MemberKey];

    /// <summary>
    /// Whether a stored row is an engine Task: origin Engine AND every required stamp present. Only the engine route writes the stamps,
    /// so an origin of 5 set some other way is not enough. A row read without the columns answers <see langword="false"/> (fail closed).
    /// </summary>
    internal static bool IsEngineStamped(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.GetAttributeValue<OptionSetValue>(Source)?.Value == EngineSourceValue
               && RequiredStamps.All(column => row.GetAttributeValue<string>(column) is { Length: > 0 } value && !string.IsNullOrWhiteSpace(value));
    }
}
