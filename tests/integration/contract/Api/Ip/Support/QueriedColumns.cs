using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace Sprk.Bff.Api.Tests.Shared.Ip;

/// <summary>
/// spaarke-ip-module-r1: what Dataverse returns for a query: each row with ONLY the columns the query's column set names. A scripted Dataverse in
/// a writer's tests answers through this, so a column the code reads but does not select comes back missing in the test, as it does in Dataverse. The row version comes back only when <c>versionnumber</c> is selected.
/// </summary>
internal static class QueriedColumns
{
    internal static EntityCollection Of(QueryExpression query, EntityCollection rows) =>
        new(rows.Entities.Select(row => Select(row, query.ColumnSet)).ToList());

    /// <summary>The same for a read of one row by id.</summary>
    internal static Entity Of(string[] columns, Entity row) => Select(row, new ColumnSet(columns));

    private static Entity Select(Entity row, ColumnSet columns)
    {
        var copy = new Entity(row.LogicalName, row.Id);
        if (columns.AllColumns || columns.Columns.Contains("versionnumber"))
            copy.RowVersion = row.RowVersion;
        foreach (var (column, value) in row.Attributes)
        {
            if (columns.AllColumns || columns.Columns.Contains(column))
                copy[column] = value;
        }

        return copy;
    }
}
