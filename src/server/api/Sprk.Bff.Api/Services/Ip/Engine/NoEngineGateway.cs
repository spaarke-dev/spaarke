namespace Sprk.Bff.Api.Services.Ip.Engine;

/// <summary>
/// spaarke-ip-module-r1 task 062 (FR-23; contract notes/ip-fact-contract-v1.md §2.3): the default <see cref="IIpRulesEngineGateway"/> while no
/// rules engine is configured. It raises nothing, queues nothing and returns <see cref="IpRaiseOutcome.NoEngine"/>; it logs one line, "rules
/// engine seam: none", when the singleton is first built, and nothing per create. A right is created and no task appears.
/// </summary>
/// <remarks>Registered with <c>TryAdd</c> in <c>IpModule</c>, so a host that registers an engine first keeps its own. Justification (CLAUDE.md
/// §11): see <see cref="IIpRulesEngineGateway"/>.</remarks>
internal sealed class NoEngineGateway : IIpRulesEngineGateway
{
    public NoEngineGateway(ILogger<NoEngineGateway> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        logger.LogInformation("[IP-ENGINE] rules engine seam: none");
    }

    /// <inheritdoc />
    public Task<IpRaiseOutcome> RaiseCreatingActionAsync(
        Guid actionEventId, Guid rightId, Guid? familyId, IpCreatingTrigger trigger, Guid actingUserId, CancellationToken ct) =>
        Task.FromResult(IpRaiseOutcome.NoEngine);

    /// <inheritdoc />
    public Task<IpRaiseOutcome> RaiseReinstatementAsync(Guid recordId, Guid rightId, Guid actingUserId, CancellationToken ct) =>
        Task.FromResult(IpRaiseOutcome.NoEngine);

    /// <inheritdoc />
    public Task<IpRaiseOutcome> RaiseReopenedAsync(Guid rightId, long movedFromVersion, Guid actingUserId, CancellationToken ct) =>
        Task.FromResult(IpRaiseOutcome.NoEngine);

    /// <inheritdoc />
    public IpRulesEngineCapabilities Capabilities => new(TakesClosedByMistake: false, TakesNotPayable: false);

    /// <inheritdoc />
    public Task<IpRaiseOutcome> RaisePeriodCompletedAsync(IpPeriodClosedRaise raise, Guid actingUserId, CancellationToken ct) =>
        Task.FromResult(IpRaiseOutcome.NoEngine);

    /// <inheritdoc />
    public Task<IpRaiseOutcome> RaisePeriodNotPayableAsync(IpPeriodClosedRaise raise, Guid actingUserId, CancellationToken ct) =>
        Task.FromResult(IpRaiseOutcome.NoEngine);

    /// <inheritdoc />
    public Task<IpRaiseOutcome> RaiseClosedByMistakeAsync(IpClosedByMistakeRaise raise, Guid actingUserId, CancellationToken ct) =>
        Task.FromResult(IpRaiseOutcome.NoEngine);

    /// <inheritdoc />
    public Task<IpFactsChangedOutcome> FactsChangedAsync(Guid rightId, Guid changeId, DateTimeOffset passStartedOn, Guid? actingUserId, CancellationToken ct) =>
        Task.FromResult(IpFactsChangedOutcome.Unavailable);

    /// <summary>With no engine there is no mark of a deletion: <see cref="IpActionDeletedAnswer.NotDeleted"/>, and an empty id cannot be told, as with one.</summary>
    /// <remarks>This holds while the engine's entry point is registered without a condition. If its registration ever depends on a setting, marks from before could exist, and
    /// this answer must become <see cref="IpActionDeletedAnswer.CannotTell"/>.</remarks>
    public Task<IReadOnlyDictionary<Guid, IpActionDeletedAnswer>> ReadDeletedByPersonAsync(IReadOnlyCollection<Guid> actionIds, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<Guid, IpActionDeletedAnswer>>(actionIds.Distinct().ToDictionary(
            id => id, id => id == Guid.Empty ? IpActionDeletedAnswer.CannotTell : IpActionDeletedAnswer.NotDeleted));

    /// <inheritdoc />
    public Task<IpLapseDateAnswer> LastPayableDateAsync(Guid rightId, Guid renewalId, int period, CancellationToken ct) => Task.FromResult(IpLapseDateAnswer.NoEngine);
}
