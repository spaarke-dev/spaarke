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

    /// <summary>
    /// Message sends only (messaging-communication-app-r4 task 022, owner 2026-12-11): the recipients the message did NOT reach, each
    /// with the reason, so the sender is told. Set for a message filed under no record that could not go into a 1:1 Direct thread: it
    /// is saved, only its sender can read it, and nobody is notified. Every other send leaves it out of the response (omitted, not
    /// <c>null</c>).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RecipientNotReached>? RecipientsNotReached { get; init; }
}

/// <summary>
/// One recipient a Message did not reach (<see cref="SendCommunicationResponse.RecipientsNotReached"/>). The message was saved and
/// its sender can read it; this person was not given access and was not notified. <see cref="Detail"/> is the text to show.
/// </summary>
public sealed record RecipientNotReached
{
    /// <summary>A message filed under no record reaches one person, and it named several.</summary>
    public const string SeveralRecipients = "SEVERAL_RECIPIENTS";

    /// <summary>The address is not an active Spaarke user (an external address, a disabled user, an application user).</summary>
    public const string NotASpaarkeUser = "NOT_A_SPAARKE_USER";

    /// <summary>The address belongs to more than one Spaarke user.</summary>
    public const string AmbiguousRecipient = "AMBIGUOUS_RECIPIENT";

    /// <summary>The Direct conversation with this person cannot take the message (for example, it is Private).</summary>
    public const string ConversationUnavailable = "CONVERSATION_UNAVAILABLE";

    /// <summary>A temporary fault stopped delivery to this person.</summary>
    public const string DeliveryFailed = "DELIVERY_FAILED";

    /// <summary>The recipient address as the request named it (normalized).</summary>
    public required string Address { get; init; }

    /// <summary>Why: one of the codes above. Treat a code not listed here as "not reached".</summary>
    public required string Reason { get; init; }

    /// <summary>The reason in words, for the sender.</summary>
    public required string Detail { get; init; }

    /// <summary>The public reason for a pair-routing reason (<c>CommunicationService.PairRoutingSkipReason</c>). Faults first: one of
    /// them also starts with the pair-thread prefix.</summary>
    internal static string ReasonFor(string pairRoutingReason) => pairRoutingReason switch
    {
        "not_one_address" => SeveralRecipients,
        "no_internal_user" or "recipient_disabled" or "recipient_application_user" or "recipient_missing" => NotASpaarkeUser,
        "ambiguous_address" => AmbiguousRecipient,
        "not_configured" or "recipient_unresolved" or "pair_thread_failed" or "pair_thread_unread" or "cancelled" => DeliveryFailed,
        _ when pairRoutingReason.StartsWith("pair_", StringComparison.Ordinal) => ConversationUnavailable,
        _ => DeliveryFailed,
    };

    internal static RecipientNotReached Of(string address, string reason) => new()
    {
        Address = address,
        Reason = reason,
        Detail = reason switch
        {
            SeveralRecipients => "A message that is not filed under a record reaches one person. To reach several people, file it under a record they can see, or send each person their own message.",
            NotASpaarkeUser => "This address does not belong to an active Spaarke user.",
            AmbiguousRecipient => "This address belongs to more than one Spaarke user, so the message could not be addressed to one of them.",
            ConversationUnavailable => "Your direct conversation with this person cannot take new messages (for example, it is private).",
            _ => "The message could not be delivered to this person because of a temporary problem. Try sending it again.",
        },
    };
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
