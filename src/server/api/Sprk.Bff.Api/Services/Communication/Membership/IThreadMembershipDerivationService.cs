namespace Sprk.Bff.Api.Services.Communication.Membership;

/// <summary>
/// Computes a thread's authorized participant set from Dataverse-derived access (FR-07) — the SINGLE shared
/// access contract for the whole messaging privacy model (design §5). Dataverse is authoritative.
/// <para>Live callers (r4 task 023, after the ACS membership reconcile was removed with ACS, ADR-046 A1):
/// <see cref="DeriveAnchorGranteeUserIdsAsync"/> is the record-anchored grant path of
/// <c>DirectThreadAccessService</c>. <see cref="DeriveAuthorizedSetAsync"/> has NO production caller; it and
/// <see cref="IThreadExplicitParticipantReader"/> are kept unused by decision (a future live channel may need the
/// set, ADR-046 A1 decision 8). No read filter consumes this service.</para>
/// </summary>
/// <remarks>
/// Derivation by topology + privacy:
/// <list type="bullet">
/// <item><b>Open (record-anchored)</b>: the anchor record's authorized users, derived from
/// <c>MembershipResolverService</c> machinery (ADR-034) applied in the record→users direction. No record
/// access ⇒ no membership.</item>
/// <item><b>Direct (1:1)</b>: the explicit two-participant list the thread declares (task 043), read via
/// <see cref="IThreadExplicitParticipantReader"/>.</item>
/// <item><b>Private</b>: the derived open set PLUS the explicit per-record overlay grants (spike 002
/// option B), read via <see cref="IThreadExplicitParticipantReader"/>.</item>
/// </list>
/// This is a testing seam (ADR-010): consumers get the concrete via DI; unit tests substitute a mock.
/// </remarks>
public interface IThreadMembershipDerivationService
{
    /// <summary>
    /// Derives the authorized participant set for the thread. Returns a non-null set (empty when the thread
    /// is unknown or has no derivable membership). De-duplicated by participant identity.
    /// </summary>
    Task<ThreadAuthorizedSet> DeriveAuthorizedSetAsync(Guid threadId, CancellationToken ct = default);

    /// <summary>
    /// The systemusers a message filed in a record thread is GRANTED Read to (#1629 F-A, F2): those the anchor record's
    /// membership lookups name, plus the members of a team a lookup names, EXCEPT <paramref name="messageOwningTeamId"/>,
    /// the team that owns the MESSAGE. That team's members already read the message through ownership, and the business
    /// unit's default team that owns ordinary records can have hundreds of members, each of whom would cost one
    /// synchronous share call on the send/ingest path. Every other team is expanded, including the anchor's own owner team
    /// when it is not the message's owner (a party anchor, a non-default owner team in another business unit, or a
    /// message whose primary ownership parent is another record). <c>null</c> (a user-owned message) expands every team.
    /// The derivation keeps the full set (<see cref="DeriveAuthorizedSetAsync"/>): a message's read is not a thread membership.
    /// </summary>
    Task<IReadOnlyList<Guid>> DeriveAnchorGranteeUserIdsAsync(
        string anchorEntityType, Guid anchorRecordId, Guid? messageOwningTeamId, CancellationToken ct = default);
}
