using System.Text.Json.Nodes;
using FluentAssertions;
using Xunit;

namespace Spaarke.Rules.Cli.Tests;

/// <summary>Per-rule golden cases (format <c>rule-golden-v1</c>, task 205) for the trees the tests build.</summary>
internal static class RuleGoldenCases
{
    /// <summary>
    /// The cases of the schema example rule (<c>rule.valid.deadline-family.json</c> as <c>US-PAT-OA-NONFINAL</c>), dates computed by
    /// hand on the USPTO calendar: base Monday 11 Jan 2027; +3 and +6 months fall on Sundays and roll to Monday; the internal target
    /// is one month before the computed SSP (Thursday 11 Mar 2027); the report task is 14 days later, unrolled.
    /// </summary>
    internal const string ExampleRuleCases = """
        {
          "schemaVersion": "rule-golden-v1",
          "ruleKey": "US-PAT-OA-NONFINAL",
          "asOf": "2026-12-08",
          "calendarKnownAt": "2026-12-08T12:00:00Z",
          "facts": { "asset.office.st3Code": "US", "asset.ipType": "PATENT", "asset.status.lifecycle": "PENDING", "asset.parent.routeCode": null },
          "cases": [
            {
              "key": "mailed",
              "title": "Every member of the example block",
              "source": "schema example rule.valid.deadline-family.json; 37 CFR 1.134",
              "action": { "typeCode": "US.PAT.OA.NONFINAL.MAILED", "baseDate": "2027-01-11" },
              "expect": {
                "tasks": [
                  { "member": "ssp", "taskType": "PAT.RESP.OA", "class": "Mandatory", "computed": "2027-04-11", "due": "2027-04-12", "finalDue": "2027-07-12" },
                  { "member": "ext1", "taskType": "PAT.RESP.OA", "class": "Recommended", "computed": "2027-05-11", "due": "2027-05-11", "finalDue": "2027-07-12" },
                  { "member": "ext2", "taskType": "PAT.RESP.OA", "class": "Recommended", "computed": "2027-06-11", "due": "2027-06-11", "finalDue": "2027-07-12" },
                  { "member": "bar", "taskType": "PAT.RESP.OA", "class": "Mandatory", "computed": "2027-07-11", "due": "2027-07-12" },
                  { "member": "internalTarget", "taskType": "PAT.RESP.OA.INTERNAL", "class": "Optional", "computed": "2027-03-11", "due": "2027-03-11" },
                  { "member": "reportClient", "taskType": "PAT.REPORT.CLIENT", "class": "Recommended", "computed": "2027-01-25", "due": "2027-01-25" },
                  { "member": "considerIds", "taskType": "PAT.IDS.CONSIDER", "class": "Optional", "computed": "2027-02-11", "due": "2027-02-11" }
                ]
              }
            },
            {
              "key": "closed-right",
              "title": "Negative: a closed right does not match",
              "source": "schema example match test asset.status.lifecycle",
              "action": { "typeCode": "US.PAT.OA.NONFINAL.MAILED", "baseDate": "2027-01-11" },
              "facts": { "asset.status.lifecycle": "CLOSED" },
              "expect": { "tasks": [] }
            },
            {
              "key": "response-filed",
              "title": "The response filed closes the open block's RESPONSE group",
              "source": "schema example closingActions",
              "action": { "typeCode": "US.PAT.OA.RESPONSE.FILED", "baseDate": "2027-02-01" },
              "openBlocks": [ { "blockId": "blk-1", "ruleKey": "US-PAT-OA-NONFINAL", "ruleVersion": 1 } ],
              "expect": { "tasks": [], "closes": [ { "taskTypes": [ "PAT.RESP.OA" ], "outcome": "Completed", "gate": "Confirm" } ] }
            }
          ]
        }
        """;
}

/// <summary>
/// <c>golden</c>, per-rule suite (task 205): every rule of the release has cases, every case states exactly what its rule plans,
/// and a case that disagrees, names no source, or names a rule the release does not have fails the run. Must-fire and must-not-fire
/// controls for the guard.
/// </summary>
public sealed class RuleGoldenSuiteTests
{
    private const string CaseFile = "golden/US/PAT/US-PAT-OA-NONFINAL.json";

    [Fact(DisplayName = "rule golden: a release whose rule has passing cases exits 0 and counts the cases")]
    public void PassingCases_ExitZero()
    {
        using var content = TempContent.WithValidRule();

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Ok, run.Out + run.Err);
        run.Out.Should().Contain("Rule golden: 1 file(s), 3 case(s) for 1 of 1 rule(s); 0 failed.");
    }

    [Fact(DisplayName = "rule golden (negative): a wrong expected due date exits 1 and names the rule, the case and both values")]
    public void WrongDueDate_ExitsOne()
    {
        using var content = TempContent.WithValidRule();
        content.Edit(CaseFile, root => root["cases"]![0]!["expect"]!["tasks"]![0]!["due"] = "2027-04-11");

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("error GOLDEN-RULES " + CaseFile).And.Contain("US-PAT-OA-NONFINAL/mailed")
            .And.Contain("ssp PAT.RESP.OA Mandatory computed 2027-04-11 due 2027-04-12").And.Contain("due 2027-04-11 final 2027-07-12");
    }

    [Fact(DisplayName = "rule golden (negative): a task the rule plans but the case does not expect exits 1")]
    public void UnexpectedTask_ExitsOne()
    {
        using var content = TempContent.WithValidRule();
        content.Edit(CaseFile, root => root["cases"]![0]!["expect"]!["tasks"]!.AsArray().RemoveAt(6));

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("considerIds PAT.IDS.CONSIDER");
    }

    [Fact(DisplayName = "rule golden (negative): a negative case that the rule does match exits 1")]
    public void NegativeCaseThatMatches_ExitsOne()
    {
        using var content = TempContent.WithValidRule();
        content.Edit(CaseFile, root => root["cases"]![1]!["facts"]!["asset.status.lifecycle"] = "PENDING");

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("US-PAT-OA-NONFINAL/closed-right: tasks [");
    }

    [Fact(DisplayName = "rule golden (negative): a missing close is a failure")]
    public void MissingClose_ExitsOne()
    {
        using var content = TempContent.WithValidRule();
        content.Edit(CaseFile, root => root["cases"]![2]!["expect"]!["closes"] = new JsonArray());

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("US-PAT-OA-NONFINAL/response-filed: closes [close PAT.RESP.OA Completed gate Confirm], expected []");
    }

    [Fact(DisplayName = "rule golden (negative): a fact the rule needs and the case omits is reported missing unless the case expects it")]
    public void UnexpectedMissingFact_ExitsOne()
    {
        using var content = TempContent.WithValidRule();
        content.Edit(CaseFile, root => root["cases"]![1]!["omitFacts"] = new JsonArray("asset.status.lifecycle"));

        var failing = Cli.Run("golden", content.Root);
        content.Edit(CaseFile, root => root["cases"]![1]!["expect"]!["missingFacts"] = new JsonArray("asset.status.lifecycle"));
        var passing = Cli.Run("golden", content.Root);

        failing.Exit.Should().Be(ExitCodes.Errors);
        failing.Out.Should().Contain("missingFacts [asset.status.lifecycle], expected []");
        passing.Exit.Should().Be(ExitCodes.Ok, passing.Out);
    }

    [Fact(DisplayName = "rule golden (negative): a rule with no golden case exits 1")]
    public void UncoveredRule_ExitsOne()
    {
        using var content = TempContent.WithValidRule();
        File.Delete(Path.Combine(content.Root, "golden", "US", "PAT", "US-PAT-OA-NONFINAL.json"));

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("error GOLDEN-RULES rules/US/PAT/US-PAT-OA-NONFINAL.json").And.Contain("has no golden case");
    }

    [Fact(DisplayName = "rule golden (negative): a case file for a rule the release does not have exits 1")]
    public void CaseForUnknownRule_ExitsOne()
    {
        using var content = TempContent.WithValidRule();
        content.Write("golden/US/PAT/US-PAT-NO-SUCH-RULE.json", RuleGoldenCases.ExampleRuleCases.Replace("\"ruleKey\": \"US-PAT-OA-NONFINAL\",", "\"ruleKey\": \"US-PAT-NO-SUCH-RULE\",", StringComparison.Ordinal));

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("error GOLDEN-RULES golden/US/PAT/US-PAT-NO-SUCH-RULE.json").And.Contain("is not in rules/");
    }

    [Fact(DisplayName = "rule golden (negative): a case without a source exits 1")]
    public void CaseWithoutSource_ExitsOne()
    {
        using var content = TempContent.WithValidRule();
        content.Edit(CaseFile, root => root["cases"]![0]!.AsObject().Remove("source"));

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("US-PAT-OA-NONFINAL/mailed: the case cites no source");
    }

    [Fact(DisplayName = "rule golden (negative): a case file in another area's folder, or not named after its rule, exits 1")]
    public void MisplacedCaseFile_ExitsOne()
    {
        using var content = TempContent.WithValidRule();
        var text = content.Read(CaseFile);
        File.Delete(Path.Combine(content.Root, "golden", "US", "PAT", "US-PAT-OA-NONFINAL.json"));
        content.Write("golden/US/TM/US-PAT-OA-NONFINAL.json", text);
        content.Write("golden/US/PAT/OTHER-NAME.json", text);

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("belong in golden/US/PAT/").And.Contain("the file name must be the rule key");
    }

    [Fact(DisplayName = "rule golden: every one-unit offset mutant of every US/PAT rule fails its golden cases (the cases pin every offset, task 113 hand-off)")]
    public void UsPatentPack_KillsEveryOffsetMutant()
    {
        using var content = TempContent.Seed();
        content.Copy(Path.Combine(RepoContent.Root, "catalog", "US-PAT.json"), "catalog/US-PAT.json");
        var rules = Directory.GetFiles(Path.Combine(RepoContent.Root, "rules", "US", "PAT"), "*.json").Order(StringComparer.Ordinal).ToList();
        foreach (var file in rules)
        {
            content.Copy(file, "rules/US/PAT/" + Path.GetFileName(file));
            content.Copy(Path.Combine(RepoContent.Root, "golden", "US", "PAT", Path.GetFileName(file)), "golden/US/PAT/" + Path.GetFileName(file));
        }

        Golden.RuleGoldenSuite.Run(ContentTree.Load(content.Root)).Failures.Should().BeEmpty("the unmutated pack is the baseline");

        var survivors = new List<string>();
        var mutants = 0;
        foreach (var file in rules)
        {
            var relative = "rules/US/PAT/" + Path.GetFileName(file);
            var original = content.Read(relative);
            var members = JsonNode.Parse(original)!["members"]!.AsArray();
            for (var m = 0; m < members.Count; m++)
            {
                var steps = members[m]!["formula"]!.AsArray();
                for (var s = 0; s < steps.Count; s++)
                {
                    if (steps[s]!["period"] is not JsonValue period)
                    {
                        continue;
                    }

                    mutants++;
                    var (member, step) = (m, s);
                    content.Edit(relative, root => root["members"]![member]!["formula"]![step]!["period"] = OneUnitLonger(period.GetValue<string>()));
                    var failures = Golden.RuleGoldenSuite.Run(ContentTree.Load(content.Root)).Failures;
                    if (failures.Count == 0)
                    {
                        survivors.Add(relative + "#/members/" + m + "/formula/" + s);
                    }

                    content.Write(relative, original);
                }
            }
        }

        mutants.Should().BeGreaterThan(rules.Count, "every rule has at least one offset");
        survivors.Should().BeEmpty("each surviving mutant is an offset no golden case pins");
    }

    /// <summary>The ISO period one unit longer in its last unit (P3M to P4M, P1Y to P1Y1M, P14D to P15D).</summary>
    private static string OneUnitLonger(string period)
    {
        var unit = period[^1];
        if (unit == 'Y')
        {
            return period + "1M";
        }

        var start = period.Length - 1;
        while (char.IsDigit(period[start - 1]))
        {
            start--;
        }

        var value = int.Parse(period[start..^1], System.Globalization.CultureInfo.InvariantCulture);
        return period[..start] + (value + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + unit;
    }

    [Fact(DisplayName = "rule golden (negative): a case file that is not JSON exits 1")]
    public void BrokenCaseFile_ExitsOne()
    {
        using var content = TempContent.WithValidRule();
        content.Write(CaseFile, "{ not json");

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("error GOLDEN-RULES " + CaseFile).And.Contain("does not read");
    }
}
