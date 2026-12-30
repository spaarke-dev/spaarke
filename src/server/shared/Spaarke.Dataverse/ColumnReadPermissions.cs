using Microsoft.Xrm.Sdk.Query;

namespace Spaarke.Dataverse;

/// <summary>
/// The platform reads that tell whether an identity can read a field-secured column (the BFF's <c>SecuredColumnReadProof</c> and
/// the onboarding bulk writer). One implementation per Dataverse channel: the SDK
/// (<see cref="SdkColumnReadPermissionSource"/>, the BFF's own environment) and the identity-binding store's Web API channel
/// (the environment that store targets). A fault throws; the proof reports it as Faulted, and the bulk writer sends nothing.
/// </summary>
public interface IColumnReadPermissionSource
{
    /// <summary>The connection's own Dataverse user (the caller of these reads), or null when it cannot be read.</summary>
    Task<Guid?> ReadOwnUserIdAsync(CancellationToken ct);

    /// <summary>
    /// Whether <paramref name="user"/> holds a role whose template is <see cref="SdkColumnReadPermissionSource.SystemAdministratorRoleTemplateId"/>
    /// (the System Administrator role, or a business unit's copy of it).
    /// </summary>
    Task<bool> HoldsSystemAdministratorAsync(Guid user, CancellationToken ct);

    /// <summary>
    /// Which of <paramref name="columns"/> of <paramref name="table"/> a field security profile of <paramref name="user"/>
    /// grants Read on — the user's own profiles, or (<paramref name="throughTeam"/>) the profiles of the teams it is a member of.
    /// </summary>
    Task<IReadOnlyCollection<string>> ColumnsGrantingReadAsync(
        Guid user, string table, IReadOnlyCollection<string> columns, bool throughTeam, CancellationToken ct);
}

/// <summary>
/// Which field-secured columns the connection's own identity, or a named user, is proven able to read. A field-secured column it may not read comes back
/// absent, exactly as an empty one does, so an absent value says something only of a column named here. The bulk writer asks it of the
/// table it writes, and a load's mapping of the record its values come from.
/// </summary>
/// <remarks><b>Component justification (CLAUDE.md §11).</b> Existing: the BFF's <c>SecuredColumnReadProof</c>, one lasting yes or no for a
/// fixed set of columns. Extension: a load needs the answer per column, and cannot reference the BFF. Cost of doing nothing: the writer and
/// the mapping would each carry the rule.</remarks>
public static class ColumnReadProof
{
    /// <summary>Those of <paramref name="columns"/> a field security profile grants Read on, the identity's own or a team's, or all of them
    /// when <paramref name="orAdministrator"/> is asked for and it holds the System Administrator role. The role is asked last and only when
    /// a column is still not proven, so an identity whose profiles suffice needs no Read on roles.</summary>
    /// <exception cref="InvalidOperationException">The identity's own user could not be read. Any other fault propagates too: the caller
    /// decides what it means, and never takes it as "proven".</exception>
    public static async Task<IReadOnlySet<string>> ProvenAsync(
        IColumnReadPermissionSource source, string table, IReadOnlyCollection<string> columns, bool orAdministrator, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentNullException.ThrowIfNull(columns);
        if (columns.Count == 0)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        var me = await source.ReadOwnUserIdAsync(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The connection's own Dataverse user could not be read.");
        return await ProvenAsync(source, me, table, columns, orAdministrator, ct).ConfigureAwait(false);
    }

    /// <summary>The same for the user <paramref name="user"/>, whose own id is not read. A fault propagates: it is never taken as "proven".</summary>
    public static async Task<IReadOnlySet<string>> ProvenAsync(
        IColumnReadPermissionSource source, Guid user, string table, IReadOnlyCollection<string> columns, bool orAdministrator, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentNullException.ThrowIfNull(columns);
        var open = new HashSet<string>(columns, StringComparer.OrdinalIgnoreCase);
        foreach (var throughTeam in new[] { false, true })
        {
            if (open.Count > 0)
            {
                open.ExceptWith(await source.ColumnsGrantingReadAsync(user, table, [.. open], throughTeam, ct).ConfigureAwait(false));
            }
        }

        if (open.Count > 0 && orAdministrator && await source.HoldsSystemAdministratorAsync(user, ct).ConfigureAwait(false))
        {
            open.Clear();
        }

        return columns.Where(column => !open.Contains(column)).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>The reads through the SDK (<see cref="IGenericEntityService"/>), as that connection's own identity.</summary>
public sealed class SdkColumnReadPermissionSource : IColumnReadPermissionSource
{
    /// <summary>
    /// The platform's role template id of the System Administrator role, whose holders read every field-secured column: the same in
    /// every environment, and carried by each business unit's copy of the role.
    /// </summary>
    public static readonly Guid SystemAdministratorRoleTemplateId = Guid.Parse("627090ff-40a3-4053-8790-584edc5be201");

    /// <summary>Field-permission value for "allowed".</summary>
    public const int FieldPermissionAllowed = 4;

    private readonly IGenericEntityService _dataverse;

    public SdkColumnReadPermissionSource(IGenericEntityService dataverse)
        => _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));

    public async Task<Guid?> ReadOwnUserIdAsync(CancellationToken ct)
    {
        var query = new QueryExpression("systemuser") { ColumnSet = new ColumnSet("systemuserid"), TopCount = 1 };
        query.Criteria.AddCondition("systemuserid", ConditionOperator.EqualUserId);
        var row = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault();
        var id = row?.GetAttributeValue<Guid>("systemuserid") ?? Guid.Empty;
        if (id == Guid.Empty)
        {
            id = row?.Id ?? Guid.Empty;
        }

        return id == Guid.Empty ? null : id;
    }

    public async Task<bool> HoldsSystemAdministratorAsync(Guid user, CancellationToken ct)
    {
        var query = new QueryExpression("role") { ColumnSet = new ColumnSet("roleid"), TopCount = 1 };
        query.Criteria.AddCondition("roletemplateid", ConditionOperator.Equal, SystemAdministratorRoleTemplateId);
        var link = query.AddLink("systemuserroles", "roleid", "roleid", JoinOperator.Inner);
        link.LinkCriteria.AddCondition("systemuserid", ConditionOperator.Equal, user);
        return (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.Count > 0;
    }

    /// <summary>Page size of the field-permission read.</summary>
    public const int FieldPermissionPageSize = 5000;

    /// <summary>
    /// The most pages the field-permission read follows. The rows are bounded by the asked columns times the user's
    /// profiles, so a read that needs more pages is not a real answer: it throws, and the proof is Faulted (fail closed).
    /// </summary>
    public const int FieldPermissionMaxPages = 20;

    /// <remarks>
    /// The table is checked in code, not by the query: Dataverse refuses a QueryExpression/FetchXML condition on
    /// <c>fieldpermission.entityname</c> given a table's logical name (observed live through the Web API: the read faults,
    /// the attribute's value being expected as an integer), while an OData <c>$filter</c> on it is accepted. So the query selects <c>entityname</c> and asks
    /// the server only for the columns (<c>attributelogicalname</c> In), <c>canread</c> = allowed and the profile link; a
    /// returned row counts only when its <c>entityname</c> is a string equal to <paramref name="table"/>. A row whose table is
    /// missing or not a string never counts (fail closed). The table check is what keeps a grant on a same-named column of
    /// another table (for example <c>sprk_accesspermissiongrant</c>, on both <c>contact</c> and <c>sprk_organization</c>)
    /// from proving this table's column. Every page is read; a fault on any page throws.
    /// </remarks>
    public async Task<IReadOnlyCollection<string>> ColumnsGrantingReadAsync(
        Guid user, string table, IReadOnlyCollection<string> columns, bool throughTeam, CancellationToken ct)
    {
        var query = new QueryExpression("fieldpermission") { ColumnSet = new ColumnSet("attributelogicalname", "entityname") };
        query.Criteria.AddCondition("attributelogicalname", ConditionOperator.In, columns.Cast<object>().ToArray());
        query.Criteria.AddCondition("canread", ConditionOperator.Equal, FieldPermissionAllowed);

        if (throughTeam)
        {
            var teamProfiles = query.AddLink("teamprofiles", "fieldsecurityprofileid", "fieldsecurityprofileid", JoinOperator.Inner);
            var membership = teamProfiles.AddLink("teammembership", "teamid", "teamid", JoinOperator.Inner);
            membership.LinkCriteria.AddCondition("systemuserid", ConditionOperator.Equal, user);
        }
        else
        {
            var userProfiles = query.AddLink("systemuserprofiles", "fieldsecurityprofileid", "fieldsecurityprofileid", JoinOperator.Inner);
            userProfiles.LinkCriteria.AddCondition("systemuserid", ConditionOperator.Equal, user);
        }

        query.PageInfo = new PagingInfo { PageNumber = 1, Count = FieldPermissionPageSize };
        var granted = new List<string>();
        for (var page = 1; ; page++)
        {
            ct.ThrowIfCancellationRequested();
            var result = await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"The field-permission read returned no result for page {page}.");
            granted.AddRange(result.Entities
                .Where(r => r.Attributes.TryGetValue("entityname", out var t)
                    && t is string rowTable && string.Equals(rowTable, table, StringComparison.OrdinalIgnoreCase))
                .Select(r => r.GetAttributeValue<string>("attributelogicalname"))
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => c!));

            if (!result.MoreRecords)
            {
                return granted;
            }

            if (page >= FieldPermissionMaxPages)
            {
                throw new InvalidOperationException(
                    $"The field-permission read had more than {FieldPermissionMaxPages} pages; it is not taken as an answer.");
            }

            query.PageInfo.PageNumber = page + 1;
            query.PageInfo.PagingCookie = result.PagingCookie;
        }
    }
}
