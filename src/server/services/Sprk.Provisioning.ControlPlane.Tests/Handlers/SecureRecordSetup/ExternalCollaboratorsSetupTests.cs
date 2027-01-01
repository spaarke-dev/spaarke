// -----------------------------------------------------------------------------
// ExternalCollaboratorsSetupTests.cs
//
// H7b S30 (owner decision 2026-12-08) — the External Collaborators unit, its default team and the "Spaarke External
// Collaborator" role, created on every stamp from the embedded config/external-collaborator-role.json. The C# mirror of
// tests/scripts/Set-ExternalCollaboratorRole.Tests.ps1 over the in-memory environment:
// Must-not-fire: an empty environment gets the unit and the role exactly as the file defines them (the platform's injected
//   privileges stripped, the new team's System Administrator taken off) and a second run writes nothing; a dry run writes
//   nothing and plans both; a clean setup writes nothing; a holder homed in the unit is accepted.
// Must-fire (each before any write): PRIVILEGE MISSING, PRIVILEGE DEPTH, PRIVILEGE OUTSIDE THE FILE, NEVER-TABLE PRIVILEGE
//   (each P3 table), WRITE USER, DEFAULT TEAM ROLE (Core User, Billing Administrator, …), ROLE HOLDER (team, user outside the
//   unit), ROLE PLACE, ROLE INHERITANCE, a unit under the Secure Record unit or reserved, and a platform depth that is not
//   the lowest the privilege supports. BU PARENT and two units of the name: SecureRecordSetupProcedureTests (S24).
// -----------------------------------------------------------------------------

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Provisioning.ControlPlane.Handlers;
using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers.SecureRecordSetup;

public sealed class ExternalCollaboratorsSetupTests
{
    private const string UnitName = "External Collaborators";
    private const string RoleName = "Spaarke External Collaborator";
    private static readonly SecureRecordOwnerRoleSet Set = SecureRecordOwnerRoleSet.Embedded;
    private static readonly ExternalCollaboratorRoleDefinition Definition = ExternalCollaboratorRoleDefinition.Embedded;
    private static readonly SecureRecordSetupTarget Target = new("https://spaarke-acme.crm.dynamics.com/", "tenant", "bff-app");

    private static Task<SecureRecordSetupOutcome> RunAsync(FakeSecureRecordSetupDataverse dv, bool dryRun = false)
        => new SecureRecordSetupProcedure(dv, NullLogger.Instance)
            .RunAsync(new SecureRecordSetupRequest(Target, Set, [dv.BffAppUser, dv.MiAppUser], dv.MiAppUser, dv.WriterAppUser,
                dv.CustomerUnitId, dv.WriterUnitId, dryRun)
            { ApplicationIds = dv.ApplicationIds }, CancellationToken.None);

    private static FakeSecureRecordSetupDataverse NewEnv() => FakeSecureRecordSetupDataverse.NewEnvironment(Set);

    /// <summary>Everything the file declares: privilege id → depth, from the fake's metadata.</summary>
    private static Dictionary<Guid, string> Declared(FakeSecureRecordSetupDataverse dv)
    {
        var declared = new Dictionary<Guid, string>();
        foreach (var grant in Definition.Lineage)
        {
            foreach (var access in grant.Access)
            {
                declared[dv.TableMetadata[grant.LogicalName].Privileges.Single(p => p.PrivilegeType == access).Id] = "Basic";
            }
        }
        foreach (var grant in Definition.Catalogs)
        {
            foreach (var access in grant.Access)
            {
                declared[dv.TableMetadata[grant.LogicalName].Privileges.Single(p => p.PrivilegeType == access).Id] = "Global";
            }
        }
        foreach (var grant in Definition.Platform)
        {
            declared[dv.Privilege(grant.PrivilegeName).Id] = grant.Depth;
        }
        return declared;
    }

    private static SecureRecordSetupOutcome.Refused Refused(SecureRecordSetupOutcome outcome, string code, FailureClass failureClass)
    {
        var refused = outcome.Should().BeOfType<SecureRecordSetupOutcome.Refused>().Subject;
        refused.RejectionCode.Should().Be(code, refused.Diagnostic);
        refused.Class.Should().Be(failureClass);
        return refused;
    }

    /// <summary>A refusal before any write: the diagnostic says so and nothing was recorded.</summary>
    private static SecureRecordSetupOutcome.Refused RefusedBeforeAnyWrite(FakeSecureRecordSetupDataverse dv, SecureRecordSetupOutcome outcome, string code)
    {
        var refused = Refused(outcome, code, FailureClass.QuarantineRequired);
        refused.Diagnostic.Should().Contain("Nothing was written");
        refused.Diagnostic.Should().Contain("scripts/Set-ExternalCollaboratorRole.ps1 -EnvironmentUrl <url> -Verify");
        dv.Writes.Should().BeEmpty();
        return refused;
    }

    // ------------------------------------------------------------ must-not-fire

    [Fact]
    public async Task EmptyEnvironment_GetsTheUnitAndTheRole_ExactlyAsTheFileDefinesThem_AndASecondRunWritesNothing()
    {
        var dv = NewEnv();

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();

        var unit = dv.Unit(UnitName)!;
        unit.ParentId.Should().Be(dv.RootUnitId, "the file's parent is the root");
        var team = dv.DefaultTeamOf(unit.Id);
        dv.TeamRoles[team.Id].Should().BeEmpty("the new team arrived with System Administrator; the team holds no role");
        dv.Writes.Should().Contain(w => w.StartsWith($"DisassociateTeamRole {team.Id}", StringComparison.Ordinal));
        dv.ProfileTeams.Values.Should().NotContain(teams => teams.Contains(team.Id), "S11/S16 leave the team out of every profile");
        var role = dv.Role(unit.Id, RoleName)!;
        role.ParentRootRoleId.Should().Be(role.Id, "created IN the unit (D-4)");
        dv.RoleIsInherited[role.Id].Should().Be(1);
        var declared = Declared(dv);
        dv.RolePrivileges[role.Id].ToDictionary(kv => kv.Key, kv => kv.Value.Depth).Should().BeEquivalentTo(declared,
            "exactly the file's privileges at their depths; the SharePoint Create/Write the platform injects are stripped");
        dv.RolePrivileges[role.Id].Values.Should().NotContain(v => v.Name == "prvCreateSharePointData" || v.Name == "prvWriteSharePointData");
        dv.TeamRoles.Values.Should().NotContain(roles => roles.Contains(role.Id), "no team holds the role");
        dv.UserRoles.Values.Should().NotContain(roles => roles.Contains(role.Id), "no user is assigned the role here");

        dv.Writes.Clear();
        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();
        dv.Writes.Should().BeEmpty("a second run is a no-op");
    }

    [Fact]
    public async Task DryRun_OnAnEmptyEnvironment_PlansTheUnitAndTheRole_AndWritesNothing()
    {
        var dv = NewEnv();

        var planned = (await RunAsync(dv, dryRun: true)).Should().BeOfType<SecureRecordSetupOutcome.Planned>().Subject;

        planned.Actions.Should().Contain(a => a.StartsWith($"create business unit '{UnitName}' under the root unit", StringComparison.Ordinal));
        planned.Actions.Should().Contain($"create the role '{RoleName}' in '{UnitName}' (isinherited 1)");
        planned.Actions.Should().Contain(a => a.StartsWith($"add ", StringComparison.Ordinal) && a.Contains(" at Basic to ", StringComparison.Ordinal)
                                              && a.Contains(dv.Privilege("prvReadsprk_matter").Name + ",", StringComparison.Ordinal));
        planned.Actions.Should().Contain(a => a.Contains(" at Local to ", StringComparison.Ordinal) && a.Contains("prvReadUser,", StringComparison.Ordinal));
        dv.Writes.Should().BeEmpty();
        dv.Unit(UnitName).Should().BeNull();
    }

    [Fact]
    public async Task ACleanSetup_WritesNothingForTheUnitOrTheRole()
    {
        var dv = NewEnv();
        var (unitId, teamId, roleId) = dv.AddExternalCollaboratorsSetup();

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();

        dv.Writes.Should().NotContain(w => w.Contains(UnitName, StringComparison.Ordinal) || w.Contains(RoleName, StringComparison.Ordinal)
                                           || w.Contains(roleId.ToString(), StringComparison.Ordinal) || w.Contains(teamId.ToString(), StringComparison.Ordinal));
        dv.Units.Count(u => u.Name == UnitName).Should().Be(1);
        dv.Roles.Count(r => r.Name == RoleName).Should().Be(1);
        dv.RolePrivileges[roleId].ToDictionary(kv => kv.Key, kv => kv.Value.Depth).Should().BeEquivalentTo(Declared(dv));
        dv.Unit(UnitName)!.Id.Should().Be(unitId);
    }

    [Fact]
    public async Task AUnitWithoutTheRole_GetsTheRoleInIt()
    {
        var dv = NewEnv();
        var (unitId, _) = dv.AddExternalCollaboratorsUnit();

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();

        dv.Writes.Should().NotContain(w => w.StartsWith($"CreateBusinessUnit {UnitName}", StringComparison.Ordinal));
        dv.Role(unitId, RoleName).Should().NotBeNull();
    }

    [Fact]
    public async Task AHolderHomedInTheUnit_IsAccepted()
    {
        var dv = NewEnv();
        var (unitId, _, roleId) = dv.AddExternalCollaboratorsSetup();
        var flagged = dv.AddUser(unitId, isApplicationUser: false);
        dv.UserRoles[flagged] = [roleId];

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();
    }

    // ------------------------------------------------------------ must-fire: the role's privileges

    [Fact]
    public async Task AMissingPrivilege_IsRefused_NeverRepaired()
    {
        var dv = NewEnv();
        var (_, _, roleId) = dv.AddExternalCollaboratorsSetup();
        var memo = dv.Privilege("prvReadsprk_memo");
        dv.RolePrivileges[roleId].Remove(memo.Id);

        var refused = RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorRolePrivilegesDiffer);

        refused.Diagnostic.Should().Contain($"PRIVILEGE MISSING [{memo.Name} at Basic]");
    }

    [Fact]
    public async Task APrivilegeAtTheWrongDepth_IsRefused()
    {
        var dv = NewEnv();
        var (_, _, roleId) = dv.AddExternalCollaboratorsSetup();
        var read = dv.Privilege("prvReadsprk_matter");
        dv.RolePrivileges[roleId][read.Id] = (read.Name, "Deep");

        var refused = RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorRolePrivilegesDiffer);

        refused.Diagnostic.Should().Contain($"PRIVILEGE DEPTH [{read.Name} at Deep, expected Basic]");
    }

    [Fact]
    public async Task AnExtraPrivilege_IsRefused()
    {
        var dv = NewEnv();
        var (_, _, roleId) = dv.AddExternalCollaboratorsSetup();
        var share = dv.Privilege("prvSharesprk_matter");
        dv.RolePrivileges[roleId][share.Id] = (share.Name, "Basic");

        var refused = RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorRolePrivilegesDiffer);

        refused.Diagnostic.Should().Contain("PRIVILEGE OUTSIDE THE FILE [prvSharesprk_matter at Basic]");
    }

    [Theory]
    [InlineData("sprk_procedure")]
    [InlineData("sprk_procedureversion")]
    [InlineData("sprk_procedureassignment")]
    [InlineData("sprk_storedfile")]
    [InlineData("sprk_invoice")]
    public async Task APrivilegeOnANeverTable_IsRefused(string table)
    {
        var dv = NewEnv();
        var (_, _, roleId) = dv.AddExternalCollaboratorsSetup();
        var read = dv.Privilege($"prvRead{table}");
        dv.RolePrivileges[roleId][read.Id] = (read.Name, "Basic");

        var refused = RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorRoleForbiddenPrivilege);

        refused.Diagnostic.Should().Contain($"NEVER-TABLE PRIVILEGE {read.Name} ({table})");
    }

    [Fact]
    public async Task PrvWriteUser_IsRefused()
    {
        var dv = NewEnv();
        var (_, _, roleId) = dv.AddExternalCollaboratorsSetup();
        var writeUser = dv.Privilege("prvWriteUser");
        dv.RolePrivileges[roleId][writeUser.Id] = (writeUser.Name, "Local");

        var refused = RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorRoleForbiddenPrivilege);

        refused.Diagnostic.Should().Contain("WRITE USER");
    }

    // ------------------------------------------------------------ must-fire: the default team, holders, placement

    [Theory]
    [InlineData("Spaarke Core User")]
    [InlineData("Billing Administrator")]
    [InlineData("Spaarke Basic User")]
    [InlineData("Spaarke External Collaborator")]
    public async Task ARoleOnTheDefaultTeam_IsRefused(string roleName)
    {
        var dv = NewEnv();
        var (unitId, teamId, ecRoleId) = dv.AddExternalCollaboratorsSetup();
        dv.TeamRoles[teamId].Add(roleName == RoleName ? ecRoleId : dv.AddRole(unitId, roleName, parentRootRoleId: Guid.NewGuid()));

        var refused = RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorsTeamHoldsRole);

        refused.Diagnostic.Should().Contain($"DEFAULT TEAM ROLE: the unit's default team 'External Collaborators' ({teamId}) holds roles ['{roleName}'");
    }

    [Fact]
    public async Task ACoreUserCopyOnTheDefaultTeam_IsRefusedAsADefaultTeamRole()
    {
        // The shipped Core User is a root role copied into every unit; its copy in the unit is what a person would add.
        var dv = NewEnv();
        var (unitId, teamId, _) = dv.AddExternalCollaboratorsSetup();
        var copy = dv.AddRole(unitId, SecureRecordSetupProcedure.CoreUserRoleName, parentRootRoleId: dv.CoreUserRoleId);
        dv.TeamRoles[teamId].Add(copy);

        var refused = RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorsTeamHoldsRole);

        refused.Diagnostic.Should().Contain($"'{SecureRecordSetupProcedure.CoreUserRoleName}' {copy}");
    }

    [Fact]
    public async Task ATeamHoldingTheRole_IsRefused()
    {
        var dv = NewEnv();
        var (_, _, roleId) = dv.AddExternalCollaboratorsSetup();
        dv.TeamRoles[dv.CustomerDefaultTeamId].Add(roleId);

        var refused = RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorRoleWrongHolder);

        refused.Diagnostic.Should().Contain($"ROLE HOLDER: teams [{dv.CustomerDefaultTeamId}]");
    }

    [Fact]
    public async Task AHolderHomedOutsideTheUnit_IsRefused()
    {
        var dv = NewEnv();
        var (_, _, roleId) = dv.AddExternalCollaboratorsSetup();
        var user = dv.AddUser(dv.CustomerUnitId, isApplicationUser: false);
        dv.UserRoles[user] = [roleId];

        var refused = RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorRoleWrongHolder);

        refused.Diagnostic.Should().Contain($"ROLE HOLDER: users [{user}]");
    }

    [Fact]
    public async Task ARoleOfTheNameOutsideTheUnit_IsRefused_EvenWhenTheUnitDoesNotExistYet()
    {
        var dv = NewEnv();
        var rootRole = dv.AddRole(dv.RootUnitId, RoleName);

        var refused = RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorRoleMisplaced);

        refused.Diagnostic.Should().Contain($"ROLE PLACE: roles named '{RoleName}' exist outside '{UnitName}'").And.Contain(rootRole.ToString());
        dv.Unit(UnitName).Should().BeNull("nothing is created next to a misplaced role");
    }

    [Fact]
    public async Task TwoRolesOfTheNameCreatedInTheUnit_AreRefused()
    {
        var dv = NewEnv();
        var (unitId, _, _) = dv.AddExternalCollaboratorsSetup();
        dv.AddRole(unitId, RoleName);

        var refused = RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorRoleMisplaced);

        refused.Diagnostic.Should().Contain($"ROLE PLACE: 2 roles named '{RoleName}' were created in '{UnitName}'");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(null)]
    public async Task IsInheritedOtherThanOne_IsRefused_NeverSet(int? isInherited)
    {
        var dv = NewEnv();
        var (_, _, roleId) = dv.AddExternalCollaboratorsSetup();
        dv.RoleIsInherited[roleId] = isInherited;

        var refused = RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorRoleWrongInheritance);

        refused.Diagnostic.Should().Contain("ROLE INHERITANCE");
    }

    [Fact]
    public async Task AUnitUnderTheSecureRecordUnit_IsRefused()
    {
        var dv = NewEnv();
        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();
        var secureUnit = dv.Unit(Set.BusinessUnitName)!;
        dv.Units.RemoveAll(u => u.Name == UnitName);
        dv.AddExternalCollaboratorsUnit(parentId: secureUnit.Id);
        dv.Writes.Clear();

        Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorsBusinessUnitWrongParent, FailureClass.QuarantineRequired);
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task AUnitHoldingTheSecureRecordOwnerRole_IsRefusedAsReserved()
    {
        // The Secure Record unit renamed to the External Collaborators name: it is known by the role it holds.
        var dv = NewEnv();
        var (unitId, _) = dv.AddExternalCollaboratorsUnit();
        dv.AddRole(unitId, Set.RoleName);

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorsBusinessUnitIsReservedUnit,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain("Nothing was written");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task TheOntologyWriterUnitUnderTheName_IsRefusedAsReserved()
    {
        var dv = NewEnv();
        dv.RenameUnit(dv.WriterUnitId, UnitName);

        Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorsBusinessUnitIsReservedUnit, FailureClass.QuarantineRequired);
        dv.Writes.Should().BeEmpty();
    }

    // ------------------------------------------------------------ must-fire: metadata

    [Fact]
    public async Task APlatformPrivilegeDeclaredAboveTheLowestDepthItSupports_IsRefused()
    {
        // The Pester mirror declares prvReadUserQuery at Global over metadata whose lowest is Basic; here the file stays and
        // metadata says the lowest is Local — the same mismatch.
        var dv = NewEnv();
        var index = dv.NamedPrivileges.FindIndex(p => p.Name == "prvReadUserQuery");
        dv.NamedPrivileges[index] = dv.NamedPrivileges[index] with { CanBeBasic = false };

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorRoleMetadataMismatch, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain("'prvReadUserQuery' is declared at Basic; the lowest depth it supports is Local");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ALineageTableMissingFromMetadata_IsRefused()
    {
        var dv = NewEnv();
        dv.TableMetadata.Remove("sprk_memo");

        Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorRoleMetadataMismatch, FailureClass.Resumable)
            .Diagnostic.Should().Contain("lineage table 'sprk_memo' is not in this environment's metadata");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task AUserOwnedCatalog_IsRefused()
    {
        var dv = NewEnv();
        dv.AddTableMetadata("sprk_mattertype_ref", "UserOwned");

        Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorRoleMetadataMismatch, FailureClass.Resumable)
            .Diagnostic.Should().Contain("'sprk_mattertype_ref' is 'UserOwned', not OrganizationOwned");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ANeverTableAbsentFromTheEnvironment_IsANote_NotARefusal()
    {
        var dv = NewEnv();
        dv.TableMetadata.Remove("sprk_affinity");

        var applied = (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>().Subject;

        applied.State.Notes.Should().Contain(n => n.Contains("never table 'sprk_affinity' is not in this environment", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------ verify after the writes

    [Fact]
    public async Task PrivilegesNotVisibleAfterTheWrites_AreResumable()
    {
        var dv = NewEnv();
        dv.AddExternalCollaboratorsUnit();
        dv.AddProductContentOwnerSetup();   // S31 configured: its own add (which would also not stick) refuses before S30 otherwise
        dv.AddPrivilegesIsIgnored = true;

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.VerifyFailed, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain("PRIVILEGE MISSING");
    }

    [Fact]
    public async Task ARoleAddedToTheNewTeamDuringTheRun_IsRefusedAtTheReRead()
    {
        var dv = NewEnv();
        var added = false;
        dv.OnWrite = w =>
        {
            if (!added && w.StartsWith("AssociateProfileTeam", StringComparison.Ordinal) && dv.Unit(UnitName) is { } unit)
            {
                added = true;
                dv.TeamRoles[dv.DefaultTeamOf(unit.Id).Id].Add(dv.CoreUserRoleId);
            }
        };

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.ExternalCollaboratorsTeamHoldsRole, FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().StartWith("After the writes: DEFAULT TEAM ROLE");
    }
}
