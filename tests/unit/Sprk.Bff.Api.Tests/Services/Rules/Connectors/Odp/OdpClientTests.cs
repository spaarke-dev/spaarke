using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Services.Rules.Connectors.Odp;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Connectors.FeedWorld;
using static Sprk.Bff.Api.Tests.Services.Rules.Connectors.Odp.OdpWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Connectors.Odp;

/// <summary>spaarke-rules-engine-r1 task 502: the one sender (serial, paced, no redirects) and the tolerant reader.</summary>
public class OdpClientTests
{
    [Fact]
    public async Task Requests_under_one_key_never_overlap()
    {
        using var world = new OdpWorld();
        world.Office.Latency = TimeSpan.FromMilliseconds(30);
        var client = world.Services.GetRequiredService<OdpClient>();

        await Task.WhenAll(Enumerable.Range(1, 5).Select(i =>
            client.GetTransactionsAsync($"9900000{i}", SentinelKey, TimeSpan.Zero, CancellationToken.None)));

        world.Office.Requests.Should().HaveCount(5);
        world.Office.MostAtOnce.Should().Be(1);
    }

    [Fact]
    public async Task Requests_are_paced_by_the_configured_interval()
    {
        using var world = new OdpWorld();
        var client = world.Services.GetRequiredService<OdpClient>();

        await client.GetTransactionsAsync(WatchedNumber, SentinelKey, TimeSpan.FromSeconds(2), CancellationToken.None);
        await client.GetTransactionsAsync(WatchedNumber, SentinelKey, TimeSpan.FromSeconds(2), CancellationToken.None);

        world.Time.Delays.Should().Equal(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void The_transport_follows_no_redirect()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        Sprk.Bff.Api.Infrastructure.DI.RulesModule.AddRulesModule(services);
        using var provider = services.BuildServiceProvider();

        var handler = provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(OdpClient.HttpClientName);
        while (handler is DelegatingHandler { InnerHandler: { } inner })
            handler = inner;

        handler.Should().BeOfType<SocketsHttpHandler>().Which.AllowAutoRedirect.Should().BeFalse();
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"count":0}""")]
    [InlineData("""{"patentFileWrapperDataBag":[{"applicationNumberText":"99000001"}]}""")]
    [InlineData("""{"patentFileWrapperDataBag":[]}""")]
    [InlineData("""{"patentFileWrapperDataBag":[{"eventDataBag":[]}]}""")]
    [InlineData("""{"patentFileWrapperDataBag":[{"applicationNumberText":99000001,"eventDataBag":[]}]}""")]
    [InlineData("""{"patentFileWrapperDataBag":[{"applicationNumberText":"99000777","eventDataBag":[]}]}""")]
    [InlineData("""{"patentFileWrapperDataBag":[{"applicationNumberText":"99000001","eventDataBag":[]},{"eventDataBag":[]}]}""")]
    public void A_response_without_the_expected_bags_is_a_failure_not_an_empty_history(string body)
    {
        var fetch = OdpEventMapper.Parse(body, WatchedNumber);

        fetch.State.Should().Be(ConnectorFetchState.Failed);
        fetch.Code.Should().Be("odp.response_shape");
    }

    [Fact]
    public void A_matching_bag_with_no_events_is_an_empty_history()
    {
        var fetch = OdpEventMapper.Parse(Transactions(WatchedNumber), WatchedNumber);

        fetch.State.Should().Be(ConnectorFetchState.Ok);
        fetch.Events.Should().BeEmpty();
    }

    [Fact]
    public void The_number_is_compared_as_a_number_and_unknown_fields_are_ignored()
    {
        var fetch = OdpEventMapper.Parse(Fixture("odp-response-transactions-synthetic.json").Replace("\"99000001\"", "\"99/000,001\""), WatchedNumber);

        fetch.Events.Should().Equal(new OfficeEvent("MCTNF", new DateOnly(2026, 9, 30)), new OfficeEvent("CTNF", new DateOnly(2026, 9, 29)));
        fetch.Malformed.Should().Be(0);
    }
}
