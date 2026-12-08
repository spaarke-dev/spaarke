// -----------------------------------------------------------------------------
// RestApiContentUnderstandingAnalyzerDeployer.cs
//
// Production IContentUnderstandingAnalyzerDeployer (eBilling, closes #1915 / ebilling-r1 DEF-001): the C# port of
// scripts/content-understanding/Deploy-Analyzers.ps1 for H4b (which runs it before writing Ebilling__Enabled), over the
// Content Understanding data-plane REST API with an Entra token for https://cognitiveservices.azure.com/.default from the
// shared UAMI-pinned TokenCredential (the L2 identity). No pwsh, no az, no key: the account has local auth disabled, and
// customer.bicep grants the L2 identity "Cognitive Services Content Understanding Contributor" (defaults/write +
// analyzers/write) on it.
//
// ORDER (nothing is written before every analyzer has been read):
//   0. The endpoint must be https on the stamp's own account host (sprk-{customerId}-{env}-cu.cognitiveservices.azure.com
//      or .services.ai.azure.com); any other endpoint is Refused before a token is requested.
//   1. GET every embedded analyzer at its file's api-version. 404 = create; 200 = read its `status`: `creating` is
//      re-read until it settles (bounded by the operation timeout); `ready` is compared; `failed` that equals its file is
//      re-created (PUT allowReplace=true — the same definition, never a different one); any other status fails the setup.
//      The first GET also waits out role propagation: a fresh Contributor assignment can answer 401/403 for minutes.
//   2. Any analyzer that exists and DIFFERS from its file → Differs; nothing written. A changed definition is a new
//      version (new analyzerId + file) — the script's -Replace has no counterpart here.
//   3. PATCH /contentunderstanding/defaults (application/merge-patch+json): the model deployment names the analyzers'
//      `models` resolve through, mapped to customer.bicep's content-understanding.bicep deployments.
//   4. PUT each missing (or failed) analyzer, poll its Operation-Location until Succeeded, and GET it again: it must now
//      be `ready` and equal the file (as Deploy-Analyzers.ps1 verifies).
//
// "EQUAL" is the script's, with one tolerance: the service's own properties (createdAt, lastModifiedAt, status, warnings,
// supportedModels) are dropped from both sides, /config/workflow — which the service resolves from a request value — is
// compared only when the file states it, and any other property the service returns that the file does not state is
// logged (Information) and tolerated, so a property the service starts returning cannot trap a stamp. Every path the
// file states, every element of an array the file states, and everything under /fieldSchema stay strict.
//
// The token goes only to the endpoint's host: an Operation-Location on another host is refused, never followed.
// 429 / 503 are retried (4 attempts, 2 s × attempt), like the script.
// -----------------------------------------------------------------------------

using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Azure.Core;

namespace Sprk.Provisioning.ControlPlane.Handlers.AiSeedChain;

/// <inheritdoc cref="IContentUnderstandingAnalyzerDeployer"/>
public sealed class RestApiContentUnderstandingAnalyzerDeployer : IContentUnderstandingAnalyzerDeployer
{
    /// <summary>The api-version of the defaults PATCH (the GA version the v2 analyzer is built for).</summary>
    public const string DefaultsApiVersion = "2025-11-01";

    /// <summary>
    /// The defaults PATCH body: the model names the analyzers use (their <c>models.completion</c> /
    /// <c>models.embedding</c>) and the prebuilt-analyzer slots, each mapped to the deployment of the same name that
    /// infrastructure/bicep/modules/content-understanding.bicep creates on the account.
    /// </summary>
    internal const string DefaultsBody =
        "{\"modelDeployments\":{" +
        "\"gpt-5.2\":\"gpt-5.2\"," +
        "\"text-embedding-3-large\":\"text-embedding-3-large\"," +
        "\"prebuilt-analyzer-completion\":\"gpt-5.2\"," +
        "\"prebuilt-analyzer-embedding\":\"text-embedding-3-large\"}}";

    private static readonly string[] Scope = ["https://cognitiveservices.azure.com/.default"];
    private static readonly HashSet<string> ServerAddedProperties = new(StringComparer.Ordinal)
    {
        "createdAt", "lastModifiedAt", "status", "warnings", "supportedModels",
    };
    private static readonly HashSet<string> ServerResolvedPaths = new(StringComparer.Ordinal) { "/config/workflow" };
    private const string StrictSubtree = "/fieldSchema";
    private const int MaxAttempts = 4;

    /// <summary>Role-propagation wait on the first call: up to this many 401/403 answers, 15 s × n apart (~2.5 min).</summary>
    internal const int MaxAuthorizationAttempts = 5;
    private static readonly TimeSpan AuthorizationRetryStep = TimeSpan.FromSeconds(15);

    private readonly HttpClient _httpClient;
    private readonly TokenCredential _credential;
    private readonly ILogger<RestApiContentUnderstandingAnalyzerDeployer> _logger;
    private readonly Func<IReadOnlyList<ContentUnderstandingAnalyzerDefinition>> _analyzers;
    private readonly TimeSpan _pollInterval;
    private readonly TimeSpan _operationTimeout;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    /// <summary>Production constructor: the shared UAMI-pinned <see cref="TokenCredential"/> and the embedded analyzer set.</summary>
    public RestApiContentUnderstandingAnalyzerDeployer(
        HttpClient httpClient,
        TokenCredential credential,
        ILogger<RestApiContentUnderstandingAnalyzerDeployer> logger)
        : this(httpClient, credential, logger, () => ContentUnderstandingAnalyzerSet.Embedded,
              TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(5), Task.Delay)
    {
    }

    /// <summary>Test seam: the analyzer set, the poll interval and timeout, and the delay.</summary>
    internal RestApiContentUnderstandingAnalyzerDeployer(
        HttpClient httpClient,
        TokenCredential credential,
        ILogger<RestApiContentUnderstandingAnalyzerDeployer> logger,
        Func<IReadOnlyList<ContentUnderstandingAnalyzerDefinition>> analyzers,
        TimeSpan pollInterval,
        TimeSpan operationTimeout,
        Func<TimeSpan, CancellationToken, Task> delay)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(analyzers);
        ArgumentNullException.ThrowIfNull(delay);
        _httpClient = httpClient;
        _credential = credential;
        _logger = logger;
        _analyzers = analyzers;
        _pollInterval = pollInterval;
        _operationTimeout = operationTimeout;
        _delay = delay;
    }

    /// <inheritdoc/>
    public async Task<ContentUnderstandingSetupOutcome> SetUpAsync(string endpoint, string expectedAccountName, CancellationToken cancellationToken)
    {
        // (0) The token goes only to the stamp's own account: refuse anything else before a token exists.
        if (!Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out var endpointUri) || endpointUri.Scheme != Uri.UriSchemeHttps)
        {
            return new ContentUnderstandingSetupOutcome.Refused($"Content Understanding endpoint '{endpoint}' is not an absolute https URL. No request was sent.");
        }
        if (!ContentUnderstandingAccount.IsAccountHost(endpointUri.Host, expectedAccountName))
        {
            return new ContentUnderstandingSetupOutcome.Refused(
                $"Content Understanding endpoint host '{endpointUri.Host}' is not the stamp's account " +
                $"('{expectedAccountName}.cognitiveservices.azure.com' or '{expectedAccountName}.services.ai.azure.com'). " +
                "No token was requested and no request was sent.");
        }
        var baseUrl = endpointUri.GetLeftPart(UriPartial.Path).TrimEnd('/');

        IReadOnlyList<ContentUnderstandingAnalyzerDefinition> analyzers;
        try
        {
            analyzers = _analyzers();
        }
        catch (InvalidOperationException ex)
        {
            return new ContentUnderstandingSetupOutcome.Failed($"Analyzer definitions could not be read: {ex.Message} Nothing was written.");
        }

        var token = (await _credential.GetTokenAsync(new TokenRequestContext(Scope), cancellationToken).ConfigureAwait(false)).Token;

        // (1) Plan pass — read everything before writing anything.
        var toCreate = new List<(ContentUnderstandingAnalyzerDefinition Analyzer, bool Replace)>();
        var unchanged = new List<string>();
        var differing = new List<string>();
        var first = true;
        foreach (var analyzer in analyzers)
        {
            var read = await ReadSettledAsync(endpointUri, baseUrl, token, analyzer, waitForAuthorization: first, cancellationToken).ConfigureAwait(false);
            first = false;
            if (read.NotFound)
            {
                toCreate.Add((analyzer, false));
                continue;
            }
            if (read.Failure is not null)
            {
                return new ContentUnderstandingSetupOutcome.Failed($"{read.Failure} Nothing was written.");
            }
            var diffs = Compare(analyzer, read.Body!);
            if (diffs.Count > 0)
            {
                differing.Add($"'{analyzer.AnalyzerId}' ({diffs.Count} propert{(diffs.Count == 1 ? "y" : "ies")}: {string.Join("; ", diffs.Take(5))})");
                continue;
            }
            switch (read.Status)
            {
                case ReadyStatus:
                    unchanged.Add(analyzer.AnalyzerId);
                    break;
                case FailedStatus:
                    // The service holds the file's definition but never built it: build it again (same definition).
                    _logger.LogInformation(
                        "Content Understanding analyzer {AnalyzerId} is in status 'failed' and equals its file — re-creating it",
                        analyzer.AnalyzerId);
                    toCreate.Add((analyzer, true));
                    break;
                default:
                    return new ContentUnderstandingSetupOutcome.Failed(
                        $"Analyzer '{analyzer.AnalyzerId}' is in status '{read.Status ?? "(none)"}', not 'ready'. Nothing was written; " +
                        "resume once the service reports it ready (or failed, which the setup re-creates).");
            }
        }

        // (2) A differing analyzer refuses the whole setup.
        if (differing.Count > 0)
        {
            return new ContentUnderstandingSetupOutcome.Differs(Truncate(
                $"Deployed analyzer(s) differ from the definition file: {string.Join(" | ", differing)}. Nothing was written. " +
                "A changed definition is a new version (new analyzerId + file); to correct the same id on purpose, run " +
                "scripts/content-understanding/Deploy-Analyzers.ps1 -Replace, then resume.", 900));
        }

        // (3) Model defaults (merge-patch: idempotent).
        using (var patch = await SendAsync(endpointUri, token, HttpMethod.Patch,
                   $"{baseUrl}/contentunderstanding/defaults?api-version={DefaultsApiVersion}",
                   DefaultsBody, "application/merge-patch+json", cancellationToken).ConfigureAwait(false))
        {
            if (!patch.IsSuccessStatusCode)
            {
                var body = await patch.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                return new ContentUnderstandingSetupOutcome.Failed(
                    $"PATCH defaults returned HTTP {(int)patch.StatusCode}: {Truncate(body, 300)} No analyzer was created.");
            }
        }

        // (4) Create the missing analyzers (and re-create the failed ones).
        var created = new List<string>();
        foreach (var (analyzer, replace) in toCreate)
        {
            var failure = await CreateAsync(endpointUri, baseUrl, token, analyzer, replace, cancellationToken).ConfigureAwait(false);
            if (failure is not null)
            {
                var done = created.Count == 0 ? "none" : string.Join(", ", created);
                return new ContentUnderstandingSetupOutcome.Failed($"{failure} Created before the failure: {done}; resume to continue.");
            }
            created.Add(analyzer.AnalyzerId);
        }

        var summary = $"Content Understanding {endpointUri.Host}: defaults set; created [{string.Join(", ", created)}]; unchanged [{string.Join(", ", unchanged)}]";
        _logger.LogInformation("Content Understanding setup: {Summary}", summary);
        return new ContentUnderstandingSetupOutcome.Success(summary);
    }

    private const string ReadyStatus = "ready";
    private const string FailedStatus = "failed";
    private const string CreatingStatus = "creating";

    /// <summary>One GET of an analyzer, re-read while it is <c>creating</c> (bounded by the operation timeout).</summary>
    private sealed record AnalyzerRead(bool NotFound, string? Body, string? Status, string? Failure);

    private async Task<AnalyzerRead> ReadSettledAsync(
        Uri endpointUri, string baseUrl, string token, ContentUnderstandingAnalyzerDefinition analyzer, bool waitForAuthorization,
        CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + _operationTimeout;
        for (var read = 0; ; read++)
        {
            if (read > 0)
            {
                await _delay(_pollInterval, cancellationToken).ConfigureAwait(false);
            }
            using var response = await SendAsync(endpointUri, token, HttpMethod.Get, AnalyzerUrl(baseUrl, analyzer), null, null,
                cancellationToken, waitForAuthorization && read == 0).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new AnalyzerRead(true, null, null, null);
            }
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return new AnalyzerRead(false, null, null,
                    $"GET analyzer '{analyzer.AnalyzerId}' returned HTTP {(int)response.StatusCode}: {Truncate(body, 300)}");
            }
            var status = ReadStatus(body);
            if (!string.Equals(status, CreatingStatus, StringComparison.OrdinalIgnoreCase))
            {
                return new AnalyzerRead(false, body, status?.ToLowerInvariant(), null);
            }
            if (DateTimeOffset.UtcNow > deadline)
            {
                return new AnalyzerRead(false, null, null,
                    $"Analyzer '{analyzer.AnalyzerId}' is still 'creating' after {_operationTimeout.TotalMinutes:0.#} min.");
            }
        }
    }

    private async Task<string?> CreateAsync(
        Uri endpointUri, string baseUrl, string token, ContentUnderstandingAnalyzerDefinition analyzer, bool replace,
        CancellationToken cancellationToken)
    {
        var url = AnalyzerUrl(baseUrl, analyzer);
        var putUrl = replace ? $"{url}&allowReplace=true" : url;
        string? operationLocation;
        using (var put = await SendAsync(endpointUri, token, HttpMethod.Put, putUrl, DesiredBody(analyzer.Json), "application/json", cancellationToken).ConfigureAwait(false))
        {
            if (put.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Created or HttpStatusCode.Accepted))
            {
                var body = await put.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                return $"PUT analyzer '{analyzer.AnalyzerId}' returned HTTP {(int)put.StatusCode}: {Truncate(body, 300)}";
            }
            operationLocation = put.Headers.TryGetValues("Operation-Location", out var values) ? values.FirstOrDefault() : null;
        }

        if (!string.IsNullOrWhiteSpace(operationLocation))
        {
            var deadline = DateTimeOffset.UtcNow + _operationTimeout;
            var status = "Running";
            var detail = string.Empty;
            while (status is "Running" or "NotStarted")
            {
                if (DateTimeOffset.UtcNow > deadline)
                {
                    status = "TimedOut";
                    break;
                }
                await _delay(_pollInterval, cancellationToken).ConfigureAwait(false);
                using var poll = await SendAsync(endpointUri, token, HttpMethod.Get, operationLocation, null, null, cancellationToken).ConfigureAwait(false);
                detail = await poll.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                if (poll.StatusCode != HttpStatusCode.OK)
                {
                    status = $"PollHttp{(int)poll.StatusCode}";
                    break;
                }
                status = ReadStatus(detail) ?? "Unknown";
            }
            if (status != "Succeeded")
            {
                return $"Creating analyzer '{analyzer.AnalyzerId}' did not succeed (operation {status}): {Truncate(detail, 300)}";
            }
        }

        // Post-write verification: the deployed analyzer must now be ready and equal the file.
        var verify = await ReadSettledAsync(endpointUri, baseUrl, token, analyzer, waitForAuthorization: false, cancellationToken).ConfigureAwait(false);
        if (verify.NotFound)
        {
            return $"Verifying analyzer '{analyzer.AnalyzerId}' returned HTTP 404 after the create.";
        }
        if (verify.Failure is not null)
        {
            return verify.Failure.Replace("GET analyzer", "Verifying analyzer", StringComparison.Ordinal);
        }
        var after = Compare(analyzer, verify.Body!);
        if (after.Count > 0)
        {
            return $"Analyzer '{analyzer.AnalyzerId}' was created but the service now differs from the file: {string.Join("; ", after.Take(5))}. " +
                   "Add the service-defaulted property to the definition file so the comparison stays exact.";
        }
        return verify.Status == ReadyStatus
            ? null
            : $"Analyzer '{analyzer.AnalyzerId}' was created but is in status '{verify.Status ?? "(none)"}', not 'ready'.";
    }

    /// <summary><see cref="Differences"/>, logging the tolerated service-only paths at Information.</summary>
    private IReadOnlyList<string> Compare(ContentUnderstandingAnalyzerDefinition analyzer, string deployedJson)
    {
        var tolerated = new List<string>();
        var diffs = Differences(analyzer.Json, deployedJson, tolerated);
        if (tolerated.Count > 0)
        {
            _logger.LogInformation(
                "Content Understanding analyzer {AnalyzerId}: the service returns properties its file does not state (tolerated): {Paths}",
                analyzer.AnalyzerId, string.Join(", ", tolerated));
        }
        return diffs;
    }

    private async Task<HttpResponseMessage> SendAsync(
        Uri endpointUri, string token, HttpMethod method, string url, string? body, string? contentType, CancellationToken cancellationToken,
        bool waitForAuthorization = false)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var target)
            || !string.Equals(target.Host, endpointUri.Host, StringComparison.OrdinalIgnoreCase)
            || target.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException($"Refusing to send the access token to '{url}' (expected https://{endpointUri.Host}).");
        }
        var authorizationAttempt = 0;
        for (var attempt = 1; ; attempt++)
        {
            var request = new HttpRequestMessage(method, target);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (body is not null)
            {
                request.Content = new StringContent(body, Encoding.UTF8);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType ?? "application/json");
            }
            var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            request.Dispose();
            if ((response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable) && attempt < MaxAttempts)
            {
                response.Dispose();
                await _delay(TimeSpan.FromSeconds(2 * attempt), cancellationToken).ConfigureAwait(false);
                continue;
            }
            // A Contributor assignment made by this stamp's deploy can take minutes to apply: on the first call only,
            // 401/403 is waited out (bounded) before it is reported.
            if (waitForAuthorization
                && response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                && ++authorizationAttempt < MaxAuthorizationAttempts)
            {
                response.Dispose();
                _logger.LogInformation(
                    "Content Understanding answered HTTP {Status} — waiting for the L2 identity's role to apply (attempt {Attempt} of {Max})",
                    (int)response.StatusCode, authorizationAttempt, MaxAuthorizationAttempts);
                await _delay(AuthorizationRetryStep * authorizationAttempt, cancellationToken).ConfigureAwait(false);
                continue;
            }
            return response;
        }
    }

    private static string AnalyzerUrl(string baseUrl, ContentUnderstandingAnalyzerDefinition analyzer)
        => $"{baseUrl}/contentunderstanding/analyzers/{Uri.EscapeDataString(analyzer.AnalyzerId)}?api-version={Uri.EscapeDataString(analyzer.ApiVersion)}";

    /// <summary>The PUT body: the file without the service's own top-level properties.</summary>
    internal static string DesiredBody(string json)
    {
        using var doc = JsonDocument.Parse(json);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (ServerAddedProperties.Contains(property.Name)) continue;
                property.WriteTo(writer);
            }
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// Deploy-Analyzers.ps1's comparison: flattened paths, server properties dropped, /config/workflow resolved by the
    /// service. A path only the SERVICE has is tolerated (added to <paramref name="tolerated"/>, not a difference) unless it
    /// is under /fieldSchema or is an element of an array the file states.
    /// </summary>
    internal static IReadOnlyList<string> Differences(string desiredJson, string deployedJson, ICollection<string>? tolerated = null)
    {
        var want = Flatten(desiredJson);
        Dictionary<string, string> have;
        try
        {
            have = Flatten(deployedJson);
        }
        catch (JsonException)
        {
            return ["the service returned a body that is not JSON"];
        }
        var diffs = new List<string>();
        foreach (var path in want.Keys.Concat(have.Keys).Distinct().OrderBy(p => p, StringComparer.Ordinal))
        {
            var inWant = want.TryGetValue(path, out var a);
            var inHave = have.TryGetValue(path, out var b);
            if (inWant && !inHave) diffs.Add($"{path}: in file, missing on service");
            else if (inHave && !inWant)
            {
                if (ServerResolvedPaths.Contains(path)) continue;
                if (IsStrictServiceOnlyPath(path, want)) diffs.Add($"{path}: on service, not in file");
                else tolerated?.Add(path);
            }
            else if (!string.Equals(a, b, StringComparison.Ordinal)) diffs.Add($"{path}: file='{Truncate(a!, 60)}' service='{Truncate(b!, 60)}'");
        }
        return diffs;
    }

    /// <summary>A service-only path that still counts: under /fieldSchema, or an element of an array the file states.</summary>
    private static bool IsStrictServiceOnlyPath(string path, Dictionary<string, string> want)
    {
        if (path == StrictSubtree
            || path.StartsWith(StrictSubtree + "/", StringComparison.Ordinal)
            || path.StartsWith(StrictSubtree + "[", StringComparison.Ordinal))
        {
            return true;
        }
        for (var i = path.IndexOf('['); i >= 0; i = path.IndexOf('[', i + 1))
        {
            var arrayPrefix = path[..(i + 1)];
            if (want.Keys.Any(k => k.StartsWith(arrayPrefix, StringComparison.Ordinal))) return true;
        }
        return false;
    }

    private static Dictionary<string, string> Flatten(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (ServerAddedProperties.Contains(property.Name)) continue;
                Flatten(property.Value, "/" + property.Name, map);
            }
        }
        else
        {
            Flatten(doc.RootElement, string.Empty, map);
        }
        return map;
    }

    private static void Flatten(JsonElement node, string path, Dictionary<string, string> map)
    {
        switch (node.ValueKind)
        {
            case JsonValueKind.Object:
                var any = false;
                foreach (var property in node.EnumerateObject())
                {
                    any = true;
                    Flatten(property.Value, $"{path}/{property.Name}", map);
                }
                if (!any) map[path] = "{}";
                break;
            case JsonValueKind.Array:
                var i = 0;
                foreach (var item in node.EnumerateArray())
                {
                    Flatten(item, $"{path}[{i}]", map);
                    i++;
                }
                if (i == 0) map[path] = "[]";
                break;
            case JsonValueKind.Null:
                map[path] = "<null>";
                break;
            case JsonValueKind.True:
                map[path] = "true";
                break;
            case JsonValueKind.False:
                map[path] = "false";
                break;
            case JsonValueKind.Number:
                map[path] = node.TryGetInt64(out var l)
                    ? l.ToString(CultureInfo.InvariantCulture)
                    : node.GetDouble().ToString("R", CultureInfo.InvariantCulture);
                break;
            default:
                map[path] = node.GetString() ?? string.Empty;
                break;
        }
    }

    private static string? ReadStatus(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String
                ? s.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
