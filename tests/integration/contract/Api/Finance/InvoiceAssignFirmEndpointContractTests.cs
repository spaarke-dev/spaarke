using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Spaarke.Core.Auth;
using Spaarke.Core.Auth.Rules;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Finance;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Submission;
using Sprk.Bff.Api.Services.Signals;
using Xunit;
using FinAuth = Sprk.Bff.Api.Tests.Api.Finance.FinanceEndpointsAuthorizationContractTests;
using World = Sprk.Bff.Api.Tests.Services.Finance.InvoiceAssignFirmServiceTests.World;

namespace Sprk.Bff.Api.Tests.Api.Finance;

/// <summary>
/// ebilling-r1 task 095d-1b: <c>POST /api/finance/invoices/{invoiceId}/firm</c> through the REAL <c>MapInvoiceApprovalEndpoints</c>,
/// <see cref="FinanceAuthorizationFilter"/> (both filters), <see cref="AuthorizationService"/> and the kill switch, over the REAL
/// <see cref="InvoiceAssignFirmService"/> on its in-memory world (<see cref="World"/>; the allocator is mocked to capture the apply).
/// </summary>
/// <remarks>
/// The route asks, as the caller and fail closed: Write on the invoice (<c>ebilling.invoice.assign_firm</c>, the uniform 404), then Read
/// (<c>read</c>) and AppendTo (<c>finance.attach_invoice</c>) on the body's firm (403); step 0 runs first; the kill switch after them. A
/// denied request reads nothing through the service and applies nothing.
/// </remarks>
public sealed class InvoiceAssignFirmEndpointContractTests
{
    private const string InvoiceSet = "sprk_invoices";
    private const string FirmSet = "sprk_organizations";
    private static readonly Guid InvoiceId = Services.Finance.InvoiceAssignFirmServiceTests.InvoiceId;
    private static readonly Guid Firm = Services.Finance.InvoiceAssignFirmServiceTests.Firm;
    private static readonly Guid Decider = Services.Finance.InvoiceAssignFirmServiceTests.Decider;

    [Fact(DisplayName = "095d-1b: unauthenticated is 401 and reads nothing")]
    public async Task Unauthenticated_Is401()
    {
        await using var host = await Host.StartAsync();

        var response = await host.SendAsync(new { firmId = Firm }, authenticated: false);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        host.Access.Calls.Should().BeEmpty();
        host.World.Entities.Invocations.Should().BeEmpty();
    }

    [Theory(DisplayName = "095d-1b: no Write on the invoice is the uniform 404, before the firm is asked or anything is read (must fire)")]
    [InlineData(AccessRights.None)]
    [InlineData(AccessRights.Read)]
    [InlineData(AccessRights.Read | AccessRights.AppendTo)]
    public async Task NoWriteOnTheInvoice_IsUniform404(AccessRights rights)
    {
        await using var host = await Host.StartAsync();
        host.Access.Grant(InvoiceSet, InvoiceId, rights);
        host.GrantFirm(AccessRights.Read | AccessRights.AppendTo);

        var response = await host.SendAsync(new { firmId = Firm });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ReasonCode(response)).Should().Be("sdap.access.deny.record_unavailable");
        host.Access.Calls.Should().ContainSingle().Which.Should().Be(new FinAuth.AccessCall(FinAuth.AccessPath.Record, InvoiceSet, InvoiceId, HasToken: true));
        host.World.Entities.Invocations.Should().BeEmpty();
        host.World.ShouldHaveWrittenNothing();
    }

    [Theory(DisplayName = "#2822 F4: Write on the invoice without Append is the uniform 404, byte-identical to an invoice the caller cannot see, with nothing written (must fire)")]
    [InlineData(AccessRights.Write)]
    [InlineData(AccessRights.Read | AccessRights.Write)]
    [InlineData(AccessRights.Read | AccessRights.Write | AccessRights.AppendTo)]
    public async Task SetFirm_WriteWithoutAppendOnTheInvoice_IsUniform404(AccessRights rights)
    {
        // The invoice HOLDS the firm lookup (sprk_vendororg) this route sets; Dataverse would refuse this caller that update.
        await using var unseen = await Host.StartAsync();
        unseen.GrantFirm(AccessRights.Read | AccessRights.AppendTo);
        var unseenResponse = await unseen.SendAsync(new { firmId = Firm });

        await using var host = await Host.StartAsync();
        host.Access.Grant(InvoiceSet, InvoiceId, rights);
        host.GrantFirm(AccessRights.Read | AccessRights.AppendTo);

        var response = await host.SendAsync(new { firmId = Firm });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        unseenResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
        // Byte-identical once the per-request ids are set aside (they differ on every response).
        NormalisedBody(await response.Content.ReadAsStringAsync()).Should().Be(
            NormalisedBody(await unseenResponse.Content.ReadAsStringAsync()), "a caller without Append learns nothing an unseen invoice would not tell it");
        host.Access.Calls.Should().ContainSingle().Which.Should().Be(new FinAuth.AccessCall(FinAuth.AccessPath.Record, InvoiceSet, InvoiceId, HasToken: true));
        host.World.Entities.Invocations.Should().BeEmpty();
        host.World.ShouldHaveWrittenNothing();
    }

    private static string NormalisedBody(string body) =>
        System.Text.RegularExpressions.Regex.Replace(body, "\"(traceId|correlationId)\":\"[^\"]*\"", "\"$1\":\"x\"");

    [Fact(DisplayName = "#2822 F4: Write and Append on the invoice assign the firm (must not fire; control for the Append refusal)")]
    public async Task SetFirm_WriteAndAppendOnTheInvoice_Assigns()
    {
        await using var host = await Host.StartAsync();
        host.Access.Grant(InvoiceSet, InvoiceId, AccessRights.Write | AccessRights.Append);
        host.GrantFirm(AccessRights.Read | AccessRights.AppendTo);

        var response = await host.SendAsync(new { firmId = Firm, note = "confirmed" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["outcome"]!.GetValue<string>().Should().Be("assigned");
        host.World.Applied.Should().NotBeNull("the one apply went to the allocator");
    }

    [Theory(DisplayName = "095d-1b: Write on the invoice without Read AND AppendTo on the firm is 403 (must fire); with both it is assigned (must not fire)")]
    [InlineData(AccessRights.None, false)]
    [InlineData(AccessRights.Read, false)]
    [InlineData(AccessRights.AppendTo, false)]
    [InlineData(AccessRights.Read | AccessRights.AppendTo, true)]
    public async Task TheFirmNeedsReadAndAppendTo(AccessRights firmRights, bool assigned)
    {
        await using var host = await Host.StartAsync();
        host.GrantInvoiceWrite();
        host.GrantFirm(firmRights);

        var response = await host.SendAsync(new { firmId = Firm, note = "confirmed" });

        host.Access.Calls.Should().Contain(c => c.Set == FirmSet && c.Id == Firm, "the firm is asked as the caller");
        if (!assigned)
        {
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            host.World.Entities.Invocations.Should().BeEmpty();
            host.World.ShouldHaveWrittenNothing();
            return;
        }

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        json["outcome"]!.GetValue<string>().Should().Be("assigned");
        json["trackingNumber"]!.GetValue<string>().Should().Be("INV-7.1");
        json["previousTrackingNumber"]!.GetValue<string>().Should().Be("INV-7.3");
        json["rulesRerun"]!.GetValue<string>().Should().Be("pending");
        json["decisionId"]!.GetValue<Guid>().Should().Be(InvoiceAssignFirmService.DecisionIdFor(Services.Finance.InvoiceAssignFirmServiceTests.SubmissionId));
        host.World.Applied.Should().NotBeNull("the one apply went to the allocator");
        AssignFirmStoredDecision.Read(JsonNode.Parse((string)host.World.Applied!.SubmissionFields!["sprk_findingsjson"])!.AsObject())!
            .DeciderUserId.Should().Be(Decider, "the decider is the caller's systemuserid, never the request's");
    }

    [Fact(DisplayName = "095d-1b fix round 2 (K1): a caller with Write on the invoice and no AppendTo on its core record gets the IDENTICAL status and body for a linked, an unlinked, an inactive and an unknown firm (must fire)")]
    public async Task NoCoreRecordRights_IsRefusedIdentically_WhateverFirmIsNamed()
    {
        var unknown = Guid.NewGuid();
        var cases = new (string Name, Guid FirmId, Action<Host> Arrange)[]
        {
            ("linked", Firm, h => h.GrantFirm(AccessRights.Read | AccessRights.AppendTo)),
            ("unlinked", Firm, h => { h.GrantFirm(AccessRights.Read | AccessRights.AppendTo); h.World.Link = InvoiceFirmLink.NotLinked; }),
            ("inactive", Firm, h => { h.GrantFirm(AccessRights.Read | AccessRights.AppendTo); h.World.ActiveFirm = false; }),
            ("unknown to the caller (the firm filter refuses it)", unknown, _ => { }),
        };

        var seen = new List<(string Name, HttpStatusCode Status, string Body)>();
        foreach (var (name, firmId, arrange) in cases)
        {
            await using var host = await Host.StartAsync();
            host.GrantInvoiceWrite();
            host.World.CloseRights = DecisionCallerRefusal.CoreAppendToMissing;
            arrange(host);

            var response = await host.SendAsync(new { firmId });

            var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
            body.Remove("traceId");
            seen.Add((name, response.StatusCode, body.ToJsonString()));
            host.World.ShouldHaveWrittenNothing();
        }

        seen.Select(x => x.Status).Distinct().Should().ContainSingle().Which.Should().Be(HttpStatusCode.Forbidden);
        seen.Select(x => x.Body).Distinct().Should().ContainSingle("the same body whatever the firm is: " + string.Join(" | ", seen.Select(x => x.Name + "=" + x.Body)));
    }

    [Fact(DisplayName = "095d-1b fix round 3 (F1): an already-assigned invoice and a caller without the core record's rights give one status and one body for the stored firm and for another firm, equal to the body for a not-yet-assigned invoice (must fire)")]
    public async Task RepeatWithoutCoreRecordRights_IsRefusedIdentically_AsTheFirstApply()
    {
        var storedFirm = Services.Finance.InvoiceAssignFirmServiceTests.OtherFirm;
        var cases = new (string Name, Guid FirmId, bool Assigned)[]
        {
            ("assigned, names the stored firm", storedFirm, true),
            ("assigned, names another firm", Firm, true),
            ("not yet assigned", Firm, false),
        };

        var seen = new List<(string Name, HttpStatusCode Status, string Body)>();
        foreach (var (name, firmId, assigned) in cases)
        {
            await using var host = await Host.StartAsync();
            host.GrantInvoiceWrite();
            host.Access.Grant(FirmSet, firmId, AccessRights.Read | AccessRights.AppendTo);
            host.World.CloseRights = DecisionCallerRefusal.CoreAppendToMissing;
            if (assigned)
            {
                Services.Finance.InvoiceAssignFirmServiceTests.CommitStoredDecision(host.World, storedFirm);
            }

            var response = await host.SendAsync(new { firmId });

            var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
            body.Remove("traceId");
            seen.Add((name, response.StatusCode, body.ToJsonString()));
            host.World.ShouldHaveWrittenNothing();
        }

        seen.Select(x => x.Status).Distinct().Should().ContainSingle().Which.Should().Be(HttpStatusCode.Forbidden);
        seen.Select(x => x.Body).Distinct().Should().ContainSingle("the same body in all three: " + string.Join(" | ", seen.Select(x => x.Name + "=" + x.Body)));
        seen[0].Body.Should().NotContain("INV-7").And.NotContain(storedFirm.ToString("D"), "no stored decision content");
    }

    [Theory(DisplayName = "095d-1b: a body that names no firm is 400 firm_required after the invoice check and before any firm check")]
    [InlineData("{}")]
    [InlineData("""{"firmId":"00000000-0000-0000-0000-000000000000"}""")]
    public async Task NoFirmInTheBody_Is400(string body)
    {
        await using var host = await Host.StartAsync();
        host.GrantInvoiceWrite();

        var response = await host.SendRawAsync(body);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorCode(response)).Should().Be(AssignFirmCodes.FirmRequired);
        host.Access.Calls.Should().NotContain(c => c.Set == FirmSet);
        host.World.Entities.Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "095d-1b: the kill switch off is 503 ebilling.disabled after the authorization filters, and nothing is read")]
    public async Task KillSwitchOff_Is503()
    {
        await using var host = await Host.StartAsync(ebillingEnabled: false);
        host.GrantInvoiceWrite();
        host.GrantFirm(AccessRights.Read | AccessRights.AppendTo);

        var response = await host.SendAsync(new { firmId = Firm });

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ErrorCode(response)).Should().Be("ebilling.disabled");
        host.World.Entities.Invocations.Should().BeEmpty();
    }

    public static IEnumerable<object[]> RefusedKinds() => StatedCaller.RefusedKinds.Select(k => new object[] { k });

    [Theory(DisplayName = "095d-1b step 0: a flagged-external, row-less or unreadable caller is refused as the uniform 404 before any rights call")]
    [MemberData(nameof(RefusedKinds))]
    public async Task StepZero_RefusesBeforeAnyRightsCall(StepZeroCallerKind kind)
    {
        await using var host = await Host.StartAsync();
        host.GrantInvoiceWrite();
        host.GrantFirm(AccessRights.Read | AccessRights.AppendTo);
        host.StepZero.Kind = kind;

        var response = await host.SendAsync(new { firmId = Firm });

        await host.StepZero.AssertRefusedAsync(response, kind, uniformNotFound: true);
        host.Access.Calls.Should().BeEmpty();
        host.World.Entities.Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "095d-1b: an unproven caller identity is 403 ebilling.decider.unresolved and nothing is read")]
    public async Task DeciderUnresolved_Is403()
    {
        await using var host = await Host.StartAsync();
        host.GrantInvoiceWrite();
        host.GrantFirm(AccessRights.Read | AccessRights.AppendTo);
        host.Probe.CallerSystemUserId = null; // the test filter lets the call pass; the real one may answer first (#5067)

        var response = await host.SendAsync(new { firmId = Firm });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ReasonCode(response)).Should().Be(AssignFirmCodes.DeciderUnresolved, "a 403 carries its code as reasonCode (ProblemDetailsHelper.Forbidden, as approve)");
        host.World.Entities.Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "#5028: a set firm whose 'who is the caller' question Dataverse did not answer is 503 try again, and nothing is read")]
    public async Task DeciderNotAnswered_Is503()
    {
        await using var host = await Host.StartAsync();
        host.GrantInvoiceWrite();
        host.GrantFirm(AccessRights.Read | AccessRights.AppendTo);
        host.Probe.IdentityNotAnswered = true;

        var response = await host.SendAsync(new { firmId = Firm });

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ErrorCode(response)).Should().Be(AssignFirmCodes.CheckUnavailable);
        host.World.Entities.Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "095d-1b: the service's refusals reach the caller with their status and stable code (not linked 403, not held 409, gone 404 uniform)")]
    public async Task ServiceRefusals_KeepTheirStatusAndCode()
    {
        await using (var notLinked = await Host.StartAsync())
        {
            notLinked.GrantInvoiceWrite();
            notLinked.GrantFirm(AccessRights.Read | AccessRights.AppendTo);
            notLinked.World.Link = InvoiceFirmLink.NotLinked;
            var response = await notLinked.SendAsync(new { firmId = Firm });
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await ReasonCode(response)).Should().Be(InvoiceSubmissionErrors.FirmNotLinked);
        }

        await using (var notHeld = await Host.StartAsync())
        {
            notHeld.GrantInvoiceWrite();
            notHeld.GrantFirm(AccessRights.Read | AccessRights.AppendTo);
            notHeld.World.Invoice![InvoiceFirmHold.InvoiceHoldColumn] = null;
            notHeld.World.Submission[InvoiceSubmissionPersister.SubmissionReasonCode] = null;
            notHeld.World.Submission[InvoiceSubmissionPersister.SubmissionFindingsJson] = """{"trackingNumber":"INV-7.3"}""";
            var response = await notHeld.SendAsync(new { firmId = Firm });
            response.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await ErrorCode(response)).Should().Be(AssignFirmCodes.NotHeld);
            notHeld.World.ShouldHaveWrittenNothing();
        }

        await using (var gone = await Host.StartAsync())
        {
            gone.GrantInvoiceWrite();
            gone.GrantFirm(AccessRights.Read | AccessRights.AppendTo);
            gone.World.Invoice = null;
            var response = await gone.SendAsync(new { firmId = Firm });
            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await ReasonCode(response)).Should().Be("sdap.access.deny.record_unavailable");
        }
    }

    [Fact(DisplayName = "095d-1c: a record that fails after the apply is 503 with errorCode incomplete, failedStep and the fixed sentence only - no id, no exception text, never 200")]
    public async Task RecordFailsAfterTheApply_Is503Incomplete_WithTheStepOnly()
    {
        await using var host = await Host.StartAsync();
        host.GrantInvoiceWrite();
        host.GrantFirm(AccessRights.Read | AccessRights.AppendTo);
        host.World.OnRecord = _ => throw new TimeoutException("secret socket text");

        var response = await host.SendAsync(new { firmId = Firm });

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;
        json["errorCode"]!.GetValue<string>().Should().Be(AssignFirmCodes.Incomplete);
        json["failedStep"]!.GetValue<string>().Should().Be("record");
        json["detail"]!.GetValue<string>().Should().Be("The firm was set, but its decision was not recorded. Repeat the request to finish it.");
        body.Should().NotContain("secret")
            .And.NotContain(InvoiceId.ToString())
            .And.NotContain(Services.Finance.InvoiceAssignFirmServiceTests.SubmissionId.ToString())
            .And.NotContain(InvoiceAssignFirmService.DecisionIdFor(Services.Finance.InvoiceAssignFirmServiceTests.SubmissionId).ToString())
            .And.NotContain("INV-7.");
        json["decisionId"].Should().BeNull();
        host.World.Applied.Should().NotBeNull("the apply was sent before the record");
    }

    // ── Host ──

    private static async Task<string?> ErrorCode(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["errorCode"]?.GetValue<string>();

    private static async Task<string?> ReasonCode(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["reasonCode"]?.GetValue<string>();

    private sealed class Host : IAsyncDisposable
    {
        private WebApplication _app = null!;
        private HttpClient _client = null!;

        public StatedCaller StepZero { get; private set; } = null!;
        public World World { get; } = new();
        public FinAuth.RecordingAccessDataSource Access { get; } = new();
        public FinAuth.RecordingPrivilegeProbe Probe { get; } = new();

        public static async Task<Host> StartAsync(bool ebillingEnabled = true)
        {
            var host = new Host();
            host.Probe.CallerSystemUserId = Decider;
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders();
            builder.Services
                .AddAuthentication(o =>
                {
                    o.DefaultAuthenticateScheme = FinanceAuthzTestAuthHandler.SchemeName;
                    o.DefaultChallengeScheme = FinanceAuthzTestAuthHandler.SchemeName;
                })
                .AddScheme<AuthenticationSchemeOptions, FinanceAuthzTestAuthHandler>(FinanceAuthzTestAuthHandler.SchemeName, _ => { });
            builder.Services.AddAuthorization();
            host.StepZero = StatedCaller.Register(builder.Services);
            builder.Services.AddOptions<EbillingOptions>().Configure(o => o.Enabled = ebillingEnabled);

            // The REAL authorization stack, substituted only at the access-data boundary.
            builder.Services.AddSingleton<IAccessDataSource>(host.Access);
            builder.Services.AddScoped<IAuthorizationRule, OperationAccessRule>();
            builder.Services.AddScoped<AuthorizationService>();
            builder.Services.AddSingleton<CallerRecordAccessProbe>(host.Probe);

            // The REAL Set-firm service over the in-memory world.
            builder.Services.AddScoped(_ => host.World.Service());
            // The file's other routes bind InvoiceApprovalService (inferred from the container); never called here.
            builder.Services.AddScoped(sp => new Services.Finance.ApprovalWorld().Service(InvoiceApprovalService.DecideCheck(
                sp.GetRequiredService<AuthorizationService>(), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance)));

            builder.WebHost.UseTestServer();
            host._app = builder.Build();
            host._app.UseRouting();
            host._app.UseAuthentication();
            host._app.UseAuthorization();
            host._app.MapInvoiceApprovalEndpoints();
            await host._app.StartAsync();
            host._client = host._app.GetTestClient();
            return host;
        }

        // Write AND Append: the invoice holds the firm lookup this route sets (uac-r2 #2822 F4).
        public void GrantInvoiceWrite() => Access.Grant(InvoiceSet, InvoiceId, AccessRights.Read | AccessRights.Write | AccessRights.Append);

        public void GrantFirm(AccessRights rights) => Access.Grant(FirmSet, Firm, rights);

        public Task<HttpResponseMessage> SendAsync(object body, bool authenticated = true) =>
            Send(JsonContent.Create(body), authenticated);

        public Task<HttpResponseMessage> SendRawAsync(string body) =>
            Send(new StringContent(body, System.Text.Encoding.UTF8, "application/json"), authenticated: true);

        private Task<HttpResponseMessage> Send(HttpContent content, bool authenticated)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"/api/finance/invoices/{InvoiceId}/firm") { Content = content };
            if (authenticated)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");
                request.Headers.Add(FinanceAuthzTestAuthHandler.CallerHeader, "present");
            }

            return _client.SendAsync(request);
        }

        public async ValueTask DisposeAsync()
        {
            _client?.Dispose();
            if (_app is not null)
            {
                await _app.StopAsync();
                await _app.DisposeAsync();
            }
        }
    }
}
