using System.Globalization;
using System.Text.Json.Nodes;
using FluentAssertions;
using Spaarke.Rules.Migration.Assemble;
using Spaarke.Rules.Migration.Classify;
using Spaarke.Rules.Migration.Emit;
using Spaarke.Rules.Migration.Input;
using Spaarke.Rules.Migration.Taxonomy;
using Spaarke.Rules.Migration.Tests.Content;
using Spaarke.Rules.Migration.Tests.Support;
using Spaarke.Rules.Model;
using Xunit;

namespace Spaarke.Rules.Migration.Tests.Emit;

/// <summary>
/// Task 203: the full migration over invented legacy rows. Every emitted draft must pass <see cref="DraftValidation"/> (the core
/// validator against the emitted draft catalog), and every rule must be accounted for in the ledger.
/// </summary>
public class FullMigrationTests
{
    private const int ProcedureField = 7;
    private const int RelationshipField = 8;
    private const int ExpiryField = 9;
    private const int LocalFilingField = 10;
    private const int ParentCountryField = 11;
    private const string Germany = "4";
    private const string Japan = "5";
    private const string Euipo = "6";
    private const string China = "7";
    private const string DesignMatter = "2";
    private const string TrademarkMatter = "3";
    private const int ContainsOperator = 3;
    private const int ProvisionalField = 12;
    private const int PriorityElseFilingField = 13;
    private const string India = "8";
    private const string UnitedKingdom = "9";
    private const string Brazil = "3";
    private const string HongKong = "10";
    private const string Argentina = "11";
    private const string Tanzania = "12";
    private const string Epo = "2";
    private const string Aripo = "13";
    private const string Benelux = "14";
    private const string Estonia = "15";
    private const string Wipo = "16";
    private const int SubjectField = 14;

    private static readonly AssemblyOutput NoSpike = new(new SortedDictionary<string, string>(StringComparer.Ordinal), string.Empty, []);

    private static object Rule(int id, int ruleType, string trigger, string jurisdiction = "1", string matterType = "1", string? format = null, string subType = "") => new
    {
        ID = id,
        Activity = "Rule " + id,
        RuleType = ruleType,
        MatterType = matterType,
        Stage = 1,
        Jurisdiction = jurisdiction,
        SubType = subType,
        TriggerdBy = trigger,
        ConditionFormat = format,
        TriggerCriteria = 2,
        CalcCode = (string?)null,
        Active = 1,
        Notes = (string?)null,
        Reference = (string?)null,
        ReferenceLink = (string?)null,
        versionNotes = (string?)null,
    };

    /// <summary>The default fixture plus the fields, countries and matter types these tests use.</summary>
    private static LegacyFixture Fixture()
    {
        var fixture = new LegacyFixture();
        fixture.Write(AllowedTables.FieldMapping, new object[]
        {
            new { ID = 1, IPFolioObjectName = "IPRight", IPFolioFieldName = "Filing Date" },
            new { ID = 2, IPFolioObjectName = "Task/Action", IPFolioFieldName = "Base Date" },
            new { ID = 3, IPFolioObjectName = "Task/Action", IPFolioFieldName = "Due Date" },
            new { ID = 4, IPFolioObjectName = "Task/Action", IPFolioFieldName = "Final Due Date" },
            new { ID = 5, IPFolioObjectName = "Action", IPFolioFieldName = "Action Type" },
            new { ID = 6, IPFolioObjectName = "Document", IPFolioFieldName = "Document Code" },
            new { ID = ProcedureField, IPFolioObjectName = "IPRight", IPFolioFieldName = "Procedure" },
            new { ID = RelationshipField, IPFolioObjectName = "IPRight", IPFolioFieldName = "Relationship to Parent" },
            new { ID = ExpiryField, IPFolioObjectName = "IPRight", IPFolioFieldName = "Standard Expiration Date" },
            new { ID = LocalFilingField, IPFolioObjectName = "IPRight", IPFolioFieldName = "Local Filing Date" },
            new { ID = ParentCountryField, IPFolioObjectName = "IPRight", IPFolioFieldName = "Parent Country Code" },
            new { ID = ProvisionalField, IPFolioObjectName = "IPRight", IPFolioFieldName = "Provisional" },
            new { ID = PriorityElseFilingField, IPFolioObjectName = "IPRight", IPFolioFieldName = "Priority Else Filing Date" },
            new { ID = SubjectField, IPFolioObjectName = "Task/Action", IPFolioFieldName = "Subject" },
        });
        fixture.Write(AllowedTables.CountryMaster, new object[]
        {
            new { Id = 1, Name = "United States", Abbreviation = "US" },
            new { Id = 2, Name = "European Patent Office", Abbreviation = "EP" },
            new { Id = 3, Name = "Brazil", Abbreviation = "BR" },
            new { Id = 4, Name = "Germany", Abbreviation = "DE" },
            new { Id = 5, Name = "Japan", Abbreviation = "JP" },
            new { Id = 6, Name = "European Union Intellectual Property Office", Abbreviation = "EM" },
            new { Id = 7, Name = "China", Abbreviation = "CN" },
            new { Id = 8, Name = "India", Abbreviation = "IN" },
            new { Id = 9, Name = "United Kingdom", Abbreviation = "GB" },
            new { Id = 10, Name = "Hong Kong", Abbreviation = "HK" },
            new { Id = 11, Name = "Argentina", Abbreviation = "AR" },
            new { Id = 12, Name = "Tanzania", Abbreviation = "TZ" },
            new { Id = 13, Name = "African Regional Intellectual Property Organization", Abbreviation = "AP" },
            new { Id = 14, Name = "Benelux", Abbreviation = "BX" },
            new { Id = 15, Name = "Estonia", Abbreviation = "EE" },
            new { Id = 16, Name = "World Intellectual Property Organization", Abbreviation = "WO" },
        });
        fixture.Write(AllowedTables.MatterTypeMaster, new object[]
        {
            new { ID = 1, MaterType = "Patent" },
            new { ID = 2, MaterType = "Design" },
            new { ID = 3, MaterType = "Trademark" },
            new { ID = 6, MaterType = "Special Proceeding" },
        });
        fixture.Write(AllowedTables.SubTypeMaster, new object[] { new { ID = 1, SubType = "Original" }, new { ID = 2, SubType = "National/Regional Phase" } });
        fixture.Write(AllowedTables.Operators, new object[] { new { ID = 1, Operator = "EqualTo" }, new { ID = 2, Operator = "NotEqualTo" }, new { ID = ContainsOperator, Operator = "Contains" } });
        return fixture;
    }

    /// <summary>
    /// An IP-TASK: when the local filing date is set (and the extra conditions hold), a Task due 2 months after the local filing date.
    /// </summary>
    private static (object[] Rules, object[] Conditions, object[] Outcomes) LocalFilingTask(int id, string jurisdiction, string? format = null, params (int Field, string? Value)[] extra)
    {
        var conditions = new List<object> { LegacyFixture.Condition(id * 10, id, LocalFilingField, null, op: 2) };
        conditions.AddRange(extra.Select((c, i) => LegacyFixture.Condition(id * 10 + i + 1, id, c.Field, c.Value)));
        return (
            [Rule(id, 2, "1", jurisdiction, format: format)],
            conditions.ToArray(),
            [
                LegacyFixture.Outcome(id * 10, id, 2, "Request Examination " + id),
                LegacyFixture.Outcome(id * 10 + 1, id, 2, "Request Examination " + id, field: 3, value: "2", valueType: 1, baseField: LocalFilingField, baseFieldValueType: 8),
            ]);
    }

    private static IEnumerable<string> Strings(JsonNode? array) => array!.AsArray().Select(n => n!.GetValue<string>());

    private static JsonNode TestOn(JsonNode rule, string attr) =>
        rule["match"]!["tests"]!.AsArray().Single(t => t!["attr"]!.GetValue<string>() == attr)!;

    /// <summary>A rule answering the Action "Office Letter Received" within 3 months of the filing date, with extra conditions.</summary>
    private static (object[] Rules, object[] Conditions, object[] Outcomes) ActTask(int id, string jurisdiction = "1", string matterType = "1", string? format = null, params (int Field, string? Value)[] extra)
    {
        var conditions = new List<object> { LegacyFixture.Condition(id * 10, id, 5, "Office Letter Received") };
        conditions.AddRange(extra.Select((c, i) => LegacyFixture.Condition(id * 10 + i + 1, id, c.Field, c.Value)));
        return (
            [Rule(id, 2, "5", jurisdiction, matterType, format)],
            conditions.ToArray(),
            [
                LegacyFixture.Outcome(id * 10, id, 2, "Answer Office Letter " + id),
                LegacyFixture.Outcome(id * 10 + 1, id, 2, "Answer Office Letter " + id, field: 3, value: "3", valueType: 1, baseField: 1, baseFieldValueType: 8),
            ]);
    }

    /// <summary><see cref="ActTask"/> with an operator per extra condition.</summary>
    private static (object[] Rules, object[] Conditions, object[] Outcomes) ActTaskWith(int id, string jurisdiction, string matterType, params (int Field, string? Value, int Op)[] extra)
    {
        var (rules, conditions, outcomes) = ActTask(id, jurisdiction, matterType);
        var all = conditions.ToList();
        all.AddRange(extra.Select((c, i) => LegacyFixture.Condition(id * 10 + i + 1, id, c.Field, c.Value, op: c.Op)));
        return (rules, all.ToArray(), outcomes);
    }

    private static FullMigrationOutput Run(LegacyFixture fixture)
    {
        var (data, rules) = fixture.Load();
        return FullMigration.Run(data, rules, RuleClassifier.ClassifyAll(rules, data.Lookups), NoSpike);
    }

    private static FullMigrationOutput Run(params (object[] Rules, object[] Conditions, object[] Outcomes)[] rules)
    {
        using var fixture = Fixture();
        fixture.SetRules(rules.SelectMany(r => r.Rules).ToArray(), rules.SelectMany(r => r.Conditions).ToArray(), rules.SelectMany(r => r.Outcomes).ToArray());
        return Run(fixture);
    }

    private static AssemblyOutput SpikeWithActivation(string outcome, JsonNode? trigger = null)
    {
        var draft = new JsonObject
        {
            ["ruleKey"] = "EP-PAT-SPIKE-EXT",
            ["scope"] = new JsonObject { ["offices"] = new JsonArray("EP"), ["ipTypes"] = new JsonArray("PATENT") },
            ["migratedFrom"] = new JsonArray(9001L, 9002L),
            ["match"] = new JsonObject { ["trigger"] = trigger ?? "PAT.SPIKE.TRIGGER" },
            ["members"] = new JsonArray(
                new JsonObject { ["key"] = "first", ["taskType"] = "PAT.SPIKE.RESP", ["activation"] = new JsonObject { ["on"] = "trigger" } },
                new JsonObject
                {
                    ["key"] = "second",
                    ["taskType"] = "PAT.SPIKE.EXT",
                    ["activation"] = new JsonObject { ["on"] = "outcome", ["member"] = "first", ["outcome"] = outcome },
                }),
        };
        var drafts = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["EP-PCT/EP-PAT-SPIKE-EXT.json"] = draft.ToJsonString() };
        return new AssemblyOutput(drafts, string.Empty, []);
    }

    private static IEnumerable<string> OutcomesOf(FullMigrationOutput output, string taskCode) =>
        output.Drafts.Where(d => d.Key.StartsWith("catalog/", StringComparison.Ordinal))
            .SelectMany(d => JsonNode.Parse(d.Value)!["taskTypes"]!.AsArray())
            .Single(t => t!["code"]!.GetValue<string>() == taskCode)!["completionOutcomes"]!.AsArray()
            .Select(o => o!["outcome"]!.GetValue<string>());

    [Fact]
    public void ASpikeTierActivatedOnExtended_MakesThePreviousTaskTypeOfferExtended()
    {
        // Task 213 review F2: EP-PAT-ART94-3-P2M starts ext1, ext2, ext3 and bar on Outcome(Extended) of PAT.RESP.EXAM, but the
        // spike registration never allowed Extended on that Task type, so those tiers could never start (SA104).
        using var fixture = new LegacyFixture();
        var (data, rules) = fixture.Load();

        var output = FullMigration.Run(data, rules, RuleClassifier.ClassifyAll(rules, data.Lookups), SpikeWithActivation("Extended"));

        OutcomesOf(output, "PAT.SPIKE.RESP").Should().Contain("Extended");
        OutcomesOf(output, "PAT.SPIKE.EXT").Should().NotContain("Extended");
    }

    [Fact]
    public void ASpikeTierActivatedOnCompleted_LeavesThePreviousTaskTypeWithoutExtended()
    {
        using var fixture = new LegacyFixture();
        var (data, rules) = fixture.Load();

        var output = FullMigration.Run(data, rules, RuleClassifier.ClassifyAll(rules, data.Lookups), SpikeWithActivation("Completed"));

        OutcomesOf(output, "PAT.SPIKE.RESP").Should().NotContain("Extended");
    }

    [Fact]
    public void ASpikeRuleWithAListOfTriggers_RegistersEachOfThem()
    {
        using var fixture = new LegacyFixture();
        var (data, rules) = fixture.Load();
        IEnumerable<string> ActionsOf(JsonNode? trigger) =>
            FullMigration.Run(data, rules, RuleClassifier.ClassifyAll(rules, data.Lookups), SpikeWithActivation("Completed", trigger)).Drafts
                .Where(d => d.Key.StartsWith("catalog/", StringComparison.Ordinal))
                .SelectMany(d => JsonNode.Parse(d.Value)!["actionTypes"]!.AsArray())
                .Select(a => a!["code"]!.GetValue<string>())
                .Where(code => code.StartsWith("PAT.SPIKE.", StringComparison.Ordinal));

        ActionsOf(new JsonArray("PAT.SPIKE.PAID", "PAT.SPIKE.DECLINED")).Should().BeEquivalentTo(["PAT.SPIKE.PAID", "PAT.SPIKE.DECLINED"]);
        ActionsOf(null).Should().Equal("PAT.SPIKE.TRIGGER");
    }

    private static JsonNode Draft(FullMigrationOutput output, string path) =>
        JsonNode.Parse(output.Drafts[path]) ?? throw new InvalidDataException(path);

    [Fact]
    public void TheDefaultRules_BecomeAFamilyASignalAndACatalog_AndEveryDraftValidates()
    {
        using var fixture = new LegacyFixture();

        var output = Run(fixture);

        output.Drafts.Keys.Should().Contain(["catalog/GENERIC.json", "rules/US/PAT/US-PAT-L100.json", "signal-map/US-PAT.json"]);
        output.Drafts.Keys.Should().Contain(k => k.StartsWith("catalog/MIGRATED-PAT", StringComparison.Ordinal));
        DraftValidation.Errors(output.Drafts).Should().BeEmpty();
        output.Ledger.Single(e => e.RuleId == 100).Disposition.Should().Be(Dispositions.Rule);
        output.Ledger.Single(e => e.RuleId == 101).Disposition.Should().Be(Dispositions.Signal);

        var rule = Draft(output, "rules/US/PAT/US-PAT-L100.json");
        rule["assurance"]!.GetValue<string>().Should().Be("migrated-draft");
        rule["migratedFrom"]!.AsArray().Select(n => n!.GetValue<long>()).Should().Equal(100);
        rule["closureGroups"]![0]!["closeGate"]!.GetValue<string>().Should().Be("Confirm");
        rule["closureGroups"]![0]!["inferred"]!.GetValue<bool>().Should().BeTrue();
        var roll = rule["members"]![0]!["formula"]!.AsArray().Last()!;
        roll["mode"]!.GetValue<string>().Should().Be("forward");
        roll["calendar"]!.GetValue<string>().Should().Be("USPTO");
    }

    [Fact]
    public void ARuleOverTwoOffices_IsOneMultiOfficeDraftThatDoesNotRoll()
    {
        var output = Run(ActTask(200, jurisdiction: "1,2"));

        var path = output.Drafts.Keys.Single(k => k.StartsWith("rules/", StringComparison.Ordinal));
        path.Should().StartWith("rules/" + "MULTI" + "/PAT/");
        var rule = Draft(output, path);
        rule["scope"]!["offices"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("EP", "US");
        rule["members"]![0]!["formula"]!.AsArray().Last()!["mode"]!.GetValue<string>().Should().Be("none");
        rule["gaps"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Contain(FullGaps.SeveralOffices);
        DraftValidation.Errors(output.Drafts).Should().BeEmpty();
    }

    [Fact]
    public void AContentiousProceedingRule_IsDeferredUnderU14AndKeptOutOfTheReleaseTree()
    {
        var output = Run(ActTask(300, matterType: "1,6"));

        var entry = output.Ledger.Single(e => e.RuleId == 300);
        entry.Disposition.Should().Be(Dispositions.Deferred);
        entry.U14.Should().BeTrue();
        output.Drafts.Keys.Where(k => k.StartsWith("rules/", StringComparison.Ordinal)).Should().BeEmpty();
        output.Drafts.Keys.Should().Contain(k => k.StartsWith(FullMigration.DeferredFolder + "US/PAT/", StringComparison.Ordinal));
        DraftValidation.Errors(output.Drafts).Should().BeEmpty();
    }

    [Fact]
    public void ProcedureNationalOrDivisional_IsTestedOnTheNationalRoute()
    {
        var output = Run(ActTask(400, format: "1 AND (2 OR 3)", extra: [(ProcedureField, "National"), (ProcedureField, "Divisional")]));

        output.Ledger.Single(e => e.RuleId == 400).Disposition.Should().Be(Dispositions.Rule);
        var rule = Draft(output, "rules/US/PAT/US-PAT-L400.json");
        var test = rule["match"]!["tests"]!.AsArray().Single(t => t!["attr"]!.GetValue<string>() == "asset.filingType.routeCode")!;
        test["test"]!.GetValue<string>().Should().Be("in");
        test["values"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("NATIONAL");
        rule["gaps"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Contain(FullGaps.RouteKindProposed);
        DraftValidation.Errors(output.Drafts).Should().BeEmpty();
    }

    [Fact]
    public void ARelationshipWithNoFilingTypeCodeAtTheOffice_IsTestedOnTheFilingKind()
    {
        // Brazil has no divisional filing-type code in the IP reference list: the filing kind carries the test (MG-16).
        var output = Run(ActTask(500, jurisdiction: "3", extra: [(RelationshipField, "Divisional")]));

        output.Ledger.Single(e => e.RuleId == 500).Disposition.Should().Be(Dispositions.Rule);
        var rule = Draft(output, "rules/BR/PAT/BR-PAT-L500.json");
        var test = rule["match"]!["tests"]!.AsArray().Single(t => t!["attr"]!.GetValue<string>() == "asset.filingType.filingKindCode")!;
        test["values"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("DIVISIONAL");
        DraftValidation.Errors(output.Drafts).Should().BeEmpty();
    }

    [Fact]
    public void AProcedureWithNoCodeAnywhere_IsNotConvertedAndSaysWhy()
    {
        var output = Run(ActTask(600, extra: [(ProcedureField, "Cautionary Notice")]));

        var entry = output.Ledger.Single(e => e.RuleId == 600);
        entry.Disposition.Should().Be(Dispositions.NotConverted);
        entry.Detail.Should().StartWith("procedure test with no filing-type code");
        output.Drafts.Keys.Should().NotContain(k => k.Contains("L600", StringComparison.Ordinal));
    }

    [Fact]
    public void AnExpiryDerivation_BecomesAConfirmGatedFieldDerivationThatDoesNotRoll()
    {
        // IP-DERIVE: when the filing date is set, the standard expiration date is the filing date plus 240 months.
        var rules = (
            Rules: new[] { Rule(700, 2, "1") },
            Conditions: new[] { LegacyFixture.Condition(7000, 700, 1, null, op: 2) },
            Outcomes: new[] { LegacyFixture.Outcome(7000, 700, 5, null, field: ExpiryField, value: "240", valueType: 1, baseField: 1, baseFieldValueType: 8) });

        var output = Run(rules);

        output.Ledger.Single(e => e.RuleId == 700).Disposition.Should().Be(Dispositions.Rule, output.Ledger.Single(e => e.RuleId == 700).Detail);
        var rule = Draft(output, "rules/US/PAT/US-PAT-D700.json");
        rule["ruleType"]!.GetValue<string>().Should().Be("FieldDerivation");
        var outcome = rule["outcomes"]![0]!;
        outcome["gate"]!.GetValue<string>().Should().Be("Confirm");
        outcome["field"]!.GetValue<string>().Should().Be("asset.dates.expiry");
        outcome["formula"]!.AsArray().Select(s => s!["op"]!.GetValue<string>()).Should().Equal("anchor", "plus", "roll");
        outcome["formula"]![1]!["period"]!.GetValue<string>().Should().Be("P20Y");
        outcome["formula"]![2]!["mode"]!.GetValue<string>().Should().Be("none");
        DraftValidation.Errors(output.Drafts).Should().BeEmpty();
    }

    [Fact]
    public void TheFullCoverageReport_AccountsForEveryRule_StatesU14_AndEscalatesAnAutomaticRuleLeftUnconverted()
    {
        using var fixture = Fixture();
        var unconvertible = ActTask(900, extra: [(ProcedureField, "Cautionary Notice")]);
        fixture.SetRules(unconvertible.Rules, unconvertible.Conditions, unconvertible.Outcomes);
        var (data, rules) = fixture.Load();
        var analyses = RuleClassifier.ClassifyAll(rules, data.Lookups);
        var output = FullMigration.Run(data, rules, analyses, NoSpike);
        var coverage = new Spaarke.Rules.Migration.Reports.CoverageReport(data, rules, analyses, 0, NoSpike);

        var report = new Spaarke.Rules.Migration.Reports.FullCoverageReport(data, rules, coverage, output, analyses);

        report.Targets.Single(t => t.Id == "all.rules.accounted").Status.Should().Be("within");
        var json = JsonNode.Parse(report.Render())!;
        json["assurance"]!.GetValue<string>().Should().Be("migrated-draft");
        json["u14"]!["status"]!.GetValue<string>().Should().Be("unanswered");
        json["u14"]!["handling"]!.GetValue<string>().Should().Contain("drafts/_deferred/");
        analyses.Single().Verdict.Should().Be(Verdicts.A, "the classifier calls this rule automatic");
        var escalated = report.EscalatedTargets.Should().ContainSingle(t => t.Id == "all.automatic.converted").Subject;
        escalated.Target.Should().Be(1);
        escalated.Measured.Should().Be(0);
        json["officesBelowAutomatic"]!.AsArray().Should().ContainSingle();

        Spaarke.Rules.Migration.Reports.ReportLeakCheck.Find(data.Rules, [], [KeyValuePair.Create("coverage-full.json", report.Render())]).Should().BeEmpty();
    }

    [Fact]
    public void NotConvertedOffices_CountsTheOfficesOfTheUtilityModelAndProvisionalGroups_AndSkipsOtherReasons()
    {
        static LedgerEntry NotConv(long id, string detail, params string[] offices) =>
            new(id, "DEADLINE", Dispositions.NotConverted, detail, offices, false);

        var entries = new[]
        {
            NotConv(1, "no IP filing-type code for its legacy subtypes: original / UTILITY_MODEL", "JP", "CN"),
            NotConv(2, "no IP filing-type code for its legacy subtypes: divisional|original / PATENT|UTILITY_MODEL", "JP"),
            NotConv(3, "no IP filing-type code for its legacy subtypes: priority / PATENT", "JP", "US"),
            NotConv(4, "provisional flag outside the US", "GB", "JP"),
            NotConv(5, "procedure test with no filing-type code", "JP"),
            NotConv(6, "provisional flag outside the US", "GB"),
        };

        var json = Spaarke.Rules.Migration.Reports.FullCoverageReport.NotConvertedOffices(
            entries, id => id == 2 ? ["XX"] : []);

        var utility = json["utilityModelNoFilingType"]!;
        utility["rules"]!.GetValue<int>().Should().Be(2);
        utility["offices"]!.AsObject().Select(p => (p.Key, p.Value!.GetValue<int>())).Should().Equal(("CN", 1), ("JP", 2));
        utility["subtypes"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("divisional", "original");
        utility["nonSt3"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("XX");

        var provisional = json["provisionalOutsideUs"]!;
        provisional["rules"]!.GetValue<int>().Should().Be(2);
        provisional["offices"]!.AsObject().Select(p => (p.Key, p.Value!.GetValue<int>())).Should().Equal(("GB", 2), ("JP", 1));
        provisional.AsObject().ContainsKey("nonSt3").Should().BeFalse();
        provisional.AsObject().ContainsKey("subtypes").Should().BeFalse();
    }

    private static JsonNode OnlyRule(FullMigrationOutput output, long id)
    {
        var entry = output.Ledger.Single(e => e.RuleId == id);
        entry.Disposition.Should().Be(Dispositions.Rule, entry.Detail);
        DraftValidation.Errors(output.Drafts).Should().BeEmpty();
        return Draft(output, output.Drafts.Keys.Single(k => k.StartsWith("rules/", StringComparison.Ordinal)));
    }

    /// <summary>Every Action type code the rule answers: its trigger is one code, or a list of them (task 405ad).</summary>
    private static IReadOnlyList<string> Triggers(JsonNode rule) => ((ActionTypeTrigger)RuleJson.Parse(rule.ToJsonString()).Match.Trigger).Codes;

    [Fact]
    public void ALocalFilingDateOnADivisional_IsTheRightsOwnFilingDate()
    {
        // R4a-1: a divisional is filed directly at the office; its local filing date is its own filing date, never a PCT entry date.
        var output = Run(LocalFilingTask(1000, Germany, extra: [(RelationshipField, "Divisional")]));

        var rule = OnlyRule(output, 1000);
        Strings(TestOn(rule, "asset.filingType.code")["values"]).Should().Equal("XX-PAT-DIV");
        rule["governingDate"]!["fact"]!.GetValue<string>().Should().Be("asset.dates.filing");
        Triggers(rule).Should().Equal("ASSET.FILING.RECORDED");
        rule["members"]![0]!["formula"]![0]!["fact"]!.GetValue<string>().Should().Be("asset.dates.filing");
        rule.ToJsonString().Should().NotContain("nationalPhaseEntry");
    }

    [Fact]
    public void ALocalFilingDateOnTheNationalPhase_IsTheNationalPhaseEntryDate()
    {
        var output = Run(LocalFilingTask(1010, Germany, extra: [(RelationshipField, "National/Regional Phase")]));

        var rule = OnlyRule(output, 1010);
        Strings(TestOn(rule, "asset.filingType.code")["values"]).Should().Equal("XX-PAT-NP");
        rule["governingDate"]!["fact"]!.GetValue<string>().Should().Be("asset.dates.nationalPhaseEntry");
        rule["members"]![0]!["formula"]![0]!["fact"]!.GetValue<string>().Should().Be("asset.dates.nationalPhaseEntry");
    }

    [Fact]
    public void ALocalFilingDateOnARuleNotLimitedToAnyRoute_IsNotConvertedAndSaysWhy()
    {
        // No route test: international registrations, designations and validations too. No asset fact is the legacy date on all of them.
        var output = Run(LocalFilingTask(1020, Germany));

        var entry = output.Ledger.Single(e => e.RuleId == 1020);
        entry.Disposition.Should().Be(Dispositions.NotConverted);
        entry.Detail.Should().StartWith(FactTaxonomy.LocalFilingUndecided);
        output.Drafts.Keys.Should().NotContain(k => k.Contains("L1020", StringComparison.Ordinal));
    }

    // ── Task 203b: one legacy rule, two dates (direct filings and PCT phase rights) ─────────────────────────────────────────────

    /// <summary>The one date fact a draft counts from: its governing date, its members' anchors and the milestone it starts on agree.</summary>
    private static string OnlyDateOf(JsonNode rule)
    {
        var milestones = FactTaxonomy.Milestones.Values.ToDictionary(m => m.Code, m => m.Fact, StringComparer.Ordinal);
        return rule["members"]!.AsArray().Select(m => m!["formula"]![0]!["fact"]!.GetValue<string>())
            .Append(rule["governingDate"]!["fact"]!.GetValue<string>())
            .Concat(Triggers(rule).Select(t => milestones[t]))
            .Distinct(StringComparer.Ordinal)
            .Should().ContainSingle("one draft counts from one date").Which;
    }

    private static string[] FilingTypesOf(JsonNode rule) => Strings(TestOn(rule, "asset.filingType.code")["values"]).ToArray();

    /// <summary><see cref="LocalFilingTask"/> dated from the legacy "Filing Date".</summary>
    private static (object[] Rules, object[] Conditions, object[] Outcomes) FilingTask(int id, params (int Field, string? Value)[] extra) => FilingTask(id, null, extra);

    private static (object[] Rules, object[] Conditions, object[] Outcomes) FilingTask(int id, string? logic, params (int Field, string? Value)[] extra) => FilingTask(id, logic, extra, Germany);

    private static (object[] Rules, object[] Conditions, object[] Outcomes) FilingTask(int id, string? logic, (int Field, string? Value)[] extra, string offices)
    {
        var (rules, conditions, _) = LocalFilingTask(id, offices, logic, extra);
        return (
            rules,
            [LegacyFixture.Condition(id * 10, id, 1, null, op: 2), .. conditions.Skip(1)],
            [
                LegacyFixture.Outcome(id * 10, id, 2, "Request Examination " + id),
                LegacyFixture.Outcome(id * 10 + 1, id, 2, "Request Examination " + id, field: 3, value: "30", valueType: 1, baseField: 1, baseFieldValueType: 8),
            ]);
    }

    [Fact]
    public void ALocalFilingDateOverDivisionalsAndThePhase_BecomesTwoDrafts_EachWithItsOwnDate()
    {
        var output = Run(LocalFilingTask(1030, Germany, "1 AND (2 OR 3)", (RelationshipField, "Divisional"), (RelationshipField, "National/Regional Phase")));

        DraftValidation.Errors(output.Drafts).Should().BeEmpty();
        output.Drafts.Keys.Where(k => k.StartsWith("rules/", StringComparison.Ordinal)).Should().HaveCount(2);
        var direct = Draft(output, "rules/DE/PAT/DE-PAT-L1030.json");
        FilingTypesOf(direct).Should().Equal("XX-PAT-DIV");
        OnlyDateOf(direct).Should().Be("asset.dates.filing");
        var phase = Draft(output, "rules/DE/PAT/DE-PAT-L1030-PCT.json");
        FilingTypesOf(phase).Should().Equal("XX-PAT-NP");
        OnlyDateOf(phase).Should().Be("asset.dates.nationalPhaseEntry");
        output.Ledger.Single(e => e.RuleId == 1030).Disposition.Should().Be(Dispositions.Rule);
    }

    [Fact]
    public void ALocalFilingDateOnRightsWithAPctParent_IsTheEntryDate_WithNoDraftForDirectFilings()
    {
        var output = Run(LocalFilingTask(1040, Germany, "1 AND (2 OR 3) AND 4", (RelationshipField, "Divisional"), (RelationshipField, "National/Regional Phase"), (ParentCountryField, "WO")));

        var rule = OnlyRule(output, 1040);
        rule["ruleKey"]!.GetValue<string>().Should().Be("DE-PAT-L1040");
        FilingTypesOf(rule).Should().Equal("XX-PAT-NP");
        OnlyDateOf(rule).Should().Be("asset.dates.nationalPhaseEntry");
    }

    private const string EitherKind = "1 AND (2 OR 3)";

    private static readonly (int Field, string? Value)[] DivisionalOrPhase = [(RelationshipField, "Divisional"), (RelationshipField, "National/Regional Phase")];

    /// <summary>The draft without its start and its filing types: what two drafts of one legacy rule, one per start, have in common.</summary>
    private static string DatesOf(JsonNode rule) => rule["governingDate"]!.ToJsonString() + rule["members"]!.ToJsonString();

    private static string FormulaOf(JsonNode rule) => rule["members"]!.AsArray().Should().ContainSingle().Which!["formula"]!.ToJsonString();

    [Fact]
    public void AFilingDateRuleOverBothKinds_BecomesOneDraftPerStart_WithTheSameDates()
    {
        // The owner's rule: the filing date of a phase right is the international filing date. But a phase right records its entry, not its filing.
        var output = Run(FilingTask(1050, EitherKind, DivisionalOrPhase));

        DraftValidation.Errors(output.Drafts).Should().BeEmpty();
        output.Drafts.Keys.Where(k => k.StartsWith("rules/", StringComparison.Ordinal)).Should().HaveCount(2);
        var direct = Draft(output, "rules/DE/PAT/DE-PAT-L1050.json");
        FilingTypesOf(direct).Should().Equal("XX-PAT-DIV");
        Triggers(direct).Should().Equal("ASSET.FILING.RECORDED");
        OnlyDateOf(direct).Should().Be("asset.dates.filing");
        var phase = Draft(output, "rules/DE/PAT/DE-PAT-L1050-PCT.json");
        FilingTypesOf(phase).Should().Equal("XX-PAT-NP");
        Triggers(phase).Should().Equal("ASSET.NATIONAL_PHASE_ENTRY.RECORDED");
        DatesOf(phase).Should().Be(DatesOf(direct), "the start is no reason for another date");
        CanStartCheck.Findings(output.Drafts.Where(d => d.Key.StartsWith("rules/", StringComparison.Ordinal)).Select(d => KeyValuePair.Create(d.Key, JsonNode.Parse(d.Value)!.AsObject())), CanStartCheck.FilingTypes()).Should().BeEmpty();
    }

    [Fact]
    public void AFilingDateRuleOverPhaseRightsOnly_KeepsItsKey_AndStartsOnTheEntry()
    {
        var output = Run(FilingTask(1060, (RelationshipField, "National/Regional Phase")));

        DraftValidation.Errors(output.Drafts).Should().BeEmpty();
        var rule = OnlyRule(output, 1060);
        rule["ruleKey"]!.GetValue<string>().Should().Be("DE-PAT-L1060");
        Triggers(rule).Should().Equal("ASSET.NATIONAL_PHASE_ENTRY.RECORDED");
        DatesOf(rule).Should().Contain("asset.dates.filing").And.NotContain("nationalPhaseEntry");
    }

    [Fact]
    public void AFilingDateRuleOverDirectFilingsOnly_KeepsItsStart()
    {
        var rule = OnlyRule(Run(FilingTask(1070, (RelationshipField, "Divisional"))), 1070);

        Triggers(rule).Should().Equal("ASSET.FILING.RECORDED");
        OnlyDateOf(rule).Should().Be("asset.dates.filing");
    }

    [Fact]
    public void AFilingDateRuleThatCountsFromTheEntryByLaw_BecomesTwoDrafts()
    {
        var output = Run(FilingTask(3644));

        DraftValidation.Errors(output.Drafts).Should().BeEmpty();
        var direct = Draft(output, "rules/DE/PAT/DE-PAT-L3644.json");
        FilingTypesOf(direct).Should().Equal("XX-PAT-APP", "XX-PAT-DIV");
        OnlyDateOf(direct).Should().Be("asset.dates.filing");
        GapsOf(direct).Should().NotContain(FullGaps.CountsFromPhaseEntry);
        var phase = Draft(output, "rules/DE/PAT/DE-PAT-L3644-PCT.json");
        FilingTypesOf(phase).Should().Equal("XX-PAT-NP");
        OnlyDateOf(phase).Should().Be("asset.dates.nationalPhaseEntry");
        phase["members"]![0]!["formula"]![1]!["period"]!.GetValue<string>().Should().Be("P2Y6M");
        GapsOf(phase).Should().Contain(FullGaps.CountsFromPhaseEntry).And.NotContain(FullGaps.DeemedFilingDate);
        FormulaOf(phase).Should().Contain("""{"op":"earliestOf","kind":"assetDate","fact":"asset.dates.filing","period":"P60D","sign":"plus","whenNull":"cannotEvaluate"}""", "the other source counts from the international filing date");
        GapsOf(phase).Should().Contain(FullGaps.EarlierReading);
        FormulaOf(direct).Should().NotContain("earliestOf");
    }

    /// <summary>The bound of a rule with two readings: the time limit for the entry, counted from the priority date, else the filing date.</summary>
    private static string EntryLimit(string period) =>
        """{"op":"earliestOf","kind":"firstNonEmpty","fact":"asset.dates.earliestPriority","orElse":"asset.dates.filing","period":"PERIOD","sign":"plus","whenNull":"cannotEvaluate"}""".Replace("PERIOD", period, StringComparison.Ordinal);

    [Theory]
    [InlineData(3344, Brazil, "P2Y6M")]
    [InlineData(3957, Germany, "P2Y7M")]
    [InlineData(2884, Tanzania, "P1Y9M")]
    public void AnEntryDatedRuleWithAnEarlierReading_IsNeverLaterThanTheTimeLimitForTheEntry(int id, string office, string limit)
    {
        var output = Run(LocalFilingTask(id, office, extra: [(RelationshipField, "National/Regional Phase")]));

        DraftValidation.Errors(output.Drafts).Should().BeEmpty();
        var rule = OnlyRule(output, id);
        rule["members"]![0]!["formula"]![0]!["fact"]!.GetValue<string>().Should().Be("asset.dates.nationalPhaseEntry");
        FormulaOf(rule).Should().Contain(EntryLimit(limit), "the draft gives the earlier date while the doubt is open");
        GapsOf(rule).Should().Contain(FullGaps.EarlierReading);
    }

    [Fact]
    public void AFilingDatedRuleWithAnEarlierReading_IsBoundOnPhaseRightsOnly()
    {
        var output = Run(FilingTask(1888, EitherKind, DivisionalOrPhase));

        DraftValidation.Errors(output.Drafts).Should().BeEmpty();
        var direct = Draft(output, "rules/DE/PAT/DE-PAT-L1888.json");
        FormulaOf(direct).Should().NotContain("earliestOf");
        GapsOf(direct).Should().NotContain(FullGaps.EarlierReading);
        var phase = Draft(output, "rules/DE/PAT/DE-PAT-L1888-PCT.json");
        FormulaOf(phase).Should().Contain(EntryLimit("P2Y7M"), "the time limit of the office, DE");
        GapsOf(phase).Should().Contain(FullGaps.EarlierReading);
    }

    [Fact]
    public void ARuleHeldToTheEntry_BecomesOneDraftPerTimeLimit_AndAnOfficeWhoseChapterGivesThePeriodKeepsIt()
    {
        // Translation, two months from the entry: JP by its own chapter; BR (30 months) and DE (31) have no source for a date after the entry.
        var output = Run(LocalFilingTask(2883, string.Join(",", Brazil, Germany, Japan), extra: [(RelationshipField, "National/Regional Phase")]));

        DraftValidation.Errors(output.Drafts).Should().BeEmpty();
        output.Drafts.Keys.Where(k => k.StartsWith("rules/", StringComparison.Ordinal)).Should().BeEquivalentTo("rules/JP/PAT/JP-PAT-L2883.json", "rules/BR/PAT/BR-PAT-L2883-T30.json", "rules/DE/PAT/DE-PAT-L2883-T31.json");
        var kept = Draft(output, "rules/JP/PAT/JP-PAT-L2883.json");
        FormulaOf(kept).Should().NotContain("earliestOf");
        GapsOf(kept).Should().NotContain(FullGaps.EarlierReading);
        FormulaOf(Draft(output, "rules/BR/PAT/BR-PAT-L2883-T30.json")).Should().Contain(EntryLimit("P2Y6M"));
        FormulaOf(Draft(output, "rules/DE/PAT/DE-PAT-L2883-T31.json")).Should().Contain(EntryLimit("P2Y7M"));
        output.Ledger.Single(e => e.RuleId == 2883).Offices.Should().Equal("BR", "DE", "JP");
    }

    /// <summary>A phase right's Task <paramref name="due"/> months after the priority date, with a later final date.</summary>
    private static (object[] Rules, object[] Conditions, object[] Outcomes) PriorityTask(int id, string office, int due, int final)
    {
        var (rules, conditions, _) = LocalFilingTask(id, office, extra: [(RelationshipField, "National/Regional Phase")]);
        var label = "File Translation " + id;
        return (
            rules,
            conditions,
            [
                LegacyFixture.Outcome(id * 10, id, 2, label),
                LegacyFixture.Outcome(id * 10 + 1, id, 2, label, field: 3, value: due.ToString(CultureInfo.InvariantCulture), valueType: 1, baseField: PriorityElseFilingField, baseFieldValueType: 8),
                LegacyFixture.Outcome(id * 10 + 2, id, 2, label, field: 4, value: final.ToString(CultureInfo.InvariantCulture), valueType: 1, baseField: PriorityElseFilingField, baseFieldValueType: 8),
            ]);
    }

    [Fact]
    public void AFinalDateAfterTheTimeLimitForTheEntry_IsLeftOut_WhenTheDueDateIsThatLimit()
    {
        // As CA 2900: 30 months, and 42 as the final date, which is the end of a request to reinstate the rights.
        var rule = OnlyRule(Run(PriorityTask(2900, Brazil, 30, 42)), 2900);

        FormulaOf(rule).Should().Contain(EntryLimit("P2Y6M"));
        rule["members"]![0]!["terminal"]!.GetValue<bool>().Should().BeTrue();
        rule.ToJsonString().Should().NotContain("P3Y6M");
    }

    [Fact]
    public void AFinalDateTheChapterGives_IsKeptAtThatOffice_AndLeftOutAtTheOthers()
    {
        // Rule 2892, 31 and 33 months: the chapter EE gives the two months more, the chapter EP does not.
        var output = Run(PriorityTask(2892, Epo + "," + Estonia, 31, 33));

        DraftValidation.Errors(output.Drafts).Should().BeEmpty();
        var kept = Draft(output, "rules/EE/PAT/EE-PAT-L2892.json");
        kept["members"]!.AsArray().Select(m => m!["key"]!.GetValue<string>()).Should().Equal("due", "bar");
        kept["members"]![1]!["formula"]!.ToJsonString().Should().Contain("P2Y9M");
        var held = Draft(output, "rules/EP/PAT/EP-PAT-L2892-T31.json");
        FormulaOf(held).Should().Contain(EntryLimit("P2Y7M"));
        held.ToJsonString().Should().NotContain("P2Y9M");
    }

    [Fact]
    public void AReplyWhosePeriodTheOfficeSets_HasNoPeriod_ButACheckOnTheDayOfTheNotice()
    {
        var output = Run(ActTask(3606, Epo));

        DraftValidation.Errors(output.Drafts).Should().BeEmpty();
        var rule = OnlyRule(output, 3606);
        FormulaOf(rule).Should().StartWith("""[{"op":"anchor","kind":"actionBaseDate"},{"op":"roll",""");
        rule["members"]![0]!["taskType"]!.GetValue<string>().Should().StartWith("TASK.CHECK_THE_NOTICE_AND_DOCKET_THE_PERIOD_IT_SETS");
        GapsOf(rule).Should().Contain(FullGaps.PeriodOnAction);
        FormulaOf(OnlyRule(Run(ActTask(3607, Epo)), 3607)).Should().Contain("P3M", "another rule keeps its period");
    }

    [Fact]
    public void ALimitThatNoOfficeHas_IsHeldToTheUsualThirtyMonths()
    {
        var output = Run(FilingTask(1482, null, [], Wipo));

        DraftValidation.Errors(output.Drafts).Should().BeEmpty();
        var rule = OnlyRule(output, 1482);
        FormulaOf(rule).Should().Contain(EntryLimit("P2Y6M"));
        GapsOf(rule).Should().Contain(FullGaps.EarlierReading);
        PctOffices.EntryLimitMonths.Values.Should().NotContain(42).And.Contain([20, 21, 30, 31], "the months of the four other rules");
    }

    /// <summary>A filing-date task for original filings and rights in the national or regional phase, by the legacy subtypes.</summary>
    private static (object[] Rules, object[] Conditions, object[] Outcomes) OriginalOrPhaseTask(int id, string offices)
    {
        var (_, conditions, outcomes) = FilingTask(id, null, [], offices);
        return ([Rule(id, 2, "1", offices, subType: "1,2")], conditions, outcomes);
    }

    [Fact]
    public void TheEntryFees_GetDraftsOfTheirOwn_ThatStartOnTheEntry()
    {
        var output = Run(OriginalOrPhaseTask(1805, Epo), OriginalOrPhaseTask(1807, Epo));

        DraftValidation.Errors(output.Drafts).Should().BeEmpty();
        output.Drafts.Keys.Where(k => k.StartsWith("rules/", StringComparison.Ordinal)).Select(Path.GetFileNameWithoutExtension).Should()
            .BeEquivalentTo("EP-PAT-L1805", "EP-PAT-L1805-PCT", "EP-PAT-L1807", "EP-PAT-L1807-PCT", "EP-PAT-L1807-PCT-DES");
        foreach (var key in new[] { "EP-PAT-L1805-PCT", "EP-PAT-L1807-PCT", "EP-PAT-L1807-PCT-DES" })
        {
            var fee = Draft(output, "rules/EP/PAT/" + key + ".json");
            FilingTypesOf(fee).Should().Equal("EP-PAT-EPCT");
            Triggers(fee).Should().Equal("ASSET.NATIONAL_PHASE_ENTRY.RECORDED");
            FormulaOf(fee).Should().StartWith("""[{"op":"anchor","kind":"firstNonEmpty","fact":"asset.dates.earliestPriority","orElse":"asset.dates.filing"},{"op":"plus","period":"P2Y7M"}""");
            GapsOf(fee).Should().Contain(FullGaps.EntryFeeAdded);
        }

        Draft(output, "rules/EP/PAT/EP-PAT-L1807-PCT-DES.json")["members"]![0]!["taskType"]!.GetValue<string>().Should().Be("TASK.CONFIRM_PAYMENT_OF_DESIGNATION_FEE");
        FilingTypesOf(Draft(output, "rules/EP/PAT/EP-PAT-L1807.json")).Should().NotContain("EP-PAT-EPCT");
    }

    [Fact]
    public void AnOfficeThatCountsFromThePriorityDate_GetsItsOwnDraft_ForDirectFilingsToo()
    {
        var output = Run(OriginalOrPhaseTask(1812, Germany + "," + Aripo));

        DraftValidation.Errors(output.Drafts).Should().BeEmpty();
        output.Drafts.Keys.Where(k => k.StartsWith("rules/", StringComparison.Ordinal)).Select(Path.GetFileNameWithoutExtension).Should()
            .BeEquivalentTo("AP-PAT-L1812-T36", "AP-PAT-L1812-PCT-T36", "DE-PAT-L1812", "DE-PAT-L1812-PCT");
        var direct = Draft(output, "rules/AP/PAT/AP-PAT-L1812-T36.json");
        Triggers(direct).Should().Equal("ASSET.FILING.RECORDED");
        FormulaOf(direct).Should().Contain(EntryLimit("P3Y"));
        direct["title"]!.GetValue<string>().Should().NotContain("PCT phase");
        FormulaOf(Draft(output, "rules/DE/PAT/DE-PAT-L1812.json")).Should().NotContain("earliestOf");
    }

    [Fact]
    public void ATaskLabelWithAnotherPeriodThanTheRule_IsCorrected()
    {
        var output = Run(ActTask(3044));

        OnlyRule(output, 3044)["members"]![0]!["taskType"]!.GetValue<string>().Should().Be("TASK.FILE_OFFICE_ACTION_RESPONSE_3_MO_DUE_DATE");
        FormulaOf(OnlyRule(output, 3044)).Should().Contain("P3M");
    }

    /// <summary>A miss tier on the Task of rule <paramref name="head"/>: when that is overdue, a Task so many months after the base date.</summary>
    private static (object[] Rules, object[] Conditions, object[] Outcomes) MissTier(int id, int head, int months, string label) => (
        [Rule(id, 2, "4")],
        [
            LegacyFixture.Condition(id * 10, id, SubjectField, "Answer Office Letter " + head),
            LegacyFixture.Condition(id * 10 + 1, id, 3, "Today", valueType: 4),
        ],
        [
            LegacyFixture.Outcome(id * 10, id, 2, label),
            LegacyFixture.Outcome(id * 10 + 1, id, 2, label, field: 3, value: months.ToString(CultureInfo.InvariantCulture), valueType: 1, baseField: 2, baseFieldValueType: 8),
        ]);

    [Theory]
    [InlineData(172, 4, "P3M")] // US first extension
    [InlineData(1077, 5, "P4M")] // TW extension
    [InlineData(173, 4, "P4M")] // control: a tier that is not in the table keeps its period
    public void ATierWithAWrongPeriod_IsCorrected(int tier, int legacyMonths, string period)
    {
        var output = Run(ActTask(100), MissTier(tier, 100, legacyMonths, "Answer Office Letter - Extension"));

        var member = OnlyRule(output, 100)["members"]!.AsArray().Should().HaveCount(2).And.Subject.Last()!;
        member["formula"]![1]!["period"]!.GetValue<string>().Should().Be(period);
    }

    [Theory]
    [InlineData(1464, "TASK.FILE_RESPONSE_TO_EXAMINERS_REPORT_FINAL_DUE_DATE", 2)]
    [InlineData(100, "TASK.ANSWER_OFFICE_LETTER_100", 3)] // control: the final date of another rule is its head's Task again
    public void AFinalDateThatIsAnotherTask_TakesThatTask_AndTheTierOfThatDateIsAbsorbed(int head, string finalTask, int count)
    {
        var (rules, conditions, outcomes) = ActTask(head);
        var final = LegacyFixture.Outcome(head * 10 + 2, head, 2, "Answer Office Letter " + head, field: 4, value: "12", valueType: 1, baseField: 1, baseFieldValueType: 8);

        var output = Run((rules, conditions, [.. outcomes, final]), MissTier(1471, head, 12, "File Response to Examiners Report (Final Due Date)"));

        var members = OnlyRule(output, head)["members"]!.AsArray();
        members.Should().HaveCount(count);
        members[1]!["key"]!.GetValue<string>().Should().Be("bar");
        members[1]!["taskType"]!.GetValue<string>().Should().Be(finalTask);
        output.Ledger.Single(e => e.RuleId == 1471).Disposition.Should().Be(Dispositions.Tier);
    }

    [Fact]
    public void ProcedureNational_TakesTheRegionalRoute_WhereADirectFilingHasIt()
    {
        var output = Run(
            ActTask(2, Benelux, TrademarkMatter, extra: [(ProcedureField, "National")]),
            ActTask(3, Germany, TrademarkMatter, extra: [(ProcedureField, "National")]));

        DraftValidation.Errors(output.Drafts).Should().BeEmpty();
        Strings(TestOn(Draft(output, "rules/BX/TM/BX-TM-L2.json"), "asset.filingType.routeCode")["values"]).Should().Equal("NATIONAL", "REGIONAL");
        Strings(TestOn(Draft(output, "rules/DE/TM/DE-TM-L3.json"), "asset.filingType.routeCode")["values"]).Should().Equal("NATIONAL");
    }

    [Fact]
    public void AnEarlyEntry_HoldsTheDueDateAndTheFinalDate_EachToItsOwnPeriod()
    {
        // EA 2955: 33 and 35 months from the priority date, but two and four from the request for an early entry.
        var rule = OnlyRule(Run(PriorityTask(2955, Germany, 33, 35)), 2955);

        var formulas = rule["members"]!.AsArray().ToDictionary(m => m!["key"]!.GetValue<string>(), m => m!["formula"]!.ToJsonString(), StringComparer.Ordinal);
        formulas["due"].Should().Contain("""{"op":"earliestOf","kind":"assetDate","fact":"asset.dates.nationalPhaseEntry","period":"P2M","sign":"plus","whenNull":"cannotEvaluate"}""");
        formulas["bar"].Should().Contain("""{"op":"earliestOf","kind":"assetDate","fact":"asset.dates.nationalPhaseEntry","period":"P4M","sign":"plus","whenNull":"cannotEvaluate"}""");
    }

    [Fact]
    public void AnOfficeWithoutANationalPhase_GetsNoDraftForPhaseRights()
    {
        var output = Run(FilingTask(3644, null, [], string.Join(",", Germany, HongKong)));

        DraftValidation.Errors(output.Drafts).Should().BeEmpty();
        output.Drafts.Keys.Where(k => k.StartsWith("rules/", StringComparison.Ordinal)).Should().BeEquivalentTo("rules/MULTI/PAT/MULTI-PAT-L3644.json", "rules/DE/PAT/DE-PAT-L3644-PCT.json");
        Strings(Draft(output, "rules/MULTI/PAT/MULTI-PAT-L3644.json")["scope"]!["offices"]).Should().Equal("DE", "HK");
        Strings(Draft(output, "rules/DE/PAT/DE-PAT-L3644-PCT.json")["scope"]!["offices"]).Should().Equal("DE");

        var argentina = Run(FilingTask(3644, null, [], Argentina));
        argentina.Drafts.Keys.Where(k => k.StartsWith("rules/", StringComparison.Ordinal)).Should().Equal("rules/AR/PAT/AR-PAT-L3644.json");
    }

    [Fact]
    public void ARuleForPhaseRightsAtOfficesWithoutOne_IsNotConverted_AndSaysWhy()
    {
        var output = Run(LocalFilingTask(1095, Argentina, extra: [(RelationshipField, "National/Regional Phase")]));

        var entry = output.Ledger.Single(e => e.RuleId == 1095);
        entry.Disposition.Should().Be(Dispositions.NotConverted);
        entry.Detail.Should().Be("covers PCT phase rights only, and none of its offices has a national phase");
    }

    [Fact]
    public void AValidationOfAnEuropeanPatent_KeepsItsOffices()
    {
        // It asks for a European parent, so it is no PCT phase right, although its filing types say so.
        var output = Run(LocalFilingTask(1097, Argentina, extra: [(RelationshipField, "National/Regional Phase"), (ParentCountryField, "EP")]));

        output.Drafts.Keys.Should().Contain("rules/AR/PAT/AR-PAT-L1097.json");
    }

    [Theory]
    [InlineData(1824)]
    [InlineData(2742)]
    public void ARuleWithNoSourceForItsLaterDate_KeepsTheLegacyDate_ButNoDayBeforeTheEntry(int id)
    {
        var output = Run(FilingTask(id, EitherKind, DivisionalOrPhase));

        DraftValidation.Errors(output.Drafts).Should().BeEmpty();
        FormulaOf(Draft(output, "rules/DE/PAT/DE-PAT-L" + id + ".json")).Should().NotContain("latestOf");
        var phase = Draft(output, "rules/DE/PAT/DE-PAT-L" + id + "-PCT.json");
        phase["members"]![0]!["formula"]![0]!["fact"]!.GetValue<string>().Should().Be("asset.dates.filing");
        FormulaOf(phase).Should().Contain("""{"op":"latestOf","kind":"assetDate","fact":"asset.dates.nationalPhaseEntry","whenNull":"cannotEvaluate"}""");
        GapsOf(phase).Should().Contain(FullGaps.EarlierReading).And.NotContain(FullGaps.CountsFromPhaseEntry);
    }

    [Fact]
    public void ARuleWhoseLaterDateNoAttorneyHasConfirmed_KeepsTheEarlierDateOnPhaseRights()
    {
        // KG and MD, examination: the guide counts from the entry, which is later than the legacy rule's filing date.
        var rule = OnlyRule(Run(FilingTask(3384)), 3384);

        PhaseDateCheck.MatchesPhaseRight(rule.AsObject()).Should().BeTrue("one draft covers direct filings and phase rights");
        OnlyDateOf(rule).Should().Be("asset.dates.filing");
    }

    [Fact]
    public void APhaseOnlyRuleThatCountsFromTheEntryByLaw_KeepsItsKey()
    {
        var output = Run(FilingTask(3644, (RelationshipField, "National/Regional Phase")));

        var rule = OnlyRule(output, 3644);
        rule["ruleKey"]!.GetValue<string>().Should().Be("DE-PAT-L3644");
        OnlyDateOf(rule).Should().Be("asset.dates.nationalPhaseEntry");
    }

    [Fact]
    public void ARuleThatNeverAppliedToPhaseRights_LeavesTheirFilingTypesOut()
    {
        var output = Run(FilingTask(3345));

        var rule = OnlyRule(output, 3345);
        FilingTypesOf(rule).Should().Equal("XX-PAT-APP", "XX-PAT-DIV");
        OnlyDateOf(rule).Should().Be("asset.dates.filing");
    }

    [Fact]
    public void AParentCountryTest_ReadsTheContractParentOfficeFact_AndKeepsTheNullTolerantNotIn()
    {
        var output = Run(ActTaskWith(1100, "1", "1", (ParentCountryField, "US", 2)));

        var rule = OnlyRule(output, 1100);
        var test = TestOn(rule, "asset.parent.officeSt3Code");
        test["test"]!.GetValue<string>().Should().Be("notIn");
        test["matchesNull"]!.GetValue<bool>().Should().BeTrue();
        Strings(rule["gaps"]).Should().Contain(FullGaps.NullTolerantNotIn).And.NotContain(FullGaps.FactProposed);
        rule.ToJsonString().Should().NotContain("parent.officeCode");
    }

    [Fact]
    public void AProcedureDivisionalOverOfficesWhereOnlySomeHaveACode_IsTestedOnTheFilingKind()
    {
        // R4a-3 narrowing: DE has XX-PAT-DIV, BR has none. "code in [XX-PAT-DIV]" would drop the Brazilian divisionals.
        var output = Run(ActTask(1200, jurisdiction: Germany + "," + "3", extra: [(ProcedureField, "Divisional")]));

        var rule = OnlyRule(output, 1200);
        Strings(TestOn(rule, "asset.filingType.filingKindCode")["values"]).Should().Equal("DIVISIONAL");
        rule["match"]!["tests"]!.AsArray().Should().NotContain(t => t!["attr"]!.GetValue<string>() == "asset.filingType.code");
        Strings(rule["gaps"]).Should().Contain(FullGaps.RouteKindProposed);
    }

    [Fact]
    public void ARelationshipNotInternationalDesignOverOfficesWhereOnlySomeHaveACode_IsTestedOnTheRoute()
    {
        // R4a-3 widening: EM has XX-DES-HD, JP has none. "code notIn [XX-DES-HD]" would let a Hague designation at JP through.
        var output = Run(ActTaskWith(1210, Euipo + "," + Japan, DesignMatter, (RelationshipField, "International Design", 2)));

        var rule = OnlyRule(output, 1210);
        var test = TestOn(rule, "asset.filingType.routeCode");
        test["test"]!.GetValue<string>().Should().Be("notIn");
        Strings(test["values"]).Should().Equal("HAGUE_DESIGNATION");
        test["matchesNull"]!.GetValue<bool>().Should().BeTrue();
        rule["match"]!["tests"]!.AsArray().Should().NotContain(t => t!["attr"]!.GetValue<string>() == "asset.filingType.code");
    }

    [Fact]
    public void AProcedureMadridOverOfficesWhereOnlySomeHaveACode_IsTestedOnTheRoute()
    {
        var output = Run(ActTaskWith(1220, Euipo + "," + Japan, TrademarkMatter, (ProcedureField, "Madrid", ContainsOperator)));

        var rule = OnlyRule(output, 1220);
        Strings(TestOn(rule, "asset.filingType.routeCode")["values"]).Should().Equal("MADRID_DESIGNATION", "MADRID_IR");
        rule["match"]!["tests"]!.AsArray().Should().NotContain(t => t!["attr"]!.GetValue<string>() == "asset.filingType.code");
    }

    [Fact]
    public void ARelationshipWithACodeAtEveryOffice_KeepsTheFilingTypeCodes()
    {
        // Control: DE and CN both have XX-PAT-DIV, so the precise code test stays.
        var output = Run(ActTask(1230, jurisdiction: Germany + "," + China, extra: [(RelationshipField, "Divisional")]));

        var rule = OnlyRule(output, 1230);
        Strings(TestOn(rule, "asset.filingType.code")["values"]).Should().Equal("XX-PAT-DIV");
        rule["match"]!["tests"]!.AsArray().Should().NotContain(t => t!["attr"]!.GetValue<string>() == "asset.filingType.filingKindCode");
    }

    [Fact]
    public void AProvisionalFlagInIndia_IsTestedOnTheTask017ProvisionalFilingType()
    {
        var output = Run(ActTaskWith(1300, India, "1", (ProvisionalField, "Yes", 1)));

        var rule = OnlyRule(output, 1300);
        Strings(TestOn(rule, "asset.filingType.code")["values"]).Should().Equal("XX-PAT-PROV");
    }

    [Fact]
    public void AProvisionalFlagOverAnOfficeWithNoProvisionalFilingType_IsStillNotConverted()
    {
        var output = Run(ActTaskWith(1310, India + "," + UnitedKingdom, "1", (ProvisionalField, "Yes", 1)));

        var entry = output.Ledger.Single(e => e.RuleId == 1310);
        entry.Disposition.Should().Be(Dispositions.NotConverted);
        entry.Detail.Should().Be("provisional flag outside the US");
    }

    // ── R4a-8: legacy "Filing Date" may be the deemed date of a right with a parent ───────────────────────────────────────────

    private static string[] GapsOf(JsonNode rule) => Strings(rule["gaps"]).ToArray();

    [Fact]
    public void AFilingDateRuleLimitedToRightsWithNoParent_IsUnchanged()
    {
        // A provisional (XX-PAT-PROV at IN) cannot have a parent: the legacy Filing Date is the right's own date.
        var output = Run(ActTaskWith(1500, India, "1", (ProvisionalField, "Yes", 1)));

        var rule = OnlyRule(output, 1500);
        GapsOf(rule).Should().NotContain(FullGaps.DeemedFilingDate);
        rule["members"]![0]!["formula"]![0]!["fact"]!.GetValue<string>().Should().Be("asset.dates.filing");
    }

    [Fact]
    public void AFilingDateRuleLimitedToDivisionals_IsFlaggedAndLow_AndKeepsTheRightsOwnFilingDateAnchor()
    {
        var output = Run(ActTask(1510, jurisdiction: Germany, extra: [(RelationshipField, "Divisional")]));

        var rule = OnlyRule(output, 1510);
        Strings(TestOn(rule, "asset.filingType.code")["values"]).Should().Equal("XX-PAT-DIV");
        GapsOf(rule).Should().Contain(FullGaps.DeemedFilingDate);
        rule["migrationConfidence"]!.GetValue<string>().Should().Be("low");
        rule["members"]![0]!["formula"]![0]!["fact"]!.GetValue<string>().Should().Be("asset.dates.filing", "which ancestor applies is a legal reading, not chosen here");
    }

    [Fact]
    public void AFilingDateRuleOverOriginalsAndDivisionals_IsFlagged()
    {
        // "National or Divisional" is the national route, which admits originals and divisionals alike.
        var output = Run(ActTask(1520, format: "1 AND (2 OR 3)", extra: [(ProcedureField, "National"), (ProcedureField, "Divisional")]));

        var rule = OnlyRule(output, 1520);
        GapsOf(rule).Should().Contain(FullGaps.DeemedFilingDate);
        rule["migrationConfidence"]!.GetValue<string>().Should().Be("low");
    }

    [Fact]
    public void AFilingDateRuleWithNoFilingTypeTest_IsFlagged()
    {
        var output = Run(ActTask(1530));

        GapsOf(OnlyRule(output, 1530)).Should().Contain(FullGaps.DeemedFilingDate);
    }

    /// <summary><see cref="ActTaskWith"/> with the due date counted from the legacy "Priority Else Filing Date" instead of the filing date.</summary>
    private static (object[] Rules, object[] Conditions, object[] Outcomes) PriorityElseFilingTask(int id, string jurisdiction, params (int Field, string? Value, int Op)[] extra)
    {
        var (rules, conditions, _) = ActTaskWith(id, jurisdiction, "1", extra);
        return (
            rules,
            conditions,
            [
                LegacyFixture.Outcome(id * 10, id, 2, "Answer Office Letter " + id),
                LegacyFixture.Outcome(id * 10 + 1, id, 2, "Answer Office Letter " + id, field: 3, value: "3", valueType: 1, baseField: PriorityElseFilingField, baseFieldValueType: 8),
            ]);
    }

    [Fact]
    public void APriorityElseFilingRuleThatCanHaveAParent_IsFlagged_AndKeepsTheFirstNonEmptyAnchor()
    {
        // On a divisional with no priority claim, firstNonEmpty falls back to the right's own filing date: the same deemed-date risk.
        var output = Run(PriorityElseFilingTask(1560, "1"));

        var rule = OnlyRule(output, 1560);
        GapsOf(rule).Should().Contain(FullGaps.DeemedFilingDate);
        rule["migrationConfidence"]!.GetValue<string>().Should().Be("low");
        var anchor = rule["members"]![0]!["formula"]![0]!;
        anchor["kind"]!.GetValue<string>().Should().Be("firstNonEmpty");
        anchor["fact"]!.GetValue<string>().Should().Be("asset.dates.earliestPriority");
        anchor["orElse"]!.GetValue<string>().Should().Be("asset.dates.filing");
    }

    [Fact]
    public void APriorityElseFilingRuleLimitedToRightsWithNoParent_IsNotFlagged()
    {
        var output = Run(PriorityElseFilingTask(1570, India, (ProvisionalField, "Yes", 1)));

        var rule = OnlyRule(output, 1570);
        GapsOf(rule).Should().NotContain(FullGaps.DeemedFilingDate);
        rule["members"]![0]!["formula"]![0]!["kind"]!.GetValue<string>().Should().Be("firstNonEmpty");
    }

    [Fact]
    public void ALocalFilingDateRule_IsNotFlagged()
    {
        // The legacy Local Filing Date is the right's own date, on a divisional as on any right.
        var output = Run(LocalFilingTask(1540, Germany, extra: [(RelationshipField, "Divisional")]));

        var rule = OnlyRule(output, 1540);
        GapsOf(rule).Should().NotContain(FullGaps.DeemedFilingDate);
        rule["governingDate"]!["fact"]!.GetValue<string>().Should().Be("asset.dates.filing");
    }

    [Fact]
    public void AnExpiryDerivationFromTheFilingDate_OnARuleThatCanHaveAParent_IsFlagged()
    {
        var rules = (
            Rules: new[] { Rule(1550, 2, "1") },
            Conditions: new[] { LegacyFixture.Condition(15500, 1550, 1, null, op: 2) },
            Outcomes: new[] { LegacyFixture.Outcome(15500, 1550, 5, null, field: ExpiryField, value: "240", valueType: 1, baseField: 1, baseFieldValueType: 8) });

        var output = Run(rules);

        var rule = Draft(output, "rules/US/PAT/US-PAT-D1550.json");
        GapsOf(rule).Should().Contain(FullGaps.DeemedFilingDate);
        rule["migrationConfidence"]!.GetValue<string>().Should().Be("low");
        rule["outcomes"]![0]!["formula"]![0]!["fact"]!.GetValue<string>().Should().Be("asset.dates.filing");
    }

    [Fact]
    public void EveryRule_IsAccountedForInTheLedger()
    {
        var output = Run(ActTask(800), ActTask(801, jurisdiction: "1,2"), ActTask(802, extra: [(ProcedureField, "Cautionary Notice")]));

        output.Ledger.Select(e => e.RuleId).Should().BeEquivalentTo([800L, 801L, 802L]);
        output.Ledger.Should().OnlyContain(e => e.Detail.Length > 0);
    }
}
