using System.Globalization;
using System.Text.Json;
using NodaTime;
using NodaTime.Text;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Rules.Catalog;
using Sprk.Bff.Api.Services.Rules.Execution;

namespace Sprk.Bff.Api.Services.Rules.Timeline;

/// <summary>What a recorded event is, by its type's catalog kind.</summary>
public enum ActualEventKind
{
    /// <summary>An Action type: an event that rules trigger on.</summary>
    Action,

    /// <summary>A Task type: what a rule's members create.</summary>
    Task,

    /// <summary>A row whose type is in neither kind (or has no catalog type).</summary>
    Event,
}

/// <summary>One recorded event of a right, as the caller reads it (ids and dates and codes; the name is shown back to the same caller).</summary>
public sealed record ActualEvent(
    Guid EventId,
    Guid RightId,
    ActualEventKind Kind,
    string? TypeCode,
    string? Name,
    int? StatusCode,
    LocalDate? BaseDate,
    LocalDate? DueDate,
    LocalDate? FinalDueDate,
    LocalDate? CompletedDate,
    bool EngineStamped,
    string? RuleKey,
    int? RuleVersion,
    string? MemberKey,
    string? BlockId,
    Guid? SourceActionId);

/// <summary>How an actual-events read ended.</summary>
public enum ActualEventsOutcome
{
    /// <summary>The events are in <see cref="ActualEventsResult.Events"/>.</summary>
    Ok,

    /// <summary>The caller has no delegated user context (no OBO), so nothing was read as them.</summary>
    UserContextRequired,

    /// <summary>Dataverse refused the caller the read.</summary>
    Forbidden,

    /// <summary>The read failed (a fault, a throttle, a shape that is not the documented one): nothing is returned, never a partial list.</summary>
    Unavailable,

    /// <summary>More than <see cref="ActualEventReader.MaxRows"/> events are readable: nothing is returned.</summary>
    TooLarge,
}

/// <summary>The outcome of <see cref="ActualEventReader.ReadAsync"/>.</summary>
public sealed record ActualEventsResult(ActualEventsOutcome Outcome, IReadOnlyList<ActualEvent> Events)
{
    /// <summary>A refusal with no events.</summary>
    public static ActualEventsResult Refused(ActualEventsOutcome outcome) => new(outcome, []);
}

/// <summary>
/// Reads the recorded Actions and Tasks (<c>sprk_event</c>) of one or more rights AS THE CALLER (spaarke-rules-engine-r1 task 420; FR-20). The
/// read runs through <see cref="IDataverseUserClient"/>, so Dataverse applies the caller's own security: an event the caller may not read is not
/// in the answer, in no count and in no error text. Nothing is cached or shared between callers, and nothing is written.
/// </summary>
/// <remarks>
/// <para><b>One query for a family.</b> The rights are one <c>or</c> filter over the typed lookup <c>sprk_regardingipright</c> (the IP module's
/// column, <see cref="EngineEventRegardingLock.RightColumn"/>), paged by Dataverse; a family of 30 members costs one round trip, not 30
/// (the NFR-02 budget). The ids are <see cref="Guid"/>s formatted by this class, so no request text reaches the query.</para>
/// <para><b>Whole or nothing.</b> A read that faults, is throttled, answers a shape that is not a value list, has a next page that cannot be
/// addressed, or returns more than <see cref="MaxRows"/> rows is refused as a whole: a timeline with silently missing rows would read as a
/// right with no history.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>ReportByVersionService</c> reads engine Tasks as the caller
/// and aggregates them; <c>GET /api/v1/events</c> lists events but filters by none of the IP lookup or the engine stamps. (2) Extension:
/// the report returns counts and no rows; widening the events list would put engine columns on a person's list route. This reader is the one
/// row read of a right's events for the timeline. (3) Cost of doing nothing: the timeline has no actual Tasks to show beside the projection (FR-20).</para>
/// <para><b>Logs (ADR-015).</b> Counts, page numbers, status codes and codes only.</para>
/// </remarks>
public sealed class ActualEventReader
{
    /// <summary>The most rows one read returns (a right's events are in the tens; a family's in the hundreds).</summary>
    public const int MaxRows = 5_000;

    private const string ApiPrefix = "/api/data/v9.2/";
    private const string EventSet = "sprk_events";
    private const string EventTypeNavigation = "sprk_EventType_Ref";
    private const string RightValueColumn = "_" + EngineEventRegardingLock.RightColumn + "_value";
    private const string SourceActionValueColumn = "_" + EngineEventColumns.SourceAction + "_value";
    private const string EventIdColumn = "sprk_eventid";
    private const string NameColumn = "sprk_eventname";
    private const string TypeCodeColumn = "sprk_eventtypecode";
    private const string StatusColumn = EventStateColumns.StatusCode;

    private static readonly string Select = string.Join(
        ',',
        EventIdColumn, NameColumn, TypeCodeColumn, StatusColumn, "sprk_basedate", EventStateColumns.DueDate, EngineEventColumns.FinalDueDate,
        EventStateColumns.CompletedDate, EngineEventColumns.Source, EngineEventColumns.RuleKey, EngineEventColumns.RuleVersion,
        EngineEventColumns.ReleaseId, EngineEventColumns.ContentHash, EngineEventColumns.MemberKey, EngineEventColumns.BlockId,
        SourceActionValueColumn, RightValueColumn);

    private readonly IDataverseUserClient _user;
    private readonly ILogger<ActualEventReader> _logger;

    /// <summary>Creates the reader over the caller-context Dataverse client.</summary>
    public ActualEventReader(IDataverseUserClient user, ILogger<ActualEventReader> logger)
    {
        _user = user ?? throw new ArgumentNullException(nameof(user));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The events regarding any of <paramref name="rightIds"/> that the caller may read. An empty list reads nothing.</summary>
    public async Task<ActualEventsResult> ReadAsync(IReadOnlyList<Guid> rightIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rightIds);
        if (rightIds.Count == 0)
        {
            return new ActualEventsResult(ActualEventsOutcome.Ok, []);
        }

        var filter = string.Join(" or ", rightIds.Distinct().Select(id => $"{RightValueColumn} eq {id.ToString("D", CultureInfo.InvariantCulture)}"));
        string? next = $"{EventSet}?$select={Select}&$expand={EventTypeNavigation}($select=sprk_catalogkind)&$filter=({filter})";

        var events = new List<ActualEvent>();
        var rows = 0;
        var pages = 0;
        while (next is not null)
        {
            DataverseUserResponse response;
            try
            {
                response = await _user.GetAsync(next, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning("[RULES-TIMELINE] the caller-scoped events read faulted ({ExceptionType}); nothing returned", ex.GetType().Name);
                return ActualEventsResult.Refused(ActualEventsOutcome.Unavailable);
            }

            if (!response.IsSuccess)
            {
                _logger.LogWarning("[RULES-TIMELINE] the caller-scoped events read failed ({Code}, status {Status}); nothing returned", response.ErrorCode, response.StatusCode);
                return ActualEventsResult.Refused(response.ErrorCode switch
                {
                    DataverseUserClientErrorCodes.UserContextRequired => ActualEventsOutcome.UserContextRequired,
                    DataverseUserClientErrorCodes.AccessDenied => ActualEventsOutcome.Forbidden,
                    _ => ActualEventsOutcome.Unavailable,
                });
            }

            if (response.Body is not { ValueKind: JsonValueKind.Object } body
                || !body.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
            {
                _logger.LogWarning("[RULES-TIMELINE] the caller-scoped events read answered an unexpected shape; nothing returned");
                return ActualEventsResult.Refused(ActualEventsOutcome.Unavailable);
            }

            pages++;
            foreach (var row in value.EnumerateArray())
            {
                if (++rows > MaxRows)
                {
                    _logger.LogWarning("[RULES-TIMELINE] more than {MaxRows} events are readable; nothing returned", MaxRows);
                    return ActualEventsResult.Refused(ActualEventsOutcome.TooLarge);
                }

                if (EventOf(row) is { } parsed)
                {
                    events.Add(parsed);
                }
            }

            var hasNext = body.TryGetProperty("@odata.nextLink", out var link) && link.ValueKind == JsonValueKind.String;
            next = hasNext ? RelativeOf(link.GetString()) : null;
            if (hasNext && next is null)
            {
                _logger.LogWarning("[RULES-TIMELINE] a next page of events could not be addressed; nothing returned");
                return ActualEventsResult.Refused(ActualEventsOutcome.Unavailable);
            }
        }

        _logger.LogInformation("[RULES-TIMELINE] read {Rows} event row(s) in {Pages} page(s) for {Rights} right(s)", rows, pages, rightIds.Count);
        return new ActualEventsResult(ActualEventsOutcome.Ok, events);
    }

    /// <summary>One row, or null when it names no event id or no right (a row the filter cannot have returned).</summary>
    private static ActualEvent? EventOf(JsonElement row)
    {
        if (GuidOf(row, EventIdColumn) is not { } eventId || GuidOf(row, RightValueColumn) is not { } rightId)
        {
            return null;
        }

        var kind = ActualEventKind.Event;
        if (row.TryGetProperty(EventTypeNavigation, out var type) && type.ValueKind == JsonValueKind.Object
            && IntOf(type, "sprk_catalogkind") is { } catalogKind)
        {
            kind = catalogKind == (int)EventTypeCatalogKind.Action ? ActualEventKind.Action
                : catalogKind == (int)EventTypeCatalogKind.Task ? ActualEventKind.Task
                : ActualEventKind.Event;
        }

        var ruleKey = TextOf(row, EngineEventColumns.RuleKey);
        var ruleVersionText = TextOf(row, EngineEventColumns.RuleVersion);
        int? ruleVersion = int.TryParse(ruleVersionText, NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v >= 1 ? v : null;

        // The same test as EngineEventColumns.IsEngineStamped: origin Engine AND every required stamp (an origin of Engine alone grants nothing).
        var stamped = IntOf(row, EngineEventColumns.Source) == EngineEventColumns.EngineSourceValue
                      && ruleKey is not null && ruleVersionText is not null
                      && TextOf(row, EngineEventColumns.ReleaseId) is not null && TextOf(row, EngineEventColumns.ContentHash) is not null;

        return new ActualEvent(
            eventId, rightId, kind, TextOf(row, TypeCodeColumn), TextOf(row, NameColumn), IntOf(row, StatusColumn),
            DateOf(row, "sprk_basedate"), DateOf(row, EventStateColumns.DueDate), DateOf(row, EngineEventColumns.FinalDueDate), DateOf(row, EventStateColumns.CompletedDate),
            stamped, ruleKey, ruleVersion, TextOf(row, EngineEventColumns.MemberKey), TextOf(row, EngineEventColumns.BlockId), GuidOf(row, SourceActionValueColumn));
    }

    private static Guid? GuidOf(JsonElement row, string column) =>
        TextOf(row, column) is { } text && System.Guid.TryParse(text, out var id) && id != System.Guid.Empty ? id : null;

    private static string? TextOf(JsonElement row, string column) =>
        row.TryGetProperty(column, out var element) && element.ValueKind == JsonValueKind.String && element.GetString() is { Length: > 0 } text && !string.IsNullOrWhiteSpace(text)
            ? text
            : null;

    private static int? IntOf(JsonElement row, string column) =>
        row.TryGetProperty(column, out var element) && element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var value) ? value : null;

    /// <summary>A Date Only column's calendar date as stored (its first ten characters), never converted through a time zone.</summary>
    private static LocalDate? DateOf(JsonElement row, string column)
    {
        if (TextOf(row, column) is not { Length: >= 10 } text)
        {
            return null;
        }

        var parsed = LocalDatePattern.Iso.Parse(text[..10]);
        return parsed.Success ? parsed.Value : null;
    }

    /// <summary>The part of a next-page link after the Web API root, which is what <see cref="IDataverseUserClient.GetAsync"/> takes; null when it is not a link into this API.</summary>
    private static string? RelativeOf(string? link)
    {
        if (link is null)
        {
            return null;
        }

        var at = link.IndexOf(ApiPrefix, StringComparison.OrdinalIgnoreCase);
        return at < 0 ? null : link[(at + ApiPrefix.Length)..];
    }
}
