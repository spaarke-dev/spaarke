using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication.Membership;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// The read-side half of owner decision D7 (external-access r3 task 065 fix round 5, 2026-10-14): a partner only ever sees a
/// communication that sits in a thread that is EXPLICITLY Open at read time. This is applied on top of the
/// <c>sprk_isinternalonly</c> flag rule (<c>CommunicationAccessFilter</c>), never instead of it, and only for a caller who is
/// not an internal systemuser (a contact, or a systemuser flagged <c>sprk_isexternal</c>). Internal callers never reach it.
/// </summary>
/// <remarks>
/// <para><b>Why a read-time rule.</b> The write-side floor (<see cref="CommunicationInternalOnlyFloor"/>) only decides a
/// row's flag when the row is created. A thread switched to Private afterwards leaves its earlier rows flagged shareable, so
/// without this gate a partner would keep seeing them (ISS-009, #1859).</para>
/// <para><b>Hidden cases.</b> No thread on the row, a thread row that cannot be found or read, a missing or unreadable
/// privacy value, a Private thread. The "explicitly Open" test is <see cref="CommunicationInternalOnlyFloor.IsConfirmedOpen"/>
/// and the column is <see cref="CommunicationInternalOnlyFloor.ThreadPrivacyField"/>; neither is redefined here.</para>
/// <para><b>Cost.</b> One batched read of the DISTINCT thread ids of a page (chunks of <see cref="ChunkSize"/> in one OR
/// filter), never one read per row. A read fault propagates (the caller's read fails; nothing is returned), so a fault can
/// never turn into "show it".</para>
/// <para><b>Component Justification (CLAUDE.md §11):</b> (1) Existing — the floor's <c>IsConfirmedOpen</c> and the thread
/// privacy column, reused as they are; no read-side thread-privacy helper existed. (2) Extension — the floor is the
/// write-side rule set and takes an <c>IGenericEntityService</c>, not the read services' two query seams, so a read helper
/// over the seams the readers already hold sits beside it. (3) Cost of doing nothing — a thread made Private after a send
/// keeps its earlier messages visible to partners (ISS-009), which D7 forbids.</para>
/// </remarks>
internal static class CommunicationOpenThreadGate
{
    /// <summary>The thread entity set the batched privacy read targets.</summary>
    internal const string ThreadSet = "sprk_communicationthreads";

    /// <summary>The thread primary key.</summary>
    internal const string ThreadPkField = "sprk_communicationthreadid";

    /// <summary>The message → thread lookup, as it reads in an OData row.</summary>
    internal const string MessageThreadLookupValue = "_sprk_communicationthread_value";

    /// <summary>Thread ids per query: one OR filter over this many ids keeps the GET URL well inside the limit.</summary>
    internal const int ChunkSize = 50;

    /// <summary>
    /// The thread <c>$filter</c> clause an EXTERNAL caller's thread LIST query carries (fix round 6, F1): only threads whose
    /// privacy reads EXPLICITLY Open. It rides in the query itself, so paging and the next-page token are computed over
    /// threads the caller may see and a Private thread's name never leaves Dataverse. Built from the floor's column and the
    /// <see cref="ThreadPrivacyState"/> Open value; neither is redefined.
    /// </summary>
    internal static string OpenOnlyThreadFilterClause =>
        $"{CommunicationInternalOnlyFloor.ThreadPrivacyField} eq {(int)ThreadPrivacyState.Open}";

    /// <summary>Runs an OData query on <see cref="ThreadSet"/> under the caller's identity (app-only or impersonated).</summary>
    internal delegate Task<IReadOnlyList<Dictionary<string, JsonElement>>> ThreadRowQuery(string odata, CancellationToken ct);

    /// <summary>
    /// Runs an OData query on <paramref name="entitySet"/> under the caller's identity (app-only on the external plane, the
    /// caller's own user client in the assistant's tools). A read that fails THROWS, so a fault never reads as "no rows".
    /// </summary>
    internal delegate Task<IReadOnlyList<Dictionary<string, JsonElement>>> RowQuery(
        string entitySet, string odata, CancellationToken ct);

    /// <summary>The communication entity set the visibility read targets.</summary>
    internal const string CommunicationSet = "sprk_communications";

    /// <summary>The communication primary key.</summary>
    internal const string CommunicationPkField = "sprk_communicationid";

    /// <summary>
    /// Task 160: the communication's own Access Permission (a choice column), read only by the opt-in Restricted veto of
    /// <see cref="ReadVisibleCommunicationIdsAsync(IEnumerable{Guid}, RowQuery, CancellationToken, bool)"/>.
    /// </summary>
    internal const string AccessPermissionField = Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Column;

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 154 (uac-r2 2026-12-05, review R1-2): the retry marker of an unfinished re-file of the
    /// communication's email documents (<see cref="EmailDocumentFilingMirror.PendingMarkerColumn"/>), read only by the same
    /// opt-in veto as <see cref="AccessPermissionField"/>: while it is set the documents may still be filed to a record the
    /// communication has left, so they are hidden from every external caller, whatever their root.
    /// </summary>
    internal const string DocumentFilingPendingField = EmailDocumentFilingMirror.PendingMarkerColumn;

    /// <summary>
    /// Stands for a communication link that is present but unreadable (not null, not a GUID). Never read and never in a
    /// visible set, so whatever carries it stays hidden (fail closed).
    /// </summary>
    internal static readonly Guid UnreadableLink = Guid.AllBitsSet;

    /// <summary>The columns every privacy read selects (pinned by a test: a dropped column would hide every row).</summary>
    internal static string SelectClause => $"{ThreadPkField},{CommunicationInternalOnlyFloor.ThreadPrivacyField}";

    /// <summary>The OData query for one chunk of thread ids.</summary>
    internal static string BuildQuery(IReadOnlyCollection<Guid> threadIds) =>
        $"$select={SelectClause}&$filter={string.Join(" or ", threadIds.Select(id => $"{ThreadPkField} eq {id}"))}&$top={threadIds.Count}";

    /// <summary>
    /// The subset of <paramref name="threadIds"/> whose thread reads EXPLICITLY Open. <see cref="Guid.Empty"/> and ids the
    /// query did not return are not in the set (hidden). An empty input makes no query.
    /// </summary>
    internal static async Task<HashSet<Guid>> ReadOpenThreadIdsAsync(
        IEnumerable<Guid> threadIds, ThreadRowQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(threadIds);
        ArgumentNullException.ThrowIfNull(query);

        var distinct = threadIds.Where(id => id != Guid.Empty).Distinct().ToList();
        var open = new HashSet<Guid>();
        foreach (var chunk in distinct.Chunk(ChunkSize))
        {
            var rows = await query(BuildQuery(chunk), ct).ConfigureAwait(false);
            foreach (var row in rows)
            {
                if (TryGuid(row, ThreadPkField) is not { } id || !chunk.Contains(id))
                    continue;

                // The floor's own "explicitly Open" test, over a minimal entity carrying only the privacy value.
                var thread = new Entity(CommunicationInternalOnlyFloor.ThreadEntity, id);
                if (row.TryGetValue(CommunicationInternalOnlyFloor.ThreadPrivacyField, out var value)
                    && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var state))
                {
                    thread[CommunicationInternalOnlyFloor.ThreadPrivacyField] = new OptionSetValue(state);
                }

                if (CommunicationInternalOnlyFloor.IsConfirmedOpen(thread))
                    open.Add(id);
            }
        }

        return open;
    }

    /// <summary>
    /// THE task 065 rule over a set of communications (moved here from the assistant's guard by unified-access-control-r2
    /// task 188, so the external document predicate and the assistant's tools share ONE copy): the subset of
    /// <paramref name="communicationIds"/> a NON-internal caller may see. A communication is visible only when its
    /// <see cref="CommunicationInternalOnlyFloor.InternalOnlyField"/> reads JSON <c>false</c> (true, null, absent or any other
    /// value hides it), its thread lookup (<see cref="MessageThreadLookupValue"/>) is set, and that thread reads EXPLICITLY
    /// Open now (<see cref="ReadOpenThreadIdsAsync"/>).
    /// </summary>
    /// <remarks>
    /// One batched read of the communications (chunks of <see cref="ChunkSize"/> in one OR filter), then one batched
    /// thread-privacy read (<see cref="ReadOpenThreadIdsAsync"/>, one call per chunk of thread ids); the chunks of each read run
    /// up to <see cref="MaxChunksInFlight"/> at once (<see cref="ReadChunksAsync{T}"/>). <see cref="Guid.Empty"/>,
    /// <see cref="UnreadableLink"/> and an id that does not come back are not in the set (hidden, fail closed). A failed read
    /// THROWS. An empty input makes no query.
    /// </remarks>
    internal static Task<HashSet<Guid>> ReadVisibleCommunicationIdsAsync(
        IEnumerable<Guid> communicationIds, RowQuery query, CancellationToken ct) =>
        ReadVisibleCommunicationIdsAsync(communicationIds, query, ct, hideRestrictedAccess: false);

    /// <summary>
    /// <see cref="ReadVisibleCommunicationIdsAsync(IEnumerable{Guid}, RowQuery, CancellationToken)"/> with spaarkeai-word-add-in-r1
    /// task 160's opt-in Restricted veto (uac-r2 review M4 / R2-M2a–b), for THE external document narrowing only: when
    /// <paramref name="hideRestrictedAccess"/> is set, the SAME communication read also selects
    /// <see cref="AccessPermissionField"/>, and a communication whose own value is Restricted or unreadable (an absent column, a
    /// value that is not an integer, an unknown option; <see cref="ExternalDocumentNarrowing.AccessPermissionOf"/>) is left out of
    /// the set. An explicit null, Standard and Limited change nothing. Task 154 (uac-r2 2026-12-05, review R1-2): the same read also
    /// selects <see cref="DocumentFilingPendingField"/>, and a communication whose retry marker is set, or whose answer does not
    /// carry the column, is left out too (its documents may still sit on a record it has left). No request is added. <c>false</c> is the 065 rule unchanged,
    /// byte for byte (the query included): <see cref="ExternalVisibility"/>'s communication-node rule calls it that way.
    /// </summary>
    internal static async Task<HashSet<Guid>> ReadVisibleCommunicationIdsAsync(
        IEnumerable<Guid> communicationIds, RowQuery query, CancellationToken ct, bool hideRestrictedAccess) =>
        (await ReadVisibleCommunicationIdsAsync(communicationIds, query, hideRestrictedAccess, ct).ConfigureAwait(false)).Visible;

    /// <summary>
    /// <see cref="ReadVisibleCommunicationIdsAsync(IEnumerable{Guid}, RowQuery, CancellationToken, bool)"/> that also answers
    /// WHY a communication with the opt-in veto is not visible (messaging-communication-app-r4 task 005, decision B from
    /// unified-access-control-r2 2026-12-09): <see cref="CommunicationVisibilityRead.Vetoed"/> holds each asked communication
    /// whose OWN Access Permission is not NotNarrowed (Restricted or unreadable), whose re-file of its email documents is not
    /// finished (<see cref="DocumentFilingPendingField"/> set or absent), or whose row did not come back (unreadable, including
    /// <see cref="UnreadableLink"/>). It is decided BEFORE the internal-only test, so an internal-only communication that is also
    /// narrowed is vetoed. A communication that is hidden only because it is internal-only or has no Open thread is not vetoed.
    /// Without <paramref name="hideRestrictedAccess"/> the veto columns are not read and <see cref="CommunicationVisibilityRead.Vetoed"/>
    /// is empty. The visible set, the query and the requests are exactly those of the overload above.
    /// </summary>
    internal static async Task<CommunicationVisibilityRead> ReadVisibleCommunicationIdsAsync(
        IEnumerable<Guid> communicationIds, RowQuery query, bool hideRestrictedAccess, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(communicationIds);
        ArgumentNullException.ThrowIfNull(query);

        var asked = communicationIds.Where(id => id != Guid.Empty).Distinct().ToList();
        var distinct = asked.Where(id => id != UnreadableLink).ToList();
        var threadOf = new Dictionary<Guid, Guid>();
        var returned = new HashSet<Guid>();
        var vetoed = new HashSet<Guid>();
        var select = $"{CommunicationPkField},{CommunicationInternalOnlyFloor.InternalOnlyField},{MessageThreadLookupValue}"
                     + (hideRestrictedAccess ? $",{AccessPermissionField},{DocumentFilingPendingField}" : string.Empty);
        var communicationChunks = await ReadChunksAsync(distinct, (chunk, c) => query(CommunicationSet,
            $"$select={select}" +
            $"&$filter={string.Join(" or ", chunk.Select(id => $"{CommunicationPkField} eq {id:D}"))}&$top={chunk.Length}", c),
            ct).ConfigureAwait(false);
        foreach (var (chunk, rows) in communicationChunks)
        {
            foreach (var row in rows)
            {
                if (TryGuid(row, CommunicationPkField) is not { } id || id == Guid.Empty || !chunk.Contains(id)) continue;
                returned.Add(id);
                // The veto is decided BEFORE the internal-only test (decision B), so an internal-only communication that is also
                // narrowed or filing-pending is vetoed, not merely hidden.
                if (hideRestrictedAccess && ExternalDocumentNarrowing.AccessPermissionOf(
                        row.TryGetValue(AccessPermissionField, out var access) ? access : null) != DocumentPermission.NotNarrowed)
                {
                    vetoed.Add(id);
                    continue; // task 160: a Restricted or unreadable communication hides what comes from it
                }

                if (hideRestrictedAccess && !DocumentFilingFinished(row))
                {
                    vetoed.Add(id);
                    continue; // task 154 (R1-2): an unfinished re-file of its email documents hides them, fail closed
                }

                if (!(row.TryGetValue(CommunicationInternalOnlyFloor.InternalOnlyField, out var flag) && flag.ValueKind == JsonValueKind.False))
                    continue;
                if (TryGuid(row, MessageThreadLookupValue) is not { } threadId || threadId == Guid.Empty) continue;
                threadOf[id] = threadId;
            }
        }

        // Decision B: a communication whose row did not come back cannot be read, so with the veto it counts as vetoed.
        if (hideRestrictedAccess)
            vetoed.UnionWith(asked.Where(id => !returned.Contains(id)));

        if (threadOf.Count == 0)
        {
            return new CommunicationVisibilityRead(new HashSet<Guid>(), vetoed);
        }

        // THE 065 thread read, unchanged, once per chunk of distinct thread ids (each call is one request).
        var threadChunks = await ReadChunksAsync(threadOf.Values.Distinct().ToList(),
            (chunk, c) => ReadOpenThreadIdsAsync(chunk, (odata, c2) => query(ThreadSet, odata, c2), c), ct).ConfigureAwait(false);
        var openThreads = threadChunks.SelectMany(t => t.Result).ToHashSet();
        return new CommunicationVisibilityRead(
            threadOf.Where(kv => openThreads.Contains(kv.Value)).Select(kv => kv.Key).ToHashSet(), vetoed);
    }

    /// <summary>
    /// The answer of <see cref="ReadVisibleCommunicationIdsAsync(IEnumerable{Guid}, RowQuery, bool, CancellationToken)"/>: the
    /// communications a non-internal caller may see (<see cref="Visible"/>, THE 065 rule plus the opt-in veto) and, among the
    /// rest, those the opt-in veto hid (<see cref="Vetoed"/>: own Access Permission narrowed or unreadable, filing pending, or
    /// not returned). A communication in neither set is hidden only because it is internal-only or has no Open thread.
    /// </summary>
    internal sealed record CommunicationVisibilityRead(HashSet<Guid> Visible, HashSet<Guid> Vetoed);

    /// <summary>
    /// Chunks of one read level in flight at once (unified-access-control-r2 task 188, cost round): the
    /// ⌈ids / <see cref="ChunkSize"/>⌉ requests of one level run this many at a time instead of one after another. Kept small
    /// for Dataverse's per-identity concurrent-request limit.
    /// </summary>
    internal const int MaxChunksInFlight = 4;

    /// <summary>
    /// Reads <paramref name="ids"/> in chunks of <see cref="ChunkSize"/>, up to <see cref="MaxChunksInFlight"/> chunks at
    /// once; the results come back in chunk order. A failed chunk THROWS (once the chunks in flight settle). An empty input
    /// makes no request; a single chunk runs inline.
    /// </summary>
    internal static async Task<IReadOnlyList<(Guid[] Chunk, T Result)>> ReadChunksAsync<T>(
        IReadOnlyList<Guid> ids, Func<Guid[], CancellationToken, Task<T>> read, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(read);
        var chunks = ids.Chunk(ChunkSize).ToArray();
        if (chunks.Length == 0)
            return Array.Empty<(Guid[], T)>();
        if (chunks.Length == 1)
            return new[] { (chunks[0], await read(chunks[0], ct).ConfigureAwait(false)) };

        using var gate = new SemaphoreSlim(MaxChunksInFlight);
        var reads = chunks.Select(async chunk =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return (chunk, await read(chunk, ct).ConfigureAwait(false));
            }
            finally
            {
                gate.Release();
            }
        }).ToArray();
        return await Task.WhenAll(reads).ConfigureAwait(false);
    }

    /// <summary>
    /// Task 154 (R1-2): whether the row says its email documents' re-file is finished: <see cref="DocumentFilingPendingField"/>
    /// (Multiline Text; a JSON value, <see cref="EmailDocumentFilingPendingMarker"/>) read as an explicit JSON null. ANY other
    /// value hides the documents: a string (a listed marker, the <c>"overflow"</c> marker, an empty or an unreadable one: the gate
    /// never parses it), a column the answer does not carry, and an undefined element.
    /// <para>K2 (known limit): a null marker reads as finished. A field-secured column reads as null to a caller the column's
    /// profile does not grant, so a masked read would look finished. That cannot happen to the BFF: its identity holds CanRead
    /// on the writer profile (<c>Spaarke BFF-Managed Field Writers</c>), and S28 and procedure 15's p3 verify that lock, so a masked read
    /// of this column by the BFF is a provisioning defect those checks refuse, not a state this gate must guess at.</para>
    /// </summary>
    private static bool DocumentFilingFinished(Dictionary<string, JsonElement> row) =>
        row.TryGetValue(DocumentFilingPendingField, out var marker) && marker.ValueKind == JsonValueKind.Null;

    private static Guid? TryGuid(Dictionary<string, JsonElement> row, string key) =>
        row.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.String && Guid.TryParse(v.GetString(), out var g) ? g : null;
}
