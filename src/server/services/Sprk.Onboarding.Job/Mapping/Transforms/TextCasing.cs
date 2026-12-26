using System.Globalization;
using System.Text;

namespace Sprk.Onboarding.Job.Mapping.Transforms;

/// <summary>
/// Upper and lower case as the runtime's own Unicode tables give them, whatever version of ICU the machine has: a value a mapping function
/// changes must not differ between two machines. The runtime changes case by ICU, whose older versions differ in the letters below.
/// </summary>
internal static class TextCasing
{
    // Case pairs added in Unicode 16, which an older ICU does not know: the first small and the first capital letter, and how many follow.
    private static readonly (int Lower, int Upper, int Count)[] Newer =
    [
        (0x019B, 0xA7DC, 1), (0x0264, 0xA7CB, 1), (0x1C8A, 0x1C89, 1), (0xA7CD, 0xA7CC, 1), (0xA7DB, 0xA7DA, 1), (0x10D70, 0x10D50, 22),
    ];

    // ICU makes S of the long s; the runtime's tables leave it.
    private const int LongS = 0x017F;

    public static string Upper(string text) => Change(text, upper: true);

    public static string Lower(string text) => Change(text, upper: false);

    private static string Change(string text, bool upper)
    {
        if (Ascii.IsValid(text))
        {
            return upper ? text.ToUpperInvariant() : text.ToLowerInvariant();
        }

        var changed = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            // Half a surrogate pair is no letter and stays as it is.
            if (!Rune.TryGetRuneAt(text, i, out var rune))
            {
                changed.Append(text[i]);
                continue;
            }

            changed.Append(Change(rune, upper).ToString());
            i += rune.Utf16SequenceLength - 1;
        }

        return changed.ToString();
    }

    private static Rune Change(Rune rune, bool upper)
    {
        var code = rune.Value;
        foreach (var (lower, capital, count) in Newer)
        {
            var offset = code - (upper ? lower : capital);
            if (offset >= 0 && offset < count)
            {
                return new Rune((upper ? capital : lower) + offset);
            }
        }

        // A character the runtime does not know has no case here, even where a newer ICU gives it one.
        if ((upper && code == LongS) || CharUnicodeInfo.GetUnicodeCategory(code) == UnicodeCategory.OtherNotAssigned)
        {
            return rune;
        }

        return upper ? Rune.ToUpperInvariant(rune) : Rune.ToLowerInvariant(rune);
    }
}
