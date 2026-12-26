using FluentAssertions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Onboarding.Job.Sources;
using Sprk.Onboarding.Job.Sources.Sql;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Sources;

/// <summary>
/// The sql adapter's own queries and value reading against a real SQL Server, in a database this test makes and drops. The image workflow
/// starts the server and sets <c>ONBOARDING_SQL_CONTAINER_PASSWORD</c>; without it the tests skip. Only the connection is the test's own:
/// the container has no Entra sign-in.
/// </summary>
public class SqlServerContainerTests
{
    private const string PasswordVariable = "ONBOARDING_SQL_CONTAINER_PASSWORD";

    [SkippableFact]
    public async Task EveryReadableType_BecomesItsTextForm()
    {
        await using var database = await Database.CreateAsync(
            """
            CREATE TABLE dbo.[Odd ] name] (
              id int PRIMARY KEY, big bigint, tiny tinyint, dec38 decimal(20,6), cash money, f float, r real, yes bit,
              d date, dt datetime, dt2 datetime2, dto datetimeoffset(0), t time(0), g uniqueidentifier,
              vc varchar(20), nvc nvarchar(20), empty nvarchar(5), nothing int, x xml, bin varbinary(8), rv rowversion)
            """,
            """
            INSERT dbo.[Odd ] name] (id, big, tiny, dec38, cash, f, r, yes, d, dt, dt2, dto, t, g, vc, nvc, empty, x, bin)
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
    public async Task ADatabaseThatIsNotThere_FailsWithTheCodeAlone()
    {
        await using var database = await Database.CreateAsync();

        var read = () => database.Adapter.SetsAsync(("database", "no_such_database"));

        var failure = (await read.Should().ThrowAsync<SourceReadException>()).Which;
        failure.Code.Should().Be(SourceErrorCodes.SqlConnectFailed);
        failure.InnerException.Should().BeNull();
        failure.Message.Should().NotContain("no_such_database");
    }

    /// <summary>A database of its own name on the container, dropped at the end.</summary>
    private sealed class Database : IAsyncDisposable
    {
        private readonly string _password;

        private Database(string password)
        {
            _password = password;
            Adapter = new SqlDatabaseSourceAdapter(
                () => new SqlSourceOptions { Server = "container" + SqlSourceOptions.ServerSuffix },
                connectionString => new SqlConnection(OnTheContainer(connectionString)),
                NullLogger<SqlDatabaseSourceAdapter>.Instance);
        }

        public string Name { get; } = $"sprk_test_{Guid.NewGuid():N}";

        public SqlDatabaseSourceAdapter Adapter { get; }

        public static async Task<Database> CreateAsync(params string[] statements)
        {
            var password = Environment.GetEnvironmentVariable(PasswordVariable);
            Skip.If(string.IsNullOrEmpty(password), $"No SQL Server container is configured ({PasswordVariable}).");
            var database = new Database(password!);
            await database.RunAsync("master", $"CREATE DATABASE [{database.Name}]");
            await database.RunAsync(database.Name, statements);
            return database;
        }

        public async ValueTask DisposeAsync()
        {
            SqlConnection.ClearAllPools();
            await RunAsync("master", $"ALTER DATABASE [{Name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{Name}]");
        }

        // The adapter's own settings, on the container's address, with its self-signed certificate and its own login.
        private string OnTheContainer(string connectionString) => new SqlConnectionStringBuilder(connectionString)
        {
            DataSource = "127.0.0.1,1433",
            TrustServerCertificate = true,
            UserID = "sa",
            Password = _password,
        }.ConnectionString;

        private async Task RunAsync(string database, params string[] statements)
        {
            await using var connection = new SqlConnection(OnTheContainer($"Initial Catalog={database}"));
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
