using System.Text.Json;
using System.Text.Json.Serialization;
using Sprk.Bff.Api.Models.Office;

namespace Sprk.Bff.Api.Workers.Office.Messages;

/// <summary>
/// Base message for Office job processing.
/// Follows ADR-004 job contract schema.
/// </summary>
public record OfficeJobMessage
{
    /// <summary>
    /// Unique job identifier.
    /// </summary>
    public required Guid JobId { get; init; }

    /// <summary>
    /// Type of job (UploadFinalization, Profile, Indexing, DeepAnalysis).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public required OfficeJobType JobType { get; init; }

    /// <summary>
    /// Subject ID - typically the document or email artifact ID.
    /// </summary>
    public string? SubjectId { get; init; }

    /// <summary>
    /// Correlation ID for distributed tracing.
    /// </summary>
    public required string CorrelationId { get; init; }

    /// <summary>
    /// The key the job's worker recognizes work it already did by. One per job, kept by a retry: see
    /// <see cref="Sprk.Bff.Api.Services.Office.OfficeJobQueue.MessageKey"/> for a save.
    /// </summary>
    public required string IdempotencyKey { get; init; }

    /// <summary>
    /// Current attempt number (1-based).
    /// </summary>
    public int Attempt { get; init; } = 1;

    /// <summary>
    /// Maximum retry attempts.
    /// </summary>
    public int MaxAttempts { get; init; } = 3;

    /// <summary>
    /// #4868: how many times the broker has delivered this message (Service Bus <c>DeliveryCount</c>), set by the worker that received
    /// it. Not part of the message: a value in the body is not read, and a retry's message starts again at 1.
    /// </summary>
    [JsonIgnore]
    public int DeliveryCount { get; init; } = 1;

    /// <summary>
    /// #4868: an earlier run of this job may have done part of it: a later attempt, or this message delivered again.
    /// </summary>
    [JsonIgnore]
    public bool MayHaveRunBefore => Attempt > 1 || DeliveryCount > 1;

    /// <summary>
    /// User ID who initiated the job.
    /// </summary>
    public required string UserId { get; init; }

    /// <summary>
    /// Job-specific payload.
    /// </summary>
    public JsonElement Payload { get; init; }

    /// <summary>
    /// When the job was created.
    /// </summary>
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Payload for upload finalization jobs.
/// </summary>
public record UploadFinalizationPayload
{
    /// <summary>
    /// Type of content being uploaded.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public required SaveContentType ContentType { get; init; }

    /// <summary>
    /// Target association type (Matter, Project, Invoice, Account, Contact).
    /// Null if saving document without association.
    /// </summary>
    public string? AssociationType { get; init; }

    /// <summary>
    /// Target association entity ID.
    /// Null if saving document without association.
    /// </summary>
    public Guid? AssociationId { get; init; }

    /// <summary>
    /// Target container ID for SPE storage.
    /// </summary>
    public required string ContainerId { get; init; }

    // FolderPath DELETED 2026-08-28 alongside SaveRequest.FolderPath (stop minting SPE folders on upload
    // paths). Its only consumer was UploadFinalizationWorker's traditional-upload branch, which was
    // itself unreachable — see the deletion note in that file.

    /// <summary>
    /// Temporary file location. ALWAYS an <c>spe://{driveId}/{itemId}</c> reference to a file the
    /// synchronous save path has already uploaded — <c>OfficeJobQueue</c> is the sole producer of this
    /// payload and sets it unconditionally. See the reachability note in
    /// <see cref="Sprk.Bff.Api.Workers.Office.UploadFinalizationWorker"/>.
    /// </summary>
    public required string TempFileLocation { get; init; }

    /// <summary>
    /// Original filename.
    /// </summary>
    public required string FileName { get; init; }

    /// <summary>
    /// File size in bytes.
    /// </summary>
    public long FileSize { get; init; }

    /// <summary>
    /// MIME content type of the file.
    /// </summary>
    public string? MimeType { get; init; }

    /// <summary>
    /// Email metadata (for email saves).
    /// </summary>
    public EmailArtifactPayload? EmailMetadata { get; init; }

    /// <summary>
    /// Attachment metadata (for attachment saves).
    /// </summary>
    public AttachmentArtifactPayload? AttachmentMetadata { get; init; }

    /// <summary>
    /// Whether to trigger AI processing after upload.
    /// </summary>
    public bool TriggerAiProcessing { get; init; } = true;

    /// <summary>
    /// AI processing options.
    /// </summary>
    public AiProcessingOptions? AiOptions { get; init; }

    /// <summary>
    /// Document ID from Dataverse (sprk_document).
    /// When the file is uploaded directly to SPE by SaveAsync, this contains
    /// the Document record ID that was created. The worker should use this
    /// instead of creating a new Document record.
    /// </summary>
    public Guid? DocumentId { get; init; }

    /// <summary>
    /// Task 029 (spaarkeai-word-add-in-r1): set ONLY for a VERSION save (a Document save that wrote a new SPE
    /// version of an existing <c>sprk_document</c>), to that save's ProcessingJob id. The worker folds it into the
    /// profile and index idempotency keys so each saved version is re-profiled and re-indexed once.
    /// </summary>
    /// <remarks>
    /// <para><b>Why the save's job id and not a content hash.</b> It identifies the individual save: a Service Bus
    /// redelivery or retry of the same finalization message repeats it (so those still skip), while every new save
    /// has its own job — even one whose bytes repeat an earlier version (B, then A, then B refreshes three times),
    /// which no content hash can tell apart.</para>
    /// <para>Null for a first save and for every Email / Attachment save, and then omitted from the JSON, so their
    /// payloads and keys are byte-for-byte what they were.</para>
    /// </remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? VersionSaveJobId { get; init; }

    /// <summary>
    /// Task 080 (spaarkeai-word-add-in-r1, write-path invariant I-6): the business-unit DEFAULT OWNER TEAM that
    /// <c>SaveAsync</c> resolved for this save's document. The worker gives the SAME team to every document it
    /// creates for the save — an email's attachment children, and the fallback create — so a parent and its
    /// children land in the same business unit. (One transient exception: a message enqueued BEFORE this field
    /// existed has an app-owned parent, while its children are resolved to a team — for that deploy window only.)
    /// </summary>
    /// <remarks>
    /// Null for a version save (it creates no document) and for any message enqueued before this field existed;
    /// the worker then resolves the team itself from <see cref="AssociationType"/> / <see cref="AssociationId"/>
    /// and the message's user, through the same resolver. Omitted from the JSON when null, so a version save's
    /// payload is byte-for-byte what it was.
    /// </remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? OwningTeamId { get; init; }

    /// <summary>
    /// unified-access-control-r2 task 146 c1-r1 (owner round 13 item 9): the person who made the save, resolved by
    /// <c>SaveAsync</c> with <see cref="OwningTeamId"/> and carried with it, so every document the worker creates for the
    /// save records them as its creator person (<c>sprk_createdbyperson</c>) — the create is app-only. Null when the
    /// person could not be resolved, for a version save, and for a message enqueued before this field; the worker then
    /// resolves it from the message's user only when it resolves the team itself. Omitted from the JSON when null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? CreatedByPersonId { get; init; }

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 130 (#2126, UAC D7 T8): the <c>sprk_communication</c> the save's email-derived
    /// document (the <c>.eml</c>, or a single attachment) was created linked to. The worker creates every document it makes
    /// for an Email or Attachment save — the attachment children, and the fallback create — linked to the same one.
    /// </summary>
    /// <remarks>
    /// For an Email or Attachment save, null means the email could not be identified: the save's document was created
    /// with its own Access Permission = Restricted, and the worker creates its documents Restricted too. A message
    /// enqueued before this field existed reads the same way (fail closed). Ignored for a Document save. Omitted from the
    /// JSON when null.
    /// </remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? RelatedCommunicationId { get; init; }

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 138 (#2209): a re-save of an email ALREADY saved as the <c>.eml</c> document
    /// <see cref="DocumentId"/> that names attachments not yet saved under it. The worker creates only those attachment
    /// children (<see cref="EmailArtifactPayload.SelectedAttachmentFileNames"/>), skipping any the <c>.eml</c> already has,
    /// and nothing else: no fallback create, no email artifact, no profile or index of the <c>.eml</c>.
    /// </summary>
    /// <remarks>Omitted from the JSON when false, so every other message is byte-identical to before.</remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AttachmentsOnly { get; init; }

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 171: the save accepted this attachments-only add because Spaarke itself keeps the <c>.eml</c> in
    /// the shared email archive, so the archive must still be allowed when the worker asks again right before it stores
    /// (<c>RecordContainerResolver.MayStillStoreBesideEmlAsync</c>, asked before every store of attachments).
    /// </summary>
    /// <remarks>Omitted from the JSON when false, so every other message is byte-identical to before.</remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool BesideArchivedEml { get; init; }

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 155c (#3879): the filing and Access Permission the Outlook email save decided for its
    /// <c>.eml</c> under the communication <see cref="RelatedCommunicationId"/> (task 155b-2), carried so every document the worker
    /// creates for the save — each attachment child, and the fallback create — takes EXACTLY that decision. The worker never
    /// recomputes it.
    /// </summary>
    /// <remarks>
    /// Null for every save that decides none (a Word save, an attachment save, an add, a submission's .eml) and for a message
    /// enqueued before this field existed: the worker then creates its documents as before (the payload's association; linked,
    /// with no Access Permission written). Used only with a communication; ignored without one. Omitted from the JSON when null,
    /// so every other message is byte-identical to before.
    /// </remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EmailFilingDecisionPayload? EmailFilingDecision { get; init; }
}

/// <summary>
/// Task 155c: what an Outlook email save decided for its <c>.eml</c> under its communication C, as the job payload carries it
/// (<see cref="UploadFinalizationPayload.EmailFilingDecision"/>). Written only by <c>OfficeService.SaveAsync</c> (through
/// <c>EmailFilingAtCreate.ToPayload</c>) and read only by the worker (<c>EmailFilingAtCreate.FromPayload</c>).
/// </summary>
/// <remarks>Component Justification (CLAUDE.md §11): (1) Existing — <see cref="UploadFinalizationPayload.OwningTeamId"/> and
/// <see cref="UploadFinalizationPayload.RelatedCommunicationId"/> carry the save's owner and link the same way; the decision itself is
/// <c>EmailFilingAtCreate</c>, which holds an SDK <c>EntityReference</c> map and does not serialise. (2) Extension — this is that
/// decision in a serialisable shape beside them; nothing is decided again. (3) Cost of doing nothing — an email's attachment
/// documents are filed to the pane's pick with no Access Permission while its .eml is filed like its Resolved communication (owner
/// rule: an email and its documents are always filed alike), and a D3 .eml's provisional Restricted is not carried to them.</remarks>
public record EmailFilingDecisionPayload
{
    /// <summary>Which of the save's three outcomes this is.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public required EmailFilingDecisionOutcome Outcome { get; init; }

    /// <summary><see cref="EmailFilingDecisionOutcome.Filed"/>: C's filing as the <c>.eml</c>'s create wrote it, one entry per
    /// <c>sprk_document</c> lookup column (the primary in its direct column, the others in their related columns). Task 155e (F3):
    /// also on a <see cref="EmailFilingDecisionOutcome.Pick"/> written by an attachments add — the existing <c>.eml</c> row's own
    /// filing lookups, copied onto its new children; a first save's <see cref="EmailFilingDecisionOutcome.Pick"/> carries none.</summary>
    public IReadOnlyList<RecordLinkPayload>? Targets { get; init; }

    /// <summary>The decided Access Permission (<c>sprk_accesspermission</c>); null when none is written.</summary>
    public int? AccessPermission { get; init; }

    /// <summary>The record written with it (<c>sprk_accessinheritance</c>); null when none is written.</summary>
    public string? AccessRecord { get; init; }

    /// <summary><see cref="EmailFilingDecisionOutcome.Filed"/> only: C as the save's plan read it (its regarding lookups, pair and
    /// association status), so the create helper's after-create check of each new document compares against the same C as the
    /// <c>.eml</c>'s did.</summary>
    public CommunicationFilingSnapshotPayload? PlannedOn { get; init; }
}

/// <summary>Task 155c: the three outcomes of an Outlook email save's filing decision for its <c>.eml</c>.</summary>
public enum EmailFilingDecisionOutcome
{
    /// <summary>C is a Resolved email: the documents take C's filing, owner and Access Permission.</summary>
    Filed,

    /// <summary>Owner D3: the documents stay on the pane's pick, with the decided Access Permission. Task 155e (F3): an attachments
    /// add writes it with <see cref="EmailFilingDecisionPayload.Targets"/> — the existing <c>.eml</c>'s filing lookups and its Access
    /// Permission with its record, copied onto the new children (no plan of C, so no after-create step).</summary>
    Pick,

    /// <summary>Owner D3 with an Access Permission not decided: the documents stay on the pick, linked to C, provisional
    /// Restricted.</summary>
    Provisional,
}

/// <summary>Task 155c: one lookup column and the record it names.</summary>
public record RecordLinkPayload
{
    public required string Column { get; init; }

    public required string LogicalName { get; init; }

    public required Guid Id { get; init; }
}

/// <summary>Task 155c: the columns of C the create helper's after-create check compares (<c>CreateFiling.BindingOf</c>).</summary>
public record CommunicationFilingSnapshotPayload
{
    /// <summary>C's regarding lookups that hold a record.</summary>
    public IReadOnlyList<RecordLinkPayload> Regarding { get; init; } = Array.Empty<RecordLinkPayload>();

    /// <summary>C's <c>sprk_regardingrecordid</c> as stored.</summary>
    public string? PairId { get; init; }

    /// <summary>C's <c>sprk_associationstatus</c>.</summary>
    public int? AssociationStatus { get; init; }
}

/// <summary>
/// Email artifact payload for creating EmailArtifact record.
/// </summary>
public record EmailArtifactPayload
{
    /// <summary>
    /// Outlook message ID.
    /// </summary>
    public string? OutlookMessageId { get; init; }

    /// <summary>
    /// RFC 2822 Internet message ID.
    /// </summary>
    public string? InternetMessageId { get; init; }

    /// <summary>
    /// Conversation ID for threading.
    /// </summary>
    public string? ConversationId { get; init; }

    /// <summary>
    /// Email subject.
    /// </summary>
    public required string Subject { get; init; }

    /// <summary>
    /// Sender email address.
    /// </summary>
    public required string SenderEmail { get; init; }

    /// <summary>
    /// Sender display name.
    /// </summary>
    public string? SenderName { get; init; }

    /// <summary>
    /// Recipients as JSON (to, cc, bcc).
    /// </summary>
    public string? RecipientsJson { get; init; }

    /// <summary>
    /// When the email was sent.
    /// </summary>
    public DateTimeOffset? SentDate { get; init; }

    /// <summary>
    /// When the email was received.
    /// </summary>
    public DateTimeOffset? ReceivedDate { get; init; }

    /// <summary>
    /// Body preview (first 500 chars).
    /// </summary>
    public string? BodyPreview { get; init; }

    /// <summary>
    /// Whether the email has attachments.
    /// </summary>
    public bool HasAttachments { get; init; }

    /// <summary>
    /// Email importance level.
    /// </summary>
    public int Importance { get; init; } = 1; // Normal

    /// <summary>
    /// Selected attachment filenames to create as Documents.
    /// If null or empty, all attachments are created.
    /// </summary>
    public List<string>? SelectedAttachmentFileNames { get; init; }

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 145: the attachments to create as Documents, each by its name and (when the save knows
    /// them) the SHA-256 of its bytes, so two different attachments of one name can be told apart. When set, the worker
    /// selects by this list and not by <see cref="SelectedAttachmentFileNames"/> (an empty list selects none); a name that
    /// occurs once in the <c>.eml</c> is matched by name, a repeated name only by name AND hash.
    /// </summary>
    /// <remarks>Absent (every save that did not send <c>SelectedAttachments</c>, and every message queued before this field):
    /// the selection is <see cref="SelectedAttachmentFileNames"/>, as before. Omitted from the JSON when null.</remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<SelectedAttachmentPayload>? SelectedAttachments { get; init; }

    /// <summary>#4857: the names of ticked attachments the save could not tell apart or had no content for. None is in
    /// <see cref="SelectedAttachments"/>, and the worker reports them as not saved.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? SelectedWithoutContent { get; init; }
}

/// <summary>
/// Task 145: one attachment an email save selected: its file name and, when known, the lower-case hex SHA-256 of its bytes.
/// Never an Office attachment id (valid only within one request).
/// </summary>
public record SelectedAttachmentPayload
{
    /// <summary>The attachment's own file name, as in the <c>.eml</c>.</summary>
    public required string FileName { get; init; }

    /// <summary>The lower-case hex SHA-256 of its decoded bytes, or <see langword="null"/> when the save did not have them.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ContentSha256 { get; init; }
}

/// <summary>
/// Attachment artifact payload for creating AttachmentArtifact record.
/// </summary>
public record AttachmentArtifactPayload
{
    /// <summary>
    /// Outlook attachment ID.
    /// </summary>
    public required string OutlookAttachmentId { get; init; }

    /// <summary>
    /// Parent email artifact ID (if from an email).
    /// </summary>
    public Guid? EmailArtifactId { get; init; }

    /// <summary>
    /// Original filename.
    /// </summary>
    public required string OriginalFileName { get; init; }

    /// <summary>
    /// MIME content type.
    /// </summary>
    public string? ContentType { get; init; }

    /// <summary>
    /// File size in bytes.
    /// </summary>
    public long Size { get; init; }

    /// <summary>
    /// Whether this is an inline attachment.
    /// </summary>
    public bool IsInline { get; init; }
}

/// <summary>
/// AI processing options.
/// </summary>
public record AiProcessingOptions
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

    /// <summary>
    /// Whether to dispatch the Spaarke Insights Engine universal ingest pipeline
    /// (D-P7 + D-P8 — task 050) for this upload. Default <c>false</c> in Phase 1 so
    /// existing CRUD/Office upload flows are not changed by introducing the consumer;
    /// the D-P16 smoke test (task 070) flips this on for fixtures, and Phase 1.5+
    /// production rollout enables it after the per-document $0.10 cost cap +
    /// per-tenant monthly cap signoff (see
    /// <c>projects/ai-spaarke-insights-engine-r1/notes/cost-projection-d-p8.md</c>).
    /// </summary>
    /// <remarks>
    /// When set <c>true</c> alongside <see cref="OfficeJobMessage.JobType"/> =
    /// UploadFinalization with <see cref="UploadFinalizationPayload.TriggerAiProcessing"/>
    /// = <c>true</c>, <c>UploadFinalizationWorker.QueueNextStageAsync</c> additionally
    /// enqueues a <c>JobType = "InsightsUniversalIngest"</c> job to <c>sdap-jobs</c>.
    /// The job is routed to <c>InsightsIngestJobHandler</c> (Zone B per §3.5) which
    /// dispatches via <c>IInsightsAi.RunIngestAsync</c>. The existing
    /// <c>AppOnlyDocumentAnalysis</c> queue continues to fire unchanged regardless of
    /// this flag.
    /// </remarks>
    public bool InsightsIngest { get; init; }
}
