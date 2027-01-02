using Spaarke.Rules.Evaluation.Cycles;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Facts;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

/// <summary>What the engine answers about the last day a renewal period could be paid: <see cref="Known"/> or <see cref="NotKnown"/>, and no other.</summary>
internal abstract class EngineLapseDateAnswer
{
    private EngineLapseDateAnswer()
    {
    }

    /// <summary>The day, and what it was worked out with. A class: nothing prints its values.</summary>
    /// <param name="date">The last day the period could be paid: the last day of grace, or the due date of a rule without grace.</param>
    /// <param name="rollStated">Whether the last step of the rule names a calendar, so that the rule itself says what a closed day does to the date.</param>
    /// <param name="releaseId">The release in force the date was worked out under.</param>
    /// <param name="ruleKey">The rule that plans the period.</param>
    /// <param name="ruleVersion">That rule's version.</param>
    /// <param name="contentHash">That version's content hash.</param>
    internal sealed class Known(DateOnly date, bool rollStated, string releaseId, string ruleKey, int ruleVersion, string contentHash) : EngineLapseDateAnswer
    {
        internal DateOnly Date { get; } = date;

        internal bool RollStated { get; } = rollStated;

        internal string ReleaseId { get; } = releaseId;

        internal string RuleKey { get; } = ruleKey;

        internal int RuleVersion { get; } = ruleVersion;

        internal string ContentHash { get; } = contentHash;
    }

    /// <summary>There is no one day to give; asking again gives the same until the right, its rows or the release changes. The codes are closed: only the values below exist.</summary>
    internal sealed class NotKnown : EngineLapseDateAnswer
    {
        private NotKnown(string code) => Code = code;

        /// <summary>The reason. Stored and counted by callers: a code never changes its text or its meaning.</summary>
        internal string Code { get; }

        /// <summary>No release is in force.</summary>
        internal static NotKnown NoRelease { get; } = new("rules.lapse_date.no_release");

        /// <summary>No rule of the release covers the right.</summary>
        internal static NotKnown NoRule { get; } = new("rules.lapse_date.no_rule");

        /// <summary>More than one rule covers the period.</summary>
        internal static NotKnown MoreThanOneRule { get; } = new("rules.lapse_date.more_than_one_rule");

        /// <summary>The rule's calendar does not cover a date of the period.</summary>
        internal static NotKnown OutsideCalendar { get; } = new("rules.lapse_date.outside_calendar");

        /// <summary>A fact is missing or not trusted, or the facts and the right's rows state different histories.</summary>
        internal static NotKnown FactsIncomplete { get; } = new("rules.lapse_date.facts_incomplete");

        /// <summary>The rules in force plan no such period for the right, or one that ends at another period than the row does.</summary>
        internal static NotKnown PeriodNotPlanned { get; } = new("rules.lapse_date.period_not_planned");

        /// <summary>
        /// The fee may still be payable later than the yearly series says: the series' last day is before the last day for the fees that were already due when this
        /// European divisional was filed (Rule 51(3) EPC, task 405am), or for year 3 of a European entry from a PCT application that claims no priority (Rules 159(1)(g) and
        /// 51(2) EPC). A person decides.
        /// </summary>
        internal static NotKnown PeriodPayableLater { get; } = new("rules.lapse_date.period_payable_later");

        /// <summary>There is no row of this application's own at that id, right and period, or its outcome is one this build does not know.</summary>
        internal static NotKnown RowNotUsable { get; } = new("rules.lapse_date.row_not_usable");

        /// <summary>Every value there is.</summary>
        internal static IReadOnlyList<NotKnown> All { get; } = [NoRelease, NoRule, MoreThanOneRule, OutsideCalendar, FactsIncomplete, PeriodNotPlanned, PeriodPayableLater, RowNotUsable];
    }
}

/// <summary>
/// spaarke-rules-engine-r1 task 405ah: what the last day was on which one renewal period of a right could be paid, by the rules in force now. IP asks it
/// for a period that is about to lapse, and compares the day with the one on its own row.
/// </summary>
/// <remarks>
/// <para><b>Worked out for this call.</b> The planner of every renewal plan plans the row's own period again, over the release in force, its calendars and the right's
/// facts, all read now (<see cref="RenewalInputsReader.PlanOwnPeriodAsync"/>). The date on the period's row or on a Task is never read, and no answer is kept.</para>
/// <para><b>Known</b> needs exactly one rule that plans the period, through the same last period as the row, no renewal slot of the right that could not be decided, and for a
/// European divisional a day that is not before the last day for the fees already due at its filing, and for a European entry from a PCT application that claims no priority one that is not
/// before the last day for year 3. The day of year 3 of such an entry also needs to know whether priority is claimed. Everything else is NotKnown, with one code of a closed list.</para>
/// <para><b>A fault is thrown</b>, never NotKnown: the caller asks again later.</para>
/// <para><b>Nothing is written, and the renewal switch is not asked.</b> The log holds ids and the code (ADR-015).</para>
/// <para><b>The caller</b> names the background run the facts are read as; a user is refused. Who may call is pinned (<c>IpLapseDateGuardTests</c>).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="ExpectedRenewal"/> plans the period and <see cref="RenewalInputsReader"/> reads its inputs;
/// both are used here. (2) Extension: neither has an answer for IP, and nothing under <c>Services/Rules/Execution</c> may hold a fact, so the read is a method of the reader and the
/// closed answer is this class. (3) Cost of doing nothing: IP compares the date on its row with the one the rules give now, and needs the second.</para>
/// </remarks>
internal sealed class EngineLapseDate(RenewalInputsReader inputs, ILogger<EngineLapseDate> logger)
{
    private readonly RenewalInputsReader _inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
    private readonly ILogger<EngineLapseDate> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    /// <summary>The last day the period could be paid, or why there is none to give. Any fault of a read is thrown.</summary>
    /// <param name="rightId">The right.</param>
    /// <param name="renewalId">The id of the period's row.</param>
    /// <param name="period">The row's own period number.</param>
    /// <param name="caller">The background run to read the facts as.</param>
    /// <param name="ct">The caller's cancellation.</param>
    internal async Task<EngineLapseDateAnswer> LastPayableDateAsync(Guid rightId, Guid renewalId, int period, FactCaller caller, CancellationToken ct)
    {
        var plan = await _inputs.PlanOwnPeriodAsync(rightId, renewalId, period, caller, ct).ConfigureAwait(false);
        var answer = Of(plan, period);
        if (answer is EngineLapseDateAnswer.NotKnown { Code: var code })
            _logger.LogInformation("[RULES-RENEWAL] right {RightId}, renewal {RenewalId}: the last payable day is not known ({Code}).", rightId, renewalId, code);
        return answer;
    }

    private static EngineLapseDateAnswer Of(RenewalPeriodPlan plan, int period) => plan.State switch
    {
        RenewalPeriodPlanState.Asked => OfSlots(plan, period),
        RenewalPeriodPlanState.RowNotUsable => EngineLapseDateAnswer.NotKnown.RowNotUsable,
        RenewalPeriodPlanState.LeftBehind => EngineLapseDateAnswer.NotKnown.PeriodNotPlanned,
        RenewalPeriodPlanState.FactsIncomplete => EngineLapseDateAnswer.NotKnown.FactsIncomplete,
        RenewalPeriodPlanState.NoRelease => EngineLapseDateAnswer.NotKnown.NoRelease,
        _ => throw new InvalidOperationException("The period's plan has a state this build does not know."),
    };

    private static EngineLapseDateAnswer OfSlots(RenewalPeriodPlan plan, int period)
    {
        // A slot that could not be decided goes first, also beside a planned one: nobody can say that only one rule plans the period.
        if (plan.Slots.FirstOrDefault(s => s.Expected.Status == ExpectedRenewalStatus.CouldNotPlan) is { } undecided)
            return OfUndecided(undecided.Expected.Code);

        var planned = plan.Slots.Where(s => s.Expected.Status == ExpectedRenewalStatus.Planned).ToList();
        if (planned.Count > 1)
            return EngineLapseDateAnswer.NotKnown.MoreThanOneRule;
        if (planned.Count == 0)
        {
            return ExpectedRenewal.NoRuleApplies(plan.Slots.Select(s => s.Expected))
                ? EngineLapseDateAnswer.NotKnown.NoRule
                : EngineLapseDateAnswer.NotKnown.PeriodNotPlanned;
        }

        var (expected, calendarNamed) = planned[0];
        if (expected.Period != period || (expected.ThroughPeriod ?? expected.Period) != plan.ThroughPeriod
            || expected.Rule is not { } rule || (expected.GraceEnd ?? expected.DueDate) is not { } last)
        {
            return EngineLapseDateAnswer.NotKnown.PeriodNotPlanned;
        }

        // The series' day as its rule gives it, against a day that no closed day moves. A move to the next open day keeps the order of two days, so a day that is
        // given is never before the day the passed fees end. Where such a move would make the two the same day, they stay apart here and a person decides.
        return last < plan.PassedFeesEnd
            ? EngineLapseDateAnswer.NotKnown.PeriodPayableLater
            : new EngineLapseDateAnswer.Known(last.ToDateOnly(), calendarNamed, plan.ReleaseId!, rule.RuleKey, rule.Version, rule.ContentHash);
    }

    private static EngineLapseDateAnswer.NotKnown OfUndecided(string code) => code switch
    {
        ExpectedRenewalCodes.HitPolicyConflict => EngineLapseDateAnswer.NotKnown.MoreThanOneRule,
        ExpectedRenewalCodes.OutsideCalendarCoverage => EngineLapseDateAnswer.NotKnown.OutsideCalendar,
        ExpectedRenewalCodes.MissingFact or ExpectedRenewalCodes.FactNotCounted or ExpectedRenewalCodes.ScopeNotKnown or ExpectedRenewalCodes.ReinstatementNotTrusted =>
            EngineLapseDateAnswer.NotKnown.FactsIncomplete,
        _ => EngineLapseDateAnswer.NotKnown.PeriodNotPlanned, // the rule as written plans no such period, or plans none for a right like this one
    };
}
