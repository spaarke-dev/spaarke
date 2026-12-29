using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Ai.Chat;

namespace Sprk.Bff.Api.Services.Ai.Sessions;

/// <summary>
/// The "session deleted" marker in the tenant cache. A delete sets it, and every copy of a session (both Redis keys and the
/// Cosmos DB document) is written through <see cref="WriteUnlessDeletedAsync"/>, on every instance.
/// </summary>
/// <remarks>
/// <para>
/// The delete sets the marker for <see cref="RunningDeleteTtl"/> before it deletes the first copy, and for <see cref="Ttl"/> after
/// it deleted the last one. A delete that ends while a copy is left withdraws the marker; a marker that is not withdrawn expires.
/// </para>
/// <para>
/// A marker that cannot be read counts as not set: a save does not fail for it.
/// </para>
/// </remarks>
internal static class DeletedSessionMarker
{
    /// <summary>Tenant-cache resource name of the marker.</summary>
    internal const string CacheResource = "deleted-session";

    /// <summary>Tenant-cache schema version of the marker.</summary>
    internal const int CacheVersion = 1;

    /// <summary>How long a deleted session stays marked: as long as an idle session stays in Redis.</summary>
    internal static readonly TimeSpan Ttl = ChatSessionManager.SessionCacheTtl;

    /// <summary>How long the marker of a delete that is still running lasts.</summary>
    internal static readonly TimeSpan RunningDeleteTtl = TimeSpan.FromMinutes(5);

    /// <summary>The stable error code of a write that was not made because its session is deleted (404).</summary>
    internal const string SessionDeletedCode = "session.deleted";

    /// <summary>The answer to a write that was not made because its session is deleted.</summary>
    internal static SdapProblemException SessionDeleted() => new(
        SessionDeletedCode, "Session Not Found", "The session was deleted, so nothing was saved.", StatusCodes.Status404NotFound);

    /// <summary>The 404 of a route whose write was not made because the session is deleted (ADR-019 stable errorCode).</summary>
    internal static IResult SessionDeletedProblem(HttpContext httpContext)
    {
        var problem = SessionDeleted();
        return Results.Problem(
            statusCode: problem.StatusCode,
            title: problem.Title,
            detail: problem.Detail,
            extensions: new Dictionary<string, object?>
            {
                ["errorCode"] = problem.Code,
                ["correlationId"] = httpContext.TraceIdentifier
            });
    }

    /// <summary>Whether <paramref name="ex"/> is the answer of <see cref="SessionDeleted"/>.</summary>
    internal static bool IsSessionDeleted(Exception ex) => ex is SdapProblemException { Code: SessionDeletedCode };

    /// <summary>Marks the session as deleted. A Redis fault reaches the caller.</summary>
    internal static Task SetAsync(ITenantCache cache, string tenantId, string sessionId, TimeSpan ttl) =>
        cache.SetAsync(tenantId, CacheResource, sessionId, CacheVersion, true, ttl, ct: CancellationToken.None);

    /// <summary>Takes the marker of a delete that did not complete back. It is overwritten, which needs no removal.</summary>
    internal static async Task WithdrawAsync(ITenantCache cache, ILogger logger, string tenantId, string sessionId)
    {
        try
        {
            await cache.SetAsync(tenantId, CacheResource, sessionId, CacheVersion, false, RunningDeleteTtl, ct: CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "Deleted-session marker of session {SessionId} could not be withdrawn (tenant={TenantId}) — it expires after {Ttl}",
                sessionId, tenantId, RunningDeleteTtl);
        }
    }

    /// <summary>
    /// Writes one copy of a session unless the session is deleted. The marker is read before and after the write: a delete on
    /// another instance, or between the two reads, has the copy taken back.
    /// </summary>
    /// <returns>False when the session is deleted, so the caller must not report the write as saved.</returns>
    internal static async Task<bool> WriteUnlessDeletedAsync(
        ITenantCache cache, ILogger logger, string tenantId, string sessionId, Func<Task> write, Func<Task> takeBack)
    {
        if (!await IsSetAsync(cache, logger, tenantId, sessionId))
        {
            await write();
            if (!await IsSetAsync(cache, logger, tenantId, sessionId))
            {
                return true;
            }

            try
            {
                await takeBack();
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex,
                    "A copy of deleted session {SessionId} could not be taken back (tenant={TenantId})", sessionId, tenantId);
            }
        }

        logger.LogInformation("Session {SessionId} is deleted (tenant={TenantId}) — nothing was written", sessionId, tenantId);
        return false;
    }

    /// <summary>Whether the session is marked as deleted. A marker that cannot be read counts as not set.</summary>
    internal static async Task<bool> IsSetAsync(ITenantCache cache, ILogger logger, string tenantId, string sessionId)
    {
        try
        {
            return await cache.GetAsync<bool>(tenantId, CacheResource, sessionId, CacheVersion, ct: CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "Deleted-session marker of session {SessionId} could not be read (tenant={TenantId}) — it counts as not set",
                sessionId, tenantId);
            return false;
        }
    }
}
