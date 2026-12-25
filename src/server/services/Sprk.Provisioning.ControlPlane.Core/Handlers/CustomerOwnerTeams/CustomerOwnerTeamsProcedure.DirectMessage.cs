// -----------------------------------------------------------------------------
// CustomerOwnerTeamsProcedure.DirectMessage.cs
//
// The Direct message setup is a required part of every environment. ONE per environment, not per customer: the business unit
// "Spaarke Direct Messages" (a direct child of the root), in it the memberless Owner team of the embedded
// config/direct-message-owner-role.json, and its role (Read at Basic on exactly the file's tables, created in the root unit;
// the team holds the Direct unit's copy). Names are matched by Dataverse's own `name eq`; ids are compared, never names.
//
// CREATED ONLY WHEN MISSING; NEVER REPAIRED. What is already there is used only if every check passes; otherwise H7c refuses
// in phase 1, before any write. A rerun, or a second customer on the environment, finds everything and writes nothing.
//   unit: exactly one of the name; not the root, Secure Record, ontology writer or External Collaborators unit; a direct
//         child of the root; enabled; no user homed in it; its default team holds no role;
//   team: exactly one of the name in the environment, in the unit; an Owner team, not a default team; no member; no role but
//         the unit's copy of the declared role;
//   role: at most one of the name in the root unit; exactly the file's privileges at Basic; no copy of it held by a user or
//         another team;
//   Secure Record owner team: exactly one in the Secure Record unit (H7b).
// These include every check of the BFF's own lookup (src/server/api/Sprk.Bff.Api/Infrastructure/Dataverse; pinned by
// H7cDirectMessageSetupTests).
//
// ORDER OF THE WRITES: the unit, then a read-back that counts the name again (two runs at once: both refuse), then any role its
// new default team arrived with comes off; the team, whose creator is taken off at once; the role and its privileges; a read
// of everything; and LAST the role on the team. Everything is read again at the start and before each create, so a setup
// another run finished meanwhile is found and nothing is written.
//
// RESUME AFTER A PARTIAL WRITE (as H7b S30). The id of each part H7c creates is saved on the run the moment the create returns
// (DirectMessageRunRecord), so a resume, also after a lost Worker, finishes that part and no other: the unit's default team
// loses its roles, the team its creator, the role gets exactly the file's privileges. Any other part keeps the refusal.
// -----------------------------------------------------------------------------

using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;

namespace Sprk.Provisioning.ControlPlane.Handlers.CustomerOwnerTeams;

/// <summary>The Direct message setup as verified: the unit, its team, the root role, the unit's copy, and the privilege count.</summary>
public sealed record DirectMessageSetupState(
    Guid BusinessUnitId, string TeamName, Guid TeamId, string RoleName, Guid RoleId, Guid RoleCopyId, int PrivilegeCount);

/// <summary>
/// The parts of the Direct message setup H7c CREATED in this run and has not yet verified, saved on the run
/// (InterStepState.DirectMessageCreated*) the moment each create returns, so a resume finishes them instead of refusing them.
/// Null = this run created none.
/// </summary>
public sealed class DirectMessageRunRecord
{
    /// <summary>The unit H7c created in this run.</summary>
    public Guid? CreatedUnitId { get; set; }

    /// <summary>The team H7c created in this run.</summary>
    public Guid? CreatedTeamId { get; set; }

    /// <summary>The root role H7c created in this run.</summary>
    public Guid? CreatedRoleId { get; set; }

    /// <summary>Saves this record on the run. Null when saved; else why H7c must stop here.</summary>
    public Func<DirectMessageRunRecord, Task<string?>> SaveAsync { get; init; } = _ => Task.FromResult<string?>(null);

    internal bool Any => CreatedUnitId is not null || CreatedTeamId is not null || CreatedRoleId is not null;
}

public sealed partial class CustomerOwnerTeamsProcedure
{
    private const string DirectScript = "scripts/Set-CustomerOwnerTeams.ps1 -DirectMessageBusinessUnitName";

    private const string DirectRemedy =
        " H7c never changes a part of the Direct message setup this run did not create. An administrator settles it by hand (an " +
        "owner decision; the declared state is config/direct-message-owner-role.json, and " + DirectScript + " <name> checks the " +
        "team and the role), then resume the run.";

    /// <summary>
    /// What of the Direct message setup exists. Everything named here has passed every check, except what this run created and
    /// still has to finish: <paramref name="DefaultTeamRoles"/> and <paramref name="Members"/> to take off, and
    /// <paramref name="UnfinishedRole"/> (what the role holds now, null when it holds exactly the file's privileges).
    /// </summary>
    private sealed record DirectState(
        SecureSetupBusinessUnit? Unit,
        SecureSetupTypedTeam? Team,
        SecureSetupRole? Role,
        SecureSetupRole? Copy,
        bool TeamHoldsCopy,
        int PrivilegeCount,
        IReadOnlyList<(SecureSetupTeam Team, SecureSetupRole Role)> DefaultTeamRoles,
        IReadOnlyList<Guid> Members,
        IReadOnlyList<SecureSetupHeldPrivilege>? UnfinishedRole)
    {
        /// <summary>Whether a part this run created is not in the declared state yet.</summary>
        public bool Unfinished => DefaultTeamRoles.Count > 0 || Members.Count > 0 || UnfinishedRole is not null;

        /// <summary>What H7c creates or finishes (empty: the setup is complete).</summary>
        public IReadOnlyList<string> Missing(CustomerOwnerRoleDefinition def, string unitName)
        {
            var missing = new List<string>();
            if (Unit is null)
            {
                missing.Add($"DIRECT UNIT MISSING: no business unit is named '{unitName}'.");
            }
            if (Team is null)
            {
                missing.Add($"DIRECT TEAM MISSING: no team named '{def.TeamName}' in '{unitName}'.");
            }
            if (Role is null)
            {
                missing.Add($"DIRECT ROLE MISSING: no role named '{def.RoleName}' in the root business unit.");
            }
            else if (Unit is not null && Copy is null)
            {
                missing.Add($"DIRECT ROLE COPY MISSING: '{def.RoleName}' has no copy in '{unitName}'.");
            }
            else if (Team is not null && !TeamHoldsCopy)
            {
                missing.Add($"DIRECT ROLE NOT ASSIGNED: the '{unitName}' copy of '{def.RoleName}' is not assigned to '{def.TeamName}'.");
            }
            if (DefaultTeamRoles.Count > 0)
            {
                missing.Add($"DIRECT UNIT UNFINISHED: the default team of '{unitName}' still holds {DefaultTeamRoles.Count} role(s).");
            }
            if (Members.Count > 0)
            {
                missing.Add($"DIRECT TEAM UNFINISHED: '{def.TeamName}' still has {Shown(Members.Count)} member(s).");
            }
            if (UnfinishedRole is not null)
            {
                missing.Add($"DIRECT ROLE UNFINISHED: '{def.RoleName}' does not hold exactly what config/{def.File} declares yet.");
            }
            return missing;
        }
    }

    /// <summary>
    /// Reads the Direct message setup and refuses anything found that is not in the declared state (throws
    /// <see cref="RefusalException"/>). What is absent is null in the result, never a refusal. Reads only. A part this run
    /// created (<see cref="CustomerOwnerTeamsRequest.DirectMessageCreated"/>, compared by id) that is not finished is returned
    /// as such; the place, number, users and holder checks apply to it too.
    /// </summary>
    private async Task<DirectState> ReadDirectAsync(CustomerOwnerTeamsRequest request, Topology topology, Declared declared, CancellationToken ct)
    {
        var t = request.Target;
        var dv = _dataverse;
        var def = declared.Definition;
        var unitName = request.DirectMessageBusinessUnitName;
        var created = request.DirectMessageCreated;

        var secureTeams = await dv.FindNamedOwnerTeamsAsync(t, topology.SecureId, SecureRecordSetupProcedure.OwnerTeamName, ct).ConfigureAwait(false);
        if (secureTeams.Count != 1)
        {
            throw new RefusalException(FailureClass.Resumable, CustomerOwnerTeamsRejectionCodes.SecureOwnerTeamUnresolved,
                $"Expected exactly one owner team '{SecureRecordSetupProcedure.OwnerTeamName}' in the Secure Record unit {topology.SecureId}; " +
                $"found {secureTeams.Count}. H7b creates that team: check H7b, then resume.");
        }

        // The unit: Dataverse's own `name eq` decides how many there are.
        var units = await dv.FindAllBusinessUnitsByNameAsync(t, unitName, ct).ConfigureAwait(false);
        if (units.Count > 1)
        {
            throw new RefusalException(FailureClass.Resumable, CustomerOwnerTeamsRejectionCodes.DirectBusinessUnitAmbiguous,
                $"Found {units.Count} business units named '{unitName}' ({Ids(units.Select(u => u.Id))}); exactly one may exist per " +
                $"environment.{DirectRemedy}");
        }
        var unit = units.SingleOrDefault();
        if (unit is not null)
        {
            await RequireUsableDirectUnitAsync(t, unit, unitName, topology, ct).ConfigureAwait(false);
        }

        // The team: every team of the name, wherever it is and whatever its type.
        var teams = await dv.FindTeamsByNameAsync(t, def.TeamName!, ct).ConfigureAwait(false);
        var elsewhere = teams.Where(x => x.BusinessUnitId != unit?.Id).ToArray();
        if (elsewhere.Length > 0)
        {
            throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.TeamMisplaced,
                $"A team named '{def.TeamName}' sits outside the '{unitName}' business unit ({Ids(elsewhere.Select(x => x.Id))}).{DirectRemedy}");
        }
        if (teams.Count > 1)
        {
            throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.TeamAmbiguous,
                $"Expected at most one team named '{def.TeamName}' in '{unitName}'; found {teams.Count} ({Ids(teams.Select(x => x.Id))}).{DirectRemedy}");
        }
        var team = teams.SingleOrDefault();
        IReadOnlyList<SecureSetupRole> teamRoles = [];
        IReadOnlyList<Guid> unfinishedMembers = [];
        if (team is not null)
        {
            if (team.TeamType != OwnerTeamType || team.IsDefault)
            {
                throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.TeamNotOwnerTeam,
                    $"'{def.TeamName}' ({team.Id}) must be an Owner team that is not a business unit's default team (teamtype " +
                    $"{team.TeamType}, isdefault {team.IsDefault}).{DirectRemedy}");
            }
            var members = await dv.ListTeamMembersAsync(t, team.Id, NamedPrincipalLimit, ct).ConfigureAwait(false);
            if (members.Count > 0 && team.Id == created.CreatedTeamId)
            {
                unfinishedMembers = members;
            }
            else if (members.Count > 0)
            {
                // Counted, never listed: a member is a user.
                throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.TeamHasMembers,
                    $"'{def.TeamName}' ({team.Id}) has {Shown(members.Count)} member(s); it must have none.{DirectRemedy}");
            }
            teamRoles = await dv.ListTeamRolesAsync(t, team.Id, ct).ConfigureAwait(false);
        }

        // The unit's own default team holds no role.
        var defaultTeamRoles = unit is null ? [] : await ReadDirectDefaultTeamRolesAsync(t, unit, unitName, created, ct).ConfigureAwait(false);

        // The role, its copies, and who holds any of them.
        var role = await ReadRootRoleAsync(t, def, topology, ct).ConfigureAwait(false);
        SecureSetupRole? copy = null;
        var privilegeCount = 0;
        IReadOnlyList<SecureSetupHeldPrivilege>? unfinishedRole = null;
        if (role is not null)
        {
            var held = await dv.GetRolePrivilegesAsync(t, role.Id, ct).ConfigureAwait(false);
            var differences = new List<Finding>();
            PrivilegeDrift(declared, held, differences);
            if (differences.Count > 0 && role.Id == created.CreatedRoleId)
            {
                unfinishedRole = held;
            }
            else if (differences.Count > 0)
            {
                throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.DirectRolePrivilegesDiffer,
                    $"'{def.RoleName}' ({role.Id}) does not hold exactly what config/{def.File} declares: " +
                    string.Join(" | ", differences.Select(f => f.Text)) + DirectRemedy);
            }
            privilegeCount = held.Count;

            var copies = (await dv.ListRoleCopiesAsync(t, role.Id, ct).ConfigureAwait(false)).Where(c => c.Id != role.Id).ToArray();
            copy = unit is null ? null : copies.FirstOrDefault(c => c.BusinessUnitId == unit.Id);
            foreach (var id in copies.Select(c => c.Id).Prepend(role.Id))
            {
                var users = await dv.ListRoleUserHoldersAsync(t, id, ct).ConfigureAwait(false);
                var others = (await dv.ListRoleTeamsAsync(t, id, ct).ConfigureAwait(false)).Where(x => x.Id != team?.Id || id != copy?.Id).ToArray();
                if (users.Count > 0 || others.Length > 0)
                {
                    throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.RoleAssignedElsewhere,
                        $"'{def.RoleName}' ({id}) is held by {users.Count} user(s) and by team(s) [{Ids(others.Select(x => x.Id))}]; only " +
                        $"'{def.TeamName}' may hold it, and only the '{unitName}' copy.{DirectRemedy}");
                }
            }
        }
        if (teamRoles.FirstOrDefault(r => r.Id != copy?.Id) is { } other)
        {
            throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.TeamHasOtherRole,
                $"'{def.TeamName}' ({team!.Id}) holds another role '{other.Name}' ({other.Id}).{DirectRemedy}");
        }

        return new DirectState(unit, team, role, copy, copy is not null && teamRoles.Any(r => r.Id == copy.Id), privilegeCount,
            defaultTeamRoles, unfinishedMembers, unfinishedRole);
    }

    /// <summary>The roles on the unit's default team: none, or (only in a unit this run created) what is still to come off.</summary>
    private async Task<IReadOnlyList<(SecureSetupTeam Team, SecureSetupRole Role)>> ReadDirectDefaultTeamRolesAsync(
        SecureRecordSetupTarget t, SecureSetupBusinessUnit unit, string unitName, DirectMessageRunRecord created, CancellationToken ct)
    {
        var defaultTeams = await _dataverse.FindDefaultTeamsAsync(t, unit.Id, ct).ConfigureAwait(false);
        if (defaultTeams.Count != 1)
        {
            throw new RefusalException(FailureClass.Resumable, CustomerOwnerTeamsRejectionCodes.VerifyFailed,
                $"Business unit '{unitName}' ({unit.Id}) reports {defaultTeams.Count} default teams (expected one). Dataverse may still " +
                "be applying a write; resume re-runs H7c (every step reads first).");
        }
        var team = defaultTeams[0];
        var roles = await _dataverse.ListTeamRolesAsync(t, team.Id, ct).ConfigureAwait(false);
        if (roles.Count > 0 && unit.Id != created.CreatedUnitId)
        {
            throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.DirectBusinessUnitTeamHoldsRole,
                $"The default team of business unit '{unitName}' ({team.Id}) holds [{string.Join(", ", roles.Select(r => $"'{r.Name}' {r.Id}"))}]; " +
                $"it must hold no role.{DirectRemedy}");
        }
        return roles.Select(r => (team, r)).ToArray();
    }

    /// <summary>The unit's own checks. Throws <see cref="RefusalException"/>.</summary>
    private async Task RequireUsableDirectUnitAsync(
        SecureRecordSetupTarget t, SecureSetupBusinessUnit unit, string unitName, Topology topology, CancellationToken ct)
    {
        var externalName = SecureRecordSetupProcedure.ExternalCollaboratorsBusinessUnitName;
        var externalUnits = await _dataverse.FindAllBusinessUnitsByNameAsync(t, externalName, ct).ConfigureAwait(false);
        var reserved = unit.Id == topology.Root.Id ? "the ROOT business unit"
            : topology.ForbiddenUnits.TryGetValue(unit.Id, out var forbidden) ? forbidden
            : externalUnits.Any(u => u.Id == unit.Id) ? $"the '{externalName}' business unit"
            : null;
        if (reserved is not null)
        {
            throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.DirectBusinessUnitIsReserved,
                $"The business unit Dataverse finds for '{unitName}' ({unit.Id}) is {reserved}, never the Direct-message unit.{DirectRemedy}");
        }
        if (unit.ParentId != topology.Root.Id)
        {
            throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.DirectBusinessUnitWrongParent,
                $"Business unit '{unitName}' ({unit.Id}) is not a direct child of the root (its parent is " +
                $"{unit.ParentId?.ToString() ?? "(none)"}). It is never moved here.{DirectRemedy}");
        }
        if (unit.IsDisabled != false)
        {
            throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.DirectBusinessUnitDisabled,
                $"Business unit '{unitName}' ({unit.Id}) is {(unit.IsDisabled is null ? "not reported as enabled" : "disabled")}.{DirectRemedy}");
        }
        var users = await _dataverse.ListBusinessUnitUsersAsync(t, unit.Id, NamedPrincipalLimit, ct).ConfigureAwait(false);
        if (users.Count > 0)
        {
            throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.DirectBusinessUnitHasUsers,
                $"Business unit '{unitName}' ({unit.Id}) has {Shown(users.Count)} user(s) homed in it; it must have none.{DirectRemedy}");
        }
    }

    /// <summary>Creates or finishes what is missing, reads everything back and returns it. Throws <see cref="RefusalException"/>.</summary>
    private async Task<DirectMessageSetupState> ApplyDirectAsync(
        CustomerOwnerTeamsRequest request, Topology topology, Declared declared, Func<string, Func<Task>, Task> Do, CancellationToken ct)
    {
        var def = declared.Definition;
        var unitName = request.DirectMessageBusinessUnitName;
        var attempted = new List<string>();
        DirectState now;
        try
        {
            await CreateDirectAsync(request, topology, declared, attempted, Do, ct).ConfigureAwait(false);
            now = await ReadDirectAsync(request, topology, declared, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when ((attempted.Count > 0 || request.DirectMessageCreated.Any) && ex is not RefusalException
            && !(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            var fault = ex as SecureRecordSetupDataverseException;
            throw new SecureRecordSetupDataverseException(fault?.Kind ?? SecureRecordSetupFaultKind.Other,
                fault?.Message ?? $"{ex.GetType().Name}: {ex.Message}", ex)
            {
                ResumeAdvice = InterruptedDirectAdvice(attempted, request.DirectMessageCreated, unitName),
            };
        }

        var missing = now.Missing(def, unitName);
        if (missing.Count > 0)
        {
            throw new RefusalException(FailureClass.Resumable, CustomerOwnerTeamsRejectionCodes.VerifyFailed,
                $"The Direct message setup does not read back complete: {string.Join(" | ", missing)} Dataverse may still be " +
                "applying a write; resume re-runs H7c (every step reads first).");
        }
        return DirectSetup(def, now);
    }

    /// <summary>
    /// Creates each missing part in the header's order, naming it in <paramref name="attempted"/> before its create and saving
    /// its id on the run after it, and finishes what this run created earlier. Phase 1's read is older than every write of this
    /// run, so everything is read again here at the start and before each create. The caller reads everything back.
    /// </summary>
    private async Task CreateDirectAsync(
        CustomerOwnerTeamsRequest request, Topology topology, Declared declared, List<string> attempted,
        Func<string, Func<Task>, Task> Do, CancellationToken ct)
    {
        var t = request.Target;
        var dv = _dataverse;
        var def = declared.Definition;
        var unitName = request.DirectMessageBusinessUnitName;
        var created = request.DirectMessageCreated;
        var root = topology.Root;

        async Task SaveCreatedAsync()
        {
            if (await created.SaveAsync(created).ConfigureAwait(false) is { } notSaved)
            {
                throw new RefusalException(FailureClass.Resumable, CustomerOwnerTeamsRejectionCodes.ConcurrentWriteConflict,
                    $"{notSaved} {InterruptedDirectAdvice(attempted, created, unitName)}");
            }
        }

        var found = await ReadDirectAsync(request, topology, declared, ct).ConfigureAwait(false);
        if (found.Unit is null)
        {
            attempted.Add($"the business unit '{unitName}'");
            await Do($"create business unit '{unitName}' under the root unit {root.Id}", async () =>
            {
                created.CreatedUnitId = await dv.CreateBusinessUnitAsync(t, unitName, root.Id, ct).ConfigureAwait(false);
                await SaveCreatedAsync().ConfigureAwait(false);
            }).ConfigureAwait(false);

            // Read back and count again before anything is put in it: a second unit means another run created one too.
            found = await ReadDirectAsync(request, topology, declared, ct).ConfigureAwait(false);
            if (found.Unit?.Id != created.CreatedUnitId)
            {
                throw new RefusalException(FailureClass.Resumable, CustomerOwnerTeamsRejectionCodes.VerifyFailed,
                    $"Business unit '{unitName}' ({created.CreatedUnitId}) could not be read back after it was created (found " +
                    $"{found.Unit?.Id.ToString() ?? "none"}). Nothing was put in it; resume re-runs H7c (every step reads first).");
            }
        }
        var unit = found.Unit!;

        // As H7b does for the units it creates: a new unit's default team can arrive holding a role.
        foreach (var (defaultTeam, teamRole) in found.DefaultTeamRoles)
        {
            await Do($"remove '{teamRole.Name}' from the new '{unitName}' unit's default team (it arrived holding it)",
                () => dv.DisassociateTeamRoleAsync(t, defaultTeam.Id, teamRole.Id, ct)).ConfigureAwait(false);
        }

        if (found.Team is null)
        {
            found = await ReadAgainAsync().ConfigureAwait(false);
        }
        if (found.Team is null)
        {
            var newTeamId = Guid.Empty;
            attempted.Add($"the team '{def.TeamName}'");
            await Do($"create the Owner team '{def.TeamName}' in '{unitName}' ({unit.Id}), with no members", async () =>
            {
                newTeamId = await dv.CreateOwnerTeamAsync(t, unit.Id, def.TeamName!, DirectTeamDescription(def), ct).ConfigureAwait(false);
                created.CreatedTeamId = newTeamId;
                await SaveCreatedAsync().ConfigureAwait(false);
            }).ConfigureAwait(false);

            // IMMEDIATELY, as in phase 2b: a member the new team has now was added by the create itself.
            await RemoveMembersAsync(newTeamId,
                await dv.ListTeamMembersAsync(t, newTeamId, CreatedTeamMemberPage, ct).ConfigureAwait(false)).ConfigureAwait(false);
        }
        else
        {
            await RemoveMembersAsync(found.Team.Id, found.Members).ConfigureAwait(false);
        }

        if (found.Role is null)
        {
            found = await ReadAgainAsync().ConfigureAwait(false);
        }
        if (found.Role is null)
        {
            var newRoleId = Guid.Empty;
            attempted.Add($"the role '{def.RoleName}'");
            await Do($"create the role '{def.RoleName}' in the root business unit (Dataverse copies it into every child unit)", async () =>
            {
                newRoleId = await dv.CreateRoleAsync(t, root.Id, def.RoleName, DirectRoleDescription(def), ct).ConfigureAwait(false);
                created.CreatedRoleId = newRoleId;
                await SaveCreatedAsync().ConfigureAwait(false);
            }).ConfigureAwait(false);
            var injected = await dv.GetRolePrivilegesAsync(t, newRoleId, ct).ConfigureAwait(false);
            await SetRolePrivilegesAsync(t, declared, newRoleId, injected, topology, Do, ct).ConfigureAwait(false);
        }
        else if (found.UnfinishedRole is { } heldNow)
        {
            await SetRolePrivilegesAsync(t, declared, found.Role.Id, heldNow, topology, Do, ct).ConfigureAwait(false);
        }

        // Everything is read again before the last write, the role on the team. An unfinished part stops it (the caller names it).
        var ready = await ReadDirectAsync(request, topology, declared, ct).ConfigureAwait(false);
        if (ready is { Unfinished: false, Team: { } team, Copy: { } copy, TeamHoldsCopy: false })
        {
            await Do($"assign the '{unitName}' copy of '{def.RoleName}' ({copy.Id}) to '{def.TeamName}' ({team.Id})",
                () => dv.AssociateTeamRoleAsync(t, team.Id, copy.Id, ct)).ConfigureAwait(false);
        }
        else if (ready is { Unfinished: false, Role: { } role, Copy: null })
        {
            throw new RefusalException(FailureClass.Resumable, CustomerOwnerTeamsRejectionCodes.RoleCopyMissing,
                $"'{def.RoleName}' ({role.Id}) has no copy in '{unitName}' ({ready.Unit?.Id}) to assign. Dataverse copies a root role " +
                "into every child unit; resume once the copy exists.");
        }

        // Immediately before a create: another run may have finished the setup since the last read.
        async Task<DirectState> ReadAgainAsync()
        {
            var again = await ReadDirectAsync(request, topology, declared, ct).ConfigureAwait(false);
            return again.Unit?.Id == unit.Id ? again : throw new RefusalException(FailureClass.Resumable, CustomerOwnerTeamsRejectionCodes.VerifyFailed,
                $"Business unit '{unitName}' ({unit.Id}) is no longer the unit of that name (found {again.Unit?.Id.ToString() ?? "none"}). " +
                "Resume re-runs H7c (every step reads first).");
        }

        async Task RemoveMembersAsync(Guid teamId, IReadOnlyList<Guid> members)
        {
            if (members.Count > 0)
            {
                await Do($"remove the {members.Count} member(s) the create added to '{def.TeamName}'",
                    () => dv.RemoveTeamMembersAsync(t, teamId, members, ct)).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Read-only: the setup when it is complete, else null and each finding (a refusal is a finding).</summary>
    private async Task<(DirectMessageSetupState? State, IReadOnlyList<string> Findings)> VerifyDirectAsync(
        CustomerOwnerTeamsRequest request, Topology topology, CancellationToken ct)
    {
        var def = request.RoleSet.DirectMessage;
        try
        {
            var declared = await ReadDeclaredAsync(request.Target, def, ct).ConfigureAwait(false);
            var state = await ReadDirectAsync(request, topology, declared, ct).ConfigureAwait(false);
            var missing = state.Missing(def, request.DirectMessageBusinessUnitName);
            return missing.Count == 0
                ? (DirectSetup(def, state), [])
                : (null, [.. missing.Select(m => m + " H7c creates it: start a new (upgrade) run.")]);
        }
        catch (RefusalException refusal)
        {
            return (null, [$"[{refusal.Code}] {refusal.Diagnostic}"]);
        }
    }

    private static DirectMessageSetupState DirectSetup(CustomerOwnerRoleDefinition def, DirectState s)
        => new(s.Unit!.Id, def.TeamName!, s.Team!.Id, def.RoleName, s.Role!.Id, s.Copy!.Id, s.PrivilegeCount);

    private static string InterruptedDirectAdvice(IReadOnlyList<string> attempted, DirectMessageRunRecord created, string unitName)
    {
        string[] recorded =
        [
            .. created.CreatedUnitId is { } unitId ? [$"unit {unitId}"] : Array.Empty<string>(),
            .. created.CreatedTeamId is { } teamId ? [$"team {teamId}"] : Array.Empty<string>(),
            .. created.CreatedRoleId is { } roleId ? [$"role {roleId}"] : Array.Empty<string>(),
        ];
        return "The Direct message setup is not finished" +
               (attempted.Count > 0 ? $" (this attempt was creating {string.Join(", ", attempted)})" : string.Empty) +
               ". Resume the run: H7c finishes only the parts this run recorded as created " +
               $"[{(recorded.Length > 0 ? string.Join(", ", recorded) : "none")}] and uses any other part only if it passes every check. " +
               $"If it refuses a part, {DirectScript} '{unitName}' -Verify names each difference in the team and the role; an " +
               "administrator settles it, then resume.";
    }

    private static string Shown(int count) => count >= NamedPrincipalLimit ? $"{count}+" : count.ToString(System.Globalization.CultureInfo.InvariantCulture);

    internal static string DirectTeamDescription(CustomerOwnerRoleDefinition def) =>
        $"Memberless owner team for the tables of config/{def.File}, one per environment. MUST NEVER have a member or any other " +
        "role. Created by provisioning (H7c).";

    internal static string DirectRoleDescription(CustomerOwnerRoleDefinition def) =>
        $"Read at Basic on the tables of config/{def.File} only. Its Direct-message unit copy is assigned to the memberless " +
        $"{def.TeamName} team only. MUST NOT be granted to any user or any other team. Created by provisioning (H7c).";
}
