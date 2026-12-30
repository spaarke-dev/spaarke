using System.Globalization;
using Azure;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Services.Finance.Files;

namespace Sprk.Bff.Api.Api.Finance;

/// <summary>
/// <c>GET /api/finance/files/{fileId}/content</c> (ebilling-r1 task 090; procedure-and-file-model sections 4.3, 5.3): the internal
/// route that serves a Stored File's bytes. Flagged-external users get invoice files through 093's firm route, never this one.
/// </summary>
/// <remarks>
/// <para><b>Order (uac-r2 Q5, F1-3, F1-e, F4-2).</b> <c>RequireAuthorization</c> (group) → <see cref="StoredFileAccessFilterExtensions.AddStoredFileAccessFilter{TBuilder}"/>,
/// which runs every check of the download rule before the handler: (1) step 0 → 403 before any
/// record read; (2) app-only row read → unknown 404, fault 503; (3) the caller's own Read on the parent (gate variant) → else 404;
/// (4) the copy rule → else 404; (5) Servable, own path, scan verdict → 404 / 409 <c>file_scan_pending</c> / 503
/// <c>file_store_unavailable</c> → then the eBilling kill switch (<c>RequireEbillingEnabled</c>, ADR-018), chained AFTER the
/// authorization filter as on every eBilling route, so the flag never replaces authorization. Every 404 is
/// <see cref="ProblemDetailsHelper.UniformRecordNotFound"/>, the same bytes as an unknown id's.</para>
/// <para><b>Handler.</b> Opens the blob pinned to the ETag whose verdict the filter read (a blob changed since answers 409), writes
/// the ONE <see cref="StoredFileAudit.Downloaded"/> event, then streams with the row's content type, <c>nosniff</c>, <c>no-store</c>
/// and a sandbox CSP. No SAS or storage URL reaches the client.</para>
/// <para><b>Upload (task 123).</b> <c>POST /api/finance/invoices/{invoiceId}/files</c> adds one supporting file to an Active invoice through
/// <see cref="StoredFileService.UploadForCallerAsync"/>; see <c>UploadInvoiceFile</c> for its order.</para>
/// </remarks>
public static class StoredFileEndpoints
{
    /// <summary>The 409 errorCode while a file has no usable scan verdict.</summary>
    public const string ScanPendingErrorCode = "file_scan_pending";

    /// <summary>The 503 errorCode when the store (or a read it needs) is unavailable.</summary>
    public const string StoreUnavailableErrorCode = "file_store_unavailable";

    /// <summary>Upload (task 123): 400, no <c>file</c> part, more than one file part, or a body that is not multipart/form-data.</summary>
    public const string FileRequiredErrorCode = "ebilling.files.file_required";

    /// <summary>Upload (task 123): 400, the file has 0 bytes.</summary>
    public const string FileEmptyErrorCode = "ebilling.files.file_empty";

    /// <summary>Upload (task 123): 413, over <c>Ebilling:MaxSubmissionFileSizeMb</c> (the submission limit) or the server's body cap.</summary>
    public const string FileTooLargeErrorCode = "ebilling.files.file_too_large";

    /// <summary>Upload (task 123): 409, the invoice is Inactive (Paid, Rejected, Returned to Firm, Cancelled or Superseded: statecode 1).</summary>
    public const string InvoiceInactiveErrorCode = "ebilling.invoice.inactive";

    /// <summary>Upload (task 123 fix round 1): 409 with <c>Retry-After</c>, the invoice's own submission is still storing its files (its Invoice PDF is not yet Servable).</summary>
    public const string FilesPendingErrorCode = "ebilling.invoice.files_pending";

    /// <summary>Upload (task 123 fix round 1): 409, the invoice already holds <see cref="MaxListedFiles"/> files (any status). Not retryable.</summary>
    public const string FileLimitReachedErrorCode = "ebilling.files.limit_reached";

    /// <summary>The <c>Retry-After</c> (seconds) of the upload's 503 <see cref="StoreUnavailableErrorCode"/>.</summary>
    internal const int UploadRetryAfterSeconds = 30;

    public static IEndpointRouteBuilder MapStoredFileEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/finance")
            .RequireAuthorization()
            .RequireInternalFinanceCaller() // step 0 on every /api/finance route (section 5.3, task 099); the filter below runs it
            .WithTags("Finance");

        group.MapGet("/files/{fileId:guid}/content", GetContent)
            .AddStoredFileAccessFilter()
            .RequireEbillingEnabled()
            .WithName("GetStoredFileContent")
            .WithSummary("Download a stored file's bytes (internal callers)")
            .WithDescription(
                "Serves an invoice PDF, supporting file, Procedure source or export file to an internal caller who can Read its parent " +
                "(and its source document, for a copy). 404 for an unknown file and for one the caller may not see; 409 file_scan_pending " +
                "while the malware scan has no verdict.")
            .Produces(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // GET /api/finance/invoices/{invoiceId}/files (ebilling-r1 task 151e): the invoice form's Files section. Authorized on the invoice
        // as the caller (finance.read), every denial the uniform 404; then the kill switch. The per-file decision is the content route's
        // (StoredFileAccessFilter.DecideRowAsync), so the list shows exactly the files whose Open would be served or is waiting for a scan.
        group.MapGet("/invoices/{invoiceId:guid}/files", ListInvoiceFiles)
            .AddFinanceAuthorizationFilter("finance.read", FinanceAuthorizationFilter.InvoiceEntitySet, routeKey: "invoiceId", FinanceDenial.UniformNotFound)
            .RequireEbillingEnabled()
            .WithName("ListInvoiceFiles")
            .WithSummary("List an invoice's servable files (internal callers)")
            .WithDescription(
                "Lists the invoice's Invoice PDF first, then its supporting files, that GET /api/finance/files/{fileId}/content would serve to " +
                "this caller (or serve once its malware scan finishes: scanState Pending). The same decision, not a second copy. Each file " +
                "carries its source email Document (id and name) when it is a copy of one. 404 for an unknown invoice and for one the caller " +
                "may not read; 503 when any read faults (never a partial list).")
            .Produces<IReadOnlyList<InvoiceFileListItem>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // POST /api/finance/invoices/{invoiceId}/files (ebilling-r1 task 123, EB-D-161; wire contract notes/123-upload-contract.md): an
        // internal caller adds ONE supporting file to an existing Active invoice. The caller's own Write on the invoice is the filter's
        // ("ebilling.invoice.decide", as the caller, before the body is read): no Write and an unknown invoice are the uniform 404, a rights
        // answer Dataverse did not complete is 403 system_failure, step 0 keeps its 403 (FinanceDenial.UniformNotFoundForRecord); then the
        // kill switch. UploadForCallerAsync asks the caller's Write again (the backstop) and stages, writes and flips the row.
        group.MapPost("/invoices/{invoiceId:guid}/files", UploadInvoiceFile)
            .AddFinanceAuthorizationFilter("ebilling.invoice.decide", FinanceAuthorizationFilter.InvoiceEntitySet, routeKey: "invoiceId", FinanceDenial.UniformNotFoundForRecord)
            .RequireEbillingEnabled()
            .DisableAntiforgery() // multipart upload; auth is the JWT + the caller's own Write on the invoice, not a form token
                                  // No Accepts<IFormFile>("multipart/form-data"): that metadata makes routing answer a non-multipart body 415 before authorization;
                                  // the contract answers it 400 ebilling.files.file_required, after the caller's checks (the description names the body).
                                  // The submission routes' body cap (the configurable ceiling plus the envelope), above Kestrel's 30 MB default; the configured
                                  // limit itself is checked by the handler (413 ebilling.files.file_too_large).
            .WithMetadata(new RequestSizeLimitAttribute(InvoiceSubmissionHttp.MaxRequestBodyBytes))
            .WithName("UploadInvoiceSupportingFile")
            .WithSummary("Add one supporting file to an Active invoice (internal callers)")
            .WithDescription(
                "multipart/form-data with exactly one file part named \"file\". Stores it as an Invoice supporting file (not visible to the " +
                "firm) under the invoice, synchronously: 201 means stored (a download still waits for the malware scan). 400 " +
                "ebilling.files.file_required / ebilling.files.file_empty; 413 ebilling.files.file_too_large; 404 for an unknown invoice and " +
                "for one the caller cannot Write; 409 ebilling.invoice.inactive; 409 ebilling.invoice.files_pending (Retry-After) while the " +
                "invoice's own submission is storing its files; 409 ebilling.files.limit_reached at the per-invoice file limit (also after " +
                "the file was stored, when concurrent uploads passed the limit: the file is then removed); 503 " +
                "file_store_unavailable (Retry-After) when nothing could be stored.")
            .Produces<InvoiceFileUploaded>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return app;
    }

    /// <summary>
    /// The upload (task 123), in order, after the filters: (1) the invoice (<see cref="RefuseForInvoiceAsync"/>): gone since the rights
    /// check → the uniform 404, Inactive (statecode 1) → 409 <see cref="InvoiceInactiveErrorCode"/>, a read fault or no state → 503, its
    /// Invoice PDF not yet Servable → 409 <see cref="FilesPendingErrorCode"/>, <see cref="MaxListedFiles"/> files already → 409
    /// <see cref="FileLimitReachedErrorCode"/>; (2) the request: a Content-Length over the limit → 413, the server's cap while it is read →
    /// 413, not multipart or a malformed multipart body → 400; then (1) again from fresh reads (fix round 1 F1-e: the body may arrive after
    /// the invoice changed); exactly one file part named <c>file</c> → else 400 <see cref="FileRequiredErrorCode"/>; 0 bytes → 400
    /// <see cref="FileEmptyErrorCode"/>; over the limit → 413; (3) <see cref="StoredFileService.PrecheckUploadAsync"/> (name, type, size, a
    /// store that can stage now), no write; (4) <see cref="StoredFileService.UploadForCallerAsync"/>: step 0, the caller's Write again (gate
    /// variant; a refusal there is 403 system_failure), owner, stage, row, flip. Every refusal before (4) stores nothing; a fault in (4)
    /// leaves no Servable row (a failed row write deletes the staged blob, a refused flip leaves the row Not yet servable) and answers 503
    /// with <c>Retry-After</c>; (5) fix round 2 (uac-r2 condition 1, <see cref="RecountAfterUploadAsync"/>): once the row is Servable, the
    /// invoice's rows are counted again, because (1) counts them before the write and concurrent uploads can all pass it. More than
    /// <see cref="MaxListedFiles"/> → this file's row and blob are removed (<see cref="StoredFileService.RemoveOwnUploadAsync"/>) and the
    /// answer is 409 <see cref="FileLimitReachedErrorCode"/>; a faulted count or removal → 503 with <c>Retry-After</c>. Step (5) runs on
    /// <see cref="CancellationToken.None"/>, so a cancelled request never skips the removal of a row it already wrote.
    /// </summary>
    private static async Task<IResult> UploadInvoiceFile(
        Guid invoiceId, HttpContext httpContext, StoredFileService service, IGenericEntityService entities,
        IOptionsMonitor<EbillingOptions> ebilling, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        var logger = loggerFactory.CreateLogger(typeof(StoredFileEndpoints).FullName!);
        var parent = new StoredFileParent(StoredFileParentKind.Invoice, invoiceId);

        // (1) The invoice, before the body is read: its state (an Inactive invoice cannot be changed, owner 2026-10-21, task 097), its own
        // submission's files all stored, and room for one more file.
        if (await RefuseForInvoiceAsync(invoiceId, parent, entities, service, logger, httpContext, ct) is { } refusedBefore)
        {
            return refusedBefore;
        }

        // (2) The request: the submission routes' size limit, checked before and while the body is read.
        var request = httpContext.Request;
        var maxMb = ebilling.CurrentValue.MaxSubmissionFileSizeMb;
        var maxBytes = (long)maxMb * 1024 * 1024;
        if (request.ContentLength > maxBytes + (1024 * 1024)) // the multipart envelope adds a little; the file itself is checked below
        {
            return FileTooLarge(maxMb);
        }

        // A chunked body has no Content-Length: the server stops reading it at the configured limit (the 413 below).
        if (httpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } cap)
        {
            cap.MaxRequestBodySize = maxBytes + (1024 * 1024);
        }

        if (!request.HasFormContentType)
        {
            return FileRefused(FileRequiredErrorCode, "The request must be multipart/form-data with one file part named \"file\".");
        }

        IFormCollection form;
        try
        {
            form = await request.ReadFormAsync(ct);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return FileTooLarge(maxMb);
        }
        catch (Exception ex) when (ex is InvalidDataException or BadHttpRequestException)
        {
            // The parser's message can echo request content, so it is not returned.
            return FileRefused(FileRequiredErrorCode, "The request body is not valid multipart/form-data.");
        }
        catch (IOException ex) when (!ct.IsCancellationRequested && ex is not Microsoft.AspNetCore.Connections.ConnectionResetException)
        {
            // Fix round 1 (F1-c): a truncated multipart body or part headers, or a body that is not multipart under a multipart content
            // type, ends the parser's stream early. An IOException of a request the client abandoned (the request's token is cancelled)
            // or of a reset connection (ConnectionResetException) is not caught: it passes through like the cancellation it is.
            // ISS-043 fix round 1 (F1): the same IOException type is a server-side temp-disk fault when the parser buffers a file part over
            // 64 KB, so the 400 is logged at Warning with the exception type and HResult only (never the message, which can echo request
            // content).
            logger.LogWarning(
                "A multipart request body could not be read ({ExceptionType}, HResult 0x{HResult:X8}); answered 400.", ex.GetType().Name, ex.HResult);
            return FileRefused(FileRequiredErrorCode, "The request body is not valid multipart/form-data.");
        }

        // Fix round 1 (F1-e): the body can take a while to arrive; the invoice is read again, so a file is never added to an invoice that
        // became Inactive, began storing a submission's files or reached the limit while the body was read.
        if (await RefuseForInvoiceAsync(invoiceId, parent, entities, service, logger, httpContext, ct) is { } refusedAfter)
        {
            return refusedAfter;
        }

        // Exactly one file part, named "file" (EB-D-161: one file per request).
        if (form.Files.Count != 1 || !string.Equals(form.Files[0].Name, "file", StringComparison.Ordinal))
        {
            return FileRefused(FileRequiredErrorCode, "Send exactly one file part named \"file\"; send several files as several requests.");
        }

        var file = form.Files[0];
        if (file.Length == 0)
        {
            return FileRefused(FileEmptyErrorCode, "The file is empty.");
        }

        if (file.Length > maxBytes)
        {
            return FileTooLarge(maxMb);
        }

        // Stored as given (contract): the part's file name and content type. A part with no type is stored as an octet stream.
        var fileName = Path.GetFileName(file.FileName);
        var contentType = string.IsNullOrWhiteSpace(file.ContentType) ? OctetStream : file.ContentType;

        // (3) What the store would refuse about the request itself, decided with no write.
        string? early;
        try
        {
            early = await service.PrecheckUploadAsync(StoredFilePurpose.InvoiceSupportingFile, parent, fileName, contentType, file.Length, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Invoice {InvoiceId}: the file store check faulted; no file stored (503)", invoiceId);
            return UploadUnavailable(httpContext);
        }

        if (early is not null)
        {
            logger.LogWarning("Invoice {InvoiceId}: supporting file refused before anything was written ({Code})", invoiceId, early);
            return UploadRefused(StoredFileCreateResult.Refused(early), maxMb, httpContext);
        }

        // (4) Stage → row → flip, as the caller (step 0 and the caller's Write again inside).
        StoredFileCreateResult stored;
        try
        {
            await using var content = file.OpenReadStream();
            stored = await service.UploadForCallerAsync(
                httpContext.User, TokenHelper.ExtractBearerTokenOrNull(httpContext), StoredFilePurpose.InvoiceSupportingFile, parent, fileName,
                contentType, content, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A staging or row-write fault: the service deleted the bytes this attempt staged (or left them to the reconcile job); no row
            // is Servable.
            logger.LogError(ex, "Invoice {InvoiceId}: the supporting file could not be stored ({ExceptionType}); 503", invoiceId, ex.GetType().Name);
            return UploadUnavailable(httpContext);
        }

        if (!stored.IsCreated)
        {
            logger.LogWarning("Invoice {InvoiceId}: the supporting file was refused ({Code})", invoiceId, stored.RefusalCode);
            return UploadRefused(stored, maxMb, httpContext);
        }

        var fileId = stored.FileId!.Value;

        // (5) Fix round 2 (uac-r2 condition 1): the limit is checked by reads BEFORE the write, so concurrent uploads can all pass it and
        // push the invoice past MaxListedFiles (the list route then answers 503 for that invoice for good). The invoice's rows are counted
        // again now that this file's row exists; over the limit, this file is removed and the answer is the limit's 409.
        if (await RecountAfterUploadAsync(invoiceId, fileId, service, logger, httpContext) is { } overLimit)
        {
            return overLimit;
        }

        logger.LogInformation("Invoice {InvoiceId}: supporting file {FileId} stored ({SizeBytes} bytes)", invoiceId, fileId, file.Length);
        return TypedResults.Created(
            $"/api/finance/files/{fileId}/content", new InvoiceFileUploaded(fileId, StoredFileSchema.StoredName(fileName), file.Length));
    }

    private const string InvoiceStateColumn = "statecode";
    private const string InvoiceStatusColumn = "statuscode";

    /// <summary>
    /// The upload's checks of the invoice itself (task 123; fix round 1 F1-a, F1-b, F1-e), run before the body is read and again after it,
    /// each time from fresh reads. Null when the upload may go on; otherwise the refusal. In order: the invoice's state, read app-only (gone
    /// since the rights check → the uniform 404; Inactive → 409 <see cref="InvoiceInactiveErrorCode"/>; a read fault or a missing or unknown
    /// statecode → 503); then the invoice's Stored File rows (<see cref="StoredFileService.ReadRowsForInvoiceAsync"/>, a fault → 503): an
    /// Invoice PDF row that is not Servable → 409 <see cref="FilesPendingErrorCode"/> with <c>Retry-After</c> (the invoice's own submission
    /// is still storing its files: the commit gate flips the Invoice PDF last, and a file added before that would be counted, flipped and
    /// undone as the commit's); <see cref="MaxListedFiles"/> rows or more of any status → 409 <see cref="FileLimitReachedErrorCode"/> (the
    /// list route cannot show more). An invoice with no Invoice PDF row has no submission pending and is not refused for it.
    /// </summary>
    private static async Task<IResult?> RefuseForInvoiceAsync(
        Guid invoiceId, StoredFileParent parent, IGenericEntityService entities, StoredFileService service, ILogger logger,
        HttpContext httpContext, CancellationToken ct)
    {
        Entity? invoice;
        try
        {
            invoice = await entities.RetrieveAsync(parent.Table, invoiceId, [InvoiceStateColumn, InvoiceStatusColumn], ct);
        }
        catch (Exception ex) when (InvoiceSubmissionEndpoints.IsNotFound(ex))
        {
            invoice = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Invoice {InvoiceId}: its state could not be read; no file stored (503)", invoiceId);
            return UploadUnavailable(httpContext);
        }

        if (invoice is null)
        {
            // Gone since the rights check: the same answer as a refusal, so nothing about the invoice is revealed.
            return ProblemDetailsHelper.UniformRecordNotFound(httpContext);
        }

        var state = invoice.GetAttributeValue<OptionSetValue>(InvoiceStateColumn)?.Value;
        if (state == Services.Finance.InvoiceStatusCodes.StateInactive)
        {
            logger.LogInformation("Invoice {InvoiceId}: supporting file refused, the invoice is Inactive (statuscode {Status})",
                invoiceId, invoice.GetAttributeValue<OptionSetValue>(InvoiceStatusColumn)?.Value);
            return Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Invoice is closed",
                detail: "This invoice is no longer active, so no file can be added to it. Nothing was stored.",
                extensions: new Dictionary<string, object?> { ["errorCode"] = InvoiceInactiveErrorCode });
        }

        if (state != Services.Finance.InvoiceStatusCodes.StateActive)
        {
            // Fail closed: a state this lifecycle does not know is never read as Active.
            logger.LogError("Invoice {InvoiceId}: unknown statecode {State}; no file stored (503)", invoiceId, state);
            return UploadUnavailable(httpContext);
        }

        IReadOnlyList<StoredFileRow> rows;
        try
        {
            rows = await service.ReadRowsForInvoiceAsync(invoiceId, MaxListedFiles + 1, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Invoice {InvoiceId}: its stored files could not be read; no file stored (503)", invoiceId);
            return UploadUnavailable(httpContext);
        }

        if (rows.Any(r => r.Purpose == StoredFilePurpose.InvoicePdf && r.Status != StoredFileStatus.Servable))
        {
            logger.LogInformation("Invoice {InvoiceId}: supporting file refused, the invoice's submission is still storing its files (409)", invoiceId);
            httpContext.Response.Headers.RetryAfter = UploadRetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            return Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Invoice files are being stored",
                detail: "The invoice's own submission is still storing its files. Nothing was stored. Try again shortly.",
                extensions: new Dictionary<string, object?> { ["errorCode"] = FilesPendingErrorCode });
        }

        if (rows.Count >= MaxListedFiles)
        {
            logger.LogInformation("Invoice {InvoiceId}: supporting file refused, the invoice has {Max} or more stored files (409)", invoiceId, MaxListedFiles);
            return FileLimitReached();
        }

        return null;
    }

    /// <summary>
    /// Fix round 2 (uac-r2 condition 1): the upload's step (5), after <see cref="StoredFileService.UploadForCallerAsync"/> answered Created.
    /// <see cref="RefuseForInvoiceAsync"/> counts the rows BEFORE the write, so two uploads at <c>MaxListedFiles - 1</c> rows can both pass
    /// and leave the invoice over the limit, which the list route reads as a fault (503) from then on. Null when the file may stay. In
    /// order: the invoice's rows are counted again with the same capped read (<c>MaxListedFiles + 1</c>), now that this file's row exists;
    /// at most <see cref="MaxListedFiles"/> → null (201); more → this file is removed (<see cref="RemoveUploadedFileAsync"/>) and the answer
    /// is 409 <see cref="FileLimitReachedErrorCode"/>. Each concurrent upload over the limit removes its own file, so all of them may be
    /// removed; each can retry. Fail-safe: a faulted count also removes the file (its answer, 503 with <c>Retry-After</c>, says nothing
    /// was stored); a removal that fails answers 503 and logs the residue (at worst the invoice stays over the limit, the state before
    /// this check existed). Everything here runs on <see cref="CancellationToken.None"/>: the row already exists, and a cancelled request
    /// must not skip its removal (as <see cref="StoredFileService.FlipToServableAsync"/> runs its committed step on None).
    /// </summary>
    private static async Task<IResult?> RecountAfterUploadAsync(
        Guid invoiceId, Guid fileId, StoredFileService service, ILogger logger, HttpContext httpContext)
    {
        int count;
        try
        {
            count = (await service.ReadRowsForInvoiceAsync(invoiceId, MaxListedFiles + 1, CancellationToken.None)).Count;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Invoice {InvoiceId}: its stored files could not be counted after file {FileId} was stored; removing the file (503)",
                invoiceId, fileId);
            await RemoveUploadedFileAsync(invoiceId, fileId, service, logger);
            return UploadUnavailable(httpContext);
        }

        if (count <= MaxListedFiles)
        {
            return null;
        }

        logger.LogWarning("Invoice {InvoiceId}: {Count} stored files after file {FileId} was stored (a concurrent upload); removing it (409)",
            invoiceId, count, fileId);
        return await RemoveUploadedFileAsync(invoiceId, fileId, service, logger)
            ? FileLimitReached()
            : UploadUnavailable(httpContext);
    }

    /// <summary>
    /// Fix round 2: removes the file this request just stored, through <see cref="StoredFileService.RemoveOwnUploadAsync"/> (the row's
    /// writer; the submission undo's order: read, withdraw, blob, row), on <see cref="CancellationToken.None"/>. True when nothing is left;
    /// false when a step faulted (the service logs the step; a step that failed after the withdraw leaves a Removed row, never a Servable one).
    /// </summary>
    private static async Task<bool> RemoveUploadedFileAsync(Guid invoiceId, Guid fileId, StoredFileService service, ILogger logger)
    {
        try
        {
            await service.RemoveOwnUploadAsync(fileId, CancellationToken.None);
            logger.LogInformation("Invoice {InvoiceId}: file {FileId} removed (row and blob)", invoiceId, fileId);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Invoice {InvoiceId}: file {FileId} could not be removed; it stays under the invoice (Removed once the withdraw has run) and " +
                "may leave the invoice over the file limit", invoiceId, fileId);
            return false;
        }
    }

    private static IResult FileLimitReached() =>
        Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "File limit reached",
            detail: $"An invoice holds at most {MaxListedFiles} files. Nothing was stored.",
            extensions: new Dictionary<string, object?> { ["errorCode"] = FileLimitReachedErrorCode });

    /// <summary>A refusal of the store, as the upload route answers it (also the early refusals of <see cref="StoredFileService.PrecheckUploadAsync"/>).</summary>
    private static IResult UploadRefused(StoredFileCreateResult stored, int maxMb, HttpContext httpContext) =>
        stored.RefusalCode switch
        {
            // The filter admitted the caller and found Write moments earlier; a second refusal is the rights changing in between, or an
            // answer that was not had (the gate variant answers no rights for a 429, a 5xx or a token failure). Fix round 1 (F1-d): both are
            // the filter's answer for rights it could not establish, 403 system_failure (retry), never the uniform 404 ("no such invoice").
            // The filter proved Write first, so this reveals nothing.
            StoredFileRefusal.CallerNotInternal or StoredFileRefusal.NoWriteOnParent =>
                ProblemDetailsHelper.Forbidden(FinanceAuthorizationFilter.SystemFailureReasonCode, traceId: httpContext.TraceIdentifier),
            StoredFileRefusal.OwnerUnresolved => ProblemDetailsHelper.RecordOwnerRefused(stored.OwnerRefusalCode, null, "file", httpContext.TraceIdentifier),
            StoredFileRefusal.InvalidRequest => FileRefused(FileRequiredErrorCode, "The file's name or content type is not accepted."),
            StoredFileRefusal.SizeOutOfRange => FileTooLarge(maxMb),
            _ => UploadUnavailable(httpContext), // not configured, a refused stage or flip: nothing Servable was left
        };

    private static IResult FileRefused(string errorCode, string detail) =>
        Results.Problem(
            statusCode: StatusCodes.Status400BadRequest, title: "File not accepted", detail: detail,
            extensions: new Dictionary<string, object?> { ["errorCode"] = errorCode });

    private static IResult FileTooLarge(int maxMb) =>
        Results.Problem(
            statusCode: StatusCodes.Status413PayloadTooLarge, title: "File too large", detail: $"The file may be at most {maxMb} MB.",
            extensions: new Dictionary<string, object?> { ["errorCode"] = FileTooLargeErrorCode });

    /// <summary>The upload's 503 <see cref="StoreUnavailableErrorCode"/> with <c>Retry-After</c>: nothing Servable was stored, try again.</summary>
    private static IResult UploadUnavailable(HttpContext httpContext)
    {
        httpContext.Response.Headers.RetryAfter = UploadRetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        return Results.Problem(
            title: "File store unavailable",
            detail: "The file could not be stored right now; nothing was stored. Try again later.",
            statusCode: StatusCodes.Status503ServiceUnavailable,
            extensions: new Dictionary<string, object?>
            {
                ["errorCode"] = StoreUnavailableErrorCode,
                ["correlationId"] = httpContext.TraceIdentifier,
            });
    }

    /// <summary>The most files one invoice lists. The submission commit refuses an invoice with more (<c>SubmissionCommitGate.MaxFiles</c>) and the
    /// upload route refuses a file at this many (task 123 fix round 1, <see cref="FileLimitReachedErrorCode"/>), so more rows are a fault, never a truncated list.</summary>
    internal const int MaxListedFiles = 50;

    /// <summary>The <c>scanState</c> of a file the content route serves.</summary>
    public const string ScanStateReady = "Ready";

    /// <summary>The <c>scanState</c> of a file the content route would answer 409 <c>file_scan_pending</c>.</summary>
    public const string ScanStatePending = "Pending";

    private static async Task<IResult> ListInvoiceFiles(
        Guid invoiceId, HttpContext httpContext, StoredFileService service, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        var logger = loggerFactory.CreateLogger(typeof(StoredFileEndpoints).FullName!);
        try
        {
            // Step 0 again, for the caller's systemuser id (the authorization filter already refused anyone it refuses; fail closed anyway).
            var stepZero = await FinanceAuthorizationFilter.EvaluateStepZeroAsync(httpContext.User, httpContext.RequestServices, logger, ct);
            if (!stepZero.IsInternal || stepZero.SystemUserId is not { } callerSystemUserId)
            {
                // A fault in step 0 here (the authorization filter just admitted this caller) is a read fault: 503, never a "not found".
                // Only a real refusal (flagged external, no active row) is the uniform 404.
                return stepZero.RefusalReasonCode == FinanceAuthorizationFilter.SystemFailureReasonCode
                    ? StoredFileAccessFilter.Unavailable(httpContext)
                    : ProblemDetailsHelper.UniformRecordNotFound(httpContext);
            }

            var rows = await service.ReadRowsForInvoiceAsync(invoiceId, MaxListedFiles + 1, ct);
            if (rows.Count > MaxListedFiles)
            {
                logger.LogError("Invoice {InvoiceId}: more than {Max} stored files; refusing a truncated list (503)", invoiceId, MaxListedFiles);
                return StoredFileAccessFilter.Unavailable(httpContext);
            }

            // Only this invoice's own invoice files (a row whose parent is anything else is never this list's).
            var ownRows = rows
                .Where(r => r.Parent is { Kind: StoredFileParentKind.Invoice } parent && parent.Id == invoiceId)
                .ToList();

            var probe = httpContext.RequestServices.GetRequiredService<CallerRecordAccessProbe>();
            var callerToken = TokenHelper.ExtractBearerTokenOrNull(httpContext);
            var rights = new CallerRightsMemo(probe, callerToken);
            if (ownRows.Count > 0)
            {
                // Ask the caller's rights ONCE for the invoice and every distinct source document, keeping "Dataverse said no" apart from
                // "Dataverse said nothing". The gate variant answers None for a 429, a 5xx, an OBO failure or a WhoAmI failure, which
                // DecideRowAsync would read as "cannot read" and silently drop the file: a partial list or "No files". An unknown answer
                // is a read fault here: 503, never a partial or empty list. The ids come from the file store, never from the caller, so
                // there is no unknown-vs-denied oracle to equalize and this variant needs no timing equalization (the invoice itself was
                // already authorized by the route's filter on the equalized path).
                var targets = new List<(string EntitySet, Guid RecordId)> { (StoredFileSchema.InvoiceEntitySet, invoiceId) };
                targets.AddRange(ownRows
                    .Where(r => r.SourceDocumentId is not null)
                    .Select(r => r.SourceDocumentId!.Value)
                    .Distinct()
                    .Select(id => (StoredFileSchema.DocumentEntitySet, id)));

                var answers = await probe.GetCallerRightsForRecordsOrUnknownAsync(callerToken, targets, ct);
                if (answers is null || answers.Count != targets.Count || answers.Any(a => a is null))
                {
                    logger.LogError("Invoice {InvoiceId}: the caller's rights on {Count} record(s) could not be established; refusing a partial list (503)", invoiceId, targets.Count);
                    return StoredFileAccessFilter.Unavailable(httpContext);
                }

                for (var i = 0; i < targets.Count; i++)
                {
                    rights.Seed(targets[i].EntitySet, targets[i].RecordId, answers[i]!.Value);
                }
            }

            var listed = new List<(StoredFileRow Row, string ScanState)>();
            foreach (var row in ownRows)
            {
                var decision = await StoredFileAccessFilter.DecideRowAsync(service, row, callerSystemUserId, rights, logger, ct);
                switch (decision.Outcome)
                {
                    case StoredFileDownloadOutcome.Serve:
                        listed.Add((row, ScanStateReady));
                        break;
                    case StoredFileDownloadOutcome.ScanPending:
                        listed.Add((row, ScanStatePending));
                        break;
                    case StoredFileDownloadOutcome.Unavailable:
                    case StoredFileDownloadOutcome.Forbidden:
                        return StoredFileAccessFilter.Unavailable(httpContext);
                    default:
                        break; // NotFound: what the content route would 404 is not listed.
                }
            }

            var names = new Dictionary<Guid, string?>();
            var items = new List<InvoiceFileListItem>(listed.Count);
            foreach (var (row, scanState) in listed
                .OrderBy(x => x.Row.Purpose == StoredFilePurpose.InvoicePdf ? 0 : 1)
                .ThenBy(x => x.Row.CreatedOn ?? DateTime.MaxValue)
                .ThenBy(x => x.Row.FileId))
            {
                // The copy rule already proved the caller's Read on the source document (DecideRowAsync), so its name may be shown.
                InvoiceFileSourceEmail? source = null;
                if (row.SourceDocumentId is { } documentId)
                {
                    if (!names.TryGetValue(documentId, out var documentName))
                    {
                        documentName = await service.ReadDocumentNameAsync(documentId, ct);
                        names[documentId] = documentName;
                    }

                    source = new InvoiceFileSourceEmail(documentId, documentName);
                }

                items.Add(new InvoiceFileListItem(
                    row.FileId,
                    row.Name ?? string.Empty,
                    row.Purpose == StoredFilePurpose.InvoicePdf ? "InvoicePdf" : "Supporting",
                    row.SizeBytes,
                    row.ContentType,
                    row.CreatedOn is { } created ? DateTime.SpecifyKind(created, DateTimeKind.Utc) : null,
                    scanState,
                    source));
            }

            return TypedResults.Ok(items);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Any read fault (row query, rights, storage, document name): no partial list, a 503 the client can retry.
            logger.LogError(ex, "Invoice {InvoiceId}: listing its files faulted (503)", invoiceId);
            return StoredFileAccessFilter.Unavailable(httpContext);
        }
    }

    private static async Task<IResult> GetContent(
        Guid fileId, HttpContext httpContext, StoredFileService service, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        var logger = loggerFactory.CreateLogger(typeof(StoredFileEndpoints).FullName!);

        // The filter stores what it decided to serve; without it (a mapping error) nothing is served.
        if (!httpContext.Items.TryGetValue(StoredFileAccessFilter.ServableKey, out var item)
            || item is not StoredFileServable file || file.FileId != fileId)
        {
            logger.LogError("Stored file {FileId}: the handler ran without the access filter's decision; refusing", fileId);
            return ProblemDetailsHelper.UniformRecordNotFound(httpContext);
        }

        var servedType = SafeContentType(file.ContentType);
        return await StreamServableAsync(httpContext, file, service, logger, servedType, downloadName: null, ct);
    }

    /// <summary>
    /// Opens a file the download rule decided to serve (pinned to the ETag it judged), writes the ONE audit event and streams it with the
    /// hardening headers (<c>nosniff</c>, <c>no-store</c>, sandbox CSP). Shared by this route and the AP export batch download
    /// (<c>ApExportEndpoints</c>, ebilling-r1 task 151a), so the two cannot differ. With <paramref name="downloadName"/> the response is
    /// an attachment of that name (<c>Content-Disposition</c>) and <paramref name="servedType"/> is sent as given; without it the
    /// allow-list rule applies (<see cref="OctetStream"/> is an attachment). <paramref name="auditCaller"/> names the caller and route the
    /// audit event records; without it, the internal route's systemuser (<see cref="StoredFileServable.CallerSystemUserId"/>). The firm
    /// route (ebilling-r1 task 093) passes its caller and <see cref="StoredFileAudit.RouteFirm"/>.
    /// </summary>
    internal static async Task<IResult> StreamServableAsync(
        HttpContext httpContext, StoredFileServable file, StoredFileService service, ILogger logger, string servedType, string? downloadName,
        CancellationToken ct, (string CallerKind, Guid CallerId, string RouteKind)? auditCaller = null)
    {
        Stream? stream;
        try
        {
            stream = await service.OpenServableAsync(file, ct);
        }
        catch (RequestFailedException ex) when (ex.Status == StatusCodes.Status412PreconditionFailed)
        {
            // Changed since its verdict was read: the new content has none yet.
            return StoredFileAccessFilter.ScanPending(httpContext);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Any other fault (transport, credential, I/O): nothing served, a 503 the client can retry.
            logger.LogError(ex, "Stored file {FileId}: opening the blob faulted (503)", file.FileId);
            return StoredFileAccessFilter.Unavailable(httpContext);
        }

        if (stream is null)
        {
            return ProblemDetailsHelper.UniformRecordNotFound(httpContext);
        }

        // Before the first byte: the one audit event (O-29), ids only.
        var (callerKind, callerId, routeKind) =
            auditCaller ?? (StoredFileAudit.CallerSystemUser, file.CallerSystemUserId, StoredFileAudit.RouteInternal);
        StoredFileAudit.LogDownloaded(logger, file.FileId, file.Parent.Table, file.Parent.Id, callerKind, callerId, routeKind);

        var headers = httpContext.Response.Headers;
        headers[HeaderNames.XContentTypeOptions] = "nosniff";
        headers[HeaderNames.CacheControl] = "no-store";
        headers[HeaderNames.ContentSecurityPolicy] = "sandbox; default-src 'none'";
        if (downloadName is not null)
        {
            return Results.File(stream, servedType, downloadName);
        }

        if (servedType == OctetStream)
        {
            // Not a type a client may render: a download, never inline content.
            headers[HeaderNames.ContentDisposition] = "attachment";
        }

        return Results.Stream(stream, servedType);
    }

    internal const string OctetStream = "application/octet-stream";

    /// <summary>
    /// The media types served as themselves (documents, images, plain text, office and archive files). Anything else — HTML, SVG,
    /// XML, script, a malformed value — is served as <see cref="OctetStream"/> with <c>Content-Disposition: attachment</c>, so a
    /// client that renders the response by its type (a <c>blob:</c> URL in the client's own origin, where this route's CSP does not
    /// apply) never renders active content a firm or user uploaded.
    /// </summary>
    private static readonly HashSet<string> InlineTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/pdf",
        "image/png", "image/jpeg", "image/gif", "image/tiff", "image/bmp", "image/webp",
        "text/plain", "text/csv",
        "application/msword", "application/vnd.ms-excel", "application/vnd.ms-powerpoint", "application/vnd.ms-outlook",
        "application/zip",
    };

    private const string OfficeOpenXmlPrefix = "application/vnd.openxmlformats-officedocument.";

    /// <summary>The row's media type (without parameters other than a charset on text) when allow-listed; otherwise <see cref="OctetStream"/>.</summary>
    internal static string SafeContentType(string? contentType)
    {
        if (!MediaTypeHeaderValue.TryParse(contentType, out var parsed) || !parsed.MediaType.HasValue)
        {
            return OctetStream;
        }

        var mediaType = parsed.MediaType.Value!.ToLowerInvariant();
        if (!InlineTypes.Contains(mediaType) && !mediaType.StartsWith(OfficeOpenXmlPrefix, StringComparison.Ordinal))
        {
            return OctetStream;
        }

        return mediaType.StartsWith("text/", StringComparison.Ordinal) && parsed.Charset.HasValue
            ? $"{mediaType}; charset={parsed.Charset.Value}"
            : mediaType;
    }
}

/// <summary>Adds <see cref="StoredFileAccessFilter"/> to the download route.</summary>
public static class StoredFileAccessFilterExtensions
{
    /// <summary>
    /// Runs the download rule before the handler and marks the route as running step 0 (<see cref="StoredFileAccessFilterAttached"/>,
    /// read by FinanceStepZeroCoverageGuardTests and RouteAuthorizationGuardTests).
    /// </summary>
    public static TBuilder AddStoredFileAccessFilter<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
    {
        builder.WithMetadata(StoredFileAccessFilterAttached.Instance);
        return builder.AddEndpointFilter<TBuilder, StoredFileAccessFilter>();
    }
}

/// <summary>
/// Endpoint metadata: the route runs <see cref="StoredFileAccessFilter"/>, which runs step 0 FIRST (before any record read), so it
/// honours <see cref="FinanceInternalCallersOnly"/> (<see cref="IFinanceStepZeroFilter"/>).
/// </summary>
public sealed class StoredFileAccessFilterAttached : IFinanceStepZeroFilter
{
    public static readonly StoredFileAccessFilterAttached Instance = new();

    private StoredFileAccessFilterAttached()
    {
    }
}

/// <summary>
/// The download's endpoint filter (ADR-008): the whole download rule before the handler (<see cref="DecideAsync"/>), rendered as
/// ProblemDetails (ADR-019). Fails closed: an unexpected fault answers 503 and nothing is served.
/// </summary>
public sealed class StoredFileAccessFilter : IEndpointFilter
{
    /// <summary>The <see cref="HttpContext.Items"/> key of the <see cref="StoredFileServable"/> the handler serves.</summary>
    public static readonly object ServableKey = new();

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var httpContext = context.HttpContext;
        var logger = httpContext.RequestServices.GetService<ILogger<StoredFileAccessFilter>>();

        if (!httpContext.Request.RouteValues.TryGetValue("fileId", out var raw) || !Guid.TryParse(raw?.ToString(), out var fileId))
        {
            return ProblemDetailsHelper.UniformRecordNotFound(httpContext);
        }

        StoredFileDownloadDecision decision;
        try
        {
            decision = await DecideAsync(httpContext, fileId, logger);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !httpContext.RequestAborted.IsCancellationRequested)
        {
            logger?.LogError(ex, "Stored file {FileId}: the access checks faulted; refusing (503)", fileId);
            return Unavailable(httpContext);
        }

        switch (decision.Outcome)
        {
            case StoredFileDownloadOutcome.Serve:
                httpContext.Items[ServableKey] = decision.File;
                return await next(context);
            case StoredFileDownloadOutcome.Forbidden:
                logger?.LogWarning("Stored file {FileId}: refused at step 0 ({Reason})", fileId, decision.ReasonCode);
                return ProblemDetailsHelper.Forbidden(decision.ReasonCode!, traceId: httpContext.TraceIdentifier);
            case StoredFileDownloadOutcome.ScanPending:
                return ScanPending(httpContext);
            case StoredFileDownloadOutcome.Unavailable:
                return Unavailable(httpContext);
            default:
                return ProblemDetailsHelper.UniformRecordNotFound(httpContext);
        }
    }

    /// <summary>
    /// The download rule, in order, before the handler (section 4.3, 5.3; uac-r2 Q5, F1-3, F1-e, F4-2): (1) step 0 → 403 before any
    /// record read; (2) the app-only row read, unknown id → 404, fault → 503; (3) the caller's own Read on the parent, gate variant
    /// (<see cref="CallerRecordAccessProbe.GetCallerRightsForAuthorizationGateAsync"/>: no access, unknown and a fault all answer
    /// <see cref="AccessRights.None"/> on one schedule) → else 404; (4) when the row has a source document, the caller's own Read on it
    /// (the copy rule) → else 404; (5) <see cref="StoredFileService.JudgeServableAsync"/>: Servable, own path, scan verdict.
    /// </summary>
    private static async Task<StoredFileDownloadDecision> DecideAsync(HttpContext httpContext, Guid fileId, ILogger? logger)
    {
        var services = httpContext.RequestServices;
        var ct = httpContext.RequestAborted;

        // (1) step 0, before any record read.
        var stepZero = await FinanceAuthorizationFilter.EvaluateStepZeroAsync(httpContext.User, services, logger, ct);
        if (!stepZero.IsInternal || stepZero.SystemUserId is not { } callerSystemUserId)
        {
            return StoredFileDownloadDecision.Forbidden(stepZero.RefusalReasonCode ?? FinanceAuthorizationFilter.SystemFailureReasonCode);
        }

        // (2) the app-only row read (a fault throws: 503 above).
        var service = services.GetRequiredService<StoredFileService>();
        var row = await service.ReadRowAsync(fileId, ct);
        if (row is null)
        {
            return StoredFileDownloadDecision.NotFound;
        }

        // The CALLER's own Read, never the application's. Resolved as required: StoredFileService (resolved above and
        // as the handler's parameter, which binds before this filter runs) cannot exist without it, so no "not registered" branch
        // could be reached here; a missing registration fails the request before anything is served.
        var rights = new CallerRightsMemo(services.GetRequiredService<CallerRecordAccessProbe>(), TokenHelper.ExtractBearerTokenOrNull(httpContext));
        return await DecideRowAsync(service, row, callerSystemUserId, rights, logger, ct);
    }

    /// <summary>
    /// Steps (2b)-(5) of the download rule for a row already read, in order: a row with no single valid parent is not found; (3) the
    /// caller's own Read on the parent, gate variant (<see cref="CallerRightsMemo"/> asks
    /// <see cref="CallerRecordAccessProbe.GetCallerRightsForAuthorizationGateAsync"/>: no access, unknown and a fault all answer
    /// <see cref="AccessRights.None"/> on one schedule) → else 404; (4) when the row has a source document, the caller's own Read on it
    /// (the copy rule) → else 404; (5) <see cref="StoredFileService.JudgeServableAsync"/>: Servable, own path, scan verdict. The ONE
    /// copy of this rule: the content route runs it for one file and <c>GET /api/finance/invoices/{invoiceId}/files</c> (ebilling-r1
    /// task 151e) for each file of an invoice, so the list shows exactly what Open would serve (Serve) or serve after its scan
    /// (ScanPending). A fault throws.
    /// </summary>
    internal static async Task<StoredFileDownloadDecision> DecideRowAsync(
        StoredFileService service, StoredFileRow row, Guid callerSystemUserId, CallerRightsMemo rights, ILogger? logger, CancellationToken ct)
    {
        if (row.Parent is not { } parent)
        {
            return StoredFileDownloadDecision.NotFound;
        }

        // A rules release bundle or a rules simulation report is not a finance file: this eBilling route never serves it, whoever
        // holds Read on its rule set or simulation row (spaarke-rules-engine-r1 task 210, ebilling-r1 review; the same refusal as the
        // onboarding report). A rules file is read only by the rules module's own routes (the release import and the simulation
        // report routes), behind the Docketing administrator capability; none is built yet and none is served from here. Checked before the caller's Read probe so no rights call reaches a rules table (ebilling-r1 review).
        if (row.Purpose is StoredFilePurpose.RulesReleaseBundle or StoredFilePurpose.RulesSimulationReport)
        {
            return StoredFileDownloadDecision.NotFound;
        }

        // (3) and (4): the CALLER's own Read, never the application's.
        var parentRights = await rights.GetAsync(parent.EntitySet, parent.Id, ct);
        if (!parentRights.HasFlag(AccessRights.Read))
        {
            return StoredFileDownloadDecision.NotFound;
        }

        // An onboarding report (an import batch's validation report) is not a finance file: this eBilling route never serves it, whoever
        // holds Read on the batch (spaarke-data-onboarding-r1 task 036c, agreed with ebilling-r1). A report download, if one is built,
        // is its own onboarding route behind the approver capability.
        if (row.Purpose == StoredFilePurpose.ImportReport)
        {
            return StoredFileDownloadDecision.NotFound;
        }

        // A copy whose source is a communication but no document has no source this rule can check (design v5.5 retired that
        // shape): refused, never served on the parent's Read alone.
        if (row.SourceCommunicationId is not null && row.SourceDocumentId is null)
        {
            logger?.LogWarning("Stored file {FileId}: a source communication without a source document; refusing (copy rule)", row.FileId);
            return StoredFileDownloadDecision.NotFound;
        }

        if (row.SourceDocumentId is { } sourceDocument)
        {
            var sourceRights = await rights.GetAsync(StoredFileSchema.DocumentEntitySet, sourceDocument, ct);
            if (!sourceRights.HasFlag(AccessRights.Read))
            {
                return StoredFileDownloadDecision.NotFound;
            }
        }

        // (5) Servable, own path, scan verdict.
        return await service.JudgeServableAsync(row, callerSystemUserId, ct);
    }

    /// <summary>409 <c>file_scan_pending</c>.</summary>
    internal static IResult ScanPending(HttpContext httpContext) =>
        Results.Problem(
            title: "File not yet available",
            detail: "The file is waiting for its malware scan. Try again in a few minutes.",
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?>
            {
                ["errorCode"] = StoredFileEndpoints.ScanPendingErrorCode,
                ["correlationId"] = httpContext.TraceIdentifier,
            });

    /// <summary>503 <c>file_store_unavailable</c>.</summary>
    internal static IResult Unavailable(HttpContext httpContext) =>
        Results.Problem(
            title: "File store unavailable",
            detail: "The file could not be read right now. Try again later.",
            statusCode: StatusCodes.Status503ServiceUnavailable,
            extensions: new Dictionary<string, object?>
            {
                ["errorCode"] = StoredFileEndpoints.StoreUnavailableErrorCode,
                ["correlationId"] = httpContext.TraceIdentifier,
            });
}

/// <summary>
/// The caller's own rights on records, asked through the timing-equalized gate variant ONLY and at most once per record for one
/// request (a list of one invoice's files asks the invoice and the source email once, not once per file).
/// </summary>
internal sealed class CallerRightsMemo(CallerRecordAccessProbe probe, string? callerToken)
{
    private readonly Dictionary<(string Set, Guid Id), AccessRights> _asked = new();

    /// <summary>Records an answer already obtained (a list's one prefetch of the invoice and its source documents), so <see cref="GetAsync"/> does not ask again.</summary>
    public void Seed(string entitySet, Guid recordId, AccessRights rights) => _asked[(entitySet, recordId)] = rights;

    public async Task<AccessRights> GetAsync(string entitySet, Guid recordId, CancellationToken ct)
    {
        if (!_asked.TryGetValue((entitySet, recordId), out var rights))
        {
            rights = await probe.GetCallerRightsForAuthorizationGateAsync(callerToken, entitySet, recordId, ct);
            _asked[(entitySet, recordId)] = rights;
        }

        return rights;
    }
}
