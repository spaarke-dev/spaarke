using System.Security.Claims;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Identity;

namespace Sprk.Bff.Api.Services.Ai.Memory;

/// <summary>
/// Production <see cref="IMemoryAccessAuthorizer"/>: the caller's <c>oid</c> → <c>systemuserid</c> through the shared
/// <see cref="ISystemUserIdentityResolver"/>. The <c>memory.write</c> tool, the feedback capture and the recall of a turn find the
/// key with the same resolver, so a fact is written, recalled, listed, deleted and erased under one key.
/// </summary>
internal sealed class MemoryAccessAuthorizer : IMemoryAccessAuthorizer
{
    private readonly ISystemUserIdentityResolver _identities;

    public MemoryAccessAuthorizer(ISystemUserIdentityResolver identities)
    {
        _identities = identities ?? throw new ArgumentNullException(nameof(identities));
    }

    /// <inheritdoc/>
    public async Task<Guid?> ResolveCallerUserSubjectAsync(ClaimsPrincipal caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);

        // ADR-028 A9: an object id of another directory never maps to a systemuser (as CallerSystemUserResolver).
        if (WorkforcePrincipalResolver.IsWorkforceHomePrincipal(caller)
            || CallerResolution.ResolveObjectId(caller) is not { } oid)
        {
            return null;
        }

        return await _identities.ResolveSystemUserIdAsync(oid, ct).ConfigureAwait(false) is { } id && id != Guid.Empty ? id : null;
    }
}
