using Spaarke.Rules.Migration.Normalise;
using Spaarke.Rules.Migration.Reports;

namespace Spaarke.Rules.Migration.Classify;

/// <summary>One line of <c>classification.json</c> per legacy rule: ids and codes only, no names or text.</summary>
public sealed record RuleRow(
    long Id,
    string Kind,
    string Artifact,
    string Stage,
    string[]? Ip,
    string Scope,
    long[]? J,
    string? Trig,
    string Verdict,
    string[]? Gaps,
    string[]? Transforms,
    string[]? Flags);

/// <summary>
/// Step 2 of the spike: the classification of every legacy rule by jurisdiction, IP type, stage and
/// rule kind, with the gap flags and verdicts, plus the aggregates the self-check compares with the
/// review. Holds aggregates, codes and rule ids only: no rule name, note, reference or comment text.
/// </summary>
public sealed class ClassificationReport
{
    /// <summary>A rule listed for this many jurisdictions or more is a shared default, not a country rule.</summary>
    public const int SharedJurisdictionThreshold = 100;

    private readonly LegacyDataSet _data;
    private readonly CalcCodeResult _calc;

    public ClassificationReport(
        LegacyDataSet data,
        IReadOnlyList<NormalisedRule> rules,
        IReadOnlyList<RuleAnalysis> analyses,
        CalcCodeResult calc)
    {
        _data = data;
        _calc = calc;

        var lookups = data.Lookups;
        var byId = analyses.ToDictionary(a => a.RuleId);

        var rows = new List<RuleRow>(rules.Count);
        var kinds = new Counter();
        var artifacts = new Counter();
        var stages = new Counter();
        var ipTypes = new Counter();
        var ruleTypes = new Counter();
        var triggers = new Counter();
        var criteria = new Counter();
        var shapes = new Counter();
        var verdicts = new Counter();
        var transforms = new Counter();
        var flags = new Counter();
        var gapIds = new SortedDictionary<string, List<long>>(StringComparer.Ordinal);
        var jurisdictionRules = new SortedDictionary<long, int>();

        foreach (var rule in rules.OrderBy(r => r.Id))
        {
            var analysis = byId[rule.Id];
            var stage = rule.Rule.StageId is { } s && lookups.Stages.TryGetValue(s, out var stageName) ? Text.Slug(stageName) : "NONE";
            var ip = rule.Rule.MatterTypeIds
                .Select(id => lookups.MatterTypes.TryGetValue(id, out var name) ? Text.Slug(name) : "UNKNOWN")
                .Distinct(StringComparer.Ordinal)
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToArray();
            var jurisdictions = rule.Rule.JurisdictionIds.Distinct().OrderBy(x => x).ToArray();
            var scope = jurisdictions.Length switch
            {
                0 => "none",
                1 => "single",
                < SharedJurisdictionThreshold => "multi",
                _ => "shared",
            };
            var trigger = string.Join(",", rule.Triggers);

            kinds.Add(analysis.Kind.Code);
            artifacts.Add(analysis.Artifact);
            stages.Add(stage);
            foreach (var type in ip)
            {
                ipTypes.Add(type);
            }

            ruleTypes.Add(rule.Rule.RuleTypeId is { } ruleType ? RuleTypeName(ruleType) : "NONE");
            triggers.Add(trigger.Length == 0 ? "none" : trigger);
            criteria.Add(rule.Rule.TriggerCriteriaId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none");
            shapes.Add(scope);
            verdicts.Add(analysis.Verdict);
            foreach (var t in analysis.Transforms)
            {
                transforms.Add(t);
            }

            foreach (var f in analysis.Flags)
            {
                flags.Add(f);
            }

            foreach (var g in analysis.Gaps)
            {
                var key = g.Split(' ')[0];
                if (!gapIds.TryGetValue(key, out var list))
                {
                    gapIds[key] = list = [];
                }

                list.Add(rule.Id);
            }

            foreach (var j in jurisdictions)
            {
                jurisdictionRules[j] = jurisdictionRules.GetValueOrDefault(j) + 1;
            }

            rows.Add(new RuleRow(
                rule.Id,
                analysis.Kind.Code,
                analysis.Artifact,
                stage,
                OrNull(ip),
                scope,
                scope == "shared" ? null : OrNull(jurisdictions),
                trigger.Length == 0 ? null : trigger,
                analysis.Verdict,
                OrNull(analysis.Gaps.Select(g => g.Split(' ')[0]).ToArray()),
                OrNull(analysis.Transforms.ToArray()),
                OrNull(analysis.Flags.ToArray())));
        }

        Rows = rows;
        KindCounts = kinds.ToDictionary();
        ArtifactCounts = artifacts.ToDictionary();
        StageCounts = stages.ToDictionary();
        IpTypeCounts = ipTypes.ToDictionary();
        RuleTypeCounts = ruleTypes.ToDictionary();
        TriggerCounts = triggers.ToDictionary();
        TriggerCriteriaCounts = criteria.ToDictionary();
        JurisdictionShapeCounts = shapes.ToDictionary();
        VerdictCounts = verdicts.ToDictionary();
        TransformCounts = transforms.ToDictionary();
        FlagCounts = flags.ToDictionary();
        GapRuleIds = gapIds.ToDictionary(p => p.Key, p => (IReadOnlyList<long>)p.Value, StringComparer.Ordinal);
        JurisdictionRuleCounts = jurisdictionRules;
        DistinctJurisdictions = jurisdictionRules.Count;
    }

    public IReadOnlyList<RuleRow> Rows { get; }

    public IReadOnlyDictionary<string, int> KindCounts { get; }

    public IReadOnlyDictionary<string, int> ArtifactCounts { get; }

    public IReadOnlyDictionary<string, int> StageCounts { get; }

    /// <summary>Rules per IP type; a rule listed for several types counts once in each.</summary>
    public IReadOnlyDictionary<string, int> IpTypeCounts { get; }

    public IReadOnlyDictionary<string, int> RuleTypeCounts { get; }

    public IReadOnlyDictionary<string, int> TriggerCounts { get; }

    public IReadOnlyDictionary<string, int> TriggerCriteriaCounts { get; }

    public IReadOnlyDictionary<string, int> JurisdictionShapeCounts { get; }

    public IReadOnlyDictionary<string, int> VerdictCounts { get; }

    public IReadOnlyDictionary<string, int> TransformCounts { get; }

    public IReadOnlyDictionary<string, int> FlagCounts { get; }

    /// <summary>Gap id (G0 to G9) to the ids of the rules that show it.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<long>> GapRuleIds { get; }

    /// <summary>Country or office id to the number of rules that list it.</summary>
    public IReadOnlyDictionary<long, int> JurisdictionRuleCounts { get; }

    public int DistinctJurisdictions { get; }

    public CalcCodeResult CalcCode => _calc;

    public int RuleCount => Rows.Count;

    public string Render()
    {
        var json = new ReportJson("spaarke.rules.migration.classification/1");
        var w = json.Writer;

        w.WriteStartObject("summary");
        w.WriteNumber("rules", Rows.Count);
        w.WriteNumber("distinctJurisdictions", DistinctJurisdictions);
        w.WriteString("note", "One line per rule under 'rules'. Ids and codes only; no rule name, note, reference or comment text.");
        w.WriteEndObject();

        json.Rows("kinds", RuleKinds.All
            .OrderBy(k => k.Code, StringComparer.Ordinal)
            .Select(k => new KindRow(k.Code, k.DesignEquivalent, KindCounts.GetValueOrDefault(k.Code))));
        json.Counts("artifacts", ArtifactCounts);
        json.Counts("stages", StageCounts);
        json.Counts("ipTypes", IpTypeCounts);
        json.Counts("ruleTypes", RuleTypeCounts);
        json.Counts("triggers", TriggerCounts);
        json.Counts("triggerCriteria", TriggerCriteriaCounts);
        json.Counts("jurisdictionShape", JurisdictionShapeCounts);

        json.Rows("jurisdictions", JurisdictionRuleCounts
            .OrderByDescending(p => p.Value)
            .ThenBy(p => p.Key)
            .Select(p => _data.Lookups.Countries.TryGetValue(p.Key, out var country)
                ? new JurisdictionRow(p.Key, country.Abbreviation, country.Name, p.Value)
                : new JurisdictionRow(p.Key, "?", "?", p.Value)));

        json.Counts("verdicts", VerdictCounts);

        w.WriteStartObject("gaps");
        foreach (var (gap, ids) in GapRuleIds)
        {
            w.WriteStartObject(gap);
            w.WriteNumber("rules", ids.Count);
            json.Ids("ruleIds", ids);
            w.WriteEndObject();
        }

        w.WriteEndObject();

        json.Counts("transforms", TransformCounts);
        json.Counts("flags", FlagCounts);

        w.WriteStartObject("calcCodeCrossCheck");
        w.WriteString("rule", "Offsets come from tblOutcomes. CalcCode is a hand-typed mirror, parsed only to report disagreements.");
        json.Counts("syntax", _calc.SyntaxCounts);
        w.WriteNumber("rulesCompared", _calc.Compared);
        w.WriteStartObject("numberConflicts");
        w.WriteNumber("rules", _calc.NumericConflicts.Count);
        json.Ids("ruleIds", _calc.NumericConflicts);
        w.WriteEndObject();
        w.WriteStartObject("unitConflicts");
        w.WriteNumber("rules", _calc.UnitConflicts.Count);
        json.Ids("ruleIds", _calc.UnitConflicts);
        w.WriteEndObject();
        w.WriteEndObject();

        json.Rows("rules", Rows);

        return json.Finish();
    }

    // tblRuleTypeMaster: 1 = Action, 2 = Task.
    private static string RuleTypeName(long id) =>
        id switch
        {
            1 => "ACTION",
            2 => "TASK",
            _ => "UNKNOWN",
        };

    private static T[]? OrNull<T>(IReadOnlyCollection<T> values) => values.Count == 0 ? null : values.ToArray();

    private sealed record KindRow(string Code, string DesignEquivalent, int Rules);

    private sealed record JurisdictionRow(long Id, string Code, string Name, int Rules);

    private sealed class Counter
    {
        private readonly SortedDictionary<string, int> _counts = new(StringComparer.Ordinal);

        public void Add(string key) => _counts[key] = _counts.GetValueOrDefault(key) + 1;

        public IReadOnlyDictionary<string, int> ToDictionary() => new SortedDictionary<string, int>(_counts, StringComparer.Ordinal);
    }
}
