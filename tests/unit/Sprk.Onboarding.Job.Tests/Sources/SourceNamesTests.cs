using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Sources;
using Sprk.Onboarding.Job.Sources.Canonical;
using Sprk.Onboarding.Job.Sources.Csv;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Sources;

/// <summary>
/// Task 042 slice 4: what a refused source says about where, for the note a person reads. Never a value, also when a file has no header and
/// its first line, a row, is taken for one.
/// </summary>
public sealed class SourceNamesTests
{
    private const string Value = "Zebra-Value";

    [Theory]
    [InlineData("id,Name,name\nZebra-Value,2,3\n", "header-repeated", "2|3")]
    [InlineData("id,,name\nZebra-Value,2,3\n", "header-empty", "2")]
    [InlineData("id,\"name\nZebra-Value,2\n", "header-unreadable", "")]
    // A file without a header: its first line is a row.
    [InlineData("Zebra-Value,Zebra-Value,7\n", "header-repeated", "1|2")]
    [InlineData("Zebra-Value,,7\n", "header-empty", "2")]
    [InlineData("Zebra-Value,\uFFFD\n", "header-unreadable", null)]
    [InlineData("Zebra-Value,\"7\n", "header-unreadable", "")]
    public async Task Csv_NamesTheFile_AndGivesColumnsByPosition(string text, string code, string? positions)
    {
        var files = new InMemorySourceFiles().Add("people.csv", text);

        var refusal = await RefusalAsync(() => CsvOf(files).SetsAsync());

        Of(refusal).Should().Be((code, "people.csv", "", ""));
        if (positions is not null)
        {
            string.Join('|', refusal.Names.ColumnPositions).Should().Be(positions);
        }

        All(refusal).Should().NotContain(name => name.Contains(Value));
    }

    [Fact]
    public async Task TwoFilesOfOneSet_AreBothNamed()
    {
        var files = new InMemorySourceFiles().Add("people.csv", "a\n1\n").Add("old/People.txt", "a\n2\n");

        var refusal = await RefusalAsync(() => CsvOf(files).SetsAsync());

        refusal.Names.Files.Should().BeEquivalentTo("people.csv", "old/People.txt");
        refusal.Names.Sets.Should().BeEquivalentTo("people", "People");
    }

    [Fact]
    public async Task AnUnknownSet_IsNamed()
    {
        var files = new InMemorySourceFiles().Add("people.csv", "a\n1\n");

        Of(await RefusalAsync(() => CsvOf(files).RowsAsync("animals"))).Should().Be(("set-unknown", "", "animals", ""));
    }

    [Theory]
    [InlineData("seperator", "x")]
    [InlineData("delimiter", "two")]
    public async Task AnOption_IsNamed_WithoutWhatItHolds(string option, string value)
    {
        var files = new InMemorySourceFiles().Add("people.csv", "a\n1\n");

        var refusal = await RefusalAsync(() => CsvOf(files).SetsAsync([(option, value)]));

        refusal.Names.Options.Should().Equal(option);
        All(refusal).Should().BeEmpty();
    }

    [Fact]
    public async Task Sql_NamesTheTable_AndGivesTheColumnWithoutARuleByPosition()
    {
        var odd = new FakeSqlSource().Table("matter", [("id", "int"), ("odd", "geography")]);
        var one = new FakeSqlSource().Table("matter", [("id", "int")]);

        var refusal = await RefusalAsync(() => odd.Adapter().SetsAsync(("database", "legacy")));
        Of(refusal).Should().Be(("column-type-unsupported", "", "matter", ""));
        refusal.Names.ColumnPositions.Should().Equal(2);
        Of(await RefusalAsync(() => one.Adapter().SetsAsync(("database", "legacy"), ("tables", "party")))).Should().Be(("table-unknown", "", "party", ""));
    }

    [Fact]
    public async Task Canonical_WithoutAHeader_NamesTheMissingColumnsOfTheFormatOnly()
    {
        var registry = new TableDescriptorRegistry(TableDescriptorFile.Embedded(), RecordInvariants.Entries);
        var table = registry.All[0];
        var files = new InMemorySourceFiles().Add("t.csv", "Zebra-Value,7\n")
            .Add("manifest.json", $"{{\"formatVersion\":1,\"sourceSystem\":\"{SourceAdapterTestExtensions.SourceSystem}\",\"tables\":[{{\"table\":\"{table.Table}\",\"file\":\"t.csv\",\"rows\":1}}]}}");
        var adapter = new CanonicalFormatSourceAdapter(files, registry, NullLogger<CanonicalFormatSourceAdapter>.Instance);

        var refusal = await RefusalAsync(() => adapter.SetsAsync());

        refusal.Code.Should().Be("columns-differ");
        refusal.Names.Columns.Should().Equal(CanonicalFormatGenerator.Columns(table));
        All(refusal).Should().NotContain(name => name.Contains(Value));
    }

    [Fact]
    public void TheNotesCodes_AreTheSourcesCodes() =>
        typeof(SourceErrorCodes).GetFields().Select(field => (string)field.GetRawConstantValue()!).Should().BeEquivalentTo(ExtractRefusalNote.Codes);

    private static CsvSourceAdapter CsvOf(InMemorySourceFiles files) => new(files, NullLogger<CsvSourceAdapter>.Instance);

    private static async Task<SourceReadException> RefusalAsync(Func<Task> act) => (await act.Should().ThrowAsync<SourceReadException>()).Which;

    private static IEnumerable<string> All(SourceReadException refusal) => [.. refusal.Names.Files, .. refusal.Names.Sets, .. refusal.Names.Columns];

    private static (string Code, string Files, string Sets, string Columns) Of(SourceReadException refusal) =>
        (refusal.Code, string.Join('|', refusal.Names.Files), string.Join('|', refusal.Names.Sets), string.Join('|', refusal.Names.Columns));
}
