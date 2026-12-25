using System.Text;

namespace Spaarke.Rules.Explanation;

/// <summary>
/// Collects the lines of an explanation. Lines end in <c>\n</c> on every host (never the platform newline), indentation is spaces,
/// and the text has no trailing line break, so the same input gives the same bytes everywhere.
/// </summary>
internal sealed class ExplanationLines
{
    private readonly List<string> lines = [];

    internal int Count => lines.Count;

    internal void Add(string text, int indent = 0) => lines.Add(new string(' ', indent * 2) + text);

    /// <summary>Adds every line of <paramref name="block"/> (itself made by another builder) indented by <paramref name="indent"/>.</summary>
    internal void AddAll(IEnumerable<string> block, int indent = 0)
    {
        foreach (var line in block)
        {
            lines.Add(line.Length == 0 ? line : new string(' ', indent * 2) + line);
        }
    }

    /// <summary>Adds a numbered list: <c>1. first</c>, <c>2. second</c>. Numbers are plain decimal text.</summary>
    internal void AddNumbered(IReadOnlyList<string> items, int indent = 0)
    {
        for (var i = 0; i < items.Count; i++)
        {
            Add(ExplanationFormat.Number(i + 1) + ". " + items[i], indent);
        }
    }

    internal IReadOnlyList<string> ToList() => lines;

    internal string Join()
    {
        var text = new StringBuilder();
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0)
            {
                text.Append('\n');
            }

            text.Append(lines[i]);
        }

        return text.ToString();
    }
}
