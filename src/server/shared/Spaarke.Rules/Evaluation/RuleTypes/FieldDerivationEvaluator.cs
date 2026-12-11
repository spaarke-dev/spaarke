using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Evaluation.RuleTypes;

/// <summary>
/// FieldDerivation rules (design 6.5, 8.1 UpdateField): allow-listed field writes on an Action, from a literal (a stage code, a flag,
/// a number) or from a date formula (expiry = filing + 20 years; the next term's expiry on a renewal filed, design 8.8).
/// </summary>
/// <remarks>
/// <para>Each <c>UpdateField</c> outcome becomes one <see cref="UpdateFieldIntent"/>, in declared order. A date value is the formula's
/// due date (its roll is the rule's: <c>none</c> keeps the computed date) with the formula's steps in the trace; a literal carries the
/// facts the match read. The allow-list and the trust order are the executor's (task 404): the plan only says what the rule derived.</para>
/// <para>The rule is planned whole or not at all: an outcome that is not an UpdateField, a value that does not fit its kind, or a date
/// that cannot be derived (missing fact, content defect, roll outside coverage) plans nothing of the rule, and the plan says why.</para>
/// </remarks>
internal static class FieldDerivationEvaluator
{
    /// <summary>The field writes a triggered FieldDerivation rule version plans, or the reasons it plans nothing.</summary>
    internal static void Trigger(RuleRun run, PlanBuilder plan)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(plan);

        var rule = run.Document;
        var intents = new List<PlanIntent>();
        var calendars = new List<string>();
        var failures = new List<PlanDiagnostic>();
        foreach (var (outcome, index) in (rule.Outcomes ?? []).Select((outcome, index) => (outcome, index)))
        {
            if (outcome is not UpdateFieldOutcome update)
            {
                failures.Add(Diagnostics.Defect("The outcome type " + outcome.Type + " is not an outcome of a FieldDerivation rule.", rule.RuleKey, null));
                continue;
            }

            var memberKey = RuleTypeOutcomes.Key(run, index, update.Field, o => (o as UpdateFieldOutcome)?.Field);
            if (update.ValueKind == RuleValueKind.Date)
            {
                if (Date(run, update, memberKey, failures) is { } dated)
                {
                    intents.Add(dated.Intent);
                    if (dated.Calendar is { } calendar)
                    {
                        calendars.Add(calendar);
                    }
                }

                continue;
            }

            if (update.Formula is not null || update.Value is not { } value || !Fits(update.ValueKind, value))
            {
                failures.Add(Diagnostics.Defect(
                    "The field write to " + update.Field + " is a " + update.ValueKind + " write but does not carry exactly one value of that kind.",
                    rule.RuleKey,
                    memberKey));
                continue;
            }

            intents.Add(new UpdateFieldIntent
            {
                IntentId = run.IntentIdOf(IntentKind.UpdateField, memberKey),
                MemberKey = memberKey,
                Gate = update.Gate,
                Trace = run.Trace(run.GoverningDate, [], run.Facts.Read),
                Field = update.Field,
                ValueKind = update.ValueKind,
                Value = value,
            });
        }

        if (failures.Count > 0)
        {
            plan.AddAll(failures);
            return;
        }

        plan.AddAll(intents);
        plan.UsedCalendars(calendars);
    }

    private static (UpdateFieldIntent Intent, string? Calendar)? Date(RuleRun run, UpdateFieldOutcome update, string memberKey, List<PlanDiagnostic> failures)
    {
        if (update.Formula is not { } formula || update.Value is not null)
        {
            failures.Add(Diagnostics.Defect("The date write to " + update.Field + " carries no formula, or also a literal.", run.Document.RuleKey, memberKey));
            return null;
        }

        var facts = run.Facts.Fork();
        var result = FormulaEvaluator.Evaluate(formula, new FormulaScope
        {
            Run = run,
            Facts = facts,
            BaseDate = run.Context.Action.BaseDate,
            BaseDateName = FactReader.ActionBaseDate,
            Member = _ => null,
        });
        if (result.Diagnostic(run.Document.RuleKey, memberKey) is { } diagnostic)
        {
            failures.Add(diagnostic);
            return null;
        }

        var intent = new UpdateFieldIntent
        {
            IntentId = run.IntentIdOf(IntentKind.UpdateField, memberKey),
            MemberKey = memberKey,
            Gate = update.Gate,
            Trace = run.Trace(run.GoverningDate, result.Trace.Select(TraceStep.From).ToList(), facts.Read),
            Field = update.Field,
            ValueKind = RuleValueKind.Date,
            DateValue = result.Due,
        };
        return (intent, result.Calendar);
    }

    private static bool Fits(RuleValueKind kind, RuleOutcomeValue value) => kind switch
    {
        RuleValueKind.Code => value.Text is not null,
        RuleValueKind.Boolean => value.Boolean is not null,
        RuleValueKind.Integer => value.Integer is not null,
        _ => false,
    };
}

/// <summary>
/// The member key of a rule outcome that is not a block member (design 8.1, task 107): the key the outcome is known by (an Action type
/// code, <c>close:</c> and the Task types, a field path, a template). A key an earlier outcome of the same intent kind already used gets
/// <c>#n</c>, n the outcome's position (0-based), so intent ids never repeat inside one rule.
/// </summary>
internal static class RuleTypeOutcomes
{
    internal static string Key(RuleRun run, int index, string baseKey, Func<RuleOutcome, string?> baseKeyOf)
    {
        var outcomes = run.Document.Outcomes ?? [];
        var kind = OutcomeIntentMap.KindOf(outcomes[index]);
        var earlier = outcomes.Take(index).Count(o => OutcomeIntentMap.KindOf(o) == kind && string.Equals(baseKeyOf(o), baseKey, StringComparison.Ordinal));
        return earlier == 0 ? baseKey : baseKey + "#" + Diagnostics.Number(index);
    }
}
