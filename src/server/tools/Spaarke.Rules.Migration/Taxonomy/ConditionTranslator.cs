using System.Globalization;
using System.Text.Json.Nodes;
using Spaarke.Rules.Migration.Assemble;
using Spaarke.Rules.Migration.Emit;
using Spaarke.Rules.Migration.Normalise;
using Spaarke.Rules.Migration.Vocabulary;

namespace Spaarke.Rules.Migration.Taxonomy;

/// <summary>A document signal a legacy condition tests: a document code (or a title phrase) and how it matches.</summary>
/// <param name="Value">The cleaned legacy value.</param>
/// <param name="Partial">True for a substring or prefix test (Contains, StartsWith).</param>
/// <param name="Title">True for a title phrase (a description test, or a value that is not code-shaped).</param>
public sealed record DocumentSignal(string Value, bool Partial, bool Title);

/// <summary>What the conditions of one legacy rule translate to. <see cref="Failure"/> is set when any condition does not translate.</summary>
public sealed class Translation
{
    /// <summary>Action names the rule triggers on (one draft per name).</summary>
    public List<string> TriggerActions { get; } = [];

    /// <summary>Document signals the rule triggers on.</summary>
    public List<DocumentSignal> Documents { get; } = [];

    /// <summary>Asset date facts the rule requires to be set ("is not null"), in condition order: the first is the milestone trigger.</summary>
    public List<string> SetFacts { get; } = [];

    /// <summary>The match tests, in a stable order.</summary>
    public List<JsonObject> Tests { get; } = [];

    /// <summary>Conditions on a Task (subject, status, due date): only tier and cycle rules may carry them.</summary>
    public List<NormalisedCondition> TaskConditions { get; } = [];

    public DateOnly? EffectiveFrom { get; set; }

    public DateOnly? EffectiveTo { get; set; }

    public SortedSet<string> Gaps { get; } = new(StringComparer.Ordinal);

    /// <summary>Why the rule cannot be drafted, or null.</summary>
    public string? Failure { get; set; }

    /// <summary>True for legacy rules whose condition was only "the Action date is set" (any recorded Action satisfies it).</summary>
    public bool ImpliedOnly { get; set; }

    /// <summary>True when a condition tests the legacy "Filing Date" (R4a-8).</summary>
    public bool ReadsFilingDate { get; set; }
}

/// <summary>
/// Legacy conditions to schema v1 match parts (task 203): an Action type trigger, a document signal, a milestone trigger, unary tests
/// on declared asset facts, and an effective window. Identity is by code: Action names become Action type codes, legacy picklist
/// values become IP codes (filing types, route, lifecycle). A condition this table does not cover is a failure, never a dropped test:
/// the legacy rule fired only when it held (MS-24). The tables follow the 005 gap decisions: notIn over a nullable parent fact keeps
/// <c>matchesNull: true</c> where legacy fired on an empty value (G11, listed for review).
/// </summary>
public static class ConditionTranslator
{
    public const string FilingTypeCode = "asset.filingType.code";
    public const string RouteCode = "asset.filingType.routeCode";
    public const string FilingKindCode = "asset.filingType.filingKindCode";

    /// <summary>The Madrid route codes (contract 1.2): an international registration and a designation under it.</summary>
    private static readonly string[] MadridRoutes = ["MADRID_DESIGNATION", "MADRID_IR"];

    /// <summary>The parent right's office (IP fact contract 1.3.0, <c>parent.officeSt3Code</c>).</summary>
    public const string ParentOffice = "asset.parent.officeSt3Code";
    public const string Lifecycle = "asset.status.lifecycle";

    private static readonly string[] DateFormats = ["M/d/yyyy", "MM/dd/yyyy", "M/d/yyyy H:mm:ss", "yyyy-MM-dd"];

    /// <summary>Translates every condition of the rule for the given offices and IP types.</summary>
    /// <param name="rule">The legacy rule.</param>
    /// <param name="offices">The rule's ST.3 offices.</param>
    /// <param name="ipTypes">The rule's IP types.</param>
    /// <param name="actionNames">The Action names of the vocabulary (comparison keys), for enumerating a text match.</param>
    /// <param name="localFiling">The asset fact of the legacy local filing date for this rule (<see cref="FactTaxonomy.LocalFilingFact"/>), or null when none.</param>
    public static Translation Translate(NormalisedRule rule, IReadOnlyList<string> offices, IReadOnlyList<string> ipTypes, IReadOnlyCollection<string> actionNames, string? localFiling)
    {
        var result = new Translation();
        var groups = rule.Format.Groups;
        if (groups is null || rule.Format.Note == ConditionFormatNote.CountMismatch)
        {
            result.Failure = "condition format not an AND of OR groups over its conditions";
            return result;
        }

        var ranges = new SortedDictionary<string, (string? Min, bool MinInclusive, string? Max, bool MaxInclusive)>(StringComparer.Ordinal);
        var context = new Context(offices, ipTypes, actionNames, localFiling, result, ranges);
        foreach (var group in groups)
        {
            if (group.Any(n => n < 1 || n > rule.Conditions.Count))
            {
                result.Failure = "condition format names a condition that does not exist";
                return result;
            }

            var conditions = group.Select(n => rule.Conditions[n - 1]).ToArray();
            if (conditions.Length > 1
                && (conditions.Select(c => c.Field).Distinct(StringComparer.Ordinal).Count() > 1
                    || conditions.Any(c => c.Operator != LegacyRead.EqualTo)))
            {
                result.Failure = "OR across fields or operators (G13)";
                return result;
            }

            context.Apply(conditions[0].Field, conditions[0].Operator, conditions[0].ValueType, conditions.Select(c => c).ToArray());
            if (result.Failure is not null)
            {
                return result;
            }
        }

        foreach (var (attr, range) in ranges)
        {
            var test = new JsonObject { ["attr"] = attr, ["test"] = "range" };
            if (range.Min is not null)
            {
                test["min"] = range.Min;
                test["minInclusive"] = range.MinInclusive;
            }

            if (range.Max is not null)
            {
                test["max"] = range.Max;
                test["maxInclusive"] = range.MaxInclusive;
            }

            result.Tests.Add(test);
        }

        if (result.EffectiveFrom is { } from && result.EffectiveTo is { } to && to < from)
        {
            result.Failure = "the Action date window is empty";
        }

        return result;
    }

    /// <summary>A date in a legacy value (US month/day/year), or null.</summary>
    public static DateOnly? ParseDate(string? value) =>
        DateTime.TryParseExact(Text.Clean(value), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? DateOnly.FromDateTime(parsed)
            : null;

    public static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static JsonObject In(string attr, IEnumerable<string> values) =>
        new() { ["attr"] = attr, ["test"] = "in", ["values"] = DraftJson.Array(values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)) };

    public static JsonObject NotIn(string attr, IEnumerable<string> values, bool matchesNull) =>
        new() { ["attr"] = attr, ["test"] = "notIn", ["values"] = DraftJson.Array(values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)), ["matchesNull"] = matchesNull };

    public static JsonObject IsNull(string attr, bool value) => new() { ["attr"] = attr, ["test"] = "isNull", ["value"] = value };

    private sealed class Context(
        IReadOnlyList<string> offices,
        IReadOnlyList<string> ipTypes,
        IReadOnlyCollection<string> actionNames,
        string? localFiling,
        Translation result,
        SortedDictionary<string, (string? Min, bool MinInclusive, string? Max, bool MaxInclusive)> ranges)
    {
        private void Fail(string reason) => result.Failure ??= reason;

        private void AddTest(JsonObject test)
        {
            var text = test.ToJsonString();
            if (!result.Tests.Any(t => t.ToJsonString() == text))
            {
                result.Tests.Add(test);
            }
        }

        public void Apply(string field, string op, string valueType, IReadOnlyList<NormalisedCondition> conditions)
        {
            var values = conditions.Select(c => Text.Clean(c.Value)).ToArray();
            var isNull = conditions.All(c => c.IsNullLiteral || string.IsNullOrWhiteSpace(c.Value));
            var keys = values.Select(v => v.ToLowerInvariant()).ToArray();

            if (field.StartsWith("Task/Action.", StringComparison.Ordinal))
            {
                result.TaskConditions.AddRange(conditions);
                return;
            }

            if (valueType is "Today" or "LAST_N_Days" or "NEXT_N_Days" or "LAST_N_Months" or "NEXT_N_Months")
            {
                Fail("test against today's date (G5): " + field);
                return;
            }

            switch (field)
            {
                case VocabularyExtractor.ActionType:
                    ActionType(op, values, isNull);
                    return;
                case VocabularyExtractor.DocumentCode or "Document-CurrentDocument.Document Code":
                case VocabularyExtractor.DocumentDescription:
                    Document(field, op, values);
                    return;
                case LegacyRead.ActionDate:
                    ActionDate(op, values, isNull);
                    return;
                case "IPRight.Procedure":
                    Procedure(op, keys);
                    return;
                case "IPRight.Parent Country Code":
                    ParentCountry(op, values);
                    return;
                case "IPRight.IP Right Status":
                    if (op == LegacyRead.EqualTo && keys.All(k => k == "in force"))
                    {
                        AddTest(In(Lifecycle, ["IN_FORCE"]));
                        return;
                    }

                    Fail("IP right status test other than 'in force'");
                    return;
                case "IPRight.Provisional":
                    Provisional(op, keys);
                    return;
                case "IPRight.Relationship to Parent":
                    Relationship(op, keys, isNull);
                    return;
                case "IPRight.First Priority Number" when op == LegacyRead.NotEqualTo && isNull:
                    AddTest(IsNull(FactTaxonomy.EarliestPriority, false));
                    result.Gaps.Add(FullGaps.ProxyTest);
                    return;
            }

            if (FactTaxonomy.IsLocalFiling(field) && localFiling is null)
            {
                Fail(FactTaxonomy.LocalFilingUndecided + ": " + field);
                return;
            }

            if (field.StartsWith("IPRight.", StringComparison.Ordinal) && FactTaxonomy.FactOf(field, ipTypes, localFiling) is { } fact)
            {
                if (FactTaxonomy.ReadsLegacyFilingDate(field))
                {
                    result.ReadsFilingDate = true;
                }

                AssetDate(field, fact, op, values, isNull);
                return;
            }

            Fail("untranslated condition: " + field);
        }

        private void ActionType(string op, IReadOnlyList<string> values, bool isNull)
        {
            if (op == LegacyRead.NotEqualTo && isNull)
            {
                return;
            }

            if (result.TriggerActions.Count > 0)
            {
                Fail("two Action type tests in one rule");
                return;
            }

            if (op == LegacyRead.EqualTo && !isNull)
            {
                result.TriggerActions.AddRange(values.Distinct(StringComparer.Ordinal));
                return;
            }

            if (op is "Contains" or "StartsWith" && values.Count == 1 && values[0].Length > 0)
            {
                var needle = values[0].ToLowerInvariant();
                var matches = actionNames
                    .Where(n => op == "Contains" ? n.Contains(needle, StringComparison.Ordinal) : n.StartsWith(needle, StringComparison.Ordinal))
                    .Order(StringComparer.Ordinal)
                    .ToArray();
                if (matches.Length is >= 1 and <= 5)
                {
                    result.TriggerActions.AddRange(matches);
                    result.Gaps.Add(FullGaps.TextMatchEnumerated);
                    return;
                }

                Fail($"text match on the Action type matches {matches.Length} Action names (1 to 5 are enumerated)");
                return;
            }

            Fail("Action type test " + op);
        }

        private void Document(string field, string op, IReadOnlyList<string> values)
        {
            var partial = op is "Contains" or "StartsWith";
            if (op != LegacyRead.EqualTo && !partial)
            {
                Fail("document test " + op);
                return;
            }

            foreach (var value in values.Where(v => v.Length > 0))
            {
                var title = field == VocabularyExtractor.DocumentDescription || !CodeShaped(value);
                result.Documents.Add(new DocumentSignal(value, partial, title));
            }
        }

        private void ActionDate(string op, IReadOnlyList<string> values, bool isNull)
        {
            if (op == LegacyRead.NotEqualTo && isNull)
            {
                result.ImpliedOnly = true;
                return;
            }

            if (values.Count != 1 || ParseDate(values[0]) is not { } date)
            {
                Fail("Action date test " + op);
                return;
            }

            switch (op)
            {
                case "GreaterThanOrEqualTo":
                    result.EffectiveFrom = Later(result.EffectiveFrom, date);
                    break;
                case "GreaterThan":
                    result.EffectiveFrom = Later(result.EffectiveFrom, date.AddDays(1));
                    break;
                case "LessThan":
                    result.EffectiveTo = Earlier(result.EffectiveTo, date.AddDays(-1));
                    break;
                case "LessThanOrEqualTo":
                    result.EffectiveTo = Earlier(result.EffectiveTo, date);
                    break;
                default:
                    Fail("Action date test " + op);
                    return;
            }
        }

        private void AssetDate(string field, string fact, string op, IReadOnlyList<string> values, bool isNull)
        {
            if (!FactTaxonomy.ContractFacts.Contains(fact))
            {
                result.Gaps.Add(FullGaps.FactProposed);
            }

            if (isNull && op == LegacyRead.NotEqualTo)
            {
                if (!result.SetFacts.Contains(fact, StringComparer.Ordinal))
                {
                    result.SetFacts.Add(fact);
                }

                return;
            }

            if (field == FactTaxonomy.PriorityElseFiling)
            {
                Fail("test on the priority-else-filing date other than 'is set'");
                return;
            }

            if (isNull && op == LegacyRead.EqualTo)
            {
                AddTest(IsNull(fact, true));
                return;
            }

            if (values.Count != 1 || ParseDate(values[0]) is not { } date)
            {
                Fail("asset date test " + op + " on " + field);
                return;
            }

            var iso = Iso(date);
            var range = ranges.GetValueOrDefault(fact);
            switch (op)
            {
                case "GreaterThanOrEqualTo" or "GreaterThan" when range.Min is null:
                    range = range with { Min = iso, MinInclusive = op == "GreaterThanOrEqualTo" };
                    break;
                case "LessThanOrEqualTo" or "LessThan" when range.Max is null:
                    range = range with { Max = iso, MaxInclusive = op == "LessThanOrEqualTo" };
                    break;
                default:
                    Fail("asset date test " + op + " on " + field);
                    return;
            }

            ranges[fact] = range;
        }

        private void Procedure(string op, IReadOnlyList<string> keys)
        {
            // "National or Divisional" is the national route: a divisional is filed directly at the office (MG-16).
            var national = keys.Contains("national") && keys.All(k => k is "national" or "divisional");
            if (national && keys.Contains("divisional"))
            {
                result.Gaps.Add(FullGaps.RouteKindProposed);
            }

            if (op == LegacyRead.EqualTo && national)
            {
                AddTest(In(RouteCode, ["NATIONAL"]));
                return;
            }

            if (op == LegacyRead.NotEqualTo && national)
            {
                AddTest(NotIn(RouteCode, ["NATIONAL"], matchesNull: true));
                result.Gaps.Add(FullGaps.NullTolerantNotIn);
                return;
            }

            // A code list is used only when every (office, IP type) pair of the scope has a code; a partial list would drop the
            // pairs with none from an "in" test and let them through a "notIn" test (R4a-3). Otherwise the route or kind test,
            // which does not depend on the office, carries the legacy meaning (MG-16).
            if (op == LegacyRead.EqualTo && keys.All(k => k == "divisional"))
            {
                var (codes, complete) = Each((office, ipType) => FilingTypeTaxonomy.Divisional(office, ipType));
                if (complete)
                {
                    AddTest(In(FilingTypeCode, codes));
                    return;
                }

                AddTest(In(FilingKindCode, ["DIVISIONAL"]));
                result.Gaps.Add(FullGaps.RouteKindProposed);
                return;
            }

            if (keys.Count == 1 && keys[0] == "madrid" && op is "Contains" or "DoesNotContains")
            {
                var (codes, complete) = Each((office, ipType) => ipType == "TRADEMARK" ? FilingTypeTaxonomy.Madrid(office) : null);
                if (complete)
                {
                    AddTest(op == "Contains" ? In(FilingTypeCode, codes) : NotIn(FilingTypeCode, codes, matchesNull: false));
                    return;
                }

                AddTest(op == "Contains" ? In(RouteCode, MadridRoutes) : NotIn(RouteCode, MadridRoutes, matchesNull: true));
                result.Gaps.Add(FullGaps.RouteKindProposed);
                if (op != "Contains")
                {
                    result.Gaps.Add(FullGaps.NullTolerantNotIn);
                }

                return;
            }

            Fail("procedure test with no filing-type code: " + string.Join("|", keys));
        }

        private void ParentCountry(string op, IReadOnlyList<string> values)
        {
            var codes = values.Select(v => v.ToUpperInvariant()).ToArray();
            if (codes.Length == 0 || codes.Any(c => c.Length != 2 || !c.All(char.IsAsciiLetterUpper)))
            {
                Fail("parent country test on a value that is not an office code");
                return;
            }

            if (op == LegacyRead.EqualTo)
            {
                AddTest(In(ParentOffice, codes));
                return;
            }

            if (op == LegacyRead.NotEqualTo)
            {
                AddTest(NotIn(ParentOffice, codes, matchesNull: true));
                result.Gaps.Add(FullGaps.NullTolerantNotIn);
                return;
            }

            Fail("parent country test " + op);
        }

        private void Provisional(string op, IReadOnlyList<string> keys)
        {
            // A provisional is a patent filing type (US; AU and IN since IP task 017). Every office of the rule needs one, or the code
            // list would drop the offices with none (R4a-3); the reason text keeps its report group (provisionalOutsideUs).
            var codes = offices.Select(o => FilingTypeTaxonomy.Provisional(o, "PATENT")).ToArray();
            if (codes.Any(c => c is null) || keys.Count != 1)
            {
                Fail("provisional flag outside the US");
                return;
            }

            var yes = keys[0] is "true" or "yes";
            var no = keys[0] is "false" or "no";
            if ((op == LegacyRead.EqualTo && yes) || (op == LegacyRead.NotEqualTo && no))
            {
                AddTest(In(FilingTypeCode, codes.OfType<string>()));
                return;
            }

            if ((op == LegacyRead.EqualTo && no) || (op == LegacyRead.NotEqualTo && yes))
            {
                AddTest(NotIn(FilingTypeCode, codes.OfType<string>(), matchesNull: false));
                return;
            }

            Fail("provisional flag test " + op);
        }

        private void Relationship(string op, IReadOnlyList<string> keys, bool isNull)
        {
            if (isNull)
            {
                Fail("relationship to parent tested against null (no parent): no fact yet (G11)");
                return;
            }

            if (op == LegacyRead.EqualTo && keys.All(k => k == "claims priority"))
            {
                AddTest(IsNull(FactTaxonomy.EarliestPriority, false));
                result.Gaps.Add(FullGaps.ProxyTest);
                return;
            }

            // As for procedures (R4a-3): the code list only when every pair of the scope has a code for every value of the test.
            var codes = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var key in keys)
            {
                var (forKey, complete) = Each((office, ipType) => null, key);
                if (!complete)
                {
                    RelationshipByRouteOrKind(op, keys, key, partial: forKey.Count > 0);
                    return;
                }

                codes.UnionWith(forKey);
            }

            if (op == LegacyRead.EqualTo)
            {
                AddTest(In(FilingTypeCode, codes));
            }
            else if (op == LegacyRead.NotEqualTo)
            {
                AddTest(NotIn(FilingTypeCode, codes, matchesNull: false));
            }
            else
            {
                Fail("relationship to parent test " + op);
            }
        }

        /// <summary>
        /// A relationship with no filing-type code at some or all of the rule's (office, IP type) pairs, tested on the route or kind code
        /// instead (review Q6.2, MG-16), when every value of the test maps onto the same attribute; otherwise a failure naming the first
        /// value with no code (<paramref name="partial"/>: the value has a code at some pairs only).
        /// </summary>
        private void RelationshipByRouteOrKind(string op, IReadOnlyList<string> keys, string missingKey, bool partial)
        {
            var mapped = keys.Select(RouteOrKind).ToArray();
            if (mapped.Any(m => m is null) || mapped.Select(m => m!.Value.Attribute).Distinct(StringComparer.Ordinal).Count() != 1
                || op is not (LegacyRead.EqualTo or LegacyRead.NotEqualTo))
            {
                Fail((partial ? "relationship to parent with a filing-type code at only some offices: " : "relationship to parent with no filing-type code: ") + missingKey);
                return;
            }

            var attribute = mapped[0]!.Value.Attribute;
            var values = mapped.SelectMany(m => m!.Value.Values).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            result.Gaps.Add(FullGaps.RouteKindProposed);
            if (op == LegacyRead.EqualTo)
            {
                AddTest(In(attribute, values));
                return;
            }

            AddTest(NotIn(attribute, values, matchesNull: true));
            result.Gaps.Add(FullGaps.NullTolerantNotIn);
        }

        /// <summary>The route or kind code a legacy relationship value names (review Q6.2), or null.</summary>
        internal static (string Attribute, string[] Values)? RouteOrKind(string relationshipKey) => relationshipKey switch
        {
            "divisional" => (FilingKindCode, ["DIVISIONAL"]),
            "continuation" => (FilingKindCode, ["CONTINUATION"]),
            "continuation-in-part" => (FilingKindCode, ["CIP"]),
            "national/regional phase" => (RouteCode, ["PCT_NATIONAL_PHASE", "REGIONAL_PCT_PHASE"]),
            "international design" => (RouteCode, ["HAGUE_DESIGNATION"]),
            _ => null,
        };

        /// <summary>
        /// The codes one function gives over every office and IP type of the rule (or the relationship table when a key is given), and
        /// whether every (office, IP type) pair gave one.
        /// </summary>
        private (IReadOnlyCollection<string> Codes, bool Complete) Each(Func<string, string, string?> map, string? relationshipKey = null)
        {
            var codes = new SortedSet<string>(StringComparer.Ordinal);
            var complete = true;
            foreach (var office in offices)
            {
                foreach (var ipType in ipTypes)
                {
                    IReadOnlyList<string> forPair = relationshipKey is not null
                        ? FilingTypeTaxonomy.Relationship(relationshipKey, office, ipType)
                        : map(office, ipType) is { } code ? [code] : [];
                    complete &= forPair.Count > 0;
                    codes.UnionWith(forPair);
                }
            }

            return (codes, complete);
        }

        private static DateOnly Later(DateOnly? current, DateOnly candidate) => current is { } c && c > candidate ? c : candidate;

        private static DateOnly Earlier(DateOnly? current, DateOnly candidate) => current is { } c && c < candidate ? c : candidate;

        private static bool CodeShaped(string value) =>
            value.Length is > 0 and <= 64 && char.IsAsciiLetterOrDigit(value[0]) && value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '.' or '/' or '-');
    }
}
