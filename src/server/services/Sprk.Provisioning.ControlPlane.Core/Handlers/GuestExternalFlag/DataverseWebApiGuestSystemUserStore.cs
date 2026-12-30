// -----------------------------------------------------------------------------
// DataverseWebApiGuestSystemUserStore.cs
//
// P2 B (H11b). Production IGuestSystemUserStore — raw Dataverse Web API v9.2 via HttpClient + DefaultAzureCredential,
// acting as the L2 Worker identity (a System Administrator application user of the environment, PRQ-C-09 — the identity
// H11's DataverseWebApiGuestUserWriter makes the guests' systemusers with).
//
//   List:   GET systemusers?$select=…&$filter=contains(domainname,'%23EXT%23') (all pages; '#' URL-encoded, else the
//           URL ends at a fragment and the filter is silently dropped — the script's lesson)
//   Flagged (P3, H11c): GET systemusers?$select=systemuserid,_businessunitid_value&$filter=<flag> eq true (all pages;
//           read-only — the Billing Administrator role step's placement walk)
//   Get:    GET systemusers({id})?$select=…                     (404 → NotFound)
//   Find:   GET systemusers?$select=…&$filter=azureactivedirectoryobjectid eq {oid}
//           — a query, NEVER the alternate-key read systemusers(azureactivedirectoryobjectid=…), which ADDS a member of
//           the environment security group as a user (H11's documented path); H11b only reads.
//   Write:  PATCH systemusers({id}) { "sprk_isexternal": true }, If-Match: the listed row's ETag (never '*', never an
//           upsert; a row changed since it was listed is a 412, reported, and picked up by the next run). Nothing else
//           is written, and the value written is only ever true.
//
// This file is the ONLY place in the L2 projects that names the column as a string (NoUnclassifiedGuestFlagPathGuardTests).
// -----------------------------------------------------------------------------

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;
using Sprk.Provisioning.ControlPlane.Handlers.UserProvisioning;

namespace Sprk.Provisioning.ControlPlane.Handlers.GuestExternalFlag;

/// <inheritdoc cref="IGuestSystemUserStore"/>
public sealed class DataverseWebApiGuestSystemUserStore : IGuestSystemUserStore
{
    /// <summary>The flag column (systemuser.sprk_isexternal).</summary>
    internal const string ExternalColumn = "sprk_isexternal";

    private const string Select =
        "systemuserid,domainname,internalemailaddress,azureactivedirectoryobjectid,isdisabled," + ExternalColumn;

    private const int MaxPages = 200;

    private readonly HttpClient _httpClient;
    private readonly Func<string, TokenCredential> _credentialFactory;

    /// <summary>Production constructor (typed HttpClient registration in GuestExternalFlagModule).</summary>
    public DataverseWebApiGuestSystemUserStore(HttpClient httpClient, IOptions<H11UserProvisioningOptions> options)
        : this(httpClient, options,
              tenantId => new DefaultAzureCredential(new DefaultAzureCredentialOptions { TenantId = tenantId }))
    {
    }

    /// <summary>Test seam constructor — injects the credential factory.</summary>
    internal DataverseWebApiGuestSystemUserStore(
        HttpClient httpClient,
        IOptions<H11UserProvisioningOptions> options,
        Func<string, TokenCredential> credentialFactory)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(credentialFactory);
        _httpClient = httpClient;
        _credentialFactory = credentialFactory;
        _httpClient.Timeout = options.Value.DataverseRequestTimeout;
    }

    /// <inheritdoc/>
    public async Task<GuestSystemUserListOutcome> ListGuestSystemUsersAsync(
        string environmentUrl, string tenantId, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(environmentUrl, UriKind.Absolute, out var envUri))
        {
            return new GuestSystemUserListOutcome.Failure($"Environment URL '{environmentUrl}' is not an absolute URI.");
        }

        try
        {
            var token = await AcquireTokenAsync(envUri, tenantId, cancellationToken).ConfigureAwait(false);
            var users = new List<GuestSystemUser>();
            Uri? next = new(envUri, $"/api/data/v9.2/systemusers?$select={Select}&$filter=contains(domainname,'%23EXT%23')");
            for (var page = 0; next is not null; page++)
            {
                if (page >= MaxPages)
                {
                    return new GuestSystemUserListOutcome.Failure($"More than {MaxPages} pages of guest systemusers; refusing a partial list.");
                }
                using var request = new HttpRequestMessage(HttpMethod.Get, next);
                ApplyHeaders(request, token);
                request.Headers.TryAddWithoutValidation("Prefer", "odata.maxpagesize=5000");
                using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    return new GuestSystemUserListOutcome.Failure(
                        $"GET systemusers (guests) failed: {(int)response.StatusCode} {response.StatusCode}. Body: {Truncate(body, 300)}");
                }
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("value", out var values) || values.ValueKind != JsonValueKind.Array)
                {
                    return new GuestSystemUserListOutcome.Failure("GET systemusers (guests) returned no 'value' array.");
                }
                foreach (var value in values.EnumerateArray())
                {
                    users.Add(ParseUser(value));
                }
                next = doc.RootElement.TryGetProperty("@odata.nextLink", out var link) && link.GetString() is { Length: > 0 } nextLink
                    ? new Uri(nextLink)
                    : null;
                if (next is not null && !string.Equals(next.GetLeftPart(UriPartial.Authority), envUri.GetLeftPart(UriPartial.Authority),
                        StringComparison.OrdinalIgnoreCase))
                {
                    // The token is sent with every page: never to another host.
                    return new GuestSystemUserListOutcome.Failure("GET systemusers (guests) returned a next page on another host.");
                }
            }
            return new GuestSystemUserListOutcome.Listed(users);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new GuestSystemUserListOutcome.Failure("GET systemusers (guests) timed out.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new GuestSystemUserListOutcome.Failure($"Dataverse Web API error: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <inheritdoc/>
    public async Task<FlaggedExternalSystemUserListOutcome> ListFlaggedExternalSystemUsersAsync(
        string environmentUrl, string tenantId, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(environmentUrl, UriKind.Absolute, out var envUri))
        {
            return new FlaggedExternalSystemUserListOutcome.Failure($"Environment URL '{environmentUrl}' is not an absolute URI.");
        }

        try
        {
            var token = await AcquireTokenAsync(envUri, tenantId, cancellationToken).ConfigureAwait(false);
            var users = new List<FlaggedExternalSystemUser>();
            Uri? next = new(envUri, $"/api/data/v9.2/systemusers?$select=systemuserid,_businessunitid_value&$filter={ExternalColumn} eq true");
            for (var page = 0; next is not null; page++)
            {
                if (page >= MaxPages)
                {
                    return new FlaggedExternalSystemUserListOutcome.Failure(
                        $"More than {MaxPages} pages of flagged systemusers; refusing a partial list.");
                }
                using var request = new HttpRequestMessage(HttpMethod.Get, next);
                ApplyHeaders(request, token);
                request.Headers.TryAddWithoutValidation("Prefer", "odata.maxpagesize=5000");
                using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    return new FlaggedExternalSystemUserListOutcome.Failure(
                        $"GET systemusers (flagged) failed: {(int)response.StatusCode} {response.StatusCode}. Body: {SecureRecordSetupWebApi.RedactIds(Truncate(body, 300))}");
                }
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("value", out var values) || values.ValueKind != JsonValueKind.Array)
                {
                    return new FlaggedExternalSystemUserListOutcome.Failure("GET systemusers (flagged) returned no 'value' array.");
                }
                foreach (var value in values.EnumerateArray())
                {
                    var id = value.TryGetProperty("systemuserid", out var idProp) && Guid.TryParse(idProp.GetString(), out var parsed)
                             && parsed != Guid.Empty
                        ? parsed
                        : throw new InvalidOperationException("A flagged systemuser row has no usable 'systemuserid'.");
                    Guid? unit = value.TryGetProperty("_businessunitid_value", out var buProp) && buProp.ValueKind == JsonValueKind.String
                                 && Guid.TryParse(buProp.GetString(), out var bu) && bu != Guid.Empty
                        ? bu
                        : null;
                    users.Add(new FlaggedExternalSystemUser(id, unit));
                }
                next = doc.RootElement.TryGetProperty("@odata.nextLink", out var link) && link.GetString() is { Length: > 0 } nextLink
                    ? new Uri(nextLink)
                    : null;
                if (next is not null && !string.Equals(next.GetLeftPart(UriPartial.Authority), envUri.GetLeftPart(UriPartial.Authority),
                        StringComparison.OrdinalIgnoreCase))
                {
                    // The token is sent with every page: never to another host.
                    return new FlaggedExternalSystemUserListOutcome.Failure("GET systemusers (flagged) returned a next page on another host.");
                }
            }
            return new FlaggedExternalSystemUserListOutcome.Listed(users);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new FlaggedExternalSystemUserListOutcome.Failure("GET systemusers (flagged) timed out.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new FlaggedExternalSystemUserListOutcome.Failure($"Dataverse Web API error: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <inheritdoc/>
    public Task<GuestSystemUserLookupOutcome> GetAsync(
        string environmentUrl, string tenantId, Guid systemUserId, CancellationToken cancellationToken)
        => LookupAsync(environmentUrl, tenantId, $"/api/data/v9.2/systemusers({systemUserId:D})?$select={Select}", single: true,
            cancellationToken);

    /// <inheritdoc/>
    public Task<GuestSystemUserLookupOutcome> FindByAzureObjectIdAsync(
        string environmentUrl, string tenantId, Guid azureObjectId, CancellationToken cancellationToken)
        => LookupAsync(environmentUrl, tenantId,
            // includes disabled: a disabled guest is still classified and flagged (re-enabling it must not bring back a blank flag)
            $"/api/data/v9.2/systemusers?$select={Select}&$filter=azureactivedirectoryobjectid eq {azureObjectId:D}", single: false,
            cancellationToken);

    /// <inheritdoc/>
    public async Task<ExternalFlagWriteOutcome> SetExternalAsync(
        string environmentUrl, string tenantId, Guid systemUserId, string etag, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(etag);
        if (!Uri.TryCreate(environmentUrl, UriKind.Absolute, out var envUri))
        {
            return new ExternalFlagWriteOutcome.Failure($"Environment URL '{environmentUrl}' is not an absolute URI.");
        }

        try
        {
            var token = await AcquireTokenAsync(envUri, tenantId, cancellationToken).ConfigureAwait(false);
            using var request = new HttpRequestMessage(HttpMethod.Patch, new Uri(envUri, $"/api/data/v9.2/systemusers({systemUserId:D})"))
            {
                Content = JsonContent.Create(new Dictionary<string, object> { [ExternalColumn] = true }),
            };
            ApplyHeaders(request, token);
            request.Headers.TryAddWithoutValidation("If-Match", etag);
            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return new ExternalFlagWriteOutcome.Written();
            }
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return response.StatusCode == HttpStatusCode.PreconditionFailed
                ? new ExternalFlagWriteOutcome.PreconditionFailed($"412 Precondition Failed. Body: {Truncate(body, 300)}")
                : new ExternalFlagWriteOutcome.Failure(
                    $"PATCH systemusers({systemUserId:D}) failed: {(int)response.StatusCode} {response.StatusCode}. Body: {Truncate(body, 300)}");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ExternalFlagWriteOutcome.Failure($"PATCH systemusers({systemUserId:D}) timed out.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ExternalFlagWriteOutcome.Failure($"Dataverse Web API error: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private async Task<GuestSystemUserLookupOutcome> LookupAsync(
        string environmentUrl, string tenantId, string relative, bool single, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(environmentUrl, UriKind.Absolute, out var envUri))
        {
            return new GuestSystemUserLookupOutcome.Failure($"Environment URL '{environmentUrl}' is not an absolute URI.");
        }

        try
        {
            var token = await AcquireTokenAsync(envUri, tenantId, cancellationToken).ConfigureAwait(false);
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(envUri, relative));
            ApplyHeaders(request, token);
            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (single && response.StatusCode == HttpStatusCode.NotFound)
            {
                return new GuestSystemUserLookupOutcome.NotFound();
            }
            if (!response.IsSuccessStatusCode)
            {
                return new GuestSystemUserLookupOutcome.Failure(
                    $"GET systemusers failed: {(int)response.StatusCode} {response.StatusCode}. Body: {Truncate(body, 300)}");
            }
            using var doc = JsonDocument.Parse(body);
            if (single)
            {
                return new GuestSystemUserLookupOutcome.Found(ParseUser(doc.RootElement));
            }
            if (!doc.RootElement.TryGetProperty("value", out var values) || values.ValueKind != JsonValueKind.Array)
            {
                return new GuestSystemUserLookupOutcome.Failure("GET systemusers returned no 'value' array.");
            }
            return values.GetArrayLength() switch
            {
                0 => new GuestSystemUserLookupOutcome.NotFound(),
                1 => new GuestSystemUserLookupOutcome.Found(ParseUser(values[0])),
                var n => new GuestSystemUserLookupOutcome.Failure($"{n} systemusers carry the same Entra object id."),
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new GuestSystemUserLookupOutcome.Failure("GET systemusers timed out.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new GuestSystemUserLookupOutcome.Failure($"Dataverse Web API error: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static GuestSystemUser ParseUser(JsonElement row)
    {
        var id = row.TryGetProperty("systemuserid", out var idProp) && Guid.TryParse(idProp.GetString(), out var parsed) && parsed != Guid.Empty
            ? parsed
            : throw new InvalidOperationException("A Dataverse systemuser row has no usable 'systemuserid'.");
        Guid? objectId = row.TryGetProperty("azureactivedirectoryobjectid", out var oidProp)
                         && Guid.TryParse(oidProp.GetString(), out var oid) && oid != Guid.Empty
            ? oid
            : null;
        bool? isExternal = row.TryGetProperty(ExternalColumn, out var flag)
            ? flag.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Null => null,
                _ => throw new InvalidOperationException($"systemuser {id:D} carries a non-boolean {ExternalColumn}."),
            }
            : null;
        return new GuestSystemUser(
            id,
            objectId,
            StringOrNull(row, "domainname"),
            StringOrNull(row, "internalemailaddress"),
            isExternal,
            row.TryGetProperty("isdisabled", out var disabled) && disabled.ValueKind == JsonValueKind.True,
            StringOrNull(row, "@odata.etag"));
    }

    private static string? StringOrNull(JsonElement row, string name)
        => row.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;

    private async Task<AccessToken> AcquireTokenAsync(Uri envUri, string tenantId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        var scope = $"{envUri.GetLeftPart(UriPartial.Authority)}/.default";
        return await _credentialFactory(tenantId).GetTokenAsync(new TokenRequestContext([scope]), cancellationToken)
            .ConfigureAwait(false);
    }

    private static void ApplyHeaders(HttpRequestMessage request, AccessToken token)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Add("OData-Version", "4.0");
        request.Headers.Add("OData-MaxVersion", "4.0");
    }

    private static string Truncate(string s, int max)
        => string.IsNullOrEmpty(s) || s.Length <= max ? s : s[..max] + "...[truncated]";
}
