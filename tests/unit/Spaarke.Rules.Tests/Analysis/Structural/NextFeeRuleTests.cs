using System.Text.Json.Nodes;
using Spaarke.Rules.Analysis;
using Spaarke.Rules.Model;
using Spaarke.Rules.Tests.Validation;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.RenewalFixtures;

namespace Spaarke.Rules.Tests.Analysis.Structural;

/// <summary>
/// Task 405ad, rule 20, on the six next-fee rules and the catalogs of the content: a next-fee rule answers the notPayableAction of its due Task
/// type, and never counts from the date of the Action that starts it. The boundaries of both checks are in <see cref="StructuralCases"/>.
/// </summary>
public sealed class NextFeeRuleTests
{
    public static TheoryData<string> NextFeeRules() => new()
    {
        "US-PAT-MAINT-FEE-NEXT",
        "US-PAT-MAINT-FEE-DISCOUNTED-NEXT",
        "US-PAT-MAINT-FEE-REISSUE-NEXT",
        "US-PAT-MAINT-FEE-REISSUE-DISCOUNTED-NEXT",
        "US-TM-RENEWAL-NEXT",
        "US-TM-S71-TEN-YEAR-NEXT",
    };

    private static readonly string[] Checks = [StructuralChecks.NextFeeLeavesOutNotPayable, StructuralChecks.NextFeeBaseIsActionDate];

    /// <summary>What the two checks say of <paramref name="rule"/> beside <paramref name="catalog"/>, the content's catalogs when none is given.</summary>
    private static IReadOnlyList<(string Check, string Pointer, ContentSeverity Severity)> Findings(JsonObject rule, CatalogSet? catalog = null) =>
        StructuralChecks.Run(new AnalysisInput { Rules = [new AnalysisRuleFile("rule.json", RuleJson.Parse(rule.ToJsonString()))], Catalog = catalog ?? Catalog })
            .Findings.Where(f => Checks.Contains(f.CheckId, StringComparer.Ordinal)).Select(f => (f.CheckId, f.Pointer, f.Severity)).ToList();

    private static CatalogTaskType DueTaskType(JsonObject rule) => Catalog.FindTaskType(rule["cycle"]!["dueTaskType"]!.GetValue<string>())!;

    private static JsonObject OnThePaidActionAlone(string ruleKey)
    {
        var rule = ContentRule(ruleKey);
        rule["match"]!["trigger"] = DueTaskType(rule).FindOutcome(ContentCompletionOutcome.Completed)!.CompletionActionCode;
        return rule;
    }

    [Theory(DisplayName = "405ad: each next-fee rule of the content answers the paid or filed and the Not payable Action of its due Task type, and passes both checks")]
    [MemberData(nameof(NextFeeRules))]
    public void NextFeeRule_OfTheContent_IsQuiet(string ruleKey)
    {
        var rule = ContentRule(ruleKey);
        var taskType = DueTaskType(rule);

        Assert.NotNull(taskType.NotPayableActionCode);
        Assert.Equal(taskType.SettlingActionCodes, Assert.IsType<ActionTypeTrigger>(RuleJson.Parse(rule.ToJsonString()).Match.Trigger).Codes);
        Assert.Empty(Findings(rule));
    }

    [Fact(DisplayName = "405ad: the six are every CycleSchedule rule of the content that the paid or filed Action of its due Task type starts")]
    public void TheSixAreEveryNextFeeRule() =>
        Assert.Equal(
            NextFeeRules().Select(row => (string)row[0]).Order(StringComparer.Ordinal),
            RenewalRules().Where(r => r["ruleType"]!.GetValue<string>() == "CycleSchedule")
                .Where(r => ((ActionTypeTrigger)RuleJson.Parse(r.ToJsonString()).Match.Trigger).Answers(DueTaskType(r).FindOutcome(ContentCompletionOutcome.Completed)!.CompletionActionCode!))
                .Select(r => r["ruleKey"]!.GetValue<string>()).Order(StringComparer.Ordinal));

    [Theory(DisplayName = "405ad: a next-fee rule that leaves out the notPayableAction of its due Task type is refused")]
    [MemberData(nameof(NextFeeRules))]
    public void NextFeeRule_LeavesOutTheNotPayableAction_IsRefused(string ruleKey) =>
        Assert.Equal((StructuralChecks.NextFeeLeavesOutNotPayable, "/match/trigger", ContentSeverity.Error), Assert.Single(Findings(OnThePaidActionAlone(ruleKey))));

    [Theory(DisplayName = "405ad: a next-fee rule on the paid or filed Action alone is fine when its due Task type has no notPayableAction")]
    [MemberData(nameof(NextFeeRules))]
    public void NextFeeRule_TaskTypeWithoutTheMember_IsQuiet(string ruleKey)
    {
        var without = CatalogSet.Create(Catalog.Documents.Select(d => new KeyValuePair<string, CatalogDocument>(
            d.CatalogId, d with { TaskTypes = [.. d.TaskTypes.Select(t => t with { NotPayableActionCode = null })] })).ToList()).Value!;

        Assert.Empty(Findings(OnThePaidActionAlone(ruleKey), without));
    }

    [Theory(DisplayName = "405ad: a next-fee rule that counts from the date of the Action is refused")]
    [MemberData(nameof(NextFeeRules))]
    public void NextFeeRule_BaseIsTheActionsDate_IsRefused(string ruleKey) =>
        Assert.Equal((StructuralChecks.NextFeeBaseIsActionDate, "/cycle/base/kind", ContentSeverity.Error), Assert.Single(Findings(FromTheActionsDate(ruleKey))));

    [Theory(DisplayName = "405ad: a first-fee rule may count from the date of the Action")]
    [MemberData(nameof(NextFeeRules))]
    public void FirstFeeRule_BaseIsTheActionsDate_IsQuiet(string ruleKey) =>
        Assert.Empty(Findings(FromTheActionsDate(ruleKey[..^"-NEXT".Length])));

    private static JsonObject FromTheActionsDate(string ruleKey)
    {
        var rule = ContentRule(ruleKey);
        rule["cycle"]!["base"] = JsonNode.Parse("{ \"kind\": \"actionBaseDate\" }");
        return rule;
    }
}
