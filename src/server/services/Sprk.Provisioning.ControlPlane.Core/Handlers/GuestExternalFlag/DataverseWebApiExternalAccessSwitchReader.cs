// -----------------------------------------------------------------------------
// DataverseWebApiExternalAccessSwitchReader.cs
//
// P2-C (H11b). Production IExternalAccessSwitchDataverseReader — raw Dataverse Web API v9.2 via HttpClient +
// DefaultAzureCredential, as the L2 Worker identity (the System Administrator application user H11b's store already
// reads with). GET only; nothing here writes.
//
//   Business records:  GET EntityDefinitions?$select=LogicalName,EntitySetName,PrimaryIdAttribute
//                        &$expand=Attributes($select=LogicalName;$filter=LogicalName eq 'sprk_accesspermission')
//                      (every table carrying it; none found, or one of ExternalAccessSwitches.BusinessRecordTables missing,
//                      = not proven fresh), then GET {entityset}?$select={primarykey}&$top=1 for each table found. A
//                      400/404 on a discovered table OUTSIDE that must-include set (e.g. a virtual table) cannot ever be
//                      read, so it makes the stamp not proven fresh rather than a refusal on every pass; on a must-include
//                      table, and any 401/403/408/429/5xx/timeout anywhere, the read is still a Failure.
//   Field security:    GET EntityDefinitions?$select=LogicalName&$expand=Attributes($select=LogicalName;$filter=LogicalName eq '{column}')
//                      per access-marker column (the tables that carry it — the script's (p9) query), then
//                      GET EntityDefinitions(LogicalName='{table}')/Attributes(LogicalName='{column}')?$select=IsSecured
//                      (a carrying table whose logical name is not a safe OData name is a Failure, never put in a URL)
//                      per pair, with Consistency: Strong (attribute metadata is cached per server; the script's
//                      2026-11-14 lesson: plain reads right after a change came back stale).
//
// A port of the IsSecured part of scripts/Set-AccessMarkerFieldSecurity.ps1 -Verify. The profile-membership checks of
// that script stay with the script (step 5 of deployment guide §7.7); ISS-079 (#3940) tracks moving the lock into L2.
// -----------------------------------------------------------------------------

using System.Net.Http.Headers;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers.UserProvisioning;

namespace Sprk.Provisioning.ControlPlane.Handlers.GuestExternalFlag;

/// <inheritdoc cref="IExternalAccessSwitchDataverseReader"/>
public sealed class DataverseWebApiExternalAccessSwitchReader : IExternalAccessSwitchDataverseReader
{
    private readonly HttpClient _httpClient;
    private readonly Func<string, TokenCredential> _credentialFactory;

    /// <summary>Production constructor (typed HttpClient registration in GuestExternalFlagModule).</summary>
    public DataverseWebApiExternalAccessSwitchReader(HttpClient httpClient, IOptions<H11UserProvisioningOptions> options)
        : this(httpClient, options,
              tenantId => new DefaultAzureCredential(new DefaultAzureCredentialOptions { TenantId = tenantId }))
    {
    }

    /// <summary>Test seam constructor — injects the credential factory.</summary>
    internal DataverseWebApiExternalAccessSwitchReader(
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
    public async Task<BusinessRecordProbeOutcome> ProbeBusinessRecordsAsync(
        string environmentUrl, string tenantId, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(environmentUrl, UriKind.Absolute, out var envUri))
        {
            return new BusinessRecordProbeOutcome.Failure($"Environment URL '{environmentUrl}' is not an absolute URI.");
        }

        try
        {
            var token = await AcquireTokenAsync(envUri, tenantId, cancellationToken).ConfigureAwait(false);

            // Every table carrying sprk_accesspermission, with its entity set and primary key from the same metadata call.
            var (found, discovery, discoveryError, _) = await GetJsonAsync(envUri, token,
                "/api/data/v9.2/EntityDefinitions?$select=LogicalName,EntitySetName,PrimaryIdAttribute" +
                $"&$expand=Attributes($select=LogicalName;$filter=LogicalName%20eq%20'{AccessPermissionColumn}')",
                strong: false, cancellationToken).ConfigureAwait(false);
            if (!found)
            {
                return new BusinessRecordProbeOutcome.Failure(
                    $"Finding the tables that carry {AccessPermissionColumn} failed: {discoveryError}");
            }
            if (!discovery.TryGetProperty("value", out var definitions) || definitions.ValueKind != JsonValueKind.Array)
            {
                return new BusinessRecordProbeOutcome.Failure(
                    $"Finding the tables that carry {AccessPermissionColumn} returned no 'value' array.");
            }
            var tables = new List<(string EntitySet, string PrimaryKey)>();
            foreach (var definition in definitions.EnumerateArray())
            {
                if (!definition.TryGetProperty("Attributes", out var attributes) || attributes.ValueKind != JsonValueKind.Array
                    || attributes.GetArrayLength() == 0)
                {
                    continue;
                }
                var entitySet = definition.TryGetProperty("EntitySetName", out var set) ? set.GetString() : null;
                var primaryKey = definition.TryGetProperty("PrimaryIdAttribute", out var key) ? key.GetString() : null;
                var logicalName = definition.TryGetProperty("LogicalName", out var name) ? name.GetString() : null;
                if (!IsODataName(entitySet) || !IsODataName(primaryKey))
                {
                    return new BusinessRecordProbeOutcome.NotProven(
                        $"the metadata of table '{logicalName}' carries {AccessPermissionColumn} but no usable entity set or primary key");
                }
                tables.Add((entitySet!, primaryKey!));
            }
            if (tables.Count == 0)
            {
                return new BusinessRecordProbeOutcome.NotProven($"the metadata found no table carrying {AccessPermissionColumn}");
            }
            var missing = ExternalAccessSwitches.BusinessRecordTables
                .Where(required => !tables.Any(t => string.Equals(t.EntitySet, required.EntitySet, StringComparison.Ordinal)))
                .Select(required => required.EntitySet).ToList();
            if (missing.Count > 0)
            {
                return new BusinessRecordProbeOutcome.NotProven(
                    $"the metadata discovery of {AccessPermissionColumn} missed {missing.Count} table(s) it must find: " +
                    string.Join(", ", missing));
            }

            var present = new List<string>();
            var read = new List<string>();
            var unreadable = new List<string>();
            foreach (var (entitySet, primaryKey) in tables.Distinct().OrderBy(t => t.EntitySet, StringComparer.Ordinal))
            {
                var (ok, root, diagnostic, status) = await GetJsonAsync(envUri, token,
                    $"/api/data/v9.2/{entitySet}?$select={primaryKey}&$top=1", strong: false, cancellationToken).ConfigureAwait(false);
                if (!ok && status is (400 or 404)
                    && !ExternalAccessSwitches.BusinessRecordTables.Any(t => string.Equals(t.EntitySet, entitySet, StringComparison.Ordinal)))
                {
                    // A discovered table outside the must-include set that answers 400/404 cannot be read on any pass
                    // (e.g. a virtual table): its rows are unknown, so freshness is not proven — never "fresh", never a
                    // refusal that would repeat on every pass with no gate.
                    unreadable.Add($"{entitySet} ({status})");
                    continue;
                }
                if (!ok)
                {
                    return new BusinessRecordProbeOutcome.Failure($"GET {entitySet} ($top=1) failed: {diagnostic}");
                }
                if (!root.TryGetProperty("value", out var values) || values.ValueKind != JsonValueKind.Array)
                {
                    return new BusinessRecordProbeOutcome.Failure($"GET {entitySet} ($top=1) returned no 'value' array.");
                }
                read.Add(entitySet);
                if (values.GetArrayLength() > 0)
                {
                    present.Add(entitySet);
                }
            }
            if (present.Count > 0)
            {
                return new BusinessRecordProbeOutcome.Present(present);
            }
            return unreadable.Count > 0
                ? new BusinessRecordProbeOutcome.NotProven(
                    $"{unreadable.Count} discovered table(s) carrying {AccessPermissionColumn} cannot be read with $top=1: " +
                    string.Join(", ", unreadable))
                : new BusinessRecordProbeOutcome.None(read);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new BusinessRecordProbeOutcome.Failure("A business-record read timed out.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new BusinessRecordProbeOutcome.Failure($"Dataverse Web API error: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <inheritdoc/>
    public async Task<AccessMarkerFieldSecurityReadOutcome> ReadAccessMarkerFieldSecurityAsync(
        string environmentUrl, string tenantId, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(environmentUrl, UriKind.Absolute, out var envUri))
        {
            return new AccessMarkerFieldSecurityReadOutcome.Failure($"Environment URL '{environmentUrl}' is not an absolute URI.");
        }

        try
        {
            var token = await AcquireTokenAsync(envUri, tenantId, cancellationToken).ConfigureAwait(false);
            var pairs = new List<(string Table, string Column)>();
            foreach (var column in ExternalAccessSwitches.AccessMarkerColumns)
            {
                var (ok, root, diagnostic, _) = await GetJsonAsync(envUri, token,
                    "/api/data/v9.2/EntityDefinitions?$select=LogicalName" +
                    $"&$expand=Attributes($select=LogicalName;$filter=LogicalName%20eq%20'{column}')",
                    strong: true, cancellationToken).ConfigureAwait(false);
                if (!ok)
                {
                    return new AccessMarkerFieldSecurityReadOutcome.Failure($"Finding the tables that carry {column} failed: {diagnostic}");
                }
                if (!root.TryGetProperty("value", out var tables) || tables.ValueKind != JsonValueKind.Array)
                {
                    return new AccessMarkerFieldSecurityReadOutcome.Failure($"Finding the tables that carry {column} returned no 'value' array.");
                }
                foreach (var table in tables.EnumerateArray())
                {
                    if (!table.TryGetProperty("Attributes", out var attributes) || attributes.ValueKind != JsonValueKind.Array
                        || attributes.GetArrayLength() == 0)
                    {
                        continue;
                    }
                    var tableName = table.TryGetProperty("LogicalName", out var name) && name.ValueKind == JsonValueKind.String
                        ? name.GetString()
                        : null;
                    if (!IsODataName(tableName))
                    {
                        // It goes into a request path: an unusable name is never sent, and the check fails closed.
                        return new AccessMarkerFieldSecurityReadOutcome.Failure(
                            $"A table carrying {column} has no usable logical name in the metadata ('{Truncate(tableName ?? string.Empty, 64)}').");
                    }
                    pairs.Add((tableName!, column));
                }
            }

            var states = new List<AccessMarkerColumnState>(pairs.Count);
            foreach (var (table, column) in pairs.Distinct().OrderBy(p => p.Table, StringComparer.Ordinal).ThenBy(p => p.Column, StringComparer.Ordinal))
            {
                var (ok, root, diagnostic, _) = await GetJsonAsync(envUri, token,
                    $"/api/data/v9.2/EntityDefinitions(LogicalName='{table}')/Attributes(LogicalName='{column}')?$select=IsSecured",
                    strong: true, cancellationToken).ConfigureAwait(false);
                if (!ok)
                {
                    return new AccessMarkerFieldSecurityReadOutcome.Failure($"Reading IsSecured of {table}.{column} failed: {diagnostic}");
                }
                if (!root.TryGetProperty("IsSecured", out var secured) || secured.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    return new AccessMarkerFieldSecurityReadOutcome.Failure($"{table}.{column} returned no boolean IsSecured.");
                }
                states.Add(new AccessMarkerColumnState(table, column, secured.ValueKind == JsonValueKind.True));
            }
            return new AccessMarkerFieldSecurityReadOutcome.Read(states);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new AccessMarkerFieldSecurityReadOutcome.Failure("A field-security metadata read timed out.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new AccessMarkerFieldSecurityReadOutcome.Failure($"Dataverse Web API error: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private async Task<(bool Ok, JsonElement Root, string? Diagnostic, int? Status)> GetJsonAsync(
        Uri envUri, AccessToken token, string relative, bool strong, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(envUri, relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Add("OData-Version", "4.0");
        request.Headers.Add("OData-MaxVersion", "4.0");
        if (strong)
        {
            request.Headers.TryAddWithoutValidation("Consistency", "Strong");
        }
        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return (false, default, $"{(int)response.StatusCode} {response.StatusCode}. Body: {Truncate(body, 300)}", (int)response.StatusCode);
        }
        using var doc = JsonDocument.Parse(body);
        return (true, doc.RootElement.Clone(), null, (int)response.StatusCode);
    }

    private async Task<AccessToken> AcquireTokenAsync(Uri envUri, string tenantId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        var scope = $"{envUri.GetLeftPart(UriPartial.Authority)}/.default";
        return await _credentialFactory(tenantId).GetTokenAsync(new TokenRequestContext([scope]), cancellationToken)
            .ConfigureAwait(false);
    }

    private const string AccessPermissionColumn = "sprk_accesspermission";

    /// <summary>An entity set or attribute name as metadata gives it (letters, digits, '_'): it goes into a request path.</summary>
    private static bool IsODataName(string? value)
        => !string.IsNullOrEmpty(value) && value.Length <= 128 && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static string Truncate(string s, int max)
        => string.IsNullOrEmpty(s) || s.Length <= max ? s : s[..max] + "...[truncated]";
}
