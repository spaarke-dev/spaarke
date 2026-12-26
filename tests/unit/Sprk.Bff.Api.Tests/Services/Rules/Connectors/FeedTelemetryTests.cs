using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Services.Rules.Connectors.Odp;
using Sprk.Bff.Api.Services.Rules.Connectors.Tsdr;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Connectors.FeedWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Connectors;

/// <summary>
/// spaarke-rules-engine-r1 tasks 502 and 503: what outgoing-request tracing records of the office calls. Real HttpClient calls over a loopback
/// listener, with the OpenTelemetry HTTP instrumentation. The number is invented.
/// </summary>
public class FeedTelemetryTests
{
    [Theory]
    [InlineData(OdpClient.HttpClientName, "http://api.uspto.gov/")]
    [InlineData(TsdrClient.HttpClientName, "http://tsdrapi.uspto.gov/")]
    public async Task No_exported_activity_carries_the_office_number_and_other_hosts_are_traced_as_before(string feed, string address)
    {
        using var listener = new LoopbackNotFound();
        var exported = new ConcurrentQueue<Activity>();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());

        // A filter the host has already set on the same option, as the Azure Monitor distro does.
        services.AddOpenTelemetry().WithTracing(tracing => tracing
            .SetSampler(new AlwaysOnSampler())
            .AddHttpClientInstrumentation(o => o.FilterHttpRequestMessage = r => r.RequestUri!.Host != "filtered.example.test")
            .AddProcessor(new Collect(exported)));
        services.AddRulesModule();
        services.AddHttpClient(feed, client => client.BaseAddress = new Uri(address))
            .ConfigurePrimaryHttpMessageHandler(listener.Handler);
        services.AddHttpClient("another").ConfigurePrimaryHttpMessageHandler(listener.Handler);
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<TracerProvider>();

        ConnectorRequest request = feed == TsdrClient.HttpClientName
            ? provider.GetRequiredService<TsdrClient>().GetStatusAsync
            : provider.GetRequiredService<OdpClient>().GetTransactionsAsync;
        var fetch = await request(WatchedNumber, SentinelKey, TimeSpan.Zero, CancellationToken.None);
        using var other = provider.GetRequiredService<IHttpClientFactory>().CreateClient("another");
        using var first = await other.GetAsync("http://other.example.test/records/502-other");
        using var second = await other.GetAsync("http://filtered.example.test/records/502-filtered");

        fetch.State.Should().Be(ConnectorFetchState.NoRecord, "the call reached the listener");
        var recorded = exported.Select(Everything).ToList();
        recorded.Should().NotContain(text => text.Contains(WatchedNumber, StringComparison.Ordinal));
        exported.Should().ContainSingle(a => Equals(a.GetTagItem("url.full"), "http://other.example.test/records/502-other"));
        recorded.Should().NotContain(text => text.Contains("502-filtered", StringComparison.Ordinal), "the earlier filter still applies");
    }

    private static string Everything(Activity activity) => string.Join(' ',
        new[] { activity.DisplayName, activity.OperationName, activity.StatusDescription }
            .Concat(activity.TagObjects.Select(t => $"{t.Key}={t.Value}"))
            .Concat(activity.Events.SelectMany(e => e.Tags.Select(t => $"{e.Name} {t.Key}={t.Value}"))));

    private sealed class Collect(ConcurrentQueue<Activity> ended) : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity data) => ended.Enqueue(data);
    }

    /// <summary>Answers every request on a loopback port with 404; the handler connects any host name to it.</summary>
    private sealed class LoopbackNotFound : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

        internal LoopbackNotFound()
        {
            _listener.Start();
            _ = ServeAsync();
        }

        internal HttpMessageHandler Handler()
        {
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            return new SocketsHttpHandler
            {
                UseProxy = false,
                ConnectCallback = async (_, ct) =>
                {
                    var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                    await socket.ConnectAsync(IPAddress.Loopback, port, ct);
                    return new NetworkStream(socket, ownsSocket: true);
                },
            };
        }

        private async Task ServeAsync()
        {
            var answer = Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            try
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                    while (await reader.ReadLineAsync() is { Length: > 0 })
                    {
                    }

                    await stream.WriteAsync(answer);
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or IOException)
            {
                // The listener was stopped.
            }
        }

        public void Dispose() => _listener.Stop();
    }
}
