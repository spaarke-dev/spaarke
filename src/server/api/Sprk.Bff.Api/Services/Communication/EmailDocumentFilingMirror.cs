using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Documents;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// THE owner of invariant E-1 on the re-file path (spaarkeai-word-add-in-r1 task 154): every email document of an email
/// communication C carries C's filing. Run by <see cref="RecordOwnershipResolver.ReparentAsync"/> after a re-file of C that
/// moves one of C's own ownership-parent lookups (owner 2026-12-05, option B): each email document of C is re-filed to C's
/// filing as re-read then, through task 159's document re-file core, re-aligned up to <see cref="MaxAlignAttempts"/> times,
/// and an unfinished result is marked on C (<see cref="PendingMarkerColumn"/>) for task 158's pass.
/// </summary>
/// <remarks>
/// <para><b>Email documents</b> (uac-r2 review R2-S4: <c>sprk_isemailarchive</c>, <c>sprk_relatedcommunication</c> and
/// <c>sprk_parentdocument</c> only, never <c>sprk_sourcetype</c>): every document whose <c>sprk_relatedcommunication</c> is C
/// (its .eml archives and its attachments), and every document whose <c>sprk_parentdocument</c> is an .eml archive of C. A
/// communication of another type (a chat or ACS message) and an invoice-submission email (a document of it carries
/// <c>sprk_restrictedbysubmission</c>) are not mirrored. A Suggested (unconfirmed) filing writes nothing (owner Q1).</para>
/// <para><b>What is written</b> (<see cref="EmailDocumentFilingMap"/>, THE shared mapping; owner 2026-12-05, option A): C's
/// governing record (<c>EmailDocumentFilingMap.GoverningOf</c>: the record D-218's archive link links — the first of C's
/// records, primary first, that <see cref="DocumentAssociationMap"/> maps) in the column that map gives it (the direct lookup of
/// a matter, project, invoice or work assignment; a related column for an event or a contact, and then nothing goes direct),
/// every other record in its <c>sprk_related{type}</c> column, and every stale direct or related value the mapping owns
/// cleared — all in ONE conditional update per document, so a
/// failure leaves the old filing whole (uac-r2 condition 2). Nothing else.</para>
/// <para><b>Order without a lock</b> (review M1 / P-A): C's owner settles at its version (#2143); then each document re-files at
/// ITS version (a conditional write, so a concurrent writer's change is never overwritten — the next pass re-reads it); then C
/// and its documents are read again, and the documents re-aligned to the latest filing, at most <see cref="MaxAlignAttempts"/>
/// passes. Unfinished: C's inherited access value is refreshed, the marker is written, and the writer answers
/// <c>refile_unfinished</c> (<see cref="RecordOwnerResolution.DocumentFilingUnfinished"/>).</para>
/// <para><b>Who acts</b> (review M5): before C's change is written, <see cref="Session.RefuseBeforeWriteAsync"/> asks the
/// caller's Read and AppendTo on every record the documents would name (direct and related). The documents are then written
/// app-only through <see cref="DocumentRefileCaller.None"/> (K1: only the columns C's filing maps to, only C's stored records, and
/// a direct column only for C's governing record as this mirror read it — uac-r2 condition 1), with the caller of C's re-file as the F3
/// caller of a document that follows C out of a secure record.</para>
/// <para><b>Lifetime.</b> Scoped (the <see cref="SecureChildReconciler"/> the core composes is). The resolver, a singleton,
/// resolves it from a scope of its own per re-file (the constructor cycle resolver → mirror → core → resolver is broken there,
/// uac-r2 review R2-S8 N1). A document's own re-file never runs it again: <see cref="AppliesTo"/> is false for
/// <c>sprk_document</c> (review N2).</para>
/// <para>Component Justification (CLAUDE.md §11): (1) Existing — <see cref="SecureChildReconciler"/> re-owns and re-shares C's
/// documents but writes no record lookup; <c>CoreAncestorResolver</c> stamps none on a document; <c>StageArchiveRecordLink</c>
/// links an outbound archive once, at create. (2) Extension — the reconciler only re-owns and must not become a second re-file
/// path; the mirror composes it, task 159's core and THE mapping instead of copying any of them. (3) Cost of doing nothing —
/// re-filing or clearing an email moves the communication only: its .eml and attachments stay filed to the old record (owner
/// check 2026-12-02).</para>
/// </remarks>
public sealed class EmailDocumentFilingMirror
{
    /// <summary>
    /// THE retry marker on <c>sprk_communication</c> (uac-r2 marker review 2026-12-05): Multiline Text, nullable, a small JSON
    /// value (<see cref="EmailDocumentFilingPendingMarker"/>: when it was set, C's filing records, the documents still to move).
    /// Set by this mirror when C's email documents could not all be brought to C's filing; cleared ONLY by task 158's pass,
    /// after a read-back shows them aligned. BFF-owned (<c>InheritedAccessPermission.BffOwnedCommunicationColumns</c>) and
    /// field-secured (<c>scripts/Set-ThreadFlagFieldSecurity.ps1</c>); never returned by the external plane.
    /// </summary>
    public const string PendingMarkerColumn = "sprk_documentfilingpending";

    /// <summary>The stable code of an unfinished re-file of C's documents (review M3).</summary>
    public const string UnfinishedReasonCode = "refile_unfinished";

    /// <summary>
    /// The fixed sentence every writer surfaces for <see cref="UnfinishedReasonCode"/>; it names no record. Review R1-4: it promises
    /// nothing (no automatic retry, and no "try again": re-sending the same filing moves no parent lookup, so it would not run the
    /// mirror).
    /// </summary>
    public const string UnfinishedMessage =
        "The communication was re-filed, but some of its email documents could not be moved with it ("
        + UnfinishedReasonCode + ").";

    /// <summary>
    /// The ProblemDetails title of every 409 <see cref="UnfinishedReasonCode"/> (ADR-019): the communication's change WAS saved,
    /// so the answer never says "Record not saved".
    /// </summary>
    public const string UnfinishedTitle = "Documents not moved";

    /// <summary>How many passes re-file the documents before the result is unfinished (uac-r2 review R2-S6).</summary>
    internal const int MaxAlignAttempts = 3;

    /// <summary>The most email documents one communication's listing reads; past it the result is unfinished, never a prefix.</summary>
    internal const int MaxEmailDocuments = 500;

    /// <summary>The <c>Source</c> tag of each changed document's index refresh.</summary>
    internal const string IndexSourceTag = "EmailDocumentFilingMirror";

    /// <summary>Review M5: the refusal reason when the caller may not file the documents under a record. Names nothing.</summary>
    internal const string TargetUnavailableReason =
        "a record the communication's email documents would be filed to is not available to file under; nothing was written";

    /// <summary>Review M5: the refusal reason when that could not be checked (fail closed). Names nothing.</summary>
    internal const string TargetUncheckedReason =
        "whether the caller may file the communication's email documents under its records could not be checked; nothing was written";

    private const string CommunicationTable = "sprk_communication";
    private const string DocumentTable = "sprk_document";
    private const string CommunicationTypeColumn = "sprk_communicationtype";
    private const string AssociationStatusColumn = "sprk_associationstatus";
    private const string RelatedCommunicationColumn = "sprk_relatedcommunication";
    private const string ParentDocumentColumn = "sprk_parentdocument";
    private const string EmailArchiveColumn = "sprk_isemailarchive";
    private const string DriveIdColumn = "sprk_graphdriveid";
    private const string ItemIdColumn = "sprk_graphitemid";
    private const string FileNameColumn = "sprk_filename";
    private const string VersionNumberColumn = "versionnumber";
    private const string RegardingRecordIdColumn = "sprk_regardingrecordid";

    private static readonly string[] CommunicationColumns = RegardingFieldMap.AllRegardingFields
        .Append(RegardingRecordIdColumn).Append(CommunicationTypeColumn).Append(AssociationStatusColumn).ToArray();

    private static readonly string[] DocumentColumns = EmailDocumentFilingMap.OwnedColumns
        .Concat(new[]
        {
            RelatedCommunicationColumn, ParentDocumentColumn, EmailArchiveColumn, InheritedAccessPermission.SubmissionMarkerColumn,
            DriveIdColumn, ItemIdColumn, FileNameColumn, VersionNumberColumn,
        })
        .ToArray();

    private readonly IRecordOwnershipResolver _ownership;
    private readonly CoreAncestorRestamper _restamper;
    private readonly SecureChildReconciler _children;
    private readonly IGenericEntityService _appOnly;
    private readonly ILogger<EmailDocumentFilingMirror> _logger;
    private readonly IRelocatedFileIndexing? _indexing;

    /// <param name="appOnly">THE app-only <see cref="IGenericEntityService"/> (the BFF's own identity, as registered): the
    /// documents are written through it and <see cref="DocumentRefileCaller.None"/> reads through it (task 159 K2).</param>
    /// <param name="indexing">The index refresh of each changed document, through the AI PublicContracts facade (ADR-013 path C:
    /// this is CRUD code and never takes the AI-internal enqueuer); <c>null</c> in a composition without it (none runs).</param>
    public EmailDocumentFilingMirror(
        IRecordOwnershipResolver ownership,
        CoreAncestorRestamper restamper,
        SecureChildReconciler children,
        IGenericEntityService appOnly,
        ILogger<EmailDocumentFilingMirror> logger,
        IRelocatedFileIndexing? indexing = null)
    {
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _restamper = restamper ?? throw new ArgumentNullException(nameof(restamper));
        _children = children ?? throw new ArgumentNullException(nameof(children));
        _appOnly = appOnly ?? throw new ArgumentNullException(nameof(appOnly));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _indexing = indexing;
    }

    /// <summary>Whether a re-file of <paramref name="table"/> runs the mirror: <c>sprk_communication</c> only (review N2).</summary>
    public static bool AppliesTo(string? table) =>
        string.Equals(table?.Trim(), CommunicationTable, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// What every email document of <paramref name="communication"/> holds in each column the mapping owns
    /// (<c>EmailDocumentFilingMap.TargetsFor</c> over THE shared reading of its filing, <see cref="EmailDocumentFilingMap.FilingOf"/>:
    /// its governing record in the column <see cref="DocumentAssociationMap"/> gives it, the others in their related columns),
    /// or <see langword="null"/> when its filing is Suggested (unconfirmed: owner Q1, nothing is written). THE one entry point for
    /// the archive create, this mirror and task 158's pass.
    /// </summary>
    public static IReadOnlyDictionary<string, EntityReference?>? TargetsOf(Entity communication)
    {
        ArgumentNullException.ThrowIfNull(communication);
        if (communication.GetAttributeValue<OptionSetValue>(AssociationStatusColumn)?.Value == AssociationStatusCodes.Suggested)
            return null;

        return EmailDocumentFilingMap.TargetsFor(communication, RegardingFieldMap.All);
    }

    /// <summary>One re-file of a communication, as the resolver runs it (<see cref="Session"/>).</summary>
    public Session Begin(RecordReparent request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new Session(this, request);
    }

    /// <summary>Whether <paramref name="document"/> already holds <paramref name="targets"/> in every owned column.</summary>
    internal static bool Aligned(Entity document, IReadOnlyDictionary<string, EntityReference?> targets) =>
        ChangesFor(document, targets).Count == 0;

    /// <summary>The owned columns of <paramref name="document"/> that differ from <paramref name="targets"/>, with the value
    /// each must take (<see langword="null"/>: cleared).</summary>
    internal static IReadOnlyDictionary<string, EntityReference?> ChangesFor(
        Entity document, IReadOnlyDictionary<string, EntityReference?> targets)
    {
        var changes = new Dictionary<string, EntityReference?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (column, target) in targets)
        {
            var held = document.GetAttributeValue<EntityReference>(column)?.Id ?? Guid.Empty;
            if (held != (target?.Id ?? Guid.Empty))
                changes[column] = target;
        }

        return changes;
    }

    /// <summary>
    /// Review R2-S5, under option A: whether <paramref name="changes"/> leave <paramref name="document"/> filed under the same
    /// parents in the same primary order (<see cref="RecordOwnershipContext.OrderedParentsOf"/>, the order its owner is decided
    /// in) with the same Secure-only parents — a record that only moves between columns without changing which parent governs
    /// (a secondary moved from a direct column to its related twin). The resolver confirms it on the row it reads, or holds it.
    /// A change that moves the governing parent (the governing record moved into its direct column ahead of another record) is
    /// NOT one:
    /// it is an ordinary re-file, so the owner, the access floor, secure-child status and the container follow it.
    /// </summary>
    internal static bool ParentsUnchangedBy(Entity document, IReadOnlyDictionary<string, EntityReference?> changes)
    {
        var after = new Entity(document.LogicalName, document.Id);
        foreach (var (column, value) in document.Attributes)
            after[column] = value;
        foreach (var (column, value) in changes)
        {
            if (value is null || value.Id == Guid.Empty)
                after.Attributes.Remove(column);
            else
                after[column] = value;
        }

        return RecordOwnershipContext.OrderedParentsOf(document).SequenceEqual(RecordOwnershipContext.OrderedParentsOf(after))
               && RecordOwnershipContext.SecureOnlyParentsOf(document).ToHashSet()
                   .SetEquals(RecordOwnershipContext.SecureOnlyParentsOf(after));
    }

    private static bool IsEmail(Entity communication) =>
        communication.GetAttributeValue<OptionSetValue>(CommunicationTypeColumn)?.Value == (int)CommunicationType.Email;

    private static bool IsSubmissionDocument(Entity document) =>
        document.GetAttributeValue<bool?>(InheritedAccessPermission.SubmissionMarkerColumn) == true;

    private static string? VersionOf(Entity document) =>
        !string.IsNullOrWhiteSpace(document.RowVersion)
            ? document.RowVersion
            : document.Attributes.TryGetValue(VersionNumberColumn, out var version) && version is not null
                ? Convert.ToString(version, System.Globalization.CultureInfo.InvariantCulture)
                : null;

    /// <summary>
    /// Every email document of <paramref name="communicationId"/> (see the class remarks), read app-only, its .eml archives first.
    /// More than <see cref="MaxEmailDocuments"/> in one listing throws (the caller answers unfinished): never a silent prefix.
    /// </summary>
    private async Task<IReadOnlyList<Entity>> ReadEmailDocumentsAsync(Guid communicationId, CancellationToken ct)
    {
        var own = new QueryExpression(DocumentTable)
        {
            ColumnSet = new ColumnSet(DocumentColumns),
            PageInfo = new PagingInfo { Count = MaxEmailDocuments, PageNumber = 1 },
        };
        own.Criteria.AddCondition(RelatedCommunicationColumn, ConditionOperator.Equal, communicationId);
        var linked = await _appOnly.RetrieveMultipleAsync(own, ct).ConfigureAwait(false);
        if (linked.MoreRecords)
            throw new InvalidOperationException($"More than {MaxEmailDocuments} documents link to the communication.");

        var documents = linked.Entities.ToDictionary(d => d.Id);
        var archives = linked.Entities
            .Where(d => d.GetAttributeValue<bool?>(EmailArchiveColumn) == true)
            .Select(d => (object)d.Id)
            .ToArray();
        if (archives.Length > 0)
        {
            var children = new QueryExpression(DocumentTable)
            {
                ColumnSet = new ColumnSet(DocumentColumns),
                PageInfo = new PagingInfo { Count = MaxEmailDocuments, PageNumber = 1 },
            };
            children.Criteria.AddCondition(ParentDocumentColumn, ConditionOperator.In, archives);
            var saved = await _appOnly.RetrieveMultipleAsync(children, ct).ConfigureAwait(false);
            if (saved.MoreRecords)
                throw new InvalidOperationException($"More than {MaxEmailDocuments} documents are saved under the communication's archives.");

            foreach (var child in saved.Entities)
                documents.TryAdd(child.Id, child);
        }

        // Review K6: C's .eml archives first, then the documents saved under them or linked to C, so a pass re-files an archive
        // before any child whose membership in C is read through it.
        return documents.Values
            .OrderByDescending(d => d.GetAttributeValue<bool?>(EmailArchiveColumn) == true)
            .ThenBy(d => d.Id)
            .ToArray();
    }

    /// <summary>
    /// The passes (see the class remarks). <see langword="true"/> when the documents hold C's filing (or there is nothing to
    /// mirror); <see langword="false"/> when they still differ after <see cref="MaxAlignAttempts"/> passes. Each re-filed
    /// document is added to <paramref name="changed"/>; what the last read showed is left in <paramref name="findings"/> for the
    /// marker. Throws on a read fault (the caller answers unfinished).
    /// </summary>
    private async Task<bool> AlignPassesAsync(
        Guid communicationId, SecureRemovalCaller? refiler, Dictionary<Guid, Entity> changed, PassFindings findings)
    {
        for (var attempt = 0; ; attempt++)
        {
            findings.Pending = null; // unknown until this attempt's listing is read
            var communication = await _appOnly
                .RetrieveAsync(CommunicationTable, communicationId, CommunicationColumns, CancellationToken.None)
                .ConfigureAwait(false);
            findings.Filing = EmailDocumentFilingMap.FilingOf(communication, RegardingFieldMap.All);
            if (!IsEmail(communication) || TargetsOf(communication) is not { } targets)
                return true;

            var documents = await ReadEmailDocumentsAsync(communicationId, CancellationToken.None).ConfigureAwait(false);
            if (documents.Any(IsSubmissionDocument))
            {
                _logger.LogInformation(
                    "Email-document mirror: communication {CommunicationId} is an invoice-submission email; its documents are not mirrored.",
                    communicationId);
                return true;
            }

            var misaligned = documents.Where(d => !Aligned(d, targets)).ToArray();
            findings.Pending = misaligned.Select(d => d.Id).ToArray();
            if (misaligned.Length == 0)
                return true;
            if (attempt >= MaxAlignAttempts)
                return false;

            // Uac-r2 condition 1: the governing record the core may write into a direct column is the one THIS read of C names,
            // through THE same reading and choice the core makes on its own read.
            var governing = EmailDocumentFilingMap.GoverningOf(communication, RegardingFieldMap.All);
            foreach (var document in misaligned)
            {
                if (await RefileDocumentAsync(communicationId, document, targets, governing, refiler).ConfigureAwait(false))
                {
                    changed[document.Id] = document;
                    // Review S10 / S12: the document's stored value follows its new filing now (max of its own narrowing and
                    // what its parents give), not a reconcile cycle later. Never throws.
                    await _restamper.RefreshInheritedAccessPermissionAsync(DocumentTable, document.Id, CancellationToken.None)
                        .ConfigureAwait(false);
                }
            }
        }
    }

    /// <summary>
    /// One document through task 159's core, written at its own version: every owned column that changes — the new direct
    /// value, the others moved to related, and every stale value cleared — in ONE conditional update (uac-r2 condition 2), so a
    /// failure leaves the document's old filing whole. <see langword="true"/> when written; a denial, a refusal, a version
    /// conflict or a fault is logged and answers <see langword="false"/> (the next pass reads it again).
    /// </summary>
    private async Task<bool> RefileDocumentAsync(
        Guid communicationId, Entity document, IReadOnlyDictionary<string, EntityReference?> targets, EntityReference? governing,
        SecureRemovalCaller? refiler)
    {
        var changes = ChangesFor(document, targets);
        if (VersionOf(document) is not { } version)
        {
            _logger.LogWarning(
                "Email-document mirror: document {DocumentId} of communication {CommunicationId} carries no row version, so it is "
                + "not written (a conditional write needs one).", document.Id, communicationId);
            return false;
        }

        var fields = changes.ToDictionary(c => c.Key, c => c.Value is null ? (object)DBNull.Value : c.Value);

        // Task 188 r4e: an app-only document write asks THE refusal first. The mapping never names a D7 link, the Access
        // Permission or a BFF-owned column, so a refusal here is a mapping defect: logged, nothing written, the pass unfinished.
        if (InheritedAccessPermission.RefuseAppOnlyWrite(DocumentTable, fields.Keys) is { } refused)
        {
            _logger.LogError(
                "Email-document mirror: the change to document {DocumentId} of communication {CommunicationId} was refused ({Code}); "
                + "nothing was written.", document.Id, communicationId, refused.RefusalCode);
            return false;
        }

        try
        {
            var outcome = await new DocumentRefileCore(_ownership, _restamper, _children, _logger).RefileAsync(
                new DocumentRefileRequest
                {
                    DocumentId = document.Id,
                    ParentChanges = changes,
                    // K1 (uac-r2 review of #3708; condition 1 of option A): no caller — only C's stored records, only the
                    // columns C's filing maps to, a direct column only for C's governing record as this pass read it (the core
                    // checks it
                    // against C as it reads C itself) — with the person who re-filed C answering F3 for a document that follows
                    // C out of a secure record.
                    Caller = DocumentRefileCaller.None(communicationId, _appOnly, governing).FollowingRefileBy(refiler),
                    // Review M1 / condition 2: every change in one update at the version read for this pass; a concurrent
                    // change makes it throw and nothing is written.
                    WriteAsync = token => _appOnly.UpdateIfRowVersionMatchesAsync(DocumentTable, document.Id, version, fields, token),
                    RestampColumns = changes.Keys.ToArray(),
                    ExpectParentsUnchanged = ParentsUnchangedBy(document, changes),
                },
                CancellationToken.None).ConfigureAwait(false);
            if (outcome.IsWritten)
                return true;

            _logger.LogWarning(
                "Email-document mirror: document {DocumentId} of communication {CommunicationId} was not re-filed ({Code}).",
                document.Id, communicationId, outcome.DeniedReasonCode ?? outcome.Refusal?.RefusalCode);
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Email-document mirror: the re-file of document {DocumentId} of communication {CommunicationId} faulted; it is read "
                + "again on the next pass.", document.Id, communicationId);
            return false;
        }
    }

    /// <summary>
    /// Uac-r2 marker conditions 3 and 4: C's inherited access value first (the external document narrowing reads it live), then
    /// the marker, then one Warning naming C by id only. A marker that cannot be written is logged CRITICAL: nothing else would
    /// bring task 158's pass back to C. The marker is the JSON of <see cref="EmailDocumentFilingPendingMarker"/>: now, C's filing
    /// records and the documents this pass left unmoved (<paramref name="findings"/>). A set that does not fit (or could not be
    /// read) is written as the capped overflow marker when C holds none, and refused over an existing marker, whose old value
    /// stays (uac-r2 ruling). Written unconditionally for now (part 2 of task 154 makes it conditional).
    /// </summary>
    private async Task MarkPendingAsync(Guid communicationId, PassFindings findings)
    {
        await _restamper.RefreshInheritedAccessPermissionAsync(CommunicationTable, communicationId, CancellationToken.None)
            .ConfigureAwait(false);
        try
        {
            var result = EmailDocumentFilingPendingMarker.Serialize(
                DateTime.UtcNow, findings.Filing, findings.Pending, await ReadMarkerAsync(communicationId).ConfigureAwait(false));
            if (result.Value is null)
            {
                _logger.LogCritical(
                    "Email-document mirror: the email documents of communication {CommunicationId} are not all filed with it, and the "
                    + "retry marker was not written ({Outcome}); the marker it already holds, if any, stays.",
                    communicationId, result.Outcome);
                return;
            }

            await _appOnly.UpdateAsync(
                CommunicationTable, communicationId,
                new Dictionary<string, object> { [PendingMarkerColumn] = result.Value },
                CancellationToken.None).ConfigureAwait(false);
            if (result.Outcome == EmailDocumentFilingPendingMarker.SerializeOutcome.CappedOverflow)
            {
                _logger.LogError(
                    "Email-document mirror: the pending email documents of communication {CommunicationId} could not be listed in the "
                    + "marker; it was written as overflow.", communicationId);
            }

            _logger.LogWarning(
                "Email-document mirror: the email documents of communication {CommunicationId} are not all filed with it; marked "
                + "for the alignment pass.", communicationId);
        }
        catch (Exception ex)
        {
            _logger.LogCritical(ex,
                "Email-document mirror: the email documents of communication {CommunicationId} are not all filed with it, and the "
                + "retry marker could not be written.", communicationId);
        }
    }

    /// <summary>
    /// What the last <see cref="AlignPassesAsync"/> read, for <see cref="MarkPendingAsync"/>: C's filing records, and the ids of the
    /// documents that still differed from it (<see langword="null"/>: not known — the listing could not be read, or no pass ran).
    /// </summary>
    private sealed class PassFindings
    {
        internal IReadOnlyList<EntityReference> Filing { get; set; } = [];

        internal IReadOnlyList<Guid>? Pending { get; set; }
    }

    /// <summary>C's marker as stored now; <see langword="null"/> when none, or when it could not be read (written over, as before).</summary>
    private async Task<string?> ReadMarkerAsync(Guid communicationId)
    {
        try
        {
            var row = await _appOnly
                .RetrieveAsync(CommunicationTable, communicationId, [PendingMarkerColumn], CancellationToken.None)
                .ConfigureAwait(false);
            return row.GetAttributeValue<string>(PendingMarkerColumn);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Email-document mirror: the retry marker of communication {CommunicationId} could not be read before it is written.",
                communicationId);
            return null;
        }
    }

    /// <summary>
    /// Design §3.6: one index refresh per changed document — the app-only index job, which decides the chunks' parent from the
    /// document row and replaces it, enqueued through <see cref="IRelocatedFileIndexing.RefreshRefiledDocumentIndexAsync"/>
    /// (ADR-013 path C). Each pass's jobs carry a key of their own (the item's earlier index would skip them otherwise). Every id
    /// is the document row's own, as this mirror read it (<see cref="ReadEmailDocumentsAsync"/>) and then wrote; none comes from
    /// a request. Never throws. Returns how many documents' refresh did not settle (each logged as a Warning).
    /// </summary>
    private async Task<int> RefreshIndexesAsync(IReadOnlyCollection<Entity> documents)
    {
        if (_indexing is null || documents.Count == 0)
            return 0;

        var pending = 0;
        var pass = Guid.NewGuid().ToString("N");
        foreach (var document in documents)
        {
            try
            {
                var outcome = await _indexing.RefreshRefiledDocumentIndexAsync(
                    new RefiledDocumentIndexRequest(
                        DocumentId: document.Id,
                        DriveId: document.GetAttributeValue<string>(DriveIdColumn) ?? string.Empty,
                        ItemId: document.GetAttributeValue<string>(ItemIdColumn) ?? string.Empty,
                        FileName: document.GetAttributeValue<string>(FileNameColumn) ?? string.Empty,
                        Source: IndexSourceTag,
                        VersionDiscriminator: $"refile-{pass}"),
                    CancellationToken.None).ConfigureAwait(false);
                if (!outcome.Settled)
                {
                    pending++;
                    _logger.LogWarning(
                        "Email-document mirror: the index refresh of document {DocumentId} is pending ({Detail}); it keeps its indexed "
                        + "parent until it is indexed again.", document.Id, outcome.Detail);
                }
            }
            catch (Exception ex)
            {
                pending++;
                _logger.LogWarning(ex, "Email-document mirror: the index refresh of document {DocumentId} could not be enqueued.",
                    document.Id);
            }
        }

        return pending;
    }

    /// <summary>
    /// One re-file of a communication: the check before C's change is written (<see cref="RefuseBeforeWriteAsync"/>) and the
    /// alignment after it (<see cref="AlignAsync"/>). The resolver sets <see cref="ParentMoveWritten"/> once C's change that moves
    /// one of its own ownership-parent lookups is written; only then does the alignment run.
    /// </summary>
    public sealed class Session
    {
        private readonly EmailDocumentFilingMirror _mirror;
        private readonly RecordReparent _request;

        internal Session(EmailDocumentFilingMirror mirror, RecordReparent request)
        {
            _mirror = mirror;
            _request = request;
        }

        /// <summary>Set by the resolver once C's change that moves one of its own ownership-parent lookups is written.</summary>
        public bool ParentMoveWritten { get; internal set; }

        /// <summary>
        /// Review F2: set by the resolver just BEFORE C's change that moves one of its own ownership-parent lookups is sent. A write
        /// that commits and then throws (a lost response) leaves <see cref="ParentMoveWritten"/> unset; the resolver aligns on
        /// this one then too (<see cref="AlignAsync"/> re-reads C, so it changes nothing when the change did not land).
        /// </summary>
        public bool ParentMoveAttempted { get; internal set; }

        /// <summary>
        /// Review M5, asked by the resolver as its last step before C's change is written: the caller's Read and AppendTo on every
        /// record C's email documents would be filed to (C's filing after the change), when a document would change. A "no"
        /// refuses with <see cref="RecordOwnerResolution.MirrorTargetUnavailable"/>; a check that cannot be made refuses too (fail
        /// closed). <see langword="null"/>: allowed, or nothing to check — no caller (an app-context writer writes only C's
        /// stored filing, a known limit), not an email, or an invoice-submission email.
        /// </summary>
        public async Task<RecordOwnerResolution?> RefuseBeforeWriteAsync(Entity current, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(current);
            if (_request.SecureExitCaller is not { } caller || !IsEmail(current))
                return null;

            // Review R1-5: THE rule (TargetsOf) on the row as the change leaves it. A Suggested filing writes no document
            // (owner Q1), so no right is asked for it. The request does not carry a status the change may write with the filing,
            // so the row's status as read stands for it; AlignAsync asks the same question of C as re-read if the change
            // confirmed it (CheckSkippedAsSuggested).
            if (TargetsOf(RowAfterChange(current, _request)) is not { } targets)
            {
                _checkSkippedAsSuggested = true;
                return null;
            }

            IReadOnlyList<Entity> documents;
            try
            {
                documents = await _mirror.ReadEmailDocumentsAsync(_request.RecordId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _mirror._logger.LogWarning(ex,
                    "Email-document mirror: the email documents of communication {CommunicationId} could not be read before its "
                    + "re-file; refused.", _request.RecordId);
                return RecordOwnerResolution.Refused(RecordOwnerRefusal.ParentUndetermined, TargetUncheckedReason);
            }

            if (documents.Any(IsSubmissionDocument) || documents.All(d => Aligned(d, targets)))
                return null;

            return await RefuseUnlessCallerMayFileAsync(caller, targets, ct).ConfigureAwait(false);
        }

        /// <summary>Set when <see cref="RefuseBeforeWriteAsync"/> asked nothing because C's filing was Suggested (review R1-5).</summary>
        private bool _checkSkippedAsSuggested;

        /// <summary>
        /// Review M5: the caller's Read and AppendTo on every record <paramref name="targets"/> names. A "no" refuses with
        /// <see cref="RecordOwnerResolution.MirrorTargetUnavailable"/>; a check that cannot be made refuses too (fail closed).
        /// </summary>
        private async Task<RecordOwnerResolution?> RefuseUnlessCallerMayFileAsync(
            SecureRemovalCaller caller, IReadOnlyDictionary<string, EntityReference?> targets, CancellationToken ct)
        {
            foreach (var target in targets.Values.OfType<EntityReference>().DistinctBy(t => (t.LogicalName, t.Id)))
            {
                AccessRights rights;
                try
                {
                    rights = RegardingNameFields.EntitySetName(target.LogicalName) is { } entitySet
                        ? await caller.RecordRightsAsync(entitySet, target.Id, ct).ConfigureAwait(false)
                        : AccessRights.None;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    _mirror._logger.LogWarning(ex,
                        "Email-document mirror: the caller's rights on a record the email documents of communication "
                        + "{CommunicationId} would be filed to could not be read; refused.", _request.RecordId);
                    return RecordOwnerResolution.Refused(RecordOwnerRefusal.ParentUndetermined, TargetUncheckedReason);
                }

                if ((rights & (AccessRights.Read | AccessRights.AppendTo)) != (AccessRights.Read | AccessRights.AppendTo))
                {
                    return RecordOwnerResolution.Refused(RecordOwnerRefusal.ParentUnresolved, TargetUnavailableReason) with
                    {
                        MirrorTargetUnavailable = true,
                    };
                }
            }

            return null;
        }

        /// <summary>
        /// Review R1-5: the check skipped for a Suggested filing is asked of C as re-read after the write, when the change confirmed
        /// it (a writer that sets the status with the filing). A "no", or a check that cannot be made, keeps every document where it
        /// is: <see langword="false"/> (unfinished, C is marked). <see langword="true"/>: nothing to ask, or allowed.
        /// </summary>
        private async Task<bool> CallerMayFileAfterSuggestedAsync(Guid communicationId)
        {
            if (!_checkSkippedAsSuggested || _request.SecureExitCaller is not { } caller)
                return true;

            var communication = await _mirror._appOnly
                .RetrieveAsync(CommunicationTable, communicationId, CommunicationColumns, CancellationToken.None)
                .ConfigureAwait(false);
            if (!IsEmail(communication) || TargetsOf(communication) is not { } targets)
                return true;

            if (await RefuseUnlessCallerMayFileAsync(caller, targets, CancellationToken.None).ConfigureAwait(false) is not { } refused)
                return true;

            _mirror._logger.LogWarning(
                "Email-document mirror: communication {CommunicationId} was confirmed with its re-file, and its email documents may "
                + "not be filed by the caller to its records ({Code}); they were not moved.", communicationId, refused.RefusalCode);
            return false;
        }

        /// <summary>
        /// How many of the documents the last <see cref="AlignAsync"/> re-filed have an index refresh that did not settle (each
        /// logged as a Warning with the document id): their chunks keep the OLD parent until they are indexed again. Zero when
        /// every refresh was enqueued (or no document changed, or no indexing is composed). Read by the resolver after
        /// <see cref="AlignAsync"/>; it does not make the re-file unfinished (the documents' filing itself is whole).
        /// </summary>
        public int IndexRefreshesPending { get; private set; }

        /// <summary>
        /// The alignment (review M1 / M3), run once C's change is written — after its owner settled, or after anything after the
        /// write failed (C as re-read then; review R1-1). Never throws. <see langword="false"/>: unfinished — C carries the marker
        /// and the writer answers <c>refile_unfinished</c>.
        /// </summary>
        public async Task<bool> AlignAsync()
        {
            var communicationId = _request.RecordId;
            var changed = new Dictionary<Guid, Entity>();
            var findings = new PassFindings();
            bool aligned;
            try
            {
                // Review R1-K3: C's own stored Access Permission first, from the filing it holds now, so each document's value
                // (refreshed as it moves; it reads C's) is never left above C's after a move from a Restricted record to a
                // Standard one. Never throws.
                await _mirror._restamper.RefreshInheritedAccessPermissionAsync(
                    CommunicationTable, communicationId, CancellationToken.None).ConfigureAwait(false);

                aligned = await CallerMayFileAfterSuggestedAsync(communicationId).ConfigureAwait(false)
                    && await _mirror.AlignPassesAsync(communicationId, _request.SecureExitCaller, changed, findings).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _mirror._logger.LogError(ex,
                    "Email-document mirror: the email documents of communication {CommunicationId} could not be read or re-filed.",
                    communicationId);
                aligned = false;
            }

            IndexRefreshesPending = await _mirror.RefreshIndexesAsync(changed.Values).ConfigureAwait(false);
            if (!aligned)
                await _mirror.MarkPendingAsync(communicationId, findings).ConfigureAwait(false);

            return aligned;
        }

        /// <summary>
        /// C as the change leaves it, for <see cref="TargetsOf"/>: its regarding lookups as read, with the change's regarding
        /// columns (ParentChanges and RegardingLinksSet, any key spelling) laid over them, and its association status and
        /// regarding pair as read (the pair only picks which record is governing; the records asked about are the same).
        /// </summary>
        private static Entity RowAfterChange(Entity current, RecordReparent request)
        {
            var after = new Entity(current.LogicalName, current.Id);
            foreach (var column in RegardingFieldMap.AllRegardingFields)
            {
                if (current.GetAttributeValue<EntityReference>(column) is { } held)
                    after[column] = held;
            }

            if (current.GetAttributeValue<OptionSetValue>(AssociationStatusColumn) is { } status)
                after[AssociationStatusColumn] = status;
            if (current.GetAttributeValue<string>(RegardingRecordIdColumn) is { } pair)
                after[RegardingRecordIdColumn] = pair;

            foreach (var (key, value) in request.ParentChanges.Select(c => (c.Key, (EntityReference?)c.Value))
                         .Concat(request.RegardingLinksSet.Select(c => (c.Key, (EntityReference?)c.Value))))
            {
                var normalized = SecureRootInheritance.NormalizeColumn(key).Trim();
                if (RegardingFieldMap.AllRegardingFields.FirstOrDefault(f => string.Equals(f, normalized, StringComparison.OrdinalIgnoreCase))
                    is not { } column)
                {
                    continue;
                }

                if (value is null || value.Id == Guid.Empty)
                    after.Attributes.Remove(column);
                else
                    after[column] = value;
            }

            return after;
        }
    }
}
