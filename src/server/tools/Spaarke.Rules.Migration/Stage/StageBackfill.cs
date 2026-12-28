using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Spaarke.Rules.Migration.Assemble;

namespace Spaarke.Rules.Migration.Stage;

/// <summary>Why a rule's <c>stage</c> was not set (or that it was).</summary>
public enum StageDecisionKind
{
    /// <summary>Every legacy id the rule came from is classified, and all of them have the same stage: the rule gets it.</summary>
    Set,

    /// <summary>The legacy ids are classified but disagree: the rule's stage stays unset and the rule is listed in the report.</summary>
    Conflict,

    /// <summary>The rule has no <c>migratedFrom</c> (authored or Helios content), or one of its ids has no classification: unset, listed in the report.</summary>
    None,
}

/// <summary>The decision for one rule. <see cref="Reason"/> is a short code (<c>agree</c>, <c>disagree</c>, <c>no-migratedFrom</c>, <c>unclassified-id</c>).</summary>
public sealed record StageDecision(StageDecisionKind Kind, string? Stage, string Reason, IReadOnlyDictionary<string, IReadOnlyList<long>> LegacyIdsByStage);

/// <summary>One rule file the backfill read, and what it decided.</summary>
public sealed record StageBackfillEntry(string RuleKey, string Path, StageDecision Decision, bool Changed);

/// <summary>The result of a backfill over a set of rule files, in path order.</summary>
public sealed record StageBackfillResult(IReadOnlyList<StageBackfillEntry> Entries)
{
    public int Set => Entries.Count(e => e.Decision.Kind == StageDecisionKind.Set);

    public int Conflict => Entries.Count(e => e.Decision.Kind == StageDecisionKind.Conflict);

    public int None => Entries.Count(e => e.Decision.Kind == StageDecisionKind.None);

    public int Changed => Entries.Count(e => e.Changed);
}

/// <summary>
/// Task 606b: sets the optional rule-level <c>stage</c> on the migrated draft rules from the migration's classification report
/// (<c>classification.json</c>, one <c>{id, stage}</c> line per legacy rule). Deterministic and idempotent: the output is a function of the
/// classification and the rule files, so a second run changes nothing. Reads and writes files only (no legacy data, no network).
/// </summary>
/// <remarks>
/// <para><b>Rule.</b> A rule gets a stage only when every legacy id in its <c>migratedFrom</c> is classified and all of them agree. A rule whose ids
/// disagree, a rule with no <c>migratedFrom</c> and a rule with an unclassified id are left with no stage and listed in the report. Nothing is guessed.</para>
/// <para><b>Edit, not rewrite.</b> The file's text is edited in place (one line, after <c>ruleType</c>), so the rest of the file keeps its bytes and the diff is one
/// line per rule. A stage already present is replaced (or removed when the decision is now "unset"), which is what makes a second run a no-op and a
/// changed classification reach the rules.</para>
/// <para><b>Releases are immutable.</b> This changes rule source files only; a release bundle already cut keeps its bytes and its hash. The next cut carries the stages.
/// A <c>migrate</c> run regenerates <c>drafts/rules</c> without them: run this command after it.</para>
/// </remarks>
public static partial class StageBackfill
{
    /// <summary>The schema's six stages (<c>rule.schema.json</c> <c>/properties/stage/enum</c>): the classification may name no other.</summary>
    public static readonly IReadOnlyList<string> Stages = ["FILING", "PROSECUTION", "GRANT", "MAINTENANCE", "APPEALS", "FORMALITIES"];

    /// <summary>The report file name, in the migration reports folder.</summary>
    public const string ReportFile = "stage-backfill.json";

    public const string ReportSchema = "spaarke.rules.migration.stage-backfill/1";

    [GeneratedRegex(@"^  ""ruleType"": ""[A-Za-z]+"",(?<eol>\r?\n)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex RuleTypeLine();

    [GeneratedRegex(@"^  ""stage"": ""[^""\r\n]*"",\r?\n", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex StageLine();

    /// <summary>The legacy id to stage map of a <c>classification.json</c>. A line with a stage outside the schema's six is refused (the report is wrong, not the rule).</summary>
    /// <exception cref="InvalidDataException">The report has no <c>rules</c> list, a line has no id, or a stage is not one of the six.</exception>
    public static IReadOnlyDictionary<long, string> ReadClassification(string classificationJson)
    {
        var root = JsonNode.Parse(classificationJson, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = false }) as JsonObject
                   ?? throw new InvalidDataException("The classification report is not a JSON object.");
        var rules = root["rules"] as JsonArray ?? throw new InvalidDataException("The classification report has no 'rules' list.");
        var map = new Dictionary<long, string>();
        foreach (var line in rules.OfType<JsonObject>())
        {
            var id = line["id"]?.GetValue<long>() ?? throw new InvalidDataException("A classification line has no id.");
            var stage = line["stage"]?.GetValue<string>();
            if (stage is null)
            {
                continue; // an unclassified legacy rule: a rule that came from it is "unclassified-id", never guessed
            }

            if (!Stages.Contains(stage, StringComparer.Ordinal))
            {
                throw new InvalidDataException($"Legacy rule {id} has stage '{stage}', which is not one of the schema's stages.");
            }

            if (!map.TryAdd(id, stage))
            {
                throw new InvalidDataException($"Legacy rule {id} is classified twice.");
            }
        }

        return map;
    }

    /// <summary>The decision for a rule that came from <paramref name="migratedFrom"/> (null or empty when it has none).</summary>
    public static StageDecision Decide(IReadOnlyList<long>? migratedFrom, IReadOnlyDictionary<long, string> stageById)
    {
        var empty = new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal);
        if (migratedFrom is null || migratedFrom.Count == 0)
        {
            return new StageDecision(StageDecisionKind.None, null, "no-migratedFrom", empty);
        }

        var byStage = new SortedDictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal);
        var unclassified = false;
        foreach (var group in migratedFrom.Distinct().Order().GroupBy(id => stageById.TryGetValue(id, out var s) ? s : null))
        {
            if (group.Key is null)
            {
                unclassified = true;
                continue;
            }

            byStage[group.Key] = group.ToList();
        }

        if (unclassified)
        {
            return new StageDecision(StageDecisionKind.None, null, "unclassified-id", byStage);
        }

        return byStage.Count == 1
            ? new StageDecision(StageDecisionKind.Set, byStage.Keys.Single(), "agree", byStage)
            : new StageDecision(StageDecisionKind.Conflict, null, "disagree", byStage);
    }

    /// <summary>
    /// The rule file's text with its <c>stage</c> line set to <paramref name="stage"/> (after the <c>ruleType</c> line), replaced, or removed when
    /// <paramref name="stage"/> is null. Every other byte is unchanged.
    /// </summary>
    /// <exception cref="InvalidDataException">The text has no <c>ruleType</c> line in the draft layout (two-space indent, one property per line).</exception>
    public static string Apply(string ruleText, string? stage)
    {
        var without = StageLine().Replace(ruleText, string.Empty, 1);
        if (stage is null)
        {
            return without;
        }

        var anchor = RuleTypeLine().Match(without);
        if (!anchor.Success)
        {
            throw new InvalidDataException("The rule file has no '  \"ruleType\": \"...\",' line to place the stage after.");
        }

        var eol = anchor.Groups["eol"].Value;
        return without.Insert(anchor.Index + anchor.Length, "  \"stage\": \"" + stage + "\"," + eol);
    }

    /// <summary>
    /// Backfills every <c>*.json</c> rule under <paramref name="roots"/> (each a folder, searched recursively, in path order). With
    /// <paramref name="write"/> false nothing is written: <see cref="StageBackfillEntry.Changed"/> says which files would change.
    /// </summary>
    public static StageBackfillResult Run(string contentFolder, IEnumerable<string> roots, IReadOnlyDictionary<long, string> stageById, bool write)
    {
        var entries = new List<StageBackfillEntry>();
        foreach (var root in roots)
        {
            var folder = System.IO.Path.Combine(contentFolder, root);
            if (!Directory.Exists(folder))
            {
                throw new DirectoryNotFoundException($"The rules folder '{root}' was not found under the content folder.");
            }

            foreach (var file in Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var bytes = File.ReadAllBytes(file);
                var text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
                using var document = JsonDocument.Parse(text);
                var ruleKey = document.RootElement.GetProperty("ruleKey").GetString()!;
                IReadOnlyList<long>? migratedFrom = document.RootElement.TryGetProperty("migratedFrom", out var from) && from.ValueKind == JsonValueKind.Array
                    ? from.EnumerateArray().Select(e => e.GetInt64()).ToList()
                    : null;

                var decision = Decide(migratedFrom, stageById);
                var updated = Apply(text, decision.Stage);
                var changed = !string.Equals(updated, text, StringComparison.Ordinal);
                if (changed && write)
                {
                    File.WriteAllBytes(file, new UTF8Encoding(false).GetBytes(updated));
                }

                entries.Add(new StageBackfillEntry(ruleKey, System.IO.Path.GetRelativePath(contentFolder, file).Replace('\\', '/'), decision, changed));
            }
        }

        return new StageBackfillResult(entries);
    }

    /// <summary>
    /// The report: the counts, and every rule left without a stage with the reason and its legacy ids by stage. Rule keys, paths, ids and stage
    /// codes only; no rule text. Deterministic (path order, no clock).
    /// </summary>
    public static string Report(StageBackfillResult result, IReadOnlyList<string> roots)
    {
        var byStage = new JsonObject();
        foreach (var stage in Stages)
        {
            byStage[stage] = result.Entries.Count(e => e.Decision.Stage == stage);
        }

        var left = new JsonArray();
        foreach (var entry in result.Entries.Where(e => e.Decision.Kind != StageDecisionKind.Set))
        {
            var ids = new JsonObject();
            foreach (var (stage, legacy) in entry.Decision.LegacyIdsByStage)
            {
                ids[stage] = new JsonArray(legacy.Select(id => (JsonNode)JsonValue.Create(id)).ToArray());
            }

            left.Add(new JsonObject
            {
                ["ruleKey"] = entry.RuleKey,
                ["path"] = entry.Path,
                ["outcome"] = entry.Decision.Kind == StageDecisionKind.Conflict ? "conflict" : "none",
                ["reason"] = entry.Decision.Reason,
                ["legacyIdsByStage"] = ids,
            });
        }

        var report = new JsonObject
        {
            ["schema"] = ReportSchema,
            ["assurance"] = DraftJson.Assurance,
            ["statement"] = "Draft - not counsel-verified. The rule stage is browsing metadata taken from the legacy classification; it is not read by evaluation.",
            ["source"] = "classification.json",
            ["roots"] = new JsonArray(roots.Select(r => (JsonNode)JsonValue.Create(r)).ToArray()),
            ["counts"] = new JsonObject
            {
                ["rules"] = result.Entries.Count,
                ["set"] = result.Set,
                ["conflict"] = result.Conflict,
                ["none"] = result.None,
            },
            ["setByStage"] = byStage,
            ["unset"] = left,
        };
        return DraftJson.Serialize(report);
    }
}
