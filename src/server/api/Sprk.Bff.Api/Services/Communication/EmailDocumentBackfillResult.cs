using System.Text.Json.Serialization;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>Why <c>EmailDocumentFilingMirror.BackfillAsync</c> did not look at a communication's documents (task 158 part 2C).</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BackfillSkipReason
{
    /// <summary>Not skipped: the communication's documents were decided.</summary>
    None,

    /// <summary>The communication's filing is Suggested (unconfirmed): nothing is written (owner Q1).</summary>
    Suggested,

    /// <summary>The communication is no email (a chat or ACS message).</summary>
    NotEmail,

    /// <summary>A document of the communication carries <c>sprk_restrictedbysubmission</c>: an invoice-submission email.</summary>
    Submission,

    /// <summary>The communication carries a <c>sprk_documentfilingpending</c> marker: the scheduled retry's work, not the backfill's.</summary>
    Marker,

    /// <summary>Task 158 ruling 1 (only Resolved is confirmed): the status is Pending Review — unconfirmed, nothing is written.</summary>
    PendingReview,

    /// <summary>Task 158 ruling 1: the status is Unresolved (legacy) — unconfirmed, nothing is written.</summary>
    Unresolved,

    /// <summary>Task 158 ruling 1: the status is Ambiguous — unconfirmed, nothing is written.</summary>
    Ambiguous,

    /// <summary>Task 158 ruling 1: the communication has no status — unconfirmed, nothing is written.</summary>
    NoStatus,

    /// <summary>Task 158 ruling 1: a status value that is none of the known options — unconfirmed (fails closed), nothing is written.</summary>
    OtherStatus,
}

/// <summary>Task 158 round 5e (item 2, uac-r2 option b): what the dry run knows of the pending documents in the retry marker of a
/// communication it skipped for that marker (<see cref="BackfillSkipReason.Marker"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BackfillMarkerPending
{
    /// <summary>Not skipped for a marker.</summary>
    None,

    /// <summary>The marker is valid and lists its pending documents (<see cref="EmailDocumentBackfillResult.MarkerPending"/>).</summary>
    Listed,

    /// <summary>The marker is overflow: its pending documents are not known.</summary>
    Overflow,

    /// <summary>The marker cannot be read: its pending documents are not known.</summary>
    Unreadable,
}

/// <summary>What the backfill decided for, or did to, one document. The first six are decisions (the "would" forms are report mode);
/// the last four are what a write ended in.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BackfillDocumentOutcome
{
    /// <summary>Filed to no record; filed to C's filing now (apply mode).</summary>
    Filled,

    /// <summary>Filed to no record; would be filed to C's filing (report mode).</summary>
    WouldFill,

    /// <summary>Filed to exactly C's records in other columns; moved to the create-path columns now (apply mode).</summary>
    Reshaped,

    /// <summary>Filed to exactly C's records in other columns; would be moved to the create-path columns (report mode).</summary>
    WouldReshape,

    /// <summary>Already holds C's filing in every column the mapping owns: nothing to write.</summary>
    LeftEqual,

    /// <summary>Filed to any other record: never written.</summary>
    LeftFiled,

    /// <summary>Linked to C and nothing more (hand-linked): never written.</summary>
    LinkedOnly,

    /// <summary>The core refused the move out of a secure record because no person's F3 rights are available: nothing written.</summary>
    HeldSecureExit,

    /// <summary>The row version moved since the listing, or the core answered with an outcome this code does not recognise: skipped,
    /// counted, never retried.</summary>
    Conflict,

    /// <summary>The write faulted (or could not be made): skipped, counted; the pass continued.</summary>
    Failed,
}

/// <summary>Whether a backfill write changes (or changed) a document's <c>ownerid</c>.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BackfillOwnerChange
{
    /// <summary>Not known: report mode writes nothing, and the owner decision (the document re-file core's reparent) cannot be asked
    /// without its write; or the owner could not be read around the write.</summary>
    Unknown,

    /// <summary>The write left the document's owner as it was (apply mode, read before and after).</summary>
    Unchanged,

    /// <summary>The write re-owned the document (apply mode, read before and after).</summary>
    Changed,
}

/// <summary>One document of one communication, as the backfill saw it (ids and columns only: never a name or an address).</summary>
/// <param name="DocumentId">The document.</param>
/// <param name="Class">What the one classifier (<see cref="EmailDocumentClassifier.Classify"/>) called it.</param>
/// <param name="Outcome">The decision, or what the write ended in.</param>
/// <param name="IsEml">An .eml archive (<see cref="EmailDocumentClass.Archive"/>); otherwise an attachment or a saved child.</param>
/// <param name="TargetTable">The table of C's governing record, the record the create-path shape files the document to (<c>null</c>: C has none).</param>
/// <param name="TargetRecordId">That record.</param>
/// <param name="TargetColumn">The column that record goes in: its table's direct lookup, or its related column when none is direct.</param>
/// <param name="ColumnsChanged">The owned columns a write sets or clears (empty: nothing to write, or none decided).</param>
/// <param name="SetsRelatedServiceRequest">Whether the same write sets <c>sprk_relatedservicerequest</c>.</param>
/// <param name="GraphDriveId">The document's current <c>sprk_graphdriveid</c> (an id; where its file sits now).</param>
/// <param name="OwnerChange">Whether the write changes <c>ownerid</c>.</param>
public sealed record EmailDocumentBackfillFact(
    Guid DocumentId,
    EmailDocumentClass Class,
    BackfillDocumentOutcome Outcome,
    bool IsEml,
    string? TargetTable,
    Guid? TargetRecordId,
    string? TargetColumn,
    IReadOnlyList<string> ColumnsChanged,
    bool SetsRelatedServiceRequest,
    string? GraphDriveId,
    BackfillOwnerChange OwnerChange);

/// <summary>One record C's filing sets on its documents: the column it goes in, its table and its id (ids only).</summary>
/// <param name="Column">The document column the create-path shape puts the record in (a direct column or a <c>sprk_related*</c> one).</param>
/// <param name="Table">The record's table.</param>
/// <param name="RecordId">The record.</param>
public sealed record BackfillTargetRecord(string Column, string Table, Guid RecordId);

/// <summary>
/// What <c>EmailDocumentFilingMirror.BackfillAsync</c> did, or in report mode would do, for one communication (task 158 part 2C;
/// the manual run serializes it). Counts are computed from <see cref="Documents"/>, so they can never disagree with it.
/// </summary>
public sealed record EmailDocumentBackfillResult
{
    /// <summary>The communication C.</summary>
    public Guid CommunicationId { get; init; }

    /// <summary><see langword="true"/>: the writes were made. <see langword="false"/>: a report; nothing was written.</summary>
    public bool Applied { get; init; }

    /// <summary>Why no document was looked at; <see cref="BackfillSkipReason.None"/> when they were.</summary>
    public BackfillSkipReason Skipped { get; init; }

    /// <summary>More than <c>EmailDocumentFilingMirror.MaxEmailDocuments</c> documents link to C (or are saved under its archives):
    /// the listing was not read, so nothing was decided or written for C, never a prefix. Reported as unfinished.</summary>
    public bool ListingTooLarge { get; init; }

    /// <summary>Task 158 round 5e (item 2): for a communication skipped for its marker, whether the marker lists its pending
    /// documents; <see cref="BackfillMarkerPending.None"/> otherwise.</summary>
    public BackfillMarkerPending MarkerPendingState { get; init; }

    /// <summary>Task 158 round 5e (item 2): the pending documents the marker lists (parsed from it; ids only), when
    /// <see cref="MarkerPendingState"/> is <see cref="BackfillMarkerPending.Listed"/>; empty otherwise. Read, never written.</summary>
    public IReadOnlyList<Guid> MarkerPending { get; init; } = [];

    /// <summary>Task 158 round 5f (item 1): how many "unfiled at create" entries the marker holds (documents created unfiled that
    /// the scheduled retry files); 0 when it holds none or cannot be read. Counted apart from <see cref="MarkerPending"/>.</summary>
    public int MarkerCreateEntries { get; init; }

    /// <summary>How many written documents' index refresh did not settle (each logged as a Warning).</summary>
    public int IndexRefreshesPending { get; init; }

    /// <summary>Every document the listing read, in the order the mirror reads them (.eml archives first), with its decision.</summary>
    public IReadOnlyList<EmailDocumentBackfillFact> Documents { get; init; } = [];

    /// <summary>Every record C's filing sets on a document (<see cref="EmailDocumentFilingMirror.TargetsOf"/>: the governing record
    /// in its direct column, the others in their related columns); empty when C was skipped. The run report reads each record's
    /// external path, Access Permission and container from it.</summary>
    public IReadOnlyList<BackfillTargetRecord> Targets { get; init; } = [];

    public int Filled => Count(BackfillDocumentOutcome.Filled);

    public int WouldFill => Count(BackfillDocumentOutcome.WouldFill);

    public int Reshaped => Count(BackfillDocumentOutcome.Reshaped);

    public int WouldReshape => Count(BackfillDocumentOutcome.WouldReshape);

    public int LeftEqual => Count(BackfillDocumentOutcome.LeftEqual);

    public int LeftFiled => Count(BackfillDocumentOutcome.LeftFiled);

    public int LinkedOnly => Count(BackfillDocumentOutcome.LinkedOnly);

    public int HeldSecureExit => Count(BackfillDocumentOutcome.HeldSecureExit);

    public int Conflict => Count(BackfillDocumentOutcome.Conflict);

    public int Failed => Count(BackfillDocumentOutcome.Failed);

    private int Count(BackfillDocumentOutcome outcome) => Documents.Count(d => d.Outcome == outcome);
}

/// <summary>What <c>EmailDocumentFilingMirror.StampArchiveChildrenAsync</c> did to one document.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ArchiveChildStampOutcome
{
    /// <summary><c>sprk_relatedcommunication</c> was set to C (apply mode).</summary>
    Stamped,

    /// <summary><c>sprk_relatedcommunication</c> would be set to C (report mode).</summary>
    WouldStamp,

    /// <summary>The row version moved since the listing: not stamped, the next run looks again.</summary>
    Conflict,

    /// <summary>The write faulted, or the document carries no row version to condition it on: not stamped.</summary>
    Failed,
}

/// <summary>What <c>EmailDocumentFilingMirror.StampArchiveChildrenAsync</c> did, or in report mode would do, for one communication
/// (task 158 part 2C, uac-r2 condition k): every document saved under an archive of C whose <c>sprk_relatedcommunication</c> is empty.</summary>
public sealed record ArchiveChildStampResult
{
    /// <summary>The communication C.</summary>
    public Guid CommunicationId { get; init; }

    /// <summary><see langword="true"/>: the stamps were written. <see langword="false"/>: a report; nothing was written.</summary>
    public bool Applied { get; init; }

    /// <summary>The listing was over the cap and was not read: nothing was stamped for C. Reported as unfinished.</summary>
    public bool ListingTooLarge { get; init; }

    /// <summary><see cref="BackfillSkipReason.Submission"/> when a document of C is an invoice submission's
    /// (<c>sprk_restrictedbysubmission</c>): nothing was stamped for C, as the backfill skips it; otherwise
    /// <see cref="BackfillSkipReason.None"/>.</summary>
    public BackfillSkipReason Skipped { get; init; }

    /// <summary>Each document in scope (ids), with what happened to it.</summary>
    public IReadOnlyList<ArchiveChildStampFact> Documents { get; init; } = [];

    public int Stamped => Count(ArchiveChildStampOutcome.Stamped);

    public int WouldStamp => Count(ArchiveChildStampOutcome.WouldStamp);

    public int Conflict => Count(ArchiveChildStampOutcome.Conflict);

    public int Failed => Count(ArchiveChildStampOutcome.Failed);

    private int Count(ArchiveChildStampOutcome outcome) => Documents.Count(d => d.Outcome == outcome);
}

/// <summary>One document in scope of the parent-only child stamp (an id and what happened to it; never a name).</summary>
public sealed record ArchiveChildStampFact(Guid DocumentId, ArchiveChildStampOutcome Outcome);
