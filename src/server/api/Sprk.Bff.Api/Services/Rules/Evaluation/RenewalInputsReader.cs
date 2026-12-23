using System.Globalization;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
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

/// <summary>What the executor learns before a renewal write (<see cref="RenewalInputsReader.AskAsync"/>): two answers and no fact.</summary>
/// <param name="Row">What the period's own row says.</param>
/// <param name="Inputs">What became of the plan's inputs.</param>
internal readonly record struct RenewalInputsNow(IpRenewalPeriodRowState Row, RenewalInputsAnswer Inputs);

/// <summary>
/// What a renewal plan is made from (spaarke-rules-engine-r1 task 405n): recorded with the plan (<see cref="RecordAsync"/>), and read again and compared
/// before each of its writes (<see cref="AskAsync"/>). The value compared is 405k's <see cref="RenewalInputsFingerprint"/>.
/// </summary>
/// <remarks>
/// <para><b>On the evaluation side.</b> The facts are read and compared here, and the executor gets the answer only (<see cref="RenewalInputsNow"/>): nothing
/// under <c>Services/Rules/Execution</c> reads a fact (<c>ExecutionFactPartyIdGuardTests</c>).</para>
/// <para><b>Two questions, two answers.</b> Whether the inputs are the same, and whether the planner is. A run that has begun is finished on its own plan
/// (#4382), so a write asks only about the inputs, and the run says when another planner made the plan (<c>RunDiagnostics</c>). A run that has not begun
/// is planned again, whatever both answers are. Equal inputs under another planner are never "the same plan".</para>
/// <para><b>Reads.</b> As the application, like the evaluation: the Action as the job trusts it (<c>EvaluateActionJobHandler.ActionRightOfAsync</c>), the
/// release in force, the facts through <see cref="IFactResolver"/> (as the background run the request names, never as a caller of its own), and the right's renewal rows, active and inactive
/// (<see cref="IpRenewalRowReader.ReadRightAsync"/>). The fact source and the rule store are resolved when a renewal part is met, so nothing else needs them.</para>
/// <para><b>The Action</b> is compared beside the fingerprint: the daily check computes the same fingerprint for a right with no Action.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the evaluate job reads the same things once, before it plans. (2) Extension:
/// that read is part of the job's own flow and is gone when the executor writes. (3) Cost of doing nothing: a plan taken up again has nothing to be
/// compared with.</para>
/// </remarks>
internal class RenewalInputsReader
{
    private readonly IGenericEntityService _entities;
    private readonly IServiceProvider _services;
    private readonly TimeProvider _time;
    private readonly ILogger<RenewalInputsReader> _logger;

    public RenewalInputsReader(IGenericEntityService entities, IServiceProvider services, TimeProvider time, ILogger<RenewalInputsReader> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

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
            if (facts.Source == FactSource.Ip && !Agrees(facts.Facts, rows))
            {
                _logger.LogWarning("[RULES-RENEWAL] right {RightId}: its renewal rows changed after the plan's facts were read; the plan's inputs are not recorded.", rightId);
                return null;
            }

            var read = new RenewalInputsRead(actionTypeCode, actionBaseDate, rightId, releaseContentHash, facts.Facts, rows);
            var recordedFact = content.Catalog.FindActionType(actionTypeCode) is { Kind: CatalogActionKind.Milestone, RecordsFact: { Length: > 0 } fact } ? fact : null;
            return Of(plan, recordedFact, read, rule => content.Rules.FirstOrDefault(r =>
                string.Equals(r.Document.RuleKey, rule.RuleKey, StringComparison.Ordinal) && r.Document.Version == rule.Version)?.Document.Slot);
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
    /// names (<see cref="PlanExecutionRequest.Caller"/>); with none, or with a user, nothing is read.
    /// </summary>
    public virtual async Task<RenewalInputsRead?> ReadAsync(PlanExecutionRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Caller is not { Kind: FactCallerKind.BackgroundSystem } caller)
            throw new InvalidOperationException("The request names no background run to read the facts as.");
        if (await EvaluateActionJobHandler.ReadActionAsync(_entities, request.ActionEventId, ct).ConfigureAwait(false) is not { } action
            || action.TypeCode is not { } typeCode || action.BaseDate is not { } baseDate
            || (await EvaluateActionJobHandler.ActionRightOfAsync(_entities, action.Row, ct).ConfigureAwait(false)).RightId is not { } actionRight)
        {
            return null;
        }

        var applied = await _services.GetRequiredService<RuleStore>().ReadAppliedReleaseAsync(ct).ConfigureAwait(false);
        if (applied.State != AppliedReleaseState.Found || applied.Release?.ContentHash is not { } hash)
            throw new InvalidOperationException("The release in force cannot be read.");

        var rows = await IpRenewalRowReader.ReadRightAsync(_entities, request.RightId, ct).ConfigureAwait(false);
        var facts = await _services.GetRequiredService<IFactResolver>().ResolveAsync(new FactRequest
        {
            RightId = request.RightId,
            AsOf = Instant.FromDateTimeOffset(_time.GetUtcNow()),
            Caller = caller,
            FamilyId = request.FamilyId,
            ActionId = request.ActionEventId.ToString("D", CultureInfo.InvariantCulture),
        }, ct).ConfigureAwait(false);
        return facts.Snapshot is { } snapshot
            ? new RenewalInputsRead(typeCode, baseDate, actionRight, hash, snapshot.Facts, rows)
            : throw new InvalidOperationException("The right's facts cannot be read.");
    }

    /// <summary>
    /// What <see cref="PlanExecutionRequest.RenewalInputs"/> are worth now for one period of one rule, from one read, and what the period's own row says. A
    /// read that faults is thrown. A row with an outcome this build does not know is answered as such, and nothing is compared.
    /// </summary>
    public async Task<RenewalInputsNow> AskAsync(PlanExecutionRequest request, string ruleKey, int period, CancellationToken ct)
    {
        var now = await ReadAsync(request, ct).ConfigureAwait(false);
        var row = now?.RowAt(period) is { } own ? IpRenewalRowReader.StateOf(own) : IpRenewalPeriodRowState.NoRow;
        return new RenewalInputsNow(row, row == IpRenewalPeriodRowState.UnknownOutcome
            ? RenewalInputsAnswer.NotComputable
            : Compare(request.RenewalInputs, ruleKey, period, request.RightId, now).Inputs);
    }

    /// <summary>Whether <paramref name="recorded"/> has an entry for one period of one rule.</summary>
    internal static bool Records(RenewalInputs? recorded, string ruleKey, int period) =>
        recorded?.Periods.Any(p => p.Period == period && string.Equals(p.RuleKey, ruleKey, StringComparison.Ordinal)) == true;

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
        if (recorded is not null && Records(recorded, ruleKey, period) && !IsComparable(recorded))
            return RenewalInputsAnswer.NotComparable;
        if (recorded?.Periods.FirstOrDefault(p => p.Period == period && string.Equals(p.RuleKey, ruleKey, StringComparison.Ordinal)) is not { } planned
            || now is null
            || now.ActionRightId != rightId || recorded.ActionRightId != rightId
            || !string.Equals(recorded.ActionTypeCode, now.ActionTypeCode, StringComparison.Ordinal)
            || !string.Equals(recorded.ActionBaseDate, Text(now.ActionBaseDate), StringComparison.Ordinal))
        {
            return RenewalInputsAnswer.Changed;
        }

        var fingerprint = FingerprintOf(planned.Slot, period, recorded.RecordedFact, now);
        return fingerprint.Value is not { } value
            ? RenewalInputsAnswer.NotComputable
            : string.Equals(value, planned.Fingerprint, StringComparison.Ordinal) ? RenewalInputsAnswer.Equal : RenewalInputsAnswer.Changed;
    }

    /// <summary>
    /// The inputs of <paramref name="plan"/> from one read; null when a fingerprint cannot be computed or <paramref name="slotOf"/> gives a rule no slot. Pure.
    /// </summary>
    internal static RenewalInputs? Of(OutcomePlan plan, string? recordedFact, RenewalInputsRead read, Func<PlanRuleReference, string?> slotOf)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(slotOf);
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
            if (read.RowAt(period) is { } own && IpRenewalRowReader.StateOf(own) == IpRenewalPeriodRowState.UnknownOutcome)
                continue;

            if (slotOf(intent.Rule) is not { } slot || FingerprintOf(slot, period, recordedFact, read).Value is not { } fingerprint)
                return null;
            periods.Add(new RenewalPeriodInput(intent.Rule.RuleKey, slot, period, fingerprint));
        }

        return new RenewalInputs(
            RenewalInputsFingerprint.TextFormat, RenewalInputsFingerprint.PlannerNumber, read.ActionTypeCode, Text(read.ActionBaseDate), read.ActionRightId, recordedFact, periods);
    }

    private static RenewalFingerprint FingerprintOf(string slot, int period, string? recordedFact, RenewalInputsRead read)
    {
        var unavailable = read.Facts.TryGet("asset.unavailableFacts", out var named) ? named.Codes ?? [] : [];
        return RenewalInputsFingerprint.Compute(new RenewalFingerprintInput
        {
            Slot = slot,
            ReleaseContentHash = read.ReleaseContentHash,
            Period = period,
            Facts = read.Facts,
            RecordedDate = recordedFact is null ? null : new RenewalMilestoneDate(recordedFact, read.ActionBaseDate),
            PeriodOutcome = read.RowAt(period) is { } own ? IpRenewalRowReader.OutcomeOf(own) : RenewalPeriodOutcome.NoOutcome,
            History = unavailable.Contains("renewal", StringComparer.Ordinal)
                ? RenewalHistory.Unreadable
                : RenewalHistory.Of(read.Rows.Select(r => new RenewalHistoryEntry(
                    r.Period, IpFactCodes.LastPeriodCovered(r.Period, r.Row.PeriodsCovered), IpRenewalRowReader.OutcomeOf(r.Row))).ToList()),
            ParentHistoryUnreadable = unavailable.Contains("parent.lastPaidPeriod", StringComparer.Ordinal),
        });
    }

    /// <summary>Whether the rows give the last recorded and last paid period the facts state: IP counts both from the same rows.</summary>
    private static bool Agrees(FactSnapshot facts, IReadOnlyList<(int Period, IpRenewalDecisionRow Row)> rows) =>
        Says(facts, "asset.renewal.lastRecordedPeriod", IpRenewalHistory.LastRecordedPeriod(rows))
        && Says(facts, "asset.renewal.lastPaidPeriod", IpRenewalHistory.LastPaid(rows, r => r.PaidOn)?.Period);

    // A fact the document does not hold says nothing: the fingerprint decides whether it is needed.
    private static bool Says(FactSnapshot facts, string name, int? counted) => !facts.TryGet(name, out var value) || value.Integer == counted;

    private static string Text(LocalDate date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
