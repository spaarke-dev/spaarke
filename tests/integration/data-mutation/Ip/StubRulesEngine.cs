using System.Collections.Concurrent;
using Sprk.Bff.Api.Services.Ip.Engine;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>What the stub knows about one right's asset: its asset date (the date the first term runs from), its term, and its renewal task.</summary>
internal sealed record StubAsset(DateOnly AssetDate, int TermYears, string RenewalTaskCode, string RenewalCompletionCode);

/// <summary>One task the stub engine answers with (a code and a due date; never a title).</summary>
internal sealed record StubEngineTask(string TaskCode, DateOnly DueDate);

/// <summary>One CycleSchedule period: its number, the date it starts from and its expiry (the asset date it is anchored on, plus the term).</summary>
internal sealed record StubCyclePeriod(int PeriodNumber, DateOnly AnchorDate, DateOnly Expiry);

/// <summary>The stub engine's canned answer to one Action: tasks and CycleSchedule output, as data. Nothing is written anywhere.</summary>
internal sealed record StubEngineAnswer(
    Guid ActionEventId, Guid RightId, string ActionCode, IReadOnlyList<StubEngineTask> Tasks, IReadOnlyList<StubCyclePeriod> CycleSchedule);

/// <summary>One raise the stub received, as the gateway was called.</summary>
internal sealed record StubRaiseCall(Guid ActionEventId, Guid RightId, Guid? FamilyId, IpCreatingTrigger Trigger, Guid ActingUserId);

/// <summary>
/// spaarke-ip-module-r1 task 062 (FR-21, FR-23): the stub rules engine behind <see cref="IIpRulesEngineGateway"/>, for tests only. It records
/// every raise and answers with canned outcomes AS DATA: a creating Action gets canned tasks and ONE CycleSchedule renewal, the next period only
/// (rules engine §8.8, D-DK-27 revised); a renewal completion Action (e.g. <c>TM.RENEWAL</c> → <c>TM.RENEWAL.FILED</c>) gets the following
/// period, anchored on the asset date (the term expiry of the period completed), never the completion date.
/// </summary>
/// <remarks>
/// <para><b>Never Dataverse (ADR-002).</b> The stub holds no Dataverse client, no HTTP client and no BFF service; it only returns data
/// (<c>StubRulesEngineTests.TheStub_HoldsNoDataverseOrHttpDependency</c>). Writing its renewal rows back through the BFF's engine-output
/// endpoints is task 063's (those endpoints are not built yet), so the answers stop at <see cref="Answers"/>.</para>
/// <para><b>Faults.</b> <see cref="Fault"/> makes every raise throw (the gateway-failure case); <see cref="Outcome"/> is what a raise
/// returns otherwise.</para>
/// </remarks>
internal sealed class StubRulesEngine : IIpRulesEngineGateway
{
    internal const string EnqueuedCode = "ip_engine.stub.enqueued";
    internal const string UnknownRightCode = "ip_engine.stub.unknown_right";

    /// <summary>The canned docketing task every creating Action gets: report the filing to the client, one month after the base date.</summary>
    internal const string ReportFilingTaskCode = "ASSET.FILING.REPORT";

    /// <summary>The canned assets, by right (test data, set by the test).</summary>
    internal ConcurrentDictionary<Guid, StubAsset> Assets { get; } = new();

    /// <summary>Every raise received, in order.</summary>
    internal ConcurrentQueue<StubRaiseCall> Calls { get; } = new();

    /// <summary>Every answer given, in order.</summary>
    internal ConcurrentQueue<StubEngineAnswer> Answers { get; } = new();

    /// <summary>When set, every raise throws it.</summary>
    internal Exception? Fault { get; set; }

    /// <summary>What a raise of a known right returns.</summary>
    internal IpRaiseOutcome Outcome { get; set; } = new(IpRaiseOutcomeKind.Enqueued, EnqueuedCode);

    /// <inheritdoc />
    public Task<IpRaiseOutcome> RaiseCreatingActionAsync(
        Guid actionEventId, Guid rightId, Guid? familyId, IpCreatingTrigger trigger, Guid actingUserId, CancellationToken ct)
    {
        Calls.Enqueue(new StubRaiseCall(actionEventId, rightId, familyId, trigger, actingUserId));
        if (Fault is { } fault)
            throw fault;
        if (!Assets.TryGetValue(rightId, out var asset))
            return Task.FromResult(new IpRaiseOutcome(IpRaiseOutcomeKind.Refused, UnknownRightCode));

        Answers.Enqueue(AnswerCreating(actionEventId, rightId, asset));
        return Task.FromResult(Outcome);
    }

    /// <summary>Task 064 slice R1a: the engine does nothing with a reinstatement yet, and neither does the stub.</summary>
    public Task<IpRaiseOutcome> RaiseReinstatementAsync(Guid recordId, Guid rightId, Guid actingUserId, CancellationToken ct) =>
        Task.FromResult(IpRaiseOutcome.NoEngine);

    /// <summary>Rules-engine task 405d: the engine does nothing with a reopen yet, and neither does the stub.</summary>
    public Task<IpRaiseOutcome> RaiseReopenedAsync(Guid rightId, long movedFromVersion, Guid actingUserId, CancellationToken ct) =>
        Task.FromResult(IpRaiseOutcome.NoEngine);

    public IpRulesEngineCapabilities Capabilities => default;

    public Task<IpRaiseOutcome> RaisePeriodCompletedAsync(IpPeriodClosedRaise raise, Guid actingUserId, CancellationToken ct) =>
        Task.FromResult(IpRaiseOutcome.NoEngine);

    public Task<IpRaiseOutcome> RaisePeriodNotPayableAsync(IpPeriodClosedRaise raise, Guid actingUserId, CancellationToken ct) =>
        Task.FromResult(IpRaiseOutcome.NoEngine);

    public Task<IpRaiseOutcome> RaiseClosedByMistakeAsync(IpClosedByMistakeRaise raise, Guid actingUserId, CancellationToken ct) =>
        Task.FromResult(IpRaiseOutcome.NoEngine);

    /// <summary>Every changed right the stub was told about, in order.</summary>
    internal List<(Guid RightId, Guid ChangeId, Guid? PersonId)> FactsCalls { get; } = [];

    /// <summary>The start of the pass each of <see cref="FactsCalls"/> named, in the same order.</summary>
    internal List<DateTimeOffset> FactsPassStarts { get; } = [];

    /// <summary>The answer for a changed right. Not set: unavailable.</summary>
    internal Func<Guid, IpFactsChangedOutcome>? FactsAnswer { get; set; }

    public Task<IpFactsChangedOutcome> FactsChangedAsync(Guid rightId, Guid changeId, DateTimeOffset passStartedOn, Guid? actingUserId, CancellationToken ct)
    {
        FactsCalls.Add((rightId, changeId, actingUserId));
        FactsPassStarts.Add(passStartedOn);
        return Task.FromResult(FactsAnswer?.Invoke(rightId) ?? IpFactsChangedOutcome.Unavailable);
    }

    /// <summary>The stub keeps no mark of a deletion, so it cannot tell: the answer that lets nobody act.</summary>
    public Task<IReadOnlyDictionary<Guid, IpActionDeletedAnswer>> ReadDeletedByPersonAsync(IReadOnlyCollection<Guid> actionIds, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<Guid, IpActionDeletedAnswer>>(actionIds.Distinct().ToDictionary(id => id, _ => IpActionDeletedAnswer.CannotTell));

    /// <summary>The answer about a period's last payable day.</summary>
    internal IpLapseDateAnswer LastPayable { get; set; } = IpLapseDateAnswer.NoEngine;

    public Task<IpLapseDateAnswer> LastPayableDateAsync(Guid rightId, Guid renewalId, int period, CancellationToken ct) =>
        Fault is { } fault ? throw fault : Task.FromResult(LastPayable);

    /// <summary>
    /// The canned answer to a creating Action: one docketing task, and the CycleSchedule renewal for the NEXT period only (period 1, anchored on
    /// the asset date, expiring one term later), never the periods after it.
    /// </summary>
    internal static StubEngineAnswer AnswerCreating(Guid actionEventId, Guid rightId, StubAsset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        var period = new StubCyclePeriod(1, asset.AssetDate, asset.AssetDate.AddYears(asset.TermYears));
        return new StubEngineAnswer(actionEventId, rightId, "CREATING",
            [new StubEngineTask(ReportFilingTaskCode, asset.AssetDate.AddMonths(1)), new StubEngineTask(asset.RenewalTaskCode, period.Expiry)],
            [period]);
    }

    /// <summary>
    /// The canned answer to a renewal completion Action (<paramref name="completionCode"/>, e.g. <c>TM.RENEWAL.FILED</c>) of period
    /// <paramref name="completedPeriod"/>, whose expiry (the asset date it ran to) is <paramref name="completedPeriodExpiry"/>: the FOLLOWING
    /// period only, anchored on that expiry, never on <paramref name="completedOn"/> (the date the renewal was filed).
    /// </summary>
    internal StubEngineAnswer AnswerRenewalCompletion(
        Guid completionActionId, Guid rightId, string completionCode, int completedPeriod, DateOnly completedPeriodExpiry, DateOnly completedOn)
    {
        if (!Assets.TryGetValue(rightId, out var asset))
            throw new InvalidOperationException(UnknownRightCode);
        if (!string.Equals(completionCode, asset.RenewalCompletionCode, StringComparison.Ordinal))
            throw new InvalidOperationException("The completion Action is not this asset's renewal completion.");

        _ = completedOn; // deliberately unused: the next period never runs from the day the renewal was filed
        var next = new StubCyclePeriod(completedPeriod + 1, completedPeriodExpiry, completedPeriodExpiry.AddYears(asset.TermYears));
        var answer = new StubEngineAnswer(completionActionId, rightId, completionCode,
            [new StubEngineTask(asset.RenewalTaskCode, next.Expiry)], [next]);
        Answers.Enqueue(answer);
        return answer;
    }
}
