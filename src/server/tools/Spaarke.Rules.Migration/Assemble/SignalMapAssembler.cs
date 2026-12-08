using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Spaarke.Rules.Migration.Classify;
using Spaarke.Rules.Migration.Normalise;
using Spaarke.Rules.Migration.Vocabulary;

namespace Spaarke.Rules.Migration.Assemble;

/// <summary>The US signal map draft with its findings and counts (ids and numbers only).</summary>
public sealed record SignalMapResult(
    JsonObject Document,
    IReadOnlyList<GapFinding> Findings,
    IReadOnlyDictionary<string, int> Counts,
    IReadOnlyList<long> MigratedFrom);

/// <summary>
/// Converts the US document rules into a signal map (spike plan step 6, review R2): every active rule the
/// classifier sends to the signal map (DOC-ACTION, and DOC-TASK with no due date, which logs an outgoing
/// filing) that applies to the US, plus the closing signals of the assembled US blocks. One entry per
/// (source, value, match mode, Action type, IP types); identical entries are merged. What does not fit is a
/// finding, never a silent drop.
/// </summary>
public static partial class SignalMapAssembler
{
    public const string File = "signal-map/US.json";
    public const string PatentSource = "USPTO_PATENTS";
    public const string TrademarkSource = "USPTO_TRADEMARKS";

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_./-]*$")]
    private static partial Regex CodeShape();

    private sealed record Draft(string Source, bool Title, string MatchMode, string Value, IReadOnlyList<string> IpTypes, string ActionTypeCode, long RuleId);

    public static SignalMapResult Assemble(
        IReadOnlyList<NormalisedRule> rules,
        IReadOnlyList<RuleAnalysis> analyses,
        LegacyLookups lookups,
        IReadOnlyList<BlockSpec> blocks)
    {
        var byId = rules.ToDictionary(r => r.Id);
        var us = lookups.Countries.Values.Where(c => c.Name == "United States").Select(c => c.Id).ToHashSet();
        var findings = new List<GapFinding>();
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var drafts = new List<Draft>();

        void Find(string gap, long ruleId, string what) => findings.Add(new GapFinding(gap, [ruleId], what));
        void Count(string name) => counts[name] = counts.GetValueOrDefault(name) + 1;

        foreach (var analysis in analyses.Where(a => a.Artifact == ArtifactKinds.SignalMapEntry))
        {
            var rule = byId[analysis.RuleId];
            if (!rule.Rule.Active || !rule.Rule.JurisdictionIds.Any(us.Contains))
            {
                continue;
            }

            var completedTask = analysis.Kind != RuleKinds.DocAction;
            Count(completedTask ? "rulesCompletedTask" : "rulesDocumentAction");
            var ipTypes = LegacyRead.IpTypes(rule, lookups);
            if (ipTypes.Count == 0)
            {
                Find(SpikeGaps.SignalNoIpType, rule.Id, "no-ip-type");
                Count("rulesSkippedNoIpType");
                continue;
            }

            var names = (completedTask ? rule.NewTasks : rule.NewActions).Select(o => Text.Key(o.Label)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            if (completedTask)
            {
                Find(SpikeGaps.SignalCompletedTask, rule.Id, "completed-task-synthesised-action");
            }

            if (rule.Conditions.Any(c => !IsDocumentField(c.Field)))
            {
                Find(SpikeGaps.SignalExtraConditions, rule.Id, "extra-conditions-not-carried");
            }

            var before = drafts.Count;
            foreach (var condition in rule.Conditions.Where(c => IsDocumentField(c.Field)))
            {
                var value = Text.Clean(condition.Value);
                var mode = MatchMode(condition.Operator);
                if (mode is null || value.Length == 0)
                {
                    Find(SpikeGaps.SignalNotEqualTo, rule.Id, "operator-not-expressible");
                    continue;
                }

                var title = condition.Field == VocabularyExtractor.DocumentDescription || (value.Any(char.IsWhiteSpace) && value.Any(char.IsLower));
                if (!title && !CodeShape().IsMatch(value))
                {
                    Find(SpikeGaps.SignalValueNotCodeShaped, rule.Id, "value-drafted-as-title");
                    title = true;
                }

                if (mode == "partial")
                {
                    Find(SpikeGaps.SignalContainsOnTitle, rule.Id, "substring-test-approximated");
                }

                foreach (var (source, types) in Sources(ipTypes))
                {
                    foreach (var name in names)
                    {
                        drafts.Add(new Draft(source, title, mode == "partial" ? (title ? "phrase" : "prefix") : "exact", value, types, CodeOf(name, source), rule.Id));
                    }
                }
            }

            if (drafts.Count == before)
            {
                Count("rulesWithoutEntry");
            }
        }

        foreach (var block in blocks.Where(b => b.Office == "US"))
        {
            foreach (var closing in block.Closings)
            {
                var rule = byId[closing.RuleId];
                var ipTypes = LegacyRead.IpTypes(rule, lookups);
                foreach (var condition in rule.Conditions.Where(c => c.Field == VocabularyExtractor.DocumentCode && c.Operator == LegacyRead.EqualTo))
                {
                    var value = Text.Clean(condition.Value);
                    foreach (var (source, types) in Sources(ipTypes))
                    {
                        drafts.Add(new Draft(source, false, "exact", value, types, closing.Signals[value], rule.Id));
                    }
                }

                Count("rulesClosingSignal");
            }
        }

        counts["entriesBeforeMerge"] = drafts.Count;
        // One entry per signal and Action type: the IP types of the merged rules are unioned.
        var merged = drafts
            .GroupBy(d => (d.Source, d.Title, d.MatchMode, d.Value, d.ActionTypeCode))
            .Select(g => (
                Draft: g.First() with { IpTypes = LegacyRead.IpTypeOrder.Where(t => g.Any(d => d.IpTypes.Contains(t, StringComparer.Ordinal))).ToArray() },
                RuleIds: g.Select(d => d.RuleId).Distinct().Order().ToArray()))
            .OrderBy(e => e.Draft.Title)
            .ThenBy(e => e.Draft.Source, StringComparer.Ordinal)
            .ThenBy(e => e.Draft.Value, StringComparer.Ordinal)
            .ThenBy(e => e.Draft.MatchMode, StringComparer.Ordinal)
            .ThenBy(e => e.Draft.ActionTypeCode, StringComparer.Ordinal)
            .ThenBy(e => string.Join(',', e.Draft.IpTypes), StringComparer.Ordinal)
            .ToArray();

        foreach (var conflict in merged
            .GroupBy(e => (e.Draft.Source, e.Draft.Title, e.Draft.MatchMode, Value: e.Draft.Title ? Text.Key(e.Draft.Value) : e.Draft.Value))
            .Where(g => g.Select(e => e.Draft.ActionTypeCode).Distinct(StringComparer.Ordinal).Count() > 1))
        {
            Count("valuesWithSeveralActionTypes");
            findings.Add(new GapFinding(SpikeGaps.SignalSeveralActionTypes, conflict.SelectMany(e => e.RuleIds).Distinct().Order().ToArray(), "one-signal-several-action-types"));
        }

        var entries = new JsonArray();
        var number = 0;
        foreach (var (draft, ruleIds) in merged)
        {
            if (ruleIds.Length > 200)
            {
                throw new AssemblyException($"A signal value merges {ruleIds.Length} rules; schema v1 allows 200 in migratedFrom.");
            }

            number++;
            var entry = new JsonObject
            {
                ["id"] = $"US-{number:0000}",
                ["source"] = draft.Source,
                ["signalKind"] = draft.Title ? "titlePhrase" : "ifwDocumentCode",
                ["precedence"] = draft.Title ? "titlePhrase" : "structuredCode",
                ["matchMode"] = draft.MatchMode,
                ["value"] = draft.Value,
                ["scope"] = new JsonObject { ["offices"] = DraftJson.Array(["US"]), ["ipTypes"] = DraftJson.Array(draft.IpTypes) },
                ["effective"] = new JsonObject { ["from"] = DraftJson.PlaceholderEffectiveFrom },
                ["actionTypeCode"] = draft.ActionTypeCode,
                ["baseDate"] = "documentDate",
                ["maxTrust"] = "yellow",
            };

            if (!draft.Title && draft.MatchMode == "exact" && SpikeSpecs.CorpusFixtures.TryGetValue((draft.ActionTypeCode, draft.Value), out var fixtures))
            {
                entry["fixtures"] = DraftJson.Array(fixtures);
                Count("entriesWithFixture");
            }

            entry["migratedFrom"] = DraftJson.Array(ruleIds);
            entries.Add(entry);
        }

        counts["entries"] = number;
        counts["entriesTitlePhrase"] = merged.Count(e => e.Draft.Title);
        counts["entriesCode"] = merged.Count(e => !e.Draft.Title);

        var ordered = BlockAssembler.Order(findings);
        var gaps = ordered.Select(f => f.GapId).Append(SpikeGaps.NoEffectiveDates).Append(SpikeGaps.SignalBaseDateDocumentDate).Append("SV-16")
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var document = new JsonObject
        {
            ["schemaVersion"] = "1.0",
            ["signalMapId"] = "US",
            ["description"] = "Draft - not counsel-verified. Assembled by the migration spike (task 004) from the US document rules; codes are proposals, every entry is capped at yellow and dated at the document date as the legacy rules did.",
            ["assurance"] = DraftJson.Assurance,
            ["gaps"] = DraftJson.Array(gaps),
            ["entries"] = entries,
        };

        var migratedFrom = merged.SelectMany(e => e.RuleIds).Distinct().Order().ToArray();
        return new SignalMapResult(document, ordered, counts, migratedFrom);
    }

    private static bool IsDocumentField(string field) => field is VocabularyExtractor.DocumentCode or VocabularyExtractor.DocumentDescription;

    /// <summary>
    /// exact for EqualTo, partial for a substring or prefix test, null for anything a signal cannot express. A negated operator
    /// (DoesNotContains, NotEqualTo, ...) is null whatever words it holds: a signal is a positive match, so converting "does not
    /// contain X" would turn it into "contains X".
    /// </summary>
    private static string? MatchMode(string op) =>
        op == LegacyRead.EqualTo ? "exact"
        : op.StartsWith("DoesNot", StringComparison.OrdinalIgnoreCase) || op.StartsWith("Not", StringComparison.OrdinalIgnoreCase) ? null
        : op.Contains("Contain", StringComparison.OrdinalIgnoreCase) || op.Contains("Start", StringComparison.OrdinalIgnoreCase) || op.Contains("Begin", StringComparison.OrdinalIgnoreCase) ? "partial"
        : null;

    /// <summary>A rule covering patents and trademarks becomes one entry per USPTO source.</summary>
    private static IEnumerable<(string Source, IReadOnlyList<string> IpTypes)> Sources(IReadOnlyList<string> ipTypes)
    {
        var patent = ipTypes.Where(t => t != "TRADEMARK").ToArray();
        if (patent.Length > 0)
        {
            yield return (PatentSource, patent);
        }

        if (ipTypes.Contains("TRADEMARK", StringComparer.Ordinal))
        {
            yield return (TrademarkSource, ["TRADEMARK"]);
        }
    }

    /// <summary>The curated code when it belongs to the source's office area, else the vocabulary candidate code.</summary>
    private static string CodeOf(string nameKey, string source) =>
        SpikeSpecs.ActionCodes.TryGetValue(nameKey, out var code) && SpikeSpecs.IsTrademarkCode(code) == (source == TrademarkSource) && code.StartsWith("US.", StringComparison.Ordinal)
            ? code
            : VocabularyExtractor.CandidateCode("ACTION.", nameKey);
}
