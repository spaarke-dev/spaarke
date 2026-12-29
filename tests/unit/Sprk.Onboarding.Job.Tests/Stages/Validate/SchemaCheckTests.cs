using System.Text.Json.Nodes;
using FluentAssertions;
using Spaarke.Dataverse;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Registry.QualityRules;
using Sprk.Onboarding.Job.Stages.Extract;
using Sprk.Onboarding.Job.Stages.Validate.Checks;
using Sprk.Onboarding.Job.Tests.Mapping.CodeLists;
using Spaarke.Dataverse.Invariants;
using Xunit;
using static Sprk.Onboarding.Job.Tests.Stages.Validate.MappedRowsFixture;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>Task 034: a mapped value fits its column or its row is rejected, with a code and a reason that names no value.</summary>
public class SchemaCheckTests
{
    private const string TooLong = "record_repair.mapped_value_too_long";
    private const string WrongType = "record_repair.mapped_value_type_mismatch";
    private const string OutOfRange = "record_repair.mapped_value_out_of_range";
    private const string NoOption = "record_repair.mapped_option_not_accepted";
    private const string WrongTable = "record_repair.mapped_lookup_table_not_accepted";
    private const string NotWritable = "record_repair.mapped_column_not_updatable";
    private const string Id = "03400000-0000-4000-8000-0000000000f1";

    private static readonly TableDescriptorRegistry Descriptors = new(TableDescriptorFile.Embedded(), RecordInvariants.Entries);

    private readonly ReadOnlyDataverse _dataverse = new();
    private readonly List<RowFinding> _findings = [];
    private readonly List<QualityCheck> _rules = [];

    public SchemaCheckTests()
    {
        Column("sprk_sourceid", "String", maxLength: 100);
        Column("sprk_mattername", "String", maxLength: 5);
        _dataverse.Column(Table, new ColumnMetadata("sprk_openeddate", "DateTime", true, false, null, IsValidForCreate: true, DateTimeBehavior: "DateOnly"));
        Column("sprk_highpriority", "Boolean");
        Column("sprk_count", "Integer", min: 0, max: 10);
        Column("sprk_amount", "Decimal", min: -1, max: 1);
        Column("sprk_unstatedrange", "Integer");
        Column("sprk_billingstatus", "Picklist", options: [1, 2]);
        Column("statuscode", "Status", options: [1]);
        Column("sprk_mattertype", "Lookup", targets: ["sprk_mattertype_ref"]);
        Column("sprk_assignedlawfirm1", "Lookup", targets: ["sprk_organization"]);
        Column("sprk_billingfirm", "Lookup", targets: ["account"]);
        Column("sprk_assignedattorney1", "Lookup", targets: ["contact"]);
        _dataverse.Column(Table, new ColumnMetadata("sprk_calculated", "String", true, false, 100, IsValidForCreate: false));
    }

    public static TheoryData<string, object, string?> Values => new()
    {
        { "sprk_mattername", "12345", null },
        { "sprk_mattername", "123456", TooLong },
        { "sprk_mattername", 5L, WrongType },
        { "sprk_openeddate", "1753-01-01T00:00:00+00:00", null },
        { "sprk_openeddate", "1752-12-31T23:59:59+00:00", OutOfRange },
        { "sprk_openeddate", "2026-02-30T00:00:00+00:00", WrongType },
        { "sprk_openeddate", "2026-02-01", WrongType },
        { "sprk_openeddate", "9999-12-30T23:59:59+00:00", null },
        { "sprk_openeddate", "9999-12-31T00:00:00+00:00", OutOfRange },
        // A date-only column takes the day shown.
        { "sprk_openeddate", "9999-12-30T00:00:00-05:00", null },
        { "sprk_openeddate", "9999-12-31T00:00:00+14:00", OutOfRange },
        // The day as written counts, not the moment.
        { "sprk_openeddate", "9999-12-30T23:59:59+02:00", null },
        { "sprk_openeddate", "9999-12-30T20:00:00-05:00", null },
        { "sprk_openeddate", "1753-01-01T00:00:00+02:00", null },
        { "sprk_openeddate", "1753-01-01T02:00:00+02:00", null },
        { "sprk_openeddate", "1752-12-31T20:00:00-05:00", OutOfRange },
        { "sprk_highpriority", true, null },
        { "sprk_highpriority", "true", WrongType },
        { "sprk_count", 10L, null },
        { "sprk_count", 10m, null },
        { "sprk_count", 11L, OutOfRange },
        { "sprk_count", 1.5m, WrongType },
        { "sprk_amount", 1L, null },
        { "sprk_amount", -1.01m, OutOfRange },
        { "sprk_unstatedrange", 1L, OutOfRange },
        { "sprk_billingstatus", 2L, null },
        { "sprk_billingstatus", 3L, NoOption },
        { "sprk_billingstatus", "2", WrongType },
        { "sprk_billingstatus", 4294967297L, WrongType },
        { "statuscode", 1L, null },
        { "statuscode", 2L, NoOption },
        { "sprk_mattertype", Id, null },
        { "sprk_mattertype", "PAT", WrongType },
        { "sprk_assignedlawfirm1", "client-10", null },
        { "sprk_assignedlawfirm1", 10L, WrongType },
        { "sprk_billingfirm", "client-10", WrongTable },
        { "sprk_calculated", "Zebra", NotWritable },
        { "sprk_nosuchcolumn", "Zebra", NotWritable },
    };

    [Theory]
    [MemberData(nameof(Values))]
    public async Task AValue_FitsItsColumn_OrRejectsTheRow(string column, object value, string? code)
    {
        await CheckAsync(Row("7", (column, value)));

        if (code is null)
        {
            _findings.Should().BeEmpty();
            return;
        }

        var finding = _findings.Should().ContainSingle().Subject;
        (finding.Table, finding.Position, finding.SourceId, finding.Severity, finding.Code).Should().Be((Table, At(0, 1), "7", RowFindingSeverity.Rejected, code));
        finding.Reason.Should().StartWith($"{column}: ").And.EndWith(".").And.NotContain($" {value} ");
    }

    [Theory]
    [InlineData("DateOnly", "9999-12-30T20:00:00-05:00", null)]
    [InlineData("DateOnly", "9999-12-31T00:00:00+14:00", OutOfRange)]
    [InlineData("UserLocal", "9999-12-31T00:00:00+14:00", null)]
    [InlineData("UserLocal", "9999-12-30T20:00:00-05:00", OutOfRange)]
    [InlineData("TimeZoneIndependent", "1753-01-01T00:00:00+02:00", null)]
    [InlineData(null, "2024-05-06T00:00:00+00:00", "record_repair.mapped_column_not_updatable")]
    public async Task ADate_IsJudgedOnTheValueTheColumnGets_AndNotTakenWithoutABehaviour(string? behaviour, string value, string? code)
    {
        _dataverse.Column(Table, new ColumnMetadata("sprk_stated", "DateTime", true, false, null, IsValidForCreate: true, DateTimeBehavior: behaviour));

        await CheckAsync(Row("7", ("sprk_stated", value)));

        _findings.Select(finding => finding.Code).Should().Equal(code is null ? [] : [code]);
    }

    [Theory]
    [InlineData("contact", Id, true)]
    [InlineData("contact", "person-7", false)]
    [InlineData("parent", "person-7", true)]
    public async Task APerson_IsAContactsIdOrTheKeyOfARow(string kind, string value, bool fits)
    {
        await CheckAsync(Row("7", ("sprk_assignedattorney1", value), ("$userkind.sprk_assignedattorney1", kind)));

        _findings.Select(finding => finding.Code).Should().Equal(fits ? [] : [WrongType]);
    }

    [Fact]
    public async Task ANullValue_AndTheRowsOwnMembers_AreNotChecked()
    {
        await CheckAsync(Row("7", ("sprk_mattername", null), ("$rule.sprk_mattername", "a long provenance text")));

        _findings.Should().BeEmpty();
    }

    [Fact]
    public async Task AFieldThatCouldNotBeMapped_RejectsTheRowUnderTheMapsCode()
    {
        await CheckAsync(Row("7", ("$error.sprk_openeddate", "date-invalid")));

        _findings.Should().ContainSingle().Which.Should().Be(new RowFinding(
            Table, At(0, 1), "7", RowFindingSeverity.Rejected, "date-invalid", "The source gives no usable value for sprk_openeddate."));
    }

    [Fact]
    public async Task AQualityRule_JudgesTheRowsOfItsEntityOnly()
    {
        _rules.Add(new QualityCheck("has_name", "required", ["sprk_mattername"]));
        var other = Row("2");
        other["$entity"] = "patents";

        await CheckAsync(Row("1"), other, Row("3", ("sprk_mattername", "a")));

        _findings.Should().ContainSingle().Which.Should().Be(new RowFinding(
            Table, At(0, 1), "1", RowFindingSeverity.Rejected, "required", "Rule has_name: There is no value for sprk_mattername."));
    }

    [Fact]
    public async Task ARuleThatJudgesAValue_IsNotRunHere()
    {
        _rules.Add(new QualityCheck("known_name", "oneOf", ["sprk_mattername", "b"]));

        await CheckAsync(Row("1", ("sprk_mattername", "a")));

        _findings.Should().BeEmpty();
    }

    [Fact]
    public async Task TheSection_CountsPerFieldAndCode_AndARowOnce_AndAsksForTheColumnsOnce()
    {
        var result = await CheckAsync(
            Row("1", ("sprk_mattername", "123456"), ("statuscode", 9L)), Row("2", ("sprk_mattername", "1234567")), Row("3", ("sprk_mattername", "a")));

        result.Blocks.Should().BeFalse("whether a rejected row blocks is a matter of its table");
        result.Content.ToJsonString().Should().Be(
            """{"tables":{"sprk_matter":{"rows":3,"rejected":2,"findings":[{"field":"sprk_mattername","code":"record_repair.mapped_value_too_long","count":2},"""
            + """{"field":"statuscode","code":"record_repair.mapped_option_not_accepted","count":1}]}}}""");
        _dataverse.MetadataReads.Should().ContainSingle();
        _dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task TheSectionsFindings_AreInOrdinalOrder()
    {
        // A linguistic order places "alpha" first.
        _rules.Add(new QualityCheck("alpha", "required", ["sprk_mattername"]));
        _rules.Add(new QualityCheck("Zeta", "required", ["sprk_mattername"]));

        var result = await CheckAsync(Row("1"));

        result.Content["tables"]![Table]!["findings"]!.AsArray().Select(finding => finding!["field"]!.GetValue<string>()).Should().Equal("Zeta", "alpha");
    }

    private void Column(
        string name, string type, int? maxLength = null, decimal? min = null, decimal? max = null, int[]? options = null, string[]? targets = null) =>
        _dataverse.Column(Table, new ColumnMetadata(name, type, true, false, maxLength, min, max, targets, options, IsValidForCreate: true));

    private async Task<ValidationCheckResult> CheckAsync(params IReadOnlyDictionary<string, object?>[] rows)
    {
        var fixture = await WithAsync(2, rows);
        var definition = ValidationContexts.Definition(ValidationContexts.Entity("matters", Table), ValidationContexts.Entity("patents", Table)) with
        {
            QualityRules = new Dictionary<string, EntityQuality>
            {
                ["matters"] = new(false, _rules, []),
            },
        };
        var context = new ValidationContext(Batch, definition, fixture.Summary, new ExtractSummary { RunId = ExtractRun, MappingVersion = 3, Sets = [] }, new JsonObject());
        return await new SchemaCheck(_dataverse, fixture.Reader, Descriptors, new QualityRuleRegistry([new RequiredRule(), new OneOfRule()])).CheckAsync(
            context,
            finding =>
            {
                _findings.Add(finding);
                return ValueTask.CompletedTask;
            },
            CancellationToken.None);
    }
}
