// Report-only scan for polymorphic regarding pairs that name a deleted record (GitHub #3396; ADR-036 A1, ADR-052).
//
// Component Justification (CLAUDE.md §11):
//   (1) Existing — SecureRootInheritance.ExistingPairParentAsync checks that a pair's parent exists, but only for BFF-managed
//       project pairs and only at write time; SecureChildShareReconciliationJob (another project's) reconciles shares, and
//       DeletedDocumentIndexSweepJob (the pattern copied here) removes index chunks of deleted documents.
//   (2) Extension — not extended: the share job would mix one project's reconciliation with schema hygiene it does not own,
//       and a write-time helper is the wrong place for a cross-table scan.
//   (3) Cost of doing nothing — a matter or project deleted on its form leaves every pair naming it in place (the id column
//       has no referential integrity), RecordContainerResolver then refuses every record below it with
//       container_ancestor_unresolved / _ambiguous, and nothing names the cause, so each case is found by hand.
//
// Placement (bff-extensions.md): BFF, on the ADR-036 host (ADR-052: short, bounded Dataverse reads on a schedule, no
// Function signal). No endpoint, no package, no Dataverse column, NO WRITE.

using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Finance.Procedures;

namespace Sprk.Bff.Api.Services.Dataverse;

/// <summary>Configuration of <see cref="DanglingRegardingPairReportJob"/> (section <c>DanglingRegardingPairReport</c>).</summary>
public sealed class DanglingRegardingPairReportOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "DanglingRegardingPairReport";

    /// <summary>Whether a run scans anything. Default false: the job is turned on per environment, and off it reads nothing.</summary>
    public bool Enabled { get; set; }

    /// <summary>The most finding lines one run logs (default 500). The summary and the run result count every finding.</summary>
    public int MaxFindingLines { get; set; } = 500;
}

/// <summary>
/// Weekly, reports the polymorphic regarding pairs (<c>sprk_regardingrecordtype</c> + <c>sprk_regardingrecordid</c>) that the
/// storage walk cannot follow because the named record is gone or the pair is malformed. It writes nothing to Dataverse.
/// </summary>
/// <remarks>
/// <para><b>Which rows.</b> The tables the storage walk reads with the pair, taken from the resolver itself
/// (<see cref="RecordContainerResolver.ChildAncestorLinks.WalkedRegardingPairTables"/>), every row whose pair id is set, in
/// any state, read app-only in pages of 5000 with the paging cookie.</para>
/// <para><b>Skipped as the walk skips them</b> (its rule 3): a pair whose id is the id of one of the row's compared typed links
/// or typed party lookups names that referentially enforced record, so it is never reported.</para>
/// <para><b>Classified as the walk classifies</b> (its rule 5): the pair's type is read from <c>sprk_recordtype_ref</c> and
/// given the resolver's own kind (<see cref="RecordContainerResolver.ChildAncestorLinks.KindOf"/>). A root or an intermediate
/// is a record the walk reads: its existence is checked. A party adds nothing to the walk, so a missing party is only counted
/// (<c>partyTypeMissing</c>), never a finding line. A type the walk does not classify is refused by it without a read: it is
/// reported <c>type_unclassified</c> and nothing is queried. No table is ever queried whose name the kind table does not
/// hold, whatever a type row says.</para>
/// <para><b>Categories.</b> <c>id_not_guid</c> (the id is not a GUID, or is empty); <c>type_missing</c> (no type on a table
/// that carries one); <c>type_unknown</c> (the type row is gone or its logical name is blank; the line carries the type id);
/// <c>type_unclassified</c>; <c>target_missing</c> (the named root or intermediate does not exist; <c>targetKind</c> says
/// which); <c>unchecked</c> (its existence query failed: never counted missing). A <c>sprk_document</c> pair has no type
/// column: its id is looked up in every table the kind table classifies as a root or an intermediate, and no match is
/// <c>target_missing</c> (untyped).</para>
/// <para><b>Flags.</b> <c>typedDisagrees</c>: at least one of the row's compared typed links is set and the pair names a
/// different id (the walk refuses the row whatever the pair names: ambiguous, or held when that link is a held one).
/// <c>pairOnly</c>: none of the row's compared typed links is set, so the pair alone names the record the row is filed
/// under (rule 5); a set party lookup does not count as a typed link.</para>
/// <para><b>Reads.</b> The type rows once per run, then per named table one <c>in</c> query per 100 distinct ids, selecting
/// the id only; no row is read on its own. Every read goes through a <see cref="WriteRefusingEntityService"/>, so a write
/// member throws before anything is sent (and the ArchTest <c>DryRunNoWriteGuardTests</c> pins that the job's IL references
/// none).</para>
/// <para><b>Output.</b> One line per finding or unchecked row, prefixed <c>[REGARDING-PAIR] run={RunId}</c>, up to
/// <see cref="DanglingRegardingPairReportOptions.MaxFindingLines"/>; one summary line with the counts by table and category;
/// the same counts in the run result. Table names, row ids, the pair id, the type id, the type logical name (only when it is a
/// well-formed logical name, else <c>-</c>) and flags only, never a record name or a field value (a pair id that is not a GUID
/// is not logged).</para>
/// <para><b>ADR-036 A1.</b> Registered through <c>AddScheduledJob</c>; one heartbeat per attempt; idempotent (it reads only).
/// A table whose pair scan fails is counted <c>tablesFailed</c> and the other tables are still scanned; the run succeeds with
/// an error message naming the partial result. A failed type read throws, so the run is recorded failed and the next tick
/// repeats it. Cancellation always propagates.</para>
/// </remarks>
public sealed class DanglingRegardingPairReportJob : IScheduledJob
{
    public const string JobIdConstant = "dangling-regarding-pair-report";

    /// <summary>Sundays at 02:20 UTC.</summary>
    internal const string DefaultCronSchedule = "20 2 * * 0";

    /// <summary>The per-attempt heartbeat.</summary>
    public static readonly EventId Heartbeat = new(9396, "DanglingRegardingPairReportHeartbeat");

    internal const string TargetMissing = "target_missing";
    internal const string TypeMissing = "type_missing";
    internal const string TypeUnknown = "type_unknown";
    internal const string TypeUnclassified = "type_unclassified";
    internal const string IdNotGuid = "id_not_guid";
    internal const string Unchecked = "unchecked";

    internal const int PageSize = 5000;
    internal const int InBatchSize = 100;

    private const string RecordTypeRefTable = "sprk_recordtype_ref";
    private const string RecordTypeRefIdColumn = "sprk_recordtype_refid";
    private const string RecordTypeLogicalNameColumn = "sprk_recordlogicalname";

    /// <summary>A Dataverse entity logical name (as <c>QuickCreateRequest</c>): only such a type name reaches a log line.</summary>
    private static readonly Regex LogicalNamePattern = new(@"^[a-z][a-z0-9_]{0,63}\z", RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions ResultJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptionsMonitor<DanglingRegardingPairReportOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DanglingRegardingPairReportJob> _logger;

    public DanglingRegardingPairReportJob(
        IServiceScopeFactory scopeFactory,
        IOptionsMonitor<DanglingRegardingPairReportOptions> options,
        TimeProvider timeProvider,
        ILogger<DanglingRegardingPairReportJob> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string JobId => JobIdConstant;

    public string DisplayName => "Dangling Regarding Pair Report";

    public string Description =>
        "Reports polymorphic regarding pairs that name a deleted record or are malformed, on the tables the storage resolver walks. Writes nothing (GitHub #3396).";

    public async Task<JobRunResult> ExecuteAsync(JobRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var started = _timeProvider.GetTimestamp();
        var options = _options.CurrentValue;
        var counts = new ReportCounts();

        if (!options.Enabled)
        {
            counts.SkippedReason = "disabled";
            LogHeartbeat(context, counts);
            return new JobRunResult(true, null, 0, _timeProvider.GetElapsedTime(started), Serialize(counts), Skipped: true);
        }

        List<Finding> findings;
        try
        {
            using var scope = _scopeFactory.CreateScope();

            // "No write" is a property of the type: every write member of this service throws before anything is sent.
            var entities = new WriteRefusingEntityService(scope.ServiceProvider.GetRequiredService<IGenericEntityService>());
            findings = await ScanAsync(entities, counts, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            counts.Failed = true;
            LogHeartbeat(context, counts);
            throw;
        }

        Report(context, findings, counts, Math.Max(0, options.MaxFindingLines));
        LogHeartbeat(context, counts);
        return new JobRunResult(
            true,
            ErrorMessageOf(counts),
            counts.RowsScanned,
            _timeProvider.GetElapsedTime(started),
            Serialize(counts));
    }

    /// <summary>The partial result in words (tables whose scan failed, pairs that could not be checked); null when neither.</summary>
    private static string? ErrorMessageOf(ReportCounts counts)
    {
        var parts = new List<string>();
        if (counts.TablesFailed > 0)
        {
            parts.Add($"{counts.TablesFailed} tables could not be scanned ({string.Join(", ", counts.FailedTables)}).");
        }

        if (counts.Unchecked > 0)
        {
            parts.Add($"{counts.Unchecked} pairs could not be checked (a target table could not be queried).");
        }

        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    // ── scan ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<List<Finding>> ScanAsync(WriteRefusingEntityService entities, ReportCounts counts, CancellationToken ct)
    {
        var findings = new List<Finding>();
        var tables = RecordContainerResolver.ChildAncestorLinks.WalkedRegardingPairTables;

        foreach (var table in tables)
        {
            try
            {
                await ScanTableAsync(entities, table, findings, counts, ct).ConfigureAwait(false);
                counts.TablesScanned++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // One table's scan failing does not hide the others. The findings it produced before failing are real and
                // kept; the run result names the table.
                counts.TablesFailed++;
                counts.FailedTables.Add(table.Table);
                _logger.LogWarning(ex,
                    "[REGARDING-PAIR] The pair scan of table {Table} failed; the other tables are still scanned.", table.Table);
            }
        }

        // Every table the walk reads above a row: a root or an intermediate in the resolver's kind table. An untyped pair
        // (sprk_document) is looked up in each of them.
        string[] walkable = tables.IsDefaultOrEmpty
            ? []
            : [.. tables[0].ClassifiedTypes.Where(t => IsWalkable(t.Kind)).Select(t => t.Type)];

        // The type map, once per run: every distinct type id the candidates carry.
        var typeIds = findings.Where(f => f.Category is null && f.TypeId is not null).Select(f => f.TypeId!.Value).Distinct().ToList();
        var typeNames = await ReadTypeNamesAsync(entities, typeIds, ct).ConfigureAwait(false);

        var wanted = new Dictionary<string, HashSet<Guid>>(StringComparer.Ordinal);
        foreach (var finding in findings.Where(f => f.Category is null))
        {
            if (finding.Untyped)
            {
                foreach (var target in walkable)
                {
                    Want(wanted, target, finding.PairId!.Value);
                }

                continue;
            }

            if (!typeNames.TryGetValue(finding.TypeId!.Value, out var logicalName))
            {
                finding.Category = TypeUnknown;
                continue;
            }

            finding.TypeLogicalName = logicalName;

            // The walk's rule 5, by the resolver's own classification: only a classified name is ever queried.
            finding.TargetKind = RecordContainerResolver.ChildAncestorLinks.KindOf(logicalName);
            if (finding.TargetKind is null)
            {
                finding.Category = TypeUnclassified;
                continue;
            }

            Want(wanted, logicalName, finding.PairId!.Value);
        }

        var found = new Dictionary<string, HashSet<Guid>>(StringComparer.Ordinal);
        var uncheckedTables = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (target, ids) in wanted.OrderBy(w => w.Key, StringComparer.Ordinal))
        {
            var present = await ReadExistingIdsAsync(entities, target, ids, ct).ConfigureAwait(false);
            if (present is null)
            {
                uncheckedTables.Add(target);
                continue;
            }

            found[target] = present;
        }

        var reported = new List<Finding>();
        foreach (var finding in findings)
        {
            if (finding.Category is null)
            {
                string[] targets = finding.Untyped ? walkable : [finding.TypeLogicalName!];
                if (targets.Any(t => found.TryGetValue(t, out var ids) && ids.Contains(finding.PairId!.Value)))
                {
                    continue;
                }

                var notChecked = targets.Any(uncheckedTables.Contains);
                if (finding.TargetKind == RecordContainerResolver.ChildAncestorLinks.RecordKind.Party)
                {
                    // A party is not ownership: the walk adds nothing for it, so a missing one strands nothing.
                    if (!notChecked)
                    {
                        counts.PartyTypeMissing++;
                    }

                    continue;
                }

                finding.Category = notChecked ? Unchecked : TargetMissing;
            }

            reported.Add(finding);
        }

        return reported;
    }

    private static bool IsWalkable(RecordContainerResolver.ChildAncestorLinks.RecordKind kind) =>
        kind is RecordContainerResolver.ChildAncestorLinks.RecordKind.Root or RecordContainerResolver.ChildAncestorLinks.RecordKind.Intermediate;

    private static async Task ScanTableAsync(
        WriteRefusingEntityService entities, RecordContainerResolver.RegardingPairTable table, List<Finding> findings, ReportCounts counts,
        CancellationToken ct)
    {
        var columns = new List<string> { RecordContainerResolver.RegardingRecordIdColumn };
        if (table.HasPairTypeColumn)
        {
            columns.Add(RecordContainerResolver.RegardingRecordTypeColumn);
        }

        columns.AddRange(table.ComparedLinks.Select(l => l.Column));
        columns.AddRange(table.PartyColumns);

        var query = new QueryExpression(table.Table)
        {
            ColumnSet = new ColumnSet([.. columns.Distinct(StringComparer.Ordinal)]),
            PageInfo = new PagingInfo { Count = PageSize, PageNumber = 1 },
        };
        query.Criteria.AddCondition(RecordContainerResolver.RegardingRecordIdColumn, ConditionOperator.NotNull);

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var page = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            foreach (var row in page.Entities)
            {
                counts.RowsScanned++;
                if (Classify(row, table) is { } finding)
                {
                    findings.Add(finding);
                }
            }

            if (!page.MoreRecords)
            {
                return;
            }

            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = page.PagingCookie;
        }
    }

    /// <summary>
    /// The first look at one row: <see langword="null"/> when the pair names nothing or agrees with a typed lookup by id;
    /// otherwise a finding, categorized now (malformed pair) or after the type and existence reads.
    /// </summary>
    internal static Finding? Classify(Entity row, RecordContainerResolver.RegardingPairTable table)
    {
        var rawId = row.GetAttributeValue<string>(RecordContainerResolver.RegardingRecordIdColumn);
        if (string.IsNullOrWhiteSpace(rawId))
        {
            return null;
        }

        var setLinks = table.ComparedLinks
            .Select(l => row.GetAttributeValue<EntityReference>(l.Column)?.Id ?? Guid.Empty)
            .Where(id => id != Guid.Empty)
            .ToList();
        var finding = new Finding(table.Table, row.Id, untyped: !table.HasPairTypeColumn)
        {
            TypedDisagrees = setLinks.Count > 0,
        };

        if (!Guid.TryParse(rawId.Trim(), out var pairId) || pairId == Guid.Empty)
        {
            finding.Category = IdNotGuid;
            return finding;
        }

        // The walk's rule 3: the pair names a referentially enforced typed link (or party) set on the same row.
        if (setLinks.Contains(pairId)
            || table.PartyColumns.Any(c => row.GetAttributeValue<EntityReference>(c)?.Id == pairId))
        {
            return null;
        }

        finding.PairId = pairId;
        if (table.HasPairTypeColumn)
        {
            var typeId = row.GetAttributeValue<EntityReference>(RecordContainerResolver.RegardingRecordTypeColumn)?.Id ?? Guid.Empty;
            if (typeId == Guid.Empty)
            {
                finding.Category = TypeMissing;
                return finding;
            }

            finding.TypeId = typeId;
        }

        return finding;
    }

    private static void Want(Dictionary<string, HashSet<Guid>> wanted, string table, Guid id)
    {
        if (!wanted.TryGetValue(table, out var ids))
        {
            wanted[table] = ids = [];
        }

        ids.Add(id);
    }

    /// <summary>Type id → trimmed, lower-cased logical name; a type row that is missing or blank is absent from the map.</summary>
    private static async Task<Dictionary<Guid, string>> ReadTypeNamesAsync(
        WriteRefusingEntityService entities, List<Guid> typeIds, CancellationToken ct)
    {
        var names = new Dictionary<Guid, string>();
        foreach (var batch in typeIds.Chunk(InBatchSize))
        {
            ct.ThrowIfCancellationRequested();
            var query = new QueryExpression(RecordTypeRefTable) { ColumnSet = new ColumnSet(RecordTypeLogicalNameColumn) };
            query.Criteria.AddCondition(RecordTypeRefIdColumn, ConditionOperator.In, batch.Cast<object>().ToArray());
            var page = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            foreach (var row in page.Entities)
            {
                var name = row.GetAttributeValue<string>(RecordTypeLogicalNameColumn);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    names[row.Id] = name.Trim().ToLowerInvariant();
                }
            }
        }

        return names;
    }

    /// <summary>
    /// The ids of <paramref name="ids"/> that exist in <paramref name="table"/> (a name from the resolver's kind table), read
    /// in batches of 100 selecting the id only; <see langword="null"/> when the table cannot be queried (logged; its pairs are
    /// reported unchecked, never missing).
    /// </summary>
    private async Task<HashSet<Guid>?> ReadExistingIdsAsync(
        WriteRefusingEntityService entities, string table, HashSet<Guid> ids, CancellationToken ct)
    {
        var idColumn = PrimaryIdColumnOf(table);
        var present = new HashSet<Guid>();
        try
        {
            foreach (var batch in ids.Chunk(InBatchSize))
            {
                ct.ThrowIfCancellationRequested();
                var query = new QueryExpression(table) { ColumnSet = new ColumnSet(idColumn) };
                query.Criteria.AddCondition(idColumn, ConditionOperator.In, batch.Cast<object>().ToArray());
                var page = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
                foreach (var row in page.Entities)
                {
                    present.Add(row.Id != Guid.Empty ? row.Id : row.GetAttributeValue<Guid>(idColumn));
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "[REGARDING-PAIR] The existence check on table {Table} failed for {Count} pair ids; they are reported unchecked, not missing.",
                table, ids.Count);
            return null;
        }

        return present;
    }

    /// <summary>
    /// The primary id column of a table a pair can name: <c>{table}id</c>, except the one activity table the walk classifies
    /// (<c>email</c>), whose id is <c>activityid</c>.
    /// </summary>
    internal static string PrimaryIdColumnOf(string table) => table == "email" ? "activityid" : table + "id";

    /// <summary>A type logical name as logged: the name when it is a well-formed logical name, otherwise <c>-</c>.</summary>
    internal static string LoggableTypeName(string? name) => name is not null && LogicalNamePattern.IsMatch(name) ? name : "-";

    // ── report ───────────────────────────────────────────────────────────────────────────────────────────────────

    private void Report(JobRunContext context, List<Finding> findings, ReportCounts counts, int cap)
    {
        foreach (var finding in findings)
        {
            if (finding.Category == Unchecked)
            {
                counts.Unchecked++;
            }
            else
            {
                counts.Findings++;
                if (finding.TypedDisagrees)
                {
                    counts.TypedDisagrees++;
                }
                else
                {
                    counts.PairOnly++;
                }
            }

            if (!counts.ByTable.TryGetValue(finding.Table, out var byCategory))
            {
                counts.ByTable[finding.Table] = byCategory = new SortedDictionary<string, int>(StringComparer.Ordinal);
            }

            byCategory[finding.Category!] = byCategory.GetValueOrDefault(finding.Category!) + 1;

            if (counts.FindingLinesLogged >= cap)
            {
                counts.Capped = true;
                continue;
            }

            counts.FindingLinesLogged++;
            _logger.LogWarning(
                "[REGARDING-PAIR] run={RunId} table={Table} row={RowId} pair={PairId} type={TypeLogicalName} category={Category} "
                + "targetKind={TargetKind} typedDisagrees={TypedDisagrees} pairOnly={PairOnly} untyped={Untyped} typeId={TypeId}",
                context.RunId, finding.Table, finding.RowId, finding.PairId?.ToString() ?? "-", LoggableTypeName(finding.TypeLogicalName),
                finding.Category, TargetKindText(finding), finding.TypedDisagrees, !finding.TypedDisagrees, finding.Untyped,
                finding.TypeId?.ToString() ?? "-");
        }

        _logger.LogInformation(
            "[REGARDING-PAIR] run={RunId} summary tables={Tables} tablesFailed={TablesFailed} rows={Rows} findings={Findings} "
            + "logged={Logged} capped={Capped} typedDisagrees={TypedDisagrees} pairOnly={PairOnly} unchecked={Unchecked} "
            + "partyTypeMissing={PartyTypeMissing} byTable={ByTable}",
            context.RunId, counts.TablesScanned, counts.TablesFailed, counts.RowsScanned, counts.Findings, counts.FindingLinesLogged,
            counts.Capped, counts.TypedDisagrees, counts.PairOnly, counts.Unchecked, counts.PartyTypeMissing,
            string.Join("; ", counts.ByTable.Select(t => $"{t.Key}: " + string.Join(", ", t.Value.Select(c => $"{c.Key}={c.Value}")))));
    }

    /// <summary><c>root</c> / <c>intermediate</c> for a typed pair the walk reads; <c>-</c> otherwise (malformed, untyped).</summary>
    private static string TargetKindText(Finding finding) => finding.TargetKind switch
    {
        RecordContainerResolver.ChildAncestorLinks.RecordKind.Root => "root",
        RecordContainerResolver.ChildAncestorLinks.RecordKind.Intermediate => "intermediate",
        _ => "-",
    };

    private void LogHeartbeat(JobRunContext context, ReportCounts counts) =>
        _logger.LogInformation(
            Heartbeat,
            "Dangling regarding pair report attempt {Attempt}: run={RunId} failed={Failed} skipped={Skipped} tables={Tables} "
            + "tablesFailed={TablesFailed} rows={Rows} findings={Findings} unchecked={Unchecked} correlationId={CorrelationId}",
            context.Attempt, context.RunId, counts.Failed, counts.SkippedReason ?? "no", counts.TablesScanned, counts.TablesFailed,
            counts.RowsScanned, counts.Findings, counts.Unchecked, context.CorrelationId);

    private static string Serialize(ReportCounts counts) => JsonSerializer.Serialize(counts, ResultJsonOptions);

    /// <summary>One row's pair defect. Ids, table names, the type's kind and flags only.</summary>
    internal sealed class Finding(string table, Guid rowId, bool untyped)
    {
        public string Table { get; } = table;
        public Guid RowId { get; } = rowId;
        public bool Untyped { get; } = untyped;
        public Guid? PairId { get; set; }
        public Guid? TypeId { get; set; }
        public string? TypeLogicalName { get; set; }
        public RecordContainerResolver.ChildAncestorLinks.RecordKind? TargetKind { get; set; }
        public string? Category { get; set; }
        public bool TypedDisagrees { get; init; }
    }

    /// <summary>The run's counts (ResultJson).</summary>
    internal sealed class ReportCounts
    {
        public string? SkippedReason { get; set; }
        public bool Failed { get; set; }
        public int TablesScanned { get; set; }
        public int TablesFailed { get; set; }
        public List<string> FailedTables { get; } = [];
        public int RowsScanned { get; set; }
        public int Findings { get; set; }
        public int FindingLinesLogged { get; set; }
        public bool Capped { get; set; }
        public int TypedDisagrees { get; set; }
        public int PairOnly { get; set; }
        public int Unchecked { get; set; }
        public int PartyTypeMissing { get; set; }
        public SortedDictionary<string, SortedDictionary<string, int>> ByTable { get; } = new(StringComparer.Ordinal);
    }
}
