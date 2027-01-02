using System.Globalization;
using Microsoft.Extensions.Options;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Spaarke.Rules.Timeline;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Store;
using FactSnapshot = Spaarke.Rules.Evaluation.FactSnapshot;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// Everything a renewal period's fingerprint is made from, read once: the Action, the release content, the right's facts and its trusted renewal rows.
/// </summary>
/// <param name="ActionTypeCode">The Action's type code.</param>
/// <param name="ActionBaseDate">The Action's base date.</param>
/// <param name="ActionRightId">The right the Action is about.</param>
/// <param name="ReleaseContentHash">The content hash of the release.</param>
/// <param name="Facts">The right's facts.</param>
/// <param name="Rows">The right's trusted renewal rows, each at the period its own id encodes.</param>
internal sealed record RenewalInputsRead(
    string ActionTypeCode, LocalDate ActionBaseDate, Guid ActionRightId, string ReleaseContentHash, FactSnapshot Facts,
    IReadOnlyList<(int Period, IpRenewalDecisionRow Row)> Rows)
{
    /// <summary>The period's own row, or null when there is none.</summary>
    internal IpRenewalDecisionRow? RowAt(int period) => Rows.Where(r => r.Period == period).Select(r => r.Row).FirstOrDefault();

    /// <summary>The skip limit of the right's reinstatements, as <see cref="Facts"/> state it; null when they state none.</summary>
    internal int? SkippedThroughPeriod => SkippedThroughPeriodIn(Facts);

    /// <summary>What <see cref="Facts"/> say could not be used.</summary>
    internal IReadOnlyList<string> UnavailableFacts => UnavailableIn(Facts);

    /// <summary><see cref="SkippedThroughPeriod"/> of <paramref name="facts"/>.</summary>
    internal static int? SkippedThroughPeriodIn(FactSnapshot facts) =>
        facts.TryGet("asset.renewal.reinstatement.skippedThroughPeriod", out var skipped) ? (int?)skipped.Integer : null;

    /// <summary><see cref="UnavailableFacts"/> of <paramref name="facts"/>.</summary>
    internal static IReadOnlyList<string> UnavailableIn(FactSnapshot facts) => facts.TryGet("asset.unavailableFacts", out var named) ? named.Codes ?? [] : [];

    /// <summary>The right's latest reinstatement is not trusted, so nobody can say which of its periods are behind it.</summary>
    internal bool ReinstatementNotTrusted => UnavailableFacts.Contains("renewal.reinstatement", StringComparer.Ordinal);
}

/// <summary>What became of the inputs a plan was made from.</summary>
internal enum RenewalInputsAnswer
{
    /// <summary>They are the same now. Whether the plan would be the same too, <see cref="RenewalPlannerAnswer"/> says.</summary>
    Equal,

    /// <summary>The Action, the release or a fact is another one now, or the plan recorded no inputs. Said whatever the planner's number is.</summary>
    Changed,

    /// <summary>Their fingerprints were made from another text than this version's: nobody can say whether they are equal. Another read would not say more.</summary>
    NotComparable,

    /// <summary>They cannot be computed now: the write is retried, never taken for equal.</summary>
    NotComputable,

    /// <summary>A rule of the period's slot reads a fact the fingerprint does not count, so nobody could tell when it changes. Another read would say the same.</summary>
    FactNotCounted,

    /// <summary>Another period of the right has an outcome this build does not know, so its history cannot be compared. Another read would say the same.</summary>
    NeighbourUnknown,

    /// <summary>
    /// An earlier period of the right is cancelled and nothing at or after it is settled (<c>RenewalInputsReader.CancelledBefore</c>): a cancelled period
    /// has no agreed meaning for the next one. Nothing is written, in both positions of the renewal switch. Another read would say the same.
    /// </summary>
    CancelledBefore,

    /// <summary>
    /// The plan is of a planner before <see cref="RenewalInputsFingerprint.InstructionSourcePlanner"/>, which did not ask where an instruction comes from (task 405ap): no
    /// renewal is raised from it. Another read would say the same.
    /// </summary>
    PlannerTooOld,
}

/// <summary>Which planner made a plan, next to this version's own.</summary>
internal enum RenewalPlannerAnswer
{
    /// <summary>This version's planner, or nothing says otherwise: the plan recorded no inputs.</summary>
    Same,

    /// <summary>An earlier planner.</summary>
    Earlier,

    /// <summary>A later planner: this version was put back.</summary>
    Later,
}

/// <summary>The two answers of <see cref="RenewalInputsReader.Compare"/>. The plan would be the same now only when it is Equal and Same.</summary>
/// <param name="Inputs">About the inputs.</param>
/// <param name="Planner">About the planner.</param>
internal readonly record struct RenewalPlanComparison(RenewalInputsAnswer Inputs, RenewalPlannerAnswer Planner);

/// <summary>What the executor learns before a renewal write (<see cref="RenewalInputsReader.AskAsync"/>): two answers, what a person needs to act on them, and no fact's value.</summary>
/// <param name="Row">What the period's own row says.</param>
/// <param name="Inputs">What became of the plan's inputs.</param>
/// <param name="NotCounted">The rule and the fact's name, for <see cref="RenewalInputsAnswer.FactNotCounted"/>.</param>
/// <param name="UnknownRows">The ids of the rows, for <see cref="RenewalInputsAnswer.NeighbourUnknown"/> and <see cref="RenewalInputsAnswer.CancelledBefore"/>; never what they hold.</param>
/// <param name="ActionCode">Task 405ag: why the plan is not written for the run's right now (<see cref="RunActionNow.Code"/>). For the write of a plan only.</param>
internal readonly record struct RenewalInputsNow(
    IpRenewalPeriodRowState Row, RenewalInputsAnswer Inputs, RenewalFactNotCounted? NotCounted = null, IReadOnlyList<Guid>? UnknownRows = null, string? ActionCode = null);

/// <summary>A run's own Action as it is now, and what it says of the run's right (<see cref="RenewalInputsReader.ReadRunActionAsync"/>, task 405ag).</summary>
/// <param name="Action">The Action; null when it is gone.</param>
/// <param name="RightId">Its own right; null when it has none to trust.</param>
/// <param name="Code">
/// Why nothing is written for the run's right: <see cref="EvaluateActionJobHandler.RightMismatchCode"/>, <see cref="EvaluateActionJobHandler.RightAbsentCode"/>, or the
/// code of an Action that is not verified. Null: it is about the run's right, or it is gone, which is the write's own to answer.
/// </param>
internal readonly record struct RunActionNow(EvaluateActionJobHandler.ActionRow? Action, Guid? RightId, string? Code);

/// <summary>What <see cref="RenewalInputsReader.PlanOwnPeriodAsync"/> could ask the planner. A read that faults has no value here: it is thrown.</summary>
internal enum RenewalPeriodPlanState
{
    /// <summary>The planner was asked: <see cref="RenewalPeriodPlan.Slots"/> holds its answers.</summary>
    Asked,

    /// <summary>There is no row of this application's own at that id, right and period, or its outcome is one this build does not know.</summary>
    RowNotUsable,

    /// <summary>The right's reinstatements leave the period behind: nothing is planned for it any more.</summary>
    LeftBehind,

    /// <summary>The right's facts are not there in full (for a European divisional its filing date too, and for year 3 of a European entry from a PCT application whether priority is
    /// claimed), are not the IP module's, or do not state the same history as its rows.</summary>
    FactsIncomplete,

    /// <summary>No release is in force.</summary>
    NoRelease,
}

/// <summary>What the rules in force now plan for one period a right already has (task 405ah). No fact and no value of the row.</summary>
/// <param name="State">Whether the planner was asked.</param>
/// <param name="ThroughPeriod">The last period the period's own row covers; set when asked.</param>
/// <param name="ReleaseId">The release the planner was asked under; set when asked.</param>
/// <param name="Slots">The planner's answer for each renewal slot of the right; empty when it was not asked.</param>
/// <param name="PassedFeesEnd">For a European divisional, <see cref="RenewalInputsReader.PassedFeesEnd"/> of its filing date; for a European entry from a PCT application that claims no
/// priority, <see cref="RenewalInputsReader.PctYearThreeEnd"/> of that application's filing date. Both from the read the slots were planned from; null for every other right.</param>
internal sealed record RenewalPeriodPlan(
    RenewalPeriodPlanState State, int ThroughPeriod, string? ReleaseId, IReadOnlyList<RenewalPeriodSlot> Slots, LocalDate? PassedFeesEnd = null)
{
    /// <summary>The answer when the planner was not asked.</summary>
    internal static RenewalPeriodPlan NotAsked(RenewalPeriodPlanState state) => new(state, 0, null, []);
}

/// <summary>The planner's answer for one renewal slot.</summary>
/// <param name="Expected">The period and its dates, or the one reason there is none.</param>
/// <param name="CalendarNamed">Whether the last step of the rule that planned it moves a date by a calendar the rule names; false when nothing is planned.</param>
internal sealed record RenewalPeriodSlot(ExpectedRenewalResult Expected, bool CalendarNamed);

/// <summary>
/// What a renewal plan is made from (spaarke-rules-engine-r1 task 405n): recorded with the plan (<see cref="RecordAsync"/>), and read again and compared
/// before each of its writes (<see cref="AskAsync"/>). Before each write of a plan, a renewal part or not, it also says whether the run's Action is still about the
/// run's right (<see cref="ReadRunActionAsync"/>, task 405ag). The value compared is 405k's <see cref="RenewalInputsFingerprint"/>.
/// </summary>
/// <remarks>
/// <para><b>On the evaluation side.</b> The facts are read and compared here, and the executor gets the answer only (<see cref="RenewalInputsNow"/>): nothing
/// under <c>Services/Rules/Execution</c> reads a fact (<c>ExecutionFactPartyIdGuardTests</c>).</para>
/// <para><b>Two questions, two answers.</b> Whether the inputs are the same, and whether the planner is. A run that has begun is finished on its own plan
/// (#4382), so a write asks only about the inputs, and the run says when another planner made the plan (<c>RunDiagnostics</c>). A run that has not begun
/// is planned again, whatever both answers are. Equal inputs under another planner are never "the same plan".</para>
/// <para><b>Reads.</b> As the application, like the evaluation: the Action as the job trusts it (<c>EvaluateActionJobHandler.ActionRightInRunAsync</c>), the
/// release in force, the facts through <see cref="IFactResolver"/> (as the background run the request names, never as a caller of its own), and the right's renewal rows, active and inactive
/// (<see cref="IpRenewalRowReader.ReadRightAsync"/>). The fact source and the rule store are resolved when a renewal part is met, so nothing else needs them.</para>
/// <para><b>The Action</b> is compared beside the fingerprint: the daily check computes the same fingerprint for a right with no Action.</para>
/// <para><b>The renewal switch</b> (<see cref="IpRenewalsOptions.Enabled"/>) is asked in one place, <see cref="Decides"/>. While it is off the comparison is
/// still made, and its answer is shown to a person, but it holds back no Task and asks for no retry. A family that cannot be read is no answer: it is tried
/// again in both positions (task 405ag, <see cref="IsFamilyUnread"/>).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the evaluate job reads the same things once, before it plans. (2) Extension:
/// that read is part of the job's own flow and is gone when the executor writes. (3) Cost of doing nothing: a plan taken up again has nothing to be
/// compared with.</para>
/// </remarks>
internal class RenewalInputsReader
{
    private const string LastRecordedFact = "asset.renewal.lastRecordedPeriod";
    private const string LastPaidFact = "asset.renewal.lastPaidPeriod";
    private const string OpenPeriodFact = "asset.renewal.openPeriodNumber";
    private const string LastNotPayableFact = "asset.renewal.lastNotPayablePeriod";
    private const string ParentPaidFact = "asset.parent.lastPaidPeriod";
    private const string FilingTypeFact = "asset.filingType.code";
    private const string FilingFact = "asset.dates.filing";
    private const string PctFilingFact = "asset.parent.dates.filing";
    private const string PriorityClaimFact = "asset.priorityClaim.code";
    private const string EuropeanDivisional = "EP-PAT-DIV";
    private const string EuropeanPctEntry = "EP-PAT-EPCT";
    private const string PriorityClaimed = "CLAIMED";
    private const string NoPriorityClaimed = "NONE";

    private static readonly DatePeriod PassedFeesPeriod = DatePeriod.Parse("P6M");
    private static readonly DatePeriod PctEntryPeriod = DatePeriod.Parse("P2Y7M");

    private readonly IGenericEntityService _entities;
    private readonly IServiceProvider _services;
    private readonly TimeProvider _time;
    private readonly IOptions<IpRenewalsOptions> _renewals;
    private readonly ILogger<RenewalInputsReader> _logger;

    public RenewalInputsReader(
        IGenericEntityService entities, IServiceProvider services, TimeProvider time, IOptions<IpRenewalsOptions> renewals, ILogger<RenewalInputsReader> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _renewals = renewals ?? throw new ArgumentNullException(nameof(renewals));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Whether the comparison of the inputs decides about a renewal write: always while the renewal switch is on. While it is off it decides nothing for a
    /// background run, whose Tasks are then created as planned and shown for review (uac-r2 2026-12-23). A plan made from facts read as a user
    /// (<paramref name="caller"/> is no background run) is never written, whichever way the switch stands.
    /// </summary>
    internal bool Decides(FactCaller? caller) => _renewals.Value.Enabled || caller is not { Kind: FactCallerKind.BackgroundSystem };

    /// <summary>
    /// THE one place that says whether the comparison decides about a date a recalculation writes: its apply, its rollback and the rollback's preview
    /// (task 405n, slice 2b; uac-r2 2026-12-24). As <see cref="Decides"/>: while the renewal switch is off the comparison refuses and delays nothing, also when
    /// the inputs or the facts cannot be read, and its answer is shown beside the result. The lease, the row versions and the limits of a rollback do not ask here:
    /// they hold in both positions.
    /// </summary>
    internal bool DecidesRecalculation(FactCaller? caller) => Decides(caller);

    /// <summary>
    /// THE one place that says whether the comparison decides about a held item a person confirms or accepts (task 405n, slice 2c; uac-r2 2026-12-24). As
    /// <see cref="Decides"/>: while the renewal switch is off the comparison refuses and delays nothing, also when it cannot be made, and its answer is a note
    /// beside the result. The lease, the row versions and the one-Task look-up do not ask here: they hold in both positions.
    /// </summary>
    internal bool DecidesHeldItem(FactCaller? caller) => Decides(caller);

    /// <summary>
    /// Whether <paramref name="fault"/>, of a read made here, says that the right's family cannot be read now (task 405ag). The renewal guard then tries
    /// again in both positions of the switch, with <see cref="EvaluateActionJobHandler.FamilyUnreadableCode"/>; it asks here, because nothing under <c>Services/Rules/Execution</c> names a type of the facts.
    /// </summary>
    internal static bool IsFamilyUnread(Exception fault) => fault is IpFamilyUnreadException;

    /// <summary>Whether <paramref name="plan"/> has a renewal part. One that has none records nothing, reads nothing and takes no lease.</summary>
    internal static bool HasRenewalPart(OutcomePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.Intents.Any(i => RenewalTaskMember.PeriodOf(i) is not null);
    }

    /// <summary>
    /// The inputs <paramref name="plan"/> was made from, for the run to store before it executes the plan. Null when they cannot be computed or read
    /// now, or when the rows are not the ones <paramref name="facts"/> counted (a row changed since the facts were read): the caller retries.
    /// </summary>
    /// <param name="plan">The plan, with at least one renewal part.</param>
    /// <param name="content">The release it was evaluated under.</param>
    /// <param name="releaseContentHash">That release's content hash.</param>
    /// <param name="facts">The facts it was evaluated from.</param>
    /// <param name="actionTypeCode">The Action's type code.</param>
    /// <param name="actionBaseDate">The Action's base date.</param>
    /// <param name="rightId">The Action's right.</param>
    /// <param name="ct">The caller's cancellation.</param>
    public virtual async Task<RenewalInputs?> RecordAsync(
        OutcomePlan plan, ReleaseBundleContent content, string releaseContentHash, Facts.FactSnapshot facts, string actionTypeCode,
        LocalDate actionBaseDate, Guid rightId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(facts);
        try
        {
            var rows = await IpRenewalRowReader.ReadRightAsync(_entities, rightId, ct).ConfigureAwait(false);
            if (facts.Source == FactSource.Ip && !Agrees(facts.Facts, rightId, rows))
            {
                _logger.LogWarning("[RULES-RENEWAL] right {RightId}: its renewal rows changed after the plan's facts were read; the plan's inputs are not recorded.", rightId);
                return null;
            }

            var read = new RenewalInputsRead(actionTypeCode, actionBaseDate, rightId, releaseContentHash, facts.Facts, rows);
            var recordedFact = content.Catalog.FindActionType(actionTypeCode) is { Kind: CatalogActionKind.Milestone, RecordsFact: { Length: > 0 } fact } ? fact : null;
            return Of(plan, recordedFact, read,
                rule => content.Rules.FirstOrDefault(r =>
                    string.Equals(r.Document.RuleKey, rule.RuleKey, StringComparison.Ordinal) && r.Document.Version == rule.Version)?.Document.Slot,
                (slot, rule) => RenewalInputsFingerprint.NotCounted(content.Rules, slot, rule.RuleKey));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-RENEWAL] right {RightId}: the inputs of its renewal plan could not be read ({ExceptionType}).", rightId, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// The inputs as they are now. Null when the Action is gone or no longer names a right that can be trusted: that is "different", not a fault. Any
    /// read that faults, and facts that cannot be read, are thrown. The facts are read as the background run the request
    /// names (<see cref="PlanExecutionRequest.Caller"/>); with none, or with a user, nothing is read. <paramref name="action"/>: the Action when the caller has just read it.
    /// </summary>
    public async Task<RenewalInputsRead?> ReadAsync(PlanExecutionRequest request, CancellationToken ct, RunActionNow? action = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Caller is { Kind: FactCallerKind.BackgroundSystem } caller
            ? await ReadAsAsync(request, caller, action, ct).ConfigureAwait(false)
            : throw new InvalidOperationException("The request names no background run to read the facts as.");
    }

    /// <summary>
    /// The run's own Action, read now, and what it says of the run's right (task 405ag): THE one question just before each write of a plan, for a renewal part and every
    /// other intent. As its own run takes it (task 405h): a completion Action whose source Action was deleted included. An Action that is gone has no answer; a read that
    /// faults is thrown.
    /// </summary>
    public virtual async Task<RunActionNow> ReadRunActionAsync(PlanExecutionRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await EvaluateActionJobHandler.ReadActionAsync(_entities, request.ActionEventId, ct).ConfigureAwait(false) is not { } action)
            return default;
        var (right, sourceDeleted) = await EvaluateActionJobHandler.ActionRightInRunAsync(_entities, action.Row, request.RightId, ct).ConfigureAwait(false);
        if (sourceDeleted?.Reason == Execution.SourceDeletedAction.Unreadable)
            throw new InvalidOperationException("Whether the Action's source Action exists cannot be read.");
        if (right.SealReason is { } sealReason)
            Execution.EngineRowSeal.LogRefused(_logger, request.ActionEventId, sealReason, "the Action before a write");
        return new RunActionNow(action, right.RightId, Execution.Core.SourceActionNow.Of(action.Row, right, request.RightId) switch
        {
            Execution.Core.SourceActionRight.RowsRight => null,
            Execution.Core.SourceActionRight.AnotherRight => EvaluateActionJobHandler.RightMismatchCode,
            Execution.Core.SourceActionRight.NoRight => EvaluateActionJobHandler.RightAbsentCode,
            _ => right.Code,
        });
    }

    /// <summary>The reads of <see cref="ReadAsync"/>, as the background run <paramref name="caller"/>.</summary>
    protected virtual async Task<RenewalInputsRead?> ReadAsAsync(PlanExecutionRequest request, FactCaller caller, RunActionNow? action, CancellationToken ct)
    {
        var run = action ?? await ReadRunActionAsync(request, ct).ConfigureAwait(false);
        if (run.Action is not { TypeCode: { } typeCode, BaseDate: { } baseDate } || run.RightId is not { } actionRight)
            return null;

        var applied = await _services.GetRequiredService<RuleStore>().ReadAppliedReleaseAsync(ct).ConfigureAwait(false);
        if (applied.State != AppliedReleaseState.Found || applied.Release?.ContentHash is not { } hash)
            throw new InvalidOperationException("The release in force cannot be read.");

        var rows = await IpRenewalRowReader.ReadRightAsync(_entities, request.RightId, ct).ConfigureAwait(false);
        // For the right alone (task 405ag): the request's family is what a run recorded, and decides nothing.
        var facts = await _services.GetRequiredService<IFactResolver>().ResolveAsync(new FactRequest
        {
            RightId = request.RightId,
            AsOf = Instant.FromDateTimeOffset(_time.GetUtcNow()),
            Caller = caller,
            ActionId = request.ActionEventId.ToString("D", CultureInfo.InvariantCulture),
        }, ct).ConfigureAwait(false);
        return facts.Snapshot is { } snapshot
            ? new RenewalInputsRead(typeCode, baseDate, actionRight, hash, snapshot.Facts, rows)
            : throw new InvalidOperationException("The right's facts cannot be read.");
    }

    /// <summary>
    /// What the rules in force now plan for a period the right already has (task 405ah): the row's own period, planned again by the planner of every other renewal
    /// plan (<see cref="ExpectedRenewal.For"/>), over the release in force, its calendars and the right's facts, all read for this call. The period's own row says which period it is and how
    /// far it goes, and nothing else: its outcome is left out of the history, and no date is read from it. The right's other rows count as the facts count them. Nothing is written, and
    /// the renewal switch is not asked.
    /// </summary>
    /// <param name="rightId">The right.</param>
    /// <param name="renewalId">The id of the period's own row.</param>
    /// <param name="period">The row's period, by its first term.</param>
    /// <param name="caller">The background run to read the facts as; a user is refused.</param>
    /// <param name="ct">The caller's cancellation.</param>
    /// <exception cref="InvalidOperationException">The caller is no background run, or a release is in force and cannot be read now. Any fault of a read is thrown too.</exception>
    internal async Task<RenewalPeriodPlan> PlanOwnPeriodAsync(Guid rightId, Guid renewalId, int period, FactCaller caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (caller.Kind != FactCallerKind.BackgroundSystem)
            throw new InvalidOperationException("The facts of a period are read as a background run.");

        var rows = await IpRenewalRowReader.ReadRightAsync(_entities, rightId, ct).ConfigureAwait(false);
        if (rows.Where(r => r.Period == period && r.Row.Id == renewalId).Select(r => r.Row).FirstOrDefault() is not { } own || IpRenewalRowReader.OutcomeOf(own) is null)
            return RenewalPeriodPlan.NotAsked(RenewalPeriodPlanState.RowNotUsable);

        var now = Instant.FromDateTimeOffset(_time.GetUtcNow());
        var resolved = await _services.GetRequiredService<IFactResolver>()
            .ResolveAsync(new FactRequest { RightId = rightId, AsOf = now, Caller = caller }, ct).ConfigureAwait(false);
        if (resolved.Snapshot is not { Source: FactSource.Ip, Facts: var facts }
            || RenewalInputsRead.UnavailableIn(facts).Contains("renewal", StringComparer.Ordinal)
            || rows.Any(r => IpRenewalRowReader.OutcomeOf(r.Row) is null)
            || !Agrees(facts, rightId, rows)
            || WithOnlyTheOthers(facts, rightId, rows, own, period) is not { } history)
        {
            return RenewalPeriodPlan.NotAsked(RenewalPeriodPlanState.FactsIncomplete);
        }

        // The day of year 3 of a European entry from a PCT application needs to know whether priority is claimed, whatever the rule in force tests.
        var pctEntry = Says(facts, FilingTypeFact, EuropeanPctEntry);
        if (pctEntry && period <= 3 && IpFactCodes.LastPeriodCovered(period, own.PeriodsCovered) >= 3
            && !Says(facts, PriorityClaimFact, PriorityClaimed) && !Says(facts, PriorityClaimFact, NoPriorityClaimed))
        {
            return RenewalPeriodPlan.NotAsked(RenewalPeriodPlanState.FactsIncomplete);
        }

        // A European divisional, and a European entry from a PCT application that claims no priority, can pay some fees later than the yearly series says.
        var divisional = Says(facts, FilingTypeFact, EuropeanDivisional);
        var withoutPriority = pctEntry && Says(facts, PriorityClaimFact, NoPriorityClaimed);
        var filed = (divisional || withoutPriority) && facts.TryGet(divisional ? FilingFact : PctFilingFact, out var filing) ? filing.Date : null;
        if ((divisional || withoutPriority) && filed is null)
            return RenewalPeriodPlan.NotAsked(RenewalPeriodPlanState.FactsIncomplete);

        if (IpRenewalHistory.IsSkipped(own, RenewalInputsRead.SkippedThroughPeriodIn(facts)))
            return RenewalPeriodPlan.NotAsked(RenewalPeriodPlanState.LeftBehind);

        if (await ReadReleaseInForceAsync(ct).ConfigureAwait(false) is not { } content)
            return RenewalPeriodPlan.NotAsked(RenewalPeriodPlanState.NoRelease);

        var slots = ExpectedRenewal.For(new ProjectionContext
        {
            Facts = history,
            Rules = content.Rules,
            Calendars = content.Calendars,
            Parameters = content.Parameters,
            Catalog = content.Catalog,
            Settings = new EvaluationSettings { EngineVersion = EvaluateActionJobHandler.EngineVersion, Release = content.ReleaseId },
            AsOf = now.InUtc().Date,
            CalendarKnownAt = now,
        });
        return new RenewalPeriodPlan(
            RenewalPeriodPlanState.Asked, IpFactCodes.LastPeriodCovered(period, own.PeriodsCovered), content.ReleaseId,
            [.. slots.Select(slot => new RenewalPeriodSlot(slot, slot.Rule is { } rule && NamesACalendar(content.Rules, rule)))],
            filed is not { } day ? null : divisional ? PassedFeesEnd(day) : PctYearThreeEnd(day));
    }

    private static bool Says(FactSnapshot facts, string fact, string code) => facts.TryGet(fact, out var value) && string.Equals(value.Text, code, StringComparison.Ordinal);

    /// <summary>
    /// The facts a check pass (<see cref="PlanExecutionRequest.CheckPeriod"/>) plans its period from (task 405ap). A period that stands abandoned under an instruction is history to an ordinary
    /// plan, which holds nothing for it. For such a period the pass's facts are <paramref name="facts"/> with that one row's outcome left out of the history, as
    /// <see cref="PlanOwnPeriodAsync"/> leaves it out, and nothing else: the walk through the instruction runs again and the plan holds what the period would get now. For every other period,
    /// a settled one, one a person decided, an open one, one without a row and one the right's reinstatements leave behind, they are <paramref name="facts"/> as given. In both cases facts of IP
    /// must be the ones the right's rows give now.
    /// </summary>
    /// <remarks>
    /// <para>The plan is evaluated from these facts and its inputs are recorded with the ones as given (<see cref="RecordAsync"/>): the fingerprint takes a standing abandonment of the period's
    /// own row for no outcome, so both give the same one. Nothing is written, and the renewal switch is not asked.</para>
    /// <para>Component justification (CLAUDE.md section 11). (1) Existing: <see cref="PlanOwnPeriodAsync"/>. (2) Extension: it answers the dates and rules a period should have, from a stand-in
    /// Action, and no plan that can be executed; what the two share is <see cref="WithOnlyTheOthers"/>. (3) Cost of doing nothing: a period that stands abandoned and has neither a Task nor its
    /// do-not-pay record would stay without both. Its caller is the start of a check pass (task 405o).</para>
    /// </remarks>
    /// <param name="facts">The right's facts, as the pass read them.</param>
    /// <param name="rightId">The right.</param>
    /// <param name="period">The pass's period, by its first term.</param>
    /// <param name="ct">The caller's cancellation.</param>
    /// <returns>The facts; null when it cannot be told from them what the period would get: they are not the ones the right's rows give now, or a row has an outcome this build does not know.
    /// Then nothing is planned for the period: the pass is tried again, and shows the period when it stays so.</returns>
    /// <exception cref="Exception">A read that faults is thrown.</exception>
    internal async Task<FactSnapshot?> CheckPassFactsAsync(Facts.FactSnapshot facts, Guid rightId, int period, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var rows = await IpRenewalRowReader.ReadRightAsync(_entities, rightId, ct).ConfigureAwait(false);
        var ofIp = facts.Source == FactSource.Ip;
        if (ofIp && (rows.Any(r => IpRenewalRowReader.OutcomeOf(r.Row) is null) || !Agrees(facts.Facts, rightId, rows)))
            return null;
        if (rows.FirstOrDefault(r => r.Period == period && IpRenewalRowReader.OutcomeOf(r.Row) is { } outcome && IsStandingAbandoned(outcome)).Row is not { } own
            || IpRenewalHistory.IsSkipped(own, RenewalInputsRead.SkippedThroughPeriodIn(facts.Facts)))
        {
            return facts.Facts;
        }

        return !ofIp || RenewalInputsRead.UnavailableIn(facts.Facts).Contains("renewal", StringComparer.Ordinal)
            ? null
            : WithOnlyTheOthers(facts.Facts, rightId, rows, own, period);
    }

    /// <summary>
    /// The inputs of a check pass (task 405o) before it is planned: <paramref name="facts"/> as the pass read them, with the right's renewal rows, read for this call. The rows are read here, so the
    /// job compares fingerprints and reads no renewal row itself. A read that faults is thrown.
    /// </summary>
    /// <param name="facts">The right's facts, as the pass read them.</param>
    /// <param name="releaseContentHash">The content hash of the release the pass runs under.</param>
    /// <param name="actionTypeCode">The Action's type code.</param>
    /// <param name="actionBaseDate">The Action's base date.</param>
    /// <param name="rightId">The Action's right.</param>
    /// <param name="ct">The caller's cancellation.</param>
    internal async Task<RenewalInputsRead> ReadWithFactsAsync(
        Facts.FactSnapshot facts, string releaseContentHash, string actionTypeCode, LocalDate actionBaseDate, Guid rightId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return new RenewalInputsRead(
            actionTypeCode, actionBaseDate, rightId, releaseContentHash, facts.Facts, await IpRenewalRowReader.ReadRightAsync(_entities, rightId, ct).ConfigureAwait(false));
    }

    /// <summary>
    /// What <paramref name="release"/> expects of every slot of the right now, and of its newest period that stands abandoned under an instruction
    /// (<see cref="RenewalRightPlan.OfAbandoned"/>), for a caller that has no Action (task 405l): the planner of every other renewal plan (<see cref="ExpectedRenewal.For"/>), the right's facts,
    /// read for this call, and the fingerprint every other plan's inputs get. No Action recorded the date a
    /// period is counted from, so the fingerprint has no recorded date. Nothing is written, and the renewal switch is not asked.
    /// </summary>
    /// <remarks>
    /// Component justification (CLAUDE.md section 11). (1) Existing: <see cref="PlanOwnPeriodAsync"/> plans one period a right already has, and <see cref="ReadAsync"/> reads for the
    /// Action of a run. (2) Extension: the first leaves the period's own row out of the history and the second needs an Action; this one shares their reads, checks and
    /// fingerprint. (3) Cost of doing nothing: the daily check would need its own reader of the same inputs.
    /// </remarks>
    /// <param name="rightId">The right.</param>
    /// <param name="rows">The right's trusted renewal rows, read before this call (<see cref="IpRenewalRowReader.ReadForCheckAsync"/>).</param>
    /// <param name="release">The release to ask, one for a whole pass.</param>
    /// <param name="caller">The background run to read the facts as; a user is refused.</param>
    /// <param name="ct">The caller's cancellation.</param>
    /// <exception cref="InvalidOperationException">The caller is no background run. Any fault of the fact read is thrown too, but not that the family's row is not found
    /// (<see cref="RenewalRightPlanState.FamilyNotFound"/>).</exception>
    internal async Task<RenewalRightPlan> PlanRightAsync(
        Guid rightId, IReadOnlyList<(int Period, IpRenewalDecisionRow Row)> rows, CompiledRuleIndex release, FactCaller caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(caller);
        if (caller.Kind != FactCallerKind.BackgroundSystem)
            throw new InvalidOperationException("The facts of a right's renewal are read as a background run.");

        var now = Instant.FromDateTimeOffset(_time.GetUtcNow());
        FactResolution resolved;
        try
        {
            resolved = await _services.GetRequiredService<IFactResolver>()
                .ResolveAsync(new FactRequest { RightId = rightId, AsOf = now, Caller = caller }, ct).ConfigureAwait(false);
        }
        catch (IpFamilyUnreadException ex) when (ex.RowNotFound)
        {
            return RenewalRightPlan.NotAsked(RenewalRightPlanState.FamilyNotFound);
        }

        if (resolved.Snapshot is not { } snapshot)
            return RenewalRightPlan.NotAsked(RenewalRightPlanState.FactsNotFound);
        if (snapshot.Source != FactSource.Ip)
            return RenewalRightPlan.NotAsked(RenewalRightPlanState.FactsNotLive);

        var read = new RenewalInputsRead(string.Empty, default, rightId, release.Key.ContentHash, snapshot.Facts, rows);
        if (read.UnavailableFacts.Contains("links", StringComparer.Ordinal))
            return RenewalRightPlan.NotAsked(RenewalRightPlanState.LinksPending);
        // A history that cannot be relied on is in no fact, so there is nothing to compare the rows with: the facts say so themselves.
        if (!read.UnavailableFacts.Contains("renewal", StringComparer.Ordinal) && !Agrees(snapshot.Facts, rightId, rows))
            return RenewalRightPlan.NotAsked(RenewalRightPlanState.RowsDiffer);

        var context = With(snapshot.Facts);
        return new RenewalRightPlan(RenewalRightPlanState.Planned, snapshot.Facts, [.. ExpectedRenewal.For(context).Select(slot => new RenewalSlotPlan(slot, FingerprintNow(slot)))])
        {
            AskedWith = context,
            FamilyIsKnown = snapshot.FamilyId is not null,
            OfAbandoned = OfAbandoned(),
        };

        // The newest period that stands abandoned under an instruction, from the facts a check pass of it is planned with. Nothing more is read for it.
        IReadOnlyList<RenewalSlotPlan> OfAbandoned()
        {
            var (period, own) = rows.Where(r => IpRenewalRowReader.OutcomeOf(r.Row) is { } outcome && IsStandingAbandoned(outcome)).OrderByDescending(r => r.Period).FirstOrDefault();
            return own is not null && !read.UnavailableFacts.Contains("renewal", StringComparer.Ordinal) && WithOnlyTheOthers(snapshot.Facts, rightId, rows, own, period) is { } others
                ? [.. ExpectedRenewal.For(With(others)).Where(slot => slot.Period == period).Select(slot => new RenewalSlotPlan(slot, FingerprintNow(slot)))]
                : [];
        }

        ProjectionContext With(Spaarke.Rules.Evaluation.FactSnapshot facts) => new()
        {
            Facts = facts,
            Rules = release.Content.Rules,
            Calendars = release.Content.Calendars,
            Parameters = release.Content.Parameters,
            Catalog = release.Content.Catalog,
            Settings = new EvaluationSettings { EngineVersion = EvaluateActionJobHandler.EngineVersion, Release = release.Content.ReleaseId },
            AsOf = now.InUtc().Date,
            CalendarKnownAt = now,
        };

        string? FingerprintNow(ExpectedRenewalResult slot) =>
            slot is { Slot: { } name, Period: { } period } && UnknownNeighbours(read, period) is null
                ? FingerprintOf(name, period, recordedFact: null, read, RenewalInputsFingerprint.PlannerNumber).Value
                : null;
    }

    /// <summary>
    /// The slot of each rule of the release in force, by rule key, read now (task 405ap): it tells a rule of another slot from one that is in no slot any more. Empty when no
    /// release is in force.
    /// </summary>
    /// <remarks>
    /// Component justification (CLAUDE.md section 11). (1) Existing: <see cref="RenewalPeriodInput.Slot"/> names the slots of the rules that planned a period. (2) Extension: a rule that planned
    /// nothing is not in it. (3) Cost of doing nothing: nobody could tell whose an open Task of such a rule is before a do-not-pay record.
    /// </remarks>
    /// <exception cref="InvalidOperationException">A release is in force and cannot be read now. Any fault of a read is thrown too.</exception>
    public virtual async Task<ILookup<string, string>> ReadRuleSlotsAsync(CancellationToken ct) =>
        (await ReadReleaseInForceAsync(ct).ConfigureAwait(false) is { } content ? content.Rules : [])
            .ToLookup(r => r.Document.RuleKey, r => r.Document.Slot, StringComparer.Ordinal);

    /// <summary>The content of the release in force, read now; null when none is. The index is the same under every settings version, so none is read: a settings row changes no date.</summary>
    /// <exception cref="InvalidOperationException">A release is in force and cannot be read now. Any fault of a read is thrown too.</exception>
    private async Task<ReleaseBundleContent?> ReadReleaseInForceAsync(CancellationToken ct)
    {
        var load = await _services.GetRequiredService<RuleStore>()
            .LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, ct).ConfigureAwait(false);
        if (load.State == RuleStoreLoadState.NoRelease)
            return null;
        return load is { State: RuleStoreLoadState.Loaded, Index.Content: { } content }
            ? content
            : throw new InvalidOperationException("The release in force cannot be read now.");
    }

    /// <summary>
    /// The last day on which the fees already due when a European divisional was filed can be paid, with the additional fee: six months from its own filing date
    /// (Rule 51(3) EPC, third sentence, with Rule 51(2)), by the operator and with no move for a closed day, as the Task of EP-PAT-ANNUITY-DIV-PASSED.
    /// </summary>
    internal static LocalDate PassedFeesEnd(LocalDate filed) => DateOperators.Plus(filed, PassedFeesPeriod);

    /// <summary>
    /// The last day on which the fee for year 3 of a European entry from a PCT application that claims no priority can be paid, with the additional fee: six months
    /// from the last day of the 31 months after the PCT application's filing (Rules 159(1)(g) and 51(2) EPC), by the operators and with no move for a closed day, as the last Task of
    /// EP-PAT-ANNUITY-PCT-YEAR3. In two steps, because the 31 months can end on a shorter month's last day. The entry day is not asked: no fact
    /// says whether it came with a request for early processing, and without one this is the legal day whatever the entry day.
    /// </summary>
    internal static LocalDate PctYearThreeEnd(LocalDate filed) => DateOperators.GraceAfter(DateOperators.Plus(filed, PctEntryPeriod), PassedFeesPeriod);

    /// <summary>Whether the last step of <paramref name="rule"/>'s cycle, its roll, names a calendar.</summary>
    private static bool NamesACalendar(IReadOnlyList<CompiledRule> rules, PlanRuleReference rule) =>
        NamesACalendar(rules.Single(r => r.Document.Version == rule.Version && string.Equals(r.Document.RuleKey, rule.RuleKey, StringComparison.Ordinal)));

    /// <summary>The same of the rule itself (the daily check, task 405l): only the period of such a rule has an office zone.</summary>
    internal static bool NamesACalendar(CompiledRule rule) => rule.Document.Cycle is { Roll: { Mode: not ParametersCycleRollMode.None, Calendar.Length: > 0 } };

    /// <summary>
    /// <paramref name="facts"/> with the right's renewal history as its rows other than <paramref name="own"/> give it, by the judge that <see cref="Agrees"/> uses, and
    /// <paramref name="period"/> among the open ones: the planner plans the lowest open period again, whatever day it is. Null when the facts leave the history out.
    /// </summary>
    private static FactSnapshot? WithOnlyTheOthers(
        FactSnapshot facts, Guid rightId, IReadOnlyList<(int Period, IpRenewalDecisionRow Row)> rows, IpRenewalDecisionRow own, int period)
    {
        if (!facts.TryGet(LastRecordedFact, out _) || !facts.TryGet(LastPaidFact, out _) || !facts.TryGet(OpenPeriodFact, out _)
            || Judged(facts, rightId, rows.Where(r => r.Row.Id != own.Id)) is not { } others)
        {
            return null;
        }

        var replaced = new Dictionary<string, FactValue>(StringComparer.Ordinal)
        {
            [LastRecordedFact] = Whole(IpRenewalHistory.LastRecordedPeriod(others, designItemId: null)),
            [LastPaidFact] = Whole(IpRenewalHistory.LastPaid(others, designItemId: null, r => r.PaidOn)?.Period),
            [OpenPeriodFact] = Whole(Math.Min(period, IpRenewalHistory.OpenPeriod(others, designItemId: null) ?? period)),
            [LastNotPayableFact] = Whole(LastNotPayable(others)),
        };
        return FactSnapshot.Create(
            facts.Names.Where(name => !replaced.ContainsKey(name)).Select(name => KeyValuePair.Create(name, facts.TryGet(name, out var value) ? value : FactValue.Null)).Concat(replaced),
            facts.Links);
    }

    private static FactValue Whole(long? value) => value is { } number ? FactValue.OfInteger(number) : FactValue.Null;

    /// <summary>
    /// What <see cref="PlanExecutionRequest.RenewalInputs"/> are worth now for one period of one rule, from one read, and what the period's own row says. A
    /// read that faults is thrown. A row with an outcome this build does not know is answered as such, and nothing is compared. A period after a cancelled one
    /// that nothing settles is answered as such whatever the recorded inputs say; the period's own cancelled row answers by itself. That no renewal is raised from the
    /// plan of too old a planner is not said here: the pass before the raise has said it (task 405ap).
    /// </summary>
    /// <param name="request">The plan's run, its recorded inputs and the background run to read the facts as.</param>
    /// <param name="ruleKey">The rule whose plan holds the period.</param>
    /// <param name="period">The period.</param>
    /// <param name="underRelease">The content hash of the release to compare under, for a rollback: the facts of now against the release its apply ran under,
    /// which is no longer in force. Null: the release in force.</param>
    /// <param name="ct">The caller's cancellation.</param>
    /// <param name="action">The run's Action, when the caller has just read it; else it is read here.</param>
    public async Task<RenewalInputsNow> AskAsync(PlanExecutionRequest request, string ruleKey, int period, string? underRelease, CancellationToken ct, RunActionNow? action = null)
    {
        var now = await ReadAsync(request, ct, action).ConfigureAwait(false);
        if (now is not null && underRelease is not null)
            now = now with { ReleaseContentHash = underRelease };
        var row = now is null ? IpRenewalPeriodRowState.NoRow : StateAt(now, period);
        if (row == IpRenewalPeriodRowState.UnknownOutcome)
            return new RenewalInputsNow(row, RenewalInputsAnswer.NotComputable);
        if (now is not null && row != IpRenewalPeriodRowState.Cancelled && CancelledBefore(now, period) is { } cancelled)
            return new RenewalInputsNow(row, RenewalInputsAnswer.CancelledBefore, UnknownRows: cancelled);

        if (WithoutReading(request.RenewalInputs, ruleKey, period, anyPlanner: true) is { } known)
            return known with { Row = row };
        var inputs = Compare(request.RenewalInputs, ruleKey, period, request.RightId, now).Inputs;
        return new RenewalInputsNow(row, inputs, UnknownRows: inputs == RenewalInputsAnswer.NeighbourUnknown ? UnknownNeighbours(now!, period) : null);
    }

    /// <summary>
    /// The answer <paramref name="recorded"/> gives by itself for one period of one rule, whatever is read now: a planner no renewal is raised from any more
    /// (task 405ap), before every other answer about a recorded plan; no entry, an entry in another text, or an
    /// entry that says why it has no fingerprint. Null: the inputs of now decide. Its row state is not one: the caller reads it.
    /// </summary>
    /// <param name="recorded">What the plan recorded.</param>
    /// <param name="ruleKey">The rule whose plan holds the period.</param>
    /// <param name="period">The period.</param>
    /// <param name="anyPlanner">True: the planner's number is no answer, and the inputs are compared under it. For every write that is not a raise.</param>
    internal static RenewalInputsNow? WithoutReading(RenewalInputs? recorded, string ruleKey, int period, bool anyPlanner = false)
    {
        if (!anyPlanner && recorded is { PlannerNumber: < RenewalInputsFingerprint.InstructionSourcePlanner })
            return new RenewalInputsNow(default, RenewalInputsAnswer.PlannerTooOld);
        if (EntryOf(recorded, ruleKey, period) is not { } entry)
            return new RenewalInputsNow(default, RenewalInputsAnswer.Changed);
        if (!IsComparable(recorded!))
            return new RenewalInputsNow(default, RenewalInputsAnswer.NotComparable);
        if (entry is { NotCountedRule: { } rule, NotCountedFact: { } fact })
            return new RenewalInputsNow(default, RenewalInputsAnswer.FactNotCounted, new RenewalFactNotCounted(rule, fact));
        if (entry.UnknownOutcomeRows is { Count: > 0 } rows)
            return new RenewalInputsNow(default, RenewalInputsAnswer.NeighbourUnknown, UnknownRows: rows);
        return entry.Fingerprint is null ? new RenewalInputsNow(default, RenewalInputsAnswer.Changed) : null;
    }

    private static RenewalPeriodInput? EntryOf(RenewalInputs? recorded, string ruleKey, int period) =>
        recorded?.Periods.FirstOrDefault(p => p.Period == period && string.Equals(p.RuleKey, ruleKey, StringComparison.Ordinal));

    /// <summary>
    /// Whether two runs planned <paramref name="ruleKey"/>'s <paramref name="period"/> from the same things: the same planner, Action values, right and
    /// fingerprint, both recorded in a form that can be compared. Anything missing on either side is "no" (task 405n, slice 2e: a held item is then planned again).
    /// </summary>
    internal static bool SamePlannedFrom(RenewalInputs? one, RenewalInputs? other, string ruleKey, int period) =>
        one is not null && other is not null && IsComparable(one) && IsComparable(other)
        && (one.PlannerNumber, one.ActionTypeCode, one.ActionBaseDate, one.ActionRightId, one.RecordedFact)
            == (other.PlannerNumber, other.ActionTypeCode, other.ActionBaseDate, other.ActionRightId, other.RecordedFact)
        && EntryOf(one, ruleKey, period) is { Fingerprint: { } fingerprint } first && EntryOf(other, ruleKey, period) is { } second
        && string.Equals(first.Slot, second.Slot, StringComparison.Ordinal) && string.Equals(fingerprint, second.Fingerprint, StringComparison.Ordinal);

    /// <summary>Whether <paramref name="recorded"/>'s fingerprints are made from this version's text. Asked before anything is read or compared.</summary>
    internal static bool IsComparable(RenewalInputs recorded) => recorded.TextFormat == RenewalInputsFingerprint.TextFormat;

    /// <summary>Which planner made the plan <paramref name="recorded"/> belongs to.</summary>
    internal static RenewalPlannerAnswer PlannerOf(RenewalInputs? recorded) => recorded?.PlannerNumber.CompareTo(RenewalInputsFingerprint.PlannerNumber) switch
    {
        null or 0 => RenewalPlannerAnswer.Same,
        < 0 => RenewalPlannerAnswer.Earlier,
        _ => RenewalPlannerAnswer.Later,
    };

    /// <summary>
    /// The two answers for one period of one rule of <paramref name="recorded"/>, given the inputs as they are <paramref name="now"/>. Pure. An entry in
    /// another text is not comparable, whatever else has changed.
    /// </summary>
    internal static RenewalPlanComparison Compare(RenewalInputs? recorded, string ruleKey, int period, Guid rightId, RenewalInputsRead? now) =>
        new(InputsOf(recorded, ruleKey, period, rightId, now), PlannerOf(recorded));

    private static RenewalInputsAnswer InputsOf(RenewalInputs? recorded, string ruleKey, int period, Guid rightId, RenewalInputsRead? now)
    {
        if (WithoutReading(recorded, ruleKey, period, anyPlanner: true) is { } known)
            return known.Inputs;
        var planned = EntryOf(recorded, ruleKey, period)!;
        if (now is null
            || now.ActionRightId != rightId || recorded!.ActionRightId != rightId
            || !string.Equals(recorded.ActionTypeCode, now.ActionTypeCode, StringComparison.Ordinal)
            || !string.Equals(recorded.ActionBaseDate, Text(now.ActionBaseDate), StringComparison.Ordinal))
        {
            return RenewalInputsAnswer.Changed;
        }

        var fingerprint = FingerprintOf(planned.Slot, period, recorded.RecordedFact, now, recorded.PlannerNumber);
        if (fingerprint.Value is not { } value)
            return RenewalInputsAnswer.NotComputable;
        if (UnknownNeighbours(now, period) is not null)
            return RenewalInputsAnswer.NeighbourUnknown;
        return string.Equals(value, planned.Fingerprint, StringComparison.Ordinal) ? RenewalInputsAnswer.Equal : RenewalInputsAnswer.Changed;
    }

    /// <summary>The ids of the rows of the right's other periods whose outcome this build does not know, by period; null when there are none.</summary>
    private static List<Guid>? UnknownNeighbours(RenewalInputsRead read, int period) =>
        read.Rows.Where(r => r.Period != period && IpRenewalRowReader.OutcomeOf(r.Row) is null).OrderBy(r => r.Period).Select(r => r.Row.Id).ToList() is { Count: > 0 } ids ? ids : null;

    /// <summary>The rule below for one read: its rows, what its facts say is settled, and its skip limit.</summary>
    private static List<Guid>? CancelledBefore(RenewalInputsRead read, int period) => CancelledBefore(
        period,
        read.Rows.Select(r => (r.Row.Id, r.Period, r.Row.PeriodsCovered, IpRenewalRowReader.OutcomeOf(r.Row))),
        // What the planner counts as done, and the last paid, which is among the recorded.
        new[] { LastRecordedFact, LastPaidFact, ParentPaidFact, LastNotPayableFact }.Max(name => read.Facts.TryGet(name, out var value) ? value.Integer : null),
        read.SkippedThroughPeriod);

    /// <summary>
    /// The ids, by period, of the cancelled periods that hold <paramref name="period"/> back; null when none does. A cancelled period has no agreed meaning
    /// for the next one, so a later period is not written until the last period the cancelled row covers, or a later one, is settled. A cancelled row that the right's
    /// reinstatements leave behind holds nothing back. THE one rule, for a write and for the daily check.
    /// </summary>
    /// <param name="period">The period that would be written, by its first term.</param>
    /// <param name="rows">The right's TRUSTED rows.</param>
    /// <param name="settledThrough">The last period that is recorded, paid at the parent or not payable; null when none is.</param>
    /// <param name="skippedThroughPeriod">The skip limit of the right's reinstatements; null when there is none.</param>
    internal static List<Guid>? CancelledBefore(
        int period, IEnumerable<(Guid Id, int Period, int? PeriodsCovered, RenewalPeriodOutcome? Outcome)> rows, long? settledThrough, int? skippedThroughPeriod) =>
        rows.Select(r => (r.Id, r.Period, r.Outcome, Through: IpFactCodes.LastPeriodCovered(r.Period, r.PeriodsCovered)))
            .Where(r => r.Outcome is { } outcome && IsCancelled(outcome) && r.Period < period && !(r.Through <= settledThrough)
                        && !IpRenewalRowReader.IsPeriodSkipped(r.Period, r.Through, skippedThroughPeriod))
            .OrderBy(r => r.Period).Select(r => r.Id).ToList() is { Count: > 0 } ids ? ids : null;

#pragma warning disable CS8524 // Unnamed enum values only, which IpRenewalRowReader.OutcomeOf never gives. A new member does not build (CS8509) until it is named here (task 405ah).
    /// <summary>The period's own outcome is Cancelled, which has no agreed meaning for a later period.</summary>
    internal static bool IsCancelled(RenewalPeriodOutcome outcome) => outcome switch
    {
        RenewalPeriodOutcome.Cancelled => true,
        RenewalPeriodOutcome.NoOutcome or RenewalPeriodOutcome.OnHold or RenewalPeriodOutcome.Paid or RenewalPeriodOutcome.PaidOtherChannel
            or RenewalPeriodOutcome.PaidOtherChannelAtCreation or RenewalPeriodOutcome.NotPayable or RenewalPeriodOutcome.Abandoned
            or RenewalPeriodOutcome.StandingAbandoned or RenewalPeriodOutcome.Lapsed or RenewalPeriodOutcome.NotPaid => false,
    };

    /// <summary>The period stands abandoned under a standing instruction, the one outcome a check pass plans again (<see cref="CheckPassFactsAsync"/>).</summary>
    internal static bool IsStandingAbandoned(RenewalPeriodOutcome outcome) => outcome switch
    {
        RenewalPeriodOutcome.StandingAbandoned => true,
        RenewalPeriodOutcome.NoOutcome or RenewalPeriodOutcome.OnHold or RenewalPeriodOutcome.Paid or RenewalPeriodOutcome.PaidOtherChannel
            or RenewalPeriodOutcome.PaidOtherChannelAtCreation or RenewalPeriodOutcome.NotPayable or RenewalPeriodOutcome.Abandoned
            or RenewalPeriodOutcome.Cancelled or RenewalPeriodOutcome.Lapsed or RenewalPeriodOutcome.NotPaid => false,
    };
#pragma warning restore CS8524

    /// <summary>
    /// The inputs of <paramref name="plan"/> from one read; null when a fingerprint cannot be computed or <paramref name="slotOf"/> gives a rule no slot. A
    /// period <paramref name="notCounted"/> names a fact for, or one beside a period whose outcome this build does not know, gets an entry that says so and no
    /// fingerprint: another read would give none either. Pure.
    /// </summary>
    internal static RenewalInputs? Of(
        OutcomePlan plan, string? recordedFact, RenewalInputsRead read, Func<PlanRuleReference, string?> slotOf,
        Func<string, PlanRuleReference, RenewalFactNotCounted?> notCounted)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(slotOf);
        ArgumentNullException.ThrowIfNull(notCounted);
        var periods = new List<RenewalPeriodInput>();
        foreach (var intent in plan.Intents)
        {
            if (RenewalTaskMember.PeriodOf(intent) is not { } period
                || periods.Exists(p => p.Period == period && string.Equals(p.RuleKey, intent.Rule.RuleKey, StringComparison.Ordinal)))
            {
                continue;
            }

            // uac-r2 2026-12-22: a period whose own row holds an outcome this build does not know gets no entry, and so no write. The run gives the period its
            // own code for a person to look at; a retry would read the same row.
            if (StateAt(read, period) == IpRenewalPeriodRowState.UnknownOutcome)
                continue;

            if (slotOf(intent.Rule) is not { } slot)
                return null;
            if (notCounted(slot, intent.Rule) is { } uncounted)
            {
                periods.Add(new RenewalPeriodInput(intent.Rule.RuleKey, slot, period, null, uncounted.RuleKey, uncounted.Fact));
                continue;
            }

            if (FingerprintOf(slot, period, recordedFact, read, RenewalInputsFingerprint.PlannerNumber).Value is not { } fingerprint)
                return null;
            var unknown = UnknownNeighbours(read, period);
            periods.Add(new RenewalPeriodInput(intent.Rule.RuleKey, slot, period, unknown is null ? fingerprint : null, UnknownOutcomeRows: unknown));
        }

        return new RenewalInputs(
            RenewalInputsFingerprint.TextFormat, RenewalInputsFingerprint.PlannerNumber, read.ActionTypeCode, Text(read.ActionBaseDate), read.ActionRightId, recordedFact, periods);
    }

    /// <summary>
    /// The fingerprint of one read. A row of another period whose outcome this build does not know is left out, so that the answer says whether everything
    /// else could be read; the caller then never uses the value (<see cref="UnknownNeighbours"/>). An open row of another period that the right's reinstatements
    /// leave behind is left out too (task 405d): it is not the right's open period (<see cref="IpRenewalHistory.IsSkipped"/>). What was recorded or paid there still counts.
    /// The value is the one <paramref name="planner"/> gives these inputs: a run of an earlier planner is compared with that planner's (task 405ad).
    /// </summary>
    private static RenewalFingerprint FingerprintOf(string slot, int period, string? recordedFact, RenewalInputsRead read, int planner)
    {
        var unavailable = read.UnavailableFacts;
        return RenewalInputsFingerprint.Compute(new RenewalFingerprintInput
        {
            Slot = slot,
            ReleaseContentHash = read.ReleaseContentHash,
            Period = period,
            Facts = read.Facts,
            PlannerNumber = planner,
            RecordedDate = recordedFact is null ? null : new RenewalMilestoneDate(recordedFact, read.ActionBaseDate),
            PeriodOutcome = read.RowAt(period) is { } own ? IpRenewalRowReader.OutcomeOf(own) : RenewalPeriodOutcome.NoOutcome,
            History = unavailable.Contains("renewal", StringComparer.Ordinal)
                ? RenewalHistory.Unreadable
                : RenewalHistory.Of(read.Rows.Where(r => r.Period == period || (IpRenewalRowReader.OutcomeOf(r.Row) is not null && !LeftBehindOpen(r.Row, read.SkippedThroughPeriod))).Select(r => new RenewalHistoryEntry(
                    r.Period, IpFactCodes.LastPeriodCovered(r.Period, r.Row.PeriodsCovered), IpRenewalRowReader.OutcomeOf(r.Row))).ToList()),
            ParentHistoryUnreadable = unavailable.Contains("parent.lastPaidPeriod", StringComparer.Ordinal),
        });
    }

    /// <summary>What the period's own row says, with the limit of the same read (task 405d).</summary>
    private static IpRenewalPeriodRowState StateAt(RenewalInputsRead read, int period) =>
        read.ReinstatementNotTrusted ? IpRenewalPeriodRowState.UnknownOutcome
        : read.RowAt(period) is { } own ? IpRenewalRowReader.StateOf(own, read.SkippedThroughPeriod)
        : IpRenewalRowReader.StateWithoutRow(period, read.SkippedThroughPeriod);

    private static bool LeftBehindOpen(IpRenewalDecisionRow row, int? skippedThroughPeriod) =>
        IpFactCodes.IsOpenOutcome(row.Outcome) && IpRenewalHistory.IsSkipped(row, skippedThroughPeriod);

    /// <summary>
    /// Whether the rows give the last recorded, last paid, lowest open and last not payable period the facts state: IP counts them from the same rows, by the
    /// same judge. A row whose outcome this build does not know counts for none of them (<see cref="UnknownNeighbours"/> is its answer).
    /// </summary>
    private static bool Agrees(FactSnapshot facts, Guid rightId, IReadOnlyList<(int Period, IpRenewalDecisionRow Row)> rows) =>
        Judged(facts, rightId, rows) is { } history
        && Says(facts, LastRecordedFact, IpRenewalHistory.LastRecordedPeriod(history, designItemId: null))
        && Says(facts, LastPaidFact, IpRenewalHistory.LastPaid(history, designItemId: null, r => r.PaidOn)?.Period)
        && Says(facts, OpenPeriodFact, IpRenewalHistory.OpenPeriod(history, designItemId: null))
        && LastNotPayable(facts) == LastNotPayable(history);

    /// <summary>The history the known ones of <paramref name="rows"/> give, by IP's judge with the limit the facts state; null when it is not readable.</summary>
    private static IpRenewalJudgedHistory<IpRenewalDecisionRow>.Readable? Judged(FactSnapshot facts, Guid rightId, IEnumerable<(int Period, IpRenewalDecisionRow Row)> rows)
    {
        // Every row is this application's own (IpRenewalRowReader.ReadRightAsync), so its creator is the application and no other kind is looked up.
        var known = rows.Select(r => r.Row).Where(r => IpFactCodes.IsKnownOutcome(r.Outcome)).ToList();
        var app = known.Select(r => r.CreatedBy).FirstOrDefault() ?? Guid.Empty;
        return IpRenewalHistory.Judge(known, rightId, app, new Dictionary<Guid, IpRenewalCreatorKind>(),
                facts.TryGet("asset.renewal.reinstatement.skippedThroughPeriod", out var skipped) ? (int?)skipped.Integer : null) as IpRenewalJudgedHistory<IpRenewalDecisionRow>.Readable;
    }

    // Task 405ad: a document that leaves this fact out says there is none, as the planner takes it; so it is compared also then.
    private static long? LastNotPayable(FactSnapshot facts) => facts.TryGet(LastNotPayableFact, out var value) ? value.Integer : null;

    // The last period, through the last one its row covers, of the right's own rows that are not payable (contract 1.10.0).
    private static long? LastNotPayable(IpRenewalJudgedHistory<IpRenewalDecisionRow>.Readable history) =>
        history.Series(null).Where(r => r.Row.Outcome == IpRenewalDecisionRules.OutcomeNotPayable)
            .Select(r => (long?)IpFactCodes.LastPeriodCovered(r.Period, r.Row.PeriodsCovered)).Max();

    // A fact the document does not hold says nothing: the fingerprint decides whether it is needed.
    private static bool Says(FactSnapshot facts, string name, int? counted) => !facts.TryGet(name, out var value) || value.Integer == counted;

    private static string Text(LocalDate date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
