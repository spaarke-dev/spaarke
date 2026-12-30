// -----------------------------------------------------------------------------
// H7cCustomerOwnerTeamsHandlerTests.cs
//
// #2429 (H7c) — the customer owner teams handler and its procedure (a port of scripts/Set-CustomerOwnerTeams.ps1) against
// the in-memory FakeSecureRecordSetupDataverse (H7b's seam fake; no Moq, ADR-038): a fresh create of both teams and roles,
// the idempotent re-run (no writes), every refusal of the script, owner-decision drift (quarantine, nothing written for
// ANY team), fixable drift (repaired), fail-closed reads, verify-after-write mismatches, and the InterStepState ids
// (written on success only). Also the directly assigned Billing Rule Reader (created, never assigned) and its holder
// checks, the org setting step (stale read, ISS-053 companions), the ontology writer's and Direct-message units, TEAM
// PLACE and the tree's shape — each with must-fire and must-not-fire cases. Also H13's read-only CustomerOwnerTeamsVerifier
// over the same fake. The Direct message setup's own tests are in H7cDirectMessageSetupTests.cs.
// -----------------------------------------------------------------------------

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Enqueue;
using Sprk.Provisioning.ControlPlane.Handlers;
using Sprk.Provisioning.ControlPlane.Handlers.CustomerOwnerTeams;
using Sprk.Provisioning.ControlPlane.Handlers.E2EAcceptance;
using Sprk.Provisioning.ControlPlane.Handlers.EnvVarValues;
using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;
using Sprk.Provisioning.ControlPlane.Models;
using Sprk.Provisioning.ControlPlane.Repositories;
using Sprk.Provisioning.ControlPlane.Tests.Handlers.SecureRecordSetup;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers.CustomerOwnerTeams;

public sealed partial class H7cCustomerOwnerTeamsHandlerTests
{
    private const string CustomerId = "acme";
    private const string RunId = "01j7q3zp-h7c-run";
    private const string TenantId = "00000000-1111-2222-3333-444444444444";
    private const string BffAppRegId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
    private const string EnvUrl = "https://spaarke-acme.crm.dynamics.com/";

    private static readonly CustomerOwnerRoleSet Set = CustomerOwnerRoleSet.Embedded;
    private static readonly SecureRecordOwnerRoleSet SecureSet = SecureRecordOwnerRoleSet.Embedded;

    // ------------------------------------------------------------ fresh create, idempotency

    [Fact]
    public async Task FreshEnvironment_CreatesEveryDeclaredTeamAndRole_AssignsTheCustomerCopies_AndRecordsTheIds()
    {
        var (dv, secureId) = NewEnvironment();
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var success = result.Should().BeOfType<HandlerResult.Success>().Subject;
        success.IdempotencyKey.Should().Be(H7cCustomerOwnerTeamsHandler.BuildIdempotencyKey(
            CustomerId, H7cCustomerOwnerTeamsHandler.ComputeSetHash(Set)));
        var run = repo.LastWrittenRun!;
        run.CompletedPhases.Should().ContainSingle(p => p.Phase == "H7c" && p.IdempotencyKey == success.IdempotencyKey);
        run.GateStates[H7cCustomerOwnerTeamsHandler.SetupGateId].Status.Should().Be(GateState.Verified);

        foreach (var def in Set.TeamDefinitions)
        {
            var team = dv.Teams.Single(t => t.Name == def.TeamName);
            team.BusinessUnitId.Should().Be(dv.CustomerUnitId, "the team lives in the customer's top unit, never the root");
            team.IsDefault.Should().BeFalse();
            dv.TeamMembers[team.Id].Should().BeEmpty();

            var rootRole = dv.Role(dv.RootUnitId, def.RoleName)!;
            var copy = dv.Role(dv.CustomerUnitId, def.RoleName)!;
            copy.ParentRootRoleId.Should().Be(rootRole.Id);
            dv.TeamRoles[team.Id].Should().BeEquivalentTo(new[] { copy.Id }, "the team holds its unit's copy and nothing else");
            dv.TeamRoles.Values.Should().NotContain(roles => roles.Contains(rootRole.Id), "the root role is assigned to nobody");
            dv.Role(secureId, def.RoleName).Should().NotBeNull("Dataverse copies the root role into every child unit");

            // Read at Basic on exactly the file's tables: the injected platform privileges are stripped (§5.4).
            dv.RolePrivileges[rootRole.Id].Values.Should().OnlyContain(p => p.Depth == "Basic");
            dv.RolePrivileges[rootRole.Id].Values.Select(p => p.Name)
                .Should().BeEquivalentTo(def.Tables.Select(t => t.PrivilegeName));
        }

        run.InterStepState.RestrictedContentOwnerTeamId.Should().Be(
            dv.Teams.Single(t => t.Name == Set.RestrictedContent.TeamName).Id.ToString("D"));
        run.InterStepState.CustomerConfigurationOwnerTeamId.Should().Be(
            dv.Teams.Single(t => t.Name == Set.CustomerConfiguration.TeamName).Id.ToString("D"));
        dv.Writes.Should().Contain(w => w.StartsWith("CreateOwnerTeam", StringComparison.Ordinal)).And
            .Contain(w => w.StartsWith("CreateRole", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AMemberTheCreateAdded_IsRemoved_OnlyFromATeamThisRunCreated()
    {
        var (dv, _) = NewEnvironment();
        dv.CreateOwnerTeamAddsMember = dv.BffAppUser;   // the platform adds the caller
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        dv.Writes.Count(w => w.StartsWith("RemoveTeamMembers", StringComparison.Ordinal)).Should().Be(4, "the three customer teams and the Direct-message team");
        foreach (var def in Set.TeamDefinitions)
        {
            dv.TeamMembers[dv.Teams.Single(t => t.Name == def.TeamName).Id].Should().BeEmpty();
        }
    }

    [Fact]
    public async Task ASecondRun_InANewRunRow_WritesNothing_AndRecordsTheSameIds()
    {
        var (dv, _) = NewEnvironment();
        var first = new FakeRepository(BuildRun(dv));
        (await BuildHandler(first, dv).HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();
        dv.Writes.Clear();
        var second = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(second, dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        dv.Writes.Should().BeEmpty("a second run against a configured environment changes nothing");
        second.LastWrittenRun!.InterStepState.RestrictedContentOwnerTeamId
            .Should().Be(first.LastWrittenRun!.InterStepState.RestrictedContentOwnerTeamId);
        second.LastWrittenRun.InterStepState.CustomerConfigurationOwnerTeamId
            .Should().Be(first.LastWrittenRun.InterStepState.CustomerConfigurationOwnerTeamId);
    }

    [Fact]
    public async Task SameRun_WithTheCompletedPhase_IsANoOp_WithoutTouchingDataverse()
    {
        var (dv, _) = NewEnvironment();
        var run = BuildRun(dv);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = "H7c",
            IdempotencyKey = H7cCustomerOwnerTeamsHandler.BuildIdempotencyKey(CustomerId, H7cCustomerOwnerTeamsHandler.ComputeSetHash(Set)),
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            JobId = RunId,
        });
        var repo = new FakeRepository(run);

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        dv.Reads.Should().Be(0);
        repo.LastWrittenRun.Should().BeNull();
    }

    [Fact]
    public async Task AnotherCustomerTopUnitWithoutTheTeams_IsInformationOnly()
    {
        var (dv, _) = NewEnvironment();
        var other = Guid.NewGuid();
        dv.Units.Add(new SecureSetupBusinessUnit(other, "Globex", dv.RootUnitId));
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        var notes = repo.LastWrittenRun!.GateStates[H7cCustomerOwnerTeamsHandler.SetupGateId].Evidence!.Value.GetProperty("notes");
        notes.EnumerateArray().Select(n => n.GetString()!).Should().HaveCount(3).And.OnlyContain(n => n.Contains("Globex"));
        dv.Teams.Should().NotContain(t => t.BusinessUnitId == other && !t.IsDefault, "each customer top unit is set up by its own run");
    }

    // ------------------------------------------------------------ refusals (the script's REFUSED list) — nothing written

    public static TheoryData<string, string, FailureClass> Refusals() => new()
    {
        { "two-roots", CustomerOwnerTeamsRejectionCodes.RootBusinessUnitUnresolved, FailureClass.Resumable },
        { "no-secure-unit", CustomerOwnerTeamsRejectionCodes.SecureBusinessUnitUnresolved, FailureClass.Resumable },
        { "two-secure-units", CustomerOwnerTeamsRejectionCodes.SecureBusinessUnitUnresolved, FailureClass.Resumable },
        { "customer-missing", CustomerOwnerTeamsRejectionCodes.CustomerBusinessUnitMissing, FailureClass.QuarantineRequired },
        { "customer-is-root", CustomerOwnerTeamsRejectionCodes.CustomerBusinessUnitIsRoot, FailureClass.QuarantineRequired },
        { "customer-is-secure", CustomerOwnerTeamsRejectionCodes.CustomerBusinessUnitIsSecure, FailureClass.QuarantineRequired },
        { "customer-not-direct-child", CustomerOwnerTeamsRejectionCodes.CustomerBusinessUnitWrongParent, FailureClass.QuarantineRequired },
        { "privilege-name-casing", CustomerOwnerTeamsRejectionCodes.PrivilegeNameMismatch, FailureClass.Resumable },
        { "table-missing", CustomerOwnerTeamsRejectionCodes.PrivilegeNameMismatch, FailureClass.Resumable },
        { "two-teams-in-unit", CustomerOwnerTeamsRejectionCodes.TeamAmbiguous, FailureClass.QuarantineRequired },
        { "two-roles-in-root", CustomerOwnerTeamsRejectionCodes.RoleAmbiguous, FailureClass.Resumable },
        { "two-billing-roles-in-root", CustomerOwnerTeamsRejectionCodes.RoleAmbiguous, FailureClass.Resumable },
        // Task 269: the ontology writer's unit.
        { "customer-is-writer", CustomerOwnerTeamsRejectionCodes.CustomerBusinessUnitIsWriterUnit, FailureClass.QuarantineRequired },
        { "customer-is-writer-by-name-only", CustomerOwnerTeamsRejectionCodes.CustomerBusinessUnitIsWriterUnit, FailureClass.QuarantineRequired },
        { "two-writer-units", CustomerOwnerTeamsRejectionCodes.WriterBusinessUnitAmbiguous, FailureClass.Resumable },
        { "writer-id-is-another-unit", CustomerOwnerTeamsRejectionCodes.WriterBusinessUnitMismatch, FailureClass.QuarantineRequired },
        { "writer-recorded-but-gone", CustomerOwnerTeamsRejectionCodes.WriterBusinessUnitMismatch, FailureClass.QuarantineRequired },
        { "secure-name-is-the-writer-unit", CustomerOwnerTeamsRejectionCodes.SecureBusinessUnitIsWriterUnit, FailureClass.QuarantineRequired },
        // 089d R pass-2 K1: the tree's shape (D-123).
        { "secure-below-customer", CustomerOwnerTeamsRejectionCodes.TopologyMisplaced, FailureClass.QuarantineRequired },
        { "writer-below-customer", CustomerOwnerTeamsRejectionCodes.TopologyMisplaced, FailureClass.QuarantineRequired },
        // Task 198 Q4 and R6: the Direct-message unit.
        { "customer-is-direct-by-name", CustomerOwnerTeamsRejectionCodes.CustomerBusinessUnitIsDirectUnit, FailureClass.QuarantineRequired },
        { "customer-holds-a-direct-team-copy", CustomerOwnerTeamsRejectionCodes.CustomerBusinessUnitIsDirectUnit, FailureClass.QuarantineRequired },
        { "customer-holds-the-direct-root-role", CustomerOwnerTeamsRejectionCodes.CustomerBusinessUnitIsDirectUnit, FailureClass.QuarantineRequired },
        // 089d: a team of a declared name in a unit no declared team may sit in (TEAM PLACE, an owner decision).
        { "team-in-root", CustomerOwnerTeamsRejectionCodes.TeamMisplaced, FailureClass.QuarantineRequired },
        { "team-in-secure", CustomerOwnerTeamsRejectionCodes.TeamMisplaced, FailureClass.QuarantineRequired },
        { "team-in-writer", CustomerOwnerTeamsRejectionCodes.TeamMisplaced, FailureClass.QuarantineRequired },
        { "team-below-writer", CustomerOwnerTeamsRejectionCodes.TeamMisplaced, FailureClass.QuarantineRequired },
        { "team-below-secure", CustomerOwnerTeamsRejectionCodes.TeamMisplaced, FailureClass.QuarantineRequired },
        // 089d: orgdborgsettings that does not parse, or is not an <OrgSettings> document.
        { "org-settings-malformed", CustomerOwnerTeamsRejectionCodes.OrgSettingUnreadable, FailureClass.QuarantineRequired },
        { "org-settings-not-orgsettings", CustomerOwnerTeamsRejectionCodes.OrgSettingUnreadable, FailureClass.QuarantineRequired },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task EachRefusal_FailsWithItsCodeAndClass_WritesNothing_AndRecordsNoIds(string scenario, string code, FailureClass failureClass)
    {
        var (dv, secureId) = NewEnvironment();
        var run = BuildRun(dv);
        switch (scenario)
        {
            case "two-roots":
                dv.Units.Add(new SecureSetupBusinessUnit(Guid.NewGuid(), "second-root", null));
                break;
            case "no-secure-unit":
                dv.Units.RemoveAll(u => u.Id == secureId);
                break;
            case "two-secure-units":
                dv.Units.Add(new SecureSetupBusinessUnit(Guid.NewGuid(), SecureSet.BusinessUnitName, dv.CustomerUnitId));
                break;
            case "customer-missing":
                run.InterStepState.CustomerBusinessUnitId = Guid.NewGuid().ToString();
                break;
            case "customer-is-root":
                run.InterStepState.CustomerBusinessUnitId = dv.RootUnitId.ToString();
                break;
            case "customer-is-secure":
                run.InterStepState.CustomerBusinessUnitId = secureId.ToString();
                break;
            case "customer-not-direct-child":
                var grandchild = Guid.NewGuid();
                dv.Units.Add(new SecureSetupBusinessUnit(grandchild, "Acme Legal", dv.CustomerUnitId));
                run.InterStepState.CustomerBusinessUnitId = grandchild.ToString();
                break;
            case "privilege-name-casing":
                var table = Set.CustomerConfiguration.Tables[0];
                dv.TableReadPrivileges[table.LogicalName] = [new SecureSetupPrivilege(Guid.NewGuid(), table.PrivilegeName.ToLowerInvariant())];
                break;
            case "table-missing":
                dv.TableReadPrivileges.Remove(Set.RestrictedContent.Tables[^1].LogicalName);
                break;
            case "two-teams-in-unit":
                dv.AddTeam(dv.CustomerUnitId, Set.CustomerConfiguration.TeamName!, isDefault: false);
                dv.AddTeam(dv.CustomerUnitId, Set.CustomerConfiguration.TeamName!, isDefault: false);
                break;
            case "two-roles-in-root":
                dv.AddRole(dv.RootUnitId, Set.RestrictedContent.RoleName);
                dv.AddRole(dv.RootUnitId, Set.RestrictedContent.RoleName);
                break;
            case "two-billing-roles-in-root":
                dv.AddRole(dv.RootUnitId, Set.BillingRuleReader.RoleName);
                dv.AddRole(dv.RootUnitId, Set.BillingRuleReader.RoleName);
                break;
            case "customer-is-writer":
                run.InterStepState.CustomerBusinessUnitId = dv.WriterUnitId.ToString();
                break;
            case "customer-is-writer-by-name-only":
                run.InterStepState.OntologyWriterBusinessUnitId = null;
                run.InterStepState.CustomerBusinessUnitId = dv.WriterUnitId.ToString();
                break;
            case "two-writer-units":
                dv.Units.Add(new SecureSetupBusinessUnit(Guid.NewGuid(), "SPAARKE ONTOLOGY WRITER", dv.RootUnitId));
                break;
            case "writer-id-is-another-unit":
                var other = Guid.NewGuid();
                dv.Units.Add(new SecureSetupBusinessUnit(other, "Globex", dv.RootUnitId));
                run.InterStepState.OntologyWriterBusinessUnitId = other.ToString();
                break;
            case "writer-recorded-but-gone":
                dv.Units.RemoveAll(u => u.Id == dv.WriterUnitId);
                break;
            case "secure-name-is-the-writer-unit":
                // SecureRecord:BusinessUnitName misconfigured: the only unit of that name is the writer's own unit.
                dv.Units.RemoveAll(u => u.Id == secureId);
                Rename(dv, dv.WriterUnitId, SecureSet.BusinessUnitName);
                break;
            case "secure-below-customer":
                Reparent(dv, secureId, dv.CustomerUnitId);
                break;
            case "writer-below-customer":
                Reparent(dv, dv.WriterUnitId, dv.CustomerUnitId);
                break;
            case "customer-is-direct-by-name":
                Rename(dv, dv.CustomerUnitId, CustomerOwnerTeamsProcedure.DefaultDirectMessageBusinessUnitName.ToUpperInvariant());
                break;
            case "customer-holds-a-direct-team-copy":
                AddDirectTeam(dv, dv.CustomerUnitId, holdTheRootRole: false);
                break;
            case "customer-holds-the-direct-root-role":
                AddDirectTeam(dv, dv.CustomerUnitId, holdTheRootRole: true);
                break;
            case "team-in-root":
                dv.AddTeam(dv.RootUnitId, Set.RestrictedContent.TeamName!, isDefault: false);
                break;
            case "team-in-secure":
                dv.AddTeam(secureId, Set.CustomerConfiguration.TeamName!, isDefault: false);
                break;
            case "team-in-writer":
                dv.AddTeam(dv.WriterUnitId, Set.RestrictedContent.TeamName!, isDefault: false);
                break;
            case "team-below-writer":
                var belowWriter = Guid.NewGuid();
                dv.Units.Add(new SecureSetupBusinessUnit(belowWriter, "Writer Sub", dv.WriterUnitId));
                dv.AddTeam(belowWriter, Set.RestrictedContent.TeamName!, isDefault: false);
                break;
            case "team-below-secure":
                var belowSecure = Guid.NewGuid();
                dv.Units.Add(new SecureSetupBusinessUnit(belowSecure, "Secure Sub", secureId));
                dv.AddTeam(belowSecure, Set.RestrictedContent.TeamName!, isDefault: false);
                break;
            case "org-settings-malformed":
                dv.OrgDbOrgSettings = "<OrgSettings><IsAuditEnabled>true</OrgSettings>";
                break;
            case "org-settings-not-orgsettings":
                dv.OrgDbOrgSettings = "<Settings><IsAuditEnabled>true</IsAuditEnabled></Settings>";
                break;
        }
        var repo = new FakeRepository(run);

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(code, scenario);
        failure.Class.Should().Be(failureClass, scenario);
        failure.Diagnostic.Should().Contain("Nothing was written");
        dv.Writes.Should().BeEmpty(scenario);
        AssertNoIdsRecorded(repo, failureClass);
    }

    // ------------------------------------------------------------ owner-decision drift — quarantine, nothing written for ANY team

    [Fact]
    public async Task AnExistingTeamWithAMember_IsRefused_QuarantineRequired_BeforeAnyWrite()
    {
        var (dv, _) = NewEnvironment();
        var team = dv.AddTeam(dv.CustomerUnitId, Set.RestrictedContent.TeamName!, isDefault: false);
        dv.TeamMembers[team].Add(Guid.NewGuid());
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(CustomerOwnerTeamsRejectionCodes.TeamHasMembers);
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.Diagnostic.Should().Contain("OWNER DECISION NEEDED").And.Contain("TEAM MEMBERS");
        dv.Writes.Should().BeEmpty("-Apply refuses before writing anything, for every declared team — the other team too");
        dv.TeamMembers[team].Should().HaveCount(1, "a member a person added is never removed");
        AssertNoIdsRecorded(repo, FailureClass.QuarantineRequired);
    }

    public static TheoryData<string, string> OwnerDecisions() => new()
    {
        { "access-team", CustomerOwnerTeamsRejectionCodes.TeamNotOwnerTeam },
        { "default-team", CustomerOwnerTeamsRejectionCodes.TeamNotOwnerTeam },
        { "other-role-on-team", CustomerOwnerTeamsRejectionCodes.TeamHasOtherRole },
        { "role-on-a-user", CustomerOwnerTeamsRejectionCodes.RoleAssignedElsewhere },
        { "copy-on-another-team", CustomerOwnerTeamsRejectionCodes.RoleAssignedElsewhere },
        { "root-role-on-a-team", CustomerOwnerTeamsRejectionCodes.RoleAssignedElsewhere },
    };

    [Theory]
    [MemberData(nameof(OwnerDecisions))]
    public async Task OwnerDecisionDrift_IsRefused_QuarantineRequired_WithNothingWritten(string scenario, string code)
    {
        var (dv, _) = NewEnvironment();
        // A configured environment, then one drift the script calls an owner decision.
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
        var def = Set.CustomerConfiguration;
        var team = dv.Teams.Single(t => t.Name == def.TeamName);
        var rootRole = dv.Role(dv.RootUnitId, def.RoleName)!;
        switch (scenario)
        {
            case "access-team":
                dv.TeamTypes[team.Id] = 1;
                break;
            case "default-team":
                dv.Teams[dv.Teams.IndexOf(team)] = team with { IsDefault = true };
                break;
            case "other-role-on-team":
                dv.TeamRoles[team.Id].Add(dv.AddRole(dv.CustomerUnitId, "Basic User"));
                break;
            case "role-on-a-user":
                dv.UserRoles[Guid.NewGuid()] = [dv.Role(dv.CustomerUnitId, def.RoleName)!.Id];
                break;
            case "copy-on-another-team":
                var stranger = dv.AddTeam(dv.CustomerUnitId, "Paralegals", isDefault: false);
                dv.TeamRoles[stranger].Add(dv.Role(dv.CustomerUnitId, def.RoleName)!.Id);
                break;
            case "root-role-on-a-team":
                dv.TeamRoles[dv.RootDefaultTeamId].Add(rootRole.Id);
                break;
        }
        dv.Writes.Clear();
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(code, scenario);
        failure.Class.Should().Be(FailureClass.QuarantineRequired, scenario);
        dv.Writes.Should().BeEmpty(scenario);
        AssertNoIdsRecorded(repo, FailureClass.QuarantineRequired);
    }

    // ------------------------------------------------------------ fixable drift — repaired, then verified

    [Fact]
    public async Task FixableDrift_IsRepaired_DepthNarrowedToBasic_OutsidePrivilegesStripped_AssignmentRestored()
    {
        var (dv, _) = NewEnvironment();
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
        var def = Set.RestrictedContent;
        var team = dv.Teams.Single(t => t.Name == def.TeamName);
        var rootRole = dv.Role(dv.RootUnitId, def.RoleName)!;
        var copy = dv.Role(dv.CustomerUnitId, def.RoleName)!;
        var first = dv.TableReadPrivileges[def.Tables[0].LogicalName][0];
        var second = dv.TableReadPrivileges[def.Tables[1].LogicalName][0];
        dv.RolePrivileges[rootRole.Id][first.Id] = (first.Name, "Global");          // PRIVILEGE DEPTH
        dv.RolePrivileges[rootRole.Id].Remove(second.Id);                          // PRIVILEGE MISSING
        dv.RolePrivileges[rootRole.Id][Guid.NewGuid()] = ("prvReadSharePointData", "Global");   // OUTSIDE THE FILE
        dv.TeamRoles[team.Id].Remove(copy.Id);                                     // ROLE NOT ASSIGNED
        dv.Writes.Clear();
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        dv.RolePrivileges[rootRole.Id].Values.Should().OnlyContain(p => p.Depth == "Basic");
        dv.RolePrivileges[rootRole.Id].Values.Select(p => p.Name).Should().BeEquivalentTo(def.Tables.Select(t => t.PrivilegeName));
        dv.TeamRoles[team.Id].Should().BeEquivalentTo(new[] { copy.Id });
        dv.Writes.Should().NotContain(w => w.StartsWith("Create", StringComparison.Ordinal));
        dv.Writes.Should().Contain($"RemovePrivilege {first.Id}", "a declared privilege at another depth is narrowed, never widened");
    }

    // ------------------------------------------------------------ fail closed — a failed read is a failure, never "absent"

    [Theory]
    [InlineData(nameof(ISecureRecordSetupDataverse.FindTeamsByNameAsync), SecureRecordSetupFaultKind.Other, CustomerOwnerTeamsRejectionCodes.DataverseInvocationFailed)]
    [InlineData(nameof(ISecureRecordSetupDataverse.ListTeamMembersAsync), SecureRecordSetupFaultKind.Other, CustomerOwnerTeamsRejectionCodes.DataverseInvocationFailed)]
    [InlineData(nameof(ISecureRecordSetupDataverse.ListRoleCopiesAsync), SecureRecordSetupFaultKind.Other, CustomerOwnerTeamsRejectionCodes.DataverseInvocationFailed)]
    [InlineData(nameof(ISecureRecordSetupDataverse.ListBusinessUnitsAsync), SecureRecordSetupFaultKind.Auth, CustomerOwnerTeamsRejectionCodes.DataverseAuthFailure)]
    [InlineData(nameof(ISecureRecordSetupDataverse.ReadOrganizationSettingsAsync), SecureRecordSetupFaultKind.Other, CustomerOwnerTeamsRejectionCodes.DataverseInvocationFailed)]
    [InlineData(nameof(ISecureRecordSetupDataverse.FindAllBusinessUnitsByNameAsync), SecureRecordSetupFaultKind.Other, CustomerOwnerTeamsRejectionCodes.DataverseInvocationFailed)]
    [InlineData(nameof(ISecureRecordSetupDataverse.ListRoleInheritanceAsync), SecureRecordSetupFaultKind.Other, CustomerOwnerTeamsRejectionCodes.DataverseInvocationFailed)]
    [InlineData(nameof(ISecureRecordSetupDataverse.ListRoleUserHomesAsync), SecureRecordSetupFaultKind.Other, CustomerOwnerTeamsRejectionCodes.DataverseInvocationFailed)]
    [InlineData(nameof(ISecureRecordSetupDataverse.GetReadPrivilegesAsync), SecureRecordSetupFaultKind.RateLimited, CustomerOwnerTeamsRejectionCodes.RateLimited)]
    public async Task AFailedRead_FailsTheRun_Resumable_WithNoWritesAndNoIds(string member, SecureRecordSetupFaultKind kind, string code)
    {
        var (dv, _) = NewEnvironment();
        if (member == nameof(ISecureRecordSetupDataverse.ListTeamMembersAsync))
        {
            dv.AddTeam(dv.CustomerUnitId, Set.RestrictedContent.TeamName!, isDefault: false);   // so the member read happens
        }
        if (member == nameof(ISecureRecordSetupDataverse.ListRoleCopiesAsync))
        {
            dv.AddRole(dv.RootUnitId, Set.RestrictedContent.RoleName);   // so the copies read happens
        }
        if (member is nameof(ISecureRecordSetupDataverse.ListRoleInheritanceAsync) or nameof(ISecureRecordSetupDataverse.ListRoleUserHomesAsync))
        {
            dv.AddRole(dv.RootUnitId, Set.BillingRuleReader.RoleName);   // so the directly assigned role's reads happen
        }
        dv.Fault = m => m == member ? new SecureRecordSetupDataverseException(kind, $"{m} returned 503.") : null;
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(code);
        failure.Class.Should().Be(FailureClass.Resumable);
        dv.Writes.Should().BeEmpty();
        AssertNoIdsRecorded(repo, FailureClass.Resumable);
    }

    // ------------------------------------------------------------ verify after write

    [Fact]
    public async Task AWriteThatDoesNotStick_FailsVerify_Resumable_AndRecordsNoIds()
    {
        var (dv, _) = NewEnvironment();
        dv.AddPrivilegesIsIgnored = true;   // AddPrivilegesRole answers 204 but nothing lands
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(CustomerOwnerTeamsRejectionCodes.VerifyFailed);
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.Diagnostic.Should().Contain("PRIVILEGE MISSING");
        AssertNoIdsRecorded(repo, FailureClass.Resumable);
        repo.LastWrittenRun!.CompletedPhases.Should().NotContain(p => p.Phase == "H7c");
    }

    [Fact]
    public async Task ACreatedTeamWhoseMemberCannotBeRemoved_FailsVerify()
    {
        var (dv, _) = NewEnvironment();
        dv.CreateOwnerTeamAddsMember = dv.BffAppUser;
        dv.RemoveTeamMembersIgnored = true;
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(CustomerOwnerTeamsRejectionCodes.VerifyFailed);
        failure.Diagnostic.Should().Contain("TEAM MEMBERS");
        AssertNoIdsRecorded(repo, FailureClass.Resumable);
    }

    [Fact]
    public async Task ARoleWithNoCopyInTheCustomerUnit_IsRefused_Resumable_AfterTheCreate()
    {
        var (dv, _) = NewEnvironment();
        dv.RoleCopiesOnCreate = false;
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(CustomerOwnerTeamsRejectionCodes.RoleCopyMissing);
        failure.Class.Should().Be(FailureClass.Resumable);
        dv.Writes.Should().NotContain(w => w.StartsWith("AssociateTeamRole", StringComparison.Ordinal), "nothing is assigned without the unit's copy");
        AssertNoIdsRecorded(repo, FailureClass.Resumable);
    }

    [Fact]
    public async Task AMemberTheCreateAdded_IsRemovedBeforeTheRoleCopyMissingStop_SoTheResumeSucceeds_AndDoesNotQuarantine()
    {
        var (dv, _) = NewEnvironment();
        dv.CreateOwnerTeamAddsMember = dv.BffAppUser;   // the platform adds the caller
        dv.RoleCopiesOnCreate = false;
        var first = new FakeRepository(BuildRun(dv));

        var stopped = await BuildHandler(first, dv).HandleAsync(Envelope(), CancellationToken.None);

        stopped.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(CustomerOwnerTeamsRejectionCodes.RoleCopyMissing);
        DeclaredTeamsThatExist(dv).Should().NotBeEmpty("the first run created a team before it stopped");
        DeclaredTeamsThatExist(dv).Should().OnlyContain(team => dv.TeamMembers[team].Count == 0,
            "the member the create added is removed straight after the create, before the stop");

        CopyRootRolesIntoEveryUnit(dv);   // Dataverse makes the copies later
        dv.RoleCopiesOnCreate = true;
        var resumed = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(resumed, dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>("the resumed run finds no member it must refuse as TEAM MEMBERS");
        resumed.LastWrittenRun!.Status.Should().NotBe(RunStatus.Quarantined);
        foreach (var def in Set.TeamDefinitions)
        {
            dv.TeamMembers[dv.Teams.Single(t => t.Name == def.TeamName).Id].Should().BeEmpty();
        }
    }

    [Theory]
    [InlineData("CreateRole")]                                       // the role create after the team create
    [InlineData(nameof(ISecureRecordSetupDataverse.FindTeamsByNameAsync))]   // the re-read after the creates
    public async Task ATransientFaultAfterTheTeamCreate_LeavesNoMemberBehind_AndTheResumeSucceeds(string faulted)
    {
        var (dv, _) = NewEnvironment();
        dv.CreateOwnerTeamAddsMember = dv.BffAppUser;
        var armed = false;
        dv.OnWrite = w => armed |= w.StartsWith("CreateOwnerTeam", StringComparison.Ordinal);
        dv.Fault = m => armed && m == faulted
            ? new SecureRecordSetupDataverseException(SecureRecordSetupFaultKind.RateLimited, $"{m} returned 429.")
            : null;
        var first = new FakeRepository(BuildRun(dv));

        var failed = await BuildHandler(first, dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = failed.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        DeclaredTeamsThatExist(dv).Should().ContainSingle("the fault hit straight after the first team create");
        DeclaredTeamsThatExist(dv).Should().OnlyContain(team => dv.TeamMembers[team].Count == 0,
            "the member the create added is removed before the faulting call");

        dv.Fault = null;
        dv.OnWrite = null;
        var resumed = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(resumed, dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        resumed.LastWrittenRun!.Status.Should().NotBe(RunStatus.Quarantined);
    }

    // ------------------------------------------------------------ upstream guards

    [Theory]
    [InlineData("tenantId")]
    [InlineData("dataverseEnvUrl")]
    [InlineData("bffAppRegId")]
    [InlineData("customerBusinessUnitId")]
    public async Task AMissingUpstreamValue_FailsResumable_BeforeAnyDataverseCall(string missing)
    {
        var (dv, _) = NewEnvironment();
        var run = BuildRun(dv);
        switch (missing)
        {
            case "tenantId": run.Parameters.NonSecret.Remove("tenantId"); break;
            case "dataverseEnvUrl": run.InterStepState.DataverseEnvUrl = null; break;
            case "bffAppRegId": run.InterStepState.BffAppRegId = null; break;
            case "customerBusinessUnitId": run.InterStepState.CustomerBusinessUnitId = "not-a-guid"; break;
        }
        var repo = new FakeRepository(run);

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(CustomerOwnerTeamsRejectionCodes.MissingUpstreamState);
        dv.Reads.Should().Be(0, "H7c never falls back to the root unit or the caller's unit");
    }

    [Fact]
    public async Task MismatchedHandlerId_Throws()
    {
        var (dv, _) = NewEnvironment();
        var act = () => BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope() with { HandlerId = "H7b" }, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    // ------------------------------------------------------------ H13's read-only re-check

    [Fact]
    public async Task H13Verifier_PassesAConfiguredEnvironment_FailsDrift_AndNeverWrites()
    {
        var (dv, _) = NewEnvironment();
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
        dv.Writes.Clear();
        var verifier = new CustomerOwnerTeamsVerifier(dv, FakeAppServiceSettings.Configured(), NullLogger<CustomerOwnerTeamsVerifier>.Instance);
        var request = VerificationRequest(dv.CustomerUnitId.ToString());

        (await verifier.VerifyAsync(request, CancellationToken.None)).Should().BeOfType<CustomerOwnerTeamsVerificationOutcome.Passed>();

        dv.TeamMembers[dv.Teams.Single(t => t.Name == Set.RestrictedContent.TeamName).Id].Add(Guid.NewGuid());
        var drifted = await verifier.VerifyAsync(request, CancellationToken.None);
        drifted.Should().BeOfType<CustomerOwnerTeamsVerificationOutcome.Failed>()
            .Which.Problems.Should().ContainSingle(p => p.Contains("TEAM MEMBERS"));

        dv.Teams.RemoveAll(t => t.Name == Set.CustomerConfiguration.TeamName);
        (await verifier.VerifyAsync(request, CancellationToken.None)).Should().BeOfType<CustomerOwnerTeamsVerificationOutcome.Failed>()
            .Which.Problems.Should().Contain(p => p.Contains("TEAM MISSING"));
        dv.Writes.Should().BeEmpty("the verifier must not alter what it verifies");
    }

    [Fact]
    public async Task H13Verifier_ARefusedUnitIsAFailure_AMissingInputOrAFaultIsInconclusive()
    {
        var (dv, _) = NewEnvironment();
        var verifier = new CustomerOwnerTeamsVerifier(dv, FakeAppServiceSettings.Configured(), NullLogger<CustomerOwnerTeamsVerifier>.Instance);

        (await verifier.VerifyAsync(VerificationRequest(dv.RootUnitId.ToString()), CancellationToken.None))
            .Should().BeOfType<CustomerOwnerTeamsVerificationOutcome.Failed>()
            .Which.Problems.Should().ContainSingle(p => p.Contains(CustomerOwnerTeamsRejectionCodes.CustomerBusinessUnitIsRoot));
        (await verifier.VerifyAsync(VerificationRequest(string.Empty), CancellationToken.None))
            .Should().BeOfType<CustomerOwnerTeamsVerificationOutcome.Inconclusive>();
        dv.Fault = m => m == nameof(ISecureRecordSetupDataverse.FindTeamsByNameAsync)
            ? new SecureRecordSetupDataverseException(SecureRecordSetupFaultKind.Other, "503") : null;
        (await verifier.VerifyAsync(VerificationRequest(dv.CustomerUnitId.ToString()), CancellationToken.None))
            .Should().BeOfType<CustomerOwnerTeamsVerificationOutcome.Inconclusive>("a read that fails is no verdict, never a pass");
        dv.Writes.Should().BeEmpty();
    }

    // ------------------------------------------------------------ the IP owner team (IP task 038)

    [Fact]
    public async Task IpOwner_AStampWithEveryOtherTeam_FailsH13_UntilH7cCreatesOnlyTheIpTeamAndRole()
    {
        var dv = await ConfiguredAsync();
        var ip = Set.IpOwner;
        RemoveTeamAndRole(dv, ip);
        var verifier = new CustomerOwnerTeamsVerifier(dv, FakeAppServiceSettings.Configured(), NullLogger<CustomerOwnerTeamsVerifier>.Instance);
        var request = VerificationRequest(dv.CustomerUnitId.ToString());

        // Must fire: H13 expects the IP team, and names it and its role and nothing else.
        var before = (await verifier.VerifyAsync(request, CancellationToken.None))
            .Should().BeOfType<CustomerOwnerTeamsVerificationOutcome.Failed>().Subject.Problems;
        before.Should().Contain(p => p.Contains("TEAM MISSING") && p.Contains(ip.TeamName!));
        before.Should().OnlyContain(p => p.Contains(ip.TeamName!) || p.Contains(ip.RoleName));
        dv.Writes.Should().BeEmpty();

        // H7c creates that team and that role; every other team, role and the org setting stays as it is.
        var othersBefore = OtherSetup(dv, ip);
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();

        dv.Writes.Count(w => w.StartsWith("CreateOwnerTeam", StringComparison.Ordinal)).Should().Be(1);
        dv.Writes.Count(w => w.StartsWith("CreateRole", StringComparison.Ordinal)).Should().Be(1);
        dv.Writes.Count(w => w.StartsWith("AssociateTeamRole", StringComparison.Ordinal)).Should().Be(1);
        OtherSetup(dv, ip).Should().Equal(othersBefore);
        var team = dv.Teams.Single(t => t.Name == ip.TeamName);
        team.BusinessUnitId.Should().Be(dv.CustomerUnitId);
        dv.TeamMembers[team.Id].Should().BeEmpty();
        dv.TeamRoles[team.Id].Should().Equal(dv.Role(dv.CustomerUnitId, ip.RoleName)!.Id);
        (await verifier.VerifyAsync(request, CancellationToken.None)).Should().BeOfType<CustomerOwnerTeamsVerificationOutcome.Passed>();
    }

    [Fact]
    public async Task IpOwner_AnEnvironmentWithoutOneIpTable_StopsH7cBeforeAnyWrite_Resumable_AndFailsH13()
    {
        var (dv, _) = NewEnvironment();
        var table = Set.IpOwner.Tables[^1].LogicalName;
        dv.TableReadPrivileges.Remove(table);
        var repo = new FakeRepository(BuildRun(dv));

        var failure = (await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Failure>().Subject;

        failure.RejectionCode.Should().Be(CustomerOwnerTeamsRejectionCodes.PrivilegeNameMismatch);
        failure.Class.Should().Be(FailureClass.Resumable, "the run is resumed after the release that carries the table is imported");
        failure.Diagnostic.Should().Contain(table).And.Contain("Nothing was written");
        dv.Writes.Should().BeEmpty("no declared team is made, the other two included");
        AssertNoIdsRecorded(repo, FailureClass.Resumable);
        var verifier = new CustomerOwnerTeamsVerifier(dv, FakeAppServiceSettings.Configured(), NullLogger<CustomerOwnerTeamsVerifier>.Instance);
        (await verifier.VerifyAsync(VerificationRequest(dv.CustomerUnitId.ToString()), CancellationToken.None))
            .Should().BeOfType<CustomerOwnerTeamsVerificationOutcome.Failed>()
            .Which.Problems.Should().ContainSingle(p => p.Contains(CustomerOwnerTeamsRejectionCodes.PrivilegeNameMismatch) && p.Contains(table));
    }

    [Fact]
    public async Task IpOwner_ACompletionUnderProcedureVersion3_DoesNotCount_AndTheRunExecutesAgain()
    {
        H7cCustomerOwnerTeamsHandler.ProcedureVersion.Should().Be("customer-owner-teams-procedure=4");
        var (dv, _) = NewEnvironment();
        var run = BuildRun(dv);
        var version3 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes("customer-owner-teams-procedure=3\n" + Set.SetHash()))).ToLowerInvariant();
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = "H7c",
            IdempotencyKey = H7cCustomerOwnerTeamsHandler.BuildIdempotencyKey(CustomerId, version3),
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            JobId = RunId,
        });
        H7cCustomerOwnerTeamsHandler.CompletedIn(run).Should().BeFalse();

        (await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();

        dv.Teams.Should().Contain(t => t.Name == Set.IpOwner.TeamName);
    }

    [Fact]
    public void RecordedTeams_AnOutcomeWithoutTheIpTeam_OrAnyOtherDeclaredPart_IsNoPass()
    {
        var full = AppliedOutcome();

        // Must not fire: every declared team and role is named; the two recorded teams are the ones returned.
        var recorded = H7cCustomerOwnerTeamsHandler.RecordedTeams(Set, full);
        recorded.Should().NotBeNull();
        recorded!.Value.Restricted.File.Should().Be(CustomerOwnerRoleSet.RestrictedContentFile);
        recorded.Value.Configuration.File.Should().Be(CustomerOwnerRoleSet.CustomerConfigurationFile);

        // Must fire: the IP team first, then every declared team: absent, named twice, or without one of its ids or its role.
        Set.TeamDefinitions.Should().Contain(Set.IpOwner);
        foreach (var file in Set.TeamDefinitions.Select(d => d.File).OrderBy(f => f != CustomerOwnerRoleSet.IpOwnerFile))
        {
            var team = full.Teams.Single(t => t.File == file);
            IReadOnlyList<CustomerOwnerTeamState> With(params CustomerOwnerTeamState[] instead) =>
                [.. full.Teams.Where(t => t.File != file), .. instead];

            H7cCustomerOwnerTeamsHandler.RecordedTeams(Set, full with { Teams = With() }).Should().BeNull($"{file} is absent");
            H7cCustomerOwnerTeamsHandler.RecordedTeams(Set, full with { Teams = With(team, team) }).Should().BeNull($"{file} is named twice");
            foreach (var partial in new[]
                     {
                         team with { TeamId = Guid.Empty }, team with { RoleId = Guid.Empty },
                         team with { RoleCopyId = Guid.Empty }, team with { RoleName = "Another role" },
                     })
            {
                H7cCustomerOwnerTeamsHandler.RecordedTeams(Set, full with { Teams = With(partial) }).Should().BeNull($"{partial}");
            }
        }
        H7cCustomerOwnerTeamsHandler.RecordedTeams(Set, full with { Roles = [] }).Should().BeNull("the directly assigned role is absent");
    }

    /// <summary>An outcome that names every declared team and directly assigned role.</summary>
    private static CustomerOwnerTeamsOutcome.Applied AppliedOutcome() => new(
        [],
        Set.TeamDefinitions.Select(d => new CustomerOwnerTeamState(
            d.File, d.TeamName!, d.RoleName, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), d.Tables.Count)).ToArray(),
        Set.UserDefinitions.Select(d => new CustomerUserRoleState(
            d.File, d.RoleName, Guid.NewGuid(), Guid.NewGuid(), d.Tables.Count, 0)).ToArray(),
        [],
        DirectMessage: null!);

    // ------------------------------------------------------------ the declared set

    [Fact]
    public void SetHash_ChangesWhenADeclaredRoleChanges()
    {
        static string Doc(string team, string role, params string[] privileges) =>
            "{\"schemaVersion\":1,\"teamName\":\"" + team + "\",\"roleName\":\"" + role + "\",\"businessUnit\":\"customer\"," +
            "\"access\":\"Read\",\"depth\":\"Basic\",\"tables\":[" +
            string.Join(",", privileges.Select(p => "{\"logicalName\":\"" + p + "\",\"privilegeName\":\"prvRead" + p + "\",\"reason\":\"r\",\"evidence\":\"e\"}")) + "]}";
        var billing = File.ReadAllText(Path.Combine(RepoRoot(), "config", CustomerOwnerRoleSet.BillingRuleReaderFile));
        var ip = ConfigFile(CustomerOwnerRoleSet.IpOwnerFile);
        var direct = File.ReadAllText(Path.Combine(RepoRoot(), "config", CustomerOwnerRoleSet.DirectMessageOwnerFile));

        var ab = CustomerOwnerRoleSet.Parse(Doc("T1", "R1", "a"), Doc("T2", "R2", "b"), billing, ip, direct);
        var abc = CustomerOwnerRoleSet.Parse(Doc("T1", "R1", "a", "c"), Doc("T2", "R2", "b"), billing, ip, direct);
        var deeper = CustomerOwnerRoleSet.Parse(Doc("T1", "R1", "a"), Doc("T2", "R2", "b"),
            billing.Replace("\"holderPrivilege\": \"prvWritesprk_ruleset\"", "\"holderPrivilege\": \"prvWritesprk_policy\"", StringComparison.Ordinal), ip, direct);
        var ipTeam = CustomerOwnerRoleSet.Parse(Doc("T1", "R1", "a"), Doc("T2", "R2", "b"), billing,
            ip.Replace(Set.IpOwner.TeamName!, "Other IP Owners", StringComparison.Ordinal), direct);

        H7cCustomerOwnerTeamsHandler.ComputeSetHash(abc).Should().NotBe(H7cCustomerOwnerTeamsHandler.ComputeSetHash(ab));
        H7cCustomerOwnerTeamsHandler.ComputeSetHash(deeper).Should().NotBe(H7cCustomerOwnerTeamsHandler.ComputeSetHash(ab),
            "the directly assigned role's holder privilege is part of the declared set");
        H7cCustomerOwnerTeamsHandler.ComputeSetHash(ipTeam).Should().NotBe(H7cCustomerOwnerTeamsHandler.ComputeSetHash(ab),
            "the IP owner file is part of the declared set");
    }

    public static TheoryData<string, string> InvalidSets() => new()
    {
        { "depth", "\"depth\":\"Deep\"" },
        { "access", "\"access\":\"Write\"" },
        { "businessUnit", "\"businessUnit\":\"root\"" },
        { "schemaVersion", "\"schemaVersion\":2" },
    };

    [Theory]
    [MemberData(nameof(InvalidSets))]
    public void Parse_RefusesWhatTheScriptRefuses(string field, string replacement)
    {
        var good = File.ReadAllText(Path.Combine(RepoRoot(), "config", CustomerOwnerRoleSet.CustomerConfigurationFile));
        var restricted = File.ReadAllText(Path.Combine(RepoRoot(), "config", CustomerOwnerRoleSet.RestrictedContentFile));
        var original = field switch
        {
            "depth" => "\"depth\": \"Basic\"",
            "access" => "\"access\": \"Read\"",
            "businessUnit" => "\"businessUnit\": \"customer\"",
            _ => "\"schemaVersion\": 1",
        };
        good.Should().Contain(original);

        var act = () => CustomerOwnerRoleSet.Parse(restricted, good.Replace(original, replacement, StringComparison.Ordinal),
            ConfigFile(CustomerOwnerRoleSet.BillingRuleReaderFile), ConfigFile(CustomerOwnerRoleSet.IpOwnerFile),
            ConfigFile(CustomerOwnerRoleSet.DirectMessageOwnerFile));

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Parse_RefusesATableDeclaredByBothRoles()
    {
        var restricted = File.ReadAllText(Path.Combine(RepoRoot(), "config", CustomerOwnerRoleSet.RestrictedContentFile));
        var configuration = File.ReadAllText(Path.Combine(RepoRoot(), "config", CustomerOwnerRoleSet.CustomerConfigurationFile))
            .Replace("\"sprk_aisearchindex\"", "\"sprk_policy\"", StringComparison.Ordinal);

        var act = () => CustomerOwnerRoleSet.Parse(restricted, configuration,
            ConfigFile(CustomerOwnerRoleSet.BillingRuleReaderFile), ConfigFile(CustomerOwnerRoleSet.IpOwnerFile),
            ConfigFile(CustomerOwnerRoleSet.DirectMessageOwnerFile));

        act.Should().Throw<InvalidOperationException>().WithMessage("*declared by two owner roles*");
    }

    // ------------------------------------------------------------ the directly assigned role (Billing Rule Reader, 089d option R)

    [Fact]
    public async Task FreshEnvironment_CreatesTheBillingRuleReader_InTheRoot_IsInherited0_DeepOnExactlyItsTables_AndAssignsItToNobody()
    {
        var (dv, _) = NewEnvironment();
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        var def = Set.BillingRuleReader;
        var rootRole = dv.Role(dv.RootUnitId, def.RoleName)!;
        dv.Writes.Should().Contain($"CreateRoleWithIsInherited {def.RoleName} 0", "the script creates it in the root with isinherited 0");
        dv.Roles.Where(r => r.Name == def.RoleName).Should().OnlyContain(r => dv.RoleIsInherited[r.Id] == 0,
            "the root role and every copy: Team privileges only");
        dv.RolePrivileges[rootRole.Id].Values.Should().OnlyContain(p => p.Depth == "Deep", "never Global, never Basic");
        dv.RolePrivileges[rootRole.Id].Values.Select(p => p.Name).Should().BeEquivalentTo(def.Tables.Select(t => t.PrivilegeName),
            "Read on exactly the file's tables: the injected platform privileges are stripped");

        var copies = dv.Roles.Where(r => r.Name == def.RoleName).Select(r => r.Id).ToHashSet();
        dv.Writes.Should().NotContain(w => w.StartsWith("AssociateUserRole", StringComparison.Ordinal), "H7c never assigns it");
        dv.UserRoles.Values.Should().NotContain(roles => roles.Overlaps(copies));
        dv.TeamRoles.Values.Should().NotContain(roles => roles.Overlaps(copies), "no team holds it");

        var roles = repo.LastWrittenRun!.GateStates[H7cCustomerOwnerTeamsHandler.SetupGateId].Evidence!.Value.GetProperty("roles");
        roles.EnumerateArray().Should().ContainSingle().Which.GetProperty("HolderCount").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task AnExistingBillingRuleReader_WithIsInherited1AndAGlobalPrivilege_IsSetTo0_AndNarrowedToDeep()
    {
        var dv = await ConfiguredAsync();
        var def = Set.BillingRuleReader;
        var rootRole = dv.Role(dv.RootUnitId, def.RoleName)!;
        foreach (var role in dv.Roles.Where(r => r.Name == def.RoleName))
        {
            dv.RoleIsInherited[role.Id] = 1;                                              // ROLE INHERITED
        }
        var first = dv.TableReadPrivileges[def.Tables[0].LogicalName][0];
        dv.RolePrivileges[rootRole.Id][first.Id] = (first.Name, "Global");                 // PRIVILEGE DEPTH
        dv.Writes.Clear();

        var result = await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        dv.Writes.Should().Contain($"SetRoleIsInherited {rootRole.Id} 0").And.Contain($"RemovePrivilege {first.Id}");
        dv.Writes.Should().NotContain(w => w.StartsWith("Create", StringComparison.Ordinal) || w.StartsWith("WriteOrgDbOrgSettings", StringComparison.Ordinal));
        dv.RolePrivileges[rootRole.Id].Values.Should().OnlyContain(p => p.Depth == "Deep");
    }

    [Fact]
    public async Task AnIsInheritedThatDoesNotStick_FailsVerify_WithRoleInherited()
    {
        var dv = await ConfiguredAsync();
        foreach (var role in dv.Roles.Where(r => r.Name == Set.BillingRuleReader.RoleName))
        {
            dv.RoleIsInherited[role.Id] = 1;
        }
        dv.SetRoleIsInheritedIgnored = true;
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(CustomerOwnerTeamsRejectionCodes.VerifyFailed);
        failure.Diagnostic.Should().Contain("ROLE INHERITED");
        AssertNoIdsRecorded(repo, FailureClass.Resumable);
    }

    public static TheoryData<string, string> BillingRuleReaderOwnerDecisions() => new()
    {
        { "a-team-holds-the-customer-copy", CustomerOwnerTeamsRejectionCodes.RoleHeldByTeam },
        { "a-team-holds-the-root-role", CustomerOwnerTeamsRejectionCodes.RoleHeldByTeam },
        { "a-user-holds-the-root-copy", CustomerOwnerTeamsRejectionCodes.RoleAssignedElsewhere },
        { "a-user-holds-the-secure-copy", CustomerOwnerTeamsRejectionCodes.RoleAssignedElsewhere },
        { "a-user-holds-the-writer-copy", CustomerOwnerTeamsRejectionCodes.RoleAssignedElsewhere },
        { "a-user-holds-a-copy-below-the-customer", CustomerOwnerTeamsRejectionCodes.RoleAssignedElsewhere },
        { "a-holder-without-the-marker", CustomerOwnerTeamsRejectionCodes.HolderPrivilegeMissing },
        { "a-holder-homed-in-another-customer", CustomerOwnerTeamsRejectionCodes.HolderUnitOutside },
        { "a-holder-homed-in-the-root", CustomerOwnerTeamsRejectionCodes.HolderUnitOutside },
        { "another-customers-copy-held-from-outside-it", CustomerOwnerTeamsRejectionCodes.HolderUnitOutside },
    };

    [Theory]
    [MemberData(nameof(BillingRuleReaderOwnerDecisions))]
    public async Task BillingRuleReaderOwnerDecisionDrift_IsRefused_QuarantineRequired_WithNothingWritten(string scenario, string code)
    {
        var dv = await ConfiguredAsync();
        var def = Set.BillingRuleReader;
        var marker = def.HolderPrivilege!;
        Guid CopyIn(Guid unit) => dv.Role(unit, def.RoleName)!.Id;
        Guid UserIn(Guid unit, bool withMarker)
        {
            var user = dv.AddUser(unit, isApplicationUser: false);
            if (withMarker)
            {
                dv.UserExtraPrivileges[user] = [marker];
            }
            return user;
        }
        var secureId = dv.Units.Single(u => u.Name == SecureSet.BusinessUnitName).Id;
        switch (scenario)
        {
            case "a-team-holds-the-customer-copy":
                dv.TeamRoles[dv.AddTeam(dv.CustomerUnitId, "Billing Admins", isDefault: false)].Add(CopyIn(dv.CustomerUnitId));
                break;
            case "a-team-holds-the-root-role":
                dv.TeamRoles[dv.RootDefaultTeamId].Add(CopyIn(dv.RootUnitId));
                break;
            case "a-user-holds-the-root-copy":
                dv.UserRoles[UserIn(dv.CustomerUnitId, withMarker: true)] = [CopyIn(dv.RootUnitId)];
                break;
            case "a-user-holds-the-secure-copy":
                dv.UserRoles[UserIn(secureId, withMarker: true)] = [CopyIn(secureId)];
                break;
            case "a-user-holds-the-writer-copy":
                dv.UserRoles[UserIn(dv.WriterUnitId, withMarker: true)] = [CopyIn(dv.WriterUnitId)];
                break;
            case "a-user-holds-a-copy-below-the-customer":
                var child = Guid.NewGuid();
                dv.Units.Add(new SecureSetupBusinessUnit(child, "Acme Billing", dv.CustomerUnitId));
                var childCopy = dv.AddRole(child, def.RoleName, parentRootRoleId: CopyIn(dv.RootUnitId));
                dv.RoleIsInherited[childCopy] = 0;
                dv.UserRoles[UserIn(child, withMarker: true)] = [childCopy];
                break;
            case "a-holder-without-the-marker":
                dv.UserRoles[UserIn(dv.CustomerUnitId, withMarker: false)] = [CopyIn(dv.CustomerUnitId)];
                break;
            case "a-holder-homed-in-another-customer":
                var globex = AddCustomerTop(dv, "Globex");
                dv.UserRoles[UserIn(globex, withMarker: true)] = [CopyIn(dv.CustomerUnitId)];
                break;
            case "a-holder-homed-in-the-root":
                dv.UserRoles[UserIn(dv.RootUnitId, withMarker: true)] = [CopyIn(dv.CustomerUnitId)];
                break;
            case "another-customers-copy-held-from-outside-it":
                var other = AddCustomerTop(dv, "Initech");
                dv.UserRoles[UserIn(dv.CustomerUnitId, withMarker: true)] = [CopyIn(other)];
                break;
        }
        dv.Writes.Clear();
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(code, scenario);
        failure.Class.Should().Be(FailureClass.QuarantineRequired, scenario);
        failure.Diagnostic.Should().Contain("OWNER DECISION NEEDED");
        dv.Writes.Should().BeEmpty(scenario);
        AssertNoIdsRecorded(repo, FailureClass.QuarantineRequired);
    }

    [Fact]
    public async Task BillingAdminsHoldingTheCustomerCopy_FromTheTopUnitOrBelow_WithTheMarker_Pass_AndAnotherCustomersOwnHolderIsInformation()
    {
        var dv = await ConfiguredAsync();
        var def = Set.BillingRuleReader;
        var child = Guid.NewGuid();
        dv.Units.Add(new SecureSetupBusinessUnit(child, "Acme Billing", dv.CustomerUnitId));
        var top = dv.AddUser(dv.CustomerUnitId, isApplicationUser: false);
        var below = dv.AddUser(child, isApplicationUser: false);
        dv.UserExtraPrivileges[top] = [def.HolderPrivilege!];
        dv.UserExtraPrivileges[below] = [def.HolderPrivilege!.ToUpperInvariant()];   // PowerShell -eq: case-insensitive
        dv.UserRoles[top] = [dv.Role(dv.CustomerUnitId, def.RoleName)!.Id];
        dv.UserRoles[below] = [dv.Role(dv.CustomerUnitId, def.RoleName)!.Id];
        var globex = AddCustomerTop(dv, "Globex");
        var globexAdmin = dv.AddUser(globex, isApplicationUser: false);
        dv.UserRoles[globexAdmin] = [dv.Role(globex, def.RoleName)!.Id];   // Globex's own run checks its marker
        dv.Writes.Clear();
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        dv.Writes.Should().BeEmpty("nothing is assigned or taken off: holders are the customer's decision");
        var evidence = repo.LastWrittenRun!.GateStates[H7cCustomerOwnerTeamsHandler.SetupGateId].Evidence!.Value;
        evidence.GetProperty("roles")[0].GetProperty("HolderCount").GetInt32().Should().Be(2);
        evidence.GetProperty("notes").EnumerateArray().Select(n => n.GetString()!)
            .Should().Contain(n => n.Contains("hold the 'Globex' copy", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------ the org setting (089d option R; ISS-053 #3399)

    [Fact]
    public async Task TheOrgSetting_IsItsOwnFirstStep_OneElementChanged_TheRestWrittenBackAsRead()
    {
        var (dv, _) = NewEnvironment();
        dv.OrgDbOrgSettings = "<OrgSettings><IsAuditEnabled>true</IsAuditEnabled><MaxUploadFileSize>5242880</MaxUploadFileSize></OrgSettings>";
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        dv.Writes[0].Should().StartWith("WriteOrgDbOrgSettings", "the org-wide write is its own step, before any team or role write");
        dv.Writes.Count(w => w.StartsWith("WriteOrgDbOrgSettings", StringComparison.Ordinal)).Should().Be(1);
        var now = CustomerOwnerTeamsProcedure.OrgSettingMap(dv.OrgDbOrgSettings);
        now.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["IsAuditEnabled"] = "true",
            ["MaxUploadFileSize"] = "5242880",
            [CustomerOwnerRoleSet.CrossUnitOrgSetting] = "true",
        });
    }

    [Theory]
    [InlineData("true")]
    [InlineData("True")]
    public async Task TheOrgSettingAlreadyOn_IsNotWritten(string value)
    {
        var (dv, _) = NewEnvironment();
        dv.OrgDbOrgSettings = $"<OrgSettings><{CustomerOwnerRoleSet.CrossUnitOrgSetting}>{value}</{CustomerOwnerRoleSet.CrossUnitOrgSetting}></OrgSettings>";

        var result = await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        dv.Writes.Should().NotContain(w => w.StartsWith("WriteOrgDbOrgSettings", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OrgSettingsChangedBetweenTheFirstReadAndTheWrite_StopsTheRun_WithNothingWritten()
    {
        var (dv, _) = NewEnvironment();
        dv.OnOrganizationRead = n =>
        {
            if (n == 2)
            {
                dv.OrgDbOrgSettings = "<OrgSettings><IsAuditEnabled>false</IsAuditEnabled></OrgSettings>";   // someone else's write
            }
        };
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(CustomerOwnerTeamsRejectionCodes.OrgSettingChangedDuringRun);
        failure.Class.Should().Be(FailureClass.Resumable);
        dv.Writes.Should().BeEmpty("nothing is written, the org setting included");
        AssertNoIdsRecorded(repo, FailureClass.Resumable);
    }

    [Fact]
    public async Task AnOrgSettingThatDoesNotReadBackTrue_StopsTheRun_BeforeAnyTeamOrRoleWrite()
    {
        var (dv, _) = NewEnvironment();
        dv.OrgWriteEffect = _ => dv.OrgDbOrgSettings!;   // the PATCH answers 204 but nothing lands
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(CustomerOwnerTeamsRejectionCodes.OrgSettingNotApplied);
        failure.Class.Should().Be(FailureClass.Resumable);
        dv.Writes.Should().ContainSingle().Which.Should().StartWith("WriteOrgDbOrgSettings");
    }

    private const string Companion1 = "OwnershipAcrossBusinessUnitNotInitialized";
    private const string Companion2 = "RecomputeOwnershipAcrossBusinessUnits";

    public static TheoryData<string, string, string[]> CompanionsAccepted() => new()
    {
        { "both companions added", "", [$"<{Companion1}>true</{Companion1}>", $"<{Companion2}>false</{Companion2}>"] },
        { "one companion added", "", [$"<{Companion2}>false</{Companion2}>"] },
        { "a companion already present with its value", $"<{Companion1}>true</{Companion1}>", [] },
    };

    [Theory]
    [MemberData(nameof(CompanionsAccepted))]
    public async Task ISS053_MustNotFire_TheCompanionElementsDataverseAdds_AreAccepted_AndReported(string because, string before, string[] added)
    {
        var (dv, _) = NewEnvironment();
        dv.OrgDbOrgSettings = $"<OrgSettings><IsAuditEnabled>true</IsAuditEnabled>{before}</OrgSettings>";
        dv.OrgWriteEffect = written => written.Replace("</OrgSettings>", string.Concat(added) + "</OrgSettings>", StringComparison.Ordinal);
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>(because);
        var writes = repo.LastWrittenRun!.GateStates[H7cCustomerOwnerTeamsHandler.SetupGateId].Evidence!.Value.GetProperty("writes")
            .EnumerateArray().Select(w => w.GetString()!).ToArray();
        writes.Count(w => w.Contains("companion element", StringComparison.Ordinal) && w.Contains("ISS-053", StringComparison.Ordinal))
            .Should().Be(added.Length, because);
    }

    public static TheoryData<string, string, string, string> CompanionsRefused() => new()
    {
        { "a companion with another value", "", $"<{Companion1}>false</{Companion1}>", Companion1 },
        { "a companion value in another case", "", $"<{Companion2}>False</{Companion2}>", Companion2 },
        { "another element", "", "<SomethingElse>1</SomethingElse>", "SomethingElse" },
        { "a companion present before that changed", $"<{Companion2}>true</{Companion2}>", $"<{Companion2}>false</{Companion2}>", Companion2 },
        { "a companion name in another case", "", "<ownershipacrossbusinessunitnotinitialized>true</ownershipacrossbusinessunitnotinitialized>", "ownershipacrossbusinessunitnotinitialized" },
    };

    [Theory]
    [MemberData(nameof(CompanionsRefused))]
    public async Task ISS053_MustFire_AnyOtherChange_StopsTheRun_AfterTheOneOrgWrite(string because, string before, string effect, string named)
    {
        var (dv, _) = NewEnvironment();
        dv.OrgDbOrgSettings = $"<OrgSettings><IsAuditEnabled>true</IsAuditEnabled>{before}</OrgSettings>";
        dv.OrgWriteEffect = written =>
        {
            // The changed element replaces its earlier value (if any), as the platform would.
            var doc = written;
            if (before.Length > 0)
            {
                doc = doc.Replace(before, string.Empty, StringComparison.Ordinal);
            }
            return doc.Replace("</OrgSettings>", effect + "</OrgSettings>", StringComparison.Ordinal);
        };
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(CustomerOwnerTeamsRejectionCodes.OrgSettingChangedBeyond, because);
        failure.Class.Should().Be(FailureClass.QuarantineRequired, because);
        failure.Diagnostic.Should().Contain(named, because).And.Contain("an owner must look at it");
        dv.Writes.Should().ContainSingle(because).Which.Should().StartWith("WriteOrgDbOrgSettings", "nothing further is written");
        AssertNoIdsRecorded(repo, FailureClass.QuarantineRequired);
    }

    // ------------------------------------------------------------ units that are never customer units — must-not-fire

    [Fact]
    public async Task TheWriterSecureAndDirectUnits_AreNotCustomerTopUnits_AndAnotherCustomersOwnTeamIsAllowed()
    {
        var (dv, _) = NewEnvironment();
        AddCustomerTop(dv, CustomerOwnerTeamsProcedure.DefaultDirectMessageBusinessUnitName);   // the Direct unit, found by its name
        var globex = AddCustomerTop(dv, "Globex");
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
        // Globex's own run: its team of the declared name holding Globex's copy is allowed, not ROLE ASSIGNED ELSEWHERE.
        var def = Set.RestrictedContent;
        var globexTeam = dv.AddTeam(globex, def.TeamName!, isDefault: false);
        dv.TeamRoles[globexTeam].Add(dv.Role(globex, def.RoleName)!.Id);
        dv.Writes.Clear();
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        dv.Writes.Should().BeEmpty();
        var notes = repo.LastWrittenRun!.GateStates[H7cCustomerOwnerTeamsHandler.SetupGateId].Evidence!.Value.GetProperty("notes")
            .EnumerateArray().Select(n => n.GetString()!).ToArray();
        notes.Where(n => n.Contains("Globex", StringComparison.Ordinal)).Should().HaveCount(2, "Globex lacks the configuration team and the IP team now")
            .And.Contain(n => n.Contains(Set.CustomerConfiguration.TeamName!, StringComparison.Ordinal))
            .And.Contain(n => n.Contains(Set.IpOwner.TeamName!, StringComparison.Ordinal));
        notes.Should().NotContain(n => n.Contains(SecureSet.BusinessUnitName, StringComparison.Ordinal)
                                       || n.Contains(SecureRecordSetupProcedure.OntologyWriterBusinessUnitName, StringComparison.Ordinal)
                                       || n.Contains(CustomerOwnerTeamsProcedure.DefaultDirectMessageBusinessUnitName, StringComparison.Ordinal),
            "Secure Record, the writer's unit and the Direct unit are never customer top units");
    }

    [Fact]
    public async Task AWriterUnitH10DidNotRecord_IsFoundByName_AndStillRefusedAsACustomerUnit_MustNotFireOtherwise()
    {
        var (dv, _) = NewEnvironment();
        var run = BuildRun(dv);
        run.InterStepState.OntologyWriterBusinessUnitId = null;

        var result = await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>("no recorded id: the unit of the writer's name is the writer's unit");
    }

    [Fact]
    public async Task ProcedureWrites_NeverTouchTheRootTeamsSecureRecordOrTheWriterUnit()
    {
        var (dv, secureId) = NewEnvironment();

        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();

        dv.Teams.Where(t => Set.TeamDefinitions.Any(d => d.TeamName == t.Name)).Should().OnlyContain(t => t.BusinessUnitId == dv.CustomerUnitId);
        foreach (var unit in new[] { dv.RootUnitId, secureId, dv.WriterUnitId })
        {
            dv.Teams.Where(t => t.BusinessUnitId == unit).SelectMany(t => dv.TeamRoles[t.Id])
                .Should().NotContain(id => Set.Definitions.Any(d => dv.Roles.Single(r => r.Id == id).Name == d.RoleName));
        }
    }

    // ------------------------------------------------------------ H13 step 7e — the same checks as the script's -Verify

    [Fact]
    public async Task H13Verifier_FailsTheOrgSettingOff_TheRoleInherited_AndAWriterUnitMismatch()
    {
        var dv = await ConfiguredAsync();
        var verifier = new CustomerOwnerTeamsVerifier(dv, FakeAppServiceSettings.Configured(), NullLogger<CustomerOwnerTeamsVerifier>.Instance);
        var request = VerificationRequest(dv.CustomerUnitId.ToString(), dv.WriterUnitId.ToString());
        var passed = await verifier.VerifyAsync(request, CancellationToken.None);
        passed.Should().BeOfType<CustomerOwnerTeamsVerificationOutcome.Passed>()
            .Which.Summary.Should().Contain(Set.BillingRuleReader.RoleName).And.Contain(CustomerOwnerRoleSet.CrossUnitOrgSetting);

        var settings = dv.OrgDbOrgSettings;
        dv.OrgDbOrgSettings = "<OrgSettings><IsAuditEnabled>true</IsAuditEnabled></OrgSettings>";
        (await verifier.VerifyAsync(request, CancellationToken.None)).Should().BeOfType<CustomerOwnerTeamsVerificationOutcome.Failed>()
            .Which.Problems.Should().ContainSingle(p => p.Contains("ORG SETTING"));
        dv.OrgDbOrgSettings = settings;

        dv.RoleIsInherited[dv.Role(dv.RootUnitId, Set.BillingRuleReader.RoleName)!.Id] = 1;
        (await verifier.VerifyAsync(request, CancellationToken.None)).Should().BeOfType<CustomerOwnerTeamsVerificationOutcome.Failed>()
            .Which.Problems.Should().ContainSingle(p => p.Contains("ROLE INHERITED"));
        dv.RoleIsInherited[dv.Role(dv.RootUnitId, Set.BillingRuleReader.RoleName)!.Id] = 0;

        (await verifier.VerifyAsync(request with { OntologyWriterBusinessUnitId = dv.CustomerUnitId.ToString() }, CancellationToken.None))
            .Should().BeOfType<CustomerOwnerTeamsVerificationOutcome.Failed>()
            .Which.Problems.Should().ContainSingle(p => p.Contains(CustomerOwnerTeamsRejectionCodes.WriterBusinessUnitMismatch));
        (await verifier.VerifyAsync(request, CancellationToken.None)).Should().BeOfType<CustomerOwnerTeamsVerificationOutcome.Passed>();
        dv.Writes.Should().BeEmpty("the verifier must not alter what it verifies");
    }

    // ------------------------------------------------------------ helpers

    /// <summary>
    /// H7b's environment after H7b: the root, the Secure Record unit (a direct child of the root) and its owner team, H10's customer unit and
    /// the ontology writer's unit (also direct children), the package's metadata for every table of every declared role, and
    /// the organization with the cross-unit setting absent.
    /// </summary>
    private static (FakeSecureRecordSetupDataverse Dv, Guid SecureId) NewEnvironment()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(SecureSet);
        var secureId = Guid.NewGuid();
        dv.Units.Add(new SecureSetupBusinessUnit(secureId, SecureSet.BusinessUnitName, dv.RootUnitId));
        dv.AddTeam(secureId, SecureRecordSetupProcedure.OwnerTeamName, isDefault: false);
        foreach (var table in Set.Definitions.Append(Set.DirectMessage).SelectMany(d => d.Tables))
        {
            dv.TableReadPrivileges[table.LogicalName] = [new SecureSetupPrivilege(Guid.NewGuid(), table.PrivilegeName)];
        }
        return (dv, secureId);
    }

    private static void AssertNoIdsRecorded(FakeRepository repo, FailureClass failureClass)
    {
        var run = repo.LastWrittenRun!;
        run.InterStepState.RestrictedContentOwnerTeamId.Should().BeNull("team ids are recorded on success only");
        run.InterStepState.CustomerConfigurationOwnerTeamId.Should().BeNull("team ids are recorded on success only");
        run.Status.Should().Be(failureClass == FailureClass.QuarantineRequired ? RunStatus.Quarantined : RunStatus.Failed);
    }

    private static H7cCustomerOwnerTeamsHandler BuildHandler(IProvisioningRunRepository repo, ISecureRecordSetupDataverse dv)
        => new(repo, dv, Options(), TimeProvider.System, NullLogger<H7cCustomerOwnerTeamsHandler>.Instance);

    private static IOptions<EnvVarValuesOptions> Options()
        => Microsoft.Extensions.Options.Options.Create(new EnvVarValuesOptions { ClientSecret = "test-client-secret-placeholder" });

    private static HandlerEnvelope Envelope() => new()
    {
        HandlerId = "H7c",
        RunId = RunId,
        CustomerId = CustomerId,
        ParametersJson = "{}",
        EnqueuedAt = DateTimeOffset.UtcNow,
    };

    private static ProvisioningRun BuildRun(FakeSecureRecordSetupDataverse dv)
    {
        var run = new ProvisioningRun
        {
            RunId = RunId,
            CustomerId = CustomerId,
            EnvironmentId = "env-1",
            TenancyModel = "Model1",
            Profile = "spaarke-hosted-model2",
            Status = RunStatus.Running,
        };
        run.Parameters.NonSecret["tenantId"] = TenantId;
        run.InterStepState.DataverseEnvUrl = EnvUrl;
        run.InterStepState.BffAppRegId = BffAppRegId;
        run.InterStepState.CustomerBusinessUnitId = dv.CustomerUnitId.ToString();   // H10
        run.InterStepState.OntologyWriterBusinessUnitId = dv.WriterUnitId.ToString();   // H10 (task 267)
        return run;
    }

    /// <summary>A fresh environment after one successful H7c run, with the writes cleared.</summary>
    private static async Task<FakeSecureRecordSetupDataverse> ConfiguredAsync()
    {
        var (dv, _) = NewEnvironment();
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
        dv.Writes.Clear();
        return dv;
    }

    /// <summary>
    /// Another customer's top unit (a direct child of the root) with its default team, and — as Dataverse does for a new
    /// unit — a copy of every declared root role that already exists, carrying the root role's isinherited.
    /// </summary>
    private static Guid AddCustomerTop(FakeSecureRecordSetupDataverse dv, string name)
    {
        var unit = Guid.NewGuid();
        dv.Units.Add(new SecureSetupBusinessUnit(unit, name, dv.RootUnitId, IsDisabled: false));
        dv.AddTeam(unit, name, isDefault: true);
        foreach (var def in Set.Definitions.Append(Set.DirectMessage))
        {
            if (dv.Role(dv.RootUnitId, def.RoleName) is { } root)
            {
                var copy = dv.AddRole(unit, def.RoleName, parentRootRoleId: root.Id);
                if (dv.RoleIsInherited.TryGetValue(root.Id, out var value))
                {
                    dv.RoleIsInherited[copy] = value;
                }
            }
        }
        return unit;
    }

    /// <summary>A stamp set up before <paramref name="def"/> was declared: no team of its name, and no copy of its role in any unit.</summary>
    private static void RemoveTeamAndRole(FakeSecureRecordSetupDataverse dv, CustomerOwnerRoleDefinition def)
    {
        foreach (var team in dv.Teams.Where(t => t.Name == def.TeamName).Select(t => t.Id).ToArray())
        {
            dv.TeamRoles.Remove(team);
            dv.TeamMembers.Remove(team);
        }
        dv.Teams.RemoveAll(t => t.Name == def.TeamName);
        foreach (var role in dv.Units.Select(u => dv.Role(u.Id, def.RoleName)).OfType<SecureSetupRole>().ToArray())
        {
            dv.Roles.Remove(role);
            dv.RolePrivileges.Remove(role.Id);
        }
    }

    /// <summary>Every other team with its roles and members, every other role's privileges, and the org setting, as text.</summary>
    private static string[] OtherSetup(FakeSecureRecordSetupDataverse dv, CustomerOwnerRoleDefinition except)
        => dv.Teams.Where(t => t.Name != except.TeamName)
            .Select(t => $"{t.Name} {t.BusinessUnitId} roles={string.Join(',', dv.TeamRoles[t.Id].Order())} members={string.Join(',', dv.TeamMembers[t.Id].Order())}")
            .Concat(dv.Roles.Where(r => r.Name != except.RoleName).Select(r => $"{r.Name} {r.Id} " +
                string.Join(',', dv.RolePrivileges.Where(x => x.Key == r.Id).SelectMany(x => x.Value.Values).Select(p => $"{p.Name}:{p.Depth}").Order(StringComparer.Ordinal))))
            .Append(dv.OrgDbOrgSettings ?? string.Empty)
            .Order(StringComparer.Ordinal).ToArray();

    /// <summary>The ids of the declared owner teams that exist in the fake.</summary>
    private static Guid[] DeclaredTeamsThatExist(FakeSecureRecordSetupDataverse dv)
        => dv.Teams.Where(t => Set.TeamDefinitions.Any(d => d.TeamName == t.Name)).Select(t => t.Id).ToArray();

    /// <summary>
    /// What Dataverse does after a root role create when the copies lag: a copy of every declared root role in every unit
    /// below the root that has none yet, carrying the root role's isinherited.
    /// </summary>
    private static void CopyRootRolesIntoEveryUnit(FakeSecureRecordSetupDataverse dv)
    {
        foreach (var def in Set.Definitions.Append(Set.DirectMessage))
        {
            if (dv.Role(dv.RootUnitId, def.RoleName) is not { } root)
            {
                continue;
            }
            foreach (var unit in dv.Units.Where(u => u.Id != dv.RootUnitId && dv.Role(u.Id, def.RoleName) is null).Select(u => u.Id).ToArray())
            {
                var copy = dv.AddRole(unit, def.RoleName, parentRootRoleId: root.Id);
                if (dv.RoleIsInherited.TryGetValue(root.Id, out var value))
                {
                    dv.RoleIsInherited[copy] = value;
                }
            }
        }
    }

    private static void Rename(FakeSecureRecordSetupDataverse dv, Guid unitId, string name)
    {
        var index = dv.Units.FindIndex(u => u.Id == unitId);
        dv.Units[index] = dv.Units[index] with { Name = name };
    }

    private static void Reparent(FakeSecureRecordSetupDataverse dv, Guid unitId, Guid parentId)
    {
        var index = dv.Units.FindIndex(u => u.Id == unitId);
        dv.Units[index] = dv.Units[index] with { ParentId = parentId };
    }

    /// <summary>
    /// R6: a team in <paramref name="unitId"/> holding the Direct Message Owner role — that unit's copy, or the root role
    /// itself — which marks the unit as a Direct-message unit whatever its name.
    /// </summary>
    private static void AddDirectTeam(FakeSecureRecordSetupDataverse dv, Guid unitId, bool holdTheRootRole)
    {
        var root = dv.Role(dv.RootUnitId, Set.DirectMessageOwnerRoleName)?.Id ?? dv.AddRole(dv.RootUnitId, Set.DirectMessageOwnerRoleName);
        var held = holdTheRootRole ? root : dv.AddRole(unitId, Set.DirectMessageOwnerRoleName, parentRootRoleId: root);
        dv.TeamRoles[dv.AddTeam(unitId, "Direct Message Owners", isDefault: false)].Add(held);
    }

    private static string ConfigFile(string file) => File.ReadAllText(Path.Combine(RepoRoot(), "config", file));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "config", CustomerOwnerRoleSet.RestrictedContentFile)))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private sealed class FakeRepository : IProvisioningRunRepository
    {
        private ProvisioningRun? _run;
        private string _etag = "etag-1";

        public FakeRepository(ProvisioningRun? run) => _run = run;

        public ProvisioningRun? LastWrittenRun { get; private set; }

        public Task<ProvisioningRunReadResult?> ReadRunAsync(string customerId, string runId, CancellationToken ct)
            => Task.FromResult(_run is null ? null : new ProvisioningRunReadResult(_run, _etag));

        public Task<ProvisioningRunReadResult> CreateRunAsync(ProvisioningRun run, CancellationToken ct)
            => throw new NotImplementedException();

        public Task<ReplaceRunResult> ReplaceRunAsync(ProvisioningRun run, string ifMatchEtag, CancellationToken ct)
        {
            LastWrittenRun = run;
            _run = run;
            _etag = ifMatchEtag + "-next";
            return Task.FromResult<ReplaceRunResult>(new ReplaceRunResult.Success(run, _etag));
        }
    }
}
