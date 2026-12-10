namespace Spaarke.Dataverse;

/// <summary>
/// Data source for querying user access permissions.
/// Abstraction over authorization backends (Dataverse, SPE, Azure AD, etc.).
/// </summary>
public interface IAccessDataSource
{
    /// <summary>
    /// Gets user access permissions for a specific resource.
    /// </summary>
    /// <param name="userId">Azure AD Object ID (oid claim) of the user</param>
    /// <param name="resourceId">ID of the resource (e.g., document GUID)</param>
    /// <param name="userAccessToken">Optional user bearer token for OBO authentication. If null, uses service principal (app-only) authentication.</param>
    /// <param name="ct">Cancellation token</param>
    /// <returns>AccessSnapshot with user's permissions</returns>
    /// <remarks>
    /// When userAccessToken is provided, the implementation should use On-Behalf-Of (OBO) flow
    /// to call the authorization backend as the user. This ensures permissions reflect the actual
    /// user's access, not the service principal's access.
    ///
    /// When userAccessToken is null, the implementation should use service principal (app-only)
    /// authentication. This is appropriate for background jobs, admin operations, or scenarios
    /// where no user context is available.
    /// </remarks>
    Task<AccessSnapshot> GetUserAccessAsync(
        string userId,
        string resourceId,
        string? userAccessToken = null,
        CancellationToken ct = default);

    /// <summary>
    /// Gets the user's access to SEVERAL documents: the question <see cref="GetUserAccessAsync"/> answers, asked once
    /// per id, with the per-caller work (the token exchange and the oid → systemuser lookup) done once for the set (#3730).
    /// </summary>
    /// <param name="userId">Azure AD Object ID (<c>oid</c> claim) of the user.</param>
    /// <param name="resourceIds">The document ids. Each must be non-blank, as for <see cref="GetUserAccessAsync"/>.</param>
    /// <param name="userAccessToken">
    /// The caller's bearer token, or null for app-only evaluation, exactly as for <see cref="GetUserAccessAsync"/>.
    /// Deliberately has <b>no default</b>: a new caller states which identity it asks as.
    /// </param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>
    /// One snapshot per entry of <paramref name="resourceIds"/>, in the same order, each the answer
    /// <see cref="GetUserAccessAsync"/> would give for that id with the same arguments. Never a shorter list.
    /// <see langword="null"/> when the source has no batch read: the caller then asks per id.
    /// </returns>
    /// <remarks>
    /// <para><b>Same answer, fewer round trips.</b> An implementation may read the ids concurrently, but every slot is
    /// set only by its own answer: a slot whose read faults carries <see cref="AccessRights.None"/> with
    /// <see cref="AccessSnapshot.Faulted"/> set, and a failure that affects every id (the user lookup, the token
    /// exchange) faults every slot. Caller cancellation propagates, as for the single read.</para>
    /// <para><b>Default implementation: no batch.</b> It answers <see langword="null"/>, and callers (through
    /// <see cref="AccessDataSourceBatch"/>) ask each id through <see cref="GetUserAccessAsync"/> — the path every caller
    /// used before #3730. It deliberately does not loop here: a loop that throws on one id loses the answers it already
    /// has, and a caller that then re-asks reads every id twice.</para>
    /// </remarks>
    Task<IReadOnlyList<AccessSnapshot>?> GetUserAccessManyAsync(
        string userId,
        IReadOnlyList<string> resourceIds,
        string? userAccessToken,
        CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<AccessSnapshot>?>(null);

    /// <summary>
    /// <see cref="GetUserAccessManyAsync(string, IReadOnlyList{string}, string?, CancellationToken)"/> that also reports each
    /// document's answer the moment it is known (GitHub #3699), so a caller that stops waiting (a time limit, a cancellation) keeps
    /// the answers that had already arrived instead of losing the whole batch, and a caching decorator stores each answer as it
    /// completes.
    /// </summary>
    /// <param name="userId">As for the four-argument overload.</param>
    /// <param name="resourceIds">As for the four-argument overload.</param>
    /// <param name="userAccessToken">As for the four-argument overload.</param>
    /// <param name="onAnswered">
    /// Called with <c>(index into <paramref name="resourceIds"/>, that document's snapshot)</c> as each slot is settled. It may be
    /// called from several threads at once, so it must be thread-safe, quick and must not throw; a slot may be reported before the
    /// returned list exists and is still in the list when the call returns. A snapshot reported here is the one the list carries
    /// for that slot (a faulted one is reported too: the caller decides what a fault means). Null means no reports.
    /// </param>
    /// <param name="ct">Cancellation token. Slots reported before it fired stay reported.</param>
    /// <remarks>
    /// <b>Default implementation:</b> the four-argument overload, then one report per slot once it has returned (a source with no
    /// streaming reports nothing earlier than that). It exists beside, not instead of, the four-argument overload, so existing
    /// implementations and test doubles keep compiling and behaving as they did. <paramref name="ct"/> has no default, so a call
    /// with a token and no callback keeps meaning the four-argument overload.
    /// </remarks>
    async Task<IReadOnlyList<AccessSnapshot>?> GetUserAccessManyAsync(
        string userId,
        IReadOnlyList<string> resourceIds,
        string? userAccessToken,
        Action<int, AccessSnapshot>? onAnswered,
        CancellationToken ct)
    {
        var reply = await GetUserAccessManyAsync(userId, resourceIds, userAccessToken, ct).ConfigureAwait(false);
        if (onAnswered is not null && reply is not null && reply.Count == resourceIds.Count)
        {
            for (var i = 0; i < reply.Count; i++)
            {
                if (reply[i] is { } snapshot)
                {
                    onAnswered(i, snapshot);
                }
            }
        }

        return reply;
    }

    /// <summary>
    /// Gets the caller's access rights on a record of an ARBITRARY entity type — the same question
    /// <see cref="GetUserAccessAsync"/> answers, but not restricted to <c>sprk_document</c>.
    /// </summary>
    /// <param name="userId">Azure AD Object ID (<c>oid</c> claim) of the caller.</param>
    /// <param name="entitySetName">
    /// The Dataverse <b>entity set</b> (plural collection) name of the target record — e.g.
    /// <c>sprk_matters</c>, <c>sprk_projects</c>. Callers MUST pass a value from an explicit
    /// allow-list; this method does not pluralize, guess, or validate a singular logical name.
    /// </param>
    /// <param name="recordId">The target record's id.</param>
    /// <param name="userAccessToken">
    /// The caller's bearer token. Deliberately has <b>no default</b> — see the remarks.
    /// </param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>
    /// The caller's snapshot for that record, or a snapshot carrying <see cref="AccessRights.None"/>
    /// when access could not be established. Never an app-only snapshot.
    /// </returns>
    /// <remarks>
    /// <para><b>Why this exists (unified-access-control-r2 task 070).</b>
    /// <see cref="GetUserAccessAsync"/> is document-only by construction: the implementation's
    /// <c>RetrievePrincipalAccess</c> call hard-codes its target as <c>sprk_documents({id})</c>. So the
    /// canonical seam could not answer "may this caller read this <i>matter</i>?" — which is precisely
    /// the question <c>POST /api/ai/search</c> with <c>scope=entity</c> must ask before returning that
    /// matter's documents. Asking it is what makes "access flows from the parent" enforceable.</para>
    ///
    /// <para><b>Why additive rather than a new parameter on the existing method.</b> Threading an entity
    /// type through <see cref="GetUserAccessAsync"/> would touch every
    /// <c>AuthorizationContext</c> construction site plus both implementations, and would change the
    /// meaning of <c>CachedAccessDataSource</c>'s <c>(userId, resourceId)</c> cache key — under which a
    /// document's cached snapshot could answer for a record of a different type. Adding a sibling
    /// method leaves all existing callers, and that cache key, untouched.</para>
    ///
    /// <para><b>Same policy, not a second one.</b> Implementations MUST answer from Dataverse's own
    /// <c>RetrievePrincipalAccess</c>, evaluated AS THE CALLER via the supplied token — the same
    /// authority <see cref="GetUserAccessAsync"/> uses. This is a widening of that policy's reach, not
    /// an alternative policy.</para>
    ///
    /// <para><b>Fail closed.</b> An absent token, an unresolvable caller, or any error yields
    /// <see cref="AccessRights.None"/>. Never fall back to app-only evaluation: on BFF-served surfaces
    /// reads are app-only, so Dataverse row-level security is inert and app-only answers "yes" — the
    /// disclosure this method exists to prevent (finding A-2).</para>
    /// </remarks>
    Task<AccessSnapshot> GetRecordAccessAsync(
        string userId,
        string entitySetName,
        Guid recordId,
        string? userAccessToken,
        CancellationToken ct = default);
}

/// <summary>
/// THE way a caller reads <see cref="IAccessDataSource.GetUserAccessManyAsync"/> (#3730): the batch, checked, with a
/// per-id fallback when a source gives no complete batch reply.
/// </summary>
/// <remarks>
/// <para><b>Why the check.</b> A source with no batch read answers <see langword="null"/> (the interface default), and a
/// mocking framework's double answers null or an empty list. Rather than deny every such caller, a reply
/// that is null or the wrong length is treated as "no batch answer" and each id is asked through
/// <see cref="IAccessDataSource.GetUserAccessAsync"/>, which is the path every caller used before #3730. It can only cost
/// round trips; it never allows anything the per-id read would not. A null slot inside a full reply is a fault: that id
/// gets <see cref="AccessRights.None"/>, marked <see cref="AccessSnapshot.Faulted"/>, so it is never cached.</para>
/// <para><b>Component Justification (CLAUDE.md §11).</b> (1) Existing: none; the two callers (<c>AuthorizationService</c>,
/// <c>CachedAccessDataSource</c>) would otherwise each carry this rule. (2) Extension: it belongs to the seam, so it sits
/// beside it; an interface member could not be shared by a double that does not run default members. (3) Cost of doing
/// nothing: every caller whose source is a Moq double would get a null reply and deny, or throw.</para>
/// </remarks>
public static class AccessDataSourceBatch
{
    /// <summary>
    /// One snapshot per id of <paramref name="resourceIds"/>, in input order, from
    /// <see cref="IAccessDataSource.GetUserAccessManyAsync(string, IReadOnlyList{string}, string?, CancellationToken)"/>; per id when the batch gives no complete reply.
    /// </summary>
    /// <param name="onAnswered">
    /// Optional (GitHub #3699): called with <c>(index, snapshot)</c> as each id's answer is known, from the batch as the source
    /// streams it and from the per-id fallback after each id, so a caller that stops waiting keeps what had arrived. See
    /// <see cref="IAccessDataSource.GetUserAccessManyAsync(string, IReadOnlyList{string}, string?, Action{int, AccessSnapshot}?, CancellationToken)"/>:
    /// it may be called from several threads. Only a slot that answers for its own id is reported.
    /// </param>
    public static async Task<IReadOnlyList<AccessSnapshot>> ReadAsync(
        IAccessDataSource source,
        string userId,
        IReadOnlyList<string> resourceIds,
        string? userAccessToken,
        CancellationToken ct,
        Action<int, AccessSnapshot>? onAnswered = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(resourceIds);

        var batch = await ReadBatchAsync(source, userId, resourceIds, userAccessToken, ct, onAnswered).ConfigureAwait(false);
        if (batch is not null)
        {
            return batch;
        }

        var results = new AccessSnapshot[resourceIds.Count];
        for (var i = 0; i < results.Length; i++)
        {
            results[i] = await source.GetUserAccessAsync(userId, resourceIds[i], userAccessToken, ct).ConfigureAwait(false);
            onAnswered?.Invoke(i, results[i]);
        }

        return results;
    }

    /// <summary>
    /// The source's batch reply, checked: one snapshot per id in input order (a null slot, and for a GUID id a slot naming
    /// another document or no GUID at all, is a faulted <see cref="AccessRights.None"/>), or <see langword="null"/> when
    /// the source gives no complete batch reply and the caller must ask per id. Exceptions from the batch propagate.
    /// </summary>
    public static async Task<IReadOnlyList<AccessSnapshot>?> ReadBatchAsync(
        IAccessDataSource source,
        string userId,
        IReadOnlyList<string> resourceIds,
        string? userAccessToken,
        CancellationToken ct,
        Action<int, AccessSnapshot>? onAnswered = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(resourceIds);

        var results = new AccessSnapshot[resourceIds.Count];
        if (resourceIds.Count == 0)
        {
            return results;
        }

        // With no callback the four-argument overload is asked, exactly as before (a double that sets that one up is unaffected).
        // With one, the streaming overload is asked and each reported slot passes the same check as a slot of the final reply.
        var reply = onAnswered is null
            ? await source.GetUserAccessManyAsync(userId, resourceIds, userAccessToken, ct).ConfigureAwait(false)
            : await source.GetUserAccessManyAsync(
                userId, resourceIds, userAccessToken,
                (index, snapshot) =>
                {
                    if (index >= 0 && index < resourceIds.Count && NamesTheAskedDocument(resourceIds[index], snapshot))
                    {
                        onAnswered(index, snapshot);
                    }
                },
                ct).ConfigureAwait(false);
        if (reply is null || reply.Count != resourceIds.Count)
        {
            return null;
        }

        for (var i = 0; i < results.Length; i++)
        {
            // A slot is the answer for the id at the same position. A slot that names another document is never taken as
            // this one's answer: it is a fault (denies, is not cached). Compared as GUIDs, since a cache hit keeps the id's
            // own spelling; ids that are not GUIDs are taken by position, as before. When the ASKED id is a GUID, a slot
            // whose id is blank or not a GUID names no document at all, so it is a fault too (#3730 review pass 2, K3).
            var slot = reply[i];
            if (slot is not null && !NamesTheAskedDocument(resourceIds[i], slot))
            {
                slot = null;
            }

            results[i] = slot ?? new AccessSnapshot
            {
                UserId = userId,
                ResourceId = resourceIds[i],
                AccessRights = AccessRights.None,
                Faulted = true,
            };
        }

        return results;
    }

    /// <summary>
    /// Whether <paramref name="slot"/> answers for <paramref name="askedId"/>: always for an id that is not a GUID (taken by
    /// position); for a GUID id, only a slot that names the same GUID.
    /// </summary>
    private static bool NamesTheAskedDocument(string askedId, AccessSnapshot slot) =>
        !Guid.TryParse(askedId, out var asked)
        || (Guid.TryParse(slot.ResourceId, out var answered) && answered == asked);
}

/// <summary>
/// Snapshot of user access permissions for a specific resource.
/// Captures granular Dataverse permissions and organizational context.
/// </summary>
public class AccessSnapshot
{
    public required string UserId { get; init; }
    public required string ResourceId { get; init; }

    /// <summary>
    /// Granular access rights mapped from Dataverse permissions.
    /// Uses [Flags] pattern to support multiple simultaneous permissions.
    /// </summary>
    public AccessRights AccessRights { get; init; }

    /// <summary>Always empty since #3730: the team read was removed because no decision used it.</summary>
    /// <remarks>
    /// Kept so the public shape does not change. <see cref="AccessRights"/> comes from <c>RetrievePrincipalAccess</c>, which
    /// already accounts for team membership; nothing outside telemetry ever read this list. Not <c>[Obsolete]</c> because
    /// the cache DTO still copies it and CS0618 is an error in this repo.
    /// </remarks>
    public IEnumerable<string> TeamMemberships { get; init; } = Array.Empty<string>();

    /// <summary>Always empty since #3730: the security-role read was removed because no decision used it.</summary>
    /// <remarks>Kept for the public shape; see <see cref="TeamMemberships"/>.</remarks>
    public IEnumerable<string> Roles { get; init; } = Array.Empty<string>();
    public DateTimeOffset CachedAt { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// <c>true</c> when this snapshot is NOT a complete Dataverse answer, so it MUST NOT be cached: a read
    /// faulted, or the rights came from the degraded read-probe fallback because <c>RetrievePrincipalAccess</c>
    /// gave no answer (unified-access-control-r2 task 132 · defect C12).
    /// </summary>
    /// <remarks>
    /// <para><b>What is a fault, and what is an answer.</b> A successful read that returns nothing is an ANSWER:
    /// <c>RetrievePrincipalAccess</c> answering with no rights, a probe refused with 403/404, a user lookup that
    /// succeeds and finds no systemuser. A non-2xx other than those, a throttle (429), a 5xx, a timeout, a parse
    /// failure or any exception is a FAULT, and so is a failed team or role sub-read. A probe-derived Read is
    /// DEGRADED: it is correct for the request, but caching it would pin a Write holder at Read for the TTL.</para>
    /// <para><b>The current request is unaffected.</b> A faulted snapshot carries exactly the rights it always
    /// did (fail closed, ADR-003). Only whether it may be STORED changes. Additive with a default of
    /// <c>false</c>, so every existing construction site keeps compiling and behaving the same.</para>
    /// </remarks>
    public bool Faulted { get; init; }
}

/// <summary>
/// Granular access rights matching Dataverse permission model.
/// Uses [Flags] pattern for bitwise combination of permissions.
/// Maps directly to Dataverse RetrievePrincipalAccess response.
/// </summary>
/// <remarks>
/// Dataverse Permission Mapping:
/// - ReadAccess → Read (can view record)
/// - WriteAccess → Write (can update record)
/// - DeleteAccess → Delete (can delete record)
/// - CreateAccess → Create (can create new records)
/// - AppendAccess → Append (can attach to other records)
/// - AppendToAccess → AppendTo (other records can attach to this)
/// - ShareAccess → Share (can share with others)
///
/// Example: User with "ReadAccess,WriteAccess,DeleteAccess" gets:
/// AccessRights.Read | AccessRights.Write | AccessRights.Delete
/// </remarks>
[Flags]
public enum AccessRights
{
    /// <summary>No access permissions</summary>
    None = 0,        // 0000000 - No access

    /// <summary>Can view/read the resource (preview only)</summary>
    Read = 1 << 0,   // 0000001 - Bit 0

    /// <summary>Can update/modify the resource (includes download for files)</summary>
    Write = 1 << 1,   // 0000010 - Bit 1

    /// <summary>Can delete the resource</summary>
    Delete = 1 << 2,   // 0000100 - Bit 2

    /// <summary>Can create new records of this type</summary>
    Create = 1 << 3,   // 0001000 - Bit 3

    /// <summary>Can attach this record to other records</summary>
    Append = 1 << 4,   // 0010000 - Bit 4

    /// <summary>Other records can be attached to this record</summary>
    AppendTo = 1 << 5,   // 0100000 - Bit 5

    /// <summary>Can share this record with other users</summary>
    Share = 1 << 6    // 1000000 - Bit 6
}
