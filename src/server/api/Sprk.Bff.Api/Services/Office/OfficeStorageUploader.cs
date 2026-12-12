using Microsoft.Extensions.Logging;
using Sprk.Bff.Api.Infrastructure.Graph;

namespace Sprk.Bff.Api.Services.Office;

/// <summary>
/// Handles file upload to SharePoint Embedded (SPE) via the SpeFileStore facade.
/// Extracted from OfficeService to enforce single responsibility.
/// </summary>
/// <remarks>
/// Per ADR-007, all SPE operations go through SpeFileStore — no direct Graph SDK usage.
/// This service contains NO direct Microsoft.Graph references (only SpeFileStore).
/// </remarks>
public class OfficeStorageUploader
{
    private readonly SpeFileStore _speFileStore;
    private readonly ILogger<OfficeStorageUploader> _logger;

    public OfficeStorageUploader(
        SpeFileStore speFileStore,
        ILogger<OfficeStorageUploader> logger)
    {
        _speFileStore = speFileStore;
        _logger = logger;
    }

    /// <summary>
    /// Outcome of <see cref="UploadToSpeAsync"/>. Task 025 (spaarkeai-word-add-in-r1):
    /// <see cref="IsNameCollision"/> distinguishes a refused-before-any-bytes-moved name collision
    /// (the caller passed <see cref="Sprk.Bff.Api.Models.ConflictBehavior.Fail"/> and Graph refused the
    /// PUT atomically, leaving the existing item untouched) from every other upload failure —
    /// <see cref="Success"/> is <c>false</c> for both, but only a collision is safe to re-offer to the
    /// user as a choice rather than a bare retry. <see cref="FileName"/> is the name the item ACTUALLY
    /// holds in SPE on success: identical to the requested name under Replace/Fail, but DIFFERENT under
    /// Rename (Graph auto-generates a non-colliding name) — the caller must persist THAT name, not the
    /// one it asked for. <see cref="DriveId"/> is populated even on failure (it is resolved before the
    /// upload is attempted), so a collision caller can still look up what already owns the name.
    /// Task 162 gate pass 1 (K3): <see cref="ETag"/> is the eTag the upload response carried, the precondition of a later
    /// permanent delete of this item. (F4): <see cref="CreatedByThisUpload"/> is <c>true</c> only when the upload provably created
    /// the item: a success under <see cref="Sprk.Bff.Api.Models.ConflictBehavior.Fail"/> (an existing name is refused) or
    /// <see cref="Sprk.Bff.Api.Models.ConflictBehavior.Rename"/> (a new item, under a free name). Under
    /// <see cref="Sprk.Bff.Api.Models.ConflictBehavior.Replace"/> the item may have existed before (a reclaimed orphan, with its own
    /// version history), so it is <c>false</c>: such an item is never permanently deleted.
    /// </summary>
    public sealed record UploadResult(
        bool Success,
        string? DriveId,
        string? ItemId,
        string? FileName,
        string? WebUrl,
        string? Error,
        bool IsNameCollision,
        string? ETag = null,
        bool CreatedByThisUpload = false);

    /// <summary>
    /// Uploads content to SPE and returns the DriveId, ItemId, WebUrl, and any error.
    /// </summary>
    /// <remarks>
    /// <para>Uploads FLAT into the container root. The dormant <c>folderPath</c> parameter was deleted along
    /// with <c>SaveRequest.FolderPath</c>: it was client-supplied, no client ever sent it (zero hits for
    /// <c>folderPath</c> under <c>src/client/**</c>), and in SPE any folder segment in an upload path is
    /// created implicitly by Graph — so the only thing the plumbing could do was mint folders nobody
    /// asked for. Reinstating a caller-chosen folder would also reinstate that side effect.</para>
    /// <para><b>Task 025 — <paramref name="conflictBehavior"/>.</b> Defaults to
    /// <see cref="Sprk.Bff.Api.Models.ConflictBehavior.Fail"/> so a same-named collision REFUSES before
    /// any bytes move, mirroring the OBO path's own default-to-Fail posture
    /// (<c>OBOEndpoints.ResolveConflictBehavior</c>) and the already-shipped external-upload precedent
    /// (<c>ExternalProjectDataEndpoints.UploadDocument</c>). This is the FIXED value <see cref="OfficeService"/>
    /// passes for an ordinary create; it also passes
    /// <see cref="Sprk.Bff.Api.Models.ConflictBehavior.Rename"/> for the pane's explicit "Keep both" retry —
    /// two states, never a resolver. The historical caller-visible default of this method — silently
    /// replacing a same-named file — is <see cref="Sprk.Bff.Api.Models.ConflictBehavior.Replace"/> and is
    /// no longer the default; the one caller (<c>OfficeService.SaveAsync</c>) now always states its choice
    /// explicitly, per the same "MUST always be stated explicitly" rule <c>UploadSessionManager</c> already
    /// documents for the facade.</para>
    /// </remarks>
    public async Task<UploadResult> UploadToSpeAsync(
        string containerId,
        string fileName,
        Stream content,
        CancellationToken cancellationToken,
        Sprk.Bff.Api.Models.ConflictBehavior conflictBehavior = Sprk.Bff.Api.Models.ConflictBehavior.Fail)
    {
        _logger.LogDebug(
            "Uploading to SPE container {ContainerId}, file {FileName} (flat container root, conflictBehavior={ConflictBehavior})",
            containerId,
            fileName,
            conflictBehavior);

        // Resolved before the try's remaining work so a collision (caught below) can still report WHERE
        // the collision happened — the resolve itself failing is an "every other upload failure" case.
        string? driveId = null;
        try
        {
            // Resolve container to drive ID
            driveId = await _speFileStore.ResolveDriveIdAsync(containerId, cancellationToken);

            // Upload using SpeFileStore (ADR-007) — the file name IS the path; no folder segments.
            //
            // SANITIZED 2026-08-29 at THIS layer as well as at the caller. OfficeService already sanitizes
            // all three of its branches, but the ROOT CAUSE of the mystery folders was precisely one of
            // those branches forgetting to: the email branch sanitized and the document branch did not, for
            // as long as the feature existed. This uploader is where the value stops being "a name" and
            // becomes "a path", so it is the last place that can still be honest about it. The double call
            // is idempotent (sanitizing a sanitized name is a no-op).
            var uploadPath = SpeUploadPath.SanitizeFileName(fileName);
            var result = await _speFileStore.UploadSmallAsync(driveId, uploadPath, content, conflictBehavior, cancellationToken);

            if (result != null)
            {
                _logger.LogInformation(
                    "File uploaded to SPE: DriveId={DriveId}, ItemId={ItemId}, Name={Name}",
                    driveId,
                    result.Id,
                    result.Name);

                return new UploadResult(
                    Success: true, DriveId: driveId, ItemId: result.Id, FileName: result.Name,
                    WebUrl: result.WebUrl, Error: null, IsNameCollision: false,
                    ETag: result.ETag,
                    CreatedByThisUpload: conflictBehavior != Sprk.Bff.Api.Models.ConflictBehavior.Replace);
            }

            return new UploadResult(
                Success: false, DriveId: driveId, ItemId: null, FileName: null,
                WebUrl: null, Error: "Upload returned null result", IsNameCollision: false);
        }
        // Task 025: reached only when conflictBehavior is Fail (or, in principle, Rename racing another
        // writer) — the caller explicitly asked to be told about a name collision rather than silently
        // overwriting. Graph refuses the PUT atomically: the existing item is UNTOUCHED, no bytes moved.
        catch (SpaarkeStorageException ex) when (ex.StatusCode == 409)
        {
            _logger.LogInformation(
                "SPE upload collision for {FileName} (conflictBehavior={ConflictBehavior}); existing item left intact.",
                fileName,
                conflictBehavior);
            return new UploadResult(
                Success: false, DriveId: driveId, ItemId: null, FileName: null,
                WebUrl: null, Error: ex.Message, IsNameCollision: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SPE upload failed for {FileName}", fileName);
            return new UploadResult(
                Success: false, DriveId: driveId, ItemId: null, FileName: null,
                WebUrl: null, Error: ex.Message, IsNameCollision: false);
        }
    }

    /// <summary>
    /// FR-C3 (email-communication-intelligence-r2, R-3): deletes a just-uploaded SPE drive item that turned out
    /// to be a byte-identical content DUPLICATE — the office save path suppressed the second document AND skips
    /// finalization, so this transient blob is now truly unreferenced (gate-after-write cleanup). Best-effort /
    /// non-fatal: a failed cleanup logs and returns false; it NEVER fails the save (the dedup already succeeded).
    /// Called only after <see cref="OfficeDocumentPersistence.IsUploadUnreferencedAsync"/> has proven that no
    /// <c>sprk_document</c> points at the item (task 046): under the path-keyed <c>Replace</c> upload, the item THIS
    /// request uploaded can be an existing document's own file, and this method cannot tell the difference.
    /// </summary>
    public async Task<bool> DeleteFromSpeAsync(string driveId, string itemId, CancellationToken cancellationToken)
    {
        try
        {
            var deleted = await _speFileStore.DeleteFileAsync(driveId, itemId, cancellationToken);
            _logger.LogInformation(
                "Deleted transient duplicate SPE blob DriveId={DriveId}, ItemId={ItemId} (deleted={Deleted})",
                driveId, itemId, deleted);
            return deleted;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Transient duplicate SPE blob cleanup failed (non-fatal) for DriveId={DriveId}, ItemId={ItemId}",
                driveId, itemId);
            return false;
        }
    }

    /// <summary>
    /// Task 162 fix round 1 (item 6, decision D1): SPE's CURRENT <c>quickXorHash</c> of a drive item, read immediately before the
    /// own-upload removal deletes it, so the caller can confirm the item still holds what its own upload put there (the hash SPE
    /// gave that request's identity read after the upload). <c>null</c> when it cannot be read (absent, not yet populated, a fault,
    /// the container ownership refusal): the caller then deletes nothing. Never throws. Ids only in the log.
    /// </summary>
    public async Task<string?> ReadQuickXorHashAsync(string driveId, string itemId, CancellationToken cancellationToken)
    {
        try
        {
            return await _speFileStore.GetQuickXorHashAsync(driveId, itemId, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read the content hash of DriveId={DriveId}, ItemId={ItemId}.", driveId, itemId);
            return null;
        }
    }

    /// <summary>
    /// Task 162 gate F1 round (K4): the item's CURRENT eTag, read app-only and uncached
    /// (<see cref="SpeFileStore.GetFileMetadataUncachedAsync"/>), or <see langword="null"/> when the item is gone or the read
    /// fails. Never throws. Ids only in the log.
    /// </summary>
    public async Task<string?> ReadCurrentETagAsync(string driveId, string itemId, CancellationToken cancellationToken)
    {
        try
        {
            return (await _speFileStore.GetFileMetadataUncachedAsync(driveId, itemId, cancellationToken))?.ETag;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read the current eTag of DriveId={DriveId}, ItemId={ItemId}.", driveId, itemId);
            return null;
        }
    }

    /// <summary>
    /// Task 162 fix round 1 (decision D4): what <see cref="PermanentDeleteFromSpeAsync"/> did. Only <see cref="Deleted"/> means
    /// the item is gone for good; the caller treats the other two as "not removed yet" and falls back to the recycle-bin delete.
    /// </summary>
    public enum PermanentDeleteOutcome
    {
        /// <summary>Graph accepted the permanent delete: the item is gone, not in the recycle bin.</summary>
        Deleted,

        /// <summary>Graph answered 404 for the item: it was not deleted by this call, and where it is cannot be told.</summary>
        NotFound,

        /// <summary>Any other answer (refused, not supported, a fault, a timeout): the item was not deleted.</summary>
        Failed,

        /// <summary>
        /// Gate pass 1 (K3): Graph answered 412 to the <c>If-Match</c> precondition: the item changed after the caller's upload and
        /// was NOT deleted. The caller must not fall back to any other delete: the item is no longer provably its own upload.
        /// </summary>
        PreconditionFailed,
    }

    /// <summary>
    /// Task 162 (#4105): permanently deletes THIS request's own just-uploaded drive item (no recycle bin). Fix round 1 (D4): the
    /// answer says which of <see cref="PermanentDeleteOutcome"/> happened, so a 404 is no longer the same answer as a refusal.
    /// Never throws. The caller proves, immediately before, that no row references the item, and passes only the ids its own
    /// upload returned. Ids only in the log. Gate pass 1 (K3): conditional on <paramref name="ifMatch"/>, the eTag that upload
    /// returned; a changed item answers <see cref="PermanentDeleteOutcome.PreconditionFailed"/>.
    /// </summary>
    public async Task<PermanentDeleteOutcome> PermanentDeleteFromSpeAsync(
        string driveId, string itemId, string ifMatch, CancellationToken cancellationToken)
    {
        try
        {
            return await _speFileStore.PermanentDeleteAsync(driveId, itemId, ifMatch, cancellationToken)
                ? PermanentDeleteOutcome.Deleted
                : PermanentDeleteOutcome.NotFound;
        }
        catch (EtagPreconditionFailedException)
        {
            _logger.LogWarning(
                "Permanent delete refused for DriveId={DriveId}, ItemId={ItemId}: the item changed after the upload (If-Match)",
                driveId, itemId);
            return PermanentDeleteOutcome.PreconditionFailed;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Permanent delete failed for DriveId={DriveId}, ItemId={ItemId}; the caller falls back to the recycle-bin delete",
                driveId, itemId);
            return PermanentDeleteOutcome.Failed;
        }
    }

    /// <summary>
    /// Outcome of <see cref="WriteNewVersionAsync"/>. <see cref="ErrorCode"/> is an Office error code
    /// (<c>OFFICE_0xx</c>) chosen HERE, where the typed SPE exception is still in hand, so no caller has to
    /// re-derive what went wrong from a message string.
    /// </summary>
    public sealed record VersionWriteResult(
        bool Success,
        string? ItemId,
        string? ItemName,
        string? WebUrl,
        string? ErrorCode,
        string? Error);

    /// <summary>
    /// FR-11 version save (spaarkeai-word-add-in-r1 task 023): writes <paramref name="content"/> as a NEW
    /// VERSION of the EXISTING drive item <paramref name="itemId"/>. The item id is unchanged and the previous
    /// content stays in the item's version history.
    /// </summary>
    /// <remarks>
    /// <para><b>Why item-keyed, and why this call.</b> <see cref="UploadToSpeAsync"/> is PATH-keyed: if the
    /// document had been renamed, or the user typed a different name, a path PUT would mint a SECOND item —
    /// the rename-approximation of versioning that task 023 forbids. <see cref="SpeFileStore.ReplaceFileContentAsync(string, string, Stream, string?, CancellationToken)"/>
    /// PUTs to <c>/drives/{driveId}/items/{itemId}/content</c>, which SharePoint commits as a new version of
    /// that same item. It is the call Compose's save-back uses for "update in place, never mint a
    /// duplicate". ADR-007: it is the facade's; no Graph type crosses into this class.</para>
    /// <para><b>Why app-only (unified-access-control-r2 task 171, owner round 69).</b> This used to write as the
    /// caller (OBO) on the reasoning that Word reached the item as that user. That holds only where the user has a
    /// container role; the add-in also saves a version of a document the user opened by download (a user flagged
    /// external, or a secure document without a just-in-time grant), and SPE refused those with 403. The decision is
    /// the route's Dataverse <c>write</c> gate (<c>OfficeVersionSaveAuthorizationFilter</c>), and
    /// <c>OfficeService.ResolveVersionTargetAsync</c> verifies the row's pointer before this runs. Side effect: SPE's
    /// own version history records the BFF application as the modifier; Spaarke's version list carries the person.</para>
    /// <para>Never throws for an SPE refusal: each typed refusal becomes a <see cref="VersionWriteResult"/> with
    /// a distinct code. A cancellation still propagates.</para>
    /// </remarks>
    public async Task<VersionWriteResult> WriteNewVersionAsync(
        string driveId,
        string itemId,
        Stream content,
        CancellationToken cancellationToken)
    {
        try
        {
            var saved = await _speFileStore.ReplaceFileContentAsync(
                driveId, itemId, content, ifMatch: null, cancellationToken);

            if (saved is null)
            {
                // The facade maps a Graph 404 to null: the row's pointers name an item SPE no longer has.
                // Never recover by uploading a fresh item — that is a second document, not a version.
                _logger.LogWarning(
                    "Version write refused: drive item {ItemId} on drive {DriveId} was not found in SPE.",
                    itemId, driveId);
                return new VersionWriteResult(false, null, null, null, "OFFICE_017",
                    "The document's file was not found in storage.");
            }

            if (!string.Equals(saved.Id, itemId, StringComparison.Ordinal))
            {
                // A PUT to /items/{id}/content cannot answer with a different item. If it ever does, the
                // one-item invariant is already broken somewhere below the facade: report it, never paper over it.
                _logger.LogError(
                    "Version write returned drive item {ReturnedItemId}, not the targeted {ItemId} (drive {DriveId}).",
                    saved.Id, itemId, driveId);
                return new VersionWriteResult(false, saved.Id, saved.Name, saved.WebUrl, "OFFICE_012",
                    "Storage answered the version write with a different item.");
            }

            _logger.LogInformation(
                "New SPE version written: DriveId={DriveId}, ItemId={ItemId}, Size={Size}",
                driveId, itemId, saved.Size);

            return new VersionWriteResult(true, saved.Id, saved.Name, saved.WebUrl, null, null);
        }
        catch (DocumentLockedByWordException ex)
        {
            _logger.LogWarning(ex,
                "Version write refused: drive item {ItemId} on drive {DriveId} is locked.", itemId, driveId);
            return new VersionWriteResult(false, null, null, null, "OFFICE_019",
                "The document is locked for editing, so a new version could not be written.");
        }
        catch (UnauthorizedAccessException ex)
        {
            // App-only since task 171, so a 403 here is SPE refusing the BFF identity (a registration problem), not the
            // caller — the caller's Write was decided by the route filter. Kept on OFFICE_009 so the pane's message holds.
            _logger.LogWarning(ex,
                "Version write refused: SharePoint Embedded denied the BFF identity on drive item {ItemId} on drive {DriveId}.",
                itemId, driveId);
            return new VersionWriteResult(false, null, null, null, "OFFICE_009",
                "You do not have permission to write this document's file.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Version write failed for drive item {ItemId} on drive {DriveId}.", itemId, driveId);
            return new VersionWriteResult(false, null, null, null, "OFFICE_012", ex.Message);
        }
    }

    /// <summary>
    /// Task 047 (spaarkeai-word-add-in-r1): does drive item <paramref name="itemId"/> CURRENTLY hold exactly
    /// <paramref name="expected"/>? <c>true</c> or <c>false</c> when its content was read and compared; <c>null</c>
    /// when it could not be read (item missing, Graph failure). An unknown is never "the same".
    /// </summary>
    /// <remarks>
    /// <para>Reads the item's current content through the facade (ADR-007; app-only, the identity the version path's
    /// content-identity read already uses) and compares it byte for byte. It stops at the first difference and never
    /// reads more than <c>expected.Length + 1</c> bytes. The content is compared, never returned.</para>
    /// <para>Why bytes, not SPE's <c>quickXorHash</c>: comparing hashes would need the request's bytes hashed with
    /// QuickXorHash here, and a local reimplementation that disagreed with SPE would fail silently. A byte compare
    /// cannot disagree with what SPE holds.</para>
    /// </remarks>
    public async Task<bool?> ItemHoldsContentAsync(
        string driveId,
        string itemId,
        ReadOnlyMemory<byte> expected,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var current = await _speFileStore.DownloadFileAsync(driveId, itemId, cancellationToken);
            if (current is null)
            {
                return null;
            }

            return await ContentEqualsAsync(current, expected, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Could not read drive item {ItemId} on drive {DriveId} to compare its current content.", itemId, driveId);
            return null;
        }
    }

    private static async Task<bool> ContentEqualsAsync(Stream stream, ReadOnlyMemory<byte> expected, CancellationToken cancellationToken)
    {
        var buffer = new byte[Math.Min(81920, expected.Length + 1)];
        var offset = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(), cancellationToken);
            if (read == 0)
            {
                return offset == expected.Length;
            }

            if (offset + read > expected.Length
                || !buffer.AsSpan(0, read).SequenceEqual(expected.Span.Slice(offset, read)))
            {
                return false;
            }

            offset += read;
        }
    }
}
