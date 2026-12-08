using System.Text.Json.Nodes;
using FluentAssertions;
using Spaarke.Rules.Migration.Assemble;
using Spaarke.Rules.Migration.Classify;
using Spaarke.Rules.Migration.Emit;
using Spaarke.Rules.Migration.Input;
using Spaarke.Rules.Migration.Tests.Support;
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

    private static readonly AssemblyOutput NoSpike = new(new SortedDictionary<string, string>(StringComparer.Ordinal), string.Empty, []);

    private static object Rule(int id, int ruleType, string trigger, string jurisdiction = "1", string matterType = "1", string? format = null) => new
    {
        ID = id,
        Activity = "Rule " + id,
        RuleType = ruleType,
        MatterType = matterType,
        Stage = 1,
        Jurisdiction = jurisdiction,
        SubType = "",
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
        });
        fixture.Write(AllowedTables.CountryMaster, new object[]
        {
            new { Id = 1, Name = "United States", Abbreviation = "US" },
            new { Id = 2, Name = "European Patent Office", Abbreviation = "EP" },
            new { Id = 3, Name = "Brazil", Abbreviation = "BR" },
        });
        fixture.Write(AllowedTables.MatterTypeMaster, new object[] { new { ID = 1, MaterType = "Patent" }, new { ID = 6, MaterType = "Special Proceeding" } });
        return fixture;
    }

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

    [Fact]
    public void EveryRule_IsAccountedForInTheLedger()
    {
        var output = Run(ActTask(800), ActTask(801, jurisdiction: "1,2"), ActTask(802, extra: [(ProcedureField, "Cautionary Notice")]));

        output.Ledger.Select(e => e.RuleId).Should().BeEquivalentTo([800L, 801L, 802L]);
        output.Ledger.Should().OnlyContain(e => e.Detail.Length > 0);
    }
}
