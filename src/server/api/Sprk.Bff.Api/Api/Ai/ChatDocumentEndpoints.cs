using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.EventRules;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Sprk.Bff.Api.Services.Ai.Telemetry;

namespace Sprk.Bff.Api.Api.Ai;

/// <summary>
/// Document upload endpoints for SprkChat sessions.
///
/// Provides the <c>POST /api/ai/chat/sessions/{sessionId}/documents</c> endpoint
/// that accepts user-uploaded documents (PDF, DOCX, TXT, MD), extracts text via
/// Document Intelligence or native parsing, and stores extracted content in
/// session-scoped Redis for injection into conversation context.
///
/// Follows ADR-001 (Minimal API), ADR-008 (endpoint filters), ADR-009 (Redis),
/// ADR-015 (no document content logging), and ADR-016 (rate limiting).
/// </summary>
public static class ChatDocumentEndpoints
{
    /// <summary>
    /// Maximum upload file size: 50 MB. Also the most the intake submit of a stored document reads (<c>IntakeDocumentSubmit</c>).
    /// </summary>
    internal const long MaxFileSizeBytes = 50L * 1024 * 1024;

    /// <summary>
    /// Session-scoped document storage TTL: 4 hours.
    /// Matches session lifetime per NFR-06. Redis key auto-expires when session ends.
    /// </summary>
    private static readonly TimeSpan UploadDocumentTtl = TimeSpan.FromHours(4);

    /// <summary>
    /// Document Intelligence processing timeout: 30 seconds.
    /// Graceful 504 returned if exceeded. NFR-02 target is 15s for docs under 50 pages.
    /// </summary>
    private const int ProcessingTimeoutSeconds = 30;

    /// <summary>A longer <c>sourceDocumentId</c> form field is ignored.</summary>
    private const int MaxSourceDocumentIdLength = 256;

    /// <summary>
    /// Allowed file extensions for upload.
    /// </summary>
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".docx", ".txt", ".md"
    };

    /// <summary>
    /// Allowed MIME types for upload validation.
    /// </summary>
    private static readonly Dictionary<string, string[]> AllowedMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = ["application/pdf"],
        [".docx"] = ["application/vnd.openxmlformats-officedocument.wordprocessingml.document"],
        [".txt"] = ["text/plain"],
        [".md"] = ["text/plain", "text/markdown"]
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    // ITenantCache resources (FR-05 redis remediation r1). Final on-wire keys:
    //   spaarke:tenant:{tenantId}:doc-upload-text:{sessionId}:{documentId}:v1
    //   spaarke:tenant:{tenantId}:doc-upload-binary:{sessionId}:{documentId}:v1
    //   spaarke:tenant:{tenantId}:doc-upload-meta:{sessionId}:{documentId}:v1
    //   spaarke:tenant:{tenantId}:doc-upload-persist:{sessionId}:{documentId}:v1
    //
    // spaarkeai-compose-r8 FR-B06 (task 063): the literals now live in SessionUploadCacheKeys, which
    // SessionFileEraser also reads. An eraser composing a key one character different from the
    // writer's removes nothing and reports success — a silent miss with no exception and no log line.
    // One definition removes that failure mode by construction.
    private const string DocTextResource = SessionUploadCacheKeys.TextResource;
    private const string DocBinaryResource = SessionUploadCacheKeys.BinaryResource;
    private const string DocMetaResource = SessionUploadCacheKeys.MetaResource;
    private const string DocPersistResource = SessionUploadCacheKeys.PersistResource;
    private const int CacheVersion = SessionUploadCacheKeys.Version;

    /// <summary>
    /// ADR-019 stable errorCode for "the durable byte copy could not be written" (compose-r8 FR-B01).
    /// Distinguishes this 500 from every other 500 on the upload routes — a client seeing this knows the
    /// file was NOT stored and a retry is meaningful, and an operator knows to check
    /// <c>SessionFileStore:BlobEndpoint</c> + the container-scoped Storage Blob Data Contributor assignment on
    /// <c>SessionFileStore:ContainerName</c>.
    /// </summary>
    private const string DurableStoreFailedErrorCode = "session.durable-store-failed";

    /// <summary>
    /// ADR-019 stable errorCode for "the file was read, but could not be added to the conversation". A retry is
    /// meaningful; the answer never reports such a file as added.
    /// </summary>
    private const string FileNotAddedErrorCode = "session.file-not-added";

    private static IResult FileNotAdded(HttpContext httpContext) => Results.Problem(
        statusCode: 500,
        title: "Internal Server Error",
        detail: "The file could not be added to the conversation. Please try again.",
        extensions: new Dictionary<string, object?>
        {
            ["errorCode"] = FileNotAddedErrorCode,
            ["correlationId"] = httpContext.TraceIdentifier
        });

    /// <summary>
    /// The single content-type resolver for a session upload (compose-r8 task 060). Used by the
    /// upload-started telemetry event, the durable blob's <c>Content-Type</c>, and the
    /// <see cref="ChatSessionFile"/> manifest entry — so those three can never disagree about what a
    /// file is. Falls back to the client-declared type, then to <c>application/octet-stream</c>.
    /// </summary>
    private static string ResolveContentType(string extension, IFormFile file) => extension switch
    {
        ".pdf" => "application/pdf",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".txt" => "text/plain",
        ".md" => "text/markdown",
        _ => file.ContentType ?? "application/octet-stream"
    };

    // TenantCameFromSpoofableHeader (task 060) and its two warning call sites were REMOVED by task
    // 059. It reported "this durable write's tenant came from the header, not a claim" — a signal
    // task 060 added because removing the fallback was out of its scope. Task 059 removed the
    // fallback, so the condition it tested (no tenant claim in either form) now returns 400 at the
    // top of both handlers and the warning could never fire again. Its own remark named
    // SummarizeSessionEndpoint.cs:215-216 as "the shape to converge on"; that shape is now
    // Infrastructure/Authentication/TenantResolution, and every endpoint uses it.

    /// <summary>The 400 of a file that would exceed <see cref="ChatSession.MaxUploadedFiles"/> (ADR-019 stable errorCode).</summary>
    private static IResult TooManyFiles(int fileCount) => Results.Problem(
        statusCode: 400,
        title: "Bad Request",
        detail: $"This chat session already has {fileCount} uploaded files. The per-session cap is {ChatSession.MaxUploadedFiles}.",
        extensions: new Dictionary<string, object?> { ["errorCode"] = "summarize.too-many-files" });

    private static string DocCacheId(string sessionId, string documentId)
        => SessionUploadCacheKeys.CacheId(sessionId, documentId);

    /// <summary>The entry of this stored document that holds this text.</summary>
    private static ChatSessionFile? FindSameContent(
        IEnumerable<ChatSessionFile>? files, string sourceDocumentId, string contentHash)
        => files?.FirstOrDefault(f => f.SourceDocumentId == sourceDocumentId && f.ContentHash == contentHash);

    /// <summary>
    /// Removes the search chunks of a file the session does not list, so a search in the conversation does not find them.
    /// Only the chunks: <see cref="ChatSessionManager.EraseRefusedUploadAsync"/> removes the other copies of a refused file.
    /// Best effort and not tied to the request: a removal that fails is logged and does not change the answer.
    /// </summary>
    private static async Task RemoveUnlistedSearchChunksAsync(
        string tenantId, string sessionId, string fileId, int justWrittenChunkCount, RagIndexingPipeline ragIndexingPipeline, ILogger logger)
    {
        try
        {
            await ragIndexingPipeline.DeleteSessionFileChunksAsync(
                fileId, tenantId, sessionId, CancellationToken.None, justWrittenChunkCount);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Search chunks of an unlisted session file not removed: SessionId={SessionId}, FileId={FileId}, Fault={Fault}",
                sessionId, fileId, ex.GetType().Name);
        }
    }

    /// <summary>
    /// Registers chat document upload endpoints on the provided route builder.
    /// Called from <see cref="Infrastructure.DI.EndpointMappingExtensions"/>.
    /// </summary>
    public static IEndpointRouteBuilder MapChatDocumentEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/ai/chat")
            .RequireAuthorization()
            .WithTags("AI Chat Documents");

        // POST /api/ai/chat/sessions/{sessionId}/documents — upload a document
        group.MapPost("/sessions/{sessionId}/documents", UploadDocumentAsync)
            .AddSessionOwnershipFilter()
            .AddAiAuthorizationFilter()
            .RequireRateLimiting("ai-upload")
            .DisableAntiforgery()
            .WithName("UploadChatDocument")
            .WithSummary("Upload a document for chat context injection")
            .WithDescription(
                "Accepts a PDF, DOCX, TXT, or MD file (max 50 MB), extracts text via Document Intelligence, " +
                "stores extracted content in session-scoped Redis, and returns document metadata. " +
                "The document content becomes available for AI reasoning within the chat session.")
            .Accepts<IFormFile>("multipart/form-data")
            .Produces<DocumentUploadResponse>(202)
            .ProducesProblem(400)
            .ProducesProblem(401)
            .ProducesProblem(403)
            .ProducesProblem(413)
            .ProducesProblem(422)
            .ProducesProblem(429)
            .ProducesProblem(500)
            .ProducesProblem(504);

        // POST /api/ai/chat/sessions/{sessionId}/documents/{documentId}/persist — save to SPE container
        group.MapPost("/sessions/{sessionId}/documents/{documentId}/persist", PersistDocumentAsync)
            .AddSessionOwnershipFilter()
            .AddAiAuthorizationFilter()
            .RequireRateLimiting("ai-persist")
            .WithName("PersistChatDocument")
            .WithSummary("Save an uploaded document to the matter's SPE container")
            .WithDescription(
                "Persists a previously-uploaded chat document to the entity's SharePoint Embedded container. " +
                "The document remains available in session-scoped Redis for AI context. " +
                "Idempotent: calling again with the same documentId returns the existing SPE file metadata.")
            .Produces<SpeFilePersistResponse>(201)
            .Produces<SpeFilePersistResponse>(200)
            .ProducesProblem(400)
            .ProducesProblem(401)
            .ProducesProblem(403)
            .ProducesProblem(404)
            .ProducesProblem(422)
            .ProducesProblem(429)
            .ProducesProblem(500);

        // GET /api/ai/chat/sessions/{sessionId}/documents/{documentId}/content — return the
        // session document's ORIGINAL binary (spaarkeai-assistant-enhancements-r1 UAT W-2/W-5:
        // the create-flow "file leg"). A chat upload's binary is cached in session-scoped Redis
        // (DocBinaryResource, 4h TTL — same source PersistDocumentAsync uploads to SPE). The
        // launched Create-Matter wizard fetches it here, wraps it as a browser File, and runs it
        // through its EXISTING upload+link+index pipeline so the drafted-from file lands in the
        // NEW matter's SPE container + an sprk_document links it — no new create-write path.
        group.MapGet("/sessions/{sessionId}/documents/{documentId}/content", GetDocumentContentAsync)
            .AddSessionOwnershipFilter()
            .AddAiAuthorizationFilter()
            .RequireRateLimiting("ai-context")
            .WithName("GetChatDocumentContent")
            .WithSummary("Download a session document's original binary (create-flow file hand-off)")
            .WithDescription(
                "Returns the original uploaded binary for a chat session document from session-scoped Redis " +
                "(the same cached bytes PersistDocumentAsync saves to SPE). Used by the Assistant create-flow " +
                "hand-off so a launched wizard can attach the drafted-from file to the new record. 404 when the " +
                "binary has expired (4h TTL) or the document/session is unknown.")
            .Produces(StatusCodes.Status200OK, contentType: "application/octet-stream")
            .ProducesProblem(401)
            .ProducesProblem(403)
            .ProducesProblem(404);

        // POST /api/ai/chat/sessions/{sessionId}/documents/from-document — ingest an EXISTING
        // sprk_document (an archived email .eml, sprk_isemailarchive=true) as a session document
        // (email-communication-intelligence-r2 task 064 E1c). Resolves the doc → SPE pointers
        // (IDocumentDataverseService.GetDocumentAsync), downloads the raw .eml via the SpeFileStore
        // facade (app-only, ADR-007 — the endpoint has HttpContext, unlike OBO-less chat tool
        // handlers), writes the bytes to the SAME session document store the multipart upload writes,
        // and returns {sessionId, fileId, fileName}. A launched Create*Wizard's AI-prepopulate file
        // leg then fetches it via GET .../content and extracts the email natively (raw .eml hand-off —
        // no server-side text materialization; the wizard's pre-fill extractor supports .eml). This is
        // NOT the multipart upload path (which takes raw bytes + rejects .eml) — it is a by-reference
        // ingest of an already-archived document. Placement: Documents/Chat domain, reuses existing
        // Dataverse + SPE facades, no AI-internal injection (§10 / ADR-013).
        group.MapPost("/sessions/{sessionId}/documents/from-document", IngestArchiveDocumentAsync)
            .AddSessionOwnershipFilter()
            .AddAiAuthorizationFilter()
            .RequireRateLimiting("ai-upload")
            .WithName("IngestChatDocumentFromArchive")
            .WithSummary("Ingest an archived email (.eml) sprk_document as a session document")
            .WithDescription(
                "Takes a sprk_document id (an archived email, sprk_isemailarchive=true), resolves its SPE " +
                "pointers, downloads the .eml, writes it into session-scoped storage, and returns " +
                "{sessionId, fileId, fileName} so a launched wizard can pre-seed its AI-prepopulate step " +
                "from the reconciled email (parity with the Assistant's current-file hand-off).")
            .Accepts<IngestArchiveRequest>("application/json")
            .Produces<IngestArchiveResponse>(200)
            .ProducesProblem(400)
            .ProducesProblem(401)
            .ProducesProblem(403)
            .ProducesProblem(404)
            .ProducesProblem(413)
            .ProducesProblem(422)
            .ProducesProblem(429)
            .ProducesProblem(500);

        // POST /api/ai/chat/sessions/{sessionId}/events/document-uploaded — the Event entry
        // path emission point (FR-P1-03, ai-architecture-redesign-r1 task 022). The client
        // signals batch completion here (per-file 202s above can't see batch boundaries or
        // typed-command context); the SERVER owns every routing + bounds decision.
        group.MapPost("/sessions/{sessionId}/events/document-uploaded", FireDocumentUploadedEventAsync)
            .AddSessionOwnershipFilter()
            .AddAiAuthorizationFilter()
            .RequireRateLimiting("ai-context")
            .WithName("FireDocumentUploadedEvent")
            .WithSummary("Fire the document_uploaded event rule for a completed upload batch (Event path, FR-P1-03)")
            .WithDescription(
                "Resolves the document_uploaded event rule from sprk_playbookconsumer.sprk_oneventbindings " +
                "(classify(1) → summarize(2)) and streams ChatSseEvent SSE items: event_classification, " +
                "event_output / event_confirmation (M4 policy), chips, done — or a graceful event_notice when a " +
                "FR-P1-03 bound (daily cap, opt-out, explicit-command supersede) or the empty-attachments " +
                "precondition denies the run. Every output is ledger-written before it renders (ADR-040).")
            .Produces(StatusCodes.Status200OK, contentType: "text/event-stream")
            .ProducesProblem(400)
            .ProducesProblem(401)
            .ProducesProblem(403)
            .ProducesProblem(404)
            .ProducesProblem(429)
            .ProducesProblem(500)
            .ProducesProblem(503);

        // GET/PUT /api/ai/chat/event-rules/opt-out — the per-user Event-path opt-out
        // (FR-P1-03 bound b). Preference routes: token auth only (no AI resource filter);
        // backed by IEventPathUserState (unconditionally registered — no AI dependency).
        group.MapGet("/event-rules/opt-out", GetEventRulesOptOutAsync)
            .WithName("GetEventRulesOptOut")
            .WithSummary("Read the caller's Event-path auto-analysis opt-out state")
            .Produces<EventRulesOptOutResponse>(200)
            .ProducesProblem(401);
        group.MapPut("/event-rules/opt-out", SetEventRulesOptOutAsync)
            .WithName("SetEventRulesOptOut")
            .WithSummary("Set the caller's Event-path auto-analysis opt-out state")
            .Produces<EventRulesOptOutResponse>(200)
            .ProducesProblem(400)
            .ProducesProblem(401);

        return app;
    }

    /// <summary>
    /// Handles document upload: validates, extracts text, stores in Redis, returns metadata.
    ///
    /// Pipeline:
    /// 1. Read multipart form data
    /// 2. Validate file type and size
    /// 3. Extract text via <see cref="ITextExtractor"/>
    /// 4. Store extracted text in Redis with session-scoped TTL
    /// 5. Return 202 Accepted with document metadata
    ///
    /// ADR-015: MUST NOT log extracted document text content.
    /// </summary>
    private static async Task<IResult> UploadDocumentAsync(
        string sessionId,
        HttpContext httpContext,
        ITextExtractor textExtractor,
        ITenantCache cache,
        ChatSessionManager sessionManager,
        IContextEventEmitter contextEventEmitter,
        SessionFileBlobStore durableFileStore,
        SessionFileTextCheck textCheck,
        ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("Sprk.Bff.Api.Api.Ai.ChatDocumentEndpoints");

        // chat-routing-redesign-r1 task 074 — total-pipeline stopwatch for context.upload_completed.
        // Started AFTER validation passes (after tenantId + session checks) so durationMs reflects
        // actual pipeline work, not request entry. ADR-015 binding: numeric metric only.
        var pipelineStopwatch = Stopwatch.StartNew();
        var sessionGuidForEmit = Guid.TryParse(sessionId, out var parsedSessionGuid) ? parsedSessionGuid : (Guid?)null;

        // 1. Extract tenant ID from JWT claims (ADR-014: tenant-scoped keys).
        // Microsoft.Identity.Web's JwtBearer middleware may rename `tid` to the schema URL
        // form depending on Microsoft.IdentityModel.Tokens.DefaultInboundClaimTypeMap state.
        // Check both forms to match the pattern used by ChatEndpoints.cs and
        // SummarizeSessionEndpoint.cs (R5), which is now the shape every endpoint shares.
        var tenantId = TenantResolution.ResolveTenantId(httpContext.User);

        if (string.IsNullOrEmpty(tenantId))
        {
            return Results.Problem(
                statusCode: 401,
                title: "Unauthorized",
                detail: "Tenant identity not found in token claims");
        }

        // 2. Verify session exists
        var startedAt = DateTimeOffset.UtcNow;
        var session = await sessionManager.GetSessionAsync(tenantId, sessionId, httpContext.RequestAborted);
        if (session == null)
        {
            return Results.Problem(
                statusCode: 404,
                title: "Not Found",
                detail: $"Chat session '{sessionId}' not found or has expired");
        }

        // 2a. R5 task 032 — defense-in-depth NFR-02 per-session cap (20 files).
        // Frontend enforces too (chat composer + slash command); this mirrors
        // SummarizeSessionEndpoint's pattern (ADR-019: stable errorCode `summarize.too-many-files`).
        // Reject BEFORE extracting text or writing any Redis state so the session manifest is NOT
        // mutated when the 21st upload arrives. At the cap, only an upload of a stored document that
        // already has an entry goes on, so the form is read only when some entry names one.
        var existingFileCount = session.UploadedFiles?.Count ?? 0;
        var atCap = existingFileCount >= ChatSession.MaxUploadedFiles;

        IResult RefuseAtCap()
        {
            logger.LogWarning(
                "Document upload rejected: session {SessionId} already has {ExistingFileCount} files (cap={MaxFiles}) — NFR-02 defense-in-depth",
                sessionId, existingFileCount, ChatSession.MaxUploadedFiles);

            return TooManyFiles(existingFileCount);
        }

        if (atCap && (!httpContext.Request.HasFormContentType || session.UploadedFiles!.All(f => f.SourceDocumentId is null)))
        {
            return RefuseAtCap();
        }

        // 3. Read multipart form data
        if (!httpContext.Request.HasFormContentType)
        {
            return Results.Problem(
                statusCode: 400,
                title: "Bad Request",
                detail: "Request must be multipart/form-data with a 'file' field");
        }

        // A malformed multipart body (e.g. a section without Content-Disposition) is a CLIENT error: answer 400
        // instead of letting the parser's exception surface as a 500. Logged by type + trace id only — the
        // parser's message can echo request content. Cancellation is deliberately not caught here.
        IFormCollection form;
        try
        {
            form = await httpContext.Request.ReadFormAsync(httpContext.RequestAborted);
        }
        catch (Exception ex) when (ex is System.IO.InvalidDataException or BadHttpRequestException)
        {
            logger.LogWarning(
                "Document upload rejected: malformed multipart body ({ExceptionType}) for session {SessionId}, TraceId={TraceId}",
                ex.GetType().Name, sessionId, httpContext.TraceIdentifier);

            return Results.Problem(
                statusCode: 400,
                title: "Bad Request",
                detail: "Request body is not valid multipart/form-data.");
        }
        catch (System.IO.IOException ex) when (!httpContext.RequestAborted.IsCancellationRequested
            && ex is not Microsoft.AspNetCore.Connections.ConnectionResetException)
        {
            // ISS-049 (the ISS-043 handling): a truncated multipart body (no closing boundary, cut part headers) or a body that is not
            // multipart under a multipart content type ends the parser's stream early with an IOException. An IOException of a request the
            // client abandoned (the token is cancelled) or of a reset connection passes through like the cancellation it is. The same type is
            // a server-side temp-disk fault when the parser buffers a large file part, so the 400 is logged at Warning with the exception
            // type and HResult only (never the message, which can echo request content, nor the file name).
            logger.LogWarning(
                "Document upload rejected: a multipart request body could not be read ({ExceptionType}, HResult 0x{HResult:X8}); answered 400. SessionId={SessionId}, TraceId={TraceId}",
                ex.GetType().Name, ex.HResult, sessionId, httpContext.TraceIdentifier);

            return Results.Problem(
                statusCode: 400,
                title: "Bad Request",
                detail: "Request body is not valid multipart/form-data.");
        }
        catch (System.IO.IOException ex) when (httpContext.RequestAborted.IsCancellationRequested
            || ex is Microsoft.AspNetCore.Connections.ConnectionResetException)
        {
            // ISS-049 fix round 1 (F1): the client abandoned the upload or reset the connection. Not a malformed body (no 400) and not a fault: it
            // must not escape to the global handler (500, logged at Error). 499 (client closed request), logged at Debug with type and HResult only.
            logger.LogDebug(
                "Document upload abandoned by the client ({ExceptionType}, HResult 0x{HResult:X8}); answered 499. SessionId={SessionId}, TraceId={TraceId}",
                ex.GetType().Name, ex.HResult, sessionId, httpContext.TraceIdentifier);

            return Results.StatusCode(499);
        }

        // Browser input: it only chooses among the entries of this session. Blank or over-long is treated as absent.
        var sourceDocumentId = form["sourceDocumentId"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(sourceDocumentId) || sourceDocumentId.Length > MaxSourceDocumentIdLength)
        {
            sourceDocumentId = null;
        }

        if (atCap && (sourceDocumentId is null || !session.UploadedFiles!.Any(f => f.SourceDocumentId == sourceDocumentId)))
        {
            return RefuseAtCap();
        }

        var file = form.Files.GetFile("file");

        if (file == null || file.Length == 0)
        {
            return Results.Problem(
                statusCode: 400,
                title: "Bad Request",
                detail: "No file provided. Include a 'file' field in the multipart form data.");
        }

        // 4. Determine filename (prefer form field, fall back to upload filename)
        var filename = form["filename"].FirstOrDefault()
            ?? file.FileName
            ?? "document";

        // 5. Validate file size (50 MB max)
        if (file.Length > MaxFileSizeBytes)
        {
            var sizeMb = file.Length / (1024.0 * 1024.0);
            logger.LogWarning(
                "Document upload rejected: file {Filename} exceeds size limit ({SizeMB:F1} MB > 50 MB) for session {SessionId}",
                filename, sizeMb, sessionId);

            return Results.Problem(
                statusCode: 413,
                title: "Request Entity Too Large",
                detail: $"File size ({sizeMb:F1} MB) exceeds the 50 MB limit");
        }

        // 6. Validate file extension
        var extension = Path.GetExtension(filename)?.ToLowerInvariant() ?? string.Empty;
        if (!AllowedExtensions.Contains(extension))
        {
            logger.LogWarning(
                "Document upload rejected: unsupported file type '{Extension}' for session {SessionId}",
                extension, sessionId);

            return Results.Problem(
                statusCode: 422,
                title: "Unprocessable Entity",
                detail: $"File type '{extension}' is not supported. Allowed types: PDF, DOCX, TXT, MD.");
        }

        // 7. Generate document ID
        var documentId = Guid.NewGuid().ToString("N");

        // chat-routing-redesign-r1 task 074 — emit context.upload_started.
        // ADR-015 Tier 1 SAFE: deterministic IDs + contentType + numeric size only.
        //
        // ONE resolver for the whole handler (compose-r8 task 060): this value, the durable blob's
        // Content-Type at step 9c, and the ChatSessionFile manifest entry at step 10a are the SAME
        // string by construction. There used to be two identical copies of this switch ~140 lines
        // apart, which is a drift waiting to happen — the telemetry, the stored blob and the manifest
        // must not be able to disagree about what a file is.
        var sessionFileContentType = ResolveContentType(extension, file);

        void ReportStarted()
        {
            logger.LogInformation(
                "Processing document upload: DocumentId={DocumentId}, Filename={Filename}, " +
                "Size={SizeBytes} bytes, Extension={Extension}, SessionId={SessionId}",
                documentId, filename, file.Length, extension, sessionId);

            contextEventEmitter.UploadStarted(
                sessionId: sessionGuidForEmit,
                fileId: documentId,
                contentType: sessionFileContentType,
                fileSizeBytes: file.Length,
                tenantId: tenantId);
        }

        // An upload of a stored document may keep the id of an entry with the same text, which is known only once the
        // text is extracted: only then is the start reported after extraction, with the id the upload goes on with.
        var mayKeepAnId = sourceDocumentId is not null
            && session.UploadedFiles?.Any(f => f.SourceDocumentId == sourceDocumentId && f.ContentHash is not null) == true;
        if (!mayKeepAnId)
        {
            ReportStarted();
        }

        // 8. Read original binary into memory for both extraction and optional SPE persistence (R2-014)
        byte[] originalBinary;
        using (var memoryStream = new MemoryStream())
        {
            await using var rawStream = file.OpenReadStream();
            await rawStream.CopyToAsync(memoryStream, httpContext.RequestAborted);
            originalBinary = memoryStream.ToArray();
        }

        // 8a. Extract text via Document Intelligence / native parser
        TextExtractionResult extractionResult;
        try
        {
            using var timeoutCts = new CancellationTokenSource(
                TimeSpan.FromSeconds(ProcessingTimeoutSeconds));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                httpContext.RequestAborted, timeoutCts.Token);

            using var extractionStream = new MemoryStream(originalBinary);
            extractionResult = await textExtractor.ExtractAsync(
                extractionStream, filename, linkedCts.Token);
        }
        catch (FeatureDisabledException ex)
        {
            // Task 011 Phase 1b Tier 2 (D-09 §2 L4): NullTextExtractor surfaced.
            logger.LogDebug(
                "Document upload text extraction called while AI feature disabled. ErrorCode={ErrorCode}, DocumentId={DocumentId}",
                ex.ErrorCode, documentId);
            return ex.AsFeatureDisabled503();
        }
        catch (OperationCanceledException) when (!httpContext.RequestAborted.IsCancellationRequested)
        {
            logger.LogWarning(
                "Document Intelligence timed out after {TimeoutSeconds}s for DocumentId={DocumentId}, Filename={Filename}",
                ProcessingTimeoutSeconds, documentId, filename);

            return Results.Problem(
                statusCode: 504,
                title: "Gateway Timeout",
                detail: $"Document processing timed out after {ProcessingTimeoutSeconds} seconds. " +
                        "The document may be too large or complex. Please try a smaller file.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Text extraction failed for DocumentId={DocumentId}, Filename={Filename}",
                documentId, filename);

            return Results.Problem(
                statusCode: 500,
                title: "Internal Server Error",
                detail: "An error occurred while extracting text from the document");
        }

        if (!extractionResult.Success || string.IsNullOrWhiteSpace(extractionResult.Text))
        {
            logger.LogWarning(
                "Text extraction returned no content for DocumentId={DocumentId}, Filename={Filename}, " +
                "Error={Error}",
                documentId, filename, extractionResult.ErrorMessage);

            return Results.Problem(
                statusCode: 422,
                title: "Unprocessable Entity",
                detail: extractionResult.ErrorMessage
                    ?? "No text could be extracted from the uploaded document");
        }

        // 8b. A stored document that is in the session with the same text keeps that entry's id. Everything below is
        // written again under it, since caches, durable copy and search chunks expire. Settled before the first write.
        var contentHash = SessionFileTextCheck.HashOf(extractionResult.Text);
        var repeated = sourceDocumentId is null ? null : FindSameContent(session.UploadedFiles, sourceDocumentId, contentHash);
        if (mayKeepAnId)
        {
            documentId = repeated?.FileId ?? documentId;
            ReportStarted();
        }

        // 8c. The text is checked before it goes to any store. The same text that was checked before keeps its result. A
        // text that is refused or could not be checked in full is stored nowhere; the file is, so the person can open it.
        var textResult = repeated?.TextCheck is { } known && known.TextHash == contentHash
            ? known
            : await textCheck.CheckTextAsync(extractionResult.Text, httpContext.RequestAborted);
        var isLeftOut = textResult is { State: not SessionFileCheckState.Passed };

        // 9. Store extracted text in Redis with session-scoped TTL (ADR-009, NFR-06 + FR-05)
        // ADR-015: Do NOT log extracted text content — only metadata
        var docCacheId = DocCacheId(sessionId, documentId);
        var tokenEstimate = extractionResult.EstimatedTokenCount;
        var wasTruncated = tokenEstimate > DocumentContextService.MaxTokenBudget;

        try
        {
            if (!isLeftOut)
            {
                await cache.SetAsync(
                    tenantId, DocTextResource, docCacheId, CacheVersion,
                    extractionResult.Text, UploadDocumentTtl, ct: httpContext.RequestAborted);

                logger.LogInformation(
                    "Stored uploaded document in Redis: CacheId={CacheId}, TokenEstimate={TokenEstimate}, " +
                    "CharCount={CharCount}, TTL={TtlHours}h",
                    docCacheId, tokenEstimate, extractionResult.Text.Length, UploadDocumentTtl.TotalHours);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Failed to store uploaded document in Redis: CacheId={CacheId}, DocumentId={DocumentId}",
                docCacheId, documentId);

            if (repeated is null)
            {
                await sessionManager.EraseRefusedUploadAsync(tenantId, sessionId, documentId);
            }

            return Results.Problem(
                statusCode: 500,
                title: "Internal Server Error",
                detail: "Failed to store document content. Please try again.");
        }

        // 9b. Store original binary in Redis for optional SPE persistence (R2-014)
        // ADR-015: Do NOT log binary content — only metadata
        try
        {
            await cache.SetAsync(
                tenantId, DocBinaryResource, docCacheId, CacheVersion,
                originalBinary, UploadDocumentTtl, ct: httpContext.RequestAborted);

            logger.LogInformation(
                "Stored original binary in Redis: CacheId={CacheId}, SizeBytes={SizeBytes}, TTL={TtlHours}h",
                docCacheId, originalBinary.Length, UploadDocumentTtl.TotalHours);
        }
        catch (Exception ex)
        {
            // Non-fatal: binary cache miss means SPE persist won't work, but AI context is still available
            logger.LogWarning(ex,
                "Failed to store original binary in Redis: CacheId={CacheId}, DocumentId={DocumentId}",
                docCacheId, documentId);
        }

        // 9c. spaarkeai-compose-r8 FR-B01 — durable, tenant-partitioned byte copy.
        //
        // WHY this is here and not later: the session's manifest (Cosmos, 90 days) and the AI-Search
        // chunks (evicted with the 24h Redis key) already disagreed about how long a file lives. The
        // durable copy is what closes that gap, so it is written at UPLOAD time, from the same bytes
        // the Redis cache above received — not derived later from something that may already be gone.
        //
        // Failure policy, deliberately asymmetric:
        //   - store DISABLED (no blob endpoint configured for this deployment) → proceed. Behaviour is
        //     exactly the pre-FR-B01 world; a warning is logged by the store, once.
        //   - store ENABLED but the write FAILS → 500. Returning 202 here would hand the user a
        //     "stored" file that quietly dies at the Redis TTL — silently reintroducing the very
        //     defect this task closes. The Azure SDK has already exhausted its retries by this point.
        try
        {
            var durableOutcome = await durableFileStore.WriteAsync(
                tenantId, sessionId, documentId,
                BinaryData.FromBytes(originalBinary),
                sessionFileContentType,
                httpContext.RequestAborted);

            if (durableOutcome == SessionFileStoreOutcome.StoreDisabled)
            {
                logger.LogWarning(
                    "Durable byte store is not configured — uploaded file will not survive the session cache TTL. " +
                    "DocumentId={DocumentId}, SessionId={SessionId}",
                    documentId, sessionId);
            }
        }
        catch (OperationCanceledException) when (httpContext.RequestAborted.IsCancellationRequested)
        {
            if (!await sessionManager.EraseUploadIfSessionDeletedAsync(tenantId, sessionId, documentId) && repeated is null)
            {
                await sessionManager.EraseRefusedUploadAsync(tenantId, sessionId, documentId);
            }

            throw;
        }
        catch (Exception ex)
        {
            if (await sessionManager.EraseUploadIfSessionDeletedAsync(tenantId, sessionId, documentId))
            {
                return DeletedSessionMarker.SessionDeletedProblem(httpContext);
            }

            if (repeated is null)
            {
                await sessionManager.EraseRefusedUploadAsync(tenantId, sessionId, documentId);
            }

            // ADR-015: identifiers only — never the file name or the bytes.
            logger.LogError(ex,
                "Durable byte-store write FAILED for DocumentId={DocumentId}, SessionId={SessionId}. " +
                "Upload rejected rather than reporting success for a file that would not survive.",
                documentId, sessionId);

            // ADR-019: stable errorCode + correlationId so a client can tell THIS 500 from any other
            // 500 on this route, and so the log line and the response can be joined.
            return Results.Problem(
                statusCode: 500,
                title: "Internal Server Error",
                detail: "Failed to store the document durably. Please try again.",
                extensions: new Dictionary<string, object?>
                {
                    ["errorCode"] = DurableStoreFailedErrorCode,
                    ["correlationId"] = httpContext.TraceIdentifier
                });
        }

        // 10. Also store document metadata for retrieval (filename, etc.)
        var metadata = new UploadedDocumentMetadata(documentId, filename, tokenEstimate, wasTruncated);
        try
        {
            await cache.SetAsync(
                tenantId, DocMetaResource, docCacheId, CacheVersion,
                metadata, UploadDocumentTtl, ct: httpContext.RequestAborted);
        }
        catch (Exception ex)
        {
            // Non-fatal: metadata cache miss is recoverable, text is already stored
            logger.LogWarning(ex,
                "Failed to cache document metadata: CacheId={CacheId}, DocumentId={DocumentId}",
                docCacheId, documentId);
        }

        // 10a. R5 task 032 — wire upload into the session-files RAG index + ChatSession manifest.
        // This is the integration that ties the legacy R3 upload endpoint (Redis-only storage above)
        // into R5's chat-driven Summarize vertical:
        //   - IndexSessionFileAsync writes chunks into the `spaarke-session-files` AI Search index
        //     (carries tenantId + sessionId per ADR-014 / R5 FR-09).
        //   - ChatSession.UploadedFiles gains a new ChatSessionFile entry so
        //     the summarize dispatch path (task 012) sees the file via
        //     session.UploadedFiles instead of declining.
        //   - UpdateSessionCacheAsync persists the manifest through Redis hot tier
        //     + fire-and-forget Cosmos warm tier (decision D-06).
        //
        // RagIndexingPipeline is conditionally registered (DocumentIntelligence:Enabled gate);
        // resolve defensively so the endpoint preserves its existing AI-off behavior:
        // ITextExtractor above already throws FeatureDisabledException when AI is off (step 8a),
        // so this code is unreachable in practice when AI is off. The defensive GetService
        // call protects against the unlikely case where ITextExtractor is real (DocIntel on)
        // but RagIndexingPipeline failed to register for an unrelated reason — we still want
        // the Redis writes to succeed and the file to be discoverable via the legacy path.
        var ragIndexingPipeline = httpContext.RequestServices.GetService<RagIndexingPipeline>();
        var sessionHoldsFile = false;
        var saveBegun = false;
        var sentChunkCount = 0;

        // What a refused file stored goes with it. Not for an upload that kept an entry's id, whose copies are that
        // entry's, nor once the save has begun: the session may then list the file, also when the save reports a fault.
        async Task RemoveRefusedFileAsync()
        {
            if (repeated is not null || saveBegun)
            {
                return;
            }

            await sessionManager.EraseRefusedUploadAsync(tenantId, sessionId, documentId);
            if (ragIndexingPipeline is not null)
            {
                await RemoveUnlistedSearchChunksAsync(tenantId, sessionId, documentId, sentChunkCount, ragIndexingPipeline, logger);
            }
        }

        // The id the answer names, whether the session already held the document and whether that entry is classified:
        // settled again at the save.
        var heldFileId = documentId;
        var alreadyInSession = repeated is not null;
        var classified = repeated?.ClassifiedDocType is not null;
        if (ragIndexingPipeline is null)
        {
            // AI off (or RagIndexingPipeline missing) — log and continue. The endpoint
            // returned 503 earlier via the ITextExtractor catch path if AI is truly off;
            // reaching here without a pipeline indicates a configuration anomaly.
            logger.LogWarning(
                "RagIndexingPipeline unavailable — skipping session-files indexing for DocumentId={DocumentId}, SessionId={SessionId}. " +
                "Legacy Redis storage succeeded; the summarize dispatch path will not see this file.",
                documentId, sessionId);
        }
        else
        {
            try
            {
                // Build ParsedDocument from the extracted text. The pipeline does not need
                // page count or tables for session-files indexing (single-granularity chunking
                // per knowledge profile; per RagIndexingPipeline docstring lines 233-237).
                var parsedDocument = new ParsedDocument
                {
                    Text = extractionResult.Text!,
                    Pages = 0,
                    ExtractedAt = DateTimeOffset.UtcNow,
                    // ParserUsed defaults to DocumentIntelligence; ITextExtractor produced the
                    // text via either DocIntel or native parsing — telemetry-only field.
                };

                // ADR-014: tenantId + sessionId BOTH set so the session-files index entries
                // carry both partition keys. Pass documentId as both documentId and speFileId
                // (the latter is a "best effort" link for future SPE persistence; for
                // session-uploads we use the chat-document GUID as both per task POML §3.1).
                //
                // chat-routing-redesign-r1 task 074 — indexing stopwatch for context.upload_indexed.
                var indexingStopwatch = Stopwatch.StartNew();
                var indexingResult = isLeftOut ? new IndexingResult() : await ragIndexingPipeline.IndexSessionFileAsync(
                    document: parsedDocument,
                    documentId: documentId,
                    tenantId: tenantId,
                    sessionId: sessionId,
                    fileName: filename,
                    speFileId: documentId,
                    cancellationToken: httpContext.RequestAborted);
                indexingStopwatch.Stop();
                sentChunkCount = indexingResult.KnowledgeChunksIndexed + indexingResult.SessionChunksRefused;
                // A document the session already held keeps its entry and its other chunks, so it goes on.
                if (indexingResult.SessionChunksRefused > 0 && repeated is null)
                {
                    throw new InvalidOperationException(
                        $"The index refused {indexingResult.SessionChunksRefused} of {sentChunkCount} chunks of a session file.");
                }

                // chat-routing-redesign-r1 task 074 — emit context.upload_indexed.
                // ADR-015 Tier 1 SAFE: chunkCount + durationMs only.
                contextEventEmitter.UploadIndexed(
                    sessionId: sessionGuidForEmit,
                    fileId: documentId,
                    chunkCount: indexingResult.KnowledgeChunksIndexed,
                    durationMs: indexingStopwatch.ElapsedMilliseconds,
                    tenantId: tenantId);

                // Reconstruct chunk IDs from the deterministic pattern used by
                // BuildKnowledgeDocuments (chunkIdSuffix "s" for session-files, per
                // RagIndexingPipeline.cs line 332 + line 448): "{documentId}_s_{index}".
                // SearchDocumentIdsCsv is consumed by the session-files cleanup job (task 007)
                // to enumerate index documents for deletion on session end.
                var chunkCount = indexingResult.KnowledgeChunksIndexed;
                var chunkIds = Enumerable.Range(0, chunkCount)
                    .Select(i => $"{documentId}_s_{i}")
                    .ToArray();
                var searchDocumentIdsCsv = string.Join(",", chunkIds);

                // Content type: computed once at step 9c above (hoisted by task 060) so the durable
                // blob and this manifest entry can never record different types for the same file.

                // Build the ChatSessionFile manifest entry (six fields per ChatSession.cs §134).
                //
                // R7 Wave 12.3 Phase 12.3a UAT fix (2026-07-03): also persist ExtractedText
                // (the same text just fed into the RAG indexing pipeline). This closes the
                // Azure AI Search index-catchup race that caused "session files contained no
                // text to summarize" errors when users typed "summarize this document" within
                // seconds of upload. SessionFileTextSource reads this directly — no RAG hop.
                var newFile = new ChatSessionFile(
                    FileId: documentId,
                    FileName: filename,
                    ContentType: sessionFileContentType,
                    SizeBytes: file.Length,
                    SearchDocumentIdsCsv: searchDocumentIdsCsv,
                    UploadedAt: DateTimeOffset.UtcNow)
                {
                    ExtractedText = isLeftOut ? null : extractionResult.Text,
                    TextCheck = textResult,
                    SourceDocumentId = sourceDocumentId,
                    ContentHash = contentHash,
                };

                // The file is added to the session as it is stored now, with everything that was saved to it while the file was
                // read and indexed. A document that was opened, or a file whose upload started, after this one stays the active document.
                var storedSession = await sessionManager.GetSessionToSaveAsync(tenantId, sessionId, httpContext.RequestAborted);
                var updatedFiles = (storedSession.UploadedFiles ?? Array.Empty<ChatSessionFile>()).ToList();

                // A stored document is matched again on the session as it is stored now. The entry that stands for this
                // upload is the one with its id, else one with the same text (another send ended first). An upload that
                // kept an id, and finds the document listed under another one, was overtaken by a newer file, which stands.
                var ofSource = sourceDocumentId is null
                    ? []
                    : updatedFiles.Where(f => f.SourceDocumentId == sourceDocumentId).ToList();
                var standing = ofSource.FirstOrDefault(f => f.FileId == documentId)
                    ?? ofSource.FirstOrDefault(f => f.ContentHash == contentHash)
                    ?? (repeated is null ? null : ofSource.FirstOrDefault());
                // Else an entry of the document holds other text, and this file takes its place.
                var older = standing is null ? ofSource.FirstOrDefault() : null;
                // The file whose search chunks no entry names once the session is saved.
                string? unlistedFileId = null;

                if (standing?.FileId == documentId)
                {
                    // Written again under its own id: the entry keeps its source and what was learned about it.
                    updatedFiles[updatedFiles.IndexOf(standing)] = SessionFileTextCheck.WithCheck(standing with
                    {
                        FileName = newFile.FileName,
                        ContentType = newFile.ContentType,
                        SizeBytes = newFile.SizeBytes,
                        SearchDocumentIdsCsv = newFile.SearchDocumentIdsCsv,
                        UploadedAt = newFile.UploadedAt,
                        ExtractedText = newFile.ExtractedText,
                    }, textResult);
                }
                else if (standing is not null)
                {
                    // Listed under another id: that entry stands, this copy is not listed.
                    if (standing.ContentHash == contentHash)
                    {
                        updatedFiles[updatedFiles.IndexOf(standing)] = SessionFileTextCheck.WithCheck(standing, textResult);
                    }

                    unlistedFileId = documentId;
                }
                else if (older is not null)
                {
                    updatedFiles[updatedFiles.IndexOf(older)] = newFile;
                    unlistedFileId = older.FileId;
                }
                else if (updatedFiles.Count >= ChatSession.MaxUploadedFiles)
                {
                    logger.LogInformation(
                        "Document upload not added to its session: SessionId={SessionId}, DocumentId={DocumentId}, FileCount={FileCount}",
                        sessionId, documentId, updatedFiles.Count);
                    await RemoveRefusedFileAsync();
                    return TooManyFiles(updatedFiles.Count);
                }
                else
                {
                    updatedFiles.Add(newFile);
                }

                var listedFileId = standing?.FileId ?? documentId;

                // Wave 2 (UAT-R3 Test #2 fix): a chat upload also becomes the session's ACTIVE
                // document — most-recent-upload-wins. This is the "which document is the user acting
                // on?" fact SendWorkspaceArtifactHandler.ResolveActiveDocumentAsync reads when the LLM
                // supplies no explicit pointer, so "open this file" mounts the just-uploaded file
                // (source=session-upload → compose.upload seed) instead of a blank Compose tab.
                // Pointer only (ADR-015 Tier 3 identifiers): SessionFileId is the same GUID used as the
                // ChatSessionFile.FileId / doc-upload cache documentId. DocumentSessionId is left null
                // (fail-soft) — a later compose active-document registration fills it if one is created.
                var activeDocument = new ActiveDocumentIdentity(
                    Source: ActiveDocumentIdentity.SourceSessionUpload,
                    SessionFileId: listedFileId,
                    FileName: filename,
                    RegisteredAt: startedAt);

                var updatedSession = storedSession with
                {
                    UploadedFiles = updatedFiles,
                    ActiveDocument = storedSession.ActiveDocument is { } current && current.RegisteredAt > startedAt
                        && (unlistedFileId is null || current.SessionFileId != unlistedFileId)
                            ? current
                            : activeDocument,
                };

                // Persist via UpdateSessionCacheAsync (decision D-06: Redis hot tier +
                // fire-and-forget Cosmos write-through). Internal virtual; same-assembly access.
                saveBegun = true;
                await sessionManager.UpdateSessionCacheAsync(updatedSession, httpContext.RequestAborted);
                sessionHoldsFile = true;
                heldFileId = listedFileId;
                alreadyInSession = standing is not null;
                classified = standing?.ClassifiedDocType is not null;

                // Only after the save: a save that fails leaves the older file as it was.
                if (unlistedFileId is not null)
                {
                    await RemoveUnlistedSearchChunksAsync(
                        tenantId, sessionId, unlistedFileId,
                        justWrittenChunkCount: unlistedFileId == documentId ? sentChunkCount : 0,
                        ragIndexingPipeline, logger);
                }

                if (updatedFiles.Find(f => f.FileId == listedFileId) is { IsNotUsable: true })
                {
                    await textCheck.RemoveTextCopiesAsync(
                        tenantId, sessionId, listedFileId,
                        standing is null ? 0 : SessionFileTextCheck.PassageCount(standing));
                }

                logger.LogInformation(
                    "R5 session-files indexing + manifest update complete: DocumentId={DocumentId}, " +
                    "ChunkCount={ChunkCount}, DurationMs={DurationMs}, SessionId={SessionId}, " +
                    "ManifestSize={ManifestSize}",
                    documentId, chunkCount, indexingResult.DurationMs, sessionId, updatedFiles.Count);
            }
            catch (FeatureDisabledException ex)
            {
                // RagIndexingPipeline downstream surfaced a kill-switch (e.g., NullRagService
                // via the AI-Search-keys-missing sub-gate). Mirror the ITextExtractor catch
                // pattern at step 8a — return 503 ProblemDetails.
                logger.LogDebug(
                    "Session-files indexing called while RAG feature disabled. ErrorCode={ErrorCode}, DocumentId={DocumentId}",
                    ex.ErrorCode, documentId);
                if (await sessionManager.EraseUploadIfSessionDeletedAsync(tenantId, sessionId, documentId))
                {
                    return DeletedSessionMarker.SessionDeletedProblem(httpContext);
                }

                await RemoveRefusedFileAsync();
                return ex.AsFeatureDisabled503();
            }
            catch (Exception ex) when (DeletedSessionMarker.IsSessionDeleted(ex))
            {
                logger.LogInformation(
                    "Document upload not kept: SessionId={SessionId}, DocumentId={DocumentId}, Code={Code}",
                    sessionId, documentId, DeletedSessionMarker.SessionDeletedCode);
                await sessionManager.EraseUploadOfDeletedSessionAsync(tenantId, sessionId, documentId);
                return DeletedSessionMarker.SessionDeletedProblem(httpContext);
            }
            catch (SdapProblemException ex) when (ex.Code == SessionPersistenceService.StoreUnavailableCode)
            {
                // The session could not be read, so it does not hold the file: the upload is not reported as done.
                logger.LogWarning(
                    "Document upload not added to its session: SessionId={SessionId}, DocumentId={DocumentId}, Code={Code}",
                    sessionId, documentId, ex.Code);
                if (await sessionManager.EraseUploadIfSessionDeletedAsync(tenantId, sessionId, documentId))
                {
                    return DeletedSessionMarker.SessionDeletedProblem(httpContext);
                }

                await RemoveRefusedFileAsync();
                return SessionOwnershipFilterExtensions.SessionStoreUnavailable(httpContext);
            }
            catch (Exception ex)
            {
                if (await sessionManager.EraseUploadIfSessionDeletedAsync(tenantId, sessionId, documentId))
                {
                    return DeletedSessionMarker.SessionDeletedProblem(httpContext);
                }

                await RemoveRefusedFileAsync();
                if (httpContext.RequestAborted.IsCancellationRequested)
                {
                    logger.LogInformation(
                        "Document upload aborted by the client before it was added: SessionId={SessionId}, DocumentId={DocumentId}",
                        sessionId, documentId);
                    return Results.StatusCode(499);
                }

                logger.LogError(ex,
                    "Session-files indexing or the session save failed: SessionId={SessionId}, DocumentId={DocumentId}, " +
                    "AlreadyInSession={AlreadyInSession}, SaveBegun={SaveBegun}",
                    sessionId, documentId, repeated is not null, saveBegun);

                // A document the session already held is still in it, with its text, unless a newer file took its place
                // meanwhile. A file the session does not list is not reported as added.
                if (repeated is null
                    || await sessionManager.GetSessionAsync(tenantId, sessionId, CancellationToken.None) is not { UploadedFiles: { } listed }
                    || !listed.Any(f => f.FileId == documentId))
                {
                    return FileNotAdded(httpContext);
                }
            }
        }

        if (!sessionHoldsFile && await sessionManager.EraseUploadIfSessionDeletedAsync(tenantId, sessionId, documentId))
        {
            return DeletedSessionMarker.SessionDeletedProblem(httpContext);
        }

        // 11. Return 202 Accepted with document metadata
        // Processing is synchronous in R2, so status is always "ready"
        var response = new DocumentUploadResponse(
            DocumentId: heldFileId,
            Filename: filename,
            Status: "ready",
            PageCount: 0, // Page count not available from simple extraction; 0 for native text
            TokenEstimate: tokenEstimate,
            WasTruncated: wasTruncated)
        {
            AlreadyInSession = alreadyInSession,
            Classified = alreadyInSession && classified,
        };

        logger.LogInformation(
            "Document upload complete: DocumentId={DocumentId}, Filename={Filename}, " +
            "Status=ready, TokenEstimate={TokenEstimate}, WasTruncated={WasTruncated}, SessionId={SessionId}",
            documentId, filename, tokenEstimate, wasTruncated, sessionId);

        // chat-routing-redesign-r1 task 074 — emit context.upload_completed (end-of-pipeline).
        // ADR-015 Tier 1 SAFE: totalDurationMs (numeric) + IDs only — never filename, content, token text.
        pipelineStopwatch.Stop();
        contextEventEmitter.UploadCompleted(
            sessionId: sessionGuidForEmit,
            fileId: documentId,
            totalDurationMs: pipelineStopwatch.ElapsedMilliseconds,
            tenantId: tenantId);

        return Results.Accepted(
            uri: $"/api/ai/chat/sessions/{sessionId}/documents/{heldFileId}",
            value: response);
    }

    /// <summary>
    /// GET the original binary for a chat session document (spaarkeai-assistant-enhancements-r1
    /// UAT W-2/W-5 — the create-flow "file leg"). Reads the SAME session-scoped Redis binary
    /// (<see cref="DocBinaryResource"/>) that <see cref="PersistDocumentAsync"/> uploads to SPE, so a
    /// launched wizard can attach the drafted-from file to the new record via its own upload pipeline.
    /// ADR-015: never logs binary content. NFR-06: read-only — never deletes the session entry.
    /// </summary>
    private static async Task<IResult> GetDocumentContentAsync(
        string sessionId,
        string documentId,
        HttpContext httpContext,
        ITenantCache cache,
        ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("Sprk.Bff.Api.Api.Ai.ChatDocumentEndpoints");

        var tenantId = TenantResolution.ResolveTenantId(httpContext.User);

        if (string.IsNullOrEmpty(tenantId))
        {
            return Results.Problem(statusCode: 401, title: "Unauthorized", detail: "Tenant identity not found in token claims");
        }

        // NOTE: we intentionally do NOT gate on GetSessionAsync here. The binary cache key is
        // tenant + session + document scoped and the AddAiAuthorizationFilter already enforced AI
        // access, so the binary read below IS the authorization + existence gate. A prior
        // session-existence pre-check produced spurious 404s from the SEPARATE wizard code-page
        // token/context (assistant-enhancements-r1 UAT W-2/W-5: the binary was present under the
        // exact key, but the cross-context session lookup returned null) — the drafted-from file
        // then never attached. Reading the binary directly is correct and sufficient.
        var docCacheId = DocCacheId(sessionId, documentId);

        var binaryContent = await cache.GetAsync<byte[]>(
            tenantId, DocBinaryResource, docCacheId, CacheVersion, ct: httpContext.RequestAborted);
        if (binaryContent == null || binaryContent.Length == 0)
        {
            return Results.Problem(
                statusCode: 404,
                title: "Not Found",
                detail: $"Document '{documentId}' binary not found in session storage. It may have expired (4h) or was never uploaded.");
        }

        // Filename + content-type from the cached metadata (best-effort; the filename drives the
        // downloaded File's name so the wizard shows the real document name).
        string filename;
        try
        {
            var metadata = await cache.GetAsync<UploadedDocumentMetadata>(
                tenantId, DocMetaResource, docCacheId, CacheVersion, ct: httpContext.RequestAborted);
            filename = metadata?.Filename ?? "document";
        }
        catch
        {
            filename = "document";
        }

        var extension = Path.GetExtension(filename)?.ToLowerInvariant() ?? string.Empty;
        var contentType = extension switch
        {
            ".pdf" => "application/pdf",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".txt" => "text/plain",
            ".md" => "text/markdown",
            // task 064 (E1c): an ingested archived email carries the real message MIME so the
            // wizard's fetched File is content-typed message/rfc822 (the pre-fill allow-list gate).
            ".eml" => "message/rfc822",
            _ => "application/octet-stream"
        };

        logger.LogInformation(
            "Returning session document binary: DocumentId={DocumentId}, Filename={Filename}, SizeBytes={SizeBytes}, SessionId={SessionId}",
            documentId, filename, binaryContent.Length, sessionId);

        return Results.File(binaryContent, contentType, fileDownloadName: filename);
    }

    /// <summary>
    /// Ingest an EXISTING sprk_document (an archived email .eml) as a session document
    /// (email-communication-intelligence-r2 task 064 E1c). Reuses the GetEmlRender resolution
    /// pattern (<see cref="IDocumentDataverseService.GetDocumentAsync"/> → SPE pointers →
    /// <see cref="SpeFileStore.DownloadFileAsync"/>, app-only per ADR-007) to obtain the raw .eml
    /// bytes, then writes them into the SAME session document store the multipart upload writes
    /// (<see cref="DocBinaryResource"/> + <see cref="DocMetaResource"/> + a ChatSessionFile manifest
    /// entry). Returns {sessionId, fileId, fileName} so a launched wizard's AI-prepopulate file leg
    /// (GET .../content) pre-seeds from the reconciled email. Raw hand-off — no server-side text
    /// materialization or RAG indexing (the wizard's pre-fill extractor parses the .eml natively).
    /// ADR-015: never logs binary content.
    /// </summary>
    private static async Task<IResult> IngestArchiveDocumentAsync(
        string sessionId,
        IngestArchiveRequest? request,
        HttpContext httpContext,
        IDocumentDataverseService dataverseService,
        SpeFileStore speFileStore,
        ITenantCache cache,
        ChatSessionManager sessionManager,
        IAuthorizationService authorizationService,
        SessionFileBlobStore durableFileStore,
        // uac-r2 task 166 r1 (round 21 item 1b): the pointer's container is verified before the app-only download.
        Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver containerResolver,
        ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("Sprk.Bff.Api.Api.Ai.ChatDocumentEndpoints");
        var ct = httpContext.RequestAborted;

        // 1. Tenant identity (ADR-014) — same claim resolution as the sibling endpoints.
        var tenantId = TenantResolution.ResolveTenantId(httpContext.User);

        if (string.IsNullOrEmpty(tenantId))
        {
            return Results.Problem(statusCode: 401, title: "Unauthorized", detail: "Tenant identity not found in token claims");
        }

        var hasDocumentId = request is not null && !string.IsNullOrWhiteSpace(request.DocumentId);
        var hasCommunicationId = request is not null && !string.IsNullOrWhiteSpace(request.CommunicationId);
        if (!hasDocumentId && !hasCommunicationId)
        {
            return Results.Problem(statusCode: 400, title: "Bad Request", detail: "Either a 'documentId' (sprk_document id) or a 'communicationId' (sprk_communication id) is required.");
        }

        // 2. Verify session exists + capacity (mirror UploadDocumentAsync's NFR-02 cap).
        var session = await sessionManager.GetSessionAsync(tenantId, sessionId, ct);
        if (session == null)
        {
            return Results.Problem(statusCode: 404, title: "Not Found", detail: $"Chat session '{sessionId}' not found or has expired");
        }

        var existingFileCount = session.UploadedFiles?.Count ?? 0;
        if (existingFileCount >= ChatSession.MaxUploadedFiles)
        {
            return TooManyFiles(existingFileCount);
        }

        // 3. Resolve the archived .eml sprk_document → SPE pointers.
        //  - documentId path (direct): resolve by id (reuses the GetEmlRender pattern), then verify it's an archive.
        //  - communicationId path (reconciliation): the grid shows sprk_communication rows, so resolve the
        //    communication's archived .eml document via the sprk_communication lookup (task 064 E1c).
        DocumentEntity? document;
        if (hasDocumentId)
        {
            document = await dataverseService.GetDocumentAsync(request!.DocumentId!, ct);
            if (document == null)
            {
                return Results.Problem(statusCode: 404, title: "Not Found", detail: $"Document '{request.DocumentId}' does not exist.");
            }
            if (document.IsEmailArchive != true)
            {
                return Results.Problem(statusCode: 422, title: "Unprocessable Entity", detail: "The referenced document is not an email archive (.eml).");
            }
        }
        else
        {
            if (!Guid.TryParse(request!.CommunicationId, out var communicationGuid))
            {
                return Results.Problem(statusCode: 400, title: "Bad Request", detail: "'communicationId' must be a valid GUID.");
            }
            document = await dataverseService.GetEmailArchiveByCommunicationAsync(communicationGuid, ct);
            if (document == null)
            {
                return Results.Problem(statusCode: 404, title: "Not Found", detail: "No archived email (.eml) is linked to that communication.");
            }
        }
        if (string.IsNullOrEmpty(document.GraphDriveId) || string.IsNullOrEmpty(document.GraphItemId))
        {
            return Results.Problem(statusCode: 404, title: "Not Found", detail: "The email archive has no SPE file to ingest.");
        }

        // 3a. Per-document authorization (BROKEN-OBJECT-LEVEL-AUTHZ guard). The AI-session filter gates
        // SESSION access; it does NOT verify the caller may read THIS archive document. Because the SPE
        // download below is app-only (bypassing the caller's SPE permissions), an unchecked caller could
        // exfiltrate any communication's .eml by id. Mirror the sibling eml-render endpoint, which adds
        // DocumentAuthorizationFilter("read") for exactly this reason — applied here in-handler because the
        // resource id is resolved from the body (documentId) / lookup (communicationId), not a route value.
        // Entra `oid`, not `sub` — this feeds AuthorizationContext.UserId below, so the same
        // D-6 defect applied here in-handler. See CallerResolution.
        var callerUserId = CallerResolution.ResolveObjectId(httpContext.User);
        if (string.IsNullOrEmpty(callerUserId))
        {
            return Results.Problem(statusCode: 401, title: "Unauthorized", detail: "User identity not found in token claims");
        }
        // 3a'. uac-r2 task 188 round 4a/4b: the Read check and THE external document narrowing in ONE helper
        //      (InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync). A caller who is not a resolved internal
        //      systemuser is refused an archive the narrowing hides (an internal-only email's .eml, a Restricted
        //      document) with the SAME deny shape as no Read; a narrowing fault refuses (fail closed).
        if (!Guid.TryParse(document.Id, out var archiveDocumentId))
        {
            return ProblemDetailsHelper.Forbidden(InternalPlaneDocumentNarrowing.HiddenReasonCode);
        }

        var authz = await InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync(
            httpContext, authorizationService, callerUserId, new[] { archiveDocumentId }, "read",
            TokenHelper.ExtractBearerTokenOrNull(httpContext), "chat-archive-ingest", logger, ct);
        if (!authz.IsAllowed)
        {
            logger.LogWarning(
                "Archive ingest denied: caller {UserId} may not read document {DocumentId} (session {SessionId}, reason {Reason}).",
                callerUserId, document.Id, sessionId, authz.ReasonCode);
            return ProblemDetailsHelper.Forbidden(authz.ReasonCode);
        }

        // 3b. uac-r2 task 166 r1 (owner round 21 item 1b): the download below follows the row's pointer AS THE
        //     APPLICATION, so the pointer must name a container this document may use — refused before any read.
        if (!await containerResolver.IsDocumentPointerContainerAllowedAsync(
                document.Id, document.GraphDriveId, document.GraphItemId, ct))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Document storage could not be verified",
                detail: "This email archive's file is not in a storage container its record may use, so it is not read.",
                extensions: new Dictionary<string, object?>
                {
                    ["code"] = Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.DocumentStorageUnverifiedCode,
                });
        }

        // 4. Download the raw .eml via the facade (app-only, ADR-007 — no GraphServiceClient injection).
        byte[] bytes;
        var stream = await speFileStore.DownloadFileAsync(document.GraphDriveId!, document.GraphItemId!, ct);
        if (stream == null)
        {
            return Results.Problem(statusCode: 404, title: "Not Found", detail: "The email archive file could not be downloaded from storage.");
        }
        await using (stream)
        {
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms, ct);
            bytes = ms.ToArray();
        }
        if (bytes.Length == 0)
        {
            return Results.Problem(statusCode: 404, title: "Not Found", detail: "The email archive file is empty.");
        }
        if (bytes.Length > MaxFileSizeBytes)
        {
            var sizeMb = bytes.Length / (1024.0 * 1024.0);
            return Results.Problem(statusCode: 413, title: "Request Entity Too Large", detail: $"Email archive ({sizeMb:F1} MB) exceeds the 50 MB limit.");
        }

        // 5. Derive a stable .eml filename (the wizard's pre-fill gate keys on the extension).
        var baseName = !string.IsNullOrWhiteSpace(document.FileName) ? document.FileName!
            : !string.IsNullOrWhiteSpace(document.Name) ? document.Name!
            : "email";
        var fileName = baseName.EndsWith(".eml", StringComparison.OrdinalIgnoreCase) ? baseName : baseName + ".eml";

        // 6. Mint a session file id + write to the SAME session document store the upload path writes.
        var fileId = Guid.NewGuid().ToString("N");
        var docCacheId = DocCacheId(sessionId, fileId);

        try
        {
            await cache.SetAsync(tenantId, DocBinaryResource, docCacheId, CacheVersion, bytes, UploadDocumentTtl, ct: ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to store ingested archive binary in Redis: CacheId={CacheId}", docCacheId);
            await sessionManager.EraseRefusedUploadAsync(tenantId, sessionId, fileId);
            return Results.Problem(statusCode: 500, title: "Internal Server Error", detail: "Failed to store the email archive. Please try again.");
        }

        // spaarkeai-compose-r8 FR-B01 — this path appends a ChatSessionFile to the SAME manifest the
        // multipart upload does, so its bytes have the same 90-day obligation and get the same durable
        // copy. Same failure policy as UploadDocumentAsync step 9c: disabled → proceed, enabled-but-failed → 500.
        try
        {
            var durableOutcome = await durableFileStore.WriteAsync(
                tenantId, sessionId, fileId, BinaryData.FromBytes(bytes), "message/rfc822", ct);

            if (durableOutcome == SessionFileStoreOutcome.StoreDisabled)
            {
                logger.LogWarning(
                    "Durable byte store is not configured — ingested archive will not survive the session cache TTL. " +
                    "FileId={FileId}, SessionId={SessionId}",
                    fileId, sessionId);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (!await sessionManager.EraseUploadIfSessionDeletedAsync(tenantId, sessionId, fileId))
            {
                await sessionManager.EraseRefusedUploadAsync(tenantId, sessionId, fileId);
            }

            throw;
        }
        catch (Exception ex)
        {
            if (await sessionManager.EraseUploadIfSessionDeletedAsync(tenantId, sessionId, fileId))
            {
                return DeletedSessionMarker.SessionDeletedProblem(httpContext);
            }

            await sessionManager.EraseRefusedUploadAsync(tenantId, sessionId, fileId);
            logger.LogError(ex,
                "Durable byte-store write FAILED for ingested archive FileId={FileId}, SessionId={SessionId}.",
                fileId, sessionId);
            return Results.Problem(
                statusCode: 500,
                title: "Internal Server Error",
                detail: "Failed to store the email archive durably. Please try again.",
                extensions: new Dictionary<string, object?>
                {
                    ["errorCode"] = DurableStoreFailedErrorCode,
                    ["correlationId"] = httpContext.TraceIdentifier
                });
        }

        var metadata = new UploadedDocumentMetadata(fileId, fileName, 0, false);
        try
        {
            await cache.SetAsync(tenantId, DocMetaResource, docCacheId, CacheVersion, metadata, UploadDocumentTtl, ct: ct);
        }
        catch (Exception ex)
        {
            // Non-fatal: the /content GET falls back to a default filename when meta is missing.
            logger.LogWarning(ex, "Failed to cache ingested archive metadata: CacheId={CacheId}", docCacheId);
        }

        // 7. Append a ChatSessionFile manifest entry (raw .eml hand-off — no RAG index / extracted text).
        //    An archive that is not added is not reported as ingested. Its copies go with it, unless the save had begun:
        //    the session may then list the file, also when the save reports a fault.
        var saveBegun = false;
        try
        {
            var newFile = new ChatSessionFile(
                FileId: fileId,
                FileName: fileName,
                ContentType: "message/rfc822",
                SizeBytes: bytes.Length,
                SearchDocumentIdsCsv: string.Empty,
                UploadedAt: DateTimeOffset.UtcNow);

            // Added to the session as it is stored now, with everything that was saved to it while the file was read.
            var storedSession = await sessionManager.GetSessionToSaveAsync(tenantId, sessionId, ct);
            if (storedSession.UploadedFiles is { Count: >= ChatSession.MaxUploadedFiles } files)
            {
                logger.LogInformation(
                    "Ingested archive not added to its session: SessionId={SessionId}, FileId={FileId}, FileCount={FileCount}",
                    sessionId, fileId, files.Count);
                await sessionManager.EraseRefusedUploadAsync(tenantId, sessionId, fileId);
                return TooManyFiles(files.Count);
            }

            var updatedFiles = (storedSession.UploadedFiles ?? Array.Empty<ChatSessionFile>()).Append(newFile).ToList();
            saveBegun = true;
            await sessionManager.UpdateSessionCacheAsync(storedSession with { UploadedFiles = updatedFiles }, ct);
        }
        catch (Exception ex) when (DeletedSessionMarker.IsSessionDeleted(ex))
        {
            logger.LogInformation(
                "Ingested archive not kept: SessionId={SessionId}, FileId={FileId}, Code={Code}",
                sessionId, fileId, DeletedSessionMarker.SessionDeletedCode);
            await sessionManager.EraseUploadOfDeletedSessionAsync(tenantId, sessionId, fileId);
            return DeletedSessionMarker.SessionDeletedProblem(httpContext);
        }
        catch (SdapProblemException ex) when (ex.Code == SessionPersistenceService.StoreUnavailableCode)
        {
            // The session could not be read, so it does not hold the file: the ingest is not reported as done.
            logger.LogWarning(
                "Ingested archive not added to its session: SessionId={SessionId}, FileId={FileId}, Code={Code}",
                sessionId, fileId, ex.Code);
            if (await sessionManager.EraseUploadIfSessionDeletedAsync(tenantId, sessionId, fileId))
            {
                return DeletedSessionMarker.SessionDeletedProblem(httpContext);
            }

            await sessionManager.EraseRefusedUploadAsync(tenantId, sessionId, fileId);
            return SessionOwnershipFilterExtensions.SessionStoreUnavailable(httpContext);
        }
        catch (Exception ex)
        {
            if (await sessionManager.EraseUploadIfSessionDeletedAsync(tenantId, sessionId, fileId))
            {
                return DeletedSessionMarker.SessionDeletedProblem(httpContext);
            }

            if (!saveBegun)
            {
                await sessionManager.EraseRefusedUploadAsync(tenantId, sessionId, fileId);
            }

            if (ct.IsCancellationRequested)
            {
                logger.LogInformation(
                    "Archive ingest aborted by the client before it was added: SessionId={SessionId}, FileId={FileId}", sessionId, fileId);
                return Results.StatusCode(499);
            }

            logger.LogError(ex,
                "Ingested archive not added to its session: SessionId={SessionId}, FileId={FileId}, SaveBegun={SaveBegun}",
                sessionId, fileId, saveBegun);
            return FileNotAdded(httpContext);
        }

        logger.LogInformation(
            "Ingested archive document as session document: SourceDocumentId={SourceDocumentId}, FileId={FileId}, SessionId={SessionId}, SizeBytes={SizeBytes}",
            document.Id, fileId, sessionId, bytes.Length);

        return Results.Ok(new IngestArchiveResponse(sessionId, fileId, fileName));
    }

    /// <summary>
    /// Handles SPE persistence: retrieves original binary from Redis, uploads to SPE container.
    ///
    /// Pipeline:
    /// 1. Extract tenant ID and verify session ownership
    /// 2. Check idempotency marker (doc-persist:{sessionId}:{documentId})
    /// 3. Retrieve original binary from Redis (doc-binary:{sessionId}:{documentId})
    /// 4. Resolve SPE container ID from CONFIGURATION — EmailProcessing:DefaultContainerId (task 227f retired
    ///    the optional staging container read first). (⚠️ Corrected 2026-08-29: this step used to read "from
    ///    ChatHostContext or configuration fallback". <see cref="ResolveContainerId"/> takes a ChatSession
    ///    and never reads it — there is no per-entity container decision on this path, which is why the
    ///    sink is classified ServerDerivedConfig in SpeWriteSinkContainerProvenanceGuardTests.)
    /// 5. Upload to SPE via SpeFileStore.UploadSmallToStagingAsUserAsync (ADR-007)
    /// 6. Store idempotency marker with SPE metadata
    /// 7. Return 201 Created with SPE file metadata
    ///
    /// ADR-007: MUST use SpeFileStore facade for all SPE writes.
    /// ADR-015: MUST NOT log document binary content.
    /// NFR-06: MUST NOT delete session-scoped Redis entry on persist.
    /// </summary>
    private static async Task<IResult> PersistDocumentAsync(
        string sessionId,
        string documentId,
        SpeFilePersistRequest? request,
        HttpContext httpContext,
        ITenantCache cache,
        ChatSessionManager sessionManager,
        SpeFileStore speFileStore,
        IConfiguration configuration,
        ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("Sprk.Bff.Api.Api.Ai.ChatDocumentEndpoints");

        // 1. Extract tenant ID from JWT claims (ADR-014: tenant-scoped keys).
        // Microsoft.Identity.Web's JwtBearer middleware may rename `tid` to the schema URL
        // form depending on Microsoft.IdentityModel.Tokens.DefaultInboundClaimTypeMap state.
        // Check both forms to match the pattern used by ChatEndpoints.cs and
        // SummarizeSessionEndpoint.cs (R5), which is now the shape every endpoint shares.
        var tenantId = TenantResolution.ResolveTenantId(httpContext.User);

        if (string.IsNullOrEmpty(tenantId))
        {
            return Results.Problem(
                statusCode: 401,
                title: "Unauthorized",
                detail: "Tenant identity not found in token claims");
        }

        // 2. Verify session exists and caller owns it
        var session = await sessionManager.GetSessionAsync(tenantId, sessionId, httpContext.RequestAborted);
        if (session == null)
        {
            return Results.Problem(
                statusCode: 404,
                title: "Not Found",
                detail: $"Chat session '{sessionId}' not found or has expired");
        }

        // 3. Check idempotency: if already persisted, return existing metadata (200 OK)
        var docCacheId = DocCacheId(sessionId, documentId);
        try
        {
            var existingResponse = await cache.GetAsync<SpeFilePersistResponse>(
                tenantId, DocPersistResource, docCacheId, CacheVersion, ct: httpContext.RequestAborted);
            if (existingResponse != null)
            {
                logger.LogInformation(
                    "Document already persisted (idempotent): DocumentId={DocumentId}, SpeFileId={SpeFileId}, SessionId={SessionId}",
                    documentId, existingResponse.SpeFileId, sessionId);

                return Results.Ok(existingResponse);
            }
        }
        catch (Exception ex)
        {
            // Non-fatal: if idempotency check fails, proceed with upload
            logger.LogWarning(ex,
                "Idempotency check failed for doc-persist {SessionId}:{DocumentId} — proceeding with upload",
                sessionId, documentId);
        }

        // 4. Retrieve original binary from Redis
        var binaryContent = await cache.GetAsync<byte[]>(
            tenantId, DocBinaryResource, docCacheId, CacheVersion, ct: httpContext.RequestAborted);
        if (binaryContent == null || binaryContent.Length == 0)
        {
            logger.LogWarning(
                "Document binary not found in Redis: CacheId={CacheId}, DocumentId={DocumentId}, SessionId={SessionId}",
                docCacheId, documentId, sessionId);

            return Results.Problem(
                statusCode: 404,
                title: "Not Found",
                detail: $"Document '{documentId}' not found in session storage. It may have expired or was never uploaded.");
        }

        // 5. Retrieve document metadata for filename resolution
        string filename;
        string contentType;
        try
        {
            var metadata = await cache.GetAsync<UploadedDocumentMetadata>(
                tenantId, DocMetaResource, docCacheId, CacheVersion, ct: httpContext.RequestAborted);
            filename = request?.Filename ?? metadata?.Filename ?? "document";
        }
        catch
        {
            filename = request?.Filename ?? "document";
        }

        // Determine content type from extension
        var extension = Path.GetExtension(filename)?.ToLowerInvariant() ?? string.Empty;
        contentType = extension switch
        {
            ".pdf" => "application/pdf",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".txt" => "text/plain",
            ".md" => "text/markdown",
            _ => "application/octet-stream"
        };

        // 6. Resolve SPE container ID from CONFIGURATION (not from the session — see step 4's correction).
        var containerId = ResolveContainerId(session, configuration);
        if (string.IsNullOrEmpty(containerId))
        {
            logger.LogWarning(
                "SPE persist failed: no SPE container resolvable for session {SessionId} (entity={EntityType}/{EntityId})",
                sessionId, session.HostContext?.EntityType, session.HostContext?.EntityId);

            return Results.Problem(
                statusCode: 422,
                title: "Unprocessable Entity",
                detail: "Cannot resolve the SPE container for file upload: EmailProcessing:DefaultContainerId is not configured on this BFF.");
        }

        logger.LogInformation(
            "Persisting document to SPE: DocumentId={DocumentId}, Filename={Filename}, " +
            "SizeBytes={SizeBytes}, ContainerId={ContainerId}, SessionId={SessionId}",
            documentId, filename, binaryContent.Length, containerId, sessionId);

        try
        {
            // 7. Resolve container to drive ID and upload via SpeFileStore (ADR-007)
            var driveId = await speFileStore.ResolveDriveIdAsync(containerId, httpContext.RequestAborted);

            using var uploadStream = new MemoryStream(binaryContent);
            // FLAT CONTAINER ROOT — see the twin comment in ChatWordExportEndpoints. The "chat-uploads/"
            // prefix implicitly minted a folder on every upload and provided no uniqueness (no session key
            // in the path), so two sessions persisting the same filename already overwrote one another.
            //
            // ⚠️ SANITIZED 2026-08-29. `filename` resolves to `request?.Filename` FIRST — the
            // SpeFilePersistRequest body, i.e. CLIENT-SUPPLIED — before falling back to the cached upload
            // metadata. Any '/' in it became a folder, because in SPE Graph creates every '/'-delimited
            // segment of an upload path. Note the sanitization is applied to the PATH only: `filename` is
            // still used unsanitized for the extension→content-type switch and in the response body, which
            // is correct — those are not paths, and the response should echo what the caller asked for.
            var uploadPath = SpeUploadPath.SanitizeFileName(filename);

            var uploadResult = await speFileStore.UploadSmallToStagingAsUserAsync(
                httpContext,
                driveId,
                uploadPath,
                uploadStream,
                httpContext.RequestAborted);

            if (uploadResult == null)
            {
                logger.LogError(
                    "SPE upload returned null for DocumentId={DocumentId}, ContainerId={ContainerId}",
                    documentId, containerId);

                return Results.Problem(
                    statusCode: 500,
                    title: "Internal Server Error",
                    detail: "Failed to upload document to SharePoint Embedded storage.");
            }

            // Post-upload RAG indexing for chat-persisted documents is triggered client-side
            // via `@spaarke/sdap-client.SdapApiClient.indexFile()` — see project
            // `sdap-client-shared-library-fix-r1`. Re-wiring inline indexing here is tracked
            // as future work once the SprkChat surface adopts `@spaarke/sdap-client`.

            // 8. Build response and store idempotency marker
            var speResponse = new SpeFilePersistResponse(
                SpeFileId: uploadResult.Id,
                Filename: filename,
                Url: uploadResult.WebUrl ?? $"spe://file/{uploadResult.Id}",
                SizeBytes: binaryContent.Length,
                UploadedAt: DateTimeOffset.UtcNow);

            // Store idempotency marker with same TTL as session (4 hours)
            try
            {
                await cache.SetAsync(
                    tenantId, DocPersistResource, docCacheId, CacheVersion,
                    speResponse, UploadDocumentTtl, ct: httpContext.RequestAborted);
            }
            catch (Exception ex)
            {
                // Non-fatal: upload succeeded but idempotency marker failed — next call may re-upload
                logger.LogWarning(ex,
                    "Failed to store idempotency marker: CacheId={CacheId}, DocumentId={DocumentId}",
                    docCacheId, documentId);
            }

            logger.LogInformation(
                "Document persisted to SPE: DocumentId={DocumentId}, SpeFileId={SpeFileId}, " +
                "Filename={Filename}, SizeBytes={SizeBytes}, SessionId={SessionId}",
                documentId, uploadResult.Id, filename, binaryContent.Length, sessionId);

            return Results.Created(
                uri: $"/api/ai/chat/sessions/{sessionId}/documents/{documentId}/persist",
                value: speResponse);
        }
        catch (InvalidOperationException ex)
        {
            logger.LogError(ex,
                "SPE persist failed: container resolution error for DocumentId={DocumentId}, SessionId={SessionId}",
                documentId, sessionId);

            return Results.Problem(
                statusCode: 422,
                title: "Unprocessable Entity",
                detail: ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "SPE persist failed: unexpected error for DocumentId={DocumentId}, SessionId={SessionId}",
                documentId, sessionId);

            return Results.Problem(
                statusCode: 500,
                title: "Internal Server Error",
                detail: "An error occurred while persisting the document to SharePoint Embedded storage.");
        }
    }

    // =========================================================================
    // Event path (FR-P1-03, ai-architecture-redesign-r1 task 022)
    // =========================================================================

    /// <summary>
    /// Handler for <c>POST /api/ai/chat/sessions/{sessionId}/events/document-uploaded</c>.
    /// Thin SSE writer over <see cref="IEventRulesService.FireAsync"/> — no routing or
    /// bounds logic lives here (ADR-039: the Binding table routes; the Event Rules
    /// service enforces bounds server-side regardless of what the client sends).
    /// SSE probe-then-stream pattern mirrors <see cref="SummarizeSessionEndpoint"/>.
    /// </summary>
    private static async Task FireDocumentUploadedEventAsync(
        string sessionId,
        [Microsoft.AspNetCore.Mvc.FromBody] DocumentUploadedEventRequest? body,
        HttpContext httpContext,
        IEventRulesService eventRules,
        ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("Sprk.Bff.Api.Api.Ai.ChatDocumentEndpoints");
        var cancellationToken = httpContext.RequestAborted;
        var response = httpContext.Response;
        var correlationId = httpContext.TraceIdentifier;

        // ─── Pre-stream validation (ProblemDetails, ADR-019) ────────────────────────
        if (string.IsNullOrWhiteSpace(sessionId) || !Guid.TryParse(sessionId, out _))
        {
            await WriteEventProblemAsync(response, 400, "Bad Request",
                "'sessionId' must be a valid GUID.", "sessionId.invalid", correlationId, cancellationToken);
            return;
        }

        var tenantId = GetTenantIdClaim(httpContext);
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            await WriteEventProblemAsync(response, 401, "Unauthorized",
                "Tenant identity ('tid' claim) not found in authentication token.",
                "auth.tid-missing", correlationId, cancellationToken);
            return;
        }

        var userOid = GetUserOidClaim(httpContext);
        if (string.IsNullOrWhiteSpace(userOid))
        {
            await WriteEventProblemAsync(response, 401, "Unauthorized",
                "User identity ('oid' claim) not found in authentication token.",
                "auth.oid-missing", correlationId, cancellationToken);
            return;
        }

        var request = new SurfaceEventRequest(
            EventName: SurfaceEventNames.DocumentUploaded,
            TenantId: tenantId,
            SessionId: sessionId,
            UserOid: userOid,
            FileIds: body?.FileIds,
            TypedCommand: body?.TypedCommand,
            CorrelationId: correlationId);

        logger.LogInformation(
            "[EVENT-RULES] document_uploaded fired. tenant={TenantId} session={SessionId} oid={Oid} " +
            "fileIds={FileIdCount} typedCommand={HasTypedCommand} correlationId={CorrelationId}",
            tenantId, sessionId, userOid, body?.FileIds?.Count ?? 0,
            !string.IsNullOrWhiteSpace(body?.TypedCommand), correlationId);

        // ─── Probe the first item BEFORE setting SSE headers (early-failure → ProblemDetails)
        IAsyncEnumerator<ChatSseEvent>? enumerator = null;
        var hasFirst = false;
        ChatSseEvent first = default!;
        ExceptionDispatchInfo? earlyFailure = null;
        try
        {
            enumerator = eventRules.FireAsync(request, cancellationToken).GetAsyncEnumerator(cancellationToken);
            hasFirst = await enumerator.MoveNextAsync().ConfigureAwait(false);
            if (hasFirst)
            {
                first = enumerator.Current;
            }
        }
        catch (OperationCanceledException)
        {
            if (enumerator is not null)
            {
                try { await enumerator.DisposeAsync().ConfigureAwait(false); } catch { /* cleanup-tail */ }
            }
            return;
        }
        catch (Exception ex)
        {
            earlyFailure = ExceptionDispatchInfo.Capture(ex);
        }

        if (earlyFailure is not null)
        {
            if (enumerator is not null)
            {
                try { await enumerator.DisposeAsync().ConfigureAwait(false); } catch { /* cleanup-tail */ }
            }

            switch (earlyFailure.SourceException)
            {
                case FeatureDisabledException fde:
                    logger.LogDebug(
                        "[EVENT-RULES] Feature disabled. errorCode={ErrorCode} tenant={TenantId} session={SessionId}",
                        fde.ErrorCode, tenantId, sessionId);
                    await fde.AsFeatureDisabled503().ExecuteAsync(httpContext);
                    return;
                case InvalidOperationException ioe when ioe.Message.Contains("not found", StringComparison.OrdinalIgnoreCase):
                    await WriteEventProblemAsync(response, 404, "Not Found",
                        "The chat session was not found.", "event-rules.session-not-found",
                        correlationId, cancellationToken);
                    return;
                case SdapProblemException { Code: SessionPersistenceService.StoreUnavailableCode } unavailable:
                    logger.LogWarning(
                        "[EVENT-RULES] Session store unavailable. errorCode={ErrorCode} tenant={TenantId} session={SessionId}",
                        unavailable.Code, tenantId, sessionId);
                    await SessionOwnershipFilterExtensions.SessionStoreUnavailable(httpContext).ExecuteAsync(httpContext);
                    return;
                case ArgumentException:
                    logger.LogWarning(earlyFailure.SourceException,
                        "[EVENT-RULES] Request validation failed tenant={TenantId} session={SessionId}",
                        tenantId, sessionId);
                    await WriteEventProblemAsync(response, 400, "Bad Request",
                        "document_uploaded event request validation failed.",
                        "event-rules.invalid-request", correlationId, cancellationToken);
                    return;
                default:
                    logger.LogError(earlyFailure.SourceException,
                        "[EVENT-RULES] Event rule failed (pre-stream) tenant={TenantId} session={SessionId}",
                        tenantId, sessionId);
                    await WriteEventProblemAsync(response, 500, "Internal Server Error",
                        "Failed to start the event stream. See server logs for details.",
                        "event-rules.internal-error", correlationId, cancellationToken);
                    return;
            }
        }

        // ─── SSE headers + stream (matches SummarizeSessionEndpoint / ChatEndpoints) ──
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        response.Headers.Connection = "keep-alive";
        response.Headers["X-Accel-Buffering"] = "no";

        try
        {
            if (hasFirst)
            {
                await WriteEventSseAsync(response, first, cancellationToken);
            }
            while (enumerator is not null)
            {
                bool moveNext;
                try
                {
                    moveNext = await enumerator.MoveNextAsync().ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // Never let the SSE stream die without a terminal marker.
                    logger.LogError(ex,
                        "[EVENT-RULES] Mid-stream exception tenant={TenantId} session={SessionId}",
                        tenantId, sessionId);
                    try
                    {
                        await WriteEventSseAsync(response,
                            new ChatSseEvent("error", "The automatic analysis stream was interrupted."),
                            CancellationToken.None);
                    }
                    catch { /* response may be unwritable */ }
                    break;
                }

                if (!moveNext) break;
                await WriteEventSseAsync(response, enumerator.Current, cancellationToken);
            }
        }
        finally
        {
            if (enumerator is not null)
            {
                try { await enumerator.DisposeAsync().ConfigureAwait(false); } catch { /* cleanup-tail */ }
            }
        }
    }

    /// <summary>GET handler — the caller's Event-path opt-out state.</summary>
    private static async Task<IResult> GetEventRulesOptOutAsync(
        HttpContext httpContext,
        IEventPathUserState userState)
    {
        var tenantId = GetTenantIdClaim(httpContext);
        var userOid = GetUserOidClaim(httpContext);
        if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(userOid))
        {
            return Results.Problem(statusCode: 401, title: "Unauthorized",
                detail: "Tenant or user identity not found in token claims");
        }

        var optedOut = await userState.IsOptedOutAsync(tenantId, userOid, httpContext.RequestAborted);
        return Results.Ok(new EventRulesOptOutResponse(optedOut));
    }

    /// <summary>PUT handler — sets the caller's Event-path opt-out state.</summary>
    private static async Task<IResult> SetEventRulesOptOutAsync(
        [Microsoft.AspNetCore.Mvc.FromBody] EventRulesOptOutRequest? body,
        HttpContext httpContext,
        IEventPathUserState userState)
    {
        if (body is null)
        {
            return Results.Problem(statusCode: 400, title: "Bad Request",
                detail: "Request body { optedOut: boolean } is required.");
        }

        var tenantId = GetTenantIdClaim(httpContext);
        var userOid = GetUserOidClaim(httpContext);
        if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(userOid))
        {
            return Results.Problem(statusCode: 401, title: "Unauthorized",
                detail: "Tenant or user identity not found in token claims");
        }

        await userState.SetOptOutAsync(tenantId, userOid, body.OptedOut, httpContext.RequestAborted);
        return Results.Ok(new EventRulesOptOutResponse(body.OptedOut));
    }

    /// <summary>Tenant claim extraction — same dual-form pattern as UploadDocumentAsync.</summary>
    private static string? GetTenantIdClaim(HttpContext httpContext) =>
        TenantResolution.ResolveTenantId(httpContext.User);

    /// <summary>User oid claim extraction — same dual-form pattern as SummarizeSessionEndpoint.</summary>
    private static string? GetUserOidClaim(HttpContext httpContext) =>
        CallerResolution.ResolveObjectId(httpContext.User);

    /// <summary>SSE frame writer — <c>data: {json}\n\n</c>, camelCase (chat wire format).</summary>
    private static async Task WriteEventSseAsync(
        HttpResponse response, ChatSseEvent sseEvent, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(sseEvent, EventSseJsonOptions);
        await response.WriteAsync($"data: {json}\n\n", cancellationToken).ConfigureAwait(false);
        await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Pre-stream ProblemDetails writer (ADR-019: stable errorCode + correlationId).</summary>
    private static async Task WriteEventProblemAsync(
        HttpResponse response, int statusCode, string title, string detail,
        string errorCode, string correlationId, CancellationToken cancellationToken)
    {
        response.StatusCode = statusCode;
        response.ContentType = "application/problem+json";
        var json = JsonSerializer.Serialize(
            new { title, status = statusCode, detail, errorCode, correlationId },
            EventSseJsonOptions);
        await response.WriteAsync(json, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>CamelCase + omit-null options for the event SSE wire format.</summary>
    private static readonly JsonSerializerOptions EventSseJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    // =========================================================================
    // Private Helpers
    // =========================================================================

    /// <summary>
    /// Resolves the SPE container ID for file persistence.
    /// Uses the staging container from configuration as the upload destination.
    /// Same resolution strategy as <see cref="ChatWordExportEndpoints"/>.
    /// </summary>
    private static string? ResolveContainerId(ChatSession session, IConfiguration configuration)
    {
        // `session` is deliberately unread — it is NOT a container input on this path. Kept so callers keep
        // passing it and the surrounding logging stays coherent. Do not re-document this as record-scoped.
        _ = session;

        // The stamp's default container. (An optional staging container was read here first; no environment ever
        // configured it, and it was retired by customer-provisioning-orchestration-r1 task 227f.)
        return configuration["EmailProcessing:DefaultContainerId"];
    }
}

/// <summary>
/// Internal metadata record for uploaded documents stored alongside the extracted text in Redis.
/// Used to recover document info when the session references the uploaded document.
/// </summary>
/// <param name="DocumentId">Generated GUID for the uploaded document.</param>
/// <param name="Filename">Original or user-supplied filename.</param>
/// <param name="TokenEstimate">Estimated token count of extracted text.</param>
/// <param name="WasTruncated">Whether the text exceeded the token budget.</param>
internal record UploadedDocumentMetadata(
    string DocumentId,
    string Filename,
    int TokenEstimate,
    bool WasTruncated);

/// <summary>
/// Request body for <c>POST /api/ai/chat/sessions/{sessionId}/documents/from-document</c>
/// (email-communication-intelligence-r2 task 064 E1c — ingest an archived email by reference).
/// </summary>
/// <param name="DocumentId">The sprk_document id of the archived email (.eml, sprk_isemailarchive=true). Optional when CommunicationId is supplied.</param>
/// <param name="CommunicationId">The sprk_communication id whose archived .eml to ingest (the reconciliation path — the grid shows communications). Optional when DocumentId is supplied.</param>
public record IngestArchiveRequest(string? DocumentId = null, string? CommunicationId = null);

/// <summary>
/// Response for the archive-ingest endpoint — the session-scoped file handle the wizard's
/// AI-prepopulate file leg fetches (GET .../sessions/{sessionId}/documents/{fileId}/content).
/// </summary>
/// <param name="SessionId">The chat session the archive was ingested into.</param>
/// <param name="FileId">The minted session document id (the fetch/content key).</param>
/// <param name="FileName">The .eml file name surfaced to the wizard.</param>
public record IngestArchiveResponse(string SessionId, string FileId, string FileName);

/// <summary>
/// Request body for <c>POST /api/ai/chat/sessions/{sessionId}/events/document-uploaded</c>
/// (FR-P1-03 Event path).
/// </summary>
/// <param name="FileIds">
/// The just-completed upload batch (session-file document ids, in upload order —
/// the first is the deterministic "top-1" for the bulk bound). Null/empty falls
/// back to the full session manifest.
/// </param>
/// <param name="TypedCommand">
/// Command text the user typed alongside the upload, if any. Non-empty triggers
/// the explicit-command supersede bound: the rule does not fire (the Text path
/// handles the command separately).
/// </param>
public sealed record DocumentUploadedEventRequest(
    IReadOnlyList<string>? FileIds = null,
    string? TypedCommand = null);

/// <summary>Request body for <c>PUT /api/ai/chat/event-rules/opt-out</c>.</summary>
public sealed record EventRulesOptOutRequest(bool OptedOut);

/// <summary>Response body for the Event-path opt-out routes.</summary>
public sealed record EventRulesOptOutResponse(bool OptedOut);
