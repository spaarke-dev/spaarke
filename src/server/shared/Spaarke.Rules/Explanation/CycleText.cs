using Spaarke.Rules.Model;

namespace Spaarke.Rules.Explanation;

/// <summary>
/// The CycleSchedule parameters (design 6.5, the 14 Helios parameters of FR-04) as English, one sentence per parameter that the rule
/// sets. A parameter the rule does not set is not mentioned, so the text says what the rule does and nothing it does not.
/// </summary>
internal static class CycleText
{
    internal static string PeriodKind(ParametersCyclePeriodKind kind) => kind switch
    {
        ParametersCyclePeriodKind.Annuity => "annuities",
        ParametersCyclePeriodKind.RenewalTerm => "renewal terms",
        ParametersCyclePeriodKind.Maintenance => "maintenance fees",
        _ => throw new ExplanationException("The cycle period kind is not one of the closed set."),
    };

    internal static string Granularity(ParametersCycleGranularity granularity) => granularity switch
    {
        ParametersCycleGranularity.Right => "one series for the right",
        ParametersCycleGranularity.DesignItem => "one series for each design item",
        ParametersCycleGranularity.Class => "one series for each trademark class",
        _ => throw new ExplanationException("The cycle granularity is not one of the closed set."),
    };

    internal static IReadOnlyList<string> Lines(ParametersCycleSchedule cycle)
    {
        var lines = new ExplanationLines();
        lines.Add("Base date: " + Base(cycle.Base));
        lines.Add("First due date: " + ExplanationFormat.Period(cycle.FirstPeriod) + " after the base date; the first term is number " + ExplanationFormat.Number(cycle.FirstTermNumber));
        if (cycle.FirstTermOnOrAfter is { } firstOn)
        {
            lines.Add("The series starts with the first term whose anniversary of the base date is on or after the asset date " + Stated(firstOn)
                + " (before any month-end move or roll); terms before it are not payable for this right");
        }

        if (cycle.Instalments.Count > 0)
        {
            lines.Add("Later due dates follow an irregular table, each term counted from the base date:");
            foreach (var instalment in cycle.Instalments)
            {
                lines.Add("- term " + ExplanationFormat.Number(instalment.Term) + ": " + ExplanationFormat.Period(instalment.Offset) + " after the base date", 1);
            }
        }
        else if (cycle.Period is { } period)
        {
            lines.Add("Each later due date is " + ExplanationFormat.Period(period) + " after the previous period's unrolled due date");
        }

        lines.Add("The series stops: " + Until(cycle.Until));

        if (cycle.Grace is { } grace)
        {
            lines.Add("Grace: " + ExplanationFormat.Period(grace.Period) + " after the " + Origin(cycle) + ", "
                + (grace.AsTier ? "as its own Task (a second tier)" : "shown as the grace end date only"));
        }

        if (cycle.WindowOpenBefore is { } windowOpen)
        {
            lines.Add("Payment opens " + ExplanationFormat.Period(windowOpen) + " before the " + Origin(cycle));
        }

        if (cycle.EndOfMonth)
        {
            lines.Add("Each due date moves to the last day of its month");
        }

        lines.Add(Roll(cycle.Roll));

        if (cycle.StartStageCodes.Count > 0)
        {
            lines.Add("The series starts only once the right is at one of the stages " + string.Join(", ", cycle.StartStageCodes));
        }

        if (cycle.AccumulatedAtGrant is { } accumulated)
        {
            var offset = ExplanationFormat.Period(accumulated.DueOffset);
            lines.Add((accumulated.Through == ParametersCycleAccumulatedThrough.DueDay
                    ? "Terms are payable together after grant: all terms whose anniversary of the base date is on or before the day " + offset
                        + " after the grant date (before any month-end move)"
                    : "Terms that fell due before grant are payable together after grant: " + Accumulated(accumulated))
                + " (due date offset " + offset + (accumulated.EndOfMonth ? ", moved to the last day of its month" : string.Empty) + ")");
        }

        if (cycle.TermsPerBlock is { } perBlock)
        {
            lines.Add("Terms are payable together in blocks of " + ExplanationFormat.Number(perBlock));
        }

        if (cycle.FeeDependsOn.Count > 0)
        {
            lines.Add("The fee depends on " + ExplanationFormat.AndList(cycle.FeeDependsOn.Select(FeeFactor).ToList()) + " (a label on the Task; fees are not computed)");
        }

        if (cycle.InheritPaidTermsFromParent)
        {
            lines.Add("Terms paid at the procedural parent count for this right");
        }

        if (cycle.PaidOtherChannelBeforeServiceStart)
        {
            lines.Add("Sets the renewal service start flag, which is refused (RV069): the rule plans nothing");
        }

        if (cycle.AppliesWhenCycleDate is { } range)
        {
            lines.Add("It produces only the cycles whose unrolled due date is " + Range(range));
        }

        lines.Add("Due-date Task: type " + cycle.DueTaskType + ", " + ExplanationFormat.TaskClass(cycle.Class) + "; gate " + ExplanationFormat.Gate(cycle.Gate)
            + "; close mode " + ExplanationFormat.CloseMode(cycle.CloseMode, cycle.DecisionFlow));

        if (!string.IsNullOrEmpty(cycle.InstructionTaskType))
        {
            lines.Add("Instruction Task: type " + cycle.InstructionTaskType
                + (cycle.InstructionLead is { } lead ? ", due " + ExplanationFormat.Period(lead) + " before the unrolled due date" : string.Empty)
                + (cycle.InstructionCloseMode is { } closeMode ? "; close mode " + ExplanationFormat.CloseMode(closeMode, cycle.DecisionFlow) : string.Empty));
        }

        if (!string.IsNullOrEmpty(cycle.Reminders))
        {
            lines.Add("Reminders: " + cycle.Reminders);
        }

        return lines.ToList();
    }

    /// <summary>
    /// Where the grace end and the window opening count from (<c>graceAndWindowFrom</c>, review R4c-3): the unrolled due date itself,
    /// or by default (anchor) the base date in one step with the due offset, so a due date clamped to a month end does not carry over.
    /// </summary>
    private static string Origin(ParametersCycleSchedule cycle) => cycle.GraceAndWindowFrom switch
    {
        ParametersCycleDateOrigin.Due => "unrolled due date (counted from the due date itself)",
        null or ParametersCycleDateOrigin.Anchor => "due date, counted from the base date in one step (the due offset and this period applied together, so a due date clamped to a month end does not carry over)",
        _ => throw new ExplanationException("The grace and window origin is not one of anchor or due."),
    };

    private static string Base(ParametersCycleBase baseDate)
    {
        var text = baseDate.Kind switch
        {
            ParametersCycleBaseKind.ActionBaseDate => "the base date of the triggering Action",
            ParametersCycleBaseKind.AssetDate => "the asset date " + Stated(baseDate.Fact),
            ParametersCycleBaseKind.FirstNonEmpty => "the first date present of the asset date " + Stated(baseDate.Fact) + ", else " + Stated(baseDate.OrElse),
            _ => throw new ExplanationException("The cycle base kind is not one of the closed set."),
        };
        if (baseDate.ShiftDays is not { } shift)
        {
            return text;
        }

        return shift < 0
            ? text + ", moved " + ExplanationFormat.Plural(-(long)shift, "day", "days") + " earlier"
            : text + ", moved " + ExplanationFormat.Plural(shift, "day", "days") + " later";
    }

    private static string Until(ParametersCycleUntil until) => until.Kind switch
    {
        ParametersCycleUntilKind.Count => "after " + ExplanationFormat.Plural(until.Count ?? 0, "term", "terms"),
        ParametersCycleUntilKind.AssetDate when until.Period is { } period => "at the last cycle date on or before the day " + ExplanationFormat.Period(period)
            + " after the asset date " + Stated(until.Fact),
        ParametersCycleUntilKind.AssetDate => "at the last cycle date on or before the asset date " + Stated(until.Fact),
        _ => throw new ExplanationException("The cycle stop kind is not one of the closed set."),
    };

    private static string Roll(ParametersCycleRoll roll) => roll.Mode switch
    {
        ParametersCycleRollMode.Forward => "Due date, grace end and instruction deadline roll forward to the next open day of the " + Stated(roll.Calendar)
            + " calendar (the payment opening is not rolled); the unrolled date drives the next cycle",
        ParametersCycleRollMode.Backward => "Due date, grace end and instruction deadline roll back to the previous open day of the " + Stated(roll.Calendar)
            + " calendar (the payment opening is not rolled); the unrolled date drives the next cycle",
        ParametersCycleRollMode.None => "No roll: the dates stay as computed",
        _ => throw new ExplanationException("The cycle roll mode is not one of forward, none or backward."),
    };

    private static string Accumulated(ParametersCycleAccumulatedAtGrant accumulated) => accumulated.Mode switch
    {
        ParametersCycleAccumulatedMode.ToGrantDate => "all earlier terms up to the grant date",
        ParametersCycleAccumulatedMode.GrantDateOnly => "only the grant date",
        ParametersCycleAccumulatedMode.ByTerms => "a stated number of terms (" + ExplanationFormat.Number(accumulated.TermCount ?? 0) + ")",
        ParametersCycleAccumulatedMode.YearBeforeGrant => "the year before grant",
        _ => throw new ExplanationException("The accumulated-at-grant mode is not one of the closed set."),
    };

    private static string FeeFactor(ParametersCycleFeeFactor factor) => factor switch
    {
        ParametersCycleFeeFactor.Claims => "the number of claims",
        ParametersCycleFeeFactor.DesignatedStates => "the designated states",
        ParametersCycleFeeFactor.Classes => "the classes",
        ParametersCycleFeeFactor.Designs => "the designs",
        ParametersCycleFeeFactor.EntitySize => "the entity size",
        _ => throw new ExplanationException("The fee factor is not one of the closed set."),
    };

    private static string Range(ParametersCycleDateRange range) => (range.From, range.To) switch
    {
        ({ } from, { } to) => "from " + ExplanationFormat.Date(from) + " to " + ExplanationFormat.Date(to) + " inclusive",
        ({ } from, null) => "from " + ExplanationFormat.Date(from) + ", with no end date",
        (null, { } to) => "up to " + ExplanationFormat.Date(to) + " inclusive, with no start date",
        _ => "in any range (no start and no end are stated)",
    };

    private static string Stated(string? value) => string.IsNullOrEmpty(value) ? "(not stated)" : value;
}
