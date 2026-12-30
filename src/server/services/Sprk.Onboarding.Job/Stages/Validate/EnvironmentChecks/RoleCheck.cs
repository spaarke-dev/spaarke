using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Rows.Facts;

namespace Sprk.Onboarding.Job.Stages.Validate.EnvironmentChecks;

/// <summary>
/// The section <c>environment.role</c>: whether the job's own identity holds exactly what <see cref="MigrationRolePlan"/> says. It compares
/// the teams the identity is in, the roles by their root role, route and business unit, the privileges of the migration role and of the default team's
/// roles, and what Dataverse says the identity can do over all of them.
/// </summary>
/// <remarks>
/// <para>It holds no batch back: a role can change after the approval, so the load asks again and refuses on anything but
/// <see cref="EnvironmentFindings.Passed"/>.</para>
/// <para>It reads the role copies of the identity's own unit; the role script reads the root roles too. The section names codes, tables,
/// rights and roles, and no user.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <c>Set-OnboardingMigrationUser.ps1 -VerifyRoles</c>. Extension: a person
/// runs it, once. Cost of doing nothing: a load runs with other rights than the approved ones.</para>
/// </remarks>
internal sealed class RoleCheck(IGenericEntityService dataverse, SdkColumnReadPermissionSource identity) : IValidationCheck
{
    /// <summary>The identity is in a team other than the default team of its own unit.</summary>
    public const string OtherTeam = "other_team";

    /// <summary>A role is not a planned one.</summary>
    public const string UnplannedRole = "unplanned_role";

    /// <summary>A planned role comes by another route than its own.</summary>
    public const string OtherRoute = "other_route";

    /// <summary>A planned role does not come by its route.</summary>
    public const string PlannedRoleMissing = "planned_role_missing";

    /// <summary>The migration role lacks a planned privilege, or holds it less deep.</summary>
    public const string PrivilegeMissing = "privilege_missing";

    /// <summary>The migration role holds a privilege that is not planned, or deeper than planned.</summary>
    public const string PrivilegeNotPlanned = "privilege_not_planned";

    /// <summary>A role of the default team adds a right on a table the job writes.</summary>
    public const string TeamRight = "team_right";

    /// <summary>Over all its roles the identity can do more on a table the job writes than the plan and its exceptions say.</summary>
    public const string EffectiveRight = "effective_right";

    /// <summary>The identity can switch custom logic off.</summary>
    public const string Bypass = "bypass";

    /// <summary>The identity does not see every row of a table it must see whole.</summary>
    public const string ReadDepth = "read_depth";

    /// <summary>A role, or a right, counts from another business unit than the identity's own.</summary>
    public const string OtherUnit = "other_unit";

    private const string RoleTable = "role";
    private const string RoleId = "roleid";
    private const string RootRole = "parentrootroleid";
    private const string UserId = "systemuserid";
    private const string TeamId = "teamid";
    private const string NameColumn = "name";
    private static readonly string[] WrittenRights = ["Create", "Write", "Assign", "Delete", "Share"];

    private readonly MigrationRolePlan _plan = MigrationRolePlan.Embedded();

    public string SectionName => RequiredChecks.EnvironmentRole;

    public async Task<ValidationCheckResult> CheckAsync(ValidationContext context, Func<RowFinding, ValueTask> report, CancellationToken ct)
    {
        var findings = new EnvironmentFindings();
        if (await findings.AskAsync("the job's own user", () => IdentityAsync(ct), ct).ConfigureAwait(false) is { } me)
        {
            var known = await PrivilegesAsync(findings, ct).ConfigureAwait(false);
            await RolesAsync(me, known, findings, ct).ConfigureAwait(false);
            if (known.IsWhole(_plan)) // half a list of names would prove half of what the identity can do
            {
                await EffectiveAsync(me, known, findings, ct).ConfigureAwait(false);
            }
        }

        return new ValidationCheckResult(findings.ToJson(("rulesHash", _plan.Hash)), findings.State != EnvironmentFindings.Passed);
    }

    private async Task<Identity> IdentityAsync(CancellationToken ct)
    {
        var user = await identity.ReadOwnUserIdAsync(ct).ConfigureAwait(false) ?? throw new InvalidDataException("No user.");
        var row = await dataverse.RetrieveAsync(RecordCreatorPersonColumn.TargetEntity, user, [BusinessUnitScopes.UnitColumn], ct).ConfigureAwait(false);
        return new Identity(user, row.GetAttributeValue<EntityReference>(BusinessUnitScopes.UnitColumn)?.Id ?? throw new InvalidDataException("No unit."));
    }

    /// <summary>What the plan's privileges are called here: those of its tables, the platform defaults and every bypass.</summary>
    private async Task<KnownPrivileges> PrivilegesAsync(EnvironmentFindings findings, CancellationToken ct)
    {
        var tables = new Dictionary<string, IReadOnlyList<TablePrivilege>>(StringComparer.Ordinal);
        foreach (var (table, rights) in _plan.Rights)
        {
            if (await findings.AskAsync($"the privileges of {table}", OfTableAsync, ct).ConfigureAwait(false) is { } found)
            {
                tables[table] = found;
            }

            async Task<IReadOnlyList<TablePrivilege>> OfTableAsync()
            {
                var all = await dataverse.GetTablePrivilegesAsync(table, ct).ConfigureAwait(false);
                return rights.Keys.All(right => all.Any(privilege => privilege.Right == right)) ? all : throw new InvalidDataException("A planned right is unknown.");
            }
        }

        return new KnownPrivileges(tables, await findings.AskAsync("the privileges by name", ByNameAsync, ct).ConfigureAwait(false));

        async Task<Dictionary<Guid, string>> ByNameAsync()
        {
            var query = new QueryExpression("privilege") { ColumnSet = new ColumnSet(NameColumn), Criteria = new FilterExpression(LogicalOperator.Or) };
            query.Criteria.AddCondition(NameColumn, ConditionOperator.In, [.. _plan.PlatformDefaults]);
            query.Criteria.AddCondition(NameColumn, ConditionOperator.Like, "%bypass%");
            var names = (await RowsAsync(query, ct).ConfigureAwait(false)).ToDictionary(row => row.Id, row => row.GetAttributeValue<string>(NameColumn));
            return names.Values.Any(IsBypass) ? names : throw new InvalidDataException("No bypass privilege is named, and the platform has some.");
        }
    }

    private async Task RolesAsync(Identity me, KnownPrivileges known, EnvironmentFindings findings, CancellationToken ct)
    {
        var defaultTeam = await findings.AskAsync("the default team of the identity's unit", DefaultTeamAsync, ct).ConfigureAwait(false);
        if (defaultTeam is not null)
        {
            var teams = await findings.AskAsync("the teams the identity is in", () => TeamsAsync(defaultTeam.Id), ct).ConfigureAwait(false);
            foreach (var team in (teams ?? []).Where(team => team != defaultTeam.Id))
            {
                findings.Gap(OtherTeam, ("team", team.ToString()));
            }
        }

        var own = await findings.AskAsync("the roles of the identity", () => RolesOfAsync("systemuserroles", UserId, me.User, ct), ct).ConfigureAwait(false);
        var ofTeam = defaultTeam is null
            ? null
            : await findings.AskAsync("the roles of the default team", () => RolesOfAsync("teamroles", TeamId, defaultTeam.Id, ct), ct).ConfigureAwait(false);
        foreach (var (roles, isDirect) in new[] { (own, true), (ofTeam, false) })
        {
            if (roles is not null)
            {
                await HeldRolesAsync(roles, isDirect).ConfigureAwait(false);
            }
        }

        async Task HeldRolesAsync(List<Entity> roles, bool isDirect)
        {
            foreach (var role in roles)
            {
                var (root, name) = (RootOf(role), role.GetAttributeValue<string>(NameColumn));
                if (!_plan.PlannedRoles.Any(planned => planned.RootId == root && planned.IsDirect == isDirect))
                {
                    var code = _plan.PlannedRoles.Any(planned => planned.RootId == root) ? OtherRoute : UnplannedRole;
                    findings.Gap(code, ("role", name), ("rootRole", root.ToString()), ("route", RouteOf(isDirect)));
                }

                var unit = role.GetAttributeValue<EntityReference>(BusinessUnitScopes.UnitColumn).Id;
                if (unit != me.Unit)
                {
                    findings.Gap(OtherUnit, ("role", name), ("rootRole", root.ToString()), ("route", RouteOf(isDirect)), ("unit", unit.ToString()));
                }

                var holds = await findings.AskAsync($"the privileges of the role {name}", () => dataverse.GetRolePrivilegesAsync(role.Id, ct), ct).ConfigureAwait(false);
                if (holds is not null && !isDirect)
                {
                    OfTeamRole(root, name, holds, known, findings);
                }
                else if (holds is not null && root == _plan.Role && known.IsWhole(_plan))
                {
                    OfMigrationRole(holds, known, findings);
                }
            }

            foreach (var planned in _plan.PlannedRoles.Where(planned => planned.IsDirect == isDirect && !roles.Exists(role => RootOf(role) == planned.RootId)))
            {
                findings.Gap(PlannedRoleMissing, ("role", planned.Name), ("rootRole", planned.RootId.ToString()), ("route", RouteOf(isDirect)));
            }
        }

        async Task<Entity> DefaultTeamAsync()
        {
            var query = new QueryExpression(BusinessUnitScopes.TeamTable) { ColumnSet = new ColumnSet(TeamId) };
            query.Criteria.AddCondition(BusinessUnitScopes.UnitColumn, ConditionOperator.Equal, me.Unit);
            query.Criteria.AddCondition("isdefault", ConditionOperator.Equal, true);
            return await RowsAsync(query, ct).ConfigureAwait(false) is [var one] ? one : throw new InvalidDataException("Not one default team.");
        }

        async Task<List<Guid>> TeamsAsync(Guid itself)
        {
            var teams = await LinkedAsync("teammembership", UserId, me.User, TeamId, ct).ConfigureAwait(false);
            return teams.Contains(itself) ? teams : throw new InvalidDataException("The default team is not named, and every user of a unit is in it.");
        }
    }

    /// <summary>The migration role holds the plan and nothing else, what Dataverse puts on every role apart.</summary>
    private void OfMigrationRole(IReadOnlyList<HeldPrivilege> holds, KnownPrivileges known, EnvironmentFindings findings)
    {
        var held = holds.ToLookup(line => line.Id);
        var planned = new HashSet<Guid>();
        foreach (var (table, rights) in _plan.Rights)
        {
            foreach (var (right, depth) in rights)
            {
                var id = known.Tables[table].First(privilege => privilege.Right == right).Id;
                planned.Add(id);
                if (!held[id].Any(line => !line.IsFiltered && line.Depth >= depth))
                {
                    findings.Gap(PrivilegeMissing, ("table", table), ("right", right), ("depth", Deepest(held[id])));
                }
                else if (held[id].Any(line => line.IsFiltered || line.Depth > depth))
                {
                    findings.Gap(PrivilegeNotPlanned, ("table", table), ("right", right), ("depth", Deepest(held[id])));
                }
            }
        }

        var ofTables = known.Tables.SelectMany(table => table.Value.Select(privilege => (Table: table.Key, Privilege: privilege))).ToLookup(line => line.Privilege.Id);
        foreach (var extra in held.Where(lines => !planned.Contains(lines.Key)))
        {
            var name = known.ByName!.GetValueOrDefault(extra.Key);
            if (name is null || !_plan.PlatformDefaults.Contains(name))
            {
                var (table, privilege) = ofTables[extra.Key].FirstOrDefault();
                findings.Gap(PrivilegeNotPlanned, ("table", table), ("right", privilege?.Right), ("privilege", name ?? extra.Key.ToString()), ("depth", Deepest(extra)));
            }
        }
    }

    /// <summary>What a role that comes through the default team adds on the tables the job writes.</summary>
    private void OfTeamRole(Guid root, string name, IReadOnlyList<HeldPrivilege> holds, KnownPrivileges known, EnvironmentFindings findings)
    {
        foreach (var bypass in (known.ByName ?? new Dictionary<Guid, string>()).Where(privilege => IsBypass(privilege.Value) && holds.Any(line => line.Id == privilege.Key)))
        {
            findings.Gap(Bypass, ("privilege", bypass.Value));
        }

        foreach (var table in _plan.Written.Where(known.Tables.ContainsKey))
        {
            foreach (var privilege in known.Tables[table].Where(privilege => _plan.TeamRefusedRights.Contains(privilege.Right)))
            {
                List<HeldPrivilege> lines = [.. holds.Where(line => line.Id == privilege.Id)];
                if (lines.Exists(line => line.IsFiltered || !_plan.TeamRightExceptions.Any(exception => !exception.IsDirect && exception.RoleRootId == root
                    && exception.Table == table && exception.Right == privilege.Right && line.Depth <= exception.MaxDepth)))
                {
                    findings.Gap(TeamRight, ("role", name), ("table", table), ("right", privilege.Right), ("depth", Deepest(lines)));
                }
            }
        }
    }

    /// <summary>What Dataverse itself says the identity can do, over its own roles and those of its teams.</summary>
    private async Task EffectiveAsync(Identity me, KnownPrivileges known, EnvironmentFindings findings, CancellationToken ct)
    {
        List<(string Table, TablePrivilege Privilege)> written = [.. _plan.Written.SelectMany(table =>
            known.Tables[table].Where(privilege => WrittenRights.Contains(privilege.Right)).Select(privilege => (table, privilege)))];
        List<(string Table, TablePrivilege Privilege)> whole = [.. _plan.ReadWhole.Select(table => (table, known.Tables[table].First(privilege => privilege.Right == "Read")))];
        List<KeyValuePair<Guid, string>> bypass = [.. known.ByName!.Where(privilege => IsBypass(privilege.Value))];
        if (await findings.AskAsync("what the identity can do", HeldAsync, ct).ConfigureAwait(false) is not { } held)
        {
            return;
        }

        foreach (var unit in held.SelectMany(lines => lines).Select(line => line.Unit).Where(unit => unit != me.Unit).Distinct())
        {
            findings.Gap(OtherUnit, ("unit", unit.ToString()));
        }

        foreach (var (table, privilege) in written.Where(line => held.Contains(line.Privilege.Id)))
        {
            List<PrivilegeDepth> allowed = [.. _plan.TeamRightExceptions.Where(line => line.Table == table && line.Right == privilege.Right).Select(line => line.MaxDepth)];
            if (_plan.Rights[table].TryGetValue(privilege.Right, out var planned))
            {
                allowed.Add(planned);
            }

            if (allowed.Count == 0 || held[privilege.Id].Any(line => line.IsFiltered || line.Depth > allowed.Max()))
            {
                findings.Gap(EffectiveRight, ("table", table), ("right", privilege.Right), ("depth", Deepest(held[privilege.Id])));
            }
        }

        foreach (var (table, privilege) in whole.Where(line => !SeesAll(held[line.Privilege.Id])))
        {
            findings.Gap(ReadDepth, ("table", table), ("right", privilege.Right), ("depth", Deepest(held[privilege.Id])));
        }

        foreach (var (_, name) in bypass.Where(privilege => held.Contains(privilege.Key)))
        {
            findings.Gap(Bypass, ("privilege", name));
        }

        async Task<ILookup<Guid, HeldPrivilege>> HeldAsync()
        {
            List<string> names = [.. written.Concat(whole).Select(line => line.Privilege.Name).Concat(bypass.Select(privilege => privilege.Value)).Distinct(StringComparer.Ordinal)];
            var answer = (await dataverse.GetHeldPrivilegesAsync(me.User, names, ct).ConfigureAwait(false)).ToLookup(line => line.Id);

            // Dataverse leaves out what is not held and says nothing. The planned rights, which must be held, prove that it answered.
            return answer.SelectMany(lines => lines).All(line => line.Unit != Guid.Empty) && written.TrueForAll(line => !_plan.Rights[line.Table].ContainsKey(line.Privilege.Right) || answer.Contains(line.Privilege.Id))
                ? answer
                : throw new InvalidDataException("A planned right is not in the answer, or a right has no unit.");
        }
    }

    /// <summary>Whether <paramref name="lines"/> of a Read reach every row of the table.</summary>
    internal static bool SeesAll(IEnumerable<HeldPrivilege> lines) => lines.Any(line => line is { IsFiltered: false, Depth: PrivilegeDepth.Global });

    /// <summary>The roles that a link table gives <paramref name="holder"/>. The link table hides nothing and the role table shows the roles of
    /// some units only, so a role that is not shown makes the answer incomplete.</summary>
    private async Task<List<Entity>> RolesOfAsync(string table, string column, Guid holder, CancellationToken ct)
    {
        var ids = await LinkedAsync(table, column, holder, RoleId, ct).ConfigureAwait(false);
        if (ids.Count == 0)
        {
            return [];
        }

        var query = new QueryExpression(RoleTable) { ColumnSet = new ColumnSet(NameColumn, RootRole, BusinessUnitScopes.UnitColumn) };
        query.Criteria.AddCondition(RoleId, ConditionOperator.In, [.. ids.Cast<object>()]);
        var roles = await RowsAsync(query, ct).ConfigureAwait(false);
        return roles.Select(role => role.Id).ToHashSet().SetEquals(ids) && roles.TrueForAll(role => role.GetAttributeValue<EntityReference>(BusinessUnitScopes.UnitColumn) is not null)
            ? roles
            : throw new InvalidDataException("A role, or its unit, is not shown.");
    }

    private async Task<List<Guid>> LinkedAsync(string table, string column, Guid holder, string target, CancellationToken ct)
    {
        var query = new QueryExpression(table) { ColumnSet = new ColumnSet(target) };
        query.Criteria.AddCondition(column, ConditionOperator.Equal, holder);
        return [.. (await RowsAsync(query, ct).ConfigureAwait(false)).Select(row => row.GetAttributeValue<Guid>(target)).Distinct()];
    }

    private async Task<List<Entity>> RowsAsync(QueryExpression query, CancellationToken ct)
    {
        var rows = new List<Entity>();
        await foreach (var row in WholeAnswer.ReadAsync(dataverse, query, ct).ConfigureAwait(false))
        {
            rows.Add(row);
        }

        return rows;
    }

    private static bool IsBypass(string name) => name.Contains("bypass", StringComparison.OrdinalIgnoreCase);

    private static Guid RootOf(Entity role) => role.GetAttributeValue<EntityReference>(RootRole)?.Id ?? role.Id;

    private static string RouteOf(bool isDirect) => isDirect ? "direct" : "default team";

    private static string Deepest(IEnumerable<HeldPrivilege> lines) =>
        lines.OrderByDescending(line => line.Depth).Select(line => line.IsFiltered ? "filtered" : line.Depth.ToString()).FirstOrDefault() ?? "none";

    /// <summary>The job's own user and its business unit.</summary>
    private sealed record Identity(Guid User, Guid Unit);

    /// <summary>The privileges of the plan's tables as far as they were read, and those read by name, or null when they were not.</summary>
    private sealed record KnownPrivileges(IReadOnlyDictionary<string, IReadOnlyList<TablePrivilege>> Tables, IReadOnlyDictionary<Guid, string>? ByName)
    {
        public bool IsWhole(MigrationRolePlan plan) => ByName is not null && Tables.Count == plan.Rights.Count;
    }
}
