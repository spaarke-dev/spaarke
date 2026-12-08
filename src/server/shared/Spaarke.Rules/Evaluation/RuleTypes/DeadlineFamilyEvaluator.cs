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
/// exists in the block is not planned again.</para>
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
        var failures = new List<PlanDiagnostic>();
        foreach (var member in members)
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
                failures.Add(diagnostic);
                continue;
            }

            dated[member.Key] = (member, result, facts);
        }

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
            plan.Add(TaskIntent(run, member, result, facts, blockId, run.GoverningDate, finalDue));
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
                foreach (var closing in (group.ClosingActions ?? []).Where(c => string.Equals(c.ActionTypeCode, ctx.Action.TypeCode, StringComparison.Ordinal)))
                {
                    var taskTypes = members.Where(m => string.Equals(m.ClosureGroup, group.Code, StringComparison.Ordinal)).Select(m => m.TaskType).Distinct(StringComparer.Ordinal).ToList();
                    plan.Add(CloseIntent(run, block, BlockKeys.ClosureGroup(block.BlockId, group.Code, closing.Target), taskTypes, closing.CloseOutcome, group.CloseGate));
                }
            }

            foreach (var closing in (rule.BlockClosingActions ?? []).Where(c => string.Equals(c.ActionTypeCode, ctx.Action.TypeCode, StringComparison.Ordinal)))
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

            var existing = new HashSet<string>(block.Members.Select(m => m.MemberKey), StringComparer.Ordinal);
            foreach (var member in rule.Document.Members ?? [])
            {
                var regarding = action.Regarding is { } r && string.Equals(r.BlockId, block.BlockId, StringComparison.Ordinal) ? r : null;
                var (fires, fromAction) = member.Activation switch
                {
                    ActionActivation on => (string.Equals(on.ActionTypeCode, action.TypeCode, StringComparison.Ordinal), true),
                    MissedActivation on => (regarding is not null && string.Equals(regarding.MemberKey, on.Member, StringComparison.Ordinal) && regarding.Outcome == ContentCompletionOutcome.Missed, false),
                    OutcomeActivation on => (regarding is not null && string.Equals(regarding.MemberKey, on.Member, StringComparison.Ordinal) && regarding.Outcome == on.Outcome, false),
                    _ => (false, false),
                };
                if (!fires || existing.Contains(member.Key))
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
                    Member = key => BlockMember(block, key, regarding, action.BaseDate),
                };
                var result = FormulaEvaluator.Evaluate(member.Formula, scope);
                if (result.Diagnostic(rule.Document.RuleKey, member.Key) is { } diagnostic)
                {
                    plan.Add(diagnostic);
                    continue;
                }

                var finalDue = member.FinalDueMember is { } finalKey
                    ? block.Members.FirstOrDefault(m => string.Equals(m.MemberKey, finalKey, StringComparison.Ordinal))?.DueDate
                    : null;
                plan.Add(TaskIntent(run, member, result, facts, block.BlockId, action.BaseDate, finalDue));
                plan.UsedCalendar(result.Calendar);
            }
        }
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

    private static MemberDates? BlockMember(OpenBlock block, string key, ActionRegarding? regarding, LocalDate actionBaseDate)
    {
        var member = block.Members.FirstOrDefault(m => string.Equals(m.MemberKey, key, StringComparison.Ordinal));
        if (member is null)
        {
            return null;
        }

        // The completion Action about the member records its completion date: the Action's base date (design 6.2, closedByAction).
        var completion = member.CompletionDate
            ?? (regarding is not null && string.Equals(regarding.MemberKey, key, StringComparison.Ordinal) && regarding.Outcome != ContentCompletionOutcome.Missed
                ? actionBaseDate
                : null);
        return new MemberDates(member.ComputedDue, member.DueDate, completion);
    }

    private static CreateTaskIntent TaskIntent(RuleRun run, RuleTaskMember member, FormulaResult result, FactReader facts, string blockId, LocalDate effectiveDate, LocalDate? finalDue) => new()
    {
        IntentId = run.IntentIdOf(IntentKind.CreateTask, member.Key),
        MemberKey = member.Key,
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
