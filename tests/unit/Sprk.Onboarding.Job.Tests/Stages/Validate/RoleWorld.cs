using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Onboarding.Job.Stages.Validate.EnvironmentChecks;
using Sprk.Onboarding.Job.Tests.Mapping.CodeLists;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>
/// An environment in which the job's identity holds exactly the planned roles, by their routes. A test changes one thing. The answers follow
/// the platform: what the identity can do is computed over all its roles, a privilege that is not held is left out, a name the environment
/// does not know fails the whole question, and a table shows only what the query asks for.
/// </summary>
internal sealed class RoleWorld
{
    public static readonly Guid User = new("00000000-0000-0000-0000-0000000000a1");
    public static readonly Guid Unit = new("00000000-0000-0000-0000-0000000000b1");
    public static readonly Guid DefaultTeam = new("00000000-0000-0000-0000-0000000000d1");
    public static readonly Guid MigrationRoot = new("743346f6-f4ef-4fcc-b6b0-b7185a301e82");
    public static readonly Guid BasicRoot = new("11f93c04-ddf6-f011-8406-7c1e520aa4df");
    public static readonly Guid MigrationCopy = new("00000000-0000-0000-0000-0000000000c1");
    public static readonly Guid BasicCopy = new("00000000-0000-0000-0000-0000000000c2");

    private static readonly string[] AllRights = ["Create", "Read", "Write", "Delete", "Append", "AppendTo", "Assign", "Share"];
    private readonly Dictionary<string, Guid> _ids = new(StringComparer.Ordinal);

    public RoleWorld()
    {
        var plan = MigrationRolePlan.Embedded();
        Holds[MigrationCopy] = [.. plan.Rights.SelectMany(table => table.Value.Select(right => Held(table.Key, right.Key, right.Value))),
            .. plan.PlatformDefaults.Select(name => new HeldPrivilege(Id(name), PrivilegeDepth.Global, false, Unit))];
        Holds[BasicCopy] = [.. new[] { "Create", "Write", "Assign", "Delete", "Share", "Read" }.Select(right => Held("contact", right, PrivilegeDepth.Basic)),
            Held("account", "Delete", PrivilegeDepth.Global)];
        Named = [.. plan.PlatformDefaults, "prvBypassCustomPlugins", "prvBypassCustomBusinessLogic"];
        Dataverse = new ReadOnlyDataverse
        {
            Reads = Read,
            Retrieves = (_, _) => new Entity { ["businessunitid"] = new EntityReference("businessunit", Unit) },
            TablePrivileges = table => Fails.Contains(table)
                ? throw new TimeoutException(table)
                : [.. AllRights.Except(LackingRights.Where(right => right.Table == table).Select(right => right.Right)).Select(right => new TablePrivilege(Id(NameOf(table, right)), NameOf(table, right), right))],
            RolePrivileges = role => Fails.Contains("role privileges") ? throw new TimeoutException() : Holds[role],
            UserPrivileges = Effective,
        };
    }

    public ReadOnlyDataverse Dataverse { get; }

    /// <summary>Per role copy what it holds.</summary>
    public Dictionary<Guid, List<HeldPrivilege>> Holds { get; } = [];

    /// <summary>The roles the environment shows: copy, root, name.</summary>
    public List<(Guid Copy, Guid Root, string Name)> Roles { get; } =
        [(MigrationCopy, MigrationRoot, "Spaarke Onboarding Migration"), (BasicCopy, BasicRoot, "Spaarke Basic User")];

    /// <summary>The unit of a role copy that is not <see cref="Unit"/>; empty when the environment names none.</summary>
    public Dictionary<Guid, Guid> Units { get; } = [];

    /// <summary>The unit Dataverse names for what a role gives, when it is another than the copy's.</summary>
    public Dictionary<Guid, Guid> Anchors { get; } = [];

    public List<Guid> OwnRoles { get; } = [MigrationCopy];

    public List<Guid> TeamRoles { get; } = [BasicCopy];

    public List<Guid> Teams { get; } = [DefaultTeam];

    public List<Guid> DefaultTeams { get; } = [DefaultTeam];

    /// <summary>The privileges found by name.</summary>
    public List<string> Named { get; }

    /// <summary>Rights the environment does not have for a table.</summary>
    public List<(string Table, string Right)> LackingRights { get; } = [];

    /// <summary>The questions that fail: a table's name, or the name of a question.</summary>
    public HashSet<string> Fails { get; } = [];

    /// <summary>Privileges Dataverse leaves out of its answer about the user.</summary>
    public HashSet<string> LeftOut { get; } = [];

    public HeldPrivilege Held(string table, string right, PrivilegeDepth depth, bool isFiltered = false) => new(Id(NameOf(table, right)), depth, isFiltered, Unit);

    public HeldPrivilege Held(string name) => new(Id(name), PrivilegeDepth.Global, false, Unit);

    private static string NameOf(string table, string right) => $"prv{right}{table}";

    private Guid Id(string name)
    {
        if (!_ids.TryGetValue(name, out var id))
        {
            _ids[name] = id = Guid.NewGuid();
        }

        return id;
    }

    private List<HeldPrivilege> Effective(Guid user, IReadOnlyCollection<string> names)
    {
        if (user != User || Fails.Contains("effective") || names.Any(name => !_ids.ContainsKey(name)))
        {
            throw new InvalidOperationException("The privilege does not exist.");
        }

        var asked = names.Except(LeftOut).Select(Id).ToHashSet();
        return [.. OwnRoles.Concat(TeamRoles).SelectMany(role => Holds[role].Select(line => line with { Unit = Anchors.GetValueOrDefault(role, Units.GetValueOrDefault(role, Unit)) })).Where(line => asked.Contains(line.Id))];
    }

    private EntityCollection Read(QueryExpression query)
    {
        if (Fails.Contains(query.EntityName))
        {
            throw new TimeoutException(query.EntityName);
        }

        object Asked(string column) => query.Criteria.Conditions.Single(condition => condition.AttributeName == column).Values.Single();
        return new EntityCollection([.. query.EntityName switch
        {
            "systemuser" => [new Entity("systemuser", User)],
            "privilege" => Named.Select(name => new Entity("privilege", Id(name)) { ["name"] = name }),
            "team" when Asked("businessunitid").Equals(Unit) && Asked("isdefault").Equals(true) => DefaultTeams.Select(id => new Entity("team", id)),
            "teammembership" when Asked("systemuserid").Equals(User) => Links("teamid", Teams),
            "systemuserroles" when Asked("systemuserid").Equals(User) => Links("roleid", OwnRoles),
            "teamroles" when Asked("teamid").Equals(DefaultTeam) => Links("roleid", TeamRoles),
            "role" => Roles.Where(role => query.Criteria.Conditions.Single().Values.Contains(role.Copy)).Select(role => new Entity("role", role.Copy)
            {
                ["name"] = role.Name,
                ["parentrootroleid"] = new EntityReference("role", role.Root),
                ["businessunitid"] = Units.GetValueOrDefault(role.Copy, Unit) is var unit && unit == Guid.Empty ? null : new EntityReference("businessunit", unit),
            }),
            _ => throw new NotSupportedException(query.EntityName),
        }]);

        IEnumerable<Entity> Links(string column, List<Guid> ids) => ids.Select(id => new Entity(query.EntityName, Guid.NewGuid()) { [column] = id });
    }
}
