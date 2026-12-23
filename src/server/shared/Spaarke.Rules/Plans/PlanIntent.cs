using System.Text;
using System.Text.Json.Serialization;
using NodaTime;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Plans;

// The intents of an outcome plan: one record per IntentKind, discriminated by the "kind" property. The set is closed: the base type
// has an internal abstract member, so no other assembly can add a kind, and a "kind" that is not registered here fails to load (ADR-039).
//
// These are what the evaluator decided, as data. They carry no Dataverse id and no clock reading: the executor (task 402) claims
// each by IntentId, applies the gate and maps the kind onto IActionSeam / IEventsCapability (task 402 and 403 to 407). Fields reuse
// the rule model's closed enums (ContentGate, RuleValueKind, RuleNotifyChannel ...), so there is one spelling of each set.

/// <summary>One decided effect of a rule run. Discriminated by the "kind" property; see <see cref="IntentKind"/>.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(CreateTaskIntent), "CreateTask")]
[JsonDerivedType(typeof(CloseTaskIntent), "CloseTask")]
[JsonDerivedType(typeof(UpdateFieldIntent), "UpdateField")]
[JsonDerivedType(typeof(CreateRecordIntent), "CreateRecord")]
[JsonDerivedType(typeof(CreateFamilyMembersIntent), "CreateFamilyMembers")]
[JsonDerivedType(typeof(NotifyIntent), "Notify")]
[JsonDerivedType(typeof(EmailDraftIntent), "EmailDraft")]
[JsonDerivedType(typeof(RaiseRenewalIntent), "RaiseRenewal")]
[JsonDerivedType(typeof(HoldChangeIntent), "HoldChange")]
public abstract record PlanIntent
{
    /// <summary>The kind of this intent (the value of the "kind" property).</summary>
    [JsonIgnore]
    public IntentKind Kind => KindCore;

    /// <summary>
    /// The kind, declared by each type. Internal and abstract on purpose: no type outside this assembly can implement it, so no
    /// type outside it can be an intent, and the set of kinds stays closed (ADR-039).
    /// </summary>
    internal abstract IntentKind KindCore { get; }

    /// <summary>The rule version that produced this intent (<see cref="DerivationTrace.Rule"/>).</summary>
    [JsonIgnore]
    public PlanRuleReference Rule => Trace.Rule;

    /// <summary>
    /// The deterministic id of this intent (<see cref="Plans.IntentId.Compute"/>): the executor's idempotency key with the source
    /// Action, rule key and version. <see cref="OutcomePlan.Validate"/> recomputes it, so it cannot drift from the fields it hashes.
    /// </summary>
    public required string IntentId { get; init; }

    /// <summary>
    /// The member key inside the rule (<c>ssp</c>, <c>ext1</c>) for a block member the trigger creates; <c>{blockId}/{memberKey}</c>
    /// for a remedy added to an open block, which an Action may add in several blocks of one rule version (review R3b-1). For an intent
    /// that is not a member, the key the outcome is known by (the field path, the template, the purpose). It tells apart two intents of
    /// one kind from one rule.
    /// </summary>
    public required string MemberKey { get; init; }

    /// <summary>The gate that decides how the executor applies this intent (design 8.1).</summary>
    public required ContentGate Gate { get; init; }

    /// <summary>Why this intent exists (FR-09).</summary>
    public required DerivationTrace Trace { get; init; }

}

/// <summary>Creates a Task, or records a system Action (design 8.1 CreateEvent). The row carries the codes the design 6.7 lists.</summary>
public sealed record CreateTaskIntent : PlanIntent
{
    internal override IntentKind KindCore => IntentKind.CreateTask;

    /// <summary>A Task or a system Action.</summary>
    public required PlanEventKind EventKind { get; init; }

    /// <summary>The Task type code, or the Action type code for a system Action.</summary>
    public required string TypeCode { get; init; }

    /// <summary>The block (family instance) this Task belongs to, when it belongs to one.</summary>
    public string? BlockId { get; init; }

    /// <summary>The closure group of the member.</summary>
    public string? ClosureGroup { get; init; }

    /// <summary>Mandatory, Recommended or Optional (fixed by the pack).</summary>
    public ContentTaskClass? TaskClass { get; init; }

    /// <summary>The member's minimum close mode.</summary>
    public ContentCloseMode? CloseMode { get; init; }

    /// <summary>The computed (unrolled) due date.</summary>
    public LocalDate? ComputedDate { get; init; }

    /// <summary>The due date the Task shows (the rolled date). Required for a Task.</summary>
    public LocalDate? DueDate { get; init; }

    /// <summary>Why the due date differs from, or equals, the computed one (FR-02).</summary>
    public string? RollReason { get; init; }

    /// <summary>The statutory bar the member's due date sits under (design 5.2).</summary>
    public LocalDate? FinalDueDate { get; init; }

    /// <summary>The Action's own date (its base date). Required for a system Action.</summary>
    public LocalDate? BaseDate { get; init; }

    /// <summary>The reminder template profile of the member.</summary>
    public string? Reminders { get; init; }

    /// <summary>
    /// Task 421: the rule's slot-to-role map for this Task (a member's, a watch's or a cycle's <see cref="RuleTaskAssignees"/>), or null when
    /// the rule maps no slot. A Task only (<see cref="OutcomePlan.Validate"/>). Role codes, never a person: the engine creator applies the
    /// customer's settings override and reads each role's contact from the record the Task is about.
    /// </summary>
    public RuleTaskAssignees? Assignees { get; init; }

    /// <summary>
    /// Task 405c: the outcome of a Task that is created already closed, as the record of a decision nobody has to act on (a renewal period's
    /// do-not-pay record); null for every Task that is work, which is created open. Only <see cref="ContentCompletionOutcome.Abandoned"/>, on a
    /// Task with no reminders (<see cref="OutcomePlan.Validate"/>): any other outcome belongs to a Task that was open and somebody closed.
    /// The executor must create it closed in one write, never open first. A plan stored before this field reads as null.
    /// </summary>
    public ContentCompletionOutcome? ClosedOutcome { get; init; }

    /// <summary>
    /// Task 405c: the side this Task is on when the plan carries two alternatives for its renewal period (<see cref="PlanAlternative"/>); null
    /// for every other Task, which is created whenever the plan is executed. A plan stored before this field reads as null.
    /// </summary>
    public PlanAlternative? Alternative { get; init; }

    // The synthesized PrintMembers would call LocalDate.ToString(), which depends on the thread culture (RulesPurityTests).
    protected override bool PrintMembers(StringBuilder builder)
    {
        base.PrintMembers(builder);
        builder.Append(", EventKind = ").Append(EventKind)
            .Append(", TypeCode = ").Append(TypeCode)
            .Append(", BlockId = ").Append(BlockId)
            .Append(", ClosureGroup = ").Append(ClosureGroup)
            .Append(", TaskClass = ").Append(TaskClass)
            .Append(", CloseMode = ").Append(CloseMode)
            .Append(", ComputedDate = ").Append(RuleDateText.Iso(ComputedDate))
            .Append(", DueDate = ").Append(RuleDateText.Iso(DueDate))
            .Append(", RollReason = ").Append(RollReason)
            .Append(", FinalDueDate = ").Append(RuleDateText.Iso(FinalDueDate))
            .Append(", BaseDate = ").Append(RuleDateText.Iso(BaseDate))
            .Append(", Reminders = ").Append(Reminders)
            .Append(", Assignees = ").Append(Assignees)
            .Append(", ClosedOutcome = ").Append(ClosedOutcome)
            .Append(", Alternative = ").Append(Alternative);
        return true;
    }
}

/// <summary>Closes or supersedes the open Tasks of the listed types (design 8.1 CloseEvent / SupersedeEvent).</summary>
public sealed record CloseTaskIntent : PlanIntent
{
    internal override IntentKind KindCore => IntentKind.CloseTask;

    /// <summary>Close with an outcome, or supersede.</summary>
    public required CloseDisposition Disposition { get; init; }

    /// <summary>The Task type codes whose open Tasks are affected.</summary>
    public required IReadOnlyList<string> TaskTypes { get; init; }

    /// <summary>The completion outcome. Present for <see cref="CloseDisposition.Close"/>, absent for a supersede.</summary>
    public ContentCompletionOutcome? Outcome { get; init; }
}

/// <summary>Writes one allow-listed asset field, from a literal or from a date formula (design 8.1 UpdateField).</summary>
public sealed record UpdateFieldIntent : PlanIntent
{
    internal override IntentKind KindCore => IntentKind.UpdateField;

    /// <summary>The asset field path (<c>asset.dates.expiry</c>).</summary>
    public required string Field { get; init; }

    /// <summary>How the value is typed.</summary>
    public required RuleValueKind ValueKind { get; init; }

    /// <summary>The literal. Present unless <see cref="ValueKind"/> is date.</summary>
    public RuleOutcomeValue? Value { get; init; }

    /// <summary>The derived date. Present iff <see cref="ValueKind"/> is date.</summary>
    public LocalDate? DateValue { get; init; }

    // The synthesized PrintMembers would call LocalDate.ToString(), which depends on the thread culture (RulesPurityTests).
    protected override bool PrintMembers(StringBuilder builder)
    {
        base.PrintMembers(builder);
        builder.Append(", Field = ").Append(Field)
            .Append(", ValueKind = ").Append(ValueKind)
            .Append(", Value = ").Append(ValueText(Value))
            .Append(", DateValue = ").Append(RuleDateText.Iso(DateValue));
        return true;
    }

    // A literal's own ToString would format an integer with the thread culture.
    private static string? ValueText(RuleOutcomeValue? value) =>
        value is not { } literal
            ? null
            : literal.Text ?? literal.Boolean?.ToString() ?? literal.Integer?.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Proposes one related record (design 8.1 CreateRecord).</summary>
public sealed record CreateRecordIntent : PlanIntent
{
    internal override IntentKind KindCore => IntentKind.CreateRecord;

    /// <summary>The kind of record to create.</summary>
    public required string RecordKind { get; init; }

    /// <summary>The filing type of the new right, when it is a right.</summary>
    public string? FilingTypeCode { get; init; }

    /// <summary>The relationship to the parent.</summary>
    public required string Relation { get; init; }
}

/// <summary>One member of a family: the key that makes its claim unique, and the filing type it is created with.</summary>
public sealed record PlannedFamilyMember
{
    /// <summary>The member key (office, office and class, designation, design number) taken from the Action's facts.</summary>
    public required string MemberKey { get; init; }

    /// <summary>The filing type of this member (the outcome's, or its per-office override).</summary>
    public required string FilingTypeCode { get; init; }
}

/// <summary>Proposes a family of related records, one per member of the Action's facts (design 8.6).</summary>
public sealed record CreateFamilyMembersIntent : PlanIntent
{
    internal override IntentKind KindCore => IntentKind.CreateFamilyMembers;

    /// <summary>The field-mapping purpose key (<c>pct-national-entry</c>, <c>divisional</c>).</summary>
    public required string Purpose { get; init; }

    /// <summary>Which fact element names a member.</summary>
    public required RuleFamilyMemberKey MemberKeyKind { get; init; }

    /// <summary>The relationship of each member to the parent.</summary>
    public required string Relation { get; init; }

    /// <summary>The members, in the order the Action's facts list them. At least one; keys are unique.</summary>
    public required IReadOnlyList<PlannedFamilyMember> Members { get; init; }
}

/// <summary>Notifies a role in-app or in a digest (design 8.1 Notify).</summary>
public sealed record NotifyIntent : PlanIntent
{
    internal override IntentKind KindCore => IntentKind.Notify;

    /// <summary>The notification template code.</summary>
    public required string Template { get; init; }

    /// <summary>The recipient role.</summary>
    public required string RecipientRole { get; init; }

    /// <summary>In-app or digest.</summary>
    public required RuleNotifyChannel Channel { get; init; }
}

/// <summary>Prepares an email as a draft for a person to release. The plan never sends (design 8.1 Email, D-DK-08).</summary>
public sealed record EmailDraftIntent : PlanIntent
{
    internal override IntentKind KindCore => IntentKind.EmailDraft;

    /// <summary>The email template code.</summary>
    public required string Template { get; init; }

    /// <summary>The recipient role.</summary>
    public required string RecipientRole { get; init; }

    /// <summary>True when the recipient is outside the organisation.</summary>
    public required bool External { get; init; }
}

/// <summary>
/// The values of <see cref="RaiseRenewalIntent.StandingDecision"/>. Stored in plans and compared by the IP module: a value never changes its text or
/// its meaning. A fifth value needs its own reader, deployed one build before the value is first written.
/// </summary>
public static class RenewalStandingDecision
{
    /// <summary>The instruction for the period is to pay automatically.</summary>
    public const string PayAuto = "PAY_AUTO";

    /// <summary>The instruction for the period is not to renew.</summary>
    public const string DoNotRenew = "DO_NOT_RENEW";

    /// <summary>The instruction for the period is that another channel pays.</summary>
    public const string PaidOtherChannel = "PAID_OTHER_CHANNEL";

    /// <summary>No standing instruction for the period: ASK, no level that covers it, a code the engine does not know, or a right whose provider decides (Monitor only).</summary>
    public const string None = "NONE";

    /// <summary>True for one of the four values, spelled exactly.</summary>
    public static bool IsKnown(string? value) => value is PayAuto or DoNotRenew or PaidOtherChannel or None;
}

/// <summary>
/// Raises the next renewal period for the IP module (W3 <c>WriteIpRenewalPeriod</c>, an in-process seam with no public endpoint; IP fact
/// contract 1.6.0 §3.3). The engine-only fields of the period (the period, its basis date, its due date, its grace end, its instruction
/// deadline and the next renewal date) and the standing instruction the planner applied to it. The CycleSchedule evaluator fills it; the
/// RaiseRenewal handler hands it to IP's W3 writer.
/// </summary>
public sealed record RaiseRenewalIntent : PlanIntent
{
    internal override IntentKind KindCore => IntentKind.RaiseRenewal;

    /// <summary>The period number being raised (N+1 of the last recorded period). For a block of terms, its first term.</summary>
    public required int PeriodNumber { get; init; }

    /// <summary>
    /// The last term the period pays, when it pays several together (a block, Helios parameter 12, or the terms accumulated at grant,
    /// parameter 11); absent for one term. W3 carries it (Q-109-4): it stores the periods covered, through − period + 1.
    /// </summary>
    public int? ThroughPeriodNumber { get; init; }

    /// <summary>The W3 <c>periodKind</c> (ANNUITY, RENEWAL_TERM, MAINTENANCE). Set by the CycleSchedule evaluator (task 109).</summary>
    public ParametersCyclePeriodKind? PeriodKind { get; init; }

    /// <summary>The design item of a multi-design right, when the renewal is per design.</summary>
    public string? DesignItem { get; init; }

    /// <summary>The date the period is counted from.</summary>
    public required LocalDate BasisDate { get; init; }

    /// <summary>The W3 <c>basisDateKind</c> of <see cref="BasisDate"/> (FILING, GRANT, REGISTRATION, IR_DATE, EXPIRY); absent when the base is no such asset date.</summary>
    public string? BasisDateKind { get; init; }

    /// <summary>The date the renewal falls due: the rolled date, never the unrolled one.</summary>
    public required LocalDate DueDate { get; init; }

    /// <summary>The last day of the grace period (rolled), when there is one.</summary>
    public LocalDate? GraceEnd { get; init; }

    /// <summary>The date by which the client must instruct (rolled), when the rule sets one.</summary>
    public LocalDate? InstructionDeadline { get; init; }

    /// <summary>
    /// The right's next renewal date (W3 <c>rightNextRenewalDate</c>): the due date of the period being raised, which is the earliest
    /// open renewal (Helios review 5.1; golden fact fixture <c>renewal-due-trademark-us</c>). Task 109 owner question Q-109-5.
    /// </summary>
    public LocalDate? NextRenewalDate { get; init; }

    /// <summary>
    /// True when the rule sets parameter 14b and the period is due before the service start date of the instruction that covers it: W3 records it as
    /// paid by another channel (contract 1.2.0). Absent otherwise. Not the instruction code: see <see cref="StandingDecision"/>.
    /// </summary>
    public bool? PaidOtherChannel { get; init; }

    /// <summary>
    /// Task 405f: the client's standing instruction the planner resolved for <see cref="PeriodNumber"/> (contract 1.6.0 section 1.12), one of
    /// <see cref="RenewalStandingDecision"/>. It is the instruction code, not what became of it: PAY_AUTO for a period due before the service start
    /// is still PAY_AUTO. The evaluator always sets it. Null only in a plan stored before this field: it stays null when read, and is not guessed.
    /// Not part of the intent id or the member key.
    /// </summary>
    public string? StandingDecision { get; init; }

    // The synthesized PrintMembers would call LocalDate.ToString(), which depends on the thread culture (RulesPurityTests).
    protected override bool PrintMembers(StringBuilder builder)
    {
        base.PrintMembers(builder);
        builder.Append(", PeriodNumber = ").Append(PeriodNumber)
            .Append(", ThroughPeriodNumber = ").Append(ThroughPeriodNumber?.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Append(", PeriodKind = ").Append(PeriodKind)
            .Append(", BasisDateKind = ").Append(BasisDateKind)
            .Append(", PaidOtherChannel = ").Append(PaidOtherChannel)
            .Append(", StandingDecision = ").Append(StandingDecision)
            .Append(", DesignItem = ").Append(DesignItem)
            .Append(", BasisDate = ").Append(RuleDateText.Iso(BasisDate))
            .Append(", DueDate = ").Append(RuleDateText.Iso(DueDate))
            .Append(", GraceEnd = ").Append(RuleDateText.Iso(GraceEnd))
            .Append(", InstructionDeadline = ").Append(RuleDateText.Iso(InstructionDeadline))
            .Append(", NextRenewalDate = ").Append(RuleDateText.Iso(NextRenewalDate));
        return true;
    }
}

/// <summary>
/// A recalculated change to a Task or field that a person has edited or accepted. The executor writes it as a held (pending) change
/// for acceptance, with the old value, the new value and the release it came from, never as an overwrite (FR-17, FR-26).
/// </summary>
public sealed record HoldChangeIntent : PlanIntent
{
    internal override IntentKind KindCore => IntentKind.HoldChange;

    /// <summary>The field the change concerns (<c>dueDate</c>, <c>asset.dates.expiry</c>).</summary>
    public required string Field { get; init; }

    /// <summary>The value now on the record, as text. Absent when there is none.</summary>
    public string? OldValue { get; init; }

    /// <summary>The value the recalculation produced, as text.</summary>
    public required string NewValue { get; init; }

    /// <summary>The release the new value came from.</summary>
    public string? SourceRelease { get; init; }
}
