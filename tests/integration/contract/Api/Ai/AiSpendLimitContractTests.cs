using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Metering;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Ai;

/// <summary>
/// Task 254 — the stamp's optional monthly OpenAI spend limit, through the REAL Program (routes, filters, global
/// exception handler, DI container): an over-limit chat turn on the caller's own session is a 429 ProblemDetails with
/// <c>Retry-After</c> and the stable code, refused before any agent turn runs; without a limit the turn runs; and both AI
/// client seams the container hands out — the <see cref="IChatClient"/> pipeline and <see cref="OpenAiClient"/> — refuse
/// an over-limit call (task 077's gate was lost once by a merge dropping exactly this wiring). Reuses the chat
/// route-proof host with one setting added (CLAUDE.md §11 — no new fixture).
/// </summary>
public sealed class AiSpendLimitContractTests : SharedHostTest<AiSpendLimitHosts>, IClassFixture<AiSpendLimitHosts>
{
    private static readonly DateTimeOffset MidMonth = AiSpendLimitHosts.MidMonth;

    private readonly ChatAgentRouteProofFixture _fixture;

    // bff-test-host-sharing-r1 task 036: the class has TWO start-up configurations and one host for each: the route-proof host with no
    // limit (the class fixture's Plain host) and the route-proof host with the $5 limit and a fixed clock (its OverLimit host, shared by
    // the three over-limit tests). A start-up setting is not per-test state, so it is not turned into a slot.
    public AiSpendLimitContractTests(AiSpendLimitHosts fixture)
        : base(fixture) => _fixture = fixture.Plain;

    [Fact]
    public async Task ChatTurn_OverTheLimit_Is429ProblemDetails_WithRetryAfterToTheNextUtcMonth()
    {
        var host = OverLimitHost();
        var sessionId = OwnedSession();
        using var client = Caller(host);

        var response = await client.PostAsJsonAsync($"/api/ai/chat/sessions/{sessionId}/messages", new { message = "hi" });

        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests, await response.Content.ReadAsStringAsync());
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        response.Headers.RetryAfter!.Delta.Should().Be(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero) - MidMonth);
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        problem["extensions"]!["code"]!.GetValue<string>().Should().Be(AiSpendLimitExceededException.ErrorCode);
        problem["status"]!.GetValue<int>().Should().Be(429);
        _fixture.Agents.CreatedFor.Should().BeEmpty("the turn is refused before any agent turn runs");
    }

    [Fact]
    public async Task ChatTurn_WithoutALimit_RunsTheTurn()
    {
        using var client = Caller(_fixture);
        _fixture.Services.GetRequiredService<IAiSpendLedger>().Add(1_000_000m, DateTimeOffset.UtcNow);
        var sessionId = OwnedSession();

        var response = await client.PostAsJsonAsync($"/api/ai/chat/sessions/{sessionId}/messages", new { message = "hi" });

        response.StatusCode.Should().Be(HttpStatusCode.OK, "no limit is configured — the default (G37)");
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
        (await response.Content.ReadAsStringAsync()).Should().Contain(ChatAgentRouteProofFixture.AgentAnswer, "the turn ran");
    }

    [Fact]
    public async Task TheContainersChatClient_OverTheLimit_RefusesBeforeCallingTheModel()
    {
        var host = OverLimitHost();
        var chatClient = host.Services.GetRequiredService<IChatClient>();

        // AiSpendLimitExceededException is sealed and thrown only by the limit: nothing else satisfies the assertion.
        await chatClient.Invoking(c => c.GetResponseAsync("hi")).Should().ThrowAsync<AiSpendLimitExceededException>();
    }

    [Fact]
    public async Task TheContainersOpenAiClient_OverTheLimit_RefusesBeforeCallingTheModel()
    {
        var host = OverLimitHost();
        var openAi = host.Services.GetRequiredService<OpenAiClient>();

        await openAi.Invoking(c => c.GetCompletionAsync("hi")).Should().ThrowAsync<AiSpendLimitExceededException>();
    }

    /// <summary>The route-proof host with a $5 limit, a fixed clock, and $6 already spent this month (the class's one such host).</summary>
    private WebApplicationFactory<Program> OverLimitHost() => Fixture.OverLimit;

    /// <summary>A session the route-sweep caller owns, so the ownership filter admits the request to the handler.</summary>
    private string OwnedSession()
    {
        _fixture.ResetBoundaries();
        var sessionId = Guid.NewGuid().ToString("N");
        _fixture.Repo
            .Setup(r => r.GetSessionAsync(RouteSweepAuthorizationFixture.CallerTenantId, sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChatSession(
                SessionId: sessionId,
                TenantId: RouteSweepAuthorizationFixture.CallerTenantId,
                DocumentId: null,
                PlaybookId: null,
                CreatedAt: DateTimeOffset.UtcNow,
                LastActivity: DateTimeOffset.UtcNow,
                Messages: [])
            { OwnerOid = RouteSweepAuthorizationFixture.CallerObjectId });
        return sessionId;
    }

    private static HttpClient Caller(WebApplicationFactory<Program> host)
    {
        var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", RouteSweepAuthorizationFixture.BearerToken);
        return client;
    }
}

/// <summary>
/// bff-test-host-sharing-r1 task 036: the hosts of <see cref="AiSpendLimitContractTests"/>, one per distinct start-up configuration.
/// <see cref="Plain"/> is the route-proof host as it is, with no spend limit. <see cref="OverLimit"/> is that same host with the
/// <c>AiSpendLimit:MonthlyLimitUsd</c> setting at $5, a fixed clock and $6 already spent this month; the three over-limit tests share it
/// (before, each built its own). It is built from <see cref="Plain"/> as before, so it shares <see cref="Plain"/>'s boundary doubles,
/// and nothing an over-limit test does adds spend (a refusal runs no turn), so the $6 seeded when it is built holds for every test.
/// </summary>
public sealed class AiSpendLimitHosts : ISharedHostFixture, IDisposable
{
    public static readonly DateTimeOffset MidMonth = new(2026, 10, 15, 12, 0, 0, TimeSpan.Zero);

    private WebApplicationFactory<Program>? _overLimit;

    public AiSpendLimitHosts()
    {
        SharedHost = new SharedHostFixture(GetType());
        // The doubles both hosts share (access grants, session store, agent recording) start every test empty.
        SharedHost.Register(Plain.ResetBoundaries);
    }

    public SharedHostFixture SharedHost { get; }

    /// <summary>The route-proof host with no limit.</summary>
    public ChatAgentRouteProofFixture Plain { get; } = new();

    /// <summary>The route-proof host with a $5 limit, a fixed clock and $6 spent this month; built by the first over-limit test.</summary>
    public WebApplicationFactory<Program> OverLimit
    {
        get
        {
            var firstUse = _overLimit is null;
            _overLimit ??= Plain.WithWebHostBuilder(b =>
            {
                b.ConfigureAppConfiguration((_, config) =>
                    config.AddInMemoryCollection(new Dictionary<string, string?> { ["AiSpendLimit:MonthlyLimitUsd"] = "5" }));
                b.ConfigureTestServices(services =>
                {
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(new FakeTimeProvider(MidMonth));
                });
            });
            if (firstUse)
            {
                _overLimit.Services.GetRequiredService<IAiSpendLedger>().Add(6m, MidMonth);
            }

            return _overLimit;
        }
    }

    public void Dispose()
    {
        _overLimit?.Dispose();
        Plain.Dispose();
    }
}
