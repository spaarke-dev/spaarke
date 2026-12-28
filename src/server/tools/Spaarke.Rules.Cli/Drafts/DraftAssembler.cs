using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Spaarke.Rules.Analysis;
using Spaarke.Rules.Cli.Commands;
using Spaarke.Rules.Model;
using Spaarke.Rules.Validation;

namespace Spaarke.Rules.Cli.Drafts;

/// <summary>What happened to one draft rule file.</summary>
/// <param name="Source">The draft's path relative to the drafts folder (<c>rules/EP/PAT/EP-PAT-L1235.json</c>, <c>spike/EP-PCT/...</c>).</param>
/// <param name="RuleKey">The rule key, or empty when the file does not parse.</param>
/// <param name="Jurisdiction">The jurisdiction folder the draft counts under (<c>EP</c>, <c>MULTI</c>, <c>ANY</c>).</param>
/// <param name="IpTypes">The rule's IP types (schema names), in the rule's order.</param>
/// <param name="RuleType">The rule type, or empty when the file does not parse.</param>
/// <param name="Included">Whether the draft is in the assembled release.</param>
/// <param name="ReleasePath">Its path in the assembled tree when included.</param>
/// <param name="Reason">Why it is left out (<see cref="DraftReasons"/>); null when included.</param>
/// <param name="Detail">The reason in words, naming the rules that supersede it; null when included.</param>
/// <param name="Findings">The error findings that left it out (validation or analysis), as the CLI prints them.</param>
/// <param name="Warnings">
/// The warnings left on it in the assembled release when it is included (validation with <see cref="UncitedDraftPolicy"/>, and
/// analysis), as the CLI prints them, in finding order. No warning code leaves a draft out (task 213 review F2): a warning that one
/// member can never start (SA104) still leaves the rule's other members planning, so the rule stays in and the warning is listed.
/// </param>
internal sealed record DraftOutcome(
    string Source,
    string RuleKey,
    string Jurisdiction,
    IReadOnlyList<string> IpTypes,
    string RuleType,
    bool Included,
    string? ReleasePath,
    string? Reason,
    string? Detail,
    IReadOnlyList<string> Findings,
    IReadOnlyList<string> Warnings);

/// <summary>What happened to one draft catalog file.</summary>
internal sealed record CatalogOutcome(string Source, int Entries, int Kept, int DroppedAsCurated, string? ReleasePath);

/// <summary>An Action type whose scope was widened so the draft rules that trigger on it can fire.</summary>
internal sealed record ScopeWidening(string Catalog, string Code, IReadOnlyList<string> OfficesAdded, IReadOnlyList<string> IpTypesAdded, int Rules);

/// <summary>What happened to one draft signal map.</summary>
internal sealed record SignalMapOutcome(string Source, int Entries, bool Included, string? ReleasePath, string? Reason);

/// <summary>The assembled tree and the account of every draft.</summary>
/// <param name="OtherWarnings">The warnings of the assembled release that are not on a draft rule (catalogs, curated content, maps), as the CLI prints them.</param>
internal sealed record AssemblyResult(
    IReadOnlyList<DraftOutcome> Drafts,
    IReadOnlyList<CatalogOutcome> Catalogs,
    IReadOnlyList<ScopeWidening> Widenings,
    IReadOnlyList<SignalMapOutcome> SignalMaps,
    int CuratedRules,
    IReadOnlyDictionary<string, int> WarningCounts,
    IReadOnlyList<string> OtherWarnings,
    int Passes)
{
    /// <summary>The included drafts with an open question for a patent attorney, each taken by name (<see cref="Commands.OpenDoubts"/>).</summary>
    public IReadOnlyDictionary<string, string> OpenDoubts { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>The reasons a draft is left out of the assembled release.</summary>
internal static class DraftReasons
{
    /// <summary>Every legacy rule it was migrated from is covered by a curated rule of the release.</summary>
    public const string Superseded = "superseded";

    /// <summary>Held by task 203 under <c>_deferred/</c> (U-14, owner question Q-203-3).</summary>
    public const string Deferred = "deferred-u14";

    /// <summary>Listed in <c>drafts/withheld.json</c>: known to be wrong, and left out until its correction is confirmed.</summary>
    public const string Withheld = "withheld";

    /// <summary>Its rule key or release path is already taken.</summary>
    public const string Duplicate = "duplicate";

    /// <summary>The file does not parse as a rule.</summary>
    public const string Unparsable = "unparsable";

    /// <summary>The validator or the static analysis reports an error on it in the assembled release.</summary>
    public const string Findings = "error-findings";
}

/// <summary>
/// Assembles one release tree from the curated content folder and the task 203 drafts folder (task 213, owner direction 2026-12-09:
/// every migrated draft, every jurisdiction). The curated content is copied byte for byte. Draft rules are added under
/// <c>rules/{JUR}/{AREA}/</c> unless a curated rule covers every legacy rule they came from (superseded), task 203 deferred them
/// (<c>_deferred/</c>, U-14), <c>withheld.json</c> names them or their key is taken. Draft catalogs are added without the entries the curated catalogs already define
/// (the curated definition wins); an Action type a draft rule triggers on is widened to that rule's offices and IP types where its
/// definition does not reach them (rule-preserving: the rule is not changed, the Action type is allowed where the rule says it
/// happens). Draft signal maps are added unless a curated map of the same name replaces them. Then the tree is validated (publish
/// stage, with <see cref="UncitedDraftPolicy"/>) and analysed, and each draft rule with an error is left out with its findings; this
/// repeats until no draft has an error. An error on curated content stops the assembly. The same inputs give the same tree and the
/// same account: no clock, no machine path.
/// </summary>
internal static class DraftAssembler
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly string[] CuratedFolders = ["calendars", "catalog", "parameters", "signal-map", "rules"];
    private const int MaxPasses = 10;

    /// <summary>Assembles into <paramref name="outFolder"/> (which must be empty or missing). Errors go to <paramref name="failures"/>.</summary>
    public static AssemblyResult? Assemble(string contentRoot, string draftsRoot, string outFolder, IReadOnlyList<string> updatableFields, List<CliFinding> failures)
    {
        var drafts = ReadDrafts(draftsRoot);
        var withheld = ReadWithheld(draftsRoot, drafts, failures);
        if (withheld is null)
        {
            return null;
        }

        var curatedRules = CuratedRules(contentRoot);
        var curatedLegacy = curatedRules.SelectMany(r => (r.MigratedFrom ?? []).Select(id => (Id: id, r.RuleKey)))
            .GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.Select(p => p.RuleKey).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList());
        var curatedKeys = curatedRules.Select(r => r.RuleKey).ToHashSet(StringComparer.Ordinal);

        // First decision: what is a candidate at all (not deferred, not superseded, parses, key and path free).
        var outcomes = new Dictionary<string, DraftOutcome>(StringComparer.Ordinal);
        var candidates = new SortedDictionary<string, (DraftFile File, string Path)>(StringComparer.Ordinal);
        var takenKeys = new HashSet<string>(curatedKeys, StringComparer.Ordinal);
        var takenPaths = curatedRules.Select(r => r.Path).ToHashSet(StringComparer.Ordinal);
        foreach (var draft in drafts)
        {
            var excluded = FirstDecision(draft, curatedLegacy, withheld, takenKeys, takenPaths, out var path);
            if (excluded is not null)
            {
                outcomes[draft.Source] = excluded;
                continue;
            }

            takenKeys.Add(draft.Document!.RuleKey);
            takenPaths.Add(path!);
            candidates[path!] = (draft, path!);
        }

        var catalogs = new List<CatalogOutcome>();
        var widenings = new List<ScopeWidening>();
        var maps = new List<SignalMapOutcome>();
        var warnings = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var finalWarnings = new List<CliFinding>();
        var pass = 0;
        while (true)
        {
            pass++;
            catalogs.Clear();
            widenings.Clear();
            maps.Clear();
            Write(contentRoot, draftsRoot, outFolder, candidates.Values.ToList(), catalogs, widenings, maps);

            var tree = ContentTree.Load(outFolder);
            var all = new List<CliFinding>(tree.Findings);
            all.AddRange(UncitedDraftPolicy.Apply(ValidateCommand.Check(tree, RuleValidationStage.Publish, updatableFields), tree));
            all.AddRange(Analyse(tree));

            var draftPaths = candidates.Keys.ToHashSet(StringComparer.Ordinal);
            var draftMaps = maps.Where(m => m.Included).Select(m => m.ReleasePath!).ToHashSet(StringComparer.Ordinal);
            var errors = all.Where(f => f.Severity == ContentSeverity.Error).ToList();

            // RV057 (reference data not supplied, e.g. no --updatable-field) is the caller's omission, not a defect of a rule: it
            // stops the run. Left to the exclusion below it would drop every draft that writes a field, reported as an error finding
            // on the rule (issue 4352: 14 drafts of 2027.Q1-full-draft2 left out of a cut run without --updatable-field).
            var dataMissing = errors.Where(f => string.Equals(f.Code, DiagnosticCodes.ReferenceDataMissing, StringComparison.Ordinal)).ToList();
            if (dataMissing.Count > 0)
            {
                failures.AddRange(dataMissing);
                return null;
            }

            var onCurated = errors.Where(f => !draftPaths.Contains(f.Source) && !draftMaps.Contains(f.Source)).ToList();
            if (onCurated.Count > 0)
            {
                failures.AddRange(onCurated);
                return null;
            }

            var onDrafts = errors.Where(f => draftPaths.Contains(f.Source)).GroupBy(f => f.Source, StringComparer.Ordinal).ToList();
            var onMaps = errors.Where(f => draftMaps.Contains(f.Source)).ToList();
            if (onDrafts.Count == 0 && onMaps.Count == 0)
            {
                warnings.Clear();
                finalWarnings = all.Where(f => f.Severity == ContentSeverity.Warning).ToList();
                finalWarnings.Sort(CliFinding.Order);
                foreach (var group in finalWarnings.GroupBy(f => f.Code, StringComparer.Ordinal))
                {
                    warnings[group.Key] = group.Count();
                }

                break;
            }

            if (onMaps.Count > 0 || pass >= MaxPasses)
            {
                // A draft signal map with an error (or no convergence) is not decided by dropping rules: it is reported and stops the run.
                failures.AddRange(onMaps.Count > 0 ? onMaps : onDrafts.SelectMany(g => g));
                return null;
            }

            foreach (var group in onDrafts)
            {
                var (file, _) = candidates[group.Key];
                candidates.Remove(group.Key);
                var sorted = group.ToList();
                sorted.Sort(CliFinding.Order);
                outcomes[file.Source] = Outcome(file, included: false, null, DraftReasons.Findings, "the validator or the static analysis reports an error on it in the assembled release", sorted.Select(f => f.ToString()).ToList());
            }
        }

        var onDraft = finalWarnings.Where(f => candidates.ContainsKey(f.Source)).ToLookup(f => f.Source, StringComparer.Ordinal);
        foreach (var (file, path) in candidates.Values)
        {
            outcomes[file.Source] = Outcome(file, included: true, path, null, null, []) with { Warnings = onDraft[path].Select(f => f.ToString()).ToList() };
        }

        return new AssemblyResult(
            drafts.Select(d => outcomes[d.Source]).ToList(),
            catalogs.ToList(),
            widenings.ToList(),
            maps.ToList(),
            curatedRules.Count,
            warnings,
            finalWarnings.Where(f => !candidates.ContainsKey(f.Source)).Select(f => f.ToString()).ToList(),
            pass);
    }

    private static IEnumerable<CliFinding> Analyse(ContentTree tree)
    {
        var input = new AnalysisInput
        {
            Rules = tree.Rules.Where(r => r.Document is not null).Select(r => new AnalysisRuleFile(r.Source, r.Document!)).ToList(),
            Catalog = tree.Catalog,
            CatalogNames = tree.CatalogNames,
            SignalMaps = tree.SignalMaps.Select(m => new AnalysisSignalMapFile(m.Key, m.Value)).ToList(),
            Stage = RuleValidationStage.Load,
        };
        return StructuralChecks.Run(input).Findings.Concat(DeepChecks.Run(input).Findings).Select(CliFinding.From);
    }

    // ---- drafts ----------------------------------------------------------------------------------------------------

    /// <summary>One draft rule file as read.</summary>
    internal sealed record DraftFile(string Source, string Kind, string Json, RuleDocument? Document, string? ParseError);

    private sealed record CuratedRule(string Path, string RuleKey, IReadOnlyList<int>? MigratedFrom);

    private static List<DraftFile> ReadDrafts(string draftsRoot)
    {
        var files = new List<DraftFile>();
        foreach (var kind in new[] { "rules", "spike", "_deferred" })
        {
            var folder = Path.Combine(draftsRoot, kind);
            if (!Directory.Exists(folder))
            {
                continue;
            }

            foreach (var path in Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories))
            {
                var source = ContentTree.Relative(draftsRoot, path);
                if (source.Split('/').Contains("signal-map", StringComparer.Ordinal))
                {
                    continue; // spike and deferred signal maps are accounted for with the maps
                }

                var json = File.ReadAllText(path);
                files.Add(RuleJson.TryParse(json, out var document, out var error)
                    ? new DraftFile(source, kind, json, document, null)
                    : new DraftFile(source, kind, json, null, error.Message));
            }
        }

        files.Sort((left, right) => string.CompareOrdinal(left.Source, right.Source));
        return files;
    }

    /// <summary>
    /// The rules <c>withheld.json</c> leaves out, rule key to reason; empty without the file. A file that does not read, an entry
    /// without a reason and a key no draft has stop the run: a typing error must not let a wrong rule into a release.
    /// </summary>
    private static Dictionary<string, string>? ReadWithheld(string draftsRoot, List<DraftFile> drafts, List<CliFinding> failures)
    {
        const string name = "withheld.json";
        var path = Path.Combine(draftsRoot, name);
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            var withheld = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? throw new JsonException("it is null");
            var keys = drafts.Select(d => d.Document?.RuleKey).ToHashSet(StringComparer.Ordinal);
            var wrong = withheld.Where(w => !keys.Contains(w.Key) || string.IsNullOrWhiteSpace(w.Value)).Select(w => w.Key).Order(StringComparer.Ordinal).ToList();
            if (wrong.Count == 0)
            {
                return withheld;
            }

            failures.Add(new CliFinding(ContentSeverity.Error, "WITHHELD-ENTRY", "drafts/" + name, string.Empty, "no draft has this rule key, or its reason is empty: " + string.Join(", ", wrong)));
        }
        catch (JsonException ex)
        {
            failures.Add(new CliFinding(ContentSeverity.Error, "WITHHELD-FILE", "drafts/" + name, string.Empty, "not an object of rule key to reason: " + ex.Message));
        }

        return null;
    }

    private static List<CuratedRule> CuratedRules(string contentRoot)
    {
        var folder = Path.Combine(contentRoot, "rules");
        if (!Directory.Exists(folder))
        {
            return [];
        }

        return Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories)
            .Select(path => (Path: ContentTree.Relative(contentRoot, path), Json: File.ReadAllText(path)))
            .Select(f => RuleJson.TryParse(f.Json, out var document, out _) ? new CuratedRule(f.Path, document.RuleKey, document.MigratedFrom) : null)
            .OfType<CuratedRule>()
            .OrderBy(r => r.Path, StringComparer.Ordinal)
            .ToList();
    }

    private static DraftOutcome? FirstDecision(DraftFile draft, Dictionary<int, List<string>> curatedLegacy, Dictionary<string, string> withheld, HashSet<string> takenKeys, HashSet<string> takenPaths, out string? path)
    {
        path = null;
        if (draft.Document is not { } document)
        {
            return Outcome(draft, included: false, null, DraftReasons.Unparsable, "the file does not parse as a rule", [draft.ParseError ?? string.Empty]);
        }

        if (string.Equals(draft.Kind, "_deferred", StringComparison.Ordinal))
        {
            return Outcome(draft, included: false, null, DraftReasons.Deferred,
                "deferred by task 203 (U-14): the legacy proceeding subtype is not tested, so the rule would apply to filings the legacy rule excluded; owner question Q-203-3 is open", []);
        }

        var legacy = document.MigratedFrom ?? [];
        if (legacy.Count > 0 && legacy.All(curatedLegacy.ContainsKey))
        {
            var by = legacy.SelectMany(id => curatedLegacy[id]).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
            return Outcome(draft, included: false, null, DraftReasons.Superseded,
                "every legacy rule it was migrated from is covered by the curated rule(s) " + string.Join(", ", by), []);
        }

        if (withheld.TryGetValue(document.RuleKey, out var why))
        {
            return Outcome(draft, included: false, null, DraftReasons.Withheld, why, []);
        }

        var target = ReleasePath(draft, document);
        if (takenKeys.Contains(document.RuleKey) || takenPaths.Contains(target))
        {
            return Outcome(draft, included: false, null, DraftReasons.Duplicate,
                "the rule key " + document.RuleKey + " or the release path " + target + " is already taken", []);
        }

        path = target;
        return null;
    }

    // A rules/ draft keeps its path; a spike draft goes under rules/{JUR}/{AREA}/ from its key (EP-PAT-ART94-3-P2M -> rules/EP/PAT/).
    private static string ReleasePath(DraftFile draft, RuleDocument document)
    {
        if (string.Equals(draft.Kind, "rules", StringComparison.Ordinal))
        {
            return draft.Source;
        }

        var parts = document.RuleKey.Split('-');
        return "rules/" + parts[0] + "/" + (parts.Length > 1 ? parts[1] : "MISC") + "/" + Path.GetFileName(draft.Source);
    }

    private static DraftOutcome Outcome(DraftFile draft, bool included, string? releasePath, string? reason, string? detail, IReadOnlyList<string> findings) =>
        new(
            draft.Source,
            draft.Document?.RuleKey ?? string.Empty,
            Jurisdiction(draft),
            draft.Document?.Scope.IpTypes.Select(ContentEnumNames.ToSchemaName).ToList() ?? [],
            draft.Document is { } d ? d.RuleType.ToString() : string.Empty,
            included,
            releasePath,
            reason,
            detail,
            findings,
            []);

    private static string Jurisdiction(DraftFile draft)
    {
        var parts = draft.Source.Split('/');
        if (string.Equals(draft.Kind, "spike", StringComparison.Ordinal))
        {
            return draft.Document?.RuleKey.Split('-')[0] ?? parts[1];
        }

        return parts.Length > 1 ? parts[1] : string.Empty;
    }

    // ---- writing the tree -------------------------------------------------------------------------------------------

    private static void Write(
        string contentRoot,
        string draftsRoot,
        string outFolder,
        IReadOnlyList<(DraftFile File, string Path)> candidates,
        List<CatalogOutcome> catalogs,
        List<ScopeWidening> widenings,
        List<SignalMapOutcome> maps)
    {
        if (Directory.Exists(outFolder))
        {
            Directory.Delete(outFolder, recursive: true);
        }

        Directory.CreateDirectory(outFolder);
        foreach (var folder in CuratedFolders)
        {
            CopyFolder(Path.Combine(contentRoot, folder), Path.Combine(outFolder, folder));
        }

        foreach (var (file, path) in candidates)
        {
            WriteText(outFolder, path, file.Json);
        }

        MergeCatalogs(draftsRoot, outFolder, catalogs);
        Widen(outFolder, candidates.Select(c => c.File.Document!).ToList(), widenings);
        AddSignalMaps(draftsRoot, outFolder, maps);
    }

    private static void MergeCatalogs(string draftsRoot, string outFolder, List<CatalogOutcome> outcomes)
    {
        var curated = new HashSet<(string Section, string Code)>();
        foreach (var path in Directory.EnumerateFiles(Path.Combine(outFolder, "catalog"), "*.json").Order(StringComparer.Ordinal))
        {
            foreach (var (section, entry) in Entries(JsonNode.Parse(File.ReadAllText(path))!.AsObject()))
            {
                curated.Add((section, Code(entry)));
            }
        }

        var folder = Path.Combine(draftsRoot, "catalog");
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var path in Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(path);
            var catalog = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            var entries = Entries(catalog).ToList();
            var dropped = 0;
            foreach (var (section, entry) in entries.Where(e => curated.Contains((e.Section, Code(e.Entry)))).ToList())
            {
                catalog[section]!.AsArray().Remove(entry);
                dropped++;
            }

            var kept = entries.Count - dropped;
            var target = "catalog/" + name;
            if (kept == 0)
            {
                outcomes.Add(new CatalogOutcome("catalog/" + name, entries.Count, 0, dropped, null));
                continue;
            }

            if (File.Exists(Path.Combine(outFolder, "catalog", name)))
            {
                throw new InvalidDataException("the draft catalog " + name + " has entries the curated catalog of the same name does not define; merge them by hand");
            }

            WriteText(outFolder, target, catalog.ToJsonString(Indented) + "\n");
            outcomes.Add(new CatalogOutcome("catalog/" + name, entries.Count, kept, dropped, target));
        }
    }

    private static void Widen(string outFolder, IReadOnlyList<RuleDocument> drafts, List<ScopeWidening> widenings)
    {
        // What each triggered Action type must reach: the offices (but ANY, which every Action meets) and IP types of its draft rules.
        var needs = new Dictionary<string, (SortedSet<string> Offices, SortedSet<string> IpTypes, int Rules)>(StringComparer.Ordinal);
        foreach (var rule in drafts)
        {
            foreach (var code in (rule.Match.Trigger as ActionTypeTrigger)?.Codes ?? [])
            {
                if (!needs.TryGetValue(code, out var need))
                {
                    need = (new SortedSet<string>(StringComparer.Ordinal), new SortedSet<string>(StringComparer.Ordinal), 0);
                }

                need.Offices.UnionWith(rule.Scope.Offices.Where(o => !string.Equals(o, "ANY", StringComparison.Ordinal)));
                need.IpTypes.UnionWith(rule.Scope.IpTypes.Select(ContentEnumNames.ToSchemaName));
                needs[code] = (need.Offices, need.IpTypes, need.Rules + 1);
            }
        }

        foreach (var path in Directory.EnumerateFiles(Path.Combine(outFolder, "catalog"), "*.json").Order(StringComparer.Ordinal))
        {
            var catalog = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            var changed = false;
            foreach (var (section, entry) in Entries(catalog))
            {
                if (!string.Equals(section, "actionTypes", StringComparison.Ordinal) || !needs.TryGetValue(Code(entry), out var need)
                    || entry["scope"] is not JsonObject scope)
                {
                    continue;
                }

                var offices = Strings(scope["offices"]);
                var ipTypes = Strings(scope["ipTypes"]);
                var officesAdded = offices.Contains("ANY") ? new List<string>() : need.Offices.Where(o => !offices.Contains(o)).ToList();
                var ipTypesAdded = need.IpTypes.Where(t => !ipTypes.Contains(t)).ToList();
                if (officesAdded.Count == 0 && ipTypesAdded.Count == 0)
                {
                    continue;
                }

                scope["offices"] = new JsonArray(offices.Concat(officesAdded).Select(o => (JsonNode)JsonValue.Create(o)!).ToArray());
                scope["ipTypes"] = new JsonArray(ipTypes.Concat(ipTypesAdded).Select(t => (JsonNode)JsonValue.Create(t)!).ToArray());
                widenings.Add(new ScopeWidening(ContentTree.Relative(outFolder, path), Code(entry), officesAdded, ipTypesAdded, need.Rules));
                changed = true;
            }

            if (changed)
            {
                File.WriteAllText(path, catalog.ToJsonString(Indented) + "\n");
            }
        }
    }

    private static void AddSignalMaps(string draftsRoot, string outFolder, List<SignalMapOutcome> outcomes)
    {
        foreach (var (folder, reason) in new[]
        {
            ("signal-map", (string?)null),
            ("spike/signal-map", "task 004 spike map; the curated US maps of task 209 replace it"),
            ("_deferred/signal-map", "deferred by task 203 (U-14, owner question Q-203-3)"),
        })
        {
            var directory = Path.Combine(draftsRoot, folder);
            if (!Directory.Exists(directory))
            {
                continue;
            }

            foreach (var path in Directory.EnumerateFiles(directory, "*.json").Order(StringComparer.Ordinal))
            {
                var source = ContentTree.Relative(draftsRoot, path);
                var json = File.ReadAllText(path);
                var entries = JsonNode.Parse(json)!.AsObject()["entries"] is JsonArray list ? list.Count : 0;
                var target = "signal-map/" + Path.GetFileName(path);
                if (reason is not null)
                {
                    outcomes.Add(new SignalMapOutcome(source, entries, false, null, reason));
                }
                else if (File.Exists(Path.Combine(outFolder, "signal-map", Path.GetFileName(path))))
                {
                    outcomes.Add(new SignalMapOutcome(source, entries, false, null, "the curated map " + target + " replaces it (tasks 209 and 512 chose which legacy entries to carry)"));
                }
                else
                {
                    WriteText(outFolder, target, json);
                    outcomes.Add(new SignalMapOutcome(source, entries, true, target, null));
                }
            }
        }
    }

    private static IEnumerable<(string Section, JsonObject Entry)> Entries(JsonObject catalog)
    {
        foreach (var (name, value) in catalog.ToList())
        {
            if (value is JsonArray array)
            {
                foreach (var item in array.OfType<JsonObject>().Where(o => o["code"] is JsonValue).ToList())
                {
                    yield return (name, item);
                }
            }
        }
    }

    private static string Code(JsonObject entry) => entry["code"]!.GetValue<string>();

    private static List<string> Strings(JsonNode? node) =>
        node is JsonArray array ? array.Select(n => n!.GetValue<string>()).ToList() : [];

    private static void WriteText(string root, string relative, string text)
    {
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static void CopyFolder(string from, string to)
    {
        if (!Directory.Exists(from))
        {
            return;
        }

        foreach (var path in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, path));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(path, target);
        }
    }
}
