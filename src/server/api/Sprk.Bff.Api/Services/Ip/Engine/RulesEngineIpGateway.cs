using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;

namespace Sprk.Bff.Api.Services.Ip.Engine;

/// <summary>
/// spaarke-ip-module-r1 task 062 (FR-23; owner decision B, 2026-12-16): the engine-backed <see cref="IIpRulesEngineGateway"/>. It is THE ONE
/// caller of <see cref="IpActionEntry.RaiseAsync"/> (pinned by <c>IpActionEntryCallerGuardTests.AllowedCallers</c>, reviewed by uac-r2): it maps
/// IP's trigger to the engine's, passes the acting user's id through, and maps the engine's answer back.
/// </summary>
/// <remarks>
/// <para><b>Trust.</b> The entry point never checks the user. The only access gate is IP's own, and it has already run when this is called:
/// <see cref="IpCreatingActionRaiser"/> checks AppendTo on the right AS THE ACTING USER, then writes the Action app-only, then calls this
/// (uac-r2 ruling 1; no second check here, ruling 1e). It is the raiser's only gateway caller, and the raiser's own entry points are pinned by
/// <c>IpCreatingActionWriterGuardTests</c>.</para>
/// <para><b>Results.</b> <c>Enqueued</c> and <c>AlreadyEnqueued</c> map to the same kinds. <c>Refused</c> keeps the engine's code
/// (<c>rules.ip_entry.*</c>). <c>Unavailable</c> (a retryable read or submit fault in the engine) becomes
/// <see cref="IpRaiseOutcomeKind.Unavailable"/>, with the engine's code. None of them changes the right write's result: the raiser logs the code
/// with ids and returns. The codes stay in server logs only; no HTTP response carries them (uac-r2 obligation 6). The entry point never throws
/// except for the caller's cancellation, which passes through.</para>
/// <para><b>The read.</b> <see cref="ReadDeletedByPersonAsync"/> asks the engine for its marks (<see cref="RunRecorder.ReadDeletedActionsAsync"/>, which throws only for
/// the caller's cancellation) and maps each answer; whatever is not a plain yes or no is <see cref="IpActionDeletedAnswer.CannotTell"/>.</para>
/// <para><b>The last payable day.</b> <see cref="LastPayableDateAsync"/> asks <see cref="EngineLapseDate"/> as a background run and maps its answer one to one: the day with
/// what it was worked out with, or the engine's code. A fault and the caller's cancellation are thrown as they come; nothing is caught or logged here.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <see cref="IpActionEntry"/> (the engine's entry point, concrete, no
/// interface, nothing derives from it: the guard pins that) and <see cref="NoEngineGateway"/> (the same seam with no engine). (2) Extension: the
/// entry point cannot implement IP's interface (it would then be callable through it, which the guard forbids) and IP's seam cannot name the
/// engine's types; this one adapter is the pinned bridge. (3) Cost of doing nothing: a right's creating Action is written and never evaluated, so
/// no filing or national phase entry deadlines are docketed.</para>
/// </remarks>
internal sealed class RulesEngineIpGateway : IIpRulesEngineGateway
{
    /// <summary>The code of <see cref="IpRaiseOutcomeKind.Enqueued"/>.</summary>
    internal const string EnqueuedCode = "ip_engine.enqueued";

    /// <summary>The code of <see cref="IpRaiseOutcomeKind.AlreadyEnqueued"/>.</summary>
    internal const string AlreadyEnqueuedCode = "ip_engine.already_enqueued";

    /// <summary>The code of a refusal that carries none (the engine always names one; this is the fail-safe).</summary>
    internal const string RefusedCode = "ip_engine.refused";

    /// <summary>The most different ids one <see cref="ReadDeletedByPersonAsync"/> takes: the engine reads the marks one after another. IP's largest question has 42.</summary>
    internal const int MostActionsPerRead = 50;

    private readonly IpActionEntry _entry;
    private readonly IGenericEntityService _dataverse;
    private readonly ILogger<RulesEngineIpGateway> _logger;
    private readonly EngineLapseDate _lapseDate;

    public RulesEngineIpGateway(IpActionEntry entry, IGenericEntityService dataverse, ILogger<RulesEngineIpGateway> logger, EngineLapseDate lapseDate)
    {
        _entry = entry ?? throw new ArgumentNullException(nameof(entry));
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _lapseDate = lapseDate ?? throw new ArgumentNullException(nameof(lapseDate));
    }

    /// <inheritdoc />
    public async Task<IpRaiseOutcome> RaiseCreatingActionAsync(
        Guid actionEventId, Guid rightId, Guid? familyId, IpCreatingTrigger trigger, Guid actingUserId, CancellationToken ct)
    {
        var result = await _entry.RaiseAsync(actionEventId, rightId, familyId, MapTrigger(trigger), actingUserId, ct).ConfigureAwait(false);
        return MapResult(result);
    }

    /// <summary>The answer to a reinstatement until the engine takes one: nothing is raised.</summary>
    internal const string ReinstatementNotTakenCode = "ip_engine.reinstatement_not_taken";

    /// <inheritdoc />
    public Task<IpRaiseOutcome> RaiseReinstatementAsync(Guid recordId, Guid rightId, Guid actingUserId, CancellationToken ct) =>
        Task.FromResult(new IpRaiseOutcome(IpRaiseOutcomeKind.NoEngine, ReinstatementNotTakenCode));

    /// <summary>The answer to a reopen until the engine takes one: nothing is raised.</summary>
    internal const string ReopenNotTakenCode = "ip_engine.reopen_not_taken";

    /// <inheritdoc />
    public Task<IpRaiseOutcome> RaiseReopenedAsync(Guid rightId, long movedFromVersion, Guid actingUserId, CancellationToken ct) =>
        Task.FromResult(new IpRaiseOutcome(IpRaiseOutcomeKind.NoEngine, ReopenNotTakenCode));

    /// <summary>The answer to a period closed as Paid by another channel until the engine takes one: nothing is raised.</summary>
    internal const string PeriodCompletedNotTakenCode = "ip_engine.period_completed_not_taken";

    /// <summary>The answer to a period closed as Not payable until the engine takes one: nothing is raised.</summary>
    internal const string PeriodNotPayableNotTakenCode = "ip_engine.period_not_payable_not_taken";

    /// <summary>The answer to a statement of a mistake, and to its true outcome, until the engine takes one: nothing is raised.</summary>
    internal const string ClosedByMistakeNotTakenCode = "ip_engine.closed_by_mistake_not_taken";

    // TakesClosedByMistake must not become true before it is decided whether the true outcome "abandoned" settles the renewal check's finding abandoned_without_record.
    /// <inheritdoc />
    public IpRulesEngineCapabilities Capabilities => new(TakesClosedByMistake: false, TakesNotPayable: false);

    /// <inheritdoc />
    public Task<IpRaiseOutcome> RaisePeriodCompletedAsync(IpPeriodClosedRaise raise, Guid actingUserId, CancellationToken ct) =>
        Task.FromResult(new IpRaiseOutcome(IpRaiseOutcomeKind.NoEngine, PeriodCompletedNotTakenCode));

    /// <inheritdoc />
    public Task<IpRaiseOutcome> RaisePeriodNotPayableAsync(IpPeriodClosedRaise raise, Guid actingUserId, CancellationToken ct) =>
        Task.FromResult(new IpRaiseOutcome(IpRaiseOutcomeKind.NoEngine, PeriodNotPayableNotTakenCode));

    /// <inheritdoc />
    public Task<IpRaiseOutcome> RaiseClosedByMistakeAsync(IpClosedByMistakeRaise raise, Guid actingUserId, CancellationToken ct) =>
        Task.FromResult(new IpRaiseOutcome(IpRaiseOutcomeKind.NoEngine, ClosedByMistakeNotTakenCode));

    /// <inheritdoc />
    public Task<IpFactsChangedOutcome> FactsChangedAsync(Guid rightId, Guid changeId, DateTimeOffset passStartedOn, Guid? actingUserId, CancellationToken ct) =>
        Task.FromResult(IpFactsChangedOutcome.Unavailable);

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<Guid, IpActionDeletedAnswer>> ReadDeletedByPersonAsync(IReadOnlyCollection<Guid> actionIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actionIds);
        var asked = actionIds.Distinct().ToList();
        if (asked.Count > MostActionsPerRead)
        {
            _logger.LogWarning("[IP-ENGINE] deleted Actions not read | Asked: {Asked} | Most: {Most}", asked.Count, MostActionsPerRead);
            return asked.ToDictionary(id => id, _ => IpActionDeletedAnswer.CannotTell);
        }

        var marks = await RunRecorder.ReadDeletedActionsAsync(_dataverse, asked, ct).ConfigureAwait(false);
        var answers = marks.ToDictionary(m => m.Key, m => MapDeleted(m.Value.State));
        var untold = marks.Where(m => answers[m.Key] == IpActionDeletedAnswer.CannotTell).Select(m => $"{m.Key:D} {m.Value.Reason ?? m.Value.State.ToString()}").ToList();
        if (untold.Count > 0)
            _logger.LogWarning("[IP-ENGINE] cannot tell whether Actions were deleted | Asked: {Asked} | ActionIds and codes: {Untold}", asked.Count, string.Join(", ", untold));
        return answers;
    }

    /// <inheritdoc />
    public async Task<IpLapseDateAnswer> LastPayableDateAsync(Guid rightId, Guid renewalId, int period, CancellationToken ct) =>
        MapLapseDate(await _lapseDate.LastPayableDateAsync(rightId, renewalId, period, FactCaller.ForBackgroundRun(), ct).ConfigureAwait(false));

    /// <summary>The engine's answer about a last payable day as IP's, one to one: the same six values, or the same code.</summary>
    internal static IpLapseDateAnswer MapLapseDate(EngineLapseDateAnswer answer) => answer switch
    {
        EngineLapseDateAnswer.Known k => new IpLapseDateAnswer.Known(k.Date, k.RollStated, k.ReleaseId, k.RuleKey, k.RuleVersion, k.ContentHash),
        EngineLapseDateAnswer.NotKnown n => new IpLapseDateAnswer.NotKnown(n.Code),
        _ => throw new InvalidOperationException("The engine's answer about a last payable day is one this build does not know."),
    };

    /// <summary>The engine's answer about a mark as IP's. A state this build does not know is <see cref="IpActionDeletedAnswer.CannotTell"/>.</summary>
    internal static IpActionDeletedAnswer MapDeleted(ActionDeletedState state) => state switch
    {
        ActionDeletedState.Found => IpActionDeletedAnswer.DeletedByPerson,
        ActionDeletedState.NotFound => IpActionDeletedAnswer.NotDeleted,
        _ => IpActionDeletedAnswer.CannotTell,
    };

    /// <summary>IP's trigger as the engine's (same two members; an undefined value throws, and the raiser logs a fault code).</summary>
    internal static IpActionTrigger MapTrigger(IpCreatingTrigger trigger) => trigger switch
    {
        IpCreatingTrigger.Created => IpActionTrigger.Created,
        IpCreatingTrigger.Confirmed => IpActionTrigger.Confirmed,
        _ => throw new ArgumentOutOfRangeException(nameof(trigger), "Not an IP creating trigger."),
    };

    /// <summary>The engine's answer as IP's outcome. Codes only (ADR-015).</summary>
    internal static IpRaiseOutcome MapResult(IpActionEntryResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.State switch
        {
            IpActionEntryState.Enqueued => new IpRaiseOutcome(IpRaiseOutcomeKind.Enqueued, EnqueuedCode),
            IpActionEntryState.AlreadyEnqueued => new IpRaiseOutcome(IpRaiseOutcomeKind.AlreadyEnqueued, AlreadyEnqueuedCode),
            IpActionEntryState.Refused => new IpRaiseOutcome(IpRaiseOutcomeKind.Refused, NonEmpty(result.Code, RefusedCode)),
            IpActionEntryState.Unavailable => new IpRaiseOutcome(IpRaiseOutcomeKind.Unavailable, NonEmpty(result.Code, IpActionEntryCodes.Unavailable)),
            _ => new IpRaiseOutcome(IpRaiseOutcomeKind.Refused, RefusedCode),
        };
    }

    private static string NonEmpty(string? code, string fallback) => string.IsNullOrWhiteSpace(code) ? fallback : code;
}
