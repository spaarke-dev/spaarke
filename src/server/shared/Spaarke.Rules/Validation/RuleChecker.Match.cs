using System.Globalization;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Validation;

// The trigger and the unary tests of match (RV04x). Schema: $defs/match, test, factPath.
internal sealed partial class RuleChecker
{
    private void CheckMatch()
    {
        if (_doc.Match.Trigger is ActionTypeTrigger trigger)
        {
            _triggerAction = ActionCode(trigger.Code, "/match/trigger", "trigger");
        }

        // An unrecognized trigger shape is already reported (RV014).
        var tests = _doc.Match.Tests;
        CheckCount(tests.Count, 0, 20, "/match/tests", "match tests");
        for (var i = 0; i < tests.Count; i++)
        {
            CheckTest(tests[i], Item("/match/tests", i));
        }
    }

    private void CheckTest(RuleTest test, string pointer)
    {
        var fact = CheckFactPath(test.Attr, Child(pointer, "attr"), "attr");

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

        if (fact is not null)
        {
            CheckFactType(test, fact, pointer);
        }
    }

    /// <summary>
    /// A fact path: no <c>task.*</c> in the docketing domain (FR-06, FR-08: rules never read a Task's status or subject; this is the
    /// domain's rule, so another domain's pack may allow it, TF-5), the schema pattern, and for a single-segment <c>action.name</c>
    /// the Action type of the trigger must declare that fact. Returns the declared fact when it resolves.
    /// </summary>
    private CatalogDeclaredFact? CheckFactPath(string path, string pointer, string field)
    {
        if (_docketing && (string.Equals(path, "task", StringComparison.Ordinal) || path.StartsWith("task.", StringComparison.Ordinal)))
        {
            Error(
                DiagnosticCodes.RuleReadsTask,
                pointer,
                field + " '" + Shorten(path) + "' reads a Task; a docketing rule never reads a Task's status or subject (FR-06, FR-08)",
                path);
            return null;
        }

        if (!Matches(path, ValidationPatterns.FactPath, pointer, field))
        {
            return null;
        }

        var segments = path.Split('.');
        if (segments.Length != 2 || !string.Equals(segments[0], "action", StringComparison.Ordinal) || _triggerAction is null)
        {
            // asset.* facts belong to the IP fact contract and derived.* to named code functions; neither has a registry in the core yet.
            return null;
        }

        var declared = _triggerAction.FindFact(segments[1]);
        if (declared is null)
        {
            Error(
                DiagnosticCodes.UnknownFact,
                pointer,
                field + " '" + path + "' is not a fact that Action type '" + _triggerAction.Code + "' declares",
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

    /// <summary>A test on a declared Action fact must fit its type (design 6.1: typed attributes). List facts cannot be tested (SV-12).</summary>
    private void CheckFactType(RuleTest test, CatalogDeclaredFact fact, string pointer)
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
