using System.Collections;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Azure.Core;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Onboarding.Job.Sources.Sql;

namespace Sprk.Onboarding.Job.Tests.Sources;

/// <summary>A database in memory, behind ADO.NET's own base classes: its catalog, its rows and the calls made to it.</summary>
internal sealed class FakeSqlSource
{
    private readonly List<(string Schema, string Table, string Column, string Type, int? Key)> _catalog = [];
    private readonly Dictionary<string, Func<IEnumerable<object?[]>>> _rows = new(StringComparer.Ordinal);

    public List<string> ConnectionStrings { get; } = [];

    public List<FakeConnection> Connections { get; } = [];

    public List<FakeCommand> Commands { get; } = [];

    public List<FakeRowReader> Readers { get; } = [];

    /// <summary>For each call a driver would trace: whether tracing was off.</summary>
    public List<bool> Untraced { get; } = [];

    public Exception? OpenFails { get; set; }

    /// <summary>Thrown by the query whose text holds the key.</summary>
    public (string InText, Exception Error)? QueryFails { get; set; }

    /// <summary>Thrown in place of the row after the given number of rows.</summary>
    public (int After, Exception Error)? ReadFails { get; set; }

    /// <summary>Adds a table of schema <c>dbo</c> with its columns and rows; the rows are pulled one at a time.</summary>
    public FakeSqlSource Table(string name, (string Column, string Type)[] columns, params object?[][] rows) =>
        Table("dbo", name, [.. columns.Select(column => (column.Column, column.Type, (int?)null))], () => rows);

    public FakeSqlSource Table(string schema, string name, (string Column, string Type, int? Key)[] columns, Func<IEnumerable<object?[]>> rows)
    {
        _catalog.AddRange(columns.Select(column => (schema, name, column.Column, column.Type, column.Key)));
        _rows[name] = rows;
        return this;
    }

    public SqlDatabaseSourceAdapter Adapter(SqlSourceOptions? options = null, ILogger<SqlDatabaseSourceAdapter>? logger = null)
    {
        options ??= new SqlSourceOptions { Server = "example.database.windows.net" };
        return new SqlDatabaseSourceAdapter(
            () => options,
            connectionString =>
            {
                ConnectionStrings.Add(connectionString);
                var connection = new FakeConnection(this);
                Connections.Add(connection);
                return connection;
            },
            logger ?? NullLogger<SqlDatabaseSourceAdapter>.Instance);
    }

    internal void Called() => Untraced.Add(OpenTelemetry.Sdk.SuppressInstrumentation);

    internal DbDataReader Execute(FakeCommand command)
    {
        Called();
        if (QueryFails is { } failure && command.CommandText.Contains(failure.InText, StringComparison.Ordinal))
        {
            throw failure.Error;
        }

        if (command.CommandText == SqlSourceQueries.Catalog)
        {
            var result = new DataTable();
            foreach (var column in new[] { "schema", "table", "column", "type" })
            {
                result.Columns.Add(column, typeof(string));
            }

            result.Columns.Add("key_ordinal", typeof(byte));
            var schema = (string)command.Parameters[SqlSourceQueries.SchemaParameter].Value!;
            var table = command.Parameters[SqlSourceQueries.TableParameter].Value as string;

            // As a case-insensitive database answers.
            foreach (var row in _catalog.Where(row => string.Equals(row.Schema, schema, StringComparison.OrdinalIgnoreCase)
                && (table is null || string.Equals(row.Table, table, StringComparison.OrdinalIgnoreCase))))
            {
                result.Rows.Add(row.Schema, row.Table, row.Column, row.Type, row.Key is { } key ? (byte)key : DBNull.Value);
            }

            return result.CreateDataReader();
        }

        var name = _rows.Keys.Single(key => command.CommandText.Contains("." + SqlSourceQueries.Quote(key), StringComparison.Ordinal));
        var reader = new FakeRowReader(_rows[name]().GetEnumerator(), ReadFails, Called);
        Readers.Add(reader);
        return reader;
    }
}

internal sealed class FakeConnection(FakeSqlSource source) : DbConnection
{
    private ConnectionState _state = ConnectionState.Closed;

    public bool Closed { get; private set; }

    [AllowNull]
    public override string ConnectionString { get; set; } = "";

    public override string Database => "";

    public override string DataSource => "";

    public override string ServerVersion => "";

    public override ConnectionState State => _state;

    public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();

    public override void Open()
    {
        source.Called();
        if (source.OpenFails is { } failure)
        {
            throw failure;
        }

        _state = ConnectionState.Open;
    }

    public override void Close() => _state = ConnectionState.Closed;

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();

    protected override DbCommand CreateDbCommand()
    {
        var command = new FakeCommand(source);
        source.Commands.Add(command);
        return command;
    }

    protected override void Dispose(bool disposing)
    {
        Closed = true;
        base.Dispose(disposing);
    }
}

internal sealed class FakeCommand(FakeSqlSource source) : DbCommand
{
    private readonly SqlCommand _parameters = new();

    public CommandBehavior Behavior { get; private set; }

    public int Cancelled { get; private set; }

    [AllowNull]
    public override string CommandText { get; set; } = "";

    public override int CommandTimeout { get; set; }

    public override CommandType CommandType { get; set; } = CommandType.Text;

    public override bool DesignTimeVisible { get; set; }

    public override UpdateRowSource UpdatedRowSource { get; set; }

    protected override DbConnection? DbConnection { get; set; }

    protected override DbParameterCollection DbParameterCollection => _parameters.Parameters;

    protected override DbTransaction? DbTransaction { get; set; }

    public override void Cancel() => Cancelled++;

    public override int ExecuteNonQuery() => throw new NotSupportedException("The source is only read.");

    public override object ExecuteScalar() => throw new NotSupportedException();

    public override void Prepare() => throw new NotSupportedException();

    protected override DbParameter CreateDbParameter() => new SqlParameter();

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
    {
        Behavior = behavior;
        return source.Execute(this);
    }
}

/// <summary>A reader that holds one row at a time and, like a sequential one, refuses a column behind the last one read.</summary>
internal sealed class FakeRowReader(IEnumerator<object?[]> rows, (int After, Exception Error)? failure, Action called) : DbDataReader
{
    private int _column;
    private long _chars;

    public int RowsRead { get; private set; }

    public long CharsRead { get; private set; }

    public bool Disposed { get; private set; }

    public override int FieldCount => rows.Current.Length;

    public override bool HasRows => true;

    public override bool IsClosed => Disposed;

    public override int RecordsAffected => -1;

    public override int Depth => 0;

    public override object this[int ordinal] => GetValue(ordinal);

    public override object this[string name] => throw new NotSupportedException();

    public override bool Read()
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        called();
        if (failure is { } fails && RowsRead == fails.After)
        {
            throw fails.Error;
        }

        if (!rows.MoveNext())
        {
            return false;
        }

        RowsRead++;
        _column = 0;
        _chars = 0;
        return true;
    }

    public override bool IsDBNull(int ordinal) => At(ordinal) is null;

    public override object GetValue(int ordinal) => At(ordinal)!;

    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length)
    {
        var text = (string)At(ordinal)!;
        if (dataOffset != _chars)
        {
            throw new InvalidOperationException("A sequential reader reads a cell's text once, in order.");
        }

        var count = (int)Math.Min(length, text.Length - dataOffset);
        text.CopyTo((int)dataOffset, buffer!, bufferOffset, count);
        _chars += count;
        CharsRead += count;
        return count;
    }

    public override bool GetBoolean(int ordinal) => (bool)GetValue(ordinal);

    public override DateTime GetDateTime(int ordinal) => (DateTime)GetValue(ordinal);

    public override decimal GetDecimal(int ordinal) => (decimal)GetValue(ordinal);

    public override double GetDouble(int ordinal) => (double)GetValue(ordinal);

    public override float GetFloat(int ordinal) => (float)GetValue(ordinal);

    public override Guid GetGuid(int ordinal) => (Guid)GetValue(ordinal);

    public override byte GetByte(int ordinal) => throw new NotSupportedException();

    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();

    public override char GetChar(int ordinal) => throw new NotSupportedException();

    public override short GetInt16(int ordinal) => throw new NotSupportedException();

    public override int GetInt32(int ordinal) => throw new NotSupportedException();

    public override long GetInt64(int ordinal) => throw new NotSupportedException();

    public override string GetString(int ordinal) => throw new NotSupportedException("Text is read piece by piece.");

    public override string GetDataTypeName(int ordinal) => throw new NotSupportedException();

    public override Type GetFieldType(int ordinal) => throw new NotSupportedException();

    public override string GetName(int ordinal) => throw new NotSupportedException();

    public override int GetOrdinal(string name) => throw new NotSupportedException();

    public override int GetValues(object[] values) => throw new NotSupportedException("A row is not read whole.");

    public override bool NextResult() => false;

    public override IEnumerator GetEnumerator() => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        Disposed = true;
        base.Dispose(disposing);
    }

    private object? At(int ordinal)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        if (ordinal < _column)
        {
            throw new InvalidOperationException("A sequential reader cannot go back to a column.");
        }

        if (ordinal > _column)
        {
            _column = ordinal;
            _chars = 0;
        }

        return rows.Current[ordinal];
    }
}

/// <summary>A database error as a driver words it: with names and data in the message.</summary>
internal sealed class FakeDbException(string message) : DbException(message);

internal sealed class FakeCredential : TokenCredential
{
    public List<string> Scopes { get; } = [];

    public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
    {
        Scopes.AddRange(requestContext.Scopes);
        return new AccessToken("synthetic-token", DateTimeOffset.UnixEpoch.AddYears(100));
    }

    public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
        new(GetToken(requestContext, cancellationToken));
}
