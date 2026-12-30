namespace Sprk.Bff.Api.Services.Communication.Access;

/// <summary>
/// Owns the Direct 1:1 thread topology's access mechanics (task 043 / FR-09): find-or-create the
/// <c>sprk_communicationthread</c> for an ordered participant pair, read a Direct thread's explicit
/// two-party participant list, and grant a Direct-thread message the Read access it needs to be visible
/// through the impersonated read path (task 050).
/// </summary>
/// <remarks>
/// <para><b>Mechanism (owner decision 2026-07-16, <c>notes/access-model-decision.md</c>): narrow Dataverse
/// OWNERSHIP + "Manage access" (POA) shares — NOT a new grant table.</b> A Direct thread is owned
/// (<c>ownerid</c>) by the participant who started it; the other participant is added via the OOB
/// GrantAccess/POA mechanism (the SAME mechanism <c>PlaybookSharingService</c> already uses for playbook
/// team-sharing). "Who are this Direct thread's two participants" is therefore always exactly
/// <c>{ownerid} ∪ {POA-shared systemuser principals}</c> — no second source of truth, no new schema.</para>
/// <para><b>Why per-MESSAGE grants too (the CRITICAL RISK this task closes).</b>
/// <c>sprk_communication</c> Read is User-level and every <c>sprk_communication</c> row is created by the
/// app-only Dataverse identity (neither the thread owner nor the counterparty is the row's <c>ownerid</c>),
/// so a Direct-thread message is invisible to BOTH participants under impersonation unless explicitly
/// shared. <see cref="GrantMessageAccessAsync"/> is the fix: called once, right after a message is
/// persisted into a Direct-topology thread (both the outbound send path and the inbound ingest path),
/// it grants Read access on that ONE message to the thread's current explicit participants.</para>
/// <para><b>Component Justification (CLAUDE.md §11).</b> (1) Existing — the GrantAccess/POA pattern is
/// proven in this codebase (<c>PlaybookSharingService</c>); a generic Web API singleton
/// (<c>DataverseWebApiService</c>) already hosts the messaging read path's HTTP plumbing. (2) Extension —
/// this service is the ONE place the "who are this Direct thread's two participants" computation lives;
/// it is consumed by <see cref="Membership.IThreadExplicitParticipantReader"/> (the derived authorized set),
/// the find-or-create endpoint (dedup), AND the message-grant hook — one component, three call sites, no
/// duplicated POA logic. (3) Cost-of-doing-nothing — without it, a Direct thread has no membership source
/// (FR-09 fails) and a sent Direct-thread message is unreadable by its own participants (the CRITICAL RISK
/// task 043 was scoped to close).</para>
/// </remarks>
public interface IDirectThreadAccessService
{
    /// <summary>
    /// Finds an existing Direct thread between <paramref name="callerSystemUserId"/> and
    /// <paramref name="otherSystemUserId"/> (either direction — ownership is not order-significant for
    /// reuse) or creates a new one (owned by the caller, no ADR-024 regarding anchor, shared to the other
    /// participant via GrantAccess). Starting a 1:1 with the same person twice reuses the SAME thread — no
    /// duplicate.
    /// </summary>
    Task<Guid> FindOrCreateDirectThreadAsync(
        Guid callerSystemUserId,
        Guid otherSystemUserId,
        CancellationToken ct = default);

    /// <summary>
    /// Returns the thread's explicit Direct-topology participants (<c>ownerid</c> ∪ POA-shared systemuser
    /// principals). Returns EMPTY for a non-Direct (or unknown) thread — this is the topology gate that
    /// keeps Open/record-anchored threads unaffected (they derive membership from ADR-034, not this seam).
    /// uac-r2 198 pass 2 item 7: a POA share counts only with the Read bit, and a share-read fault THROWS (the former ACS
    /// membership reconcile retries rather than removing the other participant).
    /// </summary>
    Task<IReadOnlyList<Guid>> GetParticipantSystemUserIdsAsync(Guid threadId, CancellationToken ct = default);

    /// <summary>
    /// Grants Read access on <paramref name="communicationId"/> so the audience of the thread it joined can see it under
    /// the impersonated read (task 050). The audience is <paramref name="assignment"/>'s, fixed when the message joined the
    /// thread (#1629: the thread's type and lookups are not re-read here, so its owner cannot redirect the grant):
    /// <b>Direct</b> → the thread's explicit two-party list (<c>ownerid</c> ∪ POA-shared principal, task 043);
    /// <b>record</b> → the systemusers the anchor record's user lookups name, and the members of every team a lookup names
    /// (task 052 / FR-11), EXCEPT the team that owns the MESSAGE, whose members already read it (#1629 F-A, F2); the
    /// anchor's own owner team is expanded when it is not the message's owner; <b>none</b> → nothing. Never on a secure
    /// message (task 149): a Secure-team-owned message is granted to nobody. Best-effort / non-fatal (NFR-02): failures are
    /// logged and swallowed — the message already persisted; a missed grant degrades to "not yet visible".
    /// </summary>
    Task GrantMessageAccessAsync(Guid communicationId, ThreadAssignment assignment, CancellationToken ct = default);

    /// <summary>
    /// #4501: grants Read on the stored attachments (the <c>sprk_communicationattachment</c> rows and their <c>sprk_document</c>
    /// copies) of a Direct-joined message the Direct-message owner team does NOT own, to the users who hold Read on the message
    /// itself. A message that team owns is covered by <see cref="GrantMessageAccessAsync"/>, so nothing is done for it here, nor for
    /// a secure message or a join that is not Direct. Call it once the message's owner is settled (after the owner step).
    /// Best-effort / non-fatal: no job repeats it, so each fault is retried once here and a file left unshared is logged as an Error.
    /// </summary>
    /// <remarks>Component Justification (CLAUDE.md §11): (1) Existing — <see cref="GrantMessageAccessAsync"/> shares only the
    /// message row when the Direct team does not own it. (2) Extension — it also runs at the join, before the owner is settled,
    /// when the thread's list is wider than the message's pair; sharing files there would leave those shares behind after the
    /// message moves to the Direct team. (3) Cost of doing nothing — nobody, the sender included, can open the message's files.</remarks>
    Task GrantMessageAttachmentAccessAsync(Guid communicationId, ThreadAssignment assignment, CancellationToken ct = default);
}
