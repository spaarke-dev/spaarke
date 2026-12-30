using System.Buffers;
using System.Runtime.CompilerServices;
using AngleSharp;
using AngleSharp.Css.Parser;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using AngleSharp.Html.Parser.Tokens;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// Parses an email's HTML for <see cref="EmlToHtmlRenderer"/>, or answers that it is too complex to show as HTML; the
/// email is then shown as text. The document this returns is the one that is sanitized, so the limits hold for exactly
/// what the sanitizer gets.
///
/// <para>The limits count what is in the parsed document, not time or server load, so one email always gets the same
/// answer (the render is cached as immutable).</para>
/// </summary>
internal static class EmailHtmlDocument
{
    internal const int MaxTokens = 400_000;
    internal const int MaxElements = 100_000;
    internal const int MaxDepth = 1_000;
    /// <summary>For <c>html</c> and <c>body</c>, which a document has once: all their tags together.</summary>
    internal const int MaxAttributesPerTag = 500;
    internal const int MaxPreformattedInARow = 50;

    /// <summary>Declarations and brackets in one <c>style</c> attribute.</summary>
    internal const int MaxStyleParts = 300;

    private static readonly SearchValues<char> StyleParts = SearchValues.Create(";([{");

    /// <summary>The sum, over all parents, of the square of their number of children (one parent: 20,000 children).</summary>
    private const long MaxSiblingWork = 400_000_000;

    /// <summary>The length of all <c>style</c> attributes together, plus <see cref="StyleBaseSize"/> for each one.</summary>
    private const long MaxStyleSize = 4_000_000;

    private const int StyleBaseSize = 100;

    private const long BaseParsedChars = 1_000_000;

    // How often the document is counted while it is still being parsed. A document past a limit stays past it, so when
    // the counting happens never changes the answer.
    private const long CountEveryAllocatedBytes = 16L * 1024 * 1024;

    /// <summary>The sum, over all pieces of text the parser reads, of the length of the text they add to.</summary>
    private const long MaxTextWork = 1_000_000_000;

    // Above what a document inside the other limits needs.
    private const long MaxAllocatedBytes = 4096L * 1024 * 1024;

    private const int DepthCheckInterval = 256;

    // What HtmlSanitizer.Sanitize(string) puts in front of a fragment, and the configuration its own parser has.
    private const string DocumentStart = "<!doctype html><html><body>";

    private static readonly AngleSharp.IConfiguration ParserConfiguration = AngleSharp.Configuration.Default.WithCss(new CssParserOptions
    {
        IsIncludingUnknownDeclarations = true,
        IsIncludingUnknownRules = true,
        IsToleratingInvalidSelectors = true,
    });

    /// <summary>The parsed document (the caller disposes it), or null when a limit was reached.</summary>
    internal static IHtmlDocument? Parse(string html, CancellationToken ct = default)
    {
        var maxChars = BaseParsedChars + (2L * html.Length);
        var allocatedAtStart = GC.GetAllocatedBytesForCurrentThread();
        var allocatedAtLastCount = allocatedAtStart;
        var tokens = 0;
        var attributes = 0;
        var rootAttributes = 0;
        long textLength = 0;
        long textWork = 0;
        var preformattedInARow = 0;
        IElement? last = null;

        var options = new HtmlParserOptions
        {
            // As the parser of HtmlSanitizer: the content of noscript is raw text.
            IsScripting = true,

            // Style sheets, scripts and other raw text are never shown: their content is not read.
            SkipRawText = true,
            SkipScriptText = true,
            SkipComments = true,
            OnCreated = (element, _) =>
            {
                if (element is IHtmlTemplateElement)
                {
                    throw new LimitReachedException();
                }

                last = element;
                textLength = 0;
            },
            ShouldEmitAttribute = (ref token, _) =>
            {
                var isRoot = token.Name == "html" || token.Name == "body";
                if ((isRoot ? ++rootAttributes : ++attributes) > MaxAttributesPerTag)
                {
                    throw new LimitReachedException();
                }

                return !(token.Name == "style" || token.Name == "link");
            },
            OnToken = (token, _) =>
            {
                ct.ThrowIfCancellationRequested();
                attributes = 0;
                preformattedInARow =
                    token.Type == HtmlTokenType.StartTag && token.Name is ("pre" or "listing" or "textarea")
                        ? preformattedInARow + 1
                        : 0;

                if (token.Type == HtmlTokenType.Character)
                {
                    textLength += token.Data.Length;
                    textWork += textLength;
                }

                var allocated = GC.GetAllocatedBytesForCurrentThread();
                if (++tokens > MaxTokens
                    || preformattedInARow > MaxPreformattedInARow
                    || textWork > MaxTextWork
                    || allocated - allocatedAtStart > MaxAllocatedBytes
                    || HasComplexStyle(token)
                    || !RuntimeHelpers.TryEnsureSufficientExecutionStack()
                    || (tokens % DepthCheckInterval == 0 && IsTooDeep(last)))
                {
                    throw new LimitReachedException();
                }

                if (allocated - allocatedAtLastCount > CountEveryAllocatedBytes)
                {
                    allocatedAtLastCount = allocated;
                    if (last?.Owner is { } parsedSoFar && !IsSmallEnough(parsedSoFar, maxChars))
                    {
                        throw new LimitReachedException();
                    }
                }
            },
        };

        IHtmlDocument? document = null;
        try
        {
            document = new HtmlParser(options, BrowsingContext.New(ParserConfiguration)).ParseDocument(DocumentStart + html);
            if (!IsTooDeep(last) && IsSmallEnough(document, maxChars))
            {
                return document;
            }
        }
        catch (LimitReachedException)
        {
            // Too complex: the caller shows the email as text.
        }

        document?.Dispose();
        return null;
    }

    private static bool IsTooDeep(IElement? element)
    {
        var depth = 0;
        for (var current = element; current is not null; current = current.ParentElement)
        {
            if (++depth > MaxDepth)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSmallEnough(IDocument document, long maxChars)
    {
        long chars = 0;
        long siblingWork = 0;
        long styleSize = 0;
        var elements = 0;
        foreach (var element in document.All)
        {
            long children = element.ChildNodes.Length;
            siblingWork += children * children;
            chars += element.LocalName.Length;
            foreach (var attribute in element.Attributes)
            {
                chars += attribute.Name.Length + attribute.Value.Length;
                if (attribute.Name == "style")
                {
                    styleSize += StyleBaseSize + attribute.Value.Length;
                }
            }

            if (++elements > MaxElements || chars > maxChars || siblingWork > MaxSiblingWork || styleSize > MaxStyleSize)
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasComplexStyle(HtmlToken token)
    {
        if (token is HtmlTagToken { Type: HtmlTokenType.StartTag } tag)
        {
            foreach (var attribute in tag.Attributes)
            {
                if (attribute.Name == "style" && attribute.Value.AsSpan().CountAny(StyleParts) > MaxStyleParts)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private sealed class LimitReachedException : Exception;
}
