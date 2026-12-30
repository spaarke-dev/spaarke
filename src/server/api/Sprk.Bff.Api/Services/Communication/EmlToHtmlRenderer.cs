using System.Text;
using System.Text.RegularExpressions;
using AngleSharp;
using AngleSharp.Dom;
using Ganss.Xss;
using MimeKit;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// Renders an archived RFC 2822 <c>.eml</c> as sanitized, ready-to-display HTML for the reading pane.
///
/// <para>This is the HTML-PRESERVING reverse of <see cref="GraphMessageToEmlConverter"/> (which writes the
/// self-contained <c>multipart/related</c> body with <c>Content-Id</c> inline parts). It:
/// <list type="number">
///   <item>parses the MIME with MimeKit, taking <see cref="MimeMessage.HtmlBody"/> (NOT the text-stripped
///     path <c>TextExtractorService.ExtractFromEmlAsync</c> uses for AI — the opposite intent);</item>
///   <item>rewrites every inline <c>cid:</c> reference to a <c>data:</c> URI resolved from the
///     <c>multipart/related</c> image parts;</item>
///   <item>SANITIZES the resulting HTML server-side with a hardened allow-list — this is the AUTHORITATIVE
///     XSS boundary for the untrusted-email-HTML path (spec NFR-03). The client renders the returned HTML in
///     a sandboxed iframe as defense-in-depth (task 033), NOT as the primary control.</item>
///   <item>shows an email whose HTML is too complex to show (<see cref="EmailHtmlDocument"/>) as text.</item>
/// </list></para>
///
/// <para><b>Pure transformation</b> — no I/O, no Dataverse, no Graph, no SPE (the caller supplies the already
/// downloaded <c>.eml</c> stream). Mirrors <see cref="GraphMessageToEmlConverter"/>'s shape so it is directly
/// unit-testable with real <c>.eml</c> fixtures (ADR-038 — no <c>Mock&lt;HttpMessageHandler&gt;</c>).</para>
///
/// <para><b>Registered Singleton</b> (CommunicationModule): the underlying <see cref="HtmlSanitizer"/> is
/// configured once in the constructor and only <c>Sanitize</c> is called thereafter, which is thread-safe.</para>
/// </summary>
public sealed partial class EmlToHtmlRenderer
{
    /// <summary>
    /// Long-lived cache horizon for the archived (immutable) <c>.eml</c> render (~1 year). Surfaced so the
    /// endpoint's cache header and its tests share one source of truth.
    /// </summary>
    internal const int ImmutableMaxAgeSeconds = 31_536_000;

    /// <summary>
    /// How much repeated inline-image data one render may hold. The first use of each image always shows; further
    /// uses of the same image show until this is spent.
    /// </summary>
    internal const int MaxRepeatedImageChars = 20_000_000;

    // Real email is a few levels deep; the rest of a deeper one is not looked at.
    private static readonly ParserOptions MimeOptions = new() { MaxMimeDepth = 64 };

    private readonly HtmlSanitizer _sanitizer;

    public EmlToHtmlRenderer()
    {
        _sanitizer = BuildSanitizer();
    }

    /// <summary>
    /// Parses the <c>.eml</c> stream and returns sanitized, safe-to-render HTML with inline <c>cid:</c> images
    /// resolved to <c>data:</c> URIs. Never returns unsanitized markup: the email's own HTML always goes through the
    /// sanitizer, and text is HTML-encoded in full (<see cref="SynthesizeHtmlFromText"/>).
    /// </summary>
    public async Task<string> RenderSanitizedHtmlAsync(Stream emlStream, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(emlStream);

        var message = await MimeMessage.LoadAsync(MimeOptions, emlStream, ct);

        var html = message.HtmlBody;
        if (string.IsNullOrEmpty(html))
        {
            // No HTML part: synthesize minimal HTML from the plain-text body so the pane still renders,
            // preserving line breaks. Do NOT strip — this is the opposite of TextExtractorService.
            return SynthesizeHtmlFromText(message.TextBody);
        }

        using var document = EmailHtmlDocument.Parse(html, ct);
        if (document?.Body is not { } body)
        {
            // Too complex to show as HTML: show the message as text. An HTML-only email has no text part, so its
            // text is taken from the HTML.
            return SynthesizeHtmlFromText(
                string.IsNullOrWhiteSpace(message.TextBody) ? ExtractText(html) : message.TextBody);
        }

        // Resolve inline images (cid:) to data: URIs before sanitizing (so the data: image survives the
        // allow-list). Unresolved cid: refs are left in place and dropped by the sanitizer (cid is not an
        // allowed scheme) — safe by construction.
        RewriteCidReferences(document, message, ct);

        // The same two steps as HtmlSanitizer.Sanitize(string), on the document that was checked.
        _sanitizer.SanitizeDom(document, body);
        return body.ChildNodes.ToHtml(_sanitizer.OutputFormatter);
    }

    /// <summary>
    /// Builds the hardened sanitizer: default Ganss allow-list (already excludes <c>script</c>/<c>iframe</c>/
    /// <c>object</c>/<c>embed</c> and every <c>on*</c> handler) tightened further, with URL schemes restricted
    /// to http/https/mailto and image-only <c>data:</c> URIs.
    /// </summary>
    internal static HtmlSanitizer BuildSanitizer()
    {
        var sanitizer = new HtmlSanitizer();

        // Defense-in-depth: be explicit about the dangerous tag set (idempotent if already absent by default).
        foreach (var tag in new[] { "script", "iframe", "object", "embed", "form", "base", "link", "meta", "frame", "frameset" })
        {
            sanitizer.AllowedTags.Remove(tag);
        }

        // Authoritative scheme allow-list (spec NFR-03): http/https/mailto + data (data further restricted to
        // images by the FilterUrl guard below). javascript:, vbscript:, file:, etc. are excluded by omission.
        sanitizer.AllowedSchemes.Clear();
        sanitizer.AllowedSchemes.Add("http");
        sanitizer.AllowedSchemes.Add("https");
        sanitizer.AllowedSchemes.Add("mailto");
        sanitizer.AllowedSchemes.Add("data");

        // Guard: permit ONLY inline-image data: URIs (data:image/...). Strip any other data: URI (e.g.
        // data:text/html, which could carry script). This keeps the cid:->data: image inlining working while
        // preventing a malicious .eml from smuggling an executable data: payload past the scheme allow-list.
        sanitizer.FilterUrl += (_, e) =>
        {
            var url = e.SanitizedUrl ?? e.OriginalUrl;
            if (!string.IsNullOrEmpty(url)
                && url.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                && !url.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            {
                e.SanitizedUrl = null; // remove the attribute entirely
            }
        };

        return sanitizer;
    }

    /// <summary>
    /// Rewrites <c>cid:</c> references in attribute values to <c>data:</c> URIs built from the message's inline image
    /// parts. Non-image or unmatched <c>cid:</c> references are left untouched (the sanitizer drops them).
    /// </summary>
    private static void RewriteCidReferences(IDocument document, MimeMessage message, CancellationToken ct)
    {
        var map = BuildContentIdToDataUriMap(message, ct);
        if (map.Count == 0)
        {
            return;
        }

        var used = new HashSet<string>(ReferenceEqualityComparer.Instance);
        var repeatedChars = 0L;

        foreach (var element in document.All)
        {
            foreach (var attribute in element.Attributes)
            {
                if (attribute.Value.Contains("cid:", StringComparison.OrdinalIgnoreCase))
                {
                    attribute.Value = CidReferenceRegex().Replace(attribute.Value, Resolve);
                }
            }
        }

        // Unresolved, or past the limit: the cid: token stays in place and the sanitizer strips it (cid is not an
        // allowed scheme).
        string Resolve(Match match)
        {
            if (!map.TryGetValue(NormalizeContentId(match.Groups["id"].Value), out var dataUri))
            {
                return match.Value;
            }

            if (!used.Add(dataUri))
            {
                if (repeatedChars + dataUri.Length > MaxRepeatedImageChars)
                {
                    return match.Value;
                }

                repeatedChars += dataUri.Length;
            }

            return dataUri;
        }
    }

    /// <summary>
    /// Enumerates the message's leaf parts and builds a <c>Content-Id → data: URI</c> map for inline IMAGE
    /// parts only. Restricting to <c>image/*</c> is a defense: an inline <c>cid:</c> reference in an
    /// <c>&lt;img src&gt;</c> is always an image; non-image parts are never inlined as data: URIs.
    /// </summary>
    private static Dictionary<string, string> BuildContentIdToDataUriMap(MimeMessage message, CancellationToken ct)
    {
        // Content-Id casing varies across mail clients.
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var part in message.BodyParts.OfType<MimePart>())
        {
            if (string.IsNullOrEmpty(part.ContentId))
            {
                continue;
            }

            if (part.Content is null)
            {
                continue;
            }

            var mimeType = part.ContentType?.MimeType ?? "application/octet-stream";
            if (!mimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            using var ms = new MemoryStream();
            part.Content.DecodeTo(ms, ct);
            var base64 = Convert.ToBase64String(ms.ToArray());

            var key = NormalizeContentId(part.ContentId);
            map[key] = $"data:{mimeType};base64,{base64}";
        }

        return map;
    }

    private static string NormalizeContentId(string contentId)
        => contentId.Trim().Trim('<', '>').Trim();

    /// <summary>
    /// Synthesizes minimal, HTML-encoded markup from a plain-text body, preserving line breaks. Returns an
    /// empty <c>&lt;div&gt;</c> when there is no text so the pane renders an empty (not broken) message.
    /// </summary>
    private static string SynthesizeHtmlFromText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "<div></div>";
        }

        var encoded = System.Net.WebUtility.HtmlEncode(text)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal)
            .Replace("\n", "<br>", StringComparison.Ordinal);

        return $"<div>{encoded}</div>";
    }

    /// <summary>
    /// The readable text of an HTML body, in one pass: tags dropped, <c>script</c>/<c>style</c>/<c>title</c> content
    /// dropped, block ends and <c>br</c> as line breaks, a tab between table cells, entities decoded. White space is kept as
    /// written inside <c>pre</c>. The result is text, not markup: the caller
    /// encodes it (<see cref="SynthesizeHtmlFromText"/>).
    /// </summary>
    private static string ExtractText(string html)
    {
        var text = new StringBuilder(Math.Min(html.Length, 1_000_000));
        var lineHasText = false;
        var isPreformatted = false;
        var position = 0;

        while (position < html.Length)
        {
            var open = html.IndexOf('<', position);
            var end = open < 0 ? html.Length : open;
            Append(html.AsSpan(position, end - position));
            if (open < 0)
            {
                break;
            }

            var nameStart = open + 1;
            var isEndTag = nameStart < html.Length && html[nameStart] == '/';
            if (isEndTag)
            {
                nameStart++;
            }

            // A '<' that starts no tag or comment is text ("a < b").
            if (nameStart >= html.Length || !(char.IsAsciiLetter(html[nameStart]) || html[nameStart] is '!' or '?'))
            {
                Append(html.AsSpan(open, 1));
                position = open + 1;
                continue;
            }

            var isComment = html.AsSpan(open).StartsWith("<!--", StringComparison.Ordinal);
            var close = isComment
                ? html.IndexOf("-->", open + 2, StringComparison.Ordinal) // from +2: "<!-->" is a whole comment
                : FindTagEnd(html, nameStart);
            if (close < 0)
            {
                break; // an unfinished tag or comment at the end shows nothing
            }

            position = close + (isComment ? 3 : 1);
            if (isComment)
            {
                continue;
            }

            var nameEnd = nameStart;
            while (nameEnd < close && char.IsAsciiLetterOrDigit(html[nameEnd]))
            {
                nameEnd++;
            }

            var name = html[nameStart..Math.Min(nameEnd, nameStart + 12)].ToLowerInvariant();
            if (!isEndTag && name is ("script" or "style" or "title"))
            {
                var contentEnd = html.IndexOf($"</{name}", position, StringComparison.OrdinalIgnoreCase);
                if (contentEnd < 0)
                {
                    break;
                }

                position = contentEnd;
            }
            else if (lineHasText && name is ("br" or "p" or "div" or "tr" or "li" or "blockquote" or "table"
                     or "h1" or "h2" or "h3" or "h4" or "h5" or "h6"))
            {
                text.Append('\n');
                lineHasText = false;
            }
            else if (name == "pre")
            {
                isPreformatted = !isEndTag;
                if (lineHasText)
                {
                    text.Append('\n');
                    lineHasText = false;
                }
            }
            else if (lineHasText && name is ("td" or "th") && (isEndTag || text[^1] != '\t'))
            {
                // The end tag of a cell is optional: the start of the next cell ends it too.
                text.Append('\t');
            }
        }

        return System.Net.WebUtility.HtmlDecode(text.ToString()).Trim();

        // White space in HTML source is layout, not content: any run of it is one space, except inside pre.
        void Append(ReadOnlySpan<char> content)
        {
            foreach (var character in content)
            {
                if (!char.IsWhiteSpace(character))
                {
                    text.Append(character);
                    lineHasText = true;
                }
                else if (isPreformatted)
                {
                    text.Append(character);
                    lineHasText = lineHasText && character != '\n';
                }
                else if (lineHasText && text[^1] is not (' ' or '\t'))
                {
                    text.Append(' ');
                }
            }
        }
    }

    // The '>' that ends a tag: one inside a quoted attribute value does not.
    private static int FindTagEnd(string html, int position)
    {
        var afterEquals = false;
        while (position < html.Length)
        {
            var character = html[position];
            if (character == '>')
            {
                return position;
            }

            if (afterEquals && character is ('"' or '\''))
            {
                position = html.IndexOf(character, position + 1);
                if (position < 0)
                {
                    return -1;
                }

                afterEquals = false;
            }
            else if (!char.IsWhiteSpace(character))
            {
                afterEquals = character == '=';
            }

            position++;
        }

        return -1;
    }

    // Matches a cid: reference and captures the Content-Id token (up to the next quote, paren, whitespace or >).
    [GeneratedRegex("cid:(?<id>[^\"'()\\s>]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CidReferenceRegex();
}
