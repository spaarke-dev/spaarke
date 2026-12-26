using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Analysis;

/// <summary>
/// The normal form of when a rule version applies to an Action (design 6.1: "each rule is a box in a finite attribute space"): its
/// trigger and, per fact, the conjunction of unary tests on that fact. The rule's own match tests are joined by the parts of
/// applicability the matcher reads outside the tests, each written as the test it amounts to (task 107, <c>RuleMatcher</c>):
/// <list type="bullet">
/// <item>the trigger: <c>action.typeCode in [trigger]</c>, so a test on the type code is judged against it;</item>
/// <item>the offices: <c>asset.office.st3Code in [offices]</c>, unless the scope says ANY (then the office is not read);</item>
/// <item>the IP types: <c>asset.ipType in [types]</c> (schema names);</item>
/// <item>the effective window: a range on the governing date, <c>[from, to]</c> inclusive (design 7.1). The Action's base date is the
/// fact <c>action.baseDate</c>; an asset date is its own fact; a cycle date is a dimension of its own per set of cycle parameters
/// (<see cref="CycleDateFactOf"/>) because its meaning belongs to the CycleSchedule evaluator (task 109) and each rule reads the date
/// its own parameters compute.</item>
/// </list>
/// A null fact fails <c>in</c> (and the matcher leaves a rule whose office, IP type or governing date is null undecided, never hit), so
/// the two agree on every value. Tests on different facts are independent: a conjunction of two normal forms is satisfiable exactly when
/// both triggers are equal and, fact by fact, some value passes the tests of both (<see cref="ConditionSpace"/>).
/// <para>A code-list fact (<see cref="ListFacts"/>) holds a set of codes, not one value: the matcher's <c>in</c> passes when ANY element
/// is listed and its <c>notIn</c> when none is (<c>RuleMatcher.In</c>), so its values are sets.</para>
/// </summary>
internal sealed class RuleCondition
{
    /// <summary>
    /// The asset facts that are code lists: the IP fact contract's <c>code[]</c> paths (contract 1.3.0 section 1.3:
    /// <c>office.treaties</c>; the other arrays of the contract hold objects, which the fact reader does not turn into a value). The
    /// fact reader gives every array of strings the list kind, so a contract change that adds a <c>code[]</c> path is added here.
    /// </summary>
    internal static IReadOnlyList<string> ContractCodeListFacts { get; } = ["asset.office.treaties"];

    /// <summary>The fact the matcher reads for the office (task 107).</summary>
    internal const string OfficeFact = "asset.office.st3Code";

    /// <summary>The fact the matcher reads for the IP type (task 107).</summary>
    internal const string IpTypeFact = "asset.ipType";

    /// <summary>
    /// The start of the dimension of a <c>cycleDate</c> governing date (<see cref="CycleDateFactOf"/>). Not a fact path (it cannot
    /// collide with one: fact paths start with a letter).
    /// </summary>
    internal const string CycleDateFact = "~cycleDate";

    private const string AnyOffice = "ANY";

    private RuleCondition(string? trigger, bool neverApplies, IReadOnlyList<FactTests> facts, IReadOnlyList<string> listFacts, string? cycleDate)
    {
        Trigger = trigger;
        NeverApplies = neverApplies;
        Facts = facts;
        ListFacts = listFacts;
        CycleDate = cycleDate;
    }

    /// <summary>
    /// The cycle-date dimension the rule's governing date is read from, or null when it is not governed by <c>cycleDate</c>. Each rule
    /// reads its OWN cycle date, computed from its cycle parameters, so two rules share the dimension only when those parameters agree
    /// (<see cref="CycleDateParameters.Key"/>; R3b-13).
    /// </summary>
    internal string? CycleDate { get; }

    /// <summary>The dimension of the cycle date <paramref name="rule"/> reads: <see cref="CycleDateFact"/>, then <c>#</c> and the key of its cycle parameters.</summary>
    internal static string CycleDateFactOf(RuleDocument rule) =>
        rule.Cycle is { } cycle ? CycleDateFact + "#" + CycleDateParameters.Key(cycle) : CycleDateFact;

    /// <summary>The name of a dimension as a message shows it: the cycle-date dimensions are all "cycleDate".</summary>
    internal static string DimensionName(string fact) => fact.StartsWith(CycleDateFact, StringComparison.Ordinal) ? "cycleDate" : fact;

    /// <summary>The facts the rule tests that are code lists (ordinal): <see cref="ContractCodeListFacts"/> and the trigger's declared <c>codeList</c> facts.</summary>
    internal IReadOnlyList<string> ListFacts { get; }

    /// <summary>The trigger Action type code this normal form is under; null when the trigger is of a shape this build does not know (then the rule never applies).</summary>
    internal string? Trigger { get; }

    /// <summary>True when the matcher can never decide the rule as hit, whatever the facts: an unknown trigger, or an asset governing date that names no fact.</summary>
    internal bool NeverApplies { get; }

    /// <summary>The tests per fact, ordered by fact (ordinal).</summary>
    internal IReadOnlyList<FactTests> Facts { get; }

    /// <summary>The tests on <paramref name="fact"/>, or null when the rule does not read it.</summary>
    internal IReadOnlyList<RuleTest>? TestsOn(string fact)
    {
        foreach (var entry in Facts)
        {
            if (string.Equals(entry.Fact, fact, StringComparison.Ordinal))
            {
                return entry.Tests;
            }
        }

        return null;
    }

    /// <summary>
    /// The normal forms of <paramref name="rule"/>, one per trigger in the order the rule names them (task 405ad, rule 18: a rule with a list
    /// of triggers is judged under each one). <paramref name="catalog"/> names the trigger's declared <c>codeList</c> facts.
    /// </summary>
    internal static IReadOnlyList<RuleCondition> Of(RuleDocument rule, CatalogSet? catalog = null) =>
        rule.Match.Trigger is ActionTypeTrigger triggers
            ? triggers.Codes.Select(code => Under(rule, code, catalog)).ToList()
            : [Under(rule, null, catalog)];

    private static RuleCondition Under(RuleDocument rule, string? trigger, CatalogSet? catalog)
    {
        var tests = new List<RuleTest>();
        var neverApplies = false;
        if (trigger is not null)
        {
            tests.Add(new InTest { Attr = FactReader.ActionTypeCode, Values = [RuleTestValue.FromText(trigger)] });
        }
        else
        {
            neverApplies = true;
        }

        if (!rule.Scope.Offices.Contains(AnyOffice, StringComparer.Ordinal))
        {
            tests.Add(new InTest { Attr = OfficeFact, Values = rule.Scope.Offices.Select(RuleTestValue.FromText).ToList() });
        }

        tests.Add(new InTest { Attr = IpTypeFact, Values = rule.Scope.IpTypes.Select(t => RuleTestValue.FromText(ContentEnumNames.ToSchemaName(t))).ToList() });

        var governing = GoverningFact(rule);
        if (governing is null)
        {
            neverApplies = true;
        }
        else
        {
            tests.Add(new RangeTest
            {
                Attr = governing,
                Min = RuleBound.FromDate(rule.Effective.From),
                MinInclusive = true,
                Max = rule.Effective.To is { } to ? RuleBound.FromDate(to) : null,
                MaxInclusive = rule.Effective.To is null ? null : true,
            });
        }

        tests.AddRange(rule.Match.Tests);
        var facts = tests
            .GroupBy(t => t.Attr, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new FactTests(g.Key, g.ToList()))
            .ToList();

        // An Action fact is read as action.{name} (RuleChecker.Match); the catalog types it.
        var declaredLists = catalog?.FindActionType(trigger)?.Facts.Where(f => f.Type == CatalogFactType.CodeList).Select(f => "action." + f.Name) ?? [];
        var lists = new HashSet<string>(ContractCodeListFacts.Concat(declaredLists), StringComparer.Ordinal);
        var listFacts = facts.Select(f => f.Fact).Where(lists.Contains).ToList();
        return new RuleCondition(trigger, neverApplies, facts, listFacts, governing is not null && rule.GoverningDate.Kind == RuleGoverningDateKind.CycleDate ? governing : null);
    }

    /// <summary>The fact the governing date is read from; null when it names none (the matcher then leaves the rule undecided).</summary>
    internal static string? GoverningFact(RuleDocument rule) => rule.GoverningDate.Kind switch
    {
        RuleGoverningDateKind.ActionBaseDate => FactReader.ActionBaseDate,
        RuleGoverningDateKind.CycleDate => CycleDateFactOf(rule),
        RuleGoverningDateKind.AssetDate => rule.GoverningDate.Fact,
        _ => null,
    };
}

/// <summary>The tests one rule's normal form puts on one fact.</summary>
/// <param name="Fact">The fact path (or <see cref="RuleCondition.CycleDateFact"/>).</param>
/// <param name="Tests">The tests, all of which must pass.</param>
internal sealed record FactTests(string Fact, IReadOnlyList<RuleTest> Tests);

/// <summary>
/// The finite value space of a set of normal forms. For each fact some condition tests, the tests of all the conditions cut the fact's
/// values into classes on which every test gives the same answer; the space holds one value per class:
/// <list type="bullet">
/// <item>null;</item>
/// <item>every code a test names, and one code none names (<see cref="OtherCode"/>): codes are only compared for equality;</item>
/// <item>for integers and dates, every bound or listed value <c>p</c> and its neighbours <c>p - 1</c> and <c>p + 1</c>: a test is
/// constant between two consecutive such points, and the gap between two points, when not empty, contains a neighbour;</item>
/// <item><c>false</c> and <c>true</c> when a test is a bool test.</item>
/// </list>
/// A fact with only isNull tests gets one non-null value. Each value is judged by the evaluator's own test semantics
/// (<c>RuleMatcher.Evaluate</c>), so the space agrees with evaluation by construction; a test that cannot compare a value (a range on a
/// code) does not pass it, as in the matcher (undecided, never hit). Values are ordered: null, codes (ordinal), the other code,
/// integers, dates, false, true.
/// <para>A code-list fact (<see cref="RuleCondition.ListFacts"/>) takes sets of codes. Its tests only ask which named codes a set holds
/// and whether it holds another, so its classes are null (also the empty list) and every non-empty subset of the named codes and
/// <see cref="OtherCode"/>. That is 2^(n+1) - 1 sets for n named codes; past <see cref="MaxListCodes"/> named codes the dimension is not
/// enumerated and is listed in <see cref="IncompleteFacts"/>, and a caller reports the question undecided instead of answering it.</para>
/// </summary>
internal sealed class ConditionSpace
{
    /// <summary>The value that stands for "a code no test names". It cannot be a real code: codes have no control characters.</summary>
    internal const string OtherCode = "\u0001other";

    /// <summary>The most distinct codes the tests on one code-list fact may name for the fact to be enumerated (4095 sets).</summary>
    internal const int MaxListCodes = 11;

    private readonly Dictionary<string, int> _index;

    internal ConditionSpace(IEnumerable<RuleCondition> conditions)
    {
        var list = conditions.ToList();
        Facts = list.SelectMany(c => c.Facts.Select(f => f.Fact)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var listFacts = new HashSet<string>(list.SelectMany(c => c.ListFacts), StringComparer.Ordinal);
        _index = new Dictionary<string, int>(StringComparer.Ordinal);
        var values = new List<IReadOnlyList<SpaceValue>>();
        var incomplete = new List<string>();
        for (var d = 0; d < Facts.Count; d++)
        {
            _index.Add(Facts[d], d);
            var tests = list.SelectMany(c => c.TestsOn(Facts[d]) ?? []).ToList();
            if (!listFacts.Contains(Facts[d]))
            {
                values.Add(Representatives(tests));
            }
            else if (ListRepresentatives(tests) is { } sets)
            {
                values.Add(sets);
            }
            else
            {
                // Not enumerated: one null value keeps the dimension's shape; callers read IncompleteFacts before any answer.
                values.Add([new SpaceValue(SpaceKind.Null, FactValue.Null)]);
                incomplete.Add(Facts[d]);
            }
        }

        Values = values;
        IncompleteFacts = incomplete;
        CycleDateFacts = Facts.Where(f => f.StartsWith(RuleCondition.CycleDateFact, StringComparison.Ordinal)).ToList();
    }

    /// <summary>
    /// The cycle-date dimensions (<see cref="RuleCondition.CycleDateFactOf"/>), one per distinct set of cycle parameters. With two or
    /// more of them the windows on them are windows on different dates of one right, so no answer that compares them is exact:
    /// callers report the question undecided (<see cref="CycleDatesDiffer"/>), as for <see cref="IncompleteFacts"/>.
    /// </summary>
    internal IReadOnlyList<string> CycleDateFacts { get; }

    /// <summary>True when the conditions read cycle dates computed from different cycle parameters (R3b-13).</summary>
    internal bool CycleDatesDiffer => CycleDateFacts.Count > 1;

    /// <summary>The dimensions: every fact some condition tests, ordinal.</summary>
    internal IReadOnlyList<string> Facts { get; }

    /// <summary>The values of each dimension, in the space's value order.</summary>
    internal IReadOnlyList<IReadOnlyList<SpaceValue>> Values { get; }

    /// <summary>The code-list facts whose tests name more than <see cref="MaxListCodes"/> codes: not enumerated, so no answer about them is exact.</summary>
    internal IReadOnlyList<string> IncompleteFacts { get; }

    /// <summary>True when dimension <paramref name="d"/> is a code-list fact that was not enumerated.</summary>
    internal bool IsIncomplete(int d) => IncompleteFacts.Contains(Facts[d], StringComparer.Ordinal);

    /// <summary>The values of each dimension that <paramref name="condition"/> accepts. A dimension it does not test accepts everything.</summary>
    internal Bits[] Accepts(RuleCondition condition)
    {
        var accepted = new Bits[Facts.Count];
        for (var d = 0; d < Facts.Count; d++)
        {
            accepted[d] = Bits.All(Values[d].Count);
        }

        foreach (var entry in condition.Facts)
        {
            var d = _index[entry.Fact];
            var bits = Bits.None(Values[d].Count);
            for (var v = 0; v < Values[d].Count; v++)
            {
                var value = Values[d][v].Value;
                if (entry.Tests.All(test => RuleMatcher.Evaluate(test, value) == true))
                {
                    bits = bits.With(v);
                }
            }

            accepted[d] = bits;
        }

        return accepted;
    }

    /// <summary>A short invariant rendering of one value: the code, the number, the ISO date, true or false, "(null)" or "(another code)".</summary>
    internal static string Render(SpaceValue value) => value.Value.Kind switch
    {
        FactKind.Null => "(null)",
        FactKind.Text when string.Equals(value.Value.Text, OtherCode, StringComparison.Ordinal) => "(another code)",
        FactKind.Codes => "[" + string.Join(", ", value.Value.Codes!.Select(c => string.Equals(c, OtherCode, StringComparison.Ordinal) ? "(another code)" : c)) + "]",
        _ => value.Value.ToTraceText() ?? "(null)",
    };

    /// <summary>
    /// The classes of a code-list fact: null, then every non-empty subset of the named codes and <see cref="OtherCode"/> (in mask order of
    /// the ordinal code list); null when more than <see cref="MaxListCodes"/> codes are named. Integer values never match a list (the
    /// matcher compares its elements with codes only), so only codes are read.
    /// </summary>
    private static List<SpaceValue>? ListRepresentatives(IEnumerable<RuleTest> tests)
    {
        var codes = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var test in tests)
        {
            var listed = test switch
            {
                InTest inTest => inTest.Values,
                NotInTest notIn => notIn.Values,
                _ => [],
            };
            foreach (var value in listed)
            {
                if (value.Text is { } text)
                {
                    codes.Add(text);
                }
            }
        }

        if (codes.Count > MaxListCodes)
        {
            return null;
        }

        var elements = codes.Append(OtherCode).ToList();
        var values = new List<SpaceValue> { new(SpaceKind.Null, FactValue.Null) };
        for (var mask = 1; mask < 1 << elements.Count; mask++)
        {
            var set = new List<string>();
            for (var e = 0; e < elements.Count; e++)
            {
                if ((mask & (1 << e)) != 0)
                {
                    set.Add(elements[e]);
                }
            }

            values.Add(new SpaceValue(SpaceKind.CodeSet, FactValue.OfCodes(set)));
        }

        return values;
    }

    private static List<SpaceValue> Representatives(IEnumerable<RuleTest> tests)
    {
        var codes = new SortedSet<string>(StringComparer.Ordinal);
        var integers = new SortedSet<long>();
        var dates = new SortedSet<LocalDate>();
        var hasCode = false;
        var hasBool = false;
        foreach (var test in tests)
        {
            switch (test)
            {
                case InTest inTest:
                    hasCode |= AddListed(inTest.Values, codes, integers);
                    break;
                case NotInTest notIn:
                    hasCode |= AddListed(notIn.Values, codes, integers);
                    break;
                case BoolTest:
                    hasBool = true;
                    break;
                case RangeTest range:
                    AddBound(range.Min, integers, dates);
                    AddBound(range.Max, integers, dates);
                    break;
            }
        }

        var onlyNullTests = !hasCode && !hasBool && integers.Count == 0 && dates.Count == 0;
        var values = new List<SpaceValue> { new(SpaceKind.Null, FactValue.Null) };
        if (hasCode || onlyNullTests)
        {
            values.AddRange(codes.Select(c => new SpaceValue(SpaceKind.Code, FactValue.OfText(c))));
            values.Add(new SpaceValue(SpaceKind.Code, FactValue.OfText(OtherCode)));
        }

        values.AddRange(Neighbourhood(integers).Select(i => new SpaceValue(SpaceKind.Integer, FactValue.OfInteger(i))));
        values.AddRange(Neighbourhood(dates).Select(d => new SpaceValue(SpaceKind.Date, FactValue.OfDate(d))));
        if (hasBool)
        {
            values.Add(new SpaceValue(SpaceKind.Boolean, FactValue.OfBoolean(false)));
            values.Add(new SpaceValue(SpaceKind.Boolean, FactValue.OfBoolean(true)));
        }

        return values;
    }

    /// <summary>Adds the listed values; true when one of them is a code.</summary>
    private static bool AddListed(IReadOnlyList<RuleTestValue> values, SortedSet<string> codes, SortedSet<long> integers)
    {
        var hasCode = false;
        foreach (var value in values)
        {
            if (value.Text is { } text)
            {
                codes.Add(text);
                hasCode = true;
            }
            else if (value.Integer is { } integer)
            {
                integers.Add(integer);
            }
        }

        return hasCode;
    }

    private static void AddBound(RuleBound? bound, SortedSet<long> integers, SortedSet<LocalDate> dates)
    {
        if (bound?.Integer is { } integer)
        {
            integers.Add(integer);
        }
        else if (bound?.Date is { } date)
        {
            dates.Add(date);
        }
    }

    private static SortedSet<long> Neighbourhood(SortedSet<long> points)
    {
        var result = new SortedSet<long>();
        foreach (var p in points)
        {
            result.Add(p);
            if (p > long.MinValue)
            {
                result.Add(p - 1);
            }

            if (p < long.MaxValue)
            {
                result.Add(p + 1);
            }
        }

        return result;
    }

    private static SortedSet<LocalDate> Neighbourhood(SortedSet<LocalDate> points)
    {
        var result = new SortedSet<LocalDate>();
        foreach (var p in points)
        {
            result.Add(p);
            if (p > LocalDate.MinIsoValue)
            {
                result.Add(p.PlusDays(-1));
            }

            if (p < LocalDate.MaxIsoValue)
            {
                result.Add(p.PlusDays(1));
            }
        }

        return result;
    }
}

/// <summary>The kind of a value of the space; integers and dates are ordered kinds (a gap between two ranges is a real gap).</summary>
internal enum SpaceKind
{
    Null,
    Code,
    Integer,
    Date,
    Boolean,

    /// <summary>A non-empty set of codes: the value of a code-list fact (unordered: a gap between two sets is not a range).</summary>
    CodeSet,
}

/// <summary>One value of a dimension of the space, standing for its class.</summary>
internal readonly record struct SpaceValue(SpaceKind Kind, FactValue Value);

/// <summary>An immutable set of value indexes of one dimension (a bit set).</summary>
internal readonly struct Bits : IEquatable<Bits>
{
    private readonly ulong[] _words;

    private Bits(ulong[] words, int count)
    {
        _words = words;
        Count = count;
    }

    /// <summary>The size of the dimension.</summary>
    internal int Count { get; }

    internal bool IsEmpty => _words.All(w => w == 0);

    internal static Bits None(int count) => new(new ulong[(count + 63) / 64], count);

    internal static Bits All(int count)
    {
        var bits = None(count);
        for (var i = 0; i < count; i++)
        {
            bits._words[i / 64] |= 1UL << (i % 64);
        }

        return bits;
    }

    internal bool Contains(int index) => (_words[index / 64] & (1UL << (index % 64))) != 0;

    internal Bits With(int index)
    {
        var words = (ulong[])_words.Clone();
        words[index / 64] |= 1UL << (index % 64);
        return new Bits(words, Count);
    }

    internal Bits And(Bits other) => Combine(other, (a, b) => a & b);

    internal Bits Or(Bits other) => Combine(other, (a, b) => a | b);

    internal Bits AndNot(Bits other) => Combine(other, (a, b) => a & ~b);

    /// <summary>The lowest index in the set, or -1.</summary>
    internal int First()
    {
        for (var i = 0; i < Count; i++)
        {
            if (Contains(i))
            {
                return i;
            }
        }

        return -1;
    }

    public bool Equals(Bits other) => Count == other.Count && _words.AsSpan().SequenceEqual(other._words);

    public override bool Equals(object? obj) => obj is Bits other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var word in _words)
        {
            hash.Add(word);
        }

        return hash.ToHashCode();
    }

    private Bits Combine(Bits other, Func<ulong, ulong, ulong> op)
    {
        var words = new ulong[_words.Length];
        for (var i = 0; i < words.Length; i++)
        {
            words[i] = op(_words[i], other._words[i]);
        }

        return new Bits(words, Count);
    }
}

/// <summary>ISO text for the dates the deep checks print (invariant, whatever the thread culture is).</summary>
internal static class DeepText
{
    internal static string Iso(LocalDate date) => LocalDatePattern.Iso.Format(date);
}
