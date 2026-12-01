// A document search's date range filters on a known date field only: filters.dateRange.field is createdAt or updatedAt
// (any case), or absent for createdAt. Any other value is refused with a 400 (INVALID_DATE_RANGE_FIELD) on the search
// and count routes, before the index is searched, and the filter builder never writes a field name it does not know.
//
// Runs the real routes, their authorization filter and the real SemanticSearchService over the #3422 fixture.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;
using Sprk.Bff.Api.Services.Ai.SemanticSearch;
using Xunit;
using AppSearchOptions = Sprk.Bff.Api.Models.Ai.SemanticSearch.SearchOptions;

namespace Spe.Integration.Tests.SemanticSearch;

public sealed class DateRangeFieldValidationTests : IClassFixture<Issue3422_CrossRecordPagingTests.RealSearchFixture>
{
    private const string Tenant = "tenant-daterange";
    private const string MatterEntitySet = "sprk_matters";

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly Issue3422_CrossRecordPagingTests.RealSearchFixture _fixture;

    public DateRangeFieldValidationTests(Issue3422_CrossRecordPagingTests.RealSearchFixture fixture)
    {
        _fixture = fixture;
        _fixture.Index.Reset();
        _fixture.Trim.Reset();
        _fixture.Clock.Reset();
    }

    [Theory]
    [InlineData("/api/ai/search", "fileName")]
    [InlineData("/api/ai/search", "")]
    [InlineData("/api/ai/search", "   ")]
    [InlineData("/api/ai/search", " createdAt ")]
    [InlineData("/api/ai/search", "createdAt desc")]
    [InlineData("/api/ai/search/count", "fileName")]
    [InlineData("/api/ai/search/count", "")]
    [InlineData("/api/ai/search/count", "   ")]
    [InlineData("/api/ai/search/count", " createdAt ")]
    [InlineData("/api/ai/search/count", "createdAt desc")]
    public async Task AnUnknownDateRangeField_IsRefusedWith400_AndNeverSearched(string route, string field)
    {
        var (callerId, readable) = OneReadableDocument();

        var response = await PostAsync(route, callerId, WithinRecord(readable, field));

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
        JsonDocument.Parse(body).RootElement.GetProperty("code").GetString().Should().Be(SearchErrorCodes.InvalidDateRangeField);
        _fixture.Index.Calls.Should().BeEmpty("a refused request never reaches the index");
    }

    [Theory]
    [InlineData("createdAt", "createdAt")]
    [InlineData("updatedAt", "updatedAt")]
    [InlineData("CREATEDAT", "createdAt")]
    [InlineData(null, "createdAt")]
    public async Task AKnownDateRangeField_IsSearched_OnThatField(string? field, string expectedField)
    {
        var (callerId, readable) = OneReadableDocument();

        var response = await PostAsync("/api/ai/search", callerId, WithinRecord(readable, field));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _fixture.Index.Calls.Should().NotBeEmpty();
        _fixture.Index.Calls[0].Filter.Should().Contain($"{expectedField} ge 2026-01-01");
    }

    [Theory]
    [InlineData("fileName")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" createdAt ")]
    [InlineData("createdAt desc")]
    public void TheFilterBuilder_NeverWritesAnUnknownField(string field)
    {
        var range = new DateRangeFilter { Field = field, From = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) };

        var build = () => SearchFilterBuilder.BuildDateRangeFilter(range);

        build.Should().Throw<ArgumentException>();
    }

    private static SemanticSearchRequest WithinRecord(Guid matterId, string? field) => new()
    {
        Query = "*",
        Scope = SearchScope.Entity,
        EntityType = "matter",
        EntityId = matterId.ToString(),
        Filters = new SearchFilters
        {
            DateRange = new DateRangeFilter { Field = field!, From = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) },
        },
        Options = new AppSearchOptions { Limit = 5, HybridMode = HybridSearchMode.KeywordOnly },
    };

    private Task<HttpResponseMessage> PostAsync(string route, string callerId, SemanticSearchRequest request) =>
        _fixture.CreateAuthenticatedClient(Tenant, callerId).PostAsJsonAsync(route, request, Json);

    private (string CallerId, Guid Readable) OneReadableDocument()
    {
        var callerId = Guid.NewGuid().ToString();
        var readable = Guid.NewGuid();
        _fixture.Access.GrantRecord(callerId, MatterEntitySet, readable, AccessRights.Read);
        _fixture.Index.AddDocument("doc-00", readable, chunks: 1);
        return (callerId, readable);
    }
}
