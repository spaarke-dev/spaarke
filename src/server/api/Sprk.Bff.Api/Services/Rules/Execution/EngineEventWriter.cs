using System.Data;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;


namespace Sprk.Bff.Api.Services.Rules.Execution;

/// <summary>The kind of engine run a write belongs to. <see cref="Unknown"/> is never a route: it is refused.</summary>
internal enum EngineRunKind
{
    Unknown = 0,

    /// <summary>The per-Action evaluation and executor run (tasks 401, 402).</summary>
    Evaluation = 1,

    /// <summary>A recalculation change set (task 413).</summary>
    Recalculation = 2,

    /// <summary>A docket build over imported matters (task 415).</summary>
    DocketBuild = 3,

    /// <summary>Applying a new release (task 210 onwards).</summary>
    ReleaseApply = 4,

    /// <summary>
    /// A person accepting a held field change (task 404): the run id is the held change's own event id, and the write is the person's
    /// (<see cref="EngineEventUpdate.AcceptedBy"/> is required), recorded as an override in the field's provenance.
    /// </summary>
    HeldChangeAccept = 5,
}

/// <summary>
/// The engine route a write comes from: which run, of which kind. A write that cannot name both is refused (ADR-002: when the caller route
/// is unknown the write fails closed). Ids only (ADR-015).
/// </summary>
internal sealed record EngineRunRoute(EngineRunKind Kind, Guid RunId)
{
    /// <summary>True only for a defined, known kind and a run id.</summary>
    internal bool IsKnown => Kind != EngineRunKind.Unknown && Enum.IsDefined(Kind) && RunId != Guid.Empty;
}

/// <summary>
/// The provenance every engine write carries (FR-14): the rule key, rule version, release and content hash are required; the engine and
/// calendar versions are written when given.
/// </summary>
internal sealed record EngineEventStamp(string RuleKey, string RuleVersion, string ReleaseId, string ContentHash)
{
    public string? EngineVersion { get; init; }

    public string? CalendarVersion { get; init; }

    /// <summary>Why the stamp cannot be written, or <see langword="null"/> when it can. A missing or malformed required stamp fails.</summary>
    internal string? Problem()
    {
        if (!Fits(RuleKey, EngineEventColumns.RuleKeyMaxLength)
            || !Fits(RuleVersion, EngineEventColumns.VersionMaxLength)
            || !Fits(ReleaseId, EngineEventColumns.ReleaseIdMaxLength)
            || !Fits(ContentHash, EngineEventColumns.ContentHashMaxLength))
        {
            return "the rule key, rule version, release id and content hash are all required, within their column lengths";
        }

        if (!Spaarke.Rules.Canonical.ContentHash.IsWellFormed(ContentHash))
            return "the content hash is not a well-formed release content hash";

        return (EngineVersion is not null && !Fits(EngineVersion, EngineEventColumns.VersionMaxLength))
               || (CalendarVersion is not null && !Fits(CalendarVersion, EngineEventColumns.VersionMaxLength))
            ? "the engine and calendar versions, when given, must be non-empty and within their column lengths"
            : null;
    }

    private static bool Fits(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max;
}

/// <summary>
/// One engine update of an existing event. Its field members ARE the <c>sprk_event</c> part of the <c>UpdateField</c> allow-list (task 404,
/// as task 305 handed off: here, never in a second writer): <see cref="FinalDueDate"/> (Path A) and <see cref="BaseDate"/>
/// (<c>notes/block-id-and-field-writes.md</c> section 4.1, the "yes" rows). No other non-stamp column can be named, so a field not on the
/// list cannot reach the write. <c>Outcomes/Fields/FieldAllowList</c> maps a field path onto these members.
/// </summary>
internal sealed record EngineEventUpdate(Guid EventId, EngineEventStamp Stamp)
{
    /// <summary>The statutory bar (Date Only). Null: not changed.</summary>
    public DateOnly? FinalDueDate { get; init; }

    /// <summary>The base date (Date Only; anchor-date recalculation, task 413). Null: not changed.</summary>
    public DateOnly? BaseDate { get; init; }

    /// <summary>
    /// The person (system user id) accepting a held change. Required when the route is <see cref="EngineRunKind.HeldChangeAccept"/>, and
    /// refused on any other route: only an acceptance writes as a person.
    /// </summary>
    public Guid? AcceptedBy { get; init; }

    /// <summary>
    /// <see cref="EngineRunKind.HeldChangeAccept"/> only (ignored on any other route): the value the held change was raised over
    /// (<see langword="null"/>: the field was empty). The acceptance is refused as stale
    /// (<see cref="Outcomes.Fields.AcceptHeldChangeService.HeldChangeStaleCode"/>) unless every field still holds it in the row this write
    /// reads, the same read the conditional update is bound to, so a newer value is never overwritten by an older proposal (task 404 review F1).
    /// </summary>
    public DateOnly? RaisedOver { get; init; }

    /// <summary>The allow-listed fields this update asks to change, in a fixed order (column, proposed value).</summary>
    internal IEnumerable<(string Column, DateOnly Value)> Fields()
    {
        if (FinalDueDate is { } finalDue)
            yield return (EngineEventColumns.FinalDueDate, finalDue);
        if (BaseDate is { } baseDate)
            yield return (EngineEventColumns.BaseDate, baseDate);
    }
}

/// <summary>How an engine write ended.</summary>
internal enum EngineEventWriteOutcome
{
    /// <summary>The row was written (the stamps, and every field not held).</summary>
    Written,

    /// <summary>Every field the update asked for was held by the manual-value guard: nothing was written.</summary>
    Held,

    /// <summary>An invariant refused the write: nothing was written (<see cref="EngineEventWriteResult.ReasonCode"/>).</summary>
    Refused,

    /// <summary>The event does not exist (or the engine identity cannot read it): nothing was written.</summary>
    NotFound,

    /// <summary>The row changed between the read and the write: nothing was written; the caller re-reads and retries.</summary>
    Conflict,
}

/// <summary>The result: outcome, reason code (refusals and conflicts), the columns written and the fields held.</summary>
internal sealed record EngineEventWriteResult(
    EngineEventWriteOutcome Outcome,
    string? ReasonCode,
    IReadOnlyList<string> Written,
    IReadOnlyList<EngineHeldField> Held)
{
    private static readonly IReadOnlyDictionary<string, object?> NoValues = new Dictionary<string, object?>();

    /// <summary>
    /// Task 404: the stored value of each held field as read (null when empty), so the caller's held change can show the old value beside the
    /// new one. Client data: written only into the held change's own Dataverse row, never logged (ADR-015).
    /// </summary>
    public IReadOnlyDictionary<string, object?> HeldCurrentValues { get; init; } = NoValues;

    internal static EngineEventWriteResult Refused(string code) => new(EngineEventWriteOutcome.Refused, code, [], []);
}

/// <summary>A field the guard held, with its reason code.</summary>
internal sealed record EngineHeldField(string Column, string? ReasonCode);

/// <summary>
/// THE engine route for writes to an existing <c>sprk_event</c> (spaarke-rules-engine-r1 task 305; FR-14, FR-17; ontology D-27 / D-63 Path A):
/// the single owner of the engine stamps after create and of the engine's write of <c>sprk_finalduedate</c>. Every generic writer refuses the
/// stamp columns (<see cref="EngineEventColumns.WriterOnly"/> registered as <c>RecordTableRule.WriterOnlyColumns</c>), and the user due-date
/// route (<c>EventDueAssigneeWrite</c>) and the Do-lane executors never name the final due date. This class is the only BFF path that
/// changes a stamp on an existing row, and the only ENGINE path that writes the final due date. The generic person writers (the chat update
/// tool, the child-record update, a confirmed proposal) can still write <c>sprk_finalduedate</c> as a manual value (FR-17: manual values win;
/// the guard then holds every later engine write over it); whether they must refuse it on an engine Task is owner question Q-305-2 (task 305 notes).
/// </summary>
/// <remarks>
/// <para><b>Order of checks (each fails closed; nothing is written on a refusal).</b> (1) the route names a known run kind and a run id,
/// else <see cref="RouteUnknownCode"/>; an acceptance route names its person and no other route does, else
/// <see cref="AcceptWithoutPersonCode"/> (task 404); (2) the stamp carries the four required values, well formed, else <see cref="StampIncompleteCode"/>;
/// (3) the row is read app-only with its row version; absent is <see cref="EngineEventWriteOutcome.NotFound"/>; (4) the row is an engine Task
/// (<see cref="EngineEventColumns.IsEngineStamped"/>), else <see cref="NotEngineEventCode"/>: the final due date of a person's Task is never
/// the engine's; (5) the stamp names the row's own rule key (identity stamps never change), else <see cref="RuleKeyMismatchCode"/>; (6) on an
/// acceptance, each field still holds the value its held change was raised over (<see cref="EngineEventUpdate.RaisedOver"/>), else refused
/// stale (task 404); then the manual-value guard decides each field (a hold is reported, never overwritten); (7) one conditional update of the
/// stamps (an acceptance stamps only its run id), the admitted
/// fields and their provenance (<c>sprk_fieldprovenance</c>, task 404: only for a value that changes), applied only while the row version is the one read, so a person's edit in between is a <see cref="EngineEventWriteOutcome.Conflict"/>,
/// never overwritten, and a row deleted in between (Dataverse <c>0x80040217</c>) is <see cref="EngineEventWriteOutcome.NotFound"/> (task 404).</para>
/// <para><b>Creates.</b> The engine create (task 403) takes its stamp columns from <see cref="CreateStampColumns"/>, so the create and the
/// update stamp one way. <b>DI.</b> Not registered by task 305 (it owns no <c>RulesModule</c> area); the executor area registers it with
/// task 404's guard, or with <see cref="FailClosedManualValueGuard"/> until then.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>EventDueAssigneeWrite</c> (the user's due date and assignee,
/// as the caller), <c>UpdateRecordActionCore</c> (generic, refuses these columns by design), the complete core. (2) Extension: the user route
/// must keep refusing the final due date (Path A) and the generic writers must keep refusing the stamps, so neither can be widened; one
/// engine-only writer is the narrow fit. (3) Cost of doing nothing: the engine could not set the statutory bar or re-stamp a recalculated Task
/// (FR-14), or would do it through a generic path that a playbook could also use.</para>
/// </remarks>
internal sealed class EngineEventWriter
{
    internal const string RouteUnknownCode = "engine_write.route_unknown";
    internal const string StampIncompleteCode = "engine_write.stamp_incomplete";
    internal const string NotEngineEventCode = "engine_write.not_engine_event";
    internal const string RuleKeyMismatchCode = "engine_write.rule_key_mismatch";
    internal const string RowVersionUnknownCode = "engine_write.row_version_unknown";
    internal const string RowChangedCode = "engine_write.row_changed";
    internal const string InvalidEventCode = "engine_write.invalid_event";
    internal const string AcceptWithoutPersonCode = "engine_write.accept_without_person";

    private const string VersionNumberColumn = "versionnumber";

    private readonly IGenericEntityService _dataverse;
    private readonly IEngineManualValueGuard _manualValues;
    private readonly ILogger<EngineEventWriter> _logger;

    public EngineEventWriter(IGenericEntityService dataverse, IEngineManualValueGuard manualValues, ILogger<EngineEventWriter> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _manualValues = manualValues ?? throw new ArgumentNullException(nameof(manualValues));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The stamp columns of an engine CREATE, origin Engine included (SDK attribute values). Throws when the route or the stamp is not
    /// writable: an engine create without its stamps must fail (FR-14), never be written bare.
    /// </summary>
    internal static IReadOnlyDictionary<string, object> CreateStampColumns(EngineRunRoute route, EngineEventStamp stamp)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(stamp);
        if (!route.IsKnown)
            throw new InvalidOperationException($"{RouteUnknownCode}: an engine create must name a known run kind and a run id.");
        if (stamp.Problem() is { } problem)
            throw new InvalidOperationException($"{StampIncompleteCode}: {problem}.");

        var columns = StampColumns(route, stamp);
        columns[EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue);
        return columns;
    }

    /// <summary>Applies one engine update to an existing event (see the class remarks for the order of checks).</summary>
    internal async Task<EngineEventWriteResult> UpdateAsync(EngineRunRoute route, EngineEventUpdate update, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(update);

        if (route is null || !route.IsKnown)
        {
            _logger.LogWarning("[RULES-WRITE] Refused an engine event write with no known route: event {EventId}.", update.EventId);
            return EngineEventWriteResult.Refused(RouteUnknownCode);
        }

        if (update.EventId == Guid.Empty)
            return EngineEventWriteResult.Refused(InvalidEventCode);

        // Task 404: only an acceptance writes as a person, and it must name that person.
        if ((route.Kind == EngineRunKind.HeldChangeAccept) != (update.AcceptedBy is { } person && person != Guid.Empty))
        {
            _logger.LogWarning("[RULES-WRITE] Refused an engine event write whose person does not match its route: event {EventId}, run {RunId}.",
                update.EventId, route.RunId);
            return EngineEventWriteResult.Refused(AcceptWithoutPersonCode);
        }

        if (update.Stamp is null || update.Stamp.Problem() is not null)
        {
            _logger.LogWarning("[RULES-WRITE] Refused an engine event write with an incomplete stamp: event {EventId}, run {RunId}.",
                update.EventId, route.RunId);
            return EngineEventWriteResult.Refused(StampIncompleteCode);
        }

        var row = await ReadAsync(update.EventId, ct).ConfigureAwait(false);
        if (row is null)
            return new EngineEventWriteResult(EngineEventWriteOutcome.NotFound, null, [], []);

        if (!EngineEventColumns.IsEngineStamped(row))
        {
            _logger.LogWarning("[RULES-WRITE] Refused an engine write to an event that is not an engine Task: event {EventId}, run {RunId}.",
                update.EventId, route.RunId);
            return EngineEventWriteResult.Refused(NotEngineEventCode);
        }

        if (!string.Equals(row.GetAttributeValue<string>(EngineEventColumns.RuleKey), update.Stamp.RuleKey, StringComparison.Ordinal))
        {
            _logger.LogWarning("[RULES-WRITE] Refused an engine write whose rule key is not the event's: event {EventId}, run {RunId}.",
                update.EventId, route.RunId);
            return EngineEventWriteResult.Refused(RuleKeyMismatchCode);
        }

        var version = row.RowVersion
            ?? (row.GetAttributeValue<long?>(VersionNumberColumn) is { } number
                ? number.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : null);
        if (string.IsNullOrWhiteSpace(version))
            return EngineEventWriteResult.Refused(RowVersionUnknownCode);

        var fields = new Dictionary<string, object>(StringComparer.Ordinal);
        var held = new List<EngineHeldField>();
        var heldValues = new Dictionary<string, object?>(StringComparer.Ordinal);
        var changed = new List<(string Column, DateOnly Value)>();
        foreach (var (column, proposed) in update.Fields())
        {
            var current = row.GetAttributeValue<DateTime?>(column) is { } stored ? DateOnly.FromDateTime(stored) : (DateOnly?)null;

            // Task 404 review F1: an acceptance applies only over the value its held change was raised over (or is a repeat that finds its
            // own value already written). Anything else is a newer value the proposal never saw: refused, nothing written.
            if (route.Kind == EngineRunKind.HeldChangeAccept && current != update.RaisedOver && current != proposed)
            {
                _logger.LogInformation("[RULES-WRITE] Refused a stale held-change acceptance: the value changed since it was raised: event {EventId}, run {RunId}.",
                    update.EventId, route.RunId);
                return EngineEventWriteResult.Refused(Outcomes.Fields.AcceptHeldChangeService.HeldChangeStaleCode);
            }

            var decision = await _manualValues.DecideAsync(
                new EngineFieldWrite(update.EventId, column, current, proposed, row, route), ct).ConfigureAwait(false);
            if (decision.Kind == EngineFieldDecisionKind.Write)
            {
                fields[column] = AsCalendarDate(proposed);

                // Task 404: an unchanged value keeps its provenance (re-stamping it would turn a person's value into the engine's).
                if (current != proposed)
                    changed.Add((column, proposed));
            }
            else
            {
                held.Add(new EngineHeldField(column, decision.ReasonCode));
                heldValues[column] = current;
            }
        }

        if (fields.Count == 0 && held.Count > 0)
            return new EngineEventWriteResult(EngineEventWriteOutcome.Held, null, [], held) { HeldCurrentValues = heldValues };

        // Task 404: the provenance of every changed field (FR-17): who wrote it (the engine, or a person accepting a held change, recorded as
        // an override), the value's hash, the run and the time. Written in the same conditional update as the values, so the two cannot drift.
        if (changed.Count > 0)
        {
            fields[EngineEventColumns.FieldProvenance] = Outcomes.Fields.FieldProvenance.With(
                row.GetAttributeValue<string>(EngineEventColumns.FieldProvenance),
                changed.Select(c => (c.Column, ProvenanceEntry(route, update, c.Value))));
        }

        foreach (var (column, value) in StampColumns(route, update.Stamp))
        {
            // The identity stamps were checked above (the rule key) or are the create's alone: an update never rewrites them. An acceptance
            // (task 404 review K4) is a person's write, not a rule's: it stamps only its run id, so the row keeps the rule version, release and
            // content hash of the engine write that produced it (the held change's stamp may be older).
            if (!EngineEventColumns.IdentityStamps.Contains(column)
                && (route.Kind != EngineRunKind.HeldChangeAccept || column == EngineEventColumns.RunId))
            {
                fields[column] = value;
            }
        }

        try
        {
            await _dataverse.UpdateIfRowVersionMatchesAsync(EngineEventColumns.Table, update.EventId, version, fields, ct).ConfigureAwait(false);
        }
        catch (DBConcurrencyException)
        {
            _logger.LogInformation("[RULES-WRITE] The event changed between the read and the engine write; nothing written: event {EventId}, run {RunId}.",
                update.EventId, route.RunId);
            return new EngineEventWriteResult(EngineEventWriteOutcome.Conflict, RowChangedCode, [], held) { HeldCurrentValues = heldValues };
        }
        catch (Exception ex) when (ex is not OperationCanceledException && DataverseServiceClientImpl.IsRecordNotFound(ex))
        {
            // Task 404 (task 305 review known limit): the row was deleted between the read and the write. Nothing was written; the
            // event is gone, so the answer is NotFound, as for a row absent at the read, never a fault the job retries.
            _logger.LogInformation("[RULES-WRITE] The event was deleted between the read and the engine write; nothing written: event {EventId}, run {RunId}.",
                update.EventId, route.RunId);
            return new EngineEventWriteResult(EngineEventWriteOutcome.NotFound, null, [], held) { HeldCurrentValues = heldValues };
        }

        _logger.LogInformation("[RULES-WRITE] Engine write applied: event {EventId}, run {RunId}, {Count} column(s), {Held} held.",
            update.EventId, route.RunId, fields.Count, held.Count);
        return new EngineEventWriteResult(EngineEventWriteOutcome.Written, null, fields.Keys.Order(StringComparer.Ordinal).ToList(), held)
        {
            HeldCurrentValues = heldValues,
        };
    }

    /// <summary>
    /// Task 404: the provenance column of an engine CREATE, for the allow-listed fields the create sets (<c>sprk_finalduedate</c>,
    /// <c>sprk_basedate</c> as <c>yyyy-MM-dd</c> text): each is recorded as the engine's, so a later engine write may change its own value and a
    /// person's edit after it reads as manual (the hash no longer matches). Empty when the create sets none of them.
    /// </summary>
    internal static IReadOnlyDictionary<string, object> CreateProvenanceColumns(EngineRunRoute route, IReadOnlyDictionary<string, object?> columns)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(columns);
        var entries = new List<(string Column, Outcomes.Fields.FieldProvenanceEntry Entry)>();
        foreach (var column in (string[])[EngineEventColumns.FinalDueDate, EngineEventColumns.BaseDate])
        {
            if (columns.TryGetValue(column, out var value) && value is string text
                && DateOnly.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date))
            {
                entries.Add((column, Outcomes.Fields.FieldProvenanceEntry.For(Outcomes.Fields.FieldValueSource.Engine, date, route.RunId)));
            }
        }

        return entries.Count == 0
            ? new Dictionary<string, object>(StringComparer.Ordinal)
            : new Dictionary<string, object>(StringComparer.Ordinal) { [EngineEventColumns.FieldProvenance] = Outcomes.Fields.FieldProvenance.With(null, entries) };
    }

    /// <summary>The provenance of one field this update changes: the engine's, or a person's accepted override.</summary>
    private static Outcomes.Fields.FieldProvenanceEntry ProvenanceEntry(EngineRunRoute route, EngineEventUpdate update, DateOnly value) =>
        route.Kind == EngineRunKind.HeldChangeAccept
            ? Outcomes.Fields.FieldProvenanceEntry.For(Outcomes.Fields.FieldValueSource.Human, value, route.RunId) with
            {
                Override = true,
                HeldChange = route.RunId.ToString("D"),
                AcceptedBy = update.AcceptedBy?.ToString("D"),
            }
            : Outcomes.Fields.FieldProvenanceEntry.For(Outcomes.Fields.FieldValueSource.Engine, value, route.RunId);

    /// <summary>The stamp columns both writes carry (no origin: an update never changes it).</summary>
    private static Dictionary<string, object> StampColumns(EngineRunRoute route, EngineEventStamp stamp)
    {
        var columns = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [EngineEventColumns.RuleKey] = stamp.RuleKey,
            [EngineEventColumns.RuleVersion] = stamp.RuleVersion,
            [EngineEventColumns.ReleaseId] = stamp.ReleaseId,
            [EngineEventColumns.ContentHash] = stamp.ContentHash,
            [EngineEventColumns.RunId] = route.RunId.ToString("D"),
        };
        if (stamp.EngineVersion is { } engineVersion)
            columns[EngineEventColumns.EngineVersion] = engineVersion;
        if (stamp.CalendarVersion is { } calendarVersion)
            columns[EngineEventColumns.CalendarVersion] = calendarVersion;
        return columns;
    }

    /// <summary>The row with the columns the checks read and its version; <see langword="null"/> when it does not exist.</summary>
    private async Task<Entity?> ReadAsync(Guid eventId, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table)
        {
            ColumnSet = new ColumnSet(
                EngineEventColumns.Source, EngineEventColumns.RuleKey, EngineEventColumns.RuleVersion, EngineEventColumns.ReleaseId,
                EngineEventColumns.ContentHash, EngineEventColumns.FieldProvenance, EngineEventColumns.FinalDueDate, EngineEventColumns.BaseDate,
                VersionNumberColumn,
                "modifiedby", "modifiedon"),
            TopCount = 1,
            NoLock = false,
        };
        query.Criteria.AddCondition($"{EngineEventColumns.Table}id", ConditionOperator.Equal, eventId);
        return (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
    }

    /// <summary>A Date Only value as the SDK stores it: midnight, Unspecified (task 098: a Local value would shift the date).</summary>
    private static DateTime AsCalendarDate(DateOnly date) => date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
}
