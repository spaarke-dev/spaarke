using Spaarke.Rules.Model;

namespace Spaarke.Rules.Validation;

// DeadlineFamily members and closure groups, Watch and CycleSchedule (RV05x references, RV06x). Schema: $defs/member, activation,
// closingAction, blockClosingAction, closureGroup, watch, cycle.
//
// Not here, by design: chained memberDate anchors (SV-21), one terminal member per firstCompletes group, unclosable groups, loops
// and overlap are static analysis (tasks 110 and 111). This pass checks that what a rule names exists and that each object obeys its
// own conditional rules. Two checks are here because the evaluator cannot decide such content at all (review R3b-2, R3b-7): a
// repeated closing entry (RV065) and trigger members whose memberDate references form a cycle (RV066).
internal sealed partial class RuleChecker
{
    private void CheckMembersAndGroups()
    {
        var members = _doc.Members;
        var groups = _doc.ClosureGroups;

        if (members is not null)
        {
            CheckCount(members.Count, 1, 20, "/members", "members");
            for (var i = 0; i < members.Count; i++)
            {
                var keyPointer = Child(Item("/members", i), "key");
                Matches(members[i].Key, ContentPatterns.MemberKey, keyPointer, "member key");
                if (_doc.RuleType != RuleType.Watch && string.Equals(members[i].Key, Evaluation.RuleTypes.WatchEvaluator.MemberKey, StringComparison.Ordinal))
                {
                    Error(DiagnosticCodes.MemberKeyReserved, keyPointer, "member key '" + members[i].Key + "' is the key of a watch item; the miss sweep would treat this deadline member as one and record no missed-date Action for it", members[i].Key);
                }

                if (!_memberKeys.Add(members[i].Key))
                {
                    Error(DiagnosticCodes.DuplicateValue, keyPointer, "member key '" + members[i].Key + "' is used by more than one member", members[i].Key);
                }
            }
        }

        if (groups is not null)
        {
            CheckCount(groups.Count, 1, 10, "/closureGroups", "closureGroups");
            for (var i = 0; i < groups.Count; i++)
            {
                var codePointer = Child(Item("/closureGroups", i), "code");
                Matches(groups[i].Code, ValidationPatterns.GroupCode, codePointer, "closure group code");
                if (!_groupCodes.Add(groups[i].Code))
                {
                    Error(DiagnosticCodes.DuplicateValue, codePointer, "closure group code '" + groups[i].Code + "' is used by more than one group", groups[i].Code);
                }
            }
        }

        for (var i = 0; members is not null && i < members.Count; i++)
        {
            CheckMember(members[i], Item("/members", i));
        }

        if (members is not null)
        {
            CheckMemberDateCycles(members);
        }

        for (var i = 0; groups is not null && i < groups.Count; i++)
        {
            CheckClosureGroup(groups[i], Item("/closureGroups", i));
        }

        if (_doc.BlockClosingActions is { } blockClosing)
        {
            CheckCount(blockClosing.Count, 1, 10, "/blockClosingActions", "blockClosingActions");
            var blockCodes = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < blockClosing.Count; i++)
            {
                var pointer = Item("/blockClosingActions", i);
                ActionCode(blockClosing[i].ActionTypeCode, Child(pointer, "actionTypeCode"), "actionTypeCode");
                if (!blockCodes.Add(blockClosing[i].ActionTypeCode))
                {
                    Error(DiagnosticCodes.ClosingActionRepeated, Child(pointer, "actionTypeCode"), "the block-closing Action '" + blockClosing[i].ActionTypeCode + "' is listed more than once; one entry per Action type", blockClosing[i].ActionTypeCode);
                }

                if (blockClosing[i].CloseOutcome is not (ContentCompletionOutcome.Completed or ContentCompletionOutcome.NotApplicable))
                {
                    Error(
                        DiagnosticCodes.NarrowedValueNotAllowed,
                        Child(pointer, "closeOutcome"),
                        "a block-closing Action closes as Completed or NotApplicable, not " + blockClosing[i].CloseOutcome,
                        blockClosing[i].CloseOutcome.ToString());
                }
            }
        }
    }

    /// <summary>
    /// Trigger members are dated in memberDate dependency order (<see cref="Evaluation.MemberDateOrder"/>); members on a cycle of
    /// memberDate references cannot be (RV066). Remedies are left out: they are dated one at a time against the block's recorded dates.
    /// </summary>
    private void CheckMemberDateCycles(IReadOnlyList<RuleTaskMember> members)
    {
        var trigger = members.Where(member => member.Activation is TriggerActivation).ToList();
        foreach (var key in Evaluation.MemberDateOrder.OnACycle(trigger))
        {
            var index = members.ToList().FindIndex(member => string.Equals(member.Key, key, StringComparison.Ordinal));
            Error(DiagnosticCodes.MemberDateCycle, Child(Item("/members", index), "formula"), "trigger member '" + key + "' reads its own date through a chain of memberDate references, so it cannot be dated", key);
        }
    }

    private void CheckMember(RuleTaskMember member, string pointer)
    {
        TaskCode(member.TaskType, Child(pointer, "taskType"), "taskType");

        var groupPointer = Child(pointer, "closureGroup");
        if (Matches(member.ClosureGroup, ValidationPatterns.GroupCode, groupPointer, "closureGroup")
            && _doc.ClosureGroups is not null
            && !_groupCodes.Contains(member.ClosureGroup))
        {
            Error(DiagnosticCodes.UnknownClosureGroup, groupPointer, "closureGroup '" + member.ClosureGroup + "' is not a closure group of this rule", member.ClosureGroup);
        }

        CheckDecisionFlow(member.CloseMode == ContentCloseMode.Decision, member.DecisionFlow, Child(pointer, "decisionFlow"));
        CheckActivation(member.Activation, Child(pointer, "activation"));
        CheckFormula(member.Formula, Child(pointer, "formula"));

        if (member.FinalDueMember is not null)
        {
            MemberRef(member.FinalDueMember, Child(pointer, "finalDueMember"), "finalDueMember");
        }

        if (member.Reminders is not null)
        {
            ReminderSet(member.Reminders, Child(pointer, "reminders"));
        }

        CheckAssignees(member.Assignees, Child(pointer, "assignees"));
    }

    /// <summary>
    /// Task 421: an assignee map names at least one slot (schema minProperties). The role codes themselves are a closed set the loader
    /// already enforces (an unknown code, or a law-firm role, does not load: RV001). The cycle's map is checked by its loader.
    /// </summary>
    private void CheckAssignees(RuleTaskAssignees? assignees, string pointer)
    {
        if (assignees is { IsEmpty: true })
        {
            Error(DiagnosticCodes.LimitViolation, pointer, "an assignee map names at least one slot (assignedTo, assignedTo1, assignedTo2); leave it out to map none");
        }
    }

    /// <summary>A decision close takes a decision flow, and only a decision close does.</summary>
    private void CheckDecisionFlow(bool isDecision, string? flow, string flowPointer)
    {
        if (isDecision && flow is null)
        {
            Error(DiagnosticCodes.DecisionFlowMismatch, flowPointer, "a decision close names its guided flow in 'decisionFlow'");
        }
        else if (!isDecision && flow is not null)
        {
            Error(DiagnosticCodes.DecisionFlowMismatch, flowPointer, "'decisionFlow' is only for a decision close", flow);
        }
        else if (flow is not null)
        {
            Matches(flow, ContentPatterns.Code, flowPointer, "decisionFlow");
        }
    }

    private void CheckActivation(RuleActivation activation, string pointer)
    {
        switch (activation)
        {
            case ActionActivation action:
                ActionCode(action.ActionTypeCode, Child(pointer, "actionTypeCode"), "activation actionTypeCode");
                break;
            case MissedActivation missed:
                MemberRef(missed.Member, Child(pointer, "member"), "activation member");
                break;
            case OutcomeActivation outcome:
                MemberRef(outcome.Member, Child(pointer, "member"), "activation member");
                break;
        }
    }

    private void CheckClosureGroup(RuleClosureGroup group, string pointer)
    {
        if (group.CloseGate is not (ContentGate.Auto or ContentGate.Confirm))
        {
            Error(
                DiagnosticCodes.NarrowedValueNotAllowed,
                Child(pointer, "closeGate"),
                "the gate on the automatic closes of a group is Auto or Confirm, not " + group.CloseGate,
                group.CloseGate.ToString());
        }

        if (group.Policy == RuleClosurePolicy.ClosedByAction && (group.ClosingActions is null || group.ClosingActions.Count == 0))
        {
            Error(DiagnosticCodes.ClosureGroupInvalid, Child(pointer, "closingActions"), "a closedByAction group lists the Actions that close it in 'closingActions'");
        }

        if (group.Reviewed && !group.Inferred)
        {
            Error(DiagnosticCodes.ClosureGroupInvalid, Child(pointer, "reviewed"), "'reviewed' confirms an inferred group; this group is not 'inferred'");
        }

        if (group.Inferred && !group.Reviewed && group.CloseGate != ContentGate.Confirm)
        {
            Error(DiagnosticCodes.ClosureGroupInvalid, Child(pointer, "closeGate"), "an inferred group nobody has reviewed closes in Confirm mode (design 12.1)", group.CloseGate.ToString());
        }

        if (group.ClosingActions is not { } closing)
        {
            return;
        }

        var closingPointer = Child(pointer, "closingActions");
        CheckCount(closing.Count, 1, 10, closingPointer, "closingActions");
        var codes = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < closing.Count; i++)
        {
            var itemPointer = Item(closingPointer, i);
            var action = closing[i];
            ActionCode(action.ActionTypeCode, Child(itemPointer, "actionTypeCode"), "closing actionTypeCode");
            if (!codes.Add(action.ActionTypeCode))
            {
                Error(DiagnosticCodes.ClosingActionRepeated, Child(itemPointer, "actionTypeCode"), "the closing Action '" + action.ActionTypeCode + "' is listed more than once in group '" + group.Code + "'; one entry per Action type", action.ActionTypeCode);
            }

            if (action.CloseOutcome is not (ContentCompletionOutcome.Completed or ContentCompletionOutcome.NotApplicable or ContentCompletionOutcome.Extended))
            {
                Error(
                    DiagnosticCodes.NarrowedValueNotAllowed,
                    Child(itemPointer, "closeOutcome"),
                    "a closing Action closes as Completed, NotApplicable or Extended, not " + action.CloseOutcome,
                    action.CloseOutcome.ToString());
            }

            if (action.CloseOutcome == ContentCompletionOutcome.Extended && action.Target != RuleClosingTarget.EarliestOpen)
            {
                Error(DiagnosticCodes.ClosureGroupInvalid, Child(itemPointer, "target"), "an Extended close targets earliestOpen: the current tier closes and the next becomes the working date", action.Target.ToString());
            }
        }
    }

    private void CheckWatch(RuleWatch watch)
    {
        TaskCode(watch.TaskType, "/watch/taskType", "watch taskType");

        if (watch.CloseMode == ContentCloseMode.Decision)
        {
            Error(DiagnosticCodes.NarrowedValueNotAllowed, "/watch/closeMode", "a watch closes quick or confirm, not decision", watch.CloseMode.ToString());
        }

        CheckFormula(watch.Formula, "/watch/formula");

        CheckCount(watch.ConfirmingActions.Count, 1, 10, "/watch/confirmingActions", "confirmingActions");
        CheckUnique(watch.ConfirmingActions, "/watch/confirmingActions", "confirmingActions");
        for (var i = 0; i < watch.ConfirmingActions.Count; i++)
        {
            ActionCode(watch.ConfirmingActions[i], Item("/watch/confirmingActions", i), "confirming Action");
        }

        if (watch.LapseAction is not null)
        {
            ActionCode(watch.LapseAction, "/watch/lapseAction", "lapseAction");
        }

        if (watch.Reminders is not null)
        {
            ReminderSet(watch.Reminders, "/watch/reminders");
        }

        CheckAssignees(watch.Assignees, "/watch/assignees");
    }

    /// <summary>
    /// The cycle's own conditions (one of period or instalments, a stop, the instruction fields, decisionFlow, the roll calendar) are
    /// checked while loading it (<see cref="ParametersCycleScheduleLoader"/>); here what it refers to is checked, and one date rule the
    /// loader cannot state field by field (RV067).
    /// </summary>
    private void CheckCycle(ParametersCycleSchedule cycle)
    {
        CheckCycleDueDays(cycle);
        if (RuleValidator.ServiceStartRefusal(cycle) is { } refusal)
        {
            Error(DiagnosticCodes.CycleServiceStartRefused, RuleValidator.ServiceStartPointer, refusal);
        }

        if (cycle.FirstTermOnOrAfter is not null && cycle.InheritPaidTermsFromParent)
        {
            Error(
                DiagnosticCodes.CycleFirstTermWithParentPaid,
                "/cycle/inheritPaidTermsFromParent",
                "the cycle decides its first term by " + cycle.FirstTermOnOrAfter + " and counts the parent's paid terms too; only one of the two can say where the series starts");
        }

        if (cycle.FirstTermOnOrAfter is not null && cycle.AccumulatedAtGrant is not null)
        {
            Error(
                DiagnosticCodes.CycleFirstTermWithParentPaid,
                "/cycle/accumulatedAtGrant",
                "the cycle starts with the first term on or after " + cycle.FirstTermOnOrAfter + " and gathers the terms before the grant too; only one of the two can say which terms the right owes");
        }

        if (cycle.AccumulatedAtGrant is { Mode: not ParametersCycleAccumulatedMode.ToGrantDate } other)
        {
            var mode = ContentEnumNames.ToSchemaName(other.Mode);
            if (other.Through is not null)
            {
                Error(
                    DiagnosticCodes.CycleAccumulatedMemberWithoutGrantDate,
                    "/cycle/accumulatedAtGrant/through",
                    "through says which terms the payment after the grant takes, and mode " + mode + " has no such payment; only toGrantDate can have it");
            }

            if (other.EndOfMonth)
            {
                Error(
                    DiagnosticCodes.CycleAccumulatedMemberWithoutGrantDate,
                    "/cycle/accumulatedAtGrant/endOfMonth",
                    "endOfMonth moves the due day of the payment after the grant, and mode " + mode + " has no such payment; only toGrantDate can have it");
            }
        }

        CheckCycleBound(cycle.FirstTermOnOrAfter, "/cycle/firstTermOnOrAfter", "starts");
        CheckCycleBound(cycle.Until.Fact, "/cycle/until/fact", "stops");

        TaskCode(cycle.DueTaskType, "/cycle/dueTaskType", "dueTaskType");
        if (cycle.InstructionTaskType is not null)
        {
            TaskCode(cycle.InstructionTaskType, "/cycle/instructionTaskType", "instructionTaskType");
        }

        if (cycle.Roll.Calendar is not null)
        {
            CalendarId(cycle.Roll.Calendar, "/cycle/roll/calendar");
        }

        if (cycle.Reminders is not null)
        {
            ReminderSet(cycle.Reminders, "/cycle/reminders");
        }
    }

    /// <summary>
    /// RV081 (task 405al): the dates that bound a series are recorded ones. The dates a derivation writes are the allow-list of the context, when the caller has one,
    /// and always the two the engine is known to write, so a rule is refused at save too.
    /// </summary>
    private void CheckCycleBound(string? fact, string pointer, string what)
    {
        if (fact is not null && (fact is "asset.dates.expiry" or "asset.dates.nextRenewal" || _ctx.UpdatableFields?.Contains(fact, StringComparer.Ordinal) == true))
        {
            Error(
                DiagnosticCodes.CycleBoundIsDerived,
                pointer,
                "the series " + what + " by " + fact + ", a date the engine itself writes; name the recorded date it is counted from (an assetDate stop takes a 'period' after its fact)",
                fact);
        }
    }

    /// <summary>
    /// RV067 (review R4c-5), an error: a cycle that counts its grace end and window opening from the anchor (<c>graceAndWindowFrom</c>
    /// absent or <c>anchor</c>) adds the due offset and the grace or window in one step, months first. When a due offset carries days and
    /// the grace or window carries months, that date is neither the anniversary the anchor reading stands for nor the due date plus the
    /// period, so no law's deadline is computed; it is reported once, at the first due offset with days. The author counts from the due
    /// date (<c>due</c>) or states the offset in months.
    /// </summary>
    private void CheckCycleDueDays(ParametersCycleSchedule cycle)
    {
        if (cycle.GraceAndWindowFrom == ParametersCycleDateOrigin.Due)
        {
            return;
        }

        var monthShift = cycle.Grace is { Period.TotalMonths: > 0 } ? "grace " + cycle.Grace.Period.Text
            : cycle.WindowOpenBefore is { TotalMonths: > 0 } window ? "window " + window.Text
            : null;
        if (monthShift is null)
        {
            return;
        }

        var offsets = new List<(string Pointer, ParametersPeriod Offset)> { ("/cycle/firstPeriod", cycle.FirstPeriod) };
        if (cycle.Period is { } period)
        {
            offsets.Add(("/cycle/period", period));
        }

        for (var i = 0; i < cycle.Instalments.Count; i++)
        {
            offsets.Add((Child(Item("/cycle/instalments", i), "offset"), cycle.Instalments[i].Offset));
        }

        if (cycle.AccumulatedAtGrant is { } accumulated)
        {
            offsets.Add(("/cycle/accumulatedAtGrant/dueOffset", accumulated.DueOffset));
        }

        foreach (var (pointer, offset) in offsets)
        {
            if (offset.Days != 0)
            {
                Error(
                    DiagnosticCodes.CycleDueDaysWithMonthPeriod,
                    pointer,
                    "the due offset " + offset.Text + " carries days and the " + monthShift + " counts from the anchor in one step (months first), so the date is "
                    + "neither the anniversary nor the due date plus the period; set graceAndWindowFrom to due, or state the offset in months",
                    offset.Text);
                return;
            }
        }
    }
}
