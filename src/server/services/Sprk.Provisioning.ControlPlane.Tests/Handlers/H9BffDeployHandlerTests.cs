// -----------------------------------------------------------------------------
// H9BffDeployHandlerTests.cs
//
// Unit tests over H9BffDeployHandler (task 052 — wave C4 Batch 4B; RE-SCOPED
// task 132, Wave G-3, per DS-4 §5's artifact-based design).
//
// ADR-038 CATEGORY:
//   Path #1 — pure C# unit test. NO live HTTP / Azure. Fakes replace the
//   repository + all SEVEN collaborator seams (artifact manifest verifier,
//   artifact downloader, scheduled-jobs slot guard, Kudu zip-deployer, slot
//   swapper, health probe, publish-size reporter) so the handler orchestration
//   + §4C rollback classification + blue-green swap + rollback logic is
//   exercised in isolation. Live-Azure coverage belongs in the dedicated
//   collaborator test files (ArtifactManifestVerifierTests /
//   BlobArtifactDownloaderTests / KuduZipDeployerTests / ArmSlotSwapperTests /
//   ArmSlotStickyAppSettingWriterTests) which exercise the real SDK
//   call path against fake HTTP transports — parity with H2a/H4's split
//   between handler-orchestration tests and collaborator-SDK-shape tests.
//
// COMPLETENESS PROOF FOR THE ROLLBACK PATH (task 132 dispatch directive #5):
//   AC-15a below is the load-bearing "rollback re-swap is preserved
//   unchanged" proof — FakeSlotSwapper is the IDENTICAL fake class this file
//   used before task 132 (byte-for-byte unchanged), and the assertion that
//   BOTH swap calls carry an IDENTICAL SlotSwapRequest (Source=staging,
//   Target=production) demonstrates the re-swap-is-self-inverse invariant the
//   handler's rollback branch depends on, now exercised against the new
//   SDK-based ArmSlotSwapper via DI only (no handler-code change).
//
// COVERAGE (POML acceptance criteria mapped to test cases):
//   AC-1   Happy path — manifest Verified, download Success, Kudu Success,
//          staging /health Success, size under threshold, slot swap Success,
//          prod /health Success → handler Success + CompletedPhase(H9) +
//          NFR-01 gate Verified.
//   AC-2a  Missing tenantId (§4D I1) → Resumable + MissingTenantId.
//   AC-2b  Missing subscriptionId → Resumable + MissingSubscriptionId.
//   AC-2c  Missing InterStepState.ResourceGroupName (H2a output, task 245a)
//          → Resumable + MissingResourceGroupName.
//   AC-2c2 H2a outputs present only in NonSecret (not InterStepState) are
//          NOT read → Resumable + MissingResourceGroupName (G25 guard).
//   AC-2d  Missing InterStepState.AppServiceName (H2a output) → Resumable +
//          MissingAppServiceName.
//   AC-2f  Blank InterStepState.AppServiceStagingSlotName → falls back to
//          BffDeployOptions.DefaultStagingSlotName.
//   AC-2e  buildId ABSENT (now optional, task 132 DS-4 §5 item 1) → resolves
//          from manifest.BuildId; deploy proceeds + idempotency key uses the
//          RESOLVED buildId, not a run parameter.
//   AC-3   (retired 2026-10-09 with the Deploy-Release.ps1 scan — H9 never runs that script.)
//   AC-4   Manifest Rejected (missing/red gate, buildId mismatch) → Resumable
//          + ArtifactManifestRejected; downloader/kudu/swapper NEVER called.
//   AC-5   Manifest verifier throws → Resumable + ManifestVerifierInfraFault.
//   AC-6   Artifact download Failure → Resumable + ArtifactDownloadFailed;
//          kudu/swapper NEVER called.
//   AC-7   Artifact download throws → Resumable + ArtifactDownloadInfraFault.
//   AC-8   Kudu zip-deploy Failure → Resumable + KuduZipDeployFailed; swapper
//          NEVER called.
//   AC-9   Kudu zip-deploy throws → Resumable + KuduZipDeployInfraFault.
//   AC-10  Staging /health probe Failure → Resumable + StagingHealthCheckFailed;
//          size reporter + swapper NEVER called.
//   AC-11  Publish-size reporter throws → Resumable + PublishSizeReporterInfraFault.
//   AC-12a Publish-size delta > threshold → QuarantineRequired +
//          PublishSizeDeltaExceeded; swapper NEVER called.
//   AC-12b Publish-size absolute > ceiling → QuarantineRequired + PublishSizeDeltaExceeded.
//   AC-13  Slot-swap Failure → RetryableWithCleanup + SlotSwapFailed.
//   AC-14  Slot-swap throws → RetryableWithCleanup + SlotSwapInfraFault.
//   AC-15a Smoke test (production) failure + rollback success →
//          RetryableWithCleanup + SmokeTestFailedRolledBack — COMPLETENESS:
//          swapper called exactly twice with an IDENTICAL request both times.
//   AC-15b Smoke test failure + rollback failure → QuarantineRequired +
//          SmokeTestFailedRollbackAlsoFailed (POML escalation trigger 2).
//   AC-15c Smoke test failure + rollback throws → QuarantineRequired +
//          RollbackInfraFault.
//   AC-15d Smoke test throws → treated as smoke test failure → rollback flow;
//          RetryableWithCleanup + SmokeTestInfraFault on rollback success.
//   AC-16a Idempotency (buildId supplied) — EARLY no-op, before ANY
//          collaborator call (manifest verifier included).
//   AC-16b Idempotency (buildId ABSENT) — LATE no-op: manifest verifier IS
//          called (to resolve buildId) but downloader/kudu/swapper are NOT.
//   AC-17  Idempotency-key format determinism — bff-{customerId}-{buildId}.
//   AC-18  Run not found → Resumable + RunNotFound.
//   AC-19  HandlerId mismatch → throws InvalidOperationException.
//   AC-20a Scheduled-jobs slot guard (ADR-036 A1 rule 2, GitHub #987) — set
//          with Scheduling__RunScheduledJobs=false on the SAME slot the Kudu
//          deploy targets, and BEFORE the zip-deploy (a shared call log
//          asserts the order).
//   AC-20b Slot guard Failure → RetryableWithCleanup +
//          ScheduledJobsSlotGuardFailed; NO zip-deploy (fail closed), no
//          probe, no size check, no swap.
//   AC-20c Slot guard throws → RetryableWithCleanup +
//          ScheduledJobsSlotGuardInfraFault; NO zip-deploy.
//   AC-20d Negative control — the guard is NOT called when the deploy never
//          reaches the App Service (artifact download failed). AC-1 asserts
//          one call on the happy path; AC-16a asserts none on the idempotent
//          no-op.
// -----------------------------------------------------------------------------

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Enqueue;
using Sprk.Provisioning.ControlPlane.Handlers;
using Sprk.Provisioning.ControlPlane.Handlers.BffDeploy;
using Sprk.Provisioning.ControlPlane.Handlers.CustomerOwnerTeams;
using Sprk.Provisioning.ControlPlane.Models;
using Sprk.Provisioning.ControlPlane.Repositories;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

public sealed class H9BffDeployHandlerTests : IDisposable
{
    private const string CustomerId = "acme";
    private const string RunId = "01j7q3zp-h9-run";
    private const string TenantId = "00000000-1111-2222-3333-444444444444";
    private const string SubscriptionId = "sub-cus-acme-prod";
    private const string ResourceGroupName = "rg-spaarke-acme-prod";
    private const string AppServiceName = "spaarke-bff-acme";
    private const string BuildId = "ci-2026.08.17.1";
    private const string ResolvedManifestOnlyBuildId = "ci-2026.08.19-1";
    private const string ArtifactBlobName = "bff-api-ci-2026.08.17.1.zip";
    private const string StagingSlotName = "staging";
    private const string HealthCheckPath = "/healthz";

    private readonly string _tempLocalZip;

    public H9BffDeployHandlerTests()
    {
        // Real zero-byte temp zip so the publish-size reporter fake can be
        // driven by canned reports without a File.Exists coupling to a real
        // artifact; the reporter fake ignores the path anyway.
        _tempLocalZip = Path.Combine(Path.GetTempPath(), $"h9-test-{Guid.NewGuid():N}.zip");
        File.WriteAllBytes(_tempLocalZip, Array.Empty<byte>());
    }

    public void Dispose()
    {
        if (File.Exists(_tempLocalZip))
        {
            try { File.Delete(_tempLocalZip); } catch { /* best-effort cleanup */ }
        }
    }

    // ---------- P3: the build's commit and required-ancestors map (uac-r2 ruling 5) ----------

    [Fact]
    public async Task P3_HappyPath_SavesTheManifestShaAndRequiredAncestorsMap_ForH11c()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-1");
        var ancestors = new Dictionary<string, BffRequiredAncestor>(StringComparer.Ordinal)
        {
            ["placement-job-3786"] = new("e92d5898167646344595fe9b430612a83c5fd1d5", IsAncestor: true),
        };
        var handler = BuildHandler(repo, FakeManifestVerifier.Verified(BuildId, ArtifactBlobName, ancestors),
            FakeArtifactDownloader.Success(_tempLocalZip), FakeKuduDeployer.Success(), FakeSlotSwapper.Success(),
            FakeHealthProbe.Success(), FakeSizeReporter.Ok(bytes: 44_000_000L), slotGuard: FakeSlotGuard.Success());

        (await handler.HandleAsync(BuildEnvelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        var state = repo.LastWrittenRun!.InterStepState;
        state.BffSourceSha.Should().Be("sha-test-abc123");
        state.BffRequiredAncestors.Should().NotBeNull();
        state.BffRequiredAncestors!["placement-job-3786"].Should().Be(ancestors["placement-job-3786"]);
    }

    [Fact]
    public async Task P3_AManifestWithoutTheMap_SucceedsAndClearsAnOlderBuildsMap()
    {
        // A build published before P3 has no map: never an error in H9 (H11c refuses at its own gate), and a map an
        // earlier deploy in this run saved must not outlive its build.
        var run = BuildRun();
        run.InterStepState.BffRequiredAncestors = new Dictionary<string, BffRequiredAncestor>
        {
            ["placement-job-3786"] = new("e92d5898167646344595fe9b430612a83c5fd1d5", IsAncestor: true),
        };
        var repo = new FakeRepository(run, etag: "etag-1");
        var handler = BuildHandler(repo, FakeManifestVerifier.Verified(BuildId, ArtifactBlobName),
            FakeArtifactDownloader.Success(_tempLocalZip), FakeKuduDeployer.Success(), FakeSlotSwapper.Success(),
            FakeHealthProbe.Success(), FakeSizeReporter.Ok(bytes: 44_000_000L), slotGuard: FakeSlotGuard.Success());

        (await handler.HandleAsync(BuildEnvelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        repo.LastWrittenRun!.InterStepState.BffRequiredAncestors.Should().BeNull();
        repo.LastWrittenRun.InterStepState.BffSourceSha.Should().Be("sha-test-abc123");
    }

    // ---------- AC-1 happy path ----------

    [Fact]
    public async Task AC1_HappyPath_AllGreen_SucceedsAndAdvancesState()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-1");
        var verifier = FakeManifestVerifier.Verified(BuildId, ArtifactBlobName);
        var downloader = FakeArtifactDownloader.Success(_tempLocalZip);
        var kudu = FakeKuduDeployer.Success();
        var swapper = FakeSlotSwapper.Success();
        var probe = FakeHealthProbe.Success();
        var sizer = FakeSizeReporter.Ok(bytes: 44_000_000L);
        var guard = FakeSlotGuard.Success();
        var handler = BuildHandler(repo, verifier, downloader, kudu, swapper, probe, sizer, slotGuard: guard);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var success = result.Should().BeOfType<HandlerResult.Success>().Subject;
        success.IdempotencyKey.Should().Be(H9BffDeployHandler.BuildIdempotencyKey(CustomerId, BuildId));

        repo.LastWrittenRun.Should().NotBeNull();
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Running);
        repo.LastWrittenRun.CurrentPhase.Should().Be("H9");
        repo.LastWrittenRun.CompletedPhases.Should().ContainSingle(cp => cp.Phase == H9BffDeployHandler.HandlerIdentifier).Which.Phase.Should().Be("H9");
        repo.LastWrittenRun.GateStates.Should().ContainKey("h9-nfr01-publish-size");
        repo.LastWrittenRun.GateStates["h9-nfr01-publish-size"].Status.Should().Be(GateState.Verified);
        // Task 245b: H9 publishes what H7 / H13 / H14 read — the production URL it probed, the build it deployed —
        // in the same write as its completion.
        repo.LastWrittenRun.InterStepState.BffApiUrl.Should().Be($"https://{AppServiceName}.azurewebsites.net");
        repo.LastWrittenRun.InterStepState.BffBuildId.Should().Be(BuildId);

        verifier.CallCount.Should().Be(1);
        downloader.CallCount.Should().Be(1);
        kudu.CallCount.Should().Be(1);
        probe.CallCount.Should().Be(2, "staging probe + production probe both fire on the happy path");
        swapper.CallCount.Should().Be(1, "swap runs exactly once on the happy path");
        sizer.CallCount.Should().Be(1);
        guard.CallCount.Should().Be(1, "the scheduled-jobs slot guard is set once per deploy");

        swapper.LastRequests.Should().ContainSingle();
        swapper.LastRequests[0].SourceSlotName.Should().Be(StagingSlotName);
        swapper.LastRequests[0].TargetSlotName.Should().Be("production");

        probe.RequestedUrls[0].Should().Be($"https://{AppServiceName}-{StagingSlotName}.azurewebsites.net{HealthCheckPath}");
        probe.RequestedUrls[1].Should().Be($"https://{AppServiceName}.azurewebsites.net{HealthCheckPath}");
    }

    // ---------- AC-2 parameter guards ----------

    [Fact]
    public async Task AC2a_MissingTenantId_FailsResumable_NoDeploy()
    {
        var run = BuildRun();
        run.Parameters.NonSecret.Remove(H9BffDeployHandler.TenantIdParameterKey);
        var seams = FreshGreenSeams();
        var repo = new FakeRepository(run, etag: "etag-2a");
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.MissingTenantId);
        seams.Verifier.CallCount.Should().Be(0);
        seams.Downloader.CallCount.Should().Be(0);
        seams.Swapper.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC2b_MissingSubscriptionId_FailsResumable()
    {
        var run = BuildRun();
        run.Parameters.NonSecret.Remove(H9BffDeployHandler.SubscriptionIdParameterKey);
        var seams = FreshGreenSeams();
        var handler = BuildHandler(new FakeRepository(run, etag: "etag-2b"), seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.MissingSubscriptionId);
    }

    [Fact]
    public async Task AC2c_MissingResourceGroupName_FailsResumable()
    {
        var run = BuildRun();
        run.InterStepState.ResourceGroupName = null; // H2a's output not recorded on this run.
        var seams = FreshGreenSeams();
        var handler = BuildHandler(new FakeRepository(run, etag: "etag-2c"), seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.MissingResourceGroupName);
    }

    [Fact]
    public async Task AC2d_MissingAppServiceName_FailsResumable()
    {
        var run = BuildRun();
        run.InterStepState.AppServiceName = null; // H2a's output not recorded on this run.
        var seams = FreshGreenSeams();
        var handler = BuildHandler(new FakeRepository(run, etag: "etag-2d"), seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.MissingAppServiceName);
    }

    [Fact]
    public async Task AC2f_StagingSlotBlankInInterStepState_FallsBackToConfiguredDefault()
    {
        const string defaultSlot = "fallback-slot";
        var run = BuildRun();
        run.InterStepState.AppServiceStagingSlotName = null;
        var kudu = FakeKuduDeployer.Success();
        var seams = FreshGreenSeams(overrideKudu: kudu);
        var handler = BuildHandler(new FakeRepository(run, etag: "etag-2f"), seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer,
            configureOptions: o => o.DefaultStagingSlotName = defaultSlot);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        kudu.LastRequest!.SlotName.Should().Be(defaultSlot);
        seams.Swapper.LastRequests[0].SourceSlotName.Should().Be(defaultSlot);
    }

    [Fact]
    public async Task AC2e_MissingBuildId_ResolvesFromManifest_SucceedsWithResolvedIdempotencyKey()
    {
        var run = BuildRun();
        run.Parameters.NonSecret.Remove(H9BffDeployHandler.BuildIdParameterKey);
        var repo = new FakeRepository(run, etag: "etag-2e");
        var verifier = FakeManifestVerifier.Verified(ResolvedManifestOnlyBuildId, ArtifactBlobName);
        var downloader = FakeArtifactDownloader.Success(_tempLocalZip);
        var kudu = FakeKuduDeployer.Success();
        var swapper = FakeSlotSwapper.Success();
        var probe = FakeHealthProbe.Success();
        var sizer = FakeSizeReporter.Ok();
        var handler = BuildHandler(repo, verifier, downloader, kudu, swapper, probe, sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var success = result.Should().BeOfType<HandlerResult.Success>().Subject;
        success.IdempotencyKey.Should().Be(H9BffDeployHandler.BuildIdempotencyKey(CustomerId, ResolvedManifestOnlyBuildId));
        verifier.LastRequestedBuildId.Should().BeNull("buildId run parameter was absent — resolve-from-manifest path");
        downloader.CallCount.Should().Be(1);
        kudu.CallCount.Should().Be(1);
        swapper.CallCount.Should().Be(1);
    }

    // ---------- AC-4 manifest rejected ----------

    [Fact]
    public async Task AC4_ManifestRejected_BlocksDeploy_Resumable()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-4");
        var verifier = FakeManifestVerifier.Rejected("Manifest reports RED gate(s): archTests.");
        var seams = FreshGreenSeams(overrideVerifier: verifier);
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable, "manifest issues are fixable via a new build + resume");
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.ArtifactManifestRejected);
        failure.Diagnostic.Should().Contain("RED gate");
        seams.Downloader.CallCount.Should().Be(0, "no download when manifest is rejected");
        seams.Kudu.CallCount.Should().Be(0);
        seams.Swapper.CallCount.Should().Be(0);
    }

    // ---------- AC-5 manifest verifier throws ----------

    [Fact]
    public async Task AC5_ManifestVerifierThrows_FailsResumable()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-5");
        var verifier = FakeManifestVerifier.Throws(new InvalidOperationException("blob container unreachable"));
        var seams = FreshGreenSeams(overrideVerifier: verifier);
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.ManifestVerifierInfraFault);
        failure.Diagnostic.Should().Contain("InvalidOperationException");
    }

    // ---------- AC-6 artifact download Failure ----------

    [Fact]
    public async Task AC6_ArtifactDownloadFailure_FailsResumable_NoKuduOrSwap()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-6");
        var downloader = FakeArtifactDownloader.Failure("Artifact blob not found (HTTP 404)");
        var seams = FreshGreenSeams(overrideDownloader: downloader);
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.ArtifactDownloadFailed);
        failure.Diagnostic.Should().Contain("not found");
        seams.Kudu.CallCount.Should().Be(0);
        seams.Probe.CallCount.Should().Be(0);
        seams.Swapper.CallCount.Should().Be(0);
    }

    // ---------- AC-7 artifact download throws ----------

    [Fact]
    public async Task AC7_ArtifactDownloadThrows_FailsResumable()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-7");
        var downloader = FakeArtifactDownloader.Throws(new IOException("disk full"));
        var seams = FreshGreenSeams(overrideDownloader: downloader);
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.ArtifactDownloadInfraFault);
    }

    // ---------- AC-8 Kudu zip-deploy Failure ----------

    [Fact]
    public async Task AC8_KuduZipDeployFailure_FailsResumable_NoSwap()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-8");
        var kudu = FakeKuduDeployer.Failure("Kudu zip-deploy returned HTTP 500");
        var seams = FreshGreenSeams(overrideKudu: kudu);
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.KuduZipDeployFailed);
        seams.Probe.CallCount.Should().Be(0, "staging probe never runs when the Kudu deploy itself failed");
        seams.Swapper.CallCount.Should().Be(0);
    }

    // ---------- AC-9 Kudu zip-deploy throws ----------

    [Fact]
    public async Task AC9_KuduZipDeployThrows_FailsResumable()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-9");
        var kudu = FakeKuduDeployer.Throws(new TimeoutException("kudu POST timed out"));
        var seams = FreshGreenSeams(overrideKudu: kudu);
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.KuduZipDeployInfraFault);
    }

    // ---------- AC-10 staging health-check failure ----------

    [Fact]
    public async Task AC10_StagingHealthCheckFailure_FailsResumable_NoSizeOrSwap()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-10");
        var probe = FakeHealthProbe.StagingFailure("HTTP 500 staging unhealthy");
        var seams = FreshGreenSeams(overrideProbe: probe);
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.StagingHealthCheckFailed);
        seams.Sizer.CallCount.Should().Be(0, "no size measurement when staging never came up healthy");
        seams.Swapper.CallCount.Should().Be(0);
    }

    // ---------- AC-11 publish-size reporter throws ----------

    [Fact]
    public async Task AC11_PublishSizeReporterThrows_FailsResumable()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-11");
        var sizer = FakeSizeReporter.Throws(new FileNotFoundException("zip missing"));
        var seams = FreshGreenSeams(overrideSizer: sizer);
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.PublishSizeReporterInfraFault);
    }

    // ---------- AC-12 publish-size thresholds ----------

    [Fact]
    public async Task AC12a_PublishSizeDeltaExceeded_FailsQuarantine_NoSwap()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-12a");
        var sizer = FakeSizeReporter.WithFlags(bytes: 55_000_000L, deltaBytes: 10_000_000L,
            exceedsDelta: true, exceedsAbsolute: false);
        var seams = FreshGreenSeams(overrideSizer: sizer);
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.PublishSizeDeltaExceeded);
        seams.Swapper.CallCount.Should().Be(0, "swap never runs when NFR-01 threshold is exceeded");
    }

    [Fact]
    public async Task AC12b_PublishSizeAbsoluteCeilingExceeded_FailsQuarantine()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-12b");
        var sizer = FakeSizeReporter.WithFlags(bytes: 65_000_000L, deltaBytes: 20_000_000L,
            exceedsDelta: true, exceedsAbsolute: true);
        var seams = FreshGreenSeams(overrideSizer: sizer);
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.PublishSizeDeltaExceeded);
    }

    // ---------- AC-13 slot-swap Failure ----------

    [Fact]
    public async Task AC13_SlotSwapFailure_FailsRetryableWithCleanup()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-13");
        var swapper = FakeSlotSwapper.Failure("ARM 403 AuthorizationFailed");
        var seams = FreshGreenSeams(overrideSwapper: swapper);
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.RetryableWithCleanup);
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.SlotSwapFailed);
        seams.Probe.CallCount.Should().Be(1, "only the staging probe ran — production smoke test never runs when swap failed");
    }

    // ---------- AC-14 slot-swap throws ----------

    [Fact]
    public async Task AC14_SlotSwapThrows_FailsRetryableWithCleanup()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-14");
        var swapper = FakeSlotSwapper.Throws(new InvalidOperationException("ARM call faulted"), thenSuccess: true);
        var seams = FreshGreenSeams(overrideSwapper: swapper);
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.RetryableWithCleanup);
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.SlotSwapInfraFault);
    }

    // ---------- ISS-033: the swap outlives the wait ----------

    [Fact]
    public async Task AC14b_SlotSwapTimesOut_FailsRetryable_WithSlotSwapTimeout_AndDoesNotClaimTheSlotsUnchanged()
    {
        // ACME 2026-11-22: the swap took ~11 min, H9 stopped waiting, and the old message promised "Source + target
        // slots UNCHANGED" while Azure was still swapping. Production then served the new build.
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-14b");
        var swapper = FakeSlotSwapper.Throws(new TimeoutException("ARM App Service slot-swap invocation timed out after 00:30:00."), thenSuccess: false);
        var seams = FreshGreenSeams(overrideSwapper: swapper);
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.RetryableWithCleanup,
            "a retry is safe: its slot guard waits for the swap still in flight before it redeploys");
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.SlotSwapTimeout);
        failure.Diagnostic.Should().Contain("may still be swapping").And.NotContain("UNCHANGED");
        seams.Probe.CallCount.Should().Be(1, "only the staging probe ran — no post-swap smoke test or rollback after a timeout");
    }

    [Fact]
    public async Task AC20e_SlotGuardReportsSwapStillInFlight_FailsQuarantine_NoDeploy()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-20e");
        var guard = FakeSlotGuard.SwapInProgress("ARM still refuses slot 'staging' … prepared for swap");
        var seams = FreshGreenSeams();
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer,
            slotGuard: guard);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired,
            "a swap stuck past the ceiling needs an operator to complete or cancel it — a retry hits the same refusal");
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.SlotSwapInProgress);
        failure.Diagnostic.Should().Contain("prepared for swap");
        seams.Kudu.CallCount.Should().Be(0, "nothing is deployed to a slot ARM refuses");
        seams.Swapper.CallCount.Should().Be(0);
    }

    // ---------- AC-15a smoke test failure + rollback success (completeness proof) ----------

    [Fact]
    public async Task AC15a_SmokeTestFailure_RollbackSuccess_ReSwapsWithIdenticalRequest_FailsRetryable()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-15a");
        var swapper = FakeSlotSwapper.SuccessThenSuccess();
        var probe = FakeHealthProbe.SuccessThenFailure("HTTP 500 InternalServerError");
        var seams = FreshGreenSeams(overrideSwapper: swapper, overrideProbe: probe);
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.RetryableWithCleanup);
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.SmokeTestFailedRolledBack);
        failure.Diagnostic.Should().Contain("ROLLED BACK");

        // COMPLETENESS PROOF: exactly two swap calls, and the rollback
        // re-swap is a BYTE-IDENTICAL request to the initial swap (a slot
        // swap is self-inverse — re-invoking it restores the prior state).
        swapper.CallCount.Should().Be(2, "one initial swap + one rollback re-swap");
        swapper.LastRequests.Should().HaveCount(2);
        swapper.LastRequests[0].Should().Be(swapper.LastRequests[1],
            "the rollback re-swap MUST be the identical request to the initial swap — this is what makes re-swap a valid rollback");
        swapper.LastRequests[0].SourceSlotName.Should().Be(StagingSlotName);
        swapper.LastRequests[0].TargetSlotName.Should().Be("production");
    }

    // ---------- AC-15b smoke test failure + rollback failure (POML escalation trigger 2) ----------

    [Fact]
    public async Task AC15b_SmokeTestFailure_RollbackFailure_FailsQuarantineWithEscalation()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-15b");
        var swapper = FakeSlotSwapper.SuccessThenFailure("ARM 500 InternalServerError");
        var probe = FakeHealthProbe.SuccessThenFailure("HTTP 500 InternalServerError");
        var seams = FreshGreenSeams(overrideSwapper: swapper, overrideProbe: probe);
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.SmokeTestFailedRollbackAlsoFailed);
        failure.Diagnostic.Should().Contain("BOTH SLOTS BAD");
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Quarantined);
    }

    // ---------- AC-15c smoke test failure + rollback throws ----------

    [Fact]
    public async Task AC15c_SmokeTestFailure_RollbackThrows_FailsQuarantineWithRollbackInfraFault()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-15c");
        var swapper = FakeSlotSwapper.SuccessThenThrows(new InvalidOperationException("ARM call died mid-swap"));
        var probe = FakeHealthProbe.SuccessThenFailure("HTTP 503 ServiceUnavailable");
        var seams = FreshGreenSeams(overrideSwapper: swapper, overrideProbe: probe);
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.RollbackInfraFault);
        failure.Diagnostic.Should().Contain("BOTH SLOTS MAY BE BAD");
    }

    // ---------- AC-15d smoke test throws → rollback flow → SmokeTestInfraFault ----------

    [Fact]
    public async Task AC15d_SmokeTestThrows_TreatedAsFailure_RollbackSuccessMapsToSmokeTestInfraFault()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-15d");
        var swapper = FakeSlotSwapper.SuccessThenSuccess();
        var probe = FakeHealthProbe.SuccessThenThrows(new HttpRequestException("dns failure"));
        var seams = FreshGreenSeams(overrideSwapper: swapper, overrideProbe: probe);
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.RetryableWithCleanup);
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.SmokeTestInfraFault);
    }

    // ---------- AC-16 idempotency ----------

    [Fact]
    public async Task AC16a_IdempotentEarly_BuildIdSupplied_NoCollaboratorCalled()
    {
        var run = BuildRun();
        var expectedKey = H9BffDeployHandler.BuildIdempotencyKey(CustomerId, BuildId);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = "H9",
            IdempotencyKey = expectedKey,
            StartedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            CompletedAt = DateTimeOffset.UtcNow,
            JobId = "prior-run",
        });
        var repo = new FakeRepository(run, etag: "etag-16a");
        var seams = FreshGreenSeams();
        var guard = FakeSlotGuard.Success();
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer,
            slotGuard: guard);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        ((HandlerResult.Success)result).IdempotencyKey.Should().Be(expectedKey);
        repo.LastWrittenRun.Should().BeNull("idempotent no-op does not mutate state");
        seams.Verifier.CallCount.Should().Be(0, "the EARLY idempotency check short-circuits before any network call");
        seams.Downloader.CallCount.Should().Be(0);
        seams.Kudu.CallCount.Should().Be(0);
        seams.Swapper.CallCount.Should().Be(0);
        seams.Probe.CallCount.Should().Be(0);
        seams.Sizer.CallCount.Should().Be(0);
        guard.CallCount.Should().Be(0, "a re-run of a completed build touches nothing — not even the slot guard");
    }

    [Fact]
    public async Task AC16b_IdempotentLate_BuildIdAbsent_ManifestVerifierCalledButNothingElse()
    {
        var run = BuildRun();
        run.Parameters.NonSecret.Remove(H9BffDeployHandler.BuildIdParameterKey);
        var expectedKey = H9BffDeployHandler.BuildIdempotencyKey(CustomerId, ResolvedManifestOnlyBuildId);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = "H9",
            IdempotencyKey = expectedKey,
            StartedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            CompletedAt = DateTimeOffset.UtcNow,
            JobId = "prior-run",
        });
        var repo = new FakeRepository(run, etag: "etag-16b");
        var verifier = FakeManifestVerifier.Verified(ResolvedManifestOnlyBuildId, ArtifactBlobName);
        var seams = FreshGreenSeams(overrideVerifier: verifier);
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        ((HandlerResult.Success)result).IdempotencyKey.Should().Be(expectedKey);
        repo.LastWrittenRun.Should().BeNull("idempotent no-op does not mutate state");
        seams.Verifier.CallCount.Should().Be(1, "buildId was absent — manifest resolution is required to compute the idempotency key");
        seams.Downloader.CallCount.Should().Be(0, "no download once the resolved key proves this build already completed");
        seams.Swapper.CallCount.Should().Be(0);
    }

    // ---------- AC-17 idempotency-key format determinism ----------

    [Fact]
    public void AC17_IdempotencyKey_Deterministic_CustomerIdAndBuildId()
    {
        var k1 = H9BffDeployHandler.BuildIdempotencyKey("acme", "ci-42");
        var k2 = H9BffDeployHandler.BuildIdempotencyKey("acme", "ci-42");
        k1.Should().Be(k2);
        k1.Should().Be("bff-acme-ci-42");

        H9BffDeployHandler.BuildIdempotencyKey("acme", "ci-43").Should().NotBe(k1,
            "new build => new key => re-deploy");
        H9BffDeployHandler.BuildIdempotencyKey("other", "ci-42").Should().NotBe(k1);
    }

    // ---------- AC-18 run not found ----------

    [Fact]
    public async Task AC18_RunNotFound_ReturnsResumableFailure()
    {
        var repo = new FakeRepository(run: null, etag: null);
        var seams = FreshGreenSeams();
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.RunNotFound);
    }

    // ---------- AC-19 handler-id mismatch ----------

    [Fact]
    public async Task AC19_HandlerIdMismatch_Throws()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-19");
        var seams = FreshGreenSeams();
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer);

        var wrongEnvelope = new HandlerEnvelope
        {
            HandlerId = "H2a",
            RunId = RunId,
            CustomerId = CustomerId,
            ParametersJson = "{}",
            EnqueuedAt = DateTimeOffset.UtcNow,
        };

        var act = async () => await handler.HandleAsync(wrongEnvelope, CancellationToken.None);
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*mismatched HandlerId*");
    }

    // ---------- AC-20 scheduled-jobs slot guard (ADR-036 A1 rule 2, GitHub #987) ----------

    [Fact]
    public async Task AC20a_SlotGuard_SetOnTheDeploySlot_BeforeKuduZipDeploy()
    {
        const string customSlot = "blue";
        var run = BuildRun();
        run.InterStepState.AppServiceStagingSlotName = customSlot;
        var repo = new FakeRepository(run, etag: "etag-20a");
        var callLog = new List<string>();
        var guard = FakeSlotGuard.Success();
        guard.CallLog = callLog;
        var kudu = FakeKuduDeployer.Success();
        kudu.CallLog = callLog;
        var seams = FreshGreenSeams(overrideKudu: kudu);
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer,
            slotGuard: guard);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        callLog.Should().Equal(new[] { FakeSlotGuard.LogEntry, FakeKuduDeployer.LogEntry },
            "the guard MUST be in place before the new build boots on the slot — a slot without it runs " +
            "scheduled jobs against production data");

        guard.CallCount.Should().Be(1);
        var request = guard.LastRequest!;
        request.SettingName.Should().Be("Scheduling__RunScheduledJobs",
            "the BFF reads Scheduling:RunScheduledJobs (SchedulingModule.RunScheduledJobsSetting) — App Service form uses '__'");
        request.SettingValue.Should().Be("false");
        request.SlotName.Should().Be(customSlot, "the guard targets the run's staging slot, not a hard-coded name");
        request.SlotName.Should().Be(kudu.LastRequest!.SlotName, "the guard targets the slot the zip-deploy targets");
        request.AppServiceName.Should().Be(AppServiceName);
        request.ResourceGroupName.Should().Be(ResourceGroupName);
        request.SubscriptionId.Should().Be(SubscriptionId);
    }

    [Fact]
    public async Task AC20b_SlotGuardFailure_BlocksKuduZipDeploy_FailsRetryableWithCleanup()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-20b");
        var guard = FakeSlotGuard.Failure("ARM rejected setting slot-sticky app setting (HTTP 403, AuthorizationFailed)");
        var seams = FreshGreenSeams();
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer,
            slotGuard: guard);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.RetryableWithCleanup,
            "same class as the slot swap — an ARM config write whose merge converges on retry");
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.ScheduledJobsSlotGuardFailed);
        failure.Diagnostic.Should().Contain("AuthorizationFailed");
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Failed, "production is untouched — not a quarantine");

        guard.CallCount.Should().Be(1);
        seams.Kudu.CallCount.Should().Be(0,
            "fail closed — no zip-deploy to a slot that would run scheduled jobs against production data");
        seams.Probe.CallCount.Should().Be(0);
        seams.Sizer.CallCount.Should().Be(0);
        seams.Swapper.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC20c_SlotGuardThrows_BlocksKuduZipDeploy_FailsRetryableWithCleanup()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-20c");
        var guard = FakeSlotGuard.Throws(new TimeoutException("ARM slot-sticky app-setting call timed out"));
        var seams = FreshGreenSeams();
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer,
            slotGuard: guard);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.RetryableWithCleanup);
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.ScheduledJobsSlotGuardInfraFault);
        failure.Diagnostic.Should().Contain("TimeoutException");
        seams.Kudu.CallCount.Should().Be(0, "fail closed — an unconfirmed guard is no guard");
        seams.Swapper.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AC20d_NegativeControl_ArtifactDownloadFails_SlotGuardNotCalled()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-20d");
        var guard = FakeSlotGuard.Success();
        var downloader = FakeArtifactDownloader.Failure("Artifact blob not found (HTTP 404)");
        var seams = FreshGreenSeams(overrideDownloader: downloader);
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer,
            slotGuard: guard);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>()
            .Which.RejectionCode.Should().Be(BffDeployRejectionCodes.ArtifactDownloadFailed);
        guard.CallCount.Should().Be(0,
            "no artifact means no deploy — the customer's App Service is not touched, not even by the guard");
        seams.Kudu.CallCount.Should().Be(0);
    }

    // ---------- the Direct message settings (steps 6b, 8b) ----------

    [Fact]
    public async Task DirectSettings_AreWrittenTogether_OnBothSlots_AfterTheSlotGuard_BeforeTheZipDeploy_KeepingEveryOtherSetting()
    {
        var callLog = new List<string>();
        var guard = FakeSlotGuard.Success();
        guard.CallLog = callLog;
        var kudu = FakeKuduDeployer.Success();
        kudu.CallLog = callLog;
        var settings = new FakeAppServiceSettings { CallLog = callLog };
        var seams = FreshGreenSeams(overrideKudu: kudu);
        var handler = BuildHandler(new FakeRepository(BuildRun(), etag: "etag-dm1"), seams.Verifier, seams.Downloader, seams.Kudu,
            seams.Swapper, seams.Probe, seams.Sizer, slotGuard: guard, settings: settings);

        (await handler.HandleAsync(BuildEnvelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        callLog.Should().Equal(FakeSlotGuard.LogEntry, FakeAppServiceSettings.MergeLogEntry, FakeKuduDeployer.LogEntry);
        var request = settings.Merges.Should().ContainSingle("both settings go in ONE write").Subject;
        (request.SubscriptionId, request.ResourceGroupName, request.AppServiceName).Should().Be((SubscriptionId, ResourceGroupName, AppServiceName));
        request.ExclusiveListKeys.Should().BeNull("H9 removes nothing");
        request.Settings.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["DirectMessage__BusinessUnitName"] = "Spaarke Direct Messages",
            ["DirectMessage__OwnerTeamName"] = "Spaarke Direct Message Owners",
        });
        settings.Slots.Values.Should().OnlyContain(slot => slot["Existing__Setting"] == "kept" && slot.Count == 3);
        settings.Slots["production"].Should().BeEquivalentTo(settings.Slots["staging"]);
    }

    [Theory]
    [InlineData("H7b")]
    [InlineData("H7c")]
    [InlineData("H7c at an earlier version")]
    public async Task DirectSettings_WhenTheSetupDidNotCompleteInThisRun_NeitherIsWritten_AndNothingIsDeployed(string missing)
    {
        var run = BuildRun();
        if (missing.Length == 3)
        {
            Forget(run, missing);
        }
        else
        {
            Complete(run, HandlerIds.H7c, H7cCustomerOwnerTeamsHandler.BuildIdempotencyKey(CustomerId, "an-earlier-hash"));
        }
        var settings = new FakeAppServiceSettings();
        var guard = FakeSlotGuard.Success();
        var seams = FreshGreenSeams();
        var handler = BuildHandler(new FakeRepository(run, etag: "etag-dm2"), seams.Verifier, seams.Downloader, seams.Kudu,
            seams.Swapper, seams.Probe, seams.Sizer, slotGuard: guard, settings: settings);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.DirectMessageSetupIncomplete);
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.Diagnostic.Should().Contain(missing[..3]).And.Contain("Do not cancel this run or start a new one").And.Contain("Resume it");
        run.FailedHandlers.Should().Contain(missing[..3], "a resume of this run dispatches every failed handler, so it repeats the step");
        settings.Merges.Should().BeEmpty();
        settings.Slots.Values.Should().OnlyContain(slot => slot.Count == 1);
        (guard.CallCount, seams.Downloader.CallCount, seams.Kudu.CallCount, seams.Swapper.CallCount).Should().Be((0, 0, 0, 0));
    }

    [Theory]
    [InlineData("refuse-production")]
    [InlineData("refuse-staging")]
    [InlineData("not-kept-on-staging")]
    [InlineData("read-fails")]
    [InlineData("read-back-fails")]
    [InlineData("throws")]
    public async Task DirectSettings_NotInPlaceOnBothSlots_BlocksTheDeploy_AndARetryConverges(string fault)
    {
        var settings = new FakeAppServiceSettings();
        switch (fault)
        {
            case "refuse-production": settings.RefuseWriteOf = "production"; break;
            case "refuse-staging": settings.RefuseWriteOf = "staging"; break;
            case "not-kept-on-staging": settings.IgnoreWriteOf = "staging"; break;
            case "read-fails": settings.ReadFailure = "HTTP 503"; break;
            case "read-back-fails": settings.ReadFailureAfterMerge = "HTTP 503"; break;
            case "throws": settings.Throws = new TimeoutException("ARM timed out"); break;
        }
        var seams = FreshGreenSeams();
        var handler = BuildHandler(new FakeRepository(BuildRun(), etag: "etag-dm3"), seams.Verifier, seams.Downloader, seams.Kudu,
            seams.Swapper, seams.Probe, seams.Sizer, settings: settings);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(fault is "throws" or "read-fails"
            ? BffDeployRejectionCodes.DirectMessageSettingsInfraFault
            : BffDeployRejectionCodes.DirectMessageSettingsWriteFailed);
        failure.Class.Should().Be(FailureClass.RetryableWithCleanup);
        (seams.Kudu.CallCount, seams.Swapper.CallCount).Should().Be((0, 0), "the new build never starts without the settings");
        // Per slot, both or neither: a slot never holds one of the two.
        settings.Slots.Values.Should().OnlyContain(slot => slot.Count == 1 || slot.Count == 3);

        (settings.RefuseWriteOf, settings.IgnoreWriteOf, settings.ReadFailure, settings.Throws) = (null, null, null, null);
        settings.ReadFailureAfterMerge = null;
        (await handler.HandleAsync(BuildEnvelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();
        settings.Slots.Values.Should().OnlyContain(slot => slot.Count == 3 && slot["Existing__Setting"] == "kept");
    }

    [Theory]
    [InlineData("DirectMessage__BusinessUnitName", "production")]
    [InlineData("DirectMessage__BusinessUnitName", "staging")]
    [InlineData("DirectMessage__OwnerTeamName", "production")]
    [InlineData("DirectMessage__OwnerTeamName", "staging")]
    public async Task DirectSettings_SetToAnotherValueThanTheSetupH7cVerified_StopH9_AndNothingIsOverwritten(string name, string slot)
    {
        const string another = "Another name entirely";
        var settings = FakeAppServiceSettings.Configured();
        settings.Slots[slot][name] = another;
        var guard = FakeSlotGuard.Success();
        var seams = FreshGreenSeams();
        var repo = new FakeRepository(BuildRun(), etag: "etag-dm4");
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu,
            seams.Swapper, seams.Probe, seams.Sizer, slotGuard: guard, settings: settings);

        var failure = (await handler.HandleAsync(BuildEnvelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Failure>().Subject;

        failure.RejectionCode.Should().Be(BffDeployRejectionCodes.DirectMessageSettingsDiffer);
        failure.Class.Should().Be(FailureClass.QuarantineRequired);
        failure.Diagnostic.Should().Contain($"{name} on the {slot} slot").And.NotContain(another, "a setting's value is never shown");
        System.Text.Json.JsonSerializer.Serialize(repo.LastWrittenRun).Should().NotContain(another);
        settings.Merges.Should().BeEmpty();
        settings.Slots[slot][name].Should().Be(another);
        (guard.CallCount, seams.Kudu.CallCount, seams.Swapper.CallCount).Should().Be((0, 0, 0));
    }

    [Theory]
    [InlineData("DirectMessage__BusinessUnitName", null)]
    [InlineData("DirectMessage__OwnerTeamName", " ")]
    public async Task DirectSettings_OnlyOneOfTheTwoSet_WithTheRightValue_IsCompletedOnBothSlots(string lacking, string? value)
    {
        var settings = FakeAppServiceSettings.Configured();
        foreach (var slot in settings.Slots.Values)
        {
            slot.Remove(lacking);
            if (value is not null)
            {
                slot[lacking] = value;
            }
        }
        var seams = FreshGreenSeams();
        var handler = BuildHandler(new FakeRepository(BuildRun(), etag: "etag-dm5"), seams.Verifier, seams.Downloader, seams.Kudu,
            seams.Swapper, seams.Probe, seams.Sizer, settings: settings);

        (await handler.HandleAsync(BuildEnvelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        settings.Merges.Should().ContainSingle();
        settings.Slots.Values.Should().OnlyContain(slot => slot["DirectMessage__BusinessUnitName"] == "Spaarke Direct Messages"
            && slot["DirectMessage__OwnerTeamName"] == "Spaarke Direct Message Owners");
    }

    [Theory]
    [InlineData("read")]
    [InlineData("write")]
    [InlineData("slot guard")]
    public async Task SettingsCalls_ThatThrow_LeaveArmsTextOutOfTheErrorAndTheRun(string call)
    {
        var fault = new Azure.RequestFailedException(400, "Some__Name = zq7", "BadRequest", new InvalidOperationException("zq7"));
        var settings = new FakeAppServiceSettings { ReadThrows = call == "read" ? fault : null, Throws = call == "write" ? fault : null };
        var seams = FreshGreenSeams();
        var repo = new FakeRepository(BuildRun(), etag: "etag-dm6");
        var handler = BuildHandler(repo, seams.Verifier, seams.Downloader, seams.Kudu, seams.Swapper, seams.Probe, seams.Sizer,
            slotGuard: call == "slot guard" ? FakeSlotGuard.Throws(fault) : FakeSlotGuard.Success(), settings: settings);

        var failure = (await handler.HandleAsync(BuildEnvelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Failure>().Subject;

        failure.Diagnostic.Should().Contain("HTTP 400, BadRequest").And.NotContain("zq7");
        System.Text.Json.JsonSerializer.Serialize(repo.LastWrittenRun).Should().Contain("HTTP 400, BadRequest").And.NotContain("zq7");
    }

    // ---------- helpers ----------

    private H9BffDeployHandler BuildHandler(
        IProvisioningRunRepository repo,
        IArtifactManifestVerifier verifier,
        IBffArtifactDownloader downloader,
        IKuduZipDeployer kudu,
        IAppServiceSlotSwapper swapper,
        IHealthProbe probe,
        IBffPublishSizeReporter sizer,
        ISlotStickyAppSettingWriter? slotGuard = null,
        Action<BffDeployOptions>? configureOptions = null,
        FakeAppServiceSettings? settings = null)
    {
        var options = new BffDeployOptions
        {
            BaselinePublishSizeBytes = 44_960_000L,
            PublishSizeDeltaThresholdBytes = 5L * 1024L * 1024L,
            AbsolutePublishSizeCeilingBytes = 60L * 1024L * 1024L,
            ProvisioningArtifactsContainerUri = "https://faketest.blob.core.windows.net/provisioning-artifacts",
        };
        configureOptions?.Invoke(options);
        settings ??= new FakeAppServiceSettings();

        return new H9BffDeployHandler(
            repo, verifier, downloader, slotGuard ?? FakeSlotGuard.Success(), settings, settings, kudu, swapper, probe, sizer,
            Options.Create(options),
            NullLogger<H9BffDeployHandler>.Instance);
    }

    private sealed record GreenSeams(
        FakeManifestVerifier Verifier,
        FakeArtifactDownloader Downloader,
        FakeKuduDeployer Kudu,
        FakeSlotSwapper Swapper,
        FakeHealthProbe Probe,
        FakeSizeReporter Sizer);

    private GreenSeams FreshGreenSeams(
        FakeManifestVerifier? overrideVerifier = null,
        FakeArtifactDownloader? overrideDownloader = null,
        FakeKuduDeployer? overrideKudu = null,
        FakeSlotSwapper? overrideSwapper = null,
        FakeHealthProbe? overrideProbe = null,
        FakeSizeReporter? overrideSizer = null)
        => new(
            overrideVerifier ?? FakeManifestVerifier.Verified(BuildId, ArtifactBlobName),
            overrideDownloader ?? FakeArtifactDownloader.Success(_tempLocalZip),
            overrideKudu ?? FakeKuduDeployer.Success(),
            overrideSwapper ?? FakeSlotSwapper.Success(),
            overrideProbe ?? FakeHealthProbe.Success(),
            overrideSizer ?? FakeSizeReporter.Ok());

    private static HandlerEnvelope BuildEnvelope() => new()
    {
        HandlerId = H9BffDeployHandler.HandlerIdentifier,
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
            EnvironmentId = "env-guid",
            TenancyModel = "Model2",
            Status = RunStatus.Running,
            Profile = "spaarke-hosted-model2",
        };
        // Intake values — run.Parameters.NonSecret.
        run.Parameters.NonSecret[H9BffDeployHandler.TenantIdParameterKey] = TenantId;
        run.Parameters.NonSecret[H9BffDeployHandler.SubscriptionIdParameterKey] = SubscriptionId;
        run.Parameters.NonSecret[H9BffDeployHandler.BuildIdParameterKey] = BuildId;
        run.Parameters.NonSecret[H9BffDeployHandler.HealthCheckPathParameterKey] = HealthCheckPath;
        // H2a's outputs — run.InterStepState (task 245a, G25).
        run.InterStepState.ResourceGroupName = ResourceGroupName;
        run.InterStepState.AppServiceName = AppServiceName;
        run.InterStepState.AppServiceStagingSlotName = StagingSlotName;
        // The DAG runs H7b and H7c first; H9 asserts it (step 6b).
        Complete(run, HandlerIds.H7b, "secure-record-setup");
        Complete(run, HandlerIds.H7c, H7cCustomerOwnerTeamsHandler.BuildIdempotencyKey(
            CustomerId, H7cCustomerOwnerTeamsHandler.ComputeSetHash(CustomerOwnerRoleSet.Embedded)));
        return run;
    }

    private static void Forget(ProvisioningRun run, string phase)
    {
        foreach (var completed in run.CompletedPhases.Where(cp => cp.Phase == phase).ToArray())
        {
            run.CompletedPhases.Remove(completed);
        }
    }

    private static void Complete(ProvisioningRun run, string phase, string idempotencyKey)
    {
        Forget(run, phase);
        run.CompletedPhases.Add(new CompletedPhase { Phase = phase, IdempotencyKey = idempotencyKey, CompletedAt = DateTimeOffset.UtcNow });
    }

    // ---------- fakes ----------

    private sealed class FakeRepository : IProvisioningRunRepository
    {
        private ProvisioningRun? _run;
        private string? _etag;
        public ProvisioningRun? LastWrittenRun { get; private set; }

        public FakeRepository(ProvisioningRun? run, string? etag)
        {
            _run = run;
            _etag = etag;
        }

        public Task<ProvisioningRunReadResult?> ReadRunAsync(string customerId, string runId, CancellationToken ct)
            => Task.FromResult(_run is null || _etag is null
                ? null
                : new ProvisioningRunReadResult(_run, _etag));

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

    private sealed class FakeManifestVerifier : IArtifactManifestVerifier
    {
        private readonly ArtifactManifestVerificationResult? _result;
        private readonly Exception? _throwOnCall;
        public int CallCount { get; private set; }
        public string? LastRequestedBuildId { get; private set; }

        private FakeManifestVerifier(ArtifactManifestVerificationResult? result, Exception? throwOnCall)
        {
            _result = result;
            _throwOnCall = throwOnCall;
        }

        public static FakeManifestVerifier Verified(
            string buildId, string artifactBlobName, IReadOnlyDictionary<string, BffRequiredAncestor>? requiredAncestors = null)
            => new(new ArtifactManifestVerificationResult.Verified(
                new ArtifactManifest(
                    buildId,
                    "sha-test-abc123",
                    44_500_000L,
                    artifactBlobName,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["r3AnalyzersAsErrors"] = "Passed",
                        ["godClassRatchet"] = "Passed",
                        ["archTests"] = "Passed",
                        ["namingConformance"] = "Passed",
                        ["graphAppRoleParity"] = "Skipped",
                    },
                    requiredAncestors)), null);

        public static FakeManifestVerifier Rejected(string diagnostic)
            => new(new ArtifactManifestVerificationResult.Rejected(diagnostic), null);

        public static FakeManifestVerifier Throws(Exception ex) => new(null, ex);

        public Task<ArtifactManifestVerificationResult> VerifyAsync(ArtifactManifestVerificationRequest request, CancellationToken ct)
        {
            CallCount++;
            LastRequestedBuildId = request.RequestedBuildId;
            if (_throwOnCall is not null) throw _throwOnCall;
            return Task.FromResult(_result!);
        }
    }

    private sealed class FakeArtifactDownloader : IBffArtifactDownloader
    {
        private readonly ArtifactDownloadResult? _result;
        private readonly Exception? _throwOnCall;
        public int CallCount { get; private set; }

        private FakeArtifactDownloader(ArtifactDownloadResult? result, Exception? throwOnCall)
        {
            _result = result;
            _throwOnCall = throwOnCall;
        }

        public static FakeArtifactDownloader Success(string localZipPath)
            => new(new ArtifactDownloadResult.Success(localZipPath, 44_500_000L), null);

        public static FakeArtifactDownloader Failure(string diagnostic)
            => new(new ArtifactDownloadResult.Failure(diagnostic), null);

        public static FakeArtifactDownloader Throws(Exception ex) => new(null, ex);

        public Task<ArtifactDownloadResult> DownloadAsync(ArtifactDownloadRequest request, CancellationToken ct)
        {
            CallCount++;
            if (_throwOnCall is not null) throw _throwOnCall;
            return Task.FromResult(_result!);
        }
    }

    private sealed class FakeKuduDeployer : IKuduZipDeployer
    {
        public const string LogEntry = "kudu-zip-deploy";
        private readonly KuduZipDeployResult? _result;
        private readonly Exception? _throwOnCall;
        public int CallCount { get; private set; }
        public KuduZipDeployRequest? LastRequest { get; private set; }

        /// <summary>Optional log shared with other fakes so a test can assert call ORDER across seams.</summary>
        public List<string>? CallLog { get; set; }

        private FakeKuduDeployer(KuduZipDeployResult? result, Exception? throwOnCall)
        {
            _result = result;
            _throwOnCall = throwOnCall;
        }

        public static FakeKuduDeployer Success() => new(new KuduZipDeployResult.Success(TimeSpan.FromSeconds(45)), null);

        public static FakeKuduDeployer Failure(string diagnostic) => new(new KuduZipDeployResult.Failure(diagnostic), null);

        public static FakeKuduDeployer Throws(Exception ex) => new(null, ex);

        public Task<KuduZipDeployResult> DeployAsync(KuduZipDeployRequest request, CancellationToken ct)
        {
            CallCount++;
            LastRequest = request;
            CallLog?.Add(LogEntry);
            if (_throwOnCall is not null) throw _throwOnCall;
            return Task.FromResult(_result!);
        }
    }

    private sealed class FakeSlotGuard : ISlotStickyAppSettingWriter
    {
        public const string LogEntry = "scheduled-jobs-slot-guard";
        private readonly SlotStickyAppSettingResult? _result;
        private readonly Exception? _throwOnCall;
        public int CallCount { get; private set; }
        public SlotStickyAppSettingRequest? LastRequest { get; private set; }

        /// <summary>Optional log shared with other fakes so a test can assert call ORDER across seams.</summary>
        public List<string>? CallLog { get; set; }

        private FakeSlotGuard(SlotStickyAppSettingResult? result, Exception? throwOnCall)
        {
            _result = result;
            _throwOnCall = throwOnCall;
        }

        public static FakeSlotGuard Success()
            => new(new SlotStickyAppSettingResult.Success(StickyNameAdded: true, SettingWritten: true), null);

        public static FakeSlotGuard Failure(string diagnostic)
            => new(new SlotStickyAppSettingResult.Failure(diagnostic), null);

        public static FakeSlotGuard Throws(Exception ex) => new(null, ex);

        public static FakeSlotGuard SwapInProgress(string diagnostic)
            => new(new SlotStickyAppSettingResult.SlotSwapInProgress(diagnostic), null);

        public Task<SlotStickyAppSettingResult> EnsureAsync(SlotStickyAppSettingRequest request, CancellationToken ct)
        {
            CallCount++;
            LastRequest = request;
            CallLog?.Add(LogEntry);
            if (_throwOnCall is not null) throw _throwOnCall;
            return Task.FromResult(_result!);
        }
    }

    private sealed class FakeSlotSwapper : IAppServiceSlotSwapper
    {
        private readonly Queue<Func<SlotSwapResult>> _plannedOutcomes;
        private readonly Exception? _firstCallThrows;
        private readonly Exception? _secondCallThrows;
        public int CallCount { get; private set; }
        public List<SlotSwapRequest> LastRequests { get; } = new();

        private FakeSlotSwapper(Queue<Func<SlotSwapResult>> plan, Exception? firstThrows, Exception? secondThrows)
        {
            _plannedOutcomes = plan;
            _firstCallThrows = firstThrows;
            _secondCallThrows = secondThrows;
        }

        public static FakeSlotSwapper Success()
        {
            var q = new Queue<Func<SlotSwapResult>>();
            q.Enqueue(() => new SlotSwapResult.Success(TimeSpan.FromSeconds(30)));
            return new(q, null, null);
        }

        public static FakeSlotSwapper Failure(string diagnostic)
        {
            var q = new Queue<Func<SlotSwapResult>>();
            q.Enqueue(() => new SlotSwapResult.Failure(diagnostic));
            return new(q, null, null);
        }

        public static FakeSlotSwapper SuccessThenSuccess()
        {
            var q = new Queue<Func<SlotSwapResult>>();
            q.Enqueue(() => new SlotSwapResult.Success(TimeSpan.FromSeconds(30)));
            q.Enqueue(() => new SlotSwapResult.Success(TimeSpan.FromSeconds(30)));
            return new(q, null, null);
        }

        public static FakeSlotSwapper SuccessThenFailure(string secondFailureDiagnostic)
        {
            var q = new Queue<Func<SlotSwapResult>>();
            q.Enqueue(() => new SlotSwapResult.Success(TimeSpan.FromSeconds(30)));
            q.Enqueue(() => new SlotSwapResult.Failure(secondFailureDiagnostic));
            return new(q, null, null);
        }

        public static FakeSlotSwapper Throws(Exception firstCallEx, bool thenSuccess)
            => new(new Queue<Func<SlotSwapResult>>(), firstCallEx,
                thenSuccess ? null : null);

        public static FakeSlotSwapper SuccessThenThrows(Exception secondCallEx)
        {
            var q = new Queue<Func<SlotSwapResult>>();
            q.Enqueue(() => new SlotSwapResult.Success(TimeSpan.FromSeconds(30)));
            return new(q, null, secondCallEx);
        }

        public Task<SlotSwapResult> SwapAsync(SlotSwapRequest request, CancellationToken ct)
        {
            CallCount++;
            LastRequests.Add(request);
            if (CallCount == 1 && _firstCallThrows is not null) throw _firstCallThrows;
            if (CallCount == 2 && _secondCallThrows is not null) throw _secondCallThrows;
            if (_plannedOutcomes.Count == 0)
            {
                throw new InvalidOperationException(
                    $"FakeSlotSwapper exhausted its planned outcomes after {CallCount} calls.");
            }
            return Task.FromResult(_plannedOutcomes.Dequeue()());
        }
    }

    private sealed class FakeHealthProbe : IHealthProbe
    {
        private readonly Queue<Func<HealthProbeResult>> _plannedOutcomes;
        private readonly Exception? _firstCallThrows;
        private readonly Exception? _secondCallThrows;
        public int CallCount { get; private set; }
        public List<string> RequestedUrls { get; } = new();

        private FakeHealthProbe(Queue<Func<HealthProbeResult>> plan, Exception? firstThrows, Exception? secondThrows)
        {
            _plannedOutcomes = plan;
            _firstCallThrows = firstThrows;
            _secondCallThrows = secondThrows;
        }

        /// <summary>Every call (staging + production) returns 200.</summary>
        public static FakeHealthProbe Success()
        {
            var q = new Queue<Func<HealthProbeResult>>();
            q.Enqueue(() => new HealthProbeResult.Success(1, TimeSpan.FromSeconds(1)));
            q.Enqueue(() => new HealthProbeResult.Success(1, TimeSpan.FromSeconds(1)));
            return new(q, null, null);
        }

        /// <summary>First call (staging) fails — handler must not call again.</summary>
        public static FakeHealthProbe StagingFailure(string diagnostic)
        {
            var q = new Queue<Func<HealthProbeResult>>();
            q.Enqueue(() => new HealthProbeResult.Failure(24, diagnostic));
            return new(q, null, null);
        }

        /// <summary>Staging succeeds, production (post-swap) fails — triggers rollback.</summary>
        public static FakeHealthProbe SuccessThenFailure(string diagnostic)
        {
            var q = new Queue<Func<HealthProbeResult>>();
            q.Enqueue(() => new HealthProbeResult.Success(1, TimeSpan.FromSeconds(1)));
            q.Enqueue(() => new HealthProbeResult.Failure(24, diagnostic));
            return new(q, null, null);
        }

        /// <summary>Staging succeeds, production (post-swap) throws — triggers rollback.</summary>
        public static FakeHealthProbe SuccessThenThrows(Exception secondCallEx)
        {
            var q = new Queue<Func<HealthProbeResult>>();
            q.Enqueue(() => new HealthProbeResult.Success(1, TimeSpan.FromSeconds(1)));
            return new(q, null, secondCallEx);
        }

        public Task<HealthProbeResult> ProbeAsync(HealthProbeRequest request, CancellationToken ct)
        {
            CallCount++;
            RequestedUrls.Add(request.TargetUrl);
            if (CallCount == 1 && _firstCallThrows is not null) throw _firstCallThrows;
            if (CallCount == 2 && _secondCallThrows is not null) throw _secondCallThrows;
            if (_plannedOutcomes.Count == 0)
            {
                throw new InvalidOperationException(
                    $"FakeHealthProbe exhausted its planned outcomes after {CallCount} calls.");
            }
            return Task.FromResult(_plannedOutcomes.Dequeue()());
        }
    }

    private sealed class FakeSizeReporter : IBffPublishSizeReporter
    {
        private readonly PublishSizeReport? _report;
        private readonly Exception? _throwOnCall;
        public int CallCount { get; private set; }

        private FakeSizeReporter(PublishSizeReport? report, Exception? throwOnCall)
        {
            _report = report;
            _throwOnCall = throwOnCall;
        }

        public static FakeSizeReporter Ok(long bytes = 44_500_000L)
            => new(new PublishSizeReport(
                AbsoluteBytes: bytes,
                DeltaBytes: bytes - 44_960_000L,
                ExceedsDeltaThreshold: false,
                ExceedsAbsoluteCeiling: false,
                Summary: $"OK ({bytes} bytes)"), null);

        public static FakeSizeReporter WithFlags(long bytes, long deltaBytes, bool exceedsDelta, bool exceedsAbsolute)
            => new(new PublishSizeReport(
                AbsoluteBytes: bytes,
                DeltaBytes: deltaBytes,
                ExceedsDeltaThreshold: exceedsDelta,
                ExceedsAbsoluteCeiling: exceedsAbsolute,
                Summary: $"{(exceedsAbsolute ? "ABSOLUTE-CEILING-EXCEEDED " : "")}{(exceedsDelta ? "DELTA-EXCEEDED " : "")}({bytes} bytes)"), null);

        public static FakeSizeReporter Throws(Exception ex) => new(null, ex);

        public Task<PublishSizeReport> MeasureAsync(PublishSizeReportRequest request, CancellationToken ct)
        {
            CallCount++;
            if (_throwOnCall is not null) throw _throwOnCall;
            return Task.FromResult(_report!);
        }
    }
}
