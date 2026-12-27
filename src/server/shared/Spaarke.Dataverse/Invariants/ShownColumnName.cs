using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// A column name as a refusal, a log line or a report shows it. A key of a source row can hold any character, so one outside
/// printable ASCII (a line break, a non-breaking space, a fullwidth <c>@</c>) is shown as <c>\uXXXX</c>: the reader sees what was
/// wrong with the key, and the key cannot forge a line. Spaces are kept.
/// </summary>
/// <remarks>A well-formed column name is shown as it is, so a caller may still compare the shown name with a column. The result is
/// never longer than <see cref="MaxLength"/> and showing it again changes nothing, so a name may pass through several results.</remarks>
public static class ShownColumnName
{
    /// <summary>The most characters shown; a longer form is cut and ends with <c>...</c>.</summary>
    public const int MaxLength = 128;

    private const string Cut = "...";

    /// <summary><paramref name="column"/> as it is shown; null stays null.</summary>
    [return: NotNullIfNotNull(nameof(column))]
    public static string? Of(string? column)
    {
        if (column is null || (column.Length <= MaxLength && column.All(IsPrintable)))
        {
            return column;
        }

        var shown = new StringBuilder(MaxLength);
        var beforeTheCut = 0;
        foreach (var c in column)
        {
            shown.Append(IsPrintable(c) ? c.ToString() : $"\\u{(int)c:X4}");
            if (shown.Length > MaxLength)
            {
                return shown.Remove(beforeTheCut, shown.Length - beforeTheCut).Append(Cut).ToString();
            }

            if (shown.Length <= MaxLength - Cut.Length)
            {
                beforeTheCut = shown.Length;
            }
        }

        return shown.ToString();
    }

    /// <summary><paramref name="reason"/> with <paramref name="column"/> quoted as it is shown.</summary>
    [return: NotNullIfNotNull(nameof(reason))]
    public static string? In(string? reason, string? column) =>
        reason is null || Of(column) is not { } shown || shown == column
            ? reason
            : reason.Replace(column!, shown, StringComparison.Ordinal);

    private static bool IsPrintable(char c) => c is >= ' ' and <= '~';
}
