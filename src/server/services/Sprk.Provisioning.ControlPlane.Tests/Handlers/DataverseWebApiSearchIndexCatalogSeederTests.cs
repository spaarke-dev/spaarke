// -----------------------------------------------------------------------------
// DataverseWebApiSearchIndexCatalogSeederTests.cs
//
// #2429, owner decision 2026-10-29 (B): H12b scope "search-index catalog" (DataverseWebApiSearchIndexCatalogSeeder). One
// sprk_aisearchindex row per index H2b verified, owned on the create by the Customer Configuration Owners team (FR-39), read
// back; a missing team id, endpoint or index list fails closed with no request; an existing row is never written (drift and a
// foreign owner are reported); a re-run writes nothing.
//
// ADR-038: a real HttpClient over a hand-rolled stateful fake Dataverse (no Mock<HttpMessageHandler>), which applies the POSTs it
// receives so the seeder's read-back sees what it wrote.
// -----------------------------------------------------------------------------

using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers.AiSearchIndex;
using Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

public sealed partial class DataverseWebApiSearchIndexCatalogSeederTests
{
    private const string TenantId = "00000000-1111-2222-3333-444444444444";
    private const string EnvUrl = "https://acme.crm.dynamics.com/";
    private const string SearchEndpoint = "https://srch-acme-prod.search.windows.net";
    private const int TargetEntityTypeAll = 100000000;

    private static readonly Guid TeamId = Guid.Parse("c0c0c0c0-1111-4111-8111-000000000039");
    private static readonly Guid OtherOwnerId = Guid.Parse("0a0a0a0a-2222-4222-8222-000000000001");

    /// <summary>What H2b records in InterStepState.AiSearchIndexNames: the canonical catalog, in order.</summary>
    private static readonly IReadOnlyList<string> H2bIndexNames = new CanonicalIndexCatalog().CanonicalIndexNames.ToList();

    [Fact]
    public async Task SeedAsync_NothingExists_CreatesOneRowPerCatalogIndex_OwnedOnTheCreate_OneDefault()
    {
        var fake = new FakeDataverse();

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        var posts = fake.Posts.Select(p => JsonNode.Parse(p.Body!)!.AsObject()).ToList();

        // Parity: the seed's names are exactly the canonical catalog's names, in its order.
        posts.Select(p => p["sprk_searchindexname"]!.GetValue<string>()).Should().Equal(new CanonicalIndexCatalog().CanonicalIndexNames);
        posts.Should().OnlyContain(p => p["ownerid@odata.bind"]!.GetValue<string>() == $"/teams({TeamId:D})", "FR-39: the owner is set on the create");
        posts.Should().OnlyContain(p => p["sprk_endpoint"]!.GetValue<string>() == SearchEndpoint);
        posts.Should().OnlyContain(p => p["sprk_targetentitytype"]!.GetValue<int>() == TargetEntityTypeAll);
        posts.Select(p => p["sprk_displayorder"]!.GetValue<int>()).Should().Equal(10, 20, 30, 40, 50, 60, 70);
        posts.Should().ContainSingle(p => p["sprk_isdefault"]!.GetValue<bool>())
            .Which["sprk_searchindexname"]!.GetValue<string>().Should().Be(CanonicalIndexCatalog.KnowledgeIndexName);
        posts.Single(p => p["sprk_searchindexname"]!.GetValue<string>() == "spaarke-files-index")["sprk_displayname"]!.GetValue<string>()
            .Should().Be("Files");
        posts.Single(p => p["sprk_searchindexname"]!.GetValue<string>() == "spaarke-session-files")["sprk_displayname"]!.GetValue<string>()
            .Should().Be("Session Files");

        fake.Rows.Should().HaveCount(H2bIndexNames.Count);
        fake.Rows.Should().OnlyContain(r => r["_ownerid_value"]!.GetValue<string>() == TeamId.ToString("D"));
        fake.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get || r.Method == HttpMethod.Post, "no PATCH, no Assign");
        fake.Requests.Should().NotContain(r => r.Uri.AbsolutePath.Contains("businessunit"), "no business unit gets sprk_ai_search_index");
        result.Diagnostic.Should().Contain("7 created").And.Contain(TeamId.ToString("D"));
    }

    [Fact]
    public async Task SeedAsync_ReRun_WritesNothing_AndReportsEveryRowUnchanged()
    {
        var fake = new FakeDataverse();
        await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);
        fake.Requests.Clear();

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get);
        fake.Rows.Should().HaveCount(H2bIndexNames.Count);
        result.Diagnostic.Should().Contain("0 created").And.Contain("7 unchanged").And.NotContain("DRIFTED").And.NotContain("NOT re-owned");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task SeedAsync_ConfigurationTeamIdMissingOrNotAGuid_FailsClosed_NothingReadOrWritten(string? teamId)
    {
        var fake = new FakeDataverse();
        var credential = new FakeCredential();

        var result = await BuildSeeder(fake, credential).SeedAsync(Input(teamId: teamId, keepNullTeam: true), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("CustomerConfigurationOwnerTeamId").And.Contain("Nothing was read or written");
        fake.Requests.Should().BeEmpty();
        credential.Calls.Should().Be(0);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("empty")]
    [InlineData("retired")]
    [InlineData("unknown")]
    [InlineData("duplicate")]
    [InlineData("noKnowledgeIndex")]
    public async Task SeedAsync_IndexListNotSeedable_FailsClosed_NothingReadOrWritten(string shape)
    {
        IReadOnlyList<string>? names = shape switch
        {
            "missing" => null,
            "empty" => [],
            "retired" => [.. H2bIndexNames, "spaarke-knowledge-index"],
            "unknown" => [.. H2bIndexNames, "spaarke-other-index"],
            "duplicate" => [.. H2bIndexNames, H2bIndexNames[1]],
            "noKnowledgeIndex" => H2bIndexNames.Where(n => n != CanonicalIndexCatalog.KnowledgeIndexName).ToList(),
            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
        };
        var fake = new FakeDataverse();

        var result = await BuildSeeder(fake).SeedAsync(Input(names: names, keepNullNames: true), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("AiSearchIndexNames").And.Contain("Nothing was read or written");
        fake.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("srch-acme.search.windows.net")]
    [InlineData("http://srch-acme.search.windows.net")]
    public async Task SeedAsync_SearchEndpointMissingOrNotHttps_FailsClosed_NothingReadOrWritten(string? endpoint)
    {
        var fake = new FakeDataverse();

        var result = await BuildSeeder(fake).SeedAsync(Input(endpoint: endpoint, keepNullEndpoint: true), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("AiSearchEndpoint").And.Contain("Nothing was read or written");
        fake.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task SeedAsync_EndpointWithTrailingSlashAndPath_IsStoredAsSchemeAndHost()
    {
        var fake = new FakeDataverse();

        var result = await BuildSeeder(fake).SeedAsync(Input(endpoint: SearchEndpoint + "/indexes/"), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Rows.Should().OnlyContain(r => r["sprk_endpoint"]!.GetValue<string>() == SearchEndpoint);
    }

    [Fact]
    public async Task SeedAsync_ExistingRowOwnedByAnotherOwner_IsNamed_NeverReowned_NoWriteForIt()
    {
        var fake = new FakeDataverse();
        await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);
        var files = fake.Row(CanonicalIndexCatalog.KnowledgeIndexName);
        files["_ownerid_value"] = OtherOwnerId.ToString("D");
        fake.Requests.Clear();

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, "report only");
        fake.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get, "an existing row is never re-owned or written");
        files["_ownerid_value"]!.GetValue<string>().Should().Be(OtherOwnerId.ToString("D"));
        result.Diagnostic.Should().Contain("1 existing row(s) are owned by someone other than the Customer Configuration Owners team")
            .And.Contain("NOT re-owned").And.Contain(CanonicalIndexCatalog.KnowledgeIndexName).And.Contain(OtherOwnerId.ToString("D"));
    }

    [Fact]
    public async Task SeedAsync_ExistingRowDrifted_IsReported_NeverOverwritten_MissingRowsStillCreated()
    {
        var fake = new FakeDataverse();
        await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);
        var records = fake.Row("spaarke-records-index");
        records["sprk_displayname"] = "Matters and Projects";   // an administrator renamed it
        records["statecode"] = 1;                                // and deactivated it
        fake.Rows.Remove(fake.Row("spaarke-invoices-index"));    // and deleted another
        fake.Requests.Clear();

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Ok, result.Diagnostic);
        fake.Posts.Should().ContainSingle().Which.Body.Should().Contain("spaarke-invoices-index");
        fake.Requests.Should().NotContain(r => r.Method != HttpMethod.Get && r.Method != HttpMethod.Post, "no PATCH: drift is never overwritten");
        records["sprk_displayname"]!.GetValue<string>().Should().Be("Matters and Projects");
        records["statecode"]!.GetValue<int>().Should().Be(1);
        result.Diagnostic.Should().Contain("DRIFTED").And.Contain("spaarke-records-index")
            .And.Contain("sprk_displayname live='Matters and Projects' seed='Records'").And.Contain("statecode live='1'")
            .And.Contain("1 created").And.Contain("5 unchanged");
    }

    [Fact]
    public async Task SeedAsync_CreatedRowReadsBackWithAnotherOwner_Fails()
    {
        var fake = new FakeDataverse { OwnerOnCreate = OtherOwnerId };   // Dataverse ignored the bind

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("read-back differs").And.Contain($"ownerid live='{OtherOwnerId:D}' expected='{TeamId:D}'")
            .And.Contain("does not retry under another owner");
    }

    [Fact]
    public async Task SeedAsync_CreateRefused_Fails_WithTheStatus()
    {
        var fake = new FakeDataverse { FailPostStatus = HttpStatusCode.Forbidden };

        var result = await BuildSeeder(fake).SeedAsync(Input(), CancellationToken.None);

        result.Status.Should().Be(AppConfigSeederStatus.Failed);
        result.Diagnostic.Should().Contain("POST").And.Contain("403");
        fake.Posts.Should().HaveCount(1, "the first refused create stops the scope");
    }

    [Fact]
    public void Seeder_IsRegisteredInH12b_RightAfterTheFieldMappingSeeder()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddH12bAppConfigSeedHandler(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var order = scope.ServiceProvider.GetServices<IAppConfigSeeder>().Select(s => s.ScopeName).ToList();

        order.Should().ContainSingle(s => s == AppConfigSeedScopes.SearchIndexCatalog);
        order.IndexOf(AppConfigSeedScopes.SearchIndexCatalog).Should().Be(order.IndexOf(AppConfigSeedScopes.FieldMapping) + 1);
        order.Should().HaveCount(9);
        order.Should().OnlyHaveUniqueItems();
    }

    // ======================= helpers =======================

    private static AppConfigSeedInput Input(
        string? teamId = null, bool keepNullTeam = false,
        IReadOnlyList<string>? names = null, bool keepNullNames = false,
        string? endpoint = null, bool keepNullEndpoint = false)
        => new("acme", TenantId, EnvUrl,
            CustomerConfigurationOwnerTeamId: teamId ?? (keepNullTeam ? null : TeamId.ToString("D")),
            AiSearchEndpoint: endpoint ?? (keepNullEndpoint ? null : SearchEndpoint),
            AiSearchIndexNames: names ?? (keepNullNames ? null : H2bIndexNames));

    private static DataverseWebApiSearchIndexCatalogSeeder BuildSeeder(FakeDataverse fake, FakeCredential? credential = null)
    {
        var used = credential ?? new FakeCredential();
        return new DataverseWebApiSearchIndexCatalogSeeder(
            new HttpClient(fake), Options.Create(new AppConfigSeedOptions()), new CanonicalIndexCatalog(),
            NullLogger<DataverseWebApiSearchIndexCatalogSeeder>.Instance, _ => used);
    }

    private sealed class FakeCredential : TokenCredential
    {
        public int Calls { get; private set; }

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            Calls++;
            return new AccessToken("fake-token", DateTimeOffset.UtcNow.AddHours(1));
        }

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    /// <summary>
    /// A small stateful <c>sprk_aisearchindexes</c> table: answers the find-by-name query and stores each POST (owner from the
    /// <c>ownerid@odata.bind</c>, else the caller, as Dataverse does; <see cref="OwnerOnCreate"/> overrides it).
    /// </summary>
    private sealed partial class FakeDataverse : HttpMessageHandler
    {
        private static readonly Guid ProvisioningIdentityId = Guid.Parse("0b0b0b0b-3333-4333-8333-000000000001");

        public List<JsonObject> Rows { get; } = new();

        public Guid? OwnerOnCreate { get; set; }

        public HttpStatusCode? FailPostStatus { get; set; }

        public List<(HttpMethod Method, Uri Uri, string? Body)> Requests { get; } = new();

        public List<(HttpMethod Method, Uri Uri, string? Body)> Posts => Requests.Where(r => r.Method == HttpMethod.Post).ToList();

        public JsonObject Row(string name) => Rows.Single(r => r["sprk_searchindexname"]!.GetValue<string>() == name);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            Requests.Add((request.Method, request.RequestUri!, body));
            var path = request.RequestUri!.AbsolutePath;
            if (!path.EndsWith("/sprk_aisearchindexes", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"unexpected {request.Method} {request.RequestUri}");
            }

            if (request.Method == HttpMethod.Get)
            {
                var name = NameFilter().Match(Uri.UnescapeDataString(request.RequestUri.Query)).Groups[1].Value;
                var rows = Rows.Where(r => r["sprk_searchindexname"]!.GetValue<string>() == name).Select(r => (JsonNode)r.DeepClone()).ToArray();
                return Json(HttpStatusCode.OK, new JsonObject { ["value"] = new JsonArray(rows) }.ToJsonString());
            }

            if (request.Method != HttpMethod.Post)
            {
                throw new InvalidOperationException($"unexpected {request.Method} {request.RequestUri}");
            }

            if (FailPostStatus is { } status)
            {
                return Json(status, "{\"error\":{\"message\":\"refused\"}}");
            }

            var source = JsonNode.Parse(body!)!.AsObject();
            var row = new JsonObject { ["sprk_aisearchindexid"] = Guid.NewGuid().ToString("D"), ["statecode"] = 0 };
            foreach (var property in source.Where(p => !p.Key.EndsWith("@odata.bind", StringComparison.Ordinal)))
            {
                row[property.Key] = property.Value?.DeepClone();
            }

            var owner = source.TryGetPropertyValue("ownerid@odata.bind", out var bind)
                ? GuidInParentheses().Match(bind!.GetValue<string>()).Groups[1].Value
                : ProvisioningIdentityId.ToString("D");
            row["_ownerid_value"] = OwnerOnCreate is { } forced ? forced.ToString("D") : owner;
            Rows.Add(row);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string json)
            => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        [GeneratedRegex(@"sprk_searchindexname eq '([^']*)'")]
        private static partial Regex NameFilter();

        [GeneratedRegex(@"\(([0-9a-fA-F-]{36})\)")]
        private static partial Regex GuidInParentheses();
    }
}
