using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Sprk.Bff.Api.Models.Office;

/// <summary>
/// Request model for saving emails, attachments, or documents from Office add-ins.
/// Corresponds to POST /office/save endpoint.
/// </summary>
public record SaveRequest
{
    /// <summary>
    /// Type of content being saved.
    /// </summary>
    [Required]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public required SaveContentType ContentType { get; init; }

    /// <summary>
    /// Target Dataverse entity to associate with (e.g., account, contact, matter).
    /// </summary>
    public SaveEntityReference? TargetEntity { get; init; }

    // ContainerId DELETED 2026-08-30 by task 085. It was the container-selection defect in its purest
    // form: the route authorizes the caller against TargetEntity (via AddEntityAccessFilter) and then
    // wrote the bytes into ContainerId — a DIFFERENT client-supplied field on this same body. The
    // authorization key and the write destination were two independently caller-chosen values for one
    // decision, on an app-only MI write with no SPE ACL to catch a mismatch. That is option (B), which
    // task 083 explicitly rejected.
    //
    // Two facts made it worse than it looked. TargetEntity is OPTIONAL, and EntityAccessFilter calls
    // next() when the target is absent — so a save could run on baseline Office authentication alone
    // and still name its own container. And the value did not stop at the request: it was serialized
    // into the ProcessingJob payload, so a client-chosen container outlived the call.
    //
    // No shipped client ever sent it (the add-in request body is contentType/email/targetEntity/
    // aiOptions/documentMetadata), so the hole was the CONTRACT, not the traffic. Do not reintroduce
    // it: the server now derives the container from the authorized record. Returning the chosen
    // container/drive id in the RESPONSE is fine and necessary — the client needs driveId for
    // sprk_graphdriveid and indexFile(). ACCEPTING one is the vulnerability.

    // FolderPath DELETED 2026-08-28 (stop minting SPE folders on upload paths). It was client-supplied
    // and always null: no producer under src/client/** ever set it (zero hits for `folderPath` there),
    // and no server code constructed one. Its only effect, had a client ever sent it, would have been to
    // make Graph implicitly create the named folder inside the container as a side effect of the upload —
    // which is the defect this change removes. Do not reintroduce it; a deliberate folder is what the SPE
    // Admin "New Folder" action is for.

    /// <summary>
    /// Email-specific metadata (required when ContentType is Email). Task 143: optional when ContentType is Attachment — the
    /// parent email of the attachment, used only when Graph could not read the parent and only when its keys equal
    /// <see cref="AttachmentMetadata.ParentEmailId"/> (<c>OfficeService.ParentEmailOfTheRequest</c>).
    /// </summary>
    public EmailMetadata? Email { get; init; }

    /// <summary>
    /// Attachment-specific metadata (required when ContentType is Attachment).
    /// </summary>
    public AttachmentMetadata? Attachment { get; init; }

    /// <summary>
    /// Document-specific metadata (required when ContentType is Document).
    /// </summary>
    public DocumentMetadata? Document { get; init; }

    /// <summary>
    /// Idempotency key to prevent duplicate processing.
    /// </summary>
    public string? IdempotencyKey { get; init; }

    /// <summary>
    /// Whether to trigger AI processing after save.
    /// </summary>
    public bool TriggerAiProcessing { get; init; } = true;

    /// <summary>
    /// AI processing options (profile summary, RAG index, deep analysis).
    /// If null, defaults based on TriggerAiProcessing flag.
    /// </summary>
    public AiProcessingOptionsRequest? AiOptions { get; init; }
}

/// <summary>
/// Types of content that can be saved from Office add-ins.
/// </summary>
public enum SaveContentType
{
    /// <summary>
    /// Email message (Outlook).
    /// </summary>
    Email,

    /// <summary>
    /// Email attachment (Outlook).
    /// </summary>
    Attachment,

    /// <summary>
    /// Document (Word).
    /// </summary>
    Document
}

/// <summary>
/// Reference to a Dataverse entity for save association.
/// </summary>
public record SaveEntityReference
{
    /// <summary>
    /// Entity logical name (e.g., "account", "contact", "sprk_matter").
    /// </summary>
    [Required]
    public required string EntityType { get; init; }

    /// <summary>
    /// Entity record ID.
    /// </summary>
    [Required]
    public required Guid EntityId { get; init; }

    /// <summary>
    /// Display name for UI.
    /// </summary>
    public string? DisplayName { get; init; }
}

/// <summary>
/// Metadata for saving an email.
/// </summary>
public record EmailMetadata
{
    /// <summary>
    /// Email subject line.
    /// </summary>
    [Required]
    [MaxLength(500)]
    public required string Subject { get; init; }

    /// <summary>
    /// #2416: the Document Name the user typed in the pane, when they typed one. It names the saved <c>.eml</c> only
    /// (<c>sprk_documentname</c>, <c>sprk_filename</c>); <see cref="Subject"/> stays the email's own subject, so the
    /// <c>.eml</c> Subject header, <c>sprk_emailsubject</c> and the communication keep the real one. Absent or blank:
    /// the file is named from <see cref="Subject"/>, which is what an add-in older than #2416 sends (its typed name
    /// arrives in <see cref="Subject"/>).
    /// </summary>
    [MaxLength(500)]
    public string? DocumentName { get; init; }

    /// <summary>
    /// Sender email address.
    /// </summary>
    [Required]
    [EmailAddress]
    [MaxLength(320)]
    public required string SenderEmail { get; init; }

    /// <summary>
    /// Sender display name.
    /// </summary>
    [MaxLength(200)]
    public string? SenderName { get; init; }

    /// <summary>
    /// Recipients (To, Cc, Bcc).
    /// </summary>
    public List<Recipient>? Recipients { get; init; }

    /// <summary>
    /// When the email was received.
    /// </summary>
    public DateTimeOffset? ReceivedDate { get; init; }

    /// <summary>
    /// When the email was sent.
    /// </summary>
    public DateTimeOffset? SentDate { get; init; }

    /// <summary>
    /// Exchange conversation ID for threading.
    /// </summary>
    [MaxLength(200)]
    public string? ConversationId { get; init; }

    /// <summary>
    /// RFC 5322 Internet message ID (<c>Office.context.mailbox.item.internetMessageId</c>).
    /// </summary>
    /// <remarks>
    /// A task-pane add-in older than spaarkeai-word-add-in-r1 task 121 sent the Exchange item id HERE. The server still
    /// accepts that: in a request without <see cref="ExchangeItemId"/>, a value that is not shaped like a Message-ID is
    /// treated as the item id, never as a Message-ID — see
    /// <c>OfficeEmailEnricher.ResolveExchangeItemId</c>.
    /// </remarks>
    [MaxLength(998)]
    public string? InternetMessageId { get; init; }

    /// <summary>
    /// Task 065 fix round 4: the RFC 5322 <c>In-Reply-To</c> header of the saved email, when the client sends it. Optional
    /// and additive: the current add-in sends nothing, so a save behaves as before. When present, the upload capture treats
    /// it as the message the email replies to (thread continuity and the "parent must be explicitly shareable" rule that
    /// keeps a reply to an internal-only email internal-only).
    /// </summary>
    [MaxLength(998)]
    public string? InReplyTo { get; init; }

    /// <summary>
    /// Task 065 fix round 4: the RFC 5322 <c>References</c> header of the saved email (message ids separated by whitespace,
    /// oldest first), when the client sends it. Optional and additive, like <see cref="InReplyTo"/>.
    /// </summary>
    [MaxLength(8000)]
    public string? References { get; init; }

    /// <summary>
    /// Task 121: the Exchange item id of the message in the caller's mailbox (<c>Office.context.mailbox.item.itemId</c>).
    /// Optional. The key the Graph fallback fetches the email by when the client sent no body; never stored as the
    /// email's Message-ID while <see cref="InternetMessageId"/> carries one.
    /// </summary>
    [MaxLength(998)]
    public string? ExchangeItemId { get; init; }

    /// <summary>
    /// Email body content (HTML or text).
    /// </summary>
    public string? Body { get; init; }

    /// <summary>
    /// Whether the body is HTML.
    /// </summary>
    public bool IsBodyHtml { get; init; }

    /// <summary>
    /// List of attachments to include.
    /// </summary>
    public List<AttachmentReference>? Attachments { get; init; }

    /// <summary>
    /// Selected attachment filenames to create as Documents.
    /// If null or empty, all attachments are created as Documents.
    /// Used to respect user's attachment selection in the add-in UI.
    /// </summary>
    public List<string>? SelectedAttachmentFileNames { get; init; }

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 145: the attachments to create as Documents, each named so that two different attachments
    /// with one name can be told apart. When present it IS the selection and <see cref="SelectedAttachmentFileNames"/> is ignored
    /// for it (an empty list selects none); absent, the selection is <see cref="SelectedAttachmentFileNames"/>, as before.
    /// </summary>
    /// <remarks>
    /// In an email save each entry names an attachment of <see cref="Attachments"/> by its <c>attachmentId</c>; in an add
    /// (<see cref="SavedDocumentId"/>), which carries no bytes, by its <c>fileName</c> and, for a name the email has more than once,
    /// the <c>contentSha256</c> of its bytes. An entry the server cannot match is not saved and is reported, never guessed.
    /// </remarks>
    public List<SelectedAttachmentReference>? SelectedAttachments { get; init; }

    /// <summary>#4857: set by the server, never read from a request: the names of ticked attachments that
    /// <c>EmailAttachmentAddPlanner.WithSelectionResolved</c> could not resolve to an attachment of this request.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public List<string>? SelectedWithoutContent { get; init; }

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 141: the saved email's <c>.eml</c> <c>sprk_document</c> this save ADDS attachments to.
    /// When set, the save is an attachments add, not an email save: it creates no <c>.eml</c> and uploads nothing; it adds,
    /// as children of this document, exactly the attachments named in <see cref="SelectedAttachmentFileNames"/> that the
    /// STORED <c>.eml</c> holds and that are not saved under it yet. It needs no earlier job under the same idempotency key.
    /// </summary>
    /// <remarks>
    /// <para>The request names the document, so the route's filter checks it: <c>write</c> on it
    /// (<c>OfficeVersionSaveAuthorizationFilter</c>, the version save's gate), as the version save does for
    /// <c>Document.ExistingDocumentId</c>. <see cref="SaveRequest.TargetEntity"/>, when set, must be the record the <c>.eml</c>
    /// is filed to (the route's <c>EntityAccessFilter</c> checks it as for any save). Task 143: with no
    /// <see cref="SaveRequest.TargetEntity"/>, the <c>.eml</c> must be filed to no record, else the save is refused (403
    /// <c>OFFICE_009</c>). "Filed" is ONE rule (<c>EmailAttachmentAddPlanner.IsPlacedHereAsync</c>): the <c>.eml</c>'s own record
    /// link, else the record its communication is filed to; the added attachments are filed to that record. The selection
    /// must name at least one file: the route refuses it missing with a 400.</para>
    /// <para>Absent (every older client, and every ordinary email save): unchanged behaviour.</para>
    /// </remarks>
    public Guid? SavedDocumentId { get; init; }

    /// <summary>
    /// Task 046 (b): <c>true</c> when the generated <c>.eml</c> name is SYSTEM-DERIVED (the email's own subject);
    /// <c>false</c> when the user TYPED it in the pane's "Document Name" box (sent in <see cref="DocumentName"/> since
    /// #2416; an older add-in sent it in <see cref="Subject"/>). Only a system-derived name is STORED with a short unique suffix, so two emails with the same subject and
    /// date never share a file. A name the user typed is never changed automatically (owner, 2026-09-15).
    /// </summary>
    /// <remarks>
    /// Absent (an older client) reads as <c>false</c>, i.e. "typed": an older pane may be sending a typed name, and
    /// that must never be changed. The cost is only that such a client keeps today's same-name collision exposure
    /// until it updates; for typed names that exposure is task 025's refuse-and-ask to close.
    /// </remarks>
    public bool IsNameSystemDerived { get; init; }
}

/// <summary>
/// Email recipient information.
/// </summary>
public record Recipient
{
    /// <summary>
    /// Recipient type (To, Cc, Bcc).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public RecipientType Type { get; init; }

    /// <summary>
    /// Email address.
    /// </summary>
    [Required]
    [EmailAddress]
    public required string Email { get; init; }

    /// <summary>
    /// Display name.
    /// </summary>
    public string? Name { get; init; }
}

/// <summary>
/// Recipient types.
/// </summary>
public enum RecipientType
{
    To,
    Cc,
    Bcc
}

/// <summary>
/// Reference to an attachment for inclusion.
/// </summary>
public record AttachmentReference
{
    /// <summary>
    /// Attachment ID from Office.js.
    /// </summary>
    [Required]
    public required string AttachmentId { get; init; }

    /// <summary>
    /// Original filename.
    /// </summary>
    [Required]
    public required string FileName { get; init; }

    /// <summary>
    /// File size in bytes.
    /// </summary>
    public long? Size { get; init; }

    /// <summary>
    /// MIME content type.
    /// </summary>
    public string? ContentType { get; init; }

    /// <summary>
    /// Base64-encoded attachment content.
    /// Retrieved client-side via Office.js getAttachmentContentAsync().
    /// </summary>
    public string? ContentBase64 { get; init; }

    /// <summary>
    /// Whether this is an inline attachment (embedded in HTML body via cid: reference).
    /// </summary>
    public bool IsInline { get; init; }

    /// <summary>
    /// Content-ID for inline attachments (without angle brackets).
    /// Used for cid: references in HTML body.
    /// </summary>
    public string? ContentId { get; init; }
}

/// <summary>
/// spaarkeai-word-add-in-r1 task 145: one attachment an email save selects (<see cref="EmailMetadata.SelectedAttachments"/>).
/// </summary>
public record SelectedAttachmentReference
{
    /// <summary>
    /// The Office.js attachment id: the <see cref="AttachmentReference.AttachmentId"/> of this request's attachment. Used in an
    /// email save. Valid only within this request; never stored.
    /// </summary>
    [MaxLength(2048)]
    public string? AttachmentId { get; init; }

    /// <summary>The attachment's own name, as <see cref="AttachmentReference.FileName"/>.</summary>
    [Required]
    public required string FileName { get; init; }

    /// <summary>
    /// The lower-case hex SHA-256 of the attachment's decoded bytes. Used in an add (<see cref="EmailMetadata.SavedDocumentId"/>),
    /// for a name the email has more than once.
    /// </summary>
    [MaxLength(64)]
    public string? ContentSha256 { get; init; }
}

/// <summary>
/// Metadata for saving an attachment.
/// </summary>
public record AttachmentMetadata
{
    /// <summary>
    /// Attachment ID from Office.js.
    /// </summary>
    [Required]
    public required string AttachmentId { get; init; }

    /// <summary>
    /// Original filename.
    /// </summary>
    [Required]
    [MaxLength(255)]
    public required string FileName { get; init; }

    /// <summary>
    /// MIME content type.
    /// </summary>
    [MaxLength(100)]
    public string? ContentType { get; init; }

    /// <summary>
    /// File size in bytes.
    /// </summary>
    public long? Size { get; init; }

    /// <summary>
    /// Base64-encoded content (for inline attachments).
    /// </summary>
    public string? ContentBase64 { get; init; }

    /// <summary>
    /// Parent email ID if saving from an email context.
    /// </summary>
    public Guid? ParentEmailArtifactId { get; init; }

    /// <summary>
    /// The parent email's identifier: an Exchange item id (the Graph key the server fetches the email and this attachment's
    /// content by) or an RFC 5322 Message-ID. Task 130 resolves the parent's <c>sprk_communication</c> from it: an RFC id is
    /// looked up directly; an Exchange item id is fetched from Graph and the email captured. Task 143: when Graph cannot read
    /// it (an RFC id, or a mailbox the caller's token cannot read), a <see cref="SaveRequest.Email"/> whose keys equal this id is
    /// the parent that is captured.
    /// </summary>
    [MaxLength(998)]
    public string? ParentEmailId { get; init; }
}

/// <summary>
/// Metadata for saving a document (Word).
/// </summary>
public record DocumentMetadata
{
    /// <summary>
    /// Document filename.
    /// </summary>
    [Required]
    [MaxLength(255)]
    public required string FileName { get; init; }

    /// <summary>
    /// Document title (can differ from filename).
    /// </summary>
    [MaxLength(500)]
    public string? Title { get; init; }

    /// <summary>
    /// MIME content type.
    /// </summary>
    [MaxLength(100)]
    public string? ContentType { get; init; }

    /// <summary>
    /// File size in bytes.
    /// </summary>
    public long? Size { get; init; }

    /// <summary>
    /// Base64-encoded document content.
    /// </summary>
    public string? ContentBase64 { get; init; }

    /// <summary>
    /// Whether this is a new version of an existing document.
    /// </summary>
    public bool IsNewVersion { get; init; }

    /// <summary>
    /// Existing document ID if updating.
    /// </summary>
    public Guid? ExistingDocumentId { get; init; }

    /// <summary>
    /// Version comment.
    /// </summary>
    [MaxLength(1000)]
    public string? VersionComment { get; init; }

    /// <summary>
    /// Task 025 (spaarkeai-word-add-in-r1): the pane's explicit "Keep both" retry after an OFFICE_020
    /// name-collision refusal — asks the server to upload under a Graph-generated non-colliding name
    /// instead of refusing again. Ignored on a version save (<c>ExistingDocumentId</c> set): that path
    /// never collides by name, it targets an existing item by id. Defaults to <c>false</c>, so an
    /// ordinary create still refuses-before-writing on a collision, exactly as before this field existed.
    /// Document saves only. An email's "Keep both" sends <see cref="EmailMetadata.IsNameSystemDerived"/> = true instead,
    /// so the .eml is stored under a unique suffix and keeps its typed <see cref="EmailMetadata.DocumentName"/> (#2416).
    /// </summary>
    public bool AllowRename { get; init; }
}

/// <summary>
/// AI processing options for document processing.
/// </summary>
public record AiProcessingOptionsRequest
{
    /// <summary>
    /// Whether to generate profile summary.
    /// </summary>
    public bool ProfileSummary { get; init; } = true;

    /// <summary>
    /// Whether to index for RAG.
    /// </summary>
    public bool RagIndex { get; init; } = true;

    /// <summary>
    /// Whether to perform deep analysis.
    /// </summary>
    public bool DeepAnalysis { get; init; }
}
