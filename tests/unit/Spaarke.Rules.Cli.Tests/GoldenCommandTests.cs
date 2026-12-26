using System.Text.Json.Nodes;
using FluentAssertions;
using Xunit;

namespace Spaarke.Rules.Cli.Tests;

/// <summary>
/// <c>golden</c> (spec FR-02, FR-03): the date golden corpus and the fact golden fixtures. Exit 0 when every active scenario
/// passes; a scenario that is reserved, unconfirmed or phase 3 is skipped and counted, never counted as passing.
/// </summary>
public sealed class GoldenCommandTests
{
    // The committed corpus is read through a copy of catalog, calendars and golden (TempContent.Seed), never the live rules/ folder:
    // content tasks add rules there while these tests run, and a test must not pass or fail with them.

    [Fact(DisplayName = "golden: the committed corpus and fixtures exit 0 and report what ran and what was skipped")]
    public void RepositoryCorpus_ExitsZero()
    {
        using var content = TempContent.WithValidRule();

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Ok, run.Out + run.Err);
        run.Out.Should().Contain("Date golden:").And.Contain("0 failed");
        run.Out.Should().Contain("skipped, not passing - reserved").And.Contain("skipped, not passing - unconfirmed");
        run.Out.Should().Contain("Fact golden: 12 fixtures");
    }

    [Fact(DisplayName = "golden: the date suite runs every active scenario with its roll, and finds the corpus size the task 002 contract fixes (41 cases or more)")]
    public void DateSuite_RunsTheWholeCorpus()
    {
        using var content = TempContent.Seed();

        var run = Cli.Run("golden", content.Root, "--allow-no-rules");

        var line = run.Lines.Single(l => l.StartsWith("Date golden:", StringComparison.Ordinal));
        var cases = int.Parse(line.Split(' ')[2], System.Globalization.CultureInfo.InvariantCulture);
        cases.Should().BeGreaterThanOrEqualTo(41);
        line.Should().Contain("ran ").And.Contain("with a roll");
    }

    [Fact(DisplayName = "golden (negative): a wrong expected.computed in a temp copy exits 1 and names the scenario")]
    public void WrongExpectedComputed_ExitsOne()
    {
        using var content = TempContent.Seed();
        content.Edit("golden/date-edge-cases/case-001.json", root => root["expected"]!["computed"] = "1999-01-01");

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("error GOLDEN-DATE golden/date-edge-cases/case-001.json").And.Contain("case-001: computed 2027-06-30, expected 1999-01-01");
    }

    [Fact(DisplayName = "golden (negative): a wrong expected.rolled in a variant exits 1 and names the variant")]
    public void WrongExpectedRolledInVariant_ExitsOne()
    {
        using var content = TempContent.Seed();
        content.Edit("golden/date-edge-cases/case-001.json", root => root["variants"]![0]!["expected"]!["rolled"] = "1999-01-01");

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("case-001/aug31-plus-1m: rolled 2027-09-30, expected 1999-01-01");
    }

    [Fact(DisplayName = "golden: a reserved scenario is skipped, so a wrong expectation in it does not fail the run and it is counted as skipped")]
    public void ReservedScenario_IsSkippedNotPassed()
    {
        using var content = TempContent.Seed();
        content.Edit("golden/date-edge-cases/case-047.json", root => root["expected"]!["computed"] = "1999-01-01");

        var run = Cli.Run("golden", content.Root, "--allow-no-rules");

        run.Exit.Should().Be(ExitCodes.Ok, run.Out);
        run.Out.Should().Contain("case-047");
    }

    [Fact(DisplayName = "golden (negative): a date case file that is not JSON exits 1")]
    public void BrokenCaseFile_ExitsOne()
    {
        using var content = TempContent.Seed();
        content.Write("golden/date-edge-cases/case-001.json", "{ not json");

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("error GOLDEN-DATE").And.Contain("case-001.json");
    }

    [Fact(DisplayName = "golden (negative): a fact fixture that does not read exits 1 with GOLDEN-FACTS")]
    public void BrokenFactFixture_ExitsOne()
    {
        using var content = TempContent.Seed();
        content.Write("golden/facts/patent-us-continuation.json", "{ not json");

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("error GOLDEN-FACTS golden/facts/patent-us-continuation.json");
    }

    [Fact(DisplayName = "golden (negative): a fact fixture with no asOf exits 1, because a run may not read the clock")]
    public void FixtureWithoutAsOf_ExitsOne()
    {
        using var content = TempContent.Seed();
        content.Edit("golden/facts/patent-us-continuation.json", root => root.Remove("asOf"));

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("has no asOf");
    }

    [Fact(DisplayName = "golden (negative): a content folder without the golden folders exits 1, not 0")]
    public void MissingGoldenFolders_ExitsOne()
    {
        using var content = TempContent.Seed();
        Directory.Delete(Path.Combine(content.Root, "golden"), recursive: true);

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("golden/date-edge-cases").And.Contain("golden/facts");
    }

    [Fact(DisplayName = "golden (negative): a date corpus with no case file exits 1, because a suite that ran nothing proves nothing")]
    public void EmptyDateCorpus_ExitsOne()
    {
        using var content = TempContent.Seed();
        foreach (var file in Directory.GetFiles(Path.Combine(content.Root, "golden", "date-edge-cases"), "case-*.json"))
        {
            File.Delete(file);
        }

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("no active scenario");
    }

    [Fact(DisplayName = "golden (negative): a facts folder with no fixture exits 1")]
    public void EmptyFactsFolder_ExitsOne()
    {
        using var content = TempContent.Seed();
        foreach (var file in Directory.GetFiles(Path.Combine(content.Root, "golden", "facts"), "*.json"))
        {
            File.Delete(file);
        }

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("has no fixture");
    }

    [Fact(DisplayName = "golden: a fixture link without linkTypeCode is not a link (the one fact reader of Spaarke.Rules, as the BFF reads it), not a crash")]
    public void FixtureLinkWithoutCode_IsNotReadAsALink()
    {
        using var content = TempContent.WithValidRule();
        content.Edit("golden/facts/patent-us-continuation.json", root => root["links"] = JsonNode.Parse("""[ { "direction": "OUTGOING", "date": "2026-01-01" } ]"""));

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Ok, run.Out);
        run.Err.Should().NotContain("Internal error");
    }

    [Fact(DisplayName = "R4a-4: a fixture with a non-integer number reads as the BFF reads it (text), so the CLI and the BFF agree on the document")]
    public void FixtureWithNonIntegerNumber_ReadsAsTheBffReadsIt()
    {
        using var content = TempContent.WithValidRule();
        content.Edit("golden/facts/patent-us-continuation.json", root => root["claimsCount"] = 18.5);

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Ok, run.Out);
        run.Out.Should().Contain("12 evaluations, 0 failed");
    }

    [Fact(DisplayName = "R4a-4 (negative): a fixture in another contract MAJOR version does not read (exit 1), as the BFF refuses it")]
    public void FixtureOfAnotherMajorVersion_ExitsOne()
    {
        using var content = TempContent.WithValidRule();
        content.Edit("golden/facts/patent-us-continuation.json", root => root["contractVersion"] = "2.0.0");

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("error GOLDEN-FACTS golden/facts/patent-us-continuation.json").And.Contain("ip.contract.versionUnsupported");
    }

    [Fact(DisplayName = "golden (negative): a date corpus without its calendars folder exits 1 with a finding, not a crash")]
    public void MissingFixtureCalendars_ExitsOneWithoutCrashing()
    {
        using var content = TempContent.Seed();
        Directory.Delete(Path.Combine(content.Root, "golden", "date-edge-cases", "calendars"), recursive: true);

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("error GOLDEN-DATE golden/date-edge-cases");
        run.Err.Should().BeEmpty();
    }
    [Fact(DisplayName = "golden: with a rule in the release, every fixture is evaluated under its trigger")]
    public void FactSuite_EvaluatesFixturesUnderRuleTriggers()
    {
        using var content = TempContent.WithValidRule();

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Ok, run.Out);
        run.Out.Should().Contain("Fact golden: 12 fixtures, 1 rules with 1 trigger(s); 12 evaluations, 0 failed.");
    }

    [Fact(DisplayName = "R4a-5 (negative): a release with no rules evaluates nothing and exits 1, so an empty pass is not read as a result")]
    public void FactSuite_WithoutRules_ExitsOne()
    {
        using var content = TempContent.Seed();

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors, run.Out);
        run.Out.Should().Contain("nothing was evaluated").And.Contain("Rules evaluated: 0.").And.Contain("error GOLDEN-NO-RULES rules#").And.Contain("--allow-no-rules");
    }

    [Fact(DisplayName = "R4a-5: a rule evaluated by the per-rule suite counts, even when the fact suite evaluated nothing")]
    public void RuleEvaluatedOnlyByThePerRuleSuite_Counts()
    {
        using var content = TempContent.WithValidRule();
        foreach (var file in Directory.GetFiles(Path.Combine(content.Root, "golden", "facts"), "*.json"))
        {
            File.Delete(file);
        }

        var run = Cli.Run("golden", content.Root);

        run.Out.Should().Contain("; 0 evaluations").And.Contain("Rules evaluated: 1.");
        run.Out.Should().NotContain("GOLDEN-NO-RULES");
    }

    [Fact(DisplayName = "R4a-5: each suite reports the rules it evaluated; the date suite none")]
    public void Suites_ReportTheRulesTheyEvaluated()
    {
        using var content = TempContent.WithValidRule();
        var tree = ContentTree.Load(content.Root);

        Golden.FactGoldenSuite.Run(tree).RulesEvaluated.Should().Equal("US-PAT-OA-NONFINAL");
        Golden.RuleGoldenSuite.Run(tree).RulesEvaluated.Should().Equal("US-PAT-OA-NONFINAL");
        Golden.DateGoldenSuite.Run(tree.Root).RulesEvaluated.Should().BeEmpty();
    }

    [Fact(DisplayName = "405ad: the fact suite evaluates each trigger of a rule with a list")]
    public void FactSuite_EvaluatesEachTriggerOfAList()
    {
        using var one = TempContent.WithValidRule();
        using var two = TempContent.WithValidRule();
        two.Edit("rules/US/PAT/US-PAT-OA-NONFINAL.json", r => r["match"]!["trigger"] = new System.Text.Json.Nodes.JsonArray("US.PAT.OA.NONFINAL.MAILED", "US.PAT.ABANDONMENT.MAILED"));

        Golden.FactGoldenSuite.Run(ContentTree.Load(one.Root)).Summary[0].Should().Contain("1 rules with 1 trigger(s)");
        Golden.FactGoldenSuite.Run(ContentTree.Load(two.Root)).Summary[0].Should().Contain("1 rules with 2 trigger(s)");
    }

    [Fact(DisplayName = "R4a-5: --allow-no-rules lets a release with no rules pass, and the run still says nothing was evaluated")]
    public void FactSuite_WithoutRules_AllowedByTheFlag()
    {
        using var content = TempContent.Seed();

        var run = Cli.Run("golden", content.Root, "--allow-no-rules");

        run.Exit.Should().Be(ExitCodes.Ok, run.Out + run.Err);
        run.Out.Should().Contain("nothing was evaluated");
        run.Out.Should().NotContain("error GOLDEN-FACTS");
    }

    [Fact(DisplayName = "R4a-5: --allow-no-rules does not hide a fixture failure")]
    public void AllowNoRules_DoesNotHideAFixtureFailure()
    {
        using var content = TempContent.Seed();
        content.Write("golden/facts/patent-us-continuation.json", "{ not json");

        var run = Cli.Run("golden", content.Root, "--allow-no-rules");

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("error GOLDEN-FACTS golden/facts/patent-us-continuation.json");
    }

    [Fact(DisplayName = "golden: per-rule case files under golden/{JUR}/{AREA}/ are run (task 205), so a malformed one fails the run")]
    public void PerRuleCases_AreRun()
    {
        using var content = TempContent.Seed();
        content.Write("golden/US/PAT/US-PAT-OA-NONFINAL.cases.json", "{}");

        var run = Cli.Run("golden", content.Root, "--allow-no-rules");

        run.Exit.Should().Be(ExitCodes.Errors, run.Out);
        run.Out.Should().Contain("error GOLDEN-RULES golden/US/PAT/US-PAT-OA-NONFINAL.cases.json");
    }

    [Fact(DisplayName = "R4a-5 (negative): a rule file that does not parse is printed as a load finding and fails the run, not silently left out")]
    public void UnparseableRule_IsPrintedAndFails()
    {
        using var content = TempContent.WithValidRule();
        content.Write("rules/US/PAT/US-PAT-BROKEN.json", JsonNode.Parse("""{ "ruleKey": "x" }""")!.ToJsonString());

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors, run.Out);
        run.Out.Should().Contain("error LOAD-RULE rules/US/PAT/US-PAT-BROKEN.json");
        run.Out.Should().Contain("1 rules", "the rule that parsed is still evaluated");
        run.Err.Should().NotContain("Internal error");
    }

    [Fact(DisplayName = "R4a-5: the usage text names the golden option --allow-no-rules")]
    public void Usage_NamesAllowNoRules()
    {
        Cli.Run("--help").Out.Should().Contain("golden: [--allow-no-rules]");
    }

    [Fact(DisplayName = "R4a-5 (negative): a layout finding of the load is printed and fails the run")]
    public void LoadFinding_IsPrintedAndFails()
    {
        using var content = TempContent.WithValidRule();
        content.Write("catalog/nested/EXTRA.json", "{}");

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors, run.Out);
        run.Out.Should().Contain("error LAYOUT-FILE-NESTED catalog/nested/EXTRA.json");
    }
}
