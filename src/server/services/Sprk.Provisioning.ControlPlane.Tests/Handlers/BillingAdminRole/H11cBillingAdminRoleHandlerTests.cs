// P3 (H11c) — the Billing Administrator role step: skips, the placement pre-check (checks 1-3), the placement automation
// gates (check 4), the role (never created), the privilege steps 3 / 4 / 4b with read-back, verify (step 6), and a second
// pass that writes nothing. Hand-written fakes (ADR-038).

using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Provisioning.ControlPlane.Enqueue;
using Sprk.Provisioning.ControlPlane.Handlers;
using Sprk.Provisioning.ControlPlane.Handlers.BillingAdminRole;
using Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;
using Sprk.Provisioning.ControlPlane.Handlers.GuestExternalFlag;
using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;
using Sprk.Provisioning.ControlPlane.Models;
using Sprk.Provisioning.ControlPlane.Repositories;
using Xunit;
using F = Sprk.Provisioning.ControlPlane.Tests.Handlers.BillingAdminRole.FakeBillingAdminRoleDataverse;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers.BillingAdminRole;

public sealed class H11cBillingAdminRoleHandlerTests
{
    private const string RunId = "run-h11c";
    private const string CustomerId = "cust-h11c";
    private const string StampTenant = "11111111-2222-3333-4444-555555555555";
    private const string SubscriptionId = "sub-h11c";
    private const string ResourceGroup = "rg-h11c";
    private const string AppService = "app-h11c";
    private const string EnvUrl = "https://h11c.crm.dynamics.com";
    private const string BffAppRegId = "66666666-7777-8888-9999-000000000000";

    private static readonly string RequiredSha = BffRequiredAncestorsConfig.Embedded.Ancestors[BffRequiredAncestorsConfig.PlacementJobName];
    private static readonly BillingAdminRoleGrants Grants = BillingAdminRoleGrants.Embedded;

    // ------------------------------------------------------------------ the happy path and idempotency

    [Fact]
    public async Task AFreshStamp_GetsTheScriptsPlannedChanges_ReadBack_AndCompletes()
    {
        var h = Harness.Create();

        var result = await h.RunAsync();

        result.Should().BeOfType<HandlerResult.Success>();
        var run = h.Repo.LastWrittenRun!;
        run.CompletedPhases.Should().ContainSingle(p => p.Phase == HandlerIds.H11c && p.IdempotencyKey == $"billing-admin-role-{CustomerId}");
        run.GateStates[BillingAdminRoleGates.BillingAdminRole].Status.Should().Be(GateState.Verified);

        // Step 3: the Read at Global is lowered to Deep (EB-D-162), every admin and Procedure grant at its exact depth.
        foreach (var admin in Grants.AdminTables)
        {
            foreach (var (verb, depth) in Grants.AdminVerbs)
            {
                h.Dataverse.DepthOf(h.Dataverse.BillingRoleId, $"prv{verb}{admin.SchemaName}").Should().Be(depth);
            }
            h.Dataverse.DepthOf(h.Dataverse.BillingRoleId, $"prvDelete{admin.SchemaName}").Should().Be("(none)");
        }
        foreach (var g in Grants.ProcedureGrants)
        {
            h.Dataverse.DepthOf(h.Dataverse.BillingRoleId, $"prv{g.Verb}{g.Table}").Should().Be(g.Depth);
        }
        // ISS-084: the rate card tables get the Create markers and nothing else.
        foreach (var schema in new[] { "sprk_ratecard", "sprk_ratecardrate", "sprk_Timekeeper" })
        {
            foreach (var verb in BillingAdminRoleGrants.Verbs)
            {
                h.Dataverse.DepthOf(h.Dataverse.BillingRoleId, $"prv{verb}{schema}").Should().Be(verb == "Create" ? "Basic" : "(none)");
            }
        }
        // Step 4: Core and Basic User lose the Read on sprk_ruleset; nothing else of theirs changes.
        h.Dataverse.DepthOf(h.Dataverse.CoreRoleId, "prvReadsprk_ruleset").Should().Be("(none)");
        h.Dataverse.DepthOf(h.Dataverse.BasicRoleId, "prvReadsprk_ruleset").Should().Be("(none)");
        h.Dataverse.DepthOf(h.Dataverse.CoreRoleId, "prvReadAccount").Should().Be("Global");
        // Step 4b: O-6.
        h.Dataverse.DepthOf(h.Dataverse.CoreRoleId, "prvReadsprk_procedure").Should().Be("Global");
        h.Dataverse.DepthOf(h.Dataverse.CoreRoleId, "prvReadsprk_procedureversion").Should().Be("Global");
        h.Dataverse.DepthOf(h.Dataverse.CoreRoleId, "prvReadsprk_procedureassignment").Should().Be("(none)");

        // 1 lowering + adds at Basic, Deep, Global + 2 strips + 1 O-6 add.
        h.Dataverse.Writes.Should().HaveCount(7);
        h.Settings.Reads.Should().Be(1);
        h.Store.Calls.Should().Be(1);
    }

    [Fact]
    public async Task ASecondPass_OnTheSameStamp_MakesNoWrite_AndCompletes()
    {
        var h = Harness.Create();
        (await h.RunAsync()).Should().BeOfType<HandlerResult.Success>();
        var writesAfterFirst = h.Dataverse.Writes.Count;

        // A new run (no CompletedPhase) re-reads every role and owes nothing.
        var second = h.WithFreshRun();
        var result = await second.RunAsync();

        result.Should().BeOfType<HandlerResult.Success>();
        h.Dataverse.Writes.Should().HaveCount(writesAfterFirst, "every write is read-compare-write");
        JsonSerializer.Serialize(second.Repo.LastWrittenRun!.GateStates[BillingAdminRoleGates.BillingAdminRole].Evidence)
            .Should().Contain("\"writes\":0");
    }

    [Fact]
    public async Task ACompletedPhaseWithTheKey_ShortCircuits_WithNoCall()
    {
        var h = Harness.Create();
        h.Run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = HandlerIds.H11c,
            IdempotencyKey = $"billing-admin-role-{CustomerId}",
            CompletedAt = DateTimeOffset.UtcNow,
            JobId = RunId,
        });

        (await h.RunAsync()).Should().BeOfType<HandlerResult.Success>();

        h.Dataverse.Calls.Should().Be(0);
        h.Repo.LastWrittenRun.Should().BeNull();
    }

    // ------------------------------------------------------------------ skips

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public async Task EbillingNotDeployed_Skips_WithNoCallOfAnyKind(bool? deployed)
    {
        var h = Harness.Create();
        h.Run.InterStepState.EbillingDeployed = deployed;

        var result = await h.RunAsync();

        result.Should().BeOfType<HandlerResult.Success>();
        h.Dataverse.Calls.Should().Be(0);
        h.Store.Calls.Should().Be(0);
        h.Settings.Reads.Should().Be(0);
        h.Repo.LastWrittenRun!.CompletedPhases.Should().ContainSingle(p => p.Phase == HandlerIds.H11c);
        var gate = h.Repo.LastWrittenRun.GateStates[BillingAdminRoleGates.BillingAdminRole];
        var evidence = JsonSerializer.Serialize(gate.Evidence);
        evidence.Should().Contain("\"skipped\":true").And.Contain($"\"outcome\":\"{H11cBillingAdminRoleHandler.SkippedNoEbillingOutcome}\"");
        H11cBillingAdminRoleHandler.SkippedNoEbillingOutcome.Should().Be("skipped: eBilling not deployed");
        gate.Status.Should().Be(GateState.Cleared, "a skip is never Verified: it must not read as a pass (review H7)");
        h.Repo.LastWrittenRun.Status.Should().NotBe(RunStatus.WaitingOnGate, "the skip does not block the run");
    }

    [Fact]
    public async Task Model2_Skips_WithNoCallOfAnyKind()
    {
        var h = Harness.Create();
        h.Run.TenancyModel = "Model2";

        (await h.RunAsync()).Should().BeOfType<HandlerResult.Success>();

        h.Dataverse.Calls.Should().Be(0);
        h.Store.Calls.Should().Be(0);
        h.Settings.Reads.Should().Be(0);
        h.Repo.LastWrittenRun!.CompletedPhases.Should().ContainSingle(p => p.Phase == HandlerIds.H11c);
        var gate = h.Repo.LastWrittenRun.GateStates[BillingAdminRoleGates.BillingAdminRole];
        gate.Status.Should().Be(GateState.Cleared);
        JsonSerializer.Serialize(gate.Evidence).Should().Contain("\"outcome\":\"skipped: Model 2\"");
    }

    [Fact]
    public async Task AnEmbeddedFileThatThrowsAnythingWhenLoaded_IsARecordedFailure_NeverAnEscape()
    {
        var h = Harness.Create();
        h.LoadGrants = () => throw new ArgumentException("The value cannot be an empty string or composed entirely of whitespace.");

        var failure = await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.GrantsFileInvalid);

        failure.Diagnostic.Should().Contain("ArgumentException");
        h.Dataverse.Calls.Should().Be(0);
    }

    [Fact]
    public async Task ARequiredAncestorsFileThatThrows_IsARecordedFailure()
    {
        var h = Harness.Create();
        h.LoadAncestors = () => throw new FormatException("bad file");

        await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.GrantsFileInvalid);
        h.Dataverse.Calls.Should().Be(0);
    }

    [Fact]
    public async Task MissingUpstreamState_Refuses_BeforeAnyCall()
    {
        var h = Harness.Create();
        h.Run.InterStepState.AppServiceName = null;

        await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.MissingUpstreamState);
        h.Dataverse.Calls.Should().Be(0);
    }

    // ------------------------------------------------------------------ the role is never created

    [Fact]
    public async Task AMissingRole_Refuses_WithTheImportRemedy_AndWritesNothing()
    {
        var h = Harness.Create();
        h.Dataverse.Roles.Remove(h.Dataverse.BillingRoleId);
        foreach (var copy in h.Dataverse.Roles.Values.Where(r => r.ParentRootRoleId == h.Dataverse.BillingRoleId).ToList())
        {
            h.Dataverse.Roles.Remove(copy.Id);
        }

        var failure = await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.RoleMissing);

        failure.Diagnostic.Should().Contain("SpaarkeMaster");
        h.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ARoleOfThatNameWithAnotherId_Refuses_AsAMismatch()
    {
        var h = Harness.Create();
        var other = h.Dataverse.AddRoot(Guid.NewGuid(), Grants.RoleName);
        h.Dataverse.Roles.Remove(h.Dataverse.BillingRoleId);
        _ = other;

        var failure = await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.RoleMismatch);

        failure.Diagnostic.Should().Contain("SpaarkeMaster");
        h.Dataverse.Writes.Should().BeEmpty();
    }

    // ------------------------------------------------------------------ check 4: placement automation is on

    public static TheoryData<string> AncestryBreaks() => new()
    {
        "source-sha-blank", "source-sha-short", "source-sha-not-hex", "map-null", "entry-missing", "wrong-sha", "not-ancestor",
    };

    [Theory]
    [MemberData(nameof(AncestryBreaks))]
    public async Task TheDeployedBuildNotProvenToContain3786_StopsAtTheAncestryGate_AndWritesNothing(string breakage)
    {
        var h = Harness.Create();
        var state = h.Run.InterStepState;
        switch (breakage)
        {
            case "source-sha-blank": state.BffSourceSha = " "; break;
            case "source-sha-short": state.BffSourceSha = "e92d589816"; break;
            case "source-sha-not-hex": state.BffSourceSha = new string('g', 40); break;
            case "map-null": state.BffRequiredAncestors = null; break;
            case "entry-missing": state.BffRequiredAncestors = new Dictionary<string, BffRequiredAncestor>(); break;
            case "wrong-sha": state.BffRequiredAncestors![BffRequiredAncestorsConfig.PlacementJobName] = new BffRequiredAncestor(new string('a', 40), true); break;
            case "not-ancestor": state.BffRequiredAncestors![BffRequiredAncestorsConfig.PlacementJobName] = new BffRequiredAncestor(RequiredSha, false); break;
        }

        var result = await h.RunAsync();

        result.Should().BeOfType<HandlerResult.Success>("a gate is not a failure");
        var run = h.Repo.LastWrittenRun!;
        run.Status.Should().Be(RunStatus.WaitingOnGate);
        run.GateStates[BillingAdminRoleGates.BffPlacementJobAncestry].Status.Should().Be(GateState.Pending);
        run.CompletedPhases.Should().NotContain(p => p.Phase == HandlerIds.H11c);
        h.Dataverse.Writes.Should().BeEmpty();
        h.Settings.Reads.Should().Be(0, "the ancestry gate stops before the setting is read");
    }

    [Fact]
    public async Task AnUpperCaseFullSourceSha_PassesTheAncestryCheck()
    {
        var h = Harness.Create();
        h.Run.InterStepState.BffSourceSha = new string('B', 40);

        (await h.RunAsync()).Should().BeOfType<HandlerResult.Success>();
        h.Repo.LastWrittenRun!.CompletedPhases.Should().Contain(p => p.Phase == HandlerIds.H11c);
    }

    [Fact]
    public async Task AdvancingTheAncestryGate_WithTheMapUnchanged_GatesAgain_AndTheRemedyIsANewRun()
    {
        var h = Harness.Create();
        h.Run.InterStepState.BffRequiredAncestors = null;   // a build published before P3
        (await h.RunAsync()).Should().BeOfType<HandlerResult.Success>();
        h.Repo.LastWrittenRun!.Status.Should().Be(RunStatus.WaitingOnGate);

        // The operator advances the gate (H11c runs again) without a new run: H9 does not re-run, the map is unchanged.
        (await h.RunAsync()).Should().BeOfType<HandlerResult.Success>();

        var run = h.Repo.LastWrittenRun!;
        run.Status.Should().Be(RunStatus.WaitingOnGate);
        run.GateStates[BillingAdminRoleGates.BffPlacementJobAncestry].Status.Should().Be(GateState.Pending);
        run.CompletedPhases.Should().NotContain(p => p.Phase == HandlerIds.H11c);
        h.Dataverse.Writes.Should().BeEmpty();
        var remedy = BillingAdminRoleGates.BffPlacementJobAncestryRemedy;
        remedy.Should().Contain("Cancel this run").And.Contain("new (upgrade) run").And.Contain("#3786");
        remedy.Should().NotContain("re-run H9", "nothing re-runs a completed H9 inside a run (review D5)");
        JsonSerializer.Serialize(run.GateStates[BillingAdminRoleGates.BffPlacementJobAncestry].Evidence).Should().Contain("Cancel this run");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    [InlineData("yes")]
    public async Task ThePlacementWritesSettingNotOn_StopsAtTheSwitchGate_AndWritesNothing(string? value)
    {
        var h = Harness.Create();
        h.Settings.Production.Remove(ExternalAccessSwitches.FlaggedUserPlacementWrites);
        if (value is not null)
        {
            h.Settings.Production[ExternalAccessSwitches.FlaggedUserPlacementWrites] = value;
        }

        (await h.RunAsync()).Should().BeOfType<HandlerResult.Success>();

        var run = h.Repo.LastWrittenRun!;
        run.Status.Should().Be(RunStatus.WaitingOnGate);
        run.GateStates[BillingAdminRoleGates.PlacementSwitchOff].Status.Should().Be(GateState.Pending);
        h.Dataverse.Writes.Should().BeEmpty();
        h.Settings.LastNames.Should().Equal(ExternalAccessSwitches.FlaggedUserPlacementWrites);
    }

    [Fact]
    public async Task AGateWhoseConditionNowHolds_IsVerified_OnTheReRun()
    {
        var h = Harness.Create();
        h.Settings.Production[ExternalAccessSwitches.FlaggedUserPlacementWrites] = "false";
        await h.RunAsync();
        h.Repo.LastWrittenRun!.GateStates[BillingAdminRoleGates.PlacementSwitchOff].Status.Should().Be(GateState.Pending);

        h.Settings.Production[ExternalAccessSwitches.FlaggedUserPlacementWrites] = "true";
        (await h.RunAsync()).Should().BeOfType<HandlerResult.Success>();

        h.Repo.LastWrittenRun!.GateStates[BillingAdminRoleGates.PlacementSwitchOff].Status.Should().Be(GateState.Verified);
        h.Repo.LastWrittenRun.CompletedPhases.Should().Contain(p => p.Phase == HandlerIds.H11c);
    }

    [Fact]
    public async Task ASettingsReadFailure_Refuses()
    {
        var h = Harness.Create();
        h.Settings.ReadFailure = "ARM 403";

        await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.SettingsReadFailed);
        h.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ASettingsReadWithNoProductionSlot_Refuses()
    {
        var h = Harness.Create();
        h.Settings.OmitProduction = true;

        await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.SettingsReadFailed);
        h.Dataverse.Writes.Should().BeEmpty();
    }

    // ------------------------------------------------------------------ check 1: the External Collaborators default team

    [Fact]
    public async Task Check1_TheDefaultTeamHoldsCoreUser_Refuses()
    {
        var h = Harness.Create();
        h.Dataverse.AssignToTeam(h.Dataverse.ExternalDefaultTeam, h.Dataverse.CoreRoleId);

        await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.ExternalCollaboratorsTeamRole);
        h.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Check1_TheDefaultTeamHoldsARoleReadingStoredFiles_Refuses()
    {
        var h = Harness.Create();
        var risky = h.Dataverse.AddRoot(Guid.NewGuid(), "Document Reader");
        h.Dataverse.Grant(risky, "prvReadsprk_storedfile", "Basic");
        h.Dataverse.AssignToTeam(h.Dataverse.ExternalDefaultTeam, risky);

        await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.ExternalCollaboratorsTeamRole);
        h.Dataverse.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("prvReadsprk_storedfile")]
    [InlineData("prvReadsprk_procedure")]
    public async Task Check1_TheExternalCollaboratorRoleHoldingACoveredPrivilege_Refuses_EvenOnNoTeam(string privilege)
    {
        // Must fire (review H5): the role the placement job assigns to every flagged user, though no team holds it.
        var h = Harness.Create();
        h.Dataverse.Grant(h.Dataverse.ExternalCollaboratorRoleId, privilege, "Basic");

        var failure = await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.ExternalCollaboratorsTeamRole);

        failure.Diagnostic.Should().Contain(F.ExternalCollaborator).And.Contain(privilege);
        h.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Check1_TheExternalCollaboratorRoleHoldingOnlyHarmlessPrivileges_Passes()
    {
        // Must not fire (review H5): the fresh stamp's role holds prvReadAccount only.
        var h = Harness.Create();
        h.Dataverse.DepthOf(h.Dataverse.ExternalCollaboratorRoleId, "prvReadAccount").Should().Be("Basic");

        (await h.RunAsync()).Should().BeOfType<HandlerResult.Success>();
        h.Repo.LastWrittenRun!.CompletedPhases.Should().Contain(p => p.Phase == HandlerIds.H11c);
    }

    [Fact]
    public async Task Check1_NoExternalCollaboratorRole_Refuses()
    {
        var h = Harness.Create();
        foreach (var role in h.Dataverse.Roles.Values.Where(r => r.Name == F.ExternalCollaborator).ToList())
        {
            h.Dataverse.Roles.Remove(role.Id);
        }

        await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.ExternalCollaboratorsUnit);
        h.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Check1_NoExternalCollaboratorsUnit_Refuses()
    {
        var h = Harness.Create();
        h.Dataverse.BusinessUnits.RemoveAll(b => b.Id == h.Dataverse.ExternalBu);

        await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.ExternalCollaboratorsUnit);
        h.Dataverse.Writes.Should().BeEmpty();
    }

    // (Must-not-fire for check 1: the fresh stamp's default team holds no role — the state the real placement job needs,
    // ExternalCollaboratorPlacement refuses a default team holding one — and the happy path completes.)

    // ------------------------------------------------------------------ check 2: Entra group teams

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Check2_AGroupTeamHoldingTheBillingRole_Refuses(int teamType)
    {
        var h = Harness.Create();
        var team = h.Dataverse.AddTeam("Finance (Entra)", teamType);
        h.Dataverse.AssignToTeam(team, h.Dataverse.BillingRoleId);

        await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.GroupTeamHoldsGrantedRole);
        h.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Check2_AGroupTeamHoldingAHarmlesslyNamedRoleWithACoveredPrivilege_Refuses()
    {
        var h = Harness.Create();
        var role = h.Dataverse.AddRoot(Guid.NewGuid(), "Readers");
        h.Dataverse.Grant(role, "prvReadsprk_procedureversion", "Local");
        var team = h.Dataverse.AddTeam("Readers (Entra)", 3);
        h.Dataverse.AssignToTeam(team, role);

        var failure = await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.GroupTeamHoldsGrantedRole);

        failure.Diagnostic.Should().Contain("prvReadsprk_procedureversion");
        h.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Check2_ATeamWhoseTypeDidNotRead_Refuses_NeverFilteredOut()
    {
        var h = Harness.Create();
        h.Dataverse.AddTeam("Unknown (Entra)", -1);

        await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.GroupTeamHoldsGrantedRole);
        h.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Check2_AGroupTeamHoldingAHarmlessRole_Passes()
    {
        var h = Harness.Create();
        var team = h.Dataverse.AddTeam("Readers (Entra)", 2);
        h.Dataverse.AssignToTeam(team, h.Dataverse.ExternalCollaboratorRoleId);

        (await h.RunAsync()).Should().BeOfType<HandlerResult.Success>();
        h.Repo.LastWrittenRun!.CompletedPhases.Should().Contain(p => p.Phase == HandlerIds.H11c);
    }

    // ------------------------------------------------------------------ check 3: the flagged-user walk

    [Theory]
    [InlineData("direct")]
    [InlineData("team")]
    [InlineData("unit-default-team")]
    public async Task Check3_AFlaggedUserReachingAProcedurePrivilege_Refuses_AndNamesNoUser(string path)
    {
        var h = Harness.Create();
        var risky = h.Dataverse.AddRoot(Guid.NewGuid(), "Matter Reader");
        h.Dataverse.Grant(risky, "prvReadsprk_procedure", "Local");
        var user = Guid.NewGuid();
        Guid? unit = null;
        switch (path)
        {
            case "direct":
                h.Dataverse.UserRoles[user] = [risky];
                break;
            case "team":
                var team = h.Dataverse.AddTeam("Matter team", 0);
                h.Dataverse.AssignToTeam(team, risky);
                h.Dataverse.UserTeams[user] = [team];
                break;
            case "unit-default-team":
                var bu = Guid.NewGuid();
                h.Dataverse.BusinessUnits.Add(new SecureSetupBusinessUnit(bu, "Customer unit", h.Dataverse.RootBu));
                var defaultTeam = h.Dataverse.AddTeam("Customer unit", 0, bu, isDefault: true);
                h.Dataverse.AssignToTeam(defaultTeam, risky);
                unit = bu;
                break;
        }
        h.Store.Flagged.Add(new FlaggedExternalSystemUser(user, unit));

        var failure = await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.FlaggedUserPlacement);

        failure.Diagnostic.Should().NotContain(user.ToString("D"), "users are named by count only (D15)");
        JsonSerializer.Serialize(h.Repo.LastWrittenRun!.GateStates).Should().NotContain(user.ToString("D"));
        h.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Check3_AFlaggedUserHoldingCoreUser_BeforeCoreUserHoldsAnyProcedurePrivilege_Refuses()
    {
        // The name branch: on a fresh stamp Core User holds nothing on the Procedure tables yet (O-6 has not run), but it
        // is a role H11c grants Procedure Reads to, so a flagged user holding it refuses (T1).
        var h = Harness.Create();
        h.Dataverse.DepthOf(h.Dataverse.CoreRoleId, "prvReadsprk_procedure").Should().Be("(none)");
        var user = Guid.NewGuid();
        h.Dataverse.UserRoles[user] = [h.Dataverse.CoreRoleId];
        h.Store.Flagged.Add(new FlaggedExternalSystemUser(user, null));

        var failure = await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.FlaggedUserPlacement);

        failure.Diagnostic.Should().Contain(F.CoreUser);
        h.Dataverse.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("core")]
    [InlineData("billing")]
    public async Task Check3_AFlaggedUserHoldingARenamedCopyOfAGrantedRole_Refuses_ByRootRoleId(string which)
    {
        // H4: matched by (ParentRootRoleId ?? Id) as well as by name.
        var h = Harness.Create();
        var root = which == "core" ? h.Dataverse.CoreRoleId : h.Dataverse.BillingRoleId;
        var copy = Guid.NewGuid();
        h.Dataverse.Roles[copy] = new SecureSetupRole(copy, "Renamed copy", h.Dataverse.ExternalBu, root, null);
        h.Dataverse.Held[copy] = [];
        var user = Guid.NewGuid();
        h.Dataverse.UserRoles[user] = [copy];
        h.Store.Flagged.Add(new FlaggedExternalSystemUser(user, null));

        var failure = await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.FlaggedUserPlacement);

        failure.Diagnostic.Should().Contain("Renamed copy");
        h.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Check3_AFlaggedUserWithOnlyHarmlessRoles_Passes()
    {
        var h = Harness.Create();
        var user = Guid.NewGuid();
        h.Dataverse.UserRoles[user] = [h.Dataverse.ExternalCollaboratorRoleId];
        h.Store.Flagged.Add(new FlaggedExternalSystemUser(user, h.Dataverse.ExternalBu));

        (await h.RunAsync()).Should().BeOfType<HandlerResult.Success>();
        h.Repo.LastWrittenRun!.CompletedPhases.Should().Contain(p => p.Phase == HandlerIds.H11c);
    }

    [Fact]
    public async Task Check3_TheFlaggedUserListFails_Refuses_AndWritesNothing()
    {
        var h = Harness.Create();
        h.Store.Failure = "HTTP 500";

        await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.FlaggedUserReadFailed);
        h.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Check3_ARoleReadDuringTheWalkFails_Refuses_AndWritesNothing()
    {
        var h = Harness.Create();
        h.Store.Flagged.Add(new FlaggedExternalSystemUser(Guid.NewGuid(), null));
        h.Dataverse.FailOn = nameof(IBillingAdminRoleDataverse.ListUserRolesAsync);

        await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.FlaggedUserReadFailed);
        h.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Check3_ATransportFaultWhoseTextNamesTheUser_Refuses_WithoutTheUserId()
    {
        var h = Harness.Create();
        var user = Guid.NewGuid();
        h.Store.Flagged.Add(new FlaggedExternalSystemUser(user, null));
        h.Dataverse.FailOn = nameof(IBillingAdminRoleDataverse.ListUserRolesAsync);
        h.Dataverse.FailMessage = $"GET /api/data/v9.2/systemusers({user:D})/systemuserroles_association failed: HttpRequestException: reset";

        var failure = await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.FlaggedUserReadFailed);

        failure.Diagnostic.Should().NotContain(user.ToString("D"), "users are named by count only (D15)");
        h.Repo.LastWrittenRun!.ErrorDetail.Should().NotContain(user.ToString("D"));
        JsonSerializer.Serialize(h.Repo.LastWrittenRun.GateStates).Should().NotContain(user.ToString("D"));
        failure.Diagnostic.Should().Contain("Other");
    }

    // ------------------------------------------------------------------ Core User pre-check, step 3

    [Fact]
    public async Task CoreUserHoldingAProcedureWrite_Refuses_BeforeAnyWrite()
    {
        var h = Harness.Create();
        h.Dataverse.Grant(h.Dataverse.CoreRoleId, "prvWritesprk_procedure", "Basic");

        await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.CoreUserForbiddenPrivilege);
        h.Dataverse.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("prvDeletesprk_ruleset")]
    [InlineData("prvWritesprk_ratecard")]
    [InlineData("prvAppendsprk_ratecardrate")]
    [InlineData("prvWritesprk_Timekeeper")]
    public async Task TheBillingRoleHoldingAForbiddenVerb_Refuses_BeforeAnyWrite(string privilege)
    {
        var h = Harness.Create();
        h.Dataverse.Grant(h.Dataverse.BillingRoleId, privilege, "Basic");

        await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.BillingRoleForbiddenPrivilege);
        h.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task TheBillingRoleHoldingAnExtraPrivilege_Refuses_ButAPlatformDefaultDoesNot()
    {
        var extra = Harness.Create();
        extra.Dataverse.Grant(extra.Dataverse.BillingRoleId, "prvReadAccount", "Basic");
        await extra.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.BillingRoleExtraPrivilege);
        extra.Dataverse.Writes.Should().BeEmpty();

        var platform = Harness.Create();
        platform.Dataverse.Grant(platform.Dataverse.BillingRoleId, "prvReadPluginAssembly", "Global");
        platform.Dataverse.Grant(platform.Dataverse.BillingRoleId, "prvReadSharePointData", "Global");
        (await platform.RunAsync()).Should().BeOfType<HandlerResult.Success>();
        platform.Repo.LastWrittenRun!.CompletedPhases.Should().Contain(p => p.Phase == HandlerIds.H11c);
    }

    [Fact]
    public async Task TheBillingRoleHoldingAMarkerDeeper_Refuses_AsAnOverGrant()
    {
        var h = Harness.Create();
        h.Dataverse.Grant(h.Dataverse.BillingRoleId, "prvCreatesprk_ruleset", "Global");

        await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.BillingRoleOverGrant);
        h.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task AnAddThatDoesNotTake_FailsTheReadBack()
    {
        var h = Harness.Create();
        h.Dataverse.Held[h.Dataverse.BillingRoleId].Clear();   // nothing to lower: the first write is the add
        h.Dataverse.IgnoreWritesFor.Add(h.Dataverse.BillingRoleId);

        await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.ReadbackMismatch);
    }

    [Fact]
    public async Task ACopyThatDoesNotFollow_IsReportedAtTheEnd_AfterTheOtherSteps()
    {
        var h = Harness.Create();
        var copy = h.Dataverse.Roles.Values.Single(r => r.ParentRootRoleId == h.Dataverse.BillingRoleId && r.Id != r.ParentRootRoleId);
        h.Dataverse.StaleCopies.Add(copy.Id);

        await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.CopyDivergence);

        h.Dataverse.DepthOf(h.Dataverse.CoreRoleId, "prvReadsprk_procedure").Should().Be("Global", "steps 4 and 4b still ran");
    }

    [Theory]
    [InlineData("root")]
    [InlineData("copy")]
    public async Task ATeamHoldingTheRoleOrACopy_Refuses_BeforeAnyWrite(string which)
    {
        // Review K6/H6: a read-only refusal, so it stops the step before step 3's first write.
        var h = Harness.Create();
        var team = h.Dataverse.AddTeam("Billing owners", 0);
        var roleId = which == "root"
            ? h.Dataverse.BillingRoleId
            : h.Dataverse.Roles.Values.Single(r => r.ParentRootRoleId == h.Dataverse.BillingRoleId && r.Id != r.ParentRootRoleId).Id;
        h.Dataverse.AssignToTeam(team, roleId);

        var failure = await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.TeamHolder);

        failure.Diagnostic.Should().Contain("Nothing was written");
        h.Dataverse.Writes.Should().BeEmpty();
    }

    // ------------------------------------------------------------------ step 4 (D-185)

    [Theory]
    [InlineData(F.CoreUser, "prvWritesprk_ruleset", "Basic")]
    [InlineData(F.CoreUser, "prvReadsprk_ruleset", "Global")]
    [InlineData(F.BasicUser, "prvAppendsprk_ruleset", "Basic")]
    public async Task AStripRoleHoldingSomethingElseOnRuleSet_Refuses_BeforeAnyWrite(string roleName, string privilege, string depth)
    {
        // Review K6/H6: step 4's refusal is read-only, so it now stops the step before step 3's first write.
        var h = Harness.Create();
        h.Dataverse.Grant(roleName == F.CoreUser ? h.Dataverse.CoreRoleId : h.Dataverse.BasicRoleId, privilege, depth);

        var failure = await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.RulesetUnexpectedPrivilege);

        failure.Diagnostic.Should().Contain(roleName);
        h.Dataverse.Writes.Should().BeEmpty();
    }

    // ------------------------------------------------------------------ step 4b (O-6) read-back

    [Fact]
    public async Task AnO6AddThatDoesNotTake_FailsTheReadBack()
    {
        var h = Harness.Create();
        h.Dataverse.IgnoreWritesFor.Add(h.Dataverse.CoreRoleId);
        h.Dataverse.Held[h.Dataverse.CoreRoleId].Remove(h.Dataverse.PrivilegeIds["prvReadsprk_ruleset"]);   // step 4 owes nothing

        var failure = await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.ReadbackMismatch);
        failure.Diagnostic.Should().Contain(F.CoreUser);
    }

    [Fact]
    public async Task AnO6AddThatChangesSomethingElse_FailsTheReadBack()
    {
        var h = Harness.Create();
        h.Dataverse.AfterAdd = roleId =>
        {
            if (roleId == h.Dataverse.CoreRoleId)
            {
                h.Dataverse.Held[roleId][h.Dataverse.PrivilegeIds["prvReadAccount"]] = "Basic";   // a depth changed beside the add
            }
        };

        var failure = await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.ReadbackMismatch);
        failure.Diagnostic.Should().Contain("beyond the O-6 Reads");
    }

    // ------------------------------------------------------------------ step 6 (verify)

    [Fact]
    public async Task AnotherSpaarkeRoleHoldingARuleSetPrivilege_FailsVerify()
    {
        var h = Harness.Create();
        var other = h.Dataverse.AddRoot(Guid.NewGuid(), "Spaarke Matter Manager");
        h.Dataverse.Grant(other, "prvAppendTosprk_ruleset", "Basic");

        var failure = await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.VerifyFailed);
        failure.Diagnostic.Should().Contain("Spaarke Matter Manager");
    }

    [Fact]
    public async Task ANonSpaarkeRoleHoldingARuleSetPrivilege_PassesVerify()
    {
        var h = Harness.Create();
        var admin = h.Dataverse.AddRoot(Guid.NewGuid(), "System Administrator");
        h.Dataverse.Grant(admin, "prvReadsprk_ruleset", "Global");

        (await h.RunAsync()).Should().BeOfType<HandlerResult.Success>();
        h.Repo.LastWrittenRun!.CompletedPhases.Should().Contain(p => p.Phase == HandlerIds.H11c);
    }

    // ------------------------------------------------------------------ step 0 and faults

    [Fact]
    public async Task AnAdminPrivilegeNamedInAnotherCasing_Refuses_AsAMetadataMismatch()
    {
        var h = Harness.Create();
        h.Dataverse.AddTable("sprk_policy", "sprk_policy");   // prvWritesprk_policy, not prvWritesprk_Policy

        await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.MetadataMismatch);
        h.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ARateCardPrivilegeNamedInAnotherCasing_Refuses_AsAMetadataMismatch()
    {
        var h = Harness.Create();
        h.Dataverse.AddTable("sprk_timekeeper", "sprk_timekeeper");   // prvCreatesprk_timekeeper, not prvCreatesprk_Timekeeper

        await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.MetadataMismatch);
        h.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task AMissingTable_Refuses_AsAMetadataMismatch()
    {
        var h = Harness.Create();
        h.Dataverse.Tables["sprk_procedureversion"] = null;

        await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.MetadataMismatch);
    }

    [Fact]
    public async Task TwoRootBusinessUnits_Refuse()
    {
        var h = Harness.Create();
        h.Dataverse.BusinessUnits.Add(new SecureSetupBusinessUnit(Guid.NewGuid(), "second-root", null));

        await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.RootBusinessUnit);
    }

    [Fact]
    public async Task AReadFailure_Refuses_WithNoWrite()
    {
        var h = Harness.Create();
        h.Dataverse.FailOn = nameof(IBillingAdminRoleDataverse.GetTableMetadataAsync);

        await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.DataverseReadFailed);
        h.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task AWriteFailure_Refuses_AsAWriteFailure()
    {
        var h = Harness.Create();
        h.Dataverse.FailOn = nameof(IBillingAdminRoleDataverse.RemovePrivilegeAsync);

        await h.ExpectRefusalAsync(BillingAdminRoleRejectionCodes.DataverseWriteFailed);
    }

    // ------------------------------------------------------------------ harness

    private sealed class Harness
    {
        public required F Dataverse { get; init; }
        public required FakeFlaggedStore Store { get; init; }
        public required FakeSettings Settings { get; init; }
        public required ProvisioningRun Run { get; init; }
        public required FakeRepository Repo { get; init; }
        public Func<BillingAdminRoleGrants>? LoadGrants { get; set; }
        public Func<BffRequiredAncestorsConfig>? LoadAncestors { get; set; }

        public static Harness Create()
        {
            var run = BuildRun();
            return new Harness
            {
                Dataverse = F.Fresh(),
                Store = new FakeFlaggedStore(),
                Settings = new FakeSettings(),
                Run = run,
                Repo = new FakeRepository(run),
            };
        }

        public Harness WithFreshRun()
        {
            var run = BuildRun();
            return new Harness { Dataverse = Dataverse, Store = Store, Settings = Settings, Run = run, Repo = new FakeRepository(run) };
        }

        public Task<HandlerResult> RunAsync()
        {
            var handler = new H11cBillingAdminRoleHandler(Repo, Dataverse, Store, Settings, TimeProvider.System,
                NullLogger<H11cBillingAdminRoleHandler>.Instance, new BillingAdminRoleSettleTiming(2, TimeSpan.Zero, 2, TimeSpan.Zero),
                LoadGrants, LoadAncestors);
            return handler.HandleAsync(new HandlerEnvelope
            {
                HandlerId = HandlerIds.H11c,
                RunId = RunId,
                CustomerId = CustomerId,
                ParametersJson = "{}",
                EnqueuedAt = DateTimeOffset.UtcNow,
            }, CancellationToken.None);
        }

        public async Task<HandlerResult.Failure> ExpectRefusalAsync(string code)
        {
            var result = await RunAsync();
            var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
            failure.RejectionCode.Should().Be(code, failure.Diagnostic);
            failure.Class.Should().Be(FailureClass.Resumable);
            Repo.LastWrittenRun!.GateStates.Should().ContainKey($"h11c-{code}");
            Repo.LastWrittenRun.CompletedPhases.Should().NotContain(p => p.Phase == HandlerIds.H11c);
            return failure;
        }
    }

    private static ProvisioningRun BuildRun()
    {
        var run = new ProvisioningRun
        {
            RunId = RunId,
            CustomerId = CustomerId,
            EnvironmentId = "env-guid",
            TenancyModel = "Model1",
            Status = RunStatus.Running,
            Profile = "spaarke-hosted-model2",
        };
        run.Parameters.NonSecret[H11cBillingAdminRoleHandler.TenantIdParameterKey] = StampTenant;
        run.Parameters.NonSecret[H11cBillingAdminRoleHandler.SubscriptionIdParameterKey] = SubscriptionId;
        var state = run.InterStepState;
        state.DataverseEnvUrl = EnvUrl;
        state.BffAppRegId = BffAppRegId;
        state.ResourceGroupName = ResourceGroup;
        state.AppServiceName = AppService;
        state.EbillingDeployed = true;
        state.BffSourceSha = new string('b', 40);
        state.BffRequiredAncestors = new Dictionary<string, BffRequiredAncestor>(StringComparer.Ordinal)
        {
            [BffRequiredAncestorsConfig.PlacementJobName] = new BffRequiredAncestor(RequiredSha, true),
        };
        return run;
    }

    private sealed class FakeRepository(ProvisioningRun run) : IProvisioningRunRepository
    {
        private ProvisioningRun _run = run;
        private string _etag = "etag-0";

        public ProvisioningRun? LastWrittenRun { get; private set; }

        public Task<ProvisioningRunReadResult?> ReadRunAsync(string customerId, string runId, CancellationToken ct)
            => Task.FromResult<ProvisioningRunReadResult?>(new ProvisioningRunReadResult(_run, _etag));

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

    private sealed class FakeFlaggedStore : IGuestSystemUserStore
    {
        public List<FlaggedExternalSystemUser> Flagged { get; } = [];
        public string? Failure { get; set; }
        public int Calls { get; private set; }

        public Task<FlaggedExternalSystemUserListOutcome> ListFlaggedExternalSystemUsersAsync(string environmentUrl, string tenantId, CancellationToken ct)
        {
            Calls++;
            environmentUrl.Should().Be(EnvUrl);
            tenantId.Should().Be(StampTenant);
            return Task.FromResult<FlaggedExternalSystemUserListOutcome>(Failure is { } f
                ? new FlaggedExternalSystemUserListOutcome.Failure(f)
                : new FlaggedExternalSystemUserListOutcome.Listed(Flagged.ToList()));
        }

        public Task<GuestSystemUserListOutcome> ListGuestSystemUsersAsync(string environmentUrl, string tenantId, CancellationToken ct)
            => throw new InvalidOperationException("H11c does not list guests.");

        public Task<GuestSystemUserLookupOutcome> GetAsync(string environmentUrl, string tenantId, Guid systemUserId, CancellationToken ct)
            => throw new InvalidOperationException("H11c does not look up guests.");

        public Task<GuestSystemUserLookupOutcome> FindByAzureObjectIdAsync(string environmentUrl, string tenantId, Guid azureObjectId, CancellationToken ct)
            => throw new InvalidOperationException("H11c does not look up guests.");

        public Task<ExternalFlagWriteOutcome> SetExternalAsync(string environmentUrl, string tenantId, Guid systemUserId, string etag, CancellationToken ct)
            => throw new InvalidOperationException("H11c never writes the flag.");
    }

    private sealed class FakeSettings : IAppServiceSettingsReader
    {
        public Dictionary<string, string> Production { get; } = new(StringComparer.Ordinal)
        {
            [ExternalAccessSwitches.FlaggedUserPlacementWrites] = "true",
        };

        public string? ReadFailure { get; set; }
        public bool OmitProduction { get; set; }
        public int Reads { get; private set; }
        public IReadOnlyList<string> LastNames { get; private set; } = [];

        public Task<AppServiceSettingsReadResult> ReadAsync(AppServiceSettingsReadRequest request, CancellationToken ct)
        {
            Reads++;
            request.SubscriptionId.Should().Be(SubscriptionId);
            request.ResourceGroupName.Should().Be(ResourceGroup);
            request.AppServiceName.Should().Be(AppService);
            LastNames = request.Names!.ToList();
            if (ReadFailure is { } failure)
            {
                return Task.FromResult<AppServiceSettingsReadResult>(new AppServiceSettingsReadResult.Failure(failure));
            }
            var slots = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal)
            {
                ["staging"] = new Dictionary<string, string>(StringComparer.Ordinal),
            };
            if (!OmitProduction)
            {
                slots[ArmAppServiceSettingsWriter.ProductionSlotName] = Production
                    .Where(kv => request.Names!.Contains(kv.Key))
                    .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            }
            return Task.FromResult<AppServiceSettingsReadResult>(new AppServiceSettingsReadResult.Read(slots));
        }
    }
}
