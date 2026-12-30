using System.Text;
using FluentAssertions;
using MimeKit;
using Sprk.Bff.Api.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// Behavior tests for <see cref="EmlToHtmlRenderer"/> — the authoritative server-side XSS boundary for the
/// .eml -> reading-pane HTML render (email-communication-solution-r5 task 010 / FR-07 / NFR-03).
///
/// These are pure-transformation tests over REAL <c>.eml</c> fixtures built with MimeKit (the same library that
/// wrote the archive, via <see cref="GraphMessageToEmlConverter"/>) — no HTTP, no Graph, no SPE, no mocks
/// (ADR-038: real fixtures, no <c>Mock&lt;HttpMessageHandler&gt;</c>). They exercise the security-critical
/// contract: HTML preservation, cid:->data: inline-image resolution, and neutralization of hostile markup.
/// </summary>
public class EmlToHtmlRendererTests
{
    private readonly EmlToHtmlRenderer _sut = new();

    // 1x1 transparent PNG (valid image bytes for a real inline part).
    private static readonly byte[] PngBytes = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private static Stream ToEmlStream(MimeMessage message)
    {
        var ms = new MemoryStream();
        message.WriteTo(ms);
        ms.Position = 0;
        return ms;
    }

    /// <summary>Builds a self-contained multipart/related .eml (HTML body + one inline image with a Content-Id),
    /// mirroring GraphMessageToEmlConverter's inline-only output.</summary>
    private static MimeMessage BuildRelatedMessage(string htmlBody, string contentId, byte[] imageBytes, string imageMime = "image/png")
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Alice", "alice@example.com"));
        message.To.Add(new MailboxAddress("Bob", "bob@example.com"));
        message.Subject = "Test";

        var html = new TextPart("html") { Text = htmlBody };
        var image = new MimePart(imageMime)
        {
            Content = new MimeContent(new MemoryStream(imageBytes)),
            ContentTransferEncoding = ContentEncoding.Base64,
            ContentId = contentId,
            ContentDisposition = new ContentDisposition(ContentDisposition.Inline)
        };

        var related = new Multipart("related") { html, image };
        message.Body = related;
        return message;
    }

    private static MimeMessage BuildHtmlOnlyMessage(string htmlBody)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Alice", "alice@example.com"));
        message.To.Add(new MailboxAddress("Bob", "bob@example.com"));
        message.Subject = "Test";
        message.Body = new TextPart("html") { Text = htmlBody };
        return message;
    }

    private static MimeMessage BuildTextOnlyMessage(string textBody)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Alice", "alice@example.com"));
        message.To.Add(new MailboxAddress("Bob", "bob@example.com"));
        message.Subject = "Test";
        message.Body = new TextPart("plain") { Text = textBody };
        return message;
    }

    [Fact]
    public async Task RenderSanitizedHtmlAsync_WithQuotedHistoryAndInlineCidImage_PreservesBodyAndResolvesToDataUri()
    {
        // Arrange — HTML with quoted history and an inline image referenced by cid:
        const string cid = "logo123@spaarke";
        var html =
            "<div>Latest reply with the <b>full body</b>." +
            "<img src=\"cid:logo123@spaarke\" alt=\"logo\" />" +
            "<blockquote>On Monday, Alice wrote: original quoted history preserved</blockquote></div>";
        using var stream = ToEmlStream(BuildRelatedMessage(html, cid, PngBytes));

        // Act
        var result = await _sut.RenderSanitizedHtmlAsync(stream);

        // Assert — body + quoted history preserved; cid resolved to an inline image data: URI; no cid left
        result.Should().Contain("full body");
        result.Should().Contain("original quoted history preserved");
        result.Should().Contain("data:image/png;base64,");
        result.Should().NotContain("cid:");
        result.Should().Contain("<img");
    }

    [Fact]
    public async Task RenderSanitizedHtmlAsync_WithScriptOnHandlerAndJavascriptScheme_NeutralizesAll()
    {
        // Arrange — hostile HTML: script tag, inline event handler, javascript: link
        var html =
            "<div>Hello<script>alert('xss')</script>" +
            "<img src=\"x\" onerror=\"alert(1)\">" +
            "<a href=\"javascript:alert(2)\">click</a></div>";
        using var stream = ToEmlStream(BuildHtmlOnlyMessage(html));

        // Act
        var result = await _sut.RenderSanitizedHtmlAsync(stream);

        // Assert — server-side sanitize is authoritative: no script, no on* handler, no javascript: scheme
        result.Should().NotContain("<script", "script tags must be stripped");
        result.Should().NotContain("onerror", "inline event handlers must be stripped");
        result.Should().NotContain("javascript:", "the javascript: scheme must be neutralized");
        result.Should().NotContain("alert(", "no executable payload should survive");
        result.Should().Contain("Hello", "benign text content is preserved");
    }

    [Fact]
    public async Task RenderSanitizedHtmlAsync_WithIframeAndObjectAndEmbed_RemovesDangerousTags()
    {
        // Arrange
        var html =
            "<div>Body<iframe src=\"https://evil.example\"></iframe>" +
            "<object data=\"x\"></object><embed src=\"y\"></div>";
        using var stream = ToEmlStream(BuildHtmlOnlyMessage(html));

        // Act
        var result = await _sut.RenderSanitizedHtmlAsync(stream);

        // Assert
        result.Should().NotContain("<iframe");
        result.Should().NotContain("<object");
        result.Should().NotContain("<embed");
        result.Should().Contain("Body");
    }

    [Fact]
    public async Task RenderSanitizedHtmlAsync_WithDataTextHtmlUri_StripsNonImageDataUri()
    {
        // Arrange — an attacker-supplied data:text/html URI must not survive (only image data: is allowed)
        var html = "<div><a href=\"data:text/html;base64,PHNjcmlwdD5hbGVydCgxKTwvc2NyaXB0Pg==\">x</a></div>";
        using var stream = ToEmlStream(BuildHtmlOnlyMessage(html));

        // Act
        var result = await _sut.RenderSanitizedHtmlAsync(stream);

        // Assert — the non-image data: URI is dropped; no smuggled html/script payload
        result.Should().NotContain("data:text/html");
        result.Should().NotContain("<script");
    }

    [Fact]
    public async Task RenderSanitizedHtmlAsync_WithUnresolvedCidReference_DropsReferenceSafely()
    {
        // Arrange — cid: reference with NO matching inline part
        var html = "<div>Body<img src=\"cid:missing@nowhere\" alt=\"gone\"></div>";
        using var stream = ToEmlStream(BuildHtmlOnlyMessage(html));

        // Act
        var result = await _sut.RenderSanitizedHtmlAsync(stream);

        // Assert — unresolved cid: is dropped (not an allowed scheme); body still renders
        result.Should().NotContain("cid:");
        result.Should().Contain("Body");
    }

    [Fact]
    public async Task RenderSanitizedHtmlAsync_WithNoHtmlPart_SynthesizesHtmlFromTextPreservingLineBreaks()
    {
        // Arrange — plain-text-only email (no HTML part)
        var stream = ToEmlStream(BuildTextOnlyMessage("Line one\r\nLine two\r\nLine three"));

        // Act
        var result = await _sut.RenderSanitizedHtmlAsync(stream);
        stream.Dispose();

        // Assert — text preserved with line breaks converted to <br>; no raw injection
        result.Should().Contain("Line one");
        result.Should().Contain("Line two");
        result.Should().Contain("<br");
    }

    [Fact]
    public async Task RenderSanitizedHtmlAsync_WithTextContainingAngleBrackets_EncodesThemNotInjects()
    {
        // Arrange — plain-text body containing HTML-looking content must be encoded, not interpreted
        var stream = ToEmlStream(BuildTextOnlyMessage("2 < 3 and <script>alert(1)</script>"));

        // Act
        var result = await _sut.RenderSanitizedHtmlAsync(stream);
        stream.Dispose();

        // Assert — the angle-bracket text is encoded; no live script element is produced
        result.Should().NotContain("<script>alert(1)</script>");
        result.Should().Contain("&lt;script&gt;");
    }

    [Fact]
    public async Task RenderSanitizedHtmlAsync_WithHttpsAndMailtoLinks_KeepsAllowedSchemes()
    {
        // Arrange
        var html = "<div><a href=\"https://example.com/x\">web</a> <a href=\"mailto:x@example.com\">mail</a></div>";
        using var stream = ToEmlStream(BuildHtmlOnlyMessage(html));

        // Act
        var result = await _sut.RenderSanitizedHtmlAsync(stream);

        // Assert — allowed schemes survive
        result.Should().Contain("https://example.com/x");
        result.Should().Contain("mailto:x@example.com");
    }

    // HTML past the limits of EmailHtmlDocument, with some text in front.
    private static string TooComplexHtml(string text) =>
        text + string.Concat(Enumerable.Range(0, 1_600).Select(i => $"<p><b i={i}>"));

    [Fact]
    public async Task RenderSanitizedHtmlAsync_WithHtmlTooComplexToShow_ShowsTheTextPart()
    {
        var message = BuildHtmlOnlyMessage(string.Empty);
        message.Body = new MultipartAlternative
        {
            new TextPart("plain") { Text = "First line\r\n<b>second</b> line" },
            new TextPart("html") { Text = TooComplexHtml("<p>From the HTML</p>") },
        };
        using var stream = ToEmlStream(message);

        var result = await _sut.RenderSanitizedHtmlAsync(stream);

        result.Should().Be("<div>First line<br>&lt;b&gt;second&lt;/b&gt; line</div>");
    }

    [Fact]
    public async Task RenderSanitizedHtmlAsync_WithHtmlOnlyEmailTooComplexToShow_ShowsTheTextOfTheHtml()
    {
        const string html =
            "<style>p { color: red }</style><!-- a > note --><p>Dear  Bob,</p>\r\n<p>5 &lt; 6 &amp; a < b<br>Regards</p>" +
            "<script>alert(1)</script><div onclick=\"alert(2)\">&lt;img src=x onerror=alert(3)&gt;</div>";
        using var stream = ToEmlStream(BuildHtmlOnlyMessage(TooComplexHtml(html)));

        var result = await _sut.RenderSanitizedHtmlAsync(stream);

        result.Should().Be(
            "<div>Dear Bob,<br>5 &lt; 6 &amp; a &lt; b<br>Regards<br>&lt;img src=x onerror=alert(3)&gt;</div>");
    }

    [Fact]
    public async Task RenderSanitizedHtmlAsync_WithLongReplyThreadAndLargeTable_KeepsTheHtml()
    {
        // Must-not-fire: 60 nested replies as Outlook writes them, then a 5,000-row table.
        var html =
            string.Concat(Enumerable.Range(0, 60).Select(i =>
                $"<div><blockquote style=\"margin:0\"><p class=MsoNormal><b><span style=\"font-size:11pt\">Reply {i}</span></b></p>")) +
            string.Concat(Enumerable.Repeat("</blockquote></div>", 60)) +
            "<table>" + string.Concat(Enumerable.Range(0, 5_000).Select(i =>
                $"<tr><td><font face=Arial><a href=\"https://example.com/{i}\">Row {i}</a></font></td><td>x</td></tr>")) + "</table>";
        using var stream = ToEmlStream(BuildHtmlOnlyMessage(html));

        var result = await _sut.RenderSanitizedHtmlAsync(stream);

        result.Should().Contain("Reply 59</span></b>").And.Contain("https://example.com/4999\">Row 4999</a>");
    }

    [Fact]
    public async Task RenderSanitizedHtmlAsync_WithOneInlineImageUsedVeryOften_ShowsItUntilTheLimit()
    {
        var image = new byte[1_500_000];
        PngBytes.CopyTo(image, 0);
        var html = string.Concat(Enumerable.Repeat("<img src=\"cid:logo@x\">", 40));
        using var stream = ToEmlStream(BuildRelatedMessage(html, "logo@x", image));

        var result = await _sut.RenderSanitizedHtmlAsync(stream);

        // 2,000,022 characters each: the first use plus the 9 repeats that fit in the limit.
        result.Split("data:image/png").Length.Should().Be(11);
        result.Split("<img").Length.Should().Be(41);
        result.Should().NotContain("cid:");
    }

    [Fact]
    public async Task RenderSanitizedHtmlAsync_WithDifferentInlineImages_ShowsEachOneAtLeastOnce()
    {
        var related = new Multipart("related")
        {
            new TextPart("html") { Text = string.Concat(Enumerable.Range(0, 12).Select(i => $"<img src=\"cid:image{i}\">")) },
        };
        for (var i = 0; i < 12; i++)
        {
            related.Add(new MimePart("image/png")
            {
                Content = new MimeContent(new MemoryStream(new byte[1_500_000])),
                ContentTransferEncoding = ContentEncoding.Base64,
                ContentId = $"image{i}",
            });
        }

        var message = BuildHtmlOnlyMessage(string.Empty);
        message.Body = related;
        using var stream = ToEmlStream(message);

        var result = await _sut.RenderSanitizedHtmlAsync(stream);

        result.Split("data:image/png").Length.Should().Be(13);
    }

    public static TheoryData<string, string> TooComplex => new()
    {
        { "parsed size", TooComplexHtml(string.Empty) },
        { "depth", string.Concat(Enumerable.Repeat("<div>", 1_200)) },
        { "preformatted blocks", string.Concat(Enumerable.Repeat("<pre>", 100)) },
        { "children", string.Concat(Enumerable.Repeat("x<br>", 15_000)) },
        { "style", $"<p style=\"width:{new string('(', 400)}\">x" },
        { "template", "<template>x</template>" },
        { "elements", string.Concat(Enumerable.Repeat("<div>" + string.Concat(Enumerable.Repeat("<i>x</i>", 200)) + "</div>", 600)) },
        { "attributes", "<p " + string.Concat(Enumerable.Range(0, 600).Select(i => $"a{i} ")) + ">x" },
        { "attributes of the body", string.Concat(Enumerable.Range(0, 60).Select(i => "<body " + string.Concat(Enumerable.Range(0, 10).Select(j => $"a{i}x{j} ")) + ">")) },
        { "text", string.Concat(Enumerable.Repeat("x</x>", 150_000)) },
        { "attribute size", $"<p><b title={new string('q', 200_000)}>" + string.Concat(Enumerable.Repeat("<p>x", 1_000)) },
    };

    [Theory]
    [MemberData(nameof(TooComplex))]
    public void Parse_WithHtmlPastOneLimit_ReturnsNothing(string limit, string html)
        => EmailHtmlDocument.Parse(html).Should().BeNull(limit);

    [Fact]
    public void Parse_WhenTheRequestIsCancelled_Stops()
    {
        var act = () => EmailHtmlDocument.Parse("<p>x</p>", new CancellationToken(canceled: true));

        act.Should().Throw<OperationCanceledException>();
    }

    [Fact]
    public async Task RenderSanitizedHtmlAsync_WithPreformattedTextTooComplexToShow_KeepsItsLines()
    {
        using var stream = ToEmlStream(BuildHtmlOnlyMessage(TooComplexHtml("<p>Log:</p><pre>a  < b\r\n\r\n  c</pre>End")));

        var result = await _sut.RenderSanitizedHtmlAsync(stream);

        result.Should().Be("<div>Log:<br>a  &lt; b<br><br>  c<br>End</div>");
    }

    [Fact]
    public async Task RenderSanitizedHtmlAsync_WithALongPreformattedLog_KeepsTheHtml()
    {
        var html = "<pre>" + string.Concat(Enumerable.Range(0, 5_000).Select(i => $"line {i}: value a < b, checked and written\n")) + "</pre>";
        using var stream = ToEmlStream(BuildHtmlOnlyMessage(html));

        var result = await _sut.RenderSanitizedHtmlAsync(stream);

        result.Should().StartWith("<pre>line 0: value a &lt; b");
    }

    [Fact]
    public async Task RenderSanitizedHtmlAsync_WithTableTooComplexToShow_KeepsItsCellsApart()
    {
        var html = "<TABLE><TR><TD>Invoice 0</TD><TD>12,500</TD><TD>300.00</TD></TR></TABLE><p><img alt=\"A > B\" src=x>End</p>";
        using var stream = ToEmlStream(BuildHtmlOnlyMessage(TooComplexHtml(html)));

        var result = await _sut.RenderSanitizedHtmlAsync(stream);

        result.Should().Be("<div>Invoice 0\t12,500\t300.00\t<br>End</div>");
    }

    [Theory]
    [InlineData("<table><tr><th>Item<th>Amount<tr><td>Invoice 0<td>12,500<td>300.00</table>End", "Item\tAmount<br>Invoice 0\t12,500\t300.00<br>End")]
    [InlineData("<table><tr><td>a</td> <td></td> <td>b</td></tr></table>End", "a\t\tb\t<br>End")]
    public async Task RenderSanitizedHtmlAsync_WithTableTooComplexToShow_SeparatesCellsWithOrWithoutEndTags(string html, string expected)
    {
        using var stream = ToEmlStream(BuildHtmlOnlyMessage(TooComplexHtml(html)));

        var result = await _sut.RenderSanitizedHtmlAsync(stream);

        result.Should().Be($"<div>{expected}</div>");
    }

    [Fact]
    public async Task RenderSanitizedHtmlAsync_WithACidTokenOutsideAnAttributeValue_LeavesTheStructureAsParsed()
    {
        const string html = "<!--cid:x--><p title=\"--><h1>\">cid:x</p><p cid:x-->y</p>";
        using var stream = ToEmlStream(BuildRelatedMessage(html, "x--", PngBytes));

        var result = await _sut.RenderSanitizedHtmlAsync(stream);

        result.Should().Be("<p title=\"--&gt;&lt;h1&gt;\">cid:x</p><p>y</p>");
    }

    [Fact]
    public async Task RenderSanitizedHtmlAsync_WithDeeplyNestedParts_AnswersWithoutThem()
    {
        var eml = new StringBuilder("Subject: x\r\nMIME-Version: 1.0\r\n");
        for (var i = 0; i < 200; i++)
        {
            eml.Append($"Content-Type: multipart/mixed; boundary=\"b{i}\"\r\n\r\n--b{i}\r\n");
        }

        eml.Append("Content-Type: text/html\r\n\r\n<p>x</p>\r\n");
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes(eml.ToString()));

        var result = await _sut.RenderSanitizedHtmlAsync(stream);

        result.Should().Be("<div></div>");
    }

    [Theory]
    [InlineData("<style media=print>p{color:red}</style><p class=a style=\"color:red;background:url('http://a/b')\">x</p>")]
    [InlineData("<noscript><p title=\"</noscript><img src=x onerror=alert(1)>\"></noscript>y")]
    [InlineData("<table>x<tr><td><b><p>y</b>z</table><!--[if mso]><p>m</p><![endif]--><svg><title><a href=javascript:alert(1)>")]
    [InlineData("<form action=x><input><textarea><script>alert(1)</script></textarea></form><math><mtext><table><mglyph><style><img onerror=alert(1)>")]
    public async Task RenderSanitizedHtmlAsync_GivesWhatTheSanitizerGivesForTheSameHtml(string html)
    {
        using var stream = ToEmlStream(BuildHtmlOnlyMessage(html));
        var sanitizer = EmlToHtmlRenderer.BuildSanitizer();

        var result = await _sut.RenderSanitizedHtmlAsync(stream);

        result.Should().Be(sanitizer.Sanitize(MimeMessage.Load(ToEmlStream(BuildHtmlOnlyMessage(html))).HtmlBody!));
    }
}
