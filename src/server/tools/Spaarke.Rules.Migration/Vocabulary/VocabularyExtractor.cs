using System.Text.RegularExpressions;
using Spaarke.Rules.Migration.Normalise;

namespace Spaarke.Rules.Migration.Vocabulary;

/// <summary>A distinct Action name or Task label with its candidate catalog code and review column.</summary>
public sealed record NameEntry(
    string Key,
    IReadOnlyList<string> Spellings,
    string Code,
    IReadOnlyList<long> CreatedBy,
    IReadOnlyList<long> ReferencedBy,
    IReadOnlyList<string> Flags);

/// <summary>A document code or title value tested by conditions: the legacy seed of a signal-map entry.</summary>
public sealed record SignalEntry(
    string Value,
    string Office,
    string Code,
    string KindGuess,
    IReadOnlyDictionary<string, int> Operators,
    IReadOnlyList<long> RuleIds);

/// <summary>A distinct value of a picklist or description field, with how often conditions test it.</summary>
public sealed record ValueEntry(string Value, int Count, bool NullLiteral);

/// <summary>
/// How the references in conditions resolve against the labels some rule creates (review Q3.4).
/// <see cref="DistinctDangling"/> counts the distinct cleaned (case kept) values among the dangling references.
/// </summary>
public sealed record ReferenceResolution(int Resolved, int Ambiguous, int Dangling, int OtherJurisdiction, int Total, int DistinctDangling);

/// <summary>Raw, cleaned and normalised distinct counts for one label set: the review's "52 differ only by whitespace or case".</summary>
public sealed record SpellingStats(int RawDistinct, int CleanDistinct, int NormalisedDistinct, int KeysWithSeveralSpellings);

/// <summary>Everything step 3 (vocabulary) extracts.</summary>
public sealed class VocabularyResult
{
    public required IReadOnlyList<NameEntry> ActionNames { get; init; }

    public required IReadOnlyList<NameEntry> TaskLabels { get; init; }

    public required IReadOnlyList<SignalEntry> DocumentCodes { get; init; }

    public required IReadOnlyList<ValueEntry> DocumentDescriptions { get; init; }

    /// <summary>Qualified field name to its distinct values.</summary>
    public required IReadOnlyDictionary<string, IReadOnlyList<ValueEntry>> Picklists { get; init; }

    public required IReadOnlyList<ValueEntry> StatusesTested { get; init; }

    public required IReadOnlyList<ValueEntry> StatusesWritten { get; init; }

    public required SpellingStats ActionSpelling { get; init; }

    public required SpellingStats TaskSpelling { get; init; }

    public required ReferenceResolution SubjectReferences { get; init; }

    public required ReferenceResolution ActionTypeReferences { get; init; }

    /// <summary>
    /// Raw, cleaned and normalised distinct counts over the labels of every outcome type (new Actions, new tasks,
    /// task updates and IP updates). The review's "52 differ only by whitespace or case" is this figure, not the task labels'.
    /// </summary>
    public required SpellingStats OutcomeLabelSpelling { get; init; }

    /// <summary>Field to the distinct (operator, value) pairs conditions test it with, values as stored (the review's 16 and 15).</summary>
    public required IReadOnlyDictionary<string, int> PicklistPairsAsStored { get; init; }

    /// <summary>Field to the distinct (operator, cleaned value) pairs conditions test it with.</summary>
    public required IReadOnlyDictionary<string, int> PicklistPairsCleaned { get; init; }

    /// <summary>Candidate code to the distinct keys that propose it (more than one key is a collision for review).</summary>
    public required IReadOnlyDictionary<string, IReadOnlyList<string>> Collisions { get; init; }

    public required IReadOnlyDictionary<string, int> DocumentCodesByOffice { get; init; }

    public required IReadOnlyList<string> DocCodeMasterUnused { get; init; }

    public required int DocCodeMasterCount { get; init; }
}

/// <summary>
/// Spike plan step 3: extracts and de-duplicates the vocabulary the rules use (Action names, task
/// labels, document codes and titles, description phrases, picklist labels and statuses) and proposes
/// a candidate catalog code for each, with collisions and near-duplicates flagged for review.
/// Identity is by code (design 6.7): labels are merged by cleaned, lower-cased key and are display only.
/// </summary>
public static partial class VocabularyExtractor
{
    public const string TaskSubject = "Task/Action.Subject";
    public const string ActionType = "Action.Action Type";
    public const string DocumentCode = "Document.Document Code";
    public const string DocumentDescription = "Document.Description";
    public const string TaskStatus = "Task/Action.Status";

    /// <summary>The picklist fields whose values are labels that must become codes (review Q6.2).</summary>
    public static IReadOnlyList<string> PicklistFields { get; } =
    [
        "IPRight.Relationship to Parent",
        "IPRight.Procedure",
        "IPRight.IP Right Status",
        "IPRight.Parent Country Code",
        "IPRight.SPC/PTE Eligible",
    ];

    [GeneratedRegex(@"\b\d+\s*(day|month|mo\.?|week)s?\b.*(due|response|period)|due date")]
    private static partial Regex EncodesPeriod();

    private sealed record Reference(NormalisedRule Rule, NormalisedCondition Condition);

    public static VocabularyResult Extract(LegacyDataSet data, IReadOnlyList<NormalisedRule> rules)
    {
        var lookups = data.Lookups;
        var jurisdictions = rules.ToDictionary(r => r.Id, r => r.Rule.JurisdictionIds.ToHashSet());

        var conditions = rules.SelectMany(r => r.Conditions.Select(c => new Reference(r, c))).ToArray();
        var actionRefs = conditions.Where(x => x.Condition.Field == ActionType && !x.Condition.IsNullLiteralStrict).ToArray();
        var subjectRefs = conditions.Where(x => x.Condition.Field == TaskSubject).ToArray();

        var actionOutcomes = rules.SelectMany(r => r.NewActions.Select(o => (Rule: r, Outcome: o))).ToArray();
        var taskOutcomes = rules.SelectMany(r => r.NewTasks.Select(o => (Rule: r, Outcome: o))).ToArray();

        var actionCreators = Creators(actionOutcomes);
        var taskCreators = Creators(taskOutcomes);

        var actionNames = BuildNames(actionOutcomes, actionRefs, actionCreators, "ACTION.", out var actionSpelling);
        var taskLabels = BuildNames(taskOutcomes, subjectRefs, taskCreators, "TASK.", out var taskSpelling);

        var collisions = new SortedDictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var group in actionNames.Concat(taskLabels).GroupBy(e => e.Code, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            collisions[group.Key] = group.Select(e => e.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        }

        actionNames = FlagCollisions(actionNames, collisions);
        taskLabels = FlagCollisions(taskLabels, collisions);

        var documentCodes = BuildSignals(conditions, jurisdictions, lookups);

        var picklists = new SortedDictionary<string, IReadOnlyList<ValueEntry>>(StringComparer.Ordinal);
        foreach (var field in PicklistFields)
        {
            picklists[field] = Values(conditions.Where(x => x.Condition.Field == field).Select(x => x.Condition.Value));
        }

        var statusWrites = rules
            .SelectMany(r => r.Updates)
            .Where(o => lookups.FieldName(o.FieldId) == TaskStatus)
            .Select(o => o.Value);

        var master = lookups.DocCodeMaster.Select(Text.Clean).ToArray();
        var used = documentCodes.Select(d => d.Value).ToHashSet(StringComparer.Ordinal);

        return new VocabularyResult
        {
            ActionNames = actionNames,
            TaskLabels = taskLabels,
            DocumentCodes = documentCodes,
            DocumentDescriptions = Values(conditions.Where(x => x.Condition.Field == DocumentDescription).Select(x => x.Condition.Value)),
            Picklists = picklists,
            StatusesTested = Values(conditions.Where(x => x.Condition.Field == TaskStatus).Select(x => x.Condition.Value)),
            StatusesWritten = Values(statusWrites),
            ActionSpelling = actionSpelling,
            TaskSpelling = taskSpelling,
            SubjectReferences = Resolve(subjectRefs, taskCreators, jurisdictions, substringForAllNonEqual: false),
            ActionTypeReferences = Resolve(actionRefs, actionCreators, jurisdictions, substringForAllNonEqual: true),
            OutcomeLabelSpelling = Spelling(data.Outcomes.Select(o => o.Label)),
            PicklistPairsAsStored = PicklistFields.ToDictionary(
                f => f,
                f => conditions
                    .Where(x => x.Condition.Field == f)
                    .Select(x => x.Condition.Operator + "|" + x.Condition.Value)
                    .Distinct(StringComparer.Ordinal)
                    .Count(),
                StringComparer.Ordinal),
            PicklistPairsCleaned = PicklistFields.ToDictionary(
                f => f,
                f => conditions
                    .Where(x => x.Condition.Field == f)
                    .Select(x => x.Condition.Operator + "|" + Text.Clean(x.Condition.Value))
                    .Distinct(StringComparer.Ordinal)
                    .Count(),
                StringComparer.Ordinal),
            Collisions = collisions,
            DocumentCodesByOffice = documentCodes
                .GroupBy(d => d.Office, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal),
            DocCodeMasterUnused = master.Where(m => !used.Contains(m)).OrderBy(m => m, StringComparer.Ordinal).ToArray(),
            DocCodeMasterCount = master.Length,
        };
    }

    /// <summary>The candidate code for a name: a prefix plus an upper-case slug. A proposal for review, never a decision.</summary>
    public static string CandidateCode(string prefix, string key) => prefix + Text.Slug(key);

    private static SortedDictionary<string, List<long>> Creators((NormalisedRule Rule, LegacyOutcome Outcome)[] outcomes)
    {
        var map = new SortedDictionary<string, List<long>>(StringComparer.Ordinal);
        foreach (var (rule, outcome) in outcomes)
        {
            var key = Text.Key(outcome.Label);
            if (!map.TryGetValue(key, out var list))
            {
                map[key] = list = [];
            }

            list.Add(rule.Id);
        }

        return map;
    }

    private static IReadOnlyList<NameEntry> BuildNames(
        (NormalisedRule Rule, LegacyOutcome Outcome)[] outcomes,
        Reference[] references,
        SortedDictionary<string, List<long>> creators,
        string prefix,
        out SpellingStats stats)
    {
        var rawByKey = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (_, outcome) in outcomes)
        {
            var key = Text.Key(outcome.Label);
            if (!rawByKey.TryGetValue(key, out var set))
            {
                rawByKey[key] = set = new HashSet<string>(StringComparer.Ordinal);
            }

            set.Add(outcome.Label ?? string.Empty);
        }

        stats = new SpellingStats(
            outcomes.Select(o => o.Outcome.Label ?? string.Empty).Distinct(StringComparer.Ordinal).Count(),
            outcomes.Select(o => Text.Clean(o.Outcome.Label)).Distinct(StringComparer.Ordinal).Count(),
            creators.Count,
            rawByKey.Count(p => p.Value.Count > 1));

        // Only exact references name a label. Contains and StartsWith references are fragments.
        var referencedBy = new Dictionary<string, SortedSet<long>>(StringComparer.Ordinal);
        var referenceSpellings = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var reference in references.Where(r => r.Condition.Operator == "EqualTo"))
        {
            var key = Text.Key(reference.Condition.Value);
            if (!referencedBy.TryGetValue(key, out var ids))
            {
                referencedBy[key] = ids = [];
                referenceSpellings[key] = new SortedSet<string>(StringComparer.Ordinal);
            }

            ids.Add(reference.Rule.Id);
            referenceSpellings[key].Add(Text.Clean(reference.Condition.Value));
        }

        var entries = new List<NameEntry>();
        foreach (var key in creators.Keys.Concat(referencedBy.Keys).Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal))
        {
            var created = creators.TryGetValue(key, out var creatorIds);
            var spellings = created
                ? rawByKey[key].Select(Text.Clean).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToArray()
                : referenceSpellings[key].ToArray();

            var flags = new SortedSet<string>(StringComparer.Ordinal);
            if (key.Length == 0)
            {
                flags.Add("empty-label");
            }

            if (created && rawByKey[key].Count > 1)
            {
                flags.Add("multi-spelling");
            }

            if (!created)
            {
                flags.Add("dangling-reference");
            }

            if (EncodesPeriod().IsMatch(key))
            {
                flags.Add("encodes-period");
            }

            entries.Add(new NameEntry(
                key,
                spellings,
                CandidateCode(prefix, key),
                created ? creatorIds!.Distinct().OrderBy(i => i).ToArray() : [],
                referencedBy.TryGetValue(key, out var refs) ? refs.ToArray() : [],
                flags.ToArray()));
        }

        return entries;
    }

    private static IReadOnlyList<NameEntry> FlagCollisions(
        IReadOnlyList<NameEntry> entries,
        IReadOnlyDictionary<string, IReadOnlyList<string>> collisions) =>
        entries
            .Select(e => collisions.ContainsKey(e.Code)
                ? e with { Flags = e.Flags.Append("code-collision").OrderBy(f => f, StringComparer.Ordinal).ToArray() }
                : e)
            .ToArray();

    private static ReferenceResolution Resolve(
        Reference[] references,
        SortedDictionary<string, List<long>> creators,
        Dictionary<long, HashSet<long>> jurisdictions,
        bool substringForAllNonEqual)
    {
        int resolved = 0, ambiguous = 0, dangling = 0, other = 0;
        var danglingValues = new HashSet<string>(StringComparer.Ordinal);
        foreach (var reference in references)
        {
            var value = Text.Key(reference.Condition.Value);
            var op = reference.Condition.Operator;

            IEnumerable<long> candidates;
            if (op == "EqualTo")
            {
                candidates = creators.TryGetValue(value, out var exact) ? exact : [];
            }
            else
            {
                var substring = substringForAllNonEqual || op == "Contains";
                candidates = creators
                    .Where(p => substring
                        ? p.Key.Contains(value, StringComparison.Ordinal)
                        : p.Key.StartsWith(value, StringComparison.Ordinal))
                    .SelectMany(p => p.Value);
            }

            var all = candidates.ToList();
            var mine = jurisdictions[reference.Rule.Id];
            var sameJurisdiction = all.Where(id => jurisdictions[id].Overlaps(mine)).ToList();
            if (all.Count == 0)
            {
                dangling++;
                danglingValues.Add(Text.Clean(reference.Condition.Value));
            }
            else if (sameJurisdiction.Count == 0)
            {
                other++;
            }
            else
            {
                resolved++;
                if (sameJurisdiction.Distinct().Count() > 1)
                {
                    ambiguous++;
                }
            }
        }

        return new ReferenceResolution(resolved, ambiguous, dangling, other, references.Length, danglingValues.Count);
    }

    private static SpellingStats Spelling(IEnumerable<string?> labels)
    {
        var all = labels.Select(l => l ?? string.Empty).ToArray();
        var severalSpellings = all
            .GroupBy(Text.Key, StringComparer.Ordinal)
            .Count(g => g.Distinct(StringComparer.Ordinal).Count() > 1);
        return new SpellingStats(
            all.Distinct(StringComparer.Ordinal).Count(),
            all.Select(Text.Clean).Distinct(StringComparer.Ordinal).Count(),
            all.Select(Text.Key).Distinct(StringComparer.Ordinal).Count(),
            severalSpellings);
    }

    private static IReadOnlyList<SignalEntry> BuildSignals(
        Reference[] conditions,
        Dictionary<long, HashSet<long>> jurisdictions,
        LegacyLookups lookups)
    {
        long IdOf(string name) => lookups.Countries.Values.FirstOrDefault(c => c.Name == name)?.Id ?? -1;
        var us = IdOf("United States");
        var ep = IdOf("European Patent Office");
        var wo = IdOf("WIPO");

        string Office(HashSet<long> offices)
        {
            string Abbreviation(long id) => lookups.Countries.TryGetValue(id, out var c) ? c.Abbreviation : "?";
            if (offices.Contains(us))
            {
                return Abbreviation(us);
            }

            if (offices.Contains(ep))
            {
                return Abbreviation(ep);
            }

            if (offices.Contains(wo))
            {
                return Abbreviation(wo);
            }

            return offices.Count switch
            {
                0 => "NONE",
                1 => Abbreviation(offices.First()),
                _ => "MULTI",
            };
        }

        var entries = new List<SignalEntry>();
        var groups = conditions
            .Where(x => x.Condition.Field == DocumentCode)
            .GroupBy(x => Text.Clean(x.Condition.Value), StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal);
        foreach (var group in groups)
        {
            var ruleIds = group.Select(x => x.Rule.Id).Distinct().OrderBy(i => i).ToArray();
            var offices = ruleIds.SelectMany(id => jurisdictions[id]).ToHashSet();
            var office = Office(offices);
            var kind = group.Key.Any(char.IsWhiteSpace) && group.Key.Any(char.IsLower) ? "title-phrase" : "code";
            entries.Add(new SignalEntry(
                group.Key,
                office,
                office + "." + Text.Slug(group.Key),
                kind,
                new SortedDictionary<string, int>(
                    group.GroupBy(x => x.Condition.Operator, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal),
                    StringComparer.Ordinal),
                ruleIds));
        }

        return entries;
    }

    private static IReadOnlyList<ValueEntry> Values(IEnumerable<string?> raw) =>
        raw.Select(Text.Clean)
            .GroupBy(v => v, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new ValueEntry(g.Key, g.Count(), string.Equals(g.Key, "null", StringComparison.OrdinalIgnoreCase)))
            .ToArray();
}
