using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Azure.Core;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Office;

/// <summary>
/// HTTP contract of <c>GET /api/office/search/matter-types</c> (spaarkeai-word-add-in-r1 task 038): a small,
/// load-once list of active <c>sprk_mattertype_ref</c> rows for the pane's required Matter Type field.
/// </summary>
/// <remarks>
/// <para>
/// Per this project's boundary rules, this is a NEW file (not an addition to
/// <c>OfficeEndpointsContractTests.cs</c>), and it configures its OWN local double for
/// <see cref="DataverseWebApiClient"/> through a fixture of its own (<see cref="OfficeMatterTypeLookupHost"/>) rather than
/// modifying the shared <see cref="OfficeTestWebAppFactory"/> — the same "configure locally, don't touch the shared fixture"
/// approach <c>OfficeVersionSaveContractTests</c> uses for its own world. (Before bff-test-host-sharing-r1 task 024 it did so
/// with <c>WithWebHostBuilder</c>, one host per test.)
/// </para>
/// <para>
/// <see cref="DataverseWebApiClient"/> is a concrete class (registered as itself, ADR-010), so it is
/// mocked the same way the shared factory already mocks <c>SpeFileStore</c>: construct
/// <see cref="Mock{T}"/> with the real constructor's arguments and override the one virtual member the
/// code path calls (<c>QueryAsync</c>).
/// </para>
/// </remarks>
[Trait("status", "new")]
public class OfficeMatterTypeLookupContractTests
    : SharedHostTest<OfficeMatterTypeLookupHost>, IClassFixture<OfficeMatterTypeLookupHost>
{
    // bff-test-host-sharing-r1 task 024: one host for the class. A test that reads a reference list swaps the Dataverse client for
    // its own double (ClientWith); the tests that never reach it keep the host's default registration, as they did.
    public OfficeMatterTypeLookupContractTests(OfficeMatterTypeLookupHost fixture)
        : base(fixture)
    {
    }

    [Fact]
    public async Task Get_OfficeMatterTypes_WhenUnauthenticated_Returns401()
    {
        var client = Fixture.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Unauthenticated", "true");

        var response = await client.GetAsync("/api/office/search/matter-types");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Get_OfficeMatterTypes_ReturnsActiveRows_OrderedByName_NoQueryRequired()
    {
        // Arrange — a local DataverseWebApiClient double returning three unordered rows, one of which
        // has no name (must be dropped, never surfaced — same rule as MapSearchRow).
        var rows = new List<Dictionary<string, JsonElement>>
        {
            Row("""{ "sprk_mattertype_refid": "6cedd99b-30da-f011-8406-7ced8d1dc988", "sprk_mattertypename": "Trademark", "sprk_mattertypecode": "TMRK" }"""),
            Row("""{ "sprk_mattertype_refid": "11aed095-30da-f011-8406-7ced8d1dc988", "sprk_mattertypename": "Litigation", "sprk_mattertypecode": "LITG" }"""),
            Row("""{ "sprk_mattertype_refid": "46c35aa2-30da-f011-8406-7ced8d1dc988", "sprk_mattertypename": "" }"""),
        };

        var dataverseClientMock = new Mock<DataverseWebApiClient>(
            MockBehavior.Loose,
            Mock.Of<IConfiguration>(c => c["Dataverse:ServiceUrl"] == "https://test.crm.dynamics.com"),
            Mock.Of<ILogger<DataverseWebApiClient>>(),
            new NoOpTokenCredential(),
            (IConfidentialClientProvider)null!);
        dataverseClientMock
            .Setup(c => c.QueryAsync<Dictionary<string, JsonElement>>(
                "sprk_mattertype_refs",
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<int?>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(rows);

        var scopedClient = ClientWith(dataverseClientMock.Object);

        // Act
        var response = await scopedClient.GetAsync("/api/office/search/matter-types");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var result = await response.Content.ReadFromJsonAsync<ReferenceListResponse>();
        result.Should().NotBeNull();
        result!.Results.Should().HaveCount(2, "the unnamed row must be dropped");
        result.Results.Select(r => r.Name).Should().ContainInOrder("Litigation", "Trademark");
        result.Results.Should().Contain(r => r.Name == "Litigation" && r.Code == "LITG");

        dataverseClientMock.Verify(
            c => c.QueryAsync<Dictionary<string, JsonElement>>(
                "sprk_mattertype_refs",
                "statecode eq 0",
                It.IsAny<string?>(),
                It.IsAny<int?>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()),
            Times.Once,
            "only active (statecode eq 0) rows are requested");
    }

    // ── Task 100: the same route, generalized to /search/{list} ─────────────────────────────────────────

    [Theory]
    [InlineData("practice-areas", "sprk_practicearea_refs", "sprk_practicearea_refid,sprk_practiceareaname,sprk_practiceareacode",
        """{ "sprk_practicearea_refid": "b41377db-690e-f111-8342-7c1e520aa4df", "sprk_practiceareaname": "Appellate", "sprk_practiceareacode": "APPL" }""",
        "Appellate")]
    [InlineData("project-types", "sprk_projecttype_refs", "sprk_projecttype_refid,sprk_name",
        """{ "sprk_projecttype_refid": "0ed9d8ac-b018-f111-8343-7ced8d1dc988", "sprk_name": "Litigation" }""",
        "Litigation")]
    public async Task Get_ReferenceList_ReadsItsOwnTable_ActiveRowsOnly(
        string list, string entitySet, string select, string rowJson, string expectedName)
    {
        var dataverseClientMock = NewDataverseClientMock();
        dataverseClientMock
            .Setup(c => c.QueryAsync<Dictionary<string, JsonElement>>(
                entitySet, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Dictionary<string, JsonElement>> { Row(rowJson) });

        var scopedClient = ClientWith(dataverseClientMock.Object);

        var response = await scopedClient.GetAsync($"/api/office/search/{list}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<ReferenceListResponse>();
        result!.Results.Should().ContainSingle().Which.Name.Should().Be(expectedName);
        dataverseClientMock.Verify(
            c => c.QueryAsync<Dictionary<string, JsonElement>>(
                entitySet, "statecode eq 0", select, It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()),
            Times.Once, "each list reads its own table, active rows only, with its live columns");
    }

    [Theory]
    [InlineData("contacts")]
    [InlineData("sprk_matters")]
    [InlineData("systemusers")]
    public async Task Get_AnUnofferedList_Returns404_AndReadsNothing(string list)
    {
        var dataverseClientMock = NewDataverseClientMock();
        var scopedClient = ClientWith(dataverseClientMock.Object);

        var response = await scopedClient.GetAsync($"/api/office/search/{list}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        dataverseClientMock.Verify(
            c => c.QueryAsync<Dictionary<string, JsonElement>>(
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()),
            Times.Never, "the route reads only the closed table — never a table the caller names");
    }

    [Fact]
    public async Task Get_Entities_IsStillTheSearchRoute_NotAReferenceList()
    {
        // Route precedence: the literal /search/entities wins over /search/{list}. Without a query it is the
        // search's own 400, not the reference route's 404.
        // Signed in (the host's TestAuthHandler authenticates every request; the bearer states it for the reader and for
        // the route guard): since task 167's FallbackPolicy an ANONYMOUS request is 401 whether or not a route exists.
        var client = Fixture.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "test-token");
        var response = await client.GetAsync("/api/office/search/entities");

        response.StatusCode.Should().NotBe(HttpStatusCode.NotFound);
    }

    private static Mock<DataverseWebApiClient> NewDataverseClientMock() => new(
        MockBehavior.Loose,
        Mock.Of<IConfiguration>(c => c["Dataverse:ServiceUrl"] == "https://test.crm.dynamics.com"),
        Mock.Of<ILogger<DataverseWebApiClient>>(),
        new NoOpTokenCredential(),
        (IConfidentialClientProvider)null!);

    /// <summary>Makes <paramref name="client"/> the host's Dataverse client for the rest of this test, then returns a client of the host.</summary>
    private HttpClient ClientWith(DataverseWebApiClient client)
    {
        Fixture.DataverseClient.Set(client);
        return Fixture.CreateClient();
    }

    private static Dictionary<string, JsonElement> Row(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    /// <summary>A <see cref="TokenCredential"/> that answers instantly and never touches the network —
    /// local to this file per the "configure locally" boundary rule (mirrors the shared, but
    /// inaccessible, <c>TestTokenCredential.StubTokenCredential</c>).</summary>
    private sealed class NoOpTokenCredential : TokenCredential
    {
        private static AccessToken Token => new("stub-token-not-a-real-credential", DateTimeOffset.UtcNow.AddHours(1));

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => Token;

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new(Token);
    }
}

/// <summary>
/// bff-test-host-sharing-r1 task 024: ONE Office host per <see cref="OfficeMatterTypeLookupContractTests"/> class, where a test may swap the
/// app-only <see cref="DataverseWebApiClient"/> for its own double. It replaces the per-test
/// <c>_factory.WithWebHostBuilder(... services.RemoveAll&lt;DataverseWebApiClient&gt;() ...)</c> of the reference-list tests.
/// </summary>
/// <remarks>
/// <para><see cref="DataverseClient"/> is an <b>override slot</b> (owner-approved 2026-12-10, conversion-procedure §2), not a strict
/// <see cref="Slot{T}"/>: unset, the host registers what the old per-test host registered for a test that did not swap it (the
/// production client, read from the registration in place — <see cref="RegisteredDefault.Of{T}"/>, never a hard-coded double).
/// Two tests of the class (the unauthenticated 401 and the <c>/search/entities</c> route precedence) never reach the reference
/// lists and keep that default. Every test that sets it asserts what the double received, or the route's answer to it.</para>
/// <para>The client is a singleton in production (<c>SpeAdminModule</c>); its only consumer on these routes is the scoped
/// <c>OfficeSearchService</c>, so the override is registered scoped and read at each request. The caches and the ownership double are
/// reset by the base shared mode (<see cref="OfficeTestWebAppFactory.EnableSharedHost"/>).</para>
/// </remarks>
public sealed class OfficeMatterTypeLookupHost : OfficeTestWebAppFactory, ISharedHostFixture
{
    public OfficeMatterTypeLookupHost()
    {
        SharedHost = new SharedHostFixture(GetType());
        EnableSharedHost(SharedHost);
        DataverseClient = SharedHost.CreateSlot<DataverseWebApiClient>();
    }

    /// <summary>The reset registry and overlap guard for this fixture (<see cref="ISharedHostFixture"/>).</summary>
    public SharedHostFixture SharedHost { get; }

    /// <summary>Override: the app-only Dataverse client for the rest of the test (unset = the host's registered one).</summary>
    public Slot<DataverseWebApiClient> DataverseClient { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            var defaultClient = RegisteredDefault.Of<DataverseWebApiClient>(services);
            services.RemoveAll<DataverseWebApiClient>();
            services.AddScoped(sp => DataverseClient.IsSet ? DataverseClient.Current : defaultClient(sp));
        });
    }
}
