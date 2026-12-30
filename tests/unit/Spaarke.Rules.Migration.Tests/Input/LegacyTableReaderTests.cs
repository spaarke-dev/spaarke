using System.Security.Cryptography;
using FluentAssertions;
using Spaarke.Rules.Migration.Input;
using Spaarke.Rules.Migration.Tests.Support;
using Xunit;

namespace Spaarke.Rules.Migration.Tests.Input;

public class LegacyTableReaderTests
{
    [Theory]
    [InlineData("tblAppToken.json")]
    [InlineData("tblUserInfo_dss_tracking.json")]
    [InlineData("Sessions_dss_tracking.json")]
    public void Read_ForAForbiddenFile_ThrowsAndNeverOpensIt(string fileName)
    {
        using var fixture = new LegacyFixture();
        var path = Path.Combine(fixture.Folder, fileName);
        File.WriteAllText(path, "[{\"secret\":\"x\"}]");

        // An exclusive lock makes any attempt to open the file fail with an IOException. The guard
        // must refuse by name first, so the exception is the guard's, never the file system's.
        using var lockStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        var reader = new LegacyTableReader(fixture.Folder);

        var act = () => reader.Read(fileName);

        act.Should().Throw<ForbiddenTableException>();
    }

    [Fact]
    public void Constructor_ForAFolderNamedLikeAForbiddenFile_Throws()
    {
        var act = () => new LegacyTableReader(@"C:\data\tblUserInfo.json");

        act.Should().Throw<ForbiddenTableException>();
    }

    [Theory]
    [InlineData("notes.json")]
    [InlineData("tblRuleDefination_dss_tracking.json")]
    [InlineData("tblruledefination.json")]
    [InlineData(@"..\tblRuleDefination.json")]
    public void Read_ForANameNotOnTheAllowList_ThrowsAndLeavesTheFileAlone(string fileName)
    {
        using var fixture = new LegacyFixture();
        File.WriteAllText(Path.Combine(fixture.Folder, "notes.json"), "[]");
        var reader = new LegacyTableReader(fixture.Folder);

        var act = () => reader.Read(fileName);

        act.Should().Throw<TableNotAllowListedException>();
    }

    [Fact]
    public void Read_ForAnAllowListedTable_ReturnsTheHashRowCountColumnsAndIntegerTypedValues()
    {
        using var fixture = new LegacyFixture();
        fixture.Write(AllowedTables.Operators, new object[] { new { ID = 7, Operator = "EqualTo" }, new { ID = 8, Operator = "NotEqualTo" } });
        var expectedHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(fixture.Folder, AllowedTables.Operators)))).ToLowerInvariant();

        var table = new LegacyTableReader(fixture.Folder).Read(AllowedTables.Operators);

        table.Sha256.Should().Be(expectedHash);
        table.RowCount.Should().Be(2);
        table.Columns.Should().Equal("ID", "Operator");
        table.Rows[0].Long("ID").Should().Be(7, "integer columns must read back as integers, not doubles");
        table.Rows[1].Text("Operator").Should().Be("NotEqualTo");
    }

    [Fact]
    public void Read_WhenOnlyCountingIsRequested_DoesNotMaterialiseRows()
    {
        using var fixture = new LegacyFixture();

        var table = new LegacyTableReader(fixture.Folder).Read(AllowedTables.Conditions, materialiseRows: false);

        table.RowCount.Should().Be(2);
        table.Rows.Should().BeEmpty();
    }

    [Fact]
    public void Read_ForAnAllowListedTableThatIsMissing_ThrowsMissingTable()
    {
        using var fixture = new LegacyFixture();
        fixture.Delete(AllowedTables.Operators);

        var act = () => new LegacyTableReader(fixture.Folder).Read(AllowedTables.Operators);

        act.Should().Throw<MissingTableException>();
    }
}
