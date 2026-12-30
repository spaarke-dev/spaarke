using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Sprk.Bff.Api.Services.Communication.Tracking;

/// <summary>
/// The text of a message as the external portal shows it: without its filing reference. The ONE function for every way message
/// text reaches a portal caller (the record's message list and the answer to a post). The stored message, the sent email, the
/// internal reads and the filing of replies do not use it.
/// </summary>
/// <remarks>
/// <para>A reference is recognised by its shape, never by the footer's wording (that is a setting,
/// <c>TrackingFooterOptions.MessageTemplate</c>): <c>base64url(payload) "." base64url(signature)</c> as
/// <see cref="TrackingTokenSigner"/> makes it, whose first part always starts with <see cref="ReferenceStart"/>. It is looked for
/// in the text without white space, quote marks and soft line ends, so wrapping or markup does not hide it. No signature check
/// and no key read.</para>
/// <para>The footer goes with its reference, quoted copies included. Where the standard sentence stands before the reference, exactly
/// that sentence goes. For any other wording the extent follows from the layout (<see cref="CutOtherWording"/>): in doubt a line
/// directly beside the reference goes too, because it may be part of the footer.</para>
/// <para>A text with no reference is returned unchanged, character for character. A text that cannot be processed is never
/// returned as it is: the reader gets <see cref="Unavailable"/>.</para>
/// </remarks>
internal static class PortalMessageText
{
    /// <summary>Shown instead of a text that could not be processed.</summary>
    internal const string Unavailable = "The text of this message can't be shown.";

    /// <summary>base64url of <c>{"RecordType":"</c>, the start of every <see cref="TrackingTokenPayload"/> (15 bytes, 20 characters).</summary>
    internal const string ReferenceStart = "eyJSZWNvcmRUeXBlIjoi";

    /// <summary>The most text beside a reference that still counts as its footer.</summary>
    internal const int MaxFooterText = 600;

    /// <summary>More references than this are not processed: the largest body holds fewer real ones, and each costs a look at its line.</summary>
    internal const int MaxReferences = 400;

    // The standard sentence and the label before its reference, as they look without white space.
    private const string StandardSentence = "ThismessageisfiledwithSpaarkeregarding";
    private const string StandardLabel = "Ref:";

    private const int SignatureLength = 43; // base64url of an HMAC-SHA256
    private const int MaxPayloadLength = 2_000;
    private const int LongFragment = 20; // no ordinary word is this long
    private const int MaxFooterLines = 12;
    private const int WrappedLineLength = 50; // a line this long may have been wrapped; a shorter one ended by itself
    private const int MaxEntityLength = 32;
    private const int MaxNameLength = 1_200; // the longest record name, with room to spare
    private const int LabelLength = 12; // no more than this beside the reference is only a label

    /// <summary>Elements that end a paragraph.</summary>
    private static readonly HashSet<string> ParagraphElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "address", "article", "aside", "blockquote", "body", "center", "dd", "dl", "dt", "fieldset", "figure", "footer", "form", "h1",
        "h2", "h3", "h4", "h5", "h6", "head", "header", "hr", "html", "li", "main", "nav", "ol", "p", "pre", "script", "section",
        "style", "table", "template", "textarea", "title", "ul",
    };

    private static readonly HashSet<string> VoidElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track",
    };

    /// <summary>The text without its references. <paramref name="html"/>: the message's body format is HTML.</summary>
    internal static string? WithoutReference(string? text, bool html)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        try
        {
            // A body whose format is missing or wrong is read as what it is; then its line ends count.
            var result = html || HasMarkup(text)
                ? FromHtml(text, lineEndsCount: !html || !text.Contains('<'))
                : FromPlainText(text);
            return HasReference(result) ? Unavailable : result;
        }
        catch (Exception)
        {
            return Unavailable;
        }
    }

    private static bool HasMarkup(string text) =>
        text.Contains("</", StringComparison.Ordinal) || text.Contains("<br", StringComparison.OrdinalIgnoreCase)
        || text.Contains("<wbr", StringComparison.OrdinalIgnoreCase);

    // ── plain text ───────────────────────────────────────────────────────────────────────────────

    private static string FromPlainText(string text)
    {
        // Lines keep their own line end, so an untouched line is written back as it was.
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n' || (text[i] == '\r' && (i + 1 == text.Length || text[i + 1] != '\n')))
                starts.Add(i + 1);
        }

        string Raw(int n) => text[starts[n]..(n + 1 < starts.Count ? starts[n + 1] : text.Length)];
        var lines = Enumerable.Range(0, starts.Count).Select(n => (string?)Raw(n).TrimEnd('\r', '\n')).ToList();
        var cuts = FindCuts(lines);
        if (cuts is null)
            return text;

        var result = new StringBuilder(text.Length);
        for (var n = 0; n < lines.Count; n++)
        {
            if (cuts[n] is not { } cut)
            {
                result.Append(Raw(n));
                continue;
            }

            var left = Kept(lines[n]!, cut);
            if (!IsBlank(left))
                result.Append(left.TrimEnd()).Append(Raw(n)[lines[n]!.Length..]);
        }

        return result.ToString().TrimEnd();
    }

    private static string Kept(string line, bool[] cut)
    {
        var kept = new StringBuilder(line.Length);
        for (var i = 0; i < line.Length; i++)
        {
            if (!cut[i])
                kept.Append(line[i]);
        }

        return kept.ToString();
    }

    // ── HTML ─────────────────────────────────────────────────────────────────────────────────────
    //
    // The source is read once, from front to back, and only the characters that go are taken out of it. It is not parsed into a
    // document: a parser's work can grow with the square of a hostile body, and writing a document back changes the rest of it.

    /// <summary>A piece of the source: a tag or comment (with its name), or text (no name).</summary>
    private sealed record Token(int Start, int End, string? Name = null, bool Closing = false)
    {
        internal bool WasCut { get; set; }

        internal bool HoldsText { get; set; }
    }

    /// <summary>A line of text and, per character, the part of the source it was written with.</summary>
    private sealed class SourceLine
    {
        internal StringBuilder Text { get; } = new();

        internal List<(int Start, int End, Token Token)> Places { get; } = [];
    }

    private static string FromHtml(string html, bool lineEndsCount)
    {
        var tokens = Tokens(html);
        // +1 where a part that goes starts, -1 where it ends: overlapping parts cost nothing.
        var marks = new int[html.Length + 1];
        var changed = false;
        var references = 0;

        void Remove(int start, int end)
        {
            marks[start]++;
            marks[end]--;
            changed = true;
        }

        // null marks the end of a paragraph.
        var lines = new List<SourceLine?>();
        var current = new SourceLine();

        void EndLine(bool atElement)
        {
            // White space between two elements is not a line. A no-break space is an empty line somebody made.
            if (!atElement || current.Text.ToString().AsSpan().IndexOfAnyExcept(" \t\r\n\f") >= 0)
                lines.Add(current);
            current = new SourceLine();
        }

        var preformatted = 0;
        var plainTextLine = false;
        foreach (var token in tokens)
        {
            if (token.Name is null)
            {
                var eachLine = lineEndsCount || preformatted > 0 || HasEmptyLineOrDivider(html.AsSpan(token.Start, token.End - token.Start));
                foreach (var (character, start, end) in Characters(html, token.Start, token.End))
                {
                    if (eachLine && character == '\n')
                    {
                        EndLine(atElement: false);
                        continue;
                    }

                    current.Text.Append(character);
                    current.Places.Add((start, end, token));
                }

                continue;
            }

            if (!token.Closing)
                RemoveFromTag(token);

            if (token.Name is "pre" or "textarea")
                preformatted = Math.Max(0, preformatted + (token.Closing ? -1 : 1));
            // Outlook writes a plain-text mail as HTML with one such paragraph per line.
            if (token is { Name: "p", Closing: false })
                plainTextLine = html.AsSpan(token.Start, token.End - token.Start).Contains("MsoPlainText", StringComparison.OrdinalIgnoreCase);

            if (token.Name == "br")
            {
                EndLine(atElement: false);
            }
            else if (token.Name is "div" or "tr" || (token.Name == "p" && plainTextLine))
            {
                EndLine(atElement: true);
            }
            else if (ParagraphElements.Contains(token.Name))
            {
                EndLine(atElement: true);
                if (lines.Count > 0 && lines[^1] is not null)
                    lines.Add(null);
            }
        }

        EndLine(atElement: true);

        var cuts = FindCuts(lines.Select(l => l?.Text.ToString()).ToList());
        if (cuts is null && !changed)
            return html;

        for (var n = 0; n < lines.Count; n++)
        {
            if (lines[n] is not { } line)
                continue;
            for (var i = 0; i < line.Places.Count; i++)
            {
                var (start, end, token) = line.Places[i];
                if (cuts?[n]?[i] == true)
                {
                    Remove(start, end);
                    token.WasCut = true;
                }
                else if (!char.IsWhiteSpace(line.Text[i]))
                {
                    token.HoldsText = true;
                }
            }
        }

        RemoveEmptied(tokens, Remove);

        var result = new StringBuilder(html.Length);
        var removed = 0;
        for (var i = 0; i < html.Length; i++)
        {
            removed += marks[i];
            if (removed == 0)
                result.Append(html[i]);
        }

        return result.ToString();

        // An attribute or comment: the reference goes, with the address it is part of.
        void RemoveFromTag(Token token)
        {
            var characters = Characters(html, token.Start, token.End).ToList();
            var text = string.Concat(characters.Select(c => c.Character));
            if (token.Name == "iframe" && text.Contains("srcdoc", StringComparison.OrdinalIgnoreCase) && HasReference(WithoutTags(text)))
            {
                Remove(token.Start, token.End);
                return;
            }

            var joined = new Joined([text]);
            if (token.Name![0] is '!' or '?')
            {
                // A comment goes whole: what is left of one could show, or hide what follows.
                if (joined.IndexOfReference(0) >= 0)
                    Remove(token.Start, token.End);
                return;
            }

            var end = 0;
            for (var at = joined.IndexOfReference(0); at >= 0; at = joined.IndexOfReference(end))
            {
                RefuseTooMany(++references);
                end = EndOfReference(joined, at);
                var from = joined.Place(at).At;
                var to = joined.Place(end - 1).At + 1;
                while (from > 1 && !IsAttributeEdge(text[from - 1]))
                    from--;
                while (to < text.Length && !IsAttributeEdge(text[to]))
                    to++;
                Remove(characters[from].Start, characters[to - 1].End);
            }
        }
    }

    private static bool IsAttributeEdge(char c) => char.IsWhiteSpace(c) || c is '"' or '\'' or '<' or '>';

    /// <summary>Splits HTML source into tags, comments and text. Always moves forward, so it takes one pass.</summary>
    private static List<Token> Tokens(string html)
    {
        var tokens = new List<Token>();
        var at = 0;
        while (at < html.Length)
        {
            var open = at;
            while (open < html.Length && !StartsTag(html, open))
                open++;
            if (open > at)
                tokens.Add(new Token(at, open));
            if (open == html.Length)
                break;

            if (string.CompareOrdinal(html, open, "<!--", 0, 4) == 0)
            {
                at = EndOfComment(html, open);
                tokens.Add(new Token(open, at, "!"));
                continue;
            }

            var closing = html[open + 1] == '/';
            var nameStart = open + (closing ? 2 : 1);
            var nameEnd = nameStart;
            while (nameEnd < html.Length && !char.IsWhiteSpace(html[nameEnd]) && html[nameEnd] is not ('>' or '/'))
                nameEnd++;
            var name = html[nameStart..nameEnd].ToLowerInvariant();
            at = EndOfTag(html, nameEnd);
            tokens.Add(new Token(open, at, name, closing));

            // What stands in these is text up to their own end tag.
            if (!closing && name is ("script" or "style" or "textarea" or "title" or "xmp"))
            {
                var end = html.IndexOf("</" + name, at, StringComparison.OrdinalIgnoreCase);
                if (end < 0)
                    end = html.Length;
                if (end > at)
                    tokens.Add(new Token(at, end));
                at = end;
            }
        }

        return tokens;
    }

    /// <summary>As a browser ends a comment: at <c>--></c> or <c>--!></c>; <c>&lt;!--></c> and <c>&lt;!---></c> are empty ones.</summary>
    private static int EndOfComment(string html, int open)
    {
        for (var close = html.IndexOf('>', open + 4); close >= 0; close = html.IndexOf('>', close + 1))
        {
            var content = html.AsSpan(open + 4, close - open - 4);
            if (content is "" or "-" || content.EndsWith("--") || content.EndsWith("--!"))
                return close + 1;
        }

        return html.Length;
    }

    private static bool StartsTag(string html, int at) =>
        html[at] == '<' && at + 1 < html.Length
        && (char.IsAsciiLetter(html[at + 1]) || html[at + 1] is '!' or '?'
            || (html[at + 1] == '/' && at + 2 < html.Length && char.IsAsciiLetter(html[at + 2])));

    private static int EndOfTag(string html, int at)
    {
        var quote = '\0';
        var afterEquals = false;
        for (; at < html.Length; at++)
        {
            var c = html[at];
            if (quote != '\0')
            {
                if (c == quote)
                    quote = '\0';
            }
            else if (c == '>')
            {
                return at + 1;
            }
            else if (afterEquals && c is ('"' or '\''))
            {
                quote = c;
                afterEquals = false;
            }
            else if (!char.IsWhiteSpace(c))
            {
                afterEquals = c == '=';
            }
        }

        return html.Length;
    }

    /// <summary>The characters of a part of the source as a reader sees them, each with the source it was written with.</summary>
    private static IEnumerable<(char Character, int Start, int End)> Characters(string html, int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            if (html[i] == '&')
            {
                var close = html.IndexOf(';', i, Math.Min(MaxEntityLength, end - i));
                if (close > i + 1)
                {
                    var written = html[i..(close + 1)];
                    var decoded = System.Net.WebUtility.HtmlDecode(written);
                    if (decoded != written)
                    {
                        foreach (var c in decoded)
                            yield return (c, i, close + 1);
                        i = close;
                        continue;
                    }
                }
            }

            yield return (html[i], i, i + 1);
        }
    }

    private static string WithoutTags(string html) =>
        string.Concat(Tokens(html[1..]).Where(t => t.Name is null).Select(t => html[(t.Start + 1)..(t.End + 1)])) + html;

    /// <summary>Text written with its own line ends inside HTML: an empty line in the middle of it, or a divider on a line.</summary>
    private static bool HasEmptyLineOrDivider(ReadOnlySpan<char> text)
    {
        text = text.Trim(" \t\r\n\f");
        if (!text.Contains('\n'))
            return false;
        foreach (var line in text.EnumerateLines())
        {
            if (line.IsWhiteSpace() || (line.Trim().Length >= 3 && line.Trim().IndexOfAnyExcept("-_—") < 0))
                return true;
        }

        return false;
    }

    /// <summary>Removes each element that holds nothing now that its footer is gone (the footer's own bordered paragraph).</summary>
    private static void RemoveEmptied(List<Token> tokens, Action<int, int> remove)
    {
        var open = new Stack<Token>();
        foreach (var token in tokens)
        {
            if (token.Name is null)
            {
                if (open.TryPeek(out var holder))
                    (holder.WasCut, holder.HoldsText) = (holder.WasCut || token.WasCut, holder.HoldsText || token.HoldsText);
                continue;
            }

            if (token.Name is "br" or "wbr" || token.Name[0] is '!' or '?')
                continue;
            if (!token.Closing)
            {
                if (!VoidElements.Contains(token.Name))
                    open.Push(token);
                else if (open.TryPeek(out var holder))
                    holder.HoldsText = true;
                continue;
            }

            // An end tag that does not fit the innermost element: nothing is removed around it.
            if (!open.TryPeek(out var element) || element.Name != token.Name)
            {
                if (element is not null)
                    element.HoldsText = true;
                continue;
            }

            open.Pop();
            var stays = !element.WasCut || element.HoldsText || element.Name is "body" or "html" or "head" or "td" or "th";
            if (!stays)
                remove(element.Start, token.End);
            if (open.TryPeek(out var parent))
                (parent.WasCut, parent.HoldsText) = (parent.WasCut || element.WasCut, parent.HoldsText || (stays && element.WasCut) || element.HoldsText);
        }
    }

    // ── finding references ───────────────────────────────────────────────────────────────────────

    /// <summary>All lines as one text without <see cref="IsPassedOver"/> characters, with the place each character came from.</summary>
    private sealed class Joined
    {
        private readonly List<(int Line, int At, bool AfterGap)> _places = [];

        internal Joined(IReadOnlyList<string?> lines)
        {
            var text = new StringBuilder();
            var gap = true;
            for (var n = 0; n < lines.Count; n++)
            {
                var line = lines[n] ?? string.Empty;
                gap = true;
                for (var i = 0; i < line.Length; i++)
                {
                    if (IsPassedOver(line[i]))
                    {
                        gap |= !IsInvisible(line[i]);
                        continue;
                    }

                    text.Append(line[i]);
                    _places.Add((n, i, gap));
                    gap = false;
                }
            }

            Text = text.ToString();
        }

        internal string Text { get; }

        internal int IndexOfReference(int from) => Text.IndexOf(ReferenceStart, from, StringComparison.Ordinal);

        internal (int Line, int At) Place(int i) => (_places[i].Line, _places[i].At);

        /// <summary>The end of the unbroken run of reference characters from <paramref name="from"/>.</summary>
        internal int EndOfRun(int from, bool dots)
        {
            var end = from;
            while (end < Text.Length && (end == from || !_places[end].AfterGap) && (IsReferenceCharacter(Text[end]) || (dots && Text[end] == '.')))
                end++;
            return end;
        }
    }

    private static bool HasReference(string value) =>
        new Joined([value]).IndexOfReference(0) >= 0;

    private static void RefuseTooMany(int references)
    {
        if (references > MaxReferences)
            throw new InvalidOperationException("The text holds more references than a message can.");
    }

    /// <summary>Where the reference that starts at <paramref name="start"/> ends.</summary>
    private static int EndOfReference(Joined joined, int start)
    {
        var text = joined.Text;
        var dot = start + ReferenceStart.Length;
        while (dot < text.Length && dot - start <= MaxPayloadLength && IsReferenceCharacter(text[dot]))
            dot++;

        int end;
        if (dot + 1 < text.Length && text[dot] == '.' && IsPayload(text.AsSpan(start, dot - start)))
        {
            end = joined.EndOfRun(dot + 1, dots: false);
            if (end - dot - 1 >= SignatureLength)
                return dot + 1 + SignatureLength;
            // A wrapped signature: its pieces add up to exactly its length.
            var whole = end;
            while (whole - dot - 1 < SignatureLength && whole < text.Length && joined.EndOfRun(whole, dots: false) is var next && next > whole)
                whole = next;
            if (whole - dot - 1 == SignatureLength)
                return whole;
        }
        else
        {
            // Cut short or damaged: what stands in one piece.
            end = joined.EndOfRun(start + ReferenceStart.Length - 1, dots: true);
        }

        while (end < text.Length && joined.EndOfRun(end, dots: true) is var more && more - end >= LongFragment)
            end = more;
        return end;
    }

    private static bool IsPayload(ReadOnlySpan<char> encoded)
    {
        try
        {
            using var payload = JsonDocument.Parse(Base64Url.DecodeFromChars(encoded));
            return payload.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return false;
        }
    }

    // ── what goes with a reference ───────────────────────────────────────────────────────────────

    /// <summary>Per line, which characters go (null: none). Null when there is no reference.</summary>
    private static bool[]?[]? FindCuts(IReadOnlyList<string?> lines)
    {
        var joined = new Joined(lines);
        bool[]?[]? cuts = null;
        var previousEnd = 0;
        var references = 0;
        for (var start = joined.IndexOfReference(0); start >= 0; start = joined.IndexOfReference(previousEnd))
        {
            RefuseTooMany(++references);
            cuts ??= new bool[]?[lines.Count];
            var end = EndOfReference(joined, start);
            var first = joined.Place(start);
            var last = joined.Place(end - 1);
            last.At++;

            if (!CutLink(lines, first, last, cuts) && !CutStandardSentence(lines, joined, previousEnd, start, last, cuts))
                CutOtherWording(lines, first, last, cuts);
            previousEnd = end;
        }

        return cuts;
    }

    /// <summary>A reference inside a web address: the address goes, the words around it stay.</summary>
    private static bool CutLink(IReadOnlyList<string?> lines, (int Line, int At) first, (int Line, int At) last, bool[]?[] cuts)
    {
        var line = lines[first.Line]!;
        var from = first.At;
        while (from > 0 && !char.IsWhiteSpace(line[from - 1]))
            from--;
        if (!line.AsSpan(from, first.At - from).Contains("://", StringComparison.Ordinal))
            return false;

        var lastLine = lines[last.Line]!;
        var to = last.At;
        while (to < lastLine.Length && !char.IsWhiteSpace(lastLine[to]))
            to++;
        Cut(lines, (first.Line, from), (last.Line, to), cuts);
        return true;
    }

    /// <summary>The standard sentence directly before the reference: exactly that goes, with the divider above it.</summary>
    private static bool CutStandardSentence(
        IReadOnlyList<string?> lines, Joined joined, int previousEnd, int start, (int Line, int At) last, bool[]?[] cuts)
    {
        var from = Math.Max(previousEnd, start - MaxNameLength);
        var before = joined.Text.AsSpan(from, start - from);
        var sentence = before.LastIndexOf(StandardSentence, StringComparison.OrdinalIgnoreCase);
        if (sentence < 0 || !before.EndsWith(StandardLabel, StringComparison.OrdinalIgnoreCase))
            return false;

        var first = joined.Place(from + sentence);
        var ahead = lines[first.Line]![..first.At].TrimEnd();
        if (ahead.EndsWith(" ---", StringComparison.Ordinal))
            first.At = ahead.Length - 4;
        else if (IsDivider(ahead))
            first.At = 0;
        Cut(lines, first, last, cuts);

        if (IsBlank(ahead))
        {
            var above = first.Line - 1;
            if (above >= 0 && lines[above] is null)
                above--;
            if (above >= 0 && lines[above] is { } divider && IsDivider(divider))
                CutLine(lines, above, cuts);
        }

        return true;
    }

    /// <summary>
    /// Any other wording. The reference's own line goes. Above it: everything down from the divider; without one the line directly
    /// above and further lines a mail program may have wrapped. Below it: the rest of the paragraph when the footer starts at the
    /// divider or with the reference, else the line directly below and those it may have wrapped to. Never past an empty line or a
    /// paragraph's end.
    /// </summary>
    private static void CutOtherWording(
        IReadOnlyList<string?> lines, (int Line, int At) first, (int Line, int At) last, bool[]?[] cuts)
    {
        var ownLine = lines[first.Line]!;
        var lastLine = lines[last.Line]!;
        var from = 0;
        if (first.At > MaxFooterText)
        {
            from = first.At - MaxFooterText;
            while (from < first.At && !char.IsWhiteSpace(ownLine[from]))
                from++;
        }

        var inlineDivider = ownLine.AsSpan(0, first.At).LastIndexOf(" --- ");
        if (inlineDivider >= from)
            from = inlineDivider;
        Cut(lines, (first.Line, from), (last.Line, lastLine.Length - last.At <= MaxFooterText ? lastLine.Length : last.At), cuts);
        if (from > 0)
            return;

        var onlyLabel = Unquoted(ownLine[..first.At]).Trim().Length <= LabelLength;
        var divider = -1;
        var taken = 0;
        var top = first.Line - 1;
        for (; top >= 0 && first.Line - top <= MaxFooterLines && !EndsParagraph(lines[top]) && taken <= MaxFooterText; top--)
        {
            if (IsDivider(lines[top]!))
            {
                divider = top;
                break;
            }

            taken += lines[top]!.Length;
        }

        if (divider >= 0)
        {
            for (var n = divider; n < first.Line; n++)
                CutLine(lines, n, cuts);
        }
        else
        {
            taken = 0;
            for (var n = first.Line - 1; n >= 0 && first.Line - n <= MaxFooterLines && !EndsParagraph(lines[n]); n--)
            {
                var length = Unquoted(lines[n]!).Trim().Length;
                taken += length;
                if (taken > MaxFooterText || (length < WrappedLineLength && n < first.Line - 1))
                    break;
                CutLine(lines, n, cuts);
            }
        }

        var startsParagraph = first.Line == 0 || EndsParagraph(lines[first.Line - 1]);
        var wholeParagraph = divider >= 0 || (onlyLabel && startsParagraph);
        taken = 0;
        for (var n = last.Line + 1; n < lines.Count && n - last.Line <= MaxFooterLines && !EndsParagraph(lines[n]); n++)
        {
            var length = Unquoted(lines[n]!).Trim().Length;
            taken += length;
            if (taken > MaxFooterText)
                return;
            CutLine(lines, n, cuts);
            if (!wholeParagraph && length < WrappedLineLength)
                return;
        }
    }

    // ── lines ────────────────────────────────────────────────────────────────────────────────────

    private static void CutLine(IReadOnlyList<string?> lines, int n, bool[]?[] cuts) =>
        Cut(lines, (n, 0), (n, lines[n]!.Length), cuts);

    /// <summary>Cuts from one place to another. Quote marks before the cut, and a full stop after it, go too.</summary>
    private static void Cut(IReadOnlyList<string?> lines, (int Line, int At) first, (int Line, int At) last, bool[]?[] cuts)
    {
        if (IsBlank(lines[first.Line]![..first.At]))
            first.At = 0;
        if (lines[last.Line]![last.At..].Trim() is "" or "." or "=")
            last.At = lines[last.Line]!.Length;

        for (var n = first.Line; n <= last.Line; n++)
        {
            if (lines[n] is not { } line)
                continue;
            var from = n == first.Line ? first.At : 0;
            var to = n == last.Line ? last.At : line.Length;
            (cuts[n] ??= new bool[line.Length]).AsSpan(from, to - from).Fill(true);
        }
    }

    private static bool EndsParagraph(string? line) => line is null || IsBlank(line);

    private static bool IsDivider(string line)
    {
        var content = Unquoted(line).Trim();
        return content.Length >= 3 && content.All(c => c is '-' or '_' or '—');
    }

    private static bool IsBlank(string line) => line.All(c => IsQuoteMark(c) || char.IsWhiteSpace(c) || IsInvisible(c));

    /// <summary>The line without the marks a mail program puts before quoted text.</summary>
    private static string Unquoted(string line)
    {
        var start = 0;
        while (start < line.Length && (IsQuoteMark(line[start]) || char.IsWhiteSpace(line[start])))
            start++;
        return line[start..];
    }

    private static bool IsPassedOver(char c) => char.IsWhiteSpace(c) || c == '=' || IsQuoteMark(c) || IsInvisible(c);

    private static bool IsQuoteMark(char c) => c is '>' or '|' or '»';

    private static bool IsInvisible(char c) => c > '\u007F' && char.GetUnicodeCategory(c) == UnicodeCategory.Format;

    private static bool IsReferenceCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_';
}
