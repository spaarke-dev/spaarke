// CONTRACT — how many large request bodies the MCP route holds at one time (spaarkeai-mcp-bff-api-r3, #4242; ADR-016). KEEP path: endpoint-contract.
//
// WHAT RUNS: the production AddMcpModule / MapMcpEndpoints on a real Kestrel listener (McpTestHost). A test occupies places through the
// host's own McpLargeBodyGate and judges the limit only through the route: remove `.LimitLargeMcpBodies()` in McpEndpoints.cs
// and they fail, except the small-request and unauthenticated tests, which are the controls (they show who must NOT wait).
// The 15 s limits run on a FakeTimeProvider.

using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Sprk.Bff.Api.Api.Mcp;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Mcp;

public sealed class McpLargeBodyLimitTests
{
    private const int Large = McpLargeBodyGate.LargeBodyBytes + (1024 * 1024);
    private static readonly Guid Caller = Guid.Parse("4242a001-0000-4000-8000-000000000001");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LargeRequest_HoldsAPlaceWhileItsToolRuns_AndFreesItAfterwards(bool chunked)
    {
        await using var host = await McpTestHost.StartAsync(mcpEnabled: true);
        long freeDuringTheTool = -1;
        host.Probe.OnEcho = () => freeDuringTheTool = host.LargeBodies.Snapshot().Free;

        using var response = await SendAsync(host, Large, chunked);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        freeDuringTheTool.Should().Be(McpLargeBodyGate.MaxConcurrent - 1, "the body is in memory until the request ends, with or without Content-Length");
        await UntilAsync(host, s => s.Free == McpLargeBodyGate.MaxConcurrent, "the place is free for the next request");
    }

    [Fact]
    public async Task SmallRequest_IsServedAtOnce_WhenNoPlaceIsFree()
    {
        await using var host = await McpTestHost.StartAsync(mcpEnabled: true, time: new FakeTimeProvider());
        await OccupyAllAsync(host);

        using var response = await SendAsync(host, McpLargeBodyGate.LargeBodyBytes - 1024);

        response.StatusCode.Should().Be(HttpStatusCode.OK, "the clock never moves, so a call that waited would never answer");
        host.Probe.EchoInvocations.Should().Be(1);
    }

    [Fact]
    public async Task LargeRequest_WhenNoPlaceIsFree_WaitsAndIsServedWhenOneIsFreed()
    {
        await using var host = await McpTestHost.StartAsync(mcpEnabled: true, time: new FakeTimeProvider());
        var places = await OccupyAllAsync(host);

        var pending = SendAsync(host, Large);
        await UntilAsync(host, s => s.Waiting == 1, "the request waits");
        host.Probe.EchoInvocations.Should().Be(0, "it waits before its body is read whole, so before any tool runs");
        places[0].Dispose();

        using var response = await pending;
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        host.Probe.EchoInvocations.Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LargeRequest_WhenNoPlaceIsFreedInTime_Returns429BusyWithRetryAfter_AndRunsNoTool(bool chunked)
    {
        var time = new FakeTimeProvider();
        await using var host = await McpTestHost.StartAsync(mcpEnabled: true, productionPipeline: true, time: time);
        await OccupyAllAsync(host);

        var pending = SendAsync(host, Large, chunked);
        await UntilAsync(host, s => s.Waiting == 1, "the request waits");
        time.Advance(McpLargeBodyGate.MaxWait);

        using var response = await pending;
        await ShouldBeBusyAsync(host, response);
    }

    [Fact]
    public async Task LargeRequest_WhenTheWaitingListIsFull_Returns429BusyAtOnce()
    {
        await using var host = await McpTestHost.StartAsync(mcpEnabled: true, productionPipeline: true, time: new FakeTimeProvider());
        await OccupyAllAsync(host);
        using var leave = new CancellationTokenSource();
        var waiting = Enumerable.Range(0, McpLargeBodyGate.MaxWaiting).Select(_ => host.LargeBodies.EnterAsync(leave.Token)).ToList();
        host.LargeBodies.Snapshot().Waiting.Should().Be(McpLargeBodyGate.MaxWaiting);

        using var response = await SendAsync(host, Large);

        await ShouldBeBusyAsync(host, response);
        leave.Cancel();
        foreach (var one in waiting)
        {
            await one.Invoking(t => t).Should().ThrowAsync<OperationCanceledException>("a caller that leaves is not refused as busy");
        }
    }

    [Fact]
    public async Task LargeRequest_WhenTheServerSeesItsCallerHangUp_GivesUpItsTurn()
    {
        // 5 MiB leaves under 1 MiB unread, so Kestrel sees the hang-up. With more unread it does not: known limit (1) on McpLargeBodyFilter.
        await using var host = await McpTestHost.StartAsync(mcpEnabled: true, time: new FakeTimeProvider());
        await OccupyAllAsync(host);
        using var hangUp = new CancellationTokenSource();

        var pending = SendAsync(host, Large, cancellationToken: hangUp.Token);
        await UntilAsync(host, s => s.Waiting == 1, "the request waits");
        hangUp.Cancel();

        await pending.Invoking(t => t).Should().ThrowAsync<OperationCanceledException>();
        await UntilAsync(host, s => s.Waiting == 0, "nobody is there to answer, so the turn goes to the next request");
        host.Probe.EchoInvocations.Should().Be(0);
    }

    [Fact]
    public async Task LargeRequest_WhenItsToolFails_FreesItsPlace()
    {
        await using var host = await McpTestHost.StartAsync(mcpEnabled: true);
        host.Probe.OnEcho = () => throw new InvalidOperationException("test");

        using var response = await SendAsync(host, Large);

        host.Probe.EchoInvocations.Should().Be(1);
        await UntilAsync(host, s => s.Free == McpLargeBodyGate.MaxConcurrent, "a failed call must not keep its place");
    }

    [Fact]
    public async Task ChunkedRequest_OverTheRouteLimit_Returns413_AndFreesItsPlace()
    {
        await using var host = await McpTestHost.StartAsync(mcpEnabled: true, productionPipeline: true);

        using var response = await SendAsync(host, McpEndpoints.MaxRequestBodyBytes + 1, chunked: true);

        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        await UntilAsync(host, s => s.Free == McpLargeBodyGate.MaxConcurrent, "a refused body must not keep its place");
    }

    [Fact]
    public async Task LargeRequest_WhenTheRestOfItsBodyDoesNotArriveInTime_Returns408_AndFreesItsPlace()
    {
        var time = new FakeTimeProvider();
        await using var host = await McpTestHost.StartAsync(mcpEnabled: true, productionPipeline: true, time: time);
        using var stalled = new StalledContent(Large);

        var pending = SendContentAsync(host, stalled);
        await UntilAsync(host, s => s.Free == McpLargeBodyGate.MaxConcurrent - 1, "the request has a place and still sends");
        // The gate takes the place just before it starts the deadline, so one early Advance could miss it (#5098): advance on every turn.
        await UntilAsync(
            host,
            s => s.Free == McpLargeBodyGate.MaxConcurrent,
            "a stalled sender must not keep the place from everyone else",
            onEachTurn: () => time.Advance(McpLargeBodyGate.MaxBodyRead));
        stalled.End(); // HttpClient hands over a response only once the content has finished

        using var response = await pending;
        response.StatusCode.Should().Be(HttpStatusCode.RequestTimeout);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("errorCode").GetString().Should().Be(McpLargeBodyFilter.SlowErrorCode);
        host.Probe.EchoInvocations.Should().Be(0);
    }

    [Fact]
    public async Task LargeRequest_Unauthenticated_Returns401_AndNeverWaits()
    {
        await using var host = await McpTestHost.StartAsync(mcpEnabled: true, time: new FakeTimeProvider());
        await OccupyAllAsync(host);

        using var response = await SendAsync(host, Large, authenticated: false);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the clock never moves, so a call that waited would never answer");
    }

    private static async Task ShouldBeBusyAsync(McpTestHost host, HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        response.Headers.RetryAfter!.Delta.Should().Be(TimeSpan.FromSeconds(10));
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("errorCode").GetString().Should().Be(McpLargeBodyFilter.BusyErrorCode);
        host.Probe.EchoInvocations.Should().Be(0, "nothing ran, so the call can be repeated");
    }

    private static async Task<IReadOnlyList<IDisposable>> OccupyAllAsync(McpTestHost host)
    {
        var places = new List<IDisposable>();
        for (var i = 0; i < McpLargeBodyGate.MaxConcurrent; i++)
        {
            places.Add(await host.LargeBodies.EnterAsync(CancellationToken.None));
        }

        return places;
    }

    /// <summary>Yields until the host's places look as expected, running <paramref name="onEachTurn"/> before each yield; fails after 30 s of real time.</summary>
    private static async Task UntilAsync(
        McpTestHost host, Func<(long Free, long Waiting), bool> reached, string because, Action? onEachTurn = null)
    {
        using var giveUp = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!reached(host.LargeBodies.Snapshot()) && !giveUp.IsCancellationRequested)
        {
            onEachTurn?.Invoke();
            await Task.Yield();
        }

        reached(host.LargeBodies.Snapshot()).Should().BeTrue(because);
    }

    /// <summary>Sends the given bytes of filler (inside a JSON string) and then nothing more until <see cref="End"/>.</summary>
    private sealed class StalledContent(int bytes) : HttpContent
    {
        private readonly TaskCompletionSource _end = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void End() => _end.TrySetResult();

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            var body = new byte[bytes];
            Array.Fill(body, (byte)'x');
            body[0] = (byte)'"';
            await stream.WriteAsync(body);
            await stream.FlushAsync();
            await _end.Task;
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            End();
            base.Dispose(disposing);
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(
        McpTestHost host, int bodyBytes, bool chunked = false, bool authenticated = true, CancellationToken cancellationToken = default)
    {
        const string Prefix = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"probe_echo\",\"arguments\":{\"message\":\"";
        const string Suffix = "\"}}}";
        var body = Encoding.ASCII.GetBytes(Prefix + new string('x', bodyBytes - Prefix.Length - Suffix.Length) + Suffix);
        return await SendContentAsync(host, new ByteArrayContent(body), chunked, authenticated, cancellationToken);
    }

    private static async Task<HttpResponseMessage> SendContentAsync(
        McpTestHost host, HttpContent content, bool chunked = true, bool authenticated = true, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, McpEndpoints.LegalOperationsRoute) { Content = content };
        request.Content.Headers.ContentType = new("application/json");
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.Headers.ExpectContinue = true; // a refusal before the body is read (401) arrives as a clean response
        request.Headers.TransferEncodingChunked = chunked;
        if (authenticated)
        {
            request.Headers.Authorization = new("Bearer", McpTestHost.MintToken(Caller));
        }

        return await host.Client.SendAsync(request, cancellationToken);
    }
}
