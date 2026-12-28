using System.ComponentModel.DataAnnotations;

namespace Sprk.Bff.Api.Services.Communication.Models;

/// <summary>
/// Request DTO for POST /api/communications/send.
/// </summary>
public sealed record SendCommunicationRequest
{
    /// <summary>
    /// Recipient email addresses (required, at least one).
    /// </summary>
    [Required]
    [MinLength(1, ErrorMessage = "At least one recipient is required.")]
    public required string[] To { get; init; }

    /// <summary>
    /// CC recipient email addresses (optional).
    /// </summary>
    public string[]? Cc { get; init; }

    /// <summary>
    /// BCC recipient email addresses (optional).
    /// </summary>
    public string[]? Bcc { get; init; }

    /// <summary>
    /// Email subject line (required).
    /// </summary>
    [Required]
    public required string Subject { get; init; }

    /// <summary>
    /// Email body content (required).
    /// </summary>
    [Required]
    public required string Body { get; init; }

    /// <summary>
    /// Body content format. Defaults to HTML.
    /// </summary>
    public BodyFormat BodyFormat { get; init; } = BodyFormat.HTML;

    /// <summary>
    /// Sender mailbox address. If null, the default approved sender is used.
    /// Must match an entry in the approved senders list.
    /// </summary>
    public string? FromMailbox { get; init; }

    /// <summary>
    /// Communication type. Defaults to Email.
    /// </summary>
    public CommunicationType CommunicationType { get; init; } = CommunicationType.Email;

    /// <summary>
    /// Entity associations for this communication (optional).
    /// Links the communication record to Dataverse entities (Matter, Project, Organization, etc.).
    /// </summary>
    public CommunicationAssociation[]? Associations { get; init; }

    /// <summary>
    /// Caller-provided correlation ID for tracing (optional).
    /// </summary>
    public string? CorrelationId { get; init; }

    /// <summary>
    /// Determines how the email is sent.
    /// SharedMailbox (default): sends via app-only auth through the approved shared mailbox.
    /// User: sends as the authenticated user via OBO (On-Behalf-Of) flow.
    /// </summary>
    public SendMode SendMode { get; init; } = SendMode.SharedMailbox;

    /// <summary>
    /// Whether to archive the sent email as .eml in SharePoint Embedded.
    /// Default false. Ontology task 177 (D-217): an email whose created communication is filed to a record is archived
    /// whatever this says (<c>CommunicationService.ShouldArchiveOutgoing</c>); this flag still opts a record-less send in.
    /// </summary>
    public bool ArchiveToSpe { get; init; } = false;

    /// <summary>
    /// Optional array of Dataverse <c>sprk_document</c> record GUIDs to attach.
    /// These are DMS <b>Document record</b> IDs — NOT raw SPE driveItem/File IDs. The server
    /// resolves each Document to its associated SPE File via the record's
    /// <c>sprk_graphdriveid</c> + <c>sprk_graphitemid</c>, downloads it, and includes it as a
    /// base64 <c>FileAttachment</c> in the Graph sendMail payload. Max 150 attachments, 35 MB total.
    /// Email attachments are always tracked Documents in Spaarke's DMS (see ADR-045); the field
    /// name is accurate — do not rename to "DriveItemIds".
    /// </summary>
    public string[]? AttachmentDocumentIds { get; init; }

    /// <summary>
    /// Spaarke-intake-pipeline-r1 task 043: the file version to attach for each entry of <see cref="AttachmentDocumentIds"/>, in the
    /// same order, or <c>null</c> to attach the current files (the default; every other send is unchanged). Shared-mailbox email only;
    /// every entry names its document, a version id and a drive item id. Anything else is refused before anything is sent. The
    /// attachment size limit also applies to the bytes read. Internal and
    /// <see cref="System.Text.Json.Serialization.JsonIgnoreAttribute"/>: server code sets it, a request body never can.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    internal IReadOnlyList<CommunicationPostSendAttachment>? PinnedAttachments { get; init; }

    /// <summary>
    /// For reply/forward sends: the parent message's RFC-2822 <c>Internet-Message-Id</c> (Email) or the
    /// parent message's <c>sprk_communication</c> id (Message — task 062). When provided, it is stamped
    /// onto <c>sprk_communication.sprk_inreplyto</c> to preserve reply-thread continuity (feeds the W1
    /// thread-continuity association rung for Email; a display/threading hint for Message). Optional.
    /// </summary>
    public string? InReplyToMessageId { get; init; }

    /// <summary>
    /// Reply / Reply All / Forward regarding inheritance (UAT R4 D12-1 / task 124): the SOURCE
    /// (parent) <c>sprk_communication</c> id the new draft is composed from. When provided, the
    /// create path copies ALL populated <c>sprk_regarding*</c> typed lookups (per
    /// <see cref="Engine.RegardingFieldMap.AllRegardingFields"/>) plus the denormalized regarding
    /// pointer (id/type/name/url + count) from that source onto the new record — a DIRECT COPY
    /// (true inheritance), never a re-run of the Association Engine. Additive: only populated source
    /// fields are set; a sibling regarding field is never cleared. Best-effort / non-fatal — an
    /// inheritance-read failure never fails the send. Optional; only reply/forward set it.
    /// </summary>
    public Guid? InheritRegardingFromCommunicationId { get; init; }

    /// <summary>
    /// R1 "respond into the current thread" target (FR-12, task 062): the target
    /// <c>sprk_communicationthread</c> record id. When provided on a <see cref="Models.CommunicationType.Message"/>
    /// send, the outbound thread-resolution step stamps <c>sprk_communication.sprk_communicationthread</c>
    /// directly to this id instead of running the thread find-or-create resolver (<c>ThreadResolver</c> /
    /// <c>MessagingThreadKeyStrategy</c>). R1 has no live channel (design §6.2/§8.5): the polling timeline
    /// reads persisted <c>sprk_communication</c> rows grouped by this lookup, so "respond into the thread"
    /// is satisfied by the Dataverse stamp alone — thread-session reuse (posting into the SAME provider chat
    /// thread for live delivery) is explicitly out of scope for R1 (deferred to R2). Also honored on Email
    /// sends (R3 FR-19): the outbound resolver pins the email to this thread (<c>AssignExplicitThreadAsync</c>)
    /// instead of find-or-create — same send path, not a new branch. When the request carries no association of its own, the
    /// new row inherits the thread's typed regarding lookup (task 065 fix round 2) so the record's external read sees it. Optional.
    /// </summary>
    public Guid? ThreadId { get; init; }

    /// <summary>
    /// The sender's "Internal only" choice (spaarke-SPA-external-access-platform-r3 task 065, owner 2026-10-13, fix round 2
    /// 2026-10-14). The persisted <c>sprk_communication.sprk_isinternalonly</c> is ALWAYS written explicitly, for every
    /// communication type: this value when present, otherwise <c>false</c> (a filed email or message is partner-visible by
    /// default). The one exception is a send into a <see cref="ThreadId"/> that is not explicitly Open: a Private or
    /// unreadable thread is ALWAYS written <c>true</c>, even when this value is <c>false</c>, so no client toggle can
    /// publish a Private-thread item to partners. An explicitly Open thread keeps this value, else <c>false</c>. The
    /// external read hides a row whose flag is unset, so an implicit value would hide every message from external
    /// participants. Optional.
    /// </summary>
    public bool? IsInternalOnly { get; init; }

    /// <summary>
    /// fm task 056 (private messages in a record's context): the one core record a private message is about, or <c>null</c> for
    /// every other send (the default; every other send is unchanged). Valid only on a <see cref="Models.CommunicationType.Message"/>
    /// send into the caller's own strict 1:1 Direct thread (<see cref="ThreadId"/>), with no To/Cc/Bcc, no
    /// <see cref="Associations"/>, no <see cref="InheritRegardingFromCommunicationId"/> and no reply into another thread; anything
    /// else is a 400. The message stays a Direct message of that pair: the reference decides where it is shown to the two
    /// participants, never who reads it. Both participants must hold Read on the record before anything is sent
    /// (<c>Access.PrivateMessageSendGate</c>). Optional.
    /// </summary>
    public PrivateMessageContext? PrivateContext { get; init; }

    /// <summary>
    /// Task 185 (owner round 98 Q4): the system-mail (secret-bearing) send option, or <c>null</c> for a normal send (the
    /// default; every other send is unchanged). See <see cref="SystemMailOptions"/>. Internal and <see cref="System.Text.Json.Serialization.JsonIgnoreAttribute"/>:
    /// server code sets it, a request body never can.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    internal SystemMailOptions? SystemMail { get; init; }

    /// <summary>
    /// Ebilling-r1 task 151c-1a (EB-D-182 (1)): the server-only options of a send-as-user email, or <c>null</c> for a normal send (the
    /// default; every other send is unchanged). See <see cref="ServerSendOptions"/>. Internal and
    /// <see cref="System.Text.Json.Serialization.JsonIgnoreAttribute"/>: server code sets it, a request body never can.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    internal ServerSendOptions? ServerSend { get; init; }

    /// <summary>
    /// Spaarke-intake-pipeline-r1 task 006 (uac-r2): when true, <see cref="InReplyToMessageId"/> was set by server code (the intake
    /// return, which replies on its run's own inbound message), not taken from a request body. Shared-mailbox email only, with a
    /// non-blank <see cref="InReplyToMessageId"/>; any other send is refused before anything is sent. The reply-parent access check
    /// (the caller must be able to read the parent's <c>sprk_communication</c>) is skipped for it. False for every other send (the
    /// default). Internal and <see cref="System.Text.Json.Serialization.JsonIgnoreAttribute"/>: server code sets it, a request body
    /// never can.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool ReplyParentSetByServer { get; init; }

    /// <summary>
    /// Ontology task 176 (D-216; review round 2 item 7): when the send's find-or-create step CREATES the email's thread, it is
    /// created Private (<see cref="ThreadResolutionRequest.CreatePrivate"/>), so a follow-up posted into it with the composer's
    /// External default is still stored internal-only. Only the budget inquiry send sets it (<c>InquiryEmailSender.Build</c>).
    /// No effect on a send into an existing thread. Internal and <see cref="System.Text.Json.Serialization.JsonIgnoreAttribute"/>:
    /// server code sets it, a request body never can.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool CreateThreadPrivate { get; init; }

    /// <summary>
    /// DI-195 (#3617): the Reply-To addresses of the message, or <c>null</c> for a normal send (the default; every other send is
    /// unchanged and carries no Reply-To). Set by the budget inquiry send when the signed-in sender's own mailbox is not one Spaarke
    /// polls, so a reply also reaches one that is. Internal and <see cref="System.Text.Json.Serialization.JsonIgnoreAttribute"/>:
    /// server code sets it, a request body never can.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    internal IReadOnlyList<string>? ReplyTo { get; init; }

    /// <summary>
    /// ISS-010 part E (#3184; spaarkeai-mcp-bff-api-r1 spec ADR Tensions, ADR-052 row): the work after a successful send (thread,
    /// .eml archive, enrichment, participant index, communication-arrived) runs in the queued <c>CommunicationPostSend</c> job
    /// instead of in the request. The send, the <c>sprk_communication</c> create, the Internet-Message-Id stamp, the archive opt-in
    /// read and the attachment rows stay inline, and the job is queued after the attachment rows exist. Set by the decision senders
    /// (Assign Task, the budget inquiry, the decision's send-email / send-reminder) and, since bff-performance-r1 task 021 (FR-01), by
    /// <c>POST /api/communications/send</c> for every email (with <see cref="ResolveThreadInline"/>) and (#4504) every Message, whose job
    /// runs its enrichment and communication-arrived alone: all its other steps decide the answer, so they stay inline. Never with system
    /// mail or server-send options (refused before anything is sent): a server send's in-memory attachments have no document whose
    /// version the job could read, so those sends keep their tail inline. Internal and
    /// <see cref="System.Text.Json.Serialization.JsonIgnoreAttribute"/>: server code sets it, a request body never can.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool DeferPostSend { get; init; }

    /// <summary>
    /// bff-performance-r1 task 021 (FR-01): with <see cref="DeferPostSend"/>, the thread step (resolve or create, or stamp the named
    /// <see cref="ThreadId"/>) runs in the request before the rest of the tail is queued, so the sent message is on its record's
    /// timeline when the response returns (a message with no thread is not listed there). Set by <c>POST /api/communications/send</c>;
    /// the decision senders leave it off, so their job resolves the thread as before. Without <see cref="DeferPostSend"/> it changes
    /// nothing (the thread step is inline anyway). Internal and <see cref="System.Text.Json.Serialization.JsonIgnoreAttribute"/>:
    /// server code sets it, a request body never can.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool ResolveThreadInline { get; init; }

    /// <summary>
    /// bff-performance-r1 task 010 (FR-06): the request's business-unit and team configuration answers
    /// (<see cref="Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache.ForRequest"/>), set by <c>POST /api/communications/send</c>
    /// only, as <c>ChildRecordEndpoints</c> sets <c>RecordCreationRequest.OwnerConfigurationReads</c>. The send's owner questions in
    /// the request (the communication, its thread, its attachment rows, and the .eml when the job cannot be queued) read the Secure
    /// Record business unit, the Secure Record owner team and a business unit's default owner team once each; only a found answer is
    /// kept. Configuration only: never a caller-access answer. <see langword="null"/>: every question reads, as before. Internal and
    /// <see cref="System.Text.Json.Serialization.JsonIgnoreAttribute"/>: server code sets it, a request body never can.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    internal Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache? OwnerConfigurationReads { get; init; }
}

/// <summary>
/// fm task 056: the record a private message is about (<see cref="SendCommunicationRequest.PrivateContext"/>). JSON
/// <c>{ "entityType": "sprk_matter", "id": "…" }</c>.
/// </summary>
public sealed record PrivateMessageContext
{
    /// <summary>The record's table: <c>sprk_matter</c>, <c>sprk_project</c> or <c>sprk_workassignment</c>. Anything else is a 400.</summary>
    public string? EntityType { get; init; }

    /// <summary>The record's id. An empty id is a 400.</summary>
    public Guid Id { get; init; }
}
