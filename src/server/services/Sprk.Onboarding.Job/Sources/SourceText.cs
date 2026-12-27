using System.Globalization;
using System.Text.RegularExpressions;
using Sprk.Onboarding.Job.Mapping.Transforms;

namespace Sprk.Onboarding.Job.Sources;

/// <summary>
/// The one text form of a value, whatever the source's format, because source keys are made from it: a number in plain decimal digits
/// without exponent or trailing zeros, a two-option value as <c>true</c> or <c>false</c>, a date as <c>yyyy-MM-dd</c> or
/// <c>yyyy-MM-ddTHH:mm:ss</c> (with <c>+hh:mm</c> where the source holds an offset), an identifier in small letters with dashes. A value
/// that is text in the source (a CSV field, a JSON string) is never reformatted.
/// </summary>
internal static partial class SourceText
{
    // Beyond this a number is out of decimal's range whatever its digits, and is not written out.
    private const long MaxPoint = 40;

    /// <summary>What a decoder writes for bytes that are no text in its encoding.</summary>
    private const char NotDecoded = '\uFFFD';

    /// <summary>
    /// Whether every character of a source's text is one. Half of a surrogate pair is none, and U+FFFD stands where one was lost: taken as a
    /// value, either would change a source key unseen.
    /// </summary>
    public static bool IsText(string text) => !text.Contains(NotDecoded) && !HasLoneSurrogate(text);

    /// <summary>Whether the text holds half of a surrogate pair, which UTF-8 cannot write: a writer puts U+FFFD in its place.</summary>
    public static bool HasLoneSurrogate(string text)
    {
        var rest = text.AsSpan();
        while (rest.IndexOfAnyInRange('\uD800', '\uDFFF') is var at and >= 0)
        {
            if (at + 1 == rest.Length || !char.IsSurrogatePair(rest[at], rest[at + 1]))
            {
                return true;
            }

            rest = rest[(at + 2)..];
        }

        return false;
    }

    public static string Boolean(bool value) => value ? "true" : "false";

    /// <summary>
    /// A number as the source writes it (<c>1.50</c>, <c>1E+3</c>) in plain digits, or null when it is no number or has more digits than
    /// <see cref="decimal"/> holds. A value is never rounded.
    /// </summary>
    public static string? Number(string written)
    {
        if (Parts(written) is not var (negative, digits, point))
        {
            return null;
        }

        if (digits.Length == 0)
        {
            return "0";
        }

        if (point is > MaxPoint or < -MaxPoint)
        {
            return null;
        }

        var places = (int)point;
        var plain = (negative ? "-" : "") + (places <= 0 ? "0." + new string('0', -places) + digits
            : places >= digits.Length ? digits + new string('0', places - digits.Length)
            : digits[..places] + "." + digits[places..]);

        // decimal rounds what it cannot hold without a word, so the value is taken only when it comes back unchanged.
        return decimal.TryParse(plain, NumberStyles.Number, CultureInfo.InvariantCulture, out var number) && TransformValues.Text(number) == plain
            ? plain
            : null;
    }

    /// <summary>
    /// A number cell of a spreadsheet, which is a double. A fraction written with 16 or 17 digits is the long form of one
    /// (<c>1234.5599999999999</c>) and reads as its shortest form (<c>1234.56</c>); every other number as <see cref="Number"/> reads it.
    /// </summary>
    public static string? ExcelNumber(string written)
    {
        if (Parts(written) is var (_, digits, point) && digits.Length is 16 or 17 && digits.Length > point
            && double.TryParse(written, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            written = value.ToString("R", CultureInfo.InvariantCulture);
        }

        return Number(written);
    }

    /// <summary>The day alone when the source shows no time and there is none; otherwise the day and the time, with a fraction only when there is one.</summary>
    public static string Date(DateTime value, bool showsTime) =>
        value.ToString(!showsTime && value.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-ddTHH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);

    /// <summary>A moment whose source holds its offset.</summary>
    public static string DateWithOffset(DateTimeOffset value) => value.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture);

    public static string Identifier(Guid value) => value.ToString("D");

    /// <summary>A time of day that belongs to no date.</summary>
    public static string Time(TimeSpan value) =>
        DateTime.MinValue.Add(value).ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);

    /// <summary>The sign, the digits without leading and trailing zeros, and the place of the decimal point among them.</summary>
    private static (bool Negative, string Digits, long Point)? Parts(string written)
    {
        var match = NumberPattern().Match(written);
        if (!match.Success || match.Groups["whole"].Length + match.Groups["fraction"].Length == 0)
        {
            return null;
        }

        var exponent = 0;
        if (match.Groups["exponent"].Success
            && !int.TryParse(match.Groups["exponent"].ValueSpan, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent))
        {
            return null;
        }

        var all = match.Groups["whole"].Value + match.Groups["fraction"].Value;
        var digits = all.TrimStart('0');
        var point = (long)match.Groups["whole"].Length + exponent - (all.Length - digits.Length);
        return (match.Groups["sign"].Value == "-", digits.TrimEnd('0'), point);
    }

    [GeneratedRegex(@"^(?<sign>[+-])?(?<whole>[0-9]*)(\.(?<fraction>[0-9]*))?([eE](?<exponent>[+-]?[0-9]+))?\z", RegexOptions.CultureInvariant)]
    private static partial Regex NumberPattern();
}
