using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Signals.Actions;

namespace Sprk.Bff.Api.Services.Signals;

// =====================================================================================================================
// spaarke-intake-pipeline-r1 task 025 (FR-11; owner decision 2026-11-30 "Claim is a server-described capability"; design and review
// pins: projects/spaarke-intake-pipeline-r1/notes/claim-capability-design.md).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: IntakeApprovalService owns the intake claim chain (checks and the conditional write); the intake-only claim route
//     (retired here) was its only entry; SignalCoreRecordAccess authorizes a Signal as the caller; the billing row annotation
//     (SignalReadService.ApplyInvoiceReview) is the precedent for a server-set row member.
//   Extension: this file adds ONE narrow interface resolved by the Signal's core table, with no registry or plugin mechanism: DI holds
//     the implementations and WorkItemClaims.HandlerFor picks the one for a core table. The intake chain is its first implementation.
//   Task 015b adds one more optional member to the same per-core-table interface (ReadRefusedEditsAsync, default: none) instead of a second
//     interface: the intake approval item must show the edits left to make by hand, the plan route already asks this handler about the
//     same record, and a new interface would add a DI registration (ADR-010) for one read.
//   Cost of doing nothing: Claim stays host-wired, so the Console Worklist row cannot show it, the Record Decisions dialog and Copilot each
//     need their own wiring, and no surface can show who holds an item, so a team queue cannot be worked.
// =====================================================================================================================

/// <summary>The claim states a Work Item row can carry (a closed set, decided on the server against the caller).</summary>
public static class WorkItemClaimStates
{
    /// <summary>Nobody holds the item: the caller may claim it.</summary>
    public const string Unclaimed = "unclaimed";

    /// <summary>The caller holds the item (the claimer is the caller's own contact).</summary>
    public const string Mine = "mine";

    /// <summary>Someone else holds the item.</summary>
    public const string Other = "other";
}

/// <summary>
/// The claim of a Decide-lane Work Item as the caller sees it: the worklist row's <c>claim</c> member (task 025). Present only on an
/// open Decide row whose item needs a claim; absent (not serialized) on every other row.
/// </summary>
/// <param name="State">One of <see cref="WorkItemClaimStates"/>.</param>
/// <param name="ClaimedByName">The claimer's display name from the caller's OWN read of the core record (the formatted value of its
/// claimer column): a name only, never an id or an address. Null, and not serialized, when nobody holds it, when the caller holds it, or
/// when the caller's read carries no display text for it (masked or secured).</param>
/// <param name="CanClaim">Meaningful only for <see cref="WorkItemClaimStates.Unclaimed"/>: true when the caller could claim the item
/// right now (the same checks the claim write runs: record Read and Write, owning team, one linked contact, a claimable stage), so a client
/// offers Claim only to someone who can use it. The claim write stays the authority. Not serialized when false.</param>
/// <param name="ClaimabilityUnknown">True on an <see cref="WorkItemClaimStates.Unclaimed"/> claim whose "can the caller claim it" answer could not be read
/// (a faulted owning-team read or rights probe): <c>CanClaim</c> is then false, so the decision plan keeps its unsatisfied claim gate, but the worklist
/// must NOT treat the item as "waiting on others": it stays in the Decide lane with no claim member. Never serialized (server-side only).</param>
public sealed record WorklistClaim(
    string State,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ClaimedByName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CanClaim = false,
    [property: JsonIgnore] bool ClaimabilityUnknown = false);

/// <summary>
/// One prerequisite of a decision plan (task 025): something the caller must do before the plan's actions can be taken. The plan's
/// <c>prerequisites</c> member lists them; it is absent when there are none.
/// </summary>
/// <param name="Kind">A closed set: <see cref="ClaimKind"/> only. A client ignores a kind it does not know.</param>
/// <param name="Satisfied">True when the caller already holds what the prerequisite asks for.</param>
/// <param name="ClaimedByName">As <see cref="WorklistClaim.ClaimedByName"/>: the holder's display name when someone else holds it.</param>
/// <param name="ClaimedByOther">True when someone else holds it, whether or not the caller's read carries their name (the row's
/// <see cref="WorkItemClaimStates.Other"/>), so a masked holder is never shown as "unclaimed". Not serialized when false.</param>
/// <param name="CanClaim">As <see cref="WorklistClaim.CanClaim"/>: true when the item is unclaimed and the caller could claim it now.
/// Not serialized when false.</param>
public sealed record DecisionPlanPrerequisite(
    string Kind,
    bool Satisfied,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ClaimedByName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ClaimedByOther = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CanClaim = false)
{
    /// <summary>The item must be claimed by the caller before it is decided.</summary>
    public const string ClaimKind = "claim";

    /// <summary>The plan's prerequisite for <paramref name="claim"/>: satisfied when the caller holds it; held by another (with the
    /// name only when the caller's read gave one) when the row says <see cref="WorkItemClaimStates.Other"/>.</summary>
    public static DecisionPlanPrerequisite ForClaim(WorklistClaim claim)
    {
        var other = claim.State == WorkItemClaimStates.Other;
        return new(ClaimKind, claim.State == WorkItemClaimStates.Mine, other ? claim.ClaimedByName : null, other,
            claim.State == WorkItemClaimStates.Unclaimed && claim.CanClaim);
    }
}

/// <summary>
/// One edit left for the attorney to make by hand, as the decision plan shows it (task 015b, FR-09f): its plan index, the closed reason
/// code and the pinned topic id. Never clause, plan or engine text (ADR-015); the client maps the code to a label from its own closed table.
/// </summary>
/// <param name="Index">The edit's 0-based index in the plan it was refused from, for diagnostics only. It is NOT the clause table's row
/// number (the table numbers its rows 1..N) and a client must not show it as one.</param>
/// <param name="Code">The closed reason code (the engine's <c>EDIT_REFUSAL_CODES</c>, or <c>edit_invalid</c>).</param>
/// <param name="TopicId">The pinned standard's topic id; null, and not serialized, when the edit named none.</param>
/// <param name="Subject">Task 021c-3: the 0-based subject document the edit is in, when the run reviewed several (each subject numbers
/// its edits from 0, so <see cref="Index"/> is unique only within a subject); null, and not serialized, for a run with one.</param>
public sealed record DecisionPlanRefusedEdit(
    int Index,
    string Code,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TopicId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Subject = null);

/// <summary>
/// The edits of an intake request's run that were NOT applied, as the decision plan's <c>refusedEdits</c> member shows them before the
/// attorney approves (task 015b). <see cref="Count"/> is exact; <see cref="Edits"/> is the stored list, which the run caps, so
/// <see cref="Shown"/> can be smaller than <see cref="Count"/> (the clause table filed with the outputs has every row).
/// </summary>
/// <param name="Count">How many edits were left for the attorney to make by hand (exact).</param>
/// <param name="Shown">How many of them <see cref="Edits"/> lists.</param>
/// <param name="Edits">The listed edits.</param>
public sealed record DecisionPlanRefusedEdits(int Count, int Shown, IReadOnlyList<DecisionPlanRefusedEdit> Edits);

/// <summary>The answer of <see cref="IWorkItemClaimHandler.ReadRefusedEditsAsync"/>: whether the read was answered, and the edits (null
/// when the item has none to show). An unanswered read is a fault: the plan route fails closed rather than show a plan without them.</summary>
public sealed record WorkItemRefusedEditsRead(bool Answered, DecisionPlanRefusedEdits? Edits)
{
    /// <summary>The item has nothing to show.</summary>
    public static readonly WorkItemRefusedEditsRead None = new(true, null);

    /// <summary>The read could not be answered.</summary>
    public static readonly WorkItemRefusedEditsRead Unanswered = new(false, null);
}

/// <summary>How a claim ended. Every value but <see cref="Claimed"/> wrote nothing.</summary>
public enum WorkItemClaimOutcome
{
    /// <summary>The caller now holds the item (it may already have held it: nothing new written).</summary>
    Claimed,

    /// <summary>A record check failed, or the core record is not one this handler claims: the uniform 404, the same bytes as an
    /// unknown Signal id.</summary>
    NotFound,

    /// <summary>The caller passed the record checks but may not claim (not in the owning team, no single linked contact): 403.</summary>
    Forbidden,

    /// <summary>Someone else holds it, or the claim lost a race: 409.</summary>
    AlreadyClaimed,

    /// <summary>The item is not waiting for a claim: 409.</summary>
    WrongState,

    /// <summary>Claiming is switched off (a kill switch, checked after the record checks): 503.</summary>
    Disabled,

    /// <summary>A read or the write failed after the checks; nothing was written (or, after a timeout, a retry converges): 503.</summary>
    Unavailable,
}

/// <summary>A handler's answer: the outcome, the handler's own existing reason code (ADR-019) and a fixed detail. A
/// <see cref="WorkItemClaimOutcome.NotFound"/> carries neither: the route answers the uniform 404 for it.</summary>
public sealed record WorkItemClaimResult(WorkItemClaimOutcome Outcome, string? ReasonCode = null, string? Detail = null)
{
    public static readonly WorkItemClaimResult Claimed = new(WorkItemClaimOutcome.Claimed);

    public static readonly WorkItemClaimResult NotFound = new(WorkItemClaimOutcome.NotFound);
}

/// <summary>
/// The claim of the Decide-lane Work Items whose core record is in <see cref="CoreTable"/> (task 025). Narrow on purpose: one
/// implementation per core table, picked by <see cref="WorkItemClaims.HandlerFor"/>; no registry, no plugin mechanism.
/// </summary>
/// <remarks>
/// <para><b>The one fact.</b> <see cref="DescribeAsync"/> is the ONLY answer to "does this item need a claim, and who holds it": the
/// worklist row's <c>claim</c> (SignalReadService) and the decision plan's <c>prerequisites</c> (DecisionCapability) both come from it, so
/// they cannot disagree. It reads the core records AS THE CALLER (the caller-identity client given), never app-only, and nothing is
/// cached across callers.</para>
/// <para><b>The claim.</b> <see cref="ClaimAsync"/> is reached only after the Signal itself was authorized as the caller
/// (SignalCoreRecordAccess); the core id it gets is the Signal's own core link, read on the server, never a client value.</para>
/// </remarks>
public interface IWorkItemClaimHandler
{
    /// <summary>The core table (logical name) whose Work Items this handler claims.</summary>
    string CoreTable { get; }

    /// <summary>
    /// The claim of each of <paramref name="coreIds"/> that needs one, as the caller sees it. An id that is absent from the answer needs
    /// no claim (or the caller's read did not return it). Null when the caller's read could not be answered (a fault): the caller of
    /// this member decides how that fails closed. Never throws except for the caller's own cancellation: a fault is null.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, WorklistClaim>?> DescribeAsync(
        IDataverseUserClient caller, IReadOnlyCollection<Guid> coreIds, CancellationToken ct);

    /// <summary>
    /// The edits left for the attorney to make by hand on the item whose core record is <paramref name="coreId"/>, for the decision plan
    /// (task 015b). Called only after the plan route authorized the Signal and its core record as the caller AND <see cref="DescribeAsync"/>
    /// described the record, so it is read-only information for any reader of the plan (no claim needed). Default: none. Never throws
    /// except for the caller's own cancellation: a fault is <see cref="WorkItemRefusedEditsRead.Unanswered"/>.
    /// </summary>
    Task<WorkItemRefusedEditsRead> ReadRefusedEditsAsync(Guid coreId, CancellationToken ct) => Task.FromResult(WorkItemRefusedEditsRead.None);

    /// <summary>
    /// Whether items of this kind can have such edits at all: a fact about the handler, never about one item (#4478). When true, the plan
    /// tells an external or unresolved caller, for every item of the kind that <see cref="DescribeAsync"/> described, that they are not
    /// listed, without reading them, and is unavailable when who the caller is cannot be read. When false, <see cref="ReadRefusedEditsAsync"/>
    /// is not called for anyone, so a handler that overrides it answers true. Default: false, as that member's default is none.
    /// </summary>
    bool CanHaveRefusedEdits => false;

    /// <summary>Claims <paramref name="coreId"/> for the caller of <paramref name="http"/>, running the handler's own checks as that
    /// caller first. Never throws for a refusal or a fault.</summary>
    Task<WorkItemClaimResult> ClaimAsync(HttpContext http, Guid coreId, CancellationToken ct);
}

/// <summary>Picks the claim handler of a Work Item (task 025): the THE rule for which items can need a claim at all.</summary>
public static class WorkItemClaims
{
    /// <summary>
    /// The handler for a Signal in <paramref name="lane"/> whose core record is in <paramref name="coreTable"/>: only a Decide-lane item
    /// can need a claim, and only one whose core table has a handler. Null otherwise (no claim; the claim route answers the uniform 404).
    /// </summary>
    public static IWorkItemClaimHandler? HandlerFor(IEnumerable<IWorkItemClaimHandler>? handlers, DecisionLane? lane, string? coreTable) =>
        handlers is null || lane != DecisionLane.Decide || string.IsNullOrWhiteSpace(coreTable)
            ? null
            : handlers.FirstOrDefault(h => string.Equals(h.CoreTable, coreTable, StringComparison.OrdinalIgnoreCase));
}
