namespace Sprk.Bff.Api.Services.Communication.Models;

/// <summary>
/// Response DTO for POST /api/communications/send.
/// </summary>
public sealed record SendCommunicationResponse
{
    /// <summary>
    /// Dataverse sprk_communication record ID (null if Dataverse tracking is not yet enabled — Phase 1).
    /// </summary>
    public Guid? CommunicationId { get; init; }

    /// <summary>
    /// Graph message ID returned by sendMail.
    /// </summary>
    public required string GraphMessageId { get; init; }

    /// <summary>
    /// Current status of the communication.
    /// </summary>
    public required CommunicationStatus Status { get; init; }

    /// <summary>
    /// Timestamp when the email was sent.
    /// </summary>
    public required DateTimeOffset SentAt { get; init; }

    /// <summary>
    /// Sender email address used.
    /// </summary>
    public required string From { get; init; }

    /// <summary>
    /// Correlation ID for tracing.
    /// </summary>
    public string? CorrelationId { get; init; }

    /// <summary>
    /// Dataverse sprk_document record ID for the archived .eml file (null if archival not requested or failed).
    /// </summary>
    public Guid? ArchivedDocumentId { get; init; }

    /// <summary>
    /// Warning message if archival was requested but failed (email still sent successfully).
    /// </summary>
    public string? ArchivalWarning { get; init; }

    /// <summary>
    /// Number of file attachments included in the sent email.
    /// Zero if no attachments were provided.
    /// </summary>
    public int AttachmentCount { get; init; }

    /// <summary>
    /// Warning message if attachment record creation in Dataverse failed (email still sent successfully).
    /// Null when attachment records were created successfully or no attachments were provided.
    /// </summary>
    public string? AttachmentRecordWarning { get; init; }

    /// <summary>
    /// Message sends only (messaging-communication-app-r4 task 004, #3881, FR-07): the named documents the message was sent
    /// WITHOUT, one entry per file, each with a reason. A send that attached every file, every email send and every send with no
    /// attachment leaves it out of the response entirely (omitted, not <c>null</c>), so existing response bodies are unchanged.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<AttachmentNotAttached>? AttachmentsNotAttached { get; init; }
}

/// <summary>
/// One named document a Message was sent without (<see cref="SendCommunicationResponse.AttachmentsNotAttached"/>). The message
/// itself was sent; the client shows the file as not attached and keeps its upload so it can be sent again.
/// </summary>
public sealed record AttachmentNotAttached
{
    /// <summary>The message was sent but its record was not created, so no file could be attached to it. No longer emitted since the native Message sender (r4 task 022): a failed create now fails the send. Kept because clients still name it; task 023 removes it with the client wording.</summary>
    public const string MessageNotRecorded = "MESSAGE_NOT_RECORDED";

    /// <summary>The file could not be stored for an unexpected reason (logged with the correlation id).</summary>
    public const string NotStored = "ATTACHMENT_NOT_STORED";

    /// <summary>The <c>sprk_document</c> id the request named in <c>attachmentDocumentIds</c>.</summary>
    public required string DocumentId { get; init; }

    /// <summary>The file's name.</summary>
    public required string FileName { get; init; }

    /// <summary>
    /// Why the file was not attached: <see cref="MessageNotRecorded"/>, <see cref="NotStored"/>, <c>ATTACHMENT_DOWNLOAD_FAILED</c>
    /// (the source could not be read), or the code the attachment store refused it with (for example <c>ATTACHMENT_UPLOAD_FAILED</c>,
    /// <c>ATTACHMENT_TOO_LARGE</c>, an owner refusal code). Treat a code not listed here as "not attached".
    /// </summary>
    public required string Reason { get; init; }
}
