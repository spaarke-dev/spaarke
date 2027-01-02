using System.Globalization;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;

namespace Sprk.Bff.Api.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 408b (uac-r2 ruling 2026-12-11; ip-contract-alignment §17): the pre-write check every generic BFF
/// UPDATE of an existing <c>sprk_event</c> asks before it writes. On a row whose STORED origin (<c>sprk_source</c>) is System (1) or
/// Engine (5), the right and family it is about (<c>sprk_regardingipright</c>, <c>sprk_regardingipfamily</c>) and its type
/// (<c>sprk_eventtypecode</c>, <c>sprk_eventtype_ref</c>) are fixed after create: an update naming any of them is refused and nothing is
/// written, whoever writes and whatever the value. A person's own event (origin User or any other value) keeps the ordinary re-filing
/// and re-typing until deadlines were made from it (task 405ag, below). The rules engine's interactive commit and its evaluation job read the
/// Action's stored right; this lock is what makes that stored right trustworthy.
/// <list type="bullet">
/// <item>Task 405ag, a person's Action: when an engine row names it as its source, whatever that row's state, or when an evaluation run for its
/// stored right is recorded, a REAL change of one of the four columns is refused with <see cref="HasDeadlinesReasonCode"/> (HTTP 409). Sending the
/// stored value again is no change, and the right's own family as it is now is a restamp: both pass. The one change that is allowed is the way back:
/// to the right that every engine row of the Action is verified and sealed to, on the row version read here (<see cref="EngineEventWayBack"/>).</item>
/// <item>Task 405ag, one of IP's own Actions (<see cref="IpCreatingActionWriter.IsIpAction"/>): every real change is refused with
/// <see cref="LockedReasonCode"/>, with or without engine rows, except to the right the Action was made for
/// (<see cref="IpCreatingActionWriter.IsActionOfRight"/>), under the same conditions.</item>
/// <item>Task 405ag, after the write: when a real change of a person's Action was let through and no engine row named the Action, the writer has the rows
/// read once more when its write is done (<see cref="SignalAfterWrite"/>). A row there is now is logged; the writer's answer never depends on it.</item>
/// <item>Each read of task 405ag is the application's. One that cannot be made refuses with <see cref="CheckUnavailable"/>. For a writer that leaves
/// the access check to Dataverse, the person's own read of the row comes before any answer of task 405ag.</item>
/// <item>Task 405h: on an engine row the base date (<c>sprk_basedate</c>) is fixed for these writers too, with a code of its own
/// (<see cref="BaseDateReasonCode"/>, HTTP 409). A row is an engine row when its stored origin is Engine (5) or it carries a seal
/// (<c>sprk_engineseal</c>), whatever its origin says. A System row and a person's row keep an editable base date.</item>
/// <item>An update naming none of <see cref="LockedColumns"/> and no base date, or of another table, reads nothing and passes.</item>
/// <item>Otherwise the row, its origin and seal among it, is read app-only (the caller's own read rights decide nothing, and the request is never trusted
/// for it). Origin 1 or 5 refuses with <see cref="LockedReasonCode"/> (HTTP 409). A fault of that read, an origin of another type, or
/// no app-only reader refuses with <see cref="CheckUnavailable"/> (HTTP 503); a missing row refuses with <see cref="NotFound"/>, which
/// each writer answers as its usual not-found: never "not engine, so allow".</item>
/// </list>
/// A refusal is a <see cref="RecordOwnerResolution"/>, so an HTTP writer renders it with <c>ProblemDetailsHelper.RecordOwnerRefused</c>,
/// as it renders the private-message guard's. The writers that ask it are pinned by <c>EngineEventRegardingLockCensusTests</c>.
/// </summary>
/// <remarks>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <c>RecordTableRules.RefuseFixedAfterCreateColumns</c> (the shared
/// update gate: shape only, no record id, no read) and <c>PrivateMessageWriteGuard.RefuseUpdateAsync</c> (the same shape of row check for
/// a private message). (2) Extension: the shape gate cannot express a lock that depends on the stored row, and the private-message guard
/// is that table's rule; this is its sibling, asked at the same places, with the same fail-closed read. (3) Cost of doing nothing: a
/// generic update re-files an engine or system Action onto another right or family, or re-types it, and the engine's commit and
/// evaluation then act on a right the Action was never about.</para>
/// <para><b>Column names.</b> <c>sprk_regardingipright</c> and <c>sprk_regardingipfamily</c> are the IP module's columns (task 015,
/// live on DEV, not yet in SpaarkeMaster on this branch). <c>sprk_regardingipfamily</c> stays an ordinary filing lookup (uac-r2 ruling 2):
/// it is not writer-only and is frozen only here, on origin 1 or 5 rows.</para>
/// </remarks>
internal static class EngineEventRegardingLock
{
    /// <summary>The refusal code: the row is an engine or system event, so its right, family and type are fixed after create. HTTP 409.</summary>
    internal const string LockedReasonCode = "record_update.regarding_locked";

    /// <summary>
    /// The row's origin could not be read (a fault, an unreadable value, or no app-only reader), so whether the lock applies
    /// is unknown; nothing was written. It extends <see cref="LockedReasonCode"/>, so a query counting <c>regarding_locked</c> counts it.
    /// HTTP 503.
    /// </summary>
    internal const string CheckUnavailable = LockedReasonCode + ".check_unavailable";

    /// <summary>
    /// uac-r2 pass 1 on the lock (F1-a): the row the update names was not found, so nothing was written. Not retryable: each writer
    /// renders it as its usual not-found answer (the browser route's 404, the chat tool's not-found error, the generic writers'
    /// <c>RecordMissing</c>, the push's per-child not-found, Repair's <c>row_not_found</c>), never as the lock's 409 or the 503 of
    /// <see cref="CheckUnavailable"/>. It extends <see cref="LockedReasonCode"/> like the unavailable code.
    /// </summary>
    internal const string NotFound = LockedReasonCode + ".not_found";

    /// <summary>Task 405h: the update names the base date of an engine row. HTTP 409. It extends <see cref="LockedReasonCode"/> like the others.</summary>
    internal const string BaseDateReasonCode = LockedReasonCode + ".base_date";

    /// <summary>
    /// Task 405ag: the update changes the right, family or type of a person's Action from which deadlines were made, or for which the rules were run.
    /// HTTP 409. It extends <see cref="LockedReasonCode"/> like the others.
    /// </summary>
    internal const string HasDeadlinesReasonCode = LockedReasonCode + ".has_deadlines";

    /// <summary>What a person reads for <see cref="HasDeadlinesReasonCode"/> when an engine row names the Action. Each writer adds the closing full stop.</summary>
    internal const string HasDeadlinesReason =
        "Deadlines were already made from this Action, so its right, family and type can't be changed. Record a new Action on the right it belongs to";

    /// <summary>What a person reads for <see cref="HasDeadlinesReasonCode"/> when the rules were run for the Action and no engine row names it.</summary>
    internal const string HasRunReason =
        "The rules were already run for this Action, so its right, family and type can't be changed. Record a new Action on the right it belongs to. "
        + "If this one was recorded by mistake, have it deleted";

    /// <summary>The answer when the row is no longer at the version a way back was allowed on: nothing was written, try again.</summary>
    internal static RecordOwnerResolution ChangedSinceRead() => RecordOwnerResolution.Refused(CheckUnavailable, UnavailableReason);

    private const string UnavailableReason = "whether this event's right, family and type may change could not be checked; try again";

    /// <summary>What every writer says for <see cref="BaseDateReasonCode"/>.</summary>
    internal const string BaseDateReason = "the base date of this event is set by the rules engine and cannot be changed here";

    /// <summary>The right the event is about (IP task 015 schema).</summary>
    internal const string RightColumn = RulesEventColumns.RegardingRight;

    /// <summary>The family the event is about, or the stamp copied from its right (IP task 015 schema; a filing lookup).</summary>
    internal const string FamilyColumn = "sprk_regardingipfamily";

    /// <summary>The type code (text 100) the rules read.</summary>
    internal const string TypeCodeColumn = RulesEventColumns.TypeCode;

    /// <summary>The type lookup.</summary>
    internal const string TypeLookupColumn = RulesEventColumns.TypeLookup;

    /// <summary><c>sprk_source</c> System.</summary>
    internal const int SystemSourceValue = 1;

    /// <summary>The columns fixed after create on an origin 1 or 5 row. Lower case, as <see cref="SecureRootInheritance.NormalizeColumn"/> compares them.</summary>
    internal static readonly IReadOnlyList<string> LockedColumns = [RightColumn, FamilyColumn, TypeCodeColumn, TypeLookupColumn];

    private static readonly IReadOnlySet<string> LockedSet = new HashSet<string>(LockedColumns, StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlySet<int> LockedSources = new HashSet<int> { SystemSourceValue, EngineEventColumns.EngineSourceValue };

    /// <summary>
    /// Whether an update of <paramref name="table"/> writing <paramref name="columns"/> must ask the lock: the table is <c>sprk_event</c>
    /// and a column, in any key form (<c>column@odata.bind</c>, <c>_column_value</c>, a navigation name in any case), is in
    /// <see cref="LockedColumns"/> or is the base date (task 405h).
    /// </summary>
    internal static bool Triggers(string? table, IEnumerable<string> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var written = columns.ToArray();
        return NamesLocked(table, written) || NamesBaseDate(table, written);
    }

    private static bool NamesLocked(string? table, string[] columns) => IsEvent(table) && columns.Any(c => IsNamed(c, LockedSet.Contains));

    private static bool NamesBaseDate(string? table, string[] columns) =>
        IsEvent(table) && columns.Any(c => IsNamed(c, name => string.Equals(name, EngineEventColumns.BaseDate, StringComparison.OrdinalIgnoreCase)));

    private static bool IsEvent(string? table) => string.Equals(table?.Trim(), EngineEventColumns.Table, StringComparison.OrdinalIgnoreCase);

    private static bool IsNamed(string column, Func<string, bool> isOne) =>
        !string.IsNullOrWhiteSpace(column) && isOne(SecureRootInheritance.NormalizeColumn(column).Trim());

    /// <summary>
    /// The shape-only refusal, for a writer that reads no row (the work-product persister, uac-r2 ruling 4): an update of a
    /// <c>sprk_event</c> naming any of <see cref="LockedColumns"/> is refused whatever the row's origin, or <c>null</c>. Pure. The base date is
    /// not among them: whether it may change depends on the row, so that writer asks <see cref="RefuseUpdateAsync"/> for it (task 405h).
    /// </summary>
    internal static RecordOwnerResolution? RefuseLockedColumns(string? table, IEnumerable<string> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var written = columns.ToArray();
        if (!NamesLocked(table, written))
            return null;

        return RecordOwnerResolution.Refused(LockedReasonCode,
            $"{LockedNamed(written)} of an event is not changed by this write; an engine or system event keeps the right, family and type it was created with");
    }

    /// <summary>
    /// What a generic update writer throws for <paramref name="refusal"/> (the writers' existing "throw" contract): its code, and a
    /// message that names an update of an existing row and the reason, safe to surface.
    /// </summary>
    internal static RecordOwnerUnresolvedException UpdateRefused(string table, RecordOwnerResolution refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        var code = refusal.RefusalCode ?? CheckUnavailable;
        return new RecordOwnerUnresolvedException(table, code, $"The {table} was not updated: {refusal.Reason} ({code}).");
    }

    /// <summary>
    /// The pre-write check: <c>null</c> when the update may be written; otherwise the refusal and nothing may be written. An update that
    /// does not <see cref="Triggers"/> reads nothing. Otherwise the row is read through
    /// <paramref name="appOnlyEntities"/> (the app-only service). A locked column refuses with <see cref="LockedReasonCode"/> on origin 1 or 5 and on
    /// a row with a seal; the base date refuses with <see cref="BaseDateReasonCode"/> on origin 5 and on a row with a seal. A real change of a locked
    /// column of any other row follows task 405ag (<see cref="RefuseActionChangeAsync"/>). A fault, a
    /// value of another type, or a <c>null</c> reader refuses with <see cref="CheckUnavailable"/>; a missing row refuses with
    /// <see cref="NotFound"/>. Logs name the row and
    /// the column names, never a value. The caller's cancellation propagates.
    /// </summary>
    /// <param name="fields">What the update writes, by column in any key form: the values decide what is a real change.</param>
    /// <param name="personCanRead">For a writer that leaves the access check to Dataverse, the row read as the person the write runs as
    /// (<see cref="RenewalTaskCloseGuard.AsPerson"/>): asked before an answer of task 405ag is given. False passes the write on, and Dataverse answers
    /// it. Null for a write that runs as nobody, or whose caller has read the row already.</param>
    /// <param name="wayBack">Given only by a writer that writes on a row version: when the lock allows the way back it sets the version the write
    /// must be conditional on. Without it the way back is refused like any real change.</param>
    /// <param name="accepted">Given by every writer that can write a locked column: when the lock lets a real change of a person's Action through, and no
    /// engine row named the Action, it says so here. The writer gives it to <see cref="SignalAfterWrite"/> once its write is done.</param>
    internal static async Task<RecordOwnerResolution?> RefuseUpdateAsync(
        IGenericEntityService? appOnlyEntities, string table, Guid recordId, IEnumerable<KeyValuePair<string, object?>> fields,
        Func<CancellationToken, Task<bool>>? personCanRead, ILogger logger, CancellationToken ct, EngineEventWayBack? wayBack = null,
        EngineEventAcceptedChange? accepted = null)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(logger);

        var values = fields.ToArray();
        var written = values.Select(f => f.Key).ToArray();
        if (!Triggers(table, written))
            return null;

        Entity row;
        int? origin;
        bool isSealed;
        try
        {
            // A host without the app-only service cannot ask the rule, so a triggering update is refused (fail closed).
            if (appOnlyEntities is null)
                throw new InvalidOperationException("No app-only entity service is available to read the event's origin.");

            var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(ActionColumns), TopCount = 1 };
            query.Criteria.AddCondition(EngineEventColumns.Table + "id", ConditionOperator.Equal, recordId);
            var answer = await appOnlyEntities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"The read of {EngineEventColumns.Table} {recordId:D} gave no answer.");

            // uac-r2 ruling 1: a missing row refuses too (never "not engine, so allow"). uac-r2 pass 1 on the lock (F1-a): with a code
            // of its own, not retryable, which each writer renders as its usual not-found answer (a retry cannot make the row exist).
            if (answer.Entities.FirstOrDefault() is not { } found)
            {
                logger.LogInformation(
                    "Refusing the update of {Entity} {RecordId}: the row was not found ({Code}; columns {Columns}). Nothing was written.",
                    EngineEventColumns.Table, recordId, NotFound, LockedNamed(written));
                return RecordOwnerResolution.Refused(NotFound, "this event was not found");
            }

            row = found;
            origin = row.Attributes.TryGetValue(EngineEventColumns.Source, out var value)
                ? value switch
                {
                    null => null,
                    OptionSetValue option => option.Value,
                    _ => throw new InvalidOperationException($"The origin of {EngineEventColumns.Table} {recordId:D} is not a choice value."),
                }
                : null;
            isSealed = EngineRowSeal.HasSeal(row);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex,
                "Refusing the update of {Entity} {RecordId}: its origin could not be read ({Code}; columns {Columns}). The change was NOT written.",
                EngineEventColumns.Table, recordId, CheckUnavailable, LockedNamed(written));
            return RecordOwnerResolution.Refused(CheckUnavailable,
                NamesLocked(table, written)
                    ? UnavailableReason
                    : "whether this event's base date may change could not be checked; try again");
        }

        var isEngineRow = isSealed || origin == EngineEventColumns.EngineSourceValue;
        if (!NamesLocked(table, written) || !(isEngineRow || (origin is { } source && LockedSources.Contains(source))))
        {
            // Task 405ag: a real change of a person's Action, or of one of IP's own.
            if (!isEngineRow && NamesLocked(table, written))
                return await RefuseActionChangeAsync(appOnlyEntities, recordId, row, values, personCanRead, logger, ct, wayBack, accepted).ConfigureAwait(false);

            // Task 405h: only the base date can still refuse, and only on an engine row.
            if (!isEngineRow || !NamesBaseDate(table, written))
                return null;

            logger.LogWarning(
                "Refusing the update of {Entity} {RecordId}: it is an engine event, whose base date the rules engine sets ({Code}). The change was NOT written.",
                EngineEventColumns.Table, recordId, BaseDateReasonCode);
            return RecordOwnerResolution.Refused(BaseDateReasonCode, BaseDateReason);
        }

        logger.LogWarning(
            "Refusing the update of {Entity} {RecordId}: it is an engine or system event (origin {Origin}), whose right, family and type are " +
            "fixed after create ({Code}; columns {Columns}). The change was NOT written.",
            EngineEventColumns.Table, recordId, origin, LockedReasonCode, LockedNamed(written));
        return Locked(written);
    }

    private static RecordOwnerResolution Locked(IEnumerable<string> written) => RecordOwnerResolution.Refused(LockedReasonCode,
        $"{LockedNamed(written)} of an engine or system event is set when it is created and cannot be changed");

    // ── Task 405ag: the right, family and type of an Action ──

    /// <summary>What the one read of the row selects.</summary>
    private static readonly string[] ActionColumns =
    [
        EngineEventColumns.Source, EngineEventColumns.EngineSeal, RightColumn, FamilyColumn, TypeCodeColumn, TypeLookupColumn,
        IpCreatingActionWriter.CreatedByColumn, IpCreatingActionWriter.CreatedOnBehalfByColumn, IpCreatingActionWriter.VersionColumn,
    ];

    /// <summary>The page size of the read of an Action's engine rows.</summary>
    internal const int RowPageSize = 500;

    /// <summary>
    /// The answer to an update that names a locked column of an Action that is no engine or system event: null when it may be written. The person's own
    /// read of the row comes before any refusal (<paramref name="personCanRead"/>): a person who cannot read it gets Dataverse's answer to the write.
    /// </summary>
    private static async Task<RecordOwnerResolution?> RefuseActionChangeAsync(
        IGenericEntityService? appOnlyEntities, Guid actionId, Entity action, KeyValuePair<string, object?>[] values,
        Func<CancellationToken, Task<bool>>? personCanRead, ILogger logger, CancellationToken ct, EngineEventWayBack? wayBack,
        EngineEventAcceptedChange? accepted)
    {
        RecordOwnerResolution? refusal;
        try
        {
            if (RealChanges(action, values) is not { Count: > 0 } changed)
                return null;

            var entities = appOnlyEntities ?? throw new InvalidOperationException("No app-only entity service is available to read the Action's rows.");
            refusal = await ActionRefusalAsync(entities, actionId, action, values, changed, logger, ct, wayBack, accepted).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            refusal = Unavailable(ex);
        }

        if (refusal is null)
            return null;

        try
        {
            if (personCanRead is not null && !await personCanRead(ct).ConfigureAwait(false))
                return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            refusal = Unavailable(ex);
        }

        logger.LogInformation("Refusing the update of {Entity} {RecordId}: an Action that keeps its right, family and type ({Code}; columns {Columns}). Nothing was written.",
            EngineEventColumns.Table, actionId, refusal.RefusalCode, LockedNamed(values.Select(v => v.Key)));
        return refusal;

        RecordOwnerResolution Unavailable(Exception fault)
        {
            logger.LogWarning("The update of {Entity} {RecordId}: whether its right, family and type may change could not be read ({ExceptionType}, {Code}).",
                EngineEventColumns.Table, actionId, fault.GetType().Name, CheckUnavailable);
            return ChangedSinceRead();
        }
    }

    private static async Task<RecordOwnerResolution?> ActionRefusalAsync(
        IGenericEntityService entities, Guid actionId, Entity action, KeyValuePair<string, object?>[] values, IReadOnlyList<string> changed,
        ILogger logger, CancellationToken ct, EngineEventWayBack? wayBack, EngineEventAcceptedChange? accepted)
    {
        var me = await entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (me == Guid.Empty)
            throw new InvalidOperationException("The application's own identity is not known.");

        RecordOwnerResolution refusal;
        var isIpAction = IpCreatingActionWriter.IsIpAction(action, me);
        var storedRight = action.GetAttributeValue<EntityReference>(RightColumn)?.Id;
        var hasRows = false;
        if (isIpAction)
        {
            refusal = Locked(values.Select(v => v.Key));
        }
        else
        {
            hasRows = await HasEngineRowAsync(entities, actionId, ct).ConfigureAwait(false);
            if (!hasRows && (storedRight is not { } ran || !await HasRunAsync(entities, actionId, ran, ct).ConfigureAwait(false)))
                return Accept();
            refusal = RecordOwnerResolution.Refused(HasDeadlinesReasonCode, hasRows ? HasDeadlinesReason : HasRunReason);
        }

        // The right's own family as it is now, on an Action that keeps its right.
        if (changed.All(c => c == FamilyColumn))
        {
            return storedRight is { } right
                   && FamiliesWritten(values) is [{ } family]
                   && await ReadRightAsync(entities, right, ct).ConfigureAwait(false) is { } kept
                   && family == kept.GetAttributeValue<EntityReference>(IpFamilyInvariant.FamilyColumn)?.Id
                ? Accept()
                : refusal;
        }

        // The way back: one change, to one right, with at most that right's family, on the version read above.
        if (wayBack is null || !(isIpAction || hasRows)
            || values.Any(v => Names(v.Key, TypeCodeColumn) || Names(v.Key, TypeLookupColumn))
            || LookupsWritten(values, RightColumn) is not [{ } target])
        {
            return refusal;
        }

        var version = long.Parse(
            IpCreatingActionWriter.VersionOf(action) ?? throw new InvalidOperationException("The Action was read without its row version."), CultureInfo.InvariantCulture);
        if (await ReadRightAsync(entities, target, ct).ConfigureAwait(false) is not { } to)
            return refusal;
        var familyNow = to.GetAttributeValue<EntityReference>(IpFamilyInvariant.FamilyColumn)?.Id;
        if (FamiliesWritten(values) is not { } families || families.Any(f => f != familyNow))
            return refusal;
        if (!(isIpAction
                ? IpCreatingActionWriter.IsActionOfRight(actionId, target)
                : await EveryRowIsOfRightAsync(entities, actionId, target, me, logger, ct).ConfigureAwait(false)))
        {
            return refusal;
        }

        wayBack.Version = version;
        return null;

        // The change may be written. When no engine row named a person's Action, the writer has them read once more after its write.
        RecordOwnerResolution? Accept()
        {
            if (accepted is not null && !isIpAction && !hasRows)
                accepted.Change = (entities, actionId);
            return null;
        }
    }

    /// <summary>
    /// The signal after the write: a writer calls it when the write of an <paramref name="accepted"/> change is done, and only then. The Action's engine rows are
    /// read once more, and a row there is now gives one warning with <see cref="RulesExecutionEvents.ActionChangedWithEngineRow"/>. Nothing is repaired: the next
    /// run and the daily check show the rest. The writer does not wait for the read and learns nothing of it, so its answer is neither changed nor delayed; the
    /// read therefore takes no token of the request. A read that fails is logged. Does nothing when the lock handed nothing over.
    /// </summary>
    internal static void SignalAfterWrite(EngineEventAcceptedChange? accepted, ILogger logger)
    {
        if (accepted?.Change is { } change)
            _ = ReadRowsOnceMoreAsync(change.Entities, change.ActionId, logger);
    }

    private static async Task ReadRowsOnceMoreAsync(IGenericEntityService entities, Guid actionId, ILogger logger)
    {
        try
        {
            if (await HasEngineRowAsync(entities, actionId, CancellationToken.None).ConfigureAwait(false))
            {
                logger.LogWarning(RulesExecutionEvents.ActionChangedWithEngineRow,
                    "{Entity} {RecordId}: an engine row was made from this Action while its right, family or type was changed. The change stands and nothing was repaired.",
                    EngineEventColumns.Table, actionId);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "{Entity} {RecordId}: its right, family or type was changed, and whether an engine row was made from this Action meanwhile could not be read ({ExceptionType}). The change stands.",
                EngineEventColumns.Table, actionId, ex.GetType().Name);
        }
    }

    /// <summary>Whether a <c>sprk_event</c> names the Action as its source: any row, whatever its state, kind or seal.</summary>
    private static async Task<bool> HasEngineRowAsync(IGenericEntityService entities, Guid actionId, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(false), TopCount = 1 };
        query.Criteria.AddCondition(EngineEventColumns.SourceAction, ConditionOperator.Equal, actionId);
        return (await AnswerAsync(entities, query, ct).ConfigureAwait(false)).Entities.Count > 0;
    }

    /// <summary>Whether the Action's evaluation run for <paramref name="rightId"/> is recorded.</summary>
    private static async Task<bool> HasRunAsync(IGenericEntityService entities, Guid actionId, Guid rightId, CancellationToken ct)
    {
        var query = new QueryExpression(RunRecorder.RunEntity) { ColumnSet = new ColumnSet(false), TopCount = 1 };
        query.Criteria.AddCondition(RunRecorder.RunEntity + "id", ConditionOperator.Equal,
            RunRecorder.RunIdFor(actionId, rightId, EvaluateActionJobHandler.DefaultPassKey));
        return (await AnswerAsync(entities, query, ct).ConfigureAwait(false)).Entities.Count > 0;
    }

    /// <summary>The right with its family as it is now; null when it does not exist.</summary>
    private static async Task<Entity?> ReadRightAsync(IGenericEntityService entities, Guid rightId, CancellationToken ct)
    {
        var query = new QueryExpression(IpFamilyInvariant.RightTable) { ColumnSet = new ColumnSet(IpFamilyInvariant.FamilyColumn), TopCount = 1 };
        query.Criteria.AddCondition(IpFamilyInvariant.RightTable + "id", ConditionOperator.Equal, rightId);
        return (await AnswerAsync(entities, query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
    }

    /// <summary>Whether every engine row of the Action, on every page, is verified and sealed to <paramref name="rightId"/>.</summary>
    private static async Task<bool> EveryRowIsOfRightAsync(
        IGenericEntityService entities, Guid actionId, Guid rightId, Guid me, ILogger logger, CancellationToken ct)
    {
        string? cookie = null;
        for (var page = 1; ; page++)
        {
            var query = new QueryExpression(EngineEventColumns.Table)
            {
                ColumnSet = new ColumnSet(EngineRowSeal.ReadColumns),
                PageInfo = new PagingInfo { PageNumber = page, Count = RowPageSize, PagingCookie = cookie },
            };
            query.Criteria.AddCondition(EngineEventColumns.SourceAction, ConditionOperator.Equal, actionId);
            query.AddOrder(EngineEventColumns.Table + "id", OrderType.Ascending);

            var answer = await AnswerAsync(entities, query, ct).ConfigureAwait(false);
            if (answer.Entities.Count == 0)
                throw new InvalidOperationException("The read of the Action's engine rows gave an empty page.");
            if (answer.Entities.Any(row => EngineRowSeal.VerifyAndLog(row, me, logger, "way back").Verified?.RightId != rightId))
                return false;
            if (!answer.MoreRecords)
                return true;
            cookie = answer.PagingCookie;
        }
    }

    private static async Task<EntityCollection> AnswerAsync(IGenericEntityService entities, QueryExpression query, CancellationToken ct) =>
        await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
        ?? throw new InvalidOperationException($"A read of {query.EntityName} gave no answer.");

    /// <summary>
    /// The locked columns whose written value is not the stored one: another value, a clear of a filled column, or a value for an empty one. A value
    /// of a form no writer sends counts as a change (fail closed). Pure.
    /// </summary>
    private static IReadOnlyList<string> RealChanges(Entity row, KeyValuePair<string, object?>[] values) =>
        LockedColumns.Where(column => values.Where(v => Names(v.Key, column)).Any(v => column == TypeCodeColumn
            ? !IsText(v.Value, row.GetAttributeValue<string>(column))
            : !TryReadLookup(v.Value, out var id) || id != row.GetAttributeValue<EntityReference>(column)?.Id)).ToArray();

    private static bool Names(string key, string column) => IsNamed(key, name => string.Equals(name, column, StringComparison.OrdinalIgnoreCase));

    /// <summary>The distinct ids the update writes to <paramref name="column"/>, a null among them for a clear; null when a written value cannot be read.</summary>
    private static Guid?[]? LookupsWritten(KeyValuePair<string, object?>[] values, string column)
    {
        var ids = new HashSet<Guid?>();
        foreach (var (_, value) in values.Where(v => Names(v.Key, column)))
        {
            if (!TryReadLookup(value, out var id))
                return null;
            ids.Add(id);
        }

        return [.. ids];
    }

    private static Guid?[]? FamiliesWritten(KeyValuePair<string, object?>[] values) => LookupsWritten(values, FamilyColumn);

    /// <summary>Whether <paramref name="written"/> is the text <paramref name="stored"/>. Empty text and none are the same, as Dataverse stores them.</summary>
    private static bool IsText(object? written, string? stored) => written switch
    {
        null or JsonElement { ValueKind: JsonValueKind.Null } => string.IsNullOrEmpty(stored),
        string text => string.Equals(text, stored ?? string.Empty, StringComparison.Ordinal),
        JsonElement { ValueKind: JsonValueKind.String } element => string.Equals(element.GetString(), stored ?? string.Empty, StringComparison.Ordinal),
        _ => false,
    };

    /// <summary>The id a written lookup value names: a reference, an id, a bind (<c>/set(id)</c>) or, for a clear, none.</summary>
    private static bool TryReadLookup(object? written, out Guid? id)
    {
        id = null;
        switch (written)
        {
            case null or JsonElement { ValueKind: JsonValueKind.Null }:
                return true;
            case EntityReference reference:
                id = reference.Id;
                return true;
            case Guid value:
                id = value;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } element:
                return TryReadLookup(element.GetString(), out id);
            case string text when string.IsNullOrWhiteSpace(text):
                return true;
            case string text when Guid.TryParse(text, out var plain) || InvoiceFamilyCoreRecordGuard.TryParseBind(text.Trim(), out plain):
                id = plain;
                return true;
            default:
                return false;
        }
    }

    /// <summary>The columns of this rule a write names, in their normalized form, comma-separated (names only, never values).</summary>
    private static string LockedNamed(IEnumerable<string> written) =>
        string.Join(",", written.Select(c => SecureRootInheritance.NormalizeColumn(c).Trim())
            .Where(c => LockedSet.Contains(c) || string.Equals(c, EngineEventColumns.BaseDate, StringComparison.OrdinalIgnoreCase)).Distinct());
}

/// <summary>
/// Task 405ag: how <see cref="EngineEventRegardingLock.RefuseUpdateAsync"/> tells a writer that the update is the way back. The write must then be
/// conditional on <see cref="Version"/>: when the row is no longer at it, nothing is written and the answer is
/// <see cref="EngineEventRegardingLock.CheckUnavailable"/>. Only a writer that can do that gives one.
/// </summary>
internal sealed class EngineEventWayBack
{
    /// <summary>The row version the lock read; null when the update is no way back.</summary>
    internal long? Version { get; set; }
}

/// <summary>
/// Task 405ag: how <see cref="EngineEventRegardingLock.RefuseUpdateAsync"/> tells a writer that it let a real change of the right, family or type of a person's
/// Action through while no engine row named the Action. The writer gives it to <see cref="EngineEventRegardingLock.SignalAfterWrite"/> when its write is done, and
/// not when nothing was written.
/// </summary>
internal sealed class EngineEventAcceptedChange
{
    /// <summary>The Action, and the application's reader the lock asked; null when there is nothing to look at again.</summary>
    internal (IGenericEntityService Entities, Guid ActionId)? Change { get; set; }
}
