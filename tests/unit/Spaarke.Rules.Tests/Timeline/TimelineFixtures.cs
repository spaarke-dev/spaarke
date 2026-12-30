using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Timeline;
using Fixtures = Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;

namespace Spaarke.Rules.Tests.Timeline;

/// <summary>
/// Inputs for the projection tests (task 114): the task 004 spike rule for a non-final rejection, the schema example for US utility
/// maintenance fees, an annuity variant of it, the US patent catalog slice, and the golden calendars (FIX-USPTO loaded as <c>USPTO</c>,
/// coverage 2016-01-01 to 2037-12-31). The as-of date is 2026-12-08, the evaluator fixtures' date.
/// </summary>
internal static class TimelineFixtures
{
    internal const string FirstActionCode = "US.PAT.OA.NONFINAL.MAILED";
    internal const string GrantedCode = "US.PAT.GRANTED";
    internal const string StageFact = "asset.status.stageCode";

    internal static readonly LocalDate AsOf = new(2026, 12, 8);

    private static readonly Lazy<CalendarSet> SharedCalendars = new(Fixtures.Calendars);
    private static readonly Lazy<CatalogSet> SharedCatalog = new(LoadCatalog);

    // ── rules ───────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The non-final rejection block: response at 3 months, two extension tiers at 4 and 5, the statutory bar at 6 (roll forward on USPTO).</summary>
    internal static JsonObject NonFinalJson() => Fixtures.NonFinal();

    /// <summary>The US utility maintenance-fee example: grant + 3.5 / 7.5 / 11.5 years, window 6 months before, 6-month grace tier, roll forward on USPTO.</summary>
    internal static JsonObject MaintenanceJson() => Fixtures.ExampleRule("rule.valid.cycle-schedule.json");

    /// <summary>An annuity: filing + 1 year, yearly, 20 terms, no grace, no window, no roll (the dates are plain arithmetic).</summary>
    internal static JsonObject AnnuityJson() => Fixtures.Variant(MaintenanceJson(), "US-PAT-ANNUITY", rule =>
    {
        rule["slot"] = "US-PAT-ANNUITY";
        var cycle = rule["cycle"]!.AsObject();
        cycle["periodKind"] = "ANNUITY";
        cycle["base"] = new JsonObject { ["kind"] = "assetDate", ["fact"] = "asset.dates.filing" };
        cycle["firstPeriod"] = "P1Y";
        cycle["period"] = "P1Y";
        cycle["until"] = new JsonObject { ["kind"] = "count", ["count"] = 20 };
        cycle.Remove("grace");
        cycle.Remove("windowOpenBefore");
        cycle["dueTaskType"] = "PAT.ANNUITY.PAY";
        cycle["roll"] = new JsonObject { ["mode"] = "none" };
    });

    internal static CompiledRule NonFinal() => Fixtures.Compile(NonFinalJson());

    internal static CompiledRule Maintenance() => Fixtures.Compile(MaintenanceJson());

    internal static CompiledRule Annuity() => Fixtures.Compile(AnnuityJson());

    // ── facts ───────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A US utility application filed on 2026-03-03 and awaiting examination: no grant, no renewal row.</summary>
    internal static FactSnapshot Filed(string stage = "FILED") =>
        Patent(stage, Fixtures.Date("2026-03-03"), null, null, null, null);

    /// <summary>A granted US utility patent with its renewal state (contract 1.3.0); a null state is "no renewal row".</summary>
    internal static FactSnapshot InForce(string grant, long? lastRecorded = null, long? lastPaid = null, long? open = null) =>
        Patent("GRANTED", Fixtures.Date("2018-02-20"), Fixtures.Date(grant), lastRecorded, lastPaid, open);

    /// <summary>The same right with a fact replaced or added.</summary>
    internal static FactSnapshot With(FactSnapshot facts, string name, FactValue value) =>
        Fixtures.Facts(facts.Names.Where(n => n != name).Select(n => (n, Get(facts, n))).Append((name, value)));

    private static FactSnapshot Patent(string stage, LocalDate filing, LocalDate? grant, long? lastRecorded, long? lastPaid, long? open) => Fixtures.Facts(
    [
        ("asset.office.st3Code", FactValue.OfText("US")),
        ("asset.ipType", FactValue.OfText("PATENT")),
        ("asset.filingType.subtypeCode", FactValue.OfText("UTILITY")),
        (StageFact, FactValue.OfText(stage)),
        ("asset.dates.filing", FactValue.OfDate(filing)),
        ("asset.dates.grant", FactValue.OfDate(grant)),
        ("asset.renewal.lastRecordedPeriod", Integer(lastRecorded)),
        ("asset.renewal.lastPaidPeriod", Integer(lastPaid)),
        ("asset.renewal.lastPaidOn", FactValue.Null),
        ("asset.renewal.openPeriodNumber", Integer(open)),
        ("asset.parent", FactValue.Null),
        ("asset.renewalScope.code", FactValue.OfText("ENGINE_MANAGED")),
        ("asset.renewalInstruction.code", FactValue.OfText("ASK")),
        ("asset.renewalInstruction.fromPeriod", FactValue.Null),
        ("asset.renewalInstruction.source", FactValue.OfText("DEFAULT")),
        ("asset.renewalInstruction.serviceStartDate", FactValue.Null),
        ("asset.renewalInstruction.belowFromPeriod", FactValue.Null),
    ]);

    private static FactValue Integer(long? value) => value is { } number ? FactValue.OfInteger(number) : FactValue.Null;

    private static FactValue Get(FactSnapshot facts, string name) => facts.TryGet(name, out var value) ? value : throw new InvalidOperationException(name);

    // ── context and settings ────────────────────────────────────────────────────────────────────────────────────────

    internal static ProjectionContext Context(
        FactSnapshot facts,
        IEnumerable<CompiledRule> rules,
        IReadOnlyList<EvaluationAction>? recorded = null,
        IReadOnlyList<OpenBlock>? openBlocks = null,
        bool withCatalog = true,
        CatalogSet? catalog = null) => new()
        {
            Facts = facts,
            Rules = rules.ToList(),
            Calendars = SharedCalendars.Value,
            Settings = new EvaluationSettings { EngineVersion = "1.0.0", Release = "test-release.1" },
            AsOf = AsOf,
            CalendarKnownAt = Fixtures.KnownAt,
            Catalog = withCatalog ? catalog ?? SharedCatalog.Value : null,
            OpenBlocks = openBlocks ?? [],
            RecordedActions = recorded ?? [],
        };

    internal static ProjectionSettings Settings(string horizon, int maxSteps, params ExpectedActionSpec[] expectations) => new()
    {
        Horizon = DatePeriod.Parse(horizon),
        MaxSteps = maxSteps,
        Expectations = expectations,
    };

    /// <summary>"A US application awaiting examination makes a first office action likely" (design 9.0a): 14 months after filing.</summary>
    internal static ExpectedActionSpec ExpectFirstAction(string lag = "P14M") => new()
    {
        ActionTypeCode = FirstActionCode,
        AnchorFact = "asset.dates.filing",
        Lag = DatePeriod.Parse(lag),
        WhenStageCodes = ["FILED"],
    };

    /// <summary>The grant, 2 years after filing; once granted the right is at stage GRANTED, which the maintenance cycle starts on.</summary>
    internal static ExpectedActionSpec ExpectGrant(string lag = "P2Y") => new()
    {
        ActionTypeCode = GrantedCode,
        AnchorFact = "asset.dates.filing",
        Lag = DatePeriod.Parse(lag),
        WhenStageCodes = ["FILED"],
        SetsCodes = [new KeyValuePair<string, string>(StageFact, "GRANTED")],
    };

    /// <summary>A grant already recorded on the right.</summary>
    internal static EvaluationAction RecordedGrant(string baseDate, string actionId = "action-grant-1", ActionRegarding? regarding = null) =>
        Fixtures.Action(GrantedCode, Fixtures.Date(baseDate), actionId, regarding: regarding);

    /// <summary>The block the non-final rejection of 2026-11-30 opened: no members listed, so the host's block is read as the rule created it.</summary>
    internal static OpenBlock NonFinalBlock(IReadOnlyList<OpenBlockMember>? members = null, string ruleKey = "US-PAT-OA-NONFINAL", int version = 1) => new()
    {
        BlockId = BlockKeys.BlockId("action-0001", ruleKey, version),
        RuleKey = ruleKey,
        RuleVersion = version,
        BaseDate = Fixtures.Mailed,
        Members = members ?? [],
    };

    // ── reading a projection ────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>One line per item: date, rule key and member key.</summary>
    internal static string Row(ProjectedItem item) => Fixtures.Iso(item.Date) + " " + item.Rule.RuleKey + " " + item.MemberKey;

    internal static IReadOnlyList<string> Rows(TimelineProjection projection) => projection.Items.Select(Row).ToList();

    private static CatalogSet LoadCatalog()
    {
        var file = Fixtures.RepoPath("content", "docketing", "schema", "examples", "catalog.valid.us-pat.json");
        var result = CatalogSet.Load([new CatalogSource("catalog.valid.us-pat.json", File.ReadAllText(file))]);
        return result.Value ?? throw new InvalidOperationException("The catalog did not load: " + string.Join("; ", result.Diagnostics.Select(d => d.Message)));
    }
}
