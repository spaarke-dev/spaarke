using System.Net;
using System.Text;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Xunit;

namespace Sprk.Bff.Api.Tests.Infrastructure.ExternalAccess;

/// <summary>
/// spaarke-rules-engine-r1 Q-301-1: the REAL <see cref="ExternalDataService.GetEventTypesAsync"/> query and mapping. The read asks
/// Dataverse for the hand-maintained <c>sprk_eventtype_ref</c> rows (blank <c>sprk_catalogkind</c>) and only those rules catalog rows
/// that require a due date (the PATCH's due-date rule), and marks a row with a catalog kind <c>IsCatalog</c>, which
/// <see cref="ExternalDataService.CreatableEventTypes"/> never offers. The routes over this read are pinned by
/// <c>ExternalEventTypeCatalogFilterContractTests</c>.
/// </summary>
public sealed class ExternalDataServiceEventTypeReadTests
{
    private const string HandRow = "a3010000-0000-4000-8000-0000000071e1";
    private const string CatalogRow = "a3010000-0000-4000-8000-0000000071c2";

    [Fact]
    public async Task GetEventTypes_FiltersOutCatalogRowsInTheQuery_ExceptThoseThatRequireADueDate()
    {
        var handler = new Handler("{\"value\":[]}");

        await NewService(handler).GetEventTypesAsync();

        var url = Uri.UnescapeDataString(handler.Urls.Should().ContainSingle().Subject);
        url.Should().Contain("/sprk_eventtype_refs?");
        url.Should().Contain("$filter=sprk_catalogkind eq null or sprk_requiredduedate eq true",
            "the ~1,600 catalog rows are never paged through, capped or probed; a hand-maintained row (blank kind) always is read");
        url.Should().MatchRegex(@"\$select=[^&]*\bsprk_catalogkind\b", "the kind is read so a catalog row can be marked");
    }

    [Fact]
    public async Task GetEventTypes_MarksARowWithACatalogKind_AndNotAHandMaintainedRow()
    {
        var handler = new Handler("{\"value\":["
            + $"{{\"sprk_eventtype_refid\":\"{HandRow}\",\"sprk_name\":\"Hearing\",\"sprk_requiredduedate\":false,\"statecode\":0,\"sprk_catalogkind\":null}},"
            + $"{{\"sprk_eventtype_refid\":\"{CatalogRow}\",\"sprk_name\":\"Office action mailed\",\"sprk_requiredduedate\":true,\"statecode\":0,\"sprk_catalogkind\":100000000}}"
            + "]}");

        var types = await NewService(handler).GetEventTypesAsync();

        types.Should().BeEquivalentTo(new[]
        {
            new ExternalDataService.EventTypeOption(Guid.Parse(HandRow), "Hearing", RequiresDueDate: false, IsActive: true, IsCatalog: false),
            new ExternalDataService.EventTypeOption(Guid.Parse(CatalogRow), "Office action mailed", RequiresDueDate: true, IsActive: true, IsCatalog: true),
        });
        ExternalDataService.CreatableEventTypes(types, null, null).Select(t => t.Id)
            .Should().Equal(new[] { Guid.Parse(HandRow) }, "the catalog row is read for the due-date rule only, never offered");
    }

    private static ExternalDataService NewService(HttpMessageHandler handler)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "https://org.test" })
            .Build();
        return new ExternalDataService(new HttpClient(handler), config, new StubCredential(), NullLogger<ExternalDataService>.Instance);
    }

    private sealed class Handler(string body) : HttpMessageHandler
    {
        public List<string> Urls { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Urls.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class StubCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("test-token", DateTimeOffset.MaxValue);

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new(new AccessToken("test-token", DateTimeOffset.MaxValue));
    }
}
