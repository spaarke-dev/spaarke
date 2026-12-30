using System.Globalization;
using NodaTime;
using Spaarke.Rules.Evaluation.Cycles;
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

        /// <summary>
        /// There is nothing to update: it was planned from the same things as this plan, or it is another Action's, it and this plan are both of now, and they give
        /// the same dates and types.
        /// </summary>
        Current,

        /// <summary>It was planned from other things: it is planned again in place.</summary>
        OutOfDate,

        /// <summary>
        /// It is another Action's and it does not answer for this plan: <see cref="JudgedItem.Code"/> says why. It keeps its dates and is shown.
        /// </summary>
        AnotherActions,

        /// <summary>It is of a later version of the rule than this plan.</summary>
        OfANewerVersion,

        /// <summary>It is out of date, and not the engine's to update.</summary>
        NotOurs,
    }

    /// <param name="Item">The item.</param>
    /// <param name="Verdict">What the evaluation does with it.</param>
    /// <param name="Old">Its dates now, for one that is planned again.</param>
    /// <param name="Code">Why it is shown, for <see cref="HeldItemVerdict.AnotherActions"/>.</param>
    /// <param name="Row">What the period's row was at the read of now that judged an item of another Action; null: there was no such read.</param>
    private readonly record struct JudgedItem(HeldPeriodItem Item, HeldItemVerdict Verdict, TaskEffect? Old, string? Code = null, IpRenewalPeriodRowState? Row = null);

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
    /// <para><b>An item of another Action</b> (uac-r2, 2026-12-24). Only the Action an item was made from plans it again; a plan of another Action never writes it. When
    /// both are of now and give the same dates and types, the item answers for the Task; else it is shown with the code <see cref="JudgeAsync"/> gives, and there is no
    /// second item. When the plan is of now and the period has its Task, the Task answers and the item is shown for that.</para>
    /// <para><b>An item whose own Action is about another right now</b> (<see cref="HeldPeriodItem.ActionMoved"/>) is no item of this right's Actions: it decides
    /// nothing here, so the period's Task is made. It is shown in every run that reads it, with <see cref="ExecutorCodes.HeldItemActionMoved"/>.</para>
    /// <para><b>An item whose own Action has no right any more</b> (<see cref="HeldPeriodItem.ActionWithoutRight"/>; task 405ag) is shown in every run that reads it, with
    /// <see cref="ExecutorCodes.ActionWithoutRight"/>, before anything else about the item is judged. It decides nothing about another item. When the period has no other open
    /// item and no Task, that code is the answer and nothing is made.</para>
    /// <para><b>An item that is up to date</b>, this run's own or another's, is left as it is and answers for its Task, unless the period has its Task: then that Task
    /// answers, and a person is shown the item (<see cref="ItemThatStaysAsync"/>; slice 2i).</para>
    /// <para><b>An item that a person closed</b> without confirming it is no outcome of the period, but it keeps its key. When it has the plan's own key, no Task can be
    /// created for that key, so the period is shown as blocked by it, whatever the item was planned from, and never answered as "already applied" (uac-r2,
    /// 2026-12-24). Only when the period has its Task under another key does that Task answer.</para>
    /// <para><b>A standing abandonment</b> is an outcome here when <see cref="EndedForHeldItem"/> says so: then an open item is left and shown, and a closed one blocks nothing. A
    /// plan with the period's two alternatives comes here only with its open side: IP did not confirm the abandonment, and a held item is judged and updated like any other; or the
    /// open side has a Task of its own, and an item beside it is open work of the period (task 405ap). Items without such a Task give neither side, and <see cref="ChooseSideAsync"/>
    /// shows them, closed ones too.</para>
    /// </remarks>
    private async Task<IntentRun?> HeldItemAsync(
        PlanExecutionRequest request, EngineRunRoute route, CreateTaskIntent task, ContentGate gate, RenewalRightGuard.Session renewals, int period,
        RenewalInputsNow now, PeriodChoice? choice, List<RunDiagnostic> reviews, CancellationToken ct)
    {
        List<JudgedItem> open = [];
        List<HeldPeriodItem> elsewhere = [];
        HeldPeriodItem? closed = null, withoutRight = null;
        PeriodTaskLookup there = default;
        try
        {
            foreach (var item in await _periodTasks.FindHeldAsync(request, SlotOf(request, task, period), ct).ConfigureAwait(false))
            {
                if (!string.Equals(item.Own.MemberKey, task.MemberKey, StringComparison.Ordinal) || HasItsOwnTurn(request, task, item.Own))
                    continue;
                if (item.ActionMoved || item.ActionWithoutRight)
                    elsewhere.Add(item);
                else if (item.IsOpen)
                    open.Add(await JudgeAsync(request, renewals, task, period, item, now, ct).ConfigureAwait(false));
                else if (string.Equals(item.Own.IntentKey, task.IntentId, StringComparison.Ordinal))
                    closed = item;
            }

            withoutRight = elsewhere.Where(i => i is { ActionWithoutRight: true, IsOpen: true }).Select(i => (HeldPeriodItem?)i).FirstOrDefault();
            if (open.Count == 0 && (withoutRight ?? closed) is { } beside)
                there = await _periodTasks.FindAsync(request, task, beside.Own.EventId, ct).ConfigureAwait(false);
        }
        catch (RenewalGuardUnavailableException unavailable)
        {
            return NotNow(request, task, gate, unavailable.Code);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-EXEC] run {RunId}: the held items of intent {IntentId} could not be read ({ExceptionType}); nothing written.",
                request.RunId, task.IntentId, ex.GetType().Name);
            return NotNow(request, task, gate, ExecutorCodes.PeriodTasksUnread);
        }

        elsewhere.ForEach(i => ShowActionElsewhere(request, i, reviews));
        if (open.Count == 0 && closed is null && withoutRight is null)
            return null;
        // The pass's row, then the one of each later read that judged an item: a period that ended in between is ended for its items too.
        if (open.Select(i => i.Row).OfType<IpRenewalPeriodRowState>().Prepend(now.Row)
                .Select(row => EndedForHeldItem(request, task.Rule.RuleKey, PeriodOf(task.MemberKey)!, choice, row)).FirstOrDefault(code => code is not null) is { } ended)
        {
            // Task 405ap: beside a Task of the open side, which keeps the do-not-pay record from being made, an open item is shown in every run. A check pass does it after the plan.
            if (request.CheckPeriod is null && ended == ExecutorCodes.PeriodStandingAbandoned && choice is { Code: ExecutorCodes.PeriodOpenSideKept })
                open.ForEach(i => AddOnce(reviews, Shown(i.Item.Own, ExecutorCodes.PeriodOpenSideKept)));
            return (false, Outcome(task, gate, IntentState.NotChosen, ended));
        }

        if (open.Count == 0)
        {
            return EndOf(request, task, gate, (null, null, there, null), decidedOn: null, reviews)
                   ?? (withoutRight is { } left
                       ? (false, Outcome(task, gate, IntentState.NotChosen, ExecutorCodes.ActionWithoutRight, left.Own.EventId))
                       : Left(request, task, gate, closed!.Value, ExecutorCodes.PeriodBlockedByClosedItem, reviews));
        }

        var newer = open.Where(i => i.Verdict == HeldItemVerdict.OfANewerVersion).ToList();
        if (newer.Count > 0)
            return newer.Select(i => Left(request, task, gate, i.Item, ExecutorCodes.HeldItemNewerVersion, reviews)).ToList()[0];

        var chosen = open.OrderBy(i => i.Verdict).ThenByDescending(i => VersionOf(i.Item.Own)).First();
        foreach (var other in open.Where(i => i.Item.Own.EventId != chosen.Item.Own.EventId && i.Verdict is HeldItemVerdict.OutOfDate or HeldItemVerdict.AnotherActions or HeldItemVerdict.NotOurs))
            reviews.Add(Shown(other.Item.Own, other.Code ?? ExecutorCodes.HeldItemNotUpdated));

        return chosen.Verdict switch
        {
            HeldItemVerdict.OfThisRun => await ItemThatStaysAsync(request, task, gate, chosen.Item, StateOf(chosen.Item), null, reviews, ct).ConfigureAwait(false),
            HeldItemVerdict.Current => await ItemThatStaysAsync(request, task, gate, chosen.Item, IntentState.AlreadyApplied, null, reviews, ct).ConfigureAwait(false),
            HeldItemVerdict.AnotherActions when NotOfNow(request, now.Inputs) is { } old => Left(request, task, gate, chosen.Item, old, reviews),
            HeldItemVerdict.AnotherActions => await ItemThatStaysAsync(request, task, gate, chosen.Item, IntentState.NotChosen, chosen.Code, reviews, ct).ConfigureAwait(false),
            HeldItemVerdict.OutOfDate => await UpdateHeldItemAsync(request, route, task, gate, chosen, renewals, period, choice, reviews, ct).ConfigureAwait(false),
            _ => Left(request, task, gate, chosen.Item, ExecutorCodes.HeldItemNotUpdated, reviews),
        };
    }

    /// <summary>
    /// The Task of an item that this plan does not change: <paramref name="state"/> with the item's id, or, when the period has its Task beside the item, what that Task
    /// answers (<see cref="EndBesideItem"/>). With a <paramref name="code"/> the item is shown with it. Nothing is written.
    /// </summary>
    private async Task<IntentRun> ItemThatStaysAsync(
        PlanExecutionRequest request, CreateTaskIntent task, ContentGate gate, HeldPeriodItem item, IntentState state, string? code, List<RunDiagnostic> reviews,
        CancellationToken ct)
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

        return EndBesideItem(request, task, gate, item, (null, null, there, null), reviews)
               ?? (code is null ? (false, Outcome(task, gate, state, null, item.Own.EventId)) : Left(request, task, gate, item, code, reviews));
    }

    /// <summary>
    /// <see cref="EndOf"/> for a Task that has an open held item. When it ends because of a Task of the period, the item stays beside that Task (uac-r2, 2026-12-24)
    /// and a person is shown the item, with the code a confirmation of it would answer.
    /// </summary>
    private IntentRun? EndBesideItem(
        PlanExecutionRequest request, CreateTaskIntent task, ContentGate gate, HeldPeriodItem item,
        (string? Code, string? NotCreated, PeriodTaskLookup Found, PeriodChoice? ChosenAgain) before, List<RunDiagnostic> reviews)
    {
        if (EndOf(request, task, gate, before, decidedOn: null, reviews) is not { } done)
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
    internal static RenewalCheckPeriod SlotOf(PlanExecutionRequest request, CreateTaskIntent task, int period)
    {
        if (request.CheckPeriod is { } check)
            return check;
        var periods = request.RenewalInputs?.Periods.Where(p => p.Period == period).ToList() ?? [];
        var slot = periods.Find(p => string.Equals(p.RuleKey, task.Rule.RuleKey, StringComparison.Ordinal))?.Slot;
        return new RenewalCheckPeriod(PeriodOf(task.MemberKey)!,
            [task.Rule.RuleKey, .. periods.Where(p => slot is not null && string.Equals(p.Slot, slot, StringComparison.Ordinal)).Select(p => p.RuleKey)]);
    }

    /// <summary>
    /// The code of an open item with the key of a Task of the plan's open side, when IP confirmed that the period stands abandoned (task 405ap): the one it has among the rows that gave a
    /// rule neither side (<see cref="PeriodOpenRow.Code"/>), or else what follows from the side <see cref="ChooseSideAsync"/> chose for the Task's own rule: neither, so the item is one to
    /// delete, or the open one, because of a Task the item is beside. Null: the item has no such key, or the side was chosen for another reason.
    /// </summary>
    private static string? CodeByOwnKey(
        PlanExecutionRequest request, IReadOnlyDictionary<(string RuleKey, string Period), PeriodChoice> choices, VerifiedEngineRow item) =>
        request.Plan.Intents.FirstOrDefault(i => SideOf(i) == PlanAlternative.OpenTasks && string.Equals(i.IntentId, item.IntentKey, StringComparison.Ordinal)) is not { } task ? null
        : choices.Values.SelectMany(c => c.Open ?? []).Where(r => r.Id == item.EventId).Select(r => r.Code).FirstOrDefault()
          ?? choices.GetValueOrDefault((task.Rule.RuleKey, PeriodOf(task.MemberKey)!)) switch
          {
              { Side: null, Open: not null } => ExecutorCodes.HeldItemKeepsKey,
              { Side: PlanAlternative.OpenTasks, Code: ExecutorCodes.PeriodOpenSideKept } => ExecutorCodes.PeriodOpenSideKept,
              _ => null,
          };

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
    /// <remarks>
    /// <para><b>The item's own Action</b> plans it again. It is read now: one that cannot be read is thrown, so it is retried and never taken for gone. A deleted Action
    /// empties the item's link: the item is not verified then, and <see cref="RenewalPeriodTaskGuard.FindAsync"/> answers for it. No evaluation asks an Action's
    /// status.</para>
    /// <para><b>An item of another Action</b> (uac-r2, 2026-12-24) is never written, and gets the first of these codes that holds. This run's plan is not of now: the code
    /// an update would have (<see cref="NotOfNow"/>). The item is not (<see cref="ItemNotOfNowAsync"/>): <see cref="ExecutorCodes.HeldItemNotUpdated"/>, whatever its
    /// dates are, because its own Action's next evaluation plans it again. Both are, and they give other dates or are of other types:
    /// <see cref="ExecutorCodes.HeldItemOtherAction"/>. None: the item answers for the Task. The same in both positions of the renewal switch. When the read that compares
    /// the item says that the period has ended, or cannot be told, that comes before the code (<see cref="JudgedItem.Row"/>, <see cref="EndedForHeldItem"/>).</para>
    /// </remarks>
    /// <param name="request">The run.</param>
    /// <param name="renewals">The run's use of the renewal guard, which holds the lease of the right.</param>
    /// <param name="task">The Task the plan holds.</param>
    /// <param name="period">Its period.</param>
    /// <param name="item">The item.</param>
    /// <param name="now">What the pass just before, under that lease, said about this run's plan.</param>
    /// <param name="ct">The caller's cancellation.</param>
    private async Task<JudgedItem> JudgeAsync(
        PlanExecutionRequest request, RenewalRightGuard.Session renewals, CreateTaskIntent task, int period, HeldPeriodItem item, RenewalInputsNow now, CancellationToken ct)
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
        var isOwn = own.SourceActionId == request.ActionEventId;
        if (isOwn && version == task.Rule.Version && RenewalInputsReader.SamePlannedFrom(stored.Run?.RenewalInputs, request.RenewalInputs, own.RuleKey, period))
            return new JudgedItem(item, HeldItemVerdict.Current, null);
        if (stored is not { Plan: { } plan, Run: { } run } || own.SourceActionId is not { } source || EngineTaskOrigin.RenewalIntentOf(plan, own, source) is not { } old)
            return new JudgedItem(item, HeldItemVerdict.NotOurs, null);

        var sameType = string.Equals(old.TypeCode, task.TypeCode, StringComparison.Ordinal);
        var effect = CreateTaskHandler.EffectOf(old);
        if (isOwn)
            return sameType ? new JudgedItem(item, HeldItemVerdict.OutOfDate, effect) : new JudgedItem(item, HeldItemVerdict.NotOurs, null);

        var agrees = sameType && string.Equals(plan.Source?.ActionTypeCode, request.Plan.Source?.ActionTypeCode, StringComparison.Ordinal)
                     && HeldItemDates.LinesOf(effect, CreateTaskHandler.EffectOf(task), default).Count == 0;
        var (code, row) = NotOfNow(request, now.Inputs) is { } notOfNow
            ? (notOfNow, null)
            : await ItemNotOfNowAsync(renewals, run, task.Rule.RuleKey, period, ct).ConfigureAwait(false);
        code ??= agrees ? null : ExecutorCodes.HeldItemOtherAction;
        return new JudgedItem(item, code is null ? HeldItemVerdict.Current : HeldItemVerdict.AnotherActions, null, code, row);
    }

    /// <summary>
    /// Why a run's plan is not the one of now, given what the comparison of its inputs answered (<paramref name="inputs"/>); null: it is. Equal facts under another
    /// planner are not an equal plan. Asked before an item is planned again, and about a plan that meets another Action's item: one answer for both.
    /// </summary>
    private static string? NotOfNow(PlanExecutionRequest request, RenewalInputsAnswer inputs) =>
        inputs != RenewalInputsAnswer.Equal ? CodeOf(inputs)
        : RenewalInputsReader.PlannerOf(request.RenewalInputs) != RenewalPlannerAnswer.Same ? ExecutorCodes.HeldItemNotUpdated
        : null;

    /// <summary>
    /// Whether an item that another Action's evaluation planned last (<paramref name="run"/>) still is what its own run would plan now: null, or the code it is shown
    /// with. As a confirmation of it asks: what that run recorded, with its own Action, against what is so now, and the planner. While the renewal switch is on a read
    /// that faults is thrown (<see cref="RenewalGuardUnavailableException"/>); while it is off it delays nothing, and the code says that it could not be read. Only
    /// the right's reinstatements that cannot be read are thrown in both positions (task 405d). With the code comes what the period's row was at that read; null: nothing was read.
    /// </summary>
    private static async Task<(string? Code, IpRenewalPeriodRowState? Row)> ItemNotOfNowAsync(RenewalRightGuard.Session renewals, RulesRunState run, string ruleKey, int period, CancellationToken ct)
    {
        if (run.RenewalInputs is not { } recorded || RenewalInputsReader.PlannerOf(recorded) != RenewalPlannerAnswer.Same)
            return (ExecutorCodes.HeldItemNotUpdated, null);
        var now = await renewals.LookAtRunAsync(run.ActionEventId, run.FamilyId, recorded, ruleKey, period, ct).ConfigureAwait(false);
        return (now.Inputs switch
        {
            RenewalInputsAnswer.Equal => null,
            RenewalInputsAnswer.NotComputable => ExecutorCodes.RenewalInputsUnavailable,
            _ => ExecutorCodes.HeldItemNotUpdated,
        }, now.Row);
    }

    /// <summary>
    /// Plans one held item again: a pass that reads the item's version under the lease, the same last steps as before a create (<see cref="BeforePeriodTaskAsync"/>),
    /// then the one conditional write (<see cref="EngineEventWriter.PlanHeldItemAgainAsync"/>). An item that changed since is retried, and judged again then.
    /// </summary>
    /// <remarks>
    /// <b>Only from a plan of now, in both positions of the renewal switch</b> (uac-r2, 2026-12-24). The write replaces dates that another plan gave, so the facts
    /// read in this pass, under the lease, must equal what this run's plan was made from; else an older plan that is delivered again would put its dates over newer
    /// ones. Anything but "equal" leaves the item and shows it with its code, and nothing is created beside it. A read that faulted is retried while the switch is on;
    /// while it is off it delays nothing, as everywhere (but for the right's reinstatements, task 405d), so the item is shown and the next evaluation looks again. A Task with no open item is created as before.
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
            pass = await renewals.PassAsync(task.Rule.RuleKey, period, [id], raises: false, ct).ConfigureAwait(false);
        }
        catch (RenewalGuardUnavailableException unavailable)
        {
            return NotNow(request, task, gate, unavailable.Code);
        }

        if (pass.Now.ActionCode is { } notOfTheRight)
            return ActionNotAboutTheRight(request, task, gate, notOfTheRight, reviews, id);

        if (EndedForHeldItem(request, task.Rule.RuleKey, PeriodOf(task.MemberKey)!, choice, pass.Row) is { } ended)
            return (false, Outcome(task, gate, IntentState.NotChosen, ended));
        var notOfNow = NotOfNow(request, pass.Inputs);
        if (pass.Proof is not { } proof || notOfNow is not null)
            return Left(request, task, gate, item, notOfNow ?? CodeOf(pass.Inputs), reviews);
        var before = await BeforePeriodTaskAsync(request, task, period, new HeldUpdate(id, choice), proof, ct).ConfigureAwait(false);
        if (EndBesideItem(request, task, gate, item, before, reviews) is { } done)
            return done;

        var lines = HeldItemDates.LinesOf(judged.Old!, CreateTaskHandler.EffectOf(task), request.Plan.AsOf.ToDateOnly());
        EngineEventWriteResult written;
        try
        {
            written = await _writer.PlanHeldItemAgainAsync(route, new EngineEventHeldPlan(
                id, StampOf(request, task), item.Own.SourceActionId!.Value, request.RightId, task.MemberKey, proof.VersionOf(id), item.RunId, lines,
                NotApplied: NotAppliedTextOf(request.Plan, task) is not null), ct).ConfigureAwait(false);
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
    /// After a check pass that owes nothing: shows every held item whose Task the pass did not plan. The period has an outcome: the item is not needed. The period stands abandoned
    /// and the plan holds no Task of the item's member, or its Task with the item's own key: the item is one to delete, or open work (beside the period's Task, or the instruction's own
    /// item), unless the period has its do-not-pay record already: then the item is not needed (task 405ap). The plan does not hold the period, which has none: it is not planned now. Nothing is written. An item whose Task alone is gone from the period, whose rules did not finish
    /// planning (a diagnostic a person must look at; an earlier period that is passed over says nothing about that), or whose period's row does not say what became of it,
    /// is shown as not updated, because then nobody can say either. An item whose own Action is about another right now, or about none, is shown for that (<see cref="ShowActionElsewhere"/>), whatever became of the period.
    /// Returns the code when the items, that record or that row could not be read: the run is retried. While the renewal switch is off a row that cannot be read says nothing
    /// about the period. In both positions (task 405d) a period the right's reinstatements leave behind has an outcome without its row, and reinstatements that
    /// cannot be read are a retry.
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
        var unfinished = request.Plan.Diagnostics.Any(d => d.IsAboutTheOutcome() && (d.RuleKey is null || only.CoversRule(d.RuleKey)) && RunDiagnostics.SeverityOf(d.Kind) == RunDiagnosticSeverity.Review);
        IpRenewalPeriodRowState? row = null;
        bool? hasRecord = null;
        foreach (var item in items.Where(i => i.IsOpen))
        {
            if (item.ActionMoved || item.ActionWithoutRight)
            {
                ShowActionElsewhere(request, item, reviews);
                continue;
            }

            var tasks = covered.Where(i => i.Intent is CreateTaskIntent && string.Equals(i.Intent.MemberKey, item.Own.MemberKey, StringComparison.Ordinal)).ToList();
            var settled = tasks.Exists(t => t.Code is ExecutorCodes.PeriodSettled or ExecutorCodes.PeriodStandingAbandoned or ExecutorCodes.PeriodAbandoned)
                          || choices.Any(c => c.Value.Open is not null && only.CoversMember(c.Key.Period)); // Task 405ap: IP confirmed the abandonment, and open work gave neither side.
            if (tasks.Count > 0 && !settled)
                continue; // The Task's own turn said what became of the item.

            try
            {
                row ??= settled ? null : await renewals.ReadPeriodRowAsync(RenewalTaskMember.AnyPeriodOf(item.Own.MemberKey)!.Value, ct).ConfigureAwait(false);
            }
            catch (RenewalGuardUnavailableException unavailable)
            {
                if (renewals.Decides || unavailable.ReinstatementUnread)
                    return unavailable.Code;
                row = IpRenewalPeriodRowState.NoRow;
            }

            // The alternatives are of the item's own rule, or of the rule of its slot that plans the period now.
            var period = PeriodOf(item.Own.MemberKey!)!;
            var rule = covered.Select(i => i.Intent.Rule.RuleKey).Prepend(item.Own.RuleKey!).FirstOrDefault(r => CarriesAlternatives(request.Plan, r, period)) ?? item.Own.RuleKey!;
            var choice = choices.GetValueOrDefault((rule, period));
            var ended = settled ? null : EndedForHeldItem(request, rule, period, choice, row!.Value);
            // Task 405ap: without a Task of its member in the plan, settled means that IP confirmed the abandonment. Such an item is one to delete, unless the open side has its own Task or
            // it is the instruction's, whose key is not one of the open side: closing it is enough, as an ordinary run says.
            var standing = tasks.Count == 0 && (settled || ended == ExecutorCodes.PeriodStandingAbandoned);
            var code = CodeByOwnKey(request, choices, item.Own) is { } byKey ? byKey
                : standing ? choice is { Side: PlanAlternative.OpenTasks, Code: ExecutorCodes.PeriodOpenSideKept } || CycleMemberKeys.Read(item.Own.MemberKey) is { Part: CycleMemberKeys.InstructionPart }
                    ? ExecutorCodes.PeriodOpenSideKept : ExecutorCodes.HeldItemKeepsKey
                : settled || ended is ExecutorCodes.PeriodSettled ? RenewalItemCodes.NotNeeded
                : covered.Count == 0 && !unfinished && row is IpRenewalPeriodRowState.NoRow or IpRenewalPeriodRowState.Open ? RenewalItemCodes.NotPlanned
                : ExecutorCodes.HeldItemNotUpdated;

            // Both codes say that the item keeps the do-not-pay record from being made, so they are only said when the period has none.
            if (code is ExecutorCodes.HeldItemKeepsKey or ExecutorCodes.PeriodOpenSideKept)
            {
                try
                {
                    hasRecord ??= await _periodTasks.HasRecordAsync(request, only, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    _logger.LogWarning("[RULES-EXEC] run {RunId}: it could not be read after the plan whether the period has its do-not-pay record ({ExceptionType}).",
                        request.RunId, ex.GetType().Name);
                    return ExecutorCodes.PeriodTasksUnread;
                }

                if (hasRecord.Value)
                    code = RenewalItemCodes.NotNeeded;
            }

            AddOnce(reviews, Shown(item.Own, code));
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

    /// <summary>Shows an open item whose own Action is about another right now, or about none, once in a run. Nothing is written.</summary>
    private void ShowActionElsewhere(PlanExecutionRequest request, HeldPeriodItem item, List<RunDiagnostic> reviews)
    {
        if (item.IsOpen)
            ShowOnce(request, item.Own, item.ActionWithoutRight ? ExecutorCodes.ActionWithoutRight : ExecutorCodes.HeldItemActionMoved, reviews);
    }

    /// <summary>Shows a row for what its own source Action says now, once in a run. Nothing is written.</summary>
    private void ShowOnce(PlanExecutionRequest request, VerifiedEngineRow row, string code, List<RunDiagnostic> reviews)
    {
        if (reviews.Exists(r => r.Code == code && r.RowIds?.Contains(row.EventId) == true))
            return;
        _logger.LogInformation("[RULES-EXEC] run {RunId}: row {EventId}: its own Action is not about its right now ({Code}); nothing written.", request.RunId, row.EventId, code);
        reviews.Add(Shown(row, code));
    }

    /// <summary>
    /// The answer for an intent when just before its write the run's own Action is not about the run's right (task 405ag; <paramref name="code"/> says why): nothing is
    /// written, the intent is still owed and the plan stops, because the answer is the same for every later write of the run. The Action is shown once in a run, and a
    /// person finds it by its id. <paramref name="item"/>: the held item that was to be planned again.
    /// </summary>
    private IntentRun ActionNotAboutTheRight(
        PlanExecutionRequest request, PlanIntent intent, ContentGate gate, string code, List<RunDiagnostic> reviews, Guid? item = null)
    {
        _logger.LogWarning("[RULES-EXEC] run {RunId}: Action {ActionEventId} is not about right {RightId} just before a write ({Code}); nothing written.",
            request.RunId, request.ActionEventId, request.RightId, code);
        reviews.Add(new RunDiagnostic(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, Code: code, RowIds: [request.ActionEventId]));
        return new IntentRun(true, Outcome(intent, gate, IntentState.Failed, code, item), null, OwedCode: code);
    }

    private static RunDiagnostic Shown(VerifiedEngineRow item, string code) =>
        new(RunDiagnostics.RenewalPeriodReviewKind, RunDiagnosticSeverity.Review, item.RuleKey, item.MemberKey, Code: code, RowIds: [item.EventId]);

    /// <summary>The state of an item that waits for a person, whatever the gate is now: it stays as it was held.</summary>
    private static IntentState StateOf(HeldPeriodItem item) => item.IsToDo ? IntentState.ReviewItem : IntentState.AwaitingConfirmation;

    private static int? VersionOf(VerifiedEngineRow item) =>
        int.TryParse(item.RuleVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version : null;
}
