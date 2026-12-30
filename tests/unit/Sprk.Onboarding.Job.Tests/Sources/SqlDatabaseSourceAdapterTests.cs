using System.Data;
using System.Data.SqlTypes;
using System.Xml;
using FluentAssertions;
using Microsoft.Data.SqlClient;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Sources;
using Sprk.Onboarding.Job.Sources.Sql;
using Sprk.Onboarding.Job.Tests.Staging;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Sources;

/// <summary>The sql adapter over a database in memory; no server is asked (task 031).</summary>
public class SqlDatabaseSourceAdapterTests
{
    private const string Secret = "Zq9Secret";

    private static readonly (string, string) Database = ("database", "legacy");

    // Every call gives the same rows again, as a table does.
    private static FakeSqlSource Matters(params object?[][] rows) =>
        new FakeSqlSource().Table("matter", [("id", "int"), ("title", "nvarchar")], rows.Length > 0 ? rows : [[1, "a"], [2, "b"], [3, "c"]]);

    [Theory]
    [InlineData("server")]
    [InlineData("Server")]
    [InlineData("connectionString")]
    [InlineData("user")]
    [InlineData("password")]
    [InlineData("authentication")]
    public async Task Options_ThatNameAServerACredentialOrNothingKnown_AreRefusedBeforeAnyConnection(string option)
    {
        var database = Matters();
        var adapter = database.Adapter();

        var schema = () => adapter.SetsAsync(Database, (option, "other.database.windows.net"));
        var rows = () => adapter.RowsAsync("matter", Database, (option, "other.database.windows.net"));

        (await schema.Should().ThrowAsync<SourceReadException>()).Which.Code.Should().Be("option-unknown");
        (await rows.Should().ThrowAsync<SourceReadException>()).Which.Code.Should().Be("option-unknown");
        database.ConnectionStrings.Should().BeEmpty();
    }

    [Theory]
    [InlineData("database", " ")]
    [InlineData("database", "a\nb")]
    [InlineData("schema", "")]
    [InlineData("tables", "matter,")]
    [InlineData("tables", "matter,matter")]
    public async Task Options_WithAValueThatIsNoName_AreRefused(string option, string value)
    {
        var options = new Dictionary<string, string> { ["database"] = "legacy", [option] = value };

        var act = () => Matters().Adapter().ReadSchemaAsync(new SourceReference(InMemorySourceFiles.Location, options, "sample"), CancellationToken.None);

        (await act.Should().ThrowAsync<SourceReadException>()).Which.Code.Should().Be("option-invalid");
    }

    [Fact]
    public async Task Options_WithoutADatabase_AreRefused()
    {
        var act = () => Matters().Adapter().SetsAsync();

        (await act.Should().ThrowAsync<SourceReadException>()).Which.Code.Should().Be("option-invalid");
    }

    [Theory]
    [InlineData(null, "sql-server-missing")]
    [InlineData("", "sql-server-missing")]
    [InlineData("tcp:x.database.windows.net", "sql-server-invalid")]
    [InlineData("https://x.database.windows.net", "sql-server-invalid")]
    [InlineData("x.database.windows.net,1433", "sql-server-invalid")]
    [InlineData("x.database.windows.net:1433", "sql-server-invalid")]
    [InlineData(@"x.database.windows.net\instance", "sql-server-invalid")]
    [InlineData("x.database.windows.net;User ID=a", "sql-server-invalid")]
    [InlineData(" x.database.windows.net", "sql-server-invalid")]
    [InlineData("x.database.windows.net\n", "sql-server-invalid")]
    [InlineData("-x.database.windows.net", "sql-server-invalid")]
    [InlineData("database.windows.net", "sql-server-invalid")]
    [InlineData("x.database.windows.net.example.com", "sql-server-invalid")]
    [InlineData("x-database.windows.net", "sql-server-invalid")]
    [InlineData("\u212A.database.windows.net", "sql-server-invalid")] // the Kelvin sign looks like a K
    public async Task Server_ThatIsNoBareAzureSqlHostName_IsRefusedBeforeAnyConnection(string? server, string code)
    {
        var database = Matters();

        var act = () => database.Adapter(new SqlSourceOptions { Server = server }).SetsAsync(Database);

        var refused = (await act.Should().ThrowAsync<SourceReadException>()).Which;
        refused.Code.Should().Be(code);
        if (!string.IsNullOrEmpty(server) && !SqlSourceOptions.ServerSuffix.Contains(server, StringComparison.Ordinal))
        {
            refused.Message.Should().NotContain(server);
        }

        database.ConnectionStrings.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0, 600)]
    [InlineData(301, 600)]
    [InlineData(60, 0)]
    [InlineData(60, 86_401)]
    public async Task TimeLimits_OutsideTheirRange_AreRefused(int connect, int command)
    {
        var options = new SqlSourceOptions { Server = "x.database.windows.net", ConnectTimeoutSeconds = connect, CommandTimeoutSeconds = command };

        var act = () => Matters().Adapter(options).SetsAsync(Database);

        (await act.Should().ThrowAsync<SourceReadException>()).Which.Code.Should().Be("sql-configuration-invalid");
    }

    [Fact]
    public async Task Connection_GoesToTheJobsServer_EncryptedReadOnlyAndWithoutACredential()
    {
        var database = Matters();
        var options = new SqlSourceOptions { Server = "X-1.privatelink.Database.Windows.Net", ConnectTimeoutSeconds = 45, CommandTimeoutSeconds = 900 };

        await database.Adapter(options).SetsAsync(Database);

        var built = new SqlConnectionStringBuilder(database.ConnectionStrings.Single());
        built.DataSource.Should().Be(options.Server);
        built.InitialCatalog.Should().Be("legacy");
        built.Encrypt.Should().Be(SqlConnectionEncryptOption.Mandatory);
        built.TrustServerCertificate.Should().BeFalse();
        built.ApplicationIntent.Should().Be(ApplicationIntent.ReadOnly);
        built.ConnectTimeout.Should().Be(45);
        built.CommandTimeout.Should().Be(900);
        built.Password.Should().BeEmpty();
        built.UserID.Should().BeEmpty();
        built.Authentication.Should().Be(SqlAuthenticationMethod.NotSpecified);
        database.Commands.Single().CommandTimeout.Should().Be(900);
    }

    [Fact]
    public async Task Connection_ForADatabaseNameThatHoldsSettings_KeepsItOneName()
    {
        var database = Matters();
        const string name = "legacy;Data Source=other.example.com;Password=x";

        await database.Adapter().SetsAsync(("database", name));

        var built = new SqlConnectionStringBuilder(database.ConnectionStrings.Single());
        built.InitialCatalog.Should().Be(name);
        built.DataSource.Should().Be("example.database.windows.net");
        built.Password.Should().BeEmpty();
    }

    [Fact]
    public async Task EntraConnections_AskTheJobsCredentialForTheSqlScope_ThroughOneCallback()
    {
        var credential = new FakeCredential();
        var connect = SqlSourceConnections.Entra(() => credential);
        var text = SqlSourceConnections.ConnectionString(new SqlSourceOptions { Server = "x.database.windows.net" }, "legacy");

        using var first = (SqlConnection)connect(text);
        using var second = (SqlConnection)connect(text);
        var token = await first.AccessTokenCallback!(null!, CancellationToken.None);

        token.AccessToken.Should().Be("synthetic-token");
        credential.Scopes.Should().Equal("https://database.windows.net/.default");
        second.AccessTokenCallback.Should().BeSameAs(first.AccessTokenCallback, "another delegate would mean another pool");
    }

    [Fact]
    public async Task Schema_ListsTablesInNameOrder_WithoutBinaryColumns()
    {
        var database = new FakeSqlSource()
            .Table("party", [("name", "nvarchar"), ("photo", "varbinary"), ("stamp", "timestamp"), ("born", "date")])
            .Table("Matter", [("id", "int")])
            .Table("blobs", [("content", "image")])
            .Table("other", "audit", [("id", "int", null)], () => []);

        var sets = await database.Adapter().SetsAsync(Database);

        sets.Select(set => set.Name).Should().Equal("Matter", "party");
        sets[1].Columns.Should().Equal("name", "born");
        sets.Should().OnlyContain(set => !set.ColumnsFromData, "the catalog names every column");
        var command = database.Commands.Single();
        command.CommandText.Should().Be(SqlSourceQueries.Catalog);
        command.Parameters["@schema"].Value.Should().Be("dbo");
        command.Parameters["@table"].Value.Should().Be(DBNull.Value);
        database.Connections.Should().OnlyContain(connection => connection.Closed);
    }

    [Fact]
    public async Task Rows_SelectTheCatalogsOwnNamesInBrackets_InPrimaryKeyOrder()
    {
        var database = new FakeSqlSource().Table(
            "My]Schema", "Odd] Name",
            [("a]b", "nvarchar", null), ("id", "int", 2), ("part", "int", 1), ("raw", "varbinary", 3)],
            () => [["x", 2, 1]]);

        var rows = await database.Adapter().RowsAsync("Odd] Name", Database, ("schema", "my]schema"));

        database.Commands[^1].CommandText.Should().Be(
            "SELECT [a]]b], [id], [part] FROM [My]]Schema].[Odd]] Name] ORDER BY [part], [id], [raw]");
        rows.Single().Cells().Should().Equal("x", "2", "1");
    }

    [Fact]
    public async Task Rows_OfATableWithoutAPrimaryKey_AreNotOrdered()
    {
        var database = Matters();

        await database.Adapter().RowsAsync("matter", Database);

        database.Commands[^1].CommandText.Should().Be("SELECT [id], [title] FROM [dbo].[matter]");
    }

    [Theory]
    [InlineData("MATTER")]
    [InlineData("matter]; DROP TABLE matter --")]
    public async Task Rows_OfANameTheCatalogDidNotGive_AreNotQueried(string set)
    {
        var database = Matters();

        var act = () => database.Adapter().RowsAsync(set, Database);

        (await act.Should().ThrowAsync<SourceReadException>()).Which.Code.Should().Be("set-unknown");
        database.Commands.Should().OnlyContain(command => command.CommandText == SqlSourceQueries.Catalog);
        database.Commands.Single().Parameters["@table"].Value.Should().Be(set);
    }

    [Fact]
    public async Task Tables_Listed_AreTheOnlySets_AndAnUnknownOneIsRefused()
    {
        var database = new FakeSqlSource()
            .Table("matter", [("id", "int")])
            .Table("party", [("id", "int")])
            .Table("shape", [("area", "geometry")]);
        var adapter = database.Adapter();

        (await adapter.SetsAsync(Database, ("tables", "party, matter"))).Select(set => set.Name).Should().Equal("matter", "party");
        var unknown = () => adapter.SetsAsync(Database, ("tables", "matter,Party"));
        var unlisted = () => adapter.RowsAsync("shape", Database, ("tables", "matter"));

        (await unknown.Should().ThrowAsync<SourceReadException>()).Which.Code.Should().Be("table-unknown");
        (await unlisted.Should().ThrowAsync<SourceReadException>()).Which.Code.Should().Be("set-unknown");
    }

    [Theory]
    [InlineData("sql_variant")]
    [InlineData("hierarchyid")]
    [InlineData("geography")]
    [InlineData("json")]
    public async Task Column_OfATypeWithoutARule_RefusesTheSchemaNamingIt(string type)
    {
        var database = new FakeSqlSource().Table("matter", [("id", "int"), ("odd", type)]);

        var act = () => database.Adapter().SetsAsync(Database);

        var refused = (await act.Should().ThrowAsync<SourceReadException>()).Which;
        refused.Code.Should().Be("column-type-unsupported");
        refused.Message.Should().Contain("'odd'").And.Contain($"'{type}'");
    }

    [Theory]
    [InlineData("nvarchar", "  00123 ", "  00123 ")]
    [InlineData("xml", "<a/>", "<a/>")]
    [InlineData("char", "", null)]
    [InlineData("int", -2147483648, "-2147483648")]
    [InlineData("tinyint", (byte)7, "7")]
    [InlineData("bigint", 9223372036854775807L, "9223372036854775807")]
    [InlineData("float", 1234.56, "1234.56")]
    [InlineData("float", 100.0, "100")]
    [InlineData("float", 1E+20, "100000000000000000000")]
    [InlineData("real", 0.1f, "0.1")]
    [InlineData("bit", true, "true")]
    [InlineData("bit", false, "false")]
    public async Task Value_OfAType_IsItsOneText(string type, object value, string? expected) =>
        (await ValueAsync(type, value)).Values["v"].Should().Be(expected);

    [Fact]
    public async Task Values_ThatNoAttributeCanState_HaveTheirOneText()
    {
        var day = new DateTime(2026, 2, 1);

        (await ValueAsync("decimal", SqlDecimal.Parse("1234.500000000000000000000000000000"))).Values["v"].Should().Be("1234.5");
        (await ValueAsync("numeric", SqlDecimal.Parse("-100"))).Values["v"].Should().Be("-100");
        (await ValueAsync("money", 1234.5000m)).Values["v"].Should().Be("1234.5");
        (await ValueAsync("smallmoney", -0.0100m)).Values["v"].Should().Be("-0.01");
        (await ValueAsync("date", day)).Values["v"].Should().Be("2026-02-01");
        (await ValueAsync("datetime", day)).Values["v"].Should().Be("2026-02-01T00:00:00");
        (await ValueAsync("datetime2", day.AddTicks(1))).Values["v"].Should().Be("2026-02-01T00:00:00.0000001");
        (await ValueAsync("smalldatetime", day.AddHours(13))).Values["v"].Should().Be("2026-02-01T13:00:00");
        (await ValueAsync("datetimeoffset", new DateTimeOffset(day.AddHours(9), TimeSpan.FromMinutes(-330)))).Values["v"]
            .Should().Be("2026-02-01T09:00:00-05:30");
        (await ValueAsync("time", new TimeSpan(0, 23, 5, 9, 500))).Values["v"].Should().Be("23:05:09.5");
        (await ValueAsync("uniqueidentifier", Guid.Parse("0A1B2C3D-4E5F-6071-8293-A4B5C6D7E8F9"))).Values["v"]
            .Should().Be("0a1b2c3d-4e5f-6071-8293-a4b5c6d7e8f9");
        (await ValueAsync("int", null)).Values["v"].Should().BeNull();
    }

    public static TheoryData<string, object> TooManyDigits => new()
    {
        { "decimal", SqlDecimal.Parse("0.12345678901234567890123456789012") },
        { "decimal", SqlDecimal.Parse("99999999999999999999999999999999999999") },
        { "float", 1E-30 },
        { "float", 1E+40 },
        { "real", 3E+38f },
    };

    [Theory]
    [MemberData(nameof(TooManyDigits))]
    public async Task Number_WithMoreDigitsThanCanBeKept_IsARowError_NeverRounded(string type, object value)
    {
        var row = await ValueAsync(type, value);

        row.Values.Should().BeEmpty();
        row.Error!.Code.Should().Be("number-too-long");
        row.Error.Reason.Should().Be("Row 1: the column 'v' holds a number with more digits than can be kept.");
    }

    [Theory]
    [InlineData("a_xD83D_")] // escaped: an attribute cannot hold half of a pair
    [InlineData("_xDE00__xD83D_")]
    [InlineData("a_xFFFD_b")]
    public async Task Text_WithAHalfPairOrAReplacementCharacter_IsARowError(string text)
    {
        var row = await ValueAsync("nvarchar", XmlConvert.DecodeName(text));

        row.Error!.Code.Should().Be("encoding-invalid");
        row.Error.Reason.Should().StartWith("Row 1: the column 'v'");
        row.Values.Should().BeEmpty();
    }

    [Fact]
    public async Task Text_WithAPairOverTheEndOfAPiece_IsKept()
    {
        var text = new string('a', 8191) + "\U0001F600";

        (await ValueAsync("nvarchar", text)).Values["v"].Should().Be(text);
    }

    [Fact]
    public async Task Column_WhoseNameIsNoText_RefusesTheSchema()
    {
        var act = () => new FakeSqlSource().Table("matter", [("id\uD83D", "int")]).Adapter().SetsAsync(Database);

        (await act.Should().ThrowAsync<SourceReadException>()).Which.Code.Should().Be("header-unreadable");
    }

    [Fact]
    public async Task Text_OverTheLimit_IsARowError_ReadNoFurtherThanTheLimit_AndTheNextRowIsRead()
    {
        var longest = new string('x', SqlSourceValues.MaxTextLength);
        var database = new FakeSqlSource().Table("t", [("v", "nvarchar"), ("id", "int")], [longest + longest, 1], [longest, 2]);

        var rows = await database.Adapter().RowsAsync("t", Database);

        rows[0].Error!.Code.Should().Be("cell-too-long");
        rows[1].Values["v"].Should().Be(longest);
        rows[1].RowNumber.Should().Be(2);
        database.Readers.Single().CharsRead.Should().BeLessThan(2 * (long)SqlSourceValues.MaxTextLength + 2 * 8192);
    }

    [Fact]
    public async Task Rows_AreStreamedSequentially_OneAtATime_AndClosedAtTheEnd()
    {
        var database = Matters();
        var logs = new TestLogs();
        var adapter = database.Adapter(logger: logs.For<SqlDatabaseSourceAdapter>());
        var source = SourceAdapterTestExtensions.Source(Database);

        await foreach (var row in adapter.StreamRowsAsync(source, "matter", CancellationToken.None))
        {
            database.Readers.Single().RowsRead.Should().Be((int)row.RowNumber, "no row is read ahead");
        }

        var command = database.Commands[^1];
        command.Behavior.Should().HaveFlag(CommandBehavior.SequentialAccess);
        command.Cancelled.Should().Be(0);
        database.Readers.Single().Disposed.Should().BeTrue();
        database.Connections.Should().OnlyContain(connection => connection.Closed);
        logs.Lines.Should().ContainSingle().Which.Should().Contain("Rows=3");
    }

    [Fact]
    public async Task Rows_LeftHalfWay_CancelTheCommandBeforeTheReaderCloses()
    {
        var database = Matters();

        await foreach (var row in database.Adapter().StreamRowsAsync(SourceAdapterTestExtensions.Source(Database), "matter", CancellationToken.None))
        {
            break;
        }

        database.Commands[^1].Cancelled.Should().Be(1);
        database.Readers.Single().RowsRead.Should().Be(1);
        database.Readers.Single().Disposed.Should().BeTrue();
        database.Connections.Should().OnlyContain(connection => connection.Closed);
    }

    [Fact]
    public async Task Rows_Cancelled_StopAsCancellation_AndCloseEverything()
    {
        var database = Matters();
        using var cancel = new CancellationTokenSource();

        var act = async () =>
        {
            await foreach (var row in database.Adapter().StreamRowsAsync(SourceAdapterTestExtensions.Source(Database), "matter", cancel.Token))
            {
                await cancel.CancelAsync();
            }
        };

        await act.Should().ThrowAsync<OperationCanceledException>();
        database.Commands[^1].Cancelled.Should().Be(1);
        database.Readers.Single().Disposed.Should().BeTrue();
        database.Connections.Should().OnlyContain(connection => connection.Closed);
    }

    [Theory]
    [InlineData("open", "sql-connect-failed")]
    [InlineData("catalog", "sql-query-failed")]
    [InlineData("select", "sql-query-failed")]
    [InlineData("row", "sql-query-failed")]
    public async Task Failure_OfTheServer_LeavesACodeAndNothingItSaid(string at, string code)
    {
        var database = new FakeSqlSource().Table($"T{Secret}", [($"c{Secret}", "int")], [1], [2]);
        var error = new FakeDbException($"Login failed for '{Secret}' on server {Secret}; value {Secret}");
        database.OpenFails = at == "open" ? error : null;
        database.QueryFails = at == "catalog" ? ("sys.tables", error) : at == "select" ? ("FROM [dbo]", error) : null;
        database.ReadFails = at == "row" ? (1, error) : null;
        var logs = new TestLogs();

        var act = () => database.Adapter(logger: logs.For<SqlDatabaseSourceAdapter>()).RowsAsync($"T{Secret}", ("database", Secret));

        var refused = (await act.Should().ThrowAsync<SourceReadException>()).Which;
        refused.Code.Should().Be(code);
        refused.InnerException.Should().BeNull();
        refused.ToString().Should().NotContain(Secret);
        logs.Lines.Should().Contain(line => line.Contains(code, StringComparison.Ordinal));
        logs.Lines.Should().NotContain(line => line.Contains(Secret, StringComparison.OrdinalIgnoreCase));
        database.Connections.Should().OnlyContain(connection => connection.Closed);
    }

    [Fact]
    public async Task Failure_WithASqlException_LogsItsNumberAndNoneOfItsText()
    {
        // A closed port on this machine: the driver's own exception, with no server asked.
        var logs = new TestLogs();
        var adapter = new SqlDatabaseSourceAdapter(
            () => new SqlSourceOptions { Server = "example.database.windows.net" },
            _ => new SqlConnection("Data Source=tcp:127.0.0.1,1;Connect Timeout=2;Connect Retry Count=0"),
            logs.For<SqlDatabaseSourceAdapter>());

        var act = () => adapter.SetsAsync(Database);

        (await act.Should().ThrowAsync<SourceReadException>()).Which.Code.Should().Be("sql-connect-failed");
        logs.Lines.Should().ContainSingle().Which.Should().MatchRegex("SourceCode=sql-connect-failed SqlNumber=-?[0-9]+$").And.NotContain("127.0.0.1");
    }

    [Fact]
    public async Task Calls_ToTheServer_AreNotTraced_BecauseATraceNamesItAndQuotesItsErrors()
    {
        var database = Matters();
        var adapter = database.Adapter();

        await adapter.SetsAsync(Database);
        await adapter.RowsAsync("matter", Database);

        // Two connections, two catalog queries, one select and its four reads.
        database.Untraced.Should().HaveCount(9).And.OnlyContain(untraced => untraced);
        OpenTelemetry.Sdk.SuppressInstrumentation.Should().BeFalse("tracing is off for those calls only");
    }

    private static async Task<SourceRow> ValueAsync(string type, object? value) =>
        (await new FakeSqlSource().Table("t", [("v", type)], [[value]]).Adapter().RowsAsync("t", Database)).Single();
}
