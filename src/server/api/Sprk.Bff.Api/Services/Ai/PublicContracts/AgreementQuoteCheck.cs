using System.Text;
using System.Text.RegularExpressions;

namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

/// <summary>
/// The quote check a key-term cell must pass before the facade returns it (specialist-legal-agents-contracts-r2 task 022, FR-19): a C# port of
/// the accelerator engine's <c>library_grid.norm</c> and <c>library_grid.check_quote</c> (<c>src/accelerators/core/engines/library_grid.py</c>),
/// the same rule, not a looser one (intake-r1, 2026-12-10). One owner: this class. Its twin is the engine; both are held to the shared cases in
/// <c>tests/fixtures/check-quote-parity/cases.json</c> (AgreementQuoteCheckParityTests here, acclerator-r1's unittest there).
/// </summary>
/// <remarks>
/// <para>The rule. <see cref="Normalize"/> turns ´ into ' (before NFKC, which would decompose it), applies NFKC, lowercases, folds the single
/// quotes ‘ ’ ‚ ‛ ` to ', the double quotes “ ” „ ‟ to ",
/// U+2010–U+2015 and U+2212 to -, collapses each whitespace run to one space and trims. The caller normalises the TEXT once; <see cref="Check"/>
/// normalises only the quote. The quote is split on <c>...</c>, <c>…</c> and <c>[...]</c>; each part is normalised, and stripped of
/// <c> .,;:"'</c> at both ends; empty parts are dropped. Every remaining part must occur in the text, exactly, in any order. No fuzzy, nearest
/// or partial match.</para>
/// <para>Known limit, kept for parity: lowercasing is .NET's invariant simple mapping and Python's full mapping, which differ for a few
/// characters such as İ (U+0130) and a final Σ; agreement text in those scripts can verify on one side and not the other, so no case pins them.</para>
/// </remarks>
internal static partial class AgreementQuoteCheck
{
    /// <summary>The quote occurs in the text.</summary>
    public const string Verified = "verified";

    /// <summary>A part of the quote does not occur in the text.</summary>
    public const string NotFound = "NOT FOUND";

    /// <summary>There is no text, or nothing of the quote is left to check after the split and the strip.</summary>
    public const string Unchecked = "unchecked";

    private const string EdgeChars = " .,;:\"'";

    /// <summary><c>library_grid.norm</c>: the form both the text and each quote part are compared in.</summary>
    public static string Normalize(string? value)
    {
        // ´ (U+00B4) becomes ' BEFORE NFKC, which would otherwise decompose it into a space and a combining accent (agreed with acclerator-r1, their
        // owner's OK 2026-12-10; library_grid.norm makes the same change).
        var s = (value ?? string.Empty).Replace('´', '\'').Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        var sb = new StringBuilder(s.Length);
        var inSpace = false;
        foreach (var c in s)
        {
            if (IsPythonSpace(c))
            {
                inSpace = true;
                continue;
            }

            if (inSpace && sb.Length > 0)
            {
                sb.Append(' ');
            }

            inSpace = false;
            sb.Append(Fold(c));
        }

        return sb.ToString();
    }

    /// <summary>
    /// <c>library_grid.check_quote</c>. <paramref name="normalizedText"/> must already be <see cref="Normalize"/>d (null means no text).
    /// Returns <see cref="Verified"/>, <see cref="NotFound"/> or <see cref="Unchecked"/>.
    /// </summary>
    public static string Check(string? quote, string? normalizedText)
    {
        if (normalizedText is null)
        {
            return Unchecked;
        }

        var parts = new List<string>();
        foreach (var raw in EllipsisSplit().Split(quote ?? string.Empty))
        {
            var part = Normalize(raw).Trim(EdgeChars.ToCharArray());
            if (part.Length > 0)
            {
                parts.Add(part);
            }
        }

        if (parts.Count == 0)
        {
            return Unchecked;
        }

        return parts.TrueForAll(p => normalizedText.Contains(p, StringComparison.Ordinal)) ? Verified : NotFound;
    }

    // Python's str.isspace() (what `\s` and strip() use on str): .NET's char.IsWhiteSpace plus the four separators U+001C–U+001F.
    private static bool IsPythonSpace(char c) => char.IsWhiteSpace(c) || c is >= '\u001c' and <= '\u001f';

    private static char Fold(char c) => c switch
    {
        '‘' or '’' or '‚' or '‛' or '`' => '\'',
        '“' or '”' or '„' or '‟' => '"',
        >= '‐' and <= '―' or '−' => '-',
        _ => c,
    };

    [GeneratedRegex(@"\.\.\.|…|\[\.\.\.\]", RegexOptions.CultureInvariant)]
    private static partial Regex EllipsisSplit();
}
