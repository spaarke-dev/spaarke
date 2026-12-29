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

    // ── renewals (CycleSchedule rules, D-206-2) ──────────────────────────────────────────────────────────────────────

    private const string RenewalCaseFile = "golden/US/PAT-MAINT/US-PAT-MAINT-FEE.json";

    /// <summary>
    /// One case of the task 206 US maintenance-fee rule, dates worked by hand on the USPTO calendar: grant Tuesday 13 Jun 2023; the
    /// 3.5-year fee falls on Sunday 13 Dec 2026 (rolls to Monday); the grace end, Sunday 13 Jun 2027, rolls to Monday; the window opens
    /// Saturday 13 Jun 2026, not rolled.
    /// </summary>
    private const string RenewalCases = """
        {
          "schemaVersion": "rule-golden-v1",
          "ruleKey": "US-PAT-MAINT-FEE",
          "calendarKnownAt": "2026-12-09T00:00:00Z",
          "cases": [
            {
              "key": "p1",
              "title": "3.5-year fee from the grant",
              "source": "37 CFR 1.362(d), (e), (f)",
              "action": { "typeCode": "US.PAT.GRANTED", "baseDate": "2023-06-13" },
              "asOf": "2023-06-20",
              "facts": {
                "asset.ipType": "PATENT", "asset.office.st3Code": "US", "asset.filingType.code": "US-PAT-UTIL", "asset.status.stageCode": "GRANTED",
                "asset.entitySize": "LARGE", "asset.dates.grant": "2023-06-13", "asset.renewal": null,
                "asset.renewalScope.code": "ENGINE_MANAGED", "asset.renewalInstruction.code": "ASK", "asset.renewalInstruction.source": "DEFAULT", "asset.renewalInstruction.fromPeriod": null
              },
              "expect": {
                "tasks": [ { "member": "period:1/due", "taskType": "PAT.MAINT.FEE", "class": "Mandatory", "computed": "2026-12-13", "due": "2026-12-14", "finalDue": "2027-06-14" } ],
                "renewals": [
                  {
                    "member": "period:1", "period": 1, "periodKind": "MAINTENANCE", "basisDate": "2023-06-13", "basisDateKind": "GRANT",
                    "due": "2026-12-14", "graceEnd": "2027-06-14", "windowOpen": "2026-06-13", "nextRenewal": "2026-12-14"
                  }
                ]
              }
            }
          ]
        }
        """;

    /// <summary>A seed plus the task 206 US maintenance-fee catalog and rule, with <see cref="RenewalCases"/> as its golden file.</summary>
    private static TempContent WithCycleRule()
    {
        var content = TempContent.Seed();
        content.Copy(Path.Combine(RepoContent.Root, "catalog", "US-PAT-MAINT.json"), "catalog/US-PAT-MAINT.json");
        content.Copy(Path.Combine(RepoContent.Root, "rules", "US", "PAT-MAINT", "US-PAT-MAINT-FEE.json"), "rules/US/PAT-MAINT/US-PAT-MAINT-FEE.json");
        content.Write(RenewalCaseFile, RenewalCases);
        return content;
    }

    private static JsonObject ExpectedRenewal(JsonObject root) => root["cases"]![0]!["expect"]!["renewals"]![0]!.AsObject();

    [Fact(DisplayName = "rule golden: a renewal the case lists with the same fields passes (must not fire)")]
    public void MatchingRenewal_ExitZero()
    {
        using var content = WithCycleRule();

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Ok, run.Out + run.Err);
        run.Out.Should().Contain("Rule golden: 1 file(s), 1 case(s) for 1 of 1 rule(s); 0 failed.");
    }

    [Fact(DisplayName = "rule golden (negative): a renewal the rule raises but the case does not list exits 1")]
    public void UnexpectedRenewal_ExitsOne()
    {
        using var content = WithCycleRule();
        content.Edit(RenewalCaseFile, root => root["cases"]![0]!["expect"]!.AsObject().Remove("renewals"));

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("US-PAT-MAINT-FEE/p1: renewals [renewal period:1 period 1 through - MAINTENANCE design - basis 2023-06-13 GRANT due 2026-12-14 grace 2027-06-14 window 2026-06-13 instruction - next 2026-12-14 - standing NONE], expected []");
    }

    [Fact(DisplayName = "rule golden (negative): a renewal the case lists but the rule does not raise exits 1")]
    public void MissingRenewal_ExitsOne()
    {
        using var content = WithCycleRule();
        content.Edit(RenewalCaseFile, root =>
        {
            var second = ExpectedRenewal(root).DeepClone().AsObject();
            second["member"] = "period:2";
            second["period"] = 2;
            root["cases"]![0]!["expect"]!["renewals"]!.AsArray().Add(second);
        });

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("US-PAT-MAINT-FEE/p1: renewals [").And.Contain("expected [renewal period:1").And.Contain("| renewal period:2 period 2");
    }

    [Theory(DisplayName = "rule golden (negative): a renewal field that differs from the plan, or that the case leaves out while the plan carries it, exits 1")]
    [InlineData("due", "2026-12-13")]
    [InlineData("graceEnd", "2027-06-13")]
    [InlineData("windowOpen", "2026-06-15")]
    [InlineData("basisDateKind", "FILING")]
    [InlineData("period", null)]
    [InlineData("graceEnd", null)]
    [InlineData("nextRenewal", null)]
    [InlineData("standingDecision", "PAY_AUTO")]
    public void WrongRenewalField_ExitsOne(string field, string? value)
    {
        using var content = WithCycleRule();
        content.Edit(RenewalCaseFile, root =>
        {
            var renewal = ExpectedRenewal(root);
            if (field == "period")
            {
                renewal[field] = 2;
            }
            else if (value is null)
            {
                renewal.Remove(field);
            }
            else
            {
                renewal[field] = value;
            }
        });

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("US-PAT-MAINT-FEE/p1: renewals [renewal period:1 period 1");
    }

    [Fact(DisplayName = "rule golden (negative): an expected renewal whose period is not an integer does not read")]
    public void RenewalPeriodNotInteger_ExitsOne()
    {
        using var content = WithCycleRule();
        content.Edit(RenewalCaseFile, root => ExpectedRenewal(root)["period"] = "1");

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("does not read").And.Contain("'period' is missing or not an integer");
    }

    // ── notStarted (an informational NotStarted diagnostic, review R4c-7) ─────────────────────────────────────────────

    /// <summary>A second case: the same grant while the right is still FILED, outside the rule's start stages.</summary>
    private static TempContent WithNotStartedCase(bool? expectNotStarted)
    {
        var content = WithCycleRule();
        content.Edit(RenewalCaseFile, root =>
        {
            var refused = root["cases"]![0]!.DeepClone().AsObject();
            refused["key"] = "filed";
            refused["title"] = "Negative: a grant recorded while the right is still FILED starts no series";
            refused["facts"]!["asset.status.stageCode"] = "FILED";
            var expect = new JsonObject { ["tasks"] = new JsonArray() };
            if (expectNotStarted is { } value)
            {
                expect["notStarted"] = value;
            }

            refused["expect"] = expect;
            root["cases"]!.AsArray().Add(refused);
        });
        return content;
    }

    [Fact(DisplayName = "rule golden: a case that expects notStarted and gets the NotStarted diagnostic passes (must not fire)")]
    public void ExpectedNotStarted_ExitZero()
    {
        using var content = WithNotStartedCase(expectNotStarted: true);

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Ok, run.Out + run.Err);
        run.Out.Should().Contain("Rule golden: 1 file(s), 2 case(s) for 1 of 1 rule(s); 0 failed.");
    }

    [Theory(DisplayName = "rule golden (negative): a NotStarted diagnostic the case does not expect exits 1")]
    [InlineData(null)]
    [InlineData(false)]
    public void UnexpectedNotStarted_ExitsOne(bool? expectNotStarted)
    {
        using var content = WithNotStartedCase(expectNotStarted);

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("US-PAT-MAINT-FEE/filed: unexpected NotStarted diagnostic: Not started").And.Contain("stage FILED");
    }

    [Fact(DisplayName = "rule golden (negative): a case that expects notStarted but whose rule starts exits 1")]
    public void MissingNotStarted_ExitsOne()
    {
        using var content = WithCycleRule();
        content.Edit(RenewalCaseFile, root => root["cases"]![0]!["expect"]!["notStarted"] = true);

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("US-PAT-MAINT-FEE/p1: notStarted expected, but the plan has no NotStarted diagnostic of the rule");
    }

    [Theory(DisplayName = "rule golden (405c): a right whose scope is off passes only with scopeOff: true, and scopeOff: true needs it")]
    [InlineData("OFF", true, true)]
    [InlineData("OFF", null, false)]
    [InlineData("ENGINE_MANAGED", true, false)]
    public void ScopeOff_NeedsTheFlag(string scope, bool? expectScopeOff, bool passes)
    {
        using var content = WithCycleRule();
        content.Edit(RenewalCaseFile, root =>
        {
            var item = root["cases"]![0]!.AsObject();
            item["facts"]!["asset.renewalScope.code"] = scope;
            if (scope == "OFF")
            {
                item["expect"] = new JsonObject { ["tasks"] = new JsonArray() };
            }

            if (expectScopeOff is { } value)
            {
                item["expect"]!["scopeOff"] = value;
            }
        });

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(passes ? ExitCodes.Ok : ExitCodes.Errors, run.Out + run.Err);
        if (!passes)
        {
            run.Out.Should().Contain(scope == "OFF" ? "unexpected ScopeOff diagnostic" : "scopeOff expected, but the plan has no ScopeOff diagnostic of the rule");
        }
    }

    [Theory(DisplayName = "rule golden (405al): a case that names the reason nothing is planned passes only when the plan gives it; a name that is no kind does not read")]
    [InlineData("RuleNotMatched", null)]
    [InlineData("SeriesComplete", "US-PAT-MAINT-FEE/plant: reason SeriesComplete expected, but the plan has no such diagnostic of the rule, only RuleNotMatched")]
    [InlineData("rulenotmatched", "'reason' is not a kind of diagnostic")]
    [InlineData("8", "'reason' is not a kind of diagnostic")]
    public void Reason_IsAsserted(string reason, string? said)
    {
        using var content = WithCycleRule();
        content.Edit(RenewalCaseFile, root =>
        {
            var plant = root["cases"]![0]!.DeepClone().AsObject();
            plant["key"] = "plant";
            plant["facts"]!["asset.filingType.code"] = "US-PAT-PLANT";
            plant["facts"]!["asset.filingType.subtypeCode"] = "PLANT";
            plant["expect"] = new JsonObject { ["tasks"] = new JsonArray(), ["reason"] = reason };
            root["cases"]!.AsArray().Add(plant);
        });

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(said is null ? ExitCodes.Ok : ExitCodes.Errors, run.Out + run.Err);
        run.Out.Should().Contain(said ?? "0 failed");
    }

    [Fact(DisplayName = "rule golden (405al, negative): a passed-over period that the plan does not name fails")]
    public void PassedOver_IsCompared()
    {
        using var content = WithCycleRule();
        content.Edit(RenewalCaseFile, root => root["cases"]![0]!["expect"]!["passedOver"] = new JsonArray(new JsonObject { ["period"] = 1, ["lastPayable"] = "2023-09-30" }));

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("passedOver [], expected [period:1 payable until 2023-09-30]");
    }

    [Theory(DisplayName = "rule golden (405c): the two alternatives of a do-not-renew period pass only when the case names the closed outcome and each side")]
    [InlineData("Abandoned", "DoNotPayRecord", "OpenTasks", null)]
    [InlineData(null, "DoNotPayRecord", "OpenTasks", "closed Abandoned")]
    [InlineData("Abandoned", null, "OpenTasks", "alternative DoNotPayRecord")]
    [InlineData("Abandoned", "DoNotPayRecord", null, "alternative OpenTasks")]
    [InlineData("Abandoned", "DoNotPayRecord", "-", "alternative OpenTasks")]
    public void DoNotRenew_NeedsBothAlternatives(string? closed, string? recordSide, string? openSide, string? message)
    {
        using var content = WithCycleRule();
        content.Edit(RenewalCaseFile, root =>
        {
            var item = root["cases"]![0]!.AsObject();
            item["facts"]!["asset.renewalInstruction.code"] = "DO_NOT_RENEW";
            item["facts"]!["asset.renewalInstruction.source"] = "RIGHT";
            ExpectedRenewal(root)["standingDecision"] = "DO_NOT_RENEW";
            var tasks = item["expect"]!["tasks"]!.AsArray();
            var record = tasks[0]!.DeepClone().AsObject();
            record["member"] = "period:1/do-not-pay";
            if (closed is not null)
            {
                record["closed"] = closed;
            }

            if (recordSide is not null)
            {
                record["alternative"] = recordSide;
            }

            // Every open Task of the case is the other side; "-" leaves them out of the expectation.
            foreach (var open in tasks.Where(_ => openSide is not (null or "-")))
            {
                open!["alternative"] = openSide;
            }

            if (openSide == "-")
            {
                tasks.Clear();
            }

            tasks.Insert(0, record);
        });

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(message is null ? ExitCodes.Ok : ExitCodes.Errors, run.Out + run.Err);
        if (message is not null)
        {
            run.Out.Should().Contain(message);
        }
    }

    [Fact(DisplayName = "405f rule golden (negative): a case whose instruction code the engine does not know exits 1, although the period is planned as for ASK")]
    public void UnknownInstructionCode_ExitsOne()
    {
        using var content = WithCycleRule();
        content.Edit(RenewalCaseFile, root =>
        {
            var facts = root["cases"]![0]!["facts"]!;
            (facts["asset.renewalInstruction.code"], facts["asset.renewalInstruction.source"]) = ("PAY_ATUO", "RIGHT");
        });

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("US-PAT-MAINT-FEE/p1: unexpected ContentDefect diagnostic: The renewal instruction code 'PAY_ATUO'");
    }

    [Fact(DisplayName = "rule golden (negative): an expected notStarted that is not a boolean does not read")]
    public void NotStartedNotBoolean_ExitsOne()
    {
        using var content = WithCycleRule();
        content.Edit(RenewalCaseFile, root => root["cases"]![0]!["expect"]!["notStarted"] = "yes");

        var run = Cli.Run("golden", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("does not read").And.Contain("'notStarted' is not a boolean");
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
