// -----------------------------------------------------------------------------
// SecureRecordSetupProcedureTests.cs
//
// T256 (H7b) — the Secure Record setup steps against an in-memory environment (FakeSecureRecordSetupDataverse).
// INCOMING-145 §2.5: empty env → full setup; configured env → no writes; each refusal; the S6 strip removes injected
// privileges and keeps every file entry; dry run writes nothing. Plus §6 T2/T4, S8, S10–S14, the sprk_noaccessentry
// prerequisite, and S15–S18 (the contact identity-binding profiles' memberships and lock, INCOMING-141 / T255). Uses
// the REAL embedded codified set (26 tables), so a change to the file is exercised here too.
// -----------------------------------------------------------------------------

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Provisioning.ControlPlane.Handlers;
using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers.SecureRecordSetup;

public sealed class SecureRecordSetupProcedureTests
{
    private static readonly SecureRecordOwnerRoleSet Set = SecureRecordOwnerRoleSet.Embedded;
    private static readonly SecureRecordSetupTarget Target = new("https://spaarke-acme.crm.dynamics.com/", "tenant", "bff-app");

    private static Task<SecureRecordSetupOutcome> RunAsync(
        FakeSecureRecordSetupDataverse dv, bool dryRun = false, Guid? customerUnit = null, Guid? runtimeUser = null,
        Guid? writerUser = null, Guid? writerUnit = null)
        => new SecureRecordSetupProcedure(dv, NullLogger.Instance)
            .RunAsync(new SecureRecordSetupRequest(Target, Set, [dv.BffAppUser, dv.MiAppUser], runtimeUser ?? dv.MiAppUser,
                writerUser ?? dv.WriterAppUser, customerUnit ?? dv.CustomerUnitId, writerUnit ?? dv.WriterUnitId, dryRun)
                { ApplicationIds = dv.ApplicationIds }, CancellationToken.None);

    private static FakeSecureRecordSetupDataverse NewEnv() => FakeSecureRecordSetupDataverse.NewEnvironment(Set);

    private static async Task<FakeSecureRecordSetupDataverse> ConfiguredEnvAsync()
    {
        var dv = NewEnv();
        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();
        dv.Writes.Clear();
        return dv;
    }

    private static SecureRecordSetupOutcome.Refused Refused(SecureRecordSetupOutcome outcome, string code, FailureClass failureClass)
    {
        var refused = outcome.Should().BeOfType<SecureRecordSetupOutcome.Refused>().Subject;
        refused.RejectionCode.Should().Be(code);
        refused.Class.Should().Be(failureClass);
        return refused;
    }

    // ------------------------------------------------------------ empty → configured

    [Fact]
    public async Task EmptyEnvironment_IsSetUpCompletely_AndVerified()
    {
        var dv = NewEnv();

        var outcome = await RunAsync(dv);

        var applied = outcome.Should().BeOfType<SecureRecordSetupOutcome.Applied>().Subject;
        var unit = dv.Unit(Set.BusinessUnitName)!;
        unit.ParentId.Should().Be(dv.RootUnitId, "§6 T2: a DIRECT child of the root unit");
        var team = dv.Team(unit.Id, SecureRecordSetupProcedure.OwnerTeamName, isDefault: false)!;
        dv.TeamMembers[team.Id].Should().BeEmpty();
        var role = dv.Role(unit.Id, Set.RoleName)!;
        role.ParentRootRoleId.Should().Be(role.Id, "created IN the secure unit (guide §5.2), not a replica");

        var expected = Set.Tables.Select(t => dv.TableReadPrivileges[t.LogicalName][0].Id).ToHashSet();
        dv.RolePrivileges[role.Id].Keys.Should().BeEquivalentTo(expected, "exactly the file's set — the injected nine are stripped");
        dv.RolePrivileges[role.Id].Values.Should().OnlyContain(v => v.Depth == "Basic");

        dv.TeamRoles.Where(kv => kv.Value.Contains(role.Id)).Select(kv => kv.Key).Should().Equal(team.Id);
        dv.TeamRoles[dv.DefaultTeamOf(unit.Id).Id].Should().BeEmpty("the new unit's default team arrived with System Administrator (§5.5)");
        dv.ProfileTeams[dv.ReaderProfileId].Should().BeEquivalentTo(
            new[] { dv.RootDefaultTeamId, dv.CustomerDefaultTeamId, dv.DefaultTeamOf(unit.Id).Id });
        dv.ProfileUsers[dv.WriterProfileId].Should().BeEquivalentTo(new[] { dv.BffAppUser, dv.MiAppUser });
        dv.ProfileTeams[dv.LinkReaderProfileId].Should().BeEquivalentTo(
            new[] { dv.RootDefaultTeamId, dv.CustomerDefaultTeamId, dv.DefaultTeamOf(unit.Id).Id },
            "S16: every default team reads the identity-binding columns");
        dv.ProfileUsers[dv.LinkReaderProfileId].Should().BeEmpty();
        dv.ProfileUsers[dv.LinkWriterProfileId].Should().BeEquivalentTo(new[] { dv.BffAppUser, dv.MiAppUser },
            "S17: the BFF's application users, and only them, write the bindings");
        dv.ProfileTeams[dv.LinkWriterProfileId].Should().BeEmpty();

        applied.State.BusinessUnitId.Should().Be(unit.Id);
        applied.State.OwnerTeamId.Should().Be(team.Id);
        applied.State.RoleId.Should().Be(role.Id);
        applied.State.PrivilegeCount.Should().Be(Set.Tables.Count);
        applied.State.LockedTables.Should().BeEquivalentTo(FakeSecureRecordSetupDataverse.LockedTables);
        applied.Actions.Should().NotBeEmpty();
    }

    [Fact]
    public async Task SecondRun_AgainstAConfiguredEnvironment_WritesNothing()
    {
        var dv = await ConfiguredEnvAsync();

        var outcome = await RunAsync(dv);

        outcome.Should().BeOfType<SecureRecordSetupOutcome.Applied>().Which.Actions.Should().BeEmpty();
        dv.Writes.Should().BeEmpty("every step reads first and writes only what is missing (INCOMING-145 §2.3)");
    }

    // ------------------------------------------------------------ dry run

    [Fact]
    public async Task DryRun_OnAnEmptyEnvironment_WritesNothing_AndPlansEveryStep()
    {
        var dv = NewEnv();

        var outcome = await RunAsync(dv, dryRun: true);

        var plan = outcome.Should().BeOfType<SecureRecordSetupOutcome.Planned>().Subject.Actions;
        dv.Writes.Should().BeEmpty();
        dv.Units.Should().HaveCount(3, "nothing was created (the root, the customer unit and the ontology writer's unit only)");
        plan.Should().Contain(a => a.StartsWith("create business unit", StringComparison.Ordinal));
        plan.Should().Contain(a => a.StartsWith("create the Owner team", StringComparison.Ordinal));
        plan.Should().Contain(a => a.StartsWith("create the role", StringComparison.Ordinal));
        plan.Should().Contain(a => a.StartsWith("add Read at Basic", StringComparison.Ordinal));
        plan.Should().Contain(a => a.Contains("SharePoint four", StringComparison.Ordinal), "the plan names the §5.4 strip");
        plan.Should().Contain(a => a.StartsWith("give ", StringComparison.Ordinal));
        plan.Should().Contain(a => a.Contains("default team", StringComparison.Ordinal));
        plan.Should().Contain(a => a.StartsWith($"add BFF application user {dv.BffAppUser}", StringComparison.Ordinal));
        plan.Should().Contain($"add BFF application user {dv.BffAppUser} to '{SecureRecordSetupProcedure.IdentityLinkWriterProfileName}'");
        plan.Should().Contain($"add BFF application user {dv.MiAppUser} to '{SecureRecordSetupProcedure.IdentityLinkWriterProfileName}'");
        plan.Should().Contain($"add default team 'spaarke-acme' ({dv.RootDefaultTeamId}) to '{SecureRecordSetupProcedure.IdentityLinkReaderProfileName}'");
        plan.Should().Contain($"add the new unit's default team to '{SecureRecordSetupProcedure.IdentityLinkReaderProfileName}'");
        dv.ProfileUsers[dv.LinkWriterProfileId].Should().BeEmpty("a dry run associates nobody");
        dv.ProfileTeams[dv.LinkReaderProfileId].Should().BeEmpty();
    }

    [Fact]
    public async Task DryRun_OnAConfiguredEnvironment_PlansNothing()
    {
        var dv = await ConfiguredEnvAsync();

        var outcome = await RunAsync(dv, dryRun: true);

        outcome.Should().BeOfType<SecureRecordSetupOutcome.Planned>().Which.Actions.Should().BeEmpty();
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task DryRun_StillRefuses_WithoutWriting()
    {
        var dv = NewEnv();
        dv.ShareToPreviousOwnerOnAssign = true;

        var refused = Refused(await RunAsync(dv, dryRun: true),
            SecureRecordSetupRejectionCodes.OrgShareToPreviousOwnerOn, FailureClass.Resumable);

        refused.Diagnostic.Should().StartWith("(dry run)");
        dv.Writes.Should().BeEmpty();
    }

    // ------------------------------------------------------------ S5 / S6

    [Fact]
    public async Task Strip_RemovesInjectedAndForeignPrivileges_AndKeepsEveryFileEntry_EvenWhenNothingWasAdded()
    {
        var dv = await ConfiguredEnvAsync();
        var unit = dv.Unit(Set.BusinessUnitName)!;
        var role = dv.Role(unit.Id, Set.RoleName)!;
        var foreign = Guid.NewGuid();
        dv.RolePrivileges[role.Id][foreign] = ("prvCreatesprk_Project", "Basic");
        foreach (var (id, name) in FakeSecureRecordSetupDataverse.SharePointFour)
        {
            dv.RolePrivileges[role.Id][id] = (name, "Global");
        }

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();

        dv.Writes.Should().NotContain(w => w.StartsWith("AddBasicPrivileges", StringComparison.Ordinal), "S5 had nothing to add");
        dv.Writes.Count(w => w.StartsWith("RemovePrivilege", StringComparison.Ordinal)).Should().Be(5, "S6 runs every time");
        dv.RolePrivileges[role.Id].Should().HaveCount(Set.Tables.Count);
        dv.RolePrivileges[role.Id].Values.Select(v => v.Name).Should().BeEquivalentTo(Set.Tables.Select(t => t.PrivilegeName),
            "the keep-list is the file's privilegeName set — never a literal list (prvReadsprk_Document survives)");
    }

    [Fact]
    public async Task MissingFileEntry_IsAdded_AndTheSharePointFourItReInjects_AreStripped()
    {
        var dv = await ConfiguredEnvAsync();
        var role = dv.Role(dv.Unit(Set.BusinessUnitName)!.Id, Set.RoleName)!;
        var todo = dv.TableReadPrivileges["sprk_todo"][0].Id;
        dv.RolePrivileges[role.Id].Remove(todo);

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();

        dv.Writes.Should().Contain("AddBasicPrivileges 1");
        dv.Writes.Count(w => w.StartsWith("RemovePrivilege", StringComparison.Ordinal)).Should().Be(4);
        dv.RolePrivileges[role.Id][todo].Depth.Should().Be("Basic");
        dv.RolePrivileges[role.Id].Should().HaveCount(Set.Tables.Count);
    }

    // ------------------------------------------------------------ S8 contain

    [Fact]
    public async Task Contain_TakesTheRoleOffTheDefaultTeam_AndSystemAdministratorOffBothTeams()
    {
        var dv = await ConfiguredEnvAsync();
        var unit = dv.Unit(Set.BusinessUnitName)!;
        var role = dv.Role(unit.Id, Set.RoleName)!;
        var defaultTeam = dv.DefaultTeamOf(unit.Id).Id;
        var named = dv.Team(unit.Id, SecureRecordSetupProcedure.OwnerTeamName, false)!.Id;
        var admin = dv.SystemAdministratorRoleIn(unit.Id);
        dv.TeamRoles[defaultTeam].UnionWith([role.Id, admin]);
        dv.TeamRoles[named].Add(admin);

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();

        dv.TeamRoles[defaultTeam].Should().BeEmpty();
        dv.TeamRoles[named].Should().Equal(role.Id);
    }

    [Fact]
    public async Task Contain_MatchesSystemAdministratorByRoleTemplateId_WhateverItIsNamed()
    {
        var dv = await ConfiguredEnvAsync();
        var unit = dv.Unit(Set.BusinessUnitName)!;
        var defaultTeam = dv.DefaultTeamOf(unit.Id).Id;
        var named = dv.Team(unit.Id, SecureRecordSetupProcedure.OwnerTeamName, false)!.Id;
        var renamedAdmin = dv.AddRole(unit.Id, "Platform Administrator",
            roleTemplateId: SecureRecordSetupProcedure.SystemAdministratorRoleTemplateId);
        dv.TeamRoles[defaultTeam].Add(renamedAdmin);
        dv.TeamRoles[named].Add(renamedAdmin);

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();

        dv.TeamRoles[defaultTeam].Should().NotContain(renamedAdmin, "the role is System Administrator by its template id");
        dv.TeamRoles[named].Should().NotContain(renamedAdmin);
    }

    [Fact]
    public async Task Contain_LeavesACustomRoleNamedSystemAdministrator()
    {
        var dv = await ConfiguredEnvAsync();
        var unit = dv.Unit(Set.BusinessUnitName)!;
        var defaultTeam = dv.DefaultTeamOf(unit.Id).Id;
        var lookalike = dv.AddRole(unit.Id, SecureRecordSetupProcedure.SystemAdministratorRoleName);   // no template id
        dv.TeamRoles[defaultTeam].Add(lookalike);

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>(
            "a custom role that only carries the name is not the platform role, so S9 does not report it either");

        dv.TeamRoles[defaultTeam].Should().Contain(lookalike);
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Verify_RefusesWhenSystemAdministratorRemovalDidNotStick_MatchedByTemplateId()
    {
        var dv = await ConfiguredEnvAsync();
        var unit = dv.Unit(Set.BusinessUnitName)!;
        var defaultTeam = dv.DefaultTeamOf(unit.Id).Id;
        var renamedAdmin = dv.AddRole(unit.Id, "Platform Administrator",
            roleTemplateId: SecureRecordSetupProcedure.SystemAdministratorRoleTemplateId);
        dv.TeamRoles[defaultTeam].Add(renamedAdmin);
        dv.TeamRoleDisassociationsIgnored = true;

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.VerifyFailed, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain($"still holds '{SecureRecordSetupProcedure.SystemAdministratorRoleName}'");
    }

    // ------------------------------------------------------------ S11 / S12 / S13

    [Fact]
    public async Task ReaderProfile_GainsADefaultTeamOfAUnitCreatedLater()
    {
        var dv = await ConfiguredEnvAsync();
        var later = Guid.NewGuid();
        dv.Units.Add(new SecureSetupBusinessUnit(later, "acme-litigation", dv.RootUnitId));
        var laterDefault = dv.AddTeam(later, "acme-litigation", isDefault: true);

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();

        dv.Writes.Should().BeEquivalentTo(
            [$"AssociateProfileTeam {dv.ReaderProfileId} {laterDefault}", $"AssociateProfileTeam {dv.LinkReaderProfileId} {laterDefault}"],
            "S11 and S16 each add the new default team, and nothing else is written");
        dv.ProfileTeams[dv.ReaderProfileId].Should().Contain(laterDefault);
        dv.ProfileTeams[dv.LinkReaderProfileId].Should().Contain(laterDefault);
    }

    // ------------------------------------------------------------ S15–S18 identity-link profiles (INCOMING-141)

    [Fact]
    public async Task IdentityLinkMemberships_OnAnEnvironmentConfiguredBeforeThem_AreAddedAlone()
    {
        // An environment H7b set up before S15–S18 existed: everything but the identity-link memberships is in place.
        var dv = await ConfiguredEnvAsync();
        dv.ProfileTeams[dv.LinkReaderProfileId].Clear();
        dv.ProfileUsers[dv.LinkWriterProfileId].Clear();
        // Every default team but the ontology writer unit's (task 267) and the External Collaborators unit's (S30): those are
        // in no profile.
        var defaultTeams = dv.Teams.Where(t => t.IsDefault && t.Id != dv.WriterDefaultTeamId && !dv.IsExternalCollaboratorsTeam(t))
            .Select(t => t.Id).ToArray();

        var outcome = await RunAsync(dv);

        outcome.Should().BeOfType<SecureRecordSetupOutcome.Applied>();
        dv.Writes.Should().BeEquivalentTo(
            defaultTeams.Select(id => $"AssociateProfileTeam {dv.LinkReaderProfileId} {id}")
                .Concat([$"AssociateProfileUser {dv.LinkWriterProfileId} {dv.BffAppUser}", $"AssociateProfileUser {dv.LinkWriterProfileId} {dv.MiAppUser}"]),
            "only the missing identity-link memberships are written");

        dv.Writes.Clear();
        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>().Which.Actions.Should().BeEmpty();
        dv.Writes.Should().BeEmpty("the second run writes nothing");
    }

    [Fact]
    public async Task IdentityLinkWriter_WithOneBffUserAlready_GainsOnlyTheOther()
    {
        var dv = await ConfiguredEnvAsync();
        dv.ProfileUsers[dv.LinkWriterProfileId].Remove(dv.MiAppUser);

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();

        dv.Writes.Should().Equal($"AssociateProfileUser {dv.LinkWriterProfileId} {dv.MiAppUser}");
    }

    [Fact]
    public async Task DryRun_OnAnEnvironmentMissingOnlyTheIdentityLinkMemberships_PlansThem_AndWritesNothing()
    {
        var dv = await ConfiguredEnvAsync();
        dv.ProfileTeams[dv.LinkReaderProfileId].Clear();
        dv.ProfileUsers[dv.LinkWriterProfileId].Clear();

        var plan = (await RunAsync(dv, dryRun: true)).Should().BeOfType<SecureRecordSetupOutcome.Planned>().Subject.Actions;

        dv.Writes.Should().BeEmpty();
        plan.Should().OnlyContain(a => a.EndsWith($"'{SecureRecordSetupProcedure.IdentityLinkReaderProfileName}'", StringComparison.Ordinal)
                                       || a.EndsWith($"'{SecureRecordSetupProcedure.IdentityLinkWriterProfileName}'", StringComparison.Ordinal));
        plan.Should().HaveCount(dv.Teams.Count(t => t.IsDefault && t.Id != dv.WriterDefaultTeamId && !dv.IsExternalCollaboratorsTeam(t)) + 2,
            "every default team but the ontology writer unit's (task 267) and the External Collaborators unit's (S30), and the BFF's two users");
    }

    [Fact]
    public async Task IdentityLinkWriter_ForeignMember_IsRefusedEvenOnADryRun_WithoutWriting()
    {
        var dv = NewEnv();
        dv.ProfileUsers[dv.LinkWriterProfileId].Add(Guid.NewGuid());

        var refused = Refused(await RunAsync(dv, dryRun: true),
            SecureRecordSetupRejectionCodes.IdentityLinkWriterHasOtherMember, FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().StartWith("(dry run)");
        refused.Actions.Should().BeEmpty();
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task IdentityLinkWriter_ForeignMember_OnAConfiguredEnvironment_IsRefused_AndNothingIsRemoved()
    {
        var dv = await ConfiguredEnvAsync();
        var foreign = Guid.NewGuid();
        dv.ProfileUsers[dv.LinkWriterProfileId].Add(foreign);

        var refused = Refused(await RunAsync(dv),
            SecureRecordSetupRejectionCodes.IdentityLinkWriterHasOtherMember, FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(foreign.ToString()).And.Contain(SecureRecordSetupProcedure.IdentityLinkWriterProfileName);
        dv.Writes.Should().BeEmpty();
        dv.ProfileUsers[dv.LinkWriterProfileId].Should().Contain(foreign, "a member is never removed here — it is an operator decision");
    }

    [Fact]
    public async Task IdentityLinkLock_IgnoresAnotherTableCarryingTheSameColumnName()
    {
        var dv = NewEnv();
        dv.ColumnPermissions("sprk_externalobjectid")
            .Add(new SecureSetupFieldPermission(dv.AddProfile("Portal Admins"), "sprk_externalparty", 4, 4, 4));

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>(
            "the lock is contact.sprk_externalobjectid — a same-named column on another table is not part of it");
    }

    [Fact]
    public async Task Verify_RefusesWhenAnIdentityLinkMembershipDidNotStick()
    {
        var dv = NewEnv();
        dv.ProfileAssociationsIgnored.Add(dv.LinkWriterProfileId);

        Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.VerifyFailed, FailureClass.Resumable)
            .Diagnostic.Should().Contain($"'{SecureRecordSetupProcedure.IdentityLinkWriterProfileName}' members are users []");
    }

    [Fact]
    public async Task Verify_RefusesWhenAnIdentityLinkReaderMembershipDidNotStick()
    {
        var dv = NewEnv();
        dv.ProfileAssociationsIgnored.Add(dv.LinkReaderProfileId);

        Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.VerifyFailed, FailureClass.Resumable)
            .Diagnostic.Should().Contain($"are not in '{SecureRecordSetupProcedure.IdentityLinkReaderProfileName}'");
    }

    // ------------------------------------------------------------ S19–S21 (ISS-020 / #1565)

    [Fact]
    public async Task StandingGrantProfile_GainsTheBffApplicationUsers_AndNobodyElse()
    {
        var dv = NewEnv();
        var administrator = Guid.NewGuid();
        dv.ProfileUsers[dv.StandingGrantProfileId].Add(administrator);   // a grant-privileged human: an operator decision, kept

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();

        dv.ProfileUsers[dv.StandingGrantProfileId].Should().BeEquivalentTo(new[] { administrator, dv.BffAppUser, dv.MiAppUser });
        dv.ProfileTeams[dv.StandingGrantProfileId].Should().BeEmpty();
        dv.Writes.Where(w => w.Contains(dv.StandingGrantProfileId.ToString(), StringComparison.Ordinal))
            .Should().OnlyContain(w => w.StartsWith("AssociateProfileUser", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StandingGrantProfile_WithOneBffUserAlready_GainsOnlyTheOther()
    {
        var dv = await ConfiguredEnvAsync();
        dv.ProfileUsers[dv.StandingGrantProfileId].Remove(dv.MiAppUser);

        var outcome = await RunAsync(dv);

        outcome.Should().BeOfType<SecureRecordSetupOutcome.Applied>().Which.Actions.Should().ContainSingle()
            .Which.Should().Be($"add BFF application user {dv.MiAppUser} to '{SecureRecordSetupProcedure.StandingGrantProfileName}'");
        dv.Writes.Should().ContainSingle().Which.Should().Be($"AssociateProfileUser {dv.StandingGrantProfileId} {dv.MiAppUser}");
    }

    [Fact]
    public async Task StandingGrantProfile_OnAnEnvironmentConfiguredBeforeS19_IsAddedAlone_AndADryRunPlansItWithoutWriting()
    {
        var dv = await ConfiguredEnvAsync();
        dv.ProfileUsers[dv.StandingGrantProfileId].Clear();

        var plan = (await RunAsync(dv, dryRun: true)).Should().BeOfType<SecureRecordSetupOutcome.Planned>().Subject.Actions;

        dv.Writes.Should().BeEmpty();
        plan.Should().BeEquivalentTo(new[]
        {
            $"add BFF application user {dv.BffAppUser} to '{SecureRecordSetupProcedure.StandingGrantProfileName}'",
            $"add BFF application user {dv.MiAppUser} to '{SecureRecordSetupProcedure.StandingGrantProfileName}'",
        });

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();
        dv.Writes.Should().OnlyContain(w => w.StartsWith("AssociateProfileUser", StringComparison.Ordinal));
        dv.ProfileUsers[dv.StandingGrantProfileId].Should().BeEquivalentTo(new[] { dv.BffAppUser, dv.MiAppUser });
    }

    [Fact]
    public async Task Verify_RefusesWhenAStandingGrantMembershipDidNotStick()
    {
        var dv = NewEnv();
        dv.ProfileAssociationsIgnored.Add(dv.StandingGrantProfileId);

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.VerifyFailed, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain($"are not members of '{SecureRecordSetupProcedure.StandingGrantProfileName}'");
    }

    [Fact]
    public async Task NoAccessEntryRoleSplit_IsNeverRepairedHere()
    {
        var dv = NewEnv();
        dv.RolePrivileges[dv.CoreUserRoleId][dv.NoAccessEntryReadPrivilegeId] = ("prvReadsprk_noaccessentry", "Global");

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.NoAccessEntryRolesIncomplete, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain("Set-NoAccessEntryRolePrivileges.ps1");
        dv.RolePrivileges[dv.CoreUserRoleId].Should().ContainKey(dv.NoAccessEntryReadPrivilegeId, "a refusal changes nothing");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task NullSecureFlags_AreSetFalse_OnEveryLockedTable_ThenNothingRemains()
    {
        var dv = NewEnv();
        var rows = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray();
        dv.NullFlagRows["sprk_project"].UnionWith(rows);
        dv.NullFlagRows["sprk_invoice"].Add(Guid.NewGuid());

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();

        dv.Writes.Count(w => w.StartsWith("SetColumnFalse", StringComparison.Ordinal)).Should().Be(4);
        dv.NullFlagRows.Values.Should().OnlyContain(set => set.Count == 0);
    }

    [Fact]
    public async Task NullSecureFlag_ThatDoesNotStick_IsRefused()
    {
        var dv = NewEnv();
        dv.NullFlagRows["sprk_matter"].Add(Guid.NewGuid());
        dv.SetColumnFalseIsIgnored = true;

        Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.VerifyFailed, FailureClass.Resumable)
            .Diagnostic.Should().Contain("sprk_matter");
    }

    // ------------------------------------------------------------ S9 verify

    [Fact]
    public async Task Verify_RefusesWhenTheGrantDidNotStick()
    {
        var dv = NewEnv();
        dv.AddProductContentOwnerSetup();   // S31 configured: its own add (which would also not stick) refuses before S9 otherwise
        dv.AddPrivilegesIsIgnored = true;

        Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.VerifyFailed, FailureClass.Resumable)
            .Diagnostic.Should().Contain("holds 0 privileges");
    }

    // ------------------------------------------------------------ refusals — none writes anything

    public static TheoryData<string, Action<FakeSecureRecordSetupDataverse>, string, FailureClass> Refusals()
    {
        var data = new TheoryData<string, Action<FakeSecureRecordSetupDataverse>, string, FailureClass>
        {
            { "no sprk_noaccessentry", dv => dv.NoAccessEntryPresent = false,
                SecureRecordSetupRejectionCodes.NoAccessEntryMissing, FailureClass.Resumable },
            { "share to previous owner on", dv => dv.ShareToPreviousOwnerOnAssign = true,
                SecureRecordSetupRejectionCodes.OrgShareToPreviousOwnerOn, FailureClass.Resumable },
            { "two roots", dv => dv.Units.Add(new SecureSetupBusinessUnit(Guid.NewGuid(), "other-root", null)),
                SecureRecordSetupRejectionCodes.RootBusinessUnitUnresolved, FailureClass.Resumable },
            { "metadata name differs", dv => dv.TableReadPrivileges["sprk_todo"][0] = new SecureSetupPrivilege(Guid.NewGuid(), "prvReadsprk_todo"),
                SecureRecordSetupRejectionCodes.PrivilegeNameMismatch, FailureClass.Resumable },
            { "table missing", dv => dv.TableReadPrivileges.Remove("sprk_budget"),
                SecureRecordSetupRejectionCodes.PrivilegeNameMismatch, FailureClass.Resumable },
            { "two units", dv =>
                {
                    dv.Units.Add(new SecureSetupBusinessUnit(Guid.NewGuid(), Set.BusinessUnitName, dv.RootUnitId));
                    dv.Units.Add(new SecureSetupBusinessUnit(Guid.NewGuid(), Set.BusinessUnitName, dv.RootUnitId));
                },
                SecureRecordSetupRejectionCodes.BusinessUnitAmbiguous, FailureClass.Resumable },
            { "unit under the customer unit", dv =>
                {
                    var customer = Guid.NewGuid();
                    dv.Units.Add(new SecureSetupBusinessUnit(customer, "acme", dv.RootUnitId));
                    dv.Units.Add(new SecureSetupBusinessUnit(Guid.NewGuid(), Set.BusinessUnitName, customer));
                },
                SecureRecordSetupRejectionCodes.BusinessUnitWrongParent, FailureClass.QuarantineRequired },
            { "user in the unit", dv => dv.UserUnit[Guid.NewGuid()] = SecureUnit(dv),
                SecureRecordSetupRejectionCodes.BusinessUnitHasUsers, FailureClass.QuarantineRequired },

            // ---- T259 (ISS-010, owner 2026-10-09): §6 T1/T3 — the customer's unit and the BFF's application users ----
            { "customer unit missing", dv => dv.Units.RemoveAll(u => u.Id == dv.CustomerUnitId),
                SecureRecordSetupRejectionCodes.CustomerBusinessUnitMissing, FailureClass.QuarantineRequired },
            { "customer unit under another unit (Deep there could reach a sibling's records)", dv =>
                {
                    var other = Guid.NewGuid();
                    dv.Units.Add(new SecureSetupBusinessUnit(other, "Holding", dv.RootUnitId));
                    dv.Units.RemoveAll(u => u.Id == dv.CustomerUnitId);
                    dv.Units.Add(new SecureSetupBusinessUnit(dv.CustomerUnitId, FakeSecureRecordSetupDataverse.CustomerUnitName, other));
                },
                SecureRecordSetupRejectionCodes.CustomerBusinessUnitWrongParent, FailureClass.QuarantineRequired },
            { "BFF application user in the ROOT unit", dv => dv.UserUnit[dv.BffAppUser] = dv.RootUnitId,
                SecureRecordSetupRejectionCodes.AppUserOutsideCustomerBusinessUnit, FailureClass.QuarantineRequired },
            { "managed-identity application user in the Secure Record unit", dv => dv.UserUnit[dv.MiAppUser] = SecureUnit(dv),
                SecureRecordSetupRejectionCodes.AppUserOutsideCustomerBusinessUnit, FailureClass.QuarantineRequired },
            { "BFF application user does not exist", dv => dv.UserUnit.Remove(dv.BffAppUser),
                SecureRecordSetupRejectionCodes.AppUserOutsideCustomerBusinessUnit, FailureClass.QuarantineRequired },
            { "two named teams", dv =>
                {
                    var unit = SecureUnit(dv);
                    dv.AddTeam(unit, SecureRecordSetupProcedure.OwnerTeamName, false);
                    dv.AddTeam(unit, SecureRecordSetupProcedure.OwnerTeamName, false);
                },
                SecureRecordSetupRejectionCodes.OwnerTeamAmbiguous, FailureClass.Resumable },
            { "team has a member", dv =>
                {
                    var team = dv.AddTeam(SecureUnit(dv), SecureRecordSetupProcedure.OwnerTeamName, false);
                    dv.TeamMembers[team].Add(Guid.NewGuid());
                },
                SecureRecordSetupRejectionCodes.OwnerTeamHasMembers, FailureClass.QuarantineRequired },
            { "two roles", dv =>
                {
                    var unit = SecureUnit(dv);
                    dv.AddRole(unit, Set.RoleName);
                    dv.AddRole(unit, Set.RoleName);
                },
                SecureRecordSetupRejectionCodes.RoleAmbiguous, FailureClass.Resumable },
            { "replica role", dv => dv.AddRole(SecureUnit(dv), Set.RoleName, parentRootRoleId: Guid.NewGuid()),
                SecureRecordSetupRejectionCodes.RoleIsReplica, FailureClass.Resumable },
            { "the role in the ROOT unit (before the secure unit exists)", dv => dv.AddRole(dv.RootUnitId, Set.RoleName),
                SecureRecordSetupRejectionCodes.RoleIsReplica, FailureClass.Resumable },
            { "privilege at Global", dv =>
                {
                    var role = dv.AddRole(SecureUnit(dv), Set.RoleName);
                    var project = dv.TableReadPrivileges["sprk_project"][0];
                    dv.RolePrivileges[role][project.Id] = (project.Name, "Global");
                },
                SecureRecordSetupRejectionCodes.PrivilegeWrongDepth, FailureClass.Resumable },
            { "reader profile missing", dv => dv.Profiles.Remove(SecureRecordSetupProcedure.ReaderProfileName),
                SecureRecordSetupRejectionCodes.FieldProfileUnresolved, FailureClass.Resumable },
            { "two writer profiles", dv => dv.AddProfile(SecureRecordSetupProcedure.WriterProfileName),
                SecureRecordSetupRejectionCodes.FieldProfileUnresolved, FailureClass.Resumable },
            { "a human in the writer profile", dv => dv.ProfileUsers[dv.WriterProfileId].Add(Guid.NewGuid()),
                SecureRecordSetupRejectionCodes.FieldWriterHasOtherMember, FailureClass.QuarantineRequired },
            { "a team in the writer profile", dv => dv.ProfileTeams[dv.WriterProfileId].Add(dv.RootDefaultTeamId),
                SecureRecordSetupRejectionCodes.FieldWriterHasOtherMember, FailureClass.QuarantineRequired },
            { "column not secured", dv => dv.SecuredColumns[FakeSecureRecordSetupDataverse.ColumnKey("sprk_matter", "sprk_issecure")] = false,
                SecureRecordSetupRejectionCodes.FieldLockIncomplete, FailureClass.Resumable },
            { "the BFF-managed READER profile may update the flag (every default team is its member)", dv =>
                {
                    dv.FieldPermissions.RemoveAll(p => p.ProfileId == dv.ReaderProfileId && p.EntityName == "sprk_matter");
                    dv.FieldPermissions.Add(new SecureSetupFieldPermission(dv.ReaderProfileId, "sprk_matter", 4, 0, 4));
                },
                SecureRecordSetupRejectionCodes.FieldLockOtherWriter, FailureClass.QuarantineRequired },
            { "reader cannot read", dv =>
                {
                    dv.FieldPermissions.RemoveAll(p => p.ProfileId == dv.ReaderProfileId && p.EntityName == "sprk_project");
                },
                SecureRecordSetupRejectionCodes.FieldLockIncomplete, FailureClass.Resumable },
            { "writer grants nothing", dv => dv.FieldPermissions.RemoveAll(p => p.ProfileId == dv.WriterProfileId),
                SecureRecordSetupRejectionCodes.FieldLockIncomplete, FailureClass.Resumable },
            { "another profile may update the flag", dv =>
                    dv.FieldPermissions.Add(new SecureSetupFieldPermission(dv.AddProfile("Matter Admins"), "sprk_matter", 4, 0, 4)),
                SecureRecordSetupRejectionCodes.FieldLockOtherWriter, FailureClass.QuarantineRequired },
            { "root default team reads projects at Deep", dv =>
                {
                    var basicUser = dv.AddRole(dv.RootUnitId, "Spaarke Basic User");
                    var project = dv.TableReadPrivileges["sprk_project"][0];
                    dv.RolePrivileges[basicUser][project.Id] = (project.Name, "Deep");
                    dv.TeamRoles[dv.RootDefaultTeamId].Add(basicUser);
                },
                SecureRecordSetupRejectionCodes.RootDefaultTeamReachesSecureUnit, FailureClass.QuarantineRequired },

            // ---- S15–S18: the contact identity-binding profiles (INCOMING-141) ----
            { "identity-link reader profile missing", dv => dv.Profiles.Remove(SecureRecordSetupProcedure.IdentityLinkReaderProfileName),
                SecureRecordSetupRejectionCodes.FieldProfileUnresolved, FailureClass.Resumable },
            { "identity-link writer profile missing", dv => dv.Profiles.Remove(SecureRecordSetupProcedure.IdentityLinkWriterProfileName),
                SecureRecordSetupRejectionCodes.FieldProfileUnresolved, FailureClass.Resumable },
            { "two identity-link writer profiles", dv => dv.AddProfile(SecureRecordSetupProcedure.IdentityLinkWriterProfileName),
                SecureRecordSetupRejectionCodes.FieldProfileUnresolved, FailureClass.Resumable },
            { "a human in the identity-link writer profile", dv => dv.ProfileUsers[dv.LinkWriterProfileId].Add(Guid.NewGuid()),
                SecureRecordSetupRejectionCodes.IdentityLinkWriterHasOtherMember, FailureClass.QuarantineRequired },
            { "a BFF user plus a stranger in the identity-link writer profile", dv =>
                    dv.ProfileUsers[dv.LinkWriterProfileId].UnionWith([dv.BffAppUser, Guid.NewGuid()]),
                SecureRecordSetupRejectionCodes.IdentityLinkWriterHasOtherMember, FailureClass.QuarantineRequired },
            { "a team in the identity-link writer profile", dv => dv.ProfileTeams[dv.LinkWriterProfileId].Add(dv.RootDefaultTeamId),
                SecureRecordSetupRejectionCodes.IdentityLinkWriterHasOtherMember, FailureClass.QuarantineRequired },
            { "contact.sprk_externalobjectid not secured", dv =>
                    dv.SecuredColumns[FakeSecureRecordSetupDataverse.ColumnKey("contact", "sprk_externalobjectid")] = false,
                SecureRecordSetupRejectionCodes.IdentityLinkLockIncomplete, FailureClass.Resumable },
            { "systemuser.sprk_primarycontact absent", dv =>
                    dv.SecuredColumns.Remove(FakeSecureRecordSetupDataverse.ColumnKey("systemuser", "sprk_primarycontact")),
                SecureRecordSetupRejectionCodes.IdentityLinkLockIncomplete, FailureClass.Resumable },
            { "identity-link reader cannot read systemuser.sprk_primarycontact", dv =>
                    dv.ColumnPermissions("sprk_primarycontact").RemoveAll(p => p.ProfileId == dv.LinkReaderProfileId),
                SecureRecordSetupRejectionCodes.IdentityLinkLockIncomplete, FailureClass.Resumable },
            { "identity-link writer cannot update contact.sprk_externalobjectid", dv =>
                {
                    var permissions = dv.ColumnPermissions("sprk_externalobjectid");
                    permissions.RemoveAll(p => p.ProfileId == dv.LinkWriterProfileId);
                    permissions.Add(new SecureSetupFieldPermission(dv.LinkWriterProfileId, "contact", 4, 4, 0));
                },
                SecureRecordSetupRejectionCodes.IdentityLinkLockIncomplete, FailureClass.Resumable },
            { "identity-link writer grants on another table only", dv =>
                {
                    var permissions = dv.ColumnPermissions("sprk_externalobjectid");
                    permissions.RemoveAll(p => p.ProfileId == dv.LinkWriterProfileId);
                    permissions.Add(new SecureSetupFieldPermission(dv.LinkWriterProfileId, "sprk_externalparty", 4, 4, 4));
                },
                SecureRecordSetupRejectionCodes.IdentityLinkLockIncomplete, FailureClass.Resumable },
            { "another profile may create contact.sprk_externalobjectid", dv =>
                    dv.ColumnPermissions("sprk_externalobjectid")
                        .Add(new SecureSetupFieldPermission(dv.AddProfile("Contact Admins"), "contact", 4, 4, 0)),
                SecureRecordSetupRejectionCodes.IdentityLinkLockOtherWriter, FailureClass.QuarantineRequired },
            { "the identity-link READER profile may update systemuser.sprk_primarycontact", dv =>
                {
                    var permissions = dv.ColumnPermissions("sprk_primarycontact");
                    permissions.RemoveAll(p => p.ProfileId == dv.LinkReaderProfileId);
                    permissions.Add(new SecureSetupFieldPermission(dv.LinkReaderProfileId, "systemuser", 4, 0, 4));
                },
                SecureRecordSetupRejectionCodes.IdentityLinkLockOtherWriter, FailureClass.QuarantineRequired },

            // ---- S26: the invoice amounts and firm (task 268; ebilling task 166, EB-D-200) ----
            { "sprk_invoice.sprk_totalamount not secured", dv =>
                    dv.SecuredColumns[FakeSecureRecordSetupDataverse.ColumnKey("sprk_invoice", "sprk_totalamount")] = false,
                SecureRecordSetupRejectionCodes.InvoiceMoneyLockIncomplete, FailureClass.Resumable },
            { "sprk_invoice.sprk_vendororg absent (package before task 166)", dv =>
                    dv.SecuredColumns.Remove(FakeSecureRecordSetupDataverse.ColumnKey("sprk_invoice", "sprk_vendororg")),
                SecureRecordSetupRejectionCodes.InvoiceMoneyLockIncomplete, FailureClass.Resumable },
            { "Readers cannot read sprk_invoice.sprk_approvedtotal", dv =>
                    dv.ColumnPermissions("sprk_approvedtotal").RemoveAll(p => p.ProfileId == dv.ReaderProfileId),
                SecureRecordSetupRejectionCodes.InvoiceMoneyLockIncomplete, FailureClass.Resumable },
            { "Readers read 0 on sprk_invoice.sprk_feestotal", dv =>
                    Replace(dv, "sprk_feestotal", dv.ReaderProfileId, 0, 0, 0),
                SecureRecordSetupRejectionCodes.InvoiceMoneyLockIncomplete, FailureClass.Resumable },
            { "Writers grant nothing on sprk_invoice.sprk_expensestotal", dv =>
                    dv.ColumnPermissions("sprk_expensestotal").RemoveAll(p => p.ProfileId == dv.WriterProfileId),
                SecureRecordSetupRejectionCodes.InvoiceMoneyLockIncomplete, FailureClass.Resumable },
            { "Writers cannot read sprk_invoice.sprk_lineadjustmentstotal (0/4/4)", dv =>
                    Replace(dv, "sprk_lineadjustmentstotal", dv.WriterProfileId, 0, 4, 4),
                SecureRecordSetupRejectionCodes.InvoiceMoneyLockIncomplete, FailureClass.Resumable },
            { "Writers cannot create sprk_invoice.sprk_invoiceadjustmentstotal (4/0/4)", dv =>
                    Replace(dv, "sprk_invoiceadjustmentstotal", dv.WriterProfileId, 4, 0, 4),
                SecureRecordSetupRejectionCodes.InvoiceMoneyLockIncomplete, FailureClass.Resumable },
            { "Writers cannot update sprk_invoice.sprk_totalamount (4/4/0)", dv =>
                    Replace(dv, "sprk_totalamount", dv.WriterProfileId, 4, 4, 0),
                SecureRecordSetupRejectionCodes.InvoiceMoneyLockIncomplete, FailureClass.Resumable },
            { "Writers grant sprk_totalamount on another table only", dv =>
                {
                    var permissions = dv.ColumnPermissions("sprk_totalamount");
                    permissions.RemoveAll(p => p.ProfileId == dv.WriterProfileId);
                    permissions.Add(new SecureSetupFieldPermission(dv.WriterProfileId, "sprk_invoicecorrection", 4, 4, 4));
                },
                SecureRecordSetupRejectionCodes.InvoiceMoneyLockIncomplete, FailureClass.Resumable },
            { "the Readers profile may update sprk_invoice.sprk_approvedtotal (4/0/4)", dv =>
                    Replace(dv, "sprk_approvedtotal", dv.ReaderProfileId, 4, 0, 4),
                SecureRecordSetupRejectionCodes.InvoiceMoneyLockOtherWriter, FailureClass.QuarantineRequired },
            { "a look-alike 'System Administrator' profile (another id) may update sprk_invoice.sprk_totalamount", dv =>
                    dv.ColumnPermissions("sprk_totalamount").Add(new SecureSetupFieldPermission(
                        dv.AddProfile(SecureRecordSetupProcedure.SystemAdministratorProfileName), "sprk_invoice", 4, 0, 4)),
                SecureRecordSetupRejectionCodes.InvoiceMoneyLockOtherWriter, FailureClass.QuarantineRequired },
            // S14's path (row above: S26). The fake's name lookup ignores case only, so the look-alike carries the exact name: the
            // old by-name exemption returned both ids and excused it.
            { "a look-alike 'System Administrator' profile (another id) may update sprk_matter.sprk_issecure", dv =>
                    dv.FieldPermissions.Add(new SecureSetupFieldPermission(
                        dv.AddProfile(SecureRecordSetupProcedure.SystemAdministratorProfileName), "sprk_matter", 4, 0, 4)),
                SecureRecordSetupRejectionCodes.FieldLockOtherWriter, FailureClass.QuarantineRequired },
            { "another profile may create sprk_invoice.sprk_vendororg", dv =>
                    dv.ColumnPermissions("sprk_vendororg")
                        .Add(new SecureSetupFieldPermission(dv.AddProfile("Billing Admins"), "sprk_invoice", 4, 4, 0)),
                SecureRecordSetupRejectionCodes.InvoiceMoneyLockOtherWriter, FailureClass.QuarantineRequired },

            // ---- S27: the invoice-family links (task 270; unified-access-control-r2 #2799) ----
            { "sprk_invoice.sprk_matter not secured (SpaarkeMaster 1.3.1.0)", dv =>
                    dv.SecuredColumns[FakeSecureRecordSetupDataverse.ColumnKey("sprk_invoice", "sprk_matter")] = false,
                SecureRecordSetupRejectionCodes.InvoiceFamilyLockIncomplete, FailureClass.Resumable },
            { "sprk_externalidentifier.sprk_regardinginvoice absent", dv =>
                    dv.SecuredColumns.Remove(FakeSecureRecordSetupDataverse.ColumnKey("sprk_externalidentifier", "sprk_regardinginvoice")),
                SecureRecordSetupRejectionCodes.InvoiceFamilyLockIncomplete, FailureClass.Resumable },
            { "Readers cannot read sprk_invoicesubmission.sprk_regardingworkassignment", dv =>
                    dv.RemoveGrant("sprk_invoicesubmission", "sprk_regardingworkassignment", dv.ReaderProfileId),
                SecureRecordSetupRejectionCodes.InvoiceFamilyLockIncomplete, FailureClass.Resumable },
            { "Writers cannot update sprk_billingevent.sprk_invoice (4/4/0)", dv =>
                    dv.SetGrant("sprk_billingevent", "sprk_invoice", dv.WriterProfileId, 4, 4, 0),
                SecureRecordSetupRejectionCodes.InvoiceFamilyLockIncomplete, FailureClass.Resumable },
            { "Writers grant sprk_regardingmatter on the other family tables but not sprk_invoiceapproval", dv =>
                    dv.RemoveGrant("sprk_invoiceapproval", "sprk_regardingmatter", dv.WriterProfileId),
                SecureRecordSetupRejectionCodes.InvoiceFamilyLockIncomplete, FailureClass.Resumable },
            { "the Readers profile may update sprk_invoicecorrection.sprk_invoice (4/0/4)", dv =>
                    dv.SetGrant("sprk_invoicecorrection", "sprk_invoice", dv.ReaderProfileId, 4, 0, 4),
                SecureRecordSetupRejectionCodes.InvoiceFamilyLockOtherWriter, FailureClass.QuarantineRequired },
            { "a look-alike 'System Administrator' profile (another id) may update sprk_invoice.sprk_project", dv =>
                    dv.ColumnPermissions("sprk_project").Add(new SecureSetupFieldPermission(
                        dv.AddProfile(SecureRecordSetupProcedure.SystemAdministratorProfileName), "sprk_invoice", 4, 0, 4)),
                SecureRecordSetupRejectionCodes.InvoiceFamilyLockOtherWriter, FailureClass.QuarantineRequired },

            // ---- S28: the message-access columns (task 270; field-mapping task 054b) ----
            { "sprk_communication.sprk_sentby not secured", dv =>
                    dv.SecuredColumns[FakeSecureRecordSetupDataverse.ColumnKey("sprk_communication", "sprk_sentby")] = false,
                SecureRecordSetupRejectionCodes.MessageAccessLockIncomplete, FailureClass.Resumable },
            { "Writers cannot create sprk_communicationthread.sprk_threadtype (4/0/4)", dv =>
                    dv.SetGrant("sprk_communicationthread", "sprk_threadtype", dv.WriterProfileId, 4, 0, 4),
                SecureRecordSetupRejectionCodes.MessageAccessLockIncomplete, FailureClass.Resumable },
            { "the direct recipient is not secured", dv =>
                    dv.SecuredColumns[FakeSecureRecordSetupDataverse.ColumnKey("sprk_communication", "sprk_directrecipient")] = false,
                SecureRecordSetupRejectionCodes.MessageAccessLockIncomplete, FailureClass.Resumable },
            { "a private-context column is not secured", dv =>
                    dv.SecuredColumns[FakeSecureRecordSetupDataverse.ColumnKey("sprk_communication", "sprk_privatecontextmatter")] = false,
                SecureRecordSetupRejectionCodes.MessageAccessLockIncomplete, FailureClass.Resumable },
            { "the direct recipient is absent (SpaarkeMaster before 1.3.6.0)", dv =>
                    dv.RemoveColumn("sprk_communication", "sprk_directrecipient"),
                SecureRecordSetupRejectionCodes.MessageAccessLockIncomplete, FailureClass.Resumable },
            { "a private-context column is absent (SpaarkeMaster before 1.3.6.0)", dv =>
                    dv.RemoveColumn("sprk_communication", "sprk_privatecontextworkassignment"),
                SecureRecordSetupRejectionCodes.MessageAccessLockIncomplete, FailureClass.Resumable },
            { "the document-filing retry marker is not secured", dv =>
                    dv.SecuredColumns[FakeSecureRecordSetupDataverse.ColumnKey("sprk_communication", "sprk_documentfilingpending")] = false,
                SecureRecordSetupRejectionCodes.MessageAccessLockIncomplete, FailureClass.Resumable },
            { "the document-filing retry marker is absent (SpaarkeMaster before 1.3.7.0)", dv =>
                    dv.RemoveColumn("sprk_communication", "sprk_documentfilingpending"),
                SecureRecordSetupRejectionCodes.MessageAccessLockIncomplete, FailureClass.Resumable },
            { "another profile may create the document-filing retry marker", dv =>
                    dv.ColumnPermissions("sprk_documentfilingpending").Add(new SecureSetupFieldPermission(
                        dv.AddProfile("Mail Admins"), "sprk_communication", 4, 4, 0)),
                SecureRecordSetupRejectionCodes.MessageAccessLockOtherWriter, FailureClass.QuarantineRequired },
            { "another profile may update a private-context column", dv =>
                    dv.ColumnPermissions("sprk_privatecontextworkassignment").Add(new SecureSetupFieldPermission(
                        dv.AddProfile("Mail Admins"), "sprk_communication", 4, 0, 4)),
                SecureRecordSetupRejectionCodes.MessageAccessLockOtherWriter, FailureClass.QuarantineRequired },
            { "another profile may update sprk_communication.sprk_communicationthread", dv =>
                    dv.ColumnPermissions("sprk_communicationthread").Add(new SecureSetupFieldPermission(
                        dv.AddProfile("Mail Admins"), "sprk_communication", 4, 0, 4)),
                SecureRecordSetupRejectionCodes.MessageAccessLockOtherWriter, FailureClass.QuarantineRequired },
            { "another profile may create the direct recipient", dv =>
                    dv.ColumnPermissions("sprk_directrecipient").Add(new SecureSetupFieldPermission(
                        dv.AddProfile("Mail Admins"), "sprk_communication", 4, 4, 0)),
                SecureRecordSetupRejectionCodes.MessageAccessLockOtherWriter, FailureClass.QuarantineRequired },

            // ---- S19–S21: the standing-grant environment (ISS-020 / #1565) ----
            { "standing-grant profile missing", dv => dv.Profiles.Remove(SecureRecordSetupProcedure.StandingGrantProfileName),
                SecureRecordSetupRejectionCodes.FieldProfileUnresolved, FailureClass.Resumable },
            { "two standing-grant profiles", dv => dv.AddProfile(SecureRecordSetupProcedure.StandingGrantProfileName),
                SecureRecordSetupRejectionCodes.FieldProfileUnresolved, FailureClass.Resumable },
            { "contact.sprk_standinggrant not secured", dv =>
                    dv.SecuredColumns[FakeSecureRecordSetupDataverse.ColumnKey("contact", "sprk_standinggrant")] = false,
                SecureRecordSetupRejectionCodes.StandingGrantLockIncomplete, FailureClass.Resumable },
            { "contact.sprk_standinggrant absent", dv =>
                    dv.SecuredColumns.Remove(FakeSecureRecordSetupDataverse.ColumnKey("contact", "sprk_standinggrant")),
                SecureRecordSetupRejectionCodes.StandingGrantLockIncomplete, FailureClass.Resumable },
            { "standing-grant profile grants no Read", dv =>
                {
                    var permissions = dv.ColumnPermissions("sprk_standinggrant");
                    permissions.RemoveAll(p => p.ProfileId == dv.StandingGrantProfileId);
                    permissions.Add(new SecureSetupFieldPermission(dv.StandingGrantProfileId, "contact", 0, 4, 4));
                },
                SecureRecordSetupRejectionCodes.StandingGrantLockIncomplete, FailureClass.Resumable },
            { "standing-grant profile grants Read on another table only", dv =>
                {
                    var permissions = dv.ColumnPermissions("sprk_standinggrant");
                    permissions.RemoveAll(p => p.ProfileId == dv.StandingGrantProfileId);
                    permissions.Add(new SecureSetupFieldPermission(dv.StandingGrantProfileId, "sprk_externalparty", 4, 4, 4));
                },
                SecureRecordSetupRejectionCodes.StandingGrantLockIncomplete, FailureClass.Resumable },
            { "Standing Grant Administrators cannot create the standing grant (4/0/4)", dv =>
                    Replace(dv, SecureRecordSetupProcedure.StandingGrantColumn, dv.StandingGrantProfileId, 4, 0, 4),
                SecureRecordSetupRejectionCodes.StandingGrantLockIncomplete, FailureClass.Resumable },
            { "Standing Grant Administrators cannot update the standing grant (4/4/0)", dv =>
                    Replace(dv, SecureRecordSetupProcedure.StandingGrantColumn, dv.StandingGrantProfileId, 4, 4, 0),
                SecureRecordSetupRejectionCodes.StandingGrantLockIncomplete, FailureClass.Resumable },
            { "Readers may update the standing grant (4/0/4)", dv =>
                    dv.ColumnPermissions(SecureRecordSetupProcedure.StandingGrantColumn).Add(new SecureSetupFieldPermission(
                        dv.ReaderProfileId, SecureRecordSetupProcedure.StandingGrantTable, 4, 0, 4)),
                SecureRecordSetupRejectionCodes.StandingGrantLockOtherWriter, FailureClass.QuarantineRequired },
            { "Writers may update the standing grant (4/0/4)", dv =>
                    dv.ColumnPermissions(SecureRecordSetupProcedure.StandingGrantColumn).Add(new SecureSetupFieldPermission(
                        dv.WriterProfileId, SecureRecordSetupProcedure.StandingGrantTable, 4, 0, 4)),
                SecureRecordSetupRejectionCodes.StandingGrantLockOtherWriter, FailureClass.QuarantineRequired },
            { "another profile may create the standing grant (0/4/0)", dv =>
                    dv.ColumnPermissions(SecureRecordSetupProcedure.StandingGrantColumn).Add(new SecureSetupFieldPermission(
                        dv.AddProfile("Contact Admins"), SecureRecordSetupProcedure.StandingGrantTable, 0, 4, 0)),
                SecureRecordSetupRejectionCodes.StandingGrantLockOtherWriter, FailureClass.QuarantineRequired },
            { "another profile may only update the standing grant (0/0/4)", dv =>
                    dv.ColumnPermissions(SecureRecordSetupProcedure.StandingGrantColumn).Add(new SecureSetupFieldPermission(
                        dv.AddProfile("Contact Admins"), SecureRecordSetupProcedure.StandingGrantTable, 0, 0, 4)),
                SecureRecordSetupRejectionCodes.StandingGrantLockOtherWriter, FailureClass.QuarantineRequired },
            { "Access Administrator role missing from the root unit", dv => dv.Roles.RemoveAll(r => r.Id == dv.AccessAdministratorRoleId),
                SecureRecordSetupRejectionCodes.NoAccessEntryRolesIncomplete, FailureClass.Resumable },
            { "Core User role missing from the root unit", dv => dv.Roles.RemoveAll(r => r.Id == dv.CoreUserRoleId),
                SecureRecordSetupRejectionCodes.NoAccessEntryRolesIncomplete, FailureClass.Resumable },
            { "Access Administrator reads entries only at Basic", dv =>
                    dv.RolePrivileges[dv.AccessAdministratorRoleId][dv.NoAccessEntryReadPrivilegeId] = ("prvReadsprk_noaccessentry", "Basic"),
                SecureRecordSetupRejectionCodes.NoAccessEntryRolesIncomplete, FailureClass.Resumable },
            { "Access Administrator lacks Read on entries", dv => dv.RolePrivileges[dv.AccessAdministratorRoleId].Clear(),
                SecureRecordSetupRejectionCodes.NoAccessEntryRolesIncomplete, FailureClass.Resumable },
            { "Core User still reads entries (task 154 not applied)", dv =>
                    dv.RolePrivileges[dv.CoreUserRoleId][dv.NoAccessEntryReadPrivilegeId] = ("prvReadsprk_noaccessentry", "Global"),
                SecureRecordSetupRejectionCodes.NoAccessEntryRolesIncomplete, FailureClass.Resumable },

            // ---- S22: the external-invite columns' locks (ISS-025 / #1803) ----
            { "contact.sprk_externalinvitedon not secured", dv =>
                    dv.SecuredColumns[FakeSecureRecordSetupDataverse.ColumnKey("contact", "sprk_externalinvitedon")] = false,
                SecureRecordSetupRejectionCodes.InviteMarkerLockIncomplete, FailureClass.Resumable },
            { "contact.sprk_externalinvitedon absent (it ships in 1.2.2.0)", dv =>
                    dv.SecuredColumns.Remove(FakeSecureRecordSetupDataverse.ColumnKey("contact", "sprk_externalinvitedon")),
                SecureRecordSetupRejectionCodes.InviteMarkerLockIncomplete, FailureClass.Resumable },
            { "Writers cannot update contact.sprk_externalinvitedon", dv =>
                {
                    var permissions = dv.ColumnPermissions("sprk_externalinvitedon");
                    permissions.RemoveAll(p => p.ProfileId == dv.WriterProfileId);
                    permissions.Add(new SecureSetupFieldPermission(dv.WriterProfileId, "contact", 4, 4, 0));
                },
                SecureRecordSetupRejectionCodes.InviteMarkerLockIncomplete, FailureClass.Resumable },
            { "Writers have no row on contact.sprk_externalinvitedon", dv =>
                    dv.ColumnPermissions("sprk_externalinvitedon").RemoveAll(p => p.ProfileId == dv.WriterProfileId),
                SecureRecordSetupRejectionCodes.InviteMarkerLockIncomplete, FailureClass.Resumable },
            { "Readers cannot read contact.sprk_externalinvitedon", dv =>
                    dv.ColumnPermissions("sprk_externalinvitedon").RemoveAll(p => p.ProfileId == dv.ReaderProfileId),
                SecureRecordSetupRejectionCodes.InviteMarkerLockIncomplete, FailureClass.Resumable },
            { "Readers may update contact.sprk_externalinvitedon", dv =>
                {
                    var permissions = dv.ColumnPermissions("sprk_externalinvitedon");
                    permissions.RemoveAll(p => p.ProfileId == dv.ReaderProfileId);
                    permissions.Add(new SecureSetupFieldPermission(dv.ReaderProfileId, "contact", 4, 0, 4));
                },
                SecureRecordSetupRejectionCodes.InviteMarkerLockOtherWriter, FailureClass.QuarantineRequired },
            { "another profile may create contact.sprk_externalinvitedon", dv =>
                    dv.ColumnPermissions("sprk_externalinvitedon")
                        .Add(new SecureSetupFieldPermission(dv.AddProfile("Contact Admins"), "contact", 4, 4, 0)),
                SecureRecordSetupRejectionCodes.InviteMarkerLockOtherWriter, FailureClass.QuarantineRequired },
            { "contact.sprk_externalinvitecodehash present but not secured", dv =>
                {
                    dv.AddInviteCodeHash();
                    dv.SecuredColumns[FakeSecureRecordSetupDataverse.ColumnKey("contact", "sprk_externalinvitecodehash")] = false;
                },
                SecureRecordSetupRejectionCodes.InviteCodeHashLockIncomplete, FailureClass.Resumable },
            { "Writers cannot update contact.sprk_externalinvitecodehash", dv =>
                {
                    dv.AddInviteCodeHash();
                    var permissions = dv.ColumnPermissions("sprk_externalinvitecodehash");
                    permissions.RemoveAll(p => p.ProfileId == dv.WriterProfileId);
                    permissions.Add(new SecureSetupFieldPermission(dv.WriterProfileId, "contact", 4, 4, 0));
                },
                SecureRecordSetupRejectionCodes.InviteCodeHashLockIncomplete, FailureClass.Resumable },
            { "Readers can READ contact.sprk_externalinvitecodehash", dv =>
                {
                    dv.AddInviteCodeHash();
                    dv.ColumnPermissions("sprk_externalinvitecodehash")
                        .Add(new SecureSetupFieldPermission(dv.ReaderProfileId, "contact", 4, 0, 0));
                },
                SecureRecordSetupRejectionCodes.InviteCodeHashLockOtherAccess, FailureClass.QuarantineRequired },
            { "Readers can update contact.sprk_externalinvitecodehash (0/0/4)", dv =>
                {
                    dv.AddInviteCodeHash();
                    dv.ColumnPermissions("sprk_externalinvitecodehash")
                        .Add(new SecureSetupFieldPermission(dv.ReaderProfileId, "contact", 0, 0, 4));
                },
                SecureRecordSetupRejectionCodes.InviteCodeHashLockOtherAccess, FailureClass.QuarantineRequired },
            { "another profile can read contact.sprk_externalinvitecodehash", dv =>
                {
                    dv.AddInviteCodeHash();
                    dv.ColumnPermissions("sprk_externalinvitecodehash")
                        .Add(new SecureSetupFieldPermission(dv.AddProfile("Contact Admins"), "contact", 4, 0, 0));
                },
                SecureRecordSetupRejectionCodes.InviteCodeHashLockOtherAccess, FailureClass.QuarantineRequired },
            { "contact.sprk_externalinvitecodehash is audited", dv =>
                {
                    dv.AddInviteCodeHash();
                    dv.ColumnExposure[FakeSecureRecordSetupDataverse.ColumnKey("contact", "sprk_externalinvitecodehash")] =
                        new SecureSetupAttributeExposure(IsAuditEnabled: true, IsValidForAdvancedFind: false);
                },
                SecureRecordSetupRejectionCodes.InviteCodeHashExposureOn, FailureClass.Resumable },
            { "contact.sprk_externalinvitecodehash is valid for Advanced Find", dv =>
                {
                    dv.AddInviteCodeHash();
                    dv.ColumnExposure[FakeSecureRecordSetupDataverse.ColumnKey("contact", "sprk_externalinvitecodehash")] =
                        new SecureSetupAttributeExposure(IsAuditEnabled: false, IsValidForAdvancedFind: true);
                },
                SecureRecordSetupRejectionCodes.InviteCodeHashExposureOn, FailureClass.Resumable },
            { "contact.sprk_externalinvitecodehash is audited AND valid for Advanced Find", dv =>
                {
                    dv.AddInviteCodeHash();
                    dv.ColumnExposure[FakeSecureRecordSetupDataverse.ColumnKey("contact", "sprk_externalinvitecodehash")] =
                        new SecureSetupAttributeExposure(IsAuditEnabled: true, IsValidForAdvancedFind: true);
                },
                SecureRecordSetupRejectionCodes.InviteCodeHashExposureOn, FailureClass.Resumable },

            // ---- S19 (#2317): the access level's lock ----
            { "contact.sprk_accesspermissiongrant not secured", dv =>
                    dv.SecuredColumns[LevelKey] = false,
                SecureRecordSetupRejectionCodes.AccessLevelLockIncomplete, FailureClass.Resumable },
            { "contact.sprk_accesspermissiongrant absent", dv => dv.SecuredColumns.Remove(LevelKey),
                SecureRecordSetupRejectionCodes.AccessLevelLockIncomplete, FailureClass.Resumable },
            { "Standing Grant Administrators cannot create the access level", dv =>
                    Replace(dv, Level, dv.StandingGrantProfileId, 4, 0, 4),
                SecureRecordSetupRejectionCodes.AccessLevelLockIncomplete, FailureClass.Resumable },
            { "Readers cannot read the access level", dv =>
                    dv.ColumnPermissions(Level).RemoveAll(p => p.ProfileId == dv.ReaderProfileId),
                SecureRecordSetupRejectionCodes.AccessLevelLockIncomplete, FailureClass.Resumable },
            { "Writers cannot update the access level", dv => Replace(dv, Level, dv.WriterProfileId, 4, 0, 0),
                SecureRecordSetupRejectionCodes.AccessLevelLockIncomplete, FailureClass.Resumable },
            { "Readers may update the access level (4/0/4)", dv => Replace(dv, Level, dv.ReaderProfileId, 4, 0, 4),
                SecureRecordSetupRejectionCodes.AccessLevelLockOtherWriter, FailureClass.QuarantineRequired },
            { "another profile may create the access level", dv =>
                    dv.ColumnPermissions(Level).Add(new SecureSetupFieldPermission(
                        dv.AddProfile("Contact Admins"), SecureRecordSetupProcedure.StandingGrantTable, 4, 4, 0)),
                SecureRecordSetupRejectionCodes.AccessLevelLockOtherWriter, FailureClass.QuarantineRequired },
            { "another profile may only update the access level (0/0/4)", dv =>
                    dv.ColumnPermissions(Level).Add(new SecureSetupFieldPermission(
                        dv.AddProfile("Contact Admins"), SecureRecordSetupProcedure.StandingGrantTable, 0, 0, 4)),
                SecureRecordSetupRejectionCodes.AccessLevelLockOtherWriter, FailureClass.QuarantineRequired },

            // ---- S22 (#2317): the BFF-only columns and the removed-on marker, once they ship ----
            { "contact.sprk_externalinvitedemailhash present but not secured", dv =>
                {
                    dv.AddBffOnlyColumns();
                    dv.SecuredColumns[InviteKey(SecureRecordSetupProcedure.InvitedEmailHashColumn)] = false;
                },
                SecureRecordSetupRejectionCodes.BffOnlyColumnLockIncomplete, FailureClass.Resumable },
            { "Writers cannot update contact.sprk_externalinvitedtenantid", dv =>
                {
                    dv.AddBffOnlyColumns();
                    Replace(dv, SecureRecordSetupProcedure.InvitedTenantIdColumn, dv.WriterProfileId, 4, 4, 0);
                },
                SecureRecordSetupRejectionCodes.BffOnlyColumnLockIncomplete, FailureClass.Resumable },
            { "Readers can READ contact.sprk_externalinvitedemailhash", dv =>
                {
                    dv.AddBffOnlyColumns();
                    dv.ColumnPermissions(SecureRecordSetupProcedure.InvitedEmailHashColumn).Add(new SecureSetupFieldPermission(
                        dv.ReaderProfileId, SecureRecordSetupProcedure.InviteTable, 4, 0, 0));
                },
                SecureRecordSetupRejectionCodes.BffOnlyColumnLockOtherAccess, FailureClass.QuarantineRequired },
            { "another profile can read contact.sprk_externalinvitedtenantid", dv =>
                {
                    dv.AddBffOnlyColumns();
                    dv.ColumnPermissions(SecureRecordSetupProcedure.InvitedTenantIdColumn).Add(new SecureSetupFieldPermission(
                        dv.AddProfile("Contact Admins"), SecureRecordSetupProcedure.InviteTable, 4, 0, 0));
                },
                SecureRecordSetupRejectionCodes.BffOnlyColumnLockOtherAccess, FailureClass.QuarantineRequired },
            { "contact.sprk_externalaccessremovedon present but not secured", dv =>
                {
                    dv.AddBffOnlyColumns();
                    dv.SecuredColumns[InviteKey(SecureRecordSetupProcedure.AccessRemovedOnColumn)] = false;
                },
                SecureRecordSetupRejectionCodes.AccessRemovedOnLockIncomplete, FailureClass.Resumable },
            { "Readers cannot read contact.sprk_externalaccessremovedon", dv =>
                {
                    dv.AddBffOnlyColumns();
                    dv.ColumnPermissions(SecureRecordSetupProcedure.AccessRemovedOnColumn).RemoveAll(p => p.ProfileId == dv.ReaderProfileId);
                },
                SecureRecordSetupRejectionCodes.AccessRemovedOnLockIncomplete, FailureClass.Resumable },
            { "Readers may update contact.sprk_externalaccessremovedon", dv =>
                {
                    dv.AddBffOnlyColumns();
                    Replace(dv, SecureRecordSetupProcedure.AccessRemovedOnColumn, dv.ReaderProfileId, 4, 0, 4);
                },
                SecureRecordSetupRejectionCodes.AccessRemovedOnLockOtherWriter, FailureClass.QuarantineRequired },
            { "another profile may create contact.sprk_externalaccessremovedon", dv =>
                {
                    dv.AddBffOnlyColumns();
                    dv.ColumnPermissions(SecureRecordSetupProcedure.AccessRemovedOnColumn).Add(new SecureSetupFieldPermission(
                        dv.AddProfile("Contact Admins"), SecureRecordSetupProcedure.InviteTable, 4, 4, 0));
                },
                SecureRecordSetupRejectionCodes.AccessRemovedOnLockOtherWriter, FailureClass.QuarantineRequired },
        };
        return data;
    }

    // #2317 helpers.
    private const string Level = SecureRecordSetupProcedure.AccessLevelColumn;

    private static readonly string LevelKey =
        FakeSecureRecordSetupDataverse.ColumnKey(SecureRecordSetupProcedure.StandingGrantTable, Level);

    private static string InviteKey(string column) => FakeSecureRecordSetupDataverse.ColumnKey(SecureRecordSetupProcedure.InviteTable, column);

    /// <summary>Replaces the row of <paramref name="profileId"/> on <paramref name="column"/> with read/create/update as given.</summary>
    private static void Replace(FakeSecureRecordSetupDataverse dv, string column, Guid profileId, int read, int create, int update)
    {
        var permissions = dv.ColumnPermissions(column);
        var table = permissions.First(p => p.ProfileId == profileId).EntityName;
        permissions.RemoveAll(p => p.ProfileId == profileId);
        permissions.Add(new SecureSetupFieldPermission(profileId, table, read, create, update));
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task EachRefusal_HasItsCodeAndClass_AndWritesNothing(
        string because, Action<FakeSecureRecordSetupDataverse> arrange, string code, FailureClass failureClass)
    {
        var dv = NewEnv();
        arrange(dv);

        var refused = Refused(await RunAsync(dv), code, failureClass);

        refused.Diagnostic.Should().NotBeNullOrWhiteSpace(because);
        refused.Actions.Should().BeEmpty(because);
        dv.Writes.Should().BeEmpty($"{because}: every refusal comes before the first write");
    }

    [Fact]
    public async Task CustomerUnit_ThatIsTheRoot_IsRefused_QuarantineRequired_WithoutWriting()
    {
        var dv = NewEnv();

        var refused = Refused(await RunAsync(dv, customerUnit: dv.RootUnitId),
            SecureRecordSetupRejectionCodes.CustomerBusinessUnitWrongParent, FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain("it is the root");
        dv.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("exact name")]
    [InlineData("other casing")]
    [InlineData("accent variant")]
    public async Task CustomerUnit_ThatDataverseFindsForTheSecureName_IsRefusedById_WithoutWriting(string variant)
    {
        // Must fire: a fresh stamp where H10 created the customer's unit under a name Dataverse cannot tell apart from the
        // Secure Record name (no Secure Record unit existed yet for H10 to compare against). S1's lookup finds the
        // CUSTOMER's unit; S1 refuses by id — naming the real cause — before S2 or any write.
        var customerName = variant switch
        {
            "exact name" => Set.BusinessUnitName,
            "other casing" => Set.BusinessUnitName.ToUpperInvariant(),
            _ => AccentVariant(Set.BusinessUnitName),
        };
        if (variant == "accent variant")
        {
            customerName.Should().NotBe(Set.BusinessUnitName, "the accent variant must really differ from the configured name");
            string.Equals(customerName, Set.BusinessUnitName, StringComparison.OrdinalIgnoreCase)
                .Should().BeFalse("OrdinalIgnoreCase — the old code-side comparison — does not see the collision");
        }
        var dv = NewEnv();
        dv.Units.RemoveAll(u => u.Id == dv.CustomerUnitId);
        dv.Units.Add(new SecureSetupBusinessUnit(dv.CustomerUnitId, customerName, dv.RootUnitId));

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.BusinessUnitIsCustomerUnit, FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(dv.CustomerUnitId.ToString()).And.Contain("without case or accents");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task CustomerUnit_AccentVariantName_WhenTheSecureUnitAlsoExists_IsRefusedAsTheCustomersUnit_WithoutWriting()
    {
        // Dataverse finds both units for the Secure Record name; one is the customer's — the refusal names that cause
        // (QuarantineRequired), not a generic "rename one" ambiguity.
        var dv = NewEnv();
        dv.Units.Add(new SecureSetupBusinessUnit(Guid.NewGuid(), Set.BusinessUnitName, dv.RootUnitId));
        dv.Units.RemoveAll(u => u.Id == dv.CustomerUnitId);
        dv.Units.Add(new SecureSetupBusinessUnit(dv.CustomerUnitId, AccentVariant(Set.BusinessUnitName), dv.RootUnitId));

        Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.BusinessUnitIsCustomerUnit, FailureClass.QuarantineRequired)
            .Diagnostic.Should().Contain(dv.CustomerUnitId.ToString());
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task SecureUnitLookup_Fault_FailsClosed_WithoutWriting()
    {
        var dv = NewEnv();
        dv.Fault = member => member == nameof(ISecureRecordSetupDataverse.FindBusinessUnitsByNameAsync)
            ? new SecureRecordSetupDataverseException(SecureRecordSetupFaultKind.Other, "simulated Dataverse 503")
            : null;

        var act = () => RunAsync(dv);

        // The fault propagates (the handler maps it to a failure) — never read as "no Secure Record unit, create one".
        await act.Should().ThrowAsync<SecureRecordSetupDataverseException>();
        dv.Writes.Should().BeEmpty();
    }

    /// <summary>The configured name with its first Latin vowel accented ("Secure Record" → "Sécure Record").</summary>
    private static string AccentVariant(string name)
    {
        var index = name.IndexOfAny(['e', 'a', 'o', 'u', 'i']);
        index.Should().BeGreaterThanOrEqualTo(0, "the Secure Record name needs a vowel to accent");
        var accented = name[index] switch { 'e' => 'é', 'a' => 'á', 'o' => 'ó', 'u' => 'ú', _ => 'í' };
        return name[..index] + accented + name[(index + 1)..];
    }

    [Fact]
    public async Task SystemAdministratorProfile_MayWriteTheFlag_OwnerDecisionF4()
    {
        var dv = NewEnv();   // NewEnvironment grants the System Administrator profile read/create/update

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();
    }

    // ------------------------------------------------------------ S22: the external-invite columns (ISS-025 / #1803)

    private const string CodeHashAbsentNote = "absent — ships in a later SpaarkeMaster release";

    [Fact]
    public async Task InviteColumns_CodeHashAbsent_Passes_AndRecordsTheAbsentOutcome_WithoutWriting()
    {
        var dv = NewEnv();   // SpaarkeMaster 1.2.2.0: sprk_externalinvitedon shipped and locked, the code hash not there yet

        var applied = (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>().Subject;

        applied.State.Notes.Should().ContainSingle(n => n.Contains("sprk_externalinvitecodehash", StringComparison.Ordinal)
                                                       && n.Contains(CodeHashAbsentNote, StringComparison.Ordinal));
        dv.Writes.Should().NotContain(w => w.Contains("invite", StringComparison.OrdinalIgnoreCase), "S22 verifies, never writes");
    }

    [Fact]
    public async Task InviteColumns_BothCorrect_Pass_WithNoReadersRowOnTheCodeHash()
    {
        var dv = NewEnv();
        dv.AddInviteCodeHash();   // the platform System Administrator profile also holds 4/4/4 (exempt)

        var applied = (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>().Subject;

        var codeHashNotes = applied.State.Notes!
            .Where(n => n.Contains(SecureRecordSetupProcedure.InviteCodeHashColumn, StringComparison.Ordinal)).ToArray();
        codeHashNotes.Should().ContainSingle().Which.Should().Contain("present, secured");
        codeHashNotes.Should().NotContain(n => n.Contains("absent", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InviteCodeHash_AuditAndAdvancedFindOff_Passes_AndTheNoteSaysSo()
    {
        var dv = NewEnv();
        dv.AddInviteCodeHash();
        dv.ColumnExposure[FakeSecureRecordSetupDataverse.ColumnKey("contact", "sprk_externalinvitecodehash")] =
            new SecureSetupAttributeExposure(IsAuditEnabled: false, IsValidForAdvancedFind: false);

        var applied = (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>().Subject;

        applied.State.Notes!.Should().ContainSingle(n => n.Contains(SecureRecordSetupProcedure.InviteCodeHashColumn, StringComparison.Ordinal))
            .Which.Should().Contain("auditing and Advanced Find off");
        dv.Writes.Should().NotContain(w => w.Contains("invite", StringComparison.OrdinalIgnoreCase), "S22 verifies, never changes a column");
    }

    [Theory]
    [InlineData(true, false, "IsAuditEnabled=True, IsValidForAdvancedFind=False")]
    [InlineData(false, true, "IsAuditEnabled=False, IsValidForAdvancedFind=True")]
    public async Task InviteCodeHash_AuditOrAdvancedFindOn_IsRefused_NamingTheColumnTheValuesAndTheRemedy_WritingNothing(
        bool audit, bool find, string expectedValues)
    {
        var dv = NewEnv();
        dv.AddInviteCodeHash();
        dv.ColumnExposure[FakeSecureRecordSetupDataverse.ColumnKey("contact", "sprk_externalinvitecodehash")] =
            new SecureSetupAttributeExposure(audit, find);

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.InviteCodeHashExposureOn, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain("contact.sprk_externalinvitecodehash").And.Contain(expectedValues)
            .And.Contain("Set-ExternalInviteCodeHashSchema.ps1 -Apply").And.Contain("H7b changes no column setting");
        // The only remedy is the script: a SpaarkeMaster import (H6) skips an unchanged version and cannot clear a hand-set value.
        refused.Diagnostic.Should().NotContain("import SpaarkeMaster (H6)");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task InviteCodeHash_Absent_NeverReadsItsAuditOrAdvancedFindSettings()
    {
        var dv = NewEnv();   // the column is not in the environment
        dv.ColumnExposure[FakeSecureRecordSetupDataverse.ColumnKey("contact", "sprk_externalinvitecodehash")] =
            new SecureSetupAttributeExposure(true, true);   // would refuse if read

        var applied = (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>().Subject;

        applied.State.Notes.Should().ContainSingle(n => n.Contains("sprk_externalinvitecodehash", StringComparison.Ordinal)
                                                       && n.Contains(CodeHashAbsentNote, StringComparison.Ordinal));
    }

    [Fact]
    public async Task InviteCodeHash_AuditOnButNotSecured_StillReportsTheSecurityLockFirst()
    {
        // Order: the existing locks are checked first, so an environment that is wrong in both ways gets the established code.
        var dv = NewEnv();
        dv.AddInviteCodeHash();
        dv.SecuredColumns[FakeSecureRecordSetupDataverse.ColumnKey("contact", "sprk_externalinvitecodehash")] = false;
        dv.ColumnExposure[FakeSecureRecordSetupDataverse.ColumnKey("contact", "sprk_externalinvitecodehash")] =
            new SecureSetupAttributeExposure(true, true);

        Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.InviteCodeHashLockIncomplete, FailureClass.Resumable);
    }

    [Fact]
    public async Task InviteCodeHash_ExposureReadFault_Propagates_NeverTreatedAsOff()
    {
        var dv = NewEnv();
        dv.AddInviteCodeHash();
        var codeHashKey = FakeSecureRecordSetupDataverse.ColumnKey("contact", "sprk_externalinvitecodehash");
        var securedReads = 0;
        // The IsSecured read answers; the exposure read (the next call for the same key) faults.
        dv.ColumnReadFault = key => key.Equals(codeHashKey, StringComparison.OrdinalIgnoreCase) && ++securedReads > 1
            ? new SecureRecordSetupDataverseException(SecureRecordSetupFaultKind.Other, "503")
            : null;

        var act = () => RunAsync(dv);

        await act.Should().ThrowAsync<SecureRecordSetupDataverseException>("a failed read is not 'both off'");
        dv.Writes.Should().BeEmpty();
    }

    // ------------------------------------------------------------ S19/S22 (#2317): access level, BFF-only columns, removed-on

    [Fact]
    public async Task AccessLevel_AsShipped_Passes_TheReadersProfileMayRead_AndSystemAdministratorIsExempt()
    {
        var dv = NewEnv();   // Standing Grant Administrators 4/4/4, Readers 4/0/0, Writers 4/0/4, System Administrator 4/4/4

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();
        dv.Writes.Should().NotContain(w => w.Contains(Level, StringComparison.OrdinalIgnoreCase), "S19 verifies the lock, never writes it");
    }

    [Fact]
    public async Task StandingGrant_AsShipped_Passes_TheReadersProfileMayRead_AndSystemAdministratorIsExempt()
    {
        var dv = NewEnv();   // Standing Grant Administrators 4/4/4
        var standing = dv.ColumnPermissions(SecureRecordSetupProcedure.StandingGrantColumn);
        standing.Add(new SecureSetupFieldPermission(dv.SystemAdministratorProfileId, SecureRecordSetupProcedure.StandingGrantTable, 4, 4, 4));
        standing.Add(new SecureSetupFieldPermission(dv.ReaderProfileId, SecureRecordSetupProcedure.StandingGrantTable, 4, 0, 0));
        // A grant on the same column name on another table is not this column's lock.
        standing.Add(new SecureSetupFieldPermission(dv.AddProfile("Contact Admins"), "sprk_externalparty", 4, 4, 4));

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();
        dv.Writes.Should().NotContain(w => w.Contains(SecureRecordSetupProcedure.StandingGrantColumn, StringComparison.OrdinalIgnoreCase),
            "S19 verifies the lock, never writes it");
    }

    [Fact]
    public async Task StandingGrantOtherWriter_NamesTheProfile_AndTheRule()
    {
        var dv = NewEnv();
        var admins = dv.AddProfile("Contact Admins");
        dv.ColumnPermissions(SecureRecordSetupProcedure.StandingGrantColumn).Add(new SecureSetupFieldPermission(
            admins, SecureRecordSetupProcedure.StandingGrantTable, 0, 0, 4));

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.StandingGrantLockOtherWriter,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(admins.ToString()).And.Contain("contact.sprk_standinggrant")
            .And.Contain("Only Standing Grant Administrators and System Administrator may create or update the standing grant");
    }

    // ------------------------------------------------------------ S26: the invoice amounts and firm (task 268)

    [Fact]
    public async Task InvoiceMoneyLock_OnAPackageBeforeTask166_IsRefusedResumable_NamingTheColumnAndTheRemedy()
    {
        // Must fire: a stamp whose SpaarkeMaster predates ebilling task 166 — the seven columns exist unsecured with no
        // profile rows. A BFF from master would run there while any user could set an invoice's total or firm.
        var dv = NewEnv();
        foreach (var column in SecureRecordSetupProcedure.InvoiceMoneyColumns)
        {
            dv.SecuredColumns[FakeSecureRecordSetupDataverse.ColumnKey(SecureRecordSetupProcedure.InvoiceMoneyTable, column)] = false;
            dv.ColumnPermissions(column).Clear();
        }

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.InvoiceMoneyLockIncomplete, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain("sprk_invoice.sprk_totalamount").And.Contain("IsSecured=False")
            .And.Contain("scripts/ebilling/Set-EbillingInvoiceMoneyFieldSecurity.ps1").And.Contain("Nothing was written")
            .And.Contain("Only where H7b has completed on this environment before");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task InvoiceMoneyLock_OtherWriter_IsQuarantined_NamingTheProfile()
    {
        var dv = NewEnv();
        var billingAdmins = dv.AddProfile("Billing Admins");
        dv.ColumnPermissions("sprk_approvedtotal")
            .Add(new SecureSetupFieldPermission(billingAdmins, SecureRecordSetupProcedure.InvoiceMoneyTable, 4, 0, 4));

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.InvoiceMoneyLockOtherWriter,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(billingAdmins.ToString()).And.Contain("sprk_invoice.sprk_approvedtotal");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task InvoiceMoneyLock_SystemAdministratorAndAWriterOnAnotherTable_DoNotRefuse()
    {
        // Must not fire: the platform's System Administrator profile writes every secured column (owner decision F4, seeded
        // by NewEnvironment), and a profile writing a column of the SAME NAME on another table is no invoice writer.
        var dv = NewEnv();
        dv.ColumnPermissions("sprk_totalamount")
            .Add(new SecureSetupFieldPermission(dv.AddProfile("Correction Admins"), "sprk_invoicecorrection", 4, 4, 4));

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();
    }

    // ------------------------------------------------------------ S27/S28: invoice-family links and message access (task 270)

    [Fact]
    public async Task InvoiceFamilyLock_OnSpaarkeMaster1310_IsRefusedResumable_NamingTheColumnAndTheRemedy()
    {
        // Must fire: SpaarkeMaster 1.3.1.0 ships the 24 columns unsecured with no profile rows. A BFF from master would run
        // where any user could re-file an invoice-family row past the BFF's checks (#2799).
        var dv = NewEnv();
        foreach (var (table, column) in SecureRecordSetupProcedure.InvoiceFamilyLinkColumns)
        {
            dv.SecuredColumns[FakeSecureRecordSetupDataverse.ColumnKey(table, column)] = false;
            dv.ColumnPermissions(column).RemoveAll(p => string.Equals(p.EntityName, table, StringComparison.OrdinalIgnoreCase));
        }

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.InvoiceFamilyLockIncomplete, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain("sprk_billingevent.sprk_invoice").And.Contain("IsSecured=False")
            .And.Contain("re-file an invoice-family row").And.Contain("scripts/Set-InvoiceFamilyFieldSecurity.ps1")
            .And.Contain("Only where H7b has completed on this environment before").And.Contain("import SpaarkeMaster 1.3.2.0 or later")
            .And.Contain("Nothing was written");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task InvoiceFamilyLock_OtherWriter_IsQuarantined_NamingTheProfileAndTheColumn()
    {
        var dv = NewEnv();
        var billingAdmins = dv.AddProfile("Billing Admins");
        dv.ColumnPermissions("sprk_supersedesinvoice")
            .Add(new SecureSetupFieldPermission(billingAdmins, "sprk_invoice", 4, 4, 0));

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.InvoiceFamilyLockOtherWriter,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(billingAdmins.ToString()).And.Contain("sprk_invoice.sprk_supersedesinvoice")
            .And.Contain("#2799");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task InvoiceFamilyAndMessageLocks_AWriterOnASameNamedColumnOfAnotherTable_DoesNotRefuse()
    {
        // Must not fire: sprk_matter / sprk_invoice / sprk_communicationthread are common column names; a profile writing one
        // on a table outside the lock (here sprk_event, sprk_document) is no writer of the locked column.
        var dv = NewEnv();
        var other = dv.AddProfile("Event Admins");
        dv.ColumnPermissions("sprk_matter").Add(new SecureSetupFieldPermission(other, "sprk_event", 4, 4, 4));
        dv.ColumnPermissions("sprk_invoice").Add(new SecureSetupFieldPermission(other, "sprk_document", 4, 4, 4));
        dv.ColumnPermissions("sprk_communicationthread").Add(new SecureSetupFieldPermission(other, "sprk_document", 4, 4, 4));

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();
    }

    [Fact]
    public async Task MessageAccessLock_AllNineColumnsWhole_Passes_WithoutAMessageAccessNote()
    {
        // Must not fire: SpaarkeMaster 1.3.7.0 ships all nine columns with the whole lock (NewEnv's shape).
        var applied = (await RunAsync(NewEnv())).Should().BeOfType<SecureRecordSetupOutcome.Applied>().Subject;

        applied.State.Notes.Should().NotContain(n => n.Contains("sprk_communication", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("sprk_directrecipient")]
    [InlineData("sprk_privatecontextmatter")]
    [InlineData("sprk_privatecontextproject")]
    [InlineData("sprk_privatecontextworkassignment")]
    public async Task MessageAccessLock_AColumnFrom1360Absent_IsRefused_NamingTheColumnAndTheRelease(string column)
    {
        // Must fire (#3729): an environment on a SpaarkeMaster before 1.3.6.0 lacks the column. S28 once noted that and
        // passed; it now requires the column, so the stamp stops until the release that creates and locks it is imported.
        var dv = NewEnv();
        dv.RemoveColumn("sprk_communication", column);

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.MessageAccessLockIncomplete, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain($"sprk_communication.{column}").And.Contain("IsSecured=(no such column)")
            .And.Contain($"sprk_communication.{column} does not exist in this environment")
            .And.Contain("import it by hand with scripts/solution-authoring/Import-SpaarkeMasterPackage.ps1")
            .And.Contain("then RESUME this run").And.Contain("Do not start a new run").And.Contain("Nothing was written");
        // F2: an absent column is not described as a weak lock.
        refused.Diagnostic.Should().NotContain("is incomplete").And.NotContain("a user could change who may read a message");
        // F1: never the "new run" remedy (a resume never re-imports at H6; a new run for a half-built customer is refused).
        refused.Diagnostic.Should().NotContain("(a new run, H6)");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task MessageAccessLock_TheMarkerFrom1370Absent_IsRefused_NamingTheMarkerAndTheRelease()
    {
        // Must fire (word-add-in-r1 task 154): an environment on a SpaarkeMaster before 1.3.7.0 lacks the retry marker the BFF
        // fails closed without, so the stamp stops until the release that creates and locks it is imported by hand and the
        // same run is resumed (never a new run).
        var dv = NewEnv();
        dv.RemoveColumn("sprk_communication", "sprk_documentfilingpending");

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.MessageAccessLockIncomplete, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain("sprk_communication.sprk_documentfilingpending")
            .And.Contain("sprk_communication.sprk_documentfilingpending does not exist in this environment")
            .And.Contain("1.3.7.0")
            .And.Contain("import it by hand with scripts/solution-authoring/Import-SpaarkeMasterPackage.ps1")
            .And.Contain("then RESUME this run").And.Contain("Do not start a new run").And.Contain("Nothing was written");
        refused.Diagnostic.Should().NotContain("(a new run, H6)");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task MessageAccessLock_DirectRecipientUnlocked_IsRefused_NamingTheThreadFlagScript()
    {
        // Must fire: the column exists but its lock does not — a user could name themselves a message's direct recipient.
        var dv = NewEnv();
        dv.SecuredColumns[FakeSecureRecordSetupDataverse.ColumnKey("sprk_communication", "sprk_directrecipient")] = false;

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.MessageAccessLockIncomplete, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain("sprk_communication.sprk_directrecipient").And.Contain("IsSecured=False")
            .And.Contain("is incomplete: a user could change who may read a message")
            .And.Contain("remove the active customization")
            .And.Contain("only where H7b has completed on this environment before")
            .And.Contain("scripts/Set-ThreadFlagFieldSecurity.ps1 -SolutionUniqueName SpaarkeMaster")
            .And.Contain("then RESUME this run")
            .And.Contain("Nothing was written");
    }

    [Fact]
    public async Task MessageAccessLock_APrivateContextColumnsGrantRemoved_IsRefused()
    {
        // Must fire: the column exists but the Readers profile lost its read — Dataverse would return the reference EMPTY,
        // so a private message would read as having no context.
        var dv = NewEnv();
        dv.RemoveGrant("sprk_communication", "sprk_privatecontextproject", dv.ReaderProfileId);

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.MessageAccessLockIncomplete, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain("sprk_communication.sprk_privatecontextproject").And.Contain("Nothing was written");
    }

    // ------------------------------------------------------------ S18/S19: an environment on SpaarkeMaster 1.2.3.1

    /// <summary>
    /// The contact columns as SpaarkeMaster 1.2.3.1 leaves them: the identity plane, collision and access-level columns exist
    /// but are not secured and carry no profile rows; the three BFF-only columns do not exist (NewEnvironment omits them).
    /// </summary>
    private static void ShapeAsSpaarkeMaster1231(FakeSecureRecordSetupDataverse dv, bool identityPlaneAndCollisionToo)
    {
        if (identityPlaneAndCollisionToo)
        {
            foreach (var (table, column) in SecureRecordSetupProcedure.IdentityLinkColumns
                         .Where(c => c.Column.StartsWith("sprk_identity", StringComparison.Ordinal)))
            {
                dv.SecuredColumns[FakeSecureRecordSetupDataverse.ColumnKey(table, column)] = false;
                dv.ColumnPermissions(column).Clear();
            }
        }
        dv.SecuredColumns[LevelKey] = false;
        dv.ColumnPermissions(Level).Clear();
    }

    [Fact]
    public async Task SpaarkeMaster1231Environment_IsRefusedAtS18_NamingTheMinimumVersionAndTheScript()
    {
        var dv = NewEnv();
        ShapeAsSpaarkeMaster1231(dv, identityPlaneAndCollisionToo: true);

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.IdentityLinkLockIncomplete, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain("contact.sprk_identityplane")
            .And.Contain("SpaarkeMaster 1.2.4.0 or later")
            .And.Contain(ResumeRemedy);
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task SpaarkeMaster1231AccessLevel_IsRefusedAtS19_NamingTheMinimumVersionAndTheScript()
    {
        var dv = NewEnv();
        ShapeAsSpaarkeMaster1231(dv, identityPlaneAndCollisionToo: false);

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.AccessLevelLockIncomplete, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain("contact.sprk_accesspermissiongrant")
            .And.Contain("SpaarkeMaster 1.2.4.0 or later")
            .And.Contain(ResumeRemedy);
        dv.Writes.Should().BeEmpty();
    }

    /// <summary>
    /// A resume does not re-run a completed H6, so the remedy names the script for an environment past it. C5: -Apply, then
    /// resume; -Verify runs after H7b (which adds the BFF to Standing Grant Administrators), before the BFF deploy.
    /// </summary>
    private const string ResumeRemedy =
        "a new run imports it at H6 once it is published; in an environment already past H6 (a resume does not re-run a " +
        "completed H6) run scripts/Set-ExternalAccessContactSecuritySchema.ps1 -Apply, then resume. H7b re-checks the locks " +
        "itself and adds the BFF to Standing Grant Administrators. Run -Verify (exit 0) after H7b completes, before the BFF " +
        "deploy. Nothing was written.";

    /// <summary>
    /// C5: the contact-locks remedy never asks for -Verify before the resume (it cannot pass until H7b has added the BFF to
    /// Standing Grant Administrators), and names no manual membership step.
    /// </summary>
    [Fact]
    public void TheContactLocksRemedy_ResumesAfterApply_AndVerifiesAfterH7b()
    {
        var remedy = SecureRecordSetupProcedure.LocksRemedy("1.2.4.0");

        remedy.Should().Contain(ResumeRemedy)
            .And.NotContain("-Verify (exit 0), then resume")
            .And.NotContain("S20");
        remedy.IndexOf("-Apply, then resume", StringComparison.Ordinal).Should()
            .BeLessThan(remedy.IndexOf("Run -Verify (exit 0) after H7b completes", StringComparison.Ordinal));
    }

    /// <summary>
    /// The standing-grant field and its profile ship only in the package, so the remedy for an environment past H6 is a hand
    /// import of the release, never the contact schema script (which writes neither).
    /// </summary>
    private const string StandingGrantRemedy =
        "It requires SpaarkeMaster 1.2.0.0 or later: a new run imports it at H6; in an environment already past H6 (a resume " +
        "does not re-run a completed H6), import it by hand with scripts/solution-authoring/Import-SpaarkeMasterPackage.ps1 " +
        "-EnvironmentUrl <org> -PackageType managed, then resume. Nothing was written.";

    [Fact]
    public async Task StandingGrantLockIncomplete_NamesTheMinimumVersionAndTheImportScriptForAnEnvironmentPastH6()
    {
        var dv = NewEnv();
        dv.SecuredColumns[FakeSecureRecordSetupDataverse.ColumnKey("contact", "sprk_standinggrant")] = false;

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.StandingGrantLockIncomplete, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain("contact.sprk_standinggrant")
            .And.Contain(StandingGrantRemedy)
            .And.NotContain(SecureRecordSetupProcedure.ContactSecuritySchemaScript);
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task BffOnlyColumnsAndRemovedOn_Absent_Pass_AndRecordTheAbsentOutcome()
    {
        var dv = NewEnv();   // the release that carries them has not landed

        var applied = (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>().Subject;

        foreach (var column in SecureRecordSetupProcedure.BffOnlyColumns.Append(SecureRecordSetupProcedure.AccessRemovedOnColumn))
        {
            applied.State.Notes.Should().ContainSingle(n => n.Contains(column, StringComparison.Ordinal)
                                                           && n.Contains(CodeHashAbsentNote, StringComparison.Ordinal));
        }
        // (S30's writes name the External Collaborators unit and role; none names a column.)
        dv.Writes.Should().NotContain(w => SecureRecordSetupProcedure.BffOnlyColumns.Append(SecureRecordSetupProcedure.AccessRemovedOnColumn)
            .Any(c => w.Contains(c, StringComparison.OrdinalIgnoreCase)), "S22 verifies, never writes");
    }

    [Fact]
    public async Task BffOnlyColumnsAndRemovedOn_AsShipped_Pass_WithPresentNotes()
    {
        var dv = NewEnv();
        dv.AddBffOnlyColumns();

        var applied = (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>().Subject;

        foreach (var column in SecureRecordSetupProcedure.BffOnlyColumns.Append(SecureRecordSetupProcedure.AccessRemovedOnColumn))
        {
            applied.State.Notes.Should().ContainSingle(n => n.Contains(column, StringComparison.Ordinal)
                                                           && n.Contains("present, secured", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task BffOnlyColumn_WithAZeroZeroZeroReadersRow_Passes()
    {
        var dv = NewEnv();
        dv.AddBffOnlyColumns();
        dv.ColumnPermissions(SecureRecordSetupProcedure.InvitedEmailHashColumn).Add(new SecureSetupFieldPermission(
            dv.ReaderProfileId, SecureRecordSetupProcedure.InviteTable, 0, 0, 0));

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>("0/0/0 grants nothing, the same as no row");
    }

    [Fact]
    public async Task InviteCodeHash_WithAZeroZeroZeroReadersRow_Passes()
    {
        var dv = NewEnv();
        dv.AddInviteCodeHash();
        dv.ColumnPermissions("sprk_externalinvitecodehash")
            .Add(new SecureSetupFieldPermission(dv.ReaderProfileId, "contact", 0, 0, 0));

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>("0/0/0 grants nothing, the same as no row");
    }

    [Fact]
    public async Task SecondRun_WithBothInviteColumns_WritesNothing()
    {
        var dv = NewEnv();
        dv.AddInviteCodeHash();
        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();
        dv.Writes.Clear();

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>().Which.Actions.Should().BeEmpty();
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task InviteCodeHash_ReadFault_Propagates_NeverTreatedAsAbsent()
    {
        var dv = NewEnv();
        var codeHashKey = FakeSecureRecordSetupDataverse.ColumnKey("contact", "sprk_externalinvitecodehash");
        dv.ColumnReadFault = key => key.Equals(codeHashKey, StringComparison.OrdinalIgnoreCase)
            ? new SecureRecordSetupDataverseException(SecureRecordSetupFaultKind.Other, "503")
            : null;

        var act = () => RunAsync(dv);

        await act.Should().ThrowAsync<SecureRecordSetupDataverseException>("a failed read is not 'column absent'");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task InviteMarkerRefusal_NamesTheColumn_AndTheRemedy()
    {
        var dv = NewEnv();
        dv.SecuredColumns[FakeSecureRecordSetupDataverse.ColumnKey("contact", "sprk_externalinvitedon")] = false;

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.InviteMarkerLockIncomplete, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain("contact.sprk_externalinvitedon").And.Contain("IsSecured=False").And.Contain("1.2.2.0");
    }

    [Fact]
    public async Task RootDefaultTeam_WithBasicOrLocalRead_IsAccepted()
    {
        var dv = NewEnv();
        var role = dv.AddRole(dv.RootUnitId, "Spaarke Basic User");
        var project = dv.TableReadPrivileges["sprk_project"][0];
        dv.RolePrivileges[role][project.Id] = (project.Name, "Local");
        dv.TeamRoles[dv.RootDefaultTeamId].Add(role);

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>("Local depth stays in the root unit");
    }

    [Fact]
    public async Task DataverseFault_Propagates_AsTheSeamException()
    {
        var dv = NewEnv();
        dv.Fault = member => member == nameof(ISecureRecordSetupDataverse.FindRolesAsync)
            ? new SecureRecordSetupDataverseException(SecureRecordSetupFaultKind.RateLimited, "429")
            : null;
        dv.Units.Add(new SecureSetupBusinessUnit(Guid.NewGuid(), Set.BusinessUnitName, dv.RootUnitId));

        var act = () => RunAsync(dv);

        (await act.Should().ThrowAsync<SecureRecordSetupDataverseException>()).Which.Kind.Should().Be(SecureRecordSetupFaultKind.RateLimited);
        dv.Writes.Should().BeEmpty();
    }

    // ------------------------------------------------------------ S23: the runtime identity holds "Spaarke Ontology Service"

    private static readonly string OntologyRole = SecureRecordSetupProcedure.OntologyServiceRoleName;

    [Fact]
    public async Task S23_AssignsTheCustomerUnitCopy_ToTheRuntimeUser_AndVerifiesIt()
    {
        var dv = NewEnv();

        var outcome = await RunAsync(dv);

        var applied = outcome.Should().BeOfType<SecureRecordSetupOutcome.Applied>().Subject;
        dv.UserRoles[dv.MiAppUser].Should().BeEquivalentTo(new[] { dv.OntologyRoleId, dv.DecisionReaderRoleId },
            "the copy in the user's own (customer) business unit (and, since S29, the Decision Record Reader copy)");
        dv.UserRoles[dv.BffAppUser].Should().NotContain(dv.OntologyRoleId, "only the managed identity's application user gets the ontology role");
        dv.Writes.Should().ContainSingle(w => w.StartsWith($"AssociateUserRole {dv.MiAppUser} {dv.OntologyRoleId}", StringComparison.Ordinal));
        applied.Actions.Should().Contain($"give BFF runtime user {dv.MiAppUser} the role '{OntologyRole}'");
    }

    [Fact]
    public async Task S23_RoleAlreadyHeld_WritesNothing()
    {
        var dv = NewEnv();
        dv.UserRoles[dv.MiAppUser] = [dv.OntologyRoleId];

        var outcome = await RunAsync(dv);

        outcome.Should().BeOfType<SecureRecordSetupOutcome.Applied>();
        dv.Writes.Should().NotContain(w => w.StartsWith($"AssociateUserRole {dv.MiAppUser} {dv.OntologyRoleId}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task S23_DryRun_PlansTheAssignment_WithoutWriting()
    {
        var dv = NewEnv();

        var outcome = await RunAsync(dv, dryRun: true);

        outcome.Should().BeOfType<SecureRecordSetupOutcome.Planned>().Which.Actions
            .Should().Contain($"give BFF runtime user {dv.MiAppUser} the role '{OntologyRole}'");
        dv.UserRoles.Should().BeEmpty();
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S23_RoleMissingInTheCustomerUnit_Refuses_AndWritesNothing()
    {
        var dv = NewEnv();
        dv.Roles.RemoveAll(r => r.BusinessUnitId == dv.CustomerUnitId && r.Name == OntologyRole);

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.OntologyServiceRoleUnresolved, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain(OntologyRole).And.Contain("import SpaarkeMaster");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S23_TwoCopiesInTheCustomerUnit_Refuses_AndWritesNothing()
    {
        var dv = NewEnv();
        dv.AddRole(dv.CustomerUnitId, OntologyRole);

        Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.OntologyServiceRoleUnresolved, FailureClass.Resumable);

        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S23_RuntimeUserAbsent_Refuses_AndWritesNothing()
    {
        var dv = NewEnv();

        var refused = Refused(await RunAsync(dv, runtimeUser: Guid.Empty),
            SecureRecordSetupRejectionCodes.OntologyServiceRoleUnresolved, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain("H10 output missing");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S23_RuntimeUserInAnotherBusinessUnit_Refuses_NamingBothIds_AndWritesNothing()
    {
        var dv = NewEnv();
        var stray = dv.AddUser(dv.RootUnitId, isApplicationUser: true);

        var refused = Refused(await RunAsync(dv, runtimeUser: stray),
            SecureRecordSetupRejectionCodes.OntologyServiceRoleUserOutsideCustomerBusinessUnit, FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(dv.RootUnitId.ToString()).And.Contain(dv.CustomerUnitId.ToString());
        dv.Writes.Should().BeEmpty();
        dv.UserRoles.Should().BeEmpty();
    }

    [Fact]
    public async Task S23_TeamHoldsTheRole_Quarantines_NamingIt_AndWritesNothing()
    {
        var dv = NewEnv();
        dv.TeamRoles[dv.CustomerDefaultTeamId].Add(dv.OntologyRoleId);

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.OntologyServiceRoleHumanOrTeamHolder,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(dv.CustomerDefaultTeamId.ToString());
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S23_TeamHoldingTheRootCopy_AlsoQuarantines()
    {
        var dv = NewEnv();
        dv.TeamRoles[dv.RootDefaultTeamId].Add(dv.RootOntologyRoleId);

        Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.OntologyServiceRoleHumanOrTeamHolder, FailureClass.QuarantineRequired);

        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S23_InteractiveUserHoldsTheRole_Quarantines_NamingIt_AndWritesNothing()
    {
        var dv = NewEnv();
        var human = dv.AddUser(dv.CustomerUnitId, isApplicationUser: false);
        dv.UserRoles[human] = [dv.OntologyRoleId];

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.OntologyServiceRoleHumanOrTeamHolder,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(human.ToString());
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S23_AppRegistrationUserHoldsTheRole_IsAllowed_AndNeverRemoved()
    {
        var dv = NewEnv();
        dv.UserRoles[dv.BffAppUser] = [dv.OntologyRoleId];

        var outcome = await RunAsync(dv);

        outcome.Should().BeOfType<SecureRecordSetupOutcome.Applied>();
        dv.UserRoles[dv.BffAppUser].Should().BeEquivalentTo(new[] { dv.OntologyRoleId, dv.DecisionReaderRoleId },
            "an application user may hold it and is left alone (S29 adds the Decision Record Reader copy)");
        dv.UserRoles[dv.MiAppUser].Should().BeEquivalentTo(new[] { dv.OntologyRoleId, dv.DecisionReaderRoleId });
        dv.Writes.Should().NotContain(w => w.Contains(dv.BffAppUser.ToString(), StringComparison.Ordinal) && w.Contains(dv.OntologyRoleId.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task S23_AssociationThatDoesNotStick_FailsTheStep_WithTheNotHeldCode()
    {
        var dv = NewEnv();
        dv.UserRoles[dv.MiAppUser] = [dv.DecisionReaderRoleId]; // S29 is satisfied, so only the S23 association is the problem
        dv.UserRoleAssociationsIgnoredFor.Add(dv.MiAppUser);

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.OntologyServiceRoleNotHeld, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain(dv.MiAppUser.ToString()).And.Contain(OntologyRole);
    }

    // ------------------------------------------------------------ S24 (#2605): the ontology writer's role and profiles

    private static readonly string FieldWriters = SecureRecordSetupProcedure.OntologyWriterFieldWritersProfileName;
    private static readonly string FirmReasonWriters = SecureRecordSetupProcedure.OntologyWriterFirmReasonProfileName;
    private static readonly string IpRightWriters = SecureRecordSetupProcedure.OntologyWriterIpRightProfileName;

    [Fact]
    public void S24_TheWriterProfileNames_AreExactlyTheOntologyWriterProfilesSpaarkeMasterShips()
    {
        // A profile the package ships and S24 does not name is never given its member; one S24 names and the package does not
        // ship stops every new environment.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "dataverse", "solutions", "SpaarkeMaster")))
        {
            dir = dir.Parent;
        }
        var shipped = System.Xml.Linq.XDocument
            .Load(Path.Combine(dir!.FullName, "src", "dataverse", "solutions", "SpaarkeMaster", "Other", "FieldSecurityProfiles.xml"))
            .Descendants("FieldSecurityProfile").Select(p => (string)p.Attribute("name")!)
            .Where(n => n.StartsWith("Spaarke Ontology Writer ", StringComparison.Ordinal));

        SecureRecordSetupProcedure.OntologyWriterProfileNames.Should().BeEquivalentTo(shipped);
    }

    [Fact]
    public async Task S24_GivesTheWriterExactlyTheOntologyRole_AndItsThreeProfiles_AndVerifiesIt()
    {
        var dv = NewEnv();

        var applied = (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>().Subject;

        dv.UserRoles[dv.WriterAppUser].Should().BeEquivalentTo(new[] { dv.WriterOntologyRoleId },
            "its OWN unit's copy (task 267), and nothing else (FR-21)");
        dv.UserRoles[dv.WriterAppUser].Should().NotContain(dv.OntologyRoleId, "the customer-unit copy is the runtime user's");
        dv.UserUnit[dv.WriterAppUser].Should().Be(dv.WriterUnitId, "H7b never moves a user");
        dv.ProfileUsers[dv.OntologyWriterFieldWritersProfileId].Should().BeEquivalentTo(new[] { dv.WriterAppUser });
        dv.ProfileUsers[dv.OntologyWriterFirmReasonProfileId].Should().BeEquivalentTo(new[] { dv.WriterAppUser });
        dv.ProfileUsers[dv.OntologyWriterIpRightProfileId].Should().BeEquivalentTo(new[] { dv.WriterAppUser });
        dv.TeamRoles[dv.WriterDefaultTeamId].Should().BeEmpty("the writer unit's default team holds no role");
        dv.ProfileTeams.Values.Should().NotContain(teams => teams.Contains(dv.WriterDefaultTeamId),
            "S11/S16 skip the writer unit's default team: it is in no field-security profile");
        applied.Actions.Should().Contain(new[]
        {
            $"give ontology writer user {dv.WriterAppUser} the role '{OntologyRole}' (its unit's copy {dv.WriterOntologyRoleId})",
            $"add ontology writer user {dv.WriterAppUser} to '{FieldWriters}'",
            $"add ontology writer user {dv.WriterAppUser} to '{FirmReasonWriters}'",
            $"add ontology writer user {dv.WriterAppUser} to '{IpRightWriters}'",
        });
        foreach (var profile in new[] { dv.WriterProfileId, dv.LinkWriterProfileId, dv.StandingGrantProfileId })
        {
            dv.ProfileUsers[profile].Should().NotContain(dv.WriterAppUser, "the writer joins only its own three profiles");
        }
    }

    [Fact]
    public async Task S24_SecondRun_WritesNothing()
    {
        var dv = await ConfiguredEnvAsync();

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>().Which.Actions.Should().BeEmpty();

        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S24_AnEnvironmentConfiguredBeforeTheThirdProfile_GetsOnlyThatMembership()
    {
        // The role, the first two memberships and S32's are already in place; only "IP Right Writers" is new.
        var dv = NewEnv();
        dv.ProfileUsers[dv.MonitoringReaderProfileId].Add(dv.WriterAppUser);
        dv.UserRoles[dv.WriterAppUser] = [dv.WriterOntologyRoleId];
        dv.ProfileUsers[dv.OntologyWriterFieldWritersProfileId].Add(dv.WriterAppUser);
        dv.ProfileUsers[dv.OntologyWriterFirmReasonProfileId].Add(dv.WriterAppUser);

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();

        dv.Writes.Should().NotContain(w => w.Contains(dv.WriterAppUser.ToString(), StringComparison.Ordinal)
                                           && !w.StartsWith($"AssociateProfileUser {dv.OntologyWriterIpRightProfileId}", StringComparison.Ordinal));
        dv.Writes.Should().ContainSingle(w => w.StartsWith($"AssociateProfileUser {dv.OntologyWriterIpRightProfileId}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task S24_DryRun_PlansTheWriter_WithoutWriting()
    {
        var dv = NewEnv();

        var plan = (await RunAsync(dv, dryRun: true)).Should().BeOfType<SecureRecordSetupOutcome.Planned>().Subject.Actions;

        plan.Should().Contain($"give ontology writer user {dv.WriterAppUser} the role '{OntologyRole}' (its unit's copy {dv.WriterOntologyRoleId})")
            .And.Contain($"add ontology writer user {dv.WriterAppUser} to '{FirmReasonWriters}'")
            .And.Contain($"add ontology writer user {dv.WriterAppUser} to '{IpRightWriters}'");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S24_WriterUnknown_IsResumable_TellingTheOperatorToStartANewRun_AndWritesNothing()
    {
        var dv = NewEnv();

        var refused = Refused(await RunAsync(dv, writerUser: Guid.Empty),
            SecureRecordSetupRejectionCodes.OntologyWriterUnresolved, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain("start a new run");
        dv.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task S24_WriterThatIsABffIdentity_IsQuarantined_AndWritesNothing(bool runtimeIdentity)
    {
        // Fail closed: a writer id equal to a System Administrator identity would make the profiles' lock meaningless.
        var dv = NewEnv();

        var refused = Refused(await RunAsync(dv, writerUser: runtimeIdentity ? dv.MiAppUser : dv.BffAppUser),
            SecureRecordSetupRejectionCodes.OntologyWriterIsBffIdentity, FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain("FR-21");
        dv.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task S24_WriterOutsideItsOwnUnit_OrUnknownToDataverse_IsQuarantined_AndWritesNothing(bool existsElsewhere)
    {
        var dv = NewEnv();
        var writer = existsElsewhere ? dv.AddUser(dv.RootUnitId, isApplicationUser: true) : Guid.NewGuid();

        var refused = Refused(await RunAsync(dv, writerUser: writer),
            SecureRecordSetupRejectionCodes.OntologyWriterOutsideItsBusinessUnit, FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(writer.ToString()).And.Contain(dv.WriterUnitId.ToString());
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S24_WriterStillInTheCustomerUnit_IsQuarantined_AndNeverMoved()
    {
        // The pre-267 placement (ACME): H7b refuses it; only H10 moves the writer.
        var dv = NewEnv();
        dv.UserUnit[dv.WriterAppUser] = dv.CustomerUnitId;

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.OntologyWriterOutsideItsBusinessUnit,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(dv.CustomerUnitId.ToString()).And.Contain(dv.WriterUnitId.ToString());
        dv.UserUnit[dv.WriterAppUser].Should().Be(dv.CustomerUnitId);
        dv.Writes.Should().BeEmpty();
    }

    // ---- task 267 (#2618): the writer's own business unit

    [Fact]
    public async Task S24_WriterUnitUnknown_IsResumable_TellingTheOperatorToStartANewRun_AndWritesNothing()
    {
        var dv = NewEnv();

        var refused = Refused(await RunAsync(dv, writerUnit: Guid.Empty),
            SecureRecordSetupRejectionCodes.OntologyWriterBusinessUnitUnresolved, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain("start a new run").And.Contain(SecureRecordSetupProcedure.OntologyWriterBusinessUnitName);
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S24_WriterUnitThatDoesNotExist_IsQuarantined_AndWritesNothing()
    {
        var dv = NewEnv();
        var gone = Guid.NewGuid();

        var refused = Refused(await RunAsync(dv, writerUnit: gone),
            SecureRecordSetupRejectionCodes.OntologyWriterBusinessUnitMissing, FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(gone.ToString());
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S24_WriterUnitNotADirectChildOfTheRoot_IsQuarantined_AndWritesNothing()
    {
        var dv = NewEnv();
        var nested = Guid.NewGuid();
        dv.Units.Add(new SecureSetupBusinessUnit(nested, SecureRecordSetupProcedure.OntologyWriterBusinessUnitName, dv.CustomerUnitId));

        var refused = Refused(await RunAsync(dv, writerUnit: nested),
            SecureRecordSetupRejectionCodes.OntologyWriterBusinessUnitWrongParent, FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(dv.CustomerUnitId.ToString()).And.Contain(dv.RootUnitId.ToString());
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S24_WriterUnitThatIsTheCustomerUnit_IsQuarantined_AndWritesNothing()
    {
        var dv = NewEnv();
        dv.UserUnit[dv.WriterAppUser] = dv.CustomerUnitId;

        Refused(await RunAsync(dv, writerUnit: dv.CustomerUnitId),
            SecureRecordSetupRejectionCodes.OntologyWriterBusinessUnitIsReserved, FailureClass.QuarantineRequired);

        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S24_WriterUnitThatIsTheSecureRecordUnit_IsQuarantined_ById_AndWritesNothing()
    {
        // A unit renamed after H10 ran: the writer's unit now carries the Secure Record name.
        var dv = NewEnv();
        var secure = SecureUnit(dv);
        dv.UserUnit[dv.WriterAppUser] = secure;
        dv.AddRole(secure, OntologyRole, parentRootRoleId: dv.RootOntologyRoleId);

        var refused = Refused(await RunAsync(dv, writerUnit: secure),
            SecureRecordSetupRejectionCodes.OntologyWriterBusinessUnitIsReserved, FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(secure.ToString()).And.Contain(Set.BusinessUnitName);
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S24_WriterUnitHoldingAnotherUser_IsQuarantined_NamingIt_AndNothingIsMoved()
    {
        var dv = NewEnv();
        var stranger = dv.AddUser(dv.WriterUnitId, isApplicationUser: false);

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.OntologyWriterBusinessUnitHasOtherUsers,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(stranger.ToString());
        dv.UserUnit[stranger].Should().Be(dv.WriterUnitId);
        dv.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task S24_WriterUnitRoleCopyNotExactlyOne_IsResumable_AndWritesNothing(int copies)
    {
        // Dataverse copies a root role into a new unit asynchronously: right after H10 creates the unit, it may not be there.
        var dv = NewEnv();
        dv.Roles.RemoveAll(r => r.Id == dv.WriterOntologyRoleId);
        for (var i = 0; i < copies; i++)
        {
            dv.AddRole(dv.WriterUnitId, OntologyRole, parentRootRoleId: dv.RootOntologyRoleId);
        }

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.OntologyWriterRoleUnresolved, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain(dv.WriterUnitId.ToString()).And.Contain("resume");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S24_WriterUnitDefaultTeamInAFieldSecurityProfile_IsQuarantined_AndNothingIsRemoved()
    {
        var dv = NewEnv();
        dv.ProfileTeams[dv.ReaderProfileId].Add(dv.WriterDefaultTeamId);

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.OntologyWriterHoldsOtherProfile,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(dv.WriterDefaultTeamId.ToString()).And.Contain(dv.ReaderProfileId.ToString());
        dv.ProfileTeams[dv.ReaderProfileId].Should().Contain(dv.WriterDefaultTeamId);
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S24_WriterUnitDefaultTeamJoiningAReaderProfileDuringTheRun_FailsTheVerify_AsQuarantine()
    {
        var dv = NewEnv();
        dv.OnWrite = description =>
        {
            if (description.StartsWith($"AssociateUserRole {dv.WriterAppUser}", StringComparison.Ordinal))
            {
                dv.ProfileTeams[dv.LinkReaderProfileId].Add(dv.WriterDefaultTeamId);
            }
        };

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.OntologyWriterNotConfigured,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(dv.WriterDefaultTeamId.ToString());
    }

    [Fact]
    public async Task S24_WriterHoldingAnotherRole_IsQuarantined_NamingIt_AndNothingIsRemoved()
    {
        var dv = NewEnv();
        var admin = dv.AddRole(dv.CustomerUnitId, "System Administrator", roleTemplateId: SecureRecordSetupProcedure.SystemAdministratorRoleTemplateId);
        dv.UserRoles[dv.WriterAppUser] = [admin];

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.OntologyWriterHoldsOtherRole,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(admin.ToString()).And.Contain("System Administrator");
        refused.Diagnostic.Should().NotContain("DoNotRemoveRolesOnChangeBusinessUnit", "the kept-on-move hint is for the writer's own role only");
        dv.UserRoles[dv.WriterAppUser].Should().BeEquivalentTo(new[] { admin });
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S24_WriterStillHoldingTheCustomerUnitsOntologyServiceCopy_IsQuarantined_WithTheKeptOnMoveHint()
    {
        // The environment kept the writer's roles when H10 moved it out of the customer unit (DoNotRemoveRolesOnChangeBusinessUnit).
        var dv = NewEnv();
        dv.UserRoles[dv.WriterAppUser] = [dv.OntologyRoleId];

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.OntologyWriterHoldsOtherRole,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(dv.OntologyRoleId.ToString())
            .And.Contain("DoNotRemoveRolesOnChangeBusinessUnit")
            .And.Contain("remove that copy from the writer by hand (owner OK), then resume");
        dv.UserRoles[dv.WriterAppUser].Should().BeEquivalentTo(new[] { dv.OntologyRoleId });
        dv.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Spaarke Ontology Writer Field Writers")]
    [InlineData("Spaarke Ontology Writer Firm Reason Writers")]
    [InlineData("Spaarke Ontology Writer IP Right Writers")]
    public async Task S24_AWriterProfileMissing_IsResumable_NamingTheSpaarkeMasterRelease_AndWritesNothing(string profile)
    {
        // An environment on an older SpaarkeMaster: 1.4.0.1 has no "IP Right Writers", 1.2.3.1 no "Firm Reason Writers".
        var dv = NewEnv();
        dv.Profiles.Remove(profile).Should().BeTrue();

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.OntologyWriterProfileUnresolved, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain($"'{profile}': found 0").And.Contain("1.3.0.0").And.Contain("1.5.0.0").And.Contain("H6");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S24_TwoProfilesOfOneName_IsResumable_AndWritesNothing()
    {
        var dv = NewEnv();
        dv.AddProfile(FieldWriters);

        Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.OntologyWriterProfileUnresolved, FailureClass.Resumable);

        dv.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Spaarke Ontology Writer Field Writers", false)]
    [InlineData("Spaarke Ontology Writer Field Writers", true)]
    [InlineData("Spaarke Ontology Writer Firm Reason Writers", false)]
    [InlineData("Spaarke Ontology Writer IP Right Writers", false)]
    [InlineData("Spaarke Ontology Writer IP Right Writers", true)]
    public async Task S24_AWriterProfileWithAnotherMember_IsQuarantined_NamingIt_AndNothingIsRemoved(string profileName, bool team)
    {
        var dv = NewEnv();
        var profile = dv.Profiles[profileName].Single();
        var stranger = Guid.NewGuid();
        if (team)
        {
            dv.ProfileTeams[profile].Add(stranger);
        }
        else
        {
            dv.ProfileUsers[profile].Add(stranger);
        }

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.OntologyWriterProfileHasOtherMember,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(stranger.ToString());
        (team ? dv.ProfileTeams[profile] : dv.ProfileUsers[profile]).Should().Contain(stranger);
        dv.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task S24_WriterInheritingARoleThroughATeam_IsQuarantined_NamingIt_AndNothingIsRemoved(bool defaultTeamHoldsTheRole)
    {
        // A user holds every role of every team it is in. Its unit's default team always counts; any other team never may.
        var dv = NewEnv();
        var admin = dv.AddRole(dv.WriterUnitId, "System Administrator", roleTemplateId: SecureRecordSetupProcedure.SystemAdministratorRoleTemplateId);
        Guid team;
        if (defaultTeamHoldsTheRole)
        {
            team = dv.WriterDefaultTeamId;
            dv.TeamRoles[team].Add(admin);
        }
        else
        {
            team = dv.AddTeam(dv.CustomerUnitId, "Matter Admins", isDefault: false);
            dv.TeamMembers[team].Add(dv.WriterAppUser);
        }

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.OntologyWriterTeamAccess, FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(team.ToString()).And.Contain(dv.WriterAppUser.ToString());
        if (defaultTeamHoldsTheRole)
        {
            refused.Diagnostic.Should().Contain(admin.ToString());
            dv.TeamRoles[team].Should().Contain(admin);
        }
        else
        {
            dv.TeamMembers[team].Should().Contain(dv.WriterAppUser);
        }
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S24_WriterInAnotherProfile_IsQuarantined_NamingIt_AndNothingIsRemoved()
    {
        var dv = NewEnv();
        dv.ProfileUsers[dv.StandingGrantProfileId].Add(dv.WriterAppUser);

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.OntologyWriterHoldsOtherProfile,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(dv.StandingGrantProfileId.ToString());
        dv.ProfileUsers[dv.StandingGrantProfileId].Should().Contain(dv.WriterAppUser);
        dv.Writes.Should().BeEmpty();
    }

    // ------------------------------------------------------------ S24 / S11 / S16: the External Collaborators unit (#3780, OQ-1 a)

    [Fact]
    public async Task ExternalCollaborators_NoSuchUnit_S30CreatesIt_AndItsTeamJoinsNoProfile()
    {
        // S30: a stamp without the unit gains it; S11/S16 still leave its default team out of every profile.
        var dv = NewEnv();

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();

        var externalTeam = dv.Teams.Should().ContainSingle(t => dv.IsExternalCollaboratorsTeam(t)).Subject;
        dv.ProfileTeams.Values.Should().NotContain(teams => teams.Contains(externalTeam.Id));
        var readers = dv.Teams.Where(t => t.IsDefault && t.Id != dv.WriterDefaultTeamId && t.Id != externalTeam.Id)
            .Select(t => t.Id).ToArray();
        readers.Should().HaveCount(3, "the root's, the customer unit's and the Secure Record unit's default teams");
        dv.ProfileTeams[dv.ReaderProfileId].Should().BeEquivalentTo(readers);
        dv.ProfileTeams[dv.LinkReaderProfileId].Should().BeEquivalentTo(readers);
    }

    [Fact]
    public async Task ExternalCollaborators_UnitPresent_ItsTeamInNoProfile_IsLeftOutOfS11AndS16_AndTheVerifyPasses()
    {
        // Must-not-fire for the refusal; must-fire for S11/S16 and the verify demand: the team is never added, and the
        // verify (which used to demand every default team but the writer's) does not miss it.
        var dv = NewEnv();
        var (externalUnit, externalTeam) = dv.AddExternalCollaboratorsUnit();

        var applied = (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>().Subject;

        dv.ProfileTeams.Values.Should().NotContain(teams => teams.Contains(externalTeam),
            "the External Collaborators unit's default team is in no field-security profile, reader or writer");
        dv.Writes.Should().NotContain(w => w.Contains(externalTeam.ToString()));
        applied.Actions.Should().NotContain(a => a.Contains(externalTeam.ToString()));
        var readers = dv.Teams.Where(t => t.IsDefault && t.Id != dv.WriterDefaultTeamId && t.BusinessUnitId != externalUnit)
            .Select(t => t.Id).ToArray();
        dv.ProfileTeams[dv.ReaderProfileId].Should().BeEquivalentTo(readers, "every other default team still reads");
        dv.ProfileTeams[dv.LinkReaderProfileId].Should().BeEquivalentTo(readers);

        dv.Writes.Clear();
        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>().Which.Actions.Should().BeEmpty();
        dv.Writes.Should().BeEmpty("the second run writes nothing");
    }

    [Theory]
    [InlineData("readers")]
    [InlineData("identity-link-readers")]
    [InlineData("writers")]
    [InlineData("standing-grant")]
    public async Task S24_ExternalCollaboratorsTeamInAnyFieldSecurityProfile_IsQuarantined_AndNothingIsRemoved(string profile)
    {
        var dv = NewEnv();
        var (_, externalTeam) = dv.AddExternalCollaboratorsUnit();
        var (profileId, profileName) = profile switch
        {
            "readers" => (dv.ReaderProfileId, "Spaarke BFF-Managed Field Readers"),
            "identity-link-readers" => (dv.LinkReaderProfileId, SecureRecordSetupProcedure.IdentityLinkReaderProfileName),
            "writers" => (dv.WriterProfileId, SecureRecordSetupProcedure.WriterProfileName),
            _ => (dv.StandingGrantProfileId, SecureRecordSetupProcedure.StandingGrantProfileName),
        };
        dv.ProfileTeams[profileId].Add(externalTeam);

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorsTeamHoldsProfile,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(externalTeam.ToString()).And.Contain($"'{profileName}' {profileId}", "the finding names the profile")
            .And.Contain("scripts/Set-ExternalCollaboratorRole.ps1 -EnvironmentUrl <url> -Verify")
            .And.Contain("every profile it holds").And.Contain("owner OK");
        dv.ProfileTeams[profileId].Should().Contain(externalTeam, "the operator removes it; H7b never does");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S24_ExternalCollaboratorsTeamInAReaderProfile_IsRefusedOnADryRunToo_WithoutWriting()
    {
        var dv = NewEnv();
        var (_, externalTeam) = dv.AddExternalCollaboratorsUnit();
        dv.ProfileTeams[dv.LinkReaderProfileId].Add(externalTeam);

        Refused(await RunAsync(dv, dryRun: true), SecureRecordSetupRejectionCodes.ExternalCollaboratorsTeamHoldsProfile,
            FailureClass.QuarantineRequired).Diagnostic.Should().StartWith("(dry run)");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S24_TwoExternalCollaboratorsUnits_IsResumable_AndWritesNothing()
    {
        // Which one is reserved is not guessable; S11/S16 must not add either on a guess.
        var dv = NewEnv();
        var (first, _) = dv.AddExternalCollaboratorsUnit();
        var (second, _) = dv.AddExternalCollaboratorsUnit();

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorsBusinessUnitUnresolved,
            FailureClass.Resumable);

        refused.Diagnostic.Should().Contain(first.ToString()).And.Contain(second.ToString());
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S24_ExternalCollaboratorsUnitWithoutOneDefaultTeam_IsResumable_AndWritesNothing()
    {
        var dv = NewEnv();
        var (unit, team) = dv.AddExternalCollaboratorsUnit();
        dv.Teams.RemoveAll(t => t.Id == team);

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorsBusinessUnitUnresolved,
            FailureClass.Resumable);

        refused.Diagnostic.Should().Contain(unit.ToString());
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S24_ExternalCollaboratorsTeamJoiningAProfileDuringTheRun_FailsTheVerify_AsQuarantine()
    {
        var dv = NewEnv();
        var (_, externalTeam) = dv.AddExternalCollaboratorsUnit();
        dv.OnWrite = description =>
        {
            if (description.StartsWith($"AssociateUserRole {dv.WriterAppUser}", StringComparison.Ordinal))
            {
                dv.ProfileTeams[dv.ReaderProfileId].Add(externalTeam);
            }
        };

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorsTeamHoldsProfile,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(externalTeam.ToString()).And.Contain(dv.ReaderProfileId.ToString());
        dv.ProfileTeams[dv.ReaderProfileId].Should().Contain(externalTeam, "nothing is removed here");
    }

    [Fact]
    public async Task S24_ExternalCollaboratorsUnitCreatedDuringTheRun_ItsTeamAddedByS11_IsRefusedAtTheReRead()
    {
        // Must-fire (review F1): an operator replaces the unit while H7b runs (deletes it and re-runs
        // Set-ExternalCollaboratorRole.ps1 -Apply). The new unit did not exist at the read, so S11/S16 take its team for an
        // ordinary default team; the re-read finds it by name again.
        var dv = NewEnv();
        var (readUnit, readTeam, _) = dv.AddExternalCollaboratorsSetup();
        Guid? externalTeam = null;
        dv.OnWrite = _ =>
        {
            if (externalTeam is null)
            {
                dv.Units.RemoveAll(u => u.Id == readUnit);
                dv.Teams.RemoveAll(x => x.Id == readTeam);
                externalTeam = dv.AddExternalCollaboratorsUnit().DefaultTeamId;
            }
        };

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorsTeamHoldsProfile,
            FailureClass.QuarantineRequired);

        externalTeam.Should().NotBeNull("the unit is replaced on the run's first write, after the read");
        refused.Diagnostic.Should().Contain(externalTeam!.Value.ToString())
            .And.Contain($"'{SecureRecordSetupProcedure.ReaderProfileName}' {dv.ReaderProfileId}")
            .And.Contain("is not the one H7b read or created");
        dv.ProfileTeams[dv.ReaderProfileId].Should().Contain(externalTeam.Value, "nothing is removed here");
    }

    [Fact]
    public async Task S24_ExternalCollaboratorsNameIsTheCustomersOwnUnit_IsQuarantined_AndWritesNothing()
    {
        // Must-fire: Dataverse matches unit names without case or accents; the customer's unit can never be the reserved one.
        var dv = NewEnv();
        dv.RenameUnit(dv.CustomerUnitId, "external collaborators");

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorsBusinessUnitIsCustomerUnit,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(dv.CustomerUnitId.ToString());
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S24_ExternalCollaboratorsNameIsTheRoot_IsQuarantined_AndWritesNothing()
    {
        var dv = NewEnv();
        dv.RenameUnit(dv.RootUnitId, "External Collaborators");

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorsBusinessUnitWrongParent,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(dv.RootUnitId.ToString()).And.Contain("it is the root");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S24_ExternalCollaboratorsUnitNotADirectChildOfTheRoot_IsQuarantined_AndWritesNothing()
    {
        var dv = NewEnv();
        var (unit, _) = dv.AddExternalCollaboratorsUnit(parentId: dv.CustomerUnitId);

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorsBusinessUnitWrongParent,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(unit.ToString()).And.Contain(dv.CustomerUnitId.ToString());
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S24_ExternalCollaboratorsUnitADirectChildOfTheRoot_IsAccepted()
    {
        // Must-not-fire for the placement refusals: the unit as uac-r2's script creates it.
        var dv = NewEnv();
        dv.AddExternalCollaboratorsUnit(parentId: dv.RootUnitId);

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task S24_WriterGainingAccessBetweenTheReadAndTheReRead_IsQuarantined_NotResumable(bool role)
    {
        // Something else gives the writer more while H7b runs. A resume cannot take it away, so the verify refuses it the way
        // the read half would have.
        var dv = NewEnv();
        var admin = dv.AddRole(dv.CustomerUnitId, "System Administrator", roleTemplateId: SecureRecordSetupProcedure.SystemAdministratorRoleTemplateId);
        var team = dv.AddTeam(dv.CustomerUnitId, "Matter Admins", isDefault: false);
        dv.OnWrite = description =>
        {
            if (description.StartsWith($"AssociateUserRole {dv.WriterAppUser}", StringComparison.Ordinal))
            {
                if (role)
                {
                    // Keeps the ontology role too: the re-read must refuse the EXTRA role, not a missing one.
                    dv.UserRoles[dv.WriterAppUser] = [dv.WriterOntologyRoleId, admin];
                }
                else
                {
                    dv.TeamMembers[team].Add(dv.WriterAppUser);
                }
            }
        };

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.OntologyWriterNotConfigured,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(role ? admin.ToString() : team.ToString());
    }

    [Fact]
    public async Task S24_RoleAssociationThatDoesNotStick_FailsTheStep_WithTheWriterCode()
    {
        var dv = NewEnv();
        dv.UserRoleAssociationsIgnoredFor.Add(dv.WriterAppUser);

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.OntologyWriterNotConfigured, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain(dv.WriterAppUser.ToString()).And.Contain(OntologyRole);
    }

    [Theory]
    [InlineData("Spaarke Ontology Writer Firm Reason Writers")]
    [InlineData("Spaarke Ontology Writer IP Right Writers")]
    public async Task S24_ProfileAssociationThatDoesNotStick_FailsTheStep_WithTheWriterCode(string profile)
    {
        var dv = NewEnv();
        dv.ProfileAssociationsIgnored.Add(dv.Profiles[profile].Single());

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.OntologyWriterNotConfigured, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain(profile);
    }

    // ------------------------------------------------------------ S25 (task 267, #2618): Basic User on the customer default team

    private static readonly string BasicUser = SecureRecordSetupProcedure.BasicUserRoleName;

    [Fact]
    public async Task S25_GivesTheCustomerDefaultTeamTheCustomerUnitCopyOfBasicUser_AndVerifiesIt()
    {
        var dv = NewEnv();

        var applied = (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>().Subject;

        dv.TeamRoles[dv.CustomerDefaultTeamId].Should().BeEquivalentTo(new[] { dv.BasicUserRoleId },
            "the customer-unit copy, never the root copy");
        dv.Writes.Should().ContainSingle(w => w == $"AssociateTeamRole {dv.CustomerDefaultTeamId} {dv.BasicUserRoleId}");
        applied.Actions.Should().Contain(a => a.Contains(BasicUser, StringComparison.Ordinal)
                                              && a.Contains(dv.CustomerDefaultTeamId.ToString(), StringComparison.Ordinal));
        dv.TeamRoles[dv.WriterDefaultTeamId].Should().BeEmpty("the writer is not in the customer unit and gets nothing from it");
        dv.TeamRoles[dv.RootDefaultTeamId].Should().NotContain(dv.RootBasicUserRoleId);
    }

    [Fact]
    public async Task S25_RoleAlreadyHeld_WritesNothing_AndOtherTeamRolesAreLeftAlone()
    {
        var dv = NewEnv();
        var other = dv.AddRole(dv.CustomerUnitId, "Spaarke Core User");
        dv.TeamRoles[dv.CustomerDefaultTeamId].UnionWith([dv.BasicUserRoleId, other]);

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();

        dv.Writes.Should().NotContain(w => w.Contains("TeamRole", StringComparison.Ordinal)
                                           && w.Contains(dv.CustomerDefaultTeamId.ToString(), StringComparison.Ordinal));
        dv.TeamRoles[dv.CustomerDefaultTeamId].Should().BeEquivalentTo(new[] { dv.BasicUserRoleId, other }, "S25 never removes a role");
    }

    [Fact]
    public async Task S25_DryRun_PlansTheAssociation_WithoutWriting()
    {
        var dv = NewEnv();

        var plan = (await RunAsync(dv, dryRun: true)).Should().BeOfType<SecureRecordSetupOutcome.Planned>().Subject.Actions;

        plan.Should().Contain(a => a.Contains(BasicUser, StringComparison.Ordinal));
        dv.TeamRoles[dv.CustomerDefaultTeamId].Should().BeEmpty();
        dv.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task S25_CustomerUnitCopyNotExactlyOne_IsResumable_NamingSpaarkeMaster_AndWritesNothing(int copies)
    {
        var dv = NewEnv();
        dv.Roles.RemoveAll(r => r.Id == dv.BasicUserRoleId);
        for (var i = 0; i < copies; i++)
        {
            dv.AddRole(dv.CustomerUnitId, BasicUser, parentRootRoleId: dv.RootBasicUserRoleId);
        }

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.BasicUserRoleUnresolved, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain(BasicUser).And.Contain("SpaarkeMaster").And.Contain("H6");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S25_CustomerUnitWithoutExactlyOneDefaultTeam_IsResumable_AndWritesNothing()
    {
        var dv = NewEnv();
        dv.AddTeam(dv.CustomerUnitId, "second default", isDefault: true);

        Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.BasicUserRoleUnresolved, FailureClass.Resumable);

        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S25_BasicUserHoldingGlobalReadOnASecureTable_IsQuarantined_AndWritesNothing()
    {
        // On the customer default team, Global Read would let every customer user read every secure record.
        var dv = NewEnv();
        var table = Set.Tables[0].LogicalName;
        var privilege = dv.TableReadPrivileges[table][0];
        dv.RolePrivileges[dv.BasicUserRoleId][privilege.Id] = (privilege.Name, "Global");

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.BasicUserRoleReachesSecureUnit,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(privilege.Name).And.Contain("Global");
        dv.TeamRoles[dv.CustomerDefaultTeamId].Should().BeEmpty();
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S25_BasicUserHoldingGlobalOnAnUncodifiedPrivilege_IsAllowed()
    {
        var dv = NewEnv();
        dv.RolePrivileges[dv.BasicUserRoleId][Guid.NewGuid()] = ("prvReadsprk_somethingelse", "Global");

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();

        dv.TeamRoles[dv.CustomerDefaultTeamId].Should().Contain(dv.BasicUserRoleId);
    }

    [Fact]
    public async Task S25_AssociationThatDoesNotStick_FailsTheVerify_Resumable()
    {
        var dv = NewEnv();
        dv.TeamRoleAssociationsIgnored = true;

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.VerifyFailed, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain(BasicUser).And.Contain(dv.CustomerDefaultTeamId.ToString());
    }

    // ------------------------------------------------------------ S29 (DEF-059): Decision Record Reader on the BFF's application users

    private static readonly string DecisionReader = SecureRecordSetupProcedure.DecisionRecordReaderRoleName;

    [Fact]
    public async Task S29_GivesBothBffApplicationUsersTheirOwnUnitsCopyOfTheReader_AndNobodyElse()
    {
        var dv = NewEnv();

        var applied = (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>().Subject;

        dv.UserRoles[dv.BffAppUser].Should().Contain(dv.DecisionReaderRoleId, "the customer-unit copy, in the user's own unit");
        dv.UserRoles[dv.MiAppUser].Should().Contain(dv.DecisionReaderRoleId);
        dv.Writes.Should().Contain($"AssociateUserRole {dv.BffAppUser} {dv.DecisionReaderRoleId}");
        dv.Writes.Should().Contain($"AssociateUserRole {dv.MiAppUser} {dv.DecisionReaderRoleId}");
        applied.Actions.Count(a => a.Contains(DecisionReader, StringComparison.Ordinal)).Should().Be(2);
        dv.UserRoles.Values.SelectMany(r => r).Should().NotContain(new[] { dv.RootDecisionReaderRoleId, dv.WriterDecisionReaderRoleId },
            "neither the root copy nor another unit's copy is ever assigned");
        dv.UserRoles.GetValueOrDefault(dv.WriterAppUser, []).Should().NotContain(dv.DecisionReaderRoleId, "the ontology writer is never given it");
        dv.TeamRoles.Values.SelectMany(r => r).Should().NotContain(new[] { dv.RootDecisionReaderRoleId, dv.DecisionReaderRoleId, dv.WriterDecisionReaderRoleId });
        dv.Writes.Should().NotContain(w => w.StartsWith("Disassociate", StringComparison.Ordinal)
                                           && (w.Contains(dv.RootDecisionReaderRoleId.ToString(), StringComparison.Ordinal)
                                               || w.Contains(dv.DecisionReaderRoleId.ToString(), StringComparison.Ordinal)
                                               || w.Contains(dv.WriterDecisionReaderRoleId.ToString(), StringComparison.Ordinal)),
            "S29 removes nothing");
    }

    [Fact]
    public async Task S29_RoleAlreadyHeldByBoth_WritesNothingForIt()
    {
        var dv = NewEnv();
        dv.UserRoles[dv.BffAppUser] = [dv.DecisionReaderRoleId];
        dv.UserRoles[dv.MiAppUser] = [dv.DecisionReaderRoleId];

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();

        dv.Writes.Should().NotContain(w => w.Contains(dv.DecisionReaderRoleId.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task S29_OneUserAlreadyHoldingIt_OnlyTheOtherIsWritten()
    {
        var dv = NewEnv();
        dv.UserRoles[dv.BffAppUser] = [dv.DecisionReaderRoleId];

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();

        dv.Writes.Should().NotContain($"AssociateUserRole {dv.BffAppUser} {dv.DecisionReaderRoleId}");
        dv.Writes.Should().Contain($"AssociateUserRole {dv.MiAppUser} {dv.DecisionReaderRoleId}");
    }

    [Fact]
    public async Task S29_DryRun_PlansTheAssignments_WithoutWriting()
    {
        var dv = NewEnv();

        var plan = (await RunAsync(dv, dryRun: true)).Should().BeOfType<SecureRecordSetupOutcome.Planned>().Subject.Actions;

        plan.Count(a => a.Contains(DecisionReader, StringComparison.Ordinal)).Should().Be(2);
        dv.UserRoles.GetValueOrDefault(dv.BffAppUser, []).Should().NotContain(dv.DecisionReaderRoleId);
        dv.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("root")]
    [InlineData("copy0")]
    [InlineData("copy2")]
    public async Task S29_RoleNotShipped_IsResumable_NamingTheSpaarkeMasterRelease_AndWritesNothing(string missing)
    {
        var dv = NewEnv();
        switch (missing)
        {
            case "root":
                dv.Roles.RemoveAll(r => r.Name == DecisionReader);
                break;
            case "copy0":
                dv.Roles.RemoveAll(r => r.Id == dv.DecisionReaderRoleId);
                break;
            default:
                dv.AddRole(dv.CustomerUnitId, DecisionReader, parentRootRoleId: dv.RootDecisionReaderRoleId);
                break;
        }

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.DecisionRecordReaderRoleUnresolved, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain(DecisionReader).And.Contain("1.3.1.0").And.Contain("H6");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S29_RootRoleWithAnExtraPrivilege_IsResumable_NamingTheScript_AndWritesNothing()
    {
        var dv = NewEnv();
        dv.RolePrivileges[dv.RootDecisionReaderRoleId][Guid.NewGuid()] = ("prvReadsprk_matter", "Basic");

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.DecisionRecordReaderRoleDrift, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain("prvReadsprk_matter").And.Contain("Set-BffDecisionRecordReaderRole.ps1");
        dv.Writes.Should().BeEmpty("H7b removes no privilege from a role SpaarkeMaster ships");
        dv.RolePrivileges[dv.RootDecisionReaderRoleId].Should().HaveCount(2);
    }

    private static readonly string[] AcmeSharePointFour =
        ["prvReadSharePointDocument", "prvReadSharePointData", "prvWriteSharePointData", "prvCreateSharePointData"];

    [Fact]
    public async Task S29_RootRoleWithTheAcmeFivePrivilegeSet_Passes_ReportsTheFourPlatformAdded_AndWritesNoStrip()
    {
        // The managed stamp ACME after a SpaarkeMaster 1.3.2.1 import: the declared privilege plus the SharePoint four, all Global.
        var dv = NewEnv();
        foreach (var name in AcmeSharePointFour)
        {
            dv.RolePrivileges[dv.RootDecisionReaderRoleId][Guid.NewGuid()] = (name, "Global");
        }

        var applied = (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>().Subject;

        var note = applied.State.Notes!.Should().ContainSingle(n => n.Contains("tolerated platform-added", StringComparison.Ordinal)).Subject;
        note.Should().Contain(DecisionReader);
        foreach (var name in AcmeSharePointFour)
        {
            note.Should().Contain($"{name} at Global");
        }
        note.Should().NotContain(SecureRecordSetupProcedure.DecisionRecordReaderPrivilege, "the declared privilege is not 'platform-added'");
        dv.RolePrivileges[dv.RootDecisionReaderRoleId].Should().HaveCount(5, "S29 is verify-only: nothing is stripped");
        dv.Writes.Should().NotContain(w => w.Contains(dv.RootDecisionReaderRoleId.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task S29_RootRoleHoldingOnlyTheDeclaredPrivilege_ReportsNoToleratedPrivileges()
    {
        var applied = (await RunAsync(NewEnv())).Should().BeOfType<SecureRecordSetupOutcome.Applied>().Subject;

        applied.State.Notes.Should().NotContain(n => n.Contains("tolerated platform-added", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Basic")]
    [InlineData("Local")]
    [InlineData("Deep")]
    public async Task S29_ToleratedPlatformPrivilege_IsTolerated_AtAnyDepth(string depth)
    {
        var dv = NewEnv();
        dv.RolePrivileges[dv.RootDecisionReaderRoleId][Guid.NewGuid()] = ("prvReadPluginAssembly", depth);

        var applied = (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>().Subject;

        applied.State.Notes!.Should().ContainSingle(n => n.Contains($"prvReadPluginAssembly at {depth}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task S29_ExtraPrivilegeOutsideTheAllowList_BesideTheTolerated_IsDrift_NamingOnlyTheNonAllowListed()
    {
        var dv = NewEnv();
        foreach (var name in AcmeSharePointFour)
        {
            dv.RolePrivileges[dv.RootDecisionReaderRoleId][Guid.NewGuid()] = (name, "Global");
        }
        dv.RolePrivileges[dv.RootDecisionReaderRoleId][Guid.NewGuid()] = ("prvWritesprk_DecisionRecord", "Global");

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.DecisionRecordReaderRoleDrift, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain("prvWritesprk_DecisionRecord at Global");
        refused.Diagnostic.Should().NotContain("prvReadSharePointData at", "a tolerated privilege is not named as drift");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S29_DeclaredPrivilegeMissing_WithTheTolerated_IsDrift()
    {
        var dv = NewEnv();
        dv.RolePrivileges[dv.RootDecisionReaderRoleId].Clear();
        foreach (var name in AcmeSharePointFour)
        {
            dv.RolePrivileges[dv.RootDecisionReaderRoleId][Guid.NewGuid()] = (name, "Global");
        }

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.DecisionRecordReaderRoleDrift, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain("does not hold prvReadsprk_DecisionRecord at Global");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S29_DeclaredPrivilegeAtLocal_WithTheTolerated_IsDrift()
    {
        var dv = NewEnv();
        var declared = dv.RolePrivileges[dv.RootDecisionReaderRoleId].Single();
        dv.RolePrivileges[dv.RootDecisionReaderRoleId][declared.Key] = (declared.Value.Name, "Local");
        foreach (var name in AcmeSharePointFour)
        {
            dv.RolePrivileges[dv.RootDecisionReaderRoleId][Guid.NewGuid()] = (name, "Global");
        }

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.DecisionRecordReaderRoleDrift, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain("does not hold prvReadsprk_DecisionRecord at Global");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public void S29_PlatformAddedAllowList_IsExactlyTheNineNamedInTheEbillingNotes_AndExcludesTheDeclaredPrivilege()
    {
        SecureRecordSetupProcedure.DecisionRecordReaderPlatformAddedPrivileges.Should().BeEquivalentTo(
            "prvReadPluginAssembly", "prvReadPluginType", "prvReadSdkMessage", "prvReadSdkMessageProcessingStep",
            "prvReadSdkMessageProcessingStepImage", "prvCreateSharePointData", "prvReadSharePointData",
            "prvWriteSharePointData", "prvReadSharePointDocument");
        SecureRecordSetupProcedure.DecisionRecordReaderPlatformAddedPrivileges.Should()
            .NotContain(SecureRecordSetupProcedure.DecisionRecordReaderPrivilege);
    }

    [Theory]
    [InlineData("Basic")]
    [InlineData("Deep")]
    [InlineData("Local")]
    public async Task S29_RootRoleHoldingItsPrivilegeBelowGlobal_IsResumable_AndWritesNothing(string depth)
    {
        var dv = NewEnv();
        var privilege = dv.RolePrivileges[dv.RootDecisionReaderRoleId].Single();
        dv.RolePrivileges[dv.RootDecisionReaderRoleId][privilege.Key] = (privilege.Value.Name, depth);

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.DecisionRecordReaderRoleDrift, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain("prvReadsprk_DecisionRecord").And.Contain("Global");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task S29_RootRoleHoldingNothing_IsResumable_AndWritesNothing()
    {
        var dv = NewEnv();
        dv.RolePrivileges[dv.RootDecisionReaderRoleId].Clear();

        Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.DecisionRecordReaderRoleDrift, FailureClass.Resumable);

        dv.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("person")]
    [InlineData("otherAppUser")]
    [InlineData("team")]
    [InlineData("holderOfAnotherUnitsCopy")]
    public async Task S29_AnyOtherHolder_IsDrift_Reported_NeverRemoved_AndNothingIsWritten(string holder)
    {
        var dv = NewEnv();
        Guid foreign;
        switch (holder)
        {
            case "person":
                foreign = dv.AddUser(dv.CustomerUnitId, isApplicationUser: false);
                dv.UserRoles[foreign] = [dv.DecisionReaderRoleId];
                break;
            case "otherAppUser":
                foreign = dv.AddUser(dv.CustomerUnitId, isApplicationUser: true);
                dv.UserApplicationId[foreign] = Guid.NewGuid();
                dv.UserRoles[foreign] = [dv.DecisionReaderRoleId];
                break;
            case "team":
                foreign = dv.CustomerDefaultTeamId;
                dv.TeamRoles[foreign].Add(dv.DecisionReaderRoleId);
                break;
            default:
                // A person holding ANOTHER unit's copy is a holder too (every copy is checked, not only the customer unit's).
                foreign = dv.AddUser(dv.RootUnitId, isApplicationUser: false);
                dv.UserRoles[foreign] = [dv.WriterDecisionReaderRoleId];
                break;
        }

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.DecisionRecordReaderRoleForeignHolder,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain(foreign.ToString()).And.Contain(DecisionReader);
        dv.Writes.Should().BeEmpty("the foreign holder is reported and never removed, and nothing else is written either");
        (dv.UserRoles.Values.SelectMany(r => r).Concat(dv.TeamRoles.Values.SelectMany(r => r)))
            .Should().Contain(id => id == dv.DecisionReaderRoleId || id == dv.WriterDecisionReaderRoleId, "the holder stays");
    }

    [Fact]
    public async Task S29_SystemAdministrator_IsNeverTouched()
    {
        var dv = NewEnv();
        var admin = dv.SystemAdministratorRoleIn(dv.CustomerUnitId);
        dv.UserRoles[dv.BffAppUser] = [admin];

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();

        dv.UserRoles[dv.BffAppUser].Should().BeEquivalentTo(new[] { admin, dv.DecisionReaderRoleId });
        dv.Writes.Should().NotContain(w => w.Contains(admin.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task S29_AssignmentThatDoesNotStick_FailsTheVerify_Resumable_WithItsOwnCode()
    {
        var dv = NewEnv();
        dv.UserRoles[dv.MiAppUser] = [dv.OntologyRoleId]; // S23 is satisfied, so only the S29 association is the problem
        dv.UserRoleAssociationsIgnoredFor.Add(dv.MiAppUser);

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.DecisionRecordReaderRoleNotHeld, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain(dv.MiAppUser.ToString()).And.Contain(DecisionReader);
    }

    private static Guid SecureUnit(FakeSecureRecordSetupDataverse dv)
    {
        var id = Guid.NewGuid();
        dv.Units.Add(new SecureSetupBusinessUnit(id, Set.BusinessUnitName, dv.RootUnitId));
        dv.AddTeam(id, Set.BusinessUnitName, isDefault: true);
        return id;
    }
}
