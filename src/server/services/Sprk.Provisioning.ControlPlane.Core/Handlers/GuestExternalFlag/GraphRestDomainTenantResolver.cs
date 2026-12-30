// -----------------------------------------------------------------------------
// GraphRestDomainTenantResolver.cs
//
// P2 B (H11b). Production IDomainTenantResolver — raw Microsoft Graph REST via HttpClient + DefaultAzureCredential (the
// H11 seams' idiom), signed in as the L2 Worker:
//
//   GET /v1.0/tenantRelationships/findTenantInformationByDomainName(domainName='{domain}')
//     200 + tenantId  -> Resolved
//     403             -> Forbidden (the Worker lacks CrossTenantInformation.ReadBasic.All — the step fails closed)
//     401 / no token  -> AuthFailed
//     429 / 408 / 5xx, a timeout, a network error or an answer that is not JSON
//                     -> Transient (no answer about the domain: H11b refuses Resumable, never "unresolved")
//     any other 4xx (404: no directory for the domain), or 200 without a tenant id
//                     -> NotResolved (the guest is unresolved)
//
// Permission: CrossTenantInformation.ReadBasic.All (application; least privileged per Microsoft Learn —
// https://learn.microsoft.com/en-us/graph/api/tenantrelationship-findtenantinformationbydomainname), in
// ControlPlaneGraphAppRoles.cs. The domain is a validated DNS name (GuestExternalFlagRules.CheckDomains) before it reaches
// the URL.
// -----------------------------------------------------------------------------

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers.UserProvisioning;

namespace Sprk.Provisioning.ControlPlane.Handlers.GuestExternalFlag;

/// <inheritdoc cref="IDomainTenantResolver"/>
public sealed class GraphRestDomainTenantResolver : IDomainTenantResolver
{
    private static readonly string[] GraphScope = { "https://graph.microsoft.com/.default" };

    private readonly HttpClient _httpClient;
    private readonly Func<string, TokenCredential> _credentialFactory;

    /// <summary>Production constructor (typed HttpClient registration in GuestExternalFlagModule).</summary>
    public GraphRestDomainTenantResolver(HttpClient httpClient, IOptions<H11UserProvisioningOptions> options)
        : this(httpClient, options,
              tenantId => new DefaultAzureCredential(new DefaultAzureCredentialOptions { TenantId = tenantId }))
    {
    }

    /// <summary>Test seam constructor — injects the credential factory.</summary>
    internal GraphRestDomainTenantResolver(
        HttpClient httpClient,
        IOptions<H11UserProvisioningOptions> options,
        Func<string, TokenCredential> credentialFactory)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(credentialFactory);
        _httpClient = httpClient;
        _credentialFactory = credentialFactory;
        _httpClient.Timeout = options.Value.GraphRequestTimeout;
    }

    /// <inheritdoc/>
    public async Task<DomainTenantOutcome> ResolveAsync(string domain, string tenantId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(domain);
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);

        AccessToken token;
        try
        {
            token = await _credentialFactory(tenantId).GetTokenAsync(new TokenRequestContext(GraphScope), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new DomainTenantOutcome.AuthFailed($"no Graph token: {ex.GetType().Name}: {ex.Message}");
        }

        try
        {
            var escaped = Uri.EscapeDataString(domain.Replace("'", "''", StringComparison.Ordinal));
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"https://graph.microsoft.com/v1.0/tenantRelationships/findTenantInformationByDomainName(domainName='{escaped}')");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                return new DomainTenantOutcome.Forbidden($"403 Forbidden. Body: {Truncate(body, 300)}");
            }
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new DomainTenantOutcome.AuthFailed($"401 Unauthorized. Body: {Truncate(body, 300)}");
            }
            if (IsTransient(response.StatusCode))
            {
                return new DomainTenantOutcome.Transient($"lookup got no answer: {(int)response.StatusCode} {response.StatusCode}");
            }
            if (!response.IsSuccessStatusCode)
            {
                return new DomainTenantOutcome.NotResolved($"lookup failed: {(int)response.StatusCode} {response.StatusCode}");
            }

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            }
            catch (JsonException)
            {
                return new DomainTenantOutcome.Transient("the lookup's answer is not JSON");
            }
            using (doc)
            {
                return doc.RootElement.ValueKind == JsonValueKind.Object
                       && doc.RootElement.TryGetProperty("tenantId", out var tid)
                       && tid.ValueKind == JsonValueKind.String
                       && Guid.TryParse(tid.GetString(), out var tenant)
                       && tenant != Guid.Empty
                    ? new DomainTenantOutcome.Resolved(tenant)
                    : new DomainTenantOutcome.NotResolved("the response carries no tenant id");
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new DomainTenantOutcome.Transient("the lookup timed out");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new DomainTenantOutcome.Transient($"lookup error: {ex.GetType().Name}");
        }
    }

    /// <summary>429, 408 and every 5xx: Graph gave no answer about the domain (a resume asks again).</summary>
    private static bool IsTransient(HttpStatusCode status)
        => status is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout || (int)status >= 500;

    private static string Truncate(string s, int max)
        => string.IsNullOrEmpty(s) || s.Length <= max ? s : s[..max] + "...[truncated]";
}
