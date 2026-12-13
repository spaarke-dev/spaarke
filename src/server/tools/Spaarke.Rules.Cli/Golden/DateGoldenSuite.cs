using System.Text.RegularExpressions;
using NodaTime;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Cli.Golden;

/// <summary>The outcome of one golden suite: what ran, what was skipped (never counted as passing), and what failed.</summary>
/// <param name="Name">The suite name, also the <c>Source</c> of its failures.</param>
/// <param name="Summary">One line of counts for the report.</param>
/// <param name="Failures">One error finding per failed scenario or fixture.</param>
internal sealed record GoldenSuiteResult(string Name, IReadOnlyList<string> Summary, IReadOnlyList<CliFinding> Failures)
{
    /// <summary>
    /// The rule keys the suite evaluated (an evaluation ran with the rule in it). The <c>golden</c> command fails when no suite evaluated
    /// any rule, unless <c>--allow-no-rules</c> is given (review wave 4a, R4a-5). Empty for the date suite.
    /// </summary>
    public IReadOnlySet<string> RulesEvaluated { get; init; } = new HashSet<string>(StringComparer.Ordinal);
}

/// <summary>
/// The golden date suite (spec FR-02): every active scenario of <c>golden/date-edge-cases</c> must match on
/// <c>expected.computed</c> (the value just before the chain's roll) and <c>expected.rolled</c> (the value after it), with the
/// fixture calendars, the bitemporal as-of <c>inputs.calendarKnownAt</c> and the EPO notification fictions. Reserved, unconfirmed
/// and phase 3 scenarios are skipped and counted, never treated as passing. <c>expected.rollReason</c> is free text in the
/// corpus, so it is not compared as text: the roll reason's skipped days must be exactly the days between the computed and the
/// rolled date, and every ISO date the golden reason names must be one of them.
/// </summary>
internal static partial class DateGoldenSuite
{
    public const string Name = "golden-date";

    /// <summary>The corpus folder under the content folder.</summary>
    public static readonly string[] FolderSegments = ["golden", "date-edge-cases"];

    public static GoldenSuiteResult Run(string contentRoot)
    {
        var folder = Path.Combine([contentRoot, .. FolderSegments]);
        var failures = new List<CliFinding>();
        if (!Directory.Exists(folder))
        {
            failures.Add(Failure("golden/date-edge-cases", "The golden date corpus folder golden/date-edge-cases is missing."));
            return new GoldenSuiteResult(Name, ["Date golden: corpus missing."], failures);
        }

        IReadOnlyList<DateScenario> scenarios;
        CalendarSet calendars;
        try
        {
            scenarios = DateGoldenScenarios.Load(folder);
            calendars = DateGoldenScenarios.LoadCalendars(folder);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            failures.Add(Failure("golden/date-edge-cases", ex.Message));
            return new GoldenSuiteResult(Name, ["Date golden: the corpus does not load."], failures);
        }

        var run = scenarios.Where(s => s.SkipReason is null).ToList();
        var skipped = scenarios.Where(s => s.SkipReason is not null).ToList();
        if (run.Count == 0)
        {
            // A suite that ran nothing proves nothing: an empty or fully skipped corpus is a failed gate, never a pass.
            failures.Add(Failure("golden/date-edge-cases", "The corpus has no active scenario to run (case-*.json files: " + scenarios.Count + ")."));
        }

        foreach (var scenario in run)
        {
            foreach (var message in Check(scenario, calendars))
            {
                failures.Add(Failure("golden/date-edge-cases/" + scenario.Id.Split('/')[0] + ".json", scenario.Id + ": " + message));
            }
        }

        var summary = new List<string>
        {
            $"Date golden: {scenarios.Select(s => s.Id.Split('/')[0]).Distinct(StringComparer.Ordinal).Count()} cases, {scenarios.Count} scenarios; "
            + $"ran {run.Count} active ({run.Count(s => s.HasRoll)} with a roll), {failures.Count} failed.",
        };
        foreach (var group in skipped.GroupBy(s => s.SkipReason!, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            summary.Add($"  skipped, not passing - {group.Key}: {group.Count()} ({string.Join(", ", group.Select(s => s.Id))})");
        }

        return new GoldenSuiteResult(Name, summary, failures);
    }

    private static CliFinding Failure(string source, string message) =>
        new(ContentSeverity.Error, "GOLDEN-DATE", source, string.Empty, message);

    /// <summary>Every way <paramref name="scenario"/> disagrees with its expectations; empty when it passes.</summary>
    private static List<string> Check(DateScenario scenario, CalendarSet calendars)
    {
        var problems = new List<string>();
        DateResult result;
        try
        {
            result = DateGoldenScenarios.Compute(scenario, calendars);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            problems.Add("the date library threw " + ex.GetType().Name + ": " + ex.Message);
            return problems;
        }

        if (result.Trace.Count == 0)
        {
            problems.Add("the result has no trace");
        }

        if (scenario.ExpectedComputed is { } expected)
        {
            CheckDate(problems, scenario, result, expected);
        }
        else
        {
            // The corpus's only null date on an active scenario is a missing anchor fact.
            if (!string.Equals(scenario.ExpectedOutcome, "cannotEvaluate", StringComparison.Ordinal))
            {
                problems.Add("expected.computed is null but expected.outcome is '" + scenario.ExpectedOutcome + "', not 'cannotEvaluate'");
            }

            if (result.Outcome != DateOutcome.CannotEvaluate || result.Computed is not null || result.Rolled is not null)
            {
                problems.Add("expected cannotEvaluate but the library gave " + result.Outcome + " (computed " + Show(result.Computed) + ", rolled " + Show(result.Rolled) + ")");
            }
            else if (!scenario.ExpectedMissing.SequenceEqual(result.MissingAttributes, StringComparer.Ordinal))
            {
                problems.Add("missing attributes are [" + string.Join(", ", result.MissingAttributes) + "], expected [" + string.Join(", ", scenario.ExpectedMissing) + "]");
            }
        }

        if (scenario.ExpectedTrace is { } expectedTrace && !expectedTrace.SequenceEqual(result.RenderTrace(), StringComparer.Ordinal))
        {
            problems.Add("the rendered trace differs from expected.trace");
        }

        CheckRecalculation(problems, scenario, calendars);
        return problems;
    }

    private static void CheckDate(List<string> problems, DateScenario scenario, DateResult result, LocalDate expected)
    {
        if (result.Outcome != DateOutcome.Date)
        {
            problems.Add("expected a date but the library gave " + result.Outcome);
            return;
        }

        if (result.Computed is not { } computed || computed != expected)
        {
            problems.Add("computed " + Show(result.Computed) + ", expected " + DateGoldenScenarios.Iso(expected));
            return;
        }

        if (scenario.ExpectedRolled is not { } expectedRolled)
        {
            problems.Add("the case has expected.computed but no expected.rolled");
            return;
        }

        if (!scenario.HasRoll)
        {
            // No roll step: no rolled date is produced, and the corpus says the two are equal.
            if (result.Rolled is not null)
            {
                problems.Add("the chain has no roll but the library produced a rolled date " + Show(result.Rolled));
            }

            if (expectedRolled != expected)
            {
                problems.Add("the chain has no roll but expected.rolled differs from expected.computed");
            }

            return;
        }

        if (result.RollReason is null)
        {
            problems.Add("the chain rolls but the result has no roll reason");
            return;
        }

        if (result.Rolled is not { } rolled || rolled != expectedRolled)
        {
            problems.Add("rolled " + Show(result.Rolled) + ", expected " + DateGoldenScenarios.Iso(expectedRolled));
            return;
        }

        CheckRollReason(problems, scenario, result, computed, rolled);
    }

    private static void CheckRollReason(List<string> problems, DateScenario scenario, DateResult result, LocalDate computed, LocalDate rolled)
    {
        var reason = result.RollReason!;
        var step = rolled >= computed ? 1 : -1;
        var between = new List<string>();
        for (var day = computed; day != rolled; day = day.PlusDays(step))
        {
            between.Add(DateGoldenScenarios.Iso(day));
        }

        if (!between.SequenceEqual(reason.SkippedDays.Select(d => DateGoldenScenarios.Iso(d.Date)), StringComparer.Ordinal))
        {
            problems.Add("the roll reason's skipped days are not exactly the days between the computed and the rolled date");
        }

        if (reason.Moved != (computed != rolled))
        {
            problems.Add("the roll reason's Moved flag disagrees with the computed and rolled dates");
        }

        if (reason.OutsideCoverageOn is not null)
        {
            problems.Add("the roll reached a day outside the calendar's coverage");
        }

        if (scenario.ExpectedRollReason is { } text)
        {
            foreach (Match named in IsoDate().Matches(text))
            {
                if (!between.Contains(named.Value, StringComparer.Ordinal))
                {
                    problems.Add("expected.rollReason names " + named.Value + ", which the roll did not step over");
                }
            }
        }
    }

    private static void CheckRecalculation(List<string> problems, DateScenario scenario, CalendarSet calendars)
    {
        if (!scenario.Expected.TryGetProperty("recalculation", out var recalculation)
            || !recalculation.GetProperty("before").TryGetProperty("calendarKnownAt", out _))
        {
            return;
        }

        foreach (var side in new[] { "before", "after" })
        {
            var state = recalculation.GetProperty(side);
            var asOf = DateGoldenScenarios.ParseInstant(state.GetProperty("calendarKnownAt").GetString()!);
            try
            {
                var result = DateGoldenScenarios.Compute(scenario, calendars, asOf);
                var expected = state.GetProperty("rolled").GetString();
                if (!string.Equals(expected, result.Rolled is { } rolled ? DateGoldenScenarios.Iso(rolled) : null, StringComparison.Ordinal))
                {
                    problems.Add("recalculation '" + side + "' (calendar known at " + state.GetProperty("calendarKnownAt").GetString() + ") rolled " + Show(result.Rolled) + ", expected " + expected);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                problems.Add("recalculation '" + side + "' threw " + ex.GetType().Name + ": " + ex.Message);
            }
        }
    }

    private static string Show(LocalDate? date) => date is { } value ? DateGoldenScenarios.Iso(value) : "null";

    [GeneratedRegex(@"\b[0-9]{4}-[0-9]{2}-[0-9]{2}\b", RegexOptions.CultureInvariant)]
    private static partial Regex IsoDate();
}
