// -----------------------------------------------------------------------------
// RestApiContentUnderstandingAnalyzerDeployer.cs
//
// Production IContentUnderstandingAnalyzerDeployer (eBilling, closes #1915 / ebilling-r1 DEF-001): the C# port of
// scripts/content-understanding/Deploy-Analyzers.ps1 for H12a, over the Content Understanding data-plane REST API with
// an Entra token for https://cognitiveservices.azure.com/.default from the shared UAMI-pinned TokenCredential (the L2
// identity). No pwsh, no az, no key: the account has local auth disabled, and customer.bicep grants the L2 identity
// "Cognitive Services Content Understanding Contributor" (defaults/write + analyzers/write) on it.
//
// ORDER (nothing is written before every analyzer has been read):
//   1. GET every embedded analyzer at its file's api-version. 404 = create; 200 = compare.
//   2. Any analyzer that exists and DIFFERS from its file → Differs; nothing written. A changed definition is a new
//      version (new analyzerId + file) — the script's -Replace has no counterpart here.
//   3. PATCH /contentunderstanding/defaults (application/merge-patch+json): the model deployment names the analyzers'
//      `models` resolve through, mapped to customer.bicep's content-understanding.bicep deployments.
//   4. PUT each missing analyzer, poll its Operation-Location until Succeeded, and GET it again: it must now equal the
//      file (as Deploy-Analyzers.ps1 verifies).
//
// "EQUAL" is the script's: the service's own properties (createdAt, lastModifiedAt, status, warnings, supportedModels)
// are dropped from both sides, and /config/workflow — which the service resolves from a request value — is compared only
// when the file states it.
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
    private const int MaxAttempts = 4;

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
    public async Task<ContentUnderstandingSetupOutcome> SetUpAsync(string endpoint, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out var endpointUri) || endpointUri.Scheme != Uri.UriSchemeHttps)
        {
            return new ContentUnderstandingSetupOutcome.Failed($"Content Understanding endpoint '{endpoint}' is not an absolute https URL.");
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
        var toCreate = new List<ContentUnderstandingAnalyzerDefinition>();
        var unchanged = new List<string>();
        var differing = new List<string>();
        foreach (var analyzer in analyzers)
        {
            using var response = await SendAsync(endpointUri, token, HttpMethod.Get, AnalyzerUrl(baseUrl, analyzer), null, null, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                toCreate.Add(analyzer);
                continue;
            }
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return new ContentUnderstandingSetupOutcome.Failed(
                    $"GET analyzer '{analyzer.AnalyzerId}' returned HTTP {(int)response.StatusCode}: {Truncate(body, 300)} Nothing was written.");
            }
            var diffs = Differences(analyzer.Json, body);
            if (diffs.Count == 0)
            {
                unchanged.Add(analyzer.AnalyzerId);
            }
            else
            {
                differing.Add($"'{analyzer.AnalyzerId}' ({diffs.Count} propert{(diffs.Count == 1 ? "y" : "ies")}: {string.Join("; ", diffs.Take(5))})");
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

        // (4) Create the missing analyzers.
        var created = new List<string>();
        foreach (var analyzer in toCreate)
        {
            var failure = await CreateAsync(endpointUri, baseUrl, token, analyzer, cancellationToken).ConfigureAwait(false);
            if (failure is not null)
            {
                var done = created.Count == 0 ? "none" : string.Join(", ", created);
                return new ContentUnderstandingSetupOutcome.Failed($"{failure} Created before the failure: {done}; resume to continue.");
            }
            created.Add(analyzer.AnalyzerId);
        }

        var summary = $"Content Understanding {endpointUri.Host}: defaults set; created [{string.Join(", ", created)}]; unchanged [{string.Join(", ", unchanged)}]";
        _logger.LogInformation("H12a Content Understanding setup: {Summary}", summary);
        return new ContentUnderstandingSetupOutcome.Success(summary);
    }

    private async Task<string?> CreateAsync(
        Uri endpointUri, string baseUrl, string token, ContentUnderstandingAnalyzerDefinition analyzer, CancellationToken cancellationToken)
    {
        var url = AnalyzerUrl(baseUrl, analyzer);
        string? operationLocation;
        using (var put = await SendAsync(endpointUri, token, HttpMethod.Put, url, DesiredBody(analyzer.Json), "application/json", cancellationToken).ConfigureAwait(false))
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

        // Post-write verification: the deployed analyzer must now equal the file.
        using var verify = await SendAsync(endpointUri, token, HttpMethod.Get, url, null, null, cancellationToken).ConfigureAwait(false);
        var verifyBody = await verify.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (verify.StatusCode != HttpStatusCode.OK)
        {
            return $"Verifying analyzer '{analyzer.AnalyzerId}' returned HTTP {(int)verify.StatusCode}: {Truncate(verifyBody, 300)}";
        }
        var after = Differences(analyzer.Json, verifyBody);
        return after.Count == 0
            ? null
            : $"Analyzer '{analyzer.AnalyzerId}' was created but the service now differs from the file: {string.Join("; ", after.Take(5))}. " +
              "Add the service-defaulted property to the definition file so the comparison stays exact.";
    }

    private async Task<HttpResponseMessage> SendAsync(
        Uri endpointUri, string token, HttpMethod method, string url, string? body, string? contentType, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var target)
            || !string.Equals(target.Host, endpointUri.Host, StringComparison.OrdinalIgnoreCase)
            || target.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException($"Refusing to send the access token to '{url}' (expected https://{endpointUri.Host}).");
        }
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

    /// <summary>Deploy-Analyzers.ps1's comparison: flattened paths, server properties dropped, /config/workflow resolved by the service.</summary>
    internal static IReadOnlyList<string> Differences(string desiredJson, string deployedJson)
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
            else if (inHave && !inWant) { if (!ServerResolvedPaths.Contains(path)) diffs.Add($"{path}: on service, not in file"); }
            else if (!string.Equals(a, b, StringComparison.Ordinal)) diffs.Add($"{path}: file='{Truncate(a!, 60)}' service='{Truncate(b!, 60)}'");
        }
        return diffs;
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
