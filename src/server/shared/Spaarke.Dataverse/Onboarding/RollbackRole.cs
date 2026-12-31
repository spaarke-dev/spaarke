using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace Spaarke.Dataverse.Onboarding;

/// <summary>
/// Whether a user holds the onboarding rollback role (spaarke-data-onboarding-r1 task 042, agreed with uac-r2 2026-12-30): no stage but the
/// rollback runs while the migration user holds it. The BFF asks it before a start, the job before it does the work of a run.
/// </summary>
/// <remarks>
/// <para>The role is found by its name, in any case, as the user's own role and through every team the user is in. The names of a role's copies
/// follow the root role. When task 062 makes the role, its root role id is added here and the question becomes id or name.</para>
/// <para>Component justification (CLAUDE.md §11): Existing: the job's <c>RoleCheck</c>. Extension: it compares the job's identity with a plan of
/// roles for a report, and the BFF cannot reference it. Cost of doing nothing: a stage could load rows while the identity may delete.</para>
/// </remarks>
public static class RollbackRole
{
    /// <summary>The role's name.</summary>
    public const string Name = "Spaarke Onboarding Rollback";

    /// <summary>The stable code of a stage that is refused because the role is held, or because that is not known (ADR-019).</summary>
    public const string HeldCode = "ONBOARDING_ROLLBACK_ROLE_HELD";

    private const int PageSize = 1000;
    private const int MaxPages = 50;
    private const string RoleId = "roleid";
    private const string TeamId = "teamid";
    private const string UserId = "systemuserid";
    private const string RootRole = "parentrootroleid";
    private const string NameColumn = "name";

    /// <summary>Whether <paramref name="userId"/> holds the role, by itself or through a team.</summary>
    /// <exception cref="InvalidDataException">It cannot be told: the user has no role at all, a role is not shown, or an answer is not whole.
    /// The caller treats that, and every read fault, as held.</exception>
    public static async Task<bool> IsHeldAsync(IGenericEntityService entities, Guid userId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("A role is held by a user.", nameof(userId));
        }

        var roles = new HashSet<Guid>(await LinkedAsync(entities, "systemuserroles", UserId, [userId], RoleId, ct).ConfigureAwait(false));
        var teams = await LinkedAsync(entities, "teammembership", UserId, [userId], TeamId, ct).ConfigureAwait(false);
        if (teams.Count > 0)
        {
            roles.UnionWith(await LinkedAsync(entities, "teamroles", TeamId, teams, RoleId, ct).ConfigureAwait(false));
        }

        if (roles.Count == 0)
        {
            throw new InvalidDataException("The user has no role that is shown.");
        }

        var rows = await RowsAsync(entities, "role", [NameColumn, RootRole], RoleId, roles, ct).ConfigureAwait(false);
        if (!rows.Select(row => row.Id).ToHashSet().SetEquals(roles))
        {
            throw new InvalidDataException("A role of the user is not shown.");
        }

        var isHeld = false;
        foreach (var row in rows)
        {
            var name = row.GetAttributeValue<string>(NameColumn);
            var root = row.GetAttributeValue<EntityReference>(RootRole)?.Name;
            if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(root))
            {
                throw new InvalidDataException("A role of the user has no name that is shown.");
            }

            isHeld |= IsTheRole(name) || IsTheRole(root);
        }

        return isHeld;
    }

    private static bool IsTheRole(string? name) => string.Equals(name?.Trim(), Name, StringComparison.OrdinalIgnoreCase);

    private static async Task<IReadOnlyCollection<Guid>> LinkedAsync(
        IGenericEntityService entities, string table, string column, IReadOnlyCollection<Guid> holders, string target, CancellationToken ct)
    {
        var ids = new HashSet<Guid>();
        foreach (var row in await RowsAsync(entities, table, [target], column, holders, ct).ConfigureAwait(false))
        {
            if (row.GetAttributeValue<Guid?>(target) is not { } id || id == Guid.Empty)
            {
                throw new InvalidDataException($"A row of {table} does not say what it links.");
            }

            ids.Add(id);
        }

        return ids;
    }

    /// <summary>Every row, over all pages.</summary>
    private static async Task<List<Entity>> RowsAsync(
        IGenericEntityService entities, string table, string[] columns, string column, IReadOnlyCollection<Guid> values, CancellationToken ct)
    {
        var rows = new List<Entity>();
        foreach (var part in values.Chunk(500))
        {
            var query = new QueryExpression(table) { ColumnSet = new ColumnSet(columns), PageInfo = new PagingInfo { Count = PageSize, PageNumber = 1 } };
            query.Criteria.AddCondition(column, ConditionOperator.In, [.. part.Cast<object>()]);
            for (var page = 1; ; page++)
            {
                var answer = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
                rows.AddRange(answer.Entities);
                if (!answer.MoreRecords)
                {
                    break;
                }

                if (page == MaxPages || string.IsNullOrEmpty(answer.PagingCookie))
                {
                    throw new InvalidDataException($"The rows of {table} could not be read to their end.");
                }

                query.PageInfo = new PagingInfo { Count = PageSize, PageNumber = page + 1, PagingCookie = answer.PagingCookie };
            }
        }

        return rows;
    }
}
