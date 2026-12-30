using System.Text.Json.Serialization;

namespace Spaarke.Rules.Model;

/// <summary>
/// One rule version: the typed form of a schema v1 rule document (<c>content/docketing/schema/rule.schema.json</c>; design 6.1,
/// spec FR-01). The model mirrors the schema one to one: every object is a type, every property a property of the same JSON name,
/// every closed set an enum, every discriminated object a polymorphic hierarchy.
/// </summary>
/// <remarks>
/// <para>Load with <see cref="RuleJson.Parse(string)"/> (strict: an unknown property, an unknown closed-set value, a missing
/// required property or an explicit null fails) and hash with <c>Spaarke.Rules.Canonical.ContentHash</c>.</para>
/// <para>There are no defaults. An optional property that is absent means "not declared"; an optional flag
/// (<see cref="ClosedRight"/>, <see cref="RuleTaskMember.Terminal"/>, <see cref="RuleClosureGroup.Inferred"/>) is present as <c>true</c> or absent.</para>
/// <para>Only the shape and the closed vocabularies are checked while loading. The conditional rules (a Priority rule needs a
/// priority, one roll per formula, a Watch carries only a watch, a pattern on every code) are the validator's, task 105.</para>
/// </remarks>
public sealed record RuleDocument
{
    /// <summary>The schema major.minor this build reads.</summary>
    public const string SupportedSchemaVersion = "1.0";

    /// <summary>"1.0" in v1. Read it before anything else when a later version must be negotiated (notes/todo-rules-fit.md).</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>An open set: see <see cref="RuleDomainName"/>.</summary>
    public required RuleDomainName Domain { get; init; }

    /// <summary>The stable key of the rule across versions (for example US-PAT-OA-NONFINAL). Identity is by code, never by label.</summary>
    public required string RuleKey { get; init; }

    /// <summary>The integer version under the stable key. Published versions are immutable (design 7.1).</summary>
    public required int Version { get; init; }

    /// <summary>Display only. Never read by evaluation.</summary>
    public required string Title { get; init; }

    /// <summary>Display only. Never read by evaluation.</summary>
    public string? Description { get; init; }

    public required RuleType RuleType { get; init; }

    /// <summary>
    /// Optional life-cycle stage, for browsing and grouping (task 606b). Metadata only: never read by matching or evaluation. Absent means
    /// not declared (shown as "unset"); there is no default.
    /// </summary>
    public RuleStage? Stage { get; init; }

    public required ContentAssurance Assurance { get; init; }

    /// <summary>Legacy rule ids (tblRuleDefination) this document was assembled from. Required when the assurance is migrated-draft.</summary>
    public IReadOnlyList<int>? MigratedFrom { get; init; }

    /// <summary>Helios seed references as table:key. Required when the assurance is helios-draft.</summary>
    public IReadOnlyList<string>? HeliosFrom { get; init; }

    public RuleMigrationConfidence? MigrationConfidence { get; init; }

    /// <summary>Open gap ids that affect this document (for example G11, SV-07).</summary>
    public IReadOnlyList<string>? Gaps { get; init; }

    public required RuleEffective Effective { get; init; }

    public required RuleGoverningDate GoverningDate { get; init; }

    public required RuleScope Scope { get; init; }

    public required RuleMatch Match { get; init; }

    public required RuleHitPolicy HitPolicy { get; init; }

    /// <summary>The output slot the hit policy applies to: rules competing for the same output share one.</summary>
    public required string Slot { get; init; }

    /// <summary>Required for the Priority hit policy, forbidden otherwise (validator rule). Higher wins.</summary>
    public int? Priority { get; init; }

    /// <summary>
    /// The rule is for a closed right, one that has lapsed or was given up (task 405ah). A flag: present means true, absent means an
    /// ordinary rule. What such a rule may be and which Actions may trigger it are validator rules (RV08x).
    /// </summary>
    [JsonConverter(typeof(RuleConstTrueConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ClosedRight { get; init; }

    /// <summary>DeadlineFamily only: the task block. Each member is one Task of the block.</summary>
    public IReadOnlyList<RuleTaskMember>? Members { get; init; }

    /// <summary>DeadlineFamily only: how the members close. Each member names exactly one group.</summary>
    public IReadOnlyList<RuleClosureGroup>? ClosureGroups { get; init; }

    /// <summary>DeadlineFamily only: Actions that close every open member of the whole block (for example abandonment).</summary>
    public IReadOnlyList<RuleBlockClosingAction>? BlockClosingActions { get; init; }

    /// <summary>Watch only.</summary>
    public RuleWatch? Watch { get; init; }

    /// <summary>
    /// CycleSchedule only. The one cycle type of the engine: task 102's <see cref="ParametersCycleSchedule"/>, read and written by
    /// <c>RuleCycleConverter</c> through <see cref="ParametersCycleScheduleLoader"/>.
    /// </summary>
    public ParametersCycleSchedule? Cycle { get; init; }

    /// <summary>Typed intents, executed in declared order. Which types a rule type may use is a validator rule.</summary>
    public IReadOnlyList<RuleOutcome>? Outcomes { get; init; }

    /// <summary>Authority citations (design 7.2). May be empty only on migrated or Helios drafts.</summary>
    public required IReadOnlyList<RuleSourceCitation> Sources { get; init; }
}

/// <summary>
/// The system Action type codes of a right's closing that a rule may name as its trigger (task 405ah, rule E1.3): a closed list. A rule
/// triggered by one of them is marked <see cref="RuleDocument.ClosedRight"/>, and a marked rule is triggered by no other code.
/// </summary>
public static class ClosedRightTriggers
{
    /// <summary>The start of every closing code. No unmarked rule is triggered by a code that starts so, also one not in <see cref="All"/>.</summary>
    public const string CodePrefix = "SYS.RIGHT.";

    /// <summary>The right lapsed because a fee was not paid in time.</summary>
    public const string LapsedFee = CodePrefix + "LAPSED_FEE";

    /// <summary>The right lapsed because an answer to the office was not filed in time.</summary>
    public const string LapsedAnswer = CodePrefix + "LAPSED_ANSWER";

    /// <summary>The right was given up.</summary>
    public const string GivenUp = CodePrefix + "GIVEN_UP";

    /// <summary>The codes a marked rule may be triggered by.</summary>
    public static IReadOnlyList<string> All { get; } = [LapsedFee, LapsedAnswer, GivenUp];
}
