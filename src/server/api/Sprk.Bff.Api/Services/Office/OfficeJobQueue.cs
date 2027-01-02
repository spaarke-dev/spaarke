using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Workers.Office;
using Sprk.Bff.Api.Workers.Office.Messages;

namespace Sprk.Bff.Api.Services.Office;

/// <summary>
/// Handles Service Bus message queuing for Office upload finalization jobs.
/// Extracted from OfficeService to enforce single responsibility.
/// </summary>
public class OfficeJobQueue
{
    private readonly ServiceBusSenderCache _senderCache;
    private readonly ServiceBusOptions _serviceBusOptions;
    private readonly ILogger<OfficeJobQueue> _logger;

    // Queue names for Office workers
    private const string UploadFinalizationQueueName = "office-upload-finalization";

    /// <param name="senderCache">
    /// The shared sender cache (the container supplies it). Null builds a private cache over <paramref name="serviceBusClient"/>
    /// (standalone construction in unit tests).
    /// </param>
    public OfficeJobQueue(
        ServiceBusClient serviceBusClient,
        IOptions<ServiceBusOptions> serviceBusOptions,
        ILogger<OfficeJobQueue> logger,
        ServiceBusSenderCache? senderCache = null)
    {
        _senderCache = senderCache ?? new ServiceBusSenderCache(serviceBusClient);
        _serviceBusOptions = serviceBusOptions.Value;
        _logger = logger;
    }

    /// <summary>
    /// #4858: the message key of save job <paramref name="jobId"/>, and of no other save. The worker skips every message whose key it
    /// finished in the last 7 days, so a key shared by two saves (the save's own idempotency key names neither the person nor
    /// the single save) loses the second one's work. A retry or a second delivery is the same job, so it keeps the key.
    /// </summary>
    internal static string MessageKey(Guid jobId) => $"office-save|{jobId:N}";

    /// <summary>
    /// Queues a job to the Service Bus for background processing, under its own <see cref="MessageKey"/>.
    /// </summary>
    /// <param name="isVersionSave">Task 029: true only on the version-save path. Stamps
    /// <see cref="UploadFinalizationPayload.VersionSaveJobId"/> with <paramref name="jobId"/> so the worker refreshes the
    /// profile and index for this version. False leaves the payload exactly as before (the property is omitted).</param>
    /// <param name="owningTeamId">Task 080: the owner team <c>SaveAsync</c> resolved for this save's document, handed
    /// on so the worker's attachment children get the same one. Null for a version save (omitted from the payload).</param>
    /// <param name="relatedCommunicationId">Task 130: the communication the save's email-derived document was created
    /// linked to, handed on so the worker creates every attachment child linked to it. Null for a Document save, and for
    /// an email-derived save whose document was created Restricted — the worker then creates its children Restricted.</param>
    /// <param name="attachmentsOnly">Task 138: a re-save that adds the not-yet-saved attachments of the email already saved
    /// as <paramref name="documentId"/> (<see cref="UploadFinalizationPayload.AttachmentsOnly"/>).</param>
    /// <param name="emailFilingDecision">Task 155c: what the Outlook email save decided for its <c>.eml</c> under the communication
    /// (<see cref="UploadFinalizationPayload.EmailFilingDecision"/>), so the worker's documents for the save take it. Null for every
    /// other save (omitted from the payload).</param>
    /// <param name="besideArchivedEml">Task 171: <see cref="UploadFinalizationPayload.BesideArchivedEml"/>.</param>
    public async Task QueueUploadFinalizationAsync(
        Guid jobId,
        string correlationId,
        string userId,
        SaveRequest request,
        string driveId,
        string itemId,
        string fileName,
        long fileSize,
        Guid documentId,
        bool isVersionSave,
        Guid? owningTeamId,
        CancellationToken cancellationToken,
        Guid? createdByPersonId = null,
        Guid? relatedCommunicationId = null,
        bool attachmentsOnly = false,
        EmailFilingDecisionPayload? emailFilingDecision = null,
        bool besideArchivedEml = false)
    {
        _logger.LogDebug(
            "Queueing upload finalization job {JobId} for {ContentType}",
            jobId,
            request.ContentType);

        // Build the payload for the worker
        var payload = new UploadFinalizationPayload
        {
            ContentType = request.ContentType,
            AssociationType = request.TargetEntity?.EntityType,
            AssociationId = request.TargetEntity?.EntityId,
            ContainerId = driveId, // Use resolved drive ID
            TempFileLocation = $"spe://{driveId}/{itemId}", // Reference the already-uploaded SPE file
            FileName = fileName,
            FileSize = fileSize,
            MimeType = GetMimeType(request),
            TriggerAiProcessing = request.TriggerAiProcessing,
            EmailMetadata = request.ContentType == SaveContentType.Email && request.Email != null
                ? new EmailArtifactPayload
                {
                    // Task 121: the same stored message id as the document row (OfficeDocumentPersistence).
                    InternetMessageId = OfficeEmailEnricher.ResolveStoredMessageId(request.Email),
                    ConversationId = request.Email.ConversationId,
                    Subject = request.Email.Subject,
                    SenderEmail = request.Email.SenderEmail,
                    SenderName = request.Email.SenderName,
                    RecipientsJson = request.Email.Recipients != null
                        ? JsonSerializer.Serialize(request.Email.Recipients)
                        : null,
                    SentDate = request.Email.SentDate,
                    ReceivedDate = request.Email.ReceivedDate,
                    BodyPreview = request.Email.Body?[..Math.Min(request.Email.Body.Length, 500)],
                    // The Office add-in client sends SelectedAttachmentFileNames (not the
                    // separate Attachments array) to indicate the email's attachments — it is
                    // non-null whenever the email has attachments (undefined only when none;
                    // empty = "create no Documents"). Deriving HasAttachments from Attachments
                    // alone left it false for every add-in save, so ProcessEmailAttachmentsAsync
                    // (gated on HasAttachments) never ran and attachment child Documents were
                    // never created. Consider both signals.
                    HasAttachments = request.Email.Attachments?.Count > 0
                        || request.Email.SelectedAttachmentFileNames?.Count > 0
                        || request.Email.SelectedAttachments?.Count > 0
                        || request.Email.SelectedWithoutContent?.Count > 0,
                    Importance = 1, // Normal
                    SelectedAttachmentFileNames = request.Email.SelectedAttachmentFileNames,
                    // Task 145: the selection by name AND content when the request sends SelectedAttachments (each Office
                    // attachment id turned into the attachment's name and the SHA-256 of the bytes the .eml carries for it);
                    // null otherwise, and the worker selects by SelectedAttachmentFileNames as before.
                    SelectedAttachments = EmailAttachmentAddPlanner.ResolveRequestPicks(request.Email),
                    SelectedWithoutContent = request.Email.SelectedWithoutContent is { Count: > 0 } lost ? lost : null,
                }
                : null,
            AttachmentMetadata = request.ContentType == SaveContentType.Attachment && request.Attachment != null
                ? new AttachmentArtifactPayload
                {
                    OutlookAttachmentId = request.Attachment.AttachmentId,
                    OriginalFileName = request.Attachment.FileName,
                    ContentType = request.Attachment.ContentType,
                    Size = request.Attachment.Size ?? 0,
                    IsInline = false
                }
                : null,
            AiOptions = request.AiOptions != null
                ? new AiProcessingOptions
                {
                    ProfileSummary = request.AiOptions.ProfileSummary,
                    RagIndex = request.AiOptions.RagIndex,
                    DeepAnalysis = request.AiOptions.DeepAnalysis
                }
                : new AiProcessingOptions
                {
                    ProfileSummary = request.TriggerAiProcessing,
                    RagIndex = request.TriggerAiProcessing,
                    DeepAnalysis = false
                },
            DocumentId = documentId,
            VersionSaveJobId = isVersionSave ? jobId : null,
            OwningTeamId = owningTeamId,
            CreatedByPersonId = createdByPersonId, // task 146 c1-r1 — carried with the team
            RelatedCommunicationId = relatedCommunicationId, // task 130 — the children's communication link
            AttachmentsOnly = attachmentsOnly, // task 138 — add missing attachments under the existing .eml only
            BesideArchivedEml = besideArchivedEml, // task 171 — decided again right before the worker stores
            EmailFilingDecision = emailFilingDecision, // task 155c — the .eml's filing, for the documents the worker creates
        };

        // Create the job message
        var message = new OfficeJobMessage
        {
            JobId = jobId,
            JobType = OfficeJobType.UploadFinalization,
            SubjectId = itemId,
            CorrelationId = correlationId,
            IdempotencyKey = MessageKey(jobId),
            Attempt = 1,
            MaxAttempts = 3,
            UserId = userId,
            Payload = JsonSerializer.SerializeToElement(payload)
        };

        // Send to Service Bus
        // The shared per-queue sender: the cache owns its lifetime, so it is not disposed here.
        var sender = _senderCache.Get(UploadFinalizationQueueName);

        var sbMessage = new ServiceBusMessage(JsonSerializer.Serialize(message))
        {
            MessageId = jobId.ToString(),
            CorrelationId = correlationId,
            ContentType = "application/json",
            Subject = OfficeJobType.UploadFinalization.ToString(),
            ApplicationProperties =
            {
                ["JobType"] = OfficeJobType.UploadFinalization.ToString(),
                ["Attempt"] = 1,
                ["UserId"] = userId,
                ["ContentType"] = request.ContentType.ToString()
            }
        };

        await sender.SendMessageAsync(sbMessage, cancellationToken);

        _logger.LogInformation(
            "Upload finalization job {JobId} queued to Service Bus for {ContentType}",
            jobId,
            request.ContentType);
    }

    /// <summary>
    /// Gets the MIME type for the save request content.
    /// </summary>
    public static string GetMimeType(SaveRequest request) => request.ContentType switch
    {
        SaveContentType.Email => "message/rfc822",
        SaveContentType.Attachment => request.Attachment?.ContentType ?? "application/octet-stream",
        SaveContentType.Document => request.Document?.ContentType ?? "application/octet-stream",
        _ => "application/octet-stream"
    };
}
