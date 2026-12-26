using System.Security.Claims;

namespace Sprk.Bff.Api.Api.Filters;

/// <summary>
/// The one test of an application token that carries an app role of this API: app-only, this tenant, this audience, the role.
/// </summary>
/// <remarks>Shared by <see cref="KeylessProofAuthorizationFilter"/> and <see cref="OwnerAnswersAuthorizationFilter"/>, so the two
/// cannot differ on what an application of this tenant is. A token with a scope claim acts for a user and is never admitted. A missing
/// tenant or client id refuses.</remarks>
internal static class AppOnlyRoleToken
{
    private const string ScopeClaim = "scp";
    private const string ScopeClaimLong = "http://schemas.microsoft.com/identity/claims/scope";

    /// <summary>
    /// True for an app-only token of <paramref name="tenantId"/>, issued for this API (<paramref name="clientId"/> or
    /// <c>api://{clientId}</c>), carrying <paramref name="appRole"/>.
    /// </summary>
    internal static bool IsAdmitted(ClaimsPrincipal user, string? tenantId, string? clientId, string appRole)
    {
        if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(clientId))
        {
            return false;
        }

        var actsForUser = user.HasClaim(c => c.Type is ScopeClaim or ScopeClaimLong);
        var idtyp = user.FindFirst("idtyp")?.Value;
        var appOnly = !actsForUser && (idtyp is null || string.Equals(idtyp, "app", StringComparison.Ordinal));

        var tid = user.FindFirst("tid")?.Value ?? user.FindFirst("http://schemas.microsoft.com/identity/claims/tenantid")?.Value;
        var thisTenant = string.Equals(tid?.Trim(), tenantId.Trim(), StringComparison.OrdinalIgnoreCase);

        var audience = user.FindFirst("aud")?.Value;
        var thisApi = string.Equals(audience, clientId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(audience, $"api://{clientId}", StringComparison.OrdinalIgnoreCase);

        var hasRole = user.IsInRole(appRole)
            || user.HasClaim(c => (c.Type is "roles" or ClaimTypes.Role) && c.Value == appRole);

        return appOnly && thisTenant && thisApi && hasRole;
    }
}
