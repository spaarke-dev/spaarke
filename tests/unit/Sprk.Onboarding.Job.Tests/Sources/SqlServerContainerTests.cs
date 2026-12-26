using FluentAssertions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Onboarding.Job.Sources;
using Sprk.Onboarding.Job.Sources.Sql;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Sources;

/// <summary>
/// The sql adapter's own queries and value reading against a real SQL Server, in a database this test makes and drops. The server is the
/// one <c>ONBOARDING_SQL_TEST_SERVER</c> names, with Windows sign-in (LocalDB on a developer's machine), or the container of the image
/// workflow, whose password <c>ONBOARDING_SQL_CONTAINER_PASSWORD</c> holds. Without either the tests skip. Only the connection is the
/// test's own: neither server has an Entra sign-in.
/// </summary>
public class SqlServerContainerTests
{
    private const string PasswordVariable = "ONBOARDING_SQL_CONTAINER_PASSWORD";
    private const string ServerVariable = "ONBOARDING_SQL_TEST_SERVER";

    [SkippableFact]
    public async Task EveryReadableType_BecomesItsTextForm()
    {
        await using var database = await Database.CreateAsync(
            """
            CREATE TABLE dbo.[Odd ]] name] (
              id int PRIMARY KEY, big bigint, tiny tinyint, dec38 decimal(20,6), cash money, f float, r real, yes bit,
              d date, dt datetime, dt2 datetime2, dto datetimeoffset(0), t time(0), g uniqueidentifier,
              vc varchar(20), nvc nvarchar(20), empty nvarchar(5), nothing int, x xml, bin varbinary(8), rv rowversion)
            """,
            """
            INSERT dbo.[Odd ]] name] (id, big, tiny, dec38, cash, f, r, yes, d, dt, dt2, dto, t, g, vc, nvc, empty, x, bin)
            VALUES (1, 9007199254740993, 255, 1234.500000, 12.3400, 0.1, 0.1, 1, '20260201', '20260201 13:05:06', '20260201 13:05:06.1234567',
              '2026-02-01T13:05:06+02:00', '13:05:06', 'AABBCCDD-0011-2233-4455-66778899AABB', 'plain', N'é中', N'', '<a>1</a>', 0x01)
            """);

        var set = (await database.Adapter.SetsAsync(("database", database.Name))).Should().ContainSingle().Subject;
        var row = (await database.Adapter.RowsAsync(set.Name, ("database", database.Name))).Should().ContainSingle().Subject;

        set.Name.Should().Be("Odd ] name");
        set.Columns.Should().NotContain(["bin", "rv"], "binary columns are not read");
        row.Error.Should().BeNull();
        row.Values.Keys.Should().Equal(set.Columns);
        row.Values.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["id"] = "1",
            ["big"] = "9007199254740993",
            ["tiny"] = "255",
            ["dec38"] = "1234.5",
            ["cash"] = "12.34",
            ["f"] = "0.1",
            ["r"] = "0.1",
            ["yes"] = "true",
            ["d"] = "2026-02-01",
            ["dt"] = "2026-02-01T13:05:06",
            ["dt2"] = "2026-02-01T13:05:06.1234567",
            ["dto"] = SourceText.DateWithOffset(new DateTimeOffset(2026, 2, 1, 13, 5, 6, TimeSpan.FromHours(2))),
            ["t"] = "13:05:06",
            ["g"] = "aabbccdd-0011-2233-4455-66778899aabb",
            ["vc"] = "plain",
            ["nvc"] = "\u00e9\u4e2d",
            ["empty"] = null,
            ["nothing"] = null,
            ["x"] = "<a>1</a>",
        });
    }

    [SkippableFact]
    public async Task Rows_ComeInPrimaryKeyOrder_AndATooLongTextFailsItsRowOnly()
    {
        await using var database = await Database.CreateAsync(
            "CREATE TABLE dbo.cases (a int, body nvarchar(max), b int, CONSTRAINT pk PRIMARY KEY NONCLUSTERED (b, a))",
            "INSERT dbo.cases VALUES (2, N'last', 9), (1, REPLICATE(CAST(N'a' AS nvarchar(max)), 1048577), 5), (3, N'first', 1)",
            "CREATE VIEW dbo.shown AS SELECT a FROM dbo.cases");

        var sets = await database.Adapter.SetsAsync(("database", database.Name));
        var rows = await database.Adapter.RowsAsync("cases", ("database", database.Name));

        sets.Select(set => set.Name).Should().Equal("cases", "shown");
        rows.Select(row => row.Error?.Code).Should().Equal(null, SourceErrorCodes.CellTooLong, null);
        rows[0].Values["body"].Should().Be("first");
        rows[2].Values["body"].Should().Be("last");
        (await database.Adapter.RowsAsync("shown", ("database", database.Name), ("tables", "shown"))).Should().HaveCount(3);
    }

    [SkippableFact]
    public async Task ALongTable_LeftAfterItsFirstRow_CanBeReadAgain()
    {
        await using var database = await Database.CreateAsync(
            "SELECT TOP (300000) ROW_NUMBER() OVER (ORDER BY (SELECT 1)) AS n, REPLICATE('x', 200) AS filler INTO dbo.long FROM sys.all_columns a CROSS JOIN sys.all_columns b");
        var source = SourceAdapterTestExtensions.Source(("database", database.Name));

        for (var time = 0; time < 3; time++)
        {
            await foreach (var row in database.Adapter.StreamRowsAsync(source, "long", CancellationToken.None))
            {
                row.RowNumber.Should().Be(1);
                break;
            }
        }
    }

    [SkippableFact]
    public async Task Text_WithHalfAPairOrAReplacementCharacter_FailsItsRow_AndAWholePairIsKept()
    {
        const string half = "NCHAR(0xD83D)", pair = "NCHAR(0xD83D) + NCHAR(0xDE00)";
        await using var database = await Database.CreateAsync(
            "CREATE TABLE dbo.notes (id int PRIMARY KEY, short nvarchar(20), long nvarchar(max))",
            $"INSERT dbo.notes VALUES (1, N'a' + {half}, N'x'), (2, N'x', REPLICATE(CAST(N'a' AS nvarchar(max)), 9000) + {half} + N'b')",
            $"INSERT dbo.notes VALUES (3, N'a' + {pair}, REPLICATE(CAST(N'a' AS nvarchar(max)), 8191) + {pair}), (4, NCHAR(0xFFFD), N'x')");

        var rows = await database.Adapter.RowsAsync("notes", ("database", database.Name));

        rows.Select(row => row.Error?.Code).Should().Equal(SourceErrorCodes.EncodingInvalid, SourceErrorCodes.EncodingInvalid, null, SourceErrorCodes.EncodingInvalid);
        rows[2].Cells().Should().Equal("3", "a\U0001F600", new string('a', 8191) + "\U0001F600");
    }

    [SkippableFact]
    public async Task LongTexts_OfSeveralColumnsAndRows_AreReadWhole()
    {
        // Each cell is read piece by piece, and each piece starts where the last one ended: over a row's end, too.
        int[] lengths = [8192, 0, 20_000, 1, 8191, 16_384, 8193, 3];
        await using var database = await Database.CreateAsync(
            [
                "CREATE TABLE dbo.texts (id int PRIMARY KEY, a nvarchar(max), b nvarchar(max), c varchar(max), d ntext, e text, f xml, g varchar(20) COLLATE Latin1_General_100_CI_AS_SC_UTF8)",
                .. lengths.Select((length, i) =>
                    $"INSERT dbo.texts VALUES ({i}, REPLICATE(CAST(N'\u4e2d' AS nvarchar(max)), {length}), REPLICATE(CAST(N'b' AS nvarchar(max)), {length + 5}), "
                    + $"REPLICATE(CAST('\u00e9' AS varchar(max)), {length}), REPLICATE(CAST(N'd' AS nvarchar(max)), {length}), "
                    + $"REPLICATE(CAST('e' AS varchar(max)), {length}), N'<x>' + REPLICATE(CAST(N'f' AS nvarchar(max)), {length + 1}) + N'</x>', N'\u4e2d\u00e9')"),
            ]);

        var rows = await database.Adapter.RowsAsync("texts", ("database", database.Name));

        static string? Text(char c, int length) => length == 0 ? null : new string(c, length);
        rows.Should().HaveCount(lengths.Length).And.OnlyContain(row => row.Error == null);
        rows.Select(row => row.Cells()).Should().BeEquivalentTo(
            lengths.Select((length, i) => new object?[]
            {
                $"{i}", Text('\u4e2d', length), Text('b', length + 5), Text('\u00e9', length), Text('d', length), Text('e', length),
                $"<x>{Text('f', length + 1)}</x>", "\u4e2d\u00e9",
            }),
            options => options.WithStrictOrdering());
    }

    [SkippableFact]
    public async Task Numbers_AtTheEdgeOfWhatIsKept_AreExactOrFailTheirRow()
    {
        await using var database = await Database.CreateAsync(
            "CREATE TABLE dbo.numbers (id int PRIMARY KEY, f float, whole decimal(38,0), part decimal(38,10), small decimal(38,37))",
            """
            INSERT dbo.numbers VALUES
              (1, CAST(0.1E0 AS float) + CAST(0.2E0 AS float), 79228162514264337593543950335, 123456789012345678.0123456789, 1.5),
              (2, -1234567.8901234567E0, -1, -0.0000000001, 0),
              (3, NULL, 79228162514264337593543950336, NULL, NULL),
              (4, NULL, NULL, 1234567890123456789012345678.0123456789, NULL),
              (6, 1E308, NULL, NULL, NULL),
              (7, 5E-300, NULL, NULL, NULL)
            """,
            "INSERT dbo.numbers (id, small) VALUES (5, 1.2345678901234567890123456789012345678)");

        var rows = await database.Adapter.RowsAsync("numbers", ("database", database.Name));

        rows[0].Cells().Should().Equal("1", "0.30000000000000004", "79228162514264337593543950335", "123456789012345678.0123456789", "1.5");
        rows[1].Cells().Should().Equal("2", "-1234567.8901234567", "-1", "-0.0000000001", "0");
        rows.Skip(2).Select(row => row.Error?.Code).Should().Equal(Enumerable.Repeat(SourceErrorCodes.NumberTooLong, 5));
    }

    [SkippableFact]
    public async Task Moments_KeepTheirOffsetAndTheirFraction()
    {
        await using var database = await Database.CreateAsync(
            "CREATE TABLE dbo.moments (id int PRIMARY KEY, dto datetimeoffset, dt2 datetime2, dt datetime, sdt smalldatetime, d date, t time)",
            """
            INSERT dbo.moments VALUES
              (1, '2026-02-01T09:00:00.1234567-05:30', '0001-01-01', '20260201 13:05:06.997', '20260201 13:05', '0001-01-01', '23:59:59.9999999'),
              (2, '9999-12-31T23:59:59.9999999+00:00', '9999-12-31T23:59:59.9999999', '17530101', '19000101', '9999-12-31', '00:00'),
              (3, '0001-01-01T14:00:00+14:00', NULL, NULL, NULL, NULL, NULL)
            """);

        var rows = await database.Adapter.RowsAsync("moments", ("database", database.Name));

        rows[0].Cells().Should().Equal(
            "1", "2026-02-01T09:00:00.1234567-05:30", "0001-01-01T00:00:00", "2026-02-01T13:05:06.997", "2026-02-01T13:05:00", "0001-01-01", "23:59:59.9999999");
        rows[1].Cells().Should().Equal(
            "2", "9999-12-31T23:59:59.9999999+00:00", "9999-12-31T23:59:59.9999999", "1753-01-01T00:00:00", "1900-01-01T00:00:00", "9999-12-31", "00:00:00");
        rows[2].Values["dto"].Should().Be("0001-01-01T14:00:00+14:00");
    }

    [SkippableTheory]
    [InlineData("SELECT TOP (300000) ROW_NUMBER() OVER (ORDER BY (SELECT 1)) AS n, REPLICATE('x', 200) AS filler INTO dbo.source FROM sys.all_columns a CROSS JOIN sys.all_columns b")]
    [InlineData("CREATE VIEW dbo.source AS SELECT COUNT_BIG(*) AS n FROM sys.all_columns a CROSS JOIN sys.all_columns b CROSS JOIN sys.all_columns c")] // no row for hours
    public async Task ACancelledRead_StopsSoon_AsACancellation(string source)
    {
        await using var database = await Database.CreateAsync(source);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var act = async () =>
        {
            await foreach (var row in database.Adapter.StreamRowsAsync(SourceAdapterTestExtensions.Source(("database", database.Name)), "source", cancel.Token))
            {
                await cancel.CancelAsync();
            }
        };

        await act.Should().ThrowAsync<OperationCanceledException>();
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30));
    }

    [SkippableFact]
    public async Task ATableNamedInAnotherCase_IsUnknown_AndTwoThatDifferInCaseOnlyAreRefused()
    {
        await using var database = await Database.CreateAsync("CREATE TABLE dbo.Cases (Id int)", "INSERT dbo.Cases VALUES (1)");
        await using var sensitive = await Database.CreateAsync(
            "ALTER DATABASE CURRENT COLLATE Latin1_General_100_CS_AS", "CREATE TABLE dbo.Cases (Id int)", "CREATE TABLE dbo.cases (Id int)");

        var set = () => database.Adapter.RowsAsync("cases", ("database", database.Name));
        var listed = () => database.Adapter.SetsAsync(("database", database.Name), ("tables", "CASES"));
        var both = () => sensitive.Adapter.SetsAsync(("database", sensitive.Name));

        (await database.Adapter.RowsAsync("Cases", ("database", database.Name), ("schema", "DBO"))).Should().ContainSingle();
        (await set.Should().ThrowAsync<SourceReadException>()).Which.Code.Should().Be(SourceErrorCodes.SetUnknown);
        (await listed.Should().ThrowAsync<SourceReadException>()).Which.Code.Should().Be(SourceErrorCodes.TableUnknown);
        (await both.Should().ThrowAsync<SourceReadException>()).Which.Code.Should().Be(SourceErrorCodes.SetRepeated);
    }

    [SkippableFact]
    public async Task ADatabaseThatIsNotThere_FailsWithTheCodeAlone()
    {
        await using var database = await Database.CreateAsync();

        var read = () => database.Adapter.SetsAsync(("database", "no_such_database"));

        var failure = (await read.Should().ThrowAsync<SourceReadException>()).Which;
        failure.Code.Should().Be(SourceErrorCodes.SqlConnectFailed);
        failure.InnerException.Should().BeNull();
        failure.Message.Should().NotContain("no_such_database");
    }

    /// <summary>A database of its own name on the server, dropped at the end.</summary>
    private sealed class Database : IAsyncDisposable
    {
        private readonly string? _server;
        private readonly string? _password;

        private Database(string? server, string? password)
        {
            _server = server;
            _password = password;
            Adapter = new SqlDatabaseSourceAdapter(
                () => new SqlSourceOptions { Server = "test" + SqlSourceOptions.ServerSuffix },
                connectionString => new SqlConnection(OnTheServer(connectionString)),
                NullLogger<SqlDatabaseSourceAdapter>.Instance);
        }

        public string Name { get; } = $"sprk_test_{Guid.NewGuid():N}";

        public SqlDatabaseSourceAdapter Adapter { get; }

        public static async Task<Database> CreateAsync(params string[] statements)
        {
            var server = Environment.GetEnvironmentVariable(ServerVariable);
            var password = Environment.GetEnvironmentVariable(PasswordVariable);
            Skip.If(string.IsNullOrEmpty(server) && string.IsNullOrEmpty(password), $"No SQL Server is configured ({ServerVariable} or {PasswordVariable}).");
            var database = new Database(server, password);
            await database.RunAsync("master", $"CREATE DATABASE [{database.Name}]");
            try
            {
                await database.RunAsync(database.Name, statements);
            }
            catch
            {
                await database.DisposeAsync(); // the caller never gets it, and the server may be a developer's own
                throw;
            }

            return database;
        }

        public async ValueTask DisposeAsync()
        {
            SqlConnection.ClearAllPools();
            await RunAsync("master", $"ALTER DATABASE [{Name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{Name}]");
        }

        // The adapter's own settings, on the test server's address, with its self-signed certificate and its own sign-in.
        private string OnTheServer(string connectionString) => (string.IsNullOrEmpty(_server)
            ? new SqlConnectionStringBuilder(connectionString) { DataSource = "127.0.0.1,1433", TrustServerCertificate = true, UserID = "sa", Password = _password }
            : new SqlConnectionStringBuilder(connectionString) { DataSource = _server, TrustServerCertificate = true, IntegratedSecurity = true }).ConnectionString;

        private async Task RunAsync(string database, params string[] statements)
        {
            await using var connection = new SqlConnection(OnTheServer($"Initial Catalog={database}"));
            await connection.OpenAsync();
            foreach (var statement in statements)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = statement;
                await command.ExecuteNonQueryAsync();
            }
        }
    }
}
