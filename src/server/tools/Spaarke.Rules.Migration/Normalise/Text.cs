using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Spaarke.Rules.Migration.Normalise;

/// <summary>Text helpers shared by the normaliser, the classifier and the vocabulary extractor.</summary>
public static partial class Text
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"^-?\d+$")]
    private static partial Regex IntegerToken();

    [GeneratedRegex(@"[^A-Z0-9]+")]
    private static partial Regex NonAlphanumeric();

    /// <summary>Collapses runs of whitespace (including the CRLF the legacy labels end with) to one space and trims.</summary>
    public static string Clean(string? value) =>
        Whitespace().Replace((value ?? string.Empty).Replace("\r\n", " "), " ").Trim();

    /// <summary>The comparison key for a label: cleaned and lower-cased. Case and spacing never identify anything.</summary>
    public static string Key(string? value) => Clean(value).ToLowerInvariant();

    /// <summary>The ids in a legacy comma list such as <c>"1,3"</c>; tokens that are not integers are skipped.</summary>
    public static IReadOnlyList<long> Ids(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [];
        }

        var ids = new List<long>();
        foreach (var token in Regex.Split(value.Trim(), @"[,\s]+"))
        {
            var trimmed = token.Trim();
            if (IntegerToken().IsMatch(trimmed)
                && long.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var id))
            {
                ids.Add(id);
            }
        }

        return ids;
    }

    /// <summary>
    /// An upper-case code fragment: ASCII letters and digits joined by <paramref name="separator"/>.
    /// Diacritics are dropped. Returns <c>UNNAMED</c> when nothing is left.
    /// </summary>
    public static string Slug(string? value, char separator = '_')
    {
        var decomposed = Clean(value).Normalize(NormalizationForm.FormD);
        var ascii = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                ascii.Append(ch);
            }
        }

        var upper = ascii.ToString().ToUpperInvariant();
        var slug = NonAlphanumeric().Replace(upper, separator.ToString()).Trim(separator);
        return slug.Length == 0 ? "UNNAMED" : slug;
    }
}
