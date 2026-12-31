using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Sources.Sql;

/// <summary>
/// The <c>sql</c> source: each table and view of one schema of a restored Azure SQL database is one source set, named after it (spec
/// FR-12). It only reads.
/// </summary>
/// <remarks>
/// <para>Options: <c>database</c> (required), <c>schema</c> (default <c>dbo</c>), <c>tables</c> (names separated by commas, written as the
/// database writes them; default every table and view of the schema). The server is the job's (<see cref="SqlSourceOptions"/>).</para>
/// <para>Rows stream in primary key order; without a primary key their order is the server's. Binary columns are not read.</para>
/// <para>A failure says a stable code and, in the log, the server's error number: its message can name the server, the database, the
/// login and data. For the same reason no call to the server is traced.</para>
/// </remarks>
internal sealed class SqlDatabaseSourceAdapter(
    Func<SqlSourceOptions> configuration, Func<string, DbConnection> connect, ILogger<SqlDatabaseSourceAdapter> logger) : ISourceAdapter
{
    private const string DefaultSchema = "dbo";
    private const int MaxNameLength = 128;

    public string Name => "sql";

    public async Task<SourceSchema> ReadSchemaAsync(SourceReference source, CancellationToken ct)
    {
        var request = ReadRequest(source);
        await using var connection = await OpenAsync(request, ct).ConfigureAwait(false);
        var tables = SqlSourceTable.From(await CatalogAsync(connection, request, table: null, ct).ConfigureAwait(false), request.Tables);
        return new SourceSchema([.. tables.Select(table => new SourceSet(table.Name, [.. table.Columns.Select(column => column.Name)]))]);
    }

    public async IAsyncEnumerable<SourceRow> StreamRowsAsync(
        SourceReference source, string sourceSet, [EnumeratorCancellation] CancellationToken ct)
    {
        var request = ReadRequest(source);
        if (request.Tables?.Contains(sourceSet, StringComparer.Ordinal) == false)
        {
            throw UnknownSet(sourceSet);
        }

        await using var connection = await OpenAsync(request, ct).ConfigureAwait(false);
        var catalog = await CatalogAsync(connection, request, sourceSet, ct).ConfigureAwait(false);
        var table = SqlSourceTable.From([.. catalog.Where(row => row.Table == sourceSet)], listed: null).SingleOrDefault()
            ?? throw UnknownSet(sourceSet);

        await using var command = Command(connection, request, SqlSourceQueries.Rows(table));
        var reader = await GuardAsync(
            () => command.ExecuteReaderAsync(CommandBehavior.SequentialAccess | CommandBehavior.SingleResult, ct),
            SourceErrorCodes.SqlQueryFailed, ct).ConfigureAwait(false);
        var completed = false;
        long rows = 0, errors = 0;
        try
        {
            while (await GuardAsync(() => reader.ReadAsync(ct), SourceErrorCodes.SqlQueryFailed, ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                var row = await GuardAsync(
                    () => SqlSourceValues.ReadRowAsync(reader, table, rows + 1, ct), SourceErrorCodes.SqlQueryFailed, ct).ConfigureAwait(false);
                rows++;
                errors += row.Error is null ? 0 : 1;
                yield return row;
            }

            completed = true;
        }
        finally
        {
            await CloseAsync(command, reader, completed).ConfigureAwait(false);
            logger.LogInformation("Source set read. Adapter={Adapter} Rows={Rows} Errors={Errors}", Name, rows, errors);
        }
    }

    private Request ReadRequest(SourceReference source)
    {
        SourceChecks.Options(source, "database", "schema", "tables");

        var database = source.Options.TryGetValue("database", out var name) ? CheckName(name, "database")
            : throw new SourceReadException(SourceErrorCodes.OptionInvalid, "The option 'database' is required.", SourceNames.Option("database"));
        var schema = source.Options.TryGetValue("schema", out var given) ? CheckName(given, "schema") : DefaultSchema;

        IReadOnlyList<string>? tables = null;
        if (source.Options.TryGetValue("tables", out var list))
        {
            tables = [.. list.Split(',', StringSplitOptions.TrimEntries).Select(table => CheckName(table, "tables"))];
            if (tables.Distinct(StringComparer.Ordinal).Count() != tables.Count)
            {
                throw new SourceReadException(SourceErrorCodes.OptionInvalid, "The option 'tables' names a table twice.", SourceNames.Option("tables"));
            }
        }

        SqlSourceOptions options;
        try
        {
            options = configuration();
        }
        catch (InvalidOperationException)
        {
            // The binder's message holds the configured value.
            throw new SourceReadException(SourceErrorCodes.SqlConfigurationInvalid, $"The job's {SqlSourceOptions.SectionName} cannot be read.");
        }

        options.Check();
        return new Request(options, database, schema, tables);
    }

    private static string CheckName(string name, string option) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= MaxNameLength && !name.Any(char.IsControl) ? name
        : throw new SourceReadException(SourceErrorCodes.OptionInvalid, $"The option '{option}' holds an empty name or one that is too long.",
            SourceNames.Option(option));

    private static SourceReadException UnknownSet(string sourceSet) => SourceChecks.UnknownSet(sourceSet);

    private async Task<DbConnection> OpenAsync(Request request, CancellationToken ct)
    {
        DbConnection? connection = null;
        try
        {
            return await GuardAsync(
                async () =>
                {
                    connection = connect(SqlSourceConnections.ConnectionString(request.Options, request.Database));
                    await connection.OpenAsync(ct).ConfigureAwait(false);
                    return connection;
                },
                SourceErrorCodes.SqlConnectFailed, ct).ConfigureAwait(false);
        }
        catch
        {
            if (connection is not null)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }

            throw;
        }
    }

    private Task<List<SqlCatalogColumn>> CatalogAsync(DbConnection connection, Request request, string? table, CancellationToken ct) =>
        GuardAsync(
            async () =>
            {
                await using var command = Command(connection, request, SqlSourceQueries.Catalog);
                Add(command, SqlSourceQueries.SchemaParameter, request.Schema);
                Add(command, SqlSourceQueries.TableParameter, table);
                await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
                var rows = new List<SqlCatalogColumn>();
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    rows.Add(new SqlCatalogColumn(
                        reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                        reader.IsDBNull(4) ? null : Convert.ToInt32(reader.GetValue(4), CultureInfo.InvariantCulture)));
                }

                return rows;
            },
            SourceErrorCodes.SqlQueryFailed, ct);

    private static DbCommand Command(DbConnection connection, Request request, string text)
    {
        var command = connection.CreateCommand();
        command.CommandText = text;
        command.CommandTimeout = request.Options.CommandTimeoutSeconds;
        return command;
    }

    private static void Add(DbCommand command, string name, string? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = DbType.String;
        parameter.Size = MaxNameLength;
        parameter.Value = (object?)value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    /// <summary>Closing a reader with rows left reads them all, so an unfinished command is cancelled first.</summary>
    private static async Task CloseAsync(DbCommand command, DbDataReader reader, bool completed)
    {
        try
        {
            if (!completed)
            {
                command.Cancel();
            }

            await reader.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            // Nothing more is read from it, and the error that ended the read, if one did, must stand.
        }
    }

    /// <summary>
    /// Runs one call of the server. Its failure leaves as <paramref name="code"/> alone: no message of it, and no inner exception.
    /// </summary>
    private async Task<T> GuardAsync<T>(Func<Task<T>> call, string code, CancellationToken ct)
    {
        // The Azure Monitor distro traces SqlClient commands with the server, the database and the error's message (ADR-015).
        using var untraced = SuppressInstrumentationScope.Begin();
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not SourceReadException)
        {
            // A cancelled command fails with the server's own exception.
            ct.ThrowIfCancellationRequested();
            logger.LogError("Source database unreadable. SourceCode={SourceCode} SqlNumber={SqlNumber}", code, (ex as SqlException)?.Number);
            throw new SourceReadException(code, "The source database could not be read; the job's log has the server's error number.");
        }
    }

    private sealed record Request(SqlSourceOptions Options, string Database, string Schema, IReadOnlyList<string>? Tables);
}
