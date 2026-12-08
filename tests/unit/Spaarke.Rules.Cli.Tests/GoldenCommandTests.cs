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
    [Fact(DisplayName = "golden: the committed corpus and fixtures exit 0 and report what ran and what was skipped")]
    public void RepositoryCorpus_ExitsZero()
    {
        var run = Cli.Run("golden", RepoContent.Root);

        run.Exit.Should().Be(ExitCodes.Ok, run.Out + run.Err);
        run.Out.Should().Contain("Date golden:").And.Contain("0 failed");
        run.Out.Should().Contain("skipped, not passing - reserved").And.Contain("skipped, not passing - unconfirmed");
        run.Out.Should().Contain("Fact golden: 11 fixtures");
    }

    [Fact(DisplayName = "golden: the date suite runs every active scenario with its roll, and finds the corpus size the task 002 contract fixes (41 cases or more)")]
    public void DateSuite_RunsTheWholeCorpus()
    {
        var run = Cli.Run("golden", RepoContent.Root);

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

        var run = Cli.Run("golden", content.Root);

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

    [Fact(DisplayName = "golden (negative): a fixture link without linkTypeCode is a fixture failure (exit 1), not a crash")]
    public void FixtureLinkWithoutCode_ExitsOneWithoutCrashing()
    {
        using var content = TempContent.Seed();
        content.Edit("golden/facts/patent-us-continuation.json", root => root["links"] = JsonNode.Parse("""[ { "date": "2026-01-01" } ]"""));

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("error GOLDEN-FACTS golden/facts/patent-us-continuation.json").And.Contain("no linkTypeCode");
        run.Err.Should().NotContain("Internal error");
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
        run.Out.Should().Contain("Fact golden: 11 fixtures, 1 rules with 1 trigger(s); 11 evaluations, 0 failed.");
    }

    [Fact(DisplayName = "golden: a release with no rules says nothing was evaluated, so an empty pass is not read as a result")]
    public void FactSuite_WithoutRules_SaysSo()
    {
        var run = Cli.Run("golden", RepoContent.Root);

        run.Out.Should().Contain("nothing was evaluated");
    }

    [Fact(DisplayName = "golden: per-rule case files under golden/{JUR}/{AREA}/ are reported as not run")]
    public void PerRuleCases_AreReportedAsNotRun()
    {
        using var content = TempContent.Seed();
        content.Write("golden/US/PAT/US-PAT-OA-NONFINAL.cases.json", "{}");

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Ok, run.Out);
        run.Out.Should().Contain("Per-rule golden cases: 1 file(s)");
    }

    [Fact(DisplayName = "golden: a rule file that does not parse is left out of the fact suite, not a crash")]
    public void UnparseableRule_DoesNotCrashTheFactSuite()
    {
        using var content = TempContent.Seed();
        content.Write("rules/US/PAT/US-PAT-BROKEN.json", JsonNode.Parse("""{ "ruleKey": "x" }""")!.ToJsonString());

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Ok, run.Out);
        run.Out.Should().Contain("0 rules");
    }
}
