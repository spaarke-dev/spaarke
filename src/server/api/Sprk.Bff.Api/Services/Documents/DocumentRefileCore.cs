using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Documents;

/// <summary>
/// The ONE document re-file sequence (spaarkeai-word-add-in-r1 task 159; uac-r2 review 2026-12-04, M2 / R2-M1): every
/// change to what a <c>sprk_document</c> is filed under runs, in this order, (1) AppendTo on every new parent, asked as the
/// caller; (2) whether the document is isolated BEFORE it moves; (3) <see cref="IRecordOwnershipResolver.ReparentAsync"/>
/// with the caller's F3 rights (<see cref="RecordReparent.SecureExitCaller"/>), which runs the write; (4) the core-ancestor
/// re-stamp of what is filed under the document (<see cref="CoreAncestorRestamper.AfterWriteAsync"/>); (5) the step after a
/// re-file (<see cref="SecureChildReconciler.AfterRefileAsync(string, Guid, Func{Task{bool}}, RefileThreadStep, SecureRemovalCaller?, RecordOwnerResolution?, CancellationToken)"/>).
/// Only a change with no parent lookup at all (<see cref="DocumentRefileRequest.ParentChanges"/> empty) is a plain write,
/// with <see cref="CancellationToken.None"/>, then the re-stamp (steps 1–3 and 5 do not run). A change that CLEARS a parent
/// lookup is a re-file: a cleared lookup names no record, so step 1 asks nothing for it, but steps 2–5 all run (the
/// reparent with the caller's F3 rights, and the step after the re-file).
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
    private const string CommunicationTable = "sprk_communication";
    private const string ParentDocumentColumn = "sprk_parentdocument";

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
    /// Runs the sequence. <paramref name="ct"/> is the caller's (the request's) token: the no-caller membership reads, the
    /// AppendTo check, the isolation read and the reparent take it. The plain write (a change with no parent lookup) runs
    /// with <see cref="CancellationToken.None"/>, as the PUT route always did; the re-stamp and the step after the re-file
    /// also run with <see cref="CancellationToken.None"/> once the change is written. A Dataverse fault, and
    /// <see cref="RecordOwnerUnsettledException"/>, propagate.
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

        // uac-r2 review of #3708, K1 (binding on task 154): every check below skips a CLEARED lookup, so what a caller may clear
        // is bounded here, before anything is read or written. No caller: only the columns the communication's filing maps to
        // (EmailDocumentFilingMap), a set value into its table's related column, or (option A, uac-r2 condition 1) into the
        // direct column of the communication's governing record as the writer read it (DocumentRefileCaller.FilingGoverning) and
        // only that record. No caller and an impersonated user: never sprk_parentdocument cleared (it makes the row an email
        // document of its communication).
        if (RefuseUnmappedChange(request.Caller, request.ParentChanges) is { } k1Column)
        {
            _logger.LogWarning(
                "Document re-file DENIED: document {DocumentId}: the change names {Column}, which a {Caller} re-file may not write (K1)",
                documentId, k1Column, request.Caller.Kind);
            return DocumentRefileOutcome.TargetDenied(FinanceAuthorizationFilter.NoTargetReasonCode);
        }

        // Task 159 fix round (review F2): with no caller, the communication's filing is READ here, never taken from the
        // writer — and only a document of that communication may be re-filed without a person at all.
        IReadOnlyCollection<EntityReference> storedFiling = Array.Empty<EntityReference>();
        EntityReference? storedGoverning = null;
        if (request.Caller.Kind == DocumentRefileCallerKind.None)
        {
            var (filing, governing, refusal) = await ReadCommunicationFilingAsync(request.Caller, documentId, ct);
            if (refusal is not null)
            {
                return DocumentRefileOutcome.TargetDenied(refusal);
            }

            storedFiling = filing;
            storedGoverning = governing;
        }

        if (request.ParentChanges.Count == 0)
        {
            await request.WriteAsync(CancellationToken.None);
        }
        else
        {
            // r2 (verifier items 7 and 8): filing the document under a record costs AppendTo on THAT record, asked AS THE
            // CALLER before anything is resolved or written — the route's Write filter covers the document only.
            var denial = await AuthorizeRefileTargetsAsync(
                request.Caller, storedFiling, storedGoverning, documentId, request.ParentChanges, ct);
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
                isolatedBefore = await _children.IsOwnedByFoundSecureTeamAsync(DocumentTable, documentId, request.LookupCache, ct);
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
                    // Task 154 (review R2-S5): a change that only moves records between columns without moving a parent in primary order.
                    ExpectParentsUnchanged = request.ExpectParentsUnchanged,
                    // Task 154: what a change that leaves the document filed under nothing does (DocumentRefileCaller.WhenUnfiled).
                    WhenUnfiled = request.Caller.WhenUnfiled,
                    LookupCache = request.LookupCache, // task 166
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
        // logged and the reconciliation job repairs it, unless its table is held back there; the document's own update stands.
        var restamp = await _restamper.AfterWriteAsync(DocumentTable, documentId, request.RestampColumns, CancellationToken.None);

        // Task 147 r1c (round 36), AFTER the re-stamp (the stamps on the analyses and to-dos under it are lookups the
        // ownership rule reads): the document's mirror and task 148's pass over everything filed under it.
        if (refiledFromIsolation is not null)
        {
            // #2143 round 7 (F1): the re-file hands the step its caller. #2159 slice 2: with the reparent's answer, so an F3
            // move from S1 to S2 records its file's release.
            await _children.AfterRefileAsync(
                DocumentTable, documentId, refiledFromIsolation, RefileThreadStep.Reconcile, secureExitCaller, refiledBy,
                CancellationToken.None, request.LookupCache, request.ParallelFamilyProbes, request.DeferredWalks,
                nothingFiledUnder: restamp.FoundNothingUnder(DocumentTable, documentId));
        }

        return DocumentRefileOutcome.Written(refiledBy);
    }

    /// <summary>
    /// Task 156 (uac-r2 G1): THE AppendTo question this core asks before a document's own re-file, asked for a re-file that is
    /// delegated to the document's communication (PUT on an email document): the same check, the same deny reason codes, so the
    /// delegated re-file's 403 cannot be told from the document's own. <c>null</c> when allowed; otherwise the deny reason code.
    /// Only a person's caller (<see cref="DocumentRefileCallerKind.Request"/> or <see cref="DocumentRefileCallerKind.ImpersonatedUser"/>)
    /// is asked; with no caller every target is denied (no stored filing is read here).
    /// </summary>
    internal Task<string?> AuthorizeTargetsAsync(
        DocumentRefileCaller caller, Guid documentId, IReadOnlyDictionary<string, EntityReference?> targets, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(targets);
        return AuthorizeRefileTargetsAsync(caller, Array.Empty<EntityReference>(), null, documentId, targets, ct);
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
    /// A parent DOCUMENT is denied without asking: an impersonated user can be a B2B guest flagged external, and filing
    /// under a document for such a user needs THE external document narrowing, which this caller cannot run (it has no
    /// request). Denying fails closed.</para>
    /// <para><b>No caller.</b> Only a target that is one of the communication's stored regarding records
    /// (<paramref name="storedFiling"/>, read by <see cref="ReadCommunicationFilingAsync"/>) is written without a check, and a
    /// direct column only when its target is the communication's governing record as that read names it
    /// (<paramref name="storedGoverning"/>, <c>EmailDocumentFilingMap.GoverningOf</c>; option A, uac-r2 condition 1); any other
    /// target is denied.</para>
    /// </remarks>
    private async Task<string?> AuthorizeRefileTargetsAsync(
        DocumentRefileCaller caller,
        IReadOnlyCollection<EntityReference> storedFiling,
        EntityReference? storedGoverning,
        Guid documentId,
        IReadOnlyDictionary<string, EntityReference?> parentChanges,
        CancellationToken ct)
    {
        foreach (var (column, target) in parentChanges)
        {
            // A cleared lookup names no record, so there is no AppendTo to ask. The clear is still a re-file: the reparent
            // (with the caller's F3 rights) and the step after the re-file run for it.
            if (target is null)
                continue;

            var denyReason = caller.Kind switch
            {
                DocumentRefileCallerKind.Request => await AuthorizeAsRequestCallerAsync(caller, target, ct),
                DocumentRefileCallerKind.ImpersonatedUser => await AuthorizeAsImpersonatedUserAsync(caller, target, ct),
                _ => IsStoredFiling(storedFiling, target)
                     && (!EmailDocumentFilingMap.IsDirectColumn(SecureRootInheritance.NormalizeColumn(column))
                         || IsStoredFiling(storedGoverning is null ? Array.Empty<EntityReference>() : [storedGoverning], target))
                    ? null
                    : FinanceAuthorizationFilter.NoTargetReasonCode,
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

    /// <summary>
    /// No caller (task 159 fix round, review F2): reads, app-only, whether the document is an email document of the caller's
    /// communication C, and C's stored regarding records. The document belongs to C when its own
    /// <c>sprk_relatedcommunication</c> is C, or when its <c>sprk_parentdocument</c> is an .eml (<c>sprk_isemailarchive</c>)
    /// whose <c>sprk_relatedcommunication</c> is C (review R2-S4). C's filing is THE shared reading of its typed regarding
    /// lookups (<see cref="EmailDocumentFilingMap.FilingOf"/> over <see cref="RegardingFieldMap.All"/>, the one the mirror reads
    /// too); which document column each maps to is task 154's. C's governing record is THE shared choice
    /// (<c>EmailDocumentFilingMap.GoverningOf</c>: the first record, primary first, that <c>DocumentAssociationMap</c> maps).
    /// Returns the filing and its governing record, or a deny reason: not C's document
    /// (<c>NoTarget</c>), or a read that faulted (<c>SystemFailure</c>). Fails closed.
    /// </summary>
    private async Task<(IReadOnlyCollection<EntityReference> Filing, EntityReference? Governing, string? Refusal)> ReadCommunicationFilingAsync(
        DocumentRefileCaller caller, Guid documentId, CancellationToken ct)
    {
        var communicationId = caller.CommunicationId;
        var dataverse = caller.AppOnlyDataverse!;
        try
        {
            // Task 156: THE reading of a document's communication, shared with the email-document write gate.
            var document = await dataverse.RetrieveAsync(
                DocumentTable, documentId, EmailDocumentCommunicationLink.DocumentColumns, ct);
            var belongs = EmailDocumentCommunicationLink.LinksTo(document, communicationId);
            if (!belongs && EmailDocumentCommunicationLink.ParentDocumentOf(document) is { } parentId)
            {
                var eml = await dataverse.RetrieveAsync(
                    DocumentTable, parentId, EmailDocumentCommunicationLink.ArchiveColumns, ct);
                belongs = EmailDocumentCommunicationLink.ArchiveCommunicationOf(eml) == communicationId;
            }

            if (!belongs)
            {
                _logger.LogWarning(
                    "Document re-file DENIED: document {DocumentId} is not an email document of communication {CommunicationId}; " +
                    "a re-file with no caller is refused", documentId, communicationId);
                return (Array.Empty<EntityReference>(), null, FinanceAuthorizationFilter.NoTargetReasonCode);
            }

            var communication = await dataverse.RetrieveAsync(
                CommunicationTable, communicationId,
                RegardingFieldMap.AllRegardingFields.Append(EmailDocumentFilingMap.RegardingRecordIdColumn).ToArray(), ct);
            return (EmailDocumentFilingMap.FilingOf(communication, RegardingFieldMap.All),
                EmailDocumentFilingMap.GoverningOf(communication, RegardingFieldMap.All),
                null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "Document re-file: whether document {DocumentId} belongs to communication {CommunicationId}, or that " +
                "communication's filing, could not be read; denying", documentId, communicationId);
            return (Array.Empty<EntityReference>(), null, FinanceAuthorizationFilter.SystemFailureReasonCode);
        }
    }

    /// <summary>
    /// K1 (uac-r2 review of #3708, binding on task 154): the first change <paramref name="caller"/> may not make, or
    /// <see langword="null"/>. With no caller, every column must be one the communication's filing maps to
    /// (<see cref="EmailDocumentFilingMap.OwnedColumns"/>): a related column set only to a record of its own table, and (option A,
    /// uac-r2 condition 1) a direct column set only to the communication's governing record as the writer read it
    /// (<see cref="DocumentRefileCaller.FilingGoverning"/>) — the direct column of that record's table, that record's table and
    /// id; with no governing record given, a direct column is only cleared. That each record is in the communication's stored
    /// filing, and a direct one its stored governing record (THE same <c>EmailDocumentFilingMap.GoverningOf</c>), is asked
    /// later, on the core's own read (<see cref="AuthorizeRefileTargetsAsync"/>). With no
    /// caller and with an impersonated user, <c>sprk_parentdocument</c> is never cleared. Keys are compared as columns
    /// (<c>@odata.bind</c> and <c>_x_value</c> spellings normalized). A request caller is not bounded here: the route's Write
    /// filter and AppendTo on each target decide it, as before.
    /// </summary>
    internal static string? RefuseUnmappedChange(
        DocumentRefileCaller caller, IReadOnlyDictionary<string, EntityReference?> parentChanges)
    {
        if (caller.Kind == DocumentRefileCallerKind.Request)
            return null;

        foreach (var (key, target) in parentChanges)
        {
            var column = SecureRootInheritance.NormalizeColumn(key);
            var clears = target is null || target.Id == Guid.Empty;
            if (clears && string.Equals(column, ParentDocumentColumn, StringComparison.OrdinalIgnoreCase))
                return column;

            if (caller.Kind != DocumentRefileCallerKind.None)
                continue;

            if (!EmailDocumentFilingMap.OwnedColumns.Contains(column, StringComparer.OrdinalIgnoreCase))
                return column;

            if (clears)
                continue;

            var allowed = EmailDocumentFilingMap.IsDirectColumn(column)
                ? IsGoverningDirectColumn(caller.FilingGoverning, column, target!)
                : string.Equals(EmailDocumentFilingMap.RelatedFieldFor(target!.LogicalName)?.LogicalName, column,
                    StringComparison.OrdinalIgnoreCase);
            if (!allowed)
                return column;
        }

        return null;
    }

    /// <summary>
    /// Option A (uac-r2 condition 1): whether setting the direct <paramref name="column"/> to <paramref name="target"/> writes the
    /// communication's governing record <paramref name="governing"/> into the direct column the mapping gives it — the column
    /// <see cref="EmailDocumentFilingMap.DirectFieldOfGoverning"/> names, a target of that record's table and its id. No governing
    /// record, or a governing event or contact (its mapped column is related, so nothing goes direct): never.
    /// </summary>
    private static bool IsGoverningDirectColumn(EntityReference? governing, string column, EntityReference target) =>
        governing is not null && governing.Id != Guid.Empty
        && EmailDocumentFilingMap.DirectFieldOfGoverning(governing) is { } direct
        && string.Equals(direct.LogicalName, column, StringComparison.OrdinalIgnoreCase)
        && string.Equals(target.LogicalName, governing.LogicalName, StringComparison.OrdinalIgnoreCase)
        && target.Id == governing.Id;

    /// <summary>Whether <paramref name="target"/> is one of <paramref name="storedFiling"/>: same table, same id.</summary>
    private static bool IsStoredFiling(IReadOnlyCollection<EntityReference> storedFiling, EntityReference target) =>
        storedFiling.Any(r => r.Id == target.Id
                              && string.Equals(r.LogicalName, target.LogicalName, StringComparison.OrdinalIgnoreCase));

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

    /// <summary>Parent lookups the change writes, as <c>sprk_document</c> columns; a <c>null</c> value clears one (still a
    /// re-file: the reparent, F3 and the step after the re-file run). Only when this is EMPTY is the change a plain write
    /// (with <see cref="CancellationToken.None"/>), then the re-stamp.</summary>
    public required IReadOnlyDictionary<string, EntityReference?> ParentChanges { get; init; }

    public required DocumentRefileCaller Caller { get; init; }

    /// <summary>The document's own update. The reparent runs it between the owner decision and the owner assignment.</summary>
    public required Func<CancellationToken, Task> WriteAsync { get; init; }

    /// <summary>The columns the write sets, for <see cref="CoreAncestorRestamper.AfterWriteAsync"/>.</summary>
    public required IReadOnlyCollection<string> RestampColumns { get; init; }

    /// <summary>
    /// Task 154 (uac-r2 review R2-S5): the change only moves records between a direct column and its related twin without
    /// changing the parents in primary order, so it must read as <see cref="RecordOwnerResolution.ParentsUnchanged"/>; the
    /// reparent refuses it (held, nothing written) when it would move a parent (<see cref="RecordReparent.ExpectParentsUnchanged"/>).
    /// <c>false</c>: an ordinary re-file.
    /// </summary>
    public bool ExpectParentsUnchanged { get; init; }

    /// <summary>
    /// Task 166: the configuration cache of the <c>PATCH /api/communications/{id}/filing</c> request whose mirror re-files this
    /// document (<see cref="RecordReparent.LookupCache"/>). <see langword="null"/> (the document PUT, the marker retry, the
    /// backfill, every other writer): every read is asked, as before.
    /// </summary>
    /// <remarks>A pass's cache is refused (<see cref="RecordOwnerLookupCache.RequireRequestScoped"/>).</remarks>
    internal RecordOwnerLookupCache? LookupCache
    {
        get;
        init => field = RecordOwnerLookupCache.RequireRequestScoped(value);
    }

    /// <summary>Task 166: <see cref="RecordReparent.ParallelFamilyProbes"/> for this document's own step after its re-file.</summary>
    internal bool ParallelFamilyProbes { get; init; }

    /// <summary>Task 166: <see cref="RecordReparent.DeferredWalks"/> of the same request. <see langword="null"/> (every other
    /// writer): the document's family is walked here, as before.</summary>
    internal DeferredFamilyWalks? DeferredWalks { get; init; }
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

    private readonly SecureRemovalCaller? _communicationRefiler;

    private DocumentRefileCaller(
        DocumentRefileCallerKind kind, HttpContext? httpContext, Spaarke.Core.Auth.AuthorizationService? authorization,
        CallerRecordAccessProbe? probe, Guid? impersonatedSystemUserId, IDataverseRecordShareService? access,
        Guid communicationId = default, IGenericEntityService? appOnlyDataverse = null,
        SecureRemovalCaller? communicationRefiler = null, EntityReference? filingGoverning = null)
    {
        Kind = kind;
        HttpContext = httpContext;
        Authorization = authorization;
        _probe = probe;
        ImpersonatedSystemUserId = impersonatedSystemUserId;
        Access = access;
        CommunicationId = communicationId;
        AppOnlyDataverse = appOnlyDataverse;
        _communicationRefiler = communicationRefiler;
        FilingGoverning = filingGoverning;
    }

    public DocumentRefileCallerKind Kind { get; }

    internal HttpContext? HttpContext { get; }

    internal Spaarke.Core.Auth.AuthorizationService? Authorization { get; }

    internal Guid? ImpersonatedSystemUserId { get; }

    internal IDataverseRecordShareService? Access { get; }

    /// <summary>No caller: the communication whose email documents the writer re-files (<see cref="None"/>).</summary>
    internal Guid CommunicationId { get; }

    /// <summary>No caller: the app-only reader the core reads the document and the communication's filing through.</summary>
    internal IGenericEntityService? AppOnlyDataverse { get; }

    /// <summary>
    /// No caller (option A, uac-r2 condition 1): the communication's GOVERNING record as the writer read it from the server
    /// (task 154's mirror: <c>EmailDocumentFilingMap.GoverningOf</c> on its own app-only read of the communication), never
    /// request input. The only record a direct column may be set to (<see cref="DocumentRefileCore.RefuseUnmappedChange"/>), and
    /// only when the mapping gives it a direct column (an event or a contact never takes one) and the core's own read of the
    /// communication names the same governing record through THE same choice. <c>null</c>: a direct column is only cleared.
    /// </summary>
    internal EntityReference? FilingGoverning { get; }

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
        return new(DocumentRefileCallerKind.Request, httpContext, authorization, probe, null, null);
    }

    /// <summary>A user the writer acts as by impersonation: AppendTo and F3 asked as that user through
    /// <paramref name="access"/> (<see cref="SecureRemovalCaller.ForImpersonatedUser"/>). A missing seam denies. An empty
    /// <paramref name="systemUserId"/> names nobody and is refused here (uac-r2 review of #3708, K2), as <see cref="None"/>
    /// refuses an empty communication.</summary>
    public static DocumentRefileCaller ForImpersonatedUser(Guid systemUserId, IDataverseRecordShareService? access)
    {
        if (systemUserId == Guid.Empty)
        {
            throw new ArgumentException("A re-file as an impersonated user names that user.", nameof(systemUserId));
        }

        return new(DocumentRefileCallerKind.ImpersonatedUser, null, null, null, systemUserId, access);
    }

    /// <summary>
    /// No person, re-filing an email document of communication <paramref name="communicationId"/> to that communication's
    /// filing. The core reads both through <paramref name="appOnlyDataverse"/>, never from the writer: it refuses a document
    /// that is not an email document of the communication, and writes without an AppendTo check only a target that is one
    /// of the communication's stored regarding records (any other target is denied). A move out of a secure record is
    /// refused by the resolver (held, nothing written) because there is nobody whose F3 rights could be checked, unless the
    /// re-file follows a person's re-file of the communication (<see cref="FollowingRefileBy"/>).
    /// <b>Limit (K2):</b> this cannot check that <paramref name="appOnlyDataverse"/> is the app-only seam; the writer's wiring
    /// (task 154's mirror) must pass the app-only <see cref="IGenericEntityService"/>.
    /// <b>Which documents</b> (uac-r2 gate F1): this core checks only that the document is the communication's and the targets
    /// are its stored records. Whether the document FOLLOWS the communication — every record it is filed to is one the
    /// communication was filed to before the move, and a person re-filing it may write it — is the writer's decision
    /// (<c>EmailDocumentFilingMirror.Follows</c>); a document filed on its own never reaches this core.
    /// </summary>
    /// <param name="filingGoverning">Option A: the communication's governing record as the writer read it from the server
    /// (<see cref="FilingGoverning"/>); <c>null</c> when it has none, and then no direct column is set.</param>
    public static DocumentRefileCaller None(
        Guid communicationId, IGenericEntityService appOnlyDataverse, EntityReference? filingGoverning = null)
    {
        ArgumentNullException.ThrowIfNull(appOnlyDataverse);
        if (communicationId == Guid.Empty)
        {
            throw new ArgumentException("A re-file with no caller names the communication whose documents it re-files.", nameof(communicationId));
        }

        return new(DocumentRefileCallerKind.None, null, null, null, null, null, communicationId, appOnlyDataverse,
            filingGoverning: filingGoverning);
    }

    /// <summary>
    /// Task 154: this no-caller re-file follows <paramref name="communicationRefiler"/>'s re-file of the communication (its
    /// <see cref="RecordReparent.SecureExitCaller"/>). That person answers only the F3 question of a document that follows the
    /// communication out of a secure record they were permitted to take the communication out of; nothing else changes — the
    /// targets stay bounded by K1 and the communication's stored filing, and no AppendTo is asked (the communication's re-file
    /// asked it before anything was written, review M5). <c>null</c>: nobody, and such a move is held. Only a
    /// <see cref="DocumentRefileCallerKind.None"/> caller follows a re-file.
    /// </summary>
    public DocumentRefileCaller FollowingRefileBy(SecureRemovalCaller? communicationRefiler)
    {
        if (Kind != DocumentRefileCallerKind.None)
        {
            throw new InvalidOperationException("Only a re-file with no caller follows a communication's re-file.");
        }

        return new(DocumentRefileCallerKind.None, null, null, null, null, null, CommunicationId, AppOnlyDataverse, communicationRefiler,
            FilingGoverning);
    }

    /// <summary>
    /// Task 154: what the reparent does when the change leaves the document filed under no record (its communication was
    /// unfiled, so the mirror clears the document's filing). No caller: the document keeps the owner it has — the unfiled
    /// answer of a writer with no person (#2468, as the reconciler's), because there is nobody whose team could own it, and a
    /// re-file never loosens an owner. The other kinds keep the default, the acting user's team (unchanged).
    /// </summary>
    internal UnfiledOwnership WhenUnfiled =>
        Kind == DocumentRefileCallerKind.None ? UnfiledOwnership.KeepCreator : UnfiledOwnership.ActingUserTeam;

    /// <summary>The F3 caller handed to the reparent and the step after it; for no caller, the communication's re-filer
    /// (<see cref="FollowingRefileBy"/>), else <c>null</c>.</summary>
    internal SecureRemovalCaller? SecureExitCaller() => Kind switch
    {
        DocumentRefileCallerKind.Request => SecureRemovalCaller.ForRequest(_probe!, HttpContext!),
        DocumentRefileCallerKind.ImpersonatedUser => SecureRemovalCaller.ForImpersonatedUser(ImpersonatedSystemUserId!.Value, Access),
        _ => _communicationRefiler,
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
