using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Evaluation.RuleTypes;

/// <summary>
/// Watch rules (design 6.3, schema $defs/watch): a silent-close window. The trigger creates one "expected by / lapses on" item, a Task
/// whose due date is the lapses-on date. A later confirming Action closes it as confirmed; its lapse closes it as lapsed and records the
/// rule's lapse Action. Either way the plan says which (FR-04: "closes silently with the reason recorded").
/// </summary>
/// <remarks>
/// <para><b>The item is a one-member block.</b> It is stamped with the block id of the creating Action and rule version
/// (<see cref="BlockKeys.BlockId"/>) and the member key <see cref="MemberKey"/>, so the host lists it like any open block and the lapse
/// arrives as the miss sweep's TaskMissed Action about that member (design 8.3).</para>
/// <para><b>On the trigger</b> the item is planned whole with the rule's outcomes (CreateEvent, CloseEvent), or not at all: when the
/// lapses-on date or an outcome cannot be planned, the plan says why and holds nothing of the rule (as for a DeadlineFamily block).</para>
/// <para><b>On a later Action</b> (<see cref="Resolve"/>, reached through <see cref="Evaluator.Evaluate"/>): a confirming Action
/// closes the item with the outcome Completed; a TaskMissed Action about the item closes it with the outcome NotApplicable and, when the
/// rule declares a lapse Action, records it as a system Action (<see cref="CreateTaskIntent"/> with
/// <see cref="PlanEventKind.SystemAction"/>, working decision Q-106-1). The close member keys end <c>/confirmed</c> and <c>/lapsed</c>.</para>
/// </remarks>
internal static class WatchEvaluator
{
    /// <summary>The member key of the watch item inside its block.</summary>
    internal const string MemberKey = "watch";

    /// <summary>The item a triggered Watch rule version plans, with its outcomes, or the reasons it plans nothing.</summary>
    internal static void Trigger(RuleRun run, PlanBuilder plan)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(plan);

        var rule = run.Document;
        var action = run.Context.Action;
        if (rule.Watch is not { } watch)
        {
            plan.Add(Diagnostics.Defect("A Watch rule has no watch part.", rule.RuleKey, null));
            return;
        }

        var failures = new List<PlanDiagnostic>();
        var facts = run.Facts.Fork();
        var result = FormulaEvaluator.Evaluate(watch.Formula, new FormulaScope
        {
            Run = run,
            Facts = facts,
            BaseDate = action.BaseDate,
            BaseDateName = FactReader.ActionBaseDate,
            Member = _ => null,
        });
        if (result.Diagnostic(rule.RuleKey, MemberKey) is { } diagnostic)
        {
            failures.Add(diagnostic);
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

        plan.Add(new CreateTaskIntent
        {
            IntentId = run.IntentIdOf(IntentKind.CreateTask, MemberKey),
            MemberKey = MemberKey,
            Gate = watch.Gate,
            Trace = run.Trace(run.GoverningDate, result.Trace.Select(TraceStep.From).ToList(), facts.Read),
            EventKind = PlanEventKind.Task,
            TypeCode = watch.TaskType,
            BlockId = BlockKeys.BlockId(action.ActionId, rule.RuleKey, rule.Version),
            TaskClass = watch.Class,
            CloseMode = watch.CloseMode,
            ComputedDate = result.Computed,
            DueDate = result.Due,
            RollReason = result.Reason is { } reason ? RuleExplainer.ExplainRollReason(PlanRollReason.From(reason)) : null,
            Reminders = watch.Reminders,
            Assignees = watch.Assignees,
        });
        plan.UsedCalendar(result.Calendar);
        plan.AddAll(outcomes);
    }

    /// <summary>
    /// What a later Action does to one open watch item created by <paramref name="rule"/>: close it as confirmed, close it as lapsed
    /// (and record the lapse Action), or nothing.
    /// </summary>
    internal static void Resolve(EvaluationContext ctx, OpenBlock block, CompiledRule rule, PlanBuilder plan)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(plan);

        var action = ctx.Action;
        if (rule.Document.Watch is not { } watch)
        {
            plan.Add(Diagnostics.Defect("The open watch " + block.BlockId + " names a rule with no watch part.", block.RuleKey, null));
            return;
        }

        var confirms = watch.ConfirmingActions.Contains(action.TypeCode, StringComparer.Ordinal);
        var lapses = action.Regarding is { } regarding
            && string.Equals(regarding.BlockId, block.BlockId, StringComparison.Ordinal)
            && string.Equals(regarding.MemberKey, MemberKey, StringComparison.Ordinal)
            && regarding.Outcome == ContentCompletionOutcome.Missed;
        if (!confirms && !lapses)
        {
            return;
        }

        var facts = new FactReader(ctx);
        facts.TryRead(FactReader.ActionTypeCode, out _);
        facts.TryRead(FactReader.ActionBaseDate, out _);
        facts.Record("block.id", block.BlockId);
        var run = new RuleRun(ctx, rule, action.BaseDate, facts);
        var trace = run.Trace(action.BaseDate, [], facts.Read);

        // A confirming Action wins over a lapse reported in the same Action: the office event is the stronger fact.
        var closeKey = block.BlockId + "/" + MemberKey + (confirms ? "/confirmed" : "/lapsed");
        plan.Add(new CloseTaskIntent
        {
            IntentId = run.IntentIdOf(IntentKind.CloseTask, closeKey),
            MemberKey = closeKey,

            // The item's own close mode decides whether a person confirms the close: quick closes automatically.
            Gate = watch.CloseMode == ContentCloseMode.Quick ? ContentGate.Auto : ContentGate.Confirm,
            Trace = trace,
            Disposition = CloseDisposition.Close,
            TaskTypes = [watch.TaskType],
            Outcome = confirms ? ContentCompletionOutcome.Completed : ContentCompletionOutcome.NotApplicable,
        });

        if (!confirms && watch.LapseAction is { } lapseAction)
        {
            plan.Add(new CreateTaskIntent
            {
                IntentId = run.IntentIdOf(IntentKind.CreateTask, lapseAction),
                MemberKey = lapseAction,
                Gate = ContentGate.Auto,
                Trace = trace,
                EventKind = PlanEventKind.SystemAction,
                TypeCode = lapseAction,
                BlockId = block.BlockId,
                BaseDate = action.BaseDate,
            });
        }
    }

    /// <summary>
    /// One outcome of a Watch rule as an intent: CreateEvent (a system Action with the Action's base date) and CloseEvent, the two
    /// types a Watch may use (validator, schema-v1 table). Anything else is a content defect. Member keys as for a DeadlineFamily: the
    /// Action type code, or <c>close:</c> and the Task types; a repeated key gets <c>#n</c>.
    /// </summary>
    private static PlanIntent? OutcomeIntent(RuleRun run, RuleOutcome outcome, int index, List<PlanDiagnostic> failures)
    {
        var trace = run.Trace(run.GoverningDate, [], run.Facts.Read);
        switch (outcome)
        {
            case CreateEventOutcome created:
                var createdKey = RuleTypeOutcomes.Key(run, index, created.ActionTypeCode, BaseKey);
                return new CreateTaskIntent
                {
                    IntentId = run.IntentIdOf(IntentKind.CreateTask, createdKey),
                    MemberKey = createdKey,
                    Gate = created.Gate,
                    Trace = trace,
                    EventKind = PlanEventKind.SystemAction,
                    TypeCode = created.ActionTypeCode,
                    BaseDate = run.Context.Action.BaseDate,
                };

            case CloseEventOutcome close:
                var closeKey = RuleTypeOutcomes.Key(run, index, "close:" + string.Join("+", close.TaskTypes), BaseKey);
                return new CloseTaskIntent
                {
                    IntentId = run.IntentIdOf(IntentKind.CloseTask, closeKey),
                    MemberKey = closeKey,
                    Gate = close.Gate,
                    Trace = trace,
                    Disposition = CloseDisposition.Close,
                    TaskTypes = close.TaskTypes,
                    Outcome = close.CloseOutcome,
                };

            default:
                failures.Add(Diagnostics.Defect("The outcome type " + outcome.Type + " is not an outcome of a Watch rule.", run.Document.RuleKey, null));
                return null;
        }
    }

    private static string? BaseKey(RuleOutcome outcome) => outcome switch
    {
        CreateEventOutcome created => created.ActionTypeCode,
        CloseEventOutcome close => "close:" + string.Join("+", close.TaskTypes),
        _ => null,
    };
}
