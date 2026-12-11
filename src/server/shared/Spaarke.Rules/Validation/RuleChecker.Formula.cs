using Spaarke.Rules.Model;

namespace Spaarke.Rules.Validation;

// Date formulas (RV03x): the structure of a flat ordered step list. Schema: $defs/formula, step, dateRefRules; ordering is notes/
// schema-v1.md SV-04 and the description of $defs/formula, which hand it to the validator.
internal sealed partial class RuleChecker
{
    private const int MinFormulaSteps = 2;
    private const int MaxFormulaSteps = 12;

    /// <summary>
    /// The place of each operator in a formula (SV-04). Three rules are firm: a deemed-notification fiction comes directly after the
    /// anchor, the one offset (plus or minus) comes before every other adjustment, and roll is last. An excess-extension fiction
    /// (EPC R.126(2) style) extends the period, so it comes after the offset and before roll (<see cref="CheckFictionPlace"/>; task
    /// 107 working decision on OQ-104-1, owner to confirm). The adjustments between them
    /// (shiftDays, endOfMonth, anniversary, graceAfter, window, earliestOf, latestOf, cap) may be in any order: the schema text lists
    /// an order for them, but the 001 example <c>rule.valid.synthetic-operator-coverage.json</c> is valid and breaks it
    /// (anniversary before endOfMonth, window before graceAfter), so a stricter order would reject content the owner accepted
    /// (notes/task-105-validator.md, open question). Reserved operators have no rank.
    /// </summary>
    private static int Rank(RuleStep step) => step switch
    {
        AnchorStep => 0,
        NotificationFictionStep => 1,
        PlusStep or MinusStep => 2,
        RollStep => 4,
        RuleReservedStep => -1,
        _ => 3,
    };

    private void CheckFormula(IReadOnlyList<RuleStep> steps, string pointer)
    {
        if (steps.Count < MinFormulaSteps || steps.Count > MaxFormulaSteps)
        {
            Error(DiagnosticCodes.FormulaShape, pointer, "a formula has " + Num(steps.Count) + " step(s); it needs " + Num(MinFormulaSteps) + " to " + Num(MaxFormulaSteps));
        }

        if (steps.Count > 0 && steps[0] is not AnchorStep && steps[0] is not RuleReservedStep)
        {
            Error(DiagnosticCodes.FormulaShape, Item(pointer, 0), "a formula starts with its anchor; the first step is '" + steps[0].Op + "'", steps[0].Op);
        }

        var rolls = 0;
        var offsets = 0;
        var graces = 0;
        var windows = 0;
        var fictions = 0;
        var endsOfMonth = 0;
        var shifts = 0;
        var lastRank = -1;
        var lastOp = string.Empty;
        var excess = -1;

        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            var stepPointer = Item(pointer, i);

            switch (step)
            {
                case AnchorStep anchor:
                    if (i > 0)
                    {
                        Error(DiagnosticCodes.FormulaShape, stepPointer, "a formula has one anchor, and it is the first step", "anchor");
                    }

                    CheckDateRef(anchor, stepPointer);
                    break;

                case PlusStep plus:
                    Repeat(++offsets, "an offset (plus or minus)", stepPointer, step.Op);
                    CheckOffset(plus.Period, plus.Param, stepPointer, step.Op);
                    break;

                case MinusStep minus:
                    Repeat(++offsets, "an offset (plus or minus)", stepPointer, step.Op);
                    CheckOffset(minus.Period, minus.Param, stepPointer, step.Op);
                    break;

                case GraceAfterStep grace:
                    Repeat(++graces, "graceAfter", stepPointer, step.Op);
                    CheckOffset(grace.Period, grace.Param, stepPointer, step.Op);
                    break;

                case WindowStep window:
                    Repeat(++windows, "window", stepPointer, step.Op);
                    CheckOffset(window.Period, window.Param, stepPointer, step.Op);
                    break;

                case ShiftDaysStep shift:
                    Repeat(++shifts, "shiftDays", stepPointer, step.Op);
                    if (shift.Days == 0 || shift.Days < -31 || shift.Days > 31)
                    {
                        Error(DiagnosticCodes.LimitViolation, Child(stepPointer, "days"), "days is " + Num(shift.Days) + "; shiftDays takes -31 to 31 and not 0");
                    }

                    break;

                case EndOfMonthStep:
                    Repeat(++endsOfMonth, "endOfMonth", stepPointer, step.Op);
                    break;

                case AnniversaryStep anniversary:
                    Matches(anniversary.Of, ContentPatterns.AssetDateFact, Child(stepPointer, "of"), "anniversary 'of'");
                    break;

                case NotificationFictionStep fiction:
                    Repeat(++fictions, "notificationFiction", stepPointer, step.Op);
                    var fictionCodeValid = Matches(fiction.Fiction, ContentPatterns.DottedCode, Child(stepPointer, "fiction"), "fiction");
                    if (CalendarId(fiction.Calendar, Child(stepPointer, "calendar")) && fictionCodeValid)
                    {
                        NotificationFictionRef(fiction, stepPointer);
                    }

                    break;

                case RollStep roll:
                    rolls++;
                    CheckRoll(roll, stepPointer);
                    break;

                case RuleBoundStep bound:
                    CheckBound(bound, stepPointer);
                    break;

                default:
                    // A reserved operator: reported as RV010; it has no structure to check.
                    break;
            }

            // A second anchor is already reported as RV030; it is not also out of order. An excess-extension fiction has its own
            // place, checked after the loop.
            var kind = step is NotificationFictionStep placed ? FictionPlace(placed, stepPointer) : FictionKindPlace.Deemed;
            if (kind == FictionKindPlace.Excess)
            {
                excess = i;
            }

            var rank = (step is AnchorStep && i > 0) || kind != FictionKindPlace.Deemed ? -1 : Rank(step);
            if (rank >= 0)
            {
                if (rank < lastRank)
                {
                    Error(
                        DiagnosticCodes.StepOrder,
                        stepPointer,
                        "'" + step.Op + "' comes after '" + lastOp + "'; the order is the anchor, notificationFiction, the plus or minus offset, the other adjustments, then roll last",
                        step.Op);
                }
                else
                {
                    lastRank = rank;
                    lastOp = step.Op;
                }
            }
        }

        if (excess >= 0)
        {
            CheckFictionPlace(steps, excess, Item(pointer, excess));
        }

        if (rolls != 1)
        {
            Error(DiagnosticCodes.FormulaRollCount, pointer, "a formula has exactly one roll step (use mode none for no roll); this one has " + Num(rolls));
        }
    }

    /// <summary>Where a notification fiction step belongs, from the kind its calendar gives the code over the rule's effective window.</summary>
    private enum FictionKindPlace
    {
        /// <summary>Deemed notified a fixed number of days later, or the kind is not known here: directly after the anchor.</summary>
        Deemed,

        /// <summary>The period is extended by the excess over a threshold: after the offset, before roll.</summary>
        Excess,

        /// <summary>The code changes kind inside the rule's effective window: no one place is right for both (already reported).</summary>
        Mixed,
    }

    /// <summary>
    /// The kind of the fiction over the rule's effective window, read from the calendar set. With no calendar set, or a calendar or code
    /// it does not define (reported elsewhere), the step keeps the deemed place, as before. A code that is deemed for part of the window
    /// and excess for the rest is reported here: the version has to be split at the change date so each version has one order.
    /// </summary>
    private FictionKindPlace FictionPlace(NotificationFictionStep step, string stepPointer)
    {
        if (_ctx.Calendars?.Find(step.Calendar) is not { } calendar)
        {
            return FictionKindPlace.Deemed;
        }

        var from = _doc.Effective.From;
        var to = _doc.Effective.To;
        var kinds = calendar.NotificationFictions
            .Where(f => string.Equals(f.Code, step.Fiction, StringComparison.Ordinal)
                && (to is not { } last || f.EffectiveFrom <= last)
                && (f.EffectiveTo is not { } end || end >= from))
            .Select(f => f.Kind)
            .Distinct()
            .ToList();

        var hasExcess = kinds.Contains(Calendars.NotificationFictionKind.DocumentDateWithExcessExtension);
        if (!hasExcess)
        {
            return FictionKindPlace.Deemed;
        }

        if (kinds.Count == 1)
        {
            return FictionKindPlace.Excess;
        }

        Error(
            DiagnosticCodes.StepOrder,
            stepPointer,
            "fiction '" + step.Fiction + "' of calendar '" + step.Calendar + "' is a deemed-notification fiction for part of the rule's effective window and an excess extension for the rest; the two belong in different places in the formula, so split the version at the date the kind changes",
            step.Op);
        return FictionKindPlace.Mixed;
    }

    /// <summary>An excess-extension fiction comes after the offset (plus or minus) and before roll.</summary>
    private void CheckFictionPlace(IReadOnlyList<RuleStep> steps, int index, string stepPointer)
    {
        for (var j = index + 1; j < steps.Count; j++)
        {
            if (steps[j] is PlusStep or MinusStep)
            {
                Error(
                    DiagnosticCodes.StepOrder,
                    stepPointer,
                    "an excess-extension notificationFiction extends the period, so it comes after the '" + steps[j].Op + "' offset and before roll",
                    steps[index].Op);
                return;
            }
        }

        for (var j = 0; j < index; j++)
        {
            if (steps[j] is RollStep)
            {
                Error(
                    DiagnosticCodes.StepOrder,
                    stepPointer,
                    "an excess-extension notificationFiction comes before roll",
                    steps[index].Op);
                return;
            }
        }
    }

    private void Repeat(int count, string what, string pointer, string op)
    {
        if (count > 1)
        {
            Error(DiagnosticCodes.StepRepeated, pointer, "a formula has at most one " + what + " step", op);
        }
    }

    /// <summary>plus, minus, graceAfter and window take exactly one of a period and a parameter.</summary>
    private void CheckOffset(string? period, string? param, string pointer, string op)
    {
        if (period is null && param is null)
        {
            Error(DiagnosticCodes.OffsetSpecInvalid, pointer, "'" + op + "' needs a 'period' or a 'param'", op);
        }
        else if (period is not null && param is not null)
        {
            Error(DiagnosticCodes.OffsetSpecInvalid, pointer, "'" + op + "' takes a 'period' or a 'param', not both", op);
        }

        CheckOffsetValues(period, param, pointer);
    }

    private void CheckOffsetValues(string? period, string? param, string pointer)
    {
        if (period is not null)
        {
            Matches(period, ContentPatterns.Period, Child(pointer, "period"), "period");
        }

        if (param is not null)
        {
            ParamCode(param, Child(pointer, "param"));
        }
    }

    /// <summary>earliestOf, latestOf and cap: a date reference, whenNull, and an optional signed offset (sign needs an offset and an offset needs a sign).</summary>
    private void CheckBound(RuleBoundStep bound, string pointer)
    {
        CheckDateRef(bound, pointer);
        if (bound.Period is not null && bound.Param is not null)
        {
            Error(DiagnosticCodes.OffsetSpecInvalid, pointer, "'" + bound.Op + "' takes a 'period' or a 'param', not both", bound.Op);
        }
        else if (bound.Sign is not null && bound.Period is null && bound.Param is null)
        {
            Error(DiagnosticCodes.OffsetSpecInvalid, Child(pointer, "sign"), "'" + bound.Op + "' has a 'sign' but no 'period' or 'param'", bound.Op);
        }
        else if (bound.Sign is null && (bound.Period is not null || bound.Param is not null))
        {
            Error(DiagnosticCodes.OffsetSpecInvalid, pointer, "'" + bound.Op + "' has an offset but no 'sign'", bound.Op);
        }

        CheckOffsetValues(bound.Period, bound.Param, pointer);
    }

    private void CheckRoll(RollStep roll, string pointer)
    {
        if (roll.Mode == RuleRollMode.None)
        {
            if (roll.Calendar is not null)
            {
                Error(DiagnosticCodes.RollCalendarMismatch, Child(pointer, "calendar"), "a roll of mode none names no calendar", roll.Calendar);
            }
        }
        else if (roll.Calendar is null)
        {
            Error(DiagnosticCodes.RollCalendarMismatch, Child(pointer, "calendar"), "a forward or backward roll names its calendar");
        }
        else
        {
            CalendarId(roll.Calendar, Child(pointer, "calendar"));
        }
    }

    // ── Date references: the per-kind fields of $defs/dateRefRules ───────────────────────────────────────────────────────

    private void CheckDateRef(RuleDateRefStep step, string pointer)
    {
        if (step.Kind == RuleDateRefKind.ActionFactDate)
        {
            // Reserved (RV011): its fields are not checked.
            return;
        }

        var (required, allowed) = step.Kind switch
        {
            RuleDateRefKind.AssetDate => (new[] { "fact" }, new[] { "fact" }),
            RuleDateRefKind.FirstNonEmpty => (new[] { "fact", "orElse" }, new[] { "fact", "orElse" }),
            RuleDateRefKind.MemberDate => (new[] { "member", "date" }, new[] { "member", "date", "basis" }),
            RuleDateRefKind.LinkDate => (new[] { "linkTypeCode", "select" }, new[] { "linkTypeCode", "select" }),
            RuleDateRefKind.RuleOutput => (new[] { "ruleKey", "member", "basis" }, new[] { "ruleKey", "member", "basis" }),
            _ => (Array.Empty<string>(), Array.Empty<string>()),
        };

        var kind = RuleKindName(step.Kind);
        var present = new (string Name, bool Has)[]
        {
            ("fact", step.Fact is not null),
            ("orElse", step.OrElse is not null),
            ("member", step.Member is not null),
            ("date", step.Date is not null),
            ("basis", step.Basis is not null),
            ("linkTypeCode", step.LinkTypeCode is not null),
            ("select", step.Select is not null),
            ("ruleKey", step.RuleKey is not null),
        };

        foreach (var (name, has) in present)
        {
            if (!has && required.Contains(name, StringComparer.Ordinal))
            {
                Error(DiagnosticCodes.DateRefFieldsInvalid, Child(pointer, name), "a date reference of kind " + kind + " requires '" + name + "'", name);
            }
            else if (has && !allowed.Contains(name, StringComparer.Ordinal))
            {
                Error(DiagnosticCodes.DateRefFieldsInvalid, Child(pointer, name), "a date reference of kind " + kind + " does not take '" + name + "'", name);
            }
        }

        if (step.Kind == RuleDateRefKind.MemberDate && step.Date is { } date)
        {
            // A due date is read as computed or rolled, never defaulted; a completion date has no such choice.
            if (date == RuleMemberDateKind.Due && step.Basis is null)
            {
                Error(DiagnosticCodes.DateRefFieldsInvalid, Child(pointer, "basis"), "a memberDate of a due date states its 'basis' (computed or rolled)", "basis");
            }
            else if (date == RuleMemberDateKind.Completion && step.Basis is not null)
            {
                Error(DiagnosticCodes.DateRefFieldsInvalid, Child(pointer, "basis"), "a memberDate of a completion date takes no 'basis'", "basis");
            }
        }

        if (step.Fact is not null)
        {
            Matches(step.Fact, ContentPatterns.AssetDateFact, Child(pointer, "fact"), "fact");
        }

        if (step.OrElse is not null)
        {
            Matches(step.OrElse, ContentPatterns.AssetDateFact, Child(pointer, "orElse"), "orElse");
        }

        if (step.Member is not null)
        {
            // A ruleOutput names a member of ANOTHER rule: only the key's shape is checked.
            if (step.Kind == RuleDateRefKind.RuleOutput)
            {
                Matches(step.Member, ContentPatterns.MemberKey, Child(pointer, "member"), "member");
            }
            else
            {
                MemberRef(step.Member, Child(pointer, "member"), "member");
            }
        }

        if (step.LinkTypeCode is not null)
        {
            Matches(step.LinkTypeCode, ContentPatterns.Code, Child(pointer, "linkTypeCode"), "linkTypeCode");
        }

        if (step.RuleKey is not null)
        {
            Matches(step.RuleKey, ValidationPatterns.RuleKey, Child(pointer, "ruleKey"), "ruleKey");
        }
    }

    private static string RuleKindName(RuleDateRefKind kind) => kind switch
    {
        RuleDateRefKind.ActionBaseDate => "actionBaseDate",
        RuleDateRefKind.AssetDate => "assetDate",
        RuleDateRefKind.FirstNonEmpty => "firstNonEmpty",
        RuleDateRefKind.MemberDate => "memberDate",
        RuleDateRefKind.LinkDate => "linkDate",
        RuleDateRefKind.RuleOutput => "ruleOutput",
        _ => "actionFactDate",
    };
}
