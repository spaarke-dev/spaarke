using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// FR-C4 (email-communication-intelligence-r2, task 025): the capture-vs-upload cross-path bridge. A mailbox-captured
/// email becomes a <c>sprk_communication</c>; a user "Save to Spaarke" of the SAME email's <c>.eml</c> archive lands as
/// a <c>sprk_document</c>. Keyed on the shared internet-message-id (the canonical identity task 021 establishes), the
/// two representations are LINKED — not duplicated — so the reconciliation/review surface (Pillar E) resolves them to
/// ONE email.
/// </summary>
/// <remarks>
/// <para>The link is a single-valued lookup ON THE DOCUMENT (<see cref="LinkedCommunicationAttribute"/>): the document
/// is the dependent representation; the communication stays the canonical reconciliation unit (ADR-045 — extend, not
/// fork; NOT a new <c>sprk_reconciliation</c> entity). N:1 (a document points at its one communication); Pillar E finds
/// a communication's archive via the reverse relationship. This is the message↔document bridge — distinct from task 021
/// (message↔message dedup) and task 024 (file↔file content dedup).</para>
/// <para>Direction-agnostic: BOTH arrival orders converge on the same write (set <see cref="LinkedCommunicationAttribute"/>
/// on the document). Capture-then-upload links from the office side (<c>OfficeDocumentPersistence</c> writes the lookup
/// in the document create itself, task 130); upload-then-capture links from the capture side (<c>IncomingCommunicationProcessor</c>, the archive
/// document already exists — found via <see cref="FindAndLinkArchiveDocumentsAsync"/>).</para>
/// <para>Idempotent: the link is only written when the document is linked to no communication yet (one linked to another
/// communication is left as it is and logged, uac-r2 review 2026-12-15; a
/// single-valued lookup cannot duplicate; re-processing / SB redelivery is a no-op). Best-effort / non-fatal (NFR-04):
/// every failure logs and degrades — the link is written via the generic seam (NOT the atomic document build), so
/// capture/upload NEVER fails on the write (contract-first, non-fatal — mirrors task 022 <see cref="DeliveryContextMerge"/>).
/// The link reuses the existing <c>sprk_relatedcommunication</c> lookup (see <see cref="LinkedCommunicationAttribute"/>);
/// no gated column is introduced by FR-C4.</para>
/// </remarks>
public static class CrossPathLink
{
    private const string DocumentLogicalName = "sprk_document";
    private const string CommunicationLogicalName = "sprk_communication";

    /// <summary>
    /// The document → communication cross-path lookup (FR-C4). REUSES the pre-existing
    /// <c>sprk_relatedcommunication</c> lookup on <c>sprk_document</c> (target <c>sprk_communication</c>, N:1) —
    /// the sibling of <c>sprk_relatedmatter</c>/<c>sprk_relatedproject</c> ("the confirmed related record this
    /// document points at"), which is exactly the FR-C4 semantic. No new column is created (§11 — reuse over a
    /// redundant parallel <c>sprk_linkedcommunication</c>; the 029 POML's "no lookup targets sprk_communication"
    /// claim was wrong). The const NAME is feature-scoped (the FR-C4 LINK); the STORAGE is the existing field.
    /// </summary>
    public const string LinkedCommunicationAttribute = "sprk_relatedcommunication";

    /// <summary>Email Message-ID header (RFC 5322) stored on the archive document — the shared join key.</summary>
    public const string EmailMessageIdAttribute = "sprk_emailmessageid";

    /// <summary>Marks the main <c>.eml</c> archive document (not an attachment child).</summary>
    public const string IsEmailArchiveAttribute = "sprk_isemailarchive";

    private const string DocumentIdAttribute = "sprk_documentid";

    // LinkDocumentToCommunicationAsync (the office side's post-create link) was removed by spaarkeai-word-add-in-r1
    // task 130 (#2126): the Office save now writes sprk_relatedcommunication IN the document create
    // (OfficeDocumentPersistence), so a failed best-effort second write can no longer leave the document unlinked.

    /// <summary>
    /// Capture-side entry (upload-then-capture): finds any pre-existing email-archive <c>sprk_document</c> whose
    /// <see cref="EmailMessageIdAttribute"/> matches <paramref name="internetMessageId"/> and links each to
    /// <paramref name="communicationId"/>. A no-op when no archive document was uploaded before capture (the common
    /// capture-then-upload order is handled from the office side instead). Best-effort / non-fatal (NFR-04): a query
    /// failure logs and returns <c>0</c>. Returns the number of documents newly linked; each one's id is added to
    /// <paramref name="linkedArchiveIds"/> when given (task 155d: the inbound processor hands them over again after step 4.5).
    /// </summary>
    public static async Task<int> FindAndLinkArchiveDocumentsAsync(
        IGenericEntityService dataverse,
        string? internetMessageId,
        Guid communicationId,
        ILogger logger,
        CancellationToken ct,
        EmailDocumentFilingMirror? filingMirror = null,
        ICollection<Guid>? linkedArchiveIds = null)
    {
        if (string.IsNullOrWhiteSpace(internetMessageId) || communicationId == Guid.Empty)
            return 0;

        EntityCollection matches;
        try
        {
            var query = new QueryExpression(DocumentLogicalName)
            {
                ColumnSet = new ColumnSet(DocumentIdAttribute, LinkedCommunicationAttribute),
                TopCount = 20
            };
            query.Criteria.AddCondition(EmailMessageIdAttribute, ConditionOperator.Equal, internetMessageId);
            query.Criteria.AddCondition(IsEmailArchiveAttribute, ConditionOperator.Equal, true);

            matches = await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Task 155e: a fault is non-fatal; the caller's cancellation propagates.
            logger.LogWarning(ex,
                "FR-C4 archive-document lookup failed (non-fatal) for message {MessageId}.", internetMessageId);
            return 0;
        }

        if (matches?.Entities is not { Count: > 0 } rows)
            return 0;

        var linked = 0;
        foreach (var row in rows)
        {
            // Idempotent guard inline (avoids a redundant re-read in LinkDocument…): skip if already linked here.
            var current = row.GetAttributeValue<EntityReference>(LinkedCommunicationAttribute);
            if (current is not null && current.Id == communicationId)
                continue;

            // Uac-r2 review (2026-12-15): only an archive linked to NO communication yet is linked, as the sweep links only those
            // (EmailArchiveCommunicationLinkSweepJob). An archive already linked to another communication keeps its link: the
            // message key matched here is no proof the two are the same email, and re-linking it (app-only) would hand it and its
            // children to the other communication's filing.
            if (current is not null && current.Id != Guid.Empty)
            {
                logger.LogWarning(
                    "FR-C4: archive document {DocumentId} matches the message key of communication {CommunicationId} but is already " +
                    "linked to communication {LinkedCommunicationId}; its link is left as it is.",
                    row.Id, communicationId, current.Id);
                continue;
            }

            try
            {
                await dataverse.UpdateAsync(
                        DocumentLogicalName,
                        row.Id,
                        new Dictionary<string, object>
                        {
                            [LinkedCommunicationAttribute] =
                                new EntityReference(CommunicationLogicalName, communicationId)
                        },
                        ct)
                    .ConfigureAwait(false);
                linked++;
                linkedArchiveIds?.Add(row.Id);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // Task 155e: a fault is non-fatal; the caller's cancellation propagates.
                logger.LogWarning(ex,
                    "FR-C4 cross-path link failed (non-fatal) for archive document {DocumentId} → communication {CommunicationId}.",
                    row.Id, communicationId);
                continue;
            }

            // Task 155d: the linked archive and its own children go to task 158's filing machinery. Never fails the link. Task 155e
            // F6: a fault is a Warning; cancellation propagates.
            FilingHandover handover;
            try
            {
                handover = await HandOverToCommunicationFilingAsync(dataverse, filingMirror, communicationId, row.Id, logger, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(
                    "FR-C4: archive document {DocumentId} was not handed to the filing of communication {CommunicationId} "
                    + "({ExceptionType}); the link stands.", row.Id, communicationId, ex.GetType().Name);
                continue;
            }

            logger.LogInformation(
                "FR-C4: archive document {DocumentId} linked to communication {CommunicationId}; children stamped={ChildrenStamped}, "
                + "filing entries={FilingEntries}, faults={Faults}.",
                row.Id, communicationId, handover.ChildrenStamped, handover.Describe(), handover.Faults);
        }

        return linked;
    }

    /// <summary>
    /// Task 155d (coordinator decision b): the inbound processor's second look. The capture-side link runs before step 4.5, so a
    /// capture that keeps its creator is linked while C has no status and the first hand-over is answered "not resolved". Once
    /// step 4.5 has filed C, the processor hands the archives that link step linked (<paramref name="linkedArchiveIds"/>, carried
    /// from <see cref="FindAndLinkArchiveDocumentsAsync"/>; no new query for them) over again through
    /// <see cref="HandOverToCommunicationFilingAsync"/>, whose helper outcomes decide: a Resolved C gets the entries, any other
    /// status writes nothing. Idempotent: an entry is keyed by its document in C's marker, so a second hand-over of a document
    /// already entered re-writes that one entry (bound to C's filing as read then), never a second; the child stamp is conditional,
    /// so a second stamp writes nothing. Never throws (cancellation aside) and never fails the inbound processing: a fault is a
    /// Warning with the ids.
    /// </summary>
    /// <remarks>Component Justification (CLAUDE.md §11): (1) Existing — <see cref="HandOverToCommunicationFilingAsync"/>, which it
    /// only calls per archive. (2) Extension — the link step itself cannot look again after step 4.5, as it runs before it, and
    /// moving it is a reorder of a 158-routed path. (3) Cost of doing nothing — an archive saved before its capture, linked to a
    /// capture that keeps its creator, stays filed to nothing after step 4.5 confirms C, as 158's no-person pass at 4.5 does not
    /// vouch for it (C was filed to nothing before).</remarks>
    internal static async Task<FilingHandover> HandOverLinkedArchivesAsync(
        IGenericEntityService dataverse, EmailDocumentFilingMirror? mirror, Guid communicationId,
        IReadOnlyCollection<Guid> linkedArchiveIds, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(linkedArchiveIds);
        var total = new FilingHandover();
        foreach (var archiveId in linkedArchiveIds)
        {
            try
            {
                total.Add(await HandOverToCommunicationFilingAsync(dataverse, mirror, communicationId, archiveId, logger, ct)
                    .ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                total.Faults++;
                logger.LogWarning(
                    "FR-C4: archive document {DocumentId} was not handed to the filing of communication {CommunicationId} again after "
                    + "its filing step ({ExceptionType}); the link stands.", archiveId, communicationId, ex.GetType().Name);
            }
        }

        logger.LogInformation(
            "FR-C4: {Archives} archive document(s) linked to communication {CommunicationId} handed over again after its filing step; "
            + "children stamped={ChildrenStamped}, filing entries={FilingEntries}, faults={Faults}.",
            linkedArchiveIds.Count, communicationId, total.ChildrenStamped, total.Describe(), total.Faults);
        return total;
    }

    /// <summary>The most children of one archive handed to the filing retry; more are left to the backfill (logged).</summary>
    internal const int MaxChildrenHandedOver = 200;

    private const string ParentDocumentAttribute = "sprk_parentdocument";

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 155d (#3879; coordinator decision A1): after a linker (<see cref="FindAndLinkArchiveDocumentsAsync"/>,
    /// <c>EmailArchiveCommunicationLinkSweepJob</c>'s Apply) linked <paramref name="archiveId"/> to <paramref name="communicationId"/>, the
    /// archive and its own children are handed to task 158's machinery, which alone writes their filing:
    /// <list type="number">
    /// <item>the mirror's child stamp (<see cref="EmailDocumentFilingMirror.StampArchiveChildrenAsync"/>, apply): it writes ONLY
    /// <c>sprk_relatedcommunication</c> = C, the column the linkers write, on every parent-only child of an archive of C (R9, uac-r2
    /// condition 4). Stated behaviour: when C has other archives, their parent-only children are stamped too. It runs whatever the
    /// write switch, as the link itself does;</item>
    /// <item>for the archive and each of its own children, the create helper's "unfiled at create" entry
    /// (<see cref="EmailDocumentFilingMirror.CreateFiling.AddCreateEntryAsync"/>), whose own outcome decides: only a Resolved email
    /// C with a pair, and a document filed to nothing that the classifier calls a follower, gets one. The */2 alignment job's
    /// retry files those documents with C's filing while <c>EmailDocumentFilingAlignment:WritesEnabled</c> is true.</item>
    /// </list>
    /// Never throws (cancellation aside) and never fails the link: a fault is a Warning with the ids. No mirror composed: a
    /// Warning, nothing handed over.
    /// </summary>
    /// <remarks>Component Justification (CLAUDE.md §11): (1) Existing — the mirror's child stamp and the create helper's entry
    /// writer, task 158's own; the linkers wrote only the link. (2) Extension — this only calls those two, so there is one writer
    /// of the filing lookups (the retry's) and no second decision. (3) Cost of doing nothing — an archive saved before its
    /// communication existed, and its attachments, stay filed to nothing after they are linked to a Resolved email, so the record's
    /// grids never show them (owner rule 2026-11-27: an email and its documents are always filed alike).</remarks>
    internal static async Task<FilingHandover> HandOverToCommunicationFilingAsync(
        IGenericEntityService dataverse, EmailDocumentFilingMirror? mirror, Guid communicationId, Guid archiveId, ILogger logger,
        CancellationToken ct)
    {
        var handover = new FilingHandover();
        if (mirror is null)
        {
            logger.LogWarning(
                "FR-C4: no email-document filing mirror is composed here, so archive document {DocumentId} linked to communication "
                + "{CommunicationId} is not handed to its filing; the link stands.", archiveId, communicationId);
            handover.Faults++;
            return handover;
        }

        try
        {
            handover.ChildrenStamped = (await mirror.StampArchiveChildrenAsync(communicationId, apply: true, ct).ConfigureAwait(false))
                .Stamped;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            handover.Faults++;
            logger.LogWarning(
                "FR-C4: the children of the archives of communication {CommunicationId} were not linked to it after archive document "
                + "{DocumentId} was linked ({ExceptionType}); the link stands.", communicationId, archiveId, ex.GetType().Name);
        }

        IReadOnlyList<Guid> children = [];
        try
        {
            var page = await dataverse.RetrieveMultipleAsync(BuildArchiveChildQuery(archiveId), ct).ConfigureAwait(false);
            children = page.Entities.Select(e => e.Id).Where(id => id != Guid.Empty).ToArray();
            if (children.Count >= MaxChildrenHandedOver)
            {
                logger.LogWarning(
                    "FR-C4: archive document {DocumentId} has at least {Max} children; only that many are handed to the filing of "
                    + "communication {CommunicationId}, the rest are left to the backfill.", archiveId, MaxChildrenHandedOver, communicationId);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            handover.Faults++;
            logger.LogWarning(
                "FR-C4: the children of archive document {DocumentId} could not be read ({ExceptionType}), so they are not handed to the "
                + "filing of communication {CommunicationId}; the link stands.", archiveId, ex.GetType().Name, communicationId);
        }

        var helper = mirror.AtCreate;
        foreach (var documentId in children.Prepend(archiveId))
        {
            // Task 155e F6: cancellation ends the loop and propagates (the entry writer runs on its own token, so the loop asks).
            ct.ThrowIfCancellationRequested();

            EmailDocumentFilingMirror.CreateFiling.CreateEntryOutcome outcome;
            try
            {
                outcome = await helper.AddCreateEntryAsync(communicationId, documentId, raceCheck: true).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                handover.Faults++;
                logger.LogWarning(
                    "FR-C4: document {DocumentId} was not handed to the filing of communication {CommunicationId} ({ExceptionType}); "
                    + "the link stands.", documentId, communicationId, ex.GetType().Name);
                continue;
            }

            handover.Count(outcome);
            if (outcome == EmailDocumentFilingMirror.CreateFiling.CreateEntryOutcome.NotMarked)
            {
                logger.LogWarning(
                    "FR-C4: document {DocumentId} could not be marked for the filing retry of communication {CommunicationId}; the link "
                    + "stands and the document stays filed to nothing.", documentId, communicationId);
            }
        }

        return handover;
    }

    /// <summary>The documents (any state) saved directly under <paramref name="archiveId"/>, at most <see cref="MaxChildrenHandedOver"/>.</summary>
    internal static QueryExpression BuildArchiveChildQuery(Guid archiveId)
    {
        var query = new QueryExpression(DocumentLogicalName)
        {
            ColumnSet = new ColumnSet(DocumentIdAttribute),
            TopCount = MaxChildrenHandedOver,
        };
        query.Criteria.AddCondition(ParentDocumentAttribute, ConditionOperator.Equal, archiveId);
        query.AddOrder(DocumentIdAttribute, OrderType.Ascending);
        return query;
    }

    /// <summary>What <see cref="HandOverToCommunicationFilingAsync"/> did: counts only (ids are in the Warnings).</summary>
    internal sealed class FilingHandover
    {
        /// <summary>Children of C's archives whose <c>sprk_relatedcommunication</c> was set to C.</summary>
        public int ChildrenStamped { get; set; }

        /// <summary>Steps that faulted (each logged as a Warning with the ids), or no mirror composed.</summary>
        public int Faults { get; set; }

        /// <summary>Each entry outcome, by kind.</summary>
        public Dictionary<EmailDocumentFilingMirror.CreateFiling.CreateEntryOutcome, int> Entries { get; } = new();

        public void Count(EmailDocumentFilingMirror.CreateFiling.CreateEntryOutcome outcome) =>
            Entries[outcome] = Entries.GetValueOrDefault(outcome) + 1;

        /// <summary>Adds <paramref name="other"/> into this one (a run's total).</summary>
        public void Add(FilingHandover other)
        {
            ArgumentNullException.ThrowIfNull(other);
            ChildrenStamped += other.ChildrenStamped;
            Faults += other.Faults;
            foreach (var (outcome, count) in other.Entries)
                Entries[outcome] = Entries.GetValueOrDefault(outcome) + count;
        }

        public string Describe() =>
            Entries.Count == 0 ? "none" : string.Join(",", Entries.OrderBy(e => e.Key).Select(e => $"{e.Key}:{e.Value}"));
    }
}
