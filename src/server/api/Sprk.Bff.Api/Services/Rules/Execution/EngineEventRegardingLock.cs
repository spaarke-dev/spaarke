using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 408b (uac-r2 ruling 2026-12-11; ip-contract-alignment §17): the pre-write check every generic BFF
/// UPDATE of an existing <c>sprk_event</c> asks before it writes. On a row whose STORED origin (<c>sprk_source</c>) is System (1) or
/// Engine (5), the right and family it is about (<c>sprk_regardingipright</c>, <c>sprk_regardingipfamily</c>) and its type
/// (<c>sprk_eventtypecode</c>, <c>sprk_eventtype_ref</c>) are fixed after create: an update naming any of them is refused and nothing is
/// written, whoever writes and whatever the value. A person's own event (origin User or any other value) keeps the ordinary re-filing
/// and re-typing. The rules engine's interactive commit and its evaluation job read the Action's stored right; this lock is what makes
/// that stored right trustworthy.
/// <list type="bullet">
/// <item>Task 405h: on an engine row the base date (<c>sprk_basedate</c>) is fixed for these writers too, with a code of its own
/// (<see cref="BaseDateReasonCode"/>, HTTP 409). A row is an engine row when its stored origin is Engine (5) or it carries a seal
/// (<c>sprk_engineseal</c>), whatever its origin says. A System row and a person's row keep an editable base date.</item>
/// <item>An update naming none of <see cref="LockedColumns"/> and no base date, or of another table, reads nothing and passes.</item>
/// <item>Otherwise the row's origin and seal are read app-only (the caller's own read rights decide nothing, and the request is never trusted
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

    /// <summary>What every writer says for <see cref="BaseDateReasonCode"/>.</summary>
    internal const string BaseDateReason = "the base date of this event is set by the rules engine and cannot be changed here";

    /// <summary>The right the event is about (IP task 015 schema).</summary>
    internal const string RightColumn = "sprk_regardingipright";

    /// <summary>The family the event is about, or the stamp copied from its right (IP task 015 schema; a filing lookup).</summary>
    internal const string FamilyColumn = "sprk_regardingipfamily";

    /// <summary>The type code (text 100) the rules read.</summary>
    internal const string TypeCodeColumn = "sprk_eventtypecode";

    /// <summary>The type lookup.</summary>
    internal const string TypeLookupColumn = "sprk_eventtype_ref";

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
    /// does not <see cref="Triggers"/> reads nothing. Otherwise the row's <c>sprk_source</c> and seal are read through
    /// <paramref name="appOnlyEntities"/> (the app-only service). A locked column refuses with <see cref="LockedReasonCode"/> on origin 1 or 5 and on
    /// a row with a seal; the base date refuses with <see cref="BaseDateReasonCode"/> on origin 5 and on a row with a seal. Otherwise the update passes. A fault, a
    /// value of another type, or a <c>null</c> reader refuses with <see cref="CheckUnavailable"/>; a missing row refuses with
    /// <see cref="NotFound"/>. Logs name the row and
    /// the column names, never a value. The caller's cancellation propagates.
    /// </summary>
    internal static async Task<RecordOwnerResolution?> RefuseUpdateAsync(
        IGenericEntityService? appOnlyEntities, string table, Guid recordId, IEnumerable<string> columns, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(logger);

        var written = columns.ToArray();
        if (!Triggers(table, written))
            return null;

        int? origin;
        bool isSealed;
        try
        {
            // A host without the app-only service cannot ask the rule, so a triggering update is refused (fail closed).
            if (appOnlyEntities is null)
                throw new InvalidOperationException("No app-only entity service is available to read the event's origin.");

            var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(EngineEventColumns.Source, EngineEventColumns.EngineSeal), TopCount = 1 };
            query.Criteria.AddCondition(EngineEventColumns.Table + "id", ConditionOperator.Equal, recordId);
            var answer = await appOnlyEntities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"The read of {EngineEventColumns.Table} {recordId:D} gave no answer.");

            // uac-r2 ruling 1: a missing row refuses too (never "not engine, so allow"). uac-r2 pass 1 on the lock (F1-a): with a code
            // of its own, not retryable, which each writer renders as its usual not-found answer (a retry cannot make the row exist).
            if (answer.Entities.FirstOrDefault() is not { } row)
            {
                logger.LogInformation(
                    "Refusing the update of {Entity} {RecordId}: the row was not found ({Code}; columns {Columns}). Nothing was written.",
                    EngineEventColumns.Table, recordId, NotFound, LockedNamed(written));
                return RecordOwnerResolution.Refused(NotFound, "this event was not found");
            }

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
                    ? "whether this event's right, family and type may change could not be checked; try again"
                    : "whether this event's base date may change could not be checked; try again");
        }

        var isEngineRow = isSealed || origin == EngineEventColumns.EngineSourceValue;
        if (!NamesLocked(table, written) || !(isEngineRow || (origin is { } source && LockedSources.Contains(source))))
        {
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
        return RecordOwnerResolution.Refused(LockedReasonCode,
            $"{LockedNamed(written)} of an engine or system event is set when it is created and cannot be changed");
    }

    /// <summary>The columns of this rule a write names, in their normalized form, comma-separated (names only, never values).</summary>
    private static string LockedNamed(IEnumerable<string> written) =>
        string.Join(",", written.Select(c => SecureRootInheritance.NormalizeColumn(c).Trim())
            .Where(c => LockedSet.Contains(c) || string.Equals(c, EngineEventColumns.BaseDate, StringComparison.OrdinalIgnoreCase)).Distinct());
}
