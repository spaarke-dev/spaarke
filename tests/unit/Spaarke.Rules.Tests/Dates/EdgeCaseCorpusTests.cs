using System.Globalization;
using System.Text.RegularExpressions;
using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Dates;
using Xunit;
using Xunit.Abstractions;

namespace Spaarke.Rules.Tests.Dates;

/// <summary>
/// The golden date runner (tasks 103 and 104, spec FR-02): every active scenario of the task 002 corpus passes on both
/// <c>expected.computed</c> (the value just before the chain's roll) and <c>expected.rolled</c> (the value after it), with the
/// fixture calendars, the bitemporal as-of <c>inputs.calendarKnownAt</c> and the EPO notification fictions.
/// </summary>
/// <remarks>
/// Runner rules (corpus README, task 002 hand-off): only active scenarios run. A scenario whose effective status is
/// <c>reserved</c> or <c>unconfirmed</c>, or whose case is phase 3, is skipped and counted, never treated as passing.
/// <c>expected.rollReason</c> is free text in the corpus; it is not compared as text. The runner checks instead that the roll
/// reason's skipped days are exactly the days between the computed and the rolled date, and that every ISO date the golden reason
/// names is one of them.
/// </remarks>
public sealed class EdgeCaseCorpusTests
{
    /// <summary>The active scenarios task 103 deferred because they need notificationFiction (notes/task-103-date-library.md).</summary>
    private static readonly string[] FormerlyDeferred =
    [
        "case-005", "case-005/original-4m", "case-008", "case-019", "case-019/dated-2023-11-01",
        "case-020", "case-020/exactly-7-days", "case-020/8-days", "case-020/excess-added-to-end", "case-025",
    ];

    private static readonly Regex IsoDate = new(@"\b[0-9]{4}-[0-9]{2}-[0-9]{2}\b", RegexOptions.CultureInvariant);

    private readonly ITestOutputHelper output;

    public EdgeCaseCorpusTests(ITestOutputHelper output) => this.output = output;

    /// <summary>The scenarios the runner computes: active and not phase 3.</summary>
    public static TheoryData<string> ActiveScenarios()
    {
        var data = new TheoryData<string>();
        foreach (var scenario in GoldenDateCorpus.Scenarios.Where(s => s.SkipReason is null))
        {
            data.Add(scenario.Id);
        }

        return data;
    }

    [Theory(DisplayName = "FR-02 golden: the computed and the rolled date of an active scenario match the corpus")]
    [MemberData(nameof(ActiveScenarios))]
    public void Compute_ActiveScenario_MatchesExpectedComputedAndRolled(string scenarioId)
    {
        var scenario = GoldenDateCorpus.Scenarios.Single(s => s.Id == scenarioId);

        var result = GoldenDateCorpus.Compute(scenario);

        Assert.NotEmpty(result.Trace);
        if (scenario.ExpectedComputed is { } expected)
        {
            Assert.Equal(DateOutcome.Date, result.Outcome);
            Assert.Equal(Iso(expected), Iso(result.Computed!.Value));
            var expectedRolled = scenario.ExpectedRolled ?? throw new InvalidOperationException(scenario.Id + " has no expected.rolled.");
            if (scenario.HasRoll)
            {
                Assert.NotNull(result.RollReason);
                Assert.Equal(Iso(expectedRolled), Iso(result.Rolled!.Value));
                AssertRollReasonSpansTheRoll(scenario, result);
            }
            else
            {
                // No roll step: no rolled date is produced, and the corpus says the two are equal (validator rule).
                Assert.Null(result.Rolled);
                Assert.Equal(Iso(expected), Iso(expectedRolled));
            }
        }
        else
        {
            // The corpus's only null date on an active scenario is a missing anchor fact (case-037 grant-date-missing).
            Assert.Equal("cannotEvaluate", scenario.ExpectedOutcome);
            Assert.Equal(DateOutcome.CannotEvaluate, result.Outcome);
            Assert.Null(result.Computed);
            Assert.Null(result.Rolled);
            Assert.Null(scenario.ExpectedRolled);
            Assert.Equal(scenario.ExpectedMissing, result.MissingAttributes);
        }

        if (scenario.ExpectedTrace is { } expectedTrace)
        {
            // The trace has a roll line only when the roll moved the date (case-020 yes; case-019 and case-027 no).
            Assert.Equal(expectedTrace, result.RenderTrace());
        }
    }

    [Fact(DisplayName = "FR-02 golden: skips only reserved, unconfirmed or phase 3 scenarios, runs every other one, and prints the counts")]
    public void Corpus_SkippedScenarios_AreOnlyReservedUnconfirmedOrPhase3()
    {
        var scenarios = GoldenDateCorpus.Scenarios;
        var skipped = scenarios.Where(s => s.SkipReason is not null).ToList();
        var run = scenarios.Where(s => s.SkipReason is null).ToList();

        output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Golden date corpus: {scenarios.Select(s => s.Id.Split('/')[0]).Distinct(StringComparer.Ordinal).Count()} cases, {scenarios.Count} scenarios."));
        output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Run on computed and rolled: {run.Count} active scenarios ({run.Count(s => s.HasRoll)} with a roll, {run.Count(s => s.NeedsNotificationFiction)} with a notification fiction)."));
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Skipped: {skipped.Count} (not passing):"));
        foreach (var group in skipped.GroupBy(s => s.SkipReason!, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {group.Key}: {group.Count()} - {string.Join(", ", group.Select(s => s.Id))}"));
        }

        // The corpus is the 002 contract: at least 41 cases (validator), and every scenario lands in exactly one bucket.
        Assert.True(scenarios.Select(s => s.Id.Split('/')[0]).Distinct(StringComparer.Ordinal).Count() >= 41);
        Assert.Equal(scenarios.Count, skipped.Count + run.Count);
        Assert.All(skipped, s => Assert.True(
            s.Status is "reserved" or "unconfirmed" || s.Phase == 3,
            s.Id + " is skipped but is neither reserved, unconfirmed nor phase 3."));
        Assert.All(run, s => Assert.Equal("active", s.Status));
    }

    [Fact(DisplayName = "FR-02 golden: the ten scenarios task 103 deferred for notificationFiction now run, and are exactly the fiction scenarios")]
    public void Corpus_FormerlyDeferredFictionScenarios_AreComputed()
    {
        var fictionScenarios = GoldenDateCorpus.Scenarios
            .Where(s => s.SkipReason is null && s.NeedsNotificationFiction)
            .Select(s => s.Id)
            .ToList();

        Assert.Equal(FormerlyDeferred.Order(StringComparer.Ordinal), fictionScenarios.Order(StringComparer.Ordinal));
        foreach (var id in FormerlyDeferred)
        {
            var result = GoldenDateCorpus.Compute(GoldenDateCorpus.Scenarios.Single(s => s.Id == id));
            Assert.Equal(DateOutcome.Date, result.Outcome);
            var fiction = Assert.Single(result.Trace, step => step.Operator == DateTraceStep.NotificationFictionOperator);
            Assert.NotNull(fiction.Fiction);
            Assert.Equal(GoldenDateCorpus.FixtureFictionCode, fiction.Fiction!.Code);
        }
    }

    [Fact(DisplayName = "FR-02 golden negative: the reserved-operator cases are refused by the library, not computed")]
    public void Compute_ReservedOperatorCase_ThrowsReservedOperatorException()
    {
        var reservedNames = new[] { "plusBusinessDays", "nextFixedDate", "periodFact", "actionFact" };
        var reserved = GoldenDateCorpus.Scenarios
            .Where(s => s.Status == "reserved" && s.Chain.EnumerateArray().Any(step => reservedNames.Any(name => step.TryGetProperty(name, out _) || step.GetProperty("op").GetString() == name)))
            .ToList();

        // case-047 plusBusinessDays, case-048 nextFixedDate, case-049 statedPeriod, case-050 actionFactDate.
        Assert.Equal(4, reserved.Count);
        foreach (var scenario in reserved)
        {
            var thrown = Assert.Throws<ReservedOperatorException>(() => GoldenDateCorpus.Compute(scenario));
            Assert.Contains(thrown.OperatorName, ReservedOperatorException.ReservedOperators);
        }
    }

    [Fact(DisplayName = "FR-02 / NFR-05 golden: a late-recorded closure changes the rolled date only from the instant it was recorded (case-013 recalculation)")]
    public void Compute_RecalculationOnCalendarKnownAt_MatchesBeforeAndAfter()
    {
        var checkedCount = 0;
        foreach (var scenario in GoldenDateCorpus.Scenarios.Where(s => s.SkipReason is null))
        {
            if (!scenario.Expected.TryGetProperty("recalculation", out var recalculation)
                || !recalculation.GetProperty("before").TryGetProperty("calendarKnownAt", out _))
            {
                continue;
            }

            foreach (var side in new[] { "before", "after" })
            {
                var state = recalculation.GetProperty(side);
                var asOf = GoldenDateCorpus.ParseInstant(state.GetProperty("calendarKnownAt").GetString()!);
                var result = GoldenDateCorpus.Compute(scenario, asOf);
                Assert.Equal(state.GetProperty("rolled").GetString(), Iso(result.Rolled!.Value));
            }

            checkedCount++;
        }

        Assert.Equal(1, checkedCount);
    }

    [Fact(DisplayName = "FR-04 golden: the next cycle runs from the unrolled date of the previous one (case-044)")]
    public void Compute_NextCycle_StartsFromTheUnrolledDate()
    {
        var first = GoldenDateCorpus.Scenarios.Single(s => s.Id == "case-044/first-cycle");
        var next = GoldenDateCorpus.Scenarios.Single(s => s.Id == "case-044");

        var firstResult = GoldenDateCorpus.Compute(first);

        Assert.Equal(next.Dates["previousPeriodUnrolled"], firstResult.Computed);
        Assert.NotEqual(firstResult.Computed, firstResult.Rolled);
        Assert.Equal(next.Dates["previousPeriodRolled"], firstResult.Rolled);
        Assert.Equal(next.ExpectedComputed, GoldenDateCorpus.Compute(next).Computed);
    }

    private static void AssertRollReasonSpansTheRoll(GoldenScenario scenario, DateResult result)
    {
        var reason = result.RollReason!;
        var computed = result.Computed!.Value;
        var rolled = result.Rolled!.Value;
        var step = rolled >= computed ? 1 : -1;
        var between = new List<LocalDate>();
        for (var day = computed; day != rolled; day = day.PlusDays(step))
        {
            between.Add(day);
        }

        Assert.Equal(between.Select(Iso), reason.SkippedDays.Select(d => Iso(d.Date)));
        Assert.Equal(computed != rolled, reason.Moved);
        Assert.Null(reason.OutsideCoverageOn);

        if (scenario.ExpectedRollReason is { } text)
        {
            // Every closed day the golden reason names by ISO date is one the roll stepped over.
            var named = IsoDate.Matches(text).Select(m => m.Value).ToList();
            Assert.All(named, d => Assert.Contains(d, between.Select(Iso)));
        }
    }

    private static string Iso(LocalDate date) => LocalDatePattern.Iso.Format(date);
}
