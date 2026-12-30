using System.Globalization;
using System.Text.RegularExpressions;

namespace Spaarke.Rules.Migration.Normalise;

/// <summary>What the cross-check of the hand-typed <c>CalcCode</c> against the outcome rows found.</summary>
public sealed record CalcCodeResult(
    IReadOnlyDictionary<string, int> SyntaxCounts,
    int Compared,
    IReadOnlyList<long> NumericConflicts,
    IReadOnlyList<long> UnitConflicts);

/// <summary>
/// <c>CalcCode</c> is a hand-typed display mirror of the offsets (caret <c>days^months^years</c>,
/// slash <c>N/U</c>, suffixes <c>^99</c> and <c>^date</c>). The outcome rows are authoritative
/// (spec FR-11), so this class only reports the syntax in use and every rule whose CalcCode
/// disagrees with its outcome rows: on a number, or on the unit (days vs months).
/// </summary>
public static partial class CalcCodeCrossCheck
{
    public const string SyntaxEmpty = "empty";
    public const string SyntaxCaret = "caret";
    public const string SyntaxSlash = "slash";
    public const string SyntaxUnparsed = "unparsed";

    [GeneratedRegex(@"^\[([^\]\}]*)[\]\}]\]?\s*")]
    private static partial Regex LeadingBase();

    [GeneratedRegex(@"(-?\d+)\s*\^\s*(-?\d+)\s*\^\s*(-?\d+)")]
    private static partial Regex CaretTriple();

    [GeneratedRegex(@"\A[\s/|\-\d\^]*\z")]
    private static partial Regex CaretOnly();

    [GeneratedRegex(@"\^(.*)$")]
    private static partial Regex CaretSuffix();

    [GeneratedRegex(@"\A/?\s*(-?\d+)\s*/?\s*([YMDymd])?\s*/?\s*(?:\+\s*(\d+)\s*/?\s*([YMDymd])?\s*/?)?\z")]
    private static partial Regex SlashForm();

    [GeneratedRegex(@"\[[^\]\}]*[\]\}]")]
    private static partial Regex BracketGroup();

    [GeneratedRegex(@"\^(99|[<>]?\d+/\d+/\d+)\s*$")]
    private static partial Regex TrailingMarker();

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();

    /// <summary>Which of the legacy syntaxes a CalcCode is written in.</summary>
    public static string Syntax(string? calcCode)
    {
        if (string.IsNullOrWhiteSpace(calcCode))
        {
            return SyntaxEmpty;
        }

        var text = calcCode.Trim();
        var leading = LeadingBase().Match(text);
        if (leading.Success)
        {
            text = text[leading.Length..];
        }

        if (CaretTriple().IsMatch(text) && CaretOnly().IsMatch(text))
        {
            return SyntaxCaret;
        }

        var suffix = CaretSuffix().Match(text);
        var body = suffix.Success ? text[..suffix.Index] : text;
        return SlashForm().IsMatch(body) ? SyntaxSlash : SyntaxUnparsed;
    }

    public static CalcCodeResult Run(IReadOnlyList<NormalisedRule> rules)
    {
        var syntax = new SortedDictionary<string, int>(StringComparer.Ordinal)
        {
            [SyntaxEmpty] = 0,
            [SyntaxCaret] = 0,
            [SyntaxSlash] = 0,
            [SyntaxUnparsed] = 0,
        };
        var compared = 0;
        var numeric = new List<long>();
        var unit = new List<long>();

        foreach (var rule in rules.OrderBy(r => r.Id))
        {
            var calc = rule.Rule.CalcCode;
            syntax[Syntax(calc)]++;

            if (!string.IsNullOrEmpty(calc) && rule.Due is { } due && due.Amount != 0)
            {
                var days = Regex.IsMatch(calc, "/D");
                var months = Regex.IsMatch(calc, "/M");
                if ((days && due.Unit == 'M') || (months && !days && due.Unit == 'D'))
                {
                    unit.Add(rule.Id);
                }
            }

            if (string.IsNullOrWhiteSpace(calc) || rule.Due is null)
            {
                continue;
            }

            compared++;
            var numbers = Numbers(calc).Where(n => n != 0).ToHashSet();
            var d = Math.Abs(rule.Due.Amount);
            if (numbers.Count == 0 && d == 0)
            {
                continue;
            }

            var candidates = new HashSet<long> { d, Years(d) };
            if (rule.Final is { } final)
            {
                var f = Math.Abs(final.Amount);
                candidates.UnionWith([f, Years(f), f - d, Years(f - d)]);
            }

            if (!numbers.IsSubsetOf(candidates))
            {
                numeric.Add(rule.Id);
            }
        }

        return new CalcCodeResult(syntax, compared, numeric, unit);
    }

    private static long Years(long months) => months % 12 == 0 ? months / 12 : -1;

    private static IEnumerable<long> Numbers(string calcCode)
    {
        var text = BracketGroup().Replace(calcCode, string.Empty);
        text = TrailingMarker().Replace(text.Trim(), string.Empty);
        foreach (Match match in Digits().Matches(text))
        {
            yield return long.TryParse(match.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : long.MaxValue;
        }
    }
}
