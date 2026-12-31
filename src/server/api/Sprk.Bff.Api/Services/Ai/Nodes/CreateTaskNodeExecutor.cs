using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Ai;

namespace Sprk.Bff.Api.Services.Ai.Nodes;

/// <summary>
/// Node executor for creating Dataverse task records from playbook execution.
/// Uses TemplateEngine for variable substitution in task fields.
/// </summary>
/// <remarks>
/// <para>
/// Task configuration is read from node.ConfigJson with structure:
/// </para>
/// <code>
/// {
///   "subject": "Review {{node1.output.documentName}}",
///   "description": "{{node1.output.summary}}",
///   "regardingObjectId": "{{recordId}}",
///   "regardingObjectType": "sprk_document",
///   "ownerId": "{{assigneeId}}",
///   "dueDate": "{{dueDate}}"
/// }
/// </code>
/// <para>
/// Uses the canonical <see cref="IGenericEntityService"/> shared library
/// (which forwards to <c>DataverseServiceClientImpl</c>) rather than an
/// app-private named HttpClient. This gives correct BaseAddress + token
/// acquisition + lifecycle management for app-only execution paths.
/// </para>
/// </remarks>
public sealed class CreateTaskNodeExecutor : INodeExecutor
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly ITemplateEngine _templateEngine;
    private readonly IGenericEntityService _entityService;
    private readonly Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver _coreAncestors;
    private readonly Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver _ownership;
    private readonly Sprk.Bff.Api.Services.Ai.Membership.IIdentityNormalizationService _identity;
    private readonly ICommunicationDataverseService _recordTypes;
    private readonly Sprk.Bff.Api.Services.Dataverse.CoreAncestorAfterWriteRestamp _restamp;
    private readonly ILogger<CreateTaskNodeExecutor> _logger;
    private readonly IServiceScopeFactory? _scopes;

    /// <param name="scopes">spaarke-ip-module-r1 task 032 fix (uac-r2 review K): the scope the acting user's rights on the
    /// regarding record are asked from (<see cref="Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe"/>, a typed
    /// HttpClient this singleton resolves per run). Absent (tests that name no regarding): a run that must ask is refused.</param>
    public CreateTaskNodeExecutor(
        ITemplateEngine templateEngine,
        IGenericEntityService entityService,
        Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver coreAncestors,
        Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver ownership,
        Sprk.Bff.Api.Services.Ai.Membership.IIdentityNormalizationService identity,
        ICommunicationDataverseService recordTypes,
        ILogger<CreateTaskNodeExecutor> logger,
        Sprk.Bff.Api.Services.Dataverse.CoreAncestorAfterWriteRestamp restamp,
        IServiceScopeFactory? scopes = null)
    {
        _scopes = scopes;
        _templateEngine = templateEngine;
        _entityService = entityService;
        _coreAncestors = coreAncestors;
        _ownership = ownership; // task 146 — the task's owner (the regarding record's team)
        _identity = identity;
        _recordTypes = recordTypes; // task 156, owner round 8 item 2 — the regarding pair's sprk_recordtype_ref lookup
        _restamp = restamp; // #4948 — the step after the task's create (TaskActionCore)
        _logger = logger;
    }

    /// <inheritdoc />
    public IReadOnlyList<ExecutorType> SupportedExecutorTypes { get; } = new[]
    {
        ExecutorType.CreateTask
    };

    // R7 task 085 / FR-23 — typed config schema for Playbook Builder canvas.
    // Derived from TaskNodeConfig: subject (required), description, regardingObjectId,
    // regardingObjectType, ownerId, dueDate. All values support {{var}} substitution.
    private static readonly ExecutorConfigSchema ConfigSchemaInstance = new(
        ExecutorTypeName: nameof(ExecutorType.CreateTask),
        ExecutorTypeValue: (int)ExecutorType.CreateTask,
        Description: "Creates a Dataverse task record from playbook context. Fields support {{var}} template substitution against upstream outputs.",
        Fields: new ConfigSchemaField[]
        {
            new(
                Name: "subject",
                Type: SchemaFieldType.String,
                Required: true,
                Description: "Task subject line. Supports {{var}} substitution. Required.",
                Default: null),
            new(
                Name: "description",
                Type: SchemaFieldType.String,
                Required: false,
                Description: "Optional task description body. Supports {{var}} substitution.",
                Default: null),
            new(
                Name: "regardingObjectId",
                Type: SchemaFieldType.String,
                Required: false,
                Description: "Optional regarding-object GUID (e.g., '{{recordId}}' or '{{document.id}}'). Pairs with regardingObjectType.",
                Default: null),
            new(
                Name: "regardingObjectType",
                Type: SchemaFieldType.String,
                Required: false,
                Description: "Optional regarding-object entity logical name (e.g., 'sprk_document', 'sprk_matter'). Required when regardingObjectId is set.",
                Default: null),
            new(
                Name: "ownerId",
                Type: SchemaFieldType.String,
                Required: false,
                Description: "Optional systemuserid GUID of the task owner. Supports {{var}} substitution.",
                Default: null),
            new(
                Name: "dueDate",
                Type: SchemaFieldType.String,
                Required: false,
                Description: "Optional ISO-8601 due date (e.g., '2026-07-15T00:00:00Z'). Supports {{var}} substitution; parsed via DateTime.TryParse.",
                Default: null)
        });

    /// <inheritdoc />
    public ExecutorConfigSchema GetConfigSchema() => ConfigSchemaInstance;

    /// <summary>spaarke-ip-module-r1 task 032 fix (uac-r2 review K): the acting user may not file under the regarding record.</summary>
    internal const string RegardingAccessDeniedCode = "task_regarding_access_denied";

    /// <summary>The acting user's rights on the regarding record could not be told (fail closed).</summary>
    internal const string RegardingAccessUnverifiedCode = "task_regarding_access_unverified";

    /// <summary>A run with no acting person names an IP regarding target.</summary>
    internal const string IpRegardingNeedsAPersonCode = "task_regarding_ip_needs_a_person";

    /// <summary>
    /// spaarke-ip-module-r1 task 032 fix (uac-r2 review K): why a task may not be filed under <paramref name="regardingType"/>
    /// <paramref name="regardingId"/> for this run, or <c>null</c> when it may. With an acting user: Dataverse's rights for that
    /// user on the record (<c>RetrievePrincipalAccess</c> asked app-only, Principal = the user) must include AppendTo and Read; an
    /// answer that cannot be had refuses (fail closed). A person's run whose user is unknown never gets here: ExecuteAsync refuses
    /// it first, for every create (uac-r2 review F1, <see cref="PlaybookRunWriteIdentity.TryResolve"/>). With no acting person in
    /// a system run (a background run): only an IP regarding target is refused.
    /// Codes and ids only, never a record name (ADR-015).
    /// </summary>
    private async Task<string?> RegardingAccessRefusalAsync(
        NodeExecutionContext context, string regardingType, Guid regardingId, CancellationToken ct)
    {
        var actingUserId = context.UserId;
        if (actingUserId is not { } person || person == Guid.Empty)
        {
            return TaskActionCore.IsIpRegardingTarget(regardingType)
                ? $"{IpRegardingNeedsAPersonCode}: a run with no acting person cannot file a task under a {regardingType.Trim()}."
                : null;
        }

        if (_scopes is null)
            return $"{RegardingAccessUnverifiedCode}: the acting user's rights on the regarding record cannot be asked here.";

        var entitySet = await _entityService.GetEntitySetNameAsync(regardingType, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(entitySet))
            return $"{RegardingAccessUnverifiedCode}: the regarding table's entity set could not be read.";

        using var scope = _scopes.CreateScope();
        var probe = scope.ServiceProvider.GetRequiredService<Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe>();
        var rights = await probe.GetPrincipalRightsAppOnlyOrUnknownAsync(person, entitySet, regardingId, ct).ConfigureAwait(false);
        if (rights is not { } answered)
            return $"{RegardingAccessUnverifiedCode}: the acting user's rights on the regarding record could not be read.";

        return answered.HasFlag(AccessRights.AppendTo) && answered.HasFlag(AccessRights.Read)
            ? null
            : $"{RegardingAccessDeniedCode}: the acting user may not file a task under this {regardingType.Trim()}.";
    }

    /// <inheritdoc />
    public NodeValidationResult Validate(NodeExecutionContext context)
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(context.Node.ConfigJson))
        {
            errors.Add("CreateTask node requires configuration (ConfigJson)");
            return NodeValidationResult.Failure(errors.ToArray());
        }

        try
        {
            var config = JsonSerializer.Deserialize<TaskNodeConfig>(context.Node.ConfigJson, JsonOptions);
            if (config is null)
            {
                errors.Add("Failed to parse task configuration");
            }
            else if (string.IsNullOrWhiteSpace(config.Subject))
            {
                errors.Add("Task subject is required");
            }
        }
        catch (JsonException ex)
        {
            errors.Add($"Invalid task configuration JSON: {ex.Message}");
        }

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
            "Executing CreateTask node {NodeId} ({NodeName})",
            context.Node.Id,
            context.Node.Name);

        try
        {
            // Validate first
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

            // spaarke-ip-module-r1 task 032 (uac-r2 review F1, round 2): every create is app-only, so a person's run whose user
            // is unknown writes nothing — filed or unfiled, whatever owner the config names. The gate and the code are
            // UpdateRecordNodeExecutor's (#2257); a system run is unchanged.
            if (!PlaybookRunWriteIdentity.TryResolve(context.StartedBy, context.UserId, out _))
            {
                _logger.LogWarning(
                    "CreateTask node {NodeId} refused: the run was started by a person whose systemuserid is unknown ({Code})",
                    context.Node.Id, PlaybookRunWriteIdentity.RunUserUnresolvedCode);

                return NodeOutput.Error(
                    context.Node.Id,
                    context.Node.OutputVariable,
                    $"{PlaybookRunWriteIdentity.RunUserUnresolvedCode}: the user who started this run could not be resolved, so nothing was written.",
                    PlaybookRunWriteIdentity.RunUserUnresolvedCode,
                    NodeExecutionMetrics.Timed(startedAt, DateTimeOffset.UtcNow));
            }

            // Parse configuration
            var config = JsonSerializer.Deserialize<TaskNodeConfig>(context.Node.ConfigJson!, JsonOptions)!;

            // Build template context from previous outputs
            var templateContext = BuildTemplateContext(context);

            // Render template fields
            var subject = _templateEngine.Render(config.Subject!, templateContext);
            var description = config.Description is not null
                ? _templateEngine.Render(config.Description, templateContext)
                : null;

            _logger.LogDebug(
                "Creating task with subject: {Subject}",
                subject);

            // Resolve template values into typed parameters (session-specific), then delegate the
            // sprk_event (event type = Task) build + degraded-success create to the session-agnostic
            // TaskActionCore (task 031; entity corrected task→sprk_event 2026-08-06). Template rendering +
            // ConfigJson parsing stay here; the entity build/create is shared with the IActionSeam facade.
            DateTime? scheduledEnd = null;
            if (config.DueDate is not null)
            {
                var dueDateStr = _templateEngine.Render(config.DueDate, templateContext);
                // Task 098: sprk_duedate is Date Only. A "yyyy-MM-dd" (or "yyyy-MM-ddT…") value is the calendar date
                // as written; ToUniversalTime() moved it by the machine's offset before the column stored its date.
                if (DataverseDateOnly.TryParse(dueDateStr, out var calendarDate))
                {
                    scheduledEnd = calendarDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
                }
                else if (DateTimeOffset.TryParse(dueDateStr, System.Globalization.CultureInfo.InvariantCulture,
                             System.Globalization.DateTimeStyles.None, out var dueDate))
                {
                    // Any other date text: invariant culture, and the clock time AS WRITTEN (its own offset) — never
                    // converted to the server's local time, which would bring the server's day back in.
                    scheduledEnd = dueDate.DateTime;
                }
            }

            Guid? regardingObjectId = null;
            if (!string.IsNullOrWhiteSpace(config.RegardingObjectId) && !string.IsNullOrWhiteSpace(config.RegardingObjectType))
            {
                var regardingIdStr = _templateEngine.Render(config.RegardingObjectId, templateContext);
                if (Guid.TryParse(regardingIdStr, out var regardingGuid))
                {
                    regardingObjectId = regardingGuid;
                }
            }

            Guid? ownerId = null;
            if (!string.IsNullOrWhiteSpace(config.OwnerId))
            {
                var ownerIdStr = _templateEngine.Render(config.OwnerId, templateContext);
                if (Guid.TryParse(ownerIdStr, out var ownerGuid))
                {
                    ownerId = ownerGuid;
                }
            }

            // UAC task 194b V-fix (verifier A F1): a regarding ownership parent the task table cannot file fails the node with
            // its named reason before anything is written.
            if (TaskActionCore.RegardingRefusalOf(config.RegardingObjectType, regardingObjectId) is { } regardingRefusal)
            {
                _logger.LogError(
                    "CreateTask node {NodeId} refused: {Refusal}",
                    context.Node.Id,
                    regardingRefusal);

                return NodeOutput.Error(
                    context.Node.Id,
                    context.Node.OutputVariable,
                    $"Task was not created: {regardingRefusal}",
                    NodeErrorCodes.ValidationFailed,
                    NodeExecutionMetrics.Timed(startedAt, DateTimeOffset.UtcNow));
            }

            // spaarke-ip-module-r1 task 032 fix (uac-r2 review K): the create is app-only, so the record a task is FILED under is
            // checked for the person the run acts for, before anything is read or written about it: Dataverse's rights for the
            // acting user must include AppendTo (filing under it) and Read. (A person's run whose user is unknown was refused
            // above.) A system run with no acting person keeps today's behaviour, except that it never files under an IP record
            // (the IP family or right): nobody would be asked.
            if (regardingObjectId is { } regardingId && TaskActionCore.FilesRegarding(config.RegardingObjectType))
            {
                var accessRefusal = await RegardingAccessRefusalAsync(
                    context, config.RegardingObjectType!, regardingId, cancellationToken).ConfigureAwait(false);
                if (accessRefusal is not null)
                {
                    _logger.LogError(
                        "CreateTask node {NodeId} refused: {Refusal}",
                        context.Node.Id,
                        accessRefusal);

                    return NodeOutput.Error(
                        context.Node.Id,
                        context.Node.OutputVariable,
                        $"Task was not created: {accessRefusal}",
                        NodeErrorCodes.ValidationFailed,
                        NodeExecutionMetrics.Timed(startedAt, DateTimeOffset.UtcNow));
                }
            }

            // Task 152: the playbook's acting user (PlaybookSchedulerService sets NodeExecutionContext.UserId for
            // per-user runs) is the triggering person — TaskActionCore writes their linked contact to
            // sprk_event.sprk_assignedto so the task reaches them (Created By is the BFF app user).
            var taskId = await new TaskActionCore(_entityService, _coreAncestors, _ownership, _identity, _recordTypes, _logger, _restamp).CreateAsync(
                new TaskActionInput(
                    subject,
                    description,
                    scheduledEnd,
                    regardingObjectId,
                    config.RegardingObjectType,
                    ownerId,
                    ActingUserId: context.UserId),
                cancellationToken);

            // Task 141 fix round 2: TaskActionCore answers Guid.Empty when it created nothing (a refusal or a Dataverse
            // rejection, already logged there). Reporting that as "Task created" with an empty id made a downstream node
            // read a task that does not exist; the node fails instead, in the error shape this executor uses everywhere.
            if (taskId == Guid.Empty)
            {
                _logger.LogError(
                    "CreateTask node {NodeId} did not create a task for subject: {Subject}",
                    context.Node.Id,
                    subject);

                return NodeOutput.Error(
                    context.Node.Id,
                    context.Node.OutputVariable,
                    "Task was not created: the task could not be written (see the earlier log entry for the cause).",
                    NodeErrorCodes.InternalError,
                    NodeExecutionMetrics.Timed(startedAt, DateTimeOffset.UtcNow));
            }

            _logger.LogInformation(
                "CreateTask node {NodeId} completed - task created with subject: {Subject}, taskId: {TaskId}",
                context.Node.Id,
                subject,
                taskId);

            return NodeOutput.Ok(
                context.Node.Id,
                context.Node.OutputVariable,
                new
                {
                    taskId,
                    subject,
                    description,
                    createdAt = DateTimeOffset.UtcNow
                },
                textContent: $"Task created: {subject}",
                metrics: NodeExecutionMetrics.Timed(startedAt, DateTimeOffset.UtcNow));
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "CreateTask node {NodeId} failed: {ErrorMessage}",
                context.Node.Id,
                ex.Message);

            return NodeOutput.Error(
                context.Node.Id,
                context.Node.OutputVariable,
                $"Failed to create task: {ex.Message}",
                NodeErrorCodes.InternalError,
                NodeExecutionMetrics.Timed(startedAt, DateTimeOffset.UtcNow));
        }
    }

    /// <summary>
    /// Builds template context dictionary from previous node outputs and execution metadata.
    /// </summary>
    private static Dictionary<string, object?> BuildTemplateContext(NodeExecutionContext context)
    {
        var templateContext = new Dictionary<string, object?>();

        foreach (var (varName, output) in context.PreviousOutputs)
        {
            // 2026-06-24 (bug #10 fix): use TemplateEngine.ConvertJsonElement so Handlebars
            // can navigate nested paths like {{varName.output.field}}. See full rationale on
            // the matching change in ConditionNodeExecutor.BuildTemplateContext.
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
/// Configuration for CreateTask node from ConfigJson.
/// </summary>
internal sealed record TaskNodeConfig
{
    public string? Subject { get; init; }
    public string? Description { get; init; }
    public string? RegardingObjectId { get; init; }
    public string? RegardingObjectType { get; init; }
    public string? OwnerId { get; init; }
    public string? DueDate { get; init; }
}
