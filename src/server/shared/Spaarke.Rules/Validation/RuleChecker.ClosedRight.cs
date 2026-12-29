using Spaarke.Rules.Model;

namespace Spaarke.Rules.Validation;

// Rules for a closed right (RV08x, task 405ah rules E1.1 to E1.3). Schema: the closedRight condition of the top-level allOf.
//
// What a marked rule may be is a closed list: a DeadlineFamily with members and closure groups (finalDueMember included). Everything else
// is refused, so a rule type or an outcome type added later is refused for a marked rule until it is named here.
internal sealed partial class RuleChecker
{
    private void CheckClosedRight()
    {
        var trigger = _doc.Match.Trigger as ActionTypeTrigger; // another shape is already reported (RV014)
        if (!_doc.ClosedRight)
        {
            for (var i = 0; i < (trigger?.Codes.Count ?? 0); i++)
            {
                var code = trigger!.Codes[i];
                if (code.StartsWith(ClosedRightTriggers.CodePrefix, StringComparison.Ordinal))
                {
                    Error(DiagnosticCodes.ClosingTriggerWithoutMarker, trigger.PointerOf(i), "'" + Shorten(code) + "' is the Action of a right's closing; only a rule with closedRight is triggered by it", code);
                }
            }

            return;
        }

        if (_doc.RuleType != RuleType.DeadlineFamily)
        {
            Error(DiagnosticCodes.ClosedRightRuleType, "/closedRight", "a rule for a closed right is a DeadlineFamily; not " + _doc.RuleType, _doc.RuleType.ToString());
        }

        for (var i = 0; i < (_doc.Outcomes?.Count ?? 0); i++)
        {
            var type = _doc.Outcomes![i].Type;
            Error(DiagnosticCodes.ClosedRightOutcome, Child(Item("/outcomes", i), "type"), "a rule for a closed right plans Tasks only; it declares no " + type + " outcome", type);
        }

        if (_doc.BlockClosingActions is not null)
        {
            Error(DiagnosticCodes.ClosedRightBlockClosing, "/blockClosingActions", "a rule for a closed right has members and closure groups only; leave out blockClosingActions");
        }

        for (var i = 0; i < (trigger?.Codes.Count ?? 0); i++)
        {
            var code = trigger!.Codes[i];
            if (!ClosedRightTriggers.All.Contains(code, StringComparer.Ordinal))
            {
                Error(DiagnosticCodes.ClosedRightTrigger, trigger.PointerOf(i), "a rule for a closed right is triggered only by " + string.Join(", ", ClosedRightTriggers.All) + "; not '" + Shorten(code) + "'", code);
            }
        }
    }
}
