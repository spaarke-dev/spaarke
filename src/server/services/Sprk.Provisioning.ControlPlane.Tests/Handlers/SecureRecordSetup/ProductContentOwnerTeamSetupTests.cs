// -----------------------------------------------------------------------------
// ProductContentOwnerTeamSetupTests.cs
//
// H7b S31 (rules-engine-r1 Q-700-1; uac-r2 conditions 1-8) — the memberless "Spaarke Product Content Owners" team in the ROOT
// unit and its "Product Content Owner" role, from the embedded config/product-content-owner-role.json. The C# port of the
// intent of tests/scripts/Deploy-RulesProductContentOwnerTeam.Tests.ps1, over the in-memory environment. Every test first runs
// H7b once with a product content definition whose table is not in metadata (everything else configured, S31 deferred), then
// with the embedded one, so the writes recorded are S31's alone. sprk_ruleset and sprk_storedfile are in the Secure Record
// Owners set too, so S5 already refuses a stamp without them or with a differently cased name before S31 reads anything: the
// deferral and S31's own name checks are proved with a definition naming another table.
// Must-not-fire: a fresh create (creator removed before anything else, injected privileges stripped after the create and after
//   AddPrivilegesRole, the association LAST) and a second run that writes nothing; a dry run that writes nothing; a correct
//   setup that writes nothing; a correct role missing a declared privilege gets it (and only the re-injected privileges come
//   off); deferral on a package without sprk_ruleset (zero writes, nothing created).
// Must-fire (each before any write, unless the case is the write itself): TEAM PLACE, TEAM DUPLICATE, TEAM TYPE, TEAM DEFAULT,
//   TEAM MEMBERS, TEAM ROLE, ROLE DUPLICATE, PRIVILEGE OUTSIDE THE FILE (the interrupted run: refused, not stripped), PRIVILEGE
//   DEPTH, ROLE HELD BY USER (root role and a copy), ROLE HELD BY OTHER TEAM (root role and a copy), a privilege name that
//   differs only in case, two Read privileges, the creator strip that does not stick or faults (never associated), the strip
//   that does not stick (never associated), and a failed read (nothing written).
// -----------------------------------------------------------------------------

using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Provisioning.ControlPlane.Handlers;
using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers.SecureRecordSetup;

public sealed class ProductContentOwnerTeamSetupTests
{
    private const string TeamName = FakeSecureRecordSetupDataverse.ProductContentTeamName;
    private const string RoleName = FakeSecureRecordSetupDataverse.ProductContentRoleName;
    private static readonly SecureRecordOwnerRoleSet Set = SecureRecordOwnerRoleSet.Embedded;
    private static readonly SecureRecordSetupTarget Target = new("https://spaarke-acme.crm.dynamics.com/", "tenant", "bff-app");

    private static Task<SecureRecordSetupOutcome> RunAsync(
        FakeSecureRecordSetupDataverse dv, bool dryRun = false, ProductContentOwnerRoleDefinition? definition = null)
        => new SecureRecordSetupProcedure(dv, NullLogger.Instance)
            .RunAsync(new SecureRecordSetupRequest(Target, Set, [dv.BffAppUser, dv.MiAppUser], dv.MiAppUser, dv.WriterAppUser,
                dv.CustomerUnitId, dv.WriterUnitId, dryRun)
            {
                ApplicationIds = dv.ApplicationIds,
                ProductContentOwnerRole = definition ?? ProductContentOwnerRoleDefinition.Embedded,
            }, CancellationToken.None);

    /// <summary>The embedded definition with its tables replaced (a table the environment does not have, or names another way).</summary>
    private static ProductContentOwnerRoleDefinition Definition(params (string Table, string Privilege)[] tables)
    {
        var node = JsonNode.Parse(ProductContentOwnerRoleDefinition.EmbeddedBytes())!.AsObject();
        node["tables"] = new JsonArray(tables
            .Select(t => (JsonNode)new JsonObject { ["logicalName"] = t.Table, ["privilegeName"] = t.Privilege })
            .ToArray());
        return ProductContentOwnerRoleDefinition.Parse(node.ToJsonString());
    }

    private static readonly ProductContentOwnerRoleDefinition NotYetInstalled = Definition(("sprk_notyetinstalled", "prvReadsprk_NotYetInstalled"));

    /// <summary>Every other H7b step configured (S31 deferred on the first run), writes cleared; the platform adds a team's creator.</summary>
    private static async Task<FakeSecureRecordSetupDataverse> ConfiguredEnvAsync()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        Applied(await RunAsync(dv, definition: NotYetInstalled)).State.ProductContentOwners!.Status.Should().Be("Deferred");
        dv.Teams.Should().NotContain(t => t.Name == TeamName);
        dv.Writes.Clear();
        dv.CreateOwnerTeamAddsMember = dv.BffAppUser;   // the platform adds the caller to a team it creates
        return dv;
    }

    private static SecureRecordSetupOutcome.Applied Applied(SecureRecordSetupOutcome outcome)
    {
        if (outcome is SecureRecordSetupOutcome.Refused refused)
        {
            throw new Xunit.Sdk.XunitException($"Refused {refused.RejectionCode}: {refused.Diagnostic}");
        }
        return outcome.Should().BeOfType<SecureRecordSetupOutcome.Applied>().Subject;
    }

    private static Guid[] Declared(FakeSecureRecordSetupDataverse dv) => [dv.RulesetReadPrivilegeId, dv.StoredFileReadPrivilegeId];

    private static SecureRecordSetupOutcome.Refused Refused(SecureRecordSetupOutcome outcome, string code, FailureClass failureClass)
    {
        var refused = outcome.Should().BeOfType<SecureRecordSetupOutcome.Refused>().Subject;
        refused.RejectionCode.Should().Be(code, refused.Diagnostic);
        refused.Class.Should().Be(failureClass);
        return refused;
    }

    /// <summary>A refusal before any write: the diagnostic says so, nothing was recorded, and no systemuser id is named.</summary>
    private static SecureRecordSetupOutcome.Refused RefusedBeforeAnyWrite(
        FakeSecureRecordSetupDataverse dv, SecureRecordSetupOutcome outcome, string code, FailureClass failureClass)
    {
        var refused = Refused(outcome, code, failureClass);
        refused.Diagnostic.Should().Contain("Nothing was written");
        dv.Writes.Should().BeEmpty();
        NamesNoUser(dv, refused.Diagnostic);
        return refused;
    }

    private static void NamesNoUser(FakeSecureRecordSetupDataverse dv, string text)
    {
        foreach (var user in dv.UserUnit.Keys.Concat(dv.UserRoles.Keys).Concat(dv.TeamMembers.Values.SelectMany(m => m)).Distinct())
        {
            text.Should().NotContain(user.ToString(), "a diagnostic never names a systemuser id");
        }
    }

    private static SecureSetupRole RootRole(FakeSecureRecordSetupDataverse dv) => dv.Role(dv.RootUnitId, RoleName)!;

    private static SecureSetupTeam Team(FakeSecureRecordSetupDataverse dv) => dv.Team(dv.RootUnitId, TeamName, isDefault: false)!;

    // ------------------------------------------------------------ must-not-fire

    [Fact]
    public async Task FreshCreate_TeamThenCreatorRemovedAtOnce_RoleStrippedAfterCreateAndAfterAdd_AssociationLast_AndASecondRunWritesNothing()
    {
        var dv = await ConfiguredEnvAsync();

        var applied = Applied(await RunAsync(dv));

        var team = Team(dv);
        dv.TeamTypes.GetValueOrDefault(team.Id).Should().Be(0, "an Owner team");
        team.IsDefault.Should().BeFalse();
        dv.TeamMembers[team.Id].Should().BeEmpty("the creator's membership is removed");
        var role = RootRole(dv);
        role.ParentRootRoleId.Should().Be(role.Id, "created in the root");
        dv.RolePrivileges[role.Id].ToDictionary(kv => kv.Key, kv => kv.Value.Depth).Should().BeEquivalentTo(
            Declared(dv).ToDictionary(id => id, _ => "Basic"), "exactly the file's Read privileges at Basic, nothing injected left");
        dv.TeamRoles[team.Id].Should().Equal(role.Id);
        var copies = dv.Roles.Where(r => r.Name == RoleName && r.Id != role.Id).ToArray();
        copies.Should().NotBeEmpty("Dataverse copies a root role into every child unit");
        foreach (var held in copies.Select(c => c.Id).Prepend(role.Id))
        {
            dv.UserRoles.Values.Should().NotContain(r => r.Contains(held), "no user holds the role or a copy");
            dv.TeamRoles.Where(kv => kv.Key != team.Id).Should().NotContain(kv => kv.Value.Contains(held), "only this team holds it");
        }

        // The order: create the team, IMMEDIATELY remove its creator; the role; strip; add; strip; the association LAST.
        var w = dv.Writes;
        var createTeam = w.IndexOf($"CreateOwnerTeam {TeamName}");
        createTeam.Should().BeGreaterThanOrEqualTo(0);
        w[createTeam + 1].Should().StartWith($"RemoveTeamMembers {team.Id} 1", "the creator is removed before any other write");
        var createRole = w.IndexOf($"CreateRole {RoleName}");
        var add = w.FindIndex(x => x.StartsWith("AddBasicPrivileges 2", StringComparison.Ordinal));
        createRole.Should().BeGreaterThan(createTeam + 1);
        w.Skip(createRole + 1).Take(add - createRole - 1).Should().Contain($"RemovePrivilege {FakeSecureRecordSetupDataverse.InjectedOnCreate[0].Id}",
            "condition 6: what the create injected comes off right after the create");
        w.Skip(add + 1).Should().Contain($"RemovePrivilege {FakeSecureRecordSetupDataverse.SharePointFour[0].Id}",
            "condition 6: what AddPrivilegesRole re-injected comes off right after it");
        w.Last().Should().Be($"AssociateTeamRole {team.Id} {role.Id}", "condition 7: the association is the last write of H7b");
        w.Count(x => x.StartsWith("AssociateTeamRole", StringComparison.Ordinal)).Should().Be(1);

        var result = applied.State.ProductContentOwners!;
        result.Status.Should().Be("Configured");
        result.TeamId.Should().Be(team.Id);
        result.RoleId.Should().Be(role.Id);
        result.RoleCopies.Should().Be(copies.Length);
        result.Privileges.Should().BeEquivalentTo("prvReadsprk_ruleset at Basic", "prvReadsprk_StoredFile at Basic");
        NamesNoUser(dv, string.Join("\n", applied.Actions));

        dv.Writes.Clear();
        Applied(await RunAsync(dv));
        dv.Writes.Should().BeEmpty("a second run on a correct stamp writes nothing");
    }

    [Fact]
    public async Task DryRun_PlansTheTeamTheRoleAndTheAssociationLast_AndWritesNothing()
    {
        var dv = await ConfiguredEnvAsync();

        var planned = (await RunAsync(dv, dryRun: true)).Should().BeOfType<SecureRecordSetupOutcome.Planned>().Subject;

        planned.Actions.Should().Contain(a => a.StartsWith($"create the Owner team '{TeamName}'", StringComparison.Ordinal));
        planned.Actions.Should().Contain(a => a.StartsWith($"remove the member(s) the platform adds to the new '{TeamName}'", StringComparison.Ordinal));
        planned.Actions.Should().Contain(a => a.StartsWith($"create the role '{RoleName}' in the root business unit", StringComparison.Ordinal));
        planned.Actions.Should().Contain("add Read at Basic to 'Product Content Owner' (AddPrivilegesRole): prvReadsprk_ruleset, prvReadsprk_StoredFile");
        planned.Actions.Last().Should().StartWith($"associate the root role '{RoleName}'");
        dv.Writes.Should().BeEmpty();
        dv.Teams.Should().NotContain(t => t.Name == TeamName);
    }

    [Fact]
    public async Task ACorrectSetup_WritesNothing_AndIsReportedConfigured()
    {
        var dv = await ConfiguredEnvAsync();
        var (teamId, roleId) = dv.AddProductContentOwnerSetup();

        var applied = Applied(await RunAsync(dv));

        dv.Writes.Should().BeEmpty();
        applied.State.ProductContentOwners!.Status.Should().Be("Configured");
        applied.State.ProductContentOwners.TeamId.Should().Be(teamId);
        applied.State.ProductContentOwners.RoleId.Should().Be(roleId);
    }

    [Fact]
    public async Task ACorrectRoleMissingADeclaredPrivilege_GetsIt_AndOnlyWhatThatWriteInjectedComesOff()
    {
        var dv = await ConfiguredEnvAsync();
        var (teamId, roleId) = dv.AddProductContentOwnerSetup();
        dv.RolePrivileges[roleId].Remove(dv.StoredFileReadPrivilegeId);

        Applied(await RunAsync(dv));

        dv.Writes.Should().StartWith("AddBasicPrivileges 1");
        dv.Writes.Skip(1).Should().OnlyContain(x => x.StartsWith("RemovePrivilege ", StringComparison.Ordinal),
            "the SharePoint four AddPrivilegesRole re-injected come off; the association already exists");
        dv.RolePrivileges[roleId].Keys.Should().BeEquivalentTo(Declared(dv));
        dv.TeamRoles[teamId].Should().Equal(roleId);
    }

    [Fact]
    public async Task ADeclaredTableNotInMetadata_DefersTheStep_WritingAndCreatingNothing()
    {
        // A SpaarkeMaster that predates a declared table (as H12b defers): Deferred, never Failed, nothing written.
        var dv = await ConfiguredEnvAsync();
        var definition = Definition(("sprk_ruleset", "prvReadsprk_ruleset"), ("sprk_notyetinstalled", "prvReadsprk_NotYetInstalled"));

        var applied = Applied(await RunAsync(dv, definition: definition));

        dv.Writes.Should().BeEmpty();
        dv.Teams.Should().NotContain(t => t.Name == TeamName);
        dv.Roles.Should().NotContain(r => r.Name == RoleName, "no partial role");
        applied.State.ProductContentOwners!.Status.Should().Be("Deferred");
        applied.State.ProductContentOwners.Detail.Should().Contain("sprk_notyetinstalled");
        applied.State.Notes.Should().Contain(n => n.StartsWith("S31 deferred: [sprk_notyetinstalled]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task APreExistingTeamAndRoleThatAreNotAssociated_AreAssociatedWithExactlyOneWrite()
    {
        var dv = await ConfiguredEnvAsync();
        var (teamId, roleId) = dv.AddProductContentOwnerSetup();
        dv.TeamRoles[teamId].Clear();

        var applied = Applied(await RunAsync(dv));

        dv.Writes.Should().Equal($"AssociateTeamRole {teamId} {roleId}");
        dv.TeamRoles[teamId].Should().Equal(roleId);
        applied.State.ProductContentOwners!.Status.Should().Be("Configured");
    }

    [Fact]
    public async Task AStampWithoutSprkRuleset_CreatesNoProductContentTeamOrRole()
    {
        // sprk_ruleset is in the Secure Record Owners set too: S5 refuses such a stamp (privilege_name_mismatch, Resumable)
        // before S31 reads anything, so nothing of S31 is created.
        var dv = await ConfiguredEnvAsync();
        dv.TableReadPrivileges.Remove("sprk_ruleset");

        Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.PrivilegeNameMismatch, FailureClass.Resumable);

        dv.Writes.Should().BeEmpty();
        dv.Teams.Should().NotContain(t => t.Name == TeamName);
        dv.Roles.Should().NotContain(r => r.Name == RoleName);
    }

    // ------------------------------------------------------------ must-fire: the definition against metadata (condition 5)

    [Fact]
    public async Task APrivilegeNameThatDiffersOnlyInCase_Refuses_AndWritesNothing()
    {
        var dv = await ConfiguredEnvAsync();
        dv.TableReadPrivileges["sprk_otherproduct"] = [new SecureSetupPrivilege(Guid.NewGuid(), "prvReadsprk_otherproduct")];

        var refused = RefusedBeforeAnyWrite(dv, await RunAsync(dv, definition: Definition(("sprk_otherproduct", "prvReadsprk_OtherProduct"))),
            SecureRecordSetupRejectionCodes.ProductContentPrivilegeNameMismatch, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain("'prvReadsprk_otherproduct'").And.Contain("'prvReadsprk_OtherProduct'").And.Contain("case-sensitively");
    }

    [Fact]
    public async Task TwoReadPrivilegesForATable_Refuse_AndWriteNothing()
    {
        var dv = await ConfiguredEnvAsync();
        dv.TableReadPrivileges["sprk_otherproduct"] =
            [new SecureSetupPrivilege(Guid.NewGuid(), "prvReadsprk_OtherProduct"), new SecureSetupPrivilege(Guid.NewGuid(), "prvReadsprk_OtherProduct")];

        RefusedBeforeAnyWrite(dv, await RunAsync(dv, definition: Definition(("sprk_otherproduct", "prvReadsprk_OtherProduct"))),
                SecureRecordSetupRejectionCodes.ProductContentPrivilegeNameMismatch, FailureClass.Resumable)
            .Diagnostic.Should().Contain("found 2");
    }

    // ------------------------------------------------------------ must-fire: the team (conditions 2 and 4)

    [Fact]
    public async Task ATeamOfTheNameOutsideTheRoot_Refuses_AndWritesNothing()
    {
        var dv = await ConfiguredEnvAsync();
        var stray = dv.AddTeam(dv.CustomerUnitId, TeamName, isDefault: false);

        RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentTeamMisplaced, FailureClass.QuarantineRequired)
            .Diagnostic.Should().Contain("TEAM PLACE").And.Contain(stray.ToString());
    }

    [Fact]
    public async Task ATeamInTheRootBesideOneOutside_RefusesThePlace_AndWritesNothing()
    {
        var dv = await ConfiguredEnvAsync();
        dv.AddProductContentOwnerSetup();
        dv.AddTeam(dv.CustomerUnitId, TeamName, isDefault: false);

        RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentTeamMisplaced, FailureClass.QuarantineRequired)
            .Diagnostic.Should().Contain("TEAM DUPLICATE");
    }

    [Fact]
    public async Task TwoTeamsOfTheNameInTheRoot_RefuseAsAmbiguous_AndWriteNothing()
    {
        var dv = await ConfiguredEnvAsync();
        dv.AddTeam(dv.RootUnitId, TeamName, isDefault: false);
        dv.AddTeam(dv.RootUnitId, TeamName.ToUpperInvariant(), isDefault: false);   // Dataverse's name eq ignores case

        RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentTeamAmbiguous, FailureClass.Resumable)
            .Diagnostic.Should().Contain("TEAM DUPLICATE");
    }

    [Fact]
    public async Task ATeamOfAnotherType_Refuses_AndWritesNothing()
    {
        var dv = await ConfiguredEnvAsync();
        var (teamId, _) = dv.AddProductContentOwnerSetup();
        dv.TeamTypes[teamId] = 1;   // an Access team

        RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentTeamWrongShape, FailureClass.QuarantineRequired)
            .Diagnostic.Should().Contain("TEAM TYPE");
    }

    [Fact]
    public async Task ADefaultTeamOfTheName_Refuses_AndWritesNothing()
    {
        var dv = await ConfiguredEnvAsync();
        dv.AddTeam(dv.RootUnitId, TeamName, isDefault: true);

        RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentTeamWrongShape, FailureClass.QuarantineRequired)
            .Diagnostic.Should().Contain("TEAM DEFAULT");
    }

    [Fact]
    public async Task APreExistingTeamWithAMember_Refuses_NeverRemovesTheMember_AndNamesNoUser()
    {
        var dv = await ConfiguredEnvAsync();
        var (teamId, _) = dv.AddProductContentOwnerSetup();
        var member = dv.AddUser(dv.RootUnitId, isApplicationUser: false);
        dv.TeamMembers[teamId].Add(member);

        var refused = RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentTeamHasMembers,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain("TEAM MEMBERS").And.Contain("1 member(s)").And.NotContain(member.ToString());
        dv.TeamMembers[teamId].Should().Equal(member);
    }

    [Fact]
    public async Task ATeamHoldingAnotherRole_Refuses_AndWritesNothing()
    {
        var dv = await ConfiguredEnvAsync();
        var (teamId, _) = dv.AddProductContentOwnerSetup();
        var other = dv.AddRole(dv.RootUnitId, "Spaarke Core User");
        dv.TeamRoles[teamId].Add(other);

        RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentTeamHoldsOtherRole, FailureClass.QuarantineRequired)
            .Diagnostic.Should().Contain("TEAM ROLE").And.Contain(other.ToString());
    }

    [Fact]
    public async Task ATeamHoldingACopyInsteadOfTheRootRole_Refuses_AndWritesNothing()
    {
        var dv = await ConfiguredEnvAsync();
        var (teamId, roleId) = dv.AddProductContentOwnerSetup();
        var copy = dv.Roles.First(r => r.ParentRootRoleId == roleId && r.Id != roleId).Id;
        dv.TeamRoles[teamId].Clear();
        dv.TeamRoles[teamId].Add(copy);

        RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentTeamHoldsOtherRole, FailureClass.QuarantineRequired);
    }

    // ------------------------------------------------------------ must-fire: the role (conditions 4, 6 and 7)

    [Fact]
    public async Task TwoRolesOfTheNameInTheRoot_RefuseAsAmbiguous_AndWriteNothing()
    {
        var dv = await ConfiguredEnvAsync();
        dv.AddRole(dv.RootUnitId, RoleName);
        dv.AddRole(dv.RootUnitId, RoleName);

        RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentRoleAmbiguous, FailureClass.Resumable)
            .Diagnostic.Should().Contain("ROLE DUPLICATE");
    }

    [Fact]
    public async Task TwoRolesOfTheNameInTheRoot_OneOnTheTeam_RefuseAsAmbiguousOnly_NotAsATeamRole()
    {
        // While the role is ambiguous the team's roles are not judged against it: the team's correct root role is not a
        // TEAM ROLE (QuarantineRequired), only the duplicate is reported (Resumable).
        var dv = await ConfiguredEnvAsync();
        dv.AddProductContentOwnerSetup();
        dv.AddRole(dv.RootUnitId, RoleName);

        RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentRoleAmbiguous, FailureClass.Resumable)
            .Diagnostic.Should().Contain("ROLE DUPLICATE").And.NotContain("TEAM ROLE");
    }

    [Fact]
    public async Task AnInterruptedRun_RoleWithInjectedPrivileges_IsRefusedNotStripped_WithTheFourStepRecovery()
    {
        // The script's K3 state: the role was created (the platform injected privileges) and the run stopped before the strip;
        // the team exists and the role is on nobody.
        var dv = await ConfiguredEnvAsync();
        var (teamId, roleId) = dv.AddProductContentOwnerSetup();
        dv.TeamRoles[teamId].Clear();
        foreach (var (id, name) in FakeSecureRecordSetupDataverse.InjectedOnCreate)
        {
            dv.RolePrivileges[roleId][id] = (name, "Global");
        }

        var refused = RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentRolePrivilegesDiffer,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain("PRIVILEGE OUTSIDE THE FILE: 'Product Content Owner' holds prvReadSdkMessage at Global")
            .And.Contain("set each listed privilege to None").And.Contain("3. resume the run").And.Contain("4. confirm");
        dv.RolePrivileges[roleId].Should().HaveCount(2 + FakeSecureRecordSetupDataverse.InjectedOnCreate.Length, "nothing is stripped");
    }

    [Fact]
    public async Task APreExistingRoleWithADeclaredPrivilegeAtAnotherDepth_Refuses_AndWritesNothing()
    {
        var dv = await ConfiguredEnvAsync();
        var (_, roleId) = dv.AddProductContentOwnerSetup();
        dv.RolePrivileges[roleId][dv.RulesetReadPrivilegeId] = ("prvReadsprk_ruleset", "Global");

        RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentRolePrivilegesDiffer, FailureClass.QuarantineRequired)
            .Diagnostic.Should().Contain("PRIVILEGE DEPTH: 'Product Content Owner' holds prvReadsprk_ruleset at Global");
    }

    public static TheoryData<bool> RootOrCopy() => new() { true, false };

    public static TheoryData<bool> MemberOrUser() => new() { true, false };

    [Theory]
    [MemberData(nameof(RootOrCopy))]
    public async Task ARoleOrCopyHeldByAUser_Refuses_NamingNoUser_AndWritesNothing(bool rootRole)
    {
        var dv = await ConfiguredEnvAsync();
        var (_, roleId) = dv.AddProductContentOwnerSetup();
        var held = rootRole ? roleId : dv.Roles.First(r => r.ParentRootRoleId == roleId && r.Id != roleId).Id;
        var user = dv.AddUser(dv.CustomerUnitId, isApplicationUser: false);
        dv.UserRoles[user] = [held];

        RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentRoleWrongHolder, FailureClass.QuarantineRequired)
            .Diagnostic.Should().Contain("ROLE HELD BY USER: 1 user(s) hold").And.Contain(held.ToString()).And.NotContain(user.ToString());
    }

    [Theory]
    [MemberData(nameof(RootOrCopy))]
    public async Task ARoleOrCopyHeldByAnotherTeam_Refuses_AndWritesNothing(bool rootRole)
    {
        var dv = await ConfiguredEnvAsync();
        var (_, roleId) = dv.AddProductContentOwnerSetup();
        var held = rootRole ? roleId : dv.Roles.First(r => r.ParentRootRoleId == roleId && r.Id != roleId).Id;
        dv.TeamRoles[dv.CustomerDefaultTeamId].Add(held);

        RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentRoleWrongHolder, FailureClass.QuarantineRequired)
            .Diagnostic.Should().Contain("ROLE HELD BY OTHER TEAM").And.Contain(dv.CustomerDefaultTeamId.ToString());
    }

    // ------------------------------------------------------------ must-fire: the writes (conditions 3, 6 and 7)

    [Fact]
    public async Task ACreatorStripThatDoesNotStick_StopsBeforeTheRole_AndNeverAssociates()
    {
        var dv = await ConfiguredEnvAsync();
        dv.RemoveTeamMembersIgnored = true;

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentCreatorNotRemoved, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain("NOT associated");
        NamesNoUser(dv, refused.Diagnostic);
        dv.Writes.Should().HaveCount(2);
        dv.Writes[0].Should().Be($"CreateOwnerTeam {TeamName}");
        dv.Writes[1].Should().StartWith("RemoveTeamMembers ");
        dv.Roles.Should().NotContain(r => r.Name == RoleName);

        // The next run sees a pre-existing team with a member: refused, never stripped (the script's K2).
        dv.Writes.Clear();
        RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentTeamHasMembers, FailureClass.QuarantineRequired);
    }

    [Fact]
    public async Task ACreatorStripThatFaults_StopsTheRun_AndNeverAssociates()
    {
        var dv = await ConfiguredEnvAsync();
        dv.Fault = member => member == "RemoveTeamMembers"
            ? new SecureRecordSetupDataverseException(SecureRecordSetupFaultKind.Other, "RemoveMembersTeam returned 500.")
            : null;

        await FluentActions.Awaiting(() => RunAsync(dv)).Should().ThrowAsync<SecureRecordSetupDataverseException>();

        dv.Writes.Should().Equal($"CreateOwnerTeam {TeamName}");
        dv.Writes.Should().NotContain(x => x.StartsWith("AssociateTeamRole", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AStripThatDoesNotStick_NeverAssociatesTheRole()
    {
        var dv = await ConfiguredEnvAsync();
        dv.CreateOwnerTeamAddsMember = null;
        var sticky = FakeSecureRecordSetupDataverse.SharePointFour[0];
        dv.RemovePrivilegeIgnoredFor.Add(sticky.Id);   // accepted, but it does not stick

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentStripIncomplete, FailureClass.Resumable);

        refused.Diagnostic.Should().Contain(sticky.Name).And.Contain("NOT associated");
        dv.Writes.Should().NotContain(x => x.StartsWith("AssociateTeamRole", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AFailedRead_StopsTheRun_BeforeAnyWrite()
    {
        var dv = await ConfiguredEnvAsync();
        dv.AddProductContentOwnerSetup();
        dv.Fault = member => member == nameof(ISecureRecordSetupDataverse.ListRoleCopiesAsync)
            ? new SecureRecordSetupDataverseException(SecureRecordSetupFaultKind.Other, "Reading the role's copies returned 503.")
            : null;

        await FluentActions.Awaiting(() => RunAsync(dv)).Should().ThrowAsync<SecureRecordSetupDataverseException>();

        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task AUserGivenTheRoleBetweenTheReadAndTheVerify_IsRefusedAfterTheWrites()
    {
        var dv = await ConfiguredEnvAsync();
        var intruder = dv.AddUser(dv.RootUnitId, isApplicationUser: false);
        dv.OnWrite = write =>
        {
            if (write.StartsWith("AssociateTeamRole", StringComparison.Ordinal) && dv.Role(dv.RootUnitId, RoleName) is { } role)
            {
                dv.UserRoles[intruder] = [role.Id];
            }
        };

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentRoleWrongHolder, FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain("re-read after the writes").And.NotContain(intruder.ToString());
    }

    // ------------------------------------------------------------ must-fire: a change between the phase-1 read and S31's writes

    [Fact]
    public async Task AMemberAddedToAPreExistingTeamDuringAnEarlierH7bWrite_IsRefusedBeforeTheAssociation_AndNeverRemoved()
    {
        var dv = await ConfiguredEnvAsync();
        var (teamId, _) = dv.AddProductContentOwnerSetup();
        dv.TeamRoles[teamId].Clear();   // only the association is missing
        var member = dv.AddUser(dv.RootUnitId, isApplicationUser: false);
        OnAnEarlierH7bWrite(dv, () => dv.TeamMembers[teamId].Add(member));

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentTeamHasMembers, FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain("TEAM MEMBERS").And.Contain("NOT associated");
        NamesNoUser(dv, refused.Diagnostic);
        dv.Writes.Should().NotContain(x => x.StartsWith("AssociateTeamRole", StringComparison.Ordinal), "condition 7: never associated");
        dv.Writes.Should().NotContain(x => x.StartsWith("RemoveTeamMembers", StringComparison.Ordinal), "condition 4: never removed");
        dv.TeamMembers[teamId].Should().Equal(member);
        dv.TeamRoles[teamId].Should().BeEmpty();
    }

    [Fact]
    public async Task AUserGivenThePreExistingRoleDuringAnEarlierH7bWrite_WhenOnlyTheTeamIsCreated_IsRefusedBeforeTheAssociation()
    {
        var dv = await ConfiguredEnvAsync();
        var (teamId, roleId) = dv.AddProductContentOwnerSetup();
        dv.Teams.RemoveAll(t => t.Id == teamId);
        dv.TeamMembers.Remove(teamId);
        dv.TeamRoles.Remove(teamId);
        var intruder = dv.AddUser(dv.CustomerUnitId, isApplicationUser: false);
        OnAnEarlierH7bWrite(dv, () => dv.UserRoles[intruder] = [roleId]);

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentRoleWrongHolder, FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain("ROLE HELD BY USER").And.Contain("NOT associated").And.NotContain(intruder.ToString());
        dv.Writes.Should().Contain($"CreateOwnerTeam {TeamName}");
        dv.Writes.Should().NotContain(x => x.StartsWith("AssociateTeamRole", StringComparison.Ordinal), "condition 7: never associated");
        dv.UserRoles[intruder].Should().Equal(roleId);
    }

    [Fact]
    public async Task APrivilegeAddedToAPreExistingRoleDuringAnEarlierH7bWrite_IsRefusedBeforeTheAdd_AndNeverStripped()
    {
        var dv = await ConfiguredEnvAsync();
        var (teamId, roleId) = dv.AddProductContentOwnerSetup();
        dv.RolePrivileges[roleId].Remove(dv.StoredFileReadPrivilegeId);   // S31 would add it
        var adminAdded = Guid.NewGuid();
        OnAnEarlierH7bWrite(dv, () => dv.RolePrivileges[roleId][adminAdded] = ("prvReadAccount", "Basic"));

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentRolePrivilegesDiffer, FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain("PRIVILEGE OUTSIDE THE FILE: 'Product Content Owner' holds prvReadAccount at Basic");
        dv.RolePrivileges[roleId].Should().ContainKey(adminAdded, "condition 4: a privilege on a role that was already there is never stripped");
        dv.Writes.Should().NotContain(x => x.StartsWith("AddBasicPrivileges", StringComparison.Ordinal)
                                            || x.StartsWith("RemovePrivilege", StringComparison.Ordinal)
                                            || x.StartsWith("AssociateTeamRole", StringComparison.Ordinal));
        dv.TeamRoles[teamId].Should().Equal(roleId);
    }

    [Fact]
    public async Task S31sOwnPrivilegeAddThatDoesNotShow_IsRefusedResumableAtTheReRead_AndNeverAssociated()
    {
        var dv = await ConfiguredEnvAsync();
        dv.AddPrivilegesIsIgnored = true;

        var refused = Refused(await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentNotConfigured, FailureClass.Resumable);

        // The team's creator was removed and read back clean, so the advice no longer claims team_has_members; the role it
        // created still carries its advice, and nothing says a resume simply re-runs H7b beside "a resume does NOT simply carry on".
        refused.Diagnostic.Should().Contain("re-read immediately before the association").And.Contain("PRIVILEGE MISSING")
            .And.Contain("NOT associated").And.Contain(SecureRecordSetupRejectionCodes.ProductContentRolePrivilegesDiffer)
            .And.NotContain(SecureRecordSetupRejectionCodes.ProductContentTeamHasMembers).And.NotContain("re-runs H7b");
        dv.Writes.Should().NotContain(x => x.StartsWith("AssociateTeamRole", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(MemberOrUser))]
    public async Task AnAssociatedRoleMissingADeclaredPrivilege_WithAMemberOrUserAddedDuringAnEarlierH7bWrite_IsRefusedBeforeTheAdd(bool member)
    {
        // The real path: the file declares a new table, so a correct, associated role misses one Read. A member (or a user given
        // the role) that appeared after phase 1 must be refused BEFORE AddPrivilegesRole, not handed the new Read and the
        // SharePoint four the add injects until the verify refuses.
        var dv = await ConfiguredEnvAsync();
        var (teamId, roleId) = dv.AddProductContentOwnerSetup();
        dv.RolePrivileges[roleId].Remove(dv.StoredFileReadPrivilegeId);
        var user = dv.AddUser(dv.RootUnitId, isApplicationUser: false);
        OnAnEarlierH7bWrite(dv, () =>
        {
            if (member)
            {
                dv.TeamMembers[teamId].Add(user);
            }
            else
            {
                dv.UserRoles[user] = [roleId];
            }
        });

        var refused = Refused(await RunAsync(dv),
            member ? SecureRecordSetupRejectionCodes.ProductContentTeamHasMembers : SecureRecordSetupRejectionCodes.ProductContentRoleWrongHolder,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain("re-read immediately before its declared privileges are added").And.Contain("Nothing was added");
        NamesNoUser(dv, refused.Diagnostic);
        dv.Writes.Should().NotContain(x => x.StartsWith("AddBasicPrivileges", StringComparison.Ordinal)
                                            || x.StartsWith("RemovePrivilege", StringComparison.Ordinal)
                                            || x.StartsWith("AssociateTeamRole", StringComparison.Ordinal));
        dv.RolePrivileges[roleId].Keys.Should().Equal(dv.RulesetReadPrivilegeId);
    }

    [Fact]
    public async Task TwoRolesOfTheNameInTheRoot_AndTheTeamHoldingAnUnrelatedRole_StillReportsTheTeamRole()
    {
        // ROLE DUPLICATE suppresses TEAM ROLE only for the duplicates themselves; any other role on the team is drift.
        var dv = await ConfiguredEnvAsync();
        var (teamId, roleId) = dv.AddProductContentOwnerSetup();
        var duplicate = dv.AddRole(dv.RootUnitId, RoleName);
        var admin = dv.AddRole(dv.RootUnitId, "System Administrator");
        dv.TeamRoles[teamId].Add(admin);

        var refused = RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentTeamHoldsOtherRole,
            FailureClass.QuarantineRequired);

        refused.Diagnostic.Should().Contain("ROLE DUPLICATE").And.Contain($"TEAM ROLE: '{TeamName}' holds another role 'System Administrator' ({admin})")
            .And.NotContain($"({roleId}); it holds only").And.NotContain($"({duplicate}); it holds only");
    }

    [Fact]
    public async Task TwoTeamsOfTheNameInTheRoot_OneHoldingTheRole_RefuseAsAmbiguousOnly_ButAnotherTeamHoldingItStillRefuses()
    {
        // TEAM DUPLICATE: a duplicate's own holding of the role is not ROLE HELD BY OTHER TEAM (QuarantineRequired) beside the
        // ambiguity (Resumable); a team of another name holding the role still is.
        var dv = await ConfiguredEnvAsync();
        dv.AddProductContentOwnerSetup();
        dv.AddTeam(dv.RootUnitId, TeamName, isDefault: false);

        RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentTeamAmbiguous, FailureClass.Resumable)
            .Diagnostic.Should().Contain("TEAM DUPLICATE").And.NotContain("ROLE HELD BY OTHER TEAM");

        dv.TeamRoles[dv.CustomerDefaultTeamId].Add(RootRole(dv).Id);
        RefusedBeforeAnyWrite(dv, await RunAsync(dv), SecureRecordSetupRejectionCodes.ProductContentRoleWrongHolder, FailureClass.QuarantineRequired)
            .Diagnostic.Should().Contain("TEAM DUPLICATE").And.Contain($"ROLE HELD BY OTHER TEAM: team").And.Contain(dv.CustomerDefaultTeamId.ToString());
    }

    [Fact]
    public async Task AFaultAfterTheCreatorRemovalReadBackClean_CarriesNoTeamAdvice_AndTheResumeFinishes()
    {
        // Only the team is created here (the role was already there); once its creator's removal reads back clean the team
        // is in the codified state, so a later fault must not claim the next run refuses team_has_members.
        var dv = await ConfiguredEnvAsync();
        var (teamId, _) = dv.AddProductContentOwnerSetup();
        dv.Teams.RemoveAll(t => t.Id == teamId);
        dv.TeamMembers.Remove(teamId);
        dv.TeamRoles.Remove(teamId);
        dv.Fault = m => m == "AssociateTeamRole"
            ? new SecureRecordSetupDataverseException(SecureRecordSetupFaultKind.Other, "Associate returned 503 ServiceUnavailable.")
            : null;

        var fault = (await FluentActions.Awaiting(() => RunAsync(dv)).Should().ThrowAsync<SecureRecordSetupDataverseException>()).Which;

        fault.ResumeAdvice.Should().BeNull("the team was created and its creator removed: nothing is left for an administrator");
        dv.Fault = null;
        Applied(await RunAsync(dv)).State.ProductContentOwners!.Status.Should().Be("Configured");
    }

    /// <summary>
    /// Makes an H7b step before S31 write (S11: the customer unit's default team back into the reader profile) and runs
    /// <paramref name="change"/> right after that write — between S31's phase-1 read and its own writes.
    /// </summary>
    private static void OnAnEarlierH7bWrite(FakeSecureRecordSetupDataverse dv, Action change)
    {
        dv.ProfileTeams[dv.ReaderProfileId].Remove(dv.CustomerDefaultTeamId).Should().BeTrue("the configured reader profile holds that team");
        var done = false;
        dv.OnWrite = write =>
        {
            if (!done && write.StartsWith("AssociateProfileTeam ", StringComparison.Ordinal))
            {
                done = true;
                change();
            }
        };
    }
}
