using System.Globalization;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// spaarke-rules-engine-r1 task 405o: reads what <see cref="RenewalStartRules"/> needs beside the comparison, the Action that may be run and the attempts made so far, and gives the
/// decision for each slot of a right. It reads only: nothing is written and no job is made.
/// </summary>
/// <remarks>
/// <para><b>The usable Action.</b> One about the right whose type a rule of the slot answers, active or inactive, on a right that is active: an engine Action whose seal is verified and holds
/// this right, or IP's own creating Action at an id computed from the right, whose date is the right's (<see cref="IpActionEntry.CheckBaseDateAsync"/>). Its status is one that may be run
/// (<see cref="StatusesThatMayBeRun"/>); an Action read without its status is a read that is not whole.</para>
/// <para><b>Which one.</b> The latest period of the slot before the expected one that the engine raised, or that has a completion Action, decides (<see cref="DecidingPeriod"/>): the run of its
/// completion Action plans the next period. Where that Action is not there, is not verified or cannot be used, a person is shown; an earlier completion Action, or the Action the series
/// began with, never takes its place. Of several that may be run the one that stands is used, by <see cref="CorrectedCompletionActions"/>. Without such a period it is the Action that records the milestone
/// the slot's rule starts from, while its date is the stored one.</para>
/// <para><b>The slot of a period</b> is the one of the rule in the stamp of its completion Action or its claim, or on its row. A rule the running release does not place in one slot leaves the
/// period with the slot: it can stop a start and never causes one.</para>
/// <para>Component justification (CLAUDE.md section 11). (1) Existing: <see cref="RenewalCheckReader"/> reads the Actions and runs of a right to explain what is there. (2) Extension: it
/// answers for every mode, and these reads are made only where something may be started. (3) Cost of doing nothing: no missing period has an Action to run.</para>
/// </remarks>
internal sealed class RenewalStartActions
{
    private const string StateCode = "statecode";
    private const int Active = 0;

    /// <summary>The statuses an Action may be run with. A closed list: any other, one added to <see cref="EventStatusCode"/> later included, is refused until it is decided about.</summary>
    internal static readonly IReadOnlyList<int> StatusesThatMayBeRun =
    [
        EventStatusCode.Draft, EventStatusCode.Open, EventStatusCode.Completed, EventStatusCode.Closed, EventStatusCode.OnHold, EventStatusCode.Reassigned, EventStatusCode.NoFurtherAction,
    ];

    private readonly IGenericEntityService _dataverse;
    private readonly RunRecorder _runs;
    private readonly CorrectedCompletionActions _corrected;
    private readonly ILogger<RenewalStartActions> _logger;

    public RenewalStartActions(IGenericEntityService dataverse, RunRecorder runs, CorrectedCompletionActions corrected, ILogger<RenewalStartActions> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
        _corrected = corrected ?? throw new ArgumentNullException(nameof(corrected));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The decision for each slot of <paramref name="records"/>, by its name; the empty name is the right as a whole. Only the caller's own cancellation is thrown.</summary>
    /// <param name="right">What was read of the right.</param>
    /// <param name="records">What the comparison found, one record for each slot.</param>
    /// <param name="runs">The runs the comparison was made with; null: nothing differs, and none were read.</param>
    /// <param name="completions">What the check found that the right's ended periods lack.</param>
    /// <param name="stored">What the check remembers of the right: the starts it made.</param>
    /// <param name="release">The running release.</param>
    /// <param name="seal">The tick's seal check.</param>
    /// <param name="now">The time of the check.</param>
    /// <param name="ct">The caller's cancellation.</param>
    internal async Task<IReadOnlyDictionary<string, RenewalStartDecision>> DecideAsync(
        RenewalCheckRight right, IReadOnlyList<RenewalCheckRecord> records, RenewalCheckRuns? runs, RenewalCheckCompletions completions, RenewalCheckRows stored,
        CompiledRuleIndex release, RenewalTaskSealCheck seal, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(right);
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(completions);
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(seal);
        bool? isActive = null;
        var decided = new List<(RenewalStartSlot, RenewalStartDecision)>();
        foreach (var record in records)
        {
            var planned = right.Slots.FirstOrDefault(s => s.Plan.Expected.Slot == record.Key.Slot);
            var kept = stored.Slot(record.Key);
            var slot = SlotOf(right, record, planned) with { LastStart = kept?.LastStart };
            decided.Add((slot, RenewalStartRules.WithoutReads(slot) ?? await WithReadsAsync(slot, (record.Abandoned ?? planned!.Plan).Expected, a => kept?.CountFor(record.StartInputsOf(a))).ConfigureAwait(false)));
        }

        return RenewalStartRules.OfRight(decided, runs?.Known, now);

        async Task<RenewalStartDecision> WithReadsAsync(RenewalStartSlot slot, ExpectedRenewalResult expected, Func<Guid, RenewalKeptCount?> resentOf)
        {
            RenewalStartDecision? decision = null;
            try
            {
                // Something that is missing or was not applied is only ever said with the runs.
                if (runs is null)
                    throw new InvalidOperationException("The runs of the right were not read.");
                var action = (isActive ??= await IsActiveAsync(right.RightId, ct).ConfigureAwait(false)) == true && !right.Closed
                    ? await FindAsync(right, expected, completions, runs.ActionRows, release, seal, ct).ConfigureAwait(false)
                    : new RenewalUsableAction(null, Code: RenewalStartCodes.NoUsableAction);
                var reads = new RenewalStartReads { RightId = right.RightId, Action = action, Runs = runs.Known };
                if (action.ActionId is { } id)
                {
                    reads = reads with
                    {
                        Resent = resentOf(id),
                        OfAction = runs.OfActions.GetValueOrDefault(id) ?? RenewalActionRuns.None,
                        Attempts = await ReadAttemptsAsync(id, right.RightId, slot.Period!.Value, slot.Fingerprint!, ct).ConfigureAwait(false),
                    };
                }

                decision = RenewalStartRules.Decide(slot, reads, now);
                return decision.Starts && await OfTheChoiceAsync(right.RightId, action.TypeCode!, ct).ConfigureAwait(false) is { } instead
                    ? instead with { Beside = decision.Beside }
                    : decision;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(RenewalCheckEvents.NotRead, "[RENEWAL-CHECK] What right {RightId} would start could not be decided ({Code}, {ExceptionType}).",
                    right.RightId, RenewalStartCodes.ReadUnavailable, ex.GetType().Name);

                // Once there is a decision only the close records are asked.
                return new RenewalStartDecision(RenewalStartKind.Wait, RenewalStartCodes.ReadUnavailable) { Beside = decision?.Beside, IsOfCloseRecords = decision is not null };
            }
        }
    }

    /// <summary>
    /// What is decided in place of a start because Tasks were left out when a completion Action of this type was recorded for the right, and the row of that choice is not known to be there:
    /// it is waited for, or, when a close record of the right is not trusted, a person is shown. Null: the start stands. Asked last, after the Action was read: the
    /// choice is kept by the close before its Action is made, so an Action that is there has its close record already.
    /// </summary>
    private async Task<RenewalStartDecision?> OfTheChoiceAsync(Guid rightId, string actionTypeCode, CancellationToken ct) =>
        await _runs.CloseChoiceToComeAsync(rightId, actionTypeCode, ct).ConfigureAwait(false) switch
        {
            TaskChoiceReadOutcome.None => null,
            TaskChoiceReadOutcome.Choice => new(RenewalStartKind.Wait, RenewalStartCodes.TaskChoiceWaiting),
            TaskChoiceReadOutcome.NotTrusted => new(RenewalStartKind.Show, RenewalStartCodes.TaskChoiceNotTrusted),
            _ => throw new InvalidOperationException("The close records are not whole."),
        };

    private static RenewalStartSlot SlotOf(RenewalCheckRight right, RenewalCheckRecord record, RenewalCheckSlot? planned) => new()
    {
        Slot = record.Key.Slot,
        Period = record.AskedPeriod,
        DueDate = record.AskedPeriod is null ? null : record.AskedDueDate ?? record.Abandoned?.Expected.DueDate,
        IsPlanned = (planned?.Plan.Expected ?? right.OfTheWhole)?.Status is not ExpectedRenewalStatus.CouldNotPlan && !right.HistoryUnreadable,
        Fingerprint = (record.Abandoned ?? planned?.Plan)?.Fingerprint,
        Results = record.Outcome.Results,
        NotChecked = record.NotChecked,
        IsAbandoned = record.Abandoned is not null,
        IsWithoutRecord = record.IsWithoutRecord,
        ForAPerson = record.ForAPerson,
        IsTakenOver = record.IsTakenOver,
        PlannedAgain = record.AskedPeriod is { } period && planned?.NewestAttempts.ContainsKey(period) == true,
        HeldPeriods = [.. right.HeldItems.Where(h => h.Slot == record.Key.Slot).Select(h => h.Period)],
        FamilyIsUnknown = right.FamilyIsUnknown,
    };

    private async Task<bool> IsActiveAsync(Guid rightId, CancellationToken ct)
    {
        var row = await _dataverse.RetrieveAsync(IpRenewalPeriodWriter.RightTable, rightId, [StateCode], ct).ConfigureAwait(false);
        return row.GetAttributeValue<OptionSetValue>(StateCode)?.Value is { } state ? state == Active : throw new InvalidOperationException("The right was answered without its state.");
    }

    // ── The Action ──

    /// <summary>The usable Action of the right for the slot and period of <paramref name="expected"/> among <paramref name="rows"/>, the Actions about the right as the check read them.</summary>
    internal async Task<RenewalUsableAction> FindAsync(
        RenewalCheckRight right, ExpectedRenewalResult expected, RenewalCheckCompletions completions, IReadOnlyList<Entity> rows, CompiledRuleIndex release, RenewalTaskSealCheck seal,
        CancellationToken ct)
    {
        var slots = RenewalCheckReader.SlotsOf(release);
        bool IsOfAnotherSlot(string? ruleKey) => ruleKey is not null && slots.TryGetValue(ruleKey, out var slot) && !string.Equals(slot, expected.Slot, StringComparison.Ordinal);

        IReadOnlySet<string> types;
        IReadOnlyList<Entity> asked;
        if (DecidingPeriod(right, expected, completions, IsOfAnotherSlot) is { } period)
        {
            if (completions.WithoutAction.ContainsKey(period))
                return None(RenewalOwnCodes.NoCompletionAction);
            if (completions.WithoutClaim.ContainsKey(period))
                return None(RenewalOwnCodes.NoPeriodClaim);
            var recorded = right.EndedPeriods.Any(r => r.Period == period) ? right.Completions.Where(a => a.Period == period && !IsOfAnotherSlot(a.Stamp.RuleKey)).ToList() : [];
            if (recorded.Exists(a => a.Status is null))
                return None(RenewalStartCodes.ReadUnavailable);
            var (stands, code) = await StandingAsync(right.RightId, [.. recorded.Where(a => MayBeRun(a.Status!.Value))], ct).ConfigureAwait(false);
            if (code is not null)
                return None(code);
            types = TypesOf(release, r => string.Equals(r.Document.Slot, expected.Slot, StringComparison.Ordinal));
            asked = [.. rows.Where(r => r.Id == stands)];
        }
        else
        {
            types = TypesOf(release, r => r.Document.RuleKey == expected.RuleKey).Where(ExpectedRenewal.Milestones.ContainsKey).ToHashSet(StringComparer.Ordinal);
            asked = rows;
        }

        var usable = new List<RenewalUsableAction>();
        foreach (var row in asked)
        {
            if (ActionOf(row, right.RightId, seal) is not { TypeCode: { } type, BaseDate: { } date } action || !types.Contains(type))
                continue;
            if (row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)?.Value is not { } status)
                return None(RenewalStartCodes.ReadUnavailable);
            if (!MayBeRun(status))
                continue;
            var check = await IpActionEntry.CheckBaseDateAsync(_dataverse, row.Id, row, type, right.RightId, date, ct).ConfigureAwait(false);
            if (check.Check == IpBaseDateCheck.Unavailable)
                return None(RenewalStartCodes.ReadUnavailable);

            // IP's own Action is on the right's date, or it is none. For any other the stored date of its milestone is asked.
            if (check.Check == IpBaseDateCheck.Matches
                || (check.Check == IpBaseDateCheck.NotIpAction && seal.Ask(row).Verified is not null && (!ExpectedRenewal.Milestones.TryGetValue(type, out var fact) || DateOf(right, fact) == date)))
                usable.Add(action);
        }

        return usable.Count == 1 ? usable[0] : None(usable.Count == 0 ? RenewalStartCodes.NoUsableAction : RenewalStartCodes.SeveralActions);
    }

    private static bool MayBeRun(int status) => StatusesThatMayBeRun.Contains(status);

    private static RenewalUsableAction None(string code) => new(null, Code: code, IsFault: code == RenewalStartCodes.ReadUnavailable);

    /// <summary>
    /// The latest period of the slot before the expected one that has a completion Action or a claim, that a rule raised, or of which the check found that its claim is not there; null when none
    /// is. Not a period inside a payment for several, and not one that a reinstatement left behind.
    /// </summary>
    private static int? DecidingPeriod(RenewalCheckRight right, ExpectedRenewalResult expected, RenewalCheckCompletions completions, Func<string?, bool> isOfAnotherSlot)
    {
        var rules = right.OwnRows.ToLookup(r => r.Period, r => r.RuleKey);
        return right.Completions.Select(a => (a.Period, RuleKey: (string?)a.Stamp.RuleKey))
            .Concat(right.Claims.Select(c => (Period: c.Key, RuleKey: (string?)c.Value.Stamp.RuleKey)))
            .Concat(rules.SelectMany(r => r.Where(key => key is not null).Select(key => (Period: r.Key, RuleKey: key))))
            .Concat(completions.WithoutClaim.Keys.Select(p => (Period: p, RuleKey: rules[p].FirstOrDefault())))
            .Where(p => p.Period < expected.Period && (p.Period > (right.SkippedThroughPeriod ?? 0) || rules.Contains(p.Period)) && !right.IsInAnEndedBlock(p.Period) && !isOfAnotherSlot(p.RuleKey))
            .Max(p => (int?)p.Period);
    }

    /// <summary>Which of the completion Actions of one period stands: the one that was not corrected. Otherwise why none does.</summary>
    private async Task<(Guid? Id, string? Code)> StandingAsync(Guid rightId, IReadOnlyList<RenewalCompletionAction> recorded, CancellationToken ct)
    {
        var answers = await _corrected.JudgeAsync(
            [.. recorded.Select(a => new RecordedAction(a.Id, rightId, a.TypeCode, a.Key, a.Stamp.RuleKey,
                int.TryParse(a.Stamp.RuleVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version : null, a.Stamp.ReleaseId))], ct).ConfigureAwait(false);
        if (answers.Values.Any(a => a.State == ActionCorrectionState.NotRead))
            return (null, RenewalStartCodes.ReadUnavailable);
        var standing = answers.Where(a => a.Value.State == ActionCorrectionState.NotCorrected).Select(a => a.Key).ToList();
        return standing.Count == 1 && answers.Values.All(a => a.State != ActionCorrectionState.CannotTell) ? (standing[0], null)
            : (null, recorded.Count > 1 ? RenewalStartCodes.SeveralActions : RenewalStartCodes.NoUsableAction);
    }

    /// <summary>The Action a row is, by what may be trusted of it: the sealed values of an engine Action, or the values of IP's own at an id of this right. Null for any other row.</summary>
    private static RenewalUsableAction? ActionOf(Entity row, Guid rightId, RenewalTaskSealCheck seal)
    {
        var answer = seal.Ask(row);
        if (answer.Verified is { } own)
        {
            return own is { MemberKey: null } && own.RightId == rightId
                ? new RenewalUsableAction(row.Id, own.TypeCode, own.BaseDate is { } sealedDate ? LocalDate.FromDateOnly(sealedDate) : null)
                : null;
        }

        return answer.AppCreated && IpCreatingActionWriter.IsActionOfRight(row.Id, rightId) && row.GetAttributeValue<EntityReference>(EngineEventRegardingLock.RightColumn)?.Id == rightId
            ? new RenewalUsableAction(row.Id, row.GetAttributeValue<string>(EngineEventRegardingLock.TypeCodeColumn), IpCreatingActionBaseDate.DateOf(row, EngineEventColumns.BaseDate))
            : null;
    }

    private static LocalDate? DateOf(RenewalCheckRight right, string fact) => right.AskedWith?.Facts.TryGet(fact, out var value) == true ? value.Date : null;

    private static HashSet<string> TypesOf(CompiledRuleIndex release, Func<CompiledRule, bool> which) => release.Content.Rules
        .Where(r => r.Document.RuleType == RuleType.CycleSchedule && which(r)).Select(r => r.Document.Match.Trigger).OfType<ActionTypeTrigger>().SelectMany(t => t.Codes).ToHashSet(StringComparer.Ordinal);

    // ── The attempts ──

    /// <summary>The runs at the computed ids of attempts 1 to 9 of the period with today's inputs, in one read. A row that is not this application's own run of the pass is in the answer too.</summary>
    internal async Task<IReadOnlyList<RenewalAttemptRun>> ReadAttemptsAsync(Guid actionId, Guid rightId, int period, string fingerprint, CancellationToken ct)
    {
        var keys = Enumerable.Range(1, RenewalCheckPassKey.MaxAttempt).Select(n => RenewalCheckPassKey.Of(RenewalInputsFingerprint.PlannerNumber, period, fingerprint, n)).OfType<RenewalCheckPassKey>()
            .ToDictionary(k => RunRecorder.RunIdFor(actionId, rightId, k.ToString()));
        return [.. (await _runs.ReadRunsAsync(keys.Keys, ct).ConfigureAwait(false)).Select(r => (r.Run, Key: keys[r.RowId])).OrderBy(r => r.Key.Attempt)
            .Select(r => new RenewalAttemptRun(
                r.Key.Attempt, RunRecorder.IsTrustedRunOf(r.Run, actionId, rightId, r.Key.ToString()),
                RenewalAttemptRules.AppliedNothing(r.Run, actionId, rightId, r.Key) || RenewalAttemptRules.EndedForTheFamily(r.Run, actionId, rightId, r.Key)))];
    }
}
