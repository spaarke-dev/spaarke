using System.Text;
using System.Text.Json.Serialization;
using NodaTime;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Plans;

/// <summary>The Action that triggered a run, as the plan names it.</summary>
public sealed record PlanSource
{
    /// <summary>The id of the Action as the host knows it. Opaque to the core; hashed into every intent id.</summary>
    public required string ActionId { get; init; }

    /// <summary>The Action type code (<c>US.PAT.OA.NONFINAL.MAILED</c>).</summary>
    public required string ActionTypeCode { get; init; }
}

/// <summary>What a <see cref="PlanDiagnostic"/> reports. Closed.</summary>
/// <remarks>
/// <see cref="MissingFact"/>, <see cref="HitPolicyConflict"/>, <see cref="OutsideCalendarCoverage"/>, <see cref="ContentDefect"/>,
/// <see cref="ReinstatementNotTrusted"/>, <see cref="ReinstatementDesignItems"/> and <see cref="FirstApplicationTypeNotCounted"/> mean "could
/// not plan, review this": a host shows them for review. One <see cref="ContentDefect"/> stands beside a planned period: see there.
/// <see cref="RenewalPeriodPassedOver"/> is for review too, whatever else the plan holds. Every other kind means "decided, nothing is planned" and is informational: a host
/// must not treat it as a review item or as blocking (review R4c-7, tasks 405c and 405k).
/// </remarks>
public enum PlanDiagnosticKind
{
    /// <summary>A fact the rule needs is missing: "cannot evaluate", naming it, with no intent and no default (FR-03).</summary>
    MissingFact,

    /// <summary>A Unique hit policy matched more than one rule: a conflict, with no intents (FR-03).</summary>
    HitPolicyConflict,

    /// <summary>
    /// The roll had to judge a day outside the calendar's coverage: the computed date is known, there is no due date, and nothing is
    /// guessed (FR-02; task 104 <c>DateOutcome.OutsideCalendarCoverage</c>). Surfaced for review; no intent.
    /// </summary>
    OutsideCalendarCoverage,

    /// <summary>
    /// The rule content cannot be evaluated as written (an unknown calendar or parameter, a fiction with no entry for the date, an
    /// operator or anchor not evaluated in R1, two versions in force on one date). A content defect, reported, never a crash (task 104
    /// hand-off); no intent. Also a fact that is not what the rule reads. One case is planned all the same (task 405f): the standing instruction of
    /// a renewal period holds a code the engine does not know. The period is planned as for ASK, and the diagnostic, with the member key of the
    /// period's <c>RaiseRenewal</c> intent, asks for the code to be corrected. So read "nothing was planned" from the intents, never from this kind.
    /// </summary>
    ContentDefect,

    /// <summary>
    /// Informational, not for review and not blocking: a CycleSchedule rule was triggered by its start Action while the right was at a
    /// stage outside the rule's start stages, so the series did not start and nothing is planned for it (parameter 10; review R4c-7,
    /// G207-15). Carries the rule, the start Action type, the right's stage and the start stages
    /// (<see cref="PlanDiagnostic.ActionTypeCode"/>, <see cref="PlanDiagnostic.StageCode"/>,
    /// <see cref="PlanDiagnostic.StartStageCodes"/>), so a reader can see why. Used only for a start refused by its stage gate.
    /// </summary>
    NotStarted,

    /// <summary>
    /// Informational, not for review and not blocking: the right's renewal scope (<c>asset.renewalScope.code</c>) is off, or a code the engine
    /// does not know (treated as off, and named in the message), so a CycleSchedule rule plans nothing for it (task 405c). Carries the rule.
    /// </summary>
    ScopeOff,

    /// <summary>
    /// Informational, not for review and not blocking: the latest renewal period of the right was abandoned or not paid (or the Action reports the
    /// abandonment), so a CycleSchedule rule plans no next period (contract 1.3.0 section 3.4 step 7; task 405k). Carries the rule.
    /// </summary>
    Abandoned,

    /// <summary>
    /// Informational, not for review and not blocking: a CycleSchedule rule has no period left to plan, because every period of its series is
    /// recorded or past (task 405k). Carries the rule.
    /// </summary>
    SeriesComplete,

    /// <summary>
    /// Informational, not for review and not blocking: the period a CycleSchedule rule would plan is due outside the range of cycle dates the
    /// rule covers (<c>appliesWhenCycleDate</c>), so another rule covers it (task 405k). Carries the rule.
    /// </summary>
    OutsideRuleRange,

    /// <summary>
    /// Informational, not for review and not blocking: the Action triggers a CycleSchedule rule that does not apply to the right (its scope, a
    /// test, or no version in force), and no other CycleSchedule rule it triggers applies either (task 405k). Carries the rule. Not reported
    /// while another one applies: that rule's result is the answer. <see cref="Evaluation.Cycles.ExpectedRenewal"/> answers per slot.
    /// </summary>
    RuleNotMatched,

    /// <summary>
    /// For review: the right's latest reinstatement is not trusted, so a CycleSchedule rule cannot say which of its periods count and plans nothing
    /// (IP fact contract 1.9.0; task 405d). Carries the rule.
    /// </summary>
    ReinstatementNotTrusted,

    /// <summary>
    /// For review: the right was reinstated while it had renewal rows of a design item. A CycleSchedule rule plans one series per right, so it plans nothing
    /// (task 405d). Carries the rule.
    /// </summary>
    ReinstatementDesignItems,

    /// <summary>
    /// For review: the right's first application (<c>asset.parentChain.firstApplication</c>) is known and is of a type a CycleSchedule rule does not count from. An
    /// earlier application may not be recorded, so the rule plans nothing (task 405al). Carries the rule. Not said while another rule of the slot applies.
    /// </summary>
    FirstApplicationTypeNotCounted,

    /// <summary>
    /// For review: a renewal period of the right has no record, and the plan does not raise it, because it can no longer be paid or a later period is open (task
    /// 405al). One for each period, with its member key (<c>period:{N}</c>), of a rule that decides the first period of a right by a date
    /// (<c>firstTermOnOrAfter</c>). It stands beside a planned period, a complete series or a period outside the rule's range, and is never the reason nothing is planned.
    /// </summary>
    RenewalPeriodPassedOver,

    /// <summary>
    /// Informational, not for review and not blocking: the Action would have added a Task to a block, but the block is not open and a person left out a
    /// Task of it when recording an earlier Action (<see cref="Evaluation.EvaluationContext.LeftOut"/>), so nobody can say whether the block still runs. One for
    /// each such Task, with its rule and member key and with no message. It stands beside the plan and is never the reason a rule planned nothing.
    /// </summary>
    LeftOutByPerson,
}

/// <summary>
/// A reason the run produced no intent, or fewer than expected. Reported in the plan, never thrown (FR-03). Which kinds a host shows for
/// review and which are information only is stated on <see cref="PlanDiagnosticKind"/>.
/// </summary>
public sealed record PlanDiagnostic
{
    /// <summary>What happened.</summary>
    public required PlanDiagnosticKind Kind { get; init; }

    /// <summary>A short explanation, in English, for a log or a preview. Empty for <see cref="PlanDiagnosticKind.LeftOutByPerson"/>, and for no other kind.</summary>
    public required string Message { get; init; }

    /// <summary>The rule concerned, when one is.</summary>
    public string? RuleKey { get; init; }

    /// <summary>The member concerned, when one is.</summary>
    public string? MemberKey { get; init; }

    /// <summary>The missing facts, in the order they were asked for. At least one for <see cref="PlanDiagnosticKind.MissingFact"/>.</summary>
    public required IReadOnlyList<string> MissingFacts { get; init; }

    /// <summary>The start Action type code. Set for <see cref="PlanDiagnosticKind.NotStarted"/> only; absent otherwise.</summary>
    public string? ActionTypeCode { get; init; }

    /// <summary>The right's stage when the start was refused. Set for <see cref="PlanDiagnosticKind.NotStarted"/> only; absent otherwise.</summary>
    public string? StageCode { get; init; }

    /// <summary>
    /// The stages the rule starts at, in the rule's order. Set (at least one) for <see cref="PlanDiagnosticKind.NotStarted"/> only;
    /// absent otherwise.
    /// </summary>
    public IReadOnlyList<string>? StartStageCodes { get; init; }

    /// <summary>
    /// False for a kind that only stands beside the plan (<see cref="PlanDiagnosticKind.RenewalPeriodPassedOver"/>, <see cref="PlanDiagnosticKind.LeftOutByPerson"/>): never read it as the reason a rule planned nothing, or
    /// as a rule that did not finish planning. A method, so that it is no part of the stored plan.
    /// </summary>
    public bool IsAboutTheOutcome() => Kind is not (PlanDiagnosticKind.RenewalPeriodPassedOver or PlanDiagnosticKind.LeftOutByPerson);
}

/// <summary>
/// A renewal period that a rule passed over, because its last payable day was before the day the plan judges by, or that lies before
/// the open period and nobody can say so (<see cref="LastPayableDay"/> is null): of a reinstated right (task 405d), and of any right when the rule decides its
/// first period by a date (<c>firstTermOnOrAfter</c>, task 405al). A class: no culture-sensitive PrintMembers.
/// </summary>
/// <remarks>
/// <para><b>A rule with <c>firstTermOnOrAfter</c></b> lists every period from the right's first one to the planned one that has no record; without a reinstatement the
/// day the plan judges by is its as-of date. Beside an open period it also lists one that can still be paid: its <see cref="LastPayableDay"/> is on or after that
/// day. Each has a <see cref="PlanDiagnosticKind.RenewalPeriodPassedOver"/> diagnostic in the plan.</para>
/// <para><b>The day the plan judges by</b>, for a reinstated right, is the day of the reinstatement; with no open period and nothing of the right recorded above the limit it is the
/// plan's as-of date when that is later. So a period passed over could not be paid any more on that day, which need not mean that it had passed when the right was
/// reinstated. Two rules of one slot can each name the same period: the caller counts a period of a slot once.</para>
/// <para><b>In a series</b> (<c>ExpectedRenewalResult.Series</c>, task 405am) the same type only describes a period: it can have a record, be the expected one or still
/// be payable, and it has no diagnostic. Only the stored rows tell whether it has a record.</para>
/// </remarks>
public sealed class RenewalPeriodPassedOver
{
    /// <summary>The rule that passed it over.</summary>
    public required string RuleKey { get; init; }

    /// <summary>The period's first term.</summary>
    public required int Period { get; init; }

    /// <summary>The last term it covers; the first one for a period of one term.</summary>
    public required int ThroughPeriod { get; init; }

    /// <summary>
    /// The last day it could be paid: its grace end, or its due date without grace, rolled unless <see cref="NotRolled"/>. Before the day the plan judges by, but
    /// for the open period of the remarks. Null when it cannot be worked out: a reader must then not say that the period had passed, nor that it
    /// could still be paid; a person has to look.
    /// </summary>
    public required LocalDate? LastPayableDay { get; init; }

    /// <summary>
    /// True when the calendar does not cover <see cref="LastPayableDay"/>, so that it is the computed day and closed days may have moved the real one. It was
    /// before the day the plan judges by all the same. A sentence for a person must not give this day as the exact last day the fee could be paid.
    /// </summary>
    public bool NotRolled { get; init; }
}

/// <summary>
/// The evaluator's output (FR-03): the intents a rule run decided, in declared order, with the derivation of each, and the reasons
/// it decided nothing where it could not. A pure value: identical inputs give a byte-identical canonical JSON (<see cref="PlanJson"/>).
/// </summary>
/// <remarks>
/// <para>The plan carries no clock reading and no run id. "Evaluated at" is <see cref="AsOf"/>, the date the evaluator was given;
/// the run id and the wall-clock time are the executor's stamps (design 7.3).</para>
/// <para>Record equality compares the lists by reference. Compare plans through <see cref="PlanJson.Canonical"/>.</para>
/// </remarks>
public sealed record OutcomePlan
{
    /// <summary>The plan schema version this code reads and writes.</summary>
    public const string SupportedSchemaVersion = "1.0";

    /// <summary>The plan schema version. Always <see cref="SupportedSchemaVersion"/>.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The Action that triggered the run.</summary>
    public required PlanSource Source { get; init; }

    /// <summary>The as-of date the evaluator was given (the "evaluated at" stamp, as an office-local date).</summary>
    public required LocalDate AsOf { get; init; }

    /// <summary>The release the rules came from, when they came from one.</summary>
    public string? Release { get; init; }

    /// <summary>The engine version that produced the plan (stamp, design 7.3).</summary>
    public required string EngineVersion { get; init; }

    /// <summary>The calendar versions the dates were rolled with (<c>USPTO 2027.1</c>), in the order the evaluator lists them.</summary>
    public required IReadOnlyList<string> CalendarVersions { get; init; }

    /// <summary>The intents in declared order. The executor applies them in this order (design 8.2).</summary>
    public required IReadOnlyList<PlanIntent> Intents { get; init; }

    /// <summary>
    /// Why the run decided nothing, or less, where it could not; and, information only, where a cycle did not start
    /// or has nothing to plan (the informational kinds of <see cref="PlanDiagnosticKind"/>, never for review). In evaluation order, so the same
    /// inputs give the same list.
    /// </summary>
    public required IReadOnlyList<PlanDiagnostic> Diagnostics { get; init; }

    /// <summary>
    /// The renewal periods the rules passed over, in evaluation order: of a reinstated right (task 405d), and of a rule that decides the first period by a date
    /// (task 405al); empty in every other plan. An answer of the
    /// evaluation beside the plan, for its caller only: it is not in the plan's JSON, so a plan that was stored and read again has none.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<RenewalPeriodPassedOver> PassedOver { get; init; } = [];

    /// <summary>
    /// The periods of each renewal series whose first period a date decides, recorded or not (task 405am), for <see cref="Evaluation.Cycles.ExpectedRenewalResult.Series"/>
    /// alone. As <see cref="PassedOver"/> it stands beside the plan and is not in its JSON.
    /// </summary>
    [JsonIgnore]
    internal IReadOnlyList<RenewalPeriodPassedOver> Series { get; init; } = [];

    /// <summary>
    /// Checks the invariants a plan must keep, so a plan that is written or read is one the executor can claim: every intent id is
    /// the id <see cref="IntentId.Compute(string, PlanRuleReference, IntentKind, string)"/> gives for its fields, no id repeats, each
    /// rule reference has a well-formed content hash, the gates and field combinations of each kind are consistent, and every
    /// intent carries a trace.
    /// </summary>
    /// <exception cref="PlanModelException">An invariant is broken; the pointer names the value.</exception>
    public void Validate()
    {
        if (!string.Equals(SchemaVersion, SupportedSchemaVersion, StringComparison.Ordinal))
        {
            throw new PlanModelException("/schemaVersion", "The plan schema version must be '" + SupportedSchemaVersion + "'.");
        }

        RequireText(Source.ActionId, "/source/actionId");
        RequireText(Source.ActionTypeCode, "/source/actionTypeCode");
        RequireText(EngineVersion, "/engineVersion");

        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < Intents.Count; i++)
        {
            var pointer = "/intents/" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var intent = Intents[i];
            ValidateIntent(intent, pointer);

            if (seen.TryGetValue(intent.IntentId, out var first))
            {
                throw new PlanModelException(
                    pointer + "/intentId",
                    "The intent id repeats intent " + first.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + ": two intents of one kind from one rule and version need different member keys.");
            }

            seen.Add(intent.IntentId, i);
        }

        for (var i = 0; i < Diagnostics.Count; i++)
        {
            var pointer = "/diagnostics/" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var diagnostic = Diagnostics[i];
            if (diagnostic.Kind != PlanDiagnosticKind.LeftOutByPerson)
            {
                RequireText(diagnostic.Message, pointer + "/message");
            }
            else if (diagnostic.Message is not "")
            {
                throw new PlanModelException(pointer + "/message", "A LeftOutByPerson diagnostic has an empty message.");
            }

            if (diagnostic.Kind == PlanDiagnosticKind.MissingFact && diagnostic.MissingFacts.Count == 0)
            {
                throw new PlanModelException(pointer + "/missingFacts", "A missing-fact diagnostic names at least one fact.");
            }

            RequireEach(diagnostic.MissingFacts, pointer + "/missingFacts");
            ValidateNotStarted(diagnostic, pointer);
            if (diagnostic.Kind is PlanDiagnosticKind.ScopeOff or PlanDiagnosticKind.Abandoned or PlanDiagnosticKind.SeriesComplete
                or PlanDiagnosticKind.OutsideRuleRange or PlanDiagnosticKind.RuleNotMatched
                or PlanDiagnosticKind.ReinstatementNotTrusted or PlanDiagnosticKind.ReinstatementDesignItems
                or PlanDiagnosticKind.FirstApplicationTypeNotCounted or PlanDiagnosticKind.RenewalPeriodPassedOver or PlanDiagnosticKind.LeftOutByPerson)
            {
                RequireText(diagnostic.RuleKey, pointer + "/ruleKey");
                if (diagnostic.Kind is PlanDiagnosticKind.RenewalPeriodPassedOver or PlanDiagnosticKind.LeftOutByPerson)
                {
                    RequireText(diagnostic.MemberKey, pointer + "/memberKey");
                }

                if (diagnostic.MissingFacts.Count > 0)
                {
                    throw new PlanModelException(pointer + "/missingFacts", "A " + diagnostic.Kind.ToString() + " diagnostic names no missing fact.");
                }
            }
        }

        // Each element, not only the count: a null or blank entry would pass here and be refused by PlanJson.Parse, or render as an
        // empty name in an explanation (Wave 3a review).
        RequireEach(CalendarVersions, "/calendarVersions");
    }

    /// <summary>A not-started diagnostic names its rule, start Action, stage and start stages; no other kind carries the last three.</summary>
    private static void ValidateNotStarted(PlanDiagnostic diagnostic, string pointer)
    {
        if (diagnostic.Kind != PlanDiagnosticKind.NotStarted)
        {
            if (diagnostic.ActionTypeCode is not null || diagnostic.StageCode is not null || diagnostic.StartStageCodes is not null)
            {
                throw new PlanModelException(pointer, "actionTypeCode, stageCode and startStageCodes belong to a NotStarted diagnostic only.");
            }

            return;
        }

        RequireText(diagnostic.RuleKey, pointer + "/ruleKey");
        RequireText(diagnostic.ActionTypeCode, pointer + "/actionTypeCode");
        RequireText(diagnostic.StageCode, pointer + "/stageCode");
        if (diagnostic.StartStageCodes is not { Count: > 0 } stages)
        {
            throw new PlanModelException(pointer + "/startStageCodes", "A NotStarted diagnostic names at least one start stage.");
        }

        RequireEach(stages, pointer + "/startStageCodes");
        if (diagnostic.MissingFacts.Count > 0)
        {
            throw new PlanModelException(pointer + "/missingFacts", "A NotStarted diagnostic names no missing fact.");
        }
    }

    private void ValidateIntent(PlanIntent intent, string pointer)
    {
        var rule = intent.Trace.Rule;
        RequireText(rule.RuleKey, pointer + "/trace/rule/ruleKey");
        if (rule.Version < 1)
        {
            throw new PlanModelException(pointer + "/trace/rule/version", "The rule version is 1 or more.");
        }

        if (!ContentHash.IsWellFormed(rule.ContentHash))
        {
            throw new PlanModelException(pointer + "/trace/rule/contentHash", "The content hash is 'sha256:' and 64 lowercase hex digits.");
        }

        RequireText(intent.MemberKey, pointer + "/memberKey");
        if (!Enum.IsDefined(intent.Gate))
        {
            throw new PlanModelException(pointer + "/gate", "The gate is Auto, Confirm, Draft or Manual.");
        }

        if (intent.Trace.Steps.Count == 0 && intent.Trace.Facts.Count == 0)
        {
            throw new PlanModelException(pointer + "/trace", "A trace names at least one step or one fact.");
        }

        var expected = IntentId.Compute(Source.ActionId, rule, intent.Kind, intent.MemberKey);
        if (!string.Equals(intent.IntentId, expected, StringComparison.Ordinal))
        {
            throw new PlanModelException(
                pointer + "/intentId",
                "The intent id is not the id of its source Action, rule key, rule version, kind and member key (expected " + expected + ").");
        }

        switch (intent)
        {
            case CreateTaskIntent task:
                RequireText(task.TypeCode, pointer + "/typeCode");
                if (task.EventKind == PlanEventKind.Task && task.DueDate is null)
                {
                    throw new PlanModelException(pointer + "/dueDate", "A Task has a due date; with none, the plan reports a diagnostic instead of an intent.");
                }

                if (task.EventKind == PlanEventKind.SystemAction && task.BaseDate is null)
                {
                    throw new PlanModelException(pointer + "/baseDate", "A system Action has a base date.");
                }

                if (task.EventKind != PlanEventKind.Task && task.Assignees is not null)
                {
                    throw new PlanModelException(pointer + "/assignees", "Only a Task maps assignee roles; a system Action is never assigned.");
                }

                if (task.ClosedOutcome is { } closed)
                {
                    if (task.EventKind != PlanEventKind.Task || closed != ContentCompletionOutcome.Abandoned)
                    {
                        throw new PlanModelException(pointer + "/closedOutcome", "Only a Task is created closed, and only as Abandoned: any other outcome closes a Task that was open.");
                    }

                    if (task.Reminders is not null)
                    {
                        throw new PlanModelException(pointer + "/reminders", "A Task created closed has no reminders.");
                    }
                }

                // Task 405c. A closed Task with no mark still loads: the executor, which must choose a side, refuses such a plan.
                if (task.Alternative is { } alternative
                    && (task.EventKind != PlanEventKind.Task || (alternative == PlanAlternative.DoNotPayRecord) != (task.ClosedOutcome is not null)))
                {
                    throw new PlanModelException(pointer + "/alternative", "The do-not-pay record is a Task created closed, and its alternative is open Tasks.");
                }

                break;

            case CloseTaskIntent close:
                if (close.TaskTypes.Count == 0)
                {
                    throw new PlanModelException(pointer + "/taskTypes", "A close names at least one Task type.");
                }

                RequireEach(close.TaskTypes, pointer + "/taskTypes");

                if (close.Disposition == CloseDisposition.Close && close.Outcome is null)
                {
                    throw new PlanModelException(pointer + "/outcome", "A close records an outcome.");
                }

                if (close.Disposition == CloseDisposition.Supersede && close.Outcome is not null)
                {
                    throw new PlanModelException(pointer + "/outcome", "A supersede records no outcome.");
                }

                break;

            case UpdateFieldIntent update:
                RequireText(update.Field, pointer + "/field");
                var isDate = update.ValueKind == RuleValueKind.Date;
                if (isDate && (update.DateValue is null || update.Value is not null))
                {
                    throw new PlanModelException(pointer + "/dateValue", "A date field write carries dateValue and no value.");
                }

                if (!isDate && (update.Value is null || update.DateValue is not null))
                {
                    throw new PlanModelException(pointer + "/value", "A field write that is not a date carries value and no dateValue.");
                }

                break;

            case CreateRecordIntent record:
                RequireText(record.RecordKind, pointer + "/recordKind");
                RequireText(record.Relation, pointer + "/relation");
                break;

            case CreateFamilyMembersIntent family:
                RequireText(family.Purpose, pointer + "/purpose");
                RequireText(family.Relation, pointer + "/relation");
                if (family.Members.Count == 0)
                {
                    throw new PlanModelException(pointer + "/members", "A family has at least one member.");
                }

                var memberKeys = new HashSet<string>(StringComparer.Ordinal);
                for (var m = 0; m < family.Members.Count; m++)
                {
                    var memberPointer = pointer + "/members/" + m.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    RequireText(family.Members[m].MemberKey, memberPointer + "/memberKey");
                    RequireText(family.Members[m].FilingTypeCode, memberPointer + "/filingTypeCode");
                    if (!memberKeys.Add(family.Members[m].MemberKey))
                    {
                        throw new PlanModelException(memberPointer + "/memberKey", "A family member key repeats.");
                    }
                }

                break;

            case NotifyIntent notify:
                RequireText(notify.Template, pointer + "/template");
                RequireText(notify.RecipientRole, pointer + "/recipientRole");
                break;

            case EmailDraftIntent email:
                RequireText(email.Template, pointer + "/template");
                RequireText(email.RecipientRole, pointer + "/recipientRole");
                if (email.Gate is not (ContentGate.Draft or ContentGate.Manual))
                {
                    throw new PlanModelException(pointer + "/gate", "An email is a draft for a person to release: its gate is Draft or Manual, never Auto or Confirm (D-DK-08).");
                }

                break;

            case RaiseRenewalIntent renewal:
                if (renewal.PeriodNumber < 1)
                {
                    throw new PlanModelException(pointer + "/periodNumber", "The period number is 1 or more.");
                }

                if (renewal.ThroughPeriodNumber is { } through && through <= renewal.PeriodNumber)
                {
                    throw new PlanModelException(pointer + "/throughPeriodNumber", "A period that pays several terms ends after its first term; one term has no throughPeriodNumber.");
                }

                if (renewal.PaidOtherChannel == false)
                {
                    throw new PlanModelException(pointer + "/paidOtherChannel", "paidOtherChannel is true or absent.");
                }

                RequireOptionalText(renewal.BasisDateKind, pointer + "/basisDateKind");

                // Task 405f. Absent is a plan stored before the field: it loads as it is, and the evaluator always writes one of the four.
                if (renewal.StandingDecision is { } standing && !RenewalStandingDecision.IsKnown(standing))
                {
                    throw new PlanModelException(pointer + "/standingDecision", "standingDecision is PAY_AUTO, DO_NOT_RENEW, PAID_OTHER_CHANNEL or NONE.");
                }

                break;

            case HoldChangeIntent hold:
                RequireText(hold.Field, pointer + "/field");
                RequireText(hold.NewValue, pointer + "/newValue");
                break;

            default:
                throw new PlanModelException(pointer, "Unknown intent type " + intent.GetType().Name + ".");
        }
    }

    private static void RequireText(string? value, string pointer)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new PlanModelException(pointer, "A value is required.");
        }
    }

    private static void RequireOptionalText(string? value, string pointer)
    {
        if (value is not null)
        {
            RequireText(value, pointer);
        }
    }

    private static void RequireEach(IReadOnlyList<string> values, string pointer)
    {
        for (var i = 0; i < values.Count; i++)
        {
            RequireText(values[i], pointer + "/" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    // The synthesized PrintMembers would call LocalDate.ToString(), which depends on the thread culture (RulesPurityTests).
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("SchemaVersion = ").Append(SchemaVersion)
            .Append(", Source = ").Append(Source)
            .Append(", AsOf = ").Append(RuleDateText.Iso(AsOf))
            .Append(", Release = ").Append(Release)
            .Append(", EngineVersion = ").Append(EngineVersion)
            .Append(", Intents = ").Append(Intents.Count)
            .Append(", Diagnostics = ").Append(Diagnostics.Count);
        return true;
    }
}
