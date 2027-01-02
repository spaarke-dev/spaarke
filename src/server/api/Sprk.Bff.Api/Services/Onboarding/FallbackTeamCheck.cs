using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.ExternalAccess;

namespace Sprk.Bff.Api.Services.Onboarding;

/// <summary>What the check says of a team. The first value is the one that allows nothing and decides nothing.</summary>
internal enum FallbackTeamVerdict
{
    /// <summary>It cannot be told now: a read failed, or the environment cannot be classified.</summary>
    CouldNotFinish,

    /// <summary>The team may not own a batch's rows.</summary>
    NotAllowed,

    /// <summary>The team may own them.</summary>
    Allowed,
}

/// <summary>The answer about one team.</summary>
/// <param name="Verdict">Whether it may own rows.</param>
/// <param name="TeamId">The team asked about.</param>
/// <param name="Name">Its name, on an allowed team only, for a person to read.</param>
/// <param name="Reason">Which rule ended the check, for the log only; it names no record.</param>
internal sealed record FallbackTeamAnswer(FallbackTeamVerdict Verdict, Guid TeamId, string? Name, string Reason)
{
    /// <summary>No log names a team.</summary>
    public override string ToString() => $"{nameof(FallbackTeamAnswer)} {{ {Verdict}, {TeamId}, {Reason} }}";
}

/// <summary>
/// Whether a team may own the rows of an import batch that nothing else gives an owner (data-onboarding task 035), and how many enabled
/// people are in it. Reads only.
/// </summary>
/// <remarks>
/// <para><b>Allowed</b> means that every rule was answered from what was read:</para>
/// <list type="number">
/// <item>A non-default Owner team in the customer's business units, in or below no Secure Record unit
/// (<see cref="ConfiguredOwnerTeam.ResolveInCustomerUnitAsync"/>).</item>
/// <item>Its business unit and every unit above it are enabled.</item>
/// <item>It is not the Secure Record owner team (<see cref="SecureChildShareSynchronizer.IsSecureOwnerTeamAsync"/>).</item>
/// <item>It sits in or below no reserved unit: the ontology writer's, and the External Collaborators'. An environment without such a unit
/// has nothing in it.</item>
/// <item>It is not the Direct message owner team (<see cref="DirectMessageOwnerTeam.IdentifyDirectMessageOwnerTeamAsync"/>: only a
/// configuration that names no such team means there is none).</item>
/// </list>
/// <para>What cannot be read, a name two units carry, and a setting that leads nowhere are
/// <see cref="FallbackTeamVerdict.CouldNotFinish"/>. Names are matched by Dataverse only, and units compared by id.</para>
/// <para><b>One instance per call.</b> What was told is kept for the call; what could not be finished is asked again.</para>
/// <para><b>Placement and component justification (CLAUDE.md §10, §11).</b> In the BFF because the rules it asks and the identity it reads
/// with are here. Existing: <see cref="ConfiguredOwnerTeam"/>, <see cref="SecureChildShareSynchronizer"/> and
/// <see cref="DirectMessageOwnerTeam"/>, which it asks. Extension: each answers one of the rules for its own callers, and none has all of
/// them. Cost of doing nothing: the route that stores a team and the answers that use it would have no common rule.</para>
/// </remarks>
internal sealed class FallbackTeamCheck(
    IGenericEntityService dataverse, IConfiguration configuration, DirectMessageOwnerTeam directMessageOwnerTeam, ILogger logger)
{
    /// <summary>The business unit of the ontology writer's application user, as the provisioning creates it
    /// (<c>SecureRecordSetupProcedure.OntologyWriterBusinessUnitName</c>, in a project the BFF does not reference).
    /// Enforced by: <c>OntologyWriterUnitScriptGuardTests</c>, which holds every spelling of the name to one value.</summary>
    internal const string OntologyWriterBusinessUnitName = "Spaarke Ontology Writer";

    private const string AccessModeColumn = "accessmode";

    /// <summary>What <see cref="IsEnabledPerson"/> reads of a <c>systemuser</c>.</summary>
    internal static readonly string[] PersonColumns = ["isdisabled", AccessModeColumn, ApplicationUserCheck.ApplicationIdAttribute];

    private readonly Dictionary<Guid, FallbackTeamAnswer> _told = [];
    private readonly Dictionary<Guid, int> _people = [];

    /// <summary>Whether <paramref name="teamId"/> may own rows. A fault is an answer; cancellation propagates.</summary>
    internal async Task<FallbackTeamAnswer> CheckAsync(Guid teamId, CancellationToken ct)
    {
        if (_told.TryGetValue(teamId, out var told))
            return told;

        FallbackTeamAnswer answer;
        try
        {
            answer = await DecideAsync(teamId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            answer = Unfinished(teamId, ex.GetType().Name);
        }

        if (answer.Verdict == FallbackTeamVerdict.CouldNotFinish)
        {
            logger.LogError("Fallback team {TeamId}: the check could not finish ({Reason})", teamId, answer.Reason);
            return answer;
        }

        if (answer.Verdict == FallbackTeamVerdict.NotAllowed)
            logger.LogWarning("Fallback team {TeamId}: not allowed ({Reason})", teamId, answer.Reason);

        return _told[teamId] = answer;
    }

    /// <summary>How many enabled people are in the team; null when that could not be read, or a member came back without his state or his
    /// access mode. Who is a person is <see cref="InternalShareEndpoints.IsPerson"/>'s to say.</summary>
    internal async Task<int?> EnabledPeopleAsync(Guid teamId, CancellationToken ct)
    {
        if (_people.TryGetValue(teamId, out var known))
            return known;

        try
        {
            var query = SecureRecordIsolationCensus.Query("systemuser", ["systemuserid", .. PersonColumns]);
            query.AddLink("teammembership", "systemuserid", "systemuserid", JoinOperator.Inner)
                .LinkCriteria.AddCondition("teamid", ConditionOperator.Equal, teamId);
            var members = (await SecureRecordIsolationCensus.RetrieveAllAsync(dataverse, query, ct).ConfigureAwait(false)).DistinctBy(u => u.Id).ToList();
            if (members.Any(u => u.GetAttributeValue<bool?>("isdisabled") is null || AccessModeOf(u) is null))
            {
                logger.LogWarning("Fallback team {TeamId}: a member's state or access mode was not returned, so its people are not counted", teamId);
                return null;
            }

            return _people[teamId] = members.Count(IsEnabledPerson);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("Fallback team {TeamId}: its people could not be counted ({Fault})", teamId, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Whether a <c>systemuser</c> row, read with <see cref="PersonColumns"/>, is an enabled person. A row without its state or its access
    /// mode is none, and neither is an application user.</summary>
    internal static bool IsEnabledPerson(Entity user) =>
        user.GetAttributeValue<bool?>("isdisabled") == false
        && !ApplicationUserCheck.IsApplicationUser(user) && InternalShareEndpoints.IsPerson(AccessModeOf(user), applicationId: null);

    private async Task<FallbackTeamAnswer> DecideAsync(Guid teamId, CancellationToken ct)
    {
        // As CustomerUnits reads it: a setting that is no id is one that is not set.
        Guid? customerUnit = Guid.TryParse(configuration[ExternalAccessOptionsValidator.CustomerBusinessUnitKey], out var unit) ? unit : null;
        var team = await ConfiguredOwnerTeam.ResolveInCustomerUnitAsync(
            dataverse, configuration, new ConfiguredOwnerTeamReference(teamId, null, null), customerUnit, ct).ConfigureAwait(false);
        if (!team.IsResolved)
        {
            return team is { Status: ConfiguredOwnerTeamStatus.NotFound } or { Status: ConfiguredOwnerTeamStatus.OutsideCustomerUnit, PlacementUnread: false }
                ? NotAllowed(teamId, team.Status.ToString())
                : Unfinished(teamId, team.PlacementUnread ? nameof(team.PlacementUnread) : team.Status.ToString());
        }

        if (string.IsNullOrWhiteSpace(team.TeamName) || team.UnitsToRoot.Count == 0)
            return Unfinished(teamId, "TeamIncomplete");

        if (team.UnitsToRoot.Any(u => u.IsDisabled == true))
            return NotAllowed(teamId, "UnitDisabled");
        if (team.UnitsToRoot.Any(u => u.IsDisabled is null))
            return Unfinished(teamId, "UnitStateUnread");

        var (secure, _) = await SecureChildShareSynchronizer.IsSecureOwnerTeamAsync(dataverse, configuration, teamId, ct).ConfigureAwait(false);
        if (secure != false)
            return secure is null ? Unfinished(teamId, "SecureTeamUndetermined") : NotAllowed(teamId, "SecureTeam");

        foreach (var name in new[] { OntologyWriterBusinessUnitName, ExternalCollaboratorPlacement.BusinessUnitName })
        {
            var reserved = await UnitsNamedAsync(name, ct).ConfigureAwait(false);
            if (reserved.Count > 1)
                return Unfinished(teamId, "ReservedUnitAmbiguous");
            if (reserved is [var reservedUnit] && team.UnitsToRoot.Any(u => u.Id == reservedUnit))
                return NotAllowed(teamId, "ReservedUnit");
        }

        var direct = await directMessageOwnerTeam.IdentifyDirectMessageOwnerTeamAsync(ct).ConfigureAwait(false);
        if (!direct.IsNotConfigured)
        {
            if (!direct.IsIdentified)
                return Unfinished(teamId, "DirectTeamUndetermined");
            if (direct.TeamId == teamId)
                return NotAllowed(teamId, "DirectTeam");
        }

        return new FallbackTeamAnswer(FallbackTeamVerdict.Allowed, teamId, team.TeamName, "Allowed");
    }

    /// <summary>The business units Dataverse finds under a name, two at most: a second one is enough to know that the name does not tell.</summary>
    private async Task<IReadOnlyList<Guid>> UnitsNamedAsync(string name, CancellationToken ct)
    {
        var query = SecureRecordIsolationCensus.Query("businessunit", "businessunitid");
        query.TopCount = 2;
        query.Criteria.AddCondition("name", ConditionOperator.Equal, name);
        return [.. (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.Select(u => u.Id)];
    }

    private static int? AccessModeOf(Entity user) => user.GetAttributeValue<OptionSetValue>(AccessModeColumn)?.Value;

    private static FallbackTeamAnswer NotAllowed(Guid teamId, string reason) => new(FallbackTeamVerdict.NotAllowed, teamId, null, reason);

    private static FallbackTeamAnswer Unfinished(Guid teamId, string reason) => new(FallbackTeamVerdict.CouldNotFinish, teamId, null, reason);
}
