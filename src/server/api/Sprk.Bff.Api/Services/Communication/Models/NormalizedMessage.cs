using Sprk.Bff.Api.Models.Ai;

namespace Sprk.Bff.Api.Services.Communication.Models;

/// <summary>
/// Channel-agnostic normalized message envelope consumed by the Association Engine
/// (<see cref="Engine.IAssociationRung"/> rungs) and <see cref="ICommunicationEnrichmentService"/>.
/// Per ADR-045 / FR-09, the engine operates over THIS type only — never
/// <c>Microsoft.Graph.Message</c> or any channel-specific type. Channel messages are mapped to the
/// envelope exactly once, at the pipeline boundary (see
/// <see cref="Engine.GraphMessageNormalizer"/> for the Graph→envelope mapping).
/// </summary>
/// <remarks>
/// FR-09 fields: <c>direction, from, to[], cc[], subject, bodyText, bodyHtml, internetMessageId,
/// inReplyTo, references[], conversationId, sentAt, attachments[]</c>. Finalized in task 011.
/// </remarks>
public sealed record NormalizedMessage
{
    /// <summary>Direction of the communication (inbound vs outbound).</summary>
    public required CommunicationDirection Direction { get; init; }

    /// <summary>Sender address (single).</summary>
    public string? From { get; init; }

    /// <summary>To recipients.</summary>
    public IReadOnlyList<string> To { get; init; } = Array.Empty<string>();

    /// <summary>Cc recipients.</summary>
    public IReadOnlyList<string> Cc { get; init; } = Array.Empty<string>();

    /// <summary>
    /// Bcc recipients. Populated on the inbound capture path from the Graph message's
    /// <c>bccRecipients</c> (requested in the capture <c>$select</c> and mapped once at the boundary in
    /// <see cref="Engine.GraphMessageNormalizer"/>). Feeds the recipient-alias rung (FR-A2): a per-record
    /// intake address (e.g. <c>matter-12345@</c>) is commonly delivered by an Exchange mail-flow rule that
    /// Bcc's the alias, so Bcc-only delivery MUST associate deterministically.
    /// </summary>
    public IReadOnlyList<string> Bcc { get; init; } = Array.Empty<string>();

    /// <summary>Subject line.</summary>
    public string? Subject { get; init; }

    /// <summary>Plain-text body (channel-normalized).</summary>
    public string? BodyText { get; init; }

    /// <summary>HTML body when available.</summary>
    public string? BodyHtml { get; init; }

    /// <summary>RFC-2822 Internet-Message-Id of this message (when known).</summary>
    public string? InternetMessageId { get; init; }

    /// <summary>
    /// RFC-2822 In-Reply-To header (parent message id) — feeds the thread-continuity rung.
    /// On the inbound path this is read from the Graph message's internet headers at the boundary,
    /// NOT via a second Graph round-trip inside a rung.
    /// </summary>
    public string? InReplyTo { get; init; }

    /// <summary>RFC-2822 References chain (ordered oldest→newest) — feeds the thread-continuity rung.</summary>
    public IReadOnlyList<string> References { get; init; } = Array.Empty<string>();

    /// <summary>Channel conversation/thread id (e.g. Graph <c>conversationId</c>).</summary>
    public string? ConversationId { get; init; }

    /// <summary>When the message was sent/received (UTC).</summary>
    public DateTimeOffset? SentAt { get; init; }

    /// <summary>Attachment descriptors (metadata; see <see cref="NormalizedAttachment"/>).</summary>
    public IReadOnlyList<NormalizedAttachment> Attachments { get; init; } = Array.Empty<NormalizedAttachment>();

    /// <summary>
    /// Extracted plain text from the message's attachments (bounded), used as an additional MATCH signal by the
    /// Association Engine's record-name/number + semantic rungs (email-r4 Phase 2 — owner spec: "if an email
    /// subject OR body OR attachment text matches a record, flag the association"). Populated at the inbound
    /// pipeline boundary (<c>IncomingCommunicationProcessor</c>) via <c>ITextExtractor</c> over supported
    /// attachment types; null when there are no attachments, extraction is disabled, or extraction yielded no
    /// text. The metadata-only <see cref="Attachments"/> descriptors are unchanged (ADR-045: rungs still do not
    /// read attachment bytes themselves).
    /// </summary>
    public string? AttachmentText { get; init; }

    /// <summary>
    /// Per-attachment extracted text with page structure — the machine-verifiable counterpart to the flat
    /// <see cref="AttachmentText"/> blob. ADDITIVE (email-communication-intelligence-r1 task 041 / FR-13):
    /// <see cref="AttachmentText"/> is UNCHANGED (the same bounded concatenation the deterministic rungs +
    /// <c>CitationVerifier</c> already read); this list additionally retains WHICH attachment each span came
    /// from and its page layout, so the attachment-grounded action extractor can produce a machine-verified
    /// "cited to THIS attachment, page N" locator (locate the verbatim cited span in a specific attachment's
    /// specific page) instead of a model-asserted one. Populated only on the inbound capture path
    /// (<c>IncomingCommunicationProcessor.AddAttachmentTextAsync</c>) where attachment bytes are extracted;
    /// empty on the stored-record reconstruction path (<c>CommunicationService.ReconstructEnvelopeAsync</c>
    /// does not re-extract) and the messaging path — the FR-13 extraction step then simply finds no flagged
    /// attachments and no-ops (best-effort, NFR-04).
    /// </summary>
    public IReadOnlyList<AttachmentExtractedText> AttachmentTexts { get; init; } = Array.Empty<AttachmentExtractedText>();

    /// <summary>
    /// Part of what the Association Engine matches on is missing from this envelope: the text of an attachment failed or was not read, or the
    /// reply headers were not given (intake-pipeline-r1 task 040). The association trail then starts as
    /// <see cref="Engine.AssociationProvenance.Incomplete"/>.
    /// </summary>
    public bool MatchSurfaceIncomplete { get; init; }

    /// <summary>
    /// #4448: true when a person saved this email from Outlook and it may be one they sent themselves (their own address is its sender,
    /// or that could not be read). It is stored as Incoming like every saved email, but a task found in it waits for approval, as in
    /// any sent message.
    /// </summary>
    public bool MayBeSentBySaver { get; init; }
}

/// <summary>
/// One attachment's extracted text, retaining the attachment identity and page structure the flat
/// <see cref="NormalizedMessage.AttachmentText"/> concatenation discards. ADDITIVE (task 041 / FR-13).
/// </summary>
/// <param name="FileName">Attachment file name (the stable join key present at extraction time and on the
/// child <c>sprk_document</c>).</param>
/// <param name="DocumentId">The child <c>sprk_document</c> id when known at extraction time; otherwise null
/// (the document record may be created later in the pipeline). The FileName remains the human-facing locator.</param>
/// <param name="FullText">This attachment's full extracted text (bounded) — the exact per-attachment slice
/// that contributes to <see cref="NormalizedMessage.AttachmentText"/>. Used for attachment-scoped verbatim
/// citation verification (NFR-06).</param>
/// <param name="Pages">Per-page text when the extractor reported page structure (PDFs / Office docs via
/// Document Intelligence); empty for single-blob attachment types (e.g. plain text). Used to code-derive the
/// page number of a verified cited span.</param>
public sealed record AttachmentExtractedText(
    string FileName,
    Guid? DocumentId,
    string FullText,
    IReadOnlyList<ExtractedPage> Pages);

/// <summary>
/// Attachment descriptor on the normalized envelope. Carries the metadata the deterministic rungs
/// (0–3) need to reason about attachments WITHOUT loading content into memory eagerly. The
/// structural-detector rung (rung 3, task 014) resolves content on demand from the SPE drive/item
/// via the existing document pipeline — it does not read bytes off this descriptor.
/// </summary>
public sealed record NormalizedAttachment
{
    /// <summary>File name including extension.</summary>
    public string? Name { get; init; }

    /// <summary>MIME content type when known.</summary>
    public string? ContentType { get; init; }

    /// <summary>Size in bytes when known.</summary>
    public long? SizeBytes { get; init; }

    /// <summary>True when the attachment is inline (e.g. an embedded signature image) rather than a real file part.</summary>
    public bool IsInline { get; init; }
}
