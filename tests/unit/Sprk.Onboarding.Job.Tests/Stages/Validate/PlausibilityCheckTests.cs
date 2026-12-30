using System.Text.Json.Nodes;
using FluentAssertions;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Registry.QualityRules;
using Sprk.Onboarding.Job.Stages.Extract;
using Sprk.Onboarding.Job.Stages.Map;
using Sprk.Onboarding.Job.Stages.Validate;
using Sprk.Onboarding.Job.Stages.Validate.Checks;
using Xunit;
using static Sprk.Onboarding.Job.Tests.Stages.Validate.MappedRowsFixture;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>
/// Task 034: the quality rules of a mapping warn of the rows that break them, each once and without a value, and the documents that a later
/// pass loads are counted.
/// </summary>
public class PlausibilityCheckTests
{
    private const string Documents = "sprk_document";
    private const string Opened = "sprk_openeddate";
    private const string Closed = "sprk_closeddate";

    private readonly HookedStagingStore _staging = new();
    private readonly List<RowFinding> _findings = [];
    private readonly List<QualityCheck> _rules = [];
    private readonly List<string> _documentColumns = [];
    private readonly List<string> _documentLookups = [];

    /// <summary>The columns of a second entity of the documents, which has no lookup.</summary>
    private readonly List<string> _plainColumns = [];

    [Fact]
    public async Task ARowThatBreaksRules_IsWarnedOfByEach_AndNotRejected()
    {
        _rules.Add(new QualityCheck("opened_before_closed", "dateOrder", [Opened, Closed]));
        _rules.Add(new QualityCheck("known_country", "oneOf", ["sprk_mattername", "US", "EP"]));
        _rules.Add(new QualityCheck("opened_in_range", "range", [Opened, "2026-01-01", ""]));

        var result = await CheckAsync((Table, [
            Row("1", (Opened, "2026-02-01T00:00:00+00:00"), (Closed, "2026-02-01T00:00:00+00:00"), ("sprk_mattername", "US")),
            Row("2", (Opened, "2025-12-31T00:00:00+00:00"), (Closed, "2025-01-01T00:00:00+00:00"), ("sprk_mattername", "Zebra")),
            Row("3", (Opened, null), (Closed, "2025-01-01T00:00:00+00:00"), ("sprk_mattername", " ")),
            Row("4", (Opened, "2025-12-31T00:00:00+00:00"))]));

        _findings.Should().Equal(
            Warned(At(0, 2), "2", "dateOrder", "Rule opened_before_closed: sprk_openeddate is after sprk_closeddate."),
            Warned(At(0, 2), "2", "oneOf", "Rule known_country: sprk_mattername is none of the listed values."),
            Warned(At(0, 2), "2", "range", "Rule opened_in_range: sprk_openeddate is below the lowest value."),
            Warned(At(1, 1), "4", "range", "Rule opened_in_range: sprk_openeddate is below the lowest value."));
        result.Blocks.Should().BeFalse();
        result.Content.ToJsonString().Should().Be(
            """{"tables":{"sprk_matter":{"rows":4,"rejected":0,"findings":[{"field":"known_country","code":"oneOf","count":1},"""
            + """{"field":"opened_before_closed","code":"dateOrder","count":1},{"field":"opened_in_range","code":"range","count":2}],"notCompared":[]}},"laterPasses":[]}""");
        Passes(Table).Should().Be(1);
    }

    [Fact]
    public async Task AValueARuleCannotCompare_PassesAndIsCountedByRule()
    {
        _rules.Add(new QualityCheck("opened_in_range", "range", [Opened, "1", "10"]));
        _rules.Add(new QualityCheck("order", "dateOrder", [Opened, Closed]));

        var result = await CheckAsync((Table, [
            Row("1", (Opened, "2026-02-01T00:00:00+00:00"), (Closed, 5L)), Row("2", (Opened, "2026-02-01T00:00:00+00:00")), Row("3", (Opened, 5L)), Row("4")]));

        _findings.Should().BeEmpty();
        result.Content["tables"]![Table]!.ToJsonString().Should().Be(
            """{"rows":4,"rejected":0,"findings":[],"notCompared":[{"field":"opened_in_range","code":"range","count":2},{"field":"order","code":"dateOrder","count":1}]}""");
    }

    [Fact]
    public async Task ARuleThatAsksForAValue_IsNotRunHere()
    {
        _rules.Add(new QualityCheck("has_name", "required", ["sprk_mattername"]));

        var result = await CheckAsync((Table, [Row("1")]));

        _findings.Should().BeEmpty();
        result.Content.ToJsonString().Should().Be("""{"tables":{},"laterPasses":[]}""");
        Passes(Table).Should().Be(0);
    }

    [Fact]
    public async Task ARule_JudgesTheRowsOfItsEntityOnly()
    {
        _rules.Add(new QualityCheck("known_country", "oneOf", ["sprk_mattername", "US"]));
        var other = Row("2", ("sprk_mattername", "Zebra"));
        other["$entity"] = "patents";

        await CheckAsync((Table, [Row("1", ("sprk_mattername", "Zebra")), other]));

        _findings.Select(finding => finding.SourceId).Should().Equal("1");
    }

    [Fact]
    public async Task AnEmptyTable_HasItsCounts()
    {
        _rules.Add(new QualityCheck("known_country", "oneOf", ["sprk_mattername", "US"]));

        (await CheckAsync((Table, []))).Content.ToJsonString().Should().Be(
            """{"tables":{"sprk_matter":{"rows":0,"rejected":0,"findings":[],"notCompared":[]}},"laterPasses":[]}""");
    }

    // ---- documents that a later pass loads ----

    [Fact]
    public async Task Documents_ThatComeFromAnEmailOrStandUnderADocument_AreCountedAndNotRejected()
    {
        _documentColumns.AddRange(["sprk_documentname", "sprk_documenttype", "sprk_emailsubject"]);
        _documentLookups.Add("sprk_parentdocument");

        var result = await CheckAsync((Documents, [
            Document("1", ("sprk_documentname", "Zebra"), ("sprk_documenttype", 100000001L)),
            Document("2", ("sprk_documenttype", 100000006L)),
            Document("3", ("sprk_emailsubject", "Zebra")),
            Document("4", ("sprk_parentdocument", "1")),
            Document("5", ("sprk_parentdocument", "1"), ("sprk_emailsubject", "Zebra")), // counts once
            Document("6", ("sprk_parentdocument", " "), ("sprk_emailsubject", ""))]));

        _findings.Should().BeEmpty();
        result.Content.ToJsonString().Should().Be(
            """{"tables":{},"laterPasses":["""
            + """{"table":"sprk_document","code":"invariant.email_document.no_communication","columns":["sprk_documenttype","sprk_emailsubject"],"rows":3,"untold":0},"""
            + """{"table":"sprk_document","code":"invariant.email_document.parent_document","columns":["sprk_parentdocument"],"rows":1,"untold":0}]}""");
        Passes(Documents).Should().Be(1);
    }

    [Fact]
    public async Task Documents_OfAMappingThatFillsNoColumnThatTells_AreNotKnown_AndNotRead()
    {
        _documentColumns.Add("sprk_documentname");

        var result = await CheckAsync((Documents, [Document("1", ("sprk_documentname", "Zebra"))]));

        result.Content["laterPasses"]!.AsArray().Select(count => count!["rows"]).Should().HaveCount(2).And.OnlyContain(rows => rows == null);
        result.Content["laterPasses"]!.AsArray().Select(count => (long)count!["untold"]!).Should().Equal(1L, 1L);
        Passes(Documents).Should().Be(0);
    }

    [Fact]
    public async Task Documents_OfAnEntityThatFillsNoColumnThatTells_AreCountedAsUntold()
    {
        _documentColumns.Add("sprk_emailsubject");
        _plainColumns.Add("sprk_documentname");
        var scans = Row("3", ("sprk_documentname", "Zebra"));
        scans["$entity"] = "scans";
        var more = Row("4");
        more["$entity"] = "scans";

        var result = await CheckAsync((Documents, [Document("1", ("sprk_emailsubject", "Zebra")), Document("2"), scans, more]));

        // The first entity tells an email and no parent document; the second tells neither.
        result.Content["laterPasses"]!.ToJsonString().Should().Be(
            """[{"table":"sprk_document","code":"invariant.email_document.no_communication","columns":["sprk_emailsubject"],"rows":1,"untold":2},"""
            + """{"table":"sprk_document","code":"invariant.email_document.parent_document","columns":[],"rows":null,"untold":4}]""");
        Passes(Documents).Should().Be(1);
    }

    private static Dictionary<string, object?> Document(string id, params (string Name, object? Value)[] values)
    {
        var row = Row(id, values);
        row["$entity"] = "papers";
        return row;
    }

    private static RowFinding Warned(StagedRowPosition at, string id, string code, string reason) => new(Table, at, id, RowFindingSeverity.Warned, code, reason);

    private int Passes(string table) => _staging.RowReads.Count(read => read.Part == 0 && read.Table.EndsWith($"_{table}", StringComparison.Ordinal));

    private async Task<ValidationCheckResult> CheckAsync(params (string Name, Dictionary<string, object?>[] Rows)[] tables)
    {
        var counts = new List<MappedTableCounts>();
        foreach (var (table, rows) in tables)
        {
            var (parts, count) = await new MappedRowWriter(_staging, Batch, MapRun, 3).WriteAsync(table, rows.ToAsyncEnumerable(), CancellationToken.None);
            var entities = rows.GroupBy(row => (string)row["$entity"]!)
                .Select(entity => new MappedEntityCounts(entity.Key, "set_001", entity.Count(), 0, entity.Count(), 0, [])).ToList();
            counts.Add(new MappedTableCounts(table, parts, count, entities));
        }

        var rule = new TransformRule("copy", []);
        var definition = ValidationContexts.Definition(
            ValidationContexts.Entity("matters", Table), ValidationContexts.Entity("patents", Table),
            ValidationContexts.Entity("papers", Documents) with { Fields = [.. _documentColumns.Select(column => new FieldRule(column, rule))] },
            ValidationContexts.Entity("scans", Documents) with { Fields = [.. _plainColumns.Select(column => new FieldRule(column, rule))] }) with
        {
            QualityRules = new Dictionary<string, EntityQuality> { ["matters"] = new(false, _rules, []) },
            Relationships = [.. _documentLookups.Select(lookup => new MappingRelationship("papers", lookup, "papers", null, rule))],
        };
        var summary = new MappingSummary { MapRunId = MapRun, ExtractRunId = ExtractRun, MappingVersion = 3, MappingHash = Hash, Tables = counts };
        var context = new ValidationContext(Batch, definition, summary, new ExtractSummary { RunId = ExtractRun, MappingVersion = 3, Sets = [] }, new JsonObject());
        var rules = new QualityRuleRegistry([new RequiredRule(), new RangeRule(), new OneOfRule(), new DateOrderRule()]);
        return await new PlausibilityCheck(new MappedRowReader(_staging), rules).CheckAsync(
            context,
            finding =>
            {
                _findings.Add(finding);
                return ValueTask.CompletedTask;
            },
            CancellationToken.None);
    }
}
