// TEST-INFRASTRUCTURE GUARD, LAYER 3 of TestOutboundNetworkGuard.cs: Azure SDK clients that own their
// transport. Read that file's header first; this one only covers the gap it names.
//
// ─────────────────────────────────────────────────────────────────────────────────────────────────
// THE GAP (GitHub #2460 item 1; incident #4165, 2026-12-11)
// ─────────────────────────────────────────────────────────────────────────────────────────────────
// Layer 2 sees only IHttpClientFactory clients. Layer 1 assumed every Azure SDK client must first
// acquire a token, and that the offline credential makes that fail. Two kinds of client never do:
//   - a KEY-credential client. SearchClient + AzureKeyCredential (DocumentIntelligence:AiSearchKey)
//     and AzureOpenAIClient + an API key send an `api-key` header and need no token at all;
//   - a TOKEN client in a fixture whose TokenCredential is the instant stub
//     (TestTokenCredential.UseStubTokenCredential), which hands out a fake token, so the request
//     goes out with it.
// The fake fixture hosts (test.search.windows.net, test-search.search.windows.net,
// test.openai.azure.com) resolve to live Azure services that other people own, so each such call
// was a real HTTPS request. Every Office email save in this assembly sent its test subject and
// body text, as a search query, through RecordNameMatchRung to test.search.windows.net. Most calls
// came back 403 in ~100 ms; on 2026-12-11 one stalled for 98 s in CI until HttpClient's 100 s
// timeout cut it (#4165).
//
// ─────────────────────────────────────────────────────────────────────────────────────────────────
// WHAT THIS FILE DOES
// ─────────────────────────────────────────────────────────────────────────────────────────────────
// The SDK clients are built with `new` inside product code (SearchClientFactory, OpenAiClient,
// AiModule, TextExtractorService) and use the SDK's own shared HttpClient, so neither DI nor an
// IHttpMessageHandlerBuilderFilter can reach their transport, and editing the 50+ fixtures that
// name those hosts would leave the next fixture uncovered. One hook does reach them, process-wide:
// every SocketsHttpHandler runs .NET's DiagnosticsHandler, which writes the "System.Net.Http.Request"
// event to the "HttpHandlerDiagnosticListener" synchronously, BEFORE it opens a connection, and an
// exception thrown by a subscriber propagates out of SendAsync. A [ModuleInitializer] subscribes
// to it once, so it covers every test in this assembly, inside a WebApplicationFactory host or not.
//
// What it refuses: a request to a non-loopback host that is an Azure SDK request, identified by
//   - a key-credential header (`api-key`: Search, Azure OpenAI; `Ocp-Apim-Subscription-Key`:
//     Document Intelligence and other Cognitive Services), or
//   - an Azure SDK User-Agent (`azsdk-net-…`), which Azure.Core and the Azure.AI.OpenAI pipeline set.
// Everything else (MSAL, Graph, Dataverse, any other HttpClient) is left exactly as it was; this
// layer is scoped to the gap, not widened to the whole process.
//
// HOW IT FAILS, and why that shape: a status-403 exception of the calling pipeline's OWN family,
// so callers take the branch they take today, when the real service rejects the call.
//   - Azure.Core clients (Search, Document Intelligence, Key Vault, …) get
//     AzureSdkOutboundBlockedException, a RequestFailedException (RecordSearchService catches that).
//   - System.ClientModel clients (Azure.AI.OpenAI, OpenAI) get AzureSdkOutboundBlockedClientException,
//     a ClientResultException. In Azure.Core 1.60 RequestFailedException does NOT derive from
//     ClientResultException, so one type cannot serve both; CreateRefusal reads which SDK transport
//     is on the stack.
//   - A non-zero status is NOT retried by Azure.Core's RetryPolicy or System.ClientModel's
//     ClientRetryPolicy (they retry transport failures, which report Status 0). A Status-0 or
//     HttpRequestException failure would be retried three times with back-off (~5 s per call),
//     slower than the 403 it replaces. The controls assert exactly one attempt for both families.
//   - 403 because the test host forbids the call; it is also what the real Search service answered.
//     (OpenAI answered 401; the before/after test comparison in the PR for #2460 is the evidence
//     that no test depends on the difference.)
// It returns nothing to the caller and asserts nothing about the request, so, like Layer 2, it is
// not banned antipattern B1: it only refuses to leave the machine.
//
// ESCAPE HATCH: SPAARKE_TESTS_ALLOW_OUTBOUND=1 (the same switch as Layer 2) turns this off for a
// deliberate live run.
//
// CONTROLS: AzureSdkOutboundGuardTests.cs (must fire on a key-credential SearchClient, must not fire
// on loopback).

using System.ClientModel;
using System.ClientModel.Primitives;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Azure;

namespace Sprk.Bff.Api.Tests.TestInfrastructure;

/// <summary>
/// Layer 3 of the test outbound-network guard: refuses Azure SDK requests to non-loopback hosts.
/// See the file header for the gap it closes and why it fails the way it does.
/// </summary>
public static class AzureSdkOutboundGuard
{
    /// <summary>Name of the DiagnosticListener that .NET's HTTP handler writes to.</summary>
    internal const string HttpHandlerListenerName = "HttpHandlerDiagnosticListener";

    /// <summary>The event DiagnosticsHandler writes before it sends, carrying the HttpRequestMessage.</summary>
    internal const string RequestEventName = "System.Net.Http.Request";

    /// <summary>The status the refusal reports. Non-zero, so the SDK retry policies do not retry it.</summary>
    public const int BlockedStatus = 403;

    /// <summary>Error code carried by the refusal, so a failure report names this guard.</summary>
    public const string BlockedErrorCode = "TestOutboundNetworkBlocked";

    private static readonly string[] KeyCredentialHeaders = ["api-key", "Ocp-Apim-Subscription-Key"];

    private const string AzureSdkUserAgentPrefix = "azsdk-net-";

    /// <summary>
    /// True when <paramref name="request"/> is an Azure SDK request to a non-loopback host, i.e. one
    /// this guard refuses.
    /// </summary>
    public static bool ShouldBlock(HttpRequestMessage request)
    {
        if (request.RequestUri is null || request.RequestUri.IsLoopback)
        {
            return false;
        }

        foreach (var header in KeyCredentialHeaders)
        {
            if (request.Headers.Contains(header))
            {
                return true;
            }
        }

        // Raw values, not Headers.UserAgent: the SDKs add the header without validation, and a value the
        // parser rejects would be invisible to the typed collection.
        return request.Headers.TryGetValues("User-Agent", out var userAgents)
            && userAgents.Any(ua => ua.TrimStart().StartsWith(AzureSdkUserAgentPrefix, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Subscribes the guard to every current and future DiagnosticListener of the HTTP handler.</summary>
    internal static void Arm() => DiagnosticListener.AllListeners.Subscribe(new ListenerObserver());

    private sealed class ListenerObserver : IObserver<DiagnosticListener>
    {
        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name == HttpHandlerListenerName)
            {
                listener.Subscribe(new RequestObserver(), static name => name == RequestEventName);
            }
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }
    }

    private sealed class RequestObserver : IObserver<KeyValuePair<string, object?>>
    {
        public void OnNext(KeyValuePair<string, object?> evt)
        {
            if (evt.Key != RequestEventName || TestOutboundNetworkGuard.OutboundExplicitlyAllowed)
            {
                return;
            }

            // The payload is an internal type of System.Net.Http with a public `Request` property.
            if (evt.Value?.GetType().GetProperty("Request")?.GetValue(evt.Value) is not HttpRequestMessage request)
            {
                return;
            }

            if (ShouldBlock(request))
            {
                // Thrown synchronously inside DiagnosticsHandler, before any connection is opened.
                throw CreateRefusal(request.Method, request.RequestUri!);
            }
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }
    }

    /// <summary>
    /// Builds the refusal in the calling pipeline's exception family. The refusal is thrown
    /// synchronously inside the SDK transport's SendAsync call, so the transport's frame is on the
    /// stack: the innermost SDK frame decides (System.ClientModel → ClientResultException; Azure.Core,
    /// or neither, → RequestFailedException).
    /// </summary>
    internal static Exception CreateRefusal(HttpMethod method, Uri requestUri)
    {
        var clientModel = typeof(ClientResultException).Assembly;
        var azureCore = typeof(RequestFailedException).Assembly;

        foreach (var frame in new StackTrace(skipFrames: 1, fNeedFileInfo: false).GetFrames())
        {
            var assembly = frame.GetMethod()?.DeclaringType?.Assembly;
            if (assembly == azureCore)
            {
                break;
            }

            if (assembly == clientModel)
            {
                return new AzureSdkOutboundBlockedClientException(method, requestUri);
            }
        }

        return new AzureSdkOutboundBlockedException(method, requestUri);
    }

    internal static string BuildMessage(HttpMethod method, Uri requestUri) =>
        $"BLOCKED outbound Azure SDK call from a test: {method} {requestUri.GetLeftPart(UriPartial.Path)}. " +
        "Tests in this assembly must not reach the network. The fake hostnames in fixture config " +
        "(test.search.windows.net, test.openai.azure.com, …) resolve to live Azure services that other " +
        "people own, so an escaped call sends test data to them and its latency is unbounded (#4165). " +
        "FIX: double the boundary that makes this call (RemoveAll<T>() + a Mock<T> in the fixture), or " +
        "point the client at a loopback double (WireMock.Net). " +
        $"To run deliberately against live endpoints, set {TestOutboundNetworkGuard.AllowOutboundEnvVar}=1. " +
        "See tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/AzureSdkOutboundGuard.cs.";
}

/// <summary>
/// The refusal an Azure.Core client (Search, Document Intelligence, Key Vault, …) sees: a
/// <see cref="RequestFailedException"/> with Status 403, so callers take their rejected-call branch and
/// Azure.Core's retry policy does not retry it (see the file header). The type name and error code
/// make it greppable in a failure report.
/// </summary>
public sealed class AzureSdkOutboundBlockedException : RequestFailedException
{
    public AzureSdkOutboundBlockedException(HttpMethod method, Uri requestUri)
        : base(
            AzureSdkOutboundGuard.BlockedStatus,
            AzureSdkOutboundGuard.BuildMessage(method, requestUri),
            AzureSdkOutboundGuard.BlockedErrorCode,
            null)
    {
        RequestUri = requestUri;
    }

    /// <summary>The destination that was blocked.</summary>
    public Uri RequestUri { get; }
}

/// <summary>
/// The refusal a System.ClientModel client (Azure.AI.OpenAI, OpenAI) sees: a
/// <see cref="ClientResultException"/>, the type those callers catch. Its status comes from the
/// response it carries, so it carries a response with status 403, no headers and an empty body. That
/// response is never handed to a caller as a result; it only gives the exception the status that
/// stops the retry policy.
/// </summary>
public sealed class AzureSdkOutboundBlockedClientException : ClientResultException
{
    public AzureSdkOutboundBlockedClientException(HttpMethod method, Uri requestUri)
        : base(AzureSdkOutboundGuard.BuildMessage(method, requestUri), new BlockedResponse())
    {
        RequestUri = requestUri;
    }

    /// <summary>The destination that was blocked.</summary>
    public Uri RequestUri { get; }

    private sealed class BlockedResponse : PipelineResponse
    {
        private static readonly BinaryData Empty = BinaryData.FromBytes(Array.Empty<byte>());

        public override int Status => AzureSdkOutboundGuard.BlockedStatus;

        public override string ReasonPhrase => "Forbidden (" + AzureSdkOutboundGuard.BlockedErrorCode + ")";

        public override Stream? ContentStream { get; set; }

        public override BinaryData Content => Empty;

        protected override PipelineResponseHeaders HeadersCore { get; } = new NoHeaders();

        public override BinaryData BufferContent(CancellationToken cancellationToken = default) => Empty;

        public override ValueTask<BinaryData> BufferContentAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Empty);

        public override void Dispose()
        {
        }
    }

    private sealed class NoHeaders : PipelineResponseHeaders
    {
        public override bool TryGetValue(string name, out string? value)
        {
            value = null;
            return false;
        }

        public override bool TryGetValues(string name, out IEnumerable<string>? values)
        {
            values = null;
            return false;
        }

        public override IEnumerator<KeyValuePair<string, string>> GetEnumerator() =>
            Enumerable.Empty<KeyValuePair<string, string>>().GetEnumerator();
    }
}

internal static class AzureSdkOutboundGuardModuleInitializer
{
    /// <summary>Runs once, when this assembly is first touched, before any test or fixture.</summary>
    [ModuleInitializer]
    internal static void Initialize() => AzureSdkOutboundGuard.Arm();
}
