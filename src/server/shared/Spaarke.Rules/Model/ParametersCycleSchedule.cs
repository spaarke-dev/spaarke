using NodaTime;

namespace Spaarke.Rules.Model;

/// <summary>Which kind of recurring obligation a CycleSchedule produces (IP fact contract W3 <c>periodKind</c>).</summary>
public enum ParametersCyclePeriodKind
{
    /// <summary>Patent annuities.</summary>
    [ContentSchemaName("ANNUITY")]
    Annuity = 0,

    /// <summary>Renewal terms (trademarks, designs).</summary>
    [ContentSchemaName("RENEWAL_TERM")]
    RenewalTerm = 1,

    /// <summary>Maintenance fees.</summary>
    [ContentSchemaName("MAINTENANCE")]
    Maintenance = 2,
}

/// <summary>How many series one right has (contract W3).</summary>
public enum ParametersCycleGranularity
{
    /// <summary>One series per right.</summary>
    [ContentSchemaName("right")]
    Right = 0,

    /// <summary>One series per design item.</summary>
    [ContentSchemaName("designItem")]
    DesignItem = 1,

    /// <summary>One series per trademark class.</summary>
    [ContentSchemaName("class")]
    Class = 2,
}

/// <summary>Base-date kinds a cycle supports (parameter 1). The fixed month/day variant waits for the reserved nextFixedDate (SV-07).</summary>
public enum ParametersCycleBaseKind
{
    /// <summary>The base date of the triggering Action.</summary>
    [ContentSchemaName("actionBaseDate")]
    ActionBaseDate = 0,

    /// <summary>One asset date.</summary>
    [ContentSchemaName("assetDate")]
    AssetDate = 1,

    /// <summary>One asset date, else another.</summary>
    [ContentSchemaName("firstNonEmpty")]
    FirstNonEmpty = 2,
}

/// <summary>How a series stops (parameter 5).</summary>
public enum ParametersCycleUntilKind
{
    /// <summary>After a count of terms.</summary>
    [ContentSchemaName("count")]
    Count = 0,

    /// <summary>At the last cycle date on or before an asset date, or on or before the day a period after it (maximum term).</summary>
    [ContentSchemaName("assetDate")]
    AssetDate = 1,
}

/// <summary>Roll direction of a cycle date (parameter 9).</summary>
public enum ParametersCycleRollMode
{
    /// <summary>To the next open day.</summary>
    [ContentSchemaName("forward")]
    Forward = 0,

    /// <summary>No roll.</summary>
    [ContentSchemaName("none")]
    None = 1,

    /// <summary>To the previous open day.</summary>
    [ContentSchemaName("backward")]
    Backward = 2,
}

/// <summary>
/// Where a cycle's grace end and window opening count from (review R4c-3; <c>graceAndWindowFrom</c>). Absent means
/// <see cref="Anchor"/>, the reading since D-206-1, so content that does not set it is unchanged.
/// </summary>
public enum ParametersCycleDateOrigin
{
    /// <summary>
    /// From the period's anchor (the base) in one step: anchor + (due offset ± the grace or window period). A due date clamped to a
    /// short month does not move them (37 CFR 1.362(e): the grace runs to the anniversary; 31 December + 7 years 6 months = 30 June,
    /// grace end 31 December).
    /// </summary>
    [ContentSchemaName("anchor")]
    Anchor = 0,

    /// <summary>
    /// From the period's computed (clamped, unrolled) due date: due ± the grace or window period (15 USC 1059(a): the grace runs
    /// "after the end of" the period; registration 2000-02-29, period 3 due 2030-02-28, grace end 2030-08-28).
    /// </summary>
    [ContentSchemaName("due")]
    Due = 1,
}

/// <summary>The four Helios modes for terms that fell due before grant (parameter 11).</summary>
public enum ParametersCycleAccumulatedMode
{
    /// <summary>All earlier terms up to the grant date.</summary>
    [ContentSchemaName("toGrantDate")]
    ToGrantDate = 0,

    /// <summary>Only the grant date.</summary>
    [ContentSchemaName("grantDateOnly")]
    GrantDateOnly = 1,

    /// <summary>A stated number of terms.</summary>
    [ContentSchemaName("byTerms")]
    ByTerms = 2,

    /// <summary>The year before grant.</summary>
    [ContentSchemaName("yearBeforeGrant")]
    YearBeforeGrant = 3,
}

/// <summary>Which terms the payment after the grant takes (parameter 11, mode toGrantDate). Absent means <see cref="Grant"/>.</summary>
public enum ParametersCycleAccumulatedThrough
{
    /// <summary>The terms whose due date, moved to the month end when the cycle does that, is on or before the grant.</summary>
    [ContentSchemaName("grant")]
    Grant = 0,

    /// <summary>
    /// The terms whose anniversary, the base plus the offset before any month-end move, is on or before the grant plus the due offset, before any month-end
    /// move either (Patents Rules 2007, rule 37(3); Patents (Fees) Rules 2007, rule 4(2) and (4)).
    /// </summary>
    [ContentSchemaName("dueDay")]
    DueDay = 1,
}

/// <summary>A fact the fee (not the date) depends on (parameter 13). A label for the Task only; fees are out of scope.</summary>
public enum ParametersCycleFeeFactor
{
    /// <summary>Number of claims.</summary>
    [ContentSchemaName("claims")]
    Claims = 0,

    /// <summary>Designated states.</summary>
    [ContentSchemaName("designatedStates")]
    DesignatedStates = 1,

    /// <summary>Trademark classes.</summary>
    [ContentSchemaName("classes")]
    Classes = 2,

    /// <summary>Designs.</summary>
    [ContentSchemaName("designs")]
    Designs = 3,

    /// <summary>Entity size.</summary>
    [ContentSchemaName("entitySize")]
    EntitySize = 4,
}

/// <summary>Parameter 1: the base date of the series, with the first-non-empty and minus-one-day variants.</summary>
/// <param name="Kind">The base kind.</param>
/// <param name="Fact">The asset date fact (assetDate, firstNonEmpty); null for actionBaseDate.</param>
/// <param name="OrElse">The fallback asset date fact (firstNonEmpty only).</param>
/// <param name="ShiftDays">Days added to the base, -31..31 and not 0 (Helios "Filing Date (-1 Day)"); null when absent.</param>
public sealed record ParametersCycleBase(ParametersCycleBaseKind Kind, string? Fact, string? OrElse, int? ShiftDays);

/// <summary>One row of an irregular series (parameter 4, legacy G10): a term number and its offset from the base.</summary>
/// <param name="Term">Term number, 0-100.</param>
/// <param name="Offset">Offset from the base.</param>
public sealed record ParametersCycleInstalment(int Term, ParametersPeriod Offset);

/// <summary>Parameter 5: how the series stops. Required, so no series is unbounded (legacy G6).</summary>
/// <param name="Kind">Count or asset date.</param>
/// <param name="Count">The number of terms (count), 1-100; null otherwise.</param>
/// <param name="Fact">The asset date fact (assetDate); null otherwise.</param>
public sealed record ParametersCycleUntil(ParametersCycleUntilKind Kind, int? Count, string? Fact)
{
    /// <summary>
    /// The time after <see cref="Fact"/> the series ends (assetDate only; task 405al): a patent's term is 20 years from its filing date. Null when the
    /// fact itself is the last day. Not positional, so existing constructions need no change.
    /// </summary>
    public ParametersPeriod? Period { get; init; }
}

/// <summary>Parameter 6: grace after the due offset, counted as <see cref="ParametersCycleSchedule.GraceAndWindowFrom"/> says.</summary>
/// <param name="Period">Grace length.</param>
/// <param name="AsTier">True when the grace end is its own Task (a second tier); false when it is only the period's grace end date.</param>
public sealed record ParametersCycleGrace(ParametersPeriod Period, bool AsTier);

/// <summary>Parameter 9: the roll of due, grace end and window open. The unrolled date is kept and drives the next cycle (FR-04).</summary>
/// <param name="Mode">Forward, none or backward.</param>
/// <param name="Calendar">The calendar id; null exactly when the mode is none.</param>
public sealed record ParametersCycleRoll(ParametersCycleRollMode Mode, string? Calendar);

/// <summary>Parameter 11: terms that fell due before grant are payable together after grant.</summary>
/// <param name="Mode">One of the four Helios modes.</param>
/// <param name="DueOffset">Due date offset.</param>
/// <param name="TermCount">Number of terms (byTerms only), 1-50; null otherwise.</param>
public sealed record ParametersCycleAccumulatedAtGrant(ParametersCycleAccumulatedMode Mode, ParametersPeriod DueOffset, int? TermCount)
{
    /// <summary>
    /// Which terms the payment takes (toGrantDate only, RV083; task 405am); null when the rule does not say, which reads as
    /// <see cref="ParametersCycleAccumulatedThrough.Grant"/>. Kept as written, so the document's canonical bytes round-trip. Not positional, so existing
    /// constructions need no change.
    /// </summary>
    public ParametersCycleAccumulatedThrough? Through { get; init; }

    /// <summary>
    /// True when the payment's due day moves to the last day of its month (toGrantDate only, RV083; task 405am). It is apart from
    /// <see cref="ParametersCycleSchedule.EndOfMonth"/>, which moves the due dates of the later terms.
    /// </summary>
    public bool EndOfMonth { get; init; }
}

/// <summary>Legacy G8: the rule produces only cycles whose unrolled due date falls in this range (a regime split on the cycle date).</summary>
/// <param name="From">First day, or null (open start).</param>
/// <param name="To">Last day, or null (open end).</param>
public sealed record ParametersCycleDateRange(LocalDate? From, LocalDate? To)
{
    // The synthesized PrintMembers would call LocalDate.ToString(), which depends on the thread culture (RulesPurityTests).
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("From = ").Append(ContentDates.Iso(From)).Append(", To = ").Append(ContentDates.Iso(To));
        return true;
    }
}

/// <summary>One of the 14 Helios CycleSchedule parameters (Helios review 5.4) and the members of <see cref="ParametersCycleSchedule"/> that carry it.</summary>
/// <param name="Number">The parameter's number, 1-14 (14 has two members: 14a and 14b).</param>
/// <param name="Name">What the parameter is.</param>
/// <param name="Members">Property names on <see cref="ParametersCycleSchedule"/>.</param>
public sealed record ParametersCycleParameter(int Number, string Name, IReadOnlyList<string> Members);

/// <summary>
/// The CycleSchedule parameters as typed members (design 6.5, FR-04, Helios review 5.4 parameters 1-14): the recurring obligations
/// of renewals, annuities and maintenance windows. This is the typed form of a rule's <c>cycle</c> object.
/// </summary>
/// <remarks>
/// <para><b>Seam with task 101.</b> A rule document's <c>cycle</c> property can hold this type directly:
/// <see cref="ParametersCycleScheduleLoader.Load(System.Text.Json.JsonElement, string, string)"/> reads the <c>cycle</c> element of the
/// rule JSON that task 101's reader already holds, and reports problems in the same <see cref="ContentDiagnostic"/> form.
/// If task 101 prefers its own cycle type, it maps to this one; the members are one to one with the schema.</para>
/// <para>The full series is computed read-only on demand and only the next period is materialised. The first due date is the base
/// plus <see cref="FirstPeriod"/>; each later one is the previous period's UNROLLED due date plus <see cref="Period"/> (FR-04).</para>
/// </remarks>
/// <param name="PeriodKind">Kind of obligation (contract W3).</param>
/// <param name="Granularity">One series per right, design item or class.</param>
/// <param name="Base">Parameter 1: base date.</param>
/// <param name="FirstTermNumber">Parameter 3: number of the first term, 0-100.</param>
/// <param name="FirstPeriod">Parameter 2: base to the first due date (legacy G10: may differ from the recurrence).</param>
/// <param name="Period">Parameter 4: recurrence; null when <see cref="Instalments"/> is used (exactly one of the two).</param>
/// <param name="Instalments">Parameter 4: irregular series as a table; empty when <see cref="Period"/> is used.</param>
/// <param name="Until">Parameter 5: stop.</param>
/// <param name="Grace">Parameter 6: grace, or null.</param>
/// <param name="WindowOpenBefore">Parameter 7: earliest payable date, before the unrolled due date, or null.</param>
/// <param name="EndOfMonth">Parameter 8: move each due date to the last day of its month.</param>
/// <param name="Roll">Parameter 9: roll.</param>
/// <param name="StartStageCodes">Parameter 10: the series starts only once the right is at one of these stages (empty: no condition).</param>
/// <param name="AccumulatedAtGrant">Parameter 11: terms accumulated at grant, or null.</param>
/// <param name="TermsPerBlock">Parameter 12: several terms payable together (MX: 5), 2-20, or null.</param>
/// <param name="FeeDependsOn">Parameter 13: facts the fee depends on (empty when none).</param>
/// <param name="InheritPaidTermsFromParent">Parameter 14a: terms paid at the procedural parent count for this right.</param>
/// <param name="PaidOtherChannelBeforeServiceStart">Parameter 14b: terms due before the renewal service start date resolve to "paid by another channel".</param>
/// <param name="AppliesWhenCycleDate">Legacy G8: the range of cycle dates this rule covers, or null.</param>
/// <param name="DueTaskType">Task type of the due-date Task.</param>
/// <param name="InstructionTaskType">Task type of the optional instruction Task, or null.</param>
/// <param name="InstructionLead">Instruction deadline before the unrolled due date, or null.</param>
/// <param name="InstructionCloseMode">Close mode of the instruction Task, or null.</param>
/// <param name="Class">Task class.</param>
/// <param name="Gate">Gate.</param>
/// <param name="CloseMode">Close mode of the due-date Task.</param>
/// <param name="DecisionFlow">Guided decision flow; present exactly when a close mode is decision.</param>
/// <param name="Reminders">Reminder-set code, or null.</param>
public sealed record ParametersCycleSchedule(
    ParametersCyclePeriodKind PeriodKind,
    ParametersCycleGranularity Granularity,
    ParametersCycleBase Base,
    int FirstTermNumber,
    ParametersPeriod FirstPeriod,
    ParametersPeriod? Period,
    IReadOnlyList<ParametersCycleInstalment> Instalments,
    ParametersCycleUntil Until,
    ParametersCycleGrace? Grace,
    ParametersPeriod? WindowOpenBefore,
    bool EndOfMonth,
    ParametersCycleRoll Roll,
    IReadOnlyList<string> StartStageCodes,
    ParametersCycleAccumulatedAtGrant? AccumulatedAtGrant,
    int? TermsPerBlock,
    IReadOnlyList<ParametersCycleFeeFactor> FeeDependsOn,
    bool InheritPaidTermsFromParent,
    bool PaidOtherChannelBeforeServiceStart,
    ParametersCycleDateRange? AppliesWhenCycleDate,
    string DueTaskType,
    string? InstructionTaskType,
    ParametersPeriod? InstructionLead,
    ContentCloseMode? InstructionCloseMode,
    ContentTaskClass Class,
    ContentGate Gate,
    ContentCloseMode CloseMode,
    string? DecisionFlow,
    string? Reminders)
{
    /// <summary>
    /// Where the grace end (parameter 6) and the window opening (parameter 7) count from (review R4c-3); null when the cycle does not
    /// say, which reads as <see cref="ParametersCycleDateOrigin.Anchor"/>. Kept as written (null stays null) so the document's canonical
    /// bytes round-trip. Not positional, so existing constructions need no change. Not one of the 14 Helios parameters: a refinement of
    /// parameters 6 and 7.
    /// </summary>
    public ParametersCycleDateOrigin? GraceAndWindowFrom { get; init; }

    /// <summary>
    /// The asset date fact the first term is decided by (task 405al): the series starts with the first term whose anniversary, the base plus its offset before any
    /// month-end move or roll, is on or after that date, and never below <see cref="FirstTermNumber"/>. The terms before it are no part of the series; the
    /// stop (parameter 5) is that of the whole one, so the last term stays the same. Null: the series starts with <see cref="FirstTermNumber"/>. A national part of
    /// a European patent owes its first fee this way (the grant decides the year), and what was paid at the EPO is not asked: it never stands beside
    /// <see cref="InheritPaidTermsFromParent"/>, nor beside <see cref="AccumulatedAtGrant"/> (RV080). Not positional, so existing constructions need no change. Not one of the 14 Helios parameters.
    /// </summary>
    public string? FirstTermOnOrAfter { get; init; }

    /// <summary>
    /// Task 421: which role fills each assignee slot of the cycle's Tasks (the due-date Task and the instruction Task alike), or null when
    /// the rule maps no slot. Not positional, so existing constructions need no change. Not one of the 14 Helios parameters.
    /// </summary>
    public RuleTaskAssignees? Assignees { get; init; }

    /// <summary>The 14 Helios parameters and the typed members that carry each (notes/schema-v1.md section 4). A test checks every name exists.</summary>
    public static IReadOnlyList<ParametersCycleParameter> HeliosParameters { get; } =
    [
        new(1, "base date (first non-empty, minus one day)", [nameof(Base)]),
        new(2, "first instance offset", [nameof(FirstPeriod)]),
        new(3, "number of the first term", [nameof(FirstTermNumber)]),
        new(4, "recurrence (a period, or an instalment table)", [nameof(Period), nameof(Instalments)]),
        new(5, "stop", [nameof(Until)]),
        new(6, "grace length, grace as a second tier", [nameof(Grace)]),
        new(7, "window-open offset", [nameof(WindowOpenBefore)]),
        new(8, "end of month", [nameof(EndOfMonth)]),
        new(9, "roll (the unrolled date drives the next cycle)", [nameof(Roll)]),
        new(10, "start condition by stage", [nameof(StartStageCodes)]),
        new(11, "accumulated at grant", [nameof(AccumulatedAtGrant)]),
        new(12, "blocks of terms", [nameof(TermsPerBlock)]),
        new(13, "fee depends on", [nameof(FeeDependsOn)]),
        new(14, "parent inheritance; paid by another channel before service start", [nameof(InheritPaidTermsFromParent), nameof(PaidOtherChannelBeforeServiceStart)]),
    ];
}
