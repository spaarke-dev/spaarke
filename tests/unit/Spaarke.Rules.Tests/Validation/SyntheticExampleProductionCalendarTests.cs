using System.Text.Json.Nodes;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Model;
using Spaarke.Rules.Validation;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Validation;

/// <summary>
/// The synthetic every-operator schema example against the production EPO calendar (task 108, hand-off from 107): the validator's
/// generated calendars make every fiction deemed, so they cannot see that the real <c>EPO.R126</c> is an excess-extension fiction from
/// 2023-11-01. The example's window ends before that date, so its fiction directly after the anchor is right (RV033).
/// </summary>
public sealed class SyntheticExampleProductionCalendarTests
{
    private const string Synthetic = "rule.valid.synthetic-operator-coverage.json";

    private static CalendarSet Production()
    {
        var files = Directory.GetFiles(RepoPath("content", "docketing", "calendars"), "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal);
        var result = CalendarSet.Load(files.Select(f => new CatalogSource(Path.GetFileName(f), File.ReadAllText(f))));
        return result.Value ?? throw new InvalidOperationException("The production calendars do not load: " + string.Join("; ", result.Errors));
    }

    private static IEnumerable<RuleDiagnostic> StepOrder(JsonObject rule) =>
        RuleValidator.Validate(rule.ToJsonString(), new RuleValidationContext { Calendars = Production() }).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.StepOrder);

    [Fact(DisplayName = "RV033 production calendar: the synthetic example passes against the real EPO calendar")]
    public void SyntheticExample_PassesAgainstTheRealEpoCalendar()
    {
        Assert.Empty(StepOrder(ExampleRule(Synthetic)));
    }

    [Fact(DisplayName = "RV033 production calendar (must fire): the same fiction position in a window from 2024 is reported")]
    public void SyntheticExample_InTheExcessWindow_IsReported()
    {
        var rule = ExampleRule(Synthetic);
        rule["effective"] = JsonNode.Parse("""{ "from": "2024-01-01" }""");

        var finding = Assert.Single(StepOrder(rule));
        Assert.Equal("/members/0/formula/1", finding.Pointer);
    }
}
