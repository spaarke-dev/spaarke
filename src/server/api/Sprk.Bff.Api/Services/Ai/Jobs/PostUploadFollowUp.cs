using System.Text.Json;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Ai.Jobs;

/// <summary>SPE pointers of a file the BFF just uploaded app-only, handed to the post-upload index request. Server-side only; never returned to a client.</summary>
public sealed record PostUploadFilePointers(string DriveId, string ItemId, string FileName, long? FileSizeBytes, string? WebUrl);

/// <summary>
/// The post-upload follow-up of an app-only upload (index in AI Search, profile the document): shared by the external upload route
/// (task 063) and the Console door (spaarke-intake-pipeline-r1 task 022, decision 13), moved out of <c>ExternalProjectDataEndpoints</c>
/// unchanged in behaviour so the two doors cannot drift. Best effort: never throws.
/// </summary>
public static class PostUploadFollowUp
{
    /// <summary>
    /// How long an upload's response waits for its two post-upload queues (task 063). A healthy Service Bus send
    /// takes well under a second and the client's transient retries a few seconds; past this the namespace is degraded,
    /// and the upload's response must not wait on it.
    /// </summary>
    public static readonly TimeSpan QueueBudget = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Task 063 (owner decision 2026-10-13): queues app-only AI Search indexing and the document profile for a document an
    /// external caller just uploaded, so it is searchable and profiled like an MDA upload. Best-effort: never throws.
    /// </summary>
    /// <remarks>
    /// <para><b>App-only is correct for both.</b> The bytes were written by <see cref="ISpeFileOperations.UploadSmallAsync"/>
    /// (the BFF's app identity), so this is an MI-written file, the precondition of
    /// <see cref="IPostUploadIndexingEnqueuer.EnqueueAppOnlyIfApplicableAsync"/> (<c>.claude/constraints/auth.md</c>). The
    /// external plane has no user token to queue, and neither job needs one: the profile job
    /// (<see cref="AppOnlyDocumentAnalysisJobHandler"/>) reads the row and downloads the file app-only.</para>
    /// <para><b>Each queue is independent</b>: the two run side by side, and an indexing failure does not stop the
    /// profile. A failure is logged (identifiers and the queue's exception, no content — ADR-015) and never reaches the
    /// response.</para>
    /// <para><b>Bounded, and not cancelled with the request.</b> The bytes and the row are committed, so a caller that
    /// disconnects now must not leave the document un-indexed and un-profiled (the reasoning of <c>OfficeProfileQueue</c>).
    /// But the Service Bus client's default retry budget can hold a send for minutes when the namespace hangs; holding the
    /// 201 that long would time the SPA out on an upload that DID land, and its retry would then meet the route's 409.
    /// So both share one <see cref="QueueBudget"/> of their own: a timeout is logged like any other queue
    /// failure, and the 201 goes out.</para>
    /// <para><b>Tenant</b> is the Spaarke tenant from configuration, as every app-only producer reads it — never the
    /// caller token's <c>tid</c>, which names a CIAM directory or a customer's home directory.</para>
    /// </remarks>
    public static async Task QueueIndexingAndProfileAsync(
        string parentKind,
        Guid parentId,
        string? documentId,
        PostUploadFilePointers pointers,
        string? contentType,
        string source,
        string logTag,
        IPostUploadIndexingEnqueuer indexing,
        JobSubmissionService jobs,
        IConfiguration configuration,
        string correlationId,
        ILogger logger)
    {
        using var budget = new CancellationTokenSource(QueueBudget);
        await Task.WhenAll(QueueIndexingAsync(budget.Token), QueueProfileAsync(budget.Token));

        async Task QueueIndexingAsync(CancellationToken queueCt)
        {
            try
            {
                var result = await indexing.EnqueueAppOnlyIfApplicableAsync(
                    new PostUploadIndexingRequest(
                        TenantId: configuration["TENANT_ID"] ?? configuration["AzureAd:TenantId"] ?? "",
                        DriveId: pointers.DriveId,
                        ItemId: pointers.ItemId,
                        FileName: pointers.FileName,
                        FileSizeBytes: pointers.FileSizeBytes,
                        ContentType: contentType,
                        DocumentId: documentId,
                        ParentEntity: null, // the app-only handler resolves the governing parent from the document row
                        Source: source,
                        CorrelationId: correlationId),
                    queueCt);

                // The production enqueuer reports its own failure as a result rather than throwing; surface it here with the
                // document and parent ids so a failed enqueue is findable from the route's log. The 201 is unchanged.
                if (result.FailureReason is not null)
                {
                    logger.LogWarning(
                        "{LogTag} Queueing indexing for document {DocumentId} ({ParentKind} {ParentId}) failed ({FailureReason}); the upload stands",
                        logTag, documentId, parentKind, parentId, result.FailureReason);
                }
            }
            catch (Exception ex)
            {
                // Defensive: the enqueuer catches and logs its own failures; this keeps a throw from ever reaching the 201.
                logger.LogWarning(ex,
                    "{LogTag} Queueing indexing for document {DocumentId} ({ParentKind} {ParentId}) failed; the upload stands",
                    logTag, documentId, parentKind, parentId);
            }
        }

        async Task QueueProfileAsync(CancellationToken queueCt)
        {
            if (!Guid.TryParse(documentId, out var documentGuid))
            {
                logger.LogWarning(
                    "{LogTag} Not queueing the profile: the created document id '{DocumentId}' ({ParentKind} {ParentId}) is not a GUID",
                    logTag, documentId, parentKind, parentId);
                return;
            }

            try
            {
                await jobs.SubmitJobAsync(
                    new JobContract
                    {
                        JobId = Guid.NewGuid(),
                        JobType = AppOnlyDocumentAnalysisJobHandler.JobTypeName,
                        SubjectId = documentGuid.ToString(),
                        CorrelationId = correlationId,
                        IdempotencyKey = AppOnlyDocumentAnalysisJobHandler.ProfileIdempotencyKey(documentGuid),
                        Attempt = 1,
                        MaxAttempts = 3,
                        CreatedAt = DateTimeOffset.UtcNow,
                        Payload = JsonDocument.Parse(JsonSerializer.Serialize(new
                        {
                            DocumentId = documentGuid,
                            Source = source,
                            EnqueuedAt = DateTimeOffset.UtcNow,
                        })),
                    },
                    queueCt);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex,
                    "{LogTag} Queueing the document profile for document {DocumentId} ({ParentKind} {ParentId}) failed; the upload stands",
                    logTag, documentId, parentKind, parentId);
            }
        }
    }
}
