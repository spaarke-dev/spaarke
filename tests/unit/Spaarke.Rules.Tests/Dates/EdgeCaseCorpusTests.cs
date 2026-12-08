using System.Globalization;
using NodaTime.Text;
using Spaarke.Rules.Dates;
using Xunit;
using Xunit.Abstractions;

namespace Spaarke.Rules.Tests.Dates;

/// <summary>
/// The golden date runner (task 103, spec FR-02): every active scenario of the task 002 corpus passes on <c>expected.computed</c>,
/// the value just before the chain's roll. Task 104 extends it to <c>expected.rolled</c> and to the scenarios that need
/// <c>notificationFiction</c>.
/// </summary>
/// <remarks>
/// Runner rules (corpus README, task 002 hand-off): only active scenarios run. A scenario whose effective status is
/// <c>reserved</c> or <c>unconfirmed</c>, or whose case is phase 3, is skipped and counted, never treated as passing. Active
/// scenarios that need <c>notificationFiction</c> are counted separately as "deferred to task 104"; they do not pass here either.
/// </remarks>
public sealed class EdgeCaseCorpusTests
{
    private readonly ITestOutputHelper output;

    public EdgeCaseCorpusTests(ITestOutputHelper output) => this.output = output;

    /// <summary>The scenarios this task computes: active, not phase 3, and not needing a notification fiction.</summary>
    public static TheoryData<string> ComputableScenarios()
    {
        var data = new TheoryData<string>();
        foreach (var scenario in GoldenDateCorpus.Scenarios.Where(IsComputable))
        {
            data.Add(scenario.Id);
        }

        return data;
    }

    [Theory(DisplayName = "FR-02 golden: the computed date of an active scenario matches the corpus")]
    [MemberData(nameof(ComputableScenarios))]
    public void ComputeBeforeRoll_ActiveScenario_MatchesExpectedComputed(string scenarioId)
    {
        var scenario = GoldenDateCorpus.Scenarios.Single(s => s.Id == scenarioId);

        var result = GoldenDateCorpus.ComputeBeforeRoll(scenario);

        Assert.NotEmpty(result.Trace);
        if (scenario.ExpectedComputed is { } expected)
        {
            Assert.Equal(DateOutcome.Date, result.Outcome);
            Assert.Equal(LocalDatePattern.Iso.Format(expected), LocalDatePattern.Iso.Format(result.Computed!.Value));
        }
        else
        {
            // The corpus's only null date on an active scenario is a missing anchor fact (case-037 grant-date-missing).
            Assert.Equal("cannotEvaluate", scenario.ExpectedOutcome);
            Assert.Equal(DateOutcome.CannotEvaluate, result.Outcome);
            Assert.Null(result.Computed);
            Assert.Equal(scenario.ExpectedMissing, result.MissingAttributes);
        }

        if (scenario.ExpectedTrace is { } expectedTrace)
        {
            // The corpus trace stops before the roll, like the computed value (case-027).
            Assert.Equal(expectedTrace, result.RenderTrace());
        }
    }

    [Fact(DisplayName = "FR-02 golden: skips only reserved, unconfirmed or phase 3 scenarios and prints the counts")]
    public void Corpus_SkippedScenarios_AreOnlyReservedUnconfirmedOrPhase3()
    {
        var scenarios = GoldenDateCorpus.Scenarios;
        var skipped = scenarios.Where(s => s.SkipReason is not null).ToList();
        var deferred = scenarios.Where(s => s.SkipReason is null && s.NeedsNotificationFiction).ToList();
        var computed = scenarios.Where(IsComputable).ToList();

        output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Golden date corpus: {scenarios.Select(s => s.Id.Split('/')[0]).Distinct(StringComparer.Ordinal).Count()} cases, {scenarios.Count} scenarios."));
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Run on computed: {computed.Count} active scenarios."));
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Skipped: {skipped.Count} (not passing):"));
        foreach (var group in skipped.GroupBy(s => s.SkipReason!, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {group.Key}: {group.Count()} - {string.Join(", ", group.Select(s => s.Id))}"));
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Deferred to task 104 (needs notificationFiction, not passing): {deferred.Count} - {string.Join(", ", deferred.Select(s => s.Id))}"));

        // The corpus is the 002 contract: at least 41 cases (validator), and every scenario lands in exactly one bucket.
        Assert.True(scenarios.Select(s => s.Id.Split('/')[0]).Distinct(StringComparer.Ordinal).Count() >= 41);
        Assert.Equal(scenarios.Count, skipped.Count + deferred.Count + computed.Count);
        Assert.All(skipped, s => Assert.True(
            s.Status is "reserved" or "unconfirmed" || s.Phase == 3,
            s.Id + " is skipped but is neither reserved, unconfirmed nor phase 3."));

        // Every active scenario whose chain has no roll to a calendar and no notification fiction runs here (acceptance 1).
        var noRollNoCalendar = scenarios.Where(s => s.SkipReason is null && !UsesCalendar(s)).ToList();
        Assert.NotEmpty(noRollNoCalendar);
        Assert.All(noRollNoCalendar, s => Assert.Contains(s, computed));
    }

    [Fact(DisplayName = "FR-02 golden: the deferred scenarios are exactly the active ones that need notificationFiction")]
    public void Corpus_DeferredScenarios_AllNeedNotificationFiction()
    {
        var deferred = GoldenDateCorpus.Scenarios.Where(s => s.SkipReason is null && !IsComputable(s)).ToList();

        Assert.All(deferred, s => Assert.Throws<NotSupportedException>(() => GoldenDateCorpus.ComputeBeforeRoll(s)));
        Assert.All(deferred, s => Assert.True(s.NeedsNotificationFiction, s.Id));
    }

    [Fact(DisplayName = "FR-02 golden negative: the reserved-operator cases are refused by the library, not computed")]
    public void ComputeBeforeRoll_ReservedOperatorCase_ThrowsReservedOperatorException()
    {
        var reservedNames = new[] { "plusBusinessDays", "nextFixedDate", "periodFact", "actionFact" };
        var reserved = GoldenDateCorpus.Scenarios
            .Where(s => s.Status == "reserved" && s.Chain.EnumerateArray().Any(step => reservedNames.Any(name => step.TryGetProperty(name, out _) || step.GetProperty("op").GetString() == name)))
            .ToList();

        // case-047 plusBusinessDays, case-048 nextFixedDate, case-049 statedPeriod, case-050 actionFactDate.
        Assert.Equal(4, reserved.Count);
        foreach (var scenario in reserved)
        {
            var thrown = Assert.Throws<ReservedOperatorException>(() => GoldenDateCorpus.ComputeBeforeRoll(scenario));
            Assert.Contains(thrown.OperatorName, ReservedOperatorException.ReservedOperators);
        }
    }

    private static bool IsComputable(GoldenScenario scenario) => scenario.SkipReason is null && !scenario.NeedsNotificationFiction;

    private static bool UsesCalendar(GoldenScenario scenario) =>
        scenario.Chain.EnumerateArray().Any(step =>
            step.TryGetProperty("calendar", out _)
            || step.GetProperty("op").GetString() == "notificationFiction"
            || (step.GetProperty("op").GetString() == "roll" && step.GetProperty("mode").GetString() != "none"));
}
