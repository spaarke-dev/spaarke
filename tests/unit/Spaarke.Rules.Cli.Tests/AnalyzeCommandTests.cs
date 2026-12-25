using FluentAssertions;
using Xunit;

namespace Spaarke.Rules.Cli.Tests;

/// <summary>
/// <c>analyze</c> (tasks 110 and 111 through task 200): the structural (SA1xx) and deep (SA2xx) checks together, each finding with
/// its check id, in check-id order; errors fail the run and the gap warnings do not.
/// </summary>
public sealed class AnalyzeCommandTests
{
    [Fact(DisplayName = "analyze: the committed seed exits 0")]
    public void Seed_ExitsZero()
    {
        var run = Cli.Run("analyze", RepoContent.Root);

        run.Exit.Should().Be(ExitCodes.Ok, run.Out + run.Err);
        run.Out.Should().Contain("0 error(s)");
    }

    [Fact(DisplayName = "analyze: a valid release exits 0 and prints its warnings with their check ids")]
    public void ValidRelease_PrintsWarningsWithCheckIds()
    {
        using var content = TempContent.WithValidRule();

        var run = Cli.Run("analyze", content.Root);

        run.Exit.Should().Be(ExitCodes.Ok, run.Out);
        run.Out.Should().Contain("warning SA113 catalog/US-PAT.json#/actionTypes/").And.Contain("warning SA114 catalog/US-PAT.json#/taskTypes/");
    }

    [Fact(DisplayName = "analyze (negative): a structural error (SA111, a trigger the catalog lacks) exits 1 with its check id and rule file")]
    public void StructuralError_ExitsOne()
    {
        using var content = TempContent.WithValidRule();
        content.Edit("rules/US/PAT/US-PAT-OA-NONFINAL.json", rule => rule["blockClosingActions"]![0]!["actionTypeCode"] = "US.PAT.NO.SUCH.ACTION");

        var run = Cli.Run("analyze", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("error SA111 rules/US/PAT/US-PAT-OA-NONFINAL.json#/blockClosingActions/0/actionTypeCode");
    }

    [Fact(DisplayName = "analyze (negative): a deep error (SA201, two rules that both match one Action in a Unique slot) exits 1")]
    public void DeepError_ExitsOne()
    {
        using var content = TempContent.WithValidRule();
        content.Write("rules/US/PAT/US-PAT-OA-NONFINAL-COPY.json", content.Read("rules/US/PAT/US-PAT-OA-NONFINAL.json").Replace("US-PAT-OA-NONFINAL", "US-PAT-OA-NONFINAL-COPY", StringComparison.Ordinal));

        var run = Cli.Run("analyze", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("error SA201 rules/US/PAT/US-PAT-OA-NONFINAL-COPY.json#/match");
    }

    [Fact(DisplayName = "analyze: SA1xx and SA2xx findings are reported together, in check-id order")]
    public void StructuralAndDeepFindings_AreInCheckIdOrder()
    {
        using var content = TempContent.WithValidRule();
        content.Write("rules/US/PAT/US-PAT-OA-NONFINAL-COPY.json", content.Read("rules/US/PAT/US-PAT-OA-NONFINAL.json").Replace("US-PAT-OA-NONFINAL", "US-PAT-OA-NONFINAL-COPY", StringComparison.Ordinal));

        var run = Cli.Run("analyze", content.Root);

        var ids = run.Lines
            .Where(l => l.StartsWith("error ", StringComparison.Ordinal) || l.StartsWith("warning ", StringComparison.Ordinal))
            .Select(l => l.Split(' ')[1])
            .ToList();
        ids.Should().Contain(["SA113", "SA114", "SA201"]);
        ids.Should().BeInAscendingOrder(StringComparer.Ordinal);
        ids.Distinct().Should().Contain(id => id.StartsWith("SA1", StringComparison.Ordinal)).And.Contain(id => id.StartsWith("SA2", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "analyze: a gap finding (SA212, a hole between two versions of one rule) stays a warning and does not fail the run")]
    public void GapFinding_IsAWarning()
    {
        using var content = TempContent.WithValidRule();
        content.Edit("rules/US/PAT/US-PAT-OA-NONFINAL.json", rule => rule["effective"] = System.Text.Json.Nodes.JsonNode.Parse("""{ "from": "2020-01-01", "to": "2020-12-31" }"""));
        content.Write(
            "rules/US/PAT/US-PAT-OA-NONFINAL-V2.json",
            content.Read("rules/US/PAT/US-PAT-OA-NONFINAL.json").Replace("\"version\":1", "\"version\":2", StringComparison.Ordinal).Replace("\"effective\":{\"from\":\"2020-01-01\",\"to\":\"2020-12-31\"}", "\"effective\":{\"from\":\"2022-01-01\"}", StringComparison.Ordinal));

        var run = Cli.Run("analyze", content.Root);

        run.Out.Should().Contain("warning SA212");
        run.Out.Should().NotContain("error SA");
        run.Exit.Should().Be(ExitCodes.Ok, run.Out);
    }

    [Fact(DisplayName = "analyze: --with-validator folds each validator/analysis pair (SA111 and RV050) into one line")]
    public void WithValidator_FoldsPairs()
    {
        using var content = TempContent.WithValidRule();
        content.Edit("rules/US/PAT/US-PAT-OA-NONFINAL.json", rule => rule["blockClosingActions"]![0]!["actionTypeCode"] = "US.PAT.NO.SUCH.ACTION");

        var plain = Cli.Run("analyze", content.Root);
        var folded = Cli.Run("analyze", content.Root, "--with-validator");

        plain.Out.Should().NotContain("RV050", "without --with-validator the validator does not run");
        folded.Exit.Should().Be(ExitCodes.Errors);
        folded.Out.Should().Contain("error SA111").And.Contain("(also RV050)");
        folded.Out.Should().NotContain("error RV050", "the validator's duplicate is folded into the analysis line");
        folded.Out.Split('\n').Count(l => l.Contains("US.PAT.NO.SUCH.ACTION", StringComparison.Ordinal)).Should().Be(1);
    }

    [Fact(DisplayName = "analyze: --with-validator still reports a validator finding the analysis does not repeat (RV026)")]
    public void WithValidator_KeepsUnpairedFindings()
    {
        using var content = TempContent.WithValidRule();
        content.Edit("rules/US/PAT/US-PAT-OA-NONFINAL.json", rule => rule["sources"] = new System.Text.Json.Nodes.JsonArray());

        var run = Cli.Run("analyze", content.Root, "--with-validator", "--stage", "load");

        run.Out.Should().Contain("warning RV026");
        run.Exit.Should().Be(ExitCodes.Ok, run.Out);
    }

    [Fact(DisplayName = "analyze (negative): a rule file that does not parse exits 1 (LOAD-RULE; RV001 with --with-validator)")]
    public void UnparseableRule_ExitsOne()
    {
        using var content = TempContent.WithValidRule();
        content.Copy(RepoContent.Example("rule.invalid.unknown-property.json"), "rules/US/PAT/US-PAT-BROKEN.json");

        var plain = Cli.Run("analyze", content.Root);
        var withValidator = Cli.Run("analyze", content.Root, "--with-validator");

        plain.Exit.Should().Be(ExitCodes.Errors);
        plain.Out.Should().Contain("error LOAD-RULE rules/US/PAT/US-PAT-BROKEN.json");
        withValidator.Exit.Should().Be(ExitCodes.Errors);
        withValidator.Out.Should().Contain("error RV001 rules/US/PAT/US-PAT-BROKEN.json").And.NotContain("LOAD-RULE");
    }

    [Fact(DisplayName = "analyze: the signal maps are passed in, so an Action type only a signal map uses is not reported unused (SA113)")]
    public void SignalMaps_AreInTheAnalysis()
    {
        using var without = TempContent.WithValidRule();
        using var with = TempContent.WithValidRule();
        foreach (var code in new[] { "US.PAT.OA.FINAL.MAILED", "US.PAT.ALLOWANCE.MAILED" })
        {
            with.AddActionType(code);
            without.AddActionType(code);
        }

        with.Copy(RepoContent.Example("signal-map.valid.us-pat.json"), "signal-map/US-PAT.json");

        var runWithout = Cli.Run("analyze", without.Root);
        var runWith = Cli.Run("analyze", with.Root);

        var unusedWithout = runWithout.Lines.Count(l => l.Contains("SA113", StringComparison.Ordinal));
        var unusedWith = runWith.Lines.Count(l => l.Contains("SA113", StringComparison.Ordinal));
        unusedWith.Should().BeLessThan(unusedWithout, "the example signal map maps Action types the rule does not use");
    }

    [Fact(DisplayName = "analyze: --ip-filing-types reads the IP filing-type export, and a code not in it is reported (SA143)")]
    public void IpFilingTypes_AreChecked()
    {
        using var content = TempContent.WithValidRule();
        content.Edit(
            "rules/US/PAT/US-PAT-OA-NONFINAL.json",
            rule => rule["match"]!["tests"]!.AsArray().Add(System.Text.Json.Nodes.JsonNode.Parse("""{ "attr": "asset.filingType.code", "test": "in", "values": ["US-PAT-NOT-A-CODE"] }""")));
        var list = Path.Combine(content.Root, "ip-filing-types.json");
        File.WriteAllText(list, """{ "table": "sprk_ipfilingtype_ref", "rows": [ { "sprk_code": "US-PAT-UTIL", "sprk_contentversion": "1.0.0" } ] }""");

        var checkedRun = Cli.Run("analyze", content.Root, "--ip-filing-types", list);
        var unchecked_ = Cli.Run("analyze", content.Root);

        checkedRun.Out.Should().Contain("error SA143");
        checkedRun.Exit.Should().Be(ExitCodes.Errors);
        unchecked_.Out.Should().NotContain("SA143", "without the IP list a filing-type code is not checked while loading");
    }
}
