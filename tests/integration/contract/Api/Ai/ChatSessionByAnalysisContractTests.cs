using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.ServiceModel;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Sprk.Bff.Api.Tests.AccessControl;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Ai.ChatContextAuthorizationContractTests;

namespace Sprk.Bff.Api.Tests.Api.Ai;

/// <summary>
/// <c>GET /api/ai/chat/sessions/by-analysis/{analysisId}</c>: the lookup of a session by Analysis asks for the caller's Read on
/// the Analysis and returns the caller's own session.
/// </summary>
/// <remarks>
/// The REAL route, filter, authorization stack, ownership lookup and session manager over <see cref="ChatAuthHost"/>. Substituted
/// only at the boundaries: the access data, the app-only Dataverse row reads, the session repository and, where a case states the
/// session store, the Cosmos container under the real session persistence service.
/// </remarks>
[Trait("category", "endpoint-contract")]
public class ChatSessionByAnalysisContractTests
{
    private const string CallerOid = "6f0c1a52-0000-4000-8000-000000000164";
    private const string OtherOid = "6f0c1a52-0000-4000-8000-0000000001ff";
    private const string Tenant = PlaybookAuthzTestAuthHandler.TenantId;
    private const string Matters = "sprk_matters";
    private const string MatterAnchor = "sprk_regardingmatter";

    private const string NotFoundBody =
        """{"type":"https://tools.ietf.org/html/rfc7231#section-6.5.4","title":"Not Found","status":404,"detail":"The requested record was not found.","reasonCode":"sdap.access.deny.record_unavailable"}""";

    private const string UnavailableBody =
        """{"type":"https://tools.ietf.org/html/rfc7231#section-6.6.4","title":"Service Unavailable","status":503,"detail":"The request could not be completed right now. Try again shortly.","reasonCode":"sdap.access.error.system_failure"}""";

    private static readonly DateTimeOffset Day = DateTimeOffset.Parse("2026-07-01T00:00:00Z");

    // ── the caller's newest OWN session ───────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "By analysis: another person's session is the newest; the caller's own newest one is returned")]
    public async Task ByAnalysis_AnotherPersonsSessionIsNewest_ReturnsTheCallersNewestOwnSession()
    {
        await using var host = await ChatAuthHost.StartAsync();
        var analysisId = ReadableAnalysis(host);
        var foreign = host.SeedSession(ownerOid: OtherOid);
        var ownNewer = host.SeedSession();
        var ownOlder = host.SeedSession();
        Bind(host, analysisId, Row(ownOlder, Day), Row(foreign, Day.AddDays(9)), Row(ownNewer, Day.AddDays(5), archived: true));

        var response = await host.SendAsync(ByAnalysis(analysisId));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        body["sessionId"]!.GetValue<string>().Should().Be(ownNewer);
        body["isArchived"]!.GetValue<bool>().Should().BeTrue("the archived flag of the caller's own row is what the client reads");
    }

    [Fact(DisplayName = "By analysis: the caller's own session behind sixty newer ones of other people is still found")]
    public async Task ByAnalysis_OwnSessionBehindManyNewerForeignOnes_IsReturned()
    {
        await using var host = await ChatAuthHost.StartAsync();
        var analysisId = ReadableAnalysis(host);
        var own = host.SeedSession();
        var rows = Enumerable.Range(1, 60)
            .Select(i => Row(host.SeedSession(ownerOid: OtherOid), Day.AddDays(i)))
            .Prepend(Row(own, Day))
            .ToArray();
        Bind(host, analysisId, rows);

        var response = await host.SendAsync(ByAnalysis(analysisId));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["sessionId"]!.GetValue<string>().Should().Be(own);
    }

    // ── one 404 ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "By analysis: no Read, no such Analysis and no own session are the same 404, and it names no id")]
    [InlineData("no-read", false)]
    [InlineData("unknown-analysis", false)]
    [InlineData("withheld-from-an-external-caller", false)]
    [InlineData("only-other-peoples-sessions", true)]
    [InlineData("only-a-session-without-an-owner", true)]
    [InlineData("no-session-at-all", true)]
    public async Task ByAnalysis_NothingForThisCaller_IsTheSame404(string @case, bool sessionsAreRead)
    {
        await using var host = await ChatAuthHost.StartAsync();
        var analysisId = ReadableAnalysis(host, grantRead: @case != "no-read");
        var own = host.SeedSession();
        var foreign = host.SeedSession(ownerOid: OtherOid);
        switch (@case)
        {
            case "no-read":
                Bind(host, analysisId, Row(own, Day));
                break;
            case "unknown-analysis":
                analysisId = Guid.NewGuid();
                host.AnalysisRows
                    .Setup(r => r.RetrieveAsync("sprk_analysis", analysisId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault { ErrorCode = -2147220969 }, new FaultReason("does not exist")));
                Bind(host, analysisId, Row(own, Day));
                break;
            case "withheld-from-an-external-caller":
                // An analysis on a service request the caller may Read is internal only (GitHub #3498).
                host.NarrowingMode = NarrowingCallerMode.External;
                analysisId = host.Analysis(("sprk_regardingservicerequest", host.Readable("sprk_servicerequests")));
                Bind(host, analysisId, Row(own, Day));
                break;
            case "only-other-peoples-sessions":
                Bind(host, analysisId, Row(foreign, Day), Row(host.SeedSession(ownerOid: OtherOid), Day.AddDays(1)));
                break;
            case "only-a-session-without-an-owner":
                Bind(host, analysisId, Row(host.SeedSession(ownerOid: null), Day));
                break;
            case "no-session-at-all":
                Bind(host, analysisId);
                break;
        }

        var response = await host.SendAsync(ByAnalysis(analysisId));

        await AssertProblemAsync(response, HttpStatusCode.NotFound, NotFoundBody, analysisId, own, foreign);
        host.Repo.Verify(
            r => r.GetSessionsByAnalysisAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            sessionsAreRead ? Times.Once() : Times.Never());
    }

    // ── a failed read ─────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "By analysis: a read that failed is the retryable 503, never the 404 that means there is no session")]
    [InlineData("analysis-row")]
    [InlineData("caller-rights-throw")]
    [InlineData("caller-rights-unanswered")]
    [InlineData("caller-systemuser")]
    [InlineData("caller-externality")]
    [InlineData("analysis-links")]
    [InlineData("session-list")]
    public async Task ByAnalysis_AReadFailed_Is503(string failedRead)
    {
        await using var host = await ChatAuthHost.StartAsync();
        var analysisId = ReadableAnalysis(host);
        var own = host.SeedSession();
        var ownNewest = host.SeedSession();
        var fault = new HttpRequestException("simulated Dataverse read failure (test)");
        switch (failedRead)
        {
            case "analysis-row":
                host.AnalysisRows
                    .Setup(r => r.RetrieveAsync("sprk_analysis", analysisId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(fault);
                break;
            case "caller-rights-throw":
                host.Access.ThrowOnEveryCall = new TimeoutException("simulated Dataverse timeout (test)");
                break;
            case "caller-rights-unanswered":
                var document = host.Readable("sprk_documents");
                host.Access.FaultedDocuments.Add(document);
                analysisId = host.Analysis(("sprk_documentid", document));
                break;
            case "caller-systemuser":
                host.Probe.SystemUserId = null;
                analysisId = host.PersonalAnalysis(Guid.NewGuid());
                break;
            case "caller-externality":
                host.NarrowingMode = NarrowingCallerMode.LookupFault;
                analysisId = host.Analysis(("sprk_regardingservicerequest", host.Readable("sprk_servicerequests")));
                break;
            case "analysis-links":
                host.NarrowingMode = NarrowingCallerMode.External;
                host.AnalysisRows
                    .Setup(r => r.RetrieveAsync("sprk_analysis", analysisId,
                        It.Is<string[]>(c => c.SequenceEqual(AnalysisAuthorizationFilter.AnalysisWithholdingColumns)), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(fault);
                break;
        }

        Bind(host, analysisId, Row(own, Day), Row(ownNewest, Day.AddDays(1)));
        if (failedRead == "session-list")
        {
            host.Repo.Setup(r => r.GetSessionsByAnalysisAsync(Tenant, analysisId, It.IsAny<CancellationToken>())).ThrowsAsync(fault);
        }

        var response = await host.SendAsync(ByAnalysis(analysisId));

        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, UnavailableBody, analysisId, own, ownNewest);
    }

    // ── the session store (Cosmos DB) ─────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "By analysis: the newest session's store read fails and an older own one exists: 503")]
    [InlineData(CallerOid)]
    [InlineData(OtherOid)]
    public async Task ByAnalysis_TheNewestSessionsStoreReadFails_Is503(string newestOwner)
    {
        await using var host = await ChatAuthHost.StartAsync(sessionStore: true);
        var analysisId = ReadableAnalysis(host);
        SessionsNotStored(host);
        var own = Stored(host, CallerOid);
        var newest = Stored(host, newestOwner);
        StoreReadFails(host, newest);
        Bind(host, analysisId, Row(own, Day), Row(newest, Day.AddDays(1)));

        var response = await host.SendAsync(ByAnalysis(analysisId));

        // Not skipped in favour of the older one: which session is the caller's newest one could not be decided.
        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, UnavailableBody, analysisId, own, newest);
    }

    [Fact(DisplayName = "By analysis: the only session's store read fails: 503, and GetSessionAsync answers null")]
    public async Task ByAnalysis_TheOnlySessionsStoreReadFails_Is503()
    {
        await using var host = await ChatAuthHost.StartAsync(sessionStore: true);
        var analysisId = ReadableAnalysis(host);
        SessionsNotStored(host);
        var only = Stored(host, CallerOid);
        StoreReadFails(host, only);
        Bind(host, analysisId, Row(only, Day));

        var response = await host.SendAsync(ByAnalysis(analysisId));

        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, UnavailableBody, analysisId, only);
        (await host.ReadSessionAsync(only)).Should().BeNull("GetSessionAsync answers null when the store read fails");
    }

    [Fact(DisplayName = "By analysis: a session the store does not hold is not a failed read: the uniform 404")]
    public async Task ByAnalysis_ASessionTheStoreDoesNotHold_IsTheSame404()
    {
        await using var host = await ChatAuthHost.StartAsync(sessionStore: true);
        var analysisId = ReadableAnalysis(host);
        SessionsNotStored(host);
        var absent = Guid.NewGuid().ToString("N");
        Bind(host, analysisId, Row(absent, Day));

        var response = await host.SendAsync(ByAnalysis(analysisId));

        await AssertProblemAsync(response, HttpStatusCode.NotFound, NotFoundBody, analysisId, absent);
    }

    [Fact(DisplayName = "By analysis: Redis faults and the session store answers: the caller's own session")]
    public async Task ByAnalysis_RedisFaultsAndTheStoreAnswers_ReturnsTheOwnSession()
    {
        var redis = new Mock<ITenantCache>(MockBehavior.Strict);
        var down = new TimeoutException("simulated Redis fault (test)");
        redis.Setup(c => c.GetAsync<It.IsAnyType>(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(),
            It.IsAny<string>(), It.IsAny<CancellationToken>())).Throws(down);
        redis.Setup(c => c.SetSlidingAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(),
            It.IsAny<It.IsAnyType>(), It.IsAny<TimeSpan>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).Throws(down);
        await using var host = await ChatAuthHost.StartAsync(sessionStore: true, tenantCache: redis.Object);
        var analysisId = ReadableAnalysis(host);
        SessionsNotStored(host);
        var own = Stored(host, CallerOid);
        Bind(host, analysisId, Row(own, Day));

        var response = await host.SendAsync(ByAnalysis(analysisId));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["sessionId"]!.GetValue<string>().Should().Be(own);
    }

    // ── the log ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "By analysis: other people's sessions are expected and log no warning; a session id the caller names still does")]
    public async Task OwnershipWarning_IsKeptForASessionTheCallerNames_AndNotRaisedByTheLookup()
    {
        using var logs = new WarningLog();
        await using var host = await ChatAuthHost.StartAsync(logs);
        var analysisId = ReadableAnalysis(host);
        var foreign = host.SeedSession(ownerOid: OtherOid);
        Bind(host, analysisId, Row(foreign, Day));

        await host.SendAsync(ByAnalysis(analysisId));
        logs.Lines.Should().NotContain(line => line.Contains("Session ownership DENIED"));

        await host.SendAsync(Get($"/api/ai/chat/sessions/{foreign}/history"));
        logs.Lines.Should().ContainSingle(line => line.Contains("Session ownership DENIED") && line.Contains(foreign));
    }

    [Fact(DisplayName = "Analysis-read fault: the log line states 503 on the lookup and uniform 404 on a session create")]
    public async Task AnalysisReadFault_LogsTheStatusTheLookupAnswers()
    {
        using var logs = new WarningLog();
        await using var host = await ChatAuthHost.StartAsync(logs);
        var analysisId = ReadableAnalysis(host);
        host.AnalysisRows
            .Setup(r => r.RetrieveAsync("sprk_analysis", analysisId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("simulated Dataverse read failure (test)"));

        (await host.SendAsync(ByAnalysis(analysisId))).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        logs.Lines.Should().ContainSingle(line => line.Contains("Analysis-read rule for"))
            .Which.Should().EndWith("faulted; 503 (fail closed)");

        // A session create on an analysis host asks the same rule without a fault answer of its own.
        logs.Lines.Clear();
        var create = new HttpRequestMessage(HttpMethod.Post, "/api/ai/chat/sessions")
        {
            Content = JsonContent.Create(new { hostContext = new { entityType = "sprk_analysis", entityId = analysisId.ToString() } }),
        };
        create.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");
        create.Headers.Add(PlaybookAuthzTestAuthHandler.CallerHeader, CallerOid);
        (await host.SendAsync(create)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        logs.Lines.Should().ContainSingle(line => line.Contains("Analysis-read rule for"))
            .Which.Should().EndWith("faulted; uniform 404 (fail closed)");
    }

    // ── helpers ───────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>An analysis on a matter; the caller holds Read on the matter unless told otherwise.</summary>
    private static Guid ReadableAnalysis(ChatAuthHost host, bool grantRead = true) =>
        host.Analysis((MatterAnchor, grantRead ? host.Readable(Matters) : Guid.NewGuid()));

    private static AnalysisSessionSummary Row(string sessionId, DateTimeOffset createdOn, bool archived = false) =>
        new(sessionId, MessageCount: 3, IsArchived: archived, CreatedOn: createdOn);

    private static void Bind(ChatAuthHost host, Guid analysisId, params AnalysisSessionSummary[] rows) =>
        host.Repo.Setup(r => r.GetSessionsByAnalysisAsync(Tenant, analysisId, It.IsAny<CancellationToken>())).ReturnsAsync(rows);

    /// <summary>The store holds nothing but what <see cref="Stored"/> adds: every other read is Cosmos's 404.</summary>
    private static void SessionsNotStored(ChatAuthHost host) =>
        host.SessionStore
            .Setup(c => c.ReadItemAsync<StoredSession>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CosmosException("not found (test)", HttpStatusCode.NotFound, 0, "test", 0));

    private static string Stored(ChatAuthHost host, string ownerOid)
    {
        var sessionId = Guid.NewGuid().ToString("N");
        var response = new Mock<ItemResponse<StoredSession>>();
        response.SetupGet(r => r.Resource).Returns(() => new StoredSession
        {
            Id = sessionId,
            SessionId = sessionId,
            TenantId = Tenant,
            OwnerOid = ownerOid,
        });
        host.SessionStore
            .Setup(c => c.ReadItemAsync<StoredSession>(
                sessionId, new PartitionKey(Tenant), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(response.Object);
        return sessionId;
    }

    private static void StoreReadFails(ChatAuthHost host, string sessionId) =>
        host.SessionStore
            .Setup(c => c.ReadItemAsync<StoredSession>(
                sessionId, new PartitionKey(Tenant), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CosmosException("simulated store fault (test)", HttpStatusCode.ServiceUnavailable, 0, "test", 0));

    private static HttpRequestMessage ByAnalysis(Guid analysisId) => Get($"/api/ai/chat/sessions/by-analysis/{analysisId}");

    private static HttpRequestMessage Get(string path)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");
        request.Headers.Add(PlaybookAuthzTestAuthHandler.CallerHeader, CallerOid);
        return request;
    }

    /// <summary>The whole body apart from the correlation ids, and none of the ids the request or the store knows.</summary>
    private static async Task AssertProblemAsync(
        HttpResponseMessage response, HttpStatusCode status, string expectedBody, Guid analysisId, params string[] sessionIds)
    {
        var raw = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, raw);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        raw.Should().NotContain(analysisId.ToString()).And.NotContainAny(sessionIds);

        var node = JsonNode.Parse(raw)!.AsObject();
        node["correlationId"]!.GetValue<string>().Should().NotBeNullOrEmpty();
        node.Remove("correlationId");
        node.Remove("traceId");
        node.ToJsonString().Should().Be(expectedBody);
    }

    private sealed class WarningLog : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                Lines.Enqueue(formatter(state, exception));
            }
        }

        public void Dispose()
        {
        }
    }
}
