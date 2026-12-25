using Microsoft.Graph;
using Microsoft.Graph.Models;
using Sprk.Bff.Api.Models;

namespace Sprk.Bff.Api.Infrastructure.Graph;

/// <summary>
/// Facade for SharePoint Embedded file operations.
/// Delegates to specialized operation classes for better maintainability.
/// Refactored from 604-line god class to cohesive modules (Task 3.2).
/// </summary>
public class SpeFileStore : ISpeFileOperations
{
    private readonly ContainerOperations _containerOps;
    private readonly DriveItemOperations _driveItemOps;
    private readonly UploadSessionManager _uploadManager;
    private readonly UserOperations _userOps;

    // Optional so existing 4-arg construction (unit tests, legacy callers) keeps compiling.
    // The DI container (DocumentsModule: AddScoped&lt;SpeFileStore&gt;) resolves the registered
    // SpeContainerOwnershipGuard into this slot, enabling the FR-26 subscription/delta facade.
    // Absent, those methods throw — never an unguarded app-only client (task 227d).
    private readonly SpeContainerOwnershipGuard? _ownership;

    public SpeFileStore(
        ContainerOperations containerOps,
        DriveItemOperations driveItemOps,
        UploadSessionManager uploadManager,
        UserOperations userOps,
        SpeContainerOwnershipGuard? ownership = null)
    {
        _containerOps = containerOps ?? throw new ArgumentNullException(nameof(containerOps));
        _driveItemOps = driveItemOps ?? throw new ArgumentNullException(nameof(driveItemOps));
        _uploadManager = uploadManager ?? throw new ArgumentNullException(nameof(uploadManager));
        _userOps = userOps ?? throw new ArgumentNullException(nameof(userOps));
        _ownership = ownership;
    }

    // Container Operations - delegate to ContainerOperations

    /// <summary>
    /// Creates an SPE container.
    /// </summary>
    /// <remarks>
    /// <c>virtual</c> so a test host can substitute container creation at this facade — the seam
    /// ADR-007 already designates for SPE access. The alternative is faking
    /// <c>IGraphClientFactory</c>, which means standing up Graph SDK internals: transport-shaped
    /// mocking, banned by ADR-038 B1. Same reasoning and same precedent as
    /// <c>DocumentCheckoutService.DeleteAsync</c> (task 022). No behaviour change.
    ///
    /// Substituting it is what lets a provisioning test assert the SUCCESS path at all: before this,
    /// the only available assertion was that provisioning reached business-unit creation and then
    /// failed on the unavailable test-host Graph services — and business-unit creation no longer exists.
    /// </remarks>
    /// <param name="containerTypeId">The container type.</param>
    /// <param name="displayName">The container's display name.</param>
    /// <param name="owningBusinessUnitId">
    /// Stamped on the container before this returns (unified-access-control-r2 task 165, owner round 20 item 1) —
    /// every container this BFF creates carries the business unit that owns it.
    /// </param>
    /// <param name="description">Optional description.</param>
    /// <param name="ct">Cancellation token.</param>
    public virtual Task<ContainerDto> CreateContainerAsync(
        Guid containerTypeId,
        string displayName,
        Guid owningBusinessUnitId,
        string? description = null,
        CancellationToken ct = default)
        => _containerOps.CreateContainerAsync(containerTypeId, displayName, owningBusinessUnitId, description, ct);

    public Task<ContainerDto?> GetContainerDriveAsync(string containerId, CancellationToken ct = default)
        => _containerOps.GetContainerDriveAsync(containerId, ct);

    // Upload Operations - delegate to UploadSessionManager.
    // `virtual` enables module-boundary test doubles (Moq) of this concrete facade — the established
    // codebase idiom for non-mockable facades (cf. DocumentCheckoutService, ChatSessionManager seams).
    public virtual Task<FileHandleDto?> UploadSmallAsync(
        string driveId,
        string path,
        Stream content,
        CancellationToken ct = default)
        => _uploadManager.UploadSmallAsync(driveId, path, content, ct);

    /// <summary>
    /// App-only small upload with an explicit collision behaviour. See <see cref="ISpeFileOperations"/>
    /// for the contract — notably that this performs NO authorization and the container must be
    /// server-derived. <c>virtual</c> for the same module-boundary-test-double reason as its sibling.
    /// </summary>
    public virtual Task<FileHandleDto?> UploadSmallAsync(
        string driveId,
        string path,
        Stream content,
        Sprk.Bff.Api.Models.ConflictBehavior conflictBehavior,
        CancellationToken ct = default)
        => _uploadManager.UploadSmallAsync(driveId, path, content, conflictBehavior, ct);

    /// <summary>
    /// Reads the SPE <c>quickXorHash</c> content identity for a persisted drive item (app-only), for the
    /// FR-C3 content-dedup detector. <c>virtual</c> so the concrete facade can be substituted at the module
    /// boundary in tests (the established idiom — cf. <see cref="UploadSmallAsync"/>). Best-effort: returns
    /// null (never throws) when the hash is unavailable.
    /// </summary>
    public virtual Task<string?> GetQuickXorHashAsync(string driveId, string itemId, CancellationToken ct = default)
        => _driveItemOps.GetQuickXorHashAsync(driveId, itemId, ct);

    /// <summary>
    /// App-only upload SESSION for a large file (unified-access-control-r2 task 171 — replaces the OBO
    /// <c>CreateUploadSessionAsUserAsync</c>, which 403'd on every secure container). Performs NO authorization: its
    /// caller, the record-keyed upload-session route, authorizes the caller on the owning record and derives the
    /// container from it. <c>virtual</c> so a route test can observe which drive the session targets (ADR-038 B1).
    /// </summary>
    public virtual Task<UploadSessionResponse?> CreateUploadSessionAsync(
        string driveId,
        string path,
        ConflictBehavior conflictBehavior,
        CancellationToken ct = default)
        => _uploadManager.CreateUploadSessionAsync(driveId, path, conflictBehavior, ct);

    // Drive Item Operations - delegate to DriveItemOperations
    public Task<IList<FileHandleDto>> ListChildrenAsync(
        string driveId,
        string? itemId = null,
        CancellationToken ct = default)
        => _driveItemOps.ListChildrenAsync(driveId, itemId, ct);

    // `virtual` enables module-boundary test doubles (Moq) of this concrete facade (see UploadSmallAsync).
    public virtual Task<Stream?> DownloadFileAsync(
        string driveId,
        string itemId,
        CancellationToken ct = default)
        => _driveItemOps.DownloadFileAsync(driveId, itemId, ct);

    // `virtual` enables module-boundary test doubles (Moq) of this concrete facade (see UploadSmallAsync).
    public virtual Task<bool> DeleteFileAsync(
        string driveId,
        string itemId,
        CancellationToken ct = default)
        => _driveItemOps.DeleteFileAsync(driveId, itemId, ct);

    /// <summary>
    /// Task 162 (#4105): permanently deletes a drive item (the driveItem <c>permanentDelete</c> action; no recycle bin), app-only
    /// behind the container ownership guard. Only the Office save's removal of ITS OWN unreferenced upload may call it
    /// (<c>OfficeStorageUploader.PermanentDeleteFromSpeAsync</c>, pinned by an ArchTest). <c>virtual</c> for module-boundary test
    /// doubles, as <see cref="DeleteFileAsync"/>. Gate pass 1 (K3): conditional on <paramref name="ifMatch"/>, the eTag the caller's
    /// own upload returned; an item that changed since throws <see cref="EtagPreconditionFailedException"/> and is not deleted.
    /// </summary>
    public virtual Task<bool> PermanentDeleteAsync(
        string driveId,
        string itemId,
        string ifMatch,
        CancellationToken ct = default)
        => _driveItemOps.PermanentDeleteFileAsync(driveId, itemId, ifMatch, ct);

    public Task<FileHandleDto?> GetFileMetadataAsync(
        string driveId,
        string itemId,
        CancellationToken ct = default)
        => _driveItemOps.GetFileMetadataAsync(driveId, itemId, ct);

    /// <inheritdoc />
    public virtual Task<FileHandleDto?> GetFileMetadataUncachedAsync(
        string driveId,
        string itemId,
        CancellationToken ct = default)
        => _driveItemOps.GetFileMetadataUncachedAsync(driveId, itemId, ct);

    public Task<FileHandleDto?> GetFileMetadataAsUserAsync(
        HttpContext ctx,
        string driveId,
        string itemId,
        CancellationToken ct = default)
        => _driveItemOps.GetFileMetadataAsUserAsync(ctx, driveId, itemId, ct);

    /// <inheritdoc />
    /// <remarks><c>virtual</c> (task 166 f1): the module-boundary test double of <c>DocumentContainerRelocator</c>
    /// substitutes it, as the upload / download / delete siblings already are.</remarks>
    public virtual Task<SpeItemCreator?> GetItemCreatorAsync(string driveId, string itemId, CancellationToken ct = default)
        => _driveItemOps.GetItemCreatorAsync(driveId, itemId, ct);

    public Task<Stream?> DownloadFileAsUserAsync(
        HttpContext ctx,
        string driveId,
        string itemId,
        CancellationToken ct = default)
        => _driveItemOps.DownloadFileAsUserAsync(ctx, driveId, itemId, ct);

    public Task<Stream?> DownloadFileVersionAsUserAsync(
        HttpContext ctx,
        string driveId,
        string itemId,
        string versionId,
        CancellationToken ct = default)
        => _driveItemOps.DownloadFileVersionAsUserAsync(ctx, driveId, itemId, versionId, ct);

    public Task<string?> GetCurrentVersionIdAsUserAsync(
        HttpContext ctx,
        string driveId,
        string itemId,
        CancellationToken ct = default)
        => _driveItemOps.GetCurrentVersionIdAsUserAsync(ctx, driveId, itemId, ct);

    /// <inheritdoc />
    /// <remarks><c>virtual</c> (bff-performance-r1 task 020): the communication post-send archive reads the version a send recorded
    /// through it, and its module-boundary test double substitutes it, as <see cref="DownloadFileVersionAsync"/> already is.</remarks>
    public virtual Task<string?> GetCurrentVersionIdAsync(
        string driveId,
        string itemId,
        CancellationToken ct = default)
        => _driveItemOps.GetCurrentVersionIdAsync(driveId, itemId, ct);

    // unified-access-control-r2: app-only version-history list, backing
    // GET /api/v1/external/projects/{id}/documents/{documentId}/versions and, since task 171 (the OBO list was
    // deleted), GET /api/documents/{documentId}/versions. Both authorize on the Dataverse side first.
    // `virtual` (task 166, owner round 45 item 1): the relocation's version replay lists the source's history through it,
    // and its module-boundary test double substitutes it (see UploadSmallAsync).
    public virtual Task<IReadOnlyList<VersionInfoDto>?> ListFileVersionsAsync(
        string driveId,
        string itemId,
        CancellationToken ct = default)
        => _driveItemOps.ListFileVersionsAsync(driveId, itemId, ct);

    /// <summary>
    /// App-only download of a specific PRIOR version (unified-access-control-r2 task 166, owner round 45 item 1, for the
    /// relocation's version replay; task 171 added it to <see cref="ISpeFileOperations"/> for the document version route
    /// and Compose's row-backed save, both behind a Dataverse decision). Performs NO authorization. <c>virtual</c> for the
    /// module-boundary double.
    /// </summary>
    public virtual Task<Stream?> DownloadFileVersionAsync(
        string driveId,
        string itemId,
        string versionId,
        CancellationToken ct = default)
        => _driveItemOps.DownloadFileVersionAsync(driveId, itemId, versionId, ct);

    public Task<FilePreviewDto> GetPreviewUrlAsync(
        string driveId,
        string itemId,
        string? correlationId = null,
        CancellationToken ct = default)
        => _driveItemOps.GetPreviewUrlAsync(driveId, itemId, correlationId, ct);

    /// <summary>
    /// Resolve a container ID to its drive ID.
    /// Drive IDs start with "b!" (base64-encoded SharePoint site reference).
    /// Container IDs are GUIDs like "a1234567-89ab-cdef-0123-456789abcdef".
    /// If the input is already a drive ID, returns it unchanged.
    /// </summary>
    public async Task<string> ResolveDriveIdAsync(string containerOrDriveId, CancellationToken ct = default)
    {
        // Drive IDs from SharePoint typically start with "b!" (base64-encoded site reference)
        // If it already starts with "b!", it's a drive ID - return as-is
        if (containerOrDriveId.StartsWith("b!", StringComparison.OrdinalIgnoreCase))
        {
            return containerOrDriveId;
        }

        // Otherwise, it might be a container ID (GUID format) - try to resolve it
        var containerDrive = await _containerOps.GetContainerDriveAsync(containerOrDriveId, ct);
        if (containerDrive == null)
        {
            throw new InvalidOperationException($"Could not resolve container {containerOrDriveId} to drive ID");
        }

        return containerDrive.Id;
    }

    // =============================================================================
    // USER CONTEXT METHODS (OBO Flow) — what is left after task 171 (owner round 69, broker-only): container listing,
    // the user-info / capability probes, and the Compose "Path B" byte reads/writes for documents with NO
    // sprk_document row (see ISpeFileOperations remarks). Every row-backed byte path is app-only above.
    // =============================================================================

    // Container Operations (user context)
    public Task<IList<ContainerDto>> ListContainersAsUserAsync(
        HttpContext ctx,
        Guid containerTypeId,
        CancellationToken ct = default)
        => _containerOps.ListContainersAsUserAsync(ctx, containerTypeId, ct);

    // UploadSmallAsUserAsync (both overloads) DELETED 2026-10-06 (task 171): every record-backed caller now writes
    // app-only through UploadSmallAsync above, after a Dataverse decision and a server-derived container.

    /// <summary>
    /// OBO small upload into the configured STAGING container — chat persist, chat Word export, workspace pre-fill only.
    /// See <see cref="UploadSessionManager.UploadSmallToStagingAsUserAsync"/> for why these stay OBO (task 171,
    /// escalation trigger 2). <c>virtual</c> for the module-boundary test double.
    /// </summary>
    public virtual Task<FileHandleDto?> UploadSmallToStagingAsUserAsync(
        HttpContext ctx,
        string containerId,
        string path,
        Stream content,
        CancellationToken ct = default)
        => _uploadManager.UploadSmallToStagingAsUserAsync(ctx, containerId, path, content, ct);

    // `virtual` (spaarkeai-word-add-in-r1 task 023) for the same module-boundary-test-double reason as
    // UploadSmallAsync/DeleteFileAsync: the Office version save (FR-11) writes a new SPE version of an
    // EXISTING drive item through this call, and the one-row + same-item invariants are only verifiable if a
    // test can observe which item was written — and prove, on refusal paths, that nothing was. No behaviour change.
    public virtual Task<FileHandleDto?> ReplaceFileContentAsUserAsync(
        HttpContext ctx,
        string driveId,
        string itemId,
        Stream content,
        CancellationToken ct = default)
        => _uploadManager.ReplaceFileContentAsUserAsync(ctx, driveId, itemId, content, ct);

    public Task<FileHandleDto?> ReplaceFileContentAsUserAsync(
        HttpContext ctx,
        string driveId,
        string itemId,
        Stream content,
        string? ifMatch,
        CancellationToken ct = default)
        => _uploadManager.ReplaceFileContentAsUserAsync(ctx, driveId, itemId, content, ifMatch, ct);

    /// <summary>
    /// App-only replace of an EXISTING item's content with optional <c>If-Match</c> (task 171): the Office version save
    /// and Compose's row-backed save, each after a Dataverse WRITE decision on the document and the pointer check.
    /// <c>virtual</c> for the same module-boundary-test-double reason as the OBO twin above.
    /// </summary>
    public virtual Task<FileHandleDto?> ReplaceFileContentAsync(
        string driveId,
        string itemId,
        Stream content,
        string? ifMatch,
        CancellationToken ct = default)
        => _uploadManager.ReplaceFileContentAsync(driveId, itemId, content, ifMatch, ct);

    public Task<ChunkUploadResponse> UploadChunkAsUserAsync(
        string userToken,
        string uploadSessionUrl,
        string contentRange,
        byte[] chunkData,
        CancellationToken ct = default)
        => _uploadManager.UploadChunkAsUserAsync(userToken, uploadSessionUrl, contentRange, chunkData, ct);

    // User Operations
    public Task<UserInfoResponse?> GetUserInfoAsync(
        HttpContext ctx,
        CancellationToken ct = default)
        => _userOps.GetUserInfoAsync(ctx, ct);

    public Task<UserCapabilitiesResponse> GetUserCapabilitiesAsync(
        HttpContext ctx,
        string containerId,
        CancellationToken ct = default)
        => _userOps.GetUserCapabilitiesAsync(ctx, containerId, ct);

    // =========================================================================
    // App-only facades for FileAccessEndpoints (CICD-088b — ADR-007 §1; task 171 moved them off OBO). They delegate
    // to DriveItemOperations so the Microsoft.Graph types stay in Infrastructure.Graph and never appear in endpoint
    // IL. `virtual` so a route test can observe the call (and prove, on a denial, that none was made) at this facade.
    // =========================================================================

    public virtual Task<string?> GetEmbedPreviewUrlAsync(
        string driveId,
        string itemId,
        IDictionary<string, object>? additionalData = null,
        CancellationToken ct = default)
        => _driveItemOps.GetEmbedPreviewUrlAsync(driveId, itemId, additionalData, ct);

    public virtual Task<SpeDriveItemSummary?> GetDriveItemAsync(
        string driveId,
        string itemId,
        IEnumerable<string>? selectFields = null,
        CancellationToken ct = default)
        => _driveItemOps.GetDriveItemAsync(driveId, itemId, selectFields, ct);

    /// <summary>
    /// The drive item at a root-relative path (app-only), or null. See <see cref="DriveItemOperations.GetDriveItemByPathAsync"/>.
    /// <c>virtual</c> for the same module-boundary-test-double reason as <see cref="GetDriveItemAsync"/>.
    /// </summary>
    public virtual Task<SpeDriveItemSummary?> GetDriveItemByPathAsync(
        string driveId,
        string path,
        CancellationToken ct = default)
        => _driveItemOps.GetDriveItemByPathAsync(driveId, path, ct);

    /// <summary>
    /// FR-01 (task 012): resolves an absolute document URL to the SPE drive item it names, as the caller, via
    /// Graph <c>/shares</c>. See <see cref="DriveItemOperations.ResolveSharedItemAsUserAsync"/>.
    /// </summary>
    /// <remarks>
    /// <c>virtual</c> so a test can substitute resolution at this facade — the seam ADR-007 designates for SPE
    /// access — instead of faking Graph SDK internals (transport-shaped mocking, banned by ADR-038). Same
    /// precedent as <see cref="CreateContainerAsync"/>.
    /// </remarks>
    public virtual Task<SpeSharedItemResolution> ResolveSharedItemAsUserAsync(
        HttpContext ctx,
        Uri documentUrl,
        CancellationToken ct = default)
        => _driveItemOps.ResolveSharedItemAsUserAsync(ctx, documentUrl, ct);

    // =========================================================================
    // SPE change-detection facade (spaarkeai-compose-r2 FR-26, task 052)
    //
    // ADR-007: this is the ONLY place the Graph subscription/delta SDK types live.
    // Callers above the facade (Services/Compose/SpeSyncOrchestrator) receive DTOs.
    // App-only (managed identity, ADR-028) via SpeContainerOwnershipGuard (task 227d): a drive this
    // stamp does not own is refused before Graph is called.
    // API shape mirrors the proven Services/Communication/GraphSubscriptionManager.
    // =========================================================================

    /// <inheritdoc />
    public async Task<SpeSubscriptionDto> CreateDriveRootSubscriptionAsync(
        string driveId,
        string notificationUrl,
        string clientState,
        DateTimeOffset expirationDateTime,
        CancellationToken ct = default)
    {
        var graph = await RequireOwnership().ForOwnedContainerAsync(driveId, ct).ConfigureAwait(false);
        var subscription = new Subscription
        {
            ChangeType = "updated",
            NotificationUrl = notificationUrl,
            Resource = $"drives/{driveId}/root",
            ExpirationDateTime = expirationDateTime,
            ClientState = clientState
        };

        var created = await graph.Subscriptions.PostAsync(subscription, cancellationToken: ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                $"Graph returned a null subscription creating a webhook for drive {driveId}.");

        return MapSubscription(created);
    }

    /// <inheritdoc />
    public async Task<SpeSubscriptionDto> RenewSubscriptionAsync(
        string subscriptionId,
        DateTimeOffset newExpirationDateTime,
        CancellationToken ct = default)
    {
        // A subscription id names no container; Graph lets an app manage only subscriptions it created.
        var graph = RequireOwnership().ForTypeWideOperation();
        var renewal = new Subscription { ExpirationDateTime = newExpirationDateTime };

        var updated = await graph.Subscriptions[subscriptionId]
            .PatchAsync(renewal, cancellationToken: ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                $"Graph returned a null subscription renewing {subscriptionId}.");

        return MapSubscription(updated);
    }

    /// <inheritdoc />
    public async Task DeleteSubscriptionAsync(string subscriptionId, CancellationToken ct = default)
    {
        var graph = RequireOwnership().ForTypeWideOperation();
        await graph.Subscriptions[subscriptionId].DeleteAsync(cancellationToken: ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<SpeDeltaResult> EnumerateDriveDeltaAsync(
        string driveId,
        string? deltaLink,
        CancellationToken ct = default)
    {
        var graph = await RequireOwnership().ForOwnedContainerAsync(driveId, ct).ConfigureAwait(false);
        EnsureDeltaLinkTargetsDrive(deltaLink, driveId);
        var changes = new List<SpeDriveChange>();

        // Initial call: /drives/{id}/items/root/delta. Subsequent rounds replay the stored
        // @odata.deltaLink (which carries the token). Page through @odata.nextLink until the
        // response carries a terminal @odata.deltaLink — that becomes the advanced token.
        var response = deltaLink is null
            ? await graph.Drives[driveId].Items["root"].Delta
                .GetAsDeltaGetResponseAsync(cancellationToken: ct).ConfigureAwait(false)
            : await graph.Drives[driveId].Items["root"].Delta
                .WithUrl(deltaLink)
                .GetAsDeltaGetResponseAsync(cancellationToken: ct).ConfigureAwait(false);

        string? advancedDeltaLink = null;

        while (response is not null)
        {
            if (response.Value is not null)
            {
                foreach (var item in response.Value)
                {
                    if (!string.IsNullOrEmpty(item.Id))
                    {
                        changes.Add(new SpeDriveChange(
                            ItemId: item.Id!,
                            Name: item.Name,
                            ETag: item.ETag,
                            Deleted: item.Deleted is not null));
                    }
                }
            }

            if (!string.IsNullOrEmpty(response.OdataDeltaLink))
            {
                advancedDeltaLink = response.OdataDeltaLink;
                break;
            }

            if (string.IsNullOrEmpty(response.OdataNextLink))
            {
                break;
            }

            response = await graph.Drives[driveId].Items["root"].Delta
                .WithUrl(response.OdataNextLink)
                .GetAsDeltaGetResponseAsync(cancellationToken: ct).ConfigureAwait(false);
        }

        return new SpeDeltaResult(changes, advancedDeltaLink);
    }

    private SpeContainerOwnershipGuard RequireOwnership()
        => _ownership ?? throw new InvalidOperationException(
                "SpeFileStore was constructed without a SpeContainerOwnershipGuard; SPE subscription/delta " +
                "operations require app-only Graph access. Resolve SpeFileStore from DI.");

    /// <summary>
    /// A stored delta link is replayed verbatim, carrying the app-only token. It must be a Graph URL for
    /// the drive just checked — otherwise the ownership check would vouch for one drive while the request
    /// read another (or sent the token to another host).
    /// </summary>
    internal static void EnsureDeltaLinkTargetsDrive(string? deltaLink, string driveId)
    {
        if (deltaLink is null)
        {
            return;
        }

        // The PATH must start with /{version}/drives/{driveId}/ — the query string is not inspected (a drive id
        // smuggled into it must not satisfy the check), and dot-segments are normalised by Uri first.
        var isGraph = Uri.TryCreate(deltaLink, UriKind.Absolute, out var uri)
                      && uri.Scheme == Uri.UriSchemeHttps
                      && string.Equals(uri.Host, "graph.microsoft.com", StringComparison.OrdinalIgnoreCase);
        var path = isGraph ? Uri.UnescapeDataString(uri!.AbsolutePath) : string.Empty;
        var targetsDrive = path.StartsWith($"/v1.0/drives/{driveId}/", StringComparison.Ordinal)
                           || path.StartsWith($"/beta/drives/{driveId}/", StringComparison.Ordinal);

        if (!targetsDrive)
        {
            throw new InvalidOperationException(
                $"Stored delta link does not target drive {driveId} on Microsoft Graph; refusing to replay it.");
        }
    }

    private static SpeSubscriptionDto MapSubscription(Subscription subscription)
        => new(
            SubscriptionId: subscription.Id
                ?? throw new InvalidOperationException("Graph subscription is missing its id."),
            Resource: subscription.Resource ?? string.Empty,
            ExpirationDateTime: subscription.ExpirationDateTime
                ?? throw new InvalidOperationException("Graph subscription is missing its expirationDateTime."));
}
