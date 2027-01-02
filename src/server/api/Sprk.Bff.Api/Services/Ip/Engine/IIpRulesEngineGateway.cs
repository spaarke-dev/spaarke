namespace Sprk.Bff.Api.Services.Ip.Engine;

/// <summary>Why a right's creating Action is raised (contract notes/ip-fact-contract-v1.md §2.1).</summary>
internal enum IpCreatingTrigger
{
    /// <summary>The right was created OUTSIDE Planned with the base date its filing type's code names (<c>sprk_filingdate</c> or <c>sprk_nationalphaseentrydate</c>) set.
    /// A right created in Planned raises nothing at create: it waits for <see cref="Confirmed"/>.</summary>
    Created,

    /// <summary>The right moved out of Planned into an active stage (a Planned right, e.g. a wizard member, confirmed).</summary>
    Confirmed,
}

/// <summary>What the gateway did with one raise. Ids and codes only (ADR-015).</summary>
internal enum IpRaiseOutcomeKind
{
    /// <summary>No rules engine is configured (<see cref="NoEngineGateway"/>): nothing was raised, and that is not a failure (FR-23).</summary>
    NoEngine,

    /// <summary>The engine accepted the Action for evaluation.</summary>
    Enqueued,

    /// <summary>The engine had already accepted this Action (its own idempotency).</summary>
    AlreadyEnqueued,

    /// <summary>The engine refused the Action for good; <see cref="IpRaiseOutcome.Code"/> names why (server logs only).</summary>
    Refused,

    /// <summary>
    /// The engine could not answer now (a retryable read or submit fault): nothing was enqueued, and a retry may succeed. It is logged by the
    /// raiser like a refusal and never changes the right write's result (owner decision B). Added with <c>RulesEngineIpGateway</c>.
    /// </summary>
    Unavailable,
}

/// <summary>The gateway's answer to one raise: a kind and a stable code (never content).</summary>
internal sealed record IpRaiseOutcome(IpRaiseOutcomeKind Kind, string Code)
{
    /// <summary>The engine made a Task for this raise and assigned it to nobody. Only of a raise that was taken.</summary>
    internal bool IsUnassigned { get; init; }

    /// <summary>The code of <see cref="IpRaiseOutcomeKind.NoEngine"/>.</summary>
    internal const string NoEngineCode = "ip_engine.none";

    /// <summary>The answer of the no-engine default.</summary>
    internal static IpRaiseOutcome NoEngine { get; } = new(IpRaiseOutcomeKind.NoEngine, NoEngineCode);
}

/// <summary>What the engine did with a changed fact of a right.</summary>
internal enum IpFactsChangedOutcomeKind
{
    /// <summary>The engine did not take the change, or could not answer. The default: an answer that nobody made is never an acceptance.</summary>
    Unavailable = 0,

    /// <summary>The engine took the change over.</summary>
    Accepted,

    /// <summary>The engine refused the change for good; <see cref="IpFactsChangedOutcome.Code"/> says why.</summary>
    Refused,
}

/// <summary>The engine's answer to <see cref="IIpRulesEngineGateway.FactsChangedAsync"/>: a kind, and a stable code for a refusal (never content).</summary>
internal readonly record struct IpFactsChangedOutcome
{
    private IpFactsChangedOutcome(IpFactsChangedOutcomeKind kind, string? code) => (Kind, Code) = (kind, code);

    public IpFactsChangedOutcomeKind Kind { get; }

    public string? Code { get; }

    internal static IpFactsChangedOutcome Unavailable => default;

    internal static IpFactsChangedOutcome Accepted { get; } = new(IpFactsChangedOutcomeKind.Accepted, null);

    internal static IpFactsChangedOutcome Refused(string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return new(IpFactsChangedOutcomeKind.Refused, code);
    }
}

/// <summary>
/// The engine's answer about the last day a renewal period could be paid: <see cref="Known"/> or <see cref="NotKnown"/>, and no other. Only a
/// <see cref="Known"/> holds a date; every <see cref="NotKnown"/>, whatever its code, is no date. A class: nothing prints its values.
/// </summary>
internal abstract class IpLapseDateAnswer
{
    private IpLapseDateAnswer()
    {
    }

    /// <summary>The day, and the rule and release it was worked out with. Throws without a date, a release, a rule key, a version of at least 1 or a content hash.</summary>
    /// <param name="date">The last day the period could be paid.</param>
    /// <param name="rollStated">Whether the rule itself says what a closed day does to the date.</param>
    /// <param name="releaseId">The release in force the date was worked out under.</param>
    /// <param name="ruleKey">The rule that plans the period.</param>
    /// <param name="ruleVersion">That rule's version.</param>
    /// <param name="contentHash">That version's content hash.</param>
    internal sealed class Known(DateOnly date, bool rollStated, string releaseId, string ruleKey, int ruleVersion, string contentHash) : IpLapseDateAnswer
    {
        internal DateOnly Date { get; } = date != default ? date : throw new ArgumentException("A last payable day is required.", nameof(date));

        internal bool RollStated { get; } = rollStated;

        internal string ReleaseId { get; } = Required(releaseId, nameof(releaseId));

        internal string RuleKey { get; } = Required(ruleKey, nameof(ruleKey));

        internal int RuleVersion { get; } = ruleVersion >= 1 ? ruleVersion : throw new ArgumentOutOfRangeException(nameof(ruleVersion), "A rule version is at least 1.");

        internal string ContentHash { get; } = Required(contentHash, nameof(contentHash));

        private static string Required(string value, string name) =>
            string.IsNullOrWhiteSpace(value) ? throw new ArgumentException("A value is required.", name) : value;
    }

    /// <summary>There is no date to give. The code says why, as the engine gave it; a code that the caller does not know is no date either.</summary>
    internal sealed class NotKnown : IpLapseDateAnswer
    {
        /// <summary>The code while no engine answers: IP's own, none of the engine's.</summary>
        internal const string NoEngineCode = "ip_renewal.lapse_date_no_engine";

        internal NotKnown(string code)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(code);
            Code = code;
        }

        internal string Code { get; }
    }

    /// <summary>The answer while no engine gives one.</summary>
    internal static IpLapseDateAnswer NoEngine { get; } = new NotKnown(NotKnown.NoEngineCode);
}

/// <summary>Whether a person deleted one Action. <see cref="CannotTell"/> is the default on purpose: an answer nobody gave is never "not deleted".</summary>
internal enum IpActionDeletedAnswer
{
    /// <summary>It could not be read. The caller does nothing on it, and may ask again.</summary>
    CannotTell = 0,

    /// <summary>There is no mark of a deletion. It does not say that the Action exists, and a deletion made directly in Dataverse reads so too.</summary>
    NotDeleted = 1,

    /// <summary>A person deleted the Action, and the mark that was written with the deletion is there.</summary>
    DeletedByPerson = 2,
}

/// <summary>
/// spaarke-ip-module-r1 task 062 (FR-23; owner decision B, 2026-12-16): THE seam through which the BFF hands a right's creating Action to the
/// rules engine, in the request, after the right's write committed, the acting user's AppendTo check on the right passed and the Action was
/// written (<see cref="IpCreatingActionRaiser"/>, its one caller). In-process; no public endpoint (OQ-2).
/// </summary>
/// <remarks>
/// <para><b>Implementations.</b> <see cref="NoEngineGateway"/> is the default when no rules engine is wired: it raises nothing.
/// <see cref="RulesEngineIpGateway"/> is the engine-backed one (task 062, owner decision 2026-12-17): it is the ONE pinned caller of
/// <c>Sprk.Bff.Api.Services.Rules.Evaluation.Ip.IpActionEntry.RaiseAsync</c> (<c>IpActionEntryCallerGuardTests</c>). <c>IpModule</c> picks one
/// per request scope: the engine's when its entry point is registered, else the default.</para>
/// <para><b>Contract.</b> <paramref name="actionEventId"/> names an Action the BFF wrote app-only (<c>createdonbehalfby</c> null) through
/// <see cref="IpCreatingActionWriter"/>; the engine re-reads it and refuses one that is not that shape. <paramref name="actingUserId"/> is the
/// user who acted on the right, for the engine's record only (uac-r2 ruling 1b): never impersonated. A throw or a refusal never changes the
/// right write's result; the caller logs it with ids and a code.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <c>IIpEngineTasksPreview</c> (task 036, the wizard's read-only tasks
/// preview) is the only IP-to-engine seam; it previews and raises nothing. (2) Extension: adding a raise to a preview contract would mix a
/// write into a read seam; this interface is the point the engine implements. (3) Cost of doing nothing: the BFF has no way to hand a
/// creating Action to the engine, and FR-23's "records work with no engine" cannot be tested.</para>
/// </remarks>
internal interface IIpRulesEngineGateway
{
    /// <summary>Hands the written creating Action <paramref name="actionEventId"/> of right <paramref name="rightId"/> to the engine.</summary>
    Task<IpRaiseOutcome> RaiseCreatingActionAsync(
        Guid actionEventId, Guid rightId, Guid? familyId, IpCreatingTrigger trigger, Guid actingUserId, CancellationToken ct);

    /// <summary>
    /// Task 064 slice R1a: says that right <paramref name="rightId"/> was reinstated, recorded in Decision Record <paramref name="recordId"/>. The one
    /// caller is <see cref="IpReinstatementRaise"/>, after the commit. An implementation takes nothing from the id alone: it checks the record with
    /// <c>IpReinstatementRecord.ReadAsync</c>. Neither implementation acts on it yet.
    /// </summary>
    Task<IpRaiseOutcome> RaiseReinstatementAsync(Guid recordId, Guid rightId, Guid actingUserId, CancellationToken ct);

    /// <summary>
    /// Rules-engine task 405d: says that a routine stage change moved right <paramref name="rightId"/> from Closed to an active stage.
    /// <paramref name="movedFromVersion"/> is the version of the right the move's write was conditional on, so each reopen has its own. The one caller is
    /// <see cref="IpReopenRaise"/>, after the write. An implementation reads the right itself: the reopen may have been followed by another change, and
    /// after a write whose outcome is not known it may not have been saved. Neither implementation acts on it yet.
    /// </summary>
    Task<IpRaiseOutcome> RaiseReopenedAsync(Guid rightId, long movedFromVersion, Guid actingUserId, CancellationToken ct);

    /// <summary>
    /// Close a renewal period by hand, slice S4: what the engine takes of the three raises below, and of a reinstatement. A constant of each implementation. A true value is set in the
    /// change that makes the implementation take that raise (<c>IpEngineCapabilityGuardTests</c>); <c>IpRenewalCloseAvailability</c> reads it before a person
    /// may close a period, and the reinstatement routes before a right may be reinstated.
    /// </summary>
    IpRulesEngineCapabilities Capabilities { get; }

    /// <summary>Says that a person closed a period as Paid by another channel. The one caller is <see cref="IpPeriodCloseRaise"/>, after the write. An
    /// implementation takes the raise as a claim and reads the row itself.</summary>
    Task<IpRaiseOutcome> RaisePeriodCompletedAsync(IpPeriodClosedRaise raise, Guid actingUserId, CancellationToken ct);

    /// <summary>As <see cref="RaisePeriodCompletedAsync"/>, for a period closed as Not payable.</summary>
    Task<IpRaiseOutcome> RaisePeriodNotPayableAsync(IpPeriodClosedRaise raise, Guid actingUserId, CancellationToken ct);

    /// <summary>Says that a person stated that a period was closed by mistake, or recorded its true outcome (<see cref="IpClosedByMistakeRaise.Kind"/>). The
    /// one caller is <see cref="IpPeriodCloseRaise"/>, after the write.</summary>
    Task<IpRaiseOutcome> RaiseClosedByMistakeAsync(IpClosedByMistakeRaise raise, Guid actingUserId, CancellationToken ct);

    /// <summary>
    /// Says that a fact of right <paramref name="rightId"/> changed (<see cref="IpFactsChangeKind"/>): its filing date, its national-phase entry date, its parent,
    /// its filing type, its family, or the base date of its creating Action while both dates stay; or that the right descends from one whose filing date, parent or
    /// filing type changed.
    /// <paramref name="changeId"/> is the change request (<see cref="IpProcessingJobStore"/>), the same for every right of one change and on every repeat.
    /// <paramref name="passStartedOn"/> is when the pass started that tells of the right: UTC, a whole second, the same value on every repeat in that pass.
    /// <paramref name="actingUserId"/> is the person who made the change, for information only: an implementation reads the right and judges it as the application, and
    /// records nothing of what follows as that person's decision. Neither implementation takes a change yet. The one caller is <see cref="IpFactsChangedJob"/>, while
    /// the setting of the filing date's copy or that of the engine's renewals is on.
    /// </summary>
    /// <remarks>
    /// The same right, change and pass start is the same request. A later pass has another start, and an implementation reads the right's facts again for it.
    /// <see cref="IpFactsChangedOutcome.Accepted"/> means that the request is stored durably, and that a read of the facts that starts after it will follow.
    /// </remarks>
    Task<IpFactsChangedOutcome> FactsChangedAsync(Guid rightId, Guid changeId, DateTimeOffset passStartedOn, Guid? actingUserId, CancellationToken ct);

    /// <summary>
    /// Rules-engine task 405an: whether a person deleted these Actions, by the mark the engine writes with such a deletion. A read: it raises and writes nothing.
    /// </summary>
    /// <remarks>
    /// <para>Every id asked is in the answer, a repeated one once. An empty id is <see cref="IpActionDeletedAnswer.CannotTell"/>, and so is every id that could not be read. Never throws
    /// except for the caller's cancellation. It checks no access: the caller has done that before it tells anyone the answer.</para>
    /// <para><b>A deletion made directly in Dataverse leaves no mark and reads as <see cref="IpActionDeletedAnswer.NotDeleted"/>.</b></para>
    /// <para>One call takes at most <see cref="RulesEngineIpGateway.MostActionsPerRead"/> different ids; of a larger one nothing is read, and each id is
    /// <see cref="IpActionDeletedAnswer.CannotTell"/>.</para>
    /// </remarks>
    Task<IReadOnlyDictionary<Guid, IpActionDeletedAnswer>> ReadDeletedByPersonAsync(IReadOnlyCollection<Guid> actionIds, CancellationToken ct);

    /// <summary>
    /// The last day period <paramref name="period"/> of right <paramref name="rightId"/> could be paid, for its row <paramref name="renewalId"/>. A read: it raises and
    /// writes nothing. An implementation reads as the application and checks no access. A fault throws: it is never an answer. <see cref="RulesEngineIpGateway"/> asks
    /// the engine; <see cref="NoEngineGateway"/> has no date to give. Nothing in the product asks (<c>IpLapseGuardTests</c>).
    /// </summary>
    Task<IpLapseDateAnswer> LastPayableDateAsync(Guid rightId, Guid renewalId, int period, CancellationToken ct);
}
