using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Admin;

namespace Sprk.Bff.Api.Tests.Services.Rules.Admin;

/// <summary>
/// spaarke-rules-engine-r1 task 418 (uac-r2 K4): an in-memory slice of Dataverse security for <see cref="DocketingAdminRoleGrant"/>. It holds
/// the tables a privilege can reach a user through: <c>role</c> (with <c>parentrootroleid</c>; only a root copy carries privileges),
/// <c>roleprivileges</c>, <c>privilege</c>, the user's own <c>systemuserroles</c>, and a team's <c>teamroles</c> and <c>teammembership</c>. Queries
/// are answered by a small inner-join interpreter (Equal conditions, nested inner links), so the test asks Dataverse's question of the data
/// rather than checking the query's text: a query that read <c>teamroles</c> would find the team grant and fail the must-fire test.
/// </summary>
internal sealed class DocketingRoleWorld
{
    public static readonly Guid DocketingRootRole = Guid.Parse("70000418-0000-4000-8000-0000000000d1");
    public static readonly Guid DocketingChildCopy = Guid.Parse("70000418-0000-4000-8000-0000000000d2");
    public static readonly Guid RestrictedContentRole = Guid.Parse("70000418-0000-4000-8000-0000000000e1");
    public static readonly Guid OrdinaryRole = Guid.Parse("70000418-0000-4000-8000-0000000000f1");
    /// <summary>A role holding the marker privilege at Deep (Parent: Child Business Units), below Organization.</summary>
    public static readonly Guid DeepReaderRole = Guid.Parse("70000418-0000-4000-8000-0000000000e2");
    public const int Basic = 1;
    public const int Deep = 4;
    public const int Organization = 8;
    public static readonly Guid RestrictedContentTeam = Guid.Parse("70000418-0000-4000-8000-0000000000a1");

    private static readonly Guid MarkerPrivilege = Guid.Parse("70000418-0000-4000-8000-0000000000b1");
    private static readonly Guid OtherPrivilege = Guid.Parse("70000418-0000-4000-8000-0000000000b2");

    private readonly Dictionary<string, List<Entity>> _tables = new(StringComparer.OrdinalIgnoreCase);

    public DocketingRoleWorld()
    {
        Add("privilege", ("privilegeid", MarkerPrivilege), ("name", DocketingAdminMarker.PrivilegeName));
        Add("privilege", ("privilegeid", OtherPrivilege), ("name", "prvReadsprk_matter"));

        // The Docketing administrator role (root, and its copy in a child business unit), the restricted-content owner role (it holds the
        // same Read so its team can own change sets), and an ordinary role.
        // Depths as Dataverse stores them (privilegedepthmask): Basic 1, Organization 8.
        Role(DocketingRootRole, DocketingRootRole, Organization, MarkerPrivilege);
        Role(DocketingChildCopy, DocketingRootRole);
        Role(RestrictedContentRole, RestrictedContentRole, Basic, MarkerPrivilege);
        Role(OrdinaryRole, OrdinaryRole, Organization, OtherPrivilege);
        Role(DeepReaderRole, DeepReaderRole, Deep, MarkerPrivilege);
        Add("teamroles", ("teamid", RestrictedContentTeam), ("roleid", RestrictedContentRole));
    }

    /// <summary>Questions asked (a fault test counts them).</summary>
    public int Queries { get; private set; }

    /// <summary>When set, every query throws it.</summary>
    public Exception? Throws { get; set; }

    /// <summary>Assigns <paramref name="role"/> to <paramref name="user"/> directly.</summary>
    public DocketingRoleWorld Assign(Guid user, Guid role)
    {
        Add("systemuserroles", ("systemuserid", user), ("roleid", role));
        return this;
    }

    /// <summary>Makes <paramref name="user"/> a member of <paramref name="team"/> (inheriting its roles).</summary>
    public DocketingRoleWorld Join(Guid user, Guid team)
    {
        Add("teammembership", ("systemuserid", user), ("teamid", team));
        return this;
    }

    /// <summary>Gives <paramref name="team"/> the role <paramref name="role"/> (its members inherit it).</summary>
    public DocketingRoleWorld AddTeamRole(Guid team, Guid role)
    {
        Add("teamroles", ("teamid", team), ("roleid", role));
        return this;
    }

    /// <summary>A grant service over this world, with the caller resolving to <paramref name="caller"/> (null: unresolved).</summary>
    public DocketingAdminRoleGrant Grant(Func<Guid?> caller) =>
        new(new Resolver(caller), Service(), Microsoft.Extensions.Logging.Abstractions.NullLogger<DocketingAdminRoleGrant>.Instance);

    public IGenericEntityService Service()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression q, CancellationToken _) =>
            {
                Queries++;
                return Throws is { } ex ? Task.FromException<EntityCollection>(ex) : Task.FromResult(Evaluate(q));
            });
        return entities.Object;
    }

    private void Role(Guid id, Guid root, int depth = 0, params Guid[] privileges)
    {
        Add("role", ("roleid", id), ("parentrootroleid", root));
        foreach (var privilege in privileges)
        {
            Add("roleprivileges", ("roleid", id), ("privilegeid", privilege), ("privilegedepthmask", depth));
        }
    }

    private void Add(string table, params (string Column, object Value)[] values)
    {
        var row = new Entity(table, Guid.NewGuid());
        foreach (var (column, value) in values)
        {
            row[column] = value;
        }

        (_tables.TryGetValue(table, out var rows) ? rows : _tables[table] = []).Add(row);
    }

    private IEnumerable<Entity> Table(string name) => _tables.TryGetValue(name, out var rows) ? rows : [];

    private EntityCollection Evaluate(QueryExpression query)
    {
        var rows = Table(query.EntityName)
            .Where(row => Matches(row, query.Criteria) && query.LinkEntities.All(link => Joins(row, link)));
        if (query.TopCount is { } top)
        {
            rows = rows.Take(top);
        }

        return new EntityCollection(rows.ToList());
    }

    private bool Joins(Entity from, LinkEntity link)
    {
        if (link.JoinOperator != JoinOperator.Inner)
        {
            throw new NotSupportedException("The role world answers inner joins only.");
        }

        var key = from.Contains(link.LinkFromAttributeName) ? from[link.LinkFromAttributeName] : null;
        return Table(link.LinkToEntityName).Any(row =>
            Equals(row.Contains(link.LinkToAttributeName) ? row[link.LinkToAttributeName] : null, key)
            && Matches(row, link.LinkCriteria)
            && link.LinkEntities.All(inner => Joins(row, inner)));
    }

    private static bool Matches(Entity row, FilterExpression? filter)
    {
        if (filter is null)
        {
            return true;
        }

        if (filter.FilterOperator != LogicalOperator.And || filter.Filters.Count > 0)
        {
            throw new NotSupportedException("The role world answers flat AND filters only.");
        }

        return filter.Conditions.All(condition =>
        {
            if (condition.Operator != ConditionOperator.Equal || condition.Values.Count != 1)
            {
                throw new NotSupportedException("The role world answers Equal conditions only.");
            }

            var actual = row.Contains(condition.AttributeName) ? row[condition.AttributeName] : null;
            return actual is string text && condition.Values[0] is string wanted
                ? string.Equals(text, wanted, StringComparison.OrdinalIgnoreCase)
                : Equals(actual, condition.Values[0]);
        });
    }

    private sealed class Resolver(Func<Guid?> caller) : Sprk.Bff.Api.Services.Ai.Context.ICallerSystemUserResolver
    {
        public Task<Sprk.Bff.Api.Services.Ai.Context.CallerSystemUserResolution> ResolveAsync(System.Security.Claims.ClaimsPrincipal? principal, CancellationToken ct) =>
            Task.FromResult(caller() is { } id
                ? Sprk.Bff.Api.Services.Ai.Context.CallerSystemUserResolution.Resolved(id.ToString("D"))
                : Sprk.Bff.Api.Services.Ai.Context.CallerSystemUserResolution.Unresolved("no-matching-systemuser"));
    }
}
