using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentAssertions;
using Spaarke.Rules.Migration.Taxonomy;
using Xunit;
using Xunit.Abstractions;

namespace Spaarke.Rules.Migration.Tests.Content;

/// <summary>
/// Task 203b: every committed rule can start on the rights it matches, and the two drafts of one legacy rule (direct filings, and
/// <c>-PCT</c> for the national or regional phase) never match the same right. The controls prove that the checks fire.
/// </summary>
public sealed partial class CanStartTests(ITestOutputHelper output)
{
    private const string EntryRecorded = "ASSET.NATIONAL_PHASE_ENTRY.RECORDED";
    private const string FilingRecorded = "ASSET.FILING.RECORDED";

    /// <summary>
    /// The drafts that cannot start on any right, each with its reason. A draft that is not here fails the test, and so does one that is
    /// here and can start by now. They plan nothing. All but the first are older than task 203b; the task's note lists them for a follow-up.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> Known = new[]
    {
        (Reason: "It asks for a Eurasian parent, but a right in the regional phase has a PCT application as its parent.",
            Keys: "EA-PAT-L1820"),
        (Reason: "A validation of a European patent: it asks for a European parent, which of the patent types there only XX-PAT-VAL has, and lists XX-PAT-NP or XX-PAT-APP.",
            Keys: "AL-PAT-L1765 AT-PAT-L1766 BA-PAT-L1795 BG-PAT-L1767 BG-PAT-L2508 HU-PAT-L1783 IS-PAT-L1784 LT-PAT-L1787 MA-PAT-L1770 MD-PAT-L4023 " +
            "ME-PAT-L1788 MK-PAT-L1781 MULTI-PAT-L1768 MULTI-PAT-L1778 MULTI-PAT-L1779 MULTI-PAT-L1780 MULTI-PAT-L1785 MULTI-PAT-L1789 MULTI-PAT-L1791 " +
            "MULTI-PAT-L1794 MULTI-PAT-L1796 MULTI-PAT-L1797 MULTI-PAT-L4028 MULTI-PAT-L4029 MULTI-PAT-L4034 NO-PAT-L1782 PT-PAT-L1790 RO-PAT-L1769 " +
            "RS-PAT-L1793 SM-PAT-L1792 SM-PAT-L4027 UP-PAT-L1798 UP-PAT-L4033"),
        (Reason: "A United Kingdom design from a European Union design: it asks for that parent, which the listed filing types do not have (GB-DES-REREG has none either).",
            Keys: "GB-DES-L2595 GB-DES-L2596 GB-DES-L2597 GB-DES-L2598"),
        (Reason: "A direct filing at a regional office: the reference table has no filing type for it (XX-DES-APP and XX-TM-APP are for national offices).",
            Keys: "AP-DES-L2154 AP-DES-L2155 AP-DES-L2156 AP-DES-L2157 AP-DES-L2159 AP-DES-L2161 AP-DES-L2162 AP-DES-L2164 AP-DES-L2165 AP-DES-L2166-T1 " +
            "AP-DES-L2166-T2 AP-DES-L2166-T3 AP-DES-L2224 AP-DES-L2243 AP-DES-L2244 AP-DES-L2245 AP-DES-L2246 AP-DES-L2247 AP-DES-L2248 AP-DES-L2249 " +
            "AP-DES-L2250 AP-TM-C1224 AP-TM-L1378 AP-TM-L1383 AP-TM-L1405 AP-TM-L1406 AP-TM-L1407 AP-TM-L1537 BX-DES-L2261 BX-DES-L2262 BX-DES-L2263 " +
            "BX-DES-L2264 BX-DES-L2265 BX-DES-L2266 BX-DES-L2268 EA-DES-L3163 EA-DES-L3164 EA-DES-L3165 EA-DES-L3166 OA-DES-L2232 OA-DES-L2233 " +
            "OA-DES-L2234 OA-DES-L2236 OA-DES-L2237 OA-DES-L2238 OA-DES-L2240 OA-DES-L2242"),
        (Reason: "Its test on the route and its test on the filing type exclude each other.",
            Keys: "US-TM-L3791 WO-TM-C1186"),
    }.SelectMany(g => g.Keys.Split(' ').Select(k => KeyValuePair.Create(k, g.Reason))).ToDictionary(StringComparer.Ordinal);

    private static IReadOnlyDictionary<string, JsonObject> Rules => PhaseDateClassesTests.Committed.Value.Rules;

    private static readonly IReadOnlyDictionary<string, CanStartCheck.FilingType> Types = CanStartCheck.FilingTypes();

    private static string KeyOf(string finding) => Path.GetFileNameWithoutExtension(finding[..finding.IndexOf(".json", StringComparison.Ordinal)]);

    [Fact(DisplayName = "Repository (task 203b): every committed rule can start on every kind of right it matches; the known exceptions are named with a reason")]
    public void EveryCommittedRule_CanStart()
    {
        var findings = CanStartCheck.Findings(Rules, Types);
        foreach (var finding in findings)
        {
            output.WriteLine(finding);
        }

        findings.Where(f => !Known.ContainsKey(KeyOf(f))).Should().BeEmpty();
        Known.Keys.Except(findings.Select(KeyOf), StringComparer.Ordinal).Should().BeEmpty("an exception that can start by now is taken off the list");
        Known.Values.Should().NotContain(string.Empty);
    }

    /// <summary>The offices where a draft cannot start although it can at another of its offices, each rule and office by name, with the reason. As <see cref="Known"/>; the task's note says what a person has to check by hand.</summary>
    private static readonly IReadOnlyDictionary<string, string> KnownOffices = new[]
    {
        (Reason: "A direct design or trademark filing at a regional office: the reference table has no filing type for it (XX-DES-APP and XX-TM-APP are for national offices).",
            Rules: "MULTI-DES-D3079 MULTI-TM-L1410 MULTI-TM-L1480 MULTI-TM-L3830",
            Offices: "AP"),
        (Reason: "A direct design or trademark filing at a regional office: the reference table has no filing type for it (XX-DES-APP and XX-TM-APP are for national offices).",
            Rules: "MULTI-DES-D3080 MULTI-DES-L2073 MULTI-TM-L1255 MULTI-TM-L1266 MULTI-TM-L1495",
            Offices: "OA"),
        (Reason: "A direct design or trademark filing at a regional office: the reference table has no filing type for it (XX-DES-APP and XX-TM-APP are for national offices).",
            Rules: "MULTI-DES-D3087",
            Offices: "BX"),
        (Reason: "A direct design or trademark filing at a regional office: the reference table has no filing type for it (XX-DES-APP and XX-TM-APP are for national offices).",
            Rules: "MULTI-DES-L3927",
            Offices: "BX OA"),
        (Reason: "XX-PAT-DIV is not for this office in the reference table, so a divisional has no filing type there.",
            Rules: "MULTI-PAT-L3482",
            Offices: "BD BM CD DJ DM DO JE KS LA LY ME MS MW MY NG NI NP PL SC ZM"),
        (Reason: "The rule is for the European patent with unitary effect, a right the reference table records at EP only.",
            Rules: "MULTI-PAT-L3691 MULTI-PAT-L3720",
            Offices: "UP"),
        (Reason: "It asks for the national route, and an international registration (WO-TM-IR) has the route of the Madrid system.",
            Rules: "MULTI-TM-L1262",
            Offices: "WO"),
        (Reason: "The regional types of a utility model are for AP and OA, and none is a direct filing at this national office.",
            Rules: "MULTI-UM-L2705",
            Offices: "AZ BY CZ GE IT KH KZ LS PL SV UG"),
        (Reason: "The filing types of a utility model are for CN, DE, FR, JP and KR (XX-UM-APP, XX-UM-NP) and for AP and OA (XX-UM-REG, XX-UM-REGPCT) only.",
            Rules: "MULTI-UM-L2771",
            Offices: "AZ BR HR MD PL SY"),
        (Reason: "XX-UM-APP is for CN, DE, FR, JP and KR only: the office has no filing type for a direct utility model.",
            Rules: "MULTI-UM-L2797",
            Offices: "AR BR VN"),
        (Reason: "XX-UM-NP is for CN, DE, FR, JP and KR only: the office has no filing type for a utility model in the national phase.",
            Rules: "MULTI-UM-L2797-PCT",
            Offices: "BR VN"),
        (Reason: "The filing types of a utility model are for CN, DE, FR, JP and KR (XX-UM-APP, XX-UM-NP) and for AP and OA (XX-UM-REG, XX-UM-REGPCT) only.",
            Rules: "MULTI-UM-L2842 MULTI-UM-L2843 MULTI-UM-L2844 MULTI-UM-L2845 MULTI-UM-L2846 MULTI-UM-L2847 MULTI-UM-L2848 MULTI-UM-L2849 MULTI-UM-L2975 MULTI-UM-L2978 " +
            "MULTI-UM-L2981 MULTI-UM-L2982 MULTI-UM-L2985 MULTI-UM-L2990 MULTI-UM-L3000 MULTI-UM-L3003 MULTI-UM-L3011 MULTI-UM-L3016 MULTI-UM-L3017 MULTI-UM-L3022 " +
            "MULTI-UM-L3044 MULTI-UM-L3056 MULTI-UM-L3057 MULTI-UM-L3074",
            Offices: "AE AG AL AM AO AR AS AT AZ BF BG BI BJ BO BR BW BY BZ CF CG CI CL CM CO CR CU CV CZ DK DM DO EC EE EG EH ES ET FI FO GA GE GH GL GM GN GQ GR GT GW HN " +
            "HR HU IQ IT KE KG KH KM KN KP KW LA LS MD ML MN MO MR MU MV MX MY MZ NE NI OM PA PE PH PL PT PY RO RU RW SC SK SL SM SN ST SV SY TD TG TH TO TR TT TW " +
            "TZ UA UG UY UZ VC VE VN WO WS YE ZN"),
        (Reason: "The filing types of a utility model are for CN, DE, FR, JP and KR (XX-UM-APP, XX-UM-NP) and for AP and OA (XX-UM-REG, XX-UM-REGPCT) only.",
            Rules: "MULTI-UM-L2863-T1 MULTI-UM-L2863-T2",
            Offices: "AL AT CV CZ DK EE ES FI HU IT MD MZ PL PT RO SK"),
    }.SelectMany(g => g.Rules.Split(' ').SelectMany(r => g.Offices.Split(' ').Select(o => KeyValuePair.Create(r + " at " + o, g.Reason)))).ToDictionary(StringComparer.Ordinal);

    private static string[] OfficeGaps(IEnumerable<KeyValuePair<string, JsonObject>> rules) =>
        rules.SelectMany(r => CanStartCheck.OfficesWithoutAStart(r.Value, Types).Select(o => r.Value["ruleKey"]!.GetValue<string>() + " at " + o)).ToArray();

    [Fact(DisplayName = "Repository (task 203b): every committed rule can start at each of its offices; the known exceptions are named per office with a reason")]
    public void EveryCommittedRule_CanStartAtEachOffice()
    {
        var gaps = OfficeGaps(Rules);
        foreach (var gap in gaps)
        {
            output.WriteLine(gap);
        }

        gaps.Except(KnownOffices.Keys, StringComparer.Ordinal).Should().BeEmpty();
        KnownOffices.Keys.Except(gaps, StringComparer.Ordinal).Should().BeEmpty("an exception that can start by now is taken off the list");
        KnownOffices.Values.Should().NotContain(string.Empty);
    }

    [Fact(DisplayName = "Control: one office where a phase draft cannot start is found, although it can at the others")]
    public void OneOfficeWithoutAPhase_IsFound()
    {
        var wrong = PhaseDateClassesTests.With("DE-PAT-L44-PCT", rule => rule["scope"]!["offices"] = new JsonArray("AR", "DE", "FR", "HK"));

        OfficeGaps(wrong).Except(KnownOffices.Keys, StringComparer.Ordinal).Should().Equal("DE-PAT-L44-PCT at AR", "DE-PAT-L44-PCT at HK");
    }

    [Fact(DisplayName = "The PCT offices agree with the IP module's office table where it has the office")]
    public void ThePctOffices_AgreeWithTheOfficeTable()
    {
        CanStartCheck.PctFlags().Should().OnlyContain(o => PctOffices.HasPhase(o.Key) == o.Value).And.HaveCountGreaterThan(10);
        PctOffices.EntryLimitMonths.Should().HaveCount(159 + 5, "159 contracting states (WIPO, 1 June 2026), AP, EA, EP and OA, and AW");
    }

    [Fact(DisplayName = "Control: a phase draft that waits for the recorded filing is found")]
    public void APhaseDraftThatStartsOnTheFiling_IsFound()
    {
        var wrong = PhaseDateClassesTests.With("DE-PAT-L44-PCT", rule => rule["match"]!["trigger"] = FilingRecorded);

        CanStartCheck.Findings(wrong, Types).Where(f => !Known.ContainsKey(KeyOf(f))).Should().ContainSingle()
            .Which.Should().Contain("DE-PAT-L44-PCT.json: starts on ASSET.FILING.RECORDED and cannot start on any right: XX-PAT-NP");
    }

    [Fact(DisplayName = "Control: a draft over both kinds of right with one start is found, as the 45 drafts were before task 203b")]
    public void ADraftOverBothKinds_IsFound()
    {
        var wrong = PhaseDateClassesTests.With("DE-PAT-L44", rule => rule["match"]!["tests"] = new JsonArray(ConditionTranslator.In(ConditionTranslator.FilingTypeCode, ["XX-PAT-APP", "XX-PAT-NP"])));

        CanStartCheck.Findings(wrong, Types).Where(f => !Known.ContainsKey(KeyOf(f))).Should().ContainSingle()
            .Which.Should().Contain("DE-PAT-L44.json: starts on ASSET.FILING.RECORDED and never starts on: XX-PAT-NP");
    }

    [Fact(DisplayName = "Control: a draft whose tests shut every filing type out is found, whatever starts it")]
    public void ADraftForNoRight_IsFound()
    {
        var wrong = PhaseDateClassesTests.With("DE-PAT-L44-PCT", rule =>
        {
            rule["match"]!["trigger"] = "ANY.OFFICE.ACTION";
            rule["match"]!["tests"]!.AsArray().Add(ConditionTranslator.NotIn(ConditionTranslator.FilingTypeCode, ["XX-PAT-NP"], false));
        });

        CanStartCheck.Findings(wrong, Types).Where(f => !Known.ContainsKey(KeyOf(f))).Should().ContainSingle()
            .Which.Should().Contain("DE-PAT-L44-PCT.json: cannot start on any right");
    }

    [Fact(DisplayName = "Control: a draft that shuts phase rights out itself, and one that starts on a later Action, are not found")]
    public void DraftsThatCanStart_AreNotFound()
    {
        var kept = PhaseDateClassesTests.With("DE-PAT-L44", rule => rule["match"]!["tests"] = new JsonArray(
                ConditionTranslator.In(ConditionTranslator.FilingTypeCode, ["XX-PAT-APP", "XX-PAT-NP"]),
                ConditionTranslator.NotIn(ConditionTranslator.RouteCode, ["PCT_NATIONAL_PHASE"], true))).TakeLast(1)
            .Concat(PhaseDateClassesTests.With("DE-PAT-L44-PCT", rule => rule["match"]!["trigger"] = "ANY.OFFICE.ACTION").TakeLast(1));

        CanStartCheck.Findings(kept, Types).Should().BeEmpty();
    }

    // ── The two drafts of one legacy rule ───────────────────────────────────────────────────────────────────────────────────────

    private static IReadOnlyList<(JsonObject Direct, JsonObject Phase)> Pairs(IEnumerable<KeyValuePair<string, JsonObject>> rules)
    {
        // By legacy rule, not by key: a draft for one office of several has a key of its own. Each draft for direct filings against each for phase rights.
        var byLegacy = rules.Select(r => r.Value).Where(r => MigratedKey().IsMatch(r["ruleKey"]!.GetValue<string>())).ToLookup(IsPhaseDraft);
        return byLegacy[true].SelectMany(p => byLegacy[false].Where(d => LegacyIds(d).Overlaps(LegacyIds(p))).Select(d => (d, p))).ToArray();
    }

    private static bool IsPhaseDraft(JsonObject rule) =>
        rule["ruleKey"]!.GetValue<string>() is var key && MigratedKey().IsMatch(key) && (key + "-").Contains(PhaseDateTaxonomy.PhaseKeySuffix + "-", StringComparison.Ordinal);

    private static HashSet<int> LegacyIds(JsonObject rule) => rule["migratedFrom"]?.AsArray().Select(i => i!.GetValue<int>()).ToHashSet() ?? [];

    /// <summary>What could let one right have both: a shared filing type or start, or a draft that takes a right without a filing type.</summary>
    private static IReadOnlyList<string> Overlaps(IEnumerable<(JsonObject Direct, JsonObject Phase)> pairs)
    {
        var found = new List<string>();
        foreach (var (direct, phase) in pairs)
        {
            var key = direct["ruleKey"]!.GetValue<string>();
            found.AddRange(CanStartCheck.Admitted(direct, Types).Intersect(CanStartCheck.Admitted(phase, Types)).Select(c => key + ": both match " + c));
            found.AddRange(CanStartCheck.Triggers(direct).Intersect(CanStartCheck.Triggers(phase)).Select(c => key + ": both start on " + c));
            found.AddRange(new[] { direct, phase }.Where(r => !r["match"]!["tests"]!.AsArray().Any(NamesTheFilingType)).Select(r => r["ruleKey"] + ": matches a right without a filing type"));
        }

        return found;
    }

    private static bool NamesTheFilingType(JsonNode? test) =>
        test!["attr"]!.GetValue<string>() == ConditionTranslator.FilingTypeCode && test["test"]!.GetValue<string>() == "in" && test["matchesNull"]?.GetValue<bool>() != true;

    [Fact(DisplayName = "Repository (task 203b): no right matches both drafts of one legacy rule; the filing types exclude each other, and so do the starts")]
    public void NoRightMatchesBothDraftsOfAPair()
    {
        var pairs = Pairs(Rules);
        output.WriteLine(pairs.Count + " pairs: " + string.Join(", ", pairs.Select(p => p.Direct["ruleKey"])));

        pairs.Should().HaveCount(47, "45 drafts split by their start, OA 1824 and 2742, IN 2624, less seven at offices without a national phase; rule 1812 has two of each kind; and the fee drafts of EP 1805 and 1807 (one and two)");
        Rules.Values.Where(IsPhaseDraft).Select(r => r["ruleKey"]!.GetValue<string>()).Except(pairs.Select(p => p.Phase["ruleKey"]!.GetValue<string>()), StringComparer.Ordinal).Should().BeEmpty();
        Overlaps(pairs).Should().BeEmpty();
        pairs.Should().OnlyContain(p => CanStartCheck.Triggers(p.Direct).SetEquals(new[] { FilingRecorded }) && CanStartCheck.Triggers(p.Phase).SetEquals(new[] { EntryRecorded }));
        pairs.Should().OnlyContain(p => p.Direct["slot"]!.GetValue<string>() != p.Phase["slot"]!.GetValue<string>());
    }

    [Fact(DisplayName = "Control: a pair with a shared filing type and a shared start is found")]
    public void APairThatOverlaps_IsFound()
    {
        var pairs = Pairs(PhaseDateClassesTests.With("DE-PAT-L44", rule =>
        {
            rule["match"]!["tests"] = new JsonArray(ConditionTranslator.In(ConditionTranslator.FilingTypeCode, ["XX-PAT-APP", "XX-PAT-NP"]));
            rule["match"]!["trigger"] = EntryRecorded;
        }));

        Overlaps(pairs).Should().Equal("DE-PAT-L44: both match XX-PAT-NP", "DE-PAT-L44: both start on " + EntryRecorded);
    }

    /// <summary>The Task of a fee draft: one legacy rule can have two of these, for two fees (<see cref="PhaseDateTaxonomy.DueWithEntry"/>).</summary>
    private static string TaskOf(JsonObject rule) =>
        LegacyIds(rule).Any(id => PhaseDateTaxonomy.DueWithEntry.ContainsKey(id)) ? ": " + rule["members"]![0]!["taskType"]!.GetValue<string>() : string.Empty;

    /// <summary>The offices that two migrated drafts of one legacy rule both take when a right enters, a fee draft with its Task.</summary>
    private static IReadOnlyList<string> SharedOffices(IEnumerable<KeyValuePair<string, JsonObject>> rules) =>
        rules.Select(r => r.Value)
            .Where(r => MigratedKey().IsMatch(r["ruleKey"]!.GetValue<string>()) && CanStartCheck.Triggers(r).Contains(EntryRecorded))
            .SelectMany(r => LegacyIds(r).SelectMany(id => r["scope"]!["offices"]!.AsArray().Select(o => "legacy rule " + id + " twice at " + o + TaskOf(r))))
            .GroupBy(x => x, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToArray();

    [Fact(DisplayName = "Repository (task 203b): of the drafts of one legacy rule for different entry limits, one only takes an office")]
    public void NoOfficeIsInTwoPhaseDraftsOfOneLegacyRule() => SharedOffices(Rules).Should().BeEmpty();

    [Fact(DisplayName = "Control: an office in two of those drafts is found")]
    public void AnOfficeInTwoPhaseDrafts_IsFound() =>
        SharedOffices(PhaseDateClassesTests.With("MULTI-PAT-L2902-T30", rule => rule["scope"]!["offices"] = new JsonArray("GM", "TZ")))
            .Should().Equal("legacy rule 2902 twice at TZ");

    // ── References ──────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [GeneratedRegex(@"\b[A-Z]{2,5}-(?:PAT|UM|DES|TM|SPC)-[LCD]\d+(?:-PCT)?(?:-DES)?(?:-M\d+)?(?:-T\d+)?\b")]
    private static partial Regex MigratedKey();

    [Fact(DisplayName = "Repository (task 203b): every key of a migrated rule that the content or a golden case names is the key of a committed rule")]
    public void EveryReferenceToAMigratedKey_Exists()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "Spaarke.sln")))
        {
            root = root.Parent;
        }

        var keys = Rules.Values.Select(r => r["ruleKey"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        var files = new[] { Path.Combine("content", "docketing"), Path.Combine("tests", "unit", "Spaarke.Rules.Cli.Tests", "DraftGolden") }
            .SelectMany(f => Directory.EnumerateFiles(Path.Combine(root.FullName, f), "*.json", SearchOption.AllDirectories))
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "releases" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .ToArray();
        var named = files.SelectMany(f => MigratedKey().Matches(File.ReadAllText(f)).Select(m => (File: Path.GetFileName(f), Key: m.Value))).ToArray();

        named.Should().Contain(n => n.File == "phase-date-classes.json" && n.Key == "DE-PAT-L44-PCT", "the references are read");
        named.Where(n => !keys.Contains(n.Key)).Distinct().Should().BeEmpty();
    }
}
