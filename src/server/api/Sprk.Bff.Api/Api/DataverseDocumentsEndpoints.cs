using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Ai.Membership.Events;
using Sprk.Bff.Api.Telemetry;

namespace Sprk.Bff.Api.Api;

/// <summary>
/// Dataverse document management endpoints for CRUD operations.
/// Implements Task 1.3 requirements with full validation and error handling.
/// </summary>
public static class DataverseDocumentsEndpoints
{
    public static IEndpointRouteBuilder MapDataverseDocumentsEndpoints(this IEndpointRouteBuilder app)
    {
        var documentsGroup = app.MapGroup("/api/v1/documents")
            .WithTags("Documents")
            .RequireRateLimiting("dataverse-query");

        // POST /api/v1/documents - Create new document
        // R3 task 082 (2026-06-22): Publishes MembershipChangedEvent for implicit
        // ownerid Lookup per event-source-inventory.md §3B + spec FR-2P2.6.
        // Fire-and-forget per Q2: publisher never throws; mutation succeeds even
        // if publish fails (nightly recon task 085 is the backstop).
        // The handler is CreateDocumentAsync below (extracted so the test assembly runs the real site).
        documentsGroup.MapPost("/", CreateDocumentAsync)
            .RequireAuthorization();

        // GET /api/v1/documents/{id} - Get document by ID
        documentsGroup.MapGet("/{id}", async (
            string id,
            IDocumentDataverseService dataverseService,
            ILogger<Program> logger,
            HttpContext context) =>
        {
            var traceId = context.TraceIdentifier;

            try
            {
                if (string.IsNullOrWhiteSpace(id) || !Guid.TryParse(id, out _))
                {
                    return ProblemDetailsHelper.ValidationError("Document ID must be a valid GUID");
                }

                logger.LogDebug("Retrieving document {DocumentId}", id);

                var document = await dataverseService.GetDocumentAsync(id);

                if (document == null)
                {
                    logger.LogWarning("Document not found: {DocumentId}", id);
                    return TypedResults.NotFound(new
                    {
                        status = 404,
                        title = "Document Not Found",
                        detail = $"Document with ID {id} was not found",
                        traceId
                    });
                }

                return TypedResults.Ok(new
                {
                    data = document,
                    metadata = new
                    {
                        requestId = traceId,
                        timestamp = DateTime.UtcNow,
                        version = "v1"
                    }
                });
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to retrieve document {DocumentId}", id);
                return TypedResults.Problem(
                    statusCode: 500,
                    title: "Internal Server Error",
                    detail: "An unexpected error occurred while retrieving the document",
                    extensions: new Dictionary<string, object?> { ["traceId"] = traceId });
            }
        })
        // Finding H2 (task 022) — this route returns GraphDriveId and GraphItemId, the exact SPE
        // pointers the destroy and bulk-download paths consume. Ungated, it was the discovery step
        // for the rest of the surface: read the row by GUID, get the pointers, act on them elsewhere.
        .AddDocumentAuthorizationFilter("read")
        .RequireAuthorization();

        // PUT /api/v1/documents/{id} — the document re-file and field update. KEPT at the batch-4 integration although
        // task 166 (sweep finding S-36, owner round 10 item 1) had retired it as caller-less: since task 147 r1 (owner
        // round 28 item 1) the Compose document association re-files through it (SpaarkeAi documentAssociationWrite.ts),
        // so the "no caller" premise of the retirement no longer holds. It is kept under the condition 166 itself set for
        // any body-bound document update: (1) AppendTo on every new parent, asked as the caller (task 146; since task 159
        // in DocumentRefileCore.AuthorizeRefileTargetsAsync, the one document re-file core this route calls), and (2) the
        // RESOURCE-NAMING fields are refused — GraphDriveId / GraphItemId /
        // ParentGraphItemId / FilePath / HasFile name the drive item GET /{id}/download streams as the application, and
        // only the BFF stamps them (POST /{id}/file; field-level security, scripts/Set-DocumentPointerFieldSecurity.ps1).
        documentsGroup.MapPut("/{id}", async (
            string id,
            [FromBody] UpdateDocumentRequest request,
            IDocumentDataverseService dataverseService,
            [FromServices] Sprk.Bff.Api.Services.Dataverse.CoreAncestorRestamper restamper,
            Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver ownershipResolver,
            Spaarke.Core.Auth.AuthorizationService authorization,
            [FromServices] Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe callerAccessProbe,
            [FromServices] Sprk.Bff.Api.Services.Access.SecureChildReconciler children,
            ILogger<Program> logger,
            HttpContext context,
            // Explicit and optional (#3677): an un-attributed interface parameter is inferred as a second body when a host does not
            // register it, and the route then fails to map. Absent -> the change records no modifier person.
            [FromServices] Sprk.Bff.Api.Services.Ai.Context.ICallerSystemUserResolver? callerResolver = null) =>
        {
            var traceId = context.TraceIdentifier;

            try
            {
                if (string.IsNullOrWhiteSpace(id) || !Guid.TryParse(id, out _))
                {
                    return ProblemDetailsHelper.ValidationError("Document ID must be a valid GUID");
                }

                logger.LogInformation("Updating document {DocumentId}", id);
                // Task 166 S-36 (kept route, batch-4 integration): the storage pointer is never caller-chosen.
                var pointerFields = ResourceNamingFieldsIn(request);
                if (pointerFields.Count > 0)
                {
                    logger.LogWarning(
                        "Document update {DocumentId} refused: the body names storage-pointer field(s) {Fields}", id,
                        string.Join(", ", pointerFields));
                    return Results.Problem(
                        statusCode: StatusCodes.Status400BadRequest,
                        title: "Validation Error",
                        detail: "A document's file location is set only by the server. Remove "
                            + string.Join(", ", pointerFields) + " from the request.",
                        extensions: new Dictionary<string, object?>
                        {
                            ["reasonCode"] = PointerFieldRefusedReasonCode,
                            ["fields"] = pointerFields,
                            ["traceId"] = traceId,
                        });
                }

                // Task 039 (FR-38), task 041 (FR-40): a document's search index is the SERVER's, and nothing on the create and
                // client paths writes it (the index follows the content type). The indexing pipeline's own stamps (RagEndpoints and the RAG
                // indexing jobs) record where a file was indexed and are deliberately left alone. A body that names one has it
                // dropped — never refused — and the row's index stays as it is. This typed request does not use
                // DropSearchIndexFromUpdate (it has no dictionary or JSON body to drop from: one nullable property).
                if (request.SearchIndexName is not null
                    && Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.OwnsSearchIndex("sprk_document"))
                {
                    Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.LogSearchIndexDropped(
                        logger, "sprk_document", Guid.Parse(id),
                        [new Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.DroppedSearchIndexValue(
                            Sprk.Bff.Api.Services.Ai.SearchIndexNameResolver.LegacyTextColumn,
                            Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.SearchIndexOriginCaller, null,
                            string.IsNullOrWhiteSpace(request.SearchIndexName) ? null : request.SearchIndexName.Trim())],
                        applied: null, correlationId: traceId);
                    request.SearchIndexName = null;
                }

                // Check if document exists
                var existingDocument = await dataverseService.GetDocumentAsync(id);
                if (existingDocument == null)
                {
                    logger.LogWarning("Document not found for update: {DocumentId}", id);
                    return DocumentNotFound(id, traceId);
                }

                // spaarkeai-word-add-in-r1 task 156b (E-1): THE email-document write gate, after the existence read and before the
                // document re-file core. An email document that moves with its communication is re-filed by re-filing the
                // communication (the filing route's own handler; the mirror moves the document); an identity link is refused on
                // every document. Unchanged and own re-files take the path below as before (DocumentPutEmailRefile).
                var emailRefile = await DocumentPutEmailRefile.DecideAsync(
                    id, Guid.Parse(id), request, context, ownershipResolver, restamper, children, authorization, callerAccessProbe,
                    logger, context.RequestAborted);
                if (emailRefile.Answer is { } emailRefileAnswer)
                {
                    return emailRefileAnswer;
                }

                if (emailRefile.Delegated)
                {
                    return TypedResults.Ok(new
                    {
                        data = await dataverseService.GetDocumentAsync(id),
                        metadata = new
                        {
                            requestId = traceId,
                            timestamp = DateTime.UtcNow,
                            version = "v1"
                        }
                    });
                }

                // GitHub #3677: this update is a change the signed-in caller made, written app-only (modifiedby is the application
                // user), so the caller is recorded as the modifier person. [JsonIgnore] on the property means the body cannot name
                // one; a caller that does not resolve to a systemuser records nobody.
                request.ModifiedByPersonId = await Sprk.Bff.Api.Services.Documents.DocumentModifierPerson.ResolveAsync(
                    callerResolver, context.User, logger, context.RequestAborted);

                // Task 146 / task 159 (word-add-in-r1; uac-r2 review M2): the update runs through THE document re-file core.
                // An update that sets or clears a parent lookup (a matter, project, parent document, …) is a reparent —
                // AppendTo on every new parent asked as this caller (a clear names none), the isolation read, the owner
                // re-derived over every parent it will have (secure-if-any) BEFORE the lookup is written with this caller's
                // F3 rights, then the re-stamp and the step after a re-file. Only an update with no parent lookup is a plain
                // write, then the re-stamp. A denial or
                // refusal writes nothing (403 / 409 + reason code); a Dataverse fault propagates to the 500 below.
                var parentChanges = Sprk.Bff.Api.Services.Dataverse.RecordReparent.ParentChangesOf(request);
                var refile = await new Sprk.Bff.Api.Services.Documents.DocumentRefileCore(ownershipResolver, restamper, children, logger)
                    .RefileAsync(
                        new Sprk.Bff.Api.Services.Documents.DocumentRefileRequest
                        {
                            DocumentId = Guid.Parse(id),
                            ParentChanges = parentChanges,
                            Caller = Sprk.Bff.Api.Services.Documents.DocumentRefileCaller.ForRequest(
                                context, authorization, callerAccessProbe),
                            WriteAsync = token => dataverseService.UpdateDocumentAsync(id, request, token),
                            RestampColumns = Sprk.Bff.Api.Services.Dataverse.CoreAncestorRestamper.DocumentColumnsWritten(request),
                        },
                        context.RequestAborted);
                if (refile.DeniedReasonCode is { } denyReason)
                {
                    return ProblemDetailsHelper.Forbidden(
                        denyReason, "You do not have permission to file this document under that record.", traceId);
                }

                if (refile.Refusal is { } refusal)
                {
                    return ProblemDetailsHelper.RecordOwnerRefused(refusal, "document", traceId);
                }

                // Task 156 review (F1; a master defect on this route): after a written re-file the document shows what its parents
                // give it now (max(own narrowing, inherited); task 189), as every other re-file writer does (RefileCompletionStep).
                // Here, not in DocumentRefileCore: the core's other caller, the email-document mirror, refreshes each document it
                // moves itself (after C's own refresh, R1-K3), so a refresh in the core would run twice there. The delegated re-file
                // of an email document returned above; the mirror refreshes those documents. Never throws (the reconcile job
                // corrects a failure).
                if (refile.IsWritten && parentChanges.Count > 0)
                {
                    await Sprk.Bff.Api.Services.Dataverse.RefileCompletionStep.RefreshInheritedAccessPermissionAsync(
                        "sprk_document", Guid.Parse(id), restamper);
                }

                var updatedDocument = await dataverseService.GetDocumentAsync(id);

                logger.LogInformation("Document updated successfully: {DocumentId}", id);

                return TypedResults.Ok(new
                {
                    data = updatedDocument,
                    metadata = new
                    {
                        requestId = traceId,
                        timestamp = DateTime.UtcNow,
                        version = "v1"
                    }
                });
            }
            catch (ArgumentException ex)
            {
                logger.LogWarning(ex, "Invalid document update request");
                return ProblemDetailsHelper.ValidationError(ex.Message);
            }
            catch (Sprk.Bff.Api.Services.Dataverse.RecordOwnerUnsettledException)
            {
                // #2143: a concurrent writer kept the re-filed document's owner from settling. The change was written and its
                // filing put back or superseded (RecordOwnerUnsettledException remarks) — reload and retry, never a 500.
                logger.LogWarning("Document {DocumentId} re-file: its owner could not be settled against concurrent writers", id);
                return ProblemDetailsHelper.RecordOwnerUnsettled("document", traceId);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to update document {DocumentId}", id);
                return UpdateFailed(traceId);
            }
        })
        // Finding H2 (task 022) — app-only tamper by GUID: any authenticated caller could rewrite any
        // document row's fields.
        .AddDocumentAuthorizationFilter("write")
        .RequireAuthorization();

        // The pointer columns' other doors: the PUT above refuses them, and the MDA form / Xrm.WebApi door is closed by
        // owner round 21 item 1: the client no
        // longer writes them (it calls POST /{id}/file below), field-level security makes them writable by the BFF
        // identity only (scripts/Set-DocumentPointerFieldSecurity.ps1, a main-session live step), and every app-only
        // download verifies the pointer (RecordContainerResolver, interim then strict).

        // POST /api/v1/documents/{id}/file — attach the file a client just uploaded to the document it just created
        // (unified-access-control-r2 task 166 f1; owner round 21 item 1 (i), ADR-002 WP-3). The client creates the row
        // WITHOUT a pointer; the BFF verifies, then stamps sprk_graphdriveid / sprk_graphitemid as the application —
        // the only identity the pointer columns' field-level security lets write them. Write on the row is required
        // as the caller (the route filter); the handler then requires that the row has no file yet (or this same one),
        // that the caller created it, that the file sits in the container DERIVED for the row, and that the caller
        // uploaded it (DocumentContainerRelocator.AttachFileAsync).
        documentsGroup.MapPost("/{id}/file", AttachDocumentFileAsync)
            .WithName("AttachDocumentFile")
            .WithDescription("Attaches the file the caller uploaded to the document the caller created; the BFF verifies "
                + "the file's container and uploader and stamps the document's storage pointer server-side.")
            .Produces<AttachDocumentFileResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .AddDocumentAuthorizationFilter("write")
            .RequireAuthorization();

        // DELETE /api/v1/documents/{id} - Delete document
        documentsGroup.MapDelete("/{id}", async (
            string id,
            IDocumentDataverseService dataverseService,
            Spaarke.Dataverse.IGenericEntityService entities,
            ILogger<Program> logger,
            HttpContext context) =>
        {
            var traceId = context.TraceIdentifier;

            try
            {
                if (string.IsNullOrWhiteSpace(id) || !Guid.TryParse(id, out _))
                {
                    return ProblemDetailsHelper.ValidationError("Document ID must be a valid GUID");
                }

                logger.LogInformation("Deleting document {DocumentId}", id);

                // Check if document exists
                var existingDocument = await dataverseService.GetDocumentAsync(id);
                if (existingDocument == null)
                {
                    logger.LogWarning("Document not found for deletion: {DocumentId}", id);
                    return TypedResults.NotFound(new
                    {
                        status = 404,
                        title = "Document Not Found",
                        detail = $"Document with ID {id} was not found",
                        traceId
                    });
                }

                // Task 188 slice D (owner round 111 item 3): sprk_document_ParentDocument is Delete = Restrict, so a
                // document other documents name as their parent is refused here with the one 409 shape, never a raw
                // Dataverse refusal as a 500. A failed read throws before the delete (the 500 below; nothing deleted).
                var childCount = (await dataverseService.GetDocumentsByParentAsync(Guid.Parse(id), context.RequestAborted)).Count();
                if (childCount > 0)
                {
                    logger.LogInformation(
                        "Delete refused for document {DocumentId}: {ChildCount} child document(s) still name it as parent",
                        id, childCount);
                    return ProblemDetailsHelper.DocumentHasChildDocuments(childCount, traceId);
                }

                // ebilling-r1 task 094 (ontology-r1 088 gate F1; owner EB-D-166): a Stored File copied from the document
                // (sprk_sourcedocument, Delete = Restrict) refuses the row the same way, so it is checked too - with its own code
                // (fix round F1-c): the document is an invoice's source, not a parent of child documents.
                var copyCount = await Sprk.Bff.Api.Services.Finance.Files.StoredFileService.CountCopiesOfDocumentAsync(
                    entities, Guid.Parse(id), context.RequestAborted);
                if (copyCount > 0)
                {
                    logger.LogInformation(
                        "Delete refused for document {DocumentId}: {CopyCount} Stored File copies name it as their source",
                        id, copyCount);
                    return ProblemDetailsHelper.DocumentIsInvoiceSource(traceId);
                }

                try
                {
                    await dataverseService.DeleteDocumentAsync(id);
                }
                catch (Exception ex) when (Sprk.Bff.Api.Services.DocumentCheckoutService.IsCannotDeleteDueToAssociation(ex))
                {
                    // Task 188 slice D: a child document created after the count above (the email pipeline writing
                    // attachments) makes Dataverse's Restrict refuse the row (0x80040227). This route deletes no file, so
                    // nothing was deleted: the same 409, without a count.
                    logger.LogWarning(
                        "Delete refused by Dataverse for document {DocumentId} ({ErrorCode} CannotDeleteDueToAssociation): a "
                        + "child document was created after the child check. Nothing was deleted (this route deletes no file)",
                        id, Sprk.Bff.Api.Services.DocumentCheckoutService.CannotDeleteDueToAssociationCode);
                    return ProblemDetailsHelper.DocumentHasChildDocuments(childCount: null, traceId);
                }

                logger.LogInformation("Document deleted successfully: {DocumentId}", id);

                // R3 task 082 — FR-2P2.6 + Q2 fire-and-forget membership event.
                // Per event-source-inventory §3B, document Delete should publish
                // Removed events for every Lookup populated on the deleted row.
                // BUT: DocumentEntity does NOT expose ownerid/systemuserid (the
                // only identity Lookup on sprk_document per inventory) — adding
                // that field requires expanding IDocumentDataverseService, which
                // is out of scope for this task. Per Q2 fire-and-forget + recon
                // backstop (FR-2P2.7 task 085), the nightly reconciliation job
                // scans for orphaned junction rows (rows whose source entity no
                // longer exists) and removes them. This is the load-bearing path
                // per inventory §6.1 + the design contract for Delete cleanup.
                // The 24h max-staleness window applies (recon cadence).
                logger.LogDebug(
                    "Document {DocumentId} deleted — junction row cleanup deferred to nightly recon (FR-2P2.7).",
                    id);

                return TypedResults.NoContent();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to delete document {DocumentId}", id);
                return TypedResults.Problem(
                    statusCode: 500,
                    title: "Internal Server Error",
                    detail: "An unexpected error occurred while deleting the document",
                    extensions: new Dictionary<string, object?> { ["traceId"] = traceId });
            }
        })
        // Finding C3 (unified-access-control-r2 task 022) — a second app-only destroy path with no
        // per-document authorization, while its /download sibling below WAS gated by task 002. The
        // asymmetry is the finding: one route on this group checked the caller and the neighbouring
        // destroy route did not.
        .AddDocumentAuthorizationFilter("delete")
        .RequireAuthorization();

        // GET /api/v1/documents/{id}/download - Download document file (app-only auth)
        // Proxies SPE file downloads for files uploaded by background processing.
        // Users can't download these files directly because they lack SPE container permissions.
        documentsGroup.MapGet("/{id}/download", async (
            string id,
            IDocumentDataverseService dataverseService,
            SpeFileStore speFileStore,
            // uac-r2 task 166 r1 (round 21 item 1b): the pointer's container is verified before the app-only download.
            RecordContainerResolver containerResolver,
            DocumentTelemetry documentTelemetry,
            ILogger<Program> logger,
            HttpContext context,
            CancellationToken ct) =>
        {
            var traceId = context.TraceIdentifier;
            // Entra `oid` so audit rows correlate with the Dataverse systemuser (not `sub`).
            var userId = CallerResolution.ResolveObjectId(context.User);

            // Start telemetry tracking (FR-03: audit logging)
            var stopwatch = documentTelemetry.RecordDownloadStart(id, userId);

            try
            {
                // Step 1: Validate document ID format
                if (string.IsNullOrWhiteSpace(id) || !Guid.TryParse(id, out _))
                {
                    logger.LogWarning("Invalid document ID format: {DocumentId}", id);
                    documentTelemetry.RecordDownloadFailure(stopwatch, id, userId, "invalid_document_id");
                    return ProblemDetailsHelper.ValidationError("Document ID must be a valid GUID");
                }

                logger.LogInformation("Download requested for document {DocumentId}, TraceId={TraceId}", id, traceId);

                // Step 2: Get document entity from Dataverse (includes SPE pointers)
                var document = await dataverseService.GetDocumentAsync(id, ct);

                if (document == null)
                {
                    logger.LogWarning("Document not found for download: {DocumentId}", id);
                    documentTelemetry.RecordDownloadNotFound(stopwatch, id, userId, "document_not_found");
                    return TypedResults.NotFound(new
                    {
                        status = 404,
                        title = "Document Not Found",
                        detail = $"Document with ID {id} was not found",
                        traceId
                    });
                }

                // Step 3: Validate SPE pointers exist (file must be uploaded to SPE)
                if (string.IsNullOrWhiteSpace(document.GraphDriveId))
                {
                    logger.LogWarning("Document {DocumentId} missing GraphDriveId", id);
                    documentTelemetry.RecordDownloadNotFound(stopwatch, id, userId, "missing_drive_id");
                    return TypedResults.NotFound(new
                    {
                        status = 404,
                        title = "File Not Available",
                        detail = $"Document {id} does not have an associated file in storage",
                        traceId
                    });
                }

                if (string.IsNullOrWhiteSpace(document.GraphItemId))
                {
                    logger.LogWarning("Document {DocumentId} missing GraphItemId", id);
                    documentTelemetry.RecordDownloadNotFound(stopwatch, id, userId, "missing_item_id");
                    return TypedResults.NotFound(new
                    {
                        status = 404,
                        title = "File Not Available",
                        detail = $"Document {id} does not have an associated file in storage",
                        traceId
                    });
                }

                logger.LogDebug(
                    "Downloading file for document {DocumentId}: DriveId={DriveId}, ItemId={ItemId}",
                    id, document.GraphDriveId, document.GraphItemId);

                // Step 3b (uac-r2 task 166 r1, owner round 21 item 1b): the row's pointer is followed AS THE APPLICATION,
                // so it must point into a container this document may use — refused (409) otherwise, before any read.
                await containerResolver.EnsureDocumentPointerContainerAsync(
                    Guid.TryParse(id, out var pointerDocumentId) ? pointerDocumentId : Guid.Empty, document.GraphDriveId,
                    document.GraphItemId, ct);

                // Step 4: Download file stream from SPE using app-only auth
                var fileStream = await GraphCallScope.Run(
                    () => speFileStore.DownloadFileAsync(
                        document.GraphDriveId,
                        document.GraphItemId,
                        ct),
                    "document.download");

                if (fileStream == null)
                {
                    logger.LogWarning("File stream null for document {DocumentId}", id);
                    documentTelemetry.RecordDownloadNotFound(stopwatch, id, userId, "file_stream_null");
                    return TypedResults.NotFound(new
                    {
                        status = 404,
                        title = "File Not Found",
                        detail = $"File content not found in storage for document {id}",
                        traceId
                    });
                }

                // Step 5: Determine content type and filename
                var contentType = document.MimeType ?? "application/octet-stream";
                var fileName = document.FileName ?? $"{id}.bin";

                logger.LogInformation(
                    "Streaming download for document {DocumentId}: FileName={FileName}, ContentType={ContentType}, Size={Size}",
                    id, fileName, contentType, document.FileSize);

                // Record successful download (FR-03: audit logging)
                documentTelemetry.RecordDownloadSuccess(
                    stopwatch,
                    id,
                    userId,
                    fileName,
                    contentType,
                    document.FileSize);

                // Step 6: Return streaming file response with proper headers
                // Using TypedResults.Stream for streaming without full buffering (NFR-06)
                return TypedResults.Stream(
                    fileStream,
                    contentType: contentType,
                    fileDownloadName: fileName,
                    enableRangeProcessing: true); // Support partial downloads for large files
            }
            catch (SdapProblemException ex) when (ex.Code == RecordContainerResolver.DocumentStorageUnverifiedCode)
            {
                documentTelemetry.RecordDownloadFailure(stopwatch, id, userId, "storage_unverified");
                return TypedResults.Problem(
                    statusCode: ex.StatusCode, title: ex.Title, detail: ex.Detail,
                    extensions: new Dictionary<string, object?> { ["code"] = ex.Code, ["traceId"] = traceId });
            }
            catch (SpaarkeStorageException ex)
            {
                logger.LogError(ex, "Graph API error downloading file for document {DocumentId}", id);
                documentTelemetry.RecordDownloadFailure(stopwatch, id, userId, $"graph_error_{ex.ErrorCode ?? "unknown"}");
                return ex.ToProblemDetails();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to download document {DocumentId}", id);
                documentTelemetry.RecordDownloadFailure(stopwatch, id, userId, "unexpected_error");
                return TypedResults.Problem(
                    statusCode: 500,
                    title: "Internal Server Error",
                    detail: "An unexpected error occurred while downloading the document",
                    extensions: new Dictionary<string, object?> { ["traceId"] = traceId });
            }
        })
        .WithName("DownloadDocument")
        .WithDescription("Download document file using app-only authentication. " +
            "Proxies SPE file downloads for files uploaded by background processing.")
        .Produces(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict) // uac-r2 task 166 r1: the file pointer's container is not verified
        .Produces(StatusCodes.Status500InternalServerError)
        .AddDocumentAuthorizationFilter("read")
        .RequireAuthorization();

        // GET /api/v1/documents - List documents (optionally filtered by container)
        documentsGroup.MapGet("/", ListDocumentsAsync)
        // GATED 2026-10-03 by unified-access-control-r2 task 166 (sweep finding S-66). This is the twin of
        // GET /api/v1/containers/{containerId}/documents below — same app-only GetDocumentsByContainerAsync,
        // same SPE pointers in the result — and it was hidden from task 074's guard by a Permanent
        // "COLLECTION READ … result trimming" waiver, although the caller picks ONE container and no trimming
        // exists. The SAME filter now decides it, reading the container id from the QUERY instead of the route:
        // Read on the container's owning record, as the caller, or the uniform 403. A missing containerId is the
        // filter's 400 (no resolver, no Dataverse call). The handler's Guid.TryParse type bug is deliberately
        // NOT fixed here (task 078 note §4 owns it) — the gate holds whatever that bug's state.
        .AddContainerDocumentAuthorizationFilter(queryParameter: "containerId")
        .RequireAuthorization();

        // GET /api/v1/containers/{containerId}/documents - List documents in a container (alternative endpoint)
        //
        // GATED by unified-access-control-r2 task 078. Until 2026-08-28 this route carried
        // .RequireAuthorization() alone — authentication, not authorization: nothing checked that the
        // caller had any relationship to the container or to the record owning it.
        // AddContainerDocumentAuthorizationFilter resolves the container to its OWNING RECORD (task 075's
        // mapping) and requires the caller's Read on that record, evaluated as the caller. A container with
        // no establishable owner is REFUSED (ADR-003).
        //
        // ⚠️ The gate is deliberately belt-and-braces TODAY, and that is the right order. The data path is
        // separately blocked by a pre-existing type bug: sprk_containerid is NVARCHAR holding an SPE "b!…"
        // id, but the handler below does Guid.TryParse and DataverseServiceClientImpl:874 does
        // Guid.Parse — so a real container id 400s and a GUID-shaped one matches no row. Fixing that type
        // mismatch is one line, and doing it WITHOUT this filter would make the disclosure live. See
        // projects/unified-access-control-r2/notes/task-078-container-document-list-gate.md §4.
        app.MapGet("/api/v1/containers/{containerId}/documents", ListContainerDocumentsAsync)
        .WithTags("Containers")
        .RequireRateLimiting("dataverse-query")
        .AddContainerDocumentAuthorizationFilter()
        .RequireAuthorization();

        return app;
    }

    /// <summary>
    /// GET /api/v1/documents?containerId= — list the documents of one container (the handler of the route mapped above;
    /// extracted from its lambda by unified-access-control-r2 task 188 round 3 slice B, so the narrowing ArchTest sees this
    /// route on its own). For a caller who is not an internal systemuser the rows THE external document narrowing hides
    /// are removed BEFORE paging, so <c>totalCount</c> and <c>hasNextPage</c> count only rows the caller may see.
    /// </summary>
    internal static async Task<IResult> ListDocumentsAsync(
        string? containerId,
        int? skip,
        int? take,
        IDocumentDataverseService dataverseService,
        ILogger<Program> logger,
        HttpContext context)
    {
        var traceId = context.TraceIdentifier;

        try
        {
            // Apply defaults
            var skipValue = skip ?? 0;
            var takeValue = Math.Min(take ?? 50, 100); // Max 100 items per page

            logger.LogDebug("Listing documents - ContainerId: {ContainerId}, Skip: {Skip}, Take: {Take}",
                containerId, skipValue, takeValue);

            IEnumerable<DocumentEntity> documents;

            if (!string.IsNullOrWhiteSpace(containerId))
            {
                if (!Guid.TryParse(containerId, out _))
                {
                    return ProblemDetailsHelper.ValidationError("Container ID must be a valid GUID");
                }

                documents = await dataverseService.GetDocumentsByContainerAsync(containerId);
            }
            else
            {
                // See backlog item SDAP-401 for paging implementation (get all documents with pagination)
                return ProblemDetailsHelper.ValidationError("ContainerId is required for listing documents");
            }

            // Task 188 round 3 slice B: narrowed before paging, so the page, the total and hasNextPage see visible rows only.
            var visible = await NarrowContainerListAsync(documents, "document-list", logger, context);
            var pagedDocuments = visible.Skip(skipValue).Take(takeValue).ToList();
            var totalCount = visible.Count;

            logger.LogDebug("Retrieved {Count} of {TotalCount} documents", pagedDocuments.Count, totalCount);

            return TypedResults.Ok(new
            {
                data = new
                {
                    items = pagedDocuments,
                    totalCount,
                    skip = skipValue,
                    take = takeValue,
                    hasNextPage = (skipValue + takeValue) < totalCount,
                    hasPreviousPage = skipValue > 0
                },
                metadata = new
                {
                    requestId = traceId,
                    timestamp = DateTime.UtcNow,
                    version = "v1"
                }
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to list documents");
            return TypedResults.Problem(
                statusCode: 500,
                title: "Internal Server Error",
                detail: "An unexpected error occurred while listing documents",
                extensions: new Dictionary<string, object?> { ["traceId"] = traceId });
        }
    }

    /// <summary>
    /// GET /api/v1/containers/{containerId}/documents — the twin of <see cref="ListDocumentsAsync"/> (extracted from its
    /// lambda by task 188 round 3 slice B). Narrowed the same way, before paging.
    /// </summary>
    internal static async Task<IResult> ListContainerDocumentsAsync(
        string containerId,
        int? skip,
        int? take,
        IDocumentDataverseService dataverseService,
        ILogger<Program> logger,
        HttpContext context)
    {
        var traceId = context.TraceIdentifier;

        try
        {
            if (string.IsNullOrWhiteSpace(containerId) || !Guid.TryParse(containerId, out _))
            {
                return ProblemDetailsHelper.ValidationError("Container ID must be a valid GUID");
            }

            var skipValue = skip ?? 0;
            var takeValue = Math.Min(take ?? 50, 100);

            logger.LogInformation("Listing documents for container {ContainerId}", containerId);

            var documents = await dataverseService.GetDocumentsByContainerAsync(containerId);
            // Task 188 round 3 slice B: narrowed before paging, so the page, the total and hasNextPage see visible rows only.
            var visible = await NarrowContainerListAsync(documents, "container-document-list", logger, context);
            var pagedDocuments = visible.Skip(skipValue).Take(takeValue).ToList();
            var totalCount = visible.Count;

            return TypedResults.Ok(new
            {
                data = new
                {
                    containerId,
                    items = pagedDocuments,
                    totalCount,
                    skip = skipValue,
                    take = takeValue,
                    hasNextPage = (skipValue + takeValue) < totalCount,
                    hasPreviousPage = skipValue > 0
                },
                metadata = new
                {
                    requestId = traceId,
                    timestamp = DateTime.UtcNow,
                    version = "v1"
                }
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to list documents for container {ContainerId}", containerId);
            return TypedResults.Problem(
                statusCode: 500,
                title: "Internal Server Error",
                detail: "An unexpected error occurred while listing documents",
                extensions: new Dictionary<string, object?> { ["traceId"] = traceId });
        }
    }

    /// <summary>
    /// Task 188 round 3 slice B: the container list as the caller may see it. One <see cref="InternalPlaneDocumentNarrowing"/>
    /// call over the whole list (not one per row, and not only the page, so paging never counts or skips a hidden row). An
    /// internal systemuser gets the list unchanged; for any other caller a row the narrowing hides is removed, and a
    /// narrowing that faults removes every row.
    /// </summary>
    private static async Task<IReadOnlyList<DocumentEntity>> NarrowContainerListAsync(
        IEnumerable<DocumentEntity> documents, string surface, ILogger logger, HttpContext context)
    {
        var all = documents.ToList();
        var visibility = await InternalPlaneDocumentNarrowing.ForCallerAsync(context, all.Select(d => d.Id), surface, logger);
        return visibility.Narrowed ? all.Where(d => visibility.IsShown(d.Id)).ToList() : all;
    }

    /// <summary>
    /// POST /api/v1/documents — creates a document row (app-only, owned by the caller's business-unit default owner
    /// team, task 080) and publishes the owner <see cref="MembershipChangedEvent"/> for it.
    /// </summary>
    /// <remarks>
    /// Internal (not private) so the test assembly (InternalsVisibleTo) runs the real handler and observes the owner
    /// event it publishes (unified-access-control-r2 task 152 verifier round 1, item 7) — the wiring is pinned by
    /// executing this site, not by reading its source.
    /// </remarks>
    internal static async Task<IResult> CreateDocumentAsync(
        [FromBody] CreateDocumentRequest request,
        IDocumentDataverseService dataverseService,
        IMembershipEventPublisher membershipEventPublisher,
        Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver ownershipResolver,
        Spaarke.Dataverse.IGenericEntityService genericEntityService,
        [FromServices] Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe accessProbe,
        [FromServices] RecordContainerResolver containerResolver,
        ILogger<Program> logger,
        HttpContext context,
        CancellationToken ct)
    {
        var traceId = context.TraceIdentifier;
        var userId = CallerResolution.ResolveObjectId(context.User);

        try
        {
            logger.LogInformation("Creating document {DocumentName} in container {ContainerId}",
                request.Name, request.ContainerId);

            // Unified-access-control-r2 task 166: the row is written APP-ONLY, so the caller's own rights are checked
            // first, as the caller — Create on sprk_document, and the body's container must be the caller's
            // business-unit container. Nothing below runs unless both pass.
            if (await AuthorizeDocumentCreateAsync(request, accessProbe, containerResolver, userId, logger, context, ct)
                is { } refused)
            {
                return refused;
            }

            // Task 080 (write-path invariant I-6): this create is APP-ONLY, so without an explicit owner
            // Dataverse makes the BFF application user the owner — in the ROOT business unit, where no child-BU
            // user (the caller included) can read it. The body names no record, so the caller's business-unit
            // default owner team decides. OwningTeamId and Id are [JsonIgnore]d on the request, so the body can
            // no longer set either; the owner is decided here, server-side, or the create is refused.
            //
            // Task 146 c1-r1 (owner round 13 item 9): the caller is also recorded as the person who asked
            // (sprk_createdbyperson) — this create is app-only, so createdby is the application user.
            var owner = await ownershipResolver.ResolveOwnerAsync(
                new Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext
                {
                    CallerObjectId = Guid.TryParse(userId, out var callerObjectId) ? callerObjectId : null,
                    RequestedBy = Sprk.Bff.Api.Services.Dataverse.RecordRequester.OfObjectId(userId),
                },
                ct);
            var owningTeamId = owner.IsOwned ? owner.OwningTeamId : null;

            if (owningTeamId is null)
            {
                logger.LogWarning(
                    "Refusing document create for caller {UserId}: no owner team resolved (task 080)", userId);
                // The same code every Office create uses for this refusal (ADR-019: one condition, one code).
                const string ownerUnresolved = Sprk.Bff.Api.Api.Office.Errors.OfficeErrorCodes.RecordOwnerUnresolved;
                return TypedResults.Problem(
                    statusCode: Sprk.Bff.Api.Api.Office.Errors.OfficeErrorCodes.GetStatusCode(ownerUnresolved),
                    type: Sprk.Bff.Api.Api.Office.Errors.OfficeErrorCodes.GetTypeUri(ownerUnresolved),
                    title: Sprk.Bff.Api.Api.Office.Errors.OfficeErrorCodes.GetTitle(ownerUnresolved),
                    detail: "The document could not be assigned to your business unit's team, so it was not "
                            + "created. Ask an administrator to check your user record's business unit.",
                    extensions: new Dictionary<string, object?>
                    {
                        ["errorCode"] = ownerUnresolved,
                        ["traceId"] = traceId
                    });
            }

            request.OwningTeamId = owningTeamId;
            request.CreatedByPersonId = owner.CreatedByPerson;

            var documentId = await dataverseService.CreateDocumentAsync(request);

            var createdDocument = await dataverseService.GetDocumentAsync(documentId);

            logger.LogInformation("Document created successfully with ID: {DocumentId}", documentId);

            // R3 task 082 — FR-2P2.6 + Q2 fire-and-forget membership event, describing the row's REAL owner
            // (UAC-r2 task 152, ADR-034 A3): the create is app-only and the row is owned by the business-unit
            // default owner TEAM set above, so the event is PersonIdType=Team, PersonId=that team — the same key
            // MembershipReconciliationJob builds for this row. (Before task 152 it published the caller's AAD oid
            // as a User owner — false, and in an identity space reconciliation never writes.)
            // When MembershipEventPublisherOptions.Enabled=false (default), the NullMembershipEventPublisher peer
            // logs + returns (ADR-032 P2).
            if (Guid.TryParse(documentId, out var documentGuid))
            {
                _ = MembershipOwnerEvents.PublishOwnerAddedAsync(
                    membershipEventPublisher,
                    genericEntityService,
                    "sprk_document",
                    documentGuid,
                    new Microsoft.Xrm.Sdk.EntityReference("team", owningTeamId.Value),
                    traceId,
                    logger,
                    ct);
            }

            return TypedResults.Created($"/api/v1/documents/{documentId}", new
            {
                data = createdDocument,
                metadata = new
                {
                    requestId = traceId,
                    timestamp = DateTime.UtcNow,
                    version = "v1"
                }
            });
        }
        catch (ArgumentException ex)
        {
            logger.LogWarning(ex, "Invalid document creation request");
            return ProblemDetailsHelper.ValidationError(ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to create document");
            return TypedResults.Problem(
                statusCode: 500,
                title: "Internal Server Error",
                detail: "An unexpected error occurred while creating the document",
                extensions: new Dictionary<string, object?> { ["traceId"] = traceId });
        }
    }

    /// <summary>
    /// The Create privilege on <c>sprk_document</c>, by its live name. Reuses
    /// <see cref="CommunicationRecordAuthorizationFilter.CreateDocumentPrivilege"/> — one spelling of one privilege.
    /// </summary>
    internal const string CreateDocumentPrivilege = CommunicationRecordAuthorizationFilter.CreateDocumentPrivilege;

    /// <summary>
    /// The ONE detail of the create's refusal when the caller lacks Create on <c>sprk_document</c> or names a container
    /// that is not their business unit's: the two read the same, so the response says nothing about which containers exist.
    /// </summary>
    internal const string DocumentCreateDeniedDetail = "You do not have permission to create a document in this location.";

    /// <summary>
    /// Authorizes <c>POST /api/v1/documents</c> AS THE CALLER before the app-only write (unified-access-control-r2 task
    /// 166; owner G5): the caller must hold <see cref="CreateDocumentPrivilege"/>, asked through
    /// <see cref="Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe.CallerHoldsPrivilegeAsync"/> (on
    /// behalf of the caller, uncached), and the body's container must be the caller's business-unit container, derived
    /// server-side by <see cref="RecordContainerResolver.ResolveForActingUserAsync"/>. <c>null</c> when allowed.
    /// </summary>
    /// <remarks>
    /// Fails closed: a privilege not held and a container that is not the caller's are the same 403
    /// (<see cref="FinanceAuthorizationFilter.InsufficientRightsReasonCode"/>, <see cref="DocumentCreateDeniedDetail"/>).
    /// The probe answers a Dataverse fault as "not held" (a limit it shares with its other callers), so that fault is the
    /// insufficient-rights 403; an exception from either check is a 403 <see cref="FinanceAuthorizationFilter.SystemFailureReasonCode"/>,
    /// a timeout included. The body's container is not stored on the row; comparing it confirms the client and the
    /// server agree, and deriving it applies the resolver's eligibility rule (an enabled, internal user). A business
    /// unit with no container is refused (409, as the record-less upload route refuses it), and the resolver's own typed
    /// refusals (a caller with no usable Dataverse user) are returned as they are. The body's container is never
    /// replaced: a mismatch is refused.
    /// </remarks>
    private static async Task<IResult?> AuthorizeDocumentCreateAsync(
        CreateDocumentRequest request,
        Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe accessProbe,
        RecordContainerResolver containerResolver,
        string? userId,
        ILogger logger,
        HttpContext context,
        CancellationToken ct)
    {
        var traceId = context.TraceIdentifier;

        bool holdsCreate;
        try
        {
            holdsCreate = await accessProbe.CallerHoldsPrivilegeAsync(
                Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(context), CreateDocumentPrivilege, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Document create: the {Privilege} check faulted; refusing (fail closed)", CreateDocumentPrivilege);
            return DocumentCreateCheckFaulted(traceId);
        }

        if (!holdsCreate)
        {
            logger.LogWarning("Document create DENIED: caller {UserId} does not hold {Privilege}", userId, CreateDocumentPrivilege);
            return ProblemDetailsHelper.Forbidden(
                FinanceAuthorizationFilter.InsufficientRightsReasonCode, DocumentCreateDeniedDetail, traceId);
        }

        ContainerDecision decision;
        try
        {
            decision = await containerResolver.ResolveForActingUserAsync(userId, ct);
        }
        catch (SdapProblemException ex)
        {
            // The resolver's typed refusals (no usable caller identity, an ambiguous or ineligible user) are its contract.
            logger.LogWarning("Document create refused: the caller's business-unit container could not be derived ({Code})", ex.Code);
            return TypedResults.Problem(
                statusCode: ex.StatusCode, title: ex.Title, detail: ex.Detail,
                extensions: new Dictionary<string, object?> { ["code"] = ex.Code, ["traceId"] = traceId });
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Document create: deriving the caller's business-unit container faulted; refusing (fail closed)");
            return DocumentCreateCheckFaulted(traceId);
        }

        if (decision.ContainerId is null)
        {
            logger.LogWarning("Document create refused: the caller's business unit has no sprk_containerid stamped");
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "No storage container is configured",
                detail: "Your business unit has no document container configured, so the document was not created. "
                        + "Ask an administrator to configure one.",
                extensions: new Dictionary<string, object?> { ["traceId"] = traceId });
        }

        if (!RecordContainerResolver.IsSameContainerId(decision.ContainerId, request.ContainerId))
        {
            logger.LogWarning(
                "Document create DENIED: caller {UserId} named a container that is not their business unit's", userId);
            return ProblemDetailsHelper.Forbidden(
                FinanceAuthorizationFilter.InsufficientRightsReasonCode, DocumentCreateDeniedDetail, traceId);
        }

        return null;
    }

    /// <summary>The create's refusal when a check could not be answered: denied, never allowed (ADR-003).</summary>
    private static IResult DocumentCreateCheckFaulted(string traceId) =>
        ProblemDetailsHelper.Forbidden(
            FinanceAuthorizationFilter.SystemFailureReasonCode,
            "Your permission to create this document could not be confirmed, so it was not created. Try again.",
            traceId);

    /// <summary>The reason code of every refused file attach (one code; the detail says which check refused).</summary>
    internal const string AttachRefusedCode = "document_file_attach_refused";

    /// <summary>
    /// POST /api/v1/documents/{id}/file — see the route's comment. Internal so the test assembly runs the real handler.
    /// </summary>
    /// <summary>
    /// The reason code of PUT /api/v1/documents/{id}'s refusal of a body that names a storage-pointer field (task 166
    /// S-36's condition for keeping a body-bound document update; batch-4 integration).
    /// </summary>
    internal const string PointerFieldRefusedReasonCode = "sdap.documents.pointer_field_refused";

    /// <summary>PUT <c>/api/v1/documents/{id}</c>'s not-found body (task 156b: also every refused re-file of an email document,
    /// so a refusal that concerns its communication reads as this one).</summary>
    internal static IResult DocumentNotFound(string id, string traceId) => TypedResults.NotFound(new
    {
        status = 404,
        title = "Document Not Found",
        detail = $"Document with ID {id} was not found",
        traceId
    });

    /// <summary>PUT <c>/api/v1/documents/{id}</c>'s 500 body, naming no fault.</summary>
    internal static IResult UpdateFailed(string traceId) => TypedResults.Problem(
        statusCode: 500,
        title: "Internal Server Error",
        detail: "An unexpected error occurred while updating the document",
        extensions: new Dictionary<string, object?> { ["traceId"] = traceId });

    /// <summary>
    /// The resource-naming fields a caller set on a document update body: the columns that name the drive item the BFF
    /// follows AS THE APPLICATION (sprk_graphdriveid / sprk_graphitemid / sprk_parentgraphitemid / sprk_filepath) and
    /// sprk_hasfile, which the BFF writes WITH the pointer. Empty when none is set.
    /// </summary>
    internal static IReadOnlyList<string> ResourceNamingFieldsIn(UpdateDocumentRequest request)
    {
        var named = new List<string>();
        if (request.GraphDriveId is not null) named.Add(nameof(UpdateDocumentRequest.GraphDriveId));
        if (request.GraphItemId is not null) named.Add(nameof(UpdateDocumentRequest.GraphItemId));
        if (request.ParentGraphItemId is not null) named.Add(nameof(UpdateDocumentRequest.ParentGraphItemId));
        if (request.FilePath is not null) named.Add(nameof(UpdateDocumentRequest.FilePath));
        if (request.HasFile is not null) named.Add(nameof(UpdateDocumentRequest.HasFile));
        return named;
    }

    internal static async Task<IResult> AttachDocumentFileAsync(
        string id,
        [FromBody] AttachDocumentFileRequest? request,
        [FromServices] Sprk.Bff.Api.Services.Documents.DocumentContainerRelocator relocator,
        [FromServices] Sprk.Bff.Api.Services.Ai.PublicContracts.IRelocatedFileIndexing fileIndexing,
        [FromServices] Sprk.Bff.Api.Services.Jobs.IIdempotencyService idempotency,
        [FromServices] Sprk.Bff.Api.Services.NotificationService notifications,
        ILogger<Program> logger,
        HttpContext context,
        CancellationToken ct,
        // Explicit and optional (#3677): see the PUT route. Absent -> the attach records no modifier person.
        [FromServices] Sprk.Bff.Api.Services.Ai.Context.ICallerSystemUserResolver? callerResolver = null)
    {
        var traceId = context.TraceIdentifier;
        if (!Guid.TryParse(id, out var documentId) || documentId == Guid.Empty)
        {
            return ProblemDetailsHelper.ValidationError("Document ID must be a valid GUID");
        }

        if (request is null || string.IsNullOrWhiteSpace(request.DriveId) || string.IsNullOrWhiteSpace(request.ItemId))
        {
            return ProblemDetailsHelper.ValidationError("driveId and itemId (the uploaded file's) are required");
        }

        try
        {
            // GitHub #3677: attaching the file is the signed-in caller's change, written app-only; the caller is recorded as the
            // modifier person (unresolvable -> nobody; never the request body).
            var modifier = await Sprk.Bff.Api.Services.Documents.DocumentModifierPerson.ResolveAsync(
                callerResolver, context.User, logger, ct);

            var result = await relocator.AttachFileAsync(
                documentId, CallerResolution.ResolveObjectId(context.User), request.DriveId, request.ItemId, ct,
                callerTenantId: Sprk.Bff.Api.Infrastructure.Authentication.TenantResolution.ResolveTenantId(context.User),
                callerSystemUserId: modifier);

            if (result.Outcome == Sprk.Bff.Api.Services.Documents.PointerAttachOutcome.Attached)
            {
                if (!result.AlreadyAttached)
                {
                    await EnqueueAttachedFileIndexingAsync(fileIndexing, idempotency, notifications, documentId, result, context, logger);
                }

                return TypedResults.Ok(new AttachDocumentFileResponse(
                    documentId, result.DriveId!, result.ItemId!, result.AlreadyAttached));
            }

            var status = result.Outcome switch
            {
                Sprk.Bff.Api.Services.Documents.PointerAttachOutcome.InvalidRequest => StatusCodes.Status400BadRequest,
                Sprk.Bff.Api.Services.Documents.PointerAttachOutcome.NotTheCreator => StatusCodes.Status403Forbidden,
                Sprk.Bff.Api.Services.Documents.PointerAttachOutcome.NotTheUploader => StatusCodes.Status403Forbidden,
                Sprk.Bff.Api.Services.Documents.PointerAttachOutcome.UploaderUnverifiable => StatusCodes.Status503ServiceUnavailable,
                _ => StatusCodes.Status409Conflict,
            };

            return TypedResults.Problem(
                statusCode: status,
                title: "File Not Attached",
                detail: result.Detail,
                extensions: new Dictionary<string, object?>
                {
                    ["errorCode"] = AttachRefusedCode,
                    ["reasonCode"] = result.Outcome.ToString(),
                    ["traceId"] = traceId,
                });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Fail closed: nothing was attached unless the final write succeeded.
            logger.LogError(ex, "Attaching a file to document {DocumentId} failed", documentId);
            return TypedResults.Problem(
                statusCode: 500,
                title: "Internal Server Error",
                detail: "The file could not be attached to the document.",
                extensions: new Dictionary<string, object?> { ["traceId"] = traceId });
        }
    }

    /// <summary>The <c>Source</c> tag of the index job the attach route queues (telemetry / debugging).</summary>
    internal const string AttachIndexingSource = "DocumentAttach";

    /// <summary>
    /// bff-performance-r1 FR-02: after a FIRST successful attach, queue the app-only RAG index of the file through the ADR-013 indexing
    /// facade (<see cref="Sprk.Bff.Api.Services.Ai.PublicContracts.IRelocatedFileIndexing.IndexBffUploadedDocumentAsync"/>, over
    /// <c>IPostUploadIndexingEnqueuer</c>): the document id and no parent (the job reads the bytes app-only after the
    /// document-pointer check and takes the parent from the row), the caller's tenant and the uploader's Entra object id from the
    /// validated token (the job sends that person one bell if the index fails on its final delivery), and the first-index flag (the
    /// job clears no parent when the row names no record). A same-file replay queues nothing: its first attach did. Never fails
    /// the attach.
    /// <para>Decision #enqueue-fail: the enqueue is bounded by <see cref="AttachIndexEnqueueTimeout"/> (its own timer, not the
    /// request's cancellation, so a client that disconnects after the pointer was stamped does not leave the file unqueued). When
    /// it faults, answers pending, or runs out of time, the uploader gets the same index-failed bell at once (same marker as the
    /// job's, so at most one per document), also bounded; the attach response is unchanged.</para>
    /// <para>Shared with <see cref="Sprk.Bff.Api.Services.Documents.StagedDocumentPersistService"/> (spaarkeai-mcp-bff-api-r3 task 022),
    /// which attaches a server-held file for the same caller and queues its index the same way. Returns whether the index job was
    /// queued; the route ignores the answer (its response is unchanged), the service reports a <c>false</c> as a warning.</para>
    /// </summary>
    internal static async Task<bool> EnqueueAttachedFileIndexingAsync(
        Sprk.Bff.Api.Services.Ai.PublicContracts.IRelocatedFileIndexing fileIndexing,
        Sprk.Bff.Api.Services.Jobs.IIdempotencyService idempotency,
        Sprk.Bff.Api.Services.NotificationService notifications,
        Guid documentId,
        Sprk.Bff.Api.Services.Documents.PointerAttachResult attached,
        HttpContext context,
        ILogger logger)
    {
        var uploader = CallerResolution.ResolveObjectId(context.User);
        string? notQueued;
        using (var enqueueTimeout = new CancellationTokenSource(AttachIndexEnqueueTimeout))
        {
            try
            {
                var outcome = await fileIndexing.IndexBffUploadedDocumentAsync(
                    new Sprk.Bff.Api.Services.Ai.PublicContracts.UploadedDocumentIndexRequest(
                        DriveId: attached.DriveId!,
                        ItemId: attached.ItemId!,
                        FileName: attached.FileName ?? string.Empty,
                        FileSizeBytes: attached.FileSizeBytes,
                        ContentType: null,
                        DocumentId: documentId.ToString("D"),
                        Source: AttachIndexingSource,
                        CorrelationId: context.TraceIdentifier,
                        UploaderObjectId: uploader,
                        CallerTenantId: Sprk.Bff.Api.Infrastructure.Authentication.TenantResolution.ResolveTenantId(context.User),
                        FirstIndex: true),
                    enqueueTimeout.Token).WaitAsync(AttachIndexEnqueueTimeout);

                notQueued = outcome.Settled ? null : outcome.Detail;
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
                notQueued = $"not queued within {AttachIndexEnqueueTimeout.TotalSeconds:0} s";
            }
            catch (Exception ex)
            {
                notQueued = ex.GetType().Name;
            }
        }

        if (notQueued is null)
        {
            return true;
        }

        logger.LogWarning(
            "Document {DocumentId}: the file was attached but its search index was not queued ({Detail}); the uploader is told.",
            documentId, notQueued);

        if (string.IsNullOrWhiteSpace(uploader))
        {
            return false; // unreachable: the attach succeeds only for the caller who uploaded the file
        }

        try
        {
            using var bellTimeout = new CancellationTokenSource(AttachIndexEnqueueTimeout);
            await Sprk.Bff.Api.Services.Jobs.Handlers.RagIndexingJobHandler.RaiseIndexFailedBellOnceAsync(
                    idempotency, notifications, logger, documentId.ToString("D"), uploader, "Document attach", bellTimeout.Token)
                .WaitAsync(AttachIndexEnqueueTimeout);
        }
        catch (Exception ex)
        {
            logger.LogError(
                "Document {DocumentId}: the index-failed bell for an unqueued index was not created ({ExceptionType}).",
                documentId, ex.GetType().Name);
        }

        return false;
    }

    /// <summary>
    /// How long the attach route waits for its index job to be queued (and, if it was not, for the bell): short, so a queue outage
    /// never holds the attach near the App Service request limit (the Service Bus SDK's own retries can take minutes).
    /// </summary>
    internal static readonly TimeSpan AttachIndexEnqueueTimeout = TimeSpan.FromSeconds(8);
}

/// <summary>The file a client uploaded (the drive and item ids the upload route returned). Task 166 f1.</summary>
public sealed record AttachDocumentFileRequest(string? DriveId, string? ItemId);

/// <summary>The attached pointer. <paramref name="AlreadyAttached"/>: this same file was attached before (idempotent).</summary>
public sealed record AttachDocumentFileResponse(Guid DocumentId, string DriveId, string ItemId, bool AlreadyAttached);
