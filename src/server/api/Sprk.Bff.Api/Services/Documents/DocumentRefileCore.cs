using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Documents;

/// <summary>
/// The ONE document re-file sequence (spaarkeai-word-add-in-r1 task 159; uac-r2 review 2026-12-04, M2 / R2-M1): every
/// change to what a <c>sprk_document</c> is filed under runs, in this order, (1) AppendTo on every new parent, asked as the
/// caller; (2) whether the document is isolated BEFORE it moves; (3) <see cref="IRecordOwnershipResolver.ReparentAsync"/>
/// with the caller's F3 rights (<see cref="RecordReparent.SecureExitCaller"/>), which runs the write; (4) the core-ancestor
/// re-stamp of what is filed under the document (<see cref="CoreAncestorRestamper.AfterWriteAsync"/>); (5) the step after a
/// re-file (<see cref="SecureChildReconciler.AfterRefileAsync(string, Guid, Func{Task{bool}}, RefileThreadStep, SecureRemovalCaller?, RecordOwnerResolution?, CancellationToken)"/>).
/// A change that files the document under nothing new is a plain write, then the re-stamp (steps 1–3 and 5 do not run).
/// </summary>
/// <remarks>
/// <para><b>Moved, not copied.</b> The sequence is the one <c>PUT /api/v1/documents/{id}</c> ran inline
/// (<c>DataverseDocumentsEndpoints</c>), with the same arguments and the same cancellation tokens; the route now calls this
/// and maps the outcome to the same responses. <c>DocumentReparentSingleCoreGuardTests</c> fails on any other
/// <c>ReparentAsync</c> of <c>sprk_document</c>.</para>
/// <para><b>Authorization.</b> The route's own filter (Write on the document) stays at the endpoint (ADR-008). This class
/// is handed the caller (<see cref="DocumentRefileCaller"/>); it never makes one up.</para>
/// <para><b>Not registered in DI</b> (ADR-010): the route builds it from the services it already injects.</para>
/// <para>Component Justification (CLAUDE.md §11): (1) Existing — the sequence existed only inline in the PUT route; no
/// service owned it. (2) Extension — the route's code is moved here, not copied; a second inline copy in the 144 mirror
/// would be a second re-file path (review P-B). (3) Cost of doing nothing — the mirror (task 154) and the delegated
/// document re-file (task 156) would re-file documents without the AppendTo check, the re-stamp and the after-re-file
/// step, leaving wrong owners, sharees or stamps on moved documents.</para>
/// </remarks>
public sealed class DocumentRefileCore
{
    /// <summary>The right filing a document under a record costs on that record: AppendTo (the key the record-keyed upload
    /// and Office save routes use).</summary>
    internal const string RefileTargetOperation = "entity.associate_document";

    private const string DocumentTable = "sprk_document";

    private readonly IRecordOwnershipResolver _ownership;
    private readonly CoreAncestorRestamper _restamper;
    private readonly SecureChildReconciler _children;
    private readonly ILogger _logger;

    public DocumentRefileCore(
        IRecordOwnershipResolver ownership, CoreAncestorRestamper restamper, SecureChildReconciler children, ILogger logger)
    {
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _restamper = restamper ?? throw new ArgumentNullException(nameof(restamper));
        _children = children ?? throw new ArgumentNullException(nameof(children));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Runs the sequence. <paramref name="ct"/> is the caller's (the request's) token: the AppendTo check, the isolation read
    /// and the reparent take it; the re-stamp and the step after the re-file run with <see cref="CancellationToken.None"/>
    /// once the change is written. A Dataverse fault, and <see cref="RecordOwnerUnsettledException"/>, propagate.
    /// </summary>
    public async Task<DocumentRefileOutcome> RefileAsync(DocumentRefileRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Caller);
        ArgumentNullException.ThrowIfNull(request.ParentChanges);
        ArgumentNullException.ThrowIfNull(request.WriteAsync);
        ArgumentNullException.ThrowIfNull(request.RestampColumns);

        var documentId = request.DocumentId;
        Func<Task<bool>>? refiledFromIsolation = null;
        RecordOwnerResolution? refiledBy = null;
        SecureRemovalCaller? secureExitCaller = null;

        if (request.ParentChanges.Count == 0)
        {
            await request.WriteAsync(CancellationToken.None);
        }
        else
        {
            // r2 (verifier items 7 and 8): filing the document under a record costs AppendTo on THAT record, asked AS THE
            // CALLER before anything is resolved or written — the route's Write filter covers the document only.
            var denial = await AuthorizeRefileTargetsAsync(request.Caller, documentId, request.ParentChanges, ct);
            if (denial is not null)
            {
                return DocumentRefileOutcome.TargetDenied(denial);
            }

            // Task 147 r1c: whether the document is isolated BEFORE it moves, so a move OUT of every secure record also takes
            // the secure record's mirrored shares off it and releases what is filed under it. A read fault is carried as
            // "unknown" (nothing is removed or released; logged).
            Exception? isolationReadFault = null;
            var isolatedBefore = false;
            try
            {
                isolatedBefore = await _children.IsSecureTeamOwnedAsync(DocumentTable, documentId, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                isolationReadFault = ex;
            }

            var reparent = await _ownership.ReparentAsync(
                new RecordReparent
                {
                    EntityLogicalName = DocumentTable,
                    RecordId = documentId,
                    ParentChanges = request.ParentChanges,
                    CallerObjectId = request.Caller.ObjectId,
                    CallerSystemUserId = request.Caller.ImpersonatedSystemUserId,
                    // Owner round 10 item 7 (task 146 c1): a change can move the document OUT of a secure root. The resolver
                    // asks THIS caller's F3 rights before anything is written; with no caller such a move is refused (held).
                    SecureExitCaller = secureExitCaller = request.Caller.SecureExitCaller(),
                },
                request.WriteAsync,
                ct);
            if (reparent.IsRefused)
            {
                return DocumentRefileOutcome.OwnerRefused(reparent);
            }

            // #2091: a change that moved none of the document's parents (ParentsUnchanged — a re-bind onto the record a
            // column already holds) is written, but is no re-file: no step after one.
            if (!reparent.ParentsUnchanged)
            {
                refiledBy = reparent;
                refiledFromIsolation = () => isolationReadFault is null
                    ? Task.FromResult(isolatedBefore)
                    : Task.FromException<bool>(isolationReadFault);
            }
        }

        // Task 156 (owner round 4 item 5, option b): a document re-filed to another matter / project / work assignment
        // re-stamps every to-do and analysis filed under it, in this same operation. Never thrown: a child that fails is
        // logged and the reconciliation job repairs it; the document's own update stands.
        await _restamper.AfterWriteAsync(DocumentTable, documentId, request.RestampColumns, CancellationToken.None);

        // Task 147 r1c (round 36), AFTER the re-stamp (the stamps on the analyses and to-dos under it are lookups the
        // ownership rule reads): the document's mirror and task 148's pass over everything filed under it.
        if (refiledFromIsolation is not null)
        {
            // #2143 round 7 (F1): the re-file hands the step its caller. #2159 slice 2: with the reparent's answer, so an F3
            // move from S1 to S2 records its file's release.
            await _children.AfterRefileAsync(
                DocumentTable, documentId, refiledFromIsolation, RefileThreadStep.Reconcile, secureExitCaller, refiledBy,
                CancellationToken.None);
        }

        return DocumentRefileOutcome.Written(refiledBy);
    }

    /// <summary>
    /// AppendTo (<see cref="RefileTargetOperation"/>) on every record the change files the document under, asked as the
    /// caller before the owner is resolved or anything is written (task 146 r2, verifier items 7 and 8). <c>null</c> when
    /// allowed; otherwise the deny reason code, which names no target. A cleared lookup (a <c>null</c> target) costs nothing.
    /// Fails closed: an unsupported type, an unanswerable question or a fault denies.
    /// </summary>
    /// <remarks>
    /// <para><b>Request caller.</b> As the PUT route always did: the caller's own rights through
    /// <see cref="Spaarke.Core.Auth.AuthorizationService.GetCallerRecordAccessAsync"/>; a parent that is itself a document
    /// takes the document path (task 188 round 4d, #2200) — AppendTo, then THE external document narrowing.</para>
    /// <para><b>Impersonated user.</b> AppendTo as that user (<see cref="IDataverseRecordShareService.GetPrincipalRightsAsync"/>).
    /// A parent DOCUMENT is denied: the external document narrowing needs the request, and an unanswerable question denies.</para>
    /// <para><b>No caller.</b> Only a target in the communication's stored filing
    /// (<see cref="DocumentRefileCaller.None"/>) is written without a check; any other target is denied.</para>
    /// </remarks>
    private async Task<string?> AuthorizeRefileTargetsAsync(
        DocumentRefileCaller caller,
        Guid documentId,
        IReadOnlyDictionary<string, EntityReference?> parentChanges,
        CancellationToken ct)
    {
        foreach (var (column, target) in parentChanges)
        {
            if (target is null)
                continue; // a clear files the document under nothing new: no AppendTo to ask

            var denyReason = caller.Kind switch
            {
                DocumentRefileCallerKind.Request => await AuthorizeAsRequestCallerAsync(caller, target, ct),
                DocumentRefileCallerKind.ImpersonatedUser => await AuthorizeAsImpersonatedUserAsync(caller, target, ct),
                _ => caller.IsStoredFiling(target) ? null : FinanceAuthorizationFilter.NoTargetReasonCode,
            };

            if (denyReason is not null)
            {
                _logger.LogWarning(
                    "Document re-file DENIED: caller may not file document {DocumentId} under {Column} → {Entity}({RecordId}) ({Reason})",
                    documentId, column, target.LogicalName, target.Id, denyReason);
                return denyReason;
            }
        }

        return null;
    }

    private async Task<string?> AuthorizeAsRequestCallerAsync(DocumentRefileCaller caller, EntityReference target, CancellationToken ct)
    {
        var httpContext = caller.HttpContext!;
        var authorization = caller.Authorization!;
        var userId = CallerResolution.ResolveObjectId(httpContext.User);
        var token = Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(httpContext);

        var entitySet = EntitySetOf(target);
        if (entitySet is null || string.IsNullOrEmpty(userId))
        {
            return FinanceAuthorizationFilter.NoTargetReasonCode;
        }

        try
        {
            if (string.Equals(entitySet, FinanceAuthorizationFilter.DocumentEntitySet, StringComparison.Ordinal))
            {
                // Task 188 round 4d (#2200): a parent DOCUMENT is decided on the document path — the caller's AppendTo, then
                // THE external document narrowing (one call; none for an internal systemuser). A parent the narrowing hides
                // denies with the reason a caller without AppendTo gets, so filing under it answers nothing about it.
                var decision = await InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync(
                    httpContext, authorization, userId, new[] { target.Id }, RefileTargetOperation, token,
                    "document-refile-target", _logger, ct);
                return decision.IsAllowed ? null : decision.ReasonCode;
            }

            var snapshot = await authorization.GetCallerRecordAccessAsync(userId, entitySet, target.Id, token, ct);
            return Spaarke.Core.Auth.OperationAccessPolicy.HasRequiredRights(snapshot.AccessRights, RefileTargetOperation)
                ? null
                : FinanceAuthorizationFilter.InsufficientRightsReasonCode;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Document re-file authorization faulted on {EntitySet}({RecordId}); denying", entitySet, target.Id);
            return FinanceAuthorizationFilter.SystemFailureReasonCode;
        }
    }

    private async Task<string?> AuthorizeAsImpersonatedUserAsync(DocumentRefileCaller caller, EntityReference target, CancellationToken ct)
    {
        var entitySet = EntitySetOf(target);
        if (entitySet is null
            || caller.ImpersonatedSystemUserId is not { } systemUserId || systemUserId == Guid.Empty
            || string.Equals(entitySet, FinanceAuthorizationFilter.DocumentEntitySet, StringComparison.Ordinal))
        {
            return FinanceAuthorizationFilter.NoTargetReasonCode;
        }

        try
        {
            if (caller.Access is not { } access)
            {
                throw new InvalidOperationException(
                    "No record-access seam was given, so the impersonated user's rights cannot be read.");
            }

            var rights = await access.GetPrincipalRightsAsync(systemUserId, entitySet, target.Id, ct);
            return Spaarke.Core.Auth.OperationAccessPolicy.HasRequiredRights(rights, RefileTargetOperation)
                ? null
                : FinanceAuthorizationFilter.InsufficientRightsReasonCode;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Document re-file authorization faulted on {EntitySet}({RecordId}); denying", entitySet, target.Id);
            return FinanceAuthorizationFilter.SystemFailureReasonCode;
        }
    }

    /// <summary>The Web API entity set AppendTo is asked on: the filter's map, else <c>sprk_documents</c> for a parent
    /// document; <c>null</c> for a table neither knows (denied).</summary>
    private static string? EntitySetOf(EntityReference target) =>
        EntityAccessFilter.TryResolveEntitySet(target.LogicalName, out var resolved)
            ? resolved
            : string.Equals(target.LogicalName, DocumentTable, StringComparison.OrdinalIgnoreCase)
                ? FinanceAuthorizationFilter.DocumentEntitySet
                : null;
}

/// <summary>One document re-file: which document, what it is filed under after the change (a <c>null</c> value clears a
/// lookup), who asks, and the write itself.</summary>
public sealed class DocumentRefileRequest
{
    public required Guid DocumentId { get; init; }

    /// <summary>Parent lookups the change writes, as <c>sprk_document</c> columns; a <c>null</c> value clears one. Empty: the
    /// change files the document under nothing new (a plain write, then the re-stamp).</summary>
    public required IReadOnlyDictionary<string, EntityReference?> ParentChanges { get; init; }

    public required DocumentRefileCaller Caller { get; init; }

    /// <summary>The document's own update. The reparent runs it between the owner decision and the owner assignment.</summary>
    public required Func<CancellationToken, Task> WriteAsync { get; init; }

    /// <summary>The columns the write sets, for <see cref="CoreAncestorRestamper.AfterWriteAsync"/>.</summary>
    public required IReadOnlyCollection<string> RestampColumns { get; init; }
}

/// <summary>Which of the three callers a re-file acts for (uac-r2 review R2-M1c).</summary>
public enum DocumentRefileCallerKind
{
    /// <summary>The signed-in caller of an HTTP request (the PUT route).</summary>
    Request,

    /// <summary>A user a writer acts as by impersonation.</summary>
    ImpersonatedUser,

    /// <summary>No person (an app-context writer).</summary>
    None,
}

/// <summary>
/// The person a document re-file acts for. Built by the writer from the caller it already has; the core asks AppendTo
/// and F3 of exactly this caller.
/// </summary>
public sealed class DocumentRefileCaller
{
    private readonly CallerRecordAccessProbe? _probe;
    private readonly IReadOnlyCollection<EntityReference> _storedFiling;

    private DocumentRefileCaller(
        DocumentRefileCallerKind kind, HttpContext? httpContext, Spaarke.Core.Auth.AuthorizationService? authorization,
        CallerRecordAccessProbe? probe, Guid? impersonatedSystemUserId, IDataverseRecordShareService? access,
        IReadOnlyCollection<EntityReference> storedFiling)
    {
        Kind = kind;
        HttpContext = httpContext;
        Authorization = authorization;
        _probe = probe;
        ImpersonatedSystemUserId = impersonatedSystemUserId;
        Access = access;
        _storedFiling = storedFiling;
    }

    public DocumentRefileCallerKind Kind { get; }

    internal HttpContext? HttpContext { get; }

    internal Spaarke.Core.Auth.AuthorizationService? Authorization { get; }

    internal Guid? ImpersonatedSystemUserId { get; }

    internal IDataverseRecordShareService? Access { get; }

    /// <summary>The request caller's Entra object id (the reparent's acting user); <c>null</c> for the other kinds.</summary>
    internal Guid? ObjectId =>
        Kind == DocumentRefileCallerKind.Request
        && Guid.TryParse(CallerResolution.ResolveObjectId(HttpContext!.User), out var objectId)
            ? objectId
            : null;

    /// <summary>The caller of an HTTP request: AppendTo through <paramref name="authorization"/> on their own token, F3
    /// through <paramref name="probe"/> (<see cref="SecureRemovalCaller.ForRequest"/>).</summary>
    public static DocumentRefileCaller ForRequest(
        HttpContext httpContext, Spaarke.Core.Auth.AuthorizationService authorization, CallerRecordAccessProbe probe)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(authorization);
        ArgumentNullException.ThrowIfNull(probe);
        return new(DocumentRefileCallerKind.Request, httpContext, authorization, probe, null, null, Array.Empty<EntityReference>());
    }

    /// <summary>A user the writer acts as by impersonation: AppendTo and F3 asked as that user through
    /// <paramref name="access"/> (<see cref="SecureRemovalCaller.ForImpersonatedUser"/>). A missing seam denies.</summary>
    public static DocumentRefileCaller ForImpersonatedUser(Guid systemUserId, IDataverseRecordShareService? access) =>
        new(DocumentRefileCallerKind.ImpersonatedUser, null, null, null, systemUserId, access, Array.Empty<EntityReference>());

    /// <summary>
    /// No person: only the targets in <paramref name="storedFiling"/> (the communication's stored filing the documents
    /// follow) are written without an AppendTo check, and a move out of a secure record is refused by the resolver (held,
    /// nothing written) because there is nobody whose F3 rights could be checked.
    /// </summary>
    public static DocumentRefileCaller None(IEnumerable<EntityReference> storedFiling)
    {
        ArgumentNullException.ThrowIfNull(storedFiling);
        return new(DocumentRefileCallerKind.None, null, null, null, null, null,
            storedFiling.Where(r => r is not null && r.Id != Guid.Empty).ToArray());
    }

    /// <summary>Whether <paramref name="target"/> is one of the stored-filing records (<see cref="None"/>).</summary>
    internal bool IsStoredFiling(EntityReference target) =>
        _storedFiling.Any(r => r.Id == target.Id
                               && string.Equals(r.LogicalName, target.LogicalName, StringComparison.OrdinalIgnoreCase));

    /// <summary>The F3 caller handed to the reparent and the step after it; <c>null</c> for no caller.</summary>
    internal SecureRemovalCaller? SecureExitCaller() => Kind switch
    {
        DocumentRefileCallerKind.Request => SecureRemovalCaller.ForRequest(_probe!, HttpContext!),
        DocumentRefileCallerKind.ImpersonatedUser => SecureRemovalCaller.ForImpersonatedUser(ImpersonatedSystemUserId!.Value, Access),
        _ => null,
    };
}

/// <summary>How a document re-file ended. Exactly one of: written, a target denied, or the owner refused.</summary>
public sealed record DocumentRefileOutcome
{
    private DocumentRefileOutcome()
    {
    }

    /// <summary>The deny reason code when the caller may not file the document under a target; nothing was written.</summary>
    public string? DeniedReasonCode { get; private init; }

    /// <summary>The reparent's refusal; nothing was written (a move out of a secure record with no caller is one).</summary>
    public RecordOwnerResolution? Refusal { get; private init; }

    /// <summary>The reparent's answer when the change re-filed the document (moved a parent); otherwise <c>null</c>.</summary>
    public RecordOwnerResolution? Refiled { get; private init; }

    public bool IsWritten => DeniedReasonCode is null && Refusal is null;

    internal static DocumentRefileOutcome TargetDenied(string reasonCode) => new() { DeniedReasonCode = reasonCode };

    internal static DocumentRefileOutcome OwnerRefused(RecordOwnerResolution refusal) => new() { Refusal = refusal };

    internal static DocumentRefileOutcome Written(RecordOwnerResolution? refiled) => new() { Refiled = refiled };
}
