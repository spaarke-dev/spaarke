using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;

namespace Sprk.Bff.Api.Api.Ai;

/// <summary>
/// The continuation token for a cross-record (<c>scope=all</c>) document search (GitHub #3422).
/// </summary>
/// <remarks>
/// A cross-record page is filled from a window of index rows and only the rows the caller can open are returned, so
/// where the next page starts is a server-side position the caller is not given. The token carries it, protected and
/// bound to the tenant, the caller and the search (query, scope, filters and options other than the page start), and
/// it expires. The caller sends it back unchanged; a token that fails any check is refused like a malformed one.
/// Same pattern as <c>RecordFamilyReader</c>'s continuation.
/// </remarks>
internal static class SemanticSearchCursor
{
    internal const string Purpose = "semantic-search-cursor";

    /// <summary>How long a cursor can be used after it is issued.</summary>
    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private const int Version = 1;

    /// <summary>What a cursor carries: its binding and where the next page starts.</summary>
    internal sealed record State(int Version, string TenantId, string CallerObjectId, string Search, int Offset, long ExpiresAtUnixSeconds);

    /// <summary>The opaque token for the next page of <paramref name="request"/>, starting at <paramref name="offset"/>.</summary>
    internal static string Issue(
        IDataProtector protector, SemanticSearchRequest request, string tenantId, string callerObjectId, int offset, DateTimeOffset now)
    {
        var state = new State(Version, tenantId, callerObjectId, SearchBinding(request), offset, (now + Lifetime).ToUnixTimeSeconds());
        return Base64Url.EncodeToString(protector.Protect(JsonSerializer.SerializeToUtf8Bytes(state)));
    }

    /// <summary>
    /// Where <paramref name="request"/> starts. A first page (no cursor, offset 0) starts at 0; a cursor that was issued
    /// for this tenant, caller and search and has not expired gives its offset. Anything else is refused (null).
    /// </summary>
    internal static int? StartOf(
        IDataProtector protector, SemanticSearchRequest request, string tenantId, string? callerObjectId, DateTimeOffset now)
    {
        var options = request.Options;
        if (options?.Cursor is not { } token)
        {
            // A cross-record search is continued only by cursor: a client-chosen start is not accepted.
            return (options?.Offset ?? 0) == 0 ? 0 : null;
        }

        if (options.Offset != 0 || string.IsNullOrEmpty(callerObjectId) || token.Length > 4096)
        {
            return null;
        }

        var state = Read(protector, token);
        if (state is null
            || state.Version != Version
            || !string.Equals(state.TenantId, tenantId, StringComparison.Ordinal)
            || !string.Equals(state.CallerObjectId, callerObjectId, StringComparison.Ordinal)
            || !string.Equals(state.Search, SearchBinding(request), StringComparison.Ordinal)
            || state.ExpiresAtUnixSeconds <= now.ToUnixTimeSeconds()
            || state.Offset <= 0
            || state.Offset > SearchOptions.MaxOffset)
        {
            return null;
        }

        return state.Offset;
    }

    /// <summary>
    /// A digest of everything that defines the search, so a cursor continues only the search it was issued for: the
    /// request with its page start (offset, cursor) cleared and its query trimmed.
    /// </summary>
    internal static string SearchBinding(SemanticSearchRequest request)
    {
        var normalized = request with
        {
            Query = request.Query?.Trim(),
            Options = (request.Options ?? new SearchOptions()) with { Offset = 0, Cursor = null },
        };

        return Base64Url.EncodeToString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(normalized)));
    }

    private static State? Read(IDataProtector protector, string token)
    {
        try
        {
            return JsonSerializer.Deserialize<State>(protector.Unprotect(Base64Url.DecodeFromChars(token)));
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or JsonException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
