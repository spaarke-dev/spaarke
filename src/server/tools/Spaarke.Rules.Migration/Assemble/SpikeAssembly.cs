using System.Text.Json.Nodes;
using Spaarke.Rules.Migration.Classify;
using Spaarke.Rules.Migration.Normalise;

namespace Spaarke.Rules.Migration.Assemble;

/// <summary>The drafts (path relative to the drafts folder to content) and the assembly report.</summary>
public sealed record AssemblyOutput(IReadOnlyDictionary<string, string> Drafts, string Report, IReadOnlyList<string> Messages);

/// <summary>
/// Spike plan steps 4 to 7 as one pure step: assemble the five US blocks, the two cycles, the EP slice and
/// the US signal map, and render <c>assembly.json</c> (per draft: file, key, migratedFrom and the MS
/// findings; signal-map counts; EP and WIPO patent coverage by verdict). Ids, codes and counts only.
/// Stops with <see cref="AssemblyException"/> when the plan and the legacy data disagree.
/// </summary>
public static class SpikeAssembly
{
    public const string ReportFile = "assembly.json";

    public static AssemblyOutput Run(LegacyDataSet data, IReadOnlyList<NormalisedRule> rules, IReadOnlyList<RuleAnalysis> analyses)
    {
        var byId = rules.ToDictionary(r => r.Id);
        var drafts = new List<AssembledDraft>();
        drafts.AddRange(SpikeSpecs.Blocks.Select(spec => BlockAssembler.Assemble(spec, byId, data.Lookups)));
        drafts.AddRange(SpikeSpecs.Cycles.Select(spec => CycleAssembler.Assemble(spec, byId, data.Lookups)));
        var signalMap = SignalMapAssembler.Assemble(rules, analyses, data.Lookups, SpikeSpecs.Blocks);

        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var draft in drafts)
        {
            if (!files.TryAdd(draft.File, DraftJson.Serialize(draft.Document)))
            {
                throw new AssemblyException($"Two drafts write {draft.File}.");
            }
        }

        files[SignalMapAssembler.File] = DraftJson.Serialize(signalMap.Document);

        var report = new JsonObject
        {
            ["assurance"] = DraftJson.Assurance,
            ["statement"] = "Draft - not counsel-verified. Migration spike steps 4 to 7 (task 004): what was assembled from which legacy rules, and what did not fit schema v1 (MS gaps, see notes/migration-spike.md). Ids, codes and counts only.",
            ["drafts"] = new JsonArray(drafts.OrderBy(d => d.File, StringComparer.Ordinal).Select(d => (JsonNode?)DraftRow(d)).ToArray()),
            ["signalMap"] = new JsonObject
            {
                ["file"] = SignalMapAssembler.File,
                ["counts"] = Counts(signalMap.Counts),
                ["migratedFromRules"] = signalMap.MigratedFrom.Count,
                ["findings"] = Findings(signalMap.Findings),
            },
            ["coverage"] = new JsonObject
            {
                ["EP"] = Coverage(rules, analyses, data.Lookups, "European Patent Office", patentOnly: false),
                ["WO-patent"] = Coverage(rules, analyses, data.Lookups, "WIPO", patentOnly: true),
            },
            ["gaps"] = new JsonObject(SpikeGaps.Summaries.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)JsonValue.Create(p.Value)))),
        };

        var messages = new List<string>
        {
            $"Assembled {drafts.Count} rule drafts and a signal map of {signalMap.Counts.GetValueOrDefault("entries")} entries (migrated-draft).",
        };

        return new AssemblyOutput(files, DraftJson.Serialize(report), messages);
    }

    private static JsonObject DraftRow(AssembledDraft draft) => new()
    {
        ["file"] = draft.File,
        ["kind"] = draft.Kind,
        ["ruleKey"] = draft.Key,
        ["migratedFrom"] = DraftJson.Array(draft.MigratedFrom),
        ["findings"] = Findings(draft.Findings),
    };

    private static JsonArray Findings(IEnumerable<GapFinding> findings) =>
        new(findings.Select(f =>
        {
            var row = new JsonObject
            {
                ["gap"] = f.GapId,
                ["what"] = f.What,
                ["rules"] = DraftJson.Array(f.RuleIds),
            };

            if (f.Informational)
            {
                row["kind"] = "informational";
            }

            return (JsonNode?)row;
        }).ToArray());

    private static JsonObject Counts(IReadOnlyDictionary<string, int> counts) =>
        new(counts.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, (JsonNode?)JsonValue.Create(p.Value))));

    /// <summary>Active rules of one office by verdict and by kind (EP and PCT slice of plan step 7).</summary>
    private static JsonObject Coverage(IReadOnlyList<NormalisedRule> rules, IReadOnlyList<RuleAnalysis> analyses, LegacyLookups lookups, string office, bool patentOnly)
    {
        var ids = lookups.Countries.Values.Where(c => c.Name == office).Select(c => c.Id).ToHashSet();
        var inScope = rules
            .Where(r => r.Rule.Active && r.Rule.JurisdictionIds.Any(ids.Contains))
            .Where(r => !patentOnly || LegacyRead.IpTypes(r, lookups).Contains("PATENT", StringComparer.Ordinal))
            .Select(r => r.Id)
            .ToHashSet();
        var selected = analyses.Where(a => inScope.Contains(a.RuleId)).ToArray();
        return new JsonObject
        {
            ["activeRules"] = selected.Length,
            ["byVerdict"] = Counts(selected.GroupBy(a => a.Verdict, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal)),
            ["byKind"] = Counts(selected.GroupBy(a => a.Kind.Code, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal)),
        };
    }
}
