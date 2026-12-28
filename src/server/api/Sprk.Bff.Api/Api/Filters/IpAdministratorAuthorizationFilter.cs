using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip;

namespace Sprk.Bff.Api.Api.Filters;

/// <summary>
/// spaarke-ip-module-r1 task 027 (FR-27): the IP module's role names. Read from configuration (section <c>Ip</c>), never
/// hard-coded in a filter (owner 2026-12-08: the roles are 'Spaarke IP User' and 'Spaarke IP Administrator').
/// </summary>
public sealed class IpAdminOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Ip";

    /// <summary>The default name of the IP Administrator role (owner naming decision, 2026-12-08).</summary>
    public const string DefaultAdministratorRoleName = "Spaarke IP Administrator";

    /// <summary>The Dataverse security role whose holders may administer the IP module. A blank value refuses every caller.</summary>
    public string AdministratorRoleName { get; set; } = DefaultAdministratorRoleName;
}

/// <summary>Why the IP administrator authority was not established. OPERATOR-ONLY: logged, never sent to the caller.</summary>
public enum IpAdministratorReason
{
    /// <summary>The caller holds the role.</summary>
    Granted = 0,

    /// <summary>The caller's systemuserid could not be resolved over their own token.</summary>
    CallerUnresolved = 1,

    /// <summary>The configured role name is blank, so nobody can hold it.</summary>
    RoleNameMissing = 2,

    /// <summary>The caller does not hold the role (no role of that name is assigned to them directly).</summary>
    NotInRole = 3,

    /// <summary>A Dataverse read faulted.</summary>
    ReadFault = 4,

    /// <summary>The check did not finish in time.</summary>
    Timeout = 5,
}

/// <summary>The outcome of one IP administrator check.</summary>
/// <param name="SystemUserId">The caller's systemuserid as WhoAmI answered it; null when unresolved.</param>
/// <param name="Reason">The operator-only reason; <see cref="IpAdministratorReason.Granted"/> when held.</param>
public sealed record IpAdministratorDecision(Guid? SystemUserId, IpAdministratorReason Reason)
{
    /// <summary>The caller holds the role.</summary>
    public bool IsAdministrator => Reason == IpAdministratorReason.Granted && SystemUserId is { } id && id != Guid.Empty;
}

/// <summary>
/// THE IP administrator check (FR-27): the caller holds the IP Administrator security role, assigned to them directly. The caller
/// is named only by <c>WhoAmI()</c> over their own token (<see cref="CallerRecordAccessProbe.GetCallerSystemUserIdAsync"/>), never
/// by a request field or a claim this code maps; their roles are read with the BFF's app credential, keyed on that systemuserid.
/// </summary>
/// <remarks>
/// <para><b>Direct assignment only.</b> The roles script gives IP Administrator to users directly and never to a team (uac-r2
/// K-1, <c>scripts/Set-IpPartySchema.ps1</c>), so a role that arrives through a team is not the authority this check recognises.
/// Each administrator is also a member of the team "Spaarke IP Users" (task 038, F1-2: the team gives the IP User depth and the
/// inventor-data profile; <c>Set-IpPartySchema -Verify</c> checks it). This filter still checks the direct role only.</para>
/// <para><b>Fail closed (ADR-008).</b> A blank configured role name, an unresolved caller, a read fault and a check that runs past
/// <see cref="CheckTimeout"/> all refuse, with an operator-only <see cref="IpAdministratorReason"/>. The caller's own cancellation
/// propagates. No cache: a role removed in Dataverse takes effect on the next request.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <c>ExternalAccessAdministratorAuthority</c> (profile membership,
/// the shape copied here) and the System Administrator probe in <c>SecureRootInheritance</c> (a role-template read). Neither
/// answers "holds the role named in configuration". Extension: the same WhoAmI plus one server-side query; it is a second small
/// class beside the first rather than a generalisation, because the first is pinned to a profile name by an ArchTest. Cost of
/// doing nothing: any signed-in user could rename filing types, change the numbering pattern or renumber a family.</para>
/// </remarks>
public class IpAdministratorAuthority
{
    /// <summary>The longest the whole check may take before it refuses.</summary>
    internal static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(10);

    private const string RoleEntitySet = "roles";
    private const string RoleIdColumn = "roleid";

    private readonly CallerRecordAccessProbe _probe;
    private readonly DataverseWebApiClient _dataverse;
    private readonly IpAdminOptions _options;
    private readonly ILogger _logger;

    public IpAdministratorAuthority(CallerRecordAccessProbe probe, DataverseWebApiClient dataverse, IpAdminOptions options, ILogger logger)
    {
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The ONE role query: a role of this name that is assigned to <paramref name="systemUserId"/> directly (a role is a copy per
    /// business unit, so the name can match several rows). Pure.
    /// </summary>
    internal static string RoleHeldFilter(string roleName, Guid systemUserId)
        => $"name eq '{roleName.Replace("'", "''")}' and systemuserroles_association/any(u:u/systemuserid eq {systemUserId:D})";

    /// <summary>Decides whether the caller behind <paramref name="callerBearerToken"/> holds the role. Never throws but for the caller's own cancellation.</summary>
    public virtual async Task<IpAdministratorDecision> DecideAsync(string? callerBearerToken, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(CheckTimeout);
        Guid? caller = null;
        try
        {
            var roleName = _options.AdministratorRoleName?.Trim();
            if (string.IsNullOrEmpty(roleName))
                return Refused(null, IpAdministratorReason.RoleNameMissing);

            caller = await _probe.GetCallerSystemUserIdAsync(callerBearerToken, timeout.Token).ConfigureAwait(false);
            if (caller is not { } systemUserId || systemUserId == Guid.Empty)
                return Refused(null, IpAdministratorReason.CallerUnresolved);

            var held = await _dataverse.QueryAsync<RoleRow>(
                RoleEntitySet, filter: RoleHeldFilter(roleName, systemUserId), select: RoleIdColumn, top: 1,
                cancellationToken: timeout.Token).ConfigureAwait(false);
            if (!held.Any(r => r.Id is { } id && id != Guid.Empty))
                return Refused(systemUserId, IpAdministratorReason.NotInRole);

            _logger.LogInformation("[IP-ADMIN] Systemuser {SystemUserId} holds the IP administrator role.", systemUserId);
            return new IpAdministratorDecision(systemUserId, IpAdministratorReason.Granted);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Refused(caller, IpAdministratorReason.Timeout);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[IP-ADMIN] The IP administrator check faulted for systemuser {SystemUserId}; refusing (fail closed).", caller);
            return Refused(caller, IpAdministratorReason.ReadFault);
        }
    }

    private IpAdministratorDecision Refused(Guid? systemUserId, IpAdministratorReason reason)
    {
        _logger.LogWarning("[IP-ADMIN] The IP administrator authority was refused for systemuser {SystemUserId}: {Reason}.", systemUserId, reason);
        return new IpAdministratorDecision(systemUserId, reason);
    }

    /// <summary>One <c>role</c>'s id.</summary>
    internal sealed class RoleRow
    {
        [JsonPropertyName("roleid")]
        public Guid? Id { get; set; }
    }
}

/// <summary>Extension methods for adding <see cref="IpAdministratorAuthorizationFilter"/> to endpoints.</summary>
public static class IpAdministratorAuthorizationFilterExtensions
{
    /// <summary>
    /// Admits only an IP administrator (the role named by <c>Ip:AdministratorRoleName</c>). ADR-008: authorization in an endpoint
    /// filter, not middleware. The authority is built per request from services the BFF already registers
    /// (<see cref="CallerRecordAccessProbe"/>, <see cref="DataverseWebApiClient"/>, the options); nothing new is registered but the options.
    /// </summary>
    public static TBuilder AddIpAdministratorAuthorizationFilter<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        return builder.AddEndpointFilter(async (context, next) =>
        {
            var services = context.HttpContext.RequestServices;
            var authority = new IpAdministratorAuthority(
                services.GetRequiredService<CallerRecordAccessProbe>(),
                services.GetRequiredService<DataverseWebApiClient>(),
                services.GetRequiredService<IOptions<IpAdminOptions>>().Value,
                services.GetRequiredService<ILogger<IpAdministratorAuthority>>());
            return await new IpAdministratorAuthorizationFilter(authority).InvokeAsync(context, next);
        });
    }
}

/// <summary>
/// The IP administrator gate for every <c>/api/ip/admin</c> route (FR-27): the caller must hold the authority
/// <see cref="IpAdministratorAuthority"/> decides. Every refusal (not in the role, an unresolved caller, a blank role name, a fault,
/// a timeout) is ONE uniform 403; the specific reason is logged for operators only. The decision is left on the request so a
/// handler can name the acting administrator in its audit line.
/// </summary>
public sealed class IpAdministratorAuthorizationFilter : IEndpointFilter
{
    /// <summary>The reason and error code of the uniform refusal.</summary>
    public const string AdministratorRequiredReasonCode = "ip_administrator_required";

    private const string DecisionItemKey = "sprk.ip.administratorDecision";

    private readonly IpAdministratorAuthority _authority;

    public IpAdministratorAuthorizationFilter(IpAdministratorAuthority authority)
        => _authority = authority ?? throw new ArgumentNullException(nameof(authority));

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var httpContext = context.HttpContext;
        var decision = await _authority.DecideAsync(
            TokenHelper.ExtractBearerTokenOrNull(httpContext), httpContext.RequestAborted).ConfigureAwait(false);
        if (!decision.IsAdministrator)
            return Refusal(httpContext);

        httpContext.Items[DecisionItemKey] = decision;
        return await next(context).ConfigureAwait(false);
    }

    /// <summary>The decision this filter left on the request, or null when it did not run or refused.</summary>
    internal static IpAdministratorDecision? DecisionOf(HttpContext httpContext)
        => httpContext.Items.TryGetValue(DecisionItemKey, out var value) ? value as IpAdministratorDecision : null;

    /// <summary>The ONE refusal: 403, the same body for every reason.</summary>
    internal static IResult Refusal(HttpContext httpContext)
        => IpKeyFieldChange.Problem(
            StatusCodes.Status403Forbidden,
            AdministratorRequiredReasonCode,
            "Only an IP administrator can change the IP module's administration settings.",
            httpContext.TraceIdentifier);
}
