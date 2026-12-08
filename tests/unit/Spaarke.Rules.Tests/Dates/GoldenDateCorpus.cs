using System.Text.Json;
using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Dates;

namespace Spaarke.Rules.Tests.Dates;

/// <summary>
/// Loads the task 002 golden date corpus (<c>content/docketing/golden/date-edge-cases/case-*.json</c>) as scenarios, and maps its
/// flat chain notation onto the date library. The notation is the corpus's test notation (golden-case-v1), not the task 001 rule
/// grammar: <c>anchor</c> sets the current date, later steps transform it, <c>as</c> saves a value and <c>refs</c>/<c>ref</c>/
/// <c>open</c>/<c>close</c> reuse saved values.
/// </summary>
/// <remarks>
/// A scenario is a case or one of its variants. A variant inherits any of <c>inputs</c> and <c>operatorChain</c> it omits; a
/// present <c>inputs</c> object REPLACES the case's inputs entirely (it is not merged). Its status is the variant's when it
/// narrows it, else the case's.
/// </remarks>
internal static class GoldenDateCorpus
{
    private static readonly Lazy<IReadOnlyList<GoldenScenario>> Loaded = new(Load);

    /// <summary>Every scenario of the corpus, ordered by case file name, then variant order.</summary>
    public static IReadOnlyList<GoldenScenario> Scenarios => Loaded.Value;

    public static string CorpusDirectory { get; } = Path.Combine(FindRepoRoot(), "content", "docketing", "golden", "date-edge-cases");

    /// <summary>
    /// Runs <paramref name="scenario"/>'s chain up to (not including) its roll step and returns the computed result. The value just
    /// before the roll is the golden <c>expected.computed</c>. Roll and notificationFiction are task 104's and are not mapped.
    /// </summary>
    public static DateResult ComputeBeforeRoll(GoldenScenario scenario)
    {
        var chain = DateChain.Empty;
        var steps = scenario.Chain.EnumerateArray().ToList();
        for (var index = 0; index < steps.Count; index++)
        {
            var step = steps[index];
            var op = step.GetProperty("op").GetString()!;
            if (op == "roll")
            {
                if (index != steps.Count - 1)
                {
                    throw new InvalidOperationException(scenario.Id + ": a step follows the roll; 'computed' is then undefined.");
                }

                break;
            }

            chain = Apply(chain, step, op, scenario);
        }

        return chain.ToResult();
    }

    private static DateChain Apply(DateChain chain, JsonElement step, string op, GoldenScenario scenario)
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

            case "plusBusinessDays":
                _ = DateOperators.PlusBusinessDays(chain.Current ?? default, step.GetProperty("days").GetInt32(), step.GetProperty("calendar").GetString()!);
                return chain;

            case "nextFixedDate":
                _ = DateOperators.NextFixedDate(chain.Current ?? default, step.GetProperty("month").GetInt32(), step.GetProperty("day").GetInt32());
                return chain;

            default:
                throw new NotSupportedException(scenario.Id + ": the date library does not map '" + op + "' (task 104 owns roll and notificationFiction).");
        }
    }

    private static DatePeriod Period(JsonElement step) => DatePeriod.Parse(step.GetProperty("period").GetString()!);

    private static string[] Names(JsonElement step, string property) =>
        step.GetProperty(property).EnumerateArray().Select(n => n.GetString()!).ToArray();

    private static string? OptionalString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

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

            scenarios.Add(Scenario(caseId, null, caseStatus, phase, caseInputs, caseChain, root.GetProperty("expected")));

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
                        variant.GetProperty("expected")));
                }
            }
        }

        return scenarios;
    }

    private static GoldenScenario Scenario(string caseId, string? variantKey, string status, int phase, JsonElement inputs, JsonElement chain, JsonElement expected)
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
            dates,
            OptionalString(expected, "computed") is { } computed ? ParseDate(computed) : null,
            OptionalString(expected, "outcome"),
            missing,
            trace);
    }

    private static LocalDate ParseDate(string text) => LocalDatePattern.Iso.Parse(text).GetValueOrThrow();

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

/// <summary>One golden scenario: a case or a variant, with its effective status, inputs and chain.</summary>
internal sealed record GoldenScenario(
    string Id,
    string Status,
    int Phase,
    JsonElement Chain,
    IReadOnlyDictionary<string, LocalDate?> Dates,
    LocalDate? ExpectedComputed,
    string? ExpectedOutcome,
    IReadOnlyList<string> ExpectedMissing,
    IReadOnlyList<string>? ExpectedTrace)
{
    /// <summary>The operator names of the chain, in order.</summary>
    public IReadOnlyList<string> Operators => Chain.EnumerateArray().Select(s => s.GetProperty("op").GetString()!).ToArray();

    /// <summary>The reason a runner must skip this scenario (reserved, unconfirmed or phase 3), or null when it must run.</summary>
    public string? SkipReason =>
        Status is "reserved" or "unconfirmed" ? Status
        : Phase == 3 ? "phase 3"
        : null;

    /// <summary>True when the value before the roll needs notificationFiction, which task 104 implements.</summary>
    public bool NeedsNotificationFiction => Operators.TakeWhile(op => op != "roll").Contains("notificationFiction", StringComparer.Ordinal);
}
