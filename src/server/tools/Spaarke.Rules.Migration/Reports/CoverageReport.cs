using System.Globalization;
using Spaarke.Rules.Migration.Assemble;
using Spaarke.Rules.Migration.Classify;
using Spaarke.Rules.Migration.Normalise;

namespace Spaarke.Rules.Migration.Reports;

/// <summary>One coverage number set beside the review's (review section Q10, task 004 hand-off).</summary>
/// <param name="Id">Stable bucket id, e.g. <c>us.kind.ACT-TASK</c>.</param>
/// <param name="Review">The review's number.</param>
/// <param name="Measured">What the tool measured.</param>
/// <param name="Reason">Why the bucket differs by more than the tolerance; null when no reason is recorded.</param>
public sealed record CoverageBucket(string Id, int Review, int Measured, string? Reason)
{
    /// <summary>(measured − review) / review, in percent, one decimal; 0 when both are 0.</summary>
    public double DeltaPercent => Review == 0
        ? (Measured == 0 ? 0 : 100)
        : Math.Round((Measured - Review) * 100.0 / Review, 1, MidpointRounding.AwayFromZero);

    public bool Within => Math.Abs(DeltaPercent) <= CoverageReport.TolerancePercent;

    /// <summary><c>within</c>, <c>flagged</c> (outside, with a reason) or <c>unexplained</c> (outside, no reason: the escalation trigger).</summary>
    public string Status => Within ? "within" : Reason is null ? "unexplained" : "flagged";
}

/// <summary>
/// Spike plan step 9 (task 005): coverage by office, IP type and rule kind, and the US numbers of review section Q10 set beside the
/// review's, each bucket within ±5 % or flagged with a reason. Also reconciles the task 004 EP and WIPO-patent counts with the
/// review's. Ids, codes and counts only: no rule name, note, reference or comment.
/// </summary>
public sealed class CoverageReport
{
    public const string File = "coverage.json";
    public const double TolerancePercent = 5.0;

    /// <summary>Last edited before this date counts as stale (review Q10.3 item 4).</summary>
    public static readonly DateOnly StaleBefore = new(2021, 1, 1);

    /// <summary>Edited on or after this date counts as recent (review Q10.3 item 4).</summary>
    public static readonly DateOnly RecentFrom = new(2024, 1, 1);

    /// <summary>
    /// The reasons for buckets known to fall outside the tolerance, by bucket id. A reason is written only when the bucket is outside;
    /// a bucket outside with no reason here is <c>unexplained</c> and fails the run.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Reasons { get; } = new SortedDictionary<string, string>(StringComparer.Ordinal)
    {
        ["us.input.trademarkMadridSubTypes"] =
            "Definition, not data: the review's \"132 list Madrid sub-types too\" has no stated rule. Every reading tried gives 140-150: any Madrid sub-type 150, " +
            "a Madrid and a non-Madrid sub-type 140, active 147, trademark-only 148, one Madrid sub-type id 146. The bucket only describes the trademark input; " +
            "no conversion or effort number depends on it (the trademark verdict buckets are within tolerance).",
        ["wipo.input.utilityModel"] =
            "Three rules over (58 against 55); two of the three are inactive (56 active, +1.8%). The review's WIPO total (374) matches exactly, so the " +
            "difference is in how a rule tagged with several matter types was attributed, not in the rules read.",
    };

    private readonly List<CoverageBucket> _buckets = [];
    private readonly LegacyDataSet _data;
    private readonly IReadOnlyList<NormalisedRule> _rules;
    private readonly IReadOnlyDictionary<long, RuleAnalysis> _analyses;
    private readonly AssemblyOutput? _assembly;
    private readonly int? _signalMapEntries;
    private readonly IReadOnlyDictionary<string, string> _reasons;

    /// <param name="data">The current legacy data.</param>
    /// <param name="rules">The normalised rules.</param>
    /// <param name="analyses">The classification of every rule.</param>
    /// <param name="signalMapEntries">The number of entries in the assembled US signal map (task 004), or null when not assembled.</param>
    /// <param name="assembly">The assembly output, or null.</param>
    /// <param name="reasons">The reasons to use; null means <see cref="Reasons"/>. Tests pass their own.</param>
    public CoverageReport(
        LegacyDataSet data,
        IReadOnlyList<NormalisedRule> rules,
        IReadOnlyList<RuleAnalysis> analyses,
        int? signalMapEntries = null,
        AssemblyOutput? assembly = null,
        IReadOnlyDictionary<string, string>? reasons = null)
    {
        _data = data;
        _rules = rules.OrderBy(r => r.Id).ToArray();
        _analyses = analyses.ToDictionary(a => a.RuleId);
        _assembly = assembly;
        _signalMapEntries = signalMapEntries;
        _reasons = reasons ?? Reasons;
        MeasureUs();
    }

    /// <summary>Every US bucket, in a fixed order.</summary>
    public IReadOnlyList<CoverageBucket> Buckets => _buckets;

    /// <summary>Buckets outside the tolerance with no recorded reason (task 005 escalation trigger).</summary>
    public IReadOnlyList<CoverageBucket> Unexplained => _buckets.Where(b => b.Status == "unexplained").ToArray();

    private LegacyLookups Lookups => _data.Lookups;

    private RuleAnalysis Analysis(NormalisedRule rule) => _analyses[rule.Id];

    private void Add(string id, int review, int measured) =>
        _buckets.Add(new CoverageBucket(id, review, measured, _reasons.TryGetValue(id, out var reason) ? reason : null));

    private HashSet<long> OfficeIds(string abbreviation) =>
        Lookups.Countries.Values.Where(c => c.Abbreviation == abbreviation).Select(c => c.Id).ToHashSet();

    private IReadOnlySet<string> MatterTypes(NormalisedRule rule) =>
        rule.Rule.MatterTypeIds
            .Select(id => Lookups.MatterTypes.TryGetValue(id, out var name) ? Text.Key(name) : "?")
            .ToHashSet(StringComparer.Ordinal);

    private static int JurisdictionCount(NormalisedRule rule) => rule.Rule.JurisdictionIds.Distinct().Count();

    /// <summary>The legacy edit date, or null when the column is empty or unreadable.</summary>
    public static DateOnly? EditDate(string? modifiedOn)
    {
        if (string.IsNullOrWhiteSpace(modifiedOn))
        {
            return null;
        }

        var text = modifiedOn.Trim();
        if (text.Length >= 10 && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var iso))
        {
            return iso;
        }

        return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ? DateOnly.FromDateTime(parsed) : null;
    }

    /// <summary>No reference text and no reference link: the rule cites nothing (review Q10.3 item 1).</summary>
    private static bool HasNoSource(NormalisedRule rule) =>
        string.IsNullOrWhiteSpace(rule.Rule.Reference) && string.IsNullOrWhiteSpace(rule.Rule.ReferenceLink);

    private static bool Deprecated(NormalisedRule rule) =>
        !rule.Rule.Active || rule.Rule.Activity.Contains("deprecated", StringComparison.OrdinalIgnoreCase);

    /// <summary>The US rules of review Q10.1: every rule listing the United States, minus the domain-name-only ones.</summary>
    public IReadOnlyList<NormalisedRule> UsCandidates()
    {
        var us = OfficeIds("US");
        return _rules
            .Where(r => r.Rule.JurisdictionIds.Any(us.Contains))
            .Where(r => !IsDomainNameOnly(r))
            .ToArray();
    }

    private bool IsDomainNameOnly(NormalisedRule rule)
    {
        var types = MatterTypes(rule);
        return types.Count > 0 && types.All(t => t == "domain names");
    }

    private void MeasureUs()
    {
        var us = OfficeIds("US");
        var listing = _rules.Where(r => r.Rule.JurisdictionIds.Any(us.Contains)).ToArray();
        var candidates = UsCandidates();

        // Q10.1 legacy input.
        Add("us.input.listUs", 794, listing.Length);
        Add("us.input.usOnly", 710, listing.Count(r => JurisdictionCount(r) == 1));
        Add("us.input.shared2to99", 50, listing.Count(r => JurisdictionCount(r) is > 1 and < ClassificationReport.SharedJurisdictionThreshold));
        Add("us.input.shared100plus", 34, listing.Count(r => JurisdictionCount(r) >= ClassificationReport.SharedJurisdictionThreshold));
        Add("us.input.domainNameOnly", 23, listing.Count(IsDomainNameOnly));
        Add("us.input.candidates", 771, candidates.Count);
        Add("us.input.inactiveOrDeprecated", 9, candidates.Count(Deprecated));
        Add("us.input.patent", 577, candidates.Count(r => MatterTypes(r).Contains("patent")));
        Add("us.input.patentAndDesign", 459, candidates.Count(r => MatterTypes(r).Contains("patent") && MatterTypes(r).Contains("design")));
        Add("us.input.patentOnly", 114, candidates.Count(r => MatterTypes(r).SetEquals(["patent"])));
        Add("us.input.trademark", 174, candidates.Count(r => MatterTypes(r).Contains("trademark")));
        Add("us.input.trademarkMadridSubTypes", 132, candidates.Count(r => MatterTypes(r).Contains("trademark") && ListsMadridSubType(r)));
        Add("us.input.designOnly", 24, candidates.Count(r => MatterTypes(r).SetEquals(["design"])));

        var wo = OfficeIds("WO");
        var wipo = _rules.Where(r => r.Rule.JurisdictionIds.Any(wo.Contains)).ToArray();
        Add("wipo.input.rules", 374, wipo.Length);
        Add("wipo.input.patent", 187, wipo.Count(r => MatterTypes(r).Contains("patent")));
        Add("wipo.input.design", 69, wipo.Count(r => MatterTypes(r).Contains("design")));
        Add("wipo.input.trademark", 58, wipo.Count(r => MatterTypes(r).Contains("trademark")));
        Add("wipo.input.utilityModel", 55, wipo.Count(r => MatterTypes(r).Contains("utility model")));

        // Q10.2 by rule kind.
        var kinds = candidates.GroupBy(r => Analysis(r).Kind.Code, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        foreach (var (kind, review) in ReviewUsKinds)
        {
            Add("us.kind." + kind, review, kinds.GetValueOrDefault(kind));
        }

        Add("us.kind.DOC-TASK.noDueDate", 89, candidates.Count(r => Analysis(r).Kind == RuleKinds.DocTask && r.Due is null));

        // Q10.2 after assembly.
        var tiers = candidates.Where(r => Analysis(r).Kind == RuleKinds.TMiss || Analysis(r).Kind == RuleKinds.TExt).ToArray();
        Add("us.assembly.tierRules", 111, tiers.Length);
        Add("us.assembly.tierFamilies", 32, TierFamilies(candidates, tiers));
        if (_signalMapEntries is { } entries)
        {
            Add("us.assembly.signalMapEntries", 400, entries);
        }

        // Q10.3 conversion effort.
        var verdicts = candidates.GroupBy(r => Analysis(r).Verdict, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        Add("us.effort.automatic", 457, verdicts.GetValueOrDefault(Verdicts.A));
        Add("us.effort.lightCorrection", 304, verdicts.GetValueOrDefault(Verdicts.B));
        Add("us.effort.rewrite", 10, verdicts.GetValueOrDefault(Verdicts.C));
        foreach (var (label, type, review) in ReviewUsEffortByType)
        {
            var scoped = candidates.Where(r => type == "design-only" ? MatterTypes(r).SetEquals(["design"]) : MatterTypes(r).Contains(type)).ToArray();
            Add($"us.effort.{label}.automatic", review[0], scoped.Count(r => Analysis(r).Verdict == Verdicts.A));
            Add($"us.effort.{label}.lightCorrection", review[1], scoped.Count(r => Analysis(r).Verdict == Verdicts.B));
            Add($"us.effort.{label}.rewrite", review[2], scoped.Count(r => Analysis(r).Verdict == Verdicts.C));
        }

        // The review's reasons are "main reasons" and overlap; each counts the US rules that carry the transform, whatever the verdict
        // (a rule that also needs a schema change still needs the transform). Measured this way the milestone count is 26 = review.
        int Needing(params string[] transforms) => candidates.Count(r => Analysis(r).Transforms.Any(transforms.Contains));
        Add("us.effort.reason.mergeTiers", 111, Needing(Transforms.MergeTiers));
        Add("us.effort.reason.documentToAction", 93, Needing(Transforms.DocumentToActionType));
        Add("us.effort.reason.closureGroups", 55, Needing(Transforms.ClosureGroup));
        Add("us.effort.reason.milestoneTrigger", 26, Needing(Transforms.MilestoneAction));
        Add("us.effort.reason.textMatchToCodes", 17, Needing(Transforms.TextMatchToCodes));
        Add("us.effort.reason.nullTolerantTest", 6, Needing(Transforms.NullTolerantNotIn));
        Add("us.effort.reason.cyclePairing", 7, Needing(Transforms.PairWithRecurrence, Transforms.MergeIntoCycle));

        var rewrite = candidates.Where(r => Analysis(r).Verdict == Verdicts.C).ToArray();
        Add("us.effort.reason.computedDateToRight", 9, rewrite.Count(r => Analysis(r).Gaps.Contains(Gaps.G9)));
        Add("us.effort.reason.dateReachedTrigger", 1, rewrite.Count(r => Analysis(r).Gaps.Contains(Gaps.G5)));

        // Q10.3 the work the percentages hide.
        Add("us.source.noReferenceText", 342, candidates.Count(r => string.IsNullOrWhiteSpace(r.Rule.Reference)));
        var dated = candidates.Where(r => r.Due is not null).ToArray();
        Add("us.source.withDueDate", 274, dated.Length);
        Add("us.source.withDueDateNoReference", 115, dated.Count(r => string.IsNullOrWhiteSpace(r.Rule.Reference)));
        Add("us.source.withLink", 32, listing.Count(r => !string.IsNullOrWhiteSpace(r.Rule.ReferenceLink)));
        Add("us.staleness.editedBefore2021", 467, candidates.Count(r => EditDate(r.Rule.ModifiedOn) is { } d && d < StaleBefore));
        Add("us.staleness.editedSince2024", 252, candidates.Count(r => EditDate(r.Rule.ModifiedOn) is { } d && d >= RecentFrom));
        Add("us.class.notStatutory", 130, candidates.Count(r => r.Rule.IsStatutory == false));
    }

    private bool ListsMadridSubType(NormalisedRule rule) =>
        rule.Rule.SubTypeIds.Any(id => Lookups.SubTypes.TryGetValue(id, out var name) && name.Contains("madrid", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The number of families the tier rules fold into: each tier follows the Task subject it tests to the rule that creates that
    /// label, through other tiers, to a rule that is not a tier; the family is that rule (the lowest id when several create the
    /// label). A tier whose subject resolves to nothing is a family of its own.
    /// </summary>
    private static int TierFamilies(IReadOnlyList<NormalisedRule> candidates, IReadOnlyList<NormalisedRule> tiers)
    {
        var tierIds = tiers.Select(t => t.Id).ToHashSet();
        var creators = new Dictionary<string, List<NormalisedRule>>(StringComparer.Ordinal);
        foreach (var rule in candidates)
        {
            foreach (var label in rule.CreatedLabels.Select(Text.Key))
            {
                if (!creators.TryGetValue(label, out var list))
                {
                    creators[label] = list = [];
                }

                list.Add(rule);
            }
        }

        long Root(NormalisedRule tier)
        {
            var current = tier;
            var seen = new HashSet<long>();
            while (seen.Add(current.Id))
            {
                var parent = LegacyRead.Tested(current, "Task/Action.Subject", LegacyRead.EqualTo)
                    .SelectMany(key => creators.GetValueOrDefault(key) ?? [])
                    .Where(r => r.Id != current.Id)
                    .OrderBy(r => tierIds.Contains(r.Id))
                    .ThenBy(r => r.Id)
                    .FirstOrDefault();
                if (parent is null)
                {
                    return current.Id;
                }

                if (!tierIds.Contains(parent.Id))
                {
                    return parent.Id;
                }

                current = parent;
            }

            return current.Id;
        }

        return tiers.Select(Root).Distinct().Count();
    }

    /// <summary>Review Q10.2: US candidates by rule kind.</summary>
    private static readonly (string Kind, int Review)[] ReviewUsKinds =
    [
        ("DOC-ACTION", 305), ("MANUAL-ACTION", 17), ("DOC-TASK", 93), ("ACT-TASK", 129), ("IP-TASK", 37), ("IP-CYCLE1", 5),
        ("T-MISS", 103), ("T-EXT", 8), ("CLOSE", 54), ("IP-DERIVE", 10), ("IP-ACTION", 3), ("ACT-ACTION", 2), ("T-DONE-TASK", 3),
        ("T-RECUR", 2),
    ];

    /// <summary>Review Q10.3 "By IP type": automatic / light / rewrite.</summary>
    private static readonly (string Label, string Type, int[] Review)[] ReviewUsEffortByType =
    [
        ("patent", "patent", [301, 270, 6]),
        ("trademark", "trademark", [144, 28, 2]),
        ("designOnly", "design-only", [12, 8, 4]),
    ];

    public string Render()
    {
        var json = new ReportJson("spaarke.rules.migration.coverage/1");
        var w = json.Writer;
        w.WriteNumber("tolerancePercent", TolerancePercent);
        w.WriteStartObject("summary");
        w.WriteNumber("buckets", _buckets.Count);
        w.WriteNumber("within", _buckets.Count(b => b.Status == "within"));
        w.WriteNumber("flagged", _buckets.Count(b => b.Status == "flagged"));
        w.WriteNumber("unexplained", _buckets.Count(b => b.Status == "unexplained"));
        w.WriteEndObject();

        json.Rows("usAgainstReviewQ10", _buckets.Select(b => new BucketRow(b.Id, b.Review, b.Measured, b.DeltaPercent, b.Status, b.Within ? null : b.Reason)));

        WriteReconciliation(json);
        WriteDimension(json, "byIpType", _rules.SelectMany(r => IpTypeNames(r).Select(t => (Key: t, Rule: r))));
        WriteDimension(json, "byKind", _rules.Select(r => (Key: Analysis(r).Kind.Code, Rule: r)));
        WriteOffices(json);

        if (_assembly is not null)
        {
            w.WriteStartObject("spikeDrafts");
            w.WriteNumber("ruleDrafts", _assembly.Drafts.Keys.Count(k => !k.StartsWith("signal-map/", StringComparison.Ordinal)));
            w.WriteNumber("signalMaps", _assembly.Drafts.Keys.Count(k => k.StartsWith("signal-map/", StringComparison.Ordinal)));
            if (_signalMapEntries is { } entries)
            {
                w.WriteNumber("usSignalMapEntries", entries);
            }

            w.WriteEndObject();
        }

        return json.Finish();
    }

    private IEnumerable<string> IpTypeNames(NormalisedRule rule)
    {
        var names = rule.Rule.MatterTypeIds
            .Select(id => Lookups.MatterTypes.TryGetValue(id, out var name) ? Text.Slug(name) : "UNKNOWN")
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return names.Length == 0 ? ["NONE"] : names;
    }

    /// <summary>EP and WIPO-patent: the task 004 count (active, jurisdiction includes the office) against the review's, with each definition.</summary>
    private void WriteReconciliation(ReportJson json)
    {
        var w = json.Writer;
        w.WriteStartObject("reconciliation");
        foreach (var (key, office, patentOnly, review, task004, explanation) in new[]
                 {
                     ("EP", "EP", false, 367, 402,
                         "Two scopes, both right for their purpose. The review counts every rule listing the EPO with fewer than 100 jurisdictions, inactive rules included (allUnder100Jurisdictions = 367). Task 004 counts the active rules listing the EPO, the shared (100 or more jurisdictions) defaults included (active = 402). Use 402 for what an EP pack migrates."),
                     ("WO-patent", "WO", true, 187, 190,
                         "Two scopes. The review counts WIPO rules whose only matter type is Patent (patentMatterTypeOnly = 187). Task 004 counts active WIPO rules tagged Patent, including rules also tagged Design or Utility Model (active = 190). Use 190 for what a PCT pack migrates."),
                 })
        {
            var ids = OfficeIds(office);
            var scoped = _rules
                .Where(r => r.Rule.JurisdictionIds.Any(ids.Contains))
                .Where(r => !patentOnly || MatterTypes(r).Contains("patent"))
                .ToArray();
            var definitions = new SortedDictionary<string, int>(StringComparer.Ordinal)
            {
                ["all"] = scoped.Length,
                ["active"] = scoped.Count(r => r.Rule.Active),
                ["activeNotDeprecated"] = scoped.Count(r => !Deprecated(r)),
                ["activeUnder100Jurisdictions"] = scoped.Count(r => r.Rule.Active && JurisdictionCount(r) < ClassificationReport.SharedJurisdictionThreshold),
                ["allUnder100Jurisdictions"] = scoped.Count(r => JurisdictionCount(r) < ClassificationReport.SharedJurisdictionThreshold),
                ["officeOnly"] = scoped.Count(r => JurisdictionCount(r) == 1),
                ["activeOfficeOnly"] = scoped.Count(r => r.Rule.Active && JurisdictionCount(r) == 1),
            };
            if (patentOnly)
            {
                definitions["patentNotUtilityModel"] = scoped.Count(r => !MatterTypes(r).Contains("utility model"));
                definitions["patentMatterTypeOnly"] = scoped.Count(r => MatterTypes(r).SetEquals(["patent"]));
                definitions["patentNotDesign"] = scoped.Count(r => !MatterTypes(r).Contains("design"));
                definitions["patentNotDesignNotUtilityModel"] = scoped.Count(r => !MatterTypes(r).Contains("design") && !MatterTypes(r).Contains("utility model"));
            }

            w.WriteStartObject(key);
            w.WriteNumber("review", review);
            w.WriteNumber("task004", task004);
            w.WriteString("explanation", explanation);
            json.Counts("definitions", definitions);
            var match = definitions.Where(d => d.Value == review).Select(d => d.Key).ToArray();
            json.Strings("definitionsEqualToReview", match);
            var task004Match = definitions.Where(d => d.Value == task004).Select(d => d.Key).ToArray();
            json.Strings("definitionsEqualToTask004", task004Match);
            w.WriteEndObject();
        }

        w.WriteEndObject();
    }

    private void WriteDimension(ReportJson json, string name, IEnumerable<(string Key, NormalisedRule Rule)> pairs)
    {
        var rows = pairs
            .GroupBy(p => p.Key, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => Row(g.Key, g.Select(p => p.Rule).ToArray()));
        json.Rows(name, rows);
    }

    /// <summary>Per office (country master abbreviation; a repeated abbreviation gets <c>:id</c>): rules read, artifacts, verdicts, review, sources, staleness.</summary>
    private void WriteOffices(ReportJson json)
    {
        var repeated = Lookups.Countries.Values.GroupBy(c => c.Abbreviation, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        string Label(long id) => Lookups.Countries.TryGetValue(id, out var c)
            ? (repeated.Contains(c.Abbreviation) ? c.Abbreviation + ":" + id.ToString(CultureInfo.InvariantCulture) : c.Abbreviation)
            : "?" + id.ToString(CultureInfo.InvariantCulture);

        var pairs = _rules.SelectMany(r => r.Rule.JurisdictionIds.Distinct().Select(id => (Key: Label(id), Rule: r)));
        WriteDimension(json, "offices", pairs);
    }

    private CoverageRow Row(string key, IReadOnlyList<NormalisedRule> rules)
    {
        int Artifact(string kind) => rules.Count(r => Analysis(r).Artifact == kind);
        int Verdict(string verdict) => rules.Count(r => Analysis(r).Verdict == verdict);
        return new CoverageRow(
            key,
            rules.Count,
            rules.Count(r => r.Rule.Active),
            Artifact(ArtifactKinds.Rule),
            Artifact(ArtifactKinds.SignalMapEntry),
            Artifact(ArtifactKinds.ActionTypeEntry),
            Artifact(ArtifactKinds.None),
            Verdict(Verdicts.A),
            Verdict(Verdicts.B),
            Verdict(Verdicts.C),
            rules.Count(HasNoSource),
            rules.Count(r => EditDate(r.Rule.ModifiedOn) is { } d && d < StaleBefore));
    }

    private sealed record BucketRow(string Id, int Review, int Measured, double DeltaPercent, string Status, string? Reason);

    /// <summary>
    /// One coverage line. <c>Rule</c>, <c>Signal</c>, <c>ActionType</c>, <c>None</c>: artifacts by kind (review R2). <c>A</c>, <c>B</c>,
    /// <c>C</c>: verdicts (B and C need review). <c>NoSource</c>: no reference text and no link. <c>Before2021</c>: last edited before 2021.
    /// </summary>
    private sealed record CoverageRow(
        string Key,
        int Rules,
        int Active,
        int Rule,
        int Signal,
        int ActionType,
        int None,
        int A,
        int B,
        int C,
        int NoSource,
        int Before2021);
}
