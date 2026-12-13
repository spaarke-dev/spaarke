using System.Text;

namespace Spaarke.Rules.SignalMap;

/// <summary>
/// Normalises a title phrase for whole-phrase comparison (design 9.0: "the exact or normalised phrase"; never fuzzy). The loader keeps
/// phrase text as authored (task 102); the folding is here, so an entry and a signal fold the same way.
/// </summary>
/// <remarks>
/// Folds, in this order per character: Unicode white space (including the non-breaking space) becomes one space and a run of
/// them collapses to one; zero-width characters and the soft hyphen are dropped; typographic apostrophes, quotes and dashes become
/// their ASCII forms; letters are lower-cased with the invariant culture, character by character. No other change: no accent
/// stripping, no punctuation removal, no stemming, no edit distance. The result does not depend on the thread culture or the host.
/// </remarks>
internal static class SignalPhrase
{
    internal static string Fold(string text)
    {
        var builder = new StringBuilder(text.Length);
        var pendingSpace = false;
        foreach (var raw in text)
        {
            if (char.IsWhiteSpace(raw))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            var c = Map(raw);
            if (c == '\0')
            {
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(char.ToLowerInvariant(c));
        }

        return builder.ToString();
    }

    /// <summary>The folded character, or <c>'\0'</c> for a character that is dropped.</summary>
    private static char Map(char c) => c switch
    {
        '​' or '‌' or '‍' or '⁠' or '﻿' or '­' => '\0',
        '‘' or '’' or '‚' or '‛' or '′' or 'ʼ' => '\'',
        '“' or '”' or '„' or '‟' or '″' => '"',
        '‐' or '‑' or '‒' or '–' or '—' or '−' => '-',
        _ => c,
    };
}
