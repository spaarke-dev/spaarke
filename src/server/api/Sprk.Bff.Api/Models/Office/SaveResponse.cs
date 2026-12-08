using System.Text.Json.Serialization;

namespace Sprk.Bff.Api.Models.Office;

/// <summary>
/// Response model for the save endpoint.
/// Corresponds to POST /office/save response.
/// </summary>
public record SaveResponse
{
    /// <summary>
    /// Whether the save operation was successful.
    /// </summary>
    public required bool Success { get; init; }

    /// <summary>
    /// Indicates if this is a duplicate request (idempotent replay).
    /// When true, the response contains the existing job information.
    /// </summary>
    public bool Duplicate { get; init; }

    /// <summary>
    /// Processing job ID for tracking async operations.
    /// </summary>
    public Guid? JobId { get; init; }

    /// <summary>
    /// URL to poll for job status.
    /// </summary>
    public string? StatusUrl { get; init; }

    /// <summary>
    /// URL for SSE streaming of job updates.
    /// </summary>
    public string? StreamUrl { get; init; }

    /// <summary>
    /// Created artifact information.
    /// </summary>
    public CreatedArtifact? Artifact { get; init; }

    /// <summary>
    /// Error information if save failed.
    /// </summary>
    public SaveError? Error { get; init; }

    /// <summary>
    /// Task 131 (#2171): what the save did about FILING the email it reconciled to. Present only on a new-save success
    /// response for an email save (or an attachment save, whose parent email is filed with it) that reconciled to an
    /// existing communication. Omitted from the JSON (<c>null</c>) whenever there is nothing to report: the save created
    /// its own communication, named no record, or saved a Word document. Additive: clients that do not know the field
    /// ignore it.
    /// </summary>
    /// <remarks>
    /// <para>Never fails the save and never names the record the communication is filed under: the client can tell the
    /// user the email was not filed, not what it is filed to.</para>
    /// <para><b>A repeat of the same save does not re-file.</b> Within the idempotency window (24 h), a repeat with the
    /// same <c>X-Idempotency-Key</c> is answered by <c>IdempotencyFilter</c> with the ORIGINAL response replayed, this
    /// field included, and nothing runs again. After the window, the job-duplicate reply (<see cref="Duplicate"/>) returns
    /// before any filing and carries no <c>emailFiling</c>. So a refused or failed filing is never retried by saving again;
    /// the user files the email from Spaarke.</para>
    /// </remarks>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EmailFilingOutcome? EmailFiling { get; init; }

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 155 (D4, owner Q3 "the pane says where it is filed"): the record the save filed the email's
    /// documents to when that is NOT the record the pane picked — the email already existed in Spaarke, confirmed on another
    /// record, and its documents follow it. Omitted (<c>null</c>) on every other answer. Additive: clients that do not know the
    /// field ignore it. Written by the Office save only for a record the caller holds Read on (S16).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EmailFiledToReference? EmailFiledTo { get; init; }

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 138 (#2209): a re-save of an email already saved to the same record that named
    /// attachments not yet saved under its <c>.eml</c> — the file names of those attachments, which this save's job adds as
    /// documents under the existing <c>.eml</c> (no second <c>.eml</c>). Omitted (<c>null</c>) on every other answer,
    /// including "already saved" (<see cref="Duplicate"/>). Additive: clients that do not know the field ignore it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? AttachmentsAdded { get; init; }

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 138 (#2209): the attachments a re-save of an already saved email named that its stored
    /// <c>.eml</c> does not hold (the first save left them out), by file name. They are NOT added: the app creates attachment
    /// documents only from the stored <c>.eml</c>, never from the request's bytes. Present on the add answer and on the
    /// "already saved" (<see cref="Duplicate"/>) one; omitted (<c>null</c>) when empty. Additive: clients that do not know the
    /// field ignore it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? AttachmentsNotStored { get; init; }

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 141 review: the attachments a save of an already saved email named that its stored
    /// <c>.eml</c> holds but no email save ever creates a document for (the attachment noise filter drops them: a calendar
    /// file, a blocked extension, an inline or signature image, a tiny image, an oversized file; or they have no content), by
    /// file name. They are NOT added, and saving the email again would not add them either. Present on the add answer and on
    /// the "already saved" (<see cref="Duplicate"/>) one; omitted (<c>null</c>) when empty. Additive: clients that do not
    /// know the field ignore it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? AttachmentsNotSaveable { get; init; }

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 143 (owner A1): an Attachment save whose bytes are identical to an existing Spaarke
    /// document (content de-dup, FR-C3). <c>true</c> on that success answer only: nothing was created, nothing was written to
    /// the existing document, and nothing was re-filed. Omitted (<c>false</c>) on every other answer. Additive: clients that
    /// do not know the field ignore it.
    /// </summary>
    /// <remarks>
    /// Stays <c>true</c> when <see cref="ExistingDocument"/> is withheld, so the pane can still say "Already in Spaarke".
    /// </remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ContentDuplicate { get; init; }

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 143 (owner A1): the existing document a <see cref="ContentDuplicate"/> Attachment save
    /// matched, so the pane can say "Already in Spaarke as {name}" and open it. Omitted (<c>null</c>) on every other answer.
    /// Additive.
    /// </summary>
    /// <remarks>
    /// <para><b>Withheld unless the caller may see that document</b> — decided at the ENDPOINT (ADR-008), as the
    /// name-collision refusal's identity is (<see cref="SaveError.ExistingDocumentName"/>): the content de-dup finds it
    /// app-only by hash, so the caller may not be allowed to see it. The caller must hold <c>Read</c> on it AND the external
    /// document narrowing must show it; without Read, a hidden document, or a check that faults, the field is omitted (fail
    /// closed) and <see cref="ContentDuplicate"/> alone remains.</para>
    /// <para>Also omitted when the document's name could not be read: the pane then says "Already in Spaarke".</para>
    /// </remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ExistingDocumentReference? ExistingDocument { get; init; }
}

/// <summary>
/// spaarkeai-word-add-in-r1 task 143: an existing <c>sprk_document</c> a save answer names (<see cref="SaveResponse.ExistingDocument"/>).
/// </summary>
public record ExistingDocumentReference
{
    /// <summary>The existing <c>sprk_document</c> id. The pane opens it through <c>GET /api/documents/{id}/open-links</c>, which re-checks Read.</summary>
    public required Guid Id { get; init; }

    /// <summary>Its display name (<c>sprk_documentname</c>).</summary>
    public required string Name { get; init; }
}

/// <summary>
/// spaarkeai-word-add-in-r1 task 155: the record an email's documents were filed to (<see cref="SaveResponse.EmailFiledTo"/>).
/// </summary>
public record EmailFiledToReference
{
    /// <summary>The record's table (logical name), for example <c>sprk_matter</c>.</summary>
    public required string EntityType { get; init; }

    /// <summary>The record's id.</summary>
    public required Guid Id { get; init; }

    /// <summary>The record's display name.</summary>
    public required string Name { get; init; }
}

/// <summary>
/// Task 131 (#2171): the outcome of filing the reconciled email communication to the save's record. Serialized by name
/// (<c>"Filed"</c>, <c>"AlreadyFiled"</c>, <c>"NotPermitted"</c>, <c>"Failed"</c>, <c>"FiledUnconfirmed"</c>), as
/// <see cref="ArtifactType"/> is. "Nothing to report" is not a member: the property is omitted instead. A client ignores a
/// value it does not know (task 131's reader), so a new member is additive.
/// </summary>
public enum EmailFilingOutcome
{
    /// <summary>The email's communication was unfiled and is now filed to the save's record.</summary>
    Filed,

    /// <summary>The communication was already filed and was not moved. Task 140: when the save's record is its only regarding
    /// and it was not yet confirmed, the save confirmed it (Resolved); otherwise — filed to other records only, or already
    /// confirmed — it was left as it was. A row the save's record is on that could not be confirmed is
    /// <see cref="FiledUnconfirmed"/>.</summary>
    AlreadyFiled,

    /// <summary>The caller may not change the communication, so it was left unfiled.</summary>
    NotPermitted,

    /// <summary>The filing could not be completed; the communication was left as it was.</summary>
    Failed,

    /// <summary>Task 140: the communication is filed to the save's record, unconfirmed, and the save could not confirm it (the
    /// caller may not change it, the confirmation failed, or the row may not be confirmed by a save: another record is filed
    /// beside it, it is Ambiguous, or its pair type does not name the record's table); it was left as it was and still needs
    /// confirming in Spaarke.</summary>
    FiledUnconfirmed,
}

/// <summary>
/// Information about the created artifact.
/// </summary>
public record CreatedArtifact
{
    /// <summary>
    /// Type of artifact created.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public required ArtifactType Type { get; init; }

    /// <summary>
    /// Dataverse record ID.
    /// </summary>
    public required Guid Id { get; init; }

    /// <summary>
    /// SPE file ID (if file was uploaded).
    /// </summary>
    public string? SpeFileId { get; init; }

    /// <summary>
    /// SPE container ID.
    /// </summary>
    public string? ContainerId { get; init; }

    /// <summary>
    /// URL to access the artifact.
    /// </summary>
    public string? WebUrl { get; init; }
}

/// <summary>
/// Types of artifacts created.
/// </summary>
public enum ArtifactType
{
    /// <summary>
    /// Email artifact (spe_emailartifact).
    /// </summary>
    EmailArtifact,

    /// <summary>
    /// Attachment artifact (spe_attachmentartifact).
    /// </summary>
    AttachmentArtifact,

    /// <summary>
    /// Document (sprk_document).
    /// </summary>
    Document
}

/// <summary>
/// Error information for failed save operations.
/// </summary>
public record SaveError
{
    /// <summary>
    /// Error code for programmatic handling.
    /// </summary>
    public required string Code { get; init; }

    /// <summary>
    /// Human-readable error message.
    /// </summary>
    public required string Message { get; init; }

    /// <summary>
    /// Additional error details.
    /// </summary>
    public string? Details { get; init; }

    /// <summary>
    /// Whether the operation can be retried.
    /// </summary>
    public bool Retryable { get; init; }

    /// <summary>
    /// Task 025 (OFFICE_020 name-collision only): the file name that collided, so the pane can restate it
    /// in the two-option choice without re-parsing <see cref="Message"/>.
    /// </summary>
    public string? FileName { get; init; }

    /// <summary>
    /// Task 025 (OFFICE_020 name-collision only): the <c>sprk_document</c> that already holds
    /// <see cref="FileName"/> in the target drive, when it could be resolved. <c>null</c> when the lookup
    /// found no row (an unowned SPE item), was unavailable (fail-open, per
    /// <c>OfficeDocumentPersistence.FindDocumentIdByLocationAsync</c>), or the caller holds no <c>Read</c> on
    /// that document (stripped at the endpoint — see <see cref="ExistingDocumentName"/>).
    /// </summary>
    /// <remarks>
    /// Task 088 (UAT-5): its PRESENCE no longer means "a version retry is offered" — the pane uses it to offer
    /// <b>Open</b> (the other file, through <c>GET /api/documents/{id}/open-links</c>, which re-checks
    /// <c>Read</c>). Whether "Save as new version" is offered is <see cref="CanSaveAsVersion"/>'s alone.
    /// </remarks>
    public Guid? ExistingDocumentId { get; init; }

    /// <summary>
    /// Task 055 (OFFICE_020 name-collision only; #1005 / ISS-006): the DISPLAY NAME
    /// (<c>sprk_documentname</c> — not <see cref="FileName"/>; task 020 split them) of the document that
    /// already holds the collided name, so the pane can say WHICH document it is instead of an opaque id.
    /// </summary>
    /// <remarks>
    /// <para><b>Travels with <see cref="ExistingDocumentId"/>, never without it, and both are withheld when the
    /// caller does not hold <c>Read</c> on that document</b> — decided at the ENDPOINT (ADR-008), because a
    /// name plus what it is filed to is the description of a document and is materially more disclosive than
    /// an opaque id. The pane then shows "Keep both" only.</para>
    /// <para>Task 088 (UAT-5): no longer withheld merely because the document is filed to a DIFFERENT record
    /// than the one the caller is filing to. That rule (task 055's #1005 fix) governs the version retry, and
    /// is now carried by <see cref="CanSaveAsVersion"/> instead of by withholding the identity — so a caller
    /// who can read the other document can still open it.</para>
    /// </remarks>
    public string? ExistingDocumentName { get; init; }

    /// <summary>
    /// Task 088 (OFFICE_020 name-collision only; UAT-5): whether the pane may offer "Save as new version" of
    /// <see cref="ExistingDocumentId"/>. <c>true</c> only when the colliding document is EDITABLE content (a
    /// Document — FR-11's version save is Document-only) AND is filed to the record this save targets (task
    /// 055's #1005 rule: a version retry against a document filed elsewhere silently discards the caller's
    /// chosen record).
    /// </summary>
    /// <remarks>
    /// A pure comparison decided in <c>OfficeService.ResolveNameCollisionAsync</c>, not an authorization
    /// decision. Forced back to <c>false</c> at the endpoint whenever the caller's missing <c>Read</c> strips the
    /// identity, and emitted on the wire only alongside an id — so a caller who cannot read the other document
    /// receives exactly the payload it received before task 088.
    /// </remarks>
    public bool CanSaveAsVersion { get; init; }
}
