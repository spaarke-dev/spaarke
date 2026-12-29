using System.Text.Json.Nodes;
using FluentAssertions;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Stages.Extract;
using Sprk.Onboarding.Job.Stages.Map;
using Sprk.Onboarding.Job.Stages.Validate;
using Sprk.Onboarding.Job.Stages.Validate.Checks;
using Sprk.Onboarding.Job.Staging;
using Sprk.Onboarding.Job.Tests.Staging;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>Task 034: the counts of extract, profile and map agree, or the section blocks and names the difference.</summary>
public class VolumeCheckTests
{
    private static readonly Guid Batch = MappedRowsFixture.Batch;
    private static readonly Guid Extract = MappedRowsFixture.ExtractRun;

    private readonly InMemoryStagingStore _staging = new();

    private MappedEntityCounts Entity { get; set; } = new("matters", "set_001", In: 5, Filtered: 2, Mapped: 3, WithFieldError: 0, AbsentColumns: []);

    private long TableRows { get; set; } = 3;

    private ExtractedSet Set { get; set; } = new("set_001", "CASES", ["CASE_ID"], Rows: 5, Errors: 0);

    private JsonObject Profile { get; set; } = Profiled(5, 0);

    private MappingDefinition Definition { get; set; } = ValidationContexts.Definition(ValidationContexts.Entity("matters", MappedRowsFixture.Table));

    private static readonly ExtractedSet OtherSet = new("set_002", "PEOPLE", ["PERSON_ID"], Rows: 0, Errors: 0);

    private static EntityQuality Quality(bool allOrNothing) => new(allOrNothing, [], []);

    private void AddOtherSetToTheProfile() =>
        Profile["generic"]!["sets"]!.AsArray().Add(new JsonObject { ["key"] = "set_002", ["name"] = "PEOPLE", ["rows"] = 0L, ["errors"] = 0L });

    private void AddOtherTable(bool allOrNothing)
    {
        OtherTable = new MappedTableCounts("contact", 0, 0, [new MappedEntityCounts("people", "set_002", 0, 0, 0, 0, [])]);
        Definition = ValidationContexts.Definition([.. Definition.Entities, ValidationContexts.Entity("people", "contact", "PEOPLE")]) with
        {
            QualityRules = new Dictionary<string, EntityQuality> { ["people"] = Quality(allOrNothing) },
        };
    }

    private static JsonObject Profiled(long rows, long errors) => new()
    {
        ["generic"] = new JsonObject
        {
            ["sets"] = new JsonArray(new JsonObject { ["key"] = "set_001", ["name"] = "CASES", ["rows"] = rows, ["errors"] = errors, ["columns"] = new JsonArray() }),
        },
    };

    /// <summary>A second table with an entity of its own, whose source set has no row.</summary>
    private MappedTableCounts? OtherTable { get; set; }

    /// <summary>A second entity of the first table, whose source set has no row.</summary>
    private MappedEntityCounts? SecondEntity { get; set; }

    private Task<ValidationCheckResult> CheckAsync() => new VolumeCheck(new ExtractReader(_staging)).CheckAsync(
        new ValidationContext(
            Batch,
            Definition,
            new MappingSummary
            {
                MapRunId = MappedRowsFixture.MapRun,
                ExtractRunId = Extract,
                MappingVersion = 1,
                MappingHash = MappedRowsFixture.Hash,
                Tables =
                [
                    new MappedTableCounts(MappedRowsFixture.Table, 1, TableRows, SecondEntity is { } second ? [Entity, second] : [Entity]),
                    .. OtherTable is { } other ? new[] { other } : [],
                ],
            },
            new ExtractSummary { RunId = Extract, MappingVersion = 1, Sets = OtherTable is null && SecondEntity is null ? [Set] : [Set, OtherSet] },
            Profile),
        _ => throw new InvalidOperationException("The check names no row."),
        CancellationToken.None);

    /// <summary>Stages unreadable rows, and makes the summary and the profile state as many as <paramref name="stated"/>.</summary>
    private async Task ErrorsAsync(long? stated = null, params string[] codes)
    {
        await _staging.WriteRowsAsync(
            Batch, StagingArea.Raw, StagingPaths.ExtractTable(Extract, "errors"), 0,
            codes.Select((code, row) => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
            {
                ["set"] = "set_001",
                ["row"] = (long)row,
                ["code"] = code,
                ["reason"] = "Sample reason.",
            }).ToAsyncEnumerable());
        Set = Set with { Errors = stated ?? codes.Length };
        Profile = Profiled(5, Set.Errors);
    }

    [Fact]
    public async Task CountsThatAgree_DoNotBlock()
    {
        var result = await CheckAsync();

        result.Blocks.Should().BeFalse();
        result.Content["differences"]!["total"]!.GetValue<long>().Should().Be(0);
        result.Content["entities"]!["entries"]!.ToJsonString().Should().Be(
            """[{"entity":"matters","table":"sprk_matter","set":"CASES","in":5,"filtered":2,"mapped":3,"withFieldError":0}]""");
    }

    [Theory]
    [InlineData("rows filtered and mapped")]
    [InlineData("rows of the source set")]
    [InlineData("rows of the table")]
    [InlineData("rows in the profile")]
    [InlineData("unreadable rows in the profile")]
    [InlineData("entity of the mapping")]
    public async Task ACountThatDiffers_BlocksAndIsNamed(string what)
    {
        switch (what)
        {
            case "rows filtered and mapped":
                Entity = Entity with { Filtered = 1 };
                break;
            case "rows of the source set":
                (Set, Profile) = (Set with { Rows = 6 }, Profiled(6, 0));
                break;
            case "rows of the table":
                TableRows = 4;
                break;
            case "rows in the profile":
                Profile = Profiled(4, 0);
                break;
            case "unreadable rows in the profile":
                Profile = Profiled(5, 1);
                break;
            default:
                Definition = ValidationContexts.Definition([.. Definition.Entities, ValidationContexts.Entity("patents", MappedRowsFixture.Table)]);
                break;
        }

        var result = await CheckAsync();

        result.Blocks.Should().BeTrue();
        result.Content["differences"]!["entries"]!.AsArray().Should().ContainSingle().Which!["what"]!.GetValue<string>().Should().Be(what);
    }

    [Fact]
    public async Task ASetTheExtractOrTheProfileDoesNotHave_Blocks()
    {
        Entity = Entity with { Set = "set_002" };
        (await CheckAsync()).Blocks.Should().BeTrue();

        Entity = Entity with { Set = "set_001" };
        Profile = [];
        (await CheckAsync()).Content["differences"]!["total"]!.GetValue<long>().Should().Be(2);
    }

    [Theory]
    [InlineData("json-rest-unread", true)]
    [InlineData("row-count-differs", true)]
    [InlineData("sample-cell-error", false)]
    public async Task AnUnreadableRow_IsCounted_AndBlocksWhenItStandsForOthers(string code, bool blocks)
    {
        await ErrorsAsync(null, code, code);

        var result = await CheckAsync();

        result.Blocks.Should().Be(blocks);
        result.Content["unreadable"]!.ToJsonString().Should().Be(
            $$"""[{"set":"CASES","code":"{{code}}","count":2,"rowsMissing":{{(blocks ? "true" : "false")}}}]""");
    }

    [Theory]
    [InlineData("cell-error", true)]
    [InlineData("encoding-invalid", true)]
    [InlineData("cell-error", false)]
    public async Task AnUnreadableRow_OfASetThatAnAllOrNothingTableReads_Blocks(string code, bool allOrNothing)
    {
        Definition = Definition with { QualityRules = new Dictionary<string, EntityQuality> { ["matters"] = Quality(allOrNothing) } };
        await ErrorsAsync(null, code);

        var result = await CheckAsync();

        result.Blocks.Should().Be(allOrNothing);
        result.Content["differences"]!["total"]!.GetValue<long>().Should().Be(0);
    }

    [Fact]
    public async Task AnUnreadableRow_Blocks_WhenAnotherEntityMarksTheTableAllOrNothing()
    {
        SecondEntity = new MappedEntityCounts("patents", "set_002", 0, 0, 0, 0, []);
        Definition = ValidationContexts.Definition([.. Definition.Entities, ValidationContexts.Entity("patents", MappedRowsFixture.Table)]) with
        {
            QualityRules = new Dictionary<string, EntityQuality> { ["patents"] = Quality(true) },
        };
        await ErrorsAsync(null, "cell-error");
        AddOtherSetToTheProfile();

        var result = await CheckAsync();

        result.Content["differences"]!["total"]!.GetValue<long>().Should().Be(0);
        result.Blocks.Should().BeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnUnreadableRow_OfASetThatNoAllOrNothingTableReads_DoesNotBlock(bool otherIsAllOrNothing)
    {
        AddOtherTable(otherIsAllOrNothing);
        await ErrorsAsync(null, "cell-error");
        AddOtherSetToTheProfile();

        var result = await CheckAsync();

        result.Content["differences"]!["total"]!.GetValue<long>().Should().Be(0);
        result.Blocks.Should().BeFalse();
    }

    [Fact]
    public async Task UnreadableRows_AreListedPerSet_ByRowNumberAndCode_WithoutAValue()
    {
        await ErrorsAsync(null, "cell-error", "column-count");

        var result = await CheckAsync();

        result.Content["unreadableRows"]!.ToJsonString().Should().Be(
            """[{"set":"CASES","rows":{"total":2,"entries":[{"row":0,"code":"cell-error"},{"row":1,"code":"column-count"}]}}]""");
        result.Content.ToJsonString().Should().NotContain("Sample reason");
    }

    [Fact]
    public async Task UnreadableRows_AreListedUpToTheBound_AndCountedInFull()
    {
        await ErrorsAsync(null, [.. Enumerable.Repeat("cell-error", ReportList.MaxEntries + 1)]);

        var rows = (await CheckAsync()).Content["unreadableRows"]![0]!["rows"]!;

        (rows["total"]!.GetValue<long>(), rows["entries"]!.AsArray().Count).Should().Be((ReportList.MaxEntries + 1L, ReportList.MaxEntries));
    }

    [Fact]
    public async Task TheCountsOfUnreadableRows_AreInOrdinalOrder()
    {
        // A linguistic order places "alpha" first.
        await ErrorsAsync(null, "alpha-code", "Zeta-code");

        var result = await CheckAsync();

        result.Content["unreadable"]!.AsArray().Select(count => count!["code"]!.GetValue<string>()).Should().Equal("Zeta-code", "alpha-code");
    }

    [Fact]
    public async Task ErrorRowsThatAreNotThoseStated_AreRefused()
    {
        await ErrorsAsync(3, "sample-cell-error");

        (await FluentActions.Awaiting(CheckAsync).Should().ThrowAsync<StageRefusedException>()).Which.Code.Should().Be(StageCodes.StagedRowsDiffer);
    }

    [Fact]
    public async Task AnAbsentColumn_IsAWarningOfItsEntity()
    {
        Entity = Entity with { AbsentColumns = ["TITLE", "OPENED"] };

        var result = await CheckAsync();

        result.Blocks.Should().BeFalse();
        result.Content["warnings"]!["entries"]!.ToJsonString().Should().Be("""[{"entity":"matters","absentColumns":["TITLE","OPENED"]}]""");
    }
}
