using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.Findings;

/// <summary>Who a right's finding Task is for. A failed read is not an answer: <see cref="IsKnown"/> is then false.</summary>
/// <param name="IsKnown">It was read.</param>
/// <param name="Contact">The contact; null when there is nobody.</param>
internal readonly record struct RenewalFindingPerson(bool IsKnown, Guid? Contact);

/// <summary>
/// spaarke-rules-engine-r1 task 405m: who the Task that shows a right's findings is for. It is Assigned Paralegal 1, and only while that contact is one enabled person, not
/// external, who can already read the right (<see cref="RightReaderCheck"/>). Being named gives nobody access.
/// </summary>
/// <remarks>
/// <para>The right has no people columns: the paralegal is the one of the matter in the right's own matter column. The matter is read as the application for this one contact and
/// for nothing else; no id or value of it leaves <see cref="ParalegalAsync"/>.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="RightReaderCheck"/>, used here, and <c>TaskAssigneeRoles</c>, which names the column.
/// (2) Extension: the engine's own assignee decision starts from a source Action, which this Task has not. (3) Cost of doing nothing: the Task is never assigned.</para>
/// </remarks>
internal sealed class RenewalFindingAssignee
{
    private const string MatterColumn = "sprk_matterid";
    private const string MatterTable = "sprk_matter";
    private const string ParalegalColumn = "sprk_assignedparalegal1";
    private const string Producer = "rules-renewal-check";

    private readonly IGenericEntityService _dataverse;
    private readonly RightReaderCheck _readers;
    private readonly ILogger<RenewalFindingAssignee> _logger;

    public RenewalFindingAssignee(
        IGenericEntityService dataverse, ContactUserRepresentation people, ISystemUserIdentityResolver identities, IServiceScopeFactory scopes, ILogger<RenewalFindingAssignee> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _readers = new RightReaderCheck(_dataverse, people, scopes, _logger, Producer, identities ?? throw new ArgumentNullException(nameof(identities)));
    }

    /// <summary>The paralegal named for the right now. No matter, a matter that does not exist and one with no paralegal are all nobody.</summary>
    internal async Task<RenewalFindingPerson> ParalegalAsync(Guid rightId, CancellationToken ct)
    {
        try
        {
            var right = await _dataverse.RetrieveAsync(IpFamilyInvariant.RightTable, rightId, [MatterColumn], ct).ConfigureAwait(false);
            if (right.GetAttributeValue<EntityReference>(MatterColumn) is not { } matter)
                return new RenewalFindingPerson(true, null);
            var named = await MatterAsync(matter.Id, ct).ConfigureAwait(false);
            return new RenewalFindingPerson(true, named?.GetAttributeValue<EntityReference>(ParalegalColumn)?.Id);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(RenewalCheckEvents.FindingTaskNotDone, "[RENEWAL-CHECK] Who the finding Task of right {RightId} is for could not be read ({ExceptionType}).",
                rightId, ex.GetType().Name);
            return default;
        }
    }

    /// <summary>Whether the contact may be named on a Task about the right: true, a definite no, or null when it could not be found out.</summary>
    internal async Task<bool?> MayReadAsync(Guid contact, Guid rightId, CancellationToken ct)
    {
        using var lease = _readers.Lease();
        var answer = await _readers.AskAsync(lease, contact, rightId, ct).ConfigureAwait(false);
        if (answer.MayRead != true)
        {
            _logger.LogInformation("[RENEWAL-CHECK] The finding Task of right {RightId} is not assigned to contact {ContactId} ({Answer}, {Outcome}, {ExceptionType}).",
                rightId, contact, answer.MayRead is null ? "not_answered" : "refused", answer.Outcome ?? "access", answer.Fault?.GetType().Name ?? "none");
        }

        return answer.MayRead;
    }

    /// <summary>The matter's paralegal column; null when there is no such row.</summary>
    private async Task<Entity?> MatterAsync(Guid matterId, CancellationToken ct)
    {
        try
        {
            return await _dataverse.RetrieveAsync(MatterTable, matterId, [ParalegalColumn], ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return null;
        }
    }
}
