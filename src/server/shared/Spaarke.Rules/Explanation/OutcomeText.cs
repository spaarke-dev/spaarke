using Spaarke.Rules.Model;

namespace Spaarke.Rules.Explanation;

/// <summary>
/// One template per outcome type of a rule (the closed R1 catalog of design 8.1, plus the three reserved types). The first line is one
/// sentence ending with the gate; a date formula follows as indented numbered steps.
/// </summary>
internal static class OutcomeText
{
    internal static IReadOnlyList<string> Outcome(RuleOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        var lines = new ExplanationLines();
        switch (outcome)
        {
            case CreateEventOutcome create:
                lines.Add("Record the system Action " + create.ActionTypeCode + Gate(create));
                break;

            case CloseEventOutcome close:
                lines.Add("Close the open Tasks of type " + string.Join(", ", close.TaskTypes) + " as " + ExplanationFormat.Outcome(close.CloseOutcome) + Gate(close));
                break;

            case SupersedeEventOutcome supersede:
                lines.Add("Supersede the open Tasks of type " + string.Join(", ", supersede.TaskTypes) + " (no completion outcome is recorded)" + Gate(supersede));
                break;

            case UpdateFieldOutcome update:
                UpdateField(update, lines);
                break;

            case CreateRecordOutcome record:
                lines.Add("Propose a new " + record.RecordKind + " record"
                    + (record.FilingTypeCode is null ? string.Empty : " with filing type " + record.FilingTypeCode)
                    + ", related to the parent as " + record.Relation + Gate(record));
                break;

            case CreateFamilyMembersOutcome family:
                lines.Add("Propose one related record for each " + MemberKey(family.MemberKey) + " listed in the Action fact " + family.MemberSource
                    + ": purpose " + family.Purpose + ", filing type " + family.FilingTypeCode + Overrides(family.FilingTypeOverrides)
                    + ", related as " + family.Relation + Gate(family));
                break;

            case NotifyOutcome notify:
                lines.Add("Notify the role " + notify.RecipientRole + " " + Channel(notify.Channel) + " with the template " + notify.Template + Gate(notify));
                break;

            case EmailOutcome email:
                lines.Add("Prepare a draft email to the role " + email.RecipientRole + " from the template " + email.Template
                    + " (external recipient: " + (email.External ? "yes" : "no") + "); it is never sent automatically, a person releases it" + Gate(email));
                break;

            case ReservedUpdateRecordFamilyOutcome:
                lines.Add("Reserved outcome type UpdateRecordFamily (" + Reserved + ")");
                break;

            case ReservedCalendarEntryOutcome:
                lines.Add("Reserved outcome type CalendarEntry (" + Reserved + ")");
                break;

            case ReservedCreateTodoOutcome:
                lines.Add("Reserved outcome type CreateTodo (" + Reserved + ")");
                break;

            default:
                throw new ExplanationException("There is no template for the outcome type " + outcome.GetType().Name + ".");
        }

        return lines.ToList();
    }

    private const string Reserved = "reserved in this version: it is not evaluated, and a rule that uses it cannot be applied";

    private static string Gate(RuleGatedOutcome outcome) => "; gate " + ExplanationFormat.Gate(outcome.Gate);

    private static void UpdateField(UpdateFieldOutcome update, ExplanationLines lines)
    {
        switch (update.ValueKind)
        {
            case RuleValueKind.Date:
                lines.Add("Set " + update.Field + " to the date this formula gives" + Gate(update));
                if (update.Formula is { Count: > 0 } formula)
                {
                    lines.AddAll(StepText.Formula(formula), 1);
                }

                break;

            case RuleValueKind.Code:
                lines.Add("Set " + update.Field + " to the code " + (update.Value?.Text ?? "(no value)") + Gate(update));
                break;

            case RuleValueKind.Boolean:
                lines.Add("Set " + update.Field + " to " + (update.Value?.Boolean is { } boolean ? ExplanationFormat.Bool(boolean) : "(no value)") + Gate(update));
                break;

            case RuleValueKind.Integer:
                lines.Add("Set " + update.Field + " to the number " + (update.Value?.Integer is { } integer ? ExplanationFormat.Number(integer) : "(no value)") + Gate(update));
                break;

            default:
                throw new ExplanationException("The value kind is not one of code, boolean, integer or date.");
        }
    }

    private static string Overrides(IReadOnlyList<RuleFilingTypeOverride>? overrides) =>
        overrides is { Count: > 0 }
            ? " (" + string.Join(", ", overrides.Select(o => "office " + o.Office + " uses " + o.FilingTypeCode)) + ")"
            : string.Empty;

    internal static string MemberKey(RuleFamilyMemberKey key) => key switch
    {
        RuleFamilyMemberKey.Office => "office",
        RuleFamilyMemberKey.OfficeClass => "office and class",
        RuleFamilyMemberKey.Designation => "designation",
        RuleFamilyMemberKey.DesignNumber => "design number",
        _ => throw new ExplanationException("The family member key is not one of the closed set."),
    };

    internal static string Channel(RuleNotifyChannel channel) => channel switch
    {
        RuleNotifyChannel.InApp => "in the app",
        RuleNotifyChannel.Digest => "in the digest",
        _ => throw new ExplanationException("The notification channel is not one of inApp or digest."),
    };
}
