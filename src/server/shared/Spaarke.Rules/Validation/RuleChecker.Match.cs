using System.Globalization;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Validation;

// The trigger and the unary tests of match (RV04x). Schema: $defs/match, test, factPath.
internal sealed partial class RuleChecker
{
    private void CheckMatch()
    {
        if (_doc.Match.Trigger is ActionTypeTrigger trigger)
        {
            CheckTriggerList(trigger);
            for (var i = 0; i < trigger.Codes.Count; i++)
            {
                if (ActionCode(trigger.Codes[i], trigger.PointerOf(i), "trigger") is { } action)
                {
                    _triggerActions.Add(action);
                }
            }
        }

        // An unrecognized trigger shape is already reported (RV014).
        var tests = _doc.Match.Tests;
        CheckCount(tests.Count, 0, 20, "/match/tests", "match tests");
        for (var i = 0; i < tests.Count; i++)
        {
            CheckTest(tests[i], Item("/match/tests", i));
        }

        CheckFirstApplicationDate(tests);
    }

    /// <summary>
    /// RV044 (tasks 405ak and 405al): a rule that reads the first application's filing date, anywhere in it, says with an <c>in</c> test which filing types that
    /// application may have, and each of them is a first filing. A <c>notIn</c> test does not do: it also lets a type through that nobody listed.
    /// </summary>
    private void CheckFirstApplicationDate(IReadOnlyList<RuleTest> tests)
    {
        if (!RenewalInputsFingerprint.FactsOf(_doc).Contains(IpFactDocument.FirstApplicationFilingDateFact))
        {
            return;
        }

        var tested = false;
        for (var i = 0; i < tests.Count; i++)
        {
            if (tests[i] is not InTest test || !string.Equals(test.Attr, IpFactDocument.FirstApplicationFilingTypeFact, StringComparison.Ordinal))
            {
                continue;
            }

            tested = true;
            for (var v = 0; v < test.Values.Count; v++)
            {
                if (test.Values[v].Text is not { } type || !IpFactDocument.FirstFilingTypes.Contains(type))
                {
                    Error(
                        DiagnosticCodes.FirstApplicationTypeNotTested,
                        Item(Item("/match/tests", i) + "/values", v),
                        "the filing type " + (test.Values[v].Text ?? "at this place") + " is no first filing: an application of that type has another one above it, whose filing date counts",
                        IpFactDocument.FirstApplicationFilingTypeFact);
                }
            }
        }

        if (!tested)
        {
            Error(
                DiagnosticCodes.FirstApplicationTypeNotTested,
                "/match/tests",
                "the rule reads " + IpFactDocument.FirstApplicationFilingDateFact + " and has no 'in' test on " + IpFactDocument.FirstApplicationFilingTypeFact
                + "; without it the date of another application is used when the first one is not recorded",
                IpFactDocument.FirstApplicationFilingDateFact);
        }
    }

    /// <summary>
    /// A list of triggers is for a next-fee rule only (task 405ad, rule 18): a CycleSchedule rule where every code of the list is an Action that
    /// settles the fee of its due Task type. Without a catalog, or with a due Task type it does not define (RV051), the codes are not judged;
    /// a code the catalog does not define is RV050's.
    /// </summary>
    private void CheckTriggerList(ActionTypeTrigger trigger)
    {
        if (!trigger.IsList)
        {
            return;
        }

        if (_doc.RuleType != RuleType.CycleSchedule)
        {
            Error(DiagnosticCodes.TriggerListNotAllowed, "/match/trigger", "a list of triggers is for a CycleSchedule rule that plans the next fee; this rule is a " + _doc.RuleType + " and has one trigger");
            return;
        }

        if (_doc.Cycle is not { } cycle || _ctx.Catalog?.FindTaskType(cycle.DueTaskType) is not { } taskType)
        {
            return;
        }

        var settling = taskType.SettlingActionCodes;
        for (var i = 0; i < trigger.Codes.Count; i++)
        {
            var code = trigger.Codes[i];
            if (!settling.Contains(code, StringComparer.Ordinal) && _ctx.Catalog.FindActionType(code) is not null)
            {
                Error(
                    DiagnosticCodes.TriggerListNotAllowed,
                    trigger.PointerOf(i),
                    "'" + code + "' does not settle a fee of Task type '" + taskType.Code + "'; a list of triggers names only the Action that Completed records there (paid or filed) and the notPayableAction ("
                    + (settling.Count == 0 ? "the Task type has neither" : string.Join(", ", settling) + (taskType.NotPayableActionCode is null ? "; the Task type has no notPayableAction" : string.Empty)) + ")",
                    code);
            }
        }
    }

    private void CheckTest(RuleTest test, string pointer)
    {
        var facts = CheckFactPath(test.Attr, Child(pointer, "attr"), "attr");

        switch (test)
        {
            case InTest inTest:
                CheckTestValues(inTest.Values, pointer);
                break;
            case NotInTest notIn:
                CheckTestValues(notIn.Values, pointer);
                break;
            case RangeTest range:
                CheckRangeShape(range, pointer);
                break;
        }

        foreach (var fact in facts)
        {
            // One finding: a test that fits the fact under no trigger is one mistake.
            if (CheckFactType(test, fact, pointer))
            {
                break;
            }
        }
    }

    /// <summary>
    /// A fact path: no <c>task.*</c> in the docketing domain (FR-06, FR-08: rules never read a Task's status or subject; this is the
    /// domain's rule, so another domain's pack may allow it, TF-5), the schema pattern, and for a single-segment <c>action.name</c>
    /// the Action type of each trigger must declare that fact. Returns the fact as each trigger Action type declares it.
    /// </summary>
    private IReadOnlyList<CatalogDeclaredFact> CheckFactPath(string path, string pointer, string field)
    {
        if (_docketing && (string.Equals(path, "task", StringComparison.Ordinal) || path.StartsWith("task.", StringComparison.Ordinal)))
        {
            Error(
                DiagnosticCodes.RuleReadsTask,
                pointer,
                field + " '" + Shorten(path) + "' reads a Task; a docketing rule never reads a Task's status or subject (FR-06, FR-08)",
                path);
            return [];
        }

        if (!Matches(path, ValidationPatterns.FactPath, pointer, field))
        {
            return [];
        }

        var segments = path.Split('.');
        if (segments.Length != 2 || !string.Equals(segments[0], "action", StringComparison.Ordinal))
        {
            // asset.* facts belong to the IP fact contract and derived.* to named code functions; neither has a registry in the core yet.
            return [];
        }

        var declared = new List<CatalogDeclaredFact>();
        foreach (var action in _triggerActions)
        {
            if (action.FindFact(segments[1]) is { } fact)
            {
                declared.Add(fact);
                continue;
            }

            Error(
                DiagnosticCodes.UnknownFact,
                pointer,
                field + " '" + path + "' is not a fact that Action type '" + action.Code + "' declares",
                path);
        }

        return declared;
    }

    private void CheckTestValues(IReadOnlyList<RuleTestValue> values, string pointer)
    {
        var valuesPointer = Child(pointer, "values");
        CheckCount(values.Count, 1, 200, valuesPointer, "values");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < values.Count; i++)
        {
            var value = values[i];
            var key = value.Text is not null ? "t:" + value.Text : "i:" + (value.Integer ?? 0).ToString(CultureInfo.InvariantCulture);
            if (!seen.Add(key))
            {
                Error(
                    DiagnosticCodes.DuplicateValue,
                    Item(valuesPointer, i),
                    "values lists '" + (value.Text ?? (value.Integer ?? 0).ToString(CultureInfo.InvariantCulture)) + "' more than once",
                    value.Text);
            }

            if (value.Text is not null)
            {
                // A label with a space cannot be written here: identity is by code (design 6.7).
                Matches(value.Text, ValidationPatterns.CodeValue, Item(valuesPointer, i), "test value");
            }
        }
    }

    private void CheckRangeShape(RangeTest range, string pointer)
    {
        if (range.Min is null && range.Max is null)
        {
            Error(DiagnosticCodes.TestShapeInvalid, pointer, "a range test needs a 'min', a 'max', or both");
        }

        if (range.Min is not null && range.MinInclusive is null)
        {
            Error(DiagnosticCodes.TestShapeInvalid, Child(pointer, "minInclusive"), "a 'min' states whether it is inclusive in 'minInclusive'");
        }

        if (range.Min is null && range.MinInclusive is not null)
        {
            Error(DiagnosticCodes.TestShapeInvalid, Child(pointer, "minInclusive"), "'minInclusive' without a 'min'");
        }

        if (range.Max is not null && range.MaxInclusive is null)
        {
            Error(DiagnosticCodes.TestShapeInvalid, Child(pointer, "maxInclusive"), "a 'max' states whether it is inclusive in 'maxInclusive'");
        }

        if (range.Max is null && range.MaxInclusive is not null)
        {
            Error(DiagnosticCodes.TestShapeInvalid, Child(pointer, "maxInclusive"), "'maxInclusive' without a 'max'");
        }
    }

    /// <summary>A test on a declared Action fact must fit its type (design 6.1: typed attributes). List facts cannot be tested (SV-12). True when it does not fit.</summary>
    private bool CheckFactType(RuleTest test, CatalogDeclaredFact fact, string pointer)
    {
        string? problem = null;
        switch (test)
        {
            case InTest inTest:
                problem = ValuesProblem(inTest.Values, fact);
                break;
            case NotInTest notIn:
                problem = ValuesProblem(notIn.Values, fact);
                break;
            case BoolTest when fact.Type != CatalogFactType.Boolean:
                problem = "a bool test needs a boolean fact";
                break;
            case RangeTest range:
                problem = RangeProblem(range, fact);
                break;
        }

        if (problem is not null)
        {
            Error(
                DiagnosticCodes.FactTypeMismatch,
                Child(pointer, "attr"),
                "fact '" + fact.Name + "' is " + FactTypeName(fact.Type) + ": " + problem,
                fact.Name);
        }

        return problem is not null;
    }

    private static string? ValuesProblem(IReadOnlyList<RuleTestValue> values, CatalogDeclaredFact fact) => fact.Type switch
    {
        CatalogFactType.Code => values.Any(v => v.Text is null) ? "a code fact is tested against codes, not integers" : null,
        CatalogFactType.Integer => values.Any(v => v.Text is not null) ? "an integer fact is tested against integers, not codes" : null,
        CatalogFactType.CodeList => "list facts cannot be tested yet (SV-12)",
        _ => "an in or notIn test needs a code or integer fact",
    };

    private static string? RangeProblem(RangeTest range, CatalogDeclaredFact fact)
    {
        var bounds = new[] { range.Min, range.Max }.Where(b => b is not null).Select(b => b!.Value).ToList();
        return fact.Type switch
        {
            CatalogFactType.Date => bounds.Any(b => b.Date is null) ? "a date fact takes date bounds" : null,
            CatalogFactType.Integer => bounds.Any(b => b.Integer is null) ? "an integer fact takes integer bounds" : null,
            _ => "a range test needs a date or integer fact",
        };
    }

    private static string FactTypeName(CatalogFactType type) => type switch
    {
        CatalogFactType.Date => "a date",
        CatalogFactType.Period => "a period",
        CatalogFactType.Code => "a code",
        CatalogFactType.CodeList => "a code list",
        CatalogFactType.Integer => "an integer",
        _ => "a boolean",
    };
}
