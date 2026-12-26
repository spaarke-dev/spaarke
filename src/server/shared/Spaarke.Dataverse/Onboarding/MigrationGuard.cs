using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse.Bulk;

namespace Spaarke.Dataverse.Onboarding;

/// <summary>
/// The facts <see cref="MigrationGuard"/> decides on, taken from one row. A consumer that holds a DTO instead of an
/// <see cref="Entity"/> builds one from the DTO's columns; <see cref="From(Entity)"/> builds one from an entity.
/// </summary>
/// <param name="Table">The row's table (logical name).</param>
/// <param name="ImportBatchId">The row's <c>sprk_importbatch</c> lookup; null (or empty) when the row has none.</param>
/// <param name="EventSource">The row's <c>sprk_source</c> option value; read only for <c>sprk_event</c>.</param>
/// <param name="ContentNotMigrated">The row's <c>sprk_contentnotmigrated</c>; read only for <c>sprk_document</c>.</param>
/// <param name="ImportBatchRead">True when the batch column was read for this row, so that a null <paramref name="ImportBatchId"/> means
/// the column is empty. False (the default) when the consumer cannot tell. It decides a reason code, never the answer.</param>
public readonly record struct MigrationGuardRow(
    string Table,
    Guid? ImportBatchId,
    int? EventSource = null,
    bool ContentNotMigrated = false,
    bool ImportBatchRead = false)
{
    /// <summary>
    /// <see cref="From(Entity)"/> for a row of <paramref name="table"/> read with <paramref name="readColumns"/>. Dataverse leaves an
    /// empty column out of the row, so only the columns asked for tell an empty batch lookup from one that was not read.
    /// </summary>
    public static MigrationGuardRow From(Entity row, string table, IReadOnlyCollection<string> readColumns)
    {
        ArgumentNullException.ThrowIfNull(readColumns);
        var facts = From(row);
        return facts with
        {
            Table = table,
            ImportBatchRead = readColumns.Contains(MigrationGuard.ImportBatchColumn)
                && (facts.ImportBatchId is not null || !row.Attributes.TryGetValue(MigrationGuard.ImportBatchColumn, out var held) || held is null),
        };
    }

    /// <summary>
    /// The guard's facts from <paramref name="row"/>: its logical name, its <c>sprk_importbatch</c> lookup, and (when the row
    /// holds them) <c>sprk_source</c> and <c>sprk_contentnotmigrated</c>. A column the row does not hold reads as absent.
    /// </summary>
    public static MigrationGuardRow From(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);

        Guid? batch = row.Attributes.TryGetValue(MigrationGuard.ImportBatchColumn, out var lookup)
            ? lookup switch
            {
                EntityReference reference => reference.Id,
                Guid id => id,
                _ => null,
            }
            : null;

        int? source = row.Attributes.TryGetValue(MigrationGuard.EventSourceColumn, out var option)
            ? option switch
            {
                OptionSetValue value => value.Value,
                int value => value,
                _ => null,
            }
            : null;

        var contentNotMigrated = row.Attributes.TryGetValue(MigrationGuard.ContentNotMigratedColumn, out var flag) && flag is true;

        return new MigrationGuardRow(row.LogicalName, batch, source, contentNotMigrated);
    }
}

/// <summary>The guard's answer for one row: whether it is suppressed, and the stable reason code when it is.</summary>
/// <param name="IsSuppressed">True when a reactive consumer must skip the row.</param>
/// <param name="ReasonCode">One of the <c>MigrationGuard.Reason*</c> codes when suppressed; null otherwise. A code, never a value.</param>
public readonly record struct MigrationSuppression(bool IsSuppressed, string? ReasonCode)
{
    /// <summary>Not suppressed.</summary>
    public static MigrationSuppression None { get; } = new(false, null);

    internal static MigrationSuppression Because(string reasonCode) => new(true, reasonCode);
}

/// <summary>
/// FR-19 (design §8.4): the one answer to "is this row suppressed?" for every reactive consumer (the ArchTest
/// <c>MigrationGuardConsumerGuardTests</c> holds the list). A row is suppressed when it belongs to an <c>sprk_importbatch</c> that is
/// neither released nor rolled back by a named person, or when it is a migrated history event (<c>sprk_event.sprk_source</c> = Migration), which never fires, even after
/// release: the rules engine's docket build, not the live path, creates what is open.
/// </summary>
/// <remarks>
/// <para><b>Batch rule.</b> <see cref="ImportBatchStatuses.EndOf"/> decides: Released ends the suppression only when
/// <c>sprk_releasedby</c> names a person, Rolled back only when <c>sprk_rolledbackby</c> does (uac-r2, 2026-12-25). A status without its
/// person keeps the suppression (<see cref="ReasonPersonMissing"/>). Every other status suppresses: Draft to Verified, Baselining (100000010, D-ON-23)
/// and Failed. Released and Rolled back end batch suppression (owner decision 2026-12-14: a rolled-back batch counts like a released
/// one, so the rows that survive its rollback are native rows and are not suppressed). Failed stays suppressed: a failed load may have landed rows, and a failed batch can resume (Failed to Loading,
/// <see cref="ImportBatchStateMachine"/>), so Failed is not final and uses the short cache. A row with no <c>sprk_importbatch</c>
/// lookup is never suppressed by this rule, and the guard makes no Dataverse read for it. A migrated history event stays suppressed
/// whatever its batch's status.</para>
/// <para><b>Reads and cache.</b> The status and the two persons are read through <see cref="IGenericEntityService"/> in one retrieve. An
/// answer that ends the suppression is cached for the life of the process (a rollback does not delete the rows that survive it, and
/// neither status moves again except Released to Rolled back, which the store records with its person). Every other answer, a missing
/// person included, is cached for at most <see cref="UnreleasedCacheDuration"/>, so a release reaches every consumer within a minute. One process holds a few hundred
/// batches in a customer's lifetime, so the cache is not bounded.</para>
/// <para><b>Fail closed.</b> A status that cannot be read (the read throws, or the stored value names no status) counts as
/// suppressed, is logged with <see cref="BatchUnreadableCode"/>, and is not cached, so the next row asks again. A person column that does
/// not exist fails that read. Dataverse leaves an empty column and one the reader may not see out of the row alike, so both are a missing
/// person, logged with <see cref="BatchPersonMissingCode"/>.</para>
/// <para><b>Documents.</b> <see cref="GetContentSuppressionAsync"/> adds the document rule for the profile and index pipeline: a
/// <c>sprk_document</c> marked "content not migrated" has no file, so no job profiles, indexes or opens it, even once Released
/// (design §9.3).</para>
/// <para><b>A flag without a batch.</b> A flag without a batch also holds back; to be narrowed once the batch lookup is fixed on the row.
/// (The flags are <c>sprk_source</c> = Migration on an event and <c>sprk_contentnotmigrated</c> on a document.) Where the batch column was
/// read and is empty, the reason is <see cref="ReasonFlagWithoutBatch"/>, so a job's counts show such rows apart from a batch's;
/// <see cref="CountFlaggedWithoutBatchAsync"/> counts the ones a query leaves out.</para>
/// <para><b>Check-only bypass (task 061).</b> A reconcile job run in check-only mode for one batch passes that batch's id as
/// <c>checkOnlyBatchId</c>: rows of that batch are then not suppressed by either rule, because the run writes nothing.
/// Rows of every other batch are answered as usual.</para>
/// <para><b>Logging.</b> The guard logs only an unreadable status and a missing person (ids and the code). Each consumer logs its own skips with ids
/// and <see cref="MigrationSuppression.ReasonCode"/>, never a column value.</para>
/// <para><b>Deployment order (owner decision 2026-12-14: reads are tolerant).</b> A BFF carrying the guard may deploy before task
/// 012's columns exist. <see cref="GetRowSuppressionAsync"/> and <see cref="PresentColumnsForAsync"/> ask a metadata probe
/// (<see cref="LandingColumnProbe"/>) and leave an absent column out, so a row whose table lacks the batch lookup reads as "no batch"
/// and is not suppressed: the guard is inert there until the schema lands, and the consumer behaves as it did before task 016. Every
/// consumer's own read, background ones included, selects only the columns present (the reads:
/// <c>projects/spaarke-data-onboarding-r1/notes/016-migration-guard.md</c>). A probe that faults answers "present": the read then holds
/// the rows back, or fails where the column is absent.</para>
/// </remarks>
public class MigrationGuard
{
    /// <summary>The landing lookup to the batch that last wrote the row (task 012).</summary>
    public const string ImportBatchColumn = LandingColumns.ImportBatch;

    /// <summary><c>sprk_event.sprk_source</c> (task 012 adds 4, Migration).</summary>
    public const string EventSourceColumn = LandingColumns.Source;

    /// <summary><c>sprk_document.sprk_contentnotmigrated</c>: Yes when the record was migrated without its file (task 012).</summary>
    public const string ContentNotMigratedColumn = "sprk_contentnotmigrated";

    /// <summary>The event table.</summary>
    public const string EventTable = "sprk_event";

    /// <summary>The document table.</summary>
    public const string DocumentTable = "sprk_document";

    /// <summary>The invoice table: it carries the batch lookup only (owner decision E-4, 2026-12-14).</summary>
    public const string InvoiceTable = "sprk_invoice";

    /// <summary>The batch's status is neither Released nor Rolled back.</summary>
    public const string ReasonUnreleasedBatch = "onboarding.migration_guard.unreleased_batch";

    /// <summary>The batch's status is Released or Rolled back and names no person who made that move; suppressed (fail closed).</summary>
    public const string ReasonPersonMissing = "onboarding.migration_guard.batch_person_missing";

    /// <summary>The batch's status could not be read; suppressed (fail closed).</summary>
    public const string ReasonBatchUnreadable = "onboarding.migration_guard.batch_unreadable";

    /// <summary>A migrated history event (<c>sprk_source</c> = Migration): never fires, even after release.</summary>
    public const string ReasonMigratedEvent = "onboarding.migration_guard.migrated_event";

    /// <summary>A document migrated without its file: never profiled, indexed or opened by a job.</summary>
    public const string ReasonContentNotMigrated = "onboarding.migration_guard.content_not_migrated";

    /// <summary>
    /// A row held back by its flag alone: a migrated event or a document without its content whose batch column was read and is empty.
    /// </summary>
    public const string ReasonFlagWithoutBatch = "onboarding.migration_guard.flag_without_batch";

    /// <summary>The stable code logged when a batch status cannot be read (ADR-019).</summary>
    public const string BatchUnreadableCode = "MIGRATION_GUARD_BATCH_UNREADABLE";

    /// <summary>The stable code logged when a Released or Rolled back batch names no person for that move (ADR-019).</summary>
    public const string BatchPersonMissingCode = "MIGRATION_GUARD_BATCH_PERSON_MISSING";

    /// <summary>How long an answer that suppresses is cached.</summary>
    public static readonly TimeSpan UnreleasedCacheDuration = TimeSpan.FromSeconds(60);

    // The guard's columns per table (task 012, docs/data-model/onboarding-landing-contract.md): the batch lookup on every table that
    // carries it, plus sprk_source on events and sprk_contentnotmigrated on documents. sprk_invoice carries the batch lookup ONLY
    // (owner decision E-4, 2026-12-14: no source columns, no source key), so nothing else is ever asked of it.
    // sprk_externalidentifier is not here: the owner dropped it from R1 (Q-O5, 2026-12-10).
    private static readonly Dictionary<string, string[]> GuardColumnsByTable = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sprk_organization"] = [ImportBatchColumn],
        ["contact"] = [ImportBatchColumn],
        ["sprk_matter"] = [ImportBatchColumn],
        ["sprk_project"] = [ImportBatchColumn],
        [EventTable] = [ImportBatchColumn, EventSourceColumn],
        ["sprk_communication"] = [ImportBatchColumn],
        [DocumentTable] = [ImportBatchColumn, ContentNotMigratedColumn],
        [InvoiceTable] = [ImportBatchColumn],
    };

    /// <summary>
    /// The tables that carry the <c>sprk_importbatch</c> lookup (task 012, <c>docs/data-model/onboarding-landing-contract.md</c>): the
    /// seven landing tables, and <c>sprk_invoice</c> with the lookup only (owner decision E-4, 2026-12-14).
    /// <c>sprk_externalidentifier</c> is not one: the owner dropped it from R1 (Q-O5, 2026-12-10).
    /// </summary>
    public static IReadOnlySet<string> LandingTables { get; } =
        new HashSet<string>(GuardColumnsByTable.Keys, StringComparer.OrdinalIgnoreCase);

    // One read: a status and a person from two reads could belong to two states of the batch.
    private static readonly string[] BatchStatusColumns =
        [ImportBatchStore.StatusColumn, ImportBatchStore.ReleasedByColumn, ImportBatchStore.RolledBackByColumn];

    private readonly IGenericEntityService _entities;
    private readonly ILogger<MigrationGuard> _logger;
    private readonly TimeProvider _time;
    private readonly LandingColumnProbe _columns;
    private readonly ConcurrentDictionary<Guid, CachedAnswer> _cache = new();

    /// <summary>Creates the guard over the entity service the batch status (and the column metadata) is read through.</summary>
    public MigrationGuard(IGenericEntityService entities, ILogger<MigrationGuard> logger, TimeProvider time)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _columns = new LandingColumnProbe(ColumnExistsAsync, logger, time);
    }

    /// <summary>
    /// The columns a consumer adds to its select for <paramref name="table"/> so the guard can answer from the row it already reads:
    /// the batch lookup on a table that carries it, plus <c>sprk_source</c> on events and <c>sprk_contentnotmigrated</c> on documents.
    /// Only the batch lookup on <c>sprk_invoice</c>. Empty for any other table (selecting a column a table lacks fails the read).
    /// This is what task 012 creates, not what this environment has: a read that must work before task 012 is applied selects
    /// <see cref="PresentColumnsForAsync"/> instead.
    /// </summary>
    public static string[] ColumnsFor(string table) =>
        !string.IsNullOrEmpty(table) && GuardColumnsByTable.TryGetValue(table, out var columns) ? [.. columns] : [];

    /// <summary>
    /// The members of <see cref="ColumnsFor"/> that exist in this environment (one metadata read per table, remembered:
    /// <see cref="LandingColumnProbe"/>). A read that selects these answers where task 012 is not applied, and the row then reads as
    /// "no batch" (not suppressed). A metadata read that fails answers "present" (fail closed: the column is selected, as before).
    /// </summary>
    public async Task<string[]> PresentColumnsForAsync(string table, CancellationToken ct = default)
    {
        var columns = ColumnsFor(table);
        return columns.Length == 0
            ? columns
            : [.. await _columns.PresentAsync(table, columns, ct).ConfigureAwait(false)];
    }

    /// <summary>The link alias <see cref="LeaveOutSuppressed"/> joins the row's import batch under.</summary>
    internal const string BatchAlias = "migrationguardbatch";

    // Any person at all, for asking EndOf which statuses can end the suppression. Declared before its use: static initialisers run in order.
    private static readonly Guid AnyPerson = new("00000000-0000-0000-0000-000000000001");

    // The statuses a batch may have for the guard to let its rows through, asked of the one function that decides it (with a person
    // for both moves), so this list cannot differ from the guard's.
    private static readonly object[] StatusesTheGuardMayLetThrough =
    [
        .. Enum.GetValues<ImportBatchStatus>()
            .Where(s => ImportBatchStatuses.EndOf(s, AnyPerson, AnyPerson) is ImportBatchEnd.Released or ImportBatchEnd.RolledBack)
            .Select(s => (object)(int)s),
    ];

    /// <summary>
    /// Adds to <paramref name="query"/> (over a table of <see cref="LandingTables"/>) the conditions that leave suppressed rows out in
    /// Dataverse, for a consumer that caps the rows one run reads: suppressed rows are never stamped or closed by the consumer, so read
    /// oldest first they would use up the cap of every run and rows behind them would never be reached.
    /// <paramref name="presentColumns"/> is <see cref="PresentColumnsForAsync"/>'s answer; a column not in it adds no condition.
    /// <paramref name="forContent"/> adds the document rule of <see cref="GetContentSuppressionAsync"/>.
    /// </summary>
    /// <remarks>
    /// <para><b>Not the authority.</b> The filter is never stricter than the guard, and it lets through some rows the guard suppresses, so
    /// the consumer still asks the guard for each row. It leaves in a batch that is Released or Rolled back and names no person for it (the
    /// guard suppresses it and logs it), so those rows still count against the consumer's cap.</para>
    /// <para><b>The batch.</b> A left outer join, with the status condition in the query's own criteria (the link's alias as the condition's
    /// <c>EntityName</c>), not on the link: there it would only empty the joined columns. The order stays on the row's own columns, which
    /// Dataverse's paging cookie supports.</para>
    /// <para>Component justification (CLAUDE.md §11): Existing: <see cref="GetSuppressionAsync"/> answers for a row already read. Extension:
    /// this is a function beside it, from the same constants. Cost of doing nothing: an import larger than a consumer's cap stops that
    /// consumer for every other row until the batch is released, and for good where the rule is permanent.</para>
    /// </remarks>
    public static void LeaveOutSuppressed(QueryExpression query, IReadOnlyCollection<string> presentColumns, bool forContent = false)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(presentColumns);
        bool Present(string column) => presentColumns.Contains(column, StringComparer.OrdinalIgnoreCase);
        bool Over(string table) => string.Equals(query.EntityName, table, StringComparison.OrdinalIgnoreCase);

        // The empty case is its own condition throughout, so no filter depends on how a comparison treats an empty column.
        if (Present(ImportBatchColumn))
        {
            var batch = query.AddLink(ImportBatchStore.EntityName, ImportBatchColumn, ImportBatchStore.EntityName + "id", JoinOperator.LeftOuter);
            batch.EntityAlias = BatchAlias;

            var released = new FilterExpression(LogicalOperator.Or);
            released.AddCondition(ImportBatchColumn, ConditionOperator.Null);
            released.AddCondition(BatchAlias, ImportBatchStore.StatusColumn, ConditionOperator.In, StatusesTheGuardMayLetThrough);
            query.Criteria.AddFilter(released);
        }

        if (Over(EventTable) && Present(EventSourceColumn))
        {
            var native = new FilterExpression(LogicalOperator.Or);
            native.AddCondition(EventSourceColumn, ConditionOperator.Null);
            native.AddCondition(EventSourceColumn, ConditionOperator.NotEqual, LandingColumns.SourceMigrationValue);
            query.Criteria.AddFilter(native);
        }

        if (forContent && Over(DocumentTable) && Present(ContentNotMigratedColumn))
        {
            var withContent = new FilterExpression(LogicalOperator.Or);
            withContent.AddCondition(ContentNotMigratedColumn, ConditionOperator.Null);
            withContent.AddCondition(ContentNotMigratedColumn, ConditionOperator.Equal, false);
            query.Criteria.AddFilter(withContent);
        }
    }

    /// <summary>
    /// How many rows of <paramref name="selection"/> (events, or with <paramref name="forContent"/> documents) carry the flag and no batch:
    /// the rows <see cref="LeaveOutSuppressed"/> keeps from a consumer that would have answered <see cref="ReasonFlagWithoutBatch"/>, for the
    /// consumer's report. One query that returns one row and Dataverse's count, which stops at 5000 (5000 then means "or more").
    /// Never throws except when cancelled: null when the count failed (logged) or when either column is not in
    /// <paramref name="presentColumns"/>. The query is the caller's own copy: its columns, order and paging are replaced.
    /// </summary>
    public async Task<int?> CountFlaggedWithoutBatchAsync(
        QueryExpression selection, IReadOnlyCollection<string> presentColumns, bool forContent = false, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(presentColumns);
        var flag = forContent ? ContentNotMigratedColumn : EventSourceColumn;
        if (!presentColumns.Contains(ImportBatchColumn) || !presentColumns.Contains(flag))
        {
            return null;
        }

        selection.ColumnSet = new ColumnSet(false);
        selection.Orders.Clear();
        selection.PageInfo = new PagingInfo { Count = 1, PageNumber = 1, ReturnTotalRecordCount = true };
        selection.Criteria.AddCondition(ImportBatchColumn, ConditionOperator.Null);
        selection.Criteria.AddCondition(flag, ConditionOperator.Equal, forContent ? true : LandingColumns.SourceMigrationValue);
        try
        {
            var counted = await _entities.RetrieveMultipleAsync(selection, ct).ConfigureAwait(false);
            return counted.TotalRecordCountLimitExceeded ? CountLimit
                : counted.TotalRecordCount >= 0 ? counted.TotalRecordCount
                : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                "The {Table} rows held back by a flag without an import batch could not be counted ({ExceptionType}); the run goes on",
                selection.EntityName, ex.GetType().Name);
            return null;
        }
    }

    // Dataverse's own limit for ReturnTotalRecordCount on a standard table.
    private const int CountLimit = 5000;

    // The probe's metadata read: the table's columns through the entity service (one RetrieveEntityRequest). A fault propagates to
    // the probe, which answers "present" and does not cache it.
    private async Task<bool> ColumnExistsAsync(string table, string column, CancellationToken ct)
    {
        var columns = await _entities.GetColumnMetadataAsync(table, ct).ConfigureAwait(false);
        return columns.ContainsKey(column);
    }

    /// <summary>True when <paramref name="row"/> is suppressed (an unreleased batch, or a migrated history event).</summary>
    public async Task<bool> IsSuppressedAsync(Entity row, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        return (await GetSuppressionAsync(MigrationGuardRow.From(row), null, ct).ConfigureAwait(false)).IsSuppressed;
    }

    /// <summary>The batch-level answer: true unless <paramref name="importBatchId"/> is Released or Rolled back by a named person.</summary>
    public async Task<bool> IsSuppressedAsync(Guid importBatchId, CancellationToken ct = default) =>
        importBatchId != Guid.Empty && await GetBatchSuppressionAsync(importBatchId, ct).ConfigureAwait(false) is { IsSuppressed: true };

    /// <summary>
    /// The answer for one row, with its reason code. <paramref name="checkOnlyBatchId"/> is task 061's check-only bypass: rows of
    /// that batch are not suppressed.
    /// </summary>
    public async Task<MigrationSuppression> GetSuppressionAsync(
        MigrationGuardRow row, Guid? checkOnlyBatchId = null, CancellationToken ct = default)
    {
        var batch = row.ImportBatchId is { } id && id != Guid.Empty ? id : (Guid?)null;
        if (batch is { } bypassed && checkOnlyBatchId == bypassed)
        {
            return MigrationSuppression.None;
        }

        if (string.Equals(row.Table, EventTable, StringComparison.OrdinalIgnoreCase)
            && row.EventSource == LandingColumns.SourceMigrationValue)
        {
            return MigrationSuppression.Because(ReasonOfFlag(row, ReasonMigratedEvent));
        }

        return batch is { } batchId
            ? await GetBatchSuppressionAsync(batchId, ct).ConfigureAwait(false)
            : MigrationSuppression.None;
    }

    /// <summary>
    /// <see cref="GetSuppressionAsync"/> for the document profile and index pipeline: a <c>sprk_document</c> marked "content not
    /// migrated" is also suppressed, whatever its batch's status (design §9.3).
    /// </summary>
    public Task<MigrationSuppression> GetContentSuppressionAsync(MigrationGuardRow row, CancellationToken ct = default)
    {
        if (row.ContentNotMigrated && string.Equals(row.Table, DocumentTable, StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(MigrationSuppression.Because(ReasonOfFlag(row, ReasonContentNotMigrated)));
        }

        return GetSuppressionAsync(row, null, ct);
    }

    private static string ReasonOfFlag(MigrationGuardRow row, string reason) =>
        row.ImportBatchRead && (row.ImportBatchId ?? Guid.Empty) == Guid.Empty ? ReasonFlagWithoutBatch : reason;

    /// <summary>
    /// For a consumer that holds only a row's id (a queued job whose payload names the row): reads the row's guard columns
    /// (<see cref="ColumnsFor"/>, one retrieve) through the entity service and answers as <see cref="GetSuppressionAsync"/>, or
    /// as <see cref="GetContentSuppressionAsync"/> when <paramref name="forContent"/> (the profile and index pipeline). A table
    /// that carries no landing columns is never suppressed and is not read. Tolerant (owner decision 2026-12-14): only the
    /// columns this environment has are selected (<see cref="PresentColumnsForAsync"/>), so where task 012 is not applied the row
    /// is not read at all and is not suppressed, instead of the read faulting on every job. A failure of this row read is the
    /// consumer's own read failure and propagates (only the batch-status read fails closed).
    /// </summary>
    public async Task<MigrationSuppression> GetRowSuppressionAsync(
        string table, Guid id, bool forContent, CancellationToken ct = default)
    {
        if (id == Guid.Empty || ColumnsFor(table).Length == 0)
        {
            return MigrationSuppression.None;
        }

        var columns = await PresentColumnsForAsync(table, ct).ConfigureAwait(false);
        if (columns.Length == 0)
        {
            return MigrationSuppression.None; // task 012 not applied here: no batch to read, so nothing is suppressed
        }

        var row = await _entities.RetrieveAsync(table, id, columns, ct).ConfigureAwait(false);
        if (row is null)
        {
            return MigrationSuppression.None; // no row, nothing migrated to protect; the consumer's own read reports it missing
        }

        var facts = MigrationGuardRow.From(row, table, columns);
        return forContent
            ? await GetContentSuppressionAsync(facts, ct).ConfigureAwait(false)
            : await GetSuppressionAsync(facts, null, ct).ConfigureAwait(false);
    }

    private async Task<MigrationSuppression> GetBatchSuppressionAsync(Guid batchId, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        if (_cache.TryGetValue(batchId, out var cached) && (cached.ExpiresAt is null || cached.ExpiresAt > now))
        {
            return cached.Answer;
        }

        ImportBatchEnd end;
        try
        {
            var row = await _entities.RetrieveAsync(ImportBatchStore.EntityName, batchId, BatchStatusColumns, ct).ConfigureAwait(false);
            int? stored = row.Attributes.TryGetValue(ImportBatchStore.StatusColumn, out var value) && value is OptionSetValue option
                ? option.Value
                : null;
            if (!ImportBatchStatuses.TryFromOptionValue(stored, out var status))
            {
                _logger.LogWarning(
                    "{Code}: import batch {ImportBatchId} has no known status; its rows are suppressed (fail closed)",
                    BatchUnreadableCode, batchId);
                return MigrationSuppression.Because(ReasonBatchUnreadable);
            }

            end = ImportBatchStatuses.EndOf(
                status,
                ImportBatchStore.PersonIn(row, ImportBatchStore.ReleasedByColumn),
                ImportBatchStore.PersonIn(row, ImportBatchStore.RolledBackByColumn));
            if (end == ImportBatchEnd.PersonMissing)
            {
                _logger.LogWarning(
                    "{Code}: import batch {ImportBatchId} is {Status} and names no person for it; its rows are suppressed (fail closed)",
                    BatchPersonMissingCode, batchId, status);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "{Code}: import batch {ImportBatchId} status read failed ({ExceptionType}); its rows are suppressed (fail closed)",
                BatchUnreadableCode, batchId, ex.GetType().Name);
            return MigrationSuppression.Because(ReasonBatchUnreadable);
        }

        // Released and Rolled back by a named person both end batch suppression (owner decision 2026-12-14), and only that answer is kept
        // for the process. Failed is not one of them: it can resume (Failed to Loading), and it stays suppressed.
        var answer = end switch
        {
            ImportBatchEnd.Released or ImportBatchEnd.RolledBack => MigrationSuppression.None,
            ImportBatchEnd.PersonMissing => MigrationSuppression.Because(ReasonPersonMissing),
            _ => MigrationSuppression.Because(ReasonUnreleasedBatch),
        };
        _cache[batchId] = new CachedAnswer(answer, answer.IsSuppressed ? now + UnreleasedCacheDuration : null);
        return answer;
    }

    private readonly record struct CachedAnswer(MigrationSuppression Answer, DateTimeOffset? ExpiresAt);
}
