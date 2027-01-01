// CONTRACT — the MCP host at POST /mcp/{area} (spaarkeai-mcp-bff-api-r1 task 020, FR-01, NFR-04). KEEP path: endpoint-contract.
//
// WHAT RUNS: the production AddMcpModule / MapMcpEndpoints / RateLimitingModule on a real Kestrel listener (McpTestHost) behind a real
// JwtBearer scheme, with probe tools (McpTestHost.cs) in this assembly. The real BFF host (CustomWebAppFactory) is booted once per
// kill-switch state to prove the registration cannot abort startup and the route refuses an anonymous caller there too.
// The exact five-tool tools/list (task 025) runs through the REAL BFF host (McpProgramHostFactory), the last test below.
// NOT HERE: per-tool policies and A10 (CIAM / home-directory token) refusals (task 021, tests/integration/auth/Mcp).

using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Infrastructure.DI;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Mcp;

public sealed class McpHostContractTests :
    IClassFixture<McpProgramHostFactory>,
    IClassFixture<McpHostContractTests.McpOnHost>,
    IClassFixture<McpHostContractTests.McpOffHost>
{
    // bff-test-host-sharing-r1 task 036: the two real-BFF-host tests that read the production tool catalog (the exact tools/list and the
    // schema scan) share ONE host, the class fixture. It holds no per-test state (nothing a test sets, no cache a test writes), so the
    // class does not derive from SharedHostTest. The kill-switch theory below shares one host per kill-switch state (McpOnHost, McpOffHost:
    // a host configured differently is a second class fixture); the probe hosts (McpTestHost) are slim hosts, which this project leaves alone.
    private readonly McpProgramHostFactory _factory;
    private readonly McpOnHost _mcpOn;
    private readonly McpOffHost _mcpOff;

    public McpHostContractTests(McpProgramHostFactory factory, McpOnHost mcpOn, McpOffHost mcpOff)
    {
        _factory = factory;
        _mcpOn = mcpOn;
        _mcpOff = mcpOff;
    }

    /// <summary>The real BFF host with <c>Mcp:Enabled</c> true. UseSetting, not ConfigureAppConfiguration: AddMcpModule reads it while Program.cs registers services.</summary>
    public sealed class McpOnHost : CustomWebAppFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Mcp:Enabled", "true");
        }
    }

    /// <summary>The real BFF host with <c>Mcp:Enabled</c> false (the kill switch off), configured like <see cref="McpOnHost"/>.</summary>
    public sealed class McpOffHost : CustomWebAppFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Mcp:Enabled", "false");
        }
    }

    private static readonly Guid CallerOne = Guid.Parse("66666666-7777-4888-9999-aaaaaaaaaaaa");
    private static readonly Guid CallerTwo = Guid.Parse("66666666-7777-4888-9999-bbbbbbbbbbbb");

    private static readonly object InitializeParams = new
    {
        protocolVersion = "2025-06-18",
        capabilities = new { },
        clientInfo = new { name = "mcp-contract-test", version = "0.0.1" },
    };

    // ---- enabled: the happy path and the area partition ------------------------------------------------------------

    [Fact]
    public async Task InitializeAndToolsList_WhenEnabledWithAValidToken_Succeed_AndListOnlyTheAreasTools()
    {
        await using var host = await McpTestHost.StartAsync(mcpEnabled: true);
        var token = McpTestHost.MintToken(CallerOne);

        var initialize = await host.RpcAsync(McpEndpoints.LegalOperationsRoute, "initialize", InitializeParams, token);
        var list = await host.RpcAsync(McpEndpoints.LegalOperationsRoute, "tools/list", new { }, token);

        initialize.GetProperty("serverInfo").ValueKind.Should().Be(JsonValueKind.Object);
        var names = list.GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToList();
        names.Should().Contain(["probe_echo", "probe_http_context"], "the probes are tagged legal-operations");
        names.Should().NotContain("probe_other_area", "a tool tagged for another area is never served on this route");
        list.GetProperty("tools").EnumerateArray().Single(t => t.GetProperty("name").GetString() == "probe_echo")
            .GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()
            .Should().BeTrue("the SDK attribute's annotations reach tools/list");
    }

    [Fact]
    public async Task ToolsCall_WhenEnabled_RunsTheProbeToolOnce()
    {
        await using var host = await McpTestHost.StartAsync(mcpEnabled: true);

        var result = await host.RpcAsync(
            McpEndpoints.LegalOperationsRoute, "tools/call", new { name = "probe_echo", arguments = new { message = "hello" } }, McpTestHost.MintToken(CallerOne));

        result.GetProperty("content")[0].GetProperty("text").GetString().Should().Be("hello");
        host.Probe.EchoInvocations.Should().Be(1, "the positive control for the 'counter stays 0 when disabled' test");
    }

    [Fact]
    public async Task UnknownArea_WithAValidToken_Returns404()
    {
        await using var host = await McpTestHost.StartAsync(mcpEnabled: true);

        using var response = await host.PostRpcAsync("/mcp/unknown-area", "tools/list", new { }, McpTestHost.MintToken(CallerOne));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound, "v1 maps exactly /mcp/legal-operations");
    }

    // ---- kill switch (ADR-032) ---------------------------------------------------------------------------------------

    [Fact]
    public async Task ToolsCall_WhenDisabled_Returns503ProblemDetails_AndNoToolRuns()
    {
        await using var host = await McpTestHost.StartAsync(mcpEnabled: false);

        using var response = await host.PostRpcAsync(
            McpEndpoints.LegalOperationsRoute, "tools/call", new { name = "probe_echo", arguments = new { message = "hello" } }, McpTestHost.MintToken(CallerOne));
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var problem = JsonDocument.Parse(body);
        problem.RootElement.GetProperty("errorCode").GetString().Should().Be(NullMcpToolCatalog.ErrorCode);
        host.Probe.EchoInvocations.Should().Be(0, "a switched-off server runs no tool handler");
    }

    [Fact]
    public async Task AnonymousRequest_WhenDisabled_Returns401NotTheKillSwitchAnswer()
    {
        await using var host = await McpTestHost.StartAsync(mcpEnabled: false);

        using var response = await host.PostRpcAsync(McpEndpoints.LegalOperationsRoute, "tools/list", new { }, token: null);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the kill switch never bypasses or replaces authorization (ADR-032, ADR-018)");
    }

    // ---- auth, transport, limits --------------------------------------------------------------------------------------

    [Fact]
    public async Task AnonymousRequest_WhenEnabled_Returns401WithABearerChallenge()
    {
        await using var host = await McpTestHost.StartAsync(mcpEnabled: true);

        using var response = await host.PostRpcAsync(McpEndpoints.LegalOperationsRoute, "tools/list", new { }, token: null);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Headers.WwwAuthenticate.Select(h => h.Scheme).Should().Contain("Bearer");
    }

    [Fact]
    public async Task Request_WithoutTheStreamableHttpAcceptHeader_Returns406()
    {
        await using var host = await McpTestHost.StartAsync(mcpEnabled: true);

        using var response = await host.PostRpcAsync(
            McpEndpoints.LegalOperationsRoute, "tools/list", new { }, McpTestHost.MintToken(CallerOne), accept: false);

        response.StatusCode.Should().Be(HttpStatusCode.NotAcceptable, "the transport needs Accept: application/json, text/event-stream");
    }

    // The route's body limit (task 020, FR-17): 48 MiB so a 30 MiB file set, base64-encoded in one JSON-RPC call, reaches the tools.
    // Over it is Kestrel's 413 before any tool runs. Auth, connector token, Origin and rate limit run BEFORE the body is read, so a refused
    // caller gets its own refusal (401 / 403 / 429), never a 413: the four tests after the pair below pin that order.
    // These six tests run behind the PRODUCTION pipeline (UseSpaarkeMiddleware, productionPipeline: true): Kestrel's 413 escapes the MCP SDK as a
    // BadHttpRequestException and only the production global exception handler turns it into a 413 (without it, a 500 server_error: task 020 fix round 1).

    [Fact]
    public async Task Request_BodyOneByteOverTheLimit_Returns413_AndTheLimitIs48MiB()
    {
        var logs = new DecisionToolsTestHost.CapturingLoggerProvider();
        await using var host = await McpTestHost.StartAsync(mcpEnabled: true, logs: logs, productionPipeline: true);
        McpEndpoints.MaxRequestBodyBytes.Should().Be(48 * 1024 * 1024);
        using var request = ProbeEchoRequest(McpEndpoints.MaxRequestBodyBytes + 1, McpTestHost.MintToken(CallerOne), out _);

        using var response = await host.Client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge, "the production exception handler maps Kestrel's BadHttpRequestException(413); unmapped it answers 500 server_error");
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("status").GetInt32().Should().Be(413);
        problem.RootElement.GetProperty("extensions").GetProperty("code").GetString().Should().Be("request_rejected");
        host.Probe.EchoInvocations.Should().Be(0, "Kestrel refuses the body before the transport runs, so no tool runs");
        logs.Entries.Where(e => e.Message.StartsWith("Request failed")).Should().BeEmpty("the global handler logs an over-limit body as a Warning, not as the generic Request failed Error");
        logs.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.StartsWith("Request rejected"));
    }

    [Fact]
    public async Task Request_BodyJustUnderTheLimit_ReachesTheToolWhole()
    {
        await using var host = await McpTestHost.StartAsync(mcpEnabled: true, productionPipeline: true);
        using var request = ProbeEchoRequest(McpEndpoints.MaxRequestBodyBytes - 1, McpTestHost.MintToken(CallerOne), out var messageLength);

        using var response = await host.Client.SendAsync(request);
        var text = ReadEchoText(await response.Content.ReadAsStringAsync());

        response.StatusCode.Should().Be(HttpStatusCode.OK, "the negative control for the 413 test: one byte under the limit is served");
        text.Length.Should().Be(messageLength, "the whole ~48 MiB message reaches the tool");
        host.Probe.EchoInvocations.Should().Be(1);
    }

    [Fact]
    public async Task Request_UnauthenticatedWithAnOverLimitBody_Returns401_NotTheSizeRefusal()
    {
        await using var host = await McpTestHost.StartAsync(mcpEnabled: true, productionPipeline: true);
        using var request = ProbeEchoRequest(McpEndpoints.MaxRequestBodyBytes + 1, token: null, out _);

        using var response = await host.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "authentication runs before the body is read");
        host.Probe.EchoInvocations.Should().Be(0);
    }

    [Fact]
    public async Task Request_WithARefusedConnectorTokenAndAnOverLimitBody_Returns401_NotTheSizeRefusal()
    {
        await using var host = await McpTestHost.StartAsync(mcpEnabled: true, productionPipeline: true);
        // The JwtBearer scheme accepts this token; the MCP connector-token filter refuses it (no user_impersonation scope).
        var refused = McpTestHost.MintToken(CallerOne, claims => claims["scp"] = "Files.Read");
        using var request = ProbeEchoRequest(McpEndpoints.MaxRequestBodyBytes + 1, refused, out _);

        using var response = await host.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the connector-token filter runs before the body is read");
        host.Probe.EchoInvocations.Should().Be(0);
    }

    [Fact]
    public async Task Request_FromADisallowedOriginWithAnOverLimitBody_Returns403OriginRefusal_NotTheSizeRefusal()
    {
        await using var host = await McpTestHost.StartAsync(
            mcpEnabled: true,
            new Dictionary<string, string?> { ["Mcp:OriginCheck:Mode"] = "Enforce", ["Mcp:OriginCheck:AllowedOrigins:0"] = "https://allowed.example.com" },
            productionPipeline: true);
        using var request = ProbeEchoRequest(McpEndpoints.MaxRequestBodyBytes + 1, McpTestHost.MintToken(CallerOne), out _);
        request.Headers.TryAddWithoutValidation("Origin", "https://evil.example.com");

        using var response = await host.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "the Origin check runs before the body is read");
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("errorCode").GetString().Should().Be(McpOriginCheckFilter.OriginRefusedErrorCode);
        host.Probe.EchoInvocations.Should().Be(0);
    }

    [Fact]
    public async Task Request_FromACallerOverTheMcpLimitWithAnOverLimitBody_Returns429_NotTheSizeRefusal()
    {
        await using var host = await McpTestHost.StartAsync(mcpEnabled: true, productionPipeline: true);
        var flooder = McpTestHost.MintToken(CallerOne);
        for (var i = 0; i < RateLimitingModule.McpPermitLimit; i++)
        {
            using var ok = await host.PostRpcAsync(McpEndpoints.LegalOperationsRoute, "tools/list", new { }, flooder);
            ok.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        using var request = ProbeEchoRequest(McpEndpoints.MaxRequestBodyBytes + 1, flooder, out _);
        using var response = await host.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);

        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests, "the rate limiter runs before the body is read");
        host.Probe.EchoInvocations.Should().Be(0);
    }

    /// <summary>
    /// A valid <c>tools/call probe_echo</c> request whose body is exactly <paramref name="totalBodyBytes"/> bytes (ASCII filler, so no JSON
    /// escaping); <paramref name="messageLength"/> is the length of the echoed message. <paramref name="token"/> null sends no Authorization.
    /// </summary>
    private static HttpRequestMessage ProbeEchoRequest(int totalBodyBytes, string? token, out int messageLength)
    {
        const string Prefix = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"probe_echo\",\"arguments\":{\"message\":\"";
        const string Suffix = "\"}}}";
        messageLength = totalBodyBytes - Prefix.Length - Suffix.Length;
        var body = new byte[totalBodyBytes];
        Encoding.ASCII.GetBytes(Prefix, body);
        Array.Fill(body, (byte)'x', Prefix.Length, messageLength);
        Encoding.ASCII.GetBytes(Suffix, 0, Suffix.Length, body, totalBodyBytes - Suffix.Length);
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new("application/json");
        var request = new HttpRequestMessage(HttpMethod.Post, McpEndpoints.LegalOperationsRoute) { Content = content };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        // The client holds the ~48 MiB body back until the server asks for it (100 Continue). A refusal that answers before the body is read
        // (401, 403, 429, 413 from Content-Length) is then received as a clean response; without this, the server closes the socket on the
        // unread body and the client sees a connection reset instead of the status. So a refusal test also proves the body was never read.
        request.Headers.ExpectContinue = true;
        if (token is not null)
        {
            request.Headers.Authorization = new("Bearer", token);
        }

        return request;
    }

    /// <summary>The echoed text of a <c>tools/call</c> answer, from the JSON or SSE body the transport answers with.</summary>
    private static string ReadEchoText(string body)
    {
        var json = body.TrimStart().StartsWith('{')
            ? body
            : string.Join("\n", body.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("data:", StringComparison.Ordinal)).Select(l => l[5..].TrimStart()));
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
    }

    [Fact]
    public async Task Request_FromACallerOverTheMcpLimit_Returns429_WhileAnotherCallerIsNot()
    {
        await using var host = await McpTestHost.StartAsync(mcpEnabled: true);
        var flooder = McpTestHost.MintToken(CallerOne);
        var bystander = McpTestHost.MintToken(CallerTwo);

        var withinBudget = new List<HttpStatusCode>();
        for (var i = 0; i < RateLimitingModule.McpPermitLimit; i++)
        {
            using var ok = await host.PostRpcAsync(McpEndpoints.LegalOperationsRoute, "tools/list", new { }, flooder);
            withinBudget.Add(ok.StatusCode);
        }

        using var refused = await host.PostRpcAsync(McpEndpoints.LegalOperationsRoute, "tools/list", new { }, flooder);
        using var otherCaller = await host.PostRpcAsync(McpEndpoints.LegalOperationsRoute, "tools/list", new { }, bystander);

        withinBudget.Should().OnlyContain(s => s == HttpStatusCode.OK);
        refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        refused.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        otherCaller.StatusCode.Should().Be(HttpStatusCode.OK, "the budget is per caller (oid), not shared");
    }

    [Fact]
    public async Task Route_DisablesResponseBufferingItself_EvenWhenTheTransportNeverRuns()
    {
        // A switched-off server never reaches the SDK, which (2.3.1) disables buffering on its own for a served request. So this
        // asserts the ROUTE's filter, not the SDK's behaviour: it still fires on the 503 path.
        await using var host = await McpTestHost.StartAsync(mcpEnabled: false);

        using var response = await host.PostRpcAsync(McpEndpoints.LegalOperationsRoute, "tools/list", new { }, McpTestHost.MintToken(CallerOne));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        host.Buffering.DisableBufferingCalled.Should().BeTrue("the transport may stream an SSE answer (design §11)");
    }

    [Fact]
    public async Task ToolsList_WhenEnabled_IsServedWithBufferingDisabled()
    {
        await using var host = await McpTestHost.StartAsync(mcpEnabled: true);

        await host.RpcAsync(McpEndpoints.LegalOperationsRoute, "tools/list", new { }, McpTestHost.MintToken(CallerOne));

        host.Buffering.DisableBufferingCalled.Should().BeTrue();
    }

    // ---- FR-10: one caller per call -----------------------------------------------------------------------------------

    [Fact]
    public async Task ToolHandsTheCapabilityTheRequestsOwnHttpContext_AcrossAccessorMiddlewareAndCapability()
    {
        await using var host = await McpTestHost.StartAsync(mcpEnabled: true);

        await host.RpcAsync(McpEndpoints.LegalOperationsRoute, "tools/call", new { name = "probe_http_context", arguments = new { } }, McpTestHost.MintToken(CallerOne));

        host.Capability.ReceivedContext.Should().NotBeNull();
        host.Probe.AccessorContextInTool.Should().NotBeNull();
        host.Probe.MiddlewareContext.Should().NotBeNull();
        ReferenceEquals(host.Capability.ReceivedContext, host.Probe.AccessorContextInTool).Should().BeTrue(
            "the context a tool hands IDecisionCapability is IHttpContextAccessor.HttpContext during the call");
        ReferenceEquals(host.Probe.AccessorContextInTool, host.Probe.MiddlewareContext).Should().BeTrue(
            "and it is the very context the request middleware saw: stateless mode does not substitute another");
    }

    // ---- the real BFF host: the registration does not abort startup in either state ------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RealBffHost_AnonymousRequest_Returns401_WhateverTheKillSwitch(bool mcpEnabled)
    {
        // One host per kill-switch state, each a class fixture (McpOnHost, McpOffHost): Mcp:Enabled is read while Program.cs registers
        // services, so it is set with UseSetting in the fixture's ConfigureWebHost (a ConfigureAppConfiguration source arrives after that
        // read and both rows would silently run disabled). Each row proves the registration cannot abort start-up in its state.
        CustomWebAppFactory factory = mcpEnabled ? _mcpOn : _mcpOff;
        using var client = factory.CreateClient();

        // The switch picked the right catalog, and with MCP enabled the real BFF-assembly tool scan ran without throwing (an
        // anonymous request stops at 401 before the catalog is ever resolved, so this is the only place the real scan runs).
        var catalog = factory.Services.GetRequiredService<McpToolCatalog>();
        (catalog is NullMcpToolCatalog).Should().Be(!mcpEnabled);
        using var request = new HttpRequestMessage(HttpMethod.Post, McpEndpoints.LegalOperationsRoute)
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ---- FR-01 (task 025): tools/list through the REAL BFF host is exactly the pinned tools ---------------------------------------

    /// <summary>
    /// The production-DI proof (task 010 K1, task 025): <see cref="McpProgramHostFactory"/> boots <c>Program</c>, so the tools below
    /// come from <c>AddMcpModule</c>'s real scan of the BFF assembly, not from a test's own type list. An unpinned tool, a missing one, or a
    /// renamed one fails here; a task that adds a tool adds its row. The probe tools of <see cref="McpTestHost"/> live in the TEST assembly, which that scan never reads, so
    /// their absence is part of the assertion.
    /// </summary>
    [Fact]
    public async Task RealBffHost_ToolsList_WhenEnabledWithAValidToken_IsExactlyThePinnedTools()
    {
        var factory = _factory;
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, McpEndpoints.LegalOperationsRoute)
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.Headers.Authorization = new("Bearer", McpProgramHostFactory.MintToken(CallerOne));

        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        (factory.Services.GetRequiredService<McpToolCatalog>() is NullMcpToolCatalog).Should().BeFalse("MCP is switched on in this host");
        var json = string.Join("\n", body.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("data:", StringComparison.Ordinal)).Select(l => l[5..].TrimStart()));
        using var doc = JsonDocument.Parse(body.TrimStart().StartsWith('{') ? body : json);
        var names = doc.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToList();
        names.Should().BeEquivalentTo(
            [
                "spaarke_show_decisions",
                "spaarke_list_decision_page",
                "spaarke_get_decision_plan",
                "spaarke_search_decision_lookup",
                "spaarke_complete_decision",
                "spaarke_list_documents", // r2 task 023
                "spaarke_get_document", // r2 task 023
                "spaarke_get_portfolio", // r2 task 026
                "spaarke_list_playbooks", // r2 task 024
                "spaarke_list_tasks", // r2 task 025
                "spaarke_get_task", // r2 task 025
                "spaarke_create_task", // r2 task 036
                "spaarke_complete_task", // r2 task 036
                "spaarke_get_request_status", // intake-pipeline-r1 task 044
                "spaarke_submit_request", // intake-pipeline-r1 task 044
                "spaarke_commit_request_submit", // intake-pipeline-r1 task 044 (app-only)
                "spaarke_search_documents", // r2 task 022
                "spaarke_find_records", // r2 task 022
                "spaarke_get_briefing", // r2 task 034
                "spaarke_start_analysis", // r2 task 031
                "spaarke_get_analysis", // r2 task 031
                "spaarke_get_playbook_run", // r2 task 030
                "spaarke_run_playbook", // r2 task 030
                "spaarke_get_playbook_run_results", // r2 task 037b (app-only)
                "spaarke_get_matter_finance", // r2 task 033
                "spaarke_get_matter_summary", // r2 task 032a
                "spaarke_compose_email", // r2 task 040
                "spaarke_send_email", // r2 task 040 (app-only)
                "spaarke_show_record", // r3 task 012
                "spaarke_get_record_card", // r3 task 012 (app-only)
                "spaarke_search_record_lookup", // r3 task 025 (app-only)
                "spaarke_create_record", // r3 task 024
                "spaarke_get_record_draft", // r3 task 024 (app-only)
                "spaarke_commit_record_create", // r3 task 026 (app-only)
                "spaarke_update_record", // r3 task 042
                "spaarke_save_record_changes", // r3 task 043 (app-only)
                "spaarke_compute_deadlines", // rules-engine-r1 task 604
                "spaarke_list_applicable_rules", // rules-engine-r1 task 604
                "spaarke_explain_deadline", // rules-engine-r1 task 604
                "spaarke_show_card_test", // throwaway test branch
                "spaarke_get_card_test_reply", // throwaway test branch (app-only)
            ],
            "FR-01: tools/list returns exactly the pinned tools (each new tool task adds its row); the paging tool is spaarke_list_decision_page (task 022)");

        // tools/list is judged per tool policy for THIS caller (the SDK filter hides a tool the caller may not call), so a sixth tool behind a
        // stricter policy (e.g. SystemAdmin) would be invisible above. The catalog is the unfiltered set of the area.
        // A profile-governed tool (FR-16, specialist-legal-agents-contracts-r2 tasks 011 and 020) is listed only for a caller whose agent profile
        // names it, so it is absent above for a caller with none: the catalog holds the pinned tools PLUS exactly the governed ones.
        var catalog = factory.Services.GetRequiredService<McpToolCatalog>();
        var all = catalog.ToolsFor(McpEndpoints.LegalOperationsArea);
        all.Where(t => !catalog.IsProfileGoverned(t)).Select(t => t.ProtocolTool.Name)
            .Should().BeEquivalentTo(names, "the area's catalog holds exactly the pinned tools, whatever the caller may see");
        all.Where(catalog.IsProfileGoverned).Select(t => t.ProtocolTool.Name)
            .Should().BeEquivalentTo(
                ["spaarke_review_agreement", "spaarke_get_agreement_review", "spaarke_summarize_redline"], // specialist-legal-agents-contracts-r2 tasks 020, 021
                "the governed tools are the contracts agent's, each a reviewed addition to this list");
        names.Should().NotContain(all.Where(catalog.IsProfileGoverned).Select(t => t.ProtocolTool.Name), "a caller with no profile is not offered a governed tool");
    }

    /// <summary>
    /// Routing eval run E (2026-12-08, finding F6): Microsoft 365 Copilot left out of its tool list the only two tools whose input
    /// schema had an "enum" of numbers (the priority of spaarke_list_tasks and spaarke_create_task), so no prompt could reach them.
    /// An enum here is a list of strings. A closed set of codes is a list of string labels the server maps to its codes: run F
    /// (2026-12-09) showed that an integer minimum/maximum over the option values (100000000–100000003) still left both tools out.
    /// </summary>
    [Fact]
    public void EveryToolSchema_HasOnlyStringEnums_BecauseCopilotDropsAToolWithANumericEnum()
    {
        var factory = _factory;
        using var client = factory.CreateClient();

        var tools = factory.Services.GetRequiredService<McpToolCatalog>().ToolsFor(McpEndpoints.LegalOperationsArea);

        tools.Should().NotBeEmpty();
        var offenders = tools.SelectMany(t => NonStringEnums(t.ProtocolTool.InputSchema, t.ProtocolTool.Name)).ToList();
        offenders.Should().BeEmpty("Copilot drops a tool whose input schema has an enum that is not all strings (routing eval run E, F6)");
    }

    [Fact]
    public void NonStringEnums_FindsANumericEnumAtAnyDepth_AndPassesStringEnums()
    {
        using var numeric = JsonDocument.Parse("""{"type":"object","properties":{"a":{"type":"object","properties":{"p":{"type":"integer","enum":[1,2]}}}}}""");
        using var strings = JsonDocument.Parse("""{"type":"object","properties":{"s":{"type":"string","enum":["open","done"]},"n":{"type":"integer","minimum":1,"maximum":4}}}""");

        NonStringEnums(numeric.RootElement, "t").Should().ContainSingle().Which.Should().Be("t: properties.a.properties.p");
        NonStringEnums(strings.RootElement, "t").Should().BeEmpty();
    }

    private static IEnumerable<string> NonStringEnums(JsonElement schema, string path)
    {
        if (schema.ValueKind == JsonValueKind.Object)
        {
            if (schema.TryGetProperty("enum", out var values)
                && values.ValueKind == JsonValueKind.Array
                && values.EnumerateArray().Any(v => v.ValueKind != JsonValueKind.String))
            {
                yield return path;
            }

            foreach (var property in schema.EnumerateObject())
            {
                foreach (var found in NonStringEnums(property.Value, path.Contains(':') ? $"{path}.{property.Name}" : $"{path}: {property.Name}"))
                {
                    yield return found;
                }
            }
        }
        else if (schema.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in schema.EnumerateArray())
            {
                foreach (var found in NonStringEnums(item, $"{path}[{index++}]"))
                {
                    yield return found;
                }
            }
        }
    }
}
