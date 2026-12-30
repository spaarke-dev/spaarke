using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Spaarke.Rules.Migration.Classify;
using Spaarke.Rules.Migration.Input;
using Spaarke.Rules.Migration.Reports;
using Spaarke.Rules.Migration.Tests.Support;
using Xunit;

namespace Spaarke.Rules.Migration.Tests.Reports;

/// <summary>Spike plan step 9 (task 005): coverage against review Q10 with invented legacy rows.</summary>
public class CoverageReportTests
{
    private const string Us = "1";
    private const string Ep = "2";

    /// <summary>A fixture rule row with the given scope, matter types, activity flag and edit date.</summary>
    private static JsonNode Rule(int id, string jurisdiction, string matterType = "1", bool active = true, string? modifiedOn = null, int? isStatutory = null, string trigger = "5")
    {
        var rule = JsonSerializer.SerializeToNode(LegacyFixture.Rule(id, "Activity " + id, ruleType: 2, trigger: trigger, jurisdiction: jurisdiction))!;
        rule["MatterType"] = matterType;
        rule["Active"] = active ? 1 : 0;
        rule["ModifiedOn"] = modifiedOn;
        rule["IsStatutory"] = isStatutory;
        return rule;
    }

    private static object TaskWithDue(int outcomeId, int rule) =>
        LegacyFixture.Outcome(outcomeId, rule, 2, "Respond " + rule, field: 3, value: "3", valueType: 1, baseField: 1, baseFieldValueType: 8);

    /// <summary>
    /// 100: US patent deadline (ACT-TASK), edited 2019, not statutory. 101: US trade-mark deadline, edited 2024. 102: US domain-name-only
    /// (not a US candidate). 103: an inactive EP rule. 104: a rule for the US and the EPO.
    /// </summary>
    private static CoverageReport Report(IReadOnlyDictionary<string, string>? reasons = null)
    {
        using var fixture = new LegacyFixture();
        fixture.Write(AllowedTables.MatterTypeMaster, new object[]
        {
            new { ID = 1, MaterType = "Patent" },
            new { ID = 2, MaterType = "Domain Names" },
            new { ID = 3, MaterType = "Trademark" },
        });
        fixture.SetRules(
            [
                Rule(100, Us, modifiedOn: "2019-05-01T10:00:00", isStatutory: 0),
                Rule(101, Us, matterType: "3", modifiedOn: "2024-02-01T10:00:00"),
                Rule(102, Us, matterType: "2"),
                Rule(103, Ep, active: false),
                Rule(104, Us + "," + Ep),
            ],
            [
                LegacyFixture.Condition(1, 100, 5, "Rejection Received"),
                LegacyFixture.Condition(2, 101, 5, "Refusal Received"),
                LegacyFixture.Condition(3, 102, 5, "Renewal Due"),
                LegacyFixture.Condition(4, 103, 5, "Communication Received"),
                LegacyFixture.Condition(5, 104, 5, "Notice Received"),
            ],
            [TaskWithDue(1, 100), TaskWithDue(2, 101), TaskWithDue(3, 102), TaskWithDue(4, 103), TaskWithDue(5, 104)]);
        var (data, rules) = fixture.Load();
        var analyses = RuleClassifier.ClassifyAll(rules, data.Lookups);
        return new CoverageReport(data, rules, analyses, signalMapEntries: 2, reasons: reasons);
    }

    private static CoverageBucket Bucket(CoverageReport report, string id) => report.Buckets.Single(b => b.Id == id);

    [Fact]
    public void UsCandidates_AreRulesListingTheUs_WithoutTheDomainNameOnlyOnes()
    {
        var report = Report();

        report.UsCandidates().Select(r => r.Id).Should().Equal(100, 101, 104);
        Bucket(report, "us.input.listUs").Measured.Should().Be(4);
        Bucket(report, "us.input.domainNameOnly").Measured.Should().Be(1);
        Bucket(report, "us.input.candidates").Measured.Should().Be(3);
        Bucket(report, "us.input.shared2to99").Measured.Should().Be(1);
        Bucket(report, "us.input.trademark").Measured.Should().Be(1);
    }

    [Fact]
    public void UsBuckets_CountEditDatesStatutoryFlagsAndRuleKinds()
    {
        var report = Report();

        Bucket(report, "us.staleness.editedBefore2021").Measured.Should().Be(1);
        Bucket(report, "us.staleness.editedSince2024").Measured.Should().Be(1);
        Bucket(report, "us.class.notStatutory").Measured.Should().Be(1);
        Bucket(report, "us.kind.ACT-TASK").Measured.Should().Be(3);
        Bucket(report, "us.source.withDueDate").Measured.Should().Be(3);
        Bucket(report, "us.assembly.signalMapEntries").Measured.Should().Be(2);
    }

    [Fact]
    public void Unexplained_ListsEveryBucketOutsideTheToleranceWithNoReason()
    {
        var report = Report(new Dictionary<string, string>());

        // The invented data is nowhere near the review's numbers: every bucket with a non-zero review number is outside.
        report.Unexplained.Should().NotBeEmpty();
        report.Unexplained.Should().OnlyContain(b => !b.Within && b.Status == "unexplained");
    }

    [Fact]
    public void Unexplained_IsEmpty_WhenEveryOutsideBucketHasAReason()
    {
        var ids = Report(new Dictionary<string, string>()).Buckets.Select(b => b.Id);
        var reasons = ids.ToDictionary(id => id, _ => "invented data", StringComparer.Ordinal);

        var report = Report(reasons);

        report.Unexplained.Should().BeEmpty();
        report.Buckets.Where(b => !b.Within).Should().OnlyContain(b => b.Status == "flagged");
    }

    [Theory]
    [InlineData(100, 105, "within")]
    [InlineData(100, 95, "within")]
    [InlineData(100, 106, "unexplained")]
    [InlineData(10, 9, "unexplained")]
    [InlineData(0, 0, "within")]
    [InlineData(0, 1, "unexplained")]
    public void Bucket_IsWithinOnlyInsideFivePercent(int review, int measured, string status)
    {
        new CoverageBucket("x", review, measured, null).Status.Should().Be(status);
        new CoverageBucket("x", review, measured, "a reason").Status.Should().Be(status == "within" ? "within" : "flagged");
    }

    [Fact]
    public void Render_HoldsCountsAndCodesOnly_AsMigratedDraft()
    {
        var text = Report().Render();

        using var json = JsonDocument.Parse(text);
        var root = json.RootElement;
        root.GetProperty("assurance").GetString().Should().Be("migrated-draft");
        root.GetProperty("summary").GetProperty("buckets").GetInt32().Should().Be(root.GetProperty("usAgainstReviewQ10").GetArrayLength());
        root.GetProperty("offices").EnumerateArray().Select(o => o.GetProperty("key").GetString()).Should().Equal("EP", "US");
        text.Should().NotContain("Activity 100").And.NotContain("Rejection Received");
    }

    [Fact]
    public void Reconciliation_SetsEachDefinitionBesideTheReviewAndTask004()
    {
        using var json = JsonDocument.Parse(Report().Render());

        var ep = json.RootElement.GetProperty("reconciliation").GetProperty("EP");
        ep.GetProperty("review").GetInt32().Should().Be(367);
        ep.GetProperty("task004").GetInt32().Should().Be(402);
        var definitions = ep.GetProperty("definitions");
        definitions.GetProperty("all").GetInt32().Should().Be(2);
        definitions.GetProperty("active").GetInt32().Should().Be(1);
        definitions.GetProperty("officeOnly").GetInt32().Should().Be(1);
        ep.GetProperty("explanation").GetString().Should().NotBeNullOrEmpty();
    }

    [Theory]
    [InlineData("2020-12-31T23:59:00", 2020, 12, 31)]
    [InlineData("2024-01-04 13:03:00", 2024, 1, 4)]
    [InlineData("2018-09-17", 2018, 9, 17)]
    public void EditDate_ReadsTheLegacyTimestamp(string text, int year, int month, int day)
    {
        CoverageReport.EditDate(text).Should().Be(new DateOnly(year, month, day));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a date")]
    public void EditDate_IsNull_WhenTheColumnIsEmptyOrUnreadable(string? text)
    {
        CoverageReport.EditDate(text).Should().BeNull();
    }
}
