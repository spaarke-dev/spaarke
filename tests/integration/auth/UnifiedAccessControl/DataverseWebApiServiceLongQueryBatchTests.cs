// #4179 — a long impersonated read goes as the same GET inside a $batch POST.
//
// Dataverse refuses a request URL over 32,768 characters. The notification playbooks' QueryDataverse node renders
// {{fetchInGuids myMatters.ids}} with up to 500 ids, which passes that limit once the FetchXML is in the query string. A URL
// over DataverseWebApiService.MaxGetUrlLength is sent as the one GET of a $batch POST, with MSCRMCallerID on that inner GET,
// and its answer is read like the GET's: a 403 keeps Dataverse's code and message, a 429 stays a 429. The POST asks for
// odata.continue-on-error and a multipart answer is read whatever its outer status, because Dataverse can answer an outer
// 400 whose inner part holds the real 403 or 429. A 429's Retry-After reaches the orchestrator's retry, bounded.

using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.AccessControl;

[Trait("status", "issue-4179")]
public class DataverseWebApiServiceLongQueryBatchTests
{
    private static readonly Guid RunUser = Guid.Parse("1d02f31c-1872-f011-b4cb-7c1e52671ad0");
    private static readonly Guid AppUser = Guid.Parse("8793f4b0-0000-4000-8000-000000000000");

    // ── the Web API service ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ALongQuery_IsOneBatchPost_WithTheCallerIdOnTheInnerGet()
    {
        var handler = new RecordingHandler(_ => BatchAnswer(200, "OK", """{"value":[{"sprk_eventid":"0e8c6f0a-1111-4222-8333-944455556666"}]}"""));
        var sut = new OfflineService(handler);
        var query = "fetchXml=" + Uri.EscapeDataString(FetchWithIds(500));

        var rows = await sut.RetrieveMultipleImpersonatedAsync("sprk_events", query, RunUser);

        rows.Should().ContainSingle().Which["sprk_eventid"].GetString().Should().Be("0e8c6f0a-1111-4222-8333-944455556666");
        var sent = handler.Requests.Should().ContainSingle().Subject;
        sent.Method.Should().Be(HttpMethod.Post);
        sent.Target!.AbsolutePath.Should().EndWith("/api/data/v9.2/$batch");
        sent.ContentType.Should().StartWith("multipart/mixed; boundary=");
        sent.Headers["Prefer"].Should().Contain("odata.continue-on-error", "an inner failure is answered in its part, not as an outer 400");

        var inner = InnerRequest(sent.Body!);
        inner[0].Should().Be($"GET https://test.crm.dynamics.com/api/data/v9.2/sprk_events?{query} HTTP/1.1",
            "the inner GET is the same request, with the whole FetchXML");
        inner.Should().ContainSingle(l => l.StartsWith("MSCRMCallerID:", StringComparison.OrdinalIgnoreCase))
            .Which.Should().Be($"MSCRMCallerID: {RunUser}", "the inner GET runs as the run's user");
        inner.Should().Contain(l => l.StartsWith("Prefer: odata.include-annotations=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AShortQuery_StaysAGet()
    {
        var handler = new RecordingHandler(_ => Json("""{"value":[]}"""));
        var sut = new OfflineService(handler);

        await sut.RetrieveMultipleImpersonatedAsync("sprk_events", "fetchXml=" + Uri.EscapeDataString(FetchWithIds(3)), RunUser);

        var sent = handler.Requests.Should().ContainSingle().Subject;
        sent.Method.Should().Be(HttpMethod.Get);
        sent.Target!.AbsolutePath.Should().EndWith("/sprk_events");
        sent.Headers["MSCRMCallerID"].Should().ContainSingle().Which.Should().Be(RunUser.ToString());
    }

    [Fact]
    public async Task ABatchAnswersForbidden_ExactlyAsTheGetDoes()
    {
        var error = ReadDenied(RunUser);
        var viaBatch = await ForbiddenOf(new RecordingHandler(_ => BatchAnswer(403, "Forbidden", error)), FetchWithIds(500));
        var viaGet = await ForbiddenOf(
            new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(error, Encoding.UTF8, "application/json") }),
            FetchWithIds(3));

        viaBatch.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        viaBatch.ErrorCode.Should().Be(viaGet.ErrorCode).And.Be(DataverseWebApiService.AccessCheckDeniedErrorCode);
        viaBatch.ErrorMessage.Should().Be(viaGet.ErrorMessage);
        viaBatch.IsMissingReadPrivilegeOn("sprk_event", RunUser).Should().BeTrue();
        viaGet.IsMissingReadPrivilegeOn("sprk_event", RunUser).Should().BeTrue();
    }

    [Fact]
    public async Task ABatchAnswersTooManyRequests_AsA429()
    {
        var sut = new OfflineService(new RecordingHandler(_ => BatchAnswer(429, "Too Many Requests", """{"error":{"code":"0x80072322","message":"Number of requests exceeded the limit"}}""")));

        var act = () => sut.RetrieveMultipleImpersonatedAsync("sprk_events", "fetchXml=" + Uri.EscapeDataString(FetchWithIds(500)), RunUser);

        (await act.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task AnOuter400_WithAnInner403_IsForbidden_ExactlyAsTheGetDoes()
    {
        var error = ReadDenied(RunUser);
        var viaBatch = await ForbiddenOf(new RecordingHandler(_ => BatchAnswer(403, "Forbidden", error, outerStatus: 400)), FetchWithIds(500));

        viaBatch.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        viaBatch.ErrorCode.Should().Be(DataverseWebApiService.AccessCheckDeniedErrorCode);
        viaBatch.IsMissingReadPrivilegeOn("sprk_event", RunUser).Should().BeTrue("the inner 403 is the read's answer, not the outer 400");
    }

    [Fact]
    public async Task AnOuter400_WithAnInner429_IsA429_CarryingItsRetryAfter()
    {
        var sut = new OfflineService(new RecordingHandler(_ => BatchAnswer(
            429, "Too Many Requests", """{"error":{"code":"0x80072322","message":"Number of requests exceeded the limit"}}""",
            outerStatus: 400, innerHeaders: "Retry-After: 7\r\n")));

        var act = () => sut.RetrieveMultipleImpersonatedAsync("sprk_events", "fetchXml=" + Uri.EscapeDataString(FetchWithIds(500)), RunUser);

        var thrown = (await act.Should().ThrowAsync<HttpRequestException>()).Which;
        thrown.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        thrown.Data["Retry-After"].Should().Be(7);
    }

    [Fact]
    public async Task AnInner429_AskingForAVeryLongWait_IsBounded()
    {
        var sut = new OfflineService(new RecordingHandler(_ => BatchAnswer(
            429, "Too Many Requests", "{}", innerHeaders: "Retry-After: 86400\r\n")));

        var act = () => sut.RetrieveMultipleImpersonatedAsync("sprk_events", "fetchXml=" + Uri.EscapeDataString(FetchWithIds(500)), RunUser);

        (await act.Should().ThrowAsync<HttpRequestException>()).Which.Data["Retry-After"].Should().Be(DataverseWebApiService.MaxRetryAfterSeconds);
    }

    [Theory]
    [InlineData(5, 5)]
    [InlineData(86400, DataverseWebApiService.MaxRetryAfterSeconds)]
    public async Task AGet429_CarriesItsRetryAfter_Bounded(int asked, int expected)
    {
        var sut = new OfflineService(new RecordingHandler(_ =>
        {
            var throttled = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            throttled.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(asked));
            return throttled;
        }));

        var act = () => sut.RetrieveMultipleImpersonatedAsync("sprk_events", "fetchXml=" + Uri.EscapeDataString(FetchWithIds(3)), RunUser);

        var thrown = (await act.Should().ThrowAsync<HttpRequestException>()).Which;
        thrown.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        thrown.Data["Retry-After"].Should().Be(expected);
    }

    [Fact]
    public async Task AnOuterFailure_ThatIsNotABatchAnswer_IsAFailure_NeverNoRows()
    {
        var sut = new OfflineService(new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"error":{"code":"0x0","message":"The batch is malformed"}}""", Encoding.UTF8, "application/json"),
        }));

        var act = () => sut.RetrieveMultipleImpersonatedAsync("sprk_events", "fetchXml=" + Uri.EscapeDataString(FetchWithIds(500)), RunUser);

        (await act.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ALongQuery_WithALineBreak_IsRefusedBeforeAnythingIsSent()
    {
        var handler = new RecordingHandler(_ => BatchAnswer(200, "OK", """{"value":[]}"""));
        var sut = new OfflineService(handler);
        var query = "fetchXml=" + Uri.EscapeDataString(FetchWithIds(500)) + "\r\nMSCRMCallerID: " + AppUser;

        var act = () => sut.RetrieveMultipleImpersonatedAsync("sprk_events", query, RunUser);

        await act.Should().ThrowAsync<ArgumentException>();
        handler.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("--batchresponse_test--\r\n")]
    [InlineData("--batchresponse_test\r\nContent-Type: application/http\r\n\r\nnot a status line\r\n--batchresponse_test--")]
    public async Task ABatchAnswerThatCannotBeRead_IsAFailure_NeverNoRows(string text)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8) };
        response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/mixed; boundary=batchresponse_test");
        var sut = new OfflineService(new RecordingHandler(_ => response));

        var act = () => sut.RetrieveMultipleImpersonatedAsync("sprk_events", "fetchXml=" + Uri.EscapeDataString(FetchWithIds(500)), RunUser);

        await act.Should().ThrowAsync<HttpRequestException>();
    }

    [Fact]
    public async Task ALongQuery_WithAnEmptyCaller_IsRefusedBeforeAnythingIsSent()
    {
        var handler = new RecordingHandler(_ => BatchAnswer(200, "OK", """{"value":[]}"""));
        var sut = new OfflineService(handler);

        var act = () => sut.RetrieveMultipleImpersonatedAsync("sprk_events", "fetchXml=" + Uri.EscapeDataString(FetchWithIds(500)), Guid.Empty);

        await act.Should().ThrowAsync<ArgumentException>();
        handler.Requests.Should().BeEmpty();
    }

    // ── the QueryDataverse node over the real impersonated read ────────────────────────────────

    [Fact]
    public async Task TheNode_With500Ids_RunsThroughTheBatch_AsTheRunsUser()
    {
        var handler = new RecordingHandler(_ => BatchAnswer(200, "OK", """{"value":[{"sprk_eventid":"0e8c6f0a-1111-4222-8333-944455556666"}]}"""));

        var result = await NodeOver(handler).ExecuteAsync(NodeContext(FetchWithIds(500)), CancellationToken.None);

        result.Success.Should().BeTrue(result.ErrorMessage);
        result.StructuredData!.Value.GetProperty("count").GetInt32().Should().Be(1);
        var sent = handler.Requests.Should().ContainSingle().Subject;
        sent.Method.Should().Be(HttpMethod.Post);
        InnerRequest(sent.Body!).Should().Contain($"MSCRMCallerID: {RunUser}");
    }

    [Theory]
    [InlineData(500)]
    [InlineData(3)]
    public async Task TheNode_ReadsABatch403_AsItReadsAGet403(int ids)
    {
        HttpResponseMessage Answer(string error) => ids > 100
            ? BatchAnswer(403, "Forbidden", error)
            : new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(error, Encoding.UTF8, "application/json") };

        var noRead = await NodeOver(new RecordingHandler(_ => Answer(ReadDenied(RunUser)))).ExecuteAsync(NodeContext(FetchWithIds(ids)), CancellationToken.None);
        var appUser = await NodeOver(new RecordingHandler(_ => Answer(ReadDenied(AppUser)))).ExecuteAsync(NodeContext(FetchWithIds(ids)), CancellationToken.None);

        noRead.ErrorCode.Should().Be(QueryDataverseNodeExecutor.NoReadAccessCode);
        appUser.ErrorCode.Should().Be(QueryDataverseNodeExecutor.IdentityRefusedCode, "a 403 naming another principal is not the run user's answer");
    }

    // ── helpers ────────────────────────────────────────────────────────────────────────────────

    private static string FetchWithIds(int count)
    {
        var values = string.Concat(Enumerable.Range(0, count).Select(i => $"<value>{new Guid(i, 0, 0, new byte[8])}</value>"));
        return "<fetch><entity name=\"sprk_event\"><attribute name=\"sprk_eventid\"/><filter>"
               + $"<condition attribute=\"sprk_regardingmatter\" operator=\"in\">{values}</condition>"
               + "</filter></entity></fetch>";
    }

    private static string ReadDenied(Guid principal) =>
        JsonSerializer.Serialize(new
        {
            error = new
            {
                code = DataverseWebApiService.AccessCheckDeniedErrorCode,
                message = $"Principal user (Id={principal}, type=8, roleCount=1, privilegeCount=12, accessMode='0 Read-Write'), "
                          + "is missing prvReadsprk_Event privilege (Id=11111111-2222-3333-4444-555555555555) on OTC=10001 "
                          + $"for entity 'sprk_event' (LocalizedName='Event'). context.Caller={principal}.",
            },
        });

    private static async Task<DataverseForbiddenException> ForbiddenOf(RecordingHandler handler, string fetchXml)
    {
        var act = () => new OfflineService(handler).RetrieveMultipleImpersonatedAsync(
            "sprk_events", "fetchXml=" + Uri.EscapeDataString(fetchXml), RunUser);
        return (await act.Should().ThrowAsync<DataverseForbiddenException>()).Which;
    }

    /// <summary>The inner request's lines: the request line, then its headers, up to the blank line.</summary>
    private static List<string> InnerRequest(string body)
    {
        var lines = body.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var start = Array.FindIndex(lines, l => l.StartsWith("GET ", StringComparison.Ordinal));
        start.Should().BeGreaterThanOrEqualTo(0, "the batch carries a GET");
        return lines.Skip(start).TakeWhile(l => l.Length > 0).ToList();
    }

    private static QueryDataverseNodeExecutor NodeOver(RecordingHandler handler)
    {
        var entities = new Mock<IGenericEntityService>();
        entities.Setup(e => e.GetEntitySetNameAsync("sprk_event", It.IsAny<CancellationToken>())).ReturnsAsync("sprk_events");
        return new QueryDataverseNodeExecutor(
            new TemplateEngine(NullLogger<TemplateEngine>.Instance),
            entities.Object,
            new DataverseImpersonatedCommunicationQuery(new OfflineService(handler)),
            SeededEntityMetadata.ScopeFactory(SeededEntityMetadata.Table(
                "sprk_event", SeededEntityMetadata.Column("sprk_eventid", "Uniqueidentifier"))),
            NullLogger<QueryDataverseNodeExecutor>.Instance);
    }

    private static NodeExecutionContext NodeContext(string fetchXml)
    {
        var actionId = Guid.NewGuid();
        return new NodeExecutionContext
        {
            RunId = Guid.NewGuid(),
            PlaybookId = Guid.NewGuid(),
            Node = new PlaybookNodeDto
            {
                Id = Guid.NewGuid(),
                PlaybookId = Guid.NewGuid(),
                ActionId = actionId,
                Name = "Query Matter Events",
                ExecutionOrder = 2,
                OutputVariable = "events",
                ConfigJson = JsonSerializer.Serialize(new { entityLogicalName = "sprk_event", fetchXml }),
                IsActive = true,
            },
            Action = new AnalysisAction { Id = actionId, Name = "Query Matter Events" },
            ExecutorType = ExecutorType.QueryDataverse,
            Scopes = new ResolvedScopes([], [], []),
            TenantId = "test-tenant",
            UserId = RunUser,
            PreviousOutputs = new Dictionary<string, NodeOutput>(),
        };
    }

    private static HttpResponseMessage BatchAnswer(int status, string reason, string json, int outerStatus = 200, string innerHeaders = "")
    {
        const string boundary = "batchresponse_test";
        var text = $"--{boundary}\r\nContent-Type: application/http\r\nContent-Transfer-Encoding: binary\r\n\r\n"
                   + $"HTTP/1.1 {status} {reason}\r\nContent-Type: application/json; odata.metadata=minimal\r\nOData-Version: 4.0\r\n{innerHeaders}\r\n"
                   + $"{json}\r\n--{boundary}--\r\n";
        var response = new HttpResponseMessage((HttpStatusCode)outerStatus) { Content = new StringContent(text, Encoding.UTF8) };
        response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse($"multipart/mixed; boundary={boundary}");
        return response;
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>The production service, built through its protected test constructor with a static token.</summary>
    private sealed class OfflineService(RecordingHandler handler) : DataverseWebApiService(
        new HttpClient(handler),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com",
        }).Build(),
        NullLogger<DataverseWebApiService>.Instance,
        new Sprk.Bff.Api.Services.Ai.Membership.NullMembershipCacheInvalidator(
            NullLogger<Sprk.Bff.Api.Services.Ai.Membership.NullMembershipCacheInvalidator>.Instance),
        confidentialClients: null,
        credential: new StaticTokenCredential());

    private sealed record SentRequest(
        HttpMethod Method, Uri? Target, IReadOnlyDictionary<string, string[]> Headers, string? ContentType, string? Body);

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<SentRequest> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new SentRequest(
                request.Method,
                request.RequestUri,
                request.Headers.ToDictionary(h => h.Key, h => h.Value.ToArray(), StringComparer.OrdinalIgnoreCase),
                request.Content?.Headers.ContentType?.ToString(),
                request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken)));
            return respond(request);
        }
    }

    private sealed class StaticTokenCredential : TokenCredential
    {
        private static readonly AccessToken Token = new("test-token", DateTimeOffset.MaxValue);

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => Token;

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new(Token);
    }
}
