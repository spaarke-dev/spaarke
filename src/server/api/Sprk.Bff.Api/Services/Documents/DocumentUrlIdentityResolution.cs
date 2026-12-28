using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;

namespace Sprk.Bff.Api.Services.Documents;

/// <summary>
/// FR-01 (spaarkeai-word-add-in-r1 task 012): which <c>sprk_document</c>, if any, does an open document's URL
/// denote? <c>Office.context.document.url</c> → Graph <c>/shares/u!{base64url}/driveItem</c> (as the caller) →
/// <c>driveId</c> + <c>itemId</c> → <c>sprk_document</c> via the <c>sprk_graphitemid_uk</c> alternate key.
/// Task 112 adds the by-ID entry point (<see cref="ResolveByIdAsync"/>) for a document the pane already knows by its
/// stamp; both entry points build the same <see cref="Resolution"/>.
/// </summary>
/// <remarks>
/// <para><b>Three answers, never two.</b> Resolved; not a Spaarke document (a definitive "no" the pane treats as a
/// new document); or INDETERMINATE, which surfaces as 503. Collapsing the third into the second is the failure this
/// type exists to prevent: a Spaarke document misreported as new is saved as new, and the user gets a second
/// <c>sprk_document</c> row instead of a version — the UAT complaint FR-01 was written for. So a Dataverse fault is
/// classified by error code rather than treated as not-found, a broken alternate key is reported rather than worked
/// around, and a Graph refusal of a file the caller has open is reported rather than read as "not ours".</para>
/// <para><b>Lookup semantics copied from <c>ComposeRecordResolution.TryFindDocumentByGraphItemIdAsync</c> — except
/// its #781 self-heal.</b> That member is internal to a collaborator built inside <c>ComposeService</c>, and the
/// Office path takes no code dependency on Compose (see <c>OfficeDocumentPersistence</c>'s header). The
/// alternate-key retrieve on the raw item id is copied. The #781 column-query fallback is NOT: it picks one row out of
/// a duplicated set, which is the "tolerant secondary lookup" NFR-07 and this task's escalation trigger forbid. When
/// the key cannot answer, this route says so (503) rather than guessing; Compose's save path heals such rows on
/// touch.</para>
/// <para>Public: it has its own contract and is tested through it (ADR-038 B8). Stateless, with its collaborators
/// passed in: no DI registration (ADR-010).</para>
/// </remarks>
public static class DocumentUrlIdentityResolution
{
    /// <summary>Well above any real SharePoint URL (whose path is capped at 400 characters); bounds the input.</summary>
    public const int MaxDocumentUrlLength = 4096;

    /// <summary>A file on this machine. The pane treats the document as new.</summary>
    public const string ReasonNotCloudDocument = "not_cloud_document";

    /// <summary>Graph found nothing at this URL. The pane treats the document as new.</summary>
    public const string ReasonNotResolvable = "not_resolvable";

    /// <summary>The file exists but no <c>sprk_document</c> tracks it. The pane treats the document as new.</summary>
    public const string ReasonNotSpaarkeDocument = "not_spaarke_document";

    /// <summary>
    /// A <c>sprk_document</c> holds this drive-item id but records a DIFFERENT drive. Not resolved — and NOT a new
    /// document either: a save-as-new would collide with <c>sprk_graphitemid_uk</c>. The pane must not offer it.
    /// </summary>
    public const string ReasonIdentityConflict = "identity_conflict";

    /// <summary>
    /// Task 120: no saved <c>.eml</c> document carries this email's keys (<c>resolve-email-identity</c>). The pane
    /// shows its ordinary save form.
    /// </summary>
    public const string ReasonNotSaved = "not_saved";

    /// <summary>RFC 5322's line limit — the same cap as <c>EmailMetadata.InternetMessageId</c> on the save.</summary>
    public const int MaxEmailKeyLength = 998;

    // Declared locally, as OfficeDocumentPersistence does, so this path carries no dependency on Compose internals.
    private const string DocumentLogicalName = "sprk_document";
    private const string GraphItemIdAttribute = "sprk_graphitemid";
    private const string GraphDriveIdAttribute = "sprk_graphdriveid";
    private const string DocumentNameAttribute = "sprk_documentname";
    private const string FileNameAttribute = "sprk_filename";
    private const string FileSizeAttribute = "sprk_filesize";
    private const string EmailMessageIdAttribute = "sprk_emailmessageid";
    private const string IsEmailArchiveAttribute = "sprk_isemailarchive";
    private const string ParentDocumentAttribute = "sprk_parentdocument";
    private const string CreatedOnAttribute = "createdon";

    // Task 132: the archive's link to the communication that captured (or sent) the email. Mailbox capture and the
    // Spaarke-send archive set this and never sprk_emailmessageid; the communication carries the RFC Message-ID.
    private const string RelatedCommunicationAttribute = "sprk_relatedcommunication";
    private const string CommunicationLogicalName = "sprk_communication";
    private const string CommunicationIdAttribute = "sprk_communicationid";
    private const string CommunicationInternetMessageIdAttribute = "sprk_internetmessageid";

    // Task 157a: the communication's state. Its Access Permission is read through InheritedAccessPermission.Column, the one
    // constant for that column (ArchTest DocumentAccessPermissionWriterGuardTests).
    private const string StateCodeAttribute = "statecode";

    /// <summary>The alias of the communication joined by <see cref="ResolveByEmailMessageIdAsync"/>.</summary>
    internal const string CommunicationLinkAlias = "relatedcommunication";

    /// <summary>
    /// Task 132: a communication's regarding columns, in the SAME priority as <see cref="RelatedRecordAttributes"/>
    /// (matter &gt; project &gt; invoice &gt; work assignment). Each is a typed lookup to that one entity
    /// (<c>RecordContainerResolver</c>'s <c>sprk_communication</c> entry), so the reference names the same four types the
    /// document's own slots do.
    /// </summary>
    private static readonly string[] CommunicationRegardingAttributes =
        { "sprk_regardingmatter", "sprk_regardingproject", "sprk_regardinginvoice", "sprk_regardingworkassignment" };

    /// <summary>
    /// The DIRECT association slots, in the regarding priority of the polymorphic-resolver pattern (matter &gt;
    /// project &gt; invoice &gt; work assignment). The Office save path writes only this family — task 026's
    /// related-record card reads this SAME family (not <c>sprk_related*</c>, which the save path never writes;
    /// see <c>notes/026-slot-scope-decision.md</c>). Corrected 2026-09-14 — an earlier comment here pointed at
    /// <c>sprk_related*</c>, which was wrong and would have shown a blank card on every document the add-in
    /// itself filed.
    /// </summary>
    private static readonly string[] RelatedRecordAttributes =
        { "sprk_matter", "sprk_project", "sprk_invoice", "sprk_workassignment" };

    // Task 154 (review F1): sprk_parentdocument too, so a document saved under an .eml archive (an email document that carries
    // no communication link of its own) is recognised as one (ToResolution).
    private static readonly string[] LookupColumns =
        new[]
            {
                "sprk_documentid", GraphDriveIdAttribute, DocumentNameAttribute, FileNameAttribute, RelatedCommunicationAttribute,
                ParentDocumentAttribute,
            }
            .Concat(RelatedRecordAttributes)
            .ToArray();

    /// <summary>
    /// Per-type field semantics for task 026's related-record card: which attribute is NOT already carried by
    /// <see cref="EntityReference.Name"/> (Dataverse populates that from the entity's PRIMARY NAME attribute),
    /// and whether the primary name IS the number or the descriptive name.
    /// </summary>
    /// <remarks>
    /// Verified live 2026-09-14 (<c>EntityDefinitions(LogicalName='…')?$select=PrimaryNameAttribute</c>):
    /// <c>sprk_matter</c> and <c>sprk_project</c>'s PRIMARY NAME attribute IS their NUMBER
    /// (<c>sprk_matternumber</c> / <c>sprk_projectnumber</c>) — so <c>EntityReference.Name</c> is ALREADY the
    /// number for those two; their descriptive name (<c>sprk_mattername</c> / <c>sprk_projectname</c>) is a
    /// separate, non-primary column. <c>sprk_invoice</c> and <c>sprk_workassignment</c> are the opposite: their
    /// primary name IS the descriptive name (<c>sprk_name</c>), and the number
    /// (<c>sprk_invoicenumber</c> / <c>sprk_workassignmentnumber</c>) is the separate column. A card that read
    /// only <c>EntityReference.Name</c> would show a NUMBER labeled as a name for half the direct family, and a
    /// NAME with no number at all for the other half — this map is what closes that trap
    /// (<c>notes/026-slot-scope-decision.md</c> §3).
    /// </remarks>
    private static readonly IReadOnlyDictionary<string, (string ComplementaryColumn, bool PrimaryNameIsTheNumber)>
        ComplementaryDisplayFieldMap = new Dictionary<string, (string, bool)>(StringComparer.Ordinal)
        {
            ["sprk_matter"] = ("sprk_mattername", true),
            ["sprk_project"] = ("sprk_projectname", true),
            ["sprk_invoice"] = ("sprk_invoicenumber", false),
            ["sprk_workassignment"] = ("sprk_workassignmentnumber", false),
        };

    /// <summary>The related record's descriptive name and number (task 026), resolved together so a caller never
    /// sees one without having tried the other.</summary>
    public sealed record RelatedRecordDisplay(string? DisplayName, string? Number);

    /// <summary>
    /// Resolves the descriptive-name/number pair for a direct-slot related record (task 026 / FR-09). Called
    /// from the <c>resolve-identity</c> HANDLER — i.e. only AFTER <c>DocumentAuthorizationFilter</c> has already
    /// allowed <c>read</c> on the <c>sprk_document</c> — never from <see cref="ResolveAsync"/> itself, which
    /// runs before that check. The access model makes the document check equivalent to authorizing the related
    /// record too (record access &#8660; document access, enforced by <c>AuthorizationService</c>; see the
    /// slot-scope decision note §6), so no second authorization check is re-derived here. That equivalence covers the
    /// document's OWN slots only: a record reached through the document's communication
    /// (<see cref="ResolveDerivedRelatedRecordAsync"/>, task 132) is passed here only after the handler confirmed the
    /// caller's own Read on it.
    /// </summary>
    /// <remarks>
    /// Best-effort: if the complementary column cannot be read (the related record was deleted since the
    /// document row was stamped, a transient fault), this logs a warning and returns the half it does have
    /// rather than failing the whole identity response — a missing NUMBER (e.g. a pane-created Matter with no
    /// number yet, per the numbering hand-off, <c>notes/030-numbering-handoff.md</c>) is a card-rendering
    /// concern, not a 503.
    /// </remarks>
    public static async Task<RelatedRecordDisplay> ResolveRelatedRecordDisplayAsync(
        EntityReference relatedRecord,
        IGenericEntityService dataverse,
        ILogger logger,
        CancellationToken ct)
    {
        if (!ComplementaryDisplayFieldMap.TryGetValue(relatedRecord.LogicalName, out var mapping))
        {
            // Not one of the four direct slots this task scopes to — defensive only; FirstRelatedRecord never
            // returns anything outside RelatedRecordAttributes today.
            return new RelatedRecordDisplay(relatedRecord.Name, null);
        }

        string? complementary = null;
        try
        {
            var entity = await dataverse.RetrieveAsync(
                relatedRecord.LogicalName, relatedRecord.Id, new[] { mapping.ComplementaryColumn }, ct);
            complementary = entity.GetAttributeValue<string>(mapping.ComplementaryColumn);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Only the CALLER's cancellation propagates (the filter above). A cancellation or timeout that is not the
            // caller's (an HTTP client timeout surfaces as TaskCanceledException) is a failed optional read: no value, not a 500.
            logger.LogWarning(ex,
                "Document identity: could not read {Column} for {EntityType} {Id} for the related-record card; " +
                "it will render that field blank.",
                mapping.ComplementaryColumn, relatedRecord.LogicalName, relatedRecord.Id);
        }

        return mapping.PrimaryNameIsTheNumber
            ? new RelatedRecordDisplay(complementary, relatedRecord.Name)
            : new RelatedRecordDisplay(relatedRecord.Name, complementary);
    }

    /// <summary>A resolved identity. Carries metadata the caller must not emit until authorization has allowed it.</summary>
    /// <param name="DocumentId">The <c>sprk_document</c> id.</param>
    /// <param name="DocumentName"><c>sprk_documentname</c>.</param>
    /// <param name="FileName"><c>sprk_filename</c>.</param>
    /// <param name="RelatedRecord">The first populated DIRECT slot — a record the document itself carries.</param>
    /// <param name="RelatedCommunication">
    /// Task 132: <c>sprk_relatedcommunication</c>, the communication the document archives. Not a related record: the
    /// record it is filed to is DERIVED from it (<see cref="ResolveDerivedRelatedRecordAsync"/>), and only shown when the
    /// caller may read that record.
    /// </param>
    /// <param name="RelatedRecordIsDerived">
    /// spaarkeai-word-add-in-r1 task 154 (R1): <see langword="true"/> when <see cref="RelatedRecord"/> is set on an email
    /// document — one that carries <see cref="RelatedCommunication"/>, or (review F1) one saved under another document
    /// (<c>sprk_parentdocument</c>, an attachment saved under its .eml). Such a document's filing follows its communication's
    /// (the email filing mirror; earlier, the archive link), and its access follows the communication, not the record, so
    /// the document's authorization does not cover the record: the caller must confirm its own Read on it before showing it,
    /// exactly as for a record derived through the communication.
    /// </param>
    public sealed record Resolution(
        Guid DocumentId,
        string? DocumentName,
        string? FileName,
        EntityReference? RelatedRecord,
        EntityReference? RelatedCommunication = null,
        bool RelatedRecordIsDerived = false);

    /// <summary>Exactly one of the two is set: an identity, or the reason there is none.</summary>
    public sealed record Result(Resolution? Identity, string? NoIdentityReason)
    {
        public static Result None(string reason) => new(null, reason);
    }

    /// <summary>
    /// Validates the caller's URL. Empty, over-long or not an absolute URI → 400 ProblemDetails. A local path as a
    /// <c>file:</c> URI passes — it is a desktop file, answered as <see cref="ReasonNotCloudDocument"/>, not a
    /// malformed request.
    /// </summary>
    public static Uri ParseDocumentUrl(string? documentUrl)
    {
        if (string.IsNullOrWhiteSpace(documentUrl))
        {
            throw new SdapProblemException(
                "document_url_required", "Document URL Required",
                "documentUrl is required.", 400);
        }

        var trimmed = documentUrl.Trim();
        if (trimmed.Length > MaxDocumentUrlLength)
        {
            throw new SdapProblemException(
                "document_url_too_long", "Document URL Too Long",
                $"documentUrl exceeds {MaxDocumentUrlLength} characters.", 400);
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            throw new SdapProblemException(
                "document_url_malformed", "Malformed Document URL",
                "documentUrl is not an absolute URL.", 400);
        }

        return uri;
    }

    public static async Task<Result> ResolveAsync(
        Uri documentUrl,
        HttpContext httpContext,
        SpeFileStore speFileStore,
        IGenericEntityService dataverse,
        ILogger logger,
        CancellationToken ct)
    {
        // A file:// (or any non-web) URL is a document that lives on this machine. Graph has nothing to say.
        if (documentUrl.Scheme != Uri.UriSchemeHttps && documentUrl.Scheme != Uri.UriSchemeHttp)
            return Result.None(ReasonNotCloudDocument);

        var shared = await speFileStore.ResolveSharedItemAsUserAsync(httpContext, documentUrl, ct);
        switch (shared.Outcome)
        {
            case SpeSharedItemOutcome.NotFound:
                return Result.None(ReasonNotResolvable);

            case SpeSharedItemOutcome.AccessDenied:
                // Measured live 2026-09-10 (notes/012 §8): Graph answers 403 — NOT 404 — for a path that does not exist
                // inside an SPE container the caller CAN reach. SharePoint does not tell "no such item" from "not
                // yours", so neither can this route: a 403 is an answer ("not resolvable"), not an outage. Reporting it
                // as 503 would leave every missing file, and every file in another app's SPE container, "unavailable"
                // forever. The case it cannot distinguish — a broken container-type registration, where EVERY Spaarke
                // file would 403 — is surfaced here at Warning instead of being guessed at per request.
                logger.LogWarning(
                    "Document identity: Graph answered 403 for /shares on host {Host}. Expected for a missing path or " +
                    "another app's container; if Spaarke documents users can open also answer this, check the BFF " +
                    "app's SharePoint Embedded container-type registration and consent.",
                    documentUrl.Host);
                return Result.None(ReasonNotResolvable);

            case SpeSharedItemOutcome.Unavailable:
                throw Unavailable("Microsoft Graph could not be reached to identify this document. Try again.");
        }

        var row = await FindDocumentByGraphItemIdAsync(shared.ItemId!, dataverse, logger, ct);
        if (row is null)
            return Result.None(ReasonNotSpaarkeDocument);

        // SPIKE-1 link 3: sprk_graphitemid_uk keys on the item id ALONE (DocumentVersionEndpoints.cs:59-61), so the
        // drive is corroborated here. A recorded drive that differs means the row names some other file.
        var recordedDriveId = row.GetAttributeValue<string>(GraphDriveIdAttribute);
        if (!string.IsNullOrEmpty(recordedDriveId)
            && !string.Equals(recordedDriveId, shared.DriveId, StringComparison.Ordinal))
        {
            logger.LogWarning(
                "Document identity: drive-item {ItemId} matched sprk_document {DocumentId} by item id, but the row " +
                "records drive {RecordedDriveId} and Graph resolved drive {ResolvedDriveId}. Treated as NOT resolved.",
                shared.ItemId, row.Id, recordedDriveId, shared.DriveId);
            return Result.None(ReasonIdentityConflict);
        }

        if (string.IsNullOrEmpty(recordedDriveId))
        {
            // Every current writer stamps the drive; a row without one predates that. The item id is the key the
            // whole platform binds on (NFR-07), so the row still resolves — but the drive went unchecked.
            logger.LogWarning(
                "Document identity: sprk_document {DocumentId} has no sprk_graphdriveid; drive {ResolvedDriveId} " +
                "could not be corroborated. Resolving on the item id alone.",
                row.Id, shared.DriveId);
        }

        return new Result(ToResolution(row), null);
    }

    /// <summary>
    /// Task 112 (UAT round 11 item 4): the identity of a <c>sprk_document</c> named by its ID — the same
    /// <see cref="Resolution"/> <see cref="ResolveAsync"/> builds from a URL, from the same columns and the same four
    /// direct slots, for a document the pane identified by its stamp rather than by its URL (e.g. after Quick Save).
    /// Returns <see langword="null"/> when no row has this id; throws 503 (<c>identity_resolution_unavailable</c>) when
    /// Dataverse cannot answer — the same "absent vs. indeterminate" split as the URL path, never a guess.
    /// </summary>
    /// <remarks>
    /// Called from the <c>GET /api/documents/{documentId}/identity</c> HANDLER only, i.e. after
    /// <c>DocumentAuthorizationFilter("read")</c> allowed the caller on this id. The read itself is app-only (the
    /// <see cref="IGenericEntityService"/> seam, as on the URL path); it is the filter, not this read, that decides
    /// whether the caller may learn anything about the row.
    /// </remarks>
    public static async Task<Resolution?> ResolveByIdAsync(
        Guid documentId,
        IGenericEntityService dataverse,
        ILogger logger,
        CancellationToken ct)
    {
        Entity? row;
        try
        {
            row = await dataverse.RetrieveAsync(DocumentLogicalName, documentId, LookupColumns, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A wrapped cancellation is the caller's, not an outage (same rule as FindDocumentByGraphItemIdAsync).
            ct.ThrowIfCancellationRequested();

            if (IsByIdNotFound(ex))
                return null;

            logger.LogWarning(ex,
                "Document identity: Dataverse could not answer for sprk_document {DocumentId}; reporting unavailable, " +
                "NOT absent.",
                documentId);
            throw Unavailable("Dataverse could not be reached to identify this document. Try again.");
        }

        return row is null ? null : ToResolution(row);
    }

    /// <summary>
    /// Task 120 (UAT round 12 O6): the email's two keys, validated. <see cref="InternetMessageId"/> is the RFC 5322
    /// Message-ID Outlook reports; <see cref="ExchangeItemId"/> is the Exchange item id of the same message in the
    /// caller's mailbox, or <see langword="null"/>.
    /// </summary>
    public sealed record EmailKeys(string InternetMessageId, string? ExchangeItemId);

    /// <summary>
    /// Validates the keys of <c>POST /api/documents/resolve-email-identity</c>: <c>internetMessageId</c> is required,
    /// both are capped at <see cref="MaxEmailKeyLength"/>. 400 ProblemDetails otherwise — and the value is never echoed
    /// back (it identifies a message in someone's mailbox).
    /// </summary>
    public static EmailKeys ParseEmailKeys(string? internetMessageId, string? exchangeItemId)
    {
        var messageId = internetMessageId?.Trim();
        if (string.IsNullOrEmpty(messageId))
        {
            throw new SdapProblemException(
                "internet_message_id_required", "Internet Message ID Required",
                "internetMessageId is required.", 400);
        }

        if (messageId.Length > MaxEmailKeyLength)
        {
            throw new SdapProblemException(
                "internet_message_id_too_long", "Internet Message ID Too Long",
                $"internetMessageId exceeds {MaxEmailKeyLength} characters.", 400);
        }

        var itemId = exchangeItemId?.Trim();
        if (string.IsNullOrEmpty(itemId))
            return new EmailKeys(messageId, null);

        if (itemId.Length > MaxEmailKeyLength)
        {
            throw new SdapProblemException(
                "exchange_item_id_too_long", "Exchange Item ID Too Long",
                $"exchangeItemId exceeds {MaxEmailKeyLength} characters.", 400);
        }

        return new EmailKeys(messageId, string.Equals(itemId, messageId, StringComparison.Ordinal) ? null : itemId);
    }

    /// <summary>
    /// Task 120 (UAT round 12 O6), widened by task 132: the saved <c>.eml</c> <c>sprk_document</c> of an email —
    /// <c>sprk_isemailarchive = true</c> AND either (a) <c>sprk_emailmessageid</c> equal to either of the email's keys, or
    /// (b) <c>sprk_relatedcommunication</c> naming a <c>sprk_communication</c> whose <c>sprk_internetmessageid</c> is the
    /// email's RFC Message-ID — or <see langword="null"/> when none exists. When several exist (the same email saved to
    /// two records, or saved from the pane AND captured from a mailbox) the NEWEST by <c>createdon</c> wins across both,
    /// <c>sprk_documentid</c> breaking a tie so the answer is deterministic. Throws 503
    /// (<c>identity_resolution_unavailable</c>) when Dataverse cannot answer — never "not saved".
    /// </summary>
    /// <remarks>
    /// <para><b>Why the communication (task 132, owner UAT 2026-10-22).</b> Only the Office save stamps
    /// <c>sprk_emailmessageid</c>. The two other archive writers — mailbox capture
    /// (<c>IncomingCommunicationProcessor</c>) and the Spaarke-send archive (<c>CommunicationService</c>) — never do, but
    /// both set <c>sprk_relatedcommunication</c>, and that communication carries <c>sprk_internetmessageid</c>. Matching
    /// through the link answers "already saved" for every email captured or sent by Spaarke, existing rows included, with
    /// no backfill and no change to those writers (they belong to the communication projects). Only the RFC id is matched
    /// there: <c>sprk_internetmessageid</c> never holds an Exchange item id.</para>
    /// <para><b>One query.</b> The communication is an OUTER link (a pane save has none and must still match on its own
    /// key), and its condition sits in the SAME OR as the key conditions, so Dataverse applies one order and one
    /// <c>TopCount</c> across both branches — the newest-wins rule cannot differ between them, and there is no merge to
    /// get wrong. <c>sprk_isemailarchive = true</c> stays outside the OR, so a communication's attachment children (which
    /// carry the same link but are not archives) are never candidates. The link is many-to-one, so a document appears at
    /// most once.</para>
    /// <para><b>Why two keys.</b> <c>sprk_emailmessageid</c> holds the RFC Message-ID for every save since task 121
    /// (<c>OfficeEmailEnricher.ResolveStoredMessageId</c>). Before it, the task pane sent the Exchange item id
    /// (<c>Office.context.mailbox.item.itemId</c> — measured live 2026-10-08: every recent pane save stores an
    /// <c>AAMk…</c>/<c>AQMk…</c> value), and a request without a Message-ID (an older pane, a draft) still stores the
    /// item id. Matching only the RFC id would answer "not saved" for those emails, which is the report this route
    /// exists to fix. The Exchange item id is mailbox-specific, so it only ever matches a save made from the caller's
    /// own mailbox; the RFC id matches across mailboxes.</para>
    /// <para><b>One candidate, one authorization.</b> Only the newest row is returned; the route then authorizes the
    /// caller on THAT row. When the caller may not read it, the answer is 403 — an older copy the caller could read is
    /// deliberately not searched for: trying rows until one authorizes would turn the route into an oracle over which
    /// copies exist, and would cost one authorization per candidate on a single request.</para>
    /// <para>The query is app-only (the <see cref="IGenericEntityService"/> seam, as on the URL path); it is the
    /// route's <c>DocumentAuthorizationFilter</c>, not this read, that decides whether the caller may learn anything
    /// about the row. Condition values are query parameters, never interpolated.</para>
    /// </remarks>
    public static async Task<Resolution?> ResolveByEmailMessageIdAsync(
        EmailKeys keys,
        IGenericEntityService dataverse,
        ILogger logger,
        CancellationToken ct)
    {
        var query = new QueryExpression(DocumentLogicalName)
        {
            ColumnSet = new ColumnSet(LookupColumns),
            TopCount = 1,
        };
        query.Criteria.AddCondition(IsEmailArchiveAttribute, ConditionOperator.Equal, true);

        // Task 132: the communication the archive records, when it has one. OUTER, so a row without one still matches on
        // its own key; no columns are read from it.
        var communication = query.AddLink(
            CommunicationLogicalName, RelatedCommunicationAttribute, CommunicationIdAttribute, JoinOperator.LeftOuter);
        communication.EntityAlias = CommunicationLinkAlias;

        var anyKey = new FilterExpression(LogicalOperator.Or);
        anyKey.AddCondition(EmailMessageIdAttribute, ConditionOperator.Equal, keys.InternetMessageId);
        if (keys.ExchangeItemId is not null)
            anyKey.AddCondition(EmailMessageIdAttribute, ConditionOperator.Equal, keys.ExchangeItemId);
        anyKey.AddCondition(
            CommunicationLinkAlias, CommunicationInternetMessageIdAttribute, ConditionOperator.Equal, keys.InternetMessageId);
        query.Criteria.AddFilter(anyKey);
        query.AddOrder(CreatedOnAttribute, OrderType.Descending);
        query.AddOrder("sprk_documentid", OrderType.Descending);

        EntityCollection rows;
        try
        {
            rows = await dataverse.RetrieveMultipleAsync(query, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();

            // The message id is not logged: it identifies a message in the caller's mailbox.
            logger.LogWarning(ex,
                "Email identity: Dataverse could not answer the saved-email lookup; reporting unavailable, NOT " +
                "\"not saved\".");
            throw EmailLookupUnavailable();
        }

        var row = rows?.Entities.FirstOrDefault();
        return row is null ? null : ToResolution(row);
    }

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 157a (R11): the email's <c>sprk_communication</c>, found app-only by the key the archive lookup already
    /// matches communications on (<c>sprk_internetmessageid</c> = the email's RFC Message-ID): the record it is filed to
    /// (<see cref="CommunicationRecordOf"/>, the one rule the derived card uses) and its own <c>sprk_accesspermission</c>. One query, Active
    /// rows only; when several match, the newest by <c>createdon</c> wins, <c>sprk_communicationid</c> breaking a tie, as on the archive
    /// lookup. <see langword="null"/> when none matches. Throws 503 (<c>identity_resolution_unavailable</c>) when Dataverse cannot answer.
    /// </summary>
    /// <remarks>App-only, like every read in this type: nothing read here reaches a response until the caller's own checks on the
    /// communication and on its record have passed (<c>DocumentEmailIdentityFilter</c>). The Access Permission is read here, app-only, so a
    /// value that field security masks for the caller is still seen by the Restricted veto.</remarks>
    public static async Task<EmailCommunication?> FindEmailCommunicationAsync(
        string internetMessageId,
        IGenericEntityService dataverse,
        ILogger logger,
        CancellationToken ct)
    {
        var query = new QueryExpression(CommunicationLogicalName)
        {
            ColumnSet = new ColumnSet(CommunicationRegardingAttributes
                .Append(Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Column)
                .ToArray()),
            TopCount = 1,
        };
        query.Criteria.AddCondition(CommunicationInternetMessageIdAttribute, ConditionOperator.Equal, internetMessageId);
        query.Criteria.AddCondition(StateCodeAttribute, ConditionOperator.Equal, 0);
        query.AddOrder(CreatedOnAttribute, OrderType.Descending);
        query.AddOrder(CommunicationIdAttribute, OrderType.Descending);

        EntityCollection rows;
        try
        {
            rows = await dataverse.RetrieveMultipleAsync(query, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();

            // The message id is not logged: it identifies a message in the caller's mailbox.
            logger.LogWarning(ex,
                "Email identity: Dataverse could not answer the email's communication lookup; reporting unavailable, NOT " +
                "\"not saved\".");
            throw EmailLookupUnavailable();
        }

        var row = rows?.Entities.FirstOrDefault(r => r.Id != Guid.Empty);
        return row is null
            ? null
            : new EmailCommunication(
                row.Id,
                CommunicationRecordOf(row),
                row.GetAttributeValue<OptionSetValue>(Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Column)?.Value);
    }

    /// <summary>
    /// Task 157a: the email's communication as <see cref="FindEmailCommunicationAsync"/> read it, app-only.
    /// </summary>
    /// <param name="Id">The <c>sprk_communicationid</c>.</param>
    /// <param name="Record">The record it is filed to, or <see langword="null"/> when it is filed to none of the four types.</param>
    /// <param name="AccessPermission">Its own <c>sprk_accesspermission</c> value; <see langword="null"/> when not set (Standard).</param>
    public sealed record EmailCommunication(Guid Id, EntityReference? Record, int? AccessPermission);

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 143: the email's STANDALONE attachment documents — saved on their own, without the email
    /// (<c>SaveContentType.Attachment</c>): <c>sprk_document</c> rows that are not the email archive (<c>sprk_isemailarchive</c>
    /// false or empty), have no <c>.eml</c> parent (<c>sprk_parentdocument</c> empty), and are linked
    /// (<c>sprk_relatedcommunication</c>) to the <c>sprk_communication</c> whose <c>sprk_internetmessageid</c> is the email's RFC
    /// Message-ID. Only the id, the two names (<c>sprk_documentname</c>, <c>sprk_filename</c>) and (task 157a) the file size
    /// (<c>sprk_filesize</c>) are read.
    /// </summary>
    /// <remarks>
    /// App-only, like every read in this type: the caller decides which of them may be named to the user
    /// (<c>DocumentEmailIdentityFilter.ReadSavedAttachmentsAsync</c>, ADR-008 A1). A read that faults throws; that caller
    /// omits the field. The single attachment save stores no message id of its own: the communication link is its only link to
    /// the email, so an attachment saved before its email was identified (created Restricted, unlinked) is not found.
    /// </remarks>
    public static async Task<IReadOnlyList<DocumentEntity>> FindStandaloneEmailAttachmentsAsync(
        string internetMessageId,
        IGenericEntityService dataverse,
        CancellationToken ct)
    {
        var query = new QueryExpression(DocumentLogicalName)
        {
            ColumnSet = new ColumnSet(DocumentNameAttribute, FileNameAttribute, FileSizeAttribute),
        };
        query.Criteria.AddCondition(ParentDocumentAttribute, ConditionOperator.Null);
        var notArchive = new FilterExpression(LogicalOperator.Or);
        notArchive.AddCondition(IsEmailArchiveAttribute, ConditionOperator.Equal, false);
        notArchive.AddCondition(IsEmailArchiveAttribute, ConditionOperator.Null);
        query.Criteria.AddFilter(notArchive);

        var communication = query.AddLink(
            CommunicationLogicalName, RelatedCommunicationAttribute, CommunicationIdAttribute, JoinOperator.Inner);
        communication.LinkCriteria.AddCondition(
            CommunicationInternetMessageIdAttribute, ConditionOperator.Equal, internetMessageId);

        var rows = await dataverse.RetrieveMultipleAsync(query, ct);
        return ((IEnumerable<Entity>?)rows?.Entities ?? Array.Empty<Entity>())
            .Where(row => row.Id != Guid.Empty)
            .Select(row => new DocumentEntity
            {
                Id = row.Id.ToString("D"),
                Name = row.GetAttributeValue<string>(DocumentNameAttribute) ?? string.Empty,
                FileName = row.GetAttributeValue<string>(FileNameAttribute),
                // The same mapping as the child read (IDocumentDataverseService.GetDocumentsByParentAsync): a whole-number column.
                FileSize = row.Contains(FileSizeAttribute) ? row.GetAttributeValue<int>(FileSizeAttribute) : null,
            })
            .ToList();
    }

    /// <summary>
    /// Task 171: the documents the email's own attachment rows (<c>sprk_communicationattachment</c>) point at, each under the
    /// ATTACHMENT's name (<c>sprk_name</c>) with the document's size. An email sent from Spaarke attaches a document that is
    /// already saved: it is no child of the <c>.eml</c>, so without this the pane offers to save a second copy of it.
    /// </summary>
    /// <remarks>
    /// App-only, as <see cref="FindStandaloneEmailAttachmentsAsync"/>: the caller checks <c>read</c> on each before it is named.
    /// A document with no recorded size is left out: the document may have changed since it was sent, and the pane tells the sent
    /// file from a changed one by its size only. Its name in the pane is the attachment's, never the document's own.
    /// </remarks>
    public static async Task<IReadOnlyList<DocumentEntity>> FindAttachedDocumentsAsync(
        Guid communicationId,
        IGenericEntityService dataverse,
        CancellationToken ct)
    {
        const string alias = "doc";
        var query = new QueryExpression("sprk_communicationattachment")
        {
            ColumnSet = new ColumnSet("sprk_name", "sprk_document"),
        };
        query.Criteria.AddCondition("sprk_communication", ConditionOperator.Equal, communicationId);
        var document = query.AddLink(DocumentLogicalName, "sprk_document", "sprk_documentid", JoinOperator.Inner);
        document.EntityAlias = alias;
        document.Columns = new ColumnSet(FileSizeAttribute);

        var rows = await dataverse.RetrieveMultipleAsync(query, ct);
        return ((IEnumerable<Entity>?)rows?.Entities ?? Array.Empty<Entity>())
            .Select(row => (
                Document: row.GetAttributeValue<EntityReference>("sprk_document"),
                Name: row.GetAttributeValue<string>("sprk_name"),
                Size: row.GetAttributeValue<AliasedValue>($"{alias}.{FileSizeAttribute}")?.Value as int?))
            .Where(r => r.Document is { } linked && linked.Id != Guid.Empty && !string.IsNullOrWhiteSpace(r.Name) && r.Size is > 0)
            .Select(r => new DocumentEntity
            {
                Id = r.Document!.Id.ToString("D"),
                Name = r.Name!,
                FileName = r.Name,
                FileSize = r.Size,
            })
            .ToList();
    }

    /// <summary>The one place a <c>sprk_document</c> row becomes a <see cref="Resolution"/> — shared by the URL, the
    /// id and the email paths so the routes cannot drift on names or slot order.</summary>
    private static Resolution ToResolution(Entity row)
    {
        var related = FirstRelatedRecord(row);
        var communication = row.GetAttributeValue<EntityReference>(RelatedCommunicationAttribute) is { } linked
            && linked.Id != Guid.Empty
                ? linked
                : null;

        // Review F1 (task 154): a document saved under an .eml archive carries only sprk_parentdocument, and the mirror files it
        // with its communication too.
        var savedUnderAnotherDocument = row.GetAttributeValue<EntityReference>(ParentDocumentAttribute) is { } parent
            && parent.Id != Guid.Empty;

        // R1 (task 154): an email document's own slot is its communication's filing, so it is shown only after a Read check.
        return new(
            row.Id,
            row.GetAttributeValue<string>(DocumentNameAttribute),
            row.GetAttributeValue<string>(FileNameAttribute),
            related,
            communication,
            RelatedRecordIsDerived: related is not null && (communication is not null || savedUnderAnotherDocument));
    }

    /// <summary>
    /// Task 132: the record a document is filed to THROUGH its communication — the first populated regarding of
    /// <see cref="Resolution.RelatedCommunication"/>, in <see cref="CommunicationRegardingAttributes"/> order — for a
    /// document that carries no direct slot of its own (a mailbox-captured or Spaarke-sent archive files the
    /// communication, not the document). <c>Record</c> is <see langword="null"/> when the document has a direct slot (the
    /// communication is then not read at all), has no communication, the communication is filed to none of the four, or
    /// it cannot be read. <c>Undetermined</c> is <see langword="true"/> only in the last case: the communication may be
    /// filed, so the answer must not read as "not filed" (the handler sends <c>RelatedRecordWithheld</c>).
    /// </summary>
    /// <remarks>
    /// <para><b>DERIVED, so not covered by the document's authorization.</b> The record-access ⇔ document-access rule
    /// (<c>notes/026-slot-scope-decision.md</c> §6) holds for the document's own slots. It does not hold here: an
    /// external participant may read an email without reading the matter it is filed to. The caller must therefore
    /// confirm the user's own Read on the returned record before showing it (the identity handler does, with
    /// <c>CallerRecordAccessProbe</c>), and must not pass it to <see cref="ResolveRelatedRecordDisplayAsync"/> before.</para>
    /// <para>Best-effort: the card is optional. A failed read is logged and answered <see langword="null"/>; it never
    /// turns the identity answer into a 503. The read is app-only, like every other read in this type.</para>
    /// </remarks>
    public static async Task<(EntityReference? Record, bool Undetermined)> ResolveDerivedRelatedRecordAsync(
        Resolution identity,
        IGenericEntityService dataverse,
        ILogger logger,
        CancellationToken ct)
    {
        if (identity.RelatedRecord is not null || identity.RelatedCommunication is not { } communication)
            return (null, false);

        Entity row;
        try
        {
            row = await dataverse.RetrieveAsync(
                CommunicationLogicalName, communication.Id, CommunicationRegardingAttributes, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Only the CALLER's cancellation propagates. A cancellation or timeout that is not the caller's (an HTTP client
            // timeout surfaces as TaskCanceledException) is a failed optional read: no card, never a 500.
            logger.LogWarning(ex,
                "Document identity: could not read sprk_communication {CommunicationId} of sprk_document {DocumentId} " +
                "for the related-record card; the card is omitted.",
                communication.Id, identity.DocumentId);
            return (null, true);
        }

        return row is null ? (null, true) : (CommunicationRecordOf(row), false);
    }

    /// <summary>
    /// Task 132's communication read, shared (spaarkeai-word-add-in-r1 task 143, fix B): the columns
    /// <see cref="ResolveDerivedRelatedRecordAsync"/> reads from a <c>sprk_communication</c>. The attachments add's filing rule
    /// (<c>EmailAttachmentAddPlanner.IsPlacedHereAsync</c>) reads the same columns and picks the record with
    /// <see cref="CommunicationRecordOf"/>, so the pane and the server cannot disagree on which record a communication names.
    /// </summary>
    internal static IReadOnlyList<string> CommunicationRecordColumns => CommunicationRegardingAttributes;

    /// <summary>
    /// The record a <c>sprk_communication</c> row is filed to: its first populated regarding lookup, in
    /// <see cref="CommunicationRegardingAttributes"/> order, or <see langword="null"/> when none is.
    /// </summary>
    internal static EntityReference? CommunicationRecordOf(Entity communication)
        => CommunicationRegardingAttributes
            .Select(communication.GetAttributeValue<EntityReference>)
            .FirstOrDefault(r => r is not null && r.Id != Guid.Empty);

    /// <summary>
    /// Whether a BY-ID retrieve failed because the row does not exist: <c>0x80040217 ObjectDoesNotExist</c> anywhere
    /// in the inner chain (<see cref="RecordContainerResolver.IsRecordNotFound"/>, typed on the fault code). The
    /// alternate-key code <c>0x80060891</c> and the client's own alternate-key message do not apply to a by-id read,
    /// so they are deliberately not matched here.
    /// </summary>
    private static bool IsByIdNotFound(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (RecordContainerResolver.IsRecordNotFound(current))
                return true;
        }

        return false;
    }

    /// <summary>The first populated direct association slot, in <see cref="RelatedRecordAttributes"/> order.</summary>
    private static EntityReference? FirstRelatedRecord(Entity row)
        => RelatedRecordAttributes
            .Select(row.GetAttributeValue<EntityReference>)
            .FirstOrDefault(r => r is not null && r.Id != Guid.Empty);

    /// <summary>
    /// <c>sprk_document</c> by SPE drive-item id through <c>sprk_graphitemid_uk</c>, or <c>null</c> when no row
    /// carries it. Throws 503 when Dataverse cannot answer — including when the alternate key itself is unhealthy.
    /// </summary>
    private static async Task<Entity?> FindDocumentByGraphItemIdAsync(
        string graphItemId,
        IGenericEntityService dataverse,
        ILogger logger,
        CancellationToken ct)
    {
        try
        {
            // The RAW item id. sprk_graphitemid is an opaque SPE drive-item id — a STRING, not a GUID — so the match
            // is exact-string and ADR-044 GUID canonicalization does NOT apply (ComposeCreateOnSavePromoter.cs:336-339).
            return await dataverse.RetrieveByAlternateKeyAsync(
                DocumentLogicalName,
                new KeyAttributeCollection { { GraphItemIdAttribute, graphItemId } },
                LookupColumns,
                ct);
        }
        catch (InvalidOperationException ex) when (IsAlternateKeyNotFound(ex))
        {
            return null;
        }
        catch (InvalidOperationException ex)
        {
            // DataverseServiceClientImpl wraps a cancellation too; the caller's cancellation is not an outage.
            ct.ThrowIfCancellationRequested();

            // Deliberately no column-query fallback (see the type's remarks): a duplicated or not-Active key is
            // "cannot determine", never a guessed row.
            logger.LogWarning(ex,
                "Document identity: Dataverse could not answer for drive-item {ItemId}; reporting unavailable, NOT " +
                "absent. If this persists, check sprk_graphitemid_uk (scripts/Verify-ComposeIdentityKey.ps1).",
                graphItemId);
            throw Unavailable("Dataverse could not be reached to identify this document. Try again.");
        }
    }

    /// <summary>
    /// Whether an alternate-key retrieve failed because the row does not exist. <c>DataverseServiceClientImpl</c>
    /// wraps EVERY failure — absent row, broken key, outage — in one <see cref="InvalidOperationException"/>, so the
    /// cause is read off the inner chain: the ObjectDoesNotExist fault code (locale-independent, see
    /// <see cref="RecordContainerResolver.IsRecordNotFound"/>), or the message that client throws itself when the
    /// retrieve returns no entity. That message is our own literal, not a localized Dataverse string.
    ///
    /// <para>The alternate-key miss code <c>0x80060891</c> is a DIFFERENT code from <c>0x80040217
    /// ObjectDoesNotExist</c>, which Dataverse returns only for a by-id retrieve. It is matched by
    /// <see cref="DataverseServiceClientImpl.IsAlternateKeyNoMatch"/> (exact code, never a range: <c>0x80060892</c>
    /// is one integer away and means duplicate / not-Active key, which MUST keep answering 503 — NFR-07). Task 042
    /// UAT (2026-09-18): without it, every genuinely-new Word document answered 503 ("Couldn't check this
    /// document"); measured read-only on dev, <c>GET sprk_documents(sprk_graphitemid='&lt;absent&gt;')</c> →
    /// <c>404 0x80060891</c>. The check moved to the shared classifier for #2292 with no change in behaviour.</para>
    /// </summary>
    private static bool IsAlternateKeyNotFound(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (RecordContainerResolver.IsRecordNotFound(current))
                return true;

            if (DataverseServiceClientImpl.IsAlternateKeyNoMatch(current))
                return true;

            if (current.Message.Contains("not found with provided alternate key values", StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    /// <summary>
    /// The one 503 the email-identity route gives when the answer cannot be determined — Dataverse not answering the
    /// lookup, or the access check faulting (<c>DocumentEmailIdentityFilter</c>). One factory, so the two are the same
    /// answer byte for byte and cannot drift apart.
    /// </summary>
    internal static SdapProblemException EmailLookupUnavailable()
        => Unavailable("Dataverse could not be reached to check whether this email is saved. Try again.");

    private static SdapProblemException Unavailable(string detail)
        => new("identity_resolution_unavailable", "Document Identity Unavailable", detail, 503);
}
