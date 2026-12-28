using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Workers.Office.Messages;

namespace Sprk.Bff.Api.Workers.Office;

/// <summary>
/// Background service that processes the office-indexing queue.
/// Wraps IndexingWorker to provide the queue consumer infrastructure.
/// </summary>
/// <remarks>
/// <para>
/// This hosted service:
/// 1. Listens on the office-indexing Service Bus queue
/// 2. Deserializes OfficeJobMessage
/// 3. Marks job as complete (actual indexing is optional per spec)
/// </para>
/// <para>
/// Per spec.md, RAG indexing is optional - if it fails or is skipped, the document
/// remains accessible but won't appear in AI search results.
/// </para>
/// <para>
/// TRACKED: GitHub #233 - Integrate with IndexingWorker.ProcessAsync() when FileIndexingService
/// is fully configured. For now, this stub completes the job immediately.
/// </para>
/// </remarks>
public class IndexingWorkerHostedService : BackgroundService
{
    private readonly ILogger<IndexingWorkerHostedService> _logger;
    private readonly ServiceBusClient _serviceBusClient;
    private readonly IJobStatusService _jobStatusService;
    private readonly IProcessingJobService _jobService;
    // IFileIndexingService is Scoped and this worker is a Singleton BackgroundService, so it is resolved per message from
    // _scopeFactory (task 041 review round 2 N1, as UploadFinalizationWorker does) rather than captured on the ctor.
    // ISearchIndexNameResolver (a Singleton) is resolved beside it. IDocumentDataverseService is a Singleton and stays injected.
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IDocumentDataverseService _documentService;
    private readonly ServiceBusOptions _serviceBusOptions;

    private const string QueueName = "office-indexing";
    private const int MaxConcurrentCalls = 5;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public IndexingWorkerHostedService(
        ILogger<IndexingWorkerHostedService> logger,
        ServiceBusClient serviceBusClient,
        IJobStatusService jobStatusService,
        IProcessingJobService jobService,
        IServiceScopeFactory scopeFactory,
        IDocumentDataverseService documentService,
        IOptions<ServiceBusOptions> serviceBusOptions)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _serviceBusClient = serviceBusClient ?? throw new ArgumentNullException(nameof(serviceBusClient));
        _jobStatusService = jobStatusService ?? throw new ArgumentNullException(nameof(jobStatusService));
        _jobService = jobService ?? throw new ArgumentNullException(nameof(jobService));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _documentService = documentService ?? throw new ArgumentNullException(nameof(documentService));
        _serviceBusOptions = serviceBusOptions?.Value ?? throw new ArgumentNullException(nameof(serviceBusOptions));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "IndexingWorkerHostedService starting, listening on queue {QueueName}",
            QueueName);

        var processor = _serviceBusClient.CreateProcessor(QueueName, new ServiceBusProcessorOptions
        {
            MaxConcurrentCalls = MaxConcurrentCalls,
            AutoCompleteMessages = false,
            MaxAutoLockRenewalDuration = TimeSpan.FromMinutes(10)
        });

        processor.ProcessMessageAsync += ProcessMessageAsync;
        processor.ProcessErrorAsync += ProcessErrorAsync;

        try
        {
            await processor.StartProcessingAsync(stoppingToken);
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            _logger.LogInformation("IndexingWorkerHostedService stopping gracefully");
        }
        finally
        {
            await processor.StopProcessingAsync();
            await processor.DisposeAsync();
        }
    }

    private async Task ProcessMessageAsync(ProcessMessageEventArgs args)
    {
        var messageBody = args.Message.Body.ToString();
        OfficeJobMessage? message = null;

        try
        {
            message = JsonSerializer.Deserialize<OfficeJobMessage>(messageBody, JsonOptions);
            if (message == null)
            {
                _logger.LogError("Failed to deserialize message, dead-lettering");
                await args.DeadLetterMessageAsync(
                    args.Message,
                    deadLetterReason: "InvalidMessage",
                    deadLetterErrorDescription: "Failed to deserialize message payload");
                return;
            }

            _logger.LogInformation(
                "Processing indexing job {JobId}, attempt {Attempt}/{MaxAttempts}",
                message.JobId,
                message.Attempt,
                message.MaxAttempts);

            // Parse payload to get DocumentId and file details
            var payload = ParsePayload(message.Payload);
            if (payload == null)
            {
                _logger.LogError("Invalid payload for indexing job {JobId}", message.JobId);
                await args.DeadLetterMessageAsync(
                    args.Message,
                    deadLetterReason: "InvalidPayload",
                    deadLetterErrorDescription: "Failed to deserialize indexing payload");
                return;
            }

            // Check if indexing is actually enabled
            if (!payload.RagIndex)
            {
                _logger.LogInformation(
                    "RAG indexing disabled for job {JobId}, skipping and completing",
                    message.JobId);
                await CompleteJobAsync(message.JobId, payload.DocumentId, args.CancellationToken);
                await args.CompleteMessageAsync(args.Message, args.CancellationToken);
                return;
            }

            _logger.LogInformation(
                "Starting RAG indexing for job {JobId}, document {DocumentId}",
                message.JobId,
                payload.DocumentId);

            try
            {
                // One scope per message for the Scoped services (review round 2 N1).
                using var scope = _scopeFactory.CreateScope();
                var fileIndexingService = scope.ServiceProvider.GetRequiredService<IFileIndexingService>();
                var searchIndexNameResolver = scope.ServiceProvider.GetRequiredService<ISearchIndexNameResolver>();

                // Build FileIndexRequest using the payload details. It names no index (task 041, FR-40): the file
                // lands in the content type's index; no record or business-unit index column is read.
                var indexRequest = new FileIndexRequest
                {
                    DriveId = payload.DriveId,
                    ItemId = payload.ItemId,
                    FileName = payload.FileName,
                    TenantId = payload.TenantId,
                    DocumentId = payload.DocumentId.ToString(),
                    Metadata = new Dictionary<string, string>
                    {
                        ["source"] = "OfficeAddIn",
                        ["jobId"] = message.JobId.ToString()
                    }
                };

                // Call FileIndexingService using app-only authentication.
                var result = await fileIndexingService.IndexFileAppOnlyAsync(indexRequest, args.CancellationToken);

                if (!result.Success && result.LeftoverChunksRemain)
                {
                    // Every new chunk is written; only chunks from an earlier index of the file could not be removed
                    // (GitHub #3304). This worker does not retry, so the document is recorded as indexed: search
                    // already answers from the new chunks.
                    _logger.LogWarning(
                        "RAG indexing for job {JobId} wrote {ChunksIndexed} chunks but left earlier chunks of the file in the index: {Error}",
                        message.JobId,
                        result.ChunksIndexed,
                        result.ErrorMessage);

                    if (payload.DocumentId != Guid.Empty)
                        await StampSearchIndexAsync(searchIndexNameResolver, payload.DocumentId.ToString(), args.CancellationToken);

                    await CompleteJobAsync(message.JobId, payload.DocumentId, args.CancellationToken);
                    await args.CompleteMessageAsync(args.Message, args.CancellationToken);
                    return;
                }

                if (!result.Success)
                {
                    // Per spec, indexing failures are not fatal - document remains accessible
                    _logger.LogWarning(
                        "RAG indexing failed for job {JobId} (non-fatal): {Error}",
                        message.JobId,
                        result.ErrorMessage);

                    // Still complete the job - indexing failure doesn't fail the entire save
                    await CompleteJobAsync(message.JobId, payload.DocumentId, args.CancellationToken);
                    await args.CompleteMessageAsync(args.Message, args.CancellationToken);
                    return;
                }

                if (result.Skipped)
                {
                    // Deliberately not indexed (E-Billing Output Files container, ebilling-r1 FR-16).
                    _logger.LogInformation(
                        "RAG indexing for job {JobId} skipped: the file is not indexed ({SkipReason})",
                        message.JobId,
                        result.SkipReason);
                }
                else
                {
                    _logger.LogInformation(
                        "RAG indexing succeeded for job {JobId}: {ChunksIndexed} chunks indexed in {Duration}",
                        message.JobId,
                        result.ChunksIndexed,
                        result.Duration);

                    if (payload.DocumentId != Guid.Empty)
                        await StampSearchIndexAsync(searchIndexNameResolver, payload.DocumentId.ToString(), args.CancellationToken);
                }

                await CompleteJobAsync(message.JobId, payload.DocumentId, args.CancellationToken);
                await args.CompleteMessageAsync(args.Message, args.CancellationToken);
            }
            catch (Exception ex)
            {
                // Per spec, indexing is optional - log error but don't fail the job
                _logger.LogError(
                    ex,
                    "Unhandled exception during indexing for job {JobId} (non-fatal)",
                    message.JobId);

                // Complete the job even though indexing failed
                await CompleteJobAsync(message.JobId, payload.DocumentId, args.CancellationToken);
                await args.CompleteMessageAsync(args.Message, args.CancellationToken);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Unhandled exception processing indexing message for job {JobId}",
                message?.JobId);

            await args.DeadLetterMessageAsync(
                args.Message,
                deadLetterReason: "UnhandledException",
                deadLetterErrorDescription: ex.Message);
        }
    }

    /// <summary>
    /// Task 041 (FR-40, AC3; review round 1 F1): stamp the index the file actually landed in, the single canonical default
    /// (<see cref="ISearchIndexNameResolver.GetDefaultIndexName"/>), as <c>RagIndexingJobHandler</c> does. A failed stamp is
    /// logged and never fails the job: indexing succeeded.
    /// </summary>
    private async Task StampSearchIndexAsync(ISearchIndexNameResolver searchIndexNameResolver, string documentId, CancellationToken ct)
    {
        try
        {
            var completedAt = DateTime.UtcNow;
            var stampedIndexName = searchIndexNameResolver.GetDefaultIndexName();
            var updateRequest = new UpdateDocumentRequest
            {
                // New canonical lifecycle marker (R3+)
                SearchIndexCompletedOn = completedAt,
                // Legacy dual-write (preserved during transition)
                SearchIndexed = true,
                SearchIndexedOn = completedAt,
                // Index routing (canonical single setting per FR-26)
                SearchIndexName = stampedIndexName
            };

            await _documentService.UpdateDocumentAsync(documentId, updateRequest, ct);

            _logger.LogInformation(
                "Updated Dataverse search index tracking for document {DocumentId}: SearchIndexCompletedOn={CompletedAt}, SearchIndexed=true (dual-write), IndexName={IndexName}",
                documentId, completedAt, stampedIndexName);
        }
        catch (Exception ex)
        {
            // Log but don't fail - indexing succeeded, Dataverse update is non-critical
            _logger.LogWarning(ex,
                "Failed to update Dataverse search index tracking for document {DocumentId}: {Error}. Indexing was successful.",
                documentId, ex.Message);
        }
    }

    private Task ProcessErrorAsync(ProcessErrorEventArgs args)
    {
        _logger.LogError(
            args.Exception,
            "Service Bus error on queue {QueueName}: {ErrorSource}",
            QueueName,
            args.ErrorSource);

        return Task.CompletedTask;
    }

    private static IndexingPayload? ParsePayload(JsonElement payload)
    {
        try
        {
            return payload.Deserialize<IndexingPayload>(JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private async Task CompleteJobAsync(Guid jobId, Guid documentId, CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "Completing indexing job {JobId}, document {DocumentId}",
            jobId,
            documentId);

        // Publish job completed via Redis for SSE
        var update = new JobStatusUpdate
        {
            JobId = jobId,
            UpdateType = JobStatusUpdateType.JobCompleted,
            Status = JobStatus.Completed,
            Progress = 100,
            CurrentPhase = "Complete",
            Result = new JobResult
            {
                Artifact = new CreatedArtifact
                {
                    Type = ArtifactType.Document,
                    Id = documentId
                }
            },
            Timestamp = DateTimeOffset.UtcNow
        };

        await _jobStatusService.PublishStatusUpdateAsync(update, cancellationToken);

        // Update Dataverse ProcessingJob record
        try
        {
            var updateRequest = new
            {
                Status = 2, // Completed
                Progress = 100,
                CurrentStage = "Complete",
                CompletedDate = DateTime.UtcNow
            };

            await _jobService.UpdateProcessingJobAsync(jobId, updateRequest, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Failed to update ProcessingJob {JobId} in Dataverse, continuing",
                jobId);
        }
    }
}

/// <summary>
/// Payload structure for indexing jobs.
/// </summary>
public record IndexingPayload
{
    public Guid DocumentId { get; init; }
    public string DriveId { get; init; } = string.Empty;
    public string ItemId { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public string TenantId { get; init; } = string.Empty;
    public bool ProfileSummary { get; init; }
    public bool RagIndex { get; init; }
    public bool DeepAnalysis { get; init; }
}
