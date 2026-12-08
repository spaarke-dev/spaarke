// -----------------------------------------------------------------------------
// H12bAppConfigSeedHandlerTests.cs
//
// L2 CONTROL-PLANE H12b app-config seed handler unit tests (task 071).
//
// SCOPE:
//   Pure unit tests with in-memory fakes — no live Cosmos, no live Service
//   Bus, no live pwsh shell-out. ADR-038 path #1 (pure C# unit test — no
//   external processes).
//
// COVERAGE (POML acceptance criteria mapping):
//   AC-1  Happy path — Success + Cosmos records H12b complete (no H12c dispatch; reconciler chains)
//   AC-2  HandleAsync uses IAppConfigSeeder registry (contract, not manifest scope filter)
//   AC-3  Idempotency key = h12b-{customerId}-{manifestHash}; second call is durable no-op
//   AC-4  Reconciler DAG parallel-fires H12a + H12b — verified by DagAdvancer test (owned by task 058); H12b's own contract is DAG-position independent
//   AC-5  Seeder failure → HandlerResult.Failure(Resumable, SeederFailed) with offending scope in diagnostic
//   AC-6  Negative: NO AI record type in seeder registry — every registered seeder scope is app-config (structural)
//   AC-7  Build 0/0 + zero analyzer warnings — validated by build gate, not tested here
//
// Plus defensive negative branches:
//   - Missing tenantId (§4D I1) → Failure(Resumable, MissingTenantId); NO seeder fires
//   - Missing InterStepState.DataverseEnvUrl (H5 output, task 245a; §4D I1) → Failure(Resumable, MissingDataverseUrl); NO seeder fires
//   - Env URL present only in NonSecret["dataverseUrl"] is NOT read → MissingDataverseUrl (G25 guard)
//   - Seeder input carries InterStepState.DataverseEnvUrl
//   - Run not found in Cosmos partition → Failure(Resumable, RunNotFound)
//   - HandlerId mismatch → throws InvalidOperationException (defensive dispatch bug detector)
//   - Manifest not found (the reader's NotFound) → Failure(Resumable, ManifestNotFound)
//   - Task 253: the idempotency key's manifestHash is the shared ISeedManifestReader's content hash
//   - Optimistic-concurrency race on success write → Failure(Resumable, ConcurrentWriteConflict)
//   - Seeder throws unexpected exception → Failure(Resumable, SeederInfrastructureError)
//   - Idempotency-key format determinism (customerId → single key given constant manifestHash)
//   - Deferred seeders roll into Success outcome, NOT Failed
//   - Mixed Ok/Deferred/Failed → Failed wins
// -----------------------------------------------------------------------------

using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Provisioning.ControlPlane.Handlers.AiSeedChain;
using Sprk.Provisioning.ControlPlane.Enqueue;
using Sprk.Provisioning.ControlPlane.Handlers;
using Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;
using Sprk.Provisioning.ControlPlane.Models;
using Sprk.Provisioning.ControlPlane.Repositories;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

public sealed class H12bAppConfigSeedHandlerTests
{
    private const string CustomerId = "acme";
    private const string RunId = "01j7q3zp-appconfig-run";
    private const string TenantId = "00000000-1111-2222-3333-444444444444";
    private const string DataverseUrl = "https://acme.crm.dynamics.com";

    // Task 253: H12b's manifestHash is the shared seed-manifest reader's content hash (no disk file).
    private const string _expectedManifestHash = "3f6a0c1d9e8b7a6f5e4d3c2b1a0f9e8d7c6b5a4f3e2d1c0b9a8f7e6d5c4b3a2f";

    // ---------- AC-1 Happy path ----------

    [Fact]
    public async Task AC1_HappyPath_ReturnsSuccess_RecordsH12bComplete_AndDoesNotChainH12c()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-1");
        var seeders = new IAppConfigSeeder[]
        {
            FakeSeeder.Ok(AppConfigSeedScopes.DataGrid),
            FakeSeeder.Ok(AppConfigSeedScopes.WorkspaceLayout),
        };
        var handler = NewHandler(repo, seeders);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var expectedKey = H12bAppConfigSeedHandler.BuildIdempotencyKey(CustomerId, _expectedManifestHash);
        result.Should().BeOfType<HandlerResult.Success>()
            .Which.IdempotencyKey.Should().Be(expectedKey);

        seeders.OfType<FakeSeeder>().Should().OnlyContain(s => s.CallCount == 1);

        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Running);
        repo.LastWrittenRun.CurrentPhase.Should().Be(H12bAppConfigSeedHandler.HandlerIdentifier,
            "T186 L19: H12b records itself; the reconciler dispatches H12c once H12a + H12b + H2a are done.");
        repo.LastWrittenRun.CompletedPhases.Should().ContainSingle(cp => cp.Phase == H12bAppConfigSeedHandler.HandlerIdentifier);
        repo.LastWrittenRun.GateStates.Should().ContainKey(AppConfigSeedGates.AppConfigSeeded);
    }

    // ---------- AC-2 Uses seeder registry (all invoked, sequential) ----------

    [Fact]
    public async Task AC2_HandleAsync_InvokesEveryRegisteredSeeder_InRegistrationOrder()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-1");
        var callOrder = new List<string>();
        var seeders = new IAppConfigSeeder[]
        {
            new FakeSeeder(AppConfigSeedScopes.DataGrid, () => { callOrder.Add(AppConfigSeedScopes.DataGrid); return AppConfigSeederResult.Ok("ok"); }),
            new FakeSeeder(AppConfigSeedScopes.WorkspaceLayout, () => { callOrder.Add(AppConfigSeedScopes.WorkspaceLayout); return AppConfigSeederResult.Ok("ok"); }),
            new FakeSeeder(AppConfigSeedScopes.FieldMapping, () => { callOrder.Add(AppConfigSeedScopes.FieldMapping); return AppConfigSeederResult.Deferred("deferred"); }),
            new FakeSeeder(AppConfigSeedScopes.ChartDefinition, () => { callOrder.Add(AppConfigSeedScopes.ChartDefinition); return AppConfigSeederResult.Deferred("deferred"); }),
        };
        var handler = NewHandler(repo, seeders);

        await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        callOrder.Should().Equal(
            AppConfigSeedScopes.DataGrid,
            AppConfigSeedScopes.WorkspaceLayout,
            AppConfigSeedScopes.FieldMapping,
            AppConfigSeedScopes.ChartDefinition);
    }

    // ---------- AC-3 Idempotency ----------

    [Fact]
    public async Task AC3_Idempotency_SecondCallWithSameKey_IsDurableNoOp()
    {
        var run = BuildRun();
        var expectedKey = H12bAppConfigSeedHandler.BuildIdempotencyKey(CustomerId, _expectedManifestHash);
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = H12bAppConfigSeedHandler.HandlerIdentifier,
            IdempotencyKey = expectedKey,
            StartedAt = DateTimeOffset.UtcNow.AddSeconds(-30),
            CompletedAt = DateTimeOffset.UtcNow.AddSeconds(-29),
            JobId = "prior-job",
        });
        var repo = new FakeRepository(run, etag: "etag-1");
        var seeder = FakeSeeder.Ok(AppConfigSeedScopes.DataGrid);
        var handler = NewHandler(repo, new IAppConfigSeeder[] { seeder });

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>()
            .Which.IdempotencyKey.Should().Be(expectedKey);
        seeder.CallCount.Should().Be(0, "durable no-op MUST NOT invoke any seeder.");
        repo.WriteCount.Should().Be(0, "durable no-op MUST NOT rewrite Cosmos.");
    }

    [Fact]
    public void AC3_BuildIdempotencyKey_UsesExpectedFormat()
    {
        var key = H12bAppConfigSeedHandler.BuildIdempotencyKey("custx", "MANIFESTHASH");
        key.Should().Be("h12b-custx-MANIFESTHASH");
    }

    [Fact]
    public async Task ISS039_ARefusedReferenceRowCreate_SurfacesAsTheHandlersResumableSeederFailed()
    {
        var http = new HttpClient(new RefuseEveryPostHandler());
        var seeder = new DataverseWebApiReferenceDataSeeder(
            http,
            Microsoft.Extensions.Options.Options.Create(new AppConfigSeedOptions()),
            NullLogger<DataverseWebApiReferenceDataSeeder>.Instance,
            _ => new StaticTokenCredential(),
            () => ReferenceDataSet.Tables);
        var handler = NewHandler(new FakeRepository(BuildRun(), "etag-fail"), new IAppConfigSeeder[] { seeder });

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(AppConfigSeedRejectionCodes.SeederFailed);
        failure.Diagnostic.Should().Contain("[reference-data]").And.Contain("POST sprk_eventtype_refs");
    }

    /// <summary>GET list returns an empty table; every POST is refused (400).</summary>
    private sealed class RefuseEveryPostHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(request.Method == HttpMethod.Get
                ? new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"value\":[]}", System.Text.Encoding.UTF8, "application/json"),
                }
                : new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("{\"error\":{\"message\":\"refused\"}}", System.Text.Encoding.UTF8, "application/json"),
                });
    }

    private sealed class StaticTokenCredential : Azure.Core.TokenCredential
    {
        public override Azure.Core.AccessToken GetToken(Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new("fake-token", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<Azure.Core.AccessToken> GetTokenAsync(Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken)
            => ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    // ---------- Data-setup plan D4: the starter taxonomy pack comes from the run's intake, through the shared catalog ----------

    [Theory]
    [InlineData(null, "legal-standard")]    // absent -> the default (owner decision B)
    [InlineData("legal-standard", "legal-standard")]
    [InlineData("none", "none")]
    public async Task D4_ThePackTheRunSelected_IsPassedToEverySeeder(string? stored, string expected)
    {
        var run = BuildRun();
        if (stored is not null)
        {
            run.Parameters.NonSecret[IntakeParameterCatalog.ReferenceDataPack] = stored;
        }

        var seeder = FakeSeeder.Ok(AppConfigSeedScopes.ReferenceData);
        var handler = NewHandler(new FakeRepository(run, "etag-1"), new IAppConfigSeeder[] { seeder });

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        seeder.LastInput!.ReferenceDataPack.Should().Be(expected);
    }

    [Theory]
    [InlineData("Legal-Standard")]   // exact case
    [InlineData("enterprise")]
    public async Task D4_AnUnknownPack_FailsResumable_WithItsOwnRejectionCode_BeforeAnySeederRuns(string stored)
    {
        var run = BuildRun();
        run.Parameters.NonSecret[IntakeParameterCatalog.ReferenceDataPack] = stored;
        var seeder = FakeSeeder.Ok(AppConfigSeedScopes.ReferenceData);
        var repo = new FakeRepository(run, "etag-1");
        var handler = NewHandler(repo, new IAppConfigSeeder[] { seeder });

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(AppConfigSeedRejectionCodes.InvalidReferenceDataPack);
        failure.Diagnostic.Should().Contain($"'{stored}'").And.Contain("legal-standard | none");
        seeder.CallCount.Should().Be(0, "nothing is seeded when the pack is not one the catalog accepts");
    }

    [Fact]
    public async Task AC3_ManifestEdit_NewReaderHash_ReDrivesTheSeeders()
    {
        // A run that completed H12b under the OLD manifest hash re-seeds when the manifest changes.
        var run = BuildRun();
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = "H12b",
            IdempotencyKey = H12bAppConfigSeedHandler.BuildIdempotencyKey(CustomerId, _expectedManifestHash),
            StartedAt = DateTimeOffset.UtcNow.AddMinutes(-2),
            CompletedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            JobId = RunId,
        });
        var seeder = FakeSeeder.Ok(AppConfigSeedScopes.DataGrid);
        var handler = NewHandlerWithReader(new FakeRepository(run, "etag-edit"), new[] { seeder },
            FakeSeedManifestReader.WithHash("aa11" + _expectedManifestHash[4..]));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        seeder.CallCount.Should().Be(1, "a new manifest hash is a new idempotency key — the seeders run again");
    }

    // ---------- AC-5 Seeder failure ----------

    [Fact]
    public async Task AC5_SeederFailure_ReturnsFailure_ResumableWithSeederFailedCode()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-1");
        var seeders = new IAppConfigSeeder[]
        {
            FakeSeeder.Ok(AppConfigSeedScopes.DataGrid),
            new FakeSeeder(AppConfigSeedScopes.WorkspaceLayout, () =>
                AppConfigSeederResult.Failed("Deploy-SystemWorkspaceLayouts.ps1 exited 1: az token acquisition failed")),
        };
        var handler = NewHandler(repo, seeders);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(AppConfigSeedRejectionCodes.SeederFailed);
        failure.Diagnostic.Should().Contain(AppConfigSeedScopes.WorkspaceLayout,
            "rolled-up diagnostic MUST name the offending scope for operator triage.");
        failure.Diagnostic.Should().Contain("az token acquisition failed",
            "rolled-up diagnostic MUST carry the seeder's own diagnostic string.");

        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Failed);
    }

    // ---------- AC-6 Structural negative: no AI scope in registry ----------

    [Fact]
    public void AC6_AppConfigSeedScopes_ContainsNoAiRecordType()
    {
        // AI record types (per ADR-039 / spec.md FR-15 — H12a's scope):
        //   sprk_playbookconsumer, sprk_analysisaction, sprk_analysistool,
        //   sprk_knowledge, sprk_skill, sprk_playbook, sprk_aioutputtype,
        //   sprk_aimodeldeployment
        var allScopes = new[]
        {
            AppConfigSeedScopes.DataGrid,
            AppConfigSeedScopes.WorkspaceLayout,
            AppConfigSeedScopes.FieldMapping,
            AppConfigSeedScopes.ChartDefinition,
        };
        var aiSubstrings = new[] { "ai-", "playbook", "action", "tool", "knowledge", "skill", "output-type" };
        foreach (var scope in allScopes)
        {
            aiSubstrings.Should().OnlyContain(sub => !scope.Contains(sub, StringComparison.OrdinalIgnoreCase),
                $"scope '{scope}' MUST NOT overlap with H12a's AI-domain scope names (ADR-039 + spec.md FR-15).");
        }
    }

    // ---------- Defensive: Missing tenantId (§4D I1) ----------

    [Fact]
    public async Task MissingTenantId_ReturnsFailure_MissingTenantId_NoSeederFires()
    {
        var run = BuildRun();
        run.Parameters.NonSecret.Remove("tenantId"); // §4D I1 — no fallback allowed.
        var repo = new FakeRepository(run, etag: "etag-1");
        var seeder = FakeSeeder.Ok(AppConfigSeedScopes.DataGrid);
        var handler = NewHandler(repo, new IAppConfigSeeder[] { seeder });

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(AppConfigSeedRejectionCodes.MissingTenantId);

        seeder.CallCount.Should().Be(0, "no seeder may fire against a default-tenant fallback (§4D I1).");
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Failed);
    }

    // ---------- Defensive: Missing Dataverse env URL (H5's InterStepState output) ----------

    [Fact]
    public async Task MissingDataverseUrl_ReturnsFailure_MissingDataverseUrl_NoSeederFires()
    {
        var run = BuildRun();
        run.InterStepState.DataverseEnvUrl = null; // H5's output not recorded on this run.
        var repo = new FakeRepository(run, etag: "etag-1");
        var seeder = FakeSeeder.Ok(AppConfigSeedScopes.DataGrid);
        var handler = NewHandler(repo, new IAppConfigSeeder[] { seeder });

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(AppConfigSeedRejectionCodes.MissingDataverseUrl);
        seeder.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task SeederInput_CarriesInterStepStateDataverseEnvUrl()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-1");
        var seeder = FakeSeeder.Ok(AppConfigSeedScopes.DataGrid);
        var handler = NewHandler(repo, new IAppConfigSeeder[] { seeder });

        await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        seeder.LastInput.Should().NotBeNull();
        seeder.LastInput!.TargetDataverseUrl.Should().Be(DataverseUrl);
    }

    [Fact]
    public async Task SeederInput_CarriesInterStepStateRestrictedContentOwnerTeamId()
    {
        // #2300: H7c's restricted-content owner team reaches the policies seeder through the seeder input.
        var run = BuildRun();
        run.InterStepState.RestrictedContentOwnerTeamId = "11111111-aaaa-4aaa-8aaa-111111111111";
        var seeder = FakeSeeder.Ok(AppConfigSeedScopes.Policies);
        var handler = NewHandler(new FakeRepository(run, etag: "etag-1"), new IAppConfigSeeder[] { seeder });

        await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        seeder.LastInput!.RestrictedContentOwnerTeamId.Should().Be("11111111-aaaa-4aaa-8aaa-111111111111");
    }

    [Fact]
    public async Task SeederInput_CarriesEachInterStepStateInputToItsOwnField_NeverSwapped()
    {
        // #2429 (FR-39): H7c's customer configuration owner team reaches the field-mapping seeder through the seeder input. The two team
        // ids are distinct here, so a swap of the adjacent string inputs fails.
        var run = BuildRun();
        run.InterStepState.RestrictedContentOwnerTeamId = "11111111-aaaa-4aaa-8aaa-111111111111";
        run.InterStepState.CustomerConfigurationOwnerTeamId = "22222222-bbbb-4bbb-8bbb-222222222222";
        var seeder = FakeSeeder.Ok(AppConfigSeedScopes.FieldMapping);
        var handler = NewHandler(new FakeRepository(run, etag: "etag-1"), new IAppConfigSeeder[] { seeder });

        await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        seeder.LastInput!.CustomerConfigurationOwnerTeamId.Should().Be("22222222-bbbb-4bbb-8bbb-222222222222");
        seeder.LastInput.RestrictedContentOwnerTeamId.Should().Be("11111111-aaaa-4aaa-8aaa-111111111111");
        seeder.LastInput.TargetDataverseUrl.Should().Be(DataverseUrl);
    }

    [Fact]
    public async Task SeederInput_CarriesH2aEndpointAndH2bIndexNames_ToTheSearchIndexCatalogSeeder()
    {
        // #3515: the catalog rows name H2a's search endpoint, for indexes H2b verified; a stamp without them carries null (fail closed).
        var run = BuildRun();
        run.InterStepState.AiSearchEndpoint = "https://srch-acme.search.windows.net";
        run.InterStepState.AiSearchIndexNames = new List<string> { "spaarke-files-index", "spaarke-records-index" };
        var seeder = FakeSeeder.Ok(AppConfigSeedScopes.SearchIndexCatalog);
        var bare = FakeSeeder.Ok(AppConfigSeedScopes.SearchIndexCatalog);

        await NewHandler(new FakeRepository(run, etag: "etag-1"), new IAppConfigSeeder[] { seeder }).HandleAsync(BuildEnvelope(), CancellationToken.None);
        await NewHandler(new FakeRepository(BuildRun(), etag: "etag-1"), new IAppConfigSeeder[] { bare }).HandleAsync(BuildEnvelope(), CancellationToken.None);

        seeder.LastInput!.AiSearchEndpoint.Should().Be("https://srch-acme.search.windows.net");
        seeder.LastInput.AiSearchIndexNames.Should().Equal("spaarke-files-index", "spaarke-records-index");
        bare.LastInput!.AiSearchEndpoint.Should().BeNull();
        bare.LastInput.AiSearchIndexNames.Should().BeNull();
    }

    [Fact]
    public async Task SeederInput_WithoutAnH7cConfigurationTeam_CarriesNull_SoTheFieldMappingSeederFailsClosed()
    {
        var seeder = FakeSeeder.Ok(AppConfigSeedScopes.FieldMapping);
        var handler = NewHandler(new FakeRepository(BuildRun(), etag: "etag-1"), new IAppConfigSeeder[] { seeder });

        await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        seeder.LastInput!.CustomerConfigurationOwnerTeamId.Should().BeNull();
    }

    [Fact]
    public async Task SeederInput_WithoutAnH7cTeam_CarriesNull_SoTheSeederFailsClosed()
    {
        var seeder = FakeSeeder.Ok(AppConfigSeedScopes.Policies);
        var handler = NewHandler(new FakeRepository(BuildRun(), etag: "etag-1"), new IAppConfigSeeder[] { seeder });

        await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        seeder.LastInput!.RestrictedContentOwnerTeamId.Should().BeNull();
    }

    // ---------- Defensive: Run not found ----------

    [Fact]
    public async Task RunNotFound_ReturnsFailure_RunNotFound()
    {
        var repo = new FakeRepository(runOrNull: null);
        var handler = NewHandler(repo, Array.Empty<IAppConfigSeeder>());

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(AppConfigSeedRejectionCodes.RunNotFound);
    }

    // ---------- Defensive: HandlerId mismatch ----------

    [Fact]
    public async Task HandlerIdMismatch_Throws_InvalidOperationException()
    {
        var handler = NewHandler(
            new FakeRepository(BuildRun(), "etag-1"),
            Array.Empty<IAppConfigSeeder>());
        var wrongEnvelope = new HandlerEnvelope
        {
            HandlerId = "H12a", // Wrong — expected H12b.
            RunId = RunId,
            CustomerId = CustomerId,
            ParametersJson = "{}",
            EnqueuedAt = DateTimeOffset.UtcNow,
        };

        var act = async () => await handler.HandleAsync(wrongEnvelope, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*mismatched HandlerId*");
    }

    // ---------- Defensive: Manifest not found ----------

    [Fact]
    public async Task ManifestNotFound_ReturnsFailure_ManifestNotFound_NoCosmosRead()
    {
        var repo = new FakeRepository(BuildRun(), "etag-1");
        var handler = NewHandlerWithReader(repo, Array.Empty<IAppConfigSeeder>(),
            FakeSeedManifestReader.Missing("embedded resource 'seed manifest'"));

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(AppConfigSeedRejectionCodes.ManifestNotFound);
    }

    // ---------- Defensive: Optimistic-concurrency race on success write ----------

    [Fact]
    public async Task ConcurrentWriteConflict_OnSuccessWrite_ReturnsFailure_ConcurrentWriteConflict()
    {
        var run = BuildRun();
        var winningRun = BuildRun();
        winningRun.Status = RunStatus.Cancelled;
        var repo = new FakeRepository(run, etag: "etag-1")
        {
            NextReplaceResult = new ReplaceRunResult.Conflict(new ProvisioningRunReadResult(winningRun, "etag-2")),
        };
        var seeders = new IAppConfigSeeder[] { FakeSeeder.Ok(AppConfigSeedScopes.DataGrid) };
        var handler = NewHandler(repo, seeders);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(AppConfigSeedRejectionCodes.ConcurrentWriteConflict);
    }

    // ---------- Defensive: Seeder throws unexpected exception ----------

    [Fact]
    public async Task SeederThrows_ReturnsFailure_SeederInfrastructureError()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-1");
        var seeders = new IAppConfigSeeder[]
        {
            new FakeSeeder(AppConfigSeedScopes.DataGrid, () =>
                throw new InvalidOperationException("pwsh not on PATH")),
        };
        var handler = NewHandler(repo, seeders);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.RejectionCode.Should().Be(AppConfigSeedRejectionCodes.SeederInfrastructureError);
        failure.Diagnostic.Should().Contain("pwsh not on PATH");
    }

    // ---------- Deferred-only outcome is Success ----------

    [Fact]
    public async Task AllDeferredSeeders_ReturnsSuccess_NotFailure()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-1");
        var seeders = new IAppConfigSeeder[]
        {
            new FakeSeeder(AppConfigSeedScopes.FieldMapping, () => AppConfigSeederResult.Deferred("deferred")),
            new FakeSeeder(AppConfigSeedScopes.ChartDefinition, () => AppConfigSeederResult.Deferred("deferred")),
        };
        var handler = NewHandler(repo, seeders);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
    }

    // ---------- Mixed outcome: any Failed wins ----------

    [Fact]
    public async Task MixedOkDeferredFailed_FailedWins()
    {
        var run = BuildRun();
        var repo = new FakeRepository(run, etag: "etag-1");
        var seeders = new IAppConfigSeeder[]
        {
            FakeSeeder.Ok(AppConfigSeedScopes.DataGrid),
            new FakeSeeder(AppConfigSeedScopes.WorkspaceLayout, () => AppConfigSeederResult.Failed("script exited 1")),
            new FakeSeeder(AppConfigSeedScopes.FieldMapping, () => AppConfigSeederResult.Deferred("deferred")),
        };
        var handler = NewHandler(repo, seeders);

        var result = await handler.HandleAsync(BuildEnvelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>()
            .Which.RejectionCode.Should().Be(AppConfigSeedRejectionCodes.SeederFailed);
    }

    // ---------- HandlerId matches design constant ----------

    [Fact]
    public void HandlerId_MatchesDesignDocConstant()
    {
        var handler = NewHandler(
            new FakeRepository(BuildRun(), "etag-1"),
            Array.Empty<IAppConfigSeeder>());
        handler.HandlerId.Should().Be("H12b", "value MUST match design.md §4.1 handler-catalog verbatim.");
    }

    // -------------------------------------------------------------------------
    // Helpers + fakes
    // -------------------------------------------------------------------------

    private static H12bAppConfigSeedHandler NewHandler(
        IProvisioningRunRepository repository,
        IReadOnlyList<IAppConfigSeeder> seeders)
        => NewHandlerWithReader(repository, seeders, FakeSeedManifestReader.WithHash(_expectedManifestHash));

    private static H12bAppConfigSeedHandler NewHandlerWithReader(
        IProvisioningRunRepository repository,
        IReadOnlyList<IAppConfigSeeder> seeders,
        ISeedManifestReader manifestReader)
        => new(
            repository,
            seeders,
            manifestReader,
            NullLogger<H12bAppConfigSeedHandler>.Instance);

    /// <summary>The shared seed-manifest reader (H12a's), canned: a content hash, or NotFound.</summary>
    private sealed class FakeSeedManifestReader : ISeedManifestReader
    {
        private readonly SeedManifestReadResult _result;
        private FakeSeedManifestReader(SeedManifestReadResult result) => _result = result;
        public static FakeSeedManifestReader WithHash(string hash) => new(new SeedManifestReadResult.Success(hash, null));
        public static FakeSeedManifestReader Missing(string attempted) => new(new SeedManifestReadResult.NotFound(attempted));
        public Task<SeedManifestReadResult> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(_result);
    }

    private static ProvisioningRun BuildRun()
    {
        var run = new ProvisioningRun
        {
            RunId = RunId,
            CustomerId = CustomerId,
            EnvironmentId = "env-abc",
            TenancyModel = "SpaarkeOwned",
            Profile = "spaarke-hosted-model2",
            Status = RunStatus.Running,
            CurrentPhase = "H12b",
        };
        run.Parameters.NonSecret["tenantId"] = TenantId;       // intake value
        run.InterStepState.DataverseEnvUrl = DataverseUrl;      // H5's output (task 245a, G25)
        return run;
    }

    private static HandlerEnvelope BuildEnvelope() => new()
    {
        HandlerId = H12bAppConfigSeedHandler.HandlerIdentifier,
        RunId = RunId,
        CustomerId = CustomerId,
        ParametersJson = "{}",
        EnqueuedAt = DateTimeOffset.UtcNow,
    };

    // --- FakeRepository ---
    private sealed class FakeRepository : IProvisioningRunRepository
    {
        private readonly ProvisioningRun? _run;
        private readonly string _etag;

        public FakeRepository(ProvisioningRun run, string etag)
        {
            _run = run;
            _etag = etag;
        }

        public FakeRepository(ProvisioningRun? runOrNull)
        {
            _run = runOrNull;
            _etag = "etag-1";
        }

        public ProvisioningRun? LastWrittenRun { get; private set; }
        public int WriteCount { get; private set; }
        public ReplaceRunResult? NextReplaceResult { get; set; }

        public Task<ProvisioningRunReadResult?> ReadRunAsync(
            string customerId, string runId, CancellationToken cancellationToken)
        {
            if (_run is null) return Task.FromResult<ProvisioningRunReadResult?>(null);
            return Task.FromResult<ProvisioningRunReadResult?>(
                new ProvisioningRunReadResult(_run, _etag));
        }

        public Task<ProvisioningRunReadResult> CreateRunAsync(
            ProvisioningRun run, CancellationToken cancellationToken)
            => throw new NotSupportedException("H12b tests do not exercise CreateRun.");

        public Task<ReplaceRunResult> ReplaceRunAsync(
            ProvisioningRun run, string ifMatchEtag, CancellationToken cancellationToken)
        {
            WriteCount++;
            LastWrittenRun = run;
            if (NextReplaceResult is not null)
            {
                var configured = NextReplaceResult;
                NextReplaceResult = null;
                return Task.FromResult(configured);
            }
            return Task.FromResult<ReplaceRunResult>(new ReplaceRunResult.Success(run, "etag-next"));
        }
    }

    // --- FakeSeeder ---
    private sealed class FakeSeeder : IAppConfigSeeder
    {
        private readonly Func<AppConfigSeederResult> _resultProducer;

        public FakeSeeder(string scopeName, Func<AppConfigSeederResult> resultProducer)
        {
            ScopeName = scopeName;
            _resultProducer = resultProducer;
        }

        public string ScopeName { get; }
        public int CallCount { get; private set; }
        public AppConfigSeedInput? LastInput { get; private set; }

        public static FakeSeeder Ok(string scopeName)
            => new(scopeName, () => AppConfigSeederResult.Ok($"{scopeName} ok"));

        public Task<AppConfigSeederResult> SeedAsync(
            AppConfigSeedInput input, CancellationToken cancellationToken)
        {
            CallCount++;
            LastInput = input;
            return Task.FromResult(_resultProducer());
        }
    }
}
