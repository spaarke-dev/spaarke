using System.Text.Json.Nodes;
using FluentAssertions;
using Xunit;

namespace Spaarke.Rules.Cli.Tests;

/// <summary>
/// Golden cases for draft rules (task 203b): the per-rule suite of <c>golden</c> reads the release rules only, so the cases of a draft
/// are here (<c>DraftGolden/{ruleKey}.json</c>, format <c>rule-golden-v1</c>) and run over a release tree of just those committed drafts
/// and the draft catalogs. A PCT phase right with a filing date, a priority date and an entry date far apart shows which one a rule
/// counts from. Each date is asked for from the Action the right really records, and each pair of drafts also has cases that must not fire.
/// </summary>
public sealed class DraftGoldenTests
{
    private static string Cases => Path.Combine(RepoContent.Root, "..", "..", "tests", "unit", "Spaarke.Rules.Cli.Tests", "DraftGolden");

    /// <summary>A content tree of the drafts that have cases, with those cases as its golden suite.</summary>
    private static (TempContent Content, int Rules) Tree()
    {
        var content = TempContent.Seed();
        var shared = Codes(content.Read("catalog/GENERIC.json"));
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepoContent.Root, "drafts", "catalog"), "MIGRATED-*.json"))
        {
            // As assemble does: a code the shared catalog defines is not defined twice.
            var catalog = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            catalog["actionTypes"] = new JsonArray(catalog["actionTypes"]!.AsArray().Where(a => !shared.Contains(a!["code"]!.GetValue<string>())).Select(a => a!.DeepClone()).ToArray());
            content.Write("catalog/" + Path.GetFileName(file), catalog.ToJsonString());
        }

        var drafts = Directory.EnumerateFiles(Path.Combine(RepoContent.Root, "drafts", "rules"), "*.json", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetFileNameWithoutExtension(f), StringComparer.Ordinal);
        var cases = Directory.GetFiles(Cases, "*.json");
        foreach (var file in cases)
        {
            var draft = drafts[Path.GetFileNameWithoutExtension(file)];
            var relative = Path.GetRelativePath(Path.Combine(RepoContent.Root, "drafts", "rules"), draft).Replace('\\', '/');
            content.Copy(draft, "rules/" + relative);
            content.Copy(file, "golden/" + relative);
        }

        return (content, cases.Length);
    }

    private static HashSet<string> Codes(string catalog) =>
        JsonNode.Parse(catalog)!["actionTypes"]!.AsArray().Select(a => a!["code"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);

    [Fact(DisplayName = "Drafts (task 203b): a PCT phase right counts from the international filing date, or from its entry, as each draft's cases say")]
    public void TheDraftsPlanTheDatesOfTheirCases()
    {
        var (content, rules) = Tree();
        using var tree = content;

        var run = Cli.Run("golden", tree.Root);

        run.Exit.Should().Be(ExitCodes.Ok, run.Out + run.Err);
        run.Out.Should().Contain($"for {rules} of {rules} rule(s); 0 failed.");
    }

    [Theory(DisplayName = "Control: a draft that counts from the other date fails its case")]
    [InlineData("rules/DE/PAT/DE-PAT-L44-PCT.json", "asset.dates.nationalPhaseEntry", "computed 2032-10-09")]
    [InlineData("rules/JP/PAT/JP-PAT-L162-PCT.json", "asset.dates.nationalPhaseEntry", "computed 2028-10-09")]
    [InlineData("rules/MULTI/PAT/MULTI-PAT-L3384-PCT.json", "asset.dates.nationalPhaseEntry", "computed 2028-04-09")]
    [InlineData("rules/MULTI/PAT/MULTI-PAT-L2883.json", "asset.dates.filing", "computed 2024-05-14")]
    public void ADraftDatedFromTheOtherDate_Fails(string rule, string fact, string planned)
    {
        var (content, _) = Tree();
        using var tree = content;
        tree.Edit(rule, json => json["members"]![0]!["formula"]![0]!["fact"] = fact);

        var run = Cli.Run("golden", tree.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain(planned);
    }

    [Theory(DisplayName = "Control: a draft that waits for the Action the right does not record plans nothing, and its case fails")]
    [InlineData("rules/DE/PAT/DE-PAT-L44-PCT.json", "ASSET.FILING.RECORDED")]
    [InlineData("rules/KR/PAT/KR-PAT-L2951.json", "ASSET.FILING.RECORDED")]
    [InlineData("rules/DE/PAT/DE-PAT-L44.json", "ASSET.NATIONAL_PHASE_ENTRY.RECORDED")]
    public void ADraftWithTheOtherStart_Fails(string rule, string trigger)
    {
        var (content, _) = Tree();
        using var tree = content;
        tree.Edit(rule, json => json["match"]!["trigger"] = trigger);

        Cli.Run("golden", tree.Root).Exit.Should().Be(ExitCodes.Errors);
    }

    [Theory(DisplayName = "Control: without the bound the draft gives the later of its two readings, and its case fails")]
    [InlineData("rules/BR/PAT/BR-PAT-L3344.json", "computed 2025-12-08")]
    [InlineData("rules/KR/PAT/KR-PAT-L3957.json", "computed 2026-12-09")]
    [InlineData("rules/RO/PAT/RO-PAT-L1888-PCT.json", "computed 2025-12-17")]
    [InlineData("rules/OA/PAT/OA-PAT-L1824-PCT.json", "computed 2024-09-14")]
    [InlineData("rules/AO/PAT/AO-PAT-L3644.json", "computed 2025-12-08")]
    [InlineData("rules/MULTI/PAT/MULTI-PAT-L2883-M31.json", "computed 2025-12-09")]
    [InlineData("rules/EA/PAT/EA-PAT-L2955.json", "computed 2025-12-15")]
    [InlineData("rules/TZ/PAT/TZ-PAT-L2902-M21.json", "computed 2025-10-15")]
    [InlineData("rules/OA/PAT/OA-PAT-L1826.json", "computed 2026-03-15")]
    [InlineData("rules/AP/PAT/AP-PAT-L1812-PCT-M36.json", "computed 2027-03-14")]
    [InlineData("rules/AP/PAT/AP-PAT-L1812-M36.json", "computed 2027-03-14")]
    [InlineData("rules/WO/PAT/WO-PAT-L1482.json", "computed 2026-09-15")]
    public void ADraftWithoutItsBound_Fails(string rule, string planned)
    {
        var (content, _) = Tree();
        using var tree = content;
        tree.Edit(rule, json => json["members"]![0]!["formula"]!.AsArray().RemoveAt(2));

        var run = Cli.Run("golden", tree.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain(planned);
    }
}
