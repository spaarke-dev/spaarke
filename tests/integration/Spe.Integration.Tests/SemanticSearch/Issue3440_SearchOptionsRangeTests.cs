// Regression anchor for GitHub issue #3440. POST /api/ai/search accepted page options outside their documented ranges
// (options.limit 1-50, options.offset 0-1000, options.minScore 0.0-1.0) and searched them as sent: the ranges were
// declared with [Range] on SearchOptions, but a minimal-API endpoint does not run attribute validation. A value outside
// its range is now refused with a 400 naming the option, before the index is searched.
//
// Runs the real route, its authorization filter and the real SemanticSearchService over the #3422 fixture (index double,
// faked embeddings, Dataverse lookups and access answers).

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;
using Xunit;
using AppSearchOptions = Sprk.Bff.Api.Models.Ai.SemanticSearch.SearchOptions;

namespace Spe.Integration.Tests.SemanticSearch;

public sealed class Issue3440_SearchOptionsRangeTests : IClassFixture<Issue3422_CrossRecordPagingTests.RealSearchFixture>
{
    private const string Tenant = "tenant-3440";
    private const string MatterEntitySet = "sprk_matters";

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly Issue3422_CrossRecordPagingTests.RealSearchFixture _fixture;

    public Issue3440_SearchOptionsRangeTests(Issue3422_CrossRecordPagingTests.RealSearchFixture fixture)
    {
        _fixture = fixture;
        _fixture.Index.Reset();
        _fixture.Trim.Reset();
        _fixture.Clock.Reset();
    }

    public static TheoryData<string, AppSearchOptions, string> OutOfRange => new()
    {
        { "limit", new AppSearchOptions { Limit = 0 }, SearchErrorCodes.InvalidLimit },
        { "limit", new AppSearchOptions { Limit = -5 }, SearchErrorCodes.InvalidLimit },
        { "limit", new AppSearchOptions { Limit = 51 }, SearchErrorCodes.InvalidLimit },
        { "limit", new AppSearchOptions { Limit = 1000 }, SearchErrorCodes.InvalidLimit },
        { "offset", new AppSearchOptions { Limit = 5, Offset = -1 }, SearchErrorCodes.InvalidOffset },
        { "offset", new AppSearchOptions { Limit = 5, Offset = 1001 }, SearchErrorCodes.InvalidOffset },
        { "minScore", new AppSearchOptions { Limit = 5, MinScore = -0.1 }, SearchErrorCodes.InvalidMinScore },
        { "minScore", new AppSearchOptions { Limit = 5, MinScore = 1.5 }, SearchErrorCodes.InvalidMinScore },
    };

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public async Task AnOptionOutsideItsRange_IsRefusedWith400NamingTheOption_AndNeverSearched(
        string option, AppSearchOptions options, string code)
    {
        var (callerId, readable) = OneReadableDocument();

        var response = await PostAsync(callerId, WithinRecord(readable, options));

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
        var problem = JsonDocument.Parse(body).RootElement;
        problem.GetProperty("code").GetString().Should().Be(code);
        problem.GetProperty("option").GetString().Should().Be(option);
        problem.GetProperty("detail").GetString().Should().Contain($"options.{option}");
        _fixture.Index.Calls.Should().BeEmpty("a refused request never reaches the index");
    }

    public static TheoryData<AppSearchOptions> InRange => new()
    {
        new AppSearchOptions { Limit = 1 },
        new AppSearchOptions { Limit = 50 },
        new AppSearchOptions { Limit = 5, Offset = 0 },
        new AppSearchOptions { Limit = 5, Offset = 1000 },
        new AppSearchOptions { Limit = 5, MinScore = 0.0 },
        new AppSearchOptions { Limit = 5, MinScore = 1.0 },
    };

    [Theory]
    [MemberData(nameof(InRange))]
    public async Task AnOptionAtTheEdgeOfItsRange_IsSearchedAsBefore(AppSearchOptions options)
    {
        var (callerId, readable) = OneReadableDocument();

        var response = await PostAsync(callerId, WithinRecord(readable, options));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _fixture.Index.Calls.Should().NotBeEmpty();
        _fixture.Index.Calls[0].Skip.GetValueOrDefault().Should().Be(options.Offset, "an accepted offset is searched as sent");
        _fixture.Index.Calls[0].Size.Should().BeGreaterThanOrEqualTo(options.Limit, "an accepted limit is not clamped down");
    }

    [Theory]
    [InlineData("\"NaN\"")]
    [InlineData("\"Infinity\"")]
    [InlineData("1e999")]
    public async Task AMinScoreThatIsNotANumberInRange_IsRefused(string minScoreJson)
    {
        var (callerId, readable) = OneReadableDocument();
        var body = "{\"query\":\"*\",\"scope\":\"entity\",\"entityType\":\"matter\",\"entityId\":\"" + readable
                   + "\",\"options\":{\"limit\":5,\"hybridMode\":\"keywordOnly\",\"minScore\":" + minScoreJson + "}}";

        var response = await _fixture.CreateAuthenticatedClient(Tenant, callerId).PostAsync(
            "/api/ai/search", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, text);
        _fixture.Index.Calls.Should().BeEmpty("a refused request never reaches the index");
    }

    [Fact]
    public async Task ACrossRecordSearch_WithAnOffsetAboveTheRange_GetsTheCrossRecordRefusal()
    {
        var (callerId, _) = OneReadableDocument();
        var request = new SemanticSearchRequest
        {
            Query = "*",
            Scope = SearchScope.All,
            Options = new AppSearchOptions { Limit = 5, Offset = 2000, HybridMode = HybridSearchMode.KeywordOnly },
        };

        var response = await PostAsync(callerId, request);

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
        var problem = JsonDocument.Parse(body).RootElement;
        problem.GetProperty("code").GetString().Should().Be(SearchErrorCodes.InvalidOffset);
        problem.GetProperty("option").GetString().Should().Be("offset");
        problem.GetProperty("detail").GetString().Should().Contain("cursor", "a cross-record search is continued by cursor, whatever the offset");
        _fixture.Index.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ARequestWithNoOptions_IsSearchedAsBefore()
    {
        var (callerId, readable) = OneReadableDocument();

        var response = await PostAsync(callerId, WithinRecord(readable, options: null));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ACrossRecordSearch_WithALimitAboveTheRange_IsRefused()
    {
        var (callerId, _) = OneReadableDocument();
        var request = new SemanticSearchRequest
        {
            Query = "*",
            Scope = SearchScope.All,
            Options = new AppSearchOptions { Limit = 51, HybridMode = HybridSearchMode.KeywordOnly },
        };

        var response = await PostAsync(callerId, request);

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
        JsonDocument.Parse(body).RootElement.GetProperty("code").GetString().Should().Be(SearchErrorCodes.InvalidLimit);
        _fixture.Index.Calls.Should().BeEmpty();
    }

    private static SemanticSearchRequest WithinRecord(Guid matterId, AppSearchOptions? options) => new()
    {
        Query = "*",
        Scope = SearchScope.Entity,
        EntityType = "matter",
        EntityId = matterId.ToString(),
        Options = options is null ? null : options with { HybridMode = HybridSearchMode.KeywordOnly },
    };

    private Task<HttpResponseMessage> PostAsync(string callerId, SemanticSearchRequest request) =>
        _fixture.CreateAuthenticatedClient(Tenant, callerId).PostAsJsonAsync("/api/ai/search", request, Json);

    private (string CallerId, Guid Readable) OneReadableDocument()
    {
        var callerId = Guid.NewGuid().ToString();
        var readable = Guid.NewGuid();
        _fixture.Access.GrantRecord(callerId, MatterEntitySet, readable, AccessRights.Read);
        _fixture.Index.AddDocument("doc-00", readable, chunks: 1);
        return (callerId, readable);
    }
}
