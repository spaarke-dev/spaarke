using Spaarke.Rules.Evaluation.RuleTypes;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Evaluation;

/// <summary>
/// The rule evaluator (spec FR-03): facts, the Action, the compiled rules, the calendars and parameters, the catalog, a settings
/// snapshot and an as-of date in; an <see cref="OutcomePlan"/> out. Pure: no I/O, no clock, no culture. The same inputs give a
/// byte-identical plan (<see cref="PlanJson.Canonical"/>), whatever order the rules come in.
/// </summary>
/// <remarks>
/// <para><b>One entry point.</b> <see cref="Evaluate"/> is the only way to evaluate an Action (review R3b-6, working decision
/// Q-108-1): every host, the CLI golden suite and the BFF get the same behaviour. It evaluates the Action the way design 8.8 and
/// FR-04 require, in three steps:</para>
/// <list type="number">
/// <item>Milestone anchors: when the Action type is a milestone (<see cref="EvaluationContext.Catalog"/> <c>recordsFact</c>), the fact
/// it records is the Action's base date for this evaluation, even if the right's snapshot does not have it yet (late-arriving asset
/// dates, FR-04). With no catalog, nothing is overlaid.</item>
/// <item>The FieldDerivation rules the Action triggers are evaluated first. The asset fields they write are then read with their new
/// values by the other rules of the same Action: <c>TM.RENEWAL.FILED</c> advances <c>asset.dates.expiry</c> and the next-renewal rule
/// anchors on the advanced date, not the old one and not the completion date (design 8.8). Two derivations that write different values
/// to one field plan no write to it (review R3b-5) and make it null, so a rule anchored on it reports the missing fact rather than
/// guess; the plan says which rules conflict.</item>
/// <item>The other rules and the open blocks are evaluated with those facts; open watch items (blocks created by a Watch rule) are
/// resolved by the Watch evaluator (confirmed or lapsed, design 6.3).</item>
/// </list>
/// <para><b>Order of the plan.</b> The field writes; then the watch closes and lapse Actions; then the closes the Action makes in the
/// right's other open blocks, the remedy members it activates there, and the outcomes of the rules it triggers: slot order (ordinal),
/// the hit policy's order inside a slot, each rule's members in declared order and then its outcomes in declared order.</para>
/// <para><b>Nothing is guessed.</b> A missing fact, a hit-policy conflict, content that cannot be evaluated and a roll outside the
/// calendar's coverage are <see cref="PlanDiagnostic"/>s with no intent (FR-03).</para>
/// <para>It is one evaluation: nothing here chains a planned system Action into a further evaluation (loop control is the executor's,
/// design 8.2).</para>
/// </remarks>
public static class Evaluator
{
    /// <summary>Evaluates one Action and returns its plan (see the remarks).</summary>
    public static OutcomePlan Evaluate(EvaluationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(context.Action);

        var diagnostics = new List<PlanDiagnostic>();
        var facts = context.Facts;

        // 1. Milestone anchors: the Action records its asset date.
        if (context.Catalog?.FindActionType(context.Action.TypeCode) is { Kind: CatalogActionKind.Milestone, RecordsFact: { } recorded })
        {
            facts = Overlay(facts, [new KeyValuePair<string, FactValue>(recorded, FactValue.OfDate(context.Action.BaseDate))]);
        }

        // 2. Field derivations first; their writes are the facts the other rules read.
        var derivations = EvaluatePass(With(context, facts, context.Rules.Where(IsDerivation).ToList(), [], []));
        var (written, conflicted, conflicts) = Written(derivations);
        diagnostics.AddRange(conflicts);
        facts = Overlay(facts, written);

        // 3. The rest, and the open watch items.
        var watchRules = new Dictionary<OpenBlock, CompiledRule>();
        var blocks = new List<OpenBlock>();
        foreach (var block in context.OpenBlocks)
        {
            var rule = context.Rules.FirstOrDefault(r => string.Equals(r.Document.RuleKey, block.RuleKey, StringComparison.Ordinal) && r.Document.Version == block.RuleVersion);
            if (rule?.Document.RuleType == RuleType.Watch)
            {
                watchRules[block] = rule;
            }
            else
            {
                blocks.Add(block);
            }
        }

        var rest = With(context, facts, context.Rules.Where(r => !IsDerivation(r)).ToList(), blocks, context.LeftOut);
        var watches = new PlanBuilder();
        foreach (var (block, rule) in watchRules.OrderBy(w => w.Key.BlockId, StringComparer.Ordinal).ThenBy(w => w.Key.RuleKey, StringComparer.Ordinal).ThenBy(w => w.Key.RuleVersion))
        {
            WatchEvaluator.Resolve(rest, block, rule, watches);
        }

        var main = EvaluatePass(rest);

        var plan = new OutcomePlan
        {
            SchemaVersion = OutcomePlan.SupportedSchemaVersion,
            Source = new PlanSource { ActionId = context.Action.ActionId, ActionTypeCode = context.Action.TypeCode },
            AsOf = context.AsOf,
            Release = context.Settings.Release,
            EngineVersion = context.Settings.EngineVersion,
            CalendarVersions = derivations.CalendarVersions.Concat(watches.CalendarVersions).Concat(main.CalendarVersions)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(),

            // A conflicting field is written by no one: the executor must not apply either value (review R3b-5).
            Intents = [.. derivations.Intents.Where(i => i is not UpdateFieldIntent write || !conflicted.Contains(write.Field)), .. watches.Intents, .. main.Intents],
            Diagnostics = [.. diagnostics, .. derivations.Diagnostics, .. watches.Diagnostics, .. main.Diagnostics],
            PassedOver = main.PassedOver,
            Series = main.Series,
        };

        // A plan that breaks its own invariants is an engine defect: fail loudly rather than hand it to the executor.
        plan.Validate();
        return plan;
    }

    /// <summary>
    /// One pass over the rules the Action triggers and the open blocks of <paramref name="context"/>, as they are: no milestone overlay,
    /// no derivations first, and a watch's block is a content defect. Internal: callers outside the core use <see cref="Evaluate"/>.
    /// </summary>
    internal static OutcomePlan EvaluatePass(EvaluationContext context)
    {
        var plan = new PlanBuilder();
        DeadlineFamilyEvaluator.Closes(context, plan);
        DeadlineFamilyEvaluator.Remedies(context, plan);

        foreach (var slot in HitPolicies.Resolve(RuleMatcher.Decide(context)))
        {
            plan.AddAll(slot.Diagnostics);
            foreach (var winner in slot.Winners)
            {
                Dispatch(winner.Run!, plan);
            }
        }

        var result = new OutcomePlan
        {
            SchemaVersion = OutcomePlan.SupportedSchemaVersion,
            Source = new PlanSource { ActionId = context.Action.ActionId, ActionTypeCode = context.Action.TypeCode },
            AsOf = context.AsOf,
            Release = context.Settings.Release,
            EngineVersion = context.Settings.EngineVersion,
            CalendarVersions = plan.CalendarVersions,
            Intents = plan.Intents.ToList(),
            Diagnostics = plan.Diagnostics.ToList(),
            PassedOver = plan.PassedOver.ToList(),
            Series = plan.Series.ToList(),
        };

        result.Validate();
        return result;
    }

    private static void Dispatch(RuleRun run, PlanBuilder plan)
    {
        switch (run.Document.RuleType)
        {
            case RuleType.DeadlineFamily:
                DeadlineFamilyEvaluator.Trigger(run, plan);
                break;

            case RuleType.Watch:
                WatchEvaluator.Trigger(run, plan);
                break;

            case RuleType.FieldDerivation:
                FieldDerivationEvaluator.Trigger(run, plan);
                break;

            case RuleType.Notice:
                NoticeEvaluator.Trigger(run, plan);
                break;

            case RuleType.CycleSchedule:
                CycleScheduleEvaluator.Trigger(run, plan);
                break;

            default:
                plan.Add(Diagnostics.Defect("The rule type " + run.Document.RuleType + " is not known to this engine.", run.Document.RuleKey, null));
                break;
        }
    }

    private static bool IsDerivation(CompiledRule rule) => rule.Document.RuleType == RuleType.FieldDerivation;

    private static EvaluationContext With(EvaluationContext context, FactSnapshot facts, IReadOnlyList<CompiledRule> rules, IReadOnlyList<OpenBlock> blocks, IReadOnlyList<LeftOutBlock> leftOut) => new()
    {
        Action = context.Action,
        Facts = facts,
        Rules = rules,
        Calendars = context.Calendars,
        Parameters = context.Parameters,
        Settings = context.Settings,
        AsOf = context.AsOf,
        CalendarKnownAt = context.CalendarKnownAt,
        OpenBlocks = blocks,
        LeftOut = leftOut,
        Catalog = context.Catalog,
    };

    /// <summary>
    /// The values the planned field writes give, field order (ordinal). A field written with two different values is null, is in
    /// <c>Conflicted</c>, and has a content-defect diagnostic naming the rules.
    /// </summary>
    private static (List<KeyValuePair<string, FactValue>> Written, HashSet<string> Conflicted, List<PlanDiagnostic> Conflicts) Written(OutcomePlan derivations)
    {
        var written = new List<KeyValuePair<string, FactValue>>();
        var conflicted = new HashSet<string>(StringComparer.Ordinal);
        var conflicts = new List<PlanDiagnostic>();
        foreach (var field in derivations.Intents.OfType<UpdateFieldIntent>().GroupBy(w => w.Field, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var values = field.Select(Value).ToList();
            var texts = values.Select(v => v.Kind + ":" + v.ToTraceText()).Distinct(StringComparer.Ordinal).ToList();
            if (texts.Count == 1)
            {
                written.Add(new KeyValuePair<string, FactValue>(field.Key, values[0]));
                continue;
            }

            written.Add(new KeyValuePair<string, FactValue>(field.Key, FactValue.Null));
            conflicted.Add(field.Key);
            conflicts.Add(Diagnostics.Defect(
                "The rules " + string.Join(", ", field.Select(w => w.Rule.RuleKey).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
                + " derive different values for " + field.Key + "; no write to it is planned, and rules of this Action that read it see no value.",
                field.First().Rule.RuleKey,
                field.First().MemberKey));
        }

        return (written, conflicted, conflicts);
    }

    private static FactValue Value(UpdateFieldIntent write) => write.ValueKind switch
    {
        RuleValueKind.Date => FactValue.OfDate(write.DateValue),
        RuleValueKind.Code when write.Value?.Text is { } text => FactValue.OfText(text),
        RuleValueKind.Boolean when write.Value?.Boolean is { } flag => FactValue.OfBoolean(flag),
        RuleValueKind.Integer when write.Value?.Integer is { } number => FactValue.OfInteger(number),
        _ => FactValue.Null,
    };

    private static FactSnapshot Overlay(FactSnapshot facts, IReadOnlyList<KeyValuePair<string, FactValue>> values)
    {
        if (values.Count == 0)
        {
            return facts;
        }

        var map = new SortedDictionary<string, FactValue>(StringComparer.Ordinal);
        foreach (var name in facts.Names)
        {
            facts.TryGet(name, out var value);
            map[name] = value;
        }

        foreach (var (name, value) in values)
        {
            map[name] = value;
        }

        return FactSnapshot.Create(map, facts.Links);
    }
}
