// unified-access-control-r2 task 173 (owner rounds 81 and 84; GitHub #1423).
//
// Component Justification (CLAUDE.md §11):
//   (1) Existing — SecureChildReconciliationJob's recent-changes pass lists changed child rows and walks DOWN from secure
//       records (SecureChildReconciler.Pass.LoadDescendantsAsync), but it reconciles OWNERSHIP of rows under secure records
//       only, and filters out every row the Secure team already owns. CoreAncestorStampReconciliationJob repairs stamp
//       COPIES. Nothing keeps a child's displayed Access Permission equal to its parents'.
//   (2) Extension — It runs INSIDE SecureChildReconciliationJob (ADR-036/052: no new job, no new timer; constraint of the
//       task). It is a class of its own rather than more code in the job or the reconciler because its listing, watermark
//       and failure must stay apart from the secure pass: a fault here must never stall secure isolation (#1378, "do not
//       widen it"). The rule itself is ParentLineageWalk / InheritedAccessPermission — the same code the stamp path calls.
//   (3) Cost of doing nothing — a child re-filed outside the BFF, a child whose matter turns Restricted, a hand edit of a
//       parented child, and every child created before this task keep showing a value their parent does not hold.
//
// Placement (bff-extensions.md; ADR-052): BFF, on the existing 2-minute job. No package, endpoint, column, interface or DI
// registration (the job constructs it per run from its scope).

using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Access;

/// <summary>What one access-permission pass did (task 173).</summary>
internal sealed record ChildAccessPermissionRun
{
    /// <summary>A listing or descent that could not complete: nothing was decided from it, and the window is looked at again.</summary>
    public string? Failure { get; init; }

    /// <summary>Rows of the listed tables modified since the window start (the seeds of the downward walk).</summary>
    public int RowsChanged { get; init; }

    /// <summary>To Do / Event / Communication / Document rows decided this pass.</summary>
    public int Examined { get; init; }

    public int AlreadyCorrect { get; init; }
    public int Changed { get; init; }
    public int WouldChange { get; init; }

    /// <summary>Rows with no parent: their own value stands, never written (round 81).</summary>
    public int Parentless { get; init; }

    /// <summary>Rows whose parents could not be decided (unreadable, missing, too deep, a loop): not written, carried. Also a
    /// parentless communication whose own value is no known level: reported, not carried (a retry would read the same value);
    /// the Restricted bar still runs on it (#3707).</summary>
    public int Undetermined { get; init; }

    /// <summary>Writes that failed: carried, and the run is not a success.</summary>
    public int Failed { get; init; }

    /// <summary>Rows whose value differs but were not written because the run reached its write cap (verifier F3).</summary>
    public int Deferred { get; init; }

    /// <summary>The run stopped writing at its cap: the caller keeps the window, so the next run continues.</summary>
    public bool WriteCapReached { get; init; }

    /// <summary>
    /// #2750: the changed-row listing reached the page bound and covered the changes up to this instant only; the caller moves
    /// the watermark no further, so the rest is listed next run. Null: the listing was complete.
    /// </summary>
    public DateTime? CappedAt { get; init; }

    /// <summary>Up to 50 "table id: reason" lines for undetermined and failed rows.</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];

    /// <summary>Up to 200 changes (made or planned): table, id, from, to.</summary>
    public IReadOnlyList<(string Table, Guid Id, int? From, int To)> Changes { get; init; } = [];

    /// <summary>Rows to look at first next run (undetermined or failed). Never more than the carry cap (198 pass 2, F2).</summary>
    public IReadOnlyList<(string Table, Guid Id)> Carry { get; init; } = [];

    /// <summary>
    /// uac-r2 task 198 pass 2 (F2): undetermined, failed or concurrently changed rows NOT carried because the carry was full.
    /// The caller holds the watermark (as before), the sweep cursor stays before any of them it read, and
    /// <see cref="ResweepNeeded"/> covers the rest.
    /// </summary>
    public int CarryOverflow { get; init; }

    /// <summary>
    /// F2: a row this run neither handled nor carried was not from its sweep window (a carried row, a changed row, or one
    /// listed under a change). The caller starts the sweep again (at once when it is complete, else when it reaches its end),
    /// so the sweep finds it. Rows from the sweep window are covered by <see cref="SweepResumeAfter"/> instead.
    /// </summary>
    public bool ResweepNeeded { get; init; }

    /// <summary>The sweep window: rows it read, and the last row (null once it reached the end).</summary>
    public int SweepRows { get; init; }

    public (string Table, Guid Id)? SweepResumeAfter { get; init; }

    public bool SweepReachedEnd { get; init; }

    /// <summary>
    /// Tables of the four that lack the column in this environment (nothing is written to them), or (a document, task 189)
    /// lack the own-narrowing record column <see cref="AccessInheritance.Column"/>: their values are only raised to what
    /// their parents give, never lowered, and no record is written (fix round C, K2; <see cref="RaisedOnly"/>).
    /// </summary>
    public IReadOnlyList<string> TablesWithoutColumn { get; init; } = [];

    /// <summary>Task 189: writes that set a document's own-narrowing record (with its value, or alone). Report-only: 0.</summary>
    public int RecordsWritten { get; init; }

    /// <summary>Task 189: documents whose own narrowing holds their value above what their parents give (not widened).</summary>
    public int OwnKept { get; init; }

    /// <summary>
    /// Task 189: documents that changed between this run's read and its write (re-read just before the write). Nothing was
    /// written; they are carried and decided again.
    /// </summary>
    public int ChangedConcurrently { get; init; }

    /// <summary>
    /// Task 189 fix round C (K1+K2): documents whose own narrowing could not be known (an unreadable record, or no record
    /// column here) and whose value was below what their parents give: their value was raised to it, alone, and their
    /// record left as it is. Also counted in <see cref="Changed"/>. Report-only: 0 (they are in <see cref="WouldChange"/>).
    /// </summary>
    public int RaisedOnly { get; init; }

    /// <summary>
    /// uac-r2 task 198 fix round 1 (R3): communications whose own (parentless) or inherited (filed) value is Restricted, on which
    /// the Restricted filing bar ran this run. Report-only: 0.
    /// </summary>
    public int RestrictedBarRan { get; init; }

    /// <summary>R3: of <see cref="RestrictedBarRan"/>, those the bar did not finish (or faulted on): carried, tried next run.</summary>
    public int RestrictedBarIncomplete { get; init; }

    /// <summary>
    /// R3: Restricted communications past this run's bar budget (the write cap): not barred this run. A row written to
    /// Restricted this run, one carried, one listed as changed and one from the sweep are carried (within
    /// <see cref="SecureChildReconciliationJob.MaxCarriedRows"/>); the rest are <see cref="RestrictedBarLeft"/>.
    /// </summary>
    public int RestrictedBarCapped { get; init; }

    /// <summary>
    /// R3: capped rows NOT carried — listed only because something they are filed under changed, or the carry was full (198
    /// pass 2, F2: also rows the bar did not finish when the carry was full). They are barred when next listed: their own
    /// change, a parent's change, or the sweep (F2: the sweep cursor stays before a left sweep row, and any other left row
    /// starts the sweep again, <see cref="ResweepNeeded"/>).
    /// </summary>
    public int RestrictedBarLeft { get; init; }

    /// <summary>R3: the bar stopped at its budget this run (logged as a warning).</summary>
    public bool RestrictedBarCapReached => RestrictedBarCapped > 0;

    /// <summary>
    /// Owner round 122 fix round 2 (K2): documents whose save-time Restricted would have been released but was refused
    /// because <c>sprk_document</c>'s link columns are not field-secured (a definite "not secured" answer,
    /// <c>link_columns_not_secured</c>). They keep Restricted (fail closed), are NOT carried, and are reconsidered when they
    /// are next listed (the per-instance sweep, or their own change). Logged once per run as a warning, with the count only.
    /// </summary>
    public int ReleaseRefusedLinkColumnsNotSecured { get; init; }
}

/// <summary>
/// unified-access-control-r2 task 173 — keeps <c>sprk_accesspermission</c> on To Do, Event, Communication and Document
/// equal to the most restrictive of the values at the top of their filing and the own narrowing of every communication and
/// document on the way (<see cref="InheritedAccessPermission"/>), within one run of <see cref="SecureChildReconciliationJob"/>. A parentless row is never written (its own value stands).
/// </summary>
/// <remarks>
/// <para><b>What a run looks at.</b> (1) Every row modified since the window start in the tables that can sit on a filing
/// above one of the four (the roots, the four, and the intermediates between: analysis, invoice, agreement, budget, report
/// card, communication thread) — a re-file, a hand edit, a root whose value changed. (2) Their descendants, walked DOWN
/// level by level through the filing lookups (rows of any owner, at most <see cref="ParentLineageWalk.MaxDepth"/> levels):
/// a matter turned Restricted reaches every To Do, Event, Communication and Document filed under it, at any depth, and so does a
/// communication or document whose own level changed. (3) The
/// rows an earlier run could not decide. (4) A capped sweep window over every row of the four tables, while the job's
/// per-instance catch-up has not covered them (the backfill of rows created before this task, and drift a restart's
/// lost window would miss).</para>
/// <para><b>Each row</b> is decided by <see cref="InheritedAccessPermission.ResolveAsync"/> over ONE
/// <see cref="ParentLineageWalk"/> per run (its parents' reads shared), and written only when its stored value differs —
/// one column, nothing else (a document: its value and its record, below). A write changes <c>modifiedon</c>, so the next run
/// sees the row again and finds it correct. The walk's rows are the ones read when the run began, so a provisional narrowing this run
/// releases still counts for the rows below it: that write lists them again, and they follow in the next run.</para>
/// <para><b>Fail safe.</b> A listing that cannot complete decides nothing (<see cref="ChildAccessPermissionRun.Failure"/>).
/// An undecidable row is left as it is, logged as a warning and carried. On To Do, Event and Communication the value is
/// display only: no access decision reads it.</para>
/// <para><b>Documents (task 189, D7 T7a, #2126).</b> A document's value is NOT display only. Under D7, task 188's external
/// document narrowing (PR #2170) reads it: a Restricted value this reconciler writes on a document hides that document
/// from partners, and lowering one shows it to them again. So a wrong write here can narrow or widen partner access, and
/// documents fail closed (below). A document's value is max(own, inherited), decided by
/// <see cref="InheritedAccessPermission.DecideDocument"/> from its record (<see cref="AccessInheritance.Column"/>, read with
/// the row). Value and record are written in ONE update, and only when they are still what the decision read: they are
/// re-read just before the write, so a user's concurrent edit is never overwritten. It fails closed: an unknown stored
/// level writes nothing. When a document's own narrowing cannot be known (an unreadable record, or an environment whose
/// documents lack the record column) its value is only RAISED to what its parents give, never lowered, and its record is
/// left as it is (fix round C, K1+K2; <see cref="InheritedAccessPermission.DecideDocumentRaiseOnly"/>). #4311 (owner,
/// 2026-12-15): a communication is decided by the same path and the same decision (it records its own narrowing), keeping
/// its #3707 rule (filed under nothing: parentless) and the Restricted bar below. To Do and Event are reconciled exactly as
/// before.</para>
/// <para><b>The Restricted bar (uac-r2 task 198 Part D, fix round 1 R3).</b> On every communication a writing run examines
/// whose effective value is Restricted (#4311: max(own, inherited) through its filing, or its own when filed under nothing),
/// the shares of users flagged
/// external are removed through <see cref="RestrictedFilingShareBar"/>. A row it does not finish is carried; the sweep finds
/// it again after a restart. At most the write cap per run, in a fixed order (see <see cref="RunAsync"/>).</para>
/// </remarks>
internal sealed class ChildAccessPermissionReconciler
{
    private const int PageSize = SecureChildShareSynchronizer.PageSize;
    private const int MaxPages = SecureChildShareSynchronizer.MaxPages;
    private const int IdsPerQuery = SecureChildShareSynchronizer.DescendantConditionsPerQuery;
    private const string ModifiedOnColumn = "modifiedon";
    private const int MaxListed = 200;
    private const int MaxProblems = 50;

    // R3: the order the Restricted bar takes a run's rows in (lower first). See the bar phase in RunAsync.
    private const int BarOrderWritten = 0;
    private const int BarOrderCarried = 1;
    private const int BarOrderChanged = 2;
    private const int BarOrderSwept = 3;
    private const int BarOrderUnderAChange = 4;

    /// <summary>
    /// The tables a filing above one of the four can pass through: the four, every table one of them can be filed under,
    /// and so on up (the closure over <see cref="ParentLineage.ChildFiling"/>). Their changed rows seed the downward walk;
    /// a table outside it can never be above one of the four, so its rows are not listed.
    /// </summary>
    internal static readonly IReadOnlySet<string> AboveTheFour = Closure();

    private readonly IGenericEntityService _dataverse;
    private readonly CoreAncestorResolver.EntityColumnProbe _probe;
    private readonly ParentLineageWalk _walk;
    private readonly ILogger _logger;

    /// <summary>Task 189: the tables of <see cref="InheritedAccessPermission.RecordTables"/> whose record column exists here.</summary>
    private readonly HashSet<string> _recordTables = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Task 189 fix round C (K2): the tables of <see cref="InheritedAccessPermission.RecordTables"/> whose record column does
    /// NOT exist here. Their rows are decided raise-only (<see cref="InheritedAccessPermission.DecideDocumentRaiseOnly"/>),
    /// and the record column is never asked for.
    /// </summary>
    private readonly HashSet<string> _raiseOnlyTables = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Owner round 122 fix round 1 (K1): whether both document link columns are field-secured. A fault throws.</summary>
    private readonly Func<CancellationToken, Task<bool>> _linkColumnsSecured;

    /// <summary>uac-r2 task 198 Part D: the Restricted bar for a filed communication (see the constructor). <c>null</c>: not run.</summary>
    private readonly Func<Guid, CancellationToken, Task<bool>>? _restrictedCommunicationBar;

    /// <summary>uac-r2 task 198 pass 2 (F2): the most rows a run carries (the job's carry cap).</summary>
    private readonly int _maxCarriedRows;

    /// <summary>
    /// Round 122 fix round 1 (K1): this run's answer to <see cref="_linkColumnsSecured"/>, asked at most once per run and only
    /// when a release is due: null = not asked yet; otherwise the reason code that refuses a release, or "" when secured.
    /// </summary>
    private string? _linkColumnsRefusal;

    /// <param name="dataverse">Reads and writes (app-only).</param>
    /// <param name="probe">Which columns a table has.</param>
    /// <param name="logger">The job's logger.</param>
    /// <param name="linkColumnsSecured">Owner round 122 fix round 1 (K1): whether <c>sprk_document.sprk_relatedcommunication</c>
    /// and <c>sprk_document.sprk_parentdocument</c> are both field-secured (attribute metadata). A provisional own narrowing
    /// is released only when they are: otherwise a user who can write a document could set a link and release it, and a
    /// user who can write an <c>.eml</c> but not its children could release the children. A fault throws.</param>
    /// <param name="restrictedCommunicationBar">uac-r2 task 198 Part D, fix round 1 (R3): for EVERY communication this run
    /// examines whose value is Restricted — inherited through its filing (written now or already stored), or its own stored value
    /// when it is filed under nothing (#3707: Restricted or no known level) — removes the shares of users flagged external
    /// (<see cref="RestrictedFilingShareBar.RemoveBarredSharesAsync"/>); <c>true</c> when complete. A row it leaves incomplete is
    /// carried, so the next run tries again, and the sweep (which a restart starts again) finds it after a restart. Bounded per
    /// run by the write cap (see <see cref="RunAsync"/>). Never asked in a report-only run. <c>null</c>: not run.</param>
    /// <param name="maxCarriedRows">198 pass 2 (F2): the most rows a run carries. Default
    /// <see cref="SecureChildReconciliationJob.MaxCarriedRows"/>.</param>
    internal ChildAccessPermissionReconciler(
        IGenericEntityService dataverse, CoreAncestorResolver.EntityColumnProbe probe, ILogger logger,
        Func<CancellationToken, Task<bool>> linkColumnsSecured,
        Func<Guid, CancellationToken, Task<bool>>? restrictedCommunicationBar = null,
        int maxCarriedRows = SecureChildReconciliationJob.MaxCarriedRows)
    {
        _restrictedCommunicationBar = restrictedCommunicationBar;
        _maxCarriedRows = maxCarriedRows;
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _linkColumnsSecured = linkColumnsSecured ?? throw new ArgumentNullException(nameof(linkColumnsSecured));
        // The walk also reads each record's own-narrowing record (where the table has it): the own level of every record on the way
        // counts, and (round 122 fix round 1, F1) the release can tell a person's narrowing on the documents between a row and its link.
        _walk = ParentLineageWalk.ForAccessPermission(dataverse, probe);
    }

    /// <summary>
    /// Owner round 122 fix round 1 (K1): the two link columns a release relies on. Both must be field-secured.
    /// </summary>
    internal static readonly IReadOnlyList<string> ReleaseLinkColumns =
        [ExternalDocumentNarrowing.RelatedCommunicationAttribute, ExternalDocumentNarrowing.ParentDocumentAttribute];

    /// <param name="since">The window start (rows modified at or after it are listed).</param>
    /// <param name="carried">Rows an earlier run could not decide.</param>
    /// <param name="sweepAfter">Null: no sweep window this run. Otherwise the window starts after this row
    /// (<c>(null, Guid.Empty)</c>-like start: pass <see cref="SweepFromStart"/>).</param>
    /// <param name="sweepCap">Rows in the sweep window.</param>
    /// <param name="writes">False: decide and report only.</param>
    /// <param name="maxWrites">The most rows this run writes (verifier F3). Past it a differing row is counted
    /// <see cref="ChildAccessPermissionRun.Deferred"/> and left for the next run.</param>
    internal async Task<ChildAccessPermissionRun> RunAsync(
        DateTimeOffset since,
        IReadOnlyCollection<(string Table, Guid Id)> carried,
        (string Table, Guid Id)? sweepAfter,
        int sweepCap,
        bool writes,
        int maxWrites,
        CancellationToken ct)
    {
        var candidates = new Dictionary<(string Table, Guid Id), Entity>();
        var missingColumn = new List<string>();
        int rowsChanged;
        var sweepRows = 0;
        (string Table, Guid Id)? sweepResume = null;
        var sweepEnd = false;
        DateTime? cappedAt = null;
        IReadOnlyList<Entity> sweepWindow = []; // F2: in the order read, so the cursor can stay before a row it did not handle
        // R3: where each candidate came from, for the order the Restricted bar takes them in (see the bar phase below).
        var seedKeys = new HashSet<(string Table, Guid Id)>();
        var sweepKeys = new HashSet<(string Table, Guid Id)>();
        _recordTables.Clear();
        _raiseOnlyTables.Clear();
        _linkColumnsRefusal = null;
        try
        {
            foreach (var table in InheritedAccessPermission.Tables.OrderBy(t => t, StringComparer.Ordinal))
            {
                if (!(await _walk.ColumnsForAsync(table, ct).ConfigureAwait(false)).Contains(InheritedAccessPermission.Column))
                {
                    missingColumn.Add(table);
                }
                else if (InheritedAccessPermission.RecordsOwnNarrowing(table))
                {
                    // Task 189: without its record column, a document's own narrowing cannot be read, so its value is only
                    // raised to what its parents give, never lowered, and no record is written (fix round C, K2), until
                    // scripts/Set-DocumentAccessPermissionSchema.ps1 -Apply adds it.
                    if ((await _probe(table, ct).ConfigureAwait(false)).Contains(AccessInheritance.Column))
                    {
                        _recordTables.Add(table);
                    }
                    else
                    {
                        missingColumn.Add(table);
                        _raiseOnlyTables.Add(table);
                        _logger.LogWarning(
                            "[CHILD-ACCESS-PERMISSION] {Table} has no {Column} (the own-narrowing record) in this environment; " +
                            "its values are only raised to what their parents give, never lowered, and no record is written.",
                            table, AccessInheritance.Column);
                    }
                }
            }

            // (1) The rows changed since the window start. #2750: past the page bound a table's listing is capped, oldest
            // change first (the job's one capped listing); the job moves the watermark no further than the earliest cap.
            var seeds = new List<Entity>();
            foreach (var table in AboveTheFour.OrderBy(t => t, StringComparer.Ordinal))
            {
                var query = new QueryExpression(table)
                {
                    ColumnSet = await ColumnSetAsync(table, ct).ConfigureAwait(false),
                    NoLock = true,
                };
                var (rows, tableCappedAt) = await SecureChildReconciliationJob.ReadChangedSinceAsync(_dataverse, query, since, ct)
                    .ConfigureAwait(false);
                seeds.AddRange(rows);
                cappedAt = SecureChildReconciliationJob.Earliest(cappedAt, tableCappedAt);
            }

            rowsChanged = seeds.Count;
            foreach (var row in seeds)
            {
                Take(row, candidates);
                seedKeys.Add(Key(row.LogicalName, row.Id));
            }

            // (2) Everything filed under them, at any depth.
            await DescendAsync(seeds, candidates, ct).ConfigureAwait(false);

            // (3) What earlier runs could not decide, read again by id.
            foreach (var group in carried.Where(r => !candidates.ContainsKey(Key(r.Table, r.Id)))
                         .GroupBy(r => r.Table, StringComparer.OrdinalIgnoreCase))
            {
                if (!InheritedAccessPermission.AppliesTo(group.Key))
                    continue;
                foreach (var chunk in group.Select(r => r.Id).Distinct().Chunk(IdsPerQuery))
                {
                    var query = new QueryExpression(group.Key.ToLowerInvariant())
                    {
                        ColumnSet = await ColumnSetAsync(group.Key, ct).ConfigureAwait(false),
                        NoLock = true,
                    };
                    query.Criteria.AddCondition(group.Key.ToLowerInvariant() + "id", ConditionOperator.In, chunk.Cast<object>().ToArray());
                    foreach (var row in (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities)
                        Take(row, candidates);
                }
            }

            // (4) The sweep window.
            if (sweepAfter is { } after && sweepCap > 0)
            {
                var window = await SweepWindowAsync(after, sweepCap, ct).ConfigureAwait(false);
                sweepWindow = window.Rows;
                sweepRows = window.Rows.Count;
                foreach (var row in window.Rows)
                {
                    Take(row, candidates);
                    sweepKeys.Add(Key(row.LogicalName, row.Id));
                }
                sweepEnd = window.ReachedEnd;
                sweepResume = window.ReachedEnd || window.Rows.Count == 0
                    ? null
                    : (window.Rows[^1].LogicalName, window.Rows[^1].Id);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "[CHILD-ACCESS-PERMISSION] The changed records since {Since:o} (or the records filed under them) " +
                "could not be listed; nothing was decided, and the window is looked at again next run.", since);
            return new ChildAccessPermissionRun
            {
                Failure = "the changed records (or the records filed under them) could not be listed",
                Carry = carried.ToList(),
                TablesWithoutColumn = missingColumn,
            };
        }

        // Decide each row of the four tables.
        int examined = 0, correct = 0, changed = 0, would = 0, parentless = 0, undetermined = 0, failed = 0, deferred = 0;
        int recordsWritten = 0, ownKept = 0, changedConcurrently = 0, raisedOnly = 0, refusedNotSecured = 0;
        var attempted = 0;
        var problems = new List<string>();
        var changes = new List<(string, Guid, int?, int)>();
        var carry = new List<(string, Guid)>();
        // 198 pass 2 (F2): every path into the carry goes through Carry, which keeps it within the cap. A row that does not
        // fit is LOST from the carry: counted (CarryOverflow, or RestrictedBarLeft for the bar), and covered after the phases
        // (the sweep cursor stays before it, or the sweep starts again).
        var inCarry = new HashSet<(string Table, Guid Id)>();
        var lost = new HashSet<(string Table, Guid Id)>();
        var carryOverflow = 0;
        var carriedSet = carried.Select(c => (c.Table.ToLowerInvariant(), c.Id)).ToHashSet();
        // R3: the communications whose value is Restricted (own or inherited), with the order the bar takes them in.
        var barDue = new List<((string Table, Guid Id) Key, int Order)>();
        foreach (var ((table, id), row) in candidates.OrderBy(c => c.Key.Table, StringComparer.Ordinal).ThenBy(c => c.Key.Id))
        {
            ct.ThrowIfCancellationRequested();
            if (missingColumn.Contains(table, StringComparer.OrdinalIgnoreCase) && !_raiseOnlyTables.Contains(table))
                continue;
            examined++;

            if (_recordTables.Contains(table) || _raiseOnlyTables.Contains(table))
            {
                await DecideDocumentAsync(table, id, row).ConfigureAwait(false); // task 189
                continue;
            }

            var parents = await _walk.ParentsOfAsync(row, ct).ConfigureAwait(false);

            // #3707: a message whose only parent is a thread with no regarding (the per-user master thread, or an unanchored
            // Direct thread) is filed under nothing (DirectMessageParticipantShares.IsUnfiledForAccessPermissionAsync), so its own
            // value stands (round 81) and is never written over with the thread's blank. A read that faults decides nothing:
            // undetermined, carried.
            var unfiled = string.Equals(table, RestrictedFilingShareBar.CommunicationTable, StringComparison.OrdinalIgnoreCase)
                ? await DirectMessageParticipantShares.IsUnfiledForAccessPermissionAsync(_dataverse, id, parents, _logger, ct).ConfigureAwait(false)
                : false;
            if (unfiled is null)
            {
                undetermined++;
                CarryDecided(table, id);
                if (problems.Count < MaxProblems)
                    problems.Add($"{table} {id:D}: whether it is filed under nothing could not be read");
                _logger.LogWarning("[CHILD-ACCESS-PERMISSION] {Table} {Id}: whether it is filed under nothing could not be read; " +
                    "its stored value is left as it is.", table, id);
                continue;
            }

            if (parents.Count == 0 || unfiled == true)
            {
                parentless++; // round 81: its own value is the user's — never written, even after an un-file
                // R3 (finding 9): a communication filed under nothing whose OWN value is Restricted is barred like a filed one.
                // #3707: so is one whose own value is no known level (it ranks as Restricted, as the grant bar reads it).
                var own = row.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value;
                if (InheritedAccessPermission.RanksAsRestricted(own))
                    DueForBar(table, id, written: false);
                if (string.Equals(table, RestrictedFilingShareBar.CommunicationTable, StringComparison.OrdinalIgnoreCase)
                    && InheritedAccessPermission.MostRestrictive([own]) is null)
                {
                    // An own value that is no known level is never read as "not Restricted": the bar runs on it (above), and it
                    // is still counted and reported as undetermined, never settled as clear (the stored value is not settled).
                    undetermined++;
                    if (problems.Count < MaxProblems)
                        problems.Add($"{table} {id:D}: its own Access Permission is not a known level ({own})");
                    _logger.LogWarning(
                        "[CHILD-ACCESS-PERMISSION] {Table} {Id}: filed under nothing, and its own Access Permission is not a known " +
                        "level ({Value}); it is reported, not settled, and the Restricted bar runs on it.", table, id, own);
                }
                continue;
            }

            var answer = await InheritedAccessPermission.ResolveAsync(_walk, parents, ct, (table, id)).ConfigureAwait(false);
            if (answer.Status != ParentTopsStatus.Found || answer.Value is not { } inherited)
            {
                undetermined++;
                CarryDecided(table, id);
                if (problems.Count < MaxProblems)
                    problems.Add($"{table} {id:D}: {answer.Reason}");
                _logger.LogWarning(
                    "[CHILD-ACCESS-PERMISSION] {Table} {Id}: its inherited Access Permission cannot be decided ({Reason}); " +
                    "its stored value is left as it is.", table, id, answer.Reason);
                // #3705: every record that counts was read and one ranks as Restricted (an unknown value included): nothing is written, the
                // row stays undetermined, and the bar runs on it. A read fault or a missing top bars nothing.
                if (answer.AnyTopRanksAsRestricted)
                    DueForBar(table, id, written: false);
                continue;
            }

            var stored = row.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value;
            var inheritsRestricted = inherited == InheritedAccessPermission.Restricted;
            if (stored == inherited)
            {
                correct++;
                // R3 (findings 3 and 4): EVERY communication already Restricted is barred, not only a carried one — a re-file
                // whose own bar did not finish, one created under an already-Restricted record, and (after a restart, which
                // empties the carry) the sweep's rows.
                if (inheritsRestricted)
                    DueForBar(table, id, written: false);
                continue;
            }

            if (writes && attempted >= maxWrites)
            {
                deferred++; // F3: the window is kept, so the next run lists this row again and writes it
                if (inheritsRestricted)
                    DueForBar(table, id, written: false); // R3: its value is Restricted by inheritance, written or not
                continue;
            }

            if (changes.Count < MaxListed)
                changes.Add((table, id, stored, inherited));

            if (!writes)
            {
                would++;
                _logger.LogInformation(
                    "[CHILD-ACCESS-PERMISSION] plan: {Table} {Id} {From} -> {To} (inherited from {Tops}).",
                    table, id, stored?.ToString() ?? "null", inherited, InheritedAccessPermission.Describe(answer));
                continue;
            }

            attempted++;
            try
            {
                await _dataverse.UpdateAsync(table, id,
                    new Dictionary<string, object> { [InheritedAccessPermission.Column] = new OptionSetValue(inherited) }, ct)
                    .ConfigureAwait(false);
                changed++;
                _logger.LogInformation(
                    "[CHILD-ACCESS-PERMISSION] set: {Table} {Id} {From} -> {To} (inherited from {Tops}).",
                    table, id, stored?.ToString() ?? "null", inherited, InheritedAccessPermission.Describe(answer));
                // Task 198 Part D: a communication whose filing BECAME Restricted loses its external-flagged shares (R3: first
                // in this run's bar phase, below).
                if (inheritsRestricted)
                    DueForBar(table, id, written: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                failed++;
                CarryDecided(table, id);
                if (problems.Count < MaxProblems)
                    problems.Add($"{table} {id:D}: the write failed ({ex.GetType().Name})");
                _logger.LogError(ex, "[CHILD-ACCESS-PERMISSION] {Table} {Id}: writing its inherited Access Permission {To} failed; " +
                    "it is tried again next run.", table, id, inherited);
                if (inheritsRestricted)
                    DueForBar(table, id, written: false); // R3: Restricted by inheritance, whether or not the copy was written
            }
        }

        // ── uac-r2 task 198 Part D, fix round 1 (R3): the Restricted bar, on every communication whose value is Restricted ──
        // Coordinator ruling 1: the bar (RestrictedFilingShareBar.RemoveBarredSharesAsync) runs on every communication this run
        // examined whose value is Restricted — inherited through its filing (InheritedAccessPermission, the rule the bar itself
        // uses), or its own value when it is filed under nothing (#3707: Restricted or no known level) — not only on a value
        // change or a carried id. #4311: a filed message's effective value is max(own, inherited), decided from its record by
        // InheritedAccessPermission.DecideDocument (a stale stored value left by a re-file is not own). A row the bar does
        // not finish is carried, and the sweep (which every new job instance starts again) finds it after a restart, so the
        // sweep is the durable backstop. Only in a run that writes.
        //
        // Bounds: at most maxWrites bars per run (the job's per-run budget, counted apart from the writes). The order is: rows
        // written to Restricted this run (never more than maxWrites, so never capped), then carried rows, then rows listed as
        // changed, then sweep rows, then rows listed only because something above them changed. Past the budget the run logs a
        // warning, and the capped rows of the first four kinds are carried (within the job's carry cap); the last kind, and any
        // past the carry cap, are left for their next listing (counted, never silently). 198 pass 2 (F2): the carry cap holds
        // for every kind, carried rows included, and for a row the bar did not finish; a left row is covered after this phase
        // (the sweep cursor stays before it, or the sweep starts again), never by holding the watermark.
        int barRan = 0, barIncomplete = 0, barCapped = 0, barLeft = 0, barCappedCarried = 0;
        if (writes && _restrictedCommunicationBar is not null && barDue.Count > 0)
        {
            foreach (var ((table, id), order) in barDue.OrderBy(d => d.Order)) // a stable sort: the decide order within a kind
            {
                ct.ThrowIfCancellationRequested();
                if (barRan >= maxWrites)
                {
                    barCapped++;
                    if (inCarry.Contains((table, id)) || (order <= BarOrderSwept && Carry(table, id)))
                        barCappedCarried++;
                    else if (lost.Add((table, id)))
                        barLeft++;

                    continue;
                }

                barRan++;
                bool complete;
                try
                {
                    complete = await _restrictedCommunicationBar(id, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    _logger.LogError(ex, "[CHILD-ACCESS-PERMISSION] {Table} {Id}: the Restricted filing bar faulted; tried again next run.",
                        table, id);
                    complete = false;
                }

                if (complete)
                    continue;
                barIncomplete++;
                if (!Carry(table, id) && lost.Add((table, id)))
                    barLeft++; // F2: the carry is full
                if (problems.Count < MaxProblems)
                    problems.Add($"{table} {id:D}: the shares of users flagged external were not all removed yet");
            }

            if (barCapped > 0)
            {
                if (problems.Count < MaxProblems)
                    problems.Add($"the Restricted filing bar reached its cap of {maxWrites}: {barCapped} communication(s) not barred this run");
                _logger.LogWarning(
                    "[CHILD-ACCESS-PERMISSION] The Restricted filing bar reached its cap of {Cap} this run: {Capped} Restricted " +
                    "communication(s) were not barred ({Carried} carried to the next run, {Left} left for their next listing or the " +
                    "sweep).", maxWrites, barCapped, barCappedCarried, barLeft);
            }
        }

        // F2: a row neither handled nor carried is never passed by the sweep cursor: it stays before the first such row of
        // this run's window (in the order read). Any other such row starts the sweep again (the caller's ResweepNeeded).
        var resweep = false;
        if (lost.Count > 0)
        {
            for (var i = 0; i < sweepWindow.Count; i++)
            {
                if (!lost.Contains(Key(sweepWindow[i].LogicalName, sweepWindow[i].Id)))
                    continue;
                sweepEnd = false;
                sweepResume = i == 0 ? sweepAfter : (sweepWindow[i - 1].LogicalName, sweepWindow[i - 1].Id);
                break;
            }

            resweep = lost.Any(key => !sweepKeys.Contains(key));
            _logger.LogWarning(
                "[CHILD-ACCESS-PERMISSION] The carry is full ({Cap} rows): {Lost} row(s) were neither handled nor carried this " +
                "run ({Overflow} undecided or failed, {Left} Restricted bar); the sweep stays before them or starts again.",
                _maxCarriedRows, lost.Count, carryOverflow, barLeft);
        }

        // F2: the decide phase's rows go through here (the bar phase calls Carry itself, and counts its own).
        void CarryDecided(string table, Guid id)
        {
            if (!Carry(table, id) && lost.Add(Key(table, id)))
                carryOverflow++;
        }

        // F2: carries a row within the cap; false when the carry is full (the row is not carried).
        bool Carry(string table, Guid id)
        {
            var key = Key(table, id);
            if (inCarry.Contains(key))
                return true;
            if (carry.Count >= _maxCarriedRows)
                return false;
            carry.Add(key);
            inCarry.Add(key);
            return true;
        }

        void DueForBar(string table, Guid id, bool written)
        {
            if (!string.Equals(table, RestrictedFilingShareBar.CommunicationTable, StringComparison.OrdinalIgnoreCase))
                return;
            var key = Key(table, id);
            var order = written ? BarOrderWritten
                : carriedSet.Contains(key) ? BarOrderCarried
                : seedKeys.Contains(key) ? BarOrderChanged
                : sweepKeys.Contains(key) ? BarOrderSwept
                : BarOrderUnderAChange;
            barDue.Add((key, order));
        }

        // Task 189 (D7 T7a, #2126): one document, or (#4311) one communication. Its value is max(own, inherited), never lowered below its own narrowing.
        // Value and record are written in ONE update, only when both are still as read. When its own narrowing cannot be
        // known (an unreadable record, or no record column here) its value is only raised to the floor (fix round C).
        async Task DecideDocumentAsync(string table, Guid id, Entity row)
        {
            var raiseOnly = _raiseOnlyTables.Contains(table);
            var stored = row.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value;
            var recordText = raiseOnly ? null : row.GetAttributeValue<string>(AccessInheritance.Column);
            var parents = await _walk.ParentsOfAsync(row, ct).ConfigureAwait(false);

            // #4311: a communication is decided here too (it records its own narrowing), and keeps its two rules. (1) #3707: a
            // message whose only parent is a thread with no regarding is filed under nothing, so it is decided as parentless
            // (its own value stands, never written). A read that faults decides nothing: undetermined, carried. (2) The
            // Restricted bar runs on it when its EFFECTIVE value is Restricted: max(own, inherited) as decided below, its own
            // value when filed under nothing (uac-r2 ruling 1; the bar only removes shares).
            var isCommunication = string.Equals(table, RestrictedFilingShareBar.CommunicationTable, StringComparison.OrdinalIgnoreCase);
            if (isCommunication && parents.Count > 0)
            {
                var unfiled = await DirectMessageParticipantShares.IsUnfiledForAccessPermissionAsync(_dataverse, id, parents, _logger, ct)
                    .ConfigureAwait(false);
                if (unfiled is null)
                {
                    undetermined++;
                    CarryDecided(table, id);
                    if (problems.Count < MaxProblems)
                        problems.Add($"{table} {id:D}: whether it is filed under nothing could not be read");
                    _logger.LogWarning("[CHILD-ACCESS-PERMISSION] {Table} {Id}: whether it is filed under nothing could not be read; " +
                        "its stored value is left as it is.", table, id);
                    return;
                }

                if (unfiled == true)
                    parents = [];
            }

            // Owner round 122: a provisional own narrowing (the save-time Restricted of an email that could not be identified)
            // is released once the communication walk finds a link. The walk is made only for such a row, before the floor
            // (the floor's walk then reuses its reads); the rule is AccessInheritance.OwnPermissionOf's. Fix round 1 (B): a
            // walk that cannot decide is carried, never read as "not linked".
            var (link, linkReason) = !raiseOnly && parents.Count > 0
                && AccessInheritance.Parse(recordText).Value is { OwnProvisional: true }
                ? await CommunicationLinkAsync(table, id, row, ct).ConfigureAwait(false)
                : (CommunicationLinkState.NotLinked, null);
            var communicationLinked = link == CommunicationLinkState.Linked;

            InheritedAccessPermission.Answer? answer = null;
            if (parents.Count > 0)
            {
                answer = await InheritedAccessPermission.ResolveAsync(_walk, parents, ct, (table, id)).ConfigureAwait(false);
                if (answer.Status != ParentTopsStatus.Found || answer.Value is null)
                {
                    undetermined++;
                    CarryDecided(table, id);
                    if (problems.Count < MaxProblems)
                        problems.Add($"{table} {id:D}: {answer.Reason}");
                    _logger.LogWarning(
                        "[CHILD-ACCESS-PERMISSION] {Table} {Id}: its inherited Access Permission cannot be decided ({Reason}); " +
                        "its stored value is left as it is.", table, id, answer.Reason);
                    // #3705: every record that counts was read and one ranks as Restricted: the bar runs on it (fail closed; it only removes).
                    // #4311: so it does when its recorded own narrowing is Restricted (its effective value is at least that).
                    if (isCommunication && (answer.AnyTopRanksAsRestricted
                        || InheritedAccessPermission.RanksAsRestricted(AccessInheritance.Parse(recordText).Value?.OwnPermission)))
                        DueForBar(table, id, written: false);
                    return;
                }
            }

            var decision = raiseOnly
                ? InheritedAccessPermission.DecideDocumentRaiseOnly(stored, parents, answer?.Value, undecided: null)
                : InheritedAccessPermission.DecideDocument(stored, recordText, parents, answer?.Value, communicationLinked);
            // #4311: the communication's effective value is the decision's target. When the decision is not determined, fail
            // closed: a stored value that ranks as Restricted (an unknown level included), or a Restricted floor, bars.
            var barred = isCommunication && (decision.Undetermined is null
                ? decision.Target == InheritedAccessPermission.Restricted
                : InheritedAccessPermission.RanksAsRestricted(stored)
                  || answer?.Value == InheritedAccessPermission.Restricted
                  || (decision.WriteValue && decision.Target == InheritedAccessPermission.Restricted));
            // A row whose value is written to Restricted in this run is queued after its write (first in the bar's order).
            var barAfterWrite = barred && writes && decision.WriteValue && decision.Target == InheritedAccessPermission.Restricted;
            if (barred && !barAfterWrite)
                DueForBar(table, id, written: false);

            // round 81: its value is the user's, never written; a narrowing is RECORDED as its own. #4311: counted whatever the
            // decision (a parentless row whose own value is no known level is parentless and undetermined, as before).
            if (parents.Count == 0)
                parentless++;

            if (decision.Undetermined is { } why)
            {
                undetermined++;
                CarryDecided(table, id);
                if (problems.Count < MaxProblems)
                    problems.Add($"{table} {id:D}: {why}");
                if (!decision.WriteValue)
                {
                    _logger.LogWarning(
                        "[CHILD-ACCESS-PERMISSION] {Table} {Id}: {Reason}; nothing is written to it (fail closed).", table, id, why);
                    return;
                }

                _logger.LogWarning(
                    "[CHILD-ACCESS-PERMISSION] {Table} {Id}: {Reason}; its record is left as it is, and its value is only " +
                    "raised to what its parents give.", table, id, why);
            }
            else if (link == CommunicationLinkState.Undecidable)
            {
                // Fix round 1 (B): whether it may be released could not be decided. It was decided as not linked (fail closed:
                // it stays Restricted), and it is carried, so the next run decides it again.
                undetermined++;
                CarryDecided(table, id);
                if (problems.Count < MaxProblems)
                    problems.Add($"{table} {id:D}: its save-time Restricted could not be released ({linkReason})");
            }

            // Fix round 2 (K2): the link columns are definitely not field-secured. A refusal, not an undecidable row: it stays
            // Restricted (decided as not linked, above) and is NOT carried, so a deployment without the field security never
            // fills the carried set and holds the window. Counted apart; reconsidered when it is next listed.
            if (link == CommunicationLinkState.NotSecured)
                refusedNotSecured++;

            if (decision.OwnKept)
                ownKept++;
            if (!decision.WriteValue && decision.Record is null)
            {
                if (parents.Count > 0 && link is not (CommunicationLinkState.Undecidable or CommunicationLinkState.NotSecured))
                    correct++;
                return;
            }

            if (writes && attempted >= maxWrites)
            {
                deferred++; // F3: the window is kept, so the next run lists this row again and writes it
                if (barAfterWrite)
                    DueForBar(table, id, written: false);
                return;
            }

            if (decision.WriteValue && changes.Count < MaxListed)
                changes.Add((table, id, stored, decision.Target));

            var from = stored?.ToString() ?? "null";
            var inheritedText = answer?.Value?.ToString() ?? "none";
            var tops = answer is null ? "no parent" : InheritedAccessPermission.Describe(answer);
            var own = decision.RaiseOnly ? "unknown" : decision.Own?.ToString() ?? "none";
            var recordAction = decision.Record is null ? "kept" : "written";
            if (!writes)
            {
                if (decision.WriteValue)
                    would++; // a record-only plan is logged, not counted: report-only writes nothing
                _logger.LogInformation(
                    "[CHILD-ACCESS-PERMISSION] plan: {Table} {Id} {From} -> {To} (inherited {Inherited} from {Tops}; own {Own}; " +
                    "record {Record}).", table, id, from, decision.Target, inheritedText, tops, own, recordAction);
                return;
            }

            attempted++;
            try
            {
                if (!await StillAsReadAsync(table, id, stored, recordText, withRecord: !raiseOnly, ct).ConfigureAwait(false))
                {
                    changedConcurrently++;
                    CarryDecided(table, id);
                    if (barAfterWrite)
                        DueForBar(table, id, written: false);
                    _logger.LogInformation(
                        "[CHILD-ACCESS-PERMISSION] {Table} {Id}: it changed while it was being decided; nothing was written, " +
                        "and it is decided again next run.", table, id);
                    return;
                }

                var fields = new Dictionary<string, object>();
                if (decision.WriteValue)
                    fields[InheritedAccessPermission.Column] = new OptionSetValue(decision.Target);
                if (decision.Record is { } record)
                    fields[AccessInheritance.Column] = record.Serialize();
                await _dataverse.UpdateAsync(table, id, fields, ct).ConfigureAwait(false);
                if (decision.WriteValue)
                    changed++;
                if (decision.Record is not null)
                    recordsWritten++;
                if (decision.RaiseOnly)
                    raisedOnly++;
                if (barAfterWrite)
                    DueForBar(table, id, written: true);
                if (communicationLinked && decision.Own is null)
                {
                    _logger.LogInformation(
                        "[CHILD-ACCESS-PERMISSION] {Table} {Id}: its save-time Restricted (its email could not be identified) " +
                        "was released: it is linked to a communication, so it follows it (owner round 122).", table, id);
                }
                _logger.LogInformation(
                    "[CHILD-ACCESS-PERMISSION] set: {Table} {Id} {From} -> {To} (inherited {Inherited} from {Tops}; own {Own}; " +
                    "record {Record}).", table, id, from, decision.Target, inheritedText, tops, own, recordAction);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                failed++;
                CarryDecided(table, id);
                if (problems.Count < MaxProblems)
                    problems.Add($"{table} {id:D}: the write failed ({ex.GetType().Name})");
                _logger.LogError(ex, "[CHILD-ACCESS-PERMISSION] {Table} {Id}: writing its Access Permission {To} (own {Own}) " +
                    "failed; it is tried again next run.", table, id, decision.Target, own);
                if (barAfterWrite)
                    DueForBar(table, id, written: false);
            }
        }

        if (refusedNotSecured > 0)
        {
            // Fix round 2 (K2): once per run, the count only.
            _logger.LogWarning(
                "[CHILD-ACCESS-PERMISSION] {Count} save-time Restricted document(s) linked to a communication were not released " +
                "(link_columns_not_secured): {Columns} on sprk_document are not field-secured " +
                "(scripts/Set-DocumentNarrowingFieldSecurity.ps1). They stay Restricted and are reconsidered when next listed.",
                refusedNotSecured, string.Join(", ", ReleaseLinkColumns));
        }

        return new ChildAccessPermissionRun
        {
            RowsChanged = rowsChanged,
            Examined = examined,
            AlreadyCorrect = correct,
            Changed = changed,
            WouldChange = would,
            Parentless = parentless,
            Undetermined = undetermined,
            Failed = failed,
            Deferred = deferred,
            WriteCapReached = deferred > 0,
            CappedAt = cappedAt,
            Problems = problems,
            Changes = changes,
            Carry = carry,
            CarryOverflow = carryOverflow,
            ResweepNeeded = resweep,
            SweepRows = sweepRows,
            SweepResumeAfter = sweepResume,
            SweepReachedEnd = sweepEnd,
            TablesWithoutColumn = missingColumn,
            RecordsWritten = recordsWritten,
            OwnKept = ownKept,
            ChangedConcurrently = changedConcurrently,
            RaisedOnly = raisedOnly,
            ReleaseRefusedLinkColumnsNotSecured = refusedNotSecured,
            RestrictedBarRan = barRan,
            RestrictedBarIncomplete = barIncomplete,
            RestrictedBarCapped = barCapped,
            RestrictedBarLeft = barLeft,
        };
    }

    /// <summary>Owner round 122 fix round 1 (B): what the release walk decided for one provisional document.</summary>
    private enum CommunicationLinkState
    {
        /// <summary>No release: no link within the bound, or a person's own narrowing on the way to it. Not carried.</summary>
        NotLinked,

        /// <summary>Linked, every document on the way to the link holds no narrowing of a person's, and the link columns
        /// are field-secured: the provisional narrowing is released.</summary>
        Linked,

        /// <summary>It cannot be decided now (a read fault, an unreadable step or record, a parent that does not come back,
        /// or the link columns' field security could not be read): no release, and the row is carried and counted
        /// undetermined.</summary>
        Undecidable,

        /// <summary>Fix round 2 (K2): it would be released, but the link columns are definitely not field-secured. A refusal:
        /// no release (it stays Restricted), not carried, counted in
        /// <see cref="ChildAccessPermissionRun.ReleaseRefusedLinkColumnsNotSecured"/>.</summary>
        NotSecured,
    }

    /// <summary>
    /// Owner round 122: whether the provisional document <paramref name="row"/> may be released, by THE communication walk of
    /// the external document narrowing (<see cref="ExternalDocumentNarrowing.FindCommunicationLinksAsync"/>): its own
    /// <c>sprk_relatedcommunication</c>, or the first one up its <c>sprk_parentdocument</c> chain within 3 hops, read through
    /// this run's walk.
    /// </summary>
    /// <remarks>
    /// <para><b>Fix round 1 (F1).</b> Linked only when EVERY document the walk passed through, from the row itself up to and
    /// including the one that carries the link, holds no own narrowing of a person's: its own value is none, or it is a
    /// provisional one still untouched (<see cref="AccessInheritance.OwnPermissionOf(int, int?, AccessInheritance?, int, bool, out bool)"/>,
    /// read against the lowest floor, Standard, so a stored value counts as own whenever it could be). Otherwise a child would
    /// be released wider than the <c>.eml</c> a person narrowed above it.</para>
    /// <para><b>Fix round 1 (B).</b> Three answers, never a silent "not linked": a read fault, an unreadable link or parent
    /// link, a parent that does not come back, an unreadable record or stored value on the way, and field security whose
    /// metadata could not be read are <see cref="CommunicationLinkState.Undecidable"/> (carried). No link within the bound
    /// (none at all, a cycle, a fourth hop) and a person's narrowing on the way are <see cref="CommunicationLinkState.NotLinked"/>.</para>
    /// <para><b>Fix round 1 (K1).</b> A release also needs both link columns field-secured (asked once per run, only when a
    /// release is due). Fix round 2 (K2): a definite "not secured" is <see cref="CommunicationLinkState.NotSecured"/>, a
    /// refusal that is not carried.</para>
    /// <para>Each refusal is logged with its reason code (ids and codes only), except <see cref="CommunicationLinkState.NotSecured"/>:
    /// that one is counted and logged once per run.</para>
    /// </remarks>
    private async Task<(CommunicationLinkState State, string? Reason)> CommunicationLinkAsync(
        string table, Guid id, Entity row, CancellationToken ct)
    {
        DocumentCommunicationLink link;
        Dictionary<Guid, Entity> onTheWay;
        try
        {
            var subject = ExternalDocumentNarrowing.FromEntity(row);
            var found = await ExternalDocumentNarrowing.FindCommunicationLinksAsync(
                [subject],
                async (ids, c) => (await _walk.RowsAsync(table, ids, c).ConfigureAwait(false))
                    .Select(ExternalDocumentNarrowing.FromEntity).ToList(),
                ct).ConfigureAwait(false);
            if (!found.TryGetValue(subject, out link))
                return Refused(CommunicationLinkState.Undecidable, "link_walk_no_answer");

            if (link.Unknowable is { } why)
            {
                // A cycle or a fourth hop is no link within the bound (the row is listed again when its chain changes); every
                // other unknowable step may read differently next run.
                return Refused(
                    why is DocumentNarrowingReason.Cycle or DocumentNarrowingReason.ChainTooLong
                        ? CommunicationLinkState.NotLinked
                        : CommunicationLinkState.Undecidable,
                    DocumentNarrowingResult.CodeOf(why));
            }

            if (!link.IsLinked)
                return (CommunicationLinkState.NotLinked, null); // no link anywhere on the chain

            // The documents above it on the way to the link, as this run's walk read them (no further read).
            onTheWay = (await _walk.RowsAsync(table, link.Path.Skip(1).Select(n => n.DocumentId).ToList(), ct)
                    .ConfigureAwait(false))
                .ToDictionary(e => e.Id);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "[CHILD-ACCESS-PERMISSION] {Table} {Id}: its communication link could not be read (link_read_failed); its " +
                "save-time Restricted stays, and it is decided again next run.", table, id);
            return (CommunicationLinkState.Undecidable, "link_read_failed");
        }

        // F1: every document from the row itself up to and including the one that carries the link.
        foreach (var node in link.Path)
        {
            var document = node.DocumentId == id ? row : onTheWay.GetValueOrDefault(node.DocumentId);
            if (document is null)
                return Refused(CommunicationLinkState.Undecidable, "chain_row_not_read");

            var storedValue = document.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value;
            var storedRank = SecureRootInheritance.RankOf(storedValue);
            var (record, unreadable) = AccessInheritance.Parse(document.GetAttributeValue<string>(AccessInheritance.Column));
            if (storedRank < 0 || unreadable)
                return Refused(CommunicationLinkState.Undecidable, "chain_record_unreadable");

            var own = AccessInheritance.OwnPermissionOf(
                storedRank, storedValue, record, SecureRootInheritance.RankOf(InheritedAccessPermission.Standard),
                communicationLinked: false, out var stillProvisional);
            if (own is not null && !stillProvisional)
                return Refused(CommunicationLinkState.NotLinked, "chain_own_narrowing");
        }

        // K1: the release relies on both link columns being field-secured. Fix round 2 (K2): "not secured" is a definite
        // answer, so a refusal (not carried; counted and logged once per run by the caller); only a failed read is undecidable.
        if (await LinkColumnsRefusalAsync(ct).ConfigureAwait(false) is { Length: > 0 } refusal)
        {
            return refusal == LinkColumnsNotSecured
                ? (CommunicationLinkState.NotSecured, refusal)
                : Refused(CommunicationLinkState.Undecidable, refusal);
        }

        return (CommunicationLinkState.Linked, null);

        (CommunicationLinkState, string?) Refused(CommunicationLinkState state, string reason)
        {
            _logger.LogWarning(
                "[CHILD-ACCESS-PERMISSION] {Table} {Id}: its save-time Restricted is not released ({Reason}); it stays " +
                "Restricted{Again}.", table, id, reason,
                state == CommunicationLinkState.Undecidable ? ", and it is decided again next run" : string.Empty);
            return (state, reason);
        }
    }

    /// <summary>Fix round 2 (K2): the refusal code for a definite "not secured" answer (a refusal, not carried).</summary>
    private const string LinkColumnsNotSecured = "link_columns_not_secured";

    /// <summary>
    /// Round 122 fix round 1 (K1): why a release is refused for field security this run (<c>link_columns_not_secured</c>,
    /// <c>link_columns_security_unreadable</c>), or "" when both link columns are secured. Asked once per run.
    /// </summary>
    private async Task<string> LinkColumnsRefusalAsync(CancellationToken ct)
    {
        if (_linkColumnsRefusal is { } known)
            return known;
        try
        {
            _linkColumnsRefusal = await _linkColumnsSecured(ct).ConfigureAwait(false) ? string.Empty : LinkColumnsNotSecured;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "[CHILD-ACCESS-PERMISSION] Whether {Columns} on sprk_document are field-secured could not be read " +
                "(link_columns_security_unreadable); no save-time Restricted is released this run.",
                string.Join(", ", ReleaseLinkColumns));
            _linkColumnsRefusal = "link_columns_security_unreadable";
        }

        return _linkColumnsRefusal;
    }

    /// <summary>The position a sweep starts from: before the first row of the first table.</summary>
    internal static readonly (string Table, Guid Id) SweepFromStart = (string.Empty, Guid.Empty);

    private async Task<(IReadOnlyList<Entity> Rows, bool ReachedEnd)> SweepWindowAsync(
        (string Table, Guid Id) after, int cap, CancellationToken ct)
    {
        var rows = new List<Entity>();
        foreach (var table in InheritedAccessPermission.Tables.OrderBy(t => t, StringComparer.Ordinal))
        {
            if (string.CompareOrdinal(table, after.Table) < 0)
                continue;
            var remaining = cap - rows.Count;
            if (remaining <= 0)
                return (rows, false);

            var query = new QueryExpression(table)
            {
                ColumnSet = await ColumnSetAsync(table, ct).ConfigureAwait(false),
                NoLock = true,
                TopCount = remaining + 1,
            };
            query.AddOrder(table + "id", OrderType.Ascending);
            if (string.Equals(table, after.Table, StringComparison.Ordinal) && after.Id != Guid.Empty)
                query.Criteria.AddCondition(table + "id", ConditionOperator.GreaterThan, after.Id);

            var page = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
            rows.AddRange(page.Take(remaining));
            if (page.Count > remaining)
                return (rows, false);
        }

        return (rows, true);
    }

    private async Task DescendAsync(
        IReadOnlyList<Entity> seeds, Dictionary<(string Table, Guid Id), Entity> candidates, CancellationToken ct)
    {
        var seen = new HashSet<(string, Guid)>(seeds.Select(s => Key(s.LogicalName, s.Id)));
        IReadOnlyList<(string Table, Guid Id)> frontier = seen.ToList();
        for (var level = 1; level <= ParentLineageWalk.MaxDepth && frontier.Count > 0; level++)
        {
            var idsByTable = frontier
                .GroupBy(r => r.Table, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Select(r => r.Id).ToArray(), StringComparer.OrdinalIgnoreCase);
            var next = new List<(string, Guid)>();

            foreach (var table in AboveTheFour.Where(t => ParentLineage.ChildFiling.ContainsKey(t)).OrderBy(t => t, StringComparer.Ordinal))
            {
                var present = await _walk.FilingLookupsOfAsync(table, ct).ConfigureAwait(false);
                var map = ParentLineage.ChildFiling[table];
                var pairs = present
                    .Where(column => idsByTable.ContainsKey(map[column]))
                    .SelectMany(column => idsByTable[map[column]].Select(id => (Column: column, Id: id)))
                    .ToArray();

                foreach (var chunk in pairs.Chunk(IdsPerQuery))
                {
                    var query = new QueryExpression(table)
                    {
                        ColumnSet = await ColumnSetAsync(table, ct).ConfigureAwait(false),
                        NoLock = true,
                    };
                    var anyParent = new FilterExpression(LogicalOperator.Or);
                    foreach (var column in chunk.GroupBy(p => p.Column, StringComparer.OrdinalIgnoreCase))
                        anyParent.AddCondition(column.Key, ConditionOperator.In, column.Select(p => (object)p.Id).ToArray());
                    query.Criteria.AddFilter(anyParent);

                    foreach (var row in await ReadAllAsync(query, ct).ConfigureAwait(false))
                    {
                        if (!seen.Add(Key(row.LogicalName, row.Id)))
                            continue;
                        Take(row, candidates);
                        next.Add(Key(row.LogicalName, row.Id));
                    }
                }
            }

            frontier = next;
        }
    }

    /// <summary>Remembers a listed row for the walk, and keeps it as a candidate when it is one of the four.</summary>
    private void Take(Entity row, Dictionary<(string Table, Guid Id), Entity> candidates)
    {
        _walk.Remember(row);
        if (InheritedAccessPermission.AppliesTo(row.LogicalName))
            candidates[Key(row.LogicalName, row.Id)] = row;
    }

    private async Task<ColumnSet> ColumnSetAsync(string table, CancellationToken ct)
    {
        var columns = await _walk.ColumnsForAsync(table, ct).ConfigureAwait(false);
        if (_recordTables.Contains(table) && !columns.Contains(AccessInheritance.Column, StringComparer.OrdinalIgnoreCase))
            columns = [.. columns, AccessInheritance.Column]; // task 189: the document's own-narrowing record, read with the row
        return columns.Count > 0 ? new ColumnSet(columns.ToArray()) : new ColumnSet(table.ToLowerInvariant() + "id");
    }

    /// <summary>
    /// Task 189: whether a document still holds what its decision read: its value and its record, re-read just before the
    /// write. This is task 175's pattern (verifier c), because the app-only writer has no conditional update. A row that is
    /// gone answers false. <paramref name="withRecord"/> false (no record column here, fix round C K2): the value alone.
    /// </summary>
    private async Task<bool> StillAsReadAsync(
        string table, Guid id, int? stored, string? record, bool withRecord, CancellationToken ct)
    {
        var query = new QueryExpression(table.ToLowerInvariant())
        {
            ColumnSet = withRecord
                ? new ColumnSet(InheritedAccessPermission.Column, AccessInheritance.Column)
                : new ColumnSet(InheritedAccessPermission.Column),
        };
        query.Criteria.AddCondition(table.ToLowerInvariant() + "id", ConditionOperator.Equal, id);
        var now = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
        return now is not null
               && now.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value == stored
               && (!withRecord
                   || string.Equals(now.GetAttributeValue<string>(AccessInheritance.Column) ?? string.Empty,
                       record ?? string.Empty, StringComparison.Ordinal));
    }

    private async Task<IReadOnlyList<Entity>> ReadAllAsync(QueryExpression query, CancellationToken ct)
    {
        query.PageInfo = new PagingInfo { Count = PageSize, PageNumber = 1 };
        var rows = new List<Entity>();
        for (var page = 1; ; page++)
        {
            if (page > MaxPages)
                throw new InvalidOperationException(
                    $"{query.EntityName} still had rows after {MaxPages} pages; the window is not reconciled in part.");
            var result = await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            rows.AddRange(result.Entities);
            if (!result.MoreRecords)
                return rows;
            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = result.PagingCookie;
        }
    }

    private static (string Table, Guid Id) Key(string table, Guid id) => (table.ToLowerInvariant(), id);

    private static IReadOnlySet<string> Closure()
    {
        var set = new HashSet<string>(InheritedAccessPermission.Tables, StringComparer.OrdinalIgnoreCase);
        var frontier = new Queue<string>(set);
        while (frontier.Count > 0)
        {
            var table = frontier.Dequeue();
            if (!ParentLineage.ChildFiling.TryGetValue(table, out var lookups))
                continue;
            foreach (var target in lookups.Values)
            {
                if (set.Add(target))
                    frontier.Enqueue(target);
            }
        }

        return set;
    }
}
