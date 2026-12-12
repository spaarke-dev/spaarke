using System.Security.Claims;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Context;

namespace Sprk.Bff.Api.Services.Rules.Admin;

/// <summary>
/// The second half of the docketing administrator marker (spaarke-rules-engine-r1 task 418, uac-r2 K4 of the 413a-2b review): whether
/// <see cref="DocketingAdminMarker.PrivilegeName"/> reaches the caller through a security role assigned to the caller's OWN systemuser,
/// never through a team. <c>RetrieveUserSetOfPrivilegesByNames</c> (the first half, asked as the caller) counts team roles too, and the
/// customer's "Spaarke Restricted Content Owners" team holds the privilege so it can own change sets (413a-2b D6). That team is memberless by
/// design; the marker must not rely on it, so a privilege inherited only through any team is not a docketing administrator.
/// </summary>
/// <remarks>
/// <para>Asked app-only (the BFF's own Dataverse identity), with the caller's systemuser id from <see cref="ICallerSystemUserResolver"/>: one
/// query, <c>role</c> joined to <c>systemuserroles</c> on the caller (the user's own role assignments; <c>teamroles</c> is never read) and,
/// through the role's <c>parentrootroleid</c>, to <c>roleprivileges</c> and <c>privilege</c> by name. Only the ROOT copy of a role carries
/// privileges (a copy in a child business unit points at it through <c>parentrootroleid</c>, which is the role itself for a root copy;
/// <c>SecureBuRoleDepthAssertion</c> relies on the same fact). A row is Held, none is NotHeld; an unresolved caller or any fault is Faulted
/// (403 <c>system_failure</c>, fail closed, ADR-028). The role assigned to the user is read whatever its depth: the depth is the owner's
/// (task 700), and the marker asks only "held".</para>
/// <para>§11: (1) Existing: <see cref="CallerRecordAccessProbe.CallerPrivilegeAnswerAsync"/> (counts team roles: the gap), and
/// <c>SecureRecordIsolationCensus</c> (reads every role assignment, a census, not one caller). (2) Extension: the probe is shared by the
/// billing-admin marker and the finance filter, whose callers rely on team-inherited privileges, so its answer cannot change; this asks the
/// one extra question the docketing marker needs. (3) Cost of doing nothing: anyone who inherits the privilege through a team (the
/// restricted-content team, if it ever gained a member, or any team given the role) would pass the docketing administrator check.</para>
/// <para>Unsealed with a virtual <see cref="AskAsync"/>: the auth test hosts substitute the answer (as they substitute the probe).</para>
/// </remarks>
public class DocketingAdminRoleGrant
{
    private readonly ICallerSystemUserResolver _callers;
    private readonly IGenericEntityService _entities;
    private readonly ILogger<DocketingAdminRoleGrant> _logger;

    public DocketingAdminRoleGrant(ICallerSystemUserResolver callers, IGenericEntityService entities, ILogger<DocketingAdminRoleGrant> logger)
    {
        _callers = callers ?? throw new ArgumentNullException(nameof(callers));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// <c>roleprivileges.privilegedepthmask</c> for Organization depth (Dataverse: Basic 1, Business Unit 2, Parent: Child Business Units 4,
    /// Organization 8). uac-r2 pass 2 K-3: the Docketing administrator role holds the privilege at Organization (owner decision 2026-12-12);
    /// a role holding it at a lower depth (the restricted-content owner role, Read at Basic) does not make an administrator, even when
    /// assigned directly.
    /// </summary>
    internal const int OrganizationDepthMask = 8;

    /// <summary>Whether a role assigned directly to the caller's systemuser grants <see cref="DocketingAdminMarker.PrivilegeName"/> at Organization depth.</summary>
    public virtual async Task<CallerPrivilegeAnswer> AskAsync(ClaimsPrincipal caller, CancellationToken ct)
    {
        var resolved = await _callers.ResolveAsync(caller, ct).ConfigureAwait(false);
        if (!resolved.IsResolved || !Guid.TryParse(resolved.SystemUserId, out var systemUserId) || systemUserId == Guid.Empty)
        {
            _logger.LogWarning("Docketing administrator: the caller has no active systemuser ({Reason}); denying (fail closed)", resolved.UnresolvedReason);
            return CallerPrivilegeAnswer.Faulted;
        }

        var rows = await _entities.RetrieveMultipleAsync(DirectGrantQuery(systemUserId, DocketingAdminMarker.PrivilegeName), ct).ConfigureAwait(false);
        return rows.Entities.Count > 0 ? CallerPrivilegeAnswer.Held : CallerPrivilegeAnswer.NotHeld;
    }

    /// <summary>
    /// The query: a role assigned to <paramref name="systemUserId"/> itself (<c>systemuserroles</c>) whose root copy grants
    /// <paramref name="privilegeName"/> at any depth. Pure, so its shape is assertable.
    /// </summary>
    internal static QueryExpression DirectGrantQuery(Guid systemUserId, string privilegeName)
    {
        var query = new QueryExpression("role") { ColumnSet = new ColumnSet("roleid"), TopCount = 1 };

        var assigned = query.AddLink("systemuserroles", "roleid", "roleid", JoinOperator.Inner);
        assigned.LinkCriteria.AddCondition("systemuserid", ConditionOperator.Equal, systemUserId);

        var grants = query.AddLink("roleprivileges", "parentrootroleid", "roleid", JoinOperator.Inner);
        grants.LinkCriteria.AddCondition("privilegedepthmask", ConditionOperator.Equal, OrganizationDepthMask);
        var privilege = grants.AddLink("privilege", "privilegeid", "privilegeid", JoinOperator.Inner);
        privilege.LinkCriteria.AddCondition("name", ConditionOperator.Equal, privilegeName);
        return query;
    }
}
