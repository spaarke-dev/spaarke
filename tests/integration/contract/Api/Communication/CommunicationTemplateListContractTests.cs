using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Services.Ai.Context;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Communication;

/// <summary>
/// Ontology task 189 (#3806) — <c>GET /api/communications/templates</c>, the template list for composer hosts without
/// <c>Xrm.WebApi</c> (the Office add-ins), through the REAL endpoint mapping and the REAL caller resolver
/// (<see cref="CommunicationTemplateListHost"/>).
/// </summary>
/// <remarks>
/// The contract (D-220, uac-r2 review 2026-12-06): the list is one Dataverse query run AS the caller (the query is the
/// gate); an unresolved caller, including a customer home-directory token (uac-r2 change 3), is 403
/// <c>CALLER_NOT_RESOLVED</c> with no query; a Dataverse refusal is 403; Dataverse unavailable is 503 with no Dataverse
/// text (change 1); 500 rows set <c>truncated</c> (change 2); no app-only client is ever called (change 4).
/// </remarks>
[Trait("Category", "Security")]
public class CommunicationTemplateListContractTests : IClassFixture<CommunicationTemplateListHost>
{
    private const string Route = "/api/communications/templates";
    private const string DataverseText = "Principal user (Id=dv-text-189, type=8) is missing prvReadTemplate privilege";

    private readonly CommunicationTemplateListHost _host;

    public CommunicationTemplateListContractTests(CommunicationTemplateListHost host)
    {
        _host = host;
        _host.Reset();
    }

    // ── the read runs AS the caller, and only that read ────────────────────────────────────────

    [Fact]
    public async Task ListTemplates_ResolvedCaller_RunsOneQueryAsTheCaller_AndReturnsTheNeutralShape()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        _host.Query.Add($$"""{ "templateid": "{{first}}", "title": "Engagement letter" }""");
        _host.Query.Add($$"""{ "templateid": "{{second}}", "title": "Status update" }""");

        var (status, body) = await GetAsync();

        status.Should().Be(HttpStatusCode.OK);
        _host.Query.Calls.Should().ContainSingle().Which.Should().Be((
            CommunicationRecordAuthorizationFilter.TemplateEntitySet,
            "$select=templateid,title&$orderby=title asc&$top=501",
            CommunicationTemplateListHost.CallerSystemUserId));

        var root = JsonDocument.Parse(body).RootElement;
        root.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("templates", "truncated");
        root.GetProperty("truncated").GetBoolean().Should().BeFalse();
        var templates = root.GetProperty("templates").EnumerateArray().ToList();
        templates.Select(t => t.EnumerateObject().Select(p => p.Name).ToArray())
            .Should().AllSatisfy(names => names.Should().BeEquivalentTo("id", "name"));
        templates.Select(t => (t.GetProperty("id").GetString(), t.GetProperty("name").GetString()))
            .Should().Equal((first.ToString("D"), "Engagement letter"), (second.ToString("D"), "Status update"));
        body.Should().NotContain("templateid").And.NotContain("title");
    }

    [Fact]
    public async Task ListTemplates_AnySuccessfulList_NeverCallsAnAppOnlyOrDelegatedDataverseClient()
    {
        // Every app-only client is a STRICT mock with no setups: a call would throw (a 500), and is verified absent.
        _host.Query.Add($$"""{ "templateid": "{{Guid.NewGuid()}}", "title": "Engagement letter" }""");

        var (status, _) = await GetAsync();

        status.Should().Be(HttpStatusCode.OK);
        _host.VerifyNoAppOnlyOrDelegatedCall();
    }

    [Fact]
    public async Task TheStrictAppOnlyGuard_CoversTheAppOnlyCommunicationQuery_ARegisteredStrictMockThatTheCheckVerifies()
    {
        // F2 (PR #3827 review): IAppOnlyCommunicationQuery (CommunicationModule.cs) was neither mocked nor verified, so an
        // app-only read through it would have gone unseen. The running app must resolve the strict mock, and a call to it
        // must fail BOTH the call itself and the host's no-call verification.
        var resolved = _host.ResolveAppOnlyCommunicationQuery();
        resolved.Should().BeSameAs(_host.AppOnlyCommunicationQuery.Object);

        var call = () => resolved.QueryAsync("templates", null, CancellationToken.None);
        await call.Should().ThrowAsync<MockException>();

        var verify = _host.VerifyNoAppOnlyOrDelegatedCall;
        verify.Should().Throw<MockException>();
    }

    [Fact]
    public async Task ListTemplates_BlankOrMissingTitle_IsListedAsUntitled_AndARowWithoutAnIdIsDropped()
    {
        var blank = Guid.NewGuid();
        var missing = Guid.NewGuid();
        _host.Query.Add($$"""{ "templateid": "{{blank}}", "title": "  " }""");
        _host.Query.Add($$"""{ "templateid": "{{missing}}", "title": null }""");
        _host.Query.Add("""{ "title": "No id" }""");

        var (status, body) = await GetAsync();

        status.Should().Be(HttpStatusCode.OK);
        var templates = JsonDocument.Parse(body).RootElement.GetProperty("templates").EnumerateArray()
            .Select(t => (t.GetProperty("id").GetString(), t.GetProperty("name").GetString()))
            .ToList();
        templates.Should().Equal((blank.ToString("D"), "(untitled)"), (missing.ToString("D"), "(untitled)"));
    }

    [Theory]
    [InlineData(501, true, 500)]   // the query asks for 501: one extra row proves more exist; only 500 are returned
    [InlineData(500, false, 500)]  // exactly the limit: nothing is cut, so the list is NOT truncated
    [InlineData(499, false, 499)]
    public async Task ListTemplates_TruncatedOnlyWhenMoreThanTheLimitExist_AndAtMostTheLimitIsReturned(
        int rows, bool truncated, int returned)
    {
        for (var i = 0; i < rows; i++)
        {
            _host.Query.Add($$"""{ "templateid": "{{Guid.NewGuid()}}", "title": "Template {{i:D3}}" }""");
        }

        var (status, body) = await GetAsync();

        status.Should().Be(HttpStatusCode.OK);
        var root = JsonDocument.Parse(body).RootElement;
        root.GetProperty("truncated").GetBoolean().Should().Be(truncated);
        root.GetProperty("templates").GetArrayLength().Should().Be(returned);
    }

    // ── callers that do not resolve: no query at all ─────────────────────────────────────────

    [Fact]
    public async Task ListTemplates_CallerWithNoActiveSystemUser_Is403CallerNotResolved_AndNoQueryRuns()
    {
        _host.Identity.Setup(i => i.ResolveSystemUserIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid?)null);

        var (status, body) = await GetAsync();

        status.Should().Be(HttpStatusCode.Forbidden);
        ProblemCode(body).Should().Be("CALLER_NOT_RESOLVED");
        _host.Query.Calls.Should().BeEmpty();
        _host.VerifyNoAppOnlyOrDelegatedCall();
    }

    [Fact]
    public async Task ListTemplates_HomeDirectoryWorkforceToken_Is403CallerNotResolved_AndItsOidIsNeverLookedUp()
    {
        // The identity double WOULD map this oid to a systemuser: only the resolver's WorkforceHome refusal stops it.
        var (status, body) = await GetAsync(workforceHome: true);

        status.Should().Be(HttpStatusCode.Forbidden);
        ProblemCode(body).Should().Be("CALLER_NOT_RESOLVED");
        _host.Query.Calls.Should().BeEmpty();
        _host.Identity.Verify(
            i => i.ResolveSystemUserIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _host.VerifyNoAppOnlyOrDelegatedCall();
    }

    // ── Dataverse answers: a refusal is 403, an outage is 503, and neither carries Dataverse's text ─────────────────

    [Fact]
    public async Task ListTemplates_DataverseRefusesTheCallersRead_Is403_WithoutDataverseText()
    {
        _host.Query.Fault = new DataverseForbiddenException("0x80040220", DataverseText);

        var (status, body) = await GetAsync();

        status.Should().Be(HttpStatusCode.Forbidden);
        ProblemCode(body).Should().Be("TEMPLATE_LIST_FORBIDDEN");
        body.Should().NotContain("dv-text-189").And.NotContain("prvRead").And.NotContain("0x80040220");
        _host.Query.Calls.Should().ContainSingle().Which.Caller.Should().Be(CommunicationTemplateListHost.CallerSystemUserId);
        _host.VerifyNoAppOnlyOrDelegatedCall();
    }

    public static TheoryData<string> TransportFailures => new() { "no-response", "dataverse-503", "throttled-429", "timeout" };

    [Theory]
    [MemberData(nameof(TransportFailures))]
    public async Task ListTemplates_DataverseUnavailable_Is503_WithAStableCode_AndNoDataverseText(string failure)
    {
        _host.Query.Fault = failure switch
        {
            "no-response" => new HttpRequestException(DataverseText, new IOException("connection reset by peer")),
            "dataverse-503" => new HttpRequestException(DataverseText, null, HttpStatusCode.ServiceUnavailable),
            "throttled-429" => new HttpRequestException(DataverseText, null, HttpStatusCode.TooManyRequests),
            "timeout" => new TaskCanceledException(DataverseText, new TimeoutException("The request timed out")),
            _ => throw new ArgumentOutOfRangeException(nameof(failure)),
        };

        var (status, body) = await GetAsync();

        status.Should().Be(HttpStatusCode.ServiceUnavailable);
        ProblemCode(body).Should().Be("TEMPLATE_LIST_UNAVAILABLE");
        body.Should().NotContain("dv-text-189").And.NotContain("prvRead").And.NotContain("connection reset");
        _host.VerifyNoAppOnlyOrDelegatedCall();
    }

    // ── the caller lookup and the token are part of the outage story too ────────────────────────────

    [Fact]
    public async Task ListTemplates_TheCallerLookupThrows_Is503Unavailable_NotCallerNotResolved_AndNoQueryRuns()
    {
        // CallerSystemUserResolver swallows this into Unresolved("lookup-failed"): that must not read as "no templates".
        _host.Identity.Setup(i => i.ResolveSystemUserIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException(DataverseText, new IOException("connection reset by peer")));

        var (status, body) = await GetAsync();

        status.Should().Be(HttpStatusCode.ServiceUnavailable);
        ProblemCode(body).Should().Be("TEMPLATE_LIST_UNAVAILABLE");
        body.Should().NotContain("dv-text-189").And.NotContain("connection reset").And.NotContain("CALLER_NOT_RESOLVED");
        _host.Query.Calls.Should().BeEmpty();
        _host.VerifyNoAppOnlyOrDelegatedCall();
    }

    [Fact]
    public async Task ListTemplates_TheCallerLookupTimesOut_Is503Unavailable_AndNoQueryRuns()
    {
        // An HttpClient timeout the request did not ask for: the resolver rethrows cancellations.
        _host.Identity.Setup(i => i.ResolveSystemUserIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException(DataverseText, new TimeoutException("The request timed out")));

        var (status, body) = await GetAsync();

        status.Should().Be(HttpStatusCode.ServiceUnavailable);
        ProblemCode(body).Should().Be("TEMPLATE_LIST_UNAVAILABLE");
        body.Should().NotContain("dv-text-189");
        _host.Query.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ListTemplates_TheDataverseTokenCannotBeObtained_Is503Unavailable_WithoutTheExceptionText(bool credentialUnavailable)
    {
        const string secretText = "ManagedIdentityCredential authentication failed: AADSTS700016 app 9f9f9f9f-0000-4000-8000-000000000189";
        _host.Query.Fault = credentialUnavailable
            ? new Azure.Identity.CredentialUnavailableException(secretText)
            : new Azure.Identity.AuthenticationFailedException(secretText);

        var (status, body) = await GetAsync();

        status.Should().Be(HttpStatusCode.ServiceUnavailable);
        ProblemCode(body).Should().Be("TEMPLATE_LIST_UNAVAILABLE");
        body.Should().NotContain("AADSTS").And.NotContain("9f9f9f9f").And.NotContain("ManagedIdentityCredential");
        _host.VerifyNoAppOnlyOrDelegatedCall();
    }

    [Fact]
    public async Task ListTemplates_AClientAbortDuringTheCallerLookup_IsNotAnOutage_ItPropagates()
    {
        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();
        var resolver = new Mock<ICallerSystemUserResolver>();
        resolver.Setup(r => r.ResolveAsync(It.IsAny<System.Security.Claims.ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException(aborted.Token));

        var act = () => CommunicationTemplateEndpoints.ListTemplatesAsync(
            _host.Query, resolver.Object, NullLogger<CommunicationTemplateListResponse>.Instance,
            new DefaultHttpContext(), aborted.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _host.Query.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ListTemplates_AClientAbortDuringTheQuery_IsNotAnOutage_ItPropagates()
    {
        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();
        var resolver = new Mock<ICallerSystemUserResolver>();
        resolver.Setup(r => r.ResolveAsync(It.IsAny<System.Security.Claims.ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserResolution.Resolved(CommunicationTemplateListHost.CallerSystemUserId.ToString("D")));
        _host.Query.Fault = new OperationCanceledException(aborted.Token);

        var act = () => CommunicationTemplateEndpoints.ListTemplatesAsync(
            _host.Query, resolver.Object, NullLogger<CommunicationTemplateListResponse>.Instance,
            new DefaultHttpContext(), aborted.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // ── a 403 that names the impersonation privilege is the BFF's fault: same response, louder log ─────────────────

    [Theory]
    [InlineData("0x80040220", "Principal user (Id=dv-text-189, type=8) is missing prvActOnBehalfOfAnotherUser privilege")]
    [InlineData("0x8004A110", "The caller cannot act on behalf of another user")]
    public async Task ListTemplates_ADataverse403NamingTheImpersonationPrivilege_IsStill403_ButLoggedAsAWarning(string code, string message)
    {
        _host.Query.Fault = new DataverseForbiddenException(code, message);

        var (status, body) = await GetAsync();

        status.Should().Be(HttpStatusCode.Forbidden);
        ProblemCode(body).Should().Be("TEMPLATE_LIST_FORBIDDEN");
        body.Should().NotContain("dv-text-189").And.NotContain("prvActOnBehalf");
        _host.Logs.Entries.Should().Contain(e =>
            e.Level == LogLevel.Warning && e.Message.Contains("impersonation privilege") && e.Message.Contains(code));
        _host.Logs.Entries.Should().NotContain(e => e.Message.Contains("dv-text-189"));
    }

    [Fact]
    public async Task ListTemplates_AnOrdinaryDataverse403_IsLoggedAtInformation_NotWarning()
    {
        _host.Query.Fault = new DataverseForbiddenException("0x80040220", DataverseText);

        var (status, _) = await GetAsync();

        status.Should().Be(HttpStatusCode.Forbidden);
        var refusal = _host.Logs.Entries.Where(e => e.Message.StartsWith("Template list refused by Dataverse")).ToList();
        refusal.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Information);
    }

    [Fact]
    public async Task ListTemplates_ADataverseRejectionThatIsNotAnOutage_IsNotReportedAsUnavailable()
    {
        // A 400 is a defect in the query, not Dataverse being down: it must not be dressed up as "try again shortly".
        _host.Query.Fault = new HttpRequestException(DataverseText, null, HttpStatusCode.BadRequest);

        var (status, body) = await GetAsync();

        status.Should().Be(HttpStatusCode.InternalServerError);
        body.Should().NotContain("dv-text-189");
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────

    private async Task<(HttpStatusCode Status, string Body)> GetAsync(bool workforceHome = false)
    {
        using var client = _host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, Route);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token-189");
        if (workforceHome)
        {
            request.Headers.Add(CommunicationTemplateListHost.WorkforceHomeHeader, "1");
        }

        using var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static string? ProblemCode(string body) =>
        JsonDocument.Parse(body).RootElement.GetProperty("extensions").GetProperty("code").GetString();
}
