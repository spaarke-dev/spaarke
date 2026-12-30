using Spaarke.Rules.Model;

namespace Spaarke.Rules.Validation;

/// <summary>One entry of the diagnostic catalog: a stable code, its name, its usual severity and what it means.</summary>
/// <param name="Code">The stable code (<c>RV001</c>...). Never reused, never renumbered, never removed (retire it by saying so in <paramref name="Summary"/>).</param>
/// <param name="Name">The C# name of the constant in <see cref="DiagnosticCodes"/>.</param>
/// <param name="DefaultSeverity">The severity the validator gives it. <see cref="DiagnosticCodes.SourcesMissing"/> is the one code that changes with the stage.</param>
/// <param name="Summary">One sentence: the rule the finding enforces.</param>
public sealed record DiagnosticCodeInfo(string Code, string Name, ContentSeverity DefaultSeverity, string Summary);

/// <summary>
/// Every diagnostic code the validators emit (spec FR-01, task 105). Codes are stable: a tool, a CI gate or a test matches on the
/// code, never on the message. All codes are listed here and nowhere else; <see cref="All"/> is the catalog, and a test fails when
/// a constant is missing from it or when a code has no must-fire and must-not-fire case.
/// </summary>
/// <remarks>
/// Ranges: <c>RV00x</c> shape of the document; <c>RV01x</c> reserved and open sets; <c>RV02x</c> header and rule-type parts;
/// <c>RV03x</c> date formulas; <c>RV04x</c> match tests; <c>RV05x</c> references to catalog, parameters, calendars and fields;
/// <c>RV06x</c> members and closure groups; <c>RV07x</c> outcomes; <c>RV08x</c> cycles; <c>RV09x</c> rules for a closed right; <c>RV11x</c> content-release
/// checks (catalog and signal map).
/// </remarks>
public static class DiagnosticCodes
{
    // ── RV00x: the shape of the document ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>The text is not a schema v1 rule document: malformed JSON, unknown property, missing property, wrong type or a value outside a closed set.</summary>
    public const string SchemaViolation = "RV001";

    /// <summary>The <c>schemaVersion</c> is not the one this build reads.</summary>
    public const string UnsupportedSchemaVersion = "RV002";

    /// <summary>A code, key, path, period, date or text does not match the schema pattern of its field.</summary>
    public const string PatternViolation = "RV003";

    /// <summary>A number, text length or list size is outside the schema limit of its field.</summary>
    public const string LimitViolation = "RV004";

    /// <summary>A list holds the same value twice (uniqueItems), or two members or groups share a key.</summary>
    public const string DuplicateValue = "RV005";

    // ── RV01x: reserved names and open sets ──────────────────────────────────────────────────────────────────────────────

    /// <summary>The operator is reserved in v1 (plusBusinessDays, nextFixedDate, statedPeriod).</summary>
    public const string ReservedOperator = "RV010";

    /// <summary>The date reference kind is reserved in v1 (actionFactDate).</summary>
    public const string ReservedAnchorKind = "RV011";

    /// <summary>The outcome type is reserved in v1 (UpdateRecordFamily, CalendarEntry, CreateTodo).</summary>
    public const string ReservedOutcomeType = "RV012";

    /// <summary>The rule names a domain this build has no domain pack for. No other check runs.</summary>
    public const string UnknownDomain = "RV013";

    /// <summary>The trigger is not a shape this build knows (an Action type code).</summary>
    public const string UnknownTrigger = "RV014";

    // ── RV02x: header and the parts each rule type requires ──────────────────────────────────────────────────────────────

    /// <summary>The rule type requires a part (members and closure groups, watch, cycle, outcomes) that is missing.</summary>
    public const string RuleTypePartMissing = "RV020";

    /// <summary>The rule type forbids a part that is present.</summary>
    public const string RuleTypePartForbidden = "RV021";

    /// <summary>The outcome type is not one the rule type may use.</summary>
    public const string OutcomeTypeNotAllowed = "RV022";

    /// <summary>The governing date is inconsistent: assetDate needs a fact, the others forbid one, cycleDate is for CycleSchedule only.</summary>
    public const string GoverningDateInvalid = "RV023";

    /// <summary>The priority does not match the hit policy: required with Priority, forbidden otherwise.</summary>
    public const string PriorityMismatch = "RV024";

    /// <summary>A migrated-draft rule lacks migratedFrom, or a helios-draft rule lacks heliosFrom.</summary>
    public const string AssuranceProvenanceMissing = "RV025";

    /// <summary>The rule has no authority citation. A warning when loading a migrated or Helios draft, an error when publishing, and always an error for an authored draft.</summary>
    public const string SourcesMissing = "RV026";

    /// <summary>The scope is inconsistent: ANY office listed with other offices.</summary>
    public const string ScopeInvalid = "RV027";

    /// <summary>The effective window ends before it starts.</summary>
    public const string EffectiveWindowInverted = "RV028";

    /// <summary>
    /// A list of triggers that is not allowed: only a next-fee rule has one, that is a CycleSchedule rule, and every code of it is the paid or
    /// filed Action or the notPayableAction of its due Task type (task 405ad, rule 18).
    /// </summary>
    public const string TriggerListNotAllowed = "RV029";

    // ── RV03x: date formulas ─────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The formula has the wrong number of steps, does not start with its anchor, or has a second anchor.</summary>
    public const string FormulaShape = "RV030";

    /// <summary>The formula does not have exactly one roll step.</summary>
    public const string FormulaRollCount = "RV031";

    /// <summary>A step that may occur once (an offset, graceAfter, window, notificationFiction, endOfMonth, shiftDays) occurs again.</summary>
    public const string StepRepeated = "RV032";

    /// <summary>The steps are out of the required order: anchor, notificationFiction, the plus or minus offset, the other adjustments, roll last (SV-04).</summary>
    public const string StepOrder = "RV033";

    /// <summary>An offset names both or neither of a period and a parameter, or a bound pairs a sign with no offset.</summary>
    public const string OffsetSpecInvalid = "RV034";

    /// <summary>A date reference carries a field its kind forbids, or lacks one it requires.</summary>
    public const string DateRefFieldsInvalid = "RV035";

    /// <summary>A roll of mode none names a calendar, or a forward or backward roll names none.</summary>
    public const string RollCalendarMismatch = "RV036";

    // ── RV04x: match tests ───────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A match test is shaped wrongly: a range with no bound, or a bound without its inclusive flag.</summary>
    public const string TestShapeInvalid = "RV040";

    /// <summary>A docketing rule reads a Task (a <c>task.*</c> fact): rules never read a Task's status or subject (FR-06, FR-08).</summary>
    public const string RuleReadsTask = "RV041";

    /// <summary>A fact of the triggering Action is not declared by the Action type of the trigger.</summary>
    public const string UnknownFact = "RV042";

    /// <summary>A test or member source does not fit the declared type of the fact it reads.</summary>
    public const string FactTypeMismatch = "RV043";

    /// <summary>
    /// The rule reads the filing date of the right's first application (<c>asset.parentChain.firstApplication.filingDate</c>) and has no <c>in</c> test on that
    /// application's filing type (<c>asset.parentChain.firstApplication.filingTypeCode</c>). The chain ends with the topmost application that is recorded: when
    /// the PCT application is not, that is the European one with its own date. Only the filing type tells the two apart (task 405ak). So the test may name only types
    /// that are a first filing (<see cref="Evaluation.IpFactDocument.FirstFilingTypes"/>, task 405al): a type that has an application above it tells nothing apart.
    /// </summary>
    public const string FirstApplicationTypeNotTested = "RV044";

    // ── RV05x: references to reference data ──────────────────────────────────────────────────────────────────────────────

    /// <summary>An Action type code is not defined by the catalog.</summary>
    public const string UnknownActionType = "RV050";

    /// <summary>A Task type code is not defined by the catalog.</summary>
    public const string UnknownTaskType = "RV051";

    /// <summary>A parameter code is not defined by the parameter sets.</summary>
    public const string UnknownParameter = "RV052";

    /// <summary>A reminder-set code is not defined by the parameter sets.</summary>
    public const string UnknownReminderSet = "RV053";

    /// <summary>A parameter used as a period is not a period parameter.</summary>
    public const string ParameterTypeMismatch = "RV054";

    /// <summary>A calendar id is not a known calendar.</summary>
    public const string UnknownCalendar = "RV055";

    /// <summary>An UpdateField outcome writes a field that is not on the allow-list.</summary>
    public const string FieldNotAllowed = "RV056";

    /// <summary>At publish, a reference cannot be checked because the reference data was not supplied.</summary>
    public const string ReferenceDataMissing = "RV057";

    /// <summary>A notificationFiction step names a fiction its calendar does not define (task 104).</summary>
    public const string UnknownNotificationFiction = "RV058";

    // ── RV06x: members and closure groups ────────────────────────────────────────────────────────────────────────────────

    /// <summary>A member key (in an activation, anchor, final-due or citation) names no member of the rule.</summary>
    public const string UnknownMember = "RV060";

    /// <summary>A member names a closure group the rule does not define.</summary>
    public const string UnknownClosureGroup = "RV061";

    /// <summary>A closure group breaks its own rules: closedByAction without closing Actions, reviewed without inferred, inferred and unreviewed without a Confirm gate, Extended without earliestOpen.</summary>
    public const string ClosureGroupInvalid = "RV062";

    /// <summary>A value is in the shared closed set but not in the narrower set this place allows (a closing outcome, a close gate, a watch close mode).</summary>
    public const string NarrowedValueNotAllowed = "RV063";

    /// <summary>A decision close has no decision flow, or a decision flow is given without a decision close.</summary>
    public const string DecisionFlowMismatch = "RV064";

    /// <summary>A closure group lists one Action type in two closing entries, or the rule lists one Action type in two block-closing entries: the close it makes cannot be told (review R3b-2; the evaluator closes nothing and reports it).</summary>
    public const string ClosingActionRepeated = "RV065";

    /// <summary>Trigger members read each other's dates (memberDate, as the anchor or a bound) in a cycle, so none of them can be dated first (review R3b-7).</summary>
    public const string MemberDateCycle = "RV066";

    /// <summary>
    /// A cycle whose due offset carries days (a first period, recurrence, instalment or accumulated-at-grant offset) counts a grace or
    /// window with months from its anchor (<c>graceAndWindowFrom</c> absent or <c>anchor</c>): one step from the anchor adds the months
    /// first, so the date is neither the anniversary nor the due date plus the period (review R4c-5: P1M10D, grace P1M, base 2020-01-25
    /// gives 2020-04-04, the due date plus a month 2020-04-06). Count from the due date, or state the offset in months.
    /// </summary>
    public const string CycleDueDaysWithMonthPeriod = "RV067";

    /// <summary>
    /// A DeadlineFamily member is keyed <c>watch</c>, the member key of a watch item (<c>WatchEvaluator.MemberKey</c>). The miss sweep tells a watch
    /// item from a deadline by that key (a watch lapses and is never missed), so a deadline member with it would be treated as a watch item and no
    /// "Task date passed" Action would be recorded for it (#4364). Only a Watch rule's own item carries the key, and it is never a listed member.
    /// </summary>
    public const string MemberKeyReserved = "RV068";

    /// <summary>
    /// A cycle sets <c>paidOtherChannelBeforeServiceStart</c> (parameter 14b), which is refused until the conditions in the 405i brief are met
    /// (spaarke-rules-engine-r1, uac-r2 2026-12-22). One check, <see cref="RuleValidator.ServiceStartRefusal"/>, gives it when a rule is saved,
    /// published, imported with a release, and planned.
    /// </summary>
    public const string CycleServiceStartRefused = "RV069";

    // ── RV07x: outcomes ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>An outcome has the wrong gate: CreateRecord and CreateFamilyMembers are Confirm, Email is Draft (R1 sends no external mail without a human).</summary>
    public const string OutcomeGateInvalid = "RV070";

    /// <summary>An UpdateField outcome's value does not fit its value kind: a date takes a formula and no value, the others take a value of their kind and no formula.</summary>
    public const string UpdateFieldValueInvalid = "RV071";

    /// <summary>One rule writes the same field in two UpdateField outcomes (review R3b-5; the evaluator plans no write to a field written with two values).</summary>
    public const string FieldWrittenTwice = "RV072";

    /// <summary>A date UpdateField reads the field it writes (<c>expiry := expiry + P10Y</c>): evaluated again after its write was applied, it moves the field again (known limit K2). A warning.</summary>
    public const string SelfReferentialDerivation = "RV073";

    /// <summary>A Notify or Email outcome's recipientRole is not a task assignee role code (task 421: assignedAttorney1, assignedAttorney2, assignedParalegal1, assignedParalegal2, assignedToInternal, assignedToExternal). A label such as RESPONSIBLE_ATTORNEY or a free-text team name does not resolve to a person, so content may not use it (owner decision 2026-12-13). A Notify may also name one of the closed notice team role codes (RuleNoticeTeamRole: ANNUITY_TEAM, DOCKETING_TEAM; task 407c); an Email may not.</summary>
    public const string NoticeRecipientRoleInvalid = "RV074";

    // ── RV08x: cycles ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A cycle has <c>firstTermOnOrAfter</c> beside <c>inheritPaidTermsFromParent</c> or <c>accumulatedAtGrant</c> (task 405al). The date alone decides the first
    /// term: with the parent's paid periods beside it a period recorded at another office moves the first fee of this right, and a block of the terms before the
    /// grant would gather terms that are no part of the series.
    /// </summary>
    public const string CycleFirstTermWithParentPaid = "RV080";

    /// <summary>
    /// A cycle's <c>until</c> or <c>firstTermOnOrAfter</c> reads a date that a field derivation writes: a field of the UpdateField allow-list, or
    /// <c>asset.dates.expiry</c> or <c>asset.dates.nextRenewal</c> (task 405al). Such a date changes by the engine's own write and does not count in the
    /// renewal inputs, so a plan made from it would not be seen as outdated. The rule states the end from the date the law counts from: <c>until</c> with a <c>period</c>.
    /// </summary>
    public const string CycleBoundIsDerived = "RV081";

    /// <summary>
    /// A cycle's <c>accumulatedAtGrant</c> has <c>through</c> or <c>endOfMonth</c> with a mode other than <c>toGrantDate</c> (task 405am). Both say something about the
    /// one payment of the terms up to the grant or its due day; the other modes have no such payment.
    /// </summary>
    public const string CycleAccumulatedMemberWithoutGrantDate = "RV083";

    // ── RV09x: rules for a closed right (task 405ah) ─────────────────────────────────────────────────────────────────────

    /// <summary>A rule marked <c>closedRight</c> is not a DeadlineFamily: it may only plan Tasks.</summary>
    public const string ClosedRightRuleType = "RV090";

    /// <summary>A rule marked <c>closedRight</c> declares an outcome. No outcome type is allowed: its members plan its Tasks and nothing else happens.</summary>
    public const string ClosedRightOutcome = "RV091";

    /// <summary>A rule marked <c>closedRight</c> has block-closing Actions. It has members and closure groups only.</summary>
    public const string ClosedRightBlockClosing = "RV092";

    /// <summary>A rule marked <c>closedRight</c> is triggered by a code outside <see cref="ClosedRightTriggers.All"/>.</summary>
    public const string ClosedRightTrigger = "RV093";

    /// <summary>A rule without the <c>closedRight</c> marker is triggered by a <c>SYS.RIGHT.</c> code.</summary>
    public const string ClosingTriggerWithoutMarker = "RV094";

    // ── RV11x: content-release checks (catalog, signal map) ──────────────────────────────────────────────────────────────

    /// <summary>A signal-map entry maps to an Action type no catalog of the release defines (SV-24).</summary>
    public const string SignalMapUnknownActionType = "RV110";

    /// <summary>A signal-map entry extracts a fact its Action type does not declare (SV-24).</summary>
    public const string SignalMapUndeclaredFact = "RV111";

    /// <summary>Two signal-map entries read the same signal in overlapping scope and dates, tie on every resolver rule, and differ in an effect (Action type, base date, fiction, extracted facts or trust cap): the resolver would return red and list both (CM-2).</summary>
    public const string SignalMapConflict = "RV112";

    /// <summary>One code is both an Action type and a Task type of the release (CM-6).</summary>
    public const string CodeUsedAsActionAndTask = "RV113";

    /// <summary>Two signal-map entries read the same signal in overlapping scope and dates and the resolver does not need a person to choose: they are interchangeable (one is redundant), or the resolver settles them by longer prefix, office before ANY, filing-type restriction or newer edition, which is deliberate precedence (CM-2).</summary>
    public const string SignalMapDuplicate = "RV114";

    /// <summary>Every code, in code order.</summary>
    public static IReadOnlyList<DiagnosticCodeInfo> All { get; } =
    [
        Info(SchemaViolation, nameof(SchemaViolation), ContentSeverity.Error, "The text is not a schema v1 rule document."),
        Info(UnsupportedSchemaVersion, nameof(UnsupportedSchemaVersion), ContentSeverity.Error, "schemaVersion is not the version this build reads."),
        Info(PatternViolation, nameof(PatternViolation), ContentSeverity.Error, "A value does not match the schema pattern of its field."),
        Info(LimitViolation, nameof(LimitViolation), ContentSeverity.Error, "A number, length or list size is outside the schema limit."),
        Info(DuplicateValue, nameof(DuplicateValue), ContentSeverity.Error, "A list holds a value twice, or two members or groups share a key."),
        Info(ReservedOperator, nameof(ReservedOperator), ContentSeverity.Error, "The operator is reserved in v1."),
        Info(ReservedAnchorKind, nameof(ReservedAnchorKind), ContentSeverity.Error, "The date reference kind is reserved in v1."),
        Info(ReservedOutcomeType, nameof(ReservedOutcomeType), ContentSeverity.Error, "The outcome type is reserved in v1."),
        Info(UnknownDomain, nameof(UnknownDomain), ContentSeverity.Error, "No domain pack for the rule's domain."),
        Info(UnknownTrigger, nameof(UnknownTrigger), ContentSeverity.Error, "The trigger is not a shape this build knows."),
        Info(RuleTypePartMissing, nameof(RuleTypePartMissing), ContentSeverity.Error, "A part the rule type requires is missing."),
        Info(RuleTypePartForbidden, nameof(RuleTypePartForbidden), ContentSeverity.Error, "A part the rule type forbids is present."),
        Info(OutcomeTypeNotAllowed, nameof(OutcomeTypeNotAllowed), ContentSeverity.Error, "The rule type may not use this outcome type."),
        Info(GoverningDateInvalid, nameof(GoverningDateInvalid), ContentSeverity.Error, "The governing date kind and fact are inconsistent."),
        Info(PriorityMismatch, nameof(PriorityMismatch), ContentSeverity.Error, "Priority is required with the Priority hit policy and forbidden otherwise."),
        Info(AssuranceProvenanceMissing, nameof(AssuranceProvenanceMissing), ContentSeverity.Error, "The assurance tier lacks its migratedFrom or heliosFrom list."),
        Info(SourcesMissing, nameof(SourcesMissing), ContentSeverity.Warning, "The rule has no authority citation (error at publish and for authored drafts)."),
        Info(ScopeInvalid, nameof(ScopeInvalid), ContentSeverity.Error, "ANY is listed with other offices."),
        Info(EffectiveWindowInverted, nameof(EffectiveWindowInverted), ContentSeverity.Error, "The effective window ends before it starts."),
        Info(TriggerListNotAllowed, nameof(TriggerListNotAllowed), ContentSeverity.Error, "A list of triggers is for a next-fee rule, and names only the paid or filed Action and the notPayableAction of its due Task type."),
        Info(FormulaShape, nameof(FormulaShape), ContentSeverity.Error, "A formula has 2 to 12 steps and one anchor, first."),
        Info(FormulaRollCount, nameof(FormulaRollCount), ContentSeverity.Error, "A formula has exactly one roll step."),
        Info(StepRepeated, nameof(StepRepeated), ContentSeverity.Error, "A step that may occur once occurs again."),
        Info(StepOrder, nameof(StepOrder), ContentSeverity.Error, "The steps are out of the required order."),
        Info(OffsetSpecInvalid, nameof(OffsetSpecInvalid), ContentSeverity.Error, "An offset names both or neither of period and param, or a bound pairs a sign with no offset."),
        Info(DateRefFieldsInvalid, nameof(DateRefFieldsInvalid), ContentSeverity.Error, "A date reference carries a field its kind forbids or lacks one it requires."),
        Info(RollCalendarMismatch, nameof(RollCalendarMismatch), ContentSeverity.Error, "A roll of mode none names a calendar, or another roll names none."),
        Info(TestShapeInvalid, nameof(TestShapeInvalid), ContentSeverity.Error, "A match test is shaped wrongly."),
        Info(RuleReadsTask, nameof(RuleReadsTask), ContentSeverity.Error, "A docketing rule reads a Task fact."),
        Info(UnknownFact, nameof(UnknownFact), ContentSeverity.Error, "The trigger's Action type does not declare the fact."),
        Info(FactTypeMismatch, nameof(FactTypeMismatch), ContentSeverity.Error, "A test does not fit the declared type of its fact."),
        Info(FirstApplicationTypeNotTested, nameof(FirstApplicationTypeNotTested), ContentSeverity.Error, "The rule reads the first application's filing date and does not test that application's filing type for types that are a first filing."),
        Info(UnknownActionType, nameof(UnknownActionType), ContentSeverity.Error, "The Action type code is not in the catalog."),
        Info(UnknownTaskType, nameof(UnknownTaskType), ContentSeverity.Error, "The Task type code is not in the catalog."),
        Info(UnknownParameter, nameof(UnknownParameter), ContentSeverity.Error, "The parameter code is not in the parameter sets."),
        Info(UnknownReminderSet, nameof(UnknownReminderSet), ContentSeverity.Error, "The reminder-set code is not in the parameter sets."),
        Info(ParameterTypeMismatch, nameof(ParameterTypeMismatch), ContentSeverity.Error, "A parameter used as a period is not a period parameter."),
        Info(UnknownCalendar, nameof(UnknownCalendar), ContentSeverity.Error, "The calendar id is not a known calendar."),
        Info(FieldNotAllowed, nameof(FieldNotAllowed), ContentSeverity.Error, "The field is not on the UpdateField allow-list."),
        Info(ReferenceDataMissing, nameof(ReferenceDataMissing), ContentSeverity.Error, "At publish, reference data needed for a check was not supplied."),
        Info(UnknownNotificationFiction, nameof(UnknownNotificationFiction), ContentSeverity.Error, "The notification fiction is not defined by its calendar."),
        Info(UnknownMember, nameof(UnknownMember), ContentSeverity.Error, "A member key names no member of the rule."),
        Info(UnknownClosureGroup, nameof(UnknownClosureGroup), ContentSeverity.Error, "A member names a closure group the rule does not define."),
        Info(ClosureGroupInvalid, nameof(ClosureGroupInvalid), ContentSeverity.Error, "A closure group breaks its own rules."),
        Info(NarrowedValueNotAllowed, nameof(NarrowedValueNotAllowed), ContentSeverity.Error, "The value is outside the narrower set this place allows."),
        Info(DecisionFlowMismatch, nameof(DecisionFlowMismatch), ContentSeverity.Error, "A decision close needs a decision flow, and only a decision close takes one."),
        Info(ClosingActionRepeated, nameof(ClosingActionRepeated), ContentSeverity.Error, "One Action type is listed twice among a group's closing entries or the block-closing entries."),
        Info(MemberDateCycle, nameof(MemberDateCycle), ContentSeverity.Error, "Trigger members read each other's dates in a cycle."),
        Info(CycleDueDaysWithMonthPeriod, nameof(CycleDueDaysWithMonthPeriod), ContentSeverity.Error, "A cycle's due offset carries days and its grace or window, in months, counts from the anchor."),
        Info(MemberKeyReserved, nameof(MemberKeyReserved), ContentSeverity.Error, "A DeadlineFamily member is keyed 'watch', the key the miss sweep reads as a watch item."),
        Info(CycleServiceStartRefused, nameof(CycleServiceStartRefused), ContentSeverity.Error, "A cycle sets paidOtherChannelBeforeServiceStart, which is refused until its conditions are met."),
        Info(OutcomeGateInvalid, nameof(OutcomeGateInvalid), ContentSeverity.Error, "The outcome has the wrong gate."),
        Info(UpdateFieldValueInvalid, nameof(UpdateFieldValueInvalid), ContentSeverity.Error, "The UpdateField value does not fit its value kind."),
        Info(FieldWrittenTwice, nameof(FieldWrittenTwice), ContentSeverity.Error, "One rule writes one field twice."),
        Info(SelfReferentialDerivation, nameof(SelfReferentialDerivation), ContentSeverity.Warning, "A date UpdateField reads the field it writes, so it is not idempotent across re-evaluation."),
        Info(NoticeRecipientRoleInvalid, nameof(NoticeRecipientRoleInvalid), ContentSeverity.Error, "A Notify or Email recipientRole is not a task assignee role code (or, for Notify, a notice team role code)."),
        Info(CycleFirstTermWithParentPaid, nameof(CycleFirstTermWithParentPaid), ContentSeverity.Error, "A cycle decides its first term by a date and also counts the parent's paid terms, or gathers the terms before the grant."),
        Info(CycleBoundIsDerived, nameof(CycleBoundIsDerived), ContentSeverity.Error, "A cycle's first term or its stop is bounded by a date a field derivation writes."),
        Info(CycleAccumulatedMemberWithoutGrantDate, nameof(CycleAccumulatedMemberWithoutGrantDate), ContentSeverity.Error, "A member of the payment after the grant stands with a mode that is not toGrantDate."),
        Info(ClosedRightRuleType, nameof(ClosedRightRuleType), ContentSeverity.Error, "A rule for a closed right is a DeadlineFamily."),
        Info(ClosedRightOutcome, nameof(ClosedRightOutcome), ContentSeverity.Error, "A rule for a closed right declares no outcome; it plans Tasks only."),
        Info(ClosedRightBlockClosing, nameof(ClosedRightBlockClosing), ContentSeverity.Error, "A rule for a closed right has no block-closing Action."),
        Info(ClosedRightTrigger, nameof(ClosedRightTrigger), ContentSeverity.Error, "A rule for a closed right is triggered only by a closing code a rule may name."),
        Info(ClosingTriggerWithoutMarker, nameof(ClosingTriggerWithoutMarker), ContentSeverity.Error, "Only a rule for a closed right is triggered by a SYS.RIGHT code."),
        Info(SignalMapUnknownActionType, nameof(SignalMapUnknownActionType), ContentSeverity.Error, "A signal-map entry maps to an unknown Action type."),
        Info(SignalMapUndeclaredFact, nameof(SignalMapUndeclaredFact), ContentSeverity.Error, "A signal-map entry extracts an undeclared fact."),
        Info(SignalMapConflict, nameof(SignalMapConflict), ContentSeverity.Error, "Two signal-map entries tie on every resolver rule and differ in an effect: the resolver would return red."),
        Info(CodeUsedAsActionAndTask, nameof(CodeUsedAsActionAndTask), ContentSeverity.Error, "One code is both an Action type and a Task type."),
        Info(SignalMapDuplicate, nameof(SignalMapDuplicate), ContentSeverity.Warning, "Two signal-map entries overlap and the resolver settles them (interchangeable, or deliberate precedence)."),
    ];

    /// <summary>
    /// The draft and citation findings: <see cref="SourcesMissing"/> on a <c>migrated-draft</c> or <c>helios-draft</c> rule, which carries no
    /// citation until counsel adds one. The one statement of which findings these are (spaarke-rules-engine-r1 tasks 213 and 405t):
    /// <c>build-bundle --allow-uncited-drafts</c> makes them warnings, and a release import reports them and does not refuse the release. An
    /// <c>authored-draft</c> rule needs a citation at every stage, so the same code on one is not a draft finding.
    /// </summary>
    /// <param name="code">The finding's code.</param>
    /// <param name="assurance">The tier of the rule the finding is about; null when the rule did not load or the finding is about no rule.</param>
    public static bool IsDraftCitationFinding(string code, ContentAssurance? assurance) =>
        string.Equals(code, SourcesMissing, StringComparison.Ordinal)
        && assurance is ContentAssurance.MigratedDraft or ContentAssurance.HeliosDraft;

    /// <summary>The catalog entry of <paramref name="code"/>, or null.</summary>
    public static DiagnosticCodeInfo? Find(string code) => All.FirstOrDefault(c => string.Equals(c.Code, code, StringComparison.Ordinal));

    private static DiagnosticCodeInfo Info(string code, string name, ContentSeverity severity, string summary) => new(code, name, severity, summary);
}
