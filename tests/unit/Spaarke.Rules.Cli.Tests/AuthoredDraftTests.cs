using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Spaarke.Rules.Cli.Tests;

/// <summary>
/// The authored drafts (<c>content/docketing/drafts/authored/</c>): rules written new, not yet in <c>rules/</c>. They are assembled in a temp folder
/// with the curated content and the draft catalogs, as a later release cut would, so that the validator, the static analysis and the golden suite
/// judge them; the content CLI itself does not read the folder.
/// </summary>
public sealed partial class AuthoredDraftTests
{
    private static readonly string Authored = Path.Combine(RepoContent.Root, "drafts", "authored");

    [Fact(DisplayName = "Authored drafts: every rule is included by assemble without a finding, and every golden case passes")]
    public void EveryRule_AssemblesAndPassesItsGoldenCases()
    {
        using var output = TempContent.Empty();
        var tree = Assemble(output);

        var coverage = JsonNode.Parse(File.ReadAllText(Path.Combine(tree, "coverage.json")))!;
        var rules = coverage["rules"]!.AsArray();
        rules.Should().HaveCount(RuleFiles().Count).And.NotBeEmpty();
        rules.Where(rule => !rule!["included"]!.GetValue<bool>()).Select(rule => rule!.ToJsonString()).Should().BeEmpty();

        var run = Cli.Run("golden", tree);

        run.Exit.Should().Be(ExitCodes.Ok, string.Join('\n', run.Lines.Where(line => line.StartsWith("error", StringComparison.Ordinal))));
    }

    [Fact(DisplayName = "Authored drafts (negative): a golden date moved by one day fails the run and names the case")]
    public void WrongGoldenDate_Fails()
    {
        using var output = TempContent.Empty();
        var tree = Assemble(output);
        output.Edit("tree/golden/GB/PAT-ANNUITY/GB-PAT-ANNUITY.json", file => file["cases"]![0]!["expect"]!["renewals"]![0]!["graceEnd"] = "2024-10-01");

        var run = Cli.Run("golden", tree);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("GB-PAT-ANNUITY.json").And.Contain("year-five-easter");
    }

    [Fact(DisplayName = "Authored drafts: a golden case that plans nothing says why: the missing facts, not started, the scope, or the kind of the rule's own answer")]
    public void EveryNegativeCase_SaysWhy()
    {
        var silent = Directory.EnumerateFiles(Path.Combine(Authored, "golden"), "*.json", SearchOption.AllDirectories)
            .SelectMany(file => Read(file)["cases"]!.AsArray().Select(item => (Name: Path.GetFileNameWithoutExtension(file) + "/" + item!["key"], Expect: item["expect"]!.AsObject())))
            .Where(c => c.Expect["tasks"]!.AsArray().Count == 0 && c.Expect["renewals"] is not JsonArray { Count: > 0 })
            .Where(c => new[] { "missingFacts", "notStarted", "scopeOff", "reason" }.All(name => c.Expect[name] is null))
            .Select(c => c.Name);

        silent.Should().BeEmpty();
    }

    [Theory(DisplayName = "Authored drafts (negative): a golden case with another reason, or without a passed-over period, fails and names the case")]
    [InlineData("neg-pct-application-not-recorded", "reason", "FirstApplicationTypeNotCounted expected")]
    [InlineData("year-six-passed-over", "passedOver", "period:6 payable until 2023-09-30")]
    public void WrongReason_Fails(string key, string member, string said)
    {
        using var output = TempContent.Empty();
        var tree = Assemble(output);
        output.Edit("tree/golden/DE/PAT-ANNUITY/DE-PAT-ANNUITY-VALIDATION.json", file =>
        {
            var item = file["cases"]!.AsArray().Single(c => c!["key"]!.GetValue<string>() == key)!;
            if (member == "reason")
            {
                item["facts"]!["asset.parentChain.firstApplication.filingTypeCode"] = null; // the plan now says that the type is missing
            }
            else
            {
                item["expect"]!.AsObject().Remove(member);
            }
        });

        var run = Cli.Run("golden", tree);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain(key).And.Contain(said);
    }

    [Fact(DisplayName = "Authored drafts: every rule is an authored draft that cites its sources and says it is not verified, and every gap it names is explained")]
    public void EveryRule_SaysWhatItIs()
    {
        var explained = GapRow().Matches(File.ReadAllText(Path.Combine(Authored, "README.md"))).Select(row => row.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        explained.Add("MG-01"); // defined in task-203-migration-full.md, as the README says
        foreach (var file in RuleFiles())
        {
            var rule = Read(file);
            rule["assurance"]!.GetValue<string>().Should().Be("authored-draft", file);
            rule["description"]!.GetValue<string>().Should().StartWith("Draft - not counsel-verified.", file);
            rule["sources"]!.AsArray().Should().NotBeEmpty(file);
            rule["gaps"]!.AsArray().Select(gap => gap!.GetValue<string>()).Should().NotBeEmpty(file).And.BeSubsetOf(explained, file);
        }
    }

    [Fact(DisplayName = "Authored drafts: a -NEXT rule has the cycle, scope, tests and slot of its start rule, so a payment never changes the series")]
    public void NextRule_IsTheSameSeries()
    {
        var rules = RuleFiles().Select(Read).ToDictionary(rule => rule["ruleKey"]!.GetValue<string>(), StringComparer.Ordinal);
        var starts = rules.Keys.Where(key => !key.EndsWith("-NEXT", StringComparison.Ordinal)).ToList();
        rules.Should().HaveCount(starts.Count * 2);
        foreach (var key in starts)
        {
            var (start, next) = (rules[key], rules[key + "-NEXT"]);
            foreach (var part in new[] { "cycle", "scope", "slot", "effective", "gaps" })
            {
                JsonNode.DeepEquals(start[part], next[part]).Should().BeTrue(key + " and its -NEXT rule must have the same " + part);
            }

            JsonNode.DeepEquals(start["match"]!["tests"], next["match"]!["tests"]).Should().BeTrue(key + " and its -NEXT rule must take the same rights");
        }
    }

    private static List<string> RuleFiles() =>
        Directory.EnumerateFiles(Path.Combine(Authored, "rules"), "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList();

    private static JsonObject Read(string file) => JsonNode.Parse(File.ReadAllText(file))!.AsObject();

    /// <summary>Assembles into <c>tree/</c> of <paramref name="output"/> and adds the golden cases of the curated and the authored rules.</summary>
    private static string Assemble(TempContent output)
    {
        // Their catalog holds only stage codes, which assemble takes from a curated catalog, not from a draft one.
        var content = Path.Combine(output.Root, "content");
        foreach (var folder in new[] { "calendars", "catalog", "parameters", "signal-map", "rules" })
        {
            TempContent.CopyFolder(Path.Combine(RepoContent.Root, folder), Path.Combine(content, folder));
        }

        TempContent.CopyFolder(Path.Combine(Authored, "catalog"), Path.Combine(content, "catalog"));
        var drafts = Path.Combine(output.Root, "drafts");
        TempContent.CopyFolder(Path.Combine(RepoContent.Root, "drafts", "catalog"), Path.Combine(drafts, "catalog"));
        TempContent.CopyFolder(Path.Combine(Authored, "rules"), Path.Combine(drafts, "rules"));
        var tree = Path.Combine(output.Root, "tree");

        var run = Cli.Run("assemble", content, "--drafts", drafts, "--out", tree, "--updatable-field", "asset.dates.expiry");

        run.Exit.Should().Be(ExitCodes.Ok, run.Out + run.Err);
        TempContent.CopyFolder(Path.Combine(RepoContent.Root, "golden"), Path.Combine(tree, "golden"));
        TempContent.CopyFolder(Path.Combine(Authored, "golden"), Path.Combine(tree, "golden"));
        return tree;
    }

    [GeneratedRegex(@"^\| (AN-\d{2}) \|", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex GapRow();
}
