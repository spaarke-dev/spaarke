using System.Globalization;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Analysis;

// SA101..SA105: a rule that can never fire, and a member that can never start.
public static partial class StructuralChecks
{
    /// <summary>
    /// SA105: two documents with the same rule key and version. The document whose source sorts first (ordinal) is the original and
    /// every other is reported, so the report does not depend on the order the files were handed over in.
    /// </summary>
    private static void CheckDuplicateVersions(RunContext context)
    {
        var groups = context.Rules
            .GroupBy(r => r.Rule.RuleKey + "\u0001" + r.Rule.Version.ToString(CultureInfo.InvariantCulture), StringComparer.Ordinal)
            .Where(g => g.Count() > 1);
        foreach (var group in groups)
        {
            var ordered = group.OrderBy(r => r.Source, StringComparer.Ordinal).ToList();
            var first = ordered[0];
            var where = first.Source.Length == 0 ? "another document" : first.Source;
            var version = first.Rule.Version.ToString(CultureInfo.InvariantCulture);
            foreach (var duplicate in ordered.Skip(1))
            {
                context.Add(duplicate, DuplicateRuleVersion, "/version", "rule " + duplicate.Rule.RuleKey + " version " + version + " is already defined in " + where, duplicate.Rule.RuleKey);
            }
        }
    }

    private static void CheckReachability(RunContext context)
    {
        foreach (var rule in context.Rules)
        {
            CheckUnsatisfiableTests(context, rule);
            if (context.Catalog is null)
            {
                continue;
            }

            if (rule.Rule.Match.Trigger is ActionTypeTrigger trigger && context.Catalog.FindActionType(trigger.Code) is { } action)
            {
                CheckTriggerScope(context, rule, action);
                if (context.IsNeverRecorded(action))
                {
                    context.Add(rule, TriggerNeverRecorded, "/match/trigger", "trigger '" + action.Code + "' is a completion Action type, and no Task type of the release records it", action.Code);
                }
            }

            CheckActivations(context, rule);
        }
    }

    /// <summary>SA101: the rule's offices and IP types against the trigger Action type's. ANY meets every office.</summary>
    private static void CheckTriggerScope(RunContext context, RuleView rule, CatalogActionType action)
    {
        var scope = rule.Rule.Scope;
        var officesMeet = scope.Offices.Contains("ANY", StringComparer.Ordinal)
                          || action.Scope.Offices.Contains("ANY", StringComparer.Ordinal)
                          || scope.Offices.Intersect(action.Scope.Offices, StringComparer.Ordinal).Any();
        var ipTypesMeet = scope.IpTypes.Intersect(action.Scope.IpTypes).Any();
        if (!officesMeet || !ipTypesMeet)
        {
            context.Add(
                rule,
                TriggerScopeDisjoint,
                "/scope",
                "the rule applies to " + (officesMeet ? "IP types the trigger Action type '" + action.Code + "' does not apply to" : "offices the trigger Action type '" + action.Code + "' does not apply to") + ", so it can never fire",
                action.Code);
        }
    }

    /// <summary>SA104: a member that starts on Outcome(member, value) needs the member's Task type to be closable with that outcome.</summary>
    private static void CheckActivations(RunContext context, RuleView rule)
    {
        var members = rule.Rule.Members;
        for (var i = 0; i < (members?.Count ?? 0); i++)
        {
            if (members![i].Activation is not OutcomeActivation activation
                || activation.Outcome == ContentCompletionOutcome.Missed)
            {
                // Missed is always the system TaskMissed Action; no Task type lists it.
                continue;
            }

            var source = members.FirstOrDefault(m => string.Equals(m.Key, activation.Member, StringComparison.Ordinal));
            if (source is not null
                && context.Catalog!.FindTaskType(source.TaskType) is { } taskType
                && taskType.FindOutcome(activation.Outcome) is null)
            {
                context.Add(
                    rule,
                    ActivationNeverReached,
                    Item("/members", i) + "/activation/outcome",
                    "member '" + members[i].Key + "' starts when '" + activation.Member + "' closes as " + activation.Outcome + ", but Task type '" + taskType.Code + "' cannot be closed that way",
                    activation.Outcome.ToString());
            }
        }
    }
}
