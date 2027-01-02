using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Azure.Core;

namespace Sprk.Bff.Api.Services.SystemAlerts;

/// <summary>One alert as Azure reports it.</summary>
/// <param name="Code">The alert code of its rule; <see cref="SystemAlertCode.AzureOther"/> for a rule that has none.</param>
/// <param name="RuleName">The rule's own name, on one line and cut to <see cref="AzureAlertReader.MaxRuleNameLength"/>. For the log only: it never goes into a row or a message.</param>
/// <param name="Fired">True while the alert's condition holds; false once Azure reports it resolved.</param>
/// <param name="StartedAt">When the alert started, or the earliest possible time when the answer does not say.</param>
/// <param name="AlertId">The alert's GUID, or null when the answer has none.</param>
public sealed record AzureAlert(SystemAlertCode Code, string RuleName, bool Fired, DateTimeOffset StartedAt, string? AlertId);

/// <summary>
/// Reads the alerts of one resource group from Azure Monitor (admin-monitoring-list-r1 FR-26), app-only with the BFF's managed identity
/// (ADR-028). It only reads; <c>system-alert-sweep</c> decides what the answer means for the list.
/// </summary>
/// <remarks>
/// <para><b>All or nothing.</b> <see cref="ReadAsync"/> returns only when every page was read. A refused or failed request, an answer
/// that is not in the expected form, more than <see cref="MaxPages"/> pages or more than <see cref="TimeLimit"/> throws.</para>
/// <para><b>The token stays with Azure Resource Manager.</b> A next-page link is followed only when it is https on the same host, and the
/// client follows no redirect.</para>
/// </remarks>
public sealed partial class AzureAlertReader
{
    /// <summary>The named <see cref="HttpClient"/>.</summary>
    public const string HttpClientName = "AzureAlerts";

    /// <summary>The most pages of one read, of up to 250 alerts each.</summary>
    internal const int MaxPages = 20;

    /// <summary>The longest rule name that goes into the log.</summary>
    internal const int MaxRuleNameLength = 100;

    /// <summary>The time the token and all pages of one read have together.</summary>
    internal static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(60);

    private const string Host = "management.azure.com";
    private const string TokenScope = "https://management.azure.com/.default";

    /// <summary>
    /// The alert rules of <c>infrastructure/bicep</c>, where <c>*</c> is the prefix or environment set at deployment
    /// (the project's <c>notes/030-azure-alerts.md</c>). Upper and lower case are the same.
    /// </summary>
    private static readonly (string Rule, SystemAlertCode Code)[] KnownRules =
    [
        ("*-ai-failure-rate", SystemAlertCode.AzureAiFailureRate),
        ("*-circuit-breaker-open", SystemAlertCode.AzureCircuitBreakerOpen),
        ("*-rag-high-latency", SystemAlertCode.AzureSearchSlow),
        ("*-tool-failures", SystemAlertCode.AzureToolFailures),
        ("*-cache-miss-spike", SystemAlertCode.AzureCacheMissSpike),
        ("*-high-token-usage", SystemAlertCode.AzureTokenUsageHigh),
        ("*-ontology-writer-failures", SystemAlertCode.AzureOntologyWriterFailures),
        ("*-ontology-evaluator-stalled", SystemAlertCode.AzureOntologyEvaluatorStalled),
        ("redis-cache-hit-rate-low-*", SystemAlertCode.AzureRedisHitRateLow),
        ("redis-cache-p95-latency-high-*", SystemAlertCode.AzureRedisSlow),
        ("redis-cache-memory-high-*", SystemAlertCode.AzureRedisMemoryHigh),
        ("notification-playbook-total-failure-*", SystemAlertCode.AzureNotificationTotalFailure),
        ("notification-playbook-every-user-skipped-*", SystemAlertCode.AzureNotificationAllSkipped),
    ];

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly TokenCredential _credential;
    private readonly TimeProvider _time;

    public AzureAlertReader(IHttpClientFactory httpClientFactory, TokenCredential credential, TimeProvider time)
    {
        _httpClientFactory = httpClientFactory;
        _credential = credential;
        _time = time;
    }

    /// <summary>Every alert of the last 30 days on the resources of the group. Throws unless the whole answer was read.</summary>
    /// <param name="resourceGroupId"><c>/subscriptions/{id}/resourceGroups/{name}</c>. Anything else is refused before a call is made.</param>
    public async Task<IReadOnlyList<AzureAlert>> ReadAsync(string resourceGroupId, CancellationToken ct)
    {
        var group = resourceGroupId.Trim().TrimEnd('/');
        if (!ResourceGroupId().IsMatch(group))
        {
            throw new InvalidOperationException("SystemAlerts:AzureResourceGroupId is not the id of a resource group.");
        }

        using var limit = new CancellationTokenSource(TimeLimit, _time);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, ct);
        var token = await _credential.GetTokenAsync(new TokenRequestContext([TokenScope]), stop.Token).ConfigureAwait(false);
        var client = _httpClientFactory.CreateClient(HttpClientName);

        var alerts = new List<AzureAlert>();
        Uri? next = new Uri(
            $"https://{Host}{group}/providers/Microsoft.AlertsManagement/alerts"
            + "?api-version=2019-03-01&timeRange=30d&pageCount=250&includeContext=false");
        for (var page = 1; next is not null; page++)
        {
            if (page > MaxPages)
            {
                throw new InvalidOperationException($"Azure has more than {MaxPages} pages of alerts: the read is not complete.");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, next);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
            using var response = await client.SendAsync(request, stop.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new HttpRequestException($"Azure answered {(int)response.StatusCode} to the read of alerts.", null, response.StatusCode);
            }

            await using var body = await response.Content.ReadAsStreamAsync(stop.Token).ConfigureAwait(false);
            using var answer = await JsonDocument.ParseAsync(body, cancellationToken: stop.Token).ConfigureAwait(false);

            // A missing or differently typed property throws here, so an answer in another form is never read as "nothing fired".
            alerts.AddRange(answer.RootElement.GetProperty("value").EnumerateArray().Select(ToAlert));
            next = NextPage(answer.RootElement);
        }

        return alerts;
    }

    /// <summary>The alert code of a rule, from the fixed part of its name.</summary>
    private static SystemAlertCode CodeFor(string ruleName) =>
        KnownRules.FirstOrDefault(known => known.Rule.StartsWith('*')
                ? ruleName.EndsWith(known.Rule[1..], StringComparison.OrdinalIgnoreCase)
                : ruleName.StartsWith(known.Rule[..^1], StringComparison.OrdinalIgnoreCase))
            .Code ?? SystemAlertCode.AzureOther;

    /// <summary>The name without anything that could start a new line or hide text in the log, and not longer than <see cref="MaxRuleNameLength"/>.</summary>
    private static string ForLog(string ruleName) =>
        string.Concat(ruleName.Take(MaxRuleNameLength).Select(character => char.GetUnicodeCategory(character)
            is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
            or UnicodeCategory.Surrogate
                ? ' '
                : character));

    private static AzureAlert ToAlert(JsonElement alert)
    {
        var essentials = alert.GetProperty("properties").GetProperty("essentials");

        // Azure gives the rule's resource id or its name; the name is what follows the last slash.
        var rule = essentials.GetProperty("alertRule").GetString() is { Length: > 0 } value
            ? value[(value.LastIndexOf('/') + 1)..]
            : throw new InvalidOperationException("An Azure alert names no alert rule.");

        var condition = essentials.GetProperty("monitorCondition").GetString();
        var fired = string.Equals(condition, "Fired", StringComparison.OrdinalIgnoreCase);
        if (!fired && !string.Equals(condition, "Resolved", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("An Azure alert is neither fired nor resolved.");
        }

        var started = essentials.TryGetProperty("startDateTime", out var start) && start.TryGetDateTimeOffset(out var at)
            ? at
            : DateTimeOffset.MinValue;
        var id = alert.TryGetProperty("id", out var path) && path.GetString() is { } text
            && Guid.TryParse(text.AsSpan(text.LastIndexOf('/') + 1), out var guid)
                ? guid.ToString("D")
                : null;

        return new AzureAlert(CodeFor(rule), ForLog(rule), fired, started, id);
    }

    /// <summary>The next page, or null after the last one. A link that leads away from Azure Resource Manager throws.</summary>
    private static Uri? NextPage(JsonElement answer)
    {
        if (!answer.TryGetProperty("nextLink", out var link) || link.GetString() is not { Length: > 0 } text)
        {
            return null;
        }

        return Uri.TryCreate(text, UriKind.Absolute, out var next)
            && next.Scheme == Uri.UriSchemeHttps
            && string.Equals(next.Host, Host, StringComparison.OrdinalIgnoreCase)
            && next.IsDefaultPort
                ? next
                : throw new InvalidOperationException("Azure gave a next page outside Azure Resource Manager; it was not followed.");
    }

    [GeneratedRegex(
        @"^/subscriptions/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/resourceGroups/[\w().-]{0,89}[\w()-]\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ResourceGroupId();
}
