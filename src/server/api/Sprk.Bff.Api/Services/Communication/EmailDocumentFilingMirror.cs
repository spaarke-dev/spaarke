using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Documents;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// THE owner of invariant E-1 on the re-file path (spaarkeai-word-add-in-r1 task 154): every email document of an email
/// communication C that FOLLOWS C carries C's filing. Run by <see cref="RecordOwnershipResolver.ReparentAsync"/> after a re-file
/// of C that moves one of C's own ownership-parent lookups (owner 2026-12-05, option B): each email document of C that follows
/// C is re-filed to C's filing as re-read then, through task 159's document re-file core, re-aligned up to
/// <see cref="MaxAlignAttempts"/> times, and an unfinished result is marked on C (<see cref="PendingMarkerColumn"/>) for task
/// 158's pass.
/// </summary>
/// <remarks>
/// <para><b>Follows C</b> (uac-r2 gate F1, agreed design): a document follows C when every record it is filed to (every filing
/// link — an owned column, direct or related alike, an agreement, a to-do, a vendor or a canonical document; compared by table
/// and id) is one C was filed to BEFORE the move — C's regarding
/// lookups as read before the write (<see cref="Session.RefuseBeforeWriteAsync"/>, whatever C's status), unioned with a valid
/// marker's <c>prior</c>; never C's filing after the write (<see cref="PriorFiling"/>). A document filed to nothing follows only
/// when C was filed to nothing, or was unconfirmed (any status but Resolved, or none), before the write. A document that does not follow was filed on its own (to a
/// Restricted record, or another unit's): it gets NO write of any kind — no filing change, no owner move, no restamp, no
/// container move, no index job — never enters the marker's pending list, and is logged (Information) and reported
/// (<see cref="RecordOwnerResolution.EmailDocumentsFiledOnTheirOwn"/>). On a person's re-file each document that follows also
/// needs the person's Write on it (<see cref="SecureRemovalCaller.RecordRightsAsync"/>); one without it is left the same way
/// (<see cref="RecordOwnerResolution.EmailDocumentsNotWritable"/>). A re-file with no person (an inbound or app-context writer;
/// uac-r2 gate F-2/F-3) moves ONLY the documents someone vouched for: those filed to exactly the records C was filed to before
/// the write (<see cref="NoPersonScope"/>; never an empty set on either side), and those a valid marker lists — each
/// re-checked to follow. Any other document that follows is left where it is, never pending, and reported
/// (<see cref="RecordOwnerResolution.EmailDocumentsNotMovedWithoutPerson"/>). Over an overflow, invalid or unreadable marker a
/// pass with no person moves nothing and leaves the marker as it is. A person's pass over a malformed marker leaves the marker
/// in place too, so every later re-file of C answers 409 (<c>refile_unfinished</c>) until it is repaired by hand (a known
/// limit). The marker is set and cleared conditionally on C's row version; a set that meets a newer version merges with the
/// marker C holds then (uac-r2 gate F-4, <see cref="SetMarkerAsync"/>). C's filing is re-read after the write and the documents aligned only when it changed (its lookups, or a Suggested filing
/// confirmed) or a marker is set; a caller's change that was refused, or a write that threw and moved nothing, aligns
/// nothing.</para>
/// <para><b>Email documents</b> (uac-r2 review R2-S4: the candidate set is fixed by <c>sprk_isemailarchive</c>,
/// <c>sprk_relatedcommunication</c> and <c>sprk_parentdocument</c> only; <c>sprk_sourcetype</c> is read only to NARROW it, never
/// to grant or widen): every document whose <c>sprk_relatedcommunication</c> is C (its .eml archives and its attachments), and
/// every document whose <c>sprk_parentdocument</c> is an .eml archive of C, read by <see cref="ReadEmailDocumentsAsync"/>. THE
/// classifier (<see cref="EmailDocumentClassifier.Classify"/>, owner ruling 2026-12-06 "Narrow the mirror", shared with task 158's
/// backfill) then drops every document that is LINKED ONLY — linked to C directly, no archive, no archive parent, and a source
/// type that is not Email Archive or Email Attachment, or none — before any decision is made on it: it gets no write of any
/// kind, never enters the marker's pending list, is logged (Information) and reported
/// (<see cref="RecordOwnerResolution.EmailDocumentsHandLinked"/>). A communication of another type (a chat message) and
/// an invoice-submission email (a document of it carries <c>sprk_restrictedbysubmission</c>) are not mirrored.</para>
/// <para><b>Only Resolved is confirmed</b> (owner Q1; task 158 owner ruling 2026-12-06): an unconfirmed filing writes nothing.
/// A filing is confirmed only when C's <c>sprk_associationstatus</c> is Resolved (<see cref="TargetsOf"/>); Suggested, Pending
/// Review, Unresolved, Ambiguous and no status are all unconfirmed. Every consumer of <see cref="TargetsOf"/> inherits this: the
/// archive create, this mirror (a re-file or a plain write of an unconfirmed C moves no document), the marked retry and the
/// backfill (which skips and counts each status, <see cref="UnconfirmedSkipOf"/>). So a status change that does not end in
/// Resolved (a review-panel Undo) moves nothing, in either direction.</para>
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
/// documents but writes no record lookup; <c>CoreAncestorResolver</c> stamps none on a document; <see cref="CreateFiling"/>
/// files an email's documents once, at create. (2) Extension — the reconciler only re-owns and must not become a second re-file
/// path; the mirror composes it, task 159's core and THE mapping instead of copying any of them. (3) Cost of doing nothing —
/// re-filing or clearing an email moves the communication only: its .eml and attachments stay filed to the old record (owner
/// check 2026-12-02).</para>
/// </remarks>
public sealed partial class EmailDocumentFilingMirror
{
    /// <summary>
    /// THE retry marker on <c>sprk_communication</c> (uac-r2 marker review 2026-12-05): Multiline Text, nullable, a small JSON
    /// value (<see cref="EmailDocumentFilingPendingMarker"/>: when it was set, the records C was filed to before the move, the
    /// documents that follow C still to move). Set by this mirror when C's email documents that follow it could not all be
    /// brought to C's filing; cleared by this mirror's next pass (or task 158's) once none of them is pending, each write
    /// conditional on C's row version. BFF-owned (<c>InheritedAccessPermission.BffOwnedCommunicationColumns</c>) and
    /// field-secured (<c>scripts/Set-ThreadFlagFieldSecurity.ps1</c>); never returned by the external plane.
    /// </summary>
    public const string PendingMarkerColumn = "sprk_documentfilingpending";

    /// <summary>The stable code of an unfinished re-file of C's documents (review M3).</summary>
    public const string UnfinishedReasonCode = "refile_unfinished";

    /// <summary>
    /// The fixed sentence every writer surfaces for <see cref="UnfinishedReasonCode"/>; it names no record. Review R1-4: it promises
    /// nothing (no automatic retry, and no "try again": re-sending the same filing moves no parent lookup, so it would not run the
    /// mirror). Task 158 fix round 1 (finding 8): it says the change was SAVED, never "re-filed" — a status-only change answers it
    /// too.
    /// </summary>
    public const string UnfinishedMessage =
        "The communication's change was saved, but some of its email documents are not filed with it yet ("
        + UnfinishedReasonCode + ").";

    /// <summary>
    /// The ProblemDetails title of every 409 <see cref="UnfinishedReasonCode"/> (ADR-019): the communication's change WAS saved,
    /// so the answer never says "Record not saved".
    /// </summary>
    public const string UnfinishedTitle = "Documents not moved";

    /// <summary>How many passes re-file the documents before the result is unfinished (uac-r2 review R2-S6).</summary>
    internal const int MaxAlignAttempts = 3;

    /// <summary>How many times a SET of the marker is tried when C changed after its version was read (uac-r2 gate F-4).</summary>
    internal const int MaxMarkerSetAttempts = 3;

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

    /// <summary>Task 158 round 6 (item 3, uac-r2): the code a move with no person logs when it would take a document off an
    /// effectively Restricted record (<see cref="EffectivelyRestrictedAsync"/>): the move waits for a person, as a secure exit does.</summary>
    internal const string RestrictedExitNeedsPersonReasonCode = "sdap.restricted.exit_needs_person";

    private const string CommunicationTable = "sprk_communication";
    private const string DocumentTable = "sprk_document";
    private const string DocumentEntitySet = "sprk_documents";
    private const string CommunicationTypeColumn = "sprk_communicationtype";
    internal const string AssociationStatusColumn = "sprk_associationstatus";
    private const string RelatedCommunicationColumn = "sprk_relatedcommunication";
    private const string ParentDocumentColumn = "sprk_parentdocument";
    private const string EmailArchiveColumn = "sprk_isemailarchive";
    private const string DriveIdColumn = "sprk_graphdriveid";
    private const string ItemIdColumn = "sprk_graphitemid";
    private const string FileNameColumn = "sprk_filename";
    private const string VersionNumberColumn = "versionnumber";
    private const string RegardingRecordIdColumn = "sprk_regardingrecordid";
    private const string RegardingRecordTypeColumn = "sprk_regardingrecordtype";
    private const string EmailActivityColumn = "sprk_email";
    private const string CanonicalDocumentColumn = "sprk_canonicaldocument";
    private const string OwnerColumn = "ownerid";

    // Task 158 fix round 1 (finding 6): the pair's TYPE too, so a change that re-sends the type C already holds is no pair move
    // (RecordReparent.MovesTheRegardingPair compares it with the row as read here).
    private static readonly string[] CommunicationColumns = RegardingFieldMap.AllRegardingFields
        .Append(RegardingRecordIdColumn).Append(RegardingRecordTypeColumn).Append(CommunicationTypeColumn)
        .Append(AssociationStatusColumn).ToArray();

    /// <summary>
    /// Uac-r2 gate F-1: every link that files a document to a record, as (column, table) — every
    /// <see cref="DocumentLinkFields.All"/> column (the owned ones and <c>sprk_relatedagreement</c>, <c>sprk_relatedtodo</c>,
    /// <c>sprk_relatedvendororg</c>), plus <c>sprk_canonicaldocument</c> (a copy is filed to its canonical). Not the links that
    /// name the email itself (task 143's identity links): <c>sprk_relatedcommunication</c> (C) and <c>sprk_email</c> (its email
    /// activity); nor <c>sprk_parentdocument</c> (the .eml an attachment was saved under; not in that list).
    /// </summary>
    // Known limit (uac-r2 K-4): sprk_relatedvendororg and sprk_relatedorganization both target sprk_organization, so they compare
    // as one record by (table, id).
    // spaarke-ip-module-r1 task 030, uac-r2 C1: the IP links (sprk_relatedipfamily, sprk_relatedipright) are READ as filing links,
    // so a document someone also filed under a family or right is filed on its own and never follows C. They are never WRITTEN:
    // the mirror writes only EmailDocumentFilingMap.OwnedColumns, which names no IP column.
    private static readonly IReadOnlyList<(string Column, string Table)> FilingLinks = DocumentLinkFields.All
        // sprk_email names the email's own activity, not a filing: task 143's EmailIdentityLinkColumns is the precedent.
        .Where(f => f.LogicalName is not (RelatedCommunicationColumn or EmailActivityColumn))
        .Select(f => (f.LogicalName, f.TargetEntityLogicalName))
        .Append((CanonicalDocumentColumn, DocumentTable))
        .ToArray();

    /// <summary>Task 158 round 6 (item 3): the columns of every filing link (<see cref="FilingLinks"/>), for a reader that hands a
    /// document row to <see cref="FiledRecordsOf"/> (the backfill report's pending-on-Restricted count).</summary>
    internal static IReadOnlyList<string> FilingLinkColumns { get; } = FilingLinks.Select(l => l.Column).Distinct().ToArray();

    private static readonly string[] DocumentColumns = EmailDocumentFilingMap.OwnedColumns
        .Concat(FilingLinks.Select(l => l.Column))
        .Concat(new[]
        {
            RelatedCommunicationColumn, ParentDocumentColumn, EmailArchiveColumn, InheritedAccessPermission.SubmissionMarkerColumn,
            DriveIdColumn, ItemIdColumn, FileNameColumn, VersionNumberColumn, EmailDocumentClassifier.SourceTypeColumn,
        })
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private readonly IRecordOwnershipResolver _ownership;
    private readonly CoreAncestorRestamper _restamper;
    private readonly SecureChildReconciler _children;
    private readonly IGenericEntityService _appOnly;
    private readonly ILogger<EmailDocumentFilingMirror> _logger;
    private readonly IRelocatedFileIndexing? _indexing;
    private readonly SecureChildShareSynchronizer? _shares;

    /// <param name="appOnly">THE app-only <see cref="IGenericEntityService"/> (the BFF's own identity, as registered): the
    /// documents are written through it and <see cref="DocumentRefileCaller.None"/> reads through it (task 159 K2).</param>
    /// <param name="indexing">The index refresh of each changed document, through the AI PublicContracts facade (ADR-013 path C:
    /// this is CRUD code and never takes the AI-internal enqueuer); <c>null</c> in a composition without it (none runs).</param>
    /// <param name="shares">Task 158 round 5b (item 6): uac-r2's per-child sharee mirror, which the create-time helper
    /// (<see cref="AtCreate"/>) runs for a document it created filed; <c>null</c> in a composition without it (the */2 reconcile
    /// mirrors it).</param>
    public EmailDocumentFilingMirror(
        IRecordOwnershipResolver ownership,
        CoreAncestorRestamper restamper,
        SecureChildReconciler children,
        IGenericEntityService appOnly,
        ILogger<EmailDocumentFilingMirror> logger,
        IRelocatedFileIndexing? indexing = null,
        SecureChildShareSynchronizer? shares = null)
    {
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _restamper = restamper ?? throw new ArgumentNullException(nameof(restamper));
        _children = children ?? throw new ArgumentNullException(nameof(children));
        _appOnly = appOnly ?? throw new ArgumentNullException(nameof(appOnly));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _indexing = indexing;
        _shares = shares;
    }

    /// <summary>Whether a re-file of <paramref name="table"/> runs the mirror: <c>sprk_communication</c> only (review N2).</summary>
    public static bool AppliesTo(string? table) =>
        string.Equals(table?.Trim(), CommunicationTable, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// What every email document of <paramref name="communication"/> holds in each column the mapping owns
    /// (<c>EmailDocumentFilingMap.TargetsFor</c> over THE shared reading of its filing, <see cref="EmailDocumentFilingMap.FilingOf"/>:
    /// its governing record in the column <see cref="DocumentAssociationMap"/> gives it, the others in their related columns),
    /// or <see langword="null"/> when its filing is unconfirmed: nothing is written. Task 158 (owner ruling 2026-12-06, "only
    /// Resolved is confirmed"): a filing is confirmed ONLY when <c>sprk_associationstatus</c> is
    /// <see cref="AssociationStatusCodes.Resolved"/>; Suggested, Pending Review, Unresolved, Ambiguous, any other value and no
    /// status at all are unconfirmed (<see cref="UnconfirmedSkipOf"/> names which). THE one entry point for the archive create,
    /// this mirror, the marked retry and task 158's backfill, so each of them inherits the rule.
    /// </summary>
    public static IReadOnlyDictionary<string, EntityReference?>? TargetsOf(Entity communication)
    {
        ArgumentNullException.ThrowIfNull(communication);
        if (!IsConfirmed(communication))
            return null;

        return EmailDocumentFilingMap.TargetsFor(communication, RegardingFieldMap.All);
    }

    /// <summary>Task 158 fix round 3: whether a marked <paramref name="communication"/> is parked — not an email, or not confirmed
    /// (any status but Resolved): it has nothing to mirror, and its marker is kept as it is for a later confirm.</summary>
    internal static bool IsParked(Entity communication) => !IsEmail(communication) || !IsConfirmed(communication);

    /// <summary>Task 158 ruling 1: whether C's filing is confirmed — its <c>sprk_associationstatus</c> is Resolved, and nothing else.</summary>
    internal static bool IsConfirmed(Entity communication) =>
        communication.GetAttributeValue<OptionSetValue>(AssociationStatusColumn)?.Value == AssociationStatusCodes.Resolved;

    /// <summary>
    /// Task 158 ruling 1: why an unconfirmed C is skipped, by its status (the backfill and the run report count each one
    /// separately); <see cref="BackfillSkipReason.None"/> for a confirmed (Resolved) C.
    /// </summary>
    internal static BackfillSkipReason UnconfirmedSkipOf(Entity communication) =>
        communication.GetAttributeValue<OptionSetValue>(AssociationStatusColumn)?.Value switch
        {
            AssociationStatusCodes.Resolved => BackfillSkipReason.None,
            AssociationStatusCodes.Suggested => BackfillSkipReason.Suggested,
            AssociationStatusCodes.PendingReview => BackfillSkipReason.PendingReview,
            AssociationStatusCodes.Unresolved => BackfillSkipReason.Unresolved,
            AssociationStatusCodes.Ambiguous => BackfillSkipReason.Ambiguous,
            null => BackfillSkipReason.NoStatus,
            _ => BackfillSkipReason.OtherStatus,
        };

    /// <summary>One re-file of a communication, as the resolver runs it (<see cref="Session"/>).</summary>
    public Session Begin(RecordReparent request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new Session(this, request);
    }

    /// <summary>
    /// The columns of C a plain writer's read must hold for <see cref="AroundPlainWriteAsync"/> (its regarding lookups, its pair,
    /// type and status, and its retry marker).
    /// </summary>
    public static IReadOnlyList<string> CurrentColumns { get; } = CommunicationColumns.Append(PendingMarkerColumn).ToArray();

    /// <summary>C as a plain writer reads it before its write (<see cref="CurrentColumns"/>, app-only).</summary>
    public Task<Entity> ReadCurrentAsync(Guid communicationId, CancellationToken ct) =>
        _appOnly.RetrieveAsync(CommunicationTable, communicationId, CurrentColumns.ToArray(), ct);

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 158 (owner 2026-12-06, option A): a writer that changes C's filing WITHOUT
    /// <see cref="RecordOwnershipResolver.ReparentAsync"/> — a regarding lookup that is no ownership parent, or C's association
    /// status — runs the same session around its own write: <see cref="Begin"/>, <see cref="Session.RefuseBeforeWriteAsync"/>
    /// over <paramref name="current"/> (C as read for the write; <see langword="null"/>: read here, just before it), the write
    /// (<see cref="Session.ParentMoveAttempted"/> just before it, <see cref="Session.ParentMoveWritten"/> once it returns
    /// written, attempted cleared when <paramref name="write"/> answers that the caller's own change was not written), then
    /// <see cref="Session.AlignAsync"/>. Uac-r2 gate F1 applies unchanged (G-1, K-1, <see cref="NoPersonScope"/>,
    /// <see cref="Follows"/>, <see cref="PriorFiling"/>, the marker). Task 158 part 3f (defect a): a change that moves C's regarding
    /// pair is routed through <see cref="RecordOwnershipResolver.ReparentAsync"/> instead (the pair picks C's primary record, which
    /// decides its owner), which runs the same session around the same write.
    /// </summary>
    /// <param name="request">C's change:<see cref="RecordReparent.RegardingLinksSet"/>, <see cref="RecordReparent.ParentChanges"/>
    /// and <see cref="RecordReparent.AssociationStatusSet"/> say what it writes; <see cref="RecordReparent.SecureExitCaller"/> is the
    /// person (<see langword="null"/>: no person — an inbound or app-context writer).</param>
    /// <param name="write">The writer's own write: <see langword="true"/> when written, <see langword="false"/> when the caller's
    /// own change was refused and nothing was written. A throw may have landed: C's documents are aligned to C as re-read (K1),
    /// and the throw is rethrown.</param>
    /// <returns>A refusal (nothing was written; <paramref name="write"/> was not called) — <see cref="RecordOwnerResolution.MirrorTargetUnavailable"/>,
    /// or a check that could not be made — or <see cref="RecordOwnerResolution.Unchanged"/> carrying the alignment's report
    /// (<see cref="RecordOwnerResolution.DocumentFilingUnfinished"/>: C's change stands and C carries the retry marker). A
    /// writer whose change names none of C's filing columns, a table other than <c>sprk_communication</c>, or a communication
    /// that is no email runs <paramref name="write"/> alone.</returns>
    public async Task<RecordOwnerResolution> AroundPlainWriteAsync(
        RecordReparent request, Entity? current, Func<CancellationToken, Task<bool>> write, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(write);

        // Task 158 part 3d: the regarding pair too — its id picks C's primary record, which governs the documents' direct column.
        var writesFiling = request.ParentChanges.Count > 0 || request.RegardingLinksSet.Count > 0
                           || request.AssociationStatusSet is not null || request.AssociationStatusCleared
                           || request.RegardingPairWritten.SetsEither;
        if (!AppliesTo(request.EntityLogicalName) || !writesFiling)
        {
            await write(ct).ConfigureAwait(false);
            return PlainWriteDone;
        }

        if (current is null)
        {
            try
            {
                current = await ReadCurrentAsync(request.RecordId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                if (request.SecureExitCaller is not null)
                {
                    // A person's write: fail closed, as a listing that cannot be read before a re-file is (nothing written).
                    _logger.LogWarning(ex,
                        "Email-document mirror: communication {CommunicationId} could not be read before its change; refused.",
                        request.RecordId);
                    return RecordOwnerResolution.Refused(RecordOwnerRefusal.ParentUndetermined, TargetUncheckedReason);
                }

                // Uac-r2 condition b: a writer with no person is never held by the mirror. Its filing before the write is not
                // known, so no document can be shown to follow it (gate F1 rule A): none moves.
                _logger.LogCritical(ex,
                    "Email-document mirror: communication {CommunicationId} could not be read before a change with no person; the "
                    + "change is written and none of its email documents is moved.", request.RecordId);
                await write(ct).ConfigureAwait(false);
                return PlainWriteDone;
            }
        }

        // Task 158 part 3f, defect a (uac-r2 2026-12-07): a change that moves C's regarding pair may change its PRIMARY record,
        // which decides its owner (RecordOwnershipResolver.InPrimaryOrder), so it is no plain write. It goes through THE one owner
        // path, ReparentAsync, which runs this mirror's session around the write itself (one session per write, review M5 before
        // it) and re-decides the owner only when the primary changes; a pair move that keeps the first parent leaves the owner as
        // it is. Every plain writer reaches here, so none of them decides an owner, or skips one, on its own.
        if (request.MovesTheRegardingPair(current))
        {
            return await ReparentPairMoveAsync(request, write, ct).ConfigureAwait(false);
        }

        if (!IsEmail(current))
        {
            await write(ct).ConfigureAwait(false);
            return PlainWriteDone;
        }

        var session = Begin(request);
        if (await session.RefuseBeforeWriteAsync(current, ct).ConfigureAwait(false) is { } refused)
        {
            _logger.LogWarning(
                "Refusing to change {Entity} {RecordId}: {Reason} ({Code}). The change was NOT written.",
                request.EntityLogicalName, request.RecordId, refused.Reason, refused.RefusalCode);
            return refused;
        }

        // As the resolver does (review F2, uac-r2 gate K1): attempted before the write, written after it returns.
        session.ParentMoveAttempted = true;
        bool written;
        try
        {
            written = await write(ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The write may have landed (a lost response): C's documents follow C as re-read now; K1 aligns nothing when C's
            // filing is the one read before the write. Never throws; the writer sees its own failure.
            await session.AlignAsync().ConfigureAwait(false);
            throw;
        }

        if (!written)
        {
            session.ParentMoveAttempted = false;
            return PlainWriteDone;
        }

        session.ParentMoveWritten = true;
        var aligned = await session.AlignAsync().ConfigureAwait(false);
        return PlainWriteDone with
        {
            DocumentFilingUnfinished = !aligned,
            EmailDocumentsFiledOnTheirOwn = session.DocumentsFiledOnTheirOwn,
            EmailDocumentsNotWritable = session.DocumentsNotWritable,
            EmailDocumentsNotMovedWithoutPerson = session.DocumentsNotMovedWithoutPerson,
            EmailDocumentsHandLinked = session.DocumentsHandLinked,
            IndexRefreshPending = session.IndexRefreshesPending > 0,
        };
    }

    /// <summary>
    /// Task 158 part 3f, defect a: a plain writer's change that moves C's regarding pair, through
    /// <see cref="IRecordOwnershipResolver.ReparentAsync"/> with the writer's own request and write. A write that answers
    /// <see langword="false"/> (the caller's own change was refused, nothing written) is carried out as
    /// <see cref="PlainWriteNotWrittenException"/>, which the resolver treats as a caller's change not written (nothing is aligned
    /// and no owner is decided), and answered as before (<see cref="PlainWriteDone"/>). Any other failure is the resolver's, rethrown
    /// as a re-file's is. #2091: a re-file that moved C's primary (<see cref="RecordOwnerResolution.ParentsUnchanged"/> false) runs
    /// THE one step after a re-file (<see cref="SecureChildReconciler.AfterRefileAsync(string, Guid, Func{Task{bool}}, RefileThreadStep, SecureRemovalCaller?, RecordOwnerResolution?, CancellationToken)"/>),
    /// with whether C was isolated read BEFORE the write, as every other re-file writer does.
    /// </summary>
    private async Task<RecordOwnerResolution> ReparentPairMoveAsync(
        RecordReparent request, Func<CancellationToken, Task<bool>> write, CancellationToken ct)
    {
        var wasIsolated = await RefileIsolationRead.BeforeWriteAsync(_children, CommunicationTable, request.RecordId, ct)
            .ConfigureAwait(false);
        RecordOwnerResolution answer;
        try
        {
            answer = await _ownership.ReparentAsync(
                request with { EntityLogicalName = "sprk_communication" },
                async token =>
                {
                    if (!await write(token).ConfigureAwait(false))
                        throw new PlainWriteNotWrittenException();
                },
                ct).ConfigureAwait(false);
        }
        catch (PlainWriteNotWrittenException)
        {
            return PlainWriteDone;
        }

        // #2091: never throws; the write stands.
        if (!answer.IsRefused && !answer.ParentsUnchanged)
        {
            await _children.AfterRefileAsync(
                CommunicationTable, request.RecordId, wasIsolated, RefileThreadStep.Reconcile, request.SecureExitCaller, answer,
                CancellationToken.None, request.LookupCache, request.ParallelFamilyProbes, request.DeferredWalks).ConfigureAwait(false);
        }

        return answer;
    }

    /// <summary>Task 158 part 3f, defect a: a plain writer's own change was refused inside a routed pair move; nothing was written.</summary>
    internal sealed class PlainWriteNotWrittenException() : Exception("The plain writer's own change was not written.");

    /// <summary>The columns <see cref="MarkUnconfirmedMoveAsync"/> reads on C: its filing, type and status, marker and row version.</summary>
    private static readonly string[] UnconfirmedMoveColumns =
        CommunicationColumns.Append(PendingMarkerColumn).Append(VersionNumberColumn).ToArray();

    /// <summary>
    /// Spaarkeai-word-add-in-r1 task 156 (review F1, owner answer D1): after a re-file of C that was written while C was
    /// unconfirmed (its own pass parked: an unconfirmed filing moves no document), marks C as a pending re-file whose <c>prior</c>
    /// is <paramref name="priorFiling"/>, C's filing as held BEFORE that move. A pass's prior is C's filing before ITS write
    /// unioned with a valid marker's prior (<see cref="PriorFiling"/>), so the confirm that follows — or any later re-file of C —
    /// moves the email documents still on that earlier filing. Without it the confirm starts from the filing the move left, a
    /// document on C's earlier record no longer follows C, and nothing ever moves it.
    /// </summary>
    /// <remarks>
    /// Set through THE marker set (<see cref="SetMarkerAsync(IGenericEntityService, ILogger, Guid, PassState)"/>: conditional on
    /// C's row version, its F-4 merge with a marker C holds, its K-1 rule), as the create helper's <c>MarkIfReFiledMeanwhileAsync</c>
    /// sets it; no new marker shape: <c>prior</c> the earlier filing unioned with a valid marker's, <c>pending</c> a valid marker's
    /// as it is (overflow kept), otherwise empty (uac-r2 review B1: no document is added to the list a no-person pass trusts),
    /// <c>since</c> and the "unfiled at create" entries kept. A marker on a parked C is never retried and never cleared by a parked pass; the confirm's pass clears it once
    /// nothing is pending (<see cref="SettleMarkerAsync"/>). Nothing is written when the prior is empty, when C is no email or is
    /// confirmed now (its own pass used that prior), or over a marker this mirror cannot read. Never throws.
    /// </remarks>
    /// <returns><see langword="true"/> when C's marker now carries the prior (written, or already held).</returns>
    internal async Task<bool> MarkUnconfirmedMoveAsync(Guid communicationId, IReadOnlyList<EntityReference> priorFiling)
    {
        ArgumentNullException.ThrowIfNull(priorFiling);
        if (priorFiling.Count == 0)
            return false;

        try
        {
            var now = await _appOnly
                .RetrieveAsync(CommunicationTable, communicationId, UnconfirmedMoveColumns, CancellationToken.None)
                .ConfigureAwait(false);
            if (now is null || !IsEmail(now) || IsConfirmed(now))
                return false;

            var held = EmailDocumentFilingPendingMarker.Parse(now.GetAttributeValue<string>(PendingMarkerColumn));
            if (held.State == EmailDocumentFilingPendingMarker.MarkerState.Invalid)
            {
                _logger.LogCritical(
                    "Email-document mirror: communication {CommunicationId} was re-filed while unconfirmed, and it carries a retry "
                    + "marker this mirror cannot read; the marker is not overwritten, and its documents on the earlier filing are "
                    + "not marked.", communicationId);
                return false;
            }

            // Uac-r2 review B1 (2026-12-15): the pending list is what a later NO-PERSON pass moves on trust
            // (NoPersonScope.DocumentsVouchedFor), so this mark adds no document to it: the person who re-filed C was asked Write
            // on the document they named only, never on its siblings. A valid marker's pending list (and overflow) is kept as it
            // is; otherwise nothing is pending. The earlier filing (the prior) is what the confirm needs: its pass runs as the
            // person and moves the documents still on that filing with their rights asked.
            IReadOnlyList<Guid>? pending = held.State == EmailDocumentFilingPendingMarker.MarkerState.Valid
                ? held.Overflow ? null : held.Pending
                : [];

            var filingNow = EmailDocumentFilingMap.FilingOf(now, RegardingFieldMap.All);
            var pass = new PassState
            {
                MarkerRead = true,
                Marker = held,
                Version = VersionOf(now),
                Prior = PriorFiling.Of(false, priorFiling, PriorOfMarker(held)),
                Pending = pending,
                TargetedFiling = filingNow,
                FilingOfThisWrite = filingNow,
            };
            await SetMarkerAsync(_appOnly, _logger, communicationId, pass).ConfigureAwait(false);
            if (pass.MarkerWritten)
            {
                _logger.LogInformation(
                    "Email-document mirror: communication {CommunicationId} was re-filed while unconfirmed; its earlier filing is "
                    + "marked, so its email documents still on it follow the confirm.", communicationId);
            }

            return pass.MarkerWritten;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Email-document mirror: communication {CommunicationId} was re-filed while unconfirmed, and its earlier filing could "
                + "not be marked.", communicationId);
            return false;
        }
    }

    /// <summary>How <see cref="RetryMarkedAsync"/> ended.</summary>
    public enum MarkerRetryOutcome
    {
        /// <summary>The pass finished: nothing pending and no marker left on C (its marker was cleared, here or meanwhile).</summary>
        Aligned,

        /// <summary>A valid marker's documents are not all filed yet (a document could not be written, a write conflicted, or C
        /// changed under the pass); the marker stays for the next run.</summary>
        StillPending,

        /// <summary>The marker is invalid, overflow or unreadable: nothing moved, the marker stays and an Error naming C was logged
        /// (<see cref="Session"/> rule E).</summary>
        InvalidMarker,

        /// <summary>Task 158 fix round 3: C is not a confirmed (Resolved) email now, so it has nothing to mirror. Nothing was run
        /// and nothing written; the marker is parked for the confirm that brings C back.</summary>
        Parked,
    }

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 158 (uac-r2 condition j): the marked-C retry — a pass with NO person and NO write of C's
    /// filing over a communication that carries a retry marker, whenever it was last modified. The session is the plain writer's
    /// (<see cref="Begin"/> with a request that changes nothing, <see cref="Session.RefuseBeforeWriteAsync"/> over C as read now,
    /// then <see cref="Session.AlignAsync"/>), so it runs under <see cref="NoPersonScope"/> with the marker's pending ids and gate
    /// F1 (G-1, K-1, <see cref="Follows"/>, <see cref="PriorFiling"/>) applies unchanged: the marker's <c>prior</c> alone vouches
    /// for no document — only a document the marker lists as pending, or one filed to exactly C's records, moves — and each
    /// document is written through <see cref="AlignPassesAsync"/> and the per-document write every other pass uses (never a second
    /// copy of it). An invalid or overflow marker moves nothing, keeps the marker and logs an Error naming C. The marker is cleared
    /// only by <see cref="SettleMarkerAsync"/>'s conditional clear, after the pass's read-back shows nothing pending; a failed
    /// alignment leaves it set. The only write of C itself is the one every alignment starts with (C's stored Access Permission,
    /// refreshed from the filing it holds, <see cref="Session.AlignAsync"/>). Task 158 round 5 (item 9, uac-r2): over a marker that
    /// holds only "unfiled at create" entries, it moves only the documents those entries name; C's other documents are not touched.
    /// </summary>
    /// <returns>How the retry ended. A communication that holds no marker now (cleared meanwhile) is
    /// <see cref="MarkerRetryOutcome.Aligned"/>. Throws when C cannot be read (the caller counts it and tries again later).</returns>
    public async Task<MarkerRetryOutcome> RetryMarkedAsync(Guid communicationId, CancellationToken ct)
    {
        var current = await ReadCurrentAsync(communicationId, ct).ConfigureAwait(false);
        var held = EmailDocumentFilingPendingMarker.Parse(current.GetAttributeValue<string>(PendingMarkerColumn));
        if (held.State == EmailDocumentFilingPendingMarker.MarkerState.Absent)
            return MarkerRetryOutcome.Aligned;

        // Task 158 fix round 3: a marked C that is not a confirmed email now is parked: no session, no write of C or its marker
        // (the confirm that brings C back reads the marker's prior and moves what it names).
        if (IsParked(current))
        {
            // Task 158 round 4a (uac-r2 Q1 limit 3): an "unfiled at create" entry is one shot and never lingers. C is not a
            // confirmed email now, so each entry is void (C's status changed since the create): it is consumed here.
            if (held.State == EmailDocumentFilingPendingMarker.MarkerState.Valid && held.Created.Count > 0)
                await ConsumeCreateEntriesAsync(communicationId, null, null, EntryCommunicationNotConfirmed).ConfigureAwait(false);
            return MarkerRetryOutcome.Parked;
        }

        var session = Begin(new RecordReparent
        {
            EntityLogicalName = CommunicationTable,
            RecordId = communicationId,
            ParentChanges = new Dictionary<string, EntityReference?>(),
            WhenUnfiled = UnfiledOwnership.KeepCreator,
            SecureExitCaller = null,
        });
        if (await session.RefuseBeforeWriteAsync(current, ct).ConfigureAwait(false) is { } refused)
        {
            // No person is asked, so this is a fault the pass cannot recover from here; it stays marked.
            _logger.LogWarning(
                "Email-document mirror: the retry of communication {CommunicationId} was refused ({Code}); its marker stays.",
                communicationId, refused.RefusalCode);
            return MarkerRetryOutcome.StillPending;
        }

        // The retry's trigger is the marker, not a write of C's filing: K1 (Session.AlignAsync) aligns nothing for a row that
        // carries no marker, and nothing about C's filing as read here changes.
        session.ParentMoveWritten = true;
        // Task 158 round 4a (uac-r2 Q1): this pass, and only this one, honours the marker's "unfiled at create" entries.
        session.HonourCreateEntries = true;
        if (await session.AlignAsync().ConfigureAwait(false))
            return MarkerRetryOutcome.Aligned;

        return held.State == EmailDocumentFilingPendingMarker.MarkerState.Valid && !held.Overflow
            ? MarkerRetryOutcome.StillPending
            : MarkerRetryOutcome.InvalidMarker;
    }

    /// <summary>
    /// Task 158 round 6 (item 4, uac-r2 Q1 limit 3): the */2 job skips a parked C (not a confirmed email) before any retry, so the
    /// "unfiled at create" entries its listing read are consumed here: void now (C's status changed since the create), they must
    /// never linger, nor be honoured should C's binding match again later. Only <paramref name="entries"/> leave the marker (an
    /// entry written since the listing stays), through the one conditional entry removal (<see cref="ConsumeCreateEntriesAsync"/>:
    /// C's row version, prior, pending and overflow kept, an Invalid marker never written). One Error per document consumed
    /// unfiled. No other write. Never throws.
    /// </summary>
    internal Task ConsumeParkedCreateEntriesAsync(Guid communicationId, IReadOnlyCollection<Guid> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return entries.Count == 0
            ? Task.CompletedTask
            : ConsumeCreateEntriesAsync(communicationId, entries, null, EntryCommunicationNotConfirmed);
    }

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 158 part 2C (uac-r2 conditions f-i, m; owner rulings 2026-12-06): the fill-empty backfill of
    /// ONE communication C. A document of C filed to NO record is filed to C's filing (<see cref="BackfillDocumentOutcome.Filled"/>);
    /// one filed to exactly C's records in other columns gets the create-path columns
    /// (<see cref="BackfillDocumentOutcome.Reshaped"/>); one already aligned is left (<see cref="BackfillDocumentOutcome.LeftEqual"/>);
    /// one filed to any other record is left and counted (<see cref="BackfillDocumentOutcome.LeftFiled"/>), never written. In report
    /// mode (<paramref name="apply"/> false) NOTHING is written (no document, no marker, no restamp, no index job): the same
    /// decision code (<see cref="FillEmptyScope"/>) answers the "would" forms.
    /// </summary>
    /// <remarks>
    /// <para><b>Skipped, counted</b> (<see cref="BackfillSkipReason"/>): C is unconfirmed — any status but Resolved, or none
    /// (<see cref="TargetsOf"/> is <see langword="null"/>; task 158 ruling 1), counted per status by <see cref="UnconfirmedSkipOf"/> —, is no email, carries a <c>sprk_documentfilingpending</c> marker (the scheduled retry's work), or one
    /// of its documents is an invoice submission's (<c>sprk_restrictedbysubmission</c>, as <see cref="AlignPassesAsync"/> tests it).</para>
    /// <para><b>Hand-linked documents never follow</b> (owner Q5, uac-r2 accepted 2026-12-06; R2-S4). The candidates are exactly the
    /// documents <see cref="ReadEmailDocumentsAsync"/> lists for C, which is the mirror's own set, and each is classified by the ONE
    /// classifier (<see cref="EmailDocumentClassifier.Classify"/>; this method keeps no copy of its rule). A
    /// <see cref="EmailDocumentClass.LinkedOnly"/> document is never written: it is counted
    /// (<see cref="BackfillDocumentOutcome.LinkedOnly"/>). So the backfill writes only a SUBSET of what a mirror re-file of C would
    /// write. A hand-linked document whose <c>sprk_sourcetype</c> someone edited to an email value WOULD be written, and that is still
    /// safe: editing it needs Write on the document, and the write never leaves the mirror's set. <c>sprk_sourcetype</c> never grants
    /// and never widens; a missing or unknown value fails closed (linked only).</para>
    /// <para><b>The write</b> is <see cref="WriteDocumentAsync"/>, the per-document write every alignment pass runs: task 159's
    /// <see cref="DocumentRefileCore"/> with <see cref="DocumentRefileCaller.None"/> (no person), <see cref="EmailDocumentFilingMap"/>
    /// columns in ONE update conditional on the document's row version, the app-only column refusal, then the restamp and the index
    /// refresh. It is not a session: no <c>Begin</c>, no <c>AlignAsync</c>, no write of C (its marker and row version are never touched),
    /// so <c>EmailDocumentFilingMirrorSessionGuardTests</c> keeps it out of the session entries and asserts it runs none. Outcomes: a
    /// row-version conflict, and any core outcome this code does not recognise, are <see cref="BackfillDocumentOutcome.Conflict"/>
    /// (skipped, counted, never retried: uac-r2's #3789 will add "record changed since the plan"); a secure exit with no F3 caller is
    /// <see cref="BackfillDocumentOutcome.HeldSecureExit"/>; a fault on one document is <see cref="BackfillDocumentOutcome.Failed"/>
    /// and the pass continues. A listing over <see cref="MaxEmailDocuments"/> is unfinished for C
    /// (<see cref="EmailDocumentBackfillResult.ListingTooLarge"/>), never partly applied.</para>
    /// <para><b>Does <c>ownerid</c> change?</b> The owner decision is the core's reparent (the resolver's owner rule, the secure and F3
    /// checks, the thread filing) and has no answer-without-writing entry, so report mode records
    /// <see cref="BackfillOwnerChange.Unknown"/>; apply mode reads the document's owner before and after its write.</para>
    /// <para>Throws when C or its listing cannot be read (the caller counts the communication as failed and goes on).</para>
    /// <para>Component Justification (CLAUDE.md §11): (1) Existing — <see cref="AlignPassesAsync"/> aligns documents of a C that was
    /// just re-filed, and moves only what follows it. (2) Extension — it reuses its per-document write and listing and the one
    /// classifier; only the decision (fill empty, reshape equal) and the absence of a prior filing are new. (3) Cost of doing nothing —
    /// the documents of communications filed before E-1 stay filed to nothing, so the Console and the external grids never show them.</para>
    /// </remarks>
    public async Task<EmailDocumentBackfillResult> BackfillAsync(Guid communicationId, bool apply, CancellationToken ct)
    {
        var current = await ReadCurrentAsync(communicationId, ct).ConfigureAwait(false);
        var result = new EmailDocumentBackfillResult { CommunicationId = communicationId, Applied = apply };

        if (TargetsOf(current) is not { } targets)
            return result with { Skipped = UnconfirmedSkipOf(current) };
        if (!IsEmail(current))
            return result with { Skipped = BackfillSkipReason.NotEmail };
        var marker = EmailDocumentFilingPendingMarker.Parse(current.GetAttributeValue<string>(PendingMarkerColumn));
        if (marker.State != EmailDocumentFilingPendingMarker.MarkerState.Absent)
        {
            // Task 158 round 5e (item 2, uac-r2 option b): the report counts the marker's pending documents (parsed; no read,
            // no write); an overflow or unreadable marker says so instead of a count.
            var named = marker.State == EmailDocumentFilingPendingMarker.MarkerState.Valid && !marker.Overflow;
            return result with
            {
                Skipped = BackfillSkipReason.Marker,
                MarkerPendingState = marker.State == EmailDocumentFilingPendingMarker.MarkerState.Invalid
                    ? BackfillMarkerPending.Unreadable
                    : named ? BackfillMarkerPending.Listed : BackfillMarkerPending.Overflow,
                MarkerPending = named ? marker.Pending.Distinct().ToArray() : [],
                MarkerCreateEntries = marker.State == EmailDocumentFilingPendingMarker.MarkerState.Valid ? marker.Created.Count : 0,
            };
        }

        IReadOnlyList<Entity> listed;
        try
        {
            listed = await ReadEmailDocumentsAsync(communicationId, ct).ConfigureAwait(false);
        }
        catch (ListingTooLargeException ex)
        {
            _logger.LogWarning(ex,
                "Email-document backfill: communication {CommunicationId} has more than {Max} email documents; none was decided or written.",
                communicationId, MaxEmailDocuments);
            return result with { ListingTooLarge = true };
        }

        if (listed.Any(IsSubmissionDocument))
        {
            _logger.LogInformation(
                "Email-document backfill: communication {CommunicationId} is an invoice-submission email; its documents are not backfilled.",
                communicationId);
            return result with { Skipped = BackfillSkipReason.Submission };
        }

        var classes = EmailDocumentClassifier.Classify(listed, communicationId);
        var scope = new FillEmptyScope(targets);
        var governing = EmailDocumentFilingMap.GoverningOf(current, RegardingFieldMap.All);
        var targetColumn = (EmailDocumentFilingMap.DirectFieldOfGoverning(governing)
                            ?? EmailDocumentFilingMap.RelatedFieldFor(governing?.LogicalName))?.LogicalName;
        var facts = new List<EmailDocumentBackfillFact>(listed.Count);
        var changed = new Dictionary<Guid, Entity>();
        foreach (var document in listed)
        {
            ct.ThrowIfCancellationRequested();
            var documentClass = classes[document.Id];
            var decision = scope.Decide(document, documentClass);
            var changes = decision is FillDecision.Fill or FillDecision.Reshape
                ? ChangesFor(document, targets)
                : new Dictionary<string, EntityReference?>();
            var owner = BackfillOwnerChange.Unknown;
            BackfillDocumentOutcome outcome;
            switch (decision)
            {
                case FillDecision.LinkedOnly:
                    outcome = BackfillDocumentOutcome.LinkedOnly;
                    break;
                case FillDecision.LeaveEqual:
                    outcome = BackfillDocumentOutcome.LeftEqual;
                    break;
                case FillDecision.LeaveFiled:
                    outcome = BackfillDocumentOutcome.LeftFiled;
                    break;
                default:
                    var fill = decision == FillDecision.Fill;
                    if (!apply)
                    {
                        outcome = fill ? BackfillDocumentOutcome.WouldFill : BackfillDocumentOutcome.WouldReshape;
                        break;
                    }

                    var ownerBefore = await OwnerOfAsync(document.Id).ConfigureAwait(false);
                    var write = await WriteDocumentAsync(communicationId, document, targets, governing, refiler: null)
                        .ConfigureAwait(false);
                    outcome = write switch
                    {
                        DocumentWrite.Written => fill ? BackfillDocumentOutcome.Filled : BackfillDocumentOutcome.Reshaped,
                        DocumentWrite.HeldSecureExit => BackfillDocumentOutcome.HeldSecureExit,
                        DocumentWrite.Conflict => BackfillDocumentOutcome.Conflict,
                        // HeldRestrictedExit too, which a fill (filed to nothing) or a reshape (C's records kept) never meets: it
                        // leaves no record.
                        _ => BackfillDocumentOutcome.Failed,
                    };
                    if (write == DocumentWrite.Written)
                    {
                        changed[document.Id] = document;

                        // As every alignment pass does: the document's stored Access Permission follows its new filing now, not a
                        // reconcile cycle later. Never throws.
                        await _restamper.RefreshInheritedAccessPermissionAsync(DocumentTable, document.Id, CancellationToken.None)
                            .ConfigureAwait(false);
                        var ownerAfter = await OwnerOfAsync(document.Id).ConfigureAwait(false);
                        owner = ownerBefore is null || ownerAfter is null
                            ? BackfillOwnerChange.Unknown
                            : ownerBefore == ownerAfter ? BackfillOwnerChange.Unchanged : BackfillOwnerChange.Changed;
                    }

                    break;
            }

            facts.Add(new EmailDocumentBackfillFact(
                document.Id,
                documentClass,
                outcome,
                IsEml: documentClass == EmailDocumentClass.Archive,
                TargetTable: governing?.LogicalName,
                TargetRecordId: governing?.Id,
                TargetColumn: targetColumn,
                ColumnsChanged: changes.Keys.Order(StringComparer.Ordinal).ToArray(),
                SetsRelatedServiceRequest: changes.TryGetValue("sprk_relatedservicerequest", out var serviceRequest) && serviceRequest is not null,
                GraphDriveId: document.GetAttributeValue<string>(DriveIdColumn),
                OwnerChange: owner));
        }

        var handLinked = facts.Where(f => f.Outcome == BackfillDocumentOutcome.LinkedOnly).Select(f => f.DocumentId).ToArray();
        if (handLinked.Length > 0)
        {
            _logger.LogInformation(
                "Email-document backfill: {Count} document(s) linked to communication {CommunicationId} are hand-linked (no email "
                + "archive, no archive parent, and no email source type) and were left alone: {DocumentIds}.",
                handLinked.Length, communicationId, string.Join(",", handLinked));
        }

        var pendingIndexes = apply ? await RefreshIndexesAsync(changed.Values).ConfigureAwait(false) : 0;
        var targetRecords = targets
            .Where(t => t.Value is { } reference && reference.Id != Guid.Empty)
            .Select(t => new BackfillTargetRecord(t.Key, t.Value!.LogicalName, t.Value.Id))
            .OrderBy(t => t.Column, StringComparer.Ordinal)
            .ToArray();
        return result with { Documents = facts, IndexRefreshesPending = pendingIndexes, Targets = targetRecords };
    }

    /// <summary>The document's <c>ownerid</c> now (<see langword="null"/>: not readable), for the backfill's owner-change fact.</summary>
    private async Task<Guid?> OwnerOfAsync(Guid documentId)
    {
        try
        {
            var row = await _appOnly.RetrieveAsync(DocumentTable, documentId, [OwnerColumn], CancellationToken.None)
                .ConfigureAwait(false);
            return row.GetAttributeValue<EntityReference>(OwnerColumn)?.Id;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Email-document backfill: the owner of document {DocumentId} could not be read.", documentId);
            return null;
        }
    }

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 158 part 2C (uac-r2 condition k, M9): stamps <c>sprk_relatedcommunication</c> = C on every
    /// document saved under an .eml archive of C that carries no communication link of its own (a parent-only child:
    /// <see cref="EmailDocumentClass.ArchiveChild"/> with the column empty). Run BEFORE <see cref="BackfillAsync"/>, so a stamped child is
    /// a candidate with its link in the same run. Report mode (<paramref name="apply"/> false) writes nothing and counts
    /// <see cref="ArchiveChildStampOutcome.WouldStamp"/>. A communication one of whose documents is an invoice submission's
    /// (<c>sprk_restrictedbysubmission</c>) is skipped and counted (<see cref="ArchiveChildStampResult.Skipped"/>), as
    /// <see cref="BackfillAsync"/> skips it.
    /// </summary>
    /// <remarks>
    /// <para><b>Never overwrites</b> a non-empty value: only a child whose column is empty is in scope, and the write is conditional
    /// on the row version read with it (a link set since then is a <see cref="ArchiveChildStampOutcome.Conflict"/>, never overwritten).</para>
    /// <para><b>The write</b> copies <c>EmailArchiveCommunicationLinkSweepJob.LinkAsync</c>: <c>sprk_relatedcommunication</c> only,
    /// through <see cref="IGenericEntityService.UpdateIfRowVersionMatchesAsync"/>. That column is a D7 link, which the GENERIC
    /// app-only refusal (<c>InheritedAccessPermission.RefuseAppOnlyWrite</c>) does refuse by design — it guards a playbook's or a
    /// mapping's payload, and says "the BFF's own typed writers" (the Office create, the archive create, this sweep) do not use that
    /// path. So, as the sweep job does, this typed writer does not ask it; the column and the value are fixed here, never from a
    /// request. No restamp follows, as none follows the sweep's link.</para>
    /// <para>Throws when the listing cannot be read other than by size (the caller counts the communication as failed).</para>
    /// </remarks>
    public async Task<ArchiveChildStampResult> StampArchiveChildrenAsync(Guid communicationId, bool apply, CancellationToken ct)
    {
        var result = new ArchiveChildStampResult { CommunicationId = communicationId, Applied = apply };
        IReadOnlyList<Entity> listed;
        try
        {
            listed = await ReadEmailDocumentsAsync(communicationId, ct).ConfigureAwait(false);
        }
        catch (ListingTooLargeException ex)
        {
            _logger.LogWarning(ex,
                "Email-document backfill: communication {CommunicationId} has more than {Max} email documents; no child was stamped.",
                communicationId, MaxEmailDocuments);
            return result with { ListingTooLarge = true };
        }

        if (listed.Any(IsSubmissionDocument))
        {
            // As BackfillAsync: an invoice-submission email's documents are not touched by this task's passes.
            _logger.LogInformation(
                "Email-document backfill: communication {CommunicationId} is an invoice-submission email; none of its documents is stamped.",
                communicationId);
            return result with { Skipped = BackfillSkipReason.Submission };
        }

        var classes = EmailDocumentClassifier.Classify(listed, communicationId);
        var facts = new List<ArchiveChildStampFact>();
        foreach (var child in listed.Where(d =>
                     classes[d.Id] == EmailDocumentClass.ArchiveChild
                     && (d.GetAttributeValue<EntityReference>(RelatedCommunicationColumn)?.Id ?? Guid.Empty) == Guid.Empty))
        {
            ct.ThrowIfCancellationRequested();
            facts.Add(new ArchiveChildStampFact(
                child.Id, apply ? await StampOneAsync(communicationId, child, ct).ConfigureAwait(false) : ArchiveChildStampOutcome.WouldStamp));
        }

        return result with { Documents = facts };
    }

    private async Task<ArchiveChildStampOutcome> StampOneAsync(Guid communicationId, Entity child, CancellationToken ct)
    {
        if (VersionOf(child) is not { } version)
        {
            // An unconditional write could overwrite a link set since the read: refused (as the sweep job does).
            _logger.LogWarning(
                "Email-document backfill: document {DocumentId} carries no row version, so its communication link cannot be written "
                + "conditionally; not stamped.", child.Id);
            return ArchiveChildStampOutcome.Failed;
        }

        try
        {
            await _appOnly.UpdateIfRowVersionMatchesAsync(
                DocumentTable,
                child.Id,
                version,
                new Dictionary<string, object> { [RelatedCommunicationColumn] = new EntityReference(CommunicationTable, communicationId) },
                ct).ConfigureAwait(false);
        }
        catch (System.Data.DBConcurrencyException)
        {
            _logger.LogInformation(
                "Email-document backfill: document {DocumentId} changed since it was read; not stamped, the next run looks again.",
                child.Id);
            return ArchiveChildStampOutcome.Conflict;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "Email-document backfill: stamping document {DocumentId} with communication {CommunicationId} failed; counted, the run "
                + "continues.", child.Id, communicationId);
            return ArchiveChildStampOutcome.Failed;
        }

        _logger.LogInformation(
            "Email-document backfill: document {DocumentId} saved under an archive of communication {CommunicationId} was linked to it.",
            child.Id, communicationId);
        return ArchiveChildStampOutcome.Stamped;
    }

    /// <summary>What <see cref="AroundPlainWriteAsync"/> answers when it refused nothing (no owner decision is made).</summary>
    private static readonly RecordOwnerResolution PlainWriteDone =
        RecordOwnerResolution.Unchanged("a change to the communication's filing that is no re-file of its owner");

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

    /// <summary>
    /// Every record <paramref name="document"/> is filed to, through any of its filing links (<see cref="FilingLinks"/>, uac-r2
    /// gate F-1: not only the columns the mapping owns), as (table, id) with the table in lower case: a direct column and its
    /// related twin naming the same record are one record.
    /// </summary>
    internal static IReadOnlySet<(string Table, Guid Id)> FiledRecordsOf(Entity document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var records = new HashSet<(string Table, Guid Id)>();
        foreach (var (column, table) in FilingLinks)
        {
            if (document.GetAttributeValue<EntityReference>(column) is { } held && held.Id != Guid.Empty)
                records.Add(PriorFiling.KeyOf(table, held.Id));
        }

        return records;
    }

    /// <summary>
    /// Uac-r2 gate F1 rule B: whether <paramref name="document"/> follows C — every record it is filed to (every filing link,
    /// <see cref="FiledRecordsOf"/>: an owned column, direct or related alike, or any other) is one C was filed to before the move (<paramref name="prior"/>). A document filed to nothing
    /// follows only when C was filed to nothing before (<see cref="PriorFiling.Records"/> empty) or was Suggested
    /// (<see cref="PriorFiling.SuggestedBefore"/>). A document that does not follow was filed on its own: the mirror never writes it.
    /// </summary>
    internal static bool Follows(Entity document, PriorFiling prior) => Follows(document, prior, writtenByThisPass: null);

    /// <summary>
    /// <see cref="Follows(Entity, PriorFiling)"/> within one alignment: a document this alignment itself wrote is also allowed the
    /// records it wrote to it (<paramref name="writtenByThisPass"/>), so it keeps following C when another re-file of C lands
    /// between two passes — and stops following the moment someone files it to any other record.
    /// </summary>
    private static bool Follows(Entity document, PriorFiling prior, IReadOnlySet<(string Table, Guid Id)>? writtenByThisPass)
    {
        ArgumentNullException.ThrowIfNull(prior);
        var records = FiledRecordsOf(document);
        return records.Count == 0
            ? prior.Records.Count == 0 || prior.SuggestedBefore || writtenByThisPass is not null
            : records.All(r => prior.Records.Contains(r) || writtenByThisPass?.Contains(r) == true);
    }

    /// <summary>
    /// Uac-r2 gate F1 rule A: the records C was filed to before the move (every regarding lookup of <c>RegardingFieldMap</c>, as
    /// read BEFORE the write, unioned with a valid marker's <c>prior</c>), and whether C was Suggested then. Never C's filing
    /// after the write.
    /// </summary>
    internal sealed class PriorFiling
    {
        private PriorFiling(IReadOnlyList<EntityReference> references, bool suggestedBefore)
        {
            References = references;
            Records = references.Select(r => KeyOf(r.LogicalName, r.Id)).ToHashSet();
            SuggestedBefore = suggestedBefore;
        }

        /// <summary>The records, in order, each once: what a marker's <c>prior</c> is written as.</summary>
        internal IReadOnlyList<EntityReference> References { get; }

        /// <summary>The records as (lower-case table, id).</summary>
        internal IReadOnlySet<(string Table, Guid Id)> Records { get; }

        /// <summary>Whether C's filing was Suggested before the write (<see cref="TargetsOf"/> answered <see langword="null"/>).</summary>
        internal bool SuggestedBefore { get; }

        /// <summary>The union of <paramref name="sets"/>, keeping the first spelling of each record.</summary>
        internal static PriorFiling Of(bool suggestedBefore, params IEnumerable<EntityReference>[] sets) => new(
            sets.SelectMany(s => s)
                .Where(r => r is not null && r.Id != Guid.Empty && !string.IsNullOrWhiteSpace(r.LogicalName))
                .DistinctBy(r => KeyOf(r.LogicalName, r.Id))
                .ToArray(),
            suggestedBefore);

        internal static (string Table, Guid Id) KeyOf(string table, Guid id) => (table.Trim().ToLowerInvariant(), id);
    }

    /// <summary>
    /// Uac-r2 gate F-2/F-3 (record-set ruling): what a pass with no person may move — no person's Write vouches for any
    /// document, so only one whose filing records (<see cref="FiledRecordsOf"/>: every filing link, a direct column and its
    /// related twin one record) EQUAL the records of C's targets as read BEFORE the write (<see cref="RecordsBefore"/>) — a
    /// subset or a superset is not vouched, and an empty set on either side never is — or one a valid marker lists
    /// (<see cref="Pending"/>). The column shape does not matter (a legacy attachment holding C's governing matter in its related
    /// column is vouched, and its write puts it in the create-path columns). Every candidate is still re-checked to follow C.
    /// Uac-r2 gate G-1: the vouching holds only while C is filed as THIS write left it (<see cref="FilingOfThisWrite"/>); once
    /// another re-file of C lands, only the marker's pending documents may move (<see cref="Vouches"/>).
    /// </summary>
    internal sealed class NoPersonScope
    {
        internal NoPersonScope(
            IReadOnlyDictionary<string, EntityReference?>? targetsBefore, IEnumerable<Guid> pending,
            IReadOnlyList<EntityReference>? filingOfThisWrite)
        {
            FilingOfThisWrite = filingOfThisWrite;
            RecordsBefore = (targetsBefore?.Values ?? [])
                .OfType<EntityReference>()
                .Where(t => t.Id != Guid.Empty)
                .Select(t => PriorFiling.KeyOf(t.LogicalName, t.Id))
                .ToHashSet();
            Pending = pending.ToHashSet();
        }

        /// <summary>The records of C's targets as read before the write, as (lower-case table, id); empty when C had none or
        /// was Suggested then.</summary>
        internal IReadOnlySet<(string Table, Guid Id)> RecordsBefore { get; }

        /// <summary>The marker's pending ids (empty when C carries no marker).</summary>
        internal IReadOnlySet<Guid> Pending { get; }

        /// <summary>C's filing as this write leaves it (<see langword="null"/>: not known, so nothing is vouched).</summary>
        internal IReadOnlyList<EntityReference>? FilingOfThisWrite { get; }

        /// <summary>
        /// Uac-r2 gate G-1: whether the vouching still holds for C as re-read now — its filing (as a record set) is the one THIS
        /// write left. Another re-file landed otherwise (a person's, perhaps refused a document), and a vouched document would take
        /// records no one vouched for.
        /// </summary>
        internal bool Vouches(Entity communication) =>
            FilingOfThisWrite is { } expected
            && SameRecords(expected, EmailDocumentFilingMap.FilingOf(communication, RegardingFieldMap.All));

        /// <summary>The ids among <paramref name="documents"/> this pass may move, plus every pending id.</summary>
        internal IReadOnlySet<Guid> DocumentsVouchedFor(IEnumerable<Entity> documents) =>
            documents
                .Where(Vouched)
                .Select(d => d.Id)
                .Concat(Pending)
                .ToHashSet();

        private bool Vouched(Entity document)
        {
            if (RecordsBefore.Count == 0)
                return false;

            var records = FiledRecordsOf(document);
            return records.Count > 0 && records.SetEquals(RecordsBefore);
        }
    }

    /// <summary>What <see cref="FillEmptyScope"/> decides for one document of C.</summary>
    internal enum FillDecision
    {
        /// <summary>Hand-linked (<see cref="EmailDocumentClass.LinkedOnly"/>): never written.</summary>
        LinkedOnly,

        /// <summary>Already holds C's filing in every owned column: nothing to write.</summary>
        LeaveEqual,

        /// <summary>Filed to no record: written C's filing.</summary>
        Fill,

        /// <summary>Filed to exactly C's records, in other columns: written the create-path columns.</summary>
        Reshape,

        /// <summary>Filed to any other record: never written.</summary>
        LeaveFiled,
    }

    /// <summary>
    /// Task 158 part 2C (owner rulings: fill empty only; hand-linked documents never follow): what the backfill may write, decided
    /// per document, in report and apply mode by this one piece of code. It vouches ONLY the documents the one classifier calls
    /// <see cref="EmailDocumentClass.Archive"/>, <see cref="EmailDocumentClass.ArchiveChild"/> or
    /// <see cref="EmailDocumentClass.EmailAttachment"/>, and of those only one filed to NO record (<see cref="FillDecision.Fill"/>)
    /// or to exactly C's records as (table, id) keys (<see cref="FillDecision.Reshape"/>, when its columns differ from the
    /// create-path shape); a document filed to any other record is left, whatever follows or does not (<see cref="Follows"/> and
    /// <see cref="PriorFiling"/> are about a re-file of C, which a backfill is not). The scope never names a document the listing
    /// did not read, so the backfill writes a subset of what a mirror re-file of C would write.
    /// </summary>
    internal sealed class FillEmptyScope
    {
        private readonly IReadOnlyDictionary<string, EntityReference?> _targets;
        private readonly IReadOnlySet<(string Table, Guid Id)> _recordsOfC;

        /// <param name="targets"><see cref="TargetsOf"/> of C (never Suggested here).</param>
        internal FillEmptyScope(IReadOnlyDictionary<string, EntityReference?> targets)
        {
            _targets = targets ?? throw new ArgumentNullException(nameof(targets));
            _recordsOfC = targets.Values.OfType<EntityReference>()
                .Where(t => t.Id != Guid.Empty)
                .Select(t => PriorFiling.KeyOf(t.LogicalName, t.Id))
                .ToHashSet();
        }

        internal FillDecision Decide(Entity document, EmailDocumentClass documentClass)
        {
            ArgumentNullException.ThrowIfNull(document);
            if (documentClass == EmailDocumentClass.LinkedOnly)
                return FillDecision.LinkedOnly;
            if (Aligned(document, _targets))
                return FillDecision.LeaveEqual;

            var filed = FiledRecordsOf(document);
            if (filed.Count == 0)
                return FillDecision.Fill;

            return filed.SetEquals(_recordsOfC) ? FillDecision.Reshape : FillDecision.LeaveFiled;
        }
    }

    /// <summary>Whether two filings name the same records, as (lower-case table, id) sets (order and column do not matter).</summary>
    private static bool SameRecords(IReadOnlyList<EntityReference> before, IReadOnlyList<EntityReference> after) =>
        before.Select(r => PriorFiling.KeyOf(r.LogicalName, r.Id)).ToHashSet()
            .SetEquals(after.Select(r => PriorFiling.KeyOf(r.LogicalName, r.Id)));

    /// <summary>Task 158 round 5 (item 9): whether <paramref name="marker"/> is valid and holds only "unfiled at create" entries —
    /// no prior, no pending document, not overflow (no re-file of C is pending in it).</summary>
    private static bool HoldsOnlyCreateEntries(EmailDocumentFilingPendingMarker.ParsedMarker marker) =>
        marker.State == EmailDocumentFilingPendingMarker.MarkerState.Valid
        && !marker.Overflow && marker.Prior.Count == 0 && marker.Pending.Count == 0 && marker.Created.Count > 0;

    /// <summary>A marker's <c>prior</c> when it is valid (overflow included); nothing otherwise.</summary>
    private static IEnumerable<EntityReference> PriorOfMarker(EmailDocumentFilingPendingMarker.ParsedMarker marker) =>
        marker.State == EmailDocumentFilingPendingMarker.MarkerState.Valid ? marker.Prior : [];

    /// <summary>The columns of C <see cref="FollowsAsStored"/> reads: its type and status, every regarding column and the retry
    /// marker.</summary>
    internal static IReadOnlyList<string> FollowsAsStoredColumns { get; } = CommunicationColumns
        .Concat(RegardingFieldMap.AllRegardingFields)
        .Append(PendingMarkerColumn)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    /// <summary>
    /// Task 156 (uac-r2 review B4): whether <paramref name="document"/> (a row of <see cref="ReadEmailDocumentsAsync"/>) follows
    /// <paramref name="communication"/> as both are stored NOW, before a writer moves C: rule B (<see cref="Follows(Entity, PriorFiling)"/>)
    /// against C's filing as read and a valid marker's earlier filing (<c>prior</c>), Suggested as C's status says. A document filed
    /// on its own does not follow: a re-file of it is its own, and never moves C.
    /// </summary>
    internal static bool FollowsAsStored(Entity document, Entity communication)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(communication);
        return Follows(document, PriorFiling.Of(
            TargetsOf(communication) is null,
            EmailDocumentFilingMap.FilingOf(communication, RegardingFieldMap.All),
            PriorOfMarker(EmailDocumentFilingPendingMarker.Parse(communication.GetAttributeValue<string>(PendingMarkerColumn)))));
    }

    /// <summary>#3880: a communication whose documents follow it: an Email or a Message (<see cref="EmailDocumentClassifier.HasFollowers"/>,
    /// the one rule). The name is kept so every gate that asks it reads as before. Task 156: the email-document write gate asks it too.</summary>
    internal static bool IsEmail(Entity communication) => EmailDocumentClassifier.HasFollowers(communication);

    /// <summary>Whether <paramref name="document"/> carries the invoice-submission marker. Task 156: the email-document write gate
    /// decides "invoice submission" with it over C's whole listing, as the mirror does.</summary>
    internal static bool IsSubmissionDocument(Entity document) =>
        document.GetAttributeValue<bool?>(InheritedAccessPermission.SubmissionMarkerColumn) == true;

    /// <summary>
    /// Task 158 (owner ruling 2026-12-06, "Narrow the mirror"): the documents of <paramref name="listed"/> that may be decided on
    /// — everything <see cref="EmailDocumentClassifier.Classify"/> does not call <see cref="EmailDocumentClass.LinkedOnly"/> — and
    /// the ids of those it does (hand-linked: never written, never pending, reported). The only place the mirror applies the rule.
    /// </summary>
    private static (IReadOnlyList<Entity> Movable, IReadOnlyList<Guid> HandLinked) Narrow(
        IReadOnlyList<Entity> listed, Guid communicationId)
    {
        var classes = EmailDocumentClassifier.Classify(listed, communicationId);
        return (
            listed.Where(d => classes[d.Id] != EmailDocumentClass.LinkedOnly).ToArray(),
            listed.Where(d => classes[d.Id] == EmailDocumentClass.LinkedOnly).Select(d => d.Id).ToArray());
    }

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
    private Task<IReadOnlyList<Entity>> ReadEmailDocumentsAsync(Guid communicationId, CancellationToken ct) =>
        ReadEmailDocumentsAsync(_appOnly, communicationId, ct);

    /// <summary>
    /// <see cref="ReadEmailDocumentsAsync(Guid, CancellationToken)"/> through <paramref name="appOnly"/> (THE app-only entity service):
    /// the one listing of C's email documents, which task 156's email-document write gate classifies too (no second copy of the query).
    /// </summary>
    internal static async Task<IReadOnlyList<Entity>> ReadEmailDocumentsAsync(
        IGenericEntityService appOnly, Guid communicationId, CancellationToken ct)
    {
        var own = new QueryExpression(DocumentTable)
        {
            ColumnSet = new ColumnSet(DocumentColumns),
            PageInfo = new PagingInfo { Count = MaxEmailDocuments, PageNumber = 1 },
        };
        own.Criteria.AddCondition(RelatedCommunicationColumn, ConditionOperator.Equal, communicationId);
        var linked = await appOnly.RetrieveMultipleAsync(own, ct).ConfigureAwait(false);
        if (linked.MoreRecords)
            throw new ListingTooLargeException($"More than {MaxEmailDocuments} documents link to the communication.");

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
            var saved = await appOnly.RetrieveMultipleAsync(children, ct).ConfigureAwait(false);
            if (saved.MoreRecords)
                throw new ListingTooLargeException($"More than {MaxEmailDocuments} documents are saved under the communication's archives.");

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

    /// <summary>More than <see cref="MaxEmailDocuments"/> documents in one listing (task 158 part 2C: the backfill reports it as
    /// unfinished for that communication, never a partly applied prefix).</summary>
    internal sealed class ListingTooLargeException(string message) : InvalidOperationException(message);

    /// <summary>
    /// The passes (see the class remarks). <see langword="true"/> when every document that follows C (<see cref="Follows"/>,
    /// over <paramref name="prior"/>) and may be moved holds C's filing (or there is nothing to mirror); <see langword="false"/>
    /// when one still differs after <see cref="MaxAlignAttempts"/> passes. <paramref name="scope"/>, set on a pass with no person,
    /// names the only documents it may move (uac-r2 gate F1 rule E, F-2/F-3), fixed at its first listing; another document that
    /// follows is left in <paramref name="pass"/> for the report, never written and never pending. A document that does not
    /// follow C, or whose person may not write it (<paramref name="person"/>, rule D), is never written and never pending; it is
    /// left in <paramref name="pass"/> for the report. Each re-filed document is added to <paramref name="changed"/>; the
    /// documents still to move at the last read are left in <paramref name="pass"/> for the marker. Throws on a read fault (the
    /// caller answers unfinished). Task 166: <paramref name="request"/> is the re-file this pass follows, for its configuration
    /// cache and probe opt-in (<see cref="RecordReparent.LookupCache"/>) only.
    /// </summary>
    private async Task<bool> AlignPassesAsync(
        Guid communicationId, PriorFiling prior, NoPersonScope? scope, SecureRemovalCaller? person,
        Dictionary<Guid, Entity> changed, PassState pass, RecordReparent request, bool honourCreateEntries = false)
    {
        // Task 158 round 4a (uac-r2 Q1): the "unfiled at create" entries this pass may honour (the retry's only), as read at its
        // start; each is checked against C as each attempt reads it (limit 2) and the document as listed then (limit 4).
        pass.HonoursCreateEntries = honourCreateEntries;
        var createEntries = honourCreateEntries && pass.MarkerRead
                            && pass.MarkerState == EmailDocumentFilingPendingMarker.MarkerState.Valid
            ? pass.Marker.Created
            : EmailDocumentFilingPendingMarker.EmptyCreated;
        var refusedAtCreateRetry = new HashSet<Guid>();
        IReadOnlySet<Guid>? only = null;
        var narrowed = false;
        var writable = new Dictionary<Guid, bool>();
        var written = new Dictionary<Guid, IReadOnlySet<(string Table, Guid Id)>>();
        for (var attempt = 0; ; attempt++)
        {
            pass.Pending = null; // unknown until this attempt's listing is read
            var communication = await _appOnly
                .RetrieveAsync(CommunicationTable, communicationId, CommunicationColumns, CancellationToken.None)
                .ConfigureAwait(false);
            // Task 158 round 4b: what decides which "unfiled at create" entries are still valid when this pass settles the marker.
            pass.Binding = CreateFiling.BindingOf(communication);
            if (!IsEmail(communication) || TargetsOf(communication) is not { } targets)
            {
                // Nothing to mirror now (no longer an email, or unconfirmed): no document moves, and the change is finished for its
                // writer. Task 158 fix round 3: the marker is PARKED, never written. Its prior is the repair a later confirm needs
                // (a document left on C's old record follows only while the marker names that record), and a marker another writer
                // wrote that this mirror cannot read is not this pass's to clear. The retry job skips a parked row (no write).
                pass.LeaveMarker = true;
                pass.Parked = true;
                pass.Pending = [];
                return true;
            }

            var listed = await ReadEmailDocumentsAsync(communicationId, CancellationToken.None).ConfigureAwait(false);
            if (listed.Any(IsSubmissionDocument))
            {
                _logger.LogInformation(
                    "Email-document mirror: communication {CommunicationId} is an invoice-submission email; its documents are not mirrored.",
                    communicationId);
                pass.LeaveMarker = true;
                return true;
            }

            // Owner ruling 2026-12-06: a hand-linked (linked-only) document is no email document of C. It is decided on by nothing
            // below: no write, never pending; reported.
            var (documents, handLinked) = Narrow(listed, communicationId);
            pass.HandLinked.Clear();
            pass.HandLinked.UnionWith(handLinked);

            // Uac-r2 gate F-2/F-3: a pass with no person moves only the documents vouched for, as its FIRST listing shows them
            // (a document this pass itself moves no longer holds C's earlier records on a later attempt, but stays in the set).
            // Gate G-1: on EVERY attempt, once C's filing is no longer the one this write left (another re-file of C landed), only
            // the marker's pending documents may move; the vouched-only ones are left, never written, never pending.
            if (scope is not null && !narrowed && !scope.Vouches(communication))
            {
                narrowed = true;
                only = scope.Pending;
                _logger.LogWarning(
                    "Email-document mirror: communication {CommunicationId} was re-filed again while a pass with no person ran; only "
                    + "the documents its retry marker lists may move.", communicationId);
            }

            only ??= scope?.DocumentsVouchedFor(documents);
            pass.TargetedFiling = EmailDocumentFilingMap.FilingOf(communication, RegardingFieldMap.All);

            // Uac-r2 gate F1: only a document that follows C moves. One that is filed on its own (rule C), whose person may not
            // write it (rule D, option b), or that no person vouched for (F-2/F-3), is left where it is: no write, never pending.
            pass.FiledOnTheirOwn.Clear();
            pass.NotWritable.Clear();
            pass.NotMovedWithoutPerson.Clear();
            var misaligned = new List<Entity>();
            var binding = createEntries.Count > 0 ? CreateFiling.BindingOf(communication) : null;
            pass.CreateEntryDocumentsAccounted.Clear();
            pass.CreateEntryDocumentsLeftUnfiled.Clear();
            foreach (var document in documents)
            {
                if (Aligned(document, targets))
                    continue;

                // Uac-r2 Q1 (the narrow F1 amendment): a document created unfiled under this C follows it on the retry while its
                // entry is bound to C's filing as read now (limit 2: re-filed, status changed or marker cleared since: void) and
                // it is still filed to nothing (limit 4: filed by anyone since: rule B decides, the entry is ignored). The usual
                // owner and stamp decision is asked first through the create's own helper (limit 5); an undecided one is left.
                if (binding is not null
                    && createEntries.TryGetValue(document.Id, out var bound) && string.Equals(bound, binding, StringComparison.Ordinal)
                    && FiledRecordsOf(document).Count == 0)
                {
                    if (refusedAtCreateRetry.Contains(document.Id))
                        continue;

                    var plan = await AtCreate.PlanAsync(document, communicationId, communication, null, CancellationToken.None)
                        .ConfigureAwait(false);
                    if (plan.Outcome != CreateFilingOutcome.Filed)
                    {
                        refusedAtCreateRetry.Add(document.Id);
                        _logger.LogError(
                            "Email-document mirror: document {DocumentId} of communication {CommunicationId}, created unfiled, was "
                            + "not filed by the retry either ({ReasonCode}); its entry is consumed and it is left for the backfill.",
                            document.Id, communicationId, plan.ReasonCode ?? plan.Outcome.ToString());
                        continue;
                    }

                    misaligned.Add(document);
                    continue;
                }

                if (!Follows(document, prior, written.GetValueOrDefault(document.Id)))
                {
                    pass.FiledOnTheirOwn.Add(document.Id);
                    continue;
                }

                if (only is not null && !only.Contains(document.Id))
                {
                    pass.NotMovedWithoutPerson.Add(document.Id);
                    continue;
                }

                if (person is not null && !await MayWriteAsync(communicationId, person, document.Id, writable).ConfigureAwait(false))
                {
                    pass.NotWritable.Add(document.Id);
                    continue;
                }

                misaligned.Add(document);
            }

            // Task 158 round 6 (item 2): the documents of the "unfiled at create" entries this pass read, as this listing shows
            // them — filed (by anyone) or already reported by the refused branch above, or left unfiled and why — so an entry
            // that leaves the marker without its document filed is never silent (ReportCreateEntriesConsumedUnfiled).
            foreach (var document in documents.Where(d => pass.Marker.Created.ContainsKey(d.Id)))
            {
                if (FiledRecordsOf(document).Count > 0 || refusedAtCreateRetry.Contains(document.Id))
                    pass.CreateEntryDocumentsAccounted.Add(document.Id);
                else
                    pass.CreateEntryDocumentsLeftUnfiled[document.Id] = misaligned.Contains(document) ? EntryNotWritten : EntryVoid;
            }

            pass.Pending = misaligned.Select(d => d.Id).ToArray();
            if (misaligned.Count == 0)
                return true;
            if (attempt >= MaxAlignAttempts)
                return false;

            // Uac-r2 condition 1: the governing record the core may write into a direct column is the one THIS read of C names,
            // through THE same reading and choice the core makes on its own read.
            var governing = EmailDocumentFilingMap.GoverningOf(communication, RegardingFieldMap.All);
            foreach (var document in misaligned)
            {
                if (await RefileDocumentAsync(communicationId, document, targets, governing, person, request).ConfigureAwait(false))
                {
                    changed[document.Id] = document;
                    pass.WrittenDocuments.Add(document.Id);
                    written[document.Id] = targets.Values.OfType<EntityReference>()
                        .Select(t => PriorFiling.KeyOf(t.LogicalName, t.Id)).ToHashSet();
                    pass.WrittenRecords.AddRange(targets.Values.OfType<EntityReference>());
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
        SecureRemovalCaller? refiler, RecordReparent request) =>
        await WriteDocumentAsync(communicationId, document, targets, governing, refiler, request).ConfigureAwait(false) == DocumentWrite.Written;

    /// <summary>How <see cref="WriteDocumentAsync"/> ended. The alignment passes read only <see cref="Written"/>; the backfill
    /// counts the others.</summary>
    private enum DocumentWrite
    {
        /// <summary>The document holds C's filing now.</summary>
        Written,

        /// <summary>The core refused a move out of a secure record because no person's F3 rights are available (nothing written).</summary>
        HeldSecureExit,

        /// <summary>Task 158 round 6 (item 3, uac-r2): a move with no person would take the document off an effectively Restricted
        /// record (<see cref="EffectivelyRestrictedAsync"/>, or one that could not be read): held for a person, as a secure exit is
        /// (nothing written).</summary>
        HeldRestrictedExit,

        /// <summary>The row version moved since the listing, or the core answered with an outcome this code does not recognise (a
        /// denial, another refusal): nothing written, never retried here (uac-r2's #3789 will add "record changed since the plan").</summary>
        Conflict,

        /// <summary>No row version, a refused column, or a fault: nothing written.</summary>
        Failed,
    }

    /// <summary>
    /// THE per-document write (task 158 part 2C: the alignment passes and the backfill both run it; there is no second copy). See
    /// <see cref="RefileDocumentAsync"/>; this returns how it ended instead of whether it was written. Task 166:
    /// <paramref name="request"/>, the re-file the alignment follows, hands its configuration cache and probe opt-in to the core;
    /// <see langword="null"/> (the backfill, the create filing): as before.
    /// </summary>
    private async Task<DocumentWrite> WriteDocumentAsync(
        Guid communicationId, Entity document, IReadOnlyDictionary<string, EntityReference?> targets, EntityReference? governing,
        SecureRemovalCaller? refiler, RecordReparent? request = null)
    {
        var changes = ChangesFor(document, targets);
        if (VersionOf(document) is not { } version)
        {
            _logger.LogWarning(
                "Email-document mirror: document {DocumentId} of communication {CommunicationId} carries no row version, so it is "
                + "not written (a conditional write needs one).", document.Id, communicationId);
            return DocumentWrite.Failed;
        }

        var fields = changes.ToDictionary(c => c.Key, c => c.Value is null ? (object)DBNull.Value : c.Value);

        // Task 188 r4e: an app-only document write asks THE refusal first. The mapping never names a D7 link, the Access
        // Permission or a BFF-owned column, so a refusal here is a mapping defect: logged, nothing written, the pass unfinished.
        if (InheritedAccessPermission.RefuseAppOnlyWrite(DocumentTable, fields.Keys, logger: _logger) is { } refused)
        {
            _logger.LogError(
                "Email-document mirror: the change to document {DocumentId} of communication {CommunicationId} was refused ({Code}); "
                + "nothing was written.", document.Id, communicationId, refused.RefusalCode);
            return DocumentWrite.Failed;
        }

        // Task 158 round 6 (item 3, uac-r2 ruling): a move with no person never takes a document off an effectively Restricted
        // record — it waits for a person, as a secure exit does (the core refuses that one below). Same Warning shape, its own code.
        if (refiler is null && await LeavesRestrictedRecordAsync(document, changes).ConfigureAwait(false))
        {
            _logger.LogWarning(
                "Email-document mirror: document {DocumentId} of communication {CommunicationId} was not re-filed ({Code}).",
                document.Id, communicationId, RestrictedExitNeedsPersonReasonCode);
            return DocumentWrite.HeldRestrictedExit;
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
                    LookupCache = request?.LookupCache,
                    ParallelFamilyProbes = request?.ParallelFamilyProbes ?? false,
                    DeferredWalks = request?.DeferredWalks,
                },
                CancellationToken.None).ConfigureAwait(false);
            if (outcome.IsWritten)
                return DocumentWrite.Written;

            _logger.LogWarning(
                "Email-document mirror: document {DocumentId} of communication {CommunicationId} was not re-filed ({Code}).",
                document.Id, communicationId, outcome.DeniedReasonCode ?? outcome.Refusal?.RefusalCode);

            // A secure exit with no F3 caller is the one refusal this code knows (held); every other outcome is skipped and counted
            // as a conflict, never retried.
            return outcome.Refusal?.SecureRemovalRefusal is not null ? DocumentWrite.HeldSecureExit : DocumentWrite.Conflict;
        }
        catch (Exception ex)
        {
            var conflict = IsVersionConflict(ex);
            _logger.LogWarning(ex,
                "Email-document mirror: the re-file of document {DocumentId} of communication {CommunicationId} {Reason}; it is read "
                + "again on the next pass.", document.Id, communicationId, conflict ? "met a newer row version" : "faulted");
            return conflict ? DocumentWrite.Conflict : DocumentWrite.Failed;
        }
    }

    /// <summary>Whether <paramref name="ex"/> is a conditional write meeting a newer row version (the write throws it, possibly
    /// wrapped by the step that ran it).</summary>
    private static bool IsVersionConflict(Exception ex)
    {
        for (var inner = ex; inner is not null; inner = inner.InnerException)
        {
            if (inner is System.Data.DBConcurrencyException)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Task 158 round 6 (item 3, uac-r2 ruling): whether <paramref name="changes"/> take <paramref name="document"/> off a record
    /// (one it is filed to now through any filing link, <see cref="FiledRecordsOf"/>, and not after the change) that is
    /// effectively Restricted (<see cref="EffectivelyRestrictedAsync"/>). A record whose answer could not be read counts as
    /// Restricted (fail closed).
    /// </summary>
    private async Task<bool> LeavesRestrictedRecordAsync(Entity document, IReadOnlyDictionary<string, EntityReference?> changes)
    {
        var after = new HashSet<(string Table, Guid Id)>();
        foreach (var (column, table) in FilingLinks)
        {
            var held = changes.TryGetValue(column, out var changed) ? changed : document.GetAttributeValue<EntityReference>(column);
            if (held is not null && held.Id != Guid.Empty)
                after.Add(PriorFiling.KeyOf(table, held.Id));
        }

        foreach (var (table, id) in FiledRecordsOf(document).Where(r => !after.Contains(r)))
        {
            if (await EffectivelyRestrictedAsync(_appOnly, _logger, table, id, CancellationToken.None).ConfigureAwait(false) ?? true)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Task 158 round 6 (item 3, uac-r2 ruling): whether <paramref name="table"/> <paramref name="recordId"/> is effectively
    /// Restricted, by the rule the BFF enforces (owner round 84, #1478, #3705), in the shape provisioning reads it: its OWN
    /// <c>sprk_accesspermission</c> ranks as Restricted (<see cref="InheritedAccessPermission.RanksAsRestricted"/>; read only on a
    /// table that carries the column), or it is Restricted through what it is filed under
    /// (<see cref="Sprk.Bff.Api.Infrastructure.ExternalAccess.EffectiveRootFlags.RestrictedThroughFilingAsync"/>, the call
    /// <c>SecureRootInheritance.IsRestrictedThroughFilingAsync</c> makes, over the app-only reader). <see langword="null"/> when
    /// that could not be read: the mirror holds the move (fail closed), the backfill report counts it as not known. Reads only;
    /// never throws a read fault.
    /// </summary>
    internal static async Task<bool?> EffectivelyRestrictedAsync(
        IGenericEntityService appOnly, ILogger logger, string table, Guid recordId, CancellationToken ct)
    {
        if (InheritedAccessPermission.SourceCarriesColumn(table))
        {
            int? own;
            try
            {
                var row = await appOnly.RetrieveAsync(table, recordId, [InheritedAccessPermission.Column], ct).ConfigureAwait(false);
                own = row?.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Email-document mirror: the Access Permission of {Table} {RecordId} could not be read.",
                    table, recordId);
                return null;
            }

            if (InheritedAccessPermission.RanksAsRestricted(own))
                return true;
        }

        return await Sprk.Bff.Api.Infrastructure.ExternalAccess.EffectiveRootFlags
            .RestrictedThroughFilingAsync(appOnly, logger, table, recordId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Uac-r2 gate F1 rule D: whether <paramref name="person"/> holds Write on the document <paramref name="documentId"/>, asked
    /// once per pass through the same seam as the record check (<see cref="SecureRemovalCaller.RecordRightsAsync"/>). A question
    /// that cannot be answered is a "no" (fail closed: the document stays where it is).
    /// </summary>
    private async Task<bool> MayWriteAsync(
        Guid communicationId, SecureRemovalCaller person, Guid documentId, Dictionary<Guid, bool> answered)
    {
        if (answered.TryGetValue(documentId, out var known))
            return known;

        bool may;
        try
        {
            may = (await person.RecordRightsAsync(DocumentEntitySet, documentId, CancellationToken.None).ConfigureAwait(false)
                   & AccessRights.Write) == AccessRights.Write;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Email-document mirror: whether the person may write document {DocumentId} of communication {CommunicationId} could "
                + "not be read; it is left where it is.", documentId, communicationId);
            may = false;
        }

        answered[documentId] = may;
        return may;
    }

    /// <summary>
    /// The marker as the pass read it at its start, with C's row version (rule F: every set and clear is conditional on it).
    /// A read that faults leaves <see cref="PassState.MarkerRead"/> false: never read as "no marker" (fail closed).
    /// </summary>
    private async Task ReadMarkerAsync(Guid communicationId, PassState pass)
    {
        try
        {
            var row = await _appOnly
                .RetrieveAsync(CommunicationTable, communicationId, [PendingMarkerColumn, VersionNumberColumn], CancellationToken.None)
                .ConfigureAwait(false);
            pass.Marker = EmailDocumentFilingPendingMarker.Parse(row.GetAttributeValue<string>(PendingMarkerColumn));
            pass.Version = VersionOf(row);
            pass.MarkerRead = true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Email-document mirror: the retry marker of communication {CommunicationId} could not be read; it is neither written "
                + "nor cleared by this pass.", communicationId);
            pass.MarkerRead = false;
        }
    }

    /// <summary>
    /// Uac-r2 gate F1 rule F (and marker condition 4): after the passes, C's marker is cleared when nothing is pending, or set to
    /// the documents still pending (<see cref="SetMarkerAsync"/>), each write conditional on the row version the pass read with
    /// the marker. A CLEAR that meets a newer version writes nothing (a Warning; the marker stays and the re-file is unfinished);
    /// a marker that cannot be written is logged CRITICAL — nothing else would bring task 158's pass back to C. A marker that
    /// could not be read, or that the pass must leave as it is, is never written. Answers whether the re-file is finished:
    /// nothing pending and no marker left on C.
    /// </summary>
    private async Task<bool> SettleMarkerAsync(Guid communicationId, PassState pass, bool aligned)
    {
        // Task 158 fix round 3: C has nothing to mirror now (unconfirmed, or no email): finished for the writer, marker untouched.
        if (pass.Parked)
        {
            // Task 158 round 4a/4b (uac-r2 Q1 limits 2-3): the entries this pass may drop (void ones; every one for the retry) leave
            // the marker; the rest of it stays parked as it is.
            if (pass.MarkerRead && pass.DroppedCreateEntries is { Count: > 0 } dropped)
                await ConsumeCreateEntriesAsync(communicationId, dropped, pass, EntryCommunicationNotConfirmed).ConfigureAwait(false);
            return true;
        }

        if (!pass.MarkerRead)
        {
            if (!aligned)
            {
                _logger.LogCritical(
                    "Email-document mirror: the email documents of communication {CommunicationId} are not all filed with it, and the "
                    + "retry marker could not be read, so it was not written.", communicationId);
            }

            return false;
        }

        if (pass.LeaveMarker)
        {
            // Task 158 round 4a/4b (Q1 limits 2-3): over a marker this pass otherwise leaves as it is, the retry still consumes the
            // entries it read and any other pass drops the void ones.
            if (pass.MarkerRead && pass.DroppedCreateEntries is { Count: > 0 } dropped)
                await ConsumeCreateEntriesAsync(communicationId, dropped, pass, EntryNotMirrored).ConfigureAwait(false);
            return aligned && pass.MarkerState == EmailDocumentFilingPendingMarker.MarkerState.Absent;
        }

        if (!aligned)
        {
            var finished = await SetMarkerAsync(communicationId, pass).ConfigureAwait(false);

            // Task 158 round 6 (item 2): the entries this pass read that the marker C holds now no longer carries were consumed.
            if (pass.MarkerWritten && pass.MarkerLeft is { } left)
            {
                ReportCreateEntriesConsumedUnfiled(
                    communicationId, pass.Marker.Created.Keys.Where(id => !left.Created.ContainsKey(id)), pass, EntryNotFiled);
            }

            return finished;
        }

        if (pass.MarkerState == EmailDocumentFilingPendingMarker.MarkerState.Absent)
            return true;

        // Task 158 round 4b (uac-r2 Q1 limit 1): a pass that does not honour "unfiled at create" entries never consumes a valid
        // one. Nothing of this writer's is pending, so the marker is reduced to those entries (its own since kept) instead of
        // cleared, for the marked retry to honour; already reduced to them: no write. The writer's re-file is finished.
        var kept = pass.KeptCreateEntries;
        string? remaining = null;
        if (kept.Count > 0)
        {
            var since = pass.MarkerState == EmailDocumentFilingPendingMarker.MarkerState.Valid ? pass.Marker.Since : DateTime.UtcNow;
            var reduced = EmailDocumentFilingPendingMarker.Serialize(since, [], [], kept);
            if (reduced.Outcome != EmailDocumentFilingPendingMarker.SerializeOutcome.Written)
            {
                _logger.LogCritical(
                    "Email-document mirror: the retry marker of communication {CommunicationId} could not be reduced to its "
                    + "unfiled-at-create entries; it is left as it is.", communicationId);
                return false;
            }

            if (SameMarker(pass.Marker, EmailDocumentFilingPendingMarker.Parse(reduced.Value)))
                return true;

            remaining = reduced.Value;
        }

        if (pass.Version is not { } version)
        {
            _logger.LogCritical(
                "Email-document mirror: communication {CommunicationId} carries no row version, so its retry marker was not cleared "
                + "(a conditional write needs one).", communicationId);
            return false;
        }

        try
        {
            await WriteMarkerAsync(communicationId, version, remaining).ConfigureAwait(false);
        }
        catch (System.Data.DBConcurrencyException ex)
        {
            _logger.LogWarning(ex,
                "Email-document mirror: communication {CommunicationId} changed after this pass read its retry marker; the marker "
                + "was not cleared, and the re-file is answered unfinished.", communicationId);
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogCritical(ex, "Email-document mirror: the retry marker of communication {CommunicationId} could not be cleared.",
                communicationId);
            return false;
        }

        ReportCreateEntriesConsumedUnfiled(communicationId, pass.DroppedCreateEntries, pass, EntryNotFiled); // round 6, item 2
        _logger.LogInformation(
            "Email-document mirror: the email documents of communication {CommunicationId} that follow it are all filed with it; "
            + "its retry marker was {MarkerOutcome}.", communicationId,
            remaining is null ? "cleared" : $"reduced to {kept.Count} unfiled-at-create entries for the retry");
        return true;
    }

    /// <summary>
    /// Sets C's marker to the documents still pending (<see cref="EmailDocumentFilingPendingMarker"/>: now; the prior filing the
    /// pass used, with every record this pass itself wrote a document to (uac-r2 gate K-a: a document it moved and then could not
    /// move again after a concurrent re-file of C still follows C on the retry); the pending ids), conditional on C's row version.
    /// Uac-r2 gate F-4: a SET that meets a newer version re-reads C's marker and version and MERGES — prior unioned, pending
    /// unioned, an overflow on either side stays overflow — and tries again, at most <see cref="MaxMarkerSetAttempts"/> times
    /// (the last failure is CRITICAL). A marker written meanwhile that this mirror cannot read is never overwritten (CRITICAL,
    /// naming the pending ids; gate K-2). When C's filing (as a record set) is no longer the one this pass targeted, another
    /// re-file of C landed and decided its documents itself: this pass's pending ids are NOT merged (a Warning naming them;
    /// gate K-1), and the re-file is answered unfinished. Task 158 round 5 (item 4): with the pending documents unknown, a valid
    /// marker C holds is left as it is when the pass adds no record to it (<see cref="AddsNoRecord"/>); round 5d (item 3): a marker
    /// it cannot read is never written over then (CRITICAL, ids only).
    /// Always <see langword="false"/>: something is pending.
    /// </summary>
    private Task<bool> SetMarkerAsync(Guid communicationId, PassState pass) =>
        SetMarkerAsync(_appOnly, _logger, communicationId, pass);

    /// <summary><see cref="SetMarkerAsync(Guid, PassState)"/> through <paramref name="appOnly"/> and <paramref name="logger"/>: THE
    /// marker set (the alignment passes, and task 158 round 5 item 2: the create-time helper, <see cref="CreateFiling"/>).</summary>
    private static async Task<bool> SetMarkerAsync(
        IGenericEntityService appOnly, ILogger logger, Guid communicationId, PassState pass)
    {
        IEnumerable<EntityReference> prior = (pass.Prior?.References ?? []).Concat(pass.WrittenRecords).ToArray();
        var pending = pass.Pending;
        var version = pass.Version;
        // Task 158 (condition l): `since` is when the marker was FIRST set. A pass over a marker C already holds (a retry that
        // could not finish) keeps that time, so a marker the retry never clears ages past the retry window and is reported as
        // stale; a first set is now.
        var since = pass.MarkerState == EmailDocumentFilingPendingMarker.MarkerState.Valid ? pass.Marker.Since : DateTime.UtcNow;
        // Task 158 part 2C (marker churn): the marker C holds as this pass last read it. A SET of the same content is not written:
        // a retry that fails again would otherwise change C's row version every run, and every writer whose write of C is
        // conditional on the version it read would get a needless conflict.
        var stored = pass.Marker;
        // Task 158 round 4a/4b (uac-r2 Q1 limits 1-3): of the "unfiled at create" entries this pass read at its start, the retry
        // consumes every one (one shot) and any other pass keeps the valid ones, dropping only the void ones. An entry written
        // after that read (a create meanwhile) is kept through the merge below.
        var kept = pass.KeptCreateEntries;
        IReadOnlyDictionary<Guid, string> created = kept;
        // Task 158 round 5 (item 4): the records this pass itself would add to the marker's prior.
        var ownPrior = prior.Select(r => PriorFiling.KeyOf(r.LogicalName, r.Id)).ToHashSet();
        for (var attempt = 1; ; attempt++)
        {
            // Task 158 round 5 (item 4): a pass whose documents could not be listed (pending unknown) over a valid marker C
            // already holds leaves that marker AS IT IS when it would add no record to it (its own prior is in the marker's prior
            // or is C's filing as its write leaves it: the retry, or a pass that moved nothing of C's filing). The capped
            // overflow marker it wrote before would drop the marker's "unfiled at create" entries and pending list for nothing.
            // A pass that moved C (its prior names a record the marker does not) still writes the overflow marker, so that
            // record is not lost (its entries are void then: C's binding changed).
            // Task 158 round 5d (item 3; uac-r2 gate K-2): with the pending documents unknown, a marker C holds that this mirror
            // cannot read is never overwritten — not even by the overflow marker (a pass that faulted on its K1 read never reached
            // the Invalid check that sets LeaveMarker).
            if (pending is null && stored.State == EmailDocumentFilingPendingMarker.MarkerState.Invalid)
            {
                logger.LogCritical(
                    "Email-document mirror: the email documents of communication {CommunicationId} could not all be listed, and it "
                    + "carries a retry marker this mirror cannot read; the marker is not overwritten.", communicationId);
                return false;
            }

            if (pending is null && stored.State == EmailDocumentFilingPendingMarker.MarkerState.Valid
                && AddsNoRecord(ownPrior, stored, pass.FilingOfThisWrite))
            {
                pass.MarkerWritten = true; // C's marker already covers this set (an overflow marker lists every document)
                pass.MarkerLeft = stored;
                logger.LogWarning(
                    "Email-document mirror: the email documents of communication {CommunicationId} could not all be listed; its "
                    + "retry marker already marks it and this pass adds no record to it, so it is left as it is.", communicationId);
                return false;
            }

            var result = EmailDocumentFilingPendingMarker.Serialize(since, prior, pending, created);
            if (result.Value is null)
            {
                logger.LogCritical(
                    "Email-document mirror: the email documents of communication {CommunicationId} are not all filed with it, and the "
                    + "retry marker was not written ({Outcome}); the marker it already holds, if any, stays.",
                    communicationId, result.Outcome);
                return false;
            }

            if (SameMarker(stored, EmailDocumentFilingPendingMarker.Parse(result.Value)))
            {
                pass.MarkerWritten = true;
                pass.MarkerLeft = stored;
                logger.LogInformation(
                    "Email-document mirror: the email documents of communication {CommunicationId} are still not all filed with it; "
                    + "its retry marker already says so (same prior, pending documents and time), so it was not rewritten.",
                    communicationId);
                return false;
            }

            if (version is null)
            {
                logger.LogCritical(
                    "Email-document mirror: communication {CommunicationId} carries no row version, so its retry marker was not "
                    + "written (a conditional write needs one).", communicationId);
                return false;
            }

            try
            {
                await WriteMarkerAtVersionAsync(appOnly, communicationId, version, result.Value).ConfigureAwait(false);
            }
            catch (System.Data.DBConcurrencyException ex)
            {
                if (attempt >= MaxMarkerSetAttempts)
                {
                    logger.LogCritical(ex,
                        "Email-document mirror: communication {CommunicationId} changed each time its retry marker was written "
                        + "({Attempts} attempts); the email documents still pending are not marked, and the re-file is answered "
                        + "unfinished.", communicationId, attempt);
                    return false;
                }

                // F-4: another writer changed C (it may have written a marker of its own): merge with what C holds now.
                EmailDocumentFilingPendingMarker.ParsedMarker current;
                IReadOnlyList<EntityReference> filingNow;
                try
                {
                    var row = await appOnly
                        .RetrieveAsync(CommunicationTable, communicationId, MarkerMergeColumns, CancellationToken.None)
                        .ConfigureAwait(false);
                    current = EmailDocumentFilingPendingMarker.Parse(row.GetAttributeValue<string>(PendingMarkerColumn));
                    filingNow = EmailDocumentFilingMap.FilingOf(row, RegardingFieldMap.All);
                    version = VersionOf(row);
                }
                catch (Exception readFault)
                {
                    logger.LogCritical(readFault,
                        "Email-document mirror: communication {CommunicationId} changed after this pass read its retry marker, and "
                        + "the marker could not be read again, so it was not written.", communicationId);
                    return false;
                }

                if (current.State == EmailDocumentFilingPendingMarker.MarkerState.Invalid)
                {
                    // Uac-r2 gate K-2: CRITICAL — the documents this pass left pending are named nowhere else.
                    logger.LogCritical(
                        "Email-document mirror: communication {CommunicationId} now carries a retry marker this mirror cannot read; it is "
                        + "not overwritten, the re-file is answered unfinished, and the documents this pass left pending are not "
                        + "marked: {PendingDocumentIds}.", communicationId, PendingIdsOf(pass.Pending));
                    return false;
                }

                // Uac-r2 gate K-1: another re-file of C landed (its own pass decided C's documents against the new filing, and may
                // have cleared the marker): this pass's pending ids, decided against the filing it targeted, are not revived.
                if (pass.TargetedFiling is not { } targeted || !SameRecords(targeted, filingNow))
                {
                    logger.LogWarning(
                        "Email-document mirror: communication {CommunicationId} was re-filed again before this pass could mark it; its "
                        + "pending documents are not merged into the marker, and the re-file is answered unfinished: "
                        + "{PendingDocumentIds}.", communicationId, PendingIdsOf(pass.Pending));
                    return false;
                }

                stored = current;
                if (current.State == EmailDocumentFilingPendingMarker.MarkerState.Valid)
                {
                    created = current.Created
                        .Where(e => !pass.Marker.Created.ContainsKey(e.Key) || kept.ContainsKey(e.Key))
                        .ToDictionary(e => e.Key, e => e.Value);
                    prior = prior.Concat(current.Prior).ToArray();
                    pending = current.Overflow || pending is null ? null : pending.Union(current.Pending).ToArray();
                    since = since < current.Since ? since : current.Since;
                }

                continue;
            }
            catch (Exception ex)
            {
                logger.LogCritical(ex, "Email-document mirror: the retry marker of communication {CommunicationId} could not be written.",
                    communicationId);
                return false;
            }

            pass.MarkerWritten = true;
            pass.MarkerLeft = EmailDocumentFilingPendingMarker.Parse(result.Value);
            if (result.Outcome == EmailDocumentFilingPendingMarker.SerializeOutcome.CappedOverflow)
            {
                logger.LogError(
                    "Email-document mirror: the pending email documents of communication {CommunicationId} could not be listed in the "
                    + "marker; it was written as overflow.", communicationId);

                // Known limit (the marker's length bound): an overflow marker carries no "unfiled at create" entry, so these are
                // lost and their documents are left for the backfill. C and the count only.
                if (created.Count > 0)
                {
                    logger.LogCritical(
                        "Email-document mirror: the overflow retry marker of communication {CommunicationId} cannot carry its "
                        + "unfiled-at-create entries; {LostEntries} entries were lost.", communicationId, created.Count);
                }
            }

            logger.LogWarning(
                "Email-document mirror: the email documents of communication {CommunicationId} are not all filed with it; marked "
                + "for the alignment pass.", communicationId);
            return false;
        }
    }

    /// <summary>
    /// Whether <paramref name="written"/> (a marker about to be set) says what <paramref name="stored"/> (the marker C holds)
    /// already says: both valid, the same time it was first set, the same prior records and the same pending documents (as sets;
    /// two overflow markers have none to compare).
    /// </summary>
    private static bool SameMarker(
        EmailDocumentFilingPendingMarker.ParsedMarker stored, EmailDocumentFilingPendingMarker.ParsedMarker written)
    {
        const EmailDocumentFilingPendingMarker.MarkerState valid = EmailDocumentFilingPendingMarker.MarkerState.Valid;
        return stored.State == valid && written.State == valid
            && stored.Since == written.Since
            && stored.Overflow == written.Overflow
            && stored.Prior.Select(r => PriorFiling.KeyOf(r.LogicalName, r.Id)).ToHashSet()
                .SetEquals(written.Prior.Select(r => PriorFiling.KeyOf(r.LogicalName, r.Id)))
            && stored.Pending.ToHashSet().SetEquals(written.Pending)
            && stored.Created.Count == written.Created.Count
            && stored.Created.All(e => written.Created.TryGetValue(e.Key, out var b) && b == e.Value);
    }

    /// <summary>Task 158 round 5 (item 4): whether every record of <paramref name="ownPrior"/> is already in
    /// <paramref name="stored"/>'s prior or in <paramref name="filing"/> (C's filing as the pass's write leaves it).</summary>
    private static bool AddsNoRecord(
        IReadOnlySet<(string Table, Guid Id)> ownPrior, EmailDocumentFilingPendingMarker.ParsedMarker stored,
        IReadOnlyList<EntityReference>? filing)
    {
        var recorded = stored.Prior.Concat(filing ?? []).Select(r => PriorFiling.KeyOf(r.LogicalName, r.Id)).ToHashSet();
        return ownPrior.All(recorded.Contains);
    }

    /// <summary>The columns the F-4 merge re-reads: the marker, the row version, and C's filing (gate K-1).</summary>
    private static readonly string[] MarkerMergeColumns =
        RegardingFieldMap.AllRegardingFields.Append(PendingMarkerColumn).Append(VersionNumberColumn).ToArray();

    private static string PendingIdsOf(IReadOnlyList<Guid>? pending) =>
        pending is null ? "(not known)" : string.Join(",", pending);

    /// <summary>One conditional write of C's marker (<see langword="null"/>: clear) at <paramref name="version"/>.</summary>
    private Task WriteMarkerAsync(Guid communicationId, string version, string? value) =>
        WriteMarkerAtVersionAsync(_appOnly, communicationId, version, value);

    /// <summary>
    /// Task 158 round 4a/4b (uac-r2 Q1 limits 2-3): removes C's "unfiled at create" entries named in <paramref name="drop"/>
    /// (<see langword="null"/>: every one; the parked retry) — the marker without them, or cleared when nothing else is left in
    /// it — conditional on C's row version. A conflict leaves them for the next run (Warning); never throws. Task 158 round 6
    /// (item 2): each entry removed whose document is not filed is reported (<see cref="ReportCreateEntriesConsumedUnfiled"/>,
    /// <paramref name="pass"/>'s listing where it has one, else <paramref name="reason"/>).
    /// </summary>
    private async Task ConsumeCreateEntriesAsync(
        Guid communicationId, IReadOnlyCollection<Guid>? drop, PassState? pass, string reason)
    {
        try
        {
            var row = await _appOnly
                .RetrieveAsync(CommunicationTable, communicationId, [PendingMarkerColumn, VersionNumberColumn], CancellationToken.None)
                .ConfigureAwait(false);
            var held = EmailDocumentFilingPendingMarker.Parse(row.GetAttributeValue<string>(PendingMarkerColumn));
            if (held.State != EmailDocumentFilingPendingMarker.MarkerState.Valid || VersionOf(row) is not { } version)
                return;

            var removed = held.Created.Keys.Where(id => drop is null || drop.Contains(id)).ToArray();
            if (removed.Length == 0)
                return;

            var remaining = held.Created.Where(e => !removed.Contains(e.Key)).ToDictionary(e => e.Key, e => e.Value);
            var clear = held.Pending.Count == 0 && held.Prior.Count == 0 && !held.Overflow && remaining.Count == 0;
            var value = clear
                ? null
                : EmailDocumentFilingPendingMarker.Serialize(held.Since, held.Prior, held.Overflow ? null : held.Pending, remaining).Value;
            if (!clear && value is null)
            {
                // Never a clear in place of a marker that could not be written again (it still names pending documents).
                _logger.LogWarning(
                    "Email-document mirror: the retry marker of communication {CommunicationId} could not be rewritten without its "
                    + "consumed entries; it is left as it is.", communicationId);
                return;
            }

            await WriteMarkerAsync(communicationId, version, value).ConfigureAwait(false);
            _logger.LogInformation(
                "Email-document mirror: unfiled-at-create entries of communication {CommunicationId} were consumed: {DocumentIds}.",
                communicationId, string.Join(",", removed));
            ReportCreateEntriesConsumedUnfiled(communicationId, removed, pass, reason);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Email-document mirror: the unfiled-at-create entries of communication {CommunicationId} were not consumed; the next "
                + "run tries again.", communicationId);
        }
    }

    /// <summary>Task 158 round 6 (item 2): why an "unfiled at create" entry left the marker with its document still filed to
    /// nothing (logged; never returned to a caller of an API).</summary>
    internal const string EntryVoid = "entry_void";

    internal const string EntryNotWritten = "not_written";
    internal const string EntryCommunicationNotConfirmed = "communication_not_confirmed";
    internal const string EntryNotMirrored = "not_mirrored";
    internal const string EntryNotFiled = "not_filed";

    /// <summary>
    /// Task 158 round 6 (item 2, uac-r2 Q1 limit 3): an "unfiled at create" entry consumed (or dropped as void) without its document
    /// being filed is never silent. One Error per such document, the same Error as the retry's refused branch ("left for the
    /// backfill"), ids and a reason code only. Skipped: a document this pass wrote, and one its listing showed filed to a record
    /// (by anyone) or already reported by the refused branch. The reason is the one <paramref name="pass"/>'s listing gave the
    /// document, else <paramref name="fallbackReason"/> (no listing: a parked or unmirrored C, or a document not listed).
    /// </summary>
    private void ReportCreateEntriesConsumedUnfiled(
        Guid communicationId, IEnumerable<Guid> consumed, PassState? pass, string fallbackReason)
    {
        foreach (var documentId in consumed.Distinct().OrderBy(id => id))
        {
            if (pass is not null
                && (pass.WrittenDocuments.Contains(documentId) || pass.CreateEntryDocumentsAccounted.Contains(documentId)))
            {
                continue;
            }

            var reason = pass is not null && pass.CreateEntryDocumentsLeftUnfiled.TryGetValue(documentId, out var why)
                ? why
                : fallbackReason;
            _logger.LogError(
                "Email-document mirror: document {DocumentId} of communication {CommunicationId}, created unfiled, was "
                + "not filed by the retry either ({ReasonCode}); its entry is consumed and it is left for the backfill.",
                documentId, communicationId, reason);
        }
    }

    /// <summary>
    /// One alignment's state: the marker and row version read at its start, the prior filing it used, the documents still
    /// pending at its last read (<see langword="null"/>: not known — a listing could not be read, or no pass ran), and the
    /// documents it left where they are (filed on their own; or not writable by the person).
    /// </summary>
    private sealed class PassState
    {
        internal bool MarkerRead { get; set; }

        internal EmailDocumentFilingPendingMarker.ParsedMarker Marker { get; set; } = EmailDocumentFilingPendingMarker.ParsedMarker.Absent;

        internal EmailDocumentFilingPendingMarker.MarkerState MarkerState => Marker.State;

        internal string? Version { get; set; }

        internal PriorFiling? Prior { get; set; }

        internal IReadOnlyList<Guid>? Pending { get; set; }

        /// <summary>Uac-r2 gate K-1: C's filing as this alignment's last attempt read it (the filing its pending ids were decided
        /// against); <see langword="null"/>: no attempt read C.</summary>
        internal IReadOnlyList<EntityReference>? TargetedFiling { get; set; }

        /// <summary>Uac-r2 gate K-a: every record this alignment wrote a document to (unioned into the marker's prior).</summary>
        internal List<EntityReference> WrittenRecords { get; } = new();

        /// <summary>The marker is neither written nor cleared by this pass (an app-only pass over an overflow or invalid marker,
        /// a person pass over an invalid one, or nothing to mirror).</summary>
        internal bool LeaveMarker { get; set; }

        /// <summary>Task 158 fix round 3: C has nothing to mirror now (unconfirmed, or no email). The alignment is finished for its
        /// writer and the marker, whatever it holds, is parked: not written, kept for a later confirm.</summary>
        internal bool Parked { get; set; }

        internal HashSet<Guid> FiledOnTheirOwn { get; } = new();

        internal HashSet<Guid> NotWritable { get; } = new();

        /// <summary>Uac-r2 gate F-2/F-3: documents that follow C that a pass with no person may not move.</summary>
        internal HashSet<Guid> NotMovedWithoutPerson { get; } = new();

        /// <summary>Owner ruling 2026-12-06: documents linked to C that are no email document of it
        /// (<see cref="EmailDocumentClass.LinkedOnly"/>): never written, never pending.</summary>
        internal HashSet<Guid> HandLinked { get; } = new();

        /// <summary>Task 158 round 4b (uac-r2 Q1 limits 1-3): this pass is the marked retry, which honours the marker's "unfiled at
        /// create" entries and consumes every one it read, filed or not.</summary>
        internal bool HonoursCreateEntries { get; set; }

        /// <summary>Task 158 round 5 (item 4): C's filing as the write this alignment follows leaves it (the session's gate G-1
        /// filing; for the retry, C's filing as read, since it writes none); <see langword="null"/>: not known.</summary>
        internal IReadOnlyList<EntityReference>? FilingOfThisWrite { get; set; }

        /// <summary>Task 158 round 5d (item 5): <see cref="SetMarkerAsync(IGenericEntityService, ILogger, Guid, PassState)"/> left C's
        /// marker holding this pass's set — it wrote it, or C already held that marker (or one that covers it).</summary>
        internal bool MarkerWritten { get; set; }

        /// <summary>Task 158 round 5e (item 3): the marker C holds when <see cref="MarkerWritten"/> was set (as written, or as C
        /// already held it); <see langword="null"/> when it was not. An overflow marker names no document.</summary>
        internal EmailDocumentFilingPendingMarker.ParsedMarker? MarkerLeft { get; set; }

        /// <summary>Task 158 round 4b: C's binding (<see cref="CreateFiling.BindingOf"/>) as this pass's last attempt read C;
        /// <see langword="null"/>: no attempt read it.</summary>
        internal string? Binding { get; set; }

        /// <summary>Task 158 round 6 (item 2): every document this alignment wrote (any attempt).</summary>
        internal HashSet<Guid> WrittenDocuments { get; } = new();

        /// <summary>Task 158 round 6 (item 2): of the documents the "unfiled at create" entries this pass read name, as its last
        /// listing showed them, those filed to a record (by anyone) or already reported by the retry's refused branch.</summary>
        internal HashSet<Guid> CreateEntryDocumentsAccounted { get; } = new();

        /// <summary>Task 158 round 6 (item 2): the others, still filed to nothing at that listing, each with why.</summary>
        internal Dictionary<Guid, string> CreateEntryDocumentsLeftUnfiled { get; } = new();

        /// <summary>
        /// Task 158 round 4b (Q1 limits 1-3): the "unfiled at create" entries this pass read that stay in the marker. The retry keeps
        /// none (one shot). Any other pass keeps each entry still bound to C as it read C, and drops only the void ones (limit 2);
        /// with C unread it cannot tell, so it keeps them all.
        /// </summary>
        internal IReadOnlyDictionary<Guid, string> KeptCreateEntries =>
            HonoursCreateEntries ? EmailDocumentFilingPendingMarker.EmptyCreated
            : Binding is null ? Marker.Created
            : Marker.Created.Where(e => string.Equals(e.Value, Binding, StringComparison.Ordinal)).ToDictionary(e => e.Key, e => e.Value);

        /// <summary>The entries this pass read that leave the marker (the complement of <see cref="KeptCreateEntries"/>).</summary>
        internal IReadOnlyCollection<Guid> DroppedCreateEntries
        {
            get
            {
                var kept = KeptCreateEntries;
                return Marker.Created.Keys.Where(id => !kept.ContainsKey(id)).ToArray();
            }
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
    /// one of its own ownership-parent lookups is written; only then does the alignment run. Task 158: a plain writer of C's
    /// filing runs it through <see cref="AroundPlainWriteAsync"/>, which sets the same two flags around its own write. Only
    /// those two run a session (<c>EmailDocumentFilingMirrorSessionGuardTests</c>).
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

        /// <summary>Set by the resolver once C's change that moves one of its own ownership-parent lookups is written (task 158:
        /// and by <see cref="AroundPlainWriteAsync"/> once a plain writer's change of C's filing is written).</summary>
        public bool ParentMoveWritten { get; internal set; }

        /// <summary>
        /// Task 158 round 4a (uac-r2 Q1 option A): set by <see cref="RetryMarkedAsync"/> only. A document the marker names as
        /// "unfiled at create" (<see cref="CreateFiling"/>), with its entry still bound to C's filing as read now, still filed to
        /// nothing and still an email document of C, follows C on this pass (<see cref="AlignPassesAsync"/>).
        /// </summary>
        internal bool HonourCreateEntries { get; set; }

        /// <summary>
        /// Review F2: set by the resolver just BEFORE C's change that moves one of its own ownership-parent lookups is sent. A write
        /// that commits and then throws (a lost response) leaves <see cref="ParentMoveWritten"/> unset; the resolver aligns on
        /// this one then too (<see cref="AlignAsync"/> re-reads C and, with the write unconfirmed, aligns only when C's filing
        /// differs from the one read before it — K1). Cleared by the resolver when the caller's own change was refused (nothing
        /// of C moved, so nothing follows it).
        /// </summary>
        public bool ParentMoveAttempted { get; internal set; }

        /// <summary>
        /// Uac-r2 gate F1: the email documents of C the last <see cref="AlignAsync"/> left where they are because they are filed on
        /// their own (a record C was not filed to before the move): never written, never pending. Logged at Information.
        /// </summary>
        public IReadOnlyList<Guid> DocumentsFiledOnTheirOwn { get; private set; } = [];

        /// <summary>
        /// Uac-r2 gate F1 rule D (option b): the email documents that follow C but that the person re-filing C may not write: left
        /// where they are, never pending. Logged at Information.
        /// </summary>
        public IReadOnlyList<Guid> DocumentsNotWritable { get; private set; } = [];

        /// <summary>
        /// Uac-r2 gate F-2/F-3: the email documents that follow C but that a re-file with no person left where they are — neither
        /// filed to exactly C's records before the write nor listed in its marker (<see cref="NoPersonScope"/>): never written,
        /// never pending.
        /// Logged at Information.
        /// </summary>
        public IReadOnlyList<Guid> DocumentsNotMovedWithoutPerson { get; private set; } = [];

        /// <summary>
        /// Owner ruling 2026-12-06 ("Narrow the mirror"; uac-r2 gate check 1): the documents linked to C that are no email document
        /// of it (<see cref="EmailDocumentClass.LinkedOnly"/>: hand-linked) the last <see cref="AlignAsync"/> left alone — no write of
        /// any kind, never pending. Logged at Information.
        /// </summary>
        public IReadOnlyList<Guid> DocumentsHandLinked { get; private set; } = [];

        /// <summary>C's regarding records as read BEFORE the write (rule A); <see langword="null"/> until
        /// <see cref="RefuseBeforeWriteAsync"/> runs.</summary>
        private IReadOnlyList<EntityReference>? _lookupsBefore;

        /// <summary><see cref="TargetsOf"/> of C as read BEFORE the write (<see langword="null"/>: Suggested).</summary>
        private IReadOnlyDictionary<string, EntityReference?>? _targetsBefore;

        /// <summary>C's filing as this write leaves it (gate G-1); <see langword="null"/> until
        /// <see cref="RefuseBeforeWriteAsync"/> runs.</summary>
        private IReadOnlyList<EntityReference>? _filingOfThisWrite;

        /// <summary>
        /// Review M5, asked by the resolver as its last step before C's change is written: the caller's Read and AppendTo on every
        /// record C's email documents would be filed to (C's filing after the change), when a document that follows C (uac-r2 gate
        /// F1) would change. A "no" refuses with <see cref="RecordOwnerResolution.MirrorTargetUnavailable"/>; a check that cannot
        /// be made refuses too (fail closed). <see langword="null"/>: allowed, or nothing to check — no caller (an app-context
        /// writer writes only C's stored filing, a known limit), not an email, or an invoice-submission email. For every pass,
        /// a person's or an app-only one, it first keeps C's filing as read here: the prior filing (rule A) a document must be
        /// filed within to follow C.
        /// </summary>
        public async Task<RecordOwnerResolution?> RefuseBeforeWriteAsync(Entity current, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(current);

            // Uac-r2 gate F1 rule A: C's lookups (both families) and its effective targets as read BEFORE the write, whatever its
            // status, for a person and an app-only pass alike. Never C's filing after the write.
            _lookupsBefore = EmailDocumentFilingMap.FilingOf(current, RegardingFieldMap.All);
            _targetsBefore = TargetsOf(current);

            // Uac-r2 gate G-1: C's filing as THIS write leaves it — a pass with no person vouches only while C is still filed so.
            _filingOfThisWrite = EmailDocumentFilingMap.FilingOf(RowAfterChange(current, _request), RegardingFieldMap.All);

            if (_request.SecureExitCaller is not { } caller || !IsEmail(current))
                return null;

            // Review R1-5: THE rule (TargetsOf) on the row as the change leaves it. A Suggested filing writes no document
            // (owner Q1), so no right is asked for it. Task 158 (uac-r2 condition d): a request that carries the status its change
            // writes (RecordReparent.AssociationStatusSet — a person's confirm) is judged with it, so the question is asked here,
            // before the write. A request that carries none (the re-file writers through ReparentAsync) keeps the row's status as
            // read; AlignAsync asks the same question of C as re-read if the change confirmed it (CheckSkippedAsSuggested).
            if (TargetsOf(RowAfterChange(current, _request)) is not { } targets)
            {
                _checkSkippedAsSuggested = true;
                return null;
            }

            IReadOnlyList<Entity> listed;
            try
            {
                listed = await _mirror.ReadEmailDocumentsAsync(_request.RecordId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _mirror._logger.LogWarning(ex,
                    "Email-document mirror: the email documents of communication {CommunicationId} could not be read before its "
                    + "re-file; refused.", _request.RecordId);
                return RecordOwnerResolution.Refused(RecordOwnerRefusal.ParentUndetermined, TargetUncheckedReason);
            }

            // Only a document that follows C moves (rule B): one filed on its own asks no right, because nothing is written to it.
            // The same goes for a hand-linked one (owner ruling 2026-12-06): no right is asked for a document nothing is written to.
            var documents = Narrow(listed, _request.RecordId).Movable;
            var prior = PriorFiling.Of(_targetsBefore is null, _lookupsBefore, PriorOfMarker(
                EmailDocumentFilingPendingMarker.Parse(current.GetAttributeValue<string>(PendingMarkerColumn))));
            if (listed.Any(IsSubmissionDocument) || !documents.Any(d => !Aligned(d, targets) && Follows(d, prior)))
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
        /// write failed (C as re-read then; review R1-1). Only the email documents that follow C (uac-r2 gate F1) move; see the
        /// class remarks. Never throws. <see langword="false"/>: unfinished — C carries the marker (or its marker could not be
        /// read) and the writer answers <c>refile_unfinished</c>.
        /// </summary>
        public async Task<bool> AlignAsync()
        {
            var communicationId = _request.RecordId;
            var changed = new Dictionary<Guid, Entity>();
            // Task 158 round 5 (item 4): the retry is the retry from its first step, so a fault before its passes run is settled
            // as the retry's (never as an ordinary pass's). And C's filing as this write leaves it, for SetMarkerAsync's
            // "adds nothing" test.
            var pass = new PassState { HonoursCreateEntries = HonourCreateEntries, FilingOfThisWrite = _filingOfThisWrite };
            bool? aligned;
            try
            {
                // Review R1-K3: C's own stored Access Permission first, from the filing it holds now, so each document's value
                // (refreshed as it moves; it reads C's) is never left above C's after a move from a Restricted record to a
                // Standard one. Never throws. Marker condition 3: it is refreshed before the marker is set — and before the
                // marker and C's row version are read, so the marker's conditional write is not refused by this refresh.
                await _mirror._restamper.RefreshInheritedAccessPermissionAsync(
                    CommunicationTable, communicationId, CancellationToken.None).ConfigureAwait(false);

                await _mirror.ReadMarkerAsync(communicationId, pass).ConfigureAwait(false);
                aligned = await RunAsync(communicationId, pass, changed).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _mirror._logger.LogError(ex,
                    "Email-document mirror: the email documents of communication {CommunicationId} could not be read or re-filed.",
                    communicationId);
                pass.Pending = null;
                aligned = false;
            }

            IndexRefreshesPending = await _mirror.RefreshIndexesAsync(changed.Values).ConfigureAwait(false);
            if (aligned is null)
                return true;

            ReportLeftAlone(communicationId, pass);
            return await _mirror.SettleMarkerAsync(communicationId, pass, aligned.Value).ConfigureAwait(false);
        }

        /// <summary>
        /// The alignment's decisions (uac-r2 gate F1 rules E and G). <see langword="null"/>: nothing to do — C's filing is the one
        /// read before the write and either the write was not confirmed (it threw: it did not land, or moved nothing) or C carries
        /// no marker; no document is read and the marker is untouched. Otherwise whether every document that may move is aligned.
        /// </summary>
        private async Task<bool?> RunAsync(Guid communicationId, PassState pass, Dictionary<Guid, Entity> changed)
        {
            if (_lookupsBefore is null)
            {
                // The resolver asks RefuseBeforeWriteAsync before every write that runs the alignment; without C's prior filing
                // no document can be shown to follow C, so none moves.
                _mirror._logger.LogWarning(
                    "Email-document mirror: communication {CommunicationId}'s filing before its re-file is not known; no email document "
                    + "is moved.", communicationId);
                return null;
            }

            // Rule A: the prior filing, known before anything else is read (a marker set after a later read fault names it too).
            pass.Prior = PriorFiling.Of(_targetsBefore is null, _lookupsBefore, pass.MarkerRead ? PriorOfMarker(pass.Marker) : []);

            // K1 (rule G): C re-read after the write; it is aligned only when its filing changed (its lookups, or its effective
            // targets — a Suggested filing confirmed), or when it carries a marker the write itself confirmed it may act on.
            var communication = await _mirror._appOnly
                .RetrieveAsync(CommunicationTable, communicationId, CommunicationColumns, CancellationToken.None)
                .ConfigureAwait(false);
            var filingChanged =
                !SameRecords(_lookupsBefore, EmailDocumentFilingMap.FilingOf(communication, RegardingFieldMap.All))
                || !SameTargets(_targetsBefore, TargetsOf(communication));
            if (!filingChanged
                && (!ParentMoveWritten
                    || (pass.MarkerRead && pass.MarkerState == EmailDocumentFilingPendingMarker.MarkerState.Absent)))
            {
                return null;
            }

            var person = _request.SecureExitCaller;
            if (!await CallerMayFileAfterSuggestedAsync(communicationId).ConfigureAwait(false))
            {
                pass.Pending = null; // the documents were not read: the set is unknown (a first set is the capped overflow marker)
                return false;
            }

            NoPersonScope? scope = null;
            if (person is null)
            {
                // Rule E (F-2/F-3): a pass with no person moves only what was filed to exactly C's records before the write and
                // what the marker lists, and nothing when the list is unknown.
                if (!pass.MarkerRead || pass.MarkerState == EmailDocumentFilingPendingMarker.MarkerState.Invalid || pass.Marker.Overflow)
                {
                    _mirror._logger.LogError(
                        "Email-document mirror: communication {CommunicationId} carries a retry marker that lists no documents ({State}); "
                        + "a pass with no person moves none of its email documents and leaves the marker as it is.",
                        communicationId, !pass.MarkerRead ? "unreadable" : pass.Marker.Overflow ? "overflow" : "invalid");
                    pass.LeaveMarker = true;
                    return false;
                }

                // Task 158 round 5 (item 9, uac-r2): a retry over a marker that holds ONLY "unfiled at create" entries (no prior and
                // no pending of a re-file) moves only the documents those entries name. Nothing else is vouched: C's other
                // documents, filed to exactly C's records in another shape, wait for the owner-gated backfill (condition n).
                var entriesOnly = HonourCreateEntries && HoldsOnlyCreateEntries(pass.Marker);
                scope = new NoPersonScope(
                    entriesOnly ? null : _targetsBefore,
                    pass.MarkerState == EmailDocumentFilingPendingMarker.MarkerState.Valid ? pass.Marker.Pending : [],
                    _filingOfThisWrite);
            }
            else if (pass.MarkerRead && pass.MarkerState == EmailDocumentFilingPendingMarker.MarkerState.Invalid)
            {
                // Its prior filing is unknown, so only what follows C's filing as read before the write moves; the marker stays.
                _mirror._logger.LogError(
                    "Email-document mirror: communication {CommunicationId} carries a retry marker this mirror cannot read; it is left "
                    + "as it is.", communicationId);
                pass.LeaveMarker = true;
            }

            return await _mirror.AlignPassesAsync(communicationId, pass.Prior, scope, person, changed, pass, _request, HonourCreateEntries)
                .ConfigureAwait(false);
        }

        /// <summary>Rule C: the documents left where they are, reported (ids) and logged at Information (count and ids).</summary>
        private void ReportLeftAlone(Guid communicationId, PassState pass)
        {
            DocumentsFiledOnTheirOwn = pass.FiledOnTheirOwn.OrderBy(id => id).ToArray();
            DocumentsNotWritable = pass.NotWritable.OrderBy(id => id).ToArray();
            DocumentsNotMovedWithoutPerson = pass.NotMovedWithoutPerson.OrderBy(id => id).ToArray();
            DocumentsHandLinked = pass.HandLinked.OrderBy(id => id).ToArray();
            if (DocumentsHandLinked.Count > 0)
            {
                _mirror._logger.LogInformation(
                    "Email-document mirror: {Count} document(s) linked to communication {CommunicationId} are hand-linked (no email "
                    + "archive, no archive parent, and no email source type) and were left alone: {DocumentIds}.",
                    DocumentsHandLinked.Count, communicationId, string.Join(",", DocumentsHandLinked));
            }

            if (DocumentsFiledOnTheirOwn.Count > 0)
            {
                _mirror._logger.LogInformation(
                    "Email-document mirror: {Count} email document(s) of communication {CommunicationId} are filed on their own and were "
                    + "left where they are: {DocumentIds}.",
                    DocumentsFiledOnTheirOwn.Count, communicationId, string.Join(",", DocumentsFiledOnTheirOwn));
            }

            if (DocumentsNotWritable.Count > 0)
            {
                _mirror._logger.LogInformation(
                    "Email-document mirror: {Count} email document(s) of communication {CommunicationId} may not be written by the person "
                    + "re-filing it and were left where they are: {DocumentIds}.",
                    DocumentsNotWritable.Count, communicationId, string.Join(",", DocumentsNotWritable));
            }

            if (DocumentsNotMovedWithoutPerson.Count > 0)
            {
                _mirror._logger.LogInformation(
                    "Email-document mirror: {Count} email document(s) of communication {CommunicationId} follow it but were not filed to "
                    + "exactly its records before this re-file with no person, nor in its retry marker, and were left where they are: {DocumentIds}.",
                    DocumentsNotMovedWithoutPerson.Count, communicationId, string.Join(",", DocumentsNotMovedWithoutPerson));
            }
        }

        private static bool SameTargets(
            IReadOnlyDictionary<string, EntityReference?>? before, IReadOnlyDictionary<string, EntityReference?>? after)
        {
            if (before is null || after is null)
                return before is null && after is null;

            return EmailDocumentFilingMap.OwnedColumns.All(column =>
                ((before.TryGetValue(column, out var b) ? b?.Id : null) ?? Guid.Empty)
                == ((after.TryGetValue(column, out var a) ? a?.Id : null) ?? Guid.Empty));
        }

        /// <summary>
        /// C as the change leaves it, for <see cref="TargetsOf"/>: its regarding lookups as read, with the change's regarding
        /// columns (ParentChanges and RegardingLinksSet, any key spelling) laid over them, and its association status and
        /// regarding pair as read, each with the change's own laid over it. Task 158 part 3d: the pair's id picks the governing
        /// record, so a switch of the primary is judged (M5) against the NEW governing record, the one AlignAsync moves the
        /// documents to.
        /// </summary>
        private static Entity RowAfterChange(Entity current, RecordReparent request)
        {
            var after = new Entity(current.LogicalName, current.Id);
            foreach (var column in RegardingFieldMap.AllRegardingFields)
            {
                if (current.GetAttributeValue<EntityReference>(column) is { } held)
                    after[column] = held;
            }

            // Task 158 (uac-r2 condition d): the status the change writes, when it writes one; else the row's as read.
            if (request.AssociationStatusSet is { } statusSet)
                after[AssociationStatusColumn] = new OptionSetValue(statusSet);
            else if (request.AssociationStatusCleared)
                after.Attributes.Remove(AssociationStatusColumn); // Task 158 fix round 1: cleared, so unconfirmed
            else if (current.GetAttributeValue<OptionSetValue>(AssociationStatusColumn) is { } status)
                after[AssociationStatusColumn] = status;
            if (request.RegardingPairWritten.SetsId)
            {
                if (!string.IsNullOrWhiteSpace(request.RegardingPairWritten.IdText))
                    after[RegardingRecordIdColumn] = request.RegardingPairWritten.IdText;
            }
            else if (current.GetAttributeValue<string>(RegardingRecordIdColumn) is { } pair)
            {
                after[RegardingRecordIdColumn] = pair;
            }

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
