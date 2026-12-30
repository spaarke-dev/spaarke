using Sprk.Bff.Api.Infrastructure.Dataverse;

namespace Sprk.Bff.Api.Services.Ai.Handlers.Dataverse;

/// <summary>
/// bff-performance-r1 task 011 (FR-07): the caller's table-metadata reads of the <c>dataverse.*</c> chat tool handlers, asked
/// once per request. Each handler reads its table's <c>EntityDefinitions(…)</c> through the memo this returns; a later identical
/// read in the same request (the same tool called again, or another tool on the same table) is answered from the request's store.
/// </summary>
/// <remarks>
/// <para><b>Still the caller's read.</b> The memo wraps the handler's own <see cref="IDataverseUserClient"/>: a read it does not
/// know yet goes to Dataverse under the caller's exchanged token, exactly as before, so a table the caller cannot see still fails
/// at that read, before any write. Only a successful <c>EntityDefinitions(…)</c> answer is kept (never a row, an access answer or
/// a failure), and only for the request (<see cref="CallerMetadataReadMemo"/>, ADR-009). Never <c>MetadataService</c>: that is
/// app-only and shared across callers (verification §4.8).</para>
/// <para><b>Why the request is the caller.</b> The handlers run inside the chat request (the SSE stream, or the confirm request
/// that resumes a gated write), and the <see cref="DataverseUserClient"/> takes its bearer token from that same ambient request
/// (<see cref="IHttpContextAccessor"/>). The store is that request's, so it holds one caller's answers. The share is still gated
/// on the concrete client type by <see cref="CallerMetadataReadMemo.For"/>; any other client, or no request, gets a memo of its own
/// for the one call.</para>
/// <para><b>One file.</b> This is the one place the chat handlers open the request's metadata scope for their own reads, so the
/// ArchTest that lists the callers of <c>RequestScope.Of</c> (<c>RequestMetadataScopeCallerGuardTests</c>) names one file for them.
/// The update handler's metadata read now runs in <c>RecordUpdateService</c> (spaarkeai-mcp-bff-api-r3 task 041), which opens the
/// scope itself (it may not reference this folder, ADR-013): one request, one caller, as here.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="CallerMetadataReadMemo.For"/> and its
/// <see cref="CallerMetadataReadMemo.RequestScope"/>, used as they are. Extension: no new mechanism, only the one call the six
/// handlers share. Cost of doing nothing: every repeated tool call on a table re-reads its metadata, a sequential round trip of
/// 90–240 ms each.</para>
/// </remarks>
internal static class ChatToolMetadataReads
{
    /// <summary>The memo over <paramref name="caller"/> for the current request's table-metadata reads.</summary>
    internal static CallerMetadataReadMemo For(IDataverseUserClient caller, IHttpContextAccessor? requests) =>
        CallerMetadataReadMemo.For(caller, CallerMetadataReadMemo.RequestScope.Of(requests?.HttpContext));
}
