using System.Text.Json;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;

namespace Sprk.Bff.Api.Services.Ai.Nodes;

/// <summary>
/// Node executor that enqueues RAG semantic indexing jobs for documents.
/// Submits a background RagIndexing job via Service Bus (fire-and-forget),
/// allowing the playbook to trigger semantic indexing as part of its flow.
/// </summary>
/// <remarks>
/// <para>
/// Configuration from node.ConfigJson:
/// </para>
/// <code>
/// {
///   "source": "document",
///   "parentEntity": {
///     "entityType": "matter",
///     "entityId": "{{document.parentEntityId}}",
///     "entityName": "{{document.parentEntityName}}"
///   },
///   "metadata": { "category": "legal" }
/// }
/// </code>
/// <para>
/// The node reads DriveId/ItemId from DocumentContext.Metadata (populated by
/// AppOnlyAnalysisService or AnalysisOrchestrationService) and submits an
/// existing RagIndexingJobPayload to the background job queue.
/// </para>
/// <para>
/// The file always goes to the one configured index (<see cref="ISearchIndexNameResolver.GetDefaultIndexName"/>, FR-40), and
/// that is the name the node reports. An <c>indexName</c> in an older node's config is accepted and ignored (GitHub #2539).
/// </para>
/// </remarks>
public sealed class DeliverToIndexNodeExecutor : INodeExecutor
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly ITemplateEngine _templateEngine;
    private readonly JobSubmissionService _jobSubmissionService;
    private readonly ISearchIndexNameResolver _searchIndexNameResolver;
    private readonly ILogger<DeliverToIndexNodeExecutor> _logger;

    public DeliverToIndexNodeExecutor(
        ITemplateEngine templateEngine,
        JobSubmissionService jobSubmissionService,
        ISearchIndexNameResolver searchIndexNameResolver,
        ILogger<DeliverToIndexNodeExecutor> logger)
    {
        _templateEngine = templateEngine;
        _jobSubmissionService = jobSubmissionService;
        _searchIndexNameResolver = searchIndexNameResolver;
        _logger = logger;
    }

    /// <inheritdoc />
    public IReadOnlyList<ExecutorType> SupportedExecutorTypes { get; } = new[]
    {
        ExecutorType.DeliverToIndex
    };

    // R7 task 085 / FR-23 — typed config schema for Playbook Builder canvas.
    // Derived from DeliverToIndexNodeConfig: indexName (ignored, kept for older nodes), source (document/content),
    // contentVariable (required when source=content), metadata, parentEntity.
    private static readonly ExecutorConfigSchema ConfigSchemaInstance = new(
        ExecutorTypeName: nameof(ExecutorType.DeliverToIndex),
        ExecutorTypeValue: (int)ExecutorType.DeliverToIndex,
        Description: "Enqueues a RAG semantic indexing job via Service Bus (fire-and-forget). Reads Graph DriveId/ItemId from DocumentContext.Metadata.",
        Fields: new ConfigSchemaField[]
        {
            new(
                Name: "indexName",
                Type: SchemaFieldType.String,
                Required: false,
                Description: "Deprecated and ignored. Every file goes to the one configured AI Search index, which the node reports.",
                Default: null),
            new(
                Name: "source",
                Type: SchemaFieldType.Enum,
                Required: false,
                Description: "Indexing source. Defaults to 'document' (reads from context.Document). Use 'content' to index a string from a prior node output (requires contentVariable).",
                Default: "document",
                EnumValues: new[] { "document", "content" }),
            new(
                Name: "contentVariable",
                Type: SchemaFieldType.String,
                Required: false,
                Description: "When source='content': name of the upstream node OutputVariable carrying the text to index. Required for source='content'.",
                Default: null),
            new(
                Name: "parentEntity",
                Type: SchemaFieldType.Object,
                Required: false,
                Description: "Optional parent-entity scope: { entityType, entityId, entityName? }. All values support {{var}} substitution. Drives entity-scoped indexing for RAG filtering.",
                Default: null),
            new(
                Name: "metadata",
                Type: SchemaFieldType.Object,
                Required: false,
                Description: "Optional name→value string map written as index document metadata (e.g., { category: 'legal' }). Values support {{var}} substitution.",
                Default: null)
        });

    /// <inheritdoc />
    public ExecutorConfigSchema GetConfigSchema() => ConfigSchemaInstance;

    /// <inheritdoc />
    public NodeValidationResult Validate(NodeExecutionContext context)
    {
        var config = ParseConfig(context.Node.ConfigJson);
        if (config == null)
            return NodeValidationResult.Failure("DeliverToIndex node requires a JSON object in ConfigJson ({} is enough).");

        var errors = new List<string>();

        var source = string.IsNullOrWhiteSpace(config.Source) ? "document" : config.Source;

        if (source == "document" && context.Document == null)
            errors.Add("Document context is required when source is 'document'.");

        if (source == "content" && string.IsNullOrWhiteSpace(config.ContentVariable))
            errors.Add("'contentVariable' is required when source is 'content'.");

        return errors.Count > 0
            ? NodeValidationResult.Failure(errors.ToArray())
            : NodeValidationResult.Success();
    }

    /// <inheritdoc />
    public async Task<NodeOutput> ExecuteAsync(
        NodeExecutionContext context,
        CancellationToken cancellationToken)
    {
        var startedAt = DateTimeOffset.UtcNow;

        _logger.LogDebug(
            "Executing DeliverToIndex node {NodeId} ({NodeName})",
            context.Node.Id,
            context.Node.Name);

        try
        {
            var validation = Validate(context);
            if (!validation.IsValid)
            {
                return NodeOutput.Error(
                    context.Node.Id,
                    context.Node.OutputVariable,
                    string.Join("; ", validation.Errors),
                    NodeErrorCodes.ValidationFailed,
                    NodeExecutionMetrics.Timed(startedAt, DateTimeOffset.UtcNow));
            }

            var config = ParseConfig(context.Node.ConfigJson)!;

            // Build template context for variable resolution
            var templateContext = BuildTemplateContext(context);

            // The index the job writes to: the one configured index, never the node's own config (GitHub #2539).
            var indexName = _searchIndexNameResolver.GetDefaultIndexName();

            // Extract DriveId/ItemId from DocumentContext.Metadata
            var driveId = context.Document?.Metadata?.TryGetValue("GraphDriveId", out var driveVal) == true
                ? driveVal?.ToString() : null;
            var itemId = context.Document?.Metadata?.TryGetValue("GraphItemId", out var itemVal) == true
                ? itemVal?.ToString() : null;

            if (string.IsNullOrWhiteSpace(driveId) || string.IsNullOrWhiteSpace(itemId))
            {
                _logger.LogWarning(
                    "DeliverToIndex node {NodeId}: Missing GraphDriveId or GraphItemId in DocumentContext.Metadata",
                    context.Node.Id);

                return NodeOutput.Error(
                    context.Node.Id,
                    context.Node.OutputVariable,
                    "Cannot enqueue RAG indexing: GraphDriveId and GraphItemId are required in DocumentContext.Metadata.",
                    NodeErrorCodes.ValidationFailed,
                    NodeExecutionMetrics.Timed(startedAt, DateTimeOffset.UtcNow));
            }

            // Build parent entity context if configured
            ParentEntityContext? parentEntity = null;
            if (config.ParentEntity is { } pe &&
                !string.IsNullOrWhiteSpace(pe.EntityType) &&
                !string.IsNullOrWhiteSpace(pe.EntityId))
            {
                parentEntity = new ParentEntityContext(
                    ResolveTemplate(pe.EntityType, templateContext),
                    ResolveTemplate(pe.EntityId, templateContext),
                    ResolveTemplate(pe.EntityName ?? "", templateContext));
            }

            // Resolve metadata templates
            Dictionary<string, string>? resolvedMetadata = null;
            if (config.Metadata is { Count: > 0 })
            {
                resolvedMetadata = new Dictionary<string, string>();
                foreach (var (key, value) in config.Metadata)
                {
                    resolvedMetadata[key] = ResolveTemplate(value, templateContext);
                }
            }

            var fileName = context.Document?.FileName ?? "unknown";

            // Build the RagIndexing job payload
            var payload = new RagIndexingJobPayload
            {
                TenantId = context.TenantId,
                DriveId = driveId,
                ItemId = itemId,
                FileName = fileName,
                DocumentId = context.Document?.DocumentId.ToString(),
                Metadata = resolvedMetadata,
                ParentEntity = parentEntity,
                Source = "PlaybookNode",
                EnqueuedAt = DateTimeOffset.UtcNow,
            };

            // Build and submit the job contract
            var jobId = Guid.NewGuid();
            var job = new JobContract
            {
                JobId = jobId,
                JobType = RagIndexingJobHandler.JobTypeName,
                SubjectId = itemId,
                CorrelationId = context.RunId.ToString(),
                IdempotencyKey = $"rag-index-{driveId}-{itemId}",
                Attempt = 1,
                MaxAttempts = 3,
                Payload = JsonSerializer.SerializeToDocument(payload)
            };

            await _jobSubmissionService.SubmitJobAsync(job, cancellationToken);

            _logger.LogInformation(
                "DeliverToIndex node {NodeId} enqueued RAG indexing job {JobId} for {FileName} (index: {IndexName})",
                context.Node.Id,
                jobId,
                fileName,
                indexName);

            return NodeOutput.Ok(
                context.Node.Id,
                context.Node.OutputVariable,
                new { jobId, status = "queued", indexName, driveId, itemId },
                textContent: $"RAG indexing queued for {fileName} (index: {indexName})",
                metrics: NodeExecutionMetrics.Timed(startedAt, DateTimeOffset.UtcNow));
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "DeliverToIndex node {NodeId} failed: {ErrorMessage}",
                context.Node.Id,
                ex.Message);

            return NodeOutput.Error(
                context.Node.Id,
                context.Node.OutputVariable,
                $"Failed to enqueue RAG indexing job: {ex.Message}",
                NodeErrorCodes.InternalError,
                NodeExecutionMetrics.Timed(startedAt, DateTimeOffset.UtcNow));
        }
    }

    private string ResolveTemplate(string value, Dictionary<string, object?> templateContext)
    {
        if (string.IsNullOrWhiteSpace(value) || !value.Contains("{{"))
            return value;

        return _templateEngine.Render(value, templateContext);
    }

    private static DeliverToIndexNodeConfig? ParseConfig(string? configJson)
    {
        if (string.IsNullOrWhiteSpace(configJson))
            return null;

        try
        {
            return JsonSerializer.Deserialize<DeliverToIndexNodeConfig>(configJson, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Builds template context from previous node outputs, document, and run metadata.
    /// Reuses the same pattern as DeliverOutputNodeExecutor.
    /// </summary>
    private static Dictionary<string, object?> BuildTemplateContext(NodeExecutionContext context)
    {
        var templateContext = new Dictionary<string, object?>();

        foreach (var (varName, output) in context.PreviousOutputs)
        {
            templateContext[varName] = new
            {
                output = output.StructuredData.HasValue
                    ? TemplateEngine.ConvertJsonElement(output.StructuredData.Value)
                    : null,
                text = output.TextContent,
                success = output.Success
            };
        }

        if (context.Document is not null)
        {
            templateContext["document"] = new
            {
                id = context.Document.DocumentId.ToString(),
                name = context.Document.Name,
                fileName = context.Document.FileName
            };
        }

        templateContext["run"] = new
        {
            id = context.RunId.ToString(),
            playbookId = context.PlaybookId.ToString(),
            tenantId = context.TenantId
        };

        return templateContext;
    }
}

/// <summary>
/// Configuration for DeliverToIndex node from ConfigJson.
/// </summary>
internal sealed record DeliverToIndexNodeConfig
{
    public string? Source { get; init; }
    public string? ContentVariable { get; init; }
    public Dictionary<string, string>? Metadata { get; init; }
    public ParentEntityConfig? ParentEntity { get; init; }
}

/// <summary>
/// Parent entity configuration for entity-scoped indexing.
/// </summary>
internal sealed record ParentEntityConfig
{
    public string? EntityType { get; init; }
    public string? EntityId { get; init; }
    public string? EntityName { get; init; }
}
