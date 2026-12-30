using Spaarke.Rules.Model;

namespace Spaarke.Rules.Explanation;

/// <summary>
/// A rule version as controlled English (FR-09): produced by code from the rule body, never by a model, so a reviewer reads exactly
/// what executes (design 7.3). Every rendering names the rule key, version, release, assurance tier and sources, in that order, before
/// anything else.
/// </summary>
internal static class RuleText
{
    internal const string NoRelease = "none (not from a release bundle)";

    internal static string Release(string? release) => string.IsNullOrWhiteSpace(release) ? NoRelease : ExplanationFormat.Text(release);

    internal static string Render(RuleDocument rule, string? release, string? contentHash)
    {
        ArgumentNullException.ThrowIfNull(rule);

        // The tier first: a rule with no readable tier is refused before any line of it is written.
        var tier = AssuranceText.For(rule.Assurance);

        var lines = new ExplanationLines();
        lines.Add("Rule " + rule.RuleKey + " version " + ExplanationFormat.Number(rule.Version));
        lines.Add("Title: " + ExplanationFormat.Text(rule.Title));
        lines.Add("Release: " + Release(release));
        if (!string.IsNullOrEmpty(contentHash))
        {
            lines.Add("Content hash: " + contentHash);
        }

        lines.Add("Assurance: " + tier);
        AddOrigin(rule, lines);
        lines.Add("Sources: " + SourceSummary(rule.Sources.Count));
        lines.AddAll(Sources(rule.Sources), 1);
        lines.Add(string.Empty);

        lines.Add("Rule type: " + RuleTypeText(rule.RuleType));
        lines.Add("Domain: " + ExplanationFormat.Text(rule.Domain.Value));
        if (rule.Domain.UnknownDiagnostic is { } unknownDomain)
        {
            lines.Add("Note: " + ExplanationFormat.Text(unknownDomain));
        }

        lines.Add("Applies to: offices " + ExplanationFormat.Codes(rule.Scope.Offices) + "; IP types "
            + (rule.Scope.IpTypes.Count == 0 ? "(none)" : string.Join(", ", rule.Scope.IpTypes.Select(ExplanationFormat.IpType))));
        lines.Add("Effective: from " + ExplanationFormat.Date(rule.Effective.From)
            + (rule.Effective.To is { } to ? " to " + ExplanationFormat.Date(to) + " inclusive" : ", with no end date"));
        lines.Add("This version is chosen by " + GoverningDate(rule.GoverningDate));
        lines.Add(string.Empty);

        AddMatch(rule, lines);
        lines.Add(string.Empty);
        lines.Add("Hit policy: " + HitPolicy(rule));

        switch (rule.RuleType)
        {
            case RuleType.DeadlineFamily:
                AddBlock(rule, lines);
                break;
            case RuleType.Watch:
                AddWatch(rule, lines);
                break;
            case RuleType.CycleSchedule:
                AddCycle(rule, lines);
                break;
            case RuleType.FieldDerivation:
            case RuleType.Notice:
                break;
            default:
                throw new ExplanationException("The rule type is not one of the five rule types.");
        }

        if (rule.Outcomes is { Count: > 0 } outcomes)
        {
            lines.Add(string.Empty);
            lines.Add("Outcomes, in this order:");
            for (var i = 0; i < outcomes.Count; i++)
            {
                var outcome = OutcomeText.Outcome(outcomes[i]);
                lines.Add(ExplanationFormat.Number(i + 1) + ". " + outcome[0], 1);
                lines.AddAll(outcome.Skip(1), 2);
            }
        }

        return lines.Join();
    }

    internal static string SourceSummary(int count) =>
        count == 0 ? "none cited (this draft cites no authority)" : ExplanationFormat.Plural(count, "authority cited", "authorities cited");

    internal static IReadOnlyList<string> Sources(IReadOnlyList<RuleSourceCitation> sources)
    {
        var lines = new ExplanationLines();
        for (var i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            var text = source.Locator + " (" + source.AuthorityCode
                + (string.IsNullOrEmpty(source.Edition) ? string.Empty : ", edition " + source.Edition) + "), supports "
                + ExplanationFormat.CitationPart(source.Part) + (string.IsNullOrEmpty(source.Member) ? string.Empty : " of member " + source.Member);
            lines.Add(ExplanationFormat.Number(i + 1) + ". " + ExplanationFormat.Text(text));
            if (!string.IsNullOrEmpty(source.Quote))
            {
                lines.Add("Quote: " + ExplanationFormat.Quoted(source.Quote), 1);
            }

            if (!string.IsNullOrEmpty(source.Url))
            {
                lines.Add("Link: " + source.Url, 1);
            }
        }

        return lines.ToList();
    }

    private static void AddOrigin(RuleDocument rule, ExplanationLines lines)
    {
        if (rule.MigratedFrom is { Count: > 0 } migrated)
        {
            lines.Add("Assembled from the legacy rules " + string.Join(", ", migrated.Select(id => ExplanationFormat.Number(id))));
        }

        if (rule.HeliosFrom is { Count: > 0 } helios)
        {
            lines.Add("Assembled from the Helios seed records " + string.Join(", ", helios));
        }

        if (rule.MigrationConfidence is { } confidence)
        {
            lines.Add("Migration confidence: " + confidence switch
            {
                RuleMigrationConfidence.High => "high",
                RuleMigrationConfidence.Medium => "medium",
                RuleMigrationConfidence.Low => "low",
                _ => throw new ExplanationException("The migration confidence is not one of high, medium or low."),
            });
        }

        if (rule.Gaps is { Count: > 0 } gaps)
        {
            lines.Add("Open gaps that affect this rule: " + string.Join(", ", gaps));
        }
    }

    private static string RuleTypeText(RuleType type) => type switch
    {
        RuleType.DeadlineFamily => "DeadlineFamily (a block of related Tasks created from one trigger)",
        RuleType.Watch => "Watch (an expected-by item that closes silently when nothing is wrong, or lapses)",
        RuleType.CycleSchedule => "CycleSchedule (a recurring obligation from an asset date: renewals, annuities, maintenance fees)",
        RuleType.FieldDerivation => "FieldDerivation (writes allow-listed asset fields)",
        RuleType.Notice => "Notice (notifies a role or drafts an email)",
        _ => throw new ExplanationException("The rule type is not one of the five rule types."),
    };

    private static string GoverningDate(RuleGoverningDate date) => date.Kind switch
    {
        RuleGoverningDateKind.ActionBaseDate => "the base date of the triggering Action",
        RuleGoverningDateKind.AssetDate => "the asset date " + (string.IsNullOrEmpty(date.Fact) ? "(not stated)" : date.Fact),
        RuleGoverningDateKind.CycleDate => "the cycle date of the period",
        _ => throw new ExplanationException("The governing date kind is not one of the closed set."),
    };

    private static void AddMatch(RuleDocument rule, ExplanationLines lines)
    {
        lines.Add("When this rule applies:");
        var trigger = "It applies when " + MatchText.Trigger(rule.Match.Trigger);
        if (rule.Match.Tests.Count == 0)
        {
            lines.Add(trigger + ", with no further conditions.", 1);
            return;
        }

        lines.Add(trigger + " and all of these hold:", 1);
        foreach (var test in rule.Match.Tests)
        {
            lines.Add("- " + MatchText.Test(test), 2);
        }
    }

    private static string HitPolicy(RuleDocument rule) => rule.HitPolicy switch
    {
        RuleHitPolicy.Unique => "Unique in the slot " + rule.Slot + ": at most one rule of the slot may match, and more than one is a conflict that produces no outcomes",
        RuleHitPolicy.Priority => "Priority in the slot " + rule.Slot + ": when several rules of the slot match, the one with the highest priority number wins"
            + (rule.Priority is { } priority ? " (this rule: " + ExplanationFormat.Number(priority) + ")" : " (no priority is stated for this rule)"),
        RuleHitPolicy.Collect => "Collect in the slot " + rule.Slot + ": every matching rule of the slot contributes its outcomes",
        _ => throw new ExplanationException("The hit policy is not one of Unique, Priority or Collect."),
    };

    private static void AddBlock(RuleDocument rule, ExplanationLines lines)
    {
        var members = rule.Members ?? [];
        lines.Add(string.Empty);
        lines.Add(members.Count == 0
            ? "Tasks created: none (this rule has no members)"
            : "Tasks created together as one block (" + ExplanationFormat.Plural(members.Count, "member", "members") + "):");
        for (var i = 0; i < members.Count; i++)
        {
            AddMember(members[i], i + 1, lines);
        }

        if (rule.ClosureGroups is { Count: > 0 } groups)
        {
            lines.Add(string.Empty);
            lines.Add("How the Tasks close:");
            foreach (var group in groups)
            {
                AddClosureGroup(group, lines);
            }
        }

        if (rule.BlockClosingActions is { Count: > 0 } blockClosing)
        {
            lines.Add(string.Empty);
            lines.Add("Actions that close every open member of the whole block:");
            foreach (var action in blockClosing)
            {
                lines.Add("- " + action.ActionTypeCode + " closes them as " + ExplanationFormat.Outcome(action.CloseOutcome), 1);
            }
        }
    }

    private static void AddMember(RuleTaskMember member, int number, ExplanationLines lines)
    {
        lines.Add(ExplanationFormat.Number(number) + ". Member " + member.Key + ": Task type " + member.TaskType + ", "
            + ExplanationFormat.TaskClass(member.Class) + ", closure group " + member.ClosureGroup + ".", 1);
        lines.Add("Created: " + Activation(member.Activation) + "; gate " + ExplanationFormat.Gate(member.Gate), 2);
        lines.Add("Close mode: " + ExplanationFormat.CloseMode(member.CloseMode, member.DecisionFlow), 2);
        if (member.Terminal)
        {
            lines.Add("This member is the statutory bar of its group.", 2);
        }

        if (!string.IsNullOrEmpty(member.FinalDueMember))
        {
            lines.Add("Its final due date is the due date of member " + member.FinalDueMember + ".", 2);
        }

        if (!string.IsNullOrEmpty(member.Reminders))
        {
            lines.Add("Reminders: " + member.Reminders, 2);
        }

        lines.Add("How the date is worked out:", 2);
        lines.AddAll(StepText.Formula(member.Formula), 3);
    }

    private static string Activation(RuleActivation activation) => activation switch
    {
        TriggerActivation => "together with the block, when the trigger fires",
        ActionActivation action => "when the Action " + action.ActionTypeCode + " is recorded",
        MissedActivation missed => "when member " + missed.Member + "'s date has passed", // owner decision 2026-12-14: never "missed"
        OutcomeActivation outcome => "when member " + outcome.Member + " is closed as " + ExplanationFormat.Outcome(outcome.Outcome),
        _ => throw new ExplanationException("There is no template for the activation type " + activation.GetType().Name + "."),
    };

    private static void AddClosureGroup(RuleClosureGroup group, ExplanationLines lines)
    {
        var policy = group.Policy switch
        {
            RuleClosurePolicy.FirstCompletes => "completing any member closes the rest of the group as Closed by block",
            RuleClosurePolicy.Each => "each member closes on its own",
            RuleClosurePolicy.ClosedByAction => "a later Action closes the group",
            _ => throw new ExplanationException("The closure policy is not one of firstCompletes, each or closedByAction."),
        };
        lines.Add("- Group " + group.Code + ": " + policy + "; automatic closes use the gate " + ExplanationFormat.Gate(group.CloseGate), 1);
        if (group.Inferred)
        {
            lines.Add(group.Reviewed
                ? "This group was inferred by migration and a reviewer has confirmed it."
                : "This group was inferred by migration and has not been reviewed.", 2);
        }

        foreach (var action in group.ClosingActions ?? [])
        {
            var target = action.Target switch
            {
                RuleClosingTarget.AllOpen => "all open members",
                RuleClosingTarget.EarliestOpen => "the earliest open member",
                _ => throw new ExplanationException("The closing target is not one of allOpen or earliestOpen."),
            };
            var date = action.CloseOutcome is ContentCompletionOutcome.Completed or ContentCompletionOutcome.Extended
                ? ", with the Action's base date as the completion date"
                : string.Empty;
            lines.Add("The Action " + action.ActionTypeCode + " closes " + target + " as " + ExplanationFormat.Outcome(action.CloseOutcome) + date + ".", 2);
        }
    }

    private static void AddWatch(RuleDocument rule, ExplanationLines lines)
    {
        lines.Add(string.Empty);
        if (rule.Watch is not { } watch)
        {
            lines.Add("Watch: none (this rule has no watch)");
            return;
        }

        lines.Add("Watch: expects the Task type " + watch.TaskType + ", " + ExplanationFormat.TaskClass(watch.Class) + "; gate " + ExplanationFormat.Gate(watch.Gate));
        lines.Add("Close mode: " + ExplanationFormat.CloseMode(watch.CloseMode, null), 1);
        lines.Add("It lapses on the date worked out like this:", 1);
        lines.AddAll(StepText.Formula(watch.Formula), 2);
        lines.Add("It closes as confirmed when the Action " + ExplanationFormat.OrList(watch.ConfirmingActions) + " is recorded.", 1);
        lines.Add(string.IsNullOrEmpty(watch.LapseAction)
            ? "If the window lapses with no confirming Action it closes as lapsed, and no Action is recorded."
            : "If the window lapses with no confirming Action it closes as lapsed and records the system Action " + watch.LapseAction + ".", 1);
        if (!string.IsNullOrEmpty(watch.Reminders))
        {
            lines.Add("Reminders: " + watch.Reminders, 1);
        }
    }

    private static void AddCycle(RuleDocument rule, ExplanationLines lines)
    {
        lines.Add(string.Empty);
        if (rule.Cycle is not { } cycle)
        {
            lines.Add("Cycle: none (this rule has no cycle)");
            return;
        }

        lines.Add("Recurring obligation: " + CycleText.PeriodKind(cycle.PeriodKind) + ", " + CycleText.Granularity(cycle.Granularity));
        lines.AddAll(CycleText.Lines(cycle), 1);
    }
}
