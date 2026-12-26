using Azure.Identity;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Onboarding.Job.Sources.Sql;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Sources;

/// <summary>
/// The sql adapter against a real Azure SQL database, read with the developer's own sign-in (<c>az login</c>). It only reads. It is
/// skipped unless <c>ONBOARDING_SQL_SOURCE_SERVER</c> and <c>ONBOARDING_SQL_SOURCE_DATABASE</c> name one; use synthetic data only.
/// </summary>
public class SqlDatabaseSourceLiveTests
{
    private const string ServerVariable = "ONBOARDING_SQL_SOURCE_SERVER";
    private const string DatabaseVariable = "ONBOARDING_SQL_SOURCE_DATABASE";
    private const string SchemaVariable = "ONBOARDING_SQL_SOURCE_SCHEMA";

    [SkippableFact]
    public async Task RealDatabase_CatalogAndFirstRowsOfEachSet_AreRead()
    {
        var server = Environment.GetEnvironmentVariable(ServerVariable);
        var database = Environment.GetEnvironmentVariable(DatabaseVariable);
        Skip.If(string.IsNullOrWhiteSpace(server) || string.IsNullOrWhiteSpace(database),
            $"No SQL database is configured. Set {ServerVariable} and {DatabaseVariable} (and {SchemaVariable} for another schema than dbo).");
        var options = new List<(string, string)> { ("database", database!) };
        if (Environment.GetEnvironmentVariable(SchemaVariable) is { Length: > 0 } schema)
        {
            options.Add(("schema", schema));
        }

        var adapter = new SqlDatabaseSourceAdapter(
            () => new SqlSourceOptions { Server = server },
            SqlSourceConnections.Entra(() => new AzureCliCredential()),
            NullLogger<SqlDatabaseSourceAdapter>.Instance);

        var sets = await adapter.SetsAsync([.. options]);
        sets.Should().NotBeEmpty();
        foreach (var set in sets)
        {
            var rows = 0;
            await foreach (var row in adapter.StreamRowsAsync(SourceAdapterTestExtensions.Source([.. options]), set.Name, CancellationToken.None))
            {
                (row.Error is not null || row.Values.Keys.SequenceEqual(set.Columns)).Should().BeTrue();
                if (++rows == 10)
                {
                    break;
                }
            }
        }
    }
}
