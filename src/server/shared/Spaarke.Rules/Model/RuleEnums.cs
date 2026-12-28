using System.Text.Json.Serialization;

namespace Spaarke.Rules.Model;

// Every closed set of schema v1 (content/docketing/schema/rule.schema.json), one enum per set.
//
// The JSON spelling of each member is the schema's spelling, read through RuleEnumConverter: an exact, ordinal, case-sensitive
// match, no integers, no aliases. One meaning has one spelling (FR-01, canonical hash). A member without
// [JsonStringEnumMemberName] is spelled exactly as its C# name.
//
// The enums the rule model shares with the catalog, signal-map and parameter models are NOT here: they are the Content* enums of
// task 102 (ContentAssurance, ContentIpType, ContentGate, ContentTaskClass, ContentCloseMode, ContentCompletionOutcome,
// ContentCitationPart; spelled with [ContentSchemaName]), and the CycleSchedule enums are task 102's ParametersCycle* enums.
// RuleEnumConverter reads both attributes. One closed set, one enum.
//
// Where the schema narrows a shared set inline (a Watch closeMode is quick|confirm, a closure group closeGate is Auto|Confirm, a
// closing Action closeOutcome has no Waived), the model uses the shared set and the narrowing is a validator rule (task 105):
// the model's job is the shape and the closed vocabulary, never a conditional constraint.

/// <summary>The five rule types (design 6.1). Decides which of members, watch, cycle and outcomes a document carries.</summary>
public enum RuleType
{
    DeadlineFamily,
    Watch,
    CycleSchedule,
    FieldDerivation,
    Notice,
}

/// <summary>
/// The life-cycle stage of a rule (task 606b, FR-39): a browsing and grouping tag, the legacy classification. Metadata only: matching and
/// evaluation never read it (automation keys on triggers and on asset facts such as <c>asset.status.stageCode</c>; ArchTests
/// <c>RuleStageNotReadGuardTests</c> enforce that). Spelled upper-case as the schema spells it.
/// </summary>
public enum RuleStage
{
    [JsonStringEnumMemberName("FILING")] Filing,
    [JsonStringEnumMemberName("PROSECUTION")] Prosecution,
    [JsonStringEnumMemberName("GRANT")] Grant,
    [JsonStringEnumMemberName("MAINTENANCE")] Maintenance,
    [JsonStringEnumMemberName("APPEALS")] Appeals,
    [JsonStringEnumMemberName("FORMALITIES")] Formalities,
}

/// <summary>FR-11 migration-confidence flag.</summary>
public enum RuleMigrationConfidence
{
    [JsonStringEnumMemberName("high")] High,
    [JsonStringEnumMemberName("medium")] Medium,
    [JsonStringEnumMemberName("low")] Low,
}

/// <summary>DMN hit policy of an output slot (design 6.1).</summary>
public enum RuleHitPolicy
{
    Unique,
    Priority,
    Collect,
}

/// <summary>Which date selects the rule version (legacy review R11, FR-03). cycleDate is CycleSchedule only (validator rule).</summary>
public enum RuleGoverningDateKind
{
    [JsonStringEnumMemberName("actionBaseDate")] ActionBaseDate,
    [JsonStringEnumMemberName("assetDate")] AssetDate,
    [JsonStringEnumMemberName("cycleDate")] CycleDate,
}

/// <summary>
/// The kind of a date reference (anchor step, earliestOf, latestOf, cap). <see cref="ActionFactDate"/> is RESERVED in v1
/// (legacy review R6 f): it deserialises, so the validator can name it, and it is never evaluated.
/// </summary>
public enum RuleDateRefKind
{
    [JsonStringEnumMemberName("actionBaseDate")] ActionBaseDate,
    [JsonStringEnumMemberName("assetDate")] AssetDate,
    [JsonStringEnumMemberName("firstNonEmpty")] FirstNonEmpty,
    [JsonStringEnumMemberName("memberDate")] MemberDate,
    [JsonStringEnumMemberName("linkDate")] LinkDate,
    [JsonStringEnumMemberName("ruleOutput")] RuleOutput,

    /// <summary>Reserved anchor kind: not in the schema's dateRefKind set, held so a document using it gets a specific diagnostic.</summary>
    [JsonStringEnumMemberName("actionFactDate")] ActionFactDate,
}

/// <summary>Which date of a block member a memberDate reference reads.</summary>
public enum RuleMemberDateKind
{
    [JsonStringEnumMemberName("due")] Due,
    [JsonStringEnumMemberName("completion")] Completion,
}

/// <summary>For a due date: the unrolled computed date or the rolled date. Never defaulted.</summary>
public enum RuleDateBasis
{
    [JsonStringEnumMemberName("computed")] Computed,
    [JsonStringEnumMemberName("rolled")] Rolled,
}

/// <summary>Which related-asset date a linkDate reference takes.</summary>
public enum RuleLinkSelect
{
    [JsonStringEnumMemberName("earliest")] Earliest,
    [JsonStringEnumMemberName("latest")] Latest,
}

/// <summary>Direction of a bounded operator.</summary>
public enum RuleSign
{
    [JsonStringEnumMemberName("plus")] Plus,
    [JsonStringEnumMemberName("minus")] Minus,
}

/// <summary>Where an anniversary falls when the source day is 29 February (per office, SV-09).</summary>
public enum RuleLeapDay
{
    [JsonStringEnumMemberName("feb28")] Feb28,
    [JsonStringEnumMemberName("mar1")] Mar1,
}

/// <summary>What a bounded operator does when its bound is null.</summary>
public enum RuleWhenNull
{
    [JsonStringEnumMemberName("ignore")] Ignore,
    [JsonStringEnumMemberName("cannotEvaluate")] CannotEvaluate,
}

/// <summary>The window operator names its open edge only; the close edge is the formula's result (SV-02).</summary>
public enum RuleWindowEdge
{
    [JsonStringEnumMemberName("open")] Open,
}

/// <summary>What the window's offset is taken from.</summary>
public enum RuleWindowFrom
{
    [JsonStringEnumMemberName("anchor")] Anchor,
    [JsonStringEnumMemberName("value")] Value,
}

/// <summary>Roll of a computed date onto a working day (explicit on every formula, legacy R16).</summary>
public enum RuleRollMode
{
    [JsonStringEnumMemberName("forward")] Forward,
    [JsonStringEnumMemberName("none")] None,
    [JsonStringEnumMemberName("backward")] Backward,
}

/// <summary>How the members of a closure group close (design 6.2).</summary>
public enum RuleClosurePolicy
{
    [JsonStringEnumMemberName("firstCompletes")] FirstCompletes,
    [JsonStringEnumMemberName("each")] Each,
    [JsonStringEnumMemberName("closedByAction")] ClosedByAction,
}

/// <summary>Which open members a closing Action closes.</summary>
public enum RuleClosingTarget
{
    [JsonStringEnumMemberName("allOpen")] AllOpen,
    [JsonStringEnumMemberName("earliestOpen")] EarliestOpen,
}

/// <summary>The kind of Action a CreateEvent outcome records. Only a system Action is allowed in R1.</summary>
public enum RuleEventKind
{
    SystemAction,
}

/// <summary>How an UpdateField outcome's value is typed.</summary>
public enum RuleValueKind
{
    [JsonStringEnumMemberName("code")] Code,
    [JsonStringEnumMemberName("boolean")] Boolean,
    [JsonStringEnumMemberName("integer")] Integer,
    [JsonStringEnumMemberName("date")] Date,
}

/// <summary>Which Action fact element names one member of a CreateFamilyMembers outcome (design 8.6).</summary>
public enum RuleFamilyMemberKey
{
    [JsonStringEnumMemberName("office")] Office,
    [JsonStringEnumMemberName("officeClass")] OfficeClass,
    [JsonStringEnumMemberName("designation")] Designation,
    [JsonStringEnumMemberName("designNumber")] DesignNumber,
}

/// <summary>Delivery channel of a Notify outcome.</summary>
public enum RuleNotifyChannel
{
    [JsonStringEnumMemberName("inApp")] InApp,
    [JsonStringEnumMemberName("digest")] Digest,
}

/// <summary>
/// The role whose contact fills one of an engine Task's assignee slots (task 421; rule schema <c>$defs/assigneeRole</c>). A closed set
/// of role CODES, never a column or a contact id: the BFF maps each code to exactly one contact column of the record the Task is about
/// (<c>TaskAssigneeRoles</c>), so content can name a role and never a person. Law-firm roles are organizations, so they are not roles here.
/// Spelled with <see cref="ContentSchemaNameAttribute"/> so <see cref="ContentEnumNames"/> reads and writes the code.
/// </summary>
public enum RuleAssigneeRole
{
    [ContentSchemaName("assignedAttorney1")] AssignedAttorney1,
    [ContentSchemaName("assignedAttorney2")] AssignedAttorney2,
    [ContentSchemaName("assignedParalegal1")] AssignedParalegal1,
    [ContentSchemaName("assignedParalegal2")] AssignedParalegal2,
    [ContentSchemaName("assignedToInternal")] AssignedToInternal,
    [ContentSchemaName("assignedToExternal")] AssignedToExternal,
}

/// <summary>
/// A notice TEAM role code (task 407c; rule schema <c>$defs/teamRole</c>): a Notify outcome or a reminder may name one instead of an assignee role,
/// and the docketing settings map it (<c>noticeGroups</c>) to the administrator-managed notice group whose members get the notice. Closed: the one
/// list RV074, the parameters loader, the settings schema and the settings service accept as a team role (no free text). Never a person; an Email
/// draft never names one.
/// </summary>
public enum RuleNoticeTeamRole
{
    [ContentSchemaName("ANNUITY_TEAM")] AnnuityTeam,
    [ContentSchemaName("DOCKETING_TEAM")] DocketingTeam,
}
