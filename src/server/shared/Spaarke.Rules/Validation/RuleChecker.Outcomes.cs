using Spaarke.Rules.Model;

namespace Spaarke.Rules.Validation;

// Typed outcomes (RV05x references, RV07x). Schema: $defs/outcome. Which outcome types a rule type may use is RV022 (header file);
// reserved types are RV012 (markers). Here: each type's own patterns, gates, references and value rules.
internal sealed partial class RuleChecker
{
    private void CheckOutcomes()
    {
        if (_doc.Outcomes is not { } outcomes || _doc.RuleType == RuleType.CycleSchedule)
        {
            return;
        }

        CheckCount(outcomes.Count, 1, 20, "/outcomes", "outcomes");
        var fields = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < outcomes.Count; i++)
        {
            CheckOutcome(outcomes[i], Item("/outcomes", i));

            // One write per field per rule (review R3b-5): two writes to one field are a conflict the evaluator plans neither of.
            if (outcomes[i] is UpdateFieldOutcome update && !fields.Add(update.Field))
            {
                Error(DiagnosticCodes.FieldWrittenTwice, Child(Item("/outcomes", i), "field"), "field '" + update.Field + "' is written by more than one UpdateField outcome of this rule", update.Field);
            }
        }
    }

    private void CheckOutcome(RuleOutcome outcome, string pointer)
    {
        switch (outcome)
        {
            case CreateEventOutcome create:
                ActionCode(create.ActionTypeCode, Child(pointer, "actionTypeCode"), "actionTypeCode");
                break;

            case CloseEventOutcome close:
                CheckTaskTypes(close.TaskTypes, pointer);
                if (close.CloseOutcome is not (ContentCompletionOutcome.Completed or ContentCompletionOutcome.NotApplicable))
                {
                    Error(
                        DiagnosticCodes.NarrowedValueNotAllowed,
                        Child(pointer, "closeOutcome"),
                        "a CloseEvent outcome closes as Completed or NotApplicable, not " + close.CloseOutcome,
                        close.CloseOutcome.ToString());
                }

                break;

            case SupersedeEventOutcome supersede:
                CheckTaskTypes(supersede.TaskTypes, pointer);
                break;

            case UpdateFieldOutcome update:
                CheckUpdateField(update, pointer);
                break;

            case CreateRecordOutcome record:
                RequireGate(record, ContentGate.Confirm, pointer, "CreateRecord");
                Matches(record.RecordKind, ContentPatterns.Code, Child(pointer, "recordKind"), "recordKind");
                if (record.FilingTypeCode is not null)
                {
                    Matches(record.FilingTypeCode, ContentPatterns.HyphenCode, Child(pointer, "filingTypeCode"), "filingTypeCode");
                }

                Matches(record.Relation, ContentPatterns.Code, Child(pointer, "relation"), "relation");
                break;

            case CreateFamilyMembersOutcome family:
                CheckFamilyMembers(family, pointer);
                break;

            case NotifyOutcome notify:
                Matches(notify.Template, ContentPatterns.HyphenCode, Child(pointer, "template"), "template");
                NoticeRecipientRole(notify.RecipientRole, Child(pointer, "recipientRole"), teamAllowed: true);
                break;

            case EmailOutcome email:
                RequireGate(email, ContentGate.Draft, pointer, "Email");
                Matches(email.Template, ContentPatterns.HyphenCode, Child(pointer, "template"), "template");
                NoticeRecipientRole(email.RecipientRole, Child(pointer, "recipientRole"), teamAllowed: false);
                break;
        }
    }

    /// <summary>
    /// A notice recipient is one of task 421's six assignee role codes (<see cref="RuleAssigneeRole"/>), spelled exactly (ordinal): content names a role
    /// the engine reads from the record, never a label (RESPONSIBLE_ATTORNEY) or a person (owner decision 2026-12-13, no translation table). A Notify
    /// (<paramref name="teamAllowed"/>) may also name one of the closed notice team role codes (<see cref="RuleNoticeTeamRole"/>, task 407c: the settings
    /// map it to a notice group); an Email draft may not (no team resolver drafts an email).
    /// </summary>
    private void NoticeRecipientRole(string value, string pointer, bool teamAllowed)
    {
        if (ContentEnumNames.TryParse<RuleAssigneeRole>(value, out _) || (teamAllowed && ContentEnumNames.TryParse<RuleNoticeTeamRole>(value, out _)))
        {
            return;
        }

        var allowed = teamAllowed
            ? ContentEnumNames.AllNames<RuleAssigneeRole>().Concat(ContentEnumNames.AllNames<RuleNoticeTeamRole>())
            : ContentEnumNames.AllNames<RuleAssigneeRole>();
        Error(
            DiagnosticCodes.NoticeRecipientRoleInvalid,
            pointer,
            "recipientRole '" + value + "' is not a task assignee role code" + (teamAllowed ? " or a notice team role code" : string.Empty) + "; use one of: " + string.Join(", ", allowed),
            value);
    }

    private void RequireGate(RuleGatedOutcome outcome, ContentGate required, string pointer, string type)
    {
        if (outcome.Gate != required)
        {
            Error(
                DiagnosticCodes.OutcomeGateInvalid,
                Child(pointer, "gate"),
                type + " outcomes have the " + required + " gate" + (required == ContentGate.Draft ? " (R1 sends no email without a human)" : " (a person confirms every created record)") + "; this one is " + outcome.Gate,
                outcome.Gate.ToString());
        }
    }

    private void CheckTaskTypes(IReadOnlyList<string> taskTypes, string pointer)
    {
        var listPointer = Child(pointer, "taskTypes");
        CheckCount(taskTypes.Count, 1, 20, listPointer, "taskTypes");
        CheckUnique(taskTypes, listPointer, "taskTypes");
        for (var i = 0; i < taskTypes.Count; i++)
        {
            TaskCode(taskTypes[i], Item(listPointer, i), "taskType");
        }
    }

    /// <summary>
    /// A date write that reads the field it writes (<c>expiry := expiry + P10Y</c>) moves the field again each time it is evaluated
    /// after its write was applied (known limit K2): a warning, so the author knows the executor's claim is what keeps it to one write.
    /// </summary>
    private void CheckSelfReference(string field, IReadOnlyList<RuleStep> formula, string formulaPointer)
    {
        for (var i = 0; i < formula.Count; i++)
        {
            if (formula[i] is not RuleDateRefStep step)
            {
                continue;
            }

            foreach (var (name, value) in new[] { ("fact", step.Fact), ("orElse", step.OrElse) })
            {
                if (string.Equals(value, field, StringComparison.Ordinal))
                {
                    Add(
                        DiagnosticCodes.SelfReferentialDerivation,
                        ContentSeverity.Warning,
                        Child(Item(formulaPointer, i), name),
                        "the date written to '" + field + "' is computed from '" + field + "' itself; evaluated again after the write, it moves the field again",
                        field);
                }
            }
        }
    }

    private void CheckUpdateField(UpdateFieldOutcome update, string pointer)
    {
        var fieldPointer = Child(pointer, "field");
        if (Matches(update.Field, ValidationPatterns.FieldPath, fieldPointer, "field")
            && Have("field allow-list", _ctx.UpdatableFields is not null, fieldPointer)
            && !_ctx.UpdatableFields!.Contains(update.Field, StringComparer.Ordinal))
        {
            Error(DiagnosticCodes.FieldNotAllowed, fieldPointer, "field '" + update.Field + "' is not on the UpdateField allow-list (design 8.2)", update.Field);
        }

        if (update.ValueKind == RuleValueKind.Date)
        {
            if (update.Formula is null)
            {
                Error(DiagnosticCodes.UpdateFieldValueInvalid, Child(pointer, "formula"), "a date UpdateField is computed by a 'formula'");
            }
            else
            {
                CheckFormula(update.Formula, Child(pointer, "formula"));
                CheckSelfReference(update.Field, update.Formula, Child(pointer, "formula"));
            }

            if (update.Value is not null)
            {
                Error(DiagnosticCodes.UpdateFieldValueInvalid, Child(pointer, "value"), "a date UpdateField takes a 'formula', not a 'value'");
            }

            return;
        }

        if (update.Formula is not null)
        {
            Error(DiagnosticCodes.UpdateFieldValueInvalid, Child(pointer, "formula"), "only a date UpdateField takes a 'formula'");
        }

        if (update.Value is not { } value)
        {
            Error(DiagnosticCodes.UpdateFieldValueInvalid, Child(pointer, "value"), "a " + update.ValueKind.ToString().ToLowerInvariant() + " UpdateField takes a 'value'");
            return;
        }

        var valuePointer = Child(pointer, "value");
        switch (update.ValueKind)
        {
            case RuleValueKind.Code:
                if (value.Text is null)
                {
                    Error(DiagnosticCodes.UpdateFieldValueInvalid, valuePointer, "a code UpdateField takes a code (a string)");
                }
                else
                {
                    Matches(value.Text, ContentPatterns.Code, valuePointer, "value");
                }

                break;
            case RuleValueKind.Boolean when value.Boolean is null:
                Error(DiagnosticCodes.UpdateFieldValueInvalid, valuePointer, "a boolean UpdateField takes true or false");
                break;
            case RuleValueKind.Integer when value.Integer is null:
                Error(DiagnosticCodes.UpdateFieldValueInvalid, valuePointer, "an integer UpdateField takes an integer");
                break;
        }
    }

    private void CheckFamilyMembers(CreateFamilyMembersOutcome family, string pointer)
    {
        RequireGate(family, ContentGate.Confirm, pointer, "CreateFamilyMembers");
        Matches(family.Purpose, ValidationPatterns.PurposeKey, Child(pointer, "purpose"), "purpose");

        var sourcePointer = Child(pointer, "memberSource");
        var source = CheckFactPath(family.MemberSource, sourcePointer, "memberSource").FirstOrDefault(f => f.Type != CatalogFactType.CodeList);
        if (source is not null)
        {
            Error(DiagnosticCodes.FactTypeMismatch, sourcePointer, "memberSource '" + family.MemberSource + "' lists the members, so it is a code list; it is " + FactTypeName(source.Type), family.MemberSource);
        }

        Matches(family.FilingTypeCode, ContentPatterns.HyphenCode, Child(pointer, "filingTypeCode"), "filingTypeCode");
        Matches(family.Relation, ContentPatterns.Code, Child(pointer, "relation"), "relation");

        if (family.FilingTypeOverrides is { } overrides)
        {
            var listPointer = Child(pointer, "filingTypeOverrides");
            CheckCount(overrides.Count, 1, 50, listPointer, "filingTypeOverrides");
            for (var i = 0; i < overrides.Count; i++)
            {
                Matches(overrides[i].Office, ValidationPatterns.OfficeCode, Child(Item(listPointer, i), "office"), "office");
                Matches(overrides[i].FilingTypeCode, ContentPatterns.HyphenCode, Child(Item(listPointer, i), "filingTypeCode"), "filingTypeCode");
            }
        }
    }
}
