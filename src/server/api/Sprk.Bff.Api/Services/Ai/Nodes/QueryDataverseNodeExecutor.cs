using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Communication;

namespace Sprk.Bff.Api.Services.Ai.Nodes;

/// <summary>
/// Node executor for querying Dataverse via FetchXML from playbook execution.
/// Resolves template variables in FetchXML (date tokens, user references),
/// executes the query AS the run's user, and returns structured results
/// for downstream condition/notification nodes.
/// </summary>
/// <remarks>
/// <para>
/// <b>Evaluates as the run's user (#4179).</b> The FetchXML runs through the shared impersonated read
/// (<see cref="IImpersonatedCommunicationQuery"/> → <c>DataverseWebApiService.RetrieveMultipleImpersonatedAsync</c>,
/// <c>MSCRMCallerID</c> = <see cref="NodeExecutionContext.UserId"/>, the run's Dataverse <c>systemuserid</c>), so Dataverse
/// returns only the rows that user can read. The user comes from the run context alone. A run with no user, a query
/// Dataverse refuses to run as that user, and any other fault each end in a failed, coded <see cref="NodeOutput"/>; the
/// node never runs the query under the BFF's own identity. <c>Spaarke.ArchTests</c>
/// (<c>QueryDataverseNodeImpersonationGuardTests</c>) pins that the executor reaches no app-only row read.
/// </para>
/// <para>
/// <see cref="IGenericEntityService"/> is kept for metadata (the FetchXML root's entity-set name) and for the run user's
/// own time zone (<see cref="DataverseUserTimeZone"/>); it never runs the node's query.
/// </para>
/// </remarks>
public sealed class QueryDataverseNodeExecutor : INodeExecutor
{
    /// <summary>Stable reason code: the run has no user to evaluate the query as; nothing was queried.</summary>
    public const string NoRunUserCode = "query_dataverse.no_run_user";

    /// <summary>Stable reason code: Dataverse refused to run the query as the run's user (HTTP 403); nothing was returned.</summary>
    public const string IdentityRefusedCode = "query_dataverse.identity_refused";

    /// <summary>Stable reason code: the query as the run's user failed; nothing was returned and it was not retried.</summary>
    public const string QueryFailedCode = "query_dataverse.query_failed";

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private const int DefaultDueSoonDays = 7;
    private const int DefaultTimeWindowHours = 24;

    private readonly ITemplateEngine _templateEngine;
    private readonly IGenericEntityService _entityService;
    private readonly IImpersonatedCommunicationQuery _impersonatedQuery;
    private readonly ILogger<QueryDataverseNodeExecutor> _logger;
    private readonly TimeProvider _clock;

    public QueryDataverseNodeExecutor(
        ITemplateEngine templateEngine,
        IGenericEntityService entityService,
        IImpersonatedCommunicationQuery impersonatedQuery,
        ILogger<QueryDataverseNodeExecutor> logger,
        TimeProvider? clock = null)
    {
        _templateEngine = templateEngine;
        _entityService = entityService;
        _impersonatedQuery = impersonatedQuery ?? throw new ArgumentNullException(nameof(impersonatedQuery));
        _logger = logger;
        _clock = clock ?? TimeProvider.System; // optional so direct constructions need not supply one
    }

    /// <inheritdoc />
    public IReadOnlyList<ExecutorType> SupportedExecutorTypes { get; } = new[]
    {
        ExecutorType.QueryDataverse
    };

    // R7 task 085 / FR-23 — typed config schema for Playbook Builder canvas.
    // Derived from QueryDataverseNodeConfig: entityLogicalName (required), fetchXml (required),
    // parameters ({ dueSoonDays, timeWindowHours }).
    private static readonly ExecutorConfigSchema ConfigSchemaInstance = new(
        ExecutorTypeName: nameof(ExecutorType.QueryDataverse),
        ExecutorTypeValue: (int)ExecutorType.QueryDataverse,
        Description: "Executes a FetchXML query against Dataverse and returns results. Resolves template variables ({{todayUtc}}, {{dueSoonWindowUtc}}, {{run.userId}}, etc.) and the eq-userid operator before execution.",
        Fields: new ConfigSchemaField[]
        {
            new(
                Name: "entityLogicalName",
                Type: SchemaFieldType.String,
                Required: true,
                Description: "Primary entity logical name targeted by the FetchXML (e.g., 'sprk_matter', 'task'). Required. Used for logging/telemetry; does not override the FetchXML root entity.",
                Default: null),
            new(
                Name: "fetchXml",
                Type: SchemaFieldType.String,
                Required: true,
                Description: "FetchXML query string. Required. Supports {{todayUtc}}, {{dueSoonWindowUtc}}, {{timeWindowHours}}, {{timeWindowStartUtc}}, {{run.userId}} substitution. The eq-userid / ne-userid operators are rewritten to eq/ne against the resolved user ID.",
                Default: null),
            new(
                Name: "parameters",
                Type: SchemaFieldType.Object,
                Required: false,
                Description: "Optional substitution parameters: { dueSoonDays: int (default 7), timeWindowHours: int (default 24) }. Drives the dueSoonWindowUtc and timeWindowStartUtc tokens.",
                Default: null)
        });

    /// <inheritdoc />
    public ExecutorConfigSchema GetConfigSchema() => ConfigSchemaInstance;

    /// <inheritdoc />
    public NodeValidationResult Validate(NodeExecutionContext context)
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(context.Node.ConfigJson))
        {
            errors.Add("QueryDataverse node requires configuration (ConfigJson)");
            return NodeValidationResult.Failure(errors.ToArray());
        }

        try
        {
            var config = JsonSerializer.Deserialize<QueryDataverseNodeConfig>(context.Node.ConfigJson, JsonOptions);
            if (config is null)
                errors.Add("Failed to parse query configuration");
            else
            {
                if (string.IsNullOrWhiteSpace(config.EntityLogicalName))
                    errors.Add("EntityLogicalName is required");
                if (string.IsNullOrWhiteSpace(config.FetchXml))
                    errors.Add("FetchXml is required");
            }
        }
        catch (JsonException ex)
        {
            errors.Add($"Invalid query configuration JSON: {ex.Message}");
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
            "Executing QueryDataverse node {NodeId} ({NodeName})",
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

            var config = JsonSerializer.Deserialize<QueryDataverseNodeConfig>(context.Node.ConfigJson!, JsonOptions)!;

            // #4179: the query evaluates as the run's user — the run context's Dataverse systemuserid, nothing else. With
            // no user there is no identity to evaluate as, so the node fails before any Dataverse call.
            if (context.UserId is not { } runUserId || runUserId == Guid.Empty)
            {
                _logger.LogWarning(
                    "QueryDataverse node {NodeId}: the run has no user to evaluate the query as ({Code}); nothing was queried",
                    context.Node.Id, NoRunUserCode);
                return NodeOutput.Error(
                    context.Node.Id,
                    context.Node.OutputVariable,
                    $"{NoRunUserCode}: this run has no user to evaluate the query as, so nothing was queried.",
                    NoRunUserCode,
                    NodeExecutionMetrics.Timed(startedAt, DateTimeOffset.UtcNow));
            }

            var userId = runUserId.ToString();
            // Task 098: {{todayUtc}} / {{dueSoonWindowUtc}} feed Date Only comparisons — the run's USER's local
            // calendar date (Dataverse time zone). In orchestrated runs the orchestrator renders these tokens from the
            // run parameters first (PlaybookSchedulerJob supplies them per user), so this applies only when the tokens
            // reach the executor unrendered — and the zone is read only then, never on every run.
            var now = _clock.GetUtcNow();
            var today = DateOnly.FromDateTime(now.UtcDateTime);
            var usesDateToken = config.FetchXml!.Contains("{{todayUtc}}", StringComparison.Ordinal)
                || config.FetchXml.Contains("{{dueSoonWindowUtc}}", StringComparison.Ordinal);
            if (usesDateToken)
            {
                string? fallback;
                (today, fallback) = await Spaarke.Dataverse.DataverseUserTimeZone
                    .TodayForUserAsync(_entityService, runUserId, now, cancellationToken).ConfigureAwait(false);
                if (fallback is not null)
                {
                    _logger.LogWarning(
                        "QueryDataverse node {NodeId}: the run user's time zone could not be read; {{todayUtc}} is the UTC date ({Reason})",
                        context.Node.Id, fallback);
                }
            }
            var resolvedFetchXml = ResolveFetchXmlVariables(config.FetchXml!, config.Parameters, userId, today, now);
            resolvedFetchXml = ReplaceEqUserIdOperator(resolvedFetchXml, userId);

            // ISS-018 (#1452, D-77): refuse a query Dataverse would mis-read — a list operator with a `value`
            // attribute (e.g. `in value="a,b"`), the wrong number of <value> children, or an unrendered template.
            // Fail loud, naming the node and the condition; never rewrite the authored query.
            var shapeProblems = FetchXmlShapeValidator.Validate(resolvedFetchXml);
            if (shapeProblems.Count > 0)
            {
                var message = $"QueryDataverse node '{context.Node.Name}' ({context.Node.Id}) has an invalid FetchXML shape: "
                    + string.Join(" | ", shapeProblems);
                _logger.LogError("{Message}", message);
                return NodeOutput.Error(
                    context.Node.Id,
                    context.Node.OutputVariable,
                    message,
                    NodeErrorCodes.InvalidConfiguration,
                    NodeExecutionMetrics.Timed(startedAt, DateTimeOffset.UtcNow));
            }

            _logger.LogDebug(
                "QueryDataverse node {NodeId} -- entity: {Entity}, fetchXml length: {FetchXmlLength}",
                context.Node.Id,
                config.EntityLogicalName,
                resolvedFetchXml.Length);

            List<Dictionary<string, object?>> results;
            try
            {
                results = await ExecuteFetchXmlAsUserAsync(resolvedFetchXml, runUserId, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Fail closed: a query Dataverse would not run as the run's user is never retried under another identity.
                var refused = ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden };
                var code = refused ? IdentityRefusedCode : QueryFailedCode;
                var detail = ex is DataverseForbiddenException forbidden && forbidden.ErrorCode is not null
                    ? $" (Dataverse {forbidden.ErrorCode})"
                    : string.Empty;
                _logger.LogError(ex,
                    "QueryDataverse node {NodeId}: the query as the run's user failed ({Code}); nothing was returned",
                    context.Node.Id, code);
                return NodeOutput.Error(
                    context.Node.Id,
                    context.Node.OutputVariable,
                    refused
                        ? $"{code}: Dataverse refused to run this query as the run's user{detail}, so nothing was returned."
                        : $"{code}: the query as the run's user failed: {ex.Message}",
                    code,
                    NodeExecutionMetrics.Timed(startedAt, DateTimeOffset.UtcNow));
            }

            _logger.LogInformation(
                "QueryDataverse node {NodeId} completed -- entity: {Entity}, results: {ResultCount}",
                context.Node.Id,
                config.EntityLogicalName,
                results.Count);

            return NodeOutput.Ok(
                context.Node.Id,
                context.Node.OutputVariable,
                new
                {
                    count = results.Count,
                    items = results,
                    entityLogicalName = config.EntityLogicalName
                },
                textContent: $"Query returned {results.Count} records",
                metrics: NodeExecutionMetrics.Timed(startedAt, DateTimeOffset.UtcNow));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "QueryDataverse node {NodeId} failed: {ErrorMessage}", context.Node.Id, ex.Message);
            return NodeOutput.Error(
                context.Node.Id,
                context.Node.OutputVariable,
                $"Failed to execute Dataverse query: {ex.Message}",
                NodeErrorCodes.InternalError,
                NodeExecutionMetrics.Timed(startedAt, DateTimeOffset.UtcNow));
        }
    }

    /// <summary>
    /// Substitutes the FetchXML template variables. <paramref name="today"/> is the run user's local calendar date
    /// (task 098) — <c>{{todayUtc}}</c> keeps its name because live node configs use it; <c>{{timeWindowStartUtc}}</c>
    /// stays an instant (it filters date-and-time columns). Internal for tests.
    /// </summary>
    internal static string ResolveFetchXmlVariables(
        string fetchXml, QueryParameters? parameters, string? userId, DateOnly today, DateTimeOffset now)
    {
        var dueSoonDays = parameters?.DueSoonDays ?? DefaultDueSoonDays;
        var timeWindowHours = parameters?.TimeWindowHours ?? DefaultTimeWindowHours;
        var resolved = fetchXml;
        resolved = resolved.Replace("{{todayUtc}}", Spaarke.Dataverse.DataverseDateOnly.Format(today));
        resolved = resolved.Replace("{{dueSoonWindowUtc}}", Spaarke.Dataverse.DataverseDateOnly.Format(today.AddDays(dueSoonDays)));
        resolved = resolved.Replace("{{timeWindowHours}}", timeWindowHours.ToString(System.Globalization.CultureInfo.InvariantCulture));
        resolved = resolved.Replace("{{timeWindowStartUtc}}",
            now.UtcDateTime.AddHours(-timeWindowHours).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture));
        if (userId is not null)
            resolved = resolved.Replace("{{run.userId}}", userId);
        return resolved;
    }

    private static string ReplaceEqUserIdOperator(string fetchXml, string userId)
    {
        var result = fetchXml;
        result = result.Replace("operator=\"eq-userid\"", $"operator=\"eq\" value=\"{userId}\"");
        result = result.Replace("operator='eq-userid'", $"operator='eq' value='{userId}'");
        result = result.Replace("operator=\"ne-userid\"", $"operator=\"ne\" value=\"{userId}\"");
        result = result.Replace("operator='ne-userid'", $"operator='ne' value='{userId}'");
        return result;
    }

    /// <summary>
    /// Runs <paramref name="fetchXml"/> AS <paramref name="runUserId"/> through the shared impersonated read (the Web API
    /// <c>fetchXml</c> query option on the FetchXML root's entity set, <c>MSCRMCallerID</c> = the run's user), and maps
    /// each row to the shape the node has always emitted. The entity-set name is metadata; no row is read app-only.
    /// </summary>
    private async Task<List<Dictionary<string, object?>>> ExecuteFetchXmlAsUserAsync(
        string fetchXml,
        Guid runUserId,
        CancellationToken cancellationToken)
    {
        // The Web API requires the entity set in the path to match the FetchXML root entity, so the root is authoritative.
        // The shape validator has already parsed this document.
        var rootEntity = XDocument.Parse(fetchXml).Root?.Element("entity")?.Attribute("name")?.Value;
        if (string.IsNullOrWhiteSpace(rootEntity))
            throw new InvalidOperationException("The FetchXML has no root <entity name=\"...\"> element.");

        var entitySetName = await _entityService.GetEntitySetNameAsync(rootEntity, cancellationToken).ConfigureAwait(false);
        var rows = await _impersonatedQuery.QueryAsync(
            entitySetName,
            "fetchXml=" + Uri.EscapeDataString(fetchXml),
            runUserId,
            cancellationToken).ConfigureAwait(false);

        var results = new List<Dictionary<string, object?>>(rows.Count);
        foreach (var row in rows)
            results.Add(ToItem(row));
        return results;
    }

    /// <summary>
    /// Maps one Web API row to the item shape downstream templates read (<c>{{item.ownerid}}</c>,
    /// <c>{{item.m.sprk_mattername}}</c>): annotations are dropped, a lookup's <c>_x_value</c> key becomes <c>x</c>, a
    /// link-entity column is keyed <c>alias.attribute</c>, and values are plain scalars (lookups and ids as GUID
    /// strings, option sets as integers, money and decimals as numbers). Internal for tests.
    /// </summary>
    internal static Dictionary<string, object?> ToItem(IReadOnlyDictionary<string, JsonElement> row)
    {
        var item = new Dictionary<string, object?>(row.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in row)
        {
            // @odata.etag, FormattedValue and lookup-logical-name annotations are not columns.
            if (key.Contains('@', StringComparison.Ordinal))
                continue;
            item[ItemKey(key)] = ItemValue(value);
        }
        return item;
    }

    private static string ItemKey(string key)
    {
        var name = key.Replace("_x002e_", ".", StringComparison.Ordinal);
        var dot = name.LastIndexOf('.');
        var leaf = dot >= 0 ? name[(dot + 1)..] : name;
        if (leaf.Length > "__value".Length && leaf.StartsWith('_') && leaf.EndsWith("_value", StringComparison.Ordinal))
            leaf = leaf[1..^"_value".Length];
        return dot >= 0 ? name[..(dot + 1)] + leaf : leaf;
    }

    private static object? ItemValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => value.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number when value.TryGetInt32(out var i) => i,
        JsonValueKind.Number when value.TryGetInt64(out var l) => l,
        JsonValueKind.Number when value.TryGetDecimal(out var d) => d,
        JsonValueKind.Number => value.GetDouble(),
        _ => value.Clone(),
    };
}

internal sealed record QueryDataverseNodeConfig
{
    [JsonPropertyName("entityLogicalName")]
    public string? EntityLogicalName { get; init; }

    [JsonPropertyName("fetchXml")]
    public string? FetchXml { get; init; }

    [JsonPropertyName("parameters")]
    public QueryParameters? Parameters { get; init; }
}

internal sealed record QueryParameters
{
    [JsonPropertyName("dueSoonDays")]
    public int? DueSoonDays { get; init; }

    [JsonPropertyName("timeWindowHours")]
    public int? TimeWindowHours { get; init; }
}
