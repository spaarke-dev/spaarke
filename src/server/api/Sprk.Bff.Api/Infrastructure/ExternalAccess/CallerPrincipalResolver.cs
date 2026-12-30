// teams-app-r1 Task 025 (2026-08-05) — Principal-agnostic collaboration caller resolution
// (R2 spec FR-22 · Option A).
//
// The reusable abstraction that makes the /api/v1/external/* collaboration endpoints serve BOTH
// auth planes through ONE endpoint set:
//
//   • CIAM external contact   (Entra External ID token, the "Ciam" scheme)     — the existing SPA
//   • Workforce user          (workforce Entra token, the default JwtBearer scheme) — the Teams host
//
// A handler asks the resolver for a single plane-agnostic <see cref="CallerPrincipal"/> — it never
// branches on if(ciam)…else…. The principal carries the caller's Tier-2 RECORD SCOPE (the set of
// projects the caller may access), composed per plane:
//
//   CIAM contact  → the common accessible-record-set, contact plane, explicit grants only
//                   (unified-access-control-r2 task 135: the same grant term + veto pipeline as below)
//   Workforce     → the common accessible-record-set (task 022): systemuser → ADR-034 membership;
//                   contact → grants ∪ standing-grant membership. NEVER "all projects" (R2 NFR-08).
//
// R2 (spec FR-22) lifts this resolver + the two strategies into its module framework as-is; a THIRD
// plane plugs in by adding one more <see cref="ICallerPrincipalStrategy"/> registration — no handler
// change. See projects/teams-app-r1/notes/teams-app-r1-coordination.md for the binding guardrails.
//
// Broker-only (ADR-028 A1/A2 · NFR-02): both strategies read the ALREADY-VALIDATED token's claims and
// query Dataverse APP-ONLY (via the existing participation / membership services). Neither exchanges
// the caller token downstream (no OBO) nor injects Graph SDK / AI-internal types.

using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Sprk.Bff.Api.Api.Membership;
using Sprk.Bff.Api.Infrastructure.Errors;
using Spaarke.Dataverse;

namespace Sprk.Bff.Api.Infrastructure.ExternalAccess;

/// <summary>
/// Which authentication plane a collaboration caller authenticated on. Selected by the token issuer
/// (CIAM authority vs workforce), NOT by inline handler branching.
/// </summary>
public enum CallerPrincipalPlane
{
    /// <summary>Entra External ID (CIAM) contact — the standalone external SPA.</summary>
    CiamContact,

    /// <summary>Workforce Entra user (systemuser or contact) — the Teams host (ADR-028 A2).</summary>
    Workforce
}

/// <summary>
/// A single project the caller may access, with the <see cref="AccessRights"/> that govern what they
/// may do on it, taken from the ONE evaluator's <c>(recordId → rights)</c> answer on both planes
/// (unified-access-control-r2 task 033 / FR-19 for the shape): the workforce plane through
/// <see cref="IAccessibleRecordSetService.ComposeAsync"/>, the CIAM plane through
/// <see cref="IAccessibleRecordSetService.ComposeForCiamContactAsync"/>, which share one contact-plane
/// composition and one veto pipeline.
/// </summary>
/// <remarks>
/// ⚠️ Until task 135 (defect C1, 2026-10-01) this summary claimed both planes already sourced these from the
/// evaluator. Only the workforce plane did: the CIAM strategy built them from the grant rows directly, so no
/// Restricted, Secure or No Access rule ran on a CIAM token.
/// </remarks>
/// <remarks>
/// <b>Rights are stored; the level is derived.</b> This class used to hold an
/// <see cref="ExternalAccessLevel"/> and map it to rights on demand. That direction cannot represent
/// the evaluator's answer: rights compose by highest-wins union across terms, and the union of two
/// terms need not land on one of the three level constants. Storing the level and re-deriving rights
/// would round-trip the evaluator's answer through a coarser type — the exact flattening FR-19 exists
/// to remove.
/// <para>
/// <see cref="AccessLevel"/> remains available as a lossy DISPLAY projection (see
/// <see cref="ExternalAccessLevels.ToDisplayLevel"/>) for <c>/api/v1/external/me</c>, whose response
/// contract is a level string. Never authorize on it.
/// </para>
/// </remarks>
public sealed class CallerProjectAccess
{
    public required Guid ProjectId { get; init; }

    /// <summary>What the caller may do on this project — the authorization value.</summary>
    public required AccessRights Rights { get; init; }

    /// <summary>
    /// The coarse level to display for <see cref="Rights"/>, or null when the caller holds nothing.
    /// DISPLAY ONLY — see the class remarks.
    /// </summary>
    public ExternalAccessLevel? AccessLevel => ExternalAccessLevels.ToDisplayLevel(Rights);

    /// <summary>
    /// Builds an entry from a level. The single conversion point for level-sourced construction, so the
    /// mapping table stays in <see cref="ExternalAccessLevels"/>.
    /// </summary>
    /// <remarks>
    /// ⚠️ No authorization path may build a principal from grant rows with this: a grant's level is not its
    /// effective rights until the evaluator has applied Secure suppression and the vetoes (task 135 removed
    /// the CIAM strategy's use of it for exactly that reason). Test fixtures that state a principal directly
    /// are its remaining callers.
    /// </remarks>
    public static CallerProjectAccess FromLevel(Guid projectId, ExternalAccessLevel? level) =>
        new() { ProjectId = projectId, Rights = ExternalAccessLevels.ToAccessRights(level) };
}

/// <summary>
/// The plane-agnostic collaboration caller consumed by every /api/v1/external handler. Unifies the
/// CIAM <see cref="ExternalCallerContext"/> and the workforce <see cref="WorkforcePrincipal"/> +
/// accessible-record-set into ONE shape carrying identity + the Tier-2 record scope. Set on
/// HttpContext.Items by the caller-principal authorization filter; there is no "unscoped" principal —
/// an unresolvable caller is denied by the strategy, never represented here.
/// </summary>
public sealed class CallerPrincipal
{
    /// <summary>HttpContext.Items key under which the resolved principal is stored.</summary>
    public static readonly object HttpContextItemsKey = new();

    /// <summary>The plane the caller authenticated on.</summary>
    public required CallerPrincipalPlane Plane { get; init; }

    /// <summary>The Dataverse contactid. For a CIAM caller this is the resolved external contact.
    /// For a workforce caller this is the anchor contact (contact-only) or the derived contact
    /// (systemuser) and MAY be <see cref="Guid.Empty"/> when a systemuser has no linked contact.</summary>
    public required Guid ContactId { get; init; }

    /// <summary>The Dataverse systemuserid; non-null only for a workforce systemuser principal.</summary>
    public Guid? SystemUserId { get; init; }

    /// <summary>
    /// The derived contact could not be READ (a Dataverse fault), as opposed to read and found absent. Only the workforce
    /// systemuser strategy sets it, from <see cref="WorkforcePrincipal.ContactUnreadable"/>; false everywhere else.
    /// When true, <see cref="ContactId"/> is <see cref="Guid.Empty"/> because the contact is UNKNOWN, not because the user
    /// is unlinked — a caller that acts on "no contact" (task 035 intake) must answer a retryable 503, not a final 403.
    /// </summary>
    public bool ContactUnreadable { get; init; }

    /// <summary>The caller's email/UPN (from token claims). May be empty for an oid-resolved caller
    /// whose token carries no email claim.</summary>
    public string Email { get; init; } = string.Empty;

    /// <summary>The stable directory object id (<c>oid</c>) the caller was resolved by. Null on a
    /// transitional email-only CIAM resolution.</summary>
    public string? Oid { get; init; }

    /// <summary>
    /// #4817: the root types this request composed. The caller's access on any other root type is unknown, not empty, so
    /// reading it throws <see cref="RootTypeNotComposedException"/>, as does every answer derived from all three when one is
    /// missing. The principal is built once per request and never composed further. All three unless the endpoint declares
    /// less (<c>RootTypesReadMetadata</c>); a principal built anywhere else holds all three.
    /// </summary>
    public IReadOnlySet<ExternalGrantRootType> ComposedRootTypes { get; init; } = ExternalRootTypes.All;

    /// <summary>
    /// #4817 rule 8: this systemuser has a separate linked home contact
    /// (<see cref="WorkforcePrincipal.HasSeparateLinkedHomeContact"/>), so whether that contact's grants open a record is a
    /// question only the compositions answer. <c>false</c> on every other caller.
    /// </summary>
    public bool HasSeparateLinkedHomeContact { get; init; }

    // #4817 rule 1: the copy and the count logs read these fields, not the guarded views.
    private readonly IReadOnlyList<CallerProjectAccess> _projectAccess = Array.Empty<CallerProjectAccess>();
    private readonly IReadOnlyDictionary<Guid, AccessRights> _matterAccess = EmptyRights;
    private readonly IReadOnlyDictionary<Guid, AccessRights> _workAssignmentAccess = EmptyRights;
    private readonly IReadOnlySet<string> _undatedAccessTermEntityTypes = EmptyEntityTypes;
    private readonly bool _dataverseConfirmsWrites;
    private readonly bool _linkedContactGrantsOpenRecords;

    private T WhenComposed<T>(ExternalGrantRootType rootType, T value, string member) =>
        ComposedRootTypes.Contains(rootType) ? value : throw new RootTypeNotComposedException(member, ComposedRootTypes);

    private T WhenAllComposed<T>(T value, string member) =>
        ComposedRootTypes.IsSupersetOf(ExternalRootTypes.All)
            ? value
            : throw new RootTypeNotComposedException(member, ComposedRootTypes);

    /// <summary>#4817: the entries held per root type, for the sign-in log only; 0 for a type that was not composed.</summary>
    internal (int Projects, int Matters, int WorkAssignments) RootCountsForLog =>
        (_projectAccess.Count, _matterAccess.Count, _workAssignmentAccess.Count);

    /// <summary>
    /// The caller's Tier-2 record scope: the projects they may access, with rights. Both strategies put only
    /// Read-bearing entries here (task 136); readers that list or gate should still use
    /// <see cref="ReadableProjects"/> / <see cref="HasProjectAccess"/>, which require Read on their own.
    /// </summary>
    public required IReadOnlyList<CallerProjectAccess> ProjectAccess
    {
        get => WhenComposed(ExternalGrantRootType.Project, _projectAccess, nameof(ProjectAccess));
        init => _projectAccess = value;
    }

    /// <summary>
    /// The caller's accessible MATTER roots as <c>(recordId → rights)</c> (task 028 shape, upgraded from
    /// a bare id set by task 033 / FR-19). Composed per plane (CIAM: matter grants; workforce: membership
    /// ∪ matter grants). Empty when the caller has no accessible matters — never "all matters" (NFR-08).
    /// </summary>
    public IReadOnlyDictionary<Guid, AccessRights> MatterAccess
    {
        get => WhenComposed(ExternalGrantRootType.Matter, _matterAccess, nameof(MatterAccess));
        init => _matterAccess = value;
    }

    /// <summary>
    /// The caller's accessible WORK-ASSIGNMENT roots as <c>(recordId → rights)</c> (task 033). A work
    /// assignment is a first-class root: a standalone WA (no project/matter) can be granted to outside
    /// counsel and carry its own documents. Empty when the caller has none (NFR-08).
    /// </summary>
    public IReadOnlyDictionary<Guid, AccessRights> WorkAssignmentAccess
    {
        get => WhenComposed(ExternalGrantRootType.WorkAssignment, _workAssignmentAccess, nameof(WorkAssignmentAccess));
        init => _workAssignmentAccess = value;
    }

    private static readonly IReadOnlyDictionary<Guid, AccessRights> EmptyRights =
        new Dictionary<Guid, AccessRights>();

    /// <summary>
    /// The root entity types (LOGICAL names, e.g. <c>sprk_project</c>) on which an UNDATED access term ran for this
    /// caller — standing-grant membership or organization expansion (<see cref="AccessibleRecordSetSources"/>), which
    /// confer access with no expiry date (unified-access-control-r2 task 140). Empty when every right the caller holds
    /// comes from dated grant rows — always so for a CIAM contact, whose composition has no derived-member terms (owner
    /// A2). Provenance, not authorization: it tells the contact-side grant route whether a grantor's level may rest on
    /// something with no date, which decides whether their own grant's expiry caps the one they issue (owner G2 (i)).
    /// Refused unless all three root types were composed (#4817 rule 2).
    /// </summary>
    public IReadOnlySet<string> UndatedAccessTermEntityTypes
    {
        get => WhenAllComposed(_undatedAccessTermEntityTypes, nameof(UndatedAccessTermEntityTypes));
        init => _undatedAccessTermEntityTypes = value;
    }

    /// <summary>
    /// FR-20 (unified-access-control-r2 task 036, owner round 59 item 2): <c>true</c> when this caller's own access was
    /// decided by Dataverse — a workforce systemuser composed with <c>ExternalAccess:ImpersonatedRootSets:Enabled</c> on, whose
    /// root ids came from the impersonated read at Read only. Every write route on <c>/api/v1/external</c> then asks
    /// Dataverse, as the caller, for its rights on the target record before writing
    /// (<c>ExternalProjectDataEndpoints.WithDataverseRightsAsync</c>), so no write rests on a constant.
    /// <c>false</c> for every CIAM contact, every workforce contact and every systemuser composed with the flag off: their
    /// routes decide exactly as before this property existed. One composed root type decides it (the flag is read once per
    /// composition); refused when none was composed (#4817 rule 2).
    /// </summary>
    public bool DataverseConfirmsWrites
    {
        get => ComposedRootTypes.Count > 0
            ? _dataverseConfirmsWrites
            : throw new RootTypeNotComposedException(nameof(DataverseConfirmsWrites), ComposedRootTypes);
        init => _dataverseConfirmsWrites = value;
    }

    /// <summary>
    /// #3154 (R4 D-40, owner ruling "Yes, union"): <c>true</c> when this workforce systemuser's A9-linked WorkforceHome
    /// contact's grants open at least one project, matter or work assignment after every veto
    /// (<see cref="AccessibleRecordSet.LinkedContactRecordIds"/> of the three compositions). The record-tab entitlement reads
    /// it (<c>ModuleEntitlementResolver.IsGrantedWorkforceContact</c>), so the linked person sees the tabs those grants open.
    /// Entitlement DATA only, never an access decision; <c>false</c> on every other caller. Refused unless all three root types
    /// were composed (#4817 rule 2).
    /// </summary>
    public bool LinkedContactGrantsOpenRecords
    {
        get => WhenAllComposed(_linkedContactGrantsOpenRecords, nameof(LinkedContactGrantsOpenRecords));
        init => _linkedContactGrantsOpenRecords = value;
    }

    /// <summary>
    /// #3154 review round 1 (F1): per root, the rights in <see cref="ProjectAccess"/>, <see cref="MatterAccess"/> and
    /// <see cref="WorkAssignmentAccess"/> that ONLY the A9-linked WorkforceHome contact's grants give
    /// (<see cref="AccessibleRecordSet.LinkedContactOnlyRights"/>) — not the systemuser's own term, not its derived contact's
    /// grants. The workforce ceiling binds exactly these (<c>WorkforceRoleCeilingGate.BindLinkedContactTermAsync</c>, run by
    /// the one <c>WorkforceCeilingEndpointFilter</c>): a route whose ceiling the Workforce role does not meet loses them, as
    /// the contact signing in itself would be refused. Empty on every other caller.
    /// </summary>
    public IReadOnlyDictionary<(ExternalGrantRootType RootType, Guid RecordId), AccessRights> LinkedContactOnlyRights { get; init; }
        = EmptyLinkedRights;

    private static readonly IReadOnlyDictionary<(ExternalGrantRootType RootType, Guid RecordId), AccessRights> EmptyLinkedRights =
        new Dictionary<(ExternalGrantRootType RootType, Guid RecordId), AccessRights>();

    /// <summary>
    /// #3154 review round 2: whether this systemuser carries anything that exists only through its A9-linked WorkforceHome
    /// contact's grants — a linked-only right (<see cref="LinkedContactOnlyRights"/>, Read included) or the record tabs those
    /// grants open (<see cref="LinkedContactGrantsOpenRecords"/>). The workforce ceiling binds exactly these, as it would bind
    /// the contact signing in itself (<c>WorkforceRoleCeilingGate.BindLinkedContactTermAsync</c> and
    /// <c>BindLinkedContactTermPerTableAsync</c>, run by the one <c>WorkforceCeilingEndpointFilter</c>). Over the root types
    /// that were composed, so it is never refused (#4817 rule 2): a type that was not composed carries no right to bind.
    /// </summary>
    public bool HoldsLinkedContactTerm =>
        SystemUserId is not null
        && (_linkedContactGrantsOpenRecords || LinkedContactOnlyRights.Values.Any(rights => rights != AccessRights.None));

    /// <summary>
    /// #3154 review round 2: this principal without ANY right only the linked WorkforceHome contact's grants give
    /// (<see cref="LinkedContactOnlyRights"/>, Read included) and without the record tabs those grants open — what a route
    /// whose workforce ceiling the role does not meet may use, as the contact signing in itself would be refused there.
    /// A record left with no right is dropped from its map. Every other property is copied unchanged —
    /// <c>CallerPrincipalCopyTests</c> fails when a property is added and not copied. Returns this instance when there is
    /// nothing to remove.
    /// </summary>
    internal CallerPrincipal WithoutLinkedContactOnlyRights() =>
        WithoutLinkedContactOnlyRights(keepRootTypes: EmptyRootTypes, keepRecordTabs: false);

    private static readonly IReadOnlySet<ExternalGrantRootType> EmptyRootTypes = new HashSet<ExternalGrantRootType>();

    /// <summary>
    /// #3154 review round 2 (owner decision A): the per-table form — the linked-only rights on the root types in
    /// <paramref name="keepRootTypes"/> stay (the role can Read that root's table), every other linked-only right goes, Read
    /// included; the record tabs the linked grants open stay only when <paramref name="keepRecordTabs"/>.
    /// </summary>
    internal CallerPrincipal WithoutLinkedContactOnlyRights(IReadOnlySet<ExternalGrantRootType> keepRootTypes, bool keepRecordTabs)
    {
        ArgumentNullException.ThrowIfNull(keepRootTypes);
        if (!HoldsLinkedContactTerm)
            return this;

        var dropped = LinkedContactOnlyRights
            .Where(kvp => kvp.Value != AccessRights.None && !keepRootTypes.Contains(kvp.Key.RootType))
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
        var tabs = _linkedContactGrantsOpenRecords && keepRecordTabs;
        if (dropped.Count == 0 && tabs == _linkedContactGrantsOpenRecords)
            return this;

        AccessRights Narrow(ExternalGrantRootType rootType, Guid recordId, AccessRights rights) =>
            dropped.TryGetValue((rootType, recordId), out var only) ? rights & ~only : rights;

        IReadOnlyDictionary<Guid, AccessRights> NarrowMap(ExternalGrantRootType rootType, IReadOnlyDictionary<Guid, AccessRights> map) =>
            map.Select(kvp => (kvp.Key, Rights: Narrow(rootType, kvp.Key, kvp.Value)))
                .Where(e => !dropped.ContainsKey((rootType, e.Key)) || e.Rights != AccessRights.None)
                .ToDictionary(e => e.Key, e => e.Rights);

        return new CallerPrincipal
        {
            Plane = Plane,
            ContactId = ContactId,
            SystemUserId = SystemUserId,
            ContactUnreadable = ContactUnreadable,
            Email = Email,
            Oid = Oid,
            ComposedRootTypes = ComposedRootTypes,
            HasSeparateLinkedHomeContact = HasSeparateLinkedHomeContact,
            ProjectAccess = _projectAccess
                .Select(p => new CallerProjectAccess
                {
                    ProjectId = p.ProjectId,
                    Rights = Narrow(ExternalGrantRootType.Project, p.ProjectId, p.Rights),
                })
                .Where(p => !dropped.ContainsKey((ExternalGrantRootType.Project, p.ProjectId)) || p.Rights != AccessRights.None)
                .ToList(),
            MatterAccess = NarrowMap(ExternalGrantRootType.Matter, _matterAccess),
            WorkAssignmentAccess = NarrowMap(ExternalGrantRootType.WorkAssignment, _workAssignmentAccess),
            UndatedAccessTermEntityTypes = _undatedAccessTermEntityTypes,
            DataverseConfirmsWrites = _dataverseConfirmsWrites,
            LinkedContactGrantsOpenRecords = tabs,
            LinkedContactOnlyRights = LinkedContactOnlyRights
                .Where(kvp => !dropped.ContainsKey(kvp.Key))
                .ToDictionary(kvp => kvp.Key, kvp => kvp.Value),
            TruncatedRootEntityTypes = TruncatedRootEntityTypes,
        };
    }

    /// <summary>
    /// NFR-03 (task 036): the root entity types (logical names) whose accessible set is KNOWN INCOMPLETE — composition hit
    /// a ceiling with more records available (<see cref="AccessibleRecordSet.Capped"/>, the impersonated read's row cap or
    /// the membership walk's). A response listing records through this scope reports it (the module data fetch's
    /// <c>truncated</c>), so a capped set is never presented as the whole truth. Empty when every set is complete.
    /// </summary>
    /// <remarks>#4817 rule 9: a list scoped by some root types asks <see cref="IsRootSetTruncated"/> for those types.</remarks>
    public IReadOnlySet<string> TruncatedRootEntityTypes { get; init; } = EmptyEntityTypes;

    /// <summary>
    /// #4817 rule 9: whether the accessible set of <paramref name="rootType"/> is known incomplete
    /// (<see cref="TruncatedRootEntityTypes"/>). Refused for a root type that was not composed.
    /// </summary>
    public bool IsRootSetTruncated(ExternalGrantRootType rootType) => WhenComposed(
        rootType, TruncatedRootEntityTypes.Contains(ExternalGrantRoot.LogicalNameFor(rootType)), nameof(IsRootSetTruncated));

    private static readonly IReadOnlySet<string> EmptyEntityTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    private IReadOnlySet<Guid>? _matterIds;
    private IReadOnlySet<Guid>? _workAssignmentIds;

    // ── Every read view below requires Read (unified-access-control-r2 task 136 · defect C2) ─────────────
    //
    // These views used to be key views: "the id is in the map". Two live paths put ids in the map with no
    // rights — a Secure root reached only through an organization grant, and a matter or work-assignment grant
    // row with no level — and every /api/v1/external read route, the module /fetch and /record scope, and /me
    // treated presence as authorization. Both strategies now drop such entries when they build the principal
    // (FromReadBearing), and the views ALSO require Read: two independent layers, so a future construction
    // path that forgets to prune still fails closed here.
    //
    // ⚠️ Test HasFlag(AccessRights.Read), never HasFlag(None): AccessRights is [Flags], so HasFlag(None) is
    // true for every value, including None itself.

    /// <summary>
    /// Matter ids the caller may READ. A DERIVED VIEW over <see cref="MatterAccess"/> (task 033) — not a second
    /// stored collection, so ids and rights cannot disagree. Read-scope injection (<c>Tier2ScopeFilterInjector</c>,
    /// the module <c>ScopeDimension</c>s) consumes this shape unchanged; since task 136 an entry without Read is
    /// not in it.
    /// </summary>
    public IReadOnlySet<Guid> AccessibleMatterIds => _matterIds ??= ReadableIdsOf(MatterAccess);

    /// <summary>Work-assignment ids the caller may READ — a DERIVED VIEW over <see cref="WorkAssignmentAccess"/>.</summary>
    public IReadOnlySet<Guid> AccessibleWorkAssignmentIds =>
        _workAssignmentIds ??= ReadableIdsOf(WorkAssignmentAccess);

    /// <summary>
    /// The projects the caller may READ, with their rights — the entries /me lists and the project list returns.
    /// An entry on <see cref="ProjectAccess"/> without Read is not one of them (task 136).
    /// </summary>
    public IEnumerable<CallerProjectAccess> ReadableProjects =>
        ProjectAccess.Where(p => p.Rights.HasFlag(AccessRights.Read));

    /// <summary>
    /// The matters and work assignments the caller may READ, each with its DISPLAY level — what /me lists as
    /// <c>records</c> beside <see cref="ReadableProjects"/> (spaarke-SPA-external-access-platform-r4 task 008; uac-r2 review
    /// 2026-11-13, condition A).
    /// </summary>
    /// <remarks>
    /// <para><b>Source.</b> The principal's own <see cref="MatterAccess"/> / <see cref="WorkAssignmentAccess"/>, filtered to
    /// Read — the same derived view as <see cref="AccessibleMatterIds"/> / <see cref="AccessibleWorkAssignmentIds"/>, and the
    /// same dictionaries <see cref="GetMatterRights"/> / <see cref="GetWorkAssignmentRights"/> (and so the read routes'
    /// <c>RightsForRoot</c>) read. A level is therefore emitted only for a record the read routes admit, and it is exactly
    /// <see cref="ExternalAccessLevels.ToDisplayLevel"/> of the rights they decide on. A None key (or any entry without Read)
    /// is not listed; a vetoed record is not in the map at all. No new read.</para>
    /// <para>⚠️ <b>Display only.</b> For a <see cref="DataverseConfirmsWrites"/> caller the level is the composed READ view
    /// (as for projects); every action stays server-checked.</para>
    /// <para>Refused unless all three root types were composed (#4817 rule 2).</para>
    /// </remarks>
    public IEnumerable<(ExternalGrantRootType RootType, Guid RecordId, ExternalAccessLevel Level)> ReadableRecordLevels =>
        WhenAllComposed(
            DisplayLevelsOf(ExternalGrantRootType.Matter, _matterAccess)
                .Concat(DisplayLevelsOf(ExternalGrantRootType.WorkAssignment, _workAssignmentAccess)),
            nameof(ReadableRecordLevels));

    private static IEnumerable<(ExternalGrantRootType RootType, Guid RecordId, ExternalAccessLevel Level)> DisplayLevelsOf(
        ExternalGrantRootType rootType, IReadOnlyDictionary<Guid, AccessRights> rights)
    {
        foreach (var (recordId, recordRights) in rights)
        {
            // Read first (task 136's view rule); ToDisplayLevel then cannot be null (Read alone is ViewOnly).
            if (recordRights.HasFlag(AccessRights.Read) && ExternalAccessLevels.ToDisplayLevel(recordRights) is { } level)
                yield return (rootType, recordId, level);
        }
    }

    /// <summary>All project ids the caller can READ (for list construction).</summary>
    public IEnumerable<Guid> GetAccessibleProjectIds() => ReadableProjects.Select(p => p.ProjectId);

    /// <summary>All matter ids the caller can READ (task 028; Read-gated by task 136).</summary>
    public IReadOnlySet<Guid> GetAccessibleMatterIds() => AccessibleMatterIds;

    /// <summary>All work-assignment ids the caller can READ (task 028; Read-gated by task 136).</summary>
    public IReadOnlySet<Guid> GetAccessibleWorkAssignmentIds() => AccessibleWorkAssignmentIds;

    /// <summary>
    /// Whether the caller holds <see cref="AccessRights.Read"/> on the specified project. Until task 136 this was
    /// "the id is in <see cref="ProjectAccess"/>", which a None-rights entry satisfied.
    /// </summary>
    public bool HasProjectAccess(Guid projectId) => GetEffectiveRights(projectId).HasFlag(AccessRights.Read);

    /// <summary>
    /// The entries of an evaluator answer that carry <see cref="AccessRights.Read"/> — the construction-time
    /// half of task 136's two layers. Both plane strategies build <see cref="ProjectAccess"/>,
    /// <see cref="MatterAccess"/> and <see cref="WorkAssignmentAccess"/> through this, so neither can admit a
    /// record the caller holds nothing on, whatever the evaluator returned.
    /// </summary>
    public static IReadOnlyDictionary<Guid, AccessRights> FromReadBearing(IReadOnlyDictionary<Guid, AccessRights> rights)
    {
        ArgumentNullException.ThrowIfNull(rights);
        return rights
            .Where(kvp => kvp.Value.HasFlag(AccessRights.Read))
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
    }

    private static IReadOnlySet<Guid> ReadableIdsOf(IReadOnlyDictionary<Guid, AccessRights> rights) =>
        rights.Where(kvp => kvp.Value.HasFlag(AccessRights.Read)).Select(kvp => kvp.Key).ToHashSet();

    /// <summary>
    /// The DISPLAY level for the specified project, or null if the caller has no access.
    /// ⚠️ Display only — authorize on <see cref="GetEffectiveRights(Guid)"/>.
    /// </summary>
    public ExternalAccessLevel? GetAccessLevel(Guid projectId) =>
        ProjectAccess.FirstOrDefault(p => p.ProjectId == projectId)?.AccessLevel;

    /// <summary>
    /// The effective <see cref="AccessRights"/> on a PROJECT. Fail-closed: a project the caller cannot
    /// access yields <see cref="AccessRights.None"/>.
    /// </summary>
    /// <remarks>
    /// Task 033 made this a direct read of the stored rights. It previously re-derived them from a
    /// coarse level, which is why the workforce plane's blanket Collaborate stamp could overwrite a
    /// deliberate ViewOnly grant (register A-8).
    /// </remarks>
    public AccessRights GetEffectiveRights(Guid projectId) =>
        ProjectAccess.FirstOrDefault(p => p.ProjectId == projectId)?.Rights ?? AccessRights.None;

    /// <summary>
    /// The effective <see cref="AccessRights"/> on a MATTER (task 033). Fail-closed: absence is
    /// <see cref="AccessRights.None"/>, never a default grant.
    /// </summary>
    public AccessRights GetMatterRights(Guid matterId) =>
        MatterAccess.TryGetValue(matterId, out var rights) ? rights : AccessRights.None;

    /// <summary>
    /// The effective <see cref="AccessRights"/> on a WORK ASSIGNMENT (task 033). Fail-closed.
    /// </summary>
    public AccessRights GetWorkAssignmentRights(Guid workAssignmentId) =>
        WorkAssignmentAccess.TryGetValue(workAssignmentId, out var rights) ? rights : AccessRights.None;

    /// <summary>
    /// The effective <see cref="AccessRights"/> on a grant root of any type (unified-access-control-r2 task 140) — the
    /// one dispatch over <see cref="GetEffectiveRights"/>, <see cref="GetMatterRights"/> and
    /// <see cref="GetWorkAssignmentRights"/>. Fail-closed: a root the caller cannot reach is <see cref="AccessRights.None"/>,
    /// so "out of scope" and "insufficient rights" are one answer.
    /// </summary>
    internal AccessRights RightsOn(ExternalGrantRootType rootType, Guid rootId) => rootType switch
    {
        ExternalGrantRootType.Project => GetEffectiveRights(rootId),
        ExternalGrantRootType.Matter => GetMatterRights(rootId),
        ExternalGrantRootType.WorkAssignment => GetWorkAssignmentRights(rootId),
        _ => AccessRights.None,
    };

    /// <summary>
    /// Whether the caller is a CONTACT principal (unified-access-control-r2 task 140): a CIAM contact, or a workforce
    /// caller that resolved to a contact only. The principal KIND decides — a workforce SYSTEMUSER carries
    /// <see cref="SystemUserId"/> and is never a contact principal, even when it also carries a linked contact id (task
    /// 141's user↔contact link). Not a plane test: both planes produce contact principals (ADR-028 A3).
    /// </summary>
    public bool IsContactPrincipal => SystemUserId is null && ContactId != Guid.Empty;
}

/// <summary>
/// The outcome of resolving a request to a <see cref="CallerPrincipal"/>: exactly one of a resolved
/// principal or a failure <see cref="IResult"/> (401/403 ProblemDetails) to short-circuit the request.
/// </summary>
public sealed class CallerPrincipalResolution
{
    /// <summary>The resolved principal on success; null on failure.</summary>
    public CallerPrincipal? Principal { get; private init; }

    /// <summary>The short-circuit ProblemDetails result on failure; null on success.</summary>
    public IResult? Failure { get; private init; }

    /// <summary>True when a principal was resolved.</summary>
    public bool IsResolved => Principal is not null;

    /// <summary>Constructs a resolved outcome.</summary>
    public static CallerPrincipalResolution Resolved(CallerPrincipal principal)
        => new() { Principal = principal ?? throw new ArgumentNullException(nameof(principal)) };

    /// <summary>Constructs a failure outcome carrying the ProblemDetails result to return.</summary>
    public static CallerPrincipalResolution Denied(IResult failure)
        => new() { Failure = failure ?? throw new ArgumentNullException(nameof(failure)) };

    /// <summary>
    /// The ProblemDetails detail of a <see cref="BinderFault"/> answer. Fixed text: no exception text, and nothing about
    /// the caller (no tenant, oid, UPN or email).
    /// </summary>
    internal const string BinderFaultDetail =
        "Your sign-in could not be completed because your account could not be checked right now. Try again in a moment.";

    /// <summary>
    /// R4 FR-28 (#2269): true for the three deny codes that mean the contact lookup, create or bind FAILED (Dataverse could
    /// not answer), not that the caller was refused. ADR-028: an indeterminate access result is a retryable 503, never a
    /// 403. Every other deny code is a real answer and keeps its own status.
    /// </summary>
    internal static bool IsBinderFault(string? denyCode) => denyCode is ContactBindingDecision.DenyContactLookupFailed
        or ContactBindingDecision.DenyContactCreateFailed
        or ContactBindingDecision.DenyContactBindFailed;

    /// <summary>
    /// The answer for an <see cref="IsBinderFault"/> code on BOTH planes: 503 ProblemDetails with the same deny code as
    /// <c>reasonCode</c> (what the 403 carried before) and as <c>errorCode</c>, and <see cref="BinderFaultDetail"/>. The SPA
    /// retries it (FR-28). Nothing was created or bound.
    /// </summary>
    internal static CallerPrincipalResolution BinderFault(string denyCode) => Denied(Results.Problem(
        statusCode: StatusCodes.Status503ServiceUnavailable,
        title: "Service Unavailable",
        detail: BinderFaultDetail,
        extensions: new Dictionary<string, object?>
        {
            ["reasonCode"] = denyCode,
            ["errorCode"] = denyCode,
        }));
}

/// <summary>
/// One plane's resolution strategy. R2's "add a third plane = add one registration" seam: the resolver
/// selects the strategy whose <see cref="Plane"/> matches the request, so a new plane is purely
/// additive.
/// </summary>
public interface ICallerPrincipalStrategy
{
    /// <summary>The plane this strategy resolves.</summary>
    CallerPrincipalPlane Plane { get; }

    /// <summary>Resolves the (already-authenticated) request to a principal or a failure result.</summary>
    Task<CallerPrincipalResolution> ResolveAsync(HttpContext httpContext, CancellationToken ct);

    /// <summary>
    /// #4817: the same resolution, composing only the root types in <paramref name="rootTypes"/>, decided after sign-in is
    /// resolved. A strategy that does not implement it composes all three.
    /// </summary>
    Task<CallerPrincipalResolution> ResolveAsync(HttpContext httpContext, CancellationToken ct, RootTypesNeeded rootTypes) =>
        ResolveAsync(httpContext, ct);
}

/// <summary>
/// Resolves an authenticated collaboration request to a plane-agnostic <see cref="CallerPrincipal"/>.
/// </summary>
public interface ICallerPrincipalResolver
{
    /// <summary>Resolves the request: selects the plane by token issuer, delegates to that strategy.</summary>
    Task<CallerPrincipalResolution> ResolveAsync(HttpContext httpContext, CancellationToken ct);

    /// <summary>
    /// #4817: the same resolution, composing only the root types in <paramref name="rootTypes"/>. A resolver that does not
    /// implement it composes all three.
    /// </summary>
    Task<CallerPrincipalResolution> ResolveAsync(HttpContext httpContext, CancellationToken ct, RootTypesNeeded rootTypes) =>
        ResolveAsync(httpContext, ct);
}

/// <inheritdoc />
public sealed class CallerPrincipalResolver : ICallerPrincipalResolver
{
    private readonly IReadOnlyDictionary<CallerPrincipalPlane, ICallerPrincipalStrategy> _strategies;
    private readonly string? _ciamTenantId;
    private readonly ILogger<CallerPrincipalResolver> _logger;

    public CallerPrincipalResolver(
        IEnumerable<ICallerPrincipalStrategy> strategies,
        IConfiguration configuration,
        ILogger<CallerPrincipalResolver> logger)
    {
        ArgumentNullException.ThrowIfNull(strategies);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(logger);

        _strategies = strategies.ToDictionary(s => s.Plane);
        _ciamTenantId = configuration.GetSection("Ciam")["TenantId"];
        _logger = logger;
    }

    /// <inheritdoc />
    public Task<CallerPrincipalResolution> ResolveAsync(HttpContext httpContext, CancellationToken ct) =>
        ResolveAsync(httpContext, ct, RootTypesNeeded.All);

    /// <inheritdoc />
    public Task<CallerPrincipalResolution> ResolveAsync(HttpContext httpContext, CancellationToken ct, RootTypesNeeded rootTypes)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(rootTypes);

        var plane = DeterminePlane(httpContext.User);
        if (!_strategies.TryGetValue(plane, out var strategy))
        {
            // No strategy registered for the detected plane — fail closed rather than serve unscoped.
            _logger.LogError(
                "[CALLER] No caller-principal strategy registered for plane {Plane}; denying (fail-closed).",
                plane);
            return Task.FromResult(CallerPrincipalResolution.Denied(
                Results.Problem(
                    statusCode: StatusCodes.Status401Unauthorized,
                    title: "Unauthorized",
                    detail: "The authenticated caller could not be resolved to a collaboration principal.",
                    type: "https://tools.ietf.org/html/rfc7235#section-3.1")));
        }

        return strategy.ResolveAsync(httpContext, ct, rootTypes);
    }

    /// <summary>
    /// Selects the plane by token issuer: CIAM iff the issuer is a <c>*.ciamlogin.com</c> authority OR
    /// the tenant (<c>tid</c>) equals the configured CIAM tenant; otherwise workforce. Deterministic —
    /// a token validates against exactly one authority (the multi-scheme policy authenticated whichever
    /// one matched), so exactly one plane applies.
    /// A principal authenticated by the WorkforceHome scheme (ADR-028 A9, task 046) is ALWAYS the workforce plane, decided
    /// by the scheme before any iss/tid test: a home principal never resolves on the CIAM plane.
    /// </summary>
    internal CallerPrincipalPlane DeterminePlane(ClaimsPrincipal user)
    {
        if (WorkforcePrincipalResolver.IsWorkforceHomePrincipal(user))
        {
            return CallerPrincipalPlane.Workforce;
        }

        var issuer = user.FindFirst("iss")?.Value;
        if (!string.IsNullOrEmpty(issuer) &&
            issuer.Contains("ciamlogin.com", StringComparison.OrdinalIgnoreCase))
        {
            return CallerPrincipalPlane.CiamContact;
        }

        if (!string.IsNullOrEmpty(_ciamTenantId))
        {
            var tid = MembershipEndpoints.ExtractTenantId(user);
            if (!string.IsNullOrEmpty(tid) &&
                string.Equals(tid, _ciamTenantId, StringComparison.OrdinalIgnoreCase))
            {
                return CallerPrincipalPlane.CiamContact;
            }
        }

        return CallerPrincipalPlane.Workforce;
    }
}

/// <summary>
/// CIAM contact strategy — the external SPA's caller (ADR-028 A1). Resolves the Dataverse contact by the
/// stable <c>oid</c> bound to <c>contact.sprk_externalobjectid</c> (task 141), then takes the Tier-2 record
/// scope from the unified evaluator (<see cref="IAccessibleRecordSetService.ComposeForCiamContactAsync"/>), so
/// the Restricted veto (FR-21), Secure direct-only suppression (FR-22) and the No Access List (FR-23) apply
/// to a ciamlogin.com token exactly as they do to the same contact on a workforce token (task 135 · defect C1).
/// The email bind survives only as the repair path for an invite whose oid write failed; the CIAM plane never
/// creates a contact (task 141).
/// </summary>
/// <remarks>
/// <para>Task 141: resolution moved from <c>ExternalParticipationService</c> (the grant-data reader) to
/// <see cref="ContactIdentityBinder"/>, which runs the one binding decision both planes share. Each deny now
/// carries the decision's OWN code — ambiguity, collision, unreadable binding, inactive contact — instead of
/// one <c>contact_not_found</c> for all of them, so the audit trail can tell an outage from an identity conflict.</para>
/// <para>Task 135: before it this strategy built the principal from <c>ExternalParticipationService.GetGrantSetAsync</c>
/// alone, on each grant's all-sources level: none of the three rules ran, so a contact on the No Access
/// List, holding a grant on a Restricted record, or inheriting an organization grant on a Secure record kept
/// full access here. The strategy now holds no authorization logic of its own — it maps the evaluator's
/// <c>(recordId → rights)</c> answer onto the principal, the same way <see cref="WorkforcePrincipalStrategy"/>
/// does. An evaluator fault propagates (the request fails); there is no grants-only fallback.</para>
/// </remarks>
public sealed class CiamContactPrincipalStrategy : ICallerPrincipalStrategy
{
    private readonly ContactIdentityBinder _binder;
    private readonly IAccessibleRecordSetService _accessibleSet;
    private readonly ILogger<CiamContactPrincipalStrategy> _logger;

    public CiamContactPrincipalStrategy(
        ContactIdentityBinder binder,
        IAccessibleRecordSetService accessibleSet,
        ILogger<CiamContactPrincipalStrategy> logger)
    {
        _binder = binder ?? throw new ArgumentNullException(nameof(binder));
        _accessibleSet = accessibleSet ?? throw new ArgumentNullException(nameof(accessibleSet));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public CallerPrincipalPlane Plane => CallerPrincipalPlane.CiamContact;

    /// <inheritdoc />
    public Task<CallerPrincipalResolution> ResolveAsync(HttpContext httpContext, CancellationToken ct) =>
        ResolveAsync(httpContext, ct, RootTypesNeeded.All);

    /// <inheritdoc />
    public async Task<CallerPrincipalResolution> ResolveAsync(HttpContext httpContext, CancellationToken ct, RootTypesNeeded rootTypes)
    {
        ArgumentNullException.ThrowIfNull(rootTypes);
        var user = httpContext.User;

        // Stable identity: the CIAM 'oid' is the canonical link to Contact.sprk_externalobjectid
        // (ADR-028 A1). Email/UPN is a first-login fallback that then binds the oid.
        var oid = user.FindFirstValue("oid")
            ?? user.FindFirstValue("http://schemas.microsoft.com/identity/claims/objectidentifier");
        var email = user.FindFirstValue("preferred_username")
            ?? user.FindFirstValue("upn")
            ?? user.FindFirstValue(ClaimTypes.Email)
            ?? user.FindFirstValue("email");

        if (string.IsNullOrEmpty(oid) && string.IsNullOrEmpty(email))
        {
            _logger.LogWarning("[EXT-AUTH] CIAM token missing both oid and email/UPN identity claims");
            return CallerPrincipalResolution.Denied(Results.Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Unauthorized",
                detail: "Identity token is missing required user identity claims",
                type: "https://tools.ietf.org/html/rfc7235#section-3.1"));
        }

        // Task 185: the invite code the SPA carries from the invite link (design §4.1 step 5). Read only here, on the CIAM
        // plane; the workforce strategy never sees it. A bound caller resolves by oid and the code is not consulted. The
        // code is never logged and never echoed back.
        var binding = await _binder
            .ResolveCiamCallerAsync(oid, email, ReadInviteCode(httpContext.Request), httpContext.RequestAborted)
            .ConfigureAwait(false);

        if (!binding.IsResolved)
        {
            var code = binding.DenyCode ?? ContactBindingDecision.DenyContactNotFound;
            _logger.LogWarning(
                "[EXT-AUTH] Cannot resolve Dataverse Contact ({DenyCode}; oid present: {HasOid}, email present: {HasEmail})",
                code, !string.IsNullOrEmpty(oid), !string.IsNullOrEmpty(email));

            // R4 FR-28: a lookup/create/bind that FAILED is not a refusal: a retryable 503 with the same code.
            if (CallerPrincipalResolution.IsBinderFault(code))
            {
                return CallerPrincipalResolution.BinderFault(code);
            }

            // A person whose external access an administrator removed is answered exactly as one who is not invited; the
            // log line above (and the binder's) keeps the specific code for operators.
            var answer = code == ContactBindingDecision.DenyContactRemoved ? ContactBindingDecision.DenyContactNotInvited : code;
            return CallerPrincipalResolution.Denied(ProblemDetailsHelper.Forbidden(answer, CiamDenyDetail(answer)));
        }

        var contactId = binding.ContactId!.Value;

        // Outside-counsel access is GRANT-ONLY and explicit (task 028 / design §2): the caller sees the
        // roots granted via sprk_externalrecordaccess — projects, matters and work assignments, each at
        // its granted level — and NO membership/assignment/rollup-derived access.
        //
        // Task 135 (C1): that grant term, and the three rules that narrow it, come from the ONE contact-
        // plane composition the workforce contact also uses. Nothing here reads a grant's level: the
        // evaluator decides which level counts (DirectAccessLevel on a Secure root) and which records
        // survive (deny list, then Restricted).
        //
        // #2851: the request's access memo is created HERE, single-threaded, before the concurrent compositions
        // start, so none of them is the first to touch HttpContext.Items (RequestAccessMemo.For).
        RequestAccessMemo.For(httpContext);
        var principal = (await ComposeAsync(
                _accessibleSet, contactId, email, oid, httpContext.RequestAborted, rootTypes.ForCiamContact())
            .ConfigureAwait(false)).Principal;

        var held = principal.RootCountsForLog;
        _logger.LogInformation(
            "[EXT-AUTH] Contact {ContactId} authenticated (oid-resolved: {ByOid}) — accessible roots: {Projects} project / {Matters} matter / {Was} work-assignment (composed: {ComposedRootTypes})",
            contactId, !string.IsNullOrEmpty(oid), held.Projects, held.Matters, held.WorkAssignments, principal.ComposedRootTypes.Order());

        return CallerPrincipalResolution.Resolved(principal);
    }

    /// <summary>
    /// The CIAM contact's principal: the ONE contact-plane composition
    /// (<see cref="IAccessibleRecordSetService.ComposeForCiamContactAsync"/>) of each grant root, its Read-bearing entries
    /// mapped onto the principal. Shared with the Assign Task recipient gate (ontology task 168, fix round 2), which asks the
    /// portal's events-list rule for a contact who is not the one signed in, so the two cannot build different principals.
    /// <see cref="ContactPrincipalComposition.Capped"/>: a composition stopped at its ceiling, so the principal may lack a root
    /// the contact holds. An evaluator fault propagates.
    /// </summary>
    /// <param name="rootTypes">#4817: the root types to compose; null (every caller but the strategy) means all three.</param>
    internal static async Task<ContactPrincipalComposition> ComposeAsync(
        IAccessibleRecordSetService accessibleSet, Guid contactId, string? email, string? oid, CancellationToken ct,
        IReadOnlySet<ExternalGrantRootType>? rootTypes = null)
    {
        ArgumentNullException.ThrowIfNull(accessibleSet);
        var composedTypes = rootTypes ?? ExternalRootTypes.All;

        // Each call names its own table (AssignedAccessTablesGuardTests reads them); a type not needed is never started.
        Task<AccessibleRecordSet>? Start(ExternalGrantRootType rootType, Func<Task<AccessibleRecordSet>> compose) =>
            composedTypes.Contains(rootType) ? compose() : null;

        // #2845: the compositions run CONCURRENTLY (started in this order), sharing the request's memo of the
        // subject-level reads. Their results, and the first fault in project → matter → work-assignment order, are exactly
        // what the sequential awaits gave (AwaitInOrderAsync).
        var (accessibleProjects, accessibleMatters, accessibleWorkAssignments) = await AwaitInOrderAsync(
                Start(ExternalGrantRootType.Project, () => accessibleSet.ComposeForCiamContactAsync(contactId, AccessibleRecordSetService.ProjectEntity, ct)),
                Start(ExternalGrantRootType.Matter, () => accessibleSet.ComposeForCiamContactAsync(contactId, AccessibleRecordSetService.MatterEntity, ct)),
                Start(ExternalGrantRootType.WorkAssignment, () => accessibleSet.ComposeForCiamContactAsync(contactId, AccessibleRecordSetService.WorkAssignmentEntity, ct)))
            .ConfigureAwait(false);

        // Per-record rights, straight from the evaluator — as WorkforcePrincipalStrategy does. Only entries
        // carrying Read reach the principal (task 136 · C2): a record the caller holds nothing on is not one
        // of its records, whatever map it came in.
        var projectAccess = CallerPrincipal.FromReadBearing(RightsOf(accessibleProjects))
            .Select(kvp => new CallerProjectAccess { ProjectId = kvp.Key, Rights = kvp.Value })
            .ToList();
        var matterAccess = CallerPrincipal.FromReadBearing(RightsOf(accessibleMatters));
        var workAssignmentAccess = CallerPrincipal.FromReadBearing(RightsOf(accessibleWorkAssignments));

        return new ContactPrincipalComposition(
            new CallerPrincipal
            {
                Plane = CallerPrincipalPlane.CiamContact,
                ContactId = contactId,
                SystemUserId = null,
                Email = email ?? string.Empty,
                Oid = oid,
                ComposedRootTypes = composedTypes,
                ProjectAccess = projectAccess,
                MatterAccess = matterAccess,
                WorkAssignmentAccess = workAssignmentAccess,
            },
            accessibleProjects, accessibleMatters, accessibleWorkAssignments);
    }

    /// <summary>
    /// #4817: the rights of a composed set; an empty map for a type that was not composed, which the principal then refuses to
    /// read (<see cref="CallerPrincipal.ComposedRootTypes"/>).
    /// </summary>
    internal static IReadOnlyDictionary<Guid, AccessRights> RightsOf(AccessibleRecordSet? set) =>
        set?.Rights ?? new Dictionary<Guid, AccessRights>();

    /// <summary>
    /// #2845: the per-type compositions, awaited as if one after another. Those needed are already running (null: not
    /// needed by this request, never started, #4817); this waits for
    /// every one to finish (so none is left running past the request's authorization), then takes the results in
    /// project → matter → work-assignment order — and so rethrows the FIRST of them to fault or be cancelled, in that order,
    /// exactly as the sequential awaits did. A later composition's fault is observed (never an unobserved task exception).
    /// </summary>
    internal static async Task<(AccessibleRecordSet? Projects, AccessibleRecordSet? Matters, AccessibleRecordSet? WorkAssignments)>
        AwaitInOrderAsync(Task<AccessibleRecordSet>? projects, Task<AccessibleRecordSet>? matters, Task<AccessibleRecordSet>? workAssignments)
    {
        try
        {
            await Task.WhenAll(new[] { projects, matters, workAssignments }.OfType<Task<AccessibleRecordSet>>()).ConfigureAwait(false);
        }
        catch
        {
            // Rethrown below, in order: the first faulted or cancelled task of project → matter → work assignment.
        }

        return (
            projects is null ? null : await projects.ConfigureAwait(false),
            matters is null ? null : await matters.ConfigureAwait(false),
            workAssignments is null ? null : await workAssignments.ConfigureAwait(false));
    }

    /// <summary>
    /// Task 185: the request header that carries the invite code from the SPA (design §4.1). Listed in the CORS allow-list
    /// (<c>CorsModule</c>).
    /// </summary>
    internal const string InviteCodeHeader = "X-Spaarke-Invite-Code";

    /// <summary>
    /// The invite code the request presents, or null when it presents none. Exactly one header value that is
    /// <see cref="InviteCode.IsWellFormed"/> counts; anything else (absent, repeated, malformed) is "no code".
    /// </summary>
    internal static string? ReadInviteCode(HttpRequest request)
    {
        if (!request.Headers.TryGetValue(InviteCodeHeader, out var values) || values.Count != 1)
        {
            return null;
        }

        var code = values[0]?.Trim();
        return InviteCode.IsWellFormed(code) ? code : null;
    }

    /// <summary>
    /// The ProblemDetails detail for a CIAM deny. States only what the decision established (FR-B03) — and
    /// says so plainly where the fix is an administrator's, so a refused external user is not left guessing.
    /// </summary>
    internal static string CiamDenyDetail(string code) => code switch
    {
        ContactBindingDecision.DenyContactNotFound =>
            "No contact is registered for this sign-in. External users are added by invitation.",
        ContactBindingDecision.DenyContactInactive =>
            "The contact for this sign-in has been deactivated.",
        ContactBindingDecision.DenyContactOidAmbiguous or ContactBindingDecision.DenyContactEmailAmbiguous =>
            "More than one contact matches this sign-in, so access cannot be resolved. An administrator has been "
            + "alerted through an identity-collision flag.",
        ContactBindingDecision.DenyContactBoundToDifferentOid or ContactBindingDecision.DenyContactLinkedToOtherUser =>
            "The contact for this email belongs to another sign-in. An administrator has been alerted through an "
            + "identity-collision flag.",
        ContactBindingDecision.DenyContactBindingUnreadable =>
            "The contact for this sign-in carries an identity binding that cannot be read. An administrator has "
            + "been alerted through an identity-collision flag.",
        ContactBindingDecision.DenyContactKeyConflict =>
            "Another contact holds the identity key for this sign-in, so it cannot be bound. An administrator has been "
            + "alerted through an identity-collision flag.",
        ContactBindingDecision.DenyContactNotInvited =>
            // Task 185 (design §4.1 step 6, §4.2): never says whether a code was missing or wrong.
            "This sign-in has not been invited to this workspace, or the invitation link was not used. Open the invitation "
            + "link from your email in this browser and sign in again. If it has expired, ask the person who works with you "
            + "here to invite you again.",
        _ => "Access could not be resolved for this sign-in. Please try again.",
    };
}

/// <summary>
/// Workforce strategy — wraps task 020's <see cref="IWorkforcePrincipalResolver"/> and task 022's
/// <see cref="IAccessibleRecordSetService"/> to produce the Tier-2 record scope (R2 NFR-08). A
/// workforce caller sees ONLY the projects in its composed accessible set (systemuser → ADR-034
/// membership; contact → grants ∪ standing-grant membership) — NEVER all projects. Reproduces
/// <c>WorkforceCallerAuthorizationFilter</c>'s deny semantics.
/// </summary>
public sealed class WorkforcePrincipalStrategy : ICallerPrincipalStrategy
{
    // ── The blanket Collaborate stamp is GONE (task 033 / FR-19 / register A-8) ───────────────────
    //
    // Until 2026-09-04 this class carried a blanket `Collaborate` constant and stamped it over
    // EVERY project in the accessible set. (The constant's name is deliberately not written here:
    // the FR-19 acceptance check is a repo-wide grep that must return ZERO, and a prose mention
    // would defeat it.) It was justified as "the accessible set is the
    // record-scope (NFR-08) boundary; the level governs within-project rights only" — but those are
    // not separable, because the stamp WAS the level every downstream rights check read. A deliberate
    // ViewOnly grant to a workforce caller therefore conferred Read|Create|Write, and the Create/Write
    // gates already sitting on the mutating routes could never fire.
    //
    // Rights now come from the evaluator's (recordId -> rights) answer, per record. Nothing here
    // supplies a default: a record absent from the map is absent from the principal.
    //
    // ⚠️ Do NOT reintroduce a per-plane default level. If a plane needs one it belongs in the
    // evaluator as a TERM (see AccessibleRecordSetService.MembershipTermRights), where it composes
    // under highest-wins max instead of overwriting every other term.

    /// <summary>The root entity types whose accessible sets are composed onto the principal (task 028 —
    /// polymorphic Tier-2 scoping). Each is membership/assignment ∪ own-contact grants for that type.</summary>
    internal const string ProjectEntity = "sprk_project";
    internal const string MatterEntity = "sprk_matter";
    internal const string WorkAssignmentEntity = "sprk_workassignment";

    /// <summary>
    /// The ProblemDetails detail for <see cref="WorkforceMembershipTest.DenyGuestUseHomeSignin"/> (#2128). It names no
    /// tenant, id or address, and reads the same inside Teams, where the person cannot pick another account in place.
    /// </summary>
    internal const string GuestUseHomeSignInDetail =
        "You're signed in as a guest of the Spaarke directory. Sign in with your own organization's work account instead: "
        + "open the portal in a browser and choose your work or school account.";

    /// <summary>
    /// The ProblemDetails detail for <see cref="ContactBindingDecision.DenyContactNotInvited"/> on the workforce plane: the
    /// email matches a record, but no current invitation names this sign-in. Never says which part of the invitation did not
    /// match.
    /// </summary>
    internal const string WorkforceNotInvitedDetail =
        "Your work account has not been invited to this workspace yet, or the invitation has expired. Ask the person who "
        + "works with you here to invite you again.";

    private readonly IWorkforcePrincipalResolver _resolver;
    private readonly IAccessibleRecordSetService _accessibleSet;
    private readonly ILogger<WorkforcePrincipalStrategy> _logger;
    private readonly IContactIdentityStore? _identityStore;

    /// <param name="identityStore">
    /// The A9 licensed-user email read for the <c>registration_required</c> answer's <c>licensedUser</c> routing hint (R4
    /// task 041, FR-25, #2192). Optional only so the strategy's existing unit constructions keep compiling: the host
    /// always resolves it (the store is a registered singleton, <c>ExternalAccessModule</c>). Without it the hint is
    /// <c>false</c>, which is the behaviour before FR-25 (the form shows and the registration POST decides).
    /// </param>
    public WorkforcePrincipalStrategy(
        IWorkforcePrincipalResolver resolver,
        IAccessibleRecordSetService accessibleSet,
        ILogger<WorkforcePrincipalStrategy> logger,
        IContactIdentityStore? identityStore = null)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _accessibleSet = accessibleSet ?? throw new ArgumentNullException(nameof(accessibleSet));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _identityStore = identityStore;
    }

    /// <summary>
    /// R4 FR-25 (#2192): whether the caller's OWN home-token email belongs to an enabled licensed user, decided exactly as the
    /// registration route decides its <c>licensed_user_link_required</c> refusal: the same email rule
    /// (<see cref="Api.ExternalAccess.ExternalRegistrationEndpoints.TokenEmail"/>, the email claim only), the same read
    /// (<see cref="IContactIdentityStore.FindEnabledSystemUsersByEmailAsync"/>) and the same decision
    /// (<see cref="ContactBindingDecision.DecideLicensedUserEmail"/>). A ROUTING hint only: it tells the SPA to show the
    /// "Link my account" step instead of the profile form. It grants nothing, chooses no link target and authorizes nothing;
    /// the link route still proves the Spaarke-tenant guest server-side. No email, Unknown, NotLicensed or a failed read →
    /// <c>false</c> (the form shows, and the registration POST answers as before). The log carries only the outcome.
    /// Unlike the POST, the hint does not run the binder's column-readability probes first: in a mis-provisioned
    /// environment a licensed user reaches the link step (whose route makes its own checks) rather than the POST's
    /// "registration environment" refusal. Deliberate; the hint never grants.
    /// </summary>
    /// <param name="email">The caller's registration email (<see cref="Api.ExternalAccess.ExternalRegistrationEndpoints.TokenEmail"/>), or null.</param>
    private async Task<bool> IsLicensedUserEmailAsync(string? email, CancellationToken ct)
    {
        if (_identityStore is null || email is null) return false;
        try
        {
            var lookup = await _identityStore.FindEnabledSystemUsersByEmailAsync(email, ct).ConfigureAwait(false);
            return ContactBindingDecision.DecideLicensedUserEmail(lookup, email) == LicensedUserEmailOutcome.LicensedUser;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "[WF-AUTH] Licensed-user hint unavailable ({ExceptionType}); the registration form is shown", ex.GetType().Name);
            return false;
        }
    }

    /// <inheritdoc />
    public CallerPrincipalPlane Plane => CallerPrincipalPlane.Workforce;

    /// <inheritdoc />
    public Task<CallerPrincipalResolution> ResolveAsync(HttpContext httpContext, CancellationToken ct) =>
        ResolveAsync(httpContext, ct, RootTypesNeeded.All);

    /// <inheritdoc />
    public async Task<CallerPrincipalResolution> ResolveAsync(HttpContext httpContext, CancellationToken ct, RootTypesNeeded rootTypes)
    {
        ArgumentNullException.ThrowIfNull(rootTypes);
        var resolution = await _resolver
            .ResolveAsync(httpContext.User, httpContext.RequestAborted)
            .ConfigureAwait(false);

        if (!resolution.IsResolved)
        {
            // Same deny mapping as WorkforceCallerAuthorizationFilter (task 020).
            switch (resolution.DenyReason)
            {
                case WorkforceDenyReason.MissingIdentityClaims:
                    _logger.LogWarning("[WF-AUTH] Denying request: {DenyCode}", resolution.DenyCode);
                    return CallerPrincipalResolution.Denied(Results.Problem(
                        statusCode: StatusCodes.Status401Unauthorized,
                        title: "Unauthorized",
                        detail: "Identity token is missing required user identity claims",
                        type: "https://tools.ietf.org/html/rfc7235#section-3.1",
                        extensions: new Dictionary<string, object?> { ["reasonCode"] = resolution.DenyCode }));

                case WorkforceDenyReason.PrincipalNotResolved
                    when resolution.DenyCode == WorkforcePrincipalResolver.DenyRegistrationRequired:
                    // ADR-028 A9 (task 046): the registration form's prefill, from the home token. Display data only —
                    // nothing here is trusted for authorization, and nothing is written.
                    _logger.LogInformation("[WF-AUTH] Denying request: {DenyCode}", resolution.DenyCode);
                    var home = WorkforcePrincipalResolver.WorkforceHomeIdentity(httpContext.User) is { } homeIdentity
                        ? new ClaimsPrincipal(homeIdentity)
                        : httpContext.User;
                    var prefill = WorkforceCallerClaims.From(home);
                    // R4 FR-27 (#2449): the prefill email is the one the registration route would use
                    // (ExternalRegistrationEndpoints.TokenEmail: the email claim only, exactly one value), NOT
                    // WorkforceCallerClaims.TokenEmail, whose preferred_username / upn fallback showed an address the
                    // registration then refused. No usable email → null, and the SPA shows its email-missing screen
                    // instead of a form that cannot succeed. The names stay as WorkforceCallerClaims reads them.
                    var registrationEmail = Api.ExternalAccess.ExternalRegistrationEndpoints.TokenEmail(home);
                    // R4 FR-25: the routing hint (see IsLicensedUserEmailAsync). Only the caller's own token email is read.
                    var licensedUser = await IsLicensedUserEmailAsync(registrationEmail, httpContext.RequestAborted)
                        .ConfigureAwait(false);
                    return CallerPrincipalResolution.Denied(Results.Problem(
                        statusCode: StatusCodes.Status403Forbidden,
                        title: "Forbidden",
                        detail: "Registration is required before this account can sign in.",
                        extensions: new Dictionary<string, object?>
                        {
                            ["reasonCode"] = resolution.DenyCode,
                            ["givenName"] = prefill.GivenName,
                            ["familyName"] = prefill.FamilyName,
                            ["email"] = registrationEmail,
                            ["licensedUser"] = licensedUser,
                        }));

                case WorkforceDenyReason.PrincipalNotResolved
                    when resolution.DenyCode == ContactBindingDecision.DenyOwnerUnconfigured:
                    // ISS-005 (#1673): the first sign-in could not create the caller's contact because no customer owner team
                    // resolves (ExternalAccess:CustomerBusinessUnitId unset, the Secure Record unit, or not one default team).
                    // The same answer the registration route gives for the same cause: 500, the same reason code, nothing created.
                    _logger.LogError("[WF-AUTH] Denying request: {DenyCode}", resolution.DenyCode);
                    return CallerPrincipalResolution.Denied(Results.Problem(
                        statusCode: StatusCodes.Status500InternalServerError,
                        title: "Internal Server Error",
                        detail: "Sign-in is not configured for this organization. Nothing was created; contact your administrator.",
                        extensions: new Dictionary<string, object?>
                        {
                            ["reasonCode"] = resolution.DenyCode,
                            ["errorCode"] = resolution.DenyCode,
                        }));

                case WorkforceDenyReason.PrincipalNotResolved
                    when resolution.DenyCode == WorkforceMembershipTest.DenyGuestUseHomeSignin:
                    // #2128: the customer-tenant guest is told where to sign in instead. Same shape as the CIAM plane's
                    // contact_not_invited (ProblemDetailsHelper.Forbidden with a detail).
                    _logger.LogWarning("[WF-AUTH] Denying request: {DenyCode}", resolution.DenyCode);
                    return CallerPrincipalResolution.Denied(ProblemDetailsHelper.Forbidden(
                        WorkforceMembershipTest.DenyGuestUseHomeSignin, GuestUseHomeSignInDetail));

                case WorkforceDenyReason.PrincipalNotResolved
                    when resolution.DenyCode is ContactBindingDecision.DenyContactNotInvited
                        or ContactBindingDecision.DenyContactRemoved:
                    // The email bind needs a current invite naming this sign-in: the fix is a new invitation. Same shape as
                    // the CIAM plane's contact_not_invited, so the SPA shows this detail. A person whose external access an
                    // administrator removed gets this same answer; the log line keeps the specific code for operators.
                    _logger.LogWarning("[WF-AUTH] Denying request: {DenyCode}", resolution.DenyCode);
                    return CallerPrincipalResolution.Denied(ProblemDetailsHelper.Forbidden(
                        ContactBindingDecision.DenyContactNotInvited, WorkforceNotInvitedDetail));

                case WorkforceDenyReason.PrincipalNotResolved
                    when CallerPrincipalResolution.IsBinderFault(resolution.DenyCode):
                    // R4 FR-28 (#2269): the contact lookup, create or bind FAILED; a retryable 503 with the same code,
                    // never a 403 (ADR-028). Same answer as the CIAM plane.
                    _logger.LogWarning("[WF-AUTH] Sign-in not completed (retryable): {DenyCode}", resolution.DenyCode);
                    return CallerPrincipalResolution.BinderFault(resolution.DenyCode!);

                case WorkforceDenyReason.PrincipalNotResolved:
                default:
                    _logger.LogWarning("[WF-AUTH] Denying request: {DenyCode}", resolution.DenyCode);
                    return CallerPrincipalResolution.Denied(ProblemDetailsHelper.Forbidden(
                        resolution.DenyCode ?? WorkforcePrincipalResolver.DenyPrincipalNotResolved));
            }
        }

        var principal = resolution.Principal!;

        // #2851: the request's access memo is created HERE, single-threaded, before the concurrent compositions
        // start, so none of them is the first to touch HttpContext.Items (RequestAccessMemo.For).
        RequestAccessMemo.For(httpContext);
        var composed = await ComposeAsync(
                _accessibleSet, principal, WorkforcePrincipalResolver.ExtractTokenEmail(httpContext.User), httpContext.RequestAborted,
                rootTypes.ForWorkforce(principal))
            .ConfigureAwait(false);

        var held = composed.Principal.RootCountsForLog;
        _logger.LogInformation(
            "[WF-AUTH] Workforce {Kind} (systemuser={SystemUserId}, contact={ContactId}) resolved with " +
            "{Projects} project / {Matters} matter / {Was} work-assignment accessible roots (project sources: {Sources}; " +
            "composed: {ComposedRootTypes}).",
            principal.Kind, principal.SystemUserId, principal.ContactId, held.Projects, held.Matters, held.WorkAssignments,
            composed.ProjectSourcesForLog, composed.Principal.ComposedRootTypes.Order());

        return CallerPrincipalResolution.Resolved(composed.Principal);
    }

    /// <summary>
    /// The workforce caller's principal: the three compositions of <see cref="IAccessibleRecordSetService.ComposeAsync"/>
    /// (project, matter, work assignment, in that order), their Read-bearing entries mapped onto the principal. Lifted out of
    /// <see cref="ResolveAsync"/> unchanged (ontology task 168, fix round 3) so the Assign Task recipient gate composes a
    /// WorkforceHome contact's principal exactly as the portal does for that contact's ContactOnly sign-in (the two
    /// derived-member terms included). <paramref name="email"/> is the token's (display only). An evaluator fault propagates.
    /// </summary>
    /// <param name="rootTypes">#4817: the root types to compose; null (every caller but the strategy) means all three.</param>
    internal static async Task<ContactPrincipalComposition> ComposeAsync(
        IAccessibleRecordSetService accessibleSet, WorkforcePrincipal principal, string? email, CancellationToken ct,
        IReadOnlySet<ExternalGrantRootType>? rootTypes = null)
    {
        ArgumentNullException.ThrowIfNull(accessibleSet);
        ArgumentNullException.ThrowIfNull(principal);
        var composedTypes = rootTypes ?? ExternalRootTypes.All;

        // As in the CIAM strategy: each call names its own table; a type not needed is never started.
        Task<AccessibleRecordSet>? Start(ExternalGrantRootType rootType, Func<Task<AccessibleRecordSet>> compose) =>
            composedTypes.Contains(rootType) ? compose() : null;

        // Compose the Tier-2 record scope (task 022, generalized to polymorphic roots by task 028) — the
        // SAME common accessible-record-set the workforce download gate uses, now composed for EACH root
        // type (project / matter / work assignment). This is what prevents a workforce caller from seeing
        // all records merely by authenticating (R2 NFR-08). Each set = membership/assignment ∪ own-contact
        // grants for that type.
        //
        // #2845: concurrently, as the CIAM strategy does (CiamContactPrincipalStrategy.AwaitInOrderAsync): started in this
        // order, results and the first fault taken in this order.
        var (accessibleProjects, accessibleMatters, accessibleWorkAssignments) = await CiamContactPrincipalStrategy.AwaitInOrderAsync(
                Start(ExternalGrantRootType.Project, () => accessibleSet.ComposeAsync(principal, ProjectEntity, ct)),
                Start(ExternalGrantRootType.Matter, () => accessibleSet.ComposeAsync(principal, MatterEntity, ct)),
                Start(ExternalGrantRootType.WorkAssignment, () => accessibleSet.ComposeAsync(principal, WorkAssignmentEntity, ct)))
            .ConfigureAwait(false);
        var composedSets = new[] { accessibleProjects, accessibleMatters, accessibleWorkAssignments }
            .OfType<AccessibleRecordSet>()
            .ToArray();

        // Per-record rights, straight from the evaluator — no stamp, no per-plane default. Only entries
        // carrying Read reach the principal (task 136 · C2); until then this copied every key, a None-rights
        // one included, and every presence-gated read admitted it.
        var projectAccess = CallerPrincipal.FromReadBearing(CiamContactPrincipalStrategy.RightsOf(accessibleProjects))
            .Select(kvp => new CallerProjectAccess { ProjectId = kvp.Key, Rights = kvp.Value })
            .ToList();
        var matterAccess = CallerPrincipal.FromReadBearing(CiamContactPrincipalStrategy.RightsOf(accessibleMatters));
        var workAssignmentAccess = CallerPrincipal.FromReadBearing(CiamContactPrincipalStrategy.RightsOf(accessibleWorkAssignments));

        return new ContactPrincipalComposition(new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.Workforce,
            ContactId = principal.ContactId ?? Guid.Empty,
            SystemUserId = principal.SystemUserId,
            ContactUnreadable = principal.ContactUnreadable,
            Email = email ?? string.Empty,
            Oid = principal.Oid,
            ComposedRootTypes = composedTypes,
            HasSeparateLinkedHomeContact = principal.IsSystemUser && principal.HasSeparateLinkedHomeContact,
            ProjectAccess = projectAccess,
            MatterAccess = matterAccess,
            WorkAssignmentAccess = workAssignmentAccess,
            // Task 140: where an UNDATED term (standing-grant membership, organization expansion) ran — the contact-side
            // grant route caps an issued grant's expiry at the grantor's own only when their level rests on a dated grant.
            UndatedAccessTermEntityTypes = composedSets
                .Where(set => set.Sources.StandingGrantMembership || set.Sources.OrgExpansionMembership)
                .Select(set => set.EntityType)
                .ToHashSet(StringComparer.OrdinalIgnoreCase),
            // Task 036 (FR-20): Dataverse decided this caller's own access, so its writes are confirmed against Dataverse.
            // The flag is read once per composition, so the three sets agree; if flags ever become per type, decide this
            // per entity type: the confirmation widens composed rights on the write routes, but delete-own then also needs
            // Dataverse Delete, and /me switches the SPA's create controls to each list's canCreate.
            DataverseConfirmsWrites = composedSets.Any(set => set.Sources.ImpersonatedRootSet),
            // #3154: the linked WorkforceHome contact's grants open a record (record tabs follow the composed rights).
            LinkedContactGrantsOpenRecords = composedSets.Any(set => set.LinkedContactRecordIds.Count > 0),
            // #3154 review round 1 (F1): which rights exist only through that contact's grants — the ones the workforce ceiling binds.
            LinkedContactOnlyRights = LinkedOnly(ExternalGrantRootType.Project, accessibleProjects)
                .Concat(LinkedOnly(ExternalGrantRootType.Matter, accessibleMatters))
                .Concat(LinkedOnly(ExternalGrantRootType.WorkAssignment, accessibleWorkAssignments))
                .ToDictionary(e => e.Key, e => e.Rights),
            // NFR-03 (task 036): a set known to be incomplete is carried to the responses that list through it.
            TruncatedRootEntityTypes = composedSets
                .Where(set => set.Capped)
                .Select(set => set.EntityType)
                .ToHashSet(StringComparer.OrdinalIgnoreCase),
        }, accessibleProjects, accessibleMatters, accessibleWorkAssignments);
    }

    /// <summary>#3154 review round 1: a set's linked-contact-only rights, keyed by root type, for the principal.</summary>
    private static IEnumerable<((ExternalGrantRootType RootType, Guid RecordId) Key, AccessRights Rights)> LinkedOnly(
        ExternalGrantRootType rootType, AccessibleRecordSet? set) =>
        set is null
            ? Array.Empty<((ExternalGrantRootType, Guid), AccessRights)>()
            : set.LinkedContactOnlyRights.Select(kvp => ((rootType, kvp.Key), kvp.Value));
}

/// <summary>
/// What <see cref="CiamContactPrincipalStrategy.ComposeAsync"/> or <see cref="WorkforcePrincipalStrategy.ComposeAsync"/>
/// composed: the principal, and the sets it was mapped from. Reading the set of a root type the request did not compose
/// throws (#4817), as on the principal.
/// </summary>
internal sealed class ContactPrincipalComposition
{
    private readonly AccessibleRecordSet? _projects;
    private readonly AccessibleRecordSet? _matters;
    private readonly AccessibleRecordSet? _workAssignments;

    /// <summary>A null set: that root type was not composed.</summary>
    public ContactPrincipalComposition(
        CallerPrincipal principal, AccessibleRecordSet? projects, AccessibleRecordSet? matters, AccessibleRecordSet? workAssignments)
    {
        Principal = principal ?? throw new ArgumentNullException(nameof(principal));
        _projects = projects;
        _matters = matters;
        _workAssignments = workAssignments;
    }

    public CallerPrincipal Principal { get; }

    public AccessibleRecordSet Projects => _projects ?? throw NotComposed(nameof(Projects));

    public AccessibleRecordSet Matters => _matters ?? throw NotComposed(nameof(Matters));

    public AccessibleRecordSet WorkAssignments => _workAssignments ?? throw NotComposed(nameof(WorkAssignments));

    /// <summary>The project set's sources for the sign-in log; null when projects were not composed.</summary>
    public AccessibleRecordSetSources? ProjectSourcesForLog => _projects?.Sources;

    /// <summary>Any of the compositions stopped at its ceiling (<see cref="AccessibleRecordSet.Capped"/>): the principal
    /// may lack a root.</summary>
    public bool Capped => _projects is { Capped: true } || _matters is { Capped: true } || _workAssignments is { Capped: true };

    /// <summary>
    /// The set composed for <paramref name="entityType"/> (project, matter or work assignment); null for any other entity.
    /// </summary>
    public AccessibleRecordSet? SetFor(string entityType) => entityType switch
    {
        AccessibleRecordSetService.ProjectEntity => Projects,
        AccessibleRecordSetService.MatterEntity => Matters,
        AccessibleRecordSetService.WorkAssignmentEntity => WorkAssignments,
        _ => null,
    };

    private RootTypeNotComposedException NotComposed(string set) => new(set, Principal.ComposedRootTypes);
}
