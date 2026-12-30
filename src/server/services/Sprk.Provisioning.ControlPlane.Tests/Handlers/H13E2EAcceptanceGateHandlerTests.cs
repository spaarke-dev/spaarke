// -----------------------------------------------------------------------------
// H13E2EAcceptanceGateHandlerTests.cs
//
// Unit tests over H13E2EAcceptanceGateHandler (task 055, wave C4 Batch 4E).
// THE FINAL GATE. Sole authority for the Dataverse registry
// `sprk_dataverseenvironment.SetupStatus → Ready` transition.
//
// ADR-038 CATEGORY:
//   Path #1 — pure C# unit test. NO live pwsh / az CLI / Graph / Dataverse.
//   Fakes replace the repository + 5 collaborator seams + registry lookup
//   client so the handler orchestration + §4C rollback classification + all
//   green/red branches are exercised in isolation. Live-Azure coverage
//   belongs to the Phase F acceptance suite (task 089) per POML mandatory
//   pre-work #escalation.
//
// COVERAGE (POML acceptance criteria mapped to test cases):
//   AC-1   Happy path — all 5 gates green → Success + Cosmos state Completed +
//          registry Ready transition + all 5 H13 gates Verified.
//   AC-2a  Missing tenantId → Resumable + MissingTenantId.
//   AC-2b  Missing subscriptionId → Resumable + MissingSubscriptionId.
//   AC-2c  Missing InterStepState.BffBuildId (H9 output, task 245b) → Resumable + MissingBuildId.
//   AC-2d  Missing InterStepState.BffApiUrl (H9 output, task 245b) → Resumable + MissingBffApiUrl.
//   AC-2e  Missing InterStepState.dataverseEnvUrl → Resumable + MissingDataverseEnvUrl.
//   AC-2f/g/h Missing InterStepState.resourceGroupName / appServiceName /
//          keyVaultName (H2a outputs, task 245a) → Resumable + MissingResourceGroupName /
//          MissingAppServiceName / MissingKeyVaultName; no probe invoked; a
//          same-named run parameter does NOT satisfy the guard.
//   AC-2i  Stamp names flow from InterStepState to the trap/cost requests +
//          registry columns; containerTypeId comes from the intake parameter.
//   AC-3   Extended validate script Failure (SC #5) → QuarantineRequired +
//          ExtendedValidationFailed.
//   AC-4   Extended validate script infra fault → Resumable + ExtendedValidationInfraFault.
//   AC-22..27 (task 230b) missing BffAppRegId → Resumable; the ARM keyless check Failed → QuarantineRequired
//          StampKeyAuthEnabled, InfraFault / throw → Resumable StampKeylessInfraFault; an Inconclusive validation →
//          Resumable ExtendedValidationInconclusive; BffAppRegId and the stamp coordinates reach the collaborators.
//   AC-28..35 (task 260, ISS-014) the secure-record isolation census: isolated → Ready + gate h13-secure-isolation;
//          findings / inert / a failed call → QuarantineRequired with distinct codes and never Ready; inconclusive or a
//          throw → Resumable; a census verdict outranks an inconclusive live check; a trap failure still outranks it.
//   AC-5a..g Each of 7 T1–T7 trap fail branches → QuarantineRequired + distinct code.
//   AC-6a..d Each of 4 runtime I2–I5 invariant fail branches → QuarantineRequired + distinct code
//          (task 230a: I1 is build-time — the I1 ArchTest — not a runtime invariant).
//   AC-7   Trap verifier InfraFault (no failed traps) → Resumable + TrapVerifierInfraFault.
//   AC-8   Invariant verifier InfraFault (no failed invariants) → Resumable + InvariantVerifierInfraFault.
//   AC-9/AC-10 (naming-conformance FAILED / infra fault) DELETED by task 230a with H13's naming
//          step — naming conformance is a repo lint enforced once in CI.
//   AC-11a Cost drift > threshold + CostDriftFailsRun=false (default) → SUCCESS
//          with advisory-warn on the run.
//   AC-11b Cost drift > threshold + CostDriftFailsRun=true → QuarantineRequired +
//          CostDriftExceeded.
//   AC-12  Cost query infra fault → Resumable + CostQueryInfraFault.
//   AC-13  Registry updater Failure → Resumable + RegistryUpdateFailed.
//   AC-14  Registry updater throws → Resumable + RegistryUpdateFailed.
//   AC-15  Idempotency — level-3 CompletedPhases match → Success no-op;
//          NO collaborator seam invoked; NO Cosmos write.
//   AC-16  Idempotency-key format determinism — validate-{customerId}-{buildId}.
//   AC-17  Run not found → Resumable + RunNotFound.
//   AC-18  HandlerId mismatch → throws InvalidOperationException.
//   AC-19a..g Trap rejection code mapping table — each TrapKind maps to distinct code.
//   AC-20a..d Invariant rejection code mapping table — each InvariantKind maps to distinct code.
//   AC-21  All infra faults present at once — first-in-priority (extended-validate
//          infra fault) wins the diagnostic; still Resumable.
//   AC-22  Trap Failed short-circuits over invariant Failed (both present) —
//          trap wins (deterministic aggregation priority).
// -----------------------------------------------------------------------------

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Enqueue;
using Sprk.Provisioning.ControlPlane.Handlers;
using Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;
using Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;
using Sprk.Provisioning.ControlPlane.Handlers.E2EAcceptance;
using Sprk.Provisioning.ControlPlane.Models;
using Sprk.Provisioning.ControlPlane.Reconciler;
using Sprk.Provisioning.ControlPlane.Registry;
using Sprk.Provisioning.ControlPlane.Repositories;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

public sealed class H13E2EAcceptanceGateHandlerTests
{
    private const string CustomerId = "acme";
    private const string RunId = "01j7q3zp-h13-run";
    private const string TenantId = "00000000-1111-2222-3333-444444444444";
    private const string SubscriptionId = "sub-cus-acme-prod";
    private const string BuildId = "ci-2026.08.18.1";
    private const string BffApiUrl = "https://sprk-bff-acme.azurewebsites.net";
    private const string DataverseUrl = "https://sprk-acme.crm.dynamics.com";
    private const string ResourceGroupName = "rg-spaarke-acme-prod";
    private const string AppServiceName = "sprk-bff-acme";
    private const string KeyVaultName = "sprk-acme-prod-kv";
    private const string CustomerBusinessUnitId = "a1b2c3d4-0000-4000-8000-0000000000aa";   // H10 output (task 265)
    private const string OntologyWriterClientId = "5a5a5a5a-0000-4000-8000-0000000000cc";   // H2a output (task 266)
    private const string OntologyWriterObjectId = "9a9a9a9a-0000-4000-8000-0000000000ee";
    private const string EnvironmentId = "b0000000-0000-0000-0000-000000000001";

    // ---------- AC-1 happy path ----------

    [Fact]
    public async Task AC1_HappyPath_AllGreen_SucceedsAndTransitionsToReady()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-1");
        var handler = BuildHandler(repo, out var seams);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var success = result.Should().BeOfType<HandlerResult.Success>().Subject;
        success.IdempotencyKey.Should().Be(H13E2EAcceptanceGateHandler.BuildIdempotencyKey(CustomerId, BuildId));

        repo.LastWrittenRun.Should().NotBeNull();
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Completed);
        repo.LastWrittenRun.CurrentPhase.Should().Be("H13");
        repo.LastWrittenRun.CompletedOn.Should().NotBeNull();
        repo.LastWrittenRun.CompletedPhases.Should().ContainSingle(p => p.Phase == "H13");

        repo.LastWrittenRun.GateStates.Should().ContainKey(H13Gates.ExtendedValidationVerified);
        repo.LastWrittenRun.GateStates.Should().ContainKey(H13Gates.StampKeylessVerified);
        repo.LastWrittenRun.GateStates.Should().ContainKey(H13Gates.TrapCatalogVerified);
        repo.LastWrittenRun.GateStates.Should().ContainKey(H13Gates.InvariantCatalogVerified);
        repo.LastWrittenRun.GateStates.Should().ContainKey(H13Gates.CostEnvelopeVerified);
        repo.LastWrittenRun.GateStates.Should().ContainKey(H13Gates.RegistryReadyTransitioned);
        repo.LastWrittenRun.GateStates[H13Gates.TrapCatalogVerified].Status.Should().Be(GateState.Verified);

        seams.Validator.CallCount.Should().Be(1);
        seams.Traps.CallCount.Should().Be(1);
        seams.Invariants.CallCount.Should().Be(1);
        seams.Cost.CallCount.Should().Be(1);
        seams.Registry.CallCount.Should().Be(1);
    }

    // ---------- AC-2 parameter guards ----------

    [Fact]
    public async Task AC2a_MissingTenantId_FailsResumable_NoSeamInvoked()
    {
        var run = BuildRun();
        run.Parameters.NonSecret.Remove(H13E2EAcceptanceGateHandler.TenantIdParameterKey);
        var repo = new FakeRepository(run, etag: "etag-2a");
        var handler = BuildHandler(repo, out var seams);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.MissingTenantId);
        seams.Validator.CallCount.Should().Be(0);
        seams.Traps.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC2b_MissingSubscriptionId_FailsResumable()
    {
        var run = BuildRun();
        run.Parameters.NonSecret.Remove(H13E2EAcceptanceGateHandler.SubscriptionIdParameterKey);
        var repo = new FakeRepository(run, etag: "etag-2b");
        var handler = BuildHandler(repo, out _);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(H13Rejections.MissingSubscriptionId);
    }

    [Fact]
    public async Task AC2c_MissingBuildId_FailsResumable()
    {
        // Task 245b: the deployed build is H9's output, not a run parameter.
        var run = BuildRun();
        run.InterStepState.BffBuildId = null;
        var repo = new FakeRepository(run, etag: "etag-2c");
        var handler = BuildHandler(repo, out _);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(H13Rejections.MissingBuildId);
    }

    [Fact]
    public async Task AC2d_MissingBffApiUrl_FailsResumable()
    {
        // Task 245b: the deployed BFF URL is H9's output, not a run parameter.
        var run = BuildRun();
        run.InterStepState.BffApiUrl = null;
        var repo = new FakeRepository(run, etag: "etag-2d");
        var handler = BuildHandler(repo, out _);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(H13Rejections.MissingBffApiUrl);
    }

    [Fact]
    public async Task AC2e_MissingDataverseEnvUrl_FailsResumable()
    {
        var run = BuildRun();
        run.InterStepState.DataverseEnvUrl = null;
        var repo = new FakeRepository(run, etag: "etag-2e");
        var handler = BuildHandler(repo, out _);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(H13Rejections.MissingDataverseEnvUrl);
    }

    // ---------- AC-2f/g/h H2a outputs required from InterStepState (task 245a, G25) ----------

    [Theory]
    [InlineData(nameof(InterStepState.ResourceGroupName), H13Rejections.MissingResourceGroupName, "resourceGroupName")]
    [InlineData(nameof(InterStepState.AppServiceName), H13Rejections.MissingAppServiceName, "appServiceName")]
    [InlineData(nameof(InterStepState.KeyVaultName), H13Rejections.MissingKeyVaultName, "keyVaultName")]
    public async Task AC2fgh_MissingH2aOutputInInterStepState_FailsResumable_NoProbeInvoked(
        string property, string expectedCode, string jsonName)
    {
        var run = BuildRun();
        ClearInterStepStateValue(run, property);
        var repo = new FakeRepository(run, etag: $"etag-2-{property}");
        var handler = BuildHandler(repo, out var seams);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(expectedCode);
        failure.Diagnostic.Should().Contain($"InterStepState.{jsonName}").And.Contain("H2a",
            "the diagnostic must name the producing handler so the operator knows which upstream step is missing");
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Failed);
        repo.LastWrittenRun.ErrorDetail.Should().StartWith($"[{expectedCode}]");
        seams.Validator.CallCount.Should().Be(0);
        seams.Traps.CallCount.Should().Be(0);
        seams.Invariants.CallCount.Should().Be(0);
        seams.Cost.CallCount.Should().Be(0);
        seams.Registry.CallCount.Should().Be(0);
        seams.RegistryClient.UpdateColumnsCallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC2h_CustomerVaultMissing_ARunParameterDoesNotStandIn_FailsResumable()
    {
        // The customer vault is H2a's InterStepState.KeyVaultName; a stray run parameter of the same
        // name (no longer an accepted intake key since task 245b) must never stand in for it.
        var run = BuildRun();
        ClearInterStepStateValue(run, nameof(InterStepState.KeyVaultName));
        run.Parameters.NonSecret["keyVaultName"] = "vault-from-a-run-parameter";
        var repo = new FakeRepository(run, etag: "etag-2h-platform-vault");
        var handler = BuildHandler(repo, out var seams);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.MissingKeyVaultName);
        seams.Traps.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC2i_StampNames_FlowFromInterStepState_ToProbesCostAndRegistryColumns()
    {
        var run = BuildRun();
        // Intake carries the container type id; InterStepState carries the CUSTOMER stamp names from H2a.
        run.Parameters.NonSecret["containerTypeId"] = "ct-from-intake";
        var repo = new FakeRepository(run, etag: "etag-2i");
        var handler = BuildHandler(repo, out var seams);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        var trapRequest = seams.Traps.LastRequest!;
        trapRequest.ResourceGroupName.Should().Be(ResourceGroupName);
        trapRequest.AppServiceName.Should().Be(AppServiceName);
        trapRequest.KeyVaultName.Should().Be(KeyVaultName, "the trap probes check the CUSTOMER vault (H2a output)");
        trapRequest.ContainerTypeId.Should().Be("ct-from-intake", "T6 selects the SPE owning-app credential by container type (task 245b)");
        trapRequest.CustomerBusinessUnitId.Should().Be(CustomerBusinessUnitId, "T7 compares both slots' ExternalAccess__CustomerBusinessUnitId with H10's unit (task 265)");
        trapRequest.OntologyWriterClientId.Should().Be(OntologyWriterClientId, "T7 compares both slots' Ontology__Writer__ManagedIdentityClientId with H2a's writer (task 266)");
        trapRequest.OntologyWriterObjectId.Should().Be(OntologyWriterObjectId, "T3 checks the writer holds no Graph app role (task 266)");
        seams.Invariants.LastRequest!.ContainerTypeId.Should().Be("ct-from-intake", "I4 compares the BFF's container type with the run's (task 227c)");
        seams.Invariants.LastRequest.SpeContainerId.Should().Be(run.InterStepState.SpeContainerId ?? string.Empty,
            "I4 compares the BFF's container settings with H8's container (task 227c)");
        seams.Cost.LastRequest!.ResourceGroupName.Should().Be(ResourceGroupName);

        var columns = seams.RegistryClient.LastColumns!;
        columns["sprk_resourcegroupname"].Should().Be(ResourceGroupName);
        columns["sprk_appservicename"].Should().Be(AppServiceName);
        columns["sprk_keyvaultname"].Should().Be(KeyVaultName);
        columns["sprk_containertypeid"].Should().Be("ct-from-intake");
    }

    [Fact]
    public async Task AC2j_NoCustomerBusinessUnitInInterStepState_PassesEmptyToT7_NotAnH13Rejection()
    {
        var run = BuildRun();
        run.InterStepState.CustomerBusinessUnitId = null;
        var repo = new FakeRepository(run, etag: "etag-2j");
        var handler = BuildHandler(repo, out var seams);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>("T7 owns the verdict on a missing unit, not an H13 pre-check");
        seams.Traps.LastRequest!.CustomerBusinessUnitId.Should().BeEmpty();
    }

    [Fact]
    public async Task AC2k_NoOntologyWriterInInterStepState_PassesEmptyToT7AndT3_NotAnH13Rejection()
    {
        var run = BuildRun();
        run.InterStepState.OntologyWriterClientId = null;
        run.InterStepState.OntologyWriterObjectId = null;
        var repo = new FakeRepository(run, etag: "etag-2k");
        var handler = BuildHandler(repo, out var seams);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>("T7 and T3 own the verdict on a missing writer, not an H13 pre-check");
        seams.Traps.LastRequest!.OntologyWriterClientId.Should().BeEmpty();
        seams.Traps.LastRequest.OntologyWriterObjectId.Should().BeEmpty();
    }

    private static void ClearInterStepStateValue(ProvisioningRun run, string property)
    {
        switch (property)
        {
            case nameof(InterStepState.ResourceGroupName): run.InterStepState.ResourceGroupName = null; break;
            case nameof(InterStepState.AppServiceName): run.InterStepState.AppServiceName = null; break;
            case nameof(InterStepState.KeyVaultName): run.InterStepState.KeyVaultName = null; break;
            default: throw new ArgumentOutOfRangeException(nameof(property), property, "Unknown InterStepState property.");
        }
    }

    // ---------- AC-3 extended validate script Failure ----------

    [Fact]
    public async Task AC3_ExtendedValidateFailure_FailsQuarantine()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-3");
        var handler = BuildHandler(repo, out var seams,
            configureSeams: s => s.Validator = FakeValidator.Failure(new[] { "bff-healthz", "sample-analysis" }, "500 from /healthz | sample analysis timed out"));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(H13Rejections.ExtendedValidationFailed);
        failure.Diagnostic.Should().Contain("SC #5").And.Contain("2 failing check");
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Quarantined);
        seams.Registry.CallCount.Should().Be(0, "registry PATCH never runs on failure");
    }

    // ---------- ISS-035: a later success clears the earlier failure ----------

    [Fact]
    public async Task ISS035_FailedThenResumedAndSucceeded_ClearsItsMarkerAndLeavesFailedHandlers()
    {
        // First pass: extended validation fails -> the failure marker is written and (as the dispatcher's outcome
        // applier does) H13 is recorded in FailedHandlers.
        var repo = new FakeRepository(BuildRun(), etag: "etag-iss035");
        var handler = BuildHandler(repo, out _,
            configureSeams: s => s.Validator = FakeValidator.Failure(new[] { "bff-healthz" }, "500 from /healthz"));
        var failed = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);
        failed.Should().BeOfType<HandlerResult.Failure>();
        var run = repo.LastWrittenRun!;
        run.MarkPhaseFailed("H13", RunStatus.Failed, "[h13-extended-validation-failed] 500");
        var markerKey = run.GateStates.Single(g => g.Value.Status == GateState.Pending && g.Value.FailureOfHandler == "H13").Key;

        // Second pass (operator fixed it and resumed): everything is green now.
        var resumedRepo = new FakeRepository(run, etag: "etag-iss035-2");
        var resumed = BuildHandler(resumedRepo, out _);
        var result = await resumed.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        var final = resumedRepo.LastWrittenRun!;
        final.Status.Should().Be(RunStatus.Completed);
        final.FailedHandlers.Should().NotContain("H13", "H13 succeeded, so it is no longer a failed handler");
        final.GateStates[markerKey].Status.Should().Be(GateState.Cleared);
        final.GateStates[markerKey].VerifierHandler.Should().Be("system:handler-succeeded");
        final.GateStates[markerKey].VerifiedAt.Should().NotBeNull();
        final.GateStates.Values.Should().NotContain(g => g.Status == GateState.Pending, "nothing is owed on a Completed run");
    }

    // ---------- P3 review D2: a resumed H13 still needs every dependency ----------

    [Theory]
    [InlineData("H9b")]
    [InlineData("H11c")]
    [InlineData("H11b")]
    [InlineData("H7c")]
    public async Task D2_ResumedAfterADeployAddedADependency_TheMissingHandler_IsRefused_NeverCompleted(string missing)
    {
        // A run that failed at H13 before the deploy that added the dependency: H14 done, the new handler never ran,
        // and the operator resumes (which re-dispatches H13 without the DAG's readiness check).
        var run = BuildRun();
        foreach (var phase in run.CompletedPhases.Where(p => p.Phase == missing).ToList()) { run.CompletedPhases.Remove(phase); }
        run.Status = RunStatus.Running;
        run.CurrentPhase = "H13";
        var repo = new FakeRepository(run, etag: "etag-d2");
        var handler = BuildHandler(repo, out var seams);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.DependenciesIncomplete);
        failure.Diagnostic.Should().Contain(missing);
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Failed);
        repo.LastWrittenRun.CompletedPhases.Should().NotContain(p => p.Phase == "H13");
        seams.Validator.CallCount.Should().Be(0);
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task D2_EveryDependencyComplete_IncludingASkipCompletion_Proceeds()
    {
        // H11c skipped (eBilling not deployed): its skip records a CompletedPhase like any completion.
        var run = BuildRun();
        foreach (var phase in run.CompletedPhases.Where(p => p.Phase == "H11c").ToList()) { run.CompletedPhases.Remove(phase); }
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = "H11c",
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            IdempotencyKey = $"billing-admin-role-{CustomerId}",
            JobId = RunId,
        });
        var repo = new FakeRepository(run, etag: "etag-d2-skip");
        var handler = BuildHandler(repo, out var seams);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Completed);
        seams.Validator.CallCount.Should().Be(1);
    }

    // ---------- AC-4 extended validate script infra fault ----------

    [Fact]
    public async Task AC4_ExtendedValidateInfraFault_FailsResumable()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-4");
        var handler = BuildHandler(repo, out _,
            configureSeams: s => s.Validator = FakeValidator.Throws(new FileNotFoundException("script missing")));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.ExtendedValidationInfraFault);
    }

    // ---------- AC-5 trap fail branches (7 tests) ----------

    [Theory]
    [InlineData(TrapKind.T1KeyVaultReferenceIdentity, H13Rejections.TrapT1Failed)]
    [InlineData(TrapKind.T2DataverseAppUser, H13Rejections.TrapT2Failed)]
    [InlineData(TrapKind.T3GraphAppRoleParity, H13Rejections.TrapT3Failed)]
    [InlineData(TrapKind.T4ExchangePolicyCount, H13Rejections.TrapT4Failed)]
    [InlineData(TrapKind.T5SlotMiKvRbac, H13Rejections.TrapT5Failed)]
    [InlineData(TrapKind.T6SpeConfidentialClient, H13Rejections.TrapT6Failed)]
    [InlineData(TrapKind.T7CustomerIdentityExplicit, H13Rejections.TrapT7Failed)]
    public async Task AC5_TrapFailBranch_FailsQuarantineWithDistinctCode(TrapKind failingTrap, string expectedCode)
    {
        var repo = new FakeRepository(BuildRun(), etag: $"etag-5-{failingTrap}");
        var handler = BuildHandler(repo, out var seams,
            configureSeams: s => s.Traps = FakeTrapVerifier.WithFailure(failingTrap, "expected X observed Y"));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(expectedCode);
        failure.Diagnostic.Should().Contain("silent-fail trap detected");
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Quarantined);
        seams.Registry.CallCount.Should().Be(0);
    }

    // ---------- AC-6 invariant fail branches (4 tests) ----------

    [Theory]
    [InlineData(InvariantKind.I2AiSearchTenantFilter, H13Rejections.InvariantI2Failed)]
    [InlineData(InvariantKind.I3CosmosPartitionKey, H13Rejections.InvariantI3Failed)]
    [InlineData(InvariantKind.I4SpeContainerResolver, H13Rejections.InvariantI4Failed)]
    [InlineData(InvariantKind.I5GraphTokenTenant, H13Rejections.InvariantI5Failed)]
    public async Task AC6_InvariantFailBranch_FailsQuarantineWithDistinctCode(InvariantKind failing, string expectedCode)
    {
        var repo = new FakeRepository(BuildRun(), etag: $"etag-6-{failing}");
        var handler = BuildHandler(repo, out _,
            configureSeams: s => s.Invariants = FakeInvariantVerifier.WithFailure(failing, "sample violation"));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(expectedCode);
        failure.Diagnostic.Should().Contain("tenant-isolation invariant VIOLATED");
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Quarantined);
    }

    // ---------- AC-7 trap verifier InfraFault ----------

    [Fact]
    public async Task AC7_TrapVerifierInfraFault_FailsResumable()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-7");
        var handler = BuildHandler(repo, out _,
            configureSeams: s => s.Traps = FakeTrapVerifier.WithInfraFault(TrapKind.T3GraphAppRoleParity, "Graph 503"));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.TrapVerifierInfraFault);
        failure.Diagnostic.Should().Contain("Graph 503");
    }

    // ---------- AC-8 invariant verifier InfraFault ----------

    [Fact]
    public async Task AC8_InvariantVerifierInfraFault_FailsResumable()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-8");
        var handler = BuildHandler(repo, out _,
            configureSeams: s => s.Invariants = FakeInvariantVerifier.WithInfraFault(InvariantKind.I2AiSearchTenantFilter, "endpoint 404"));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.InvariantVerifierInfraFault);
    }

    // ---------- AC-11a cost drift advisory-warn (default) ----------

    [Fact]
    public async Task AC11a_CostDriftAdvisoryWarnDefault_SucceedsWithAdvisoryOnRun()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-11a");
        var handler = BuildHandler(repo, out var seams,
            configureSeams: s => s.Cost = FakeCostChecker.OverBudget(observed: 620m, expected: 400m, drift: 0.55m));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Completed);
        repo.LastWrittenRun.ErrorDetail.Should().NotBeNull();
        repo.LastWrittenRun.ErrorDetail!.Should().Contain("advisory");
        repo.LastWrittenRun.ErrorDetail.Should().Contain("cost-drift");
        seams.Registry.CallCount.Should().Be(1, "advisory drift does NOT block the Ready transition");
    }

    // ---------- AC-11b cost drift fail-run (opted-in) ----------

    [Fact]
    public async Task AC11b_CostDriftFailsRunOptIn_FailsQuarantine()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-11b");
        var handler = BuildHandler(repo, out var seams,
            configureSeams: s => s.Cost = FakeCostChecker.OverBudget(observed: 620m, expected: 400m, drift: 0.55m),
            configureOptions: o => o.CostDriftFailsRun = true);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(H13Rejections.CostDriftExceeded);
        seams.Registry.CallCount.Should().Be(0);
    }

    // ---------- AC-12 cost query infra fault ----------

    [Fact]
    public async Task AC12_CostQueryInfraFault_FailsResumable()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-12");
        var handler = BuildHandler(repo, out _,
            configureSeams: s => s.Cost = FakeCostChecker.Throws(new InvalidOperationException("az not on PATH")));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.CostQueryInfraFault);
    }

    // ---------- AC-13 registry updater Failure ----------
    // MED#10 SESSION-19 INVERTED (customer-provisioning-orchestration-r1
    // adversarial e2e verify workflow wepdcb8we): under Cosmos-first ordering,
    // setupstatus PATCH failure fires AFTER Cosmos-Completed lands, so the run
    // IS complete — the failure surfaces as a REGISTRY-STALE warning log +
    // HandlerResult.Success. Operator SKILL Step 6a picks up the residual PATCH.
    // Prior behavior (return Resumable + H13Rejections.RegistryUpdateFailed) is
    // no longer correct because it would re-flip Cosmos to Failed on the next
    // retry, violating single-writer / Cosmos-authoritative semantics.

    [Fact]
    public async Task AC13_RegistryUpdaterFailure_SucceedsWithRegistryStaleWarning_BucketB_MED10()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-13");
        var handler = BuildHandler(repo, out var seams,
            configureSeams: s => s.Registry = FakeRegistryUpdater.Failure("PATCH 412 ETag conflict"));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>(
            "MED#10 SESSION-19 Cosmos-first: Cosmos-Completed landed FIRST; registry-updater failure is now log-and-tolerate (operator SKILL Step 6a picks up).");
        repo.LastWrittenRun.Should().NotBeNull("Cosmos write happened BEFORE the registry PATCH attempt");
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Completed);
        seams.Registry.CallCount.Should().Be(1, "setupstatus PATCH was attempted even though it failed");
    }

    // ---------- AC-14 registry updater throws ----------
    // MED#10 SESSION-19 INVERTED — same rationale as AC-13.

    [Fact]
    public async Task AC14_RegistryUpdaterThrows_SucceedsWithRegistryStaleWarning_BucketB_MED10()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-14");
        var handler = BuildHandler(repo, out var seams,
            configureSeams: s => s.Registry = FakeRegistryUpdater.Throws(new InvalidOperationException("token acquisition failed")));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>(
            "MED#10 SESSION-19 Cosmos-first: setupstatus PATCH throw is log-and-tolerate (operator SKILL Step 6a picks up).");
        repo.LastWrittenRun.Should().NotBeNull("Cosmos-Completed persisted BEFORE the throw");
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Completed);
    }

    // ---------- MED#10 SESSION-19 Cosmos-first ordering (new tests) ----------

    /// <summary>
    /// MED#10 SESSION-19 (customer-provisioning-orchestration-r1 adversarial e2e
    /// verify workflow wepdcb8we). Given the Cosmos-first ordering: when the
    /// Cosmos ReplaceRunAsync returns Conflict, NO registry PATCH (neither
    /// promoted-columns via UpdateColumnsAsync nor setupstatus via
    /// TransitionToReadyAsync) must be attempted. This is the whole point of
    /// Cosmos-first — the caller's OWN write fails safely, and no external
    /// state is touched.
    /// </summary>
    [Fact]
    public async Task H13_CosmosConflict_DoesNotMutateRegistry_BucketB_MED10()
    {
        var run = BuildRun();
        var winner = BuildRun();
        winner.Status = RunStatus.Completed;
        var repo = new FakeRepository(run, etag: "etag-med10-conflict")
        {
            ForceConflictOnNextReplace = true,
            ConflictWinningRun = winner,
            ConflictWinningEtag = "etag-med10-winner",
        };
        var handler = BuildHandler(repo, out var seams);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.ConcurrentWriteConflict);
        failure.Diagnostic.Should().Contain("MED#10 SESSION-19",
            "the diagnostic must cite the Cosmos-first ordering so operators know registry is untouched");

        seams.Registry.CallCount.Should().Be(0,
            "MED#10 Cosmos-first: setupstatus PATCH MUST NOT run on Cosmos Conflict — registry is untouched");
        seams.RegistryClient.UpdateColumnsCallCount.Should().Be(0,
            "MED#10 Cosmos-first: promoted-columns PATCH MUST NOT run on Cosmos Conflict — registry is untouched");
        repo.ReplaceCallCount.Should().Be(1, "single Cosmos write attempt; Conflict returned; no retry from H13");
    }

    /// <summary>
    /// MED#10 SESSION-19 (customer-provisioning-orchestration-r1 adversarial e2e
    /// verify workflow wepdcb8we). Given the Cosmos-first ordering: when the
    /// Cosmos ReplaceRunAsync succeeds (run IS Completed) but the subsequent
    /// promoted-columns registry PATCH fails, the handler returns
    /// HandlerResult.Success — the run is authoritatively complete and the
    /// operator SKILL Step 6a picks up the residual PATCH. This is the
    /// documented trade-off: Cosmos-authoritative with brief registry lag is
    /// strictly better than the SESSION 18 alternative of registry-Ready +
    /// Cosmos-Running for the same window. The subsequent TransitionToReadyAsync
    /// MUST also be skipped when the columns PATCH failed (registry is already
    /// declared stale — piling on with another PATCH just risks additional
    /// error noise without changing operator-side recovery cost).
    /// </summary>
    [Fact]
    public async Task H13_CosmosSuccess_ThenColumnsFailure_ReturnsSuccessWithLog_BucketB_MED10()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-med10-cols-fail");
        var handler = BuildHandler(repo, out var seams,
            configureRegistryClient: c => c.UpdateColumnsBehavior = ()
                => new RegistryUpdateOutcome.Failure("PATCH 412 ETag conflict on promoted columns"));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>(
            "MED#10 SESSION-19: Cosmos-Completed lands FIRST; promoted-columns failure is log-and-tolerate.");
        repo.LastWrittenRun.Should().NotBeNull("Cosmos-Completed persisted BEFORE the registry PATCH attempt");
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Completed);
        seams.RegistryClient.UpdateColumnsCallCount.Should().Be(1,
            "the promoted-columns PATCH WAS attempted (it just failed)");
        seams.Registry.CallCount.Should().Be(0,
            "when the columns PATCH failed, we short-circuit the subsequent setupstatus PATCH (registry is already declared stale)");
    }

    // ---------- AC-15 idempotency (level-3 durable no-op) ----------

    [Fact]
    public async Task AC15_Idempotent_MatchingCompletedPhase_IsNoOp_NoSeamInvoked()
    {
        var run = BuildRun();
        var expectedKey = H13E2EAcceptanceGateHandler.BuildIdempotencyKey(CustomerId, BuildId);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = "H13",
            IdempotencyKey = expectedKey,
            StartedAt = DateTimeOffset.UtcNow.AddMinutes(-2),
            CompletedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            JobId = "prior-run",
        });
        var repo = new FakeRepository(run, etag: "etag-15");
        var handler = BuildHandler(repo, out var seams);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        ((HandlerResult.Success)result).IdempotencyKey.Should().Be(expectedKey);
        repo.LastWrittenRun.Should().BeNull("idempotent no-op does not mutate state");
        seams.Validator.CallCount.Should().Be(0);
        seams.Traps.CallCount.Should().Be(0);
        seams.Invariants.CallCount.Should().Be(0);
        seams.Cost.CallCount.Should().Be(0);
        seams.Registry.CallCount.Should().Be(0);
        seams.Validator.CensusCallCount.Should().Be(0, "a completed run is a no-op — the census is not re-run");
    }

    // ---------- AC-16 idempotency-key format determinism ----------

    [Fact]
    public void AC16_IdempotencyKey_Deterministic_CustomerIdAndBuildId()
    {
        var k1 = H13E2EAcceptanceGateHandler.BuildIdempotencyKey("acme", "ci-42");
        var k2 = H13E2EAcceptanceGateHandler.BuildIdempotencyKey("acme", "ci-42");
        k1.Should().Be(k2);
        k1.Should().Be("validate-acme-ci-42");

        H13E2EAcceptanceGateHandler.BuildIdempotencyKey("acme", "ci-43").Should().NotBe(k1,
            "new build => new key => re-verifies from scratch");
        H13E2EAcceptanceGateHandler.BuildIdempotencyKey("other", "ci-42").Should().NotBe(k1);
    }

    // ---------- AC-17 run not found ----------

    [Fact]
    public async Task AC17_RunNotFound_ReturnsResumableFailure()
    {
        var repo = new FakeRepository(run: null, etag: null);
        var handler = BuildHandler(repo, out _);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.RunNotFound);
    }

    // ---------- AC-18 handler-id mismatch ----------

    [Fact]
    public async Task AC18_HandlerIdMismatch_Throws()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-18");
        var handler = BuildHandler(repo, out _);
        var wrongEnvelope = new HandlerEnvelope
        {
            HandlerId = "H2a",
            RunId = RunId,
            CustomerId = CustomerId,
            ParametersJson = "{}",
            EnqueuedAt = DateTimeOffset.UtcNow,
        };

        var act = async () => await handler.HandleAsync(wrongEnvelope, CancellationToken.None);
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*mismatched HandlerId*");
    }

    // ---------- AC-19 trap rejection code mapping ----------

    [Theory]
    [InlineData(TrapKind.T1KeyVaultReferenceIdentity, H13Rejections.TrapT1Failed)]
    [InlineData(TrapKind.T2DataverseAppUser, H13Rejections.TrapT2Failed)]
    [InlineData(TrapKind.T3GraphAppRoleParity, H13Rejections.TrapT3Failed)]
    [InlineData(TrapKind.T4ExchangePolicyCount, H13Rejections.TrapT4Failed)]
    [InlineData(TrapKind.T5SlotMiKvRbac, H13Rejections.TrapT5Failed)]
    [InlineData(TrapKind.T6SpeConfidentialClient, H13Rejections.TrapT6Failed)]
    [InlineData(TrapKind.T7CustomerIdentityExplicit, H13Rejections.TrapT7Failed)]
    public void AC19_MapTrapKindToRejectionCode_IsDistinctPerTrap(TrapKind kind, string expectedCode)
    {
        H13E2EAcceptanceGateHandler.MapTrapKindToRejectionCode(kind).Should().Be(expectedCode);
    }

    // ---------- AC-20 invariant rejection code mapping ----------

    [Theory]
    [InlineData(InvariantKind.I2AiSearchTenantFilter, H13Rejections.InvariantI2Failed)]
    [InlineData(InvariantKind.I3CosmosPartitionKey, H13Rejections.InvariantI3Failed)]
    [InlineData(InvariantKind.I4SpeContainerResolver, H13Rejections.InvariantI4Failed)]
    [InlineData(InvariantKind.I5GraphTokenTenant, H13Rejections.InvariantI5Failed)]
    public void AC20_MapInvariantKindToRejectionCode_IsDistinctPerInvariant(InvariantKind kind, string expectedCode)
    {
        H13E2EAcceptanceGateHandler.MapInvariantKindToRejectionCode(kind).Should().Be(expectedCode);
    }

    // ---------- AC-21 aggregation priority — trap Failed wins over invariant Failed ----------

    [Fact]
    public async Task AC21_TrapFailedTakesPriorityOverInvariantFailed()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-21");
        var handler = BuildHandler(repo, out _,
            configureSeams: s =>
            {
                s.Traps = FakeTrapVerifier.WithFailure(TrapKind.T1KeyVaultReferenceIdentity, "trap wins");
                s.Invariants = FakeInvariantVerifier.WithFailure(InvariantKind.I2AiSearchTenantFilter, "should not surface");
            });

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(H13Rejections.TrapT1Failed, "trap failure has higher priority in aggregation");
    }

    // ---------- AC-22..27 keyless (task 230b) ----------

    [Fact]
    public async Task AC22_MissingBffAppRegId_FailsResumable_NoSeamInvoked()
    {
        var run = BuildRun();
        run.InterStepState.BffAppRegId = null;
        var repo = new FakeRepository(run, etag: "etag-22");
        var handler = BuildHandler(repo, out var seams);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.MissingBffAppRegId);
        failure.Diagnostic.Should().Contain("H3").And.Contain("api://");
        seams.Validator.CallCount.Should().Be(0);
        seams.Keyless.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC22b_CompletedRun_MissingBffAppRegId_StaysANoOp()
    {
        // The BffAppRegId guard runs after the level-3 idempotency short-circuit: a completed run is never re-judged.
        var run = BuildRun();
        run.InterStepState.BffAppRegId = null;
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = H13E2EAcceptanceGateHandler.HandlerIdentifier,
            IdempotencyKey = H13E2EAcceptanceGateHandler.BuildIdempotencyKey(CustomerId, BuildId),
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            JobId = RunId,
        });
        var repo = new FakeRepository(run, etag: "etag-22b");
        var handler = BuildHandler(repo, out var seams);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        seams.Validator.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC23_StampAcceptsKeys_FailsQuarantine_NamingTheViolations()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-23");
        var handler = BuildHandler(repo, out var seams,
            configureSeams: s => s.Keyless = FakeKeyless.Of(new StampKeylessOutcome.Failed(new[]
            {
                "Microsoft.Storage/storageAccounts 'sprkacmesa': allowSharedKeyAccess is not false",
                "App Service 'acme-bff' slot 'staging': app setting 'AzureOpenAI__ApiKey' is a key",
            })));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(H13Rejections.StampKeyAuthEnabled);
        failure.Diagnostic.Should().Contain("allowSharedKeyAccess").And.Contain("AzureOpenAI__ApiKey")
            .And.Contain("give it an empty value on the production and the staging slot");
        // That remedy passes both checks: a blank setting carries no key, and its name is still there.
        StampKeySettingCatalog.KeyBearingSettingNames([("AzureOpenAI__ApiKey", "")]).Should().BeEmpty();
        KeptAppSettings.Missing(["AzureOpenAI__ApiKey"], ["AzureOpenAI__ApiKey"]).Should().BeEmpty();
        seams.Registry.CallCount.Should().Be(0, "a stamp that accepts keys never reaches Ready");
    }

    [Fact]
    public async Task AC24_KeylessInfraFault_FailsResumable()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-24");
        var handler = BuildHandler(repo, out _,
            configureSeams: s => s.Keyless = FakeKeyless.Of(new StampKeylessOutcome.InfraFault("ARM GET returned HTTP 429")));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.StampKeylessInfraFault);
    }

    [Fact]
    public async Task AC25_KeylessVerifierThrows_IsAnInfraFault_FailsResumable()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-25");
        var handler = BuildHandler(repo, out _,
            configureSeams: s => s.Keyless = FakeKeyless.Throws(new HttpRequestException("socket closed")));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(H13Rejections.StampKeylessInfraFault);
    }

    [Fact]
    public async Task AC26_ValidationInconclusive_FailsResumable_NotQuarantine()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-26");
        var handler = BuildHandler(repo, out _,
            configureSeams: s => s.Validator = FakeValidator.Inconclusive(new[] { "keyless-proof-redis" }, "keyless-proof-redis: unreachable (redis-connection)"));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable, "no check failed — a transient fault reaches no verdict");
        failure.RejectionCode.Should().Be(H13Rejections.ExtendedValidationInconclusive);
        failure.Diagnostic.Should().Contain("keyless-proof-redis");
    }

    [Fact]
    public async Task AC27_BffAppRegIdAndStampCoordinates_ReachTheCollaborators()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-27");
        var handler = BuildHandler(repo, out var seams);

        await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        seams.Validator.LastRequest!.BffAppRegId.Should().Be(run.InterStepState.BffAppRegId,
            "the keyless proof's token audience is H3's app registration");
        seams.Keyless.LastRequest.Should().BeEquivalentTo(new
        {
            ResourceGroupName = run.InterStepState.ResourceGroupName,
            AppServiceName = run.InterStepState.AppServiceName,
        }, o => o.ExcludingMissingMembers());
    }

    // ---------- AC-28..35 (task 260, ISS-014): the secure-record isolation census gates Ready ----------

    [Fact]
    public async Task AC28_CensusIsolated_IsCalledOnceWithTheStampCoordinates_AndItsGateIsVerified()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-28");
        var handler = BuildHandler(repo, out var seams);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        seams.Validator.CensusCallCount.Should().Be(1);
        seams.Validator.LastCensusRequest!.BffAppRegId.Should().Be(run.InterStepState.BffAppRegId);
        seams.Validator.LastCensusRequest.BffApiUrl.Should().Be(BffApiUrl);
        repo.LastWrittenRun!.GateStates[H13Gates.SecureIsolationVerified].Status.Should().Be(GateState.Verified);
        seams.Registry.CallCount.Should().Be(1);
    }

    [Fact]
    public async Task AC29_CensusFindings_Quarantines_WithTheFindings_AndNeverReachesReady()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-29");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => ((FakeValidator)s.Validator).Census = () =>
            new SecureIsolationCensusOutcome.NotIsolated("findings", "SecureBusinessUnitHasUsers",
                new[] { "SecureBusinessUnitHasUsers: 'Moved Attorney' sits in the Secure Record unit." }));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(H13Rejections.SecureIsolationNotIsolated);
        failure.Diagnostic.Should().Contain("Moved Attorney").And.Contain("SecureBusinessUnitHasUsers");
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Quarantined);
        seams.Registry.CallCount.Should().Be(0, "a run whose census is not isolated never reaches Ready");
    }

    [Fact]
    public async Task AC30_CensusInert_Quarantines_InertIsNeverAPass()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-30");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => ((FakeValidator)s.Validator).Census = () =>
            new SecureIsolationCensusOutcome.NotIsolated("inert", "SecureBusinessUnitNotFound",
                new[] { "SecureBusinessUnitNotFound: Secure Record BU not found" }));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(H13Rejections.SecureIsolationInert);
        failure.Diagnostic.Should().Contain("H7b");
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC31_CensusCallFailed_Quarantines()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-31");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => ((FakeValidator)s.Validator).Census = () =>
            new SecureIsolationCensusOutcome.Failed("secure-isolation-census: the customer BFF refused the L2 identity (HTTP 403)."));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(H13Rejections.SecureIsolationCensusFailed);
        failure.Diagnostic.Should().Contain("HTTP 403");
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC32_CensusInconclusive_IsResumable_AndNeverReachesReady()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-32");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => ((FakeValidator)s.Validator).Census = () =>
            new SecureIsolationCensusOutcome.Inconclusive("secure-isolation-census: the BFF could not read the census (status 'error')"));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.SecureIsolationInconclusive);
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC33_CensusCallThrows_IsResumable_NeverReady()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-33");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => ((FakeValidator)s.Validator).Census = () =>
            throw new HttpRequestException("socket closed"));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.SecureIsolationInconclusive);
        failure.Diagnostic.Should().Contain("socket closed");
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC34_CensusNotIsolated_WinsOverAnInconclusiveLiveCheck()
    {
        // A verdict against the stamp outranks a transient fault elsewhere: resuming would not clear it.
        var repo = new FakeRepository(BuildRun(), etag: "etag-34");
        var handler = BuildHandler(repo, out _, configureSeams: s =>
        {
            s.Validator = FakeValidator.Inconclusive(new[] { "keyless-proof-redis" }, "keyless-proof-redis: unreachable");
            ((FakeValidator)s.Validator).Census = () =>
                new SecureIsolationCensusOutcome.NotIsolated("findings", "OwnerTeamHasMembers", new[] { "OwnerTeamHasMembers: x" });
        });

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(H13Rejections.SecureIsolationNotIsolated);
    }

    [Fact]
    public async Task AC35_ATrapFailure_StillOutranksTheCensus()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-35");
        var handler = BuildHandler(repo, out _, configureSeams: s =>
        {
            s.Traps = FakeTrapVerifier.WithFailure(TrapKind.T2DataverseAppUser, "missing app user");
            ((FakeValidator)s.Validator).Census = () =>
                new SecureIsolationCensusOutcome.NotIsolated("findings", "OwnerTeamHasMembers", new[] { "OwnerTeamHasMembers: x" });
        });

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(H13Rejections.TrapT2Failed);
    }

    // ---------- AC-36..39 (task 263, #1562): the customer mailbox gates Ready ----------

    [Fact]
    public async Task AC36_MailboxPassed_IsCalledWithTheRunsCoordinates_AndItsGateIsVerified()
    {
        var run = BuildRun();
        run.Parameters.NonSecret["exchangePolicyScopeGroupId"] = "scope-group";
        run.Parameters.NonSecret["communicationDefaultMailbox"] = "acme@contoso.com";
        run.Parameters.NonSecret["displayName"] = "Acme Corporation";
        var repo = new FakeRepository(run, etag: "etag-36");
        var handler = BuildHandler(repo, out _, configureSeams: s => s.Mailbox = _mailboxVerifier);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        _mailboxVerifier.Requests.Should().ContainSingle().Which.Should().Be(new CustomerMailboxVerificationRequest(
            CustomerId, RunId, TenantId, "uami-client-id", "scope-group", "Acme Corporation", "acme@contoso.com", DataverseUrl, "bff-appreg-id"));
        repo.LastWrittenRun!.GateStates[H13Gates.CustomerMailboxVerified].Status.Should().Be(GateState.Verified);
    }

    [Fact]
    public async Task AC37_MailboxFailed_Quarantines_AndNeverReachesReady()
    {
        _mailboxVerifier.Outcome = new CustomerMailboxVerificationOutcome.Failed(new[] { "The stamp has no active sprk_communicationaccount row for 'acme@contoso.com'." });
        var repo = new FakeRepository(BuildRun(), etag: "etag-37");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => s.Mailbox = _mailboxVerifier);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(H13Rejections.CustomerMailboxFailed);
        failure.Diagnostic.Should().Contain("no active sprk_communicationaccount row");
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC38_MailboxInconclusive_IsResumable_AndNeverReachesReady()
    {
        _mailboxVerifier.Outcome = new CustomerMailboxVerificationOutcome.Inconclusive("sidecar timeout");
        var repo = new FakeRepository(BuildRun(), etag: "etag-38");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => s.Mailbox = _mailboxVerifier);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.CustomerMailboxInconclusive);
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC39_MailboxCheckThrows_IsResumable_NotAnEscape()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-39");
        var handler = BuildHandler(repo, out _, configureSeams: s => s.Mailbox = new ThrowingMailboxVerifier());

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(H13Rejections.CustomerMailboxInconclusive);
    }

    // ---------- AC-40..43 (ISS-050, #3379): the ontology worklist row gates Ready ----------

    [Fact]
    public async Task AC40_WorklistPassed_IsCalledWithTheRunsCoordinates_AndItsGateIsVerified()
    {
        var gridRows = new FakeGridRowVerifier();
        var repo = new FakeRepository(BuildRun(), etag: "etag-40");
        var handler = BuildHandler(repo, out _, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        gridRows.RequestsFor(WorklistGridConfiguration.FixedRowId).Should().ContainSingle()
            .Which.Should().Be(new GridConfigurationRowRequest(CustomerId, RunId, TenantId, DataverseUrl));
        repo.LastWrittenRun!.GateStates[H13Gates.WorklistConfigurationVerified].Status.Should().Be(GateState.Verified);
    }

    [Fact]
    public async Task AC41_WorklistFailed_Quarantines_AndNeverReachesReady()
    {
        var gridRows = new FakeGridRowVerifier();
        gridRows.Outcomes[WorklistGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Failed("the worklist row is ABSENT");
        var repo = new FakeRepository(BuildRun(), etag: "etag-41");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(H13Rejections.WorklistConfigurationFailed);
        failure.Diagnostic.Should().Contain("ABSENT").And.Contain("Apply-WorklistGridConfiguration.ps1");
        failure.Diagnostic.Should().NotContain("Resume H12b", "a resume never runs a completed H12b again");
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC42_WorklistInconclusive_IsResumable_AndNeverReachesReady()
    {
        var gridRows = new FakeGridRowVerifier();
        gridRows.Outcomes[WorklistGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Inconclusive("GET returned 503");
        var repo = new FakeRepository(BuildRun(), etag: "etag-42");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.WorklistConfigurationInconclusive);
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC43_WorklistCheckThrows_IsResumable_NotAnEscape()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-43");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => s.GridRows = new ThrowingGridRowVerifier(WorklistGridConfiguration.FixedRowId));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.WorklistConfigurationInconclusive);
        seams.Registry.CallCount.Should().Be(0);
    }

    // One fake for both fixed grid-configuration rows (7d worklist, 7g external record Documents): the outcome is chosen by the
    // row id of the definition the handler passes, so a test can fail one row while the other passes.
    private sealed class FakeGridRowVerifier : IGridConfigurationRowVerifier
    {
        public Dictionary<Guid, GridConfigurationRowOutcome> Outcomes { get; } = new();
        public List<(Guid RowId, GridConfigurationRowRequest Request)> Calls { get; } = new();

        public IEnumerable<GridConfigurationRowRequest> RequestsFor(Guid rowId) => Calls.Where(c => c.RowId == rowId).Select(c => c.Request);

        public Task<GridConfigurationRowOutcome> VerifyAsync(
            GridConfigurationRowRequest request, Func<FixedGridConfigurationDefinition> definition, CancellationToken cancellationToken)
        {
            var rowId = definition().RowId;
            Calls.Add((rowId, request));
            return Task.FromResult(Outcomes.TryGetValue(rowId, out var outcome) ? outcome : new GridConfigurationRowOutcome.Passed("ok"));
        }
    }

    // Throws for one row only (the other passes), so each row's catch is proven separately.
    private sealed class ThrowingGridRowVerifier(Guid throwsForRow) : IGridConfigurationRowVerifier
    {
        public Task<GridConfigurationRowOutcome> VerifyAsync(
            GridConfigurationRowRequest request, Func<FixedGridConfigurationDefinition> definition, CancellationToken cancellationToken)
            => definition().RowId == throwsForRow
                ? throw new InvalidOperationException("boom")
                : Task.FromResult<GridConfigurationRowOutcome>(new GridConfigurationRowOutcome.Passed("ok"));
    }

    // ---------- AC-44..47 (#2429): the customer owner teams (H7c) gate Ready ----------

    [Fact]
    public async Task AC44_OwnerTeamsPassed_IsCalledWithTheRunsCoordinates_AndItsGateIsVerified()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-44");
        var handler = BuildHandler(repo, out _, configureSeams: s => s.OwnerTeams = _ownerTeamsVerifier);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        _ownerTeamsVerifier.Requests.Should().ContainSingle().Which.Should().Be(new CustomerOwnerTeamsVerificationRequest(
            TenantId, DataverseUrl, "bff-appreg-id", CustomerBusinessUnitId, SubscriptionId, ResourceGroupName, AppServiceName));
        repo.LastWrittenRun!.GateStates[H13Gates.CustomerOwnerTeamsVerified].Status.Should().Be(GateState.Verified);
    }

    [Fact]
    public async Task AC45_OwnerTeamsFailed_Quarantines_AndNeverReachesReady()
    {
        _ownerTeamsVerifier.Outcome = new CustomerOwnerTeamsVerificationOutcome.Failed(
            new[] { "TEAM MEMBERS: 'Spaarke Restricted Content Owners' has 1 member(s); it must have none." });
        var repo = new FakeRepository(BuildRun(), etag: "etag-45");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => s.OwnerTeams = _ownerTeamsVerifier);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(H13Rejections.CustomerOwnerTeamsFailed);
        failure.Diagnostic.Should().Contain("TEAM MEMBERS");
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC46_OwnerTeamsInconclusive_IsResumable_AndNeverReachesReady()
    {
        _ownerTeamsVerifier.Outcome = new CustomerOwnerTeamsVerificationOutcome.Inconclusive("Dataverse 503");
        var repo = new FakeRepository(BuildRun(), etag: "etag-46");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => s.OwnerTeams = _ownerTeamsVerifier);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.CustomerOwnerTeamsInconclusive);
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC47_OwnerTeamsCheckThrows_IsResumable_NotAnEscape()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-47");
        var handler = BuildHandler(repo, out _, configureSeams: s => s.OwnerTeams = new ThrowingOwnerTeamsVerifier());

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(H13Rejections.CustomerOwnerTeamsInconclusive);
    }

    // ---------- #4645: an upgrade keeps the existing app settings ----------

    [Theory]
    [InlineData("kept", null)]
    [InlineData("kept in another case", null)]
    [InlineData("in a list H4b wrote whole", null)]
    [InlineData("gone", H13Rejections.AppSettingsMissing)]
    [InlineData("gone from staging only", null)]   // H9 rebuilds staging from production
    [InlineData("unreadable", H13Rejections.AppSettingsInconclusive)]
    public async Task ExistingAppSettings_EveryNameOfTheRunsFirstRead_IsStillOnProduction(string state, string? rejection)
    {
        const string name = "Some__List__3";
        var run = BuildRun();
        run.InterStepState.ProductionAppSettingNames = ["Existing__Setting", name];
        var settings = new FakeAppServiceSettings();
        settings.Slots["production"][state == "kept in another case" ? "SOME__LIST__3" : name] = "a-value-never-shown";
        switch (state)
        {
            case "in a list H4b wrote whole":
                settings.Slots["production"].Remove(name);
                run.InterStepState.RewrittenAppSettingLists = ["Some__List"];
                break;
            case "gone":
                settings.Slots["production"].Remove(name);
                run.InterStepState.RewrittenAppSettingLists = ["Another__List"];
                break;
            case "unreadable": settings.ReadFailure = "HTTP 403"; break;
        }
        var repo = new FakeRepository(run, etag: "etag-4645");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => s.AppSettings = settings);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        settings.Merges.Should().BeEmpty("H13 reads only");
        if (rejection is null)
        {
            result.Should().BeOfType<HandlerResult.Success>();
            repo.LastWrittenRun!.GateStates[H13Gates.AppSettingsKeptVerified].Status.Should().Be(GateState.Verified);
            return;
        }
        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(rejection);
        failure.Class.Should().Be(rejection == H13Rejections.AppSettingsMissing ? FailureClass.QuarantineRequired : FailureClass.Resumable);
        failure.Diagnostic.Should().Contain(state == "gone" ? name : "HTTP 403").And.NotContain("Existing__Setting");
        seams.Registry.CallCount.Should().Be(0);
    }

    [Theory]
    [InlineData(false, "recorded no app-setting names")]
    [InlineData(true, "held no app settings")]   // a first setup: there was no App Service yet
    public async Task ExistingAppSettings_NothingRecorded_IsReportedAsNotChecked_AndTheRunCompletes(bool emptyFirstRead, string reason)
    {
        var settings = new FakeAppServiceSettings { ReadFailure = "HTTP 403" };
        var run = BuildRun();
        run.InterStepState.ProductionAppSettingNames = emptyFirstRead ? [] : null;
        var repo = new FakeRepository(run, etag: "etag-4645b");
        var handler = BuildHandler(repo, out _, configureSeams: s => s.AppSettings = settings);

        (await handler.HandleAsync(BuildEnvelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        settings.ReadRequests.Should().BeEmpty();
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Completed);
        var gate = repo.LastWrittenRun!.GateStates[H13Gates.AppSettingsKeptVerified];
        gate.Status.Should().Be(GateState.Cleared, "it was not verified, and nothing is owed on a completed run");
        gate.Evidence!.Value.GetProperty("outcome").GetString().Should().Be("not-checked");
        gate.Evidence!.Value.GetProperty("reason").GetString().Should().Contain(reason);
    }

    private readonly FakeOwnerTeamsVerifier _ownerTeamsVerifier = new();

    private sealed class FakeOwnerTeamsVerifier : ICustomerOwnerTeamsVerifier
    {
        public CustomerOwnerTeamsVerificationOutcome Outcome { get; set; } = new CustomerOwnerTeamsVerificationOutcome.Passed("ok");
        public List<CustomerOwnerTeamsVerificationRequest> Requests { get; } = new();

        public Task<CustomerOwnerTeamsVerificationOutcome> VerifyAsync(CustomerOwnerTeamsVerificationRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(Outcome);
        }
    }

    private sealed class ThrowingOwnerTeamsVerifier : ICustomerOwnerTeamsVerifier
    {
        public Task<CustomerOwnerTeamsVerificationOutcome> VerifyAsync(CustomerOwnerTeamsVerificationRequest request, CancellationToken cancellationToken)
            => throw new InvalidOperationException("boom");
    }

    // ---------- AC-48..51 (#2300): the ontology policies H12b seeded gate Ready ----------

    [Fact]
    public async Task AC48_PoliciesPassed_IsCalledWithTheRunsCoordinates_AndItsGateIsVerified()
    {
        var policies = new FakePolicyVerifier();
        var repo = new FakeRepository(BuildRun(), etag: "etag-48");
        var handler = BuildHandler(repo, out _, configureSeams: s => s.Policies = policies);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        policies.Requests.Should().ContainSingle().Which.Should().Be(new PolicyConfigurationRequest(CustomerId, RunId, TenantId, DataverseUrl));
        repo.LastWrittenRun!.GateStates[H13Gates.PolicyConfigurationVerified].Status.Should().Be(GateState.Verified);
    }

    [Fact]
    public async Task AC49_PoliciesFailed_Quarantines_NamesTheFindingAndItsRemedy_AndNeverReachesReady()
    {
        var policies = new FakePolicyVerifier
        {
            Outcome = new PolicyConfigurationOutcome.Failed("1 finding(s): policy DO-TASK-OVERDUE is ABSENT", PolicyFindingKinds.Absent),
        };
        var repo = new FakeRepository(BuildRun(), etag: "etag-49");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => s.Policies = policies);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(H13Rejections.PolicyConfigurationFailed);
        failure.Diagnostic.Should().Contain("ABSENT").And.Contain(H13E2EAcceptanceGateHandler.PolicyRemedy(PolicyFindingKinds.Absent))
            .And.Contain("clear the quarantine and resume");
        failure.Diagnostic.Should().NotContain("resume H12b", "a resume never runs a completed H12b again")
            .And.NotContain("Resume H12b");
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public void AC49a_PolicyRemedy_AbsentRows_NamesAllThreeScripts_AndThatTheyCreateDisabledPolicies()
    {
        var remedy = H13E2EAcceptanceGateHandler.PolicyRemedy(PolicyFindingKinds.Absent);

        remedy.Should().Contain("Apply-DoLanePolicies.ps1 -CustomerBusinessUnit").And.Contain("-DefinitionPath config/know-promotion.policies.json")
            .And.Contain("Apply-IntakeApprovalPolicy.ps1 -CustomerBusinessUnit").And.Contain("-Verify -RequireRows")
            .And.Contain("create policies DISABLED").And.Contain("enable each policy the scripts created");
        remedy.Should().NotContain("rule domain", "an absent row is not a collision").And.NotContain("-Verify first");
    }

    [Fact]
    public void AC49b_PolicyRemedy_Drift_RunsTheScriptsWithVerifyFirst()
    {
        var remedy = H13E2EAcceptanceGateHandler.PolicyRemedy(PolicyFindingKinds.Drift);

        remedy.Should().Contain("-Verify first").And.Contain("Apply-DoLanePolicies.ps1").And.Contain("new version entry");
        remedy.Should().Contain("administrator settles", "the scripts refuse a pointer that is neither the definition's nor an administrator's publish");
        remedy.Should().NotContain("DISABLED", "nothing is created for a drift").And.NotContain("rule domain");
    }

    [Fact]
    public void AC49c_PolicyRemedy_DomainCollision_IsAnAdministratorsCall_AndSaysNotToRunTheScripts()
    {
        var remedy = H13E2EAcceptanceGateHandler.PolicyRemedy(PolicyFindingKinds.DomainCollision);

        remedy.Should().Contain("another rule domain").And.Contain("administrator must resolve").And.Contain("do NOT run the policy scripts");
        remedy.Should().NotContain("Apply-DoLanePolicies.ps1", "the scripts are not the remedy for a collision");
    }

    [Fact]
    public void AC49d_PolicyRemedy_MixedKinds_PutsTheCollisionFirst_AndKeepsEachRemedy()
    {
        var remedy = H13E2EAcceptanceGateHandler.PolicyRemedy(PolicyFindingKinds.DomainCollision | PolicyFindingKinds.Absent | PolicyFindingKinds.Drift);

        remedy.IndexOf("do NOT run the policy scripts", StringComparison.Ordinal).Should().BeLessThan(remedy.IndexOf("ABSENT", StringComparison.Ordinal));
        remedy.Should().Contain("create policies DISABLED").And.Contain("-Verify first");
    }

    [Fact]
    public void AC49e_PolicyRemedy_MissingOptionLabel_PointsAtTheSolution_NotTheScripts()
    {
        var remedy = H13E2EAcceptanceGateHandler.PolicyRemedy(PolicyFindingKinds.MissingOptionLabel);

        remedy.Should().Contain("option label").And.Contain("solution");
        remedy.Should().NotContain("Apply-DoLanePolicies.ps1");
    }

    [Fact]
    public async Task AC50_PoliciesInconclusive_IsResumable_AndNeverReachesReady()
    {
        var policies = new FakePolicyVerifier { Outcome = new PolicyConfigurationOutcome.Inconclusive("GET returned 503") };
        var repo = new FakeRepository(BuildRun(), etag: "etag-50");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => s.Policies = policies);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.PolicyConfigurationInconclusive);
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC51_PolicyCheckThrows_IsResumable_NotAnEscape()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-51");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => s.Policies = new ThrowingPolicyVerifier());

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.PolicyConfigurationInconclusive);
        seams.Registry.CallCount.Should().Be(0);
    }

    // ---------- AC-52..57 (#3426, D-51): the external record Documents row (step 7g) gates Ready ----------

    [Fact]
    public async Task AC52_ExternalDocumentsPassed_IsCalledWithTheRunsCoordinates_AndItsGateIsVerified()
    {
        var gridRows = new FakeGridRowVerifier();
        var repo = new FakeRepository(BuildRun(), etag: "etag-52");
        var handler = BuildHandler(repo, out _, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        gridRows.RequestsFor(ExternalRecordDocumentsGridConfiguration.FixedRowId).Should().ContainSingle()
            .Which.Should().Be(new GridConfigurationRowRequest(CustomerId, RunId, TenantId, DataverseUrl));
        gridRows.Calls.Select(c => c.RowId).Should().BeEquivalentTo(
            new[] { WorklistGridConfiguration.FixedRowId, ExternalRecordDocumentsGridConfiguration.FixedRowId, ExternalRecordInvoicesGridConfiguration.FixedRowId, ExternalRecordEventsGridConfiguration.FixedRowId, ExternalInvoiceFilesGridConfiguration.FixedRowId },
            "7d, 7g, 7h, 7i and 7j each run once");
        var gates = repo.LastWrittenRun!.GateStates;
        gates[H13Gates.ExternalRecordDocumentsConfigurationVerified].Status.Should().Be(GateState.Verified);
        H13Gates.ExternalRecordDocumentsConfigurationVerified.Should().Be("h13-external-record-documents-configuration");
    }

    [Fact]
    public async Task AC53_ExternalDocumentsFailed_Quarantines_AndNeverReachesReady()
    {
        var gridRows = new FakeGridRowVerifier();
        gridRows.Outcomes[ExternalRecordDocumentsGridConfiguration.FixedRowId] =
            new GridConfigurationRowOutcome.Failed("the external record documents row is ABSENT");
        var repo = new FakeRepository(BuildRun(), etag: "etag-53");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(H13Rejections.ExternalRecordDocumentsConfigurationFailed);
        failure.RejectionCode.Should().Be("h13-external-record-documents-configuration-failed");
        failure.Diagnostic.Should().Contain("ABSENT").And.Contain("Apply-ExternalRecordDocumentsGridConfiguration.ps1");
        failure.Diagnostic.Should().NotContain("Apply-WorklistGridConfiguration.ps1", "the remedy names this row's script");
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC54_ExternalDocumentsInconclusive_IsResumable_AndNeverReachesReady()
    {
        var gridRows = new FakeGridRowVerifier();
        gridRows.Outcomes[ExternalRecordDocumentsGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Inconclusive("GET returned 503");
        var repo = new FakeRepository(BuildRun(), etag: "etag-54");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.ExternalRecordDocumentsConfigurationInconclusive);
        failure.RejectionCode.Should().Be("h13-external-record-documents-configuration-inconclusive");
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC55_ExternalDocumentsCheckThrows_IsResumable_NotAnEscape()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-55");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => s.GridRows = new ThrowingGridRowVerifier(ExternalRecordDocumentsGridConfiguration.FixedRowId));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.ExternalRecordDocumentsConfigurationInconclusive);
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC56_WorklistPassesButDocumentsFail_StillQuarantines_WithTheDocumentsCode()
    {
        // The two rows are independent: a healthy worklist does not mask a missing Documents row, and the worklist's own code is not used.
        var gridRows = new FakeGridRowVerifier();
        gridRows.Outcomes[ExternalRecordDocumentsGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Failed("INACTIVE");
        var repo = new FakeRepository(BuildRun(), etag: "etag-56");
        var handler = BuildHandler(repo, out _, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(H13Rejections.ExternalRecordDocumentsConfigurationFailed);
    }

    [Fact]
    public async Task AC57_WorklistFailsAndDocumentsFail_ReportsTheWorklistFirst()
    {
        // Precedence (a4) before (a7): the worklist's quarantine code wins when both rows fail; fixing it surfaces the Documents row on the resume.
        var gridRows = new FakeGridRowVerifier();
        gridRows.Outcomes[WorklistGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Failed("ABSENT");
        gridRows.Outcomes[ExternalRecordDocumentsGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Failed("ABSENT");
        var repo = new FakeRepository(BuildRun(), etag: "etag-57");
        var handler = BuildHandler(repo, out _, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(H13Rejections.WorklistConfigurationFailed);
    }

    // ---------- AC-58..64 (#2960, D-25): the external record Invoices row (step 7h) gates Ready ----------

    [Fact]
    public async Task AC58_ExternalInvoicesPassed_IsCalledWithTheRunsCoordinates_AndItsGateIsVerified()
    {
        var gridRows = new FakeGridRowVerifier();
        var repo = new FakeRepository(BuildRun(), etag: "etag-58");
        var handler = BuildHandler(repo, out _, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        gridRows.RequestsFor(ExternalRecordInvoicesGridConfiguration.FixedRowId).Should().ContainSingle()
            .Which.Should().Be(new GridConfigurationRowRequest(CustomerId, RunId, TenantId, DataverseUrl));
        repo.LastWrittenRun!.GateStates[H13Gates.ExternalRecordInvoicesConfigurationVerified].Status.Should().Be(GateState.Verified);
        H13Gates.ExternalRecordInvoicesConfigurationVerified.Should().Be("h13-external-record-invoices-configuration");
    }

    [Fact]
    public async Task AC59_ExternalInvoicesFailed_Quarantines_AndNeverReachesReady()
    {
        var gridRows = new FakeGridRowVerifier();
        gridRows.Outcomes[ExternalRecordInvoicesGridConfiguration.FixedRowId] =
            new GridConfigurationRowOutcome.Failed("the external record invoices row is ABSENT");
        var repo = new FakeRepository(BuildRun(), etag: "etag-59");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(H13Rejections.ExternalRecordInvoicesConfigurationFailed);
        failure.RejectionCode.Should().Be("h13-external-record-invoices-configuration-failed");
        failure.Diagnostic.Should().Contain("ABSENT").And.Contain("Apply-ExternalRecordInvoicesGridConfiguration.ps1");
        failure.Diagnostic.Should().NotContain("Apply-WorklistGridConfiguration.ps1", "the remedy names this row's script")
            .And.NotContain("Apply-ExternalRecordDocumentsGridConfiguration.ps1");
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC60_ExternalInvoicesInconclusive_IsResumable_AndNeverReachesReady()
    {
        var gridRows = new FakeGridRowVerifier();
        gridRows.Outcomes[ExternalRecordInvoicesGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Inconclusive("GET returned 503");
        var repo = new FakeRepository(BuildRun(), etag: "etag-60");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.ExternalRecordInvoicesConfigurationInconclusive);
        failure.RejectionCode.Should().Be("h13-external-record-invoices-configuration-inconclusive");
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC61_ExternalInvoicesCheckThrows_IsResumable_NotAnEscape()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-61");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => s.GridRows = new ThrowingGridRowVerifier(ExternalRecordInvoicesGridConfiguration.FixedRowId));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.ExternalRecordInvoicesConfigurationInconclusive);
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC62_OtherRowsPassButInvoicesFail_StillQuarantines_WithTheInvoicesCode()
    {
        // The rows are independent: healthy worklist and Documents rows do not mask a missing Invoices row, and their codes are not used.
        var gridRows = new FakeGridRowVerifier();
        gridRows.Outcomes[ExternalRecordInvoicesGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Failed("INACTIVE");
        var repo = new FakeRepository(BuildRun(), etag: "etag-62");
        var handler = BuildHandler(repo, out _, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(H13Rejections.ExternalRecordInvoicesConfigurationFailed);
    }

    [Fact]
    public async Task AC63_DocumentsFailAndInvoicesFail_ReportsTheDocumentsFirst()
    {
        // Precedence (a7) before (a8): the Documents quarantine code wins when both rows fail; fixing it surfaces the Invoices row on the resume.
        var gridRows = new FakeGridRowVerifier();
        gridRows.Outcomes[ExternalRecordDocumentsGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Failed("ABSENT");
        gridRows.Outcomes[ExternalRecordInvoicesGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Failed("ABSENT");
        var repo = new FakeRepository(BuildRun(), etag: "etag-63");
        var handler = BuildHandler(repo, out _, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(H13Rejections.ExternalRecordDocumentsConfigurationFailed);
    }

    [Fact]
    public async Task AC64_DocumentsInconclusiveAndInvoicesFail_QuarantinesBeforeTheResumableVerdict()
    {
        // A definite failure (QuarantineRequired) outranks a missing verdict (Resumable), as for every other row.
        var gridRows = new FakeGridRowVerifier();
        gridRows.Outcomes[ExternalRecordDocumentsGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Inconclusive("GET returned 503");
        gridRows.Outcomes[ExternalRecordInvoicesGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Failed("ABSENT");
        var repo = new FakeRepository(BuildRun(), etag: "etag-64");
        var handler = BuildHandler(repo, out _, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(H13Rejections.ExternalRecordInvoicesConfigurationFailed);
    }

    // ---------- AC-65..71 (#2960, D-25): the external record events row (step 7i) gates Ready ----------

    [Fact]
    public async Task AC65_ExternalEventsPassed_IsCalledWithTheRunsCoordinates_AndItsGateIsVerified()
    {
        var gridRows = new FakeGridRowVerifier();
        var repo = new FakeRepository(BuildRun(), etag: "etag-65");
        var handler = BuildHandler(repo, out _, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        gridRows.RequestsFor(ExternalRecordEventsGridConfiguration.FixedRowId).Should().ContainSingle()
            .Which.Should().Be(new GridConfigurationRowRequest(CustomerId, RunId, TenantId, DataverseUrl));
        repo.LastWrittenRun!.GateStates[H13Gates.ExternalRecordEventsConfigurationVerified].Status.Should().Be(GateState.Verified);
        H13Gates.ExternalRecordEventsConfigurationVerified.Should().Be("h13-external-record-events-configuration");
    }

    [Fact]
    public async Task AC66_ExternalEventsFailed_Quarantines_AndNeverReachesReady()
    {
        var gridRows = new FakeGridRowVerifier();
        gridRows.Outcomes[ExternalRecordEventsGridConfiguration.FixedRowId] =
            new GridConfigurationRowOutcome.Failed("the external record events row is ABSENT");
        var repo = new FakeRepository(BuildRun(), etag: "etag-66");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(H13Rejections.ExternalRecordEventsConfigurationFailed);
        failure.RejectionCode.Should().Be("h13-external-record-events-configuration-failed");
        failure.Diagnostic.Should().Contain("ABSENT").And.Contain("Apply-ExternalRecordEventsGridConfiguration.ps1");
        failure.Diagnostic.Should().NotContain("Apply-WorklistGridConfiguration.ps1", "the remedy names this row's script")
            .And.NotContain("Apply-ExternalRecordDocumentsGridConfiguration.ps1");
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC67_ExternalEventsInconclusive_IsResumable_AndNeverReachesReady()
    {
        var gridRows = new FakeGridRowVerifier();
        gridRows.Outcomes[ExternalRecordEventsGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Inconclusive("GET returned 503");
        var repo = new FakeRepository(BuildRun(), etag: "etag-67");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.ExternalRecordEventsConfigurationInconclusive);
        failure.RejectionCode.Should().Be("h13-external-record-events-configuration-inconclusive");
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC68_ExternalEventsCheckThrows_IsResumable_NotAnEscape()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-68");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => s.GridRows = new ThrowingGridRowVerifier(ExternalRecordEventsGridConfiguration.FixedRowId));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.ExternalRecordEventsConfigurationInconclusive);
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC69_OtherRowsPassButEventsFail_StillQuarantines_WithTheEventsCode()
    {
        // The rows are independent: healthy worklist and Documents rows do not mask a missing Events row, and their codes are not used.
        var gridRows = new FakeGridRowVerifier();
        gridRows.Outcomes[ExternalRecordEventsGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Failed("INACTIVE");
        var repo = new FakeRepository(BuildRun(), etag: "etag-69");
        var handler = BuildHandler(repo, out _, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(H13Rejections.ExternalRecordEventsConfigurationFailed);
    }

    [Fact]
    public async Task AC70_DocumentsFailAndEventsFail_ReportsTheDocumentsFirst()
    {
        // Precedence (a7) before (a9): the Documents quarantine code wins when both rows fail; fixing it surfaces the Events row on the resume.
        var gridRows = new FakeGridRowVerifier();
        gridRows.Outcomes[ExternalRecordDocumentsGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Failed("ABSENT");
        gridRows.Outcomes[ExternalRecordEventsGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Failed("ABSENT");
        var repo = new FakeRepository(BuildRun(), etag: "etag-70");
        var handler = BuildHandler(repo, out _, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(H13Rejections.ExternalRecordDocumentsConfigurationFailed);
    }

    [Fact]
    public async Task AC71_DocumentsInconclusiveAndEventsFail_QuarantinesBeforeTheResumableVerdict()
    {
        // A definite failure (QuarantineRequired) outranks a missing verdict (Resumable), as for every other row.
        var gridRows = new FakeGridRowVerifier();
        gridRows.Outcomes[ExternalRecordDocumentsGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Inconclusive("GET returned 503");
        gridRows.Outcomes[ExternalRecordEventsGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Failed("ABSENT");
        var repo = new FakeRepository(BuildRun(), etag: "etag-71");
        var handler = BuildHandler(repo, out _, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(H13Rejections.ExternalRecordEventsConfigurationFailed);
    }

    // ---------- AC-72..78 (#2960, D-25): the external invoice files row (step 7j) gates Ready ----------

    [Fact]
    public async Task AC72_ExternalFilesPassed_IsCalledWithTheRunsCoordinates_AndItsGateIsVerified()
    {
        var gridRows = new FakeGridRowVerifier();
        var repo = new FakeRepository(BuildRun(), etag: "etag-72");
        var handler = BuildHandler(repo, out _, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        gridRows.RequestsFor(ExternalInvoiceFilesGridConfiguration.FixedRowId).Should().ContainSingle()
            .Which.Should().Be(new GridConfigurationRowRequest(CustomerId, RunId, TenantId, DataverseUrl));
        repo.LastWrittenRun!.GateStates[H13Gates.ExternalInvoiceFilesConfigurationVerified].Status.Should().Be(GateState.Verified);
        H13Gates.ExternalInvoiceFilesConfigurationVerified.Should().Be("h13-external-invoice-files-configuration");
    }

    [Fact]
    public async Task AC73_ExternalFilesFailed_Quarantines_AndNeverReachesReady()
    {
        var gridRows = new FakeGridRowVerifier();
        gridRows.Outcomes[ExternalInvoiceFilesGridConfiguration.FixedRowId] =
            new GridConfigurationRowOutcome.Failed("the external invoice files row is ABSENT");
        var repo = new FakeRepository(BuildRun(), etag: "etag-73");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(H13Rejections.ExternalInvoiceFilesConfigurationFailed);
        failure.RejectionCode.Should().Be("h13-external-invoice-files-configuration-failed");
        failure.Diagnostic.Should().Contain("ABSENT").And.Contain("Apply-ExternalInvoiceFilesGridConfiguration.ps1");
        failure.Diagnostic.Should().NotContain("Apply-WorklistGridConfiguration.ps1", "the remedy names this row's script")
            .And.NotContain("Apply-ExternalRecordDocumentsGridConfiguration.ps1");
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC74_ExternalFilesInconclusive_IsResumable_AndNeverReachesReady()
    {
        var gridRows = new FakeGridRowVerifier();
        gridRows.Outcomes[ExternalInvoiceFilesGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Inconclusive("GET returned 503");
        var repo = new FakeRepository(BuildRun(), etag: "etag-74");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.ExternalInvoiceFilesConfigurationInconclusive);
        failure.RejectionCode.Should().Be("h13-external-invoice-files-configuration-inconclusive");
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC75_ExternalFilesCheckThrows_IsResumable_NotAnEscape()
    {
        var repo = new FakeRepository(BuildRun(), etag: "etag-75");
        var handler = BuildHandler(repo, out var seams, configureSeams: s => s.GridRows = new ThrowingGridRowVerifier(ExternalInvoiceFilesGridConfiguration.FixedRowId));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(H13Rejections.ExternalInvoiceFilesConfigurationInconclusive);
        seams.Registry.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC76_OtherRowsPassButFilesFail_StillQuarantines_WithTheFilesCode()
    {
        // The rows are independent: healthy worklist and Documents rows do not mask a missing Files row, and their codes are not used.
        var gridRows = new FakeGridRowVerifier();
        gridRows.Outcomes[ExternalInvoiceFilesGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Failed("INACTIVE");
        var repo = new FakeRepository(BuildRun(), etag: "etag-76");
        var handler = BuildHandler(repo, out _, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(H13Rejections.ExternalInvoiceFilesConfigurationFailed);
    }

    [Fact]
    public async Task AC77_DocumentsFailAndFilesFail_ReportsTheDocumentsFirst()
    {
        // Precedence (a7) before (a10): the Documents quarantine code wins when both rows fail; fixing it surfaces the Files row on the resume.
        var gridRows = new FakeGridRowVerifier();
        gridRows.Outcomes[ExternalRecordDocumentsGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Failed("ABSENT");
        gridRows.Outcomes[ExternalInvoiceFilesGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Failed("ABSENT");
        var repo = new FakeRepository(BuildRun(), etag: "etag-77");
        var handler = BuildHandler(repo, out _, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(H13Rejections.ExternalRecordDocumentsConfigurationFailed);
    }

    [Fact]
    public async Task AC78_DocumentsInconclusiveAndFilesFail_QuarantinesBeforeTheResumableVerdict()
    {
        // A definite failure (QuarantineRequired) outranks a missing verdict (Resumable), as for every other row.
        var gridRows = new FakeGridRowVerifier();
        gridRows.Outcomes[ExternalRecordDocumentsGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Inconclusive("GET returned 503");
        gridRows.Outcomes[ExternalInvoiceFilesGridConfiguration.FixedRowId] = new GridConfigurationRowOutcome.Failed("ABSENT");
        var repo = new FakeRepository(BuildRun(), etag: "etag-78");
        var handler = BuildHandler(repo, out _, configureSeams: s => s.GridRows = gridRows);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(H13Rejections.ExternalInvoiceFilesConfigurationFailed);
    }

    private sealed class FakePolicyVerifier : IPolicyConfigurationVerifier
    {
        public PolicyConfigurationOutcome Outcome { get; set; } = new PolicyConfigurationOutcome.Passed("ok");
        public List<PolicyConfigurationRequest> Requests { get; } = new();

        public Task<PolicyConfigurationOutcome> VerifyAsync(PolicyConfigurationRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(Outcome);
        }
    }

    private sealed class ThrowingPolicyVerifier : IPolicyConfigurationVerifier
    {
        public Task<PolicyConfigurationOutcome> VerifyAsync(PolicyConfigurationRequest request, CancellationToken cancellationToken)
            => throw new InvalidOperationException("boom");
    }

    private readonly FakeMailboxVerifier _mailboxVerifier = new();

    private sealed class FakeMailboxVerifier : ICustomerMailboxVerifier
    {
        public CustomerMailboxVerificationOutcome Outcome { get; set; } = new CustomerMailboxVerificationOutcome.Passed("ok");
        public List<CustomerMailboxVerificationRequest> Requests { get; } = new();

        public Task<CustomerMailboxVerificationOutcome> VerifyAsync(CustomerMailboxVerificationRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(Outcome);
        }
    }

    private sealed class ThrowingMailboxVerifier : ICustomerMailboxVerifier
    {
        public Task<CustomerMailboxVerificationOutcome> VerifyAsync(CustomerMailboxVerificationRequest request, CancellationToken cancellationToken)
            => throw new InvalidOperationException("boom");
    }

    // ---------- helpers ----------

    private sealed class Seams
    {
        public IE2EValidationRunner Validator { get; set; } = FakeValidator.Success();
        public IE2ETrapVerifier Traps { get; set; } = FakeTrapVerifier.AllPassed();
        public IE2EInvariantVerifier Invariants { get; set; } = FakeInvariantVerifier.AllPassed();
        public IStampKeylessVerifier Keyless { get; set; } = FakeKeyless.Of(new StampKeylessOutcome.Passed(new[] { "acme-search" }));
        public ICostEnvelopeChecker Cost { get; set; } = FakeCostChecker.WithinBudget();
        public IRegistrySetupStatusUpdater Registry { get; set; } = FakeRegistryUpdater.Success();
        public ICustomerMailboxVerifier Mailbox { get; set; } = new FakeMailboxVerifier();   // task 263 — Passed by default
        public IGridConfigurationRowVerifier GridRows { get; set; } = new FakeGridRowVerifier();   // ISS-050 worklist + #3426 external record Documents — Passed by default
        public ICustomerOwnerTeamsVerifier OwnerTeams { get; set; } = new FakeOwnerTeamsVerifier();   // #2429 — Passed by default
        public IPolicyConfigurationVerifier Policies { get; set; } = new FakePolicyVerifier();   // #2300 — Passed by default
        public FakeAppServiceSettings AppSettings { get; set; } = new();   // #4645 — read only when H2a recorded names

        public FakeValidator ValidatorFake => (FakeValidator)Validator;
        public FakeTrapVerifier TrapsFake => (FakeTrapVerifier)Traps;
        public FakeInvariantVerifier InvariantsFake => (FakeInvariantVerifier)Invariants;
        public FakeKeyless KeylessFake => (FakeKeyless)Keyless;
        public FakeCostChecker CostFake => (FakeCostChecker)Cost;
        public FakeRegistryUpdater RegistryFake => (FakeRegistryUpdater)Registry;

        public int VCallCount(IE2EValidationRunner _) => ((FakeValidator)Validator).CallCount;
    }

    private sealed class ResolvedSeams
    {
        public required FakeValidator Validator { get; init; }
        public required FakeTrapVerifier Traps { get; init; }
        public required FakeInvariantVerifier Invariants { get; init; }
        public required FakeKeyless Keyless { get; init; }
        public required FakeCostChecker Cost { get; init; }
        public required FakeRegistryUpdater Registry { get; init; }
        // MED#10 SESSION-19: expose the wire-registry-client so tests can
        // assert Cosmos-first ordering (columns PATCH NOT called on Conflict)
        // and configure UpdateColumns failure modes.
        public required FakeRegistryClient RegistryClient { get; init; }
    }

    private H13E2EAcceptanceGateHandler BuildHandler(
        FakeRepository repo,
        out ResolvedSeams resolved,
        Action<Seams>? configureSeams = null,
        Action<H13AcceptanceOptions>? configureOptions = null,
        Action<FakeRegistryClient>? configureRegistryClient = null)
    {
        var seams = new Seams();
        configureSeams?.Invoke(seams);

        var options = new H13AcceptanceOptions();
        configureOptions?.Invoke(options);

        var registryClient = new FakeRegistryClient();
        configureRegistryClient?.Invoke(registryClient);

        resolved = new ResolvedSeams
        {
            Validator = seams.ValidatorFake,
            Traps = seams.TrapsFake,
            Invariants = seams.InvariantsFake,
            Keyless = seams.KeylessFake,
            Cost = seams.CostFake,
            Registry = seams.RegistryFake,
            RegistryClient = registryClient,
        };

        return new H13E2EAcceptanceGateHandler(
            repo, seams.Validator, seams.Traps, seams.Invariants, seams.Keyless,
            seams.Cost, seams.Registry,
            registryClient, seams.Mailbox, seams.GridRows, seams.OwnerTeams, seams.Policies, seams.AppSettings, Options.Create(options),
            NullLogger<H13E2EAcceptanceGateHandler>.Instance);
    }

    private static HandlerEnvelope BuildEnvelope() => new()
    {
        HandlerId = H13E2EAcceptanceGateHandler.HandlerIdentifier,
        RunId = RunId,
        CustomerId = CustomerId,
        ParametersJson = "{}",
        EnqueuedAt = DateTimeOffset.UtcNow,
    };

    private static ProvisioningRun BuildRun()
    {
        var run = new ProvisioningRun
        {
            RunId = RunId,
            CustomerId = CustomerId,
            EnvironmentId = EnvironmentId,
            TenancyModel = "Model2",
            Status = RunStatus.Running,
            Profile = "spaarke-hosted-model2",
        };
        run.Parameters.NonSecret[H13E2EAcceptanceGateHandler.TenantIdParameterKey] = TenantId;
        run.Parameters.NonSecret[H13E2EAcceptanceGateHandler.SubscriptionIdParameterKey] = SubscriptionId;
        // H9 outputs (task 245b) — the deployed build and the BFF URL it health-probed.
        run.InterStepState.BffBuildId = BuildId;
        run.InterStepState.BffApiUrl = BffApiUrl;
        run.InterStepState.DataverseEnvUrl = DataverseUrl;
        run.InterStepState.BffAppRegId = "bff-appreg-id";
        run.InterStepState.MiClientId = "uami-client-id";
        // H2a outputs (task 245a, G25) — H13 reads these from InterStepState, not run parameters.
        run.InterStepState.ResourceGroupName = ResourceGroupName;
        run.InterStepState.AppServiceName = AppServiceName;
        run.InterStepState.KeyVaultName = KeyVaultName;
        // H10 output (task 265) — T7 reads both slots' ExternalAccess__CustomerBusinessUnitId against it.
        run.InterStepState.CustomerBusinessUnitId = CustomerBusinessUnitId;
        // H2a outputs (task 266) — T7 reads the writer setting against the client id, T3 the writer's Graph roles.
        run.InterStepState.OntologyWriterClientId = OntologyWriterClientId;
        run.InterStepState.OntologyWriterObjectId = OntologyWriterObjectId;
        // P3 review D2: every handler H13 depends on has completed (a skip records a CompletedPhase too).
        foreach (var dependency in DagAdvancer.HandlerDependencies["H13"])
        {
            run.CompletedPhases.Add(new CompletedPhase
            {
                Phase = dependency,
                StartedAt = DateTimeOffset.UtcNow,
                CompletedAt = DateTimeOffset.UtcNow,
                IdempotencyKey = $"{dependency}-{CustomerId}",
                JobId = RunId,
            });
        }
        return run;
    }

    // ==== fakes ====

    private sealed class FakeRepository : IProvisioningRunRepository
    {
        private ProvisioningRun? _run;
        private string? _etag;
        // MED#10 SESSION-19: opt-in Conflict / NotFound modes so tests can
        // exercise the Cosmos-first Failure branch without a live repository.
        // Semantic: the FIRST ReplaceRunAsync returns the configured outcome;
        // subsequent calls (if any) revert to Success. This mirrors real
        // eventual convergence (the concurrent winner's own write lands).
        public bool ForceConflictOnNextReplace { get; set; }
        public bool ForceNotFoundOnNextReplace { get; set; }
        public ProvisioningRun? ConflictWinningRun { get; set; }
        public string? ConflictWinningEtag { get; set; }

        public ProvisioningRun? LastWrittenRun { get; private set; }
        public int ReplaceCallCount { get; private set; }

        public FakeRepository(ProvisioningRun? run, string? etag) { _run = run; _etag = etag; }

        public Task<ProvisioningRunReadResult?> ReadRunAsync(string customerId, string runId, CancellationToken ct)
            => Task.FromResult(_run is null || _etag is null ? null : new ProvisioningRunReadResult(_run, _etag));

        public Task<ProvisioningRunReadResult> CreateRunAsync(ProvisioningRun run, CancellationToken ct)
            => throw new NotImplementedException();

        public Task<ReplaceRunResult> ReplaceRunAsync(ProvisioningRun run, string ifMatchEtag, CancellationToken ct)
        {
            ReplaceCallCount++;

            if (ForceConflictOnNextReplace)
            {
                ForceConflictOnNextReplace = false;
                var winner = ConflictWinningRun ?? run;
                var winnerEtag = ConflictWinningEtag ?? (ifMatchEtag + "-winner");
                return Task.FromResult<ReplaceRunResult>(
                    new ReplaceRunResult.Conflict(new ProvisioningRunReadResult(winner, winnerEtag)));
            }
            if (ForceNotFoundOnNextReplace)
            {
                ForceNotFoundOnNextReplace = false;
                return Task.FromResult<ReplaceRunResult>(new ReplaceRunResult.NotFound());
            }

            LastWrittenRun = run;
            _run = run;
            _etag = ifMatchEtag + "-next";
            return Task.FromResult<ReplaceRunResult>(new ReplaceRunResult.Success(run, _etag));
        }
    }

    private sealed class FakeRegistryClient : IDataverseEnvironmentRegistryClient
    {
        // MED#10 SESSION-19: track UpdateColumnsAsync so the Cosmos-first tests
        // can assert whether the registry was mutated on a Conflict path.
        public int UpdateColumnsCallCount { get; private set; }
        public IReadOnlyDictionary<string, object?>? LastColumns { get; private set; }

        // MED#10 SESSION-19: opt-in failure modes on the promoted-columns PATCH
        // so tests can exercise the registry-stale-warning path without
        // reaching for a full mock framework.
        public Func<RegistryUpdateOutcome>? UpdateColumnsBehavior { get; set; }

        public Task<DataverseEnvironmentRegistrySnapshot?> LookupByTenantIdAsync(string tenantId, CancellationToken ct)
            => Task.FromResult<DataverseEnvironmentRegistrySnapshot?>(null);

        // Task 112 extended the interface with the WRITE path. H13 currently
        // routes its Ready-writer through the separate IRegistrySetupStatusUpdater
        // seam (task 184 will swap that seam onto UpdateSetupStatusAsync), so
        // this fake never observes a call — return Success for the compile.
        public Task<RegistryUpdateOutcome> UpdateSetupStatusAsync(
            RegistrySetupStatusUpdate update, CancellationToken cancellationToken)
            => Task.FromResult<RegistryUpdateOutcome>(new RegistryUpdateOutcome.Success());

        // REG-01 (customer-provisioning-orchestration-r1 Wave 2 B24, 2026-08-27):
        // H13 step 9.5 invokes UpdateColumnsAsync to promote run-derived values
        // into the sprk_dataverseenvironment row BEFORE the Ready transition.
        // The fake accepts any column set + returns Success (or the configured
        // behavior for MED#10 tests) so H13 tests focus on the aggregation
        // logic + gate-decision + Cosmos-first ordering behavior.
        public Task<RegistryUpdateOutcome> UpdateColumnsAsync(
            string environmentId,
            IReadOnlyDictionary<string, object?> columns,
            string customerIdForLog,
            string runIdForLog,
            CancellationToken cancellationToken)
        {
            UpdateColumnsCallCount++;
            LastColumns = columns;
            var outcome = UpdateColumnsBehavior?.Invoke() ?? new RegistryUpdateOutcome.Success();
            return Task.FromResult(outcome);
        }
    }

    private sealed class FakeKeyless : IStampKeylessVerifier
    {
        private readonly Func<StampKeylessOutcome> _verify;
        public int CallCount { get; private set; }
        public StampKeylessRequest? LastRequest { get; private set; }
        private FakeKeyless(Func<StampKeylessOutcome> verify) { _verify = verify; }

        public static FakeKeyless Of(StampKeylessOutcome outcome) => new(() => outcome);
        public static FakeKeyless Throws(Exception ex) => new(() => throw ex);

        public Task<StampKeylessOutcome> VerifyAsync(StampKeylessRequest request, CancellationToken cancellationToken)
        {
            CallCount++;
            LastRequest = request;
            return Task.FromResult(_verify());
        }
    }

    private sealed class FakeValidator : IE2EValidationRunner
    {
        private readonly Func<Task<E2EValidationOutcome>> _run;
        public int CallCount { get; private set; }
        public E2EValidationRequest? LastRequest { get; private set; }
        private FakeValidator(Func<Task<E2EValidationOutcome>> run) { _run = run; }

        public static FakeValidator Inconclusive(IReadOnlyList<string> checks, string diag) =>
            new(() => Task.FromResult<E2EValidationOutcome>(new E2EValidationOutcome.Inconclusive(checks, diag)));

        public static FakeValidator Success() =>
            new(() => Task.FromResult<E2EValidationOutcome>(new E2EValidationOutcome.Success(
                new[] { "bff-healthz", "sample-analysis" }, Array.Empty<string>())));
        public static FakeValidator Failure(IReadOnlyList<string> failed, string diag) =>
            new(() => Task.FromResult<E2EValidationOutcome>(new E2EValidationOutcome.Failure(failed, diag)));
        public static FakeValidator Throws(Exception ex) => new(() => throw ex);

        public Task<E2EValidationOutcome> RunAsync(E2EValidationRequest request, CancellationToken ct)
        {
            CallCount++;
            LastRequest = request;
            return _run();
        }

        // Task 260: the secure-record isolation census — `isolated` unless a test says otherwise.
        public Func<SecureIsolationCensusOutcome> Census { get; set; } = () => new SecureIsolationCensusOutcome.Isolated();
        public int CensusCallCount { get; private set; }
        public E2EValidationRequest? LastCensusRequest { get; private set; }

        public Task<SecureIsolationCensusOutcome> RunSecureIsolationCensusAsync(E2EValidationRequest request, CancellationToken ct)
        {
            CensusCallCount++;
            LastCensusRequest = request;
            return Task.FromResult(Census());
        }
    }

    private sealed class FakeTrapVerifier : IE2ETrapVerifier
    {
        private readonly TrapCatalogVerificationResult _result;
        private readonly Exception? _throws;
        public int CallCount { get; private set; }
        private FakeTrapVerifier(TrapCatalogVerificationResult result, Exception? throws = null)
        { _result = result; _throws = throws; }

        public static FakeTrapVerifier AllPassed()
        {
            var outcomes = Enum.GetValues<TrapKind>()
                .Select(k => (TrapVerificationOutcome)new TrapVerificationOutcome.Passed(k))
                .ToArray();
            return new FakeTrapVerifier(new TrapCatalogVerificationResult(outcomes));
        }

        public static FakeTrapVerifier WithFailure(TrapKind failing, string diag)
        {
            var outcomes = Enum.GetValues<TrapKind>()
                .Select(k => k == failing
                    ? (TrapVerificationOutcome)new TrapVerificationOutcome.Failed(k, diag)
                    : new TrapVerificationOutcome.Passed(k))
                .ToArray();
            return new FakeTrapVerifier(new TrapCatalogVerificationResult(outcomes));
        }

        public static FakeTrapVerifier WithInfraFault(TrapKind kind, string diag)
        {
            var outcomes = Enum.GetValues<TrapKind>()
                .Select(k => k == kind
                    ? (TrapVerificationOutcome)new TrapVerificationOutcome.InfraFault(k, diag)
                    : new TrapVerificationOutcome.Passed(k))
                .ToArray();
            return new FakeTrapVerifier(new TrapCatalogVerificationResult(outcomes));
        }

        public TrapVerificationRequest? LastRequest { get; private set; }

        public Task<TrapCatalogVerificationResult> VerifyAllAsync(TrapVerificationRequest request, CancellationToken ct)
        {
            CallCount++;
            LastRequest = request;
            if (_throws is not null) throw _throws;
            return Task.FromResult(_result);
        }
    }

    private sealed class FakeInvariantVerifier : IE2EInvariantVerifier
    {
        private readonly InvariantCatalogVerificationResult _result;
        public int CallCount { get; private set; }
        private FakeInvariantVerifier(InvariantCatalogVerificationResult result) { _result = result; }

        public static FakeInvariantVerifier AllPassed()
        {
            var outcomes = Enum.GetValues<InvariantKind>()
                .Select(k => (InvariantVerificationOutcome)new InvariantVerificationOutcome.Passed(k))
                .ToArray();
            return new FakeInvariantVerifier(new InvariantCatalogVerificationResult(outcomes));
        }

        public static FakeInvariantVerifier WithFailure(InvariantKind failing, string diag)
        {
            var outcomes = Enum.GetValues<InvariantKind>()
                .Select(k => k == failing
                    ? (InvariantVerificationOutcome)new InvariantVerificationOutcome.Failed(k, diag)
                    : new InvariantVerificationOutcome.Passed(k))
                .ToArray();
            return new FakeInvariantVerifier(new InvariantCatalogVerificationResult(outcomes));
        }

        public static FakeInvariantVerifier WithInfraFault(InvariantKind kind, string diag)
        {
            var outcomes = Enum.GetValues<InvariantKind>()
                .Select(k => k == kind
                    ? (InvariantVerificationOutcome)new InvariantVerificationOutcome.InfraFault(k, diag)
                    : new InvariantVerificationOutcome.Passed(k))
                .ToArray();
            return new FakeInvariantVerifier(new InvariantCatalogVerificationResult(outcomes));
        }

        public InvariantVerificationRequest? LastRequest { get; private set; }

        public Task<InvariantCatalogVerificationResult> VerifyAllAsync(InvariantVerificationRequest request, CancellationToken ct)
        {
            CallCount++;
            LastRequest = request;
            return Task.FromResult(_result);
        }
    }

    private sealed class FakeCostChecker : ICostEnvelopeChecker
    {
        private readonly Func<Task<CostEnvelopeReport>> _check;
        public int CallCount { get; private set; }
        private FakeCostChecker(Func<Task<CostEnvelopeReport>> check) { _check = check; }

        public static FakeCostChecker WithinBudget() =>
            new(() => Task.FromResult(new CostEnvelopeReport(
                ObservedMonthlyUsd: 380m, ExpectedMonthlyUsd: 400m, DriftFraction: -0.05m,
                ExceedsAdvisoryThreshold: false, Summary: "within budget")));
        public static FakeCostChecker OverBudget(decimal observed, decimal expected, decimal drift) =>
            new(() => Task.FromResult(new CostEnvelopeReport(
                ObservedMonthlyUsd: observed, ExpectedMonthlyUsd: expected, DriftFraction: drift,
                ExceedsAdvisoryThreshold: true, Summary: $"drift={drift:P0}")));
        public static FakeCostChecker Throws(Exception ex) => new(() => throw ex);

        public CostEnvelopeRequest? LastRequest { get; private set; }

        public Task<CostEnvelopeReport> CheckAsync(CostEnvelopeRequest request, CancellationToken ct)
        {
            CallCount++;
            LastRequest = request;
            return _check();
        }
    }

    private sealed class FakeRegistryUpdater : IRegistrySetupStatusUpdater
    {
        private readonly Func<Task<RegistrySetupStatusUpdateOutcome>> _fn;
        public int CallCount { get; private set; }
        private FakeRegistryUpdater(Func<Task<RegistrySetupStatusUpdateOutcome>> fn) { _fn = fn; }

        public static FakeRegistryUpdater Success() =>
            new(() => Task.FromResult<RegistrySetupStatusUpdateOutcome>(new RegistrySetupStatusUpdateOutcome.Success()));
        public static FakeRegistryUpdater Failure(string diag) =>
            new(() => Task.FromResult<RegistrySetupStatusUpdateOutcome>(new RegistrySetupStatusUpdateOutcome.Failure(diag)));
        public static FakeRegistryUpdater Throws(Exception ex) => new(() => throw ex);

        public Task<RegistrySetupStatusUpdateOutcome> TransitionToReadyAsync(
            RegistrySetupStatusUpdateRequest request, CancellationToken ct)
        {
            CallCount++;
            return _fn();
        }
    }
}
