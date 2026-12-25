using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Mapping.Transforms;

/// <summary>
/// <c>parse_number(column, {const: culture})</c>: the number the text states, as that culture writes numbers. The groups of a grouped
/// number have three digits each, so <c>1,5</c> is no number in <c>en-US</c> rather than fifteen. One sign may stand before the digits, and
/// the whole part may be left out before decimals (<c>-.50</c>). A value the source already holds as a number is taken as it is.
/// </summary>
/// <remarks>
/// The separators and the minus signs of each culture stand here, not in the machine's culture data: the job runs without that data, and the data changes
/// between versions. Another culture is one more line, with its test.
/// </remarks>
internal sealed class ParseNumberFunction : ITransformFunction
{
    private const string Spaces = " \u00A0\u202F";
    private const string Apostrophes = "'\u2019";
    private const string Hyphen = "-";
    private const string HyphenOrMinusSign = "-\u2212";

    private static readonly FrozenDictionary<string, (char Point, string Groups, string Minus)> Cultures = new Dictionary<string, (char, string, string)>
    {
        ["de-CH"] = ('.', Apostrophes, Hyphen),
        ["de-DE"] = (',', ".", Hyphen),
        ["en-AU"] = ('.', ",", Hyphen),
        ["en-CA"] = ('.', ",", Hyphen),
        ["en-GB"] = ('.', ",", Hyphen),
        ["en-US"] = ('.', ",", Hyphen),
        ["es-ES"] = (',', ".", Hyphen),
        ["fr-FR"] = (',', Spaces, Hyphen),
        ["it-IT"] = (',', ".", Hyphen),
        ["nl-NL"] = (',', ".", Hyphen),
        ["pl-PL"] = (',', Spaces, Hyphen),
        ["pt-BR"] = (',', ".", Hyphen),
        ["sv-SE"] = (',', Spaces, HyphenOrMinusSign),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    public string Name => "parse_number";

    public int MinArguments => 2;

    public int? MaxArguments => 2;

    public IReadOnlyList<string> CheckArguments(IReadOnlyList<TransformArgument> arguments)
    {
        var reasons = new List<string>();
        if (TransformValues.IsNoColumn(arguments, 0, out var reason))
        {
            reasons.Add(reason);
        }

        if (TransformValues.ConstantText(arguments, 1) is not { } culture || !Cultures.ContainsKey(culture))
        {
            reasons.Add($"argument 2, the culture, must be a constant, one of {string.Join(", ", Cultures.Keys.Order(StringComparer.Ordinal))}");
        }

        return reasons;
    }

    public TransformResult Apply(IReadOnlyList<object?> arguments)
    {
        if (arguments[0] is not (string or bool))
        {
            return TransformResult.Of(arguments[0]);
        }

        if (TransformValues.Trimmed(arguments[0]) is not { } text)
        {
            return TransformResult.Of(null);
        }

        var culture = (string)arguments[1]!;
        return Plain(text, Cultures[culture]) is { } plain
            && decimal.TryParse(plain, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
                ? TransformResult.Of(number)
                : TransformResult.Failed(TransformErrorCodes.NumberInvalid, $"The value is not a number as {culture} writes it.");
    }

    /// <summary>The number with a point and without groups, or null when <paramref name="text"/> is not written that way.</summary>
    private static string? Plain(string text, (char Point, string Groups, string Minus) culture)
    {
        var negative = culture.Minus.Contains(text[0]);
        var halves = text[(negative || text[0] == '+' ? 1 : 0)..].Split(culture.Point);
        if (halves is ["", _])
        {
            halves[0] = "0";
        }

        var whole = halves[0];
        var separator = whole.FirstOrDefault(culture.Groups.Contains);
        var groups = separator == default ? [whole] : whole.Split(separator);
        if (halves.Length > 2
            || !groups.Concat(halves.Skip(1)).All(part => part.Length > 0 && part.All(char.IsAsciiDigit))
            || (groups.Length > 1 && (groups[0].Length > 3 || groups.Skip(1).Any(group => group.Length != 3))))
        {
            return null;
        }

        var plain = new StringBuilder(negative ? "-" : string.Empty).AppendJoin(string.Empty, groups);
        return halves.Length == 2 ? plain.Append('.').Append(halves[1]).ToString() : plain.ToString();
    }
}
