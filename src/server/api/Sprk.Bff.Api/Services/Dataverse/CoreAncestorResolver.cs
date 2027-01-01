using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse.Models;

namespace Sprk.Bff.Api.Services.Dataverse;

/// <summary>
/// Derives the ultimate CORE-record ancestor of a regarding target so server-created child records carry
/// the same FR-26 stamp the client write path produces. The C# mirror of
/// <c>PolymorphicResolverService.deriveCoreAncestorStamps</c> in <c>@spaarke/ui-components</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this exists.</b> The evaluator's child-inheritance term is a set-membership test —
/// <c>child.sprk_regarding{core} ∈ {accessible core ids}</c> — and it can only read a lookup the child ROW
/// already carries; the <c>ScopeDimension</c> shape is a synchronous
/// <c>Func&lt;CallerPrincipal, IReadOnlySet&lt;Guid&gt;&gt;</c> with no Dataverse round-trip by design. So a
/// <c>todo → communication → matter</c> chain is inexpressible unless the ultimate core ancestor is
/// denormalized onto the child at write time. That denormalized stamp is what keeps every chain ONE hop,
/// which is why ADR-034's 1-hop cap holds here unamended.
/// </para>
/// <para>
/// <b>Client parity is the point.</b> FR-26 acceptance covers ALL chains, not just PCF-authored ones. If a
/// server writer skips the stamp, FR-27 inheritance silently under-grants for exactly those records — a
/// contact with Project access does not see server-filed emails on the project — and the one-time backfill
/// (task 053) would permanently miss them going forward. The taxonomy literals (in
/// <see cref="CoreAncestorTaxonomy"/>, which this class's members alias) are pinned by a test on BOTH sides so the two
/// implementations cannot drift.
/// </para>
/// <para>
/// <b>Two rules that are easy to get backwards.</b>
/// (1) Matter does NOT inherit from Project — both are CORE, and selecting a core target stamps only that
/// target. Inverting it hands every Project holder every Matter beneath it.
/// (2) Derivation is exactly one hop: it reads the target's own root columns and stops. Those columns are
/// either the target's own direct links or themselves FR-26 stamps written when the target was saved, which is
/// why one read suffices.
/// </para>
/// <para>
/// <b>Keeping the copy fresh (task 156, owner round 4 item 5 option b).</b> Because the stamp is a copy, it goes
/// stale when the intermediate it was copied from is re-filed. <see cref="CoreAncestorRestamper"/> re-stamps the
/// children in the same operation on every BFF re-file path, <c>CoreAncestorStampReconciliationJob</c> repairs
/// copies left stale by writes outside the BFF within one 5-minute cycle, unless the table is held back there, and
/// <c>RecordContainerResolver</c> compares a child's copy with its intermediate's LIVE root before trusting it (refusing
/// <c>container_ancestor_stale</c> on a mismatch). All three classify a row with <see cref="ClassifyStampSource"/>
/// over <see cref="StampSourceColumns"/> and <see cref="IntermediateRootColumns"/>.
/// </para>
/// <para>
/// <b>Placement (CLAUDE.md §10).</b> Lives in <c>Services/Dataverse/</c> rather than
/// <c>Services/Communication/</c> because it must serve every child-entity writer — todo, event, analysis,
/// document, invoice — not just the communication pipeline. Folding it into <c>ThreadResolver</c> would
/// couple those writers to the communication module. It adds no package, no endpoint, and no new interface
/// (ADR-010): reads go through the already-registered <see cref="IGenericEntityService"/>, and column
/// presence through a delegate seam rather than a fresh abstraction.
/// </para>
/// <para>
/// See <c>projects/unified-access-control-r2/notes/phase3-derivation-rules.md</c> for the rules table and
/// <c>notes/phase3-server-writers.md</c> for the writer inventory.
/// </para>
/// </remarks>
public sealed class CoreAncestorResolver
{
    // -------------------------------------------------------------------------
    // The stamp taxonomy and its pure logic live in Spaarke.Dataverse.CoreAncestorTaxonomy (data-onboarding task 015 slice
    // 4d-2), shared with the bulk-import derivation. The members below are those same instances under the names the BFF's
    // callers and guards use. Change a list THERE; there is no copy here.
    // -------------------------------------------------------------------------

    /// <inheritdoc cref="CoreAncestorTaxonomy.CoreRecordEntities"/>
    public static readonly IReadOnlyList<string> CoreRecordEntities = CoreAncestorTaxonomy.CoreRecordEntities;

    /// <inheritdoc cref="CoreAncestorTaxonomy.ChildRecordEntities"/>
    public static readonly IReadOnlyList<string> ChildRecordEntities = CoreAncestorTaxonomy.ChildRecordEntities;

    /// <inheritdoc cref="CoreAncestorTaxonomy.CoreAncestorLookups"/>
    public static readonly IReadOnlyList<(string EntityType, string LookupAttribute)> CoreAncestorLookups =
        CoreAncestorTaxonomy.CoreAncestorLookups;

    /// <inheritdoc cref="CoreAncestorTaxonomy.IntermediateRootColumns"/>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<(string Column, string RootEntity)>> IntermediateRootColumns =
        CoreAncestorTaxonomy.IntermediateRootColumns;

    /// <inheritdoc cref="CoreAncestorTaxonomy.StampSourceColumns"/>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<(string Column, string Intermediate)>> StampSourceColumns =
        CoreAncestorTaxonomy.StampSourceColumns;

    /// <inheritdoc cref="CoreAncestorTaxonomy.SingleRootIntermediates"/>
    internal static readonly IReadOnlySet<string> SingleRootIntermediates = CoreAncestorTaxonomy.SingleRootIntermediates;

    /// <inheritdoc cref="CoreAncestorTaxonomy.PartyRegardingColumns"/>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<(string Column, string Target)>> PartyRegardingColumns =
        CoreAncestorTaxonomy.PartyRegardingColumns;

    /// <inheritdoc cref="CoreAncestorTaxonomy.StampedOutsideAccessTaxonomy"/>
    public static readonly IReadOnlyList<string> StampedOutsideAccessTaxonomy = CoreAncestorTaxonomy.StampedOutsideAccessTaxonomy;

    /// <inheritdoc cref="CoreAncestorTaxonomy.StampedOutsideAccessTaxonomyReason"/>
    public const string StampedOutsideAccessTaxonomyReason = CoreAncestorTaxonomy.StampedOutsideAccessTaxonomyReason;

    /// <inheritdoc cref="CoreAncestorTaxonomy.IsStampedOutsideAccessTaxonomy(string)"/>
    public static bool IsStampedOutsideAccessTaxonomy(string entityLogicalName) =>
        CoreAncestorTaxonomy.IsStampedOutsideAccessTaxonomy(entityLogicalName);

    /// <inheritdoc cref="CoreAncestorTaxonomy.PartyRegardingColumnNames(string)"/>
    public static IReadOnlyList<string> PartyRegardingColumnNames(string entity) =>
        CoreAncestorTaxonomy.PartyRegardingColumnNames(entity);

    /// <inheritdoc cref="CoreAncestorTaxonomy.RegardingRecordIdColumn"/>
    public const string RegardingRecordIdColumn = CoreAncestorTaxonomy.RegardingRecordIdColumn;

    /// <inheritdoc cref="CoreAncestorTaxonomy.RegardingRecordTypeColumn"/>
    public const string RegardingRecordTypeColumn = CoreAncestorTaxonomy.RegardingRecordTypeColumn;

    /// <inheritdoc cref="CoreAncestorTaxonomy.IsStampedChildEntity(string)"/>
    public static bool IsStampedChildEntity(string entityLogicalName) =>
        CoreAncestorTaxonomy.IsStampedChildEntity(entityLogicalName);

    /// <inheritdoc cref="CoreAncestorTaxonomy.CoreCopyColumns"/>
    public static readonly IReadOnlyDictionary<string, (string Column, string Core)> CoreCopyColumns =
        CoreAncestorTaxonomy.CoreCopyColumns;

    /// <inheritdoc cref="CoreAncestorTaxonomy.RootRequiredIntermediates"/>
    public static readonly IReadOnlySet<string> RootRequiredIntermediates = CoreAncestorTaxonomy.RootRequiredIntermediates;

    /// <inheritdoc cref="CoreAncestorTaxonomy.IsCreateStamped(string)"/>
    public static bool IsCreateStamped(string entityLogicalName) =>
        CoreAncestorTaxonomy.IsCreateStamped(entityLogicalName);

    /// <inheritdoc cref="CoreAncestorTaxonomy.IsStampSourceEntity(string)"/>
    public static bool IsStampSourceEntity(string entityLogicalName) =>
        CoreAncestorTaxonomy.IsStampSourceEntity(entityLogicalName);

    /// <inheritdoc cref="CoreAncestorTaxonomy.CarriableRootTypes(string)"/>
    public static IReadOnlySet<string> CarriableRootTypes(string intermediate) =>
        CoreAncestorTaxonomy.CarriableRootTypes(intermediate);

    /// <inheritdoc cref="CoreAncestorTaxonomy.StampColumnFor(string)"/>
    public static string StampColumnFor(string rootEntity) => CoreAncestorTaxonomy.StampColumnFor(rootEntity);

    /// <inheritdoc cref="CoreAncestorTaxonomy.ClassifyStampSource(string, Entity, IEnumerable{string})"/>
    public static StampSourceDecision ClassifyStampSource(
        string childEntity, Entity row, IEnumerable<string>? partyRegardingColumns = null) =>
        CoreAncestorTaxonomy.ClassifyStampSource(childEntity, row, partyRegardingColumns);

    /// <inheritdoc cref="CoreAncestorTaxonomy.IsPrivateMessage(string, Entity)"/>
    internal static bool IsPrivateMessage(string entityLogicalName, Entity row) =>
        CoreAncestorTaxonomy.IsPrivateMessage(entityLogicalName, row);

    /// <inheritdoc cref="CoreAncestorTaxonomy.IsCoreRecordEntity(string)"/>
    public static bool IsCoreRecordEntity(string entityLogicalName) =>
        CoreAncestorTaxonomy.IsCoreRecordEntity(entityLogicalName);

    /// <inheritdoc cref="CoreAncestorTaxonomy.IsChildRecordEntity(string)"/>
    public static bool IsChildRecordEntity(string entityLogicalName) =>
        CoreAncestorTaxonomy.IsChildRecordEntity(entityLogicalName);


    /// <summary>
    /// Reports which of an entity's columns exist. The test seam for column presence — a delegate rather than
    /// a new interface (ADR-010). Production supplies <see cref="FromMetadata"/>, which is backed by the
    /// already-registered, 6h-cached <see cref="MetadataService"/>.
    /// </summary>
    public delegate Task<IReadOnlySet<string>> EntityColumnProbe(string entityLogicalName, CancellationToken ct);

    private readonly IGenericEntityService _entityService;
    private readonly EntityColumnProbe _columnProbe;
    private readonly ILogger<CoreAncestorResolver> _logger;

    public CoreAncestorResolver(
        IGenericEntityService entityService,
        EntityColumnProbe columnProbe,
        ILogger<CoreAncestorResolver> logger)
    {
        _entityService = entityService ?? throw new ArgumentNullException(nameof(entityService));
        _columnProbe = columnProbe ?? throw new ArgumentNullException(nameof(columnProbe));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The columns that exist on <paramref name="entityLogicalName"/>, from the same (6h-cached) probe derivation uses.
    /// For <see cref="CoreAncestorRestamper"/>, which must never select or write a column the table lacks. A failure
    /// PROPAGATES (fail closed — an unknown column set is not an empty one).
    /// </summary>
    internal Task<IReadOnlySet<string>> ProbeColumnsAsync(string entityLogicalName, CancellationToken ct)
        => _columnProbe(entityLogicalName, ct);

    /// <summary>
    /// The CORE record table a <c>sprk_recordtype_ref</c> catalog row names (<c>sprk_recordlogicalname</c>), for a row that stores
    /// its core as a pair (<c>sprk_corerecordtype</c> + <c>sprk_corerecordid</c>: a Signal, a Decision Record). <c>null</c> when the
    /// row names a table that is not one of <see cref="CoreRecordEntities"/>. The catalog is configuration, read with the BFF's own
    /// client. A fault (a missing row included) propagates: each caller maps it to its own contract.
    /// </summary>
    public static async Task<string?> CoreTableOfRecordTypeAsync(
        IGenericEntityService entityService, Guid recordTypeRefId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entityService);
        var row = await entityService.RetrieveAsync("sprk_recordtype_ref", recordTypeRefId, ["sprk_recordlogicalname"], ct)
            .ConfigureAwait(false);
        var table = row.GetAttributeValue<string>("sprk_recordlogicalname")?.Trim().ToLowerInvariant();
        return table is not null && CoreRecordEntities.Contains(table, StringComparer.Ordinal) ? table : null;
    }

    /// <summary>
    /// Build an <see cref="EntityColumnProbe"/> backed by <see cref="MetadataService"/>. A metadata failure
    /// surfaces as an exception so the caller fails closed rather than reading an empty column set and
    /// concluding "no ancestor".
    /// </summary>
    public static EntityColumnProbe FromMetadata(MetadataService metadataService)
    {
        ArgumentNullException.ThrowIfNull(metadataService);
        return async (entityLogicalName, ct) =>
        {
            EntityMetadataDto meta = await metadataService.GetMetadataAsync(entityLogicalName, ct).ConfigureAwait(false);
            return new HashSet<string>(
                meta.Attributes.Select(a => a.LogicalName),
                StringComparer.OrdinalIgnoreCase);
        };
    }

    /// <summary>
    /// Resolve the CORE-record ancestor stamp(s) for a regarding target.
    /// </summary>
    /// <remarks>
    /// <para>
    /// CORE target → the target itself, with no read at all. INTERMEDIATE target (<see cref="IntermediateRootColumns"/>:
    /// the child taxonomy plus agreement, budget and report card, task 156) → ONE read of the target's own root
    /// columns, then stop (ADR-034: no recursion, no grandparent walk). Anything else →
    /// <see cref="CoreAncestorStatus.Unclassified"/>.
    /// </para>
    /// <para>
    /// <b>Fail closed (NFR-01).</b> A read or metadata failure returns <see cref="CoreAncestorStatus.Error"/>;
    /// callers MUST fail the operation (or queue a retry per their existing error contract) rather than create
    /// a child that silently carries no inherited access. This method does not throw — the status is the
    /// contract, so a caller cannot accidentally swallow the failure in a broad catch.
    /// </para>
    /// <para>
    /// <see cref="CoreAncestorStatus.NoAncestor"/> and <see cref="CoreAncestorStatus.Error"/> are kept
    /// DISTINCT on purpose: "this record inherits nothing" (a legitimate orphan) and "we could not find out"
    /// must never share a branch.
    /// </para>
    /// </remarks>
    /// <param name="targetEntityLogicalName">The regarding target (the intermediate or core record) to derive for.</param>
    /// <param name="targetRecordId">The target's id.</param>
    /// <param name="ct">Cancellation.</param>
    /// <param name="intent">
    /// What the caller does with the answer (GitHub #2002). Defaults to <see cref="CoreAncestorIntent.Write"/>: a record is
    /// written against the target, so a target with no root is logged at Warning because that record will inherit no access.
    /// A caller that only READS the answer (a scan, a report, a preview that writes nothing against the target) passes
    /// <see cref="CoreAncestorIntent.ReadOnly"/>, which logs that same condition at Debug. The intent changes only that log
    /// level, never the status, the stamps or any other branch.
    /// </param>
    public async Task<CoreAncestorResult> ResolveStampsAsync(
        string targetEntityLogicalName,
        Guid targetRecordId,
        CancellationToken ct = default,
        CoreAncestorIntent intent = CoreAncestorIntent.Write) =>
        // Ontology task 042 (uac-r2 re-check F1): the result records the target it was derived for, so a caller that hands it back to
        // StampAsync can only have it reused for the SAME target. Set here, in the one public derivation, and once more by
        // DecisionRecordWriter, which files a budget revision with the answer of its budget.
        (await DeriveStampsAsync(targetEntityLogicalName, targetRecordId, ct, intent).ConfigureAwait(false))
            with
        { For = (targetEntityLogicalName, targetRecordId) };

    private async Task<CoreAncestorResult> DeriveStampsAsync(
        string targetEntityLogicalName,
        Guid targetRecordId,
        CancellationToken ct,
        CoreAncestorIntent intent)
    {
        if (string.IsNullOrWhiteSpace(targetEntityLogicalName))
        {
            return CoreAncestorResult.Failed("Target entity logical name is required.");
        }

        if (targetRecordId == Guid.Empty)
        {
            // Guid.Empty would silently match nothing and read as "no ancestor". Refuse it explicitly —
            // the same fail-closed-by-construction posture as DataverseImpersonation.
            return CoreAncestorResult.Failed(
                $"Target record id for '{targetEntityLogicalName}' is Guid.Empty; refusing to derive an ancestor.");
        }

        // --- CORE target: the target IS the ancestor. Its own parent associations are NOT ancestors —
        //     a Matter associated to a Project does not inherit from it (design.md §4.3). No read.
        if (IsCoreRecordEntity(targetEntityLogicalName))
        {
            var lookup = CoreAncestorLookups
                .First(c => string.Equals(c.EntityType, targetEntityLogicalName, StringComparison.OrdinalIgnoreCase));
            return new CoreAncestorResult(
                CoreAncestorStatus.CoreTarget,
                [new CoreAncestorStamp(lookup.EntityType, lookup.LookupAttribute, targetRecordId)],
                null);
        }

        // --- Neither core nor an intermediate with known root columns: no ancestor concept applies. Not an error.
        //     (Task 156: the intermediates are every type in IntermediateRootColumns — the child taxonomy plus
        //     agreement, budget and report card — not only ChildRecordEntities.)
        if (!IntermediateRootColumns.TryGetValue(targetEntityLogicalName, out var rootColumns))
        {
            return new CoreAncestorResult(CoreAncestorStatus.Unclassified, [], null);
        }

        // --- INTERMEDIATE target: read ITS root columns. This is the single hop.
        IReadOnlySet<string> columns;
        try
        {
            columns = await _columnProbe(targetEntityLogicalName, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // An empty column set is indistinguishable from "metadata unavailable", and guessing the
            // optimistic branch would write an unstamped child. Fail closed.
            _logger.LogError(ex,
                "Core-ancestor column probe failed for child target {Entity}; failing closed per NFR-01.",
                targetEntityLogicalName);
            return CoreAncestorResult.Failed(
                $"Could not read metadata for child target '{targetEntityLogicalName}': {ex.GetType().Name}");
        }

        var applicable = rootColumns
            .Where(c => columns.Contains(c.Column))
            .ToList();

        if (applicable.Count == 0)
        {
            // Carries none of its root columns in this org — its chain is already broken upstream.
            _logger.LogWarning(
                "Child target {Entity} has none of its root columns ({Lookups}); no stamp can be derived.",
                targetEntityLogicalName,
                string.Join(", ", rootColumns.Select(c => c.Column)));
            return new CoreAncestorResult(CoreAncestorStatus.NoAncestor, [], null);
        }

        Entity row;
        try
        {
            // fm task 056: with the private-message reference columns the target has, so a private message derives no ancestor.
            row = await _entityService
                .RetrieveAsync(
                    targetEntityLogicalName,
                    targetRecordId,
                    applicable.Select(c => c.Column)
                        .Concat(Sprk.Bff.Api.Services.Communication.Access.PrivateContextColumns.PresentColumnsOf(targetEntityLogicalName, columns))
                        .ToArray(),
                    ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Core-ancestor read failed for {Entity}({Id}); failing closed per NFR-01.",
                targetEntityLogicalName, targetRecordId);
            var failure = $"Failed to read core-ancestor lookups from {targetEntityLogicalName}({targetRecordId}): {ex.GetType().Name}";
            // Ontology task 142: a target that does not exist is a data condition, not a fault (still Error, still no write).
            return IsRecordNotFound(ex)
                ? CoreAncestorResult.Refused(failure, CoreAncestorRefusalKind.NotFound)
                : CoreAncestorResult.Failed(failure) with { Fault = ex };
        }

        if (row is null)
        {
            return CoreAncestorResult.Refused(
                $"Core-ancestor read returned no row for {targetEntityLogicalName}({targetRecordId}).",
                CoreAncestorRefusalKind.NotFound);
        }

        // The decisions on the row, in their order, are CoreAncestorTaxonomy's (no I/O there); this maps each to the result and logs it.
        var derivation = CoreAncestorTaxonomy.DeriveStampsFromRow(targetEntityLogicalName, applicable, row);
        switch (derivation.Kind)
        {
            case CoreAncestorRowKind.PrivateMessage:
                // fm task 056: a private message holds no filing, so a record filed under it outside the BFF reaches no core record.
                _logger.LogWarning(
                    "{Entity}({Id}) is a private message: it is never filed, so it has no core ancestor and nothing is derived from it.",
                    targetEntityLogicalName, targetRecordId);
                return new CoreAncestorResult(CoreAncestorStatus.NoAncestor, [], null);

            case CoreAncestorRowKind.ConflictingRoot:
                var (rootEntity, first, second) = derivation.Conflict!;
                _logger.LogError(
                    "{Entity}({Id}) names two different {Root} records ({First}, {Second}); refusing to derive a stamp.",
                    targetEntityLogicalName, targetRecordId, rootEntity, first, second);
                return CoreAncestorResult.Refused(
                    $"{targetEntityLogicalName}({targetRecordId}) names two different {rootEntity} records, so its "
                    + "root cannot be determined.",
                    CoreAncestorRefusalKind.MultipleRoots);

            case CoreAncestorRowKind.NoStamp:
                // GitHub #2002: "a record written against it will inherit no access" is true only when one is written. A read-only
                // resolution (a reconciliation scan) writes nothing against the target, so it is a Debug line, not a Warning.
                _logger.Log(
                    intent == CoreAncestorIntent.ReadOnly ? LogLevel.Debug : LogLevel.Warning,
                    "Child target {Entity}({Id}) carries no core-ancestor stamp; a record written against it will inherit no access.",
                    targetEntityLogicalName, targetRecordId);
                return new CoreAncestorResult(CoreAncestorStatus.NoAncestor, [], null);

            case CoreAncestorRowKind.MoreThanOneRoot:
                // ebilling-r1 task 026 (FR-05, D-94): a line names exactly one core record. Two is not a choice this resolver makes.
                _logger.LogError(
                    "{Entity}({Id}) names {Count} core records ({Roots}); FR-05 allows one, so no stamp is derived.",
                    targetEntityLogicalName, targetRecordId, derivation.Stamps.Count,
                    string.Join(", ", derivation.Stamps.Select(s => s.EntityType)));
                return CoreAncestorResult.Refused(
                    $"{targetEntityLogicalName}({targetRecordId}) names more than one core record, so its root cannot be determined.",
                    CoreAncestorRefusalKind.MultipleRoots);

            case CoreAncestorRowKind.Derived:
                return new CoreAncestorResult(CoreAncestorStatus.Derived, derivation.Stamps, null);

            default:
                // Unreachable today: a row outcome added without its mapping here fails closed (NFR-01).
                return CoreAncestorResult.Failed(
                    $"{targetEntityLogicalName}({targetRecordId}) gave an unmapped row outcome '{derivation.Kind}'.");
        }
    }

    /// <summary>
    /// ebilling-r1 task 013 (FR-05, D-75): the core record a STORED invoice-family row regards, read from the row's OWN
    /// core-record lookups (<see cref="InvoiceFamilyCoreRecordGuard.ColumnsToRead"/>) and decided by
    /// <see cref="InvoiceFamilyCoreRecordGuard.Check(string, Func{string, object?})"/>: exactly one, or a refusal.
    /// </summary>
    /// <remarks>
    /// <para><b>D-75.</b> A line (<c>sprk_billingevent</c>) is never resolved through its <c>sprk_invoice</c>: that column is
    /// not read, and a line with no core lookup of its own is refused. A line may in future not belong to exactly one
    /// invoice.</para>
    /// <para><b>Fail closed (NFR-01).</b> A metadata failure, a table missing one of its lookup columns in this
    /// environment (the "exactly one" rule cannot be checked on a partial read) or a read failure is
    /// <see cref="InvoiceFamilyCoreRecordGuard.ReadFailedCode"/> — never <see cref="InvoiceFamilyCoreRecordGuard.NoCoreRecordCode"/>.
    /// A row that does not exist is <see cref="InvoiceFamilyCoreRecordGuard.RecordNotFoundCode"/>. Does not throw.</para>
    /// <para>This is NOT <see cref="ResolveStampsAsync"/>: it answers "which core record does this row name" for the family's
    /// own writers and readers (tasks 026, 049, 100), and changes no stamp topology.</para>
    /// </remarks>
    public async Task<InvoiceFamilyCoreRecord> ResolveInvoiceFamilyCoreRecordAsync(
        string entityLogicalName, Guid recordId, CancellationToken ct = default)
    {
        var entity = entityLogicalName?.Trim().ToLowerInvariant() ?? string.Empty;
        var columns = InvoiceFamilyCoreRecordGuard.ColumnsToRead(entity);
        if (columns is null)
        {
            return InvoiceFamilyCoreRecord.Refused(entity, InvoiceFamilyCoreRecordGuard.UnknownEntityCode,
                $"'{entity}' is not an invoice-family table.");
        }

        if (recordId == Guid.Empty)
        {
            return InvoiceFamilyCoreRecord.Refused(entity, InvoiceFamilyCoreRecordGuard.ReadFailedCode,
                $"The {entity} id is Guid.Empty; refusing to derive its core record.");
        }

        Entity? row;
        try
        {
            var present = await _columnProbe(entity, ct).ConfigureAwait(false);
            var missing = columns.Where(c => !present.Contains(c)).ToList();
            if (missing.Count > 0)
            {
                _logger.LogError(
                    "{Entity} lacks its core-record lookup column(s) {Columns} in this environment; refusing to derive its core record.",
                    entity, string.Join(", ", missing));
                return InvoiceFamilyCoreRecord.Refused(entity, InvoiceFamilyCoreRecordGuard.ReadFailedCode,
                    $"{entity} lacks {string.Join(", ", missing)} in this environment, so its core record cannot be checked.");
            }

            row = await _entityService.RetrieveAsync(entity, recordId, columns.ToArray(), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            if (IsRecordNotFound(ex))
            {
                return InvoiceFamilyCoreRecord.Refused(entity, InvoiceFamilyCoreRecordGuard.RecordNotFoundCode,
                    $"{entity}({recordId:D}) does not exist.");
            }

            _logger.LogError(ex, "Reading the core-record lookups of {Entity}({Id}) failed; failing closed per NFR-01.",
                entity, recordId);
            return InvoiceFamilyCoreRecord.Refused(entity, InvoiceFamilyCoreRecordGuard.ReadFailedCode,
                $"The core-record lookups of {entity}({recordId:D}) could not be read: {ex.Message}");
        }

        if (row is null)
        {
            return InvoiceFamilyCoreRecord.Refused(entity, InvoiceFamilyCoreRecordGuard.RecordNotFoundCode,
                $"{entity}({recordId:D}) does not exist.");
        }

        return InvoiceFamilyCoreRecordGuard.Check(entity, column => row.Attributes.TryGetValue(column, out var value) ? value : null);
    }

    /// <summary>A read that failed because the row does not exist (<c>0x80040217</c> anywhere in the chain).</summary>
    private static bool IsRecordNotFound(Exception ex)
        => Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.IsRecordNotFoundInChain(ex);

    /// <summary>
    /// Apply derived ancestor stamps to a child entity being written, skipping any the host cannot store.
    /// </summary>
    /// <remarks>
    /// A derived ancestor the host has no column for (a child entity lacking the matching
    /// <c>sprk_regarding{core}</c> column — e.g. <c>sprk_invoice</c>, which carries only
    /// <c>sprk_regardingworkassignment</c> (ebilling-r1 task 012); the earlier
    /// example, <c>sprk_todo</c> lacking <c>sprk_regardingservicerequest</c>, was stale as of live metadata on
    /// 2026-10-01) is a genuine hole in child inheritance. It is
    /// RETURNED as <c>unstampable</c> and logged, never silently dropped: it is a schema finding for the owner,
    /// not a runtime condition to paper over.
    /// </remarks>
    /// <param name="child">The child entity being built (mutated in place).</param>
    /// <param name="result">Output of <see cref="ResolveStampsAsync"/>.</param>
    /// <param name="hostColumns">Columns that exist on the host entity (from the same probe).</param>
    /// <param name="skipEntityType">The directly-bound target, whose lookup the caller already wrote.</param>
    /// <returns>Lookup attributes that could not be stamped because the host lacks the column.</returns>
    public IReadOnlyList<string> ApplyStamps(
        Entity child,
        CoreAncestorResult result,
        IReadOnlySet<string> hostColumns,
        string? skipEntityType = null)
    {
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(hostColumns);

        var unstampable = CoreAncestorStamps.Apply(
            result.Stamps, hostColumns, skipEntityType, (column, reference) => child[column] = reference);
        return LogUnstampable(unstampable, child.LogicalName);
    }

    /// <summary>
    /// Apply derived ancestor stamps to a field dictionary being written, skipping any the host cannot store.
    /// The <c>Dictionary&lt;string, object&gt;</c> shape used by
    /// <see cref="IGenericEntityService.UpdateAsync(string, Guid, Dictionary{string, object}, CancellationToken)"/>.
    /// </summary>
    /// <returns>Lookup attributes that could not be stamped because the host lacks the column.</returns>
    public IReadOnlyList<string> ApplyStamps(
        IDictionary<string, object> fields,
        string hostEntityLogicalName,
        CoreAncestorResult result,
        IReadOnlySet<string> hostColumns,
        string? skipEntityType = null)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(hostColumns);

        var unstampable = CoreAncestorStamps.Apply(
            result.Stamps, hostColumns, skipEntityType, (column, reference) => fields[column] = reference);
        return LogUnstampable(unstampable, hostEntityLogicalName);
    }

    /// <summary>
    /// Log each stamp the host cannot store (an FR-26 gap, a schema finding for the owner) and return their lookup columns.
    /// The stamp rule itself is <see cref="CoreAncestorStamps.Apply"/> in <c>Spaarke.Dataverse</c>, shared with the
    /// onboarding bulk path (spaarke-data-onboarding-r1 task 015 step 3).
    /// </summary>
    private IReadOnlyList<string> LogUnstampable(IReadOnlyList<CoreAncestorStamp> unstampable, string host)
    {
        var columns = new List<string>(unstampable.Count);
        foreach (var stamp in unstampable)
        {
            columns.Add(stamp.LookupAttribute);
            _logger.LogWarning(
                "Derived core ancestor {Entity}({Id}) cannot be stamped on {Host}: no '{Lookup}' column. " +
                "This record will NOT inherit that ancestor's access (FR-26 gap).",
                stamp.EntityType, stamp.RecordId, host, stamp.LookupAttribute);
        }

        return columns;
    }

    // -------------------------------------------------------------------------
    // The single call a converged writer makes.
    //
    // Derivation + host-column probe + application are ONE operation because every writer that split
    // them would have to re-implement the same three failure branches, and one of them forgetting the
    // Succeeded check is a silent under-grant. The outcome record is the contract: a writer that
    // ignores it does not compile away the check, it fails review visibly.
    // -------------------------------------------------------------------------

    /// <summary>
    /// Derive the target's core-record ancestors and stamp them onto the child <see cref="Entity"/> being
    /// written. The host entity is taken from <see cref="Entity.LogicalName"/>.
    /// </summary>
    /// <remarks>
    /// Call this AFTER the writer has bound its own typed regarding lookup: the directly-bound target is
    /// skipped (it is already written), and applying stamps last means an earlier pre-clear cannot null
    /// them — the same ordering the client's <c>buildRegardingSelectionPayload</c> enforces.
    /// <para>
    /// <b>Fail closed (NFR-01).</b> Inspect <see cref="CoreAncestorStampOutcome.Succeeded"/> and abort the
    /// write per the writer's own error contract when it is false. Never create the child anyway.
    /// </para>
    /// </remarks>
    public async Task<CoreAncestorStampOutcome> StampAsync(
        Entity child,
        string targetEntityLogicalName,
        Guid targetRecordId,
        CancellationToken ct = default,
        CoreAncestorResult? alreadyDerived = null)
    {
        ArgumentNullException.ThrowIfNull(child);

        var (result, hostColumns, failure) =
            await DeriveAndProbeAsync(child.LogicalName, targetEntityLogicalName, targetRecordId, ct, alreadyDerived)
                .ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var unstampable = ApplyStamps(child, result!, hostColumns!, skipEntityType: targetEntityLogicalName);

        // Task 173 (owner round 81): the inherited Access Permission rides the same payload, from every filing parent the
        // payload now names (the target, its stamps, and any carrier the writer set) — never Standard by default.
        var inherited = await InheritedAccessPermissionAsync(
            child.LogicalName,
            ParentLineage.ParentsIn(child.LogicalName, c => child.GetAttributeValue<EntityReference>(c)),
            targetEntityLogicalName, targetRecordId, ct, self: child.Id).ConfigureAwait(false);
        if (inherited is { } level)
        {
            child[InheritedAccessPermission.Column] = new OptionSetValue(level);
        }

        return new CoreAncestorStampOutcome(result!.Status, result.Stamps, unstampable, null)
        {
            InheritedAccessPermission = inherited,
        };
    }

    /// <summary>
    /// Dictionary-shaped sibling of <see cref="StampAsync(Entity, string, Guid, CancellationToken)"/> for
    /// writers that build an update payload rather than an <see cref="Entity"/>.
    /// </summary>
    public async Task<CoreAncestorStampOutcome> StampAsync(
        IDictionary<string, object> fields,
        string hostEntityLogicalName,
        string targetEntityLogicalName,
        Guid targetRecordId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fields);

        var (result, hostColumns, failure) =
            await DeriveAndProbeAsync(hostEntityLogicalName, targetEntityLogicalName, targetRecordId, ct)
                .ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var unstampable = ApplyStamps(
            fields, hostEntityLogicalName, result!, hostColumns!, skipEntityType: targetEntityLogicalName);

        // Task 173 (owner round 81): see the Entity overload.
        var inherited = await InheritedAccessPermissionAsync(
            hostEntityLogicalName,
            ParentLineage.ParentsIn(hostEntityLogicalName, c => fields.TryGetValue(c, out var v) ? v as EntityReference : null),
            targetEntityLogicalName, targetRecordId, ct).ConfigureAwait(false);
        if (inherited is { } level)
        {
            fields[InheritedAccessPermission.Column] = new OptionSetValue(level);
        }

        return new CoreAncestorStampOutcome(result!.Status, result.Stamps, unstampable, null)
        {
            InheritedAccessPermission = inherited,
        };
    }

    /// <summary>
    /// Derive the ancestors WITHOUT applying them — for writers whose payload is not an
    /// <see cref="Entity"/> or a dictionary (e.g. a hand-written JSON body). The caller emits each
    /// returned stamp in its own payload shape and must honour the same fail-closed contract.
    /// </summary>
    /// <param name="hostEntityLogicalName">Host entity, used only to report unstampable ancestors.</param>
    public async Task<CoreAncestorStampOutcome> DeriveForHostAsync(
        string hostEntityLogicalName,
        string targetEntityLogicalName,
        Guid targetRecordId,
        CancellationToken ct = default)
    {
        var (result, hostColumns, failure) =
            await DeriveAndProbeAsync(hostEntityLogicalName, targetEntityLogicalName, targetRecordId, ct)
                .ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        // The same stamp rule as ApplyStamps (CoreAncestorStamps.Apply); the target is already bound by the caller, and the
        // stamps it keeps are collected for the caller to emit instead of being written here.
        var stampable = new List<CoreAncestorStamp>();
        var unstampable = LogUnstampable(
            CoreAncestorStamps.Apply(
                result!.Stamps, hostColumns!, targetEntityLogicalName,
                (column, reference) => stampable.Add(new CoreAncestorStamp(reference.LogicalName, column, reference.Id))),
            hostEntityLogicalName);

        // Task 173 (owner round 81): the caller emits it in its own payload shape, as it emits the stamps.
        var inherited = await InheritedAccessPermissionAsync(
            hostEntityLogicalName,
            stampable.Select(s => (s.EntityType, s.RecordId)).ToList(),
            targetEntityLogicalName, targetRecordId, ct).ConfigureAwait(false);

        return new CoreAncestorStampOutcome(result.Status, stampable, unstampable, null)
        {
            InheritedAccessPermission = inherited,
        };
    }

    /// <summary>
    /// Task 173 (owner round 81): the Access Permission a row of <paramref name="hostEntityLogicalName"/> filed under
    /// <paramref name="parents"/> takes from them (<see cref="InheritedAccessPermission"/>), or <see langword="null"/> when
    /// it takes none — the host is not one of the four tables or lacks the column, the row names no parent (its own value
    /// stands), or the parents could not be read (logged as a warning; nothing is written, and the reconcile job corrects
    /// it within its cycle). Never throws (cancellation aside): on To Do, Event and Communication the value is display only,
    /// so it never fails a write. A document gets none (task 189's fence, see <c>InheritedAccessPermissionAsync</c>).
    /// </summary>
    /// <remarks>
    /// For a writer that UPDATES an existing row with a field dictionary it did not hand to
    /// <see cref="StampAsync(IDictionary{string, object}, string, string, Guid, CancellationToken)"/> (the inbound association
    /// engine, which adds regarding lookups and never clears one). The row's parents are what it holds AFTER the update: each
    /// filing lookup from <paramref name="fields"/> when the update writes it, otherwise as stored on
    /// <paramref name="existingRowId"/> — so an added parent never hides one the row already has.
    /// </remarks>
    public async Task<int?> ResolveInheritedAccessPermissionAsync(
        string hostEntityLogicalName, IReadOnlyDictionary<string, object> fields, Guid existingRowId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if (!InheritedAccessPermission.AppliesTo(hostEntityLogicalName)
            || InheritedAccessPermission.RecordsOwnNarrowing(hostEntityLogicalName))
            return null; // task 189's fence (#4311: communications too): no value from here, and no read of the row

        Entity? stored = null;
        if (existingRowId != Guid.Empty)
        {
            try
            {
                // No read when the value could not be written anyway (the environment lacks the column).
                if (!(await _columnProbe(hostEntityLogicalName, ct).ConfigureAwait(false)).Contains(InheritedAccessPermission.Column))
                    return null;

                var walk = new ParentLineageWalk(_entityService, _columnProbe, []);
                var columns = await walk.FilingLookupsOfAsync(hostEntityLogicalName, ct).ConfigureAwait(false);
                stored = columns.Count == 0
                    ? new Entity(hostEntityLogicalName, existingRowId)
                    : await _entityService.RetrieveAsync(hostEntityLogicalName, existingRowId, columns.ToArray(), ct)
                        .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex,
                    "[INHERITED-ACCESS-PERMISSION] {Host} {Id}'s stored filing could not be read; its inherited Access " +
                    "Permission is not written here, and the secure-child reconciliation job corrects it within its cycle.",
                    hostEntityLogicalName, existingRowId);
                return null;
            }
        }

        var parents = ParentLineage.ParentsIn(hostEntityLogicalName, column =>
            fields.TryGetValue(column, out var value) ? value as EntityReference : stored?.GetAttributeValue<EntityReference>(column));
        return await InheritedAccessPermissionAsync(hostEntityLogicalName, parents, null, Guid.Empty, ct, self: existingRowId)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// field-mapping-server-write-path-r1 task 022b: what the parents named in <paramref name="fields"/> give a NEW row of
    /// <paramref name="hostEntityLogicalName"/> (To Do, Event, Communication), with the three states kept apart:
    /// <see cref="ParentTopsStatus.NoParent"/> (no parent), <see cref="ParentTopsStatus.Found"/> with the value (every parent
    /// read), or <see cref="ParentTopsStatus.Undetermined"/> (a parent that cannot be read, a fault, a host without the column).
    /// The same answer <see cref="ResolveInheritedAccessPermissionAsync"/> collapses to a value; a document gets none here
    /// (the fence: <see cref="DecideNewDocumentAccessPermissionAsync"/> decides it). Never throws (cancellation aside).
    /// <paramref name="onlyAsking"/>: no row is about to be written, and the log takes no exception and no text of one.
    /// </summary>
    internal async Task<InheritedAccessPermission.Answer> ResolveNewRowInheritedAccessPermissionAsync(
        string hostEntityLogicalName, IReadOnlyDictionary<string, object> fields, CancellationToken ct = default, bool onlyAsking = false)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var parents = ParentLineage.ParentsIn(hostEntityLogicalName, column =>
            fields.TryGetValue(column, out var value) ? value as EntityReference : null);
        return await InheritedAccessPermissionAnswerAsync(hostEntityLogicalName, parents, null, Guid.Empty, ct, onlyAsking: onlyAsking).ConfigureAwait(false);
    }

    /// <summary>Task 022b: a new document's Access Permission as <see cref="DecideNewDocumentAccessPermissionAsync"/> decided it.</summary>
    /// <param name="Target">The value the row holds once created, or <see langword="null"/> when it could not be decided.</param>
    /// <param name="Write">The value the create writes, or <see langword="null"/> when it writes none (the row keeps what its
    /// payload carries).</param>
    /// <param name="Record">The own-narrowing record (<see cref="AccessInheritance.Column"/>) the create writes with it, or
    /// <see langword="null"/>. With no <paramref name="Target"/>, only a staged own narrowing's record (#4315).</param>
    internal sealed record NewDocumentAccessPermission(int? Target, int? Write, string? Record)
    {
        /// <summary>Nothing decided: nothing is written in the create.</summary>
        internal static NewDocumentAccessPermission Undecided { get; } = new(null, null, null);
    }

    /// <summary>
    /// field-mapping-server-write-path-r1 task 022b: <see cref="RefreshDocumentAccessPermissionAsync"/> for a document that does
    /// not exist yet — its Access Permission and its record decided for the create payload itself, by the SAME decision
    /// (<see cref="InheritedAccessPermission.DecideDocument"/>, or <see cref="InheritedAccessPermission.DecideDocumentRaiseOnly"/>
    /// where this environment has no record column) from the parents <paramref name="fields"/> names
    /// (<see cref="InheritedAccessPermission.ResolveAsync"/>). The value its payload carries is the stored value
    /// (<paramref name="own"/>); there is no record yet. The value and its record are returned together, for one create.
    /// Fail closed, as the refresh: parents that cannot be decided, a stored level that is not known, a host without the
    /// column or a fault decide nothing (<see cref="NewDocumentAccessPermission.Target"/> is <see langword="null"/>), and
    /// nothing is written. Never throws (cancellation aside).
    /// </summary>
    internal async Task<NewDocumentAccessPermission> DecideNewDocumentAccessPermissionAsync(
        string table, IReadOnlyDictionary<string, object> fields, int? own, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if (!InheritedAccessPermission.RecordsOwnNarrowing(table))
            throw new ArgumentException($"{table} does not record its own narrowing.", nameof(table));

        // spaarkeai-word-add-in-r1 #3880 (U1, round 87): an own narrowing the server staged on the payload with its record
        // (CommunicationService.StageEmbeddedAttachmentNarrowing; RecordCreationService for a caller's own value, #4315; a caller's
        // own record is refused before this, task 175 F1-1) is the row's stored record, so an own Restricted equal to what the
        // parents give is still recorded as its own and stays the floor when a parent later loosens. Without it the decision read
        // that value as inherited.
        var stagedRecord = fields.TryGetValue(AccessInheritance.Column, out var staged) ? staged as string : null;
        var recordColumn = false;
        try
        {
            var columns = await _columnProbe(table, ct).ConfigureAwait(false);
            if (!columns.Contains(InheritedAccessPermission.Column))
            {
                _logger.LogWarning(
                    "{Host} has no {Column} column in this environment; its Access Permission is not written in the create.",
                    table, InheritedAccessPermission.Column);
                return NewDocumentAccessPermission.Undecided;
            }

            var parents = ParentLineage.ParentsIn(table, column =>
                fields.TryGetValue(column, out var value) ? value as EntityReference : null);
            var walk = ParentLineageWalk.ForAccessPermission(_entityService, _columnProbe);
            recordColumn = await DocumentRecordColumnAsync(table, NewDocumentForLog, ct).ConfigureAwait(false);
            var decision = await DecideDocumentAsync(
                    table, NewDocumentForLog, recordColumn, walk, parents, own, storedRecord: stagedRecord, self: null, ct)
                .ConfigureAwait(false);
            return decision is null
                ? UndecidedKeepingStagedRecord(recordColumn, stagedRecord)
                : new NewDocumentAccessPermission(
                    decision.Target, decision.WriteValue ? decision.Target : null, decision.Record?.Serialize());
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "[INHERITED-ACCESS-PERMISSION] A new {Table}'s Access Permission could not be decided; nothing is written in the " +
                "create but a staged own narrowing's record, and the refresh after it and the reconciliation job look at it again.",
                table);
            return UndecidedKeepingStagedRecord(recordColumn, stagedRecord);
        }
    }

    /// <summary>
    /// #4311 F4-1: <see cref="DecideNewDocumentAccessPermissionAsync"/> for an EXISTING row of a <see cref="InheritedAccessPermission.RecordTables"/>
    /// table that a writer is about to update with <paramref name="fields"/> (the inbound association engine, which adds
    /// regarding lookups and never clears one), so the value and record travel in that same update. The parents are what the
    /// row holds AFTER the update (each filing lookup from <paramref name="fields"/> when it writes it, otherwise as stored),
    /// and the stored value and record are the row's — the same decision <see cref="RefreshDocumentAccessPermissionAsync"/>
    /// makes after the write. Fail closed as it: anything that cannot be decided decides nothing
    /// (<see cref="NewDocumentAccessPermission.Undecided"/>), and the caller writes no value. Never throws (cancellation aside).
    /// </summary>
    /// <remarks>Component Justification (CLAUDE.md §11): (1) Existing — <see cref="DecideNewDocumentAccessPermissionAsync"/>
    /// decides a row not yet created (no stored value or record), <see cref="RefreshDocumentAccessPermissionAsync"/> decides an
    /// existing row only after its write, and writes itself. (2) Extension — neither can take a pending update's parents
    /// without changing what its other callers decide; this composes their shared step (<see cref="DecideDocumentAsync"/>).
    /// (3) Cost of doing nothing — the inbound filing writes the regarding first and the value only in the refresh after it,
    /// so a fault between them leaves the row lower than its parents until the reconcile job.</remarks>
    internal async Task<NewDocumentAccessPermission> DecideUpdatedDocumentAccessPermissionAsync(
        string table, Guid recordId, IReadOnlyDictionary<string, object> fields, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if (!InheritedAccessPermission.RecordsOwnNarrowing(table))
            throw new ArgumentException($"{table} does not record its own narrowing.", nameof(table));
        if (recordId == Guid.Empty)
            throw new ArgumentException("An existing row is required.", nameof(recordId));

        try
        {
            var walk = ParentLineageWalk.ForAccessPermission(_entityService, _columnProbe);
            var columns = await walk.ColumnsForAsync(table, ct).ConfigureAwait(false);
            if (!columns.Contains(InheritedAccessPermission.Column))
                return NewDocumentAccessPermission.Undecided; // the environment lacks the column (the schema script adds it)

            var recordColumn = await DocumentRecordColumnAsync(table, recordId, ct).ConfigureAwait(false)
            && columns.Contains(AccessInheritance.Column); // only a record the read below asks for
            var row = await _entityService.RetrieveAsync(table, recordId, [.. columns], ct) // the record too, where the table has it
                .ConfigureAwait(false);
            var after = new Entity(table, recordId);
            foreach (var (column, value) in row.Attributes)
                after[column] = value;
            foreach (var lookup in await walk.FilingLookupsOfAsync(table, ct).ConfigureAwait(false))
            {
                if (fields.TryGetValue(lookup, out var written))
                    after[lookup] = written;
            }

            var parents = await walk.ParentsOfAsync(after, ct).ConfigureAwait(false);
            var decision = await DecideDocumentAsync(
                    table, recordId, recordColumn, walk, parents,
                    row.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value,
                    recordColumn ? row.GetAttributeValue<string>(AccessInheritance.Column) : null, (table, recordId), ct)
                .ConfigureAwait(false);
            return decision is null
                ? NewDocumentAccessPermission.Undecided
                : new NewDocumentAccessPermission(
                    decision.Target, decision.WriteValue ? decision.Target : null, decision.Record?.Serialize());
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "[INHERITED-ACCESS-PERMISSION] {Table} {Id}: its Access Permission could not be decided for its update; nothing " +
                "is written with it, and the refresh after it and the reconciliation job look at it again.", table, recordId);
            return NewDocumentAccessPermission.Undecided;
        }
    }

    /// <summary>
    /// #4315 (uac-r2 review F1): nothing decided, but a staged own narrowing (above) keeps its record in the create when this
    /// environment is known to have the record column, so the refresh and the reconciler read the value as the row's own, never as
    /// inherited. <see cref="NewDocumentAccessPermission.Target"/> stays <see langword="null"/>: the value is not decided, and a
    /// caller that writes nothing on an undecided answer is unchanged.
    /// </summary>
    private static NewDocumentAccessPermission UndecidedKeepingStagedRecord(bool recordColumn, string? stagedRecord) =>
        recordColumn && !string.IsNullOrWhiteSpace(stagedRecord)
            ? new NewDocumentAccessPermission(null, null, stagedRecord)
            : NewDocumentAccessPermission.Undecided;

    /// <summary>What the shared document steps log in place of a record id for a document that does not exist yet.</summary>
    private const string NewDocumentForLog = "(new, in its create)";

    /// <summary>
    /// Task 022b (review F2): whether this environment has the document's own-narrowing record column — the one probe the
    /// create's decision and the refresh share. Fix round C (K2): without it the own narrowing cannot be known, so the value
    /// is only raised to what the parents give, and no record is read or written.
    /// </summary>
    private async Task<bool> DocumentRecordColumnAsync(string table, object recordForLog, CancellationToken ct)
    {
        var recordColumn = (await _columnProbe(table, ct).ConfigureAwait(false)).Contains(AccessInheritance.Column);
        if (!recordColumn)
        {
            _logger.LogWarning(
                "[INHERITED-ACCESS-PERMISSION] {Table} {Id}: this environment has no {Column} (the own-narrowing record), so " +
                "its value is only raised to what its parents give, never lowered, and no record is written.",
                table, recordForLog, AccessInheritance.Column);
        }

        return recordColumn;
    }

    /// <summary>
    /// Task 022b (review F2): the document decision the create (<see cref="DecideNewDocumentAccessPermissionAsync"/>) and the
    /// refresh (<see cref="RefreshDocumentAccessPermissionAsync"/>) share — what the parents give
    /// (<see cref="InheritedAccessPermission.ResolveAsync"/>, a parentless row none), then
    /// <see cref="InheritedAccessPermission.DecideDocument"/>, or <see cref="InheritedAccessPermission.DecideDocumentRaiseOnly"/>
    /// without the record column. <see langword="null"/>: nothing is written (fail closed) — parents that cannot be decided,
    /// or an undecided row whose value would not be raised. An undecided row whose value is raised is returned (its record is
    /// never written). Every reason is logged.
    /// </summary>
    private async Task<InheritedAccessPermission.DocumentDecision?> DecideDocumentAsync(
        string table, object recordForLog, bool recordColumn, ParentLineageWalk walk, IReadOnlyList<(string Table, Guid Id)> parents,
        int? stored, string? storedRecord, (string Table, Guid Id)? self, CancellationToken ct)
    {
        int? inherited = null;
        if (parents.Count > 0)
        {
            var answer = await InheritedAccessPermission.ResolveAsync(walk, parents, ct, self).ConfigureAwait(false);
            if (answer.Status != ParentTopsStatus.Found || answer.Value is null)
            {
                _logger.LogWarning(
                    "[INHERITED-ACCESS-PERMISSION] {Table} {Id}: its inherited Access Permission cannot be decided ({Reason}); " +
                    "nothing is written to it, and the secure-child reconciliation job looks at it again.",
                    table, recordForLog, answer.Reason);
                return null;
            }

            inherited = answer.Value;
        }

        var decision = recordColumn
            ? InheritedAccessPermission.DecideDocument(stored, storedRecord, parents, inherited)
            : InheritedAccessPermission.DecideDocumentRaiseOnly(stored, parents, inherited, undecided: null);
        if (decision.Undetermined is { } why)
        {
            if (!decision.WriteValue)
            {
                _logger.LogWarning(
                    "[INHERITED-ACCESS-PERMISSION] {Table} {Id}: {Reason}; nothing is written to it (fail closed), and the " +
                    "secure-child reconciliation job looks at it again.", table, recordForLog, why);
                return null;
            }

            _logger.LogWarning(
                "[INHERITED-ACCESS-PERMISSION] {Table} {Id}: {Reason}; its record is left as it is, its value is only raised " +
                "to what its parents give, and the secure-child reconciliation job looks at it again.", table, recordForLog, why);
        }

        return decision;
    }

    /// <summary>
    /// Task 173 (owner round 81): set the inherited Access Permission on a payload from EVERY filing parent it names now —
    /// for a writer that adds a parent after its <c>StampAsync</c> call (the Office To Do's carrier, set after the record
    /// regarding was stamped). Leaves the payload as it is when the row is parentless or the parents cannot be decided.
    /// Never throws (cancellation aside).
    /// </summary>
    public async Task<int?> ApplyInheritedAccessPermissionAsync(Entity child, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(child);
        var inherited = await InheritedAccessPermissionAsync(
            child.LogicalName,
            ParentLineage.ParentsIn(child.LogicalName, c => child.GetAttributeValue<EntityReference>(c)),
            null, Guid.Empty, ct, self: child.Id).ConfigureAwait(false);
        if (inherited is { } level)
            child[InheritedAccessPermission.Column] = new OptionSetValue(level);
        return inherited;
    }

    /// <summary>
    /// Task 173 (owner round 81): after a BFF write that created a row or changed what it is filed under, through a writer
    /// whose payload did not pass through <c>StampAsync</c> (the client's generic create and re-file,
    /// <c>/api/v1/child-records/{table}</c>), set the row's <c>sprk_accesspermission</c> to the value its parents give it,
    /// when it differs. Reads the row as stored, so every filing parent counts. A parentless row is never written (its own
    /// value stands). Never throws (cancellation aside): a failure is logged and the reconcile job corrects it within its
    /// cycle.
    /// <para>Task 189 (D7 T7a, #2126): a document holds max(own narrowing, inherited), decided by
    /// <see cref="InheritedAccessPermission.DecideDocument"/> from its record (<see cref="AccessInheritance.Column"/>) — the
    /// same decision as the reconcile job. A document created Restricted under a Standard matter stays Restricted, and its
    /// narrowing is recorded as its own in the same update. A parentless document's value is never written; a narrowing on
    /// it is recorded. Fail closed: an unknown level writes nothing; with no record column, or an unreadable record, its value
    /// is only raised to what its parents give, never lowered, and no record is written (fix round C, K1+K2).</para>
    /// </summary>
    /// <returns>The value the row now holds (a document: max(own, inherited)), or <see langword="null"/> when it takes none
    /// from parents or it could not be decided.</returns>
    public async Task<int?> RefreshInheritedAccessPermissionAsync(
        string entityLogicalName, Guid recordId, CancellationToken ct = default)
    {
        var table = entityLogicalName?.Trim().ToLowerInvariant();
        if (!InheritedAccessPermission.AppliesTo(table) || recordId == Guid.Empty)
            return null;

        try
        {
            var walk = ParentLineageWalk.ForAccessPermission(_entityService, _columnProbe);
            var columns = await walk.ColumnsForAsync(table!, ct).ConfigureAwait(false);
            if (!columns.Contains(InheritedAccessPermission.Column))
                return null; // the environment lacks the column (the schema script adds it)

            if (InheritedAccessPermission.RecordsOwnNarrowing(table))
                return await RefreshDocumentAccessPermissionAsync(table!, recordId, walk, columns, ct).ConfigureAwait(false);

            var row = await _entityService.RetrieveAsync(table!, recordId, columns.ToArray(), ct).ConfigureAwait(false);
            var parents = await walk.ParentsOfAsync(row, ct).ConfigureAwait(false);
            if (parents.Count == 0)
                return null;

            var answer = await InheritedAccessPermission.ResolveAsync(walk, parents, ct, (table!, recordId)).ConfigureAwait(false);
            if (answer.Status != ParentTopsStatus.Found || answer.Value is not { } level)
            {
                _logger.LogWarning(
                    "[INHERITED-ACCESS-PERMISSION] {Table} {Id}: its inherited Access Permission cannot be decided ({Reason}); " +
                    "left as it is, and the secure-child reconciliation job looks at it again.", table, recordId, answer.Reason);
                return null;
            }

            if (row.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value != level)
            {
                await _entityService.UpdateAsync(table!, recordId,
                    new Dictionary<string, object> { [InheritedAccessPermission.Column] = new OptionSetValue(level) }, ct)
                    .ConfigureAwait(false);
            }

            return level;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "[INHERITED-ACCESS-PERMISSION] {Table} {Id}: its inherited Access Permission could not be set; the secure-child " +
                "reconciliation job corrects it within its cycle.", table, recordId);
            return null;
        }
    }

    /// <summary>
    /// Task 189 (D7 T7a, #2126): <see cref="RefreshInheritedAccessPermissionAsync"/> for a document. The row is read and
    /// written in one step, as the To Do path is (no re-read: the read is the moment before the write, which is the window
    /// the reconcile job's re-read leaves too). Value and record go in ONE update.
    /// </summary>
    private async Task<int?> RefreshDocumentAccessPermissionAsync(
        string table, Guid recordId, ParentLineageWalk walk, IReadOnlyList<string> columns, CancellationToken ct)
    {
        var recordColumn = await DocumentRecordColumnAsync(table, recordId, ct).ConfigureAwait(false)
            && columns.Contains(AccessInheritance.Column); // only a record the read below asks for
        var row = await _entityService.RetrieveAsync(table, recordId, [.. columns], ct) // the record too, where the table has it
            .ConfigureAwait(false);
        var parents = await walk.ParentsOfAsync(row, ct).ConfigureAwait(false);
        var decision = await DecideDocumentAsync(
                table, recordId, recordColumn, walk, parents,
                row.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value,
                recordColumn ? row.GetAttributeValue<string>(AccessInheritance.Column) : null, (table, recordId), ct)
            .ConfigureAwait(false);
        if (decision is null)
            return null;

        var fields = new Dictionary<string, object>();
        if (decision.WriteValue)
            fields[InheritedAccessPermission.Column] = new OptionSetValue(decision.Target);
        if (decision.Record is { } record)
            fields[AccessInheritance.Column] = record.Serialize();
        if (fields.Count > 0)
            await _entityService.UpdateAsync(table, recordId, fields, ct).ConfigureAwait(false);

        return parents.Count == 0 ? null : decision.Target;
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // THE RETURN RELEASE (spaarke-intake-pipeline-r1 task 021b; uac-r2's release shape, notes/021b-release-shape-uac-r2.md)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>Task 021b: what the Return release does with one output document.</summary>
    internal enum ReturnReleaseKind
    {
        /// <summary>The until-return hold is on the row, untouched: lift it (value and record in one update, at the version read).</summary>
        Release,

        /// <summary>No hold and no own narrowing on the row: a release already landed (a re-run counts it as done). Nothing written.</summary>
        AlreadyReleased,

        /// <summary>An own narrowing without the marker, or the marked value changed by hand: a person's narrowing stays (round 87).
        /// Nothing written.</summary>
        KeptByHand,
    }

    /// <summary>Task 021b: one document of a <see cref="ReturnReleasePlan"/>. <see cref="Target"/>, <see cref="Record"/> and
    /// <see cref="RowVersion"/> are set only for <see cref="ReturnReleaseKind.Release"/>; <see cref="Stored"/>, the level the row keeps
    /// (null: Standard), only for the others.</summary>
    internal sealed record ReturnReleaseRow(
        Guid DocumentId, ReturnReleaseKind Kind, string? RowVersion = null, int Target = 0, AccessInheritance? Record = null, int? Stored = null)
    {
        /// <summary>The document's level once the plan is executed.</summary>
        public int LevelAfter => Kind == ReturnReleaseKind.Release ? Target : Stored ?? InheritedAccessPermission.Standard;

        /// <summary>A person's narrowing keeps the output stricter than the release would leave it: it is not one of the returned documents.
        /// False for a row a person set to the release's own level.</summary>
        public bool Withheld { get; init; }

        /// <summary>The output is closed on the request: its own level is Restricted (<see cref="OwnLevelOf"/>).</summary>
        public bool Closed { get; init; }
    }

    /// <summary>
    /// Task 021b: the typed plan the Return release writer (<see cref="ExecuteReturnReleaseAsync"/>) executes. <see cref="Held"/>
    /// set (a closed <see cref="ReturnReleaseHoldCodes"/> value): nothing may be written, for ANY of the documents, and the caller
    /// holds the run (fail closed).
    /// </summary>
    internal sealed record ReturnReleasePlan
    {
        public string? Held { get; init; }
        public IReadOnlyList<ReturnReleaseRow> Rows { get; init; } = Array.Empty<ReturnReleaseRow>();
        public bool IsHeld => Held is not null;
    }

    /// <summary>Task 021b: why a Return release plan holds. Closed; logged with ids only.</summary>
    internal static class ReturnReleaseHoldCodes
    {
        public const string NoColumns = "release_columns_missing";
        public const string NotFound = "release_document_not_found";
        public const string ReadFailed = "release_read_failed";
        public const string StoredLevelUnknown = "release_stored_level_unknown";
        public const string RecordUnreadable = "release_record_unreadable";
        public const string NoRowVersion = "release_no_row_version";
        public const string ParentsUndetermined = "release_parents_undetermined";
        public const string DecisionUndetermined = "release_decision_undetermined";

        /// <summary>The level of a subject document of the run, its own or where it is filed, cannot be told, or no subject document is named.</summary>
        public const string SubjectLevelUnknown = "release_subject_level_unknown";

        /// <summary>A subject document of the run is Restricted itself: the result of its review is not returned.</summary>
        public const string SubjectRestricted = "release_subject_restricted";

        /// <summary>A person's own narrowing keeps every output from being returned.</summary>
        public const string KeptByHand = "release_kept_by_hand";

        /// <summary>The run was to finish without documents, but an output is already open on the request.</summary>
        public const string AlreadyReturned = "release_output_already_returned";

        /// <summary>The own level of an output that no longer carries the hold is looser than a subject document of its run is now. A person decides which
        /// of the two levels is right: the release never changes a row without the hold.</summary>
        public const string LooserThanSubject = "release_output_looser_than_subject";

        /// <summary>Where an output is filed it would be looser than a subject document is where that one is filed, or that cannot be told.</summary>
        public const string LooserWhereFiled = "release_output_looser_where_filed";
    }

    internal const string VersionNumberColumn = "versionnumber";

    /// <summary>
    /// Task 021b (uac-r2's release shape, points 1–3): the Return release decision for <paramref name="documentIds"/> (the run's
    /// ReturnRoles outputs; the caller has checked their ids and provenance). Reads each document app-only and decides, with no
    /// write:
    /// <list type="bullet">
    /// <item><b>The marker gates the lift.</b> Only a row whose record still carries the until-return hold
    /// (<see cref="AccessInheritance.OwnUntilReturn"/>) with its stored value untouched since the record was written is released.
    /// An own narrowing without the marker, or a marked row whose value a person changed, is <see cref="ReturnReleaseKind.KeptByHand"/>
    /// (round 87: a value set on the row stays). A row with neither marker nor own narrowing, or with exactly the own level this release
    /// gives, is <see cref="ReturnReleaseKind.AlreadyReleased"/>.</item>
    /// <item><b>One decision.</b> The new value and record are <see cref="InheritedAccessPermission.DecideDocument"/> on the row's
    /// record with the own narrowing removed (<see cref="AccessInheritance.WithoutOwnNarrowing"/>), whose stored value is that
    /// record's last floor: the parents' live floor (most restrictive across parents), never lower; a parentless row keeps the
    /// floor its record holds. The holds this plan lifts do not count as a level on the way: one output can be filed under another.
    /// It is exactly what the reconciler decides for the released row next, so nothing flips back.</item>
    /// <item><b>Never looser than its source.</b> The result of a review takes over the Access Permission of its source: the strictest
    /// OWN level of <paramref name="subjectDocumentIds"/> as they are now (<see cref="StrictestOwnLevelAsync"/>). Limited becomes the
    /// output's own narrowing, a plain one without the marker, in the same update. Restricted holds the plan
    /// (<see cref="ReturnReleaseHoldCodes.SubjectRestricted"/>), and so does an output without the hold whose own level is looser than that one.</item>
    /// <item><b>Never looser where each is filed.</b> The strictest level the subjects have where they are filed, a service request and what is above
    /// it included, is compared with the level every output has where it is filed once the plan is executed. A looser output, or one whose level
    /// there cannot be told, holds the plan (<see cref="ReturnReleaseHoldCodes.LooserWhereFiled"/>). It changes no level that is written.</item>
    /// <item><b>Fail closed.</b> A missing column, an unreadable row or record, an unknown level, a missing row version, a parent walk
    /// that is not <see cref="ParentTopsStatus.Found"/> or an undetermined decision on ANY document, or a subject whose level, its own or where
    /// it is filed, cannot be told, holds the whole plan
    /// (<see cref="ReturnReleasePlan.Held"/>): nothing is written for any of them.</item>
    /// </list>
    /// Never throws (cancellation aside): a fault is <see cref="ReturnReleaseHoldCodes.ReadFailed"/>.
    /// </summary>
    /// <param name="documentIds">The outputs to release.</param>
    /// <param name="subjectDocumentIds">Every document the run reviewed. None: the plan holds.</param>
    /// <param name="ct">Cancellation token.</param>
    internal async Task<ReturnReleasePlan> PlanReturnReleaseAsync(
        IReadOnlyCollection<Guid> documentIds, IReadOnlyCollection<Guid> subjectDocumentIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(documentIds);
        ArgumentNullException.ThrowIfNull(subjectDocumentIds);
        const string releaseTable = "sprk_document";
        try
        {
            var walk = ParentLineageWalk.ForAccessPermission(_entityService, _columnProbe);
            var columns = await walk.ColumnsForAsync(releaseTable, ct).ConfigureAwait(false);
            if (!columns.Contains(InheritedAccessPermission.Column) || !columns.Contains(AccessInheritance.Column))
                return HoldRelease(ReturnReleaseHoldCodes.NoColumns, null);

            if (await StrictestOwnLevelAsync(walk, columns, subjectDocumentIds, ct).ConfigureAwait(false) is not { } subjectLevel)
                return HoldRelease(ReturnReleaseHoldCodes.SubjectLevelUnknown, null);

            // First what each document is; then what the released ones hold, when every hold this plan lifts is known. One output can
            // be filed under another, and the order of the ids decides nothing.
            var rows = new List<ReturnReleaseRow>();
            var held = new Dictionary<Guid, (Entity Row, AccessInheritance Record)>();
            var subjectRank = SecureRootInheritance.RankOf(subjectLevel);
            int? ownLevel = subjectRank == 0 ? null : subjectLevel;
            var levelsAfter = new Dictionary<Guid, int>(); // each output's own share of its level once the plan is executed
            foreach (var documentId in documentIds.Distinct())
            {
                Entity row;
                try
                {
                    row = await _entityService.RetrieveAsync(
                            releaseTable, documentId, [.. columns, VersionNumberColumn], ct)
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (Infrastructure.Dataverse.RecordContainerResolver.IsRecordNotFoundInChain(ex))
                {
                    return HoldRelease(ReturnReleaseHoldCodes.NotFound, documentId);
                }

                var stored = row.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value;
                var storedRank = SecureRootInheritance.RankOf(stored);
                if (storedRank < 0)
                    return HoldRelease(ReturnReleaseHoldCodes.StoredLevelUnknown, documentId);

                var (record, unreadable) = AccessInheritance.Parse(row.GetAttributeValue<string>(AccessInheritance.Column));
                if (unreadable)
                    return HoldRelease(ReturnReleaseHoldCodes.RecordUnreadable, documentId);

                var holdStands = record is { OwnUntilReturn: true } && record.IsUntouched(stored);
                var own = OwnLevelOf(record, stored); // a level that only a parent gives goes when the parent loosens
                if (!holdStands && SecureRootInheritance.RankOf(own) < subjectRank)
                    return HoldRelease(ReturnReleaseHoldCodes.LooserThanSubject, documentId);

                if (!holdStands)
                {
                    levelsAfter[documentId] = own ?? InheritedAccessPermission.Standard;
                    // An untouched own level equal to the one this release gives is what an earlier attempt of it left.
                    var released = record is { OwnPermission: null, OwnUntilReturn: false } || (record is null && storedRank == 0)
                        || (record is { OwnUntilReturn: false } && record.OwnPermission == ownLevel && record.IsUntouched(stored));
                    rows.Add(new ReturnReleaseRow(documentId,
                        released ? ReturnReleaseKind.AlreadyReleased : ReturnReleaseKind.KeptByHand, Stored: stored)
                    {
                        Withheld = !released && storedRank > subjectRank,
                        Closed = own == InheritedAccessPermission.Restricted,
                    });
                    continue;
                }

                if (RowVersionOf(row) is not { } version)
                    return HoldRelease(ReturnReleaseHoldCodes.NoRowVersion, documentId);

                held[documentId] = (row, record!);
                walk.Remember(row); // a document filed under this one is decided on what this plan read
                rows.Add(new ReturnReleaseRow(documentId, ReturnReleaseKind.Release, version));
            }

            if (subjectLevel == InheritedAccessPermission.Restricted)
                return HoldRelease(ReturnReleaseHoldCodes.SubjectRestricted, null);

            var lifted = held.Keys.ToHashSet();
            for (var i = 0; i < rows.Count; i++)
            {
                var documentId = rows[i].DocumentId;
                if (!held.TryGetValue(documentId, out var release))
                    continue;

                var (row, record) = release;
                var parents = await walk.ParentsOfAsync(row, ct).ConfigureAwait(false);
                int? inherited = null;
                if (parents.Count > 0)
                {
                    var answer = await InheritedAccessPermission.ResolveAsync(
                        walk, parents, ct, (releaseTable, documentId), holdsBeingLifted: lifted).ConfigureAwait(false);
                    if (answer.Status != ParentTopsStatus.Found || answer.Value is null)
                        return HoldRelease(ReturnReleaseHoldCodes.ParentsUndetermined, documentId);
                    inherited = answer.Value;
                }

                // The hold gives way to the subjects' own level (Standard: none), and the row is decided as one that holds exactly that.
                var released = record.WithoutOwnNarrowing() with { OwnPermission = ownLevel };
                var decision = InheritedAccessPermission.DecideDocument(
                    InheritedAccessPermission.MostRestrictive([released.FloorPermission, ownLevel]), released.Serialize(), parents, inherited);
                if (decision.Undetermined is not null || decision.Own != ownLevel)
                    return HoldRelease(ReturnReleaseHoldCodes.DecisionUndetermined, documentId);

                rows[i] = rows[i] with { Target = decision.Target, Record = decision.Record ?? released };
                levelsAfter[documentId] = decision.Target;
            }

            if (await StrictestFiledRankAsync(subjectDocumentIds, levelsAfter, ct).ConfigureAwait(false) is not { } subjectFiledRank)
                return HoldRelease(ReturnReleaseHoldCodes.SubjectLevelUnknown, null);

            foreach (var documentId in levelsAfter.Keys)
            {
                if (!(await FiledRankAsync(documentId, levelsAfter, ct).ConfigureAwait(false) >= subjectFiledRank))
                    return HoldRelease(ReturnReleaseHoldCodes.LooserWhereFiled, documentId);
            }

            return new ReturnReleasePlan { Rows = rows };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                "[RETURN-RELEASE] The Return release could not be decided ({ExceptionType}); nothing is released.", ex.GetType().Name);
            return new ReturnReleasePlan { Held = ReturnReleaseHoldCodes.ReadFailed };
        }
    }

    /// <summary>
    /// Whether none of the run's outputs is open on the request, for a run that finishes without documents: each carries an own Restricted
    /// (the until-return hold is one). Any other own level, or none, is open, whatever the subjects' level is now. Null when none is open;
    /// otherwise the hold code (<see cref="ReturnReleaseHoldCodes.AlreadyReturned"/>, or why it cannot be told).
    /// Writes nothing. Never throws (cancellation aside).
    /// </summary>
    internal async Task<string?> CheckNothingReturnedAsync(IReadOnlyCollection<Guid> documentIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(documentIds);
        try
        {
            var walk = ParentLineageWalk.ForAccessPermission(_entityService, _columnProbe);
            var columns = await walk.ColumnsForAsync("sprk_document", ct).ConfigureAwait(false);
            if (!columns.Contains(InheritedAccessPermission.Column) || !columns.Contains(AccessInheritance.Column))
                return ReturnReleaseHoldCodes.NoColumns;

            foreach (var documentId in documentIds.Distinct())
            {
                var row = await _entityService.RetrieveAsync("sprk_document", documentId, [.. columns], ct).ConfigureAwait(false);
                var stored = row.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value;
                var (record, unreadable) = AccessInheritance.Parse(row.GetAttributeValue<string>(AccessInheritance.Column));
                if (unreadable)
                    return ReturnReleaseHoldCodes.RecordUnreadable;
                if (SecureRootInheritance.RankOf(stored) < 0)
                    return ReturnReleaseHoldCodes.StoredLevelUnknown;

                if (OwnLevelOf(record, stored) != InheritedAccessPermission.Restricted)
                    return ReturnReleaseHoldCodes.AlreadyReturned;
            }

            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                "[RETURN-RELEASE] Whether an output is already open could not be told ({ExceptionType}).", ex.GetType().Name);
            return ReturnReleaseHoldCodes.ReadFailed;
        }
    }

    /// <summary>The level an output carries itself: its record's own level, or the stored one when it was changed since (or has no record).
    /// A level the output only takes from its parents is not one.</summary>
    private static int? OwnLevelOf(AccessInheritance? record, int? stored) =>
        record is not null && record.IsUntouched(stored) ? record.OwnPermission : stored;

    /// <summary>
    /// The strictest OWN level of the documents as they are stored now: Standard when none narrows itself. A level a document only takes from
    /// its parents does not count (<see cref="InheritedAccessPermission.DecideDocument"/>, the one classification). <see langword="null"/>
    /// when it cannot be told: no document, a missing or unreadable row, an unreadable record, an unknown level, or parents that cannot be
    /// decided. Never throws (cancellation aside).
    /// </summary>
    private async Task<int?> StrictestOwnLevelAsync(
        ParentLineageWalk walk, IReadOnlyList<string> columns, IReadOnlyCollection<Guid> documentIds, CancellationToken ct)
    {
        const string subjectTable = "sprk_document";
        var levels = new List<int?>();
        foreach (var documentId in documentIds.Distinct())
        {
            string? unknown;
            try
            {
                var row = await _entityService.RetrieveAsync(subjectTable, documentId, [.. columns], ct).ConfigureAwait(false);
                var stored = row.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value;

                // A Standard document narrows nothing, whatever its parents give, so they are asked only for a stricter one.
                var parents = SecureRootInheritance.RankOf(stored) > 0 ? await walk.ParentsOfAsync(row, ct).ConfigureAwait(false) : [];
                var inherited = parents.Count == 0
                    ? InheritedAccessPermission.Answer.NoParent
                    : await InheritedAccessPermission.ResolveAsync(walk, parents, ct, (subjectTable, documentId)).ConfigureAwait(false);
                var decision = InheritedAccessPermission.DecideDocument(
                    stored, row.GetAttributeValue<string>(AccessInheritance.Column), parents, inherited.Value);
                levels.Add(decision.Own);
                unknown = decision.Undetermined; // parents that cannot be decided give no value, which decides nothing either
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                unknown = ex.GetType().Name;
            }

            if (unknown is not null)
            {
                _logger.LogWarning(
                    "[RETURN-RELEASE] Subject document {DocumentId}: its own Access Permission cannot be told ({Reason}).", documentId, unknown);
                return null;
            }
        }

        return levels.Count == 0 ? null : InheritedAccessPermission.MostRestrictive(levels);
    }

    /// <summary>
    /// The strictest level the documents have where each is filed (<see cref="FiledRankAsync"/>), as a rank. <see langword="null"/> when it cannot
    /// be told for one of them, or a read failed. Never throws (cancellation aside).
    /// </summary>
    private async Task<int?> StrictestFiledRankAsync(
        IReadOnlyCollection<Guid> documentIds, IReadOnlyDictionary<Guid, int> levelsAfter, CancellationToken ct)
    {
        var strictest = 0;
        foreach (var documentId in documentIds.Distinct())
        {
            try
            {
                if (await FiledRankAsync(documentId, levelsAfter, ct).ConfigureAwait(false) is not { } rank)
                    return null;
                strictest = Math.Max(strictest, rank);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(
                    "[RETURN-RELEASE] Subject document {DocumentId}: where it is filed could not be read ({ExceptionType}).", documentId, ex.GetType().Name);
                return null;
            }
        }

        return strictest;
    }

    /// <summary>
    /// The strictest level of a document and of everything it is filed under, a service request included (<see cref="FiledAccessLevel"/>), as a
    /// rank. An output of the plan counts with its level in <paramref name="levelsAfter"/>, never with the hold that is lifted.
    /// <see langword="null"/>: it cannot be told, or a record that one of them names was not read.
    /// </summary>
    private async Task<int?> FiledRankAsync(Guid documentId, IReadOnlyDictionary<Guid, int> levelsAfter, CancellationToken ct) =>
        await FiledAccessLevel.ReadThroughRequestsAsync(_entityService, _columnProbe, ("sprk_document", documentId), _logger, ct, levelsAfter)
                .ConfigureAwait(false) switch
        {
            FiledAccessLevel.Answer.Restricted => SecureRootInheritance.RankOf(InheritedAccessPermission.Restricted),
            FiledAccessLevel.Answer.Told { IsComplete: true, Level: var level } => SecureRootInheritance.RankOf(level),
            _ => null,
        };

    private ReturnReleasePlan HoldRelease(string code, Guid? documentId)
    {
        _logger.LogWarning(
            "[RETURN-RELEASE] Document {DocumentId}: the Return release holds ({ReasonCode}); nothing is released.", documentId, code);
        return new ReturnReleasePlan { Held = code };
    }

    /// <summary>The version <paramref name="row"/> was read at; null when the read carried none.</summary>
    internal static string? RowVersionOf(Entity row) =>
        row.GetAttributeValue<long?>(VersionNumberColumn) is { } number
            ? number.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : string.IsNullOrWhiteSpace(row.RowVersion) ? null : row.RowVersion;

    /// <summary>
    /// Task 021b (uac-r2's release shape, point 5): THE Return release writer. Executes <paramref name="plan"/>'s
    /// <see cref="ReturnReleaseKind.Release"/> rows in ONE <c>ExecuteTransaction</c>, each update carrying the value and its record
    /// together, conditional on the row version the plan read (<c>IfRowVersionMatches</c>): all or nothing. A conflict (the
    /// reconciler or a person wrote the row since) or any other failure THROWS and nothing is released; the caller holds the run,
    /// and a re-run plans again (rows that landed read as <see cref="ReturnReleaseKind.AlreadyReleased"/>). App-only; no grant,
    /// share or SPE permission is written. Returns how many documents were released (0: nothing to write, no call).
    /// </summary>
    /// <exception cref="InvalidOperationException">The plan is held.</exception>
    internal async Task<int> ExecuteReturnReleaseAsync(ReturnReleasePlan plan, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.IsHeld)
            throw new InvalidOperationException("A held Return release plan is never executed.");

        var updates = plan.Rows.Where(r => r.Kind == ReturnReleaseKind.Release).Select(BuildReturnReleaseUpdate).ToList();
        if (updates.Count == 0)
            return 0;

        await _entityService.ExecuteTransactionAsync(updates, ct).ConfigureAwait(false);
        return updates.Count;
    }

    /// <summary>Task 021b: one release update, the value and its record together, at the version the plan read.</summary>
    private static Microsoft.Xrm.Sdk.Messages.UpdateRequest BuildReturnReleaseUpdate(ReturnReleaseRow row)
    {
        var update = new Entity("sprk_document", row.DocumentId) { RowVersion = row.RowVersion };
        update[InheritedAccessPermission.Column] = new OptionSetValue(row.Target);
        update[AccessInheritance.Column] = row.Record!.Serialize();
        return new Microsoft.Xrm.Sdk.Messages.UpdateRequest { Target = update, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
    }

    private async Task<int?> InheritedAccessPermissionAsync(
        string hostEntityLogicalName,
        IReadOnlyList<(string Table, Guid Id)> payloadParents,
        string? targetEntityLogicalName,
        Guid targetRecordId,
        CancellationToken ct,
        Guid self = default)
    {
        var answer = await InheritedAccessPermissionAnswerAsync(
            hostEntityLogicalName, payloadParents, targetEntityLogicalName, targetRecordId, ct, self).ConfigureAwait(false);
        return answer.Status == ParentTopsStatus.Found ? answer.Value : null;
    }

    /// <summary>
    /// The parents' answer behind <see cref="InheritedAccessPermissionAsync"/> (field-mapping task 022b: unchanged, with the
    /// three states kept apart): <see cref="ParentTopsStatus.NoParent"/> for a parentless row,
    /// <see cref="ParentTopsStatus.Found"/> with the value, or <see cref="ParentTopsStatus.Undetermined"/> — a parent that
    /// cannot be read, a value that is no known level, a host without the column, a fault, or a table this path does not give
    /// a value to (a document: the fence). Never throws (cancellation aside). A fault and a host without the column are marked
    /// (<see cref="InheritedAccessPermission.Answer.Faulted"/>). The log's words hold for a write and for a question alike.
    /// </summary>
    private async Task<InheritedAccessPermission.Answer> InheritedAccessPermissionAnswerAsync(
        string hostEntityLogicalName,
        IReadOnlyList<(string Table, Guid Id)> payloadParents,
        string? targetEntityLogicalName,
        Guid targetRecordId,
        CancellationToken ct,
        Guid self = default,
        bool onlyAsking = false)
    {
        if (!InheritedAccessPermission.AppliesTo(hostEntityLogicalName))
            return InheritedAccessPermission.Answer.Undetermined("the table takes no inherited Access Permission");

        // Task 189 (D7 T7a): the fence. A document — and since #4311 a communication (RecordTables) — holds
        // max(own narrowing, inherited), and only InheritedAccessPermission.DecideDocument's writers write it (the reconcile
        // job, RefreshInheritedAccessPermissionAsync and DecideNewDocumentAccessPermissionAsync), with its record in the same
        // write. This path gives a bare inherited value, so such a row gets none: StampAsync, DeriveForHostAsync,
        // ApplyInheritedAccessPermissionAsync and ResolveInheritedAccessPermissionAsync never write one, whoever calls them.
        if (InheritedAccessPermission.RecordsOwnNarrowing(hostEntityLogicalName))
            return InheritedAccessPermission.Answer.Undetermined("the row's value is decided with its own narrowing");

        // The writer's target is a parent when the host can be filed under its table (a contact, an organization or a
        // service request is not: the lineage says so).
        var parents = payloadParents.ToList();
        if (targetEntityLogicalName is not null && targetRecordId != Guid.Empty
            && ParentLineage.CanBeFiledUnder(hostEntityLogicalName, targetEntityLogicalName))
        {
            parents.Add((targetEntityLogicalName, targetRecordId));
        }

        if (parents.Count == 0)
            return InheritedAccessPermission.Answer.NoParent; // parentless: the row's own value is the user's (round 81)

        try
        {
            var hostColumns = await _columnProbe(hostEntityLogicalName, ct).ConfigureAwait(false);
            if (!hostColumns.Contains(InheritedAccessPermission.Column))
            {
                // Writing a column the environment lacks would fail the create; the schema script adds it.
                _logger.LogWarning(
                    "{Host} has no {Column} column in this environment; its inherited Access Permission is not written.",
                    hostEntityLogicalName, InheritedAccessPermission.Column);
                return InheritedAccessPermission.Answer.Undetermined("the table has no such column in this environment") with { Faulted = true };
            }

            var walk = ParentLineageWalk.ForAccessPermission(_entityService, _columnProbe);
            var answer = await InheritedAccessPermission.ResolveAsync(
                walk, parents, ct, self == Guid.Empty ? null : (hostEntityLogicalName, self)).ConfigureAwait(false);
            if (answer.Status == ParentTopsStatus.Undetermined)
            {
                _logger.LogWarning(
                    "[INHERITED-ACCESS-PERMISSION] What a {Host} filed under {Parents} takes from them cannot be told: {Reason}. " +
                    "A row created or changed now is written without its inherited Access Permission, and the secure-child " +
                    "reconciliation job corrects it within its cycle.",
                    hostEntityLogicalName, string.Join(", ", parents.Select(p => $"{p.Table} {p.Id:D}")),
                    onlyAsking && answer.Faulted ? "a record on its filing could not be read" : answer.Reason);
            }

            return answer;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(onlyAsking ? null : ex,
                "[INHERITED-ACCESS-PERMISSION] A {Host}'s inherited Access Permission could not be resolved ({ExceptionType}). A row " +
                "created or changed now is written without it, and the secure-child reconciliation job corrects it within its cycle.",
                hostEntityLogicalName, ex.GetType().Name);
            return InheritedAccessPermission.Answer.Undetermined("its parents could not be read (a fault)") with { Faulted = true };
        }
    }

    /// <summary>
    /// A failed derivation as a stamping outcome: its message, permanence and refusal kind. A failure that carries no kind is
    /// <see cref="CoreAncestorRefusalKind.Transient"/> only when it is not permanent (ebilling-r1 task 026 fix-round-2, uac-r2
    /// K4): a permanent error built with the public constructor is never labelled a transient fault.
    /// </summary>
    internal static CoreAncestorStampOutcome StampFailureOf(CoreAncestorResult result) =>
        CoreAncestorStampOutcome.Failed(result.Error ?? "Core-ancestor derivation failed.") with
        {
            IsPermanent = result.IsPermanent,
            RefusalKind = result.RefusalKind ?? (result.IsPermanent ? null : CoreAncestorRefusalKind.Transient),
        };

    private async Task<(CoreAncestorResult? Result, IReadOnlySet<string>? HostColumns, CoreAncestorStampOutcome? Failure)>
        DeriveAndProbeAsync(
            string hostEntityLogicalName,
            string targetEntityLogicalName,
            Guid targetRecordId,
            CancellationToken ct,
            CoreAncestorResult? alreadyDerived = null)
    {
        // Ontology task 042 (K2): a caller that has ALREADY derived this target's stamps (a writer that needed the core before it could
        // build its payload) hands the successful result in, so the derivation is not paid for twice. A failed or absent result derives here.
        // Reused only when it SUCCEEDED and was derived for THIS target (case-insensitive entity, same id): a result built with the public
        // constructor, or derived for another record, can carry no target and is never reused (uac-r2 re-check F1). Everything else derives here.
        var result = alreadyDerived is { Succeeded: true, For: { } derivedFor }
            && string.Equals(derivedFor.Entity, targetEntityLogicalName, StringComparison.OrdinalIgnoreCase)
            && derivedFor.Id == targetRecordId
            ? alreadyDerived
            : await ResolveStampsAsync(targetEntityLogicalName, targetRecordId, ct).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return (null, null, StampFailureOf(result));
        }

        if (result.Stamps.Count == 0)
        {
            // Nothing to apply — skip the host probe entirely rather than pay a metadata call to
            // discover columns we will not write.
            return (result, EmptyColumns, null);
        }

        IReadOnlySet<string> hostColumns;
        try
        {
            hostColumns = await _columnProbe(hostEntityLogicalName, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // An unreadable host column set would make EVERY ancestor look unstampable — silently
            // downgrading a derivation success into a total inheritance loss. Fail closed instead.
            _logger.LogError(ex,
                "Core-ancestor host column probe failed for {Host}; failing closed per NFR-01.",
                hostEntityLogicalName);
            return (null, null, CoreAncestorStampOutcome.Failed(
                $"Could not read metadata for host '{hostEntityLogicalName}': {ex.Message}"));
        }

        return (result, hostColumns, null);
    }

    private static readonly IReadOnlySet<string> EmptyColumns =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// What a caller of <see cref="CoreAncestorResolver.ResolveStampsAsync"/> does with the answer (GitHub #2002). It selects the
/// log level of the "carries no core-ancestor stamp" line only; it never changes a status, a stamp or an access decision.
/// </summary>
public enum CoreAncestorIntent
{
    /// <summary>A record is written against the target (the default): a target with no root logs at Warning.</summary>
    Write = 0,

    /// <summary>The answer is only read (a reconciliation scan, an index lookup): nothing is written against the target, so
    /// a target with no root logs at Debug.</summary>
    ReadOnly = 1,
}

/// <summary>
/// Outcome of a core-ancestor derivation. A closed set of DISTINCT states — collapsing any two of them
/// produces either blocked valid writes or silently unstamped children.
/// </summary>
public enum CoreAncestorStatus
{
    /// <summary>Target is itself CORE. The stamp is the target; its own parents are NOT ancestors.</summary>
    CoreTarget,

    /// <summary>Target is CHILD and carried at least one core-ancestor stamp.</summary>
    Derived,

    /// <summary>Target is CHILD and every core-ancestor lookup is null. Legitimate; confers nothing.</summary>
    NoAncestor,

    /// <summary>
    /// Target is neither CORE nor an intermediate with known root columns (organization, contact, account). Since task
    /// 156 budget, agreement and report card are DERIVED from their own root columns.
    /// </summary>
    Unclassified,

    /// <summary>Derivation failed. The caller MUST NOT create the child unstamped (NFR-01).</summary>
    Error,
}

/// <summary>Result of <see cref="CoreAncestorResolver.ResolveStampsAsync"/>.</summary>
public sealed record CoreAncestorResult(
    CoreAncestorStatus Status,
    IReadOnlyList<CoreAncestorStamp> Stamps,
    string? Error)
{
    /// <summary>True when the caller may proceed with the write.</summary>
    public bool Succeeded => Status != CoreAncestorStatus.Error;

    /// <summary>
    /// Ontology task 142: on an <see cref="CoreAncestorStatus.Error"/>, true when the failure is a DATA condition a retry does not
    /// change (the target names two different records of one root table, or the target row does not exist), false for a fault (a
    /// timeout, a throttle, a metadata read). Either way the caller does not write; a caller that reports the failure may say
    /// "cannot" rather than "try again". Additive: <see cref="Status"/> stays <see cref="CoreAncestorStatus.Error"/>, so every
    /// caller that checks <see cref="Succeeded"/> is unchanged.
    /// </summary>
    public bool IsPermanent { get; init; }

    /// <summary>The target this result was derived for, set by <see cref="CoreAncestorResolver.ResolveStampsAsync"/>; <c>DecisionRecordWriter</c> sets it to
    /// a budget revision whose budget it was derived for. A result with
    /// no target (built with the public constructor) is never reused by <c>StampAsync(..., alreadyDerived)</c> (ontology task 042).</summary>
    internal (string Entity, Guid Id)? For { get; init; }

    /// <summary>
    /// ebilling-r1 task 026 fix-round-1: on an <see cref="CoreAncestorStatus.Error"/>, WHY the derivation failed, so a writer can say
    /// "ambiguous" for a target that names more than one root without reading the message. <see langword="null"/> on success.
    /// Additive: <see cref="Status"/>, <see cref="Stamps"/>, <see cref="Error"/> and <see cref="IsPermanent"/> are unchanged for every
    /// caller (<see cref="CoreAncestorRefusalKind.Transient"/> exactly when <see cref="IsPermanent"/> is false).
    /// </summary>
    public CoreAncestorRefusalKind? RefusalKind { get; init; }

    /// <summary>The exception of a read of the target row that failed, so a caller can tell a denied read from another fault;
    /// <see langword="null"/> otherwise. Never rendered (data-onboarding slice 4e-2).</summary>
    internal Exception? Fault { get; init; }

    internal static CoreAncestorResult Failed(string error) =>
        new(CoreAncestorStatus.Error, [], error) { RefusalKind = CoreAncestorRefusalKind.Transient };

    internal static CoreAncestorResult Refused(string error, CoreAncestorRefusalKind kind) =>
        Failed(error) with { IsPermanent = true, RefusalKind = kind };

}

/// <summary>
/// ebilling-r1 task 026 fix-round-1: why a core-ancestor derivation failed (<see cref="CoreAncestorResult.RefusalKind"/>).
/// </summary>
public enum CoreAncestorRefusalKind
{
    /// <summary>A fault (a read or metadata failure, a throttle, a caller error): a retry may succeed. Not permanent.</summary>
    Transient,

    /// <summary>The target row does not exist. Permanent.</summary>
    NotFound,

    /// <summary>
    /// The target names more than one root: two different records of one root table, or, for a
    /// <see cref="CoreAncestorResolver.SingleRootIntermediates"/> table, more than one core record. Permanent.
    /// </summary>
    MultipleRoots,
}

/// <summary>
/// Outcome of a converged writer's single stamping call — derivation, host-column probe, and application
/// collapsed into one result the writer must inspect before it writes.
/// </summary>
/// <param name="Status">Derivation status; <see cref="CoreAncestorStatus.Error"/> means DO NOT WRITE.</param>
/// <param name="Stamps">Ancestors that were applied (or, from <c>DeriveForHostAsync</c>, are the caller's to apply).</param>
/// <param name="Unstampable">
/// Ancestors derived but NOT written because the host entity has no column for them. A real hole in child
/// inheritance (F-050-2), surfaced rather than swallowed — never a reason to abort the write.
/// </param>
/// <param name="Error">Populated only when <see cref="Status"/> is <see cref="CoreAncestorStatus.Error"/>.</param>
public sealed record CoreAncestorStampOutcome(
    CoreAncestorStatus Status,
    IReadOnlyList<CoreAncestorStamp> Stamps,
    IReadOnlyList<string> Unstampable,
    string? Error)
{
    /// <summary>True when the caller may proceed with the write.</summary>
    public bool Succeeded => Status != CoreAncestorStatus.Error;

    /// <summary>
    /// Task 173 (owner round 81): the <c>sprk_accesspermission</c> the host row takes from the records it is filed under —
    /// already applied by <c>StampAsync</c>; a <c>DeriveForHostAsync</c> caller emits it in its own payload. <see langword="null"/>
    /// when the row takes none (not a To Do / Event / Communication / Document, parentless, or undetermined): write
    /// nothing then.
    /// </summary>
    public int? InheritedAccessPermission { get; init; }

    /// <summary>On a failure, true when it is a data condition, not a fault (<see cref="CoreAncestorResult.IsPermanent"/>).</summary>
    public bool IsPermanent { get; init; }

    /// <summary>On a failure, why (<see cref="CoreAncestorResult.RefusalKind"/>); <see langword="null"/> on success.</summary>
    public CoreAncestorRefusalKind? RefusalKind { get; init; }

    internal static CoreAncestorStampOutcome Failed(string error) =>
        new(CoreAncestorStatus.Error, [], [], error) { RefusalKind = CoreAncestorRefusalKind.Transient };
}
