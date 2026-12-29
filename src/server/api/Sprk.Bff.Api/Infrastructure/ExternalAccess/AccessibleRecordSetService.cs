// teams-app-r1 Task 022 (2026-08-04) — Accessible-record-set composition (the core authz gate).
//
// design.md §5 / spec FR-06 — authorization is uniform ("is this record in the principal's
// accessible-record set?"), but the SET is composed per principal plane:
//
//     accessible(principal) =
//         systemuser  → ADR-034 membership (auto — trusted internal staff, Dataverse-governed)
//       ∪ contact     → sprk_externalrecordaccess grants (per-record, materialized)
//       ∪ contact     → standing-grant runtime membership (IFF contact.sprk_standinggrant is set)
//
// EXACT composition rules honored here (design §5 per-principal table):
//   • systemuser principal  = ADR-034 membership ONLY (automatic). No grants/standing term.
//   • contact-only principal = sprk_externalrecordaccess grants  ∪  (standing-grant membership
//                              IFF the contact holds a standing grant). NEVER automatic membership
//                              without an explicit grant OR an explicit standing-grant policy flag.
//
// This GENERALIZES the CIAM-only ExternalCallerContext.HasProjectAccess record∈set check (which
// modeled the contact-grant plane only) to compose all three sources for EVERY principal type task
// 020 resolves. It is the single place the authorization boundary is composed + audited, and is the
// authz-before-stream gate task 030 (broker document access) depends on.
//
// unified-access-control-r2 task 135 (defect C1): the CIAM contact (external SPA) is composed HERE too,
// through ComposeForCiamContactAsync — the same contact-plane composition and veto pipeline as the
// workforce contact, minus the two derived-member terms (owner decision A2; see ComposeContactPlaneAsync).
// Before that, the CIAM strategy built its scope from the grant set alone and no veto ran on it.
//
// Broker-only (ADR-028 A2 NFR-02): reads membership/grant/flag data APP-ONLY against the already-
// resolved principal (task 020). No caller-token exchange (no OBO), no Graph SDK types, no
// AI-internal types.

using Microsoft.Extensions.Options;
using Spaarke.Dataverse;               // AccessRights — the rights type (root CLAUDE.md §11: reuse, do not fork)
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Ai.Membership.Models;
using Sprk.Bff.Api.Services.Identity;
using SecureRootInheritance = Sprk.Bff.Api.Services.Access.SecureRootInheritance; // #1410: the ONE parent walk

namespace Sprk.Bff.Api.Infrastructure.ExternalAccess;

/// <summary>
/// Composes and evaluates the accessible-record set for a resolved <see cref="WorkforcePrincipal"/>
/// per design.md §5 / spec FR-06 — and, since task 135, for a resolved CIAM contact
/// (<see cref="ComposeForCiamContactAsync"/>). The single enforcement primitive: given a principal + entity
/// type + record id, decide membership in the composed set (deny anything outside it).
/// </summary>
/// <remarks>
/// ADR-010 testing seam: the interface lets the endpoint filter (and task 030) be exercised against
/// a substitute composer, and lets the composition itself be unit-tested per principal plane.
/// </remarks>
public interface IAccessibleRecordSetService
{
    /// <summary>
    /// Composes the full accessible-record set of the given <paramref name="entityType"/> for the
    /// principal, unioning the design §5 sources that apply to the principal's plane.
    /// </summary>
    Task<AccessibleRecordSet> ComposeAsync(
        WorkforcePrincipal principal, string entityType, CancellationToken ct);

    /// <summary>
    /// Composes the accessible-record set of <paramref name="entityType"/> for a CIAM (Entra External ID)
    /// contact — the external SPA's caller, already resolved to <paramref name="contactId"/> by its plane
    /// strategy (unified-access-control-r2 task 135 · defect C1).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The SAME contact-plane composition a workforce contact-only principal gets through
    /// <see cref="ComposeAsync"/> — one implementation, not a copy: the explicit grant term with Secure
    /// pre-max suppression (FR-22), then the deny-list veto over the contact and its organizations (FR-23),
    /// then Restricted (FR-21, nothing contact-sourced survives).
    /// </para>
    /// <para>
    /// The one difference is that the two DERIVED-MEMBER terms (standing-grant membership and organization
    /// expansion) are not composed: a CIAM contact has never had them, and owner decision A2 (round 3,
    /// 2026-09-30) keeps both planes as they work today. See the branch point in the shared composition.
    /// </para>
    /// <para>
    /// Takes a contact id rather than a <see cref="WorkforcePrincipal"/> on purpose: a CIAM caller is not a
    /// workforce identity, and passing one through as a <see cref="WorkforcePrincipal"/> would hand its
    /// <c>Kind</c>, <c>TenantId</c> and <c>Oid</c> to code written for workforce callers. Identity resolution
    /// (ADR-028 A1, oid-first) stays with the caller; this method never resolves identity.
    /// </para>
    /// <para>
    /// The result's <see cref="AccessibleRecordSet.PrincipalKind"/> is
    /// <see cref="WorkforcePrincipalKind.ContactOnly"/>: the set is a contact's, whichever plane asked.
    /// </para>
    /// </remarks>
    Task<AccessibleRecordSet> ComposeForCiamContactAsync(
        Guid contactId, string entityType, CancellationToken ct);

    /// <summary>
    /// The enforcement decision: does the principal hold <see cref="AccessRights.Read"/> on
    /// <paramref name="recordId"/> of <paramref name="entityType"/>? A <c>false</c> result MUST be enforced
    /// as a DENY (not merely an omission) by the caller.
    /// </summary>
    /// <remarks>
    /// Read only — it answers "may the caller SEE this record", not "may the caller change it".
    /// A mutating route MUST use <see cref="IsOperationPermittedAsync"/> instead; treating membership
    /// as permission to write is the defect FR-19 removes.
    /// <para>
    /// Task 136 (defect C2): this used to answer "is the id a key in the composed map", and two live paths
    /// put keys in that map with no rights at all (a Secure-suppressed organization grant; a matter or work
    /// assignment grant row with no level). It now answers through <see cref="AccessibleRecordSet.Contains"/>,
    /// which means "holds Read".
    /// </para>
    /// </remarks>
    Task<bool> IsRecordAccessibleAsync(
        WorkforcePrincipal principal, string entityType, Guid recordId, CancellationToken ct);

    /// <summary>
    /// The rights-aware enforcement decision (task 033 / FR-19): does the principal hold
    /// <b>every</b> right in <paramref name="requiredRights"/> on <paramref name="recordId"/>?
    /// </summary>
    /// <remarks>
    /// Fail-closed on every path: an empty record id, a record outside the composed set, and rights
    /// that do not cover the requirement all return <c>false</c>. A faulted composition throws rather
    /// than returning <c>false</c>, so a caller cannot mistake an outage for a considered deny.
    /// </remarks>
    Task<bool> IsOperationPermittedAsync(
        WorkforcePrincipal principal,
        string entityType,
        Guid recordId,
        AccessRights requiredRights,
        CancellationToken ct);

    /// <summary>
    /// The WRITE-time No Access check (unified-access-control-r2 task 139 · FR-23 · C4 fix direction): does the FR-23
    /// deny veto allow <paramref name="recordId"/> to this grantee, deny it, or could it not tell? Only
    /// <see cref="NoAccessCheckAnswer.Allowed"/> lets a grant proceed.
    /// </summary>
    /// <param name="entityType">The root's LOGICAL name (<c>sprk_project</c> / <c>sprk_matter</c> / <c>sprk_workassignment</c>).</param>
    /// <param name="recordId">The record the grant would be written on.</param>
    /// <param name="granteeContactId">The contact grantee, checked as a direct subject AND through its active
    /// organization memberships (read here). <c>null</c> for an organization-wide grant, or for a contact that does
    /// not exist yet.</param>
    /// <param name="granteeOrganizationIds">Further organization subjects: the organization of an organization-wide
    /// grant, or the firm a contact grant names.</param>
    /// <remarks>
    /// <para>The decision comes from the SAME code as the read-path veto (<c>ResolveDenyVetoAsync</c>) — the record's
    /// referenced organizations, the subject's wall set, the one <see cref="INoAccessListReader"/> — so the key shapes
    /// are never re-implemented for the write path.</para>
    /// <para><b>A tri-state, not a <c>bool</c></b> (task 142 r4 · owner round 13 item 4). A provable entry answers
    /// <see cref="NoAccessCheckAnswer.Denied"/>. A READ FAULT answers <see cref="NoAccessCheckAnswer.Unverifiable"/> —
    /// an unreadable membership read, an unreadable referenced-organization read, a fail-closed or absent deny-list
    /// answer, a call without a record, and any exception other than the caller's own cancellation (an HttpClient
    /// timeout included). Before r4 every one of them was absorbed into "denied", so a caller could not tell an outage
    /// from the record's policy. Both refusals fail CLOSED: a caller must never grant on anything but
    /// <see cref="NoAccessCheckAnswer.Allowed"/>, and must report <see cref="NoAccessCheckAnswer.Unverifiable"/> as a
    /// fault. Nothing to check (no contact, no organization) answers <see cref="NoAccessCheckAnswer.Allowed"/>.</para>
    /// <para>Never throws, except for the caller's own cancellation.</para>
    /// </remarks>
    Task<NoAccessCheckAnswer> CheckGranteeNoAccessAsync(
        string entityType,
        Guid recordId,
        Guid? granteeContactId,
        IReadOnlyCollection<Guid> granteeOrganizationIds,
        CancellationToken ct);
}

/// <summary>
/// The write-time No Access check's answer (unified-access-control-r2 task 142 r4 · owner round 13 item 4) — a
/// TRI-STATE, so a read fault is reported as a fault instead of being absorbed into "denied".
/// </summary>
public enum NoAccessCheckAnswer
{
    /// <summary>Every input was read and no active entry covers the grantee on the record: the grant may proceed.</summary>
    Allowed,

    /// <summary>An active No Access entry covers the grantee on the record — the record's policy. Refuse.</summary>
    Denied,

    /// <summary>
    /// The check could not be completed (Dataverse 5xx, throttling, a timeout, unreadable memberships or referenced
    /// organizations, a fail-closed or absent deny-list answer). Refuse — fail closed, it NEVER grants — and report it
    /// as a fault, never as an entry on the list.
    /// </summary>
    Unverifiable,
}

/// <summary>
/// The composed accessible-record set for one principal + entity type, with source provenance for
/// auditability. <see cref="Contains"/> is the enforcement check.
/// </summary>
public sealed class AccessibleRecordSet
{
    public required WorkforcePrincipalKind PrincipalKind { get; init; }
    public required string EntityType { get; init; }

    /// <summary>
    /// The evaluator's answer: <c>(recordId → rights)</c> (unified-access-control-r2 task 032 / FR-19).
    /// <para>
    /// This replaces a bare <c>HashSet&lt;Guid&gt;</c>, which STRUCTURALLY could not carry a level —
    /// the reason matters and work assignments had no rights at all (register A-8 / B-8). Terms
    /// contribute per-record rights and compose by HIGHEST-WINS max; vetoes then REMOVE entries.
    /// </para>
    /// <para>
    /// ⚠️ <b>A veto is never a value in this map.</b> "No Access" is not representable as a level: under
    /// max() a low value is simply ignored, so an ethical wall modelled as a level would fail silently
    /// in exactly the case it exists for (ADR-003 as amended by task 030). Vetoes delete keys.
    /// </para>
    /// <para>
    /// <b>No key without Read (task 136 · defect C2).</b> Every composition removes, as its last step, any
    /// entry whose rights lack <see cref="AccessRights.Read"/> — a Secure-suppressed organization grant and a
    /// level-less matter or work-assignment grant row both used to survive here as a key worth nothing, and
    /// every presence-gated read admitted it. The views below (<see cref="RecordIds"/>,
    /// <see cref="Contains"/>, <see cref="Count"/>) ALSO require Read, so a set built some other way (a
    /// test double, a future composer that forgets the step) still fails closed.
    /// </para>
    /// </summary>
    public required IReadOnlyDictionary<Guid, AccessRights> Rights { get; init; }

    private IReadOnlySet<Guid>? _recordIds;

    /// <summary>
    /// The de-duplicated record ids the principal may READ for this entity type.
    /// <para>
    /// As of task 032 this is a DERIVED VIEW over <see cref="Rights"/>, not a stored second collection,
    /// so ids and rights cannot disagree. Kept at this exact shape so <c>Tier2ScopeFilterInjector</c>,
    /// the module scope predicates and <c>CallerPrincipalResolver</c> are unaffected. Since task 136 an
    /// entry whose rights lack Read is not in this view.
    /// </para>
    /// </summary>
    public IReadOnlySet<Guid> RecordIds => _recordIds ??= Rights
        .Where(kvp => kvp.Value.HasFlag(AccessRights.Read))
        .Select(kvp => kvp.Key)
        .ToHashSet();

    /// <summary>
    /// The rights the principal holds on <paramref name="recordId"/>, or
    /// <see cref="AccessRights.None"/> when the record is not in the set. Fail-closed by construction:
    /// absence is None, never a default grant.
    /// </summary>
    public AccessRights RightsFor(Guid recordId) =>
        Rights.TryGetValue(recordId, out var rights) ? rights : AccessRights.None;

    /// <summary>Which design §5 union terms contributed to this set (audit + test introspection).</summary>
    public required AccessibleRecordSetSources Sources { get; init; }

    /// <summary>
    /// NFR-03 (unified-access-control-r2 task 015): <c>true</c> when composition stopped at the
    /// <see cref="CapLimit"/> ceiling while the source still had more records — i.e. this set is
    /// KNOWN INCOMPLETE. Callers MUST surface it to the user ("Only {CapLimit} records
    /// displayed"); they MUST NOT present a capped set as the whole truth.
    /// <para>
    /// <c>false</c> means composition ran to exhaustion, so the set is complete. Reaching the
    /// ceiling EXACTLY with nothing left to read is complete, not capped — the flag reports
    /// "there is more that you are not seeing", never "the count equals the limit".
    /// </para>
    /// </summary>
    public bool Capped { get; init; }

    /// <summary>
    /// The ceiling that produced <see cref="Capped"/>, so a caller can render the NFR-03
    /// message without hard-coding the number. Meaningful only when <see cref="Capped"/>.
    /// </summary>
    public int CapLimit { get; init; } = MembershipResolveOptions.MaxLimit;

    /// <summary>How many records the principal may read — the size of <see cref="RecordIds"/>.</summary>
    public int Count => RecordIds.Count;

    /// <summary>
    /// #3154 (owner ruling "Yes, union"): the records the A9-linked WorkforceHome contact's grants OPEN for a systemuser
    /// principal — in the set with Read, through that contact's grant term, after every veto that applies to it (its own as a
    /// contact principal, and the systemuser's deny list and Restricted). A record kept only by the systemuser's own term is
    /// not here. Drives the record-tab entitlement (<c>ModuleEntitlementResolver.IsGrantedWorkforceContact</c>); never an
    /// access decision — <see cref="Rights"/> is. Empty on every other composition.
    /// </summary>
    public IReadOnlySet<Guid> LinkedContactRecordIds { get; init; } = EmptyRecordIds;

    /// <summary>
    /// #3154 review round 1 (F1): per record of <see cref="LinkedContactRecordIds"/>, the rights the linked WorkforceHome
    /// contact's term ALONE puts in <see cref="Rights"/> — not also given by the systemuser's own term or by its derived
    /// contact's grants. A right named here exists only because of the linked contact, so a route that relies on it is held
    /// to the workforce ceiling, as the contact signing in itself would be (<c>WorkforceRoleCeilingGate.BindLinkedContactTermAsync</c>).
    /// Entries with no such right are absent. Empty on every other composition.
    /// </summary>
    public IReadOnlyDictionary<Guid, AccessRights> LinkedContactOnlyRights { get; init; } = EmptyRightsMap;

    private static readonly IReadOnlySet<Guid> EmptyRecordIds = new HashSet<Guid>();

    private static readonly IReadOnlyDictionary<Guid, AccessRights> EmptyRightsMap = new Dictionary<Guid, AccessRights>();

    /// <summary>
    /// The enforcement check: <c>true</c> iff the principal holds <see cref="AccessRights.Read"/> on the
    /// record (task 136 · defect C2 — it used to be "the id is a key", which a None-rights key satisfied).
    /// </summary>
    /// <remarks>
    /// <c>HasFlag(Read)</c> on <see cref="AccessRights.None"/> is <c>false</c>, so an absent record and a
    /// present-but-powerless one give the same answer. Never test <c>HasFlag(None)</c>: it is always true.
    /// </remarks>
    public bool Contains(Guid recordId) => RightsFor(recordId).HasFlag(AccessRights.Read);
}

/// <summary>
/// Flags for which design §5 union terms contributed to an <see cref="AccessibleRecordSet"/>.
/// </summary>
/// <param name="SystemUserMembership">systemuser → ADR-034 membership (automatic) term applied.</param>
/// <param name="ContactGrants">contact → sprk_externalrecordaccess grants term applied.</param>
/// <param name="StandingGrantMembership">contact → standing-grant runtime membership term applied
/// (only when the contact held a standing grant).</param>
/// <param name="OrgExpansionMembership">
/// contact → ORG-EXPANSION membership term applied (design §4.5 term 4 / FR-24 + FR-25, task 043):
/// records referencing — via a registry-listed org-typed lookup — an organization the contact actively
/// belongs to, at that organization's standing-grant baseline.
/// <para>
/// ⚠️ <b>Reports that the term RAN, not that it yielded records</b> — <c>true</c> iff at least one
/// organization held a standing grant WITH a recognised baseline, i.e. iff the term COULD contribute.
/// A walk that then matched no records still leaves this <c>true</c>.
/// <para>
/// Wording tightened 2026-09-17 after task 043's code-review gate read the previous phrasing as
/// promising the stronger "did contribute" and flagged the code as contradicting its own doc. The code
/// is right and deliberately mirrors <paramref name="StandingGrantMembership"/>, which task 042 set
/// the same way: an organization with the flag unset, no baseline, or an unreadable row yields
/// <c>Rights == None</c>, never enters a bucket, and leaves this <c>false</c>. That is the rule task
/// 042 actually established — provenance must not claim a term that could contribute nothing (see
/// notes/task-042-standing-grant-levels.md §6.2) — and it is the distinction FR-30 provenance reads
/// (task 064) will consume, so the two flags must mean the same thing.
/// </para>
/// </para>
/// </param>
/// <param name="ImpersonatedRootSet">
/// systemuser → Dataverse's own answer (FR-20, task 036): the root ids came from the impersonated read as the caller
/// (<see cref="IImpersonatedRootSetSource"/>), at Read only, INSTEAD of the ADR-034 membership walk
/// (<paramref name="SystemUserMembership"/> is then <c>false</c>). Set only while
/// <c>ExternalAccess:ImpersonatedRootSets:Enabled</c> is on. A principal composed this way has its writes confirmed against
/// Dataverse (<c>CallerPrincipal.DataverseConfirmsWrites</c>).
/// </param>
/// <param name="LinkedContactGrants">
/// systemuser → the A9-linked WorkforceHome contact's <c>sprk_externalrecordaccess</c> grants term ran (#3154, owner ruling
/// "Yes, union"): <see cref="WorkforcePrincipal.LinkedHomeContactId"/> was set, distinct from the derived contact, on a
/// grant-supported root type. Reports that the term RAN, like <paramref name="ContactGrants"/>; which records it opened is
/// <see cref="AccessibleRecordSet.LinkedContactRecordIds"/>.
/// </param>
public readonly record struct AccessibleRecordSetSources(
    bool SystemUserMembership,
    bool ContactGrants,
    bool StandingGrantMembership,
    bool OrgExpansionMembership = false,
    bool ImpersonatedRootSet = false,
    bool LinkedContactGrants = false);

/// <summary>
/// The outcome of the ONE read of a subject's organization memberships (<c>sprk_contactorganization</c>):
/// two NAMED sets, plus whether the read could be completed at all.
/// </summary>
/// <param name="ConferringOrganizationIds">
/// Organizations whose membership CONFERS access today — an active junction row, current on both date
/// bounds (<c>sprk_startdate</c> ≤ today ≤ <c>sprk_enddate</c>, a null bound being unbounded), under an
/// ACTIVE <c>sprk_organization</c>. Owner decisions D-2 part 1, D-10, and ISS-026's read guard. Read by
/// every ADDITIVE org term: org expansion (here) and org grants
/// (<c>ExternalParticipationService.QueryOrganizationGrantRowsAsync</c>). Empty on a fault.
/// </param>
/// <param name="WallSubjectOrganizationIds">
/// Organizations the subject is checked against by the FR-23 deny veto — every ACTIVE junction row, bounded
/// on <c>statecode</c> ONLY. Deliberately a SUPERSET of the conferring set: an org-keyed ethical wall keeps
/// binding a former member, a not-yet-started one, and a member of an inactive organization (owner D-2
/// part 2, D-10). Date-bounding it would be a fail-OPEN change to a veto. Empty on a fault — so a consumer
/// MUST read <paramref name="Unreadable"/> first.
/// </param>
/// <param name="Unreadable">The read could not be completed. Additive terms contribute nothing; the veto
/// denies every queried candidate.</param>
/// <remarks>
/// <para>🔴 <b>Why this is an outcome and not a list.</b> One junction read feeds two consumers whose safe
/// failure directions are OPPOSITE:</para>
/// <list type="bullet">
/// <item>the ADDITIVE org terms, where over-inclusion is an over-GRANT — so a failed read must contribute
/// NOTHING;</item>
/// <item>the FR-23 deny-veto SUBJECT, where over-inclusion is merely a stricter wall — so a failed read must
/// deny EVERY candidate (the behaviour <c>ResolveDenyVetoAsync</c> has always had).</item>
/// </list>
/// <para>Collapsing both onto a bare empty list converts the veto's fail-CLOSED into a fail-OPEN: an empty
/// subject-org list looks exactly like "belongs to no organization", so the wall simply stops matching.
/// <see cref="Unreadable"/> keeps the two decisions distinct while still costing one read (NFR-02).</para>
/// <para>✅ <b>The guarantee now covers every fault — task 109 (ISS-019, #998).</b> Task 043's code-review
/// gate recorded that <see cref="Unreadable"/> was set only for faults reaching the evaluator as an
/// EXCEPTION (token/API-url acquisition): a junction QUERY failure (HTTP 500/403, timeout) was swallowed
/// inside <c>ExternalParticipationService</c>'s private query into an empty list, arrived as
/// <c>Unreadable: false</c>, and silently removed the wall's organization axis for that subject. The query
/// now returns <see cref="Failed"/> itself, which is the fix "one layer down" that review asked for — not a
/// second query for the veto path, which would have re-introduced the two-snapshot hazard task 043
/// removed.</para>
/// <para>Two NAMED sets rather than one set plus a predicate, so a consumer cannot pick up "the
/// organizations" without saying which question it is asking.</para>
/// </remarks>
internal readonly record struct ActiveOrgMemberships(
    IReadOnlyList<Guid> ConferringOrganizationIds,
    IReadOnlyList<Guid> WallSubjectOrganizationIds,
    bool Unreadable)
{
    /// <summary>No contact subject, or a subject that genuinely belongs to no organization.</summary>
    internal static ActiveOrgMemberships None { get; } = new(Array.Empty<Guid>(), Array.Empty<Guid>(), false);

    /// <summary>The read faulted — contribute nothing, and deny every queried candidate.</summary>
    internal static ActiveOrgMemberships Failed { get; } = new(Array.Empty<Guid>(), Array.Empty<Guid>(), true);
}

/// <inheritdoc />
public sealed class AccessibleRecordSetService : IAccessibleRecordSetService
{
    /// <summary>
    /// The root entity types <c>sprk_externalrecordaccess</c> grants can target (task 028 — closes the
    /// R1 design §5 known-gap #2: grants are no longer project-only). Each grant row carries exactly one
    /// typed root FK (project / matter / work assignment — verified live). Membership (ADR-034) and
    /// standing-grant membership span all entities; grants now span these three root types.
    /// </summary>
    internal const string ProjectEntity = "sprk_project";
    internal const string MatterEntity = "sprk_matter";
    internal const string WorkAssignmentEntity = "sprk_workassignment";

    private static readonly HashSet<string> GrantSupportedRootEntities =
        new(StringComparer.OrdinalIgnoreCase) { ProjectEntity, MatterEntity, WorkAssignmentEntity };

    /// <summary>Whether <c>sprk_externalrecordaccess</c> grants apply to the given entity type.</summary>
    private static bool IsGrantSupported(string entityType) =>
        GrantSupportedRootEntities.Contains(entityType);

    /// <summary>
    /// The granted <c>(recordId → rights)</c> of <paramref name="entityType"/> within a grant set
    /// (task 032 — was <c>GrantedIdsFor</c>, returning bare ids).
    /// <para>
    /// Every root type now contributes its row's OWN level. Matters and work assignments previously
    /// contributed an id and no level, which is the structural defect FR-19 removes.
    /// </para>
    /// </summary>
    private static IEnumerable<KeyValuePair<Guid, AccessRights>> GrantedRightsFor(
        ExternalGrantSet grants, string entityType)
        => GrantedRightsFor(grants, entityType, isDirectOnly: _ => false);

    /// <summary>
    /// The ONE pre-max suppression predicate over a composition's flag read (ADR-003 item 8; FR-22 widened by
    /// task 138): is this record DIRECT-ONLY — Secure OR Limited — for contacts?
    /// </summary>
    /// <remarks>
    /// <para>Both compositions (the systemuser plane's contact-grants term, and the shared contact plane that
    /// serves the workforce contact AND the CIAM contact since task 135) build their predicate HERE, and every
    /// term that suppresses consults it: the grant term (<see cref="GrantedRightsFor(ExternalGrantSet, string, Func{Guid, bool})"/>,
    /// direct level only), the standing-grant membership term and the organization-expansion term (nothing).
    /// There is no second suppression path, and no post-max subtraction.</para>
    /// <para>An id absent from the map is not suppressed. That is safe on the read path because
    /// <c>ExternalParticipationService.GetRootRecordFlagsAsync</c> returns every id it was asked about for a
    /// flag-bearing type (unreadable ones as <see cref="RootRecordFlags.Unreadable"/>, which IS direct-only);
    /// the write-time policy, which cannot rely on that, treats absence as unreadable instead
    /// (<see cref="ExternalGrantLifecycle.DecideGrantPolicy"/>).</para>
    /// </remarks>
    private static Func<Guid, bool> DirectOnlyPredicate(IReadOnlyDictionary<Guid, RootRecordFlags> flags)
        => id => flags.TryGetValue(id, out var f) && f.IsDirectOnly;

    /// <summary>
    /// The grant term with <b>direct-only pre-max suppression</b> applied (task 037 · FR-22; Limited joined
    /// Secure in task 138).
    /// </summary>
    /// <param name="isDirectOnly">Whether a given record id is direct-only for contacts — Secure OR Limited
    /// (<see cref="DirectOnlyPredicate"/>).</param>
    /// <remarks>
    /// For a direct-only record the grant contributes only its <b>direct</b> level — the caller's own grant
    /// rows. Anything inherited through an organization grant is suppressed, per FR-22.
    /// <para>
    /// ⚠️ <b>This is suppression, not subtraction, and the difference is the whole point.</b> The org
    /// contribution is never added, so it cannot participate in the max. Subtracting afterwards would be
    /// wrong in a way that is easy to miss: with a ViewOnly direct grant and a Collaborate org grant, the max
    /// yields Collaborate, and there is no arithmetic that recovers "Read" from it — the direct level has
    /// already been absorbed. That is why <c>ExternalParticipation.DirectAccessLevel</c> exists.
    /// </para>
    /// <para>
    /// A direct-only record whose ONLY source was an org grant has a null direct level, which maps to
    /// <see cref="AccessRights.None"/>. The term enters it at None (the max cannot resurrect it), and
    /// <see cref="RemoveEntriesWithoutRead"/> deletes it at the end of the composition (task 136 · defect C2).
    /// Until then it stayed in the answer as a key worth nothing, and every read route that asked "is the id
    /// present?" admitted it — including the app-only document content download.
    /// </para>
    /// </remarks>
    private static IEnumerable<KeyValuePair<Guid, AccessRights>> GrantedRightsFor(
        ExternalGrantSet grants, string entityType, Func<Guid, bool> isDirectOnly)
    {
        if (string.Equals(entityType, ProjectEntity, StringComparison.OrdinalIgnoreCase))
            return grants.Projects.Select(p => KeyValuePair.Create(
                p.ProjectId,
                ExternalAccessLevels.ToAccessRights(
                    isDirectOnly(p.ProjectId) ? p.DirectAccessLevel : p.AccessLevel)));

        if (string.Equals(entityType, MatterEntity, StringComparison.OrdinalIgnoreCase))
            return grants.MatterGrants.Select(g => KeyValuePair.Create(
                g.RecordId,
                ExternalAccessLevels.ToAccessRights(
                    isDirectOnly(g.RecordId) ? g.DirectAccessLevel : g.AccessLevel)));

        if (string.Equals(entityType, WorkAssignmentEntity, StringComparison.OrdinalIgnoreCase))
            return grants.WorkAssignmentGrants.Select(g => KeyValuePair.Create(
                g.RecordId,
                ExternalAccessLevels.ToAccessRights(
                    isDirectOnly(g.RecordId) ? g.DirectAccessLevel : g.AccessLevel)));

        return Enumerable.Empty<KeyValuePair<Guid, AccessRights>>();
    }

    /// <summary>Every record id any term could contribute — the candidate set for one batched flag read.</summary>
    private static IEnumerable<Guid> GrantedIdsFor(ExternalGrantSet grants, string entityType)
    {
        if (string.Equals(entityType, ProjectEntity, StringComparison.OrdinalIgnoreCase))
            return grants.Projects.Select(p => p.ProjectId);
        if (string.Equals(entityType, MatterEntity, StringComparison.OrdinalIgnoreCase))
            return grants.MatterGrants.Select(g => g.RecordId);
        if (string.Equals(entityType, WorkAssignmentEntity, StringComparison.OrdinalIgnoreCase))
            return grants.WorkAssignmentGrants.Select(g => g.RecordId);
        return Enumerable.Empty<Guid>();
    }

    /// <summary>
    /// The rights a MEMBERSHIP term contributes (ADR-034 membership; standing-grant membership).
    /// <para>
    /// Collaborate-equivalent, which RELOCATES rather than changes today's behaviour: the workforce
    /// strategy currently blanket-stamps Collaborate over every accessible record downstream
    /// (<c>CallerPrincipalResolver</c>, register A-8). Task 032 makes that an explicit TERM LEVEL inside
    /// the evaluator so it composes under max instead of overwriting; the stamp itself is deleted by
    /// task 033, and on the systemuser plane this term is replaced outright by Dataverse's own answer
    /// when the FR-20 swap (task 036) lands.
    /// </para>
    /// <para>
    /// It is a constant here ON PURPOSE: membership confers no per-record level, so inventing a
    /// differentiated one would be fabricating authority the source data does not carry.
    /// </para>
    /// </summary>
    internal const AccessRights MembershipTermRights =
        AccessRights.Read | AccessRights.Write | AccessRights.Create;

    /// <summary>Nothing survives the Restricted veto — used by the contact plane, where every term is contact-sourced.</summary>
    private static readonly IReadOnlyDictionary<Guid, AccessRights> EmptyRights =
        new Dictionary<Guid, AccessRights>();

    /// <summary>
    /// The additive composition: merge a term's contribution into the accumulator, HIGHEST WINS.
    /// <para>
    /// Rights are <c>[Flags]</c>, so "highest wins" is a bitwise OR of the contributed sets — a record
    /// reached by a ViewOnly grant AND an org Collaborate grant ends at the union, exactly as the
    /// grant-row dedupe does within a single term.
    /// </para>
    /// <para>
    /// ⚠️ A term may only ADD or WIDEN. Nothing here can narrow or remove an entry — that is a veto's
    /// job, and vetoes run after the max. Keeping the two operations distinct is what stops "No Access"
    /// from being smuggled in as a low value that max() would silently discard.
    /// </para>
    /// </summary>
    private static void AccumulateTerm(
        Dictionary<Guid, AccessRights> accumulator,
        IEnumerable<KeyValuePair<Guid, AccessRights>> term)
    {
        foreach (var (recordId, rights) in term)
        {
            accumulator[recordId] = accumulator.TryGetValue(recordId, out var existing)
                ? existing | rights
                : rights;
        }
    }

    /// <summary>
    /// The ordered veto pipeline (ADR-003 as amended by task 030 — design §4.5): deny-list (task 039 /
    /// FR-23), then Restricted (task 037 / FR-21). Direct-only suppression (Secure or Limited — task 037 /
    /// FR-22, widened by task 138) happens EARLIER, on the additive TERMS before they are accumulated into
    /// <paramref name="composed"/> — it is not a slot in this method at all; see the <c>isDirectOnly</c> parameter of
    /// <see cref="GrantedRightsFor(ExternalGrantSet, string, Func{Guid, bool})"/>.
    /// <para>
    /// The order is load-bearing and is asserted by the shape of this method rather than by a comment
    /// elsewhere:
    /// </para>
    /// <list type="number">
    /// <item><b>Pre-max suppression (Secure or Limited)</b> — must run BEFORE the max, on the TERMS. After the max
    /// the suppressed term has already won and the suppression is a no-op on the only inputs that
    /// mattered. (Not in this method — see above.)</item>
    /// <item><b>Deny list</b> — post-max, FIRST among the vetoes below; removes the entry.</item>
    /// <item><b>Restricted</b> — post-max, after the deny list; removes the entry (or keeps a
    /// non-contact-sourced survivor).</item>
    /// </list>
    /// <para>
    /// A veto REMOVES a key. It never writes a value, and there is no <c>AccessRights</c> value in this
    /// codebase that means "denied" — absence is the only representation of no access.
    /// </para>
    /// </summary>
    /// <param name="composed">The post-max map, mutated in place.</param>
    /// <param name="deniedRecordIds">
    /// The FR-23 deny-list veto set for this composition (task 039) — every candidate record id the
    /// principal is denied on, whether by a direct per-record entry or by referencing an organization
    /// the principal (or their active organization membership) is denied against. Computed by the
    /// caller (<see cref="ResolveDenyVetoAsync"/>) BEFORE this method runs, from the SAME candidate id
    /// list used for the flag read below — never derived from <paramref name="composed"/>'s current
    /// keys, so it is unaffected by whatever the Restricted slot does.
    /// </param>
    /// <param name="flags">Veto flags for every candidate record (fail-closed for unreadable ones).</param>
    /// <param name="survivesRestricted">
    /// The rights that are NOT contact-sourced and therefore survive the Restricted veto — the systemuser
    /// plane's own ADR-034 membership term. Empty on the contact plane, where every term is contact-sourced.
    /// </param>
    /// <param name="contactSourcedDenials">
    /// Task 143 (owner N3): records on which the deny list removes only the CONTACT-SOURCED contribution — the
    /// systemuser plane's linked-contact or organization entries on a NON-secure record. Each keeps exactly what
    /// survives Restricted (the non-contact-sourced term), or goes when nothing does. <c>null</c> on the contact
    /// plane, where everything is contact-sourced and the deny list removes the record.
    /// </param>
    private static void ApplyVetoPipeline(
        Dictionary<Guid, AccessRights> composed,
        IReadOnlySet<Guid> deniedRecordIds,
        IReadOnlyDictionary<Guid, RootRecordFlags> flags,
        IReadOnlyDictionary<Guid, AccessRights> survivesRestricted,
        IReadOnlySet<Guid>? contactSourcedDenials = null)
    {
        // Slot 1 — deny list (ethical wall + per-child revocation). Task 039 / FR-23.
        //
        // Runs FIRST, by construction: a record removed here is gone before Restricted's loop below
        // even considers it, so a deny can never be "downgraded" into a survivable Restricted outcome —
        // and, combined with running after the additive max above (in both composers), a Full Access
        // grant plus a matching deny entry can never be resurrected: max() has already run, and nothing
        // after this point can add a key back.
        //
        // The veto REMOVES the key. It does not write None. IsOperationPermittedAsync explicitly
        // rejects AccessRights.None as a CALLER BUG (task 033), so a None written here would be refused
        // as a malformed request rather than honoured as a denial — absence is the only representation
        // of no access.
        foreach (var recordId in deniedRecordIds)
        {
            composed.Remove(recordId);
        }

        // Slot 1b — the contact-sourced half only (task 143, owner N3). On a NON-secure record the internal user's
        // own access is Dataverse's business (C9: access in MDA = access in Teams/SPA), and Q4 scopes the internal
        // wall to secure records; only what came THROUGH the linked contact is vetoed. The same survivor rule as
        // Restricted below, deliberately: the non-contact-sourced term is the part no contact rule may touch.
        if (contactSourcedDenials is not null)
        {
            foreach (var recordId in contactSourcedDenials)
            {
                if (deniedRecordIds.Contains(recordId) || !composed.ContainsKey(recordId))
                {
                    continue;
                }

                if (survivesRestricted.TryGetValue(recordId, out var surviving) && surviving != AccessRights.None)
                {
                    composed[recordId] = surviving;
                }
                else
                {
                    composed.Remove(recordId);
                }
            }
        }

        // Slot 2 — Restricted (sprk_accesspermission == Restricted). Task 037 / FR-21.
        //
        // "Only system users may have access" (register F-4). Every CONTACT-SOURCED contribution is
        // removed regardless of how strong it was — an explicit FullAccess grant included. What remains is
        // whatever the principal held through a non-contact term, which today is the systemuser plane's
        // ADR-034 membership.
        //
        // ⚠️ The veto REMOVES the key when nothing survives. It does not write None. Absence is the only
        // representation of no access: a None value would still be a key in the map, would still appear in
        // the derived RecordIds set, and would still read as "in the accessible set" to any consumer that
        // checks membership rather than rights.
        //
        // Task 137 · defect C5: an INACTIVE root shares this slot. A deactivated project, matter or work assignment
        // confers nothing contact-sourced, with exactly Restricted's survivor rule — the systemuser's own membership
        // stays — and, being read-time, reactivating the record restores access with no data change. An unreadable
        // root is both Restricted and inactive (RootRecordFlags.Unreadable), so it lands here either way.
        foreach (var recordId in composed.Keys.ToList())
        {
            if (!flags.TryGetValue(recordId, out var f) || !f.RemovesContactSourcedAccess)
            {
                continue;
            }

            if (survivesRestricted.TryGetValue(recordId, out var surviving) && surviving != AccessRights.None)
            {
                composed[recordId] = surviving;
            }
            else
            {
                composed.Remove(recordId);
            }
        }
    }

    /// <summary>
    /// The systemuser plane's Restricted survivor: its own term — the ADR-034 membership term, or with
    /// <c>ExternalAccess:ImpersonatedRootSets:Enabled</c> on, Dataverse's answer at Read (task 036) — EXCEPT on a Restricted record when the
    /// systemuser is flagged <c>sprk_isexternal = true</c> (task 114 verifier K1, owner round 67: a Restricted record is for
    /// internal use only, and <see cref="Sprk.Bff.Api.Api.ExternalAccess.InternalShareEndpoints.IsBarredOnRestricted"/> is
    /// the one predicate). There membership survives nothing, exactly as a contact's access does not. Inactive-only records
    /// keep the survivor rule unchanged — inactivity is not a Restricted question.
    /// </summary>
    /// <remarks>
    /// The flag is read only when a membership candidate is Restricted (NFR-02), through the authoritative cached
    /// <see cref="ISystemUserIdentityResolver.IsExternalAsync"/> (flagging a user external takes effect on the next check;
    /// un-flagging can take up to 10 minutes, the cached <c>true</c>). A read
    /// that fails is answered as external (fail closed, ADR-003): the Restricted candidates lose their membership term.
    /// Not here: Dataverse's own business-unit read of a NON-secure Restricted record by a user in that business unit —
    /// accepted as a known limit (owner round 77).
    /// </remarks>
    private async Task<IReadOnlyDictionary<Guid, AccessRights>> SurvivesRestrictedForSystemUserAsync(
        Guid systemUserId, string entityType, IReadOnlyList<KeyValuePair<Guid, AccessRights>> membershipTerm,
        IReadOnlyDictionary<Guid, RootRecordFlags> flags, CancellationToken ct)
    {
        var survives = new Dictionary<Guid, AccessRights>();
        foreach (var (id, rights) in membershipTerm)
        {
            survives[id] = rights;
        }

        var restricted = survives.Keys.Where(id => flags.TryGetValue(id, out var f) && f.IsRestricted).ToList();
        if (restricted.Count == 0)
        {
            return survives;
        }

        bool isExternal;
        try
        {
            isExternal = await _systemUsers.IsExternalAsync(systemUserId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex,
                "[WF-AUTHZ] Whether systemuser {SystemUserId} is flagged external could not be read: failing CLOSED — their " +
                "membership term does not survive on the {Count} Restricted {EntityType} candidate(s) (task 114).",
                systemUserId, restricted.Count, entityType);
            isExternal = true;
        }

        if (!Sprk.Bff.Api.Api.ExternalAccess.InternalShareEndpoints.IsBarredOnRestricted(isExternal, rootIsRestricted: true))
        {
            return survives;
        }

        foreach (var id in restricted)
        {
            survives.Remove(id);
        }

        _logger.LogInformation(
            "[WF-AUTHZ] Systemuser {SystemUserId} is flagged external: {Count} Restricted {EntityType} record(s) keep no " +
            "membership-term access (owner round 67, task 114).", systemUserId, restricted.Count, entityType);
        return survives;
    }

    /// <summary>
    /// The LAST step of every composition, after <see cref="ApplyVetoPipeline"/>: delete every entry whose
    /// rights lack <see cref="AccessRights.Read"/> (unified-access-control-r2 task 136 · defect C2).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two live paths put a key into the composed map with no rights. A Secure root reached only through an
    /// organization grant: the term contributes the null direct level, which is None (FR-22). And a matter or
    /// work-assignment grant row with no <c>sprk_accesslevel</c>, kept as a None key by the grant read. A veto
    /// already removes keys; these were never vetoed, so they stayed — and the external read routes, the module
    /// scope and <c>/me</c> asked "is the id present?", so a key worth nothing admitted reads, including the
    /// app-only document content download. The owner's rule (C9, 2026-09-30) is that a contact gets only the
    /// records it is granted, at the granted level; a record with no rights is not a granted record.
    /// </para>
    /// <para>
    /// Removal, never a sentinel: there is no <see cref="AccessRights"/> value that means "denied", and absence
    /// is the only representation of no access (the same rule the veto slots follow). Task 042 set the
    /// precedent on the standing term — "present but powerless is worse than not accessible".
    /// </para>
    /// <para>
    /// The views on <see cref="AccessibleRecordSet"/> and on <c>CallerPrincipal</c> also require Read, so a
    /// composition that skipped this step would still fail closed there. This step is what keeps the answer
    /// itself honest for every consumer of <see cref="AccessibleRecordSet.Rights"/>.
    /// </para>
    /// </remarks>
    private static void RemoveEntriesWithoutRead(Dictionary<Guid, AccessRights> composed)
    {
        foreach (var (recordId, rights) in composed.ToList())
        {
            if (!rights.HasFlag(AccessRights.Read))
            {
                composed.Remove(recordId);
            }
        }
    }

    /// <summary>Shared "nothing to evaluate / nothing denied" result for <see cref="ResolveDenyVetoAsync"/>.</summary>
    private static readonly IReadOnlySet<Guid> EmptyDeniedSet = new HashSet<Guid>();

    /// <summary>
    /// The FR-23 deny veto's answer for one candidate batch (task 142 r4 · owner round 13 item 4): the candidates a
    /// matching entry provably denies, and — kept APART — the candidates that could not be evaluated because a read
    /// faulted.
    /// </summary>
    /// <param name="Denied">Candidates an active entry covers (the record's policy).</param>
    /// <param name="Unverifiable">Candidates the veto could not evaluate: the subject's memberships unreadable, the
    /// record's referenced organizations unreadable, a fail-closed or absent deny-list answer, or a throw. Fail closed:
    /// the read path removes them (<see cref="Removed"/>) and the write-time check refuses them — but as a FAULT
    /// (<see cref="NoAccessCheckAnswer.Unverifiable"/>), never as an entry.</param>
    private readonly record struct DenyVetoResult(IReadOnlySet<Guid> Denied, IReadOnlySet<Guid> Unverifiable)
    {
        internal static DenyVetoResult None { get; } = new(EmptyDeniedSet, EmptyDeniedSet);

        internal static DenyVetoResult AllUnverifiable(IEnumerable<Guid> ids) => new(EmptyDeniedSet, ids.ToHashSet());

        /// <summary>
        /// Every candidate the READ path removes: a provable denial OR an unverifiable candidate — exactly the set the veto
        /// removed before r4 split them (fail closed; the composition is unchanged).
        /// </summary>
        internal IReadOnlySet<Guid> Removed =>
            Unverifiable.Count == 0 ? Denied
            : Denied.Count == 0 ? Unverifiable
            : Denied.Concat(Unverifiable).ToHashSet();
    }

    /// <summary>
    /// Narrows an org-expansion walk to org-typed descriptors ONLY (task 043).
    /// </summary>
    /// <remarks>
    /// Load-bearing, not tidiness. <c>ResolveByContactAsync</c> binds the <c>ContactId</c>
    /// unconditionally, so a walk that bound organization ids WITHOUT this narrowing would return the
    /// union of contact-derived and org-derived records — and the org term credits every id it
    /// receives at the ORGANIZATION's baseline. A contact's own assignment would then silently inherit
    /// its firm's level. The returned ids are identical either way, so nothing downstream could
    /// detect it.
    /// </remarks>
    private static readonly string[] OrganizationIdentityTypeOnly = { "Organization" };

    /// <summary>
    /// Narrows a systemuser-plane membership walk to REAL OWNERSHIP descriptors only (#2121): the platform columns
    /// <c>ownerid</c> (SystemUser and Team) and <c>owningteam</c> (Team) — the user owns the record or is in its owning
    /// team. <c>owningbusinessunit</c> (BusinessUnit) is deliberately NOT here (#2121 round 1, K6).
    /// </summary>
    /// <remarks>
    /// <para>This narrowing selects exactly those descriptors because of how the access-conferring filter
    /// (<c>MembershipResolverService.FilterToAccessConferringRoles</c>, applied by <c>AccessConferringOnly</c>) works:
    /// it admits the three platform columns by NAME, and admits a registry "Assigned …" column only when it is
    /// declared Contact or Organization typed (any other declared type is rejected as malformed). So under
    /// <c>AccessConferringOnly</c> no registry column can carry one of these identity types, and every descriptor that
    /// does is ownership. Pinned by <c>ResolveByContactAsync_MalformedRegistryEntry_IsIgnoredAndLogged_NeverWidened</c>
    /// (a Team-typed entry is rejected) and <c>ResolveAsync_AccessConferringOnly_MakerAuthoredSystemUserLookup_ConfersNothing</c>
    /// (an unregistered SystemUser lookup confers nothing). If the registry ever
    /// admits a SystemUser- or Team-typed column, this split must be revisited.</para>
    /// <para><b>Why not BusinessUnit (K6).</b> The main walk's <c>owningbusinessunit</c> match (the record's owning business
    /// unit is the user's — <c>MembershipResolverService.BuildFetchXml</c>, the <c>BusinessUnit</c> branch) assumes a
    /// business-unit-depth read role and never checks it, so the model-driven app is not guaranteed to grant it. On a
    /// Secure record that over-granted <see cref="MembershipTermRights"/>. A Secure id reached ONLY that way is therefore
    /// treated as an unconfirmed reach, like a lookup-only one: Dataverse is asked (<see cref="ConfirmSecureLookupOnlyAsync"/>)
    /// and it is kept at exactly Read when Dataverse grants Read. A non-Secure business-unit reach is untouched (the main
    /// walk still matches it).</para>
    /// </remarks>
    private static readonly string[] OwnershipIdentityTypes = { "SystemUser", "Team" };

    /// <summary>
    /// The systemuser plane's membership ids that Secure suppresses (#2121, FR-22): the effectively Secure ids the
    /// main walk reached ONLY through a registry lookup column or business-unit ownership (K6), never through the user's
    /// own or their team's ownership. They lose <see cref="MembershipTermRights"/>; <see cref="ConfirmSecureLookupOnlyAsync"/>
    /// then keeps, at Read only, the ones Dataverse says the user can read (option (b)).
    /// </summary>
    /// <remarks>
    /// <para>The main walk returns one flat id set and does not say which descriptor matched an id (its <c>ByRole</c> map
    /// attributes a row to every role whose column is merely populated, so it cannot answer this). So the ownership half is
    /// read with a second walk through the SAME resolver, narrowed to <see cref="OwnershipIdentityTypes"/>. That walk runs
    /// only when a membership id is effectively Secure (NFR-02); most compositions never make it.</para>
    /// <para>Fails closed. A Secure id that the ownership walk does not return loses its membership, including when that
    /// walk is capped. A walk that throws propagates, and the caller denies wholesale, as for the main walk.</para>
    /// </remarks>
    private async Task<IReadOnlySet<Guid>> SecureLookupOnlyMembershipAsync(
        Guid systemUserId,
        string entityType,
        IReadOnlyCollection<Guid> membershipIds,
        IReadOnlyDictionary<Guid, RootRecordFlags> flags,
        CancellationToken ct)
    {
        // The same predicate as the systemuser deny veto's: an unreadable flag row counts as Secure (fail closed).
        var secure = membershipIds
            .Where(id => flags.TryGetValue(id, out var f) && (f.IsSecure || f.IsUnreadable))
            .ToList();
        if (secure.Count == 0)
        {
            return EmptyDeniedSet;
        }

        var ownership = await WalkMembershipPagesAsync(
            (options, token) => _membership.ResolveAsync(systemUserId, entityType, options, token),
            entityType,
            $"systemuser {systemUserId} (ownership)",
            ct,
            accessConferringOnly: true,
            identityTypes: OwnershipIdentityTypes).ConfigureAwait(false);

        var lookupOnly = secure.Where(id => !ownership.Ids.Contains(id)).ToHashSet();
        if (lookupOnly.Count > 0)
        {
            _logger.LogInformation(
                "[WF-AUTHZ] Systemuser {SystemUserId}: {Count} Secure {EntityType} record(s) reached only through a registry " +
                "lookup column or business-unit ownership keep no membership-term access (FR-22, #2121). Membership from " +
                "the user's own or their team's ownership is kept.",
                systemUserId, lookupOnly.Count, entityType);

            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.LogDebug(
                    "[WF-AUTHZ] Systemuser {SystemUserId}: the Secure {EntityType} record(s) dropped from the membership term " +
                    "(#2121): {RecordIds}.",
                    systemUserId, entityType, string.Join(",", lookupOnly));
            }
        }

        if (ownership.Capped && lookupOnly.Count > 0)
        {
            _logger.LogWarning(
                "[WF-AUTHZ] The ownership walk for systemuser {SystemUserId} on {EntityType} was capped: a Secure record the user " +
                "owns past the ceiling loses its membership-term access (fail closed, #2121).",
                systemUserId, entityType);
        }

        return lookupOnly;
    }

    /// <summary>
    /// The rights a lookup-only Secure id carries when Dataverse confirms the systemuser can Read it (#2121 option (b)):
    /// exactly <see cref="AccessRights.Read"/>, never <see cref="MembershipTermRights"/>.
    /// </summary>
    /// <remarks>
    /// The same rule as task 036's flag-on own term (round 59): "MembershipTermRights must never reach a Dataverse-term
    /// record" — the set confers Read; every write is confirmed against Dataverse at its own route.
    /// </remarks>
    internal const AccessRights DataverseConfirmedTermRights = AccessRights.Read;

    /// <summary>
    /// Most lookup-only Secure ids one composition asks Dataverse about (#2121 option (b), NFR-02). Normally a handful; any
    /// beyond this are dropped with a Warning and never asked (fail closed).
    /// </summary>
    internal const int MaxSecureLookupRightsChecks = 50;

    /// <summary>
    /// The default whole-batch budget for <see cref="ConfirmSecureLookupOnlyAsync"/>: the 15 s every app-only Dataverse
    /// client in this module is given (ExternalAccessModule), so a slow Dataverse cannot hang the request. An id still
    /// unanswered when it runs out is dropped with a Warning.
    /// </summary>
    internal static readonly TimeSpan DefaultSecureLookupRightsBudget = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The budget in force (#2121 round 1, K1): <see cref="DefaultSecureLookupRightsBudget"/> unless a test sets it (the
    /// <c>GrantAccessNotifier.SendTimeout</c> convention), so the budget path is provable without a 15 s test.
    /// </summary>
    internal TimeSpan SecureLookupRightsBudget { get; init; } = DefaultSecureLookupRightsBudget;

    /// <summary>
    /// <see cref="ITenantCache"/> resource for one Dataverse rights answer (#2121 round 1, F1). On-wire key
    /// <c>tenant:{tenantId}:secure-lookup-rights:{systemUserId:D}:{entitySet}:{recordId:D}:v{n}</c>: GUIDs and a set
    /// name only, no PII.
    /// </summary>
    internal const string SecureLookupRightsCacheResource = "secure-lookup-rights";

    /// <summary>Cache schema version per ADR-009. Bump when <see cref="CachedPrincipalRights"/> or the question changes.</summary>
    internal const int SecureLookupRightsCacheVersion = 1;

    /// <summary>
    /// The cache id of one answer: the SYSTEMUSER (the subject, so one user's answer never serves another; ADR-009's
    /// subject-discrimination MUST), the entity set and the record.
    /// </summary>
    internal static string SecureLookupRightsCacheId(Guid systemUserId, string entitySet, Guid recordId)
        => SecureLookupRightsCacheId(systemUserId.ToString("D"), entitySet, recordId.ToString("D"));

    /// <summary>
    /// The composition behind <see cref="SecureLookupRightsCacheId(Guid, string, Guid)"/>, over segments, so the central
    /// eviction patterns (<c>MembershipCacheInvalidator</c>, task 132; #2121 round 2, F4) are built by the same code with
    /// the Redis glob <c>*</c> for the segments they do not fix, and cannot drift from the key a composition wrote.
    /// </summary>
    internal static string SecureLookupRightsCacheId(string systemUserSegment, string entitySetSegment, string recordSegment)
        => $"{systemUserSegment}:{entitySetSegment}:{recordSegment}";

    /// <summary>
    /// The entity set, in the spelling a <see cref="SecureLookupRightsCacheResource"/> key carries, when
    /// <paramref name="entitySetName"/> is one this cache can hold: a secure root's
    /// (<see cref="Sprk.Bff.Api.Services.Access.SecureDesignationRemoval.EntitySetFor"/>, the set
    /// <see cref="ConfirmSecureLookupOnlyAsync"/> asks about). For the central eviction (#2121 round 2, F4), whose callers
    /// pass a set in any casing: a pattern for a set no entry carries would scan the key space for nothing. False otherwise.
    /// </summary>
    internal static bool TryGetSecureLookupRightsSet(string? entitySetName, out string entitySet)
    {
        foreach (var type in Enum.GetValues<ExternalGrantRootType>())
        {
            var set = ExternalGrantRoot.BindFor(type).EntitySet;
            if (string.Equals(set, entitySetName?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                entitySet = set;
                return true;
            }
        }

        entitySet = string.Empty;
        return false;
    }

    /// <summary>
    /// Of the systemuser's lookup-only Secure membership ids (<see cref="SecureLookupOnlyMembershipAsync"/>), the ones
    /// Dataverse says that user can READ: <c>RetrievePrincipalAccess</c> bound to the user and read with the APP token, no
    /// OBO and no <c>MSCRMCallerID</c> header. #2121 option (b), owner-approved 2026-10-20.
    /// </summary>
    /// <remarks>
    /// <para><b>One implementation (CLAUDE.md §11).</b> The call is the No Access enforcer's own
    /// <see cref="NoAccessEnforcementStore.GetPrincipalRightsAsync"/> (task 143), reused, not copied: it throws on any
    /// non-success with the status in <see cref="HttpRequestException.StatusCode"/>, so a 404 and a fault are told apart
    /// here. Not <c>DataverseWebApiService.RetrievePrincipalRightsAsync</c>: that one also impersonates (needs
    /// <c>prvActOnBehalfOfAnotherUser</c>) and maps every 403/404 to "no rights", hiding a fault. It is the same app-only
    /// named-principal question as the ADR-028 A5 mechanism and task 036 option C; 036 consolidates the systemuser plane on
    /// one Dataverse-answer mechanism.</para>
    /// <para><b>Why.</b> This plane does not read Dataverse shares (K1). Without this check, dropping lookup-only Secure ids
    /// also dropped an internal user's legitimate share-held access (the ADR-034 A4 flow: lookup, suggested share,
    /// confirmed share). Dataverse's own answer covers shares, roles, teams and business unit, so a kept id is one the
    /// model-driven app also opens.</para>
    /// <para><b>Fails closed, per id (ADR-003).</b> Kept only on an answer that carries <see cref="AccessRights.Read"/>. No
    /// Read: dropped (a denial, Debug). 404: dropped (the record is gone, Information). Any other fault (a non-2xx, a
    /// timeout, an impersonation or privilege error): dropped with a Warning naming the id, entity type and status. One id's
    /// fault never throws the composition; only the CALLER's cancellation propagates.</para>
    /// <para><b>Bounded (NFR-02).</b> Only lookup-only Secure ids are asked; at most <see cref="MaxSecureLookupRightsChecks"/>
    /// (the rest dropped, never asked), <see cref="CallerRecordAccessProbe.MaxConcurrentRecordLookups"/> at once, inside
    /// <see cref="SecureLookupRightsBudget"/> for the batch.</para>
    /// <para><b>Cached (#2121 round 1, F1).</b> Every <c>/api/v1/external</c> request composes all three root types, each
    /// asking up to the ceiling, on the BFF's one app user. So each answer Dataverse GAVE (the rights it reported, Read or
    /// not) is cached per (systemuser, entity set, record) for the grant cache's TTL
    /// (<see cref="ExternalParticipationService.CacheTtl"/>, 60 s), through <see cref="ITenantCache"/>, as
    /// <see cref="ImpersonatedRootSetSource"/> caches its Dataverse answer. What is cached is Dataverse's data (the reported
    /// rights); the keep-at-Read decision is made again from it on every composition. A 404 or a fault is NEVER cached:
    /// the next composition asks again. A cache fault falls through to a live question (fail open on the cache, never on
    /// the answer), logged once per composition. A share, owner or user-access write the BFF makes evicts the affected
    /// answers through the central task-132 eviction (<c>MembershipCacheInvalidator</c>; #2121 round 2, F4), so the TTL
    /// is only the backstop.</para>
    /// </remarks>
    private async Task<IReadOnlySet<Guid>> ConfirmSecureLookupOnlyAsync(
        Guid systemUserId, string entityType, IReadOnlySet<Guid> lookupOnly, CancellationToken ct)
    {
        if (lookupOnly.Count == 0)
        {
            return EmptyDeniedSet;
        }

        if (_principalRights is null)
        {
            _logger.LogWarning(
                "[WF-AUTHZ] No principal-rights reader is wired: {Count} lookup-only Secure {EntityType} record(s) for systemuser " +
                "{SystemUserId} cannot be confirmed against Dataverse and stay dropped (fail closed, #2121).",
                lookupOnly.Count, entityType, systemUserId);
            return EmptyDeniedSet;
        }

        string entitySet;
        try
        {
            entitySet = Sprk.Bff.Api.Services.Access.SecureDesignationRemoval.EntitySetFor(entityType);
        }
        catch (ArgumentException)
        {
            _logger.LogWarning(
                "[WF-AUTHZ] {EntityType} has no secure-root entity set: {Count} lookup-only Secure record(s) for systemuser " +
                "{SystemUserId} cannot be confirmed against Dataverse and stay dropped (fail closed, #2121).",
                entityType, lookupOnly.Count, systemUserId);
            return EmptyDeniedSet;
        }

        // Deterministic order, so the same ids are asked (and the same ones dropped over the ceiling) on every composition.
        var ordered = lookupOnly.OrderBy(id => id).ToList();
        var asked = ordered.Take(MaxSecureLookupRightsChecks).ToList();
        var overCap = ordered.Count - asked.Count;
        if (overCap > 0)
        {
            _logger.LogWarning(
                "[WF-AUTHZ] Systemuser {SystemUserId} has {Count} lookup-only Secure {EntityType} record(s), over the ceiling of " +
                "{Max}: the {OverCap} past it are dropped without a Dataverse check (fail closed, NFR-02, #2121).",
                systemUserId, ordered.Count, entityType, MaxSecureLookupRightsChecks, overCap);
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(SecureLookupRightsBudget);
        using var gate = new SemaphoreSlim(CallerRecordAccessProbe.MaxConcurrentRecordLookups);
        var cacheFaults = new RightsCacheFaults();

        var answers = await Task.WhenAll(asked.Select(id =>
                AskSecureLookupAsync(systemUserId, entityType, entitySet, id, gate, cacheFaults, budget.Token, ct)))
            .ConfigureAwait(false);

        if (cacheFaults.Count > 0)
        {
            // ONE Warning per composition, not one per id (#2121 round 2, K2): a cache outage would otherwise log up to
            // MaxSecureLookupRightsChecks entries for each root type of every request.
            _logger.LogWarning(cacheFaults.First,
                "[WF-AUTHZ] The rights cache faulted {Count} time(s) for systemuser {SystemUserId} on Secure {EntityType}; " +
                "each affected id was asked of Dataverse live (#2121).",
                cacheFaults.Count, systemUserId, entityType);
        }

        var confirmed = new HashSet<Guid>();
        for (var i = 0; i < asked.Count; i++)
        {
            if (answers[i] == SecureLookupAnswer.Read)
            {
                confirmed.Add(asked[i]);
            }
        }

        _logger.LogInformation(
            "[WF-AUTHZ] Systemuser {SystemUserId}: Dataverse confirmed Read on {Confirmed} of {Asked} lookup-only Secure " +
            "{EntityType} record(s) (denied {Denied}, gone {Gone}, faulted {Faulted}, over the ceiling {OverCap}); a confirmed " +
            "record carries Read only (#2121 option (b)).",
            systemUserId, confirmed.Count, asked.Count, entityType,
            answers.Count(a => a == SecureLookupAnswer.Denied),
            answers.Count(a => a == SecureLookupAnswer.Gone),
            answers.Count(a => a == SecureLookupAnswer.Fault),
            overCap);
        return confirmed;
    }

    /// <summary>One id's question for <see cref="ConfirmSecureLookupOnlyAsync"/>; never throws except for the caller's cancellation.</summary>
    private async Task<SecureLookupAnswer> AskSecureLookupAsync(
        Guid systemUserId, string entityType, string entitySet, Guid id, SemaphoreSlim gate, RightsCacheFaults cacheFaults,
        CancellationToken budget, CancellationToken ct)
    {
        var tenantId = ImpersonatedRootSetSource.CacheTenantFor(_httpContextAccessor?.HttpContext?.User);
        var cacheId = SecureLookupRightsCacheId(systemUserId, entitySet, id);
        try
        {
            if (await TryGetCachedRightsAsync(tenantId, cacheId, cacheFaults, budget).ConfigureAwait(false) is { } cached)
            {
                return ClassifyRights(systemUserId, entityType, id, cached);
            }

            await gate.WaitAsync(budget).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                "[WF-AUTHZ] Dataverse rights check FAULTED for systemuser {SystemUserId} on Secure {EntityType} {RecordId} " +
                "(status: {Status}): dropped (fail closed, #2121).",
                systemUserId, entityType, id, "timeout");
            return SecureLookupAnswer.Fault;
        }

        try
        {
            // Debug: this method logs every outcome itself (a 404 at Information, a fault at Warning), so the store's own
            // Error for the same non-success would be a second, misleading entry (#2121 round 1, F2).
            var rights = await _principalRights!
                .GetPrincipalRightsAsync(systemUserId, entitySet, id, budget, LogLevel.Debug).ConfigureAwait(false);

            // Only an answer Dataverse GAVE is cached (Read or not); a 404 and a fault leave through the catches below.
            await TrySetCachedRightsAsync(tenantId, cacheId, rights, cacheFaults, ct).ConfigureAwait(false);
            return ClassifyRights(systemUserId, entityType, id, rights);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            _logger.LogInformation(
                "[WF-AUTHZ] Secure {EntityType} {RecordId} answered 404 to the rights check for systemuser {SystemUserId}: " +
                "the record is gone; dropped (#2121).",
                entityType, id, systemUserId);
            return SecureLookupAnswer.Gone;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "[WF-AUTHZ] Dataverse rights check FAULTED for systemuser {SystemUserId} on Secure {EntityType} {RecordId} " +
                "(status: {Status}): dropped (fail closed, #2121).",
                systemUserId, entityType, id, FaultStatus(ex));
            return SecureLookupAnswer.Fault;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Read when Dataverse's answer carries Read; otherwise a denial (logged at Debug).</summary>
    private SecureLookupAnswer ClassifyRights(Guid systemUserId, string entityType, Guid id, AccessRights rights)
    {
        if (rights.HasFlag(AccessRights.Read))
        {
            return SecureLookupAnswer.Read;
        }

        _logger.LogDebug(
            "[WF-AUTHZ] Dataverse denies systemuser {SystemUserId} Read on Secure {EntityType} {RecordId} ({Rights}): " +
            "dropped (#2121).",
            systemUserId, entityType, id, rights);
        return SecureLookupAnswer.Denied;
    }

    // ── Rights cache: fail open on the CACHE, never on the ANSWER (ImpersonatedRootSetSource's contract) ─────────────
    // A cache fault degrades to a live Dataverse question and is counted, so the composition logs it ONCE (K2). Only a
    // cancellation of the token passed is rethrown: the caller's propagates, and the budget's is the id's timeout
    // (AskSecureLookupAsync's catches). A cancellation the cache raised itself (an inner timeout, the token NOT cancelled)
    // is a cache fault like any other (#2121 round 2, K2): read as a Dataverse timeout, it would drop the id.

    private async Task<AccessRights?> TryGetCachedRightsAsync(
        string tenantId, string cacheId, RightsCacheFaults faults, CancellationToken ct)
    {
        if (_rightsCache is null)
        {
            return null;
        }

        try
        {
            var cached = await _rightsCache.GetAsync<CachedPrincipalRights>(
                tenantId, SecureLookupRightsCacheResource, cacheId, SecureLookupRightsCacheVersion, ct: ct).ConfigureAwait(false);
            return cached is null ? null : (AccessRights)cached.Rights;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            faults.Record(ex);
            return null;
        }
    }

    private async Task TrySetCachedRightsAsync(
        string tenantId, string cacheId, AccessRights rights, RightsCacheFaults faults, CancellationToken ct)
    {
        if (_rightsCache is null)
        {
            return;
        }

        try
        {
            await _rightsCache.SetAsync(
                tenantId, SecureLookupRightsCacheResource, cacheId, SecureLookupRightsCacheVersion,
                new CachedPrincipalRights((int)rights), ExternalParticipationService.CacheTtl, ct: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            faults.Record(ex);
        }
    }

    /// <summary>
    /// The rights-cache faults of one <see cref="ConfirmSecureLookupOnlyAsync"/> (#2121 round 2, K2): counted across its
    /// concurrent ids and logged once, with the first fault, after they all answer.
    /// </summary>
    private sealed class RightsCacheFaults
    {
        private int _count;
        private Exception? _first;

        public int Count => Volatile.Read(ref _count);

        public Exception? First => Volatile.Read(ref _first);

        public void Record(Exception ex)
        {
            Interlocked.CompareExchange(ref _first, ex, null);
            Interlocked.Increment(ref _count);
        }
    }

    /// <summary>The cached payload: the rights Dataverse reported, as their integer flags (ADR-009: data, not a decision).</summary>
    internal sealed record CachedPrincipalRights(int Rights);

    /// <summary>The status a rights-check fault is logged with: the HTTP status code, "timeout", or the exception type.</summary>
    private static string FaultStatus(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: { } status } => ((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture),
        OperationCanceledException or TimeoutException => "timeout",
        _ => ex.GetType().Name,
    };

    /// <summary>One lookup-only Secure id's Dataverse answer (<see cref="ConfirmSecureLookupOnlyAsync"/>).</summary>
    private enum SecureLookupAnswer
    {
        Read,
        Denied,
        Gone,
        Fault,
    }

    /// <summary>
    /// Reads the subject's organization memberships ONCE per composition, for both the org-expansion term
    /// and the deny-veto subject (task 043; the one read now yields two named sets — task 109).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Hoisted out of <see cref="ResolveDenyVetoAsync"/>, which used to perform this read itself. Two
    /// reads in one composition could disagree — the additive term and the wall would then be computed
    /// from different memberships — and the org-expansion term needs the ids BEFORE the membership walk
    /// anyway, since they are an input to it.
    /// </para>
    /// <para>
    /// <b>Date bounds — decided by the owner (D-2, D-10), implemented by task 109.</b> Task 043 left the
    /// read bounded on <c>statecode</c> alone because one bare-id projection could not be right for both
    /// consumers. It is one READ, not one FILTER: the read now projects both date columns and the
    /// organization's state, and returns the CONFERRING set (date-bounded at both ends, active
    /// organization) beside the WALL-SUBJECT set (<c>statecode</c> only). This method returns the outcome
    /// unchanged; the consumers below each pick their own set.
    /// </para>
    /// <para>
    /// Every fault becomes <see cref="ActiveOrgMemberships.Failed"/>: a query-level fault inside the read
    /// itself (task 109 · ISS-019), and a token/API-url fault here. Only the caller's own cancellation
    /// propagates (rethrown by the participation service's entry) — a timeout is a fault, not a
    /// cancellation.
    /// </para>
    /// </remarks>
    private Task<ActiveOrgMemberships> ReadActiveOrgMembershipsAsync(
        Guid? subjectContactId, CancellationToken ct)
    {
        if (subjectContactId is not { } contactId || contactId == Guid.Empty)
        {
            // The deny list is keyed on contact/organization identities only (FR-23), and organization
            // membership is itself read FROM the contact — so a principal with no contact identity has
            // no relevant subject on EITHER axis. Not a failure.
            return Task.FromResult(ActiveOrgMemberships.None);
        }

        // #2845: once per request — an Unreadable (Failed) answer is never shared; the next composition reads again.
        // r4 014a: the ONE shared read (key, remember rule, fault mapping), also used by RecordContactAccessService.
        return RequestAccessMemo.ReadOrganizationMembershipsAsync(RequestMemo, _participations, _logger, contactId, ct);
    }

    /// <summary>
    /// Resolves the FR-23 deny-list veto set for one composition (task 039). Builds each candidate's
    /// referenced organizations (the org-typed lookups enumerated in
    /// projects/unified-access-control-r2/notes/task-039-org-reference-inventory.md — today
    /// <c>sprk_assignedlawfirm1</c>/<c>2</c> on all three roots), takes the SUBJECT's own active
    /// organization membership as a resolved input, and queries <see cref="INoAccessListReader"/>.
    /// Shared by both principal planes so this resolution logic exists in exactly one place.
    /// </summary>
    /// <param name="entityType">The root entity type being composed.</param>
    /// <param name="candidateIds">
    /// The SAME candidate id list already built for the flag read (task 037) — never rebuilt here, per
    /// the task's own notes.
    /// </param>
    /// <param name="subjectContactId">
    /// The contact identity to check as a DIRECT subject (contact×org / contact×record deny rows) — the
    /// SAME resolved contact used for the contact-grant term, so "who is checked against the wall"
    /// never diverges from "whose grants applied". Null (or <see cref="Guid.Empty"/>) when no contact
    /// identity is available for this principal on this entity type — the deny list is keyed on
    /// contact/organization identities only (spec FR-23), and organization membership is itself read
    /// FROM the contact, so a principal with no contact identity has no deny-list-relevant subject on
    /// EITHER axis. The deny-list reader is never even queried in that case.
    /// </param>
    /// <param name="subjectOrgs">
    /// The subject's organization memberships, already resolved by
    /// <see cref="ReadActiveOrgMembershipsAsync"/> (task 043 hoisted the read out of this method so the
    /// additive org-expansion term and this veto cannot be computed from two different snapshots). This
    /// veto reads <see cref="ActiveOrgMemberships.WallSubjectOrganizationIds"/> — the <c>statecode</c>-only
    /// set — and NEVER the conferring set (owner D-2 part 2, D-10). <see cref="ActiveOrgMemberships.Unreadable"/>
    /// denies every queried candidate, and since task 109 it is set for every fault of the junction read,
    /// query-level ones included.
    /// </param>
    /// <remarks>
    /// <para>
    /// <b>Denial deliberately OVER-matches (spec FR-23 / register B-10).</b> The record-side
    /// organization match uses EVERY organization the record references — it is NOT narrowed to task
    /// 041's access-conferring registry. An organization referenced only via a non-conferring lookup
    /// (e.g. opposing counsel) still denies if it is named as a deny object.
    /// </para>
    /// <para>
    /// <b>Fails closed toward DENIAL for every fault it can observe.</b> These surfaces all resolve to
    /// the SAME read-path outcome — the affected ids removed — and since task 142 r4 each is reported in
    /// <see cref="DenyVetoResult.Unverifiable"/>, never as a provable denial:
    /// </para>
    /// <list type="bullet">
    /// <item>The deny-list reader itself already fails closed (task 038), returning a deny-all-queried
    /// result with <see cref="NoAccessListResult.FailedClosed"/> set rather than throwing. Every queried id is
    /// unverifiable; a reader that returns no answer at all is the same fault.</item>
    /// <item>A record whose OWN referenced-organizations could not be resolved
    /// (<see cref="ReferencedOrganizations.Unreadable"/>) is denied DIRECTLY, independent of whatever
    /// the reader would say — it is never even added to the candidate batch sent to the reader.
    /// Silently treating an unreadable record as "references nothing" would let it slip past a real
    /// deny entry keyed on an organization it actually references but which the read could not
    /// confirm — exactly the "skipped record is an unevaluated wall" case task 039's escalation
    /// trigger names.</item>
    /// <item>A subject whose organizations could not be read
    /// (<see cref="ActiveOrgMemberships.Unreadable"/>) denies every queried candidate, mirroring
    /// <see cref="NoAccessListReader"/>'s own over-large-subject-set precedent: a subject that cannot be
    /// safely evaluated is treated the same as a subject the reader could not evaluate. Since task 109 this
    /// covers a junction QUERY failure (HTTP 500/403, timeout, any non-success status) as well as a
    /// token/API-url fault — the query reports <see cref="ActiveOrgMemberships.Failed"/> instead of an
    /// empty list (ISS-019, #998). Before that, a failed query arrived here as "belongs to no
    /// organization" and silently removed the wall's organization axis for that subject.</item>
    /// <item>Any other unexpected fault in this method is caught below and denies every queried
    /// candidate.</item>
    /// </list>
    /// <para>
    /// <b>The subject's organizations OVER-match too, on purpose</b> (owner D-2 part 2, D-10): the wall
    /// set is every organization with an ACTIVE junction row — a membership ended by date, one not yet
    /// started, and one under an inactive organization all still bind. The conferring set the additive
    /// terms use is narrower; using it here would make the wall match fewer subjects, a fail-OPEN change
    /// to a veto.
    /// </para>
    /// <para>
    /// In every case the veto is never SKIPPED — an observable fault denies; it never causes the
    /// pipeline to proceed as though nothing needed checking (spec NFR-01).
    /// </para>
    /// <para>
    /// <b>A fault is reported as a fault, not absorbed into "denied"</b> (task 142 r4 · owner round 13 item 4). Every
    /// fault above lands in <see cref="DenyVetoResult.Unverifiable"/>, a provable entry in
    /// <see cref="DenyVetoResult.Denied"/>. The read path removes BOTH (<see cref="DenyVetoResult.Removed"/> — the
    /// composition is unchanged); the write-time check answers <see cref="NoAccessCheckAnswer.Unverifiable"/> for the
    /// first and <see cref="NoAccessCheckAnswer.Denied"/> for the second, so its callers can count an outage instead of
    /// mistaking it for the record's policy. A cancellation still propagates (unchanged: a composition that cannot
    /// finish throws rather than answer).
    /// </para>
    /// <para>
    /// <b>The parent's list binds a filed child</b> (#1425; owner rounds 61 item 1 and 82, round 83 item 10): a contact or
    /// organization walled on a secure matter or project is denied every work assignment and project filed below it, at any
    /// depth, whatever the child's own flag reads. <paramref name="ancestry"/> is the ONE filing walk's answer for the
    /// candidates (the composition's own walk, or the write-time check's single-record walk); each secure ancestor joins the
    /// SAME deny-list query once, carrying its own referenced organizations (the share guard asks a parent so), and a match
    /// on any ancestor denies the candidate. An undecidable filing, or an ancestor whose organizations cannot be read, makes
    /// the candidate unverifiable. <c>null</c> ancestry (a matter, or no subject at write time) asks only the candidates, as
    /// before.
    /// </para>
    /// </remarks>
    /// <param name="ancestry">What the candidates are filed under (task 174), or <c>null</c> for a table that files under
    /// nothing.</param>
    /// <param name="referencedOrgsRead">#2845 round 2: the composition's read of the candidates' referenced organizations,
    /// started alongside its flag read (the request memo's per-id read); awaited here exactly where the read was made.
    /// <c>null</c> (the write-time check): read here, live, as before.</param>
    private async Task<DenyVetoResult> ResolveDenyVetoAsync(
        string entityType,
        IReadOnlyCollection<Guid> candidateIds,
        Guid? subjectContactId,
        ActiveOrgMemberships subjectOrgs,
        IReadOnlyDictionary<Guid, Sprk.Bff.Api.Services.Access.SecureParentsAnswer>? ancestry,
        CancellationToken ct,
        Task<IReadOnlyDictionary<Guid, ReferencedOrganizations>>? referencedOrgsRead = null)
    {
        if (referencedOrgsRead is not null)
        {
            // An early return below does not need it; its fault (if any) is still observed, never left unobserved.
            Observe(referencedOrgsRead);
        }

        if (candidateIds.Count == 0)
        {
            return DenyVetoResult.None;
        }

        // No subject on EITHER axis: nothing to check. On the read path this is exactly "no contact" — the org set is
        // read FROM the contact, so it is empty (and readable) whenever the contact is absent. Task 139's write-time
        // entry point is the one caller that can supply an organization subject with no contact (an organization-wide
        // grant, or a contact not created yet), and then the organization axis is checked.
        var hasContactSubject = subjectContactId is { } cid && cid != Guid.Empty;
        if (!hasContactSubject && !subjectOrgs.Unreadable && subjectOrgs.WallSubjectOrganizationIds.Count == 0)
        {
            return DenyVetoResult.None;
        }

        // The subject's own organization memberships could not be read. Every queried candidate is UNVERIFIABLE —
        // removed on the read path (the same outcome this method's catch-all has always produced for this fault, now
        // decided from the hoisted read's outcome rather than by catching the read here — task 043), and a reported
        // fault at write time (task 142 r4).
        if (subjectOrgs.Unreadable)
        {
            _logger.LogError(
                "[WF-AUTHZ] Deny-veto resolution for {EntityType} ({Count} candidates) cannot proceed: " +
                "the subject's active organizations were unreadable. Failing CLOSED — every queried candidate is " +
                "unverifiable and removed; the veto is never skipped (NFR-01).",
                entityType, candidateIds.Count);
            return DenyVetoResult.AllUnverifiable(candidateIds);
        }

        try
        {
            // The WALL set — statecode only, never the conferring set (owner D-2 part 2, D-10).
            var subjectOrgIds = subjectOrgs.WallSubjectOrganizationIds;

            // #1425 (owner rounds 61/82, round 83 item 10): the secure matters and projects each candidate is filed under, at
            // any depth, each carrying its OWN referenced organizations. A candidate whose filing or an ancestor's
            // organizations cannot be read is unverifiable (fail closed). A matter, or no walk, has no ancestry.
            // #2845 round 2: the ancestors' organizations and the candidates' own are independent reads — made concurrently.
            var referencedOrgsTask = referencedOrgsRead
                ?? _participations.GetReferencedOrganizationIdsAsync(entityType, candidateIds, ct);
            Observe(referencedOrgsTask);
            var secureAncestry = await BuildSecureAncestryAsync(
                entityType, candidateIds, ancestry, ct, memoized: referencedOrgsRead is not null).ConfigureAwait(false);
            var referencedOrgs = await referencedOrgsTask.ConfigureAwait(false);

            var unverifiable = new HashSet<Guid>(secureAncestry.Unverifiable);
            var candidateRecords = new List<NoAccessCandidateRecord>(candidateIds.Count);
            foreach (var recordId in candidateIds)
            {
                if (unverifiable.Contains(recordId))
                {
                    continue; // its filing could not be decided: asked nothing, removed (read) or refused as a fault (write)
                }

                if (referencedOrgs.TryGetValue(recordId, out var refs) && refs.Unreadable)
                {
                    // Never sent to the reader: an unreadable record is an unevaluated wall (task 039's escalation).
                    unverifiable.Add(recordId);
                    continue;
                }

                var orgIds = referencedOrgs.TryGetValue(recordId, out var resolved)
                    ? resolved.OrganizationIds
                    : Array.Empty<Guid>();
                candidateRecords.Add(new NoAccessCandidateRecord(entityType, recordId, orgIds));
            }

            var denied = new HashSet<Guid>();
            if (candidateRecords.Count > 0)
            {
                // Each candidate's own list, and — in the same query — the list of every secure ancestor of a candidate still
                // asked, each once (an ancestor that is itself a candidate is already in the batch).
                var askedIds = candidateRecords.Select(c => c.RecordId).ToHashSet();
                var ancestorIds = askedIds
                    .Where(secureAncestry.AncestorsOf.ContainsKey)
                    .SelectMany(id => secureAncestry.AncestorsOf[id])
                    .ToHashSet();
                var query = candidateRecords
                    .Concat(secureAncestry.Ancestors.Where(a => ancestorIds.Contains(a.RecordId) && !askedIds.Contains(a.RecordId)))
                    .ToList();

                var result = await _noAccessList
                    .GetDeniedRecordsAsync(subjectContactId, subjectOrgIds, query, ct)
                    .ConfigureAwait(false);

                if (result is null || result.FailedClosed)
                {
                    // The reader could not complete its read (or could not safely evaluate this subject — its own
                    // precedent): its "denials" are precautionary, not provable. Every queried candidate is unverifiable.
                    // A null answer used to reach the catch-all below as a NullReferenceException; it is the same fault.
                    if (result is null)
                    {
                        _logger.LogError(
                            "[WF-AUTHZ] Deny-veto resolution for {EntityType}: the deny-list reader returned no answer for " +
                            "{Count} candidate(s). Failing CLOSED — they are unverifiable and removed (NFR-01).",
                            entityType, candidateRecords.Count);
                    }

                    unverifiable.UnionWith(askedIds);
                }
                else
                {
                    // A candidate is denied by its own list or by any secure ancestor's (never an ancestor's id itself).
                    denied.UnionWith(askedIds.Where(id =>
                        result.DeniedRecordIds.Contains(id)
                        || (secureAncestry.AncestorsOf.TryGetValue(id, out var above) && above.Any(result.DeniedRecordIds.Contains))));
                }
            }

            return new DenyVetoResult(denied, unverifiable);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "[WF-AUTHZ] Deny-veto resolution FAILED for {EntityType} ({Count} candidates). Failing " +
                "CLOSED — every queried candidate is unverifiable and removed; the veto is never skipped (NFR-01).",
                entityType, candidateIds.Count);
            return DenyVetoResult.AllUnverifiable(candidateIds);
        }
    }

    /// <summary>
    /// The systemuser plane's deny-list outcome (task 143): records removed WHOLE, and records on which only the
    /// contact-sourced contribution is removed (owner N3).
    /// </summary>
    private readonly record struct SystemUserDenyVeto(IReadOnlySet<Guid> RemoveWhole, IReadOnlySet<Guid> ContactSourcedOnly)
    {
        internal static SystemUserDenyVeto None { get; } = new(EmptyDeniedSet, EmptyDeniedSet);

        internal static SystemUserDenyVeto All(IEnumerable<Guid> ids) => new(ids.ToHashSet(), EmptyDeniedSet);
    }

    /// <summary>
    /// The FR-23 deny veto for a SYSTEMUSER composition (task 143 · owner Q4, N2, N3): three subjects — the
    /// systemuser itself (<c>sprk_subjectsystemuser</c>), the contacts that represent it, and those contacts'
    /// organizations — split by whether the record is secure.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item><b>Secure record</b> (or flags unreadable — an unreadable flag set counts as secure here whatever its other
    /// bits say): ANY matching entry removes the record WHOLE, membership term included. Q4: the wall binds internal users
    /// on secure records. Where Dataverse still admits the user through a team, a role or the business unit, this hides the
    /// record on Teams/SPA while MDA admits it — the owner's N2 answer, recorded as a §6.5 path-A exception.
    /// <para>The subjects for a secure record are the WRITE-TIME guard's own answer
    /// (<see cref="SecureShareNoAccessGuard"/>'s static <c>ResolveSubjectsAsync</c>, task 143 r1): the systemuser, its
    /// <c>sprk_primarycontact</c> link and every contact bound to its oid — each read STATUS-FIRST from
    /// <see cref="IContactIdentityStore"/> — and their wall organizations, plus the principal's derived contact. A
    /// faulted link, binding or membership read removes every secure candidate (ADR-003: "link unreadable → removed").
    /// Before r1 this took the contact from <c>principal.ContactId</c> alone, which <c>IIdentityNormalizationService</c>
    /// derives under a "never an exception" contract — a transient link-read fault read as "no contact", and a
    /// contact- or organization-subject wall on a secure record was never consulted (a fail-OPEN).</para></item>
    /// <item><b>Non-secure record</b>: a systemuser-subject entry removes NOTHING (Q4 scope). A derived-contact or
    /// organization entry removes only the contact-sourced contribution — the derived contact's grants — and the
    /// systemuser keeps its own term (owner N3: plane parity with MDA). The subjects are the derived contact and its
    /// organizations only: that contact is the one whose grants were composed, and a contact the normalizer could not
    /// derive contributed no grant to remove — so the normalizer's fault-swallowing cannot open anything here.</item>
    /// <item><b>Any fault removes the candidate whole</b> (ADR-003, criterion 11): an unreadable organization
    /// membership (every candidate), an unreadable link (every secure candidate), an unreadable record, a fail-closed
    /// reader answer, a denial with no provable subject kind, or a throw. Never "not walled".</item>
    /// </list>
    /// <para><b>The parent permissions control</b> (GitHub #1410; round 61 item 1, owner round 82): a work assignment or
    /// project filed under a secure matter or project, at any depth, is governed by that parent's No Access list WHATEVER
    /// its own <c>sprk_issecure</c> reads — secure, not yet secure (inheritance pending), or left unsecured because
    /// inheritance ended Refused or Failed. Every candidate of those two tables is walked through the ONE parent walk
    /// (<see cref="SecureRootInheritance.ReadSecureParentsOfManyAsync"/>, the write-time guard's and the enforcer's); each
    /// secure ancestor is asked, with the FULL subject set above and its own referenced organizations, in the secure
    /// deny-list query, and a match on any ancestor removes the candidate WHOLE. A non-secure candidate's OWN list is
    /// still decided as below (Q4 / N3 unchanged): only the parent's list removes it whole. Fails closed: a filing that
    /// cannot be read (record, pair type, parent flag, an EMPTY parent flag, a chain past
    /// <see cref="SecureRootInheritance.MaxFilingDepth"/>), an ancestor whose organizations cannot be read, unreadable
    /// subjects, or a faulted secure query removes every candidate it concerns, secure or not.</para>
    /// <para>Cost (NFR-02). A MATTER (or non-root) composition makes exactly the reads it made before #1410. A
    /// work-assignment or project composition always runs the parent walk: per level of filing, one row read per
    /// <see cref="SecureRootInheritance.IdsPerQuery"/> (200) rows and one parent-flag read per 200 parents per table, plus
    /// a pair-type read per distinct type (cached); then one referenced-organization read per 50 ancestors per table
    /// (<see cref="ExternalParticipationService.GetReferencedOrganizationIdsAsync"/> chunks at 50). When no candidate is
    /// secure, none has a secure ancestor and there is no contact axis, it stops there (no link read, no deny-list query).
    /// Otherwise: the link reads (one systemuser read, plus one oid read when the user has an oid) when any candidate is
    /// secure or has a secure ancestor; the secure deny-list query over the secure candidates AND the distinct ancestors —
    /// the reader runs ⌈(candidates + ancestors) / 50⌉ record-id chunks per subject chunk (plus the organization-object
    /// chunks); and, with a contact axis and non-secure candidates, the non-secure query. Never a read per candidate.</para>
    /// <para><b>#3154 review round 1: the A9-linked WorkforceHome contact</b> (<paramref name="linkedHomeContactId"/>, with
    /// its organizations <paramref name="linkedHomeOrgs"/>) is a subject beside the derived contact — the ruling treats the
    /// contact and the user as one person. On a secure record (or below a secure parent) a wall naming it or one of its
    /// organizations removes the record whole, as one naming the user does; on a non-secure record it removes the
    /// contact-sourced contribution (the linked term, and the derived contact's grants with it), never the systemuser's own
    /// term. Its organizations unreadable: every candidate removed, as for the derived contact's.</para>
    /// </remarks>
    private async Task<SystemUserDenyVeto> ResolveSystemUserDenyVetoAsync(
        string entityType,
        IReadOnlyCollection<Guid> candidateIds,
        Guid systemUserId,
        Guid? linkedContactId,
        ActiveOrgMemberships linkedContactOrgs,
        IReadOnlyDictionary<Guid, RootRecordFlags> flags,
        IReadOnlyDictionary<Guid, Sprk.Bff.Api.Services.Access.SecureParentsAnswer>? ancestryAnswers,
        CancellationToken ct,
        Task<IReadOnlyDictionary<Guid, ReferencedOrganizations>>? referencedOrgsRead = null,
        Guid? linkedHomeContactId = null,
        ActiveOrgMemberships? linkedHomeOrgs = null,
        bool linkedHomeUnreadable = false)
    {
        if (referencedOrgsRead is not null)
        {
            // #2845 round 2: prefetched by the composition; an early return below does not need it (its fault is observed).
            Observe(referencedOrgsRead);
        }

        if (candidateIds.Count == 0)
        {
            return SystemUserDenyVeto.None;
        }

        bool IsSecure(Guid id) => flags.TryGetValue(id, out var f) && (f.IsSecure || f.IsUnreadable);

        var anySecure = candidateIds.Any(IsSecure);
        var hasContact = linkedContactId is { } cid && cid != Guid.Empty;
        // #3154 review round 1: the linked WorkforceHome contact, when it is not the derived contact (already a subject).
        var linkedHome = linkedHomeContactId is { } home && home != Guid.Empty && home != linkedContactId ? home : (Guid?)null;
        var linkedHomeMemberships = linkedHome is null ? ActiveOrgMemberships.None : linkedHomeOrgs ?? ActiveOrgMemberships.None;
        var hasContactAxis = hasContact || linkedContactOrgs.WallSubjectOrganizationIds.Count > 0
                             || linkedHome is not null || linkedHomeMemberships.WallSubjectOrganizationIds.Count > 0;

        if (!anySecure && !hasContactAxis && !linkedContactOrgs.Unreadable && !linkedHomeMemberships.Unreadable
            && !SecureRootInheritance.Inherits(entityType))
        {
            // Nothing could match: the systemuser subject binds only secure records, there is no contact axis, and the
            // table files under nothing (a matter), so no secure parent's list can reach it (#1410).
            return SystemUserDenyVeto.None;
        }

        if (linkedContactOrgs.Unreadable || linkedHomeMemberships.Unreadable)
        {
            _logger.LogError(
                "[WF-AUTHZ] Systemuser deny veto for {SystemUserId} on {EntityType} ({Count} candidates) cannot proceed: " +
                "the {Which} contact's organizations were unreadable. Failing CLOSED — every candidate removed (NFR-01).",
                systemUserId, entityType, candidateIds.Count,
                linkedContactOrgs.Unreadable ? "derived" : "linked WorkforceHome");
            return SystemUserDenyVeto.All(candidateIds);
        }

        try
        {
            // #1410 / owner round 82 ("the parent permissions control"): EVERY work assignment and project is walked, secure
            // or not — a record filed under a secure parent is governed by that parent's list whatever its own flag reads.
            // One batched walk; a matter composition reads nothing here.
            var ancestry = await BuildSecureAncestryAsync(
                entityType, candidateIds, ancestryAnswers, ct, memoized: true).ConfigureAwait(false);
            if (!anySecure && !hasContactAxis && ancestry.AncestorsOf.Count == 0 && ancestry.Unverifiable.Count == 0)
            {
                // Nothing could match: no secure candidate, no secure parent above any candidate, no contact axis.
                return SystemUserDenyVeto.None;
            }

            var referencedOrgs = await (referencedOrgsRead
                    ?? ReadReferencedOrganizationsAsync(entityType, candidateIds, ct))
                .ConfigureAwait(false);

            var removeWhole = new HashSet<Guid>(ancestry.Unverifiable);
            var contactSourced = new HashSet<Guid>();
            var secureBatch = new List<NoAccessCandidateRecord>();
            var openBatch = new List<NoAccessCandidateRecord>();
            foreach (var recordId in candidateIds)
            {
                if (removeWhole.Contains(recordId))
                {
                    continue; // its filing could not be decided: removed whole, asked nothing
                }

                if (referencedOrgs.TryGetValue(recordId, out var refs) && refs.Unreadable)
                {
                    removeWhole.Add(recordId);
                    continue;
                }

                var orgIds = referencedOrgs.TryGetValue(recordId, out var resolved)
                    ? resolved.OrganizationIds
                    : Array.Empty<Guid>();
                (IsSecure(recordId) ? secureBatch : openBatch).Add(new NoAccessCandidateRecord(entityType, recordId, orgIds));
            }

            // Every candidate still asked that sits below a secure matter or project (#1410), secure or not.
            var walled = secureBatch.Concat(openBatch)
                .Where(c => ancestry.AncestorsOf.ContainsKey(c.RecordId))
                .Select(c => c.RecordId)
                .ToHashSet();

            // #2845 round 2: the non-secure query (below) does not depend on the secure one: it is started first and
            // awaited after, so the two run concurrently. Same subjects, same candidates, same decision as before.
            var openSubjects = new NoAccessSubjects(
                (hasContact ? new[] { linkedContactId!.Value } : Array.Empty<Guid>())
                    .Concat(linkedHome is { } openHome ? new[] { openHome } : Array.Empty<Guid>())
                    .ToArray(),
                linkedContactOrgs.WallSubjectOrganizationIds
                    .Concat(linkedHomeMemberships.WallSubjectOrganizationIds)
                    .Distinct()
                    .ToArray(),
                SystemUserId: null);
            var openQuery = openBatch.Count > 0 && hasContactAxis
                ? _noAccessList.GetDeniedRecordsAsync(openSubjects, openBatch, ct)
                : null;
            if (openQuery is not null)
            {
                Observe(openQuery);
            }

            // ── Secure candidates, and every candidate with a secure ancestor: the write-time guard's subjects, read
            //    status-first (task 143 r1) ──
            if (secureBatch.Count > 0 || walled.Count > 0)
            {
                // #2845 round 2: once per request for the same principal inputs (a readable answer only).
                var subjects = await ResolveSecureVetoSubjectsAsync(
                        systemUserId,
                        hasContact ? linkedContactId : null,
                        hasContact ? linkedContactOrgs : null,
                        ct,
                        linkedHome,
                        linkedHomeMemberships,
                        linkedHomeUnreadable)
                    .ConfigureAwait(false);

                // Who the secure query decides: the secure candidates (their own list and their ancestors') and the
                // non-secure ones below a secure parent (their ancestors' list only — their own is the N3 query below).
                var decided = secureBatch.Select(c => c.RecordId).Concat(walled).ToHashSet();
                if (!subjects.Readable)
                {
                    _logger.LogError(
                        "[WF-AUTHZ] Systemuser deny veto for {SystemUserId} on {EntityType}: the {Fault} needed to know which " +
                        "contacts represent this user could not be read. Failing CLOSED — every secure candidate and every " +
                        "candidate below a secure parent removed ({Count}); never 'no contact'.",
                        systemUserId, entityType, subjects.Fault, decided.Count);
                    removeWhole.UnionWith(decided);
                }
                else
                {
                    // GitHub #1410 (round 61 item 1, round 82): a record's list includes the list of every secure matter or
                    // project it is filed under, at any depth — each ancestor asked once, in the same query.
                    var secureIds = secureBatch.Select(c => c.RecordId).ToHashSet();
                    var ancestorIds = walled.SelectMany(id => ancestry.AncestorsOf[id]).ToHashSet();
                    var query = secureBatch
                        .Concat(ancestry.Ancestors.Where(a => ancestorIds.Contains(a.RecordId) && !secureIds.Contains(a.RecordId)))
                        .ToList();

                    var secureResult = await _noAccessList.GetDeniedRecordsAsync(subjects.Subjects, query, ct).ConfigureAwait(false);
                    if (secureResult is null || secureResult.FailedClosed)
                    {
                        // A null answer is not a "nothing denied" answer; the reader never returns one. Treated as a fault.
                        removeWhole.UnionWith(decided);
                    }
                    else
                    {
                        removeWhole.UnionWith(decided.Where(id =>
                            (secureIds.Contains(id) && secureResult.DeniedRecordIds.Contains(id))
                            || (ancestry.AncestorsOf.TryGetValue(id, out var above) && above.Any(secureResult.DeniedRecordIds.Contains))));
                    }
                }
            }

            // ── Non-secure candidates: the derived contact's grant contribution only (owner N3) ──
            if (openQuery is not null)
            {
                var openResult = await openQuery.ConfigureAwait(false);
                if (openResult is null || openResult.FailedClosed)
                {
                    removeWhole.UnionWith(openBatch.Select(c => c.RecordId));
                }
                else
                {
                    foreach (var recordId in openResult.DeniedRecordIds)
                    {
                        var kinds = openResult.DenyingSubjectKinds.TryGetValue(recordId, out var k)
                            ? k
                            : NoAccessSubjectKinds.None;
                        if ((kinds & (NoAccessSubjectKinds.Contact | NoAccessSubjectKinds.Organization)) != 0)
                        {
                            contactSourced.Add(recordId);
                        }
                        else
                        {
                            // Denied with no provable contact or organization subject — treat as the strictest case.
                            removeWhole.Add(recordId);
                        }
                    }
                }
            }

            contactSourced.ExceptWith(removeWhole);
            return new SystemUserDenyVeto(removeWhole, contactSourced);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "[WF-AUTHZ] Systemuser deny veto FAILED for {SystemUserId} on {EntityType} ({Count} candidates). " +
                "Failing CLOSED — every candidate removed; the veto is never skipped (NFR-01).",
                systemUserId, entityType, candidateIds.Count);
            return SystemUserDenyVeto.All(candidateIds);
        }
    }

    /// <summary>
    /// GitHub #1410: what the candidates are filed under, for the systemuser-plane veto — the secure matters and
    /// projects above each one at any depth (round 61 item 1), each as a deny-list candidate carrying its OWN referenced
    /// organizations (the write-time guard asks a secure parent's list exactly so), and which candidates could not be
    /// decided.
    /// </summary>
    /// <param name="Unverifiable">Candidates whose filing, or an ancestor's referenced organizations, could not be read:
    /// removed whole (fail closed, as a candidate whose own organizations are unreadable is).</param>
    /// <param name="Ancestors">One deny-list candidate per distinct secure ancestor.</param>
    /// <param name="AncestorsOf">Candidate id → the ids of its secure ancestors (only candidates that have any).</param>
    private readonly record struct SecureAncestry(
        IReadOnlySet<Guid> Unverifiable,
        IReadOnlyList<NoAccessCandidateRecord> Ancestors,
        IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> AncestorsOf)
    {
        internal static SecureAncestry None { get; } =
            new(EmptyDeniedSet, Array.Empty<NoAccessCandidateRecord>(), new Dictionary<Guid, IReadOnlyList<Guid>>());
    }

    /// <summary>
    /// GitHub #1410: the secure ancestry of <paramref name="candidateIds"/> — EVERY candidate, secure or not (owner round
    /// 82: the parent permissions control) — from the ONE parent walk's answers (<paramref name="answers"/>: the
    /// composition's batched <see cref="SecureRootInheritance.ReadSecureParentsOfManyAsync"/>, read once and shared with the
    /// effective flags since task 174, or the write-time check's single-record walk), bounded by
    /// <see cref="SecureRootInheritance.MaxFilingDepth"/>. Here only each secure ancestor's referenced organizations are read
    /// (one batched read per table). A table that files under nothing (a matter, or any non-root table) has no ancestry.
    /// Never decides on part of a filing: an unreadable record, filing or parent flag, an EMPTY parent flag, or a chain past
    /// the bound makes the candidate unverifiable; a read that throws reaches the veto's own catch.
    /// </summary>
    private async Task<SecureAncestry> BuildSecureAncestryAsync(
        string entityType, IReadOnlyCollection<Guid> candidateIds,
        IReadOnlyDictionary<Guid, Sprk.Bff.Api.Services.Access.SecureParentsAnswer>? answers, CancellationToken ct,
        bool memoized = false)
    {
        if (candidateIds.Count == 0 || answers is null || !SecureRootInheritance.Inherits(entityType))
        {
            return SecureAncestry.None;
        }

        var unverifiable = new HashSet<Guid>();
        var ancestorsOf = new Dictionary<Guid, IReadOnlyList<Guid>>();
        var ancestorTables = new Dictionary<Guid, string>();
        foreach (var candidateId in candidateIds.Distinct())
        {
            // Task 174: the walk answers every id it was asked about; an id it was not asked about is undecided (fail closed).
            var answer = answers.TryGetValue(candidateId, out var known)
                ? known
                : new Sprk.Bff.Api.Services.Access.SecureParentsAnswer(
                    Array.Empty<Sprk.Bff.Api.Services.Access.SecureFilingParent>(), "its filing was not read");
            if (!answer.IsKnown)
            {
                _logger.LogError(
                    "[WF-AUTHZ] Deny veto on {EntityType} {RecordId}: what it is filed under could not be read ({Reason}), so " +
                    "the No Access lists of the secure records above it are unknown. Failing CLOSED — removed.",
                    entityType, candidateId, answer.Unverifiable);
                unverifiable.Add(candidateId);
                continue;
            }

            if (answer.SecureParents.Count == 0)
            {
                continue;
            }

            ancestorsOf[candidateId] = answer.SecureParents.Select(p => p.Id).Distinct().ToList();
            foreach (var parent in answer.SecureParents)
            {
                ancestorTables.TryAdd(parent.Id, parent.Table);
            }
        }

        // Each ancestor's own referenced organizations: one batched read per table (matters, projects). #2845 round 2: the
        // tables are read concurrently, and — in a composition — per id once per request (an ancestor matter is often the
        // matter composition's own candidate); results are folded in table order, as before.
        var ancestors = new List<NoAccessCandidateRecord>();
        var unreadable = new HashSet<Guid>();
        var tableReads = ancestorTables.GroupBy(a => a.Value, StringComparer.OrdinalIgnoreCase)
            .Select(table =>
            {
                var ids = table.Select(a => a.Key).ToList();
                return (Table: table.Key, Ids: ids, Read: memoized
                    ? ReadReferencedOrganizationsAsync(table.Key, ids, ct)
                    : _participations.GetReferencedOrganizationIdsAsync(table.Key, ids, ct));
            })
            .ToList();
        foreach (var (_, _, read) in tableReads)
        {
            Observe(read);
        }

        foreach (var (tableName, ids, read) in tableReads)
        {
            var referenced = await read.ConfigureAwait(false);
            foreach (var id in ids)
            {
                if (referenced.TryGetValue(id, out var refs) && refs.Unreadable)
                {
                    unreadable.Add(id);
                    continue;
                }

                ancestors.Add(new NoAccessCandidateRecord(tableName, id,
                    referenced.TryGetValue(id, out var resolved) ? resolved.OrganizationIds : Array.Empty<Guid>()));
            }
        }

        foreach (var (candidateId, above) in ancestorsOf)
        {
            if (above.Any(unreadable.Contains))
            {
                _logger.LogError(
                    "[WF-AUTHZ] Deny veto on {EntityType} {RecordId}: the organizations a secure record above it references " +
                    "could not be read. Failing CLOSED — removed.", entityType, candidateId);
                unverifiable.Add(candidateId);
            }
        }

        return new SecureAncestry(unverifiable, ancestors, ancestorsOf);
    }

    /// <summary>
    /// Rows requested per membership round trip (unified-access-control-r2 task 015 / FR-14).
    /// <para>
    /// DELIBERATELY DECOUPLED from <see cref="MembershipResolveOptions.MaxLimit"/>, the
    /// completeness ceiling. Collapsing the two (page size == ceiling) would make the
    /// continuation loop unreachable in practice and turn any test of it into a tautology —
    /// the page would always "fill" exactly at the ceiling, so a cap check and a page-full
    /// check would be indistinguishable. Keeping page size (500) strictly below the ceiling
    /// (5,000) means a caller with 501..5,000 memberships genuinely pages, which is the case
    /// A-10 silently truncated.
    /// </para>
    /// <para>
    /// Round-trip cost: callers at or below one page (the overwhelming majority) still cost
    /// exactly ONE round trip, unchanged from the pre-fix behaviour. Extra round trips are
    /// incurred only by callers whose access was previously being silently discarded.
    /// </para>
    /// </summary>
    internal const int MembershipPageSize = MembershipResolveOptions.DefaultLimit;

    /// <summary>
    /// Hard ceiling on continuation round trips, independent of how many ids come back.
    /// A resolver that kept reporting "more" while returning nothing new (or the same page)
    /// would otherwise spin; the id-count ceiling alone cannot bound that, because a
    /// no-progress loop never grows the id count. +2 covers the partial first page and the
    /// zero-row confirmation page that <c>BuildNextContinuationToken</c>'s belt can produce.
    /// </summary>
    private const int MaxMembershipPages = (MembershipResolveOptions.MaxLimit / MembershipPageSize) + 2;

    private readonly IMembershipResolverService _membership;
    private readonly ExternalParticipationService _participations;
    private readonly ISubjectStandingGrantReader _standingGrant;
    private readonly INoAccessListReader _noAccessList;
    private readonly IContactIdentityStore _identityStore;
    private readonly ISystemUserIdentityResolver _systemUsers;
    private readonly IGenericEntityService _dataverse;
    private readonly ILogger<AccessibleRecordSetService> _logger;
    private readonly NoAccessEnforcementStore? _principalRights;
    private readonly ITenantCache? _rightsCache;
    private readonly IHttpContextAccessor? _httpContextAccessor;
    private readonly IImpersonatedRootSetSource? _impersonatedRootSets;
    private readonly IOptions<ExternalAccessOptions>? _externalAccessOptions;

    /// <param name="membership">ADR-034 membership.</param>
    /// <param name="participations">Grants, flags, organization reads.</param>
    /// <param name="standingGrant">The standing-grant reader.</param>
    /// <param name="noAccessList">The deny-list reader.</param>
    /// <param name="identityStore">The status-bearing systemuser↔contact link reads (task 143 r1): the systemuser-plane
    /// veto resolves the subjects of a SECURE candidate, and of any candidate below a secure parent (#1410), through them, so
    /// a faulted link read removes the record instead of reading as "no contact".</param>
    /// <param name="systemUsers">The authoritative <c>sprk_isexternal</c> read (task 114 verifier K1): a systemuser flagged
    /// external keeps no membership-term access to a Restricted record on this plane.</param>
    /// <param name="dataverse">GitHub #1410: the app-only reads of what EVERY work assignment or project candidate is filed
    /// under, secure or not (owner round 82), for the systemuser-plane veto — through <see cref="SecureRootInheritance.ReadSecureParentsOfManyAsync"/>, the ONE
    /// parent walk the write-time guard and the enforcer use (registered unconditionally, GraphModule).</param>
    /// <param name="logger">Logger.</param>
    /// <param name="principalRights">#2121 option (b): Dataverse's app-only answer about the systemuser, asked only for its
    /// lookup-only Secure membership ids (<see cref="ConfirmSecureLookupOnlyAsync"/>), through the No Access store's
    /// named-principal read. The store is registered unconditionally (ExternalAccessModule's typed HttpClient), so DI always
    /// supplies it. Optional so the existing direct constructions keep compiling; WITHOUT it nothing is confirmed and every
    /// lookup-only Secure id stays dropped (fail closed, logged as a Warning). Asked only while FR-20 is OFF: with
    /// <c>ExternalAccess:ImpersonatedRootSets:Enabled</c> on, Dataverse's own answer is the whole systemuser term and this
    /// is never consulted (task 036).</param>
    /// <param name="rightsCache">#2121 round 1 (F1): caches each answer <paramref name="principalRights"/> gave, per
    /// (systemuser, entity set, record), for the grant cache's TTL. Registered unconditionally (CacheModule). Optional for the
    /// same reason; without it every composition asks Dataverse again.</param>
    /// <param name="httpContextAccessor">The caller's tenant claim for the cache key's namespace
    /// (<see cref="ImpersonatedRootSetSource.CacheTenantFor"/>); the key's isolator is the systemuser id.</param>
    /// <param name="impersonatedRootSets">FR-20 (task 036): Dataverse's own answer for a systemuser's root ids, read as the
    /// caller. Consulted only while <c>ExternalAccess:ImpersonatedRootSets:Enabled</c> is on; both it and the options are
    /// registered unconditionally (ExternalAccessModule), so DI always supplies them. Optional only so the existing
    /// constructions keep compiling: a composition with the flag on and no source fails closed.</param>
    /// <param name="externalAccessOptions">The <c>ExternalAccess</c> options carrying the FR-20 flag. Absent reads as off.</param>
    public AccessibleRecordSetService(
        IMembershipResolverService membership,
        ExternalParticipationService participations,
        ISubjectStandingGrantReader standingGrant,
        INoAccessListReader noAccessList,
        IContactIdentityStore identityStore,
        ISystemUserIdentityResolver systemUsers,
        IGenericEntityService dataverse,
        ILogger<AccessibleRecordSetService> logger,
        NoAccessEnforcementStore? principalRights = null,
        ITenantCache? rightsCache = null,
        IHttpContextAccessor? httpContextAccessor = null,
        IImpersonatedRootSetSource? impersonatedRootSets = null,
        IOptions<ExternalAccessOptions>? externalAccessOptions = null)
    {
        ArgumentNullException.ThrowIfNull(membership);
        ArgumentNullException.ThrowIfNull(participations);
        ArgumentNullException.ThrowIfNull(standingGrant);
        ArgumentNullException.ThrowIfNull(noAccessList);
        ArgumentNullException.ThrowIfNull(identityStore);
        ArgumentNullException.ThrowIfNull(systemUsers);
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(logger);
        _membership = membership;
        _participations = participations;
        _standingGrant = standingGrant;
        _noAccessList = noAccessList;
        _identityStore = identityStore;
        _systemUsers = systemUsers;
        _dataverse = dataverse;
        _logger = logger;
        _principalRights = principalRights;
        _rightsCache = rightsCache;
        _httpContextAccessor = httpContextAccessor;
        _impersonatedRootSets = impersonatedRootSets;
        _externalAccessOptions = externalAccessOptions;
    }

    /// <inheritdoc />
    public async Task<AccessibleRecordSet> ComposeAsync(
        WorkforcePrincipal principal, string entityType, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (string.IsNullOrWhiteSpace(entityType))
        {
            throw new ArgumentException("entityType must not be null/empty/whitespace.", nameof(entityType));
        }

        PrepareRequestMemo(); // #2851: before the composition's concurrent reads
        return principal.Kind switch
        {
            WorkforcePrincipalKind.SystemUser => await ComposeForSystemUserAsync(principal, entityType, ct)
                .ConfigureAwait(false),
            WorkforcePrincipalKind.ContactOnly => await ComposeForContactAsync(principal, entityType, ct)
                .ConfigureAwait(false),
            _ => throw new ArgumentOutOfRangeException(
                nameof(principal), principal.Kind, "Unknown workforce principal kind."),
        };
    }

    /// <inheritdoc />
    public Task<AccessibleRecordSet> ComposeForCiamContactAsync(
        Guid contactId, string entityType, CancellationToken ct)
    {
        if (contactId == Guid.Empty)
        {
            // An unresolved caller is denied by the strategy before it gets here; an empty id reaching this
            // point is a caller bug, and composing for it would read as "a contact with no grants".
            throw new ArgumentException("contactId must be a resolved contact id.", nameof(contactId));
        }

        if (string.IsNullOrWhiteSpace(entityType))
        {
            throw new ArgumentException("entityType must not be null/empty/whitespace.", nameof(entityType));
        }

        PrepareRequestMemo(); // #2851: before the composition's concurrent reads
        return ComposeContactPlaneAsync(contactId, entityType, includeDerivedMemberTerms: false, ct);
    }

    /// <inheritdoc />
    public async Task<bool> IsRecordAccessibleAsync(
        WorkforcePrincipal principal, string entityType, Guid recordId, CancellationToken ct)
    {
        if (recordId == Guid.Empty)
        {
            // No record to evaluate — cannot prove access; deny (fail-closed).
            return false;
        }

        var set = await ComposeAsync(principal, entityType, ct).ConfigureAwait(false);
        return set.Contains(recordId);
    }

    /// <inheritdoc />
    public async Task<bool> IsOperationPermittedAsync(
        WorkforcePrincipal principal,
        string entityType,
        Guid recordId,
        AccessRights requiredRights,
        CancellationToken ct)
    {
        if (recordId == Guid.Empty)
        {
            // No record to evaluate — cannot prove the rights; deny (fail-closed).
            return false;
        }

        // ⚠️ `AccessRights.None` is NOT "no requirement" — it is a caller bug, and it must not pass.
        //
        // AccessRights is a [Flags] enum, so `anything.HasFlag(None)` is ALWAYS true (zero is a subset
        // of every set). Without this guard, a call site that computed its requirement dynamically and
        // arrived at None — an unmapped operation, a defaulted field, a mis-parsed config value —
        // would be granted permission on ANY record, including one the caller cannot see at all. That
        // is a fail-OPEN reachable purely by a caller mistake, on the one method whose entire job is to
        // deny. Asking "may I do nothing?" gets No.
        if (requiredRights == AccessRights.None)
        {
            _logger.LogError(
                "[WF-AUTHZ] IsOperationPermittedAsync called with requiredRights=None for {EntityType} " +
                "record {RecordId}; denying. This is a CALLER BUG — an operation must name the rights " +
                "it needs. (HasFlag(None) is always true, so permitting here would grant every record.)",
                entityType, recordId);
            return false;
        }

        var set = await ComposeAsync(principal, entityType, ct).ConfigureAwait(false);

        // RightsFor is None for an absent record, so out-of-set is denied by the same expression —
        // there is no separate membership branch that could drift from the rights branch.
        return set.RightsFor(recordId).HasFlag(requiredRights);
    }

    /// <inheritdoc />
    public async Task<NoAccessCheckAnswer> CheckGranteeNoAccessAsync(
        string entityType,
        Guid recordId,
        Guid? granteeContactId,
        IReadOnlyCollection<Guid> granteeOrganizationIds,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(entityType) || recordId == Guid.Empty)
        {
            // No record to check against is a caller bug: the check cannot be evaluated — refused, and reported as the
            // fault it is (never as an entry on a list nobody read).
            _logger.LogError(
                "[WF-AUTHZ] CheckGranteeNoAccessAsync called without a record ({EntityType} {RecordId}); UNVERIFIABLE — " +
                "refusing the grant (fail closed).", entityType, recordId);
            return NoAccessCheckAnswer.Unverifiable;
        }

        try
        {
            PrepareRequestMemo(); // #2851: before the veto's concurrent reads
            // The contact's OWN memberships, read once by the same reader the composition uses (statecode-only wall set,
            // owner D-2 part 2 / D-10). None when there is no contact — not a fault. A fault is ActiveOrgMemberships.Failed.
            var contactOrgs = await ReadActiveOrgMembershipsAsync(granteeContactId, ct).ConfigureAwait(false);

            // The caller-supplied organizations (an org-wide grant's organization, or the firm a contact grant names) join
            // the WALL set only — never the conferring set. Over-matching is the specified direction for a veto (B-10).
            var wall = contactOrgs.WallSubjectOrganizationIds
                .Concat(granteeOrganizationIds ?? Array.Empty<Guid>())
                .Where(id => id != Guid.Empty)
                .Distinct()
                .ToList();
            var subjectOrgs = contactOrgs with { WallSubjectOrganizationIds = wall };

            // #1425 (owner rounds 82/83 item 10): the lists of every secure record this one is filed under bind the grantee
            // too — the single-record walk, read only when there is a subject to check (nothing to check reads nothing).
            var hasSubject = (granteeContactId is { } cid && cid != Guid.Empty) || subjectOrgs.Unreadable || wall.Count > 0;
            var ancestry = hasSubject
                ? await EffectiveRootFlags.ReadAncestryAsync(_dataverse, _logger, entityType, new[] { recordId }, ct)
                    .ConfigureAwait(false)
                : null;

            var veto = await ResolveDenyVetoAsync(entityType, new[] { recordId }, granteeContactId, subjectOrgs, ancestry, ct)
                .ConfigureAwait(false);

            if (veto.Denied.Contains(recordId))
            {
                _logger.LogWarning(
                    "[WF-AUTHZ] Write-time No Access check DENIES {EntityType} {RecordId} to contact {ContactId} / " +
                    "organizations {OrganizationIds} (a matching entry).",
                    entityType, recordId, granteeContactId, string.Join(",", wall));
                return NoAccessCheckAnswer.Denied;
            }

            if (veto.Unverifiable.Contains(recordId))
            {
                _logger.LogError(
                    "[WF-AUTHZ] Write-time No Access check for {EntityType} {RecordId} (contact {ContactId} / " +
                    "organizations {OrganizationIds}) is UNVERIFIABLE: an input could not be read. Refusing (fail closed); " +
                    "reported as a fault, not as an entry.",
                    entityType, recordId, granteeContactId, string.Join(",", wall));
                return NoAccessCheckAnswer.Unverifiable;
            }

            return NoAccessCheckAnswer.Allowed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The veto code rethrows every OperationCanceledException so a read-path composition throws rather than
            // answer — an HttpClient timeout among them. Here the CALLER did not cancel: it is a read fault like any other.
            _logger.LogError(ex,
                "[WF-AUTHZ] Write-time No Access check for {EntityType} {RecordId} (contact {ContactId}) could not be " +
                "completed; UNVERIFIABLE — refusing (fail closed), reported as a fault.",
                entityType, recordId, granteeContactId);
            return NoAccessCheckAnswer.Unverifiable;
        }
    }

    /// <summary>
    /// The outcome of following a membership stream to its end (or to the ceiling).
    /// </summary>
    /// <param name="Ids">Every id read across all pages, de-duplicated.</param>
    /// <param name="Capped">
    /// <c>true</c> iff the loop stopped with more records still available — the set is KNOWN
    /// INCOMPLETE (NFR-03). Exhausting the stream leaves this <c>false</c> even if the id
    /// count lands exactly on the ceiling.
    /// </param>
    /// <param name="Pages">Round trips performed (observability + round-trip-cost assertions).</param>
    private readonly record struct MembershipPageWalk(HashSet<Guid> Ids, bool Capped, int Pages);

    /// <summary>
    /// Reads a membership stream to completion by following continuation tokens, instead of
    /// taking only the first page (unified-access-control-r2 task 015 · finding A-10 · FR-14).
    /// <para>
    /// The defect this replaces: both composers called the resolver with <c>options: null</c>,
    /// which clamps to a 500-row default, and then used <c>response.Ids</c> while DISCARDING
    /// <c>response.ContinuationToken</c>. A systemuser on 900 matters got 500 of them and was
    /// DENIED the other 400, with nothing anywhere reporting that a set had been cut. That is
    /// a fail-closed under-grant: availability/correctness, not disclosure — but silent, which
    /// is what NFR-03 forbids.
    /// </para>
    /// <para>
    /// Termination is over-determined ON PURPOSE (ADR-003: bounded, never unbounded):
    ///   (1) the resolver reports no further pages — the normal, complete exit;
    ///   (2) the id ceiling <see cref="MembershipResolveOptions.MaxLimit"/> is reached — one
    ///       bounded confirmation read decides complete-at-the-ceiling vs genuinely-capped;
    ///       never keep reading past it;
    ///   (3) a page adds no new ids yet claims more — a non-advancing cursor; stop and flag
    ///       rather than spin (the id ceiling alone cannot catch this, since a no-progress
    ///       loop never grows the count);
    ///   (4) <see cref="MaxMembershipPages"/> round trips — a blunt backstop that holds even
    ///       if (1)-(3) are all defeated.
    /// Only (1) yields a complete set; (2)-(4) all set <c>Capped</c>.
    /// </para>
    /// <para>
    /// Errors are NOT caught here. If a page throws, the exception propagates and the caller
    /// denies wholesale. Swallowing it would hand back the pages read so far as though they
    /// were the complete set — a partial set presented as authoritative, which is strictly
    /// worse than a loud failure.
    /// </para>
    /// </summary>
    /// <param name="accessConferringOnly">
    /// FR-24 (task 043) — narrow discovered descriptors to the access-conferring column registry.
    /// Passed <c>true</c> by the systemuser plane, which is making an ACCESS decision; ignored by
    /// <c>ResolveByContactAsync</c>, which applies the registry filter unconditionally.
    /// </param>
    /// <param name="identityTypes">
    /// Narrows which identity types may bind. Used by the org-expansion term to request org-typed
    /// descriptors ONLY (see <see cref="OrganizationIdentityTypeOnly"/>).
    /// </param>
    /// <param name="organizationIds">
    /// FR-24 + FR-25 (task 043) — the organizations to bind into the resolved identity, so org-typed
    /// descriptors emit conditions. Already resolved by the caller; see
    /// <see cref="ReadActiveOrgMembershipsAsync"/>.
    /// </param>
    private async Task<MembershipPageWalk> WalkMembershipPagesAsync(
        Func<MembershipResolveOptions, CancellationToken, Task<MembershipResponse>> readPage,
        string entityType,
        string principalDescription,
        CancellationToken ct,
        bool accessConferringOnly = false,
        IReadOnlyList<string>? identityTypes = null,
        IReadOnlyList<Guid>? organizationIds = null)
    {
        var ids = new HashSet<Guid>();
        string? token = null;
        var pages = 0;
        var capped = false;

        // ⚠️ Every page of a walk MUST carry identical options apart from the continuation token —
        // including these three. The resolver's cache id is keyed on the options hash, so a page that
        // dropped one of them would be looked up, and stored, under a DIFFERENT key than its siblings.
        MembershipResolveOptions PageOptions(string? continuation) => new(
            IdentityTypes: identityTypes,
            Limit: MembershipPageSize,
            ContinuationToken: continuation,
            AccessConferringOnly: accessConferringOnly,
            OrganizationIds: organizationIds);

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var response = await readPage(PageOptions(token), ct).ConfigureAwait(false);
            pages++;

            var before = ids.Count;
            foreach (var id in response.Ids)
            {
                ids.Add(id);
            }
            var added = ids.Count - before;

            token = response.ContinuationToken;

            // (1) Stream exhausted — the ONLY complete exit.
            if (token is null)
            {
                break;
            }

            // (2) Ceiling reached (NFR-03).
            if (ids.Count >= MembershipResolveOptions.MaxLimit)
            {
                // Holding a token at the ceiling does NOT by itself prove more records exist:
                // BuildNextContinuationToken deliberately emits one whenever a page came back
                // FULL, so that a provider under-reporting MoreRecords cannot truncate us
                // silently. A result set that is an exact multiple of the page size therefore
                // ends on a full page plus a token, and is nonetheless COMPLETE.
                //
                // Guessing is wrong in both directions: assume "capped" and every caller whose
                // membership count lands exactly on the ceiling is told records are hidden that
                // are not; assume "complete" and the silent truncation A-10 describes comes
                // straight back. So spend ONE bounded confirmation round trip and know.
                // Its rows are deliberately NOT merged — if more exists we are capped, and the
                // count must stay at the ceiling the NFR-03 message quotes.
                var confirmation = await readPage(PageOptions(token), ct).ConfigureAwait(false);
                pages++;

                capped = confirmation.ContinuationToken is not null
                         || confirmation.Ids.Any(id => !ids.Contains(id));

                if (capped)
                {
                    _logger.LogWarning(
                        "[WF-AUTHZ] Membership composition for {Principal} on {EntityType} hit the " +
                        "{CapLimit}-record ceiling after {Pages} page(s) with more records available. " +
                        "The accessible set is INCOMPLETE and is flagged capped (NFR-03).",
                        principalDescription, entityType, MembershipResolveOptions.MaxLimit, pages);
                }

                break;
            }

            // (3) Cursor claims more but produced nothing new — do not spin.
            if (added == 0)
            {
                capped = true;
                _logger.LogWarning(
                    "[WF-AUTHZ] Membership composition for {Principal} on {EntityType} stopped after " +
                    "{Pages} page(s): the resolver reported a further page but returned no new ids. " +
                    "Treating the set as INCOMPLETE (capped) rather than paging indefinitely.",
                    principalDescription, entityType, pages);
                break;
            }

            // (4) Blunt round-trip backstop.
            if (pages >= MaxMembershipPages)
            {
                capped = true;
                _logger.LogWarning(
                    "[WF-AUTHZ] Membership composition for {Principal} on {EntityType} reached the " +
                    "{MaxPages}-page round-trip backstop with more records available. The accessible " +
                    "set is INCOMPLETE and is flagged capped (NFR-03).",
                    principalDescription, entityType, MaxMembershipPages);
                break;
            }
        }

        return new MembershipPageWalk(ids, capped, pages);
    }

    // ── systemuser plane: ADR-034 membership ∪ the caller's own contact grants ───────────────────
    // (§6.5 Path-B amendment of design §5, spaarke-SPA-external-access-platform-r2 UAT 2026-08-07,
    //  owner directive — "parallel workforce/contact access"): an internal system-user who is ALSO a
    //  granted contact sees BOTH their ADR-034 membership AND their contact's project grants, so
    //  internal staff can sign in to the external SPA to "see what's there" and shepherd external
    //  users. Still strictly the person's OWN access on both planes — never "all projects" (NFR-08).
    private async Task<AccessibleRecordSet> ComposeForSystemUserAsync(
        WorkforcePrincipal principal, string entityType, CancellationToken ct)
    {
        // A systemuser principal always carries a systemuserid (task 020 invariant).
        var systemUserId = principal.SystemUserId
            ?? throw new InvalidOperationException(
                "A SystemUser principal must carry a SystemUserId (task 020 invariant).");

        // ── #3154 (R4 D-40, owner ruling "Yes, union", 2026-12-03): the A9-linked WorkforceHome contact's grants ─────────
        // A5's "∪ contact grants" term also reads the WorkforceHome contact bound to the stored home link (the resolver
        // matched it on the field-secured binding; WorkforcePrincipal.LinkedHomeContactId). It is composed in the CIAM shape
        // (ComposeContactPlaneAsync with no derived-member terms: the ruling names the contact's record grants,
        // sprk_externalrecordaccess — its direct record grants, plus organization-named grant rows, which count only on a
        // non-secure record), NOT the WorkforceHome contact's own sign-in shape (no standing-grant membership, no organization
        // expansion). Every contact veto applies to it per term, as for any contact principal: the contact's live state and
        // removed marker, Secure/Limited direct-only (only its named direct grants count), its own deny list (the contact and
        // its organizations), Restricted and inactive roots (nothing contact-sourced survives). Its surviving entries then
        // join this composition as one more contact-sourced term, so the systemuser's own vetoes bind it too: the deny list
        // removes it (and, since review round 1, a wall naming the linked contact or its organizations on a SECURE record
        // removes the record whole, as one naming the user does — the ruling treats the two as one person), and Restricted
        // never keeps it (the survivor below is the systemuser's own term only). A contact equal to the derived contact is
        // already the grant term below: not read twice. Started here so its reads overlap the own-term read. A fault composing
        // the term adds nothing (ComposeLinkedHomeContactTermAsync); but its ids join the systemuser's ONE flag read and deny
        // batch below, where a fault fails the whole composition closed (NFR-01), the systemuser's own records included.
        var linkedHomeContactId = IsGrantSupported(entityType)
                                  && principal.LinkedHomeContactId is { } linkedId && linkedId != Guid.Empty
                                  && linkedId != principal.ContactId
            ? linkedId
            : (Guid?)null;
        var linkedTermRead = linkedHomeContactId is { } linkedContact
            ? ComposeLinkedHomeContactTermAsync(systemUserId, linkedContact, entityType, ct)
            : null;
        // #3154 round 3: the linked contact as a VETO subject — the active one above, or an inactive or removed one
        // (WorkforcePrincipal.LinkedHomeVetoOnlyContactId), which adds no grants but whose walls still bind: a wall names a
        // person, and dropping it because the row was deactivated would fail open on a secure record. Never a grant term.
        var linkedHomeVetoSubject = linkedHomeContactId
                                    ?? (IsGrantSupported(entityType)
                                        && principal.LinkedHomeVetoOnlyContactId is { } vetoOnlyId && vetoOnlyId != Guid.Empty
                                        && vetoOnlyId != principal.ContactId
                                        ? vetoOnlyId
                                        : (Guid?)null);
        if (linkedTermRead is not null)
        {
            Observe(linkedTermRead);
        }

        // FR-14: follow continuation tokens to the end of the stream. Passing `options: null`
        // here (the pre-fix shape) took only the first 500 rows and dropped the rest.
        //
        // ── accessConferringOnly: true — FR-24, task 043 ───────────────────────────────────────────
        // This is an ACCESS decision, so the membership term is narrowed to the registry-listed
        // conferring columns. Until now the systemuser plane consumed EVERY discovered descriptor as
        // an access answer, and the contact plane did not: an internal user whose linked contact
        // appears in an ADVERSE lookup (opposing counsel), or whose employer account / business unit
        // is referenced by an account- or BU-typed lookup, counted as "a member" of that record for
        // gate purposes (register A-8; investigation 02 §4.2, which names closing this asymmetry as
        // UAC-r2's job). The contact plane has had this guard since it existed.
        //
        // ⚠️ This SHRINKS the composed set. That is the intended direction, but it is a BEHAVIOUR
        // change for internal callers, not a refactor.
        //
        // ── FR-20 (task 036): WHO decides this systemuser's access — read ONCE per composition ─────────────────
        // Off (the default): the ADR-034 membership walk below, unchanged. On: Dataverse's own answer, an impersonated
        // read as the caller, REPLACES the walk for ACCESS on this plane (ADR-034 Amendment A2, owner round 75). The
        // walk is then not run at all: its business-unit and owning-team matches are the over-grant this closes, and its
        // Read|Write|Create constant is what the impersonated set must never inherit (round 59: the set confers Read; every
        // write is confirmed against Dataverse at its route). Everything after this block is the same in both states —
        // the contact-grants union, the deny list, the Restricted veto, the no-Read sweep.
        var dataverseDecides = _externalAccessOptions?.Value.ImpersonatedRootSets.Enabled == true;
        _logger.LogInformation(
            "[WF-AUTHZ] Access source for systemuser {SystemUserId} on {EntityType}: {Source} " +
            "(ExternalAccess:ImpersonatedRootSets:Enabled={Enabled}).",
            systemUserId, entityType, dataverseDecides ? "ImpersonatedRootSet" : "Membership", dataverseDecides);

        // The systemuser's OWN term — the one that is not contact-sourced, and so the one that survives Restricted.
        IReadOnlyCollection<Guid> ownTermIds;
        AccessRights ownTermRights;
        bool capped;
        int capLimit;
        var pages = 0;
        if (dataverseDecides)
        {
            var answer = await ReadDataverseRootSetAsync(systemUserId, entityType, ct).ConfigureAwait(false);
            ownTermIds = answer.Ids;
            ownTermRights = AccessRights.Read;
            // NFR-03 through the existing cap fields (round 59 item 3): the source's row cap is this set's ceiling.
            capped = answer.Truncated;
            capLimit = ImpersonatedRootSetSource.RowCap;
        }
        else
        {
            var walk = await WalkMembershipPagesAsync(
                (options, token) => _membership.ResolveAsync(systemUserId, entityType, options, token),
                entityType,
                $"systemuser {systemUserId}",
                ct,
                accessConferringOnly: true).ConfigureAwait(false);
            ownTermIds = walk.Ids;
            ownTermRights = MembershipTermRights;
            capped = walk.Capped;
            capLimit = MembershipResolveOptions.MaxLimit;
            pages = walk.Pages;
        }

        // ── ADDITIVE TERMS (design §4.5) ───────────────────────────────────────────────────────────
        // Each term contributes (recordId -> rights); AccumulateTerm merges them highest-wins.
        var composed = new Dictionary<Guid, AccessRights>();

        // Resolve the caller's contact + grants FIRST, so the candidate id set is complete before the
        // single batched flag read.
        //
        // ⚠️ The contact comes ONLY from the systemuser↔contact link (task 141). There used to be an EMAIL
        // fallback here — ResolveExternalContactAsync(oid: null, email) — that returned an UNBOUND contact on
        // an email match with $top=1, no ambiguity check and no binding, so a licensed user inherited the
        // grants of any unbound contact that carried their email. A user with no link gets their link from
        // ContactIdentityBinder (inline at first resolution, or the identity-link reconciliation job); until
        // then they have membership only — less access, never someone else's.
        var contactGrantsApplied = false;
        ExternalGrantSet? grants = null;
        // Hoisted out of the `if` below (task 039) so the SAME resolved contact identity that fed the
        // grant term also feeds the deny-veto subject — "who is checked against the wall" must never
        // diverge from "whose grants applied".
        Guid? grantContactId = null;
        if (IsGrantSupported(entityType))
        {
            grantContactId =
                principal.ContactId is { } cid && cid != Guid.Empty ? cid : null;

            if (grantContactId is { } resolved && resolved != Guid.Empty)
            {
                grants = await ReadGrantSetAsync(resolved, ct).ConfigureAwait(false);
                contactGrantsApplied = true;

                // Task 137 · defect C5: the linked contact's grants confer nothing while that contact is not
                // Active — read LIVE, and only when the grants could contribute anything (NFR-02). The contact stays
                // the deny-veto subject below (a wall naming it keeps binding), and the systemuser's own membership
                // term is untouched: internal access is Dataverse's answer, not the contact's.
                if (GrantedIdsFor(grants, entityType).Any())
                {
                    // #2845 round 2: the state and the removed marker are independent reads of the same contact — read
                    // concurrently. The decision is unchanged: the state decides first, the marker only when Active.
                    var linkedStateRead = _participations.ReadContactStateAsync(resolved, ct);
                    var linkedMarkerRead = ReadRemovedMarkerAsync(resolved, ct);
                    Observe(linkedMarkerRead);
                    var linkedState = await linkedStateRead.ConfigureAwait(false);
                    if (linkedState != ContactRecordState.Active)
                    {
                        _logger.LogWarning(
                            "[WF-AUTHZ] Systemuser {SystemUserId}'s linked contact {ContactId} is {State}: its grants on " +
                            "{EntityType} confer nothing; the systemuser's own membership is unaffected (task 137).",
                            systemUserId, resolved, linkedState, entityType);
                        grants = null;
                        contactGrantsApplied = false;
                    }
                    else if (await linkedMarkerRead.ConfigureAwait(false) is var linkedMarker
                             && linkedMarker != RemovedMarkerRead.NotRemoved)
                    {
                        // Slice C: likewise a linked contact whose external access was removed, or whose marker cannot be
                        // read. The systemuser's own membership is unaffected. Slice C2c: the two are logged apart.
                        _logger.Log(linkedMarker == RemovedMarkerRead.Removed ? LogLevel.Warning : LogLevel.Error,
                            linkedMarker == RemovedMarkerRead.Removed
                                ? "[WF-AUTHZ] Systemuser {SystemUserId}'s linked contact {ContactId} was removed by an administrator " +
                                  "({Marker}): its grants on {EntityType} confer nothing; the systemuser's own membership is unaffected."
                                : "[WF-AUTHZ] Systemuser {SystemUserId}'s linked contact {ContactId}'s removed marker could not be " +
                                  "proven empty ({Marker}): its grants on {EntityType} confer nothing (fail closed); the systemuser's " +
                                  "own membership is unaffected.",
                            systemUserId, resolved, linkedMarker, entityType);
                        grants = null;
                        contactGrantsApplied = false;
                    }
                }
            }
        }

        // #3154: the linked WorkforceHome contact's term (started above), already vetoed as that contact (CIAM shape). Its ids join
        // the candidates so the systemuser's flags and deny list below see them too.
        var linkedTerm = linkedTermRead is null ? null : await linkedTermRead.ConfigureAwait(false);

        // ── FLAGS: ONE batched read over every candidate id (NFR-02) ───────────────────────────────
        var candidates = ownTermIds
            .Concat(grants is null ? Enumerable.Empty<Guid>() : GrantedIdsFor(grants, entityType))
            .Concat(linkedTerm is null ? Enumerable.Empty<Guid>() : linkedTerm.RecordIds)
            .ToList();
        // Task 174 (owner round 84; #1442): the EFFECTIVE flags — each candidate's own, folded with every record it is filed
        // under (secure-if-any; Restricted over Limited), through the ONE filing walk. The same walk answers the veto's
        // parent lists below (#1410), so it is read once per composition. A matter reads nothing extra.
        //
        // #2845 round 2: the walk, the own-flag read, and the two veto inputs that depend only on the candidate list — the
        // linked contact's organizations and the candidates' referenced organizations — are independent, so they are read
        // CONCURRENTLY here instead of one after another. Each is read under exactly the condition the veto below reads it
        // (the organizations: candidates, and not the unreadable-contact path; the referenced organizations: also a contact,
        // because only then does the veto always need them); the veto awaits them where it used to read them, so a fault
        // still lands in the same fail-closed branch. Per id once per request (RequestAccessMemo).
        var vetoReadsOrganizations = candidates.Count > 0
                                     && !(principal.ContactUnreadable && IsGrantSupported(entityType));
        var ancestryRead = ReadAncestryAsync(entityType, candidates, ct);
        var ownFlagsRead = ReadRootFlagsAsync(entityType, candidates, ct);
        var activeOrgsRead = vetoReadsOrganizations
            ? ReadActiveOrgMembershipsAsync(grantContactId, ct)
            : Task.FromResult(ActiveOrgMemberships.None);
        var referencedOrgsRead = vetoReadsOrganizations && grantContactId is not null
            ? ReadReferencedOrganizationsAsync(entityType, candidates, ct)
            : null;
        // #3154 review round 1: the linked WorkforceHome contact's organizations, for the systemuser's deny veto (the wall
        // subjects on a secure record, and the non-secure list). Under the same condition as the derived contact's.
        var linkedOrgsRead = vetoReadsOrganizations && linkedHomeVetoSubject is not null
            ? ReadActiveOrgMembershipsAsync(linkedHomeVetoSubject, ct)
            : Task.FromResult(ActiveOrgMemberships.None);
        Observe(ownFlagsRead);
        Observe(activeOrgsRead);
        Observe(linkedOrgsRead);
        if (referencedOrgsRead is not null)
        {
            Observe(referencedOrgsRead);
        }

        var ancestry = await ancestryRead.ConfigureAwait(false);
        var flags = EffectiveRootFlags.Fold(await ownFlagsRead.ConfigureAwait(false), ancestry);
        var isDirectOnly = DirectOnlyPredicate(flags);

        // Term 1 — the systemuser's own term: ADR-034 membership (flag off) or Dataverse's answer at Read (flag on, task
        // 036). NOT contact-sourced, so it survives BOTH vetoes: it is the systemuser's own Dataverse-governed access,
        // which is exactly what Restricted preserves ("only system users may have access") and what Secure and Limited
        // leave alone (the Secure BU covers the Dataverse half; the suppression covers the grant half — design §5.1).
        // Task 138: Limited governs which CONTACT grant types count, never internal access, so this term never consults
        // isDirectOnly.
        // ⚠️ Flag on, ownTermRights is Read: MembershipTermRights must never reach a Dataverse-term record (round 59).
        //
        // ── Flag OFF only — #2121 (FR-22): Secure DOES act on half of the membership walk. The walk unions:
        //   - OWNERSHIP (ownerid / owningteam): the user owns the record or is in the owning team. It survives Secure:
        //     it is Dataverse ownership, which the model-driven app honours as well.
        //   - BUSINESS-UNIT ownership (owningbusinessunit): the record's owning BU is the user's. An approximation that
        //     ignores security-role depth (a BU-level read right is assumed, never checked), so the model-driven app is
        //     not guaranteed to grant it. On a Secure record it no longer counts as ownership (#2121 round 1, K6): a
        //     Secure id reached ONLY this way is treated like a lookup-only one below. Elsewhere the approximation
        //     stays while the flag is off; flag on, the FR-20 impersonated read replaces it.
        //   - REGISTRY LOOKUP columns ("Assigned …", matched through the linked contact or its organization): derived
        //     access that Dataverse knows nothing about. When the user holds no Dataverse share on the record, the
        //     Secure BU blocks them in the model-driven app, so on an effectively Secure record (folded flags,
        //     IsSecure — not IsDirectOnly) this match is suppressed here, as the contact plane's membership walk is.
        //     An id matched both ways keeps its membership.
        // The walk does NOT read Dataverse shares (K1). So, before a lookup-only (or BU-only) Secure id is dropped, Dataverse
        // is asked app-only whether THIS user can read it (#2121 option (b), owner-approved 2026-10-20): a user who holds a
        // share (or any other Dataverse access) keeps it, at Read only (DataverseConfirmedTermRights; task 036's round-59
        // rule). Anything else (no Read, 404, a fault, over the ceiling) stays dropped. The confirmed ids are part of this
        // term, so they are the systemuser's own access for the Restricted survivor below, exactly as the Dataverse term.
        //
        // ── Flag ON: none of that runs. The set IS Dataverse's own answer (shares, roles, teams, BU depth, the Secure BU
        // included), already at Read; asking Dataverse again per id could only repeat it, and the membership walk the
        // #2121 filter corrects is never run. No principal-rights question is asked (merge of #2122 into task 036).
        List<KeyValuePair<Guid, AccessRights>> ownTerm;
        if (dataverseDecides)
        {
            ownTerm = ownTermIds
                .Select(id => KeyValuePair.Create(id, ownTermRights))
                .ToList();
        }
        else
        {
            var secureLookupOnly = await SecureLookupOnlyMembershipAsync(systemUserId, entityType, ownTermIds, flags, ct)
                .ConfigureAwait(false);
            var dataverseConfirmed = await ConfirmSecureLookupOnlyAsync(systemUserId, entityType, secureLookupOnly, ct)
                .ConfigureAwait(false);
            ownTerm = ownTermIds
                .Where(id => !secureLookupOnly.Contains(id) || dataverseConfirmed.Contains(id))
                .Select(id => KeyValuePair.Create(
                    id, secureLookupOnly.Contains(id) ? DataverseConfirmedTermRights : ownTermRights))
                .ToList();
        }

        AccumulateTerm(composed, ownTerm);

        // Term 2 — contact grants, with direct-only suppression applied BEFORE the max: on a Secure or
        // Limited record only the caller's OWN grant rows contribute; org-inherited access is suppressed
        // (FR-22; Limited since task 138).
        //
        // ⚠️ This applies on the SYSTEMUSER plane too, deliberately. A Type 1 user whose linked contact
        // holds an org grant would otherwise derive access to a secure record through the contact term —
        // access Dataverse knows nothing about, so the Secure BU cannot catch it (design §5.1, register C-10).
        if (grants is not null)
        {
            AccumulateTerm(composed, GrantedRightsFor(grants, entityType, isDirectOnly));
        }

        // Term 2b — #3154: the linked WorkforceHome contact's grants, as its CIAM-shape composition left them (direct-only
        // suppression, its deny list and Restricted already applied, Read-bearing only). Contact-sourced: it is NOT in the
        // systemuser's own term, so the vetoes below can only remove it, never keep it. What the record held BEFORE it (the own
        // term and the derived contact's grants) is kept, so the rights this term alone adds are known (review round 1, F1).
        var heldBeforeLinkedTerm = linkedTerm is null
            ? null
            : linkedTerm.Rights.Keys.ToDictionary(id => id, id => composed.GetValueOrDefault(id));
        if (linkedTerm is not null)
        {
            AccumulateTerm(composed, linkedTerm.Rights);
        }

        // ── VETOES, after the max, in order: deny-list (task 039) → Restricted (task 037) ──────────
        // Deny-veto subject = this principal's OWN resolved contact identity (the SAME one the grant
        // term used above) + that contact's active organizations (task 039 / FR-23). The membership
        // term is what survives Restricted on this plane.
        //
        // The organization read is hoisted here (task 043) so both planes resolve it identically and
        // exactly once. Org EXPANSION itself is NOT applied on this plane: design §5 composes a
        // systemuser as ADR-034 membership ∪ the caller's own contact grants, and the org-derived
        // access a Type 1 user can reach through their linked contact is the org-INHERITED GRANT —
        // which term 2 above already suppresses on a Secure or Limited record via DirectAccessLevel (FR-22).
        // Adding a second org path here would invent access design §5 does not give.
        // ⚠️ Gated on there being candidates at all (NFR-02, corrected by task 043's code-review gate).
        // Hoisting this read moved it ABOVE ResolveDenyVetoAsync's `candidateIds.Count == 0`
        // early-return, so without this condition a composition with nothing to evaluate would perform
        // a junction read it previously skipped — and IsRecordAccessibleAsync / IsOperationPermittedAsync
        // call ComposeAsync once per authorization check, so that cost multiplies per decision.
        //
        // Skipping to `None` rather than `Failed` is correct here and is not a fail-open: the veto
        // itself returns EmptyDeniedSet for an empty candidate list, so the value is never consulted.
        //
        // ── Task 132 (defect C12): an UNKNOWN veto subject denies; an ABSENT one checks nothing ─────────────────
        // The subject here is the systemuser's linked contact. When the reads that decide it FAILED
        // (principal.ContactUnreadable — the systemuser row or the oid-binding lookup), the contact is unknown,
        // not absent: ResolveDenyVetoAsync would see no subject and check nothing, so a No Access entry naming
        // this person would stop applying to their membership-term access (traced, task 132 notes §4). That is
        // the ISS-019 shape on the contact axis, so it gets ISS-019's answer: deny every candidate, exactly as
        // ActiveOrgMemberships.Failed does. A user READ as having no linked contact keeps today's path (no
        // subject, nothing to check) — 7 of 8 dev systemusers are in that state and lose nothing.
        // Only on a grant-supported root type: elsewhere the contact is never the veto subject (grantContactId stays
        // null above even when the contact IS known), so an unknown contact cannot change the answer and denying on it
        // would refuse what a known contact keeps (verifier r1, item 11).
        //
        // Batch 4 integration (task 132 x task 143): the unknown-subject answer is task 143's three-subject veto's own
        // "remove whole" (SystemUserDenyVeto.All). Otherwise the organizations are read and task 143's veto decides.
        // Nothing here is cached: the composition is computed per call, so a fault-derived (fail-closed) veto is never
        // stored for a later request. Task 142 r4's tri-state: an unreadable contact is a FAULT, never a provable entry —
        // on this read path both remove the candidates (fail closed; ResolveDenyVetoAsync's DenyVetoResult.Removed does
        // the same). The write-time CheckGranteeNoAccessAsync never sees a principal's contact: its subject is the
        // caller-supplied grantee, and an unreadable read there (memberships, referenced organizations, the reader)
        // answers NoAccessCheckAnswer.Unverifiable, never Denied.
        // #2845 round 2: the Restricted survivor's input (sprk_isexternal, read only when a candidate is Restricted) does not
        // depend on the veto, so it is read while the veto runs. Its fault answers "external" inside it, as before.
        var survivesRestrictedRead = SurvivesRestrictedForSystemUserAsync(systemUserId, entityType, ownTerm, flags, ct);
        Observe(survivesRestrictedRead);

        SystemUserDenyVeto veto;
        if (principal.ContactUnreadable && IsGrantSupported(entityType) && candidates.Count > 0)
        {
            _logger.LogError(
                "[WF-AUTHZ] Deny-veto subject for systemuser {SystemUserId} on {EntityType} is UNREADABLE (the linked-" +
                "contact read failed): the veto is UNVERIFIABLE. Failing CLOSED — removing every queried candidate ({Count}); the veto is never " +
                "skipped (NFR-01, task 132).",
                systemUserId, entityType, candidates.Count);
            veto = SystemUserDenyVeto.All(candidates);
        }
        else
        {
            // Started above, with the flags (#2845 round 2): None when there are no candidates, as before.
            var activeOrgs = await activeOrgsRead.ConfigureAwait(false);
            var linkedOrgs = await linkedOrgsRead.ConfigureAwait(false);

            // Task 143 (owner Q4, N2, N3): three subjects — this systemuser, its linked contact, that contact's
            // organizations — split by whether the record is secure. See ResolveSystemUserDenyVetoAsync. #3154 review round
            // 1: plus the A9-linked WorkforceHome contact and its organizations (one person with the user).
            veto = await ResolveSystemUserDenyVetoAsync(
                    entityType, candidates, systemUserId, grantContactId, activeOrgs, flags, ancestry, ct, referencedOrgsRead,
                    linkedHomeVetoSubject, linkedOrgs,
                    linkedHomeUnreadable: principal.LinkedHomeContactUnreadable && IsGrantSupported(entityType))
                .ConfigureAwait(false);
        }

        ApplyVetoPipeline(
            composed,
            veto.RemoveWhole,
            flags,
            // Flag on, this is the Dataverse term at Read (amendment 3 of 2026-09-30): the constant cannot creep back here.
            await survivesRestrictedRead.ConfigureAwait(false),
            veto.ContactSourcedOnly);

        // Last: no key without Read (task 136 · C2). On this plane the reachable case is the linked contact's
        // organization-only grant on a Secure or Limited root, which term 2 enters at None.
        RemoveEntriesWithoutRead(composed);

        // #3154: what the linked contact's grants still open after the systemuser's vetoes — the record-tab entitlement's
        // input. A record the deny list removed, or reduced to the systemuser's own term (ContactSourcedOnly), or that
        // Restricted / an inactive root reduced to it, is not opened BY the contact, whatever the own term keeps.
        var linkedContactRecordIds = linkedTerm is null
            ? new HashSet<Guid>()
            : linkedTerm.RecordIds
                .Where(id => composed.TryGetValue(id, out var rights) && rights.HasFlag(AccessRights.Read)
                             && !veto.ContactSourcedOnly.Contains(id)
                             && !(flags.TryGetValue(id, out var f) && f.RemovesContactSourcedAccess))
                .ToHashSet();
        // Review round 1 (F1): per opened record, what the linked term alone adds (the vetoes that keep a record in
        // linkedContactRecordIds left its rights as they were after Term 2b).
        var linkedContactOnlyRights = new Dictionary<Guid, AccessRights>();
        if (linkedTerm is not null && heldBeforeLinkedTerm is not null)
        {
            foreach (var id in linkedContactRecordIds)
            {
                var only = composed[id] & linkedTerm.RightsFor(id) & ~heldBeforeLinkedTerm.GetValueOrDefault(id);
                if (only != AccessRights.None)
                {
                    linkedContactOnlyRights[id] = only;
                }
            }
        }

        var linkedContactGrantsApplied = linkedTerm is not null;
        if (linkedContactGrantsApplied)
        {
            _logger.LogInformation(
                "[WF-AUTHZ] Systemuser {SystemUserId}'s linked WorkforceHome contact {ContactId} opens {Count} {EntityType} " +
                "record(s) after every veto (#3154).",
                systemUserId, linkedHomeContactId, linkedContactRecordIds.Count, entityType);
        }

        if (dataverseDecides)
        {
            _logger.LogInformation(
                "[WF-AUTHZ] Composed accessible set for systemuser {SystemUserId} on {EntityType}: " +
                "{Count} records (source ImpersonatedRootSet: Dataverse's answer at Read; contact-grants " +
                "union applied: {ContactGrants}; truncated: {Capped}).",
                systemUserId, entityType, composed.Count, contactGrantsApplied, capped);

            return new AccessibleRecordSet
            {
                PrincipalKind = WorkforcePrincipalKind.SystemUser,
                EntityType = entityType,
                Rights = composed,
                Capped = capped,
                CapLimit = capLimit,
                Sources = new AccessibleRecordSetSources(
                    SystemUserMembership: false, ContactGrants: contactGrantsApplied, StandingGrantMembership: false,
                    ImpersonatedRootSet: true, LinkedContactGrants: linkedContactGrantsApplied),
                LinkedContactRecordIds = linkedContactRecordIds,
                LinkedContactOnlyRights = linkedContactOnlyRights,
            };
        }

        _logger.LogInformation(
            "[WF-AUTHZ] Composed accessible set for systemuser {SystemUserId} on {EntityType}: " +
            "{Count} records over {Pages} membership page(s) (ADR-034 membership; contact-grants " +
            "union applied: {ContactGrants}; capped: {Capped}).",
            systemUserId, entityType, composed.Count, pages, contactGrantsApplied, capped);

        return new AccessibleRecordSet
        {
            PrincipalKind = WorkforcePrincipalKind.SystemUser,
            EntityType = entityType,
            Rights = composed,
            Capped = capped,
            Sources = new AccessibleRecordSetSources(
                SystemUserMembership: true, ContactGrants: contactGrantsApplied, StandingGrantMembership: false,
                LinkedContactGrants: linkedContactGrantsApplied),
            LinkedContactRecordIds = linkedContactRecordIds,
            LinkedContactOnlyRights = linkedContactOnlyRights,
        };
    }

    /// <summary>
    /// #3154 (R4 D-40, owner ruling "Yes, union"): the A9-linked WorkforceHome contact's grant term for a systemuser
    /// composition — that contact's contact-plane composition in the CIAM shape (<see cref="ComposeContactPlaneAsync"/> with no
    /// derived-member terms: its direct record grants plus organization-named grant rows, which count only on a non-secure
    /// record; never the standing-grant or organization-expansion terms its own WorkforceHome sign-in adds), so every contact
    /// veto applies to it per term, as for a contact principal.
    /// </summary>
    /// <returns>The contact's composed set, or <c>null</c> when it could not be composed. Fails CLOSED to "adds nothing"
    /// (ADR-003; an additive term's fault contributes nothing, as an unreadable organization junction does): a throw HERE
    /// does not become a 500 or touch the systemuser's own term. Only the caller's own cancellation propagates. Every veto
    /// read inside already fails closed to removal on its own. (A fault in the systemuser's shared flag read or deny batch,
    /// which the term's ids join, still fails that whole composition closed — NFR-01.)</returns>
    private async Task<AccessibleRecordSet?> ComposeLinkedHomeContactTermAsync(
        Guid systemUserId, Guid linkedContactId, string entityType, CancellationToken ct)
    {
        try
        {
            return await ComposeContactPlaneAsync(
                    linkedContactId, entityType, includeDerivedMemberTerms: false, ct, planeLabel: "linked WorkforceHome")
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "[WF-AUTHZ] Systemuser {SystemUserId}'s linked WorkforceHome contact {ContactId}: its {EntityType} grant term " +
                "could not be composed — it adds NOTHING (fail closed); the systemuser's own term is not touched (#3154).",
                systemUserId, linkedContactId, entityType);
            return null;
        }
    }

    /// <summary>
    /// FR-20 (task 036): Dataverse's own answer for this systemuser's root ids, read as the caller through
    /// <see cref="IImpersonatedRootSetSource"/>. Throws on every failure, so the composition fails and the request is
    /// refused (NFR-01).
    /// </summary>
    /// <remarks>
    /// There is no fallback: not to the membership walk, not to an app-only read, not to a constant. A missing
    /// systemuserid (<see cref="Guid.Empty"/>), a source that is not registered, an unsupported entity type and a failed
    /// read all throw. The caller-principal filter does not catch it, so no handler runs (the same posture as a membership
    /// fault today). Logged <c>[WF-AUTHZ]</c> with the active source. Cancellation by the caller is rethrown unlogged.
    /// </remarks>
    private async Task<RootIdSet> ReadDataverseRootSetAsync(Guid systemUserId, string entityType, CancellationToken ct)
    {
        if (_impersonatedRootSets is null)
        {
            _logger.LogError(
                "[WF-AUTHZ] ExternalAccess:ImpersonatedRootSets:Enabled is on but no IImpersonatedRootSetSource is " +
                "available: the composition for systemuser {SystemUserId} on {EntityType} FAILS (source ImpersonatedRootSet; " +
                "no fallback to membership, NFR-01).", systemUserId, entityType);
            throw new InvalidOperationException(
                "ExternalAccess:ImpersonatedRootSets:Enabled is on but no impersonated root-set source is registered.");
        }

        if (systemUserId == Guid.Empty)
        {
            _logger.LogError(
                "[WF-AUTHZ] A systemuser principal with an empty SystemUserId reached the Dataverse-decided composition on " +
                "{EntityType}: it FAILS (source ImpersonatedRootSet; no fallback to membership, NFR-01).", entityType);
            throw new InvalidOperationException(
                "The Dataverse-decided composition needs the caller's systemuserid; Guid.Empty is never impersonated.");
        }

        try
        {
            return await _impersonatedRootSets.GetAsync(systemUserId, entityType, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            _logger.LogError(ex,
                "[WF-AUTHZ] Dataverse's answer for systemuser {SystemUserId} on {EntityType} could not be read (source " +
                "ImpersonatedRootSet): the composition FAILS and the request is refused. No fallback to membership, an " +
                "app-only read or a constant (NFR-01, task 036).", systemUserId, entityType);
            throw;
        }
    }

    /// <summary>
    /// #2845: the request's memo of the subject-level reads (<see cref="RequestAccessMemo"/>), shared by the three per-type
    /// compositions of one request; <c>null</c> outside a request (a job, or a construction without the accessor), where
    /// every read is live as before. Never across requests; a fault is never remembered; a grant write forgets it.
    /// </summary>
    private RequestAccessMemo? RequestMemo => RequestAccessMemo.For(_httpContextAccessor?.HttpContext);

    /// <summary>
    /// #2851: creates this request's memo now, while the caller is still single-threaded. Every public entry calls it before
    /// its first await, because what follows starts concurrent reads that reach <see cref="RequestAccessMemo.For"/>, and the
    /// first touch of <c>HttpContext.Items</c> must not happen on two threads at once. The caller-principal strategies also
    /// create it before their three compositions; a caller that starts compositions itself (the Assign Task recipient gate)
    /// is covered because each composition runs synchronously up to its first await, so the first one creates the memo
    /// before the next one is started. A no-op outside a request.
    /// </summary>
    private void PrepareRequestMemo() => _ = RequestMemo;

    /// <summary>
    /// #2845 round 2: the root records' own flags, per id once per request (<see cref="RequestAccessMemo.GetOrReadManyAsync{T}"/>):
    /// an id another composition of this request already read is not read again, and an unreadable id is never remembered
    /// (only that id is read again; #2845 F-R1). The answer for each id is exactly <see cref="ExternalParticipationService.GetRootRecordFlagsAsync"/>'s.
    /// </summary>
    private Task<IReadOnlyDictionary<Guid, RootRecordFlags>> ReadRootFlagsAsync(
        string entityType, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var memo = RequestMemo;
        var asked = ids.Where(id => id != Guid.Empty).Distinct().ToList();
        return memo is null || asked.Count == 0
            ? _participations.GetRootRecordFlagsAsync(entityType, ids, ct)
            : memo.GetOrReadManyAsync(
                RequestAccessMemo.RootFlagsReader(entityType),
                asked,
                (missing, token) => _participations.GetRootRecordFlagsAsync(entityType, missing, token),
                flags => !flags.IsUnreadable,
                ct);
    }

    /// <summary>
    /// #2845 round 2: the records' referenced organizations, per id once per request — shared between a composition's own
    /// candidates and another composition's secure ancestors (a project's or work assignment's secure matter is the matter
    /// composition's candidate). An unresolved id is never remembered (only that id is read again; #2845 F-R1).
    /// </summary>
    private Task<IReadOnlyDictionary<Guid, ReferencedOrganizations>> ReadReferencedOrganizationsAsync(
        string entityType, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var memo = RequestMemo;
        var asked = ids.Where(id => id != Guid.Empty).Distinct().ToList();
        return memo is null || asked.Count == 0
            ? _participations.GetReferencedOrganizationIdsAsync(entityType, ids, ct)
            : memo.GetOrReadManyAsync(
                RequestAccessMemo.ReferencedOrganizationsReader(entityType),
                asked,
                (missing, token) => _participations.GetReferencedOrganizationIdsAsync(entityType, missing, token),
                refs => !refs.Unreadable,
                ct);
    }

    /// <summary>
    /// #2845 round 2: the candidates' filing (task 174's ONE walk), its row and parent reads shared per id by the
    /// compositions of one request (a work assignment's walk climbs through the projects the project composition walks).
    /// </summary>
    private Task<IReadOnlyDictionary<Guid, Sprk.Bff.Api.Services.Access.SecureParentsAnswer>?> ReadAncestryAsync(
        string entityType, IReadOnlyCollection<Guid> candidates, CancellationToken ct)
        => EffectiveRootFlags.ReadAncestryAsync(_dataverse, _logger, entityType, candidates, ct, requestMemo: RequestMemo);

    /// <summary>
    /// #2845 round 2: the systemuser-plane veto's secure-record subjects (the write-time guard's own resolution), once per
    /// request for the same principal inputs. Only a readable answer is shared; an unreadable one is asked again.
    /// </summary>
    /// <remarks>#3154 review round 1: <paramref name="linkedHomeContactId"/> (the A9-linked WorkforceHome contact, already
    /// read with its organizations <paramref name="linkedHomeOrgs"/>) is added to a readable answer after the shared read —
    /// the guard's resolution reads the user's link and Spaarke-tenant oid only, so it never finds that contact itself. An
    /// unreadable answer stays unreadable (every decided candidate is removed). Review round 2: when the linked contact's
    /// lookup itself did not read cleanly (<paramref name="linkedHomeUnreadable"/>), the answer is UNREADABLE too — a wall
    /// naming that unknown contact cannot be ruled out, so every secure candidate and every one below a secure parent goes.</remarks>
    private async Task<SystemUserNoAccessSubjects> ResolveSecureVetoSubjectsAsync(
        Guid systemUserId, Guid? linkedContactId, ActiveOrgMemberships? linkedContactOrgs, CancellationToken ct,
        Guid? linkedHomeContactId = null, ActiveOrgMemberships? linkedHomeOrgs = null, bool linkedHomeUnreadable = false)
    {
        Task<SystemUserNoAccessSubjects> Read(CancellationToken token) => SecureShareNoAccessGuard.ResolveSubjectsAsync(
            _identityStore, _participations, systemUserId, linkedContactId, linkedContactOrgs, token);

        var memo = RequestMemo;
        var subjects = await (memo is null
                ? Read(ct)
                : memo.GetOrReadAsync(
                    RequestAccessMemo.SecureVetoSubjectsKey(
                        systemUserId, linkedContactId, linkedContactOrgs?.WallSubjectOrganizationIds),
                    Read,
                    answer => answer.Readable,
                    ct))
            .ConfigureAwait(false);

        if (subjects.Readable && linkedHomeUnreadable)
        {
            return subjects with { Fault = "linked WorkforceHome contact lookup" };
        }

        if (!subjects.Readable || linkedHomeContactId is not { } home || home == Guid.Empty)
        {
            return subjects;
        }

        return subjects with
        {
            Subjects = subjects.Subjects with
            {
                ContactIds = subjects.Subjects.ContactIds.Append(home).Distinct().ToArray(),
                OrganizationIds = subjects.Subjects.OrganizationIds
                    .Concat(linkedHomeOrgs?.WallSubjectOrganizationIds ?? Array.Empty<Guid>())
                    .Distinct()
                    .ToArray(),
            },
        };
    }

    /// <summary>Observes a prefetched read the composition turned out not to need (so its fault is never unobserved).</summary>
    private static void Observe(Task task) =>
        _ = task.ContinueWith(t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    /// <summary>
    /// #2845: the contact's grant set, read once per request. A FAULTED set (built over a failed read) is never shared: the
    /// next composition reads again, exactly as the grant cache never stores one (task 132).
    /// </summary>
    private Task<ExternalGrantSet> ReadGrantSetAsync(Guid contactId, CancellationToken ct)
    {
        var memo = RequestMemo;
        return memo is null
            ? _participations.GetGrantSetAsync(contactId, ct)
            : memo.GetOrReadAsync(
                RequestAccessMemo.GrantSetKey(contactId),
                token => _participations.GetGrantSetAsync(contactId, token),
                grants => !grants.Faulted,
                ct);
    }

    /// <summary>
    /// #4817: a contact's standing grant, read once per request. Only a proven answer
    /// (<see cref="StandingGrantState.IsProven"/>) is shared; a grant or baseline that was not read is asked again by the next
    /// composition. The memo is here and not in the reader, so every other caller of the reader reads live.
    /// </summary>
    private Task<StandingGrantState> ReadContactStandingGrantAsync(Guid contactId, CancellationToken ct)
    {
        var memo = RequestMemo;
        return memo is null
            ? _standingGrant.ReadForContactAsync(contactId, ct)
            : memo.GetOrReadAsync(
                RequestAccessMemo.StandingGrantKey(SubjectStandingGrantReader.ContactEntity, contactId),
                token => _standingGrant.ReadForContactAsync(contactId, token),
                standing => standing.IsProven,
                ct);
    }

    /// <summary>#4817: an organization's standing grant, read once per request and organization, under the rule of
    /// <see cref="ReadContactStandingGrantAsync"/>.</summary>
    private Task<StandingGrantState> ReadOrganizationStandingGrantAsync(Guid organizationId, CancellationToken ct)
    {
        var memo = RequestMemo;
        return memo is null
            ? _standingGrant.ReadForOrganizationAsync(organizationId, ct)
            : memo.GetOrReadAsync(
                RequestAccessMemo.StandingGrantKey(SubjectStandingGrantReader.OrganizationEntity, organizationId),
                token => _standingGrant.ReadForOrganizationAsync(organizationId, token),
                standing => standing.IsProven,
                ct);
    }

    /// <summary>
    /// Slice C: the live read of a contact's removed marker (<see cref="IContactIdentityStore.ReadRemovedMarkerAsync"/>). A
    /// fault is <see cref="RemovedMarkerRead.Unreadable"/> (fail closed); cancellation propagates. Never cached across
    /// requests; #2845: a proven answer is shared by the compositions of ONE request (<see cref="RequestAccessMemo"/>), an
    /// Unreadable one never is.
    /// </summary>
    private Task<RemovedMarkerRead> ReadRemovedMarkerAsync(Guid contactId, CancellationToken ct)
    {
        // #2845: once per request — only a PROVEN answer (removed, or proven not removed) is shared; Unreadable is read again.
        // r4 014a: the ONE shared read (key, remember rule, fault mapping), also used by RecordContactAccessService.
        return RequestAccessMemo.ReadRemovedMarkerAsync(RequestMemo, _identityStore, _logger, contactId, ct);
    }

    // ── workforce contact plane: grants ∪ (standing membership IFF flag set) ∪ org expansion ─────
    private Task<AccessibleRecordSet> ComposeForContactAsync(
        WorkforcePrincipal principal, string entityType, CancellationToken ct)
    {
        // A contact-only principal always carries a contactId anchor (task 020 invariant).
        var contactId = principal.ContactId
            ?? throw new InvalidOperationException(
                "A ContactOnly principal must carry a ContactId anchor (task 020 invariant).");

        return ComposeContactPlaneAsync(contactId, entityType, includeDerivedMemberTerms: true, ct);
    }

    /// <summary>
    /// The ONE contact-plane composition, shared by both contact sign-ins (task 135 · defect C1): the
    /// workforce contact-only principal (<see cref="ComposeForContactAsync"/>) and the CIAM contact
    /// (<see cref="ComposeForCiamContactAsync"/>).
    /// </summary>
    /// <remarks>
    /// Before task 135 only the workforce plane came through here; the CIAM strategy built its principal
    /// from the grant set alone, so a contact on the No Access List, holding a grant on a Restricted record,
    /// or inheriting an organization grant on a Secure record kept full access on a ciamlogin.com token.
    /// Both planes now run the same grant read, the same single junction read, the same batched flag read,
    /// the same Secure-suppressed grant term, the same deny resolution and the same
    /// <see cref="ApplyVetoPipeline"/> call. The only difference is
    /// <paramref name="includeDerivedMemberTerms"/>, named at its branch point below.
    /// <para>#3154: also the systemuser plane's linked WorkforceHome contact term (grants only, like CIAM), whose logs name
    /// it through <paramref name="planeLabel"/>.</para>
    /// </remarks>
    /// <param name="planeLabel">The plane the logs name; null = "workforce" or "CIAM" by
    /// <paramref name="includeDerivedMemberTerms"/>, as before.</param>
    private async Task<AccessibleRecordSet> ComposeContactPlaneAsync(
        Guid contactId, string entityType, bool includeDerivedMemberTerms, CancellationToken ct, string? planeLabel = null)
    {
        var plane = planeLabel ?? (includeDerivedMemberTerms ? "workforce" : "CIAM");
        var composed = new Dictionary<Guid, AccessRights>();

        // ── Task 137 · defect C5: an INACTIVE contact confers nothing — read LIVE, first ───────────
        // Every term on this plane is contact-sourced (grants, standing membership, organization expansion), so a
        // contact that is not Active composes to the EMPTY set, on both sign-ins. The state is read live on every
        // composition — not from the 60-second grant cache nor the identity cache (2 min, task 132) — so a contact
        // deactivated after sign-in loses access on its next request. Unreadable or missing is not Active (fail
        // closed, ADR-003). Read before anything else so a deactivated contact costs no grant read, no membership
        // walk and no flag read.
        // #2845 round 2: the removed marker (read next) is read concurrently with the state; the state still decides first.
        var removedMarkerRead = ReadRemovedMarkerAsync(contactId, ct);
        Observe(removedMarkerRead);
        var contactState = await _participations.ReadContactStateAsync(contactId, ct).ConfigureAwait(false);
        if (contactState != ContactRecordState.Active)
        {
            _logger.LogWarning(
                "[WF-AUTHZ] Contact {ContactId} is {State}: its {Plane} contact-plane composition on {EntityType} is " +
                "EMPTY — an inactive or unreadable contact confers nothing (task 137).",
                contactId, contactState, plane, entityType);

            return new AccessibleRecordSet
            {
                PrincipalKind = WorkforcePrincipalKind.ContactOnly,
                EntityType = entityType,
                Rights = composed,
                Capped = false,
                Sources = new AccessibleRecordSetSources(
                    SystemUserMembership: false, ContactGrants: false, StandingGrantMembership: false),
            };
        }

        // ── Slice C: a contact whose external access an administrator removed confers nothing — read LIVE ──────────
        // Whatever its statecode: reactivating the row does not reinstate the person. An empty marker counts only on a proven
        // read (its own readability proof); a marker that cannot be read, or a read that faults, composes the EMPTY set.
        var removedMarker = await removedMarkerRead.ConfigureAwait(false);
        if (removedMarker != RemovedMarkerRead.NotRemoved)
        {
            // Slice C2c: the same EMPTY set either way; the log tells an administrator's removal from an unproven read.
            if (removedMarker == RemovedMarkerRead.Removed)
            {
                _logger.LogWarning(
                    "[WF-AUTHZ] Contact {ContactId}'s external access was removed by an administrator: its {Plane} " +
                    "contact-plane composition on {EntityType} is EMPTY.",
                    contactId, plane, entityType);
            }
            else
            {
                _logger.LogError(
                    "[WF-AUTHZ] Contact {ContactId}'s removed marker could not be proven empty ({Marker}): its {Plane} " +
                    "contact-plane composition on {EntityType} is EMPTY (fail closed) until the marker can be read.",
                    contactId, removedMarker, plane, entityType);
            }

            return new AccessibleRecordSet
            {
                PrincipalKind = WorkforcePrincipalKind.ContactOnly,
                EntityType = entityType,
                Rights = composed,
                Capped = false,
                Sources = new AccessibleRecordSetSources(
                    SystemUserMembership: false, ContactGrants: false, StandingGrantMembership: false),
            };
        }

        // Read grants + standing membership + org expansion FIRST so the candidate id set is complete
        // before the single batched flag read (NFR-02).
        var grantsApplied = false;
        ExternalGrantSet? grants = null;
        if (IsGrantSupported(entityType))
        {
            grants = await ReadGrantSetAsync(contactId, ct).ConfigureAwait(false);
            grantsApplied = true;
        }

        // ── THE ONE PERMITTED DIFFERENCE BETWEEN THE TWO CONTACT PLANES (task 135) ─────────────────
        // includeDerivedMemberTerms is true for the workforce contact plane and false for CIAM. It gates
        // the two DERIVED-MEMBER terms below — standing-grant membership and organization expansion —
        // and nothing else: the grant term, Secure suppression, the deny veto and Restricted are shared.
        //
        // Why the difference exists: CIAM has never had these terms, and the owner's model is that a
        // contact gets only what it is granted (C9). Retiring them from the workforce plane was put to the
        // owner as task 142 (C9, Assigned-To auto-grants) escalation (d). The owner answered in decision A2
        // (round 3, 2026-09-30, REVERSED): "Standing grants and organization access STAY, as they work
        // today, on both sign-in types. Assigned-To grants are ADDED alongside them. Nothing is retired."
        // So this difference is an owner-signed exception — task 135 escalation option (ii) — not a
        // pending retirement. Adding the terms to CIAM would widen CIAM beyond what it has today;
        // removing them from the workforce plane would retire access the owner said stays. Either change
        // is a new owner decision, not a refactor (notes/task-135-ciam-unified-veto-pipeline.md).
        //
        // ── ONE junction read, shared by the additive org term AND the deny-veto subject (NFR-02) ──
        // On the workforce plane it is hoisted above the membership walk because the contact's active
        // organizations are an INPUT to it: an org-typed descriptor can only emit a condition if the
        // identity carries org ids. The one read yields both NAMED sets (task 109): the org term below
        // reads ConferringOrganizationIds, the veto reads WallSubjectOrganizationIds. Without the derived
        // terms (CIAM) the veto is its only consumer, so it is read below, once there are candidates —
        // the systemuser plane's NFR-02 gate. Null here means "not read yet", never "no organizations".
        ActiveOrgMemberships? activeOrgs = includeDerivedMemberTerms
            ? await ReadActiveOrgMembershipsAsync(contactId, ct).ConfigureAwait(false)
            : null;

        // Standing-grant runtime membership, GATED on the subject-level policy flag. The negative case is
        // load-bearing: a contact WITHOUT a standing grant gets ONLY the explicit grants — NEVER automatic
        // membership. (task-051 seam: ISubjectStandingGrantReader.)
        var standingApplied = false;
        var capped = false;
        var membershipPages = 0;
        var standingIds = new HashSet<Guid>();

        // FR-25 (task 042): the standing grant is LEVEL-BEARING. One read returns both the flag and the
        // subject's sprk_accesspermissiongrant baseline; `Rights` routes it through task 032's single
        // ExternalAccessLevel→AccessRights mapping.
        //
        // 🔴 Rights == None short-circuits the whole term — the membership walk is not even performed.
        // Two reasons: a term that can contribute nothing has no records worth enumerating (NFR-02), and
        // per the owner's 2026-09-10 decision an EMPTY baseline contributes nothing, which must mean the
        // records are ABSENT from the accessible set rather than present with zero rights. AccumulateTerm
        // would have entered them at None, and "present but powerless" is a different — worse — answer
        // than "not accessible": it is exactly the shape that makes a UI render a row the caller cannot
        // act on. See notes/task-042-standing-grant-levels.md §4.
        //
        // Derived-member term — not composed, and the flag not even read, on CIAM (see the plane note above).
        var standingRights = AccessRights.None;
        if (includeDerivedMemberTerms)
        {
            var standing = await ReadContactStandingGrantAsync(contactId, ct).ConfigureAwait(false);
            standingRights = standing.Rights;
        }

        if (standingRights != AccessRights.None)
        {
            // FR-14: same continuation-following fix as the systemuser plane — the pre-fix
            // `options: null` call silently capped a standing-grant contact at 500 records.
            var walk = await WalkMembershipPagesAsync(
                (options, token) => _membership.ResolveByContactAsync(contactId, entityType, options, token),
                entityType,
                $"contact {contactId}",
                ct).ConfigureAwait(false);

            standingIds = walk.Ids;
            capped = walk.Capped;
            membershipPages = walk.Pages;
            standingApplied = true;
        }

        // ── ORG EXPANSION (design §4.5 term 4 / FR-24 + FR-25, task 043) ───────────────────────────
        //
        // A contact derives membership of records that reference — via a REGISTRY-LISTED org-typed
        // lookup — an organization the contact actively belongs to, at THAT ORGANIZATION's
        // standing-grant baseline.
        //
        // Resolved as one walk per DISTINCT baseline. Neither obvious alternative is right:
        //   • one walk per organization costs N queries for information that varies only by baseline,
        //     and FR-25 defines exactly three baselines, so N collapses to at most 3;
        //   • ONE walk for all organizations could credit only a single level, so a record reachable
        //     ONLY through a View Only firm would silently inherit an unrelated Full Access firm's
        //     rights. That over-grant is undetectable downstream — the record ids are identical
        //     either way, and only the level differs.
        // Each walk narrows to org-typed descriptors (OrganizationIdentityTypeOnly) so the
        // always-bound ContactId cannot drag contact-derived records in at an organization's level.
        //
        // Independent of the contact's OWN standing grant: this term is the ORGANIZATION's standing
        // arrangement, so it applies whether or not the contact personally holds one.
        //
        // An ADDITIVE term, so it reads the CONFERRING set only (task 109): a membership ended by date,
        // not yet started, or under an inactive organization derives nothing (owner D-2 part 1, D-10,
        // ISS-026) — while the veto below still treats it as a wall subject. On an unreadable junction
        // the conferring set is empty, so the fault contributes nothing.
        //
        // Derived-member term — on CIAM `activeOrgs` is still unread (null) here, so this never runs there
        // (see the plane note above).
        var orgTerms = new List<(AccessRights Rights, HashSet<Guid> RecordIds)>();
        var orgExpansionApplied = false;
        if (includeDerivedMemberTerms && activeOrgs is { ConferringOrganizationIds.Count: > 0 } expansionOrgs)
        {
            var orgsByRights = new Dictionary<AccessRights, List<Guid>>();
            foreach (var orgId in expansionOrgs.ConferringOrganizationIds.Distinct())
            {
                // The reader refuses Guid.Empty (it is a caller bug there, not a subject). Skipping it
                // here keeps a malformed junction row from turning the whole term into an exception.
                if (orgId == Guid.Empty)
                {
                    continue;
                }

                // STANDING-GATED, deliberately and provisionally. Register B-1 says derived access is
                // "default-on" with Secure as the veto, but no FR assigns a level to a NON-standing
                // derived contribution, and this task is instructed to encode rather than invent one
                // (POML escalation trigger 1). An organization with the flag unset, no baseline, or an
                // unreadable row yields Rights == None and contributes NOTHING — the same fail-closed
                // value task 042 established for the contact plane.
                var orgStanding = await ReadOrganizationStandingGrantAsync(orgId, ct).ConfigureAwait(false);
                var orgRights = orgStanding.Rights;
                if (orgRights == AccessRights.None)
                {
                    continue;
                }

                if (!orgsByRights.TryGetValue(orgRights, out var bucket))
                {
                    orgsByRights[orgRights] = bucket = new List<Guid>();
                }
                bucket.Add(orgId);
            }

            foreach (var (orgRights, orgIds) in orgsByRights)
            {
                // Provenance is set because a term that CAN contribute ran — matching standingApplied
                // above. It stays false when every organization resolved to None, so Sources never
                // claims a term that contributed nothing (task 042 §6.2).
                orgExpansionApplied = true;

                var orgWalk = await WalkMembershipPagesAsync(
                    (options, token) => _membership.ResolveByContactAsync(contactId, entityType, options, token),
                    entityType,
                    $"contact {contactId} via {orgIds.Count} organization(s) at {orgRights}",
                    ct,
                    identityTypes: OrganizationIdentityTypeOnly,
                    organizationIds: orgIds).ConfigureAwait(false);

                orgTerms.Add((orgRights, orgWalk.Ids));
                capped |= orgWalk.Capped;
                membershipPages += orgWalk.Pages;
            }
        }

        // ── FLAGS: ONE batched read over every candidate id (NFR-02) ───────────────────────────────
        var candidates = standingIds
            .Concat(orgTerms.SelectMany(t => t.RecordIds))
            .Concat(grants is null ? Enumerable.Empty<Guid>() : GrantedIdsFor(grants, entityType))
            .ToList();
        // Task 174 (owner round 84; #1442): the EFFECTIVE flags, as on the systemuser plane — a work assignment or project
        // filed under a secure, Limited or Restricted parent is cancelled as its parent is, whatever its own flag reads. The
        // same walk feeds the contact-plane veto's secure-parent lists (#1425).
        //
        // #2845 round 2: the walk, the own-flag read, and the veto's two candidate-only inputs — the subject's organizations
        // (on CIAM, read here only for the veto) and the candidates' referenced organizations — are read CONCURRENTLY. Each
        // under the condition the veto reads it (there are candidates; the subject is this contact, so the veto always needs
        // the referenced organizations unless its organizations are unreadable). The veto awaits them where it used to read
        // them, so a fault lands in the same fail-closed branch. Per id once per request (RequestAccessMemo).
        var ancestryRead = ReadAncestryAsync(entityType, candidates, ct);
        var ownFlagsRead = ReadRootFlagsAsync(entityType, candidates, ct);
        var subjectOrgsRead = activeOrgs is { } alreadyRead
            ? Task.FromResult(alreadyRead)
            : candidates.Count == 0
                ? Task.FromResult(ActiveOrgMemberships.None)
                : ReadActiveOrgMembershipsAsync(contactId, ct);
        var referencedOrgsRead = candidates.Count > 0
            ? ReadReferencedOrganizationsAsync(entityType, candidates, ct)
            : null;
        Observe(ownFlagsRead);
        Observe(subjectOrgsRead);
        if (referencedOrgsRead is not null)
        {
            Observe(referencedOrgsRead);
        }

        var ancestry = await ancestryRead.ConfigureAwait(false);
        var flags = EffectiveRootFlags.Fold(await ownFlagsRead.ConfigureAwait(false), ancestry);
        var isDirectOnly = DirectOnlyPredicate(flags);

        // Term 1 — explicit sprk_externalrecordaccess grants, with direct-only suppression applied BEFORE the
        // max: on a Secure or Limited record only the contact's OWN grant rows contribute (FR-22; Limited
        // since task 138). Shared by both contact sign-ins, so CIAM inherits Limited with no CIAM code.
        if (grants is not null)
        {
            AccumulateTerm(composed, GrantedRightsFor(grants, entityType, isDirectOnly));
        }

        // Term 2 — standing-grant membership. This is a DERIVED-MEMBER term, so a direct-only (Secure or
        // Limited) record suppresses it entirely: the record simply never receives the contribution
        // (structural suppression, per FR-22 — not a post-hoc subtraction that the max would already have
        // absorbed).
        if (standingApplied)
        {
            AccumulateTerm(
                composed,
                standingIds
                    .Where(id => !isDirectOnly(id))
                    .Select(id => KeyValuePair.Create(id, standingRights)));
        }

        // Term 3 — ORG EXPANSION. A DERIVED-MEMBER term, so a direct-only (Secure or Limited) record
        // suppresses it ENTIRELY and STRUCTURALLY: the record never receives the contribution at all
        // (FR-22), exactly as the standing term above — not a post-hoc subtraction, which the max would
        // already have absorbed.
        // This covers every principal kind that can reach the term, which on this plane is the contact.
        foreach (var (orgRights, recordIds) in orgTerms)
        {
            AccumulateTerm(
                composed,
                recordIds
                    .Where(id => !isDirectOnly(id))
                    .Select(id => KeyValuePair.Create(id, orgRights)));
        }

        // ── VETOES, after the max, in order: deny-list (task 039) → Restricted (task 037) ──────────
        // Deny-veto subject = this contact's OWN id + its active organizations (task 039 / FR-23) —
        // the SAME single read the org-expansion term above consumed, so the additive term and the
        // ethical wall can never be computed from two different membership snapshots.
        // NOTHING survives Restricted on either contact plane: a contact principal's every term is
        // contact-sourced, which is precisely FR-21's "denies ALL contact principals regardless of grant
        // source".
        //
        // On CIAM the junction is read here, for the veto alone. With no candidates the veto returns
        // before it would consult the subject, so `None` is never a fail-open there (the systemuser
        // plane's identical gate); with candidates the read happens, and its Unreadable outcome — every
        // fault, query-level included since task 109 — denies every candidate.
        // #2845 round 2: started above, with the flags.
        var subjectOrgs = await subjectOrgsRead.ConfigureAwait(false);

        // A provable denial and an unverifiable candidate are both removed here (fail closed) — task 142 r4 split them
        // only so the WRITE-time check can report the second as a fault.
        var veto = await ResolveDenyVetoAsync(entityType, candidates, contactId, subjectOrgs, ancestry, ct, referencedOrgsRead)
            .ConfigureAwait(false);

        ApplyVetoPipeline(composed, veto.Removed, flags, EmptyRights);

        // Last: no key without Read (task 136 · C2), on both contact sign-ins. Reachable cases: an
        // organization-only grant on a Secure or Limited root, and a matter / work-assignment grant row with no level
        // (owner 2026-09-30: no level = not granted).
        RemoveEntriesWithoutRead(composed);

        _logger.LogInformation(
            "[WF-AUTHZ] Composed accessible set for contact {ContactId} ({Plane} contact plane) on " +
            "{EntityType}: {Count} records (grants: {Grants}, standing-grant membership: {Standing}, org " +
            "expansion: {OrgExpansion} over {OrgTerms} baseline(s), {Pages} membership page(s) total, " +
            "capped: {Capped}).",
            contactId, plane, entityType, composed.Count,
            grantsApplied, standingApplied, orgExpansionApplied, orgTerms.Count, membershipPages, capped);

        return new AccessibleRecordSet
        {
            PrincipalKind = WorkforcePrincipalKind.ContactOnly,
            EntityType = entityType,
            Rights = composed,
            Capped = capped,
            Sources = new AccessibleRecordSetSources(
                SystemUserMembership: false,
                ContactGrants: grantsApplied,
                StandingGrantMembership: standingApplied,
                OrgExpansionMembership: orgExpansionApplied),
        };
    }
}
