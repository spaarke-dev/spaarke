// -----------------------------------------------------------------------------
// ExternalCollaboratorsSetup.cs
//
// H7b S30 (owner decision 2026-12-08: on EVERY stamp) — the External Collaborators business unit, its default team and the
// "Spaarke External Collaborator" role, ported from scripts/Set-ExternalCollaboratorRole.ps1 (unified-access-control-r2
// task 191d). The role's privileges come only from the embedded config/external-collaborator-role.json
// (ExternalCollaboratorRoleDefinition).
//
// WHAT IT CREATES, AND ONLY WHEN MISSING. The unit, a direct child of the root (its default team comes with it; any role the
// platform puts on that new team is taken off at once, as S8 does for the Secure Record unit); the role IN the unit with
// isinherited 1; the role's declared privileges, each at its declared depth; then it takes off everything else the platform
// injected (setup guide 5.4). Nothing else: never a user, a share, a team member or a field-security profile.
//
// WRONG SHAPES REFUSE (QuarantineRequired, a manual gate), NEVER REPAIRED. The checks are the script's -Verify gaps:
//   ROLE PLACE         a role of the name outside the unit that is not a copy of the unit's role, or two created in it
//   DEFAULT TEAM ROLE  the unit's default team holds any role (it holds none: every member would get its privileges)
//   ROLE INHERITANCE   isinherited is not 1
//   ROLE HOLDER        a team holds the role, or a user homed outside the unit does
//   NEVER-TABLE PRIVILEGE / WRITE USER   a privilege on a never table, or prvWriteUser
//   PRIVILEGE MISSING / DEPTH / OUTSIDE THE FILE   a role H7b did not create in this run differs from the file
// RESUME AFTER A PARTIAL WRITE. The ids of the unit and the role H7b CREATED in this run are recorded
// (ExternalCollaboratorsRunRecord, kept in InterStepState across resumes). On a resume, the role whose id is the recorded
// one is FINISHED (missing declared privileges added, wrong depths re-set, everything outside the file taken off) instead
// of refused, and the default team of the recorded unit has its roles taken off. A unit or role this run did not create
// keeps the refusal. Every other check (place, inheritance, holders) applies to H7b's own objects too.
// The unit's parent, its being the customer's unit, two units of the name and the default team's field-security profiles
// are SecureRecordSetupProcedure's S24 checks, which run first.
// Not ported (no unit/role shape): BU OWNS ROWS and BU CONTAINER (the script's -Verify still names them).
// -----------------------------------------------------------------------------

namespace Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;

/// <summary>A privilege the External Collaborator role must hold, resolved from metadata.</summary>
internal sealed record ExternalCollaboratorWantedPrivilege(Guid Id, string Name, string Depth, string Source);

/// <summary>What the role must hold, and what it must never hold, resolved against the environment's metadata.</summary>
internal sealed record ExternalCollaboratorWanted(
    IReadOnlyList<ExternalCollaboratorWantedPrivilege> Privileges,
    IReadOnlyDictionary<Guid, string> NeverPrivileges,
    Guid? WriteUserPrivilegeId,
    IReadOnlyList<string> Notes);

/// <summary>Why an External Collaborators step refuses.</summary>
internal sealed record ExternalCollaboratorsRefusal(FailureClass Class, string Code, string Diagnostic);

/// <summary>One wrong shape. <paramref name="MissingOnly"/>: only declared privileges are absent (a write not yet visible after the writes).</summary>
internal sealed record ExternalCollaboratorsFinding(string Code, string Text, bool MissingOnly = false);

/// <summary>The role found in the unit (null = none), what it holds, and every wrong shape.</summary>
internal sealed record ExternalCollaboratorsShape(
    SecureSetupRole? Role, IReadOnlyList<SecureSetupHeldPrivilege> Held, IReadOnlyList<ExternalCollaboratorsFinding> Findings);

/// <summary>The unit, its default team and the role after the write step (null on a dry run when they do not exist yet).</summary>
internal sealed record ExternalCollaboratorsWritten(Guid? UnitId, Guid? DefaultTeamId, Guid? RoleId, ExternalCollaboratorsRefusal? Refusal);

/// <summary>
/// The External Collaborators unit and role H7b CREATED in this run (S30), recorded the moment each create returns and kept
/// across resumes (InterStepState.ExternalCollaboratorsCreatedUnitId / RoleId), so a resume after a partial write finishes
/// its own objects instead of refusing them. Null = this run created none.
/// </summary>
public sealed class ExternalCollaboratorsRunRecord
{
    /// <summary>The unit H7b created in this run.</summary>
    public Guid? CreatedUnitId { get; set; }

    /// <summary>The role H7b created in this run.</summary>
    public Guid? CreatedRoleId { get; set; }
}

/// <summary>H7b S30: reads, refuses and creates the External Collaborators unit, team and role.</summary>
internal static class ExternalCollaboratorsSetup
{
    /// <summary>The role's description, as the script writes it.</summary>
    internal const string RoleDescription =
        "Flagged-external collaborators (sprk_isexternal = true) only, assigned from the External Collaborators unit. Basic " +
        "depth; no Share, Assign or Delete; no privilege on the never tables. Source: config/external-collaborator-role.json " +
        "(uac-r2 191d). Do not edit by hand.";

    /// <summary>The remedy every wrong shape names.</summary>
    internal const string Remedy =
        "Nothing is repaired here (owner decision 2026-12-08: a wrong shape stops at a manual gate). Resolve it by hand (an " +
        "operator step, owner OK): scripts/Set-ExternalCollaboratorRole.ps1 -EnvironmentUrl <url> -Verify names each gap, and " +
        "its -Apply (owner go) re-sets the role's privileges and isinherited; roles on the default team, other holders and " +
        "misplaced roles are removed by hand. Then resume.";

    private const string WriteUserPrivilegeName = "prvWriteUser";

    /// <summary>
    /// Resolves every declared privilege from metadata, as the script does: each lineage privilege must exist once and be
    /// grantable at Basic, each catalog table must be organization-owned, each platform privilege must be declared at the
    /// lowest depth it supports, and no declared privilege may be on a never table. Reads only.
    /// </summary>
    internal static async Task<(ExternalCollaboratorWanted? Wanted, ExternalCollaboratorsRefusal? Refusal)> ResolveWantedAsync(
        ISecureRecordSetupDataverse dv, SecureRecordSetupTarget t, ExternalCollaboratorRoleDefinition definition, CancellationToken ct)
    {
        static (ExternalCollaboratorWanted?, ExternalCollaboratorsRefusal?) Mismatch(string text) =>
            (null, new ExternalCollaboratorsRefusal(FailureClass.Resumable, SecureRecordSetupRejectionCodes.ExternalCollaboratorRoleMetadataMismatch,
                text + " config/external-collaborator-role.json and this environment's metadata disagree: import the package that " +
                "carries the table (H6) or correct the file, then resume."));

        var wanted = new List<ExternalCollaboratorWantedPrivilege>();
        foreach (var (grants, depth, kind) in new[]
                 {
                     (definition.Lineage, ExternalCollaboratorRoleDefinition.LineageDepth, "lineage"),
                     (definition.Catalogs, ExternalCollaboratorRoleDefinition.CatalogDepth, "catalog"),
                 })
        {
            foreach (var grant in grants)
            {
                var metadata = await dv.GetTableMetadataAsync(t, grant.LogicalName, ct).ConfigureAwait(false);
                if (metadata is null)
                {
                    return Mismatch($"The {kind} table '{grant.LogicalName}' is not in this environment's metadata.");
                }
                if (kind == "catalog" && !string.Equals(metadata.OwnershipType, "OrganizationOwned", StringComparison.Ordinal))
                {
                    return Mismatch($"The catalog table '{grant.LogicalName}' is '{metadata.OwnershipType}', not OrganizationOwned. A " +
                                    "user-owned table never takes Global (owner decision).");
                }
                foreach (var access in grant.Access)
                {
                    var matches = metadata.Privileges.Where(p => string.Equals(p.PrivilegeType, access, StringComparison.Ordinal)).ToArray();
                    if (matches.Length != 1)
                    {
                        return Mismatch($"Table '{grant.LogicalName}': expected one {access} privilege in metadata, found {matches.Length}.");
                    }
                    if (kind == "lineage" && !matches[0].CanBeBasic)
                    {
                        return Mismatch($"Table '{grant.LogicalName}': {matches[0].Name} cannot be granted at Basic (design 3.2: Basic only " +
                                        "on lineage tables).");
                    }
                    wanted.Add(new ExternalCollaboratorWantedPrivilege(matches[0].Id, matches[0].Name, depth, $"{kind} {grant.LogicalName}"));
                }
            }
        }

        var names = definition.Platform.Select(p => p.PrivilegeName).Append(WriteUserPrivilegeName).ToArray();
        var found = await dv.FindPrivilegesByNameAsync(t, names, ct).ConfigureAwait(false);
        foreach (var grant in definition.Platform)
        {
            var matches = found.Where(p => string.Equals(p.Name, grant.PrivilegeName, StringComparison.Ordinal)).ToArray();
            if (matches.Length != 1)
            {
                return Mismatch($"Platform privilege '{grant.PrivilegeName}': expected one in this environment, found {matches.Length}.");
            }
            var lowest = LowestDepth(matches[0]);
            if (!string.Equals(lowest, grant.Depth, StringComparison.Ordinal))
            {
                return Mismatch($"Platform privilege '{grant.PrivilegeName}' is declared at {grant.Depth}; the lowest depth it supports is " +
                                $"{lowest ?? "(none)"}. Every platform privilege is at its lowest depth.");
            }
            wanted.Add(new ExternalCollaboratorWantedPrivilege(matches[0].Id, matches[0].Name, grant.Depth, "platform"));
        }
        var writeUser = found.Where(p => string.Equals(p.Name, WriteUserPrivilegeName, StringComparison.Ordinal)).ToArray();
        Guid? writeUserId = writeUser.Length == 1 ? writeUser[0].Id : null;

        // Every privilege of every never table (a never table absent from the environment has none to hold).
        var never = new Dictionary<Guid, string>();
        var notes = new List<string>();
        foreach (var table in definition.Never)
        {
            var metadata = await dv.GetTableMetadataAsync(t, table, ct).ConfigureAwait(false);
            if (metadata is null)
            {
                notes.Add($"never table '{table}' is not in this environment (no privilege to hold)");
                continue;
            }
            foreach (var privilege in metadata.Privileges)
            {
                never[privilege.Id] = $"{privilege.Name} ({table})";
            }
        }

        var forbidden = wanted.Where(w => never.ContainsKey(w.Id) || w.Id == writeUserId).ToArray();
        if (forbidden.Length > 0)
        {
            return (null, new ExternalCollaboratorsRefusal(FailureClass.QuarantineRequired,
                SecureRecordSetupRejectionCodes.ExternalCollaboratorRoleForbiddenPrivilege,
                $"config/external-collaborator-role.json would grant [{string.Join(", ", forbidden.Select(f => f.Name))}], a privilege on " +
                "a never table or prvWriteUser (this environment's metadata). Nothing is granted; correct the file."));
        }

        return (new ExternalCollaboratorWanted(wanted, never, writeUserId, notes), null);
    }

    /// <summary>
    /// Reads the role of the name (in the unit, and anywhere else), the unit's default team's roles, the role's isinherited,
    /// holders and privileges, and lists every wrong shape. <paramref name="unit"/> null = the unit does not exist (every role
    /// of the name is then misplaced). Reads only. <paramref name="created"/> (the read before the writes, on a resume): the
    /// default team of the unit this run created, and the privileges of the role this run created, are left to
    /// <see cref="WriteAsync"/> to finish — never reported as a wrong shape. The check after the writes passes null.
    /// </summary>
    internal static async Task<ExternalCollaboratorsShape> ReadShapeAsync(
        ISecureRecordSetupDataverse dv, SecureRecordSetupTarget t, ExternalCollaboratorRoleDefinition definition,
        ExternalCollaboratorWanted wanted, SecureSetupBusinessUnit? unit, SecureSetupTeam? defaultTeam, CancellationToken ct,
        ExternalCollaboratorsRunRecord? created = null)
    {
        var findings = new List<ExternalCollaboratorsFinding>();
        var roles = await dv.FindRoleCopiesAsync(t, definition.RoleName, ct).ConfigureAwait(false);

        SecureSetupRole? role = null;
        var copies = Array.Empty<SecureSetupRole>();
        if (unit is not null)
        {
            var inUnit = roles.Where(r => r.BusinessUnitId == unit.Id && (r.ParentRootRoleId is null || r.ParentRootRoleId == r.Id)).ToArray();
            if (inUnit.Length > 1)
            {
                findings.Add(new(SecureRecordSetupRejectionCodes.ExternalCollaboratorRoleMisplaced,
                    $"ROLE PLACE: {inUnit.Length} roles named '{definition.RoleName}' were created in '{unit.Name}' ({Ids(inUnit.Select(r => r.Id))})"));
            }
            else if (inUnit.Length == 1)
            {
                role = inUnit[0];
                copies = roles.Where(r => r.ParentRootRoleId == role.Id && r.Id != role.Id).ToArray();
            }
        }
        var mine = new HashSet<Guid>(copies.Select(c => c.Id));
        if (role is not null)
        {
            mine.Add(role.Id);
        }
        var placedInUnit = unit is null ? [] : roles.Where(r => r.BusinessUnitId == unit.Id && (r.ParentRootRoleId is null || r.ParentRootRoleId == r.Id))
            .Select(r => r.Id).ToHashSet();
        var others = roles.Where(r => !mine.Contains(r.Id) && !placedInUnit.Contains(r.Id)).ToArray();
        if (others.Length > 0)
        {
            findings.Add(new(SecureRecordSetupRejectionCodes.ExternalCollaboratorRoleMisplaced,
                $"ROLE PLACE: roles named '{definition.RoleName}' exist outside '{definition.BusinessUnitName}' and are not copies of its " +
                $"role: [{string.Join(", ", others.Take(SecureRecordSetupProcedure.NamedPrincipalLimit).Select(r => $"{r.Id} in unit {r.BusinessUnitId}"))}]"));
        }

        var ownUnit = unit is not null && created?.CreatedUnitId == unit.Id;
        if (defaultTeam is not null && !ownUnit)
        {
            var teamRoles = await dv.ListTeamRolesAsync(t, defaultTeam.Id, ct).ConfigureAwait(false);
            if (teamRoles.Count > 0)
            {
                findings.Add(new(SecureRecordSetupRejectionCodes.ExternalCollaboratorsTeamHoldsRole,
                    $"DEFAULT TEAM ROLE: the unit's default team '{defaultTeam.Name}' ({defaultTeam.Id}) holds roles " +
                    $"[{string.Join(", ", teamRoles.Take(SecureRecordSetupProcedure.NamedPrincipalLimit).Select(r => $"'{r.Name}' {r.Id}"))}]; " +
                    "every flagged user in the unit would get their privileges. The team holds no role"));
            }
        }

        IReadOnlyList<SecureSetupHeldPrivilege> held = [];
        if (role is not null && unit is not null)
        {
            var inheritance = (await dv.ListRoleInheritanceAsync(t, role.Id, ct).ConfigureAwait(false)).FirstOrDefault(r => r.RoleId == role.Id);
            if (inheritance?.IsInherited != ExternalCollaboratorRoleDefinition.RequiredIsInherited)
            {
                findings.Add(new(SecureRecordSetupRejectionCodes.ExternalCollaboratorRoleWrongInheritance,
                    $"ROLE INHERITANCE: '{definition.RoleName}' ({role.Id}) isinherited is " +
                    $"{inheritance?.IsInherited?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "(none)"}, expected 1 (direct user access)"));
            }

            foreach (var holderRole in copies.Prepend(role))
            {
                var teams = await dv.ListRoleTeamsAsync(t, holderRole.Id, ct).ConfigureAwait(false);
                if (teams.Count > 0)
                {
                    findings.Add(new(SecureRecordSetupRejectionCodes.ExternalCollaboratorRoleWrongHolder,
                        $"ROLE HOLDER: teams [{Ids(teams.Select(x => x.Id))}] hold '{definition.RoleName}' ({holderRole.Id}); only users homed " +
                        $"in '{definition.BusinessUnitName}' hold it"));
                }
                var outside = (await dv.ListRoleUserHomesAsync(t, holderRole.Id, ct).ConfigureAwait(false))
                    .Where(u => u.HomeBusinessUnitId != unit.Id).ToArray();
                if (outside.Length > 0)
                {
                    findings.Add(new(SecureRecordSetupRejectionCodes.ExternalCollaboratorRoleWrongHolder,
                        $"ROLE HOLDER: users [{Ids(outside.Select(u => u.UserId))}] hold '{definition.RoleName}' ({holderRole.Id}) but are " +
                        $"not homed in '{definition.BusinessUnitName}'"));
                }
            }

            held = await dv.GetRolePrivilegesAsync(t, role.Id, ct).ConfigureAwait(false);
            if (created?.CreatedRoleId != role.Id)
            {
                findings.AddRange(PrivilegeFindings(definition, wanted, held));
            }
        }

        return new ExternalCollaboratorsShape(role, held, findings);
    }

    /// <summary>The script's PRIVILEGE MISSING / DEPTH / OUTSIDE THE FILE, NEVER-TABLE PRIVILEGE and WRITE USER gaps.</summary>
    internal static IEnumerable<ExternalCollaboratorsFinding> PrivilegeFindings(
        ExternalCollaboratorRoleDefinition definition, ExternalCollaboratorWanted wanted, IReadOnlyList<SecureSetupHeldPrivilege> held)
    {
        var heldById = held.GroupBy(h => h.PrivilegeId).ToDictionary(g => g.Key, g => g.First());
        var wantedIds = wanted.Privileges.Select(w => w.Id).ToHashSet();
        var missing = wanted.Privileges.Where(w => !heldById.ContainsKey(w.Id)).ToArray();
        var wrongDepth = wanted.Privileges
            .Where(w => heldById.TryGetValue(w.Id, out var h) && !string.Equals(h.Depth, w.Depth, StringComparison.OrdinalIgnoreCase))
            .Select(w => $"{w.Name} at {heldById[w.Id].Depth}, expected {w.Depth}").ToArray();
        var extra = held.Where(h => !wantedIds.Contains(h.PrivilegeId)).ToArray();
        var forbidden = extra.Where(h => wanted.NeverPrivileges.ContainsKey(h.PrivilegeId) || h.PrivilegeId == wanted.WriteUserPrivilegeId)
            .Select(h => wanted.NeverPrivileges.TryGetValue(h.PrivilegeId, out var never)
                ? $"NEVER-TABLE PRIVILEGE {never} at {h.Depth}"
                : $"WRITE USER prvWriteUser at {h.Depth} (a flagged user could clear its own sprk_isexternal)")
            .ToArray();
        var outside = extra.Where(h => !wanted.NeverPrivileges.ContainsKey(h.PrivilegeId) && h.PrivilegeId != wanted.WriteUserPrivilegeId).ToArray();

        if (forbidden.Length > 0)
        {
            yield return new(SecureRecordSetupRejectionCodes.ExternalCollaboratorRoleForbiddenPrivilege,
                $"'{definition.RoleName}' holds [{string.Join("; ", forbidden.Take(SecureRecordSetupProcedure.NamedPrincipalLimit))}]; a never " +
                "table gets no privilege");
        }
        if (missing.Length > 0 || wrongDepth.Length > 0 || outside.Length > 0)
        {
            yield return new(SecureRecordSetupRejectionCodes.ExternalCollaboratorRolePrivilegesDiffer,
                $"'{definition.RoleName}' differs from the file: PRIVILEGE MISSING [{Names(missing.Select(m => $"{m.Name} at {m.Depth}"), missing.Length)}], " +
                $"PRIVILEGE DEPTH [{Names(wrongDepth, wrongDepth.Length)}], PRIVILEGE OUTSIDE THE FILE " +
                $"[{Names(outside.Select(o => $"{o.Name ?? o.PrivilegeId.ToString()} at {o.Depth}"), outside.Length)}]",
                MissingOnly: wrongDepth.Length == 0 && outside.Length == 0);
        }
    }

    /// <summary>
    /// Writes what is missing: the unit (then takes off any role its new default team arrived holding), the role in the unit
    /// with isinherited 1, its declared privileges by depth, then everything else the platform injected. Only a role created
    /// in this run gets privileges here — now, or on a resume after a partial write (<paramref name="created"/>, where each
    /// create is recorded the moment it returns): an existing role this run did not create was checked whole at the read.
    /// </summary>
    internal static async Task<ExternalCollaboratorsWritten> WriteAsync(
        ISecureRecordSetupDataverse dv, SecureRecordSetupTarget t, ExternalCollaboratorRoleDefinition definition,
        ExternalCollaboratorWanted wanted, SecureSetupBusinessUnit root, SecureSetupBusinessUnit? unit, SecureSetupTeam? defaultTeam,
        SecureSetupRole? role, Func<string, Func<Task>, Task> write, bool dryRun, List<string> actions, CancellationToken ct,
        ExternalCollaboratorsRunRecord? created = null)
    {
        created ??= new ExternalCollaboratorsRunRecord();
        var unitId = unit?.Id;
        var teamId = defaultTeam?.Id;
        if (unitId is not null && defaultTeam is not null && created.CreatedUnitId == unitId)
        {
            // A resume: this run created the unit, and may have stopped before taking the new team's roles off.
            foreach (var teamRole in await dv.ListTeamRolesAsync(t, defaultTeam.Id, ct).ConfigureAwait(false))
            {
                await write($"remove '{teamRole.Name}' from the '{definition.BusinessUnitName}' unit's default team (this run created " +
                            "the unit; the team holds no role)",
                    () => dv.DisassociateTeamRoleAsync(t, defaultTeam.Id, teamRole.Id, ct)).ConfigureAwait(false);
            }
        }
        if (unitId is null)
        {
            await write($"create business unit '{definition.BusinessUnitName}' under the root unit {root.Id} (S30)", async () =>
            {
                unitId = await dv.CreateBusinessUnitAsync(t, definition.BusinessUnitName, root.Id, ct).ConfigureAwait(false);
                created.CreatedUnitId = unitId;
            }).ConfigureAwait(false);
            if (dryRun)
            {
                actions.Add($"remove any role the new '{definition.BusinessUnitName}' default team arrives holding (it holds none)");
            }
            else
            {
                var teams = await dv.FindDefaultTeamsAsync(t, unitId, ct).ConfigureAwait(false);
                if (teams.Count != 1)
                {
                    return new(unitId, null, null, new ExternalCollaboratorsRefusal(FailureClass.Resumable,
                        SecureRecordSetupRejectionCodes.ExternalCollaboratorsBusinessUnitUnresolved,
                        $"The External Collaborators business unit {unitId} created here reports {teams.Count} default teams (expected one)."));
                }
                var newTeam = teams[0].Id;
                teamId = newTeam;
                foreach (var teamRole in await dv.ListTeamRolesAsync(t, newTeam, ct).ConfigureAwait(false))
                {
                    await write($"remove '{teamRole.Name}' from the new '{definition.BusinessUnitName}' unit's default team (it arrived " +
                                "holding it; the team holds no role)",
                        () => dv.DisassociateTeamRoleAsync(t, newTeam, teamRole.Id, ct)).ConfigureAwait(false);
                }
            }
        }

        var roleId = role?.Id;
        if (roleId is not null && created.CreatedRoleId != roleId)
        {
            return new(unitId, teamId, roleId, null);
        }

        if (roleId is null)
        {
            await write($"create the role '{definition.RoleName}' in '{definition.BusinessUnitName}' (isinherited 1)", async () =>
            {
                roleId = await dv.CreateRoleWithIsInheritedAsync(t, unitId!.Value, definition.RoleName, RoleDescription,
                    ExternalCollaboratorRoleDefinition.RequiredIsInherited, ct).ConfigureAwait(false);
                created.CreatedRoleId = roleId;
            }).ConfigureAwait(false);
        }
        else
        {
            actions.Add($"finish '{definition.RoleName}' ({roleId}), created by this run before it stopped: its privileges are set to the file");
        }
        // What the role holds now: what the create injected, or (a resume) what an interrupted earlier attempt left.
        IReadOnlyList<SecureSetupHeldPrivilege> injected = dryRun ? [] : await dv.GetRolePrivilegesAsync(t, roleId!.Value, ct).ConfigureAwait(false);

        // A declared privilege the create injected at another depth comes off first, then everything is added at its depth.
        foreach (var w in wanted.Privileges.Where(w => injected.Any(h => h.PrivilegeId == w.Id && !string.Equals(h.Depth, w.Depth, StringComparison.OrdinalIgnoreCase))))
        {
            await write($"remove {w.Name} from '{definition.RoleName}' to re-add it at {w.Depth}",
                () => dv.RemovePrivilegeAsync(t, roleId!.Value, w.Id, ct)).ConfigureAwait(false);
        }
        var toAdd = wanted.Privileges
            .Where(w => !injected.Any(h => h.PrivilegeId == w.Id && string.Equals(h.Depth, w.Depth, StringComparison.OrdinalIgnoreCase)))
            .GroupBy(w => w.Depth, StringComparer.Ordinal);
        foreach (var group in toAdd)
        {
            var privileges = group.Select(w => new SecureSetupPrivilege(w.Id, w.Name)).ToArray();
            await write($"add {privileges.Length} privileges at {group.Key} to '{definition.RoleName}': " +
                        string.Join(", ", privileges.Select(p => p.Name)),
                () => dv.AddPrivilegesAsync(t, roleId!.Value, unitId!.Value, privileges, group.Key, ct)).ConfigureAwait(false);
        }

        // After the last AddPrivilegesRole (which re-injects platform privileges): everything outside the file comes off.
        if (dryRun)
        {
            actions.Add($"then remove what Dataverse injects into '{definition.RoleName}' on create and on AddPrivilegesRole that is " +
                        "outside the file (setup guide 5.4)");
        }
        else
        {
            var wantedIds = wanted.Privileges.Select(w => w.Id).ToHashSet();
            foreach (var outside in (await dv.GetRolePrivilegesAsync(t, roleId!.Value, ct).ConfigureAwait(false)).Where(h => !wantedIds.Contains(h.PrivilegeId)).ToArray())
            {
                await write($"remove {outside.Name ?? outside.PrivilegeId.ToString()} ({outside.Depth}) from '{definition.RoleName}' — outside the file",
                    () => dv.RemovePrivilegeAsync(t, roleId!.Value, outside.PrivilegeId, ct)).ConfigureAwait(false);
            }
        }

        return new(unitId, teamId, roleId, null);
    }

    /// <summary>The lowest depth a privilege supports (Basic, Local, Deep, Global), or null when none.</summary>
    internal static string? LowestDepth(SecureSetupPrivilegeDefinition p)
        => p.CanBeBasic ? "Basic" : p.CanBeLocal ? "Local" : p.CanBeDeep ? "Deep" : p.CanBeGlobal ? "Global" : null;

    private static string Names(IEnumerable<string> names, int count)
    {
        var shown = string.Join(", ", names.Take(SecureRecordSetupProcedure.NamedPrincipalLimit));
        return count > SecureRecordSetupProcedure.NamedPrincipalLimit ? $"{shown}, +{count - SecureRecordSetupProcedure.NamedPrincipalLimit} more" : shown;
    }

    private static string Ids(IEnumerable<Guid> ids)
    {
        var list = ids.ToArray();
        var shown = string.Join(", ", list.Take(SecureRecordSetupProcedure.NamedPrincipalLimit));
        return list.Length > SecureRecordSetupProcedure.NamedPrincipalLimit ? $"{shown}, +{list.Length - SecureRecordSetupProcedure.NamedPrincipalLimit} more" : shown;
    }
}
