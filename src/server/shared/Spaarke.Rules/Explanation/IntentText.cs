using NodaTime;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Explanation;

/// <summary>
/// One template per intent kind (design 8.1), then the derivation block of its trace. An intent is explained by what it will do, the
/// gate that decides how, and where it came from (FR-09, FR-27). The roll sentence is driven by the data the intent carries
/// (<see cref="CreateTaskIntent.ComputedDate"/>, <see cref="CreateTaskIntent.DueDate"/>, <see cref="CreateTaskIntent.RollReason"/>), so the
/// calendar work of task 104 fills fields and changes no template.
/// </summary>
internal static class IntentText
{
    internal static string Render(PlanIntent intent, ContentAssurance? assurance, string? release, IReadOnlySet<string>? notShown = null)
    {
        ArgumentNullException.ThrowIfNull(intent);

        // Read the block first: it refuses an intent whose tier is unknown before any line of it is written.
        var block = TraceText.Block(intent.Trace, assurance, release, notShown);

        var lines = new ExplanationLines();
        lines.AddAll(Effect(intent, notShown));
        lines.Add("Gate: " + ExplanationFormat.Gate(intent.Gate));
        lines.AddAll(block);
        return lines.Join();
    }

    private static IReadOnlyList<string> Effect(PlanIntent intent, IReadOnlySet<string>? notShown)
    {
        var lines = new ExplanationLines();
        switch (intent)
        {
            case CreateTaskIntent task:
                CreateTask(task, lines);
                break;

            case CloseTaskIntent close:
                lines.Add(close.Disposition switch
                {
                    CloseDisposition.Close => "Close the open Tasks of type " + string.Join(", ", close.TaskTypes) + " as "
                        + (close.Outcome is { } outcome ? ExplanationFormat.Outcome(outcome) : "(no outcome stated)"),
                    CloseDisposition.Supersede => "Supersede the open Tasks of type " + string.Join(", ", close.TaskTypes) + " (no completion outcome is recorded)",
                    _ => throw new ExplanationException("The close disposition is not one of Close or Supersede."),
                });
                break;

            case UpdateFieldIntent update:
                lines.Add("Set " + update.Field + " to " + (notShown?.Contains(update.Field) == true ? RuleExplainer.ValueNotShown : UpdateValue(update)));
                break;

            case CreateRecordIntent record:
                lines.Add("Propose a new " + record.RecordKind + " record"
                    + (record.FilingTypeCode is null ? string.Empty : " with filing type " + record.FilingTypeCode)
                    + ", related to the parent as " + record.Relation);
                break;

            case CreateFamilyMembersIntent family:
                lines.Add("Propose related records for the purpose " + family.Purpose + ", one for each " + OutcomeText.MemberKey(family.MemberKeyKind)
                    + ", related as " + family.Relation + ":");
                foreach (var member in family.Members)
                {
                    lines.Add("- " + member.MemberKey + " with filing type " + member.FilingTypeCode, 1);
                }

                break;

            case NotifyIntent notify:
                lines.Add("Notify the role " + notify.RecipientRole + " " + OutcomeText.Channel(notify.Channel) + " with the template " + notify.Template);
                break;

            case EmailDraftIntent email:
                lines.Add("Prepare a draft email to the role " + email.RecipientRole + " from the template " + email.Template
                    + " (external recipient: " + (email.External ? "yes" : "no") + "); it is never sent automatically, a person releases it");
                break;

            case RaiseRenewalIntent renewal:
                RaiseRenewal(renewal, lines);
                break;

            case HoldChangeIntent hold:
                var holdNotShown = notShown?.Contains(hold.Field) == true;
                lines.Add("Hold a recalculated change to " + hold.Field + " for acceptance: "
                    + (holdNotShown ? "now " + RuleExplainer.ValueNotShown : hold.OldValue is null ? "no value is on the record now" : "now " + ExplanationFormat.Text(hold.OldValue))
                    + ", recalculated as " + (holdNotShown ? RuleExplainer.ValueNotShown : ExplanationFormat.Text(hold.NewValue))
                    + (hold.SourceRelease is null ? string.Empty : " (from the release " + ExplanationFormat.Text(hold.SourceRelease) + ")"));
                lines.Add("The value on the record is kept until a person accepts the change; it is never overwritten.", 1);
                break;

            default:
                throw new ExplanationException("There is no template for the intent type " + intent.GetType().Name + ".");
        }

        return lines.ToList();
    }

    private static void CreateTask(CreateTaskIntent task, ExplanationLines lines)
    {
        if (task.EventKind == PlanEventKind.SystemAction)
        {
            lines.Add("Record the system Action " + task.TypeCode + (task.BaseDate is { } baseDate ? " with the base date " + ExplanationFormat.Date(baseDate) : string.Empty));
            return;
        }

        lines.Add("Create the Task " + task.TypeCode + " for member " + task.MemberKey
            + (task.TaskClass is { } taskClass ? ", " + ExplanationFormat.TaskClass(taskClass) : string.Empty)
            + (task.ClosureGroup is null ? string.Empty : ", closure group " + task.ClosureGroup)
            + (task.BlockId is null ? string.Empty : ", block " + task.BlockId));
        if (task.Alternative is { } alternative)
        {
            lines.Add(AlternativeLine(alternative), 1);
        }

        if (task.ClosedOutcome is { } closed)
        {
            lines.Add("Created already closed as " + ExplanationFormat.Outcome(closed) + ", to record the decision: nobody has to act on it", 1);
        }

        if (task.CloseMode is { } closeMode)
        {
            lines.Add("Close mode: " + ExplanationFormat.CloseMode(closeMode, null), 1);
        }

        lines.Add(DueLine(task), 1);
        if (task.FinalDueDate is { } finalDue)
        {
            lines.Add("Final due date (the statutory bar): " + ExplanationFormat.Date(finalDue), 1);
        }

        if (!string.IsNullOrEmpty(task.Reminders))
        {
            lines.Add("Reminders: " + task.Reminders, 1);
        }
    }

    /// <summary>
    /// Which of the period's two alternatives the Task is, and what one execution does with them (task 405c). It must be true in every state the
    /// executor can meet, so it names the exceptions; the executor's own remarks are the table. The first line under the Task, so a cut
    /// explanation keeps it: keep it short.
    /// </summary>
    private static string AlternativeLine(PlanAlternative alternative) => alternative switch
    {
        PlanAlternative.DoNotPayRecord =>
            "One of two possibilities for this period. An execution creates this closed record only if the IP module confirms that the renewal is abandoned. Without that confirmation, or when renewals are not switched on in this environment, it creates the open Tasks. " + AlternativeExceptions,
        PlanAlternative.OpenTasks =>
            "One of two possibilities for this period. An execution creates the open Tasks if the IP module does not confirm that the renewal is abandoned, or when renewals are not switched on in this environment. With that confirmation it creates the closed do-not-pay record. " + AlternativeExceptions,
        _ => throw new ExplanationException("The alternative is not one of DoNotPayRecord or OpenTasks."),
    };

    private const string AlternativeExceptions =
        "Open Tasks of this plan that already exist are kept, and the record is then not created. If the period is already finished in the IP record, or the IP module refuses the period or cannot answer, neither is created. Where a setting holds Tasks for a person to confirm, the record is not created, and an open Task is created only when that person confirms it. A later execution may find another answer, so both can come to exist";

    /// <summary>
    /// The due date and, when the intent carries the roll data, the roll as a sentence: "Due Monday 1 Mar 2027. Computed 28 Feb 2027,
    /// rolled to Monday 1 Mar 2027 because 27-28 Feb are a weekend at the USPTO." Which clauses appear depends only on which fields
    /// are set.
    /// </summary>
    private static string DueLine(CreateTaskIntent task)
    {
        if (task.DueDate is not { } due)
        {
            return "Due: no date";
        }

        var text = "Due " + ExplanationFormat.DateWithWeekday(due) + ".";
        var reason = string.IsNullOrWhiteSpace(task.RollReason) ? null : ExplanationFormat.Text(task.RollReason);
        if (task.ComputedDate is { } computed)
        {
            if (computed == due)
            {
                text += " Computed " + ExplanationFormat.Date(computed) + ", not rolled" + (reason is null ? string.Empty : " because " + reason) + ".";
            }
            else
            {
                text += " Computed " + ExplanationFormat.Date(computed) + ", rolled to " + ExplanationFormat.DateWithWeekday(due)
                    + (reason is null ? " (no roll reason recorded)" : " because " + reason) + ".";
            }
        }
        else if (reason is not null)
        {
            text += " Roll: " + reason + ".";
        }

        return text;
    }

    private static string UpdateValue(UpdateFieldIntent update) => update.ValueKind switch
    {
        RuleValueKind.Date => "the date " + (update.DateValue is { } date ? ExplanationFormat.Date(date) : "(no date)"),
        RuleValueKind.Code => "the code " + (update.Value?.Text ?? "(no value)"),
        RuleValueKind.Boolean => update.Value?.Boolean is { } boolean ? ExplanationFormat.Bool(boolean) : "(no value)",
        RuleValueKind.Integer => "the number " + (update.Value?.Integer is { } integer ? ExplanationFormat.Number(integer) : "(no value)"),
        _ => throw new ExplanationException("The value kind is not one of code, boolean, integer or date."),
    };

    private static void RaiseRenewal(RaiseRenewalIntent renewal, ExplanationLines lines)
    {
        lines.Add("Raise renewal period " + ExplanationFormat.Number(renewal.PeriodNumber)
            + (renewal.ThroughPeriodNumber is { } through ? " to " + ExplanationFormat.Number(through) + ", payable together" : string.Empty)
            + (renewal.PeriodKind is { } periodKind ? " (" + CycleText.PeriodKind(periodKind) + ")" : string.Empty)
            + (renewal.DesignItem is null ? string.Empty : " of design item " + renewal.DesignItem));
        lines.Add("Counted from " + ExplanationFormat.Date(renewal.BasisDate)
            + (renewal.BasisDateKind is null ? string.Empty : " (" + renewal.BasisDateKind + ")")
            + ", due " + ExplanationFormat.Date(renewal.DueDate), 1);
        lines.Add(StandingInstruction(renewal), 1);
        if (renewal.PaidOtherChannel == true)
        {
            lines.Add("Recorded as paid by another channel: due before the renewal service start date", 1);
        }

        if (renewal.GraceEnd is { } graceEnd)
        {
            lines.Add("Grace ends " + ExplanationFormat.Date(graceEnd), 1);
        }

        if (renewal.InstructionDeadline is { } instruct)
        {
            lines.Add("Instructions are needed by " + ExplanationFormat.Date(instruct), 1);
        }

        if (renewal.NextRenewalDate is { } next)
        {
            lines.Add("The next renewal after this period is " + ExplanationFormat.Date(next), 1);
        }
    }

    /// <summary>
    /// The standing instruction of the period, in plain words. <c>NONE</c> has several causes, so the text names none of them, but for a walk that ended at a
    /// parent or family level: then it is what the period's Tasks say (<see cref="InstructionWalk.NotAppliedText"/>).
    /// Null is a plan stored before the plan carried the decision: not known, never the text of <c>NONE</c>. Pay automatically decides nothing for a
    /// period due before the service start, so the text then says from when it does; a period due on that date is in service.
    /// </summary>
    private static string StandingInstruction(RaiseRenewalIntent renewal) => renewal.StandingDecision switch
    {
        RenewalStandingDecision.PayAuto => "Standing instruction for this period: pay automatically"
            + (InstructionWalk.TracedServiceStart(renewal) is { } start && start > renewal.DueDate ? ", from service start " + ExplanationFormat.Date(start) : string.Empty),
        RenewalStandingDecision.DoNotRenew => "Standing instruction for this period: do not renew",
        RenewalStandingDecision.PaidOtherChannel => "Standing instruction for this period: paid by another channel",
        RenewalStandingDecision.None when InstructionWalk.EndedAtRelatedLevel(renewal) => InstructionWalk.NotAppliedText,
        RenewalStandingDecision.None => "No standing instruction decides this period",
        null => "Standing instruction for this period: not known",
        _ => throw new ExplanationException("The standing decision is not one of the four the plan can hold."),
    };

    /// <param name="diagnostic">The diagnostic.</param>
    /// <param name="planned">The plan holds the intent the diagnostic is about: it is said beside a decision, not instead of one.</param>
    internal static string Diagnostic(PlanDiagnostic diagnostic, bool planned)
    {
        var head = diagnostic.Kind switch
        {
            PlanDiagnosticKind.MissingFact => "Missing fact",
            PlanDiagnosticKind.HitPolicyConflict => "Rule conflict",
            PlanDiagnosticKind.OutsideCalendarCoverage => "Outside calendar coverage",
            PlanDiagnosticKind.ContentDefect => "Content defect",
            PlanDiagnosticKind.NotStarted => "Not started (information only, not for review)",
            PlanDiagnosticKind.ScopeOff => "Renewal planning is off (information only, not for review)",
            PlanDiagnosticKind.Abandoned => "Renewals ended by a period that was abandoned or not paid (information only, not for review)",
            PlanDiagnosticKind.SeriesComplete => "Renewal series complete (information only, not for review)",
            PlanDiagnosticKind.OutsideRuleRange => "Outside the dates of the rule (information only, not for review)",
            PlanDiagnosticKind.RuleNotMatched => "Rule does not apply (information only, not for review)",
            PlanDiagnosticKind.ReinstatementNotTrusted => "Reinstatement cannot be relied on",
            PlanDiagnosticKind.ReinstatementDesignItems => "Reinstated right with renewal periods of design items",
            PlanDiagnosticKind.FirstApplicationTypeNotCounted => "First application of a type the rule does not count from",
            PlanDiagnosticKind.RenewalPeriodPassedOver => "Renewal period without a record",
            PlanDiagnosticKind.LeftOutByPerson => "Not planned, because its task block is not open and a person left out a Task of it (information only, not for review)",
            _ => throw new ExplanationException("The plan diagnostic kind is not one of MissingFact, HitPolicyConflict, OutsideCalendarCoverage, ContentDefect, NotStarted, ScopeOff, Abandoned, SeriesComplete, OutsideRuleRange, RuleNotMatched, ReinstatementNotTrusted, ReinstatementDesignItems, FirstApplicationTypeNotCounted, RenewalPeriodPassedOver or LeftOutByPerson."),
        };
        var text = head
            + (diagnostic.RuleKey is null ? string.Empty : " (rule " + diagnostic.RuleKey + (diagnostic.MemberKey is null ? string.Empty : ", member " + diagnostic.MemberKey) + ")")
            + (diagnostic.Kind == PlanDiagnosticKind.LeftOutByPerson ? "." : ": " + ExplanationFormat.Text(diagnostic.Message));
        if (diagnostic.MissingFacts.Count > 0)
        {
            text += " Missing: " + string.Join(", ", diagnostic.MissingFacts) + ".";
        }

        return planned ? text : text + " No outcome is created for it.";
    }

    internal static string RenderPlan(OutcomePlan plan, Func<PlanRuleReference, ContentAssurance?> assuranceOf)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(assuranceOf);

        var lines = new ExplanationLines();
        lines.Add("Outcome plan for the Action " + plan.Source.ActionTypeCode + " (Action id " + plan.Source.ActionId + ")");
        lines.Add("As of: " + ExplanationFormat.Date(plan.AsOf));
        lines.Add("Release: " + RuleText.Release(plan.Release));
        lines.Add("Engine version: " + plan.EngineVersion);
        lines.Add("Calendars: " + (plan.CalendarVersions.Count == 0 ? "none" : string.Join(", ", plan.CalendarVersions)));

        // Each intent names its rule's tier in its own block. A plan with no intent has no block, so the header names the tier
        // every R1 rule has: an explanation is never written without one (FR-12; Wave 3a review).
        if (plan.Intents.Count == 0)
        {
            lines.Add("Assurance: " + AssuranceText.NotVerified + " (no outcome was decided, so no rule version is named)");
        }
        else
        {
            lines.Add(Warning(plan, assuranceOf));
        }

        lines.Add(string.Empty);
        lines.Add(plan.Intents.Count == 0 ? "Outcomes: none" : "Outcomes (" + ExplanationFormat.Number(plan.Intents.Count) + "), in the order they are applied:");
        for (var i = 0; i < plan.Intents.Count; i++)
        {
            var intent = plan.Intents[i];
            var explanation = Render(intent, TierOf(intent.Trace.Rule, assuranceOf), plan.Release);
            lines.Add(ExplanationFormat.Number(i + 1) + ". " + Kind(intent.Kind) + " (member " + intent.MemberKey + ")", 1);
            lines.AddAll(explanation.Split('\n'), 2);
        }

        // A diagnostic about an intent the plan holds (task 405f) is not a reason nothing was decided; nor is an earlier period with no record (task 405al).
        var about = plan.Diagnostics.Where(d => d.IsAboutTheOutcome()).ToList();
        AddDiagnostics(lines, "Reasons nothing was decided", about.Where(d => !IsPlanned(plan, d)).ToList(), planned: false);
        AddDiagnostics(lines, "Planned, and for review", about.Where(d => IsPlanned(plan, d)).ToList(), planned: true);
        AddDiagnostics(lines, "Renewal periods without a record, for review", plan.Diagnostics.Where(d => d.Kind == PlanDiagnosticKind.RenewalPeriodPassedOver).ToList(), planned: false);
        AddDiagnostics(lines, "Tasks not planned after a person left out a Task, information only", plan.Diagnostics.Where(d => d.Kind == PlanDiagnosticKind.LeftOutByPerson).ToList(), planned: false);
        return lines.Join();
    }

    private static bool IsPlanned(OutcomePlan plan, PlanDiagnostic diagnostic) =>
        diagnostic is { RuleKey: { } rule, MemberKey: { } member }
        && plan.Intents.Any(i => string.Equals(i.Rule.RuleKey, rule, StringComparison.Ordinal) && string.Equals(i.MemberKey, member, StringComparison.Ordinal));

    private static void AddDiagnostics(ExplanationLines lines, string heading, IReadOnlyList<PlanDiagnostic> diagnostics, bool planned)
    {
        if (diagnostics.Count == 0)
        {
            return;
        }

        lines.Add(string.Empty);
        lines.Add(heading + " (" + ExplanationFormat.Number(diagnostics.Count) + "):");
        for (var i = 0; i < diagnostics.Count; i++)
        {
            lines.Add(ExplanationFormat.Number(i + 1) + ". " + Diagnostic(diagnostics[i], planned), 1);
        }
    }

    // The tier the plan carries on the rule reference wins (the evaluator stamps it from the rule version, task 213); the caller's
    // lookup is used for a plan written before that.
    private static ContentAssurance? TierOf(PlanRuleReference rule, Func<PlanRuleReference, ContentAssurance?> assuranceOf) =>
        rule.Assurance ?? assuranceOf(rule);

    /// <summary>
    /// The plan-level warning (owner direction 2026-12-09, task 213): every outcome comes from a rule that is not counsel-verified, so
    /// the header says so before any outcome is read, naming each rule version once, in the order the intents name them, with its tier.
    /// A rule with no known tier is refused (the same refusal the intent block gives).
    /// </summary>
    private static string Warning(OutcomePlan plan, Func<PlanRuleReference, ContentAssurance?> assuranceOf)
    {
        var named = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var intent in plan.Intents)
        {
            var rule = intent.Trace.Rule;
            var stamp = rule.RuleKey + " version " + ExplanationFormat.Number(rule.Version);
            if (!seen.Add(stamp))
            {
                continue;
            }

            var tier = TierOf(rule, assuranceOf) ?? throw new ExplanationException("No assurance tier is known for rule " + stamp + "; refusing to explain it without one (it is never shown as verified).");
            _ = AssuranceText.For(tier); // refuses a value that is not one of the three draft tiers
            named.Add(stamp + " (" + ContentEnumNames.ToSchemaName(tier) + ")");
        }

        return "Warning: " + AssuranceText.NotVerified + ". Every outcome below comes from a draft rule that counsel has not reviewed: "
            + string.Join(", ", named) + ".";
    }

    private static string Kind(IntentKind kind) => kind switch
    {
        IntentKind.CreateTask => "CreateTask",
        IntentKind.CloseTask => "CloseTask",
        IntentKind.UpdateField => "UpdateField",
        IntentKind.CreateRecord => "CreateRecord",
        IntentKind.CreateFamilyMembers => "CreateFamilyMembers",
        IntentKind.Notify => "Notify",
        IntentKind.EmailDraft => "EmailDraft",
        IntentKind.RaiseRenewal => "RaiseRenewal",
        IntentKind.HoldChange => "HoldChange",
        _ => throw new ExplanationException("The intent kind is not one of the nine kinds."),
    };
}
