using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;

internal sealed partial class RenewalCheckReader
{
    /// <summary>
    /// The runs of one right that was read, and what they say about its Tasks (task 405l). A run is found from an Action (<see cref="RunRecorder.FindRunsOfActionAsync"/>: the
    /// source Actions of the right's Tasks, and the right's Actions of a type that a renewal rule answers) or by the id a Task records. It counts only when it is trusted
    /// (<see cref="RunRecorder.IsTrustedRunOf"/>); whatever led to it is no evidence.
    /// </summary>
    /// <remarks>
    /// <para>The right of a Task that is not verified comes from a trusted run that names the Task's id, or holds its key in its stored plan, whichever right that run is of. The Task's own
    /// stamps never give it.</para>
    /// <para>Limit: a run whose Action is gone is found only from a Task that records it. With every such Task gone too, nothing stored leads from the right to the run.</para>
    /// </remarks>
    /// <param name="right">The right, as <see cref="ReadRightsAsync"/> gave it.</param>
    /// <param name="release">The release it was read with.</param>
    /// <param name="seal">The tick's seal check.</param>
    /// <param name="ct">The caller's cancellation, which is thrown. Every other fault is an answer with a code.</param>
    internal async Task<RenewalCheckRuns> ReadRunsAsync(RenewalCheckRight right, CompiledRuleIndex release, RenewalTaskSealCheck seal, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(right);
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(seal);
        try
        {
            var slots = SlotsOf(release);
            var (states, ofActions, actionRows) = await TrustedRunsAsync(right, release, ct).ConfigureAwait(false);
            var evidence = new List<RenewalRunEvidence>();
            var known = new List<RenewalKnownRun>();
            var named = new Dictionary<Guid, RenewalPlannedTask>();
            var rightOf = new Dictionary<Guid, Guid>();
            var dates = new Dictionary<(int Period, string Member), LocalDate>();
            foreach (var (run, state, isAnswered) in states)
            {
                var plan = EvaluateActionJobHandler.StoredPlanOf(state);
                foreach (var task in right.Tasks.Where(t => t.IsUnverified && Names(state, plan, t)))
                    rightOf.TryAdd(task.Row.Id, state.RightId);
                if (state.RightId != right.RightId)
                    continue;

                if (EvidenceOf(run, state, plan, slots, named) is not { } of)
                {
                    _logger.LogWarning(RenewalCheckEvents.NotRead, "[RENEWAL-CHECK] Run {RunId} of right {RightId} does not hold what it did ({Code}).", state.RunId, right.RightId, RenewalReadCodes.RunIncomplete);
                    return RenewalCheckRuns.NotRead(RenewalReadCodes.RunIncomplete);
                }

                AddDates(plan, dates);
                known.Add(KnownOf(state, plan, of));
                if (!isAnswered)
                    continue; // Its Action is one no renewal rule answers: the comparison is not told of it.
                if (of is { Periods.Count: 0, InProgress: false, RefusalCode: null })
                    continue; // It finished and planned no renewal: it says nothing here.
                evidence.Add(of);
            }

            return new RenewalCheckRuns
            {
                Runs = evidence,
                Known = known,
                OfActions = ofActions,
                ActionRows = actionRows,
                Tasks = await TasksByIdAsync(right, named, seal, slots, ct).ConfigureAwait(false),
                RightOfUnverified = rightOf,
                PlannedAs = named,
                PlannedDates = dates,
            };
        }
        catch (Exception ex) when (!IsCancelled(ex, ct))
        {
            _logger.LogWarning(RenewalCheckEvents.NotRead, "[RENEWAL-CHECK] The runs of right {RightId} could not be read ({Code}, {ExceptionType}).",
                right.RightId, RenewalReadCodes.RunsUnavailable, ex.GetType().Name);
            return RenewalCheckRuns.NotRead(RenewalReadCodes.RunsUnavailable);
        }
    }

    /// <summary>
    /// The trusted evaluation runs that the right's Actions and Tasks lead to, each once, in the order they were evaluated. One a Task records may be another right's. A
    /// closure, a confirmation, a docket candidate and what a person left out have run rows of their own, which plan nothing. <c>IsAnswered</c>: the run is of one of the Actions that lead
    /// to what the comparison is told, and not only of a completion Action with a failed run. Beside them, for each Action that was asked, how many run rows it has and whether one of them is
    /// not to be trusted; and the rows of the right's Actions.
    /// </summary>
    private async Task<(IReadOnlyList<(StoredRun Run, RulesRunState State, bool IsAnswered)> Runs, IReadOnlyDictionary<Guid, RenewalActionRuns> OfActions, IReadOnlyList<Entity> ActionRows)>
        TrustedRunsAsync(RenewalCheckRight right, CompiledRuleIndex release, CancellationToken ct)
    {
        var found = new Dictionary<Guid, StoredRun>();
        var ofActions = new Dictionary<Guid, RenewalActionRuns>();
        var rows = await ReadEventsAsync(ActionsOf(right.RightId, release), ct).ConfigureAwait(false);
        var actions = right.Tasks.Select(t => t.SourceActionId).OfType<Guid>().Concat(rows.Select(a => a.Id)).ToHashSet();
        foreach (var action in actions)
            await AddRunsOfAsync(action).ConfigureAwait(false);

        foreach (var id in right.Tasks.Select(t => t.RunId).OfType<Guid>().Distinct().Where(id => !found.ContainsKey(id)))
        {
            try
            {
                if (await _runs.ReadAsync(id, ct).ConfigureAwait(false) is { } run)
                    found[id] = run;
            }
            catch (RulesRunRefusedException)
            {
                // A row at that id that this application did not write alone is no run of its own.
            }
        }

        var answered = found.Keys.ToHashSet();
        foreach (var action in right.ActionsWithFailedRun.Where(a => !actions.Contains(a)).Order())
            await AddRunsOfAsync(action).ConfigureAwait(false);

        return ([.. found.Where(r => IsEvaluation(r.Key, r.Value)).Select(r => (r.Value, r.Value.State!, answered.Contains(r.Key)))
            .OrderBy(r => r.Item2.EvaluatedAt, StringComparer.Ordinal).ThenBy(r => r.Item2.RunId)], ofActions, rows);

        async Task AddRunsOfAsync(Guid action)
        {
            var runs = await RunsOfAsync(action, ct).ConfigureAwait(false);
            ofActions[action] = new RenewalActionRuns(runs.Count, runs.Any(r => !IsOwn(r)));
            foreach (var run in runs)
                found[run.RowId] = run.Run;
        }
    }

    private async Task<IReadOnlyList<FoundRun>> RunsOfAsync(Guid action, CancellationToken ct)
    {
        var runs = await _runs.FindRunsOfActionAsync(action, ct).ConfigureAwait(false);
        return runs.Count <= RunRecorder.MaxRunsOfAction ? runs : throw new InvalidOperationException("An Action has more runs than one read gives.");
    }

    /// <summary>The row holds a trusted evaluation run, and not a closure, a confirmation, a docket candidate or what a person left out (task 408b-2).</summary>
    private static bool IsEvaluation(Guid rowId, StoredRun run) =>
        run.State is { Confirmation: null, Closure: null, Candidate: null, TaskChoice: null, CloseChoice: null } state && state.RunId == rowId
        && RunRecorder.IsTrustedRunOf(run, state.ActionEventId, state.RightId, state.PassKey);

    /// <summary>
    /// The row is this application's own and not marked: an evaluation at the id of its own pass, a closure, a confirmation, a docket candidate, or a stored choice of the Tasks a person
    /// left out that the recorder accepts (<see cref="RunRecorder.TrustedTaskChoiceOf"/>). A close-choice row names no source Action, so no read by an Action gives one.
    /// </summary>
    private static bool IsOwn(FoundRun row) =>
        IsEvaluation(row.RowId, row.Run)
        || (row.Run is { IsIntact: true, IsMarkedTampered: false, State: { } state }
            && (state.Confirmation is not null || state.Closure is not null || state.Candidate is not null || RunRecorder.TrustedTaskChoiceOf(row.RowId, state) is not null));

    /// <summary>The Actions about the right, by either link, of a type that a renewal rule of <paramref name="release"/> answers. A filter only: an Action found here leads to its runs and
    /// proves nothing.</summary>
    private static FilterExpression ActionsOf(Guid rightId, CompiledRuleIndex release)
    {
        var filter = new FilterExpression(LogicalOperator.And);
        filter.AddCondition(EngineEventRegardingLock.TypeCodeColumn, ConditionOperator.In, AnsweredTypes(release) is { Count: > 0 } types ? [.. types] : [string.Empty]);
        var about = new FilterExpression(LogicalOperator.Or);
        about.AddCondition(EngineEventColumns.EngineRight, ConditionOperator.Equal, rightId);
        about.AddCondition(EngineEventRegardingLock.RightColumn, ConditionOperator.Equal, rightId);
        filter.AddFilter(about);
        return filter;
    }

    /// <summary>The Action types that a renewal rule of <paramref name="release"/> answers.</summary>
    private static IReadOnlySet<string> AnsweredTypes(CompiledRuleIndex release) => new SortedSet<string>(
        release.Content.Rules.Where(r => r.Document.RuleType == RuleType.CycleSchedule).Select(r => r.Document.Match.Trigger).OfType<ActionTypeTrigger>().SelectMany(t => t.Codes),
        StringComparer.Ordinal);

    /// <summary>The trusted run names the Task: by its id among what it applied or found, or by its key in the plan it stored.</summary>
    private static bool Names(RulesRunState state, OutcomePlan? plan, RenewalCheckTask task) =>
        state.Execution?.Intents?.Any(o => o.EventId == task.Row.Id && IsThere(o)) == true
        || (task.IntentKey is { } key && plan?.Intents.Any(i => string.Equals(i.IntentId, key, StringComparison.Ordinal)) == true);

    private static bool IsThere(IntentOutcome outcome) => outcome.State is nameof(IntentState.Applied) or nameof(IntentState.AlreadyApplied);

    /// <summary>
    /// What one trusted run of the right says, for the periods it planned; the Tasks it names are added to <paramref name="named"/>. Null when it planned renewal periods and
    /// its stored plan or its list of outcomes is not whole.
    /// </summary>
    private static RenewalRunEvidence? EvidenceOf(
        StoredRun run, RulesRunState state, OutcomePlan? plan, IReadOnlyDictionary<string, string> slots, Dictionary<Guid, RenewalPlannedTask> named)
    {
        var recorded = state.RenewalInputs?.Periods ?? [];
        var inProgress = state.Status == RulesRunStatus.InProgress;
        var refusal = inProgress ? null : state.Status == RulesRunStatus.Failed
            ? state.ErrorCode ?? state.Execution?.Code ?? nameof(RulesRunStatus.Failed)
            : state.Execution is { State: EvaluateActionJobHandler.SkippedExecution or nameof(PlanExecutionState.NotExecuted) } none ? none.Code ?? none.State : null;

        var outcomes = state.Execution?.Intents ?? [];
        var parts = plan?.Intents.Select(i => (Intent: i, Period: RenewalTaskMember.PeriodOf(i))).Where(i => i.Period is not null)
            .Select(i => (i.Intent, Period: i.Period!.Value, Slot: SlotOf(i.Intent.Rule.RuleKey, i.Period.Value))).Where(i => i.Slot is not null).ToList() ?? [];
        if ((plan is null && outcomes.Count > 0 && (recorded.Count > 0 || outcomes.Any(o => o.Kind == nameof(IntentKind.RaiseRenewal))))
            || (state.Execution is { IntentsTruncated: true } && parts.Exists(p => outcomes.All(o => o.IntentId != p.Intent.IntentId))))
        {
            return null;
        }

        var periods = new Dictionary<(string Slot, int Period), RenewalRunPeriod>();
        foreach (var key in recorded.Select(p => (p.Slot, p.Period)).Concat(parts.Select(p => (Slot: p.Slot!, p.Period))).Distinct())
        {
            string? notApplied = null, notRaised = null, refused = null;
            var created = new HashSet<string>(StringComparer.Ordinal);
            // The period's row first: when it was refused, nothing else of the period was tried.
            foreach (var part in parts.Where(p => p.Slot == key.Slot && p.Period == key.Period).OrderBy(p => p.Intent is RaiseRenewalIntent ? 0 : 1))
            {
                var member = part.Intent is RaiseRenewalIntent ? RenewalMembers.Row : MemberOf(part.Intent.MemberKey)!.Value.Member;
                foreach (var outcome in outcomes.Where(o => string.Equals(o.IntentId, part.Intent.IntentId, StringComparison.Ordinal)))
                {
                    if (outcome.State == nameof(IntentState.Applied))
                        created.Add(member);
                    else if (outcome.State is not (nameof(IntentState.AlreadyApplied) or nameof(IntentState.NotChosen)))
                    {
                        notApplied ??= outcome.Code ?? outcome.State;
                        if (outcome.State is not (nameof(IntentState.AwaitingConfirmation) or nameof(IntentState.Drafted) or nameof(IntentState.ReviewItem)))
                            refused ??= outcome.Code ?? outcome.State;
                    }
                    else if (part.Intent is RaiseRenewalIntent && outcome is { State: nameof(IntentState.NotChosen), Code: not ExecutorCodes.NotInThisPass })
                        notRaised ??= outcome.Code;
                    if (IsThere(outcome) && outcome.EventId is { } task && part.Intent is CreateTaskIntent)
                        named[task] = new RenewalPlannedTask(key.Slot, key.Period, member, part.Intent.Rule.RuleKey);
                }
            }

            periods[key] = new RenewalRunPeriod(inProgress ? null : refusal ?? notApplied, created)
            {
                NotRaised = inProgress ? null : notRaised,
                Refused = inProgress ? null : refusal ?? refused,
            };
        }

        // A plan that is known and has no renewal says nothing about one, whatever became of the run.
        var speaks = periods.Count > 0 || plan is null;
        return new RenewalRunEvidence(
            state.RunId, state.EvaluatedAt ?? string.Empty, inProgress && speaks, run.ModifiedOn is { } written ? EngineSealStart.Utc(written) : null,
            periods.Count == 0 && speaks ? refusal : null, periods);

        string? SlotOf(string ruleKey, int period) =>
            recorded.FirstOrDefault(p => p.Period == period && string.Equals(p.RuleKey, ruleKey, StringComparison.Ordinal))?.Slot ?? slots.GetValueOrDefault(ruleKey);
    }

    /// <summary>The dates of the periods <paramref name="plan"/> raises, one for each term a period covers. The runs come in the order they were evaluated, so the newest one stands.</summary>
    private static void AddDates(OutcomePlan? plan, Dictionary<(int Period, string Member), LocalDate> dates)
    {
        foreach (var raise in plan?.Intents.OfType<RaiseRenewalIntent>() ?? [])
        {
            for (var term = raise.PeriodNumber; term <= (raise.ThroughPeriodNumber ?? raise.PeriodNumber); term++)
            {
                dates[(term, RenewalMembers.Due)] = raise.DueDate;
                if (raise.GraceEnd is { } grace)
                    dates[(term, RenewalMembers.Grace)] = grace;
                if (raise.InstructionDeadline is { } instruction)
                    dates[(term, RenewalMembers.Instruction)] = instruction;
            }
        }
    }

    /// <summary>
    /// The run as the look for failed runs takes it. A period of a run that failed or is in progress is not applied, and neither is one of a check pass that was not current: it applied
    /// nothing, so an earlier run of the Action still stands as it ended.
    /// </summary>
    private static RenewalKnownRun KnownOf(RulesRunState state, OutcomePlan? plan, RenewalRunEvidence of)
    {
        var failed = state.Status == RulesRunStatus.Failed ? state.ErrorCode ?? state.Execution?.Code ?? nameof(RulesRunStatus.Failed) : null;
        var applied = failed is null && state.Status != RulesRunStatus.InProgress
            && state.Execution is not { State: EvaluateActionJobHandler.SkippedExecution or nameof(PlanExecutionState.NotExecuted) }
            && state.Execution is not { State: EvaluateActionJobHandler.NothingToExecute, Code: EvaluateActionJobHandler.CheckPassNotCurrentCode };
        return new RenewalKnownRun(state.ActionEventId, of.StartedAt, of.LastWrittenAt, failed, applied, plan is not null || of.Periods.Count > 0,
            of.Periods.ToDictionary(p => p.Key, p => applied && p.Value.RefusalCode is null))
        {
            State = state,
            Evidence = of,
        };
    }

    /// <summary>The Tasks of <paramref name="named"/> that are not among the right's own, read by their id. One that is gone is not in the answer.</summary>
    private async Task<IReadOnlyList<RenewalCheckTask>> TasksByIdAsync(
        RenewalCheckRight right, IReadOnlyDictionary<Guid, RenewalPlannedTask> named, RenewalTaskSealCheck seal, IReadOnlyDictionary<string, string> slots, CancellationToken ct)
    {
        var known = right.Tasks.Select(t => t.Row.Id).ToHashSet();
        var tasks = new List<RenewalCheckTask>();
        foreach (var ids in named.Keys.Where(id => !known.Contains(id)).Order().Chunk(MaxRights))
        {
            var filter = new FilterExpression(LogicalOperator.And);
            filter.AddCondition(EventIdColumn, ConditionOperator.In, [.. ids.Cast<object>()]);
            tasks.AddRange((await ReadEventsAsync(filter, ct).ConfigureAwait(false)).Select(row => TaskOf(row, seal, slots, named[row.Id])).OfType<RenewalCheckTask>());
        }

        return tasks;
    }
}
