using System.Globalization;
using NodaTime;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Services.Rules.Execution.Core;

/// <summary>
/// A renewal period's Task that is still held for a person when an evaluation plans the period again (spaarke-rules-engine-r1 task 405n, slices 2e and 2g; uac-r2):
/// it is updated in place and stays held, or it is shown. There is never a second item for it, and the engine never closes one. One way for every evaluation: an
/// ordinary run and a check pass come through <see cref="HeldItemAsync"/> alike. Only a check pass shows items whose Task it did not plan.
/// </summary>
internal sealed partial class PlanExecutor
{
    /// <summary>What an evaluation does with one held item of the Task it plans.</summary>
    private enum HeldItemVerdict
    {
        /// <summary>It is of this run already: an earlier delivery made or updated it.</summary>
        OfThisRun,

        /// <summary>It was planned from the same things as this plan: there is nothing to update.</summary>
        Current,

        /// <summary>It was planned from other things: it is planned again in place.</summary>
        OutOfDate,

        /// <summary>It is of a later version of the rule than this plan.</summary>
        OfANewerVersion,

        /// <summary>It is out of date, and not the engine's to update.</summary>
        NotOurs,
    }

    private readonly record struct JudgedItem(HeldPeriodItem Item, HeldItemVerdict Verdict, TaskEffect? Old);

    /// <summary>The held item that <see cref="BeforePeriodTaskAsync"/> is asked for, and the side chosen for its period (null: the plan has no alternatives).</summary>
    private readonly record struct HeldUpdate(Guid ItemId, PeriodChoice? Choice);

    /// <summary>
    /// What becomes of <paramref name="task"/> when the period has a held item for it; null: it has none, and the Task goes the ordinary way. Every item that is
    /// left out of date is added to <paramref name="reviews"/>.
    /// </summary>
    /// <remarks>
    /// <para><b>Which items.</b> Those of the Task's member whose rule is one of the slot's (<see cref="SlotOf"/>), under any key and of any source Action of the right.
    /// An item of another rule for which the plan holds a Task of the same member is left to that Task's own turn: two rules of one slot may use one member on
    /// purpose, and each has its Task.</para>
    /// <para><b>Which one decides.</b> An item of a later rule version decides alone. Else this run's own, then one that is not out of date, then the one to update, of the
    /// highest version when there are several. The others are shown.</para>
    /// <para><b>An item that is up to date</b>, this run's own or another's, is left as it is and answers for its Task, unless the period has its Task: then that Task
    /// answers, and a person is shown the item (<see cref="UpToDateItemAsync"/>; slice 2i).</para>
    /// <para><b>An item that a person closed</b> without confirming it is no outcome of the period, but it keeps its key. When it has the plan's own key, no Task can be
    /// created for that key, so the period is shown as blocked by it, whatever the item was planned from, and never answered as "already applied" (uac-r2,
    /// 2026-12-24). Only when the period has its Task under another key does that Task answer.</para>
    /// <para><b>A standing abandonment</b> is an outcome here when <see cref="EndedForHeldItem"/> says so: then an open item is left, and shown as no longer needed, and a
    /// closed one blocks nothing. When the open side of the period's two alternatives runs, a held item is judged and updated like any other.</para>
    /// </remarks>
    private async Task<IntentRun?> HeldItemAsync(
        PlanExecutionRequest request, EngineRunRoute route, CreateTaskIntent task, ContentGate gate, RenewalRightGuard.Session renewals, int period,
        IpRenewalPeriodRowState row, PeriodChoice? choice, List<RunDiagnostic> reviews, CancellationToken ct)
    {
        List<JudgedItem> open = [];
        HeldPeriodItem? closed = null;
        PeriodTaskLookup there = default;
        try
        {
            foreach (var item in await _periodTasks.FindHeldAsync(request, SlotOf(request, task, period), ct).ConfigureAwait(false))
            {
                if (!string.Equals(item.Own.MemberKey, task.MemberKey, StringComparison.Ordinal) || HasItsOwnTurn(request, task, item.Own))
                    continue;
                if (item.IsOpen)
                    open.Add(await JudgeAsync(request, task, period, item, ct).ConfigureAwait(false));
                else if (string.Equals(item.Own.IntentKey, task.IntentId, StringComparison.Ordinal))
                    closed = item;
            }

            if (open.Count == 0 && closed is not null)
                there = await _periodTasks.FindAsync(request, task, closed.Value.Own.EventId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-EXEC] run {RunId}: the held items of intent {IntentId} could not be read ({ExceptionType}); nothing written.",
                request.RunId, task.IntentId, ex.GetType().Name);
            return NotNow(request, task, gate, ExecutorCodes.PeriodTasksUnread);
        }

        if (open.Count == 0 && closed is null)
            return null;
        if (EndedForHeldItem(request, task.Rule.RuleKey, PeriodOf(task.MemberKey)!, choice, row) is { } ended)
            return (false, Outcome(task, gate, IntentState.NotChosen, ended));
        if (open.Count == 0)
            return EndOf(request, task, gate, (null, null, there)) ?? Left(request, task, gate, closed!.Value, ExecutorCodes.PeriodBlockedByClosedItem, reviews);

        var newer = open.Where(i => i.Verdict == HeldItemVerdict.OfANewerVersion).ToList();
        if (newer.Count > 0)
            return newer.Select(i => Left(request, task, gate, i.Item, ExecutorCodes.HeldItemNewerVersion, reviews)).ToList()[0];

        var chosen = open.OrderBy(i => i.Verdict).ThenByDescending(i => VersionOf(i.Item.Own)).First();
        foreach (var other in open.Where(i => i.Item.Own.EventId != chosen.Item.Own.EventId && i.Verdict is HeldItemVerdict.OutOfDate or HeldItemVerdict.NotOurs))
            reviews.Add(Shown(other.Item.Own, ExecutorCodes.HeldItemNotUpdated));

        return chosen.Verdict switch
        {
            HeldItemVerdict.OfThisRun => await UpToDateItemAsync(request, task, gate, chosen.Item, StateOf(chosen.Item), reviews, ct).ConfigureAwait(false),
            HeldItemVerdict.Current => await UpToDateItemAsync(request, task, gate, chosen.Item, IntentState.AlreadyApplied, reviews, ct).ConfigureAwait(false),
            HeldItemVerdict.OutOfDate => await UpdateHeldItemAsync(request, route, task, gate, chosen, renewals, period, choice, reviews, ct).ConfigureAwait(false),
            _ => Left(request, task, gate, chosen.Item, ExecutorCodes.HeldItemNotUpdated, reviews),
        };
    }

    /// <summary>
    /// The Task of an item that is not out of date: <paramref name="state"/> with the item's id, or, when the period has its Task beside the item, what that Task
    /// answers (<see cref="EndBesideItem"/>). Nothing is written.
    /// </summary>
    private async Task<IntentRun> UpToDateItemAsync(
        PlanExecutionRequest request, CreateTaskIntent task, ContentGate gate, HeldPeriodItem item, IntentState state, List<RunDiagnostic> reviews, CancellationToken ct)
    {
        PeriodTaskLookup there;
        try
        {
            there = await _periodTasks.FindAsync(request, task, item.Own.EventId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-EXEC] run {RunId}: the period's Tasks could not be read beside held item {EventId} ({ExceptionType}); nothing written.",
                request.RunId, item.Own.EventId, ex.GetType().Name);
            return NotNow(request, task, gate, ExecutorCodes.PeriodTasksUnread);
        }

        return EndBesideItem(request, task, gate, item, (null, null, there), reviews) ?? (false, Outcome(task, gate, state, null, item.Own.EventId));
    }

    /// <summary>
    /// <see cref="EndOf"/> for a Task that has an open held item. When it ends because of a Task of the period, the item stays beside that Task (uac-r2, 2026-12-24)
    /// and a person is shown the item, with the code a confirmation of it would answer.
    /// </summary>
    private static IntentRun? EndBesideItem(
        PlanExecutionRequest request, CreateTaskIntent task, ContentGate gate, HeldPeriodItem item, (string? Code, string? NotCreated, PeriodTaskLookup Found) before,
        List<RunDiagnostic> reviews)
    {
        if (EndOf(request, task, gate, before) is not { } done)
            return null;
        if ((before.Found.ExistingId ?? before.Found.OtherTypeId) is not null)
            reviews.Add(Shown(item.Own, RenewalItemCodes.PeriodTaskExists));
        else if (before.Found.UnprovenId is not null)
            reviews.Add(Shown(item.Own, RenewalItemCodes.PeriodTaskUnproven));
        return done;
    }

    /// <summary>
    /// THE one place that says whether a period has an outcome for its held items, and with which code; null: it has none, and an item is judged like any other
    /// (uac-r2, 2026-12-24). A period that is finished, or whose row says nothing that can be used, answers by its row (<see cref="CodeOf(IpRenewalPeriodRowState)"/>).
    /// </summary>
    /// <remarks>
    /// <b>A standing abandonment, for a plan with the period's two alternatives,</b> follows from the side <see cref="ChooseSideAsync"/> chose at this delivery, not from
    /// the row a second time. IP confirmed it (<see cref="ExecutorCodes.PeriodAbandoned"/>, and <see cref="ExecutorCodes.PeriodOpenSideKept"/>): an outcome. IP did not
    /// confirm it, or nobody asked (<see cref="ExecutorCodes.PeriodNotConfirmed"/>, <see cref="ExecutorCodes.PeriodHeldBySwitch"/>): the open side runs, so it is none. A
    /// plan without alternatives has no choice, and the row answers.
    /// </remarks>
    private static string? EndedForHeldItem(PlanExecutionRequest request, string ruleKey, string period, PeriodChoice? choice, IpRenewalPeriodRowState row) =>
        row != IpRenewalPeriodRowState.StandingAbandoned && CodeOf(row) is { } ended ? ended
        : choice?.Code is ExecutorCodes.PeriodAbandoned or ExecutorCodes.PeriodOpenSideKept ? ExecutorCodes.PeriodStandingAbandoned
        : CarriesAlternatives(request.Plan, ruleKey, period) ? null
        : CodeOf(row);

    /// <summary>
    /// The period of <paramref name="task"/> with the rules of its slot: a check pass names them; any other run has them in what it recorded about its own plan
    /// (<see cref="PlanExecutionRequest.RenewalInputs"/>), and without that only the Task's own rule counts.
    /// </summary>
    private static RenewalCheckPeriod SlotOf(PlanExecutionRequest request, CreateTaskIntent task, int period)
    {
        if (request.CheckPeriod is { } check)
            return check;
        var periods = request.RenewalInputs?.Periods.Where(p => p.Period == period).ToList() ?? [];
        var slot = periods.Find(p => string.Equals(p.RuleKey, task.Rule.RuleKey, StringComparison.Ordinal))?.Slot;
        return new RenewalCheckPeriod(PeriodOf(task.MemberKey)!,
            [task.Rule.RuleKey, .. periods.Where(p => slot is not null && string.Equals(p.Slot, slot, StringComparison.Ordinal)).Select(p => p.RuleKey)]);
    }

    /// <summary>Whether <paramref name="item"/> is of another rule than <paramref name="task"/>'s and the plan holds that rule's Task for the same member.</summary>
    private static bool HasItsOwnTurn(PlanExecutionRequest request, CreateTaskIntent task, VerifiedEngineRow item) =>
        !string.Equals(item.RuleKey, task.Rule.RuleKey, StringComparison.Ordinal)
        && request.Plan.Intents.OfType<CreateTaskIntent>().Any(i =>
            string.Equals(i.Rule.RuleKey, item.RuleKey, StringComparison.Ordinal) && string.Equals(i.MemberKey, item.MemberKey, StringComparison.Ordinal));

    /// <summary>
    /// What <paramref name="item"/> is to this plan. The item names its run, and that run's stored plan says what the item was planned from, its Task type and its
    /// old dates; a run that cannot be believed leaves all of them unknown. The run may be another Action's of the same right, and so may the item
    /// (<see cref="RunRecorder.ReadPlanOfItemAsync"/>). A read that faults is thrown.
    /// </summary>
    private async Task<JudgedItem> JudgeAsync(PlanExecutionRequest request, CreateTaskIntent task, int period, HeldPeriodItem item, CancellationToken ct)
    {
        var own = item.Own;
        if (string.Equals(item.RunId, request.RunId.ToString("D"), StringComparison.OrdinalIgnoreCase))
            return new JudgedItem(item, HeldItemVerdict.OfThisRun, null);

        var sameRule = string.Equals(own.RuleKey, task.Rule.RuleKey, StringComparison.Ordinal);
        var version = VersionOf(own);
        if (sameRule && version > task.Rule.Version)
            return new JudgedItem(item, HeldItemVerdict.OfANewerVersion, null);
        if (!sameRule || version is null)
            return new JudgedItem(item, HeldItemVerdict.NotOurs, null);

        var stored = await _runs.ReadPlanOfItemAsync(own, request.RightId, checkedAction: request.ActionEventId, ct).ConfigureAwait(false);
        if (version == task.Rule.Version && RenewalInputsReader.SamePlannedFrom(stored.Run?.RenewalInputs, request.RenewalInputs, own.RuleKey, period))
            return new JudgedItem(item, HeldItemVerdict.Current, null);
        return stored.Plan is { } plan && own.SourceActionId is { } source && EngineTaskOrigin.RenewalIntentOf(plan, own, source) is { } old
               && string.Equals(old.TypeCode, task.TypeCode, StringComparison.Ordinal)
            ? new JudgedItem(item, HeldItemVerdict.OutOfDate, CreateTaskHandler.EffectOf(old))
            : new JudgedItem(item, HeldItemVerdict.NotOurs, null);
    }

    /// <summary>
    /// Plans one held item again: a pass that reads the item's version under the lease, the same last steps as before a create (<see cref="BeforePeriodTaskAsync"/>),
    /// then the one conditional write (<see cref="EngineEventWriter.PlanHeldItemAgainAsync"/>). An item that changed since is retried, and judged again then.
    /// </summary>
    /// <remarks>
    /// <b>Only from a plan of now, in both positions of the renewal switch</b> (uac-r2, 2026-12-24). The write replaces dates that another plan gave, so the facts
    /// read in this pass, under the lease, must equal what this run's plan was made from; else an older plan that is delivered again would put its dates over newer
    /// ones. Anything but "equal" leaves the item and shows it with its code, and nothing is created beside it. A read that faulted is retried while the switch is on;
    /// while it is off it delays nothing, as everywhere, so the item is shown and the next evaluation looks again. A Task with no open item is created as before.
    /// And only from a plan of the running planner (<see cref="RenewalInputsReader.PlannerOf"/>): equal facts under another planner are not an equal plan, so another
    /// planner's run, delivered again, leaves the item and shows it.
    /// </remarks>
    private async Task<IntentRun> UpdateHeldItemAsync(
        PlanExecutionRequest request, EngineRunRoute route, CreateTaskIntent task, ContentGate gate, JudgedItem judged, RenewalRightGuard.Session renewals, int period,
        PeriodChoice? choice, List<RunDiagnostic> reviews, CancellationToken ct)
    {
        var item = judged.Item;
        var id = item.Own.EventId;
        RenewalPass pass;
        try
        {
            pass = await renewals.PassAsync(task.Rule.RuleKey, period, [id], ct).ConfigureAwait(false);
        }
        catch (RenewalGuardUnavailableException unavailable)
        {
            return NotNow(request, task, gate, unavailable.Code);
        }

        if (EndedForHeldItem(request, task.Rule.RuleKey, PeriodOf(task.MemberKey)!, choice, pass.Row) is { } ended)
            return (false, Outcome(task, gate, IntentState.NotChosen, ended));
        if (pass.Proof is not { } proof || pass.Inputs != RenewalInputsAnswer.Equal)
            return Left(request, task, gate, item, CodeOf(pass.Inputs), reviews);
        if (RenewalInputsReader.PlannerOf(request.RenewalInputs) != RenewalPlannerAnswer.Same)
            return Left(request, task, gate, item, ExecutorCodes.HeldItemNotUpdated, reviews);
        var before = await BeforePeriodTaskAsync(request, task, period, new HeldUpdate(id, choice), proof, ct).ConfigureAwait(false);
        if (EndBesideItem(request, task, gate, item, before, reviews) is { } done)
            return done;

        var lines = HeldItemDates.LinesOf(judged.Old!, CreateTaskHandler.EffectOf(task), request.Plan.AsOf.ToDateOnly());
        EngineEventWriteResult written;
        try
        {
            written = await _writer.PlanHeldItemAgainAsync(route, new EngineEventHeldPlan(
                id, StampOf(request, task), item.Own.SourceActionId!.Value, request.RightId, task.MemberKey, proof.VersionOf(id), item.RunId, lines), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-EXEC] run {RunId}: planning held item {EventId} again faulted ({ExceptionType}).", request.RunId, id, ex.GetType().Name);
            return NotNow(request, task, gate, ExecutorCodes.ClaimFault, id);
        }

        return written.Outcome switch
        {
            EngineEventWriteOutcome.Written => (false, Outcome(task, gate, StateOf(item), ExecutorCodes.HeldItemUpdated, id)),
            EngineEventWriteOutcome.Conflict or EngineEventWriteOutcome.NotFound => NotNow(request, task, gate, ExecutorCodes.HeldItemNotUpdated, id),
            _ => Left(request, task, gate, item,
                written.ReasonCode == EngineEventWriter.DescriptionFullCode ? ExecutorCodes.HeldItemTextFull : ExecutorCodes.HeldItemNotUpdated, reviews),
        };
    }

    /// <summary>
    /// After a check pass that owes nothing: shows every held item whose Task the pass did not plan. The period has an outcome: the item is not needed. The plan does
    /// not hold the period, which has none: it is not planned now. Nothing is written. An item whose Task alone is gone from the period, whose rules did not finish
    /// planning (a diagnostic a person must look at), or whose period's row does not say what became of it, is shown as not updated, because then nobody can say
    /// either. Returns the code when the items or that row could not be read: the run is retried. While the renewal switch is off a row that cannot be read says
    /// nothing about the period.
    /// </summary>
    private async Task<string?> ShowItemsNotNeededAsync(
        PlanExecutionRequest request, RenewalRightGuard.Session renewals, IReadOnlyDictionary<(string RuleKey, string Period), PeriodChoice> choices,
        List<IntentOutcome> outcomes, List<RunDiagnostic> reviews, CancellationToken ct)
    {
        var only = request.CheckPeriod!;
        IReadOnlyList<HeldPeriodItem> items;
        try
        {
            items = await _periodTasks.FindHeldAsync(request, only, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-EXEC] run {RunId}: the held items of the period could not be read after the plan ({ExceptionType}).", request.RunId, ex.GetType().Name);
            return ExecutorCodes.PeriodTasksUnread;
        }

        var covered = request.Plan.Intents.Select((intent, index) => (Intent: intent, outcomes[index].Code)).Where(i => only.Covers(i.Intent)).ToList();
        var unfinished = request.Plan.Diagnostics.Any(d => (d.RuleKey is null || only.CoversRule(d.RuleKey)) && RunDiagnostics.SeverityOf(d.Kind) == RunDiagnosticSeverity.Review);
        IpRenewalPeriodRowState? row = null;
        foreach (var item in items.Where(i => i.IsOpen))
        {
            var tasks = covered.Where(i => i.Intent is CreateTaskIntent && string.Equals(i.Intent.MemberKey, item.Own.MemberKey, StringComparison.Ordinal)).ToList();
            var settled = tasks.Exists(t => t.Code is ExecutorCodes.PeriodSettled or ExecutorCodes.PeriodStandingAbandoned or ExecutorCodes.PeriodAbandoned);
            if (tasks.Count > 0 && !settled)
                continue; // The Task's own turn said what became of the item.

            try
            {
                row ??= settled ? null : await renewals.ReadPeriodRowAsync(RenewalTaskMember.AnyPeriodOf(item.Own.MemberKey)!.Value, ct).ConfigureAwait(false);
            }
            catch (RenewalGuardUnavailableException unavailable)
            {
                if (renewals.Decides)
                    return unavailable.Code;
                row = IpRenewalPeriodRowState.NoRow;
            }

            // The alternatives are of the item's own rule, or of the rule of its slot that plans the period now.
            var period = PeriodOf(item.Own.MemberKey!)!;
            var rule = covered.Select(i => i.Intent.Rule.RuleKey).Prepend(item.Own.RuleKey!).FirstOrDefault(r => CarriesAlternatives(request.Plan, r, period)) ?? item.Own.RuleKey!;
            var ended = settled || EndedForHeldItem(request, rule, period, choices.GetValueOrDefault((rule, period)), row!.Value)
                is ExecutorCodes.PeriodSettled or ExecutorCodes.PeriodStandingAbandoned;
            reviews.Add(Shown(item.Own,
                ended ? RenewalItemCodes.NotNeeded
                : covered.Count == 0 && !unfinished && row is IpRenewalPeriodRowState.NoRow or IpRenewalPeriodRowState.Open ? RenewalItemCodes.NotPlanned
                : ExecutorCodes.HeldItemNotUpdated));
        }

        return null;
    }

    private IntentRun Left(PlanExecutionRequest request, CreateTaskIntent task, ContentGate gate, HeldPeriodItem item, string code, List<RunDiagnostic> reviews)
    {
        _logger.LogInformation("[RULES-EXEC] run {RunId}: intent {IntentId}: held item {EventId} is left as it is ({Code}); nothing written.",
            request.RunId, task.IntentId, item.Own.EventId, code);
        reviews.Add(Shown(item.Own, code));
        return (false, Outcome(task, gate, IntentState.NotChosen, code, item.Own.EventId));
    }

    private static RunDiagnostic Shown(VerifiedEngineRow item, string code) =>
        new(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, item.RuleKey, item.MemberKey, Code: code, RowIds: [item.EventId]);

    /// <summary>The state of an item that waits for a person, whatever the gate is now: it stays as it was held.</summary>
    private static IntentState StateOf(HeldPeriodItem item) => item.IsToDo ? IntentState.ReviewItem : IntentState.AwaitingConfirmation;

    private static int? VersionOf(VerifiedEngineRow item) =>
        int.TryParse(item.RuleVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version : null;
}
