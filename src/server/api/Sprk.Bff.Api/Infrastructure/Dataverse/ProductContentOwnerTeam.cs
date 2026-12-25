using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;

namespace Sprk.Bff.Api.Infrastructure.Dataverse;

/// <summary>
/// spaarke-rules-engine-r1 Q-700-1 (owner 2026-12-10; uac-r2 conditions 2026-12-10): the owner team of Spaarke's own Official rules
/// releases — the <c>sprk_ruleset</c> release row and its <c>sprk_storedfile</c> bundle (purpose 100000005) that the BFF's release
/// importer writes. Official releases are Spaarke product content, and the ROOT business unit holds only Spaarke product data (owner
/// round 136), so these rows go to a NAMED owner team with NO members in the root. Its own role grants Read only, at Basic, on
/// exactly those two tables (<c>config/product-content-owner-role.json</c>), so no business-unit depth reaches the rows; the engine
/// reads them app-only.
/// </summary>
/// <remarks>
/// <para>Identified like <see cref="RestrictedContentOwnerTeam.IdentifyAsync"/>: by its configured name, an Owner team
/// (<c>teamtype = 0</c>), NOT a default team, exactly one, with no member of any kind — and in the root business unit: a team of
/// that name in any other unit refuses, even beside one in the root.</para>
/// <para>FAIL CLOSED: no single root unit, and a team that is missing, ambiguous, outside the root or has a member are each a
/// refusal; never the root's default team, the importing administrator or the application user. A Dataverse fault propagates
/// (the caller's retryable 5xx), as the resolver's other reads do.</para>
/// <para>Component Justification (CLAUDE.md §11): (1) Existing — <see cref="RestrictedContentOwnerTeam"/>, whose team sits in the
/// customer's top unit and whose walk refuses an answer in the root by design (<c>AnswerIsRootBusinessUnit</c>). (2) Extension —
/// its lookup is keyed on a customer unit and its name is matched per customer unit by provisioning's H13 gate and the repair path
/// (uac-r2: do not reuse it); this type copies its shape, not its team. (3) Cost of doing nothing — every Official release import
/// is refused 409 <c>rules.release.owner_unresolved</c>, so no Official rules release can be imported anywhere.</para>
/// </remarks>
public static class ProductContentOwnerTeam
{
    /// <summary>Configuration key for the team's name.</summary>
    public const string OwnerTeamNameConfigKey = "ProductContent:OwnerTeamName";

    /// <summary>The team's name when <see cref="OwnerTeamNameConfigKey"/> is not set.</summary>
    public const string DefaultOwnerTeamName = "Spaarke Product Content Owners";

    /// <summary>How many teams of the name are read at most (more than one refuses; the read sees one outside the root).</summary>
    internal const int TeamReadLimit = 5;

    /// <summary>The configured team name, else <see cref="DefaultOwnerTeamName"/>.</summary>
    public static string OwnerTeamName(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return configuration[OwnerTeamNameConfigKey] is { } configured && !string.IsNullOrWhiteSpace(configured)
            ? configured.Trim()
            : DefaultOwnerTeamName;
    }

    /// <summary>
    /// WHICH team owns Official rules release rows, and whether it may: the one root business unit, the one named non-default Owner
    /// team of that name (none in another unit), with no member. Never throws for an answer; a Dataverse fault propagates.
    /// </summary>
    internal static async Task<ProductContentOwnerTeamIdentity> IdentifyAsync(
        IGenericEntityService dataverse, IConfiguration configuration, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(configuration);

        var rootQuery = new QueryExpression("businessunit") { ColumnSet = new ColumnSet("businessunitid"), TopCount = 2, NoLock = true };
        rootQuery.Criteria.AddCondition("parentbusinessunitid", ConditionOperator.Null);
        var roots = (await dataverse.RetrieveMultipleAsync(rootQuery, ct).ConfigureAwait(false)).Entities;
        if (roots.Count == 0 || roots[0].Id == Guid.Empty)
            return new(ProductContentOwnerTeamStatus.RootBusinessUnitNotFound, null, null, 0);
        if (roots.Count > 1)
            return new(ProductContentOwnerTeamStatus.RootBusinessUnitAmbiguous, null, null, 0);
        var root = roots[0].Id;

        // Every non-default Owner team of the name, in ANY unit, so one outside the root is seen and refuses.
        var teamQuery = new QueryExpression(SecureRecordOwnerTeam.TeamEntity)
        {
            ColumnSet = new ColumnSet("teamid", SecureRecordOwnerTeam.BusinessUnitColumn),
            TopCount = TeamReadLimit,
            NoLock = true,
        };
        teamQuery.Criteria.AddCondition(SecureRecordOwnerTeam.NameColumn, ConditionOperator.Equal, OwnerTeamName(configuration));
        teamQuery.Criteria.AddCondition(SecureRecordOwnerTeam.TeamTypeColumn, ConditionOperator.Equal, SecureRecordOwnerTeam.OwnerTeamType);
        teamQuery.Criteria.AddCondition(SecureRecordOwnerTeam.IsDefaultColumn, ConditionOperator.Equal, false);
        var teams = (await dataverse.RetrieveMultipleAsync(teamQuery, ct).ConfigureAwait(false)).Entities;
        if (teams.Count == 0 || teams[0].Id == Guid.Empty)
            return new(ProductContentOwnerTeamStatus.OwnerTeamNotFound, null, root, 0);
        if (teams.Any(t => t.GetAttributeValue<EntityReference>(SecureRecordOwnerTeam.BusinessUnitColumn)?.Id != root))
            return new(ProductContentOwnerTeamStatus.OwnerTeamOutsideRootBusinessUnit, null, root, 0);
        if (teams.Count > 1)
            return new(ProductContentOwnerTeamStatus.OwnerTeamAmbiguous, null, root, 0);

        // No member of any kind (human or application user). The membership rows themselves, never a cached count.
        var teamId = teams[0].Id;
        var memberQuery = new QueryExpression("teammembership")
        {
            ColumnSet = new ColumnSet("systemuserid"),
            TopCount = RestrictedContentOwnerTeam.MemberReadLimit,
            NoLock = true,
        };
        memberQuery.Criteria.AddCondition("teamid", ConditionOperator.Equal, teamId);
        var members = (await dataverse.RetrieveMultipleAsync(memberQuery, ct).ConfigureAwait(false)).Entities.Count;
        return members > 0
            ? new(ProductContentOwnerTeamStatus.OwnerTeamHasMembers, teamId, root, members)
            : new(ProductContentOwnerTeamStatus.Resolved, teamId, root, 0);
    }
}

/// <summary>Why the product content owner team was or was not identified.</summary>
public enum ProductContentOwnerTeamStatus
{
    /// <summary>One root unit, one named non-default Owner team, in it, no member. The only usable outcome.</summary>
    Resolved,

    /// <summary>No business unit without a parent was read.</summary>
    RootBusinessUnitNotFound,

    /// <summary>More than one business unit has no parent.</summary>
    RootBusinessUnitAmbiguous,

    /// <summary>No non-default Owner team has the configured name.</summary>
    OwnerTeamNotFound,

    /// <summary>A non-default Owner team of the name sits in a unit other than the root.</summary>
    OwnerTeamOutsideRootBusinessUnit,

    /// <summary>More than one does, in the root — refused rather than choosing one.</summary>
    OwnerTeamAmbiguous,

    /// <summary>The named team has at least one member.</summary>
    OwnerTeamHasMembers,
}

/// <summary>The outcome of identifying the product content owner team: the status, the team when found, the root business unit when
/// one was read, and how many members were read (at most <see cref="RestrictedContentOwnerTeam.MemberReadLimit"/>).</summary>
public sealed record ProductContentOwnerTeamIdentity(
    ProductContentOwnerTeamStatus Status, Guid? OwnerTeamId, Guid? RootBusinessUnitId, int MembersFound)
{
    /// <summary>True only for <see cref="ProductContentOwnerTeamStatus.Resolved"/>: the only answer that may be assigned.</summary>
    public bool IsResolved => Status == ProductContentOwnerTeamStatus.Resolved && OwnerTeamId is { } id && id != Guid.Empty;
}
