using System.Net;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Services.Rules.Connectors.Odp;
using Sprk.Bff.Api.Services.Rules.Connectors.Tsdr;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Connectors.FeedWorld;
using static Sprk.Bff.Api.Tests.Services.Rules.Connectors.Tsdr.TsdrWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Connectors.Tsdr;

/// <summary>spaarke-rules-engine-r1 task 503: the one sender (serial, paced, no redirects) and the tolerant reader.</summary>
public class TsdrClientTests
{
    [Fact]
    public async Task Requests_under_one_key_never_overlap()
    {
        using var world = new TsdrWorld();
        world.Office.Latency = TimeSpan.FromMilliseconds(30);
        var client = world.Services.GetRequiredService<TsdrClient>();

        await Task.WhenAll(Enumerable.Range(1, 5).Select(i =>
            client.GetStatusAsync($"9900000{i}", SentinelKey, TimeSpan.Zero, CancellationToken.None)));

        world.Office.Requests.Should().HaveCount(5);
        world.Office.MostAtOnce.Should().Be(1);
    }

    [Fact]
    public async Task Requests_are_paced_by_the_configured_interval_and_neither_paced_nor_held_up_by_the_other_office()
    {
        using var world = new TsdrWorld();
        var underWay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        world.Office.Hold = request =>
        {
            if (request.RequestUri!.Host != new Uri(OdpClient.BaseAddress).Host)
                return Task.CompletedTask;
            underWay.TrySetResult();
            return answered.Task;
        };
        var limit = TimeSpan.FromSeconds(30);
        var other = world.Services.GetRequiredService<OdpClient>()
            .GetTransactionsAsync(WatchedNumber, SentinelKey, TimeSpan.Zero, CancellationToken.None);
        await underWay.Task.WaitAsync(limit);
        var client = world.Services.GetRequiredService<TsdrClient>();

        await client.GetStatusAsync(WatchedNumber, SentinelKey, TimeSpan.FromSeconds(2), CancellationToken.None).WaitAsync(limit);
        await client.GetStatusAsync(WatchedNumber, SentinelKey, TimeSpan.FromSeconds(2), CancellationToken.None).WaitAsync(limit);

        other.IsCompleted.Should().BeFalse("the other office has not answered yet");
        world.Office.Requests.Should().HaveCount(3);
        world.Time.Delays.Should().Equal(TimeSpan.FromSeconds(2));

        answered.SetResult();
        (await other.WaitAsync(limit)).State.Should().Be(ConnectorFetchState.NoRecord);
    }

    [Fact]
    public void The_default_pace_is_below_sixty_requests_a_minute()
    {
        new TsdrPollerOptions().MinRequestInterval.Should().BeGreaterThan(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void The_transport_follows_no_redirect()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRulesModule();
        using var provider = services.BuildServiceProvider();

        var handler = provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(TsdrClient.HttpClientName);
        while (handler is DelegatingHandler { InnerHandler: { } inner })
            handler = inner;

        handler.Should().BeOfType<SocketsHttpHandler>().Which.AllowAutoRedirect.Should().BeFalse();
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, nameof(ConnectorFetchState.NoRecord), null)]
    [InlineData(HttpStatusCode.NoContent, nameof(ConnectorFetchState.NoRecord), null)]
    [InlineData(HttpStatusCode.TooManyRequests, nameof(ConnectorFetchState.RateLimited), null)]
    [InlineData(HttpStatusCode.Unauthorized, nameof(ConnectorFetchState.KeyRefused), "tsdr.key_refused")]
    [InlineData(HttpStatusCode.Forbidden, nameof(ConnectorFetchState.KeyRefused), "tsdr.key_refused")]
    [InlineData(HttpStatusCode.BadRequest, nameof(ConnectorFetchState.Failed), "tsdr.http_400")]
    [InlineData(HttpStatusCode.Redirect, nameof(ConnectorFetchState.Failed), "tsdr.http_302")]
    public async Task Each_status_has_its_answer(HttpStatusCode status, string state, string? code)
    {
        using var world = new TsdrWorld();
        world.Office.Answer = _ => FakeOffice.Status(status);

        var fetch = await world.Services.GetRequiredService<TsdrClient>()
            .GetStatusAsync(WatchedNumber, SentinelKey, TimeSpan.Zero, CancellationToken.None);

        fetch.State.ToString().Should().Be(state);
        fetch.Code.Should().Be(code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"trademarks":{}}""")]
    [InlineData("""{"trademarks":[]}""")]
    [InlineData("""{"trademarks":[{"prosecutionHistory":[]}]}""")]
    [InlineData("""{"trademarks":[{"status":{},"prosecutionHistory":[]}]}""")]
    [InlineData("""{"trademarks":[{"status":{"serialNumber":null},"prosecutionHistory":[]}]}""")]
    [InlineData("""{"trademarks":[{"status":{"serialNumber":99000001}}]}""")]
    [InlineData("""{"trademarks":[{"status":{"serialNumber":99000777},"prosecutionHistory":[]}]}""")]
    [InlineData("""{"trademarks":[{"status":{"serialNumber":99000001},"prosecutionHistory":[]},{"prosecutionHistory":[]}]}""")]
    public void A_response_without_the_expected_parts_is_a_failure_not_an_empty_history(string body)
    {
        var fetch = TsdrStatusMapper.Parse(body, WatchedNumber);

        fetch.State.Should().Be(ConnectorFetchState.Failed);
        fetch.Code.Should().Be("tsdr.response_shape");
    }

    [Theory]
    [InlineData("99000001")]
    [InlineData("\"99/000,001\"")]
    public void A_matching_case_with_no_entries_is_an_empty_history(string serial)
    {
        var fetch = TsdrStatusMapper.Parse(Status(serial), WatchedNumber);

        fetch.State.Should().Be(ConnectorFetchState.Ok);
        fetch.Events.Should().BeEmpty();
    }

    [Theory]
    [InlineData("2026-09-30T04:00:00.000+0000", "2026-09-30")] // midnight, daylight time
    [InlineData("2026-01-15T05:00:00.000+0000", "2026-01-15")] // midnight, standard time
    [InlineData("2026-09-30T02:00:00.000+0000", "2026-09-29")] // still the day before at the office
    [InlineData("2026-09-30T00:00:00.000-04:00", "2026-09-30")]
    [InlineData("2026-09-30T04:00:00Z", "2026-09-30")]
    [InlineData("2026-09-30", "2026-09-30")]
    public void An_entry_has_the_office_s_own_day(string value, string day)
    {
        var body = Status(WatchedNumber, ("SYN2", "D", OfficeAction)).Replace("DT04:00:00.000+0000", value, StringComparison.Ordinal);

        TsdrStatusMapper.Parse(body, WatchedNumber).Events.Should().ContainSingle()
            .Which.Should().Be(new OfficeEvent("SYN2", DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture), OfficeAction));
    }
}
