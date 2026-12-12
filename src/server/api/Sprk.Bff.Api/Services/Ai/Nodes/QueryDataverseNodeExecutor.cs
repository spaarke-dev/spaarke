using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Dataverse.Models;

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
/// <b>Item values keep the shape the SDK path emitted.</b> Each Web API value is typed from the column's metadata
/// (<see cref="MetadataService"/>, cached) and written as the old path wrote it: see <see cref="ToItem"/>.
/// </para>
/// <para>
/// <see cref="IGenericEntityService"/> is kept for metadata (the FetchXML root's entity-set name) and for the run user's
/// own time zone (<see cref="DataverseUserTimeZone"/>); it never runs the node's query.
/// </para>
/// </remarks>
public sealed class QueryDataverseNodeExecutor : INodeExecutor
{
    /// <summary>Stable reason code: the run has no user to evaluate the query as; nothing was queried.</summary>
    public const string NoRunUserCode = NodeErrorCodes.QueryNoRunUser;

    /// <summary>
    /// Stable reason code: the run's user holds no Read privilege on a table the query reads (Dataverse's access-check 403
    /// naming that user as the principal and <c>prvRead{table}</c>); nothing was returned. A scheduled fan-out counts it as
    /// skipped, not failed. A 403 naming any other principal is <see cref="IdentityRefusedCode"/>.
    /// </summary>
    public const string NoReadAccessCode = NodeErrorCodes.QueryNoReadAccess;

    /// <summary>Stable reason code: Dataverse refused to run the query as the run's user (any other HTTP 403); nothing was returned.</summary>
    public const string IdentityRefusedCode = NodeErrorCodes.QueryIdentityRefused;

    /// <summary>Stable reason code: the query as the run's user failed; nothing was returned and it was not retried.</summary>
    public const string QueryFailedCode = "query_dataverse.query_failed";

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private const int DefaultDueSoonDays = 7;
    private const int DefaultTimeWindowHours = 24;

    private readonly ITemplateEngine _templateEngine;
    private readonly IGenericEntityService _entityService;
    private readonly IImpersonatedCommunicationQuery _impersonatedQuery;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<QueryDataverseNodeExecutor> _logger;
    private readonly TimeProvider _clock;

    public QueryDataverseNodeExecutor(
        ITemplateEngine templateEngine,
        IGenericEntityService entityService,
        IImpersonatedCommunicationQuery impersonatedQuery,
        IServiceScopeFactory scopeFactory,
        ILogger<QueryDataverseNodeExecutor> logger,
        TimeProvider? clock = null)
    {
        _templateEngine = templateEngine;
        _entityService = entityService;
        _impersonatedQuery = impersonatedQuery ?? throw new ArgumentNullException(nameof(impersonatedQuery));
        // MetadataService is scoped; this singleton opens a scope per read (the UpdateRecordNodeExecutor bridge).
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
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

            // The shape validator has already parsed this document.
            var fetch = FetchTables.Of(XDocument.Parse(resolvedFetchXml));

            List<Dictionary<string, object?>> results;
            try
            {
                results = await ExecuteFetchXmlAsUserAsync(resolvedFetchXml, fetch, runUserId, cancellationToken);
            }
            catch (DataverseForbiddenException ex) when (fetch.TableNames.Any(table => ex.IsMissingReadPrivilegeOn(table, runUserId)))
            {
                // The run's user cannot read a table the query reads: Dataverse's access check names this user and prvRead on
                // one of the query's tables. An expected answer, not a fault (a scheduled fan-out reaches users without the
                // role), so it is logged at Information, and nothing is returned. A 403 that names anyone else is a refusal.
                _logger.LogInformation(
                    "QueryDataverse node {NodeId}: the run's user has no read access to a table this query reads ({Code}); nothing was returned",
                    context.Node.Id, NoReadAccessCode);
                return NodeOutput.Error(
                    context.Node.Id,
                    context.Node.OutputVariable,
                    $"{NoReadAccessCode}: the run's user has no read access to a table this query reads, so nothing was returned.",
                    NoReadAccessCode,
                    NodeExecutionMetrics.Timed(startedAt, DateTimeOffset.UtcNow));
            }
            catch (Exception ex) when (ex is not OperationCanceledException && !IsThrottled(ex))
            {
                // Fail closed: a query Dataverse would not run as the run's user is never retried under another identity.
                // A 429 is not caught here: it reaches the orchestrator's rate-limit retry, which runs this node again with the
                // same run context, so the same user.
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
        catch (Exception ex) when (!IsThrottled(ex))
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

    /// <summary>Dataverse throttled the read (HTTP 429): left to the orchestrator's rate-limit retry, never a node failure.</summary>
    private static bool IsThrottled(Exception ex) =>
        ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests };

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
    /// each row to the shape the node has always emitted. The entity-set name and the column types are metadata; no row
    /// is read app-only.
    /// </summary>
    private async Task<List<Dictionary<string, object?>>> ExecuteFetchXmlAsUserAsync(
        string fetchXml,
        FetchTables fetch,
        Guid runUserId,
        CancellationToken cancellationToken)
    {
        // The Web API requires the entity set in the path to match the FetchXML root entity, so the root is authoritative.
        if (string.IsNullOrWhiteSpace(fetch.Root))
            throw new InvalidOperationException("The FetchXML has no root <entity name=\"...\"> element.");

        var entitySetName = await _entityService.GetEntitySetNameAsync(fetch.Root, cancellationToken).ConfigureAwait(false);
        var rows = await _impersonatedQuery.QueryAsync(
            entitySetName,
            "fetchXml=" + Uri.EscapeDataString(fetchXml),
            runUserId,
            cancellationToken).ConfigureAwait(false);
        if (rows.Count == 0)
            return new List<Dictionary<string, object?>>();

        // Column types for every table the query reads, so each value is written as the SDK path wrote it.
        var metadata = new Dictionary<string, EntityMetadataDto>(StringComparer.OrdinalIgnoreCase);
        using (var scope = _scopeFactory.CreateScope())
        {
            var metadataService = scope.ServiceProvider.GetRequiredService<MetadataService>();
            foreach (var table in fetch.TableNames)
                metadata[table] = await metadataService.GetMetadataAsync(table, cancellationToken).ConfigureAwait(false);
        }

        var columnOf = fetch.ColumnLookup(metadata);
        var results = new List<Dictionary<string, object?>>(rows.Count);
        foreach (var row in rows)
            results.Add(ToItem(row, columnOf));
        return results;
    }

    /// <summary>
    /// Maps one Web API row to the item the SDK path emitted, so templates (<c>{{item.ownerid}}</c>,
    /// <c>{{item.m.sprk_mattername}}</c>) and notification payloads see the same keys and values:
    /// <list type="table">
    ///   <listheader><term>Column (metadata)</term><description>Web API value → item value (the old SDK conversion)</description></listheader>
    ///   <item><term>Date Only behaviour</term><description><c>"2026-12-10"</c> → <c>"2026-12-10T00:00:00.0000000"</c> (midnight, kind Unspecified, <c>"o"</c>)</description></item>
    ///   <item><term>User Local behaviour</term><description><c>"2026-12-10T14:03:22Z"</c> → <c>"2026-12-10T14:03:22.0000000Z"</c> (UTC, <c>"o"</c>)</description></item>
    ///   <item><term>Time Zone Independent</term><description><c>"2026-12-10T14:03:22Z"</c> → <c>"2026-12-10T14:03:22.0000000"</c> (wall clock, kind Unspecified, <c>"o"</c>)</description></item>
    ///   <item><term>Multi-select choice</term><description><c>"1,3"</c> → <c>int[] {1, 3}</c></description></item>
    ///   <item><term>Money, Decimal</term><description>number → <see cref="decimal"/> (as written, scale kept)</description></item>
    ///   <item><term>Choice, State, Status, Whole number</term><description>number → <see cref="int"/>; Big integer → <see cref="long"/>; Float → <see cref="double"/></description></item>
    ///   <item><term>Lookup, Owner, Customer</term><description><c>_x_value</c> key → key <c>x</c>, the id as a GUID string (no name, no logical name)</description></item>
    ///   <item><term>Link-entity column</term><description>keyed <c>alias.attribute</c></description></item>
    ///   <item><term>Null</term><description>omitted (the SDK omits a null column)</description></item>
    /// </list>
    /// Annotations (<c>@odata.etag</c>, FormattedValue, lookup logical name) are not columns and are dropped. A column with
    /// no metadata (an aggregate alias) keeps its JSON value. Internal for tests.
    /// </summary>
    internal static Dictionary<string, object?> ToItem(
        IReadOnlyDictionary<string, JsonElement> row, Func<string, AttributeDto?> columnOf)
    {
        var item = new Dictionary<string, object?>(row.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in row)
        {
            if (key.Contains('@', StringComparison.Ordinal) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                continue;
            var itemKey = ItemKey(key);
            item[itemKey] = ItemValue(value, columnOf(itemKey));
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

    private static object? ItemValue(JsonElement value, AttributeDto? column)
    {
        switch (column?.AttributeType, value.ValueKind)
        {
            case ("DateTime", JsonValueKind.String):
                return SdkDateTime(value.GetString()!, column!.DateTimeBehavior);
            case ("Money" or "Decimal", JsonValueKind.Number):
                return value.GetDecimal();
            case ("Double", JsonValueKind.Number):
                return value.GetDouble();
            case ("Integer" or "Picklist" or "State" or "Status", JsonValueKind.Number):
                return value.GetInt32();
            case ("BigInt", JsonValueKind.Number):
                return value.GetInt64();
            case ("Virtual", JsonValueKind.String) when column!.OptionSet is not null:
                return MultiSelect(value.GetString()!);
        }

        return value.ValueKind switch
        {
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

    /// <summary>
    /// A date column as the SDK path wrote it: <c>DateTime.ToString("o")</c> of the value the SDK returns — midnight of
    /// the date, kind Unspecified, for Date Only; the UTC instant for User Local; the stored wall clock, kind Unspecified,
    /// for Time Zone Independent. A behaviour missing from metadata is read from the Web API's own type: only a Date Only
    /// column is an <c>Edm.Date</c> (<c>yyyy-MM-dd</c>). Text that is not a date is kept as it is.
    /// </summary>
    internal static string SdkDateTime(string text, string? behavior)
    {
        var dateOnly = string.Equals(behavior, "DateOnly", StringComparison.OrdinalIgnoreCase)
            || (behavior is null && text.Length == DataverseDateOnly.WireFormat.Length);
        if (dateOnly)
        {
            return DataverseDateOnly.TryParse(text, out var date)
                ? date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified).ToString("o", CultureInfo.InvariantCulture)
                : text;
        }

        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var instant))
            return text;

        return string.Equals(behavior, "TimeZoneIndependent", StringComparison.OrdinalIgnoreCase)
            ? DateTime.SpecifyKind(instant.UtcDateTime, DateTimeKind.Unspecified).ToString("o", CultureInfo.InvariantCulture)
            : instant.UtcDateTime.ToString("o", CultureInfo.InvariantCulture);
    }

    private static object MultiSelect(string text)
    {
        var parts = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var values = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out values[i]))
                return text;
        }
        return values;
    }
}

/// <summary>
/// The tables a FetchXML reads, and how each Web API item key names a column: a root column by its name, a link-entity
/// column as <c>alias.attribute</c>, an aliased attribute by its alias. Internal for tests.
/// </summary>
internal sealed class FetchTables
{
    private readonly Dictionary<string, string> _linkAliases = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _unaliasedLinks = new();
    private readonly Dictionary<string, (string Table, string Attribute)> _attributeAliases = new(StringComparer.OrdinalIgnoreCase);

    private FetchTables(string root) => Root = root;

    /// <summary>The root entity's logical name, or empty when the FetchXML has none.</summary>
    public string Root { get; }

    /// <summary>Every table the query reads: the root and each link-entity.</summary>
    public IReadOnlyList<string> TableNames =>
        new[] { Root }.Concat(_linkAliases.Values).Concat(_unaliasedLinks)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static FetchTables Of(XDocument document)
    {
        var root = document.Root?.Element("entity");
        var tables = new FetchTables(root?.Attribute("name")?.Value ?? string.Empty);
        if (root is null)
            return tables;

        tables.AddAttributeAliases(root, tables.Root);
        foreach (var link in root.Descendants("link-entity"))
        {
            var name = link.Attribute("name")?.Value;
            if (string.IsNullOrWhiteSpace(name))
                continue;
            if (link.Attribute("alias")?.Value is { Length: > 0 } alias)
                tables._linkAliases[alias] = name;
            else
                tables._unaliasedLinks.Add(name);
            tables.AddAttributeAliases(link, name);
        }
        return tables;
    }

    /// <summary>The column metadata behind an item key, or <c>null</c> when none is known (an aggregate alias).</summary>
    public Func<string, AttributeDto?> ColumnLookup(IReadOnlyDictionary<string, EntityMetadataDto> metadata)
    {
        var columns = metadata.ToDictionary(
            m => m.Key,
            m => m.Value.Attributes
                .GroupBy(a => a.LogicalName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);

        AttributeDto? Column(string table, string attribute) =>
            columns.TryGetValue(table, out var byName) && byName.TryGetValue(attribute, out var column) ? column : null;

        return key =>
        {
            if (_attributeAliases.TryGetValue(key, out var aliased))
                return Column(aliased.Table, aliased.Attribute);

            var dot = key.IndexOf('.');
            if (dot < 0)
                return Column(Root, key);

            var prefix = key[..dot];
            var attribute = key[(dot + 1)..];
            if (_linkAliases.TryGetValue(prefix, out var table))
                return Column(table, attribute);

            // A link-entity without an alias is keyed by a generated alias: its table name and a number.
            var unaliased = _unaliasedLinks.FirstOrDefault(t =>
                prefix.StartsWith(t, StringComparison.OrdinalIgnoreCase) && prefix[t.Length..].All(char.IsAsciiDigit));
            return unaliased is null ? null : Column(unaliased, attribute);
        };
    }

    private void AddAttributeAliases(XElement entity, string table)
    {
        foreach (var attribute in entity.Elements("attribute"))
        {
            if (attribute.Attribute("alias")?.Value is { Length: > 0 } alias
                && attribute.Attribute("name")?.Value is { Length: > 0 } name)
            {
                _attributeAliases[alias] = (table, name);
            }
        }
    }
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
