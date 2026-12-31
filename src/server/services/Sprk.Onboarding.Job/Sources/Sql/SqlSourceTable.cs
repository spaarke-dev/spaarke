namespace Sprk.Onboarding.Job.Sources.Sql;

/// <summary>One column as the catalog gives it: its table, its base type and, in the primary key, its place there.</summary>
internal sealed record SqlCatalogColumn(string Schema, string Table, string Column, string Type, int? KeyOrdinal);

/// <summary>How a column's value becomes text.</summary>
internal enum SqlValueKind
{
    Text,
    Whole,
    Decimal,
    Money,
    Double,
    Single,
    Boolean,
    Date,
    DateTime,
    DateTimeOffset,
    Time,
    Guid,
}

/// <summary>A column the adapter reads.</summary>
internal sealed record SqlSourceColumn(string Name, SqlValueKind Kind);

/// <summary>
/// One table or view to read: its readable columns in table order, and the primary key's columns in key order (none for a view or a table
/// without one). Every name is one the catalog returned.
/// </summary>
internal sealed record SqlSourceTable(string Schema, string Name, IReadOnlyList<SqlSourceColumn> Columns, IReadOnlyList<string> Key)
{
    // Not read at all: the column is not one of the table's columns.
    private static readonly string[] BinaryTypes = ["binary", "varbinary", "image", "timestamp", "rowversion"];

    /// <summary>
    /// The tables of the catalog's rows, in ordinal name order: those of <paramref name="listed"/>, or all. A table with no readable
    /// column is left out. A column of a type without a rule refuses its table.
    /// </summary>
    public static IReadOnlyList<SqlSourceTable> From(IReadOnlyList<SqlCatalogColumn> rows, IReadOnlyList<string>? listed)
    {
        var tables = rows
            .Where(row => listed is null || listed.Contains(row.Table, StringComparer.Ordinal))
            .Where(row => !BinaryTypes.Contains(row.Type, StringComparer.Ordinal))
            .GroupBy(row => (row.Schema, row.Table))
            .OrderBy(table => table.Key.Table, StringComparer.Ordinal)
            .Select(table => new SqlSourceTable(
                table.Key.Schema,
                table.Key.Table,
                [.. table.Select(column => Read(column, rows))],
                [.. rows.Where(row => (row.Schema, row.Table) == table.Key && row.KeyOrdinal is not null).OrderBy(row => row.KeyOrdinal).Select(row => row.Column)]))
            .ToList();

        if (listed?.Except(tables.Select(table => table.Name), StringComparer.Ordinal).FirstOrDefault() is { } missing)
        {
            throw new SourceReadException(
                SourceErrorCodes.TableUnknown, $"The schema has no table or view '{missing}' with a column that can be read.",
                new SourceNames { Sets = [missing] });
        }

        // A case-sensitive database can hold two names that differ in case only.
        if (tables.GroupBy(table => table.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(group => group.Count() > 1) is { } repeated)
        {
            throw new SourceReadException(SourceErrorCodes.SetRepeated, $"Two source sets have one name: '{repeated.Key}'.",
                new SourceNames { Sets = [.. repeated.Select(table => table.Name).Distinct(StringComparer.Ordinal)] });
        }

        foreach (var table in tables)
        {
            SourceChecks.Header([.. table.Columns.Select(column => column.Name)], $"the table '{table.Name}'", new SourceNames { Sets = [table.Name] });
        }

        return tables;
    }

    private static SqlSourceColumn Read(SqlCatalogColumn column, IReadOnlyList<SqlCatalogColumn> catalog) => new(column.Column, column.Type switch
    {
        "char" or "varchar" or "nchar" or "nvarchar" or "text" or "ntext" or "xml" => SqlValueKind.Text,
        "tinyint" or "smallint" or "int" or "bigint" => SqlValueKind.Whole,
        "decimal" or "numeric" => SqlValueKind.Decimal,
        "money" or "smallmoney" => SqlValueKind.Money,
        "float" => SqlValueKind.Double,
        "real" => SqlValueKind.Single,
        "bit" => SqlValueKind.Boolean,
        "date" => SqlValueKind.Date,
        "datetime" or "datetime2" or "smalldatetime" => SqlValueKind.DateTime,
        "datetimeoffset" => SqlValueKind.DateTimeOffset,
        "time" => SqlValueKind.Time,
        "uniqueidentifier" => SqlValueKind.Guid,
        _ => throw new SourceReadException(
            SourceErrorCodes.ColumnTypeUnsupported,
            $"The column '{column.Column}' of '{column.Table}' has the type '{column.Type}', which has no text form. List the tables to read without it, or give a view that converts it.",
            new SourceNames
            {
                Sets = [column.Table],
                ColumnPositions = [1 + catalog.Where(other => (other.Schema, other.Table) == (column.Schema, column.Table)).TakeWhile(other => other != column).Count()],
            }),
    });
}
