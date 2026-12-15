using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Documents;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Api;

/// <summary>
/// <c>PUT /api/v1/documents/{id}</c>'s step for an email document (spaarkeai-word-add-in-r1 task 156b, invariant E-1): the write
/// gate (<see cref="EmailDocumentWriteGate"/>) is asked after the existence read and before the document re-file core, and a
/// document that moves with its communication C is never re-filed on its own — C is re-filed instead, through the SAME path
/// <c>PATCH /api/communications/{id}/filing</c> takes (<see cref="CommunicationEndpoints.RefileCommunicationAsync"/>), and the
/// email-document mirror moves C's documents, this one included.
/// </summary>
/// <remarks>
/// <para><b>Decisions.</b> Unchanged and OwnRefile → the route's existing path. RefuseIdentityLink → 400, nothing written:
/// <c>IsEmailArchive</c>, <c>EmailLookup</c> and <c>EmailMessageId</c> on EVERY document; <c>ParentDocumentLookup</c> only by the gate's narrowed
/// parent-document rule (an email document, or a new parent that would make it one; a read fault refuses), and only after the
/// route's own question about the new parent, asked before the gate (uac-r2 condition 4 and review A3: a parent the caller cannot
/// see answers as it always did, never the 400, and the gate reads nothing for it). Any other parent change keeps the route's existing path (task 188 r4d). Refuse → the route's not-found body.
/// DelegateToCommunication → refused when the request also changes anything else (400) or names a <see cref="Guid.Empty"/> lookup
/// (PUT cannot express a clear: the write path writes every set lookup as a reference, so it never unfiles C — not-found);
/// otherwise uac-r2 G1, then the move, then (owner answer D1) C's Resolved status.</para>
/// <para><b>G1, as the caller, before any write.</b> Write on the document and Write on C (<see cref="CommunicationWriteRule"/>,
/// the caller's token), AppendTo on the target (<see cref="DocumentRefileCore.AuthorizeTargetsAsync"/>, the document re-file's own
/// question). F3 and the mirror's M5 pre-check are asked by the reused C re-file core before its first write
/// (<c>OwnedChildWrite.RefileAsync</c>, <c>EmailDocumentFilingMirror.RefuseBeforeWriteAsync</c>). Any failure: nothing written.</para>
/// <para><b>After the first write (G4).</b> The move written but not finished (409 <c>refile_unfinished</c>, an unsettled owner),
/// a Resolved status that fails after the move, a move or confirm that left some of the email's documents behind (a 200 whose
/// typed body counts them, uac-r2 review B2), or a document that the mirror did not file where the request named (re-read
/// app-only after the move), is the route's 409 <c>refile_unfinished</c>; the move is never undone.</para>
/// <para><b>Answers (uac-r2 Q3), by result KIND, never by reading a body.</b> 403 → the route's document 403; 404 (M5 included)
/// and every other pre-write refusal → its not-found; 400 → its generic 400; 503 → 503; anything else → its 500. No answer names
/// C, its noun or its id, and none adds a header: a C-side refusal reads as the same refusal of an ordinary document.</para>
/// <para>Component Justification (CLAUDE.md §11): (1) Existing — the PUT handler (an inline route lambda) and the C re-file route
/// handler. (2) Extension — the PUT handler calls this one step; the C re-file is the filing route's handler, reused as is.
/// (3) Cost of doing nothing — PUT re-files an email document on its own and the document ends up filed apart from C (E-1).</para>
/// </remarks>
internal static class DocumentPutEmailRefile
{
    /// <summary>The 400's reason code for a body naming an identity link (any document).</summary>
    internal const string IdentityLinkRefusedReasonCode = "document.identity_link_refused";

    /// <summary>The 409's detail when the re-file was written but not finished (names no record).</summary>
    internal const string UnfinishedDetail =
        "The document's filing change was saved, but it is not filed everywhere it should be yet ("
        + EmailDocumentFilingMirror.UnfinishedReasonCode + ").";

    /// <summary>The generic 400 detail for a re-file the request cannot make.</summary>
    internal const string InvalidRefileDetail = "The document could not be filed under that record.";

    /// <summary>The 400 detail when a re-file of an email document comes with other changes.</summary>
    internal const string MixedChangeDetail =
        "Re-filing this document cannot be combined with other changes. Send its filing lookups alone.";

    private const string ForbiddenDetail = "You do not have permission to file this document under that record.";
    private const string CommunicationTable = "sprk_communication";
    private const string DocumentTable = "sprk_document";

    /// <summary>What the PUT does next.</summary>
    internal readonly record struct Outcome(bool Delegated, IResult? Answer)
    {
        /// <summary>The route's existing path (the document's own write).</summary>
        public static Outcome Continue => default;
    }

    /// <summary>The request properties that name a document link column (the rest are the document's other fields).</summary>
    private static readonly IReadOnlySet<string> LinkProperties = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(UpdateDocumentRequest.MatterLookup), nameof(UpdateDocumentRequest.ProjectLookup),
        nameof(UpdateDocumentRequest.InvoiceLookup), nameof(UpdateDocumentRequest.WorkAssignmentLookup),
        nameof(UpdateDocumentRequest.EventLookup), nameof(UpdateDocumentRequest.TodoLookup),
        nameof(UpdateDocumentRequest.ContactLookup), nameof(UpdateDocumentRequest.ParentDocumentLookup),
        nameof(UpdateDocumentRequest.EmailLookup), nameof(UpdateDocumentRequest.IsEmailArchive),
        nameof(UpdateDocumentRequest.EmailMessageId),
    };

    /// <summary>The identity links PUT can name (<see cref="EmailDocumentWriteGate.IdentityLinkColumns"/>), and the archive's
    /// message key (<see cref="EmailDocumentWriteGate.AlwaysRefusedColumns"/>, uac-r2 review 2026-12-15), by request property.</summary>
    private static readonly (string Column, string Property)[] IdentityLinkProperties =
    [
        ("sprk_parentdocument", nameof(UpdateDocumentRequest.ParentDocumentLookup)),
        ("sprk_email", nameof(UpdateDocumentRequest.EmailLookup)),
        (EmailDocumentCommunicationLink.EmailArchiveColumn, nameof(UpdateDocumentRequest.IsEmailArchive)),
        (CrossPathLink.EmailMessageIdAttribute, nameof(UpdateDocumentRequest.EmailMessageId)),
    ];

    private static readonly PropertyInfo[] OtherProperties = typeof(UpdateDocumentRequest)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => !LinkProperties.Contains(p.Name) && p.GetCustomAttribute<JsonIgnoreAttribute>() is null)
        .ToArray();

    /// <summary>
    /// Every document link column <paramref name="request"/> writes, as the gate reads them: a lookup → the record it names
    /// (<see cref="Guid.Empty"/> → <see langword="null"/>); <c>IsEmailArchive</c> and <c>EmailMessageId</c> → <see langword="null"/>
    /// (their values are not read).
    /// </summary>
    internal static IReadOnlyDictionary<string, EntityReference?> LinkChangesOf(UpdateDocumentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var changes = new Dictionary<string, EntityReference?>(StringComparer.OrdinalIgnoreCase);
        void Set(string column, string table, Guid? id)
        {
            if (id is { } value)
                changes[column] = value == Guid.Empty ? null : new EntityReference(table, value);
        }

        // An association property's column, as the write path sets it (DataverseServiceClientImpl.UpdateDocumentAsync): THE
        // association map (DocumentAssociationMap), never a second list of the link vocabulary.
        void Associate(string table, Guid? id) =>
            Set(DocumentAssociationMap.AssociationFieldFor(table)!.LogicalName, table, id);

        Associate("sprk_matter", request.MatterLookup);
        Associate("sprk_project", request.ProjectLookup);
        Associate("sprk_invoice", request.InvoiceLookup);
        Associate("sprk_workassignment", request.WorkAssignmentLookup);
        Associate("sprk_event", request.EventLookup);
        Associate("sprk_todo", request.TodoLookup);
        Associate("contact", request.ContactLookup);
        Set(EmailDocumentCommunicationLink.ParentDocumentColumn, "sprk_document", request.ParentDocumentLookup);
        Set("sprk_email", "email", request.EmailLookup);
        if (request.IsEmailArchive.HasValue)
            changes[EmailDocumentCommunicationLink.EmailArchiveColumn] = null;
        if (request.EmailMessageId is not null)
            changes[CrossPathLink.EmailMessageIdAttribute] = null;
        return changes;
    }

    /// <summary>
    /// Asks the gate for document <paramref name="documentId"/> and, for an email document that moves with C, re-files C
    /// (see the class remarks). <see cref="Outcome.Continue"/>: the route's existing path; <see cref="Outcome.Delegated"/>: C was
    /// re-filed and the document with it (the route answers its re-read row); otherwise <see cref="Outcome.Answer"/>.
    /// </summary>
    internal static async Task<Outcome> DecideAsync(
        string routeId,
        Guid documentId,
        UpdateDocumentRequest request,
        HttpContext context,
        IRecordOwnershipResolver ownership,
        CoreAncestorRestamper restamper,
        SecureChildReconciler children,
        Spaarke.Core.Auth.AuthorizationService authorization,
        CallerRecordAccessProbe probe,
        ILogger logger,
        CancellationToken ct)
    {
        var traceId = context.TraceIdentifier;
        var changes = LinkChangesOf(request);
        if (!changes.Keys.Any(EmailDocumentWriteGate.TriggerColumns.Contains))
            return Outcome.Continue;

        // Uac-r2 condition 4 (and review A3, 2026-12-15): a parent-document change asks the route's own question about the new
        // parent (AppendTo, then THE external document narrowing, task 188 r4d) FIRST, before the gate reads anything app-only. A
        // parent the caller cannot file under answers as a hidden or unappendable target always does, and the gate is never asked:
        // its reads differ for an email archive, an ordinary document and a missing row, so asking it would tell them apart.
        if (changes.TryGetValue(EmailDocumentCommunicationLink.ParentDocumentColumn, out var parent) && parent is not null
            && await new DocumentRefileCore(ownership, restamper, children, logger)
                .AuthorizeTargetsAsync(
                    DocumentRefileCaller.ForRequest(context, authorization, probe), documentId,
                    new Dictionary<string, EntityReference?> { [EmailDocumentCommunicationLink.ParentDocumentColumn] = parent }, ct)
                .ConfigureAwait(false) is { } hidden)
        {
            logger.LogWarning(
                "Document update {DocumentId} refused: the new parent document is not the caller's to file under ({Reason})",
                documentId, hidden);
            return Answer(Forbidden(hidden, traceId));
        }

        var gate = context.RequestServices.GetRequiredService<EmailDocumentWriteGate>();
        var decision = await gate.DecideAsync(documentId, changes, ct).ConfigureAwait(false);
        switch (decision.Decision)
        {
            case EmailDocumentWriteDecision.Unchanged:
            case EmailDocumentWriteDecision.OwnRefile:
                return Outcome.Continue;

            case EmailDocumentWriteDecision.RefuseIdentityLink:
                logger.LogWarning("Document update {DocumentId} refused: the body names the identity link {Column} ({Refusal})",
                    documentId, decision.Column, decision.Refusal);
                return Answer(IdentityLinkRefused(
                    IdentityLinkProperties.Where(p => changes.ContainsKey(p.Column)).Select(p => p.Property), traceId));

            case EmailDocumentWriteDecision.DelegateToCommunication
                when decision is { CommunicationId: { } communicationId, Move: { Unfiles: false } move }:
                if (OtherProperties.Any(p => p.GetValue(request) is not null))
                {
                    logger.LogWarning(
                        "Document update {DocumentId} refused: a re-file of an email document of communication {CommunicationId} " +
                        "carries other changes", documentId, communicationId);
                    return Answer(ProblemDetailsHelper.ValidationError(MixedChangeDetail));
                }

                return await DelegateAsync(
                    routeId, documentId, communicationId, move, decision.CommunicationConfirmed, changes, context, ownership,
                    restamper, children, authorization, probe, logger, ct).ConfigureAwait(false);

            default:
                // Refuse, or a delegation PUT cannot make (an unfile: PUT expresses no clear).
                logger.LogWarning(
                    "Document update {DocumentId} refused: the write cannot be read as one re-file of communication " +
                    "{CommunicationId} ({Decision}, {Refusal}, unfiles={Unfiles})",
                    documentId, decision.CommunicationId, decision.Decision, decision.Refusal, decision.Move?.Unfiles);
                return Answer(DataverseDocumentsEndpoints.DocumentNotFound(routeId, traceId));
        }
    }

    private static async Task<Outcome> DelegateAsync(
        string routeId,
        Guid documentId,
        Guid communicationId,
        EmailDocumentCommunicationMove move,
        bool confirmed,
        IReadOnlyDictionary<string, EntityReference?> changes,
        HttpContext context,
        IRecordOwnershipResolver ownership,
        CoreAncestorRestamper restamper,
        SecureChildReconciler children,
        Spaarke.Core.Auth.AuthorizationService authorization,
        CallerRecordAccessProbe probe,
        ILogger logger,
        CancellationToken ct)
    {
        var traceId = context.TraceIdentifier;
        var delegated = await DelegateToCommunicationAsync(
            documentId, communicationId, move, confirmed, changes, context, ownership, restamper, children, authorization, probe,
            logger, ct).ConfigureAwait(false);
        return delegated.Kind switch
        {
            DelegationKind.Done => new Outcome(true, null),
            DelegationKind.Denied => Answer(Forbidden(delegated.DenialReason!, traceId)),
            DelegationKind.CommunicationSide => Answer(Map(delegated.CommunicationSide!, routeId, traceId)),
            _ => Answer(Unfinished(traceId)),
        };
    }

    /// <summary>What <see cref="DelegateToCommunicationAsync"/> did (task 156c: shared by PUT and the chat tool, each mapping it to its
    /// own answer).</summary>
    internal enum DelegationKind
    {
        /// <summary>C was re-filed (and confirmed when it was not), and the document is filed where the request named.</summary>
        Done,

        /// <summary>A G1 check refused before any write (<see cref="Delegation.DenialReason"/>, which names no record).</summary>
        Denied,

        /// <summary>C's re-file answered something other than a success (<see cref="Delegation.CommunicationSide"/>); its KIND
        /// decides the writer's answer (<see cref="Map"/>, or the chat tool's own map).</summary>
        CommunicationSide,

        /// <summary>Written but not finished (G4): C's Resolved status failed after the move, the move or the confirm left some of
        /// the email's documents behind, or the document is not filed where the request named.</summary>
        Unfinished,
    }

    /// <summary>The answer of <see cref="DelegateToCommunicationAsync"/>.</summary>
    internal readonly record struct Delegation(DelegationKind Kind, string? DenialReason = null, IResult? CommunicationSide = null);

    /// <summary>
    /// THE delegated re-file of an email document, as the request's caller (task 156b; shared with the chat tool
    /// <c>dataverse.update_record</c> in task 156c, which runs inside the caller's request): uac-r2 G1 before any write, the move
    /// through THE filing route's handler (<see cref="CommunicationEndpoints.RefileCommunicationAsync"/>), owner answer D1, and the
    /// re-read of the document (G4). Each writer maps the result to its own answer, by KIND (uac-r2 Q3).
    /// </summary>
    internal static async Task<Delegation> DelegateToCommunicationAsync(
        Guid documentId,
        Guid communicationId,
        EmailDocumentCommunicationMove move,
        bool confirmed,
        IReadOnlyDictionary<string, EntityReference?> changes,
        HttpContext context,
        IRecordOwnershipResolver ownership,
        CoreAncestorRestamper restamper,
        SecureChildReconciler children,
        Spaarke.Core.Auth.AuthorizationService authorization,
        CallerRecordAccessProbe probe,
        ILogger logger,
        CancellationToken ct)
    {
        // G1, as the caller, BEFORE any write: Write on the document, Write on C (THE Write-on-C rule), then AppendTo on the
        // target as the document's own re-file asks it. A fault denies, as the document's own check does.
        var rights = new CallerTokenRightsSource(() => probe, TokenHelper.ExtractBearerTokenOrNull(context));
        string? denial;
        try
        {
            denial = !await CommunicationWriteRule.HoldsAsync(
                         rights, FinanceAuthorizationFilter.DocumentEntitySet, documentId, AccessRights.Write, ct).ConfigureAwait(false)
                     || !await CommunicationWriteRule.MayWriteCommunicationAsync(rights, communicationId, ct).ConfigureAwait(false)
                ? FinanceAuthorizationFilter.InsufficientRightsReasonCode
                : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Document {DocumentId} re-file: the caller's Write on it or on its communication could not be read; denying",
                documentId);
            denial = FinanceAuthorizationFilter.SystemFailureReasonCode;
        }

        denial ??= await new DocumentRefileCore(ownership, restamper, children, logger)
            .AuthorizeTargetsAsync(
                DocumentRefileCaller.ForRequest(context, authorization, probe), documentId,
                changes.Where(c => c.Value is not null).ToDictionary(c => c.Key, c => c.Value, StringComparer.OrdinalIgnoreCase), ct)
            .ConfigureAwait(false);
        if (denial is not null)
        {
            logger.LogWarning(
                "Document {DocumentId} re-file DENIED before any write (communication {CommunicationId}): {Reason}",
                documentId, communicationId, denial);
            return new Delegation(DelegationKind.Denied, denial);
        }

        var services = context.RequestServices;
        var user = services.GetRequiredService<IDataverseUserClient>();
        var entities = services.GetRequiredService<IGenericEntityService>();
        var signalTrigger = services.GetService<SignalEvaluationTrigger>();

        // The move, through THE filing route's handler: C's own Write was asked above, the core asks AppendTo, F3 and the
        // mirror's M5 before it writes, and the completion step runs after it (RefileCompletionStep).
        var held = await entities.RetrieveAsync(
            CommunicationTable, communicationId, RegardingFieldMap.AllRegardingFields.ToArray(), ct).ConfigureAwait(false);
        var moved = await CommunicationEndpoints.RefileCommunicationAsync(
            communicationId, FilingBody(move, held), user, ownership, restamper, children, entities, signalTrigger, context, logger, ct)
            .ConfigureAwait(false);
        if (!Succeeded(moved))
        {
            logger.LogWarning(
                "Document {DocumentId} re-file through communication {CommunicationId} answered {Status} ({Reason})",
                documentId, communicationId, StatusOf(moved), ReasonCodeOf(moved));
            return new Delegation(DelegationKind.CommunicationSide, CommunicationSide: moved);
        }

        // Uac-r2 review B2 (2026-12-15): a 200 of the filing route can say that some of the email's documents were left behind
        // (the person may not write them; CommunicationStatusChanged). That is no finished re-file: answered unfinished below,
        // after the confirm (the move is written, so C is still confirmed when it was not).
        var leftBehind = DocumentsLeftBehind(moved);

        // Owner answer D1: a re-file of a document whose C was not confirmed also confirms C (Resolved), through the filing
        // route's status-only core — covered by the same Write on C asked above. A failure now, after the move: G4.
        if (!confirmed)
        {
            // Task 156 review (F1, D1): the move ran while C was unconfirmed, so its own pass moved no document, and the confirm
            // below starts from the filing the move left: a document still on C's EARLIER filing would no longer follow C, and
            // nothing would ever move it. C's earlier filing (as held before the move) is marked first through the mirror's
            // marker, so the confirm's pass — or any later re-file of C — moves those documents. Marked only after a written move
            // (a refused move writes nothing, the marker included).
            // Uac-r2 review B3 (2026-12-15): a mark that does not hold (a confirm raced it, its merge attempts were used up, C
            // carries a marker this mirror cannot read, or no mirror is registered) would lose the earlier filing for good once C
            // is confirmed. Then C is NOT confirmed and the re-file is unfinished (409): a later re-file of C, or its confirm, still
            // starts from a filing that holds those documents. (One write of C carrying the move and the status would need the
            // filing route to accept a mixed body, which it refuses by contract; not done here.)
            var priorFiling = EmailDocumentFilingMap.FilingOf(held, RegardingFieldMap.All);
            if (priorFiling.Count > 0)
            {
                var marked = false;
                if (services.GetService<EmailDocumentFilingMirror>() is { } mirror)
                {
                    marked = await mirror.MarkUnconfirmedMoveAsync(communicationId, priorFiling).ConfigureAwait(false);
                }
                else
                {
                    logger.LogError(
                        "Document {DocumentId} re-file: no email-document mirror is registered, so the earlier filing of communication " +
                        "{CommunicationId} cannot be marked before its confirm", documentId, communicationId);
                }

                if (!marked)
                {
                    logger.LogWarning(
                        "Document {DocumentId} re-file: communication {CommunicationId} moved, but its earlier filing could not be marked; " +
                        "it is not confirmed, and the re-file is unfinished", documentId, communicationId);
                    return new Delegation(DelegationKind.Unfinished);
                }
            }

            IResult status;
            try
            {
                status = await CommunicationEndpoints.RefileCommunicationAsync(
                    communicationId,
                    JsonSerializer.SerializeToElement(new Dictionary<string, object?>
                    {
                        [ChildRecordEndpoints.AssociationStatusColumn] = AssociationStatusCodes.Resolved,
                    }),
                    user, ownership, restamper, children, entities, signalTrigger, context, logger, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Document {DocumentId} re-file: communication {CommunicationId} moved, but its Resolved status failed",
                    documentId, communicationId);
                return new Delegation(DelegationKind.Unfinished);
            }

            if (!Succeeded(status))
            {
                logger.LogWarning(
                    "Document {DocumentId} re-file: communication {CommunicationId} moved, but its Resolved status answered {Status} ({Reason})",
                    documentId, communicationId, StatusOf(status), ReasonCodeOf(status));
                return new Delegation(DelegationKind.Unfinished);
            }

            leftBehind += DocumentsLeftBehind(status);
        }

        if (leftBehind > 0)
        {
            logger.LogWarning(
                "Document {DocumentId} re-file: communication {CommunicationId} moved, but {LeftBehind} of its email documents were left " +
                "behind (the caller may not write them)", documentId, communicationId, leftBehind);
            return new Delegation(DelegationKind.Unfinished);
        }

        // The answer is the document as filed now: a 200 only when the mirror filed THIS document under the record the request
        // named (it may not, e.g. a document filed apart from C while C was unconfirmed is not within C's prior filing at the
        // confirm), in the column the request named (FiledColumnsFor; uac-r2 review B4). The mirror places C's record where THE
        // mapping puts it (EmailDocumentFilingMap): the governing record in its table's DIRECT column, so a request naming
        // sprk_relatedmatter may end with the matter in sprk_matter, and that counts. Otherwise the re-file was written but is not
        // finished: G4. A failed read is unfinished too (the move is written).
        try
        {
            var named = changes.Where(c => c.Value is not null).ToArray();
            string[] ColumnsFor(KeyValuePair<string, EntityReference?> change) => FiledColumnsFor(change.Key, change.Value!.LogicalName);
            var filed = await entities.RetrieveAsync(
                DocumentTable, documentId,
                named.SelectMany(ColumnsFor).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), ct).ConfigureAwait(false);
            if (named.FirstOrDefault(c => !ColumnsFor(c).Any(column => filed.GetAttributeValue<EntityReference>(column)?.Id == c.Value!.Id))
                    .Key is { } behind)
            {
                logger.LogWarning(
                    "Document {DocumentId} re-file: communication {CommunicationId} moved, but the document's {Column} does not " +
                    "hold the record the request named", documentId, communicationId, behind);
                return new Delegation(DelegationKind.Unfinished);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Document {DocumentId} re-file: communication {CommunicationId} moved, but the document could not be re-read",
                documentId, communicationId);
            return new Delegation(DelegationKind.Unfinished);
        }

        logger.LogInformation("Document {DocumentId} re-filed through its communication {CommunicationId}", documentId, communicationId);
        return new Delegation(DelegationKind.Done);
    }

    /// <summary>
    /// Uac-r2 review B4 (2026-12-15): the document columns in which a delegated re-file's re-read accepts the record a change named
    /// in <paramref name="namedColumn"/>: that column; and, when it is the RELATED column of the record's table, also the table's
    /// DIRECT column (the mapping files C's governing record there and clears the related twin). A change naming a direct column
    /// is filed only when the record is in that column.
    /// </summary>
    internal static string[] FiledColumnsFor(string namedColumn, string table)
    {
        var column = SecureRootInheritance.NormalizeColumn(namedColumn);
        return string.Equals(EmailDocumentFilingMap.RelatedFieldFor(table)?.LogicalName, column, StringComparison.OrdinalIgnoreCase)
               && EmailDocumentFilingMap.DirectFieldFor(table)?.LogicalName is { } direct
            ? [column, direct]
            : [column];
    }

    /// <summary>C's filing body: the target column set (the chat lookup shape the mapper reads by logical name), and every other
    /// regarding column C holds now cleared ("re-filing means moving", <see cref="EmailDocumentCommunicationMove.CommunicationChanges"/>).</summary>
    private static JsonElement FilingBody(EmailDocumentCommunicationMove move, Entity held)
    {
        var body = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (column, target) in move.CommunicationChanges)
        {
            if (target is not null)
                body[column] = new { relatedTable = target.LogicalName, recordId = target.Id };
            else if (held.GetAttributeValue<EntityReference>(column) is { } current && current.Id != Guid.Empty)
                body[column] = null;
        }

        return JsonSerializer.SerializeToElement(body);
    }

    /// <summary>The route's answer for a C-side result, by KIND (uac-r2 Q3).</summary>
    internal static IResult Map(IResult result, string routeId, string traceId) => StatusOf(result) switch
    {
        StatusCodes.Status403Forbidden => Forbidden(FinanceAuthorizationFilter.InsufficientRightsReasonCode, traceId),
        StatusCodes.Status409Conflict when IsWrittenButUnfinished(result) => Unfinished(traceId),
        StatusCodes.Status404NotFound or StatusCodes.Status409Conflict => DataverseDocumentsEndpoints.DocumentNotFound(routeId, traceId),
        StatusCodes.Status400BadRequest => ProblemDetailsHelper.ValidationError(InvalidRefileDetail),
        StatusCodes.Status503ServiceUnavailable => Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable, title: "Service Unavailable",
            detail: "The document could not be filed now. Nothing was saved; try again.",
            extensions: new Dictionary<string, object?> { ["traceId"] = traceId }),
        _ => DataverseDocumentsEndpoints.UpdateFailed(traceId),
    };

    private static IResult Forbidden(string reasonCode, string traceId) =>
        ProblemDetailsHelper.Forbidden(reasonCode, ForbiddenDetail, traceId);

    private static IResult Unfinished(string traceId) => Results.Problem(
        statusCode: StatusCodes.Status409Conflict, title: EmailDocumentFilingMirror.UnfinishedTitle, detail: UnfinishedDetail,
        extensions: new Dictionary<string, object?>
        {
            ["reasonCode"] = EmailDocumentFilingMirror.UnfinishedReasonCode,
            ["traceId"] = traceId,
        });

    private static IResult IdentityLinkRefused(IEnumerable<string> columns, string traceId)
    {
        var named = columns.Order(StringComparer.Ordinal).ToArray();
        return Results.Problem(
            statusCode: StatusCodes.Status400BadRequest,
            title: "Validation Error",
            detail: "A document's email links are set only by the server. Remove " + string.Join(", ", named) + " from the request.",
            extensions: new Dictionary<string, object?>
            {
                ["reasonCode"] = IdentityLinkRefusedReasonCode,
                ["fields"] = named,
                ["traceId"] = traceId,
            });
    }

    private static Outcome Answer(IResult result) => new(false, result);

    private static bool Succeeded(IResult result) =>
        StatusOf(result) is StatusCodes.Status200OK or StatusCodes.Status204NoContent;

    /// <summary>How many of the email's documents a successful filing-route answer says were left behind (its typed
    /// <see cref="ChildRecordEndpoints.CommunicationStatusChanged"/> 200 body; 0 for a 204 or any other result). Read from the
    /// typed value, never from a serialized body.</summary>
    internal static int DocumentsLeftBehind(IResult result) =>
        result is IValueHttpResult { Value: ChildRecordEndpoints.CommunicationStatusChanged { DocumentsLeftBehind: > 0 and var count } }
            ? count
            : 0;

    /// <summary>Whether a C-side result was written but not finished (the mirror's 409 <c>refile_unfinished</c>, or an owner that
    /// could not be settled): the writer's unfinished answer, never a refusal.</summary>
    internal static bool IsWrittenButUnfinished(IResult result) =>
        StatusOf(result) == StatusCodes.Status409Conflict
        && ReasonCodeOf(result) is EmailDocumentFilingMirror.UnfinishedReasonCode or RecordOwnerUnsettledException.ReasonCode;

    internal static int? StatusOf(IResult result) => (result as IStatusCodeHttpResult)?.StatusCode;

    /// <summary>The result's reason code, from its typed problem details (as <c>CommunicationEndpoints.IsRefileUnfinished</c>
    /// reads it); never from a serialized body.</summary>
    internal static string? ReasonCodeOf(IResult result) =>
        result is ProblemHttpResult problem && problem.ProblemDetails.Extensions.TryGetValue("reasonCode", out var code)
            ? code as string
            : null;
}
