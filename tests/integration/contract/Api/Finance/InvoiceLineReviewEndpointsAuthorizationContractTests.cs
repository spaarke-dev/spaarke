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
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Core.Auth.Rules;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Finance;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Ai.Membership.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Coding;
using Sprk.Bff.Api.Services.Finance.Models;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Services.Signals;
using Xunit;
using ProcedureBannerWorld = Sprk.Bff.Api.Tests.Services.Finance.Procedures.ProcedureBannerWorld;
using FinAuth = Sprk.Bff.Api.Tests.Api.Finance.FinanceEndpointsAuthorizationContractTests;

namespace Sprk.Bff.Api.Tests.Api.Finance;

/// <summary>
/// The Invoice Review read route and the three line-decision routes through the REAL <c>MapInvoiceLineReviewEndpoints</c>,
/// <see cref="FinanceAuthorizationFilter"/>, <see cref="AuthorizationService"/> and <see cref="EbillingEnabledFilter"/> (ebilling-r1 task 100,
/// FR-31, ADR-008, ADR-019, D-77): 401 unauthenticated, 403 for a caller without the right on the invoice (the core-record access guard), the stable
/// <c>ebilling.disabled</c> 503, 409 when the invoice is not In Review, the uniform 404 for a line that is not the invoice's, and the stable
/// <c>errorCode</c> of each 400.
/// </summary>
/// <remarks>
/// The substitution is at the access-data boundary (a recording fake answering "what may this caller do to record X of set S") and at
/// <see cref="IGenericEntityService"/> under the REAL services, with a STRICT mock: a denied request is shown to read nothing and write nothing.
/// The services' own behaviour is <c>InvoiceReviewReadServiceTests</c> and <c>InvoiceLineDecisionServiceTests</c>.
/// <para><b>Seeding proof (task 100 acceptance).</b> <c>Denied_WithoutTheRight_ReadsAndWritesNothing</c> fails when the route filter is removed from
/// a route: the request reaches the service, the strict Dataverse mock throws, and the status is not 403. Recorded in
/// <c>projects/ebilling-r1/notes/100-review-read-model.md</c>.</para>
/// </remarks>
public sealed class InvoiceLineReviewEndpointsAuthorizationContractTests
{
    private const string InvoiceSet = "sprk_invoices"; // FinanceAuthorizationFilter.InvoiceEntitySet

    private static readonly Guid InvoiceId = Guid.Parse("20000000-0000-4000-8000-0000000000a1");
    private static readonly Guid LineId = Guid.Parse("20000000-0000-4000-8000-0000000000b1");
    private static readonly Guid Decider = Guid.Parse("20000000-0000-4000-8000-0000000000c1");

    private static string Read => $"/api/finance/invoices/{InvoiceId}/review";

    private static string Single(Guid? line = null) => $"/api/finance/invoices/{InvoiceId}/lines/{line ?? LineId}/decision";

    private static string Multi => $"/api/finance/invoices/{InvoiceId}/lines/decisions";

    private static string Clean => $"/api/finance/invoices/{InvoiceId}/lines/accept-clean";

    private static string Add => $"/api/finance/invoices/{InvoiceId}/lines";

    /// <summary>A well-formed Add line body (task 164): an Expense line, so no timekeeper resolution.</summary>
    private static object AddBody(string? reason = "Missing from the bill", string? costType = "expense") => new
    {
        requestId = Guid.NewGuid(),
        costType,
        date = "2026-10-01",
        amount = 50m,
        expenseCode = "E101",
        description = "Courier",
        reason,
    };

    /// <summary>One request per route, with a body that is valid for it.</summary>
    public static IEnumerable<object[]> Routes() =>
    [
        ["GET", Read, null!],
        ["POST", Single(), new { decisionId = Guid.NewGuid(), action = "accept" }],
        ["POST", Multi, new { decisionId = Guid.NewGuid(), action = "accept", lines = new[] { new { lineId = LineId } } }],
        ["POST", Clean, new { decisionId = Guid.NewGuid() }],
        ["POST", Add, AddBody()],
    ];

    public static IEnumerable<object[]> DecideRoutes() => Routes().Skip(1);

    // =========================================================================================
    // Authorization (ADR-008)
    // =========================================================================================

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task Unauthenticated_Returns401_AndReadsNothing(string method, string url, object? body)
    {
        await using var host = await Host.StartAsync();

        var response = await host.SendAsync(Request(method, url, body, authenticated: false));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        host.Access.Calls.Should().BeEmpty();
        host.Entities.VerifyNoOtherCalls();
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task Denied_WithoutTheRight_ReadsAndWritesNothing(string method, string url, object? body)
    {
        // The core-record access guard: a caller with no right on the invoice (which inherits from its core record) is refused before any service runs.
        await using var host = await Host.StartAsync();

        var response = await host.SendAsync(Request(method, url, body));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        host.Access.Calls.Should().ContainSingle()
            .Which.Should().Be(new FinAuth.AccessCall(FinAuth.AccessPath.Record, InvoiceSet, InvoiceId, HasToken: true));
        host.Entities.VerifyNoOtherCalls();
        host.Probe.SystemUserIdCalls.Should().Be(0);
    }

    public static IEnumerable<object[]> RoutesRefused() => StatedCaller.Cross(Routes(), StatedCaller.RefusedKinds);

    public static IEnumerable<object[]> RoutesInternal() => StatedCaller.Cross(Routes(), StatedCaller.InternalKinds);

    [Theory(DisplayName = "Task 099 must-fire: /review and every line-decision route refuse a flagged-external, row-less or unreadable caller with 403, before any rights call, even one holding Read and Write")]
    [MemberData(nameof(RoutesRefused))]
    public async Task StepZero_RefusesBeforeAnyRightsCallOrRead(string method, string url, object? body, StepZeroCallerKind kind)
    {
        await using var host = await Host.StartAsync();
        host.Access.Grant(InvoiceSet, InvoiceId, AccessRights.Read | AccessRights.Write | AccessRights.Append);
        host.StepZero.Kind = kind;

        var response = await host.SendAsync(Request(method, url, body));

        await host.StepZero.AssertRefusedAsync(response, kind, uniformNotFound: false);
        host.Access.Calls.Should().BeEmpty();
        host.Entities.VerifyNoOtherCalls();
        host.Probe.SystemUserIdCalls.Should().Be(0);
    }

    [Theory(DisplayName = "Task 099 must-not-fire: /review and every line-decision route with a flag that reads false or blank reach the record check as before")]
    [MemberData(nameof(RoutesInternal))]
    public async Task StepZero_AdmitsAnInternalCaller(string method, string url, object? body, StepZeroCallerKind kind)
    {
        await using var host = await Host.StartAsync();
        host.StepZero.Kind = kind;

        var response = await host.SendAsync(Request(method, url, body));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        host.Access.Calls.Should().ContainSingle()
            .Which.Should().Be(new FinAuth.AccessCall(FinAuth.AccessPath.Record, InvoiceSet, InvoiceId, HasToken: true));
        host.Entities.VerifyNoOtherCalls();
    }

    [Theory]
    [MemberData(nameof(DecideRoutes))]
    public async Task DecideRoutes_NeedWrite_ReadAloneIsNotEnough(string method, string url, object? body)
    {
        await using var host = await Host.StartAsync();
        host.Access.Grant(InvoiceSet, InvoiceId, AccessRights.Read);

        var response = await host.SendAsync(Request(method, url, body));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        host.Entities.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ReadRoute_NeedsRead_WriteAloneIsNotEnough()
    {
        await using var host = await Host.StartAsync();
        host.Access.Grant(InvoiceSet, InvoiceId, AccessRights.Write | AccessRights.Append);

        var response = await host.SendAsync(Request("GET", Read, null));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        host.Entities.VerifyNoOtherCalls();
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task RightOnAnotherInvoice_IsNotRightOnThisOne_AndAQueryIdCannotSubstitute(string method, string url, object? body)
    {
        await using var host = await Host.StartAsync();
        var decoy = Guid.NewGuid();
        host.Access.Grant(InvoiceSet, decoy, AccessRights.Read | AccessRights.Write);

        var response = await host.SendAsync(Request(method, url + $"?invoiceId={decoy}", body));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        host.Access.Calls.Should().ContainSingle().Which.Id.Should().Be(InvoiceId);
        host.Entities.VerifyNoOtherCalls();
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task FailedRightsCheck_IsDenied_NeverPassedThrough(string method, string url, object? body)
    {
        await using var host = await Host.StartAsync();
        host.Access.ThrowOnEveryCall = new InvalidOperationException("Dataverse unreachable");

        var response = await host.SendAsync(Request(method, url, body));

        response.StatusCode.Should().BeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.ServiceUnavailable);
        host.Entities.VerifyNoOtherCalls();
    }

    // =========================================================================================
    // The eBilling kill switch (ADR-018): after authorization, never instead of it
    // =========================================================================================

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task FlagOff_AuthorizedCaller_Gets503EbillingDisabled_AndReadsNothing(string method, string url, object? body)
    {
        await using var host = await Host.StartAsync(ebillingEnabled: false);
        host.GrantAll();

        var response = await host.SendAsync(Request(method, url, body));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["errorCode"]!.GetValue<string>().Should().Be("ebilling.disabled");
        host.Entities.VerifyNoOtherCalls();
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task FlagOff_UnauthorizedCaller_StillGets403(string method, string url, object? body)
    {
        await using var host = await Host.StartAsync(ebillingEnabled: false);

        var response = await host.SendAsync(Request(method, url, body));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // =========================================================================================
    // Decisions: status and stable code of each refusal
    // =========================================================================================

    [Fact]
    public async Task Decide_NotInReview_Returns409_ForEveryDecideRoute()
    {
        foreach (var route in DecideRoutes())
        {
            await using var host = await Host.StartAsync();
            host.GrantAll();
            host.Invoice = InvoiceRow(InvoiceStatusCodes.Approved);

            var response = await host.SendAsync(Request((string)route[0], (string)route[1], route[2]));

            response.StatusCode.Should().Be(HttpStatusCode.Conflict, (string)route[1]);
            (await ErrorCode(response)).Should().Be("ebilling.invoice.not_in_review");
            host.Writes.Should().Be(0);
        }
    }

    [Fact]
    public async Task Decide_ALineThatIsNotTheInvoices_Returns404Uniform_AndWritesNothing()
    {
        await using var host = await Host.StartAsync();
        host.GrantAll();
        host.Invoice = InvoiceRow(InvoiceStatusCodes.InReview);
        host.Lines.Add(LineRow(LineId, InvoiceLineStatus.Flagged));
        var foreign = Guid.NewGuid();

        var response = await host.SendAsync(Request("POST", Single(foreign), new { decisionId = Guid.NewGuid(), action = "accept" }));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain(foreign.ToString());
        JsonNode.Parse(body)!["reasonCode"]!.GetValue<string>().Should().Be("sdap.access.deny.record_unavailable");
        host.Writes.Should().Be(0);

        var multi = await host.SendAsync(Request(
            "POST", Multi, new { decisionId = Guid.NewGuid(), action = "accept", lines = new[] { new { lineId = LineId }, new { lineId = foreign } } }));
        multi.StatusCode.Should().Be(HttpStatusCode.NotFound, "one foreign line refuses the whole request");
        host.Writes.Should().Be(0);
    }

    [Fact]
    public async Task Decide_APendingLine_Returns409_WithItsCode()
    {
        await using var host = await Host.StartAsync();
        host.GrantAll();
        host.Invoice = InvoiceRow(InvoiceStatusCodes.InReview);
        host.Lines.Add(LineRow(LineId, InvoiceLineStatus.Pending));

        var response = await host.SendAsync(Request("POST", Single(), new { decisionId = Guid.NewGuid(), action = "accept" }));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ErrorCode(response)).Should().Be("ebilling.line.pending");
        host.Writes.Should().Be(0);
    }

    [Theory]
    [InlineData("reduce", null, 50, "ebilling.line.reason_required")]
    [InlineData("disallow", null, null, "ebilling.line.reason_required")]
    [InlineData("reduce", "Too high", null, "ebilling.line.amount_required")]
    [InlineData("accept", null, 50, "ebilling.line.amount_not_allowed")]
    [InlineData("settle", null, null, "ebilling.request.invalid")]
    [InlineData(null, null, null, "ebilling.request.invalid")]
    public async Task Decide_InvalidRequests_Return400_WithStableCodes_BeforeAnyRead(string? action, string? reason, int? amount, string code)
    {
        await using var host = await Host.StartAsync();
        host.GrantAll();

        var response = await host.SendAsync(Request("POST", Single(), new { decisionId = Guid.NewGuid(), action, reason, approvedAmount = amount }));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorCode(response)).Should().Be(code);
        host.Entities.VerifyNoOtherCalls();
    }

    // ── Task 095f-2d1 (EB-D-236): the optional line-decision note ──

    public static IEnumerable<object[]> RefusedNotes() =>
    [
        ["single", "accept", new string('x', 2001), "ebilling.note_too_long"],
        ["single", "reduce", new string('x', 2001), "ebilling.note_too_long"],
        ["single", "disallow", "Please see\u0007 this", "ebilling.note_invalid_characters"],
        ["multi", "accept", new string('x', 2001), "ebilling.note_too_long"],
        ["multi", "reduce", "Escape \u001b[31m", "ebilling.note_invalid_characters"],
        ["multi", "disallow", "Please see\u0007 this", "ebilling.note_invalid_characters"],
    ];

    private static object NoteBody(string route, string action, string? note) => route == "single"
        ? new { decisionId = Guid.NewGuid(), action, reason = "Rate above the card", approvedAmount = action == "reduce" ? (decimal?)50m : null, note }
        : new { decisionId = Guid.NewGuid(), action, reason = "Rate above the card", lines = new[] { new { lineId = LineId, approvedAmount = action == "reduce" ? (decimal?)50m : null } }, note };

    [Theory(DisplayName = "095f-2d1: a line-decision note over 2000 characters or holding a control character is a coded 400 on the single-line and multi-line routes, before any read or write, never echoed")]
    [MemberData(nameof(RefusedNotes))]
    public async Task Decide_RefusedNote_Returns400_WithItsCode_BeforeAnyRead(string route, string action, string note, string code)
    {
        await using var host = await Host.StartAsync();
        host.GrantAll();

        var response = await host.SendAsync(Request("POST", route == "single" ? Single() : Multi, NoteBody(route, action, note)));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorCode(response)).Should().Be(code);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("Please see").And.NotContain("xxxx", "the refusal never echoes the note");
        host.Entities.VerifyNoOtherCalls();
        host.Writes.Should().Be(0);
    }

    [Theory(DisplayName = "095f-2d1: a valid note (2000 characters; newline and tab) is accepted by both routes: it is not a 400 and the request reaches the invoice read (here: 409 not in review)")]
    [InlineData("single", "accept", 2000)]
    [InlineData("single", "reduce", 1)]
    [InlineData("multi", "disallow", 2000)]
    [InlineData("multi", "reduce", 1)]
    public async Task Decide_ValidNote_IsAccepted_AndReachesTheRead(string route, string action, int length)
    {
        await using var host = await Host.StartAsync();
        host.GrantAll();
        host.Invoice = InvoiceRow(InvoiceStatusCodes.Approved);
        var note = ("a\nb\tc\r\n" + new string('x', 2000))[..length];

        var response = await host.SendAsync(Request("POST", route == "single" ? Single() : Multi, NoteBody(route, action, note)));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ErrorCode(response)).Should().Be("ebilling.invoice.not_in_review");
        host.Writes.Should().Be(0);
    }

    [Fact(DisplayName = "095f-2d1: the request bodies bind a JSON 'note' (camelCase), and a body with none binds null")]
    public void RequestBodies_BindTheNote()
    {
        var web = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var id = Guid.NewGuid();

        var single = System.Text.Json.JsonSerializer.Deserialize<SingleLineDecisionRequest>($$"""{"decisionId":"{{id}}","action":"reduce","reason":"r","approvedAmount":5,"note":"n1"}""", web);
        var multi = System.Text.Json.JsonSerializer.Deserialize<MultiLineDecisionRequest>($$"""{"decisionId":"{{id}}","action":"accept","lines":[{"lineId":"{{LineId}}"}],"note":"n2"}""", web);
        var none = System.Text.Json.JsonSerializer.Deserialize<SingleLineDecisionRequest>($$"""{"decisionId":"{{id}}","action":"accept"}""", web);

        single!.Note.Should().Be("n1");
        multi!.Note.Should().Be("n2");
        none!.Note.Should().BeNull();
    }

    [Fact(DisplayName = "095f-2d1 must-not-fire: Accept all Clean takes no note - a body that carries one (even a refusable one) is ignored, not refused")]
    public async Task AcceptClean_IgnoresANote()
    {
        await using var host = await Host.StartAsync();
        host.GrantAll();
        host.Invoice = InvoiceRow(InvoiceStatusCodes.InReview);

        var response = await host.SendAsync(Request("POST", Clean, new { decisionId = Guid.NewGuid(), note = "Please see\u0007 this" }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        host.Writes.Should().Be(0);
    }

    [Fact]
    public async Task Decide_AmountOutsideTheRange_Returns400()
    {
        await using var host = await Host.StartAsync();
        host.GrantAll();
        host.Invoice = InvoiceRow(InvoiceStatusCodes.InReview);
        host.Lines.Add(LineRow(LineId, InvoiceLineStatus.Flagged, amount: 100m));

        var response = await host.SendAsync(Request("POST", Single(), new { decisionId = Guid.NewGuid(), action = "reduce", reason = "r", approvedAmount = 100 }));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorCode(response)).Should().Be("ebilling.line.amount_out_of_range");
        host.Writes.Should().Be(0);
    }

    [Fact]
    public async Task Decide_WithAnUnprovenIdentity_Returns403_AndReadsNothing()
    {
        await using var host = await Host.StartAsync();
        host.GrantAll();
        host.Probe.CallerSystemUserId = null; // the test filter lets the call pass; the real one may answer first (#5067)

        var response = await host.SendAsync(Request("POST", Single(), new { decisionId = Guid.NewGuid(), action = "accept" }));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["reasonCode"]!.GetValue<string>().Should().Be("ebilling.decider.unresolved");
        host.Entities.VerifyNoOtherCalls();
    }

    [Theory(DisplayName = "Task 164: Add line refuses a malformed body with 400 and its stable code before any read or the decider lookup")]
    [InlineData(null, "expense", "ebilling.line.reason_required")]
    [InlineData("Missing from the bill", "settlement", "ebilling.line_add.invalid")]
    public async Task AddLine_InvalidRequests_Return400_BeforeAnyRead(string? reason, string? costType, string code)
    {
        await using var host = await Host.StartAsync();
        host.GrantAll();

        var response = await host.SendAsync(Request("POST", Add, AddBody(reason, costType)));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorCode(response)).Should().Be(code);
        host.Entities.VerifyNoOtherCalls();
        host.Probe.SystemUserIdCalls.Should().Be(0);
    }

    [Fact(DisplayName = "Task 164: Add line with an unproven identity is 403 and reads nothing")]
    public async Task AddLine_WithAnUnprovenIdentity_Returns403_AndReadsNothing()
    {
        await using var host = await Host.StartAsync();
        host.GrantAll();
        host.Probe.CallerSystemUserId = null; // the test filter lets the call pass; the real one may answer first (#5067)

        var response = await host.SendAsync(Request("POST", Add, AddBody()));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["reasonCode"]!.GetValue<string>().Should().Be("ebilling.decider.unresolved");
        host.Entities.VerifyNoOtherCalls();
    }

    [Theory(DisplayName = "#5028: a line decision whose 'who is the caller' question Dataverse did not answer is 503 try again, and nothing is read")]
    [MemberData(nameof(DecideRoutes))]
    public async Task DecideRoutes_WhenTheIdentityIsNotAnswered_Return503_AndReadNothing(string method, string url, object? body)
    {
        await using var host = await Host.StartAsync();
        host.GrantAll();
        host.Probe.IdentityNotAnswered = true;

        var response = await host.SendAsync(Request(method, url, body));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["errorCode"]!.GetValue<string>().Should().Be(LineDecisionCodes.CheckUnavailable);
        host.Entities.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Decide_TheDeciderIsTheCallersOwnSystemUser_NeverTheBody()
    {
        await using var host = await Host.StartAsync();
        host.GrantAll();
        host.Invoice = InvoiceRow(InvoiceStatusCodes.InReview);

        // Accept all Clean over an invoice with no Clean line: 200, nothing written; the identity was asked for exactly once, from the caller's token.
        var response = await host.SendAsync(Request("POST", Clean, new { decisionId = Guid.NewGuid(), decidedBy = Guid.NewGuid() }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        json["lines"]!.AsArray().Should().BeEmpty();
        host.Probe.SystemUserIdCalls.Should().Be(1);
        host.Writes.Should().Be(0);
    }

    // =========================================================================================
    // The read route
    // =========================================================================================

    [Fact]
    public async Task Read_AuthorizedCaller_Gets200_WithTheModel()
    {
        await using var host = await Host.StartAsync();
        host.Access.Grant(InvoiceSet, InvoiceId, AccessRights.Read);
        host.Invoice = InvoiceRow(InvoiceStatusCodes.InReview);
        host.Lines.Add(LineRow(LineId, InvoiceLineStatus.Pending));

        var response = await host.SendAsync(Request("GET", Read, null));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        json["header"]!["status"]!.GetValue<string>().Should().Be("InReview");
        json["lines"]!.AsArray().Should().ContainSingle().Which!["statusLabel"]!.GetValue<string>().Should().Be("Processing");
        json["flags"]!["canRead"]!.GetValue<bool>().Should().BeTrue();
        json["flags"]!["canDecide"]!.GetValue<bool>().Should().BeFalse("Read alone does not decide");
    }

    [Fact]
    public async Task Read_InvoiceDeletedAfterTheCheck_Returns404Uniform()
    {
        await using var host = await Host.StartAsync();
        host.Access.Grant(InvoiceSet, InvoiceId, AccessRights.Read);
        host.Invoice = null;

        var response = await host.SendAsync(Request("GET", Read, null));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain(InvoiceId.ToString());
        JsonNode.Parse(body)!["reasonCode"]!.GetValue<string>().Should().Be("sdap.access.deny.record_unavailable");
    }

    [Theory(DisplayName = "Task 113 route wiring: an admitted internal caller of an open invoice with a firm and stored findings gets procedureChange in the JSON; the same invoice decided gets none")]
    [InlineData(StepZeroCallerKind.FlagFalse)]
    [InlineData(StepZeroCallerKind.FlagBlank)]
    public async Task Read_InternalCaller_OpenInvoiceWithAFirmAndFindings_CarriesTheProcedureChange(StepZeroCallerKind kind)
    {
        // The route passes step 0's verdict to the service; a route that passed none (null) would omit the member.
        var (host, invoiceId) = await BannerHostAsync(kind, InvoiceStatusCodes.InReview);
        await using var _ = host;

        var response = await host.SendAsync(Request("GET", $"/api/finance/invoices/{invoiceId}/review", null));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        json["procedureChange"]!.ToJsonString().Should().Be(
            """{"state":"Changed","text":"The procedures that apply to this invoice have changed; re-check to apply them."}""");

        // Must-not-fire control: the same rows on a decided invoice carry no member, so the member above is the banner's, not a default.
        var (decided, decidedId) = await BannerHostAsync(kind, InvoiceStatusCodes.Approved);
        await using var _2 = decided;
        var control = await decided.SendAsync(Request("GET", $"/api/finance/invoices/{decidedId}/review", null));
        control.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonNode.Parse(await control.Content.ReadAsStringAsync())!.AsObject().ContainsKey("procedureChange").Should().BeFalse();
    }

    /// <summary>
    /// A host whose invoice (id derived from its own submission, so the review reads that submission) has a firm, one matter, two dated Fee lines and
    /// stored findings that carry the snapshot of the Procedure rows as they stood; a rule was switched off since, so the banner reads Changed.
    /// </summary>
    private static async Task<(Host Host, Guid InvoiceId)> BannerHostAsync(StepZeroCallerKind kind, int status)
    {
        var banner = new ProcedureBannerWorld();
        var (_, _, rule, _) = banner.Simple("RATE-1");
        var findings = await banner.StoredFindingsAsync();
        banner.ExcludeRule(ProcedureBannerWorld.M, rule);

        var submissionId = Guid.Parse("20000000-0000-4000-8000-0000000000d1");
        var invoiceId = Sprk.Bff.Api.Services.Finance.Submission.InvoiceSubmissionPersister.InvoiceIdFor(submissionId);
        var host = await Host.StartAsync();
        host.StepZero.Kind = kind;
        host.BannerEntities = banner.Entities.Object;
        host.Access.Grant(InvoiceSet, invoiceId, AccessRights.Read);
        host.Invoice = new Entity("sprk_invoice", invoiceId)
        {
            ["statuscode"] = new OptionSetValue(status),
            ["sprk_totalamount"] = new Money(100m),
            ["sprk_invoicedate"] = new DateTime(2026, 3, 15, 0, 0, 0, DateTimeKind.Utc),
            ["sprk_vendororg"] = new EntityReference("sprk_organization", ProcedureBannerWorld.F),
            ["sprk_matter"] = new EntityReference("sprk_matter", ProcedureBannerWorld.M),
        };
        foreach (var (sequence, date) in new[] { (1, new DateTime(2026, 2, 15, 0, 0, 0, DateTimeKind.Utc)), (2, new DateTime(2026, 3, 15, 0, 0, 0, DateTimeKind.Utc)) })
        {
            var line = LineRow(Guid.NewGuid(), InvoiceLineStatus.Flagged);
            line["sprk_linesequence"] = sequence;
            line["sprk_eventdate"] = date;
            host.Lines.Add(line);
        }

        host.Submission = new Entity("sprk_invoicesubmission", submissionId) { ["sprk_findingsjson"] = findings, ["sprk_trackingnumber"] = "TRK-1" };
        return (host, invoiceId);
    }

    // =========================================================================================
    // Host
    // =========================================================================================

    private static async Task<string?> ErrorCode(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["errorCode"]?.GetValue<string>();

    private static Entity InvoiceRow(int status) => new("sprk_invoice", InvoiceId)
    {
        ["statuscode"] = new OptionSetValue(status),
        ["sprk_totalamount"] = new Money(100m),
        ["sprk_project"] = new EntityReference("sprk_project", Guid.NewGuid()),
    };

    private static Entity LineRow(Guid id, InvoiceLineStatus status, decimal amount = 100m) => new("sprk_billingevent", id)
    {
        ["sprk_invoice"] = new EntityReference("sprk_invoice", InvoiceId),
        ["sprk_linesequence"] = 1,
        ["sprk_costtype"] = new OptionSetValue((int)InvoiceLineCostType.Fee),
        ["sprk_amount"] = new Money(amount),
        ["sprk_linestatus"] = new OptionSetValue((int)status),
        ["versionnumber"] = 7L,
    };

    private static HttpRequestMessage Request(string method, string url, object? body, bool authenticated = true)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (authenticated)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");
            request.Headers.Add(FinanceAuthzTestAuthHandler.CallerHeader, "present");
        }

        return request;
    }

    private sealed class Host : IAsyncDisposable
    {
        /// <summary>The step-0 caller (task 099); internal unless a test changes <see cref="StatedCaller.Kind"/>.</summary>
        public StatedCaller StepZero { get; private set; } = null!;

        private WebApplication _app = null!;
        private HttpClient _client = null!;
        private int _writes;

        public FinAuth.RecordingAccessDataSource Access { get; } = new();
        public FinAuth.RecordingPrivilegeProbe Probe { get; } = new() { CallerSystemUserId = Decider };
        public Mock<IGenericEntityService> Entities { get; } = new(MockBehavior.Strict);
        public Entity? Invoice { get; set; }
        public List<Entity> Lines { get; } = [];

        /// <summary>The invoice's own submission row (task 113: its stored findings are what the Procedure-change banner compares); none by default.</summary>
        public Entity? Submission { get; set; }

        /// <summary>Task 113: the Dataverse the banner's Procedure resolver reads (an in-memory double that evaluates queries); the strict one above by default.</summary>
        public IGenericEntityService? BannerEntities { get; set; }

        /// <summary>How many writes (line updates, transactions) reached Dataverse.</summary>
        public int Writes => _writes;

        public static async Task<Host> StartAsync(bool ebillingEnabled = true)
        {
            var host = new Host();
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
            host.StepZero = StatedCaller.Register(builder.Services); // task 099: every /api/finance route runs step 0
            builder.Services.AddOptions<EbillingOptions>().Configure(o => o.Enabled = ebillingEnabled);

            // The REAL authorization stack, substituted only at the access-data boundary.
            builder.Services.AddSingleton<IAccessDataSource>(host.Access);
            builder.Services.AddScoped<IAuthorizationRule, OperationAccessRule>();
            builder.Services.AddScoped<AuthorizationService>();
            builder.Services.AddSingleton<CallerRecordAccessProbe>(host.Probe);

            // The REAL services over a strict Dataverse seam that answers reads from the fixture and counts writes.
            host.Entities
                .Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression q, CancellationToken _) => Task.FromResult(q.EntityName switch
                {
                    "sprk_invoice" => new EntityCollection(host.Invoice is null ? [] : [host.Invoice]),
                    "sprk_billingevent" => new EntityCollection(host.Lines.ToList()),
                    "sprk_invoicesubmission" => new EntityCollection(host.Submission is null ? [] : [host.Submission]),
                    _ => new EntityCollection(),
                }));
            host.Entities
                .Setup(e => e.BulkUpdateIfRowVersionsMatchAsync(
                    It.IsAny<string>(), It.IsAny<List<(Guid id, Dictionary<string, object> fields, long rowVersion)>>(), It.IsAny<CancellationToken>()))
                .Returns(() => { Interlocked.Increment(ref host._writes); return Task.CompletedTask; });
            host.Entities
                .Setup(e => e.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
                .Returns(() => { Interlocked.Increment(ref host._writes); return Task.CompletedTask; });

            var settings = new Mock<IEbillingSettingsReader>();
            settings.Setup(s => s.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new EbillingSettings());
            // No submission row here, so no Duplicate to judge: the caller's client is strict and never asked (task 119's check is unit-tested).
            builder.Services.AddScoped(sp => new InvoiceReviewReadService(
                host.Entities.Object, sp.GetRequiredService<AuthorizationService>(), settings.Object,
                new Mock<Sprk.Bff.Api.Infrastructure.Dataverse.IDataverseUserClient>(MockBehavior.Strict).Object,
                new EarlierInvoiceReadability(NullLogger<EarlierInvoiceReadability>.Instance),
                new Sprk.Bff.Api.Services.Finance.Procedures.ProcedureChangeBanner(
                    host.BannerEntities ?? host.Entities.Object, NullLogger<Sprk.Bff.Api.Services.Finance.Procedures.ProcedureChangeBanner>.Instance),
                new CodeSetResolver(host.Entities.Object, settings.Object, Mock.Of<ICodeSetSuggestionProvider>(), NullLogger<CodeSetResolver>.Instance),
                NullLogger<InvoiceReviewReadService>.Instance));

            var locks = new Mock<IIdempotencyService>();
            locks.Setup(l => l.TryAcquireProcessingLockAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
            var identity = new Mock<IIdentityNormalizationService>();
            identity.Setup(i => i.ResolveAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync((Guid u, CancellationToken _) => new PersonIdentity(u));
            var recorder = new BillingDecisionRecorder(
                DecisionRecordWriterTests.WithBillingLookups(new DecisionRecordWriterTests.Harness()).Writer, identity.Object, NullLogger<BillingDecisionRecorder>.Instance);
            // Task 164: the REAL Add line service. Its rules, resolution and fact load are never reached here (every route test is refused before them).
            builder.Services.AddScoped(_ => new InvoiceLineAddService(
                host.Entities.Object,
                new CodeSetResolver(host.Entities.Object, settings.Object, Mock.Of<ICodeSetSuggestionProvider>(), NullLogger<CodeSetResolver>.Instance),
                (_, _) => throw new InvalidOperationException("The resolution is not reached by a route test."),
                (_, _) => throw new InvalidOperationException("The fact load is not reached by a route test."),
                (_, _) => throw new InvalidOperationException("The evaluation is not reached by a route test."),
                recorder, locks.Object, Mock.Of<IRecordOwnershipResolver>(),
                (_, _) => throw new InvalidOperationException("The totals step is not reached by a route test."),
                (_, _) => throw new InvalidOperationException("The Signal write is not reached by a route test."),
                (_, _, _, _, _) => throw new InvalidOperationException("The Signal close is not reached by a route test."),
                NullLogger<InvoiceLineAddService>.Instance));
            builder.Services.AddScoped(_ => new InvoiceLineDecisionService(
                host.Entities.Object, Mock.Of<IInvoiceTotalsService>(), recorder, locks.Object, Mock.Of<IRecordOwnershipResolver>(),
                host.Probe,
                // The fixture's lines carry no Signal, so nothing is closed; the route's authorization is what this suite proves.
                (_, _, _, _, _, _) => Task.FromResult(SignalAutomatedCloseOutcome.Closed),
                NullLogger<InvoiceLineDecisionService>.Instance));

            builder.WebHost.UseTestServer();
            host._app = builder.Build();
            host._app.UseRouting();
            host._app.UseAuthentication();
            host._app.UseAuthorization();
            host._app.MapInvoiceLineReviewEndpoints();
            await host._app.StartAsync();
            host._client = host._app.GetTestClient();
            return host;
        }

        public void GrantAll() => Access.Grant(InvoiceSet, InvoiceId, AccessRights.Read | AccessRights.Write);

        public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request) => _client.SendAsync(request);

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
