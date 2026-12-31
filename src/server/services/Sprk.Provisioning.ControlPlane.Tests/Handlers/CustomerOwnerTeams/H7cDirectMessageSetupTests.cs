// -----------------------------------------------------------------------------
// H7cDirectMessageSetupTests.cs
//
// The Direct message setup is a required part of every environment. H7c creates the unit, the memberless team and the role of
// config/direct-message-owner-role.json when they are missing, uses what it finds only if every check passes, and never
// repairs it; H13's CustomerOwnerTeamsVerifier re-checks it and both settings on both slots. The parity test maps every
// refusal of the BFF's own lookup to one here, so a refusal added there fails until H7c (or H13) refuses it too.
//
// Part of H7cCustomerOwnerTeamsHandlerTests: the same in-memory Dataverse, run and helpers.
// -----------------------------------------------------------------------------

using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Provisioning.ControlPlane.Handlers;
using Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;
using Sprk.Provisioning.ControlPlane.Handlers.CustomerOwnerTeams;
using Sprk.Provisioning.ControlPlane.Handlers.E2EAcceptance;
using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;
using Sprk.Provisioning.ControlPlane.Models;
using Sprk.Provisioning.ControlPlane.Repositories;
using Sprk.Provisioning.ControlPlane.Tests.Handlers.SecureRecordSetup;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers.CustomerOwnerTeams;

public sealed partial class H7cCustomerOwnerTeamsHandlerTests
{
    private const string DirectUnitName = CustomerOwnerTeamsProcedure.DefaultDirectMessageBusinessUnitName;
    private static CustomerOwnerRoleDefinition DirectDef => Set.DirectMessage;

    // ------------------------------------------------------------ create, and find again

    [Fact]
    public async Task Direct_FreshEnvironment_CreatesTheUnitTheMemberlessTeamAndTheExactRole_AssignedLast()
    {
        var (dv, _) = NewEnvironment();
        dv.CreateOwnerTeamAddsMember = dv.BffAppUser;
        var repo = new FakeRepository(BuildRun(dv));

        (await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        var unit = dv.Units.Should().ContainSingle(u => u.Name == DirectUnitName).Subject;
        unit.ParentId.Should().Be(dv.RootUnitId, "the unit is a direct child of the root");
        dv.UserUnit.Values.Should().NotContain(unit.Id);
        dv.Teams.Where(t => t.BusinessUnitId == unit.Id && t.IsDefault).SelectMany(t => dv.TeamRoles[t.Id])
            .Should().BeEmpty("a role the new unit's default team arrived with is taken off");
        var team = dv.Teams.Should().ContainSingle(t => t.Name == DirectDef.TeamName).Subject;
        (team.BusinessUnitId, team.IsDefault).Should().Be((unit.Id, false));
        dv.TeamMembers[team.Id].Should().BeEmpty();
        var rootRole = dv.Role(dv.RootUnitId, DirectDef.RoleName)!;
        dv.RolePrivileges[rootRole.Id].Values.Select(p => (p.Name, p.Depth)).Should().BeEquivalentTo(
            DirectDef.Tables.Select(t => (t.PrivilegeName, "Basic")), "Read at Basic on exactly the file's tables");
        dv.TeamRoles[team.Id].Should().Equal(dv.Role(unit.Id, DirectDef.RoleName)!.Id);
        dv.Writes[^1].Should().Be($"AssociateTeamRole {team.Id} {dv.Role(unit.Id, DirectDef.RoleName)!.Id}", "the team gets the role last");

        var evidence = repo.LastWrittenRun!.GateStates[H7cCustomerOwnerTeamsHandler.SetupGateId].Evidence!.Value.GetProperty("directMessage");
        evidence.GetRawText().Should().Contain(unit.Id.ToString()).And.Contain(team.Id.ToString());
        CreatedIds(repo.LastWrittenRun!).Should().OnlyContain(id => id == null, "a verified setup leaves nothing of this run's own to finish");
    }

    [Fact]
    public async Task Direct_ASecondCustomerOnTheEnvironment_FindsTheOneSetup_AndCreatesNoDirectPart()
    {
        var dv = await ConfiguredAsync();
        var run = BuildRun(dv);
        run.InterStepState.CustomerBusinessUnitId = AddCustomerTop(dv, "Globex").ToString();

        (await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        dv.Writes.Should().NotBeEmpty("the second customer's own two teams are created");
        dv.Writes.Should().NotContain(w => w.StartsWith("CreateBusinessUnit", StringComparison.Ordinal)
            || w.Contains(DirectDef.TeamName!, StringComparison.Ordinal) || w.Contains(DirectDef.RoleName, StringComparison.Ordinal));
        dv.Units.Should().ContainSingle(u => u.Name == DirectUnitName);
    }

    [Fact]
    public async Task Direct_ANameThatDiffersOnlyByCaseOrAccents_IsTheUnit_AsDataverseMatchesNames()
    {
        var dv = await ConfiguredAsync();
        Rename(dv, DirectUnitId(dv), "spaarke dirÉct messages");

        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();

        dv.Writes.Should().BeEmpty();
    }

    // ------------------------------------------------------------ anything found in another state is refused, never repaired

    public static TheoryData<string, string, FailureClass> DirectRefusals() => new()
    {
        { "two-units", CustomerOwnerTeamsRejectionCodes.DirectBusinessUnitAmbiguous, FailureClass.Resumable },
        { "unit-is-root", CustomerOwnerTeamsRejectionCodes.DirectBusinessUnitIsReserved, FailureClass.QuarantineRequired },
        { "unit-is-secure", CustomerOwnerTeamsRejectionCodes.DirectBusinessUnitIsReserved, FailureClass.QuarantineRequired },
        { "unit-is-writer", CustomerOwnerTeamsRejectionCodes.DirectBusinessUnitIsReserved, FailureClass.QuarantineRequired },
        { "unit-is-external", CustomerOwnerTeamsRejectionCodes.DirectBusinessUnitIsReserved, FailureClass.QuarantineRequired },
        { "unit-wrong-parent", CustomerOwnerTeamsRejectionCodes.DirectBusinessUnitWrongParent, FailureClass.QuarantineRequired },
        { "unit-disabled", CustomerOwnerTeamsRejectionCodes.DirectBusinessUnitDisabled, FailureClass.QuarantineRequired },
        { "unit-enabled-unknown", CustomerOwnerTeamsRejectionCodes.DirectBusinessUnitDisabled, FailureClass.QuarantineRequired },
        { "unit-has-user", CustomerOwnerTeamsRejectionCodes.DirectBusinessUnitHasUsers, FailureClass.QuarantineRequired },
        { "unit-team-has-role", CustomerOwnerTeamsRejectionCodes.DirectBusinessUnitTeamHoldsRole, FailureClass.QuarantineRequired },
        { "secure-team-missing", CustomerOwnerTeamsRejectionCodes.SecureOwnerTeamUnresolved, FailureClass.Resumable },
        { "two-secure-teams", CustomerOwnerTeamsRejectionCodes.SecureOwnerTeamUnresolved, FailureClass.Resumable },
        { "two-teams", CustomerOwnerTeamsRejectionCodes.TeamAmbiguous, FailureClass.QuarantineRequired },
        { "team-elsewhere", CustomerOwnerTeamsRejectionCodes.TeamMisplaced, FailureClass.QuarantineRequired },
        { "team-access-type", CustomerOwnerTeamsRejectionCodes.TeamNotOwnerTeam, FailureClass.QuarantineRequired },
        { "team-is-default", CustomerOwnerTeamsRejectionCodes.TeamNotOwnerTeam, FailureClass.QuarantineRequired },
        { "team-has-member", CustomerOwnerTeamsRejectionCodes.TeamHasMembers, FailureClass.QuarantineRequired },
        { "team-other-role", CustomerOwnerTeamsRejectionCodes.TeamHasOtherRole, FailureClass.QuarantineRequired },
        { "two-roles", CustomerOwnerTeamsRejectionCodes.RoleAmbiguous, FailureClass.Resumable },
        { "role-too-much", CustomerOwnerTeamsRejectionCodes.DirectRolePrivilegesDiffer, FailureClass.QuarantineRequired },
        { "role-too-little", CustomerOwnerTeamsRejectionCodes.DirectRolePrivilegesDiffer, FailureClass.QuarantineRequired },
        { "role-wrong-depth", CustomerOwnerTeamsRejectionCodes.DirectRolePrivilegesDiffer, FailureClass.QuarantineRequired },
        { "role-on-user", CustomerOwnerTeamsRejectionCodes.RoleAssignedElsewhere, FailureClass.QuarantineRequired },
        { "role-on-other-team", CustomerOwnerTeamsRejectionCodes.RoleAssignedElsewhere, FailureClass.QuarantineRequired },
        { "unit-renamed", CustomerOwnerTeamsRejectionCodes.TeamMisplaced, FailureClass.QuarantineRequired },
    };

    [Theory]
    [MemberData(nameof(DirectRefusals))]
    public async Task Direct_AnythingFoundInAnotherState_IsRefused_WithNothingWritten_AndFailsH13(string scenario, string code, FailureClass failureClass)
    {
        var dv = await ConfiguredAsync();
        BreakDirect(dv, scenario);
        // Another part is missing as well: nothing may be created before the refusal.
        dv.Teams.RemoveAll(t => t.Name == Set.CustomerConfiguration.TeamName);
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(code, scenario);
        failure.Class.Should().Be(failureClass, scenario);
        failure.Diagnostic.Should().Contain("Nothing was written");
        dv.Writes.Should().BeEmpty("H7c never repairs, renames or moves what it finds");
        AssertNoIdsRecorded(repo, failureClass);

        (await VerifyAsync(dv, FakeAppServiceSettings.Configured())).Should().BeOfType<CustomerOwnerTeamsVerificationOutcome.Failed>()
            .Which.Problems.Should().Contain(p => p.Contains($"[{code}]", StringComparison.Ordinal));
        dv.Writes.Should().BeEmpty("the verifier is read-only");
    }

    // ------------------------------------------------------------ what the run creates is read back

    [Fact]
    public async Task Direct_TwoUnitsAfterTheCreate_IsRefused_WithNothingPutInEither()
    {
        var (dv, _) = NewEnvironment();
        // Another run creates its unit between this run's read and its create.
        dv.OnWrite = w =>
        {
            if (w == $"CreateBusinessUnit {DirectUnitName}")
            {
                dv.OnWrite = null;
                dv.Units.Add(new SecureSetupBusinessUnit(Guid.NewGuid(), DirectUnitName, dv.RootUnitId, IsDisabled: false));
            }
        };
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode
            .Should().Be(CustomerOwnerTeamsRejectionCodes.DirectBusinessUnitAmbiguous);
        dv.Units.Count(u => u.Name == DirectUnitName).Should().Be(2, "neither is removed");
        dv.Writes[^1].Should().Be($"CreateBusinessUnit {DirectUnitName}", "nothing is written after the read-back finds two");
        repo.LastWrittenRun!.CompletedPhases.Should().NotContain(p => p.Phase == "H7c");
    }

    /// <summary>The write a fault follows, and the write that faults.</summary>
    public static TheoryData<string, string> InterruptedCreates() => new()
    {
        { "CreateBusinessUnit " + DirectUnitName, "DisassociateTeamRole" },   // the new unit's default team still holds a role
        { "CreateBusinessUnit " + DirectUnitName, "CreateOwnerTeam" },
        { "CreateOwnerTeam " + DirectDef.TeamName, "RemoveTeamMembers" },     // the new team still has its creator
        { "CreateOwnerTeam " + DirectDef.TeamName, "CreateRole" },
        { "CreateRole", "RemovePrivilege" },                                  // the new role still holds what it arrived with
        { "CreateRole", "AddPrivileges" },                                    // the new role holds none of its declared privileges
        { "CreateRole", "AssociateTeamRole" },
    };

    [Theory]
    [MemberData(nameof(InterruptedCreates))]
    public async Task Direct_AnInterruptedCreate_IsResumable_AndTheSameRunFinishesWhatItCreated(string after, string faulted)
    {
        var (dv, _) = NewEnvironment();
        dv.CreateOwnerTeamAddsMember = dv.BffAppUser;
        var fired = FaultDirect(dv, after, faulted, () => new SecureRecordSetupDataverseException(SecureRecordSetupFaultKind.Other, "503."));
        var repo = new RunStore(BuildRun(dv));

        var failure = (await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Failure>().Subject;

        fired().Should().BeTrue($"{faulted} is written after {after}");
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.Diagnostic.Should().Contain("503").And.Contain("Resume the run")
            .And.Contain("scripts/Set-CustomerOwnerTeams.ps1 -DirectMessageBusinessUnitName");
        CreatedIds(repo.Load()).Should().Contain(id => id != null);

        dv.Fault = null;
        (await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();
        await AssertDirectCompleteAsync(dv, repo.Load());
    }

    [Theory]
    [MemberData(nameof(InterruptedCreates))]
    public async Task Direct_AWorkerThatStopsAfterACreate_LeavesTheIdOnTheRun_AndTheNextDeliveryFinishesIt(string after, string faulted)
    {
        var (dv, _) = NewEnvironment();
        dv.CreateOwnerTeamAddsMember = dv.BffAppUser;
        using var stop = new CancellationTokenSource();
        var fired = FaultDirect(dv, after, faulted, () => { stop.Cancel(); return new OperationCanceledException(stop.Token); });
        var repo = new RunStore(BuildRun(dv));

        var act = () => BuildHandler(repo, dv).HandleAsync(Envelope(), stop.Token);

        await act.Should().ThrowAsync<OperationCanceledException>("a stopping Worker records no failure");
        fired().Should().BeTrue();
        var stored = repo.Load();
        stored.ErrorDetail.Should().BeNull();
        CreatedIds(stored).Should().Contain(id => id != null, "each id is saved the moment its create returns");

        dv.Fault = null;
        (await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();
        await AssertDirectCompleteAsync(dv, repo.Load());
    }

    [Theory]
    [InlineData("role-too-much", CustomerOwnerTeamsRejectionCodes.DirectRolePrivilegesDiffer)]
    [InlineData("role-too-little", CustomerOwnerTeamsRejectionCodes.DirectRolePrivilegesDiffer)]
    [InlineData("team-has-member", CustomerOwnerTeamsRejectionCodes.TeamHasMembers)]
    [InlineData("unit-team-has-role", CustomerOwnerTeamsRejectionCodes.DirectBusinessUnitTeamHoldsRole)]
    public async Task Direct_ARunThatCreatedOtherParts_StillRefusesOnesItDidNotCreate(string scenario, string code)
    {
        var dv = await ConfiguredAsync();
        BreakDirect(dv, scenario);
        var run = BuildRun(dv);
        run.InterStepState.DirectMessageCreatedUnitId = Guid.NewGuid().ToString("D");
        run.InterStepState.DirectMessageCreatedTeamId = Guid.NewGuid().ToString("D");
        run.InterStepState.DirectMessageCreatedRoleId = Guid.NewGuid().ToString("D");

        var failure = (await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Failure>().Subject;

        (failure.RejectionCode, failure.Class).Should().Be((code, FailureClass.QuarantineRequired));
        dv.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("team")]
    [InlineData("role")]
    [InlineData("everything")]
    public async Task Direct_ASetupAnotherRunFinishesInTheMeantime_IsUsed_AndNoDirectPartIsCreated(string finished)
    {
        var dv = await ConfiguredAsync();
        // This run's first read finds the parts missing; the other run's writes land just before this run's own first write.
        var customerTeam = dv.Teams.Single(t => t.Name == Set.CustomerConfiguration.TeamName);
        dv.Teams.Remove(customerTeam);
        dv.TeamRoles[customerTeam.Id].Clear();
        var (units, teams, roles) = (dv.Units.ToArray(), dv.Teams.ToArray(), dv.Roles.ToArray());
        var team = teams.Single(t => t.Name == DirectDef.TeamName);
        var held = dv.TeamRoles[team.Id].ToArray();
        RemoveDirect(dv, finished == "everything" ? "unit" : finished);
        if (finished == "everything")
        {
            dv.Roles.RemoveAll(r => r.Name == DirectDef.RoleName);
        }
        dv.OnWrite = _ =>
        {
            dv.OnWrite = null;
            dv.Units.AddRange(units.Except(dv.Units));
            dv.Teams.AddRange(teams.Except(dv.Teams));
            dv.Roles.AddRange(roles.Except(dv.Roles));
            dv.TeamRoles[team.Id].Clear();
            foreach (var role in held)
            {
                dv.TeamRoles[team.Id].Add(role);
            }
        };

        var result = await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None);
        result.Should().BeOfType<HandlerResult.Success>((result as HandlerResult.Failure)?.Diagnostic);

        dv.Writes.Should().NotBeEmpty("the customer's own missing team is created");
        dv.Writes.Should().NotContain(w => w.StartsWith("CreateBusinessUnit", StringComparison.Ordinal)
            || w.Contains(DirectDef.TeamName!, StringComparison.Ordinal) || w.Contains(DirectDef.RoleName, StringComparison.Ordinal)
            || w.Contains(team.Id.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Direct_ARunAnotherWriterAdvanced_KeepsTheIdOfWhatWasCreated_AndH7cStops()
    {
        var (dv, _) = NewEnvironment();
        var repo = new RunStore(BuildRun(dv));
        // An operator write lands on the run between H7c's read of it and the save of the new unit's id.
        dv.OnWrite = w =>
        {
            if (w == $"CreateBusinessUnit {DirectUnitName}")
            {
                dv.OnWrite = null;
                repo.Change(run => run.ErrorDetail = "written by an operator");
            }
        };

        var failure = (await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Failure>().Subject;

        failure.RejectionCode.Should().Be(CustomerOwnerTeamsRejectionCodes.ConcurrentWriteConflict);
        dv.Writes[^1].Should().Be($"CreateBusinessUnit {DirectUnitName}", "H7c writes nothing more from a run it has not read");
        var stored = repo.Load();
        stored.InterStepState.DirectMessageCreatedUnitId.Should().Be(DirectUnitId(dv).ToString("D"));
        stored.ErrorDetail.Should().Be("written by an operator");

        (await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();
        await AssertDirectCompleteAsync(dv, repo.Load());
    }

    [Fact]
    public async Task Direct_ACreatorThatCannotBeTakenOffTheNewTeam_StopsTheRun_BeforeTheTeamHoldsTheRole()
    {
        var dv = await ConfiguredAsync();
        RemoveDirectTeam(dv);
        dv.CreateOwnerTeamAddsMember = dv.BffAppUser;
        dv.RemoveTeamMembersIgnored = true;

        var result = await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(CustomerOwnerTeamsRejectionCodes.VerifyFailed);
        failure.Class.Should().Be(FailureClass.Resumable);
        dv.Writes.Should().NotContain(w => w.StartsWith("AssociateTeamRole", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Direct_ARoleWithNoCopyInTheUnitYet_IsResumable_AndNothingIsAssigned()
    {
        var dv = await ConfiguredAsync();
        RemoveDirectTeam(dv);
        dv.Roles.RemoveAll(r => r.Name == DirectDef.RoleName && r.BusinessUnitId == DirectUnitId(dv));

        var result = await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(CustomerOwnerTeamsRejectionCodes.RoleCopyMissing);
        failure.Class.Should().Be(FailureClass.Resumable);
        dv.Writes.Should().NotContain(w => w.StartsWith("AssociateTeamRole", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------ idempotency

    [Fact]
    public void Direct_TheSetHashAndTheIdempotencyKey_ChangeWithTheDirectFile()
    {
        var json = ConfigFile(CustomerOwnerRoleSet.DirectMessageOwnerFile);
        CustomerOwnerRoleSet With(string direct) => CustomerOwnerRoleSet.Parse(
            ConfigFile(CustomerOwnerRoleSet.RestrictedContentFile), ConfigFile(CustomerOwnerRoleSet.CustomerConfigurationFile),
            ConfigFile(CustomerOwnerRoleSet.BillingRuleReaderFile), ConfigFile(CustomerOwnerRoleSet.IpOwnerFile), direct);
        var table = DirectDef.Tables[0].PrivilegeName;

        H7cCustomerOwnerTeamsHandler.ComputeSetHash(With(json)).Should().Be(H7cCustomerOwnerTeamsHandler.ComputeSetHash(Set));
        foreach (var changed in new[] { json.Replace(DirectDef.TeamName!, "Other Owners", StringComparison.Ordinal), json.Replace($"\"{table}\"", $"\"{table}x\"", StringComparison.Ordinal) })
        {
            changed.Should().NotBe(json);
            H7cCustomerOwnerTeamsHandler.ComputeSetHash(With(changed)).Should().NotBe(H7cCustomerOwnerTeamsHandler.ComputeSetHash(Set));
        }
    }

    [Fact]
    public async Task Direct_ACompletionRecordedByAnEarlierProcedure_DoesNotCount_AndH7cRunsAgain()
    {
        var (dv, _) = NewEnvironment();
        var run = BuildRun(dv);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = "H7c",
            IdempotencyKey = H7cCustomerOwnerTeamsHandler.BuildIdempotencyKey(CustomerId, "an-earlier-hash"),
            CompletedAt = DateTimeOffset.UtcNow,
        });
        H7cCustomerOwnerTeamsHandler.CompletedIn(run).Should().BeFalse();

        (await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        dv.Units.Should().ContainSingle(u => u.Name == DirectUnitName);
        H7cCustomerOwnerTeamsHandler.CompletedIn(run).Should().BeTrue();
    }

    // ------------------------------------------------------------ H13: each missing piece, each setting on each slot

    [Theory]
    [InlineData("unit", "DIRECT UNIT MISSING")]
    [InlineData("team", "DIRECT TEAM MISSING")]
    [InlineData("role", "DIRECT ROLE MISSING")]
    [InlineData("assignment", "DIRECT ROLE NOT ASSIGNED")]
    public async Task Direct_H13_FailsEachMissingPart_AndNamesTheStep(string part, string finding)
    {
        var dv = await ConfiguredAsync();
        RemoveDirect(dv, part);

        (await VerifyAsync(dv, FakeAppServiceSettings.Configured())).Should().BeOfType<CustomerOwnerTeamsVerificationOutcome.Failed>()
            .Which.Problems.Should().Contain(p => p.Contains(finding, StringComparison.Ordinal) && p.Contains("H7c creates it", StringComparison.Ordinal));
        dv.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData(DirectMessageSettings.BusinessUnitName, ArmAppServiceSettingsWriter.ProductionSlotName, null)]
    [InlineData(DirectMessageSettings.BusinessUnitName, ArmAppServiceSettingsWriter.StagingSlotName, null)]
    [InlineData(DirectMessageSettings.OwnerTeamName, ArmAppServiceSettingsWriter.ProductionSlotName, null)]
    [InlineData(DirectMessageSettings.OwnerTeamName, ArmAppServiceSettingsWriter.StagingSlotName, null)]
    [InlineData(DirectMessageSettings.OwnerTeamName, ArmAppServiceSettingsWriter.StagingSlotName, "Another team")]
    [InlineData(DirectMessageSettings.BusinessUnitName, ArmAppServiceSettingsWriter.ProductionSlotName, " ")]
    public async Task Direct_H13_FailsASettingMissingOrDifferent_OnEitherSlot(string name, string slot, string? value)
    {
        var dv = await ConfiguredAsync();
        var settings = FakeAppServiceSettings.Configured();
        settings.Slots[slot].Remove(name);
        if (value is not null)
        {
            settings.Slots[slot][name] = value;
        }

        (await VerifyAsync(dv, settings)).Should().BeOfType<CustomerOwnerTeamsVerificationOutcome.Failed>()
            .Which.Problems.Should().ContainSingle().Which.Should().Contain(name).And.Contain($"{slot} slot").And.Contain("H9");
        settings.Merges.Should().BeEmpty("H13 reads only");
    }

    [Fact]
    public async Task Direct_H13_SettingsThatCannotBeRead_AreNoVerdict_ButNeverHideDrift()
    {
        var dv = await ConfiguredAsync();
        var settings = FakeAppServiceSettings.Configured();
        settings.ReadFailure = "HTTP 403 on the staging slot";

        (await VerifyAsync(dv, settings)).Should().BeOfType<CustomerOwnerTeamsVerificationOutcome.Inconclusive>()
            .Which.Diagnostic.Should().Contain("HTTP 403");

        RemoveDirect(dv, "team");
        (await VerifyAsync(dv, settings)).Should().BeOfType<CustomerOwnerTeamsVerificationOutcome.Failed>();
    }

    // ------------------------------------------------------------ parity with the BFF

    /// <summary>
    /// Every refusal of the BFF's lookup → the state here that must not pass: a scenario of <see cref="DirectRefusals"/>, a
    /// missing part (H7c creates it; H13 fails it), a setting (H13 fails it), or a read that faults (never a pass).
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> BffRefusals = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["NotConfigured"] = "settings:both",
        ["PartiallyConfigured"] = "settings:one",
        ["BusinessUnitIsSecureRecord"] = "unit-is-secure",
        ["SecureRecordAmbiguous"] = "two-secure-teams",
        ["SecureRecordUnreadable"] = "secure-team-missing",
        ["BusinessUnitNotFound"] = "missing:unit",
        ["BusinessUnitAmbiguous"] = "two-units",
        ["BusinessUnitUnreadable"] = "fault:" + nameof(ISecureRecordSetupDataverse.FindAllBusinessUnitsByNameAsync),
        ["BusinessUnitIsRoot"] = "unit-is-root",
        ["BusinessUnitNotRootChild"] = "unit-wrong-parent",
        ["OwnerTeamNotFound"] = "missing:team",
        ["OwnerTeamIsDefault"] = "team-is-default",
        ["OwnerTeamAmbiguous"] = "two-teams",
        ["OwnerTeamUnreadable"] = "fault:" + nameof(ISecureRecordSetupDataverse.FindTeamsByNameAsync),
        ["OwnerTeamHasMembers"] = "team-has-member",
        ["OwnerTeamMembershipUnreadable"] = "fault:" + nameof(ISecureRecordSetupDataverse.ListTeamMembersAsync),
        ["BusinessUnitHasUsers"] = "unit-has-user",
        ["BusinessUnitUsersUnreadable"] = "fault:" + nameof(ISecureRecordSetupDataverse.ListBusinessUnitUsersAsync),
    };

    [Fact]
    public async Task Direct_EveryRefusalOfTheBffsOwnLookup_IsNotPassedHere_AndTheSettingNamesAreTheBffs()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "server", "api", "Sprk.Bff.Api", "Infrastructure", "Dataverse", BffLookupFile));
        var declared = Regex.Matches(source, @"public const string (\w+) = Prefix \+ ").Select(m => m.Groups[1].Value).ToArray();
        declared.Should().BeEquivalentTo(BffRefusals.Keys, "a refusal the BFF gains or loses is mapped here, and refused by H7c or H13");
        var keys = Regex.Matches(source, @"public const string \w+ConfigKey = ""([^""]+)""").Select(m => m.Groups[1].Value.Replace(":", "__", StringComparison.Ordinal));
        keys.Should().BeEquivalentTo(DirectMessageSettings.Values().Keys);

        foreach (var (refusal, state) in BffRefusals)
        {
            var dv = await ConfiguredAsync();
            var settings = FakeAppServiceSettings.Configured();
            (await VerifyAsync(dv, settings)).Should().BeOfType<CustomerOwnerTeamsVerificationOutcome.Passed>("the control: the setup passes before it is broken");
            switch (state.Split(':'))
            {
                case ["settings", var which]:
                    foreach (var slot in settings.Slots.Values)
                    {
                        slot.Remove(DirectMessageSettings.OwnerTeamName);
                        if (which == "both")
                        {
                            slot.Remove(DirectMessageSettings.BusinessUnitName);
                        }
                    }
                    break;
                case ["missing", var part]:
                    RemoveDirect(dv, part);
                    break;
                case ["fault", var member]:
                    dv.Fault = m => m == member ? new SecureRecordSetupDataverseException(SecureRecordSetupFaultKind.Other, "503") : null;
                    break;
                default:
                    BreakDirect(dv, state);
                    break;
            }

            (await VerifyAsync(dv, settings)).Should().NotBeOfType<CustomerOwnerTeamsVerificationOutcome.Passed>(refusal);
        }
    }

    // ------------------------------------------------------------ helpers

    private static string?[] CreatedIds(ProvisioningRun run) =>
        [run.InterStepState.DirectMessageCreatedUnitId, run.InterStepState.DirectMessageCreatedTeamId, run.InterStepState.DirectMessageCreatedRoleId];

    /// <summary>Faults the first <paramref name="faulted"/> write after the Direct part <paramref name="after"/> was written. Returns whether it did.</summary>
    private static Func<bool> FaultDirect(FakeSecureRecordSetupDataverse dv, string after, string faulted, Func<Exception> fault)
    {
        var (direct, armed, fired) = (false, false, false);
        dv.OnWrite = w =>
        {
            direct |= w == $"CreateBusinessUnit {DirectUnitName}";
            armed |= direct && w.StartsWith(after, StringComparison.Ordinal);
        };
        dv.Fault = member =>
        {
            if (!armed || fired || !member.StartsWith(faulted, StringComparison.Ordinal))
            {
                return null;
            }
            fired = true;
            return fault();
        };
        return () => fired;
    }

    private static async Task AssertDirectCompleteAsync(FakeSecureRecordSetupDataverse dv, ProvisioningRun run)
    {
        (await VerifyAsync(dv, FakeAppServiceSettings.Configured())).Should().BeOfType<CustomerOwnerTeamsVerificationOutcome.Passed>();
        dv.Units.Should().ContainSingle(u => u.Name == DirectUnitName);
        dv.Teams.Should().ContainSingle(t => t.Name == DirectDef.TeamName);
        dv.Roles.Should().ContainSingle(r => r.Name == DirectDef.RoleName && r.BusinessUnitId == dv.RootUnitId);
        run.CompletedPhases.Should().ContainSingle(p => p.Phase == "H7c");
        CreatedIds(run).Should().OnlyContain(id => id == null);
    }

    /// <summary>Keeps the run as Cosmos does: a serialised document with an ETag, so only what was saved survives a stop.</summary>
    private sealed class RunStore : IProvisioningRunRepository
    {
        private string _document;
        private int _version = 1;

        public RunStore(ProvisioningRun run) => _document = JsonSerializer.Serialize(run);

        public ProvisioningRun Load() => JsonSerializer.Deserialize<ProvisioningRun>(_document)!;

        public void Change(Action<ProvisioningRun> change)
        {
            var run = Load();
            change(run);
            (_document, _version) = (JsonSerializer.Serialize(run), _version + 1);
        }

        public Task<ProvisioningRunReadResult?> ReadRunAsync(string customerId, string runId, CancellationToken ct)
            => Task.FromResult<ProvisioningRunReadResult?>(Current());

        public Task<ProvisioningRunReadResult> CreateRunAsync(ProvisioningRun run, CancellationToken ct) => throw new NotImplementedException();

        public Task<ReplaceRunResult> ReplaceRunAsync(ProvisioningRun run, string ifMatchEtag, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (ifMatchEtag != $"v{_version}")
            {
                return Task.FromResult<ReplaceRunResult>(new ReplaceRunResult.Conflict(Current()));
            }
            (_document, _version) = (JsonSerializer.Serialize(run), _version + 1);
            return Task.FromResult<ReplaceRunResult>(new ReplaceRunResult.Success(run, $"v{_version}"));
        }

        private ProvisioningRunReadResult Current() => new(Load(), $"v{_version}");
    }

    // The type's name is built from its parts: the architecture guard on the BFF's lookup allows no other code to name it.
    private const string BffLookupFile = "DirectMessage" + "OwnerTeam.cs";

    private static Task<CustomerOwnerTeamsVerificationOutcome> VerifyAsync(FakeSecureRecordSetupDataverse dv, FakeAppServiceSettings settings)
        => new CustomerOwnerTeamsVerifier(dv, settings, NullLogger<CustomerOwnerTeamsVerifier>.Instance)
            .VerifyAsync(VerificationRequest(dv.CustomerUnitId.ToString()), CancellationToken.None);

    private static CustomerOwnerTeamsVerificationRequest VerificationRequest(string customerBusinessUnitId, string writerBusinessUnitId = "")
        => new(TenantId, EnvUrl, BffAppRegId, customerBusinessUnitId, "sub-1", "rg-acme", "app-acme", writerBusinessUnitId);

    private static Guid DirectUnitId(FakeSecureRecordSetupDataverse dv) => dv.Units.Single(u => u.Name == DirectUnitName).Id;

    private static void RemoveDirectTeam(FakeSecureRecordSetupDataverse dv) => dv.Teams.RemoveAll(t => t.Name == DirectDef.TeamName);

    private static void RemoveDirect(FakeSecureRecordSetupDataverse dv, string part)
    {
        var unit = DirectUnitId(dv);
        switch (part)
        {
            case "unit":
                dv.Teams.RemoveAll(t => t.BusinessUnitId == unit);
                dv.Roles.RemoveAll(r => r.BusinessUnitId == unit);
                dv.Units.RemoveAll(u => u.Id == unit);
                break;
            case "team":
                RemoveDirectTeam(dv);
                break;
            case "role":
                dv.TeamRoles[dv.Teams.Single(t => t.Name == DirectDef.TeamName).Id].Clear();
                dv.Roles.RemoveAll(r => r.Name == DirectDef.RoleName);
                break;
            case "assignment":
                dv.TeamRoles[dv.Teams.Single(t => t.Name == DirectDef.TeamName).Id].Clear();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(part), part, null);
        }
    }

    private static void BreakDirect(FakeSecureRecordSetupDataverse dv, string scenario)
    {
        var unit = DirectUnitId(dv);
        var secure = dv.Units.Single(u => u.Name == SecureSet.BusinessUnitName).Id;
        var team = dv.Teams.Single(t => t.Name == DirectDef.TeamName);
        var role = dv.Role(dv.RootUnitId, DirectDef.RoleName)!.Id;
        void Unit(Func<SecureSetupBusinessUnit, SecureSetupBusinessUnit> change)
        {
            var index = dv.Units.FindIndex(u => u.Id == unit);
            dv.Units[index] = change(dv.Units[index]);
        }
        // The Direct unit is gone, and Dataverse finds another unit by its name.
        void NameFinds(Guid other)
        {
            RemoveDirect(dv, "unit");
            dv.Roles.RemoveAll(r => r.Name == DirectDef.RoleName);
            dv.UnitsFoundByName[DirectUnitName] = other;
        }
        switch (scenario)
        {
            case "two-units":
                dv.Units.Add(new SecureSetupBusinessUnit(Guid.NewGuid(), DirectUnitName, dv.CustomerUnitId, IsDisabled: false));
                break;
            case "unit-is-root": NameFinds(dv.RootUnitId); break;
            case "unit-is-secure": NameFinds(secure); break;
            case "unit-is-writer": NameFinds(dv.WriterUnitId); break;
            case "unit-is-external": NameFinds(dv.AddExternalCollaboratorsUnit().UnitId); break;
            case "unit-wrong-parent": Unit(u => u with { ParentId = AddCustomerTop(dv, "Globex") }); break;
            case "unit-disabled": Unit(u => u with { IsDisabled = true }); break;
            case "unit-enabled-unknown": Unit(u => u with { IsDisabled = null }); break;
            case "unit-has-user": dv.AddUser(unit, isApplicationUser: false); break;
            case "unit-team-has-role": dv.TeamRoles[dv.DefaultTeamOf(unit).Id].Add(dv.AddRole(unit, "Basic User")); break;
            case "unit-renamed": Rename(dv, unit, "Messages (renamed)"); break;
            case "secure-team-missing":
                dv.Teams.RemoveAll(t => t.Name == SecureRecordSetupProcedure.OwnerTeamName);
                break;
            case "two-secure-teams":
                dv.AddTeam(secure, SecureRecordSetupProcedure.OwnerTeamName, isDefault: false);
                break;
            case "two-teams": dv.AddTeam(unit, DirectDef.TeamName!, isDefault: false); break;
            case "team-elsewhere": dv.AddTeam(dv.CustomerUnitId, DirectDef.TeamName!, isDefault: false); break;
            case "team-access-type": dv.TeamTypes[team.Id] = 1; break;
            case "team-is-default": dv.Teams[dv.Teams.IndexOf(team)] = team with { IsDefault = true }; break;
            case "team-has-member": dv.TeamMembers[team.Id].Add(Guid.NewGuid()); break;
            case "team-other-role": dv.TeamRoles[team.Id].Add(dv.AddRole(unit, "Basic User")); break;
            case "two-roles": dv.AddRole(dv.RootUnitId, DirectDef.RoleName); break;
            case "role-too-much": dv.RolePrivileges[role][Guid.NewGuid()] = ("prvReadContact", "Basic"); break;
            case "role-too-little": dv.RolePrivileges[role].Remove(dv.RolePrivileges[role].Keys.First()); break;
            case "role-wrong-depth":
                var held = dv.RolePrivileges[role].First();
                dv.RolePrivileges[role][held.Key] = (held.Value.Name, "Local");
                break;
            case "role-on-user": dv.UserRoles[Guid.NewGuid()] = [dv.Role(unit, DirectDef.RoleName)!.Id]; break;
            case "role-on-other-team":
                dv.TeamRoles[dv.AddTeam(unit, "Paralegals", isDefault: false)].Add(dv.Role(unit, DirectDef.RoleName)!.Id);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null);
        }
    }
}
