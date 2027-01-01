using System.Text.Json;
using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Timeline;

namespace Spaarke.Rules.Tests.Evaluation.Fixtures;

/// <summary>
/// Inputs for the renewal check's tests (task 405k): the renewal rules, calendars and catalog of the repository's own content, and a US patent
/// and a US trademark with every fact those rules read.
/// </summary>
internal static class RenewalFixtures
{
    internal const string PatentSlot = "US-PAT-MAINT-FEE";
    internal const string ReissueSlot = "US-PAT-MAINT-FEE-REISSUE";
    internal const string TrademarkSlot = "US-TM-RENEWAL";
    internal const string MadridSlot = "US-TM-S71-TEN-YEAR";

    internal static readonly LocalDate Today = new(2026, 12, 8);

    private static readonly Lazy<IReadOnlyList<JsonObject>> Rules = new(() => Files("rules").Select(path => JsonNode.Parse(File.ReadAllText(path))!.AsObject()).ToList());

    private static readonly Lazy<CalendarSet> ContentCalendars = new(() => Loaded(CalendarSet.Load(Files("calendars").Select(Source))));

    private static readonly Lazy<CatalogSet> ContentCatalog = new(() => Loaded(CatalogSet.Load(Files("catalog").Select(Source))));

    /// <summary>The content's catalog.</summary>
    internal static CatalogSet Catalog => ContentCatalog.Value;

    /// <summary>The rules of the content that plan or shape a renewal (CycleSchedule and FieldDerivation), as JSON copies.</summary>
    internal static IReadOnlyList<JsonObject> RenewalRules() =>
        Rules.Value.Where(rule => rule["ruleType"]!.GetValue<string>() is "CycleSchedule" or "FieldDerivation").Select(rule => rule.DeepClone().AsObject()).ToList();

    /// <summary>
    /// Every CycleSchedule and FieldDerivation rule under content/docketing that a release holds or a rule folder keeps, with where it is: rules/, drafts/ and
    /// each committed release's bundle. The schema's examples are no rule folder.
    /// </summary>
    internal static IReadOnlyList<(string Where, JsonObject Rule)> EveryRenewalRule()
    {
        var folders = new[] { "rules", "drafts" }.SelectMany(Files).Select(path => (Where: path, Json: JsonNode.Parse(File.ReadAllText(path))!));
        var bundles = Directory.EnumerateDirectories(EvaluationFixtures.RepoPath("content", "docketing", "releases")).Order(StringComparer.Ordinal)
            .SelectMany(release => JsonNode.Parse(File.ReadAllText(Path.Combine(release, "bundle.json")))!["artifacts"]!.AsArray()
                .Where(artifact => artifact!["kind"]!.GetValue<string>() == "rule").Select(artifact => (Where: Path.GetFileName(release), Json: artifact!["content"]!)));
        return folders.Concat(bundles)
            .Where(file => file.Json is JsonObject rule && rule["ruleType"]?.GetValue<string>() is "CycleSchedule" or "FieldDerivation")
            .Select(file => (file.Where, file.Json.DeepClone().AsObject()))
            .ToList();
    }

    /// <summary>The renewal rules of one committed release, as JSON copies.</summary>
    internal static IReadOnlyList<JsonObject> ReleaseRules(string release) => EveryRenewalRule().Where(rule => rule.Where == release).Select(rule => rule.Rule).ToList();

    /// <summary>One rule of the content, as a JSON copy.</summary>
    internal static JsonObject ContentRule(string ruleKey) => RenewalRules().Single(rule => rule["ruleKey"]!.GetValue<string>() == ruleKey);

    /// <summary>A US utility patent in force, undiscounted, engine-managed, with no renewal row.</summary>
    internal static Dictionary<string, FactValue> Patent(string? grant) => new(StringComparer.Ordinal)
    {
        ["asset.office.st3Code"] = FactValue.OfText("US"),
        ["asset.ipType"] = FactValue.OfText("PATENT"),
        ["asset.filingType.code"] = FactValue.OfText("US-PAT-UTIL"),
        ["asset.filingType.routeCode"] = FactValue.OfText("NATIONAL"),
        ["asset.entitySize"] = FactValue.Null,
        ["asset.status.lifecycle"] = FactValue.OfText("IN_FORCE"),
        ["asset.status.stageCode"] = FactValue.OfText("GRANTED"),
        ["asset.dates.grant"] = Day(grant),
        ["asset.dates.registration"] = FactValue.Null,
        ["asset.dates.filing"] = FactValue.Null,
        ["asset.dates.earliestPriority"] = FactValue.Null,
        ["asset.dates.nationalPhaseEntry"] = FactValue.Null,
        ["asset.dates.nextRenewal"] = FactValue.Null,
        ["asset.parent"] = FactValue.Null,
        ["asset.parent.dates.grant"] = FactValue.Null,
        ["asset.parent.dates.filing"] = FactValue.Null,
        ["asset.parent.filingTypeCode"] = FactValue.Null,
        ["asset.parent.lastPaidPeriod"] = FactValue.Null,
        ["asset.parentChain.firstApplication.filingTypeCode"] = FactValue.Null,
        ["asset.parentChain.firstApplication.filingDate"] = FactValue.Null,
        ["asset.priorityClaim.code"] = FactValue.Null,
        ["asset.renewalScope.code"] = FactValue.OfText("ENGINE_MANAGED"),
        ["asset.renewalInstruction.code"] = FactValue.OfText("ASK"),
        ["asset.renewalInstruction.fromPeriod"] = FactValue.Null,
        ["asset.renewalInstruction.source"] = FactValue.OfText("DEFAULT"),
        ["asset.renewalInstruction.serviceStartDate"] = FactValue.Null,
        ["asset.renewalInstruction.belowFromPeriod.code"] = FactValue.Null,
        ["asset.renewalInstruction.belowFromPeriod.fromPeriod"] = FactValue.Null,
        ["asset.renewalInstruction.belowFromPeriod.source"] = FactValue.Null,
        ["asset.renewalInstruction.belowFromPeriod.serviceStartDate"] = FactValue.Null,
        ["asset.renewalInstruction.belowFromPeriod.belowFromPeriod.code"] = FactValue.Null,
        ["asset.renewalInstruction.belowFromPeriod.belowFromPeriod.fromPeriod"] = FactValue.Null,
        ["asset.renewalInstruction.belowFromPeriod.belowFromPeriod.source"] = FactValue.Null,
        ["asset.renewalInstruction.belowFromPeriod.belowFromPeriod.serviceStartDate"] = FactValue.Null,
        ["asset.renewal.lastRecordedPeriod"] = FactValue.Null,
        ["asset.renewal.lastPaidPeriod"] = FactValue.Null,
        ["asset.renewal.openPeriodNumber"] = FactValue.Null,
    };

    /// <summary>A US reissue patent whose original patent was granted on <paramref name="original"/>.</summary>
    internal static Dictionary<string, FactValue> Reissue(string grant, string original)
    {
        var facts = Patent(grant);
        facts["asset.filingType.code"] = FactValue.OfText("US-PAT-RE");
        facts.Remove("asset.parent");
        facts["asset.parent.dates.grant"] = Day(original);
        facts["asset.parent.filingTypeCode"] = FactValue.OfText("US-PAT-UTIL");
        return facts;
    }

    /// <summary>A registered US trademark, engine-managed, with no renewal row.</summary>
    internal static Dictionary<string, FactValue> Trademark(string? registration, string filingType = "US-TM-APP")
    {
        var facts = Patent(null);
        facts["asset.ipType"] = FactValue.OfText("TRADEMARK");
        facts["asset.filingType.code"] = FactValue.OfText(filingType);
        facts["asset.status.stageCode"] = FactValue.OfText("REGISTERED");
        facts["asset.dates.registration"] = Day(registration);
        return facts;
    }

    /// <summary>A registered AE trademark, whose renewal the committed full release counts from the filing date (AE-TM-C1007).</summary>
    internal static Dictionary<string, FactValue> FilingBased(string filing)
    {
        var facts = Trademark("2019-05-01", "XX-TM-APP");
        facts["asset.office.st3Code"] = FactValue.OfText("AE");
        facts["asset.dates.filing"] = Day(filing);
        return facts;
    }

    /// <summary>One rule of the authored patent annuity drafts, as a JSON copy.</summary>
    internal static JsonObject AuthoredRule(string ruleKey) => EveryRenewalRule().Single(rule => rule.Rule["ruleKey"]!.GetValue<string>() == ruleKey).Rule;

    internal const string EuroPctSlot = "GB-PAT-ANNUITY";

    /// <summary>
    /// A throw-away rule, in no content folder: the UK part of a European patent that came through the PCT. The authored draft for every European patent,
    /// narrowed to one that came through the PCT.
    /// </summary>
    internal static JsonObject EuroPctRule() => EvaluationFixtures.Variant(AuthoredRule("GB-PAT-ANNUITY-VALIDATION"), "TEST-GB-PART-OF-EURO-PCT", rule =>
    {
        rule["match"]!["tests"] = new JsonArray(
            In("asset.filingType.code", "XX-PAT-VAL"), In("asset.parent.filingTypeCode", "EP-PAT-EPCT"), In(IpFactDocument.FirstApplicationFilingTypeFact, "WO-PAT-PCT"));
        static JsonNode In(string fact, string value) => new JsonObject { ["attr"] = fact, ["test"] = "in", ["values"] = new JsonArray(value) };
    });

    /// <summary>
    /// A UK part of a European patent, granted 2024-09-18, as the reader gives it from a fact document. The European and the UK right hold the day of entry,
    /// 2023-01-10, as their filing date; <paramref name="pct"/> is the PCT application's, null when it is not recorded.
    /// </summary>
    internal static Dictionary<string, FactValue> EuroPctPart(string? pct, Action<JsonObject>? edit = null)
    {
        const string entry = "2023-01-10";
        var json = JsonNode.Parse(File.ReadAllText(EvaluationFixtures.RepoPath("content", "docketing", "golden", "facts", "renewal-due-patent-gb-validation.json")))!.AsObject();
        json["dates"]!["filing"] = entry;
        json["dates"]!["nationalPhaseEntry"] = null;
        json["parent"]!["dates"]!["filing"] = entry;
        json["parentChain"]![0]!["filingDate"] = entry;
        if (pct is not null)
        {
            json["parentChain"]!.AsArray().Add(new JsonObject { ["rightId"] = "5b1c2d3e-0000-4000-8000-000000000120", ["filingTypeCode"] = "WO-PAT-PCT", ["officeSt3Code"] = "WO", ["filingDate"] = pct });
        }

        json["renewal"] = null;
        json["renewalInstruction"] = new JsonObject { ["code"] = "ASK", ["source"] = "DEFAULT", ["fromPeriod"] = null, ["serviceStartDate"] = null, ["belowFromPeriod"] = null };
        edit?.Invoke(json);
        using var document = JsonDocument.Parse(json.ToJsonString());
        var facts = IpFactDocument.Read(document.RootElement).Facts;
        return facts.Names.ToDictionary(name => name, name => facts.TryGet(name, out var value) ? value : FactValue.Null, StringComparer.Ordinal);
    }

    /// <summary>The facts with an instruction of the right's own, from a period on or for every period.</summary>
    internal static Dictionary<string, FactValue> Instructed(this Dictionary<string, FactValue> facts, string code, long? from = null) =>
        facts.With("asset.renewalInstruction.code", FactValue.OfText(code)).With("asset.renewalInstruction.source", FactValue.OfText("RIGHT"))
            .With("asset.renewalInstruction.fromPeriod", from is { } period ? FactValue.OfInteger(period) : FactValue.Null);

    /// <summary>The facts with one replaced.</summary>
    internal static Dictionary<string, FactValue> With(this Dictionary<string, FactValue> facts, string name, FactValue value) =>
        new(facts, StringComparer.Ordinal) { [name] = value };

    /// <summary>The facts with one missing: not read, which is not the same as null.</summary>
    internal static Dictionary<string, FactValue> Without(this Dictionary<string, FactValue> facts, string name)
    {
        var copy = new Dictionary<string, FactValue>(facts, StringComparer.Ordinal);
        copy.Remove(name);
        return copy;
    }

    internal static Dictionary<string, FactValue> With(this Dictionary<string, FactValue> facts, string name, string code) => facts.With(name, FactValue.OfText(code));

    /// <summary>The facts with the renewal history given: the last recorded and the last paid period.</summary>
    internal static Dictionary<string, FactValue> Recorded(this Dictionary<string, FactValue> facts, long? recorded, long? paid) =>
        facts.With("asset.renewal.lastRecordedPeriod", Whole(recorded)).With("asset.renewal.lastPaidPeriod", Whole(paid));

    /// <summary>The facts with the last period that is not payable (contract 1.10.0); a right without one has no such fact.</summary>
    internal static Dictionary<string, FactValue> NotPayable(this Dictionary<string, FactValue> facts, long period) => facts.With("asset.renewal.lastNotPayablePeriod", Whole(period));

    internal static FactSnapshot Snapshot(Dictionary<string, FactValue> facts) => FactSnapshot.Create(facts);

    /// <summary>The context of the right, over the content's renewal rules unless <paramref name="rules"/> names others.</summary>
    internal static ProjectionContext Right(Dictionary<string, FactValue> facts, IEnumerable<JsonObject>? rules = null, LocalDate? asOf = null) => new()
    {
        Facts = Snapshot(facts),
        Rules = (rules ?? RenewalRules()).Select(EvaluationFixtures.Compile).ToList(),
        Calendars = ContentCalendars.Value,
        Catalog = Catalog,
        Settings = new EvaluationSettings { EngineVersion = "1.0.0", Release = "test-release.1" },
        AsOf = asOf ?? Today,
        CalendarKnownAt = EvaluationFixtures.KnownAt,
    };

    internal static FactValue Day(string? iso) => iso is null ? FactValue.Null : FactValue.OfDate(EvaluationFixtures.Date(iso));

    internal static FactValue Whole(long? value) => value is { } v ? FactValue.OfInteger(v) : FactValue.Null;

    private static IEnumerable<string> Files(string folder) =>
        Directory.EnumerateFiles(EvaluationFixtures.RepoPath("content", "docketing", folder), "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal);

    private static CatalogSource Source(string path) => new(Path.GetFileName(path), File.ReadAllText(path));

    private static T Loaded<T>(ContentLoadResult<T> result) where T : class =>
        result.Value ?? throw new InvalidOperationException("The content does not load: " + string.Join("; ", result.Errors));
}
