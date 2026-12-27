using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentAssertions;
using Spaarke.Rules.Migration.Taxonomy;
using Xunit;

namespace Spaarke.Rules.Migration.Tests.Content;

/// <summary>
/// Task 203b: every committed rule that matches a right in the national or regional phase of a PCT application reads the date its class
/// names: the international filing date, the day of entry or the priority date. The controls prove that the check fires.
/// </summary>
public sealed class PhaseDateClassesTests
{
    private static readonly string[] RuleFolders = ["rules", "drafts/rules", "drafts/_deferred", "drafts/spike"];

    internal static readonly Lazy<(IReadOnlyDictionary<string, JsonObject> Rules, string List)> Committed = new(Load);

    private static (IReadOnlyDictionary<string, JsonObject> Rules, string List) Load()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Spaarke.sln")))
        {
            directory = directory.Parent;
        }

        var content = Path.Combine(directory!.FullName, "content", "docketing");
        var rules = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var file in RuleFolders.SelectMany(f => Directory.EnumerateFiles(Path.Combine(content, f), "*.json", SearchOption.AllDirectories)))
        {
            if (JsonNode.Parse(File.ReadAllText(file)) is JsonObject document && document.ContainsKey("ruleKey"))
            {
                rules[Path.GetRelativePath(content, file).Replace('\\', '/')] = document;
            }
        }

        return (rules, File.ReadAllText(Path.Combine(content, "migration", "phase-date-classes.json")));
    }

    private static JsonObject List() => JsonNode.Parse(Committed.Value.List)!.AsObject();

    /// <summary>The committed rules with one of them, found by its key, changed by <paramref name="edit"/>.</summary>
    internal static IEnumerable<KeyValuePair<string, JsonObject>> With(string ruleKey, Action<JsonObject> edit)
    {
        var found = Committed.Value.Rules.Single(r => r.Value["ruleKey"]!.GetValue<string>() == ruleKey);
        var changed = found.Value.DeepClone().AsObject();
        edit(changed);
        return Committed.Value.Rules.Where(r => r.Key != found.Key).Append(KeyValuePair.Create(found.Key, changed));
    }

    private static void ReadInstead(JsonObject rule, string from, string to)
    {
        foreach (var name in rule.Select(p => p.Key).ToArray())
        {
            rule[name] = JsonNode.Parse(rule[name]!.ToJsonString().Replace(from, to, StringComparison.Ordinal));
        }
    }

    [Fact(DisplayName = "Repository (task 203b): every rule that matches a PCT phase right and reads a filing, entry or priority date is classified and reads the date of its class")]
    public void EveryCommittedRule_ReadsTheDateOfItsClass()
    {
        Committed.Value.Rules.Should().HaveCountGreaterThan(1400, "the drafts are read");
        PhaseDateCheck.Findings(Committed.Value.Rules, List()).Should().BeEmpty();
    }

    [Fact(DisplayName = "Control: a rule whose period counts from the wrong one of the two dates is found")]
    public void ARuleDatedFromTheEntryInsteadOfTheFilingDate_IsFound()
    {
        var wrong = With("DE-PAT-L44-PCT", rule => rule["members"]![0]!["formula"]![0]!["fact"] = FactTaxonomy.NationalPhaseEntry);

        PhaseDateCheck.Findings(wrong, List()).Should().ContainSingle().Which.Should().Contain("DE-PAT-L44-PCT.json: class 'filing'");
    }

    [Fact(DisplayName = "Control: a rule wholly moved to the other date, trigger included, is found")]
    public void ARuleMovedToTheFilingDate_IsFound()
    {
        var wrong = With("AO-PAT-L3644", rule =>
        {
            ReadInstead(rule, FactTaxonomy.NationalPhaseEntry, FactTaxonomy.Filing);
            ReadInstead(rule, "ASSET.NATIONAL_PHASE_ENTRY.RECORDED", "ASSET.FILING.RECORDED");
        });

        PhaseDateCheck.Findings(wrong, List()).Should().ContainSingle().Which.Should().Contain("AO-PAT-L3644.json: class 'entry'");
    }

    [Fact(DisplayName = "Control: a priority rule that lost its priority date is found")]
    public void APriorityRuleDatedFromTheFilingDate_IsFound()
    {
        var wrong = With("CN-PAT-L624-PCT", rule => rule["members"]![0]!["formula"]![0] = new JsonObject { ["op"] = "anchor", ["kind"] = "assetDate", ["fact"] = FactTaxonomy.Filing });

        PhaseDateCheck.Findings(wrong, List()).Should().HaveCount(2).And.OnlyContain(f => f.Contains("CN-PAT-L624-PCT.json: ", StringComparison.Ordinal))
            .And.Contain(f => f.Contains("class 'priority'", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Control: a priority rule that takes the filing date first, and the priority date only without one, is found")]
    public void APriorityRuleWithTheTwoDatesSwapped_IsFound()
    {
        var wrong = With("VN-PAT-L3313-PCT", rule =>
        {
            foreach (var step in rule["members"]!.AsArray().SelectMany(m => m!["formula"]!.AsArray()).Where(s => s!["orElse"] is not null))
            {
                step!["fact"] = FactTaxonomy.Filing;
                step["orElse"] = FactTaxonomy.EarliestPriority;
            }
        });

        PhaseDateCheck.Findings(wrong, List()).Should().NotBeEmpty().And.OnlyContain(f => f.Contains("VN-PAT-L3313-PCT.json", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Control: a second date of a priority rule that counts from the plain filing date is found")]
    public void ASecondMemberOnTheFilingDate_IsFound()
    {
        var wrong = With("VN-PAT-L3313-PCT", rule =>
        {
            var second = rule["members"]![0]!.DeepClone().AsObject();
            second["key"] = "second";
            second["formula"]![0] = new JsonObject { ["op"] = "anchor", ["kind"] = "assetDate", ["fact"] = FactTaxonomy.Filing };
            rule["members"]!.AsArray().Add(second);
        });

        PhaseDateCheck.Findings(wrong, List()).Should().NotBeEmpty().And.OnlyContain(f => f.Contains("VN-PAT-L3313-PCT.json", StringComparison.Ordinal));
    }

    [Theory(DisplayName = "Control: a bound with another period than the list gives is found, also when only the last date has it")]
    [InlineData("MULTI-PAT-L2883-M31", 0)]
    [InlineData("EA-PAT-L2955", 1)]
    public void ABoundWithAnotherPeriod_IsFound(string ruleKey, int member)
    {
        var wrong = With(ruleKey, rule => rule["members"]![member]!["formula"]!.AsArray().Single(s => s!["op"]!.GetValue<string>() == "earliestOf")!["period"] = "P9Y");

        PhaseDateCheck.Findings(wrong, List()).Should().ContainSingle().Which.Should().Contain(ruleKey + ".json: its bound is").And.Contain("P9Y");
    }

    [Fact(DisplayName = "Control: a filing-date rule that reads the date of the Action that starts it, the entry, is found")]
    public void AFilingRuleDatedFromItsAction_IsFound()
    {
        var wrong = With("DE-PAT-L44-PCT", rule => rule["members"]![0]!["formula"]![0] = new JsonObject { ["op"] = "anchor", ["kind"] = "actionBaseDate" });

        PhaseDateCheck.Findings(wrong, List()).Should().ContainSingle().Which.Should().Contain("DE-PAT-L44-PCT.json: class 'filing'");
    }

    [Theory(DisplayName = "Control: a bound that is lost, or turned the other way, is found")]
    [InlineData("BR-PAT-L3344", null)]
    [InlineData("KR-PAT-L3957", "latestOf")]
    [InlineData("RO-PAT-L1888-PCT", null)]
    [InlineData("OA-PAT-L1824-PCT", "earliestOf")]
    public void ALostBound_IsFound(string ruleKey, string? op)
    {
        var wrong = With(ruleKey, rule =>
        {
            var formula = rule["members"]![0]!["formula"]!.AsArray();
            if (op is null)
            {
                formula.RemoveAt(2);
            }
            else
            {
                formula[2]!["op"] = op;
            }
        });

        PhaseDateCheck.Findings(wrong, List()).Should().ContainSingle().Which.Should().Contain(ruleKey + ".json: its bound is");
    }

    [Fact(DisplayName = "Control: a rule that is not on the list is found, also one with no filing-type test")]
    public void AnUnlistedRule_IsFound()
    {
        var added = With("DE-PAT-L44-PCT", rule => rule["ruleKey"] = "DE-PAT-NEW").Concat(With("DE-PAT-L44-PCT", rule =>
        {
            rule["ruleKey"] = "DE-PAT-NEW-ALL";
            rule["match"]!["tests"] = new JsonArray();
        }).TakeLast(1));

        PhaseDateCheck.Findings(added, List()).Should().HaveCount(3)
            .And.Contain(f => f.StartsWith("DE-PAT-L44-PCT: on the list", StringComparison.Ordinal))
            .And.Subject.Count(f => f.Contains("not on the list", StringComparison.Ordinal)).Should().Be(2);
    }

    private static JsonObject ListWith(string ruleKey, Action<JsonObject> edit)
    {
        var list = List();
        edit(list["rules"]!.AsArray().Select(e => e!.AsObject()).Single(e => e["ruleKey"]!.GetValue<string>() == ruleKey));
        return list;
    }

    [Fact(DisplayName = "Control: class none without a doubt, for a rule that is not there, or for a phase rule that reads a date, is found")]
    public void AWrongClassNone_IsFound()
    {
        var rules = Committed.Value.Rules;
        PhaseDateCheck.Findings(rules, ListWith("WO-PAT-L1482", e => e.Remove("doubt"))).Should().ContainSingle().Which.Should().StartWith("WO-PAT-L1482: class 'none'");
        PhaseDateCheck.Findings(rules, ListWith("WO-PAT-L1482", e => e["ruleKey"] = "WO-PAT-L1")).Should().ContainSingle().Which.Should().Be("WO-PAT-L1: on the list, but there is no such rule.");
        PhaseDateCheck.Findings(rules, ListWith("EP-PAT-L1807-PCT-DES", e => e["class"] = "none")).Should().ContainSingle().Which.Should().Contain("EP-PAT-L1807-PCT-DES.json: class 'none', but");
    }

    // ── What the class list must ask (the release gate reads its doubts) ────────────────────────────────────────────────────────

    private static string DoubtOf(string ruleKey) =>
        List()["rules"]!.AsArray().SingleOrDefault(e => e!["ruleKey"]!.GetValue<string>() == ruleKey)?["doubt"]?.GetValue<string>() ?? string.Empty;

    [Fact(DisplayName = "Repository (task 203b): a draft that files the national stage applications on a time limit that no office has is held to 30 months and has a doubt")]
    public void ANationalStageDraftForNoOffice_HasADoubt()
    {
        var months = Committed.Value.Rules.Values
            .Where(r => r["scope"]?["offices"]?.AsArray().Select(o => o!.GetValue<string>()).SequenceEqual(["WO"]) == true && r["members"] is not null)
            .SelectMany(r => r["members"]!.AsArray().Where(m => m!["taskType"]!.GetValue<string>().StartsWith("TASK.FILE_NATIONAL_STAGE_APPLICATIONS", StringComparison.Ordinal))
                .Select(m => (Key: r["ruleKey"]!.GetValue<string>(), Formula: m!["formula"]!.AsArray())))
            .Select(m => (m.Key, Months: Months(m.Formula, "plus"), Bound: Months(m.Formula, "earliestOf"))).ToArray();

        months.Select(m => (m.Key, m.Months)).Should().BeEquivalentTo([("WO-PAT-L157", 20), ("WO-PAT-L159", 30), ("WO-PAT-L160", 31), ("WO-PAT-L4021", 21), ("WO-PAT-L1482", 42)]);
        var none = months.Where(m => !PctOffices.EntryLimitMonths.Values.Contains(m.Months)).ToArray();
        none.Should().Equal(("WO-PAT-L1482", 42, 30));
        none.Should().OnlyContain(m => DoubtOf(m.Key).Length > 0);
    }

    private static int Months(JsonArray formula, string op) =>
        Regex.Match(formula.SingleOrDefault(s => s!["op"]!.GetValue<string>() == op)?["period"]?.GetValue<string>() ?? string.Empty, @"^P(?:(\d+)Y)?(?:(\d+)M)?$") is { Success: true } period
            ? (int.TryParse(period.Groups[1].Value, out var years) ? years * 12 : 0) + (int.TryParse(period.Groups[2].Value, out var months) ? months : 0)
            : 0;

    [Fact(DisplayName = "Repository (task 203b): where two drafts give one right its translation date, the later one has a doubt that names the other")]
    public void TwoTranslationDraftsForOneRight_NeedAChoice()
    {
        var types = CanStartCheck.FilingTypes();
        var drafts = Committed.Value.Rules.Where(r => r.Key.StartsWith("drafts/rules/", StringComparison.Ordinal)).Select(r => r.Value)
            .Where(r => r["ruleType"]!.GetValue<string>() == "DeadlineFamily" && CanStartCheck.Triggers(r).Contains("ASSET.NATIONAL_PHASE_ENTRY.RECORDED"))
            .Where(r => r["members"]!.AsArray().Any(m => m!["taskType"]!.GetValue<string>() is "TASK.FILE_TRANSLATION_OF_NATIONAL_APPLICATION" or "TASK.FILE_TRANSLATION_OF_NATIONAL_PHASE_APPLICATION" or "TASK.FILE_TRANSLATION_OF_PCT_APPLICATION"))
            .ToArray();
        var twice = PctOffices.EntryLimitMonths.Keys.Select(o => (Office: o, Drafts: drafts.Where(d => CanStartCheck.TakesARightAt(d, types, o)).Select(d => d["ruleKey"]!.GetValue<string>()).Order(StringComparer.Ordinal).ToArray()))
            .Where(o => o.Drafts.Length > 1).ToArray();

        twice.Should().OnlyContain(o => o.Drafts.Length == 2);
        string.Join(' ', twice.Select(o => o.Office).Order(StringComparer.Ordinal)).Should().Be("AL BG BY CZ DE EA ES JP KR KZ LU RO TJ TM TN TR TZ UA");
        twice.Where(o => !o.Drafts.Any(d => DoubtOf(d) is var doubt && doubt.Contains(o.Office, StringComparison.Ordinal) && o.Drafts.Any(other => other != d && doubt.Contains(other, StringComparison.Ordinal))))
            .Select(o => o.Office).Should().BeEmpty();
    }

    [Fact(DisplayName = "Control: a rule limited to direct filings needs no class")]
    public void ARuleForDirectFilings_IsNotAskedFor()
    {
        var direct = With("DE-PAT-L44-PCT", rule =>
        {
            rule["ruleKey"] = "DE-PAT-DIRECT";
            rule["match"]!["tests"] = new JsonArray(ConditionTranslator.In(ConditionTranslator.FilingTypeCode, ["XX-PAT-APP", "XX-PAT-DIV"]));
        }).TakeLast(1);

        PhaseDateCheck.Findings(direct, new JsonObject { ["rules"] = new JsonArray() }).Should().BeEmpty();
    }
}
