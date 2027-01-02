// -----------------------------------------------------------------------------
// H7bSecureRecordSetupHandlerTests.cs
//
// T256 (H7b) — the handler around the procedure: upstream guards, Level-3 idempotency, the dry run, the §4C mapping
// (Resumable vs QuarantineRequired), Dataverse fault codes and the Cosmos state it writes. The environment is the
// in-memory FakeSecureRecordSetupDataverse; the run row a hand-written repository fake (no Moq for the seam, ADR-038).
// -----------------------------------------------------------------------------

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Enqueue;
using Sprk.Provisioning.ControlPlane.Handlers;
using Sprk.Provisioning.ControlPlane.Handlers.Credentials;
using Sprk.Provisioning.ControlPlane.Handlers.EnvVarValues;
using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;
using Sprk.Provisioning.ControlPlane.Models;
using Sprk.Provisioning.ControlPlane.Repositories;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers.SecureRecordSetup;

public sealed class H7bSecureRecordSetupHandlerTests
{
    private const string CustomerId = "acme";
    private const string RunId = "01j7q3zp-h7b-run";
    private const string TenantId = "00000000-1111-2222-3333-444444444444";
    private const string BffAppRegId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
    private const string EnvUrl = "https://spaarke-acme.crm.dynamics.com/";

    private static readonly SecureRecordOwnerRoleSet Set = SecureRecordOwnerRoleSet.Embedded;

    [Fact]
    public async Task HappyPath_ConfiguresTheEnvironment_RecordsThePhaseAndTheVerifiedGate()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var success = result.Should().BeOfType<HandlerResult.Success>().Subject;
        success.IdempotencyKey.Should().Be(H7bSecureRecordSetupHandler.BuildIdempotencyKey(
            CustomerId, H7bSecureRecordSetupHandler.ComputeSetHash(Set)));
        var run = repo.LastWrittenRun!;
        run.Status.Should().Be(RunStatus.Running);
        run.CompletedPhases.Should().ContainSingle(p => p.Phase == "H7b" && p.IdempotencyKey == success.IdempotencyKey);
        var gate = run.GateStates[H7bSecureRecordSetupHandler.SetupGateId];
        gate.Status.Should().Be(GateState.Verified);
        gate.Evidence!.Value.GetProperty("privilegeCount").GetInt32().Should().Be(Set.Tables.Count);
        gate.Evidence.Value.GetProperty("roleId").GetString().Should().Be(dv.Role(dv.Unit(Set.BusinessUnitName)!.Id, Set.RoleName)!.Id.ToString());
        dv.Writes.Should().NotBeEmpty();
    }

    [Fact]
    public async Task HappyPath_RecordsTheProductContentOwnerTeamAndRole_InTheGateEvidence()
    {
        // S31: the team and role H7b created or verified are in the gate evidence (ids only; no user is named).
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        var repo = new FakeRepository(BuildRun(dv));

        (await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        var evidence = repo.LastWrittenRun!.GateStates[H7bSecureRecordSetupHandler.SetupGateId].Evidence!.Value;
        var owners = evidence.GetProperty("productContentOwners");
        owners.GetProperty("status").GetString().Should().Be("Configured");
        owners.GetProperty("teamId").GetString().Should().Be(
            dv.Team(dv.RootUnitId, FakeSecureRecordSetupDataverse.ProductContentTeamName, isDefault: false)!.Id.ToString());
        owners.GetProperty("roleId").GetString().Should().Be(
            dv.Role(dv.RootUnitId, FakeSecureRecordSetupDataverse.ProductContentRoleName)!.Id.ToString());
        owners.GetProperty("privileges").EnumerateArray().Select(p => p.GetString())
            .Should().BeEquivalentTo("prvReadsprk_ruleset at Basic", "prvReadsprk_StoredFile at Basic");
    }

    [Fact]
    public async Task S23_TheRuntimeRoleGoesToInterStepStateSystemUserId_NotToTheAppRegistrationUser()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        dv.UserRoles.Keys.Should().BeEquivalentTo(new[] { dv.BffAppUser, dv.MiAppUser, dv.WriterAppUser },
            "systemUserId is the managed identity's application user; (T266 S24) ontologyWriterSystemUserId is the writer's; " +
            "(S29) both BFF users hold the Decision Record Reader");
        dv.UserRoles[dv.BffAppUser].Should().BeEquivalentTo(new[] { dv.DecisionReaderRoleId },
            "the app registration's user never gets the ontology role, only the reader");
        dv.UserRoles[dv.MiAppUser].Should().BeEquivalentTo(new[] { dv.OntologyRoleId, dv.DecisionReaderRoleId });
        dv.UserRoles[dv.WriterAppUser].Should().BeEquivalentTo(new[] { dv.WriterOntologyRoleId }, "task 267: its own unit's copy");
    }

    [Fact]
    public async Task AbsentInviteCodeHash_IsRecordedInTheVerifiedGateEvidence_NotFailed()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);   // SpaarkeMaster 1.2.2.0: no sprk_externalinvitecodehash yet
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        var notes = repo.LastWrittenRun!.GateStates[H7bSecureRecordSetupHandler.SetupGateId].Evidence!.Value.GetProperty("notes");
        // #2317: the BFF-only columns and the removed-on marker are recorded the same way while they are absent.
        var recorded = notes.EnumerateArray().Select(n => n.GetString()!).ToArray();
        var absentColumns = new[] { SecureRecordSetupProcedure.InviteCodeHashColumn }
            .Concat(SecureRecordSetupProcedure.BffOnlyColumns)
            .Append(SecureRecordSetupProcedure.AccessRemovedOnColumn)
            .ToArray();
        // S28 records nothing: from SpaarkeMaster 1.3.7.0 all nine message-access columns ship and are required.
        recorded.Should().HaveCount(absentColumns.Length);
        foreach (var column in absentColumns)
        {
            recorded.Should().ContainSingle(n => n.Contains(column) && n.Contains("absent"));
        }
    }

    [Fact]
    public async Task UnsecuredInviteMarker_FailsResumable_WithItsCode()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        dv.SecuredColumns[FakeSecureRecordSetupDataverse.ColumnKey("contact", "sprk_externalinvitedon")] = false;
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.InviteMarkerLockIncomplete);
        failure.Class.Should().Be(FailureClass.Resumable);
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ASecondRun_InANewRunRow_WritesNothingToDataverse()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
        dv.Writes.Clear();

        var result = await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        dv.Writes.Should().BeEmpty("a second apply against a configured environment changes nothing");
    }

    [Fact]
    public async Task SameRun_WithTheCompletedPhase_IsANoOp_WithoutTouchingDataverse()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        var run = BuildRun(dv);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = "H7b",
            IdempotencyKey = H7bSecureRecordSetupHandler.BuildIdempotencyKey(CustomerId, H7bSecureRecordSetupHandler.ComputeSetHash(Set)),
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
    public async Task DryRun_WritesNothing_StopsTheRun_AndRecordsThePlan()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        var run = BuildRun(dv);
        run.Parameters.NonSecret[IntakeParameterCatalog.SecureRecordSetupDryRun] = "true";
        var repo = new FakeRepository(run);

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.DryRunComplete);
        failure.Class.Should().Be(FailureClass.Resumable);
        dv.Writes.Should().BeEmpty();
        dv.Reads.Should().BeGreaterThan(0, "a dry run reads everything");
        var written = repo.LastWrittenRun!;
        written.Status.Should().Be(RunStatus.Failed, "nothing after H7b may run against an environment the dry run left unconfigured");
        written.CompletedPhases.Should().NotContain(p => p.Phase == "H7b");
        var plan = written.GateStates[H7bSecureRecordSetupHandler.PlanGateId].Evidence!.Value.GetProperty("plan");
        plan.GetArrayLength().Should().BeGreaterThan(0);
    }

    [Theory]
    [InlineData("TRUE")]
    [InlineData("yes")]
    [InlineData("")]
    public async Task InvalidDryRunValue_IsRefused_BeforeAnyDataverseCall(string value)
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        var run = BuildRun(dv);
        run.Parameters.NonSecret[IntakeParameterCatalog.SecureRecordSetupDryRun] = value;

        var result = await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.DryRunInvalid);
        dv.Reads.Should().Be(0);
    }

    [Fact]
    public async Task ExplicitFalse_Applies()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        var run = BuildRun(dv);
        run.Parameters.NonSecret[IntakeParameterCatalog.SecureRecordSetupDryRun] = "false";

        (await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
    }

    [Theory]
    [InlineData("tenantId")]
    [InlineData("dataverseEnvUrl")]
    [InlineData("bffAppRegId")]
    [InlineData("bffAppRegSystemUserId")]
    [InlineData("systemUserId")]
    [InlineData("customerBusinessUnitId")]
    public async Task MissingUpstreamValue_FailsResumable_BeforeAnyDataverseCall(string missing)
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        var run = BuildRun(dv);
        switch (missing)
        {
            case "tenantId": run.Parameters.NonSecret.Remove("tenantId"); break;
            case "dataverseEnvUrl": run.InterStepState.DataverseEnvUrl = null; break;
            case "bffAppRegId": run.InterStepState.BffAppRegId = " "; break;
            case "bffAppRegSystemUserId": run.InterStepState.BffAppRegSystemUserId = null; break;
            case "systemUserId": run.InterStepState.SystemUserId = "not-a-guid"; break;
            case "customerBusinessUnitId": run.InterStepState.CustomerBusinessUnitId = null; break;
        }

        var result = await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.MissingUpstreamState);
        failure.Diagnostic.Should().Contain(missing);
        dv.Reads.Should().Be(0);
    }

    [Theory]
    [InlineData("")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("not-a-guid")]
    public async Task CustomerUnitNotRecorded_Refuses_BeforeAnyDataverseCall_NeverSkipsS1sIdCheck(string recorded)
    {
        // S1's id comparison needs H10's customer unit: a run state without it (pre-T259, or lost) is refused, never run
        // with the check silently skipped.
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        var run = BuildRun(dv);
        run.InterStepState.CustomerBusinessUnitId = recorded;

        var result = await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>()
            .Which.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.MissingUpstreamState);
        dv.Reads.Should().Be(0);
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task OwnerDecisionRefusal_QuarantinesTheRun()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        var unit = Guid.NewGuid();
        dv.Units.Add(new SecureSetupBusinessUnit(unit, Set.BusinessUnitName, dv.RootUnitId));
        dv.AddTeam(unit, Set.BusinessUnitName, isDefault: true);
        dv.UserUnit[Guid.NewGuid()] = unit;
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.BusinessUnitHasUsers);
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Quarantined);
        repo.LastWrittenRun.Quarantine!.QuarantinedByHandler.Should().Be("H7b");
        repo.LastWrittenRun.GateStates.Should().ContainKey($"h7b-{SecureRecordSetupRejectionCodes.BusinessUnitHasUsers}");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task T259_ApplicationUserOutsideTheCustomerUnit_QuarantinesTheRun_WritingNothing()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        dv.UserUnit[dv.BffAppUser] = dv.RootUnitId;   // created in the root (pre-T259 H10)
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.AppUserOutsideCustomerBusinessUnit);
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Quarantined);
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task IdentityLinkWriterWithAForeignMember_QuarantinesTheRun_WritingNothing()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        dv.ProfileUsers[dv.LinkWriterProfileId].Add(Guid.NewGuid());
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.IdentityLinkWriterHasOtherMember);
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Quarantined);
        repo.LastWrittenRun.GateStates.Should().ContainKey($"h7b-{SecureRecordSetupRejectionCodes.IdentityLinkWriterHasOtherMember}");
        repo.LastWrittenRun.CompletedPhases.Should().NotContain(p => p.Phase == "H7b");
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ARunCompletedUnderProcedureVersion1_DoesNotShortCircuit_AndAddsTheIdentityLinkMemberships()
    {
        // An environment H7b configured before S15–S18: the run row records the phase under the v1 key.
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
        dv.ProfileTeams[dv.LinkReaderProfileId].Clear();
        dv.ProfileUsers[dv.LinkWriterProfileId].Clear();
        dv.Writes.Clear();
        var v1Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            "secure-setup-procedure=1\n" + Set.RoleName + "\n" + Set.BusinessUnitName + "\n" + Set.SetHash()))).ToLowerInvariant();
        var run = BuildRun(dv);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = "H7b",
            IdempotencyKey = H7bSecureRecordSetupHandler.BuildIdempotencyKey(CustomerId, v1Hash),
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            JobId = RunId,
        });

        var result = await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>().Which.IdempotencyKey.Should().NotContain(v1Hash);
        dv.ProfileUsers[dv.LinkWriterProfileId].Should().BeEquivalentTo(new[] { dv.BffAppUser, dv.MiAppUser });
        dv.ProfileTeams[dv.LinkReaderProfileId].Should().BeEquivalentTo(
            dv.Teams.Where(t => t.IsDefault && t.Id != dv.WriterDefaultTeamId && !dv.IsExternalCollaboratorsTeam(t)).Select(t => t.Id));
        dv.Writes.Should().OnlyContain(w => w.StartsWith("AssociateProfile", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ARunCompletedUnderProcedureVersion5_DoesNotShortCircuit_AndAssignsTheOntologyServiceRole()
    {
        // An environment H7b configured before S23: the run row records the phase under the v5 key.
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
        dv.UserRoles[dv.MiAppUser].Remove(dv.OntologyRoleId);
        dv.Writes.Clear();
        var v5Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            "secure-setup-procedure=5\n" + Set.RoleName + "\n" + Set.BusinessUnitName + "\n" + Set.SetHash()))).ToLowerInvariant();
        var run = BuildRun(dv);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = "H7b",
            IdempotencyKey = H7bSecureRecordSetupHandler.BuildIdempotencyKey(CustomerId, v5Hash),
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            JobId = RunId,
        });

        var result = await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>().Which.IdempotencyKey.Should().NotContain(v5Hash);
        dv.UserRoles[dv.MiAppUser].Should().Contain(dv.OntologyRoleId);
        dv.Writes.Should().ContainSingle().Which.Should().StartWith("AssociateUserRole");
    }

    [Fact]
    public async Task ARunCompletedUnderProcedureVersion6_DoesNotShortCircuit_AndConfiguresTheOntologyWriter()
    {
        // An environment H7b configured before S24 (#2605): the run row records the phase under the v6 key, and the writer
        // holds neither its role nor a profile membership.
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
        dv.UserRoles.Remove(dv.WriterAppUser);
        dv.ProfileUsers[dv.OntologyWriterFieldWritersProfileId].Clear();
        dv.ProfileUsers[dv.OntologyWriterFirmReasonProfileId].Clear();
        dv.ProfileUsers[dv.OntologyWriterIpRightProfileId].Clear();
        dv.Writes.Clear();
        var v6Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            "secure-setup-procedure=6\n" + Set.RoleName + "\n" + Set.BusinessUnitName + "\n" + Set.SetHash()))).ToLowerInvariant();
        var run = BuildRun(dv);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = "H7b",
            IdempotencyKey = H7bSecureRecordSetupHandler.BuildIdempotencyKey(CustomerId, v6Hash),
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            JobId = RunId,
        });

        var result = await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>().Which.IdempotencyKey.Should().NotContain(v6Hash);
        dv.UserRoles[dv.WriterAppUser].Should().BeEquivalentTo(new[] { dv.WriterOntologyRoleId });
        dv.ProfileUsers[dv.OntologyWriterFieldWritersProfileId].Should().BeEquivalentTo(new[] { dv.WriterAppUser });
        dv.ProfileUsers[dv.OntologyWriterFirmReasonProfileId].Should().BeEquivalentTo(new[] { dv.WriterAppUser });
        dv.ProfileUsers[dv.OntologyWriterIpRightProfileId].Should().BeEquivalentTo(new[] { dv.WriterAppUser });
        dv.Writes.Should().HaveCount(4);
    }

    [Fact]
    public async Task ARunCompletedUnderProcedureVersion7_DoesNotShortCircuit_AndGivesTheCustomerDefaultTeamBasicUser()
    {
        // An environment H7b configured before task 267 (#2618): the run row records the phase under the v7 key, and the
        // customer unit's default team holds no "Spaarke Basic User".
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
        dv.TeamRoles[dv.CustomerDefaultTeamId].Clear();
        dv.Writes.Clear();
        var v7Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            "secure-setup-procedure=7\n" + Set.RoleName + "\n" + Set.BusinessUnitName + "\n" + Set.SetHash()))).ToLowerInvariant();
        var run = BuildRun(dv);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = "H7b",
            IdempotencyKey = H7bSecureRecordSetupHandler.BuildIdempotencyKey(CustomerId, v7Hash),
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            JobId = RunId,
        });

        var result = await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>().Which.IdempotencyKey.Should().NotContain(v7Hash);
        dv.TeamRoles[dv.CustomerDefaultTeamId].Should().BeEquivalentTo(new[] { dv.BasicUserRoleId });
        dv.Writes.Should().Equal($"AssociateTeamRole {dv.CustomerDefaultTeamId} {dv.BasicUserRoleId}");
    }

    [Fact]
    public async Task ARunCompletedUnderProcedureVersion8_DoesNotShortCircuit_AndChecksTheInvoiceMoneyLock()
    {
        // An environment H7b configured before task 268, whose package predates ebilling task 166: the run row records the
        // phase under the v8 key, and sprk_invoice.sprk_totalamount is not secured. The re-run reaches S26 and refuses.
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
        dv.SecuredColumns[FakeSecureRecordSetupDataverse.ColumnKey(
            SecureRecordSetupProcedure.InvoiceMoneyTable, "sprk_totalamount")] = false;
        dv.Writes.Clear();
        var v8Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            "secure-setup-procedure=8\n" + Set.RoleName + "\n" + Set.BusinessUnitName + "\n" + Set.SetHash()))).ToLowerInvariant();
        var run = BuildRun(dv);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = "H7b",
            IdempotencyKey = H7bSecureRecordSetupHandler.BuildIdempotencyKey(CustomerId, v8Hash),
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            JobId = RunId,
        });

        var result = await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.InvoiceMoneyLockIncomplete);
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ARunCompletedUnderProcedureVersion9_DoesNotShortCircuit_AndChecksTheInvoiceFamilyLock()
    {
        // Task 270: an environment H7b configured before S27, whose package predates the #2799 lock: the run row records the
        // phase under the v9 key, and sprk_billingevent.sprk_invoice is not secured. The re-run reaches S27 and refuses.
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
        dv.SecuredColumns[FakeSecureRecordSetupDataverse.ColumnKey("sprk_billingevent", "sprk_invoice")] = false;
        dv.Writes.Clear();
        var v9Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            "secure-setup-procedure=9\n" + Set.RoleName + "\n" + Set.BusinessUnitName + "\n" + Set.SetHash()))).ToLowerInvariant();
        var run = BuildRun(dv);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = "H7b",
            IdempotencyKey = H7bSecureRecordSetupHandler.BuildIdempotencyKey(CustomerId, v9Hash),
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            JobId = RunId,
        });

        var result = await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.InvoiceFamilyLockIncomplete);
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ARunCompletedUnderProcedureVersion10_DoesNotShortCircuit_AndChecksThePrivateContextLock()
    {
        // Field-mapping 056b: an environment H7b configured before S28 covered the private-context columns, where
        // the columns have since arrived but their lock is not whole. The re-run reaches S28 and refuses.
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
        dv.SecuredColumns[FakeSecureRecordSetupDataverse.ColumnKey("sprk_communication", "sprk_privatecontextmatter")] = false;
        dv.Writes.Clear();
        var v10Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            "secure-setup-procedure=10\n" + Set.RoleName + "\n" + Set.BusinessUnitName + "\n" + Set.SetHash()))).ToLowerInvariant();
        var run = BuildRun(dv);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = "H7b",
            IdempotencyKey = H7bSecureRecordSetupHandler.BuildIdempotencyKey(CustomerId, v10Hash),
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            JobId = RunId,
        });

        var result = await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.MessageAccessLockIncomplete);
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ARunCompletedUnderProcedureVersion11_DoesNotShortCircuit_AndChecksTheInviteCodeHashExposure()
    {
        // ISS-025 / #1803: an environment H7b configured before S22 verified audit and Advanced Find on the invite-code hash,
        // where either has since been turned on. The re-run reaches S22 and refuses; nothing is written.
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        dv.AddInviteCodeHash();
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
        dv.ColumnExposure[FakeSecureRecordSetupDataverse.ColumnKey("contact", "sprk_externalinvitecodehash")] =
            new SecureSetupAttributeExposure(IsAuditEnabled: true, IsValidForAdvancedFind: false);
        dv.Writes.Clear();
        var v11Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            "secure-setup-procedure=11\n" + Set.RoleName + "\n" + Set.BusinessUnitName + "\n" + Set.SetHash()))).ToLowerInvariant();
        var run = BuildRun(dv);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = "H7b",
            IdempotencyKey = H7bSecureRecordSetupHandler.BuildIdempotencyKey(CustomerId, v11Hash),
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            JobId = RunId,
        });

        var result = await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.InviteCodeHashExposureOn);
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ARunCompletedUnderProcedureVersion12_DoesNotShortCircuit_AndAssignsTheDecisionRecordReader()
    {
        // DEF-059: an environment H7b configured before S29 has the BFF's two application users without the reader role.
        // The re-run must reach S29 and assign it (the version is part of the idempotency hash).
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
        dv.UserRoles[dv.BffAppUser].Remove(dv.DecisionReaderRoleId);
        dv.UserRoles[dv.MiAppUser].Remove(dv.DecisionReaderRoleId);
        dv.Writes.Clear();
        var v12Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            "secure-setup-procedure=12\n" + Set.RoleName + "\n" + Set.BusinessUnitName + "\n" + Set.SetHash()))).ToLowerInvariant();
        var run = BuildRun(dv);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = "H7b",
            IdempotencyKey = H7bSecureRecordSetupHandler.BuildIdempotencyKey(CustomerId, v12Hash),
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            JobId = RunId,
        });

        var result = await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        dv.Writes.Should().Contain($"AssociateUserRole {dv.BffAppUser} {dv.DecisionReaderRoleId}");
        dv.Writes.Should().Contain($"AssociateUserRole {dv.MiAppUser} {dv.DecisionReaderRoleId}");
    }

    [Fact]
    public async Task ARunCompletedUnderProcedureVersion13_DoesNotShortCircuit_AndRequiresTheDirectRecipient()
    {
        // #3729: procedure 13 noted an absent sprk_directrecipient and passed. From 14 (SpaarkeMaster 1.3.6.0 creates and locks
        // it) S28 requires it, so an H7b redelivered within a run that recorded H7b complete under 13 must not short-circuit:
        // it reaches S28 again and refuses (a new run re-runs H7b anyway: CompletedPhases is per run).
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
        dv.RemoveColumn("sprk_communication", "sprk_directrecipient");
        dv.Writes.Clear();
        var v13Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            "secure-setup-procedure=13\n" + Set.RoleName + "\n" + Set.BusinessUnitName + "\n" + Set.SetHash()))).ToLowerInvariant();
        var run = BuildRun(dv);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = "H7b",
            IdempotencyKey = H7bSecureRecordSetupHandler.BuildIdempotencyKey(CustomerId, v13Hash),
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            JobId = RunId,
        });

        var result = await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.MessageAccessLockIncomplete);
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ARunCompletedUnderProcedureVersion14_DoesNotShortCircuit_AndRequiresTheDocumentFilingMarker()
    {
        // word-add-in-r1 task 154: procedure 14 did not know the retry marker. From 15 (SpaarkeMaster 1.3.7.0 creates and locks
        // it) S28 requires it, so an H7b redelivered within a run that recorded H7b complete under 14 must not short-circuit:
        // it reaches S28 again and refuses when the marker is absent.
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
        dv.RemoveColumn("sprk_communication", "sprk_documentfilingpending");
        dv.Writes.Clear();
        var v14Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            "secure-setup-procedure=14\n" + Set.RoleName + "\n" + Set.BusinessUnitName + "\n" + Set.SetHash()))).ToLowerInvariant();
        var run = BuildRun(dv);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = "H7b",
            IdempotencyKey = H7bSecureRecordSetupHandler.BuildIdempotencyKey(CustomerId, v14Hash),
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            JobId = RunId,
        });

        var result = await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.MessageAccessLockIncomplete);
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ARunCompletedUnderProcedureVersion15_DoesNotShortCircuit_AndRefusesTheExternalCollaboratorsTeamInAProfile()
    {
        // #3780: procedures 14 and 15 added the External Collaborators unit's default team to both reader profiles. From 16 (OQ-1 a)
        // that team is in no profile, so an H7b redelivered within a run that recorded H7b complete under 15 must not
        // short-circuit: it reaches S24 and refuses the team still on a reader profile (the operator removes it).
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
        var externalTeam = dv.Teams.Single(dv.IsExternalCollaboratorsTeam).Id;
        dv.ProfileTeams[dv.ReaderProfileId].Add(externalTeam);
        dv.ProfileTeams[dv.LinkReaderProfileId].Add(externalTeam);
        dv.Writes.Clear();
        var v15Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            "secure-setup-procedure=15\n" + Set.RoleName + "\n" + Set.BusinessUnitName + "\n" + Set.SetHash()))).ToLowerInvariant();
        var run = BuildRun(dv);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = "H7b",
            IdempotencyKey = H7bSecureRecordSetupHandler.BuildIdempotencyKey(CustomerId, v15Hash),
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            JobId = RunId,
        });

        var result = await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.ExternalCollaboratorsTeamHoldsProfile);
        dv.Writes.Should().BeEmpty();
        H7bSecureRecordSetupHandler.ProcedureVersion.Should().Be("secure-setup-procedure=20");
    }

    [Fact]
    public async Task ARunCompletedUnderProcedureVersion16_DoesNotShortCircuit_AndCreatesTheExternalCollaboratorsSetup()
    {
        // S30: procedure 16 only found the External Collaborators unit. An H7b redelivered within a run that recorded H7b
        // complete under 16 must not short-circuit: it creates the unit, its default team and the role.
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
        var unit = dv.Units.Single(u => u.Name == "External Collaborators").Id;
        dv.Units.RemoveAll(u => u.Id == unit);
        dv.Teams.RemoveAll(t => t.BusinessUnitId == unit);
        dv.Roles.RemoveAll(r => r.BusinessUnitId == unit);
        dv.Writes.Clear();
        var v16Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            "secure-setup-procedure=16\n" + Set.RoleName + "\n" + Set.BusinessUnitName + "\n" + Set.SetHash()))).ToLowerInvariant();
        var run = BuildRun(dv);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = "H7b",
            IdempotencyKey = H7bSecureRecordSetupHandler.BuildIdempotencyKey(CustomerId, v16Hash),
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            JobId = RunId,
        });

        var result = await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>().Which.IdempotencyKey.Should().NotContain(v16Hash);
        dv.Writes.Should().Contain("CreateBusinessUnit External Collaborators");
        dv.Roles.Should().ContainSingle(r => r.Name == "Spaarke External Collaborator");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-guid")]
    public async Task AMissingOntologyWriterBusinessUnit_IsResumable_TellingTheOperatorToStartANewRun_AndWritesNothing(string? unit)
    {
        // A run whose H10 completed before task 267 never recorded the writer's unit; H7b reads its absence as Guid.Empty.
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        var run = BuildRun(dv);
        run.InterStepState.OntologyWriterBusinessUnitId = unit;

        var result = await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.OntologyWriterBusinessUnitUnresolved);
        failure.Diagnostic.Should().Contain("start a new run");
        dv.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-guid")]
    public async Task AMissingOntologyWriter_IsResumable_TellingTheOperatorToStartANewRun_AndWritesNothing(string? writer)
    {
        // A run whose H10 completed before task 266 has no writer App User; H7b reads its absence as Guid.Empty.
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        var run = BuildRun(dv);
        run.InterStepState.OntologyWriterSystemUserId = writer;

        var result = await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.OntologyWriterUnresolved);
        failure.Diagnostic.Should().Contain("start a new run");
        dv.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("miClientId", null)]
    [InlineData("miClientId", "not-a-guid")]
    [InlineData("ontologyWriterClientId", null)]
    [InlineData("ontologyWriterClientId", "00000000-0000-0000-0000-000000000000")]
    public async Task S32_ARunWithoutAnExpectedApplicationId_IsResumable_AndWritesNothing(string field, string? value)
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        var run = BuildRun(dv);
        if (field == "miClientId")
        {
            run.InterStepState.MiClientId = value;
        }
        else
        {
            run.InterStepState.OntologyWriterClientId = value;
        }

        var result = await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.MonitoringFlagUserUnresolved);
        dv.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("users", "Spaarke Monitoring Flag Reader")]
    [InlineData("users", "Spaarke Monitoring Flag Writer")]
    [InlineData("users", "Spaarke Onboarding Monitoring Flag Stamp")]
    [InlineData("teams", "Spaarke Monitoring Flag Reader")]
    [InlineData("teams", "Spaarke Monitoring Flag Writer")]
    [InlineData("teams", "Spaarke Onboarding Monitoring Flag Stamp")]
    public async Task S32_AMemberListThatCannotBeRead_StopsTheStep_AndWritesNothing(string kind, string profileName)
    {
        // Only this profile's list fails, so S24's reads of the same kind before it succeed.
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        var profile = dv.Profiles[profileName].Single();
        dv.ProfileMembersFault = (k, id) => k == kind && id == profile
            ? new SecureRecordSetupDataverseException(SecureRecordSetupFaultKind.Other, "partial read") : null;

        var result = await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.Diagnostic.Should().Contain("partial read");
        dv.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("ListProfileFieldPermissionsAsync")]
    [InlineData("FindApplicationUsersAsync")]
    public async Task S32_ARightOrApplicationUserThatCannotBeRead_StopsTheStep_AndWritesNothing(string member)
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        dv.Fault = m => m == member
            ? new SecureRecordSetupDataverseException(SecureRecordSetupFaultKind.Other, "partial read") : null;

        var result = await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.Class.Should().Be(FailureClass.Resumable);
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ARunCompletedUnderProcedureVersion19_DoesNotShortCircuit_AndAddsTheMonitoringFlagMembers()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
        dv.ProfileUsers[dv.MonitoringReaderProfileId].Clear();
        dv.ProfileUsers[dv.MonitoringWriterProfileId].Clear();
        dv.Writes.Clear();
        var v19Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            "secure-setup-procedure=19\n" + Set.RoleName + "\n" + Set.BusinessUnitName + "\n" + Set.SetHash() +
            "\n" + ExternalCollaboratorRoleDefinition.Embedded.SetHash() +
            "\n" + ProductContentOwnerRoleDefinition.Embedded.SetHash()))).ToLowerInvariant();
        var run = BuildRun(dv);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = "H7b",
            IdempotencyKey = H7bSecureRecordSetupHandler.BuildIdempotencyKey(CustomerId, v19Hash),
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            JobId = RunId,
        });

        (await BuildHandler(new FakeRepository(run), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();

        dv.Writes.Should().HaveCount(5);
    }

    [Fact]
    public async Task S32_AnEnvironmentConfiguredBeforeIt_GetsOnlyItsFiveMemberships()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
        dv.ProfileUsers[dv.MonitoringReaderProfileId].Clear();
        dv.ProfileUsers[dv.MonitoringWriterProfileId].Clear();
        dv.Writes.Clear();

        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();

        dv.Writes.Should().HaveCount(5).And.OnlyContain(w => w.StartsWith("AssociateProfileUser", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DryRun_RecordsTheIdentityLinkMembershipsInThePlan()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        var run = BuildRun(dv);
        run.Parameters.NonSecret[IntakeParameterCatalog.SecureRecordSetupDryRun] = "true";
        var repo = new FakeRepository(run);

        await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var plan = repo.LastWrittenRun!.GateStates[H7bSecureRecordSetupHandler.PlanGateId].Evidence!.Value.GetProperty("plan")
            .EnumerateArray().Select(e => e.GetString()).ToArray();
        plan.Should().Contain($"add BFF application user {dv.MiAppUser} to '{SecureRecordSetupProcedure.IdentityLinkWriterProfileName}'");
        plan.Should().Contain(a => a!.EndsWith($"to '{SecureRecordSetupProcedure.IdentityLinkReaderProfileName}'", StringComparison.Ordinal));
        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task NoAccessEntryMissing_FailsResumable_SoTheBffIsNeverDeployed()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        dv.NoAccessEntryPresent = false;
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.NoAccessEntryMissing);
        failure.Class.Should().Be(FailureClass.Resumable);
        repo.LastWrittenRun!.CompletedPhases.Should().NotContain(p => p.Phase == "H7b", "H9 waits for a COMPLETED H7b");
        dv.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData(SecureRecordSetupFaultKind.Auth, SecureRecordSetupRejectionCodes.DataverseAuthFailure)]
    [InlineData(SecureRecordSetupFaultKind.RateLimited, SecureRecordSetupRejectionCodes.RateLimited)]
    [InlineData(SecureRecordSetupFaultKind.Other, SecureRecordSetupRejectionCodes.DataverseInvocationFailed)]
    public async Task DataverseFault_MapsToTheSharedResumableCode(SecureRecordSetupFaultKind kind, string code)
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        dv.Fault = member => member == nameof(ISecureRecordSetupDataverse.ProbeNoAccessEntryAsync)
            ? new SecureRecordSetupDataverseException(kind, "boom")
            : null;

        var result = await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(code);
        failure.Class.Should().Be(FailureClass.Resumable);
    }

    public static TheoryData<string, string> S31FaultsAfterACreate() => new()
    {
        // the team was created and its creator's removal faulted: the next run refuses the member (team_has_members)
        { "RemoveTeamMembers", SecureRecordSetupRejectionCodes.ProductContentTeamHasMembers },
        // the role create's response was lost (the role may exist with the privileges the create injected)
        { "CreateRole", SecureRecordSetupRejectionCodes.ProductContentRolePrivilegesDiffer },
    };

    [Theory]
    [MemberData(nameof(S31FaultsAfterACreate))]
    public async Task S31_AFaultAfterThisRunCreatedTheTeamOrRole_SaysTheNextRunRefusesUntilAnAdministratorRepairsIt(string faulting, string nextRunCode)
    {
        // H2: "resuming re-runs H7b safely" is not true here — the resume refuses (condition 4) until an administrator acts.
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
        var pcTeam = dv.Teams.Single(t => t.Name == FakeSecureRecordSetupDataverse.ProductContentTeamName).Id;
        dv.Teams.RemoveAll(t => t.Id == pcTeam);
        dv.TeamMembers.Remove(pcTeam);
        dv.TeamRoles.Remove(pcTeam);
        dv.Roles.RemoveAll(r => r.Name == FakeSecureRecordSetupDataverse.ProductContentRoleName);
        dv.CreateOwnerTeamAddsMember = dv.BffAppUser;
        dv.Fault = member => member == faulting
            ? new SecureRecordSetupDataverseException(SecureRecordSetupFaultKind.Other, $"{member} returned 503 ServiceUnavailable.")
            : null;

        var result = await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.DataverseInvocationFailed);
        failure.Diagnostic.Should().Contain($"{faulting} returned 503").And.Contain(nextRunCode).And.NotContain("re-runs H7b safely");
        if (faulting == "RemoveTeamMembers")
        {
            failure.Diagnostic.Should().Contain("application user");
        }
        else
        {
            // The team's creator was removed and read back clean before the role create: no team advice.
            failure.Diagnostic.Should().NotContain(SecureRecordSetupRejectionCodes.ProductContentTeamHasMembers);
        }
    }

    [Fact]
    public async Task S31_ANonDataverseExceptionAfterThisRunCreatedTheRole_CarriesTheSameAdvice()
    {
        // K2: any non-cancellation fault after S31 created something (not only a Dataverse fault) says the resume refuses.
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Success>();
        var pcTeam = dv.Teams.Single(t => t.Name == FakeSecureRecordSetupDataverse.ProductContentTeamName).Id;
        dv.Teams.RemoveAll(t => t.Id == pcTeam);
        dv.TeamMembers.Remove(pcTeam);
        dv.TeamRoles.Remove(pcTeam);
        dv.Roles.RemoveAll(r => r.Name == FakeSecureRecordSetupDataverse.ProductContentRoleName);
        dv.Fault = member => member == "CreateRole" ? new InvalidOperationException("the response could not be read") : null;

        var result = await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.DataverseInvocationFailed);
        failure.Diagnostic.Should().Contain("InvalidOperationException").And.Contain(SecureRecordSetupRejectionCodes.ProductContentRolePrivilegesDiffer)
            .And.NotContain(SecureRecordSetupRejectionCodes.ProductContentTeamHasMembers).And.NotContain("re-runs H7b safely");
    }

    [Fact]
    public async Task AFaultBeforeS31CreatesAnything_StillSaysResumingIsSafe()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        dv.Fault = member => member == nameof(ISecureRecordSetupDataverse.ProbeNoAccessEntryAsync)
            ? new SecureRecordSetupDataverseException(SecureRecordSetupFaultKind.Other, "boom")
            : null;

        var result = await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.Diagnostic.Should().Contain("resuming re-runs H7b safely")
            .And.NotContain(SecureRecordSetupRejectionCodes.ProductContentTeamHasMembers);
    }

    [Fact]
    public async Task InviteCodeHashReadFault_FailsResumable_NotSuccess()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        var codeHashKey = FakeSecureRecordSetupDataverse.ColumnKey("contact", "sprk_externalinvitecodehash");
        dv.ColumnReadFault = key => key.Equals(codeHashKey, StringComparison.OrdinalIgnoreCase)
            ? new SecureRecordSetupDataverseException(SecureRecordSetupFaultKind.Other, "503")
            : null;
        var repo = new FakeRepository(BuildRun(dv));

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.DataverseInvocationFailed);
        failure.Class.Should().Be(FailureClass.Resumable);
        repo.LastWrittenRun!.CompletedPhases.Should().NotContain(p => p.Phase == "H7b");
    }

    [Fact]
    public async Task UnexpectedException_IsResumable_AndCancellationPropagates()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        dv.Fault = member => member == nameof(ISecureRecordSetupDataverse.ProbeNoAccessEntryAsync) ? new InvalidDataException("x") : null;

        (await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None))
            .Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.DataverseInvocationFailed);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        dv.Fault = _ => new OperationCanceledException(cts.Token);
        var act = () => BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task InvalidCodifiedSet_FailsResumable_WithItsOwnCode()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        var handler = new H7bSecureRecordSetupHandler(new FakeRepository(BuildRun(dv)), dv, Options(), TimeProvider.System,
            NullLogger<H7bSecureRecordSetupHandler>.Instance,
            () => SecureRecordOwnerRoleSet.Parse("{\"schemaVersion\":2}"));

        var result = await handler.HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.RoleSetInvalid);
        dv.Reads.Should().Be(0);
    }

    [Fact]
    public async Task LegacyChainWithoutASecret_FailsResumable_BeforeAnyDataverseCall()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        var handler = new H7bSecureRecordSetupHandler(new FakeRepository(BuildRun(dv)), dv,
            Microsoft.Extensions.Options.Options.Create(new EnvVarValuesOptions { ClientSecret = null }),
            TimeProvider.System, NullLogger<H7bSecureRecordSetupHandler>.Instance);

        var result = await handler.HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.MissingClientSecret);
        dv.Reads.Should().Be(0);
    }

    [Fact]
    public async Task RunNotFound_FailsResumable()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);

        var result = await BuildHandler(new FakeRepository(null), dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.RunNotFound);
    }

    [Fact]
    public async Task MismatchedHandlerId_Throws()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        var envelope = Envelope() with { HandlerId = "H7" };

        var act = () => BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(envelope, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public void SetHash_ChangesWhenTheCodifiedSetChanges_AndNotWithEntryOrder()
    {
        const string Entry = "{{\"logicalName\":\"{0}\",\"privilegeName\":\"{1}\",\"reason\":\"r\",\"evidence\":\"e\"}}";
        static SecureRecordOwnerRoleSet Doc(params (string Table, string Privilege)[] tables) => SecureRecordOwnerRoleSet.Parse(
            "{\"schemaVersion\":1,\"roleName\":\"Secure Record Owner\",\"businessUnitName\":\"Secure Record\",\"access\":\"Read\"," +
            "\"depth\":\"Basic\",\"tables\":[" + string.Join(",", tables.Select(t => string.Format(System.Globalization.CultureInfo.InvariantCulture, Entry, t.Table, t.Privilege))) + "]}");

        var ab = H7bSecureRecordSetupHandler.ComputeSetHash(Doc(("a", "prvReadA"), ("b", "prvReadB")));
        var ba = H7bSecureRecordSetupHandler.ComputeSetHash(Doc(("b", "prvReadB"), ("a", "prvReadA")));
        var abc = H7bSecureRecordSetupHandler.ComputeSetHash(Doc(("a", "prvReadA"), ("b", "prvReadB"), ("c", "prvReadC")));

        ab.Should().Be(ba);
        abc.Should().NotBe(ab, "extending the codified set re-applies on the next run (INCOMING-145 §2.3)");
    }

    // ------------------------------------------------------------ S30: resume after a partial write

    private const string EcUnitName = "External Collaborators";
    private const string EcRoleName = "Spaarke External Collaborator";

    /// <summary>Faults the first <paramref name="member"/> write after the S30 write that starts with <paramref name="after"/>.</summary>
    private static void FaultOnceAfter(FakeSecureRecordSetupDataverse dv, string after, string member)
    {
        var armed = false;
        var fired = false;
        dv.OnWrite = w => armed |= w.StartsWith(after, StringComparison.Ordinal);
        dv.Fault = m =>
        {
            if (!armed || fired || m != member)
            {
                return null;
            }
            fired = true;
            return new SecureRecordSetupDataverseException(SecureRecordSetupFaultKind.Other, "503 Service Unavailable");
        };
    }

    [Fact]
    public async Task S30_ARoleThisRunCreated_LeftPartWritten_IsFinishedOnResume_NotQuarantined()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        FaultOnceAfter(dv, $"CreateRoleWithIsInherited {EcRoleName}", "AddPrivileges");
        var repo = new FakeRepository(BuildRun(dv));
        var handler = BuildHandler(repo, dv);

        var first = await handler.HandleAsync(Envelope(), CancellationToken.None);

        first.Should().BeOfType<HandlerResult.Failure>().Which.Class.Should().Be(FailureClass.Resumable);
        var unit = dv.Unit(EcUnitName)!;
        var role = dv.Role(unit.Id, EcRoleName)!;
        repo.LastWrittenRun!.InterStepState.ExternalCollaboratorsCreatedRoleId.Should().Be(role.Id.ToString("D"));
        repo.LastWrittenRun.InterStepState.ExternalCollaboratorsCreatedUnitId.Should().Be(unit.Id.ToString("D"));
        dv.RolePrivileges[role.Id].Should().NotContainKey(dv.Privilege("prvReadsprk_matter").Id,
            "the run stopped before any declared privilege was added");

        var second = await handler.HandleAsync(Envelope(), CancellationToken.None);

        second.Should().BeOfType<HandlerResult.Success>();
        var run = repo.LastWrittenRun!;
        run.Status.Should().NotBe(RunStatus.Quarantined);
        run.CompletedPhases.Should().ContainSingle(p => p.Phase == "H7b");
        dv.Roles.Count(r => r.Name == EcRoleName && r.BusinessUnitId == unit.Id).Should().Be(1, "the resume finishes the role, never a second one");
        dv.RolePrivileges[role.Id].Values.Should().NotContain(v => v.Name == "prvCreateSharePointData" || v.Name == "prvWriteSharePointData",
            "everything outside the file comes off");
        dv.RolePrivileges[role.Id][dv.Privilege("prvReadsprk_matter").Id].Depth.Should().Be("Basic");
    }

    [Fact]
    public async Task S30_AUnitThisRunCreated_WhoseTeamStillHoldsARole_IsFinishedOnResume_NotQuarantined()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        FaultOnceAfter(dv, $"CreateBusinessUnit {EcUnitName}", "DisassociateTeamRole");
        var repo = new FakeRepository(BuildRun(dv));
        var handler = BuildHandler(repo, dv);

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Failure>()
            .Which.Class.Should().Be(FailureClass.Resumable);
        var unit = dv.Unit(EcUnitName)!;
        var team = dv.DefaultTeamOf(unit.Id);
        dv.TeamRoles[team.Id].Should().NotBeEmpty("the new team still holds the role it arrived with");
        repo.LastWrittenRun!.InterStepState.ExternalCollaboratorsCreatedUnitId.Should().Be(unit.Id.ToString("D"));

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        dv.TeamRoles[team.Id].Should().BeEmpty();
        dv.Role(unit.Id, EcRoleName).Should().NotBeNull();
        repo.LastWrittenRun!.CompletedPhases.Should().ContainSingle(p => p.Phase == "H7b");
    }

    [Fact]
    public async Task S30_ARoleThisRunDidNotCreate_WithExtraPrivileges_StillQuarantines()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        var (unitId, teamId, roleId) = dv.AddExternalCollaboratorsSetup();
        var share = dv.Privilege("prvSharesprk_matter");
        dv.RolePrivileges[roleId][share.Id] = (share.Name, "Basic");
        var run = BuildRun(dv);
        run.InterStepState.ExternalCollaboratorsCreatedRoleId = Guid.NewGuid().ToString("D");   // another role, not this one
        run.InterStepState.ExternalCollaboratorsCreatedUnitId = Guid.NewGuid().ToString("D");
        var repo = new FakeRepository(run);

        var result = await BuildHandler(repo, dv).HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.ExternalCollaboratorRolePrivilegesDiffer);
        dv.RolePrivileges[roleId].Should().ContainKey(share.Id, "a role this run did not create is never repaired");
        dv.Writes.Should().NotContain(w => w.Contains(teamId.ToString(), StringComparison.Ordinal) || w.Contains(unitId.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task S30_AUnitThisRunDidNotCreate_WhoseTeamHoldsARole_StillQuarantines()
    {
        var dv = FakeSecureRecordSetupDataverse.NewEnvironment(Set);
        var (_, teamId, _) = dv.AddExternalCollaboratorsSetup();
        dv.TeamRoles[teamId].Add(dv.CoreUserRoleId);

        var result = await BuildHandler(new FakeRepository(BuildRun(dv)), dv).HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode
            .Should().Be(SecureRecordSetupRejectionCodes.ExternalCollaboratorsTeamHoldsRole);
        dv.TeamRoles[teamId].Should().Contain(dv.CoreUserRoleId);
    }

    // ------------------------------------------------------------ helpers

    private static H7bSecureRecordSetupHandler BuildHandler(IProvisioningRunRepository repo, ISecureRecordSetupDataverse dv)
        => new(repo, dv, Options(), TimeProvider.System, NullLogger<H7bSecureRecordSetupHandler>.Instance);

    private static IOptions<EnvVarValuesOptions> Options()
        => Microsoft.Extensions.Options.Options.Create(new EnvVarValuesOptions { ClientSecret = "test-client-secret-placeholder" });

    private static HandlerEnvelope Envelope() => new()
    {
        HandlerId = "H7b",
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
        // S32: the application ids H2a and H3 recorded are the ones Dataverse holds for H10's three users.
        dv.UserApplicationId[dv.BffAppUser] = Guid.Parse(BffAppRegId);
        run.InterStepState.MiClientId = dv.UserApplicationId[dv.MiAppUser].ToString();
        run.InterStepState.OntologyWriterClientId = dv.UserApplicationId[dv.WriterAppUser].ToString();
        run.InterStepState.BffAppRegSystemUserId = dv.BffAppUser.ToString();
        run.InterStepState.SystemUserId = dv.MiAppUser.ToString();
        run.InterStepState.CustomerBusinessUnitId = dv.CustomerUnitId.ToString();   // T259 (H10)
        run.InterStepState.OntologyWriterSystemUserId = dv.WriterAppUser.ToString();  // T266 (H10)
        run.InterStepState.OntologyWriterBusinessUnitId = dv.WriterUnitId.ToString(); // task 267 (H10)
        return run;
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
