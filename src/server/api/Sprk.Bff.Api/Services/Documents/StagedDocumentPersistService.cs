using System.Runtime.InteropServices;
using System.Text.Json;
using Spaarke.Core.Auth;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Documents;

/// <summary>
/// spaarkeai-mcp-bff-api-r3 task 022 (spec FR-06 c/f, FR-12): saves ONE file the server holds (a file staged in a Copilot draft)
/// to an existing matter or project AS THE SIGNED-IN CALLER, exactly as the Console Create wizard's upload pipeline
/// (<c>EntityCreationService.uploadAndCreateDocuments</c>) does through three routes, here composed on the server:
/// <list type="number">
/// <item>the record route's decision on the target record (<see cref="RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync"/>,
/// <c>entity.associate_document</c>), then the record-keyed upload of <c>PUT /api/obo/records/{entity}/{id}/files/{name}</c>: the
/// container from <see cref="RecordContainerResolver.ResolveForRecordAsync(string, Guid, CancellationToken)"/> (a secure record with
/// no container fails closed), an app-only <see cref="SpeFileStore"/> upload that never replaces a same-named file, and
/// <see cref="UploadAttribution"/> recording the caller as its uploader (the file is removed again when that cannot be recorded);</item>
/// <item>the <c>sprk_document</c> row through <see cref="RecordCreationService"/> with the child-records route's request shape
/// (<c>POST /api/v1/child-records/sprk_document</c>);</item>
/// <item>the attach of <c>POST /api/v1/documents/{id}/file</c>: Write on the row as the caller
/// (<see cref="InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync"/>, what that route's <c>DocumentAuthorizationFilter("write")</c>
/// decides), then <see cref="DocumentContainerRelocator.AttachFileAsync"/> with the caller's oid, tenant and modifier person, then
/// the route's own index enqueue (<see cref="DataverseDocumentsEndpoints.EnqueueAttachedFileIndexingAsync"/>);</item>
/// <item>the Document Profile job of <c>POST /api/documents/{id}/analyze</c> (<see cref="DocumentOperationsEndpoints.BuildDocumentProfileJob"/>).</item>
/// </list>
/// </summary>
/// <remarks>
/// <para><b>The request (owner decision 2026-12-12, option A).</b> <see cref="SaveAsync"/> takes the CURRENT request's
/// <see cref="HttpContext"/> as an explicit argument and passes it, unchanged, to the existing checks that read the caller from it
/// (the record decision, the document narrowing, the modifier person), as <c>EventsCapability</c> and <c>ListDocumentsTool</c> do
/// for MCP tools. It is never stored, captured by anything that outlives the call, or used after the call returns: everything,
/// including the cleanups, is awaited inside it. This replaces the POML's "no HttpContext" line. The caller's oid and tenant also
/// arrive explicitly (the draft is keyed by them) and must be the request's own caller, or nothing is done.</para>
/// <para><b>Failure semantics (task 026 / 043).</b> Never throws to the tool (only the caller's own cancellation, before the upload
/// has stored the file, propagates): every step that fails returns a <see cref="StagedDocumentSaveResult"/> with a stable warning
/// code from <see cref="StagedDocumentSaveCodes"/>. A row whose file could not be attached is deleted again AS THE CALLER, best
/// effort, as the wizard's <c>_deleteUnattachedDocument</c> does (<c>Xrm.WebApi.deleteRecord</c>). Unlike the wizard, the file this
/// call uploaded is removed again too when no document keeps it (app-only, best effort; it is the item this call created under
/// <c>conflictBehavior=rename</c>, so it is never another person's file): a file left behind would belong to no document. An index or profile job that is not queued keeps the saved
/// document and reports a warning (the index enqueue also bells the uploader, as the attach route does).</para>
/// <para><b>Cancellation.</b> Once the upload has stored the file, the call's cancellation no longer applies: the attribution, the
/// row, the attach, the cleanups and the queueing run to a defined outcome, each bounded by its own client's timeout. A cancelled
/// call therefore never leaves a row without its file, nor a saved document whose id it did not return.</para>
/// <para><b>One save at a time per request.</b> The steps write the request's <see cref="HttpContext.Items"/> (the create's access
/// window), so the saves of one tool call run one after another, never concurrently on one <see cref="HttpContext"/>.</para>
/// <para><b>Logs (ADR-015, NFR-05).</b> Document id, sizes, outcome codes, exception TYPES and the correlation id only — never the
/// file name or content, and never an exception's message (a Graph name collision names the file in it).</para>
/// <para><b>Component Justification (CLAUDE.md §11).</b> (1) Existing — the wizard's server components named above, each called,
/// none copied; the chat persist endpoint (<c>ChatDocumentEndpoints.PersistDocumentAsync</c>) uploads to a staging container and
/// creates no document, so it is not the reuse target (notes/decisions.md, task 022). (2) Extension — no single component does the
/// four steps for bytes the server holds; today the browser orchestrates them across three routes. (3) Cost of doing nothing — a
/// file staged in Copilot cannot be saved as a document on the new or updated record (FR-06 c/f, FR-12). One concrete Scoped
/// registration, no interface (ADR-010).</para>
/// </remarks>
internal sealed class StagedDocumentPersistService
{
    /// <summary>The <c>Source</c> tag of the Document Profile job this service queues (telemetry only).</summary>
    internal const string ProfileSource = "CopilotStagedDocumentSave";

    /// <summary>The narrowing's log label for the document Write gate.</summary>
    private const string NarrowingSurface = "staged-document-save:write";

    /// <summary>The tables a staged file can be saved to: (entity set, the <c>sprk_document</c> navigation property the wizard binds).</summary>
    private static readonly IReadOnlyDictionary<string, (string EntitySet, string DocumentNavigation)> Targets =
        new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            ["sprk_matter"] = ("sprk_matters", "sprk_Matter"),
            ["sprk_project"] = ("sprk_projects", "sprk_Project"),
        };

    private readonly CallerRecordAccessProbe _probe;
    private readonly RecordContainerResolver _containers;
    private readonly SpeFileStore _spe;
    private readonly UploadAttribution _attribution;
    private readonly RecordCreationService _recordCreation;
    private readonly IDataverseUserClient _user;
    private readonly AuthorizationService _authorization;
    private readonly DocumentContainerRelocator _relocator;
    private readonly IRelocatedFileIndexing _fileIndexing;
    private readonly IIdempotencyService _idempotency;
    private readonly NotificationService _notifications;
    private readonly JobSubmissionService _jobs;
    private readonly ICallerSystemUserResolver? _callerResolver;
    private readonly ILogger<StagedDocumentPersistService> _logger;

    public StagedDocumentPersistService(
        CallerRecordAccessProbe probe,
        RecordContainerResolver containers,
        SpeFileStore spe,
        UploadAttribution attribution,
        RecordCreationService recordCreation,
        IDataverseUserClient user,
        AuthorizationService authorization,
        DocumentContainerRelocator relocator,
        IRelocatedFileIndexing fileIndexing,
        IIdempotencyService idempotency,
        NotificationService notifications,
        JobSubmissionService jobs,
        ILogger<StagedDocumentPersistService> logger,
        // Optional, as on the attach route (#3677): absent -> the attach records no modifier person.
        ICallerSystemUserResolver? callerResolver = null)
    {
        _probe = probe;
        _containers = containers;
        _spe = spe;
        _attribution = attribution;
        _recordCreation = recordCreation;
        _user = user;
        _authorization = authorization;
        _relocator = relocator;
        _fileIndexing = fileIndexing;
        _idempotency = idempotency;
        _notifications = notifications;
        _jobs = jobs;
        _logger = logger;
        _callerResolver = callerResolver;
    }

    /// <summary>
    /// Saves <paramref name="request"/>'s file to its record as the caller of <paramref name="http"/> (see the class remarks).
    /// </summary>
    /// <param name="request">The file and the record it is saved to, with the caller's oid and tenant.</param>
    /// <param name="http">The CURRENT request (an MCP tool call); passed through to the existing checks, never kept.</param>
    /// <param name="ct">The caller's cancellation, which applies until the upload has stored the file (see the class remarks).</param>
    public async Task<StagedDocumentSaveResult> SaveAsync(
        StagedDocumentSaveRequest request, HttpContext http, CancellationToken ct)
    {
        // 0. The caller, before any Graph or Dataverse call: present, and the request's own (a draft of another caller is refused).
        if (!SameCaller(request, http, out var callerOid))
        {
            return Refuse(StagedDocumentSaveCodes.CallerRequired, request);
        }

        var table = (request.RecordTable ?? string.Empty).Trim().ToLowerInvariant();
        if (!Targets.TryGetValue(table, out var target)
            || request.RecordId == Guid.Empty
            || request.Content.IsEmpty
            || !IsSafeFileName(request.FileName))
        {
            return Refuse(StagedDocumentSaveCodes.InvalidRequest, request);
        }

        // The name the row carries and the file is stored under (the flat-upload-path rule: a validated single segment, so this only
        // trims). When another file already holds it, the store picks a free name; the row keeps this one and records the stored one.
        var uploadPath = SpeUploadPath.SanitizeFileName(request.FileName);

        // 1. The record route's decision on the target record, as the caller: no Read is the uniform not-found (another tenant's
        //    record is one the caller's token cannot read), Read without AppendTo is refused.
        var decision = await RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync(
            http, _probe, RecordRouteAccessAuthorizationFilter.AssociateContentOperation, target.EntitySet, request.RecordId, _logger, ct)
            .ConfigureAwait(false);
        switch (decision.Access)
        {
            case RecordRouteAccessAuthorizationFilter.RouteRecordAccess.Allowed:
                break;
            case RecordRouteAccessAuthorizationFilter.RouteRecordAccess.InsufficientRights:
                return Refuse(StagedDocumentSaveCodes.RecordAccessDenied, request);
            default:
                return Refuse(StagedDocumentSaveCodes.RecordNotFound, request);
        }

        // 2. The record-keyed upload (PUT /api/obo/records/...): the container is the RECORD's, never configuration or the caller's.
        //    From here on the call's cancellation no longer applies (class remarks): every later step runs to a defined outcome.
        ct.ThrowIfCancellationRequested();
        var upload = await UploadAsync(request, table, uploadPath, callerOid, ct).ConfigureAwait(false);
        if (upload.Failure is { } uploadFailure)
        {
            return Refuse(uploadFailure, request);
        }

        var settled = CancellationToken.None;
        var driveId = upload.DriveId!;
        var itemId = upload.ItemId!;

        // 3. The sprk_document row, through the ONE server create with the child-records route's request shape.
        var documentId = await CreateDocumentRowAsync(request, target, uploadPath, upload.StoredName!, http, callerOid, settled).ConfigureAwait(false);
        if (documentId.Failure is { } createFailure)
        {
            await DeleteUploadAsync(driveId, itemId, request.CorrelationId).ConfigureAwait(false);
            return Refuse(createFailure, request);
        }

        var document = documentId.Id!.Value;

        // 4. The attach (POST /api/v1/documents/{id}/file): Write on the row as the caller, then the relocator's own checks.
        var attached = await AttachAsync(request, document, driveId, itemId, http, callerOid, settled).ConfigureAwait(false);
        if (attached is null)
        {
            await DeleteUnattachedDocumentAsync(document, request.CorrelationId).ConfigureAwait(false);
            await DeleteUploadAsync(driveId, itemId, request.CorrelationId).ConfigureAwait(false);
            return Refuse(StagedDocumentSaveCodes.AttachRefused, request, document);
        }

        // 5. The index (the attach route's own enqueue, a first attach only) and the Document Profile (the analyze route's job).
        string? warning = null;
        if (!attached.AlreadyAttached
            && !await DataverseDocumentsEndpoints.EnqueueAttachedFileIndexingAsync(
                _fileIndexing, _idempotency, _notifications, document, attached, http, _logger).ConfigureAwait(false))
        {
            warning = StagedDocumentSaveCodes.IndexNotQueued;
        }

        if (!await QueueDocumentProfileAsync(document, request.CorrelationId, settled).ConfigureAwait(false))
        {
            warning ??= StagedDocumentSaveCodes.ProfileNotQueued;
        }

        _logger.LogInformation(
            "[STAGED-DOC-SAVE] saved document {DocumentId} ({SizeBytes} bytes) to a {Table}; warning={Warning}. CorrelationId: {CorrelationId}",
            document, request.Content.Length, table, warning ?? "none", request.CorrelationId);
        return new StagedDocumentSaveResult(document, warning);
    }

    /// <summary>The caller fields are present GUIDs and are the request's own caller (oid and tenant, both claim forms).</summary>
    private static bool SameCaller(StagedDocumentSaveRequest request, HttpContext http, out string callerOid)
    {
        callerOid = string.Empty;
        if (!Guid.TryParse(request.CallerObjectId, out var oid) || oid == Guid.Empty
            || !Guid.TryParse(request.TenantId, out var tenant) || tenant == Guid.Empty)
        {
            return false;
        }

        if (!Guid.TryParse(CallerResolution.ResolveObjectId(http.User), out var requestOid) || requestOid != oid
            || !Guid.TryParse(TenantResolution.ResolveTenantId(http.User), out var requestTenant) || requestTenant != tenant)
        {
            return false;
        }

        callerOid = oid.ToString("D");
        return true;
    }

    /// <summary>The OBO upload route's own path rule (<see cref="OBOEndpoints.ValidatePathForOBO"/>), for ONE name: no folder. Also asked when a
    /// file is staged (<c>RecordToolSupport.CheckFiles</c>), so a name refused here never reaches a commit that has created its record.</summary>
    internal static bool IsSafeFileName(string? fileName) =>
        fileName is not null && !fileName.Contains('/') && OBOEndpoints.ValidatePathForOBO(fileName).ok;

    /// <summary>
    /// The index of the first file that would be stored under the same name as an earlier one of the set (as the save names it:
    /// <see cref="SpeUploadPath.SanitizeFileName"/>; SharePoint ignores case), or -1. Two documents of one save with the same
    /// name could not be told apart on the record.
    /// </summary>
    internal static int FirstRepeatedName(IReadOnlyList<string> fileNames)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < fileNames.Count; i++)
        {
            if (!seen.Add(SpeUploadPath.SanitizeFileName(fileNames[i])))
            {
                return i;
            }
        }

        return -1;
    }

    private async Task<(string? DriveId, string? ItemId, string? StoredName, string? Failure)> UploadAsync(
        StagedDocumentSaveRequest request, string table, string uploadPath, string callerOid, CancellationToken ct)
    {
        ContainerDecision decision;
        try
        {
            // The two-argument overload: the non-secure default comes from the RECORD's own business unit (no fallback passed).
            decision = await _containers.ResolveForRecordAsync(table, request.RecordId, ct).ConfigureAwait(false);
        }
        catch (SdapProblemException refused)
        {
            // The resolver's refusals are the contract (secure_record_container_missing, ...): its code is the warning.
            return (null, null, null, refused.Code);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("[STAGED-DOC-SAVE] the record's container could not be resolved ({ExceptionType}). CorrelationId: {CorrelationId}",
                ex.GetType().Name, request.CorrelationId);
            return (null, null, null, StagedDocumentSaveCodes.ContainerUnresolved);
        }

        if (decision.Outcome == ContainerDecisionOutcome.Unresolved || decision.ContainerId is null)
        {
            return (null, null, null, StagedDocumentSaveCodes.ContainerUnresolved);
        }

        string driveId;
        FileHandleDto? item;
        try
        {
            driveId = await GraphCallScope.Run(
                () => _spe.ResolveDriveIdAsync(decision.ContainerId, ct), "staged.driveid.resolve").ConfigureAwait(false);

            // APP-ONLY, as the OBO route after its record decision; never replaces a same-named file: records of a
            // business unit share one flat container, so the name may belong to ANOTHER record's file. Both are kept (GitHub #4623).
            // Known limit: when Graph stores the file but answers 5xx, the client's own re-send stores a second copy under a free name and the
            // first belongs to no document. The user's file is still saved, which a refusal of the re-send would not do.
            // The draft's own buffer, not a copy (up to 10 MB per file).
            using var content = MemoryMarshal.TryGetArray(request.Content, out var buffer)
                ? new MemoryStream(buffer.Array!, buffer.Offset, buffer.Count, writable: false)
                : new MemoryStream(request.Content.ToArray(), writable: false);
            item = await GraphCallScope.Run(
                () => _spe.UploadSmallAsync(driveId, uploadPath, content, ConflictBehavior.Rename, ct), "staged.upload.small")
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Type and status only: a name collision's message names the file (UploadSessionManager).
            _logger.LogWarning("[STAGED-DOC-SAVE] upload failed ({ExceptionType}, {Status}). CorrelationId: {CorrelationId}",
                ex.GetType().Name, (ex as SpaarkeStorageException)?.StatusCode, request.CorrelationId);
            return (null, null, null, (ex as SpaarkeStorageException)?.StatusCode == StatusCodes.Status409Conflict
                ? StagedDocumentSaveCodes.FileNameTaken
                : StagedDocumentSaveCodes.UploadFailed);
        }

        if (item is null || string.IsNullOrWhiteSpace(item.Id))
        {
            return (null, null, null, StagedDocumentSaveCodes.UploadFailed);
        }

        // The upload is app-only, so Graph records the APPLICATION as its creator: record who it was for, so the attach accepts it
        // for THIS caller and nobody else (OBOEndpoints.TryRecordUploadAsync). A file nobody can attach is removed again.
        try
        {
            // The file is stored: from here the call's cancellation no longer applies (class remarks).
            await _attribution.RecordItemAsync(request.TenantId, callerOid, driveId, item.Id, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError("[STAGED-DOC-SAVE] upload attribution could not be recorded ({ExceptionType}); removing the upload. "
                + "CorrelationId: {CorrelationId}", ex.GetType().Name, request.CorrelationId);
            await DeleteUploadAsync(driveId, item.Id, request.CorrelationId).ConfigureAwait(false);
            return (null, null, null, StagedDocumentSaveCodes.AttributionUnavailable);
        }

        return (driveId, item.Id, string.IsNullOrWhiteSpace(item.Name) ? uploadPath : item.Name, null);
    }

    /// <summary>
    /// Removes the item THIS call uploaded (by the id the upload returned, under <c>conflictBehavior=rename</c>, so never another person's file) when no document keeps
    /// it: an unattributed upload nobody can attach, or one whose row was not created or not attached. Best effort, never throws.
    /// </summary>
    private async Task DeleteUploadAsync(string driveId, string itemId, string correlationId)
    {
        try
        {
            // CancellationToken.None: the cleanup is not cut short by the call it follows (as the OBO route's).
            if (!await _spe.DeleteFileAsync(driveId, itemId, CancellationToken.None).ConfigureAwait(false))
            {
                _logger.LogWarning("[STAGED-DOC-SAVE] the upload {ItemId} no document keeps could not be deleted (not found). CorrelationId: {CorrelationId}",
                    itemId, correlationId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[STAGED-DOC-SAVE] the upload {ItemId} no document keeps could not be deleted ({ExceptionType}); it is an "
                + "orphan in the record's container. CorrelationId: {CorrelationId}", itemId, ex.GetType().Name, correlationId);
        }
    }

    private async Task<(Guid? Id, string? Failure)> CreateDocumentRowAsync(
        StagedDocumentSaveRequest request, (string EntitySet, string DocumentNavigation) target, string uploadPath, string storedName, HttpContext http,
        string callerOid, CancellationToken ct)
    {
        // The wizard's body (EntityCreationService._createAndAttachDocument): the user's name, the stored file name and size, and the parent bind.
        // No pointer: the attach writes it.
        var body = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["sprk_documentname"] = uploadPath,
            ["sprk_filename"] = storedName,
            ["sprk_filesize"] = request.Content.Length,
            [$"{target.DocumentNavigation}@odata.bind"] = $"/{target.EntitySet}({request.RecordId:D})",
        });

        try
        {
            // As the child-records route builds it (ChildRecordEndpoints.CreateAsync): its access window and the caller's own client
            // and oid. The route's request-scoped read memos (ISS-010) are the routes' alone; one create per save keeps the per-create
            // memo. sprk_document infers no field-mapping source and asks no secure intent.
            using var createWindow = await ChildRecordEndpoints.OpenCreateAccessWindowAsync(_user, http, _logger, ct).ConfigureAwait(false);
            var outcome = await _recordCreation.CreateAsync(
                    new RecordCreationRequest("sprk_document", new RecordCreationPayload.WebApi(body))
                    {
                        CorrelationId = request.CorrelationId,
                        AccessWindowClosedAtWrite = createWindow,
                    },
                    RecordCreationPrincipal.ForCaller(
                        Sprk.Bff.Api.Services.Signals.DecisionAccessWindow.Of(http)?.CallerClient(_user) ?? _user, Guid.Parse(callerOid)),
                    ct)
                .ConfigureAwait(false);

            if (outcome.Refusal is { } refusal)
            {
                _logger.LogWarning(
                    "[STAGED-DOC-SAVE] document create refused: {Kind} {Code}. CorrelationId: {CorrelationId}",
                    refusal.Kind, refusal.Code, request.CorrelationId);
                return (null, StagedDocumentSaveCodes.DocumentCreateRefused);
            }

            return outcome.CreatedId is { } id ? (id, null) : (null, StagedDocumentSaveCodes.DocumentCreateRefused);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Type only: a Dataverse error can echo the body, which carries the file name.
            _logger.LogError("[STAGED-DOC-SAVE] document create failed ({ExceptionType}). CorrelationId: {CorrelationId}",
                ex.GetType().Name, request.CorrelationId);
            return (null, StagedDocumentSaveCodes.DocumentCreateRefused);
        }
    }

    /// <summary>The attach route's checks and stamp; <see langword="null"/> for any refusal or fault (nothing attached).</summary>
    private async Task<PointerAttachResult?> AttachAsync(
        StagedDocumentSaveRequest request, Guid document, string driveId, string itemId, HttpContext http, string callerOid,
        CancellationToken ct)
    {
        try
        {
            // The route's DocumentAuthorizationFilter("write"): the caller's own rights on the row, then the external narrowing —
            // through THE helper every document-resource decision outside that filter uses.
            var write = await InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync(
                    http, _authorization, callerOid, [document], "write", TokenHelper.ExtractBearerTokenOrNull(http), NarrowingSurface,
                    _logger, ct)
                .ConfigureAwait(false);
            if (!write.IsAllowed)
            {
                _logger.LogWarning("[STAGED-DOC-SAVE] document {DocumentId}: Write refused ({Reason}). CorrelationId: {CorrelationId}",
                    document, write.ReasonCode, request.CorrelationId);
                return null;
            }

            var modifier = await DocumentModifierPerson.ResolveAsync(_callerResolver, http.User, _logger, ct).ConfigureAwait(false);
            var result = await _relocator.AttachFileAsync(
                    document, callerOid, driveId, itemId, ct, callerTenantId: request.TenantId, callerSystemUserId: modifier)
                .ConfigureAwait(false);
            if (result.Outcome != PointerAttachOutcome.Attached)
            {
                _logger.LogWarning("[STAGED-DOC-SAVE] document {DocumentId}: attach refused ({Outcome}). CorrelationId: {CorrelationId}",
                    document, result.Outcome, request.CorrelationId);
                return null;
            }

            return result;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError("[STAGED-DOC-SAVE] document {DocumentId}: attach failed ({ExceptionType}). CorrelationId: {CorrelationId}",
                document, ex.GetType().Name, request.CorrelationId);
            return null;
        }
    }

    /// <summary>
    /// The wizard's <c>_deleteUnattachedDocument</c>: the row whose file could not be attached is deleted AS THE CALLER, best effort
    /// (never throws; the attach failure is what is reported). Not cut short by the call's cancellation.
    /// </summary>
    private async Task DeleteUnattachedDocumentAsync(Guid document, string correlationId)
    {
        // 048 fix 2 (D-204): a generic delete asks the writer-only refusal; sprk_document is not one, so this never refuses.
        if (RecordTableRules.RefuseWriterOnlyTableDelete("sprk_document") is not null)
        {
            return;
        }

        try
        {
            var deleted = await _user.DeleteAsync($"sprk_documents({document:D})", CancellationToken.None).ConfigureAwait(false);
            if (!deleted.IsSuccess)
            {
                _logger.LogWarning("[STAGED-DOC-SAVE] document {DocumentId} whose file was not attached could not be removed ({Status}). "
                    + "CorrelationId: {CorrelationId}", document, deleted.StatusCode, correlationId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("[STAGED-DOC-SAVE] document {DocumentId} whose file was not attached could not be removed ({ExceptionType}). "
                + "CorrelationId: {CorrelationId}", document, ex.GetType().Name, correlationId);
        }
    }

    private async Task<bool> QueueDocumentProfileAsync(Guid document, string correlationId, CancellationToken ct)
    {
        try
        {
            await _jobs.SubmitJobAsync(DocumentOperationsEndpoints.BuildDocumentProfileJob(document, correlationId, ProfileSource), ct)
                .ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("[STAGED-DOC-SAVE] document {DocumentId}: the Document Profile was not queued ({ExceptionType}). CorrelationId: {CorrelationId}",
                document, ex.GetType().Name, correlationId);
            return false;
        }
    }

    private StagedDocumentSaveResult Refuse(string code, StagedDocumentSaveRequest request, Guid? removedDocument = null)
    {
        _logger.LogWarning(
            "[STAGED-DOC-SAVE] not saved: {Code} ({SizeBytes} bytes; unattached document {DocumentId}). CorrelationId: {CorrelationId}",
            code, request.Content.Length, removedDocument, request.CorrelationId);
        return new StagedDocumentSaveResult(null, code);
    }
}

/// <summary>One staged file to save: the caller (oid, tenant), the record it is saved to, the file, and the call's correlation id.</summary>
/// <param name="TenantId">The caller's Entra tenant id (the draft's key); must be the request's own.</param>
/// <param name="CallerObjectId">The caller's Entra object id (the draft's key); must be the request's own.</param>
/// <param name="RecordTable"><c>sprk_matter</c> or <c>sprk_project</c>.</param>
/// <param name="RecordId">The existing record the file is saved to.</param>
/// <param name="FileName">The file's name (one safe name segment, as the record-keyed upload route accepts). Never logged.</param>
/// <param name="Content">The file's bytes (the caller enforces the draft's size limits).</param>
/// <param name="CorrelationId">The tool call's correlation id (logs, the profile job).</param>
internal sealed record StagedDocumentSaveRequest(
    string TenantId,
    string CallerObjectId,
    string RecordTable,
    Guid RecordId,
    string FileName,
    ReadOnlyMemory<byte> Content,
    string CorrelationId);

/// <summary>
/// The outcome of <see cref="StagedDocumentPersistService.SaveAsync"/>: the saved document's id (null when nothing was saved) and a
/// warning code from <see cref="StagedDocumentSaveCodes"/> (null when everything was queued). A saved document may carry a warning
/// (its index or profile was not queued).
/// </summary>
internal sealed record StagedDocumentSaveResult(Guid? DocumentId, string? WarningCode)
{
    /// <summary>The document exists with its file attached.</summary>
    public bool Saved => DocumentId is not null;
}

/// <summary>The stable warning codes of <see cref="StagedDocumentPersistService"/> (a container refusal carries the resolver's own code).</summary>
internal static class StagedDocumentSaveCodes
{
    /// <summary>No caller oid or tenant, or not the request's own caller: nothing was read or written.</summary>
    internal const string CallerRequired = "staged_document.caller_required";

    /// <summary>The table is not a matter or project, the record id is empty, the file is empty or its name is not a safe name.</summary>
    internal const string InvalidRequest = "staged_document.invalid_request";

    /// <summary>The caller cannot read the record (or it does not exist): the record route's uniform not-found.</summary>
    internal const string RecordNotFound = "staged_document.record_not_found";

    /// <summary>The caller can read the record but may not add content to it (no AppendTo).</summary>
    internal const string RecordAccessDenied = "staged_document.record_access_denied";

    /// <summary>The record's container could not be derived (no business-unit container, or the derivation faulted).</summary>
    internal const string ContainerUnresolved = "staged_document.container_unresolved";

    /// <summary>The store refused the name although the upload asks it to pick a free one (an upload never replaces a file).</summary>
    internal const string FileNameTaken = "staged_document.file_name_taken";

    /// <summary>The upload to SharePoint Embedded failed.</summary>
    internal const string UploadFailed = "staged_document.upload_failed";

    /// <summary>The upload could not be recorded as the caller's; it was removed again.</summary>
    internal const string AttributionUnavailable = "staged_document.attribution_unavailable";

    /// <summary>The document row was not created (refused or failed); the uploaded file was removed again.</summary>
    internal const string DocumentCreateRefused = "staged_document.document_create_refused";

    /// <summary>The file was not attached to the row (Write refused, or an attach check refused); the row and the file were removed again.</summary>
    internal const string AttachRefused = "staged_document.attach_refused";

    /// <summary>Saved, but its search index was not queued (the uploader is belled, as by the attach route).</summary>
    internal const string IndexNotQueued = "staged_document.index_not_queued";

    /// <summary>Saved, but its Document Profile was not queued.</summary>
    internal const string ProfileNotQueued = "staged_document.profile_not_queued";
}
