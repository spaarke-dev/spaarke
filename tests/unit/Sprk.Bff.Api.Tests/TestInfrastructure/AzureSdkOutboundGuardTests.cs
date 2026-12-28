// CONTROLS for Layer 3 of the test outbound-network guard (AzureSdkOutboundGuard.cs), GitHub #2460.
//
// Same rules and the same placement reasoning as TestOutboundNetworkGuardTests.cs: a guard carries a
// NEGATIVE control (it fires on a seeded violation) and a POSITIVE control (it does not fire on the
// sanctioned shape, a loopback double). These are controls over test infrastructure, so they sit
// beside the guard rather than under a KEEP path.
//
// The clients below are built exactly as product code builds them (SearchClientFactory,
// OpenAiClient, AiModule): `new`, a key credential, no Transport override. That is the point — the
// guard must reach the SDK's own shared transport, which no fixture or DI hook can.

using System.ClientModel;
using System.ClientModel.Primitives;
using Azure;
using Azure.AI.OpenAI;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Search.Documents;
using FluentAssertions;
using OpenAI.Chat;
using WireMockRequest = WireMock.RequestBuilders.Request;
using WireMockResponse = WireMock.ResponseBuilders.Response;
using WireMock.Server;
using Xunit;

namespace Sprk.Bff.Api.Tests.TestInfrastructure;

public sealed class AzureSdkOutboundGuardTests
{
    // ── NEGATIVE CONTROL · Azure AI Search, key credential ───────────────────────────────────────
    // The #4165 shape: SearchClient + AzureKeyCredential against the fixture host that resolves to a
    // live third-party service. Must be refused before a connection opens, with a 403 the caller's
    // existing `catch (RequestFailedException)` handles, and on the FIRST attempt (a retried refusal
    // would cost ~5 s of back-off per call, slower than the real 403 it replaces).
    [Fact]
    public async Task SearchAsync_KeyCredentialClientToNonLoopbackHost_IsRefusedOnFirstAttemptWith403()
    {
        var attempts = new AttemptCounter();
        var options = new SearchClientOptions();
        options.AddPolicy(attempts, HttpPipelinePosition.PerRetry);
        var client = new SearchClient(
            new Uri("https://test.search.windows.net"), "records", new AzureKeyCredential("fake-test-key"), options);

        var act = () => client.SearchAsync<object>("Acme v. Globex subject line");

        var refused = (await act.Should().ThrowAsync<AzureSdkOutboundBlockedException>(
            "a test must not send its data to test.search.windows.net, a live service someone else owns"))
            .Which;

        refused.Status.Should().Be(403, "callers must take the branch they take for a rejected call");
        refused.ErrorCode.Should().Be(AzureSdkOutboundGuard.BlockedErrorCode);
        refused.RequestUri.Host.Should().Be("test.search.windows.net");
        attempts.Count.Should().Be(1, "a non-zero status is not retried, so the refusal costs one attempt");
    }

    // ── NEGATIVE CONTROL · Azure OpenAI, API key ─────────────────────────────────────────────────
    // The other pipeline family: Azure.AI.OpenAI runs on System.ClientModel, whose callers catch
    // ClientResultException. The refusal must be one of those too, and must not be retried either.
    [Fact]
    public async Task CompleteChatAsync_ApiKeyClientToNonLoopbackHost_IsRefusedOnFirstAttemptWith403()
    {
        var attempts = new ClientModelAttemptCounter();
        var options = new AzureOpenAIClientOptions();
        options.AddPolicy(attempts, PipelinePosition.PerTry);
        var chat = new AzureOpenAIClient(new Uri("https://test.openai.azure.com"), new ApiKeyCredential("fake-test-key"), options)
            .GetChatClient("gpt-test");

        var act = () => chat.CompleteChatAsync([new UserChatMessage("test body text")]);

        var refused = (await act.Should().ThrowAsync<ClientResultException>(
            "OpenAI-pipeline callers catch ClientResultException, so the refusal must be one")).Which;

        refused.Should().BeOfType<AzureSdkOutboundBlockedClientException>();
        refused.Status.Should().Be(403);
        attempts.Count.Should().Be(1, "a non-zero status is not retried, so the refusal costs one attempt");
    }

    // ── POSITIVE CONTROL · loopback double ───────────────────────────────────────────────────────
    // The sanctioned shape: a key-credential SDK client (api-key header, azsdk-net User-Agent — both
    // of the markers the guard keys on) pointed at a WireMock.Net server on loopback must reach it and
    // get its answer, as GetStructuredCompletionAsyncTests relies on. A guard that blocked this would
    // break every legitimately doubled path and would rightly be deleted. (OpenAI rather than Search
    // because SearchClient refuses a non-https endpoint, and WireMock serves http.)
    [Fact]
    public async Task CompleteChatAsync_ApiKeyClientToLoopbackDouble_ReachesTheDouble()
    {
        using var server = WireMockServer.Start();
        server.Given(WireMockRequest.Create().UsingPost())
              .RespondWith(WireMockResponse.Create()
                  .WithStatusCode(200)
                  .WithHeader("Content-Type", "application/json")
                  .WithBody("""
                      {"id":"c1","object":"chat.completion","created":0,"model":"gpt-test",
                       "choices":[{"index":0,"message":{"role":"assistant","content":"from the double"},"finish_reason":"stop"}]}
                      """));
        var chat = new AzureOpenAIClient(new Uri(server.Urls[0]), new ApiKeyCredential("fake-test-key"))
            .GetChatClient("gpt-test");

        var completion = await chat.CompleteChatAsync([new UserChatMessage("hello")]);

        completion.Value.Content[0].Text.Should().Be("from the double");
        server.LogEntries.Should().ContainSingle("the request must have reached the loopback double");
    }

    // ── POSITIVE CONTROL · scope ─────────────────────────────────────────────────────────────────
    // Layer 3 is scoped to Azure SDK requests. A plain HttpClient request (MSAL, Graph, Dataverse, any
    // other non-SDK client) is not this layer's business and must pass through untouched.
    [Theory]
    [InlineData("https://test.search.windows.net/indexes", "api-key", "azsdk-net-Search.Documents/12.0.0 (.NET 10.0; Microsoft Windows)", true)]
    [InlineData("https://test.openai.azure.com/openai", "api-key", null, true)]
    [InlineData("https://test.cognitiveservices.azure.com/x", "Ocp-Apim-Subscription-Key", null, true)]
    [InlineData("https://test.vault.azure.net/secrets", null, "azsdk-net-Security.KeyVault.Secrets/4.6.0 (.NET 10.0)", true)]
    [InlineData("https://login.microsoftonline.com/common", null, "MSAL.NetCore/4.0", false)]
    [InlineData("https://graph.microsoft.com/v1.0/me", null, null, false)]
    [InlineData("http://localhost:5000/indexes", "api-key", "azsdk-net-Search.Documents/12.0.0", false)]
    [InlineData("http://127.0.0.1:5000/openai", "api-key", null, false)]
    public void ShouldBlock_ByDestinationAndSdkMarkers_ReturnsExpectedDecision(
        string uri, string? keyHeader, string? userAgent, bool expected)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, uri);
        if (keyHeader is not null)
        {
            request.Headers.TryAddWithoutValidation(keyHeader, "fake");
        }

        if (userAgent is not null)
        {
            request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        }

        AzureSdkOutboundGuard.ShouldBlock(request).Should().Be(expected);
    }

    private sealed class AttemptCounter : HttpPipelineSynchronousPolicy
    {
        private int _count;

        public int Count => _count;

        public override void OnSendingRequest(HttpMessage message) => Interlocked.Increment(ref _count);
    }

    private sealed class ClientModelAttemptCounter : PipelinePolicy
    {
        private int _count;

        public int Count => _count;

        public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
        {
            Interlocked.Increment(ref _count);
            ProcessNext(message, pipeline, currentIndex);
        }

        public override async ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
        {
            Interlocked.Increment(ref _count);
            await ProcessNextAsync(message, pipeline, currentIndex);
        }
    }
}
