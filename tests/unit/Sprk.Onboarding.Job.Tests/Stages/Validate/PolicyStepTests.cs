using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Tests.Domain.Dataverse;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Rows;
using Sprk.Onboarding.Job.Stages.Validate;
using Sprk.Onboarding.Job.Tests.Mapping.CodeLists;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>Task 034: the operator's request becomes the policy of the batch, or the report says why not.</summary>
public class PolicyStepTests
{
    private const string Matters = "sprk_matter";
    private static readonly TriggerPolicyColumnCatalog Catalog = new(new TableDescriptorRegistry(TableDescriptorFile.Embedded(), RecordInvariants.Entries));
    private static readonly MappingDefinition NoLists = Mapping([]);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task NoRequest_IsMissing(string? stored)
    {
        var outcome = await DecideAsync(stored);

        outcome.Policy.Should().BeNull();
        outcome.Content.ToJsonString().Should().Be("""{"code":"ONBOARDING_TRIGGER_POLICY_MISSING"}""");
    }

    [Theory]
    [InlineData("not json", "request")]
    [InlineData("""{"preset":"another"}""", "preset")]
    [InlineData("""{"preset":"initial-import"}""", "recordCutoff")]
    [InlineData("""{"preset":"delta","recordCutoff":"2026-01-01"}""", "recordCutoff")]
    [InlineData("""{"preset":"custom","document":{}}""", "document")]
    public async Task ARequestThatCannotBeRead_IsInvalid_AndNamesTheField(string stored, string field)
    {
        var outcome = await DecideAsync(stored);

        outcome.Policy.Should().BeNull();
        outcome.Content.ToJsonString().Should().Be($$"""{"code":"ONBOARDING_TRIGGER_POLICY_INVALID","invalidField":"{{field}}"}""");
    }

    [Fact]
    public async Task APreset_IsExpandedOverTheJobsTables()
    {
        var initial = await DecideAsync("""{"preset":"initial-import","recordCutoff":"2026-01-01"}""");
        var delta = await DecideAsync("""{"preset":"delta"}""");

        initial.Policy!.Hash.Should().Be(TriggerPolicyPresets.InitialImport(new DateOnly(2026, 1, 1), Catalog).Hash);
        initial.Content.ToJsonString().Should().Be("""{"preset":"initial-import","recordCutoff":"2026-01-01"}""");
        delta.Policy!.Hash.Should().Be(TriggerPolicyPresets.Delta(Catalog).Hash);
        delta.Policy.Tables.Keys.Should().BeEquivalentTo(Catalog.Tables);
    }

    [Fact]
    public async Task ACustomDocument_IsCheckedAgainstTheJobsColumns()
    {
        var document = TriggerPolicyPresets.InitialImport(new DateOnly(2026, 1, 1), Catalog).ToCanonicalJson();

        var valid = await DecideAsync($$"""{"preset":"custom","document":{{document}}}""");
        var unknown = await DecideAsync($$"""{"preset":"custom","document":{{document.Replace("sprk_openeddate", "sprk_nosuchdate", StringComparison.Ordinal)}}}""");

        valid.Policy!.ToCanonicalJson().Should().Be(document);
        unknown.Policy.Should().BeNull();
        unknown.Content["code"]!.GetValue<string>().Should().Be("ONBOARDING_TRIGGER_POLICY_INVALID");
        unknown.Content["errors"]!.AsArray().Should().NotBeEmpty().And.OnlyContain(error => error!["column"]!.GetValue<string>() == "sprk_nosuchdate");
    }

    [Fact]
    public async Task ACustomDocumentThatStampsATableWithoutTheStamp_IsReportedWithItsCode()
    {
        var outcome = await DecideAsync(
            """{"preset":"custom","document":{"schemaVersion":1,"default":"baseline","columns":{"sprk_document":{}},"tables":{"sprk_document":{"dontMonitorWhen":[{"name":"all","when":[]}]}}}}""");

        outcome.Policy.Should().BeNull();
        outcome.Content["errors"]!.AsArray().Should().ContainSingle().Which!["code"]!.GetValue<string>()
            .Should().Be(TriggerPolicyValidator.UnknownFlagTableCode);
    }

    [Theory]
    [InlineData(1L, "2026-01-01T00:00:00+00:00", false, "Live")]
    [InlineData(1L, "2026-01-01T00:00:00+14:00", false, "Live")] // this column keeps the day as written
    [InlineData(1L, "2025-12-31T23:59:59-12:00", false, "Baselined")]
    [InlineData(1L, null, false, "Baselined")]
    [InlineData(2L, "2026-01-01T00:00:00+00:00", false, "DontMonitor")]
    [InlineData(2L, "2026-01-01T00:00:00+00:00", true, "Baselined")] // an existing record is not stamped
    public async Task ARow_IsLiveBaselinedOrStamped(long status, string? opened, bool exists, string expected)
    {
        var policy = (await DecideAsync("""{"preset":"initial-import","recordCutoff":"2026-01-01"}""")).Policy!;
        var row = new AcceptedRow(new StagedRowPosition(0, 1), "7", exists ? Guid.NewGuid() : null, exists ? "5" : null,
            new Dictionary<string, object?> { ["statuscode"] = status, ["sprk_openeddate"] = opened });

        PolicyStep.MonitoringOf(policy, Matters, row, Columns("TimeZoneIndependent"), new ReferenceTexts()).ToString().Should().Be(expected);
    }

    [Fact]
    public async Task ARowUnderDelta_IsLive() =>
        PolicyStep.MonitoringOf(
            (await DecideAsync("""{"preset":"delta"}""")).Policy!, Matters,
            new AcceptedRow(new StagedRowPosition(0, 1), "7", null, null, new Dictionary<string, object?> { ["statuscode"] = 2L }),
            Columns("TimeZoneIndependent"), new ReferenceTexts()).ToString().Should().Be("Live");

    /// <summary>Validation, the bulk writer and the baseline pass see one day: that of the value the load writes.</summary>
    [Theory]
    [InlineData("DateOnly", "2026-01-01T00:00:00+14:00", "2026-01-01")]
    [InlineData("DateOnly", "2025-12-31T23:59:59-12:00", "2025-12-31")]
    [InlineData("UserLocal", "2026-01-01T00:00:00+14:00", "2025-12-31")]
    [InlineData("UserLocal", "2026-01-01T09:00:00+09:00", "2026-01-01")]
    [InlineData("UserLocal", "2025-12-31T23:59:59-12:00", "2026-01-01")]
    [InlineData("UserLocal", "2025-12-31T23:59:59+00:00", "2025-12-31")]
    [InlineData("TimeZoneIndependent", "2026-01-01T00:00:00+14:00", "2026-01-01")]
    [InlineData("TimeZoneIndependent", "2025-12-31T23:59:59-12:00", "2025-12-31")]
    public void ADate_IsTheSameDayForValidationTheWriterAndTheBaseline(string behaviour, string opened, string day)
    {
        var columns = Columns(behaviour);
        var staged = new Dictionary<string, object?> { ["sprk_openeddate"] = opened };
        var accepted = new AcceptedRow(new StagedRowPosition(0, 1), "7", null, null, staged);
        var bound = RowBinder.Bind(staged, columns, new Dictionary<string, ParentLookup>(), new Dictionary<string, ParentTarget>());
        bound.Refusals.Should().BeEmpty();
        var stored = new Entity(Matters);
        stored.Attributes.AddRange(bound.Columns);

        foreach (var (cutoff, holds) in new[] { (DateOnly.Parse(day), true), (DateOnly.Parse(day).AddDays(1), false) })
        {
            var stamps = OnOrAfter("dontMonitorWhen", cutoff);
            var lives = OnOrAfter("liveWhen", cutoff);

            (PolicyStep.MonitoringOf(stamps, Matters, accepted, columns, new ReferenceTexts()) is RowMonitoring.DontMonitor).Should().Be(holds);
            DontMonitorStamp.IsDecidedFor(stamps, Matters, bound.Columns!, new ReferenceTexts()).Should().Be(holds);
            (PolicyStep.MonitoringOf(lives, Matters, accepted, columns, new ReferenceTexts()) is RowMonitoring.Live).Should().Be(holds);
            lives.IsLive(Matters, RowFacts.FromValues(lives, Matters, lives.Columns.ColumnsOf(Matters)!,
                stored.GetAttributeValue<object?>, new ReferenceTexts(), column => new InvalidOperationException(column))).IsLive.Should().Be(holds);
        }
    }

    [Theory]
    [InlineData("DateTime", null, "2026-03-01T00:00:00+00:00")]
    [InlineData("DateTime", "Another", "2026-03-01T00:00:00+00:00")]
    [InlineData("String", "DateOnly", "2026-03-01T00:00:00+00:00")]
    [InlineData("DateTime", "DateOnly", "2026-03-01")]
    public void ADateOfWhichTheStoredValueIsNotKnown_IsUndecided_AndTheLoadRefusesTheRow(string type, string? behaviour, string opened)
    {
        var columns = Columns(behaviour, type);
        var staged = new Dictionary<string, object?> { ["sprk_openeddate"] = opened };

        foreach (var rules in new[] { "dontMonitorWhen", "liveWhen" })
        {
            PolicyStep.MonitoringOf(OnOrAfter(rules, new DateOnly(2026, 1, 1)), Matters, new AcceptedRow(new StagedRowPosition(0, 1), "7", null, null, staged), columns, new ReferenceTexts())
                .Should().Be(RowMonitoring.Undecided);
        }

        if (type == "DateTime")
        {
            RowBinder.Bind(staged, columns, new Dictionary<string, ParentLookup>(), new Dictionary<string, ParentTarget>()).Refusals.Should().ContainSingle();
        }
    }

    [Fact]
    public void ARowWithoutTheDate_IsDecided_WhateverTheColumnIs() =>
        PolicyStep.MonitoringOf(OnOrAfter("liveWhen", new DateOnly(2026, 1, 1)), Matters,
            new AcceptedRow(new StagedRowPosition(0, 1), "7", null, null, new Dictionary<string, object?> { ["sprk_openeddate"] = " " }),
            new Dictionary<string, ColumnMetadata>(), new ReferenceTexts()).Should().Be(RowMonitoring.Baselined);

    private static Task<PolicyOutcome> DecideAsync(string? stored) => new PolicyStep(Catalog, Schema()).DecideAsync(stored, NoLists, CancellationToken.None);

    /// <summary>An environment in which every status column of the catalog is one.</summary>
    private static ReadOnlyDataverse Schema()
    {
        var schema = new ReadOnlyDataverse();
        foreach (var table in Catalog.Tables)
        {
            foreach (var column in Catalog.ColumnsOf(table)!.Where(column => column.Value is TriggerPolicyColumnKind.Status))
            {
                schema.Column(table, column.Key, 1, 2);
            }
        }

        return schema;
    }

    private static MappingDefinition Mapping(MappingEntity[] entities, params CodeList[] lists) => new()
    {
        Name = "Sample",
        Source = new MappingSource("legacy-ipms", "csv", new Dictionary<string, string>()),
        Entities = entities,
        CodeLists = lists.ToDictionary(list => list.Name),
    };

    // ---- codes on a lookup ----

    public static IEnumerable<object[]> LookupCases => ReferenceCodeCase.All.Keys.Select(name => new object[] { name });

    /// <summary>The cases that the bulk writer and the baseline pass judge too.</summary>
    [Theory]
    [MemberData(nameof(LookupCases))]
    public async Task ACodeOnALookup_IsJudgedByTheTextOfItsRow(string name)
    {
        var lookup = ReferenceCodeCase.All[name];
        var (types, id) = lookup.Arrange();
        var row = Accepted((ReferenceCodeCase.Column, id?.ToString("D")));
        var dataverse = new ReadOnlyDataverse { Reads = types.Answer };

        foreach (var (rules, holds) in new[] { ("dontMonitorWhen", RowMonitoring.DontMonitor), ("liveWhen", RowMonitoring.Live) })
        {
            var policy = lookup.PolicyOf(rules);
            var texts = new ReferenceTexts();
            foreach (var (source, named) in PolicyStep.ReferencesOf(policy, Matters, row))
            {
                await texts.ReadAsync(dataverse, source, [named], CancellationToken.None);
            }

            PolicyStep.MonitoringOf(policy, Matters, row, Columns("TimeZoneIndependent"), texts).Should().Be(lookup.Holds switch
            {
                null => RowMonitoring.Undecided,
                true => holds,
                false => RowMonitoring.Baselined,
            });
        }
    }

    [Fact]
    public void ALookupWhoseStagedValueIsNoId_IsUndecided() =>
        PolicyStep.MonitoringOf(
            ReferenceCodeCase.Policy("liveWhen", "in"), Matters, Accepted((ReferenceCodeCase.Column, "Patent")), Columns("TimeZoneIndependent"), new ReferenceTexts())
            .Should().Be(RowMonitoring.Undecided);

    /// <summary>The policy of the request names the code only; what is stored says where it is and has the table's spelling.</summary>
    [Fact]
    public async Task ADocumentThatTestsALookup_IsStoredWithTheMappingsPlaceOfItsCodes()
    {
        var types = new ReferenceTable();
        types.Add("Patent");

        var outcome = await DecideTypeAsync(types, Filling("types", "sprk_code"));

        outcome.Content.ToJsonString().Should().Be("""{"preset":"custom","recordCutoff":null}""");
        outcome.Policy!.ToCanonicalJson().Should().Be(ReferenceCodeCase.Policy("liveWhen", "in").ToCanonicalJson());
    }

    [Theory]
    [InlineData("none", TriggerPolicyValidator.CodeListMissingCode)]
    [InlineData("another column", TriggerPolicyValidator.CodeListMissingCode)]
    [InlineData("another table", TriggerPolicyValidator.CodeListMissingCode)]
    [InlineData("another function", TriggerPolicyValidator.CodeListMissingCode)]
    [InlineData("two match columns", TriggerPolicyValidator.CodeListsDifferCode)]
    [InlineData("two lists of one match column", null)]
    [InlineData("one match column in other letters", null)]
    [InlineData("two lists of one match column in two spellings", null)]
    public async Task ThePlaceOfTheCodes_IsThatOfTheListsThatFillTheColumn(string lists, string? code)
    {
        var types = new ReferenceTable();
        types.Add("Patent");
        var (entity, list) = Filling("types", "sprk_code")[0];

        var outcome = await DecideTypeAsync(types, lists switch
        {
            "none" => [],
            "another column" => [(entity with { Fields = [entity.Fields[0] with { Column = "sprk_practicearea" }] }, list)],
            "another table" => [(entity with { Table = "sprk_project" }, list)],
            "another function" => [(entity with { Fields = [entity.Fields[0] with { Rule = new TransformRule("trim", entity.Fields[0].Rule.Arguments) }] }, list)],
            "two match columns" => [(entity, list), .. Filling("others", "sprk_name")],
            "one match column in other letters" => Filling("types", "sprk_Code"),
            "two lists of one match column in two spellings" => [(entity, list), .. Filling("others", "sprk_Code")],
            _ => [(entity, list), .. Filling("others", "sprk_code")],
        });

        if (code is null)
        {
            outcome.Policy!.CodeColumns.Should().ContainSingle().Which.Source.Column.Should().Be("sprk_code");
            return;
        }

        outcome.Policy.Should().BeNull();
        outcome.Content["code"]!.GetValue<string>().Should().Be("ONBOARDING_TRIGGER_POLICY_INVALID");
        var error = outcome.Content["errors"]!.AsArray().Should().ContainSingle().Which!;
        (error["code"]!.GetValue<string>(), error["table"]!.GetValue<string>(), error["column"]!.GetValue<string>()).Should().Be((code, Matters, "sprk_mattertype"));
    }

    [Fact]
    public async Task ACodeOfAnInactiveRow_IsReported_WithoutTheCode()
    {
        var types = new ReferenceTable();
        types.Add("Patent", active: false);

        var outcome = await DecideTypeAsync(types, Filling("types", "sprk_code"));

        outcome.Policy.Should().BeNull();
        outcome.Content["errors"]!.AsArray().Should().ContainSingle().Which!["code"]!.GetValue<string>().Should().Be(TriggerPolicyValidator.CodeNotFoundCode);
        outcome.Content.ToJsonString().Should().NotContain("Patent").And.NotContain("PATENT");
    }

    /// <summary>A choice and a text have one code for validation and the value that the load writes. Booleans and numbers have too, but no table
    /// has a code column of one, and an id cannot be loaded: a rule on any of the four blocks the report.</summary>
    [Theory]
    [InlineData("Picklist", 7L, "7", true)]
    [InlineData("Status", 1L, "1", true)]
    [InlineData("String", " LIT ", "LIT", true)]
    [InlineData("Memo", "LIT", "LIT", true)]
    [InlineData("Boolean", true, "true", false)]
    [InlineData("Decimal", 7.50, "7.5", false)]
    [InlineData("Integer", 7L, "7", false)]
    [InlineData("Uniqueidentifier", "0c000000-0000-0000-0000-00000000000a", "0c000000-0000-0000-0000-00000000000a", false)]
    public async Task AType_HasOneCodeForValidationAndTheWriter_OrBlocks(string type, object staged, string code, bool accepted)
    {
        const string Column = "sprk_mattertype"; // a code column of the catalog
        var metadata = new ColumnMetadata(Column, type, true, false, 100, MinValue: 0, MaxValue: 1000, OptionValues: [1, 7], IsValidForCreate: true);
        var policy = ImportTriggerPolicy.Parse(
            """{"schemaVersion":1,"default":"baseline","columns":{"sprk_matter":{"sprk_mattertype":"code"}},"tables":{"sprk_matter":{"dontMonitorWhen":[{"name":"r","when":[{"code":"sprk_mattertype","in":["CODE"]}]}]}}}"""
                .Replace("CODE", code, StringComparison.Ordinal));
        var value = staged is double number ? (decimal)number : staged;
        var row = Accepted((Column, value));
        var columns = new Dictionary<string, ColumnMetadata> { [Column] = metadata };
        var bound = RowBinder.Bind(row.Values, columns, new Dictionary<string, ParentLookup>(), new Dictionary<string, ParentTarget>());

        PolicyStep.MonitoringOf(policy, Matters, row, columns, new ReferenceTexts()).Should().Be(RowMonitoring.DontMonitor);
        if (type == "Uniqueidentifier")
        {
            bound.Refusals.Should().ContainSingle("the load writes no such value");
        }
        else
        {
            bound.Refusals.Should().BeEmpty();
            DontMonitorStamp.IsDecidedFor(policy, Matters, bound.Columns!, new ReferenceTexts()).Should().BeTrue();
        }

        var schema = Schema();
        schema.Column(Matters, metadata);
        var outcome = await new PolicyStep(Catalog, schema).DecideAsync(Request(policy.ToCanonicalJson()), NoLists, CancellationToken.None);
        (outcome.Policy is not null).Should().Be(accepted);
        (outcome.Content["errors"]?.AsArray().Select(error => error!["code"]!.GetValue<string>()) ?? [])
            .Should().Equal(accepted ? [] : [TriggerPolicyValidator.CodeTypeUnsupportedCode]);
    }

    private static string Request(string document) => $$"""{"preset":"custom","document":{{document}}}""";

    private static AcceptedRow Accepted(params (string Column, object? Value)[] values) =>
        new(new StagedRowPosition(0, 1), "7", null, null, values.ToDictionary(value => value.Column, value => value.Value));

    /// <summary>What becomes of a request whose one rule tests the matter's type for the code PATENT.</summary>
    private static Task<PolicyOutcome> DecideTypeAsync(ReferenceTable types, (MappingEntity Entity, CodeList List)[] filling)
    {
        var schema = Schema();
        schema.Reads = types.Answer;
        schema.Column(Matters, ReferenceTable.LookupTo("sprk_mattertype"));
        foreach (var column in types.Columns.Values)
        {
            schema.Column(ReferenceTable.Name, column);
        }

        const string Document =
            """{"schemaVersion":1,"default":"baseline","columns":{"sprk_matter":{"sprk_mattertype":"code"}},"tables":{"sprk_matter":{"liveWhen":[{"name":"type","when":[{"code":"sprk_mattertype","in":["PATENT"]}]}]}}}""";
        var mapping = Mapping([.. filling.Select(fill => fill.Entity)], [.. filling.Select(fill => fill.List)]);
        return new PolicyStep(Catalog, schema).DecideAsync(Request(Document), mapping, CancellationToken.None);
    }

    /// <summary>An entity that fills the matter's type by a code list, whose rows are found by <paramref name="matchColumn"/>.</summary>
    private static (MappingEntity Entity, CodeList List)[] Filling(string list, string matchColumn) =>
    [
        (new MappingEntity
        {
            Name = list,
            Table = Matters,
            Source = "CASES",
            Fields = [new FieldRule("sprk_mattertype", new TransformRule("code_list", [new TransformArgument("KIND", null), new TransformArgument(null, list)]))],
        },
        new CodeList
        {
            Name = list,
            Target = new CodeListTarget(CodeListKind.Reference, ReferenceTable.Name, matchColumn),
            Values = new Dictionary<string, object>(),
        }),
    ];

    private static ImportTriggerPolicy OnOrAfter(string rules, DateOnly cutoff) => ImportTriggerPolicy.Parse(
        $$$$"""{"schemaVersion":1,"default":"baseline","columns":{"sprk_matter":{"sprk_openeddate":"date"}},"tables":{"sprk_matter":{"{{{{rules}}}}":[{"name":"r","when":[{"date":"sprk_openeddate","onOrAfter":"{{{{cutoff:yyyy-MM-dd}}}}"}]}]}}}""");

    private static Dictionary<string, ColumnMetadata> Columns(string? behaviour, string type = "DateTime") => new()
    {
        ["sprk_openeddate"] = new("sprk_openeddate", type, true, false, null, IsValidForCreate: true, DateTimeBehavior: behaviour),
    };
}
