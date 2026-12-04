// -----------------------------------------------------------------------------
// RestApiContentUnderstandingAnalyzerDeployerTests.cs
//
// Unit tests over RestApiContentUnderstandingAnalyzerDeployer (eBilling, closes #1915 / ebilling-r1 DEF-001) and the
// embedded analyzer set. ADR-038 path #1: no live Azure call — a fake HttpMessageHandler plays the Content
// Understanding data plane and a fake TokenCredential hands out a token.
// -----------------------------------------------------------------------------

using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Provisioning.ControlPlane.Handlers.AiSeedChain;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

public sealed class RestApiContentUnderstandingAnalyzerDeployerTests
{
    private const string Account = "sprk-acme-prod-cu";
    private const string Endpoint = "https://sprk-acme-prod-cu.services.ai.azure.com/";
    private const string Host = "https://sprk-acme-prod-cu.services.ai.azure.com";
    private const string AnalyzerId = "sprk_test_v1";
    private const string AnalyzerUrl = $"{Host}/contentunderstanding/analyzers/{AnalyzerId}?api-version=2025-11-01";
    private const string DefaultsUrl = $"{Host}/contentunderstanding/defaults?api-version=2025-11-01";
    private const string OperationUrl = $"{Host}/contentunderstanding/analyzers/{AnalyzerId}/operations/op-1?api-version=2025-11-01";

    private const string Definition =
        "{\"analyzerId\":\"sprk_test_v1\",\"baseAnalyzerId\":\"prebuilt-document\"," +
        "\"config\":{\"enableOcr\":true,\"segmentPerPage\":false,\"locales\":[\"en-US\"]},\"models\":{\"completion\":\"gpt-5.2\"}," +
        "\"tags\":{\"apiVersion\":\"2025-11-01\"},\"fieldSchema\":{\"fields\":{\"Total\":{\"type\":\"number\"}}}}";

    /// <summary>What the service returns for an analyzer equal to <see cref="Definition"/>: its own properties added.</summary>
    private static string Deployed(Action<JsonObject>? change = null)
    {
        var node = JsonNode.Parse(Definition)!.AsObject();
        node["createdAt"] = "2026-12-01T10:00:00Z";
        node["lastModifiedAt"] = "2026-12-01T10:00:00Z";
        node["status"] = "ready";
        node["warnings"] = new JsonArray();
        node["supportedModels"] = new JsonObject { ["completion"] = new JsonArray("gpt-5.2") };
        node["config"]!["workflow"] = "standard.2025-11-01";   // resolved by the service; not in the file
        change?.Invoke(node);
        return node.ToJsonString();
    }

    [Fact]
    public async Task Missing_PatchesDefaults_ThenPutsPollsAndVerifies()
    {
        var service = new FakeContentUnderstanding();
        service.On(HttpMethod.Get, AnalyzerUrl, _ => service.Created ? Json(HttpStatusCode.OK, Deployed()) : Json(HttpStatusCode.NotFound, "{\"error\":{\"code\":\"NotFound\"}}"));
        service.On(HttpMethod.Patch, DefaultsUrl, _ => Json(HttpStatusCode.OK, "{}"));
        service.On(HttpMethod.Put, AnalyzerUrl, _ =>
        {
            service.Created = true;
            var r = Json(HttpStatusCode.Created, "{}");
            r.Headers.Add("Operation-Location", OperationUrl);
            return r;
        });
        var polls = 0;
        service.On(HttpMethod.Get, OperationUrl, _ => Json(HttpStatusCode.OK, ++polls < 2 ? "{\"status\":\"Running\"}" : "{\"status\":\"Succeeded\"}"));
        var credential = new FakeCredential();

        var outcome = await Build(service, credential).SetUpAsync(Endpoint, Account, CancellationToken.None);

        outcome.Should().BeOfType<ContentUnderstandingSetupOutcome.Success>()
            .Which.Summary.Should().Contain($"created [{AnalyzerId}]");
        service.Log.Select(r => $"{r.Method} {r.Url}").Should().Equal(
            $"GET {AnalyzerUrl}",
            $"PATCH {DefaultsUrl}",
            $"PUT {AnalyzerUrl}",
            $"GET {OperationUrl}",
            $"GET {OperationUrl}",
            $"GET {AnalyzerUrl}");
        var patch = service.Log.Single(r => r.Method == "PATCH");
        patch.ContentType.Should().Be("application/merge-patch+json");
        JsonNode.Parse(patch.Body!)!["modelDeployments"]!["prebuilt-analyzer-completion"]!.GetValue<string>().Should().Be("gpt-5.2");
        JsonNode.Parse(patch.Body!)!["modelDeployments"]!["text-embedding-3-large"]!.GetValue<string>().Should().Be("text-embedding-3-large");
        var put = service.Log.Single(r => r.Method == "PUT");
        put.ContentType.Should().Be("application/json");
        JsonNode.DeepEquals(JsonNode.Parse(put.Body!), JsonNode.Parse(Definition)).Should().BeTrue("the PUT body is the file");
        service.Log.Should().OnlyContain(r => r.Authorization == "Bearer cu-test-token");
        credential.Scopes.Should().Equal("https://cognitiveservices.azure.com/.default");
    }

    [Fact]
    public async Task Equal_IsANoOp_NoPut()
    {
        var service = new FakeContentUnderstanding();
        service.On(HttpMethod.Get, AnalyzerUrl, _ => Json(HttpStatusCode.OK, Deployed()));
        service.On(HttpMethod.Patch, DefaultsUrl, _ => Json(HttpStatusCode.OK, "{}"));

        var outcome = await Build(service).SetUpAsync(Endpoint, Account, CancellationToken.None);

        outcome.Should().BeOfType<ContentUnderstandingSetupOutcome.Success>()
            .Which.Summary.Should().Contain("created []").And.Contain($"unchanged [{AnalyzerId}]");
        service.Log.Should().NotContain(r => r.Method == "PUT");
    }

    [Theory]
    [InlineData("changed")]   // a value differs
    [InlineData("addedUnderFieldSchema")]   // the service has a field the file does not: /fieldSchema stays strict
    [InlineData("addedArrayElement")]       // the service has an element of an array the file states
    [InlineData("removed")]   // the file has a property the service does not
    public async Task Different_FailsWithoutAnyWrite(string how)
    {
        var service = new FakeContentUnderstanding();
        service.On(HttpMethod.Get, AnalyzerUrl, _ => Json(HttpStatusCode.OK, Deployed(n =>
        {
            switch (how)
            {
                case "changed": n["fieldSchema"]!["fields"]!["Total"]!["type"] = "string"; break;
                case "addedUnderFieldSchema": n["fieldSchema"]!["fields"]!["Extra"] = new JsonObject { ["type"] = "string" }; break;
                case "addedArrayElement": n["config"]!["locales"]!.AsArray().Add("de-DE"); break;
                default: n["models"]!.AsObject().Remove("completion"); break;
            }
        })));
        service.On(HttpMethod.Patch, DefaultsUrl, _ => Json(HttpStatusCode.OK, "{}"));
        service.On(HttpMethod.Put, AnalyzerUrl, _ => Json(HttpStatusCode.Created, "{}"));

        var outcome = await Build(service).SetUpAsync(Endpoint, Account, CancellationToken.None);

        outcome.Should().BeOfType<ContentUnderstandingSetupOutcome.Differs>()
            .Which.Diagnostic.Should().Contain(AnalyzerId).And.Contain("Nothing was written");
        service.Log.Should().OnlyContain(r => r.Method == "GET", "a differing analyzer refuses before the defaults PATCH and any PUT");
    }

    [Fact]
    public async Task OperationFails_ReportsFailed()
    {
        var service = new FakeContentUnderstanding();
        service.On(HttpMethod.Get, AnalyzerUrl, _ => Json(HttpStatusCode.NotFound, "{}"));
        service.On(HttpMethod.Patch, DefaultsUrl, _ => Json(HttpStatusCode.OK, "{}"));
        service.On(HttpMethod.Put, AnalyzerUrl, _ =>
        {
            var r = Json(HttpStatusCode.Accepted, "{}");
            r.Headers.Add("Operation-Location", OperationUrl);
            return r;
        });
        service.On(HttpMethod.Get, OperationUrl, _ => Json(HttpStatusCode.OK, "{\"status\":\"Failed\",\"error\":{\"code\":\"InvalidModel\"}}"));

        var outcome = await Build(service).SetUpAsync(Endpoint, Account, CancellationToken.None);

        outcome.Should().BeOfType<ContentUnderstandingSetupOutcome.Failed>()
            .Which.Diagnostic.Should().Contain("operation Failed").And.Contain("InvalidModel");
    }

    [Fact]
    public async Task DefaultsPatchRefused_ReportsFailed_AndCreatesNothing()
    {
        var service = new FakeContentUnderstanding();
        service.On(HttpMethod.Get, AnalyzerUrl, _ => Json(HttpStatusCode.NotFound, "{}"));
        service.On(HttpMethod.Patch, DefaultsUrl, _ => Json(HttpStatusCode.Forbidden, "{\"error\":{\"code\":\"PermissionDenied\"}}"));

        var outcome = await Build(service).SetUpAsync(Endpoint, Account, CancellationToken.None);

        outcome.Should().BeOfType<ContentUnderstandingSetupOutcome.Failed>()
            .Which.Diagnostic.Should().Contain("403").And.Contain("No analyzer was created");
        service.Log.Should().NotContain(r => r.Method == "PUT");
    }

    [Fact]
    public async Task AnOperationLocationOnAnotherHost_IsNeverSentTheToken()
    {
        var service = new FakeContentUnderstanding();
        service.On(HttpMethod.Get, AnalyzerUrl, _ => Json(HttpStatusCode.NotFound, "{}"));
        service.On(HttpMethod.Patch, DefaultsUrl, _ => Json(HttpStatusCode.OK, "{}"));
        service.On(HttpMethod.Put, AnalyzerUrl, _ =>
        {
            var r = Json(HttpStatusCode.Accepted, "{}");
            r.Headers.Add("Operation-Location", "https://evil.example.com/op");
            return r;
        });

        var act = () => Build(service).SetUpAsync(Endpoint, Account, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Refusing to send the access token*");
        service.Log.Should().NotContain(r => r.Url.Contains("evil.example.com"));
    }

    [Fact]
    public async Task Throttled_IsRetried()
    {
        var service = new FakeContentUnderstanding();
        var gets = 0;
        service.On(HttpMethod.Get, AnalyzerUrl, _ => ++gets == 1 ? Json(HttpStatusCode.TooManyRequests, "{}") : Json(HttpStatusCode.OK, Deployed()));
        service.On(HttpMethod.Patch, DefaultsUrl, _ => Json(HttpStatusCode.OK, "{}"));

        var outcome = await Build(service).SetUpAsync(Endpoint, Account, CancellationToken.None);

        outcome.Should().BeOfType<ContentUnderstandingSetupOutcome.Success>();
        gets.Should().Be(2);
    }

    [Fact]
    public void Differences_IgnoresServerPropertiesAndTheResolvedWorkflow_ButNotAWorkflowTheFileStates()
    {
        RestApiContentUnderstandingAnalyzerDeployer.Differences(Definition, Deployed()).Should().BeEmpty();

        var withWorkflow = JsonNode.Parse(Definition)!;
        withWorkflow["config"]!["workflow"] = "default";
        RestApiContentUnderstandingAnalyzerDeployer.Differences(withWorkflow.ToJsonString(), Deployed())
            .Should().ContainSingle().Which.Should().Contain("/config/workflow");
    }

    // ---------- review finding B: a property only the service returns, outside /fieldSchema, is tolerated ----------

    [Fact]
    public async Task ServiceOnlyPropertyOutsideFieldSchema_IsTolerated_NoWrite()
    {
        var service = new FakeContentUnderstanding();
        service.On(HttpMethod.Get, AnalyzerUrl, _ => Json(HttpStatusCode.OK, Deployed(n =>
        {
            n["config"]!["enableLayout"] = true;                      // a service default the file does not state
            n["processingLocation"] = "geography";                     // a new top-level property
        })));
        service.On(HttpMethod.Patch, DefaultsUrl, _ => Json(HttpStatusCode.OK, "{}"));

        var outcome = await Build(service).SetUpAsync(Endpoint, Account, CancellationToken.None);

        outcome.Should().BeOfType<ContentUnderstandingSetupOutcome.Success>()
            .Which.Summary.Should().Contain($"unchanged [{AnalyzerId}]");
        service.Log.Should().NotContain(r => r.Method == "PUT");
        var tolerated = new List<string>();
        RestApiContentUnderstandingAnalyzerDeployer.Differences(Definition, Deployed(n => n["config"]!["enableLayout"] = true), tolerated)
            .Should().BeEmpty();
        tolerated.Should().Equal("/config/enableLayout");
    }

    // ---------- review finding A: the analyzer's status must be "ready" ----------

    [Fact]
    public async Task FailedAndEqual_IsRecreated_WithAllowReplace_AndVerifiedReady()
    {
        var service = new FakeContentUnderstanding();
        service.On(HttpMethod.Get, AnalyzerUrl, _ => Json(HttpStatusCode.OK, Deployed(n => n["status"] = service.Created ? "ready" : "failed")));
        service.On(HttpMethod.Patch, DefaultsUrl, _ => Json(HttpStatusCode.OK, "{}"));
        service.On(HttpMethod.Put, AnalyzerUrl + "&allowReplace=true", _ =>
        {
            service.Created = true;
            var r = Json(HttpStatusCode.Created, "{}");
            r.Headers.Add("Operation-Location", OperationUrl);
            return r;
        });
        service.On(HttpMethod.Get, OperationUrl, _ => Json(HttpStatusCode.OK, "{\"status\":\"Succeeded\"}"));

        var outcome = await Build(service).SetUpAsync(Endpoint, Account, CancellationToken.None);

        outcome.Should().BeOfType<ContentUnderstandingSetupOutcome.Success>()
            .Which.Summary.Should().Contain($"created [{AnalyzerId}]").And.Contain("unchanged []");
        var put = service.Log.Single(r => r.Method == "PUT");
        JsonNode.DeepEquals(JsonNode.Parse(put.Body!), JsonNode.Parse(Definition)).Should().BeTrue("the re-create PUTs the file");
    }

    [Fact]
    public async Task FailedAndDifferent_IsDiffers_NothingWritten()
    {
        var service = new FakeContentUnderstanding();
        service.On(HttpMethod.Get, AnalyzerUrl, _ => Json(HttpStatusCode.OK, Deployed(n =>
        {
            n["status"] = "failed";
            n["fieldSchema"]!["fields"]!["Total"]!["type"] = "string";
        })));

        var outcome = await Build(service).SetUpAsync(Endpoint, Account, CancellationToken.None);

        outcome.Should().BeOfType<ContentUnderstandingSetupOutcome.Differs>();
        service.Log.Should().OnlyContain(r => r.Method == "GET");
    }

    [Fact]
    public async Task Creating_IsReReadUntilReady_ThenUnchanged()
    {
        var service = new FakeContentUnderstanding();
        var gets = 0;
        service.On(HttpMethod.Get, AnalyzerUrl, _ => Json(HttpStatusCode.OK, Deployed(n => n["status"] = ++gets < 3 ? "creating" : "ready")));
        service.On(HttpMethod.Patch, DefaultsUrl, _ => Json(HttpStatusCode.OK, "{}"));

        var outcome = await Build(service).SetUpAsync(Endpoint, Account, CancellationToken.None);

        outcome.Should().BeOfType<ContentUnderstandingSetupOutcome.Success>()
            .Which.Summary.Should().Contain($"unchanged [{AnalyzerId}]");
        gets.Should().Be(3);
        service.Log.Should().NotContain(r => r.Method == "PUT");
    }

    [Fact]
    public async Task CreatingPastTheTimeout_Fails_NothingWritten()
    {
        var service = new FakeContentUnderstanding();
        service.On(HttpMethod.Get, AnalyzerUrl, _ => Json(HttpStatusCode.OK, Deployed(n => n["status"] = "creating")));
        var deployer = new RestApiContentUnderstandingAnalyzerDeployer(new HttpClient(service), new FakeCredential(),
            NullLogger<RestApiContentUnderstandingAnalyzerDeployer>.Instance,
            () => ContentUnderstandingAnalyzerSet.Parse([new("sprk-test-v1.json", Definition)]),
            TimeSpan.Zero, TimeSpan.Zero, (_, _) => Task.Delay(5));

        var outcome = await deployer.SetUpAsync(Endpoint, Account, CancellationToken.None);

        outcome.Should().BeOfType<ContentUnderstandingSetupOutcome.Failed>()
            .Which.Diagnostic.Should().Contain("still 'creating'").And.Contain("Nothing was written");
        service.Log.Should().OnlyContain(r => r.Method == "GET");
    }

    [Theory]
    [InlineData("deleting")]
    [InlineData(null)]
    public async Task NotReady_IsNeverUnchanged(string? status)
    {
        var service = new FakeContentUnderstanding();
        service.On(HttpMethod.Get, AnalyzerUrl, _ => Json(HttpStatusCode.OK, Deployed(n =>
        {
            if (status is null) n.Remove("status");
            else n["status"] = status;
        })));

        var outcome = await Build(service).SetUpAsync(Endpoint, Account, CancellationToken.None);

        outcome.Should().BeOfType<ContentUnderstandingSetupOutcome.Failed>()
            .Which.Diagnostic.Should().Contain("not 'ready'").And.Contain("Nothing was written");
        service.Log.Should().OnlyContain(r => r.Method == "GET");
    }

    [Fact]
    public async Task CreatedButVerifiedFailed_ReportsFailed()
    {
        var service = new FakeContentUnderstanding();
        service.On(HttpMethod.Get, AnalyzerUrl, _ => service.Created
            ? Json(HttpStatusCode.OK, Deployed(n => n["status"] = "failed"))
            : Json(HttpStatusCode.NotFound, "{}"));
        service.On(HttpMethod.Patch, DefaultsUrl, _ => Json(HttpStatusCode.OK, "{}"));
        service.On(HttpMethod.Put, AnalyzerUrl, _ =>
        {
            service.Created = true;
            return Json(HttpStatusCode.Created, "{}");
        });

        var outcome = await Build(service).SetUpAsync(Endpoint, Account, CancellationToken.None);

        outcome.Should().BeOfType<ContentUnderstandingSetupOutcome.Failed>()
            .Which.Diagnostic.Should().Contain("status 'failed', not 'ready'");
    }

    // ---------- review finding G: the token goes only to the stamp's own account ----------

    [Theory]
    [InlineData("https://sprk-other-prod-cu.services.ai.azure.com/")]
    [InlineData("https://sprk-acme-prod-cu.evil.example.com/")]
    [InlineData("https://evil.example.com/sprk-acme-prod-cu.services.ai.azure.com")]
    [InlineData("http://sprk-acme-prod-cu.services.ai.azure.com/")]
    [InlineData("not a url")]
    public async Task AnEndpointOffTheStampsAccount_IsRefused_BeforeAnyTokenOrRequest(string endpoint)
    {
        var service = new FakeContentUnderstanding();
        var credential = new FakeCredential();

        var outcome = await Build(service, credential).SetUpAsync(endpoint, Account, CancellationToken.None);

        outcome.Should().BeOfType<ContentUnderstandingSetupOutcome.Refused>();
        service.Log.Should().BeEmpty();
        credential.Scopes.Should().BeEmpty("no token is requested for a refused endpoint");
    }

    [Theory]
    [InlineData("https://SPRK-ACME-PROD-CU.cognitiveservices.azure.com/")]
    [InlineData("https://sprk-acme-prod-cu.services.ai.azure.com")]
    public async Task TheStampsAccountHost_IsAccepted_EitherDomain_AnyCase(string endpoint)
    {
        var service = new FakeContentUnderstanding();
        var host = new Uri(endpoint).GetLeftPart(UriPartial.Authority);
        service.On(HttpMethod.Get, $"{host}/contentunderstanding/analyzers/{AnalyzerId}?api-version=2025-11-01", _ => Json(HttpStatusCode.OK, Deployed()));
        service.On(HttpMethod.Patch, $"{host}/contentunderstanding/defaults?api-version=2025-11-01", _ => Json(HttpStatusCode.OK, "{}"));

        var outcome = await Build(service).SetUpAsync(endpoint, Account, CancellationToken.None);

        outcome.Should().BeOfType<ContentUnderstandingSetupOutcome.Success>();
    }

    // ---------- role propagation (review finding C: the setup can run right after the role assignment) ----------

    [Fact]
    public async Task FirstCallForbidden_IsWaitedOut_ThenProceeds()
    {
        var service = new FakeContentUnderstanding();
        var gets = 0;
        service.On(HttpMethod.Get, AnalyzerUrl, _ => ++gets <= 2 ? Json(HttpStatusCode.Forbidden, "{}") : Json(HttpStatusCode.OK, Deployed()));
        service.On(HttpMethod.Patch, DefaultsUrl, _ => Json(HttpStatusCode.OK, "{}"));

        var outcome = await Build(service).SetUpAsync(Endpoint, Account, CancellationToken.None);

        outcome.Should().BeOfType<ContentUnderstandingSetupOutcome.Success>();
        gets.Should().Be(3);
    }

    [Fact]
    public async Task ForbiddenThatPersists_FailsAfterABoundedWait()
    {
        var service = new FakeContentUnderstanding();
        service.On(HttpMethod.Get, AnalyzerUrl, _ => Json(HttpStatusCode.Forbidden, "{\"error\":{\"code\":\"PermissionDenied\"}}"));

        var outcome = await Build(service).SetUpAsync(Endpoint, Account, CancellationToken.None);

        outcome.Should().BeOfType<ContentUnderstandingSetupOutcome.Failed>().Which.Diagnostic.Should().Contain("403");
        service.Log.Should().HaveCount(RestApiContentUnderstandingAnalyzerDeployer.MaxAuthorizationAttempts);
    }

    // ---------- the embedded set ----------

    [Fact]
    public void EmbeddedSet_IsTheV2AndV2pAnalyzers_ByteForByteTheRepositoryFiles()
    {
        var set = ContentUnderstandingAnalyzerSet.Embedded;

        set.Select(a => (a.AnalyzerId, a.ApiVersion)).Should().Equal(
            ("sprk_invoice_v2", "2025-11-01"),
            ("sprk_invoice_v2p", "2026-06-01-preview"));
        foreach (var analyzer in set)
        {
            var onDisk = File.ReadAllText(Path.Combine(RepoRoot(), "infrastructure", "content-understanding", analyzer.FileName));
            analyzer.Json.Should().Be(onDisk.TrimStart('﻿'), $"{analyzer.FileName} is linked, never copied");
        }
    }

    [Theory]
    [InlineData("prebuilt-invoice", "prebuilt namespace")]
    [InlineData("sprk-invoice", "invalid")]
    public void Parse_RefusesAnIdTheScriptRefuses(string id, string reason)
    {
        var act = () => ContentUnderstandingAnalyzerSet.Parse([new("x.json", $"{{\"analyzerId\":\"{id}\"}}")]);

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{reason}*");
    }

    [Fact]
    public void Parse_RefusesTwoFilesWithOneId()
    {
        var act = () => ContentUnderstandingAnalyzerSet.Parse(
            [new("a.json", "{\"analyzerId\":\"sprk_a\"}"), new("b.json", "{\"analyzerId\":\"sprk_a\"}")]);

        act.Should().Throw<InvalidOperationException>().WithMessage("*sprk_a*");
    }

    // ---------- helpers ----------

    private static RestApiContentUnderstandingAnalyzerDeployer Build(FakeContentUnderstanding service, FakeCredential? credential = null)
        => new(new HttpClient(service), credential ?? new FakeCredential(),
            NullLogger<RestApiContentUnderstandingAnalyzerDeployer>.Instance,
            () => ContentUnderstandingAnalyzerSet.Parse([new("sprk-test-v1.json", Definition)]),
            TimeSpan.Zero, TimeSpan.FromMinutes(1), (_, _) => Task.CompletedTask);

    private static HttpResponseMessage Json(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var gitMarker = Path.Combine(dir.FullName, ".git");
            if (Directory.Exists(gitMarker) || File.Exists(gitMarker)) return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException($"Could not locate the repo root walking up from '{AppContext.BaseDirectory}'.");
    }

    private sealed record Sent(string Method, string Url, string? Authorization, string? ContentType, string? Body);

    /// <summary>The Content Understanding data plane: routes by method + URL, records every request.</summary>
    private sealed class FakeContentUnderstanding : HttpMessageHandler
    {
        private readonly List<(HttpMethod Method, string Url, Func<HttpRequestMessage, HttpResponseMessage> Respond)> _routes = [];

        public List<Sent> Log { get; } = [];
        public bool Created { get; set; }

        public void On(HttpMethod method, string url, Func<HttpRequestMessage, HttpResponseMessage> respond) => _routes.Add((method, url, respond));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Log.Add(new Sent(request.Method.Method, url, request.Headers.Authorization?.ToString(),
                request.Content?.Headers.ContentType?.MediaType, body));
            var route = _routes.FirstOrDefault(r => r.Method == request.Method && r.Url == url);
            return route.Respond is null
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent($"no route for {request.Method} {url}") }
                : route.Respond(request);
        }
    }

    private sealed class FakeCredential : TokenCredential
    {
        public List<string> Scopes { get; } = [];

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            Scopes.AddRange(requestContext.Scopes);
            return new AccessToken("cu-test-token", DateTimeOffset.UtcNow.AddHours(1));
        }

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new(GetToken(requestContext, cancellationToken));
    }
}
