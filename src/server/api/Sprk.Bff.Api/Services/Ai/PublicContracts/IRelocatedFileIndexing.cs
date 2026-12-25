namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

/// <summary>
/// Public facade (ADR-013) through which document CRUD code keeps the RAG index true to a document whose file was MOVED
/// to another SharePoint Embedded item — unified-access-control-r2 task 166 f1-v1, owner round 37 item 1 — or whose FILING
/// changed while its item stayed (spaarkeai-word-add-in-r1 task 154).
/// </summary>
/// <remarks>
/// <para><b>Why it exists.</b> <c>DocumentContainerRelocator</c> (the legacy migration and every Make Secure move) copies a
/// document's file into its derived container and re-points the row at the COPY, a new item id. The file pipeline keys
/// chunks <c>{speFileId}_{index}</c> and stores the item id on each chunk, so without this the document's chunks keep
/// naming the old item: search returns that stale <c>speFileId</c> next to the row's new drive, a per-result action asks
/// for an item that is not in that drive, and a plain re-index would only ADD the new item's chunks beside the old ones.</para>
/// <para><b>ADR-013.</b> The relocator is CRUD code (<c>Services/Documents</c>); it injects only this interface — never
/// <c>IRagService</c>, <c>IPostUploadIndexingEnqueuer</c> or another AI-internal type. No existing PublicContracts facade
/// indexes or un-indexes a file (owner round 37: extend one if it fits — none does), so this one interface serves both
/// CRUD callers, each with a method of its own: the relocator (<see cref="ReindexRelocatedFileAsync"/>), and the
/// email-document filing mirror, task 154 (<see cref="RefreshRefiledDocumentIndexAsync"/>), whose documents keep their item
/// but change filing, so the index job must re-read the document row's parent (ADR-013 path C: the mirror is CRUD code and
/// takes this facade, not the enqueuer). A third family, BFF app-only uploads (the external upload routes and the Console
/// intake door, through the shared <c>PostUploadFollowUp</c>), indexes a newly written file with
/// <see cref="IndexBffUploadedDocumentAsync"/>.</para>
/// </remarks>
public interface IRelocatedFileIndexing
{
    /// <summary>
    /// Indexes the document's NEW item (an app-only RAG job — the copy is BFF-written, the precondition of that path) and
    /// removes the OLD item's chunks: all of them when the old item is gone, otherwise only those attributed to this
    /// document (the old item is then another record's file and its chunks stay that record's).
    /// </summary>
    /// <returns><see cref="RelocatedFileIndexOutcome.Settled"/> when both are done (or there is nothing to index); otherwise
    /// the reason, which the relocator reports as <c>index-pending</c> and a repeat call retries. Never throws for an
    /// indexing failure.</returns>
    Task<RelocatedFileIndexOutcome> ReindexRelocatedFileAsync(
        RelocatedFileIndexRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Re-indexes a document whose item did NOT move but whose filing (its parent records) changed: one app-only RAG job under
    /// the caller's version discriminator (so the item's earlier index key does not skip it). The job reads the document row's
    /// parent and record fields when it RUNS, so the refreshed chunks take the NEW filing. No chunk is deleted: the item is the
    /// same, and the job replaces the item's chunks.
    /// </summary>
    /// <remarks>Every id is server-side: the caller passes the ids of the document row it has just written (never a request
    /// value) and the tenant is read from configuration here.</remarks>
    /// <returns><see cref="RelocatedFileIndexOutcome.Settled"/> when the job was enqueued or the file is not indexable;
    /// otherwise the reason. Never throws for an indexing failure.</returns>
    Task<RelocatedFileIndexOutcome> RefreshRefiledDocumentIndexAsync(
        RefiledDocumentIndexRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Queues the app-only index job for a file the BFF itself just wrote (an MI upload), or for the first file a person just
    /// attached to the document they created (the document attach route, bff-performance-r1 FR-02; the job reads it app-only
    /// after the document-pointer check, task 171): a new document, so there is nothing to re-key and no chunk to delete. The
    /// job resolves the governing parent from the document row when it RUNS, so no parent is passed. Best effort for the
    /// upload that triggered it: the file and the row are already committed.
    /// </summary>
    /// <remarks>Every value is server-side (the pointers of the file just uploaded and the id of the row just created); the tenant
    /// is read from configuration here, as every app-only indexing producer reads it, unless the attach route passes the
    /// caller's validated tenant (<see cref="UploadedDocumentIndexRequest.CallerTenantId"/>).</remarks>
    /// <returns><see cref="RelocatedFileIndexOutcome.Settled"/> when the job was enqueued or the file is not indexable (or indexing
    /// is switched off: not a failure of this upload); otherwise the enqueue failure's reason. Never throws for an indexing failure.</returns>
    Task<RelocatedFileIndexOutcome> IndexBffUploadedDocumentAsync(
        UploadedDocumentIndexRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Input of <see cref="IRelocatedFileIndexing.ReindexRelocatedFileAsync"/>.</summary>
/// <param name="DocumentId">The <c>sprk_document</c> whose file moved.</param>
/// <param name="DriveId">The drive the document's file is in NOW.</param>
/// <param name="ItemId">The document's item NOW (the copy).</param>
/// <param name="FileName">The item's name (indexability by extension).</param>
/// <param name="FileSizeBytes">The item's size when known.</param>
/// <param name="OldItemId">The item the document named before the move.</param>
/// <param name="OldItemRemoved">The old item no longer exists or no row references it any more: remove ALL its chunks.</param>
/// <param name="PreviousSearchIndexName">The index the document was last stamped into (<c>sprk_searchindexname</c>),
/// where the old chunks are; the tenant default is cleaned as well.</param>
public sealed record RelocatedFileIndexRequest(
    Guid DocumentId,
    string DriveId,
    string ItemId,
    string? FileName,
    long? FileSizeBytes,
    string OldItemId,
    bool OldItemRemoved,
    string? PreviousSearchIndexName);

/// <summary>Input of <see cref="IRelocatedFileIndexing.RefreshRefiledDocumentIndexAsync"/>.</summary>
/// <param name="DocumentId">The re-filed <c>sprk_document</c>.</param>
/// <param name="DriveId">The drive of the document's item (unchanged by the re-file).</param>
/// <param name="ItemId">The document's item (unchanged by the re-file).</param>
/// <param name="FileName">The item's name (indexability by extension).</param>
/// <param name="Source">The <c>Source</c> tag of the index job (telemetry / debugging): the caller's name.</param>
/// <param name="VersionDiscriminator">The job's idempotency discriminator: one per re-file pass, so a repeat of the same pass
/// is collapsed and a later pass is not skipped by the item's earlier index.</param>
public sealed record RefiledDocumentIndexRequest(
    Guid DocumentId,
    string DriveId,
    string ItemId,
    string? FileName,
    string Source,
    string VersionDiscriminator);

/// <summary>Input of <see cref="IRelocatedFileIndexing.IndexBffUploadedDocumentAsync"/>.</summary>
/// <param name="DriveId">The drive of the file the BFF just uploaded.</param>
/// <param name="ItemId">The uploaded item.</param>
/// <param name="FileName">The item's name (indexability by extension).</param>
/// <param name="FileSizeBytes">The item's size when known.</param>
/// <param name="ContentType">The uploaded content type, when known.</param>
/// <param name="DocumentId">The created <c>sprk_document</c> id as text, when known (the job reads the row's parent from it).</param>
/// <param name="Source">The <c>Source</c> tag of the index job (telemetry / debugging): the caller's name.</param>
/// <param name="CorrelationId">The caller's correlation id.</param>
/// <param name="UploaderObjectId">bff-performance-r1 FR-02: the Entra object id of the person who attached the file, from the
/// validated token of the document attach route (<c>POST /api/v1/documents/{id}/file</c>), which is the only caller that sets
/// it. The index job sends that person one bell if it fails on its final delivery. Null: no bell.</param>
/// <param name="CallerTenantId">bff-performance-r1 FR-02: the attaching caller's tenant from their validated token — the tenant the
/// inline <c>index-file</c> route this job replaces writes the chunks under, so search finds them for the same callers. Null (every
/// other caller): the configured tenant, as every app-only producer uses.</param>
/// <param name="FirstIndex">bff-performance-r1 task 030 review: the attach route's file is always a first index, so the job clears no
/// parent when the document row names no record. False (every other caller): unchanged.</param>
public sealed record UploadedDocumentIndexRequest(
    string DriveId,
    string ItemId,
    string FileName,
    long? FileSizeBytes,
    string? ContentType,
    string? DocumentId,
    string Source,
    string CorrelationId,
    string? UploaderObjectId = null,
    string? CallerTenantId = null,
    bool FirstIndex = false);

/// <summary>The result of <see cref="IRelocatedFileIndexing.ReindexRelocatedFileAsync"/>,
/// <see cref="IRelocatedFileIndexing.RefreshRefiledDocumentIndexAsync"/> and
/// <see cref="IRelocatedFileIndexing.IndexBffUploadedDocumentAsync"/>.</summary>
/// <param name="Settled">The index is true to the document's new item.</param>
/// <param name="Detail">What was done, or why it is still pending.</param>
public sealed record RelocatedFileIndexOutcome(bool Settled, string Detail)
{
    /// <summary>Done (or nothing to do).</summary>
    public static RelocatedFileIndexOutcome Done(string detail) => new(true, detail);

    /// <summary>Not done; the repeat call retries.</summary>
    public static RelocatedFileIndexOutcome Pending(string detail) => new(false, detail);
}
