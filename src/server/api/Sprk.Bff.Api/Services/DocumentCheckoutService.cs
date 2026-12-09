using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Azure.Core;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;

namespace Sprk.Bff.Api.Services;

/// <summary>
/// Service for document checkout/checkin operations.
/// Coordinates between Dataverse (version tracking) and SharePoint Embedded (file access).
/// </summary>
public class DocumentCheckoutService
{
    private readonly HttpClient _httpClient;
    private readonly SpeFileStore _speFileStore;
    private readonly ILogger<DocumentCheckoutService> _logger;
    private readonly string _dataverseApiUrl;
    private readonly TokenCredential _credential;
    private readonly Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver _ownership;

    /// <summary>
    /// Verifies a row's pointer before an app-only preview/edit URL is minted from it (unified-access-control-r2
    /// task 166 r1, owner round 21 item 1b): such a URL hands out the file's content, exactly like a download.
    /// </summary>
    private readonly RecordContainerResolver _containerResolver;
    private AccessToken? _currentToken;

    /// <summary>Whether <c>sprk_modifiedbyperson</c> exists in this environment (GitHub #3677); shared process-wide by default.</summary>
    private readonly Spaarke.Dataverse.DocumentModifierPersonAvailability _modifierColumn;

    // Dataverse entity set names
    private const string DocumentEntitySet = "sprk_documents";
    private const string FileVersionEntitySet = "sprk_fileversions";

    // State codes matching Dataverse schema
    private const int StateActive = 0;
    private const int StateInactive = 1;

    // Status codes matching Dataverse schema
    private const int StatusCheckedOut = 1;       // State: Active
    private const int StatusCheckedIn = 659490001; // State: Active
    private const int StatusDiscarded = 2;        // State: Inactive

    // The 7-argument form stays (a separate overload, not an optional parameter) so a test double that constructs this class by
    // position (Moq's Mock<DocumentCheckoutService>(args...)) keeps working; it uses the process-wide column latch.
    public DocumentCheckoutService(
        HttpClient httpClient,
        SpeFileStore speFileStore,
        IConfiguration configuration,
        TokenCredential credential,
        Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver ownership,
        ILogger<DocumentCheckoutService> logger,
        RecordContainerResolver containerResolver)
        : this(httpClient, speFileStore, configuration, credential, ownership, logger, containerResolver,
            Spaarke.Dataverse.DocumentModifierPersonAvailability.Shared)
    {
    }

    // internal on purpose: the typed-client factory (ActivatorUtilities) only considers public constructors, so DI keeps using the
    // 7-argument one and never needs the availability type registered. Tests reach this one through InternalsVisibleTo.
    internal DocumentCheckoutService(
        HttpClient httpClient,
        SpeFileStore speFileStore,
        IConfiguration configuration,
        TokenCredential credential,
        Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver ownership,
        ILogger<DocumentCheckoutService> logger,
        RecordContainerResolver containerResolver,
        Spaarke.Dataverse.DocumentModifierPersonAvailability modifierColumn)
    {
        _modifierColumn = modifierColumn ?? throw new ArgumentNullException(nameof(modifierColumn));
        _httpClient = httpClient;
        _speFileStore = speFileStore;
        _logger = logger;
        _credential = credential;
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _containerResolver = containerResolver ?? throw new ArgumentNullException(nameof(containerResolver));

        var dataverseUrl = configuration["Dataverse:ServiceUrl"]
            ?? configuration["Dataverse:EnvironmentUrl"]
            ?? throw new InvalidOperationException("Dataverse:ServiceUrl or Dataverse:EnvironmentUrl configuration is required");

        _dataverseApiUrl = $"{dataverseUrl.TrimEnd('/')}/api/data/v9.2/";

        _httpClient.BaseAddress = new Uri(_dataverseApiUrl);
        _httpClient.DefaultRequestHeaders.Add("OData-MaxVersion", "4.0");
        _httpClient.DefaultRequestHeaders.Add("OData-Version", "4.0");
        _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    private async Task EnsureAuthenticatedAsync(CancellationToken ct = default)
    {
        if (_currentToken == null || _currentToken.Value.ExpiresOn <= DateTimeOffset.UtcNow.AddMinutes(5))
        {
            var scope = $"{_dataverseApiUrl.Replace("/api/data/v9.2/", "")}/.default";
            _currentToken = await _credential.GetTokenAsync(
                new TokenRequestContext(new[] { scope }), ct);

            _httpClient.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", _currentToken.Value.Token);

            _logger.LogDebug("Refreshed Dataverse access token for checkout service");
        }
    }

    /// <summary>
    /// Check out a document for editing.
    /// Creates a new FileVersion record and locks the document.
    /// </summary>
    public async Task<CheckoutResult> CheckoutAsync(
        Guid documentId,
        ClaimsPrincipal user,
        string correlationId,
        CancellationToken ct = default)
    {
        await EnsureAuthenticatedAsync(ct);

        var azureAdOid = GetUserId(user);
        var userName = GetUserName(user);
        var userEmail = GetUserEmail(user);

        _logger.LogInformation(
            "Checkout requested for document {DocumentId} by user {AzureAdOid} [{CorrelationId}]",
            documentId, azureAdOid, correlationId);

        // Map Azure AD OID to Dataverse systemuserid
        var dataverseUserId = await LookupDataverseUserIdAsync(azureAdOid, ct);
        if (!dataverseUserId.HasValue)
        {
            _logger.LogError("Cannot checkout: User {AzureAdOid} not found in Dataverse", azureAdOid);
            throw new InvalidOperationException($"User not found in Dataverse. Azure AD OID: {azureAdOid}");
        }

        var userId = dataverseUserId.Value;

        // 1. Get document and check current status
        var document = await GetDocumentAsync(documentId, ct);
        if (document == null)
        {
            return CheckoutResult.NotFound(correlationId);
        }

        _logger.LogInformation(
            "Document {DocumentId} retrieved. Name='{DocumentName}', DriveId='{DriveId}', ItemId='{ItemId}'",
            documentId, document.DocumentName, document.DriveId, document.ItemId);

        // 2. Check if already checked out
        if (document.IsCheckedOut)
        {
            // Allow re-checkout by same user (idempotent)
            if (document.CheckedOutById == userId)
            {
                _logger.LogInformation(
                    "Document {DocumentId} already checked out by same user, returning existing checkout",
                    documentId);

                string existingEditUrl = "";
                try
                {
                    existingEditUrl = await GetEditUrlAsync(documentId, document.DriveId, document.ItemId, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to get edit URL for already-checked-out document {DocumentId}", documentId);
                }

                return CheckoutResult.Success(
                    new CheckoutResponse(
                        Success: true,
                        CheckedOutBy: new CheckoutUserInfo(userId, userName, userEmail),
                        CheckedOutAt: document.CheckedOutAt ?? DateTime.UtcNow,
                        EditUrl: existingEditUrl,
                        DesktopUrl: GetDesktopUrl(document.DriveId, document.ItemId, document.FileName),
                        FileVersionId: document.CurrentVersionId ?? Guid.Empty,
                        VersionNumber: document.VersionNumber,
                        CorrelationId: correlationId
                    ),
                    correlationId
                );
            }

            // Locked by another user - return conflict
            _logger.LogWarning(
                "Document {DocumentId} is checked out by another user {CheckedOutBy}",
                documentId, document.CheckedOutByName);

            return CheckoutResult.Conflict(
                new DocumentLockedError(
                    Error: "document_locked",
                    Detail: $"Document is checked out by {document.CheckedOutByName} since {document.CheckedOutAt:g}",
                    CheckedOutBy: new CheckoutUserInfo(
                        document.CheckedOutById ?? Guid.Empty,
                        document.CheckedOutByName ?? "Unknown",
                        null
                    ),
                    CheckedOutAt: document.CheckedOutAt
                ),
                correlationId
            );
        }

        // 3. Create new FileVersion record
        var newVersionNumber = document.VersionNumber + 1;
        var now = DateTime.UtcNow;

        var fileVersionId = await CreateFileVersionAsync(
            documentId,
            userId,
            newVersionNumber,
            now,
            ct
        );

        // 4. Update Document with checkout status
        await UpdateDocumentCheckoutStatusAsync(
            documentId,
            userId,
            now,
            newVersionNumber,
            fileVersionId,
            ct
        );

        // 5. Get edit URL from SharePoint (non-critical - checkout succeeds without it)
        string editUrl = "";
        try
        {
            editUrl = await GetEditUrlAsync(documentId, document.DriveId, document.ItemId, ct);
        }
        catch (Exception ex)
        {
            // Log but don't fail checkout - the Dataverse state update is what matters
            _logger.LogWarning(ex, "Failed to get edit URL for document {DocumentId}, checkout will succeed without it", documentId);
        }

        var desktopUrl = GetDesktopUrl(document.DriveId, document.ItemId, document.FileName);

        _logger.LogInformation(
            "Document {DocumentId} checked out successfully. FileVersion: {FileVersionId}, Version: {VersionNumber}, HasEditUrl: {HasEditUrl}",
            documentId, fileVersionId, newVersionNumber, !string.IsNullOrEmpty(editUrl));

        return CheckoutResult.Success(
            new CheckoutResponse(
                Success: true,
                CheckedOutBy: new CheckoutUserInfo(userId, userName, userEmail),
                CheckedOutAt: now,
                EditUrl: editUrl,
                DesktopUrl: desktopUrl,
                FileVersionId: fileVersionId,
                VersionNumber: newVersionNumber,
                CorrelationId: correlationId
            ),
            correlationId
        );
    }

    /// <summary>
    /// Check in a document, releasing the lock and creating a committed version.
    /// </summary>
    public async Task<CheckInResult> CheckInAsync(
        Guid documentId,
        string? comment,
        ClaimsPrincipal user,
        string correlationId,
        CancellationToken ct = default)
    {
        await EnsureAuthenticatedAsync(ct);

        var azureAdOid = GetUserId(user);

        _logger.LogInformation(
            "Check-in requested for document {DocumentId} by user {AzureAdOid} [{CorrelationId}]",
            documentId, azureAdOid, correlationId);

        // Map Azure AD OID to Dataverse systemuserid
        var dataverseUserId = await LookupDataverseUserIdAsync(azureAdOid, ct);
        if (!dataverseUserId.HasValue)
        {
            _logger.LogError("Cannot check-in: User {AzureAdOid} not found in Dataverse", azureAdOid);
            throw new InvalidOperationException($"User not found in Dataverse. Azure AD OID: {azureAdOid}");
        }

        var userId = dataverseUserId.Value;

        // 1. Get document and verify checkout
        var document = await GetDocumentAsync(documentId, ct);
        if (document == null)
        {
            return CheckInResult.NotFound(correlationId);
        }

        if (!document.IsCheckedOut)
        {
            return CheckInResult.NotCheckedOut(correlationId);
        }

        // 2. Update FileVersion record with check-in info
        if (document.CurrentVersionId.HasValue)
        {
            await UpdateFileVersionCheckInAsync(
                document.CurrentVersionId.Value,
                userId,
                comment,
                document.FileSize,
                ct
            );
        }

        // 3. Clear checkout status on Document and set CheckedInBy
        await ClearDocumentCheckoutStatusAsync(documentId, userId, ct);

        // 4. Get preview URL (non-critical - don't fail check-in if this fails)
        string previewUrl = "";
        try
        {
            previewUrl = await GetPreviewUrlAsync(documentId, document.DriveId, document.ItemId, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to get preview URL after check-in for document {DocumentId}", documentId);
        }

        // 5. Re-indexing is triggered in the endpoint after successful check-in
        // See DocumentOperationsEndpoints.CheckInDocument for job enqueueing
        var aiTriggered = false; // Set to true by endpoint after enqueueing job

        _logger.LogInformation(
            "Document {DocumentId} checked in successfully. Version: {VersionNumber}",
            documentId, document.VersionNumber);

        // Build file info for potential re-indexing
        DocumentFileInfo? fileInfo = null;
        if (!string.IsNullOrEmpty(document.DriveId) && !string.IsNullOrEmpty(document.ItemId))
        {
            fileInfo = new DocumentFileInfo(
                DriveId: document.DriveId,
                ItemId: document.ItemId,
                FileName: document.FileName ?? document.DocumentName ?? "unknown",
                DocumentId: documentId
            );
        }

        return new SuccessCheckInResult(
            new CheckInResponse(
                Success: true,
                VersionNumber: document.VersionNumber,
                VersionComment: comment,
                PreviewUrl: previewUrl,
                AiAnalysisTriggered: aiTriggered,
                CorrelationId: correlationId
            ),
            correlationId
        )
        {
            FileInfo = fileInfo
        };
    }

    /// <summary>
    /// Discard checkout without saving changes.
    /// </summary>
    public async Task<DiscardResult> DiscardAsync(
        Guid documentId,
        ClaimsPrincipal user,
        string correlationId,
        CancellationToken ct = default)
    {
        await EnsureAuthenticatedAsync(ct);

        var azureAdOid = GetUserId(user);

        _logger.LogInformation(
            "Discard requested for document {DocumentId} by user {AzureAdOid} [{CorrelationId}]",
            documentId, azureAdOid, correlationId);

        // Map Azure AD OID to Dataverse systemuserid
        var dataverseUserId = await LookupDataverseUserIdAsync(azureAdOid, ct);
        if (!dataverseUserId.HasValue)
        {
            _logger.LogError("Cannot discard: User {AzureAdOid} not found in Dataverse", azureAdOid);
            throw new InvalidOperationException($"User not found in Dataverse. Azure AD OID: {azureAdOid}");
        }

        var userId = dataverseUserId.Value;

        // 1. Get document and verify checkout
        var document = await GetDocumentAsync(documentId, ct);
        if (document == null)
        {
            return DiscardResult.NotFound(correlationId);
        }

        if (!document.IsCheckedOut)
        {
            return DiscardResult.NotCheckedOut(correlationId);
        }

        // Only allow discard by the user who checked out (or admin - future)
        if (document.CheckedOutById != userId)
        {
            return DiscardResult.NotAuthorized(correlationId);
        }

        // 2. Update FileVersion record to Discarded status (Inactive state)
        if (document.CurrentVersionId.HasValue)
        {
            try
            {
                await UpdateFileVersionStatusAsync(
                    document.CurrentVersionId.Value,
                    StatusDiscarded,
                    StateInactive,  // Discarded is in Inactive state
                    ct
                );
            }
            catch (Exception ex)
            {
                // Log but don't fail - the Document status clear is what matters
                _logger.LogWarning(ex, "Failed to update FileVersion status to Discarded for {FileVersionId}. " +
                    "This may indicate StatusDiscarded ({StatusCode}) is not a valid status option.",
                    document.CurrentVersionId.Value, StatusDiscarded);
            }
        }

        // 3. Clear checkout status on Document (no checkin info for discard)
        await ClearDocumentCheckoutStatusAsync(documentId, null, ct);

        // 4. Get preview URL (non-critical - don't fail discard if this fails)
        string previewUrl = "";
        try
        {
            previewUrl = await GetPreviewUrlAsync(documentId, document.DriveId, document.ItemId, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to get preview URL after discard for document {DocumentId}", documentId);
        }

        _logger.LogInformation(
            "Document {DocumentId} checkout discarded",
            documentId);

        return DiscardResult.Success(
            new DiscardResponse(
                Success: true,
                Message: "Checkout discarded. Document reverted to last committed version.",
                PreviewUrl: previewUrl,
                CorrelationId: correlationId
            ),
            correlationId
        );
    }

    /// <summary>
    /// Refresh the heartbeat timestamp for a document checked out by the calling user
    /// (Spaarke Compose R1 — Spike #3 §4.2).
    ///
    /// <para>
    /// Used by the Compose editor's 3-min sliding heartbeat (visibility-gated) to keep
    /// a Dataverse-side lock alive. The companion <c>StaleCheckoutSweeperHostedService</c>
    /// releases locks whose <c>sprk_lastheartbeatutc</c> is older than the 15-min stale
    /// threshold (giving a ≤17-min orphan-lock ceiling: 15 + 2-min scan interval).
    /// </para>
    ///
    /// <para>
    /// <b>Same-user guard</b>: only refreshes if the calling user is the current lock
    /// holder (`_sprk_checkedoutby_value == caller's systemuserid`). Cross-user heartbeats
    /// return <c>false</c> with no Dataverse write — this prevents a misbehaving (or
    /// malicious) client from refreshing someone else's lock indefinitely.
    /// </para>
    /// </summary>
    /// <param name="documentId">The Dataverse <c>sprk_document</c> id.</param>
    /// <param name="user">The calling user's ClaimsPrincipal.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>
    /// <c>true</c> if the heartbeat was applied (caller owns active checkout);
    /// <c>false</c> if the document doesn't exist, isn't checked out, or is held by
    /// another user. Callers should treat <c>false</c> as 404-equivalent at the
    /// endpoint surface.
    /// </returns>
    public async Task<bool> RefreshHeartbeatAsync(
        Guid documentId,
        ClaimsPrincipal user,
        CancellationToken ct = default)
    {
        await EnsureAuthenticatedAsync(ct);

        var azureAdOid = GetUserId(user);
        var dataverseUserId = await LookupDataverseUserIdAsync(azureAdOid, ct);
        if (!dataverseUserId.HasValue)
        {
            _logger.LogWarning(
                "Heartbeat refused: Azure AD OID {AzureAdOid} not mapped to a Dataverse user",
                azureAdOid);
            return false;
        }

        var document = await GetDocumentAsync(documentId, ct);
        if (document == null)
        {
            _logger.LogDebug(
                "Heartbeat refused: document {DocumentId} not found",
                documentId);
            return false;
        }

        if (!document.IsCheckedOut)
        {
            _logger.LogDebug(
                "Heartbeat refused: document {DocumentId} is not checked out",
                documentId);
            return false;
        }

        // Same-user guard — only the lock holder may refresh heartbeat (Spike #3 §4.2).
        if (document.CheckedOutById != dataverseUserId.Value)
        {
            _logger.LogWarning(
                "Heartbeat refused: document {DocumentId} held by {LockHolderId} but caller is {CallerId}",
                documentId, document.CheckedOutById, dataverseUserId.Value);
            return false;
        }

        var payload = new Dictionary<string, object?>
        {
            ["sprk_lastheartbeatutc"] = DateTime.UtcNow.ToString("o"),
        };

        var response = await _httpClient.PatchAsJsonAsync(
            $"{DocumentEntitySet}({documentId})",
            payload,
            ct);

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(ct);
            _logger.LogError(
                "Heartbeat PATCH failed for document {DocumentId}: {StatusCode}. Response: {ErrorBody}",
                documentId, response.StatusCode, errorBody);
            return false;
        }

        _logger.LogDebug(
            "Heartbeat refreshed for document {DocumentId} held by user {UserId}",
            documentId, dataverseUserId.Value);

        return true;
    }

    /// <summary>
    /// Get checkout status for a document.
    /// </summary>
    public async Task<CheckoutStatusInfo?> GetCheckoutStatusAsync(
        Guid documentId,
        ClaimsPrincipal user,
        CancellationToken ct = default)
    {
        await EnsureAuthenticatedAsync(ct);

        var document = await GetDocumentAsync(documentId, ct);
        if (document == null)
        {
            return null;
        }

        // Map Azure AD OID to Dataverse systemuserid for comparison
        var azureAdOid = GetUserId(user);
        var currentUserId = await LookupDataverseUserIdAsync(azureAdOid, ct);

        return new CheckoutStatusInfo(
            IsCheckedOut: document.IsCheckedOut,
            CheckedOutBy: document.IsCheckedOut
                ? new CheckoutUserInfo(
                    document.CheckedOutById ?? Guid.Empty,
                    document.CheckedOutByName ?? "Unknown",
                    null)
                : null,
            CheckedOutAt: document.CheckedOutAt,
            IsCurrentUser: currentUserId.HasValue && document.CheckedOutById == currentUserId.Value
        );
    }

    /// <summary>
    /// Scan for documents whose checkout heartbeat has gone stale
    /// (Spaarke Compose R1 — Spike #3 §4.3 stale-lock sweeper helper).
    ///
    /// <para>
    /// Returns candidates where <c>sprk_checkedoutdate</c> is set AND
    /// <c>sprk_lastheartbeatutc</c> is either NULL or older than <paramref name="cutoffUtc"/>.
    /// The NULL case catches legacy or pre-heartbeat checkouts that have never received
    /// a refresh; the &lt;cutoff case catches Compose sessions whose client stopped
    /// heartbeating (browser closed, tab backgrounded past threshold, network loss).
    /// </para>
    ///
    /// <para>
    /// Caller is the <c>StaleCheckoutSweeperHostedService</c> running under the BFF's
    /// managed identity. It iterates the returned ids and calls
    /// <see cref="ReleaseCheckoutSystemAsync"/> to release each stale lock.
    /// </para>
    /// </summary>
    /// <param name="cutoffUtc">Documents whose last heartbeat is &lt; this value are stale.</param>
    /// <param name="maxRows">Cap per scan iteration to bound per-scan cost (default 100).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>List of stale candidate ids; empty if none.</returns>
    public virtual async Task<IReadOnlyList<Guid>> GetStaleCheckedOutDocumentsAsync(
        DateTime cutoffUtc,
        int maxRows,
        CancellationToken ct = default)
    {
        if (maxRows <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRows), "maxRows must be positive");
        }

        await EnsureAuthenticatedAsync(ct);

        // Compose filter: checked out (date set) AND heartbeat stale or null.
        // OData allows "lastheartbeatutc eq null or lastheartbeatutc lt {cutoff}".
        var cutoffIso = cutoffUtc.ToString("o");
        var url = $"{DocumentEntitySet}?$select=sprk_documentid" +
                  $"&$filter=sprk_checkedoutdate ne null and " +
                  $"(sprk_lastheartbeatutc eq null or sprk_lastheartbeatutc lt {cutoffIso})" +
                  $"&$top={maxRows}";

        try
        {
            var response = await _httpClient.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                _logger.LogError(
                    "Stale-checkout probe failed: {StatusCode} {Body}",
                    response.StatusCode, body);
                return Array.Empty<Guid>();
            }

            var data = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            if (!data.TryGetProperty("value", out var values) || values.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<Guid>();
            }

            var ids = new List<Guid>(values.GetArrayLength());
            foreach (var row in values.EnumerateArray())
            {
                if (row.TryGetProperty("sprk_documentid", out var idProp) &&
                    idProp.ValueKind == JsonValueKind.String &&
                    Guid.TryParse(idProp.GetString(), out var id))
                {
                    ids.Add(id);
                }
            }

            return ids;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Stale-checkout probe threw: cutoff={CutoffUtc}", cutoffUtc);
            return Array.Empty<Guid>();
        }
    }

    /// <summary>
    /// Release a checkout under SYSTEM identity (called by the stale-lock sweeper —
    /// Spaarke Compose R1 Spike #3 §4.3).
    ///
    /// <para>
    /// Differs from <see cref="DiscardAsync"/> in two ways: (1) no <c>ClaimsPrincipal</c>
    /// required — the sweeper runs under MI and has no user context; (2) no
    /// authorization check against <c>CheckedOutById</c> — the sweeper is implicitly
    /// authorized to release any stale lock by virtue of the heartbeat being expired.
    /// </para>
    ///
    /// <para>
    /// Functionally equivalent to <c>DiscardAsync</c> minus the same-user check:
    /// clears <c>sprk_checkedoutdate</c>, disassociates <c>sprk_CheckedOutBy</c>,
    /// clears <c>sprk_lastheartbeatutc</c>, and marks the open <c>sprk_fileversion</c>
    /// row as Discarded.
    /// </para>
    /// </summary>
    /// <param name="documentId">Document to release.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns><c>true</c> if release succeeded; <c>false</c> if doc gone / not checked out.</returns>
    public virtual async Task<bool> ReleaseCheckoutSystemAsync(
        Guid documentId,
        CancellationToken ct = default)
    {
        await EnsureAuthenticatedAsync(ct);

        var document = await GetDocumentAsync(documentId, ct);
        if (document == null)
        {
            _logger.LogDebug("Stale-release skip: document {DocumentId} not found", documentId);
            return false;
        }

        if (!document.IsCheckedOut)
        {
            _logger.LogDebug(
                "Stale-release skip: document {DocumentId} not checked out (already released)",
                documentId);
            return false;
        }

        // 1. Mark open FileVersion as Discarded (best-effort — Document clear is what matters).
        if (document.CurrentVersionId.HasValue)
        {
            try
            {
                await UpdateFileVersionStatusAsync(
                    document.CurrentVersionId.Value,
                    StatusDiscarded,
                    StateInactive,
                    ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Stale-release: failed to mark FileVersion {FileVersionId} discarded; continuing",
                    document.CurrentVersionId.Value);
            }
        }

        // 2. Clear checkout fields + lastheartbeatutc + disassociate lookup.
        // ClearDocumentCheckoutStatusAsync already handles sprk_checkedoutdate + lookup;
        // we add lastheartbeatutc=null in a separate PATCH to keep that method untouched.
        await ClearDocumentCheckoutStatusAsync(documentId, checkInUserId: null, ct);

        // Clear the heartbeat column so the next checkout starts with a fresh slate.
        var clearHeartbeatPayload = new Dictionary<string, object?>
        {
            ["sprk_lastheartbeatutc"] = null,
        };
        var resp = await _httpClient.PatchAsJsonAsync(
            $"{DocumentEntitySet}({documentId})",
            clearHeartbeatPayload,
            ct);
        if (!resp.IsSuccessStatusCode)
        {
            // Best-effort — the lock is already cleared above; log and continue.
            var body = await resp.Content.ReadAsStringAsync(ct);
            _logger.LogWarning(
                "Stale-release: failed to clear sprk_lastheartbeatutc for {DocumentId}: {StatusCode} {Body}",
                documentId, resp.StatusCode, body);
        }

        _logger.LogInformation(
            "Stale checkout released for document {DocumentId} (previously held by {LockHolderId})",
            documentId, document.CheckedOutById);

        return true;
    }

    /// <summary>
    /// Delete a document (both SPE file and Dataverse record).
    /// </summary>
    /// <remarks>
    /// <para><b>No caller-identity parameter, by contrast with every sibling.</b>
    /// <c>CheckoutAsync</c>, <c>CheckInAsync</c>, <c>DiscardAsync</c> and
    /// <c>GetCheckoutStatusAsync</c> all take a <c>ClaimsPrincipal</c>; this one does not, and the
    /// delete itself runs app-only. Authorization for <c>DELETE /api/documents/{documentId}</c>
    /// therefore lives ENTIRELY in the endpoint filter
    /// (<c>AddDocumentAuthorizationFilter("delete")</c>, finding C2, task 022) — there is no
    /// defence in depth here. Any NEW call-site that reaches this method without that filter is
    /// an unauthenticated destroy path.</para>
    /// <para><b>File policy</b> (R3 ISS-004, #1650; owner decision 2026-10-22): the internal route uses
    /// <see cref="DocumentFileDeletePolicy.VerifiedFileFirstKeepRowOnFailure"/>, the same as the external delete-own
    /// route. If the SPE file cannot be deleted or its pointer verified, the Dataverse row is KEPT and the result is
    /// <see cref="FileNotDeletedDeleteResult"/> (503 retryable, or 409 for a refused pointer), so a transient Graph
    /// failure can no longer orphan the file. A file that is already gone counts as deleted, so a retry succeeds.</para>
    /// </remarks>
    // `virtual` per ADR-038 §4 (substitution seam), added by task 022 for the same reason task 009
    // made UpdateTodoAsync virtual: the C2 gate is only meaningfully verifiable if a test can assert
    // the destroy DID NOT HAPPEN. A 403 assertion alone would pass even if the delete were issued
    // first, and this method destroys the SPE file as well as the row.
    public virtual Task<DeleteResult> DeleteAsync(
        Guid documentId,
        string correlationId,
        CancellationToken ct = default)
        => DeleteCoreAsync(documentId, correlationId, DocumentFileDeletePolicy.VerifiedFileFirstKeepRowOnFailure, ct);

    /// <summary>
    /// Delete a document (both SPE file and Dataverse record) under an explicit <see cref="DocumentFileDeletePolicy"/>.
    /// </summary>
    /// <remarks>
    /// <para>The SAME delete as <see cref="DeleteAsync(Guid, string, CancellationToken)"/> (one implementation,
    /// <see cref="DeleteCoreAsync"/>): checkout lock, then the SPE file through <see cref="SpeFileStore"/> (app-only,
    /// <c>SpeContainerOwnershipGuard</c>), then the row. The policy changes only what happens when the FILE cannot be
    /// deleted. Both production routes now pass
    /// <see cref="DocumentFileDeletePolicy.VerifiedFileFirstKeepRowOnFailure"/>: the external delete-own route
    /// (spaarke-SPA-external-access-platform-r3 task 032, FR-26) and, through the three-argument overload, the internal
    /// route (R3 ISS-004). <see cref="DocumentFileDeletePolicy.BestEffort"/> has no remaining production caller.</para>
    /// <para>Like the three-argument overload this performs NO authorization: its caller decides who may delete.</para>
    /// </remarks>
    // `virtual` for the same ADR-038 §4 substitution reason as the three-argument overload.
    public virtual Task<DeleteResult> DeleteAsync(
        Guid documentId,
        string correlationId,
        DocumentFileDeletePolicy filePolicy,
        CancellationToken ct = default)
        => DeleteCoreAsync(documentId, correlationId, filePolicy, ct);

    private async Task<DeleteResult> DeleteCoreAsync(
        Guid documentId,
        string correlationId,
        DocumentFileDeletePolicy filePolicy,
        CancellationToken ct)
    {
        await EnsureAuthenticatedAsync(ct);

        _logger.LogInformation(
            "Delete requested for document {DocumentId} [{CorrelationId}]",
            documentId, correlationId);

        // 1. Get document and verify not checked out
        var document = await GetDocumentAsync(documentId, ct);
        if (document == null)
        {
            return DeleteResult.NotFound(correlationId);
        }

        if (document.IsCheckedOut)
        {
            _logger.LogWarning(
                "Cannot delete document {DocumentId} - checked out by {CheckedOutBy}",
                documentId, document.CheckedOutByName);

            return DeleteResult.CheckedOut(
                new DocumentLockedError(
                    Error: "document_locked",
                    Detail: $"Cannot delete document. It is checked out by {document.CheckedOutByName}.",
                    CheckedOutBy: new CheckoutUserInfo(
                        document.CheckedOutById ?? Guid.Empty,
                        document.CheckedOutByName ?? "Unknown",
                        null),
                    CheckedOutAt: document.CheckedOutAt
                ),
                correlationId
            );
        }

        // 1b. A document that still has child documents is refused BEFORE anything is deleted (unified-access-control-r2
        // task 188 slice D, owner round 111 item 3). sprk_document_ParentDocument is Delete = Restrict, so Dataverse would
        // refuse the row anyway, but only AFTER step 2 had deleted the file. A failed read throws here, before any delete
        // (fail closed), exactly as the document read above does.
        var childCount = await CountChildDocumentsAsync(documentId, ct);
        if (childCount > 0)
        {
            _logger.LogInformation(
                "Delete refused for document {DocumentId}: {ChildCount} child document(s) still name it as parent [{CorrelationId}]",
                documentId, childCount, correlationId);
            return new HasChildDocumentsDeleteResult(childCount, correlationId);
        }

        // 1c. ebilling-r1 task 094 (ontology-r1 088 gate F1; procedure-and-file-model 5.2; owner EB-D-166: blocking is correct): a
        // Stored File copied from this document (sprk_storedfile.sprk_sourcedocument, Delete = Restrict) refuses the row the same
        // way, so it is checked here too, before the file is touched - with its own code (fix round F1-c): it is an invoice's
        // source, not a parent of child documents, and deleting other documents first would not help.
        var copyCount = await CountStoredFileCopiesAsync(documentId, ct);
        if (copyCount > 0)
        {
            _logger.LogInformation(
                "Delete refused for document {DocumentId}: {CopyCount} Stored File copies name it as their source [{CorrelationId}]",
                documentId, copyCount, correlationId);
            return new InvoiceSourceDeleteResult(correlationId);
        }

        // 2. Delete file from SPE first. fileGone records whether the row's file is gone after this step (deleted now or
        // already missing), for the step-3 Restrict refusal below (task 188 slice D).
        var fileGone = false;
        if (filePolicy == DocumentFileDeletePolicy.VerifiedFileFirstKeepRowOnFailure)
        {
            // Task 032 (FR-26): the file must be gone before the row goes. Any failure here KEEPS the row, so a later
            // step can never leave a row whose file was not deleted, and the caller is told.
            var fileRefusal = await DeleteFileOrRefuseAsync(documentId, document, correlationId, ct);
            if (fileRefusal is not null)
            {
                return fileRefusal;
            }

            fileGone = !string.IsNullOrEmpty(document.DriveId) && !string.IsNullOrEmpty(document.ItemId);
        }
        else
        {
            // BestEffort (no production caller since R3 ISS-004): a file that cannot be deleted is logged, and the row goes.
            try
            {
                if (!string.IsNullOrEmpty(document.DriveId) && !string.IsNullOrEmpty(document.ItemId))
                {
                    var deleted = await _speFileStore.DeleteFileAsync(document.DriveId, document.ItemId, ct);
                    fileGone = true;
                    if (!deleted)
                    {
                        _logger.LogWarning(
                            "SPE file not found for document {DocumentId} (may already be deleted)",
                            documentId);
                    }
                    else
                    {
                        _logger.LogInformation(
                            "SPE file deleted for document {DocumentId}",
                            documentId);
                    }
                }
            }
            catch (Exception ex)
            {
                // Log but continue - file might already be deleted
                _logger.LogWarning(ex,
                    "Failed to delete SPE file for document {DocumentId} - continuing with Dataverse deletion",
                    documentId);
            }
        }

        // 3. Delete Dataverse record (cascade should handle FileVersions)
        try
        {
            var deleteUrl = $"{DocumentEntitySet}({documentId})";
            var response = await _httpClient.DeleteAsync(deleteUrl, ct);

            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return DeleteResult.NotFound(correlationId);
            }

            // Task 188 slice D: a child document created after step 1b (the email pipeline writing attachments) makes
            // Dataverse's Restrict refuse the row. The file step has already run and is not undone (file before row is
            // deliberate: a row deleted before its file would leave an unreachable file), so the row is kept and the
            // caller gets the same 409 as the pre-check, not a 500. Matched on the error code, never the message.
            if (!response.IsSuccessStatusCode
                && IsCannotDeleteDueToAssociation(
                    Sprk.Bff.Api.Infrastructure.ExternalAccess.DataverseContactIdentityStore.ErrorCodeOf(
                        await response.Content.ReadAsStringAsync(ct))))
            {
                _logger.LogWarning(
                    "Dataverse refused the row delete of document {DocumentId} ({ErrorCode} CannotDeleteDueToAssociation): a "
                    + "child document was created after the child check. The row is kept; file already gone: {FileGone} "
                    + "[{CorrelationId}]",
                    documentId, CannotDeleteDueToAssociationCode, fileGone, correlationId);
                return new HasChildDocumentsDeleteResult(null, correlationId, fileGone);
            }

            response.EnsureSuccessStatusCode();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to delete Dataverse record for document {DocumentId}", documentId);
            return DeleteResult.Failed(ex.Message, correlationId);
        }

        _logger.LogInformation(
            "Document {DocumentId} deleted successfully [{CorrelationId}]",
            documentId, correlationId);

        return DeleteResult.Success(
            new DeleteDocumentResponse(
                Success: true,
                Message: "Document deleted successfully.",
                CorrelationId: correlationId
            ),
            correlationId
        );
    }

    #region Private Methods

    /// <summary>
    /// The <see cref="DocumentFileDeletePolicy.VerifiedFileFirstKeepRowOnFailure"/> file step (task 032, FR-26): verify
    /// the row's pointer, then delete the file app-only. <see langword="null"/> means the row may now be deleted; any
    /// other value is the result to return with the row KEPT.
    /// </summary>
    /// <remarks>
    /// <para><b>The pointer is verified first</b> (<see cref="RecordContainerResolver.VerifyDocumentPointerForDeleteAsync"/>:
    /// the rule every app-only download runs, with a fault told apart from a refusal). A destroy that follows the row's
    /// pointer as the application is at least as consequential as a download: an item id re-pointed outside the BFF must
    /// not make this delete another file.</para>
    /// <para><b>A row with no pointer has no file</b> to delete; the row may go.</para>
    /// <para><b>An item already gone is not a failure</b>, so the row may go, in two places. (1) The pointer check refuses
    /// an item Graph no longer has; when the row's bound item id equals the pointer, the drive is this stamp's and Graph
    /// answers 404, the verdict is <see cref="DocumentPointerDeleteVerdict.FileAlreadyGone"/> and no file is touched (R3
    /// ISS-004 review F1: without it a row whose file an earlier attempt, or the task-188 race, had deleted could never
    /// be deleted). (2) <see cref="SpeFileStore.DeleteFileAsync"/> returns <see langword="false"/>.</para>
    /// <para><b>Anything else keeps the row</b>: a pointer the check refuses (a mismatched or unbound item id, an unowned
    /// container; 409 <see cref="RecordContainerResolver.DocumentStorageUnverifiedCode"/>), a refused delete (409, its
    /// code), and a Graph or Dataverse fault, in the pointer check or the delete (503 <see cref="FileNotDeletedCode"/>,
    /// retryable). Cancellation by the caller is rethrown.</para>
    /// </remarks>
    private async Task<DeleteResult?> DeleteFileOrRefuseAsync(
        Guid documentId, DocumentRecord document, string correlationId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(document.DriveId) || string.IsNullOrEmpty(document.ItemId))
        {
            _logger.LogInformation(
                "Document {DocumentId} has no file pointer; there is no SPE file to delete [{CorrelationId}]",
                documentId, correlationId);
            return null;
        }

        try
        {
            switch (await _containerResolver.VerifyDocumentPointerForDeleteAsync(
                        documentId, document.DriveId, document.ItemId, ct))
            {
                case DocumentPointerDeleteVerdict.Refused:
                    _logger.LogWarning(
                        "SPE file of document {DocumentId} not deleted: its pointer is refused; the row is kept [{CorrelationId}]",
                        documentId, correlationId);
                    return new FileNotDeletedDeleteResult(
                        RecordContainerResolver.DocumentStorageUnverifiedCode, StatusCodes.Status409Conflict, correlationId);

                case DocumentPointerDeleteVerdict.Fault:
                    // The check could not be made (Graph 429/503, a Dataverse fault): retryable, unlike a refusal.
                    return new FileNotDeletedDeleteResult(
                        FileNotDeletedCode, StatusCodes.Status503ServiceUnavailable, correlationId);

                case DocumentPointerDeleteVerdict.FileAlreadyGone:
                    // The bound pointer's item is provably gone from an owned container (an earlier attempt deleted it, or
                    // the task-188 race did): there is nothing to delete, and NO file is touched here. The row may go.
                    _logger.LogInformation(
                        "SPE file of document {DocumentId} is already gone; deleting the row [{CorrelationId}]",
                        documentId, correlationId);
                    return null;
            }

            var deleted = await _speFileStore.DeleteFileAsync(document.DriveId, document.ItemId, ct);
            if (!deleted)
            {
                _logger.LogWarning(
                    "SPE file not found for document {DocumentId} (already deleted); deleting the row [{CorrelationId}]",
                    documentId, correlationId);
            }
            else
            {
                _logger.LogInformation(
                    "SPE file deleted for document {DocumentId} [{CorrelationId}]", documentId, correlationId);
            }

            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Sprk.Bff.Api.Infrastructure.Exceptions.SdapProblemException ex)
        {
            _logger.LogWarning(
                "SPE file of document {DocumentId} not deleted ({Code}); the row is kept [{CorrelationId}]",
                documentId, ex.Code, correlationId);
            return new FileNotDeletedDeleteResult(ex.Code, StatusCodes.Status409Conflict, correlationId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "SPE file of document {DocumentId} could not be deleted; the row is kept [{CorrelationId}]",
                documentId, correlationId);
            return new FileNotDeletedDeleteResult(FileNotDeletedCode, StatusCodes.Status503ServiceUnavailable, correlationId);
        }
    }

    /// <summary>The code of a <see cref="FileNotDeletedDeleteResult"/> whose file delete failed (task 032).</summary>
    public const string FileNotDeletedCode = "document_file_not_deleted";

    /// <summary>
    /// The code of a <see cref="HasChildDocumentsDeleteResult"/>: the document is still the <c>sprk_parentdocument</c> of
    /// other documents (an .eml and its attachments), so it is not deleted (task 188 slice D).
    /// </summary>
    public const string HasChildDocumentsCode = "document_has_child_documents";

    /// <summary>
    /// ebilling-r1 task 094 fix round (F1-c; owner EB-D-166): the code of an <see cref="InvoiceSourceDeleteResult"/> - an invoice was
    /// submitted from the document (a Stored File names it as <c>sprk_sourcedocument</c>, Delete = Restrict), so it is not deleted.
    /// Internal planes only; the external plane answers <see cref="DocumentInUseCode"/>.
    /// </summary>
    public const string InvoiceSourceCode = "document_is_invoice_source";

    /// <summary>
    /// ebilling-r1 task 094 fix round (F1-c): the external plane's generic code for a delete refused because the document is in use
    /// (an invoice's source). It names no count and no invoice.
    /// </summary>
    public const string DocumentInUseCode = "document_in_use";

    /// <summary>
    /// Dataverse's <c>CannotDeleteDueToAssociation</c> error code ("The object you tried to delete is associated with
    /// another object and cannot be deleted"), the Restrict cascade's refusal of a delete: the Web API's
    /// <c>error.code</c> string. Source: Microsoft Learn, "Web service error codes (Microsoft Dataverse)". For
    /// <c>sprk_document</c> the only Restrict relationship it is the parent of is <c>sprk_document_ParentDocument</c>
    /// (solution XML), so on a document delete this code means "child documents exist" (task 188 slice D). Since ebilling-r1 task 094
    /// the Stored File's <c>sprk_sourcedocument</c> lookup (Delete = Restrict) is a second one: a Submit Invoice copy refuses it too.
    /// </summary>
    public const string CannotDeleteDueToAssociationCode = "0x80040227";

    /// <summary><see cref="CannotDeleteDueToAssociationCode"/> as <see cref="Microsoft.Xrm.Sdk.OrganizationServiceFault.ErrorCode"/> exposes it (signed).</summary>
    private const int CannotDeleteDueToAssociationErrorCode = unchecked((int)0x80040227);

    /// <summary>Is a Web API <c>error.code</c> the Restrict refusal (<see cref="CannotDeleteDueToAssociationCode"/>)?</summary>
    internal static bool IsCannotDeleteDueToAssociation(string? webApiErrorCode)
        => string.Equals(webApiErrorCode, CannotDeleteDueToAssociationCode, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Is an SDK exception (or one it wraps) the Restrict refusal: a
    /// <see cref="System.ServiceModel.FaultException{TDetail}"/> of <see cref="Microsoft.Xrm.Sdk.OrganizationServiceFault"/>
    /// whose <c>ErrorCode</c> is <c>0x80040227</c>? Typed on the code, never the (localized) message.
    /// </summary>
    internal static bool IsCannotDeleteDueToAssociation(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is System.ServiceModel.FaultException<Microsoft.Xrm.Sdk.OrganizationServiceFault> fault
                && fault.Detail?.ErrorCode == CannotDeleteDueToAssociationErrorCode)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The most child documents <see cref="CountChildDocumentsAsync"/> counts; any count above zero refuses.</summary>
    private const int ChildDocumentCountCap = 5000;

    /// <summary>
    /// How many documents name <paramref name="documentId"/> as their <c>sprk_parentdocument</c>, active or not (Delete =
    /// Restrict refuses on any of them), counted up to <see cref="ChildDocumentCountCap"/>. App-only, ids never returned.
    /// A failed read throws.
    /// </summary>
    private async Task<int> CountChildDocumentsAsync(Guid documentId, CancellationToken ct)
    {
        var url = $"{DocumentEntitySet}?$select=sprk_documentid&$filter=_sprk_parentdocument_value eq {documentId}" +
                  $"&$top={ChildDocumentCountCap}";
        var response = await _httpClient.GetAsync(url, ct);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogError(
                "Dataverse returned {StatusCode} for the child documents of document {DocumentId}",
                response.StatusCode, documentId);
            throw new HttpRequestException(
                $"Dataverse error ({response.StatusCode}) reading the child documents of document {documentId}.");
        }

        var data = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        return data.TryGetProperty("value", out var rows) && rows.ValueKind == JsonValueKind.Array
            ? rows.GetArrayLength()
            : throw new HttpRequestException($"Dataverse answered the child documents of document {documentId} without rows.");
    }

    /// <summary>
    /// ebilling-r1 task 094 (ontology-r1 088 gate F1): how many Stored Files name <paramref name="documentId"/> as their
    /// <c>sprk_sourcedocument</c> (a Submit Invoice copy; the lookup is Delete = Restrict), active or not, up to
    /// <see cref="ChildDocumentCountCap"/>. App-only, ids never returned. A failed read throws (fail closed, like
    /// <see cref="CountChildDocumentsAsync"/>).
    /// </summary>
    private async Task<int> CountStoredFileCopiesAsync(Guid documentId, CancellationToken ct)
    {
        var url = $"{Finance.Files.StoredFileSchema.EntitySet}?$select={Finance.Files.StoredFileSchema.IdColumn}" +
                  $"&$filter=_{Finance.Files.StoredFileSchema.SourceDocument}_value eq {documentId}&$top={ChildDocumentCountCap}";
        var response = await _httpClient.GetAsync(url, ct);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogError(
                "Dataverse returned {StatusCode} for the Stored File copies of document {DocumentId}",
                response.StatusCode, documentId);
            throw new HttpRequestException(
                $"Dataverse error ({response.StatusCode}) reading the Stored File copies of document {documentId}.");
        }

        var data = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        return data.TryGetProperty("value", out var rows) && rows.ValueKind == JsonValueKind.Array
            ? rows.GetArrayLength()
            : throw new HttpRequestException($"Dataverse answered the Stored File copies of document {documentId} without rows.");
    }

    /// <summary>
    /// Looks up the Dataverse systemuserid for a given Azure AD Object ID.
    /// Dataverse systemuserid != Azure AD oid; they're linked via azureactivedirectoryobjectid.
    /// </summary>
    private async Task<Guid?> LookupDataverseUserIdAsync(Guid azureAdObjectId, CancellationToken ct)
    {
        try
        {
            // Issue #1576: active users only — a disabled systemuser keeps its oid and must not check out or in.
            var url = $"systemusers?$filter=azureactivedirectoryobjectid eq '{azureAdObjectId}' and isdisabled eq false&$select=systemuserid";
            var response = await _httpClient.GetAsync(url, ct);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Failed to lookup Dataverse user for Azure AD OID {AzureAdOid}: {StatusCode}",
                    azureAdObjectId, response.StatusCode);
                return null;
            }

            var result = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            var values = result.GetProperty("value");

            if (values.GetArrayLength() == 0)
            {
                _logger.LogWarning("No Dataverse user found for Azure AD OID {AzureAdOid}", azureAdObjectId);
                return null;
            }

            var systemUserId = values[0].GetProperty("systemuserid").GetString();
            _logger.LogDebug("Mapped Azure AD OID {AzureAdOid} to Dataverse systemuserid {SystemUserId}",
                azureAdObjectId, systemUserId);

            return Guid.Parse(systemUserId!);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error looking up Dataverse user for Azure AD OID {AzureAdOid}", azureAdObjectId);
            return null;
        }
    }

    private async Task<DocumentRecord?> GetDocumentAsync(Guid documentId, CancellationToken ct)
    {
        var selectFields = "sprk_documentid,sprk_documentname,sprk_filename,sprk_filesize," +
                          "sprk_graphdriveid,sprk_graphitemid," +
                          "_sprk_checkedoutby_value,sprk_checkedoutdate,sprk_checkedindate," +
                          "_sprk_currentversionid_value,versionnumber";
        var expandFields = "sprk_CheckedOutBy($select=fullname)";

        var url = $"{DocumentEntitySet}({documentId})?$select={selectFields}&$expand={expandFields}";

        try
        {
            _logger.LogDebug("GetDocumentAsync: Requesting {Url}", url);
            var response = await _httpClient.GetAsync(url, ct);

            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct);
                _logger.LogError("Dataverse returned {StatusCode} for document {DocumentId}. Response: {ErrorBody}",
                    response.StatusCode, documentId, errorBody);
                throw new HttpRequestException($"Dataverse error ({response.StatusCode}): {errorBody}");
            }

            var data = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            return MapToDocumentRecord(data);
        }
        catch (HttpRequestException)
        {
            throw; // Re-throw with the detailed error
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get document {DocumentId}", documentId);
            throw;
        }
    }

    private async Task<Guid> CreateFileVersionAsync(
        Guid documentId,
        Guid userId,
        int versionNumber,
        DateTime checkoutDate,
        CancellationToken ct)
    {
        // Task 146: a file version is content of its document — owned by the document's team (the named Secure team's
        // for a secure document). Resolved BEFORE the POST; a refusal throws and nothing is written (the checkout
        // endpoint reports it). A document that is not team-owned (a pre-task-080 row) leaves the version with its
        // creator, as before.
        //
        // Task 146 c1-r1 (owner round 13 item 9): the user checking the document out asked for the version row the
        // application creates — recorded as its creator person.
        var owner = await _ownership.ResolveOwnerAsync(
            Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext.ContentOf("sprk_document", documentId) with
            {
                RequestedBy = Sprk.Bff.Api.Services.Dataverse.RecordRequester.Of(userId),
            },
            ct);
        if (owner.IsRefused)
        {
            throw new Sprk.Bff.Api.Services.Dataverse.RecordOwnerUnresolvedException("sprk_fileversion", owner);
        }

        // FileVersion stores version metadata including who checked out
        var payload = new Dictionary<string, object>
        {
            ["sprk_versionnumber"] = $"v{versionNumber}",
            ["sprk_Document@odata.bind"] = $"/{DocumentEntitySet}({documentId})",
            ["sprk_checkedoutdate"] = checkoutDate.ToString("o"),
            ["sprk_CheckedOutBy@odata.bind"] = $"/systemusers({userId})",
            ["statuscode"] = StatusCheckedOut
        };
        if (owner.IsOwned)
        {
            payload["ownerid@odata.bind"] = $"/teams({owner.OwningTeamId!.Value})";
        }

        if (owner.CreatedByPerson is { } person && Sprk.Bff.Api.Services.Dataverse.RecordCreatorPerson.IsStamped("sprk_fileversion"))
        {
            payload[Sprk.Bff.Api.Services.Dataverse.RecordCreatorPerson.NavigationProperty + "@odata.bind"] = $"/systemusers({person:D})";
        }

        if (_logger.IsEnabled(LogLevel.Debug))
        {
            _logger.LogDebug("CreateFileVersionAsync: POST to {EntitySet} with payload: {Payload}",
                FileVersionEntitySet, System.Text.Json.JsonSerializer.Serialize(payload));
        }

        var response = await _httpClient.PostAsJsonAsync(FileVersionEntitySet, payload, ct);

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(ct);
            _logger.LogError("CreateFileVersion failed with {StatusCode}. Response: {ErrorBody}",
                response.StatusCode, errorBody);
            throw new HttpRequestException($"CreateFileVersion error ({response.StatusCode}): {errorBody}");
        }

        // Extract ID from OData-EntityId header
        var entityIdHeader = response.Headers.GetValues("OData-EntityId").FirstOrDefault();
        if (entityIdHeader != null)
        {
            var idString = entityIdHeader.Split('(', ')')[1];
            return Guid.Parse(idString);
        }

        throw new InvalidOperationException("Failed to extract FileVersion ID from create response");
    }

    private async Task UpdateDocumentCheckoutStatusAsync(
        Guid documentId,
        Guid userId,
        DateTime checkoutDate,
        int versionNumber,
        Guid fileVersionId,
        CancellationToken ct)
    {
        var payload = new Dictionary<string, object?>
        {
            ["sprk_checkedoutdate"] = checkoutDate.ToString("o"),
            ["sprk_CheckedOutBy@odata.bind"] = $"/systemusers({userId})",
            ["versionnumber"] = versionNumber,
            ["sprk_CurrentVersionId@odata.bind"] = $"/{FileVersionEntitySet}({fileVersionId})",
            // Clear checkin fields when checking out
            ["sprk_checkedindate"] = null
        };

        if (_logger.IsEnabled(LogLevel.Debug))
        {
            _logger.LogDebug("UpdateDocumentCheckoutStatusAsync: PATCH {EntitySet}({DocumentId}) with payload: {Payload}",
                DocumentEntitySet, documentId, System.Text.Json.JsonSerializer.Serialize(payload));
        }

        var response = await _httpClient.PatchAsJsonAsync(
            $"{DocumentEntitySet}({documentId})",
            payload,
            ct
        );

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(ct);
            _logger.LogError("UpdateDocumentCheckoutStatus failed with {StatusCode}. Response: {ErrorBody}",
                response.StatusCode, errorBody);
            throw new HttpRequestException($"UpdateDocumentCheckoutStatus error ({response.StatusCode}): {errorBody}");
        }

        // Disassociate CheckedInBy lookup (separate call for lookup null)
        await DisassociateLookupAsync(documentId, "sprk_CheckedInBy", ct);
    }

    private async Task UpdateFileVersionCheckInAsync(
        Guid fileVersionId,
        Guid userId,
        string? comment,
        long? fileSize,
        CancellationToken ct)
    {
        // FileVersion stores statuscode only - user info stored on Document entity
        var payload = new Dictionary<string, object>
        {
            ["sprk_checkedindate"] = DateTime.UtcNow.ToString("o"),
            ["statuscode"] = StatusCheckedIn
        };

        if (_logger.IsEnabled(LogLevel.Debug))
        {
            _logger.LogDebug("UpdateFileVersionCheckInAsync: PATCH {EntitySet}({FileVersionId}) with payload: {Payload}",
                FileVersionEntitySet, fileVersionId, System.Text.Json.JsonSerializer.Serialize(payload));
        }

        var response = await _httpClient.PatchAsJsonAsync(
            $"{FileVersionEntitySet}({fileVersionId})",
            payload,
            ct
        );

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(ct);
            _logger.LogError("UpdateFileVersionCheckIn failed with {StatusCode}. Response: {ErrorBody}",
                response.StatusCode, errorBody);
            throw new HttpRequestException($"UpdateFileVersionCheckIn error ({response.StatusCode}): {errorBody}");
        }
    }

    private async Task UpdateFileVersionStatusAsync(
        Guid fileVersionId,
        int status,
        int? stateCode,
        CancellationToken ct)
    {
        var payload = new Dictionary<string, object>
        {
            ["statuscode"] = status
        };

        // If stateCode provided, set it (required when changing to a status in a different state)
        if (stateCode.HasValue)
        {
            payload["statecode"] = stateCode.Value;
        }

        if (_logger.IsEnabled(LogLevel.Debug))
        {
            _logger.LogDebug("UpdateFileVersionStatusAsync: PATCH {EntitySet}({FileVersionId}) with payload: {Payload}",
                FileVersionEntitySet, fileVersionId, System.Text.Json.JsonSerializer.Serialize(payload));
        }

        var response = await _httpClient.PatchAsJsonAsync(
            $"{FileVersionEntitySet}({fileVersionId})",
            payload,
            ct
        );

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(ct);
            _logger.LogError("UpdateFileVersionStatus failed with {StatusCode}. Response: {ErrorBody}",
                response.StatusCode, errorBody);
            throw new HttpRequestException($"UpdateFileVersionStatus error ({response.StatusCode}): {errorBody}");
        }
    }

    private async Task ClearDocumentCheckoutStatusAsync(Guid documentId, Guid? checkInUserId, CancellationToken ct)
    {
        // Clear checkout fields
        var payload = new Dictionary<string, object?>
        {
            ["sprk_checkedoutdate"] = null
        };

        // If checking in (not discarding), set checkin info
        if (checkInUserId.HasValue)
        {
            payload["sprk_checkedindate"] = DateTime.UtcNow.ToString("o");
            payload["sprk_CheckedInBy@odata.bind"] = $"/systemusers({checkInUserId.Value})";

            // GitHub #3677: a check-in is a change the person made, and this PATCH is app-side (modifiedby is the application user),
            // so the person is recorded as the modifier. Only here: a discard, a stale release and a heartbeat pass no user and are
            // not changes a person made.
            // Left out while the column is latched absent (BFF deployed before the schema script).
            if (!_modifierColumn.IsAbsent)
                Spaarke.Dataverse.DocumentModifierPersonColumn.BindIfKnown(payload, checkInUserId);
        }

        var response = await _httpClient.PatchAsJsonAsync(
            $"{DocumentEntitySet}({documentId})",
            payload,
            ct
        );

        // A refusal that says the modifier column does not exist: record that, and make the check-in once more without it, so the
        // document is not left checked out for want of an informational column. Any other refusal falls through to the throw below.
        var modifierKey = Spaarke.Dataverse.DocumentModifierPersonColumn.NavigationProperty + "@odata.bind";
        if (!response.IsSuccessStatusCode && payload.ContainsKey(modifierKey)
            && _modifierColumn.OnFaultText(await response.Content.ReadAsStringAsync(ct), _logger))
        {
            payload.Remove(modifierKey);
            response = await _httpClient.PatchAsJsonAsync(
                $"{DocumentEntitySet}({documentId})",
                payload,
                ct
            );
        }

        response.EnsureSuccessStatusCode();

        // Disassociate checkout user (separate call for lookup null)
        await DisassociateLookupAsync(documentId, "sprk_CheckedOutBy", ct);
    }

    private async Task DisassociateLookupAsync(Guid documentId, string navigationProperty, CancellationToken ct)
    {
        var url = $"{DocumentEntitySet}({documentId})/{navigationProperty}/$ref";
        var response = await _httpClient.DeleteAsync(url, ct);

        // 404 is OK - means lookup was already null
        if (response.StatusCode != System.Net.HttpStatusCode.NotFound)
        {
            response.EnsureSuccessStatusCode();
        }
    }

    private async Task<string> GetEditUrlAsync(Guid documentId, string driveId, string itemId, CancellationToken ct)
    {
        // Validate DriveId and ItemId before calling Graph API
        if (string.IsNullOrEmpty(driveId) || string.IsNullOrEmpty(itemId))
        {
            _logger.LogWarning("Cannot get edit URL: DriveId='{DriveId}', ItemId='{ItemId}' - one or both are empty",
                driveId, itemId);
            return "";
        }

        // task 166 r1: the URL is minted AS THE APPLICATION from the row's pointer — verified first (fail closed).
        await _containerResolver.EnsureDocumentPointerContainerAsync(documentId, driveId, itemId, ct);

        _logger.LogDebug("Getting edit URL for DriveId='{DriveId}', ItemId='{ItemId}'", driveId, itemId);

        try
        {
            // Get the embedview URL for editing
            var preview = await _speFileStore.GetPreviewUrlAsync(driveId, itemId, null, ct);

            // Convert embed.aspx to embedview for editing
            // embed.aspx is read-only, embedview provides full editing
            var editUrl = preview.PreviewUrl?.Replace("/embed.aspx?", "/embedview?") ?? "";

            return editUrl;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get edit URL from SPE. DriveId='{DriveId}', ItemId='{ItemId}'",
                driveId, itemId);
            throw;
        }
    }

    private async Task<string> GetPreviewUrlAsync(Guid documentId, string driveId, string itemId, CancellationToken ct)
    {
        // task 166 r1: the URL is minted AS THE APPLICATION from the row's pointer — verified first (fail closed).
        await _containerResolver.EnsureDocumentPointerContainerAsync(documentId, driveId, itemId, ct);

        var preview = await _speFileStore.GetPreviewUrlAsync(driveId, itemId, null, ct);
        return preview.PreviewUrl ?? "";
    }

    private static string? GetDesktopUrl(string driveId, string itemId, string? fileName)
    {
        if (string.IsNullOrEmpty(fileName))
            return null;

        var extension = Path.GetExtension(fileName)?.ToLowerInvariant();

        var protocol = extension switch
        {
            ".docx" or ".doc" => "ms-word",
            ".xlsx" or ".xls" => "ms-excel",
            ".pptx" or ".ppt" => "ms-powerpoint",
            _ => null
        };

        if (protocol == null)
            return null;

        // Desktop URL format: ms-word:ofe|u|https://...
        // The actual URL construction would need the web URL from Graph
        return null; // TRACKED: GitHub #233 - Implement when full web URL from Graph available
    }

    private DocumentRecord? MapToDocumentRecord(JsonElement data)
    {
        if (data.ValueKind == JsonValueKind.Undefined || data.ValueKind == JsonValueKind.Null)
            return null;

        var checkedOutByValue = data.TryGetProperty("_sprk_checkedoutby_value", out var coby) && coby.ValueKind != JsonValueKind.Null
            ? Guid.Parse(coby.GetString()!)
            : (Guid?)null;

        var checkedOutByName = data.TryGetProperty("sprk_CheckedOutBy", out var cobyExpand) && cobyExpand.ValueKind != JsonValueKind.Null
            ? cobyExpand.TryGetProperty("fullname", out var fn) ? fn.GetString() : null
            : null;

        return new DocumentRecord
        {
            DocumentId = data.TryGetProperty("sprk_documentid", out var id) ? Guid.Parse(id.GetString()!) : Guid.Empty,
            DocumentName = data.TryGetProperty("sprk_documentname", out var name) ? name.GetString() : null,
            FileName = data.TryGetProperty("sprk_filename", out var fn2) ? fn2.GetString() : null,
            FileSize = data.TryGetProperty("sprk_filesize", out var fs) && fs.ValueKind == JsonValueKind.Number ? fs.GetInt64() : 0,
            DriveId = data.TryGetProperty("sprk_graphdriveid", out var did) ? did.GetString()! : "",
            ItemId = data.TryGetProperty("sprk_graphitemid", out var iid) ? iid.GetString()! : "",
            CheckedOutById = checkedOutByValue,
            CheckedOutByName = checkedOutByName,
            CheckedOutAt = data.TryGetProperty("sprk_checkedoutdate", out var codate) && codate.ValueKind != JsonValueKind.Null
                ? DateTime.Parse(codate.GetString()!)
                : null,
            CheckedInAt = data.TryGetProperty("sprk_checkedindate", out var cidate) && cidate.ValueKind != JsonValueKind.Null
                ? DateTime.Parse(cidate.GetString()!)
                : null,
            CurrentVersionId = data.TryGetProperty("_sprk_currentversionid_value", out var cvid) && cvid.ValueKind != JsonValueKind.Null
                ? Guid.Parse(cvid.GetString()!)
                : null,
            VersionNumber = data.TryGetProperty("versionnumber", out var vn) && vn.ValueKind == JsonValueKind.Number
                ? vn.GetInt32()
                : 0
        };
    }

    private static Guid GetUserId(ClaimsPrincipal user)
    {
        // Try multiple claim types for Azure AD object ID
        var oid = CallerResolution.ResolveObjectId(user)
            ?? user.FindFirst("objectidentifier")?.Value;

        if (string.IsNullOrEmpty(oid))
        {
            // Log all claims for debugging
            var claimsList = string.Join("; ", user.Claims.Select(c => $"{c.Type}={c.Value}"));
            throw new InvalidOperationException($"Azure AD Object ID (oid) not found in token claims. Available claims: {claimsList}");
        }

        if (!Guid.TryParse(oid, out var userId))
        {
            throw new InvalidOperationException($"User ID claim value '{oid}' is not a valid GUID");
        }

        return userId;
    }

    private static string GetUserName(ClaimsPrincipal user)
    {
        return user.FindFirst("name")?.Value
            ?? user.FindFirst(ClaimTypes.Name)?.Value
            ?? "Unknown";
    }

    private static string? GetUserEmail(ClaimsPrincipal user)
    {
        return user.FindFirst("preferred_username")?.Value
            ?? user.FindFirst(ClaimTypes.Email)?.Value;
    }

    #endregion
}

#region Result Types

public abstract record CheckoutResult(bool IsSuccess, string CorrelationId)
{
    public CheckoutResponse? Response { get; init; }
    public DocumentLockedError? ConflictError { get; init; }
    public int StatusCode { get; init; }

    public static CheckoutResult Success(CheckoutResponse response, string correlationId)
        => new SuccessCheckoutResult(response, correlationId);

    public static CheckoutResult NotFound(string correlationId)
        => new NotFoundCheckoutResult(correlationId);

    public static CheckoutResult Conflict(DocumentLockedError error, string correlationId)
        => new ConflictCheckoutResult(error, correlationId);
}

public record SuccessCheckoutResult(CheckoutResponse Response, string CorrelationId)
    : CheckoutResult(true, CorrelationId)
{
    public new CheckoutResponse Response { get; } = Response;
    public new int StatusCode => 200;
}

public record NotFoundCheckoutResult(string CorrelationId)
    : CheckoutResult(false, CorrelationId)
{
    public new int StatusCode => 404;
}

public record ConflictCheckoutResult(DocumentLockedError Error, string CorrelationId)
    : CheckoutResult(false, CorrelationId)
{
    public new DocumentLockedError ConflictError => Error;
    public new int StatusCode => 409;
}

public abstract record CheckInResult(bool IsSuccess, string CorrelationId)
{
    public CheckInResponse? Response { get; init; }
    public int StatusCode { get; init; }

    public static CheckInResult Success(CheckInResponse response, string correlationId)
        => new SuccessCheckInResult(response, correlationId);

    public static CheckInResult NotFound(string correlationId)
        => new NotFoundCheckInResult(correlationId);

    public static CheckInResult NotCheckedOut(string correlationId)
        => new NotCheckedOutCheckInResult(correlationId);
}

public record SuccessCheckInResult(CheckInResponse Response, string CorrelationId)
    : CheckInResult(true, CorrelationId)
{
    public new CheckInResponse Response { get; } = Response;
    public new int StatusCode => 200;

    /// <summary>
    /// Document file info for re-indexing (populated after successful check-in).
    /// </summary>
    public DocumentFileInfo? FileInfo { get; init; }
}

/// <summary>
/// Document file information needed for re-indexing after check-in.
/// </summary>
public record DocumentFileInfo(
    string DriveId,
    string ItemId,
    string FileName,
    Guid DocumentId
);

public record NotFoundCheckInResult(string CorrelationId)
    : CheckInResult(false, CorrelationId)
{
    public new int StatusCode => 404;
}

public record NotCheckedOutCheckInResult(string CorrelationId)
    : CheckInResult(false, CorrelationId)
{
    public new int StatusCode => 400;
}

public abstract record DiscardResult(bool IsSuccess, string CorrelationId)
{
    public DiscardResponse? Response { get; init; }
    public int StatusCode { get; init; }

    public static DiscardResult Success(DiscardResponse response, string correlationId)
        => new SuccessDiscardResult(response, correlationId);

    public static DiscardResult NotFound(string correlationId)
        => new NotFoundDiscardResult(correlationId);

    public static DiscardResult NotCheckedOut(string correlationId)
        => new NotCheckedOutDiscardResult(correlationId);

    public static DiscardResult NotAuthorized(string correlationId)
        => new NotAuthorizedDiscardResult(correlationId);
}

public record SuccessDiscardResult(DiscardResponse Response, string CorrelationId)
    : DiscardResult(true, CorrelationId)
{
    public new DiscardResponse Response { get; } = Response;
    public new int StatusCode => 200;
}

public record NotFoundDiscardResult(string CorrelationId)
    : DiscardResult(false, CorrelationId)
{
    public new int StatusCode => 404;
}

public record NotCheckedOutDiscardResult(string CorrelationId)
    : DiscardResult(false, CorrelationId)
{
    public new int StatusCode => 400;
}

public record NotAuthorizedDiscardResult(string CorrelationId)
    : DiscardResult(false, CorrelationId)
{
    public new int StatusCode => 403;
}

public abstract record DeleteResult(bool IsSuccess, string CorrelationId)
{
    public DeleteDocumentResponse? Response { get; init; }
    public DocumentLockedError? CheckedOutError { get; init; }
    public int StatusCode { get; init; }

    public static DeleteResult Success(DeleteDocumentResponse response, string correlationId)
        => new SuccessDeleteResult(response, correlationId);

    public static DeleteResult NotFound(string correlationId)
        => new NotFoundDeleteResult(correlationId);

    public static DeleteResult CheckedOut(DocumentLockedError error, string correlationId)
        => new CheckedOutDeleteResult(error, correlationId);

    public static DeleteResult Failed(string message, string correlationId)
        => new FailedDeleteResult(message, correlationId);
}

public record SuccessDeleteResult(DeleteDocumentResponse Response, string CorrelationId)
    : DeleteResult(true, CorrelationId)
{
    public new DeleteDocumentResponse Response { get; } = Response;
    public new int StatusCode => 200;
}

public record NotFoundDeleteResult(string CorrelationId)
    : DeleteResult(false, CorrelationId)
{
    public new int StatusCode => 404;
}

public record CheckedOutDeleteResult(DocumentLockedError Error, string CorrelationId)
    : DeleteResult(false, CorrelationId)
{
    public new DocumentLockedError CheckedOutError => Error;
    public new int StatusCode => 409;
}

public record FailedDeleteResult(string Message, string CorrelationId)
    : DeleteResult(false, CorrelationId)
{
    public new int StatusCode => 500;
}

/// <summary>
/// The document's SPE file was NOT deleted, so its row was kept (<see cref="DocumentFileDeletePolicy.VerifiedFileFirstKeepRowOnFailure"/>
/// only; task 032; the internal route too since R3 ISS-004). <paramref name="Code"/> is the pointer check's code (409) or
/// <see cref="DocumentCheckoutService.FileNotDeletedCode"/> (503).
/// </summary>
public record FileNotDeletedDeleteResult(string Code, int FailureStatusCode, string CorrelationId)
    : DeleteResult(false, CorrelationId)
{
    public new int StatusCode => FailureStatusCode;
}

/// <summary>
/// The document is still the parent (<c>sprk_parentdocument</c>) of other documents, so its ROW was not deleted (task
/// 188 slice D; the relationship is Delete = Restrict). Code <see cref="DocumentCheckoutService.HasChildDocumentsCode"/>,
/// 409.
/// </summary>
/// <param name="ChildCount">How many, when the pre-check counted them; <see langword="null"/> when Dataverse's Restrict
/// refused the row delete instead (a child created after the count), which names no count.</param>
/// <param name="CorrelationId">The request's correlation id.</param>
/// <param name="FileGone"><see langword="false"/> when NOTHING was deleted (the pre-check). <see langword="true"/> when
/// the refusal came at the row, after the file step had removed the file (or found it already gone): the row is kept
/// without its file. Once the children are gone, a later delete treats the missing file as deleted and removes the row:
/// the pointer check reports a bound pointer whose item is gone from an owned container as
/// <see cref="DocumentPointerDeleteVerdict.FileAlreadyGone"/> (R3 ISS-004 review F1; this closes the task 032 known limit
/// on both routes). A row whose pointer is unbound or mismatched, or whose container is not this stamp's, is still
/// refused (409), and a fault in the check is a retryable 503.</param>
public record HasChildDocumentsDeleteResult(int? ChildCount, string CorrelationId, bool FileGone = false)
    : DeleteResult(false, CorrelationId)
{
    public new int StatusCode => 409;
}

/// <summary>
/// ebilling-r1 task 094 fix round (F1-c; owner EB-D-166): an invoice was submitted from the document - a Stored File names it as its
/// <c>sprk_sourcedocument</c> (Delete = Restrict) - so nothing was deleted. Code <see cref="DocumentCheckoutService.InvoiceSourceCode"/>, 409.
/// </summary>
/// <param name="CorrelationId">The request's correlation id.</param>
public record InvoiceSourceDeleteResult(string CorrelationId)
    : DeleteResult(false, CorrelationId)
{
    public new int StatusCode => 409;
}

/// <summary>What a document delete does when the SharePoint Embedded file cannot be deleted.</summary>
public enum DocumentFileDeletePolicy
{
    /// <summary>
    /// A file delete that fails is logged and the row is deleted anyway. This was the internal
    /// <c>DELETE /api/documents/{documentId}</c> behaviour until R3 ISS-004 (#1650), which orphaned the file after a
    /// transient Graph failure; that route now uses <see cref="VerifiedFileFirstKeepRowOnFailure"/>. Retained, with no
    /// production caller, until its removal is decided.
    /// </summary>
    BestEffort = 0,

    /// <summary>
    /// The external delete-own route (spaarke-SPA-external-access-platform-r3 task 032, FR-26; ADR-007) and, since R3
    /// ISS-004 (#1650), the internal <c>DELETE /api/documents/{documentId}</c>: the row's pointer
    /// is verified, the file is deleted FIRST, and if it cannot be the row is KEPT and the result is
    /// <see cref="FileNotDeletedDeleteResult"/>. A file already gone counts as deleted.
    /// </summary>
    VerifiedFileFirstKeepRowOnFailure = 1,
}

#endregion

#region Internal Models

internal record DocumentRecord
{
    public Guid DocumentId { get; init; }
    public string? DocumentName { get; init; }
    public string? FileName { get; init; }
    public long FileSize { get; init; }
    public string DriveId { get; init; } = "";
    public string ItemId { get; init; } = "";
    public Guid? CheckedOutById { get; init; }
    public string? CheckedOutByName { get; init; }
    public DateTime? CheckedOutAt { get; init; }
    public DateTime? CheckedInAt { get; init; }
    public Guid? CurrentVersionId { get; init; }
    public int VersionNumber { get; init; }

    public bool IsCheckedOut => CheckedOutById.HasValue;
}

#endregion
