using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace Sprk.Bff.Api.Tests.TestInfrastructure;

/// <summary>
/// A stored row as Dataverse returns it to a read: only the columns the read asks for, with the id and the row version, which every read carries. A
/// double that answers a read through this fails a test when production stops asking for a column it needs.
/// </summary>
internal static class ColumnProjection
{
    public static Entity To(this Entity stored, ColumnSet asked) =>
        asked.AllColumns ? Copy(stored, _ => true) : Copy(stored, asked.Columns.Contains);

    public static Entity To(this Entity stored, IReadOnlyCollection<string> asked) => Copy(stored, asked.Contains);

    private static Entity Copy(Entity stored, Func<string, bool> keep)
    {
        var copy = new Entity(stored.LogicalName, stored.Id) { RowVersion = stored.RowVersion };
        foreach (var (column, value) in stored.Attributes)
        {
            if (keep(column))
                copy[column] = value;
        }

        return copy;
    }
}
