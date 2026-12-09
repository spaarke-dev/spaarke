using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>Where a backfilled document's file sits against the container its new filing belongs in (task 158 part 2C2).</summary>
internal enum DocumentContainerFinding
{
    /// <summary>The target container is the drive the file sits in now: nothing moves.</summary>
    Stays,

    /// <summary>The target container is another, non-secure container: the relocator will move the file after the write.</summary>
    Relocates,

    /// <summary>The target resolves to a SECURE container other than the drive the file sits in: the file will cross into it. The
    /// task's escalation trigger.</summary>
    RelocatesToSecure,

    /// <summary>The target container could not be decided (two different secure containers, a refusal, or a read that failed).</summary>
    Undecided,

    /// <summary>The document records no drive: there is no file to move.</summary>
    NoFile,
}

/// <summary>What one filled or reshaped document's new filing means for the external plane, Access Permission and its file
/// (ids and flags only).</summary>
/// <param name="ExternalColumns">The columns the write sets whose record has an external path today.</param>
/// <param name="External"><see langword="true"/>: at least one such record. <see langword="null"/>: a record's path could not be
/// read, so it is not known.</param>
/// <param name="RestrictedTarget">A record the write files the document to is Restricted (<see langword="null"/>: not readable).</param>
/// <param name="Container">Where the file stands against the target container.</param>
internal sealed record EmailDocumentEnrichment(
    IReadOnlyList<string> ExternalColumns,
    bool? External,
    bool? RestrictedTarget,
    DocumentContainerFinding Container);

/// <summary>Task 158 round 5e (item 2, uac-r2 option b): the pending documents of one marked communication, counted for the dry
/// run. <paramref name="OnSecure"/>: owned in the Secure Record business unit (a proxy: it may over-count; a person may be needed
/// to move them); <paramref name="Unknown"/>: their owner could not be read or the Secure Record unit could not be decided.</summary>
internal readonly record struct PendingOnSecureCount(int OnSecure, int Unknown);

/// <summary>Task 158 round 6 (item 3, uac-r2): the pending documents of one marked communication filed now to an effectively
/// Restricted record (<see cref="EmailDocumentFilingMirror.EffectivelyRestrictedAsync"/>), which the no-person retry holds for a
/// person (<paramref name="OnRestricted"/>: a proxy, it may over-count — the move may keep the document on that record);
/// <paramref name="Unknown"/>: the document's filing, or whether one of its records is Restricted, could not be read.</summary>
internal readonly record struct PendingOnRestrictedCount(int OnRestricted, int Unknown);

/// <summary>The Dataverse reads the enrichment makes, as delegates so a test stands its own records behind them.</summary>
/// <param name="SecureBusinessUnit">Task 158 round 5e (item 2): THE Secure Record business unit
/// (<see cref="SecureRecordOwnerTeam.ResolveSecureBusinessUnitAsync"/>); <see langword="null"/>: not composed, every pending
/// document is counted as not known.</param>
/// <param name="OwningBusinessUnitOfDocument">Task 158 round 5e (item 2): a document's <c>owningbusinessunit</c> (app-only, read
/// only); <see langword="null"/>: not composed.</param>
/// <param name="FiledRecordsOfDocument">Task 158 round 6 (item 3): the records a document is filed to now, through every filing
/// link (<see cref="EmailDocumentFilingMirror.FiledRecordsOf"/>; app-only, read only); <see langword="null"/>: not composed.</param>
/// <param name="EffectivelyRestricted">Task 158 round 6 (item 3): whether a record is effectively Restricted, THE mirror's own
/// answer (<see cref="EmailDocumentFilingMirror.EffectivelyRestrictedAsync"/>; <see langword="null"/> answer: could not be read);
/// <see langword="null"/>: not composed.</param>
internal sealed record EmailDocumentEnrichmentSources(
    Func<ExternalGrantRootType, Guid, CancellationToken, Task<bool>> HasActiveGrantOnRoot,
    Func<Guid, CancellationToken, Task<Guid?>> RequesterOfServiceRequest,
    Func<Guid, CancellationToken, Task<bool>> ContactHasActiveGrant,
    Func<string, Guid, CancellationToken, Task<ContainerDecision>> ContainerOf,
    Func<string, Guid, CancellationToken, Task<int?>> AccessPermissionOf,
    Func<CancellationToken, Task<(Guid? Id, bool Ambiguous)>>? SecureBusinessUnit = null,
    Func<Guid, CancellationToken, Task<Guid?>>? OwningBusinessUnitOfDocument = null,
    Func<Guid, CancellationToken, Task<IReadOnlySet<(string Table, Guid Id)>>>? FiledRecordsOfDocument = null,
    Func<string, Guid, CancellationToken, Task<bool?>>? EffectivelyRestricted = null)
{
    /// <summary>Task 158 round 5e (item 2): these sources with the two pending-owner reads through <paramref name="appOnly"/> (the
    /// BFF's own identity; reads only): the Secure Record unit by <see cref="SecureRecordOwnerTeam.ResolveSecureBusinessUnitAsync"/>
    /// and a document's <c>owningbusinessunit</c>.</summary>
    internal EmailDocumentEnrichmentSources WithPendingOwnerReads(IGenericEntityService appOnly, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(appOnly);
        ArgumentNullException.ThrowIfNull(configuration);
        return this with
        {
            SecureBusinessUnit = ct => SecureRecordOwnerTeam.ResolveSecureBusinessUnitAsync(appOnly, configuration, ct),
            OwningBusinessUnitOfDocument = async (document, ct) =>
            {
                var row = await appOnly.RetrieveAsync("sprk_document", document, ["owningbusinessunit"], ct).ConfigureAwait(false);
                return row?.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("owningbusinessunit")?.Id;
            },
        };
    }

    /// <summary>Task 158 round 6 (item 3): these sources with the two pending-on-Restricted reads through <paramref name="appOnly"/>
    /// (the BFF's own identity; reads only): a document's filing links, and THE mirror's effective-Restricted answer.</summary>
    internal EmailDocumentEnrichmentSources WithPendingRestrictedReads(IGenericEntityService appOnly, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(appOnly);
        ArgumentNullException.ThrowIfNull(logger);
        return this with
        {
            FiledRecordsOfDocument = async (document, ct) =>
            {
                var row = await appOnly.RetrieveAsync("sprk_document", document, [.. EmailDocumentFilingMirror.FilingLinkColumns], ct)
                    .ConfigureAwait(false);
                return EmailDocumentFilingMirror.FiledRecordsOf(row);
            },
            EffectivelyRestricted = (table, id, ct) => EmailDocumentFilingMirror.EffectivelyRestrictedAsync(appOnly, logger, table, id, ct),
        };
    }
}

/// <summary>
/// spaarkeai-word-add-in-r1 task 158 part 2C2 (spa-r4 items b and c, the POML's escalation trigger): what the records a backfill
/// would file documents to mean — an external path, a Restricted Access Permission, a secure container — computed in the BFF,
/// read-only, ids and flags only. One instance serves one run: each record and each contact is read once.
/// </summary>
/// <remarks>
/// <para><b>External path</b> (one definition, written into every report). A record has an external path when (a) it is a matter,
/// project or work assignment with at least one ACTIVE <c>sprk_externalrecordaccess</c> grant
/// (<c>ExternalGrantLifecycle.QueryActiveRowsForRootAsync</c>, top 1), or (b) it is a service request whose requester
/// (<c>ExternalDataService.GetServiceRequestRequesterAsync</c>, <c>sprk_requestedby</c>) holds at least one active external grant
/// (<c>ExternalGrantLifecycle.QueryActiveRowsForContactAsync</c>, top 1). A contact stores no "is external" flag (the flag is on the
/// system user), so holding an active grant IS what makes a contact external here. A document counts when ANY record its write sets
/// — its governing record in the direct column or a record in a <c>sprk_related*</c> column — has such a path. An invoice, an event,
/// an organization or a contact is no grant root and has none.</para>
/// <para><b>Restricted.</b> The mirror and the document write path hold NO Restricted veto on a TARGET (a document filed to a
/// Restricted record is written like any other; only <c>Follows</c> decides which documents move). The report only COUNTS the
/// documents whose written records hold <c>sprk_accesspermission</c> = Restricted, as information. A move with no person OFF an
/// effectively Restricted record is held for a person (task 158 round 6 item 3); <see cref="PendingOnRestrictedAsync"/> counts
/// the pending documents it may hold.</para>
/// <para><b>Container.</b> The container the new filing belongs in is <c>RecordContainerResolver.ResolveForRecordAsync</c> over the
/// records the write sets that are ownership parents (a secure one wins; two different secure ones are undecided; with none secure,
/// the governing record's fallback container). It is compared with the document's current <c>sprk_graphdriveid</c>. The file itself is
/// moved later by <c>DocumentContainerRelocator</c>, not by the backfill. Dataverse reads only; a resolution that cannot be decided is
/// <see cref="DocumentContainerFinding.Undecided"/>.</para>
/// <para>Component Justification (CLAUDE.md §11): (1) Existing — <c>ExternalGrantLifecycle</c>, <c>ExternalDataService</c> and
/// <c>RecordContainerResolver</c> each answer one of the questions for one record. (2) Extension — none of them takes a document, a
/// run or a cache, and putting a run-shaped reader in any of them would give an external-access or resolver file a mirror-report
/// concern; this class only asks them, once per record, and adds no read of its own except the Restricted flag. (3) Cost of doing
/// nothing — spa-r4 cannot size the external plane's exposure and uac-r2's escalation trigger (a file crossing into a secure
/// container) is invisible before an Apply.</para>
/// </remarks>
internal sealed class EmailDocumentBackfillEnrichment
{
    private readonly EmailDocumentEnrichmentSources _sources;
    private readonly ILogger<EmailDocumentBackfillEnrichment> _logger;
    private readonly Dictionary<(string Table, Guid Id), Task<Read<bool?>>> _externalByRecord = new();
    private readonly Dictionary<Guid, Task<Read<bool>>> _externalByContact = new();
    private readonly Dictionary<(string Table, Guid Id), Task<Read<int?>>> _accessByRecord = new();
    private readonly Dictionary<(string Table, Guid Id), Task<Read<ContainerDecision>>> _containerByRecord = new();
    private readonly Dictionary<(string Table, Guid Id), Task<Read<bool?>>> _restrictedByRecord = new();
    private Task<Read<(Guid? Id, bool Ambiguous)>>? _secureBusinessUnit;

    /// <summary>What one read answered: <paramref name="Known"/> false = it threw (logged), so nothing is known.</summary>
    private readonly record struct Read<T>(bool Known, T Value);

    internal EmailDocumentBackfillEnrichment(EmailDocumentEnrichmentSources sources, ILogger<EmailDocumentBackfillEnrichment> logger)
    {
        _sources = sources ?? throw new ArgumentNullException(nameof(sources));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The production reads: the external grant table, the service request's requester, the container resolver and the
    /// record's stored Access Permission.</summary>
    public EmailDocumentBackfillEnrichment(
        DataverseWebApiClient dataverse,
        ExternalDataService external,
        RecordContainerResolver containers,
        IGenericEntityService appOnly,
        IConfiguration configuration,
        ILogger<EmailDocumentBackfillEnrichment> logger)
        : this(Production(dataverse, external, containers, appOnly).WithPendingOwnerReads(appOnly, configuration)
            .WithPendingRestrictedReads(appOnly, logger), logger)
    {
    }

    private static EmailDocumentEnrichmentSources Production(
        DataverseWebApiClient dataverse, ExternalDataService external, RecordContainerResolver containers, IGenericEntityService appOnly)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(external);
        ArgumentNullException.ThrowIfNull(containers);
        ArgumentNullException.ThrowIfNull(appOnly);
        return new EmailDocumentEnrichmentSources(
            async (root, id, ct) => (await ExternalGrantLifecycle.QueryActiveRowsForRootAsync(dataverse, root, id, top: 1, ct).ConfigureAwait(false)).Count > 0,
            (serviceRequest, ct) => external.GetServiceRequestRequesterAsync(serviceRequest, ct),
            async (contact, ct) => (await ExternalGrantLifecycle.QueryActiveRowsForContactAsync(dataverse, contact, top: 1, ct).ConfigureAwait(false)).Count > 0,
            (table, id, ct) => containers.ResolveForRecordAsync(table, id, ct),
            async (table, id, ct) =>
            {
                var row = await appOnly.RetrieveAsync(table, id, [InheritedAccessPermission.Column], ct).ConfigureAwait(false);
                return row.GetAttributeValue<Microsoft.Xrm.Sdk.OptionSetValue>(InheritedAccessPermission.Column)?.Value;
            });
    }

    /// <summary>
    /// What the written records of every document that the backfill filled or reshaped (applied or would) mean. A document the
    /// backfill left, skipped or could not write is not enriched.
    /// </summary>
    internal async Task<IReadOnlyDictionary<Guid, EmailDocumentEnrichment>> EnrichAsync(
        EmailDocumentBackfillResult backfill, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(backfill);
        var result = new Dictionary<Guid, EmailDocumentEnrichment>();
        foreach (var document in backfill.Documents.Where(d => IsFillOrReshape(d.Outcome)))
        {
            ct.ThrowIfCancellationRequested();
            var written = backfill.Targets.Where(t => document.ColumnsChanged.Contains(t.Column, StringComparer.Ordinal)).ToArray();
            result[document.DocumentId] = await EnrichOneAsync(document, written, ct).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// Task 158 round 5e (item 2, uac-r2 option b, conditions 1-3): of <paramref name="pending"/> (the documents a marked
    /// communication's retry marker lists), how many are owned in the Secure Record business unit — THE shared rule,
    /// <see cref="SecureRecordOwnerTeam.IsInSecureBusinessUnit"/> over <see cref="SecureRecordOwnerTeam.ResolveSecureBusinessUnitAsync"/>
    /// (read once per run), the same pair the ownership resolver, the share synchronizer and the reconciler use. A proxy for "the
    /// no-person retry cannot move it off its secure record": it may over-count (the move may keep it under a secure record), never
    /// under-counts a document it could read. Reads only, app-only; nothing is written. A document whose owner cannot be read, or
    /// every document when the Secure Record unit cannot be decided, is counted <see cref="PendingOnSecureCount.Unknown"/>, never
    /// dropped. Never throws (cancellation aside).
    /// </summary>
    internal async Task<PendingOnSecureCount> PendingOnSecureAsync(IReadOnlyList<Guid> pending, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pending);
        if (pending.Count == 0)
            return default;

        if (_sources.SecureBusinessUnit is not { } secureBusinessUnit || _sources.OwningBusinessUnitOfDocument is not { } owningBusinessUnitOf)
        {
            _logger.LogWarning("Email-document backfill report: the pending documents' owners are not read in this composition; "
                + "{Count} reported as not known.", pending.Count);
            return new PendingOnSecureCount(0, pending.Count);
        }

        _secureBusinessUnit ??= ReadAsync(() => secureBusinessUnit(ct), "Secure Record business unit", Guid.Empty);
        var secure = await _secureBusinessUnit.ConfigureAwait(false);
        if (!secure.Known || secure.Value.Ambiguous)
        {
            _logger.LogWarning("Email-document backfill report: the Secure Record business unit could not be decided; {Count} pending "
                + "document(s) reported as not known.", pending.Count);
            return new PendingOnSecureCount(0, pending.Count);
        }

        if (secure.Value.Id is not { } secureId)
            return default; // this environment has no Secure Record business unit: no document is owned in it

        var onSecure = 0;
        var unknown = 0;
        foreach (var document in pending)
        {
            ct.ThrowIfCancellationRequested();
            var owner = await ReadAsync(() => owningBusinessUnitOf(document, ct), "owning business unit", document).ConfigureAwait(false);
            switch (owner.Known ? SecureRecordOwnerTeam.IsInSecureBusinessUnit(owner.Value, secureId) : null)
            {
                case true:
                    onSecure++;
                    break;
                case null:
                    unknown++;
                    break;
            }
        }

        return new PendingOnSecureCount(onSecure, unknown);
    }

    /// <summary>
    /// Task 158 round 6 (item 3, uac-r2 ruling): of <paramref name="pending"/> (the documents a marked communication's retry marker
    /// lists), how many are filed now to at least one effectively Restricted record — THE mirror's answer
    /// (<see cref="EmailDocumentFilingMirror.EffectivelyRestrictedAsync"/>), read once per record per run. The no-person retry holds
    /// a move off such a record for a person, so these may need one. A proxy: it may over-count (the move may keep the document on
    /// that record). Reads only, app-only; nothing is written. A document whose filing cannot be read, or one with no Restricted
    /// record but a record whose answer cannot be read, is counted <see cref="PendingOnRestrictedCount.Unknown"/>, never dropped
    /// and never silently counted as Restricted. Never throws (cancellation aside).
    /// </summary>
    internal async Task<PendingOnRestrictedCount> PendingOnRestrictedAsync(IReadOnlyList<Guid> pending, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pending);
        if (pending.Count == 0)
            return default;

        if (_sources.FiledRecordsOfDocument is not { } filedRecordsOf || _sources.EffectivelyRestricted is not { } effectivelyRestricted)
        {
            _logger.LogWarning("Email-document backfill report: whether the pending documents are on a Restricted record is not read in "
                + "this composition; {Count} reported as not known.", pending.Count);
            return new PendingOnRestrictedCount(0, pending.Count);
        }

        var onRestricted = 0;
        var unknown = 0;
        foreach (var document in pending)
        {
            ct.ThrowIfCancellationRequested();
            var filed = await ReadAsync(() => filedRecordsOf(document, ct), "filing", document).ConfigureAwait(false);
            if (!filed.Known)
            {
                unknown++;
                continue;
            }

            var restricted = false;
            var notKnown = false;
            foreach (var (table, id) in filed.Value)
            {
                var read = await Cached(_restrictedByRecord, (table, id), () => effectivelyRestricted(table, id, ct), "effective Restricted", id)
                    .ConfigureAwait(false);
                if (read.Known && read.Value == true)
                {
                    restricted = true;
                    break;
                }

                if (!read.Known || read.Value is null)
                    notKnown = true;
            }

            if (restricted)
                onRestricted++;
            else if (notKnown)
                unknown++;
        }

        return new PendingOnRestrictedCount(onRestricted, unknown);
    }

    private static bool IsFillOrReshape(BackfillDocumentOutcome outcome) =>
        outcome is BackfillDocumentOutcome.Filled or BackfillDocumentOutcome.WouldFill
            or BackfillDocumentOutcome.Reshaped or BackfillDocumentOutcome.WouldReshape;

    private async Task<EmailDocumentEnrichment> EnrichOneAsync(
        EmailDocumentBackfillFact document, IReadOnlyList<BackfillTargetRecord> written, CancellationToken ct)
    {
        var externalColumns = new List<string>();
        var externalUnknown = false;
        var restricted = false;
        var restrictedUnknown = false;
        foreach (var target in written)
        {
            switch (await HasExternalPathAsync(target.Table, target.RecordId, ct).ConfigureAwait(false))
            {
                case true:
                    externalColumns.Add(target.Column);
                    break;
                case null:
                    externalUnknown = true;
                    break;
            }

            switch (await AccessPermissionOfAsync(target.Table, target.RecordId, ct).ConfigureAwait(false))
            {
                case InheritedAccessPermission.Restricted:
                    restricted = true;
                    break;
                case null:
                    restrictedUnknown = true;
                    break;
            }
        }

        return new EmailDocumentEnrichment(
            externalColumns,
            External: externalColumns.Count > 0 ? true : externalUnknown ? null : false,
            RestrictedTarget: restricted ? true : restrictedUnknown ? null : false,
            await ContainerFindingAsync(document, written, ct).ConfigureAwait(false));
    }

    private async Task<bool?> HasExternalPathAsync(string table, Guid id, CancellationToken ct)
    {
        var read = await Cached(_externalByRecord, (table.Trim().ToLowerInvariant(), id), async () =>
        {
            if (TryRootType(table, out var root))
                return (bool?)await _sources.HasActiveGrantOnRoot(root, id, ct).ConfigureAwait(false);

            if (!string.Equals(table, "sprk_servicerequest", StringComparison.OrdinalIgnoreCase))
                return false;

            var requester = await _sources.RequesterOfServiceRequest(id, ct).ConfigureAwait(false);
            if (requester is not { } contact || contact == Guid.Empty)
                return false;

            // A requester whose grants could not be read leaves the request's path unknown, never "none".
            var grants = await Cached(_externalByContact, contact, () => _sources.ContactHasActiveGrant(contact, ct), "contact grants", contact)
                .ConfigureAwait(false);
            return grants.Known ? grants.Value : null;
        }, "external path", id).ConfigureAwait(false);
        return read.Known ? read.Value : null;
    }

    private async Task<int?> AccessPermissionOfAsync(string table, Guid id, CancellationToken ct)
    {
        var read = await Cached(_accessByRecord, (table.Trim().ToLowerInvariant(), id), () => _sources.AccessPermissionOf(table, id, ct),
            "access permission", id).ConfigureAwait(false);

        // A record that holds no value is Standard (the stored column is empty until a narrowing is set); only a failed read is "not known".
        return read.Known ? read.Value ?? InheritedAccessPermission.Standard : null;
    }

    private async Task<ContainerDecision?> ContainerOfAsync(string table, Guid id, CancellationToken ct)
    {
        var read = await Cached(_containerByRecord, (table.Trim().ToLowerInvariant(), id), () => _sources.ContainerOf(table, id, ct),
            "container", id).ConfigureAwait(false);
        return read.Known ? read.Value : null;
    }

    /// <summary>One read per key per run; a read that throws is logged (the id only) and answers "not known".</summary>
    private Task<Read<TValue>> Cached<TKey, TValue>(
        Dictionary<TKey, Task<Read<TValue>>> cache, TKey key, Func<Task<TValue>> read, string what, Guid id)
        where TKey : notnull
    {
        if (cache.TryGetValue(key, out var held))
            return held;

        return cache[key] = ReadAsync(read, what, id);
    }

    private async Task<Read<TValue>> ReadAsync<TValue>(Func<Task<TValue>> read, string what, Guid id)
    {
        try
        {
            return new Read<TValue>(true, await read().ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Email-document backfill report: the {What} of record or contact {Id} could not be read; reported as not known.",
                what, id);
            return new Read<TValue>(false, default!);
        }
    }

    private static bool TryRootType(string table, out ExternalGrantRootType root)
    {
        switch (table.Trim().ToLowerInvariant())
        {
            case "sprk_matter":
                root = ExternalGrantRootType.Matter;
                return true;
            case "sprk_project":
                root = ExternalGrantRootType.Project;
                return true;
            case "sprk_workassignment":
                root = ExternalGrantRootType.WorkAssignment;
                return true;
            default:
                root = default;
                return false;
        }
    }

    private async Task<DocumentContainerFinding> ContainerFindingAsync(
        EmailDocumentBackfillFact document, IReadOnlyList<BackfillTargetRecord> written, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(document.GraphDriveId))
            return DocumentContainerFinding.NoFile;

        var secure = new HashSet<string>(StringComparer.Ordinal);
        string? fallback = null;
        foreach (var target in written)
        {
            var governing = target.RecordId == document.TargetRecordId
                            && string.Equals(target.Table, document.TargetTable, StringComparison.OrdinalIgnoreCase);
            if (!governing && !RecordOwnershipResolver.IsOwnershipParent(target.Table))
                continue;

            if (await ContainerOfAsync(target.Table, target.RecordId, ct).ConfigureAwait(false) is not { } decision)
                return DocumentContainerFinding.Undecided;

            switch (decision.Outcome)
            {
                case ContainerDecisionOutcome.ResolvedSecure when !string.IsNullOrWhiteSpace(decision.ContainerId):
                    secure.Add(decision.ContainerId.Trim());
                    break;
                case ContainerDecisionOutcome.ResolvedFallback when governing && !string.IsNullOrWhiteSpace(decision.ContainerId):
                    fallback = decision.ContainerId.Trim();
                    break;
                default:
                    // A refusal, or no container for a record that has to have one: never guessed.
                    if (governing || decision.Outcome == ContainerDecisionOutcome.FailClosed)
                        return DocumentContainerFinding.Undecided;
                    break;
            }
        }

        if (secure.Count > 1)
            return DocumentContainerFinding.Undecided;

        var current = document.GraphDriveId.Trim();
        if (secure.Count == 1)
        {
            return string.Equals(secure.Single(), current, StringComparison.Ordinal)
                ? DocumentContainerFinding.Stays
                : DocumentContainerFinding.RelocatesToSecure;
        }

        if (fallback is null)
            return DocumentContainerFinding.Undecided;

        return string.Equals(fallback, current, StringComparison.Ordinal) ? DocumentContainerFinding.Stays : DocumentContainerFinding.Relocates;
    }
}
