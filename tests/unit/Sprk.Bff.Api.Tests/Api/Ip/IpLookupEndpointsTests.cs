using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Ip;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 028 (FR-13, FR-19 step 3, FR-25): the four IP lookup routes. The handlers run on the REAL seeded filing types and
/// offices (<c>scripts/seed-data/reference/</c>) behind a fake of the caller's Dataverse client (<see cref="IDataverseUserClient"/>, the module
/// boundary ADR-038 allows to mock), so what a picker is offered is what the production rules decide. The host-level cases run the production
/// routes through <see cref="CustomWebAppFactory"/>: 401 without a token, 403 for a caller who is not an internal user, the family filter's 403, and the group's authorization.
/// </summary>
/// <remarks>
/// Scope (one justification line, per the task's test-scope criterion): the stated contract per route and the named negatives (401, 403, unknown
/// office), plus the firm's hide and rename (the contract names them), the single-office derivation and the same-office 400 (distinct branches of
/// the parent rule), the inventor employer scoping and the unasked secured columns (NFR-04, a security property), and no name in a log (ADR-015).
/// </remarks>
public class IpLookupEndpointsTests : SharedHostTest<IpLookupEndpointsTests.IpLookupHostFixture>, IClassFixture<IpLookupEndpointsTests.IpLookupHostFixture>
{
    private const long Patent = 659490000;

    private static readonly Guid FamilyOne = Guid.Parse("a0280000-0000-4000-8000-000000000001");
    private static readonly Guid FamilyTwo = Guid.Parse("a0280000-0000-4000-8000-000000000002");
    private static readonly Guid EmployerOne = Guid.Parse("e0280000-0000-4000-8000-000000000001");
    private static readonly Guid EmployerTwo = Guid.Parse("e0280000-0000-4000-8000-000000000002");

    private readonly IpLookupHostFixture _factory;

    public IpLookupEndpointsTests(IpLookupHostFixture factory) : base(factory) => _factory = factory;

    /// <summary>
    /// One BFF host for the whole class (bff-test-host-sharing-r1 FR-12). The two doubles the hosted tests vary are registered ONCE, as
    /// <see cref="Slot{T}"/>s the host forwards to; each test sets the one it needs and <see cref="SharedHostFixture.BeginTest"/> unsets both
    /// before the next test. <see cref="IDataverseUserClient"/> is an interface, so the slot's proxy is registered. <see cref="CallerRecordAccessProbe"/>
    /// is a class, so it is registered as a transient factory over <see cref="Slot{T}.Current"/>: the filter and the handlers resolve it from the
    /// request's services, so every request gets the test's probe, and a request made with no probe set fails loudly (<see cref="SlotNotSetException"/>).
    /// </summary>
    public sealed class IpLookupHostFixture : CustomWebAppFactory, ISharedHostFixture
    {
        public IpLookupHostFixture()
        {
            SharedHost = new SharedHostFixture(GetType());
            UserSlot = SharedHost.CreateSlot<IDataverseUserClient>();
            ProbeSlot = SharedHost.CreateSlot<CallerRecordAccessProbe>();
            SharedHost.Register(() => CallerKind = StepZeroCallerKind.FlagFalse);
        }

        public SharedHostFixture SharedHost { get; }

        public Slot<IDataverseUserClient> UserSlot { get; }

        public Slot<CallerRecordAccessProbe> ProbeSlot { get; }

        /// <summary>Who the signed-in caller is, for the shared internal-caller filter; internal again before every test.</summary>
        public StepZeroCallerKind CallerKind { get; set; }

        /// <summary>The stated caller, with the lookups the filter made.</summary>
        public StatedCaller Caller { get; private set; } = null!;

        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IDataverseUserClient>(UserSlot.Proxy);
                services.AddTransient<CallerRecordAccessProbe>(_ => ProbeSlot.Current);
                Caller = StatedCaller.Register(services, normaliseOid: true, kindSource: () => CallerKind);
            });
        }
    }

    // =====================================================================================
    // Filing types (FR-25)
    // =====================================================================================

    [Fact]
    public async Task FilingTypes_PatentAtUs_ReturnTheNineUsPatentTypes_AndNoTrademarkOrDesignType()
    {
        var user = FakeUser.WithSeed();

        var items = Items<IpLookupEndpoints.IpLookupFilingTypesResponse>(
            await IpLookupEndpoints.FilingTypesAsync("patent", "US", user, Context(), NullLogger<Program>.Instance, default)).Items;

        items.Select(i => i.Code).Should().BeEquivalentTo(
            ["US-PAT-PROV", "US-PAT-UTIL", "US-PAT-CON", "US-PAT-CIP", "US-PAT-DIV", "US-PAT-NS", "US-PAT-BYP", "US-PAT-RE", "US-PAT-PLANT"],
            "design §5.5.3: the nine US patent types; the generic XX-PAT types are shadowed at an office that has its own");
        items.Should().OnlyContain(i => i.Code.Contains("-PAT-"), "no trademark or design type");
        items.Single(i => i.Code == "US-PAT-CON").Should().Match<IpLookupEndpoints.IpLookupFilingType>(
            i => i.ParentRule == "required" && i.ParentSameOffice && i.Name == "Continuation");
    }

    [Fact]
    public async Task FilingTypes_TheChoiceValueOfTheIpType_IsTheSameAsItsWord()
    {
        var user = FakeUser.WithSeed();

        var byValue = Items<IpLookupEndpoints.IpLookupFilingTypesResponse>(
            await IpLookupEndpoints.FilingTypesAsync("659490003", "US", user, Context(), NullLogger<Program>.Instance, default)).Items;
        var byWord = Items<IpLookupEndpoints.IpLookupFilingTypesResponse>(
            await IpLookupEndpoints.FilingTypesAsync("Trademark", "us", user, Context(), NullLogger<Program>.Instance, default)).Items;

        byValue.Select(i => i.Code).Should().Equal(byWord.Select(i => i.Code));
        byValue.Should().NotBeEmpty().And.OnlyContain(i => i.Code.Contains("-TM-"));
    }

    [Fact]
    public async Task FilingTypes_TheFirmsNamesApply_AndItsHiddenFilingTypesAreExcluded()
    {
        var user = FakeUser.WithSeed();
        user.Row("sprk_ipfilingtype_refs", "sprk_code", "US-PAT-PROV")["sprk_firmnameoverride"] = "Interim filing";
        user.Row("sprk_ipfilingtype_refs", "sprk_code", "US-PAT-RE")["sprk_ishidden"] = true;
        user.Row("sprk_ipfilingtype_refs", "sprk_code", "US-PAT-PLANT")["statecode"] = 1;

        var items = Items<IpLookupEndpoints.IpLookupFilingTypesResponse>(
            await IpLookupEndpoints.FilingTypesAsync("patent", "US", user, Context(), NullLogger<Program>.Instance, default)).Items;

        items.Select(i => i.Code).Should().NotContain(["US-PAT-RE", "US-PAT-PLANT"]).And.HaveCount(7);
        items.Single(i => i.Code == "US-PAT-PROV").Name.Should().Be("Interim filing", "the firm's name replaces the seeded one");
        items.Single(i => i.Code == "US-PAT-UTIL").Name.Should().Be("Utility application");
    }

    [Theory]
    [InlineData("ZZ")]
    [InlineData("US' or sprk_st3code ne 'x")]
    public async Task FilingTypes_AnUnknownOfficeCode_IsAnEmptyList_NotAnError(string office)
    {
        var user = FakeUser.WithSeed();

        var result = await IpLookupEndpoints.FilingTypesAsync("patent", office, user, Context(), NullLogger<Program>.Instance, default);

        Items<IpLookupEndpoints.IpLookupFilingTypesResponse>(result).Items.Should().BeEmpty();
        user.Requests.Should().NotContain(r => r.Contains("or sprk_st3code"), "a code of the wrong shape is never put in a filter");
    }

    [Theory]
    [InlineData(null, "US")]
    [InlineData("", "US")]
    [InlineData("bogus", "US")]
    [InlineData("659499999", "US")]
    [InlineData("patent", null)]
    [InlineData("patent", "  ")]
    public async Task FilingTypes_AMissingOrMalformedParameter_Is400_WithTheLookupCode(string? ipType, string? office)
    {
        var user = FakeUser.WithSeed();

        var result = await IpLookupEndpoints.FilingTypesAsync(ipType, office, user, Context(), NullLogger<Program>.Instance, default);

        ProblemOf(result, 400)["errorCode"].Should().Be(IpLookupEndpoints.ParameterInvalidCode);
        user.Requests.Should().BeEmpty("the shape is refused before any read");
    }

    [Fact]
    public async Task FilingTypes_ACallerDataverseDenies_Is403_AndAReferenceRowTheRulesCannotParse_Is500NotAShorterList()
    {
        var denied = FakeUser.WithSeed();
        denied.FailWith = DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "denied");
        ProblemOf(await IpLookupEndpoints.FilingTypesAsync("patent", "US", denied, Context(), NullLogger<Program>.Instance, default), 403);

        var broken = FakeUser.WithSeed();
        broken.Row("sprk_ipfilingtype_refs", "sprk_code", "US-PAT-CON")["sprk_parentrule"] = null;
        ProblemOf(await IpLookupEndpoints.FilingTypesAsync("patent", "US", broken, Context(), NullLogger<Program>.Instance, default), 500)["errorCode"]
            .Should().Be(IpErrorCodes.CheckFailed);
    }

    // =====================================================================================
    // Offices (FR-19 step 3)
    // =====================================================================================

    [Fact]
    public async Task Offices_ForAFilingType_AreTheOfficesWhereItIsValid_AndForAnIpType_TheOfficesWhereAnyIs()
    {
        var user = FakeUser.WithSeed();

        var forContinuation = Items<IpLookupEndpoints.IpLookupOfficesResponse>(
            await IpLookupEndpoints.OfficesAsync("patent", "US-PAT-CON", user, Context(), NullLogger<Program>.Instance, default)).Items;
        var forPatents = Items<IpLookupEndpoints.IpLookupOfficesResponse>(
            await IpLookupEndpoints.OfficesAsync("patent", null, user, Context(), NullLogger<Program>.Instance, default)).Items;
        var forTrademarks = Items<IpLookupEndpoints.IpLookupOfficesResponse>(
            await IpLookupEndpoints.OfficesAsync("trademark", null, user, Context(), NullLogger<Program>.Instance, default)).Items;

        forContinuation.Select(o => o.Code).Should().Equal("US");
        forPatents.Select(o => o.Code).Should().Contain(["US", "EP", "WO", "CN", "JP"]).And.NotContain("EM", "no patent filing type is valid at the EU trademark office");
        forTrademarks.Select(o => o.Code).Should().Contain(["US", "EM", "WO"]).And.NotContain("EP");
    }

    [Fact]
    public async Task Offices_AMalformedParameter_Is400()
    {
        var user = FakeUser.WithSeed();

        ProblemOf(await IpLookupEndpoints.OfficesAsync(null, null, user, Context(), NullLogger<Program>.Instance, default), 400);
        ProblemOf(await IpLookupEndpoints.OfficesAsync("patent", "US' or 1 eq 1", user, Context(), NullLogger<Program>.Instance, default), 400);
        user.Requests.Should().BeEmpty();
    }

    // =====================================================================================
    // Allowed parents (FR-25)
    // =====================================================================================

    [Fact]
    public async Task AllowedParents_ForAUsContinuation_AreOnlyTheUsPatentRightsOfThatFamily()
    {
        var user = FakeUser.WithSeed().WithRights();

        var items = Items<IpLookupEndpoints.IpLookupAllowedParentsResponse>(await IpLookupEndpoints.AllowedParentsAsync(
            "US-PAT-CON", FamilyOne.ToString(), "US", user, Context(), NullLogger<Program>.Instance, default)).Items;

        items.Select(i => i.ReferenceNumber).Should().Equal("P2027-0001-US01", "P2027-0001-US02");
        items.Select(i => i.FilingTypeCode).Should().OnlyContain(c => c!.StartsWith("US-PAT-"));
        items.Select(i => i.Id).Should().NotContain(Rights.Other.Id, "a right of another family is not a candidate");
        user.Requests.Single(r => r.StartsWith("sprk_iprights")).Should().NotContain("sprk_name", "a right's title is never selected");
    }

    [Fact]
    public async Task AllowedParents_TheOfficeNeedNotBeGiven_WhenTheFilingTypeIsValidAtOneOffice()
    {
        var user = FakeUser.WithSeed().WithRights();

        var items = Items<IpLookupEndpoints.IpLookupAllowedParentsResponse>(await IpLookupEndpoints.AllowedParentsAsync(
            "US-PAT-CON", FamilyOne.ToString(), null, user, Context(), NullLogger<Program>.Instance, default)).Items;

        items.Select(i => i.Id).Should().BeEquivalentTo([Rights.UsUtility.Id, Rights.UsContinuation.Id]);
    }

    [Fact]
    public async Task AllowedParents_AClosedRight_IsStillOffered_BecauseTheWritePathAllowsIt()
    {
        var user = FakeUser.WithSeed().WithRights();
        user.Row("sprk_iprights", "sprk_referencenumber", Rights.UsUtility.Number)["statecode"] = 1;

        var items = Items<IpLookupEndpoints.IpLookupAllowedParentsResponse>(await IpLookupEndpoints.AllowedParentsAsync(
            "US-PAT-CON", FamilyOne.ToString(), "US", user, Context(), NullLogger<Program>.Instance, default)).Items;

        items.Select(i => i.Id).Should().Contain(Rights.UsUtility.Id);
    }

    [Fact]
    public async Task AllowedParents_AFilingTypeWithoutASameOfficeRule_ReturnsEveryRightOfTheAllowedKind()
    {
        var user = FakeUser.WithSeed().WithRights();

        var items = Items<IpLookupEndpoints.IpLookupAllowedParentsResponse>(await IpLookupEndpoints.AllowedParentsAsync(
            "US-PAT-NS", FamilyOne.ToString(), null, user, Context(), NullLogger<Program>.Instance, default)).Items;

        items.Select(i => i.Id).Should().Equal(Rights.Pct.Id);
    }

    [Fact]
    public async Task AllowedParents_AFilingTypeThatTakesNoParent_IsAnEmptyList_AndAnUnknownOneIs404()
    {
        var user = FakeUser.WithSeed().WithRights();

        Items<IpLookupEndpoints.IpLookupAllowedParentsResponse>(await IpLookupEndpoints.AllowedParentsAsync(
            "US-PAT-UTIL", FamilyOne.ToString(), null, user, Context(), NullLogger<Program>.Instance, default)).Items.Should().BeEmpty();
        ProblemOf(await IpLookupEndpoints.AllowedParentsAsync(
            "NO-SUCH-CODE", FamilyOne.ToString(), null, user, Context(), NullLogger<Program>.Instance, default), 404);
    }

    [Fact]
    public async Task AllowedParents_ASameOfficeRuleOnAMultiOfficeFilingType_NeedsTheOffice()
    {
        var user = FakeUser.WithSeed().WithRights();

        ProblemOf(await IpLookupEndpoints.AllowedParentsAsync(
            "XX-PAT-DIV", FamilyOne.ToString(), null, user, Context(), NullLogger<Program>.Instance, default), 400)["errorCode"]
            .Should().Be(IpLookupEndpoints.ParameterInvalidCode);
        ProblemOf(await IpLookupEndpoints.AllowedParentsAsync(
            "XX-PAT-DIV", FamilyOne.ToString(), "ZZ", user, Context(), NullLogger<Program>.Instance, default), 400);
    }

    [Theory]
    [InlineData(null, "a0280000-0000-4000-8000-000000000001")]
    [InlineData("US-PAT-CON", null)]
    [InlineData("US-PAT-CON", "not-a-guid")]
    [InlineData("US-PAT-CON", "00000000-0000-0000-0000-000000000000")]
    [InlineData("US' or 1 eq 1", "a0280000-0000-4000-8000-000000000001")]
    public async Task AllowedParents_AMalformedParameter_Is400_BeforeAnyRead(string? filingType, string? familyId)
    {
        var user = FakeUser.WithSeed().WithRights();

        ProblemOf(await IpLookupEndpoints.AllowedParentsAsync(
            filingType, familyId, null, user, Context(), NullLogger<Program>.Instance, default), 400);
        user.Requests.Should().BeEmpty();
    }

    // =====================================================================================
    // Inventor matches (FR-13, NFR-04, ADR-015)
    // =====================================================================================

    [Fact]
    public async Task InventorMatches_ADifferentlyCasedOrSpacedName_ReturnsTheExistingInventor()
    {
        var user = FakeUser.WithSeed().WithInventors();

        var items = Items<IpLookupEndpoints.IpLookupInventorMatchesResponse>(await IpLookupEndpoints.MatchInventorsAsync(
            "  jane    DOE ", EmployerOne.ToString(), user, Context(), NullLogger<Program>.Instance, default)).Items;

        items.Select(i => (i.Id, i.MatchKind)).Should().Equal(
            (Inventors.JaneDoe, "exact"), (Inventors.DoeJane, "normalized"));
        items.Should().OnlyContain(i => i.EmployerId == EmployerOne, "another employer's Jane Doe is not offered");
    }

    [Fact]
    public async Task InventorMatches_WithNoEmployer_FindsOnlyInventorsWithNoneRecorded()
    {
        var user = FakeUser.WithSeed().WithInventors();

        var items = Items<IpLookupEndpoints.IpLookupInventorMatchesResponse>(await IpLookupEndpoints.MatchInventorsAsync(
            "Jane Doe", null, user, Context(), NullLogger<Program>.Instance, default)).Items;

        items.Select(i => i.Id).Should().Equal(Inventors.NoEmployerJaneDoe);
    }

    [Fact]
    public async Task InventorMatches_AskOnlyForTheUnsecuredColumns_AndLogNoName()
    {
        var user = FakeUser.WithSeed().WithInventors();
        var logger = new CapturingLogger();
        var context = Context();

        var result = await IpLookupEndpoints.MatchInventorsAsync(
            "Jane Doe", EmployerOne.ToString(), user, context, logger, default);

        Items<IpLookupEndpoints.IpLookupInventorMatchesResponse>(result).Items.Should().NotBeEmpty();
        var request = user.Requests.Single(r => r.StartsWith("sprk_ipinventors"));
        request.Should().Contain("sprk_name").And.NotContainAny("sprk_nationality", "sprk_residence", "sprk_mailingaddress", "sprk_employeeid");
        logger.Messages.Should().NotBeEmpty().And.OnlyContain(m => !m.Contains("Jane", StringComparison.OrdinalIgnoreCase)
            && !m.Contains("Doe", StringComparison.OrdinalIgnoreCase), "ADR-015: counts and ids, never a name");
        context.Response.Headers.CacheControl.ToString().Should().Be("no-store");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData("Jane Doe", "not-a-guid")]
    public async Task InventorMatches_AMissingNameOrABadEmployer_Is400(string? name, string? employerId)
    {
        var user = FakeUser.WithSeed().WithInventors();

        ProblemOf(await IpLookupEndpoints.MatchInventorsAsync(
            name, employerId, user, Context(), NullLogger<Program>.Instance, default), 400);
        user.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task InventorMatches_ACallerWithNoReadOnTheTable_Is403_AndAListThatContinuesOnAnotherPage_Is500()
    {
        var denied = FakeUser.WithSeed().WithInventors();
        denied.FailWith = DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "no prvReadsprk_ipinventor");
        ProblemOf(await IpLookupEndpoints.MatchInventorsAsync(
            "Jane Doe", EmployerOne.ToString(), denied, Context(), NullLogger<Program>.Instance, default), 403);

        var paged = FakeUser.WithSeed().WithInventors();
        paged.NextLink = true;
        ProblemOf(await IpLookupEndpoints.MatchInventorsAsync(
            "Jane Doe", EmployerOne.ToString(), paged, Context(), NullLogger<Program>.Instance, default), 500)["errorCode"]
            .Should().Be(IpErrorCodes.CheckFailed);
    }

    // =====================================================================================
    // The matcher
    // =====================================================================================

    [Theory]
    [InlineData("Jane Doe", "Jane Doe", 1)]
    [InlineData("jane   doe", "JANE DOE", 1)]
    [InlineData("Doe, Jane", "Jane Doe", 2)]
    [InlineData("Jane A. Doe", "Jane Doe", 2)]
    [InlineData("Dr. José Núñez", "Jose Nunez", 2)]
    public void Matcher_TheSamePerson_MatchesAtItsKind(string asked, string stored, int kind)
    {
        var id = Guid.NewGuid();

        var matches = IpInventorMatcher.Match(asked, EmployerOne, [new IpInventorCandidate(id, stored, EmployerOne, null)]);

        matches.Should().ContainSingle().Which.Should().Match<IpInventorMatch>(m => m.Inventor.Id == id && (int)m.Kind == kind);
    }

    [Theory]
    [InlineData("J. Doe", "Jane Doe")]
    [InlineData("John Smith Jr", "John Smith")]
    [InlineData("John A Smith", "John B Smith")]
    [InlineData("Jane Roe", "Jane Doe")]
    [InlineData("Doe", "Jane Doe")]
    [InlineData("", "Jane Doe")]
    public void Matcher_ADifferentPerson_IsNeverOffered(string asked, string stored)
    {
        IpInventorMatcher.Match(asked, EmployerOne, [new IpInventorCandidate(Guid.NewGuid(), stored, EmployerOne, null)]).Should().BeEmpty();
    }

    [Fact]
    public void Matcher_AnotherEmployersInventor_IsNeverOffered_AndTheOrderIsStrongestFirstThenNameThenId()
    {
        var low = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var high = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var matches = IpInventorMatcher.Match("Jane Doe", EmployerOne,
        [
            new IpInventorCandidate(Guid.NewGuid(), "Jane Doe", EmployerTwo, null),
            new IpInventorCandidate(high, "Jane Doe", EmployerOne, null),
            new IpInventorCandidate(Guid.NewGuid(), "Doe, Jane", EmployerOne, null),
            new IpInventorCandidate(low, "JANE DOE", EmployerOne, null),
        ]);

        matches.Select(m => m.Kind).Should().Equal(IpInventorMatchKind.Exact, IpInventorMatchKind.Exact, IpInventorMatchKind.Normalized);
        matches.Take(2).Select(m => m.Inventor.Id).Should().Equal(low, high);
    }

    // =====================================================================================
    // The routes as hosted: 401, the family filter's 403, the group's authorization
    // =====================================================================================

    [Theory]
    [InlineData("/api/ip/lookups/offices?ipType=patent")]
    [InlineData("/api/ip/lookups/filing-types?ipType=patent&office=US")]
    [InlineData("/api/ip/lookups/allowed-parents?filingType=US-PAT-CON&familyId=a0280000-0000-4000-8000-000000000001")]
    public async Task EveryLookupRoute_WithoutAuthentication_Returns401(string url)
    {
        var response = await _factory.CreateClient().GetAsync(url);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task InventorMatches_WithoutAuthentication_Returns401()
    {
        var response = await _factory.CreateClient().PostAsJsonAsync("/api/ip/lookups/inventor-matches",
            new IpLookupEndpoints.IpLookupInventorMatchesRequest("Jane Doe", null));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public void TheFourLookupRoutes_AreReadRoutes_InTheAuthorizedRateLimitedGroup_WithTheInventorNameNeverInTheUrl()
    {
        var endpoints = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api/ip/lookups/", StringComparison.Ordinal)).ToList();

        endpoints.Select(e => e.RoutePattern.RawText).Should().BeEquivalentTo(
            "/api/ip/lookups/offices", "/api/ip/lookups/filing-types", "/api/ip/lookups/allowed-parents", "/api/ip/lookups/inventor-matches");
        // inventor-matches is POST so the inventor's name never appears in a URL (NFR-04, ADR-015); the other three are GET.
        endpoints.Should().OnlyContain(e => e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.SequenceEqual(
            e.RoutePattern.RawText == "/api/ip/lookups/inventor-matches" ? new[] { "POST" } : new[] { "GET" }));
        endpoints.Should().OnlyContain(e => e.Metadata.GetOrderedMetadata<IAuthorizeData>().Any());
    }

    [Theory]
    [InlineData(StepZeroCallerKind.FlagTrue)]
    [InlineData(StepZeroCallerKind.NoSystemUserRow)]
    [InlineData(StepZeroCallerKind.LookupFault)]
    public async Task EveryLookup_ForACallerWhoIsNotAnInternalUser_Returns403_AndNothingIsRead(StepZeroCallerKind kind)
    {
        var user = FakeUser.WithSeed().WithRights();
        var probe = new CallerRecordAccessProbeDouble();
        probe.Answer("sprk_ipfamilies", FamilyOne, AccessRights.Read);
        var client = HostedClient(user, probe);
        Func<Task<HttpResponseMessage>>[] lookups =
        [
            () => client.GetAsync("/api/ip/lookups/offices?ipType=patent"),
            () => client.GetAsync("/api/ip/lookups/filing-types?ipType=patent&office=US"),
            () => client.GetAsync($"/api/ip/lookups/allowed-parents?filingType=US-PAT-CON&familyId={FamilyOne:D}"),
            () => client.PostAsJsonAsync("/api/ip/lookups/inventor-matches", new { name = "Jane Doe", employerId = EmployerOne }),
        ];
        _factory.CallerKind = kind;

        foreach (var lookup in lookups)
            await _factory.Caller.AssertRefusedAsync(await lookup(), kind, uniformNotFound: false);

        user.Requests.Should().BeEmpty();
        probe.Calls.Should().BeEmpty();

        _factory.CallerKind = StepZeroCallerKind.FlagFalse;
        foreach (var lookup in lookups)
            (await lookup()).StatusCode.Should().Be(HttpStatusCode.OK, "the control: an internal user's same request is answered");
        user.Requests.Should().NotBeEmpty();
    }

    [Fact]
    public async Task AllowedParents_ACallerWhoCannotReadTheFamily_Gets403_AndAnUnknownFamilyIsTheSame403_WithNoReadMade()
    {
        var user = FakeUser.WithSeed().WithRights();
        var probe = new CallerRecordAccessProbeDouble();
        probe.Answer("sprk_ipfamilies", FamilyTwo, AccessRights.None);
        var client = HostedClient(user, probe);

        var denied = await client.GetAsync($"/api/ip/lookups/allowed-parents?filingType=US-PAT-CON&familyId={FamilyTwo:D}");
        var unknown = await client.GetAsync($"/api/ip/lookups/allowed-parents?filingType=US-PAT-CON&familyId={Guid.NewGuid():D}");

        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        unknown.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var deniedBody = await denied.Content.ReadFromJsonAsync<JsonElement>();
        var unknownBody = await unknown.Content.ReadFromJsonAsync<JsonElement>();
        deniedBody.GetProperty("detail").GetString().Should().Be(unknownBody.GetProperty("detail").GetString(),
            "a denied and an unknown family are one answer");
        deniedBody.GetProperty("reasonCode").GetString().Should().Be(unknownBody.GetProperty("reasonCode").GetString());
        user.Requests.Should().BeEmpty("the filter decides before the handler reads anything");
    }

    [Fact]
    public async Task AllowedParents_ACallerWhoCanReadTheFamily_GetsTheListThroughTheHostedRoute()
    {
        var user = FakeUser.WithSeed().WithRights();
        var probe = new CallerRecordAccessProbeDouble();
        probe.Answer("sprk_ipfamilies", FamilyOne, AccessRights.Read);
        var client = HostedClient(user, probe);

        var response = await client.GetAsync($"/api/ip/lookups/allowed-parents?filingType=US-PAT-CON&familyId={FamilyOne:D}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid())
            .Should().BeEquivalentTo([Rights.UsUtility.Id, Rights.UsContinuation.Id]);
    }

    [Fact]
    public async Task AllowedParents_AMalformedRequest_Is400_NotA403_ThroughTheHostedRoute()
    {
        var client = HostedClient(FakeUser.WithSeed().WithRights(), new CallerRecordAccessProbeDouble());

        var response = await client.GetAsync("/api/ip/lookups/allowed-parents?filingType=US-PAT-CON");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private HttpClient HostedClient(FakeUser user, CallerRecordAccessProbe probe)
    {
        _factory.UserSlot.Set(user);
        _factory.ProbeSlot.Set(probe);
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");
        return client;
    }

    // =====================================================================================
    // Test doubles and data
    // =====================================================================================

    private static HttpContext Context() => new DefaultHttpContext { TraceIdentifier = "trace-028" };

    private static T Items<T>(IResult result) where T : class
    {
        result.Should().BeOfType<Ok<T>>($"a {typeof(T).Name} answer");
        return ((Ok<T>)result).Value!;
    }

    private static IDictionary<string, object?> ProblemOf(IResult result, int status)
    {
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(status);
        return problem.ProblemDetails.Extensions;
    }

    private static class Rights
    {
        public static readonly (Guid Id, string Number, string Code, string Office) UsUtility =
            (Guid.Parse("c0280000-0000-4000-8000-000000000001"), "P2027-0001-US01", "US-PAT-UTIL", "US");
        public static readonly (Guid Id, string Number, string Code, string Office) UsContinuation =
            (Guid.Parse("c0280000-0000-4000-8000-000000000002"), "P2027-0001-US02", "US-PAT-CON", "US");
        public static readonly (Guid Id, string Number, string Code, string Office) Ep =
            (Guid.Parse("c0280000-0000-4000-8000-000000000003"), "P2027-0001-EP01", "EP-PAT-APP", "EP");
        public static readonly (Guid Id, string Number, string Code, string Office) UsTrademark =
            (Guid.Parse("c0280000-0000-4000-8000-000000000004"), "P2027-0001-US03", "US-TM-APP", "US");
        public static readonly (Guid Id, string Number, string Code, string Office) Pct =
            (Guid.Parse("c0280000-0000-4000-8000-000000000005"), "P2027-0001-WO01", "WO-PAT-PCT", "WO");
        public static readonly (Guid Id, string Number, string Code, string Office) Other =
            (Guid.Parse("c0280000-0000-4000-8000-000000000006"), "P2027-0002-US01", "US-PAT-UTIL", "US");
    }

    private static class Inventors
    {
        public static readonly Guid JaneDoe = Guid.Parse("d0280000-0000-4000-8000-000000000001");
        public static readonly Guid DoeJane = Guid.Parse("d0280000-0000-4000-8000-000000000002");
        public static readonly Guid OtherEmployerJaneDoe = Guid.Parse("d0280000-0000-4000-8000-000000000003");
        public static readonly Guid JohnSmith = Guid.Parse("d0280000-0000-4000-8000-000000000004");
        public static readonly Guid NoEmployerJaneDoe = Guid.Parse("d0280000-0000-4000-8000-000000000005");
    }

    /// <summary>The caller's Dataverse client over in-memory tables: a small OData reader for the filters the routes send.</summary>
    private sealed class FakeUser : IDataverseUserClient
    {
        private static readonly Dictionary<string, string> IdColumns = new()
        {
            ["sprk_ipfilingtype_refs"] = "sprk_ipfilingtype_refid",
            ["sprk_countryregion_refs"] = "sprk_countryregion_refid",
            ["sprk_iprights"] = "sprk_iprightid",
            ["sprk_ipinventors"] = "sprk_ipinventorid",
        };

        private readonly Dictionary<string, List<JsonObject>> _tables = new();

        public List<string> Requests { get; } = [];

        public DataverseUserResponse? FailWith { get; set; }

        public bool NextLink { get; set; }

        public static FakeUser WithSeed()
        {
            var user = new FakeUser();
            var reference = Path.Combine(FindRoot(), "scripts", "seed-data", "reference");
            user._tables["sprk_ipfilingtype_refs"] = SeedRows(Path.Combine(reference, "sprk_ipfilingtype_ref.json"));
            user._tables["sprk_countryregion_refs"] = SeedRows(Path.Combine(reference, "sprk_countryregion_ref.json"));
            user._tables["sprk_iprights"] = [];
            user._tables["sprk_ipinventors"] = [];
            return user;
        }

        public FakeUser WithRights()
        {
            foreach (var (family, right) in new[]
                     {
                         (FamilyOne, Rights.UsUtility), (FamilyOne, Rights.UsContinuation), (FamilyOne, Rights.Ep),
                         (FamilyOne, Rights.UsTrademark), (FamilyOne, Rights.Pct), (FamilyTwo, Rights.Other),
                     })
            {
                _tables["sprk_iprights"].Add(new JsonObject
                {
                    ["sprk_iprightid"] = right.Id.ToString(),
                    ["sprk_name"] = "A confidential invention title",
                    ["sprk_referencenumber"] = right.Number,
                    ["sprk_applicationnumber"] = null,
                    ["_sprk_familyid_value"] = family.ToString(),
                    ["_sprk_filingtypeid_value"] = IdOf("sprk_ipfilingtype_refs", "sprk_code", right.Code),
                    ["_sprk_officeid_value"] = IdOf("sprk_countryregion_refs", "sprk_st3code", right.Office),
                    ["statecode"] = 0,
                });
            }

            return this;
        }

        public FakeUser WithInventors()
        {
            void Add(Guid id, string name, Guid? employer) => _tables["sprk_ipinventors"].Add(new JsonObject
            {
                ["sprk_ipinventorid"] = id.ToString(),
                ["sprk_name"] = name,
                ["_sprk_employerid_value"] = employer?.ToString(),
                ["sprk_inventorstatus"] = 659490000,
                ["statecode"] = 0,
                ["sprk_nationality"] = "secured value",
                ["sprk_employeeid"] = "secured value",
            });
            Add(Inventors.JaneDoe, "Jane Doe", EmployerOne);
            Add(Inventors.DoeJane, "Doe, Jane", EmployerOne);
            Add(Inventors.OtherEmployerJaneDoe, "Jane Doe", EmployerTwo);
            Add(Inventors.JohnSmith, "John Smith", EmployerOne);
            Add(Inventors.NoEmployerJaneDoe, "Jane Doe", null);
            return this;
        }

        public JsonObject Row(string entitySet, string column, string value) =>
            _tables[entitySet].Single(r => r[column]?.GetValue<string>() == value);

        private string IdOf(string entitySet, string column, string value) => Row(entitySet, column, value)[IdColumns[entitySet]]!.GetValue<string>();

        public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
        {
            Requests.Add(relativePath);
            if (FailWith is not null)
                return Task.FromResult(FailWith);

            var set = relativePath.Split('?')[0];
            var filter = Regex.Match(relativePath, @"\$filter=(.*?)(?:&\$|$)") is { Success: true } f ? f.Groups[1].Value : null;
            var select = Regex.Match(relativePath, @"\$select=(.*?)(?:&\$|$)").Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries);
            var idColumn = IdColumns[set];

            var rows = new JsonArray();
            foreach (var row in _tables[set].Where(r => filter is null || Matches(r, filter)))
            {
                var shaped = new JsonObject { [idColumn] = row[idColumn]!.GetValue<string>() };
                foreach (var column in select)
                {
                    if (row.ContainsKey(column))
                        shaped[column] = row[column]?.DeepClone();
                }

                rows.Add(shaped);
            }

            var body = new JsonObject { ["value"] = rows };
            if (NextLink)
                body["@odata.nextLink"] = "https://example.crm.dynamics.com/api/data/v9.2/next";
            return Task.FromResult(DataverseUserResponse.Ok(200, JsonDocument.Parse(body.ToJsonString()).RootElement.Clone()));
        }

        private static bool Matches(JsonObject row, string filter)
        {
            foreach (var clause in filter.Split(" and ", StringSplitOptions.TrimEntries))
            {
                var m = Regex.Match(clause, @"^(\w+) (eq|ne) (.+)$");
                m.Success.Should().BeTrue($"the fake reads only eq and ne clauses: {clause}");
                var actual = row[m.Groups[1].Value];
                if (m.Groups[1].Value == "statecode" && actual is null)
                    actual = 0;
                var raw = m.Groups[3].Value.Trim();
                var equal = raw switch
                {
                    "null" => actual is null,
                    _ when raw.StartsWith('\'') => actual?.ToString() == raw.Trim('\''),
                    _ when Guid.TryParse(raw, out var guid) => string.Equals(actual?.ToString(), guid.ToString("D"), StringComparison.OrdinalIgnoreCase),
                    _ => actual is not null && actual.ToString() == raw,
                };
                if (m.Groups[2].Value == "eq" ? !equal : equal)
                    return false;
            }

            return true;
        }

        private static List<JsonObject> SeedRows(string path) =>
            JsonNode.Parse(File.ReadAllText(path))!["rows"]!.AsArray().Select(r => r!.AsObject()).Select(o => (JsonObject)o.DeepClone()).ToList();

        private static string FindRoot()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "scripts", "seed-data", "reference")))
                    return dir.FullName;
            }

            throw new DirectoryNotFoundException("scripts/seed-data/reference not found above " + AppContext.BaseDirectory);
        }

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A lookup never writes.");

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A lookup never writes.");

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A lookup never writes.");

        public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A lookup never writes.");
    }

    /// <summary>A logger that keeps each rendered message, so a test can assert what a handler wrote (and did not).</summary>
    private sealed class CapturingLogger : ILogger<Program>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
