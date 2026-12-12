using Sprk.Bff.Api.Models.Ai;

namespace Sprk.Bff.Api.Services.Ai;

/// <summary>
/// Centralized helper that enqueues post-upload RAG indexing for files written to
/// SharePoint Embedded via the BFF upload pipeline. Single seam — every BFF upload
/// endpoint that writes to SPE calls this after success.
/// </summary>
/// <remarks>
/// <para>
/// Introduced by the upload-indexing centralization fix (scope extension to
/// multi-container-multi-index-r1) to close the architectural gap where files
/// uploaded via the Create* wizards (Matter / Project / WorkAssignment / Event)
/// landed in SPE but were never enqueued for tenant RAG indexing — and the
/// SprkChat persist path had the same gap.
/// </para>
/// <para>
/// The implementation:
/// <list type="bullet">
///   <item>Names no index (field-mapping-server-write-path-r1 task 041, FR-40): every file lands in the
///     content type's index, <see cref="ISearchIndexNameResolver.GetDefaultIndexName"/>.</item>
///   <item>Uses idempotency key <c>rag-index-{driveId}-{itemId}</c> so duplicate
///     uploads (e.g., client retries) don't double-index.</item>
///   <item>Is non-fatal — failure to enqueue is logged at WARN; never propagates
///     to the caller. RAG indexing is best-effort; the SPE upload contract with
///     the user is what matters.</item>
///   <item>Skips enqueue when the feature flag is off, the file is empty, the
///     content type is non-indexable (video/audio/archives), the file exceeds
///     the size cap, or tenant context is missing.</item>
/// </list>
/// </para>
/// <para>
/// Replaces previously duplicated inline enqueue blocks in
/// <see cref="Workers.Office.UploadFinalizationWorker"/>,
/// <see cref="Services.Communication.IncomingCommunicationProcessor"/>, and
/// several internal AI flow sites (see design doc §3.3).
/// </para>
/// </remarks>
public interface IPostUploadIndexingEnqueuer
{
    /// <summary>
    /// Synchronously indexes a USER-OBO-uploaded SPE file in the OBO request scope
    /// via <see cref="IFileIndexingService.IndexFileAsync"/>. Use from BFF endpoints
    /// that handle user-initiated uploads (Create* wizards, SprkChat persist).
    /// </summary>
    /// <param name="request">Upload outcome + context. <see cref="PostUploadIndexingRequest.TenantId"/>,
    /// <see cref="PostUploadIndexingRequest.DriveId"/>, <see cref="PostUploadIndexingRequest.ItemId"/>,
    /// and <see cref="PostUploadIndexingRequest.FileName"/> are required.</param>
    /// <param name="httpContext">HTTP context — used for the OBO read when the request names no
    /// <c>sprk_document</c> (a drive item no record stands behind).</param>
    /// <param name="ct">Cancellation token (request-scope).</param>
    /// <returns>Result indicating whether indexing succeeded, was skipped, or failed.</returns>
    /// <remarks>
    /// <see cref="IFileIndexingService.IndexFileAsync"/> reads app-only, after the document-pointer check, when
    /// the request names a document, and OBO only when it names none (unified-access-control-r2 task 171;
    /// <c>.claude/constraints/auth.md</c>, "SPE File Access — broker-only byte identity"). The 2026-06-08
    /// writer-identity rule in <c>sdap-auth-patterns.md</c> Pattern 4 is superseded for record-backed files.
    /// </remarks>
    Task<PostUploadIndexingResult> EnqueueIfApplicableAsync(
        PostUploadIndexingRequest request,
        HttpContext httpContext,
        CancellationToken ct);

    /// <summary>
    /// Asynchronously enqueues app-only RAG indexing via Service Bus (<c>RagIndexingJobHandler</c>), for a file a
    /// <c>sprk_document</c> stands behind or one the BFF wrote itself — background workers (<c>UploadFinalizationWorker</c>,
    /// <c>IncomingCommunicationProcessor</c>, <c>AnalysisResultPersistence</c>), the external upload route, and the
    /// document attach route (<c>POST /api/v1/documents/{id}/file</c>, bff-performance-r1 FR-02).
    /// </summary>
    /// <param name="request">Indexing request. Same shape as the OBO method.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Result indicating whether the job was submitted, skipped, or failed.</returns>
    /// <remarks>
    /// **Who may call it** (<c>.claude/constraints/auth.md</c>, "SPE File Access — broker-only byte identity"):
    /// contexts where the file was written by the BFF's Managed Identity (app-only) — Office Add-in
    /// finalization, Email-to-Document processing, internal AI workflow re-index, and the external SPA's
    /// document upload (<c>ExternalProjectDataEndpoints.UploadDocumentForParent</c>, which writes the bytes
    /// app-only through <c>ISpeFileOperations.UploadSmallAsync</c>; task 063). Since task 171 an app-only job can
    /// also read user-uploaded files, so the writer-identity restriction of Pattern 4 no longer decides
    /// readability: the handler reads app-only after the document-pointer check. The document attach route queues a
    /// user upload here once the pointer is stamped, naming the uploader so a final failure reaches them as one bell.
    /// </remarks>
    Task<PostUploadIndexingResult> EnqueueAppOnlyIfApplicableAsync(
        PostUploadIndexingRequest request,
        CancellationToken ct);
}

/// <summary>
/// Input contract for <see cref="IPostUploadIndexingEnqueuer.EnqueueIfApplicableAsync"/>.
/// Every BFF upload endpoint builds one of these after a successful SPE write.
/// </summary>
/// <param name="TenantId">Azure AD tenant ID for the upload. Required — empty/missing
/// triggers a skip with ERROR log (indicates misconfigured upload path).</param>
/// <param name="DriveId">SPE drive ID. Required.</param>
/// <param name="ItemId">SPE item ID returned by the upload. Required — used in the
/// idempotency key.</param>
/// <param name="FileName">File name (including extension). Required for skip-list
/// evaluation and downstream display.</param>
/// <param name="FileSizeBytes">File size in bytes. Zero triggers a skip
/// (empty file = nothing to index). Null = unknown — size-based skips bypass.
/// (Some callers, like background-finalization workers, don't have the size
/// handy at the enqueue site.)</param>
/// <param name="ContentType">MIME content type if known (may be null when not
/// reported by the upload pipeline). Skip-list filtering uses this when present.</param>
/// <param name="DocumentId">Optional Dataverse <c>sprk_document</c> ID. When the
/// upload created or linked to a Dataverse record, pass it here so the indexer
/// can correlate.</param>
/// <param name="ParentEntity">Optional parent entity context (Matter/Project/etc.) the chunks are
/// filed under. It does not choose the index (task 041).</param>
/// <param name="Source">Identifies the caller for telemetry / debugging. Suggested
/// values: <c>SpeContainerUpload</c>, <c>OboUploadSession</c>,
/// <c>DirectContainerUpload</c>, <c>DirectUploadSession</c>, <c>ChatPersist</c>,
/// <c>OfficeAddin</c>, <c>EmailToDocument</c>, <c>EnqueueEndpoint</c>, <c>ExternalUpload</c>, <c>DocumentAttach</c>.</param>
/// <param name="CorrelationId">Correlation ID for distributed tracing. Should be
/// the inbound request's correlation ID (typically <c>HttpContext.TraceIdentifier</c>
/// or <c>Activity.Current?.Id</c>).</param>
/// <param name="VersionDiscriminator">Task 029 (spaarkeai-word-add-in-r1): set ONLY when the file is a new
/// VERSION of an already-indexed item (an Office version save) — to a value that identifies that individual
/// save (the save's ProcessingJob id). On the app-only path it appends <c>-version-{value}</c> to the
/// idempotency key, so the new version is indexed instead of being skipped as the item's earlier index. Null
/// (the default, and every other caller) keeps the key byte-for-byte. The OBO path does not read it. Its sole role
/// is that idempotency-key suffix: the stale-tail trim runs on every index (GitHub #3304).</param>
/// <param name="UploaderObjectId">bff-performance-r1 FR-02: the Entra object id of the person who uploaded and attached the
/// file, taken from the validated token of the attach request (<c>POST /api/v1/documents/{id}/file</c>). Set only by that
/// route; the app-only job sends that person one bell when the index fails on its final delivery. Null (every other caller):
/// no bell. The OBO path does not read it.</param>
/// <param name="FirstIndex">bff-performance-r1 task 030 review: the file's first index (set only by the attach route). The app-only
/// job then clears no parent when the document row names no record. False (every other caller): unchanged. The OBO path does not
/// read it.</param>
public sealed record PostUploadIndexingRequest(
    string TenantId,
    string DriveId,
    string ItemId,
    string FileName,
    long? FileSizeBytes,
    string? ContentType,
    string? DocumentId,
    ParentEntityContext? ParentEntity,
    string Source,
    string CorrelationId,
    string? VersionDiscriminator = null,
    string? UploaderObjectId = null,
    bool FirstIndex = false);

/// <summary>
/// Outcome of an enqueue attempt. Returned for observability + test assertions —
/// callers do not need to inspect this (the helper handles all logging itself).
/// </summary>
public sealed record PostUploadIndexingResult
{
    /// <summary>Whether a job was actually submitted to Service Bus.</summary>
    public required bool JobSubmitted { get; init; }

    /// <summary>Job ID if submitted, null if skipped or failed.</summary>
    public Guid? JobId { get; init; }

    /// <summary>If skipped, the reason. Null when submitted or failed.</summary>
    public string? SkipReason { get; init; }

    /// <summary>If failed, the exception type name. Null when submitted or skipped.</summary>
    public string? FailureReason { get; init; }

    public static PostUploadIndexingResult Submitted(Guid jobId) =>
        new() { JobSubmitted = true, JobId = jobId };

    public static PostUploadIndexingResult Skipped(string reason) =>
        new() { JobSubmitted = false, SkipReason = reason };

    public static PostUploadIndexingResult Failed(string reason) =>
        new() { JobSubmitted = false, FailureReason = reason };
}
