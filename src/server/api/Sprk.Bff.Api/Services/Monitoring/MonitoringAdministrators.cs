using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Monitoring;

/// <summary>
/// Whether a user may set and clear Don't Monitor (spaarke-data-onboarding-r1 task 043): membership of the one configured "Monitoring
/// administrators" team, resolved as the batch approver team is (<see cref="ConfiguredOwnerTeam.ResolveInCustomerUnitAsync"/>, by id only) and
/// read app-only on every call, never cached. Fails closed: only <see langword="true"/> admits.
/// </summary>
/// <remarks>The caller names the user from that person's own token (WhoAmI) and sets the time limit; both are <see cref="DontMonitorAccess"/>.</remarks>
public sealed class MonitoringAdministrators
{
    private readonly IGenericEntityService _dataverse;
    private readonly IConfiguration _configuration;
    private readonly ILogger<MonitoringAdministrators> _logger;

    public MonitoringAdministrators(IGenericEntityService dataverse, IConfiguration configuration, ILogger<MonitoringAdministrators> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>True only for a member of the one configured team; false when the person is not one or no such team is configured; null when a read
    /// failed, so that it is not told. Throws only for the caller's own cancellation.</summary>
    public async Task<bool?> IsMemberAsync(Guid systemUserId, CancellationToken ct)
    {
        if (systemUserId == Guid.Empty)
            return Refused(systemUserId, "no_user");

        try
        {
            var reference = ConfiguredOwnerTeamReference.FromConfiguration(
                _configuration, MonitoringAdminOptions.TeamIdKey, MonitoringAdminOptions.TeamNameKey, MonitoringAdminOptions.BusinessUnitIdKey);
            if (reference.TeamId is null)
                return Refused(systemUserId, "team_id_not_configured");
            if (reference.TeamId == ConfiguredOwnerTeamReference.ImportBatchApprover(_configuration).TeamId)
                return Refused(systemUserId, "team_is_the_batch_approver_team"); // two duties, two teams

            var customerUnit = Guid.TryParse(_configuration[ExternalAccessOptionsValidator.CustomerBusinessUnitKey]?.Trim(), out var unit)
                ? unit
                : (Guid?)null;
            var team = await ConfiguredOwnerTeam.ResolveInCustomerUnitAsync(_dataverse, _configuration, reference, customerUnit, ct)
                .ConfigureAwait(false);
            if (!team.IsResolved)
            {
                Refused(systemUserId, team.Status.ToString());
                return team.PlacementUnread ? null : false;
            }

            return await ConfiguredOwnerTeam.HasMemberAsync(_dataverse, team.TeamId!.Value, systemUserId, ct).ConfigureAwait(false)
                || Refused(systemUserId, "not_a_member");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The type only: the text of a Dataverse fault can name a person.
            Refused(systemUserId, ex.GetType().Name);
            return null;
        }
    }

    private bool Refused(Guid systemUserId, string reason)
    {
        _logger.LogWarning("Monitoring administrators: systemuser {SystemUserId} refused: {Reason}", systemUserId, reason);
        return false;
    }
}
