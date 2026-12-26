using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Sprk.Onboarding.Job.Mapping;

/// <summary>
/// One node of a YAML file with the line it stands on, so an error found later still names the line. A node that is not there is
/// <see cref="IsMissing"/>, has the line of the node it was asked of and holds nothing, so a reader goes on past a gap and reports the rest.
/// </summary>
internal sealed class MarkedNode(int line)
{
    /// <summary>The 1-based line: of the key for a member of a mapping, otherwise of the node itself.</summary>
    public int Line { get; private init; } = line;

    /// <summary>Whether the file has no such node.</summary>
    public bool IsMissing { get; private init; }

    /// <summary>A scalar as the file writes it, or null for a mapping, a list and a missing node.</summary>
    public string? Text { get; init; }

    /// <summary>A scalar's value: null, a text, a <see cref="bool"/>, a <see cref="long"/> or a <see cref="decimal"/>.</summary>
    public object? Value { get; init; }

    /// <summary>The members of a mapping in file order, each key once; null when the node is no mapping.</summary>
    public IReadOnlyList<KeyValuePair<string, MarkedNode>>? Members { get; init; }

    /// <summary>The items of a list; null when the node is no list.</summary>
    public IReadOnlyList<MarkedNode>? Items { get; init; }

    /// <summary>The members, or none.</summary>
    public IReadOnlyList<KeyValuePair<string, MarkedNode>> MembersOrNone => Members ?? [];

    /// <summary>The items, or none.</summary>
    public IReadOnlyList<MarkedNode> ItemsOrNone => Items ?? [];

    /// <summary>The member <paramref name="name"/>, or a missing node on this node's line.</summary>
    public MarkedNode Get(string name) =>
        MembersOrNone.FirstOrDefault(member => member.Key == name).Value ?? new MarkedNode(Line) { IsMissing = true };

    /// <summary>The node <paramref name="pointer"/> (a JSON pointer into <see cref="ToJson"/>) names.</summary>
    public MarkedNode At(string pointer)
    {
        var node = this;
        foreach (var segment in pointer.Split('/').Skip(1).Select(s => s.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal)))
        {
            node = node.Items is { } items ? items[int.Parse(segment, CultureInfo.InvariantCulture)] : node.Get(segment);
        }

        return node;
    }

    /// <summary>The same node on <paramref name="line"/>.</summary>
    public MarkedNode On(int line) => new(line) { Text = Text, Value = Value, Members = Members, Items = Items };

    /// <summary>The node as JSON, for the schema.</summary>
    public JsonNode? ToJson() =>
        Members is { } members ? new JsonObject(members.Select(member => KeyValuePair.Create(member.Key, member.Value.ToJson())))
        : Items is { } items ? new JsonArray([.. items.Select(item => item.ToJson())])
        : Value switch
        {
            null => null,
            bool flag => JsonValue.Create(flag),
            long number => JsonValue.Create(number),
            decimal number => JsonValue.Create(number),
            _ => JsonValue.Create((string)Value),
        };
}

/// <summary>
/// Reads one YAML document a customer may have written. It builds no object of any type: tags are refused, and so are anchors and
/// aliases, so a small file cannot grow in memory. Every key stands once, and the nesting is bounded.
/// </summary>
/// <remarks>
/// A plain scalar is null (<c>null</c>, <c>~</c> or nothing), <c>true</c>, <c>false</c>, or a number written as JSON writes one; anything
/// else is text. So <c>007</c>, <c>no</c> and <c>2026-01-02</c> are text, and a code keeps its leading zeros.
/// </remarks>
internal static partial class MarkedYaml
{
    private const int MaxDepth = 32;

    /// <summary>
    /// The document in <paramref name="text"/>, with everything wrong with it added to <paramref name="errors"/>; null when the text cannot
    /// be read to its end.
    /// </summary>
    public static MarkedNode? Read(string text, List<MappingLoadError> errors)
    {
        // A byte order mark belongs to the encoding, not to the text.
        text = text.StartsWith('\uFEFF') ? text[1..] : text;

        // The parser takes a NUL for the end of the text, so what follows one would be lost without a word. Half a surrogate pair is no
        // character: writing it as UTF-8 puts one replacement in the place of every such half, so two texts would have one hash.
        var broken = BrokenAt(text);
        if (broken >= 0)
        {
            errors.Add(new(1 + text.AsSpan(0, broken).Count('\n'), $"The file holds {(text[broken] == '\0' ? "a NUL character" : "one half of a surrogate pair")}, so it is not a UTF-8 text file."));
            return null;
        }

        var parser = new Parser(new StringReader(text));
        try
        {
            parser.Consume<StreamStart>();
            var hasDocument = parser.TryConsume<DocumentStart>(out _);
            if (!hasDocument || parser.Accept<Scalar>(out var only) && only is { Style: ScalarStyle.Plain, Value: "" })
            {
                errors.Add(new(1, "The file is empty."));
                return null;
            }

            var root = Node(parser, errors, 0);
            parser.Consume<DocumentEnd>();
            if (parser.Accept<DocumentStart>(out var second))
            {
                errors.Add(new(LineOf(second.Start), "The file holds a second YAML document; one is read."));
            }

            return root;
        }
        catch (YamlException ex)
        {
            // The parser's messages are fixed texts; they quote nothing of the file.
            // An end that comes too soon is reported past the last line, which is then the one to look at.
            errors.Add(new(Math.Min(LineOf(ex.Start), 1 + text.TrimEnd().AsSpan().Count('\n')), $"The YAML cannot be read. {ex.Message}"));
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Some malformed texts leave the parser as an exception of another kind, without a position: an escape that names no
            // character (\UFFFFFFFF), a comment sign inside [ ], an end in the middle of a mapping.
            errors.Add(new(parser.Current is { } last ? LineOf(last.End) : 1, "The YAML cannot be read. The mistake is on this line or shortly after it."));
            return null;
        }
    }

    /// <summary>The index of the first NUL or lone surrogate, or -1.</summary>
    private static int BrokenAt(ReadOnlySpan<char> text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (i + 1 < text.Length && char.IsSurrogatePair(text[i], text[i + 1]))
            {
                i++;
            }
            else if (text[i] == '\0' || char.IsSurrogate(text[i]))
            {
                return i;
            }
        }

        return -1;
    }

    private static MarkedNode Node(Parser parser, List<MappingLoadError> errors, int depth)
    {
        var start = parser.Consume<ParsingEvent>();
        var line = LineOf(start.Start);
        if (depth > MaxDepth)
        {
            throw new YamlException(start.Start, start.End, $"It is nested deeper than {MaxDepth} levels.");
        }

        if (start is NodeEvent { Tag.IsEmpty: false })
        {
            errors.Add(new(line, "A type tag (!) is not allowed. Write the plain value, in quotes where it is text."));
        }

        if (start is AnchorAlias or NodeEvent { Anchor.IsEmpty: false })
        {
            errors.Add(new(line, "An anchor (&) or alias (*) is not allowed. Write the value out."));
        }

        switch (start)
        {
            case Scalar scalar:
                return new MarkedNode(line) { Text = scalar.Value, Value = scalar.Style == ScalarStyle.Plain ? PlainValue(scalar.Value) : scalar.Value };

            case SequenceStart:
                var items = new List<MarkedNode>();
                while (!parser.TryConsume<SequenceEnd>(out _))
                {
                    items.Add(Node(parser, errors, depth + 1));
                }

                return new MarkedNode(line) { Items = items };

            case MappingStart:
                var members = new List<KeyValuePair<string, MarkedNode>>();
                var lines = new Dictionary<string, int>(StringComparer.Ordinal);
                while (!parser.TryConsume<MappingEnd>(out _))
                {
                    var key = Node(parser, errors, depth + 1);
                    var value = Node(parser, errors, depth + 1);
                    if (key.Text is not { } name)
                    {
                        errors.Add(new(key.Line, "A key must be a single value."));
                    }
                    else if (lines.TryAdd(name, key.Line))
                    {
                        members.Add(new(name, value.On(key.Line)));
                    }
                    else
                    {
                        errors.Add(new(key.Line, $"This key already stands on line {lines[name]}."));
                    }
                }

                return new MarkedNode(line) { Members = members };

            default: // an alias, reported above
                return new MarkedNode(line);
        }
    }

    private static object? PlainValue(string text)
    {
        switch (text)
        {
            case "" or "~" or "null":
                return null;
            case "true":
                return true;
            case "false":
                return false;
        }

        if (!JsonNumber().IsMatch(text) || !decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
        {
            return text;
        }

        // One value has one form: 1.0 is the whole number 1.
        return number == decimal.Truncate(number) && number is >= long.MinValue and <= long.MaxValue ? (object)(long)number : number;
    }

    private static int LineOf(Mark mark) => (int)Math.Max(1, mark.Line);

    [GeneratedRegex(@"^-?(0|[1-9][0-9]*)(\.[0-9]+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex JsonNumber();
}
