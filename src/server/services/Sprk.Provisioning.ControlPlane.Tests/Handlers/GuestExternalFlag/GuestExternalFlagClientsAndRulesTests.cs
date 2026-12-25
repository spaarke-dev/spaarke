// -----------------------------------------------------------------------------
// GuestExternalFlagClientsAndRulesTests.cs
//
// P2 B (H11b) — the pure rules (GuestExternalFlagRules) and the two production clients over a real HttpClient wrapping a
// hand-written HttpMessageHandler (never Mock<HttpMessageHandler>, ADR-038), with the credential injected through the
// internal test constructors.
//
//   Rules     UPN decoding, the two-domain check, the action table (never a clearing action), the customer-list refusals.
//   Graph     403 → Forbidden (fail closed upstream), 401 → AuthFailed, 404/400 → NotResolved, 429/408/5xx, a timeout, a
//             network error or a non-JSON answer → Transient (never NotResolved), 200 → Resolved; a quote in the
//             domain is doubled before escaping.
//   Dataverse the guest list filters on #EXT#, follows a same-host next page, refuses a foreign-host one; Find filters on
//             the object id (never the alternate-key GET); PATCH writes only the flag, true, with If-Match the row's ETag;
//             412 → PreconditionFailed; a non-boolean flag fails the read.
// -----------------------------------------------------------------------------

using System.Net;
using System.Text;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers.GuestExternalFlag;
using Sprk.Provisioning.ControlPlane.Handlers.UserProvisioning;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers.GuestExternalFlag;

public sealed class GuestExternalFlagClientsAndRulesTests
{
    private const string TenantId = "11111111-1111-4111-8111-111111111111";
    private const string EnvUrl = "https://spaarke-acme.crm.dynamics.com/";
    private static readonly Guid Stamp = Guid.Parse(TenantId);
    private static readonly Guid Spaarke = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid Customer = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");
    private static readonly Guid UserId = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");
    private static readonly Guid ObjectId = Guid.Parse("bbbbbbbb-0000-4000-8000-000000000001");

    // ---- rules ----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("eve_lawfirm.com#EXT#@spaarke.onmicrosoft.com", "eve@lawfirm.com")]
    [InlineData("first_last_lawfirm.com#EXT#@spaarke.onmicrosoft.com", "first_last@lawfirm.com")]
    [InlineData("eve_lawfirm.com#ext#@spaarke.onmicrosoft.com", "eve@lawfirm.com")]
    [InlineData("eve@lawfirm.com", null)]
    [InlineData("#EXT#@spaarke.onmicrosoft.com", null)]
    [InlineData("evelawfirm.com#EXT#@spaarke.onmicrosoft.com", null)]
    [InlineData("eve_#EXT#@spaarke.onmicrosoft.com", null)]
    [InlineData(null, null)]
    public void UpnEmail_DecodesTheLastUnderscore(string? upn, string? expected)
        => GuestExternalFlagRules.UpnEmail(upn).Should().Be(expected);

    [Theory]
    [InlineData("Eve@LawFirm.COM", "lawfirm.com")]
    [InlineData("eve@", null)]
    [InlineData("@lawfirm.com", null)]
    [InlineData("eve_lawfirm.com#EXT#@spaarke.onmicrosoft.com", null)]
    [InlineData("   ", null)]
    public void EmailDomain_IsLowerCaseOrNull(string? email, string? expected)
        => GuestExternalFlagRules.EmailDomain(email).Should().Be(expected);

    [Theory]
    [InlineData("eve@Kontoso.com")]        // KELVIN SIGN lower-cases to ASCII 'k' ("kontoso.com")
    [InlineData("eve@İndustries.com")]     // LATIN CAPITAL I WITH DOT ABOVE lower-cases to ASCII 'i'
    [InlineData("eve@contoso.com ")]       // a non-ASCII space Trim() would remove
    public void EmailDomain_RefusesANonAsciiDomain_BeforeLowerCasing(string email)
        => GuestExternalFlagRules.EmailDomain(email).Should().BeNull("a look-alike must never become an ASCII domain");

    [Theory]
    [InlineData("eve@Kontoso.com", "eve_kontoso.com#EXT#@x.onmicrosoft.com", "internalemailaddress holds a non-ASCII character")]
    [InlineData("eve@kontoso.com", "eve_Kontoso.com#EXT#@x.onmicrosoft.com", "user principal name holds a non-ASCII character")]
    [InlineData("eve@İndustries.com", "eve_İndustries.com#EXT#@x.onmicrosoft.com", "internalemailaddress holds a non-ASCII character")]
    public void CheckDomains_ANonAsciiAddress_IsUnresolved_NeverADomain(string email, string upn, string reason)
    {
        var check = GuestExternalFlagRules.CheckDomains(new GuestSystemUser(UserId, ObjectId, upn, email, null, false, "W/\"1\""));

        check.Domains.Should().BeEmpty();
        check.UnresolvedReason.Should().Contain(reason);
    }

    [Theory]
    [InlineData("eve@lawfirm.com", "eve_lawfirm.com#EXT#@x.onmicrosoft.com", "lawfirm.com", null)]
    [InlineData("eve@LAWFIRM.com", "eve_lawfirm.COM#EXT#@x.onmicrosoft.com", "lawfirm.com", null)]
    [InlineData("eve@lawfirm.com", "eve_other.com#EXT#@x.onmicrosoft.com", "lawfirm.com,other.com", null)]   // both resolved, tenant ids compared
    [InlineData(null, "eve_lawfirm.com#EXT#@x.onmicrosoft.com", null, "internalemailaddress has no usable domain")]
    [InlineData("eve@lawfirm.com", null, null, "no #EXT# address")]
    [InlineData(null, null, null, "no usable email address")]
    [InlineData("eve@-lawfirm.com", "eve_-lawfirm.com#EXT#@x.onmicrosoft.com", null, "not a valid DNS name")]
    [InlineData("eve@lawfirm", "eve_lawfirm#EXT#@x.onmicrosoft.com", null, "not a valid DNS name")]
    public void CheckDomains_NeedsBothDomains_AsDnsNames_AndListsEachDistinctOneToResolve(string? email, string? upn, string? domains, string? reason)
    {
        var check = GuestExternalFlagRules.CheckDomains(new GuestSystemUser(UserId, ObjectId, upn, email, null, false, "W/\"1\""));

        check.Domains.Should().Equal(domains is null ? Array.Empty<string>() : domains.Split(','));
        if (reason is null)
        {
            check.UnresolvedReason.Should().BeNull();
        }
        else
        {
            check.UnresolvedReason.Should().Contain(reason);
        }
    }

    [Theory]
    [InlineData(GuestClass.Customer, null, GuestAction.None)]
    [InlineData(GuestClass.Customer, false, GuestAction.None)]
    [InlineData(GuestClass.Customer, true, GuestAction.ReviewCustomerFlaggedExternal)]
    [InlineData(GuestClass.Other, null, GuestAction.SetExternal)]
    [InlineData(GuestClass.Other, false, GuestAction.SetExternal)]
    [InlineData(GuestClass.Other, true, GuestAction.AlreadyExternal)]
    [InlineData(GuestClass.Unresolved, null, GuestAction.ReviewUnresolved)]
    [InlineData(GuestClass.Unresolved, false, GuestAction.ReviewUnresolved)]
    [InlineData(GuestClass.Unresolved, true, GuestAction.KeptUnresolvedAlreadyExternal)]
    public void ActionFor_NeverClears_AndWritesOnlyOutsiders(GuestClass guestClass, bool? isExternal, GuestAction expected)
        => GuestExternalFlagRules.ActionFor(guestClass, isExternal).Should().Be(expected);

    [Fact]
    public void ClassOf_IsCustomerOnlyForAListedDirectory()
    {
        var listed = new HashSet<Guid> { Customer };
        GuestExternalFlagRules.ClassOf(Customer, listed).Should().Be(GuestClass.Customer);
        GuestExternalFlagRules.ClassOf(Guid.NewGuid(), listed).Should().Be(GuestClass.Other);
    }

    [Theory]
    [InlineData(null, GuestExternalFlagRejectionCodes.CustomerTenantsEmpty)]
    [InlineData(" ", GuestExternalFlagRejectionCodes.CustomerTenantsEmpty)]
    [InlineData("[]", GuestExternalFlagRejectionCodes.CustomerTenantsEmpty)]
    [InlineData("[\"00000000-0000-0000-0000-000000000000\"]", GuestExternalFlagRejectionCodes.CustomerTenantsEmptyGuid)]
    [InlineData("[\"cccccccc-cccc-4ccc-8ccc-cccccccccccc\",\"00000000-0000-0000-0000-000000000000\"]", GuestExternalFlagRejectionCodes.CustomerTenantsEmptyGuid)]
    [InlineData("[\"not-a-guid\"]", GuestExternalFlagRejectionCodes.CustomerTenantsInvalid)]
    [InlineData("{\"a\":1}", GuestExternalFlagRejectionCodes.CustomerTenantsInvalid)]
    [InlineData("[1]", GuestExternalFlagRejectionCodes.CustomerTenantsInvalid)]
    [InlineData("nope", GuestExternalFlagRejectionCodes.CustomerTenantsInvalid)]
    [InlineData("[\"11111111-1111-4111-8111-111111111111\"]", GuestExternalFlagRejectionCodes.CustomerTenantsStampDirectory)]
    [InlineData("[\"cccccccc-cccc-4ccc-8ccc-cccccccccccc\",\"22222222-2222-4222-8222-222222222222\"]", GuestExternalFlagRejectionCodes.CustomerTenantsStampDirectory)]
    public void ParseCustomerTenantIds_Refuses(string? value, string code)
        => GuestExternalFlagRules.ParseCustomerTenantIds(value, Stamp, Spaarke)
            .Should().BeOfType<CustomerTenantListOutcome.Refused>().Which.RejectionCode.Should().Be(code);

    [Fact]
    public void ParseCustomerTenantIds_AcceptsAListOfCustomerDirectories()
        => GuestExternalFlagRules.ParseCustomerTenantIds("[\"cccccccc-cccc-4ccc-8ccc-cccccccccccc\"]", Stamp, Spaarke)
            .Should().BeOfType<CustomerTenantListOutcome.Valid>().Which.TenantIds.Should().BeEquivalentTo(new[] { Customer });

    // ---- Graph resolver -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, typeof(DomainTenantOutcome.Forbidden))]
    [InlineData(HttpStatusCode.Unauthorized, typeof(DomainTenantOutcome.AuthFailed))]
    [InlineData(HttpStatusCode.NotFound, typeof(DomainTenantOutcome.NotResolved))]
    [InlineData(HttpStatusCode.BadRequest, typeof(DomainTenantOutcome.NotResolved))]
    [InlineData(HttpStatusCode.TooManyRequests, typeof(DomainTenantOutcome.Transient))]
    [InlineData(HttpStatusCode.RequestTimeout, typeof(DomainTenantOutcome.Transient))]
    [InlineData(HttpStatusCode.InternalServerError, typeof(DomainTenantOutcome.Transient))]
    [InlineData(HttpStatusCode.ServiceUnavailable, typeof(DomainTenantOutcome.Transient))]
    [InlineData(HttpStatusCode.GatewayTimeout, typeof(DomainTenantOutcome.Transient))]
    public async Task Resolver_MapsTheStatus(HttpStatusCode status, Type expected)
    {
        var http = new FakeHttp(_ => new HttpResponseMessage(status) { Content = new StringContent("{}") });
        var outcome = await Resolver(http).ResolveAsync("lawfirm.com", TenantId, CancellationToken.None);
        outcome.Should().BeOfType(expected);
    }

    [Fact]
    public async Task Resolver_Resolves_TheTenantIdOfTheDomain()
    {
        var http = new FakeHttp(_ => Json(HttpStatusCode.OK, $"{{\"tenantId\":\"{Customer:D}\",\"defaultDomainName\":\"lawfirm.com\"}}"));

        var outcome = await Resolver(http).ResolveAsync("lawfirm.com", TenantId, CancellationToken.None);

        outcome.Should().BeOfType<DomainTenantOutcome.Resolved>().Which.TenantId.Should().Be(Customer);
        http.Requests.Should().ContainSingle().Which.Uri.Should().Be(
            "https://graph.microsoft.com/v1.0/tenantRelationships/findTenantInformationByDomainName(domainName='lawfirm.com')");
        http.Requests[0].Method.Should().Be(HttpMethod.Get);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"tenantId\":\"00000000-0000-0000-0000-000000000000\"}")]
    [InlineData("{\"tenantId\":42}")]
    public async Task Resolver_AnAnswerWithNoTenantId_IsNotResolved(string body)
    {
        var http = new FakeHttp(_ => Json(HttpStatusCode.OK, body));
        var outcome = await Resolver(http).ResolveAsync("lawfirm.com", TenantId, CancellationToken.None);
        outcome.Should().BeOfType<DomainTenantOutcome.NotResolved>();
    }

    [Fact]
    public async Task Resolver_ATimeoutOrNetworkErrorOrNonJsonAnswer_IsTransient_NeverNotResolved()
    {
        (await Resolver(new FakeHttp(_ => throw new TaskCanceledException("timed out")))
            .ResolveAsync("lawfirm.com", TenantId, CancellationToken.None)).Should().BeOfType<DomainTenantOutcome.Transient>();
        (await Resolver(new FakeHttp(_ => throw new HttpRequestException("connection reset")))
            .ResolveAsync("lawfirm.com", TenantId, CancellationToken.None)).Should().BeOfType<DomainTenantOutcome.Transient>();
        (await Resolver(new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>") }))
            .ResolveAsync("lawfirm.com", TenantId, CancellationToken.None)).Should().BeOfType<DomainTenantOutcome.Transient>();
    }

    [Fact]
    public async Task Resolver_NoToken_IsAuthFailed_AndSendsNothing()
    {
        var http = new FakeHttp(_ => throw new InvalidOperationException("must not send"));
        var resolver = new GraphRestDomainTenantResolver(new HttpClient(http), Options(), _ => new ThrowingCredential());

        var outcome = await resolver.ResolveAsync("lawfirm.com", TenantId, CancellationToken.None);

        outcome.Should().BeOfType<DomainTenantOutcome.AuthFailed>();
        http.Requests.Should().BeEmpty();
    }

    // ---- Dataverse store ------------------------------------------------------------------------------------------

    [Fact]
    public async Task List_FiltersOnExt_AndFollowsASameHostNextPage()
    {
        var page2 = $"{EnvUrl}api/data/v9.2/systemusers?page=2";
        var http = new FakeHttp(r => r.RequestUri!.AbsoluteUri == page2
            ? Json(HttpStatusCode.OK, $"{{\"value\":[{Row(Guid.NewGuid(), "true")}]}}")
            : Json(HttpStatusCode.OK, $"{{\"value\":[{Row(UserId, "null")}],\"@odata.nextLink\":\"{page2}\"}}"));

        var outcome = await Store(http).ListGuestSystemUsersAsync(EnvUrl, TenantId, CancellationToken.None);

        var users = outcome.Should().BeOfType<GuestSystemUserListOutcome.Listed>().Which.Users;
        users.Should().HaveCount(2);
        users[0].SystemUserId.Should().Be(UserId);
        users[0].IsExternal.Should().BeNull();
        users[0].ETag.Should().Be("W/\"7\"");
        users[1].IsExternal.Should().BeTrue();
        http.Requests[0].Uri.Should().Contain("$filter=contains(domainname,'%23EXT%23')").And.Contain("sprk_isexternal");
    }

    [Fact]
    public async Task List_AForeignHostNextPage_IsRefused()
    {
        var http = new FakeHttp(_ => Json(HttpStatusCode.OK,
            $"{{\"value\":[{Row(UserId, "null")}],\"@odata.nextLink\":\"https://evil.example/api/data/v9.2/systemusers?page=2\"}}"));

        var outcome = await Store(http).ListGuestSystemUsersAsync(EnvUrl, TenantId, CancellationToken.None);

        outcome.Should().BeOfType<GuestSystemUserListOutcome.Failure>().Which.Diagnostic.Should().Contain("another host");
        http.Requests.Should().ContainSingle("the token is never sent to another host");
    }

    [Fact]
    public async Task List_ANonBooleanFlag_FailsTheRead()
    {
        var http = new FakeHttp(_ => Json(HttpStatusCode.OK, $"{{\"value\":[{Row(UserId, "\"yes\"")}]}}"));
        var outcome = await Store(http).ListGuestSystemUsersAsync(EnvUrl, TenantId, CancellationToken.None);
        outcome.Should().BeOfType<GuestSystemUserListOutcome.Failure>();
    }

    // ---- P3 (H11c): the flagged-external list ------------------------------------------------------------------------

    [Fact]
    public async Task ListFlagged_FiltersOnTheFlagTrue_ReadsTheUnit_AndFollowsASameHostNextPage()
    {
        var unit = Guid.NewGuid();
        var other = Guid.NewGuid();
        var page2 = $"{EnvUrl}api/data/v9.2/systemusers?page=2";
        var http = new FakeHttp(r => r.RequestUri!.AbsoluteUri == page2
            ? Json(HttpStatusCode.OK, $"{{\"value\":[{{\"systemuserid\":\"{other}\",\"_businessunitid_value\":null}}]}}")
            : Json(HttpStatusCode.OK,
                $"{{\"value\":[{{\"systemuserid\":\"{UserId}\",\"_businessunitid_value\":\"{unit}\"}}],\"@odata.nextLink\":\"{page2}\"}}"));

        var outcome = await Store(http).ListFlaggedExternalSystemUsersAsync(EnvUrl, TenantId, CancellationToken.None);

        outcome.Should().BeOfType<FlaggedExternalSystemUserListOutcome.Listed>().Which.Users.Should()
            .Equal(new FlaggedExternalSystemUser(UserId, unit), new FlaggedExternalSystemUser(other, null));
        http.Requests.Should().HaveCount(2).And.OnlyContain(r => r.Method == HttpMethod.Get, "read-only");
        Uri.UnescapeDataString(http.Requests[0].Uri).Should().Contain("$filter=sprk_isexternal eq true").And.Contain("_businessunitid_value");
    }

    [Fact]
    public async Task ListFlagged_AForeignHostNextPage_IsRefused()
    {
        var http = new FakeHttp(_ => Json(HttpStatusCode.OK,
            $"{{\"value\":[],\"@odata.nextLink\":\"https://evil.example/api/data/v9.2/systemusers?page=2\"}}"));

        var outcome = await Store(http).ListFlaggedExternalSystemUsersAsync(EnvUrl, TenantId, CancellationToken.None);

        outcome.Should().BeOfType<FlaggedExternalSystemUserListOutcome.Failure>().Which.Diagnostic.Should().Contain("another host");
        http.Requests.Should().ContainSingle("the token is never sent to another host");
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "{}")]
    [InlineData(HttpStatusCode.OK, "{\"value\":[{\"systemuserid\":\"not-a-guid\"}]}")]
    [InlineData(HttpStatusCode.OK, "{\"rows\":[]}")]
    public async Task ListFlagged_AFailedOrUnreadableRead_IsAFailure_NeverAShortList(HttpStatusCode status, string body)
    {
        var http = new FakeHttp(_ => Json(status, body));

        var outcome = await Store(http).ListFlaggedExternalSystemUsersAsync(EnvUrl, TenantId, CancellationToken.None);

        outcome.Should().BeOfType<FlaggedExternalSystemUserListOutcome.Failure>();
    }

    [Fact]
    public async Task Find_FiltersOnTheObjectId_NotTheAlternateKey()
    {
        var http = new FakeHttp(_ => Json(HttpStatusCode.OK, $"{{\"value\":[{Row(UserId, "false")}]}}"));

        var outcome = await Store(http).FindByAzureObjectIdAsync(EnvUrl, TenantId, ObjectId, CancellationToken.None);

        outcome.Should().BeOfType<GuestSystemUserLookupOutcome.Found>().Which.User.SystemUserId.Should().Be(UserId);
        var uri = http.Requests.Should().ContainSingle().Which.Uri;
        uri.Should().Contain($"$filter=azureactivedirectoryobjectid%20eq%20{ObjectId:D}");
        uri.Should().NotContain("systemusers(azureactivedirectoryobjectid=");
    }

    [Theory]
    [InlineData(0, typeof(GuestSystemUserLookupOutcome.NotFound))]
    [InlineData(2, typeof(GuestSystemUserLookupOutcome.Failure))]
    public async Task Find_NoneOrSeveral(int rows, Type expected)
    {
        var values = string.Join(",", Enumerable.Range(0, rows).Select(_ => Row(Guid.NewGuid(), "null")));
        var http = new FakeHttp(_ => Json(HttpStatusCode.OK, $"{{\"value\":[{values}]}}"));
        var outcome = await Store(http).FindByAzureObjectIdAsync(EnvUrl, TenantId, ObjectId, CancellationToken.None);
        outcome.Should().BeOfType(expected);
    }

    [Fact]
    public async Task Get_404_IsNotFound()
    {
        var http = new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") });
        var outcome = await Store(http).GetAsync(EnvUrl, TenantId, UserId, CancellationToken.None);
        outcome.Should().BeOfType<GuestSystemUserLookupOutcome.NotFound>();
    }

    [Fact]
    public async Task SetExternal_PatchesOnlyTheFlagTrue_WithIfMatch()
    {
        string? ifMatch = null;
        var http = new FakeHttp(r =>
        {
            ifMatch = r.Headers.TryGetValues("If-Match", out var v) ? string.Join(",", v) : null;
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });

        var outcome = await Store(http).SetExternalAsync(EnvUrl, TenantId, UserId, "W/\"7\"", CancellationToken.None);

        outcome.Should().BeOfType<ExternalFlagWriteOutcome.Written>();
        var request = http.Requests.Should().ContainSingle().Which;
        request.Method.Should().Be(HttpMethod.Patch);
        request.Uri.Should().Be($"{EnvUrl}api/data/v9.2/systemusers({UserId:D})");
        request.Body.Should().Be("{\"sprk_isexternal\":true}");
        ifMatch.Should().Be("W/\"7\"");
    }

    [Fact]
    public async Task SetExternal_412_IsPreconditionFailed()
    {
        var http = new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.PreconditionFailed) { Content = new StringContent("{}") });
        var outcome = await Store(http).SetExternalAsync(EnvUrl, TenantId, UserId, "W/\"7\"", CancellationToken.None);
        outcome.Should().BeOfType<ExternalFlagWriteOutcome.PreconditionFailed>();
    }

    [Fact]
    public async Task SetExternal_WithoutAnETag_IsRefusedBeforeAnyCall()
    {
        var http = new FakeHttp(_ => throw new InvalidOperationException("must not send"));
        var act = () => Store(http).SetExternalAsync(EnvUrl, TenantId, UserId, " ", CancellationToken.None);
        await act.Should().ThrowAsync<ArgumentException>();
        http.Requests.Should().BeEmpty();
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    private static string Row(Guid id, string flagJson)
        => $"{{\"@odata.etag\":\"W/\\\"7\\\"\",\"systemuserid\":\"{id:D}\",\"domainname\":\"eve_lawfirm.com#EXT#@x.onmicrosoft.com\"," +
           $"\"internalemailaddress\":\"eve@lawfirm.com\",\"azureactivedirectoryobjectid\":\"{ObjectId:D}\",\"isdisabled\":false," +
           $"\"sprk_isexternal\":{flagJson}}}";

    private static HttpResponseMessage Json(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static IOptions<H11UserProvisioningOptions> Options() => Microsoft.Extensions.Options.Options.Create(new H11UserProvisioningOptions());

    private static GraphRestDomainTenantResolver Resolver(FakeHttp http)
        => new(new HttpClient(http), Options(), _ => new FakeCredential());

    private static DataverseWebApiGuestSystemUserStore Store(FakeHttp http)
        => new(new HttpClient(http), Options(), _ => new FakeCredential());

    private sealed class FakeCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new("fake-token", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new(GetToken(requestContext, cancellationToken));
    }

    private sealed class ThrowingCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throw new InvalidOperationException("no identity");

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throw new InvalidOperationException("no identity");
    }

    /// <summary>Hand-rolled fake handler (NOT Mock&lt;HttpMessageHandler&gt;) recording each request.</summary>
    private sealed class FakeHttp(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Uri, string? Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            Requests.Add((request.Method, request.RequestUri!.AbsoluteUri, body));
            request.Headers.Authorization!.Parameter.Should().Be("fake-token");
            return respond(request);
        }
    }
}
