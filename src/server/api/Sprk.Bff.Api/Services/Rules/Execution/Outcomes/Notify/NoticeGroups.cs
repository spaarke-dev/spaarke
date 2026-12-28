using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Dataverse;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;

/// <summary>
/// The notice groups the docketing settings name (task 407c; settings <c>noticeGroups.groups</c>, task 418's settings home): a rule content
/// team role code (<c>ANNUITY_TEAM</c>, <c>DOCKETING_TEAM</c>) to the one Dataverse team whose members get that notice. Built by
/// <c>DocketingRunSettingsLoader</c>; carried on <c>GateSettings</c>, the per-run settings snapshot, as task 421's assignee overrides are.
/// </summary>
internal sealed record NoticeGroupSettings
{
    /// <summary>No notice groups: a team role code is not mapped (407a behaviour).</summary>
    public static NoticeGroupSettings None { get; } = new();

    /// <summary>The team of each role code (ordinal).</summary>
    public IReadOnlyDictionary<string, Guid> TeamByRole { get; init; } = new Dictionary<string, Guid>(StringComparer.Ordinal);

    /// <summary>
    /// The most members a group may have (settings <c>noticeGroups.maxMembers</c>, owner decision 2026-12-13; default
    /// <see cref="NoticeGroups.DefaultMaxMembers"/>). The loader refuses a value outside 1..<see cref="NoticeGroups.HardMaxMembers"/>, and
    /// <see cref="NoticeGroups.ResolveAsync"/> clamps to that range again, so no more than the hard maximum is ever read.
    /// </summary>
    public int MaxMembers { get; init; } = NoticeGroups.DefaultMaxMembers;

    /// <summary>True when no role is mapped.</summary>
    public bool IsEmpty => TeamByRole.Count == 0;

    /// <summary>The team of <paramref name="role"/>; false when the role names no notice group (ordinal: no case folding).</summary>
    public bool TryTeamOf(string? role, out Guid teamId)
    {
        teamId = Guid.Empty;
        return role is not null && TeamByRole.TryGetValue(role, out teamId) && teamId != Guid.Empty;
    }
}

/// <summary>How <see cref="NoticeGroups.ResolveAsync"/> ended for one notice group.</summary>
internal enum NoticeGroupStatus
{
    /// <summary>An eligible group with at least one enabled person: <see cref="NoticeGroupResolution.Members"/>.</summary>
    Resolved,

    /// <summary>No team has the id (deleted, or a wrong id): a settled answer. The notice falls back.</summary>
    Missing,

    /// <summary>The team may not be a notice group (a uac-r2 security team, not an Access team, system-managed, or it holds a role): settled. Falls back.</summary>
    Ineligible,

    /// <summary>The team has no member, or no member that is an enabled person: settled. Falls back.</summary>
    Empty,

    /// <summary>The team has more members than <see cref="NoticeGroupSettings.MaxMembers"/>: never truncated; settled. Falls back (owner decision 2026-12-13).</summary>
    TooLarge,

    /// <summary>A read failed: a FAULT. The handler has the run retried; on the final delivery it falls back.</summary>
    Unreadable,
}

/// <summary>One member of a notice group: the systemuser and whether it is an enabled person (<see cref="InternalShareEndpoints.ClassifyEligibility"/>).</summary>
internal sealed record NoticeGroupMember(Guid SystemUserId, bool IsEnabledPerson);

/// <summary>One notice group's members, or why there are none. Ids and codes only (ADR-015).</summary>
/// <param name="Status">How the resolution ended.</param>
/// <param name="Members">The members, ordered by systemuserid, de-duplicated (<see cref="NoticeGroupStatus.Resolved"/> only; else empty).</param>
/// <param name="Outcome">Why the group was not used: one of <see cref="NoticeGroups.Outcomes"/>; null when resolved.</param>
/// <param name="Fault">The exception behind <see cref="NoticeGroupStatus.Unreadable"/> (its TYPE is logged, never its message).</param>
internal sealed record NoticeGroupResolution(NoticeGroupStatus Status, IReadOnlyList<NoticeGroupMember> Members, string? Outcome, Exception? Fault = null);

/// <summary>
/// A NOTICE GROUP (spaarke-rules-engine-r1 task 407c; owner decision 2026-12-13; uac-r2 required design, round 2 item 9 amended, Path B): an
/// admin-managed Dataverse team whose members get a rules notice, and that GRANTS NOTHING. It is a user-created Access team
/// (<c>teamtype</c> = 1): Dataverse lets an Access team neither own a row nor hold a security role, so "no role, no owned row" is the
/// platform's rule, re-checked here at every delivery (a role or a live share found refuses the group: an Access team is a share target) and by <c>scripts/Test-NoticeGroups.ps1 -Verify</c>
/// (roles, owned rows and shares). Its membership is read app-only (<see cref="IGenericEntityService"/>); only an administrator changes it.
/// Pure orchestration, static (ADR-010: no registration).
/// </summary>
/// <remarks>
/// <para><b>Never a uac-r2 security team.</b> A team is refused (<see cref="NoticeGroupStatus.Ineligible"/>, outcome
/// <see cref="Outcomes.SecurityTeam"/>) when it is a business unit's default team (<c>isdefault</c>), or carries the configured name of
/// the Secure Record owner team (<see cref="SecureRecordOwnerTeam.OwnerTeamName"/>), the Restricted Content owner team
/// (<see cref="RestrictedContentOwnerTeam.OwnerTeamName"/>) or the Product Content owner team
/// (<see cref="ProductContentOwnerTeam.OwnerTeamName"/>). Every one of those is an Owner team, so the Access-team rule refuses them too
/// (<see cref="Outcomes.NotAccessTeam"/>); the name check keeps the code exact. A system-managed team (a record access-team template's
/// per-record team) is refused: its membership is not an administrator's list.</para>
/// <para><b>Size cap, never truncation.</b> At most <see cref="NoticeGroupSettings.MaxMembers"/> members are read, plus one: one more than the cap
/// sets the whole group aside (<see cref="NoticeGroupStatus.TooLarge"/>; the handler falls back), so no member is silently left out. The cap is a
/// setting (default <see cref="DefaultMaxMembers"/>) under a hard maximum, <see cref="HardMaxMembers"/>, that no setting can raise.</para>
/// <para><b>Members.</b> Read through <c>teammembership</c>, de-duplicated by systemuserid and ordered by it (deterministic). Each carries
/// whether it is an enabled person under the ONE eligibility rule (<see cref="InternalShareEndpoints.ClassifyEligibility"/>, as
/// <see cref="Sprk.Bff.Api.Services.ExternalAccess.ContactUserRepresentation"/> applies it: <c>rootIsRestricted: false</c>, so a user
/// flagged external is kept here and dropped by the handler's external gate with its true code). A group with no enabled person is
/// <see cref="NoticeGroupStatus.Empty"/>.</para>
/// <para>§11: (1) Existing: <see cref="NotifyRecipients"/> (one person per role), <see cref="SecureRecordOwnerTeam"/> and its siblings
/// (owner teams that grant access, never a recipient list), and #4240's communication team recipients (a branch, not on master; it fans a
/// notice out to an owner team's members). (2) Extension: <see cref="NotifyRecipients"/> resolves exactly one person through a contact
/// column; a team has no contact column, so this adds only the team read and its eligibility rule beside it, and every member then passes
/// the same per-recipient gates in <see cref="NotifyHandler"/>. (3) Cost of doing nothing: a team role notice (ANNUITY_TEAM, DOCKETING_TEAM;
/// 9 notices in the content) reaches nobody (role-not-in-map).</para>
/// </remarks>
internal static class NoticeGroups
{
    /// <summary>Dataverse <c>teamtype</c> of an Access team (Owner = 0, Access = 1, Entra security group = 2, Entra Office group = 3).</summary>
    internal const int AccessTeamType = 1;

    /// <summary>The cap when the settings name none (owner decision 2026-12-13: 50, adjustable in settings).</summary>
    internal const int DefaultMaxMembers = 50;

    /// <summary>
    /// The hard maximum of the cap (uac-r2 condition): the settings schema, the settings service and the run loader refuse a larger value, and
    /// <see cref="ResolveAsync"/> clamps to it. 500: the member read stays one page (TopCount 501, far under Dataverse's 5,000-row page), and each
    /// member costs about four reads and one write on one delivery, so a larger group belongs in a distribution list, not a notice group.
    /// </summary>
    internal const int HardMaxMembers = 500;

    /// <summary>The role whose one person gets the notice when the group is missing, ineligible, empty, too large, not configured or (on the final delivery) unreadable.</summary>
    internal const string FallbackRole = "assignedParalegal1";

    internal const string TeamEntity = "team";
    internal const string TeamRolesEntity = "teamroles";
    internal const string TeamMembershipEntity = "teammembership";
    internal const string SystemUserEntity = "systemuser";
    internal const string PrincipalObjectAccessEntity = "principalobjectaccess";

    /// <summary>Why a group was not used (ids-only log values).</summary>
    internal static class Outcomes
    {
        /// <summary>No team has the id.</summary>
        public const string TeamMissing = "team-missing";

        /// <summary>A uac-r2 security team: a business unit's default team, or the Secure Record, Restricted Content or Product Content owner team.</summary>
        public const string SecurityTeam = "security-team";

        /// <summary>Not an Access team (an Owner or Entra group team can hold roles and own rows), or its type is unreadable.</summary>
        public const string NotAccessTeam = "not-access-team";

        /// <summary>A system-managed (template) access team.</summary>
        public const string SystemManaged = "system-managed";

        /// <summary>The team holds a security role.</summary>
        public const string HasRole = "has-role";

        /// <summary>A record is shared with the team (a live <c>principalobjectaccess</c> row: its members would get access through it).</summary>
        public const string HasShare = "has-share";

        /// <summary>The team has no member.</summary>
        public const string NoMember = "no-member";

        /// <summary>The team has members, none of them an enabled person.</summary>
        public const string NoEnabledPerson = "no-enabled-person";

        /// <summary>More members than <see cref="NoticeGroupSettings.MaxMembers"/>.</summary>
        public const string TooLarge = "too-large";

        /// <summary>The team role code names no group in the settings (owner decision 2026-12-13: falls back).</summary>
        public const string Unconfigured = "unconfigured";

        /// <summary>A read of the team, its roles, its shares or its members failed.</summary>
        public const string Unreadable = "unreadable";
    }

    /// <summary>
    /// The members of the notice group <paramref name="teamId"/>, or why it cannot be used. App-only reads: the team, its roles (at most one
    /// row), its live shares (at most one row, <see cref="SharesQuery"/>) and its members (at most <see cref="NoticeGroupSettings.MaxMembers"/> + 1). Never throws but for the caller's cancellation: every fault is
    /// <see cref="NoticeGroupStatus.Unreadable"/>.
    /// </summary>
    internal static async Task<NoticeGroupResolution> ResolveAsync(
        IGenericEntityService dataverse, IConfiguration configuration, Guid teamId, int maxMembers, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(configuration);
        var cap = Math.Clamp(maxMembers, 1, HardMaxMembers);
        try
        {
            var teamQuery = new QueryExpression(TeamEntity) { ColumnSet = new ColumnSet("teamid", "name", "teamtype", "isdefault", "systemmanaged"), TopCount = 1, NoLock = true };
            teamQuery.Criteria.AddCondition("teamid", ConditionOperator.Equal, teamId);
            var team = (await dataverse.RetrieveMultipleAsync(teamQuery, ct).ConfigureAwait(false))?.Entities.FirstOrDefault();
            if (team is null)
                return Settled(NoticeGroupStatus.Missing, Outcomes.TeamMissing);

            if (IneligibleOutcome(team, configuration) is { } ineligible)
                return Settled(NoticeGroupStatus.Ineligible, ineligible);

            var rolesQuery = new QueryExpression(TeamRolesEntity) { ColumnSet = new ColumnSet("roleid"), TopCount = 1, NoLock = true };
            rolesQuery.Criteria.AddCondition("teamid", ConditionOperator.Equal, teamId);
            if ((await dataverse.RetrieveMultipleAsync(rolesQuery, ct).ConfigureAwait(false))?.Entities.Count > 0)
                return Settled(NoticeGroupStatus.Ineligible, Outcomes.HasRole);

            // uac-r2 407c pass 1 F1: an Access team is a share target. A record shared with the group would give every member access through
            // the group itself (and CheckAsync would then pass on that access), so a live share makes the team ineligible. A revoked share
            // can leave a zero-mask row behind: only a row with a direct or inherited right counts. No collection is a fault, never "no share".
            var sharesQuery = SharesQuery(teamId);
            var shares = (await dataverse.RetrieveMultipleAsync(sharesQuery, ct).ConfigureAwait(false))?.Entities
                ?? throw new InvalidOperationException("The share read returned no collection.");
            if (shares.Count > 0)
                return Settled(NoticeGroupStatus.Ineligible, Outcomes.HasShare);

            var membersQuery = new QueryExpression(SystemUserEntity)
            {
                ColumnSet = new ColumnSet("systemuserid", "isdisabled", "accessmode", "applicationid"),
                TopCount = cap + 1,
                NoLock = true,
            };
            var membership = membersQuery.AddLink(TeamMembershipEntity, "systemuserid", "systemuserid", JoinOperator.Inner);
            membership.LinkCriteria.AddCondition("teamid", ConditionOperator.Equal, teamId);
            membersQuery.AddOrder("systemuserid", OrderType.Ascending);
            var rows = (await dataverse.RetrieveMultipleAsync(membersQuery, ct).ConfigureAwait(false))?.Entities
                ?? throw new InvalidOperationException("The member read returned no collection.");

            // uac-r2 PR fix: the cap is judged on the rows read, BEFORE an empty or duplicate id is dropped, so a page of cap + 1 rows is never
            // narrowed to cap members and delivered as if whole (that would be truncation).
            if (rows.Count > cap)
                return Settled(NoticeGroupStatus.TooLarge, Outcomes.TooLarge);

            var members = rows.Where(r => r.Id != Guid.Empty)
                .GroupBy(r => r.Id)
                .Select(g => g.First())
                .OrderBy(r => r.Id)
                .Select(r => new NoticeGroupMember(r.Id, IsEnabledPerson(r)))
                .ToList();
            if (members.Count == 0)
                return Settled(NoticeGroupStatus.Empty, Outcomes.NoMember);
            if (!members.Any(m => m.IsEnabledPerson))
                return new NoticeGroupResolution(NoticeGroupStatus.Empty, members, Outcomes.NoEnabledPerson);

            return new NoticeGroupResolution(NoticeGroupStatus.Resolved, members, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new NoticeGroupResolution(NoticeGroupStatus.Unreadable, [], Outcomes.Unreadable, ex);
        }
    }

    /// <summary>
    /// The share read (uac-r2 407c pass 1 F1), app-only: at most one <c>principalobjectaccess</c> row whose principal is the team and that
    /// grants a right, directly (<c>accessrightsmask</c> &gt; 0) or inherited (<c>inheritedaccessrightsmask</c> &gt; 0). FetchXML equivalent
    /// (task-407c notes): <c>&lt;fetch top="1" no-lock="true"&gt;&lt;entity name="principalobjectaccess"&gt;&lt;attribute name="principalobjectaccessid"/&gt;
    /// &lt;filter&gt;&lt;condition attribute="principalid" operator="eq" value="{teamId}"/&gt;&lt;filter type="or"&gt;&lt;condition
    /// attribute="accessrightsmask" operator="gt" value="0"/&gt;&lt;condition attribute="inheritedaccessrightsmask" operator="gt" value="0"/&gt;
    /// &lt;/filter&gt;&lt;/filter&gt;&lt;/entity&gt;&lt;/fetch&gt;</c>.
    /// </summary>
    internal static QueryExpression SharesQuery(Guid teamId)
    {
        var query = new QueryExpression(PrincipalObjectAccessEntity) { ColumnSet = new ColumnSet("principalobjectaccessid"), TopCount = 1, NoLock = true };
        query.Criteria.AddCondition("principalid", ConditionOperator.Equal, teamId);
        var granting = new FilterExpression(LogicalOperator.Or);
        granting.AddCondition("accessrightsmask", ConditionOperator.GreaterThan, 0);
        granting.AddCondition("inheritedaccessrightsmask", ConditionOperator.GreaterThan, 0);
        query.Criteria.AddFilter(granting);
        return query;
    }

    /// <summary>
    /// Why <paramref name="team"/> may not be a notice group, or null when it may. A uac-r2 security team first (so its code is exact), then
    /// the Access-team rule (an unreadable type fails it), then system-managed (an unreadable flag counts as set). Fail closed throughout.
    /// </summary>
    internal static string? IneligibleOutcome(Entity team, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(team);
        ArgumentNullException.ThrowIfNull(configuration);
        if (team.GetAttributeValue<bool?>("isdefault") is not false || IsSecurityTeamName(team.GetAttributeValue<string>("name"), configuration))
            return Outcomes.SecurityTeam;
        if (team.GetAttributeValue<OptionSetValue>("teamtype")?.Value != AccessTeamType)
            return Outcomes.NotAccessTeam;
        if (team.GetAttributeValue<bool?>("systemmanaged") is not false)
            return Outcomes.SystemManaged;
        return null;
    }

    /// <summary>The configured names of the uac-r2 security owner teams (a notice group never carries one; ordinal, case-insensitive).</summary>
    internal static IReadOnlyList<string> SecurityTeamNames(IConfiguration configuration) =>
    [
        SecureRecordOwnerTeam.OwnerTeamName(configuration),
        RestrictedContentOwnerTeam.OwnerTeamName(configuration),
        ProductContentOwnerTeam.OwnerTeamName(configuration),
    ];

    private static bool IsSecurityTeamName(string? name, IConfiguration configuration) =>
        name is not null && SecurityTeamNames(configuration).Any(n => string.Equals(n, name.Trim(), StringComparison.OrdinalIgnoreCase));

    private static bool IsEnabledPerson(Entity user) =>
        InternalShareEndpoints.ClassifyEligibility(
            user.GetAttributeValue<bool?>("isdisabled"),
            user.GetAttributeValue<OptionSetValue>("accessmode")?.Value,
            user.GetAttributeValue<Guid?>("applicationid"),
            isExternal: null,
            rootIsRestricted: false)
        == InternalShareEndpoints.ShareEligibility.Eligible;

    private static NoticeGroupResolution Settled(NoticeGroupStatus status, string outcome) => new(status, [], outcome);
}
