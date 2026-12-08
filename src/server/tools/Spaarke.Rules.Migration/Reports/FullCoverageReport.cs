using System.Text.Json.Nodes;
using Spaarke.Rules.Migration.Assemble;
using Spaarke.Rules.Migration.Classify;
using Spaarke.Rules.Migration.Emit;
using Spaarke.Rules.Migration.Normalise;
using Spaarke.Rules.Migration.Taxonomy;

namespace Spaarke.Rules.Migration.Reports;

/// <summary>One target of the full migration: the 005 bucket or scope count it is measured against, and whether it is met.</summary>
/// <param name="Id">Stable bucket id.</param>
/// <param name="Target">The 005 target (review Q10 number or scope count).</param>
/// <param name="Measured">What this run measured.</param>
/// <param name="Status"><c>within</c>, <c>flagged</c> (outside tolerance with a reason) or <c>unexplained</c>.</param>
/// <param name="Reason">Why a flagged bucket differs, or null.</param>
public sealed record FullTarget(string Id, int Target, int Measured, string Status, string? Reason);

/// <summary>
/// <c>coverage-full.json</c> (task 203): every legacy rule of every jurisdiction accounted for (converted into a draft, deferred under
/// U-14, listed under U-14, not converted with a reason, or inactive), the 005 targets with their status, the per-office counts, and
/// the review lists. Ids, codes, counts and reasons only; never legacy free text (ADR-015, <see cref="ReportLeakCheck"/>).
/// </summary>
public sealed class FullCoverageReport
{
    public const string File = "coverage-full.json";

    /// <summary>The U-14 status this report states: the owner has not answered the scope question.</summary>
    public const string U14Status = "unanswered";

    public const string U14Handling =
        "Contentious proceedings (Special Proceeding matter type, or only proceeding subtypes) and domain names (Domain Names matter type, or a TLD test) are excluded from every target. A rule that also has a contract IP type is converted under drafts/_deferred/ (outside the release tree, gap MG-13, proceeding subtype not tested); a rule with no contract IP type is listed only.";

    /// <summary>The status of a target this run cannot meet and has escalated to the owner (never lowered).</summary>
    public const string Escalated = "escalated";

    public const string AutomaticReason =
        "Task 005 classified these rules as automatic (verdict A, review Q10) and set no per-office conversion target; the tool leaves some of them unconverted for the reasons in automaticNotConvertedReasons (mostly IP contract gaps: no utility-model filing type outside AP/CN/DE/FR/JP/KR/OA, no filing kind for the legacy 'Priority' subtype, OR across fields G13). Escalated to the owner: not lowered, not guessed.";

    private readonly LegacyDataSet _data;
    private readonly FullMigrationOutput _output;
    private readonly IReadOnlyList<FullTarget> _targets;
    private readonly HashSet<long> _automatic;

    public FullCoverageReport(LegacyDataSet data, IReadOnlyList<NormalisedRule> rules, CoverageReport coverage, FullMigrationOutput output, IReadOnlyList<RuleAnalysis> analyses)
    {
        _data = data;
        _output = output;
        _automatic = analyses.Where(a => a.Verdict == Verdicts.A).Select(a => a.RuleId).ToHashSet();
        var targets = coverage.Buckets
            .Select(b => new FullTarget(b.Id, b.Review, b.Measured, b.Status, b.Reason))
            .ToList();

        targets.Add(Scope("scope.EP.activeRules", 402, rules, data.Lookups, "EP", patentOnly: false));
        targets.Add(Scope("scope.WO-patent.activeRules", 190, rules, data.Lookups, "WO", patentOnly: true));
        var accounted = output.Ledger.Count;
        targets.Add(new FullTarget("all.rules.accounted", data.Rules.Count, accounted, accounted == data.Rules.Count ? "within" : "unexplained", null));

        // Every active, in-scope rule 005 called automatic should be in a draft; a shortfall is escalated, never lowered.
        var automatic = AutomaticInScope().ToArray();
        var converted = automatic.Count(e => Dispositions.Converted.Contains(e.Disposition));
        targets.Add(new FullTarget("all.automatic.converted", automatic.Length, converted, converted == automatic.Length ? "within" : Escalated, converted == automatic.Length ? null : AutomaticReason));
        _targets = targets;
    }

    /// <summary>Targets this run escalated to the owner.</summary>
    public IReadOnlyList<FullTarget> EscalatedTargets => _targets.Where(t => t.Status == Escalated).ToArray();

    private IEnumerable<LedgerEntry> AutomaticInScope() =>
        _output.Ledger.Where(e => e.Disposition != Dispositions.Inactive && !e.U14 && _automatic.Contains(e.RuleId));

    public IReadOnlyList<FullTarget> Targets => _targets;

    /// <summary>Targets outside tolerance with no reason: an escalation (task 203 STOP rule).</summary>
    public IReadOnlyList<FullTarget> Unexplained => _targets.Where(t => t.Status == "unexplained").ToArray();

    public string Render()
    {
        var ledger = _output.Ledger;
        var active = ledger.Where(e => e.Disposition != Dispositions.Inactive).ToArray();
        var report = new JsonObject
        {
            ["schema"] = "spaarke.rules.migration.coverage-full/1",
            ["assurance"] = DraftJson.Assurance,
            ["statement"] = "Draft - not counsel-verified. Task 203 full migration: what every legacy rule became, per office, against the task 005 targets. Ids, codes, counts and reasons only.",
            ["u14"] = new JsonObject
            {
                ["status"] = U14Status,
                ["handling"] = U14Handling,
                ["rules"] = active.Count(e => e.U14),
                ["deferredDraftRules"] = active.Count(e => e.Disposition == Dispositions.Deferred),
                ["listedOnly"] = active.Count(e => e.Disposition == Dispositions.U14Listed),
                ["deferredRules"] = DraftJson.Array(active.Where(e => e.Disposition == Dispositions.Deferred).Select(e => e.RuleId)),
                ["listedRules"] = DraftJson.Array(active.Where(e => e.Disposition == Dispositions.U14Listed).Select(e => e.RuleId)),
            },
            ["targets"] = new JsonArray(_targets.Select(t =>
            {
                var row = new JsonObject { ["id"] = t.Id, ["target"] = t.Target, ["measured"] = t.Measured, ["status"] = t.Status };
                if (t.Reason is not null)
                {
                    row["reason"] = t.Reason;
                }

                return (JsonNode?)row;
            }).ToArray()),
            ["targetsNote"] = "Task 005 set targets for the US input, kind, verdict and effort buckets (review Q10, +/-5%) and for the EP and WO-patent scope counts; it set no per-office conversion target. The per-office counts below are measurements.",
            ["summary"] = new JsonObject
            {
                ["rules"] = ledger.Count,
                ["active"] = active.Length,
                ["converted"] = active.Count(e => Dispositions.Converted.Contains(e.Disposition)),
                ["convertedBySpike"] = active.Count(e => e.Disposition == Dispositions.Spike),
                ["deferredU14"] = active.Count(e => e.Disposition == Dispositions.Deferred),
                ["listedU14"] = active.Count(e => e.Disposition == Dispositions.U14Listed),
                ["notConverted"] = active.Count(e => e.Disposition == Dispositions.NotConverted),
                ["inactive"] = ledger.Count(e => e.Disposition == Dispositions.Inactive),
                ["byDisposition"] = Counts(ledger.GroupBy(e => e.Disposition)),
                ["byKind"] = new JsonObject(active.GroupBy(e => e.Kind, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
                    .Select(g => KeyValuePair.Create(g.Key, (JsonNode?)Counts(g.GroupBy(e => e.Disposition))))),
            },
            ["drafts"] = new JsonObject
            {
                ["deadlineFamilies"] = _output.Stats.Families,
                ["cycleSchedules"] = _output.Stats.Cycles,
                ["fieldDerivations"] = _output.Stats.Derivations,
                ["deferredFiles"] = _output.Stats.DeferredDrafts,
                ["signalEntries"] = _output.Stats.SignalEntries,
                ["signalConflictsRemoved"] = _output.Stats.SignalConflictsRemoved,
                ["actionTypes"] = _output.Stats.ActionTypes,
                ["taskTypes"] = _output.Stats.TaskTypes,
                ["removedByValidator"] = new JsonObject(_output.Stats.InvalidDrafts.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)JsonValue.Create(p.Value)))),
                ["filingTypeReference"] = "IP sprk_ipfilingtype_ref.json at commit " + FilingTypeTaxonomy.ReferenceCommit + " (" + FilingTypeTaxonomy.Codes.Count + " codes)",
            },
            ["offices"] = Offices(active),
            ["nonSt3Jurisdictions"] = NonSt3(),
            ["automaticNotConvertedReasons"] = Counts(AutomaticInScope().Where(e => !Dispositions.Converted.Contains(e.Disposition)).GroupBy(e => Reason(e.Detail))),
            ["officesBelowAutomatic"] = new JsonArray(OfficeRows(active).Where(r => r.AutomaticNotConverted > 0).OrderByDescending(r => r.AutomaticNotConverted).ThenBy(r => r.Office, StringComparer.Ordinal)
                .Select(r => (JsonNode?)new JsonArray(r.Office, r.Automatic, r.AutomaticNotConverted)).ToArray()),
            ["officesBelowAutomaticColumns"] = DraftJson.Array(["office", "automaticInScope", "automaticNotConverted"]),
            ["notConvertedReasons"] = Counts(active.Where(e => e.Disposition is Dispositions.NotConverted or Dispositions.U14Listed).GroupBy(e => Reason(e.Detail))),
            ["notConverted"] = new JsonArray(active.Where(e => e.Disposition is Dispositions.NotConverted or Dispositions.U14Listed)
                .Select(e => (JsonNode?)new JsonArray(e.RuleId, e.Kind, e.Detail)).ToArray()),
            ["notConvertedOffices"] = NotConvertedOffices(
                active.Where(e => e.Disposition is Dispositions.NotConverted or Dispositions.U14Listed).ToArray(),
                NonSt3Of),
            ["review"] = new JsonObject
            {
                ["codeConflicts"] = DraftJson.Array(_output.Stats.CodeConflicts.Order(StringComparer.Ordinal)),
                ["chainMergedIntoSeveralBlocks"] = DraftJson.Array(_output.Stats.ChainMatches.Where(p => p.Value > 1).Select(p => p.Key)),
                ["chainMatchedNoBlock"] = DraftJson.Array(_output.Stats.ChainMatches.Where(p => p.Value == 0).Select(p => p.Key)),
            },
            ["gaps"] = new JsonObject(FullGaps.Summaries.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)JsonValue.Create(p.Value)))),
        };

        return DraftJson.Serialize(report);
    }

    public const string UtilityModelGroup = "utilityModelNoFilingType";

    public const string ProvisionalGroup = "provisionalOutsideUs";

    private const string NoFilingTypePrefix = "no IP filing-type code for its legacy subtypes: ";

    private const string ProvisionalReason = "provisional flag outside the US";

    /// <summary>
    /// For two groups of unconverted rules, the ST.3 offices they cover, so the IP module can widen its filing-type codes: rules with no
    /// filing-type code for a utility-model subtype, and rules with a provisional flag outside the US. Offices are those the ledger already
    /// holds (non-ST.3 jurisdictions are dropped there, MG-10); the dropped ones are listed under <c>nonSt3</c>.
    /// </summary>
    /// <param name="notConverted">Ledger entries of the <c>notConverted</c> list.</param>
    /// <param name="nonSt3Of">The legacy jurisdiction codes of a rule that are not ST.3 offices.</param>
    public static JsonObject NotConvertedOffices(IReadOnlyList<LedgerEntry> notConverted, Func<long, IEnumerable<string>> nonSt3Of)
    {
        var utility = new List<(LedgerEntry Entry, string[] Subtypes)>();
        var provisional = new List<(LedgerEntry Entry, string[] Subtypes)>();
        foreach (var entry in notConverted)
        {
            if (entry.Detail == ProvisionalReason)
            {
                provisional.Add((entry, []));
            }
            else if (entry.Detail.StartsWith(NoFilingTypePrefix, StringComparison.Ordinal))
            {
                var rest = entry.Detail[NoFilingTypePrefix.Length..];
                var split = rest.LastIndexOf(" / ", StringComparison.Ordinal);
                if (split >= 0 && rest[(split + 3)..].Split('|').Contains("UTILITY_MODEL", StringComparer.Ordinal))
                {
                    utility.Add((entry, rest[..split].Split('|')));
                }
            }
        }

        return new JsonObject
        {
            [ProvisionalGroup] = OfficeGroup(provisional, nonSt3Of),
            [UtilityModelGroup] = OfficeGroup(utility, nonSt3Of),
        };
    }

    private static JsonObject OfficeGroup(IReadOnlyList<(LedgerEntry Entry, string[] Subtypes)> group, Func<long, IEnumerable<string>> nonSt3Of)
    {
        var offices = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var (entry, _) in group)
        {
            foreach (var office in entry.Offices.Distinct(StringComparer.Ordinal))
            {
                offices[office] = offices.GetValueOrDefault(office) + 1;
            }
        }

        var result = new JsonObject
        {
            ["rules"] = group.Count,
            ["offices"] = new JsonObject(offices.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)JsonValue.Create(p.Value)))),
        };

        var nonSt3 = group.SelectMany(g => nonSt3Of(g.Entry.RuleId)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (nonSt3.Length > 0)
        {
            result["nonSt3"] = DraftJson.Array(nonSt3);
        }

        var subtypes = group.SelectMany(g => g.Subtypes).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (subtypes.Length > 0)
        {
            result["subtypes"] = DraftJson.Array(subtypes);
        }

        return result;
    }

    /// <summary>The legacy jurisdiction codes of a rule that are not two-letter ST.3 offices (same test as <see cref="NonSt3"/>).</summary>
    private IEnumerable<string> NonSt3Of(long ruleId)
    {
        var rule = _data.Rules.FirstOrDefault(r => r.Id == ruleId);
        if (rule is null)
        {
            yield break;
        }

        foreach (var id in rule.JurisdictionIds)
        {
            if (_data.Lookups.Countries.TryGetValue(id, out var country))
            {
                var code = Text.Clean(country.Abbreviation).ToUpperInvariant();
                if (code.Length != 2 || !code.All(char.IsAsciiLetterUpper))
                {
                    yield return code;
                }
            }
        }
    }

    /// <summary>The reason of a ledger detail without the field or value after the colon, for counting.</summary>
    private static string Reason(string detail)
    {
        var colon = detail.IndexOf(": ", StringComparison.Ordinal);
        return colon < 0 || detail.StartsWith("U-14", StringComparison.Ordinal) ? detail : detail[..colon];
    }

    private sealed record OfficeRow(string Office, LedgerEntry[] Entries, LedgerEntry[] Counted, int Converted, int Automatic, int AutomaticNotConverted);

    private IEnumerable<OfficeRow> OfficeRows(IReadOnlyList<LedgerEntry> active) =>
        active.SelectMany(e => e.Offices.Select(o => (Office: o, Entry: e)))
            .GroupBy(p => p.Office, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(group =>
            {
                var entries = group.Select(p => p.Entry).ToArray();
                var counted = entries.Where(e => !e.U14).ToArray();
                var automatic = counted.Where(e => _automatic.Contains(e.RuleId)).ToArray();
                return new OfficeRow(
                    group.Key,
                    entries,
                    counted,
                    counted.Count(e => Dispositions.Converted.Contains(e.Disposition)),
                    automatic.Length,
                    automatic.Count(e => !Dispositions.Converted.Contains(e.Disposition)));
            });

    private JsonArray Offices(IReadOnlyList<LedgerEntry> active)
    {
        var rows = new JsonArray();
        foreach (var row in OfficeRows(active))
        {
            rows.Add(new JsonObject
            {
                ["office"] = row.Office,
                ["active"] = row.Entries.Length,
                ["u14"] = row.Entries.Length - row.Counted.Length,
                ["inScope"] = row.Counted.Length,
                ["converted"] = row.Converted,
                ["notConverted"] = row.Counted.Count(e => e.Disposition == Dispositions.NotConverted),
                ["convertedPercent"] = row.Counted.Length == 0 ? 0 : Math.Round(100.0 * row.Converted / row.Counted.Length, 1),
                ["automaticInScope"] = row.Automatic,
                ["automaticNotConverted"] = row.AutomaticNotConverted,
                ["byDisposition"] = Counts(row.Counted.GroupBy(e => e.Disposition)),
            });
        }

        return rows;
    }

    private JsonObject NonSt3()
    {
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var rule in _data.Rules.Where(r => r.Active))
        {
            foreach (var id in rule.JurisdictionIds)
            {
                if (_data.Lookups.Countries.TryGetValue(id, out var country))
                {
                    var code = Text.Clean(country.Abbreviation).ToUpperInvariant();
                    if (code.Length != 2 || !code.All(char.IsAsciiLetterUpper))
                    {
                        counts[code] = counts.GetValueOrDefault(code) + 1;
                    }
                }
            }
        }

        return new JsonObject(counts.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)JsonValue.Create(p.Value))));
    }

    private static FullTarget Scope(string id, int target, IReadOnlyList<NormalisedRule> rules, LegacyLookups lookups, string office, bool patentOnly)
    {
        var measured = rules.Count(r => r.Rule.Active
            && OfficeTaxonomy.OfficesOf(r, lookups).Offices.Contains(office, StringComparer.Ordinal)
            && (!patentOnly || LegacyRead.IpTypes(r, lookups).Contains("PATENT", StringComparer.Ordinal)));
        var delta = target == 0 ? 0 : Math.Abs(100.0 * (measured - target) / target);
        return new FullTarget(id, target, measured, delta <= CoverageReport.TolerancePercent ? "within" : "unexplained", null);
    }

    private static JsonObject Counts<T>(IEnumerable<IGrouping<string, T>> groups) =>
        new(groups.OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => KeyValuePair.Create(g.Key, (JsonNode?)JsonValue.Create(g.Count()))));
}
