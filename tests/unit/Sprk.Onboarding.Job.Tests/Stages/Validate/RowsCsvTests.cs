using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Validate;
using Sprk.Onboarding.Job.Staging;
using Sprk.Onboarding.Job.Tests.Staging;
using Xunit;
using static Sprk.Onboarding.Job.Tests.Stages.Validate.MappedRowsFixture;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>The list of rejected and warned rows (task 034): its lines, their order, and its name.</summary>
public class RowsCsvTests
{
    private const string Heading = "\"table\",\"part\",\"row\",\"source_id\",\"check\",\"severity\",\"code\",\"reason\"\n";

    private readonly InMemoryStagingStore _staging = new();

    private static RowFinding Finding(
        string? sourceId = "a", int part = 0, long row = 1, string table = "sprk_matter", string code = "c", string reason = "r",
        RowFindingSeverity severity = RowFindingSeverity.Rejected) => new(table, At(part, row), sourceId, severity, code, reason);

    private async Task<(StagedRowsCsv Csv, string Text)> WriteAsync(IEnumerable<(string Check, RowFinding Finding)> findings, int inMemory = 1000)
    {
        await using var csv = new RowsCsv(_staging, Batch, inMemory);
        foreach (var (check, finding) in findings)
        {
            await csv.AddAsync(check, finding, CancellationToken.None);
        }

        var stored = await csv.WriteAsync(CancellationToken.None);
        var bytes = _staging.Stored(StagingPaths.RowsFile(Batch, stored.File.Sha256))!;
        stored.File.Should().Be(new StagedTextFile($"rows-{Convert.ToHexStringLower(SHA256.HashData(bytes))}.csv", Convert.ToHexStringLower(SHA256.HashData(bytes))));
        return (stored, Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public async Task WithoutAFinding_ItIsTheHeading()
    {
        var (csv, text) = await WriteAsync([]);

        csv.Rows.Should().Be(0);
        text.Should().Be(Heading);
    }

    [Fact]
    public async Task EveryCellIsQuoted_AndALineEndsWithLf()
    {
        var (csv, text) = await WriteAsync([("schema", Finding(severity: RowFindingSeverity.Warned)), ("volume", Finding(null))]);

        csv.Rows.Should().Be(2);
        text.Should().Be(Heading
            + "\"sprk_matter\",\"0\",\"1\",\"a\",\"schema\",\"warned\",\"c\",\"r\"\n"
            + "\"sprk_matter\",\"0\",\"1\",\"\",\"volume\",\"rejected\",\"c\",\"r\"\n");
    }

    [Theory]
    [InlineData("=1+1", "\"'=1+1\"")]
    [InlineData("+1", "\"'+1\"")]
    [InlineData("-1", "\"'-1\"")]
    [InlineData("@x", "\"'@x\"")]
    [InlineData("\tx", "\"'\tx\"")]
    [InlineData("\rx", "\"'\rx\"")]
    [InlineData("a=1", "\"a=1\"")]
    [InlineData("a\"b", "\"a\"\"b\"")]
    [InlineData("a\nb,\"\r\nc", "\"a\nb,\"\"\r\nc\"")]
    [InlineData("=\"x\"", "\"'=\"\"x\"\"\"")]
    [InlineData("\u00fc", "\"\u00fc\"")]
    public async Task ACell_IsNoFormula_AndKeepsItsQuotesAndBreaks(string sourceId, string cell)
    {
        var (_, text) = await WriteAsync([("schema", Finding(sourceId))]);

        text.Should().Be(Heading + $"\"sprk_matter\",\"0\",\"1\",{cell},\"schema\",\"rejected\",\"c\",\"r\"\n");
    }

    [Fact]
    public async Task AReasonIsNoFormulaEither()
    {
        var (_, text) = await WriteAsync([("schema", Finding(reason: "=x"))]);

        text.Should().EndWith(",\"'=x\"\n");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(1000)]
    public async Task Lines_StandByTablePartRowCheckAndCode_HoweverTheyWereGivenAndHowManyAreHeld(int inMemory)
    {
        var findings = (from table in new[] { "contact", "sprk_matter" }
                        from part in new[] { 0, 2, 10 }
                        from row in new[] { 1L, 2, 11 }
                        from check in new[] { "schema", "volume" }
                        from code in new[] { "a", "b" }
                        select (check, Finding($"{table}{part}{row}", part, row, table, code))).ToList();
        var expected = Heading + string.Concat(findings.Select(line =>
            $"\"{line.Item2.Table}\",\"{line.Item2.Position.Part}\",\"{line.Item2.Position.RowNumber}\",\"{line.Item2.SourceId}\",\"{line.check}\",\"rejected\",\"{line.Item2.Code}\",\"r\"\n"));
        var shuffled = findings.ToArray();
        new Random(34).Shuffle(shuffled);

        var (csv, text) = await WriteAsync(shuffled, inMemory);

        text.Should().Be(expected);
        csv.Rows.Should().Be(findings.Count);
    }

    [Fact]
    public async Task FindingsThatDifferInTheReasonOnly_AreInOneOrder_AndBothKept()
    {
        var first = await WriteAsync([("schema", Finding(reason: "x")), ("schema", Finding(null, reason: "y"))]);
        var second = await WriteAsync([("schema", Finding(null, reason: "y")), ("schema", Finding(reason: "x"))], inMemory: 1);

        second.Csv.Should().Be(first.Csv);
        first.Csv.Rows.Should().Be(2);
    }
}
