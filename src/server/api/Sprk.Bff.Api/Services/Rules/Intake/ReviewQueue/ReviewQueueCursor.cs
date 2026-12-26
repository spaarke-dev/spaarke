using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;

/// <summary>
/// The continuation of the review queue's reads (task 501): the position the next page starts after. That row may be one the caller cannot read,
/// so the token is protected. It is bound to the tenant, the caller, the scope and the filters, and it expires. The same approach as
/// <c>SemanticSearchCursor</c>.
/// </summary>
internal static class ReviewQueueCursor
{
    internal const string Purpose = "rules-review-queue-cursor";

    /// <summary>How long a continuation can be used after it is issued.</summary>
    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private const int Version = 1;

    /// <summary>Who a continuation is for.</summary>
    internal sealed record Holder(string TenantId, string CallerObjectId)
    {
        /// <summary>The caller's tenant and object id, or null when either claim is missing.</summary>
        internal static Holder? Of(ClaimsPrincipal caller) =>
            TenantResolution.ResolveTenantId(caller) is { } tenant && CallerResolution.ResolveObjectId(caller) is { } person
                ? new Holder(tenant, person)
                : null;
    }

    private sealed record State(
        int Version, string TenantId, string CallerObjectId, string Listing, DateOnly ReceivedOn, Guid CandidateId, long ExpiresAtUnixSeconds);

    /// <summary>The scope and the filters of a queue read, as one string.</summary>
    internal static string Listing(CandidateQueryScope scope, ReviewQueueFilter? filter = null) =>
        JsonSerializer.Serialize(new object?[] { scope, filter?.OwnerId, filter?.Band, filter?.OfficeCode, filter?.MinAgeDays });

    internal static string Issue(IDataProtector protector, Holder holder, string listing, CandidatePosition after, DateTimeOffset now)
    {
        var state = new State(
            Version, holder.TenantId, holder.CallerObjectId, listing, after.ReceivedOn, after.Id, (now + Lifetime).ToUnixTimeSeconds());
        return Base64Url.EncodeToString(protector.Protect(JsonSerializer.SerializeToUtf8Bytes(state)));
    }

    /// <summary>The position in a token issued to this holder for this listing and not expired; null for anything else.</summary>
    internal static CandidatePosition? Read(IDataProtector protector, Holder holder, string listing, string token, DateTimeOffset now)
    {
        State? state;
        try
        {
            state = JsonSerializer.Deserialize<State>(protector.Unprotect(Base64Url.DecodeFromChars(token)));
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or JsonException or ArgumentException or NotSupportedException)
        {
            return null;
        }

        return state is not null
            && state.Version == Version
            && string.Equals(state.TenantId, holder.TenantId, StringComparison.Ordinal)
            && string.Equals(state.CallerObjectId, holder.CallerObjectId, StringComparison.Ordinal)
            && string.Equals(state.Listing, listing, StringComparison.Ordinal)
            && state.ExpiresAtUnixSeconds > now.ToUnixTimeSeconds()
                ? new CandidatePosition(state.ReceivedOn, state.CandidateId)
                : null;
    }
}
