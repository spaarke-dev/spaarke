// spaarke-SPA-external-access-platform-r2 Task 015 (2026-08-06) — FR-22 module-framework generalization.
//
// Generalizes the teams-app-r1 CallerPrincipalResolver seam (ADR-028 Amendment A3) into a per-module
// (widget) REGISTRATION framework: each module registers its Tier-2 record predicate over the SHARED,
// principal-agnostic CallerPrincipal. The identity PLANE strategies (CIAM / workforce) remain shared
// across every module via ICallerPrincipalResolver — a module does NOT own a plane; it owns a
// per-module RECORD SCOPE (R2 NFR-08). This is the "add a module = register { plane strategy (shared),
// Tier-2 predicate }" seam FR-22 asked for.
//
// A3 canonical rule realized here: "per-module record-scope is a Tier-2 predicate composed into
// CallerPrincipal.ProjectAccess." The descriptor's AccessibleRecordIds delegate IS that pluggable
// predicate; it reads ONLY the already-resolved CallerPrincipal, so it is plane-agnostic (the CIAM and
// workforce strategies already composed their record scope onto CallerPrincipal) and never branches on
// plane / scheme / iss / tid.
//
// Broker-only (ADR-028 A1/A2/A3 · NFR-02): the predicate is a pure in-memory read of the resolved
// principal — no OBO, no Graph SDK / AI-internal types, no downstream token exchange.
//
// spaarke-SPA-external-access-platform-r2 Task 016 (2026-08-06) — TryGetRecordId EntityReference
// support. A module's RecordIdAttribute need not be the module's own primary-id attribute: it is
// "the attribute on each row checked for membership in AccessibleRecordIds(principal)". Task 016
// registers document/invoice/work-assignment modules whose Tier-2 scope is derived from the
// caller's ACCESSIBLE PROJECT ids (already precomputed on CallerPrincipal — no extra I/O), by
// pointing RecordIdAttribute at the child entity's typed lookup BACK to sprk_project
// (sprk_document.sprk_project, sprk_invoice.sprk_project, sprk_workassignment.sprk_regardingproject)
// instead of the child's own primary id. A FetchXML lookup attribute is projected by the Dataverse
// SDK as an <see cref="Microsoft.Xrm.Sdk.EntityReference"/> (not a raw Guid/string), so
// TryGetAttributeId (task 028; formerly TryGetRecordId) handles an EntityReference case below,
// alongside the Guid/string cases used by a root module's own-primary-id scoping.
//
// spaarke-SPA-external-access-platform-r2 Task 028 (2026-08-10) — polymorphic multi-root scoping.
// A module now declares a LIST of OR'd ScopeDimensions (one per typed parent lookup) instead of a
// single RecordIdAttribute, so a child (document/invoice) rolls up to ANY accessible root
// (project OR matter OR work assignment). The single-attribute RecordIdAttribute + AccessibleRecordIds
// pair is retained as a one-dimension shorthand for root/config modules.

using Microsoft.Xrm.Sdk;

namespace Sprk.Bff.Api.Infrastructure.ExternalAccess;

/// <summary>A lookup attribute of a module's record entity that names a core root of the given type (see
/// <see cref="ExternalModuleDescriptor.AdditionalRootLookups"/>).</summary>
public readonly record struct RootLookup(string Attribute, ExternalGrantRootType Root);

/// <summary>
/// One Tier-2 scope dimension of a module (spaarke-SPA-external-access-platform-r2 task 028 — polymorphic
/// scoping): a row is accessible if, for ANY of the module's dimensions, the row's <see cref="Attribute"/>
/// value is in that dimension's accessible-id set. A ROOT module has one dimension whose attribute is the
/// entity's own primary id (e.g. <c>sprk_projectid</c>); a CHILD module (documents/invoices) has one
/// dimension per typed parent lookup (<c>sprk_project</c> / <c>sprk_matter</c> / <c>sprk_workassignment</c>),
/// OR'd, so a child rolls up to ANY accessible root.
/// </summary>
public sealed class ScopeDimension
{
    /// <summary>The row attribute checked for membership — a root's own primary id, or a child's typed
    /// lookup back to a root.</summary>
    public required string Attribute { get; init; }

    /// <summary>The accessible root ids for this dimension, read from the resolved (plane-agnostic)
    /// principal. A principal with no accessible roots of this type yields an empty set. For a dimension whose
    /// <see cref="Source"/> is not <see cref="ScopeDimensionSource.Principal"/> this is the answer every synchronous reader
    /// gets, and it is EMPTY by construction (D-57 review K4: whatever function was given is not called), so such a dimension
    /// admits rows only on the module fetch, through the ids resolved for it there.</summary>
    public required Func<CallerPrincipal, IReadOnlySet<Guid>> AccessibleIds
    {
        get => Source == ScopeDimensionSource.Principal ? _accessibleIds : NoSynchronousIds;
        init => _accessibleIds = value;
    }

    private readonly Func<CallerPrincipal, IReadOnlySet<Guid>> _accessibleIds = NoSynchronousIds;

    private static readonly IReadOnlySet<Guid> NoIds = new HashSet<Guid>();
    private static readonly Func<CallerPrincipal, IReadOnlySet<Guid>> NoSynchronousIds = _ => NoIds;

    /// <summary>
    /// D-57 (#3734): where the dimension's ids come from. <see cref="ScopeDimensionSource.Principal"/> (the default) is
    /// <see cref="AccessibleIds"/>. Any other source is not on the principal: the module fetch resolves it once per HTTP
    /// request through a <see cref="PerRequestScopeResolver"/>, before it builds the scope filter, and passes the same ids
    /// to <see cref="ExternalModuleDescriptor.ScopeRows"/>. Every other reader of the dimension sees <see cref="AccessibleIds"/>.
    /// </summary>
    public ScopeDimensionSource Source { get; init; } = ScopeDimensionSource.Principal;
}

/// <summary>D-57 (#3734): where a <see cref="ScopeDimension"/>'s accessible ids come from.</summary>
public enum ScopeDimensionSource
{
    /// <summary>Read from the resolved principal (<see cref="ScopeDimension.AccessibleIds"/>).</summary>
    Principal = 0,

    /// <summary>
    /// The service requests whose documents the caller's own <c>GET /servicerequests/{id}/documents</c> would list: the
    /// Service Requests module's requester predicate, the request's invoice links and the route's workforce ceiling. Not a
    /// grant root (never in <see cref="ExternalGrantRootType"/> or <see cref="ExternalModuleDescriptor.RootLinks"/>); read-only.
    /// </summary>
    CallerServiceRequests = 1,
}

/// <summary>
/// D-57 (#3734): the ids a per-request dimension resolved to. <c>Truncated</c>: the set may be missing ids the caller is
/// entitled to (a read was cut short, or a decision faulted), so the fetch response says "may be incomplete".
/// </summary>
public readonly record struct PerRequestScopeIds(IReadOnlySet<Guid> Ids, bool Truncated);

/// <summary>D-57 (#3734): resolves a per-request <see cref="ScopeDimension"/> (one whose <see cref="ScopeDimension.Source"/>
/// is not the principal) for one caller. A throw is a fault the fetch pipeline answers as an empty, truncated dimension.</summary>
public delegate Task<PerRequestScopeIds> PerRequestScopeResolver(
    ScopeDimensionSource source, CallerPrincipal principal, CancellationToken ct);

/// <summary>
/// A registered module (widget) on the dual-plane external module-host platform (ADR-028 A3 / FR-22).
/// Declares the module's Tier-2 record predicate — the per-module accessible-record scope (R2 NFR-08) —
/// over the shared, plane-agnostic <see cref="CallerPrincipal"/>. Registering a module is purely
/// additive: it does NOT touch the resolver, the strategies, the group filter, or any handler.
/// </summary>
/// <remarks>
/// Task 028 generalized the single-attribute predicate to a LIST of OR'd <see cref="ScopeDimension"/>s
/// (a child can roll up to a project OR matter OR work-assignment root). The single-attribute shorthand
/// (<see cref="RecordIdAttribute"/> + <see cref="AccessibleRecordIds"/>) is retained for root/config
/// modules whose scope is one dimension — it materializes as a one-element <see cref="EffectiveDimensions"/>.
/// </remarks>
public sealed class ExternalModuleDescriptor
{
    /// <summary>Stable module/widget key (e.g. <c>collaboration</c>, <c>assigned-work</c>).</summary>
    public required string Name { get; init; }

    /// <summary>The Dataverse entity logical name whose records this module reads (Tier-2 entity).</summary>
    public required string RecordEntity { get; init; }

    /// <summary>Single-dimension shorthand: the attribute whose value is checked for membership in
    /// <see cref="AccessibleRecordIds"/> (a root's own primary id, or one child lookup). Set this +
    /// <see cref="AccessibleRecordIds"/> for a one-dimension module, OR set <see cref="ScopeDimensions"/>
    /// for a multi-parent (OR) module — not both.</summary>
    public string? RecordIdAttribute { get; init; }

    /// <summary>
    /// Single-dimension shorthand: the set of accessible ids for <see cref="RecordIdAttribute"/>, read
    /// from the plane-agnostic <see cref="CallerPrincipal"/>. Being entitled to the module does NOT imply
    /// access to all records; a principal with no accessible records yields an empty set.
    /// </summary>
    public Func<CallerPrincipal, IReadOnlySet<Guid>>? AccessibleRecordIds { get; init; }

    /// <summary>Multi-dimension form (task 028): the OR'd scope dimensions. A row is accessible if ANY
    /// dimension matches. Use for child modules that roll up to more than one kind of root.</summary>
    public IReadOnlyList<ScopeDimension>? ScopeDimensions { get; init; }

    /// <summary>
    /// #4817: the root types this module's scope reads from the principal, when they are fewer than all three. The module read
    /// routes then compose only those. Null (no statement) means all three. <see cref="ExternalModuleRegistry.Register"/>
    /// refuses a narrower statement on a module whose rows are also judged by other roots; a read outside the statement fails
    /// the request (<see cref="RootTypeNotComposedException"/>).
    /// </summary>
    public IReadOnlySet<ExternalGrantRootType>? StatedRootTypes { get; init; }

    /// <summary>The root types composed for this module's reads: <see cref="StatedRootTypes"/>, else all three.</summary>
    public IReadOnlySet<ExternalGrantRootType> RootTypesRead => StatedRootTypes ?? ExternalRootTypes.All;

    /// <summary>
    /// The primary-NAME attribute of <see cref="RecordEntity"/> (Dataverse
    /// <c>EntityDefinitions.PrimaryNameAttribute</c>) — e.g. <c>sprk_projectnumber</c>, NOT
    /// <c>sprk_projectname</c>. Unified-access-control-r2 task 134: the no-<c>$select</c> <c>/record</c>
    /// read projects primary id + primary name, so <see cref="ExternalModuleRegistry.Register"/> refuses a
    /// descriptor whose <see cref="ReadableColumns"/> lacks it (otherwise the default projection is stripped
    /// to an id-only record). It is metadata, not derivable from the entity name, so each descriptor
    /// declares it and <c>ExternalModuleColumnAllowListTests</c> pins every production declaration against
    /// the live metadata.
    /// </summary>
    public required string PrimaryNameAttribute { get; init; }

    private readonly IReadOnlySet<string>? _readableColumns;

    /// <summary>
    /// The COLUMN scope of the module (unified-access-control-r2 task 134, defect C6): the exact
    /// attributes of <see cref="RecordEntity"/> an external caller may read through the module read seam.
    /// Row scope (<see cref="ScopeDimensions"/>) says WHICH records; this says WHICH FIELDS of them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Enforced twice by <c>ExternalModuleDataEndpoints</c>: a caller-authored FetchXML or <c>$select</c>
    /// naming anything else is refused BEFORE execution, and every executed result is stripped to these
    /// keys AFTER Tier-2 scoping. Both are needed because reads on that seam execute app-only, which
    /// bypasses field-level security — without this list, a granted contact could project SPE pointers
    /// (<c>sprk_graphdriveid</c> / <c>sprk_graphitemid</c> / <c>sprk_filepath</c>) or any internal column.
    /// </para>
    /// <para>
    /// Required, and validated at <see cref="ExternalModuleRegistry.Register"/>: non-empty, contains every
    /// scope-dimension attribute, the primary-id attribute and the declared
    /// <see cref="PrimaryNameAttribute"/>, and contains no SPE/Graph pointer column
    /// (<see cref="ExternalModuleRegistry.PointerColumns"/>). Compared case-insensitively — the value is
    /// copied into an <see cref="StringComparer.OrdinalIgnoreCase"/> set on init, whatever comparer the
    /// caller's set used. A <c>null</c> value is kept as null so <c>Register</c> can refuse it (fail-closed:
    /// "no list" never means "all columns").
    /// </para>
    /// </remarks>
    public required IReadOnlySet<string> ReadableColumns
    {
        get => _readableColumns!;
        init => _readableColumns = value is null
            ? null
            : new HashSet<string>(value, StringComparer.OrdinalIgnoreCase);
    }

    private readonly IReadOnlySet<Guid> _savedQueryIds = new HashSet<Guid>();

    /// <summary>
    /// The saved queries (Dataverse <c>savedquery</c> views) this module's external grid is REGISTERED to use
    /// (unified-access-control-r2 task 157, finding F1). They are the only views the external
    /// <c>/savedquery/{id}</c> and <c>/savedqueries/{entity}</c> routes return for this module; every other view,
    /// including the entity's internal MDA views, gets a 404 there. A contact gets only what it is granted (owner
    /// decisions C6 / C9).
    /// </summary>
    /// <remarks>
    /// Derived from the same source as <see cref="ReadableColumns"/>: the module's <c>sprk_gridconfiguration</c>. A grid
    /// whose source is <c>savedquery</c> registers that query's id here; an <c>inline</c> source registers nothing. Empty
    /// by default, which refuses every view (fail closed). A <c>null</c> value is read as empty. Validated at
    /// <see cref="ExternalModuleRegistry.Register"/>: no <see cref="Guid.Empty"/>, and no view registered by two modules.
    /// </remarks>
    public IReadOnlySet<Guid> SavedQueryIds
    {
        get => _savedQueryIds;
        init => _savedQueryIds = value is null ? new HashSet<Guid>() : new HashSet<Guid>(value);
    }

    /// <summary>
    /// When true, a row is kept only if every SECURE root it is filed to (<c>sprk_project</c>, <c>sprk_matter</c>,
    /// <c>sprk_workassignment</c> among the scope dimensions, plus <see cref="AdditionalRootLookups"/>) is one the caller
    /// holds Read on, as well as matching SOME dimension (<see cref="ExternalMultiRootRule"/>, the rule every list on the
    /// plane shares; owner decision 2026-10-12, option B; renamed from <c>RequireReadOnEveryRoot</c> with the rule change).
    /// Default false: the OR across dimensions is the module's visibility. Set for the documents module (fix round for r3
    /// task 039): a document filed to a secure matter AND an accessible project is not the project reader's to list. Set for
    /// the invoices module too (unified-access-control-r2 task 187, owner decision D2): an invoice is still reached through
    /// the UNION of its parents (owner decision 2026-10-11, option A), but one whose live roots include a SECURE root the
    /// caller cannot read is withheld.
    /// </summary>
    public bool RequireReadOnSecureRoots { get; init; }

    /// <summary>
    /// Root lookups the multi-root rule (<see cref="RequireReadOnSecureRoots"/>) must also check, beyond the scope
    /// dimensions: for the documents module, the related twin of each typed root column (<c>sprk_relatedproject</c>,
    /// <c>sprk_relatedmatter</c>, <c>sprk_relatedworkassignment</c>). The fetch endpoint projects them server-side after the
    /// column guard (<c>Tier2ScopeFilterInjector.EnsureProjected</c>), so a grid's own FetchXML need not name them; they are
    /// NOT readable columns and are stripped from the response. They are never part of the OR scope, only of the refusal.
    /// </summary>
    public IReadOnlyList<RootLookup> AdditionalRootLookups { get; init; } = Array.Empty<RootLookup>();

    /// <summary>
    /// Every row attribute the multi-root rule (<see cref="RequireReadOnSecureRoots"/>) reads: the scope dimensions plus
    /// <see cref="AdditionalRootLookups"/>. The fetch endpoint projects all of them server-side (a caller's FetchXML may
    /// name only some, and Dataverse omits a null attribute, so an unprojected link reads as "not filed" and the rule
    /// would fail open), then returns only the columns the caller requested. Fix round for r3 task 039, F1.
    /// </summary>
    public IEnumerable<string> RootRuleAttributes =>
        EffectiveDimensions.Select(d => d.Attribute).Concat(AdditionalRootLookups.Select(l => l.Attribute))
            .Concat(LiveParentAttributes);

    /// <summary>
    /// Task 187 (owner round 99, D-123): for a module with <see cref="RequireReadOnSecureRoots"/>, the row's parent lookups
    /// whose LIVE roots join the rule (<see cref="ExternalMultiRootRule.LiveParentLookupsOf"/> of <see cref="RecordEntity"/>:
    /// for a document, its related event, communication, to-do, agreement, invoice, parent and canonical document ...).
    /// Projected server-side with the other rule attributes and stripped from the response. Empty for any other module.
    /// </summary>
    public IEnumerable<string> LiveParentAttributes =>
        RequireReadOnSecureRoots
            ? ExternalMultiRootRule.LiveParentLookupsOf(RecordEntity).Select(l => l.Column)
            : Enumerable.Empty<string>();

    /// <summary>
    /// Task 188 (D7, #2126): <c>true</c> for a module over <c>sprk_document</c>. DERIVED from <see cref="RecordEntity"/>, never
    /// configured, so no documents module can leave the document narrowing out: the fetch pipeline applies
    /// <see cref="ExternalDocumentNarrowing"/> to its rows after <see cref="ScopeRows"/>.
    /// </summary>
    public bool NarrowsDocuments =>
        string.Equals(RecordEntity, ExternalDocumentNarrowing.DocumentTable, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Task 188: for a module that <see cref="NarrowsDocuments"/>, the attributes the narrowing reads (the primary id, the own
    /// Access Permission, the related communication and the parent document). Projected server-side with the rule
    /// attributes (the SDK omits a null attribute, so an unprojected one would read as "not set") and stripped from the
    /// response unless the caller asked for them. Empty for any other module.
    /// </summary>
    public IEnumerable<string> NarrowingAttributes =>
        NarrowsDocuments ? ExternalDocumentNarrowing.FetchAttributes : Enumerable.Empty<string>();

    /// <summary>The response key of the derived file-state flag a documents module row carries (R3 ISS-011, #1886).</summary>
    internal const string HasFileKey = "hasFile";

    /// <summary>
    /// R3 ISS-011 (#1886): for a module that <see cref="NarrowsDocuments"/>, the SPE pointer attributes the server projects
    /// to DERIVE <see cref="HasFileKey"/> (<see cref="HasFileOf"/>). They are never on <see cref="ReadableColumns"/>
    /// (<see cref="ExternalModuleRegistry.PointerColumns"/> refuses that at registration): they are read server-side, and the
    /// column strip removes them from the response, which carries only the boolean. Empty for any other module.
    /// </summary>
    public IEnumerable<string> FileStateAttributes =>
        NarrowsDocuments ? FileStatePointerAttributes : Enumerable.Empty<string>();

    private static readonly string[] FileStatePointerAttributes = { "sprk_graphdriveid", "sprk_graphitemid" };

    /// <summary>
    /// Whether a documents-module row (as read, before the column strip) has a file the download and versions routes can
    /// serve: the SAME pointer checks as <c>DocumentStorageResolver.GetSpePointersAsync</c>. A pointer Dataverse omitted
    /// (null) or returned as anything but text is "no file".
    /// </summary>
    public static bool HasFileOf(IReadOnlyDictionary<string, object?> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        string? Text(string attribute) => row.TryGetValue(attribute, out var value) ? value as string : null;
        return Sprk.Bff.Api.Infrastructure.Dataverse.DocumentStorageResolver.HasUsablePointers(
            Text(FileStatePointerAttributes[0]), Text(FileStatePointerAttributes[1]));
    }

    /// <summary>Task 187: one module row's parent lookups (<see cref="LiveParentAttributes"/>) as live-parent read input.</summary>
    public LiveParentLookup[] LiveParents(IReadOnlyDictionary<string, object?> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return RequireReadOnSecureRoots
            ? ExternalMultiRootRule.LiveParentsOf(RecordEntity, row)
            : Array.Empty<LiveParentLookup>();
    }

    /// <summary>
    /// The module's resolved scope dimensions — either the explicit <see cref="ScopeDimensions"/> list,
    /// or a one-element list built from the <see cref="RecordIdAttribute"/> + <see cref="AccessibleRecordIds"/>
    /// shorthand. Throws if neither is configured (a wiring bug — fail fast).
    /// </summary>
    public IReadOnlyList<ScopeDimension> EffectiveDimensions
    {
        get
        {
            if (ScopeDimensions is { Count: > 0 })
            {
                return ScopeDimensions;
            }
            if (!string.IsNullOrWhiteSpace(RecordIdAttribute) && AccessibleRecordIds is not null)
            {
                return new[]
                {
                    new ScopeDimension { Attribute = RecordIdAttribute, AccessibleIds = AccessibleRecordIds }
                };
            }
            throw new InvalidOperationException(
                $"External module '{Name}' must declare either ScopeDimensions or RecordIdAttribute + AccessibleRecordIds.");
        }
    }

    /// <summary>
    /// D-57 (#3734): the attributes of the module's per-request dimensions (<see cref="ScopeDimension.Source"/> not the
    /// principal). Empty for every module but the documents module.
    /// </summary>
    public IReadOnlyList<string> PerRequestAttributes =>
        EffectiveDimensions.Where(d => d.Source != ScopeDimensionSource.Principal).Select(d => d.Attribute).ToArray();

    private static readonly IReadOnlySet<Guid> NoIds = new HashSet<Guid>();

    /// <summary>
    /// Each dimension's accessible set for <paramref name="principal"/>, in dimension order: a principal dimension's
    /// <see cref="ScopeDimension.AccessibleIds"/>, and a per-request dimension's ids from <paramref name="perRequestIds"/>
    /// (D-57; none given, or none for that attribute, is the empty set). The module fetch builds its scope filter and
    /// <see cref="ScopeRows"/> from this one answer, so both admit the same rows.
    /// </summary>
    public IReadOnlyList<(string Attribute, IReadOnlySet<Guid> Ids)> AccessibleSets(
        CallerPrincipal principal, IReadOnlyDictionary<string, IReadOnlySet<Guid>>? perRequestIds = null)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return EffectiveDimensions
            .Select(d => (d.Attribute, d.Source == ScopeDimensionSource.Principal
                ? d.AccessibleIds(principal)
                : perRequestIds is not null && perRequestIds.TryGetValue(d.Attribute, out var ids) && ids is not null ? ids : NoIds))
            .ToList();
    }

    /// <summary>
    /// The Tier-2 enforcement check for a record-scoped read: is <paramref name="recordId"/> in ANY of
    /// the principal's accessible dimension sets? A <c>false</c> result MUST be enforced as a DENY by the
    /// caller. (For a root/config module the single dimension's attribute is the entity's own id, so this
    /// is the direct record∈set check; child single-record reads — not used by the read-only grids — fail
    /// closed because a child's own id is never in a parent-id set.)
    /// </summary>
    public bool IsRecordAccessible(CallerPrincipal principal, Guid recordId)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (recordId == Guid.Empty)
        {
            return false;
        }
        foreach (var dim in EffectiveDimensions)
        {
            if (dim.AccessibleIds(principal).Contains(recordId))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Tier-2-scopes a fetch result: keeps ONLY the rows whose entity matches <see cref="RecordEntity"/>
    /// (defense-in-depth against a FetchXML that queries a different primary entity than the module claims)
    /// AND for which SOME dimension's attribute value is in that dimension's accessible set. A principal
    /// with an empty accessible set across ALL dimensions receives an empty result — never the unscoped
    /// rows (NFR-08 negative case).
    /// </summary>
    /// <param name="principal">The resolved caller.</param>
    /// <param name="rows">The fetch result rows.</param>
    /// <param name="secureRootFlags">For a module with <see cref="RequireReadOnSecureRoots"/>: the secure flags read for these
    /// rows (<see cref="ExternalMultiRootRule.ReadFlagsAsync"/> over <see cref="RootLinks"/>; synchronous here, so the
    /// caller pre-fetches them). <c>null</c> knows nothing: every linked root the caller cannot read counts as secure.</param>
    /// <param name="liveParents">Task 187: the live roots read for these rows' parents
    /// (<see cref="ExternalMultiRootRule.ReadLiveParentsAsync"/> over <see cref="LiveParents"/>). <c>null</c> resolves nothing:
    /// a row naming a parent is withheld (fail closed).</param>
    /// <param name="perRequestIds">D-57: the ids the fetch resolved for the module's per-request dimensions, by attribute
    /// (<see cref="AccessibleSets"/>). <c>null</c> resolves none: such a dimension admits nothing.</param>
    public IReadOnlyList<IReadOnlyDictionary<string, object?>> ScopeRows(
        CallerPrincipal principal, IEnumerable<IReadOnlyDictionary<string, object?>> rows,
        SecureRootFlags? secureRootFlags = null, LiveParentRoots? liveParents = null,
        IReadOnlyDictionary<string, IReadOnlySet<Guid>>? perRequestIds = null)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(rows);
        var flags = secureRootFlags ?? SecureRootFlags.None;

        // Materialize each dimension's accessible set once. Fail-closed: if EVERY dimension is empty the
        // caller can see nothing in this module — return nothing.
        var resolved = AccessibleSets(principal, perRequestIds);
        var scoped = new List<IReadOnlyDictionary<string, object?>>();
        if (resolved.All(d => d.Ids.Count == 0))
        {
            return scoped;
        }

        foreach (var row in rows)
        {
            if (!RowMatchesEntity(row))
            {
                continue;
            }
            foreach (var (attribute, ids) in resolved)
            {
                if (ids.Count > 0 && TryGetAttributeId(row, attribute, out var id) && ids.Contains(id))
                {
                    // OR across dimensions — one match is enough, unless the module also requires Read on every SECURE root
                    // the row is filed to (ExternalMultiRootRule, owner decision 2026-10-12, option B).
                    if (!RequireReadOnSecureRoots
                        || ExternalMultiRootRule.ChildRowReadable(principal, flags, RuleInput(row, liveParents)))
                        scoped.Add(row);
                    break;
                }
            }
        }

        return scoped;
    }

    /// <summary>
    /// Task 187: one module row's rule input (a module with <see cref="RequireReadOnSecureRoots"/>): <see cref="RootLinks"/> ∪
    /// the live roots of the row's parent lookups, which <see cref="ChildRowRoots"/> derives from the row itself.
    /// </summary>
    public ChildRowRoots RuleInput(IReadOnlyDictionary<string, object?> row, LiveParentRoots? liveParents) =>
        ChildRowRoots.Of(RecordEntity, row, RootLinks(row), liveParents ?? LiveParentRoots.Empty);

    /// <summary>
    /// The multi-root rule's input for one module row: each root-typed scope attribute and each
    /// <see cref="AdditionalRootLookups"/> entry as (root, raw lookup). An absent or null attribute is "not filed" (Dataverse
    /// omits a null attribute); a populated value that is not a GUID is marked malformed, which the rule withholds (fail
    /// closed). An attribute that is not a root is not part of the rule. The fetch endpoint passes these for every row to
    /// <see cref="ExternalMultiRootRule.ReadFlagsAsync"/> before <see cref="ScopeRows"/>.
    /// </summary>
    public (ExternalGrantRootType Root, string? LookupValue)[] RootLinks(IReadOnlyDictionary<string, object?> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var links = new List<(ExternalGrantRootType Root, string? LookupValue)>();
        foreach (var (attribute, rootType) in AdditionalRootLookups)
            links.Add((rootType, LinkValue(row, attribute)));

        foreach (var attribute in EffectiveDimensions.Select(d => d.Attribute))
        {
            if (RootTypeOfScopeAttribute(attribute) is { } rootType)
                links.Add((rootType, LinkValue(row, attribute)));
        }

        return links.ToArray();

        static string? LinkValue(IReadOnlyDictionary<string, object?> row, string attribute)
        {
            if (!row.TryGetValue(attribute, out var raw) || raw is null)
                return null; // not filed to this root
            return TryGetAttributeId(row, attribute, out var id) ? id.ToString() : "unreadable";
        }
    }

    /// <summary>
    /// The root a scope-dimension attribute names, when <see cref="RootLinks"/> types it (a typed root column of the module's table:
    /// <c>sprk_project</c>, <c>sprk_matter</c>, <c>sprk_workassignment</c>, and an invoice's <c>sprk_regardingworkassignment</c>, D-28);
    /// <c>null</c> for an attribute that is not a root lookup. The registry refuses a secure-roots module whose root dimension this
    /// leaves untyped (<c>ExternalModuleRegistry.ValidateRootDimensionsAreTyped</c>).
    /// </summary>
    internal static ExternalGrantRootType? RootTypeOfScopeAttribute(string attribute) => attribute.ToLowerInvariant() switch
    {
        "sprk_project" => ExternalGrantRootType.Project,
        "sprk_matter" => ExternalGrantRootType.Matter,
        "sprk_workassignment" or "sprk_regardingworkassignment" => ExternalGrantRootType.WorkAssignment,
        _ => null,
    };

    /// <summary>
    /// Confirms a projected fetch row's primary entity matches <see cref="RecordEntity"/> using the
    /// synthetic <c>@logicalName</c> key the fetch projection always emits. Fail-closed: a row that does
    /// not positively confirm its entity (missing/blank <c>@logicalName</c>) is dropped — a scoping
    /// function must never trust a row it cannot verify.
    /// </summary>
    private bool RowMatchesEntity(IReadOnlyDictionary<string, object?> row)
    {
        if (row is null)
        {
            return false;
        }

        return row.TryGetValue("@logicalName", out var raw) && raw is string logicalName &&
               string.Equals(logicalName, RecordEntity, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Reads a Guid id from the row's <paramref name="attribute"/>, tolerating the Guid / EntityReference
    /// / string shapes the fetch projection can carry. Returns <c>false</c> for a missing/empty/unparseable
    /// value. (A root module reads its own primary id; a child module reads a typed parent lookup — which
    /// the SDK projects as an <see cref="EntityReference"/>.)
    /// </summary>
    internal static bool TryGetAttributeId(IReadOnlyDictionary<string, object?> row, string attribute, out Guid id)
    {
        id = Guid.Empty;
        if (row is null || string.IsNullOrWhiteSpace(attribute) ||
            !row.TryGetValue(attribute, out var raw) || raw is null)
        {
            return false;
        }

        switch (raw)
        {
            case Guid g:
                id = g;
                return g != Guid.Empty;
            case EntityReference er:
                // Lookup-typed attributes (e.g. a child entity's FK back to sprk_project) are
                // projected by the SDK as EntityReference, not a raw Guid — see file-header note.
                id = er.Id;
                return er.Id != Guid.Empty;
            case string s when Guid.TryParse(s, out var parsed):
                id = parsed;
                return parsed != Guid.Empty;
            default:
                return Guid.TryParse(raw.ToString(), out id) && id != Guid.Empty;
        }
    }
}

/// <summary>
/// The per-module registry for the external module-host platform (FR-22). The read-data endpoint group
/// resolves the module by its record entity to apply that module's Tier-2 predicate; each module is a
/// registered <see cref="ExternalModuleDescriptor"/>. Registering an additional module (or plane) is
/// purely additive — no route, filter, or handler changes (ADR-028 A3).
/// </summary>
/// <remarks>
/// ADR-010: registered as a concrete singleton (no interface) — a single implementation whose pluggable
/// seam is the per-module descriptor delegates, mirroring the concrete-registration precedent of the
/// other external-access services. Populated once at startup via <c>AddExternalModule</c>; read-only
/// (thread-safe) thereafter.
/// </remarks>
public sealed class ExternalModuleRegistry
{
    private readonly Dictionary<string, ExternalModuleDescriptor> _byName =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ExternalModuleDescriptor> _byEntity =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, ExternalModuleDescriptor> _bySavedQueryId = new();

    /// <summary>All registered modules.</summary>
    public IReadOnlyCollection<ExternalModuleDescriptor> Modules => _byName.Values;

    /// <summary>
    /// SharePoint Embedded / Graph pointer columns that MUST NOT appear on any external module's
    /// <see cref="ExternalModuleDescriptor.ReadableColumns"/> (broker-only invariant, ADR-028 A1-A3).
    /// File access stays on the document-id-keyed routes; a caller never receives a drive, item,
    /// container or webUrl identifier. Verified against the live sprk_document / root schemas
    /// 2026-09-30 (task 134 notes): the drive/item/container/path columns plus the container lookup and
    /// the viewer id.
    /// </summary>
    internal static readonly IReadOnlySet<string> PointerColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "sprk_graphdriveid",
        "sprk_graphitemid",
        "sprk_filepath",
        "sprk_containerid",
        "sprk_specontainerid",
        "sprk_containername",
        "sprk_driveitemid",
        "sprk_parentgraphitemid",
        "sprk_parentfolderid",
        "spk_fileviewerid",
    };

    /// <summary>
    /// Registers a module. Throws on a duplicate module name OR a duplicate record entity — each module
    /// owns a distinct name and a distinct Tier-2 entity, so a collision is a wiring bug (fail-fast).
    /// Also refuses a module whose column allow-list is missing or unsafe (task 134) — see
    /// <see cref="ValidateReadableColumns"/>.
    /// </summary>
    public void Register(ExternalModuleDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (string.IsNullOrWhiteSpace(descriptor.Name))
        {
            throw new ArgumentException("Module Name is required.", nameof(descriptor));
        }
        if (string.IsNullOrWhiteSpace(descriptor.RecordEntity))
        {
            throw new ArgumentException("Module RecordEntity is required.", nameof(descriptor));
        }
        // ebilling-r1 task 130-0b F3b: a descendant of an invoice-linked row (an analysis output, an event log, a file version ...) is
        // decided through the rows it hangs from, which the module fetch does not read. A module on one would show another firm's
        // invoice work, so it is refused here (fail-fast at startup) until the fetch decides it.
        if (InvoiceLinks.IsDescendantOnly(descriptor.RecordEntity))
        {
            throw new ArgumentException(
                $"Module '{descriptor.Name}' reads '{descriptor.RecordEntity}', a descendant of invoice-linked rows: the module fetch " +
                "cannot decide it by its invoices (InvoiceLinks.Descendants).", nameof(descriptor));
        }

        // Validate the scope model resolves (either ScopeDimensions or the single-attribute shorthand) —
        // EffectiveDimensions throws a descriptive InvalidOperationException if neither is configured.
        var dimensions = descriptor.EffectiveDimensions;
        ValidateReadableColumns(descriptor, dimensions);
        ValidateRootDimensionsAreTyped(descriptor);
        ValidateSavedQueryIds(descriptor);
        ValidateStatedRootTypes(descriptor);
        if (!_byName.TryAdd(descriptor.Name, descriptor))
        {
            throw new InvalidOperationException(
                $"An external module named '{descriptor.Name}' is already registered.");
        }
        if (!_byEntity.TryAdd(descriptor.RecordEntity, descriptor))
        {
            _byName.Remove(descriptor.Name);
            throw new InvalidOperationException(
                $"An external module for entity '{descriptor.RecordEntity}' is already registered " +
                $"(by module '{_byEntity[descriptor.RecordEntity].Name}').");
        }
        foreach (var savedQueryId in descriptor.SavedQueryIds)
        {
            _bySavedQueryId.Add(savedQueryId, descriptor); // ValidateSavedQueryIds proved it is not taken
        }
    }

    /// <summary>
    /// Task 130-0 fix round 3: a module with the secure-roots rule (<see cref="ExternalModuleDescriptor.RequireReadOnSecureRoots"/>) is
    /// refused at registration when a root lookup it scopes by, or declares as an extra root lookup, is not typed by
    /// <see cref="ExternalModuleDescriptor.RootLinks"/>. A root lookup is a column the lineage map
    /// (<see cref="Sprk.Bff.Api.Services.Access.SecureChildLineage"/>) files the module's table under a root table (project, matter,
    /// work assignment). An untyped one drops out of the rule's input, and a row filed to a secure root through it would be listed.
    /// Probed by what <see cref="ExternalModuleDescriptor.RootLinks"/> returns, not by a second list.
    /// </summary>
    private static void ValidateRootDimensionsAreTyped(ExternalModuleDescriptor descriptor)
    {
        if (!descriptor.RequireReadOnSecureRoots)
            return;

        // Fix round 3b: a secure-roots module on a table the lineage map does not know has no root lookups to check, and the rule
        // cannot be applied to it at all (ChildRowRoots.Of refuses such a table, ExternalMultiRootRule.cs LineageChild). That is
        // refused here, at registration, rather than on the first row read.
        if (!Sprk.Bff.Api.Services.Access.SecureChildLineage.Children.TryGetValue(descriptor.RecordEntity, out var lineage))
        {
            throw new InvalidOperationException(
                $"External module '{descriptor.Name}' requires Read on secure roots, but '{descriptor.RecordEntity}' is not a child table " +
                "of the lineage map (SecureChildLineage), so the rule has no root lookups to apply to its rows.");
        }

        var probe = Guid.NewGuid();
        var attributes = descriptor.EffectiveDimensions.Select(d => d.Attribute)
            .Concat(descriptor.AdditionalRootLookups.Select(l => l.Attribute))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var attribute in attributes)
        {
            if (!lineage.Lookups.TryGetValue(attribute, out var target)
                || !Sprk.Bff.Api.Services.Access.SecureChildLineage.Roots.Contains(target))
            {
                continue; // not a root lookup of this table
            }

            var root = Enum.GetValues<ExternalGrantRootType>().Single(
                type => string.Equals(ExternalGrantRoot.LogicalNameFor(type), target, StringComparison.OrdinalIgnoreCase));
            var typed = descriptor.RootLinks(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { [attribute] = probe })
                .Any(link => link.Root == root && link.LookupValue == probe.ToString());
            if (!typed)
            {
                throw new InvalidOperationException(
                    $"External module '{descriptor.Name}' scopes by or declares the root lookup '{attribute}' ({target}), but " +
                    "ExternalModuleDescriptor.RootLinks does not type it, so the secure-roots rule would not see it. " +
                    "Map it in RootTypeOfScopeAttribute or declare it in AdditionalRootLookups.");
            }
        }
    }

    /// <summary>
    /// #4817 rule 5: a module may state fewer than all three root types only when its scope dimensions are the whole decision. It
    /// is refused for a module with the secure-roots rule, the document narrowing, a per-request dimension or invoice rows:
    /// each of those reads the caller's access on whatever root a row names.
    /// </summary>
    private static void ValidateStatedRootTypes(ExternalModuleDescriptor descriptor)
    {
        if (descriptor.RootTypesRead.IsSupersetOf(ExternalRootTypes.All))
            return;

        var reason = descriptor.RequireReadOnSecureRoots ? "it requires Read on secure roots"
            : descriptor.NarrowsDocuments ? "it narrows documents"
            : descriptor.PerRequestAttributes.Count > 0 ? "it has a per-request scope dimension"
            : ExternalInvoiceVisibility.IsInvoiceFamilyTable(descriptor.RecordEntity) ? "its rows are invoice rows"
            : null;
        if (reason is not null)
        {
            throw new InvalidOperationException(
                $"External module '{descriptor.Name}' states only the root types [{string.Join(", ", descriptor.RootTypesRead.Order())}], " +
                $"but {reason}, so it reads all three. Remove StatedRootTypes.");
        }
    }

    /// <summary>
    /// Fail-closed validation of a module's registered views (task 157, F1): no <see cref="Guid.Empty"/>, and no view
    /// already registered by another module. A view belongs to one entity, so it can belong to one module only.
    /// </summary>
    private void ValidateSavedQueryIds(ExternalModuleDescriptor descriptor)
    {
        if (descriptor.SavedQueryIds.Contains(Guid.Empty))
        {
            throw new InvalidOperationException(
                $"External module '{descriptor.Name}' SavedQueryIds contains Guid.Empty.");
        }
        foreach (var savedQueryId in descriptor.SavedQueryIds)
        {
            if (_bySavedQueryId.TryGetValue(savedQueryId, out var owner))
            {
                throw new InvalidOperationException(
                    $"Saved query {savedQueryId} is already registered by external module '{owner.Name}'; " +
                    $"module '{descriptor.Name}' cannot register it too.");
            }
        }
    }

    /// <summary>
    /// Finds the module whose grid is registered to use <paramref name="savedQueryId"/>, or null (task 157, F1). A null
    /// answer MUST be enforced as "not found" by the caller: the view is not available on the external surface.
    /// </summary>
    public ExternalModuleDescriptor? FindBySavedQueryId(Guid savedQueryId) =>
        savedQueryId != Guid.Empty && _bySavedQueryId.TryGetValue(savedQueryId, out var d) ? d : null;

    /// <summary>
    /// Fail-closed validation of a module's column allow-list (task 134 / ADR-003). Refuses, at startup:
    /// <list type="bullet">
    ///   <item>no list, or an empty one — "no list" must never be read as "all columns";</item>
    ///   <item>a blank entry;</item>
    ///   <item>a list missing a scope-dimension attribute — the Tier-2 injector filters on it and
    ///   <c>ScopeRows</c> needs it projected, so a module that could not read it would return nothing;</item>
    ///   <item>a list missing the primary-id attribute (<c>{RecordEntity}id</c>) — the first column of the
    ///   no-<c>$select</c> default projection, and the key every grid row is identified by;</item>
    ///   <item>a blank <see cref="ExternalModuleDescriptor.PrimaryNameAttribute"/> declaration, or a list
    ///   missing it — the second column of that default projection;</item>
    ///   <item>any <see cref="PointerColumns"/> entry.</item>
    /// </list>
    /// The primary name is metadata, not derivable from the entity name, so the descriptor declares it and
    /// <c>ExternalModuleColumnAllowListTests</c> pins each production declaration against the live
    /// <c>EntityDefinitions.PrimaryNameAttribute</c>.
    /// </summary>
    private static void ValidateReadableColumns(
        ExternalModuleDescriptor descriptor, IReadOnlyList<ScopeDimension> dimensions)
    {
        var columns = descriptor.ReadableColumns;
        if (columns is null || columns.Count == 0)
        {
            throw new InvalidOperationException(
                $"External module '{descriptor.Name}' must declare a non-empty ReadableColumns allow-list. " +
                "There is no 'all columns' default on the external read seam.");
        }

        if (columns.Any(string.IsNullOrWhiteSpace))
        {
            throw new InvalidOperationException(
                $"External module '{descriptor.Name}' ReadableColumns contains a blank column name.");
        }

        var missingScope = dimensions
            .Select(d => d.Attribute)
            .Where(attribute => !columns.Contains(attribute))
            .ToList();
        if (missingScope.Count > 0)
        {
            throw new InvalidOperationException(
                $"External module '{descriptor.Name}' ReadableColumns must include every scope-dimension " +
                $"attribute; missing [{string.Join(",", missingScope)}].");
        }

        var primaryId = descriptor.RecordEntity + "id";
        if (!columns.Contains(primaryId))
        {
            throw new InvalidOperationException(
                $"External module '{descriptor.Name}' ReadableColumns must include the primary-id attribute " +
                $"'{primaryId}' (part of the /record default projection).");
        }

        var primaryName = descriptor.PrimaryNameAttribute;
        if (string.IsNullOrWhiteSpace(primaryName))
        {
            throw new InvalidOperationException(
                $"External module '{descriptor.Name}' must declare its PrimaryNameAttribute " +
                "(EntityDefinitions.PrimaryNameAttribute of the record entity) so ReadableColumns can be " +
                "checked against the /record default projection.");
        }
        if (!columns.Contains(primaryName))
        {
            throw new InvalidOperationException(
                $"External module '{descriptor.Name}' ReadableColumns must include the primary-name attribute " +
                $"'{primaryName}' (part of the /record default projection).");
        }

        var pointers = columns.Where(PointerColumns.Contains).ToList();
        if (pointers.Count > 0)
        {
            throw new InvalidOperationException(
                $"External module '{descriptor.Name}' ReadableColumns must not include SPE/Graph pointer " +
                $"columns [{string.Join(",", pointers)}] — file access stays on the document-id-keyed routes.");
        }
    }

    /// <summary>Finds a registered module by its stable name, or null.</summary>
    public ExternalModuleDescriptor? FindByName(string name) =>
        !string.IsNullOrWhiteSpace(name) && _byName.TryGetValue(name, out var d) ? d : null;

    /// <summary>Finds the module that owns the given record entity, or null.</summary>
    public ExternalModuleDescriptor? FindByEntity(string entityLogicalName) =>
        !string.IsNullOrWhiteSpace(entityLogicalName) && _byEntity.TryGetValue(entityLogicalName, out var d)
            ? d
            : null;
}
