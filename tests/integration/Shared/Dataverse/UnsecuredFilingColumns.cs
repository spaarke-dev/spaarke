using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using ChildAncestorLinks = Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.ChildAncestorLinks;

/// <summary>
/// Column metadata of an environment in which no column that says where a record is filed, or how strict it is, is field-secured: the walk over the
/// filing (<see cref="FiledAccessLevel"/>) then takes an empty one as "not set", and asks for no proof.
/// </summary>
/// <remarks>Global namespace, like the other shared Dataverse doubles.</remarks>
public static class UnsecuredFilingColumns
{
    private static readonly string[] Tables =
        [.. ParentLineage.ChildFiling.Keys, "sprk_servicerequest", "sprk_workassignment", "sprk_project", "sprk_matter"];

    private static readonly string[] Names =
    [
        .. new[]
            {
                InheritedAccessPermission.Column, CoreAncestorResolver.RegardingRecordIdColumn, CoreAncestorResolver.RegardingRecordTypeColumn,
                "sprk_regardingrecordtype_ref",
            }
            .Concat(ParentLineage.ChildFiling.Values.SelectMany(lookups => lookups.Keys))
            .Concat(Tables.SelectMany(table => ChildAncestorLinks.For(table)?.AllColumns ?? []))
            .Concat(RecordFamilyEdges.All.Select(edge => edge.LookupColumn))
            .Concat(SecureRootInheritance.TypedLookupsOf(SecureRootInheritance.WorkAssignment).Select(lookup => lookup.Column))
            .Distinct(StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>The metadata, with <paramref name="own"/> in place of a column of the same name.</summary>
    public static IReadOnlyDictionary<string, ColumnMetadata> With(IReadOnlyDictionary<string, ColumnMetadata>? own = null)
    {
        var columns = Names.ToDictionary(c => c, c => new ColumnMetadata(c, "Lookup", true, false, null), StringComparer.OrdinalIgnoreCase);
        foreach (var (name, column) in own ?? new Dictionary<string, ColumnMetadata>())
        {
            columns[name] = column;
        }

        return columns;
    }

    /// <summary>Every table answers so. A setup for one table that follows this one stays its own.</summary>
    public static Mock<T> WithUnsecuredFilingColumns<T>(this Mock<T> entities)
        where T : class, IGenericEntityService
    {
        entities.Setup(e => e.GetColumnMetadataAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => With());
        return entities;
    }
}
