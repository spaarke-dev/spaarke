using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Evaluation.RuleTypes;

/// <summary>
/// Notice rules (design 6.5, 8.1 Notify and Email): on an Action, notify a role in-app or in the digest, or prepare an email.
/// </summary>
/// <remarks>
/// <para>Each <c>Notify</c> outcome becomes a <see cref="NotifyIntent"/> and each <c>Email</c> outcome an <see cref="EmailDraftIntent"/>,
/// in declared order, each carrying its template code and recipient role; the member key is the template (<c>#n</c> when repeated).</para>
/// <para><b>An email is always a draft.</b> The plan never sends (D-DK-08): an Email outcome whose gate is not Draft or Manual is a
/// content defect (the validator already rejects it for R1), reported and never tightened or loosened silently.</para>
/// <para>The rule is planned whole or not at all, as for every rule type.</para>
/// </remarks>
internal static class NoticeEvaluator
{
    /// <summary>The notifications and email drafts a triggered Notice rule version plans, or the reasons it plans nothing.</summary>
    internal static void Trigger(RuleRun run, PlanBuilder plan)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(plan);

        var rule = run.Document;
        var trace = run.Trace(run.GoverningDate, [], run.Facts.Read);
        var intents = new List<PlanIntent>();
        var failures = new List<PlanDiagnostic>();
        foreach (var (outcome, index) in (rule.Outcomes ?? []).Select((outcome, index) => (outcome, index)))
        {
            switch (outcome)
            {
                case NotifyOutcome notify:
                    var notifyKey = RuleTypeOutcomes.Key(run, index, notify.Template, TemplateOf);
                    intents.Add(new NotifyIntent
                    {
                        IntentId = run.IntentIdOf(IntentKind.Notify, notifyKey),
                        MemberKey = notifyKey,
                        Gate = notify.Gate,
                        Trace = trace,
                        Template = notify.Template,
                        RecipientRole = notify.RecipientRole,
                        Channel = notify.Channel,
                    });
                    break;

                case EmailOutcome email:
                    var emailKey = RuleTypeOutcomes.Key(run, index, email.Template, TemplateOf);
                    if (email.Gate is not (ContentGate.Draft or ContentGate.Manual))
                    {
                        failures.Add(Diagnostics.Defect(
                            "The email " + email.Template + " has the gate " + email.Gate + "; an email is a draft for a person to release (Draft or Manual, D-DK-08).",
                            rule.RuleKey,
                            emailKey));
                        break;
                    }

                    intents.Add(new EmailDraftIntent
                    {
                        IntentId = run.IntentIdOf(IntentKind.EmailDraft, emailKey),
                        MemberKey = emailKey,
                        Gate = email.Gate,
                        Trace = trace,
                        Template = email.Template,
                        RecipientRole = email.RecipientRole,
                        External = email.External,
                    });
                    break;

                default:
                    failures.Add(Diagnostics.Defect("The outcome type " + outcome.Type + " is not an outcome of a Notice rule.", rule.RuleKey, null));
                    break;
            }
        }

        if (failures.Count > 0)
        {
            plan.AddAll(failures);
            return;
        }

        plan.AddAll(intents);
    }

    private static string? TemplateOf(RuleOutcome outcome) => outcome switch
    {
        NotifyOutcome notify => notify.Template,
        EmailOutcome email => email.Template,
        _ => null,
    };
}
