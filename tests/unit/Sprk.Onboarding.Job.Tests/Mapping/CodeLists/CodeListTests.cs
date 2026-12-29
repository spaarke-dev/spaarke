using FluentAssertions;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Mapping.CodeLists;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Staging;
using Sprk.Onboarding.Job.Tests.Stages.Validate;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Mapping.CodeLists;

/// <summary>Task 033 (spec FR-07): source codes become choice values and reference rows, and what the lists lack is counted and reported.</summary>
public sealed class CodeListTests : IDisposable
{
    private const string Lists = """
        mapping:
          name: Sample lists
          source: { system: legacy-ipms, format: csv }
          entities:
            sprk_matter:
              source: CASES
              fields:
                sprk_sourceid: { fn: source_key, args: [CASE_ID] }
                statuscode: { fn: code_list, args: [STATE, { const: status }] }
                sprk_mattertype: { fn: code_list, args: [TYPE, { const: matter_type }] }
          codeLists:
            status:
              target: { kind: choice, table: sprk_matter, column: statuscode }
              values: { OPEN: 1, SHUT: 2, "7": 2 }
              unmapped: reject
            matter_type:
              target: { kind: reference, table: sprk_mattertype_ref, matchColumn: sprk_code }
              values: { PAT: Patent, TM: trademark, UM: Patent }
              default: Other
              ignoreCase: true
            unused:
              target: { kind: reference, table: sprk_practicearea_ref, matchColumn: sprk_code }
              values: { X: Anything }
              unmapped: reject
        """;

    private static readonly Guid Batch = Guid.Parse("03300000-0000-4000-8000-000000000001");
    private static readonly Guid MapRun = Guid.Parse("03300000-0000-4000-8000-0000000000a1");
    private static readonly Guid LaterMapRun = Guid.Parse("03300000-0000-4000-8000-0000000000a2");

    private readonly MappingFixture _fixture = new();
    private readonly Guid _patent;
    private readonly Guid _trademark;
    private readonly Guid _other;

    public CodeListTests()
    {
        Dataverse.Column("sprk_matter", "statuscode", 1, 2);
        Dataverse.Column("sprk_mattertype_ref", "sprk_code");
        _patent = Dataverse.Row("sprk_mattertype_ref", "sprk_code", "Patent");
        _trademark = Dataverse.Row("sprk_mattertype_ref", "sprk_code", "Trademark");
        _other = Dataverse.Row("sprk_mattertype_ref", "sprk_code", "Other");
    }

    public void Dispose()
    {
        Dataverse.Writes.Should().BeEmpty("the code lists only read (FR-01)");
        _fixture.Dispose();
    }

    private ReadOnlyDataverse Dataverse => _fixture.Dataverse;

    private CodeListTranslator Translator => _fixture.Get<CodeListTranslator>();

    private MappingDefinition Definition(string yaml)
    {
        var result = _fixture.Loader.Load(yaml);
        result.Errors.Should().BeEmpty();
        return result.Definition!;
    }

    private Task<IReadOnlyList<CodeListError>> PrepareAsync(string yaml = Lists) => Translator.PrepareAsync(Definition(yaml), CancellationToken.None);

    private TransformResult Apply(string list, object? value) => _fixture.Functions.Find("code_list")!.Apply([value, list]);

    private async Task<ValidationCheckResult> CheckAsync(Guid mapRun) => await _fixture.Get<ValidationCheckRegistry>().Find("unmappedCodeValues")!
        .CheckAsync(
            ValidationContexts.Of(Batch, mapRun),
            _ => throw new InvalidOperationException("The failed field is the map stage's finding."), CancellationToken.None);

    private Task WriteAsync(Guid mapRun) => _fixture.Get<CodeListCounts>().WriteAsync(_fixture.Staging, Batch, mapRun, CancellationToken.None);

    private async Task<ValidationCheckResult> WriteAndCheckAsync()
    {
        await WriteAsync(MapRun);
        return await CheckAsync(MapRun);
    }

    [Fact]
    public async Task Apply_ListedValue_GivesTheChoiceValueOrTheRowsId()
    {
        (await PrepareAsync()).Should().BeEmpty();

        Apply("status", "OPEN").Should().Be(TransformResult.Of(1L));
        Apply("status", " SHUT ").Value.Should().Be(2L);
        Apply("status", 7L).Value.Should().Be(2L, "a value is looked up as text");
        Apply("matter_type", "PAT").Should().Be(TransformResult.Of(_patent.ToString("D")));
        Apply("matter_type", "tm").Value.Should().Be(_trademark.ToString("D"), "the list and the reference table compare without regard to case");
    }

    [Fact]
    public async Task Apply_UnlistedValue_TakesTheDefaultOrFailsTheRow()
    {
        await PrepareAsync();

        Apply("matter_type", "Widget").Should().Be(TransformResult.Of(_other.ToString("D")));
        var failed = Apply("status", "open"); // the list compares exactly
        failed.ErrorCode.Should().Be("code-unmapped");
        failed.Value.Should().BeNull();
        failed.Reason.Should().Be("The value is not in the code list 'status'.");
    }

    [Fact]
    public async Task Apply_MissingOrBlankValue_GivesNoCodeAndCountsAsBlankPerList()
    {
        await PrepareAsync();

        foreach (var value in new[] { null, "", "  " })
        {
            Apply("status", value).Should().Be(TransformResult.Of(null));
            Apply("matter_type", value).Value.Should().BeNull("a missing value takes no default");
        }

        Apply("status", "");

        var result = await WriteAndCheckAsync();
        result.Content.ToJsonString().Should().Be(
            """{"matter_type":{"unmapped":[],"defaulted":[],"blank":3},"status":{"unmapped":[],"defaulted":[],"blank":4}}""");
        result.Blocks.Should().BeFalse("a blank value is no unmapped one");
    }

    [Fact]
    public async Task CheckAsync_EveryValueListed_HasAnEmptySection()
    {
        await PrepareAsync();
        Apply("status", "OPEN");

        var result = await WriteAndCheckAsync();

        result.Content.ToJsonString().Should().Be("{}");
        result.Blocks.Should().BeFalse();
    }

    [Fact]
    public async Task Apply_ListNotReady_Throws()
    {
        FluentActions.Invoking(() => Apply("status", "OPEN")).Should().Throw<InvalidOperationException>();

        await PrepareAsync();

        FluentActions.Invoking(() => Apply("unused", "X")).Should().Throw<InvalidOperationException>("no rule uses the list");
    }

    [Fact]
    public async Task PrepareAsync_ReadsWhatTheUsedListsNeed_Once()
    {
        await PrepareAsync();

        Dataverse.MetadataReads.Should().Equal("sprk_mattertype_ref", "sprk_matter");
        var query = Dataverse.Queries.Should().ContainSingle().Subject;
        (query.Table, query.Column).Should().Be(("sprk_mattertype_ref", "sprk_code"));
        query.Values.Should().BeEquivalentTo("Patent", "trademark", "Other");
    }

    [Fact]
    public async Task PrepareAsync_RowsOnSeveralPages_AreAllRead()
    {
        Dataverse.RowsPerPage = 1;

        (await PrepareAsync()).Should().BeEmpty();
        Dataverse.Queries.Select(query => query.Page).Should().Equal(1, 2, 3);

        Dataverse.Row("sprk_mattertype_ref", "sprk_code", "patent");
        (await PrepareAsync()).Should().ContainSingle("the second row stands on the last page").Which.Target.Should().Be("Patent");
    }

    [Fact]
    public async Task PrepareAsync_TargetsDataverseLacks_AreReportedTogetherAndNothingIsMapped()
    {
        Dataverse.Row("sprk_mattertype_ref", "sprk_code", "PATENT");
        var yaml = Lists
            .Replace("SHUT: 2,", "SHUT: 3, TEXT: \"2\",", StringComparison.Ordinal)
            .Replace("unmapped: reject", "default: 1.5", StringComparison.Ordinal)
            .Replace("TM: trademark", "TM: Design", StringComparison.Ordinal);

        var errors = await PrepareAsync(yaml);

        errors.Select(error => (error.List, error.Target)).Should().BeEquivalentTo(new (string, object?)[]
        {
            ("status", 3L), ("status", "2"), ("status", 1.5m), ("matter_type", "Patent"), ("matter_type", "Design"),
        });
        errors.Single(error => Equals(error.Target, 3L)).Reason.Should().Contain("is no option of");
        errors.Single(error => Equals(error.Target, "2")).Reason.Should().Contain("without quotes");
        errors.Single(error => Equals(error.Target, "Patent")).Reason.Should().StartWith("More than one row");
        errors.Single(error => Equals(error.Target, "Design")).Reason.Should().StartWith("No row");
        errors.Should().OnlyContain(error => !error.Reason.Contains("Patent", StringComparison.Ordinal) && !error.Reason.Contains("Design", StringComparison.Ordinal));
        _fixture.Logs.Lines.Should().ContainSingle().Which.Should().Be("Code lists refused: 5 error(s) in matter_type, status.");
        FluentActions.Invoking(() => Apply("status", "OPEN")).Should().Throw<InvalidOperationException>("nothing is mapped when there is an error");
    }

    [Theory]
    [InlineData("column: statuscode }", "column: sprk_billingstatus }", "sprk_billingstatus", "sprk_billingstatus", "has no column")]
    [InlineData("column: statuscode }", "column: sprk_mattername }", "sprk_mattername", "sprk_mattername", "has no option values")]
    [InlineData("sprk_mattertype_ref, matchColumn: sprk_code", "sprk_mattertype_ref, matchColumn: sprk_label", "statuscode", "sprk_label", "has no column")]
    public async Task PrepareAsync_TargetColumnDataverseLacks_IsAnError(
        string target, string replacement, string filled, string column, string reason)
    {
        Dataverse.Column("sprk_matter", "sprk_mattername");
        var yaml = Lists
            .Replace(target, replacement, StringComparison.Ordinal)
            .Replace("statuscode: { fn", $"{filled}: {{ fn", StringComparison.Ordinal);

        var error = (await PrepareAsync(yaml)).Should().ContainSingle().Subject;

        error.Target.Should().BeNull();
        error.Reason.Should().Contain(reason).And.Contain(column);
        Dataverse.Queries.Should().NotContain(query => query.Column == column);
    }

    [Fact]
    public async Task CheckAsync_UnmappedValues_ListsEachWithItsCountAndBlocks()
    {
        await PrepareAsync();
        foreach (var value in new[] { "lost", "gone", "lost ", "LOST" })
        {
            Apply("status", value);
        }

        Apply("matter_type", "Widget");
        Apply("matter_type", "WIDGET");

        var result = await WriteAndCheckAsync();

        result.Blocks.Should().BeTrue();
        result.Content.ToJsonString().Should().Be(
            """{"matter_type":{"unmapped":[],"defaulted":[{"value":"Widget","count":2}],"blank":0}"""
            + ""","status":{"unmapped":[{"value":"LOST","count":1},{"value":"gone","count":1},{"value":"lost","count":2}],"defaulted":[],"blank":0}}""");
        _fixture.Logs.Lines.Should().NotContain(line => line.Contains("lost", StringComparison.Ordinal) || line.Contains("Widget", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CheckAsync_ValuesThatTookADefault_DoNotBlock()
    {
        await PrepareAsync(Lists.ReplaceLineEndings("\n").Replace("\"7\": 2 }\n      unmapped: reject", "\"7\": 2 }\n      default: 1", StringComparison.Ordinal));
        Apply("status", "lost").Should().Be(TransformResult.Of(1L));

        var result = await WriteAndCheckAsync();

        result.Blocks.Should().BeFalse();
        result.Content.ToJsonString().Should().Be("""{"status":{"unmapped":[],"defaulted":[{"value":"lost","count":1}],"blank":0}}""");
    }

    [Fact]
    public async Task CheckAsync_MoreValuesThanAreKept_CountsTheRowsOfTheOthers_AndStillBlocks()
    {
        await PrepareAsync();
        for (var i = 1; i <= 10_001; i++)
        {
            Apply("status", FormattableString.Invariant($"v{i:D5}"));
            Apply("matter_type", FormattableString.Invariant($"t{i:D5}"));
        }

        Apply("status", "v10001"); // not kept
        Apply("status", "v10002");
        Apply("status", "v00001"); // kept

        var result = await WriteAndCheckAsync();

        result.Blocks.Should().BeTrue();
        var status = result.Content["status"]!;
        var values = status["unmapped"]!.AsArray();
        values.Should().HaveCount(10_000);
        values[0]!.ToJsonString().Should().Be("""{"value":"v00001","count":2}""");
        values[^1]!.ToJsonString().Should().Be("""{"value":"v10000","count":1}""");
        status["leftOut"]!.ToJsonString().Should().Be("""{"unmapped":3}""");
        values.Sum(value => (long)value!["count"]!).Should().Be(10_004 - 3, "with the rows left out it is every row");
        result.Content["matter_type"]!["defaulted"]!.AsArray().Should().HaveCount(10_000, "each list and outcome has its own room");
        result.Content["matter_type"]!["leftOut"]!.ToJsonString().Should().Be("""{"defaulted":1}""");
    }

    [Fact]
    public async Task CheckAsync_AsManyValuesAsAreKept_LeavesNoneOut()
    {
        await PrepareAsync();
        for (var i = 1; i <= 10_000; i++)
        {
            Apply("status", FormattableString.Invariant($"v{i:D5}"));
        }

        var status = (await WriteAndCheckAsync()).Content["status"]!.AsObject();

        status["unmapped"]!.AsArray().Should().HaveCount(10_000);
        status.Should().NotContainKey("leftOut");
    }

    [Fact]
    public async Task CheckAsync_ALongValue_IsKeptShortened_AndSaysSo()
    {
        await PrepareAsync();
        var whole = new string('a', 256);
        var paired = new string('b', 255) + "\U0001F600"; // the pair stands across the cut
        foreach (var value in new[] { whole, whole + "x", whole + "y", paired })
        {
            Apply("status", value);
        }

        var result = await WriteAndCheckAsync();

        result.Blocks.Should().BeTrue();
        result.Content["status"]!["unmapped"]!.ToJsonString().Should().Be(
            $$"""[{"value":"{{whole}}","count":1},{"value":"{{whole}}","count":2,"shortened":true},{"value":"{{paired[..255]}}","count":1,"shortened":true}]""");
    }

    [Fact]
    public async Task CheckAsync_TwoMapRuns_ReadsTheCountsOfTheRunItIsGivenOnly()
    {
        await PrepareAsync();
        Apply("status", "lost");
        await WriteAsync(MapRun);
        Apply("status", "lost");
        await WriteAsync(LaterMapRun);

        (await CheckAsync(LaterMapRun)).Content.ToJsonString().Should().Contain("""{"value":"lost","count":2}""");
        (await CheckAsync(MapRun)).Content.ToJsonString().Should().Contain("""{"value":"lost","count":1}""");
    }

    [Fact]
    public async Task CheckAsync_TheMapRunWroteNoCounts_ThrowsThoughAnOlderRunDid()
    {
        await PrepareAsync();
        Apply("status", "OPEN");
        await WriteAsync(MapRun);

        var check = () => CheckAsync(LaterMapRun);

        (await check.Should().ThrowAsync<StageRefusedException>()).Which.Code.Should().Be(StageCodes.StagedRowsDiffer);
    }

    // A list name stands for a row of counts; a number for the last row that states how many stand before it.
    [Theory]
    [InlineData]
    [InlineData("status")]
    [InlineData("status", 2L)]
    [InlineData(1L, "status")]
    public async Task CheckAsync_CountsThatAreNotWhole_Throws(params object[] stored)
    {
        if (stored.Length > 0)
        {
            var rows = stored.Select(row => row is long stated
                ? new Dictionary<string, object?> { ["rows"] = stated }
                : new Dictionary<string, object?> { ["list"] = row, ["outcome"] = "unmapped", ["value"] = "lost", ["count"] = 1L });
            await _fixture.Staging.WriteRowsAsync(
                Batch, StagingArea.Mapped, StagingPaths.MappedTable(MapRun, "code_list_values"), 0, rows.ToAsyncEnumerable());
        }

        (await FluentActions.Awaiting(() => CheckAsync(MapRun)).Should().ThrowAsync<StageRefusedException>()).Which.Code.Should().Be(StageCodes.StagedRowsDiffer);
    }
}
