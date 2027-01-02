using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Workspace;

/// <summary>
/// Server-side helper that mirrors the semantics of
/// <c>PolymorphicResolverService.applyResolverFields</c> for the <c>sprk_todo</c>
/// entity (smart-todo-decoupling-r3, ADR-024), and, through the same code, for every host table in
/// <see cref="RegardingLookupsByHostTable"/> (spaarke-ontology-platform-r1 task 141, D-133).
/// </summary>
/// <remarks>
/// <para>
/// <strong>Host tables (task 141, D-133).</strong> The one regarding builder serves <c>sprk_todo</c>,
/// <c>sprk_signal</c> and <c>sprk_decisionrecord</c>. Each host table has its own map of supported regarding
/// parents to its own specific lookups (<see cref="RegardingLookupsByHostTable"/>); everything else (the
/// ADR-024 mutual-exclusion guard, the resolver pair, the record URL, the untyped-pair tolerance and the
/// core-ancestor stamp) is the same code for every host. <c>sprk_todo</c> behaviour is unchanged.
/// <c>sprk_event</c> is not a host here: <c>TaskActionCore</c> owns its typed lookup and reuses only
/// <see cref="ApplyResolverPairAsync"/>.
/// </para>
///
/// <para>
/// <strong>Untyped pair.</strong> A parent whose table has no active <c>sprk_recordtype_ref</c> row (on
/// spaarkedev1, <c>sprk_communication</c>) gets the pair without a type: id, name and url only. That is a
/// valid pair, never an error (D-133), on every host. A catalog read that FAULTS is not "no row": it throws, is never
/// cached, and the caller does not create the row (task 141 review F1).
/// </para>
///
/// <para>
/// <c>sprk_todo</c> has 14 entity-specific regarding lookups
/// (<c>sprk_regardingmatter</c>, <c>sprk_regardingproject</c>, <c>sprk_regardingevent</c>,
/// <c>sprk_regardingcommunication</c>, <c>sprk_regardingworkassignment</c>,
/// <c>sprk_regardinginvoice</c>, <c>sprk_regardingbudget</c>, <c>sprk_regardinganalysis</c>,
/// <c>sprk_regardingorganization</c>, <c>sprk_regardingcontact</c>,
/// <c>sprk_regardingdocument</c>, <c>sprk_regardingreportcard</c>, and since spaarke-ip-module-r1 task 032 <c>sprk_regardingipfamily</c>,
/// <c>sprk_regardingipright</c>) and 4 denormalized resolver fields
/// (<c>sprk_regardingrecordtype</c>, <c>sprk_regardingrecordid</c>,
/// <c>sprk_regardingrecordname</c>, <c>sprk_regardingrecordurl</c>).
/// </para>
///
/// <para>
/// <strong>ADR-024 invariants enforced here:</strong>
/// </para>
/// <list type="bullet">
///   <item>At MOST ONE specific regarding lookup is populated at a time.</item>
///   <item>The four resolver fields are populated atomically alongside the
///         specific lookup — never independently.</item>
/// </list>
///
/// <para>
/// <strong>Portability:</strong> No hard-coded org URLs or tenant ids. Record-URL is
/// built relative to <c>/main.aspx</c>; the model-driven app resolves the host
/// origin at click time. <c>sprk_recordtype_ref</c> resolution goes through the
/// injected <see cref="IDataverseService"/> (which is backed by
/// <c>ServiceClient</c> / <c>IOrganizationService</c>).
/// </para>
/// </remarks>
internal sealed class TodoRegardingBuilder
{
    // ─────────────────────────────────────────────────────────────────────────
    // Field name + entity-set-name table
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Map of supported regarding parent entities to the matching
    /// <c>sprk_todo</c> specific lookup attribute.
    /// </summary>
    /// <remarks>
    /// Mirrors the 12-entity contract of the client builder (<c>TodoRegardingUpdateBuilder.ts</c>) and
    /// <c>src/solutions/SpaarkeCore/entities/sprk_todo/entity-schema.md</c>. A regarding target here is the to-do's
    /// SUBJECT (<c>RecordOwnershipContext.SubjectColumnOf</c>), which the owner question puts first.
    /// Plus the two IP targets of spaarke-ip-module-r1 task 015 (14 in all).
    /// </remarks>
    internal static readonly IReadOnlyDictionary<string, string> RegardingLookupByEntity =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_matter"] = "sprk_regardingmatter",
            ["sprk_project"] = "sprk_regardingproject",
            ["sprk_event"] = "sprk_regardingevent",
            ["sprk_communication"] = "sprk_regardingcommunication",
            ["sprk_workassignment"] = "sprk_regardingworkassignment",
            ["sprk_invoice"] = "sprk_regardinginvoice",
            ["sprk_budget"] = "sprk_regardingbudget",
            ["sprk_analysis"] = "sprk_regardinganalysis",
            ["sprk_organization"] = "sprk_regardingorganization",
            ["contact"] = "sprk_regardingcontact",
            ["sprk_document"] = "sprk_regardingdocument",
            // field-mapping-server-write-path-r1 DI-017 (#2556, owner 2026-12-10): a to-do filed under a report card names it
            // as its subject, as the client builder already writes it, so the to-do takes the report card's owner (design 15.6)
            // and the mutual-exclusion guard sees a set report-card lookup.
            ["sprk_reportcard"] = "sprk_regardingreportcard",
            // spaarke-ip-module-r1 task 032 (FR-17, owner DEF-2 2026-12-08): the IP family and the IP right (typed lookups live on
            // sprk_todo since task 015, relationships sprk_todo_RegardingIPFamily_sprk_ipfamily / _RegardingIPRight_sprk_ipright).
            // sprk_regardingipfamily is also the family stamp: a To Do regarding a right gets sprk_regardingipright here, and step
            // 3's stamp copies the right's family onto sprk_regardingipfamily (CoreAncestorResolver.StampSourceColumns, task 030).
            ["sprk_ipfamily"] = "sprk_regardingipfamily",
            ["sprk_ipright"] = "sprk_regardingipright",
        };

    /// <summary>
    /// All 14 specific regarding lookup attribute names on <c>sprk_todo</c>.
    /// Used for the multi-lookup guard.
    /// </summary>
    internal static readonly IReadOnlySet<string> AllRegardingLookups =
        new HashSet<string>(RegardingLookupByEntity.Values, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The 10 specific regarding lookups that <c>sprk_signal</c> and <c>sprk_decisionrecord</c> both carry, keyed by
    /// parent entity (live schema on spaarkedev1 after task 140, <c>notes/140-schema-delta.md</c> section 3; solution
    /// source <c>src/dataverse/solutions/SpaarkeMaster/Entities/sprk_Signal/Entity.xml</c> and <c>sprk_DecisionRecord/Entity.xml</c>).
    /// ebilling-r1 task 026 (FR-15, D-31): <c>sprk_regardinginvoiceline</c> → <c>sprk_billingevent</c> (the Invoice Line,
    /// D-18), live on spaarkedev1 2026-10-16 (<c>scripts/ebilling/Deploy-EbillingSignalLineSubjectSchema.ps1</c>).
    /// <para>This is <c>sprk_signal</c>'s whole map. <c>sprk_decisionrecord</c>'s map is this one plus the Decision-Record-only
    /// subjects (<see cref="DecisionRecordRegardingLookupByEntity"/>). A key added HERE is a Signal subject too, and the Signal
    /// readers <c>$select</c> every value of this map (<c>SignalWriter.RegardingLookupByEntity</c>), so it needs the column on
    /// <c>sprk_signal</c> as well; a subject only a Decision Record has goes in the Decision Record map instead.</para>
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> SignalAndDecisionRecordRegardingLookupByEntity =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_matter"] = "sprk_regardingmatter",
            ["sprk_communication"] = "sprk_regardingcommunication",
            ["sprk_project"] = "sprk_regardingproject",
            ["sprk_servicerequest"] = "sprk_regardingservicerequest",
            ["sprk_workassignment"] = "sprk_regardingworkassignment",
            ["sprk_todo"] = "sprk_regardingtodo",
            ["sprk_event"] = "sprk_regardingevent",
            ["sprk_invoice"] = "sprk_regardinginvoice",
            ["sprk_document"] = "sprk_regardingdocument",
            ["sprk_billingevent"] = "sprk_regardinginvoiceline",
        };

    /// <summary>
    /// The specific regarding lookups of <c>sprk_decisionrecord</c>: the ten it shares with <c>sprk_signal</c>
    /// (<see cref="SignalAndDecisionRecordRegardingLookupByEntity"/>) plus the IP right, the IP family, the import batch, the budget and
    /// the budget revision.
    /// </summary>
    /// <remarks>
    /// spaarke-ip-module-r1 task 023 criterion 4 (owner option a, 2026-12-09): a non-routine close of an IP right is recorded as a
    /// Decision Record FILED under the right (<c>sprk_regardingipright</c>) and stamped with its family (<c>sprk_regardingipfamily</c>,
    /// <see cref="Dataverse.CoreAncestorResolver.CoreAncestorLookups"/>), so the record follows the family's access. Both lookups are
    /// live on spaarkedev1 since 2026-12-09 (<c>Set-IpRegardingSchema.ps1 -Apply</c>, RemoveLink, SpaarkeMaster); the unpacked solution
    /// source sync is task 046 (DEF-13). Server-written only: the writer files through this builder and the stamp through the resolver.
    /// <para><b>Not on <c>sprk_signal</c> (uac-r2, 2026-12-09).</b> The same two columns exist on the Signal table in DEV, but no R1
    /// producer files a Signal under an IP right, so the Signal's map stays <see cref="SignalAndDecisionRecordRegardingLookupByEntity"/>
    /// and those columns go unused until one does.</para>
    /// <para><b>The import batch</b> (spaarke-data-onboarding-r1 task 036a, ontology-r1 ruling 2026-12-08, Option B):
    /// <c>sprk_regardingimportbatch</c>, the batch approval's subject. The column is on <c>sprk_decisionrecord</c> only
    /// (<c>scripts/dataverse/Setup-OnboardingBatchSchema.ps1 -IncludeDecisionRecordLookup</c>), so a Signal create with an import-batch
    /// subject is refused by this builder.</para>
    /// <para><b>The budget and the budget revision</b> (spaarke-data-onboarding-r1 task 046): the subjects of a Don't Monitor decision. Both
    /// columns are on <c>sprk_decisionrecord</c> only (<c>Setup-OnboardingBatchSchema.ps1 -IncludeDecisionRecordBudgetLookups</c>), and an
    /// environment has them before it gets a build that names them.</para>
    /// </remarks>
    internal static readonly IReadOnlyDictionary<string, string> DecisionRecordRegardingLookupByEntity =
        new Dictionary<string, string>(SignalAndDecisionRecordRegardingLookupByEntity, StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_ipright"] = "sprk_regardingipright",
            ["sprk_ipfamily"] = "sprk_regardingipfamily",
            ["sprk_importbatch"] = "sprk_regardingimportbatch",
            ["sprk_budget"] = "sprk_regardingbudget",
            ["sprk_budgetrevision"] = "sprk_regardingbudgetrevision",
        };

    /// <summary>
    /// The host tables this builder writes the regarding association on, each with its own parent → specific lookup
    /// map (task 141, D-133). The ADR-024 mutual-exclusion guard on a host checks that host's own lookups.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> RegardingLookupsByHostTable =
        new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_todo"] = RegardingLookupByEntity,
            ["sprk_signal"] = SignalAndDecisionRecordRegardingLookupByEntity,
            ["sprk_decisionrecord"] = DecisionRecordRegardingLookupByEntity,
        };

    /// <summary>
    /// The 4 denormalized resolver field names on <c>sprk_todo</c>.
    /// </summary>
    internal const string FieldRegardingRecordType = "sprk_regardingrecordtype";
    internal const string FieldRegardingRecordId = "sprk_regardingrecordid";
    internal const string FieldRegardingRecordName = "sprk_regardingrecordname";
    internal const string FieldRegardingRecordUrl = "sprk_regardingrecordurl";
    internal const string FieldRegardingRecordNumber = "sprk_regardingrecordnumber";

    // ─────────────────────────────────────────────────────────────────────────
    // Dependencies
    // ─────────────────────────────────────────────────────────────────────────

    private readonly ICommunicationDataverseService _communicationService;
    private readonly CoreAncestorResolver _coreAncestors;
    private readonly ILogger _logger;

    /// <summary>
    /// Lazy cache for <c>sprk_recordtype_ref</c> lookups (entity logical name → GUID + display name). Concurrent since ontology
    /// task 042 (K2): the Decision Record writer, a singleton called from many enrichment runs, keeps ONE builder so its catalog reads
    /// are paid once per type, not once per record.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (Guid Id, string DisplayName)?> _recordTypeRefCache = new();

    /// <param name="communicationService">The <c>sprk_recordtype_ref</c> lookup (<c>QueryRecordTypeRefAsync</c>).</param>
    /// <param name="coreAncestors">The FR-26 core-ancestor stamp (step 3 of <see cref="ApplyResolverFieldsAsync"/>).</param>
    /// <param name="logger">
    /// Any logger: <c>TodoGenerationService</c> passes its <c>ILogger&lt;TodoRegardingBuilder&gt;</c>; <c>TaskActionCore</c>,
    /// which reuses <see cref="ApplyResolverPairAsync"/> for <c>sprk_event</c>, passes its own (owner round 8 item 2).
    /// </param>
    public TodoRegardingBuilder(
        ICommunicationDataverseService communicationService,
        CoreAncestorResolver coreAncestors,
        ILogger logger)
    {
        _communicationService = communicationService ?? throw new ArgumentNullException(nameof(communicationService));
        _coreAncestors = coreAncestors ?? throw new ArgumentNullException(nameof(coreAncestors));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Public API
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Atomically apply the regarding-parent association to a <c>sprk_todo</c> (or another host table in
    /// <see cref="RegardingLookupsByHostTable"/>) <see cref="Entity"/> in flight: the specific lookup, the resolver
    /// pair and the FR-26 core-ancestor stamp.
    /// </summary>
    /// <param name="todoEntity">The host entity being built (mutated in place): <c>sprk_todo</c>, <c>sprk_signal</c> or
    /// <c>sprk_decisionrecord</c>.</param>
    /// <param name="regardingEntityName">Parent entity logical name (e.g. <c>sprk_matter</c>).</param>
    /// <param name="regardingId">Parent record GUID.</param>
    /// <param name="regardingDisplayName">Parent display name (for <c>sprk_regardingrecordname</c>).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <param name="regardingRecordNumber">The parent's reference number, when the caller already holds it (045c). Written to
    /// <c>sprk_regardingrecordnumber</c> beside the id, name and url; when null or blank no number column is written.</param>
    /// <exception cref="ArgumentNullException">Any required argument is null.</exception>
    /// <exception cref="ArgumentException">
    /// Empty <paramref name="regardingId"/>, a <paramref name="regardingEntityName"/> the host table has no lookup for,
    /// or a host table that is not in <see cref="RegardingLookupsByHostTable"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A specific regarding lookup is already populated on <paramref name="todoEntity"/>
    /// (mutual-exclusion guard per ADR-024), or the core-ancestor stamp could not be derived.
    /// </exception>
    public async Task ApplyResolverFieldsAsync(
        Entity todoEntity,
        string regardingEntityName,
        Guid regardingId,
        string regardingDisplayName,
        string? regardingRecordNumber = null,
        CancellationToken ct = default)
    {
        // 1) Specific lookup + 2) resolver fields (4), populated atomically.
        await ApplyLookupAndPairAsync(
            todoEntity, nameof(todoEntity), regardingEntityName, regardingId, regardingDisplayName, regardingRecordNumber, ct);

        // 3) FR-26 core-ancestor stamp — LAST, so it can never be overwritten by steps 1–2, and so the
        //    ADR-024 mutual-exclusion guard above (which fires on an ALREADY-SET lookup) does not mistake
        //    an ancestor stamp for a competing user choice. A CORE target stamps only itself and is
        //    skipped here as already bound by step 1; a CHILD target (event / communication / invoice /
        //    analysis / document / report card / IP right — 7 of the 14 supported parents) additionally carries its own core
        //    ancestor onto this to-do. Without it, a to-do filed under a communication is invisible to
        //    every principal whose access comes from that communication's matter.
        var stamp = await _coreAncestors
            .StampAsync(todoEntity, regardingEntityName, regardingId, ct)
            .ConfigureAwait(false);

        if (!stamp.Succeeded)
        {
            // NFR-01 fail-closed. This method's existing error contract is to throw, and its callers
            // already treat a throw as "do not create the to-do" — so an unstamped row cannot be written
            // by this path.
            throw new InvalidOperationException(
                $"Core-ancestor derivation failed for regarding target '{regardingEntityName}' " +
                $"({regardingId:D}); refusing to write an unstamped {todoEntity.LogicalName} (FR-26 / NFR-01). " +
                stamp.Error);
        }

        // Identifiers and the outcome only (ADR-015, IP module NFR-04): the display name is a record's title (an invention's,
        // for an IP right), so it is not logged.
        _logger.LogDebug(
            "Applied resolver fields to {HostEntity}: Entity={Entity}, Id={Id}, AncestorStatus={Status}",
            todoEntity.LogicalName, regardingEntityName, regardingId.ToString("D").ToLowerInvariant(), stamp.Status);
    }

    /// <summary>
    /// Steps 1 and 2 of <see cref="ApplyResolverFieldsAsync"/> only: the host table's specific lookup for the parent
    /// plus the resolver pair (<see cref="ApplyResolverPairAsync"/>), under the same validation and the same ADR-024
    /// mutual-exclusion guard. Writes NO core-ancestor stamp.
    /// </summary>
    /// <remarks>
    /// For a writer that derives its row's grouping core itself and must not have this builder stamp the row:
    /// <c>SignalWriter</c> takes the core from <c>CoreAncestorResolver.ResolveStampsAsync</c> and writes it as the immutable
    /// <c>sprk_corerecordtype</c>/<c>sprk_corerecordid</c> context (D-34, D-36); the Signal's live stamp belongs to the
    /// restamper registration (task 144). Same exceptions as <see cref="ApplyResolverFieldsAsync"/>, except that there is
    /// no stamp to fail.
    /// <para>Only <see cref="SubjectLookupHostTables"/> (<c>sprk_signal</c>, <c>sprk_decisionrecord</c>): any other host
    /// throws <see cref="ArgumentException"/>. A <c>sprk_todo</c> writer that used this would silently skip the FR-26 stamp
    /// and the task-173 inherited Access Permission, which fails open; To Dos go through
    /// <see cref="ApplyResolverFieldsAsync"/> (task 141 review K1, uac-r2).</para>
    /// </remarks>
    internal async Task ApplySubjectLookupAndPairAsync(
        Entity host,
        string regardingEntityName,
        Guid regardingId,
        string? regardingDisplayName,
        CancellationToken ct = default)
    {
        if (host is not null && !SubjectLookupHostTables.Contains(host.LogicalName ?? string.Empty))
        {
            throw new ArgumentException(
                $"ApplySubjectLookupAndPairAsync writes no core-ancestor stamp, so it only serves " +
                $"{string.Join(", ", SubjectLookupHostTables)}. Got: '{host.LogicalName}'; use ApplyResolverFieldsAsync.",
                nameof(host));
        }

        await ApplyLookupAndPairAsync(host!, nameof(host), regardingEntityName, regardingId, regardingDisplayName, null, ct)
            .ConfigureAwait(false);
    }

    /// <summary>The host tables <see cref="ApplySubjectLookupAndPairAsync"/> serves: the ones whose writer owns its own stamp.</summary>
    internal static readonly IReadOnlySet<string> SubjectLookupHostTables =
        new HashSet<string>(["sprk_signal", "sprk_decisionrecord"], StringComparer.OrdinalIgnoreCase);

    private async Task ApplyLookupAndPairAsync(
        Entity host,
        string hostParameterName,
        string regardingEntityName,
        Guid regardingId,
        string? regardingDisplayName,
        string? regardingRecordNumber,
        CancellationToken ct)
    {
        if (host is null)
            throw new ArgumentNullException(hostParameterName);
        if (string.IsNullOrWhiteSpace(regardingEntityName))
            throw new ArgumentException("Regarding entity name is required.", nameof(regardingEntityName));
        if (regardingId == Guid.Empty)
            throw new ArgumentException("Regarding id must be a non-empty GUID.", nameof(regardingId));

        if (!RegardingLookupsByHostTable.TryGetValue(host.LogicalName ?? string.Empty, out var lookupByEntity))
        {
            throw new ArgumentException(
                $"TodoRegardingBuilder only operates on {string.Join(", ", RegardingLookupsByHostTable.Keys)} entities. " +
                $"Got: '{host.LogicalName}'.",
                hostParameterName);
        }

        if (!lookupByEntity.TryGetValue(regardingEntityName, out var specificLookup))
        {
            throw new ArgumentException(
                $"Entity '{regardingEntityName}' is not a supported {host.LogicalName} regarding parent. " +
                $"Supported: {string.Join(", ", lookupByEntity.Keys)}.",
                nameof(regardingEntityName));
        }

        // ADR-024: at most ONE specific regarding lookup at a time, among THIS host table's lookups.
        var alreadySet = host.Attributes.Keys
            .Where(k => lookupByEntity.Values.Contains(k, StringComparer.OrdinalIgnoreCase))
            .ToList();
        if (alreadySet.Count > 0)
        {
            throw new InvalidOperationException(
                $"{host.LogicalName} already has a regarding lookup set ({string.Join(", ", alreadySet)}). " +
                "ADR-024 requires at most one specific regarding lookup. " +
                "Clear the existing one before setting a new parent.");
        }

        // 1) Specific lookup
        host[specificLookup] = new EntityReference(regardingEntityName, regardingId)
        {
            Name = regardingDisplayName
        };

        // 2) Resolver fields (4) — populated atomically
        await ApplyResolverPairAsync(host, regardingEntityName, regardingId, regardingDisplayName, regardingRecordNumber, ct);
    }

    /// <summary>
    /// The four ADR-024 resolver fields — the polymorphic regarding PAIR — on <paramref name="host"/>, for the parent
    /// <paramref name="regardingEntityName"/> <paramref name="regardingId"/>: <c>sprk_regardingrecordid</c> (lowercase
    /// "D" GUID), <c>sprk_regardingrecordname</c> (empty when unknown), <c>sprk_regardingrecordurl</c> (the relative
    /// model-driven record URL) and, when a <c>sprk_recordtype_ref</c> row exists for the parent's type,
    /// <c>sprk_regardingrecordtype</c>. Step 2 of <see cref="ApplyResolverFieldsAsync"/>.
    /// </summary>
    /// <remarks>
    /// Host-agnostic on purpose (unified-access-control-r2 task 156, owner decisions round 8 item 2): <c>TaskActionCore</c>
    /// writes the same pair on the <c>sprk_event</c> tasks it creates by calling this method rather than a copy of it, so
    /// the pair a task carries is exactly the one a to-do carries. A missing record-type row is non-fatal (logged; the id,
    /// name and url are still written — the id is what the core-ancestor reconciliation job finds a regarding cleared on a
    /// form by, F-051-6). This method writes nothing else: the caller owns the typed lookup and the core-ancestor stamp.
    /// </remarks>
    internal async Task ApplyResolverPairAsync(
        Entity host,
        string regardingEntityName,
        Guid regardingId,
        string? regardingDisplayName,
        string? regardingRecordNumber = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(host);

        var cleanId = regardingId.ToString("D").ToLowerInvariant();
        host[FieldRegardingRecordId] = cleanId;
        host[FieldRegardingRecordName] = regardingDisplayName ?? string.Empty;
        host[FieldRegardingRecordUrl] = BuildRecordUrl(regardingEntityName, cleanId);

        // The reference number is written only when the caller already holds it (045c): the builder reads no record itself, so an
        // unknown number leaves the column unset, never empty and never guessed.
        if (!string.IsNullOrWhiteSpace(regardingRecordNumber))
            host[FieldRegardingRecordNumber] = regardingRecordNumber.Trim();

        var recordTypeRef = await ResolveRecordTypeRefAsync(regardingEntityName, ct);
        if (recordTypeRef.HasValue)
        {
            host[FieldRegardingRecordType] = new EntityReference(
                "sprk_recordtype_ref", recordTypeRef.Value.Id)
            {
                Name = recordTypeRef.Value.DisplayName
            };
        }
        else
        {
            // Untyped-pair tolerance (D-133), on every host table: non-fatal, log + continue. Specific lookup +
            // id/name/url still populated. sprk_recordtype_ref is used by cross-entity views; missing it loses
            // the entity type icon but does not break correctness. A parent table with no catalog row
            // (sprk_communication on spaarkedev1) always takes this branch.
            _logger.LogWarning(
                "sprk_recordtype_ref not found for entity '{Entity}'. Resolver type field left unset.",
                regardingEntityName);
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Helpers
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Resolve the <c>sprk_recordtype_ref</c> GUID + display name for an entity
    /// logical name. Cached for the lifetime of the builder instance.
    /// </summary>
    /// <remarks>
    /// Only a FOUND row is cached (task 042: a read that succeeded and found no row is answered untyped, D-133, but not remembered, so a catalog row added later is picked up). A read that
    /// FAULTS (a 429, a timeout) is not an answer: it propagates and is never cached, so one transient fault cannot type
    /// every later pair of that parent table as untyped for the builder's lifetime (task 141 review F1; the
    /// <c>TodoGenerationService</c> builder lives as long as its singleton job). Caller cancellation propagates as itself.
    /// Every caller treats a throw from the builder as "do not create".
    /// </remarks>
    internal async Task<(Guid Id, string DisplayName)?> ResolveRecordTypeRefAsync(
        string entityLogicalName, CancellationToken ct)
    {
        if (_recordTypeRefCache.TryGetValue(entityLogicalName, out var cached))
            return cached;

        var record = await _communicationService.QueryRecordTypeRefAsync(entityLogicalName, ct);
        (Guid Id, string DisplayName)? entry = record is null
            ? null
            : (record.Id, record.GetAttributeValue<string>("sprk_recorddisplayname") ?? entityLogicalName);
        // Only a FOUND row is cached (ontology task 042, uac-r2 re-check K2): a catalog row added after a miss is picked up on the next
        // call instead of leaving that type untyped until the process restarts (the Decision Record writer keeps one builder for its life).
        if (entry is not null)
        {
            _recordTypeRefCache[entityLogicalName] = entry;
        }

        return entry;
    }

    /// <summary>
    /// Build a Dataverse model-driven-app record URL for the resolver.
    /// </summary>
    /// <remarks>
    /// Returns a RELATIVE URL — the host origin is resolved by the model-driven
    /// app at click time. No org URL or tenant id is hard-coded here.
    /// </remarks>
    internal static string BuildRecordUrl(string entityLogicalName, string recordId) =>
        // One server-side owner of the ADR-024 record-URL format (task 097 review F3b): sprk_event uses it too.
        RegardingRecordType.BuildRecordUrl(entityLogicalName, recordId);
}
