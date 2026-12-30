using System.Text.RegularExpressions;

namespace Spaarke.Rules.Migration.Normalise;

/// <summary>How a legacy <c>ConditionFormat</c> boolean over condition numbers was read.</summary>
public enum ConditionFormatNote
{
    /// <summary>No format: every condition is ANDed (the legacy default).</summary>
    Implicit,

    /// <summary>Parsed, and every condition number from 1 to N is used.</summary>
    Ok,

    /// <summary>Parsed, but the numbers used differ from 1..N (rules 1206, 3417, 4043 in the review).</summary>
    CountMismatch,

    /// <summary>An OR group contains an AND (not flattenable to AND of OR groups).</summary>
    Nested,

    /// <summary>The text could not be parsed.</summary>
    Unparsable,
}

/// <summary>
/// A <c>ConditionFormat</c> as an AND of OR groups of 1-based condition numbers, e.g.
/// <c>1 AND (2 OR 3)</c> gives <c>[[1],[2,3]]</c>. <see cref="Groups"/> is null when the format
/// is nested or unparsable.
/// </summary>
public sealed record ParsedConditionFormat(IReadOnlyList<IReadOnlyList<int>>? Groups, ConditionFormatNote Note)
{
    private abstract record Node;

    private sealed record Leaf(int Number) : Node;

    private sealed record Binary(string Op, Node Left, Node Right) : Node;

    private sealed class Cursor(List<string> tokens)
    {
        public int Position;

        public string Next() => tokens[Position++];

        public string? Peek() => Position < tokens.Count ? tokens[Position] : null;
    }

    /// <summary>Parses the format for a rule with <paramref name="conditionCount"/> conditions.</summary>
    public static ParsedConditionFormat Parse(string? format, int conditionCount)
    {
        if (string.IsNullOrWhiteSpace(format))
        {
            var implicitGroups = Enumerable.Range(1, conditionCount).Select(n => (IReadOnlyList<int>)[n]).ToArray();
            return new ParsedConditionFormat(implicitGroups, ConditionFormatNote.Implicit);
        }

        var text = format.ToUpperInvariant().Trim();
        while (text.Count(c => c == ')') > text.Count(c => c == '('))
        {
            var last = text.LastIndexOf(')');
            text = text.Remove(last, 1);
        }

        var tokens = Regex.Matches(text, @"\d+|AND|OR|\(|\)").Select(m => m.Value).ToList();
        Node tree;
        try
        {
            var cursor = new Cursor(tokens);
            tree = Expression(cursor);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or FormatException or OverflowException)
        {
            return new ParsedConditionFormat(null, ConditionFormatNote.Unparsable);
        }

        var groups = new List<IReadOnlyList<int>>();
        foreach (var conjunct in Flatten(tree, "AND"))
        {
            var disjuncts = Flatten(conjunct, "OR");
            if (disjuncts.Any(d => d is Binary))
            {
                return new ParsedConditionFormat(null, ConditionFormatNote.Nested);
            }

            groups.Add(disjuncts.Select(d => ((Leaf)d).Number).ToArray());
        }

        var used = groups.SelectMany(g => g).ToHashSet();
        var expected = Enumerable.Range(1, conditionCount).ToHashSet();
        return new ParsedConditionFormat(
            groups,
            used.SetEquals(expected) ? ConditionFormatNote.Ok : ConditionFormatNote.CountMismatch);
    }

    private static Node Expression(Cursor cursor)
    {
        var node = Term(cursor);
        while (cursor.Peek() == "OR")
        {
            cursor.Next();
            node = new Binary("OR", node, Term(cursor));
        }

        return node;
    }

    private static Node Term(Cursor cursor)
    {
        var node = Factor(cursor);
        while (cursor.Peek() == "AND")
        {
            cursor.Next();
            node = new Binary("AND", node, Factor(cursor));
        }

        return node;
    }

    private static Node Factor(Cursor cursor)
    {
        var token = cursor.Next();
        if (token == "(")
        {
            var inner = Expression(cursor);
            cursor.Position++; // skip the closing parenthesis without checking it, as the legacy format allows slack
            return inner;
        }

        return new Leaf(int.Parse(token, System.Globalization.CultureInfo.InvariantCulture));
    }

    private static List<Node> Flatten(Node node, string op) =>
        node is Binary binary && binary.Op == op
            ? [.. Flatten(binary.Left, op), .. Flatten(binary.Right, op)]
            : [node];
}
