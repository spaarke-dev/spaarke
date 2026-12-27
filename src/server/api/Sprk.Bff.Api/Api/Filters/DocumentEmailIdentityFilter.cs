using Microsoft.AspNetCore.Mvc;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Documents;

namespace Sprk.Bff.Api.Api.Filters;

/// <summary>
/// The resolution half of <c>POST /api/documents/resolve-email-identity</c> (spaarkeai-word-add-in-r1 task 120, UAT
/// round 12 O6). Runs BEFORE <see cref="DocumentAuthorizationFilter"/> on that route and turns the open email's keys
/// into the <c>documentId</c> of its saved <c>.eml</c> document — the email counterpart of
/// <see cref="DocumentUrlIdentityFilter"/>, with the same shape and the same reason for being a filter.
/// </summary>
/// <remarks>
/// <para><b>Why a filter.</b> ADR-008: authorization is a filter, never an inline handler check. The id does not exist
/// until Dataverse has been asked, so it is resolved here and written into the route values under <c>documentId</c> —
/// the key <see cref="DocumentAuthorizationFilter"/> reads — and the unchanged authorization filter, registered next,
/// decides <c>read</c> on it exactly as on <c>/{documentId}/identity</c>. One decision path for every document route.</para>
/// <para><b>What a caller can learn.</b> No saved copy → 200 <c>{ resolved: false, reason: "not_saved" }</c>. A saved
/// copy the caller may not read (no right, or hidden by the external document narrowing) is answered EXACTLY like no
/// match — the same status and body, no reason code, id or record — because since task 132 the match also covers
/// captured and Spaarke-sent mail, and the keys are whatever the caller sends: any other answer for a match the caller
/// cannot read would tell them the thing exists. The handler, the only place metadata enters a response, never runs on
/// a refusal. Only the NEWEST copy is authorized — see
/// <see cref="DocumentUrlIdentityResolution.ResolveByEmailMessageIdAsync"/> for why an older readable copy is not
/// searched.</para>
/// <para><b>Task 143.</b> Both <c>not_saved</c> branches also carry <c>savedAttachmentNames</c> when the email has standalone
/// attachment documents (saved without the email) that the caller may read — the same lookup and checks in both branches, and
/// never the children of a refused <c>.eml</c>, so the two answers still cannot be told apart. Without any, the answer is
/// unchanged.</para>
/// <para><b>Known limits.</b> (a) Only a 403 DECISION is folded into "not saved". A 401/400/500/503 passes through, so
/// an outage the filter chain reports as a 500 "Authorization Error" (the authorization call itself throwing) or a 503
/// never reads as "not saved" (task 120), and a caller cannot cause one. <c>AuthorizationService</c> catches the faults
/// of its own access source and fails closed with a 403 whose reason code is
/// <see cref="AuthorizationResult.SystemFailureReasonCode"/>; that refusal is not a decision, so it is answered as the
/// route's 503 <c>identity_resolution_unavailable</c> (the answer Dataverse failing gives) and never as "not saved". A
/// caller cannot cause an outage, so the per-key signal during one is accepted (as with the 500 pass-through). The one
/// fault that still folds into "not saved" is a fault of the external-narrowing call: it is refused with the same
/// reason code as "hidden", so it cannot be told from a hidden match (by design — no code distinguishes them). The 503
/// assumes a fault is an outage: if the access evaluation of one particular matched record throws every time (broken
/// lineage or data on that row), its Message-ID answers 503 on every probe while no match answers "not saved". That
/// per-record signal needs a pre-existing broken row and reveals only that such a row exists; it is accepted (UAC-r2).
/// (b) The match path does extra reads (the authorization and the narrowing), so the response TIME
/// differs slightly from a no-match answer; the body and status do not. The same holds for the communication path of the
/// <c>not_saved</c> answer (<see cref="ReadCommunicationFilingAsync"/>, task 157 fix round 2): a communication the caller may
/// not read gives the identical status and body as no communication, but an absent (or unfiled) communication returns before
/// the caller's check runs, so the response time and the server-side <c>[THREAD-READ]</c> warning (logged by the caller's
/// read in <see cref="CommunicationThreadReadService"/>) differ. The time is accepted as above; the warning is server-side only.</para>
/// </remarks>
public sealed class DocumentEmailIdentityFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var httpContext = context.HttpContext;

        // DocumentAuthorizationFilter reads `id` before `documentId`. This route binds neither; if it were ever mapped
        // under a template that did, authorization would silently check THAT id instead of the one resolved here.
        var routeValues = httpContext.Request.RouteValues;
        if (routeValues.ContainsKey("id") || routeValues.ContainsKey("documentId"))
        {
            throw new InvalidOperationException(
                "resolve-email-identity must not be mapped under a route that binds 'id' or 'documentId'.");
        }

        var request = context.Arguments.OfType<ResolveEmailIdentityRequest>().FirstOrDefault();

        // 400 ProblemDetails for a missing or over-long key (SdapProblemException → global handler); never echoed.
        var keys = DocumentUrlIdentityResolution.ParseEmailKeys(request?.InternetMessageId, request?.ExchangeItemId);

        var services = httpContext.RequestServices;
        var identity = await DocumentUrlIdentityResolution.ResolveByEmailMessageIdAsync(
            keys,
            services.GetRequiredService<IGenericEntityService>(),
            services.GetRequiredService<ILogger<DocumentEmailIdentityFilter>>(),
            httpContext.RequestAborted);

        if (identity is null)
            return await NotSavedAsync(keys, matchedEmlId: null, httpContext);

        // The same item key the URL route uses, so both handlers read the filter-resolved identity one way.
        httpContext.Items[DocumentUrlIdentityFilter.ResolutionItemKey] = identity;
        routeValues["documentId"] = identity.DocumentId.ToString("D");

        var result = await next(context);

        // A match the caller may not read is answered exactly like no match. DocumentAuthorizationFilter refuses with 403
        // for both "no right" and "hidden by the external narrowing" (it returns before the handler, so no metadata was
        // produced); passing either 403 through would let a caller tell "saved somewhere I cannot read" from "not saved".
        // Only a refusal that IS a decision is folded in. 401/400/500/503 are not (see the remarks on the known limit).
        if (result is IStatusCodeHttpResult { StatusCode: StatusCodes.Status403Forbidden })
        {
            // AuthorizationService answers a FAULT of its access source with a fail-closed 403 carrying this reason code.
            // That is an outage, not a decision: it is answered as the route's own 503 "could not be determined" (the
            // answer Dataverse failing gives), never as "not saved" (task 120).
            if (IsSystemFailure(result))
                throw DocumentUrlIdentityResolution.EmailLookupUnavailable();

            return await NotSavedAsync(keys, identity.DocumentId, httpContext);
        }

        return result;
    }

    /// <summary>
    /// The <c>not_saved</c> answer, for both the no-match and the refused-match branch, built by ONE call so the two cannot
    /// drift apart. Task 143: it carries <c>savedAttachmentNames</c> — the email's standalone attachment documents the caller
    /// may read (<see cref="ReadSavedAttachmentsAsync"/>, never the children of a refused <c>.eml</c>) — only when there is
    /// at least one, so the answer without any is byte for byte today's, and a read or check that did not decide omits it.
    /// </summary>
    private static async Task<IResult> NotSavedAsync(
        DocumentUrlIdentityResolution.EmailKeys keys, Guid? matchedEmlId, HttpContext httpContext)
    {
        var logger = httpContext.RequestServices.GetRequiredService<ILogger<DocumentEmailIdentityFilter>>();
        var filing = await ReadCommunicationFilingAsync(keys, httpContext, logger, httpContext.RequestAborted);
        var saved = await ReadSavedAttachmentsAsync(
            savedEmlId: null, excludedDocumentId: matchedEmlId, keys, httpContext, logger, httpContext.RequestAborted);
        var answer = DocumentIdentityResponse.NoIdentity(DocumentUrlIdentityResolution.ReasonNotSaved);
        if (filing is { } communication)
        {
            answer = answer with { CommunicationId = communication.Id, CommunicationRecord = communication.Record };
        }

        return TypedResults.Ok(saved is { Names.Count: > 0 }
            ? answer with { SavedAttachmentNames = saved.Names, SavedAttachmentCounts = saved.Counts, SavedAttachmentFiles = saved.Files }
            : answer);
    }

    /// <summary>The fixed label of the communication check's log lines (no ids).</summary>
    private const string CommunicationSurface = "email-identity:communication";

    /// <summary>The table whose missing Read privilege is a "cannot read" decision (<see cref="CallerMayReadCommunicationAsync"/>).</summary>
    private const string CommunicationTable = "sprk_communication";

    /// <summary>
    /// Task 157a (R11 / uac-r2 review S16): when only the email's communication exists (no <c>.eml</c> the caller may read), its id and
    /// the record it is filed to — or <see langword="null"/>, which leaves the <c>not_saved</c> answer byte for byte as it is without a
    /// communication. Reported only when ALL hold: a communication matches the email's Message-ID (one app-only query,
    /// <see cref="DocumentUrlIdentityResolution.FindEmailCommunicationAsync"/>); it is filed to a record; the caller may read the
    /// communication (<see cref="CallerMayReadCommunicationAsync"/>); and the caller may read the record
    /// (<see cref="FileAccessEndpoints.CallerMayReadDerivedRecordAsync"/>, the derived-record check of task 132).
    /// </summary>
    /// <remarks>
    /// <para><b>Faults.</b> The lookup failing, or the caller's communication read failing, is an outage, not a decision: it is answered as the
    /// route's 503 <c>identity_resolution_unavailable</c> (today's rule for the archive lookup and the <c>.eml</c>'s check), never as "not
    /// saved" and never as a filing. A caller with no Dataverse systemuser is a refusal (not a fault). The record check keeps its own rule
    /// (a fault is "no"), so it folds into the unchanged <c>not_saved</c>.</para>
    /// <para>Runs for both <c>not_saved</c> branches (no match, and a refused match) through this one call, so the two cannot be told apart.</para>
    /// </remarks>
    private static async Task<(string Id, RelatedRecordIdentity Record)?> ReadCommunicationFilingAsync(
        DocumentUrlIdentityResolution.EmailKeys keys, HttpContext httpContext, ILogger logger, CancellationToken ct)
    {
        var services = httpContext.RequestServices;
        var dataverse = services.GetRequiredService<IGenericEntityService>();
        var communication = await DocumentUrlIdentityResolution.FindEmailCommunicationAsync(
            keys.InternetMessageId, dataverse, logger, ct);
        if (communication?.Record is not { } record)
        {
            return null;
        }

        bool readable;
        try
        {
            readable = await CallerMayReadCommunicationAsync(
                communication.Id, _ => Task.FromResult(communication.AccessPermission), httpContext, logger, ct);
        }
        catch (Exception ex) when (ex is not SdapProblemException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex,
                "Email identity: the caller's access to communication {CommunicationId} could not be checked; reporting unavailable, " +
                "NOT \"not saved\".",
                communication.Id);
            throw DocumentUrlIdentityResolution.EmailLookupUnavailable();
        }

        if (!readable)
        {
            return null;
        }

        return await ReadableRecordAsync(record, dataverse, httpContext, logger, ct) is { } readableRecord
            ? (communication.Id.ToString("D"), readableRecord)
            : null;
    }

    /// <summary>
    /// The record a communication is filed to, as the answer names it, when the caller may read it
    /// (<see cref="FileAccessEndpoints.CallerMayReadDerivedRecordAsync"/>, task 132's derived-record check: a fault is "no"); else
    /// <see langword="null"/>. The display read runs only after the check passed.
    /// </summary>
    private static async Task<RelatedRecordIdentity?> ReadableRecordAsync(
        Microsoft.Xrm.Sdk.EntityReference record,
        IGenericEntityService dataverse,
        HttpContext httpContext,
        ILogger logger,
        CancellationToken ct)
    {
        if (!await FileAccessEndpoints.CallerMayReadDerivedRecordAsync(
                record, httpContext.RequestServices.GetRequiredService<CallerRecordAccessProbe>(), httpContext, logger, ct))
        {
            return null;
        }

        var display = await DocumentUrlIdentityResolution.ResolveRelatedRecordDisplayAsync(record, dataverse, logger, ct);
        return new RelatedRecordIdentity(
            record.LogicalName, record.Id.ToString("D"), record.Name, display.DisplayName, display.Number);
    }

    /// <summary>
    /// Task 157a (S16): the id of a resolved <c>.eml</c>'s communication when the caller may read it
    /// (<see cref="CallerMayReadCommunicationAsync"/>), else <see langword="null"/> (no communication, not readable, or a check that faulted:
    /// the field is omitted and the resolved answer is otherwise unchanged). Fix round 1 (D-R1): with it, the record the communication
    /// ITSELF is filed to (<see cref="DocumentUrlIdentityResolution.CommunicationRecordOf"/>, the same rule as the communication-only
    /// answer), only when the caller may also read that record (<see cref="ReadableRecordAsync"/>) — the record Change and Clear act on,
    /// which can differ from the <c>.eml</c>'s own <c>relatedRecord</c>. <c>Record</c> is <see langword="null"/> when the communication
    /// is unfiled, its record is not readable, or that read faulted; the id is still given.
    /// </summary>
    internal static async Task<(string Id, RelatedRecordIdentity? Record)?> ReadableCommunicationAsync(
        Microsoft.Xrm.Sdk.EntityReference? communication,
        IGenericEntityService dataverse,
        HttpContext httpContext,
        ILogger logger,
        CancellationToken ct)
    {
        if (communication is null || communication.Id == Guid.Empty)
        {
            return null;
        }

        // One app-only read of the communication, shared by the Restricted veto (read only for a caller who is not internal) and, after
        // the check passed, the record it is filed to.
        Microsoft.Xrm.Sdk.Entity? row = null;
        var columns = DocumentUrlIdentityResolution.CommunicationRecordColumns.Append(InheritedAccessPermission.Column).ToArray();
        async Task<Microsoft.Xrm.Sdk.Entity?> RowAsync(CancellationToken token) =>
            row ??= await dataverse.RetrieveAsync(communication.LogicalName, communication.Id, columns, token);

        try
        {
            var readable = await CallerMayReadCommunicationAsync(
                communication.Id,
                async token => (await RowAsync(token))
                    ?.GetAttributeValue<Microsoft.Xrm.Sdk.OptionSetValue>(InheritedAccessPermission.Column)?.Value,
                httpContext, logger, ct);
            if (!readable)
            {
                return null;
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex,
                "Email identity: the caller's access to communication {CommunicationId} could not be checked; its id is omitted.",
                communication.Id);
            return null;
        }

        var id = communication.Id.ToString("D");
        try
        {
            return await RowAsync(ct) is { } read && DocumentUrlIdentityResolution.CommunicationRecordOf(read) is { } record
                ? (id, await ReadableRecordAsync(record, dataverse, httpContext, logger, ct))
                : (id, null);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex,
                "Email identity: the record communication {CommunicationId} is filed to could not be read; it is omitted.",
                communication.Id);
            return (id, null);
        }
    }

    /// <summary>
    /// Task 157a (R11 / uac-r2 review S16): whether the CALLER may read the communication <paramref name="communicationId"/>.
    /// <list type="number">
    /// <item>The communication routes' visibility check (<see cref="CommunicationThreadReadService.ReadVisibleCommunicationAsync"/>, which
    /// the per-record gate <see cref="CommunicationRecordAuthorizationFilter"/> runs as "communication visibility"): the caller's own
    /// impersonated read (Read on the row, No Access entries, and Restricted for a flagged external user as Dataverse grants it), the
    /// shared <see cref="Sprk.Bff.Api.Services.Communication.Access.ICommunicationAccessFilter"/> (internal-only hidden from a caller who is
    /// not internal) and, for an external caller, the D7 rule (its thread explicitly Open). A caller with no Dataverse systemuser (a guest
    /// with no user row) is refused there (403), which is a "no" here.</item>
    /// <item>For a caller who is not a resolved internal systemuser (<see cref="InternalPlaneDocumentNarrowing.IsExternalOrUnknownCallerAsync"/>:
    /// flagged external, no active row, or a lookup that failed), the Restricted veto on the communication's own Access Permission
    /// (<see cref="InheritedAccessPermission.RanksAsRestricted"/>: Restricted, or a value that is no known level) — the leg the external
    /// document narrowing applies to an email document's communication (task 160), so a Restricted email is hidden here as its documents
    /// are. <paramref name="accessPermission"/> is read only for such a caller.</item>
    /// </list>
    /// </summary>
    /// <remarks>Throws on a fault of the impersonated read or of <paramref name="accessPermission"/>; the caller decides what a fault means
    /// (503 on the communication-only answer, an omitted id on a resolved one).</remarks>
    private static async Task<bool> CallerMayReadCommunicationAsync(
        Guid communicationId,
        Func<CancellationToken, Task<int?>> accessPermission,
        HttpContext httpContext,
        ILogger logger,
        CancellationToken ct)
    {
        var readService = httpContext.RequestServices.GetRequiredService<CommunicationThreadReadService>();
        try
        {
            if (await readService.ReadVisibleCommunicationAsync(communicationId, httpContext.User, null, ct) is null)
            {
                return false;
            }
        }
        catch (SdapProblemException ex) when (ex.StatusCode == StatusCodes.Status403Forbidden)
        {
            // The caller has no Dataverse systemuser: the read service refuses (THREAD_READ_FORBIDDEN). A decision, not a fault.
            return false;
        }
        catch (DataverseForbiddenException ex) when (ex.IsMissingReadPrivilegeOn(CommunicationTable))
        {
            // Fix round 1 (S16 503 oracle): the caller's roles hold no Read privilege on sprk_communication, so Dataverse refuses the
            // caller's own read. That depends only on the caller, so it is a decision ("cannot read"), answered as the byte-identical
            // not_saved; as a 503 it answered only when a filed communication matched. Every other 403 (the application user's
            // impersonation privilege, ADR-028; another table; another code) stays a fault.
            return false;
        }

        if (!await InternalPlaneDocumentNarrowing.IsExternalOrUnknownCallerAsync(httpContext, CommunicationSurface, logger, ct))
        {
            return true;
        }

        return !InheritedAccessPermission.RanksAsRestricted(await accessPermission(ct));
    }

    /// <summary>
    /// Task 145: the email's saved attachments the caller may read (<see cref="ReadSavedAttachmentsAsync"/>: same documents, same
    /// <c>read</c> check, same fault rule), as their names and, per name, how many of those documents carry it.
    /// </summary>
    /// <param name="Names">The names, as <c>savedAttachmentNames</c> has always listed them.</param>
    /// <param name="Counts">Per name (<see cref="Sprk.Bff.Api.Services.Office.EmailAttachmentAddPlanner.AttachmentNameOf"/>: the
    /// attachment's own name; case-insensitive, the first spelling seen),
    /// the number of those documents that carry it: <c>savedAttachmentCounts</c>. Counts documents the answer already lists, so it
    /// reveals no document the names do not.</param>
    /// <param name="Files">Task 157a (S17): one entry per document the names cover, with its attachment name
    /// (<see cref="Sprk.Bff.Api.Services.Office.EmailAttachmentAddPlanner.AttachmentNameOf"/>, the key of <paramref name="Counts"/>) and its
    /// file size: <c>savedAttachmentFiles</c>. The same documents, so it reveals none the names do not.</param>
    internal sealed record SavedAttachments(
        IReadOnlyList<string> Names, IReadOnlyDictionary<string, int> Counts, IReadOnlyList<SavedAttachmentFile> Files);

    /// <summary>
    /// Task 141, widened by task 143: the names (<see cref="Sprk.Bff.Api.Services.Office.EmailAttachmentAddPlanner.SavedNamesOf"/>,
    /// the planner's one name rule) of the email's saved attachments the CALLER may read — the children of the saved
    /// <c>.eml</c> <paramref name="savedEmlId"/> (when the caller may read it), and the email's standalone attachment documents
    /// (<see cref="DocumentUrlIdentityResolution.FindStandaloneEmailAttachmentsAsync"/>) — with (task 145) the per-name counts
    /// (<see cref="SavedAttachments"/>), or <see langword="null"/> (both fields are omitted) when they cannot be read.
    /// </summary>
    /// <param name="savedEmlId">The saved <c>.eml</c> the caller may read, whose children are listed; <see langword="null"/> on
    /// <c>not_saved</c>.</param>
    /// <param name="excludedDocumentId">A document never listed: the matched <c>.eml</c> on a refused match (an archive is never a
    /// standalone attachment; this only keeps that true whatever the lookup answers).</param>
    /// <param name="communicationId">Task 171: the saved <c>.eml</c>'s own communication, whose attachment rows' documents are listed
    /// too (<see cref="DocumentUrlIdentityResolution.FindAttachedDocumentsAsync"/>); <see langword="null"/> on <c>not_saved</c>.</param>
    /// <remarks>
    /// ADR-008 Amendment A1: these documents are found by this lookup (the request names only the email's keys), so each one is
    /// checked here, as the caller, with the check the route's filter makes on the <c>.eml</c>: <c>read</c> through
    /// <see cref="InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync"/> (the root grants, then the external document
    /// narrowing). Task 141 review: one call over all of them first, which allows only when every one is allowed; only when it
    /// denies is each checked on its own. A document the caller may not read is left out. Only the lookups run before the check;
    /// no content is read at all. Fail closed: a read that throws, or a check (of all, or of one) that answers the system-failure
    /// deny (<see cref="AuthorizationResult.SystemFailureReasonCode"/> — the authorization service answers a fault that way and
    /// does not throw), omits the whole field, so the pane never claims an attachment is unsaved on a guess and keeps today's
    /// behaviour.
    /// </remarks>
    internal static async Task<SavedAttachments?> ReadSavedAttachmentsAsync(
        Guid? savedEmlId,
        Guid? excludedDocumentId,
        DocumentUrlIdentityResolution.EmailKeys keys,
        HttpContext context,
        ILogger logger,
        CancellationToken ct,
        Guid? communicationId = null)
    {
        try
        {
            var userId = Sprk.Bff.Api.Infrastructure.Authentication.CallerResolution.ResolveObjectId(context.User);
            if (string.IsNullOrEmpty(userId))
            {
                return null;
            }

            var services = context.RequestServices;
            var found = new List<DocumentEntity>();
            if (savedEmlId is { } emlId)
            {
                found.AddRange(await services.GetRequiredService<IDocumentDataverseService>().GetDocumentsByParentAsync(emlId, ct));
            }

            found.AddRange(await DocumentUrlIdentityResolution.FindStandaloneEmailAttachmentsAsync(
                keys.InternetMessageId, services.GetRequiredService<IGenericEntityService>(), ct));

            // Task 171: last, so a document that is also a child or a standalone attachment keeps that entry (GroupBy below).
            var saved = found.Count;
            if (communicationId is { } communication && communication != Guid.Empty)
            {
                found.AddRange(await DocumentUrlIdentityResolution.FindAttachedDocumentsAsync(
                    communication, services.GetRequiredService<IGenericEntityService>(), ct));
            }

            // Compared by reference: exactly the entries the task 171 lookup added.
            var sentWith = found.Skip(saved).ToHashSet<DocumentEntity>(ReferenceEqualityComparer.Instance);

            var candidates = found
                .Select(document => (Document: document, Id: Guid.TryParse(document.Id, out var id) ? id : Guid.Empty))
                .Where(c => c.Id != Guid.Empty && c.Id != savedEmlId && c.Id != excludedDocumentId)
                .GroupBy(c => c.Id)
                .Select(g => g.First())
                .ToList();
            if (candidates.Count == 0)
            {
                return new SavedAttachments(
                    Array.Empty<string>(), new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase), Array.Empty<SavedAttachmentFile>());
            }

            var authorizationService = services.GetRequiredService<IAuthorizationService>();
            var token = Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(context);

            // Task 141 review (F6): ONE check over every document first. AuthorizeDocumentsAsync allows a list only when it allows
            // every id in it (the root grants per id, then one narrowing call over all), so an allow names them all. Only a deny is
            // checked again one document at a time, to leave out exactly the ones the caller may not read.
            var all = await InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync(
                context, authorizationService, userId, candidates.Select(c => c.Id).ToList(), "read", token,
                "email-identity:saved-attachments", logger, ct);
            if (all.IsAllowed)
            {
                return NamesOf(OncePerAttachment(candidates.Select(c => c.Document), sentWith));
            }

            if (IsSystemFailure(all))
            {
                logger.LogWarning(
                    "Email identity: the access check of the saved attachments of the email faulted; the field is omitted.");
                return null;
            }

            var readable = new List<DocumentEntity>();
            foreach (var (document, documentId) in candidates)
            {
                var decision = await InternalPlaneDocumentNarrowing.AuthorizeDocumentsAsync(
                    context, authorizationService, userId, new[] { documentId }, "read", token,
                    "email-identity:saved-attachments", logger, ct);
                if (decision.IsAllowed)
                {
                    readable.Add(document);
                }
                else if (IsSystemFailure(decision))
                {
                    // The check did not decide: the service answers a fault as a deny with this reason code, never a throw.
                    // Dropping the document would make the pane show it as unsaved on a guess, so say nothing.
                    logger.LogWarning(
                        "Email identity: the access check of saved attachment {AttachmentDocumentId} faulted; the field is omitted.",
                        documentId);
                    return null;
                }
            }

            return NamesOf(OncePerAttachment(readable, sentWith));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // The message id is not logged: it identifies a message in the caller's mailbox.
            logger.LogWarning(ex,
                "Email identity: the saved attachments of the email (saved .eml {DocumentId}) could not be read; the field is omitted.",
                savedEmlId);
            return null;
        }

        // Task 171 (review): archiving a sent email also saves a copy of each attachment, so one attachment can be found twice: its copy
        // and the document it was sent from. Per attachment name, a sent-with document is left out when another entry of its size, else
        // one of unknown size (the archived copy records none), stands for it; otherwise the pane would take a second, unsaved
        // attachment of that name for saved. One of another size is another file: both count, so adding the sent file is seen as added.
        static List<DocumentEntity> OncePerAttachment(IEnumerable<DocumentEntity> readableDocuments, HashSet<DocumentEntity> sentWith) =>
            readableDocuments
                .GroupBy(Sprk.Bff.Api.Services.Office.EmailAttachmentAddPlanner.AttachmentNameOf, StringComparer.OrdinalIgnoreCase)
                .SelectMany(sameName =>
                {
                    var others = sameName.Where(d => !sentWith.Contains(d)).ToList();
                    var unmatched = others.ToList();
                    var kept = sameName.Where(sentWith.Contains).ToList();
                    kept.RemoveAll(sent => unmatched.FindIndex(o => o.FileSize == sent.FileSize) is >= 0 and var i && RemoveAt(unmatched, i));
                    kept.RemoveAll(_ => unmatched.FindIndex(o => o.FileSize is null) is >= 0 and var i && RemoveAt(unmatched, i));
                    return others.Concat(kept);
                })
                .ToList();

        static bool RemoveAt(List<DocumentEntity> documents, int index)
        {
            documents.RemoveAt(index);
            return true;
        }

        static SavedAttachments NamesOf(IEnumerable<DocumentEntity> readableDocuments)
        {
            var documents = readableDocuments.ToList();
            var names = documents
                .SelectMany(Sprk.Bff.Api.Services.Office.EmailAttachmentAddPlanner.SavedNamesOf)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            // One count per document, under its attachment name (EmailAttachmentAddPlanner.AttachmentNameOf, task 146: the
            // document of a repeated name is "report (2).pdf", filed under report.pdf), so two saved files named report.pdf
            // count 2.
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var files = new List<SavedAttachmentFile>();
            foreach (var document in documents)
            {
                var name = Sprk.Bff.Api.Services.Office.EmailAttachmentAddPlanner.AttachmentNameOf(document);
                if (!string.IsNullOrEmpty(name))
                {
                    counts[name] = counts.TryGetValue(name, out var count) ? count + 1 : 1;

                    // Task 157a (S17): the same document, with its size, so the pane skips only a same-name, same-size attachment.
                    files.Add(new SavedAttachmentFile(name, document.FileSize));
                }
            }

            return new SavedAttachments(names, counts, files);
        }

        static bool IsSystemFailure(AuthorizationResult decision) =>
            string.Equals(decision.ReasonCode, AuthorizationResult.SystemFailureReasonCode, StringComparison.Ordinal);
    }

    private static bool IsSystemFailure(object? result)
    {
        // ProblemHttpResult implements both value-result interfaces; read whichever the result offers.
        var problem = result switch
        {
            IValueHttpResult<ProblemDetails> typed => typed.Value,
            IValueHttpResult { Value: ProblemDetails untyped } => untyped,
            _ => null,
        };
        if (problem is null)
            return false;

        if (!problem.Extensions.TryGetValue("reasonCode", out var value))
            return false;

        var reasonCode = value switch
        {
            string s => s,
            System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.String } e => e.GetString(),
            _ => null,
        };
        return string.Equals(reasonCode, AuthorizationResult.SystemFailureReasonCode, StringComparison.Ordinal);
    }

}
