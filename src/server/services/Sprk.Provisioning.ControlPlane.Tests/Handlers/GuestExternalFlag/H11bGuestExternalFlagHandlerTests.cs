// -----------------------------------------------------------------------------
// H11bGuestExternalFlagHandlerTests.cs
//
// P2 B (H11b) — the Model 1 guest external flag handler against in-memory fakes of its two seams (no Moq, ADR-038):
// classification (matching / mismatched domains, a missing internalemailaddress or UPN domain, not resolved, customer,
// other, an already-true value left untouched), every refusal of the script, the Graph 403 remedy, an H11 guest with no
// systemuser (manual gate, never skipped), the clean-pass record P2-C consumes, the Model 2 skip, and the re-run after a
// gate. Each refusal is a must-fire case; the clean pass is the must-not-fire control.
// -----------------------------------------------------------------------------

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Core.Models;
using Sprk.Provisioning.ControlPlane.Enqueue;
using Sprk.Provisioning.ControlPlane.Handlers;
using Sprk.Provisioning.ControlPlane.Handlers.GuestExternalFlag;
using Sprk.Provisioning.ControlPlane.Handlers.UserProvisioning;
using Sprk.Provisioning.ControlPlane.Models;
using Sprk.Provisioning.ControlPlane.Repositories;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers.GuestExternalFlag;

public sealed class H11bGuestExternalFlagHandlerTests
{
    private const string CustomerId = "acme";
    private const string RunId = "01j7q3zp-h11b-run";
    private const string StampTenant = "11111111-1111-4111-8111-111111111111";
    private const string SpaarkeTenant = "22222222-2222-4222-8222-222222222222";
    private const string EnvUrl = "https://spaarke-acme.crm.dynamics.com/";
    private static readonly Guid CustomerTenant = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");
    private static readonly Guid OtherTenant = Guid.Parse("eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee");
    private static readonly string CustomerTenants = $"[\"{CustomerTenant:D}\"]";

    // ------------------------------------------------------------------ classification

    [Fact]
    public async Task MatchingDomains_CustomerIsNeverWritten_OtherIsWrittenAndReadBack_CleanPass()
    {
        var staff = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com");
        var outsider = Guest(2, "bob@lawfirm.com", "bob_lawfirm.com#EXT#@spaarke.onmicrosoft.com");
        var (handler, repo, store, resolver) = Build(BuildRun(staff, outsider), staff, outsider);

        var result = await handler.HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        store.Writes.Should().Equal(outsider.SystemUserId);
        store.WrittenEtags.Should().Equal(outsider.ETag);
        store.Current(outsider.SystemUserId).IsExternal.Should().BeTrue();
        store.Current(staff.SystemUserId).IsExternal.Should().BeNull("a customer guest is never written");
        store.ReadBacks.Should().Contain(outsider.SystemUserId);
        resolver.Calls.Should().BeEquivalentTo("customer.com", "lawfirm.com");

        var run = repo.LastWrittenRun!;
        run.CompletedPhases.Should().ContainSingle(p => p.Phase == HandlerIds.H11b);
        run.InterStepState.ExternalFlagCleanPass.Should().BeTrue();
        GuestExternalFlagCleanPass.IsClean(run).Should().BeTrue();
        run.GateStates[GuestExternalFlagGates.ExternalFlag].Status.Should().Be(GateState.Verified);
        run.GateStates.Should().NotContainKey(GuestExternalFlagGates.GuestUnresolved);
    }

    [Fact]
    public async Task MismatchedDomains_AreUnresolved_NeverWritten_AndStopAtTheManualGate()
    {
        var staff = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com");
        var mismatched = Guest(2, "eve@customer.com", "eve_elsewhere.com#EXT#@spaarke.onmicrosoft.com");
        var (handler, repo, store, resolver) = Build(BuildRun(staff, mismatched), staff, mismatched);

        var result = await handler.HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>("a gate is not a failure");
        store.Writes.Should().BeEmpty();
        resolver.Calls.Should().Equal("customer.com");   // the mismatched guest's domain is never looked up
        var run = repo.LastWrittenRun!;
        run.Status.Should().Be(RunStatus.WaitingOnGate);
        run.CurrentPhase.Should().Be(HandlerIds.H11b);
        run.GateStates[GuestExternalFlagGates.GuestUnresolved].Status.Should().Be(GateState.Pending);
        run.GateStates[GuestExternalFlagGates.GuestUnresolved].VerifierHandler.Should().Be(HandlerIds.H11b);
        run.CompletedPhases.Should().NotContain(p => p.Phase == HandlerIds.H11b);
        run.InterStepState.ExternalFlagCleanPass.Should().BeFalse();
        GuestExternalFlagCleanPass.IsClean(run).Should().BeFalse();
        run.GateStates[GuestExternalFlagGates.GuestUnresolved].Evidence!.Value.GetRawText()
            .Should().Contain("different domains").And.NotContain("eve@", "diagnostics never carry an address (D15)");
    }

    [Theory]
    [InlineData(null, "eve_lawfirm.com#EXT#@spaarke.onmicrosoft.com", "internalemailaddress has no usable domain")]   // missing internalemail
    [InlineData("eve@lawfirm.com", "eve@lawfirm.com", "user principal name has no #EXT# address")]                   // missing UPN domain
    [InlineData("eve@lawfirm.com", "evelawfirm.com#EXT#@spaarke.onmicrosoft.com", "user principal name has no #EXT# address")]
    [InlineData(null, null, "no usable email address")]
    [InlineData("eve@lawfirm_com", "eve_lawfirm_com#EXT#@spaarke.onmicrosoft.com", "different domains")]           // '_' splits the UPN at the last one
    [InlineData("eve@-lawfirm.com", "eve_-lawfirm.com#EXT#@spaarke.onmicrosoft.com", "not a valid DNS name")]      // agree, but not a DNS name
    public async Task AMissingAddressOrDomain_IsUnresolved_NeverWritten(string? email, string? upn, string reason)
    {
        var staff = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com");
        var guest = Guest(2, email, upn);
        var (handler, repo, store, _) = Build(BuildRun(staff, guest), staff, guest);

        await handler.HandleAsync(Envelope(), CancellationToken.None);

        store.Writes.Should().BeEmpty();
        var run = repo.LastWrittenRun!;
        run.Status.Should().Be(RunStatus.WaitingOnGate);
        run.GateStates[GuestExternalFlagGates.GuestUnresolved].Evidence!.Value.GetRawText().Should().Contain(reason);
    }

    [Fact]
    public async Task ADomainThatDoesNotResolve_IsUnresolved_NeverWritten()
    {
        var staff = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com");
        var guest = Guest(2, "zed@unknown.example", "zed_unknown.example#EXT#@spaarke.onmicrosoft.com");
        var (handler, repo, store, resolver) = Build(BuildRun(staff, guest), staff, guest);
        resolver.Outcomes["unknown.example"] = new DomainTenantOutcome.NotResolved("lookup failed: 404 NotFound");

        await handler.HandleAsync(Envelope(), CancellationToken.None);

        store.Writes.Should().BeEmpty();
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.WaitingOnGate);
        repo.LastWrittenRun.GateStates[GuestExternalFlagGates.GuestUnresolved].Status.Should().Be(GateState.Pending);
    }

    [Fact]
    public async Task AnAlreadyTrueOutsider_IsLeftUntouched()
    {
        var staff = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com");
        var outsider = Guest(2, "bob@lawfirm.com", "bob_lawfirm.com#EXT#@spaarke.onmicrosoft.com", isExternal: true);
        var (handler, repo, store, _) = Build(BuildRun(staff, outsider), staff, outsider);

        await handler.HandleAsync(Envelope(), CancellationToken.None);

        store.Writes.Should().BeEmpty();
        repo.LastWrittenRun!.InterStepState.ExternalFlagCleanPass.Should().BeTrue();
    }

    [Fact]
    public async Task AStoredTrue_IsNeverCleared_OnACustomerGuest_NorOnAnUnresolvedGuest()
    {
        // A customer staffer flagged true is reported for a person (never cleared); an unresolved guest a person already set
        // true is kept (their decision) and does not hold the gate.
        var staff = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com", isExternal: true);
        var decided = Guest(2, "eve@customer.com", "eve_elsewhere.com#EXT#@spaarke.onmicrosoft.com", isExternal: true);
        var (handler, repo, store, _) = Build(BuildRun(staff, decided), staff, decided);

        await handler.HandleAsync(Envelope(), CancellationToken.None);

        store.Writes.Should().BeEmpty("H11b never writes false and never re-writes a true");
        store.Current(staff.SystemUserId).IsExternal.Should().BeTrue();
        store.Current(decided.SystemUserId).IsExternal.Should().BeTrue();
        var run = repo.LastWrittenRun!;
        run.CompletedPhases.Should().ContainSingle(p => p.Phase == HandlerIds.H11b);
        var evidence = run.GateStates[GuestExternalFlagGates.ExternalFlag].Evidence!.Value.GetRawText();
        evidence.Should().Contain("\"customerFlaggedExternal\":1").And.Contain(nameof(GuestAction.KeptUnresolvedAlreadyExternal));
    }

    // ------------------------------------------------------------------ H11's own list

    [Fact]
    public async Task AnH11GuestWithNoSystemUser_StopsAtTheNamedGate_NeverSkipped()
    {
        var staff = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com");
        var run = BuildRun(staff);
        run.InterStepState.ProvisionedUsers!.Add(new ProvisionedUserRecord(
            "99999999-9999-4999-8999-999999999999", "ghost@customer.com", UserProvisioningIntake.B2BGuest));
        var (handler, repo, store, _) = Build(run, staff);

        var result = await handler.HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        store.FindCalls.Should().Equal(Guid.Parse("99999999-9999-4999-8999-999999999999"));
        var written = repo.LastWrittenRun!;
        written.Status.Should().Be(RunStatus.WaitingOnGate);
        written.GateStates[GuestExternalFlagGates.GuestSystemUserMissing].Status.Should().Be(GateState.Pending);
        written.GateStates[GuestExternalFlagGates.GuestSystemUserMissing].VerifierHandler.Should().Be(HandlerIds.H11b);
        written.InterStepState.ExternalFlagCleanPass.Should().BeFalse();
        GuestExternalFlagCleanPass.IsClean(written).Should().BeFalse();
    }

    [Fact]
    public async Task AnH11GuestOutsideTheExtRows_IsStillClassified_FromItsRecordedSystemUser()
    {
        // H11 recorded a systemuser whose domainname carries no #EXT# (so the list misses it): read by id, classified,
        // and — with no UPN domain — unresolved, never skipped.
        var staff = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com");
        var odd = Guest(2, "kim@lawfirm.com", "kim@lawfirm.com");
        var (handler, repo, store, _) = Build(BuildRun(staff, odd), staff);
        store.Unlisted[odd.SystemUserId] = odd;

        await handler.HandleAsync(Envelope(), CancellationToken.None);

        store.GetCalls.Should().Contain(odd.SystemUserId);
        repo.LastWrittenRun!.GateStates[GuestExternalFlagGates.GuestUnresolved].Status.Should().Be(GateState.Pending);
    }

    [Fact]
    public async Task AGateRerun_AfterAPersonActed_CompletesClean_AndVerifiesTheGate()
    {
        var staff = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com");
        var mismatched = Guest(2, "eve@customer.com", "eve_elsewhere.com#EXT#@spaarke.onmicrosoft.com");
        var (handler, repo, store, _) = Build(BuildRun(staff, mismatched), staff, mismatched);
        await handler.HandleAsync(Envelope(), CancellationToken.None);
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.WaitingOnGate);

        store.SetByPerson(mismatched.SystemUserId, true);   // the person's decision: an outsider
        await handler.HandleAsync(Envelope(), CancellationToken.None);

        var run = repo.LastWrittenRun!;
        run.Status.Should().Be(RunStatus.Running);
        run.GateStates[GuestExternalFlagGates.GuestUnresolved].Status.Should().Be(GateState.Verified);
        run.InterStepState.ExternalFlagCleanPass.Should().BeTrue();
        GuestExternalFlagCleanPass.IsClean(run).Should().BeTrue();
    }

    // ------------------------------------------------------------------ refusals (must fire; nothing read or written)

    [Theory]
    [InlineData(null, GuestExternalFlagRejectionCodes.CustomerTenantsEmpty)]
    [InlineData("", GuestExternalFlagRejectionCodes.CustomerTenantsEmpty)]
    [InlineData("[]", GuestExternalFlagRejectionCodes.CustomerTenantsEmpty)]
    [InlineData("[\"00000000-0000-0000-0000-000000000000\"]", GuestExternalFlagRejectionCodes.CustomerTenantsEmptyGuid)]
    [InlineData("[\"cccccccc-cccc-4ccc-8ccc-cccccccccccc\",\"00000000-0000-0000-0000-000000000000\"]", GuestExternalFlagRejectionCodes.CustomerTenantsEmptyGuid)]
    [InlineData("not json", GuestExternalFlagRejectionCodes.CustomerTenantsInvalid)]
    [InlineData("[\"not-a-guid\"]", GuestExternalFlagRejectionCodes.CustomerTenantsInvalid)]
    [InlineData("{\"a\":1}", GuestExternalFlagRejectionCodes.CustomerTenantsInvalid)]
    [InlineData("[\"" + StampTenant + "\"]", GuestExternalFlagRejectionCodes.CustomerTenantsStampDirectory)]
    [InlineData("[\"cccccccc-cccc-4ccc-8ccc-cccccccccccc\",\"" + SpaarkeTenant + "\"]", GuestExternalFlagRejectionCodes.CustomerTenantsStampDirectory)]
    public async Task ACustomerDirectoryListTheScriptRefuses_IsRefused_BeforeAnyRead(string? value, string code)
    {
        var outsider = Guest(2, "bob@lawfirm.com", "bob_lawfirm.com#EXT#@spaarke.onmicrosoft.com");
        var run = BuildRun(outsider);
        if (value is null)
        {
            run.Parameters.NonSecret.Remove(IntakeParameterCatalog.CustomerWorkforceTenantIds);
        }
        else
        {
            run.Parameters.NonSecret[IntakeParameterCatalog.CustomerWorkforceTenantIds] = value;
        }
        var (handler, repo, store, resolver) = Build(run, outsider);

        var result = await handler.HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(code);
        store.ListCalls.Should().Be(0);
        store.Writes.Should().BeEmpty();
        resolver.Calls.Should().BeEmpty();
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Failed);
        repo.LastWrittenRun.GateStates.Should().ContainKey($"h11b-{code}");
        repo.LastWrittenRun.InterStepState.ExternalFlagCleanPass.Should().BeFalse();
    }

    [Fact]
    public async Task GuestsToFlag_WithNoCustomerMatch_AreRefused_NothingWritten()
    {
        var outsider = Guest(2, "bob@lawfirm.com", "bob_lawfirm.com#EXT#@spaarke.onmicrosoft.com");
        var (handler, repo, store, _) = Build(BuildRun(outsider), outsider);

        var result = await handler.HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(GuestExternalFlagRejectionCodes.NoCustomerMatch);
        store.Writes.Should().BeEmpty();
        GuestExternalFlagCleanPass.IsClean(repo.LastWrittenRun!).Should().BeFalse();
    }

    [Fact]
    public async Task NoCustomerMatch_WithNothingToWrite_IsNotRefused()
    {
        // The script refuses only when it has guests to set (nothing to write = nothing to protect).
        var outsider = Guest(2, "bob@lawfirm.com", "bob_lawfirm.com#EXT#@spaarke.onmicrosoft.com", isExternal: true);
        var (handler, repo, _, _) = Build(BuildRun(outsider), outsider);

        var result = await handler.HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        repo.LastWrittenRun!.InterStepState.ExternalFlagCleanPass.Should().BeTrue();
    }

    [Fact]
    public async Task Graph403_FailsClosed_WithARemedyNamingTheMissingRoleAndTheOwner()
    {
        var staff = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com");
        var outsider = Guest(2, "bob@lawfirm.com", "bob_lawfirm.com#EXT#@spaarke.onmicrosoft.com");
        var (handler, repo, store, resolver) = Build(BuildRun(staff, outsider), staff, outsider);
        resolver.Outcomes["customer.com"] = new DomainTenantOutcome.Forbidden("403 Forbidden");

        var result = await handler.HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(GuestExternalFlagRejectionCodes.GraphPermissionMissing);
        failure.Diagnostic.Should().Contain("CrossTenantInformation.ReadBasic.All").And.Contain("owner grants it");
        store.Writes.Should().BeEmpty();
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Failed);
    }

    [Fact]
    public async Task AFailedGuestListRead_FailsClosed_NeverTreatedAsNoGuests()
    {
        var staff = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com");
        var (handler, repo, store, _) = Build(BuildRun(staff), staff);
        store.ListFailure = "500 Internal Server Error";

        var result = await handler.HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(GuestExternalFlagRejectionCodes.DataverseReadFailed);
        GuestExternalFlagCleanPass.IsClean(repo.LastWrittenRun!).Should().BeFalse();
    }

    [Fact]
    public async Task AWriteConflict_AndAReadBackMismatch_FailClosed()
    {
        var staff = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com");
        var outsider = Guest(2, "bob@lawfirm.com", "bob_lawfirm.com#EXT#@spaarke.onmicrosoft.com");

        var (conflictHandler, _, conflictStore, _) = Build(BuildRun(staff, outsider), staff, outsider);
        conflictStore.WriteOutcome = new ExternalFlagWriteOutcome.PreconditionFailed("412");
        (await conflictHandler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Failure>()
            .Which.RejectionCode.Should().Be(GuestExternalFlagRejectionCodes.WriteConflict);

        var (mismatchHandler, mismatchRepo, mismatchStore, _) = Build(BuildRun(staff, outsider), staff, outsider);
        mismatchStore.IgnoreWrites = true;   // the PATCH "succeeds" but the row does not read back true
        (await mismatchHandler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Failure>()
            .Which.RejectionCode.Should().Be(GuestExternalFlagRejectionCodes.ReadBackMismatch);
        GuestExternalFlagCleanPass.IsClean(mismatchRepo.LastWrittenRun!).Should().BeFalse();
    }

    // ------------------------------------------------------------------ model, idempotency, clean-pass helper

    [Fact]
    public async Task Model2_IsSkippedWithAReason_NotClean_NothingReadOrWritten()
    {
        var outsider = Guest(2, "bob@lawfirm.com", "bob_lawfirm.com#EXT#@spaarke.onmicrosoft.com");
        var run = BuildRun(outsider);
        run.TenancyModel = "Model2";
        var (handler, repo, store, resolver) = Build(run, outsider);

        var result = await handler.HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        store.ListCalls.Should().Be(0);
        resolver.Calls.Should().BeEmpty();
        var written = repo.LastWrittenRun!;
        written.CompletedPhases.Should().ContainSingle(p => p.Phase == HandlerIds.H11b);
        written.InterStepState.ExternalFlagCleanPass.Should().BeFalse();
        GuestExternalFlagCleanPass.IsClean(written).Should().BeFalse();
        written.GateStates[GuestExternalFlagGates.ExternalFlag].Evidence!.Value.GetRawText().Should().Contain("Model 2");
    }

    [Fact]
    public async Task AnUnknownTenancyModel_IsRefused()
    {
        var run = BuildRun();
        run.TenancyModel = "model1";
        var (handler, _, store, _) = Build(run);

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Failure>()
            .Which.RejectionCode.Should().Be(GuestExternalFlagRejectionCodes.InvalidTenancyModel);
        store.ListCalls.Should().Be(0);
    }

    [Fact]
    public async Task MissingH11GuestList_IsRefused()
    {
        var run = BuildRun();
        run.InterStepState.ProvisionedUsers = null;
        var (handler, _, store, _) = Build(run);

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Failure>()
            .Which.RejectionCode.Should().Be(GuestExternalFlagRejectionCodes.MissingUpstreamState);
        store.ListCalls.Should().Be(0);
    }

    [Fact]
    public async Task ACompletedPhase_IsAnIdempotentNoOp()
    {
        var run = BuildRun();
        run.CompletedPhases.Add(new CompletedPhase
        {
            Phase = HandlerIds.H11b,
            IdempotencyKey = H11bGuestExternalFlagHandler.BuildIdempotencyKey(CustomerId),
            StartedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow,
            JobId = RunId,
        });
        var (handler, repo, store, _) = Build(run);

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();
        store.ListCalls.Should().Be(0);
        repo.LastWrittenRun.Should().BeNull();
    }

    [Fact]
    public void IsClean_RequiresBothTheCompletedPhaseAndTheRecordedTrue()
    {
        var run = BuildRun();
        GuestExternalFlagCleanPass.IsClean(run).Should().BeFalse("H11b has not run");
        run.InterStepState.ExternalFlagCleanPass = true;
        GuestExternalFlagCleanPass.IsClean(run).Should().BeFalse("a recorded true without the completed phase is not a pass");
        run.CompletedPhases.Add(new CompletedPhase { Phase = HandlerIds.H11b, IdempotencyKey = "k", JobId = RunId });
        GuestExternalFlagCleanPass.IsClean(run).Should().BeTrue();
        run.InterStepState.ExternalFlagCleanPass = false;
        GuestExternalFlagCleanPass.IsClean(run).Should().BeFalse();
    }

    // ------------------------------------------------------------------ helpers

    private static int _next;

    private static GuestSystemUser Guest(int n, string? email, string? upn, bool? isExternal = null)
    {
        var suffix = $"{n:D12}";
        _ = Interlocked.Increment(ref _next);
        return new GuestSystemUser(
            Guid.Parse($"aaaaaaaa-0000-4000-8000-{suffix}"),
            Guid.Parse($"bbbbbbbb-0000-4000-8000-{suffix}"),
            upn, email, isExternal, IsDisabled: false, ETag: $"W/\"{n}00\"");
    }

    private static ProvisioningRun BuildRun(params GuestSystemUser[] h11Guests)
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
        run.Parameters.NonSecret[H11bGuestExternalFlagHandler.TenantIdParameterKey] = StampTenant;
        run.Parameters.NonSecret[IntakeParameterCatalog.CustomerWorkforceTenantIds] = CustomerTenants;
        run.InterStepState.DataverseEnvUrl = EnvUrl;
        run.InterStepState.ProvisionedUsers = h11Guests
            .Select(g => new ProvisionedUserRecord(g.AzureObjectId!.Value.ToString("D"), "x@example.com",
                UserProvisioningIntake.B2BGuest, g.SystemUserId.ToString("D")))
            .ToList();
        return run;
    }

    private static HandlerEnvelope Envelope() => new()
    {
        HandlerId = HandlerIds.H11b,
        RunId = RunId,
        CustomerId = CustomerId,
        ParametersJson = "{}",
        EnqueuedAt = DateTimeOffset.UtcNow,
    };

    private static (H11bGuestExternalFlagHandler Handler, FakeRepository Repo, FakeStore Store, FakeResolver Resolver) Build(
        ProvisioningRun run, params GuestSystemUser[] listed)
    {
        var repo = new FakeRepository(run, "etag-1");
        var store = new FakeStore(listed);
        var resolver = new FakeResolver();
        resolver.Outcomes["customer.com"] = new DomainTenantOutcome.Resolved(CustomerTenant);
        resolver.Outcomes["lawfirm.com"] = new DomainTenantOutcome.Resolved(OtherTenant);
        resolver.Outcomes["elsewhere.com"] = new DomainTenantOutcome.Resolved(OtherTenant);
        var handler = new H11bGuestExternalFlagHandler(repo, store, resolver,
            Options.Create(new ReservedTenantsOptions { SpaarkeTenantId = SpaarkeTenant, CiamTenantIds = ["33333333-3333-4333-8333-333333333333"] }),
            TimeProvider.System, NullLogger<H11bGuestExternalFlagHandler>.Instance);
        return (handler, repo, store, resolver);
    }

    private sealed class FakeRepository(ProvisioningRun run, string etag) : IProvisioningRunRepository
    {
        private ProvisioningRun _run = run;
        private string _etag = etag;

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

    private sealed class FakeStore : IGuestSystemUserStore
    {
        private readonly Dictionary<Guid, GuestSystemUser> _listed;

        public FakeStore(IEnumerable<GuestSystemUser> listed) => _listed = listed.ToDictionary(u => u.SystemUserId);

        /// <summary>Rows readable by id or object id but not returned by the #EXT# list.</summary>
        public Dictionary<Guid, GuestSystemUser> Unlisted { get; } = [];

        public string? ListFailure { get; set; }
        public ExternalFlagWriteOutcome? WriteOutcome { get; set; }
        public bool IgnoreWrites { get; set; }
        public int ListCalls { get; private set; }
        public List<Guid> Writes { get; } = [];
        public List<string> WrittenEtags { get; } = [];
        public List<Guid> ReadBacks { get; } = [];
        public List<Guid> GetCalls { get; } = [];
        public List<Guid> FindCalls { get; } = [];

        public GuestSystemUser Current(Guid id) => _listed.TryGetValue(id, out var u) ? u : Unlisted[id];

        public void SetByPerson(Guid id, bool value)
            => _listed[id] = _listed[id] with { IsExternal = value, ETag = _listed[id].ETag + "-p" };

        public Task<GuestSystemUserListOutcome> ListGuestSystemUsersAsync(string environmentUrl, string tenantId, CancellationToken ct)
        {
            ListCalls++;
            return Task.FromResult<GuestSystemUserListOutcome>(ListFailure is { } f
                ? new GuestSystemUserListOutcome.Failure(f)
                : new GuestSystemUserListOutcome.Listed(_listed.Values.ToList()));
        }

        public Task<GuestSystemUserLookupOutcome> GetAsync(string environmentUrl, string tenantId, Guid systemUserId, CancellationToken ct)
        {
            GetCalls.Add(systemUserId);
            if (Writes.Contains(systemUserId))
            {
                ReadBacks.Add(systemUserId);
            }
            return Task.FromResult<GuestSystemUserLookupOutcome>(
                _listed.TryGetValue(systemUserId, out var u) || Unlisted.TryGetValue(systemUserId, out u)
                    ? new GuestSystemUserLookupOutcome.Found(u)
                    : new GuestSystemUserLookupOutcome.NotFound());
        }

        public Task<GuestSystemUserLookupOutcome> FindByAzureObjectIdAsync(string environmentUrl, string tenantId, Guid azureObjectId, CancellationToken ct)
        {
            FindCalls.Add(azureObjectId);
            var match = _listed.Values.Concat(Unlisted.Values).Where(u => u.AzureObjectId == azureObjectId).ToList();
            return Task.FromResult<GuestSystemUserLookupOutcome>(match.Count == 1
                ? new GuestSystemUserLookupOutcome.Found(match[0])
                : new GuestSystemUserLookupOutcome.NotFound());
        }

        public Task<ExternalFlagWriteOutcome> SetExternalAsync(string environmentUrl, string tenantId, Guid systemUserId, string etag, CancellationToken ct)
        {
            if (WriteOutcome is { } forced)
            {
                return Task.FromResult(forced);
            }
            var current = Current(systemUserId);
            if (current.ETag != etag)
            {
                return Task.FromResult<ExternalFlagWriteOutcome>(new ExternalFlagWriteOutcome.PreconditionFailed("etag"));
            }
            Writes.Add(systemUserId);
            WrittenEtags.Add(etag);
            if (!IgnoreWrites)
            {
                _listed[systemUserId] = current with { IsExternal = true, ETag = etag + "-w" };
            }
            return Task.FromResult<ExternalFlagWriteOutcome>(new ExternalFlagWriteOutcome.Written());
        }
    }

    private sealed class FakeResolver : IDomainTenantResolver
    {
        public Dictionary<string, DomainTenantOutcome> Outcomes { get; } = new(StringComparer.Ordinal);
        public List<string> Calls { get; } = [];

        public Task<DomainTenantOutcome> ResolveAsync(string domain, string tenantId, CancellationToken ct)
        {
            Calls.Add(domain);
            tenantId.Should().Be(StampTenant, "H11b signs in to the stamp's directory");
            return Task.FromResult(Outcomes.TryGetValue(domain, out var o) ? o : new DomainTenantOutcome.NotResolved("unknown"));
        }
    }
}
