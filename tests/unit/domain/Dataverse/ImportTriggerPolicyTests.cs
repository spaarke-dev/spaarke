using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FluentAssertions;
using Spaarke.Dataverse.Onboarding;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// Domain tests for the import trigger policy (spaarke-data-onboarding-r1 task 040; owner D-ON-21, D-ON-22, D-ON-23): the pure
/// contract the onboarding job, the BFF and the rules engine's docket build share.
///
/// <para>In scope: <c>IsLive</c> (first holding rule in declared order decides; Don't Monitor is never live; a missing value fails its
/// predicate with <c>missing {column}</c>; a table with no live rule is baselined by <c>default</c>); the Don't Monitor stamp decision;
/// unknown fact keys refused when facts are built and when they are decided on; the strict validator (every error code, all errors
/// together, no values in errors); the canonical hash (stable under key order and whitespace, changed by a cutoff, a code or rule
/// order); invariance under other cultures; the two presets; and <c>ParseApproved</c>. No live Dataverse (ADR-038).</para>
///
/// KEEP path: tests/unit/domain/** (ADR-038 — pure domain logic).
/// </summary>
public class ImportTriggerPolicyTests
{
    private const string Matter = "sprk_matter";
    private const string Event = "sprk_event";
    private const string Memo = "sprk_memo";

    private const string MatterColumns = "'sprk_matter':{'sprk_matterstatus':'status','sprk_mattertype':'code','sprk_opendate':'date'}";

    // ── Fixtures ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The job's descriptors, as a hand-written catalog: matter and event with preset defaults, memo with none.</summary>
    private sealed class TestCatalog : ITriggerPolicyColumnCatalog
    {
        private readonly Dictionary<string, (Dictionary<string, TriggerPolicyColumnKind> Columns, TriggerPolicyPresetDefaults? Defaults)> _tables;

        public TestCatalog(TriggerPolicyPresetDefaults? matterDefaults = null, bool ignoreCase = false)
        {
            var comparer = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            _tables = new(comparer)
            {
                [Matter] = (new(StringComparer.Ordinal)
                {
                    ["sprk_matterstatus"] = TriggerPolicyColumnKind.Status,
                    ["sprk_mattertype"] = TriggerPolicyColumnKind.Code,
                    ["sprk_opendate"] = TriggerPolicyColumnKind.Date,
                }, matterDefaults ?? new TriggerPolicyPresetDefaults(["1"], ["2"], "sprk_opendate")),
                [Event] = (new(StringComparer.Ordinal)
                {
                    ["sprk_eventstatus"] = TriggerPolicyColumnKind.Status,
                    ["sprk_duedate"] = TriggerPolicyColumnKind.Date,
                }, new TriggerPolicyPresetDefaults(["10"], ["20", "30"], "sprk_duedate")),
                [Memo] = (new(StringComparer.Ordinal) { ["sprk_memodate"] = TriggerPolicyColumnKind.Date }, null),
            };
        }

        public IEnumerable<string> Tables => _tables.Keys;

        public IReadOnlyDictionary<string, TriggerPolicyColumnKind>? ColumnsOf(string table) =>
            _tables.TryGetValue(table, out var entry) ? entry.Columns : null;

        public TriggerPolicyPresetDefaults? PresetDefaults(string table) =>
            _tables.TryGetValue(table, out var entry) ? entry.Defaults : null;
    }

    private static readonly TestCatalog Catalog = new();

    /// <summary>JSON written with single quotes, for readability.</summary>
    private static string J(string text) => text.Replace('\'', '"');

    private static string Doc(string tables, string columns = MatterColumns, string extraRoot = "") =>
        J("{'schemaVersion':1,'default':'baseline','columns':{" + columns + "},'tables':{" + tables + "}" + extraRoot + "}");

    private static string MatterLive(string rules) => "'sprk_matter':{'liveWhen':[" + rules + "]}";

    private const string Active2026 = "{'name':'active-2026','when':[{'statusIn':['1']},{'date':'sprk_opendate','onOrAfter':'2026-01-01'}]}";
    private const string NotWatch = "{'name':'not-watch','when':[{'code':'sprk_mattertype','notIn':['WATCH']}]}";

    private static RowFacts MatterRow(string? status = "1", string? type = "LIT", DateOnly? opened = null, bool dontMonitor = false, bool withDate = true)
    {
        var dates = new Dictionary<string, DateOnly?>(StringComparer.Ordinal);
        if (withDate)
        {
            dates["sprk_opendate"] = opened;
        }

        return RowFacts.Create(Matter, Catalog, status, new Dictionary<string, string?> { ["sprk_mattertype"] = type }, dates, dontMonitor);
    }

    private static DateOnly D(string iso) => DateOnly.ParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ── IsLive ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("2026-03-01", true, null, null)]
    [InlineData("2026-01-01", true, null, null)]
    [InlineData("2025-12-31", false, "date sprk_opendate onOrAfter 2026-01-01", "sprk_opendate before 2026-01-01")]
    public void IsLive_FirstRuleDecides_LiveFromTheCutoff_BaselinedBefore(string opened, bool live, string? predicate, string? reason)
    {
        var policy = ImportTriggerPolicy.Parse(Doc(MatterLive(Active2026)));

        var decision = policy.IsLive(Matter, MatterRow(opened: D(opened)));

        decision.Should().Be(new LiveDecision(live, "active-2026", predicate, reason));
    }

    [Fact]
    public void IsLive_WhenTwoRulesHold_TheFirstDeclaredDecides()
    {
        var row = MatterRow(opened: D("2026-03-01"));

        ImportTriggerPolicy.Parse(Doc(MatterLive(Active2026 + "," + NotWatch))).IsLive(Matter, row).Rule.Should().Be("active-2026");
        ImportTriggerPolicy.Parse(Doc(MatterLive(NotWatch + "," + Active2026))).IsLive(Matter, row).Rule.Should().Be("not-watch");
    }

    [Fact]
    public void IsLive_WhenOnlyALaterRuleHolds_ItDecides_AndWhenNoneHolds_TheFirstIsNamed()
    {
        var policy = ImportTriggerPolicy.Parse(Doc(MatterLive(Active2026 + "," + NotWatch)));

        policy.IsLive(Matter, MatterRow(opened: D("2025-01-01"))).Should().Be(new LiveDecision(true, "not-watch", null, null));
        policy.IsLive(Matter, MatterRow(type: "WATCH", opened: D("2025-01-01")))
            .Should().Be(new LiveDecision(false, "active-2026", "date sprk_opendate onOrAfter 2026-01-01", "sprk_opendate before 2026-01-01"));
    }

    [Fact]
    public void IsLive_DontMonitor_IsNeverLive_EvenWhenEveryRuleHolds()
    {
        var policy = ImportTriggerPolicy.Parse(Doc(MatterLive(Active2026 + "," + NotWatch)));

        var decision = policy.IsLive(Matter, MatterRow(opened: D("2026-03-01"), dontMonitor: true));

        decision.IsLive.Should().BeFalse();
        decision.Rule.Should().Be(LiveDecision.DontMonitorRule).And.Be("Don't Monitor");
    }

    [Theory]
    [InlineData("date key absent", "1", "LIT", false, "date sprk_opendate onOrAfter 2026-01-01", "missing sprk_opendate")]
    [InlineData("date key null", "1", "LIT", true, "date sprk_opendate onOrAfter 2026-01-01", "missing sprk_opendate")]
    [InlineData("status null", null, "LIT", true, "statusIn", "missing sprk_matterstatus")]
    public void IsLive_AMissingValue_FailsItsPredicate(string because, string? status, string type, bool withDateKey, string predicate, string reason)
    {
        var policy = ImportTriggerPolicy.Parse(Doc(MatterLive(Active2026)));

        var decision = policy.IsLive(Matter, MatterRow(status: status, type: type, opened: null, withDate: withDateKey));

        decision.Should().Be(new LiveDecision(false, "active-2026", predicate, reason), because);
    }

    [Fact]
    public void IsLive_AMissingCode_FailsBothInAndNotIn()
    {
        var notIn = ImportTriggerPolicy.Parse(Doc(MatterLive(NotWatch)));
        var isIn = ImportTriggerPolicy.Parse(Doc(MatterLive("{'name':'lit','when':[{'code':'sprk_mattertype','in':['LIT']}]}")));
        var noCode = RowFacts.Create(Matter, Catalog, "1", null, null, false);
        var nullCode = MatterRow(type: null, opened: D("2026-03-01"));

        foreach (var row in new[] { noCode, nullCode })
        {
            notIn.IsLive(Matter, row).Should().Be(new LiveDecision(false, "not-watch", "code sprk_mattertype notIn", "missing sprk_mattertype"));
            isIn.IsLive(Matter, row).Should().Be(new LiveDecision(false, "lit", "code sprk_mattertype in", "missing sprk_mattertype"));
        }

        isIn.IsLive(Matter, MatterRow(type: "CORP")).Reason.Should().Be("sprk_mattertype not in list");
        notIn.IsLive(Matter, MatterRow(type: "WATCH")).Reason.Should().Be("sprk_mattertype in excluded list");
    }

    [Fact]
    public void IsLive_ATableWithNoLiveRule_IsBaselinedByDefault()
    {
        var columnsOnly = ImportTriggerPolicy.Parse(Doc("'sprk_matter':{'dontMonitorWhen':[]}"));
        var unnamed = ImportTriggerPolicy.Parse(Doc(MatterLive(Active2026)));

        columnsOnly.IsLive(Matter, MatterRow(opened: D("2026-03-01"))).Should().Be(new LiveDecision(false, "default", null, "no live rule for the table"));
        unnamed.IsLive(Event, new RowFacts(null, new Dictionary<string, string?>(), new Dictionary<string, DateOnly?>(), false))
            .Rule.Should().Be(LiveDecision.DefaultRule);
    }

    [Fact]
    public void IsLive_AnEmptyConjunction_AlwaysHolds()
    {
        var policy = ImportTriggerPolicy.Parse(Doc(MatterLive("{'name':'every-row','when':[]}")));

        policy.IsLive(Matter, RowFacts.Create(Matter, Catalog, null, null, null, false)).Should().Be(new LiveDecision(true, "every-row", null, null));
    }

    // ── Unknown facts: refused when built, and when decided on ──────────────────────────────────────────────────

    [Fact]
    public void RowFactsCreate_RefusesAKeyTheCatalogDoesNotHoldForTheTable()
    {
        // The seeding proof (task 040 step 4) targets this check: a silently ignored key would baseline or release rows on a
        // misspelt column.
        var act = () => RowFacts.Create(Matter, Catalog, "1",
            new Dictionary<string, string?> { ["sprk_matertype"] = "LIT" }, null, false);

        act.Should().Throw<TriggerPolicyException>()
            .Which.Errors.Should().ContainSingle(e => e.Code == TriggerPolicyValidator.UnknownFactCode && e.Column == "sprk_matertype" && e.Table == Matter);
    }

    [Fact]
    public void RowFactsCreate_ComparesKeysOrdinally_AndRefusesWrongKindsAndAStatusWithoutAStatusColumn()
    {
        var caseVariant = () => RowFacts.Create(Matter, Catalog, null, null,
            new Dictionary<string, DateOnly?> { ["SPRK_OPENDATE"] = D("2026-01-01") }, false);
        var wrongKind = () => RowFacts.Create(Matter, Catalog, null,
            new Dictionary<string, string?> { ["sprk_opendate"] = "x" }, null, false);
        var statusWithoutColumn = () => RowFacts.Create(Memo, Catalog, "1", null, null, false);
        var unknownTable = () => RowFacts.Create("sprk_unknown", Catalog, null, new Dictionary<string, string?> { ["a"] = "b" }, null, false);

        caseVariant.Should().Throw<TriggerPolicyException>().Which.Code.Should().Be(TriggerPolicyValidator.UnknownFactCode);
        wrongKind.Should().Throw<TriggerPolicyException>().Which.Code.Should().Be(TriggerPolicyValidator.WrongKindCode);
        statusWithoutColumn.Should().Throw<TriggerPolicyException>().Which.Code.Should().Be(TriggerPolicyValidator.UnknownFactCode);
        unknownTable.Should().Throw<TriggerPolicyException>().Which.Code.Should().Be(TriggerPolicyValidator.UnknownFactCode);
    }

    [Fact]
    public void IsLive_AndTheStamp_RefuseFactsBuiltByHandWithAnUnknownKey()
    {
        var policy = ImportTriggerPolicy.Parse(Doc(MatterLive(Active2026)));
        var byHand = new RowFacts("1", new Dictionary<string, string?>(),
            new Dictionary<string, DateOnly?> { ["sprk_closedate"] = D("2026-03-01") }, false);

        policy.Invoking(p => p.IsLive(Matter, byHand)).Should().Throw<TriggerPolicyException>()
            .Which.Code.Should().Be(TriggerPolicyValidator.UnknownFactCode);
        policy.Invoking(p => p.DecideDontMonitorStamp(Matter, byHand)).Should().Throw<TriggerPolicyException>()
            .Which.Code.Should().Be(TriggerPolicyValidator.UnknownFactCode);

        // A flagged row is refused too: the key check comes before the Don't Monitor answer.
        policy.Invoking(p => p.IsLive(Matter, byHand with { DontMonitor = true })).Should().Throw<TriggerPolicyException>();
    }

    // ── The Don't Monitor stamp ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void DecideDontMonitorStamp_NamesTheFirstHoldingRule_OrNoStamp()
    {
        var policy = ImportTriggerPolicy.Parse(Doc(
            "'sprk_matter':{'dontMonitorWhen':[{'name':'closed','when':[{'statusIn':['2']}]},{'name':'watch','when':[{'code':'sprk_mattertype','in':['WATCH']}]}]}"));

        policy.DecideDontMonitorStamp(Matter, MatterRow(status: "2", type: "WATCH")).Should().Be(new StampDecision(true, "closed"));
        policy.DecideDontMonitorStamp(Matter, MatterRow(status: "1", type: "WATCH")).Should().Be(new StampDecision(true, "watch"));
        policy.DecideDontMonitorStamp(Matter, MatterRow(status: "1", type: "LIT")).Should().Be(StampDecision.NoStamp);
        policy.DecideDontMonitorStamp(Matter, MatterRow(status: null, type: null)).Should().Be(StampDecision.NoStamp);
        policy.DecideDontMonitorStamp(Event, new RowFacts(null, new Dictionary<string, string?>(), new Dictionary<string, DateOnly?>(), false))
            .Should().Be(StampDecision.NoStamp);
    }

    [Fact]
    public void OpenFutureDoLaneLive_DefaultsTrue_AndIsKeptWhenFalse()
    {
        var policy = ImportTriggerPolicy.Parse(Doc("'sprk_matter':{'openFutureDoLaneLive':false}"));
        var defaulted = ImportTriggerPolicy.Parse(Doc("'sprk_matter':{}"));

        policy.OpenFutureDoLaneLive(Matter).Should().BeFalse();
        defaulted.OpenFutureDoLaneLive(Matter).Should().BeTrue();
        defaulted.OpenFutureDoLaneLive("sprk_unnamed").Should().BeTrue();
        defaulted.ToCanonicalJson().Should().Contain("\"openFutureDoLaneLive\":true");
    }

    // ── The validator ────────────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string, string, string> InvalidDocuments() => new()
    {
        { "relative: today", Doc(MatterLive("{'name':'r','when':[{'date':'sprk_opendate','onOrAfter':'today'}]}")), TriggerPolicyValidator.RelativeDateCode },
        { "relative: offset", Doc(MatterLive("{'name':'r','when':[{'date':'sprk_opendate','onOrAfter':'-30d'}]}")), TriggerPolicyValidator.RelativeDateCode },
        { "relative: duration", Doc(MatterLive("{'name':'r','when':[{'date':'sprk_opendate','onOrAfter':'P30D'}]}")), TriggerPolicyValidator.RelativeDateCode },
        { "date: slashes", Doc(MatterLive("{'name':'r','when':[{'date':'sprk_opendate','onOrAfter':'2026/01/01'}]}")), TriggerPolicyValidator.InvalidDateCode },
        { "date: no padding", Doc(MatterLive("{'name':'r','when':[{'date':'sprk_opendate','onOrAfter':'2026-1-1'}]}")), TriggerPolicyValidator.InvalidDateCode },
        { "date: with time", Doc(MatterLive("{'name':'r','when':[{'date':'sprk_opendate','onOrAfter':'2026-01-01T00:00:00'}]}")), TriggerPolicyValidator.InvalidDateCode },
        { "date: number", Doc(MatterLive("{'name':'r','when':[{'date':'sprk_opendate','onOrAfter':20260101}]}")), TriggerPolicyValidator.InvalidDateCode },
        { "date on a code column", Doc(MatterLive("{'name':'r','when':[{'date':'sprk_mattertype','onOrAfter':'2026-01-01'}]}")), TriggerPolicyValidator.WrongKindCode },
        { "code on a date column", Doc(MatterLive("{'name':'r','when':[{'code':'sprk_opendate','in':['A']}]}")), TriggerPolicyValidator.WrongKindCode },
        { "empty in", Doc(MatterLive("{'name':'r','when':[{'code':'sprk_mattertype','in':[]}]}")), TriggerPolicyValidator.EmptyListCode },
        { "empty notIn", Doc(MatterLive("{'name':'r','when':[{'code':'sprk_mattertype','notIn':[]}]}")), TriggerPolicyValidator.EmptyListCode },
        { "empty statusIn", Doc(MatterLive("{'name':'r','when':[{'statusIn':[]}]}")), TriggerPolicyValidator.EmptyListCode },
        { "duplicate rule", Doc(MatterLive(Active2026 + "," + Active2026)), TriggerPolicyValidator.DuplicateRuleCode },
        { "duplicate across lists", Doc("'sprk_matter':{'liveWhen':[" + Active2026 + "],'dontMonitorWhen':[{'name':'active-2026','when':[]}]}"), TriggerPolicyValidator.DuplicateRuleCode },
        { "unknown root property", Doc(MatterLive(Active2026), extraRoot: ",'preset':'delta'"), TriggerPolicyValidator.UnknownPropertyCode },
        { "unknown predicate property", Doc(MatterLive("{'name':'r','when':[{'statusIn':['1'],'today':true}]}")), TriggerPolicyValidator.UnknownPropertyCode },
        { "default not baseline", J("{'schemaVersion':1,'default':'live','columns':{" + MatterColumns + "},'tables':{}}"), TriggerPolicyValidator.InvalidDefaultCode },
        { "schema version 2", J("{'schemaVersion':2,'default':'baseline','columns':{" + MatterColumns + "},'tables':{}}"), TriggerPolicyValidator.UnsupportedSchemaVersionCode },
        { "missing tables", J("{'schemaVersion':1,'default':'baseline','columns':{" + MatterColumns + "}}"), TriggerPolicyValidator.MissingPropertyCode },
        { "duplicate property", J("{'schemaVersion':1,'default':'baseline','default':'baseline','columns':{" + MatterColumns + "},'tables':{}}"), TriggerPolicyValidator.DuplicatePropertyCode },
        { "unknown table", Doc("'sprk_matters':{}"), TriggerPolicyValidator.UnknownColumnCode },
        { "unknown column", Doc(MatterLive("{'name':'r','when':[{'code':'sprk_kind','in':['A']}]}")), TriggerPolicyValidator.UnknownColumnCode },
        { "column not in catalog", Doc("", columns: "'sprk_matter':{'sprk_matterstatus':'status','sprk_extra':'code'}"), TriggerPolicyValidator.UnknownColumnCode },
        { "table not in catalog", Doc("", columns: "'sprk_other':{'sprk_a':'code'}"), TriggerPolicyValidator.UnknownColumnCode },
        { "kind disagrees with catalog", Doc("", columns: "'sprk_matter':{'sprk_mattertype':'date'}"), TriggerPolicyValidator.WrongKindCode },
        { "two status columns", Doc("", columns: "'sprk_matter':{'sprk_matterstatus':'status','sprk_mattertype':'status'}"), TriggerPolicyValidator.MultipleStatusColumnsCode },
        { "statusIn without a status column", Doc("'sprk_memo':{'liveWhen':[{'name':'r','when':[{'statusIn':['1']}]}]}", columns: "'sprk_memo':{'sprk_memodate':'date'}"), TriggerPolicyValidator.NoStatusColumnCode },
        { "code with in and notIn", Doc(MatterLive("{'name':'r','when':[{'code':'sprk_mattertype','in':['A'],'notIn':['B']}]}")), TriggerPolicyValidator.InvalidPredicateCode },
        { "reserved rule name", Doc(MatterLive("{'name':'Default','when':[]}")), TriggerPolicyValidator.InvalidRuleNameCode },
        { "reserved rule name Don't Monitor", Doc(MatterLive("{'name':'Don\\u0027t Monitor','when':[]}")), TriggerPolicyValidator.InvalidRuleNameCode },
        { "padded rule name", Doc(MatterLive("{'name':' r','when':[]}")), TriggerPolicyValidator.InvalidRuleNameCode },
        { "unknown kind", Doc("", columns: "'sprk_matter':{'sprk_mattertype':'text'}"), TriggerPolicyValidator.InvalidValueCode },
        { "padded code", Doc(MatterLive("{'name':'r','when':[{'code':'sprk_mattertype','in':['LIT ']}]}")), TriggerPolicyValidator.InvalidValueCode },
        { "reserved rule name, typographic apostrophe", Doc(MatterLive("{'name':'Don\\u2019t Monitor','when':[]}")), TriggerPolicyValidator.InvalidRuleNameCode },
        { "lone surrogate in a code", Doc(MatterLive("{'name':'r','when':[{'statusIn':['\\ud800']}]}")), TriggerPolicyValidator.InvalidJsonCode },
        { "lone surrogate in a property name", Doc(MatterLive(Active2026), extraRoot: ",'\\ud800':1"), TriggerPolicyValidator.InvalidJsonCode },
        { "not JSON", "{'schemaVersion':1", TriggerPolicyValidator.InvalidJsonCode },
        { "comments", Doc(MatterLive(Active2026)).Replace("{\"schemaVersion\"", "{/*c*/\"schemaVersion\"", StringComparison.Ordinal), TriggerPolicyValidator.InvalidJsonCode },
        { "over 64,000 characters", Doc(MatterLive(Active2026)) + new string(' ', ImportTriggerPolicy.MaxLength), TriggerPolicyValidator.TooLargeCode },
    };

    [Theory]
    [MemberData(nameof(InvalidDocuments))]
    public void Validate_RefusesEachProblemWithItsOwnStableCode(string because, string json, string code)
    {
        var result = TriggerPolicyValidator.Validate(json, Catalog);

        result.IsValid.Should().BeFalse(because);
        result.Policy.Should().BeNull(because);
        result.Errors.Select(e => e.Code).Should().Contain(code, because);
    }

    /// <summary>Only the four tables whose rows a load may stamp take a Don't Monitor rule. A stored policy is read as it was approved; the
    /// bulk writer refuses such a request itself.</summary>
    [Theory]
    [InlineData(Matter, "'sprk_mattertype':'code'", true)]
    [InlineData(Event, "'sprk_eventstatus':'status'", true)]
    [InlineData(Memo, "'sprk_memodate':'date'", false)]
    public void Validate_ADontMonitorRule_NeedsATableThatTakesTheStamp(string table, string columns, bool valid)
    {
        var json = Doc($"'{table}':{{'dontMonitorWhen':[{{'name':'r','when':[]}}]}}", columns: $"'{table}':{{{columns}}}");

        var errors = TriggerPolicyValidator.Validate(json, Catalog).Errors;

        errors.Select(e => (e.Code, e.Table)).Should().Equal(valid ? [] : [(TriggerPolicyValidator.UnknownFlagTableCode, table)]);
        TriggerPolicyValidator.UnknownFlagTableCode.Should().Be("trigger-policy-unknown-flag-table");
        TriggerPolicyValidator.Validate(Doc($"'{table}':{{'dontMonitorWhen':[]}}", columns: $"'{table}':{{{columns}}}"), Catalog).IsValid.Should().BeTrue();
        ImportTriggerPolicy.Parse(json).Tables[table].DontMonitorWhen.Should().ContainSingle();
    }

    [Fact]
    public void Validate_ReportsEveryErrorTogether_NamingTablesRulesAndColumnsButNoValues()
    {
        var json = Doc(MatterLive(
            "{'name':'a','when':[{'date':'sprk_opendate','onOrAfter':'today'}]}," +
            "{'name':'b','when':[{'code':'sprk_mattertype','in':[]}]}," +
            "{'name':'a','when':[{'statusIn':['SECRET-STATUS']}],'extra':1}"));

        var result = TriggerPolicyValidator.Validate(json, Catalog);

        result.Errors.Select(e => e.Code).Should().BeEquivalentTo(
            TriggerPolicyValidator.RelativeDateCode,
            TriggerPolicyValidator.EmptyListCode,
            TriggerPolicyValidator.UnknownPropertyCode,
            TriggerPolicyValidator.DuplicateRuleCode);
        result.Errors.Should().AllSatisfy(e => e.Table.Should().Be(Matter));
        result.Errors.Single(e => e.Code == TriggerPolicyValidator.RelativeDateCode).Should().Match<TriggerPolicyError>(e => e.Rule == "a" && e.Column == "sprk_opendate");
        result.Errors.Should().AllSatisfy(e => e.Message.Should().NotContain("today").And.NotContain("SECRET-STATUS"));
    }

    [Fact]
    public void Parse_UsesTheDocumentsOwnColumns_AndThrowsWithEveryError()
    {
        var act = () => ImportTriggerPolicy.Parse(Doc(MatterLive("{'name':'r','when':[{'code':'sprk_kind','in':[]}]}")));

        act.Should().Throw<TriggerPolicyException>()
            .Which.Errors.Select(e => e.Code).Should().BeEquivalentTo(TriggerPolicyValidator.UnknownColumnCode, TriggerPolicyValidator.EmptyListCode);
    }

    [Fact]
    public void Validate_AcceptsAValidDocument_AndItsCanonicalFormRoundTrips()
    {
        var result = TriggerPolicyValidator.Validate(Doc(MatterLive(Active2026 + "," + NotWatch)), Catalog);

        result.IsValid.Should().BeTrue();
        result.Errors.Should().BeEmpty();
        var canonical = result.Policy!.ToCanonicalJson();
        ImportTriggerPolicy.Parse(canonical).ToCanonicalJson().Should().Be(canonical);
        canonical.Should().StartWith("{\"columns\":{\"sprk_matter\":{\"sprk_matterstatus\":\"status\",\"sprk_mattertype\":\"code\",\"sprk_opendate\":\"date\"}},\"default\":\"baseline\",\"schemaVersion\":1,\"tables\":");
    }

    // ── The hash ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Hash_IsStableUnderKeyOrderAndWhitespace()
    {
        var compact = ImportTriggerPolicy.Parse(Doc(MatterLive(Active2026 + "," + NotWatch)));
        var reordered = ImportTriggerPolicy.Parse(J("""
            {
              'tables': { 'sprk_matter': { 'openFutureDoLaneLive': true, 'liveWhen': [
                { 'when': [ { 'statusIn': [ '1' ] }, { 'onOrAfter': '2026-01-01', 'date': 'sprk_opendate' } ], 'name': 'active-2026' },
                { 'when': [ { 'notIn': [ 'WATCH' ], 'code': 'sprk_mattertype' } ], 'name': 'not-watch' } ] } },
              'schemaVersion': 1,
              'columns': { 'sprk_matter': { 'sprk_opendate': 'date', 'sprk_mattertype': 'code', 'sprk_matterstatus': 'status' } },
              'default': 'baseline'
            }
            """));

        reordered.Hash.Should().Be(compact.Hash);
        reordered.ToCanonicalJson().Should().Be(compact.ToCanonicalJson());
        compact.Hash.Should().MatchRegex("^[0-9a-f]{64}$");
        compact.Hash.Should().Be(ImportTriggerPolicy.HashOfCanonicalJson(compact.ToCanonicalJson()));
        ImportBatchStateMachine.PolicyHashOf(compact.ToCanonicalJson()).Should().Be(compact.Hash);
    }

    [Theory]
    [InlineData("one cutoff", Active2026 + "," + NotWatch, "{'name':'active-2026','when':[{'statusIn':['1']},{'date':'sprk_opendate','onOrAfter':'2026-01-02'}]}," + NotWatch)]
    [InlineData("one code", Active2026 + "," + NotWatch, Active2026 + ",{'name':'not-watch','when':[{'code':'sprk_mattertype','notIn':['WATCH2']}]}")]
    [InlineData("rule order", Active2026 + "," + NotWatch, NotWatch + "," + Active2026)]
    [InlineData("predicate order", Active2026, "{'name':'active-2026','when':[{'date':'sprk_opendate','onOrAfter':'2026-01-01'},{'statusIn':['1']}]}")]
    public void Hash_ChangesWithACutoffACodeOrTheOrder(string because, string rules, string changed)
    {
        ImportTriggerPolicy.Parse(Doc(MatterLive(changed))).Hash
            .Should().NotBe(ImportTriggerPolicy.Parse(Doc(MatterLive(rules))).Hash, because);
    }

    [Fact]
    public void ParseApproved_RefusesAPolicyThatIsNotTheApprovedOne()
    {
        var canonical = ImportTriggerPolicy.Parse(Doc(MatterLive(Active2026))).ToCanonicalJson();
        var hash = ImportTriggerPolicy.HashOfCanonicalJson(canonical);
        var other = ImportTriggerPolicy.Parse(Doc(MatterLive(NotWatch))).Hash;

        ImportTriggerPolicy.ParseApproved(canonical, hash.ToUpperInvariant()).Hash.Should().Be(hash);
        foreach (var approved in new[] { other, null, "", "  " })
        {
            var act = () => ImportTriggerPolicy.ParseApproved(canonical, approved);
            act.Should().Throw<TriggerPolicyException>().Which.Code.Should().Be(TriggerPolicyValidator.HashMismatchCode);
        }
    }

    // ── Determinism under other cultures ─────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("tr-TR")]
    [InlineData("th-TH")]
    public void Decisions_AndTheHash_DoNotDependOnTheCurrentCulture(string cultureName)
    {
        var json = Doc(MatterLive(Active2026 + ",{'name':'title','when':[{'code':'sprk_mattertype','in':['title']}]}"));
        var rows = new[]
        {
            MatterRow(opened: D("2026-03-01")),
            MatterRow(opened: D("2025-12-31"), type: "title"),
            MatterRow(opened: D("2025-12-31"), type: "TITLE"),
            MatterRow(opened: D("2025-12-31"), type: "tıtle"),
            MatterRow(status: "I", opened: D("2026-03-01")),
        };

        static (string Hash, LiveDecision[] Decisions) Run(string json, RowFacts[] rows)
        {
            var policy = ImportTriggerPolicy.Parse(json);
            return (policy.Hash, rows.Select(r => policy.IsLive(Matter, r)).ToArray());
        }

        var expected = Run(json, rows);
        var (culture, uiCulture) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo(cultureName);
            var actual = Run(json, rows);

            actual.Hash.Should().Be(expected.Hash);
            actual.Decisions.Should().Equal(expected.Decisions);
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, uiCulture);
        }

        expected.Decisions.Select(d => d.IsLive).Should().Equal(true, true, false, false, false);
        expected.Decisions[0].Rule.Should().Be("active-2026");
    }

    // ── Presets ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void InitialImport_StampsInactive_BaselinesActiveBeforeTheCutoff_AndMakesActiveAfterItLive()
    {
        var policy = TriggerPolicyPresets.InitialImport(D("2026-01-01"), Catalog);

        var inactive = MatterRow(status: "2", opened: D("2026-03-01"));
        var activeBefore = MatterRow(status: "1", opened: D("2025-06-01"));
        var activeAfter = MatterRow(status: "1", opened: D("2026-03-01"));

        policy.DecideDontMonitorStamp(Matter, inactive).Should().Be(new StampDecision(true, TriggerPolicyPresets.InactiveStatusRule));
        policy.IsLive(Matter, inactive).IsLive.Should().BeFalse();

        policy.DecideDontMonitorStamp(Matter, activeBefore).Should().Be(StampDecision.NoStamp);
        policy.IsLive(Matter, activeBefore).Should().Be(new LiveDecision(
            false, TriggerPolicyPresets.ActiveFromCutoffRule, "date sprk_opendate onOrAfter 2026-01-01", "sprk_opendate before 2026-01-01"));

        policy.DecideDontMonitorStamp(Matter, activeAfter).Should().Be(StampDecision.NoStamp);
        policy.IsLive(Matter, activeAfter).Should().Be(new LiveDecision(true, TriggerPolicyPresets.ActiveFromCutoffRule, null, null));

        policy.DecideDontMonitorStamp(Event, RowFacts.Create(Event, Catalog, "30", null, null, false)).Stamp.Should().BeTrue();
        policy.OpenFutureDoLaneLive(Matter).Should().BeTrue();
    }

    [Fact]
    public void InitialImport_StampsNoRowOfATableThatNeverTakesTheStamp()
    {
        var policy = TriggerPolicyPresets.InitialImport(D("2026-01-01"), new InvoiceCatalog());

        policy.Tables["sprk_invoice"].DontMonitorWhen.Should().BeEmpty();
        policy.Tables["sprk_invoice"].LiveWhen.Should().ContainSingle("its inactive rows are baselined");
    }

    private sealed class InvoiceCatalog : ITriggerPolicyColumnCatalog
    {
        public IEnumerable<string> Tables => ["sprk_invoice"];

        public IReadOnlyDictionary<string, TriggerPolicyColumnKind>? ColumnsOf(string table) => new Dictionary<string, TriggerPolicyColumnKind>
        {
            ["statuscode"] = TriggerPolicyColumnKind.Status,
            ["sprk_invoicedate"] = TriggerPolicyColumnKind.Date,
        };

        public TriggerPolicyPresetDefaults? PresetDefaults(string table) => new(["1"], ["2"], "sprk_invoicedate");
    }

    [Fact]
    public void InitialImport_GivesATableWithoutDefaultsNoRule_SoItsRowsAreBaselined()
    {
        var policy = TriggerPolicyPresets.InitialImport(D("2026-01-01"), Catalog);
        var memo = RowFacts.Create(Memo, Catalog, null, null, new Dictionary<string, DateOnly?> { ["sprk_memodate"] = D("2026-03-01") }, false);

        policy.IsLive(Memo, memo).Rule.Should().Be(LiveDecision.DefaultRule);
        policy.DecideDontMonitorStamp(Memo, memo).Should().Be(StampDecision.NoStamp);
    }

    [Fact]
    public void Delta_MakesEveryRowLive_AndStampsNothing()
    {
        var policy = TriggerPolicyPresets.Delta(Catalog);

        foreach (var (table, row) in new[]
        {
            (Matter, MatterRow(status: "2", opened: D("1999-01-01"))),
            (Matter, RowFacts.Create(Matter, Catalog, null, null, null, false)),
            (Event, RowFacts.Create(Event, Catalog, "30", null, null, false)),
            (Memo, RowFacts.Create(Memo, Catalog, null, null, null, false)),
        })
        {
            policy.IsLive(table, row).Should().Be(new LiveDecision(true, TriggerPolicyPresets.EveryRowRule, null, null));
            policy.DecideDontMonitorStamp(table, row).Should().Be(StampDecision.NoStamp);
        }
    }

    [Fact]
    public void Presets_AreFullyExpanded_AndValidateCleanAgainstTheCatalogThatBuiltThem()
    {
        foreach (var policy in new[] { TriggerPolicyPresets.InitialImport(D("2026-01-01"), Catalog), TriggerPolicyPresets.Delta(Catalog) })
        {
            var canonical = policy.ToCanonicalJson();
            TriggerPolicyValidator.Validate(canonical, Catalog).IsValid.Should().BeTrue();
            canonical.Should().NotContain("preset");
            policy.Tables.Keys.Should().Equal(Event, Matter, Memo);
        }
    }

    [Fact]
    public void InitialImport_RefusesDefaultsThatDoNotFitTheCatalog()
    {
        var act = () => TriggerPolicyPresets.InitialImport(
            D("2026-01-01"), new TestCatalog(new TriggerPolicyPresetDefaults(["1"], ["2"], "sprk_mattertype")));

        act.Should().Throw<TriggerPolicyException>().Which.Code.Should().Be(TriggerPolicyValidator.WrongKindCode);
    }

    [Theory]
    [InlineData("active codes, no record date column", new[] { "1" }, null)]
    [InlineData("record date column, no active codes", new string[0], "sprk_opendate")]
    public void InitialImport_WithOnlyPartOfTheLiveDefaults_GivesNoLiveRule(string because, string[] activeCodes, string? dateColumn)
    {
        // Review finding (F4): status alone would make every active historical row live, a date alone every recent inactive row.
        var catalog = new TestCatalog(new TriggerPolicyPresetDefaults(activeCodes, ["2"], dateColumn));
        var policy = TriggerPolicyPresets.InitialImport(D("2026-01-01"), catalog);

        foreach (var row in new[] { MatterRow(status: "1", opened: D("1999-01-01")), MatterRow(status: "3", opened: D("2026-03-01")) })
        {
            policy.IsLive(Matter, row).Rule.Should().Be(LiveDecision.DefaultRule, because);
        }

        policy.DecideDontMonitorStamp(Matter, MatterRow(status: "2")).Should().Be(new StampDecision(true, TriggerPolicyPresets.InactiveStatusRule), because);
    }

    // ── Review fixes ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void ACatalogThatIgnoresCase_NeverMakesAnotherSpellingOfATableKnown()
    {
        // Review finding (F1): the table name is checked ordinally, whatever the catalog's own comparer.
        var ignoreCase = new TestCatalog(ignoreCase: true);
        var upper = Doc("'SPRK_MATTER':{'liveWhen':[{'name':'r','when':[]}]}", columns: "'SPRK_MATTER':{'sprk_mattertype':'code'}");

        TriggerPolicyValidator.Validate(upper, ignoreCase).Errors.Select(e => e.Code).Should().Contain(TriggerPolicyValidator.UnknownColumnCode);
        var act = () => RowFacts.Create("SPRK_MATTER", ignoreCase, null, new Dictionary<string, string?> { ["sprk_mattertype"] = "LIT" }, null, false);
        act.Should().Throw<TriggerPolicyException>().Which.Code.Should().Be(TriggerPolicyValidator.UnknownFactCode);

        // Must not fire: the exact name still works against the same catalog.
        TriggerPolicyValidator.Validate(Doc(MatterLive(Active2026)), ignoreCase).IsValid.Should().BeTrue();
    }

    [Fact]
    public void CanonicalText_AndHash_ArePinned()
    {
        // A golden value: a change to System.Text.Json's escaping would fail every approved batch closed (ParseApproved
        // re-canonicalises), so it must show here first. Non-ASCII, '+' and '<' are escaped as \uXXXX, upper-case hex.
        var policy = ImportTriggerPolicy.Parse(Doc(MatterLive("{'name':'r','when':[{'code':'sprk_mattertype','in':['é+<']}]}")));

        policy.ToCanonicalJson().Should().Be(
            "{\"columns\":{\"sprk_matter\":{\"sprk_matterstatus\":\"status\",\"sprk_mattertype\":\"code\",\"sprk_opendate\":\"date\"}}," +
            "\"default\":\"baseline\",\"schemaVersion\":1,\"tables\":{\"sprk_matter\":{\"dontMonitorWhen\":[],\"liveWhen\":[{\"name\":\"r\"," +
            "\"when\":[{\"code\":\"sprk_mattertype\",\"in\":[\"\\u00E9\\u002B\\u003C\"]}]}],\"openFutureDoLaneLive\":true}}}");
        policy.Hash.Should().Be("2e83cd701885cf5e7adfc3af7050cb33a46da4156469e68a3ec5ac6d1b852761");
    }

    // ── codeColumns (task 045) ───────────────────────────────────────────────────────────────────────────────────

    private const string TypeSection = "'codeColumns':{'sprk_matter':{'sprk_mattertype':{'table':'sprk_mattertype_ref','column':'sprk_code'}}}";

    [Fact]
    public void CodeColumns_AreInTheCanonicalTextAndTheHash_WhichArePinned()
    {
        var without = ImportTriggerPolicy.Parse(Doc(MatterLive(NotWatch)));

        var policy = ImportTriggerPolicy.Parse(Doc(MatterLive(NotWatch), extraRoot: "," + TypeSection));

        policy.ToCanonicalJson().Should().Be(
            "{\"codeColumns\":{\"sprk_matter\":{\"sprk_mattertype\":{\"column\":\"sprk_code\",\"table\":\"sprk_mattertype_ref\"}}}," + without.ToCanonicalJson()[1..]);
        policy.Hash.Should().Be("3d4ffdfaa155373f6b24d1d5b7673fd800d39611caf63d37e652b6db34718044");
        ImportTriggerPolicy.ParseApproved(policy.ToCanonicalJson(), policy.Hash).ToCanonicalJson().Should().Be(policy.ToCanonicalJson());
        policy.CodeColumns.Should().Equal(("sprk_matter", "sprk_mattertype", new TriggerPolicyCodeColumn("sprk_mattertype_ref", "sprk_code")));
        policy.CodeColumnOf("sprk_matter", "sprk_mattertype").Should().Be(new TriggerPolicyCodeColumn("sprk_mattertype_ref", "sprk_code"));
        policy.CodeColumnOf("sprk_matter", "SPRK_MATTERTYPE").Should().BeNull();
        policy.CodeColumnOf("sprk_event", "sprk_mattertype").Should().BeNull();
    }

    /// <summary>Another place of the codes is another policy.</summary>
    [Theory]
    [InlineData("sprk_code", "sprk_name")]
    [InlineData("sprk_mattertype_ref", "sprk_othertype_ref")]
    public void CodeColumns_ChangeTheHash(string from, string to) =>
        ImportTriggerPolicy.Parse(Doc(MatterLive(NotWatch), extraRoot: "," + TypeSection.Replace(from, to, StringComparison.Ordinal))).Hash
            .Should().NotBe(ImportTriggerPolicy.Parse(Doc(MatterLive(NotWatch), extraRoot: "," + TypeSection)).Hash);

    [Theory]
    [InlineData("'sprk_event':{'sprk_mattertype':SOURCE}", TriggerPolicyValidator.UnknownColumnCode)] // a table that columns does not declare
    [InlineData("'sprk_matter':{'sprk_office':SOURCE}", TriggerPolicyValidator.UnknownColumnCode)]
    [InlineData("'sprk_matter':{'SPRK_MATTERTYPE':SOURCE}", TriggerPolicyValidator.UnknownColumnCode)]
    [InlineData("'sprk_matter':{'sprk_opendate':SOURCE}", TriggerPolicyValidator.WrongKindCode)]
    [InlineData("'sprk_matter':{'sprk_mattertype':SOURCE,'sprk_matterstatus':SOURCE}", TriggerPolicyValidator.CodeColumnNotTestedCode)]
    [InlineData("'sprk_matter':{'sprk_mattertype':SOURCE,'sprk_mattertype':SOURCE}", TriggerPolicyValidator.DuplicatePropertyCode)]
    [InlineData("'sprk_matter':{'sprk_mattertype':{'column':'sprk_code'}}", TriggerPolicyValidator.MissingPropertyCode)]
    [InlineData("'sprk_matter':{'sprk_mattertype':{'table':'sprk_mattertype_ref'}}", TriggerPolicyValidator.MissingPropertyCode)]
    [InlineData("'sprk_matter':{'sprk_mattertype':{'column':'sprk_code','table':'sprk_mattertype_ref','id':'x'}}", TriggerPolicyValidator.UnknownPropertyCode)]
    [InlineData("'sprk_matter':{'sprk_mattertype':{'column':'','table':'sprk_mattertype_ref'}}", TriggerPolicyValidator.InvalidValueCode)]
    [InlineData("'sprk_matter':{'sprk_mattertype':{'column':'Sprk_Code','table':'sprk_mattertype_ref'}}", TriggerPolicyValidator.InvalidValueCode)]
    [InlineData("'sprk_matter':{'sprk_mattertype':{'column':'sprk_code\\n','table':'sprk_mattertype_ref'}}", TriggerPolicyValidator.InvalidValueCode)]
    [InlineData("'sprk_matter':{'sprk_mattertype':{'column':'sprk_code','table':5}}", TriggerPolicyValidator.InvalidValueCode)]
    [InlineData("'sprk_matter':{'sprk_mattertype':'sprk_code'}", TriggerPolicyValidator.InvalidValueCode)]
    [InlineData("'sprk_matter':{}", TriggerPolicyValidator.InvalidValueCode)]
    [InlineData("'sprk_matter':[]", TriggerPolicyValidator.InvalidValueCode)]
    [InlineData("", TriggerPolicyValidator.InvalidValueCode)] // a policy that needs no section has none
    public void CodeColumns_ThatAreNotAsTheyShouldBe_AreRefused(string section, string code)
    {
        var json = Doc(MatterLive(NotWatch), extraRoot: ",'codeColumns':{"
            + section.Replace("SOURCE", "{'column':'sprk_code','table':'sprk_mattertype_ref'}", StringComparison.Ordinal).Replace('\'', '"') + "}");

        TriggerPolicyValidator.Validate(json, Catalog).Errors.Select(e => e.Code).Should().Equal(code);
        ((Action)(() => ImportTriggerPolicy.Parse(json))).Should().Throw<TriggerPolicyException>().Which.Code.Should().Be(code);
    }

    /// <summary><c>statusIn</c> tests the status column, and a Don't Monitor rule tests as a live rule does.</summary>
    [Fact]
    public void CodeColumns_MayNameTheStatusColumn_AndAColumnOfAStampRule()
    {
        var json = Doc(
            "'sprk_matter':{'liveWhen':[{'name':'s','when':[{'statusIn':['1']}]}],'dontMonitorWhen':[{'name':'t','when':[{'code':'sprk_mattertype','in':['A']}]}]}",
            extraRoot: ",'codeColumns':{'sprk_matter':{'sprk_mattertype':{'column':'a','table':'b'},'sprk_matterstatus':{'column':'c','table':'d'}}}");

        TriggerPolicyValidator.Validate(json, Catalog).Policy!.CodeColumns.Select(entry => entry.Column).Should().Equal("sprk_matterstatus", "sprk_mattertype");
    }

    /// <summary>The presets test no lookup, so what they give has no section.</summary>
    [Fact]
    public void ThePresets_HaveNoCodeColumns()
    {
        foreach (var policy in new[] { TriggerPolicyPresets.InitialImport(D("2026-01-01"), Catalog), TriggerPolicyPresets.Delta(Catalog) })
        {
            policy.CodeColumns.Should().BeEmpty();
            policy.ToCanonicalJson().Should().StartWith("{\"columns\":");
        }
    }
}
