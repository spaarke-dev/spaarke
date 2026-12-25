// P3 (H11c) — a hand-written, stateful fake of IBillingAdminRoleDataverse (ADR-038: no mocking library).
// Holds business units, teams, roles (root roles and business-unit copies), each role's privileges, team and user role
// assignments; applies AddPrivilegesRole / RemovePrivilegeRole to that state and counts every call and every write.

using Sprk.Provisioning.ControlPlane.Handlers.BillingAdminRole;
using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers.BillingAdminRole;

internal sealed class FakeBillingAdminRoleDataverse : IBillingAdminRoleDataverse
{
    public static readonly string[] Verbs = ["Create", "Read", "Write", "Delete", "Append", "AppendTo", "Assign", "Share"];

    public const string CoreUser = "Spaarke Core User";
    public const string BasicUser = "Spaarke Basic User";
    public const string ExternalCollaborator = "Spaarke External Collaborator";

    public Guid RootBu { get; } = Guid.NewGuid();
    public Guid ExternalBu { get; } = Guid.NewGuid();
    public Guid ExternalDefaultTeam { get; } = Guid.NewGuid();

    public List<SecureSetupBusinessUnit> BusinessUnits { get; } = [];
    public Dictionary<Guid, SecureSetupTypedTeam> Teams { get; } = [];
    public Dictionary<string, SecureSetupTableMetadata?> Tables { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Guid> PrivilegeIds { get; } = new(StringComparer.Ordinal);
    public Dictionary<Guid, string> PrivilegeNames { get; } = [];
    public Dictionary<Guid, SecureSetupRole> Roles { get; } = [];
    public Dictionary<Guid, Dictionary<Guid, string>> Held { get; } = [];
    public Dictionary<Guid, List<Guid>> TeamRoles { get; } = [];
    public Dictionary<Guid, List<Guid>> UserRoles { get; } = [];
    public Dictionary<Guid, List<Guid>> UserTeams { get; } = [];

    /// <summary>Copies listed here keep their own (stale) privileges instead of following their root role.</summary>
    public HashSet<Guid> StaleCopies { get; } = [];

    /// <summary>Roles whose writes are accepted but never take.</summary>
    public HashSet<Guid> IgnoreWritesFor { get; } = [];

    /// <summary>Runs after an AddPrivilegesRole takes (a side effect the read-back must catch).</summary>
    public Action<Guid>? AfterAdd { get; set; }

    /// <summary>The method name that throws a Dataverse fault.</summary>
    public string? FailOn { get; set; }

    /// <summary>The fault text <see cref="FailOn"/> throws (default: the method name).</summary>
    public string? FailMessage { get; set; }

    public int Calls { get; private set; }
    public List<string> Writes { get; } = [];

    public Guid BillingRoleId => BillingAdminRoleGrants.Embedded.RoleId;
    public Guid CoreRoleId { get; private set; }
    public Guid BasicRoleId { get; private set; }
    public Guid ExternalCollaboratorRoleId { get; private set; }

    /// <summary>
    /// A stamp after a SpaarkeMaster import: the Billing Administrator role with only its old Read at Global on
    /// sprk_ruleset, Core and Basic User still reading sprk_ruleset at Deep, a copy of each in the External Collaborators
    /// unit, whose default team holds NO role (the state the BFF's placement job requires: ExternalCollaboratorPlacement
    /// refuses a unit whose default team holds one), and the External Collaborator role holding nothing on the Procedure
    /// tables or the Stored File. A test that needs a role on the default team assigns it (the check-1 must-fire cases).
    /// </summary>
    public static FakeBillingAdminRoleDataverse Fresh()
    {
        var f = new FakeBillingAdminRoleDataverse();
        f.BusinessUnits.Add(new SecureSetupBusinessUnit(f.RootBu, "org-root", null));
        f.BusinessUnits.Add(new SecureSetupBusinessUnit(f.ExternalBu, SecureRecordSetupProcedure.ExternalCollaboratorsBusinessUnitName, f.RootBu));
        f.Teams[f.ExternalDefaultTeam] = new SecureSetupTypedTeam(f.ExternalDefaultTeam, "External Collaborators", f.ExternalBu, true, 0);
        var rootTeam = Guid.NewGuid();
        f.Teams[rootTeam] = new SecureSetupTypedTeam(rootTeam, "org-root", f.RootBu, true, 0);

        f.AddTable("sprk_ruleset", "sprk_ruleset");
        f.AddTable("sprk_policy", "sprk_Policy");
        f.AddTable("sprk_policyversion", "sprk_PolicyVersion");
        f.AddTable("sprk_procedure", "sprk_procedure");
        f.AddTable("sprk_procedureversion", "sprk_procedureversion");
        f.AddTable("sprk_procedureassignment", "sprk_procedureassignment");
        f.AddTable("sprk_storedfile", "sprk_storedfile");
        f.AddTable("sprk_ratecard", "sprk_ratecard");
        f.AddTable("sprk_ratecardrate", "sprk_ratecardrate");
        f.AddTable("sprk_timekeeper", "sprk_Timekeeper");
        f.AddLoosePrivilege("prvReadAccount");
        f.AddLoosePrivilege("prvReadPluginAssembly");
        f.AddLoosePrivilege("prvReadSharePointData");

        f.AddRoot(f.BillingRoleId, BillingAdminRoleGrants.Embedded.RoleName);
        f.CoreRoleId = f.AddRoot(Guid.NewGuid(), CoreUser);
        f.BasicRoleId = f.AddRoot(Guid.NewGuid(), BasicUser);
        f.ExternalCollaboratorRoleId = f.AddRoot(Guid.NewGuid(), ExternalCollaborator);
        foreach (var root in new[] { f.BillingRoleId, f.CoreRoleId, f.BasicRoleId, f.ExternalCollaboratorRoleId })
        {
            f.AddCopy(root, f.ExternalBu);
        }

        f.Grant(f.BillingRoleId, "prvReadsprk_ruleset", "Global");
        f.Grant(f.CoreRoleId, "prvReadsprk_ruleset", "Deep");
        f.Grant(f.CoreRoleId, "prvReadAccount", "Global");
        f.Grant(f.BasicRoleId, "prvReadsprk_ruleset", "Deep");
        f.Grant(f.ExternalCollaboratorRoleId, "prvReadAccount", "Basic");
        return f;
    }

    public void AddTable(string logicalName, string schemaName)
    {
        var privileges = Verbs.Select(v =>
        {
            var name = $"prv{v}{schemaName}";
            var id = Guid.NewGuid();
            PrivilegeIds[name] = id;
            PrivilegeNames[id] = name;
            return new SecureSetupPrivilegeDefinition(id, name, v, true, true, true, true);
        }).ToList();
        Tables[logicalName] = new SecureSetupTableMetadata(logicalName, "UserOwned", privileges);
    }

    public void AddLoosePrivilege(string name)
    {
        var id = Guid.NewGuid();
        PrivilegeIds[name] = id;
        PrivilegeNames[id] = name;
    }

    public Guid AddRoot(Guid id, string name)
    {
        Roles[id] = new SecureSetupRole(id, name, RootBu, id, null);
        Held[id] = [];
        return id;
    }

    public Guid AddCopy(Guid rootId, Guid businessUnitId)
    {
        var id = Guid.NewGuid();
        Roles[id] = new SecureSetupRole(id, Roles[rootId].Name, businessUnitId, rootId, null);
        Held[id] = [];
        return id;
    }

    public void Grant(Guid roleId, string privilegeName, string depth) => Held[roleId][PrivilegeIds[privilegeName]] = depth;

    public void AssignToTeam(Guid teamId, Guid roleId)
    {
        if (!TeamRoles.TryGetValue(teamId, out var list))
        {
            TeamRoles[teamId] = list = [];
        }
        list.Add(roleId);
    }

    public Guid AddTeam(string name, int teamType, Guid? businessUnit = null, bool isDefault = false)
    {
        var id = Guid.NewGuid();
        Teams[id] = new SecureSetupTypedTeam(id, name, businessUnit ?? RootBu, isDefault, teamType);
        return id;
    }

    public string DepthOf(Guid roleId, string privilegeName)
        => Effective(roleId).TryGetValue(PrivilegeIds[privilegeName], out var depth) ? depth : "(none)";

    private Dictionary<Guid, string> Effective(Guid roleId)
    {
        var role = Roles[roleId];
        var isCopy = role.ParentRootRoleId is { } parent && parent != role.Id;
        return isCopy && !StaleCopies.Contains(roleId) ? Held[role.ParentRootRoleId!.Value] : Held[roleId];
    }

    private void Enter(string method)
    {
        Calls++;
        if (string.Equals(FailOn, method, StringComparison.Ordinal))
        {
            throw new SecureRecordSetupDataverseException(SecureRecordSetupFaultKind.Other, FailMessage ?? $"{method} failed (fake).");
        }
    }

    private static Task<IReadOnlyList<T>> List<T>(IEnumerable<T> items) => Task.FromResult<IReadOnlyList<T>>(items.ToList());

    private SecureSetupTeam Team(Guid id)
    {
        var t = Teams[id];
        return new SecureSetupTeam(t.Id, t.Name, t.BusinessUnitId, t.IsDefault);
    }

    public Task<IReadOnlyList<SecureSetupBusinessUnit>> FindRootBusinessUnitsAsync(SecureRecordSetupTarget target, CancellationToken cancellationToken)
    {
        Enter(nameof(FindRootBusinessUnitsAsync));
        return List(BusinessUnits.Where(b => b.ParentId is null));
    }

    public Task<IReadOnlyList<SecureSetupBusinessUnit>> FindAllBusinessUnitsByNameAsync(SecureRecordSetupTarget target, string name, CancellationToken cancellationToken)
    {
        Enter(nameof(FindAllBusinessUnitsByNameAsync));
        return List(BusinessUnits.Where(b => string.Equals(b.Name, name, StringComparison.Ordinal)));
    }

    public Task<IReadOnlyList<SecureSetupTeam>> FindDefaultTeamsAsync(SecureRecordSetupTarget target, Guid? businessUnitId, CancellationToken cancellationToken)
    {
        Enter(nameof(FindDefaultTeamsAsync));
        return List(Teams.Values.Where(t => t.IsDefault && t.BusinessUnitId == businessUnitId).Select(t => Team(t.Id)));
    }

    public Task<SecureSetupTableMetadata?> GetTableMetadataAsync(SecureRecordSetupTarget target, string logicalName, CancellationToken cancellationToken)
    {
        Enter(nameof(GetTableMetadataAsync));
        return Task.FromResult(Tables.TryGetValue(logicalName, out var m) ? m : null);
    }

    public Task<SecureSetupRole?> GetRoleAsync(SecureRecordSetupTarget target, Guid roleId, CancellationToken cancellationToken)
    {
        Enter(nameof(GetRoleAsync));
        return Task.FromResult(Roles.TryGetValue(roleId, out var r) ? r : null);
    }

    public Task<IReadOnlyList<SecureSetupRole>> FindRoleCopiesAsync(SecureRecordSetupTarget target, string name, CancellationToken cancellationToken)
    {
        Enter(nameof(FindRoleCopiesAsync));
        return List(Roles.Values.Where(r => string.Equals(r.Name, name, StringComparison.Ordinal)));
    }

    public Task<IReadOnlyList<SecureSetupRole>> ListRoleCopiesAsync(SecureRecordSetupTarget target, Guid rootRoleId, CancellationToken cancellationToken)
    {
        Enter(nameof(ListRoleCopiesAsync));
        return List(Roles.Values.Where(r => r.Id == rootRoleId || r.ParentRootRoleId == rootRoleId));
    }

    public Task<IReadOnlyList<SecureSetupTeam>> ListRoleTeamsAsync(SecureRecordSetupTarget target, Guid roleId, CancellationToken cancellationToken)
    {
        Enter(nameof(ListRoleTeamsAsync));
        return List(TeamRoles.Where(kv => kv.Value.Contains(roleId)).Select(kv => Team(kv.Key)));
    }

    public Task<IReadOnlyList<SecureSetupTypedTeam>> ListGroupTeamsAsync(SecureRecordSetupTarget target, CancellationToken cancellationToken)
    {
        // Deliberately returns every team: the handler keeps only types 2 and 3 itself.
        Enter(nameof(ListGroupTeamsAsync));
        return List(Teams.Values);
    }

    public Task<IReadOnlyList<SecureSetupRole>> ListTeamRolesAsync(SecureRecordSetupTarget target, Guid teamId, CancellationToken cancellationToken)
    {
        Enter(nameof(ListTeamRolesAsync));
        return List((TeamRoles.TryGetValue(teamId, out var ids) ? ids : []).Select(id => Roles[id]));
    }

    public Task<IReadOnlyList<SecureSetupRole>> ListUserRolesAsync(SecureRecordSetupTarget target, Guid systemUserId, CancellationToken cancellationToken)
    {
        Enter(nameof(ListUserRolesAsync));
        return List((UserRoles.TryGetValue(systemUserId, out var ids) ? ids : []).Select(id => Roles[id]));
    }

    public Task<IReadOnlyList<SecureSetupTeam>> ListUserTeamsAsync(SecureRecordSetupTarget target, Guid systemUserId, CancellationToken cancellationToken)
    {
        Enter(nameof(ListUserTeamsAsync));
        return List((UserTeams.TryGetValue(systemUserId, out var ids) ? ids : []).Select(Team));
    }

    public Task<IReadOnlyList<SecureSetupHeldPrivilege>> GetRolePrivilegesAsync(SecureRecordSetupTarget target, Guid roleId, CancellationToken cancellationToken)
    {
        Enter(nameof(GetRolePrivilegesAsync));
        return List(Effective(roleId).Select(kv => new SecureSetupHeldPrivilege(kv.Key, PrivilegeNames[kv.Key], kv.Value)));
    }

    public Task<IReadOnlyList<Guid>> ListPrivilegeRoleHoldersAsync(SecureRecordSetupTarget target, Guid privilegeId, CancellationToken cancellationToken)
    {
        Enter(nameof(ListPrivilegeRoleHoldersAsync));
        return List(Roles.Keys.Where(id => Effective(id).ContainsKey(privilegeId)));
    }

    public Task AddPrivilegesAsync(SecureRecordSetupTarget target, Guid roleId, Guid businessUnitId, IReadOnlyList<SecureSetupPrivilege> privileges, string depth, CancellationToken cancellationToken)
    {
        Enter(nameof(AddPrivilegesAsync));
        Writes.Add($"add {Roles[roleId].Name} {depth} x{privileges.Count}");
        if (!IgnoreWritesFor.Contains(roleId))
        {
            foreach (var p in privileges)
            {
                Held[roleId][p.Id] = depth;
            }
            AfterAdd?.Invoke(roleId);
        }
        return Task.CompletedTask;
    }

    public Task RemovePrivilegeAsync(SecureRecordSetupTarget target, Guid roleId, Guid privilegeId, CancellationToken cancellationToken)
    {
        Enter(nameof(RemovePrivilegeAsync));
        Writes.Add($"remove {Roles[roleId].Name} {PrivilegeNames[privilegeId]}");
        if (!IgnoreWritesFor.Contains(roleId))
        {
            Held[roleId].Remove(privilegeId);
        }
        return Task.CompletedTask;
    }
}
