// -----------------------------------------------------------------------------
// DataverseWebApiDocumentPointerReader.cs
//
// #4203 item 2 (H9b). Production IDocumentPointerDataverseReader — raw Dataverse Web API v9.2 as the L2 Worker identity,
// the same identity and idiom as H11b's DataverseWebApiExternalAccessSwitchReader. GET only; every read sends
// Consistency: Strong.
//
//   Access:  GET EntityDefinitions(LogicalName='sprk_document')/Attributes(LogicalName='{column}')?$select=IsSecured (x2)
//            GET WhoAmI, then GET systemusers({id})/systemuserroles_association?$select=roleid,_roletemplateid_value
//   Count:   GET sprk_documents?$select=...&$filter=sprk_graphitemid ne null&$count=true, following every
//            @odata.nextLink. No state filter, so inactive documents are included. The first page's @odata.count (which
//            Dataverse caps at 5,000) must not exceed the rows read: fewer rows than the count is an incomplete read.
//
// Diagnostics carry the status and Dataverse error code only: a URL, a body or a skip token can hold a record id.
// -----------------------------------------------------------------------------

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;
using Sprk.Provisioning.ControlPlane.Handlers.UserProvisioning;

namespace Sprk.Provisioning.ControlPlane.Handlers.DocumentPointerSettings;

/// <inheritdoc cref="IDocumentPointerDataverseReader"/>
public sealed class DataverseWebApiDocumentPointerReader : IDocumentPointerDataverseReader
{
    internal const int PageSize = 500;

    private const string Api = "/api/data/v9.2/";

    private readonly HttpClient _httpClient;
    private readonly Func<string, TokenCredential> _credentialFactory;

    /// <summary>Production constructor (typed HttpClient registration in DocumentPointerSettingsModule).</summary>
    public DataverseWebApiDocumentPointerReader(HttpClient httpClient, IOptions<H11UserProvisioningOptions> options)
        : this(httpClient, options,
              tenantId => new DefaultAzureCredential(new DefaultAzureCredentialOptions { TenantId = tenantId }))
    {
    }

    /// <summary>Test seam constructor — injects the credential factory.</summary>
    internal DataverseWebApiDocumentPointerReader(
        HttpClient httpClient, IOptions<H11UserProvisioningOptions> options, Func<string, TokenCredential> credentialFactory)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(credentialFactory);
        _httpClient = httpClient;
        _credentialFactory = credentialFactory;
        _httpClient.Timeout = options.Value.DataverseRequestTimeout;
    }

    /// <inheritdoc/>
    public async Task<DocumentPointerAccessOutcome> ConfirmAccessAsync(
        string environmentUrl, string tenantId, CancellationToken cancellationToken)
    {
        try
        {
            var (env, token) = await SignInAsync(environmentUrl, tenantId, cancellationToken).ConfigureAwait(false);

            foreach (var column in new[] { DocumentPointerColumns.BoundItemId, DocumentPointerColumns.DriveId })
            {
                JsonElement attribute;
                try
                {
                    attribute = await GetAsync(new Uri(env,
                        $"{Api}EntityDefinitions(LogicalName='sprk_document')/Attributes(LogicalName='{column}')?$select=IsSecured"),
                        token, $"the metadata of sprk_document.{column}", cancellationToken).ConfigureAwait(false);
                }
                catch (ReadException ex) when (ex.Status == HttpStatusCode.NotFound)
                {
                    return new DocumentPointerAccessOutcome.NotConfirmed(
                        $"sprk_document.{column} does not exist (scripts/Set-DocumentRelocationSchema.ps1 creates it)");
                }
                if (!attribute.TryGetProperty("IsSecured", out var secured)
                    || secured.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    throw new ReadException($"The metadata of sprk_document.{column} has no boolean IsSecured.");
                }
                if (secured.ValueKind == JsonValueKind.False)
                {
                    return new DocumentPointerAccessOutcome.NotConfirmed(
                        $"sprk_document.{column} is not in its expected state (run scripts/Set-DocumentPointerFieldSecurity.ps1 " +
                        "-EnvironmentUrl <env> -BffApplicationIds <the BFF's application ids> -Verify)");
                }
            }

            var who = await GetAsync(new Uri(env, $"{Api}WhoAmI"), token, "the Worker's own user", cancellationToken).ConfigureAwait(false);
            if (!who.TryGetProperty("UserId", out var idElement) || !idElement.TryGetGuid(out var userId) || userId == Guid.Empty)
            {
                throw new ReadException("WhoAmI returned no user id.");
            }
            var roles = await GetAsync(new Uri(env,
                $"{Api}systemusers({userId:D})/systemuserroles_association?$select=roleid,_roletemplateid_value"),
                token, "the Worker's own roles", cancellationToken).ConfigureAwait(false);
            var isAdministrator = Rows(roles, "the Worker's own roles").Any(role =>
                role.TryGetProperty("_roletemplateid_value", out var template)
                && template.ValueKind == JsonValueKind.String
                && template.TryGetGuid(out var templateId)
                && templateId == SecureRecordSetupProcedure.SystemAdministratorRoleTemplateId);
            return isAdministrator
                ? new DocumentPointerAccessOutcome.Confirmed()
                : new DocumentPointerAccessOutcome.NotConfirmed(
                    "the provisioning Worker's own user does not directly hold System Administrator (PRQ-C-09)");
        }
        catch (Exception ex) when (Describe(ex, cancellationToken) is not null)
        {
            return new DocumentPointerAccessOutcome.Failure(Describe(ex, cancellationToken)!);
        }
    }

    /// <inheritdoc/>
    public async Task<DocumentPointerCountOutcome> CountAsync(
        string environmentUrl, string tenantId, CancellationToken cancellationToken)
    {
        try
        {
            var (env, token) = await SignInAsync(environmentUrl, tenantId, cancellationToken).ConfigureAwait(false);
            var next = new Uri(env,
                $"{Api}sprk_documents?$select={DocumentPointerColumns.ItemId},{DocumentPointerColumns.BoundItemId}" +
                $"&$filter={DocumentPointerColumns.ItemId}%20ne%20null&$count=true");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int rowsRead = 0, equal = 0, empty = 0, different = 0;
            long? reported = null;
            for (var pageNumber = 1; next is not null; pageNumber++)
            {
                var what = $"page {pageNumber} of the documents";
                if (!seen.Add(next.AbsoluteUri))
                {
                    throw new ReadException($"Reading {what} would repeat an earlier page.");
                }
                var page = await GetAsync(next, token, what, cancellationToken).ConfigureAwait(false);
                if (pageNumber == 1)
                {
                    if (!page.TryGetProperty("@odata.count", out var count) || !count.TryGetInt64(out var total) || total < 0)
                    {
                        throw new ReadException($"Reading {what} returned no row count, so a complete read cannot be shown.");
                    }
                    reported = total;
                }
                foreach (var row in Rows(page, what))
                {
                    rowsRead++;
                    // Trimmed and compared ordinally, as DocumentPointerBinding.Compare does.
                    var item = Text(row, DocumentPointerColumns.ItemId);
                    if (item.Length == 0)
                    {
                        continue;
                    }
                    var bound = Text(row, DocumentPointerColumns.BoundItemId);
                    if (bound.Length == 0)
                    {
                        empty++;
                    }
                    else if (string.Equals(bound, item, StringComparison.Ordinal))
                    {
                        equal++;
                    }
                    else
                    {
                        different++;
                    }
                }
                next = NextLink(page, env, what);
            }
            if (rowsRead < reported)
            {
                throw new ReadException($"The document read is incomplete: {rowsRead} row(s) of at least {reported}.");
            }
            return new DocumentPointerCountOutcome.Counted(
                new DocumentPointerCounts(equal + empty + different, equal, empty, different));
        }
        catch (Exception ex) when (Describe(ex, cancellationToken) is not null)
        {
            return new DocumentPointerCountOutcome.Failure(Describe(ex, cancellationToken)!);
        }
    }

    private async Task<(Uri Environment, AccessToken Token)> SignInAsync(string environmentUrl, string tenantId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        if (!Uri.TryCreate(environmentUrl, UriKind.Absolute, out var env) || env.Scheme != Uri.UriSchemeHttps)
        {
            throw new ReadException("The Dataverse environment URL is not an absolute https address.");
        }
        var token = await _credentialFactory(tenantId).GetTokenAsync(
            new TokenRequestContext([$"{env.GetLeftPart(UriPartial.Authority)}/.default"]), ct).ConfigureAwait(false);
        return (env, token);
    }

    private async Task<JsonElement> GetAsync(Uri uri, AccessToken token, string what, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Add("OData-Version", "4.0");
        request.Headers.Add("OData-MaxVersion", "4.0");
        request.Headers.TryAddWithoutValidation("Consistency", "Strong");
        request.Headers.TryAddWithoutValidation("Prefer", $"odata.maxpagesize={PageSize}");
        using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new ReadException($"Reading {what} failed: HTTP {(int)response.StatusCode}{ErrorCode(body)}.", response.StatusCode);
        }
        using var document = JsonDocument.Parse(body);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new ReadException($"Reading {what} returned no JSON object.");
        }
        return document.RootElement.Clone();
    }

    private static IEnumerable<JsonElement> Rows(JsonElement root, string what)
        => root.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray()
            : throw new ReadException($"Reading {what} returned no 'value' list.");

    /// <summary>The next page, or null on the last one. The token is only ever sent to the environment's own address.</summary>
    private static Uri? NextLink(JsonElement page, Uri env, string what)
    {
        if (!page.TryGetProperty("@odata.nextLink", out var link))
        {
            return null;
        }
        return link.ValueKind == JsonValueKind.String
               && Uri.TryCreate(link.GetString(), UriKind.Absolute, out var next)
               && Uri.Compare(next, env, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0
            ? next
            : throw new ReadException($"Reading {what} returned a next-page link that cannot be followed.");
    }

    private static string Text(JsonElement row, string column)
        => row.TryGetProperty(column, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!.Trim()
            : string.Empty;

    /// <summary>The Dataverse error code (a hex number), never the message, which can name a record.</summary>
    private static string ErrorCode(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String
                && code.GetString() is { Length: > 0 and <= 16 } text && text.All(char.IsAsciiLetterOrDigit))
            {
                return $" ({text})";
            }
        }
        catch (JsonException)
        {
            // No JSON error body: the status says enough.
        }
        return string.Empty;
    }

    /// <summary>The diagnostic for a read fault, or null for the caller's own cancellation (which must propagate).</summary>
    private static string? Describe(Exception ex, CancellationToken ct) => ex switch
    {
        ReadException read => read.Message,
        OperationCanceledException => ct.IsCancellationRequested ? null : "A Dataverse read timed out.",
        JsonException => "A Dataverse read returned text that is not complete JSON.",
        _ => $"A Dataverse read failed: {ex.GetType().Name}.",
    };

    private sealed class ReadException(string message, HttpStatusCode? status = null) : Exception(message)
    {
        public HttpStatusCode? Status { get; } = status;
    }
}
