using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Model;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Properties;

/// <summary>
/// A seeded, deterministic sample generator for the property and metamorphic suites (task 113). No property-testing library is used:
/// <c>Directory.Packages.props</c> does not exist and the test project references neither FsCheck nor CsCheck, so adding one is an
/// escalation (ADR-029). <see cref="Random"/> with a fixed seed gives the same samples on every run and machine, so a failure is
/// reproducible from the seed and sample number in its message.
/// </summary>
internal sealed class Gen(int seed)
{
    private readonly Random _random = new(seed);

    internal int Int(int minInclusive, int maxInclusive) => _random.Next(minInclusive, maxInclusive + 1);

    internal bool Chance(int percent) => _random.Next(100) < percent;

    internal T Pick<T>(IReadOnlyList<T> items) => items[_random.Next(items.Count)];

    /// <summary>A date in [<paramref name="min"/>, <paramref name="max"/>], one in three moved to a month end, a February end, a year end or a month start (where month arithmetic clamps).</summary>
    internal LocalDate Date(LocalDate min, LocalDate max)
    {
        var span = NodaTime.Period.Between(min, max, PeriodUnits.Days).Days;
        var date = min.PlusDays(_random.Next(span + 1));
        if (Chance(35))
        {
            date = Int(0, 3) switch
            {
                0 => date.With(DateAdjusters.EndOfMonth),
                1 => new LocalDate(date.Year, 2, CalendarSystem.Iso.GetDaysInMonth(date.Year, 2)),
                2 => new LocalDate(date.Year, 12, 31),
                _ => date.With(DateAdjusters.StartOfMonth),
            };
        }

        return date < min ? min : date > max ? max : date;
    }

    /// <summary>
    /// Two ordered dates in [<paramref name="min"/>, <paramref name="max"/>]: usually close together (a few days, across a month end
    /// half the time), where an order inversion shows; sometimes far apart.
    /// </summary>
    internal (LocalDate Early, LocalDate Late) DatePair(LocalDate min, LocalDate max)
    {
        var early = Date(min, max.PlusDays(-60));
        var late = Int(0, 9) switch
        {
            < 5 => early.PlusDays(Int(0, 3)),
            < 8 => early.PlusDays(Int(0, 60)),
            _ => Date(early, max),
        };
        return (early, late);
    }

    /// <summary>A non-zero period: usually one component (as content writes them), sometimes a mix of all four.</summary>
    internal DatePeriod Period()
    {
        int[] parts = Int(0, 4) switch
        {
            0 => [Int(1, 30), 0, 0, 0],
            1 => [0, Int(1, 30), 0, 0],
            2 => [0, 0, Int(1, 8), 0],
            3 => [0, 0, 0, Int(1, 400)],
            _ => [Int(0, 3), Int(0, 18), Int(0, 4), Int(0, 40)],
        };
        if (parts.All(p => p == 0))
        {
            parts[1] = 1;
        }

        var text = new StringBuilder("P");
        var units = "YMWD";
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i] != 0)
            {
                text.Append(parts[i].ToString(CultureInfo.InvariantCulture)).Append(units[i]);
            }
        }

        return DatePeriod.Parse(text.ToString());
    }
}

/// <summary>A property that a sample falsified; the message names the seed and the sample.</summary>
internal sealed class PropertyFalsifiedException(string message, Exception inner) : Exception(message, inner);

internal static class Property
{
    /// <summary>Checks <paramref name="check"/> on <paramref name="samples"/> samples of <paramref name="generate"/> from <paramref name="seed"/>; the first failure is reported with its sample.</summary>
    internal static void ForAll<T>(int seed, int samples, Func<Gen, T> generate, Action<T> check)
    {
        var gen = new Gen(seed);
        for (var i = 0; i < samples; i++)
        {
            var sample = generate(gen);
            try
            {
                check(sample);
            }
            catch (Exception ex)
            {
                throw new PropertyFalsifiedException(
                    "Falsified at sample " + i.ToString(CultureInfo.InvariantCulture) + " (seed " + seed.ToString(CultureInfo.InvariantCulture) + "): " + Show(sample) + "\n" + ex.Message,
                    ex);
            }
        }
    }

    /// <summary>A sample as invariant text: dates as ISO, tuples and lists element by element.</summary>
    internal static string Show(object? value) => value switch
    {
        null => "null",
        LocalDate date => date.ToString("uuuu-MM-dd", CultureInfo.InvariantCulture),
        string text => text,
        System.Runtime.CompilerServices.ITuple tuple => "(" + string.Join(", ", Enumerable.Range(0, tuple.Length).Select(i => Show(tuple[i]))) + ")",
        System.Collections.IEnumerable items => "[" + string.Join(", ", items.Cast<object?>().Select(Show)) + "]",
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };
}

/// <summary>Shared inputs of the property and metamorphic suites: the production calendars and the US spike drafts.</summary>
internal static class SuiteInputs
{
    internal const string Uspto = "USPTO";
    internal const string Epo = "EPO";

    private static readonly Lazy<CalendarSet> Production = new(() =>
    {
        var files = Directory.GetFiles(RepoPath("content", "docketing", "calendars"), "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal);
        var result = CalendarSet.Load(files.Select(f => new CatalogSource(Path.GetFileName(f), File.ReadAllText(f))));
        return result.Value ?? throw new InvalidOperationException("The production calendars do not load: " + string.Join("; ", result.Errors));
    });

    /// <summary>The production calendars of task 204 (<c>content/docketing/calendars/</c>), read-only.</summary>
    internal static CalendarSet ProductionCalendars => Production.Value;

    /// <summary>The as-of instant the properties look the production calendars up at.</summary>
    internal static readonly Instant KnownAtNow = Instant.FromUtc(2026, 12, 8, 0, 0);

    /// <summary>The US DeadlineFamily spike drafts (task 004), as JSON, in ordinal file order.</summary>
    internal static IReadOnlyList<JsonObject> UsDeadlineDrafts() =>
        Directory.EnumerateFiles(RepoPath("content", "docketing", "drafts", "spike", "US"), "*.json")
            .Order(StringComparer.Ordinal)
            .Select(path => JsonNode.Parse(File.ReadAllText(path))!.AsObject())
            .Where(rule => rule["ruleType"]!.GetValue<string>() == "DeadlineFamily")
            .ToList();

    /// <summary>Every Action type code the rule answers: its trigger is one code, or a list of them (task 405ad).</summary>
    internal static IReadOnlyList<string> Triggers(JsonObject rule) => ((ActionTypeTrigger)RuleJson.Parse(rule.ToJsonString()).Match.Trigger).Codes;

    /// <summary>
    /// Weekend-only office calendars (Saturday and Sunday) under <paramref name="ids"/>, covering 1990 to 2090, with
    /// <paramref name="closedDays"/> recorded at the given instants: a calendar with no holidays, so a date shift that keeps the
    /// weekday keeps every roll.
    /// </summary>
    internal static CalendarSet WeekendOnly(IEnumerable<string> ids, params (LocalDate Date, Instant RecordedAt)[] closedDays)
    {
        var sources = ids.Select(id =>
        {
            var json = new JsonObject
            {
                ["schemaVersion"] = "1.0",
                ["calendarId"] = id,
                ["office"] = "US",
                ["kind"] = "office",
                ["timeZone"] = "America/New_York",
                ["calendarVersion"] = "2099.1",
                ["description"] = "Property-suite calendar: weekends only (task 113).",
                ["assurance"] = "authored-draft",
                ["coverage"] = new JsonObject { ["from"] = "1990-01-01", ["to"] = "2090-12-31" },
                ["weekendDays"] = new JsonArray("SATURDAY", "SUNDAY"),
                ["sources"] = new JsonArray(new JsonObject { ["id"] = "TEST", ["title"] = "Synthetic test calendar", ["url"] = "https://example.invalid/" }),
                ["closedDays"] = new JsonArray(closedDays.Select(d => (JsonNode)new JsonObject
                {
                    ["date"] = d.Date.ToString("uuuu-MM-dd", CultureInfo.InvariantCulture),
                    ["label"] = "Synthetic closure",
                    ["sourceRef"] = "TEST",
                    ["recordedAt"] = d.RecordedAt.ToString("uuuu-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                }).ToArray()),
            };
            return new CatalogSource(id + ".json", json.ToJsonString());
        });

        var result = CalendarSet.Load(sources.ToList());
        return result.Value ?? throw new InvalidOperationException("The synthetic calendars do not load: " + string.Join("; ", result.Errors));
    }
}
