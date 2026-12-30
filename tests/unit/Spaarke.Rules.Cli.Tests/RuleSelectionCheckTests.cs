using FluentAssertions;
using NodaTime;
using Spaarke.Rules.Cli.Golden;
using Spaarke.Rules.Evaluation;
using Xunit;

namespace Spaarke.Rules.Cli.Tests;

/// <summary>
/// Issue #4435: the golden check that the rules the hosts select give the plan of the whole release. Real content never fails it, so its
/// failing branch is tested here with a lookup that misses the rule.
/// </summary>
public sealed class RuleSelectionCheckTests : IClassFixture<Bundle.FullReleaseEvaluationTests.Release>
{
    private readonly Bundle.FullReleaseEvaluationTests.Release _release;

    public RuleSelectionCheckTests(Bundle.FullReleaseEvaluationTests.Release release)
    {
        _release = release;
    }

    [Fact(DisplayName = "Rule selection check: passes with the release's lookup, and fails with one that misses the rule that fires")]
    public void Passes_AndFailsWhenARuleIsMissed()
    {
        var date = new LocalDate(2027, 3, 1);
        var context = new EvaluationContext
        {
            Action = new EvaluationAction { ActionId = "selection", TypeCode = "ACTION.FIRST_EXAMINERS_REPORT_RECEIVED", BaseDate = date },
            Facts = FactSnapshot.Create(
            [
                new("asset.office.st3Code", FactValue.OfText("GB")),
                new("asset.ipType", FactValue.OfText("PATENT")),
                new("asset.filingType.code", FactValue.OfText("XX-PAT-APP")),
            ]),
            Rules = _release.Rules,
            Calendars = _release.Tree.Calendars,
            Parameters = _release.Tree.Parameters,
            Catalog = _release.Tree.Catalog,
            Settings = new EvaluationSettings { EngineVersion = "cli-test" },
            AsOf = date,
            CalendarKnownAt = Instant.FromUtc(2027, 3, 1, 0, 0),
        };
        var plan = Evaluator.Evaluate(context);
        var missing = _release.Rules.Where(r => r.Document.RuleKey != "GB-PAT-L2910").ToList();

        RuleSelectionCheck.Problem(plan, context, ActionRuleLookup.Build(_release.Rules)).Should().BeNull();
        RuleSelectionCheck.Problem(plan, context, ActionRuleLookup.Build(missing)).Should().Contain("another plan");
    }
}
