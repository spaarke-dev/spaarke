using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using Ganss.Xss;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>What <see cref="DraftedEmailHtml.Reduce"/> did with a body.</summary>
public enum DraftedEmailHtmlOutcome
{
    /// <summary><see cref="DraftedEmailHtmlResult.Html"/> is the body to use.</summary>
    Reduced,

    /// <summary>The body, or what it would become, is past a limit. There is no HTML.</summary>
    TooLarge,

    /// <summary>The body could not be read. There is no HTML.</summary>
    Failed,
}

/// <summary>What was left out of a body.</summary>
public enum DraftedEmailHtmlPart
{
    /// <summary>An element that is not on the list. One that goes with its content, and a table with its rows and cells, counts once.</summary>
    Element,

    /// <summary>An attribute, or a value of one, that is not on the list.</summary>
    Attribute,

    /// <summary>One class name.</summary>
    Class,

    /// <summary>One style declaration.</summary>
    Style,

    /// <summary>A link. Its text stays.</summary>
    Link,

    /// <summary>A part of a <c>mailto:</c> address other than the one address (a subject, a body, a further recipient).</summary>
    MailtoField,

    /// <summary>An invisible or direction character in the text of a link.</summary>
    LinkCharacter,
}

/// <summary>A link whose visible text is not its address.</summary>
/// <param name="Text">The visible text, on one line. Empty when the link shows no text.</param>
/// <param name="Target">The web address, its host in ASCII form; for <c>mailto:</c> the email address alone.</param>
public sealed record DraftedEmailLink(string Text, string Target)
{
    /// <summary>The type name only: neither the text nor the address.</summary>
    public override string ToString() => nameof(DraftedEmailLink);
}

/// <summary>The answer of <see cref="DraftedEmailHtml.Reduce"/>.</summary>
/// <param name="Outcome">Whether there is a body to use.</param>
/// <param name="Html">The body; null unless <paramref name="Outcome"/> is <see cref="DraftedEmailHtmlOutcome.Reduced"/>.</param>
/// <param name="Removed">How many of each part were left out; a part that is not in it was not left out.</param>
/// <param name="DifferingLinks">The links in <paramref name="Html"/> whose visible text is not their address.</param>
public sealed record DraftedEmailHtmlResult(
    DraftedEmailHtmlOutcome Outcome,
    string? Html,
    IReadOnlyDictionary<DraftedEmailHtmlPart, int> Removed,
    IReadOnlyList<DraftedEmailLink> DifferingLinks)
{
    /// <summary>Whether anything was left out.</summary>
    public bool HasRemovals => Removed.Count > 0;

    /// <summary>Whether <see cref="Html"/> shows any text.</summary>
    public bool HasText { get; init; }

    /// <summary>The outcome and the counts only, so a result in a log or a message carries nothing of the body.</summary>
    public override string ToString()
    {
        var removed = string.Join(", ", Removed.OrderBy(part => part.Key).Select(part => $"{part.Key}={part.Value}"));
        return $"{Outcome}; removed: {(removed.Length == 0 ? "none" : removed)}; differing links: {DifferingLinks.Count}";
    }
}

/// <summary>
/// Limits a drafted email's formatting to text: the elements, classes, styles and attributes listed here, and links to
/// <c>https</c> and <c>mailto:</c> addresses. The text stays, and what was left out is counted.
///
/// <para>The body is parsed by <see cref="EmailHtmlDocument"/> (its limits hold), written anew from what the lists allow,
/// and then put through an <see cref="HtmlSanitizer"/> with the same lists. The counts come from the first of these steps,
/// not from the sanitizer's events: a style declaration its CSS parser cannot read is dropped without an event, one
/// shorthand declaration raises several, and nothing is raised for what is inside a removed element. The sanitizer finds
/// nothing to remove; if it does, the outcome is <see cref="DraftedEmailHtmlOutcome.Failed"/>.</para>
///
/// <para>Comments and the <c>html</c>, <c>head</c> and <c>body</c> tags around a body show nothing and are left out without
/// being counted; attributes on those tags are counted. Tags the parser itself passes over (a table cell outside a table)
/// are not in the parsed body, and not counted.</para>
///
/// <para>Pure and thread-safe. It writes no log, and no exception leaves it.</para>
/// </summary>
public static class DraftedEmailHtml
{
    /// <summary>
    /// The longest HTML taken and given, in characters: the length of the <c>sprk_communication.sprk_body</c> column, so the
    /// longest body the send path can also store.
    /// </summary>
    internal const int MaxHtmlLength = SendTimeFieldMapping.MaxBodyLength;

    /// <summary>The highest <c>value</c> of a list item and <c>start</c> of a list.</summary>
    internal const int MaxListNumber = 9999;

    // Reading back what was written settles in two passes; a body that needs more than this is not used.
    private const int MaxPasses = 6;

    // The words of a link are compared with its address. A link with more text than this goes, and its text stays.
    private const int MaxLinkTextLength = 2000;

    private static readonly HashSet<string> Elements = new(StringComparer.Ordinal)
    {
        "p", "br", "span", "b", "strong", "i", "em", "u", "s", "h1", "h2", "h3", "blockquote", "ul", "ol", "li", "a",
        "sub", "sup", "code", "mark",
    };

    private static readonly HashSet<string> Classes = new(StringComparer.Ordinal)
    {
        "editor-paragraph", "editor-heading-h1", "editor-heading-h2", "editor-heading-h3", "editor-list-ul", "editor-list-ol",
        "editor-list-item", "editor-text-bold", "editor-text-italic", "editor-text-underline", "editor-text-strikethrough",
        "editor-link", "editor-quote",
    };

    private static readonly HashSet<string> PreWrapElements = new(StringComparer.Ordinal)
    {
        "span", "strong", "em", "sub", "sup", "code", "mark",
    };

    private static readonly HashSet<string> AlignedElements = new(StringComparer.Ordinal)
    {
        "p", "h1", "h2", "h3", "blockquote", "li",
    };

    private static readonly HashSet<string> Alignments = new(StringComparer.Ordinal)
    {
        "left", "right", "center", "justify", "start", "end",
    };

    // Left out without being counted: they change nothing a reader sees in the text.
    private static readonly HashSet<string> UncountedAttributes = new(StringComparer.Ordinal)
    {
        "title", "rel", "spellcheck",
    };

    // Allowed elements that start and end a line.
    private static readonly HashSet<string> Blocks = new(StringComparer.Ordinal)
    {
        "p", "h1", "h2", "h3", "blockquote", "ul", "ol", "li",
    };

    // Elements off the list whose content is not text of the email. It goes with them.
    private static readonly HashSet<string> RemovedWithContent = new(StringComparer.Ordinal)
    {
        "script", "style", "title", "iframe", "noframes", "noscript", "noembed", "object", "embed", "applet", "audio", "video",
        "canvas", "map", "select", "datalist", "textarea", "xmp",
    };

    // Elements off the list that start and end a line: the text inside one stays on a line of its own.
    private static readonly HashSet<string> LineWrappers = new(StringComparer.Ordinal)
    {
        "address", "article", "aside", "caption", "center", "dd", "details", "dir", "div", "dl", "dt", "fieldset", "figcaption",
        "figure", "footer", "form", "h4", "h5", "h6", "header", "hgroup", "hr", "legend", "listing", "main", "menu", "nav",
        "plaintext", "pre", "search", "section", "summary", "table", "tr",
    };

    // They cannot stand without their table, and the parser adds some by itself: the table is counted.
    private static readonly HashSet<string> TableParts = new(StringComparer.Ordinal)
    {
        "caption", "colgroup", "col", "thead", "tbody", "tfoot", "tr", "td", "th",
    };

    private static readonly HtmlSanitizer Sanitizer = BuildSanitizer();

    /// <summary>The body with the listed formatting only. Running it on its own result changes and counts nothing.</summary>
    public static DraftedEmailHtmlResult Reduce(string html) => Reduce(html, writeAddresses: false);

    /// <summary>
    /// As <see cref="Reduce(string)"/>, and behind each link in <see cref="DraftedEmailHtmlResult.DifferingLinks"/> its
    /// address stands in parentheses, as plain text.
    /// </summary>
    public static DraftedEmailHtmlResult ReduceWithAddresses(string html) => Reduce(html, writeAddresses: true);

    internal static DraftedEmailHtmlResult Reduce(string html, bool writeAddresses, int maxPasses = MaxPasses)
    {
        ArgumentNullException.ThrowIfNull(html);

        try
        {
            return ReduceUntilSettled(html, writeAddresses, maxPasses);
        }
        catch (Exception)
        {
            // Nothing of the exception is passed on: its message may quote the body.
            return Without(DraftedEmailHtmlOutcome.Failed);
        }
    }

    private static DraftedEmailHtmlResult ReduceUntilSettled(string html, bool writeAddresses, int maxPasses)
    {
        var removed = new Dictionary<DraftedEmailHtmlPart, int>();

        // What was written is read back until reading it changes nothing: taking an element away can leave a nesting that
        // a parser reads in another way (a link inside a link), and what is given back is what a mail client will read.
        for (var pass = 0; pass < maxPasses; pass++)
        {
            if (html.Length > MaxHtmlLength)
            {
                return Without(DraftedEmailHtmlOutcome.TooLarge);
            }

            using var parsed = EmailHtmlDocument.Parse(html);
            if (parsed is null)
            {
                return Without(DraftedEmailHtmlOutcome.TooLarge);
            }

            using var document = EmailHtmlDocument.Parse(string.Empty)!;
            var body = document.Body!;
            var writer = new Writer(document, removed);
            writer.Write(parsed.DocumentElement, parsed.Body!);
            Sanitizer.SanitizeDom(document, body);
            var written = body.ChildNodes.ToHtml(Sanitizer.OutputFormatter);
            if (written != html)
            {
                html = written;
                continue;
            }

            var links = writer.Links.Where(link => !link.ShowsItsAddress).ToList();
            if (writeAddresses)
            {
                links.ForEach(link => link.WriteAddress(document));
                html = body.ChildNodes.ToHtml(Sanitizer.OutputFormatter);
                if (html.Length > MaxHtmlLength)
                {
                    return Without(DraftedEmailHtmlOutcome.TooLarge);
                }
            }

            return new DraftedEmailHtmlResult(
                DraftedEmailHtmlOutcome.Reduced,
                html,
                removed,
                links.ConvertAll(link => new DraftedEmailLink(link.Text, link.Target.Text)))
            {
                HasText = OnOneLine(WithoutInvisibleCharacters(body.TextContent, out _)).Length > 0,
            };
        }

        return Without(DraftedEmailHtmlOutcome.Failed);
    }

    private static DraftedEmailHtmlResult Without(DraftedEmailHtmlOutcome outcome) =>
        new(outcome, null, new Dictionary<DraftedEmailHtmlPart, int>(), []);

    private static HtmlSanitizer BuildSanitizer()
    {
        var sanitizer = new HtmlSanitizer(new HtmlSanitizerOptions
        {
            AllowedTags = new HashSet<string>(Elements, StringComparer.OrdinalIgnoreCase),
            AllowedAttributes = new HashSet<string>(["class", "dir", "href", "start", "style", "value"], StringComparer.OrdinalIgnoreCase),
            AllowedCssClasses = new HashSet<string>(Classes, StringComparer.Ordinal),
            AllowedCssProperties = new HashSet<string>(["text-align", "white-space"], StringComparer.OrdinalIgnoreCase),
            AllowedAtRules = new HashSet<AngleSharp.Css.Dom.CssRuleType>(),
            AllowedSchemes = new HashSet<string>([Uri.UriSchemeHttps, Uri.UriSchemeMailto], StringComparer.OrdinalIgnoreCase),
            UriAttributes = new HashSet<string>(["href"], StringComparer.OrdinalIgnoreCase),
        });

        sanitizer.RemovingTag += (_, _) => throw new InvalidOperationException();
        sanitizer.RemovingAttribute += (_, _) => throw new InvalidOperationException();
        sanitizer.RemovingStyle += (_, _) => throw new InvalidOperationException();
        sanitizer.RemovingCssClass += (_, _) => throw new InvalidOperationException();
        sanitizer.RemovingAtRule += (_, _) => throw new InvalidOperationException();
        sanitizer.RemovingComment += (_, _) => throw new InvalidOperationException();
        return sanitizer;
    }

    private static bool IsRemovedWithContent(IElement element) =>
        element.NamespaceUri != NamespaceNames.HtmlUri || RemovedWithContent.Contains(element.LocalName);

    private static bool EndsALine(string name) => name == "br" || Blocks.Contains(name) || LineWrappers.Contains(name);

    private static bool IsCell(string name) => name is "td" or "th";

    /// <summary>Writes the allowed part of a parsed body into an empty document, in one pass over the body.</summary>
    private sealed class Writer(IHtmlDocument document, Dictionary<DraftedEmailHtmlPart, int> removed)
    {
        private enum Gap
        {
            None,
            Space,
            Line,
        }

        private bool _lineHasText;
        private Gap _gap;
        private int _openLinks;
        private int _openPreformatted;

        /// <summary>The links that were written, in order.</summary>
        internal List<WrittenLink> Links { get; } = [];

        internal void Write(IElement root, IElement body)
        {
            CountAttributesOfWrapper(root);
            CountAttributesOfWrapper(body);
            WriteChildren(body, document.Body!);
        }

        private void WriteChildren(INode from, INode to)
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
            foreach (var child in from.ChildNodes)
            {
                WriteNode(child, to);
            }
        }

        private void WriteNode(INode node, INode to)
        {
            if (node is IText text)
            {
                WriteText(text.Data, to);
            }
            else if (node is IElement element)
            {
                if (element.NamespaceUri == NamespaceNames.HtmlUri && Elements.Contains(element.LocalName))
                {
                    WriteAllowed(element, to);
                }
                else
                {
                    WriteWithoutElement(element, to);
                }
            }
        }

        /// <summary>The text, with a line break for each line end when it is preformatted. In the words of a link it is one text.</summary>
        private void WriteText(string text, INode to)
        {
            if (_openPreformatted == 0 || _openLinks > 0)
            {
                WriteLine(text, to);
                return;
            }

            var isFirst = true;
            foreach (var line in text.Split('\n'))
            {
                if (!isFirst)
                {
                    to.AppendChild(document.CreateElement("br"));
                    _lineHasText = false;
                    _gap = Gap.None;
                }

                isFirst = false;
                WriteLine(line, to);
            }
        }

        private void WriteLine(string text, INode to)
        {
            if (_openLinks > 0)
            {
                text = WithoutInvisibleCharacters(text, out var characters);
                Count(DraftedEmailHtmlPart.LinkCharacter, characters);
            }

            if (!string.IsNullOrWhiteSpace(text))
            {
                if (_lineHasText && _gap == Gap.Line)
                {
                    to.AppendChild(document.CreateElement("br"));
                }
                else if (_lineHasText && _gap == Gap.Space)
                {
                    text = " " + text;
                }

                _lineHasText = true;
                _gap = Gap.None;
            }

            if (text.Length > 0)
            {
                to.AppendChild(document.CreateTextNode(text));
            }
        }

        private void WriteAllowed(IElement element, INode to)
        {
            var name = element.LocalName;
            WrittenLink? link = null;
            if (name == "a" && element.GetAttribute("href") is { } href)
            {
                var shown = VisibleText(element);
                var target = LinkTarget.Read(href, out var fields);
                if (target is null || LinkText.NamesAnotherAddress(shown, target))
                {
                    Count(DraftedEmailHtmlPart.Link);
                    _openLinks++;
                    WriteChildren(element, to);
                    _openLinks--;
                    return;
                }

                Count(DraftedEmailHtmlPart.MailtoField, fields);
                link = new WrittenLink(document.CreateElement(name), OnOneLine(shown), target, LinkText.IsTheAddress(shown, target));
                Links.Add(link);
            }

            var written = link?.Element ?? document.CreateElement(name);
            WriteAttributes(element, written, link?.Target);
            if (EndsALine(name))
            {
                _lineHasText = false;
                _gap = Gap.None;
            }

            to.AppendChild(written);
            _openLinks += link is null ? 0 : 1;
            WriteChildren(element, written);
            _openLinks -= link is null ? 0 : 1;
            if (EndsALine(name))
            {
                _lineHasText = false;
                _gap = Gap.None;
            }
        }

        private void WriteWithoutElement(IElement element, INode to)
        {
            if (!TableParts.Contains(element.LocalName))
            {
                Count(DraftedEmailHtmlPart.Element);
            }

            if (IsRemovedWithContent(element))
            {
                return;
            }

            var gap = EndsALine(element.LocalName) ? Gap.Line : IsCell(element.LocalName) ? Gap.Space : Gap.None;
            _gap = Max(_gap, gap);
            _openPreformatted += element.LocalName == "pre" ? 1 : 0;
            WriteChildren(element, to);
            _openPreformatted -= element.LocalName == "pre" ? 1 : 0;
            _gap = Max(_gap, gap);
        }

        private static Gap Max(Gap one, Gap other) => one > other ? one : other;

        private void WriteAttributes(IElement from, IElement to, LinkTarget? target)
        {
            if (target is not null)
            {
                to.SetAttribute("href", target.Address);
            }

            // The words of a link stand in the order they are compared in: no direction is set in one.
            foreach (var attribute in from.Attributes)
            {
                var name = attribute.Name;
                var value = attribute.Value;
                if (UncountedAttributes.Contains(name) || (to.LocalName == "a" && name is "href" or "target"))
                {
                    continue;
                }

                if (name == "class")
                {
                    WriteClasses(value, to);
                }
                else if (name == "style")
                {
                    WriteStyle(value, to);
                }
                else if (name == "dir" && _openLinks == 0 && to.LocalName != "a" && value.Trim().ToLowerInvariant() is "ltr" or "rtl" or "auto")
                {
                    to.SetAttribute(name, value.Trim().ToLowerInvariant());
                }
                else if (((name == "value" && to.LocalName == "li") || (name == "start" && to.LocalName == "ol"))
                         && int.TryParse(value, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var number)
                         && number <= MaxListNumber)
                {
                    to.SetAttribute(name, number.ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    Count(DraftedEmailHtmlPart.Attribute);
                }
            }
        }

        private void WriteClasses(string value, IElement to)
        {
            var names = NamesIn(value);
            var allowed = names.Where(Classes.Contains).ToList();
            Count(DraftedEmailHtmlPart.Class, names.Count - allowed.Count);
            if (allowed.Count > 0)
            {
                to.SetAttribute("class", string.Join(' ', allowed));
            }
        }

        private void WriteStyle(string value, IElement to)
        {
            string? kept = null;
            foreach (var declaration in DeclarationsIn(value))
            {
                if (AllowedDeclaration(declaration, to.LocalName) is { } allowed)
                {
                    kept = allowed;
                }
                else
                {
                    Count(DraftedEmailHtmlPart.Style);
                }
            }

            if (kept is not null)
            {
                to.SetAttribute("style", kept);
            }
        }

        private void CountAttributesOfWrapper(IElement wrapper)
        {
            foreach (var attribute in wrapper.Attributes)
            {
                if (attribute.Name == "class")
                {
                    Count(DraftedEmailHtmlPart.Class, NamesIn(attribute.Value).Count);
                }
                else if (attribute.Name == "style")
                {
                    Count(DraftedEmailHtmlPart.Style, DeclarationsIn(attribute.Value).Count);
                }
                else if (!UncountedAttributes.Contains(attribute.Name))
                {
                    Count(DraftedEmailHtmlPart.Attribute);
                }
            }
        }

        private void Count(DraftedEmailHtmlPart part, int count = 1)
        {
            if (count > 0)
            {
                removed[part] = removed.GetValueOrDefault(part) + count;
            }
        }
    }

    /// <summary>A link as it was written into the new body.</summary>
    private sealed record WrittenLink(IElement Element, string Text, LinkTarget Target, bool ShowsItsAddress)
    {
        internal void WriteAddress(IDocument document)
        {
            var address = $" ({Target.Text})";
            if (!TextBehind(address.Length).StartsWith(address, StringComparison.Ordinal))
            {
                Element.Parent!.InsertBefore(document.CreateTextNode(address), Element.NextSibling);
            }
        }

        /// <summary>
        /// The text behind the link on its line, in and out of inline elements, up to the next link. It ends with the text
        /// node that brings it to <paramref name="length"/> characters.
        /// </summary>
        private string TextBehind(int length)
        {
            var text = new StringBuilder();
            for (var node = NextOnLine(Element, goesInside: false);
                 node is not null && text.Length < length;
                 node = NextOnLine(node, goesInside: true))
            {
                if (node is IText shown)
                {
                    text.Append(shown.Data);
                }
                else if (node is IElement element && (element.LocalName == "a" || EndsALine(element.LocalName)))
                {
                    break;
                }
            }

            return text.ToString();
        }

        private static INode? NextOnLine(INode node, bool goesInside)
        {
            if (goesInside && node.FirstChild is { } child)
            {
                return child;
            }

            while (node.NextSibling is null)
            {
                if (node.ParentElement is not { } parent || EndsALine(parent.LocalName))
                {
                    return null;
                }

                node = parent;
            }

            return node.NextSibling;
        }
    }

    private static List<string> NamesIn(string value) =>
        value.Split([' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The declaration as it is written, or null when <paramref name="element"/> may not have it.</summary>
    private static string? AllowedDeclaration(string declaration, string element)
    {
        var colon = declaration.IndexOf(':');
        if (colon < 0)
        {
            return null;
        }

        var property = declaration[..colon].Trim().ToLowerInvariant();
        var value = declaration[(colon + 1)..].Trim().ToLowerInvariant();
        return (property == "white-space" && value == "pre-wrap" && PreWrapElements.Contains(element))
               || (property == "text-align" && Alignments.Contains(value) && AlignedElements.Contains(element))
            ? $"{property}: {value}"
            : null;
    }

    /// <summary>
    /// The declarations in a <c>style</c> attribute as they are spelled, valid or not: each is then either an allowed one or
    /// counted. A semicolon inside quotes or brackets does not end one.
    /// </summary>
    private static List<string> DeclarationsIn(string style)
    {
        var declarations = new List<string>();
        var start = 0;
        var depth = 0;
        var quote = '\0';
        for (var i = 0; i <= style.Length; i++)
        {
            var character = i < style.Length ? style[i] : '\0';
            if (i == style.Length || (character == ';' && depth == 0 && quote == '\0'))
            {
                var declaration = style[start..i].Trim();
                if (declaration.Length > 0)
                {
                    declarations.Add(declaration);
                }

                start = i + 1;
            }
            else if (character == '\\')
            {
                i = Math.Min(i + 1, style.Length - 1);
            }
            else if (quote != '\0')
            {
                quote = character == quote ? '\0' : quote;
            }
            else if (character is '"' or '\'')
            {
                quote = character;
            }
            else if (character is '(' or '[' or '{')
            {
                depth++;
            }
            else if (character is ')' or ']' or '}' && depth > 0)
            {
                depth--;
            }
        }

        return declarations;
    }

    /// <summary>The text an element will show, with a space where a line or a table cell ends.</summary>
    private static string VisibleText(IElement element)
    {
        var text = new StringBuilder();
        Add(element);
        return text.ToString();

        void Add(INode parent)
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
            foreach (var child in parent.ChildNodes)
            {
                if (child is IText shown)
                {
                    text.Append(shown.Data);
                }
                else if (child is IElement inner && !IsRemovedWithContent(inner))
                {
                    var separates = EndsALine(inner.LocalName) || IsCell(inner.LocalName);
                    text.Append(separates ? " " : string.Empty);
                    Add(inner);
                    text.Append(separates ? " " : string.Empty);
                }
            }
        }
    }

    private static string OnOneLine(string text) =>
        string.Join(' ', WithoutInvisibleCharacters(text, out _).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string WithoutInvisibleCharacters(string text, out int count)
    {
        count = 0;
        StringBuilder? kept = null;
        var position = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (IsInvisible(rune.Value))
            {
                kept ??= new StringBuilder(text.Length).Append(text, 0, position);
                count++;
            }
            else
            {
                kept?.Append(rune.ToString());
            }

            position += rune.Utf16SequenceLength;
        }

        return kept?.ToString() ?? text;
    }

    /// <summary>Characters that show nothing or set the direction of the text around them, and controls that are not white space.</summary>
    private static bool IsInvisible(int character) => character is
        (< 0x20 and not (0x09 or 0x0A or 0x0C or 0x0D))
        or (>= 0x7F and <= 0x9F)
        or 0x00AD
        or 0x034F
        or 0x061C
        or 0x115F or 0x1160 or 0x3164 or 0xFFA0
        or 0x17B4 or 0x17B5
        or (>= 0x180B and <= 0x180F)
        or (>= 0x200B and <= 0x200F)
        or (>= 0x202A and <= 0x202E)
        or (>= 0x2060 and <= 0x206F)
        or (>= 0xFE00 and <= 0xFE0F)
        or 0xFEFF
        or (>= 0xFFF0 and <= 0xFFFB)
        or (>= 0x1BCA0 and <= 0x1BCA3)
        or (>= 0x1D173 and <= 0x1D17A)
        or (>= 0xE0000 and <= 0xE0FFF);

    /// <summary>A host name in lower case and ASCII form, or null when it is not one.</summary>
    private static string? AsciiHost(string host)
    {
        try
        {
            var ascii = new IdnMapping().GetAscii(host.TrimEnd('.')).ToLowerInvariant();
            return ascii.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.') ? ascii : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Where a link leads.</summary>
    /// <param name="Address">The <c>href</c> value.</param>
    /// <param name="Text">The address as it is shown: for <c>mailto:</c> without the scheme.</param>
    /// <param name="Host">The host, in ASCII form.</param>
    /// <param name="IsEmail">Whether it is a <c>mailto:</c> address.</param>
    private sealed record LinkTarget(string Address, string Text, string Host, bool IsEmail)
    {
        private const string WebPrefix = "https://";
        private const string MailPrefix = "mailto:";

        /// <summary>The target of an <c>href</c>, or null when it is not one https or email address.</summary>
        internal static LinkTarget? Read(string href, out int removedFields)
        {
            removedFields = 0;

            // As a browser reads it: no tabs or line breaks, no spaces or controls around it.
            var address = href.Replace("\t", null).Replace("\n", null).Replace("\r", null).Trim([.. Enumerable.Range(0, 33).Select(i => (char)i)]);
            return address.StartsWith(MailPrefix, StringComparison.OrdinalIgnoreCase)
                ? ReadEmail(address[MailPrefix.Length..], out removedFields)
                : ReadWeb(address);
        }

        internal static LinkTarget? ReadWeb(string address)
        {
            // An address with a user name in it ("https://name@host") is not taken.
            if (!address.StartsWith(WebPrefix, StringComparison.OrdinalIgnoreCase)
                || !Uri.TryCreate(address, UriKind.Absolute, out var uri)
                || uri.UserInfo.Length > 0
                || HostOf(uri) is not { } host)
            {
                return null;
            }

            var port = uri.IsDefaultPort ? string.Empty : string.Create(CultureInfo.InvariantCulture, $":{uri.Port}");
            var written = WebPrefix + host + port + uri.PathAndQuery + uri.Fragment;
            return new LinkTarget(written, written, host, IsEmail: false);
        }

        private static string? HostOf(Uri uri)
        {
            try
            {
                return uri.HostNameType switch
                {
                    UriHostNameType.Dns => AsciiHost(uri.IdnHost),
                    UriHostNameType.IPv4 or UriHostNameType.IPv6 => uri.Host,
                    _ => null,
                };
            }
            catch (UriFormatException)
            {
                // IdnHost throws for a name that has no ASCII form.
                return null;
            }
        }

        private static LinkTarget? ReadEmail(string address, out int removedFields)
        {
            removedFields = 0;
            var end = address.AsSpan().IndexOfAny('?', '#');
            var recipients = Uri.UnescapeDataString(end < 0 ? address : address[..end])
                .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (recipients.Length == 0 || ReadEmailAddress(recipients[0]) is not { } email)
            {
                return null;
            }

            var fields = end < 0 ? [] : address[(end + 1)..].Split(['&', '#'], StringSplitOptions.RemoveEmptyEntries);
            removedFields = recipients.Length - 1 + fields.Length;
            return email;
        }

        /// <summary>One plain email address (<c>name@host</c>), or null.</summary>
        internal static LinkTarget? ReadEmailAddress(string address)
        {
            var at = address.IndexOf('@');
            if (at <= 0
                || !address.AsSpan(0, at).ToString().All(character => char.IsAsciiLetterOrDigit(character) || "._-+~!$&'*=".Contains(character))
                || AsciiHost(address[(at + 1)..]) is not { Length: > 0 } host)
            {
                return null;
            }

            var email = $"{address[..at]}@{host}";
            return new LinkTarget(MailPrefix + email, email, host, IsEmail: true);
        }
    }

    /// <summary>What the visible text of a link says about where it leads.</summary>
    private static class LinkText
    {
        private static readonly char[] Separators = ['<', '>', '"', '“', '”', '„', '«', '»', '(', ')', '[', ']', '{', '}', '|', ',', ';'];
        private static readonly char[] NarrowSpaces = ['\u2006', '\u2008', '\u2009', '\u200A', '\u202F', '\u205F', '\u2028', '\u2029'];
        private static readonly char[] AfterHost = ['/', '\\', '?', '#', ':'];
        private static readonly char[] Delimiters = [.. AfterHost, '@'];

        // File endings that are not top-level domains: "Agreement.docx" is a document, not a host.
        private static readonly HashSet<string> FileEndings = new(StringComparer.Ordinal)
        {
            "csv", "doc", "docx", "eml", "htm", "html", "jpeg", "jpg", "json", "msg", "pdf", "png", "ppt", "pptx", "rtf", "txt",
            "xls", "xlsx", "xml",
        };

        /// <summary>
        /// Whether the text is the address itself, with or without its scheme. A text whose compared form has more of
        /// <see cref="Delimiters"/> than it shows is not: a sign such as U+2105 holds a slash that a person does not see as one.
        /// </summary>
        internal static bool IsTheAddress(string shown, LinkTarget target)
        {
            if (Comparable(shown) is not { } text || text.Count(Delimiters.Contains) > shown.Count(Delimiters.Contains))
            {
                return false;
            }

            if (target.IsEmail)
            {
                text = text.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? text["mailto:".Length..] : text;
                return string.Equals(LinkTarget.ReadEmailAddress(text)?.Text, target.Text, StringComparison.OrdinalIgnoreCase);
            }

            return text.Length > 0
                && LinkTarget.ReadWeb(text.Contains("://", StringComparison.Ordinal) ? text : "https://" + text)?.Address == target.Address;
        }

        /// <summary>
        /// Whether the text names a host or an email address that is not the target's, or cannot be compared. A space narrower
        /// than an ordinary one is read both as a space and as nothing, and a word with one in it is no plain word.
        /// </summary>
        internal static bool NamesAnotherAddress(string shown, LinkTarget target)
        {
            var closed = string.Concat(shown.Split(NarrowSpaces));
            return TextNamesAnother(shown, target, mayBePlain: true)
                || (closed.Length < shown.Length && TextNamesAnother(closed, target, mayBePlain: false));
        }

        private static bool TextNamesAnother(string shown, LinkTarget target, bool mayBePlain) =>
            Comparable(shown) is not { } text
            || text
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .SelectMany(word => word.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
                .Any(word => WordNamesAnother(word, target, mayBePlain));

        private static bool WordNamesAnother(string word, LinkTarget target, bool mayBePlain)
        {
            var scheme = word.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0)
            {
                // What stands between "//" and the path is the host, whatever it looks like.
                var authority = word[(scheme + 3)..].TrimStart('/', '\\');
                var end = authority.IndexOfAny(AfterHost);
                var host = (end < 0 ? authority : authority[..end]).TrimEnd('.', '!', '*', '\'', '’', '…');
                return (host.Length > 0 && !IsHostOf(host, target)) || HostsNameAnother(word[..scheme], target, mayBePlain: false);
            }

            var at = word.IndexOf('@');
            if (at > 0 && at < word.Length - 1)
            {
                var name = word[(word.LastIndexOf(':', at) + 1)..at].TrimStart('.', '\'', '‘', '*', '/');
                var host = new string(word[(at + 1)..].TakeWhile(IsHostCharacter).ToArray()).Trim('.', '-', '_');
                if (name.Length > 0 && host.Length > 0)
                {
                    return !target.IsEmail
                        || !string.Equals($"{name}@{AsciiHost(host)}", target.Text, StringComparison.OrdinalIgnoreCase);
                }
            }

            return HostsNameAnother(word, target, mayBePlain);
        }

        // "host/path" names its host; the path may hold a file name that only looks like one.
        private static bool HostsNameAnother(string word, LinkTarget target, bool mayBePlain)
        {
            var isPlain = mayBePlain && TopLevelDomains.All.Count > 0 && IsPlainWord(word);
            foreach (var part in word.Split(AfterHost, StringSplitOptions.RemoveEmptyEntries))
            {
                var found = false;
                for (var i = 0; i < part.Length; i++)
                {
                    var start = i;
                    while (i < part.Length && IsHostCharacter(part[i]))
                    {
                        i++;
                    }

                    var run = part[start..i].Trim('.', '-', '_');
                    if (!LooksLikeHost(run, isPlain))
                    {
                        continue;
                    }

                    found = true;
                    if (!IsHostOf(run, target))
                    {
                        return true;
                    }
                }

                if (found)
                {
                    return false;
                }
            }

            return false;
        }

        private static bool IsHostOf(string host, LinkTarget target) =>
            AsciiHost(host) is { } ascii && WithoutWww(ascii) == WithoutWww(target.Host);

        // "www.example.com" and "example.com" are one host here; "www.com" stays what it is.
        private static string WithoutWww(string host) =>
            host.StartsWith("www.", StringComparison.Ordinal) && host.IndexOf('.', 4) > 0 ? host[4..] : host;

        private static bool IsHostCharacter(char character) =>
            char.IsLetterOrDigit(character) || char.IsSurrogate(character) || character is '.' or '-' or '_'
            || CharUnicodeInfo.GetUnicodeCategory(character) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;

        // A word of ASCII letters, digits and signs alone, with nothing in it that only an address has.
        private static bool IsPlainWord(string word)
        {
            var first = 0;
            var end = word.Length;
            while (first < end && char.IsPunctuation(word[first]))
            {
                first++;
            }

            while (end > first && char.IsPunctuation(word[end - 1]))
            {
                end--;
            }

            var text = word.AsSpan(first, end - first);
            return System.Text.Ascii.IsValid(text)
                && text.IndexOfAny(AfterHost) < 0
                && !text.Contains('@')
                && !text.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
                && !text.Contains("xn--", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Whether the text has the form of a host. In a plain word its ending must also be a top-level domain that exists:
        /// "S.Ct." and "Node.js" are words.
        /// </summary>
        private static bool LooksLikeHost(string text, bool isPlain)
        {
            var labels = text.Split('.');
            if (labels.Length < 2 || labels.Any(label => label.Length == 0))
            {
                return false;
            }

            var last = labels[^1].ToLowerInvariant();
            if (labels.Length == 4 && labels.All(label => byte.TryParse(label, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
            {
                return true;
            }

            return last.StartsWith("xn--", StringComparison.Ordinal)
                || (isPlain
                    ? TopLevelDomains.All.Contains(last)
                    : last.Length >= 2 && !last.Any(char.IsDigit) && !FileEndings.Contains(last));
        }

        /// <summary>The text with one form for each letter and dot, or null when it is too long or has no such form.</summary>
        private static string? Comparable(string shown)
        {
            if (shown.Length > MaxLinkTextLength)
            {
                return null;
            }

            var text = OnOneLine(shown);
            return (InOneForm(text) ?? InOneForm(WithoutUnassigned(text)))?.Replace('\u3002', '.');
        }

        private static string? InOneForm(string text)
        {
            try
            {
                return text.IsNormalized(NormalizationForm.FormKC) ? text : OnOneLine(text.Normalize(NormalizationForm.FormKC));
            }
            catch (ArgumentException)
            {
                // Normalizing refuses a text with a character it does not know.
                return null;
            }
        }

        // A box for each: it is no part of a host, as such a character is none.
        private static string WithoutUnassigned(string text)
        {
            var known = new StringBuilder(text.Length);
            foreach (var rune in text.EnumerateRunes())
            {
                var unknown = rune == Rune.ReplacementChar
                    || Rune.GetUnicodeCategory(rune) is UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse;
                known.Append(unknown ? "\u25A1" : rune.ToString());
            }

            return known.ToString();
        }
    }
}
