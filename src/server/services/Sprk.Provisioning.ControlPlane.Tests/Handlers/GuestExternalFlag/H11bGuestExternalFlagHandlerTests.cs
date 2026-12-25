// -----------------------------------------------------------------------------
// H11bGuestExternalFlagHandlerTests.cs
//
// P2 B (H11b) — the Model 1 guest external flag handler against in-memory fakes of its two seams (no Moq, ADR-038):
// classification (matching / mismatched domains, a missing internalemailaddress or UPN domain, not resolved, customer,
// other, an already-true value left untouched), every refusal of the script, the Graph 403 remedy, an H11 guest with no
// systemuser (manual gate, never skipped), the clean-pass record P2-C consumes, the Model 2 skip, and the re-run after a
// gate. Each refusal is a must-fire case; the clean pass is the must-not-fire control.
//
// P2-C (the external-access switch write after a clean pass): fresh + secured → the three switches written on both slots
// and read back (must-not-fire control); an unsecured, unverifiable or unreadable marker lock → the field-security gate,
// no write, on the fresh AND the owner-go path; provisionedOn, a business record, or a discovery that cannot prove
// freshness → the owner-go gate, no write, whose re-check passes (still writing nothing) once the three switches are on —
// and §7.7 step 8 too when the run flagged a user (any pass); a failed probe read → a Resumable refusal, never a gate; a
// gate is Verified only by its own check; a customer staffer flagged true → its review gate; a Graph lookup with no answer
// → a Resumable refusal; intake customerStaffSystemUserIds → customer, never written; a not-clean pass and Model 2 → no switch
// call at all; a read-back mismatch or failure → refusal; a second run after success → no extra write. FakeSettings fails
// any write naming more than the three switches (the FlaggedOfficeEdit pin on every path).
// -----------------------------------------------------------------------------

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Core.Models;
using Sprk.Provisioning.ControlPlane.Enqueue;
using Sprk.Provisioning.ControlPlane.Handlers;
using Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;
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
    private const string SubscriptionId = "44444444-4444-4444-8444-444444444444";
    private const string ResourceGroup = "rg-spaarke-acme-prod";
    private const string AppService = "spaarke-bff-acme";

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
        resolver.Calls.Should().Equal("customer.com", "elsewhere.com");   // both domains are looked up, the tenant ids compared
        var run = repo.LastWrittenRun!;
        run.Status.Should().Be(RunStatus.WaitingOnGate);
        run.CurrentPhase.Should().Be(HandlerIds.H11b);
        run.GateStates[GuestExternalFlagGates.GuestUnresolved].Status.Should().Be(GateState.Pending);
        run.GateStates[GuestExternalFlagGates.GuestUnresolved].VerifierHandler.Should().Be(HandlerIds.H11b);
        run.CompletedPhases.Should().NotContain(p => p.Phase == HandlerIds.H11b);
        run.InterStepState.ExternalFlagCleanPass.Should().BeFalse();
        GuestExternalFlagCleanPass.IsClean(run).Should().BeFalse();
        run.GateStates[GuestExternalFlagGates.GuestUnresolved].Evidence!.Value.GetRawText()
            .Should().Contain("different directories").And.NotContain("eve@", "diagnostics never carry an address (D15)");
    }

    [Theory]
    [InlineData(null, "eve_lawfirm.com#EXT#@spaarke.onmicrosoft.com", "internalemailaddress has no usable domain")]   // missing internalemail
    [InlineData("eve@lawfirm.com", "eve@lawfirm.com", "user principal name has no #EXT# address")]                   // missing UPN domain
    [InlineData("eve@lawfirm.com", "evelawfirm.com#EXT#@spaarke.onmicrosoft.com", "user principal name has no #EXT# address")]
    [InlineData(null, null, "no usable email address")]
    [InlineData("eve@lawfirm_com", "eve_lawfirm_com#EXT#@spaarke.onmicrosoft.com", "internalemailaddress is not a valid DNS name")]   // '_' is not DNS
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
    public async Task AStoredTrue_OnAnUnresolvedGuest_IsKept_AndDoesNotHoldTheGate()
    {
        // An unresolved guest a person already set true is kept (their decision) and does not hold the gate (must-not-fire).
        var staff = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com");
        var decided = Guest(2, "eve@customer.com", "eve_elsewhere.com#EXT#@spaarke.onmicrosoft.com", isExternal: true);
        var (handler, repo, store, _) = Build(BuildRun(staff, decided), staff, decided);

        await handler.HandleAsync(Envelope(), CancellationToken.None);

        store.Writes.Should().BeEmpty("H11b never writes false and never re-writes a true");
        store.Current(decided.SystemUserId).IsExternal.Should().BeTrue();
        var run = repo.LastWrittenRun!;
        run.CompletedPhases.Should().ContainSingle(p => p.Phase == HandlerIds.H11b);
        run.GateStates.Should().NotContainKey(GuestExternalFlagGates.CustomerGuestFlaggedExternal);
        run.GateStates[GuestExternalFlagGates.ExternalFlag].Evidence!.Value.GetRawText()
            .Should().Contain(nameof(GuestAction.KeptUnresolvedAlreadyExternal)).And.Contain("\"customerFlaggedExternal\":0");
    }

    [Fact]
    public async Task ACustomerStafferFlaggedTrue_StopsAtTheReviewGate_NeverCleared_AndNoSwitchIsChecked()
    {
        var staff = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com", isExternal: true);
        var other = Guest(3, "cy@customer.com", "cy_customer.com#EXT#@spaarke.onmicrosoft.com");
        var (handler, repo, store, _, dataverse, settings) = BuildWithSwitches(BuildRun(staff, other), staff, other);

        var result = await handler.HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>("a gate is not a failure");
        store.Writes.Should().BeEmpty("H11b never clears a flag");
        store.Current(staff.SystemUserId).IsExternal.Should().BeTrue();
        settings.Writes.Should().BeEmpty();
        settings.Reads.Should().BeEmpty();
        dataverse.ProbeCalls.Should().Be(0, "the pass is not clean, so no switch step runs");
        var run = repo.LastWrittenRun!;
        run.Status.Should().Be(RunStatus.WaitingOnGate);
        run.CompletedPhases.Should().NotContain(p => p.Phase == HandlerIds.H11b);
        GuestExternalFlagCleanPass.IsClean(run).Should().BeFalse();
        var gate = run.GateStates[GuestExternalFlagGates.CustomerGuestFlaggedExternal];
        gate.Status.Should().Be(GateState.Pending);
        gate.VerifierHandler.Should().Be(HandlerIds.H11b);
        var evidence = gate.Evidence!.Value.GetRawText();
        evidence.Should().Contain(staff.SystemUserId.ToString("D")).And.NotContain("ada@", "ids only (D15)");
        gate.Evidence!.Value.GetProperty("remedy").GetString().Should().Be(GuestExternalFlagGates.CustomerFlaggedExternalRemedy);
        run.GateStates.Should().NotContainKey(GuestExternalFlagGates.GuestUnresolved);

        store.SetByPerson(staff.SystemUserId, false);   // the person set it back to No, then advanced the gate
        await handler.HandleAsync(Envelope(), CancellationToken.None);

        var rerun = repo.LastWrittenRun!;
        rerun.Status.Should().Be(RunStatus.Running);
        rerun.GateStates[GuestExternalFlagGates.CustomerGuestFlaggedExternal].Status.Should().Be(GateState.Verified);
        GuestExternalFlagCleanPass.IsClean(rerun).Should().BeTrue();
    }

    [Fact]
    public async Task TwoDomainsOfOneDirectory_ClassifyNormally_AsTheScriptComparesTenantIds()
    {
        var staff = Guest(1, "ada@customer.com", "ada_customer.co.uk#EXT#@spaarke.onmicrosoft.com");
        var outsider = Guest(2, "bob@lawfirm.com", "bob_lawfirm.co.uk#EXT#@spaarke.onmicrosoft.com");
        var (handler, repo, store, resolver) = Build(BuildRun(staff, outsider), staff, outsider);
        resolver.Outcomes["customer.co.uk"] = new DomainTenantOutcome.Resolved(CustomerTenant);
        resolver.Outcomes["lawfirm.co.uk"] = new DomainTenantOutcome.Resolved(OtherTenant);

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        resolver.Calls.Should().BeEquivalentTo("customer.com", "customer.co.uk", "lawfirm.com", "lawfirm.co.uk");
        store.Writes.Should().Equal(outsider.SystemUserId);
        store.Current(staff.SystemUserId).IsExternal.Should().BeNull("one customer directory reached from two domains");
        GuestExternalFlagCleanPass.IsClean(repo.LastWrittenRun!).Should().BeTrue();
    }

    [Fact]
    public async Task OneDomainResolvingAndTheOtherNot_IsUnresolved_NeverWritten()
    {
        var staff = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com");
        var guest = Guest(2, "bob@lawfirm.com", "bob_nowhere.example#EXT#@spaarke.onmicrosoft.com");
        var (handler, repo, store, _) = Build(BuildRun(staff, guest), staff, guest);

        await handler.HandleAsync(Envelope(), CancellationToken.None);

        store.Writes.Should().BeEmpty();
        repo.LastWrittenRun!.GateStates[GuestExternalFlagGates.GuestUnresolved].Status.Should().Be(GateState.Pending);
    }

    [Theory]
    [InlineData("K", "kontoso.com")]      // KELVIN SIGN lower-cases to 'k'
    [InlineData("İ", "industries.com")]   // LATIN CAPITAL I WITH DOT ABOVE lower-cases to 'i'
    public async Task ANonAsciiLookAlikeDomain_IsUnresolved_NeverClassedCustomer(string lookAlike, string customerDomain)
    {
        var staff = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com");
        var spoofed = lookAlike + customerDomain[1..];
        var eve = Guest(2, $"eve@{spoofed}", $"eve_{spoofed}#EXT#@spaarke.onmicrosoft.com");
        var (handler, repo, store, resolver) = Build(BuildRun(staff, eve), staff, eve);
        resolver.Outcomes[customerDomain] = new DomainTenantOutcome.Resolved(CustomerTenant);

        await handler.HandleAsync(Envelope(), CancellationToken.None);

        resolver.Calls.Should().NotContain(customerDomain, "a non-ASCII address is never lower-cased into a domain");
        store.Writes.Should().BeEmpty();
        var run = repo.LastWrittenRun!;
        run.GateStates[GuestExternalFlagGates.GuestUnresolved].Status.Should().Be(GateState.Pending);
        var row = run.GateStates[GuestExternalFlagGates.GuestUnresolved].Evidence!.Value.GetProperty("pass").GetProperty("rows")
            .EnumerateArray().Single(r => r.GetProperty("systemUserId").GetString() == eve.SystemUserId.ToString("D"));
        row.GetProperty("class").GetString().Should().Be(nameof(GuestClass.Unresolved));
        row.GetProperty("reason").GetString().Should().Contain("non-ASCII");
    }

    [Theory]
    [InlineData("429 TooManyRequests")]
    [InlineData("503 ServiceUnavailable")]
    [InlineData("the lookup timed out")]
    public async Task AGraphLookupWithNoAnswer_IsAResumableRefusal_NotUnresolved_NothingWritten(string detail)
    {
        var staff = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com");
        var outsider = Guest(2, "bob@lawfirm.com", "bob_lawfirm.com#EXT#@spaarke.onmicrosoft.com");
        var (handler, repo, store, resolver) = Build(BuildRun(outsider, staff), staff, outsider);
        resolver.Outcomes["lawfirm.com"] = new DomainTenantOutcome.Transient(detail);

        var result = await handler.HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(GuestExternalFlagRejectionCodes.GraphTransient);
        failure.Class.Should().Be(FailureClass.Resumable);
        store.Writes.Should().BeEmpty("every guest is classified before anything is written");
        var run = repo.LastWrittenRun!;
        run.Status.Should().Be(RunStatus.Failed);
        run.GateStates.Should().NotContainKey(GuestExternalFlagGates.GuestUnresolved);
    }

    // ------------------------------------------------------------------ intake customerStaffSystemUserIds

    [Fact]
    public async Task AListedCustomerStaffer_IsCustomer_NeverWrittenNorReviewed_AndAListedNonGuestIsReported()
    {
        var staff = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com");
        var listed = Guest(2, "kim@personal.example", "kim_personal.example#EXT#@spaarke.onmicrosoft.com");   // resolves nowhere
        var notAGuest = Guid.Parse("dddddddd-0000-4000-8000-000000000009");
        var run = BuildRun(staff, listed);
        run.Parameters.NonSecret[IntakeParameterCatalog.CustomerStaffSystemUserIds] =
            $"[\"{listed.SystemUserId:D}\",\"{notAGuest:D}\"]";
        var (handler, repo, store, resolver) = Build(run, staff, listed);

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        store.Writes.Should().BeEmpty();
        resolver.Calls.Should().NotContain("personal.example", "a listed staffer is never looked up");
        var written = repo.LastWrittenRun!;
        written.CompletedPhases.Should().ContainSingle(p => p.Phase == HandlerIds.H11b);
        written.GateStates.Should().NotContainKey(GuestExternalFlagGates.GuestUnresolved);
        var evidence = written.GateStates[GuestExternalFlagGates.ExternalFlag].Evidence!.Value;
        evidence.GetProperty("customerStaffListed").EnumerateArray().Select(e => e.GetString())
            .Should().Equal(listed.SystemUserId.ToString("D"));
        evidence.GetProperty("customerStaffIdsNotGuests").EnumerateArray().Select(e => e.GetString())
            .Should().Equal(notAGuest.ToString("D"));
        evidence.GetRawText().Should().Contain("confirmed customer staff");
    }

    [Fact]
    public async Task AListedCustomerStafferFlaggedTrue_StopsAtTheCustomerReviewGate()
    {
        var staff = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com");
        var listed = Guest(2, "kim@personal.example", "kim_personal.example#EXT#@spaarke.onmicrosoft.com", isExternal: true);
        var run = BuildRun(staff, listed);
        run.Parameters.NonSecret[IntakeParameterCatalog.CustomerStaffSystemUserIds] = $"[\"{listed.SystemUserId:D}\"]";
        var (handler, repo, store, _) = Build(run, staff, listed);

        await handler.HandleAsync(Envelope(), CancellationToken.None);

        store.Writes.Should().BeEmpty();
        repo.LastWrittenRun!.GateStates[GuestExternalFlagGates.CustomerGuestFlaggedExternal].Status.Should().Be(GateState.Pending);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("not json")]
    [InlineData("[\"00000000-0000-0000-0000-000000000000\"]")]
    public async Task AMalformedCustomerStaffList_IsRefused_BeforeAnyRead(string value)
    {
        var staff = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com");
        var run = BuildRun(staff);
        run.Parameters.NonSecret[IntakeParameterCatalog.CustomerStaffSystemUserIds] = value;
        var (handler, _, store, resolver) = Build(run, staff);

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Failure>()
            .Which.RejectionCode.Should().Be(GuestExternalFlagRejectionCodes.CustomerStaffIdsInvalid);
        store.ListCalls.Should().Be(0);
        resolver.Calls.Should().BeEmpty();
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
    public async Task AListedStaffer_DoesNotSatisfyTheCustomerMatchGuard_AWrongDirectoryListIsRefused_NothingWritten()
    {
        // customerWorkforceTenantIds is a valid GUID but the wrong directory: the real customer staffer (ada) resolves to a
        // directory that is not listed, so she would be flagged. Only the listed staffer (kim) is "customer" — by a
        // person's word, not by resolution — and must not let the guard pass.
        var ada = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com");
        var kim = Guest(2, "kim@personal.example", "kim_personal.example#EXT#@spaarke.onmicrosoft.com");
        var bob = Guest(3, "bob@lawfirm.com", "bob_lawfirm.com#EXT#@spaarke.onmicrosoft.com");
        var run = BuildRun(ada, kim, bob);
        run.Parameters.NonSecret[IntakeParameterCatalog.CustomerWorkforceTenantIds] = "[\"dddddddd-dddd-4ddd-8ddd-dddddddddddd\"]";
        run.Parameters.NonSecret[IntakeParameterCatalog.CustomerStaffSystemUserIds] = $"[\"{kim.SystemUserId:D}\"]";
        var (handler, repo, store, _) = Build(run, ada, kim, bob);

        var result = await handler.HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(GuestExternalFlagRejectionCodes.NoCustomerMatch);
        store.Writes.Should().BeEmpty();
        store.Current(ada.SystemUserId).IsExternal.Should().BeNull("a real customer staffer is never flagged on a wrong list");
        repo.LastWrittenRun!.InterStepState.ExternalFlagWrittenSystemUserIds.Should().BeNull("nothing is recorded either");
    }

    [Fact]
    public async Task AListedStaffer_WithTheRightDirectoryList_StillFlagsOnlyTheOutsider()
    {
        var ada = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com");
        var kim = Guest(2, "kim@personal.example", "kim_personal.example#EXT#@spaarke.onmicrosoft.com");
        var bob = Guest(3, "bob@lawfirm.com", "bob_lawfirm.com#EXT#@spaarke.onmicrosoft.com");
        var run = BuildRun(ada, kim, bob);
        run.Parameters.NonSecret[IntakeParameterCatalog.CustomerStaffSystemUserIds] = $"[\"{kim.SystemUserId:D}\"]";
        var (handler, repo, store, _) = Build(run, ada, kim, bob);

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        store.Writes.Should().Equal(bob.SystemUserId);
        GuestExternalFlagCleanPass.IsClean(repo.LastWrittenRun!).Should().BeTrue();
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

    // ------------------------------------------------------------------ P2-C: the external-access switch write

    private static readonly GuestSystemUser SwitchStaff = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com");
    private static readonly GuestSystemUser SwitchOutsider = Guest(2, "bob@lawfirm.com", "bob_lawfirm.com#EXT#@spaarke.onmicrosoft.com");

    private static (H11bGuestExternalFlagHandler Handler, FakeRepository Repo, FakeSwitchDataverse Dataverse, FakeSettings Settings) CleanPass(
        Action<ProvisioningRun>? arrange = null)
    {
        var run = BuildRun(SwitchStaff, SwitchOutsider);
        arrange?.Invoke(run);
        var (handler, repo, _, _, dataverse, settings) = BuildWithSwitches(run, SwitchStaff, SwitchOutsider);
        return (handler, repo, dataverse, settings);
    }

    private static string Evidence(ProvisioningRun run, string gateId) => run.GateStates[gateId].Evidence!.Value.GetRawText();

    [Fact]
    public async Task FreshAndSecured_WritesExactlyTheThreeSwitches_OnBothSlots_ReadsThemBack_AndCompletesClean()
    {
        var (handler, repo, dataverse, settings) = CleanPass();

        var result = await handler.HandleAsync(Envelope(), CancellationToken.None);

        result.Should().BeOfType<HandlerResult.Success>();
        settings.Writes.Should().ContainSingle();
        settings.SlotsWritten.Should().Equal("production", "staging");
        foreach (var slot in settings.Slots.Values)
        {
            slot.Keys.Should().BeEquivalentTo(ExternalAccessSwitches.WrittenByL2);
            slot.Values.Should().OnlyContain(v => v == "true");
        }
        settings.Reads.Should().ContainSingle("the write is read back").Which.Names.Should().BeEquivalentTo(ExternalAccessSwitches.WrittenByL2);
        dataverse.ProbeCalls.Should().Be(2, "the outsider is flagged in this pass, so freshness is probed again before the switch write");
        dataverse.FieldSecurityCalls.Should().Be(1);

        var run = repo.LastWrittenRun!;
        run.Status.Should().Be(RunStatus.Running);
        GuestExternalFlagCleanPass.IsClean(run).Should().BeTrue();
        run.GateStates[GuestExternalFlagGates.ExternalAccessSwitchesState].Status.Should().Be(GateState.Verified);
        var evidence = Evidence(run, GuestExternalFlagGates.ExternalAccessSwitchesState);
        evidence.Should().Contain("written").And.Contain(ExternalAccessSwitches.FlaggedUserPlacementWrites);
        evidence.Should().NotContain(ExternalAccessSwitches.FlaggedOfficeEditNeverWritten);
        run.GateStates.Should().NotContainKey(GuestExternalFlagGates.SwitchesOwnerGo);
        run.GateStates.Should().NotContainKey(GuestExternalFlagGates.AccessMarkerFieldSecurity);
    }

    [Fact]
    public async Task AnUnsecuredMarkerColumn_StopsAtTheFieldSecurityGate_NothingWritten()
    {
        var (handler, repo, dataverse, settings) = CleanPass();
        dataverse.FieldSecurity = new AccessMarkerFieldSecurityReadOutcome.Read(ExternalAccessSwitches.ScriptAccessMarkerPairs
            .Select(p => new AccessMarkerColumnState(p.Table, p.Column, IsSecured: p != ("sprk_communication", "sprk_isinternalonly")))
            .ToList());

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        settings.Writes.Should().BeEmpty("no switch is written while a marker column is not field-secured");
        var run = repo.LastWrittenRun!;
        run.Status.Should().Be(RunStatus.WaitingOnGate);
        run.CompletedPhases.Should().NotContain(p => p.Phase == HandlerIds.H11b);
        GuestExternalFlagCleanPass.IsClean(run).Should().BeFalse();
        run.GateStates[GuestExternalFlagGates.AccessMarkerFieldSecurity].Status.Should().Be(GateState.Pending);
        run.GateStates[GuestExternalFlagGates.AccessMarkerFieldSecurity].VerifierHandler.Should().Be(HandlerIds.H11b);
        var evidence = Evidence(run, GuestExternalFlagGates.AccessMarkerFieldSecurity);
        evidence.Should().Contain("sprk_communication.sprk_isinternalonly").And.Contain("unsecured");
        evidence.Should().Contain("Set-AccessMarkerFieldSecurity.ps1 -Apply").And.Contain("-Verify").And.Contain("step 5");
    }

    [Fact]
    public async Task AnUnreadableFieldSecurityState_StopsAtTheFieldSecurityGate_NothingWritten()
    {
        var (handler, repo, dataverse, settings) = CleanPass();
        dataverse.FieldSecurity = new AccessMarkerFieldSecurityReadOutcome.Failure("403 Forbidden");

        await handler.HandleAsync(Envelope(), CancellationToken.None);

        settings.Writes.Should().BeEmpty();
        var run = repo.LastWrittenRun!;
        run.Status.Should().Be(RunStatus.WaitingOnGate);
        run.GateStates[GuestExternalFlagGates.AccessMarkerFieldSecurity].Status.Should().Be(GateState.Pending);
        Evidence(run, GuestExternalFlagGates.AccessMarkerFieldSecurity).Should().Contain("unverifiable").And.Contain("403");
    }

    [Fact]
    public async Task AMarkerColumnTheScriptLocks_MissingFromTheMetadata_IsUnverifiable_NothingWritten()
    {
        var (handler, repo, dataverse, settings) = CleanPass();
        dataverse.FieldSecurity = new AccessMarkerFieldSecurityReadOutcome.Read(ExternalAccessSwitches.ScriptAccessMarkerPairs
            .Where(p => p.Table != "sprk_communicationthread")
            .Select(p => new AccessMarkerColumnState(p.Table, p.Column, true)).ToList());

        await handler.HandleAsync(Envelope(), CancellationToken.None);

        settings.Writes.Should().BeEmpty();
        repo.LastWrittenRun!.GateStates[GuestExternalFlagGates.AccessMarkerFieldSecurity].Status.Should().Be(GateState.Pending);
    }

    [Fact]
    public async Task TheFieldSecurityGate_AfterAPersonRanTheScript_WritesTheSwitches_AndVerifiesTheGate()
    {
        var (handler, repo, dataverse, settings) = CleanPass();
        var secured = dataverse.FieldSecurity;
        dataverse.FieldSecurity = new AccessMarkerFieldSecurityReadOutcome.Failure("timed out");
        await handler.HandleAsync(Envelope(), CancellationToken.None);
        settings.Writes.Should().BeEmpty();

        dataverse.FieldSecurity = secured;   // the person ran -Apply then -Verify, then advanced the gate
        await handler.HandleAsync(Envelope(), CancellationToken.None);

        settings.Writes.Should().ContainSingle();
        var run = repo.LastWrittenRun!;
        run.Status.Should().Be(RunStatus.Running);
        run.GateStates[GuestExternalFlagGates.AccessMarkerFieldSecurity].Status.Should().Be(GateState.Verified);
        GuestExternalFlagCleanPass.IsClean(run).Should().BeTrue();
    }

    [Fact]
    public async Task ProvisionedOnPresent_IsNotFresh_ChecksFieldSecurity_ThenStopsAtTheOwnerGoGate_NothingWritten()
    {
        var (handler, repo, dataverse, settings) = CleanPass(run =>
        {
            run.Parameters.NonSecret[ExternalAccessSwitchStep.ProvisionedOnParameterKey] = "2026-11-01T00:00:00Z";
            ApproveOtherTenant(run);
        });

        await handler.HandleAsync(Envelope(), CancellationToken.None);

        settings.Writes.Should().BeEmpty();
        dataverse.ProbeCalls.Should().Be(0, "provisionedOn alone already makes the stamp existing");
        dataverse.FieldSecurityCalls.Should().Be(1, "field security is checked on every switch path, the owner-go path included");
        var run = repo.LastWrittenRun!;
        run.Status.Should().Be(RunStatus.WaitingOnGate);
        run.GateStates[GuestExternalFlagGates.SwitchesOwnerGo].Status.Should().Be(GateState.Pending);
        run.GateStates.Should().NotContainKey(GuestExternalFlagGates.AccessMarkerFieldSecurity);
        var evidence = Evidence(run, GuestExternalFlagGates.SwitchesOwnerGo);
        evidence.Should().Contain("provisionedOn").And.NotContain("2026-11-01", "no intake value reaches the evidence");
        foreach (var name in ExternalAccessSwitches.OwnerGoSettings)
        {
            evidence.Should().Contain(name, "the gate names each setting still owed");
        }
        evidence.Should().Contain("\"settingsOwedCount\":4");
    }

    [Fact]
    public async Task ABusinessRecordPresent_IsNotFresh_StopsAtTheOwnerGoGate_NothingWritten()
    {
        var (handler, repo, dataverse, settings) = CleanPass(ApproveOtherTenant);
        dataverse.Probe = new BusinessRecordProbeOutcome.Present(["sprk_matters"]);

        await handler.HandleAsync(Envelope(), CancellationToken.None);

        settings.Writes.Should().BeEmpty();
        dataverse.FieldSecurityCalls.Should().Be(1);
        var run = repo.LastWrittenRun!;
        run.GateStates[GuestExternalFlagGates.SwitchesOwnerGo].Status.Should().Be(GateState.Pending);
        Evidence(run, GuestExternalFlagGates.SwitchesOwnerGo).Should().Contain("sprk_matters").And.Contain("business records");
    }

    [Fact]
    public async Task ABusinessRecordReadFailure_IsAResumableRefusal_NeverFresh_NeverAGate_NothingWritten()
    {
        var (handler, repo, dataverse, settings) = CleanPass();
        dataverse.Probe = new BusinessRecordProbeOutcome.Failure("GET sprk_matters ($top=1) failed: 503");

        var result = await handler.HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(GuestExternalFlagRejectionCodes.FreshnessReadFailed);
        failure.Class.Should().Be(FailureClass.Resumable);
        settings.Writes.Should().BeEmpty("a failed read is never 'fresh'");
        settings.Reads.Should().BeEmpty();
        dataverse.FieldSecurityCalls.Should().Be(0);
        var run = repo.LastWrittenRun!;
        run.Status.Should().Be(RunStatus.Failed);
        run.GateStates.Should().NotContainKey(GuestExternalFlagGates.SwitchesOwnerGo);
        GuestExternalFlagCleanPass.IsClean(run).Should().BeFalse();
    }

    [Fact]
    public async Task ADiscoveryThatCannotProveFreshness_IsNotFresh_StopsAtTheOwnerGoGate_NothingWritten()
    {
        var (handler, repo, dataverse, settings) = CleanPass(ApproveOtherTenant);
        dataverse.Probe = new BusinessRecordProbeOutcome.NotProven("the metadata discovery found no table carrying sprk_accesspermission");

        await handler.HandleAsync(Envelope(), CancellationToken.None);

        settings.Writes.Should().BeEmpty();
        var run = repo.LastWrittenRun!;
        run.GateStates[GuestExternalFlagGates.SwitchesOwnerGo].Status.Should().Be(GateState.Pending);
        Evidence(run, GuestExternalFlagGates.SwitchesOwnerGo).Should().Contain("treated as existing");
    }

    [Fact]
    public async Task OnTheOwnerGoPath_AnUnsecuredMarkerColumn_StopsAtTheFieldSecurityGate_BeforeAnySettingIsRead()
    {
        var (handler, repo, dataverse, settings) = CleanPass(run =>
        {
            run.Parameters.NonSecret[ExternalAccessSwitchStep.ProvisionedOnParameterKey] = "x";
            ApproveOtherTenant(run);
        });
        foreach (var name in ExternalAccessSwitches.OwnerGoSettings)
        {
            settings.SetEverywhere(name, "true");   // a person turned everything on, but the marker lock is missing
        }
        dataverse.FieldSecurity = new AccessMarkerFieldSecurityReadOutcome.Read(ExternalAccessSwitches.ScriptAccessMarkerPairs
            .Select(p => new AccessMarkerColumnState(p.Table, p.Column, IsSecured: false)).ToList());

        await handler.HandleAsync(Envelope(), CancellationToken.None);

        settings.Writes.Should().BeEmpty();
        settings.Reads.Should().BeEmpty("the owner-go re-check never runs while field security fails");
        var run = repo.LastWrittenRun!;
        run.Status.Should().Be(RunStatus.WaitingOnGate);
        run.CompletedPhases.Should().NotContain(p => p.Phase == HandlerIds.H11b, "never owner-go-complete without field security");
        run.GateStates[GuestExternalFlagGates.AccessMarkerFieldSecurity].Status.Should().Be(GateState.Pending);
        run.GateStates.Should().NotContainKey(GuestExternalFlagGates.SwitchesOwnerGo);
    }

    [Fact]
    public async Task APendingOwnerGoGate_IsNotVerified_ByAFieldSecurityStop_ItsOwnCheckNeverRan()
    {
        var (handler, repo, dataverse, settings) = CleanPass(run =>
        {
            run.Parameters.NonSecret[ExternalAccessSwitchStep.ProvisionedOnParameterKey] = "x";
            ApproveOtherTenant(run);
        });
        await handler.HandleAsync(Envelope(), CancellationToken.None);
        repo.LastWrittenRun!.GateStates[GuestExternalFlagGates.SwitchesOwnerGo].Status.Should().Be(GateState.Pending);

        dataverse.FieldSecurity = new AccessMarkerFieldSecurityReadOutcome.Failure("timed out");
        await handler.HandleAsync(Envelope(), CancellationToken.None);

        var run = repo.LastWrittenRun!;
        run.GateStates[GuestExternalFlagGates.AccessMarkerFieldSecurity].Status.Should().Be(GateState.Pending);
        run.GateStates[GuestExternalFlagGates.SwitchesOwnerGo].Status.Should().Be(GateState.Pending,
            "only the owner-go re-check passing may verify the owner-go gate");
        settings.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task APendingFieldSecurityGate_IsVerified_WhenTheOwnerGoPathPassesFieldSecurity()
    {
        var (handler, repo, dataverse, _) = CleanPass(run =>
        {
            run.Parameters.NonSecret[ExternalAccessSwitchStep.ProvisionedOnParameterKey] = "x";
            ApproveOtherTenant(run);
        });
        var secured = dataverse.FieldSecurity;
        dataverse.FieldSecurity = new AccessMarkerFieldSecurityReadOutcome.Failure("timed out");
        await handler.HandleAsync(Envelope(), CancellationToken.None);

        dataverse.FieldSecurity = secured;
        await handler.HandleAsync(Envelope(), CancellationToken.None);

        var run = repo.LastWrittenRun!;
        run.GateStates[GuestExternalFlagGates.AccessMarkerFieldSecurity].Status.Should().Be(GateState.Verified);
        run.GateStates[GuestExternalFlagGates.SwitchesOwnerGo].Status.Should().Be(GateState.Pending);
    }

    [Fact]
    public async Task TheFreshnessProbe_RunsOnEveryPass_AStampThatGainedRecordsIsExisting()
    {
        var (handler, repo, dataverse, settings) = CleanPass();
        var secured = dataverse.FieldSecurity;
        dataverse.FieldSecurity = new AccessMarkerFieldSecurityReadOutcome.Failure("timed out");
        await handler.HandleAsync(Envelope(), CancellationToken.None);   // fresh, but held at field security

        dataverse.FieldSecurity = secured;
        dataverse.Probe = new BusinessRecordProbeOutcome.Present(["sprk_matters"]);   // records appeared meanwhile
        await handler.HandleAsync(Envelope(), CancellationToken.None);

        dataverse.ProbeCalls.Should().Be(2, "no fresh verdict is cached across passes");
        settings.Writes.Should().BeEmpty();
        repo.LastWrittenRun!.GateStates[GuestExternalFlagGates.SwitchesOwnerGo].Status.Should().Be(GateState.Pending);
    }

    [Fact]
    public async Task OnAnExistingStamp_WithNoGuestHoldingTheFlag_TheThreeSwitchesComplete_AndStep8IsRecordedNotRequired()
    {
        // Must-not-fire control of the step 8 rule: no guest holds sprk_isexternal = true, so step 8 may stay off.
        var run = BuildRun(SwitchStaff);
        run.Parameters.NonSecret[ExternalAccessSwitchStep.ProvisionedOnParameterKey] = "x";
        var (handler, repo, store, _, _, settings) = BuildWithSwitches(run, SwitchStaff);
        foreach (var name in ExternalAccessSwitches.WrittenByL2)
        {
            settings.SetEverywhere(name, "true");
        }

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        store.Writes.Should().BeEmpty();
        settings.Writes.Should().BeEmpty();
        var written = repo.LastWrittenRun!;
        written.Status.Should().Be(RunStatus.Running);
        written.CompletedPhases.Should().ContainSingle(p => p.Phase == HandlerIds.H11b);
        written.InterStepState.ExternalFlagWrittenSystemUserIds.Should().BeNull();
        var evidence = written.GateStates[GuestExternalFlagGates.ExternalAccessSwitchesState].Evidence!.Value;
        evidence.GetProperty("outcome").GetString().Should().Be("owner-go-complete");
        evidence.GetProperty("step8On").GetBoolean().Should().BeFalse();
        evidence.GetProperty("step8Required").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task OnAnExistingStamp_WithNoGuestHoldingTheFlag_ASwitchOffOnOneSlot_HoldsTheOwnerGoGate()
    {
        var run = BuildRun(SwitchStaff);
        run.Parameters.NonSecret[ExternalAccessSwitchStep.ProvisionedOnParameterKey] = "x";
        var (handler, repo, _, _, _, settings) = BuildWithSwitches(run, SwitchStaff);
        foreach (var name in ExternalAccessSwitches.WrittenByL2)
        {
            settings.SetEverywhere(name, "true");
        }
        settings.Slots["staging"][ExternalAccessSwitches.FlaggedUserPlacementWrites] = "false";

        await handler.HandleAsync(Envelope(), CancellationToken.None);

        var gated = repo.LastWrittenRun!;
        gated.Status.Should().Be(RunStatus.WaitingOnGate);
        var evidence = Evidence(gated, GuestExternalFlagGates.SwitchesOwnerGo);
        evidence.Should().Contain("\"settingsOwedCount\":1").And.Contain(ExternalAccessSwitches.FlaggedUserPlacementWrites);
        gated.GateStates[GuestExternalFlagGates.SwitchesOwnerGo].Evidence!.Value.GetProperty("settingsOwed").EnumerateArray()
            .Select(e => e.GetString()).Should().Equal([ExternalAccessSwitches.FlaggedUserPlacementWrites], "step 8 is not owed with no flagged guest");
    }

    // ---- §7.7 step 8 on a stamp not proven fresh: required whenever ANY guest holds the flag, not only this run's flags

    private static void AllThreeSwitchesOn(FakeSettings settings)
    {
        foreach (var name in ExternalAccessSwitches.WrittenByL2)
        {
            settings.SetEverywhere(name, "true");
        }
    }

    private static IEnumerable<string?> SettingsOwed(ProvisioningRun run)
        => run.GateStates[GuestExternalFlagGates.SwitchesOwnerGo].Evidence!.Value.GetProperty("settingsOwed").EnumerateArray()
            .Select(e => e.GetString());

    [Fact]
    public async Task Step8_ALaterRunThatSeesOnlyAlreadyExternalGuests_StillRequiresStep8()
    {
        // Run 1 flags the outsider on an existing stamp and holds at the owner-go gate (step 8 owed).
        var first = BuildRun(SwitchStaff, SwitchOutsider);
        first.Parameters.NonSecret[ExternalAccessSwitchStep.ProvisionedOnParameterKey] = "x";
        ApproveOtherTenant(first);
        var (handler1, repo1, store1, _, _, settings1) = BuildWithSwitches(first, SwitchStaff, SwitchOutsider);
        AllThreeSwitchesOn(settings1);
        await handler1.HandleAsync(Envelope(), CancellationToken.None);
        store1.Writes.Should().Equal(SwitchOutsider.SystemUserId);
        repo1.LastWrittenRun!.Status.Should().Be(RunStatus.WaitingOnGate);

        // Run 2 is a NEW run: it flags no one, and sees the outsider only as AlreadyExternal.
        var flagged = store1.Current(SwitchOutsider.SystemUserId);
        var second = BuildRun(SwitchStaff, flagged);
        second.Parameters.NonSecret[ExternalAccessSwitchStep.ProvisionedOnParameterKey] = "x";
        var (handler2, repo2, store2, _, _, settings2) = BuildWithSwitches(second, SwitchStaff, flagged);
        AllThreeSwitchesOn(settings2);

        await handler2.HandleAsync(Envelope(), CancellationToken.None);

        store2.Writes.Should().BeEmpty();
        settings2.Writes.Should().BeEmpty();
        var run = repo2.LastWrittenRun!;
        run.InterStepState.ExternalFlagWrittenSystemUserIds.Should().BeNull("run 2 flagged no one");
        run.Status.Should().Be(RunStatus.WaitingOnGate, "a flagged guest exists on a stamp that is not fresh: step 8 is owed");
        run.CompletedPhases.Should().NotContain(p => p.Phase == HandlerIds.H11b);
        SettingsOwed(run).Should().Equal([ExternalAccessSwitches.FlaggedOfficeEditNeverWritten]);
        var evidence = run.GateStates[GuestExternalFlagGates.SwitchesOwnerGo].Evidence!.Value;
        evidence.GetProperty("step8Required").GetBoolean().Should().BeTrue();
        evidence.GetProperty("externalGuests").GetInt32().Should().Be(1);
        evidence.GetProperty("step8Reason").GetString().Should().Contain("#3943");
    }

    [Fact]
    public async Task Step8_AGuestAPersonSetExternal_NeverFlaggedByL2_RequiresStep8()
    {
        // An unresolved guest a person set true by hand (KeptUnresolvedAlreadyExternal): L2 never flagged anyone.
        var decided = Guest(2, "eve@customer.com", "eve_elsewhere.com#EXT#@spaarke.onmicrosoft.com", isExternal: true);
        var run = BuildRun(SwitchStaff, decided);
        run.Parameters.NonSecret[ExternalAccessSwitchStep.ProvisionedOnParameterKey] = "x";
        var (handler, repo, store, _, _, settings) = BuildWithSwitches(run, SwitchStaff, decided);
        AllThreeSwitchesOn(settings);

        await handler.HandleAsync(Envelope(), CancellationToken.None);

        store.Writes.Should().BeEmpty();
        settings.Writes.Should().BeEmpty();
        var written = repo.LastWrittenRun!;
        written.InterStepState.ExternalFlagWrittenSystemUserIds.Should().BeNull();
        written.Status.Should().Be(RunStatus.WaitingOnGate);
        written.CompletedPhases.Should().NotContain(p => p.Phase == HandlerIds.H11b);
        SettingsOwed(written).Should().Equal([ExternalAccessSwitches.FlaggedOfficeEditNeverWritten]);
    }

    [Fact]
    public async Task Step8_ReadAbsentOrFalse_WhileFlaggedGuestsExist_GatesInsteadOfCompleting()
    {
        // Step 8 was on, then a redeploy wiped it (absent on staging, false on production) while the gate waited.
        var outsiderFlagged = SwitchOutsider with { IsExternal = true };
        var run = BuildRun(SwitchStaff, outsiderFlagged);
        run.Parameters.NonSecret[ExternalAccessSwitchStep.ProvisionedOnParameterKey] = "x";
        var (handler, repo, _, _, _, settings) = BuildWithSwitches(run, SwitchStaff, outsiderFlagged);
        AllThreeSwitchesOn(settings);
        settings.SetEverywhere(ExternalAccessSwitches.FlaggedOfficeEditNeverWritten, "true");
        settings.Slots["staging"][ExternalAccessSwitches.FlaggedUserPlacementWrites] = "false";
        await handler.HandleAsync(Envelope(), CancellationToken.None);
        SettingsOwed(repo.LastWrittenRun!).Should().Equal([ExternalAccessSwitches.FlaggedUserPlacementWrites]);

        settings.Slots["staging"][ExternalAccessSwitches.FlaggedUserPlacementWrites] = "true";   // the person's fix ...
        settings.Slots["staging"].Remove(ExternalAccessSwitches.FlaggedOfficeEditNeverWritten);   // ... and the redeploy
        settings.Slots["production"][ExternalAccessSwitches.FlaggedOfficeEditNeverWritten] = "false";
        await handler.HandleAsync(Envelope(), CancellationToken.None);

        var gated = repo.LastWrittenRun!;
        gated.Status.Should().Be(RunStatus.WaitingOnGate, "never complete while step 8 reads off and a flagged guest exists");
        gated.CompletedPhases.Should().NotContain(p => p.Phase == HandlerIds.H11b);
        SettingsOwed(gated).Should().Equal([ExternalAccessSwitches.FlaggedOfficeEditNeverWritten]);
        settings.Writes.Should().BeEmpty("L2 never writes step 8");
    }

    // ---- intake upgradeOfProvisionedOn: an existing stamp, exactly like provisionedOn

    [Fact]
    public async Task UpgradeOfProvisionedOn_WithoutProvisionedOn_AndNoBusinessRecord_IsNotFresh_OwnerGoGate_NoSwitchWritten()
    {
        var run = BuildRun(SwitchStaff);
        run.Parameters.NonSecret[IntakeParameterCatalog.UpgradeOfProvisionedOn] = "2026-11-23T14:01:48Z";
        var (handler, repo, _, _, dataverse, settings) = BuildWithSwitches(run, SwitchStaff);
        dataverse.Probe = new BusinessRecordProbeOutcome.None(["sprk_matters"]);   // no business record anywhere

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        settings.Writes.Should().BeEmpty("a run against an existing stamp is never proven fresh");
        dataverse.ProbeCalls.Should().Be(0, "the intake key alone makes the stamp existing");
        var gated = repo.LastWrittenRun!;
        gated.Status.Should().Be(RunStatus.WaitingOnGate);
        gated.GateStates[GuestExternalFlagGates.SwitchesOwnerGo].Status.Should().Be(GateState.Pending);
        Evidence(gated, GuestExternalFlagGates.SwitchesOwnerGo).Should().Contain("upgradeOfProvisionedOn")
            .And.NotContain("2026-11-23", "no intake value reaches the evidence");
    }

    [Fact]
    public async Task AFlagWrittenInAnEarlierPassOfTheRun_StillRequiresStep8_OnALaterPass()
    {
        var (handler, repo, dataverse, settings) = CleanPass(run =>
        {
            run.Parameters.NonSecret[ExternalAccessSwitchStep.ProvisionedOnParameterKey] = "x";
            ApproveOtherTenant(run);
        });
        var secured = dataverse.FieldSecurity;
        dataverse.FieldSecurity = new AccessMarkerFieldSecurityReadOutcome.Failure("timed out");
        await handler.HandleAsync(Envelope(), CancellationToken.None);   // pass 1 flags the outsider, then holds
        repo.LastWrittenRun!.InterStepState.ExternalFlagWrittenSystemUserIds.Should().Equal(SwitchOutsider.SystemUserId.ToString("D"));

        dataverse.FieldSecurity = secured;
        foreach (var name in ExternalAccessSwitches.WrittenByL2)
        {
            settings.SetEverywhere(name, "true");
        }
        await handler.HandleAsync(Envelope(), CancellationToken.None);   // pass 2 writes no new flag

        var run = repo.LastWrittenRun!;
        run.Status.Should().Be(RunStatus.WaitingOnGate, "the run flagged a user, so step 8 is owed (#3943)");
        var evidence = Evidence(run, GuestExternalFlagGates.SwitchesOwnerGo);
        evidence.Should().Contain("\"settingsOwedCount\":1").And.Contain(ExternalAccessSwitches.FlaggedOfficeEditNeverWritten);
        evidence.Should().Contain("#3943").And.Contain("step 8");
    }

    [Fact]
    public async Task AFlagWriteThatCommittedButAnsweredAFailure_StillRequiresStep8_OnTheNextPass()
    {
        // The PATCH committed in Dataverse but answered a timeout / 5xx (the store maps that to Failure). The next pass reads
        // the row true and writes nothing — the run must still count the flag, so the owner-go re-check requires step 8.
        var existing = BuildRun(SwitchStaff, SwitchOutsider);
        existing.Parameters.NonSecret[ExternalAccessSwitchStep.ProvisionedOnParameterKey] = "x";
        ApproveOtherTenant(existing);
        var (handler, repo, store, _, dataverse, settings) = BuildWithSwitches(existing, SwitchStaff, SwitchOutsider);
        foreach (var name in ExternalAccessSwitches.WrittenByL2)
        {
            settings.SetEverywhere(name, "true");   // a person turned on the three switches; step 8 is off
        }
        store.WriteOutcome = new ExternalFlagWriteOutcome.Failure("PATCH systemusers timed out.");

        var first = await handler.HandleAsync(Envelope(), CancellationToken.None);

        first.Should().BeOfType<HandlerResult.Failure>().Which.RejectionCode.Should().Be(GuestExternalFlagRejectionCodes.WriteFailed);
        repo.LastWrittenRun!.Status.Should().Be(RunStatus.Failed);
        repo.PersistedFlagIds.Last().Should().Equal([SwitchOutsider.SystemUserId.ToString("D")],
            "the refusal's save keeps the id recorded before the PATCH");

        store.WriteOutcome = null;
        store.SetByPerson(SwitchOutsider.SystemUserId, true);   // the PATCH had landed
        await handler.HandleAsync(Envelope(), CancellationToken.None);

        store.Writes.Should().BeEmpty("the row already reads true on the second pass");
        dataverse.ProbeCalls.Should().Be(0, "provisionedOn alone makes the stamp existing");
        var run = repo.LastWrittenRun!;
        run.Status.Should().Be(RunStatus.WaitingOnGate, "the run flagged a user, so step 8 is owed (#3943)");
        run.CompletedPhases.Should().NotContain(p => p.Phase == HandlerIds.H11b);
        run.GateStates[GuestExternalFlagGates.SwitchesOwnerGo].Evidence!.Value.GetProperty("settingsOwed").EnumerateArray()
            .Select(e => e.GetString()).Should().Equal([ExternalAccessSwitches.FlaggedOfficeEditNeverWritten]);
        Evidence(run, GuestExternalFlagGates.SwitchesOwnerGo).Should().Contain("#3943").And.Contain("step 8");
    }

    [Fact]
    public async Task ACancellationMidPatch_LeavesTheFlagRecorded_SavedBeforeThePatch()
    {
        var existing = BuildRun(SwitchStaff, SwitchOutsider);
        existing.Parameters.NonSecret[ExternalAccessSwitchStep.ProvisionedOnParameterKey] = "x";
        ApproveOtherTenant(existing);
        var (handler, repo, store, _, _, _) = BuildWithSwitches(existing, SwitchStaff, SwitchOutsider);
        using var cts = new CancellationTokenSource();
        store.BeforeWrite = ct =>
        {
            cts.Cancel();   // the worker is stopped while the PATCH is in flight
            ct.ThrowIfCancellationRequested();
        };

        var act = () => handler.HandleAsync(Envelope(), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        repo.PersistedFlagIds.Should().ContainSingle("one save, before the PATCH")
            .Which.Should().Equal([SwitchOutsider.SystemUserId.ToString("D")]);
    }

    [Fact]
    public async Task ASuccessfulFlagWrite_IsUnchanged_AndItsRecordIsSavedBeforeThePatch()
    {
        var (handler, repo, store, _, _, settings) = BuildWithSwitches(BuildRun(SwitchStaff, SwitchOutsider), SwitchStaff, SwitchOutsider);
        IReadOnlyList<string>? savedAtPatch = null;
        store.BeforeWrite = _ => savedAtPatch = repo.PersistedFlagIds.LastOrDefault();

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        savedAtPatch.Should().Equal([SwitchOutsider.SystemUserId.ToString("D")]);
        store.Writes.Should().Equal(SwitchOutsider.SystemUserId);
        settings.Writes.Should().ContainSingle("fresh and secured: the three switches are written as before");
        var run = repo.LastWrittenRun!;
        GuestExternalFlagCleanPass.IsClean(run).Should().BeTrue();
        run.InterStepState.ExternalFlagWrittenSystemUserIds.Should().Equal(SwitchOutsider.SystemUserId.ToString("D"));
        Evidence(run, GuestExternalFlagGates.ExternalFlag).Should().Contain(SwitchOutsider.SystemUserId.ToString("D"));
    }

    [Fact]
    public async Task TheOwnerGoGate_ReChecksWithoutWriting_AndWithANewFlagPassesOnlyOnceStep8IsOnOnBothSlots()
    {
        var (handler, repo, dataverse, settings) = CleanPass(ApproveOtherTenant);
        dataverse.Probe = new BusinessRecordProbeOutcome.Present(["sprk_documents"]);
        foreach (var name in ExternalAccessSwitches.WrittenByL2)
        {
            settings.SetEverywhere(name, "True");      // a person turned on steps 4, 6 and 7 ...
        }
        settings.Slots["staging"][ExternalAccessSwitches.FlaggedOfficeEditNeverWritten] = "true";
        const string unparsable = "sentinel-value-7f3a";
        settings.Slots["production"][ExternalAccessSwitches.FlaggedOfficeEditNeverWritten] = unparsable;   // ... step 8 not yet

        await handler.HandleAsync(Envelope(), CancellationToken.None);

        var gated = repo.LastWrittenRun!;
        gated.Status.Should().Be(RunStatus.WaitingOnGate);
        var evidence = Evidence(gated, GuestExternalFlagGates.SwitchesOwnerGo);
        evidence.Should().Contain("\"settingsOwedCount\":1").And.Contain(ExternalAccessSwitches.FlaggedOfficeEditNeverWritten);
        evidence.Should().NotContain(unparsable, "evidence carries setting names, never values");

        settings.SetEverywhere(ExternalAccessSwitches.FlaggedOfficeEditNeverWritten, "true");   // the person turned on step 8
        await handler.HandleAsync(Envelope(), CancellationToken.None);

        settings.Writes.Should().BeEmpty("L2 writes nothing on a stamp that is not proven fresh");
        var run = repo.LastWrittenRun!;
        run.Status.Should().Be(RunStatus.Running);
        run.CompletedPhases.Should().ContainSingle(p => p.Phase == HandlerIds.H11b);
        run.GateStates[GuestExternalFlagGates.SwitchesOwnerGo].Status.Should().Be(GateState.Verified);
        Evidence(run, GuestExternalFlagGates.ExternalAccessSwitchesState).Should().Contain("owner-go-complete");
    }

    [Fact]
    public async Task TheOwnerGoRemedy_NamesTheHeartbeats_Steps5To8_TheLaterFlagRunCase_And3943()
    {
        var remedy = ExternalAccessSwitches.OwnerGoRemedy;
        remedy.Should().Contain("§7.7 steps 5–8").And.Contain("#3943").And.Contain("heartbeat");
        remedy.Should().Contain("step 5").And.Contain("Set-AccessMarkerFieldSecurity.ps1 -Apply");
        remedy.Should().Contain(ExternalAccessSwitches.FlaggedOfficeEditNeverWritten).And.Contain("L2 never writes it");
        remedy.Should().Contain("owner's go").And.Contain("Set-ExternalFlagForB2BGuests.ps1 -Apply").And.Contain("later H11b run");
        remedy.Should().Contain("existing environment");

        var (handler, repo, _, _) = CleanPass(run =>
        {
            run.Parameters.NonSecret[ExternalAccessSwitchStep.ProvisionedOnParameterKey] = "x";
            ApproveOtherTenant(run);
        });
        await handler.HandleAsync(Envelope(), CancellationToken.None);
        repo.LastWrittenRun!.GateStates[GuestExternalFlagGates.SwitchesOwnerGo].Evidence!.Value.GetProperty("remedy").GetString()
            .Should().Be(remedy, "the gate carries the remedy verbatim");
    }

    [Fact]
    public async Task ANotCleanFlagPass_WritesNoSwitch_AndMakesNoSwitchCheck()
    {
        var staff = Guest(1, "ada@customer.com", "ada_customer.com#EXT#@spaarke.onmicrosoft.com");
        var mismatched = Guest(2, "eve@customer.com", "eve_elsewhere.com#EXT#@spaarke.onmicrosoft.com");
        var (handler, repo, _, _, dataverse, settings) = BuildWithSwitches(BuildRun(staff, mismatched), staff, mismatched);

        await handler.HandleAsync(Envelope(), CancellationToken.None);

        repo.LastWrittenRun!.GateStates[GuestExternalFlagGates.GuestUnresolved].Status.Should().Be(GateState.Pending);
        settings.Writes.Should().BeEmpty();
        settings.Reads.Should().BeEmpty();
        dataverse.ProbeCalls.Should().Be(0);
        dataverse.FieldSecurityCalls.Should().Be(0);
    }

    [Fact]
    public async Task Model2_WritesNoSwitch_WithALoggedReason()
    {
        var run = BuildRun(SwitchOutsider);
        run.TenancyModel = "Model2";
        var (handler, repo, _, _, dataverse, settings) = BuildWithSwitches(run, SwitchOutsider);

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        settings.Writes.Should().BeEmpty();
        settings.Reads.Should().BeEmpty();
        dataverse.ProbeCalls.Should().Be(0);
        Evidence(repo.LastWrittenRun!, GuestExternalFlagGates.ExternalAccessSwitchesState).Should().Contain("skipped").And.Contain("Model 2");
    }

    [Fact]
    public async Task AReadBackMismatch_IsARefusal_NeverSuccess()
    {
        var (handler, repo, _, settings) = CleanPass();
        settings.SlotIgnoringWrites = "staging";

        var result = await handler.HandleAsync(Envelope(), CancellationToken.None);

        var failure = result.Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(GuestExternalFlagRejectionCodes.SwitchReadBackMismatch);
        failure.Class.Should().Be(FailureClass.Resumable);
        failure.Diagnostic.Should().Contain(ExternalAccessSwitches.ExternalTeamShareWrites);
        var run = repo.LastWrittenRun!;
        run.CompletedPhases.Should().NotContain(p => p.Phase == HandlerIds.H11b);
        GuestExternalFlagCleanPass.IsClean(run).Should().BeFalse();
    }

    [Fact]
    public async Task AReadBackThatFails_IsARefusal_NeverSuccess()
    {
        var (handler, _, _, settings) = CleanPass();
        settings.ReadFailure = "ARM refused the app-settings read on the staging slot";

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Failure>()
            .Which.RejectionCode.Should().Be(GuestExternalFlagRejectionCodes.SwitchReadBackMismatch);
    }

    [Fact]
    public async Task ARefusedWrite_IsResumable_AndNotClean()
    {
        var (handler, repo, _, settings) = CleanPass();
        settings.WriteFailure = "ARM refused the app-settings merge on the production slot";

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Failure>()
            .Which.RejectionCode.Should().Be(GuestExternalFlagRejectionCodes.SwitchWriteFailed);
        GuestExternalFlagCleanPass.IsClean(repo.LastWrittenRun!).Should().BeFalse();
    }

    [Fact]
    public async Task ASecondRunAfterSuccess_IsANoOp_WithNoExtraWrite()
    {
        var (handler, _, _, settings) = CleanPass();
        await handler.HandleAsync(Envelope(), CancellationToken.None);
        settings.Writes.Should().ContainSingle();

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        settings.Writes.Should().ContainSingle("the completed phase is an idempotent no-op");
        settings.SlotsWritten.Should().HaveCount(2);
    }

    [Fact]
    public async Task AResumedPass_WhoseSwitchesAreAlreadyOn_WritesNoSlot()
    {
        var (handler, repo, _, settings) = CleanPass();
        foreach (var name in ExternalAccessSwitches.WrittenByL2)
        {
            settings.SetEverywhere(name, "true");   // a previous attempt wrote them, then lost its completion write
        }

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        settings.SlotsWritten.Should().BeEmpty("no PUT, so no BFF restart");
        Evidence(repo.LastWrittenRun!, GuestExternalFlagGates.ExternalAccessSwitchesState).Should().Contain("already-on");
    }

    [Theory]
    [InlineData("subscriptionId")]
    [InlineData("resourceGroupName")]
    [InlineData("appServiceName")]
    public async Task AMissingStampBffLocation_IsRefusedBeforeAnyRead(string missing)
    {
        var (handler, _, dataverse, settings) = CleanPass(run =>
        {
            switch (missing)
            {
                case "subscriptionId": run.Parameters.NonSecret.Remove(H11bGuestExternalFlagHandler.SubscriptionIdParameterKey); break;
                case "resourceGroupName": run.InterStepState.ResourceGroupName = null; break;
                default: run.InterStepState.AppServiceName = " "; break;
            }
        });

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Failure>()
            .Which.RejectionCode.Should().Be(GuestExternalFlagRejectionCodes.MissingUpstreamState);
        settings.Writes.Should().BeEmpty();
        dataverse.ProbeCalls.Should().Be(0);
    }

    // ------------------------------------------------------------------ guests of another directory, stamp not proven fresh

    private static readonly Guid NewTenant = Guid.Parse("ffffffff-ffff-4fff-8fff-ffffffffffff");

    /// <summary>An existing stamp (provisionedOn) with one customer staffer and one outsider of OtherTenant to flag.</summary>
    private static (H11bGuestExternalFlagHandler Handler, FakeRepository Repo, FakeStore Store, FakeResolver Resolver,
        FakeSwitchDataverse Dataverse, FakeSettings Settings) ExistingStampWithAnOutsider()
    {
        var run = BuildRun(SwitchStaff, SwitchOutsider);
        run.Parameters.NonSecret[ExternalAccessSwitchStep.ProvisionedOnParameterKey] = "x";
        return BuildWithSwitches(run, SwitchStaff, SwitchOutsider);
    }

    [Theory]
    [InlineData("provisionedOn")]
    [InlineData("upgradeOfProvisionedOn")]
    [InlineData("businessRecord")]
    [InlineData("notProven")]
    public async Task OnAStampNotProvenFresh_AGuestOfAnUnapprovedDirectory_StopsAtTheReviewGate_BeforeAnyWrite(string notFresh)
    {
        var run = BuildRun(SwitchStaff, SwitchOutsider);
        switch (notFresh)
        {
            case "provisionedOn": run.Parameters.NonSecret[ExternalAccessSwitchStep.ProvisionedOnParameterKey] = "x"; break;
            case "upgradeOfProvisionedOn": run.Parameters.NonSecret[IntakeParameterCatalog.UpgradeOfProvisionedOn] = "x"; break;
        }
        var (handler, repo, store, _, dataverse, settings) = BuildWithSwitches(run, SwitchStaff, SwitchOutsider);
        dataverse.Probe = notFresh switch
        {
            "businessRecord" => new BusinessRecordProbeOutcome.Present(["sprk_matters"]),
            "notProven" => new BusinessRecordProbeOutcome.NotProven("the metadata discovery found no table"),
            _ => dataverse.Probe,
        };

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>("a gate is not a failure");

        store.Writes.Should().BeEmpty("the review comes before the first write of the run");
        settings.Writes.Should().BeEmpty();
        settings.Reads.Should().BeEmpty("the switch step never runs on a pass that stops here");
        dataverse.FieldSecurityCalls.Should().Be(0);
        var gated = repo.LastWrittenRun!;
        gated.Status.Should().Be(RunStatus.WaitingOnGate);
        gated.CompletedPhases.Should().NotContain(p => p.Phase == HandlerIds.H11b);
        GuestExternalFlagCleanPass.IsClean(gated).Should().BeFalse();
        gated.InterStepState.ExternalFlagWrittenSystemUserIds.Should().BeNull("nothing was recorded for a write");
        gated.InterStepState.ExternalFlagOtherTenantsUnderReview.Should().Equal(OtherTenant.ToString("D"));
        gated.InterStepState.ExternalFlagApprovedOtherTenantIds.Should().BeNull();
        var gate = gated.GateStates[GuestExternalFlagGates.OtherTenantGuestsReview];
        gate.Status.Should().Be(GateState.Pending);
        gate.VerifierHandler.Should().Be(HandlerIds.H11b);
        gate.AdvanceRequestedAt.Should().BeNull();
        var evidence = gate.Evidence!.Value;
        var listed = evidence.GetProperty("otherTenants").EnumerateArray().Should().ContainSingle().Subject;
        listed.GetProperty("tenantId").GetString().Should().Be(OtherTenant.ToString("D"));
        listed.GetProperty("guests").GetInt32().Should().Be(1);
        evidence.GetProperty("remedy").GetString().Should().Be(GuestExternalFlagGates.OtherTenantGuestsReviewRemedy)
            .And.Contain("immediately before advancing", "the advance approves the list as it stands when the operator advances");
        evidence.GetRawText().Should().NotContain("bob").And.NotContain("lawfirm.com").And.NotContain("onmicrosoft",
            "directory ids and counts only — no name, email or UPN (D15)");
    }

    [Fact]
    public async Task TheReviewGate_AdvancedByTheOperator_ApprovesItsDirectories_AndTheNextPassWrites()
    {
        var (handler, repo, store, _, _, _) = ExistingStampWithAnOutsider();
        await handler.HandleAsync(Envelope(), CancellationToken.None);
        store.Writes.Should().BeEmpty();

        Advance(repo, GuestExternalFlagGates.OtherTenantGuestsReview);
        await handler.HandleAsync(Envelope(), CancellationToken.None);

        store.Writes.Should().Equal(SwitchOutsider.SystemUserId);
        var run = repo.LastWrittenRun!;
        run.GateStates[GuestExternalFlagGates.OtherTenantGuestsReview].Status.Should().Be(GateState.Verified);
        run.InterStepState.ExternalFlagApprovedOtherTenantIds.Should().Equal(OtherTenant.ToString("D"));
        run.InterStepState.ExternalFlagOtherTenantsUnderReview.Should().BeNull();
        run.InterStepState.ExternalFlagWrittenSystemUserIds.Should().Equal(SwitchOutsider.SystemUserId.ToString("D"));
        run.GateStates[GuestExternalFlagGates.SwitchesOwnerGo].Status.Should().Be(GateState.Pending,
            "the flag pass is clean; the existing stamp then waits for the owner's switches");
    }

    [Fact]
    public async Task TheReviewGate_ReRunWithoutAnAdvance_DoesNotApprove_AndGatesAgain()
    {
        var (handler, repo, store, _, _, _) = ExistingStampWithAnOutsider();
        await handler.HandleAsync(Envelope(), CancellationToken.None);

        await handler.HandleAsync(Envelope(), CancellationToken.None);   // a re-dispatch with no operator advance

        store.Writes.Should().BeEmpty();
        var run = repo.LastWrittenRun!;
        run.GateStates[GuestExternalFlagGates.OtherTenantGuestsReview].Status.Should().Be(GateState.Pending);
        run.InterStepState.ExternalFlagApprovedOtherTenantIds.Should().BeNull();
    }

    [Fact]
    public async Task TheAdvanceOfADifferentGate_DoesNotApproveTheOtherDirectories()
    {
        var mismatched = Guest(3, "eve@customer.com", "eve_elsewhere.com#EXT#@spaarke.onmicrosoft.com");   // unresolved
        var run = BuildRun(SwitchStaff, SwitchOutsider, mismatched);
        run.Parameters.NonSecret[ExternalAccessSwitchStep.ProvisionedOnParameterKey] = "x";
        var (handler, repo, store, _, _, _) = BuildWithSwitches(run, SwitchStaff, SwitchOutsider, mismatched);
        await handler.HandleAsync(Envelope(), CancellationToken.None);
        repo.LastWrittenRun!.GateStates[GuestExternalFlagGates.GuestUnresolved].Status.Should().Be(GateState.Pending);
        repo.LastWrittenRun.GateStates[GuestExternalFlagGates.OtherTenantGuestsReview].Status.Should().Be(GateState.Pending);

        store.SetByPerson(mismatched.SystemUserId, true);
        Advance(repo, GuestExternalFlagGates.GuestUnresolved);   // the operator advanced the OTHER gate
        await handler.HandleAsync(Envelope(), CancellationToken.None);

        store.Writes.Should().BeEmpty();
        var rerun = repo.LastWrittenRun!;
        rerun.GateStates[GuestExternalFlagGates.GuestUnresolved].Status.Should().Be(GateState.Verified);
        rerun.GateStates[GuestExternalFlagGates.OtherTenantGuestsReview].Status.Should().Be(GateState.Pending);
        rerun.InterStepState.ExternalFlagApprovedOtherTenantIds.Should().BeNull();
    }

    [Fact]
    public async Task AfterAnApproval_ASameDirectoryGuestIsFlaggedDirectly_ButANewDirectoryGatesAgain()
    {
        var (handler, repo, store, resolver, _, _) = ExistingStampWithAnOutsider();
        resolver.Outcomes["newfirm.com"] = new DomainTenantOutcome.Resolved(NewTenant);
        await handler.HandleAsync(Envelope(), CancellationToken.None);
        Advance(repo, GuestExternalFlagGates.OtherTenantGuestsReview);
        await handler.HandleAsync(Envelope(), CancellationToken.None);
        store.Writes.Should().Equal(SwitchOutsider.SystemUserId);

        // Same approved directory: flagged without a new review.
        var dan = Guest(4, "dan@lawfirm.com", "dan_lawfirm.com#EXT#@spaarke.onmicrosoft.com");
        store.Add(dan);
        await handler.HandleAsync(Envelope(), CancellationToken.None);
        store.Writes.Should().Equal(SwitchOutsider.SystemUserId, dan.SystemUserId);
        repo.LastWrittenRun!.GateStates[GuestExternalFlagGates.OtherTenantGuestsReview].Status.Should().Be(GateState.Verified,
            "the gate does not re-fire for a directory already approved");

        // A NEW directory: gate again, listing only it, nothing written.
        var carol = Guest(5, "carol@newfirm.com", "carol_newfirm.com#EXT#@spaarke.onmicrosoft.com");
        store.Add(carol);
        await handler.HandleAsync(Envelope(), CancellationToken.None);
        store.Writes.Should().Equal(SwitchOutsider.SystemUserId, dan.SystemUserId);
        var regated = repo.LastWrittenRun!;
        var gate = regated.GateStates[GuestExternalFlagGates.OtherTenantGuestsReview];
        gate.Status.Should().Be(GateState.Pending);
        gate.AdvanceRequestedAt.Should().BeNull("a new entry: the earlier advance does not carry over");
        gate.Evidence!.Value.GetProperty("otherTenants").EnumerateArray().Select(t => t.GetProperty("tenantId").GetString())
            .Should().Equal(NewTenant.ToString("D"));
        regated.InterStepState.ExternalFlagOtherTenantsUnderReview.Should().Equal(NewTenant.ToString("D"));

        Advance(repo, GuestExternalFlagGates.OtherTenantGuestsReview);
        await handler.HandleAsync(Envelope(), CancellationToken.None);
        store.Writes.Should().Equal(SwitchOutsider.SystemUserId, dan.SystemUserId, carol.SystemUserId);
        repo.LastWrittenRun!.InterStepState.ExternalFlagApprovedOtherTenantIds.Should()
            .BeEquivalentTo(OtherTenant.ToString("D"), NewTenant.ToString("D"));
    }

    [Fact]
    public async Task OnAProvenFreshStamp_AGuestOfAnotherDirectory_IsFlaggedWithoutTheReviewGate()
    {
        var (handler, repo, store, _, dataverse, settings) = BuildWithSwitches(BuildRun(SwitchStaff, SwitchOutsider),
            SwitchStaff, SwitchOutsider);

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        store.Writes.Should().Equal(SwitchOutsider.SystemUserId);
        settings.Writes.Should().ContainSingle();
        dataverse.ProbeCalls.Should().Be(2, "probed before the flag write, and again before the switch write since a flag was written");
        var run = repo.LastWrittenRun!;
        run.GateStates.Should().NotContainKey(GuestExternalFlagGates.OtherTenantGuestsReview);
        run.InterStepState.ExternalFlagOtherTenantsUnderReview.Should().BeNull();
        GuestExternalFlagCleanPass.IsClean(run).Should().BeTrue();
    }

    // ---- K2: a fresh verdict taken before this pass's flag writes is never reused for the switch write

    [Fact]
    public async Task FreshBeforeTheFlags_NotFreshAfterThem_TheReProbeHoldsTheOwnerGoGate_RequiringStep8_NoSwitchWritten()
    {
        var (handler, repo, store, _, dataverse, settings) = BuildWithSwitches(BuildRun(SwitchStaff, SwitchOutsider),
            SwitchStaff, SwitchOutsider);
        dataverse.ProbeSequence.Enqueue(new BusinessRecordProbeOutcome.None(["sprk_matters"]));       // before the flag write
        dataverse.ProbeSequence.Enqueue(new BusinessRecordProbeOutcome.Present(["sprk_matters"]));    // records appeared meanwhile

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>("a gate is not a failure");

        store.Writes.Should().Equal(SwitchOutsider.SystemUserId);
        dataverse.ProbeCalls.Should().Be(2, "a flag was written, so freshness is probed again before the switch write");
        settings.Writes.Should().BeEmpty("the re-probe is not fresh: no switch is written");
        var gated = repo.LastWrittenRun!;
        gated.Status.Should().Be(RunStatus.WaitingOnGate);
        gated.CompletedPhases.Should().NotContain(p => p.Phase == HandlerIds.H11b);
        gated.GateStates[GuestExternalFlagGates.SwitchesOwnerGo].Status.Should().Be(GateState.Pending);
        var evidence = gated.GateStates[GuestExternalFlagGates.SwitchesOwnerGo].Evidence!.Value;
        evidence.GetProperty("step8Required").GetBoolean().Should().BeTrue("a guest now holds the flag");
        SettingsOwed(gated).Should().Contain(ExternalAccessSwitches.FlaggedOfficeEditNeverWritten);
        evidence.GetProperty("notFresh").GetString().Should().Contain("after this pass's flag writes");
    }

    [Fact]
    public async Task FreshBeforeTheFlags_AReProbeWithNoAnswer_IsNotFresh_OwnerGoGate_NoSwitchWritten()
    {
        var (handler, repo, store, _, dataverse, settings) = BuildWithSwitches(BuildRun(SwitchStaff, SwitchOutsider),
            SwitchStaff, SwitchOutsider);
        dataverse.ProbeSequence.Enqueue(new BusinessRecordProbeOutcome.None(["sprk_matters"]));
        dataverse.ProbeSequence.Enqueue(new BusinessRecordProbeOutcome.Failure("GET sprk_matters ($top=1) failed: 503"));

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>(
            "fail closed to the owner-go gate, not a refusal that leaves the flag's switch question open");

        store.Writes.Should().Equal(SwitchOutsider.SystemUserId);
        dataverse.ProbeCalls.Should().Be(2);
        settings.Writes.Should().BeEmpty("a re-probe with no answer is never fresh");
        var gated = repo.LastWrittenRun!;
        gated.Status.Should().Be(RunStatus.WaitingOnGate);
        gated.GateStates[GuestExternalFlagGates.SwitchesOwnerGo].Status.Should().Be(GateState.Pending);
        var evidence = gated.GateStates[GuestExternalFlagGates.SwitchesOwnerGo].Evidence!.Value;
        evidence.GetProperty("step8Required").GetBoolean().Should().BeTrue();
        evidence.GetProperty("notFresh").GetString().Should().Contain("no answer")
            .And.Contain(GuestExternalFlagRejectionCodes.FreshnessReadFailed).And.NotContain("503", "the code, not the read's detail");
        SettingsOwed(gated).Should().Contain(ExternalAccessSwitches.FlaggedOfficeEditNeverWritten);
    }

    [Fact]
    public async Task NoFlagWrittenThisPass_TheVerdictIsNotReProbed_AndTheSwitchesAreWrittenAsBefore()
    {
        var outsiderFlagged = SwitchOutsider with { IsExternal = true };
        var (handler, repo, store, _, dataverse, settings) = BuildWithSwitches(BuildRun(SwitchStaff, outsiderFlagged),
            SwitchStaff, outsiderFlagged);

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Success>();

        store.Writes.Should().BeEmpty();
        dataverse.ProbeCalls.Should().Be(1, "no flag was written in this pass: one probe, no re-probe");
        settings.Writes.Should().ContainSingle();
        var run = repo.LastWrittenRun!;
        GuestExternalFlagCleanPass.IsClean(run).Should().BeTrue();
        run.GateStates.Should().NotContainKey(GuestExternalFlagGates.SwitchesOwnerGo);
    }

    [Fact]
    public async Task AFreshnessProbeWithNoAnswer_BeforeTheFirstWrite_IsAResumableRefusal_NothingWritten()
    {
        var (handler, repo, store, _, dataverse, _) = BuildWithSwitches(BuildRun(SwitchStaff, SwitchOutsider), SwitchStaff, SwitchOutsider);
        dataverse.Probe = new BusinessRecordProbeOutcome.Failure("503");

        (await handler.HandleAsync(Envelope(), CancellationToken.None)).Should().BeOfType<HandlerResult.Failure>()
            .Which.RejectionCode.Should().Be(GuestExternalFlagRejectionCodes.FreshnessReadFailed);

        store.Writes.Should().BeEmpty("a failed probe is never 'fresh'");
        repo.LastWrittenRun!.GateStates.Should().NotContainKey(GuestExternalFlagGates.OtherTenantGuestsReview);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>The operator already approved the outsiders' directory (OtherTenant) in this run — the review gate's advance.</summary>
    private static void ApproveOtherTenant(ProvisioningRun run)
        => run.InterStepState.ExternalFlagApprovedOtherTenantIds = [OtherTenant.ToString("D")];

    /// <summary>What POST /api/runs/{id}/gates/{gateId}/advance records on the gate (RunControlService.AdvanceGateAsync).</summary>
    private static void Advance(FakeRepository repo, string gateId)
        => repo.LastWrittenRun!.GateStates[gateId].AdvanceRequestedAt = DateTimeOffset.UtcNow;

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
        run.Parameters.NonSecret[H11bGuestExternalFlagHandler.SubscriptionIdParameterKey] = SubscriptionId;
        run.InterStepState.DataverseEnvUrl = EnvUrl;
        run.InterStepState.ResourceGroupName = ResourceGroup;
        run.InterStepState.AppServiceName = AppService;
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
        var (handler, repo, store, resolver, _, _) = BuildWithSwitches(run, listed);
        return (handler, repo, store, resolver);
    }

    private static (H11bGuestExternalFlagHandler Handler, FakeRepository Repo, FakeStore Store, FakeResolver Resolver,
        FakeSwitchDataverse Dataverse, FakeSettings Settings) BuildWithSwitches(ProvisioningRun run, params GuestSystemUser[] listed)
    {
        var repo = new FakeRepository(run, "etag-1");
        var store = new FakeStore(listed);
        var resolver = new FakeResolver();
        resolver.Outcomes["customer.com"] = new DomainTenantOutcome.Resolved(CustomerTenant);
        resolver.Outcomes["lawfirm.com"] = new DomainTenantOutcome.Resolved(OtherTenant);
        resolver.Outcomes["elsewhere.com"] = new DomainTenantOutcome.Resolved(OtherTenant);
        var dataverse = new FakeSwitchDataverse();
        var settings = new FakeSettings();
        var handler = new H11bGuestExternalFlagHandler(repo, store, resolver, dataverse, settings, settings,
            Options.Create(new ReservedTenantsOptions { SpaarkeTenantId = SpaarkeTenant, CiamTenantIds = ["33333333-3333-4333-8333-333333333333"] }),
            TimeProvider.System, NullLogger<H11bGuestExternalFlagHandler>.Instance);
        return (handler, repo, store, resolver, dataverse, settings);
    }

    private sealed class FakeRepository(ProvisioningRun run, string etag) : IProvisioningRunRepository
    {
        private ProvisioningRun _run = run;
        private string _etag = etag;

        public ProvisioningRun? LastWrittenRun { get; private set; }

        /// <summary>A copy of InterStepState.ExternalFlagWrittenSystemUserIds as each save stored it, in order.</summary>
        public List<IReadOnlyList<string>?> PersistedFlagIds { get; } = [];

        public Task<ProvisioningRunReadResult?> ReadRunAsync(string customerId, string runId, CancellationToken ct)
            => Task.FromResult<ProvisioningRunReadResult?>(new ProvisioningRunReadResult(_run, _etag));

        public Task<ProvisioningRunReadResult> CreateRunAsync(ProvisioningRun run, CancellationToken ct)
            => throw new NotImplementedException();

        public Task<ReplaceRunResult> ReplaceRunAsync(ProvisioningRun run, string ifMatchEtag, CancellationToken ct)
        {
            LastWrittenRun = run;
            PersistedFlagIds.Add(run.InterStepState.ExternalFlagWrittenSystemUserIds?.ToList());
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

        /// <summary>Runs at the start of every PATCH (a cancellation mid-PATCH, or a look at what was saved before it).</summary>
        public Action<CancellationToken>? BeforeWrite { get; set; }

        public int ListCalls { get; private set; }
        public List<Guid> Writes { get; } = [];
        public List<string> WrittenEtags { get; } = [];
        public List<Guid> ReadBacks { get; } = [];
        public List<Guid> GetCalls { get; } = [];
        public List<Guid> FindCalls { get; } = [];

        public GuestSystemUser Current(Guid id) => _listed.TryGetValue(id, out var u) ? u : Unlisted[id];

        public void SetByPerson(Guid id, bool value)
            => _listed[id] = _listed[id] with { IsExternal = value, ETag = _listed[id].ETag + "-p" };

        /// <summary>A guest that joined the environment after an earlier pass.</summary>
        public void Add(GuestSystemUser user) => _listed[user.SystemUserId] = user;

        public Task<GuestSystemUserListOutcome> ListGuestSystemUsersAsync(string environmentUrl, string tenantId, CancellationToken ct)
        {
            ListCalls++;
            return Task.FromResult<GuestSystemUserListOutcome>(ListFailure is { } f
                ? new GuestSystemUserListOutcome.Failure(f)
                : new GuestSystemUserListOutcome.Listed(_listed.Values.ToList()));
        }

        // P3 (H11c's flagged-user list): H11b never calls it.
        public Task<FlaggedExternalSystemUserListOutcome> ListFlaggedExternalSystemUsersAsync(
            string environmentUrl, string tenantId, CancellationToken ct)
            => throw new InvalidOperationException("H11b does not list flagged users.");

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
            BeforeWrite?.Invoke(ct);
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

    /// <summary>The read-only Dataverse checks. Default: proven fresh (no record) and every marker column secured.</summary>
    private sealed class FakeSwitchDataverse : IExternalAccessSwitchDataverseReader
    {
        public BusinessRecordProbeOutcome Probe { get; set; } = new BusinessRecordProbeOutcome.None(["sprk_matters"]);

        /// <summary>Answers for successive probes, in order; once empty, <see cref="Probe"/> answers.</summary>
        public Queue<BusinessRecordProbeOutcome> ProbeSequence { get; } = new();

        public AccessMarkerFieldSecurityReadOutcome FieldSecurity { get; set; } = new AccessMarkerFieldSecurityReadOutcome.Read(
            ExternalAccessSwitches.ScriptAccessMarkerPairs.Select(p => new AccessMarkerColumnState(p.Table, p.Column, true)).ToList());

        public int ProbeCalls { get; private set; }
        public int FieldSecurityCalls { get; private set; }

        public Task<BusinessRecordProbeOutcome> ProbeBusinessRecordsAsync(string environmentUrl, string tenantId, CancellationToken ct)
        {
            ProbeCalls++;
            environmentUrl.Should().Be(EnvUrl);
            tenantId.Should().Be(StampTenant);
            return Task.FromResult(ProbeSequence.Count > 0 ? ProbeSequence.Dequeue() : Probe);
        }

        public Task<AccessMarkerFieldSecurityReadOutcome> ReadAccessMarkerFieldSecurityAsync(string environmentUrl, string tenantId, CancellationToken ct)
        {
            FieldSecurityCalls++;
            return Task.FromResult(FieldSecurity);
        }
    }

    /// <summary>
    /// The stamp BFF's two slots: H4b's writer (merge, no write when a slot already matches) and its reader. Fails the test
    /// if anything but the three switches is ever written — the FlaggedOfficeEdit pin holds on every path.
    /// </summary>
    private sealed class FakeSettings : IAppServiceSettingsWriter, IAppServiceSettingsReader
    {
        public Dictionary<string, Dictionary<string, string>> Slots { get; } = new(StringComparer.Ordinal)
        {
            ["production"] = new(StringComparer.Ordinal),
            ["staging"] = new(StringComparer.Ordinal),
        };

        public List<AppServiceSettingsWriteRequest> Writes { get; } = [];
        public List<string> SlotsWritten { get; } = [];
        public List<AppServiceSettingsReadRequest> Reads { get; } = [];
        public string? WriteFailure { get; set; }
        public string? ReadFailure { get; set; }

        /// <summary>The write is accepted but this slot keeps its old values (another writer, a stale slot).</summary>
        public string? SlotIgnoringWrites { get; set; }

        public void SetEverywhere(string name, string value)
        {
            foreach (var slot in Slots.Values)
            {
                slot[name] = value;
            }
        }

        public Task<AppServiceSettingsWriteResult> MergeAsync(AppServiceSettingsWriteRequest request, CancellationToken ct)
        {
            request.SubscriptionId.Should().Be(SubscriptionId);
            request.ResourceGroupName.Should().Be(ResourceGroup);
            request.AppServiceName.Should().Be(AppService);
            request.Settings.Keys.Should().BeEquivalentTo(ExternalAccessSwitches.WrittenByL2,
                "H11b writes exactly the three switches");
            request.Settings.Keys.Should().NotContain(ExternalAccessSwitches.FlaggedOfficeEditNeverWritten);
            request.Settings.Values.Should().OnlyContain(v => v == "true");
            request.ExclusiveListKeys.Should().BeNullOrEmpty();
            Writes.Add(request);
            if (WriteFailure is { } failure)
            {
                return Task.FromResult<AppServiceSettingsWriteResult>(new AppServiceSettingsWriteResult.Failure(failure));
            }
            var written = new List<string>();
            foreach (var (slotName, slot) in Slots)
            {
                if (request.Settings.All(kv => slot.TryGetValue(kv.Key, out var v) && v == kv.Value))
                {
                    continue;
                }
                written.Add(slotName);
                if (!string.Equals(slotName, SlotIgnoringWrites, StringComparison.Ordinal))
                {
                    foreach (var (k, v) in request.Settings)
                    {
                        slot[k] = v;
                    }
                }
            }
            SlotsWritten.AddRange(written);
            return Task.FromResult<AppServiceSettingsWriteResult>(new AppServiceSettingsWriteResult.Success(written));
        }

        public Task<AppServiceSettingsReadResult> ReadAsync(AppServiceSettingsReadRequest request, CancellationToken ct)
        {
            Reads.Add(request);
            if (ReadFailure is { } failure)
            {
                return Task.FromResult<AppServiceSettingsReadResult>(new AppServiceSettingsReadResult.Failure(failure));
            }
            var slots = Slots.ToDictionary(s => s.Key,
                s => (IReadOnlyDictionary<string, string>)s.Value.Where(kv => request.Names!.Contains(kv.Key))
                    .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
                StringComparer.Ordinal);
            return Task.FromResult<AppServiceSettingsReadResult>(new AppServiceSettingsReadResult.Read(slots));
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
