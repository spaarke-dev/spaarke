// -----------------------------------------------------------------------------
// ProductContentOwnerTeamSetup.cs
//
// H7b S31 (spaarke-rules-engine-r1 Q-700-1, owner 2026-12-10; uac-r2 conditions 1-8 of the same date) — the memberless Owner
// team "Spaarke Product Content Owners" in the ROOT business unit and its "Product Content Owner" role (Read at Basic on the
// tables of the embedded config/product-content-owner-role.json, nothing else). The BFF's rules release importer owns every
// Official release row (sprk_ruleset) and its bundle (sprk_storedfile) to that team and refuses the import while it is missing
// or wrong (rules.release.owner_unresolved / record_owner_product_content_team_unresolved). Ported from
// scripts/rules/Deploy-RulesProductContentOwnerTeam.ps1 (its refusals, its read-backs, its order); once per environment.
//
// WHAT IT CREATES, AND ONLY WHEN MISSING, IN THIS ORDER (each step is a read, then a write only when needed):
//   1. the team: Owner (teamtype 0), not default, in the root — then IMMEDIATELY its members are read and removed (the
//      platform adds the creator) and read again; a member left stops the step before any role is associated;
//   2. the role, in the root (Dataverse copies it into every child unit) — then everything outside the file comes off;
//   3. each declared Read privilege at Basic (AddPrivilegesRole) — then, again, everything outside the file comes off
//      (AddPrivilegesRole re-injects the SharePoint four; setup guide 5.4);
//   4. LAST: the root role on the team (teamroles_association). In SecureRecordSetupProcedure this is the last write of H7b.
// A role that still holds a privilege outside the file after step 3 is never associated.
//
// NEVER: strip a member, a privilege or a holder from a team or role that was already there (condition 4) — it refuses.
// WRONG SHAPES REFUSE BEFORE ANY WRITE (the script's exit 2 list): TEAM PLACE, TEAM DUPLICATE, TEAM TYPE / DEFAULT, TEAM
// MEMBERS, TEAM ROLE, ROLE DUPLICATE, ROLE HELD BY USER / OTHER TEAM (root role and every _parentrootroleid_value copy),
// PRIVILEGE OUTSIDE THE FILE, and PRIVILEGE DEPTH (the script re-adds a declared privilege at Basic; H7b refuses instead,
// condition 4). Ambiguity is Resumable; a wrong shape is QuarantineRequired.
// DEFERRED: a declared table without a Read privilege in metadata (a SpaarkeMaster that predates it) — nothing is read
// beyond metadata and nothing is written; H7b reports it in its gate evidence and succeeds. NOTE: sprk_ruleset and
// sprk_storedfile are also in config/secure-record-owner-role.json, so today S5 refuses (privilege_name_mismatch) a stamp
// without them before S31 runs; the deferral applies to a table only this file declares.
// PRIVACY: no text here names a systemuser id (members and user holders are counted, never listed); team and role ids are named.
//
// ROLLBACK (manual, owner-gated; there is no delete path here, by design — hand-off note "Rollback"):
//   1. take the role off the team (from here every rules release import is refused 409 rules.release.owner_unresolved);
//   2. delete the root role "Product Content Owner" (Dataverse removes its business-unit copies with it);
//   3. delete the team — Dataverse refuses while it owns rows: first reassign each sprk_ruleset / sprk_storedfile row with
//      _ownerid_value = the team to the administrator performing the rollback (a user in the root unit; never the root
//      default team or an application user), or delete withdrawn releases (bundle files first) with the owner's OK.
// -----------------------------------------------------------------------------

namespace Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;

/// <summary>One gap between the environment and the definition. <paramref name="Missing"/>: something H7b creates (never a refusal at the read).</summary>
internal sealed record ProductContentOwnerFinding(string Code, FailureClass Class, string Text, bool Missing = false);

/// <summary>The declared privileges resolved from metadata, or why the step is deferred (a declared table is not in metadata).</summary>
internal sealed record ProductContentOwnerWanted(IReadOnlyList<SecureSetupPrivilege> Privileges, string? DeferredBecause);

/// <summary>Why the step refuses.</summary>
internal sealed record ProductContentOwnerRefusal(FailureClass Class, string Code, string Diagnostic);

/// <summary>What the environment holds: the team and role found (null = none), their roles, privileges and copies, and every gap.</summary>
internal sealed record ProductContentOwnerShape(
    SecureSetupTypedTeam? Team,
    SecureSetupRole? Role,
    IReadOnlyList<SecureSetupRole> TeamRoles,
    IReadOnlyList<SecureSetupHeldPrivilege> Held,
    int RoleCopies,
    IReadOnlyList<ProductContentOwnerFinding> Findings);

/// <summary>The team and role after the writes (null on a dry run when they do not exist yet), or the refusal that stopped them.</summary>
internal sealed record ProductContentOwnerWritten(Guid? TeamId, Guid? RoleId, ProductContentOwnerRefusal? Refusal);

/// <summary>
/// H7b S31's result, for the gate evidence: <c>Configured</c> (the team and role verified) or <c>Deferred</c> (a declared table is
/// not in this environment's metadata; nothing was written).
/// </summary>
/// <param name="Status"><c>Configured</c> or <c>Deferred</c>.</param>
/// <param name="TeamId">The team (Configured).</param>
/// <param name="RoleId">The root role (Configured).</param>
/// <param name="RoleCopies">The business-unit copies of the root role, each verified held by nobody.</param>
/// <param name="Privileges">The privileges the role holds, at Basic (Configured).</param>
/// <param name="Detail">Why the step was deferred (Deferred).</param>
public sealed record ProductContentOwnerSetupResult(
    string Status, Guid? TeamId, Guid? RoleId, int RoleCopies, IReadOnlyList<string> Privileges, string? Detail);

/// <summary>H7b S31: reads, refuses, creates and verifies the product content owner team and role.</summary>
internal static class ProductContentOwnerTeamSetup
{
    /// <summary><see cref="ProductContentOwnerSetupResult.Status"/> when the team and role are verified.</summary>
    internal const string Configured = "Configured";

    /// <summary><see cref="ProductContentOwnerSetupResult.Status"/> when a declared table is not in metadata (nothing written).</summary>
    internal const string Deferred = "Deferred";

    /// <summary>How many members are read from a team (a just-created team has one: its creator).</summary>
    internal const int MemberReadLimit = 50;

    internal const string TeamDescription =
        "Memberless owner team in the root business unit: owns Spaarke's Official rules release rows " +
        "(config/product-content-owner-role.json). MUST NEVER have a member or any other role. Created by provisioning (H7b).";

    internal const string RoleDescription =
        "Read at Basic on the tables of config/product-content-owner-role.json only, so the memberless 'Spaarke Product Content " +
        "Owners' team can own Spaarke's Official rules release rows. Held by that team only. MUST NOT be granted to any user or " +
        "any other team. Created by provisioning (H7b).";

    /// <summary>The remedy for a role that holds a privilege outside the file — the hand-off note's 4-step recovery.</summary>
    internal const string InterruptedRunRemedy =
        "Nothing is taken off a role that was already there (condition 4). Recovery (hand-off note, 'Interrupted after the role " +
        "is created'): 1. read each PRIVILEGE OUTSIDE THE FILE / PRIVILEGE DEPTH above (or run " +
        "scripts/rules/Deploy-RulesProductContentOwnerTeam.ps1 -EnvironmentUrl <url> -Verify, read only); 2. in the ROOT business " +
        "unit, open the 'Product Content Owner' role (the root copy, not a child unit's) and set each listed privilege to None, " +
        "keeping the file's Read privileges at Basic (an administrator, owner OK); 3. resume the run: H7b adds a missing declared " +
        "privilege, strips what the platform re-injects and associates the role to the team; 4. confirm H7b's gate (or -Verify " +
        "exits 0).";

    /// <summary>The remedy for every other wrong shape.</summary>
    internal const string Remedy =
        "Nothing is repaired here: a member, a role assignment, a stray or duplicate team or role is an owner decision, settled " +
        "by an administrator by hand (scripts/rules/Deploy-RulesProductContentOwnerTeam.ps1 -EnvironmentUrl <url> -Verify names " +
        "each gap, read only). Then resume.";

    /// <summary>
    /// Condition 5: each declared table's Read privilege (PrivilegeType Read) from metadata, its name matched CASE-SENSITIVELY
    /// against the file. A table with no Read privilege in metadata defers the step (nothing else is read). Reads only.
    /// </summary>
    internal static async Task<(ProductContentOwnerWanted? Wanted, ProductContentOwnerRefusal? Refusal)> ResolveWantedAsync(
        ISecureRecordSetupDataverse dv, SecureRecordSetupTarget t, ProductContentOwnerRoleDefinition definition, CancellationToken ct)
    {
        var wanted = new List<SecureSetupPrivilege>();
        var absent = new List<string>();
        foreach (var table in definition.Tables)
        {
            var reads = await dv.GetReadPrivilegesAsync(t, table.LogicalName, ct).ConfigureAwait(false);
            if (reads.Count == 0)
            {
                absent.Add(table.LogicalName);
                continue;
            }
            if (reads.Count != 1)
            {
                return (null, Mismatch($"Table '{table.LogicalName}': expected one Read privilege in metadata, found {reads.Count}."));
            }
            if (!string.Equals(reads[0].Name, table.PrivilegeName, StringComparison.Ordinal))
            {
                return (null, Mismatch($"Table '{table.LogicalName}': metadata names its Read privilege '{reads[0].Name}', the file " +
                                       $"says '{table.PrivilegeName}' (matched case-sensitively; the casing follows the schema name)."));
            }
            wanted.Add(reads[0]);
        }

        if (absent.Count > 0)
        {
            return (new ProductContentOwnerWanted([], $"S31 deferred: [{string.Join(", ", absent)}] has no Read privilege in this " +
                "environment's metadata (the installed SpaarkeMaster predates it). No product content owner " +
                $"team or role was created or read. A run after the package that carries the table(s) (H6) creates '{definition.TeamName}'."), null);
        }
        return (new ProductContentOwnerWanted(wanted, null), null);

        static ProductContentOwnerRefusal Mismatch(string text) =>
            new(FailureClass.Resumable, SecureRecordSetupRejectionCodes.ProductContentPrivilegeNameMismatch,
                text + " config/product-content-owner-role.json and this environment's metadata disagree: correct the file (it is " +
                "the ONE list) or import the package that carries the table (H6), then resume.");
    }

    /// <summary>
    /// Conditions 2, 4 and 7: reads every team of the name (every unit, every type, every page), the team's members and roles, the
    /// role of the name in the root, its privileges, and who holds the root role and each business-unit copy; lists every gap.
    /// Reads only. Used before the writes (a gap that is not <see cref="ProductContentOwnerFinding.Missing"/> refuses) and after
    /// them (any gap refuses).
    /// </summary>
    internal static async Task<ProductContentOwnerShape> ReadShapeAsync(
        ISecureRecordSetupDataverse dv, SecureRecordSetupTarget t, ProductContentOwnerRoleDefinition definition,
        ProductContentOwnerWanted wanted, SecureSetupBusinessUnit root, CancellationToken ct)
    {
        var findings = new List<ProductContentOwnerFinding>();
        var teamName = definition.TeamName;
        var roleName = definition.RoleName;

        // The team: every team of the name, wherever it is. One in the root is the team; any other is drift.
        var teams = await dv.FindTeamsByNameAsync(t, teamName, ct).ConfigureAwait(false);
        foreach (var stray in teams.Where(x => x.BusinessUnitId != root.Id))
        {
            findings.Add(new(SecureRecordSetupRejectionCodes.ProductContentTeamMisplaced, FailureClass.QuarantineRequired,
                $"TEAM PLACE: a team named '{teamName}' ({stray.Id}) sits in business unit {stray.BusinessUnitId}, not the root " +
                $"{root.Id}; it is not moved or removed here"));
        }
        if (teams.Count > 1)
        {
            findings.Add(new(SecureRecordSetupRejectionCodes.ProductContentTeamAmbiguous, FailureClass.Resumable,
                $"TEAM DUPLICATE: {teams.Count} teams are named '{teamName}' ({Ids(teams.Select(x => x.Id))}); exactly one, in the " +
                "root, is allowed"));
        }
        var team = teams.Count == 1 && teams[0].BusinessUnitId == root.Id ? teams[0] : null;
        if (teams.Count == 0)
        {
            findings.Add(new(SecureRecordSetupRejectionCodes.ProductContentNotConfigured, FailureClass.Resumable,
                $"TEAM MISSING: no team named '{teamName}' in the root business unit", Missing: true));
        }

        IReadOnlyList<SecureSetupRole> teamRoles = [];
        if (team is not null)
        {
            if (team.TeamType != 0)
            {
                findings.Add(new(SecureRecordSetupRejectionCodes.ProductContentTeamWrongShape, FailureClass.QuarantineRequired,
                    $"TEAM TYPE: '{teamName}' ({team.Id}) is teamtype {team.TeamType}, expected 0 (Owner)"));
            }
            if (team.IsDefault)
            {
                findings.Add(new(SecureRecordSetupRejectionCodes.ProductContentTeamWrongShape, FailureClass.QuarantineRequired,
                    $"TEAM DEFAULT: '{teamName}' ({team.Id}) is a business unit's default team"));
            }
            var members = await dv.ListTeamMembersAsync(t, team.Id, MemberReadLimit, ct).ConfigureAwait(false);
            if (members.Count > 0)
            {
                // Counted, never listed: a member is a systemuser.
                findings.Add(new(SecureRecordSetupRejectionCodes.ProductContentTeamHasMembers, FailureClass.QuarantineRequired,
                    $"TEAM MEMBERS: '{teamName}' ({team.Id}) has {Count(members.Count, MemberReadLimit)} member(s); it must have none " +
                    "(H7b never removes a member of a team it did not just create)"));
            }
            teamRoles = await dv.ListTeamRolesAsync(t, team.Id, ct).ConfigureAwait(false);
        }

        // The role, in the root only (the copies in the child units carry the same name and are not this role).
        var roles = await dv.FindRolesAsync(t, roleName, root.Id, ct).ConfigureAwait(false);
        SecureSetupRole? role = null;
        if (roles.Count > 1)
        {
            findings.Add(new(SecureRecordSetupRejectionCodes.ProductContentRoleAmbiguous, FailureClass.Resumable,
                $"ROLE DUPLICATE: {roles.Count} roles are named '{roleName}' in the root business unit ({Ids(roles.Select(r => r.Id))}); " +
                "exactly one is allowed"));
        }
        else if (roles.Count == 0)
        {
            findings.Add(new(SecureRecordSetupRejectionCodes.ProductContentNotConfigured, FailureClass.Resumable,
                $"ROLE MISSING: no role named '{roleName}' in the root business unit", Missing: true));
        }
        else
        {
            role = roles[0];
        }

        foreach (var other in teamRoles.Where(r => role is null || r.Id != role.Id))
        {
            findings.Add(new(SecureRecordSetupRejectionCodes.ProductContentTeamHoldsOtherRole, FailureClass.QuarantineRequired,
                $"TEAM ROLE: '{teamName}' holds another role '{other.Name}' ({other.Id}); it holds only the root '{roleName}'"));
        }

        IReadOnlyList<SecureSetupHeldPrivilege> held = [];
        var copies = 0;
        if (role is not null)
        {
            if (team is not null && teamRoles.All(r => r.Id != role.Id))
            {
                findings.Add(new(SecureRecordSetupRejectionCodes.ProductContentNotConfigured, FailureClass.Resumable,
                    $"ROLE NOT ASSIGNED: the root role '{roleName}' ({role.Id}) is not associated to '{teamName}' ({team.Id})", Missing: true));
            }

            // Who holds the root role or ANY business-unit copy of it: no user, and no team but this one (condition 7).
            var copyRoles = (await dv.ListRoleCopiesAsync(t, role.Id, ct).ConfigureAwait(false)).Where(c => c.Id != role.Id).ToArray();
            copies = copyRoles.Length;
            foreach (var holderRole in copyRoles.Prepend(role))
            {
                var which = holderRole.Id == role.Id ? "the root role" : $"the copy in business unit {holderRole.BusinessUnitId}";
                var users = await dv.ListRoleUserHoldersAsync(t, holderRole.Id, ct).ConfigureAwait(false);
                if (users.Count > 0)
                {
                    findings.Add(new(SecureRecordSetupRejectionCodes.ProductContentRoleWrongHolder, FailureClass.QuarantineRequired,
                        $"ROLE HELD BY USER: {users.Count} user(s) hold {which} '{roleName}' ({holderRole.Id}); no user may hold it"));
                }
                var others = (await dv.ListRoleTeamsAsync(t, holderRole.Id, ct).ConfigureAwait(false))
                    .Where(x => team is null || x.Id != team.Id).ToArray();
                foreach (var other in others)
                {
                    findings.Add(new(SecureRecordSetupRejectionCodes.ProductContentRoleWrongHolder, FailureClass.QuarantineRequired,
                        $"ROLE HELD BY OTHER TEAM: team '{other.Name}' ({other.Id}) holds {which} '{roleName}' ({holderRole.Id}); only " +
                        $"'{teamName}' may hold it"));
                }
            }

            held = await dv.GetRolePrivilegesAsync(t, role.Id, ct).ConfigureAwait(false);
            findings.AddRange(PrivilegeFindings(definition, wanted, held));
        }

        return new ProductContentOwnerShape(team, role, teamRoles, held, copies, findings);
    }

    /// <summary>The script's PRIVILEGE MISSING (H7b adds it), PRIVILEGE DEPTH and PRIVILEGE OUTSIDE THE FILE (both refuse).</summary>
    internal static IEnumerable<ProductContentOwnerFinding> PrivilegeFindings(
        ProductContentOwnerRoleDefinition definition, ProductContentOwnerWanted wanted, IReadOnlyList<SecureSetupHeldPrivilege> held)
    {
        var heldById = held.GroupBy(h => h.PrivilegeId).ToDictionary(g => g.Key, g => g.First());
        foreach (var w in wanted.Privileges)
        {
            if (!heldById.TryGetValue(w.Id, out var h))
            {
                yield return new(SecureRecordSetupRejectionCodes.ProductContentNotConfigured, FailureClass.Resumable,
                    $"PRIVILEGE MISSING: '{definition.RoleName}' does not hold {w.Name}", Missing: true);
            }
            else if (!IsBasic(h.Depth))
            {
                yield return new(SecureRecordSetupRejectionCodes.ProductContentRolePrivilegesDiffer, FailureClass.QuarantineRequired,
                    $"PRIVILEGE DEPTH: '{definition.RoleName}' holds {w.Name} at {h.Depth}, expected {ProductContentOwnerRoleDefinition.Depth}");
            }
        }
        var wantedIds = wanted.Privileges.Select(w => w.Id).ToHashSet();
        foreach (var o in held.Where(h => !wantedIds.Contains(h.PrivilegeId)).OrderBy(h => h.Name, StringComparer.Ordinal))
        {
            yield return new(SecureRecordSetupRejectionCodes.ProductContentRolePrivilegesDiffer, FailureClass.QuarantineRequired,
                $"PRIVILEGE OUTSIDE THE FILE: '{definition.RoleName}' holds {o.Name ?? o.PrivilegeId.ToString()} at {o.Depth}");
        }
    }

    /// <summary>
    /// The refusal for <paramref name="findings"/> (null when there are none): QuarantineRequired when any gap is an owner
    /// decision, else Resumable; the code is the first gap's of that class; the text names every gap and the remedy.
    /// </summary>
    internal static ProductContentOwnerRefusal? Refusal(IReadOnlyList<ProductContentOwnerFinding> findings, string prefix, string suffix)
    {
        if (findings.Count == 0)
        {
            return null;
        }
        var failureClass = findings.Any(f => f.Class == FailureClass.QuarantineRequired) ? FailureClass.QuarantineRequired : FailureClass.Resumable;
        var first = findings.First(f => f.Class == failureClass);
        var remedy = findings.Any(f => f.Code == SecureRecordSetupRejectionCodes.ProductContentRolePrivilegesDiffer) ? InterruptedRunRemedy
            : findings.All(f => f.Missing) ? "Dataverse may still be applying a write; resume re-runs H7b (every step reads first)."
            : Remedy;
        return new ProductContentOwnerRefusal(failureClass, first.Code,
            prefix + string.Join("; ", findings.Select(f => f.Text)) + ". " + remedy + suffix);
    }

    /// <summary>
    /// Writes what is missing, in the order of conditions 3, 6 and 7: the team (and at once the removal of the member the create
    /// added, read back), the role (then everything outside the file off), the declared privileges at Basic (then everything
    /// outside the file off again), and LAST the root role on the team. A refusal stops before the association.
    /// <paramref name="shape"/> is the read before the writes, which refused every wrong shape, so a privilege outside the file
    /// after this run's own write to the role was put there by that write.
    /// </summary>
    internal static async Task<ProductContentOwnerWritten> WriteAsync(
        ISecureRecordSetupDataverse dv, SecureRecordSetupTarget t, ProductContentOwnerRoleDefinition definition,
        ProductContentOwnerWanted wanted, SecureSetupBusinessUnit root, ProductContentOwnerShape shape,
        Func<string, Func<Task>, Task> write, bool dryRun, List<string> actions, CancellationToken ct)
    {
        var teamName = definition.TeamName;
        var roleName = definition.RoleName;
        var wantedIds = wanted.Privileges.Select(w => w.Id).ToHashSet();

        // 1. The team. The member the create adds (its creator) is read and removed IMMEDIATELY, before any other write.
        var teamId = shape.Team?.Id;
        if (shape.Team is null)
        {
            await write($"create the Owner team '{teamName}' (teamtype 0, not default) in the root business unit '{root.Name}' ({root.Id}), " +
                        "with no members (S31)",
                async () => teamId = await dv.CreateOwnerTeamAsync(t, root.Id, teamName, TeamDescription, ct).ConfigureAwait(false))
                .ConfigureAwait(false);
            if (dryRun)
            {
                actions.Add($"remove the member(s) the platform adds to the new '{teamName}' (its creator), before any role is associated");
            }
            else
            {
                var created = teamId!.Value;
                var added = await dv.ListTeamMembersAsync(t, created, MemberReadLimit, ct).ConfigureAwait(false);
                if (added.Count > 0)
                {
                    await write($"remove the {added.Count} member(s) the create added to '{teamName}' ({created})",
                        () => dv.RemoveTeamMembersAsync(t, created, added, ct)).ConfigureAwait(false);
                }
                var left = await dv.ListTeamMembersAsync(t, created, MemberReadLimit, ct).ConfigureAwait(false);
                if (left.Count > 0)
                {
                    return new(teamId, shape.Role?.Id, new ProductContentOwnerRefusal(FailureClass.Resumable,
                        SecureRecordSetupRejectionCodes.ProductContentCreatorNotRemoved,
                        $"'{teamName}' ({created}), created here, still has {Count(left.Count, MemberReadLimit)} member(s) after the " +
                        "creator's membership was removed. The role was NOT associated (nothing further was written for S31). An " +
                        "administrator removes the member by hand (Manage Members on the team), then resume; until then H7b refuses " +
                        $"'{SecureRecordSetupRejectionCodes.ProductContentTeamHasMembers}'."));
                }
            }
        }

        // 2. The role, in the root; then everything the create injected outside the file comes off (condition 6).
        var roleId = shape.Role?.Id;
        var roleCreated = false;
        if (shape.Role is null)
        {
            await write($"create the role '{roleName}' in the root business unit '{root.Name}' (Dataverse copies it into every child " +
                        "unit; the copies are held by nobody)",
                async () => roleId = await dv.CreateRoleAsync(t, root.Id, roleName, RoleDescription, ct).ConfigureAwait(false))
                .ConfigureAwait(false);
            roleCreated = true;
            await StripOutsideAsync(dv, t, roleName, roleId, wantedIds, "the create injected", write, dryRun, actions, ct).ConfigureAwait(false);
        }

        // 3. The declared privileges at Basic. A pre-existing role holding one at another depth was refused at the read; a role
        // created here holds one at another depth only if the create injected it — it comes off and is added again at Basic.
        IReadOnlyList<SecureSetupHeldPrivilege> held = roleCreated
            ? dryRun ? [] : await dv.GetRolePrivilegesAsync(t, roleId!.Value, ct).ConfigureAwait(false)
            : shape.Held;
        foreach (var w in wanted.Privileges.Where(w => held.Any(h => h.PrivilegeId == w.Id && !IsBasic(h.Depth))))
        {
            await write($"remove {w.Name} from '{roleName}' (the create injected it at another depth) to add it at Basic",
                () => dv.RemovePrivilegeAsync(t, roleId!.Value, w.Id, ct)).ConfigureAwait(false);
        }
        var toAdd = wanted.Privileges.Where(w => !held.Any(h => h.PrivilegeId == w.Id && IsBasic(h.Depth))).ToArray();
        if (toAdd.Length > 0)
        {
            await write($"add Read at Basic to '{roleName}' (AddPrivilegesRole): {string.Join(", ", toAdd.Select(p => p.Name))}",
                () => dv.AddBasicPrivilegesAsync(t, roleId!.Value, root.Id, toAdd, ct)).ConfigureAwait(false);
            await StripOutsideAsync(dv, t, roleName, roleId, wantedIds, "AddPrivilegesRole re-injected", write, dryRun, actions, ct).ConfigureAwait(false);
        }

        // Before the association: the role holds nothing outside the file (a removal not yet visible stops here, never associated).
        if (!dryRun && (roleCreated || toAdd.Length > 0))
        {
            var outside = (await dv.GetRolePrivilegesAsync(t, roleId!.Value, ct).ConfigureAwait(false))
                .Where(h => !wantedIds.Contains(h.PrivilegeId)).ToArray();
            if (outside.Length > 0)
            {
                return new(teamId, roleId, new ProductContentOwnerRefusal(FailureClass.Resumable,
                    SecureRecordSetupRejectionCodes.ProductContentStripIncomplete,
                    $"'{roleName}' ({roleId}) still holds [{string.Join(", ", outside.Select(o => $"{o.Name ?? o.PrivilegeId.ToString()} at {o.Depth}"))}] " +
                    "outside the file after they were removed. The role was NOT associated to the team. Resume once Dataverse shows " +
                    $"the removal; if it stuck, H7b refuses '{SecureRecordSetupRejectionCodes.ProductContentRolePrivilegesDiffer}'. {InterruptedRunRemedy}"));
            }
        }

        // 4. LAST: the root role on the team (condition 7).
        if (shape.Team is null || shape.Role is null || shape.TeamRoles.All(r => r.Id != shape.Role.Id))
        {
            await write($"associate the root role '{roleName}' ({roleId?.ToString() ?? "new"}) to '{teamName}' " +
                        $"({teamId?.ToString() ?? "new"}) — the last write",
                () => dv.AssociateTeamRoleAsync(t, teamId!.Value, roleId!.Value, ct)).ConfigureAwait(false);
        }

        return new(teamId, roleId, null);
    }

    /// <summary>
    /// Condition 7's read-back: the team and role H7b read or created are the ones found, and nothing differs from the file.
    /// Null when the environment is in the codified state.
    /// </summary>
    internal static ProductContentOwnerRefusal? Verify(ProductContentOwnerShape after, ProductContentOwnerWritten written, string teamName, string roleName)
    {
        var findings = after.Findings.ToList();
        if (after.Team is not null && written.TeamId is { } teamId && after.Team.Id != teamId)
        {
            findings.Add(new(SecureRecordSetupRejectionCodes.ProductContentTeamAmbiguous, FailureClass.Resumable,
                $"'{teamName}' found after the writes is {after.Team.Id}, not the team H7b read or created ({teamId})"));
        }
        if (after.Role is not null && written.RoleId is { } roleId && after.Role.Id != roleId)
        {
            findings.Add(new(SecureRecordSetupRejectionCodes.ProductContentRoleAmbiguous, FailureClass.Resumable,
                $"'{roleName}' found after the writes is {after.Role.Id}, not the role H7b read or created ({roleId})"));
        }
        return Refusal(findings, "The re-read after the writes is not the codified product content owner state: ", string.Empty);
    }

    /// <summary>The verified result for the gate evidence.</summary>
    internal static ProductContentOwnerSetupResult ConfiguredResult(ProductContentOwnerShape after) =>
        new(Configured, after.Team?.Id, after.Role?.Id, after.RoleCopies,
            after.Held.Select(h => $"{h.Name ?? h.PrivilegeId.ToString()} at {h.Depth}").Order(StringComparer.Ordinal).ToArray(), null);

    /// <summary>The deferred result for the gate evidence.</summary>
    internal static ProductContentOwnerSetupResult DeferredResult(string because) => new(Deferred, null, null, 0, [], because);

    private static async Task StripOutsideAsync(
        ISecureRecordSetupDataverse dv, SecureRecordSetupTarget t, string roleName, Guid? roleId, HashSet<Guid> wantedIds, string cause,
        Func<string, Func<Task>, Task> write, bool dryRun, List<string> actions, CancellationToken ct)
    {
        if (dryRun)
        {
            actions.Add($"then remove what {cause} into '{roleName}' outside the file (setup guide 5.4)");
            return;
        }
        var now = await dv.GetRolePrivilegesAsync(t, roleId!.Value, ct).ConfigureAwait(false);
        foreach (var outside in now.Where(h => !wantedIds.Contains(h.PrivilegeId)).ToArray())
        {
            await write($"remove {outside.Name ?? outside.PrivilegeId.ToString()} ({outside.Depth}) from '{roleName}' — {cause} it, outside the file",
                () => dv.RemovePrivilegeAsync(t, roleId.Value, outside.PrivilegeId, ct)).ConfigureAwait(false);
        }
    }

    private static bool IsBasic(string? depth) => string.Equals(depth, ProductContentOwnerRoleDefinition.Depth, StringComparison.OrdinalIgnoreCase);

    private static string Count(int count, int limit) => count >= limit ? $"{count} or more" : count.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string Ids(IEnumerable<Guid> ids)
    {
        var list = ids.ToArray();
        var shown = string.Join(", ", list.Take(SecureRecordSetupProcedure.NamedPrincipalLimit));
        return list.Length > SecureRecordSetupProcedure.NamedPrincipalLimit ? $"{shown}, +{list.Length - SecureRecordSetupProcedure.NamedPrincipalLimit} more" : shown;
    }
}
