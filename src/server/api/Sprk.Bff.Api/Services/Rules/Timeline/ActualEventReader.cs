using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using NodaTime;
using NodaTime.Text;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Rules.Catalog;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Signals;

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
    Guid? SourceActionId,
    string? IntentKey = null,
    string? ReleaseId = null)
{
    /// <summary>
    /// Whether the application verified the row as the engine's, of the right <see cref="RightId"/>. False: it says it is the engine's and was not verified so; null: it says nothing of the engine.
    /// In no response.
    /// </summary>
    internal bool? Verified { get; init; }
}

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
/// in the answer, in no count and in no error text. Nothing is cached or shared between callers, and nothing is written. One question about the rows
/// the caller's read returned is asked as the application: which of them are verified engine rows, and of which right.
/// </summary>
/// <remarks>
/// <para><b>One query for a family.</b> The rights are one <c>or</c> filter of three arms, read in ONE FetchXML request: the event's own typed lookup
/// <c>sprk_regardingipright</c> (the IP module's column, <see cref="EngineEventRegardingLock.RightColumn"/>), OR a Task whose
/// <c>sprk_regardingevent</c> is an ACTION (kind by the same rule) whose <c>sprk_regardingipright</c> is one of the rights (an engine Task carries no right of its own; issue #4333),
/// OR (task 405ad) the engine's own right of the row (<see cref="EngineEventColumns.EngineRight"/>), which is all an engine Action carries. The rights are the ones the
/// caller was shown to read before this read (<c>TimelineService</c>).
/// A row's catalog kind is its type lookup's; only a row with NO type lookup (an engine Task: it writes the code, never the lookup) takes the kind of the type row
/// holding its <c>sprk_eventtypecode</c> (an alternate key). The filter and the label use that one rule. A family of 30 members costs one round trip, not 30 (the NFR-02 budget).
/// Every link is outer and many-to-one, so an event is one row however many ways it matches; the reader still keeps one event per id. The ids are <see cref="Guid"/>s formatted by this class, so no
/// request text reaches the query.</para>
/// <para><b>The join is the caller's too.</b> The read stays caller-scoped: Dataverse applies the caller's read to the linked Action rows as well,
/// so a Task whose Action the caller cannot read is not returned through the join. The join follows a re-file of the Action (the Task shows under
/// the Action's current right); that is for display only, never an input to an engine decision, which uses the trusted run's right.</para>
/// <para><b>One right per engine row (task 405ad).</b> The caller cannot read the seal, so the application is asked, for the ids of the returned rows that say
/// they are the engine's and for no others, whether each is verified and of which right (<see cref="EvaluateActionJobHandler.VerifiedRightsAsync"/>). A verified row is
/// shown under its sealed right; when that right was not asked for it is not shown, whichever arm found it. A row that is not verified is not shown for
/// the engine right it names: only for its links, as any other row is; it is counted in the log. Every value shown is the caller's own read's.</para>
/// <para><b>Whole or nothing.</b> A read that faults (the application's question included), is throttled, answers a shape that is not a value list, has a row it cannot attribute to a
/// right, or has more than <see cref="MaxRows"/> rows is refused as a whole: a timeline with silently missing rows would read as a right with no
/// history. The one page asked for holds <see cref="MaxRows"/> rows; an answer that fills it, or that says there are more records, is refused (a
/// full page may have a next page, and the signal for one is not relied on alone).</para>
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

    private const string EventSet = "sprk_events";
    private const string EventTable = "sprk_event";
    private const string EventTypeTable = "sprk_eventtype_ref";
    private const string EventTypeLookup = "sprk_eventtype_ref";
    private const string CatalogKindColumn = "sprk_catalogkind";
    private const string RegardingEventColumn = "sprk_regardingevent";
    private const string TypeAlias = "et";
    private const string TypeByCodeAlias = "tc";
    private const string TypeCodeColumn = "sprk_eventtypecode";
    private const string ActionAlias = "act", ActionTypeAlias = "acet", ActionTypeByCodeAlias = "actc";
    private const string RightValueColumn = "_" + EngineEventRegardingLock.RightColumn + "_value";
    private const string SourceActionValueColumn = "_" + EngineEventColumns.SourceAction + "_value";
    private const string EventIdColumn = "sprk_eventid";
    private const string NameColumn = "sprk_eventname";
    private const string StatusColumn = EventStateColumns.StatusCode;

    /// <summary>The event columns asked for (logical names; a lookup comes back as <c>_name_value</c>).</summary>
    private static readonly string[] Select =
    [
        EventIdColumn, NameColumn, TypeCodeColumn, StatusColumn, "sprk_basedate", EventStateColumns.DueDate, EngineEventColumns.FinalDueDate,
        EventStateColumns.CompletedDate, EngineEventColumns.Source, EngineEventColumns.RuleKey, EngineEventColumns.RuleVersion,
        EngineEventColumns.ReleaseId, EngineEventColumns.ContentHash, EngineEventColumns.MemberKey, EngineEventColumns.BlockId,
        EngineEventColumns.SourceAction, EngineEventRegardingLock.RightColumn, EventTypeLookup, EngineEventColumns.IntentKey,
    ];

    private readonly IDataverseUserClient _user;
    private readonly IGenericEntityService _entities;
    private readonly ILogger<ActualEventReader> _logger;

    /// <summary>Creates the reader over the caller-context Dataverse client, and the application's for its one question about the rows that client returned.</summary>
    public ActualEventReader(IDataverseUserClient user, IGenericEntityService entities, ILogger<ActualEventReader> logger)
    {
        _user = user ?? throw new ArgumentNullException(nameof(user));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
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

        var rights = rightIds.Distinct().ToList();
        var path = $"{EventSet}?fetchXml={Uri.EscapeDataString(FetchXmlOf(rights))}";

        DataverseUserResponse response;
        try
        {
            response = await _user.GetAsync(path, ct).ConfigureAwait(false);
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

        if (SignalReadService.HasMoreRecords(body) || value.GetArrayLength() >= MaxRows)
        {
            _logger.LogWarning("[RULES-TIMELINE] more than {MaxRows} events are readable; nothing returned", MaxRows);
            return ActualEventsResult.Refused(ActualEventsOutcome.TooLarge);
        }

        var requested = rights.ToHashSet();
        var rows = new List<ReadRow>();
        var seen = new HashSet<Guid>();
        foreach (var row in value.EnumerateArray())
        {
            if (EventOf(row, requested) is not { } parsed)
            {
                _logger.LogWarning("[RULES-TIMELINE] an event row named no event id or right it could be attributed to; nothing returned");
                return ActualEventsResult.Refused(ActualEventsOutcome.Unavailable);
            }

            if (seen.Add(parsed.Event.EventId))
            {
                rows.Add(parsed);
            }
        }

        if (await ShownAsync(rows, requested, ct).ConfigureAwait(false) is not { } events)
        {
            return ActualEventsResult.Refused(ActualEventsOutcome.Unavailable);
        }

        _logger.LogInformation("[RULES-TIMELINE] read {Rows} event row(s) in one request for {Rights} right(s)", value.GetArrayLength(), rights.Count);
        return new ActualEventsResult(ActualEventsOutcome.Ok, events);
    }

    /// <summary>
    /// The events to show of the rows the caller's read returned: a verified engine row under its sealed right, when that was asked for; any other row that
    /// its links gave a right, under that one. Null when the application's question faulted: then nothing is shown.
    /// </summary>
    private async Task<List<ActualEvent>?> ShownAsync(List<ReadRow> rows, HashSet<Guid> requested, CancellationToken ct)
    {
        IReadOnlyDictionary<Guid, Guid?> verified;
        try
        {
            verified = await EvaluateActionJobHandler.VerifiedRightsAsync(_entities, rows.Where(r => r.SaysEngine).Select(r => r.Event.EventId).ToList(), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-TIMELINE] the engine rows could not be checked ({ExceptionType}); nothing returned", ex.GetType().Name);
            return null;
        }

        var shown = new List<ActualEvent>(rows.Count);
        int notVerified = 0, notAskedFor = 0;
        foreach (var row in rows)
        {
            var isVerified = verified.TryGetValue(row.Event.EventId, out var sealedRight);
            if (row.SaysEngine && !isVerified)
            {
                notVerified++;
            }

            if (sealedRight is { } right)
            {
                if (requested.Contains(right))
                {
                    shown.Add(row.Event with { RightId = right, Verified = true });
                }
                else
                {
                    notAskedFor++;
                }
            }
            else if (row.ByItsLinks)
            {
                shown.Add(row.SaysEngine ? row.Event with { Verified = false } : row.Event);
            }
        }

        if (notVerified + notAskedFor > 0)
        {
            _logger.LogWarning("[RULES-TIMELINE] {NotVerified} engine row(s) not verified; {NotAskedFor} verified row(s) of a right not asked for, not shown", notVerified, notAskedFor);
        }

        return shown;
    }

    /// <summary>
    /// The FetchXML of one read: the events whose own right is one of <paramref name="rights"/>, OR whose catalog kind is Task and whose
    /// regarding event is an Action whose right is one of them, OR whose engine right is one of them. A row's kind is its type lookup's; only a row with NO type lookup takes the kind of
    /// the type row with its code (an engine Task: the engine writes only the code), the rule <see cref="EventOf"/> labels by. The type links and the
    /// Action are OUTER links, many-to-one, so a row is never doubled; an Action the caller cannot read is a null link and fails the second arm.
    /// The Action's own kind is read through two more outer links (its lookup, its code) under the Action link, by the same rule. They select the kind, so
    /// that <see cref="EventOf"/> can tell a row the second arm found from one that only its engine right found. This is the one method that finds rows by the
    /// engine right (ArchTest <c>EngineRightStampGuardTests</c>); it only says which rows <see cref="ShownAsync"/> asks about.
    /// A docket candidate is left out by its type code, whichever arm finds it (task 500b): the review queue lists it.
    /// </summary>
    internal static string FetchXmlOf(IReadOnlyList<Guid> rights)
    {
        static IEnumerable<XElement> RightValues(IReadOnlyList<Guid> ids) =>
            ids.Select(id => new XElement("value", id.ToString("D", CultureInfo.InvariantCulture)));

        static XElement KindIs(string alias, EventTypeCatalogKind kind) =>
            new("condition", new XAttribute("entityname", alias), new XAttribute("attribute", CatalogKindColumn), new XAttribute("operator", "eq"),
                new XAttribute("value", (int)kind));

        static XElement TypeLink(string alias, string from, string to) =>
            new("link-entity",
                new XAttribute("name", EventTypeTable), new XAttribute("from", from), new XAttribute("to", to),
                new XAttribute("link-type", "outer"), new XAttribute("alias", alias),
                new XElement("attribute", new XAttribute("name", CatalogKindColumn)));

        // "The row has no type lookup" (on the event, or on the linked Action).
        static XElement NoLookup(string? entityName)
        {
            var condition = new XElement("condition", new XAttribute("attribute", EventTypeLookup), new XAttribute("operator", "null"));
            if (entityName is not null)
            {
                condition.Add(new XAttribute("entityname", entityName));
            }

            return condition;
        }

        return new XElement(
            "fetch",
            new XAttribute("count", MaxRows),
            new XAttribute("page", 1),
            new XElement(
                "entity",
                new XAttribute("name", EventTable),
                Select.Append(EngineEventColumns.EngineRight).Select(c => new XElement("attribute", new XAttribute("name", c))),
                TypeLink(TypeAlias, EventTypeTable + "id", EventTypeLookup),
                TypeLink(TypeByCodeAlias, TypeCodeColumn, TypeCodeColumn),
                new XElement(
                    "link-entity",
                    new XAttribute("name", EventTable), new XAttribute("from", EventIdColumn), new XAttribute("to", RegardingEventColumn),
                    new XAttribute("link-type", "outer"), new XAttribute("alias", ActionAlias),
                    new XElement("attribute", new XAttribute("name", EngineEventRegardingLock.RightColumn)),
                    new XElement("attribute", new XAttribute("name", EventTypeLookup)),
                    TypeLink(ActionTypeAlias, EventTypeTable + "id", EventTypeLookup),
                    TypeLink(ActionTypeByCodeAlias, TypeCodeColumn, TypeCodeColumn)),
                new XElement(
                    "filter",
                    new XAttribute("type", "or"),
                    new XElement(
                        "condition",
                        new XAttribute("attribute", EngineEventRegardingLock.RightColumn), new XAttribute("operator", "in"),
                        RightValues(rights)),
                    new XElement(
                        "condition",
                        new XAttribute("attribute", EngineEventColumns.EngineRight), new XAttribute("operator", "in"),
                        RightValues(rights)),
                    new XElement(
                        "filter",
                        new XAttribute("type", "and"),
                        new XElement(
                            "filter",
                            new XAttribute("type", "or"),
                            KindIs(TypeAlias, EventTypeCatalogKind.Task),
                            new XElement("filter", new XAttribute("type", "and"), NoLookup(null), KindIs(TypeByCodeAlias, EventTypeCatalogKind.Task))),
                        new XElement(
                            "condition",
                            new XAttribute("entityname", ActionAlias), new XAttribute("attribute", EngineEventRegardingLock.RightColumn), new XAttribute("operator", "in"),
                            RightValues(rights)),
                        new XElement(
                            "filter",
                            new XAttribute("type", "or"),
                            KindIs(ActionTypeAlias, EventTypeCatalogKind.Action),
                            new XElement("filter", new XAttribute("type", "and"), NoLookup(ActionAlias), KindIs(ActionTypeByCodeAlias, EventTypeCatalogKind.Action))))),
                new XElement(
                    "filter",
                    new XAttribute("type", "or"),
                    new XElement("condition", new XAttribute("attribute", TypeCodeColumn), new XAttribute("operator", "null")),
                    new XElement(
                        "condition",
                        new XAttribute("attribute", TypeCodeColumn), new XAttribute("operator", "ne"), new XAttribute("value", DocketCandidate.TypeCode)))))
            .ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>
    /// A row of the caller's read. <paramref name="Event"/>'s right is the one its links give it (<paramref name="ByItsLinks"/>), or the engine right it
    /// names, which counts only once the application verified the row. <paramref name="SaysEngine"/>: the row carries an engine mark the caller can read (the
    /// question <see cref="EvaluateActionJobHandler.ClaimsEngine"/> asks, without the seal).
    /// </summary>
    private sealed record ReadRow(ActualEvent Event, bool ByItsLinks, bool SaysEngine);

    /// <summary>
    /// One row, or null when it names no event id or none of the <paramref name="requested"/> rights (a row the filter cannot have returned).
    /// By its links, an event's right is its own lookup, or, for a Task found through its Action, that Action's right; whichever of the two was asked for
    /// (a Task whose own right and whose Action's right differ is shown under the one the caller asked about, never under a right they did not).
    /// </summary>
    private static ReadRow? EventOf(JsonElement row, IReadOnlySet<Guid> requested)
    {
        // The kind is the type LOOKUP's when the row has one (even when that type row gives no kind: then the row is an Event, never read from its code);
        // only a row with no lookup takes the kind of the type row holding its code. The filter decides the same way.
        var hasLookup = TextOf(row, "_" + EventTypeLookup + "_value") is not null;
        var kind = KindOf(LinkedIntOf(row, hasLookup ? TypeAlias : TypeByCodeAlias, CatalogKindColumn));
        var actionHasLookup = LinkedGuidOf(row, ActionAlias, EventTypeLookup) is not null;
        var actionKind = KindOf(LinkedIntOf(row, actionHasLookup ? ActionTypeAlias : ActionTypeByCodeAlias, CatalogKindColumn));

        Guid? Asked(Guid? right) => right is { } id && requested.Contains(id) ? id : null;
        var byItsLinks = Asked(GuidOf(row, RightValueColumn))
                         ?? (kind == ActualEventKind.Task && actionKind == ActualEventKind.Action
                             ? Asked(LinkedGuidOf(row, ActionAlias, EngineEventRegardingLock.RightColumn))
                             : null);
        var engineRight = GuidOf(row, $"_{EngineEventColumns.EngineRight}_value");
        if (GuidOf(row, EventIdColumn) is not { } eventId || (byItsLinks ?? Asked(engineRight)) is not { } rightId)
        {
            return null;
        }

        var ruleKey = TextOf(row, EngineEventColumns.RuleKey);
        var ruleVersionText = TextOf(row, EngineEventColumns.RuleVersion);
        int? ruleVersion = int.TryParse(ruleVersionText, NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v >= 1 ? v : null;

        // The same test as EngineEventColumns.IsEngineStamped: origin Engine AND every required stamp (an origin of Engine alone grants nothing).
        var ofEngineOrigin = IntOf(row, EngineEventColumns.Source) == EngineEventColumns.EngineSourceValue;
        string?[] stamps = [ruleKey, ruleVersionText, TextOf(row, EngineEventColumns.ReleaseId), TextOf(row, EngineEventColumns.ContentHash)];
        var stamped = ofEngineOrigin && stamps.All(s => s is not null);
        var saysEngine = ofEngineOrigin || stamps.Any(s => s is not null) || engineRight is not null;

        return new ReadRow(new ActualEvent(
            eventId, rightId, kind, TextOf(row, TypeCodeColumn), TextOf(row, NameColumn), IntOf(row, StatusColumn),
            DateOf(row, "sprk_basedate"), DateOf(row, EventStateColumns.DueDate), DateOf(row, EngineEventColumns.FinalDueDate), DateOf(row, EventStateColumns.CompletedDate),
            stamped, ruleKey, ruleVersion, TextOf(row, EngineEventColumns.MemberKey), TextOf(row, EngineEventColumns.BlockId), GuidOf(row, SourceActionValueColumn),
            TextOf(row, EngineEventColumns.IntentKey), TextOf(row, EngineEventColumns.ReleaseId)), byItsLinks is not null, saysEngine);
    }

    private static ActualEventKind KindOf(int? catalogKind) => catalogKind switch
    {
        (int)EventTypeCatalogKind.Action => ActualEventKind.Action,
        (int)EventTypeCatalogKind.Task => ActualEventKind.Task,
        _ => ActualEventKind.Event,
    };

    /// <summary>
    /// A linked row's column as a FetchXML answer carries it: <c>alias.column</c> (the Web API's spelling; <c>alias_x002e_column</c> where the dot is
    /// escaped; a lookup also as <c>alias._column_value</c>).
    /// </summary>
    private static JsonElement? LinkedOf(JsonElement row, string alias, string column)
    {
        foreach (var key in new[] { $"{alias}.{column}", $"{alias}_x002e_{column}", $"{alias}._{column}_value" })
        {
            if (row.TryGetProperty(key, out var element))
            {
                return element;
            }
        }

        return null;
    }

    private static int? LinkedIntOf(JsonElement row, string alias, string column) =>
        LinkedOf(row, alias, column) is { ValueKind: JsonValueKind.Number } element && element.TryGetInt32(out var value) ? value : null;

    private static Guid? LinkedGuidOf(JsonElement row, string alias, string column) =>
        LinkedOf(row, alias, column) is { ValueKind: JsonValueKind.String } element && System.Guid.TryParse(element.GetString(), out var id) && id != System.Guid.Empty ? id : null;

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
}
