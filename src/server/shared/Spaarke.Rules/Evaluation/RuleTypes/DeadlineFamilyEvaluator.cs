using NodaTime;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Evaluation.RuleTypes;

/// <summary>
/// DeadlineFamily rules (design 6.2, 8.8): a task block of tiers and remedies, its closure groups and its closing Actions.
/// </summary>
/// <remarks>
/// <para><b>On the trigger</b> the block is created: every member activated <c>on: trigger</c>, in declared order, stamped with one
/// block id (<see cref="BlockKeys.BlockId"/>), then the rule's outcomes. Every tier is computed from the anchor, so the whole block,
/// including the bar, exists from day one (design 6.2). The block is planned whole or not at all: when one member cannot be dated
/// (missing fact, content defect, roll outside the calendar's coverage), the rule plans no intent and the plan says why for each such
/// member. A block without its bar, or with a gap in its tiers, would be a silent wrong docket.</para>
/// <para><b>On a later Action</b> the open blocks of the right (<see cref="EvaluationContext.OpenBlocks"/>) are read with the rule version
/// that created them: a closure group or the whole block is closed when its closing Action arrives (<c>closedByAction</c>), and a
/// remedy member is added when its activation fires: <c>on: action</c> (the Action type), <c>on: missed</c> (a TaskMissed system
/// Action about the member) or <c>on: outcome</c> (a completion Action about the member with that outcome). A remedy that already
/// exists in the block is not planned again. A remedy's member key is <c>{blockId}/{memberKey}</c> (<see cref="BlockKeys.Remedy"/>): an
/// <c>on: action</c> remedy fires in every open block of its rule version, and each block's intent needs its own id (review R3b-1). A
/// block's members are matched by the bare key or that form.</para>
/// <para><b>Tasks a person left out</b> (<see cref="EvaluationContext.LeftOut"/>). In an open block a left-out member is read like a member with a due
/// date and no other date, so a later Task that needs that date is planned as if nothing had been left out, and its trace names the source. Its own
/// miss or outcome cannot happen. When the block is not open, nobody can say whether it still runs: nothing is planned from it, and each member the
/// Action would have activated is named (<see cref="PlanDiagnosticKind.LeftOutByPerson"/>). Closes do not read them.</para>
/// <para><b>Fail closed.</b> Trigger members are dated in memberDate dependency order (<see cref="MemberDateOrder"/>); members that
/// read each other's dates plan no block. Two closing entries for one Action type in a group, or two block-closing entries, close
/// nothing; both are content defects, reported (RV065, RV066).</para>
/// </remarks>
internal static class DeadlineFamilyEvaluator
{
    /// <summary>The block a triggered rule version creates, or the reasons it creates nothing.</summary>
    internal static void Trigger(RuleRun run, PlanBuilder plan)
    {
        var rule = run.Document;
        var action = run.Context.Action;
        var blockId = BlockKeys.BlockId(action.ActionId, rule.RuleKey, rule.Version);
        var members = (rule.Members ?? []).Where(member => member.Activation is TriggerActivation).ToList();

        var dated = new Dictionary<string, (RuleTaskMember Member, FormulaResult Result, FactReader Facts)>(StringComparer.Ordinal);
        var memberFailures = new Dictionary<RuleTaskMember, PlanDiagnostic>(ReferenceEqualityComparer.Instance);
        var failures = new List<PlanDiagnostic>();

        // A member that reads another trigger member's date is dated after it (review R3b-7); a cycle cannot be dated at all.
        var (order, unordered) = MemberDateOrder.Order(members);
        if (unordered.Count > 0)
        {
            var cycle = MemberDateOrder.OnACycle(unordered);
            var dependents = unordered.Select(m => m.Key).Except(cycle, StringComparer.Ordinal).ToList();
            failures.Add(Diagnostics.Defect(
                "The trigger members " + string.Join(", ", cycle) + " read each other's dates (memberDate), so none of them can be dated first"
                + (dependents.Count > 0 ? "; " + string.Join(", ", dependents) + " read one of them" : string.Empty) + ".",
                rule.RuleKey,
                null));
        }

        foreach (var member in order)
        {
            var facts = run.Facts.Fork();
            var scope = new FormulaScope
            {
                Run = run,
                Facts = facts,
                BaseDate = action.BaseDate,
                BaseDateName = FactReader.ActionBaseDate,
                Member = key => dated.TryGetValue(key, out var earlier) ? new MemberDates(earlier.Result.Computed, earlier.Result.Due, null) : null,
            };
            var result = FormulaEvaluator.Evaluate(member.Formula, scope);
            if (result.Diagnostic(rule.RuleKey, member.Key) is { } diagnostic)
            {
                memberFailures[member] = diagnostic;
                continue;
            }

            dated[member.Key] = (member, result, facts);
        }

        // The members' reasons in declared order, whatever order they were dated in.
        failures.AddRange(members.Where(memberFailures.ContainsKey).Select(member => memberFailures[member]));

        var outcomes = new List<PlanIntent>();
        foreach (var (outcome, index) in (rule.Outcomes ?? []).Select((outcome, index) => (outcome, index)))
        {
            if (OutcomeIntent(run, outcome, index, failures) is { } intent)
            {
                outcomes.Add(intent);
            }
        }

        if (failures.Count > 0)
        {
            plan.AddAll(failures);
            return;
        }

        foreach (var (member, result, facts) in members.Where(m => dated.ContainsKey(m.Key)).Select(m => dated[m.Key]))
        {
            var finalDue = member.FinalDueMember is { } finalKey && dated.TryGetValue(finalKey, out var bar) ? bar.Result.Due : null;
            plan.Add(TaskIntent(run, member, member.Key, result, facts, blockId, run.GoverningDate, finalDue));
            plan.UsedCalendar(result.Calendar);
        }

        plan.AddAll(outcomes);
    }

    /// <summary>The closes an Action makes in the open blocks of the right, block id order.</summary>
    internal static void Closes(EvaluationContext ctx, PlanBuilder plan)
    {
        foreach (var block in OrderedBlocks(ctx))
        {
            if (BlockRun(ctx, block, plan) is not { } run)
            {
                continue;
            }

            var rule = run.Document;
            var members = rule.Members ?? [];
            foreach (var group in rule.ClosureGroups ?? [])
            {
                // One closing entry per Action type in a group (RV065). Two would close the group twice, or with two outcomes or
                // targets: which one is meant cannot be told, so nothing is closed (a wrong close of a live deadline is the dangerous
                // failure, design 6.2) and the plan says why (review R3b-2).
                var entries = (group.ClosingActions ?? []).Where(c => string.Equals(c.ActionTypeCode, ctx.Action.TypeCode, StringComparison.Ordinal)).ToList();
                if (entries.Count > 1)
                {
                    plan.Add(Diagnostics.Defect(
                        "The closure group " + group.Code + " lists the closing Action " + ctx.Action.TypeCode + " " + Diagnostics.Number(entries.Count)
                        + " times, so its close in the open block " + block.BlockId + " is not decided.",
                        rule.RuleKey,
                        null));
                    continue;
                }

                foreach (var closing in entries)
                {
                    var taskTypes = members.Where(m => string.Equals(m.ClosureGroup, group.Code, StringComparison.Ordinal)).Select(m => m.TaskType).Distinct(StringComparer.Ordinal).ToList();
                    plan.Add(CloseIntent(run, block, BlockKeys.ClosureGroup(block.BlockId, group.Code, closing.Target), taskTypes, closing.CloseOutcome, group.CloseGate));
                }
            }

            var blockEntries = (rule.BlockClosingActions ?? []).Where(c => string.Equals(c.ActionTypeCode, ctx.Action.TypeCode, StringComparison.Ordinal)).ToList();
            if (blockEntries.Count > 1)
            {
                plan.Add(Diagnostics.Defect(
                    "The rule lists the block-closing Action " + ctx.Action.TypeCode + " " + Diagnostics.Number(blockEntries.Count)
                    + " times, so the close of the open block " + block.BlockId + " is not decided.",
                    rule.RuleKey,
                    null));
                continue;
            }

            foreach (var closing in blockEntries)
            {
                var taskTypes = members.Select(m => m.TaskType).Distinct(StringComparer.Ordinal).ToList();

                // No gate is declared for a block close: a block with a Mandatory member is closed on confirmation (design 6.2: a wrong
                // closure of a live deadline is the dangerous failure); otherwise automatically.
                var gate = members.Any(m => m.Class == ContentTaskClass.Mandatory) ? ContentGate.Confirm : ContentGate.Auto;
                plan.Add(CloseIntent(run, block, BlockKeys.Block(block.BlockId), taskTypes, closing.CloseOutcome, gate));
            }
        }
    }

    /// <summary>The remedy members an Action activates in the open blocks of the right, block id order, members in declared order.</summary>
    internal static void Remedies(EvaluationContext ctx, PlanBuilder plan)
    {
        var action = ctx.Action;
        foreach (var block in OrderedBlocks(ctx))
        {
            var rule = ctx.Rules.FirstOrDefault(r => string.Equals(r.Document.RuleKey, block.RuleKey, StringComparison.Ordinal) && r.Document.Version == block.RuleVersion);
            if (rule is null || rule.Document.RuleType != RuleType.DeadlineFamily)
            {
                continue; // reported once by Closes
            }

            var regarding = RegardingIn(action, block.BlockId);
            var leftOut = ctx.LeftOut.Where(l => string.Equals(l.BlockId, block.BlockId, StringComparison.Ordinal)).SelectMany(l => l.Members).ToList();
            foreach (var member in rule.Document.Members ?? [])
            {
                var (fires, fromAction) = Activates(member, action, regarding, block.BlockId, key => LeftOutOf(block, leftOut, key) is not null);
                if (!fires || block.Members.Any(m => BlockKeys.IsMember(block.BlockId, m.MemberKey, member.Key)))
                {
                    continue;
                }

                var facts = new FactReader(ctx);
                facts.TryRead(FactReader.ActionTypeCode, out _);
                facts.Record("block.id", block.BlockId);
                var run = new RuleRun(ctx, rule, action.BaseDate, facts);
                var scope = new FormulaScope
                {
                    Run = run,
                    Facts = facts,

                    // A new Action anchors on its own base date; a remedy on a member's miss or outcome counts from the block's
                    // creating Action (the communication date the tiers count from, design 6.2).
                    BaseDate = fromAction ? action.BaseDate : block.BaseDate,
                    BaseDateName = fromAction ? FactReader.ActionBaseDate : "block.baseDate",
                    Member = key => BlockMember(block, leftOut, key, regarding, action.BaseDate),
                };
                var result = FormulaEvaluator.Evaluate(member.Formula, scope);
                if (result.Diagnostic(rule.Document.RuleKey, member.Key) is { } diagnostic)
                {
                    plan.Add(diagnostic);
                    continue;
                }

                var finalDue = member.FinalDueMember is { } finalKey
                    ? block.Members.FirstOrDefault(m => BlockKeys.IsMember(block.BlockId, m.MemberKey, finalKey))?.DueDate
                    : null;
                if (member.FinalDueMember is { } leftOutKey && LeftOutOf(block, leftOut, leftOutKey) is { DueDate: { } leftOutDue })
                {
                    finalDue = leftOutDue;
                    facts.RecordLeftOut(block.BlockId, leftOutKey);
                }

                // Keyed by block: an on-action remedy fires in every open block of its rule version (review R3b-1).
                plan.Add(TaskIntent(run, member, BlockKeys.Remedy(block.BlockId, member.Key), result, facts, block.BlockId, action.BaseDate, finalDue));
                plan.UsedCalendar(result.Calendar);
            }
        }

        LeftOutOfClosedBlocks(ctx, plan);
    }

    /// <summary>
    /// A block that is not open and has a left-out member: nothing is planned, and each member the Action would have activated is named. Block id order,
    /// members in declared order. A rule version that is not in the release says nothing: which members it has is not known.
    /// </summary>
    private static void LeftOutOfClosedBlocks(EvaluationContext ctx, PlanBuilder plan)
    {
        var open = ctx.OpenBlocks.Select(block => block.BlockId).ToHashSet(StringComparer.Ordinal);
        foreach (var block in ctx.LeftOut.Where(l => l.Members.Count > 0 && !open.Contains(l.BlockId)).OrderBy(l => l.BlockId, StringComparer.Ordinal))
        {
            var rule = ctx.Rules.FirstOrDefault(r => string.Equals(r.Document.RuleKey, block.RuleKey, StringComparison.Ordinal) && r.Document.Version == block.RuleVersion);
            if (rule is null || rule.Document.RuleType != RuleType.DeadlineFamily)
            {
                continue;
            }

            var regarding = RegardingIn(ctx.Action, block.BlockId);
            foreach (var member in rule.Document.Members ?? [])
            {
                if (Activates(member, ctx.Action, regarding, block.BlockId, key => block.Members.Any(m => BlockKeys.IsMember(block.BlockId, m.MemberKey, key))).Fires)
                {
                    plan.Add(Diagnostics.LeftOutByPerson(rule.Document.RuleKey, member.Key));
                }
            }
        }
    }

    private static ActionRegarding? RegardingIn(EvaluationAction action, string blockId) =>
        action.Regarding is { } regarding && string.Equals(regarding.BlockId, blockId, StringComparison.Ordinal) ? regarding : null;

    /// <summary>Whether the Action activates a member of the block, and whether by its own type. A left-out member has no Task, so no miss and no outcome.</summary>
    private static (bool Fires, bool FromAction) Activates(RuleTaskMember member, EvaluationAction action, ActionRegarding? regarding, string blockId, Func<string, bool> isLeftOut)
    {
        return member.Activation switch
        {
            ActionActivation on => (string.Equals(on.ActionTypeCode, action.TypeCode, StringComparison.Ordinal), true),
            MissedActivation on => (Records(on.Member, ContentCompletionOutcome.Missed), false),
            OutcomeActivation on => (Records(on.Member, on.Outcome), false),
            _ => (false, false),
        };

        bool Records(string key, ContentCompletionOutcome outcome) =>
            regarding is not null && BlockKeys.IsMember(blockId, regarding.MemberKey, key) && regarding.Outcome == outcome && !isLeftOut(key);
    }

    private static IEnumerable<OpenBlock> OrderedBlocks(EvaluationContext ctx) =>
        ctx.OpenBlocks.OrderBy(block => block.BlockId, StringComparer.Ordinal).ThenBy(block => block.RuleKey, StringComparer.Ordinal).ThenBy(block => block.RuleVersion);

    private static RuleRun? BlockRun(EvaluationContext ctx, OpenBlock block, PlanBuilder plan)
    {
        var rule = ctx.Rules.FirstOrDefault(r => string.Equals(r.Document.RuleKey, block.RuleKey, StringComparison.Ordinal) && r.Document.Version == block.RuleVersion);
        if (rule is null)
        {
            plan.Add(Diagnostics.Defect(
                "The open block " + block.BlockId + " was created by " + block.RuleKey + " version " + Diagnostics.Number(block.RuleVersion)
                + ", which is not in the release; its closes and remedies are not evaluated.",
                block.RuleKey,
                null));
            return null;
        }

        if (rule.Document.RuleType != RuleType.DeadlineFamily)
        {
            plan.Add(Diagnostics.Defect("The open block " + block.BlockId + " names a rule that is not a DeadlineFamily.", block.RuleKey, null));
            return null;
        }

        var facts = new FactReader(ctx);
        facts.TryRead(FactReader.ActionTypeCode, out _);
        facts.TryRead(FactReader.ActionBaseDate, out _);
        facts.Record("block.id", block.BlockId);
        return new RuleRun(ctx, rule, ctx.Action.BaseDate, facts);
    }

    /// <summary>The left-out member <paramref name="key"/> of an open block; null when none was left out, or when the block holds the member after all.</summary>
    private static LeftOutMember? LeftOutOf(OpenBlock block, IReadOnlyList<LeftOutMember> leftOut, string key) =>
        block.Members.Any(m => BlockKeys.IsMember(block.BlockId, m.MemberKey, key)) ? null : leftOut.FirstOrDefault(m => BlockKeys.IsMember(block.BlockId, m.MemberKey, key));

    private static MemberDates? BlockMember(OpenBlock block, IReadOnlyList<LeftOutMember> leftOut, string key, ActionRegarding? regarding, LocalDate actionBaseDate)
    {
        var member = block.Members.FirstOrDefault(m => BlockKeys.IsMember(block.BlockId, m.MemberKey, key));
        if (member is null)
        {
            return LeftOutOf(block, leftOut, key) is { } absent ? new MemberDates(null, absent.DueDate, null, block.BlockId) : null;
        }

        // The completion Action about the member records its completion date: the Action's base date (design 6.2, closedByAction).
        var completion = member.CompletionDate
            ?? (regarding is not null && BlockKeys.IsMember(block.BlockId, regarding.MemberKey, key) && regarding.Outcome != ContentCompletionOutcome.Missed
                ? actionBaseDate
                : null);
        return new MemberDates(member.ComputedDue, member.DueDate, completion);
    }

    private static CreateTaskIntent TaskIntent(RuleRun run, RuleTaskMember member, string memberKey, FormulaResult result, FactReader facts, string blockId, LocalDate effectiveDate, LocalDate? finalDue) => new()
    {
        IntentId = run.IntentIdOf(IntentKind.CreateTask, memberKey),
        MemberKey = memberKey,
        Gate = member.Gate,
        Trace = run.Trace(effectiveDate, result.Trace.Select(TraceStep.From).ToList(), facts.Read),
        EventKind = PlanEventKind.Task,
        TypeCode = member.TaskType,
        BlockId = blockId,
        ClosureGroup = member.ClosureGroup,
        TaskClass = member.Class,
        CloseMode = member.CloseMode,
        ComputedDate = result.Computed,
        DueDate = result.Due,
        RollReason = result.Reason is { } reason ? RuleExplainer.ExplainRollReason(PlanRollReason.From(reason)) : null,
        FinalDueDate = finalDue,
        Reminders = member.Reminders,
        Assignees = member.Assignees,
    };

    private static CloseTaskIntent CloseIntent(RuleRun run, OpenBlock block, string memberKey, IReadOnlyList<string> taskTypes, ContentCompletionOutcome outcome, ContentGate gate) => new()
    {
        IntentId = run.IntentIdOf(IntentKind.CloseTask, memberKey),
        MemberKey = memberKey,
        Gate = gate,
        Trace = run.Trace(run.Context.Action.BaseDate, [], run.Facts.Read),
        Disposition = CloseDisposition.Close,
        TaskTypes = taskTypes,
        Outcome = outcome,
    };

    /// <summary>
    /// One outcome of the rule as an intent (design 8.1): CreateEvent (a system Action), CloseEvent, SupersedeEvent, CreateRecord and
    /// CreateFamilyMembers, the outcome types a DeadlineFamily may use. Anything else is a content defect, reported in
    /// <paramref name="failures"/>. Member keys: the Action type code; <c>close:</c>, <c>supersede:</c> and the Task types;
    /// <c>record:</c> kind and relation; <c>family:</c> purpose; a repeated key gets <c>#n</c> (n = the outcome's position).
    /// </summary>
    private static PlanIntent? OutcomeIntent(RuleRun run, RuleOutcome outcome, int index, List<PlanDiagnostic> failures)
    {
        var key = run.Document.RuleKey;
        var trace = run.Trace(run.GoverningDate, [], run.Facts.Read);
        switch (outcome)
        {
            case CreateEventOutcome created:
                return Keyed(run, index, created.ActionTypeCode, IntentKind.CreateTask, memberKey => new CreateTaskIntent
                {
                    IntentId = run.IntentIdOf(IntentKind.CreateTask, memberKey),
                    MemberKey = memberKey,
                    Gate = created.Gate,
                    Trace = trace,
                    EventKind = PlanEventKind.SystemAction,
                    TypeCode = created.ActionTypeCode,
                    BaseDate = run.Context.Action.BaseDate,
                });

            case CloseEventOutcome close:
                return Keyed(run, index, "close:" + string.Join("+", close.TaskTypes), IntentKind.CloseTask, memberKey => new CloseTaskIntent
                {
                    IntentId = run.IntentIdOf(IntentKind.CloseTask, memberKey),
                    MemberKey = memberKey,
                    Gate = close.Gate,
                    Trace = trace,
                    Disposition = CloseDisposition.Close,
                    TaskTypes = close.TaskTypes,
                    Outcome = close.CloseOutcome,
                });

            case SupersedeEventOutcome supersede:
                return Keyed(run, index, "supersede:" + string.Join("+", supersede.TaskTypes), IntentKind.CloseTask, memberKey => new CloseTaskIntent
                {
                    IntentId = run.IntentIdOf(IntentKind.CloseTask, memberKey),
                    MemberKey = memberKey,
                    Gate = supersede.Gate,
                    Trace = trace,
                    Disposition = CloseDisposition.Supersede,
                    TaskTypes = supersede.TaskTypes,
                });

            case CreateRecordOutcome record:
                return Keyed(run, index, "record:" + record.RecordKind + ":" + record.Relation, IntentKind.CreateRecord, memberKey => new CreateRecordIntent
                {
                    IntentId = run.IntentIdOf(IntentKind.CreateRecord, memberKey),
                    MemberKey = memberKey,
                    Gate = record.Gate,
                    Trace = trace,
                    RecordKind = record.RecordKind,
                    FilingTypeCode = record.FilingTypeCode,
                    Relation = record.Relation,
                });

            case CreateFamilyMembersOutcome family:
                return Family(run, family, index, failures);

            default:
                failures.Add(Diagnostics.Defect("The outcome type " + outcome.Type + " is not an outcome of a DeadlineFamily rule.", key, null));
                return null;
        }
    }

    private static PlanIntent? Family(RuleRun run, CreateFamilyMembersOutcome family, int index, List<PlanDiagnostic> failures)
    {
        var key = run.Document.RuleKey;
        if (!run.Facts.TryRead(family.MemberSource, out var source))
        {
            failures.Add(Diagnostics.Missing([family.MemberSource], key, null));
            return null;
        }

        if (source.Kind is not (FactKind.Codes or FactKind.Null))
        {
            failures.Add(Diagnostics.Defect("The member source " + family.MemberSource + " is not a list of codes.", key, null));
            return null;
        }

        var codes = (source.Codes ?? []).Distinct(StringComparer.Ordinal).ToList();
        if (codes.Count == 0)
        {
            return null; // nothing to propose (open question: an empty list plans nothing)
        }

        var members = codes.Select(code => new PlannedFamilyMember
        {
            MemberKey = code,
            FilingTypeCode = family.FilingTypeOverrides?.FirstOrDefault(o => string.Equals(o.Office, code, StringComparison.Ordinal))?.FilingTypeCode ?? family.FilingTypeCode,
        }).ToList();

        var trace = run.Trace(run.GoverningDate, [], run.Facts.Read);
        return Keyed(run, index, "family:" + family.Purpose, IntentKind.CreateFamilyMembers, memberKey => new CreateFamilyMembersIntent
        {
            IntentId = run.IntentIdOf(IntentKind.CreateFamilyMembers, memberKey),
            MemberKey = memberKey,
            Gate = family.Gate,
            Trace = trace,
            Purpose = family.Purpose,
            MemberKeyKind = family.MemberKey,
            Relation = family.Relation,
            Members = members,
        });
    }

    // A key the rule's earlier outcomes of the same kind already used gets "#n", n the outcome's position (0-based), so ids never repeat.
    private static PlanIntent Keyed(RuleRun run, int index, string baseKey, IntentKind kind, Func<string, PlanIntent> build)
    {
        var earlier = (run.Document.Outcomes ?? []).Take(index).Count(o => OutcomeIntentMap.KindOf(o) == kind && BaseKey(o) == baseKey);
        var memberKey = earlier == 0 ? baseKey : baseKey + "#" + Diagnostics.Number(index);
        return build(memberKey);
    }

    private static string? BaseKey(RuleOutcome outcome) => outcome switch
    {
        CreateEventOutcome created => created.ActionTypeCode,
        CloseEventOutcome close => "close:" + string.Join("+", close.TaskTypes),
        SupersedeEventOutcome supersede => "supersede:" + string.Join("+", supersede.TaskTypes),
        CreateRecordOutcome record => "record:" + record.RecordKind + ":" + record.Relation,
        CreateFamilyMembersOutcome family => "family:" + family.Purpose,
        _ => null,
    };
}
