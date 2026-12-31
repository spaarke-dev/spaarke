using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Onboarding.Job.Sources;
using Sprk.Onboarding.Job.Sources.Csv;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Sources;

/// <summary>
/// Task 042 slice 4: what a refused source says about where, for the note a person reads. Files, sets and columns by name; never a value,
/// an option, or a text of a server.
/// </summary>
public sealed class SourceNamesTests
{
    private const string Value = "Zebra-Value";

    [Theory]
    [InlineData("id,Name,name\nZebra-Value,2,3\n", "header-repeated", "name")]
    [InlineData("id,,name\nZebra-Value,2,3\n", "header-empty", null)]
    [InlineData("id,\"name\nZebra-Value,2\n", "header-unreadable", null)]
    public async Task Csv_NamesTheFile_AndTheRepeatedColumn(string text, string code, string? column)
    {
        var files = new InMemorySourceFiles().Add("people.csv", text);

        var refusal = await RefusalAsync(() => CsvOf(files).SetsAsync());

        Of(refusal).Should().Be((code, "people.csv", "", column ?? ""));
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
    public async Task AnOption_IsNotNamed(string option, string value)
    {
        var files = new InMemorySourceFiles().Add("people.csv", "a\n1\n");

        All(await RefusalAsync(() => CsvOf(files).SetsAsync([(option, value)]))).Should().BeEmpty();
    }

    [Fact]
    public async Task Sql_NamesTheTable_AndTheColumnWithoutARule_NotItsType()
    {
        var odd = new FakeSqlSource().Table("matter", [("id", "int"), ("odd", "geography")]);
        var one = new FakeSqlSource().Table("matter", [("id", "int")]);

        Of(await RefusalAsync(() => odd.Adapter().SetsAsync(("database", "legacy")))).Should().Be(("column-type-unsupported", "", "matter", "odd"));
        Of(await RefusalAsync(() => one.Adapter().SetsAsync(("database", "legacy"), ("tables", "party")))).Should().Be(("table-unknown", "", "party", ""));
    }

    private static CsvSourceAdapter CsvOf(InMemorySourceFiles files) => new(files, NullLogger<CsvSourceAdapter>.Instance);

    private static async Task<SourceReadException> RefusalAsync(Func<Task> act) => (await act.Should().ThrowAsync<SourceReadException>()).Which;

    private static IEnumerable<string> All(SourceReadException refusal) => [.. refusal.Names.Files, .. refusal.Names.Sets, .. refusal.Names.Columns];

    private static (string Code, string Files, string Sets, string Columns) Of(SourceReadException refusal) =>
        (refusal.Code, string.Join('|', refusal.Names.Files), string.Join('|', refusal.Names.Sets), string.Join('|', refusal.Names.Columns));
}
