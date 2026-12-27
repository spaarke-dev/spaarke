// -----------------------------------------------------------------------------
// CustomerOwnerTeamsProcedure.cs
//
// #2429 (H7c) — the customer owner teams, step by step: a faithful port of scripts/Set-CustomerOwnerTeams.ps1 in customer
// mode (-CustomerBusinessUnitId; Pester tests/scripts/Set-CustomerOwnerTeams.Tests.ps1) over H7b's Dataverse seam
// (ISecureRecordSetupDataverse — same environment, same identity). For the customer's TOP business unit (H10's
// CustomerBusinessUnitId) it sets up each declared role of CustomerOwnerRoleSet:
//   - an owner-team file ('team'): a memberless Owner team of the declared name in that unit, the declared role created ONCE
//     in the root unit (Dataverse copies a root role into every child unit; a team holds only its own unit's copy), holding
//     Read at Basic on exactly the file's tables, and the customer unit's copy assigned to the team;
//   - the directly assigned role ('users', Billing Rule Reader, 089d option R): the role created in the root with
//     isinherited 0 (or set to 0), holding Read at Deep on exactly the file's tables. H7c NEVER assigns it: choosing a billing
//     admin is the customer's decision (the script's -AssignBillingRuleReader, not ported);
//   - the org setting EnableOwnershipAcrossBusinessUnits (organization.orgdborgsettings), which the directly assigned role
//     needs: an ORG-WIDE write, its own step, before any team or role write.
//
// THREE PHASES (the script's order)
//   1. Read and refuse, before anything is written: the organization (first, so the org-setting write can tell whether
//      anyone wrote it during the run); every business unit; the root (exactly one); the Secure Record unit by name
//      (exactly one — H7b made it); the ontology writer's unit (by name, at most one, and the unit H10 recorded); the
//      customer unit (exists; not the root, Secure Record or the writer's unit; a DIRECT child of the root); the tree's
//      shape (no root, Secure Record or writer unit inside the customer's subtree, D-123); the org setting; the
//      Direct-message unit (by name and, R6, by a team holding the Direct-message owner role, found by role id), never the
//      customer unit; each table's Read privilege from metadata (exactly one, its name ordinally the file's); then each
//      declared team's and role's state and drift. Drift that is an owner decision (TEAM PLACE, TEAM TYPE, TEAM DEFAULT,
//      TEAM MEMBERS, TEAM ROLE, ROLE ASSIGNED ELSEWHERE, ROLE HELD BY TEAM, HOLDER PRIVILEGE, HOLDER UNIT) refuses
//      QuarantineRequired with nothing written, the org setting included.
//   2. Apply: the org setting (re-read immediately before the write and stop, writing nothing, if it changed since the
//      first read; one element changed, every other element written back as read; read back: the value is true and no
//      other element changed, except the two companion elements Dataverse adds with it, ISS-053); then each owner team with
//      drift (create the team if missing and, straight after the create and before anything else, take off any member
//      the CREATE itself added — so no fault or refusal later in the step can leave the run's own member behind for the
//      resumed run to quarantine; create the role if missing; re-read; set each declared privilege to Basic and strip every privilege outside the file — always after the add, because the platform
//      re-injects privileges on every AddPrivilegesRole, setup guide §5.4; assign the customer unit's copy to the team);
//      then each directly assigned role with drift (create it with isinherited 0, or set the root role's isinherited to 0;
//      set each declared privilege to Deep; strip; re-read and require the customer unit's copy).
//   3. Verify: re-read the org setting and every declared team and role; any drift left is a refusal (Resumable).
//   4. The Direct message setup (CustomerOwnerTeamsProcedure.DirectMessage.cs), a required part of every environment: read
//      and refused in phase 1 with everything else, created only when missing, and never repaired.
//
// FAIL CLOSED: a read that fails throws SecureRecordSetupDataverseException and the handler fails the run — nothing is
// decided on a partial read (list reads follow every @odata.nextLink).
//
// WHAT IT NEVER DOES: remove a member it did not add, move a team, take a role off another principal or another role off
// a team, assign the directly assigned role to anyone, widen a privilege beyond the file, change any org setting but the
// one, fall back to the root unit or the caller's own unit, or change a Direct unit, team or role it did not create.
//
// DEVIATIONS (no behaviour change): the script binds administratorid to WhoAmI on the team create; H7b's create (reused
// here) leaves it unset, and Dataverse then makes the caller — the same identity — the administrator. A team's members
// are read up to NamedPrincipalLimit (any member is drift; the count is shown with "+").
// DEVIATIONS (stricter, fail closed): the config fields access, depth, businessUnit and assignment are compared ordinally
// (PowerShell's -ne ignores case). The ontology writer's unit is checked against the id H10 recorded as well as by name
// (the script has only the name): two that disagree refuse.
// -----------------------------------------------------------------------------

using System.Xml;
using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;

namespace Sprk.Provisioning.ControlPlane.Handlers.CustomerOwnerTeams;

/// <summary>What one H7c run works on.</summary>
/// <param name="Target">The environment and the identity that signs in to it (H7b's).</param>
/// <param name="RoleSet">The declared roles (embedded config files).</param>
/// <param name="SecureBusinessUnitName">The Secure Record unit's name, refused as a customer unit (config/secure-record-owner-role.json).</param>
/// <param name="CustomerBusinessUnitId">The customer's top business unit (H10's InterStepState.CustomerBusinessUnitId).</param>
/// <param name="OntologyWriterBusinessUnitId">The ontology writer's unit H10 recorded (InterStepState.OntologyWriterBusinessUnitId); <see cref="Guid.Empty"/> = not recorded.</param>
/// <param name="DirectMessageBusinessUnitName">The Direct-message unit's name (the script's -DirectMessageBusinessUnitName default).</param>
public sealed record CustomerOwnerTeamsRequest(
    SecureRecordSetupTarget Target,
    CustomerOwnerRoleSet RoleSet,
    string SecureBusinessUnitName,
    Guid CustomerBusinessUnitId,
    Guid OntologyWriterBusinessUnitId = default,
    string DirectMessageBusinessUnitName = CustomerOwnerTeamsProcedure.DefaultDirectMessageBusinessUnitName)
{
    /// <summary>The parts of the Direct message setup this run created earlier, and where a new one is recorded (default: none).</summary>
    public DirectMessageRunRecord DirectMessageCreated { get; init; } = new();
}

/// <summary>One declared team as verified: the team, the root role, the customer unit's copy, and the privilege count.</summary>
public sealed record CustomerOwnerTeamState(
    string File, string TeamName, string RoleName, Guid TeamId, Guid RoleId, Guid RoleCopyId, int PrivilegeCount);

/// <summary>
/// One directly assigned role as verified: the root role, the customer unit's copy, its privilege count and how many users
/// hold the customer unit's copy (H7c assigns it to nobody).
/// </summary>
public sealed record CustomerUserRoleState(
    string File, string RoleName, Guid RoleId, Guid RoleCopyId, int PrivilegeCount, int HolderCount);

/// <summary>How a run ended. <see cref="Actions"/> lists the writes performed.</summary>
public abstract record CustomerOwnerTeamsOutcome(IReadOnlyList<string> Actions)
{
    /// <summary>
    /// Every declared team and role, the org setting and the Direct message setup are in the declared state (verified).
    /// <paramref name="Notes"/> are information only.
    /// </summary>
    public sealed record Applied(
        IReadOnlyList<string> Actions,
        IReadOnlyList<CustomerOwnerTeamState> Teams,
        IReadOnlyList<CustomerUserRoleState> Roles,
        IReadOnlyList<string> Notes,
        DirectMessageSetupState DirectMessage)
        : CustomerOwnerTeamsOutcome(Actions);

    /// <summary>A step refused. <see cref="CustomerOwnerTeamsOutcome.Actions"/> lists what was written before it.</summary>
    public sealed record Refused(IReadOnlyList<string> Actions, FailureClass Class, string RejectionCode, string Diagnostic)
        : CustomerOwnerTeamsOutcome(Actions);
}

/// <summary>The read-only check (the script's <c>-Verify</c>): no drift, drift (each named), or a refusal.</summary>
public abstract record CustomerOwnerTeamsVerification
{
    private CustomerOwnerTeamsVerification() { }

    /// <summary>Every declared team and role, the org setting and the Direct message setup are in the declared state.</summary>
    public sealed record Passed(
        IReadOnlyList<CustomerOwnerTeamState> Teams, IReadOnlyList<CustomerUserRoleState> Roles, DirectMessageSetupState DirectMessage)
        : CustomerOwnerTeamsVerification;

    /// <summary>The check ran and found drift, or refused the environment — every finding listed.</summary>
    public sealed record Drifted(IReadOnlyList<string> Findings) : CustomerOwnerTeamsVerification;
}

/// <summary>Runs H7c against one environment through <see cref="ISecureRecordSetupDataverse"/>.</summary>
public sealed partial class CustomerOwnerTeamsProcedure
{
    /// <summary>The script's <c>-DirectMessageBusinessUnitName</c> default (task 198 Q4).</summary>
    public const string DefaultDirectMessageBusinessUnitName = "Spaarke Direct Messages";

    /// <summary>The two elements Dataverse adds to orgdborgsettings with the cross-unit setting (ISS-053), and their only accepted values.</summary>
    internal static readonly IReadOnlyDictionary<string, string> OrgSettingCompanions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["OwnershipAcrossBusinessUnitNotInitialized"] = "true",
        ["RecomputeOwnershipAcrossBusinessUnits"] = "false",
    };

    /// <summary>How many members a read lists (a refusal names up to this many).</summary>
    internal const int NamedPrincipalLimit = 5;

    /// <summary>How many members of a team this run created are read for removal at once.</summary>
    internal const int CreatedTeamMemberPage = 50;

    /// <summary>The Owner team type.</summary>
    internal const int OwnerTeamType = 0;

    /// <summary>isinherited 0: Team privileges only (the directly assigned role's only value).</summary>
    internal const int TeamPrivilegesOnly = 0;

    private readonly ISecureRecordSetupDataverse _dataverse;
    private readonly ILogger _logger;

    /// <summary>Creates the procedure over H7b's Dataverse seam.</summary>
    public CustomerOwnerTeamsProcedure(ISecureRecordSetupDataverse dataverse, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(logger);
        _dataverse = dataverse;
        _logger = logger;
    }

    // ------------------------------------------------------------------ the drift vocabulary (the script's)

    private enum DriftKind
    {
        OrgSetting,
        TeamPlace,
        TeamMissing,
        TeamType,
        TeamDefault,
        TeamMembers,
        TeamRole,
        RoleMissing,
        RoleInherited,
        RoleCopyMissing,
        RoleAssignedElsewhere,
        RoleHeldByTeam,
        RoleNotAssigned,
        HolderPrivilege,
        HolderUnit,
        PrivilegeMissing,
        PrivilegeDepth,
        PrivilegeOutsideFile,
    }

    private sealed record Finding(DriftKind Kind, string Text)
    {
        /// <summary>The script's OWNER DECISION NEEDED set: -Apply never changes these.</summary>
        public bool OwnerDecision => Kind is DriftKind.TeamPlace or DriftKind.TeamType or DriftKind.TeamDefault
            or DriftKind.TeamMembers or DriftKind.TeamRole or DriftKind.RoleAssignedElsewhere or DriftKind.RoleHeldByTeam
            or DriftKind.HolderPrivilege or DriftKind.HolderUnit;
    }

    /// <summary>Where a copy of a role lives, as the script's Get-CopyPlace judges an assignment of it.</summary>
    private enum CopyPlace
    {
        This,
        Root,
        Writer,
        Secure,
        OtherTop,
        Below,
    }

    private sealed record Topology(
        SecureSetupOrganizationSettings Organization,
        IReadOnlyList<SecureSetupBusinessUnit> Units,
        SecureSetupBusinessUnit Root,
        Guid SecureId,
        Guid? WriterId,
        SecureSetupBusinessUnit Customer,
        IReadOnlyList<SecureSetupBusinessUnit> CustomerTops,
        IReadOnlyDictionary<Guid, string> ForbiddenUnits,
        IReadOnlyDictionary<Guid, Guid> ForbiddenOrigin,
        IReadOnlySet<Guid> CustomerSubtree,
        string? OrgSettingValue)
    {
        public bool OrgSettingOn => string.Equals(OrgSettingValue, "true", StringComparison.OrdinalIgnoreCase);

        public string UnitName(Guid? id) => id is { } value ? Units.FirstOrDefault(u => u.Id == value)?.Name ?? string.Empty : string.Empty;

        public CopyPlace PlaceOf(Guid unitId)
        {
            if (unitId == Customer.Id)
            {
                return CopyPlace.This;
            }
            if (unitId == Root.Id)
            {
                return CopyPlace.Root;
            }
            if (WriterId is { } writer && ForbiddenOrigin.TryGetValue(unitId, out var origin) && origin == writer)
            {
                return CopyPlace.Writer;
            }
            if (ForbiddenUnits.ContainsKey(unitId))
            {
                return CopyPlace.Secure;
            }
            return CustomerTops.Any(u => u.Id == unitId) ? CopyPlace.OtherTop : CopyPlace.Below;
        }

        public HashSet<Guid> SubtreeOf(Guid topUnitId) => Subtree(Units, topUnitId);
    }

    private sealed record Declared(CustomerOwnerRoleDefinition Definition, IReadOnlyList<(string Table, SecureSetupPrivilege Privilege)> Wanted)
    {
        public HashSet<Guid> WantedIds { get; } = Wanted.Select(w => w.Privilege.Id).ToHashSet();
    }

    private sealed record Assignment(bool IsTeam, Guid PrincipalId, Guid RoleId);

    private sealed record TeamState(
        IReadOnlyList<SecureSetupTypedTeam> AllTeams,
        SecureSetupTypedTeam? Team,
        IReadOnlyList<Guid> Members,
        IReadOnlyList<SecureSetupRole> TeamRoles,
        SecureSetupRole? Role,
        IReadOnlyList<SecureSetupRole> Copies,
        SecureSetupRole? Copy,
        IReadOnlyList<Assignment> Assigned,
        IReadOnlyList<SecureSetupHeldPrivilege> Held);

    private sealed record TeamHolder(Guid TeamId, string Name, Guid RoleId, Guid CopyUnit);

    private sealed record UserHolder(Guid UserId, Guid? Home, Guid RoleId, Guid CopyUnit);

    private sealed record RoleState(
        SecureSetupRole? Role,
        IReadOnlyList<SecureSetupRoleInheritance> Copies,
        SecureSetupRoleInheritance? Copy,
        IReadOnlyList<TeamHolder> TeamHolders,
        IReadOnlyList<UserHolder> UserHolders,
        IReadOnlyList<UserHolder> Holders,
        IReadOnlyList<UserHolder> HoldersWithout,
        IReadOnlyList<SecureSetupHeldPrivilege> Held)
    {
        /// <summary>The script's Test-InheritedDrift: the root role or any copy has isinherited other than 0 (null included).</summary>
        public bool InheritedDrift => Copies.Any(c => c.IsInherited != TeamPrivilegesOnly) || RootInherited != TeamPrivilegesOnly;

        public int? RootInherited => Role is null ? null : Copies.FirstOrDefault(c => c.RoleId == Role.Id)?.IsInherited;
    }

    /// <summary>A refusal raised while reading (two teams in the unit, two roles in the root …).</summary>
    private sealed class RefusalException(FailureClass failureClass, string code, string diagnostic) : Exception(diagnostic)
    {
        public FailureClass Class { get; } = failureClass;
        public string Code { get; } = code;
        public string Diagnostic { get; } = diagnostic;
    }

    // ------------------------------------------------------------------ apply (-Apply)

    /// <summary>
    /// Reads, refuses or writes what is missing, then verifies. Returns <see cref="CustomerOwnerTeamsOutcome.Applied"/> or
    /// <see cref="CustomerOwnerTeamsOutcome.Refused"/>; throws <see cref="SecureRecordSetupDataverseException"/> for a
    /// Dataverse fault and lets cancellation propagate.
    /// </summary>
    public async Task<CustomerOwnerTeamsOutcome> RunAsync(CustomerOwnerTeamsRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var t = request.Target;
        var dv = _dataverse;
        var actions = new List<string>();

        CustomerOwnerTeamsOutcome Refuse(FailureClass failureClass, string code, string diagnostic)
        {
            _logger.LogWarning("H7c refused: {Code} — {Diagnostic}", code, diagnostic);
            return new CustomerOwnerTeamsOutcome.Refused(actions.ToArray(), failureClass, code, diagnostic);
        }

        async Task<T> Write<T>(string description, Func<Task<T>> write)
        {
            actions.Add(description);
            return await write().ConfigureAwait(false);
        }

        async Task Do(string description, Func<Task> write)
        {
            actions.Add(description);
            await write().ConfigureAwait(false);
        }

        // ============================ PHASE 1 — read and refuse (no writes) ============================
        Topology topology;
        List<Declared> declared;
        var teamStates = new List<(Declared Declared, TeamState State, IReadOnlyList<Finding> Drift)>();
        var roleStates = new List<(Declared Declared, RoleState State, IReadOnlyList<Finding> Drift)>();
        IReadOnlyList<Finding> orgDrift;
        Declared directDeclared;
        try
        {
            topology = await ReadTopologyAsync(request, ct).ConfigureAwait(false);
            orgDrift = OrgDrift(request, topology);
            declared = await ReadDeclaredAsync(request, ct).ConfigureAwait(false);
            foreach (var d in declared.Where(x => !x.Definition.IsAssignedToUsers))
            {
                var state = await ReadTeamStateAsync(t, d, topology, ct).ConfigureAwait(false);
                teamStates.Add((d, state, TeamDrift(d, state, topology)));
            }
            foreach (var d in declared.Where(x => x.Definition.IsAssignedToUsers))
            {
                var state = await ReadRoleStateAsync(t, d, topology, ct).ConfigureAwait(false);
                roleStates.Add((d, state, RoleDrift(d, state, topology)));
            }
            directDeclared = await ReadDeclaredAsync(request.Target, request.RoleSet.DirectMessage, ct).ConfigureAwait(false);
            _ = await ReadDirectAsync(request, topology, directDeclared, ct).ConfigureAwait(false);
        }
        catch (RefusalException refusal)
        {
            return Refuse(refusal.Class, refusal.Code, refusal.Diagnostic + " Nothing was written.");
        }

        // Owner decisions, never changed here: refuse before anything is written (the org setting included).
        var ownerOnly = teamStates.SelectMany(s => s.Drift).Concat(roleStates.SelectMany(s => s.Drift)).Where(f => f.OwnerDecision).ToArray();
        if (ownerOnly.Length > 0)
        {
            return Refuse(FailureClass.QuarantineRequired, OwnerDecisionCode(ownerOnly[0].Kind),
                "OWNER DECISION NEEDED: H7c never changes these and refuses while they stand: " +
                string.Join(" | ", ownerOnly.Select(f => f.Text)) +
                " Settle each by hand (an owner decision), then resume. Nothing was written.");
        }

        // ============================ PHASE 2a — the org setting: an ORG-WIDE write, its own step ============================
        if (orgDrift.Count > 0)
        {
            var refusal = await ApplyOrgSettingAsync(t, topology, actions, ct).ConfigureAwait(false);
            if (refusal is not null)
            {
                return Refuse(refusal.Class, refusal.Code, refusal.Diagnostic);
            }
        }

        // ============================ PHASE 2b — apply, per declared owner team with drift ============================
        foreach (var (d, before, _) in teamStates.Where(s => s.Drift.Count > 0))
        {
            var def = d.Definition;
            if (before.Team is null)
            {
                var createdId = await Write($"create the Owner team '{def.TeamName}' in '{topology.Customer.Name}' ({topology.Customer.Id}), with no members",
                    () => dv.CreateOwnerTeamAsync(t, topology.Customer.Id, def.TeamName!, TeamDescription(def), ct)).ConfigureAwait(false);

                // IMMEDIATELY, before any other write, read or early return: a member the new team has now was added by the
                // create itself (Dataverse adds the caller), never by a person. Removing it later would leave it behind on a
                // fault or refusal in between, and the resumed run would then see TEAM MEMBERS (an owner decision) and
                // quarantine a team this run made.
                var added = await dv.ListTeamMembersAsync(t, createdId, CreatedTeamMemberPage, ct).ConfigureAwait(false);
                if (added.Count > 0)
                {
                    await Do($"remove the {added.Count} member(s) the create added to '{def.TeamName}'",
                        () => dv.RemoveTeamMembersAsync(t, createdId, added, ct)).ConfigureAwait(false);
                }
            }
            if (before.Role is null)
            {
                await Write($"create the role '{def.RoleName}' in the root business unit (Dataverse copies it into every child unit)",
                    () => dv.CreateRoleAsync(t, topology.Root.Id, def.RoleName, RoleDescription(def), ct)).ConfigureAwait(false);
            }

            TeamState s;
            try
            {
                s = await ReadTeamStateAsync(t, d, topology, ct).ConfigureAwait(false);
            }
            catch (RefusalException refusal)
            {
                return Refuse(refusal.Class, refusal.Code, refusal.Diagnostic);
            }
            if (s.Team is null || s.Role is null)
            {
                return Refuse(FailureClass.Resumable, CustomerOwnerTeamsRejectionCodes.VerifyFailed,
                    $"'{def.TeamName}' or '{def.RoleName}' could not be read back after it was created. Resume re-runs H7c " +
                    "(every step reads first).");
            }
            if (s.Copy is null)
            {
                return Refuse(FailureClass.Resumable, CustomerOwnerTeamsRejectionCodes.RoleCopyMissing,
                    $"'{def.RoleName}' ({s.Role.Id}) has no copy in '{topology.Customer.Name}' ({topology.Customer.Id}) to assign. " +
                    $"Nothing further was written for it. Dataverse copies a root role into every child unit; resume once the copy exists.");
            }
            var team = s.Team;
            var copy = s.Copy;

            await SetRolePrivilegesAsync(t, d, s.Role.Id, s.Held, topology, Do, ct).ConfigureAwait(false);

            if (!s.Assigned.Any(a => a.IsTeam && a.PrincipalId == team.Id && a.RoleId == copy.Id))
            {
                await Do($"assign the '{topology.Customer.Name}' copy of '{def.RoleName}' ({copy.Id}) to '{def.TeamName}' ({team.Id})",
                    () => dv.AssociateTeamRoleAsync(t, team.Id, copy.Id, ct)).ConfigureAwait(false);
            }
        }

        // ============================ PHASE 2c — apply, per directly assigned role with drift (never assigned) ============================
        foreach (var (d, before, _) in roleStates.Where(s => s.Drift.Count > 0))
        {
            var def = d.Definition;
            var s = before;
            try
            {
                if (s.Role is null)
                {
                    await Write($"create the role '{def.RoleName}' in the root business unit with isinherited 0 (Dataverse copies it into every child unit; the root copy is assigned to nobody)",
                        () => dv.CreateRoleWithIsInheritedAsync(t, topology.Root.Id, def.RoleName, UserRoleDescription(def), TeamPrivilegesOnly, ct))
                        .ConfigureAwait(false);
                    s = await ReadRoleStateAsync(t, d, topology, ct).ConfigureAwait(false);
                    if (s.Role is null)
                    {
                        return Refuse(FailureClass.Resumable, CustomerOwnerTeamsRejectionCodes.VerifyFailed,
                            $"'{def.RoleName}' could not be read back after it was created. Resume re-runs H7c (every step reads first).");
                    }
                }
                var roleId = s.Role.Id;
                if (s.InheritedDrift)
                {
                    await Do($"set isinherited 0 (Team privileges only) on '{def.RoleName}' ({roleId})",
                        () => dv.SetRoleIsInheritedAsync(t, roleId, TeamPrivilegesOnly, ct)).ConfigureAwait(false);
                }
                await SetRolePrivilegesAsync(t, d, roleId, s.Held, topology, Do, ct).ConfigureAwait(false);
                s = await ReadRoleStateAsync(t, d, topology, ct).ConfigureAwait(false);
            }
            catch (RefusalException refusal)
            {
                return Refuse(refusal.Class, refusal.Code, refusal.Diagnostic);
            }
            if (s.Copy is null)
            {
                return Refuse(FailureClass.Resumable, CustomerOwnerTeamsRejectionCodes.RoleCopyMissing,
                    $"'{def.RoleName}' ({s.Role?.Id}) has no copy in '{topology.Customer.Name}' ({topology.Customer.Id}). Nothing further " +
                    "was written for it. Dataverse copies a root role into every child unit; resume once the copy exists.");
            }
        }

        // ============================ PHASE 3 — read back and verify ============================
        VerifyResult readBack;
        try
        {
            readBack = await VerifyCoreAsync(request, topology, declared, ct).ConfigureAwait(false);
        }
        catch (RefusalException refusal)
        {
            return Refuse(refusal.Class, refusal.Code, refusal.Diagnostic);
        }
        if (readBack.Findings.Count > 0)
        {
            return Refuse(FailureClass.Resumable, CustomerOwnerTeamsRejectionCodes.VerifyFailed,
                $"Read-back still shows {readBack.Findings.Count} drift finding(s); the setup is not complete: " +
                string.Join(" | ", readBack.Findings) +
                " Dataverse may still be applying a write; resume re-runs every step (each reads first).");
        }

        // ============================ PHASE 4 — the Direct message setup (created only when missing, then read back) ============================
        try
        {
            var directState = await ApplyDirectAsync(request, topology, directDeclared, Do, ct).ConfigureAwait(false);
            return new CustomerOwnerTeamsOutcome.Applied(actions.ToArray(), readBack.Teams, readBack.Roles, readBack.Notes, directState);
        }
        catch (RefusalException refusal)
        {
            return Refuse(refusal.Class, refusal.Code, refusal.Diagnostic);
        }
    }

    // ------------------------------------------------------------------ the org setting (089d option R; ISS-053)

    /// <summary>
    /// The script's org step: re-read immediately before the write and stop if it changed since the first read; one element
    /// set, the rest written back as read; read back and check nothing else changed (except the ISS-053 companions).
    /// Returns null on success, or the refusal.
    /// </summary>
    private async Task<RefusalException?> ApplyOrgSettingAsync(SecureRecordSetupTarget t, Topology topology, List<string> actions, CancellationToken ct)
    {
        var setting = CustomerOwnerRoleSet.CrossUnitOrgSetting;
        var org = topology.Organization;
        var fresh = await _dataverse.ReadOrganizationSettingsAsync(t, ct).ConfigureAwait(false);
        if (fresh.OrganizationId != org.OrganizationId)
        {
            return new RefusalException(FailureClass.Resumable, CustomerOwnerTeamsRejectionCodes.OrgSettingChangedDuringRun,
                "The organization row read again before the org-setting write is a different row; nothing was written.");
        }
        var before = fresh.OrgDbOrgSettings ?? string.Empty;
        if (!string.Equals(before, org.OrgDbOrgSettings ?? string.Empty, StringComparison.Ordinal))
        {
            return new RefusalException(FailureClass.Resumable, CustomerOwnerTeamsRejectionCodes.OrgSettingChangedDuringRun,
                "orgdborgsettings changed since this run first read it (someone else wrote it during the run). Nothing was " +
                "written, the org setting included; resume re-runs H7c, which plans from the current value.");
        }

        string after;
        try
        {
            after = SetOrgSettingValue(before, setting, "true");
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException)
        {
            return new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.OrgSettingUnreadable,
                $"orgdborgsettings cannot be rewritten ({ex.Message}). Nothing was written; an owner must look at it.");
        }

        var was = topology.OrgSettingValue is null ? "(absent)" : $"'{topology.OrgSettingValue}'";
        actions.Add($"ORG-WIDE WRITE: set {setting} {was} -> 'true' in organization '{org.Name}' ({org.OrganizationId}).orgdborgsettings; every other setting written back as read");
        await _dataverse.WriteOrgDbOrgSettingsAsync(t, org.OrganizationId, after, ct).ConfigureAwait(false);

        var readBack = (await _dataverse.ReadOrganizationSettingsAsync(t, ct).ConfigureAwait(false)).OrgDbOrgSettings ?? string.Empty;
        Dictionary<string, string> wasMap;
        Dictionary<string, string> nowMap;
        try
        {
            wasMap = OrgSettingMap(before);
            nowMap = OrgSettingMap(readBack);
        }
        catch (XmlException ex)
        {
            return new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.OrgSettingUnreadable,
                $"orgdborgsettings does not parse after the write ({ex.Message}); nothing further was written. An owner must look at it.");
        }
        var value = nowMap.GetValueOrDefault(setting);
        if (!string.Equals(value, "true", StringComparison.OrdinalIgnoreCase))
        {
            return new RefusalException(FailureClass.Resumable, CustomerOwnerTeamsRejectionCodes.OrgSettingNotApplied,
                $"{setting} reads back as '{value}' after the write; nothing further was written.");
        }

        var (changed, companions) = OrgSettingChanges(wasMap, nowMap);
        if (changed.Count > 0)
        {
            return new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.OrgSettingChangedBeyond,
                $"orgdborgsettings changed beyond {setting} after the write: {string.Join(", ", changed)}. Nothing further was " +
                "written; an owner must look at it.");
        }
        foreach (var name in companions)
        {
            actions.Add($"ORG SETTING: Dataverse added its companion element {name} = '{nowMap[name]}' with the write (ISS-053; accepted)");
        }
        return null;
    }

    /// <summary>
    /// The elements that changed between <paramref name="was"/> and <paramref name="now"/> other than the cross-unit
    /// setting, minus the ISS-053 companions Dataverse adds (exactly these names, newly added, with exactly these values),
    /// and those accepted companions. The script's comparison: element names as PowerShell's ordered dictionary holds them
    /// (case-insensitive keys), values ordinal.
    /// </summary>
    internal static (IReadOnlyList<string> Changed, IReadOnlyList<string> AcceptedCompanions) OrgSettingChanges(
        IReadOnlyDictionary<string, string> was, IReadOnlyDictionary<string, string> now)
    {
        var setting = CustomerOwnerRoleSet.CrossUnitOrgSetting;
        var changed = was.Keys.Concat(now.Keys).Distinct(StringComparer.Ordinal)
            .Where(k => !string.Equals(k, setting, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(was.GetValueOrDefault(k) ?? string.Empty, now.GetValueOrDefault(k) ?? string.Empty, StringComparison.Ordinal))
            .ToList();
        var accepted = changed
            .Where(name => OrgSettingCompanions.TryGetValue(name, out var expected)
                           && !was.Keys.Contains(name, StringComparer.Ordinal)
                           && now.Keys.Contains(name, StringComparer.Ordinal)
                           && string.Equals(now[name], expected, StringComparison.Ordinal))
            .ToArray();
        return (changed.Where(c => !accepted.Contains(c, StringComparer.Ordinal)).ToArray(), accepted);
    }

    /// <summary>One element of orgdborgsettings (null when absent or when the root is not &lt;OrgSettings&gt;). Throws <see cref="XmlException"/> on XML that does not parse.</summary>
    internal static string? GetOrgSettingValue(string? xml, string name)
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            return null;
        }
        return LoadOrgSettings(xml).SelectSingleNode($"/OrgSettings/{name}")?.InnerText;
    }

    /// <summary>
    /// orgdborgsettings with ONE element set to <paramref name="value"/>, every other element as read. Throws
    /// <see cref="InvalidOperationException"/> when the document is not &lt;OrgSettings&gt;, <see cref="XmlException"/> when it does not parse.
    /// </summary>
    internal static string SetOrgSettingValue(string? xml, string name, string value)
    {
        var doc = LoadOrgSettings(string.IsNullOrWhiteSpace(xml) ? "<OrgSettings />" : xml);
        if (doc.DocumentElement is not { Name: "OrgSettings" } root)
        {
            throw new InvalidOperationException("orgdborgsettings is not an <OrgSettings> document; nothing is written.");
        }
        var node = doc.SelectSingleNode($"/OrgSettings/{name}") ?? root.AppendChild(doc.CreateElement(name))!;
        node.InnerText = value;
        return root.OuterXml;
    }

    /// <summary>Every element of orgdborgsettings as name → value (keys case-insensitive, the last value wins, as the script's map).</summary>
    internal static Dictionary<string, string> OrgSettingMap(string? xml)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(xml))
        {
            return map;
        }
        var root = LoadOrgSettings(xml).DocumentElement;
        foreach (var element in root?.ChildNodes.OfType<XmlElement>() ?? [])
        {
            map[element.Name] = element.InnerText;
        }
        return map;
    }

    private static XmlDocument LoadOrgSettings(string xml)
    {
        var doc = new XmlDocument { XmlResolver = null };
        using var reader = XmlReader.Create(new StringReader(xml),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        doc.Load(reader);
        return doc;
    }

    private static IReadOnlyList<Finding> OrgDrift(CustomerOwnerTeamsRequest request, Topology topology)
    {
        if (request.RoleSet.UserDefinitions.Count == 0 || topology.OrgSettingOn)
        {
            return [];
        }
        var shown = topology.OrgSettingValue is null ? "absent (off)" : $"'{topology.OrgSettingValue}'";
        return
        [
            new(DriftKind.OrgSetting,
                $"ORG SETTING: {CustomerOwnerRoleSet.CrossUnitOrgSetting} is {shown}, expected true. Assigning the customer top " +
                "unit's copy of a role to a user homed in a child unit needs it."),
        ];
    }

    // ------------------------------------------------------------------ privileges (both kinds of role)

    /// <summary>
    /// The script's Set-RolePrivileges: each declared privilege at the file's depth (a held one at another depth is taken off
    /// and re-added), then every privilege outside the file taken off — after the add, which re-injects platform privileges.
    /// </summary>
    private async Task SetRolePrivilegesAsync(SecureRecordSetupTarget t, Declared d, Guid roleId, IReadOnlyList<SecureSetupHeldPrivilege> held,
        Topology topology, Func<string, Func<Task>, Task> Do, CancellationToken ct)
    {
        var dv = _dataverse;
        var def = d.Definition;
        var heldById = held.GroupBy(h => h.PrivilegeId).ToDictionary(g => g.Key, g => g.First());
        var toAdd = d.Wanted
            .Where(w => !heldById.TryGetValue(w.Privilege.Id, out var h) || !Same(h.Depth, def.Depth))
            .ToArray();
        if (toAdd.Length > 0)
        {
            foreach (var (_, privilege) in toAdd.Where(w => heldById.ContainsKey(w.Privilege.Id)))
            {
                // Setting a declared privilege to its declared depth: take it off, then add it at that depth below.
                await Do($"remove {privilege.Name} ({heldById[privilege.Id].Depth}) from '{def.RoleName}' to re-add it at {def.Depth}",
                    () => dv.RemovePrivilegeAsync(t, roleId, privilege.Id, ct)).ConfigureAwait(false);
            }
            await Do($"add Read at {def.Depth} to '{def.RoleName}': {string.Join(", ", toAdd.Select(w => w.Privilege.Name))}",
                () => dv.AddPrivilegesAsync(t, roleId, topology.Root.Id, toAdd.Select(w => w.Privilege).ToArray(), def.Depth, ct))
                .ConfigureAwait(false);
        }

        // After AddPrivilegesRole, which re-injects platform privileges: everything outside the file comes off THIS role.
        var now = await dv.GetRolePrivilegesAsync(t, roleId, ct).ConfigureAwait(false);
        foreach (var outside in now.Where(h => !d.WantedIds.Contains(h.PrivilegeId)).ToArray())
        {
            await Do($"remove {outside.Name ?? outside.PrivilegeId.ToString()} ({outside.Depth}) from '{def.RoleName}' — outside {def.File}",
                () => dv.RemovePrivilegeAsync(t, roleId, outside.PrivilegeId, ct)).ConfigureAwait(false);
        }
    }

    /// <summary>The script's Get-PrivilegeDrift (shared by the owner roles and the directly assigned role).</summary>
    private static void PrivilegeDrift(Declared d, IReadOnlyList<SecureSetupHeldPrivilege> held, List<Finding> r)
    {
        var def = d.Definition;
        var heldById = held.GroupBy(h => h.PrivilegeId).ToDictionary(g => g.Key, g => g.First());
        foreach (var (table, privilege) in d.Wanted)
        {
            if (!heldById.TryGetValue(privilege.Id, out var h))
            {
                r.Add(new(DriftKind.PrivilegeMissing, $"PRIVILEGE MISSING: {privilege.Name} ({table})."));
            }
            else if (!Same(h.Depth, def.Depth))
            {
                r.Add(new(DriftKind.PrivilegeDepth, $"PRIVILEGE DEPTH: {privilege.Name} ({table}) at {h.Depth}, expected {def.Depth}."));
            }
        }
        foreach (var o in held.Where(h => !d.WantedIds.Contains(h.PrivilegeId)).OrderBy(h => h.Name, StringComparer.Ordinal))
        {
            r.Add(new(DriftKind.PrivilegeOutsideFile,
                $"PRIVILEGE OUTSIDE THE FILE: '{def.RoleName}' holds {o.Name ?? o.PrivilegeId.ToString()} at {o.Depth}."));
        }
    }

    // ------------------------------------------------------------------ verify (-Verify, read-only; H13)

    /// <summary>
    /// Read-only (the script's <c>-Verify</c>): never writes. Returns <see cref="CustomerOwnerTeamsVerification.Passed"/> or
    /// <see cref="CustomerOwnerTeamsVerification.Drifted"/> (a refusal of the environment is a finding too); throws
    /// <see cref="SecureRecordSetupDataverseException"/> for a Dataverse fault and lets cancellation propagate.
    /// </summary>
    public async Task<CustomerOwnerTeamsVerification> VerifyAsync(CustomerOwnerTeamsRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            var topology = await ReadTopologyAsync(request, ct).ConfigureAwait(false);
            var declared = await ReadDeclaredAsync(request, ct).ConfigureAwait(false);
            var result = await VerifyCoreAsync(request, topology, declared, ct).ConfigureAwait(false);
            var (direct, directFindings) = await VerifyDirectAsync(request, topology, ct).ConfigureAwait(false);
            string[] findings = [.. result.Findings, .. directFindings];
            return direct is not null && findings.Length == 0
                ? new CustomerOwnerTeamsVerification.Passed(result.Teams, result.Roles, direct)
                : new CustomerOwnerTeamsVerification.Drifted(findings);
        }
        catch (RefusalException refusal)
        {
            return new CustomerOwnerTeamsVerification.Drifted([$"[{refusal.Code}] {refusal.Diagnostic}"]);
        }
    }

    private sealed record VerifyResult(
        IReadOnlyList<string> Findings,
        IReadOnlyList<CustomerOwnerTeamState> Teams,
        IReadOnlyList<CustomerUserRoleState> Roles,
        IReadOnlyList<string> Notes);

    /// <summary>The org setting (read again) and every declared team's and role's drift. Throws <see cref="RefusalException"/>.</summary>
    private async Task<VerifyResult> VerifyCoreAsync(CustomerOwnerTeamsRequest request, Topology topology, IReadOnlyList<Declared> declared, CancellationToken ct)
    {
        var findings = new List<string>();
        var teams = new List<CustomerOwnerTeamState>();
        var roles = new List<CustomerUserRoleState>();
        var notes = new List<string>();

        if (request.RoleSet.UserDefinitions.Count > 0)
        {
            var org = await _dataverse.ReadOrganizationSettingsAsync(request.Target, ct).ConfigureAwait(false);
            var value = ReadOrgSettingValue(org);
            if (!string.Equals(value, "true", StringComparison.OrdinalIgnoreCase))
            {
                findings.Add($"ORG SETTING: {CustomerOwnerRoleSet.CrossUnitOrgSetting} reads {(value is null ? "absent (off)" : $"'{value}'")}, expected true.");
            }
        }

        foreach (var d in declared.Where(x => !x.Definition.IsAssignedToUsers))
        {
            var s = await ReadTeamStateAsync(request.Target, d, topology, ct).ConfigureAwait(false);
            var drift = TeamDrift(d, s, topology);
            findings.AddRange(drift.Select(f => f.Text));
            if (drift.Count == 0)
            {
                teams.Add(new CustomerOwnerTeamState(d.Definition.File, d.Definition.TeamName!, d.Definition.RoleName,
                    s.Team!.Id, s.Role!.Id, s.Copy!.Id, s.Held.Count));
            }

            // Information only: the other customer top units that do not have the team yet (each is set up by its own run).
            foreach (var unit in topology.CustomerTops.Where(u => u.Id != topology.Customer.Id).OrderBy(u => u.Name, StringComparer.Ordinal))
            {
                if (!s.AllTeams.Any(x => x.BusinessUnitId == unit.Id && x.TeamType == OwnerTeamType && !x.IsDefault))
                {
                    notes.Add($"customer top unit '{unit.Name}' ({unit.Id}) has no '{d.Definition.TeamName}' team (not this run's unit; not a failure).");
                }
            }
        }

        foreach (var d in declared.Where(x => x.Definition.IsAssignedToUsers))
        {
            var s = await ReadRoleStateAsync(request.Target, d, topology, ct).ConfigureAwait(false);
            var drift = RoleDrift(d, s, topology);
            findings.AddRange(drift.Select(f => f.Text));
            if (drift.Count == 0)
            {
                roles.Add(new CustomerUserRoleState(d.Definition.File, d.Definition.RoleName, s.Role!.Id, s.Copy!.RoleId,
                    s.Held.Count, s.Holders.Count));
            }

            // Another customer top unit's copy, held by users homed in THAT unit's subtree: that unit's own run checks them.
            foreach (var g in s.UserHolders
                         .Where(u => topology.PlaceOf(u.CopyUnit) == CopyPlace.OtherTop && u.Home is { } home && topology.SubtreeOf(u.CopyUnit).Contains(home))
                         .GroupBy(u => u.CopyUnit))
            {
                notes.Add($"{g.Count()} user(s) hold the '{topology.UnitName(g.Key)}' copy of '{d.Definition.RoleName}', homed in that unit " +
                    "or below (another customer top unit; that unit's own run checks them, not a failure here).");
            }
        }
        return new VerifyResult(findings, teams, roles, notes);
    }

    // ------------------------------------------------------------------ reads

    private async Task<Topology> ReadTopologyAsync(CustomerOwnerTeamsRequest request, CancellationToken ct)
    {
        var t = request.Target;
        var dv = _dataverse;

        // The organization first: the org-setting write compares its fresh read with THIS one.
        var org = await dv.ReadOrganizationSettingsAsync(t, ct).ConfigureAwait(false);

        var units = await dv.ListBusinessUnitsAsync(t, ct).ConfigureAwait(false);
        var roots = units.Where(u => u.ParentId is null).ToArray();
        if (roots.Length != 1)
        {
            throw new RefusalException(FailureClass.Resumable, CustomerOwnerTeamsRejectionCodes.RootBusinessUnitUnresolved,
                $"Expected exactly one root business unit; found {roots.Length}.");
        }
        var root = roots[0];

        // FAIL CLOSED (R4b-4): the Secure Record unit exists by this step (H7b), so a name that matches no unit is a wrong
        // name and would let the Secure Record unit pass as a customer unit. Dataverse's own `name eq` decides; ids compared.
        var secureUnits = await dv.FindAllBusinessUnitsByNameAsync(t, request.SecureBusinessUnitName, ct).ConfigureAwait(false);
        if (secureUnits.Count == 0)
        {
            throw new RefusalException(FailureClass.Resumable, CustomerOwnerTeamsRejectionCodes.SecureBusinessUnitUnresolved,
                $"No business unit is named '{request.SecureBusinessUnitName}'. The Secure Record unit exists by this step " +
                "(H7b creates it); check H7b's output.");
        }
        if (secureUnits.Count > 1)
        {
            throw new RefusalException(FailureClass.Resumable, CustomerOwnerTeamsRejectionCodes.SecureBusinessUnitUnresolved,
                $"More than one business unit is named '{request.SecureBusinessUnitName}'; the Secure Record unit cannot be told apart.");
        }
        var secureId = secureUnits[0].Id;

        // Task 269: the ontology writer's unit (H10 creates it, a direct child of the root holding the writer alone) is never
        // a customer unit. Found by Dataverse's own `name eq` filter (scripts/common/OntologyWriterUnit.ps1: two units of that
        // name refuse) AND by the id H10 recorded (H7b S24's): two answers that disagree refuse. Neither = H10 has not made it.
        var writerName = SecureRecordSetupProcedure.OntologyWriterBusinessUnitName;
        var writerUnits = await dv.FindAllBusinessUnitsByNameAsync(t, writerName, ct).ConfigureAwait(false);
        if (writerUnits.Count > 1)
        {
            throw new RefusalException(FailureClass.Resumable, CustomerOwnerTeamsRejectionCodes.WriterBusinessUnitAmbiguous,
                $"Found {writerUnits.Count} business units named '{writerName}' ({Ids(writerUnits.Select(u => u.Id))}). Exactly one " +
                "may exist: it holds the ontology writer alone. Resolve the duplicate by hand.");
        }
        Guid? writerId = writerUnits.Count == 1 ? writerUnits[0].Id : null;
        if (request.OntologyWriterBusinessUnitId != Guid.Empty)
        {
            if (writerId is null && !units.Any(u => u.Id == request.OntologyWriterBusinessUnitId))
            {
                throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.WriterBusinessUnitMismatch,
                    $"The ontology writer's business unit {request.OntologyWriterBusinessUnitId} (recorded by H10) does not exist, and " +
                    $"no unit is named '{writerName}'. Find out what removed it (an owner decision).");
            }
            if (writerId is { } named && named != request.OntologyWriterBusinessUnitId)
            {
                throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.WriterBusinessUnitMismatch,
                    $"The business unit named '{writerName}' ({named}) is not the ontology writer's unit H10 recorded " +
                    $"({request.OntologyWriterBusinessUnitId}). Which one is the writer's is not guessable (an owner decision).");
            }
            writerId = request.OntologyWriterBusinessUnitId;
        }
        // A Secure Record name that matches the writer's unit is a wrong name: the real Secure Record unit would then pass as
        // a customer top unit (task 269 review K1).
        if (writerId is { } w && secureId == w)
        {
            throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.SecureBusinessUnitIsWriterUnit,
                $"Refused: the Secure Record unit's name '{request.SecureBusinessUnitName}' names the ontology writer's business unit " +
                $"('{writerName}', task 267), not the Secure Record unit. The SecureRecord:BusinessUnitName is misconfigured.");
        }

        var found = units.Where(u => u.Id == request.CustomerBusinessUnitId).ToArray();
        if (found.Length != 1)
        {
            throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.CustomerBusinessUnitMissing,
                $"Expected exactly one business unit id {request.CustomerBusinessUnitId} (H10's customer unit); found {found.Length}. " +
                "Find out what removed it (an owner decision).");
        }
        var customer = found[0];
        if (customer.Id == root.Id)
        {
            throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.CustomerBusinessUnitIsRoot,
                $"Refused: business unit id {customer.Id} is the ROOT business unit. The root holds only Spaarke product data; " +
                "customer records go to the customer's own top unit (owner round 136).");
        }
        if (customer.Id == secureId)
        {
            throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.CustomerBusinessUnitIsSecure,
                $"Refused: business unit id {customer.Id} is the Secure Record business unit, never a customer unit.");
        }
        if (writerId is { } writer && customer.Id == writer)
        {
            throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.CustomerBusinessUnitIsWriterUnit,
                $"Refused: business unit id {customer.Id} is the ontology writer's business unit ('{writerName}', task 267), never a customer unit.");
        }
        if (customer.ParentId != root.Id)
        {
            throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.CustomerBusinessUnitWrongParent,
                $"Refused: business unit '{customer.Name}' ({customer.Id}) is not a direct child of the root (its parent is " +
                $"{customer.ParentId?.ToString() ?? "(none)"}). The teams live in the customer's TOP unit; the BFF walks up to it " +
                "from any unit below. Re-parenting a unit is an owner decision.");
        }

        // Every customer top unit: a direct child of the root that is neither the Secure Record unit nor the writer's.
        var tops = units.Where(u => u.ParentId == root.Id && u.Id != secureId && u.Id != writerId).ToList();

        // 089d: the units no declared team may sit in: the root, Secure Record and every unit below it, and (task 269) the
        // writer's unit and every unit below it. forbiddenOrigin maps each unit in or below either one to that unit's id.
        var forbiddenLabel = new Dictionary<Guid, string> { [secureId] = "the Secure Record business unit" };
        var forbiddenUnits = new Dictionary<Guid, string> { [root.Id] = "the ROOT business unit", [secureId] = forbiddenLabel[secureId] };
        var forbiddenOrigin = new Dictionary<Guid, Guid> { [secureId] = secureId };
        if (writerId is { } writerUnitId)
        {
            forbiddenLabel[writerUnitId] = $"the ontology writer's business unit '{writerName}'";
            forbiddenUnits[writerUnitId] = forbiddenLabel[writerUnitId];
            forbiddenOrigin[writerUnitId] = writerUnitId;
        }
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var u in units)
            {
                if (!forbiddenUnits.ContainsKey(u.Id) && u.ParentId is { } parent && forbiddenOrigin.TryGetValue(parent, out var origin))
                {
                    forbiddenOrigin[u.Id] = origin;
                    forbiddenUnits[u.Id] = $"'{u.Name}', below {forbiddenLabel[origin]}";
                    grew = true;
                }
            }
        }

        // 089d R pass-2 K1: the tree must be the shape the isolation rests on (D-123), before any write.
        var customerSubtree = Subtree(units, customer.Id);
        var misplaced = customerSubtree.Where(forbiddenUnits.ContainsKey).ToArray();
        if (misplaced.Length > 0)
        {
            throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.TopologyMisplaced,
                $"The business-unit tree is not the expected shape: {string.Join("; ", misplaced.Select(m => forbiddenUnits[m]))} sits " +
                $"inside the subtree of {customer.Name} ({customer.Id}). Secure Record must be a direct child of the root and outside " +
                "every customer subtree (D-123), as must the ontology writer's unit (task 267).");
        }

        // The org setting (089d option R): read always when a role is assigned to users. XML that does not parse fails closed.
        string? orgSettingValue = null;
        if (request.RoleSet.UserDefinitions.Count > 0)
        {
            orgSettingValue = ReadOrgSettingValue(org);
        }

        // Task 198 Q4: the Direct-message unit is never a customer unit. Its ids come from ONE read Dataverse filters by name.
        var directIds = (await dv.FindAllBusinessUnitsByNameAsync(t, request.DirectMessageBusinessUnitName, ct).ConfigureAwait(false))
            .Select(u => u.Id).ToHashSet();
        if (directIds.Contains(customer.Id))
        {
            throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.CustomerBusinessUnitIsDirectUnit,
                $"Refused: business unit '{customer.Name}' ({customer.Id}) is the Direct-message business unit " +
                $"('{request.DirectMessageBusinessUnitName}'), never a customer unit.");
        }
        tops.RemoveAll(u => directIds.Contains(u.Id));

        // R6: the unit is also told by what it holds: a team with the Direct-message owner role. The role is found in the root
        // by Dataverse's own `name eq` filter (ids only); then every copy of it (parentrootroleid) and the teams holding the
        // root role or a copy. No role is matched by name in code. A Direct role that does not exist yet refuses nothing.
        var directRoleName = request.RoleSet.DirectMessageOwnerRoleName;
        var directTemplates = (await dv.FindRoleCopiesAsync(t, directRoleName, ct).ConfigureAwait(false))
            .Where(r => r.BusinessUnitId == root.Id).Select(r => r.Id).Distinct().ToArray();
        var directRoleUnits = new HashSet<Guid>();
        foreach (var templateId in directTemplates)
        {
            var copies = await dv.ListRoleCopiesAsync(t, templateId, ct).ConfigureAwait(false);
            foreach (var roleId in new[] { templateId }.Concat(copies.Select(c => c.Id)).Distinct())
            {
                foreach (var team in await dv.ListRoleTeamsAsync(t, roleId, ct).ConfigureAwait(false))
                {
                    directRoleUnits.Add(team.BusinessUnitId);
                }
            }
        }
        if (directRoleUnits.Contains(customer.Id))
        {
            throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.CustomerBusinessUnitIsDirectUnit,
                $"Refused: business unit '{customer.Name}' ({customer.Id}) holds a team with the Direct-message owner role " +
                $"('{directRoleName}', found by role id), so it is the Direct-message business unit, never a customer unit.");
        }
        tops.RemoveAll(u => directRoleUnits.Contains(u.Id));

        return new Topology(org, units, root, secureId, writerId, customer, tops, forbiddenUnits, forbiddenOrigin,
            customerSubtree, orgSettingValue);
    }

    /// <summary>The org setting's value; XML that does not parse refuses (fail closed).</summary>
    private static string? ReadOrgSettingValue(SecureSetupOrganizationSettings org)
    {
        try
        {
            return GetOrgSettingValue(org.OrgDbOrgSettings, CustomerOwnerRoleSet.CrossUnitOrgSetting);
        }
        catch (XmlException ex)
        {
            throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.OrgSettingUnreadable,
                $"organization '{org.Name}' ({org.OrganizationId}).orgdborgsettings does not parse ({ex.Message}); the org setting " +
                "cannot be read. An owner must look at it.");
        }
    }

    private async Task<List<Declared>> ReadDeclaredAsync(CustomerOwnerTeamsRequest request, CancellationToken ct)
    {
        var declared = new List<Declared>();
        foreach (var def in request.RoleSet.Definitions)
        {
            declared.Add(await ReadDeclaredAsync(request.Target, def, ct).ConfigureAwait(false));
        }
        return declared;
    }

    /// <summary>Each table's Read privilege, from METADATA: exactly one, named ordinally as the file names it.</summary>
    private async Task<Declared> ReadDeclaredAsync(SecureRecordSetupTarget t, CustomerOwnerRoleDefinition def, CancellationToken ct)
    {
        var wanted = new List<(string, SecureSetupPrivilege)>();
        foreach (var table in def.Tables)
        {
            var privileges = await _dataverse.GetReadPrivilegesAsync(t, table.LogicalName, ct).ConfigureAwait(false);
            if (privileges.Count != 1)
            {
                throw new RefusalException(FailureClass.Resumable, CustomerOwnerTeamsRejectionCodes.PrivilegeNameMismatch,
                    $"Table '{table.LogicalName}' ({def.File}): expected one Read privilege in metadata, found {privileges.Count}. " +
                    "Is the package imported (H6)?");
            }
            if (!string.Equals(privileges[0].Name, table.PrivilegeName, StringComparison.Ordinal))
            {
                throw new RefusalException(FailureClass.Resumable, CustomerOwnerTeamsRejectionCodes.PrivilegeNameMismatch,
                    $"Table '{table.LogicalName}' ({def.File}): metadata names its Read privilege '{privileges[0].Name}', the " +
                    $"config says '{table.PrivilegeName}'. Fix the config (casing follows the schema name).");
            }
            wanted.Add((table.LogicalName, privileges[0]));
        }
        return new Declared(def, wanted);
    }

    private async Task<SecureSetupRole?> ReadRootRoleAsync(SecureRecordSetupTarget t, CustomerOwnerRoleDefinition def, Topology topology, CancellationToken ct)
    {
        var roles = await _dataverse.FindRolesAsync(t, def.RoleName, topology.Root.Id, ct).ConfigureAwait(false);
        if (roles.Count > 1)
        {
            throw new RefusalException(FailureClass.Resumable, CustomerOwnerTeamsRejectionCodes.RoleAmbiguous,
                $"Expected at most one role named '{def.RoleName}' in the root business unit; found {roles.Count} " +
                $"({Ids(roles.Select(r => r.Id))}).");
        }
        return roles.SingleOrDefault();
    }

    private async Task<TeamState> ReadTeamStateAsync(SecureRecordSetupTarget t, Declared d, Topology topology, CancellationToken ct)
    {
        var dv = _dataverse;
        var def = d.Definition;

        // Every team of this name, wherever it is: the customer unit's is checked; the others decide which assignments are allowed.
        var allTeams = await dv.FindTeamsByNameAsync(t, def.TeamName!, ct).ConfigureAwait(false);
        var inUnit = allTeams.Where(x => x.BusinessUnitId == topology.Customer.Id).ToArray();
        if (inUnit.Length > 1)
        {
            throw new RefusalException(FailureClass.QuarantineRequired, CustomerOwnerTeamsRejectionCodes.TeamAmbiguous,
                $"Expected at most one team named '{def.TeamName}' in '{topology.Customer.Name}'; found {inUnit.Length} " +
                $"({Ids(inUnit.Select(x => x.Id))}). Resolve it by hand (owner decision).");
        }
        var team = inUnit.SingleOrDefault();
        IReadOnlyList<Guid> members = [];
        IReadOnlyList<SecureSetupRole> teamRoles = [];
        if (team is not null)
        {
            members = await dv.ListTeamMembersAsync(t, team.Id, NamedPrincipalLimit, ct).ConfigureAwait(false);
            teamRoles = await dv.ListTeamRolesAsync(t, team.Id, ct).ConfigureAwait(false);
        }

        var role = await ReadRootRoleAsync(t, def, topology, ct).ConfigureAwait(false);
        IReadOnlyList<SecureSetupRole> copies = [];
        SecureSetupRole? copy = null;
        var assigned = new List<Assignment>();
        IReadOnlyList<SecureSetupHeldPrivilege> held = [];
        if (role is not null)
        {
            // A role created in the root business unit is copied into every child unit; a team holds its own unit's copy.
            // Every copy's assignments count.
            copies = await dv.ListRoleCopiesAsync(t, role.Id, ct).ConfigureAwait(false);
            copy = copies.FirstOrDefault(c => c.BusinessUnitId == topology.Customer.Id && c.Id != role.Id);
            foreach (var id in new[] { role.Id }.Concat(copies.Select(c => c.Id).Where(c => c != role.Id)).Distinct())
            {
                foreach (var teamId in await dv.ListRoleTeamHoldersAsync(t, id, ct).ConfigureAwait(false))
                {
                    assigned.Add(new Assignment(true, teamId, id));
                }
                foreach (var userId in await dv.ListRoleUserHoldersAsync(t, id, ct).ConfigureAwait(false))
                {
                    assigned.Add(new Assignment(false, userId, id));
                }
            }
            held = await dv.GetRolePrivilegesAsync(t, role.Id, ct).ConfigureAwait(false);
        }

        return new TeamState(allTeams, team, members, teamRoles, role, copies, copy, assigned, held);
    }

    /// <summary>The script's Get-RoleState: the directly assigned role, every copy's holders, and each holder's marker.</summary>
    private async Task<RoleState> ReadRoleStateAsync(SecureRecordSetupTarget t, Declared d, Topology topology, CancellationToken ct)
    {
        var dv = _dataverse;
        var def = d.Definition;
        var role = await ReadRootRoleAsync(t, def, topology, ct).ConfigureAwait(false);
        if (role is null)
        {
            return new RoleState(null, [], null, [], [], [], [], []);
        }

        // The root role and every copy (the query names the root by id, so its isinherited is the root row's own).
        var copies = (await dv.ListRoleInheritanceAsync(t, role.Id, ct).ConfigureAwait(false)).ToList();
        if (!copies.Any(c => c.RoleId == role.Id))
        {
            // Not returned: its isinherited is unknown (null), which is drift — never read as 0.
            copies.Insert(0, new SecureSetupRoleInheritance(role.Id, topology.Root.Id, null));
        }
        var copy = copies.FirstOrDefault(c => c.BusinessUnitId == topology.Customer.Id && c.RoleId != role.Id);

        // Every copy's holders: a team holding ANY copy is drift, and so is a user holding a copy outside a customer top unit.
        var teamHolders = new List<TeamHolder>();
        var userHolders = new List<UserHolder>();
        foreach (var c in copies)
        {
            foreach (var team in await dv.ListRoleTeamsAsync(t, c.RoleId, ct).ConfigureAwait(false))
            {
                teamHolders.Add(new TeamHolder(team.Id, team.Name, c.RoleId, c.BusinessUnitId));
            }
            foreach (var user in await dv.ListRoleUserHomesAsync(t, c.RoleId, ct).ConfigureAwait(false))
            {
                userHolders.Add(new UserHolder(user.UserId, user.HomeBusinessUnitId, c.RoleId, c.BusinessUnitId));
            }
        }
        var holders = userHolders.Where(u => topology.PlaceOf(u.CopyUnit) == CopyPlace.This).ToArray();

        // Each holder of THIS unit's copy must hold the holderPrivilege (the billing-admin marker) through its own roles or teams.
        var without = new List<UserHolder>();
        foreach (var h in holders)
        {
            var names = await dv.GetUserPrivilegeNamesAsync(t, h.UserId, ct).ConfigureAwait(false);
            if (!names.Contains(def.HolderPrivilege!, StringComparer.OrdinalIgnoreCase))
            {
                without.Add(h);
            }
        }
        var held = await dv.GetRolePrivilegesAsync(t, role.Id, ct).ConfigureAwait(false);
        return new RoleState(role, copies, copy, teamHolders, userHolders, holders, without, held);
    }

    // ------------------------------------------------------------------ drift (the script's Get-Drift / Get-RoleDrift)

    private static IReadOnlyList<Finding> TeamDrift(Declared d, TeamState s, Topology topology)
    {
        var def = d.Definition;
        var customerName = topology.Customer.Name;
        var r = new List<Finding>();

        // 089d: a team of this name in the root, Secure Record or the writer's unit (or below either) is drift wherever this
        // run's unit is.
        foreach (var misplaced in s.AllTeams.Where(x => topology.ForbiddenUnits.ContainsKey(x.BusinessUnitId)))
        {
            r.Add(new(DriftKind.TeamPlace,
                $"TEAM PLACE: a team named '{def.TeamName}' ({misplaced.Id}) sits in {topology.ForbiddenUnits[misplaced.BusinessUnitId]}; " +
                "declared teams live only in a customer's top unit."));
        }

        if (s.Team is null)
        {
            r.Add(new(DriftKind.TeamMissing, $"TEAM MISSING: no team named '{def.TeamName}' in {customerName}."));
        }
        else
        {
            if (s.Team.TeamType != OwnerTeamType)
            {
                r.Add(new(DriftKind.TeamType, $"TEAM TYPE: '{def.TeamName}' is teamtype {s.Team.TeamType}, expected 0 (Owner)."));
            }
            if (s.Team.IsDefault)
            {
                r.Add(new(DriftKind.TeamDefault, $"TEAM DEFAULT: '{def.TeamName}' is a business unit's default team."));
            }
            if (s.Members.Count > 0)
            {
                r.Add(new(DriftKind.TeamMembers,
                    $"TEAM MEMBERS: '{def.TeamName}' has {s.Members.Count}{(s.Members.Count >= NamedPrincipalLimit ? "+" : string.Empty)} " +
                    $"member(s) ({Ids(s.Members)}); it must have none."));
            }
            var roleIds = new HashSet<Guid>(s.Copies.Select(c => c.Id));
            if (s.Role is not null)
            {
                roleIds.Add(s.Role.Id);
            }
            foreach (var other in s.TeamRoles.Where(x => !roleIds.Contains(x.Id)))
            {
                r.Add(new(DriftKind.TeamRole, $"TEAM ROLE: '{def.TeamName}' holds another role '{other.Name}' ({other.Id})."));
            }
        }

        if (s.Role is null)
        {
            r.Add(new(DriftKind.RoleMissing, $"ROLE MISSING: no role named '{def.RoleName}' in the root business unit."));
            return r;
        }

        if (s.Copy is null)
        {
            r.Add(new(DriftKind.RoleCopyMissing, $"ROLE COPY MISSING: '{def.RoleName}' has no copy in {customerName}."));
        }

        // Allowed: a team of this name, an Owner non-default team in a customer top unit, holding THAT unit's copy.
        var copyByUnit = new Dictionary<Guid, Guid>();
        foreach (var c in s.Copies)
        {
            copyByUnit.TryAdd(c.BusinessUnitId, c.Id);
        }
        var tops = topology.CustomerTops.Select(u => u.Id).ToHashSet();
        var allowed = s.AllTeams
            .Where(x => x.TeamType == OwnerTeamType && !x.IsDefault && tops.Contains(x.BusinessUnitId)
                        && copyByUnit.ContainsKey(x.BusinessUnitId))
            .Select(x => (x.Id, copyByUnit[x.BusinessUnitId]))
            .ToHashSet();
        foreach (var a in s.Assigned.Where(a => !(a.IsTeam && allowed.Contains((a.PrincipalId, a.RoleId)))))
        {
            r.Add(new(DriftKind.RoleAssignedElsewhere,
                $"ROLE ASSIGNED ELSEWHERE: '{def.RoleName}' ({a.RoleId}) is assigned to {(a.IsTeam ? "team" : "user")} {a.PrincipalId}."));
        }
        if (s.Team is not null && s.Copy is not null
            && !s.Assigned.Any(a => a.IsTeam && a.PrincipalId == s.Team.Id && a.RoleId == s.Copy.Id))
        {
            r.Add(new(DriftKind.RoleNotAssigned,
                $"ROLE NOT ASSIGNED: the {customerName} copy of '{def.RoleName}' is not assigned to '{def.TeamName}'."));
        }

        PrivilegeDrift(d, s.Held, r);
        return r;
    }

    private static IReadOnlyList<Finding> RoleDrift(Declared d, RoleState s, Topology topology)
    {
        var def = d.Definition;
        var customerName = topology.Customer.Name;
        var r = new List<Finding>();
        if (s.Role is null)
        {
            r.Add(new(DriftKind.RoleMissing, $"ROLE MISSING: no role named '{def.RoleName}' in the root business unit."));
            return r;
        }

        // The root role's value is the role's; a copy is named only when it differs from a root role that is right.
        if (s.RootInherited != TeamPrivilegesOnly)
        {
            r.Add(new(DriftKind.RoleInherited,
                $"ROLE INHERITED: '{def.RoleName}' ({s.Role.Id}) has isinherited '{s.RootInherited}', expected 0 (Team privileges only)."));
        }
        else
        {
            foreach (var c in s.Copies.Where(c => c.IsInherited != TeamPrivilegesOnly))
            {
                r.Add(new(DriftKind.RoleInherited,
                    $"ROLE INHERITED: the '{topology.UnitName(c.BusinessUnitId)}' copy of '{def.RoleName}' ({c.RoleId}) has isinherited " +
                    $"'{c.IsInherited}', expected 0 (Team privileges only)."));
            }
        }
        if (s.Copy is null)
        {
            r.Add(new(DriftKind.RoleCopyMissing, $"ROLE COPY MISSING: '{def.RoleName}' has no copy in {customerName}."));
        }
        foreach (var team in s.TeamHolders)
        {
            r.Add(new(DriftKind.RoleHeldByTeam,
                $"ROLE HELD BY TEAM: team '{team.Name}' ({team.TeamId}) holds the '{topology.UnitName(team.CopyUnit)}' copy of " +
                $"'{def.RoleName}' ({team.RoleId}); no team may hold it."));
        }
        foreach (var u in s.UserHolders)
        {
            var copyName = topology.UnitName(u.CopyUnit);
            switch (topology.PlaceOf(u.CopyUnit))
            {
                case CopyPlace.Root:
                    r.Add(new(DriftKind.RoleAssignedElsewhere,
                        $"ROLE ASSIGNED ELSEWHERE: user {u.UserId} holds the ROOT copy of '{def.RoleName}' ({u.RoleId}); Deep from the root " +
                        "reaches Secure Record. The root copy is assigned to nobody."));
                    break;
                case CopyPlace.Secure:
                    r.Add(new(DriftKind.RoleAssignedElsewhere,
                        $"ROLE ASSIGNED ELSEWHERE: user {u.UserId} holds the '{copyName}' copy of '{def.RoleName}' ({u.RoleId}), in or below Secure Record."));
                    break;
                case CopyPlace.Writer:
                    r.Add(new(DriftKind.RoleAssignedElsewhere,
                        $"ROLE ASSIGNED ELSEWHERE: user {u.UserId} holds the '{copyName}' copy of '{def.RoleName}' ({u.RoleId}), in or below " +
                        "the ontology writer's business unit (task 267), never a customer unit."));
                    break;
                case CopyPlace.Below:
                    r.Add(new(DriftKind.RoleAssignedElsewhere,
                        $"ROLE ASSIGNED ELSEWHERE: user {u.UserId} holds the '{copyName}' copy of '{def.RoleName}' ({u.RoleId}), a unit below a " +
                        "customer top unit; it reaches nothing above that unit. Assign the customer top unit's copy."));
                    break;
                case CopyPlace.OtherTop:
                    // Another customer's copy is that customer's to check, but a holder homed outside THAT unit's subtree (for
                    // example one of this customer's users) reads that customer's rules: drift here too.
                    if (u.Home is not { } home || !topology.SubtreeOf(u.CopyUnit).Contains(home))
                    {
                        r.Add(new(DriftKind.HolderUnit,
                            $"HOLDER UNIT: user {u.UserId} holds the '{copyName}' copy of '{def.RoleName}' ({u.RoleId}), another customer top " +
                            $"unit's, but is homed in '{topology.UnitName(u.Home)}' ({u.Home}), outside that unit and the units below it."));
                    }
                    break;
            }
        }
        foreach (var h in s.HoldersWithout)
        {
            r.Add(new(DriftKind.HolderPrivilege,
                $"HOLDER PRIVILEGE: '{def.RoleName}' holder {h.UserId} does not hold {def.HolderPrivilege}; only billing admins may hold it."));
        }
        // A holder homed outside this customer's units (another customer's unit, the root, Secure Record) would read this
        // customer's rules.
        foreach (var h in s.Holders.Where(h => h.Home is not { } home || !topology.CustomerSubtree.Contains(home)))
        {
            r.Add(new(DriftKind.HolderUnit,
                $"HOLDER UNIT: '{def.RoleName}' holder {h.UserId} is homed in '{topology.UnitName(h.Home)}' ({h.Home}), outside " +
                $"{customerName} and the units below it."));
        }
        PrivilegeDrift(d, s.Held, r);
        return r;
    }

    private static string OwnerDecisionCode(DriftKind kind) => kind switch
    {
        DriftKind.TeamPlace => CustomerOwnerTeamsRejectionCodes.TeamMisplaced,
        DriftKind.TeamMembers => CustomerOwnerTeamsRejectionCodes.TeamHasMembers,
        DriftKind.TeamType or DriftKind.TeamDefault => CustomerOwnerTeamsRejectionCodes.TeamNotOwnerTeam,
        DriftKind.TeamRole => CustomerOwnerTeamsRejectionCodes.TeamHasOtherRole,
        DriftKind.RoleHeldByTeam => CustomerOwnerTeamsRejectionCodes.RoleHeldByTeam,
        DriftKind.HolderPrivilege => CustomerOwnerTeamsRejectionCodes.HolderPrivilegeMissing,
        DriftKind.HolderUnit => CustomerOwnerTeamsRejectionCodes.HolderUnitOutside,
        _ => CustomerOwnerTeamsRejectionCodes.RoleAssignedElsewhere,
    };

    internal static string TeamDescription(CustomerOwnerRoleDefinition def) =>
        $"Memberless owner team for the tables of config/{def.File} in this customer business unit. MUST NEVER have a member " +
        "or any other role. Created by provisioning (H7c).";

    internal static string RoleDescription(CustomerOwnerRoleDefinition def) =>
        $"Read at Basic on the tables of config/{def.File} only, so each customer unit's memberless {def.TeamName} team can own " +
        "their rows. Its copies are assigned to those teams only. MUST NOT be granted to any user or any other team. Created " +
        "by provisioning (H7c).";

    internal static string UserRoleDescription(CustomerOwnerRoleDefinition def) =>
        $"Read at {def.Depth} on the tables of config/{def.File} only. Assigned DIRECTLY to billing admins, and only the copy in " +
        "each customer's top business unit (scripts/Set-CustomerOwnerTeams.ps1 -AssignBillingRuleReader). MUST NOT be assigned " +
        "to any team, and its root copy to nobody. Created by provisioning (H7c).";

    /// <summary>One unit's subtree (the unit and every unit below it), from the units already read.</summary>
    private static HashSet<Guid> Subtree(IReadOnlyList<SecureSetupBusinessUnit> units, Guid topUnitId)
    {
        var tree = new HashSet<Guid> { topUnitId };
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var u in units)
            {
                if (!tree.Contains(u.Id) && u.ParentId is { } parent && tree.Contains(parent))
                {
                    tree.Add(u.Id);
                    grew = true;
                }
            }
        }
        return tree;
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string Ids(IEnumerable<Guid> ids)
    {
        var list = ids.ToArray();
        var shown = string.Join(", ", list.Take(NamedPrincipalLimit));
        return list.Length > NamedPrincipalLimit ? $"{shown}, +{list.Length - NamedPrincipalLimit} more" : shown;
    }
}
