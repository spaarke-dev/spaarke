using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Onboarding;

/// <summary>An onboarding admin capability, each held by membership of one configured Dataverse team (task 036c; 054 adds SignCrosswalk).</summary>
public enum OnboardingCapability
{
    /// <summary>Approve a validated import batch: membership of the batch approver team (<c>OnboardingAdmin:BatchApproverTeam*</c>).</summary>
    ApproveBatch = 1,

    /// <summary>
    /// Operate an import batch (task 048; uac-r2 2026-12-08, owner D-ON-24): create one, and set its trigger policy request. Membership of
    /// the batch's owner team, which is the configured batch approver team (the team that owns every batch, bound by its id); for a
    /// route on an existing batch the batch must also be owned by that team (<see cref="OnboardingCapabilityAuthority.DecideForBatchAsync"/>).
    /// </summary>
    OperateBatch = 2,
}

/// <summary>Why an onboarding capability was granted or refused (operators' logs only; the caller always sees one 403).</summary>
public enum OnboardingCapabilityReason
{
    Granted = 0,
    CallerUnresolved = 1,
    TeamUnresolved = 2,
    NotAMember = 3,
    ReadFault = 4,
    Timeout = 5,

    /// <summary>The batch does not exist, or is not owned by the capability's team (a route on one batch; the caller sees 404).</summary>
    BatchUnknownOrNotOwned = 6,
}

/// <summary>The capability decision. <see cref="SystemUserId"/> is the caller resolved from their own token (WhoAmI).</summary>
public sealed record OnboardingCapabilityDecision(Guid? SystemUserId, OnboardingCapabilityReason Reason)
{
    /// <summary>True only when granted and the caller is known.</summary>
    public bool IsGranted => Reason == OnboardingCapabilityReason.Granted && SystemUserId is { } id && id != Guid.Empty;
}

/// <summary>
/// Decides whether the caller holds an onboarding capability (task 036c; uac-r2 rulings 2026-12-08, ADR-008, ADR-028): the caller is
/// resolved from their OWN token (WhoAmI over the OBO exchange, <see cref="CallerRecordAccessProbe.GetCallerSystemUserIdAsync"/>), the
/// team is resolved exactly as the ownership resolver resolves the batch approver team (<see cref="ConfiguredOwnerTeam.ResolveInCustomerUnitAsync"/>:
/// one non-default Owner team, in the customer subtree; for batch approval only ever by its configured id, <see cref="RequiresTeamId"/>), and membership is read app-only from <c>teammembership</c> on every call, never
/// from a token claim and never cached. Fails closed: an unresolved caller or team, a non-member, a fault or a timeout all refuse.
/// </summary>
public class OnboardingCapabilityAuthority
{
    internal static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(10);

    private readonly CallerRecordAccessProbe _probe;
    private readonly IGenericEntityService _dataverse;
    private readonly IConfiguration _configuration;
    private readonly ILogger<OnboardingCapabilityAuthority> _logger;

    public OnboardingCapabilityAuthority(
        CallerRecordAccessProbe probe, IGenericEntityService dataverse, IConfiguration configuration, ILogger<OnboardingCapabilityAuthority> logger)
    {
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The team reference a capability is held through.</summary>
    internal static ConfiguredOwnerTeamReference TeamOf(OnboardingCapability capability, IConfiguration configuration) => capability switch
    {
        OnboardingCapability.ApproveBatch or OnboardingCapability.OperateBatch => ConfiguredOwnerTeamReference.ImportBatchApprover(configuration),
        _ => throw new ArgumentOutOfRangeException(nameof(capability), "Not an onboarding capability."),
    };

    /// <summary>
    /// uac-r2 gate K-a (2026-12-09): whether the capability's team must be configured by its immutable id. Batch approval does: found by
    /// name, an administrator who renames the team and gives another team in that business unit its name would choose who may approve.
    /// Scoped to the capability: <see cref="ConfiguredOwnerTeam"/> and the ownership resolver keep their name-and-business-unit path.
    /// </summary>
    internal static bool RequiresTeamId(OnboardingCapability capability) =>
        capability is OnboardingCapability.ApproveBatch or OnboardingCapability.OperateBatch;

    /// <summary>Decides the capability for the caller of <paramref name="callerBearerToken"/>. Throws only for the caller's own cancellation.</summary>
    public virtual Task<OnboardingCapabilityDecision> DecideAsync(
        string? callerBearerToken, OnboardingCapability capability, CancellationToken ct) =>
        DecideCoreAsync(callerBearerToken, capability, batchId: null, ct);

    /// <summary>
    /// Decides the capability on ONE existing batch (task 048; uac-r2 2026-12-08): as <see cref="DecideAsync"/>, and then the batch must
    /// exist and be owned by the capability's team itself (<c>ownerid</c> = that team, read app-only). A batch that does not exist, or is
    /// owned by anyone else (another team, a user), is <see cref="OnboardingCapabilityReason.BatchUnknownOrNotOwned"/>; the route answers it
    /// and a non-member with one 404, so a caller who may not operate the batch never learns whether it exists. The batch is read only for
    /// a member. Throws only for the caller's own cancellation.
    /// </summary>
    public virtual Task<OnboardingCapabilityDecision> DecideForBatchAsync(
        string? callerBearerToken, OnboardingCapability capability, Guid batchId, CancellationToken ct) =>
        batchId == Guid.Empty
            ? throw new ArgumentException("A batch decision needs the batch id.", nameof(batchId))
            : DecideCoreAsync(callerBearerToken, capability, batchId, ct);

    private async Task<OnboardingCapabilityDecision> DecideCoreAsync(
        string? callerBearerToken, OnboardingCapability capability, Guid? batchId, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(CheckTimeout);
        Guid? caller = null;
        try
        {
            caller = await _probe.GetCallerSystemUserIdAsync(callerBearerToken, timeout.Token).ConfigureAwait(false);
            if (caller is not { } systemUserId || systemUserId == Guid.Empty)
            {
                return Refused(null, capability, OnboardingCapabilityReason.CallerUnresolved);
            }

            var reference = TeamOf(capability, _configuration);
            if (RequiresTeamId(capability) && reference.TeamId is null)
            {
                // uac-r2 gate K-a (defence in depth behind the start-up validation): this capability's team is bound by its immutable id
                // and is never resolved by name. With no id, nothing is read and everyone is refused.
                _logger.LogError(
                    "Onboarding capability {Capability}: the team is not configured by id ({Setting}); a name and business unit alone are not used for this capability",
                    capability, ConfiguredOwnerTeamReference.ImportBatchApproverTeamIdKey);
                return Refused(systemUserId, capability, OnboardingCapabilityReason.TeamUnresolved);
            }

            var customerUnit = Guid.TryParse(_configuration[ExternalAccessOptionsValidator.CustomerBusinessUnitKey]?.Trim(), out var unit)
                ? unit
                : (Guid?)null;
            var team = await ConfiguredOwnerTeam.ResolveInCustomerUnitAsync(
                _dataverse, _configuration, reference, customerUnit, timeout.Token).ConfigureAwait(false);
            if (!team.IsResolved)
            {
                _logger.LogError("Onboarding capability {Capability}: the team cannot be used ({Status}: {Reason})", capability, team.Status, team.Reason);
                return Refused(systemUserId, capability, OnboardingCapabilityReason.TeamUnresolved);
            }

            var membership = new QueryExpression("teammembership") { ColumnSet = new ColumnSet("teamid"), TopCount = 1, NoLock = true };
            membership.Criteria.AddCondition("teamid", ConditionOperator.Equal, team.TeamId!.Value);
            membership.Criteria.AddCondition("systemuserid", ConditionOperator.Equal, systemUserId);
            var rows = (await _dataverse.RetrieveMultipleAsync(membership, timeout.Token).ConfigureAwait(false))?.Entities;
            if (rows is not { Count: > 0 })
            {
                return Refused(systemUserId, capability, OnboardingCapabilityReason.NotAMember);
            }

            if (batchId is { } batch && !await IsOwnedByTeamAsync(batch, team.TeamId!.Value, timeout.Token).ConfigureAwait(false))
            {
                return Refused(systemUserId, capability, OnboardingCapabilityReason.BatchUnknownOrNotOwned);
            }

            _logger.LogInformation("Onboarding capability {Capability} granted to systemuser {SystemUserId}", capability, systemUserId);
            return new OnboardingCapabilityDecision(systemUserId, OnboardingCapabilityReason.Granted);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return Refused(caller, capability, OnboardingCapabilityReason.Timeout);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Onboarding capability {Capability}: the check faulted for systemuser {SystemUserId}; refusing (fail closed)",
                capability, caller);
            return Refused(caller, capability, OnboardingCapabilityReason.ReadFault);
        }
    }

    /// <summary>
    /// Whether the batch exists and its <c>ownerid</c> is the team <paramref name="teamId"/>. A batch that does not exist is false; any
    /// other read fault propagates (the caller's catch refuses with <see cref="OnboardingCapabilityReason.ReadFault"/>).
    /// </summary>
    private async Task<bool> IsOwnedByTeamAsync(Guid batchId, Guid teamId, CancellationToken ct)
    {
        Microsoft.Xrm.Sdk.Entity? row;
        try
        {
            row = await _dataverse.RetrieveAsync(
                Spaarke.Dataverse.Onboarding.ImportBatchStore.EntityName, batchId, [Spaarke.Dataverse.Onboarding.ImportBatchStore.OwnerColumn], ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (Spaarke.Dataverse.Onboarding.ImportBatchStore.IsRecordNotFoundFault(ex))
        {
            return false;
        }

        var owner = row?.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>(Spaarke.Dataverse.Onboarding.ImportBatchStore.OwnerColumn);
        return owner is not null && string.Equals(owner.LogicalName, "team", StringComparison.OrdinalIgnoreCase) && owner.Id == teamId;
    }

    private OnboardingCapabilityDecision Refused(Guid? systemUserId, OnboardingCapability capability, OnboardingCapabilityReason reason)
    {
        _logger.LogWarning("Onboarding capability {Capability} refused for systemuser {SystemUserId}: {Reason}", capability, systemUserId, reason);
        return new OnboardingCapabilityDecision(systemUserId, reason);
    }
}
