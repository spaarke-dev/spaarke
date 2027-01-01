using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;

namespace Sprk.Bff.Api.Services.Dataverse;

/// <summary>
/// Keeps a child record's core-ancestor stamp equal to the root of the record it is filed under (unified-access-control-r2
/// task 156, owner decision round 4 item 5 — option b: "re-stamp the children whenever the intermediate record is
/// re-filed").
/// </summary>
/// <remarks>
/// <para><b>Why the stamp goes stale.</b> A to-do filed under a communication carries a COPY of that communication's
/// project / matter / work assignment in its own <c>sprk_regarding{core}</c> columns (<see cref="CoreAncestorResolver"/>,
/// FR-26). The copy is what makes access inheritance and the storage resolver one hop. Until this task nothing refreshed
/// it: re-file the communication from ordinary matter A to SECURE matter B and the to-do still reads "matter A" — an
/// access over-grant (task 051 §1) and, for a resolver that trusted it, the #1038 leak (task 155 escalation trigger 2).</para>
///
/// <para><b>Three entry points, one rule.</b></para>
/// <list type="bullet">
/// <item><see cref="AfterWriteAsync"/> — the cascade, called by every BFF path that writes a record's root or what it is
/// filed under, in the same operation, AFTER that write succeeded. A child that fails is REPORTED and the caller's own
/// write stands: the reconciliation job repairs the child, unless its table is held back there
/// (<see cref="CoreAncestorStampReconciliationJob.ReportOnlyTablesConfigKey"/>).</item>
/// <item><see cref="RestampChildAsync"/> — one child, repaired from its source's CURRENT root (the
/// <c>CoreAncestorRestamp</c> job the storage resolver enqueues on a stale refusal, and the reconciliation job).</item>
/// <item><see cref="RestampChildrenOfAsync"/> — every child stamped from one intermediate.</item>
/// </list>
/// <para>All three classify a row with <see cref="CoreAncestorResolver.ClassifyStampSource"/>, derive the source's root
/// with <see cref="CoreAncestorResolver.ResolveStampsAsync"/> and change ONLY the stamp columns of the root types that
/// source can carry (<see cref="CoreAncestorResolver.CarriableRootTypes"/>). A root column the row's pair names (the
/// user's direct choice — the Office carrier to-do) is never written, and neither is the owner (tasks 146-148).</para>
///
/// <para><b>Transitive.</b> A child that is itself an intermediate (an event under a communication, with to-dos under the
/// event) cascades in turn, depth-first, bounded by <see cref="MaxCascadeDepth"/>. It recurses only below a child whose
/// copy it just CHANGED, or found equal when it planned the child again after a version conflict, so a
/// cycle (an event filed under an event filed under the first) converges: the second visit finds the copy already equal. Past a
/// bound the report says TRUNCATED rather than pretending to be complete.</para>
///
/// <para><b>Row version.</b> A stamp is written only on the row version it was planned from. On a version conflict the row is
/// read, classified and planned again, <see cref="MaxWriteAttempts"/> tries in all; then it is reported as a failure. After the
/// last write the source's root is derived again: when the values a row can take from it differ from the ones written, the rows are
/// gone through again from that root, <see cref="MaxRuns"/> runs in all; then the source is reported as a failure.</para>
///
/// <para><b>Placement (CLAUDE.md §10 / bff-extensions.md).</b> In the BFF, beside the stamp's owner
/// (<see cref="CoreAncestorResolver"/>, ADR-002 WP-1: one server owner per invariant — derivation and refresh are the
/// same invariant). It adds no package, endpoint or interface (ADR-010: a concrete singleton over the already-registered
/// <see cref="IGenericEntityService"/>), and no plugin (ADR-002 / D-1). It writes APP-ONLY: the stamp is a server-owned
/// invariant, like <see cref="CoreAncestorResolver"/>'s own reads.</para>
/// </remarks>
public sealed class CoreAncestorRestamper
{
    /// <summary>How many levels of children a cascade follows (an event under a communication is level 1).</summary>
    internal const int MaxCascadeDepth = 4;

    /// <summary>Rows per page when the children of one intermediate are listed.</summary>
    internal const int ChildPageSize = 500;

    /// <summary>
    /// The most children of ONE intermediate in ONE child table a cascade re-stamps in a request. Live spaarkedev1
    /// (read-only, 2026-10-02) has at most TWO stamped children under any one intermediate, so this is far above any
    /// real shape (escalation trigger 2 did not fire). Past it the report is TRUNCATED and the reconciliation job
    /// finishes the rest, except a table that is held back there; the storage resolver refuses a stale child meanwhile (never
    /// misfiles it).
    /// </summary>
    internal const int MaxChildrenPerSource = 5000;

    /// <summary>The tries of one row's stamp in all, when each ends in a version conflict.</summary>
    internal const int MaxWriteAttempts = 3;

    /// <summary>The runs over one source's rows (or over one row) in all, when its root differs after each.</summary>
    internal const int MaxRuns = 3;

    internal const string LogPrefix = "[CORE-ANCESTOR-RESTAMP]";

    /// <summary>
    /// The page size used when listing one intermediate's children (<see cref="ChildPageSize"/>). Settable only so a test
    /// can reach the <see cref="ChildrenPerSourceBound"/> truncation without thousands of rows.
    /// </summary>
    internal int ChildPageSizeInUse { get; init; } = ChildPageSize;

    /// <summary>
    /// The per-intermediate, per-table bound (<see cref="MaxChildrenPerSource"/>): past it the report is TRUNCATED, never a
    /// silent prefix (task 156 escalation trigger 2's mitigation). Settable only for the same test.
    /// </summary>
    internal int ChildrenPerSourceBound { get; init; } = MaxChildrenPerSource;

    private readonly IGenericEntityService _entityService;
    private readonly CoreAncestorResolver _coreAncestors;
    private readonly ILogger<CoreAncestorRestamper> _logger;

    public CoreAncestorRestamper(
        IGenericEntityService entityService,
        CoreAncestorResolver coreAncestors,
        ILogger<CoreAncestorRestamper> logger)
    {
        _entityService = entityService ?? throw new ArgumentNullException(nameof(entityService));
        _coreAncestors = coreAncestors ?? throw new ArgumentNullException(nameof(coreAncestors));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The cascade a BFF write path calls AFTER it wrote <paramref name="writtenColumns"/> on a record: re-stamp the record
    /// itself when the write changed what it is filed under, and go through its children when the write changed that or its root.
    /// Does nothing (and reads nothing) when the write touched neither.
    /// </summary>
    /// <remarks>
    /// Never throws for a child that fails — the caller's own write stands, the failure is in the report and the log, and
    /// the reconciliation job repairs it, unless its table is held back there. Only a CALLER cancellation propagates.
    /// </remarks>
    /// <param name="writtenColumns">
    /// The keys the caller wrote, in any of the shapes the BFF writes use: a logical name (<c>sprk_matter</c>), a Web API
    /// bind (<c>sprk_Matter@odata.bind</c>) or a lookup value (<c>_sprk_matter_value</c>).
    /// </param>
    public async Task<RestampReport> AfterWriteAsync(
        string entityLogicalName,
        Guid recordId,
        IEnumerable<string> writtenColumns,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(writtenColumns);

        var report = new RestampReport();
        if (string.IsNullOrWhiteSpace(entityLogicalName) || recordId == Guid.Empty)
        {
            return report;
        }

        var entity = entityLogicalName.Trim().ToLowerInvariant();
        var (touchesOwnSource, touchesRoot) = Touches(entity, NormalizeColumns(writtenColumns));

        if (touchesOwnSource || (touchesRoot && CoreAncestorResolver.IsStampedChildEntity(entity)))
        {
            // The write set what this record is filed under, or this record's OWN root columns while it can carry a COPY (an
            // event, a communication, an analysis). When it is filed under another record, those columns are a copy of THAT
            // record's root, not the writer's to set (a field-mapping push or a generic update writing sprk_regardingmatter on
            // an event filed under a communication): re-derive the record from its source FIRST, so the children take the
            // source's root — never the hand-written value, which the reconciliation job would only revert (and cascade again)
            // a cycle later. Its children are gone through whether or not its own copy changed, unless that copy could not be
            // settled. On a write of the root columns alone an orphan-shaped pair is not cleared (the write may be the user's
            // direct choice after a clear).
            report.Merge(await RestampChildAsync(entity, recordId, ct, clearOrphans: touchesOwnSource, throughChildren: true)
                .ConfigureAwait(false));
        }
        else if (touchesRoot)
        {
            // The record carries no copy; its root columns were written directly.
            report.Merge(await RestampChildrenOfAsync(entity, recordId, ct).ConfigureAwait(false));
        }

        if (touchesOwnSource || touchesRoot)
        {
            Log(report, $"after a write to {entity} {recordId}");
        }

        return report;
    }

    /// <summary>
    /// Task 173 (owner round 81): after a create or re-file through a writer that did not stamp through
    /// <see cref="CoreAncestorResolver.StampAsync(Microsoft.Xrm.Sdk.Entity, string, Guid, CancellationToken)"/>, set the row's
    /// inherited Access Permission (<see cref="CoreAncestorResolver.RefreshInheritedAccessPermissionAsync"/>, the ONE
    /// implementation). Not part of <see cref="AfterWriteAsync"/>: that cascade is also the AI update tool's narrow
    /// app-only step (<see cref="CoreAncestorAfterWriteRestamp"/>, owner round 8 item 1), which writes stamp columns only.
    /// Never throws (cancellation aside).
    /// </summary>
    public Task<int?> RefreshInheritedAccessPermissionAsync(string entityLogicalName, Guid recordId, CancellationToken ct = default) =>
        _coreAncestors.RefreshInheritedAccessPermissionAsync(entityLogicalName, recordId, ct);

    /// <summary>
    /// field-mapping-server-write-path-r1 task 017 (owner decision 2a, FR-06 step 10): what the parents named in
    /// <paramref name="fields"/> give a NEW row of <paramref name="entityLogicalName"/>, for its create payload. Task 022b: the
    /// parents' answer with its three states (no parent; every parent read, with the value; cannot be told —
    /// <see cref="CoreAncestorResolver.ResolveNewRowInheritedAccessPermissionAsync"/>), where it was the value alone. A
    /// document gets no value here (#2169's fence; <see cref="DecideNewDocumentAccessPermissionAsync"/>). Never throws
    /// (cancellation aside). <paramref name="onlyAsking"/>: no row is about to be written, and the log takes no exception's text.
    /// </summary>
    /// <remarks>Component justification (CLAUDE.md §11): Existing — <see cref="RefreshInheritedAccessPermissionAsync"/> is the
    /// same pass-through for a row that exists; Extension — this is that pass-through for the resolver's payload overload, the
    /// ONE implementation; Cost of doing nothing — the record-creation service holds only this restamper, so I-16 could not be
    /// set before the create.</remarks>
    internal Task<InheritedAccessPermission.Answer> ResolveInheritedAccessPermissionAsync(
        string entityLogicalName, IReadOnlyDictionary<string, object> fields, CancellationToken ct = default, bool onlyAsking = false) =>
        _coreAncestors.ResolveNewRowInheritedAccessPermissionAsync(entityLogicalName, fields, ct, onlyAsking);

    /// <summary>
    /// field-mapping-server-write-path-r1 task 022b: a NEW document's Access Permission and its record, decided for the create
    /// payload by the document decision (<see cref="CoreAncestorResolver.DecideNewDocumentAccessPermissionAsync"/>, which uses
    /// <see cref="InheritedAccessPermission.DecideDocument"/>). Never throws (cancellation aside).
    /// </summary>
    /// <remarks>Component justification (CLAUDE.md §11): Existing — <see cref="ResolveInheritedAccessPermissionAsync"/> is the
    /// same pass-through for the three other tables; Extension — a document's value is decided with its own narrowing, which
    /// that path fences off, so the resolver's document decision needs its own pass-through; Cost of doing nothing — the
    /// record-creation service holds only this restamper, so a document filed under a Restricted parent could not be
    /// Restricted in its create.</remarks>
    internal Task<CoreAncestorResolver.NewDocumentAccessPermission> DecideNewDocumentAccessPermissionAsync(
        string entityLogicalName, IReadOnlyDictionary<string, object> fields, int? own, CancellationToken ct = default) =>
        _coreAncestors.DecideNewDocumentAccessPermissionAsync(entityLogicalName, fields, own, ct);

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 158 round 5a: the columns that exist on <paramref name="entityLogicalName"/> (the resolver's
    /// cached probe), for the email-document create helper (<c>EmailDocumentFilingMirror.CreateFiling</c>), which the mirror
    /// builds from this restamper and so asks the same column probe the unified create asks. A failure propagates (fail closed).
    /// </summary>
    internal Task<IReadOnlySet<string>> ProbeColumnsAsync(string entityLogicalName, CancellationToken ct = default) =>
        _coreAncestors.ProbeColumnsAsync(entityLogicalName, ct);

    /// <summary>
    /// Whether a write of <paramref name="writtenColumns"/> to <paramref name="entityLogicalName"/> can move a stamp — it
    /// changes what the record is filed under (a stamped child's source or pair) or its root (an intermediate with
    /// children). A caller that constructs its dependencies inline asks this first, so a write that cannot move a stamp
    /// costs nothing at all.
    /// </summary>
    public static bool WriteCanMoveAStamp(string entityLogicalName, IEnumerable<string> writtenColumns)
    {
        if (string.IsNullOrWhiteSpace(entityLogicalName) || writtenColumns is null)
        {
            return false;
        }

        var (ownSource, root) = Touches(entityLogicalName.Trim().ToLowerInvariant(), NormalizeColumns(writtenColumns));
        return ownSource || root;
    }

    private static (bool OwnSource, bool Root) Touches(string entity, IReadOnlySet<string> written)
    {
        var ownSource = CoreAncestorResolver.StampSourceColumns.TryGetValue(entity, out var sources)
            && (sources.Any(s => written.Contains(s.Column))
                || written.Contains(CoreAncestorResolver.RegardingRecordIdColumn)
                || written.Contains(CoreAncestorResolver.RegardingRecordTypeColumn));

        var root = CoreAncestorResolver.IntermediateRootColumns.TryGetValue(entity, out var roots)
            && roots.Any(r => written.Contains(r.Column))
            && ChildColumnsOf(entity).Count > 0;

        return (ownSource, root);
    }

    /// <summary>Re-stamp every child whose stamp is copied from <paramref name="intermediate"/> <paramref name="intermediateId"/>.</summary>
    public async Task<RestampReport> RestampChildrenOfAsync(
        string intermediate, Guid intermediateId, CancellationToken ct = default)
    {
        var report = new RestampReport();
        await CascadeAsync(intermediate, intermediateId, depth: 0, report, ct)
            .ConfigureAwait(false);
        return report;
    }

    /// <summary>
    /// Repair ONE child from its source's CURRENT root, and cascade to its own children when its stamp changed, or when a plan made
    /// again after a version conflict finds its stamp equal.
    /// </summary>
    /// <remarks>
    /// <para>A child whose source column was CLEARED (task 051 F-051-6: a native form clear of
    /// <c>sprk_regardingcommunication</c>) keeps its old copy and its pair still names the old intermediate. When the
    /// pair names an intermediate this table can be filed under and the row no longer carries it — by its TYPE, or, when
    /// the pair has no type (live: <c>sprk_recordtype_ref</c> has no row for a communication or an agreement, so the
    /// client writes the pair id alone), by finding the pair's id among those intermediates
    /// (<see cref="FindClearedSourceAsync"/>) — each stamp column that still EQUALS that record's current root is an
    /// orphaned copy and is CLEARED — fail closed: the record stops inheriting the old root's access. A stamp that does
    /// NOT match it may be a direct choice made after the clear, so it is left alone and reported.</para>
    /// <para>A missing child is not an error (it was deleted); an unreadable one is a failure in the report.</para>
    /// </remarks>
    /// <param name="clearOrphans">
    /// <see langword="false"/> on the after-write path for a record whose own root columns were just written: a row filed
    /// under nothing is then taken at its word (the write may be the user's direct choice), and only the job clears orphans.
    /// </param>
    /// <param name="holdTables">
    /// Ontology task 144: child tables the cascade below this row does NOT write (the reconciliation job's report-only tables,
    /// <see cref="CoreAncestorStampReconciliationJob.ReportOnlyTablesConfigKey"/>). Null on every BFF write path.
    /// </param>
    /// <param name="throughChildren">
    /// <see langword="true"/> on a BFF write path and in the re-stamp job: the row's children are gone through also when its own
    /// stamp was already equal or is not a copy. Not when the row is gone, nor when its own stamp failed.
    /// </param>
    public async Task<RestampReport> RestampChildAsync(
        string childEntity, Guid childId, CancellationToken ct = default, bool clearOrphans = true,
        IReadOnlySet<string>? holdTables = null, bool throughChildren = false)
    {
        var report = new RestampReport();
        var entity = (childEntity ?? string.Empty).Trim().ToLowerInvariant();

        if (!CoreAncestorResolver.StampSourceColumns.TryGetValue(entity, out var sources) || childId == Guid.Empty)
        {
            return report;
        }

        IReadOnlySet<string> host;
        try
        {
            host = await _coreAncestors.ProbeColumnsAsync(entity, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            report.Fail(entity, childId, $"column metadata unavailable ({ex.GetType().Name})");
            return report;
        }

        var (goBelow, written) = (false, false);
        for (var run = 1; ; run++)
        {
            var first = await PlanChildAsync(entity, childId, host, clearOrphans, again: run > 1, report, ct).ConfigureAwait(false);
            var done = first.Kind == PlanKind.Write
                ? await TryWriteAsync(entity, childId, first,
                    () => PlanChildAsync(entity, childId, host, clearOrphans, again: true, report, ct), report, ct).ConfigureAwait(false)
                : first;

            written |= done.Kind == PlanKind.Write;
            goBelow |= done.Kind switch
            {
                PlanKind.Write => true,
                PlanKind.NothingToWrite => throughChildren || first.Kind == PlanKind.Write,
                PlanKind.NotACopy => throughChildren,
                _ => false,
            };

            if (done is not { Kind: PlanKind.Write, Source: { } source, Root: { } root })
            {
                break; // nothing was written from a source's root in this run
            }

            var now = await _coreAncestors.ResolveStampsAsync(source.Entity, source.Id, ct, CoreAncestorIntent.ReadOnly).ConfigureAwait(false);
            if (!now.Succeeded)
            {
                report.Fail(entity, childId,
                    $"the root of its {source.Entity} {source.Id} could not be derived again after the write ({now.RefusalKind})");
                break;
            }

            if (GivesTheSame(root, now, CoreAncestorResolver.CarriableRootTypes(source.Entity)))
            {
                break;
            }

            if (run == MaxRuns)
            {
                report.Fail(entity, childId, $"the root of its {source.Entity} {source.Id} was another one after each of {MaxRuns} runs");
                break;
            }
        }

        if (goBelow && CoreAncestorResolver.IntermediateRootColumns.ContainsKey(entity) && ChildColumnsOf(entity).Count > 0)
        {
            // The row itself is the first level when this operation wrote it; otherwise its children are.
            await CascadeAsync(entity, childId, depth: written ? 1 : 0, report, ct, holdTables).ConfigureAwait(false);
        }

        return report;
    }

    /// <summary>What a plan of one row found.</summary>
    private enum PlanKind
    {
        /// <summary><see cref="StampPlan.Fields"/> are to be written; as <see cref="TryWriteAsync"/>'s answer: they are written.</summary>
        Write,

        /// <summary>The row's copy already equals its source's root.</summary>
        NothingToWrite,

        /// <summary>The row's stamp is not a copy this operation may write.</summary>
        NotACopy,

        /// <summary>The row does not exist any more.</summary>
        Gone,

        /// <summary>The report has the failure.</summary>
        Failed,
    }

    /// <summary>One plan of one row: the row as read, the fields to write, and the source and root they are taken from (none for a
    /// copy that is only cleared).</summary>
    private sealed record StampPlan(
        PlanKind Kind, Entity? Row = null, Dictionary<string, object>? Fields = null, (string Entity, Guid Id)? Source = null,
        CoreAncestorResult? Root = null)
    {
        public static StampPlan Of(
            Entity row, Dictionary<string, object>? fields, (string Entity, Guid Id)? source = null, CoreAncestorResult? root = null) =>
            new(fields is null ? PlanKind.NothingToWrite : PlanKind.Write, row, fields, source, root);
    }

    /// <summary>Whether two derivations of one source give a row the same values, for the root types the source can carry.</summary>
    private static bool GivesTheSame(CoreAncestorResult one, CoreAncestorResult other, IReadOnlySet<string> carriable)
    {
        return carriable.All(type => IdOf(one, type) == IdOf(other, type));

        static Guid? IdOf(CoreAncestorResult root, string type) =>
            root.Stamps.FirstOrDefault(s => string.Equals(s.EntityType, type, StringComparison.OrdinalIgnoreCase))?.RecordId;
    }

    /// <summary>
    /// Read, classify and plan the ONE row of <see cref="RestampChildAsync"/>.
    /// </summary>
    /// <param name="again">The row was read before in this operation and is examined already.</param>
    private async Task<StampPlan> PlanChildAsync(
        string entity, Guid childId, IReadOnlySet<string> host, bool clearOrphans, bool again, RestampReport report,
        CancellationToken ct)
    {
        Entity row;
        try
        {
            row = await _entityService
                .RetrieveAsync(entity, childId, VersionedChildColumns(entity, host, withPairType: true), ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (Infrastructure.Dataverse.RecordContainerResolver.IsRecordNotFound(ex))
        {
            report.Skipped++;
            return new StampPlan(PlanKind.Gone);
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            report.Fail(entity, childId, $"could not be read ({ex.GetType().Name})");
            return new StampPlan(PlanKind.Failed);
        }

        if (!again)
        {
            report.Examined++;
        }

        var decision = CoreAncestorResolver.ClassifyStampSource(
            entity, row, CoreAncestorResolver.PartyRegardingColumnNames(entity));

        switch (decision.Kind)
        {
            case StampSourceKind.Source when CoreAncestorResolver.IsPrivateMessage(entity, row):
                // fm task 056: a private message holds no core ancestor, so its copy is planned against no root: a held copy is
                // cleared, nothing is ever set. Its source is a filing made outside the BFF; the two-minute share job clears it.
                _logger.LogWarning(
                    "{Prefix} {Entity} {Id} is a private message filed under {Source} {SourceId}: it is never filed, so it is not "
                    + "stamped and any stamp it holds is cleared.", LogPrefix, entity, childId, decision.Source!.Intermediate,
                    decision.Source.Id);
                return StampPlan.Of(row, PlanStamp(row, CoreAncestorResolver.CarriableRootTypes(decision.Source.Intermediate), [], host));

            case StampSourceKind.Source:
                var root = await _coreAncestors
                    .ResolveStampsAsync(decision.Source!.Intermediate, decision.Source.Id, ct)
                    .ConfigureAwait(false);
                if (!root.Succeeded)
                {
                    report.Fail(entity, childId,
                        $"the root of its {decision.Source.Intermediate} {decision.Source.Id} could not be derived ({root.RefusalKind})");
                    return new StampPlan(PlanKind.Failed);
                }

                return StampPlan.Of(
                    row, PlanStamp(row, CoreAncestorResolver.CarriableRootTypes(decision.Source.Intermediate), root.Stamps, host),
                    (decision.Source.Intermediate, decision.Source.Id), root);

            case StampSourceKind.NotFiledUnderAnIntermediate when clearOrphans:
                return await PlanOrphanClearAsync(row, entity, host, report, ct).ConfigureAwait(false);

            default:
                // A direct link (the user chose the root), an ambiguous or an inconsistent row — or, on the after-write
                // path (clearOrphans false), a row filed under nothing: nothing here is a copy this component may
                // overwrite. The storage resolver refuses the ambiguous / inconsistent shapes.
                report.Skipped++;
                return new StampPlan(PlanKind.NotACopy);
        }
    }

    /// <summary>
    /// The rows filed under one record that a cascade went below, each with the same for the rows filed under it. One tree lasts for
    /// one operation, through every repeated run of it.
    /// </summary>
    private sealed class GoneBelow
    {
        public Dictionary<(string Table, Guid Id), GoneBelow> Rows { get; } = [];

        /// <summary>The node of a row that is gone below now: the one it already has, or a new one.</summary>
        public GoneBelow Enter(string table, Guid id)
        {
            if (!Rows.TryGetValue((table, id), out var node))
            {
                Rows[(table, id)] = node = new GoneBelow();
            }

            return node;
        }
    }

    /// <param name="goneBelow">The intermediate's own node; <see langword="null"/> starts a new tree.</param>
    private async Task CascadeAsync(
        string intermediate,
        Guid intermediateId,
        int depth,
        RestampReport report,
        CancellationToken ct,
        IReadOnlySet<string>? holdTables = null,
        GoneBelow? goneBelow = null)
    {
        var childColumns = ChildColumnsOf(intermediate);
        if (childColumns.Count == 0)
        {
            return;
        }

        if (depth >= MaxCascadeDepth)
        {
            report.Truncated = true;
            _logger.LogWarning(
                "{Prefix} Cascade stopped at depth {Depth} below {Entity} {Id}; the reconciliation job finishes it, except the "
                + "tables held back there.",
                LogPrefix, depth, intermediate, intermediateId);
            return;
        }

        var root = await _coreAncestors.ResolveStampsAsync(intermediate, intermediateId, ct).ConfigureAwait(false);
        if (!root.Succeeded)
        {
            report.Fail(intermediate, intermediateId, $"its root could not be derived ({root.RefusalKind})");
            return;
        }

        var carriable = CoreAncestorResolver.CarriableRootTypes(intermediate);
        var listed = new HashSet<Guid>();
        goneBelow ??= new GoneBelow();
        for (var run = 1; ; run++)
        {
            var changedBefore = report.Changed;
            var plannedFrom = new List<CoreAncestorResult> { root };
            await GoThroughChildrenAsync(
                childColumns, intermediate, intermediateId, root, carriable, depth, listed, goneBelow, plannedFrom, report, ct,
                holdTables).ConfigureAwait(false);
            if (report.Changed == changedBefore)
            {
                break; // this run wrote nothing
            }

            var now = await _coreAncestors.ResolveStampsAsync(intermediate, intermediateId, ct, CoreAncestorIntent.ReadOnly).ConfigureAwait(false);
            if (!now.Succeeded)
            {
                report.Fail(intermediate, intermediateId,
                    $"its root could not be derived again after the rows filed under it were written ({now.RefusalKind})");
                break;
            }

            if (plannedFrom.All(used => GivesTheSame(used, now, carriable)))
            {
                break;
            }

            if (run == MaxRuns)
            {
                report.Fail(intermediate, intermediateId,
                    $"its root was another one after each of {MaxRuns} runs over the rows filed under it");
                break;
            }

            root = now;
        }

        if (listed.Count == 0 && holdTables is null)
            report.NothingListedUnder.Add((intermediate, intermediateId));
    }

    /// <summary>
    /// One run of <see cref="CascadeAsync"/>: every row filed under the intermediate, listed from the first page and planned from
    /// <paramref name="root"/>.
    /// </summary>
    /// <param name="listed">Every row listed under the intermediate in this cascade, by any run.</param>
    /// <param name="goneBelow">The rows gone below so far. One that an earlier run went below is gone below again also when it is
    /// already equal: the rows filed under it may still hold the root that run gave them.</param>
    /// <param name="plannedFrom">Each root a row was planned from in this run.</param>
    private async Task GoThroughChildrenAsync(
        IReadOnlyList<(string ChildTable, string Column)> childColumns,
        string intermediate,
        Guid intermediateId,
        CoreAncestorResult root,
        IReadOnlySet<string> carriable,
        int depth,
        HashSet<Guid> listed,
        GoneBelow goneBelow,
        List<CoreAncestorResult> plannedFrom,
        RestampReport report,
        CancellationToken ct,
        IReadOnlySet<string>? holdTables)
    {
        var byAnEarlierRun = goneBelow.Rows.Keys.ToHashSet();
        foreach (var (childTable, column) in childColumns)
        {
            if (holdTables?.Contains(childTable) == true)
            {
                continue; // a report-only table of the job: its stale rows are reported by the job's own scan, never written here
            }

            if (report.NotInstalledTables.Contains(childTable))
            {
                continue; // found not installed earlier in this cascade: asked once, not again below each row
            }

            IReadOnlySet<string> host;
            try
            {
                host = await _coreAncestors.ProbeColumnsAsync(childTable, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (DataverseSchemaFaults.IsMissingTableFault(ex, childTable))
            {
                report.NotInstalledTables.Add(childTable); // the environment has no such table, which holds no row: nothing to re-stamp
                continue;
            }
            catch (Exception ex) when (!IsCallerCancellation(ex, ct))
            {
                report.Fail(childTable, Guid.Empty,
                    $"column metadata unavailable for the rows filed under {intermediate} {intermediateId} ({ex.GetType().Name})");
                continue;
            }

            if (!host.Contains(column))
            {
                continue; // this org's table has no such column, so nothing can be filed under the intermediate by it
            }

            var query = new QueryExpression(childTable)
            {
                ColumnSet = new ColumnSet(VersionedChildColumns(childTable, host, withPairType: false)),
                Criteria = new FilterExpression
                {
                    Conditions = { new ConditionExpression(column, ConditionOperator.Equal, intermediateId) },
                },
                Orders = { new OrderExpression(childTable + "id", OrderType.Ascending) },
                PageInfo = new PagingInfo { Count = ChildPageSizeInUse, PageNumber = 1 },
            };

            var rows = 0;
            while (true)
            {
                EntityCollection page;
                try
                {
                    page = await _entityService.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (!IsCallerCancellation(ex, ct))
                {
                    report.Fail(childTable, Guid.Empty,
                        $"the {childTable} rows filed under {intermediate} {intermediateId} could not be listed ({ex.GetType().Name})");
                    break;
                }

                foreach (var child in page.Entities)
                {
                    rows++;
                    if (listed.Add(child.Id))
                    {
                        report.Examined++;
                    }

                    if (!IsStampedFrom(childTable, child, column, intermediateId))
                    {
                        // Its copy comes from somewhere else (this intermediate is a carrier), the user chose its root
                        // directly, or the row disagrees with itself — not this cascade's to change.
                        report.Skipped++;
                        continue;
                    }

                    var fields = PlanCopy(childTable, child, carriable, root, host);
                    if (fields is null && !byAnEarlierRun.Contains((childTable, child.Id)))
                    {
                        continue; // already equal to the root, and no earlier run went below it
                    }

                    if (fields is not null)
                    {
                        var done = await TryWriteAsync(childTable, child.Id, StampPlan.Of(child, fields, (intermediate, intermediateId), root),
                            () => PlanChildOfAsync(childTable, child.Id, column, intermediate, intermediateId, host, report, ct),
                            report, ct).ConfigureAwait(false);
                        if (done is not { Kind: PlanKind.Write or PlanKind.NothingToWrite, Root: { } used })
                        {
                            continue;
                        }

                        plannedFrom.Add(used);
                    }

                    if (ChildColumnsOf(childTable).Count > 0)
                    {
                        // Transitive: this child is itself an intermediate, and its copy changed, here or by another writer.
                        await CascadeAsync(childTable, child.Id, depth + 1, report, ct, holdTables, goneBelow.Enter(childTable, child.Id))
                            .ConfigureAwait(false);
                    }
                }

                if (!page.MoreRecords)
                {
                    break;
                }

                if (rows >= ChildrenPerSourceBound)
                {
                    report.Truncated = true;
                    _logger.LogWarning(
                        "{Prefix} {Entity} {Id} has more than {Max} {Child} rows filed under it; the rest are left to the "
                        + "reconciliation job, except a table held back there (the storage resolver refuses a stale copy meanwhile).",
                        LogPrefix, intermediate, intermediateId, ChildrenPerSourceBound, childTable);
                    break;
                }

                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
        }
    }

    /// <summary>
    /// The cascade's second plan for ONE listed row, after a version conflict: read, classified and planned again from the
    /// intermediate's root, derived again.
    /// </summary>
    private async Task<StampPlan> PlanChildOfAsync(
        string childTable, Guid childId, string sourceColumn, string intermediate, Guid intermediateId, IReadOnlySet<string> host,
        RestampReport report, CancellationToken ct)
    {
        Entity row;
        try
        {
            row = await _entityService
                .RetrieveAsync(childTable, childId, VersionedChildColumns(childTable, host, withPairType: false), ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (Infrastructure.Dataverse.RecordContainerResolver.IsRecordNotFound(ex))
        {
            report.Skipped++;
            return new StampPlan(PlanKind.Gone);
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            report.Fail(childTable, childId, $"could not be read again ({ex.GetType().Name})");
            return new StampPlan(PlanKind.Failed);
        }

        if (!IsStampedFrom(childTable, row, sourceColumn, intermediateId))
        {
            report.Skipped++; // not stamped from this intermediate: not this cascade's
            return new StampPlan(PlanKind.NotACopy);
        }

        var root = await _coreAncestors.ResolveStampsAsync(intermediate, intermediateId, ct).ConfigureAwait(false);
        if (!root.Succeeded)
        {
            report.Fail(childTable, childId, $"the root of its {intermediate} could not be derived again ({root.RefusalKind})");
            return new StampPlan(PlanKind.Failed);
        }

        return StampPlan.Of(row, PlanCopy(childTable, row, CoreAncestorResolver.CarriableRootTypes(intermediate), root, host),
            (intermediate, intermediateId), root);
    }

    /// <summary>Whether <paramref name="row"/>'s copy comes from <paramref name="intermediateId"/> by <paramref name="sourceColumn"/>.</summary>
    private static bool IsStampedFrom(string childTable, Entity row, string sourceColumn, Guid intermediateId)
    {
        var decision = CoreAncestorResolver.ClassifyStampSource(
            childTable, row, CoreAncestorResolver.PartyRegardingColumnNames(childTable));
        return decision.Kind == StampSourceKind.Source
            && decision.Source!.Id == intermediateId
            && string.Equals(decision.Source.Column, sourceColumn, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The cascade's <see cref="PlanStamp"/>. fm task 056: a private message holds no core ancestor: planned against no root,
    /// so a held copy is cleared.</summary>
    private static Dictionary<string, object>? PlanCopy(
        string childTable, Entity row, IReadOnlySet<string> carriable, CoreAncestorResult root, IReadOnlySet<string> host) =>
        PlanStamp(row, carriable, CoreAncestorResolver.IsPrivateMessage(childTable, row) ? [] : root.Stamps, host);

    /// <summary>
    /// The stamp columns to write so that <paramref name="row"/>'s copy equals <paramref name="sourceRoot"/> — for the root
    /// types the source can carry, on columns the table has — or <see langword="null"/> when it already does. A value is
    /// SET to the source's root, or CLEARED (<see cref="DBNull.Value"/>, the <see cref="IGenericEntityService.UpdateAsync"/>
    /// clear sentinel) when the source no longer names a root of that type.
    /// </summary>
    internal static Dictionary<string, object>? PlanStamp(
        Entity row,
        IReadOnlySet<string> carriableRootTypes,
        IReadOnlyList<CoreAncestorStamp> sourceRoot,
        IReadOnlySet<string> hostColumns)
    {
        var fields = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        foreach (var rootType in carriableRootTypes)
        {
            var column = CoreAncestorResolver.StampColumnFor(rootType);
            if (!hostColumns.Contains(column))
            {
                continue;
            }

            var desired = sourceRoot.FirstOrDefault(s =>
                string.Equals(s.EntityType, rootType, StringComparison.OrdinalIgnoreCase))?.RecordId;
            var current = row.GetAttributeValue<EntityReference>(column)?.Id;
            if (current == Guid.Empty)
            {
                current = null;
            }

            if (desired == current)
            {
                continue;
            }

            fields[column] = desired is { } id ? new EntityReference(rootType, id) : DBNull.Value;
        }

        return fields.Count > 0 ? fields : null;
    }

    /// <summary>
    /// field-mapping-server-write-path-r1 task 042b (F1, owner decision A' 2026-11-03): the FULL stamp plan for
    /// <paramref name="row"/> — exactly what <see cref="RestampChildAsync"/> writes for a row filed under an intermediate
    /// (<see cref="StampSourceKind.Source"/>): each stamp column whose value differs from the source's current root, SET to
    /// that root (<see cref="EntityReference"/>) or CLEARED (<see cref="DBNull.Value"/>). A column already holding the root is
    /// absent. Nothing is written. <c>null</c>: nothing would change, the table carries no stamp, or the row is not filed under
    /// an intermediate. The owner question asks over the row as it ENDS (a held value that disagrees is replaced), while the
    /// bind stays fill-only (<see cref="MissingOf"/>).
    /// </summary>
    /// <param name="row">The row as read with every column (its source lookups, its pair and its stamp columns).</param>
    /// <exception cref="CoreAncestorStampUnderivableException">The source's root could not be derived (its message is for the
    /// log); it says whether that is a data condition (field-mapping task 017, owner decision 2a: the create refuses it before
    /// anything is written).</exception>
    /// <remarks>Component justification (CLAUDE.md §11): Existing — the fill-only <c>PlanMissingStampAsync</c> (task 016)
    /// computed this plan and dropped all but the missing columns; Extension — it is replaced by this one plus the fill-only
    /// filter (<see cref="MissingOf"/>), so there is one plan (042b fix round 2 removed the old method, which had no caller
    /// left); Cost of doing nothing — a caller-sent stamp that disagrees with the intermediate's root decides the owner, and the
    /// step-12 restamp then overwrites it (042b F1, the #2483 state again).</remarks>
    internal async Task<Dictionary<string, object>?> PlanStampOfRowAsync(
        string entityLogicalName, Entity row, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        var entity = (entityLogicalName ?? string.Empty).Trim().ToLowerInvariant();

        // spaarke-ip-module-r1 task 030: a row whose typed lookup names its core directly (a right's family) copies it, with no
        // read: the core IS the root. Review (adversarial pass 1, F2): only when the row is filed under no intermediate — an
        // inventor link or ownership row ON A RIGHT takes the right's family, as the restamper, the stamp job and the owner do;
        // a family it also names must agree (checked below).
        var copied = CoreAncestorResolver.CoreCopyColumns.TryGetValue(entity, out var copy)
            && row.GetAttributeValue<EntityReference>(copy.Column) is { } named && named.Id != Guid.Empty
            ? row.GetAttributeValue<EntityReference>(copy.Column)
            : null;
        var filedUnderASource = CoreAncestorResolver.StampSourceColumns.ContainsKey(entity)
            && CoreAncestorResolver.ClassifyStampSource(entity, row, CoreAncestorResolver.PartyRegardingColumnNames(entity)).Kind
                == StampSourceKind.Source;
        if (copied is { } core && !filedUnderASource)
        {
            var copyHost = await _coreAncestors.ProbeColumnsAsync(entity, ct).ConfigureAwait(false);
            var stampColumn = CoreAncestorResolver.StampColumnFor(copy.Core);
            if (!copyHost.Contains(stampColumn))
            {
                // The schema carries the stamp (docs/data-model); a probe that does not list it is a schema gap, refused
                // permanently rather than created without the family's access.
                throw new CoreAncestorStampUnderivableException(
                    $"{entity} has no '{stampColumn}' column to carry its {copy.Core}", true, null);
            }

            return PlanStamp(row, new HashSet<string>([copy.Core], StringComparer.OrdinalIgnoreCase),
                [new CoreAncestorStamp(copy.Core, stampColumn, core.Id)], copyHost);
        }

        if (!CoreAncestorResolver.StampSourceColumns.ContainsKey(entity))
        {
            return null;
        }

        var decision = CoreAncestorResolver.ClassifyStampSource(
            entity, row, CoreAncestorResolver.PartyRegardingColumnNames(entity));
        if (decision.Kind != StampSourceKind.Source)
        {
            return null;
        }

        var host = await _coreAncestors.ProbeColumnsAsync(entity, ct).ConfigureAwait(false);
        if (CoreAncestorResolver.IsPrivateMessage(entity, row))
        {
            // fm task 056: a private message holds no core ancestor: planned against no root, so nothing is ever set.
            return PlanStamp(row, CoreAncestorResolver.CarriableRootTypes(decision.Source!.Intermediate), [], host);
        }

        var root = await _coreAncestors
            .ResolveStampsAsync(decision.Source!.Intermediate, decision.Source.Id, ct)
            .ConfigureAwait(false);
        if (!root.Succeeded)
        {
            throw new CoreAncestorStampUnderivableException(
                $"the root of its {decision.Source.Intermediate} could not be derived ({root.Fault?.GetType().Name ?? root.RefusalKind.ToString()})",
                root.IsPermanent, root.RefusalKind,
                root.Fault);
        }

        if (CoreAncestorResolver.RootRequiredIntermediates.Contains(decision.Source.Intermediate) && root.Stamps.Count == 0)
        {
            // task 030: a row filed under an IP right is never created without the right's family (fail closed, AC 5).
            throw new CoreAncestorStampUnderivableException(
                $"its {decision.Source.Intermediate} names no core record to stamp", true, null);
        }

        if (copied is { } namedCore
            && root.Stamps.FirstOrDefault(s => string.Equals(s.EntityType, copy.Core, StringComparison.OrdinalIgnoreCase)) is { } stamp
            && stamp.RecordId != namedCore.Id)
        {
            // task 030: the row names one family and sits on a right of another: a derivation error, never stamped (fail closed).
            throw new CoreAncestorStampUnderivableException(
                $"it names {copy.Core} {namedCore.Id:D} but its {decision.Source.Intermediate} is in {copy.Core} {stamp.RecordId:D}", true, null);
        }

        return PlanStamp(row, CoreAncestorResolver.CarriableRootTypes(decision.Source.Intermediate), root.Stamps, host);
    }

    /// <summary>
    /// The fill-only part of a <see cref="PlanStampOfRowAsync"/> plan: the columns <paramref name="row"/> holds no value in and
    /// the plan SETS. <c>null</c> when none. A stamp that holds a different value is never overwritten here, and none is
    /// cleared: a stale or orphaned copy is the step-12 restamp's (create) or <see cref="CoreAncestorStampReconciliationJob"/>'s
    /// (Repair) to replace.
    /// </summary>
    internal static Dictionary<string, object>? MissingOf(Entity row, IReadOnlyDictionary<string, object>? planned)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (planned is null)
        {
            return null;
        }

        var missing = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var (column, value) in planned)
        {
            var held = row.GetAttributeValue<EntityReference>(column);
            if (value is EntityReference && (held is null || held.Id == Guid.Empty))
            {
                missing[column] = value; // fill-only: a held stamp (stale or not) is the job's, and a clear is never planned
            }
        }

        return missing.Count > 0 ? missing : null;
    }

    /// <summary>
    /// F-051-6: the row is filed under no intermediate, but its pair names one — the typed source column was cleared and
    /// the copy left behind. Clear each copy that still equals that intermediate's current root.
    /// </summary>
    private async Task<StampPlan> PlanOrphanClearAsync(
        Entity row, string entity, IReadOnlySet<string> host, RestampReport report, CancellationToken ct)
    {
        var cleared = await FindClearedSourceAsync(entity, row, recordTypes: null, ct).ConfigureAwait(false);
        switch (cleared.Outcome)
        {
            case ClearedSourceOutcome.Found:
                break;

            case ClearedSourceOutcome.Gone:
                // The record the pair names no longer exists, so the copy cannot be shown to be its copy: left alone
                // (interpretation xvi) — and counted, never a failure that repeats on every run.
                report.Skipped++;
                _logger.LogWarning(
                    "{Prefix} {Entity} {Id}: its pair names {PairId}, which no intermediate holds any more; its stamp is left "
                    + "alone (it cannot be shown to be a copy).", LogPrefix, entity, row.Id, cleared.PairId);
                return new StampPlan(PlanKind.NotACopy);

            case ClearedSourceOutcome.Unreadable:
                report.Fail(entity, row.Id, cleared.Error ?? "the record its pair names could not be read");
                return new StampPlan(PlanKind.Failed);

            default:
                return new StampPlan(PlanKind.NotACopy);
        }

        var root = await _coreAncestors.ResolveStampsAsync(cleared.Intermediate!, cleared.PairId, ct).ConfigureAwait(false);
        if (!root.Succeeded)
        {
            // Unreadable: the copy cannot be shown to be its copy, so it is left alone — and reported.
            report.Fail(entity, row.Id, $"its cleared {cleared.Intermediate}'s root could not be derived ({root.RefusalKind})");
            return new StampPlan(PlanKind.Failed);
        }

        return StampPlan.Of(row, PlanOrphanClear(row, root.Stamps, host, cleared.PairId));
    }

    /// <summary>
    /// For a row filed under NO intermediate (no typed source column set): which intermediate its pair still names — the
    /// record whose source column was cleared (task 051 F-051-6) — or why there is none. The ONE lookup the restamper
    /// and the reconciliation job share.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>No pair, a pair that is not a GUID, or a pair equal to a root or party lookup the row carries (a direct link,
    /// or a person) → <see cref="ClearedSourceOutcome.NotAnOrphan"/>.</item>
    /// <item>A TYPED pair → its <c>sprk_recordtype_ref</c> names the entity; only an intermediate THIS table is filed
    /// under by a typed column counts (anything else is <see cref="ClearedSourceOutcome.NotAnOrphan"/>).</item>
    /// <item>An UNTYPED pair — the live shape for a communication or an agreement, which have no
    /// <c>sprk_recordtype_ref</c> row (spaarkedev1, read-only, 2026-10-02: 14 rows, neither among them), so the client
    /// regarding writer sets the id alone — is looked for in each intermediate this table is filed under. Exactly one hit
    /// is the cleared record; none is <see cref="ClearedSourceOutcome.Gone"/>; two is
    /// <see cref="ClearedSourceOutcome.Unreadable"/> (never a guess).</item>
    /// <item>The named record missing → <see cref="ClearedSourceOutcome.Gone"/>; unreadable →
    /// <see cref="ClearedSourceOutcome.Unreadable"/>.</item>
    /// </list>
    /// A row that carries no pair at all (TaskActionCore's events and the live event <c>edfef460</c>) leaves no trace of
    /// what was cleared and cannot be found here — see the task 156 note.
    /// </remarks>
    /// <param name="recordTypes">The <c>sprk_recordtype_ref</c> rows (id → logical name) when the caller already holds
    /// them (the job); <see langword="null"/> reads the one row a typed pair names.</param>
    internal async Task<ClearedSource> FindClearedSourceAsync(
        string childEntity,
        Entity row,
        IReadOnlyDictionary<Guid, string>? recordTypes,
        CancellationToken ct)
    {
        if (!CoreAncestorResolver.StampSourceColumns.TryGetValue(childEntity, out var sources))
        {
            return ClearedSource.NotAnOrphan;
        }

        var raw = row.GetAttributeValue<string>(CoreAncestorResolver.RegardingRecordIdColumn);
        if (string.IsNullOrWhiteSpace(raw) || !Guid.TryParse(raw.Trim(), out var pairId) || pairId == Guid.Empty)
        {
            return ClearedSource.NotAnOrphan;
        }

        // The pair names something the row still carries: its direct root, or a person / organization.
        var carried = CoreAncestorResolver.CoreAncestorLookups.Select(l => l.LookupAttribute)
            .Concat(CoreAncestorResolver.PartyRegardingColumnNames(childEntity))
            .Any(c => row.GetAttributeValue<EntityReference>(c)?.Id == pairId);
        if (carried)
        {
            return ClearedSource.NotAnOrphan;
        }

        var intermediates = sources.Select(s => s.Intermediate).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        if (row.GetAttributeValue<EntityReference>(CoreAncestorResolver.RegardingRecordTypeColumn) is { } typeRef
            && typeRef.Id != Guid.Empty)
        {
            string? pairEntity;
            if (recordTypes is not null)
            {
                pairEntity = recordTypes.TryGetValue(typeRef.Id, out var known) ? known : null;
            }
            else
            {
                try
                {
                    var typeRow = await _entityService
                        .RetrieveAsync("sprk_recordtype_ref", typeRef.Id, ["sprk_recordlogicalname"], ct)
                        .ConfigureAwait(false);
                    pairEntity = typeRow?.GetAttributeValue<string>("sprk_recordlogicalname")?.Trim().ToLowerInvariant();
                }
                catch (Exception ex) when (!IsCallerCancellation(ex, ct))
                {
                    return ClearedSource.Unreadable(pairId, $"its regarding type could not be read ({ex.GetType().Name})");
                }
            }

            // Only an intermediate THIS table can be filed under by a typed column counts: that column is now empty.
            if (pairEntity is null || !intermediates.Contains(pairEntity, StringComparer.OrdinalIgnoreCase))
            {
                return ClearedSource.NotAnOrphan;
            }

            intermediates = [pairEntity];
        }

        var hits = new List<string>(1);
        foreach (var intermediate in intermediates)
        {
            try
            {
                // Existence only (no columns): the root is derived afterwards by the one derivation.
                await _entityService.RetrieveAsync(intermediate, pairId, [], ct).ConfigureAwait(false);
                hits.Add(intermediate);
            }
            catch (Exception ex) when (Infrastructure.Dataverse.RecordContainerResolver.IsRecordNotFound(ex)
                                       || DataverseSchemaFaults.IsMissingTableFault(ex, intermediate))
            {
                // Not this table: it holds no such row, or the environment has no such table, which holds no row at all.
            }
            catch (Exception ex) when (!IsCallerCancellation(ex, ct))
            {
                return ClearedSource.Unreadable(pairId, $"the {intermediate} its pair may name could not be read ({ex.GetType().Name})");
            }
        }

        return hits.Count switch
        {
            0 => ClearedSource.Gone(pairId),
            1 => ClearedSource.Found(hits[0], pairId),
            _ => ClearedSource.Unreadable(pairId,
                $"its pair id names a record in more than one table ({string.Join(", ", hits)}), so which one was cleared is not known"),
        };
    }

    /// <summary>
    /// The F-051-6 plan (the restamper and the reconciliation job both use it): CLEAR each stamp column that still EQUALS
    /// the cleared intermediate's current root — an orphaned copy. A stamp that differs is not shown to be its copy, so it
    /// is left alone. Returns <see langword="null"/> when there is nothing to clear.
    /// </summary>
    internal static Dictionary<string, object>? PlanOrphanClear(
        Entity row, IReadOnlyList<CoreAncestorStamp> clearedIntermediateRoot, IReadOnlySet<string> hostColumns, Guid pairId)
    {
        var fields = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var stamp in clearedIntermediateRoot)
        {
            if (!hostColumns.Contains(stamp.LookupAttribute)
                || row.GetAttributeValue<EntityReference>(stamp.LookupAttribute)?.Id != stamp.RecordId
                || stamp.RecordId == pairId)
            {
                continue;
            }

            fields[stamp.LookupAttribute] = DBNull.Value;
        }

        return fields.Count > 0 ? fields : null;
    }

    /// <summary>
    /// Write a stamp only on the row version it was planned from. On a version conflict the row is planned again
    /// (<paramref name="planAgain"/>), <see cref="MaxWriteAttempts"/> tries in all; every other fault is reported at once.
    /// </summary>
    /// <returns>The last plan. <see cref="PlanKind.Write"/>: it is written. <see cref="PlanKind.NothingToWrite"/>: the row was found
    /// equal after a version conflict. Any other: the row is not written, and the report says why.</returns>
    private async Task<StampPlan> TryWriteAsync(
        string entity, Guid id, StampPlan plan, Func<Task<StampPlan>> planAgain, RestampReport report, CancellationToken ct)
    {
        Dictionary<string, object> fields;
        for (var attempt = 1; ; attempt++)
        {
            fields = plan.Fields!;
            if (CoreAncestorResolver.RowVersionOf(plan.Row!) is not { } version)
            {
                report.Fail(entity, id, "could not be re-stamped: its row version was not read");
                return new StampPlan(PlanKind.Failed);
            }

            try
            {
                await _entityService.UpdateIfRowVersionMatchesAsync(entity, id, version, fields, ct).ConfigureAwait(false);
                break;
            }
            catch (System.Data.DBConcurrencyException) when (attempt < MaxWriteAttempts)
            {
                // Planned again below.
            }
            catch (System.Data.DBConcurrencyException)
            {
                report.Fail(entity, id, $"could not be re-stamped: a version conflict on each of {MaxWriteAttempts} tries");
                return new StampPlan(PlanKind.Failed);
            }
            catch (Exception ex) when (!IsCallerCancellation(ex, ct))
            {
                // Reported, never thrown: the caller's own write stands and the reconciliation job repairs this child, unless its
                // table is held back there.
                report.Fail(entity, id, $"could not be re-stamped ({ex.GetType().Name})");
                return new StampPlan(PlanKind.Failed);
            }

            plan = await planAgain().ConfigureAwait(false);
            if (plan.Kind != PlanKind.Write)
            {
                return plan;
            }
        }

        report.Changed++;
        report.ChangedRecords.Add((entity, id));
        _logger.LogInformation(
            "{Prefix} Re-stamped {Entity} {Id}: {Columns}.",
            LogPrefix, entity, id, string.Join(", ", fields.Select(f =>
                $"{f.Key}={(f.Value is EntityReference r ? r.Id.ToString() : "(cleared)")}")));
        return plan;
    }

    /// <summary><see cref="ChildColumns"/> and the row version the stamp is written on.</summary>
    private static string[] VersionedChildColumns(string childTable, IReadOnlySet<string> host, bool withPairType) =>
        [.. ChildColumns(childTable, host, withPairType), CoreAncestorResolver.VersionNumberColumn];

    /// <summary>The columns a child row must carry to be classified and planned: sources, stamps, pair, parties.</summary>
    internal static string[] ChildColumns(string childTable, IReadOnlySet<string> host, bool withPairType)
    {
        var columns = new List<string>();
        columns.AddRange(CoreAncestorResolver.StampSourceColumns[childTable].Select(s => s.Column));
        columns.AddRange(CoreAncestorResolver.CoreAncestorLookups.Select(l => l.LookupAttribute));
        columns.Add(CoreAncestorResolver.RegardingRecordIdColumn);
        if (withPairType)
        {
            columns.Add(CoreAncestorResolver.RegardingRecordTypeColumn);
        }

        columns.AddRange(CoreAncestorResolver.PartyRegardingColumnNames(childTable));
        // fm task 056: the private-message reference columns, so a private message is seen (CoreAncestorResolver.IsPrivateMessage).
        columns.AddRange(Sprk.Bff.Api.Services.Communication.Access.PrivateContextColumns.PresentColumnsOf(childTable, host));
        return columns.Where(host.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>Every (child table, column) by which a record can be filed under <paramref name="intermediate"/>.</summary>
    internal static IReadOnlyList<(string ChildTable, string Column)> ChildColumnsOf(string intermediate) =>
        CoreAncestorResolver.StampSourceColumns
            .SelectMany(t => t.Value
                .Where(s => string.Equals(s.Intermediate, intermediate, StringComparison.OrdinalIgnoreCase))
                .Select(s => (t.Key, s.Column)))
            .ToArray();

    /// <summary>
    /// The <c>sprk_document</c> columns an <see cref="UpdateDocumentRequest"/> writes that can change the document's root
    /// (the request model's association lookups — <c>DataverseServiceClientImpl.UpdateDocumentAsync</c> maps them). The
    /// request cannot clear a lookup (a null property is skipped), so only a set value is a write.
    /// </summary>
    public static IReadOnlyList<string> DocumentColumnsWritten(UpdateDocumentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var columns = new List<string>(3);
        if (request.MatterLookup.HasValue) columns.Add("sprk_matter");
        if (request.ProjectLookup.HasValue) columns.Add("sprk_project");
        if (request.WorkAssignmentLookup.HasValue) columns.Add("sprk_workassignment");
        return columns;
    }

    /// <summary>
    /// The logical column names behind a write's keys: <c>sprk_Matter@odata.bind</c> → <c>sprk_matter</c>,
    /// <c>_sprk_matter_value</c> → <c>sprk_matter</c>, any case → lower.
    /// </summary>
    internal static IReadOnlySet<string> NormalizeColumns(IEnumerable<string> keys)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in keys)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            var name = key.Trim();
            var at = name.IndexOf('@');
            if (at >= 0)
            {
                name = name[..at];
            }

            if (name.StartsWith('_') && name.EndsWith("_value", StringComparison.OrdinalIgnoreCase))
            {
                name = name[1..^"_value".Length];
            }

            set.Add(name.ToLowerInvariant());
        }

        return set;
    }

    private void Log(RestampReport report, string context)
    {
        if (report.Failures.Count > 0 || report.Truncated)
        {
            _logger.LogWarning(
                "{Prefix} Cascade INCOMPLETE {Context}: examined={Examined} changed={Changed} skipped={Skipped} "
                + "failed={Failed} truncated={Truncated} notInstalledTables=[{NotInstalledTables}] [{Failures}]. The record's own write stands; the reconciliation "
                + "job repairs the rest, unless the table is held back there, and the storage resolver refuses a stale copy until then.",
                LogPrefix, context, report.Examined, report.Changed, report.Skipped, report.Failures.Count,
                report.Truncated, string.Join(",", report.NotInstalledTables), string.Join("; ", report.Failures.Select(f => $"{f.Entity} {f.Id}: {f.Reason}")));
        }
        else if (report.Changed > 0)
        {
            _logger.LogInformation(
                "{Prefix} Cascade {Context}: examined={Examined} changed={Changed} skipped={Skipped} notInstalledTables=[{NotInstalledTables}].",
                LogPrefix, context, report.Examined, report.Changed, report.Skipped, string.Join(",", report.NotInstalledTables));
        }
    }

    private static bool IsCallerCancellation(Exception ex, CancellationToken ct)
        => ex is OperationCanceledException && ct.IsCancellationRequested;
}

/// <summary>What one re-stamp operation did. A failure or truncation is never reported as "complete".</summary>
public sealed class RestampReport
{
    /// <summary>Child rows looked at.</summary>
    public int Examined { get; internal set; }

    /// <summary>Child rows whose stamp was written.</summary>
    public int Changed { get; internal set; }

    /// <summary>Rows not re-stamped because their stamp is not a copy this operation owns (or the row is gone).</summary>
    public int Skipped { get; internal set; }

    /// <summary>True when a bound stopped the cascade before every child was seen.</summary>
    public bool Truncated { get; internal set; }

    /// <summary>Rows (or scans, with an empty id) that failed: each one is left for the reconciliation job, unless its table is held
    /// back there.</summary>
    public List<RestampFailure> Failures { get; } = [];

    /// <summary>Child tables the cascade skipped because this environment does not have them
    /// (<see cref="DataverseSchemaFaults.IsMissingTableFault"/>): they hold no row, so this is not a failure.</summary>
    public SortedSet<string> NotInstalledTables { get; } = new(StringComparer.Ordinal);

    /// <summary>Every (entity, id) whose stamp was written.</summary>
    public HashSet<(string Entity, Guid Id)> ChangedRecords { get; } = [];

    /// <summary>Task 166: the records whose child tables were gone through and held no row filed under them. A record is not here
    /// when nothing was read for it (its write moved no stamp); ask <see cref="FoundNothingUnder"/>, which also needs every read
    /// to have succeeded.</summary>
    internal HashSet<(string Entity, Guid Id)> NothingListedUnder { get; } = [];

    /// <summary>Task 166: this re-stamp looked under the record, every read and write succeeded, and it found nothing there.</summary>
    internal bool FoundNothingUnder(string entity, Guid id) => Complete && NothingListedUnder.Contains((entity, id));

    /// <summary>True when every child was seen and every write succeeded.</summary>
    public bool Complete => Failures.Count == 0 && !Truncated;

    internal void Fail(string entity, Guid id, string reason) => Failures.Add(new RestampFailure(entity, id, reason));

    internal void Merge(RestampReport other)
    {
        Examined += other.Examined;
        Changed += other.Changed;
        Skipped += other.Skipped;
        Truncated |= other.Truncated;
        Failures.AddRange(other.Failures);
        NotInstalledTables.UnionWith(other.NotInstalledTables);
        ChangedRecords.UnionWith(other.ChangedRecords);
        NothingListedUnder.UnionWith(other.NothingListedUnder);
    }
}

/// <summary>One child (or one scan, when <see cref="Id"/> is empty) a re-stamp could not complete.</summary>
public sealed record RestampFailure(string Entity, Guid Id, string Reason);

/// <summary>What <see cref="CoreAncestorRestamper.FindClearedSourceAsync"/> found for a row filed under nothing.</summary>
internal enum ClearedSourceOutcome
{
    /// <summary>The row's pair names no intermediate it could have been filed under: nothing was cleared.</summary>
    NotAnOrphan,

    /// <summary>The pair names <see cref="ClearedSource.Intermediate"/>, which exists: its typed column was cleared.</summary>
    Found,

    /// <summary>The pair names a record no intermediate table holds any more (deleted): nothing to compare the copy with.</summary>
    Gone,

    /// <summary>Whether (or which) record the pair names could not be read: not guessed.</summary>
    Unreadable,
}

/// <summary>The outcome of <see cref="CoreAncestorRestamper.FindClearedSourceAsync"/>.</summary>
internal sealed record ClearedSource(ClearedSourceOutcome Outcome, string? Intermediate, Guid PairId, string? Error)
{
    public static readonly ClearedSource NotAnOrphan = new(ClearedSourceOutcome.NotAnOrphan, null, Guid.Empty, null);

    public static ClearedSource Found(string intermediate, Guid pairId) => new(ClearedSourceOutcome.Found, intermediate, pairId, null);

    public static ClearedSource Gone(Guid pairId) => new(ClearedSourceOutcome.Gone, null, pairId, null);

    public static ClearedSource Unreadable(Guid pairId, string error) => new(ClearedSourceOutcome.Unreadable, null, pairId, error);
}

/// <summary>
/// field-mapping-server-write-path-r1 task 017 (owner decision 2a): <see cref="CoreAncestorRestamper.PlanStampOfRowAsync"/>
/// could not derive the root of the row's source. <see cref="IsPermanent"/> and <see cref="RefusalKind"/> are the derivation's
/// own (<see cref="CoreAncestorResult.IsPermanent"/>, <see cref="CoreAncestorResult.RefusalKind"/>), so a create can refuse a
/// data condition (two roots, a source that does not exist) differently from a fault a retry may clear.
/// </summary>
/// <remarks>Component justification (CLAUDE.md §11): Existing — the planner threw a bare <see cref="InvalidOperationException"/>;
/// Extension — this derives from it, so every existing catch (Repair) is unchanged; Cost of doing nothing — the create could not
/// tell a 400 (the data will not change) from a 503 (try again).</remarks>
internal sealed class CoreAncestorStampUnderivableException(
    string message, bool isPermanent, CoreAncestorRefusalKind? refusalKind, Exception? fault = null)
    : InvalidOperationException(message, fault)
{
    /// <summary>True for a data condition a retry does not change.</summary>
    public bool IsPermanent { get; } = isPermanent;

    /// <summary>Why the derivation failed (<see cref="CoreAncestorRefusalKind.Transient"/> for a fault).</summary>
    public CoreAncestorRefusalKind? RefusalKind { get; } = refusalKind;
}
