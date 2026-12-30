using System.Text.Json.Nodes;
using FluentAssertions;
using Json.Schema;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Sources;
using Sprk.Onboarding.Job.Sources.Canonical;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Sources;

/// <summary>The <c>canonical</c> source (task 031, spec FR-12): a manifest and one CSV file per table.</summary>
public class CanonicalFormatSourceAdapterTests
{
    private static readonly TableDescriptorRegistry Tables = new(TableDescriptorFile.Embedded(), RecordInvariants.Entries);

    private readonly InMemorySourceFiles _files = new();

    private CanonicalFormatSourceAdapter Adapter => new(_files, Tables, NullLogger<CanonicalFormatSourceAdapter>.Instance);

    /// <summary>The columns as the format states them, from the descriptor itself.</summary>
    private static string[] ColumnsOf(TableDescriptor table) =>
        ["sprk_sourceid", .. table.Columns, .. table.ParentLookups.Select(l => l.Column)];

    private static string Csv(IReadOnlyList<string> columns, int rows) =>
        string.Join(',', columns) + "\r\n" + string.Concat(Enumerable.Range(1, rows).Select(r => $"id-{r}{new string(',', columns.Count - 1)}\r\n"));

    private static JsonObject Manifest(params (string Table, string File, int Rows)[] tables) => new()
    {
        ["formatVersion"] = 1,
        ["sourceSystem"] = SourceAdapterTestExtensions.SourceSystem,
        ["tables"] = new JsonArray([.. tables.Select(t => new JsonObject { ["table"] = t.Table, ["file"] = t.File, ["rows"] = t.Rows })]),
    };

    private JsonObject AddExportOfEveryTable()
    {
        foreach (var table in Tables.All)
        {
            _files.Add($"{table.Table}.csv", Csv(ColumnsOf(table), 2));
        }

        var manifest = Manifest([.. Tables.All.Select(t => (t.Table, $"{t.Table}.csv", 2))]);
        _files.Add("manifest.json", manifest.ToJsonString());
        return manifest;
    }

    [Fact]
    public async Task Read_AnExportOfEveryTable_GivesOneSetPerDescriptor_WithItsColumns()
    {
        AddExportOfEveryTable();

        var sets = await Adapter.SetsAsync();

        sets.Select(s => s.Name).Should().BeEquivalentTo(Tables.Tables);
        sets.Should().OnlyContain(s => !s.ColumnsFromData, "the format names every column");
        foreach (var table in Tables.All)
        {
            sets.Single(s => s.Name == table.Table).Columns.Should().Equal(ColumnsOf(table));
            var rows = await Adapter.RowsAsync(table.Table);
            rows.Select(r => r.Values["sprk_sourceid"]).Should().Equal("id-1", "id-2");
            rows.Should().OnlyContain(r => r.Error == null && r.Values.Count == ColumnsOf(table).Length);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task StreamRows_RowCountThatDiffersFromTheManifest_EndsWithARowError(int stated)
    {
        var table = Tables.All[0];
        _files.Add("t.csv", Csv(ColumnsOf(table), 2)).Add("manifest.json", Manifest((table.Table, "t.csv", stated)).ToJsonString());

        var rows = await Adapter.RowsAsync(table.Table);

        rows.Select(r => r.Error?.Code).Should().Equal(null, null, SourceErrorCodes.RowCountDiffers);
        rows[^1].RowNumber.Should().Be(3);
        rows[^1].Error!.Reason.Should().Contain($"states {stated} rows").And.Contain("holds 2");
    }

    [Theory]
    [InlineData("no-manifest", SourceErrorCodes.FileMissing, "manifest.json")]
    [InlineData("no-file", SourceErrorCodes.FileMissing, "second.csv")]
    [InlineData("unknown-table", SourceErrorCodes.TableUnknown, "sprk_unknown")]
    [InlineData("table-twice", SourceErrorCodes.ManifestInvalid, "twice")]
    [InlineData("file-in-a-folder", SourceErrorCodes.ManifestInvalid, "without a folder")]
    [InlineData("version", SourceErrorCodes.ManifestInvalid, "format version")]
    [InlineData("source-system", SourceErrorCodes.ManifestInvalid, "'sourceSystem'")]
    [InlineData("other-source-system", "source-system-differs", "'sourceSystem'")]
    [InlineData("unknown-member", SourceErrorCodes.ManifestInvalid, "Line 1")]
    [InlineData("no-table", SourceErrorCodes.ManifestInvalid, "no table")]
    [InlineData("column-missing", SourceErrorCodes.ColumnsDiffer, "Missing: 'sprk_sourceid'")]
    [InlineData("column-added", SourceErrorCodes.ColumnsDiffer, "Not in the format: 'colour'")]
    [InlineData("columns-reordered", SourceErrorCodes.ColumnsDiffer, "order")]
    public async Task Read_ExportThatIsNotTheFormat_IsRefusedBeforeAnyRow(string fault, string code, string named)
    {
        var (first, second) = (Tables.All[0], Tables.All[1]);
        var columns = ColumnsOf(second);
        var manifest = Manifest((first.Table, "first.csv", 1), (second.Table, "second.csv", 1));
        var entry = manifest["tables"]![1]!.AsObject();
        switch (fault)
        {
            case "unknown-table": entry["table"] = "sprk_unknown"; break;
            case "table-twice": entry["table"] = first.Table; break;
            case "file-in-a-folder": entry["file"] = "../other/second.csv"; break;
            case "version": manifest["formatVersion"] = 2; break;
            case "source-system": manifest["sourceSystem"] = "Sample System"; break;
            case "other-source-system": manifest["sourceSystem"] = "another-system"; break;
            case "unknown-member": entry["sheet"] = "x"; break;
            case "no-table": manifest["tables"] = new JsonArray(); break;
            case "column-missing": columns = columns[1..]; break;
            case "column-added": columns = [.. columns, "colour"]; break;
            case "columns-reordered": columns = [columns[1], columns[0], .. columns[2..]]; break;
        }

        _files.Add("first.csv", Csv(ColumnsOf(first), 1));
        if (fault != "no-file")
        {
            _files.Add("second.csv", Csv(columns, 1));
        }

        if (fault != "no-manifest")
        {
            _files.Add("manifest.json", manifest.ToJsonString());
        }

        var schema = async () => await Adapter.SetsAsync();
        var rows = async () => await Adapter.RowsAsync(first.Table);

        var error = (await schema.Should().ThrowAsync<SourceReadException>()).Which;
        error.Code.Should().Be(code);
        error.Message.Should().Contain(named).And.NotContain("another-system");
        (await rows.Should().ThrowAsync<SourceReadException>()).Which.Code.Should().Be(code);
        _files.OpenStreams.Should().Be(0);
    }

    [Fact]
    public async Task Read_AnyOption_FailsNamingIt()
    {
        AddExportOfEveryTable();

        var act = async () => await Adapter.SetsAsync(("delimiter", ";"));

        (await act.Should().ThrowAsync<SourceReadException>()).Which.Message.Should().Contain("'delimiter'");
    }

    [Fact]
    public void ManifestSchema_TakesWhatTheAdapterTakes_AndRefusesAnUnknownTableOrAFolder()
    {
        var schema = JsonSchema.FromText(CanonicalFormatGenerator.Schema(Tables));
        var good = AddExportOfEveryTable();
        var unknown = Manifest(("sprk_unknown", "a.csv", 1));
        var folder = Manifest((Tables.All[0].Table, "a/b.csv", 1));

        schema.Evaluate(good).IsValid.Should().BeTrue();
        schema.Evaluate(unknown).IsValid.Should().BeFalse();
        schema.Evaluate(folder).IsValid.Should().BeFalse();
    }
}
