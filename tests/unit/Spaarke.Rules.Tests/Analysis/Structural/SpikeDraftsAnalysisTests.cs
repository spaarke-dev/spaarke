using System.Text.Json.Nodes;
using Spaarke.Rules.Analysis;
using Spaarke.Rules.Model;
using Spaarke.Rules.Tests.Validation;
using Xunit;
using Xunit.Abstractions;

namespace Spaarke.Rules.Tests.Analysis.Structural;

/// <summary>
/// Task 110 over the task 004 spike drafts (<c>content/docketing/drafts/spike</c>: ten rules and the US signal map). The drafts are
/// migrated data, not counsel-verified, and are not edited here: the test reads them, runs the structural checks and prints what it
/// finds, so the first real run of the analysis over migrated content is on record. The real catalog does not exist yet (task 203
/// builds it), so the catalog here is derived from the drafts themselves and the checks that need real reference data are not judged.
/// </summary>
public sealed class SpikeDraftsAnalysisTests(ITestOutputHelper output)
{
    private const string SpikeRoot = "content/docketing/drafts/spike";
    private static readonly string[] RuleFolders = ["US", "EP-PCT"];

    private static string RepoRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, SpikeRoot)))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException(SpikeRoot + " was not found above " + AppContext.BaseDirectory);
    }

    internal static List<AnalysisRuleFile> LoadDraftRules()
    {
        var root = RepoRoot();
        var files = RuleFolders
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, SpikeRoot, folder), "*.json"))
            .Order(StringComparer.Ordinal)
            .ToList();
        return files
            .Select(file => new AnalysisRuleFile(
                Path.GetRelativePath(Path.Combine(root, SpikeRoot), file).Replace('\\', '/'),
                RuleJson.Parse(File.ReadAllText(file))))
            .ToList();
    }

    internal static SignalMapDocument LoadDraftSignalMap()
    {
        var path = Path.Combine(RepoRoot(), SpikeRoot, "signal-map", "US.json");
        return SignalMapLoader.Load(File.ReadAllText(path), "signal-map/US.json").Value
            ?? throw new InvalidOperationException("The draft US signal map did not load.");
    }

    /// <summary>
    /// A catalog that defines every Action type and Task type the drafts and the draft signal map name, so no code is unknown. Closing
    /// and block-closing Actions are filings, the rest are office Actions; every Task type can be closed as Completed, Extended, Waived
    /// and Abandoned. What it can show: unused codes, and the structure of each rule.
    /// </summary>
    internal static CatalogSet DerivedCatalog(IReadOnlyList<AnalysisRuleFile> rules, SignalMapDocument map)
    {
        var actions = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var tasks = new SortedSet<string>(StringComparer.Ordinal);
        var scopes = new Dictionary<string, (SortedSet<string> Offices, SortedSet<string> IpTypes)>(StringComparer.Ordinal);

        void Add(string code, string kind, IEnumerable<string> offices, IEnumerable<ContentIpType> ipTypes)
        {
            if (!actions.TryGetValue(code, out var existing) || kind == "filing")
            {
                actions[code] = existing == "filing" ? existing : kind;
            }

            if (!scopes.TryGetValue(code, out var scope))
            {
                scope = (new SortedSet<string>(StringComparer.Ordinal), new SortedSet<string>(StringComparer.Ordinal));
                scopes[code] = scope;
            }

            scope.Offices.UnionWith(offices);
            scope.IpTypes.UnionWith(ipTypes.Select(t => ContentEnumNames.ToSchemaName(t)));
        }

        foreach (var file in rules)
        {
            var rule = file.Document;
            var offices = rule.Scope.Offices;
            var ipTypes = rule.Scope.IpTypes;
            if (rule.Match.Trigger is ActionTypeTrigger trigger)
            {
                foreach (var code in trigger.Codes)
                {
                    Add(code, "office", offices, ipTypes);
                }
            }

            foreach (var member in rule.Members ?? [])
            {
                tasks.Add(member.TaskType);
                if (member.Activation is ActionActivation activation)
                {
                    Add(activation.ActionTypeCode, "office", offices, ipTypes);
                }
            }

            foreach (var closing in (rule.ClosureGroups ?? []).SelectMany(g => g.ClosingActions ?? []))
            {
                Add(closing.ActionTypeCode, "filing", offices, ipTypes);
            }

            foreach (var closing in rule.BlockClosingActions ?? [])
            {
                Add(closing.ActionTypeCode, "filing", offices, ipTypes);
            }

            if (rule.Cycle is { } cycle)
            {
                tasks.Add(cycle.DueTaskType);
            }

            if (rule.Watch is { } watch)
            {
                tasks.Add(watch.TaskType);
            }
        }

        foreach (var entry in map.Entries)
        {
            Add(entry.ActionTypeCode, "office", entry.Scope.Offices, entry.Scope.IpTypes);
        }

        var actionTypes = new JsonArray();
        foreach (var (code, kind) in actions)
        {
            actionTypes.Add(new JsonObject
            {
                ["code"] = code,
                ["label"] = "Derived " + code,
                ["kind"] = kind,
                ["scope"] = new JsonObject
                {
                    ["offices"] = new JsonArray(scopes[code].Offices.Select(o => (JsonNode)JsonValue.Create(o)!).ToArray()),
                    ["ipTypes"] = new JsonArray(scopes[code].IpTypes.Select(t => (JsonNode)JsonValue.Create(t)!).ToArray()),
                },
            });
        }

        var taskTypes = new JsonArray();
        foreach (var code in tasks)
        {
            taskTypes.Add(new JsonObject
            {
                ["code"] = code,
                ["label"] = "Derived " + code,
                ["category"] = "other",
                ["completionOutcomes"] = new JsonArray(
                    new JsonObject { ["outcome"] = "Completed" },
                    new JsonObject { ["outcome"] = "Extended" },
                    new JsonObject { ["outcome"] = "Waived" },
                    new JsonObject { ["outcome"] = "Abandoned" }),
            });
        }

        var catalog = new JsonObject
        {
            ["schemaVersion"] = "1.0",
            ["catalogId"] = "SPIKE-DERIVED",
            ["assurance"] = "authored-draft",
            ["actionTypes"] = actionTypes,
            ["taskTypes"] = taskTypes,
        };
        var loaded = CatalogSet.Load([new CatalogSource("derived-catalog.json", catalog.ToJsonString())]);
        return loaded.Value ?? throw new InvalidOperationException("The derived catalog did not load: " + string.Join("; ", loaded.Diagnostics.Select(d => d.ToString())));
    }

    private void Print(string title, AnalysisReport report)
    {
        output.WriteLine("== " + title + ": " + report.Findings.Count + " finding(s) ==");
        foreach (var group in report.Findings.GroupBy(f => f.CheckId).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            output.WriteLine(group.Key + " (" + AnalysisChecks.Find(group.Key)!.Name + "): " + group.Count());
        }

        foreach (var finding in report.Findings.Where(f => f.RuleKey.Length > 0).Take(60))
        {
            output.WriteLine("  " + finding.Severity + " " + finding.Location + " [" + finding.CheckId + "] rule " + finding.RuleKey + " :: " + finding.Message);
        }
    }

    [Fact(DisplayName = "The ten spike draft rules load, and the structural checks run over them without reference data")]
    public void DraftRulesAloneAnalyse()
    {
        var rules = LoadDraftRules();

        var report = StructuralChecks.Run(new AnalysisInput { Rules = rules });

        Print("spike draft rules, no reference data", report);
        Assert.NotEmpty(rules);
        Assert.Equal(rules.Count, rules.Select(r => r.Document.RuleKey).Distinct(StringComparer.Ordinal).Count());
        Assert.True(report.IsClean, "the draft rules have a structural defect:" + Environment.NewLine + string.Join(Environment.NewLine, report.Findings.Select(f => f.ToString())));
    }

    [Fact(DisplayName = "The spike draft rules, the draft US signal map and a catalog derived from them analyse together")]
    public void DraftRulesWithTheSignalMapAndADerivedCatalogAnalyse()
    {
        var rules = LoadDraftRules();
        var map = LoadDraftSignalMap();
        var catalog = DerivedCatalog(rules, map);

        var report = StructuralChecks.Run(new AnalysisInput
        {
            Rules = rules,
            Catalog = catalog,
            CatalogNames = ["derived-catalog.json"],
            SignalMaps = [new AnalysisSignalMapFile("signal-map/US.json", map)],
        });

        Print("spike draft rules, draft US signal map and a derived catalog", report);

        // The catalog is derived from the drafts, so no code of theirs can be unknown and no signal-map entry can name an unknown Action.
        Assert.False(report.Has(StructuralChecks.UnknownActionCode));
        Assert.False(report.Has(StructuralChecks.UnknownTaskCode));
        Assert.False(report.Has(StructuralChecks.SignalMapUnknownActionType));

        // Known findings of the drafts as they are: the trade-mark renewal cycle bases on the registration date, and the derived catalog has
        // no milestone Action that records it. The real catalog has to (US.TM.REGISTERED, kind milestone, recordsFact asset.dates.registration;
        // hand-off to task 203). A finding outside this list is new.
        var known = new HashSet<string>(StringComparer.Ordinal) { "SA131|US/US-TM-RENEWAL-S8-S9.json|/cycle/base/fact" };
        var unexpected = report.Findings.Where(f => !known.Contains(f.CheckId + "|" + f.Source + "|" + f.Pointer)).ToList();
        Assert.True(unexpected.Count == 0, "new findings in the draft rules:" + Environment.NewLine + string.Join(Environment.NewLine, unexpected.Select(f => f.ToString())));

        var triggers = rules.Select(r => r.Document.Match.Trigger).OfType<ActionTypeTrigger>().SelectMany(t => t.Codes).ToList();
        var mapped = map.Entries.Select(e => e.ActionTypeCode).ToHashSet(StringComparer.Ordinal);
        output.WriteLine("signal-map entries: " + map.Entries.Count + "; distinct Action codes: " + mapped.Count);
        output.WriteLine("rule triggers: " + triggers.Count + "; triggers some signal-map entry maps to: " + triggers.Count(mapped.Contains));
        foreach (var trigger in triggers.Where(t => !mapped.Contains(t)).Order(StringComparer.Ordinal))
        {
            output.WriteLine("  trigger no signal-map entry maps to: " + trigger);
        }
    }
}
