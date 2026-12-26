using System.Data.SqlTypes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Sources;
using Sprk.Onboarding.Job.Sources.Csv;
using Sprk.Onboarding.Job.Sources.Excel;
using Sprk.Onboarding.Job.Sources.Json;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Sources;

/// <summary>One text form for a value, whatever the format, because source keys are made from it (task 031, task 032 review).</summary>
public class SourceValueTests
{
    [Fact]
    public async Task SourceKey_OfTheSameValues_IsTheSameThroughCsvExcelJsonAndSql()
    {
        var files = new InMemorySourceFiles()
            .Add("csv.csv", "number,date,text\n1234,2026-02-01,Acme Ltd\n")
            .Add("book.xlsx", Workbooks.One(
                [Xl.Text("number"), Xl.Text("date"), Xl.Text("text")],
                [Xl.Number("1234.0"), Xl.Number("46054", Workbooks.Date), Xl.Text("Acme Ltd")]))
            .Add("json.json", "[{\"number\":1234.0,\"date\":\"2026-02-01\",\"text\":\"Acme Ltd\"}]");

        var csv = await KeysAsync(new CsvSourceAdapter(files, NullLogger<CsvSourceAdapter>.Instance), "csv");
        var excel = await KeysAsync(new ExcelSourceAdapter(files, NullLogger<ExcelSourceAdapter>.Instance), "Sheet1");
        var json = await KeysAsync(new JsonSourceAdapter(files, NullLogger<JsonSourceAdapter>.Instance), "json");

        var database = new FakeSqlSource()
            .Table("values", [("number", "decimal"), ("date", "date"), ("text", "nvarchar")], [new SqlDecimal(1234.0m), new DateTime(2026, 2, 1), "Acme Ltd"]);
        var sql = await KeysAsync(database.Adapter(), "values", ("database", "legacy"));

        csv.Should().Equal("1234", "2026-02-01", "Acme Ltd");
        excel.Should().Equal(csv);
        json.Should().Equal(csv);
        sql.Should().Equal(csv);
    }

    [Theory]
    [InlineData(false, "yyyy-MM-dd", "2026-02-01", "2026-02-01T00:00:00+00:00")]
    [InlineData(true, "yyyy-MM-ddTHH:mm:ss", "2026-02-01T00:00:00", "2026-02-01T00:00:00+00:00")]
    public void Date_BothShapes_AreReadByParseDate(bool showsTime, string format, string expected, string parsed)
    {
        var text = SourceText.Date(new DateTime(2026, 2, 1), showsTime);

        text.Should().Be(expected);
        new ParseDateFunction().Apply([text, format, "UTC"]).Value.Should().Be(parsed);
    }

    [Theory]
    [InlineData("1234", "1234")]
    [InlineData("1.50", "1.5")]
    [InlineData("100", "100")]
    [InlineData("-0.0", "0")]
    [InlineData("-12.30", "-12.3")]
    [InlineData("1E+3", "1000")]
    [InlineData("25e-4", "0.0025")]
    [InlineData("79228162514264337593543950335", "79228162514264337593543950335")]
    [InlineData("79228162514264337593543950336", null)]
    [InlineData("0.12345678901234567890123456789", null)] // decimal would round it
    [InlineData("1e400", null)]
    [InlineData("twelve", null)]
    public void Number_IsPlainDecimal_AndNeverRounded(string written, string? expected) => SourceText.Number(written).Should().Be(expected);

    [Theory]
    [InlineData("1234.5599999999999", "1234.56")]
    [InlineData("12345678901234567", "12345678901234567")] // a whole number keeps its digits
    public void ExcelNumber_ShortensOnlyTheLongFormOfAFraction(string written, string expected) =>
        SourceText.ExcelNumber(written).Should().Be(expected);

    private static async Task<List<object?>> KeysAsync(ISourceAdapter adapter, string set, params (string Name, string Value)[] options)
    {
        var row = (await adapter.RowsAsync(set, options)).Single();
        var key = new SourceKeyFunction();
        return [.. row.Cells().Select(value => key.Apply([value]).Value)];
    }
}
