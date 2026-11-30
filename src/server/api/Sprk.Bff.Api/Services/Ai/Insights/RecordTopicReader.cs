using System.Text.Json;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Ai.Insights;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r2 task 032a (spec FR-10; ADR-013, ADR-028 A10, ADR-015).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: TopicRegistryWorkProductPersister (the WRITE of the envelope into the registry-declared column), TopicRegistryTtlLookup (the
//     TTL by topic name), CallerRecordAccessProbe (the caller's rights on one record), IDataverseUserClient (the caller's own Dataverse
//     context).
//   Extension: none of them reads the persisted value back. The registry read and row selection are the persister's own, called here
//     (TopicRegistryWorkProductPersister.RegistryTargetQuery / SelectRegistryTarget; task 032 review), so the read resolves the row the
//     write did. This class CALLS the others and adds only what no one has: reading the column as the caller, parsing the envelope, and
//     the Fresh / Stale / Missing decision.
//     It is a separate class so the 11-dependency InsightsOrchestrator does not take four more and the logic is testable at the module
//     boundary (ADR-038); no interface (ADR-010): IInsightsAi is the seam.
//   Cost of doing nothing: Copilot cannot read a matter's AI summary without starting a run (FR-10 fails), and the freshness rule would be
//     written in the MCP tool, outside Services/Ai (ADR-013).
// =====================================================================================================================

/// <summary>
/// Reads the value an Insights topic persisted on one record, as the caller, and says whether it is fresh
/// (<see cref="IInsightsAi.ReadRecordTopicAsCallerAsync"/> is its only caller).
/// </summary>
/// <remarks>
/// <para><b>As the caller (ADR-028 A10).</b> The registry, the entity-set metadata and the record are all read through
/// <see cref="IDataverseUserClient"/>, which exchanges the caller's own token; nothing is read app-only. A record the caller may not read
/// (Dataverse answers 403 or 404) is <see cref="RecordTopicReadState.NotFound"/>, the same answer as a record that does not exist; the
/// rights question (<see cref="CallerRecordAccessProbe"/>) is asked only AFTER the read succeeded, so a refused or missing record never
/// reaches it and the two cannot differ in timing.</para>
/// <para><b>Where.</b> Host table and column come from the topic's <c>sprk_aitopicregistry</c> row for the record's table, never from code:
/// the same registry read and the same row selection the persister writes by
/// (<see cref="TopicRegistryWorkProductPersister.SelectRegistryTarget"/>; a topic may have several enabled rows, one per mode, and distinct
/// modes may target different tables). TTL: <see cref="TopicRegistryTtlLookup.TryGetTtlForPlaybookNameAsync"/>, which keys on the row's <c>sprk_playbookname</c>
/// (task 012 set it to the topic name for <c>matter-summary</c>); <see cref="DefaultTtl"/> when the registry has none.</para>
/// <para><b>Value.</b> The work-product envelope (<see cref="WorkProductEnvelope"/>): <c>generatedAt</c> and <c>payload.tldr</c> /
/// <c>payload.summary</c>. Anything else (plain text, malformed JSON, JSON that is not an envelope) is the summary text with no date, and
/// is Stale. Logs carry the topic and the state only: no ids, no text.</para>
/// </remarks>
public sealed partial class RecordTopicReader
{
    /// <summary>The TTL used when the registry has no row for the topic: the registry's own default (<c>sprk_cachettlminutes</c> 60).</summary>
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(60);

    /// <summary>The most TL;DR points a result carries (the sum-chat-v1 schema's <c>maxItems</c>).</summary>
    internal const int MaxTldrPoints = 3;

    /// <summary>The longest TL;DR point a result carries (the schema says 140; an older or edited value may be longer).</summary>
    internal const int TldrPointMaxChars = 500;

    private const string RegistryLogicalName = TopicRegistryWorkProductPersister.RegistryLogicalName;

    private readonly IDataverseUserClient _dataverse;
    private readonly TopicRegistryTtlLookup _ttl;
    private readonly CallerRecordAccessProbe _probe;
    private readonly TimeProvider _time;
    private readonly ILogger<RecordTopicReader> _logger;

    public RecordTopicReader(
        IDataverseUserClient dataverse,
        TopicRegistryTtlLookup ttl,
        CallerRecordAccessProbe probe,
        TimeProvider time,
        ILogger<RecordTopicReader> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _ttl = ttl ?? throw new ArgumentNullException(nameof(ttl));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>See <see cref="IInsightsAi.ReadRecordTopicAsCallerAsync"/>.</summary>
    public async Task<RecordTopicReadResult> ReadAsync(
        HttpContext http, string topicName, string hostEntity, Guid recordId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(topicName);
        ArgumentException.ThrowIfNullOrWhiteSpace(hostEntity);

        if (recordId == Guid.Empty)
        {
            return RecordTopicReadResult.NotFound;
        }

        string targetField;
        (hostEntity, targetField) = await ResolveTargetAsync(topicName, hostEntity, cancellationToken).ConfigureAwait(false);
        var hostEntitySet = await GetEntitySetNameAsync(hostEntity, cancellationToken).ConfigureAwait(false);

        // The caller's own read: Dataverse applies the caller's security, so an unreadable record answers 403 or 404 here.
        var read = await _dataverse.GetAsync($"{hostEntitySet}({recordId:D})?$select={targetField}", cancellationToken).ConfigureAwait(false);
        if (read.StatusCode is StatusCodes.Status404NotFound or StatusCodes.Status403Forbidden)
        {
            return RecordTopicReadResult.NotFound;
        }

        EnsureAnswered(read, "the record read");

        var raw = read.Body is { ValueKind: JsonValueKind.Object } body
                  && body.TryGetProperty(targetField, out var column)
                  && column.ValueKind == JsonValueKind.String
            ? column.GetString()
            : null;

        var parsed = ParseValue(raw);
        var state = await StateOfAsync(parsed, topicName, cancellationToken).ConfigureAwait(false);

        // The rights question only where it matters (a start needs Write), and only now that the caller is known to read the record.
        var canGenerate = false;
        if (state is RecordTopicReadState.Stale or RecordTopicReadState.Missing)
        {
            var rights = await _probe
                .GetCallerRightsAsync(TokenHelper.ExtractBearerTokenOrNull(http), hostEntitySet, recordId, cancellationToken)
                .ConfigureAwait(false);
            canGenerate = (rights & AccessRights.Write) == AccessRights.Write;
        }

        _logger.LogDebug("Record topic read: topic={Topic} state={State}.", topicName, state);
        return new RecordTopicReadResult(state, parsed?.Tldr ?? [], parsed?.Summary, parsed?.GeneratedAt, canGenerate);
    }

    private async Task<RecordTopicReadState> StateOfAsync(ParsedValue? parsed, string topicName, CancellationToken cancellationToken)
    {
        if (parsed is null)
        {
            return RecordTopicReadState.Missing;
        }

        if (parsed.GeneratedAt is not { } generatedAt)
        {
            return RecordTopicReadState.Stale; // no date: cannot be shown to be fresh
        }

        var (found, ttl) = await _ttl.TryGetTtlForPlaybookNameAsync(topicName, cancellationToken).ConfigureAwait(false);
        return _time.GetUtcNow() - generatedAt <= (found ? ttl : DefaultTtl)
            ? RecordTopicReadState.Fresh
            : RecordTopicReadState.Stale;
    }

    // ---- value parsing (pure) -----------------------------------------------------------------------------------------------------------

    /// <summary>What a column value holds once read: the TL;DR points, the summary text and the envelope's date (null for text).</summary>
    internal sealed record ParsedValue(string[] Tldr, string? Summary, DateTimeOffset? GeneratedAt);

    /// <summary>
    /// The value of the column, or null when it holds nothing to show (empty, or an envelope with neither a summary nor a TL;DR point).
    /// An envelope is JSON with a string <c>schemaVersion</c> and an object <c>payload</c>; everything else, including malformed JSON,
    /// is plain text: the summary, undated.
    /// </summary>
    internal static ParsedValue? ParseValue(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var text = raw.Trim();
        if (text[0] == '{')
        {
            try
            {
                using var document = JsonDocument.Parse(text);
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("schemaVersion", out var version) && version.ValueKind == JsonValueKind.String
                    && root.TryGetProperty("payload", out var payload) && payload.ValueKind == JsonValueKind.Object)
                {
                    return FromEnvelope(root, payload);
                }
            }
            catch (JsonException)
            {
                // Malformed JSON: shown as the text it is.
            }
        }

        return new ParsedValue([], Clip(text, RecordTopicReadResult.SummaryMaxChars), null);
    }

    private static ParsedValue? FromEnvelope(JsonElement root, JsonElement payload)
    {
        var summary = payload.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(s.GetString())
            ? Clip(s.GetString()!.Trim(), RecordTopicReadResult.SummaryMaxChars)
            : null;

        var tldr = payload.TryGetProperty("tldr", out var t) && t.ValueKind == JsonValueKind.Array
            ? t.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(e.GetString()))
                .Select(e => Clip(e.GetString()!.Trim(), TldrPointMaxChars))
                .Take(MaxTldrPoints)
                .ToArray()
            : [];

        if (summary is null && tldr.Length == 0)
        {
            return null;
        }

        DateTimeOffset? generatedAt = root.TryGetProperty("generatedAt", out var g)
                                      && g.ValueKind == JsonValueKind.String
                                      && g.TryGetDateTimeOffset(out var parsedDate)
            ? parsedDate
            : null;

        return new ParsedValue(tldr, summary, generatedAt);
    }

    /// <summary>The value cut to at most <paramref name="max"/> characters, with an ellipsis when it was cut (never splitting a surrogate pair).</summary>
    internal static string Clip(string value, int max)
    {
        if (value.Length <= max)
        {
            return value;
        }

        var end = max - 1;
        if (end > 0 && char.IsHighSurrogate(value[end - 1]))
        {
            end--;
        }

        return string.Concat(value.AsSpan(0, end), "…");
    }

    // ---- registry and metadata (as the caller) --------------------------------------------------------------------------------------------

    /// <summary>
    /// The host table and column of <paramref name="topic"/> for <paramref name="hostEntity"/>: THE registry read and row selection the
    /// writer uses (<see cref="TopicRegistryWorkProductPersister.RegistryTargetQuery"/>,
    /// <see cref="TopicRegistryWorkProductPersister.SelectRegistryTarget"/>), so this reads the column the persister wrote. Loud on every
    /// miss: a topic with no resolvable row is a catalog authoring error, never "no value".
    /// </summary>
    private async Task<(string HostEntity, string TargetField)> ResolveTargetAsync(
        string topic, string hostEntity, CancellationToken cancellationToken)
    {
        var registrySet = await GetEntitySetNameAsync(RegistryLogicalName, cancellationToken).ConfigureAwait(false);
        var response = await _dataverse
            .GetAsync(TopicRegistryWorkProductPersister.RegistryTargetQuery(registrySet, topic), cancellationToken)
            .ConfigureAwait(false);
        EnsureAnswered(response, "the topic registry read");

        var selection = TopicRegistryWorkProductPersister.SelectRegistryTarget(
            TopicRegistryWorkProductPersister.RegistryRows(response.Body), hostEntity);
        return selection.Outcome switch
        {
            TopicRegistryWorkProductPersister.RegistryTargetOutcome.Found => (selection.HostEntity!, selection.TargetField!),

            // The registry is maker-editable text: only plain logical names reach an OData path.
            TopicRegistryWorkProductPersister.RegistryTargetOutcome.Malformed =>
                throw new InvalidOperationException("The topic registry row carries a malformed host entity or target field."),
            TopicRegistryWorkProductPersister.RegistryTargetOutcome.NoRowForHost =>
                throw new InvalidOperationException("No enabled topic registry row for the topic targets the record's table."),
            _ => throw new InvalidOperationException("No enabled topic registry row names a host entity and target field for the topic."),
        };
    }

    private async Task<string> GetEntitySetNameAsync(string logicalName, CancellationToken cancellationToken)
    {
        var response = await _dataverse.GetAsync(
            $"EntityDefinitions(LogicalName='{logicalName}')?$select=EntitySetName", cancellationToken).ConfigureAwait(false);
        EnsureAnswered(response, "the entity-set resolution");

        return response.Body is { } body ? StringOf(body, "EntitySetName") ?? throw NoEntitySet() : throw NoEntitySet();

        static InvalidOperationException NoEntitySet() => new("The table has no entity-set name.");
    }

    /// <summary>
    /// A response that is not a success is a fault, with the status and mapped code only (a Dataverse message can carry ids and record text,
    /// ADR-015); no caller is <see cref="UnauthorizedAccessException"/>, never an app-only retry.
    /// </summary>
    private static void EnsureAnswered(DataverseUserResponse response, string step)
    {
        if (response.IsSuccess)
        {
            return;
        }

        if (response.ErrorCode == DataverseUserClientErrorCodes.UserContextRequired)
        {
            throw new UnauthorizedAccessException("The request has no signed-in caller.");
        }

        throw new InvalidOperationException($"{step} failed (status {response.StatusCode}, {response.ErrorCode}).");
    }

    private static string? StringOf(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String
        && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()
            : null;
}
