namespace Sprk.Bff.Api.Infrastructure.ExternalAccess;

/// <summary>
/// The polymorphic root that a Tier-2 external grant (<c>sprk_externalrecordaccess</c>) can be held at.
/// Write-side mirror of the read-side roots in <see cref="AccessibleRecordSetService"/>
/// (Project · Matter · WorkAssignment). Task 070 (companion to task 028's polymorphic reads).
/// </summary>
public enum ExternalGrantRootType
{
    Project,
    Matter,
    WorkAssignment
}

/// <summary>
/// Maps an <see cref="ExternalGrantRootType"/> to the Dataverse <c>@odata.bind</c> navigation property
/// and entity set used when WRITING a grant row, and parses the wire <c>recordType</c> token.
///
/// <para>
/// Nav-property names verified against LIVE Dataverse <c>$metadata</c>
/// (<c>EntityDefinitions('sprk_externalrecordaccess')/ManyToOneRelationships</c>, task 070): the
/// single-valued navigation property for a lookup attribute <c>sprk_x</c> is the PascalCase
/// <c>sprk_X</c> (e.g. <c>sprk_project → sprk_Project</c>), NOT <c>sprk_xid</c>. The <c>sprk_xid</c> form
/// the original (never-live-tested) teams-app-r1 grant path used was wrong and 400'd every grant. The
/// bind VALUE uses the plural entity-set name (<c>/sprk_projects({id})</c>). Read/filter value fields are
/// <c>_sprk_project_value</c> / <c>_sprk_matter_value</c> / <c>_sprk_workassignment_value</c> (task 028).
/// </para>
/// </summary>
internal static class ExternalGrantRoot
{
    /// <summary>
    /// The <c>@odata.bind</c> navigation property (PascalCase, verified live) + target entity set
    /// (plural collection name) for a grant root type.
    /// </summary>
    public static (string NavigationProperty, string EntitySet) BindFor(ExternalGrantRootType type) => type switch
    {
        ExternalGrantRootType.Project => ("sprk_Project", "sprk_projects"),
        ExternalGrantRootType.Matter => ("sprk_Matter", "sprk_matters"),
        ExternalGrantRootType.WorkAssignment => ("sprk_WorkAssignment", "sprk_workassignments"),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown external grant root type.")
    };

    /// <summary>
    /// The Dataverse lookup VALUE column for a grant root — the form used when FILTERING or SELECTING
    /// (<c>_sprk_project_value</c>), as opposed to the PascalCase navigation property used when BINDING
    /// on write (<see cref="BindFor"/>). Mixing the two is a silent-failure class: an
    /// <c>@odata.bind</c> name in a <c>$filter</c> matches nothing and returns an empty set, which on the
    /// revoke path would read as "no sibling rows to sweep".
    /// </summary>
    public static string ValueColumnFor(ExternalGrantRootType type) => type switch
    {
        ExternalGrantRootType.Project => "_sprk_project_value",
        ExternalGrantRootType.Matter => "_sprk_matter_value",
        ExternalGrantRootType.WorkAssignment => "_sprk_workassignment_value",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown external grant root type.")
    };

    /// <summary>
    /// The Dataverse LOGICAL name of a root's table (<c>sprk_project</c>) — what metadata lookups, the POA
    /// <c>objecttypecode</c> resolution and <c>ImpersonatedRootSetSource</c>'s cache key address, as opposed to the
    /// plural entity set in <see cref="BindFor"/> (task 063).
    /// </summary>
    public static string LogicalNameFor(ExternalGrantRootType type) => type switch
    {
        ExternalGrantRootType.Project => "sprk_project",
        ExternalGrantRootType.Matter => "sprk_matter",
        ExternalGrantRootType.WorkAssignment => "sprk_workassignment",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown external grant root type.")
    };

    /// <summary>
    /// The grant root type whose table is <paramref name="logicalName"/> (<see cref="LogicalNameFor"/> reversed). False for any
    /// other table — a secure root that is no grant root (<c>SecureChildLineage.NonGrantRoots</c>: the IP family, task 030)
    /// included — so a caller fails closed instead of mistyping or throwing.
    /// </summary>
    public static bool TryTypeOf(string? logicalName, out ExternalGrantRootType type)
    {
        foreach (var candidate in Enum.GetValues<ExternalGrantRootType>())
        {
            if (string.Equals(LogicalNameFor(candidate), logicalName?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                type = candidate;
                return true;
            }
        }

        type = default;
        return false;
    }

    /// <summary>
    /// The column holding a root's DISPLAY name (task 181). Not the table's primary-name column on project and matter,
    /// which is the number (<c>sprk_projectnumber</c> / <c>sprk_matternumber</c>); verified live by task 100.
    /// </summary>
    public static string NameColumnFor(ExternalGrantRootType type) => type switch
    {
        ExternalGrantRootType.Project => "sprk_projectname",
        ExternalGrantRootType.Matter => "sprk_mattername",
        ExternalGrantRootType.WorkAssignment => "sprk_name",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown external grant root type.")
    };

    /// <summary>The root's name in a sentence, lower case: "project", "matter", "work assignment" (task 181).</summary>
    public static string LabelFor(ExternalGrantRootType type) => type switch
    {
        ExternalGrantRootType.Project => "project",
        ExternalGrantRootType.Matter => "matter",
        ExternalGrantRootType.WorkAssignment => "work assignment",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown external grant root type.")
    };

    /// <summary>
    /// Parses a wire <c>recordType</c> token (case-insensitive) into an <see cref="ExternalGrantRootType"/>.
    /// Accepts <c>project</c> | <c>matter</c> | <c>workassignment</c> (hyphen/underscore spellings of the
    /// last are also accepted). Returns <c>false</c> for null/empty/unknown so callers reject fail-closed.
    /// </summary>
    public static bool TryParse(string? raw, out ExternalGrantRootType type)
    {
        type = default;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var normalized = raw.Trim().ToLowerInvariant().Replace("-", string.Empty).Replace("_", string.Empty);
        switch (normalized)
        {
            case "project":
                type = ExternalGrantRootType.Project;
                return true;
            case "matter":
                type = ExternalGrantRootType.Matter;
                return true;
            case "workassignment":
                type = ExternalGrantRootType.WorkAssignment;
                return true;
            default:
                return false;
        }
    }
}
