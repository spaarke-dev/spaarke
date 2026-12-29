using System.Text;
using System.Text.RegularExpressions;

namespace Sprk.Bff.Api.Services.Intake.Harnesses.Docketing;

/// <summary>spaarke-rules-engine-r1 task 511: how a text prints letters, digits and office names. Pure.</summary>
internal static class DocketingText
{
    /// <summary>The office a text names by a word instead of its code.</summary>
    private static readonly (Regex Word, string Office)[] OfficeWords =
    [
        .. new[]
        {
            ("European|EPO|EPC", "EP"), ("PCT|WIPO|International (?:Publication|Application)", "WO"), ("Japan|Japanese|JPO", "JP"),
            ("British|United Kingdom|UK|UKIPO", "GB"), ("German|Germany|DPMA", "DE"), ("Chinese|China|CNIPA", "CN"), ("Korean?|KIPO", "KR"),
            ("Canadian|Canada", "CA"), ("Australian?", "AU"), ("French|France", "FR"), ("Indian?", "IN"), ("United States|USPTO|U\\.S\\.", "US"),
            ("Brazil(?:ian)?", "BR"), ("Mexican|Mexico", "MX"), ("Russian?", "RU"), ("Swiss|Switzerland", "CH"), ("Austrian?", "AT"),
            ("Spanish|Spain", "ES"), ("Italian|Italy", "IT"), ("Dutch|Netherlands", "NL"), ("Taiwan(?:ese)?", "TW"), ("Singapore", "SG"),
            ("Israeli?", "IL"), ("South African?", "ZA"), ("New Zealand", "NZ"), ("Swedish|Sweden", "SE"), ("Hong Kong", "HK"), ("Eurasian", "EA"),
        }.Select(w => (new Regex(@"(?<![A-Za-z])(?:" + w.Item1 + ")(?![A-Za-z])", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)), w.Item2)),
    ];

    /// <summary>
    /// The text with every printing of a digit, letter or space that has a plain one replaced by it (full-width digits, narrow spaces). Each
    /// character stays at its place.
    /// </summary>
    internal static string Fold(string text)
    {
        var folded = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            // U+FFFE and U+FFFF are no characters and cannot be normalised. A raised or circled digit is a mark beside a number, not a part of it.
            var plain = char.IsAscii(c) || char.IsSurrogate(c) || c >= '\uFFFE' ? null : c.ToString().Normalize(NormalizationForm.FormKC);
            folded.Append(plain is { Length: 1 } && (char.IsDigit(c) || !char.IsDigit(plain[0])) ? plain[0] : c);
        }

        return folded.ToString();
    }

    /// <summary>The office a word of <paramref name="words"/> names; null when none does.</summary>
    internal static string? OfficeOfWord(string words) =>
        OfficeWords.FirstOrDefault(w => w.Word.IsMatch(words)).Office;
}
