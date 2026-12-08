// unified-access-control-r2 task 175 — owner round 84 (2026-10-08), refined by ROUND 87 (2026-10-09, binding): "the parent
// sets a FLOOR; a child may be stricter". A filed work assignment or project inherits the Secure designation and Access
// Permission of what it is filed under (the most restrictive across its parents and the chain) and is never looser than
// that floor. A user may make it STRICTER by hand; that value is the record's OWN and stays when the parent later loosens —
// only INHERITED values follow the parent down. A re-file never loosens a child. Task 174 already makes ENFORCEMENT use
// max(own, ancestors) whatever the stored values say, so a lagging stored value is never a hole; this file keeps the STORED
// values (and every reader of them, and the forms) right.
//
// Component Justification (CLAUDE.md §11):
//   (1) Existing — SecureRootInheritance secures a filed record (one direction); the unsecure endpoint un-secures ONE record
//       a caller names (F3); the 174 walk (ReadSecureParentsAsync) answers what a record's parents give it (the floor); task
//       173's ChildAccessPermissionReconciler keeps the four CHILD tables' display copy equal to their parents'. Nothing
//       records which part of a work assignment's / project's values is its own and which is inherited.
//   (2) Extension — It IS an extension of SecureRootInheritance (a partial of the same class: the ONE owner of "a filed work
//       assignment or project follows its parents", called from the job, the parent's unsecure and the re-file paths —
//       CLAUDE.md §17 "one server-side owner per invariant"). The un-secure step is the unsecure endpoint's own steps
//       (UnsecureInheritedAsync, the ProvisionInheritedAsync precedent). The floor is the 174 walk. The own/inherited record
//       is ONE server-owned column, sprk_accessinheritance (see AccessInheritance for why one column and not one per value).
//   (3) Cost of doing nothing — un-securing a matter leaves its filed work assignments isolated for good; a matter turned
//       Standard leaves its children Restricted and one turned Restricted leaves them Standard for every reader of the stored
//       column (#1478); a re-file would un-secure a record without F3 (verifier F1); and a value a user set on a child would
//       be lost when its parent loosens (round 87 item 2).
//
// Placement (bff-extensions.md; ADR-052): BFF — the transition runs inside the parent's unsecure request and the re-file
// writers, the safety net in the existing SecureRootInheritanceJob (ADR-036: no new job, no timer). No package, endpoint,
// interface or DI registration; one Dataverse column (scripts/Set-AccessInheritanceSchema.ps1).

using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Api.ExternalAccess.Dtos;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Access;

/// <summary>What became of one work assignment or project brought into step with its parents (task 175).</summary>
public enum FollowParentsOutcome
{
    /// <summary>The record does not exist (any more).</summary>
    NotFound,

    /// <summary>Filed under nothing: its values are its own and stay editable (F3 still governs removing its Secure).</summary>
    Parentless,

    /// <summary>
    /// What it is filed under, its own flag or its access record could not be read: nothing was loosened, and it is reported.
    /// Enforcement already treats it as secure and Restricted (task 174, fail closed).
    /// </summary>
    Undetermined,

    /// <summary>Its stored values already equal max(own, floor). Nothing was written but, possibly, its access record.</summary>
    InStep,

    /// <summary>Brought into step by this call.</summary>
    Changed,

    /// <summary>
    /// A step did not complete: the record is left at the MORE restrictive state (still secure, Access Permission not
    /// loosened) and reported; the next call or job run completes it.
    /// </summary>
    Incomplete,
}

/// <summary>What <see cref="SecureRootInheritance.FollowParentsAsync"/> did to one record.</summary>
public sealed record FollowParentsResult(string Table, Guid Id, FollowParentsOutcome Outcome)
{
    /// <summary>The un-secure step ran and completed.</summary>
    public const string Unsecured = "unsecured";

    /// <summary>The un-secure step was refused (a 4xx from the endpoint's steps): it stays secure.</summary>
    public const string Refused = "refused";

    /// <summary>The un-secure step failed (a 5xx): it stays secure (or flagged secure), and the job retries it.</summary>
    public const string Failed = "failed";

    /// <summary><see cref="Unsecured"/>, <see cref="Refused"/> or <see cref="Failed"/> when the un-secure step ran; otherwise null.</summary>
    public string? UnsecureOutcome { get; init; }

    /// <summary>The stored Access Permission before, and the value written (null: not written).</summary>
    public int? PermissionFrom { get; init; }

    public int? PermissionTo { get; init; }

    /// <summary>Whether the record is (still) flagged secure after the call, as far as this call knows.</summary>
    public bool IsSecureAfter { get; init; }

    /// <summary>The record's access record (own vs inherited) was written by this call.</summary>
    public bool MarkerWritten { get; init; }

    /// <summary>The DIRECT parents it follows (empty for a parentless or unread record).</summary>
    public IReadOnlyList<SecureFilingParent> Parents { get; init; } = Array.Empty<SecureFilingParent>();

    public string? ReasonCode { get; init; }

    public string? Detail { get; init; }

    /// <summary>Nothing is left to do for this record.</summary>
    public bool IsComplete => Outcome is FollowParentsOutcome.NotFound or FollowParentsOutcome.Parentless
        or FollowParentsOutcome.InStep or FollowParentsOutcome.Changed;

    /// <summary>The call changed an effective value (what is filed below it may follow).</summary>
    public bool WroteAnything => PermissionTo is not null || UnsecureOutcome == Unsecured;
}

/// <summary>
/// A parent's un-secure carried down to everything filed below it (task 175): what was filed (top-down), what each record's
/// follow did, and how many were left to the job (the bound, or a chain deeper than <see cref="SecureRootInheritance.MaxFilingDepth"/>).
/// </summary>
public sealed record FiledCascadePass(
    bool Unreadable, IReadOnlyList<FiledRootRef> Filed, IReadOnlyList<FollowParentsResult> Results, int Deferred)
{
    /// <summary>The records filed below that are (still) flagged secure after the pass, provably filed (a confirmed filing).</summary>
    public IReadOnlyList<FiledRootRef> StillSecure => Filed
        .Where(f => f.Confirmed)
        .Where(f => Results.FirstOrDefault(r => r.Id == f.Id && string.Equals(r.Table, f.Table, StringComparison.OrdinalIgnoreCase))
            is { } r ? r.IsSecureAfter : f.FlaggedSecure)
        .ToList();
}

/// <summary>
/// Task 175 fix round 3 (K1): what a parent's un-secure recorded below it first — <see cref="NotRecorded"/>: records with no
/// access record left unrecorded (past the cap, or not written); null when the records below could not all be read.
/// </summary>
public sealed record RecordBelowResult(int Recorded, int? NotRecorded);

/// <summary>
/// Owner decision 2026-10-29 ("records are not owned by named users; they are owned by business units/teams; the family
/// members have the same ownership"): what the follow-parents pass's root-owner step planned or wrote this run. Report-only
/// unless <c>SecureRoot:Inheritance:RootOwnerWritesEnabled</c> AND <c>SecureChild:Reconciliation:OrdinaryMovesWritesEnabled</c>
/// are <c>true</c> (and the recent-changes emergency stop is not set). <see cref="Changes"/> holds up to 200 lines: table, id, from (owner type, unit), to (team, unit), and planned /
/// written / refused / reported with the reason. The cross-unit and grant counts are of the roots planned or re-owned (no
/// ids). The step changes neither a root's container column nor its grants, but a cross-unit re-own moves where the root's
/// documents are expected (they follow its owning unit), which the ordinary-moves pass acts on.
/// </summary>
public sealed record FollowParentsRootOwners
{
    public bool WritesEnabled { get; init; }
    public int Planned { get; init; }
    public int Written { get; init; }
    public int Refused { get; init; }
    public int Reported { get; init; }
    public int Deferred { get; init; }

    /// <summary>Fix round (A-F1): roots planned or re-owned into ANOTHER business unit. The root's own container column is
    /// not changed, but its documents' expected container follows its owning unit: the ordinary-moves pass moves them.</summary>
    public int CrossUnit { get; init; }

    /// <summary>Fix round (B-F2): roots whose family owner was resolved this run (at most
    /// <c>SecureRootInheritance.MaxRootResolvesPerRun</c>).</summary>
    public int Resolved { get; init; }
    public int WithGrants { get; init; }
    public int GrantsUnread { get; init; }
    public IReadOnlyList<object> Changes { get; init; } = Array.Empty<object>();

    /// <summary>Task 195 (report only): projects linked to a matter through the Project ↔ Matter N:N
    /// (<c>sprk_project_sprk_matter</c>) that have no regarding pair, so no filing. Null when the census could not be
    /// read this run (a problem line says why).</summary>
    public int? ProjectsWithMatterLinkButNoPair { get; init; }

    /// <summary>Task 195 (report only): projects whose regarding pair names a matter with which they have no N:N row.
    /// Null when the census could not be read this run (a problem line says why).</summary>
    public int? ProjectsWhosePairMatterHasNoLink { get; init; }

    /// <summary>Task 195 (report only): projects with a regarding id whose record type is missing or not in the ADR-024
    /// catalog, so the census cannot tell what they are filed under (a problem line names the count). Null when the census
    /// could not be read this run.</summary>
    public int? ProjectsWhosePairTypeIsUnknown { get; init; }

    /// <summary>Fix round (B-F2): the last root this run reached when a bound stopped it — the next run continues after it
    /// (and wraps round); null when the run reached every root.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public (string Table, Guid Id)? Cursor { get; init; }

    /// <summary><see cref="Cursor"/> as "table:id" for the job's ResultJson.</summary>
    public string? ResumeAfter => Cursor is { } c ? $"{c.Table}:{c.Id:D}" : null;
}

/// <summary>One run of the job's follow-parents pass (task 175).</summary>
public sealed record FollowParentsPass
{
    public int Listed { get; init; }
    public int Parentless { get; init; }
    public int InStep { get; init; }
    public int Unsecured { get; init; }
    public int PermissionsChanged { get; init; }
    public int MarkersWritten { get; init; }

    /// <summary>Records a user changed between this run's read and its write: nothing was written; the next run decides them.</summary>
    public int Conflicts { get; init; }
    public int Undetermined { get; init; }
    public int NotCompleted { get; init; }
    public int Deferred { get; init; }

    /// <summary>The last record the un-secure bound stopped after (the next run continues after it); null when none was deferred.</summary>
    public (string Table, Guid Id)? UnsecureResumeAfter { get; init; }

    /// <summary>Up to 50 "table:id: reason" lines for records not brought into step.</summary>
    public IReadOnlyList<string> Problems { get; init; } = Array.Empty<string>();

    /// <summary>Up to 200 changes: table, id, what changed.</summary>
    public IReadOnlyList<object> Changes { get; init; } = Array.Empty<object>();

    /// <summary>
    /// Task 175 fix round 2: why no access record could be trusted in this run (the column is not field-secured, K2; or the
    /// BFF's read of it is not proven while records read empty, F1) — the run fails; null when they were trusted.
    /// </summary>
    public string? Untrusted { get; init; }

    /// <summary>Owner decision 2026-10-29: the root-owner step of this run (a filed root follows its family's owner).</summary>
    public FollowParentsRootOwners RootOwners { get; init; } = new();

    /// <summary>
    /// Nothing is left that a run can do. Undetermined records are reported, not counted here (task 173's precedent): a record
    /// whose filing cannot be decided is left at its current state, which enforcement already treats as secure and Restricted
    /// (task 174, fail closed); counting it would keep the job failed on every run for one bad row.
    /// </summary>
    public bool IsComplete => NotCompleted == 0 && Deferred == 0;
}

/// <summary>
/// Task 175 (rounds 84 / 87): the refusal for a change that would make a work assignment or project LOOSER than the floor its
/// parents set — removing a Secure designation that comes from a secure parent, or an Access Permission below the parents'.
/// Tightening is never refused. One code for every surface that refuses it: <c>/unsecure-project</c> and a BFF write of
/// <c>sprk_accesspermission</c> (<see cref="SecureRootInheritance.CheckRefileAsync"/>). A generic write of <c>sprk_issecure</c>
/// is refused outright (<see cref="SecureFlagReasonCode"/>, fix round 2).
/// </summary>
public static class AccessFollowsParent
{
    /// <summary>The named 409 reason code.</summary>
    public const string ReasonCode = "sdap.access.access_follows_parent";

    /// <summary>
    /// Task 175 fix round 2 (K3): a caller-supplied write of <c>sprk_issecure</c> on a work assignment or project through a
    /// generic BFF writer (the chat / playbook update and create tools, the output orchestrator, the field-mapping push, the
    /// Office create) is refused: only the transition endpoints (<c>/provision-project</c>, <c>/unsecure-project</c>, with
    /// F3 and their isolation steps) and the cascade set it.
    /// </summary>
    public const string SecureFlagReasonCode = "sdap.access.secure_flag_transition_only";

    /// <summary>The secure flag's column.</summary>
    internal const string SecureFlagColumn = "sprk_issecure";

    /// <summary>True when a write key names <c>sprk_issecure</c> (any spelling a BFF writer uses).</summary>
    internal static bool NamesSecureFlag(IEnumerable<KeyValuePair<string, object?>> writes) =>
        writes.Any(w => string.Equals(SecureRootInheritance.NormalizeColumn(w.Key), SecureFlagColumn, StringComparison.OrdinalIgnoreCase));

    /// <summary>The columns whose floor a record's parents set (round 87).</summary>
    internal static readonly IReadOnlySet<string> LockedColumns =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sprk_accesspermission", "sprk_issecure" };

    /// <summary>"the matter 'X'" (or "the project 'Y'"), with "and N other(s)" when it has several parents.</summary>
    internal static string Describe(IReadOnlyList<SecureFilingParent> parents)
    {
        if (parents.Count == 0)
            return "the record it is filed under";
        var first = parents[0];
        var noun = SecureRootInheritance.WireTokenFor(first.Table) == "matter" ? "matter" : "project";
        var text = $"the {noun} '{first.Name ?? first.Id.ToString()}'";
        return parents.Count == 1 ? text : $"{text} and {parents.Count - 1} other record(s)";
    }

    /// <summary>The 409 ProblemDetails for removing a Secure designation the parents give, naming the first such parent.</summary>
    internal static IResult SecureFloorProblem(string recordLabel, IReadOnlyList<SecureFilingParent> secureParents, string traceId)
    {
        var first = secureParents[0];
        var label = recordLabel.ToLowerInvariant();
        return Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "Conflict",
            detail: $"This {label} is filed under {Describe(secureParents)}, which is secure, so its secure designation comes " +
                    $"from there and cannot be removed on the {label}. Remove it there, or file the {label} somewhere else. " +
                    "Nothing was changed.",
            extensions: new Dictionary<string, object?>
            {
                ["traceId"] = traceId,
                ["reasonCode"] = ReasonCode,
                ["parentRecordType"] = SecureRootInheritance.WireTokenFor(first.Table),
                ["parentRecordId"] = first.Id,
                ["parentName"] = first.Name,
            });
    }
}

/// <summary>
/// Task 175 (owner round 87): what a filed work assignment's or project's STORED Secure flag and Access Permission were last
/// derived from — the column <see cref="Column"/>, written only by the BFF (never on a form).
/// </summary>
/// <remarks>
/// <para><b>Why one record, and these five facts.</b> Round 87 needs, per record, which part of each value is the record's OWN
/// (set on it by a user — it stays when the parent loosens) and which is INHERITED (it follows the parent down). A per-value
/// "own" marker alone cannot tell, from the stored values, a user's edit from a parent's change (a stored Restricted above a
/// Standard floor is either "the parent just loosened" or "a user just tightened it"), nor a re-file from a parent loosening
/// (verifier F1's class). So the record also keeps the floor the stored values were derived from and the parents it came
/// from: a stored value that differs from max(own, last floor) is a user's edit (classified against the last AND the live
/// floor, <see cref="OwnPermissionOf"/>); a parent set that differs is a re-file (which
/// never loosens); a floor that moved with the same parents is the parent's change (inherited values follow it, both ways).
/// One versioned JSON column (the relocation ledger's precedent, <c>sprk_relocationpending</c>) instead of five columns.</para>
/// <para><b>On <c>sprk_document</c> (task 189, D7 T7a).</b> The same record carries a document's own narrowing. The rule is
/// <see cref="InheritedAccessPermission.DecideDocument"/>, and it differs from the work assignment and project rule in
/// three ways:</para>
/// <list type="bullet">
/// <item>The floor is the task 173 value (the tops of the filing), and the Secure fields are always false.</item>
/// <item>A re-file follows the new parents.</item>
/// <item>The column is NOT field-secured there. The stored value is max(own, inherited), and the inherited part is
/// recomputed from the parents and never read from the record. So an edit of the value or of the record can only remove the
/// user's own narrowing (any user with Write may, D7) or add one; it can never take the document below its parents' live
/// value.</item>
/// </list>
/// <para><b>No record (existing rows): the backfill rule</b> — a value equal to the current floor is inherited; a value
/// stricter than it is set on the record. Applied the first time the job (or an inline follow) sees the row, and written.</para>
/// <para><b>Provisional (owner round 122).</b> <see cref="OwnProvisional"/> marks the one own narrowing that is not a
/// person's: the Restricted an email-derived document is saved with when its email cannot be identified
/// (<see cref="OwnNarrowingUntilEmailIdentified"/>). Once the document is linked to a communication, that narrowing counts
/// as no own value, so the document follows its communication (<see cref="OwnPermissionOf(int, int?, AccessInheritance?, int, bool, out bool)"/>).
/// The field is not part of the record's version: a record without it is not provisional, and a BFF that predates it
/// ignores it and keeps the Restricted.</para>
/// </remarks>
internal sealed record AccessInheritance(
    IReadOnlyList<string> Parents, bool FloorSecure, int FloorPermission, bool OwnSecure, int? OwnPermission)
{
    /// <summary>
    /// Owner round 122: the own narrowing is the save-time Restricted of an email-derived document whose email could not be
    /// identified. It is released (counts as no own value) once the document is linked to a communication, and dropped by
    /// any other change of the own value. Set ONLY by <see cref="OwnNarrowingUntilEmailIdentified"/> and read back by
    /// <see cref="Parse"/>: the setter is private, and <c>AccessInheritanceProvisionalMarkerGuardTests</c> refuses any other
    /// assignment. A later record keeps it only through <see cref="KeepingProvisionalWith"/>: every <c>with</c> drops it
    /// (the copy constructor below).
    /// </summary>
    internal bool OwnProvisional { get; private init; }

    /// <summary>
    /// spaarke-intake-pipeline-r1 task 021b (uac-r2's release shape, point 1): the own narrowing is the SYSTEM hold an intake
    /// harness puts on its outputs until the request's Return (<c>NdaIntakeHarness.RestrictUntilReturn</c>), not one a person
    /// chose. Everywhere but the Return release it is a plain own narrowing: <see cref="OwnPermissionOf(int, int?, AccessInheritance?, int, bool, out bool)"/>
    /// ignores it, so the reconciler keeps the Restricted as max(own, inherited). The Return release
    /// (<c>CoreAncestorResolver.PlanReturnReleaseAsync</c>) lifts the narrowing only while this marker is still on the row and the
    /// stored value is untouched; a narrowing a person set (no marker) stays (round 87). Set ONLY by
    /// <see cref="OwnNarrowingUntilReturn"/> and read back by <see cref="Parse"/> (<c>AccessInheritanceUntilReturnMarkerGuardTests</c>);
    /// a later record keeps it only through <see cref="KeepingUntilReturnWith"/>, and every <c>with</c> drops it.
    /// </summary>
    internal bool OwnUntilReturn { get; private init; }

    /// <summary>
    /// Round 122 fix round 1 (K3): the copy constructor every <c>record with { … }</c> runs. It copies the facts and DROPS
    /// <see cref="OwnProvisional"/>, so a <c>with</c> can never carry the marker by accident; <see cref="KeepingProvisionalWith"/>
    /// sets it again, explicitly. Task 021b: it drops <see cref="OwnUntilReturn"/> the same way.
    /// </summary>
    private AccessInheritance(AccessInheritance original)
    {
        ArgumentNullException.ThrowIfNull(original);
        Parents = original.Parents;
        FloorSecure = original.FloorSecure;
        FloorPermission = original.FloorPermission;
        OwnSecure = original.OwnSecure;
        OwnPermission = original.OwnPermission;
        // OwnProvisional and OwnUntilReturn are deliberately not copied.
    }

    /// <summary>The column (Multiple lines of text) on <c>sprk_workassignment</c> and <c>sprk_project</c> (field-secured), and on
    /// <c>sprk_document</c> (task 189; not secured, see the remarks).</summary>
    internal const string Column = "sprk_accessinheritance";

    /// <summary>
    /// Task 175 fix round (verifier F1-1): a caller-supplied write that names <see cref="Column"/> — the record of what is
    /// the record's own and what is inherited — is refused by every BFF writer (<see cref="SecureRootInheritance.CheckRefileAsync"/>,
    /// <see cref="SecureRootInheritance.PlanCreateAsync"/>). Only the cascade writes it; Dataverse field-level security keeps
    /// users from writing it directly (<c>scripts/Set-AccessInheritanceSchema.ps1</c>).
    /// </summary>
    internal const string ServerOnlyReasonCode = "sdap.access.access_record_server_only";

    /// <summary>True when a write key names the column (any spelling a BFF writer uses).</summary>
    internal static bool IsNamedIn(IEnumerable<KeyValuePair<string, object?>> writes) =>
        writes.Any(w => string.Equals(SecureRootInheritance.NormalizeColumn(w.Key), Column, StringComparison.OrdinalIgnoreCase));

    private const int Version = 1;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>
    /// The stored shape. Owner round 122: <c>ownProvisional</c> is written only when true, so every other record's text is
    /// unchanged; a record without it reads as not provisional. The version stays 1 (why: <see cref="Parse"/>).
    /// </summary>
    private sealed record Stored(
        int V, IReadOnlyList<string>? Parents, bool FloorSecure, int FloorPermission, bool OwnSecure, int? OwnPermission,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool OwnProvisional,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool OwnUntilReturn = false);

    /// <summary>The column's text. Task 021b: <c>ownUntilReturn</c> is written only when true, as <c>ownProvisional</c> is.</summary>
    internal string Serialize() =>
        JsonSerializer.Serialize(
            new Stored(Version, Parents, FloorSecure, FloorPermission, OwnSecure, OwnPermission, OwnProvisional, OwnUntilReturn), Json);

    /// <summary>The record in <paramref name="text"/>: <c>(null, false)</c> when there is none yet, <c>(null, true)</c> when it
    /// cannot be read (never guessed at — the caller loosens nothing).</summary>
    /// <remarks>
    /// Owner round 122: the provisional marker does not change the version. A BFF that predates it parses a provisional
    /// record as an ordinary own Restricted (System.Text.Json skips an unknown property), which keeps the document
    /// Restricted: it fails closed. A record of any other version, or one whose marker is not a JSON boolean, is unreadable
    /// here, so its document is only ever raised, never lowered (<see cref="InheritedAccessPermission.DecideDocumentRaiseOnly"/>).
    /// </remarks>
    internal static (AccessInheritance? Value, bool Unreadable) Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return (null, false);
        try
        {
            var stored = JsonSerializer.Deserialize<Stored>(text, Json);
            if (stored is null || stored.V != Version || stored.Parents is null
                || SecureRootInheritance.RankOf(stored.FloorPermission) < 0
                || (stored.OwnPermission is { } own && SecureRootInheritance.RankOf(own) < 0))
                return (null, true);

            // Task 021b: the until-return marker exists only on an own Restricted, never with the provisional one (its factory
            // writes exactly that). Any other shape was not written by the BFF: unreadable, so the row is only ever raised.
            if (stored.OwnUntilReturn
                && (stored.OwnProvisional || stored.OwnPermission != InheritedAccessPermission.Restricted))
                return (null, true);
            return (new AccessInheritance(stored.Parents, stored.FloorSecure, stored.FloorPermission, stored.OwnSecure,
                stored.OwnPermission)
            { OwnProvisional = stored.OwnProvisional, OwnUntilReturn = stored.OwnUntilReturn }, false);
        }
        catch (JsonException)
        {
            return (null, true);
        }
    }

    /// <summary>Same facts (the parent list compared as a set), including the provisional marker (owner round 122) and the
    /// until-return marker (task 021b).</summary>
    internal bool SameAs(AccessInheritance? other) =>
        other is not null && FloorSecure == other.FloorSecure && FloorPermission == other.FloorPermission
        && OwnSecure == other.OwnSecure && OwnPermission == other.OwnPermission && OwnProvisional == other.OwnProvisional
        && OwnUntilReturn == other.OwnUntilReturn
        && new HashSet<string>(Parents, StringComparer.OrdinalIgnoreCase).SetEquals(other.Parents);

    /// <summary>
    /// The record's OWN Access Permission, read from a stored value against its access record (owner round 87). This is the
    /// ONE copy of the rule: <see cref="SecureRootInheritance.Decide"/> (task 175) and the document rule
    /// <see cref="InheritedAccessPermission.DecideDocument"/> (task 189) both call it.
    /// </summary>
    /// <remarks>
    /// <para><b>With a record.</b> A stored value equal to max(own, last floor) is unchanged since the record was written: the
    /// own value stands, and the inherited part follows the LIVE floor (<paramref name="floorRank"/>) both ways. Any other
    /// stored value was set outside the inherited-value writers: a user's edit, or a BFF writer's own narrowing.</para>
    /// <list type="bullet">
    /// <item>An edit stricter than the last floor OR the live one is the record's own. Comparing it with the last floor alone
    /// (the rule before the task 189 fix round) put back a user's Limited set after a Restricted parent widened to Standard,
    /// and the record went to Standard (the "K1 variant").</item>
    /// <item>An edit at or below both floors is put back to the live floor. The own value is cleared (a user with Write removes
    /// an own narrowing, D7 D3), unless it is no looser than the edit. That case is task 175's own write: it stores the
    /// value first and its record last, so a record write that fails after it followed a lower floor leaves exactly
    /// max(own, live floor) there.</item>
    /// </list>
    /// <para><b>Without one</b> (existing rows), the backfill rule applies: a value stricter than the current floor is own;
    /// one equal to it is inherited. A re-file is the caller's to handle (task 175's rule; documents follow their new
    /// parents).</para>
    /// <para>This overload never releases a provisional narrowing (owner round 122): work assignments and projects never
    /// carry one.</para>
    /// </remarks>
    internal static int? OwnPermissionOf(int storedRank, int? storedPermission, AccessInheritance? record, int floorRank) =>
        OwnPermissionOf(storedRank, storedPermission, record, floorRank, communicationLinked: false, out _);

    /// <summary>
    /// <see cref="OwnPermissionOf(int, int?, AccessInheritance?, int)"/> with owner round 122's release: THE one place a
    /// provisional own narrowing (<see cref="OwnProvisional"/>) is released.
    /// </summary>
    /// <remarks>
    /// <para><b>The release.</b> While the stored value is unchanged since the record was written, a provisional own
    /// narrowing counts as NO own value when <paramref name="communicationLinked"/> is true, so the value follows the live
    /// floor (which, once the document is linked, is its communication's tops). Otherwise it stands and stays provisional
    /// (<paramref name="stillProvisional"/>).</para>
    /// <para><b>Hand edits keep round 87.</b> A stored value that differs is set outside the writers and is classified as
    /// above: whatever it becomes, it is never provisional again, so a Restricted a user sets stays Restricted after the
    /// document is linked.</para>
    /// </remarks>
    /// <param name="communicationLinked">The communication walk found a link: the document's own
    /// <c>sprk_relatedcommunication</c>, or the first one up its <c>sprk_parentdocument</c> chain within
    /// <c>ExternalDocumentNarrowing.MaxHops</c> (<c>ExternalDocumentNarrowing.FindCommunicationLinksAsync</c>). False for a
    /// cycle, a longer chain, an unreadable step, or when the walk was not made.</param>
    /// <param name="stillProvisional">True when the returned own value is the record's provisional narrowing, unreleased
    /// and untouched: the next record keeps the marker (<see cref="KeepingProvisionalWith"/>).</param>
    internal static int? OwnPermissionOf(
        int storedRank, int? storedPermission, AccessInheritance? record, int floorRank, bool communicationLinked,
        out bool stillProvisional)
    {
        stillProvisional = false;
        if (record is null)
            return storedRank > floorRank ? storedPermission : null;

        var own = record.OwnPermission;
        var ownRank = SecureRootInheritance.RankOf(own);
        var lastFloorRank = SecureRootInheritance.RankOf(record.FloorPermission);
        if (storedRank == Math.Max(ownRank, lastFloorRank))
        {
            if (record.OwnProvisional)
            {
                if (communicationLinked)
                    return null; // round 122: linked, so the save-time Restricted gives way to the communication's tops
                stillProvisional = true;
            }

            return own;
        }

        if (storedRank > Math.Min(lastFloorRank, floorRank))
            return storedPermission;
        return ownRank <= storedRank ? own : null;
    }

    /// <summary>
    /// Task 189 (D7 T7a): the record a BFF writer stores BESIDE an own narrowing it sets on a document, in the same payload.
    /// Its first user is word-add-in-r1 T8's fallback Restricted for an email it cannot identify. Without this record, a
    /// narrowing that equals the parents' value reads as inherited and follows them when they widen. The reconciler fills in
    /// the real parents and floor on its next run, and keeps the own value.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="permission"/> is not Limited or Restricted.</exception>
    internal static AccessInheritance OwnNarrowing(int permission) =>
        SecureRootInheritance.RankOf(permission) > 0
            ? new AccessInheritance(Array.Empty<string>(), false, InheritedAccessPermission.Standard, false, permission)
            : throw new ArgumentOutOfRangeException(nameof(permission), permission, "An own narrowing is Limited or Restricted.");

    /// <summary>
    /// Owner round 122: <see cref="OwnNarrowing"/> marked <see cref="OwnProvisional"/>: the Restricted an email-derived
    /// document is created with when its email cannot be identified. It holds until the document is linked to a
    /// communication; then the reconciler releases it and the document follows the communication. The ONE setter of the
    /// marker, called only by <c>OfficeDocumentPersistence.ApplyEmailCommunicationOutcome</c>
    /// (<c>AccessInheritanceProvisionalMarkerGuardTests</c>).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="permission"/> is not Restricted.</exception>
    internal static AccessInheritance OwnNarrowingUntilEmailIdentified(int permission)
    {
        if (permission != InheritedAccessPermission.Restricted)
            throw new ArgumentOutOfRangeException(nameof(permission), permission, "The save-time narrowing is Restricted.");
        return new AccessInheritance(Array.Empty<string>(), false, InheritedAccessPermission.Standard, false, permission)
        {
            OwnProvisional = true,
        };
    }

    /// <summary>
    /// Owner round 122: <paramref name="facts"/> with this record's <see cref="OwnProvisional"/> kept. The one way a later
    /// record carries the marker: the document rule calls it only while <see cref="OwnPermissionOf(int, int?, AccessInheritance?, int, bool, out bool)"/>
    /// says the provisional narrowing still stands untouched. It sets the marker explicitly (fix round 1, K3): a <c>with</c>
    /// would drop it. Fix round 2 (K3): it keeps the marker only when <paramref name="facts"/> carry the SAME own value as
    /// this record; a different own value is not the provisional narrowing, so the record returned has no marker.
    /// </summary>
    internal AccessInheritance KeepingProvisionalWith(AccessInheritance facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return new AccessInheritance(facts.Parents, facts.FloorSecure, facts.FloorPermission, facts.OwnSecure, facts.OwnPermission)
        {
            OwnProvisional = OwnProvisional && facts.OwnPermission == OwnPermission,
        };
    }

    /// <summary>
    /// spaarke-intake-pipeline-r1 task 021b: <see cref="OwnNarrowing"/> of Restricted marked <see cref="OwnUntilReturn"/>: the
    /// system hold an intake harness puts on each output it files, lifted only by the request's Return release
    /// (<c>CoreAncestorResolver.PlanReturnReleaseAsync</c>). The ONE setter of the marker, called only by
    /// <c>NdaIntakeHarness.RestrictUntilReturn</c> (<c>AccessInheritanceUntilReturnMarkerGuardTests</c>).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="permission"/> is not Restricted.</exception>
    internal static AccessInheritance OwnNarrowingUntilReturn(int permission)
    {
        if (permission != InheritedAccessPermission.Restricted)
            throw new ArgumentOutOfRangeException(nameof(permission), permission, "The until-return hold is Restricted.");
        return new AccessInheritance(Array.Empty<string>(), false, InheritedAccessPermission.Standard, false, permission)
        {
            OwnUntilReturn = true,
        };
    }

    /// <summary>
    /// Task 021b: <paramref name="facts"/> with this record's <see cref="OwnUntilReturn"/> kept, as
    /// <see cref="KeepingProvisionalWith"/> keeps the provisional marker. The document rule calls it only while the stored value is
    /// untouched since this record was written, and the marker is kept only when <paramref name="facts"/> carry the SAME own value.
    /// </summary>
    internal AccessInheritance KeepingUntilReturnWith(AccessInheritance facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return new AccessInheritance(facts.Parents, facts.FloorSecure, facts.FloorPermission, facts.OwnSecure, facts.OwnPermission)
        {
            OwnUntilReturn = OwnUntilReturn && facts.OwnPermission == OwnPermission,
        };
    }

    /// <summary>
    /// Task 021b: this record with its own narrowing removed (no own value, no marker), the same parents and last floor. The
    /// input of the Return release's decision (uac-r2 point 2): "<c>DecideDocument</c> on the record with the own narrowing removed".
    /// </summary>
    internal AccessInheritance WithoutOwnNarrowing() =>
        new(Parents, FloorSecure, FloorPermission, OwnSecure: false, OwnPermission: null);
}

/// <summary>
/// The pure decision for one record (task 175, round 87): its targets and its new access record. See
/// <see cref="SecureRootInheritance.Decide"/>.
/// </summary>
internal sealed record FollowDecision
{
    /// <summary>Parentless / Undetermined: no value is changed (a parentless record may still have its record written).</summary>
    public FollowParentsOutcome? Stop { get; init; }

    public string? ReasonCode { get; init; }
    public string? Detail { get; init; }

    public bool TargetSecure { get; init; }
    public int TargetPermission { get; init; }

    /// <summary>The stored Access Permission is below the target: written FIRST.</summary>
    public bool Tighten { get; init; }

    /// <summary>The stored flag is secure and the target is not: the un-secure step.</summary>
    public bool Unsecure { get; init; }

    /// <summary>The stored Access Permission is above the target: written only after an un-secure completed.</summary>
    public bool Loosen { get; init; }

    public AccessInheritance? Marker { get; init; }

    /// <summary>The access record differs from the stored one (or there is none yet).</summary>
    public bool MarkerChanged { get; init; }

    public IReadOnlyList<FilingParentState> Parents { get; init; } = Array.Empty<FilingParentState>();

    /// <summary>Any write would be made.</summary>
    public bool NeedsWrite => Tighten || Unsecure || Loosen || MarkerChanged;
}

public sealed partial class SecureRootInheritance
{
    /// <summary>Records the parent's unsecure carries down in its own request; the rest are the job's (≤ 5 minutes).</summary>
    internal const int MaxInlineCascade = 50;

    private const int FiledListPageSize = 5000;
    private const int FiledListMaxPages = 20;
    private const int MaxProblemLines = 50;
    private const int MaxChangeLines = 200;

    /// <summary>The access record could not be read (task 175): nothing is loosened until it can be.</summary>
    internal const string ReasonMarkerUnreadable = "sdap.inherit.access_record_unreadable";

    /// <summary>The record holds an Access Permission that is not Standard, Limited or Restricted (task 175), or since #3705 a
    /// record it is filed under does: left as it is.</summary>
    internal const string ReasonPermissionUnknown = "sdap.inherit.permission_unknown";

    /// <summary>The Access Permission could not be written (task 175): left as it was, reported, retried.</summary>
    internal const string ReasonPermissionNotWritten = "sdap.inherit.permission_not_written";

    /// <summary>The access record could not be written (task 175): reported; the next run reads the previous one.</summary>
    internal const string ReasonMarkerNotWritten = "sdap.inherit.access_record_not_written";

    /// <summary>
    /// The column changed between the read this decision was made on and the write (task 175, verifier c): a user's edit is
    /// never overwritten; nothing is written and the next run decides again.
    /// </summary>
    internal const string ReasonChangedConcurrently = "sdap.inherit.changed_concurrently";

    /// <summary>
    /// The access record was written but reads back EMPTY (task 175 fix round, verifier F1-1): field-level security hides
    /// <c>sprk_accessinheritance</c> from the BFF (it can write it but not read it). Nothing is loosened — every record then
    /// reads as "no record yet", and the backfill rule only ever raises — and the run fails naming it, so the profile is
    /// fixed (<c>scripts/Set-AccessInheritanceSchema.ps1 -Verify</c>); the rest of the pass writes no further access record.
    /// </summary>
    internal const string ReasonMarkerHidden = "sdap.inherit.access_record_hidden";

    /// <summary>
    /// <c>sprk_accessinheritance</c> is NOT field-secured (or its metadata cannot be read) — task 175 fix round 2, K2: a user
    /// could have written any record, so none is trusted; every record is undetermined (nothing loosened, nothing written) and
    /// the run fails until <c>scripts/Set-AccessInheritanceSchema.ps1 -Apply</c> secures it.
    /// </summary>
    internal const string ReasonAccessRecordUnsecured = "sdap.inherit.access_record_not_secured";

    /// <summary>The record's own <c>sprk_issecure</c> is EMPTY (task 175): neither secured nor un-secured on a guess.</summary>
    internal const string ReasonOwnFlagEmpty = "sdap.inherit.own_flag_empty";

    /// <summary>No owner could be resolved for the un-secured record (task 175): it stays secure.</summary>
    internal const string ReasonCascadeOwnerUnresolved = "sdap.inherit.unsecure_owner_unresolved";

    /// <summary>
    /// What <paramref name="table"/> <paramref name="recordId"/> is filed under DIRECTLY, with the effective Secure flag and
    /// Access Permission arriving through each (the floor, <see cref="SecureParentsAnswer.DirectParents"/>), at every level
    /// (<see cref="MaxFilingDepth"/>). A matter files under nothing.
    /// </summary>
    public Task<SecureParentsAnswer> FindFilingParentsAsync(string table, Guid recordId, CancellationToken ct) =>
        ReadSecureParentsAsync(_dataverse, _logger, table, recordId, ct, _recordTypes, MaxFilingDepth);

    /// <summary>
    /// <see cref="FindSecureParentsAsync(string, Guid, CancellationToken)"/> up to <paramref name="maxDepth"/> levels
    /// (<see cref="MaxFilingDepth"/>: every ancestor, task 174's effective rule — a record is secure if ANY ancestor is).
    /// </summary>
    public Task<SecureParentsAnswer> FindSecureParentsAsync(string table, Guid recordId, CancellationToken ct, int maxDepth) =>
        ReadSecureParentsAsync(_dataverse, _logger, table, recordId, ct, _recordTypes, maxDepth);

    /// <summary>
    /// #1478: whether <paramref name="table"/> <paramref name="recordId"/> is Restricted through what it is filed under
    /// (<see cref="EffectiveRootFlags.RestrictedThroughFilingAsync"/> over this class's reader); <c>null</c> when that could
    /// not be read.
    /// </summary>
    public Task<bool?> IsRestrictedThroughFilingAsync(string table, Guid recordId, CancellationToken ct) =>
        EffectiveRootFlags.RestrictedThroughFilingAsync(_dataverse, _logger, table, recordId, ct);

    /// <summary>The Access Permission option for a rank (Restricted 2 / Limited 1 / Standard 0).</summary>
    internal static int PermissionOf(int rank) => rank switch
    {
        2 => InheritedAccessPermission.Restricted,
        1 => InheritedAccessPermission.Limited,
        _ => InheritedAccessPermission.Standard,
    };

    /// <summary>An Access Permission's rank; null is Standard; an unknown option is -1 (never ranked by guess).</summary>
    internal static int RankOf(int? value) => value switch
    {
        null or InheritedAccessPermission.Standard => 0,
        InheritedAccessPermission.Limited => 1,
        InheritedAccessPermission.Restricted => 2,
        _ => -1,
    };

    /// <summary>The floor a record's parents set: secure if any ancestor is, and the most restrictive rank through them.</summary>
    internal static (bool Secure, int Rank) FloorOf(SecureParentsAnswer ancestry) =>
        (ancestry.HasSecureParent, ancestry.DirectParents.Select(p => p.EffectiveRank).DefaultIfEmpty(0).Max());

    /// <summary>"table:id" for the access record's parent list.</summary>
    private static string ParentKey(SecureFilingParent parent) => $"{parent.Table.Trim().ToLowerInvariant()}:{parent.Id:D}";

    /// <summary>
    /// The round-87 decision for ONE record, pure: its stored values, its access record and what its parents give it.
    /// </summary>
    /// <remarks>
    /// <para><b>Own and inherited.</b> With an access record: a stored value that differs from max(own, last floor) is a
    /// user's edit (a flag set by Make Secure, or cleared by an F3 unsecure; an Access Permission chosen on the form) — it
    /// becomes the record's own when it is stricter than the last or the live floor; otherwise it is put back to the live
    /// floor (<see cref="AccessInheritance.OwnPermissionOf"/>, the one copy of the Access Permission rule). A flag that turned secure while the floor is secure is the floor's (the securing loop), not an own act. Without
    /// one (existing rows): the backfill rule — a value stricter than the current floor is own, one equal to it inherited.</para>
    /// <para><b>A re-file never loosens</b> (round 87 item 5, verifier F1): when the parents differ from the record's, whatever
    /// the stored values hold beyond the NEW floor becomes the record's own.</para>
    /// <para><b>Targets:</b> Secure = own OR floor; Access Permission = max(own, floor). So when the parents loosen (same
    /// parents, a lower floor) only the inherited part follows them down; an own value stays.</para>
    /// <para><b>An empty record never loosens anything</b> (task 175 fix round, verifier F1-1): the backfill rule keeps every
    /// stored value beyond the CURRENT floor as the record's own, so a record that is not written yet — or one the BFF cannot
    /// read (field-level security lost) — is only ever raised, never lowered. Records secured by inheritance get their record
    /// when they are secured (<see cref="ProvisionAsync"/>), and the job backfills every other one on first sight.</para>
    /// </remarks>
    /// <param name="ownSecureSetNow">The caller has just made this record secure by hand (Make Secure): its secure is its own.</param>
    internal static FollowDecision Decide(
        bool? storedSecure, int? storedPermission, string? markerText, SecureParentsAnswer ancestry,
        bool ownSecureSetNow = false)
    {
        var parentStates = ancestry.DirectParents;
        if (!ancestry.IsKnown)
            return new FollowDecision { Stop = FollowParentsOutcome.Undetermined, ReasonCode = ReasonParentUnverifiable, Detail = ancestry.Unverifiable };

        // #3705: a value that is no known level ranks as Restricted for the readers (FilingPermission.Rank), but the cascade
        // never writes a value because of one: a floor whose strictest value is unknown is left as it is and reported.
        if (ancestry.StrictestPermission is { } strictest && RankOf(strictest.Value) < 0)
        {
            return new FollowDecision
            {
                Stop = FollowParentsOutcome.Undetermined,
                ReasonCode = ReasonPermissionUnknown,
                Detail = "a record it is filed under holds an Access Permission that is not Standard, Limited or Restricted",
                Parents = parentStates,
            };
        }

        var (marker, unreadable) = AccessInheritance.Parse(markerText);
        if (unreadable)
        {
            return new FollowDecision
            {
                Stop = FollowParentsOutcome.Undetermined,
                ReasonCode = ReasonMarkerUnreadable,
                Detail = $"its {AccessInheritance.Column} could not be read",
                Parents = parentStates,
            };
        }

        var storedRank = RankOf(storedPermission);
        if (storedRank < 0)
        {
            return new FollowDecision
            {
                Stop = FollowParentsOutcome.Undetermined,
                ReasonCode = ReasonPermissionUnknown,
                Detail = "it holds an Access Permission that is not Standard, Limited or Restricted",
                Parents = parentStates,
            };
        }

        var parentsNow = parentStates.Select(p => ParentKey(p.Parent)).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k, StringComparer.Ordinal).ToList();
        var (floorSecure, floorRank) = FloorOf(ancestry);

        // The Access Permission's own part: one copy of the rule, shared with task 189's document rule.
        var ownPermission = AccessInheritance.OwnPermissionOf(storedRank, storedPermission, marker, floorRank);
        bool ownSecure;
        if (marker is null)
        {
            // The backfill rule (existing rows): stricter than the floor = set on the record; equal = inherited.
            ownSecure = storedSecure == true && !floorSecure;
        }
        else
        {
            ownSecure = marker.OwnSecure;

            // A user's edit since the record was written.
            var expectedSecure = ownSecure || marker.FloorSecure;
            if (storedSecure == true && !expectedSecure && !floorSecure)
                ownSecure = true; // Make Secure (or another own act)
            else if (storedSecure == false && expectedSecure)
                ownSecure = false; // an F3 unsecure (or a flag cleared outside the BFF)

            // A re-file: what the stored values hold beyond the NEW floor becomes the record's own (round 87 item 5).
            if (!new HashSet<string>(marker.Parents, StringComparer.OrdinalIgnoreCase).SetEquals(parentsNow))
            {
                if (storedSecure == true && !floorSecure)
                    ownSecure = true;
                if (storedRank > Math.Max(RankOf(ownPermission), floorRank))
                    ownPermission = storedPermission;
            }
        }

        if (ownSecureSetNow && storedSecure == true)
            ownSecure = true;

        var newMarker = new AccessInheritance(parentsNow, floorSecure, PermissionOf(floorRank), ownSecure, ownPermission);
        var markerChanged = !newMarker.SameAs(marker);

        if (parentStates.Count == 0)
        {
            // Parentless: its values are its own (recorded, so a later filing knows them); nothing is changed.
            var parentless = new AccessInheritance(Array.Empty<string>(), false, InheritedAccessPermission.Standard,
                storedSecure == true, storedRank > 0 ? storedPermission : null);
            return new FollowDecision
            {
                Stop = FollowParentsOutcome.Parentless,
                Marker = parentless,
                MarkerChanged = !parentless.SameAs(marker),
                TargetSecure = storedSecure == true,
                TargetPermission = PermissionOf(storedRank),
            };
        }

        var targetSecure = ownSecure || floorSecure;
        var targetRank = Math.Max(RankOf(ownPermission), floorRank);
        if (storedSecure is null && !targetSecure)
        {
            return new FollowDecision
            {
                Stop = FollowParentsOutcome.Undetermined,
                ReasonCode = ReasonOwnFlagEmpty,
                Detail = "its own secure flag is empty (empty is never read as either value)",
                Parents = parentStates,
            };
        }

        return new FollowDecision
        {
            TargetSecure = targetSecure,
            TargetPermission = PermissionOf(targetRank),
            Tighten = targetRank > storedRank,
            Unsecure = storedSecure == true && !targetSecure,
            Loosen = targetRank < storedRank,
            Marker = newMarker,
            MarkerChanged = markerChanged,
            Parents = parentStates,
        };
    }

    /// <summary>
    /// Brings ONE work assignment or project's stored <c>sprk_issecure</c> and <c>sprk_accesspermission</c> into step with
    /// its parents (owner round 87): never looser than the floor they set, an own (hand-set) value kept, an inherited value
    /// following them both ways (<see cref="Decide"/>). Writes only what differs, its access record last; never throws a read
    /// fault.
    /// </summary>
    /// <remarks>
    /// <para><b>Order — fail closed.</b> (a) A STRICTER Access Permission is written first. (b) Un-secure: the unsecure
    /// endpoint's own steps (<see cref="UnsecureProjectEndpoint.UnsecureInheritedAsync"/> — ownership to its parents' business
    /// unit's team and read back, related records out of isolation, shares revoked, the flag cleared LAST). (c) Only then a
    /// LOOSER Access Permission. (d) The access record. A step that does not complete stops the call: the record stays secure
    /// and its Access Permission is not loosened; the access record then still says "secure was applied", so the next run
    /// retries instead of reading the record's secure as its own.</para>
    /// <para><b>The securing direction is not here.</b> Making a record secure stays task 158's
    /// (<see cref="SecureIfFiledUnderSecureAsync"/>: provisioning's own steps, bounded by its callers).</para>
    /// </remarks>
    public async Task<FollowParentsResult> FollowParentsAsync(
        string table, Guid recordId, string traceId, CancellationToken ct, bool ownSecureSetNow = false)
    {
        if (!Inherits(table))
            throw new ArgumentOutOfRangeException(nameof(table), table, "Only work assignments and projects follow a parent.");

        var logical = table.Trim().ToLowerInvariant();
        OwnAccess? own;
        try
        {
            own = await ReadOwnAccessAsync(logical, recordId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "[FOLLOW-PARENT] {Table} {RecordId} could not be read; nothing was changed.", logical, recordId);
            return new FollowParentsResult(logical, recordId, FollowParentsOutcome.Undetermined)
            {
                ReasonCode = ReasonRecordUnreadable,
                Detail = "the record could not be read",
                IsSecureAfter = true,
            };
        }

        if (own is null)
            return new FollowParentsResult(logical, recordId, FollowParentsOutcome.NotFound);

        // Task 175 fix round 2 (F1, K2): a record is decided only on an access record that can be trusted — the column is
        // field-secured, and an EMPTY one is read as "not written yet" only once the BFF's read of the column is proven.
        // Otherwise nothing is written: an unreadable record must never be overwritten by the backfill rule's guess.
        if (await AccessRecordDistrustAsync(logical, own.Marker, ct).ConfigureAwait(false) is { } distrust)
        {
            _logger.LogWarning("[FOLLOW-PARENT] {Table} {RecordId}: {Detail} ({Code}); nothing was written.",
                logical, recordId, distrust.Detail, distrust.Code);
            return new FollowParentsResult(logical, recordId, FollowParentsOutcome.Undetermined)
            {
                ReasonCode = distrust.Code,
                Detail = distrust.Detail,
                PermissionFrom = own.Permission,
                IsSecureAfter = own.Secure != false,
            };
        }

        var ancestry = await ReadSecureParentsAsync(_dataverse, _logger, logical, recordId, ct, _recordTypes, MaxFilingDepth)
            .ConfigureAwait(false);
        var d = Decide(own.Secure, own.Permission, own.Marker, ancestry, ownSecureSetNow);
        var result = new FollowParentsResult(logical, recordId, d.Stop ?? FollowParentsOutcome.InStep)
        {
            PermissionFrom = own.Permission,
            IsSecureAfter = own.Secure != false,
            Parents = d.Parents.Select(p => p.Parent).ToList(),
            ReasonCode = d.ReasonCode,
            Detail = d.Detail,
        };

        if (d.Stop is { } stop)
        {
            if (stop == FollowParentsOutcome.Undetermined)
            {
                _logger.LogWarning("[FOLLOW-PARENT] {Table} {RecordId}: {Detail} ({Code}); nothing was loosened.",
                    logical, recordId, d.Detail, d.ReasonCode);
            }

            if (d.MarkerChanged && d.Marker is { } parentlessMarker)
            {
                var written = await WriteMarkerAsync(logical, recordId, own.Marker, parentlessMarker, ct).ConfigureAwait(false);
                if (written != ColumnWrite.Written)
                    return Unwritten(result, written, "its access record");
                result = result with { MarkerWritten = true };
            }

            return result;
        }

        var parents = result.Parents;
        var wrote = false;

        // (a) A stricter Access Permission first.
        if (d.Tighten)
        {
            var tightened = await WritePermissionAsync(logical, recordId, own.Permission, d.TargetPermission, parents, ct).ConfigureAwait(false);
            if (tightened != ColumnWrite.Written)
                return Unwritten(result, tightened, "its Access Permission");
            result = result with { PermissionTo = d.TargetPermission };
            wrote = true;
        }

        // (b) Un-secure: an inherited Secure whose parents are no longer secure (round 84, refined by round 87).
        if (d.Unsecure)
        {
            var unsecure = await UnsecureFollowingParentsAsync(logical, recordId, d.Parents, ancestry.OwnerLookups, traceId, ct)
                .ConfigureAwait(false);
            result = result with
            {
                UnsecureOutcome = unsecure.Outcome,
                ReasonCode = unsecure.Code,
                Detail = unsecure.Detail,
                IsSecureAfter = unsecure.Outcome != FollowParentsResult.Unsecured,
            };
            if (unsecure.Outcome != FollowParentsResult.Unsecured)
            {
                // The record says what is APPLIED: still secure (and the Access Permission as it now stands), so the next run
                // retries the un-secure rather than reading the flag as the record's own.
                var applied = d.Marker! with
                {
                    FloorSecure = true,
                    FloorPermission = d.Loosen ? own.Permission ?? InheritedAccessPermission.Standard : d.Marker!.FloorPermission,
                };
                await WriteMarkerAsync(logical, recordId, own.Marker, applied, ct).ConfigureAwait(false);
                return result with { Outcome = FollowParentsOutcome.Incomplete };
            }

            wrote = true;
        }

        // (c) Only now a looser Access Permission (only its inherited part ever goes down: the target keeps an own value).
        if (d.Loosen)
        {
            var loosened = await WritePermissionAsync(logical, recordId, own.Permission, d.TargetPermission, parents, ct).ConfigureAwait(false);
            if (loosened != ColumnWrite.Written)
                return Unwritten(result, loosened, "its Access Permission");
            result = result with { PermissionTo = d.TargetPermission };
            wrote = true;
        }

        // (d) The access record, last.
        if (d.MarkerChanged)
        {
            var marked = await WriteMarkerAsync(logical, recordId, own.Marker, d.Marker!, ct).ConfigureAwait(false);
            if (marked != ColumnWrite.Written)
                return Unwritten(result with { Outcome = wrote ? FollowParentsOutcome.Changed : FollowParentsOutcome.InStep }, marked, "its access record");
            result = result with { MarkerWritten = true };
        }

        return result with { Outcome = wrote ? FollowParentsOutcome.Changed : FollowParentsOutcome.InStep, ReasonCode = null, Detail = null };
    }

    /// <summary>
    /// A parent's un-secure (or a re-file) carried down to every work assignment and project filed below
    /// <paramref name="parentTable"/> <paramref name="parentId"/>, top-down (each level after the one above it), at most
    /// <see cref="MaxInlineCascade"/> records; the rest — and anything deeper than <see cref="MaxFilingDepth"/> — are left to
    /// <see cref="SecureRootInheritanceJob"/>. A listing that cannot be read is <see cref="FiledCascadePass.Unreadable"/>.
    /// Never throws.
    /// </summary>
    public async Task<FiledCascadePass> CascadeBelowAsync(
        string parentTable, Guid parentId, string traceId, CancellationToken ct)
    {
        if (!IsParent(parentTable))
            return new FiledCascadePass(false, Array.Empty<FiledRootRef>(), Array.Empty<FollowParentsResult>(), 0);

        FiledRootsWalk walk;
        try
        {
            walk = await ListFiledRootsBelowAsync(_dataverse, _logger, new[] { (parentTable.Trim().ToLowerInvariant(), parentId) }, ct, _recordTypes)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "[FOLLOW-PARENT] The records filed below {Table} {Id} could not be listed; the job brings them into step.",
                parentTable, parentId);
            return new FiledCascadePass(true, Array.Empty<FiledRootRef>(), Array.Empty<FollowParentsResult>(), 0);
        }

        var results = new List<FollowParentsResult>();
        var deferred = walk.DepthBoundReached ? 1 : 0;
        foreach (var root in walk.Roots)
        {
            if (!root.Confirmed)
                continue; // a pair whose type could not be read: not provably filed here — the job decides (and reports) it
            if (results.Count >= MaxInlineCascade)
            {
                deferred++;
                continue;
            }

            results.Add(await FollowParentsAsync(root.Table, root.Id, traceId, ct).ConfigureAwait(false));
        }

        _logger.LogInformation(
            "[FOLLOW-PARENT] Below {Table} {Id}: filed={Filed} examined={Examined} unsecured={Unsecured} permissions={Permissions} " +
            "incomplete={Incomplete} deferred={Deferred}. TraceId={TraceId}", parentTable, parentId, walk.Roots.Count, results.Count,
            results.Count(r => r.UnsecureOutcome == FollowParentsResult.Unsecured), results.Count(r => r.PermissionTo is not null),
            results.Count(r => !r.IsComplete), deferred, traceId);
        return new FiledCascadePass(false, walk.Roots, results, deferred);
    }

    /// <summary>
    /// The job's pass (task 175 goal 3): every work assignment and project is decided over the ONE batched walk
    /// (<see cref="Decide"/>), and only those with something to write are followed (<see cref="FollowParentsAsync"/>, a fresh
    /// read each). A project whose effective values changed here sends the records filed under it round again in the SAME run
    /// (up to <see cref="MaxFilingDepth"/> rounds). Bounded: at most <paramref name="maxUnsecures"/> un-secures (in a fixed
    /// order resumed after <paramref name="unsecureResumeAfter"/>) and <paramref name="maxRecordWrites"/> other followed records
    /// (an Access Permission or an access record, one column each); the rest are deferred to the next run.
    /// </summary>
    /// <exception cref="InvalidOperationException">The listing could not be completed (ADR-036 A1 rule 4: a failed run).</exception>
    /// <param name="rootOwnerResumeAfter">Fix round (B-F2): where the root-owner step continues — the previous run's
    /// <see cref="FollowParentsRootOwners.Cursor"/> (null: from the start).</param>
    public async Task<FollowParentsPass> FollowParentsPassAsync(
        string traceId, (string Table, Guid Id)? unsecureResumeAfter, int maxUnsecures, int maxRecordWrites, CancellationToken ct,
        (string Table, Guid Id)? rootOwnerResumeAfter = null)
    {
        var listed = await ListRecordsAsync(ct).ConfigureAwait(false);

        // Task 175 fix round 2 (K2): no access record is trusted while the column is not field-secured.
        if (!await AccessRecordColumnSecuredAsync(ct).ConfigureAwait(false))
        {
            _logger.LogError("[FOLLOW-PARENT] {Column} is not field-secured (or its metadata could not be read): no access record is " +
                "trusted, nothing is followed this run ({Code}).", AccessInheritance.Column, ReasonAccessRecordUnsecured);
            return new FollowParentsPass
            {
                Listed = listed.Count,
                Undetermined = listed.Count,
                Untrusted = ReasonAccessRecordUnsecured,
                Problems = new[]
                {
                    $"{AccessInheritance.Column} is not field-secured, so no access record is trusted and nothing was followed " +
                    $"({ReasonAccessRecordUnsecured}; run scripts/Set-AccessInheritanceSchema.ps1 -Apply, then -Verify)",
                },
            };
        }

        // F1: an EMPTY record is read as "not written yet" only once the BFF's read of the column is proven — PER TABLE (fix
        // round 3, F-a), and only by the platform's answer. A non-empty record is trusted for its own value but proves nothing
        // about the others (UAC 2026-10-23: a record-level field share must not prove a column).
        var readable = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in listed.Where(r => string.IsNullOrEmpty(r.Marker)).Select(r => r.Table).Distinct())
            readable[table] = await AccessRecordReadableAsync(table, ct).ConfigureAwait(false);
        var unproven = 0;

        int parentless = 0, inStep = 0, unsecured = 0, permissions = 0, markers = 0, undetermined = 0, notCompleted = 0, deferred = 0, conflicts = 0;
        int unsecuresTried = 0, writesTried = 0;
        var hiddenTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // a record read back empty there (F-a: per table)
        var problems = new List<string>();
        var changes = new List<object>();
        (string Table, Guid Id)? lastUnsecureTried = null;
        var seen = new HashSet<(string, Guid)>();

        // Round 1: the batched decision over every record; follow only those with something to write.
        var needs = new List<(ListedRecord Row, bool Unsecure, bool RecordOnly, bool InheritedSecureFirst)>();
        var familyAnswers = new Dictionary<(string Table, Guid Id), SecureParentsAnswer>();
        foreach (var group in listed.GroupBy(r => r.Table))
        {
            var answers = await ReadSecureParentsOfManyAsync(_dataverse, _logger, group.Key, group.Select(r => r.Id).ToList(), ct,
                _recordTypes, MaxFilingDepth).ConfigureAwait(false);
            foreach (var row in group)
            {
                seen.Add((row.Table, row.Id));
                if (answers.TryGetValue(row.Id, out var familyAnswer))
                    familyAnswers[(row.Table, row.Id)] = familyAnswer;
                if (string.IsNullOrEmpty(row.Marker) && !readable[row.Table])
                {
                    unproven++; // never decided on an empty read the BFF cannot vouch for (F1): nothing written
                    continue;
                }

                var d = Decide(row.Secure, row.Permission, row.Marker, answers[row.Id]);
                if (d.NeedsWrite)
                {
                    // K1: a record about to be recorded as INHERITED secure (no record yet, secure, under a secure floor) is
                    // written before any other record-only write, so that a later un-secure of its parent finds it recorded.
                    needs.Add((row, d.Unsecure, !d.Tighten && !d.Unsecure && !d.Loosen,
                        string.IsNullOrEmpty(row.Marker) && row.Secure == true && answers[row.Id].HasSecureParent));
                    continue;
                }

                switch (d.Stop)
                {
                    case FollowParentsOutcome.Parentless:
                        parentless++;
                        break;
                    case FollowParentsOutcome.Undetermined:
                        undetermined++;
                        Problem($"{row.Table}:{row.Id:D}: {d.Detail} ({d.ReasonCode})");
                        break;
                    default:
                        inStep++; // a not-yet-secure record under a secure parent is the job's securing loop's, not this pass's
                        break;
                }
            }
        }

        // The un-secures in a fixed order resumed after the cursor; then the rest (projects before work assignments).
        if (unproven > 0)
        {
            undetermined += unproven;
            Problem($"{unproven} record(s) read an EMPTY {AccessInheritance.Column} and the BFF's read of the column could not be " +
                $"proven, so nothing was written to them ({ReasonMarkerHidden}; run scripts/Set-AccessInheritanceSchema.ps1 -Verify)");
        }

        var unsecureOrder = needs.Where(n => n.Unsecure).Select(n => n.Row)
            .OrderBy(r => r.Table, StringComparer.Ordinal).ThenBy(r => r.Id).ToList();
        var start = unsecureResumeAfter is { } after ? unsecureOrder.FindIndex(r => CompareKeys((r.Table, r.Id), after) > 0) : 0;
        if (start < 0)
            start = 0;
        var ordered = unsecureOrder.Skip(start).Concat(unsecureOrder.Take(start)).Select(r => (Row: r, Unsecure: true))
            .Concat(needs.Where(n => !n.Unsecure)
                .OrderByDescending(n => n.InheritedSecureFirst).ThenBy(n => n.Row.Table, StringComparer.Ordinal).ThenBy(n => n.Row.Id)
                .Select(n => (Row: n.Row, Unsecure: false)))
            .ToList();

        var changedParents = new List<(string Table, Guid Id)>();
        var hidden = 0;
        foreach (var (row, isUnsecure) in ordered)
        {
            if ((isUnsecure && unsecuresTried >= maxUnsecures) || (!isUnsecure && writesTried >= maxRecordWrites))
            {
                deferred++;
                continue;
            }

            // Field security hides the access record from the BFF on this table (a write read back empty): no record of it read
            // in this run can be trusted any more, so nothing further on it is followed (fix rounds 2 and 3).
            if (hiddenTables.Contains(row.Table))
            {
                hidden++;
                continue;
            }

            if (isUnsecure)
            {
                unsecuresTried++;
                lastUnsecureTried = (row.Table, row.Id);
            }
            else
            {
                writesTried++;
            }

            Tally(await FollowParentsAsync(row.Table, row.Id, traceId, ct).ConfigureAwait(false), counted: false);
        }

        // Owner decision 2026-10-29: an ordinary filed root follows its family's owner (projects first, so a work assignment
        // under a project re-owned here follows it in this run); a re-owned project is decided again below with what is
        // filed under it.
        // Its refusals are reported (problems, rootOwners), not counted as not completed (task 173's precedent: one bad row
        // must not keep the job failed on every run).
        var rootOwners = await FollowFamilyOwnersAsync(listed, familyAnswers, changedParents, rootOwnerResumeAfter, Problem, ct)
            .ConfigureAwait(false);

        // Task 195: how far the project filing (the pair) and the Project ↔ Matter N:N disagree. Report only.
        var (linkNoPair, pairNoLink, unknownType) = await ProjectFilingCensusAsync(listed, Problem, ct).ConfigureAwait(false);
        rootOwners = rootOwners with
        {
            ProjectsWithMatterLinkButNoPair = linkNoPair,
            ProjectsWhosePairMatterHasNoLink = pairNoLink,
            ProjectsWhosePairTypeIsUnknown = unknownType,
        };

        // Later rounds: what is filed under a project changed in this run, decided again now (its values just moved).
        for (var round = 2; changedParents.Count > 0 && round <= MaxFilingDepth + 1; round++)
        {
            IReadOnlyList<FiledRootRef> below;
            try
            {
                below = await ListFiledRootsAsync(_dataverse, _logger, changedParents.ToList(), ct, _recordTypes).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "[FOLLOW-PARENT] The records filed under {Count} changed project(s) could not be listed; the next run decides them.",
                    changedParents.Count);
                notCompleted++;
                Problem("the records filed under a project changed in this run could not be listed");
                break;
            }

            changedParents = new List<(string Table, Guid Id)>();
            foreach (var root in below.Where(r => r.Confirmed))
            {
                if (hiddenTables.Contains(root.Table))
                {
                    hidden++; // round 2 stops too, for the table a record read back empty on
                    continue;
                }

                // Any of them may un-secure, so the un-secure bound is checked before each (verifier d) and counted after.
                if (unsecuresTried >= maxUnsecures || writesTried >= maxRecordWrites)
                {
                    deferred++;
                    continue;
                }

                writesTried++;
                var follow = await FollowParentsAsync(root.Table, root.Id, traceId, ct).ConfigureAwait(false);
                if (follow.UnsecureOutcome is not null)
                    unsecuresTried++;
                // A record round 1 already counted is counted again only for what this round did (a write or a problem).
                Tally(follow, counted: !seen.Add((root.Table, root.Id)));
            }
        }

        if (hidden > 0)
        {
            notCompleted += hidden;
            Problem($"{hidden} more record(s) were not followed: {AccessInheritance.Column} reads back empty to the BFF " +
                $"({ReasonMarkerHidden}; run scripts/Set-AccessInheritanceSchema.ps1 -Verify)");
        }

        return new FollowParentsPass
        {
            Untrusted = hiddenTables.Count > 0 || unproven > 0 ? ReasonMarkerHidden : null,
            Listed = listed.Count,
            Parentless = parentless,
            InStep = inStep,
            Unsecured = unsecured,
            PermissionsChanged = permissions,
            MarkersWritten = markers,
            Conflicts = conflicts,
            Undetermined = undetermined,
            NotCompleted = notCompleted,
            Deferred = deferred,
            UnsecureResumeAfter = deferred > 0 ? lastUnsecureTried : null,
            Problems = problems,
            Changes = changes,
            RootOwners = rootOwners,
        };

        void Problem(string line)
        {
            if (problems.Count < MaxProblemLines)
                problems.Add(line);
        }

        // counted: the record was already counted (round 1's decision) — only what this follow DID is added.
        void Tally(FollowParentsResult result, bool counted)
        {
            if (result.UnsecureOutcome == FollowParentsResult.Unsecured)
                unsecured++;
            if (result.PermissionTo is not null)
                permissions++;
            if (result.MarkerWritten)
                markers++;
            switch (result.Outcome)
            {
                case FollowParentsOutcome.Undetermined:
                    undetermined++;
                    Problem($"{result.Table}:{result.Id:D}: {result.Detail} ({result.ReasonCode})");
                    break;
                case FollowParentsOutcome.Incomplete when result.ReasonCode == ReasonChangedConcurrently:
                    conflicts++; // a user's edit landed between the read and the write: nothing was written; the next run decides
                    Problem($"{result.Table}:{result.Id:D}: {result.Detail} ({result.ReasonCode})");
                    break;
                case FollowParentsOutcome.Incomplete:
                    notCompleted++;
                    if (result.ReasonCode == ReasonMarkerHidden)
                        hiddenTables.Add(result.Table);
                    Problem($"{result.Table}:{result.Id:D}: {result.Detail} ({result.ReasonCode})");
                    break;
                case FollowParentsOutcome.Parentless when !counted:
                    parentless++;
                    break;
                case FollowParentsOutcome.InStep when !counted:
                    inStep++;
                    break;
            }

            if (result.WroteAnything)
            {
                if (changes.Count < MaxChangeLines)
                {
                    changes.Add(new
                    {
                        table = result.Table,
                        id = result.Id,
                        unsecure = result.UnsecureOutcome,
                        permissionFrom = result.PermissionFrom,
                        permissionTo = result.PermissionTo,
                    });
                }

                if (IsParent(result.Table) && !changedParents.Contains((result.Table, result.Id)))
                    changedParents.Add((result.Table, result.Id));
            }
        }
    }

    /// <summary>The provisioning order (table ordinal, then id) — the job's own cursor order.</summary>
    private static int CompareKeys((string Table, Guid Id) a, (string Table, Guid Id) b)
    {
        var byTable = string.CompareOrdinal(a.Table, b.Table);
        return byTable != 0 ? byTable : a.Id.CompareTo(b.Id);
    }

    /// <summary>
    /// The owner question the un-secure step asks for a record of <paramref name="logical"/> filed under
    /// <paramref name="parents"/> (the matters and projects it is filed under that exist, as its read names them). Owner
    /// decision 2026-10-29: a work assignment's parents are keyed as its read keyed them (<paramref name="ownerLookups"/>,
    /// <see cref="SecureParentsAnswer.OwnerLookups"/> — <see cref="OwnerKeyedParents"/>, the rule creation keys by) and asked
    /// through the one builder (<c>RecordOwnershipContext.ForRow</c>), so they rank as creation ranks them: its own matter,
    /// then its own project (<c>SecureChildLineage.RootLookupOrder</c>), then what an invoice or event it holds belongs to —
    /// and, when it holds no matter or project, that record's matter, then its project. A parent the keys do not name ranks
    /// last. Any other table (a project: its pair's matter or project) is asked in the order named.
    /// </summary>
    internal static RecordOwnershipContext UnsecureOwnerQuestionOf(
        string logical, IEnumerable<SecureFilingParent> parents,
        IReadOnlyList<KeyValuePair<string, RecordOwnershipParent?>> ownerLookups)
    {
        ArgumentNullException.ThrowIfNull(parents);
        ArgumentNullException.ThrowIfNull(ownerLookups);
        var named = parents.ToArray();
        if (!TypedFilingColumns.TryGetValue(logical, out var typed) || typed.Count == 0)
            return RecordOwnershipContext.ForParents(named.Select(p => (RecordOwnershipParent?)new RecordOwnershipParent(p.Table, p.Id)));

        return RecordOwnershipContext.ForRow(logical, named.Select(p => KeyValuePair.Create(
            ownerLookups.FirstOrDefault(k => k.Value is { } v && v.RecordId == p.Id
                                             && string.Equals(v.EntityLogicalName, p.Table, StringComparison.OrdinalIgnoreCase)).Key
            ?? p.Table,
            (RecordOwnershipParent?)new RecordOwnershipParent(p.Table, p.Id))));
    }

    /// <summary>
    /// The un-secure step for one record: the owner the ownership rule gives a record filed under its (now ordinary) parents —
    /// their business unit's team (D-11, record-first) — and then the unsecure endpoint's own steps. Never the Secure Record
    /// Owners team (a parent still isolated would hand it to a memberless team with its shares gone — reachable by nobody):
    /// that, an unresolvable owner, or any refusal leaves it secure.
    /// </summary>
    private async Task<(string Outcome, string? Code, string? Detail)> UnsecureFollowingParentsAsync(
        string logical, Guid recordId, IReadOnlyList<FilingParentState> parents,
        IReadOnlyList<KeyValuePair<string, RecordOwnershipParent?>> ownerLookups, string traceId, CancellationToken ct)
    {
        RecordOwnerResolution owner;
        try
        {
            owner = await _ownership.ResolveOwnerAsync(
                UnsecureOwnerQuestionOf(logical, parents.Select(p => p.Parent), ownerLookups), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "[FOLLOW-PARENT] The owner for un-securing {Table} {RecordId} could not be resolved; it stays secure.",
                logical, recordId);
            return (FollowParentsResult.Failed, ReasonCascadeOwnerUnresolved, "the business-unit team it would be owned by could not be read");
        }

        if (!owner.IsOwned || owner.IsSecureOwner || owner.OwningTeamId is not { } team)
        {
            _logger.LogWarning(
                "[FOLLOW-PARENT] {Table} {RecordId}: no ordinary owner for it ({Code}: {Reason}; secure owner={Secure}); it stays secure.",
                logical, recordId, owner.RefusalCode, owner.Reason, owner.IsSecureOwner);
            return (FollowParentsResult.Failed, owner.RefusalCode ?? ReasonCascadeOwnerUnresolved,
                owner.IsSecureOwner
                    ? "a record it is filed under is still owned by the Secure Record Owners team"
                    : owner.Reason ?? "no business-unit team could be resolved for it");
        }

        var secureTeam = await SecureChildShareSynchronizer.ResolveSecureOwnerTeamAsync(_dataverse, _configuration, ct).ConfigureAwait(false);
        if (secureTeam.TeamId is not { } isolating || isolating == team)
        {
            return (FollowParentsResult.Failed, ReasonCascadeOwnerUnresolved, secureTeam.TeamId is null
                ? "which team isolates secure records could not be established"
                : "the owner it would get is the Secure Record Owners team");
        }

        var root = SecureRecordRoot.For(logical == Project ? ExternalGrantRootType.Project : ExternalGrantRootType.WorkAssignment);
        IResult result;
        try
        {
            result = await UnsecureProjectEndpoint.UnsecureInheritedAsync(
                root, recordId, DataversePrincipalRef.Team(team), traceId, _webApi, _recordShare, _secureChildren, this,
                _configuration, _accessCacheInvalidator, _logger, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "[FOLLOW-PARENT] Un-securing {Table} {RecordId} threw; it is left as it is (the job retries).", logical, recordId);
            return (FollowParentsResult.Failed, ReasonUnexpectedResult, "un-securing it failed");
        }

        switch (result)
        {
            case Ok<UnsecureProjectResponse>:
                _logger.LogInformation(
                    "[FOLLOW-PARENT] {Table} {RecordId} followed its parents out of secure (owner team {Team}). TraceId={TraceId}",
                    logical, recordId, team, traceId);
                return (FollowParentsResult.Unsecured, null, null);

            case ProblemHttpResult problem:
                var code = problem.ProblemDetails.Extensions.TryGetValue("reasonCode", out var value) ? value?.ToString() : null;
                _logger.LogWarning(
                    "[FOLLOW-PARENT] Un-securing {Table} {RecordId} answered {Status} {Code}: {Detail}. It stays at the more restrictive " +
                    "state. TraceId={TraceId}", logical, recordId, problem.StatusCode, code, problem.ProblemDetails.Detail, traceId);
                return (problem.StatusCode is >= 400 and < 500 ? FollowParentsResult.Refused : FollowParentsResult.Failed,
                    code ?? ReasonUnexpectedResult, problem.ProblemDetails.Detail);

            default:
                return (FollowParentsResult.Failed, ReasonUnexpectedResult, "un-securing it answered an unexpected result");
        }
    }

    /// <summary>How a one-column write ended.</summary>
    private enum ColumnWrite { Written, ChangedConcurrently, Failed, ReadsBackEmpty }

    /// <summary>The result for a column that was not written: a concurrent edit (nothing written, next run) or a failure.</summary>
    private static FollowParentsResult Unwritten(FollowParentsResult result, ColumnWrite outcome, string what) =>
        outcome switch
        {
            ColumnWrite.ChangedConcurrently => result with
            {
                Outcome = FollowParentsOutcome.Incomplete,
                ReasonCode = ReasonChangedConcurrently,
                Detail = $"{what} changed while it was being decided; nothing was written (the next run decides again)",
            },
            ColumnWrite.ReadsBackEmpty => result with
            {
                Outcome = FollowParentsOutcome.Incomplete,
                ReasonCode = ReasonMarkerHidden,
                Detail = $"{what} was written but reads back empty: field-level security hides {AccessInheritance.Column} from the BFF",
            },
            _ => result with
            {
                Outcome = FollowParentsOutcome.Incomplete,
                ReasonCode = what.Contains("record", StringComparison.Ordinal) ? ReasonMarkerNotWritten : ReasonPermissionNotWritten,
                Detail = $"{what} could not be written",
            },
        };

    /// <summary>
    /// Writes one column, <c>sprk_accesspermission</c> — only when it still holds <paramref name="expected"/> (verifier c:
    /// re-read and compare just before the write, so a user's concurrent edit is never overwritten; the app-only reader has no
    /// row-version write).
    /// </summary>
    private async Task<ColumnWrite> WritePermissionAsync(
        string logical, Guid recordId, int? expected, int to, IReadOnlyList<SecureFilingParent> parents, CancellationToken ct)
    {
        try
        {
            var now = await ReadOwnAccessAsync(logical, recordId, ct).ConfigureAwait(false);
            if (now is null || now.Permission != expected)
            {
                _logger.LogInformation(
                    "[FOLLOW-PARENT] {Table} {RecordId}: its Access Permission changed while it was being decided ({Expected} -> {Now}); " +
                    "not written.", logical, recordId, expected?.ToString() ?? "null", now?.Permission?.ToString() ?? "gone");
                return ColumnWrite.ChangedConcurrently;
            }

            await _dataverse.UpdateAsync(logical, recordId,
                new Dictionary<string, object> { [AccessPermissionColumn] = new OptionSetValue(to) }, ct).ConfigureAwait(false);
            _logger.LogInformation(
                "[FOLLOW-PARENT] {Table} {RecordId}: Access Permission {From} -> {To} (follows {Parents}).",
                logical, recordId, expected?.ToString() ?? "null", to, string.Join(", ", parents.Select(p => $"{p.Table}:{p.Id:D}")));
            return ColumnWrite.Written;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "[FOLLOW-PARENT] {Table} {RecordId}: writing Access Permission {To} failed; retried.", logical, recordId, to);
            return ColumnWrite.Failed;
        }
    }

    /// <summary>
    /// Writes one column, the access record — only when it still holds <paramref name="expected"/> (verifier c). A failure is
    /// reported by the caller (verifier e); the next run reads the previous record.
    /// </summary>
    private async Task<ColumnWrite> WriteMarkerAsync(
        string logical, Guid recordId, string? expected, AccessInheritance marker, CancellationToken ct)
    {
        try
        {
            var now = await ReadOwnAccessAsync(logical, recordId, ct).ConfigureAwait(false);
            if (now is null || !string.Equals(now.Marker ?? string.Empty, expected ?? string.Empty, StringComparison.Ordinal))
            {
                _logger.LogInformation("[FOLLOW-PARENT] {Table} {RecordId}: its {Column} changed while it was being decided; not written.",
                    logical, recordId, AccessInheritance.Column);
                return ColumnWrite.ChangedConcurrently;
            }

            await _dataverse.UpdateAsync(logical, recordId,
                new Dictionary<string, object> { [AccessInheritance.Column] = marker.Serialize() }, ct).ConfigureAwait(false);

            // Read it back: a secured column the BFF can write but not read answers EMPTY - indistinguishable, on a read,
            // from "no record yet". Here the two ARE told apart (it was just written), and that is reported, not trusted.
            var back = await ReadOwnAccessAsync(logical, recordId, ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(back?.Marker))
            {
                MarkHidden(logical);
                _logger.LogError("[FOLLOW-PARENT] {Table} {RecordId}: its {Column} was written but reads back empty - field-level " +
                    "security hides it from the BFF. Nothing is loosened until it can be read.", logical, recordId, AccessInheritance.Column);
                return ColumnWrite.ReadsBackEmpty;
            }

            return ColumnWrite.Written;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "[FOLLOW-PARENT] {Table} {RecordId}: writing its {Column} failed; the next run reads the previous one.",
                logical, recordId, AccessInheritance.Column);
            return ColumnWrite.Failed;
        }
    }

    /// <summary>
    /// Task 175 fix round 2 (K1, owner round 87 item 1 for records secured before this deploy): BEFORE a matter or project's
    /// flag is cleared, every work assignment and project filed below it that has NO access record yet gets one by the backfill
    /// rule, decided while the parent is still secure — so a Secure it holds through that parent is recorded as INHERITED and
    /// follows the parent out in the cascade after. At most <see cref="MaxInlineCascade"/> records are recorded; best effort
    /// (never throws): a record not recorded stays secure (the backfill rule never loosens) and is COUNTED — past the cap too
    /// (their records are read, not written) — in <see cref="RecordBelowResult.NotRecorded"/>, which the route returns
    /// (<c>accessRecordsNotRecorded</c>). <c>null</c> there: the records below could not all be read.
    /// </summary>
    public async Task<RecordBelowResult> RecordBelowBeforeUnsecureAsync(string parentTable, Guid parentId, string traceId, CancellationToken ct)
    {
        if (!IsParent(parentTable))
            return new RecordBelowResult(0, 0);

        var recorded = 0;
        var notRecorded = 0;
        try
        {
            var walk = await ListFiledRootsBelowAsync(_dataverse, _logger, new[] { (parentTable.Trim().ToLowerInvariant(), parentId) }, ct, _recordTypes)
                .ConfigureAwait(false);
            var tried = 0;
            foreach (var root in walk.Roots.Where(r => r.Confirmed))
            {
                var own = await ReadOwnAccessAsync(root.Table, root.Id, ct).ConfigureAwait(false);
                if (own is null || !string.IsNullOrEmpty(own.Marker))
                    continue;
                if (tried++ >= MaxInlineCascade)
                {
                    notRecorded++; // past the cap: counted, not written (the job records it within a run)
                    continue;
                }

                var follow = await FollowParentsAsync(root.Table, root.Id, traceId, ct).ConfigureAwait(false);
                if (follow.MarkerWritten)
                {
                    recorded++;
                    continue;
                }

                notRecorded++;
                _logger.LogWarning("[FOLLOW-PARENT] {Table} {RecordId}: its access record was not written before {ParentTable} {ParentId} " +
                    "was un-secured ({Code}); it stays secure (the backfill rule never loosens).", root.Table, root.Id, parentTable, parentId,
                    follow.ReasonCode);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "[FOLLOW-PARENT] The records below {Table} {Id} could not all be recorded before its un-secure; any " +
                "not recorded stays secure.", parentTable, parentId);
            return new RecordBelowResult(recorded, null);
        }

        if (notRecorded > 0)
        {
            _logger.LogWarning("[FOLLOW-PARENT] Below {Table} {Id}: {NotRecorded} record(s) with no access record were NOT recorded before its " +
                "un-secure (cap {Cap}, or not written); they stay secure and the job records them. TraceId={TraceId}",
                parentTable, parentId, notRecorded, MaxInlineCascade, traceId);
        }

        _logger.LogInformation("[FOLLOW-PARENT] Below {Table} {Id}: {Recorded} access record(s) written before its un-secure. TraceId={TraceId}",
            parentTable, parentId, recorded, traceId);
        return new RecordBelowResult(recorded, notRecorded);
    }

    // ── Task 175 fix round 2: whether access records can be trusted (cached for this scope: one job pass, one request) ──

    private bool? _accessRecordColumnSecured;

    // F-a (fix round 3): readability is proven PER TABLE, and only by the platform's answer (System Administrator, or a field
    // security profile granting Read). A non-empty record read on a table is NOT a proof: Dataverse can grant a secured field on
    // one record (a record-level field share), so one readable record says nothing about the empty ones (UAC 2026-10-23: a
    // record-level field share must not prove a column).
    // Hidden: a record written there read back empty — sticky for this scope, whatever the platform said.
    private readonly HashSet<string> _hiddenTables = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string>? _platformReadableTables;

    private void MarkHidden(string table) => _hiddenTables.Add(table);

    /// <summary>Why no access record (or this EMPTY one, on <paramref name="table"/>) can be trusted, or null when it can.</summary>
    private async Task<(string Code, string Detail)?> AccessRecordDistrustAsync(string table, string? marker, CancellationToken ct)
    {
        if (!await AccessRecordColumnSecuredAsync(ct).ConfigureAwait(false))
            return (ReasonAccessRecordUnsecured, $"{AccessInheritance.Column} is not field-secured, so no access record is trusted");
        if (string.IsNullOrEmpty(marker) && !await AccessRecordReadableAsync(table, ct).ConfigureAwait(false))
            return (ReasonMarkerHidden, $"its {AccessInheritance.Column} reads empty and the BFF's read of that column on {table} could not be proven");
        return null;
    }

    /// <summary>The BFF's read of the column on <paramref name="table"/> is proven (and not since disproven by a read-back).</summary>
    private async Task<bool> AccessRecordReadableAsync(string table, CancellationToken ct)
    {
        if (_hiddenTables.Contains(table))
            return false;
        _platformReadableTables ??= await PlatformReadableTablesAsync(ct).ConfigureAwait(false);
        return _platformReadableTables.Contains(table);
    }

    /// <summary>
    /// K2: the column's metadata says <c>IsSecured</c> on both tables. Anything else — not secured, missing, unreadable — is
    /// false (fail closed). Asked once per scope.
    /// </summary>
    private async Task<bool> AccessRecordColumnSecuredAsync(CancellationToken ct)
    {
        if (_accessRecordColumnSecured is { } known)
            return known;
        try
        {
            foreach (var table in new[] { WorkAssignment, Project })
            {
                var (secured, found) = await ColumnFieldSecurityAsync(_webApi, table, AccessInheritance.Column, ct).ConfigureAwait(false);
                if (!secured)
                {
                    _logger.LogError("[FOLLOW-PARENT] {Table}.{Column} is not field-secured ({Found} definition(s)).", table,
                        AccessInheritance.Column, found);
                    return (_accessRecordColumnSecured = false).Value;
                }
            }

            return (_accessRecordColumnSecured = true).Value;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "[FOLLOW-PARENT] Whether {Column} is field-secured could not be read; no access record is trusted.",
                AccessInheritance.Column);
            return (_accessRecordColumnSecured = false).Value;
        }
    }

    /// <summary>
    /// K2's metadata read, shared (owner round 122 fix round 1, K1: <c>ChildAccessPermissionReconciler</c>'s release asks it for
    /// the document link columns): whether <paramref name="column"/> on <paramref name="table"/> is field-secured, from its
    /// attribute metadata. Secured only when exactly one definition comes back and it says <c>IsSecured</c>; anything else
    /// (not secured, missing) is not. A read fault THROWS: each caller fails closed.
    /// </summary>
    /// <returns>Whether it is secured, and how many definitions came back.</returns>
    internal static async Task<(bool Secured, int Definitions)> ColumnFieldSecurityAsync(
        DataverseWebApiClient webApi, string table, string column, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(webApi);
        var rows = await webApi.QueryAsync<AttributeSecurityRow>(
            $"EntityDefinitions(LogicalName='{table}')/Attributes", $"LogicalName eq '{column}'", "IsSecured",
            cancellationToken: ct).ConfigureAwait(false);
        return (rows is { Count: 1 } && rows[0].IsSecured == true, rows?.Count ?? 0);
    }

    /// <summary>
    /// The System Administrator role's TEMPLATE id (#2320). It is the same in every environment and every business unit's copy
    /// of the role carries it, so the role is matched by this id — never by its display name, which an administrator can
    /// change or give to another role (the same match as <c>SecuredColumnReadProof</c> and provisioning S8/S9).
    /// </summary>
    internal static readonly Guid SystemAdministratorRoleTemplateId = Guid.Parse("627090ff-40a3-4053-8790-584edc5be201");

    /// <summary>
    /// F1 / F-a: the tables on which the platform says the BFF reads the column — both when the BFF application user holds the
    /// System Administrator role (by template id, directly or through a team it is a member of); otherwise exactly the tables a
    /// field security profile it holds (directly or through a team) grants Read on (#2320). Team membership is joined
    /// server-side (a nested <c>any()</c> over <c>teammembership_association</c>), so no request grows with the number of teams
    /// the BFF's user is in. A fault, or no answer, is no table (fail closed). Asked at most once per scope.
    /// </summary>
    private async Task<HashSet<string>> PlatformReadableTablesAsync(CancellationToken ct)
    {
        var none = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var me = (await _webApi.QueryAsync<SystemUserIdRow>("systemusers", "Microsoft.Dynamics.CRM.EqualUserId(PropertyName='systemuserid')",
                "systemuserid", cancellationToken: ct).ConfigureAwait(false)).SingleOrDefault()?.SystemUserId;
            if (me is not { } user || user == Guid.Empty)
                return Unproven("the BFF's own user could not be read");

            // #2320: System Administrator held directly or through a team the BFF's user is a member of, in one query.
            var admin = await _webApi.QueryAsync<RoleIdRow>("roles",
                $"_roletemplateid_value eq {SystemAdministratorRoleTemplateId} and (systemuserroles_association/any(u:u/systemuserid eq {user}) " +
                $"or teamroles_association/any(t:t/teammembership_association/any(u:u/systemuserid eq {user})))",
                "roleid", cancellationToken: ct).ConfigureAwait(false);
            if (admin.Count > 0)
                return new HashSet<string>(new[] { WorkAssignment, Project }, StringComparer.OrdinalIgnoreCase);

            // #2320: the field security profiles held directly or through a team, in one query.
            var profiles = (await _webApi.QueryAsync<ProfileIdRow>("fieldsecurityprofiles",
                $"systemuserprofiles_association/any(u:u/systemuserid eq {user}) " +
                $"or teamprofiles_association/any(t:t/teammembership_association/any(u:u/systemuserid eq {user}))",
                "fieldsecurityprofileid", cancellationToken: ct).ConfigureAwait(false))
                .Select(p => p.FieldSecurityProfileId).Where(id => id != Guid.Empty).Distinct().ToList();
            if (profiles.Count == 0)
                return Unproven("the BFF's user is in no field security profile, directly or through a team");

            var grants = await _webApi.QueryAsync<FieldPermissionRow>("fieldpermissions",
                $"attributelogicalname eq '{AccessInheritance.Column}' and canread eq 4 and (" +
                string.Join(" or ", profiles.Select(p => $"_fieldsecurityprofileid_value eq {p}")) + ")",
                "entityname", cancellationToken: ct).ConfigureAwait(false);
            var tables = grants.Select(g => g.EntityName ?? string.Empty)
                .Where(t => string.Equals(t, WorkAssignment, StringComparison.OrdinalIgnoreCase) || string.Equals(t, Project, StringComparison.OrdinalIgnoreCase))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (tables.Count < 2)
            {
                _logger.LogError("[FOLLOW-PARENT] The BFF's field security profiles grant Read on {Column} on {Tables} only; no EMPTY " +
                    "access record on any other table is overwritten.", AccessInheritance.Column, tables.Count == 0 ? "no table" : string.Join(", ", tables));
            }

            return tables;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "[FOLLOW-PARENT] Whether the BFF can read {Column} could not be established.", AccessInheritance.Column);
            return none;
        }

        HashSet<string> Unproven(string why)
        {
            _logger.LogError("[FOLLOW-PARENT] The BFF's read of {Column} is not proven: {Why}. No EMPTY access record is overwritten.",
                AccessInheritance.Column, why);
            return none;
        }
    }

    private sealed class AttributeSecurityRow
    {
        [System.Text.Json.Serialization.JsonPropertyName("IsSecured")]
        public bool? IsSecured { get; set; }
    }

    private sealed class SystemUserIdRow
    {
        [System.Text.Json.Serialization.JsonPropertyName("systemuserid")]
        public Guid SystemUserId { get; set; }
    }

    private sealed class RoleIdRow
    {
        [System.Text.Json.Serialization.JsonPropertyName("roleid")]
        public Guid RoleId { get; set; }
    }

    private sealed class ProfileIdRow
    {
        [System.Text.Json.Serialization.JsonPropertyName("fieldsecurityprofileid")]
        public Guid FieldSecurityProfileId { get; set; }
    }

    private sealed class FieldPermissionRow
    {
        [System.Text.Json.Serialization.JsonPropertyName("entityname")]
        public string? EntityName { get; set; }
    }

    /// <summary>A record's own Secure flag, Access Permission and access record (null: it does not exist). A fault propagates.</summary>
    private sealed record OwnAccess(bool? Secure, int? Permission, string? Marker);

    private async Task<OwnAccess?> ReadOwnAccessAsync(string logical, Guid recordId, CancellationToken ct)
    {
        var query = Query(logical, new[] { IsSecureColumn, AccessPermissionColumn, AccessInheritance.Column });
        query.TopCount = 1;
        query.Criteria.AddCondition(logical + "id", ConditionOperator.Equal, recordId);
        var row = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
        if (row is null)
            return null;
        // A non-empty record is trusted for its own value only; it proves nothing about other records on the table (UAC
        // 2026-10-23: a record-level field share must not prove a column) — see AccessRecordReadableAsync.
        return new OwnAccess(row.GetAttributeValue<bool?>(IsSecureColumn), PermissionOfRow(row),
            row.GetAttributeValue<string>(AccessInheritance.Column));
    }

    private static int? PermissionOfRow(Entity row) =>
        row.Attributes.TryGetValue(AccessPermissionColumn, out var value)
            ? value switch { OptionSetValue o => o.Value, int i => i, _ => null }
            : null;

    /// <summary>One work assignment or project as the job's listing reads it — with its owner (owner decision 2026-10-29: the
    /// root-owner step).</summary>
    private sealed record ListedRecord(string Table, Guid Id, bool? Secure, int? Permission, string? Marker)
    {
        public Guid? OwningTeam { get; init; }
        public Guid? OwningUser { get; init; }
        public Guid? OwningBusinessUnit { get; init; }

        /// <summary>Task 195: a project's regarding pair as listed (projects only; null on work assignments).</summary>
        public string? PairId { get; init; }
        public Guid? PairType { get; init; }
    }

    /// <summary>
    /// Every work assignment and project, with its own flag, Access Permission and access record — paged; past the page
    /// ceiling it throws rather than decide on part of them. Parentless records are listed too: their record keeps what is
    /// their own, so a later filing never mistakes it for something inherited.
    /// </summary>
    private async Task<IReadOnlyList<ListedRecord>> ListRecordsAsync(CancellationToken ct)
    {
        var rows = new List<ListedRecord>();
        foreach (var table in new[] { Project, WorkAssignment })
        {
            var query = new QueryExpression(table)
            {
                ColumnSet = new ColumnSet(table + "id", IsSecureColumn, AccessPermissionColumn, AccessInheritance.Column,
                    OwningTeamColumn, OwningUserColumn, OwningBusinessUnitColumn),
                NoLock = true,
                PageInfo = new PagingInfo { Count = FiledListPageSize, PageNumber = 1 },
            };
            if (table == Project)
                query.ColumnSet.AddColumns(PairIdColumn, PairTypeColumn); // task 195: the filing census

            for (var page = 1; ; page++)
            {
                if (page > FiledListMaxPages)
                    throw new InvalidOperationException(
                        $"{table} still had records to list after {FiledListMaxPages} pages; nothing is decided on part of them.");

                var result = await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
                rows.AddRange(result.Entities.Select(e => new ListedRecord(
                    table, e.Id, e.GetAttributeValue<bool?>(IsSecureColumn), PermissionOfRow(e),
                    e.GetAttributeValue<string>(AccessInheritance.Column))
                {
                    OwningTeam = IdOf(e, OwningTeamColumn),
                    OwningUser = IdOf(e, OwningUserColumn),
                    OwningBusinessUnit = IdOf(e, OwningBusinessUnitColumn),
                    PairId = table == Project ? e.GetAttributeValue<string>(PairIdColumn) : null,
                    PairType = table == Project ? IdOf(e, PairTypeColumn) : null,
                }));
                if (!result.MoreRecords)
                    break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = result.PagingCookie;
            }
        }

        return rows;

        static Guid? IdOf(Entity e, string column) =>
            e.GetAttributeValue<EntityReference>(column)?.Id is { } id && id != Guid.Empty ? id : null;
    }

    /// <summary>Task 195: the Project ↔ Matter N:N's intersect table and its two columns.</summary>
    internal const string ProjectMatterLinkEntity = "sprk_project_sprk_matter";
    private const string ProjectMatterLinkProjectColumn = "sprk_projectid";
    private const string ProjectMatterLinkMatterColumn = "sprk_matterid";

    /// <summary>
    /// Task 195 (#2352), report only: a project's one filing is its regarding pair; the Project ↔ Matter N:N is an
    /// association that confers nothing. This counts where the two disagree, so the backfill and any later drift are seen:
    /// projects with an N:N matter but no pair, and projects whose pair names a matter they have no N:N row with. It writes
    /// nothing and reads the N:N paged under the listing's own bound (<see cref="FiledListPageSize"/> ×
    /// <see cref="FiledListMaxPages"/>). Never throws (cancellation aside): what cannot be read is null, with a problem line.
    /// </summary>
    private async Task<(int? LinkButNoPair, int? PairButNoLink, int? UnknownType)> ProjectFilingCensusAsync(
        IReadOnlyList<ListedRecord> listed, Action<string> problem, CancellationToken ct)
    {
        HashSet<(Guid Project, Guid Matter)> links;
        try
        {
            links = new HashSet<(Guid, Guid)>();
            var query = new QueryExpression(ProjectMatterLinkEntity)
            {
                ColumnSet = new ColumnSet(ProjectMatterLinkProjectColumn, ProjectMatterLinkMatterColumn),
                NoLock = true,
                PageInfo = new PagingInfo { Count = FiledListPageSize, PageNumber = 1 },
            };
            for (var page = 1; ; page++)
            {
                if (page > FiledListMaxPages)
                    throw new InvalidOperationException($"{ProjectMatterLinkEntity} still had rows after {FiledListMaxPages} pages.");

                var result = await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
                foreach (var e in result.Entities)
                {
                    if (GuidOf(e, ProjectMatterLinkProjectColumn) is { } p && GuidOf(e, ProjectMatterLinkMatterColumn) is { } m)
                        links.Add((p, m));
                }

                if (!result.MoreRecords)
                    break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = result.PagingCookie;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "[ROOT-OWNER] The project filing census could not read {Table}; its counts are not reported this run.",
                ProjectMatterLinkEntity);
            problem($"the project filing census could not read {ProjectMatterLinkEntity}");
            return (null, null, null);
        }

        var projects = listed.Where(r => r.Table == Project).ToList();
        var linkedProjects = links.Select(l => l.Project).ToHashSet();
        var linkButNoPair = projects.Count(p =>
            linkedProjects.Contains(p.Id) && (string.IsNullOrWhiteSpace(p.PairId) || p.PairType is null));

        int? pairButNoLink = 0;
        int? unknownType = 0;
        foreach (var p in projects)
        {
            if (string.IsNullOrWhiteSpace(p.PairId))
                continue;
            if (p.PairType is not { } typeRef)
            {
                unknownType++; // an id with no record type: never skipped silently
                continue;
            }

            string? pairTable;
            try
            {
                pairTable = await ReadRecordTypeAsync(_dataverse, _recordTypes, typeRef, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "[ROOT-OWNER] The project filing census could not read the regarding type {TypeRef}.", typeRef);
                problem("the project filing census could not read a project's regarding type");
                pairButNoLink = null;
                unknownType = null;
                break;
            }

            if (pairTable is null)
            {
                unknownType++; // a record type the catalog does not have: never skipped silently
                continue;
            }

            if (pairTable != Matter)
                continue;
            if (!Guid.TryParse(p.PairId, out var matterId) || !links.Contains((p.Id, matterId)))
                pairButNoLink++;
        }

        if (unknownType > 0)
        {
            problem($"the project filing census found {unknownType} project(s) whose regarding record type is missing or not in " +
                    "the record-type catalog; what they are filed under cannot be told");
        }

        if (linkButNoPair > 0 || pairButNoLink > 0)
        {
            _logger.LogInformation("[ROOT-OWNER] Project filing census: {LinkButNoPair} project(s) linked to a matter with no " +
                "filing pair; {PairButNoLink} project(s) filed under a matter with no link row.", linkButNoPair, pairButNoLink);
        }

        return (linkButNoPair, pairButNoLink, unknownType);

        static Guid? GuidOf(Entity e, string column) => e.Attributes.TryGetValue(column, out var value)
            ? value switch
            {
                Guid g when g != Guid.Empty => g,
                EntityReference r when r.Id != Guid.Empty => r.Id,
                _ => null,
            }
            : null;
    }

    // ── Owner decision 2026-10-29: a root follows its family's ownership ─────────────────────────────────────────────────

    /// <summary>
    /// Owner decision 2026-10-29: the switch that turns the root-owner step from report-only into writes. Absent, empty or
    /// unparseable = report-only (an opt-in, set only after a report-only run has been read and the owner gives the go). It
    /// writes only together with <see cref="SecureChildReconciliationJob.OrdinaryMovesWritesEnabledConfigKey"/> (fix round,
    /// A-F1): a root's documents expect the container of the root's OWNING business unit, so a cross-unit re-own moves where
    /// the family's files are expected, and only the ordinary-moves pass moves them. With this switch alone the step stays
    /// report-only and warns. The recent-changes emergency stop
    /// (<see cref="SecureChildReconciliationJob.RecentChangesWritesEnabledConfigKey"/> = false) stops it too.
    /// </summary>
    internal const string RootOwnerWritesEnabledConfigKey = "SecureRoot:Inheritance:RootOwnerWritesEnabled";

    /// <summary>The most roots the root-owner step plans or re-owns a run (only roots that reach a plan or a write count);
    /// the rest are deferred, and the run's cursor carries them to the next run.</summary>
    internal const int MaxRootReownsPerRun = 25;

    /// <summary>
    /// Fix round (B-F2): the most roots whose family owner the step RESOLVES a run; the rest are deferred, and the cursor
    /// carries them. One resolve reads the root's row, what an invoice or event it names belongs to, its parents, and a team
    /// or two: about six requests, so a little over 1,200 a run at this bound (fewer with the per-run lookup cache). The job
    /// runs every 5 minutes, and Dataverse's service-protection limit is 6,000 requests per user in a 5-minute window, so
    /// this step stays near a fifth of it and leaves the rest for the job's other passes and the BFF's other app-only traffic.
    /// </summary>
    internal const int MaxRootResolvesPerRun = 200;

    /// <summary>The root-owner step's reason codes (its <c>rootOwners</c> lines and problems).</summary>
    internal const string ReasonRootOwnerUnresolved = "sdap.inherit.root_owner_unresolved";
    internal const string ReasonRootOwnerNamedTeam = "sdap.inherit.root_owner_named_team";
    internal const string ReasonRootOwnerNotWritten = "sdap.inherit.root_owner_not_written";

    private const string OwningBusinessUnitColumn = "owningbusinessunit";

    /// <summary>
    /// Owner decision 2026-10-29 ("whatever the ownership, the family members have the same ownership"; amends "a root's own
    /// ownership is provisioning's" for ORDINARY roots — Make Secure and Remove Secure stay provisioning's): every listed work
    /// assignment and project whose <c>sprk_issecure</c> is exactly <c>false</c>, projects first, starting after
    /// <paramref name="resumeAfter"/> and wrapping round —
    /// <list type="bullet">
    /// <item>FILED, owned by a person or by the default team of a business unit other than its family's answer: re-owned to
    /// that answer — the question a BFF create asks for the same row (<see cref="ExistingRootOwnerQuestionAsync"/>: a work
    /// assignment's lookups, an invoice's or event's matter and project first; a project's pair): its matter's unit, then its
    /// project's, else the invoice's or event's.</item>
    /// <item>UNFILED and owned by a person: re-owned to that person's business-unit team
    /// (<c>RecordOwnershipContext.ForUserTeam</c>), the unit it already sits in. A project whose pair is empty, or names a
    /// record that no longer exists, is unfiled and is not excluded (decision 2026-10-30). An unfiled root owned by any team
    /// is left alone.</item>
    /// <item>Never: a root owned in the Secure Record unit, under a secure parent, or whose family answer is the Secure team
    /// (the securing loop's); a root owned by a named (non-default) team is reported, not moved; a root already owned by its
    /// family's team is in step (decided before anything about its owner is read or refused).</item>
    /// </list>
    /// A refusal or an unreadable filing writes nothing and is reported. Writes go through
    /// <see cref="SecureChildReconciler.ReownFiledRootAsync"/> (its own Secure, flag and If-Match guards). Bounded: at most
    /// <see cref="MaxRootResolvesPerRun"/> resolves and <see cref="MaxRootReownsPerRun"/> plans or writes a run (a refusal
    /// before the plan does not count); past either bound the run stops, and its cursor (the last root it reached) is where the
    /// next run continues. Report-only plans are passed to the resolver as planned owners, so a work assignment under a
    /// project planned here is planned as it would be written. Never throws (cancellation aside).
    /// </summary>
    /// <remarks>The root's own <c>sprk_containerid</c> is never changed, but its documents' EXPECTED container follows its
    /// owning business unit (<c>RecordContainerResolver</c>), so a cross-unit re-own (<c>crossUnit</c>) leaves its documents for
    /// the ordinary-moves pass to move: why writes need both switches (<see cref="RootOwnerWritesEnabledConfigKey"/>).
    /// External access grants are not changed.</remarks>
    private async Task<FollowParentsRootOwners> FollowFamilyOwnersAsync(
        IReadOnlyList<ListedRecord> listed, IReadOnlyDictionary<(string Table, Guid Id), SecureParentsAnswer> answers,
        List<(string Table, Guid Id)> changedParents, (string Table, Guid Id)? resumeAfter, Action<string> problem,
        CancellationToken ct)
    {
        var stopped = bool.TryParse(_configuration[SecureChildReconciliationJob.RecentChangesWritesEnabledConfigKey], out var recent)
                      && !recent;
        var rootSwitch = bool.TryParse(_configuration[RootOwnerWritesEnabledConfigKey], out var enabled) && enabled;
        var movesSwitch = bool.TryParse(_configuration[SecureChildReconciliationJob.OrdinaryMovesWritesEnabledConfigKey], out var moves)
                          && moves;
        var writes = !stopped && rootSwitch && movesSwitch;
        if (!stopped && rootSwitch && !movesSwitch)
        {
            _logger.LogWarning(
                "[ROOT-OWNER] {RootSwitch} is true but {MovesSwitch} is not, so the root-owner step stays REPORT-ONLY: a re-owned " +
                "root's documents expect the container of its new business unit, and only the ordinary-moves pass moves them. " +
                "Set {MovesSwitchAgain} to true as well for the step to write.",
                RootOwnerWritesEnabledConfigKey, SecureChildReconciliationJob.OrdinaryMovesWritesEnabledConfigKey,
                SecureChildReconciliationJob.OrdinaryMovesWritesEnabledConfigKey);
        }

        int planned = 0, written = 0, refused = 0, reported = 0, deferred = 0, crossUnit = 0, withGrants = 0, grantsUnread = 0;
        int resolves = 0, attempts = 0;
        (string Table, Guid Id)? cursor = null;
        var lines = new List<object>();
        FollowParentsRootOwners Summary() => new()
        {
            WritesEnabled = writes,
            Planned = planned,
            Written = written,
            Refused = refused,
            Reported = reported,
            Deferred = deferred,
            CrossUnit = crossUnit,
            WithGrants = withGrants,
            GrantsUnread = grantsUnread,
            Resolved = resolves,
            Cursor = cursor,
            Changes = lines,
        };

        var ordinary = listed.Where(r => r.Secure == false)
            .OrderBy(r => RootRank(r.Table)).ThenBy(r => r.Id).ToList();
        if (ordinary.Count == 0)
            return Summary();

        // Fix round (B-F2): continue after the last root the previous run reached, and wrap round.
        var start = resumeAfter is { } after ? ordinary.FindIndex(r => CompareRootKey((r.Table, r.Id), after) > 0) : 0;
        if (start < 0)
            start = 0;
        var ordered = ordinary.Skip(start).Concat(ordinary.Take(start)).ToList();

        Guid? secureBu;
        try
        {
            var bu = await Sprk.Bff.Api.Infrastructure.Dataverse.SecureRecordOwnerTeam.ResolveSecureBusinessUnitAsync(_dataverse, _configuration, ct)
                .ConfigureAwait(false);
            if (bu.Ambiguous)
            {
                problem($"no root was re-owned to its family: more than one business unit carries the Secure Record name ({ReasonRootOwnerUnresolved})");
                return Summary();
            }

            secureBu = bu.Id;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "[ROOT-OWNER] The Secure Record business unit could not be read; no root is re-owned this run.");
            problem($"no root was re-owned to its family: the Secure Record business unit could not be read ({ReasonRootOwnerUnresolved})");
            return Summary();
        }

        var teams = new Dictionary<Guid, (Guid? BusinessUnit, bool IsDefault)>();
        var plannedTeams = new Dictionary<RecordOwnershipParent, Guid>();
        var lookupCache = new RecordOwnerLookupCache(); // fix round (B-F2 cost): one per run, handed to every question
        for (var index = 0; index < ordered.Count; index++)
        {
            var row = ordered[index];
            if (!answers.TryGetValue((row.Table, row.Id), out var answer))
                continue;
            // Under a secure parent (or one above it): the securing loop's, never this step's.
            if (answer.HasSecureParent || answer.DirectParents.Any(p => p.EffectiveSecure))
                continue;
            if (secureBu is { } owned && row.OwningBusinessUnit == owned)
                continue;
            if (!answer.IsKnown)
            {
                Refuse(row, row.OwningTeam is null ? "user" : "team", row.OwningBusinessUnit,
                    $"what it is filed under could not be told ({answer.Unverifiable})");
                continue;
            }

            if (row.OwningTeam is null && row.OwningUser is null)
            {
                Refuse(row, null, row.OwningBusinessUnit, "its owner could not be read");
                continue;
            }

            if (resolves >= MaxRootResolvesPerRun)
            {
                Stop(index);
                break;
            }

            resolves++;
            var from = row.OwningTeam is null ? "user" : "team";
            Guid? fromUnit = row.OwningBusinessUnit;
            RecordOwnerResolution owner;
            bool filed;
            try
            {
                // B-F3: the question a BFF create asks for this row, as it is filed now.
                var asked = await ExistingRootOwnerQuestionAsync(row.Table, row.Id, ct).ConfigureAwait(false);
                if (asked.Undetermined is { } undetermined)
                {
                    Refuse(row, from, fromUnit, $"what it is filed under could not be told ({undetermined})");
                    continue;
                }

                filed = asked.Question!.Parents.Count > 0;
                if (!filed && row.OwningTeam is not null)
                    continue; // an unfiled root owned by a team is left alone

                var question = (filed ? asked.Question : RecordOwnershipContext.ForUserTeam(row.OwningUser!.Value))
                    with
                { LookupCache = lookupCache };
                if (!writes && plannedTeams.Count > 0)
                    question = question with { PlannedOwningTeams = new Dictionary<RecordOwnershipParent, Guid>(plannedTeams) };
                owner = await _ownership.ResolveOwnerAsync(question, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "[ROOT-OWNER] {Table} {Id}: its family's owner could not be resolved.", row.Table, row.Id);
                Refuse(row, from, fromUnit, "its family's owner could not be read");
                continue;
            }

            if (owner.IsSecureOwner)
                continue; // the securing loop's
            if (!owner.IsOwned || owner.OwningTeamId is not { } target)
            {
                Refuse(row, from, fromUnit, $"{owner.Reason ?? "no team was resolved for its family"} ({owner.RefusalCode})");
                continue;
            }

            // In step BEFORE anything about its current owner is read or refused (fix round, F2).
            if (row.OwningTeam == target)
                continue;

            try
            {
                if (row.OwningTeam is { } team)
                {
                    var facts = await TeamFactsAsync(team).ConfigureAwait(false);
                    fromUnit = facts.BusinessUnit;
                    if (secureBu is { } secure && facts.BusinessUnit == secure)
                        continue;
                    if (!facts.IsDefault)
                    {
                        reported++;
                        Line(row, "team", fromUnit, null, null, "reported", ReasonRootOwnerNamedTeam,
                            "owned by a team that is not a business unit's default team; not moved");
                        continue;
                    }

                    from = "defaultTeam";
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "[ROOT-OWNER] {Table} {Id}: its owning team could not be read.", row.Table, row.Id);
                Refuse(row, "team", fromUnit, "its owning team could not be read");
                continue;
            }

            Guid? toUnit;
            try
            {
                toUnit = (await TeamFactsAsync(target).ConfigureAwait(false)).BusinessUnit;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "[ROOT-OWNER] Team {Team} could not be read.", target);
                Refuse(row, from, fromUnit, $"team {target:D} could not be read");
                continue;
            }

            if (toUnit is null || (secureBu is { } secureTarget && toUnit == secureTarget))
                continue; // never into the Secure Record unit (and a team with no unit is no answer)
            if (row.OwningTeam is not null && fromUnit == toUnit)
                continue; // the default team of its family's own unit: in step

            if (attempts >= MaxRootReownsPerRun)
            {
                Stop(index);
                break;
            }

            attempts++;
            // A-F1: a re-own into another unit moves where its documents are expected; the ordinary-moves pass moves them.
            if (fromUnit != toUnit)
                crossUnit++;
            await CountGrantsAsync(row).ConfigureAwait(false);
            var reason = filed ? "follows its filing" : "follows its person's business unit";
            if (!writes)
            {
                planned++;
                if (row.Table == Project)
                    plannedTeams[new RecordOwnershipParent(Project, row.Id)] = target;
                Line(row, from, fromUnit, target, toUnit, "planned", null, reason);
                continue;
            }

            var result = await _secureChildren.ReownFiledRootAsync(row.Table, row.Id, target, ct).ConfigureAwait(false);
            switch (result.Outcome)
            {
                case OrdinaryRowReownOutcome.Reowned:
                    written++;
                    _logger.LogInformation("[ROOT-OWNER] {Table} {Id} re-owned to team {Team} (its family's owner).",
                        row.Table, row.Id, target);
                    Line(row, from, fromUnit, target, toUnit, "written", null, reason);
                    if (row.Table == Project && !changedParents.Contains((Project, row.Id)))
                        changedParents.Add((Project, row.Id));
                    break;
                case OrdinaryRowReownOutcome.AlreadyOwned:
                    break;
                default:
                    refused++;
                    Line(row, from, fromUnit, target, toUnit, "refused", ReasonRootOwnerNotWritten, $"{result.Outcome}: {result.Detail}");
                    problem($"{row.Table}:{row.Id:D}: not re-owned to its family's team {target:D}: {result.Outcome} {result.Detail} ({ReasonRootOwnerNotWritten})");
                    break;
            }
        }

        if (deferred > 0)
        {
            _logger.LogInformation("[ROOT-OWNER] {Deferred} root(s) past this run's bounds ({MaxResolves} resolves, {MaxReowns} " +
                "re-owns); the next run continues after {Cursor}.", deferred, MaxRootResolvesPerRun, MaxRootReownsPerRun,
                cursor is { } c ? $"{c.Table}:{c.Id:D}" : "the start");
        }

        return Summary();

        // The bound stops the run at ordered[at]: it and every root after it are deferred, and the next run continues after
        // the last root this one reached.
        void Stop(int at)
        {
            deferred = ordered.Count - at;
            cursor = at > 0 ? (ordered[at - 1].Table, ordered[at - 1].Id) : resumeAfter;
        }

        void Line(ListedRecord row, string? fromType, Guid? fromUnitId, Guid? toTeam, Guid? toUnitId, string state, string? code, string reason)
        {
            if (lines.Count < MaxChangeLines)
            {
                lines.Add(new
                {
                    table = row.Table,
                    id = row.Id,
                    from = new { owner = fromType, unit = fromUnitId },
                    to = toTeam is null ? null : new { team = toTeam, unit = toUnitId },
                    state,
                    reasonCode = code,
                    reason,
                });
            }
        }

        void Refuse(ListedRecord row, string? fromType, Guid? fromUnitId, string reason)
        {
            refused++;
            Line(row, fromType, fromUnitId, null, null, "refused", ReasonRootOwnerUnresolved, reason);
            problem($"{row.Table}:{row.Id:D}: not re-owned to its family: {reason} ({ReasonRootOwnerUnresolved})");
        }

        async Task<(Guid? BusinessUnit, bool IsDefault)> TeamFactsAsync(Guid team)
        {
            if (teams.TryGetValue(team, out var known))
                return known;
            var query = new QueryExpression("team") { ColumnSet = new ColumnSet("businessunitid", "isdefault"), TopCount = 1, NoLock = true };
            query.Criteria.AddCondition("teamid", ConditionOperator.Equal, team);
            var found = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
            var facts = (found?.GetAttributeValue<EntityReference>("businessunitid")?.Id is { } unit && unit != Guid.Empty ? unit : (Guid?)null,
                found?.GetAttributeValue<bool?>("isdefault") == true);
            teams[team] = facts;
            return facts;
        }

        // Reported only (counts, no ids): this step does not change a root's external access grants.
        async Task CountGrantsAsync(ListedRecord row)
        {
            try
            {
                var query = new QueryExpression(SecureChildReconciler.GrantTable)
                {
                    ColumnSet = new ColumnSet(SecureChildReconciler.GrantTable + "id"),
                    TopCount = 1,
                    NoLock = true,
                };
                query.Criteria.AddCondition(row.Table, ConditionOperator.Equal, row.Id);
                if ((await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.Count > 0)
                    withGrants++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "[ROOT-OWNER] The external access grants of {Table} {Id} could not be counted.", row.Table, row.Id);
                grantsUnread++;
            }
        }
    }

    /// <summary>The root-owner step's order: projects first (a work assignment under a project re-owned here follows it in the
    /// same run), then by id.</summary>
    private static int RootRank(string table) => table == Project ? 0 : 1;

    private static int CompareRootKey((string Table, Guid Id) left, (string Table, Guid Id) right)
    {
        var rank = RootRank(left.Table).CompareTo(RootRank(right.Table));
        return rank != 0 ? rank : left.Id.CompareTo(right.Id);
    }

    /// <summary>
    /// Fix round (B-F3): the owner question a BFF create asks for an EXISTING root, read from its row as it is filed now — a work
    /// assignment's ownership lookups, the matters and projects its invoice or event belongs to ranked first
    /// (<see cref="OwnerLookupsThroughIntermediatesAsync(IGenericEntityService, ILogger, string, IEnumerable{KeyValuePair{string, RecordOwnershipParent}}, CancellationToken, bool)"/>,
    /// as <c>RecordCreationService</c> and the resolver's look-through derive it); a project's pair alone
    /// (<see cref="ExistingPairParentAsync"/>: a project is filed only through its pair, and one naming a deleted record is
    /// filed under nothing). A question with no parents is "unfiled". <c>Undetermined</c>: the row is gone, its pair names a
    /// record that cannot be told, or what its invoice or event belongs to cannot be read. A Dataverse fault reading the row
    /// itself propagates.
    /// </summary>
    private async Task<(RecordOwnershipContext? Question, string? Undetermined)> ExistingRootOwnerQuestionAsync(
        string table, Guid id, CancellationToken ct)
    {
        var query = new QueryExpression(table) { ColumnSet = new ColumnSet(true), TopCount = 1, NoLock = true };
        query.Criteria.AddCondition(table + "id", ConditionOperator.Equal, id);
        var row = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
        if (row is null)
            return (null, "the record could not be read");

        var pairId = RecordOwnershipContext.PairIdOf(row);
        if (PairNamesAParentOnItsOwn(table))
        {
            var pair = await ExistingPairParentAsync(_dataverse, table, pairId,
                row.GetAttributeValue<EntityReference>(PairTypeColumn)?.Id, committed: false, ct).ConfigureAwait(false);
            if (pair.Undetermined is { } undetermined)
                return (null, undetermined);
            var pairLookups = pair.Parent is { } parent
                ? new[] { KeyValuePair.Create(PairIdColumn, (RecordOwnershipParent?)parent) }
                : Array.Empty<KeyValuePair<string, RecordOwnershipParent?>>();
            return (RecordOwnershipContext.ForRow(table, pairLookups, pairId), null);
        }

        var lookups = RecordOwnershipContext.LookupsOf(row).ToList();
        var through = await OwnerLookupsThroughIntermediatesAsync(_dataverse, _logger, table, lookups, ct).ConfigureAwait(false);
        if (through.Fault is { } fault)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(fault).Throw();
        if (through.Unverifiable is { } unverifiable)
            return (null, unverifiable);
        return (RecordOwnershipContext.ForRow(table, through.Lookups.Concat(lookups), pairId), null);
    }
}
