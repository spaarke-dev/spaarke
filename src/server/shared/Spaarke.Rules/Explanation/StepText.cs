using Spaarke.Rules.Model;

namespace Spaarke.Rules.Explanation;

/// <summary>
/// One template per operator of a rule's date formula (the closed operator set of FR-01, plus the three reserved operators). A step
/// reads as one sentence with no full stop, so a formula reads as a numbered list. Nothing here computes a date: a rule says how a
/// date is worked out, and the derivation trace (<see cref="TraceText"/>) says what it worked out.
/// </summary>
internal static class StepText
{
    internal const string ReservedNote = "reserved in this version: it is not evaluated, and a rule that uses it cannot be applied";

    internal static string Step(RuleStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step switch
        {
            AnchorStep anchor => AnchorSentence(anchor),
            PlusStep plus => "Add " + Offset(plus.Period, plus.Param) + " to the anchor date",
            MinusStep minus => "Subtract " + Offset(minus.Period, minus.Param) + " from the anchor date",
            GraceAfterStep grace => "Add a grace period of " + Offset(grace.Period, grace.Param) + " after the date so far",
            ShiftDaysStep shift => shift.Days < 0
                ? "Move the date " + ExplanationFormat.Plural(-(long)shift.Days, "day", "days") + " earlier"
                : "Move the date " + ExplanationFormat.Plural(shift.Days, "day", "days") + " later",
            EndOfMonthStep => "Move the date to the last day of its month",
            AnniversaryStep anniversary => "Take the anniversary of the asset date " + anniversary.Of
                + " (strict: " + ExplanationFormat.Bool(anniversary.Strict) + "; a 29 February falls on " + LeapDay(anniversary.LeapDay) + ")",
            EarliestOfStep earliest => Bound("Take the earlier of the date so far and ", earliest),
            LatestOfStep latest => Bound("Take the later of the date so far and ", latest),
            CapStep cap => Bound("Cap the date so far at ", cap),
            WindowStep window => WindowSentence(window),
            RollStep roll => RollSentence(roll),
            NotificationFictionStep fiction => "Apply the notification fiction " + fiction.Fiction + " of the " + fiction.Calendar + " calendar",
            ReservedPlusBusinessDaysStep => "Reserved operator plusBusinessDays (" + ReservedNote + ")",
            ReservedNextFixedDateStep => "Reserved operator nextFixedDate (" + ReservedNote + ")",
            ReservedStatedPeriodStep => "Reserved operator statedPeriod (" + ReservedNote + ")",
            _ => throw new ExplanationException("There is no template for the operator type " + step.GetType().Name + "."),
        };
    }

    /// <summary>A formula as a numbered list of steps.</summary>
    internal static IReadOnlyList<string> Formula(IReadOnlyList<RuleStep> formula)
    {
        var lines = new ExplanationLines();
        lines.AddNumbered(formula.Select(Step).ToList());
        return lines.ToList();
    }

    /// <summary>The date a reference stands for (an anchor, or the bound of earliestOf, latestOf and cap).</summary>
    internal static string DateRef(RuleDateRefStep reference) => reference.Kind switch
    {
        RuleDateRefKind.ActionBaseDate => "the base date of the triggering Action",
        RuleDateRefKind.AssetDate => "the asset date " + Missing(reference.Fact),
        RuleDateRefKind.FirstNonEmpty => "the first date present of the asset date " + Missing(reference.Fact) + ", else " + Missing(reference.OrElse),
        RuleDateRefKind.MemberDate => reference.Date switch
        {
            RuleMemberDateKind.Due => "the " + Basis(reference.Basis) + "due date of member " + Missing(reference.Member),
            RuleMemberDateKind.Completion => "the completion date of member " + Missing(reference.Member),
            _ => "the date of member " + Missing(reference.Member),
        },
        RuleDateRefKind.LinkDate => "the " + Select(reference.Select) + "date of related assets linked as " + Missing(reference.LinkTypeCode),
        RuleDateRefKind.RuleOutput => "the " + Basis(reference.Basis) + "date of member " + Missing(reference.Member) + " of rule " + Missing(reference.RuleKey),
        RuleDateRefKind.ActionFactDate => "the reserved anchor kind actionFactDate (" + ReservedNote + ")",
        _ => throw new ExplanationException("The date reference kind is not one of the closed set."),
    };

    private static string AnchorSentence(AnchorStep anchor) => "Start from " + DateRef(anchor);

    private static string Bound(string prefix, RuleBoundStep bound)
    {
        var text = prefix + DateRef(bound);
        if (bound.Period is not null || bound.Param is not null)
        {
            text += bound.Sign switch
            {
                RuleSign.Plus => " plus ",
                RuleSign.Minus => " minus ",
                _ => " offset by ",
            } + Offset(bound.Period, bound.Param);
        }

        return text + bound.WhenNull switch
        {
            RuleWhenNull.Ignore => " (when it has no date, it is ignored)",
            RuleWhenNull.CannotEvaluate => " (when it has no date, the rule cannot evaluate)",
            _ => throw new ExplanationException("The null handling is not one of ignore or cannotEvaluate."),
        };
    }

    private static string WindowSentence(WindowStep window)
    {
        // The open edge only: the close edge is the date the formula gives (SV-02).
        var open = window.Period is not null
            ? "Open a window that opens " + ExplanationFormat.Period(window.Period) + Direction(window.Sign) + WindowFrom(window.From)
            : "Open a window that opens" + Direction(window.Sign) + WindowFrom(window.From) + " by " + Offset(null, window.Param);
        return open + "; the window closes on the date this formula gives";
    }

    private static string RollSentence(RollStep roll)
    {
        var calendar = string.IsNullOrEmpty(roll.Calendar) ? "(no calendar named)" : roll.Calendar;
        return roll.Mode switch
        {
            RuleRollMode.Forward => "Roll the date forward to the next open day of the " + calendar + " calendar",
            RuleRollMode.Backward => "Roll the date back to the previous open day of the " + calendar + " calendar",
            RuleRollMode.None => "Do not roll the date: it stays as computed",
            _ => throw new ExplanationException("The roll mode is not one of forward, none or backward."),
        };
    }

    private static string Offset(string? period, string? param)
    {
        if (period is not null)
        {
            return ExplanationFormat.Period(period);
        }

        return param is not null ? "the period parameter " + param + " (set per office)" : "(no period stated)";
    }

    private static string Direction(RuleSign sign) => sign switch
    {
        RuleSign.Plus => " after ",
        RuleSign.Minus => " before ",
        _ => throw new ExplanationException("The sign is not one of plus or minus."),
    };

    private static string WindowFrom(RuleWindowFrom from) => from switch
    {
        RuleWindowFrom.Anchor => "the anchor date",
        RuleWindowFrom.Value => "the date so far",
        _ => throw new ExplanationException("The window origin is not one of anchor or value."),
    };

    private static string LeapDay(RuleLeapDay leapDay) => leapDay switch
    {
        RuleLeapDay.Feb28 => "28 Feb",
        RuleLeapDay.Mar1 => "1 Mar",
        _ => throw new ExplanationException("The leap-day policy is not one of feb28 or mar1."),
    };

    private static string Basis(RuleDateBasis? basis) => basis switch
    {
        RuleDateBasis.Computed => "computed (unrolled) ",
        RuleDateBasis.Rolled => "rolled ",
        _ => string.Empty,
    };

    private static string Select(RuleLinkSelect? select) => select switch
    {
        RuleLinkSelect.Earliest => "earliest ",
        RuleLinkSelect.Latest => "latest ",
        _ => string.Empty,
    };

    private static string Missing(string? value) => string.IsNullOrEmpty(value) ? "(not stated)" : value;
}
