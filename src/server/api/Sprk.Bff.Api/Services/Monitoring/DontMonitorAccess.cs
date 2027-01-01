using Microsoft.Xrm.Sdk.Query;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Monitoring;

/// <summary>Whether the caller may change the flag of a record, and who they are. <see cref="SystemUserId"/> is set only with
/// <see cref="DontMonitorStatus.Ok"/>.</summary>
public sealed record DontMonitorAccessDecision(DontMonitorStatus Status, Guid SystemUserId = default);

/// <summary>
/// Whether the caller may set and clear Don't Monitor on a record (spaarke-data-onboarding-r1 task 046; ADR-008, ADR-028): a table that has the
/// flag, the caller's own Read and Write on the record, asked with their token, and then membership of Monitoring administrators
/// (<see cref="MonitoringAdministrators"/>). Asked by the route's filter, and again by <see cref="DontMonitorService"/> before a flag is cleared.
/// </summary>
/// <remarks>
/// <para>Fails closed. A right that is missing is a 404 or 403; a question that was not answered, or that took longer than
/// <see cref="CheckTimeout"/>, is <see cref="DontMonitorStatus.Unavailable"/>, never one of them.</para>
/// <para>§11: <i>Existing</i> - <c>RecordRouteAccessAuthorizationFilter</c> and <c>OnboardingCapabilityAuthority</c>. <i>Extension</i> - the first
/// answers a fault as a missing right and knows no team; the second's capabilities are teams without a record. <i>Cost of doing nothing</i> - the
/// route has no check that can be asked twice.</para>
/// </remarks>
public sealed class DontMonitorAccess
{
    internal static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(10);

    private const string PolicyTable = "sprk_policy";
    private const string PolicyCodeColumn = "sprk_policycode";

    private readonly CallerRecordAccessProbe _probe;
    private readonly MonitoringAdministrators _administrators;
    private readonly IGenericEntityService _entities;
    private readonly TimeProvider _clock;
    private readonly ILogger<DontMonitorAccess> _logger;

    public DontMonitorAccess(
        CallerRecordAccessProbe probe, MonitoringAdministrators administrators, IGenericEntityService entities, TimeProvider clock,
        ILogger<DontMonitorAccess> logger)
    {
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _administrators = administrators ?? throw new ArgumentNullException(nameof(administrators));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Decides for the caller of <paramref name="callerToken"/>. Throws only for the caller's own cancellation.</summary>
    public async Task<DontMonitorAccessDecision> DecideAsync(string? callerToken, string table, Guid id, CancellationToken ct)
    {
        if (!SignalEvaluator.HasFlag(table) || id == Guid.Empty)
            return new DontMonitorAccessDecision(DontMonitorStatus.RecordNotFound);

        using var limit = new CancellationTokenSource(CheckTimeout, _clock);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
        DontMonitorAccessDecision decision;
        try
        {
            decision = await AskAsync(callerToken, table, id, either.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError("Don't Monitor on {Table} {RecordId}: the caller's rights could not be asked ({Fault})", table, id, ex.GetType().Name);
            return new DontMonitorAccessDecision(DontMonitorStatus.Unavailable);
        }

        ct.ThrowIfCancellationRequested();
        if (decision.Status != DontMonitorStatus.Ok)
            _logger.LogWarning("Don't Monitor on {Table} {RecordId}: refused ({Status})", table, id, decision.Status);
        return decision;
    }

    private async Task<DontMonitorAccessDecision> AskAsync(string? callerToken, string table, Guid id, CancellationToken ct)
    {
        var caller = await _probe.GetCallerIdentityAsync(callerToken, ct).ConfigureAwait(false);
        if (caller.SystemUserId is not { } person)
            return new DontMonitorAccessDecision(caller.State == CallerIdentityState.Nobody ? DontMonitorStatus.RecordNotFound : DontMonitorStatus.Unavailable);

        var entitySet = await _entities.GetEntitySetNameAsync(table, ct).ConfigureAwait(false);
        if (await _probe.GetCallerRightsForAuthorizationGateOrUnknownAsync(callerToken, entitySet, id, ct).ConfigureAwait(false) is not { } rights)
            return new DontMonitorAccessDecision(DontMonitorStatus.Unavailable);
        if (!rights.HasFlag(AccessRights.Read))
            return new DontMonitorAccessDecision(DontMonitorStatus.RecordNotFound);
        if (!rights.HasFlag(AccessRights.Write))
            return new DontMonitorAccessDecision(DontMonitorStatus.WriteRequired);

        return await _administrators.IsMemberAsync(person, ct).ConfigureAwait(false) switch
        {
            true => new DontMonitorAccessDecision(DontMonitorStatus.Ok, person),
            false => new DontMonitorAccessDecision(DontMonitorStatus.AdminRequired),
            null => new DontMonitorAccessDecision(DontMonitorStatus.Unavailable),
        };
    }

    /// <summary>Those of the policies <paramref name="codes"/> that the caller may read, asked with their token, in ordinal order. A policy that
    /// is not found, or whose answer is missing, is not among them.</summary>
    public async Task<IReadOnlyList<string>> ReadablePoliciesAsync(string? callerToken, IReadOnlyList<string> codes, CancellationToken ct)
    {
        if (codes.Count == 0)
            return [];

        var query = new QueryExpression(PolicyTable) { ColumnSet = new ColumnSet(PolicyCodeColumn), NoLock = true };
        query.Criteria.AddCondition(PolicyCodeColumn, ConditionOperator.In, [.. codes]);
        var policies = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
        var entitySet = await _entities.GetEntitySetNameAsync(PolicyTable, ct).ConfigureAwait(false);
        var rights = await _probe.GetCallerRightsForRecordsOrUnknownAsync(callerToken, [.. policies.Select(p => (entitySet, p.Id))], ct).ConfigureAwait(false);
        return
        [
            .. policies.Zip(rights, (policy, right) => (Code: policy.GetAttributeValue<string>(PolicyCodeColumn), Reads: right?.HasFlag(AccessRights.Read) == true))
                .GroupBy(p => p.Code, StringComparer.Ordinal)
                .Where(g => g.All(p => p.Reads) && codes.Contains(g.Key, StringComparer.Ordinal))
                .Select(g => g.Key)
                .Order(StringComparer.Ordinal),
        ];
    }
}
