using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;

namespace Sprk.Bff.Api.Infrastructure.Dataverse;

/// <summary>
/// spaarke-ip-module-r1 task 038 (uac-r2 ruling 2026-12-11; design notes/task-038-design.md §2, accepted): the memberless
/// owner team of every non-secure IP row (<see cref="Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver.IpOwnerTables"/>),
/// in place of a business unit's default team, which holds no IP privilege and which Dataverse therefore refuses as the owner.
/// <list type="bullet">
/// <item>The team sits in the RECORD-FIRST unit itself (design §2a option C): the unit whose default team the row would have got.
/// There is no walk up for the owner.</item>
/// <item>An answer is accepted only when the restricted-content walk from the answer unit
/// (<see cref="RestrictedContentOwnerTeam.CustomerTopBusinessUnitAsync"/>) lands on the customer top unit that holds the members'
/// team (<see cref="MembersTeamName"/>, "Spaarke IP Users": exactly one non-default Owner team), so every IP User member reaches
/// the row through Deep from that unit (F1-1).</item>
/// <item>The team itself is identified exactly as the restricted-content team is (Owner team, not default, exactly one in the
/// unit, no member of any kind, read from the membership rows) through the name-parameterised
/// <see cref="RestrictedContentOwnerTeam.IdentifyAsync(IGenericEntityService, string, Guid, Guid?, CancellationToken)"/>.</item>
/// </list>
/// Its role ("IP Record Owner", Read at Basic on the IP tables) is <c>config/ip-owner-role.json</c>, provisioned by
/// <c>scripts/Set-CustomerOwnerTeams.ps1</c> (H7c) once task 038b declares the file; until then no environment has the team and
/// a non-secure IP create refuses. The resolver checks the team's identity, not its role (design K8).
/// </summary>
/// <remarks>Component Justification (CLAUDE.md §11; design §9): (1) Existing — <see cref="RestrictedContentOwnerTeam"/> and
/// <see cref="ProductContentOwnerTeam"/>. (2) Extension — reuses the walk, the status set and the identify logic; only the two
/// names and the members' team check are new. (3) Cost of doing nothing — without the team name the resolver cannot tell the IP
/// team from the restricted-content team, and without the members' check a team in a sibling top unit lets creates succeed with
/// rows no member reads.</remarks>
public static class IpRecordOwnerTeam
{
    /// <summary>Configuration key of the IP owner team's name.</summary>
    public const string OwnerTeamNameConfigKey = "IpRecords:OwnerTeamName";

    /// <summary>The IP owner team's name when <see cref="OwnerTeamNameConfigKey"/> is unset (<c>config/ip-owner-role.json</c>).</summary>
    public const string DefaultOwnerTeamName = "Spaarke IP Record Owners";

    /// <summary>Configuration key of the IP members' team's name (the team that carries IP User, DEF-3).</summary>
    public const string MembersTeamNameConfigKey = "IpRecords:MembersTeamName";

    /// <summary>The IP members' team's name when <see cref="MembersTeamNameConfigKey"/> is unset (<c>scripts/Set-IpPartySchema.ps1</c>).</summary>
    public const string DefaultMembersTeamName = "Spaarke IP Users";

    /// <summary>The configured IP owner team name, trimmed; <see cref="DefaultOwnerTeamName"/> when unset or blank.</summary>
    public static string OwnerTeamName(IConfiguration configuration) =>
        Named(configuration, OwnerTeamNameConfigKey, DefaultOwnerTeamName);

    /// <summary>The configured IP members' team name, trimmed; <see cref="DefaultMembersTeamName"/> when unset or blank.</summary>
    public static string MembersTeamName(IConfiguration configuration) =>
        Named(configuration, MembersTeamNameConfigKey, DefaultMembersTeamName);

    private static string Named(IConfiguration configuration, string key, string fallback)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return configuration[key] is { } configured && !string.IsNullOrWhiteSpace(configured) ? configured.Trim() : fallback;
    }

    /// <summary>
    /// The IP owner team in <paramref name="answerBusinessUnitId"/> (the record-first unit). A unit equal to the Secure Record unit
    /// refuses (<see cref="RestrictedContentOwnerTeamStatus.CustomerBusinessUnitIsSecureRecord"/>); a missing, ambiguous or
    /// member-holding team refuses. Called only by the resolver (<c>IpOwnerRuleCallerGuardTests</c>).
    /// </summary>
    public static Task<RestrictedContentOwnerTeamIdentity> IdentifyAsync(
        IGenericEntityService dataverse, IConfiguration configuration, Guid answerBusinessUnitId, Guid? secureBusinessUnitId,
        CancellationToken ct) =>
        RestrictedContentOwnerTeam.IdentifyAsync(dataverse, OwnerTeamName(configuration), answerBusinessUnitId, secureBusinessUnitId, ct);

    /// <summary>
    /// Whether <paramref name="topBusinessUnitId"/> (the customer top unit the walk landed on) holds exactly one non-default Owner
    /// team named <see cref="MembersTeamName"/>. Only the rows decide; nothing is cached here.
    /// </summary>
    public static async Task<IpMembersTeamStatus> MembersTeamAsync(
        IGenericEntityService dataverse, string membersTeamName, Guid topBusinessUnitId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentException.ThrowIfNullOrWhiteSpace(membersTeamName);
        var query = new QueryExpression(SecureRecordOwnerTeam.TeamEntity)
        {
            ColumnSet = new ColumnSet("teamid"),
            TopCount = 2,
            NoLock = true,
        };
        query.Criteria.AddCondition(SecureRecordOwnerTeam.NameColumn, ConditionOperator.Equal, membersTeamName);
        query.Criteria.AddCondition(SecureRecordOwnerTeam.TeamTypeColumn, ConditionOperator.Equal, SecureRecordOwnerTeam.OwnerTeamType);
        query.Criteria.AddCondition(SecureRecordOwnerTeam.IsDefaultColumn, ConditionOperator.Equal, false);
        query.Criteria.AddCondition(SecureRecordOwnerTeam.BusinessUnitColumn, ConditionOperator.Equal, topBusinessUnitId);
        var teams = (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
        return teams.Count switch
        {
            0 => IpMembersTeamStatus.MembersTeamNotFound,
            1 when teams[0].Id != Guid.Empty => IpMembersTeamStatus.Resolved,
            1 => IpMembersTeamStatus.MembersTeamNotFound,
            _ => IpMembersTeamStatus.MembersTeamAmbiguous,
        };
    }
}

/// <summary>The members' team check of <see cref="IpRecordOwnerTeam"/> (F1-1).</summary>
public enum IpMembersTeamStatus
{
    /// <summary>Exactly one non-default Owner team of the members' name in the customer top unit.</summary>
    Resolved,

    /// <summary>The walk did not reach a customer top unit, so the members' team was not read.</summary>
    NotChecked,

    /// <summary>No members' team in the customer top unit: a sibling top unit, whose rows no member's IP User reaches.</summary>
    MembersTeamNotFound,

    /// <summary>More than one members' team in the customer top unit.</summary>
    MembersTeamAmbiguous,
}

/// <summary>
/// One IP owner answer: the walk and team status (<see cref="RestrictedContentOwnerTeamStatus"/>), the members' team check, the
/// team, the answer unit, the customer top unit the walk landed on and the members read.
/// </summary>
public sealed record IpRecordOwnerTeamIdentity(
    RestrictedContentOwnerTeamStatus Status,
    IpMembersTeamStatus MembersTeam,
    Guid? OwnerTeamId,
    Guid AnswerBusinessUnitId,
    Guid? CustomerBusinessUnitId,
    int MembersFound)
{
    /// <summary>True only when the walk, the members' team and the IP owner team all resolved.</summary>
    public bool IsResolved =>
        Status == RestrictedContentOwnerTeamStatus.Resolved && MembersTeam == IpMembersTeamStatus.Resolved
        && OwnerTeamId is { } id && id != Guid.Empty;

    /// <summary>The status a refusal names: the members' check when the walk resolved but it failed, else the walk or team's.</summary>
    public string StatusName =>
        Status == RestrictedContentOwnerTeamStatus.Resolved && MembersTeam != IpMembersTeamStatus.Resolved
            ? MembersTeam.ToString()
            : Status.ToString();
}
