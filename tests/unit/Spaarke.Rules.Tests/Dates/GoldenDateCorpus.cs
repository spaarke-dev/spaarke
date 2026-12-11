using System.Text.Json;
using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Tests.Dates;

/// <summary>
/// Loads the task 002 golden date corpus (<c>content/docketing/golden/date-edge-cases/case-*.json</c>) as scenarios, with its
/// fixture calendars (<c>calendars/FIX-*.json</c>, the task 001 calendar format, read by <see cref="CalendarLoader"/>), and maps
/// its flat chain notation onto the date library. The notation is the corpus's test notation (golden-case-v1), not the task 001
/// rule grammar: <c>anchor</c> sets the current date, later steps transform it, <c>as</c> saves a value and <c>refs</c>/<c>ref</c>/
/// <c>open</c>/<c>close</c> reuse saved values.
/// </summary>
/// <remarks>
/// <para>A scenario is a case or one of its variants. A variant inherits any of <c>inputs</c>, <c>operatorChain</c> and
/// <c>calendarRefs</c> it omits; a present <c>inputs</c> object REPLACES the case's inputs entirely (it is not merged). Its status
/// is the variant's when it narrows it, else the case's.</para>
/// <para><b>Mapping.</b> <c>roll</c> rolls on the named fixture calendar as of <c>inputs.calendarKnownAt</c> (every case with a
/// roll sets it). <c>notificationFiction</c> applies the fixture fiction <c>EPO.R126</c> of the scenario's calendar: the golden
/// kind names the entry the document date must select (<c>EPO-10-DAY</c> the plus-days entry, <c>EPO-7-DAY-EXCESS</c> the excess
/// entry), and the runner fails when the calendar selects the other one.</para>
/// </remarks>
internal static class GoldenDateCorpus
{
    /// <summary>The fiction code the fixture calendar FIX-EPO defines; the golden kinds are two entries of it.</summary>
    internal const string FixtureFictionCode = "EPO.R126";

    private static readonly Lazy<IReadOnlyList<GoldenScenario>> Loaded = new(Load);
    private static readonly Lazy<CalendarSet> LoadedCalendars = new(LoadCalendars);

    private static readonly IReadOnlyDictionary<string, NotificationFictionKind> GoldenFictionKinds = new Dictionary<string, NotificationFictionKind>(StringComparer.Ordinal)
    {
        ["EPO-10-DAY"] = NotificationFictionKind.DocumentDatePlusDays,
        ["EPO-7-DAY-EXCESS"] = NotificationFictionKind.DocumentDateWithExcessExtension,
    };

    /// <summary>Every scenario of the corpus, ordered by case file name, then variant order.</summary>
    public static IReadOnlyList<GoldenScenario> Scenarios => Loaded.Value;

    /// <summary>The fixture calendars, loaded and cross-checked by <see cref="CalendarSet.Load"/>.</summary>
    public static CalendarSet Calendars => LoadedCalendars.Value;

    public static string CorpusDirectory { get; } = Path.Combine(FindRepoRoot(), "content", "docketing", "golden", "date-edge-cases");

    /// <summary>
    /// Runs <paramref name="scenario"/>'s whole chain, roll included, and returns the result: <see cref="DateResult.Computed"/> is
    /// the value just before the roll (golden <c>expected.computed</c>), <see cref="DateResult.Rolled"/> the value after it
    /// (<c>expected.rolled</c>). <paramref name="calendarKnownAt"/> overrides the scenario's as-of instant (recalculation checks).
    /// </summary>
    public static DateResult Compute(GoldenScenario scenario, Instant? calendarKnownAt = null, CalendarBinding? binding = null)
    {
        var chain = DateChain.Empty;
        foreach (var step in scenario.Chain.EnumerateArray())
        {
            chain = Apply(chain, step, step.GetProperty("op").GetString()!, scenario, calendarKnownAt ?? scenario.CalendarKnownAt, binding);
        }

        return chain.ToResult();
    }

    private static DateChain Apply(DateChain chain, JsonElement step, string op, GoldenScenario scenario, Instant? calendarKnownAt, CalendarBinding? binding)
    {
        var saveAs = OptionalString(step, "as");
        switch (op)
        {
            case "anchor":
                if (step.TryGetProperty("actionFact", out var actionFact))
                {
                    return chain.Anchor(Anchor.ActionFactDate(actionFact.GetString()!), saveAs);
                }

                var anchor = step.TryGetProperty("firstNonEmpty", out var names)
                    ? Anchor.FirstNonEmpty(names.EnumerateArray().Select(n => n.GetString()!).ToArray(), scenario.Dates)
                    : Anchor.From(step.GetProperty("from").GetString()!, scenario.Dates);
                return chain.Anchor(anchor, saveAs);

            case "plus":
                if (step.TryGetProperty("periodFact", out var periodFact))
                {
                    _ = DateOperators.PlusStatedPeriod(chain.Current ?? default, periodFact.GetString()!);
                }

                return chain.Plus(Period(step), saveAs);

            case "minus":
                return chain.Minus(Period(step), saveAs);

            case "graceAfter":
                return chain.GraceAfter(Period(step), saveAs);

            case "endOfMonth":
                return chain.EndOfMonth(saveAs);

            case "anniversary":
                return chain.Anniversary(step.GetProperty("years").GetInt32(), LeapDayPolicy.February28, saveAs);

            case "earliestOf":
                return chain.EarliestOf(Names(step, "refs"), saveAs);

            case "latestOf":
                return chain.LatestOf(Names(step, "refs"), saveAs);

            case "cap":
                return chain.Cap(step.GetProperty("ref").GetString()!, saveAs);

            case "window":
                return chain.Window(step.GetProperty("open").GetString()!, step.GetProperty("close").GetString()!, saveAs);

            case "shiftDays":
                return chain.ShiftDays(step.GetProperty("days").GetInt32(), saveAs);

            case "notificationFiction":
                return ApplyFiction(chain, step, scenario, binding);

            case "roll":
                return ApplyRoll(chain, step, scenario, calendarKnownAt, binding);

            case "plusBusinessDays":
                _ = DateOperators.PlusBusinessDays(chain.Current ?? default, step.GetProperty("days").GetInt32(), step.GetProperty("calendar").GetString()!);
                return chain;

            case "nextFixedDate":
                _ = DateOperators.NextFixedDate(chain.Current ?? default, step.GetProperty("month").GetInt32(), step.GetProperty("day").GetInt32());
                return chain;

            default:
                throw new NotSupportedException(scenario.Id + ": the date library does not map '" + op + "'.");
        }
    }

    private static DateChain ApplyRoll(DateChain chain, JsonElement step, GoldenScenario scenario, Instant? calendarKnownAt, CalendarBinding? binding)
    {
        var mode = step.GetProperty("mode").GetString() switch
        {
            "forward" => RuleRollMode.Forward,
            "backward" => RuleRollMode.Backward,
            "none" => RuleRollMode.None,
            var other => throw new NotSupportedException(scenario.Id + ": roll mode '" + other + "' is outside the closed set."),
        };
        if (mode == RuleRollMode.None)
        {
            return chain.Roll(mode, null);
        }

        var asOf = calendarKnownAt ?? throw new InvalidOperationException(scenario.Id + ": a roll needs inputs.calendarKnownAt (corpus README).");
        return chain.Roll(mode, (binding?.Set ?? Calendars).AsOf(binding?.Map(step.GetProperty("calendar").GetString()!) ?? step.GetProperty("calendar").GetString()!, asOf));
    }

    private static DateChain ApplyFiction(DateChain chain, JsonElement step, GoldenScenario scenario, CalendarBinding? binding)
    {
        var goldenKind = step.GetProperty("kind").GetString()!;
        var expectedKind = GoldenFictionKinds.TryGetValue(goldenKind, out var kind)
            ? kind
            : throw new NotSupportedException(scenario.Id + ": golden fiction kind '" + goldenKind + "' is not mapped.");
        var calendar = scenario.CalendarRefs
            .Select(id => (binding?.Set ?? Calendars).Find(binding?.Map(id) ?? id)!)
            .Single(c => c.DefinesNotificationFiction(FixtureFictionCode));
        var documentDate = Anchor.From(step.GetProperty("documentDate").GetString()!, scenario.Dates);
        var receivedDate = OptionalString(step, "receivedDate") is { } received ? Anchor.From(received, scenario.Dates) : null;

        var next = chain.NotificationFiction(calendar, FixtureFictionCode, documentDate, receivedDate);
        var applied = next.ToResult().Trace[^1].Fiction;
        if (applied is not null && applied.Kind != expectedKind)
        {
            throw new InvalidOperationException(
                scenario.Id + ": the golden step says " + goldenKind + " but the document date selects the " + applied.Kind + " entry of " + FixtureFictionCode + ".");
        }

        return next;
    }

    private static DatePeriod Period(JsonElement step) => DatePeriod.Parse(step.GetProperty("period").GetString()!);

    private static string[] Names(JsonElement step, string property) =>
        step.GetProperty(property).EnumerateArray().Select(n => n.GetString()!).ToArray();

    private static string? OptionalString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static CalendarSet LoadCalendars()
    {
        var files = Directory.GetFiles(Path.Combine(CorpusDirectory, "calendars"), "*.json").Order(StringComparer.Ordinal);
        var result = CalendarSet.Load(files.Select(f => new CatalogSource(Path.GetFileName(f), File.ReadAllText(f))));
        return result.Value ?? throw new InvalidOperationException("The fixture calendars do not load: " + string.Join("; ", result.Errors));
    }

    private static IReadOnlyList<GoldenScenario> Load()
    {
        var scenarios = new List<GoldenScenario>();
        var files = Directory.GetFiles(CorpusDirectory, "case-*.json").Order(StringComparer.Ordinal);
        foreach (var file in files)
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            var root = document.RootElement;
            var caseId = root.GetProperty("id").GetString()!;
            var caseStatus = root.GetProperty("status").GetString()!;
            var phase = root.GetProperty("phase").GetInt32();
            var caseInputs = root.GetProperty("inputs").Clone();
            var caseChain = root.GetProperty("operatorChain").Clone();
            var caseRefs = root.GetProperty("calendarRefs").Clone();

            scenarios.Add(Scenario(caseId, null, caseStatus, phase, caseInputs, caseChain, caseRefs, root.GetProperty("expected")));

            if (root.TryGetProperty("variants", out var variants))
            {
                foreach (var variant in variants.EnumerateArray())
                {
                    scenarios.Add(Scenario(
                        caseId,
                        variant.GetProperty("key").GetString(),
                        OptionalString(variant, "status") ?? caseStatus,
                        phase,
                        variant.TryGetProperty("inputs", out var inputs) ? inputs.Clone() : caseInputs,
                        variant.TryGetProperty("operatorChain", out var chain) ? chain.Clone() : caseChain,
                        variant.TryGetProperty("calendarRefs", out var refs) ? refs.Clone() : caseRefs,
                        variant.GetProperty("expected")));
                }
            }
        }

        return scenarios;
    }

    private static GoldenScenario Scenario(
        string caseId, string? variantKey, string status, int phase, JsonElement inputs, JsonElement chain, JsonElement calendarRefs, JsonElement expected)
    {
        var dates = new Dictionary<string, LocalDate?>(StringComparer.Ordinal);
        if (inputs.TryGetProperty("dates", out var dateInputs))
        {
            foreach (var entry in dateInputs.EnumerateObject())
            {
                dates[entry.Name] = entry.Value.ValueKind == JsonValueKind.Null ? null : ParseDate(entry.Value.GetString()!);
            }
        }

        var missing = expected.TryGetProperty("missingAttributes", out var names)
            ? names.EnumerateArray().Select(n => n.GetString()!).ToArray()
            : [];
        var trace = expected.TryGetProperty("trace", out var lines)
            ? lines.EnumerateArray().Select(l => l.GetString()!).ToArray()
            : null;

        return new GoldenScenario(
            variantKey is null ? caseId : caseId + "/" + variantKey,
            status,
            phase,
            chain.Clone(),
            calendarRefs.EnumerateArray().Select(r => r.GetString()!).ToArray(),
            OptionalString(inputs, "calendarKnownAt") is { } knownAt ? ParseInstant(knownAt) : null,
            dates,
            OptionalString(expected, "computed") is { } computed ? ParseDate(computed) : null,
            OptionalString(expected, "rolled") is { } rolled ? ParseDate(rolled) : null,
            OptionalString(expected, "rollReason"),
            OptionalString(expected, "outcome"),
            missing,
            trace,
            expected.Clone());
    }

    internal static LocalDate ParseDate(string text) => LocalDatePattern.Iso.Parse(text).GetValueOrThrow();

    internal static Instant ParseInstant(string text) => InstantPattern.General.Parse(text).GetValueOrThrow();

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "content", "docketing", "golden", "date-edge-cases")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
               ?? throw new InvalidOperationException("Could not find content/docketing/golden/date-edge-cases above the test output directory.");
    }
}

/// <summary>One golden scenario: a case or a variant, with its effective status, inputs, chain and calendars.</summary>
internal sealed record GoldenScenario(
    string Id,
    string Status,
    int Phase,
    JsonElement Chain,
    IReadOnlyList<string> CalendarRefs,
    Instant? CalendarKnownAt,
    IReadOnlyDictionary<string, LocalDate?> Dates,
    LocalDate? ExpectedComputed,
    LocalDate? ExpectedRolled,
    string? ExpectedRollReason,
    string? ExpectedOutcome,
    IReadOnlyList<string> ExpectedMissing,
    IReadOnlyList<string>? ExpectedTrace,
    JsonElement Expected)
{
    /// <summary>The operator names of the chain, in order.</summary>
    public IReadOnlyList<string> Operators => Chain.EnumerateArray().Select(s => s.GetProperty("op").GetString()!).ToArray();

    /// <summary>The reason a runner must skip this scenario (reserved, unconfirmed or phase 3), or null when it must run.</summary>
    public string? SkipReason =>
        Status is "reserved" or "unconfirmed" ? Status
        : Phase == 3 ? "phase 3"
        : null;

    /// <summary>True when the chain applies a notification fiction.</summary>
    public bool NeedsNotificationFiction => Operators.Contains("notificationFiction", StringComparer.Ordinal);

    /// <summary>True when the chain has a roll step.</summary>
    public bool HasRoll => Operators.Contains("roll", StringComparer.Ordinal);
}

/// <summary>
/// Runs a scenario against another calendar set than the fixtures (task 204: the production calendars): <paramref name="Map"/>
/// turns a golden calendar id (FIX-USPTO) into the id in <paramref name="Set"/> (USPTO).
/// </summary>
internal sealed record CalendarBinding(CalendarSet Set, Func<string, string> Map);
