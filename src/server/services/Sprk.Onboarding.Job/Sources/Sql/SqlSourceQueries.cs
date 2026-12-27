namespace Sprk.Onboarding.Job.Sources.Sql;

/// <summary>
/// The two queries of the sql source. A value from a mapping definition reaches the server as a parameter only; a name stands in a query
/// text only when the catalog returned it, and only through <see cref="Quote"/>.
/// </summary>
internal static class SqlSourceQueries
{
    public const string SchemaParameter = "@schema";

    /// <summary>The one table asked for, or null for every table of the schema.</summary>
    public const string TableParameter = "@table";

    /// <summary>The columns of the schema's tables and views, with their base type and their place in the primary key.</summary>
    public const string Catalog = """
        SELECT s.name, o.name, c.name, ISNULL(TYPE_NAME(c.system_type_id), t.name), k.key_ordinal
        FROM (SELECT object_id, schema_id, name FROM sys.tables WHERE is_ms_shipped = 0
              UNION ALL
              SELECT object_id, schema_id, name FROM sys.views WHERE is_ms_shipped = 0) AS o
        JOIN sys.schemas AS s ON s.schema_id = o.schema_id
        JOIN sys.columns AS c ON c.object_id = o.object_id
        JOIN sys.types AS t ON t.user_type_id = c.user_type_id
        LEFT JOIN (SELECT ic.object_id, ic.column_id, ic.key_ordinal
                   FROM sys.indexes AS i
                   JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                   WHERE i.is_primary_key = 1) AS k ON k.object_id = c.object_id AND k.column_id = c.column_id
        WHERE s.name = @schema AND (@table IS NULL OR o.name = @table)
        ORDER BY o.object_id, c.column_id
        """;

    /// <summary>A name in brackets, with each closing bracket doubled.</summary>
    public static string Quote(string name) => "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";

    /// <summary>Every row of the table, in primary key order when it has one, so a row's number is the same in every run.</summary>
    public static string Rows(SqlSourceTable table)
    {
        var columns = string.Join(", ", table.Columns.Select(column => Quote(column.Name)));
        var order = table.Key.Count == 0 ? "" : " ORDER BY " + string.Join(", ", table.Key.Select(Quote));
        return $"SELECT {columns} FROM {Quote(table.Schema)}.{Quote(table.Name)}{order}";
    }
}
