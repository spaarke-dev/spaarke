using System.Net;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Services.Rules.Connectors.Odp;
using Sprk.Bff.Api.Services.Rules.Connectors.Tsdr;
using Sprk.Bff.Api.Tests.Services.Rules.Connectors.Odp;
using Sprk.Bff.Api.Tests.Services.Rules.Connectors.Tsdr;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Connectors.FeedWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Connectors;

/// <summary>spaarke-rules-engine-r1 tasks 502 and 503: where the two offices' clients send, as the host registers them. No request leaves the process.</summary>
public sealed class ConnectorClientTests
{
    [Theory]
    [InlineData(OdpClient.HttpClientName, "https://api.uspto.gov/")]
    [InlineData(TsdrClient.HttpClientName, "https://tsdrapi.uspto.gov/")]
    public void Each_client_sends_to_its_office_over_https_and_follows_no_redirect(string name, string address)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRulesModule();
        using var provider = services.BuildServiceProvider();

        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(name);
        var handler = provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(name);
        while (handler is DelegatingHandler { InnerHandler: { } inner })
            handler = inner;

        client.BaseAddress.Should().Be(new Uri(address));
        handler.Should().BeOfType<SocketsHttpHandler>().Which.AllowAutoRedirect.Should().BeFalse();
    }

    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(303)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task A_redirect_is_a_failure_and_is_not_followed(int status)
    {
        using var odp = new OdpWorld();
        using var tsdr = new TsdrWorld();
        foreach (var world in new FeedWorld[] { odp, tsdr })
        {
            world.Office.Answer = _ =>
            {
                var response = FakeOffice.Status((HttpStatusCode)status);
                response.Headers.Location = new Uri("https://other.example.test/");
                return response;
            };
        }

        var ofOdp = await odp.Services.GetRequiredService<OdpClient>().GetTransactionsAsync(WatchedNumber, SentinelKey, TimeSpan.Zero, CancellationToken.None);
        var ofTsdr = await tsdr.Services.GetRequiredService<TsdrClient>().GetStatusAsync(WatchedNumber, SentinelKey, TimeSpan.Zero, CancellationToken.None);

        (ofOdp.State, ofOdp.Code, ofOdp.Events.Count).Should().Be((ConnectorFetchState.Failed, $"odp.http_{status}", 0));
        (ofTsdr.State, ofTsdr.Code, ofTsdr.Events.Count).Should().Be((ConnectorFetchState.Failed, $"tsdr.http_{status}", 0));
        odp.Office.Requests.Should().ContainSingle();
        tsdr.Office.Requests.Should().ContainSingle();
    }
}
