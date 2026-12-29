using NodaTime;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Evaluation;

/// <summary>The known dates of a block member, for <c>memberDate</c> references.</summary>
internal sealed class MemberDates(LocalDate? computedDue, LocalDate? dueDate, LocalDate? completionDate, string? leftOutOfBlock = null)
{
    /// <summary>The block id when the member is a Task a person left out: a date read from it is traced as such. Null for a member of the docket.</summary>
    internal string? LeftOutOfBlock { get; } = leftOutOfBlock;

    internal LocalDate? ComputedDue { get; } = computedDue;

    internal LocalDate? DueDate { get; } = dueDate;

    internal LocalDate? CompletionDate { get; } = completionDate;
}

/// <summary>What a formula may read: the rule run, the facts reader of this derivation, the base date and the block's member dates.</summary>
internal sealed class FormulaScope
{
    internal required RuleRun Run { get; init; }

    internal required FactReader Facts { get; init; }

    /// <summary>The date an <c>actionBaseDate</c> reference reads; null when it is not known (a remedy of a block whose base date the host did not give).</summary>
    internal required LocalDate? BaseDate { get; init; }

    /// <summary>The fact name the base date is read as (<c>action.baseDate</c>, or <c>block.baseDate</c> for a remedy on a member).</summary>
    internal required string BaseDateName { get; init; }

    /// <summary>The dates of a member of the block, or null when the member has none yet.</summary>
    internal required Func<string, MemberDates?> Member { get; init; }
}

/// <summary>The result of one formula: the computed and rolled dates with the trace, or why there are none.</summary>
internal sealed class FormulaResult
{
    internal LocalDate? Computed { get; init; }

    internal LocalDate? Due { get; init; }

    internal RollReason? Reason { get; init; }

    internal LocalDate? WindowOpen { get; init; }

    internal IReadOnlyList<DateTraceStep> Trace { get; init; } = [];

    internal IReadOnlyList<string> Missing { get; init; } = [];

    internal string? Defect { get; init; }

    /// <summary>The calendar and version the roll used (<c>USPTO 2027.1</c>); null for no roll.</summary>
    internal string? Calendar { get; init; }

    internal bool Succeeded => Missing.Count == 0 && Defect is null && Due is not null;

    /// <summary>Why there is no date, as a plan diagnostic; null when there is one.</summary>
    internal PlanDiagnostic? Diagnostic(string ruleKey, string? memberKey)
    {
        if (Defect is { } defect)
        {
            return Diagnostics.Defect(defect, ruleKey, memberKey);
        }

        if (Missing.Count > 0)
        {
            return Diagnostics.Missing(Missing, ruleKey, memberKey);
        }

        if (Due is null && Computed is { } computed && Reason?.OutsideCoverageOn is { } outside)
        {
            return Diagnostics.OutsideCoverage(computed, outside, Calendar ?? Reason.CalendarId ?? "(unnamed)", ruleKey, memberKey);
        }

        return Due is null ? Diagnostics.Defect("The formula gave no date.", ruleKey, memberKey) : null;
    }
}

/// <summary>
/// Evaluates a rule formula, a flat ordered step list (rule schema $defs/formula), in the order the rule writes it. Arithmetic is the
/// date library's (<see cref="DateOperators"/>), the roll is <see cref="CalendarView.Roll"/> at the run's as-of instant (NFR-05), and each
/// step is traced with the same operator and argument text as <see cref="DateChain"/>, so <c>TraceStep.Render()</c> reads like the
/// golden corpus. The rule's own date references (asset facts, member dates, links) are resolved here, which <see cref="DateChain"/>'s
/// saved-name operators cannot express.
/// </summary>
/// <remarks>
/// A missing fact stops the formula with the facts named (FR-03); content that cannot be evaluated (an unknown calendar or parameter,
/// a fiction with no entry for the date, an operator R1 does not evaluate) stops it as a content defect. Neither throws.
/// </remarks>
internal static class FormulaEvaluator
{
    private const string OfficeFact = "asset.office.st3Code";
    private const string ReceivedDateFact = "action.receivedDate";

    internal static FormulaResult Evaluate(IReadOnlyList<RuleStep> steps, FormulaScope scope)
    {
        var state = new State();
        try
        {
            foreach (var step in steps)
            {
                if (state.Rolled)
                {
                    throw Stop.Content("A step follows the roll; the roll is the last step of a formula.");
                }

                Apply(step, scope, state);
            }

            if (!state.Rolled)
            {
                throw Stop.Content("The formula has no roll step.");
            }

            return new FormulaResult
            {
                Computed = state.Current,
                Due = state.Due,
                Reason = state.Reason,
                WindowOpen = state.WindowOpen,
                Trace = state.Trace,
                Calendar = state.Calendar,
            };
        }
        catch (Stop stop)
        {
            return new FormulaResult { Computed = state.Current, Trace = state.Trace, Missing = stop.Missing, Defect = stop.Defect };
        }
        catch (ArgumentException ex)
        {
            // An inverted window, a period beyond the calendar's range: the content cannot be evaluated as written.
            return new FormulaResult { Computed = state.Current, Trace = state.Trace, Defect = "The formula cannot be evaluated: " + ex.Message };
        }
    }

    private static void Apply(RuleStep step, FormulaScope scope, State state)
    {
        if (step is not AnchorStep && state.Anchor is null)
        {
            throw Stop.Content("A formula starts with its anchor.");
        }

        switch (step)
        {
            case AnchorStep anchor:
                if (state.Anchor is not null)
                {
                    throw Stop.Content("A formula has one anchor.");
                }

                var reference = Resolve(anchor, scope);
                if (reference.Date is not { } start)
                {
                    state.Trace.Add(new DateTraceStep(DateTraceStep.AnchorOperator, string.Join("|", reference.Requested), null, null));
                    throw Stop.MissingFacts(reference.Requested);
                }

                state.Anchor = start;
                state.Current = start;
                state.Trace.Add(new DateTraceStep(DateTraceStep.AnchorOperator, reference.Source, null, start));
                break;

            case PlusStep plus:
                Offset(state, "plus", Period(plus.Period, plus.Param, scope), add: true);
                break;

            case MinusStep minus:
                Offset(state, "minus", Period(minus.Period, minus.Param, scope), add: false);
                break;

            case GraceAfterStep grace:
                var gracePeriod = Period(grace.Period, grace.Param, scope);
                Set(state, "graceAfter", gracePeriod.ToString(), DateOperators.GraceAfter(state.Current!.Value, gracePeriod));
                break;

            case ShiftDaysStep shift:
                Set(state, "shiftDays", Diagnostics.Number(shift.Days), DateOperators.ShiftDays(state.Current!.Value, shift.Days));
                break;

            case EndOfMonthStep:
                Set(state, "endOfMonth", null, DateOperators.EndOfMonth(state.Current!.Value));
                break;

            case AnniversaryStep:
                // The rule form (of, strict, leapDay) names no year count, and R1 defines no reading of it (the golden corpus's anniversary
                // takes a year count). Not guessed: reported for the owner (task 107 notes).
                throw Stop.Content("The anniversary step (of, strict, leapDay) has no defined evaluation in R1.");

            case RuleBoundStep bound:
                Bound(bound, scope, state);
                break;

            case WindowStep window:
                Window(window, scope, state);
                break;

            case NotificationFictionStep fiction:
                Fiction(fiction, scope, state);
                break;

            case RollStep roll:
                Roll(roll, scope, state);
                break;

            default:
                throw Stop.Content("The operator '" + step.Op + "' is reserved and is not evaluated in R1.");
        }
    }

    private static void Offset(State state, string op, DatePeriod period, bool add) =>
        Set(state, op, period.ToString(), add ? DateOperators.Plus(state.Current!.Value, period) : DateOperators.Minus(state.Current!.Value, period));

    private static void Set(State state, string op, string? argument, LocalDate value)
    {
        state.Current = value;
        state.WindowOpen = null;
        state.Trace.Add(new DateTraceStep(op, argument, null, value));
    }

    private static DatePeriod Period(string? period, string? param, FormulaScope scope)
    {
        if (period is not null && param is null)
        {
            return DatePeriod.TryParse(period, out var parsed) ? parsed : throw Stop.Content("The period '" + period + "' cannot be read.");
        }

        if (param is not null && period is null)
        {
            return Parameter(param, scope);
        }

        throw Stop.Content("An offset takes a period or a parameter, not both and not neither.");
    }

    /// <summary>A period parameter: the value in force for the right's office on the governing date, else the ANY value (task 102).</summary>
    private static DatePeriod Parameter(string code, FormulaScope scope)
    {
        var definitions = scope.Run.Context.Parameters.Select(set => set.FindParameter(code)).OfType<ParametersDefinition>().ToList();
        if (definitions.Count != 1)
        {
            throw Stop.Content(definitions.Count == 0
                ? "The parameter " + code + " is not defined in the release."
                : "The parameter " + code + " is defined in more than one parameter set.");
        }

        if (!scope.Facts.TryRead(OfficeFact, out var office) || office.Kind == FactKind.Null)
        {
            throw Stop.MissingFacts([OfficeFact]);
        }

        if (office.Text is not { } officeCode)
        {
            throw Stop.Content("The fact " + OfficeFact + " is not a code.");
        }

        var value = definitions[0].Resolve(officeCode, scope.Run.GoverningDate)
            ?? throw Stop.Content("The parameter " + code + " has no value for office " + officeCode + " or ANY on " + Diagnostics.Iso(scope.Run.GoverningDate) + ".");
        if (value.Value is not ParametersPeriodValue periodValue)
        {
            throw Stop.Content("The parameter " + code + " is not a period.");
        }

        var text = periodValue.Value.Text;
        scope.Facts.Record("param." + code, text + " (" + value.Office + ")");
        return DatePeriod.TryParse(text, out var parsed) ? parsed : throw Stop.Content("The parameter " + code + " value '" + text + "' cannot be read.");
    }

    private static void Bound(RuleBoundStep bound, FormulaScope scope, State state)
    {
        var reference = Resolve(bound, scope);
        var current = state.Current!.Value;
        var op = bound.Op;
        if (reference.Date is not { } boundDate)
        {
            if (bound.WhenNull == RuleWhenNull.CannotEvaluate)
            {
                throw Stop.MissingFacts(reference.Requested);
            }

            // whenNull ignore: the bound is not known yet, so the date so far stands.
            Set(state, op, reference.Source + " (no date, ignored)", current);
            return;
        }

        var argumentSource = reference.Source;
        if (bound.Sign is { } sign)
        {
            var period = Period(bound.Period, bound.Param, scope);
            boundDate = sign == RuleSign.Plus ? DateOperators.Plus(boundDate, period) : DateOperators.Minus(boundDate, period);
            argumentSource += (sign == RuleSign.Plus ? "+" : "-") + period;
        }
        else if (bound.Period is not null || bound.Param is not null)
        {
            throw Stop.Content("A bound with an offset names its sign.");
        }

        var value = bound switch
        {
            EarliestOfStep => DateOperators.EarliestOf([current, boundDate]),
            LatestOfStep => DateOperators.LatestOf([current, boundDate]),
            _ => DateOperators.Cap(current, boundDate),
        };
        Set(state, op, bound is CapStep ? argumentSource : "value," + argumentSource, value);
    }

    private static void Window(WindowStep window, FormulaScope scope, State state)
    {
        var period = Period(window.Period, window.Param, scope);
        var from = window.From == RuleWindowFrom.Anchor ? state.Anchor!.Value : state.Current!.Value;
        var open = window.Sign == RuleSign.Plus ? DateOperators.Plus(from, period) : DateOperators.Minus(from, period);
        var close = state.Current!.Value;
        var range = DateOperators.Window(open, close);
        var argument = (window.Sign == RuleSign.Plus ? "+" : "-") + period + " from " + (window.From == RuleWindowFrom.Anchor ? "anchor" : "value");
        state.Trace.Add(new DateTraceStep("window", argument, null, range.Close));
        state.WindowOpen = range.Open;
    }

    /// <summary>
    /// A notification fiction of a calendar (task 104). The document date is the formula's anchor date (the date of the communication
    /// the period runs from); an excess-extension entry also reads the receipt date, fact <c>action.receivedDate</c>. The step runs
    /// where the rule puts it (task 107 working decision on OQ-104-1).
    /// </summary>
    private static void Fiction(NotificationFictionStep step, FormulaScope scope, State state)
    {
        var calendar = scope.Run.Context.Calendars?.Find(step.Calendar)
            ?? throw Stop.Content("The calendar " + step.Calendar + " of the notification fiction " + step.Fiction + " is not in the release.");
        var document = state.Anchor!.Value;
        var entry = calendar.FindNotificationFiction(step.Fiction, document)
            ?? throw Stop.Content("Calendar " + calendar.CalendarId + " has no notification fiction " + step.Fiction + " in force for a document dated " + Diagnostics.Iso(document) + ".");

        int added;
        LocalDate? received = null;
        int? daysAfter = null;
        if (entry.Kind == NotificationFictionKind.DocumentDatePlusDays)
        {
            added = entry.Days ?? throw Stop.Content("The fiction " + step.Fiction + " has no days.");
        }
        else
        {
            if (!scope.Facts.TryRead(ReceivedDateFact, out var receipt) || receipt.Kind == FactKind.Null)
            {
                state.Trace.Add(new DateTraceStep(DateTraceStep.NotificationFictionOperator, step.Fiction + " " + ReceivedDateFact, null, null));
                throw Stop.MissingFacts([ReceivedDateFact]);
            }

            if (receipt.Date is not { } receiptDate)
            {
                throw Stop.Content("The fact " + ReceivedDateFact + " is not a date.");
            }

            received = receiptDate;
            daysAfter = NodaTime.Period.DaysBetween(document, receiptDate);
            added = Math.Max(0, daysAfter.Value - (entry.ThresholdDays ?? throw Stop.Content("The fiction " + step.Fiction + " has no threshold.")));
        }

        var value = state.Current!.Value.PlusDays(added);
        var detail = new NotificationFictionTrace(calendar.CalendarId, entry, document, received, daysAfter, added);
        state.Current = value;
        state.WindowOpen = null;
        state.Trace.Add(new DateTraceStep(DateTraceStep.NotificationFictionOperator, step.Fiction, null, value, detail, null));
    }

    private static void Roll(RollStep roll, FormulaScope scope, State state)
    {
        var current = state.Current!.Value;
        state.Rolled = true;
        if (roll.Mode == RuleRollMode.None)
        {
            state.Due = current;
            state.Reason = RollReason.NotRolled;
            return;
        }

        if (roll.Calendar is not { } calendarId)
        {
            throw Stop.Content("A forward or backward roll names its calendar.");
        }

        var set = scope.Run.Context.Calendars;
        if (set?.Find(calendarId) is null)
        {
            throw Stop.Content("The calendar " + calendarId + " is not in the release.");
        }

        var view = set.AsOf(calendarId, scope.Run.Context.CalendarKnownAt);
        var result = view.Roll(current, roll.Mode);
        state.Calendar = view.Calendar.CalendarId + " " + view.Calendar.CalendarVersion;
        state.Reason = result.Reason;
        state.Due = result.Rolled;
        if (result.Reason.Moved || result.Reason.OutsideCoverageOn is not null)
        {
            state.Trace.Add(new DateTraceStep(DateTraceStep.RollOperator, roll.Mode == RuleRollMode.Forward ? "forward" : "backward", null, result.Rolled, null, result.Reason));
        }
    }

    /// <summary>A date reference (rule schema $defs/dateRef): its date, or null when it has none, and the facts it asked for.</summary>
    private static Reference Resolve(RuleDateRefStep reference, FormulaScope scope)
    {
        switch (reference.Kind)
        {
            case RuleDateRefKind.ActionBaseDate:
                if (scope.BaseDate is not { } baseDate)
                {
                    return new Reference(null, scope.BaseDateName, [scope.BaseDateName]);
                }

                scope.Facts.Record(scope.BaseDateName, Diagnostics.Iso(baseDate));
                return new Reference(baseDate, scope.BaseDateName, [scope.BaseDateName]);

            case RuleDateRefKind.AssetDate:
                var fact = reference.Fact ?? throw Stop.Content("An assetDate reference names its fact.");
                return new Reference(DateFact(fact, scope), fact, [fact]);

            case RuleDateRefKind.FirstNonEmpty:
                var first = reference.Fact ?? throw Stop.Content("A firstNonEmpty reference names its fact.");
                var orElse = reference.OrElse ?? throw Stop.Content("A firstNonEmpty reference names its orElse fact.");
                if (DateFact(first, scope) is { } firstDate)
                {
                    return new Reference(firstDate, first, [first, orElse]);
                }

                return new Reference(DateFact(orElse, scope), orElse, [first, orElse]);

            case RuleDateRefKind.MemberDate:
                return MemberDate(reference, scope);

            case RuleDateRefKind.LinkDate:
                var linkType = reference.LinkTypeCode ?? throw Stop.Content("A linkDate reference names its link type.");
                var name = "asset.links." + linkType;
                var links = scope.Run.Context.Facts.Links.Where(link => string.Equals(link.LinkTypeCode, linkType, StringComparison.Ordinal)).ToList();
                if (links.Any(link => link.Date is null))
                {
                    // A link of the type with no date could be the earliest (or the latest): selecting among the dated ones would give a
                    // date that may be wrong, so the reference is missing, whatever whenNull says (review R3b-4).
                    scope.Facts.Record(name, null);
                    throw Stop.MissingFacts([name]);
                }

                var dates = links.Select(link => link.Date!.Value).ToList();
                LocalDate? selected = dates.Count == 0 ? null
                    : reference.Select == RuleLinkSelect.Latest ? DateOperators.LatestOf(dates) : DateOperators.EarliestOf(dates);
                scope.Facts.Record(name, selected is { } linkDate ? Diagnostics.Iso(linkDate) : null);
                return new Reference(selected, name, [name]);

            case RuleDateRefKind.RuleOutput:
                throw Stop.Content("A ruleOutput reference reads another rule's output, which R1 does not evaluate (R2).");

            default:
                throw Stop.Content("The reference kind actionFactDate is reserved and is not evaluated in R1.");
        }
    }

    private static Reference MemberDate(RuleDateRefStep reference, FormulaScope scope)
    {
        var member = reference.Member ?? throw Stop.Content("A memberDate reference names its member.");
        string which;
        Func<MemberDates, LocalDate?> pick;
        switch (reference.Date)
        {
            case RuleMemberDateKind.Completion:
                which = "completion";
                pick = dates => dates.CompletionDate;
                break;

            case RuleMemberDateKind.Due when reference.Basis == RuleDateBasis.Computed:
                which = "due.computed";
                pick = dates => dates.ComputedDue;
                break;

            case RuleMemberDateKind.Due when reference.Basis == RuleDateBasis.Rolled:
                which = "due.rolled";
                pick = dates => dates.DueDate;
                break;

            default:
                throw Stop.Content("A memberDate reference names the date (due or completion) and, for a due date, its basis.");
        }

        var name = "member." + member + "." + which;
        var dates = scope.Member(member);
        var date = dates is null ? null : pick(dates);
        if (date is { } known)
        {
            scope.Facts.Record(name, Diagnostics.Iso(known));
            if (dates!.LeftOutOfBlock is { } blockId)
            {
                scope.Facts.RecordLeftOut(blockId, member);
            }
        }

        return new Reference(date, name, [name]);
    }

    /// <summary>A date fact: its date, or null when it is null. Absent from the snapshot: missing.</summary>
    private static LocalDate? DateFact(string fact, FormulaScope scope)
    {
        if (!scope.Facts.TryRead(fact, out var value))
        {
            throw Stop.MissingFacts([fact]);
        }

        return value.Kind switch
        {
            FactKind.Null => null,
            FactKind.Date => value.Date,
            _ => throw Stop.Content("The fact " + fact + " is not a date."),
        };
    }

    // A class, not a record: a record's PrintMembers would format the date with the thread culture (RulesPurityTests).
    private sealed class Reference(LocalDate? date, string source, IReadOnlyList<string> requested)
    {
        internal LocalDate? Date { get; } = date;

        internal string Source { get; } = source;

        internal IReadOnlyList<string> Requested { get; } = requested;
    }

    private sealed class State
    {
        internal LocalDate? Anchor { get; set; }

        internal LocalDate? Current { get; set; }

        internal LocalDate? WindowOpen { get; set; }

        internal bool Rolled { get; set; }

        internal LocalDate? Due { get; set; }

        internal RollReason? Reason { get; set; }

        internal string? Calendar { get; set; }

        internal List<DateTraceStep> Trace { get; } = [];
    }

    // Internal control flow of one formula; never leaves Evaluate.
    private sealed class Stop : Exception
    {
        private Stop(IReadOnlyList<string> missing, string? defect)
            : base(defect ?? "missing facts")
        {
            Missing = missing;
            Defect = defect;
        }

        internal IReadOnlyList<string> Missing { get; }

        internal string? Defect { get; }

        internal static Stop MissingFacts(IReadOnlyList<string> facts) => new(facts.Distinct(StringComparer.Ordinal).ToList(), null);

        internal static Stop Content(string message) => new([], message);
    }
}
