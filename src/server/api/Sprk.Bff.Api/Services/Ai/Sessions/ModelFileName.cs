using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace Sprk.Bff.Api.Services.Ai.Sessions;

/// <summary>
/// A file or record name as the model reads it: every text for the model that names a file or a record takes the name from
/// here, so a name stays one short name in it. Files are found by their id, which is not changed. People see this form too where
/// person and model share one text or result (notes, citations, search rows).
/// </summary>
internal static class ModelFileName
{
    internal const int MaxLength = 120;
    private const int MaxExtensionLength = 12;
    private const string Unnamed = "file";

    /// <summary>One line, without control characters and double quotes, at most <see cref="MaxLength"/> long with its extension kept.</summary>
    public static string Of(string? fileName)
    {
        var name = new StringBuilder(Math.Min(fileName?.Length ?? 0, 2 * MaxLength));
        foreach (var c in (fileName ?? string.Empty).EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(c) || Rune.IsControl(c))
            {
                if (name.Length > 0 && name[^1] != ' ')
                {
                    name.Append(' ');
                }
            }
            else if (!IsDoubleQuote(c) && Rune.GetUnicodeCategory(c) != UnicodeCategory.Format)
            {
                name.Append(c);
            }
        }

        var clean = name.ToString().TrimEnd();
        if (clean.Length == 0)
        {
            return Unnamed;
        }

        return clean.Length <= MaxLength ? clean : Shorten(clean);
    }

    /// <summary><see cref="Of"/> for a name that is there; a blank one stays as it is, so it still counts as no name.</summary>
    [return: NotNullIfNotNull(nameof(fileName))]
    public static string? IfNamed(string? fileName) => string.IsNullOrWhiteSpace(fileName) ? fileName : Of(fileName);

    /// <summary>Whether the model means this file by <paramref name="name"/>: the name as it is, or as the model was given it.</summary>
    public static bool Matches(string fileName, string name) =>
        string.Equals(fileName, name, StringComparison.OrdinalIgnoreCase)
        || string.Equals(Of(fileName), name, StringComparison.OrdinalIgnoreCase);

    private static string Shorten(string name)
    {
        var extension = Path.GetExtension(name);
        if (extension.Length > MaxExtensionLength || extension.Contains(' '))
        {
            extension = string.Empty;
        }

        var keep = MaxLength - extension.Length - 1;
        if (char.IsHighSurrogate(name[keep - 1]))
        {
            keep--;
        }

        return $"{name[..keep]}…{extension}";
    }

    private static bool IsDoubleQuote(Rune c) => c.Value is '"' or '\u201C' or '\u201D' or '\u201E' or '\u201F' or '\uFF02';
}
